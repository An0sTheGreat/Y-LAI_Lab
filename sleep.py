"""Self-learning, phase 3: the sleep step. Sort the work log into piles, keep verified successes in the example set
(examples.db), and build each night's training set (nights/<night>/{train,heldout}.jsonl).

Files in the learning folder: examples.db, skill_notes.jsonl (failed then fixed), parked.jsonl (failed, never fixed:
for the teacher). The exam (both halves) and the general-ability set are never trained on. Standard library only.
"""
from __future__ import annotations

import json
import random
import sqlite3
from pathlib import Path

import learning

VERIFIED = {(3, "known_answer"), (1, "tests")}  # (rank, name) of the graders whose pass is a verified success


def _verified(row: dict) -> bool:
    grader = row.get("grader") or {}
    return row.get("verdict") == "pass" and (grader.get("rank"), grader.get("name")) in VERIFIED


def _trim(row: dict) -> str:
    """The shortest working path: a code reply becomes just its passing code block; any other reply is kept as given."""
    if row["grader"]["name"] == "tests":
        return "```python\n" + learning.extract_code(row["reply"]).rstrip("\n") + "\n```"
    return row["reply"]


def _append_new(path: Path, rows: list[dict], key: str = "fingerprint") -> int:
    """Append the rows whose key is not in the file yet; the number appended."""
    seen = {r[key] for r in learning._read_jsonl(path)}
    fresh = [r for r in rows if r[key] not in seen and not seen.add(r[key])]
    learning._append_lines(path, [json.dumps(r) for r in fresh])
    return len(fresh)


# ---- the example set

class Examples:
    """Verified examples, unique by (fingerprint, reply). Every example of the first night that produced any is an
    anchor, kept forever. version() only grows."""

    COLUMNS = ("id", "fingerprint", "family", "prompt", "reply", "grader", "source", "night", "anchor")

    def __init__(self, folder: Path):
        Path(folder).mkdir(parents=True, exist_ok=True)
        self.db = sqlite3.connect(str(Path(folder) / "examples.db"))
        self.db.execute("""CREATE TABLE IF NOT EXISTS examples (id INTEGER PRIMARY KEY AUTOINCREMENT, fingerprint TEXT,
            family TEXT, prompt TEXT, reply TEXT, grader TEXT, source TEXT, night INTEGER, anchor INTEGER,
            UNIQUE (fingerprint, reply))""")
        self.db.commit()

    def close(self) -> None:
        self.db.close()

    def add(self, fingerprint: str, family: str, prompt: str, reply: str, grader: str, source: str, night: int) -> bool:
        """False when this fingerprint already has this reply."""
        with self.db:
            (first,) = self.db.execute("SELECT MIN(night) FROM examples").fetchone()
            cur = self.db.execute("INSERT OR IGNORE INTO examples VALUES (NULL, ?, ?, ?, ?, ?, ?, ?, ?)",
                                  (fingerprint, family, prompt, reply, grader, source, night,
                                   int(first is None or first == night)))
        return cur.rowcount == 1

    def version(self) -> int:
        return self.db.execute("SELECT COALESCE(MAX(id), 0) FROM examples").fetchone()[0]

    def _select(self, where: str, args: tuple = ()) -> list[dict]:
        cols = ", ".join(self.COLUMNS)
        return [dict(zip(self.COLUMNS, r)) for r in self.db.execute(f"SELECT {cols} FROM examples WHERE {where} "
                                                                   "ORDER BY id", args)]

    def new_since(self, night: int) -> list[dict]:
        return self._select("night >= ?", (night,))

    def older(self, before_night: int) -> list[dict]:
        return self._select("night < ?", (before_night,))

    def anchors(self) -> list[dict]:
        return self._select("anchor = 1")


# ---- the sorter

def sort_log(folder: Path, since: float, night: int) -> dict:
    """Sort the log rows from `since` on (spec "The sleep step"): verified successes, trimmed, go to the example set; a
    fingerprint that failed (at any time) and then passed in the window becomes one row of skill_notes.jsonl; tasks the
    ledger parked go to parked.jsonl; everything else stays in the log. Running it again adds nothing new."""
    folder = Path(folder)
    rows = sorted(learning.WorkLog(folder).rows(bad=[]), key=lambda r: r.get("time", 0))
    piles = {"verified": 0, "examples_added": 0, "skill_notes": 0, "parked": 0, "left_in_log": 0}
    notes, failed = [], {}
    examples = Examples(folder)
    try:
        for row in rows:
            fp, recent = row.get("fingerprint"), row.get("time", 0) >= since
            if row.get("verdict") != "pass":
                failed[fp] = row
            elif fp in failed and recent:
                notes.append({"fingerprint": fp, "family": row["family"], "prompt": row["goal"],
                              "failing_reply": failed.pop(fp)["reply"], "passing_reply": row["reply"],
                              "time": row["time"]})
            else:
                failed.pop(fp, None)
            if not recent:
                continue
            if _verified(row):
                piles["verified"] += 1
                piles["examples_added"] += examples.add(fp, row["family"], row["goal"], _trim(row),
                                                        row["grader"]["name"], "student", night)
            else:
                piles["left_in_log"] += 1
    finally:
        examples.close()
    ledger = learning.Ledger(folder / "ledger.db")
    try:
        parked = [{"fingerprint": t["fingerprint"], "family": t["family"], "prompt": t["payload"]["prompt"],
                   "check": t["check"], "attempts": t["attempts"]} for t in ledger.all() if t["state"] == "parked"]
    finally:
        ledger.close()
    piles["skill_notes"] = _append_new(folder / "skill_notes.jsonl", notes)
    piles["parked"] = _append_new(folder / "parked.jsonl", parked)
    return piles


