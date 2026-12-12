"""Self-learning, phase 2: the memory store. What the user has said about themselves, kept so the model can be told.

<folder>/memory.db holds items (fact | preference | decision | wording), an FTS5 index over them and a meta table.
Every add, edit and delete bumps memory_version in meta, so a personal LoRA trained on an older version is out of date.
Each item also has a uid (the same on every PC) and a deleted flag: a delete keeps the row as a tombstone (no text), so
PC-to-PC sync (export, then import on the other PC: newest updated wins per uid) carries deletes too. An item switched off
stays listed but never reaches a model; settings.json's memory_enabled false switches the whole memory off (orchestrator).
Standard library only.

CLI: python memory.py <folder> list | add <kind> <text> | edit <id> <text> | delete <id> | off <id> | on <id>
     | enabled on|off | export | import <records.json>
"""
from __future__ import annotations

import json
import re
import sqlite3
import sys
import time
import uuid
from pathlib import Path

import learning
from learning import _jaccard, _words

KINDS = ("fact", "preference", "decision", "wording")

# Memory is saved only when the user asks: the chat model's remember tool, or (when it did not call it) one quiet call with
# REMEMBER_PROMPT on a turn whose message matches TRIGGER.
TRIGGER = re.compile(r"\b(remember|memori[sz]e|commit (this |that |it )?to memory|(don[’']?t|do not|never) (let me )?forget|"
                     r"keep (this |that |it )?in mind|bear (this |that |it )?in mind|make a note|take note|note (that|this|it|down)|"
                     r"(save|store) (this|that|it)|for future reference|from now on|going forward|in (the )?future,? (always|never))\b", re.I)

REMEMBER_PROMPT = """You keep a long-term memory about the user. The conversation below ends with the user asking you to remember something.
Write what they asked you to remember, using the conversation to fill in what "this", "that" or "it" refers to.
Each memory is one short standalone sentence that makes sense months later without the conversation; keep the user's own words where you can.
Kinds: fact (true about the user), preference (how they want things done), decision (a choice they made, with their reason), wording (a verbatim sample of how they write).
Reply with ONLY a JSON array, no other text:
[{"kind": "fact|preference|decision|wording", "text": "...", "reason": "..."}]
Reply [] when the user did not actually ask you to remember anything. The conversation follows.
"""


def wants_remembered(text: str) -> bool:
    """Whether the user's message asks for something to be remembered (TRIGGER)."""
    return bool(TRIGGER.search(text or ""))


