"""Self-learning, phase 1: the student works checkable tasks, outside graders grade them, everything is recorded.

Stores live in one learning folder: settings.json, ledger.db (the task ledger), log/YYYY-MM-DD.jsonl (the work log).
The model call and the sandbox runner are passed in as plain callables, so nothing here needs a GPU, network or sandbox.
Standard library only.
"""
from __future__ import annotations

import json
import os
import sqlite3
import time
from pathlib import Path
from typing import Iterator

DEFAULTS = {
    "hours": 24,
    "retry_cap": 3,
    "retry_delay_hours": 24,
    "recheck_days": [1, 7, 30],
    "meaning_threshold": 0.9,
    "exam_fraction": 0.3,
    "exam_seed": 0,
    "code_timeout_seconds": 10,
    "max_reply_tokens": 1024,
    "student_profile": "profiles/student-gemma-4-e2b.json",
    "student_sampling": {"temperature": 0},
}
DAY_SECONDS = 86400.0


def load_settings(folder: Path) -> dict:
    """DEFAULTS overlaid with <folder>/settings.json, which is written with DEFAULTS when missing."""
    path = Path(folder) / "settings.json"
    if not path.exists():
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(DEFAULTS, indent=2), encoding="utf-8")
    return {**DEFAULTS, **json.loads(path.read_text(encoding="utf-8"))}


# ---- the task ledger

class Ledger:
    """One row per task fingerprint. States: queued | passed | failed | parked."""

    COLUMNS = ("fingerprint", "kind", "family", "subject", "input_version", "source", "payload", "check_json", "state",
               "attempts", "passes", "last_verdict", "next_due", "due_reason", "created", "updated")

    def __init__(self, path: Path):
        Path(path).parent.mkdir(parents=True, exist_ok=True)
        self.db = sqlite3.connect(str(path))
        self.db.execute("""CREATE TABLE IF NOT EXISTS tasks (fingerprint TEXT PRIMARY KEY, kind TEXT, family TEXT,
            subject TEXT, input_version TEXT, source TEXT, payload JSON, check_json JSON, state TEXT,
            attempts INTEGER, passes INTEGER, last_verdict TEXT, next_due REAL NULL, due_reason TEXT, created REAL,
            updated REAL)""")
        self.db.commit()

    def close(self) -> None:
        self.db.close()

    def _task(self, row: tuple) -> dict:
        task = dict(zip(self.COLUMNS, row))
        task["payload"] = json.loads(task["payload"])
        task["check"] = json.loads(task.pop("check_json"))
        return task

    def _select(self, where: str = "1", args: tuple = ()) -> list[dict]:
        cols = ", ".join(self.COLUMNS)
        return [self._task(r) for r in self.db.execute(f"SELECT {cols} FROM tasks WHERE {where}", args)]

    def add(self, task: dict) -> bool:
        """Queue a task; False when its fingerprint is already in the ledger."""
        now = time.time()
        with self.db:
            cur = self.db.execute(
                "INSERT OR IGNORE INTO tasks VALUES (?, ?, ?, ?, ?, ?, ?, ?, 'queued', 0, 0, NULL, NULL, NULL, ?, ?)",
                (task["fingerprint"], task["kind"], task["family"], task["subject"], task["input_version"],
                 task["source"], json.dumps(task["payload"]), json.dumps(task["check"]), now, now))
        return cur.rowcount == 1

    def get(self, fp: str) -> dict | None:
        found = self._select("fingerprint = ?", (fp,))
        return found[0] if found else None

    def record(self, fp: str, verdict: str, now: float, settings: dict) -> None:
        """Apply a verdict. Pass k schedules the next recheck after the gap between recheck_days offsets k-1 and k, so
        on-time rechecks land 1, 7 and 30 days after the first pass. Fail: retry after retry_delay_hours; parked once
        the task has failed retry_cap times in all."""
        task = self.get(fp)
        if task is None:
            raise KeyError(fp)
        attempts, passes = task["attempts"] + 1, task["passes"] + (verdict == "pass")
        if verdict == "pass":
            days = settings["recheck_days"]
            state, next_due, reason = "passed", None, None
            if passes <= len(days):
                gap = days[passes - 1] - (days[passes - 2] if passes >= 2 else 0)
                next_due, reason = now + gap * DAY_SECONDS, "recheck"
        elif attempts - passes >= settings["retry_cap"]:
            state, next_due, reason = "parked", None, None
        else:
            state, next_due, reason = "failed", now + settings["retry_delay_hours"] * 3600.0, "retry"
        with self.db:
            self.db.execute("""UPDATE tasks SET state = ?, attempts = ?, passes = ?, last_verdict = ?, next_due = ?,
                due_reason = ?, updated = ? WHERE fingerprint = ?""",
                            (state, attempts, passes, verdict, next_due, reason, now, fp))

    def due(self, now: float) -> list[dict]:
        """Scheduled repeats (rechecks and retries) whose time has come, oldest due first."""
        return self._select("next_due IS NOT NULL AND next_due <= ? ORDER BY next_due, rowid", (now,))

    def queued(self) -> Iterator[dict]:
        return iter(self._select("state = 'queued' ORDER BY rowid"))

    def all(self) -> list[dict]:
        return self._select("1 ORDER BY rowid")


# ---- the work log

class WorkLog:
    """Append-only JSON lines, one file per UTC day (by the row's "time", else now), flushed and fsynced per line."""

    def __init__(self, folder: Path):
        self.dir = Path(folder) / "log"

    def append(self, row: dict) -> None:
        self.dir.mkdir(parents=True, exist_ok=True)
        day = time.strftime("%Y-%m-%d", time.gmtime(row.get("time", time.time())))
        with open(self.dir / f"{day}.jsonl", "a", encoding="utf-8") as f:
            f.write(json.dumps(row) + "\n")
            f.flush()
            os.fsync(f.fileno())

    def rows(self) -> Iterator[dict]:
        for path in sorted(self.dir.glob("*.jsonl")):
            with open(path, encoding="utf-8") as f:
                for line in f:
                    if line.strip():
                        yield json.loads(line)