# ---- the dataset builder

def _exam_keys(folder: Path) -> set[str]:
    """Fingerprints and normalised prompts and texts of every exam item, both halves, all families."""
    keys = set()
    for path in folder.glob("exam/*/*.jsonl"):
        for r in learning._read_jsonl(path):
            keys |= {learning.fingerprint(path.parent.name, r["subject"], r["text"], r["check"])[0],
                     learning._norm_text(r["prompt"]), learning._norm_text(r["text"])}
    return keys


def _general_keys(folder: Path, settings: dict) -> set[str]:
    """The same keys for the fallback general set: queued BBH tasks of the general_bbh_tasks (subjects "<task>/<i>")."""
    ledger = learning.Ledger(folder / "ledger.db")
    try:
        tasks = [t for t in ledger.all()
                 if t["family"] == "bbh" and t["subject"].split("/")[0] in settings["general_bbh_tasks"]]
    finally:
        ledger.close()
    return {k for t in tasks for k in (t["fingerprint"], learning._norm_text(t["payload"]["prompt"]),
                                       learning._norm_text(t["payload"].get("text", t["payload"]["prompt"])))}


def _hits(example: dict, keys: set[str]) -> bool:
    return example["fingerprint"] in keys or learning._norm_text(example["prompt"]) in keys


def _even(examples: list[dict], cap: int, rng: random.Random) -> list[dict]:
    """Up to `cap` examples taken round-robin across families (by name), at random within each family."""
    by_family: dict = {}
    for e in examples:
        by_family.setdefault(e["family"], []).append(e)
    queues = [rng.sample(group, len(group)) for _, group in sorted(by_family.items())]
    picked = []
    while queues and len(picked) < cap:
        for queue in queues:
            if len(picked) < cap:
                picked.append(queue.pop())
        queues = [q for q in queues if q]
    return picked


def build_dataset(folder: Path, night: int, settings: dict, rng: random.Random) -> tuple[Path, Path, dict]:
    """This night's new examples (one per fingerprint, the latest), capped at train_cap evenly across families;
    heldout_fraction of them held out, never trained on; mixed with older examples (replay_fraction x the new count) and
    anchors (anchor_fraction x the new count), none sharing a held-out fingerprint. General-set items are left out
    before sampling. Raises ValueError, writing nothing, when any example in reach is an exam item."""
    folder = Path(folder)
    exam, general = _exam_keys(folder), _general_keys(folder, settings)
    examples = Examples(folder)
    try:
        new, older, anchors = examples.new_since(night), examples.older(night), examples.anchors()
        version = examples.version()
    finally:
        examples.close()
    leaked = [e for e in new + older if _hits(e, exam)]
    if leaked:
        raise ValueError(f"exam item in the example set (fingerprint {leaked[0]['fingerprint']}): refusing to build")
    excluded = {e["id"] for e in new + older if _hits(e, general)}
    new = list({e["fingerprint"]: e for e in new if e["id"] not in excluded}.values())
    picked = _even(new, settings["train_cap"], rng)
    heldout = rng.sample(picked, round(len(picked) * settings["heldout_fraction"]))
    held_fps = {e["fingerprint"] for e in heldout}
    train = [e for e in picked if e["fingerprint"] not in held_fps]
    used = {e["id"] for e in picked}
    anchor_pool = [e for e in anchors if e["id"] not in used | excluded and e["fingerprint"] not in held_fps]
    anchor_ids = {e["id"] for e in anchor_pool}
    replay_pool = [e for e in older if e["id"] not in used | excluded | anchor_ids and e["fingerprint"] not in held_fps]
    replay = rng.sample(replay_pool, min(round(len(picked) * settings["replay_fraction"]), len(replay_pool)))
    anchored = rng.sample(anchor_pool, min(round(len(picked) * settings["anchor_fraction"]), len(anchor_pool)))
    train += replay + anchored
    rng.shuffle(train)
    slipped = [e for e in train + heldout if _hits(e, exam) or _hits(e, general)]
    if slipped:  # cannot happen after the filters above; the last guard before anything is written
        raise ValueError(f"exam or general item in the dataset (fingerprint {slipped[0]['fingerprint']})")

    def rows(chosen: list[dict]) -> list[dict]:
        return [{"messages": [{"role": "user", "content": e["prompt"]}, {"role": "assistant", "content": e["reply"]}],
                 "family": e["family"], "fingerprint": e["fingerprint"]} for e in chosen]

    out = folder / "nights" / str(night)
    train_path, heldout_path = out / "train.jsonl", out / "heldout.jsonl"
    learning._write_jsonl(train_path, rows(train))
    learning._write_jsonl(heldout_path, rows(heldout))
    by_family: dict = {}
    for e in picked:
        by_family[e["family"]] = by_family.get(e["family"], 0) + 1
    return train_path, heldout_path, {"new": len(picked), "train": len(train), "heldout": len(heldout),
                                      "replay": len(replay), "anchors": len(anchored), "excluded_general": len(excluded),
                                      "new_by_family": by_family, "examples_version": version}