class Memory:
    """Items the user would want remembered, searchable with FTS5."""

    COLUMNS = ("id", "kind", "text", "reason", "created", "updated", "uid", "off")
    RECORD = ("uid", "kind", "text", "reason", "created", "updated", "deleted", "off")  # what sync carries (no local id)

    def __init__(self, folder: Path):
        self.settings = learning.load_settings(folder)
        self.db = sqlite3.connect(str(Path(folder) / "memory.db"))
        self.db.executescript("""
            CREATE TABLE IF NOT EXISTS items (id INTEGER PRIMARY KEY, kind TEXT, text TEXT, reason TEXT, created REAL,
                updated REAL);
            CREATE VIRTUAL TABLE IF NOT EXISTS items_fts USING fts5(text, reason);
            CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT);""")
        # a store from before sync: each item gets its uid, and nothing is deleted. Under the write lock, with the columns
        # looked at again inside it, so two processes opening an old store at once do not both add them.
        self.db.execute("BEGIN IMMEDIATE")
        have = {r[1] for r in self.db.execute("PRAGMA table_info(items)")}
        if "uid" not in have:
            self.db.execute("ALTER TABLE items ADD COLUMN uid TEXT")
        if "deleted" not in have:
            self.db.execute("ALTER TABLE items ADD COLUMN deleted INTEGER NOT NULL DEFAULT 0")
        if "off" not in have:
            self.db.execute("ALTER TABLE items ADD COLUMN off INTEGER NOT NULL DEFAULT 0")
        self.db.execute("UPDATE items SET uid = lower(hex(randomblob(16))) WHERE uid IS NULL")
        self.db.execute("CREATE UNIQUE INDEX IF NOT EXISTS items_uid ON items (uid)")
        self.db.commit()

    def close(self) -> None:
        self.db.close()

    def version(self) -> int:
        row = self.db.execute("SELECT value FROM meta WHERE key = 'memory_version'").fetchone()
        return int(row[0]) if row else 0

    def _bump(self) -> None:
        self.db.execute("INSERT OR REPLACE INTO meta VALUES ('memory_version', ?)", (str(self.version() + 1),))

    def _get(self, item_id: int) -> dict:
        row = self.db.execute(f"SELECT {', '.join(self.COLUMNS)} FROM items WHERE id = ? AND deleted = 0",
                              (item_id,)).fetchone()
        if row is None:
            raise KeyError(f"no memory item {item_id}")
        return self._item(row)

    def _item(self, row) -> dict:
        return {**dict(zip(self.COLUMNS, row)), "off": bool(row[-1])}

    def items(self) -> list[dict]:
        """Every live item, off ones too (each has "off")."""
        return [self._item(r) for r in
                self.db.execute(f"SELECT {', '.join(self.COLUMNS)} FROM items WHERE deleted = 0 ORDER BY id")]

    def _copy_of(self, text: str) -> tuple[int, str] | None:
        """The (id, uid) of a live item (off or on) text copies (word Jaccard >= memory_dup_jaccard), else None."""
        words = _words(text)
        # ponytail: scans every item; an FTS prefilter if the store ever holds many thousands
        return next(((i, u) for i, u, t in self.db.execute("SELECT id, uid, text FROM items WHERE deleted = 0")
                     if _jaccard(words, _words(t)) >= self.settings["memory_dup_jaccard"]), None)

    def add(self, kind: str, text: str, reason: str = "") -> int | None:
        """The new item's id, or None when it copies an existing item (word Jaccard >= memory_dup_jaccard)."""
        text = text.strip()
        if kind not in KINDS:
            raise ValueError(f"kind must be one of {', '.join(KINDS)}, not {kind!r}")
        if not text:
            raise ValueError("empty text")
        if self._copy_of(text):
            return None
        now = time.time()
        item_id = self.db.execute("INSERT INTO items (kind, text, reason, created, updated, uid) VALUES (?, ?, ?, ?, ?, ?)",
                                  (kind, text, reason, now, now, uuid.uuid4().hex)).lastrowid
        self.db.execute("INSERT INTO items_fts (rowid, text, reason) VALUES (?, ?, ?)", (item_id, text, reason))
        self._bump()
        self.db.commit()
        return item_id

    def edit(self, item_id: int, text: str, reason: str | None = None) -> None:
        """Replace an item's text (and its reason, unless reason is None)."""
        text = text.strip()
        if not text:
            raise ValueError("empty text")
        reason = self._get(item_id)["reason"] if reason is None else reason
        # max(): a change here beats the version it replaced, even one stamped by a PC whose clock runs ahead
        self.db.execute("UPDATE items SET text = ?, reason = ?, updated = max(?, updated + 1e-3) WHERE id = ?",
                        (text, reason, time.time(), item_id))
        self.db.execute("UPDATE items_fts SET text = ?, reason = ? WHERE rowid = ?", (text, reason, item_id))
        self._bump()
        self.db.commit()

    def delete(self, item_id: int) -> None:
        self._get(item_id)
        self._tombstone(item_id, time.time())
        self._bump()
        self.db.commit()

    def set_off(self, item_id: int, off: bool) -> None:
        """Switches an item off (kept, listed, but never given to a model) or back on."""
        self._get(item_id)
        self.db.execute("UPDATE items SET off = ?, updated = max(?, updated + 1e-3) WHERE id = ?",
                        (bool(off), time.time(), item_id))
        self._bump()
        self.db.commit()

    def _tombstone(self, item_id: int, when: float) -> None:
        """The item's text goes; its row stays (deleted), so sync tells the other PC."""
        # ponytail: tombstones are kept forever; prune ones older than every PC's last sync if the store grows large
        self.db.execute("UPDATE items SET text = '', reason = '', deleted = 1, updated = max(?, updated + 1e-3) "
                        "WHERE id = ?", (when, item_id))
        self.db.execute("DELETE FROM items_fts WHERE rowid = ?", (item_id,))

    def export(self) -> list[dict]:
        """Every record, tombstones included, for the other PC's import."""
        return [{**dict(zip(self.RECORD, r)), "deleted": bool(r[-2]), "off": bool(r[-1])} for r in
                self.db.execute(f"SELECT {', '.join(self.RECORD)} FROM items ORDER BY id")]

    def import_records(self, records: list) -> int:
        """Merges another PC's export; how many items changed here. Per uid the newer updated wins (a tombstone too).
        A record new here that copies a live item here (two PCs remembering the same thing before their first sync)
        keeps the smaller uid of the two, on both PCs alike: the other becomes a tombstone."""
        # ponytail: the write lock is held from the first change to the commit, through each _copy_of scan; a first sync
        # of many thousands of items could outlast another process's 5 s busy timeout. Scan before writing if that bites.
        changed = 0
        for r in records:
            if not (isinstance(r, dict) and isinstance(r.get("uid"), str) and 0 < len(r["uid"]) <= 64
                    and r.get("kind") in KINDS and isinstance(r.get("text"), str)
                    and isinstance(r.get("reason", ""), str)
                    and all(type(r.get(k)) in (int, float) for k in ("created", "updated"))):
                continue  # not a record: skipped
            dead, off = bool(r.get("deleted")), bool(r.get("off", False))  # an older PC's record has no "off": on
            text, reason, updated = ("", "", r["updated"]) if dead else (r["text"].strip(), r.get("reason", ""), r["updated"])
            if not dead and not text:
                continue
            row = self.db.execute("SELECT id, updated FROM items WHERE uid = ?", (r["uid"],)).fetchone()
            if row is None and not dead and (copy := self._copy_of(text)):
                if r["uid"] < copy[1]:
                    self._tombstone(copy[0], max(time.time(), updated + 1e-3))
                else:  # the copy here stays; this one is known as deleted, which the other PC takes on its next sync
                    dead, text, reason, updated = True, "", "", max(time.time(), updated + 1e-3)
            if row is None:
                item_id = self.db.execute("INSERT INTO items (kind, text, reason, created, updated, uid, deleted, off) "
                                          "VALUES (?, ?, ?, ?, ?, ?, ?, ?)", (r["kind"], text, reason, r["created"],
                                                                            updated, r["uid"], dead, off)).lastrowid
            elif updated > row[1]:
                item_id = row[0]
                self.db.execute("UPDATE items SET kind = ?, text = ?, reason = ?, created = ?, updated = ?, deleted = ?, "
                                "off = ? WHERE id = ?", (r["kind"], text, reason, r["created"], updated, dead, off, item_id))
                self.db.execute("DELETE FROM items_fts WHERE rowid = ?", (item_id,))
            else:
                continue
            if not dead:
                self.db.execute("INSERT INTO items_fts (rowid, text, reason) VALUES (?, ?, ?)", (item_id, text, reason))
            changed += 1
        if changed:
            self._bump()
        self.db.commit()
        return changed

    def search(self, query: str, limit: int) -> list[dict]:
        """Items switched on matching any search term of query (learning.search_terms), best first. Each word is
        quoted, so FTS syntax in query is literal."""
        words = learning.search_terms(query, self.settings)
        if not words:
            return []
        match = " OR ".join(f'"{w}"' for w in words)
        cols = ", ".join("items." + c for c in self.COLUMNS)
        rows = self.db.execute(f"SELECT {cols} FROM items_fts JOIN items ON items.id = items_fts.rowid "
                               "WHERE items_fts MATCH ? AND items.off = 0 ORDER BY rank LIMIT ?", (match, limit))
        return [self._item(r) for r in rows]


