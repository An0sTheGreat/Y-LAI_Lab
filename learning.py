"""Self-learning, phase 1: the student works checkable tasks, outside graders grade them, everything is recorded.

Stores live in one learning folder: settings.json, ledger.db (the task ledger), log/YYYY-MM-DD.jsonl (the work log),
problem-sets/ (raw downloads and manifest.json) and exam/<family>/{visible,hidden}.jsonl (never queued as tasks).
The model call and the sandbox runner are passed in as plain callables, so nothing here needs a GPU, network or sandbox.
Standard library only.
"""
from __future__ import annotations

import functools
import hashlib
import json
import os
import random
import re
import sqlite3
import time
import urllib.request
from pathlib import Path
from typing import Callable, Iterator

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
    "fetch_timeout_seconds": 120,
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


# ---- problem sets and the exam split

BBH_TASKS = ("boolean_expressions causal_judgement date_understanding disambiguation_qa dyck_languages formal_fallacies "
             "geometric_shapes hyperbaton logical_deduction_five_objects logical_deduction_seven_objects "
             "logical_deduction_three_objects movie_recommendation multistep_arithmetic_two navigate object_counting "
             "penguins_in_a_table reasoning_about_colored_objects ruin_names salient_translation_error_detection snarks "
             "sports_understanding temporal_sequences tracking_shuffled_objects_five_objects "
             "tracking_shuffled_objects_seven_objects tracking_shuffled_objects_three_objects web_of_lies "
             "word_sorting").split()
_GSM8K = "https://raw.githubusercontent.com/openai/grade-school-math/master/grade_school_math/data/"
SOURCES = [
    {"family": "gsm8k", "licence": "MIT", "parser": "gsm8k", "urls": [_GSM8K + "train.jsonl", _GSM8K + "test.jsonl"]},
    {"family": "bbh", "licence": "MIT", "parser": "bbh",
     "urls": [f"https://raw.githubusercontent.com/suzgunmirac/BIG-Bench-Hard/main/bbh/{t}.json" for t in BBH_TASKS]},
    {"family": "mbpp", "licence": "CC BY 4.0", "parser": "mbpp",
     "urls": ["https://raw.githubusercontent.com/google-research/google-research/master/mbpp/mbpp.jsonl"]},
]
MBPP_EXAM_IDS = range(11, 511)  # MBPP's official test split


def urlopen_bytes(url: str, timeout: float | None = None) -> bytes:
    with urllib.request.urlopen(url, timeout=timeout) as r:
        return r.read()


def _norm_text(text: str) -> str:
    return " ".join(text.lower().split())


def fingerprint(kind: str, subject: str, text: str, check: dict) -> tuple[str, str]:
    """(fingerprint, input_version): input_version hashes the normalised text plus the check."""
    version = hashlib.sha256((_norm_text(text) + "\n" + json.dumps(check, sort_keys=True)).encode()).hexdigest()
    return hashlib.sha256(f"{kind}|{subject}|{version}".encode()).hexdigest(), version


def student_prompt(text: str, check: dict) -> str:
    """Decision 6: known-answer prompts ask for a closing answer line; test prompts show the asserts (MBPP style)."""
    if check["type"] == "answer":
        return f"{text}\n\nFinish with: The answer is <answer>."
    return (f"You are an expert Python programmer, and here is your task: {text} Your code should pass these tests:\n\n"
            f"{check['code']}\n\nReply with one Python code block.")


def _lines(data: bytes) -> list[dict]:
    return [json.loads(l) for l in data.decode("utf-8").splitlines() if l.strip()]


def _parse_gsm8k(files: dict, settings: dict) -> Iterator[tuple[dict, bool]]:
    for url, data in files.items():
        split = url.rsplit("/", 1)[1].split(".")[0]
        for i, row in enumerate(_lines(data)):
            answer = row["answer"].rsplit("####", 1)[1].strip().replace(",", "")
            yield {"subject": f"{split}/{i}", "text": row["question"],
                   "check": {"type": "answer", "answer": answer}}, split == "test"


def _parse_bbh(files: dict, settings: dict) -> Iterator[tuple[dict, bool]]:
    for url, data in files.items():
        task = url.rsplit("/", 1)[1][:-len(".json")]
        examples = json.loads(data)["examples"]
        rng = random.Random(f"{settings['exam_seed']}:{task}")
        held = set(rng.sample(range(len(examples)), round(len(examples) * settings["exam_fraction"])))
        for i, ex in enumerate(examples):
            yield {"subject": f"{task}/{i}", "text": ex["input"],
                   "check": {"type": "answer", "answer": str(ex["target"])}}, i in held