def about_block(mem: Memory, settings: dict) -> str:
    """ABOUT THE USER: every item (switched on) the user asked to be remembered, newest first, at most memory_recall_chars in all; ""
    when none."""
    block = ""
    for item in sorted((i for i in mem.items() if not i["off"]),
                       key=lambda i: (i["updated"], i["id"]), reverse=True):
        longer = (block or "ABOUT THE USER") + "\n- " + item["text"]
        if len(longer) > settings["memory_recall_chars"]:
            break
        block = longer
    return block


def relevant_block(mem: Memory, query: str, settings: dict) -> str:
    """RELEVANT MEMORY (the memory search tool): the top memory_lookup items matching query; "" when none."""
    found = mem.search(query, settings["memory_lookup"])
    lines = [f"- ({i['kind']}) {i['text']}" + (f" (reason: {i['reason']})" if i["reason"] else "") for i in found]
    return "\n".join(["RELEVANT MEMORY", *lines]) if lines else ""


def parse_extracted(reply: str) -> list[dict]:
    """The last JSON array in reply, keeping entries with a known kind and non-empty text; [] when there is none."""
    decoder, last, pos = json.JSONDecoder(), None, 0
    while (pos := reply.find("[", pos)) != -1:
        try:
            value, end = decoder.raw_decode(reply, pos)
        except ValueError:
            pos += 1
            continue
        if isinstance(value, list):
            last = value
        pos = end
    kept = []
    for entry in last or []:
        if (isinstance(entry, dict) and entry.get("kind") in KINDS and isinstance(entry.get("text"), str)
                and entry["text"].strip()):
            reason = entry.get("reason")
            kept.append({"kind": entry["kind"], "text": entry["text"].strip(),
                         "reason": reason if isinstance(reason, str) else ""})
    return kept