def _parse_mbpp(files: dict, settings: dict) -> Iterator[tuple[dict, bool]]:
    for data in files.values():
        for row in _lines(data):
            check = {"type": "tests", "code": "\n".join(row["test_list"]), "setup": row.get("test_setup_code") or ""}
            yield {"subject": str(row["task_id"]), "text": row["text"], "check": check}, row["task_id"] in MBPP_EXAM_IDS


PARSERS = {"gsm8k": _parse_gsm8k, "bbh": _parse_bbh, "mbpp": _parse_mbpp}


def _write_jsonl(path: Path, rows: list[dict]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(".tmp")
    tmp.write_text("".join(json.dumps(r) + "\n" for r in rows), encoding="utf-8")
    os.replace(tmp, path)


def _read_jsonl(path: Path) -> list[dict]:
    return _lines(path.read_bytes()) if path.exists() else []


def import_sets(folder: Path, fetch: Callable[[str], bytes] = urlopen_bytes, now: float | None = None) -> dict:
    """Fetch every source, record it in problem-sets/manifest.json, split off each family's exam (only when the family
    has none yet; once written, the exam files decide what is exam) and queue every other item as a task."""
    folder, now = Path(folder), time.time() if now is None else now
    settings = load_settings(folder)
    if fetch is urlopen_bytes:
        fetch = functools.partial(urlopen_bytes, timeout=settings["fetch_timeout_seconds"])
    sets = folder / "problem-sets"
    manifest_path = sets / "manifest.json"
    manifest = json.loads(manifest_path.read_text(encoding="utf-8")) if manifest_path.exists() else {}
    ledger, result = Ledger(folder / "ledger.db"), {}
    try:
        for source in SOURCES:
            family, files = source["family"], {}
            for url in source["urls"]:
                data = fetch(url)
                rel = f"{family}/{url.rsplit('/', 1)[1]}"
                (sets / family).mkdir(parents=True, exist_ok=True)
                (sets / rel).write_bytes(data)
                manifest[url] = {"family": family, "licence": source["licence"], "file": rel,
                                 "sha256": hashlib.sha256(data).hexdigest(),
                                 "fetched": time.strftime("%Y-%m-%d", time.gmtime(now))}
                files[url] = data
            items = list(PARSERS[source["parser"]](files, settings))
            exam_dir = folder / "exam" / family
            visible, hidden = exam_dir / "visible.jsonl", exam_dir / "hidden.jsonl"
            if not visible.exists():
                exam = [dict(item, family=family, prompt=student_prompt(item["text"], item["check"]))
                        for item, is_exam in items if is_exam]
                random.Random(settings["exam_seed"]).shuffle(exam)
                _write_jsonl(hidden, exam[len(exam) // 2:])
                _write_jsonl(visible, exam[:len(exam) // 2])  # written last: its presence marks a complete exam
            exam = _read_jsonl(visible) + _read_jsonl(hidden)
            exam_keys = {r["subject"] for r in exam} | {_norm_text(r["text"]) for r in exam}
            # Exam items, and copies of their text elsewhere in the set, are never queued.
            pool = [item for item, is_exam in items
                    if not is_exam and not {item["subject"], _norm_text(item["text"])} & exam_keys]
            added = duplicates = 0
            seen = set()
            for item in pool:
                text = _norm_text(item["text"])
                fp, version = fingerprint(family, item["subject"], item["text"], item["check"])
                known = ledger.get(fp) is not None
                if not known and text in seen:
                    duplicates += 1
                    continue
                seen.add(text)
                added += not known and ledger.add(
                    {"fingerprint": fp, "kind": family, "family": family, "subject": item["subject"],
                     "input_version": version, "source": family, "check": item["check"],
                     "payload": {"prompt": student_prompt(item["text"], item["check"])}})
            result[family] = {"tasks": added, "exam_visible": len(_read_jsonl(visible)),
                              "exam_hidden": len(_read_jsonl(hidden)), "duplicates": duplicates}
        sets.mkdir(parents=True, exist_ok=True)
        manifest_path.write_text(json.dumps(manifest, indent=1), encoding="utf-8")
    finally:
        ledger.close()
    return result