def save_extracted(mem: Memory, items: list[dict]) -> int:
    """Adds each item; how many were saved (copies are skipped)."""
    return sum(mem.add(i["kind"], i["text"], i.get("reason", "")) is not None for i in items)


def _cli(argv: list[str]) -> dict:
    if len(argv) < 2:
        raise ValueError("usage: python memory.py <folder> list | add <kind> <text> | edit <id> <text> | delete <id>"
                         " | off <id> | on <id> | enabled on|off | export | import <records.json>")
    mem = Memory(Path(argv[0]))
    try:
        command, args = argv[1], argv[2:]
        if command == "list" and not args:
            return {"items": mem.items(), "version": mem.version(), "enabled": bool(mem.settings["memory_enabled"])}
        if command == "add" and len(args) >= 2:
            return {"id": mem.add(args[0], " ".join(args[1:]))}
        if command == "edit" and len(args) >= 2:
            mem.edit(int(args[0]), " ".join(args[1:]))
            return {"ok": True, "version": mem.version()}
        if command == "delete" and len(args) == 1:
            mem.delete(int(args[0]))
            return {"ok": True, "version": mem.version()}
        if command in ("off", "on") and len(args) == 1:
            mem.set_off(int(args[0]), command == "off")
            return {"ok": True, "version": mem.version()}
        if command == "enabled" and args in (["on"], ["off"]):  # the whole memory; Memory() made settings.json if missing
            path = Path(argv[0]) / "settings.json"
            saved = json.loads(path.read_text(encoding="utf-8"))
            saved["memory_enabled"] = args[0] == "on"
            path.write_text(json.dumps(saved, indent=2), encoding="utf-8")
            return {"ok": True, "enabled": saved["memory_enabled"]}
        if command == "export" and not args:
            return {"records": mem.export()}
        if command == "import" and len(args) == 1:  # a file of {"records": [...]}; answers the merged store's export
            sent = json.loads(Path(args[0]).read_text(encoding="utf-8"))
            if not isinstance(sent, dict) or not isinstance(sent.get("records"), list):
                raise ValueError('send {"records": [...]}')
            return {"changed": mem.import_records(sent["records"]), "records": mem.export()}
        raise ValueError(f"unknown command or wrong arguments: {' '.join(argv[1:])}")
    finally:
        mem.close()


if __name__ == "__main__":
    try:
        print(json.dumps(_cli(sys.argv[1:])))
    except (ValueError, KeyError, OSError, sqlite3.Error) as e:
        print(f"ERROR: {e.args[0] if isinstance(e, KeyError) else e}")
        sys.exit(1)
