"""Tests for memory.py (self-learning phase 2, the memory store). Temp folders only: no network or GPU."""
import json
import os
import subprocess
import sys
import tempfile
import time
import unittest
from pathlib import Path

import learning
import memory

from tests import ENGINE as HERE


class MemoryTests(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.folder = Path(self._tmp.name)
        self.addCleanup(self._tmp.cleanup)
        self.settings = dict(learning.DEFAULTS)

    def memory(self) -> "memory.Memory":
        mem = memory.Memory(self.folder)
        self.addCleanup(mem.close)
        return mem

    def test_add_search_edit_delete(self):
        mem = self.memory()
        a = mem.add("fact", "Sam lives in Leeds and works nights", "said so")
        b = mem.add("decision", "Use SQLite for the memory store", "it is in the standard library")
        self.assertIsInstance(a, int)
        self.assertEqual([i["text"] for i in mem.search("where does he live? Leeds", 5)],
                         ["Sam lives in Leeds and works nights"])
        mem.edit(a, "Sam lives in York")
        self.assertEqual(mem.search("Leeds", 5), [])
        found = mem.search("York", 5)
        self.assertEqual((found[0]["id"], found[0]["reason"]), (a, "said so"))
        mem.edit(b, "Use SQLite with FTS5 for the memory store", "built in")
        self.assertEqual(mem.search("FTS5", 5)[0]["reason"], "built in")
        mem.delete(a)
        self.assertEqual(mem.search("York", 5), [])
        self.assertEqual([i["id"] for i in mem.items()], [b])
        with self.assertRaises(ValueError):
            mem.add("mood", "tired today")
        with self.assertRaises(KeyError):
            mem.delete(a)

    def test_delete_bumps_version_and_item_is_gone_from_blocks(self):
        mem = self.memory()
        self.assertEqual(mem.version(), 0)
        pid = mem.add("preference", "Prefers answers in plain British English")
        mem.add("fact", "Owns a cat called Biscuit")
        self.assertEqual(mem.version(), 2)
        self.assertIn("British English", memory.about_block(mem, self.settings))
        self.assertIn("British English", memory.relevant_block(mem, "British English please", self.settings))
        mem.delete(pid)
        self.assertEqual(mem.version(), 3)
        self.assertNotIn("British English", memory.about_block(mem, self.settings))
        self.assertEqual(memory.relevant_block(mem, "British English please", self.settings), "")
        mem.close()
        reopened = self.memory()
        self.assertEqual(reopened.version(), 3)

    def test_copy_is_skipped(self):
        mem = self.memory()
        self.assertIsNotNone(mem.add("fact", "Sam has two monitors on his desk"))
        version = mem.version()
        self.assertIsNone(mem.add("fact", "sam has two monitors on his desk."))
        self.assertEqual((len(mem.items()), mem.version()), (1, version))

    def test_fts_syntax_in_query_is_literal(self):
        mem = self.memory()
        mem.add("fact", "alpha beta gamma")  # words of 3+ characters: shorter ones are no search term
        self.assertEqual(len(mem.search('"alpha OR beta*" NEAR(', 5)), 1)
        self.assertEqual(mem.search("?!... ()", 5), [])
        self.assertEqual(mem.search("", 5), [])

    def test_long_query_is_capped_and_still_finds(self):
        mem = self.memory()
        mem.add("decision", "Use SQLite for the memory store")
        query = "SQLite " + " ".join(f"word{i}" for i in range(5000))
        start = time.perf_counter()
        found = mem.search(query, 5)
        self.assertLess(time.perf_counter() - start, 1.0)
        self.assertEqual([i["text"] for i in found], ["Use SQLite for the memory store"])
        mem.add("fact", "Sam keeps bees")  # its only word sits past the first search_max_terms terms: not searched
        self.assertEqual(mem.search(query + " bees", 5)[0]["text"], "Use SQLite for the memory store")
        self.assertEqual(len(mem.search(query + " bees", 5)), 1)

    def test_about_block_respects_char_cap(self):
        mem = self.memory()
        self.assertEqual(memory.about_block(mem, self.settings), "")
        for n in range(40):
            mem.add("fact", f"Numbered fact {n} item{n} " + "x" * n)
        mem.add("decision", "Decisions are in the about block too")
        settings = {**self.settings, "memory_recall_chars": 200}
        block = memory.about_block(mem, settings)
        self.assertTrue(block.startswith("ABOUT THE USER\n- Decisions are in the about block too"))  # newest first, every kind
        self.assertLessEqual(len(block), 200)
        self.assertIn("item39", block)
        self.assertNotIn("item0 ", block)

    def test_wants_remembered(self):
        for asks in ("Remember this for later", "please commit that to memory", "Don't forget my sister's birthday",
                     "keep in mind I use Linux", "Note that the server is in Leeds", "save this", "From now on, answer in metric",
                     "dont let me forget the meeting", "make a note of it", "for future reference, I'm vegetarian",
                     "Don’t forget my birthday", "save it to memory", "note it down", "please store this"):
            self.assertTrue(memory.wants_remembered(asks), asks)
        for plain in ("what database should the cache use", "the notebook is on the desk", "I saved the file", ""):
            self.assertFalse(memory.wants_remembered(plain), plain)

    def test_extractor_garbage_saves_nothing(self):
        mem = self.memory()
        for reply in ("no json here", "[1, {", '{"kind": "fact"}', '[{"kind": "mood", "text": "sad"}, {"kind": "fact"},'
                      ' {"kind": "fact", "text": "  "}, "loose string", 3]'):
            self.assertEqual(memory.save_extracted(mem, memory.parse_extracted(reply)), 0, reply)
        self.assertEqual(mem.items(), [])
        good = memory.parse_extracted('Sure: [1, 2] then [{"kind": "decision", "text": "Ship on Friday", '
                                      '"reason": "the client asked"}]')
        self.assertEqual(good, [{"kind": "decision", "text": "Ship on Friday", "reason": "the client asked"}])

    def test_extractor_skips_reworded_copy(self):
        mem = self.memory()
        mem.add("preference", "The user prefers short answers without bullet points")
        items = memory.parse_extracted('[{"kind": "preference", "text": "User prefers short answers without bullet '
                                       'points"}, {"kind": "fact", "text": "Uses Windows 11 at home"}]')
        self.assertEqual(memory.save_extracted(mem, items), 1)
        self.assertEqual(len(mem.items()), 2)

    def pc(self, name: str) -> "memory.Memory":
        folder = self.folder / name
        folder.mkdir()
        mem = memory.Memory(folder)
        self.addCleanup(mem.close)
        return mem

    @staticmethod
    def sync(here: "memory.Memory", primary: "memory.Memory") -> None:
        """One sync as the app does it: here's export into the primary, the primary's merged export back here."""
        primary.import_records(here.export())
        here.import_records(primary.export())

    @staticmethod
    def texts(mem: "memory.Memory") -> list[str]:
        return sorted(i["text"] for i in mem.items())

    def test_sync_merges_dedups_edits_and_deletes(self):
        here, primary = self.pc("here"), self.pc("primary")
        here.add("fact", "Only this PC knows Sam keeps bees")
        primary.add("fact", "Only the primary knows Sam rows on Sundays")
        here.add("preference", "Sam likes strong green tea")
        primary.add("preference", "sam likes strong green tea.")
        self.sync(here, primary)
        self.sync(here, primary)  # the tombstone of the losing copy reaches both
        both = ["Only the primary knows Sam rows on Sundays", "Only this PC knows Sam keeps bees", "Sam likes strong green tea"]
        self.assertEqual([t.lower().rstrip(".") for t in self.texts(here)], [t.lower() for t in both])
        self.assertEqual(self.texts(here), self.texts(primary))  # the same copy (the smaller uid) kept on both
        self.assertEqual({i["uid"] for i in here.items()}, {i["uid"] for i in primary.items()})
        # an edit on the primary and a delete here both reach the other PC; the newer change wins
        bees = next(i for i in here.items() if "bees" in i["text"])
        rows = next(i for i in primary.items() if "rows" in i["text"])
        time.sleep(0.01)
        primary.edit(rows["id"], "Sam rows on Saturdays now")
        here.delete(bees["id"])
        version = here.version()
        self.sync(here, primary)
        self.assertIn("Sam rows on Saturdays now", self.texts(here))
        self.assertNotIn("bees", " ".join(self.texts(primary)))
        self.assertEqual(primary.search("bees", 5), [])
        self.assertEqual(here.search("Saturdays", 5)[0]["text"], "Sam rows on Saturdays now")
        self.assertGreater(here.version(), version)
        # a deleted item stays deleted: an older copy of it does not bring it back, and nothing changes on a second sync
        self.assertEqual(here.import_records([{**r, "deleted": False, "text": "Sam keeps bees", "updated": r["updated"] - 60}
                                              for r in primary.export() if r["uid"] == bees["uid"]]), 0)
        self.assertEqual((primary.import_records(here.export()), here.import_records(primary.export())), (0, 0))
        # a delete leaves no text behind, and a new item may say what a deleted one said
        self.assertTrue(all(r["text"] == "" for r in here.export() if r["deleted"]))
        self.assertIsNotNone(here.add("fact", "Only this PC knows Sam keeps bees"))

    def test_change_beats_a_version_from_a_clock_ahead(self):
        from unittest import mock
        for change in ("edit", "delete"):
            with self.subTest(change):
                a, b = self.pc("a-" + change), self.pc("b-" + change)
                with mock.patch.object(memory.time, "time", return_value=time.time() + 3600):  # A's clock is an hour ahead
                    a.add("fact", "Sam keeps bees")
                self.sync(b, a)
                item = b.items()[0]
                b.edit(item["id"], "Sam keeps wasps now") if change == "edit" else b.delete(item["id"])
                self.sync(b, a)
                want = ["Sam keeps wasps now"] if change == "edit" else []
                self.assertEqual((self.texts(a), self.texts(b)), (want, want))

    def test_two_processes_open_an_old_store_at_once(self):
        import sqlite3
        import threading
        db = sqlite3.connect(str(self.folder / "memory.db"))
        db.executescript("""CREATE TABLE items (id INTEGER PRIMARY KEY, kind TEXT, text TEXT, reason TEXT, created REAL,
            updated REAL); INSERT INTO items VALUES (1, 'fact', 'Sam lives in Leeds', '', 1.0, 1.0);""")
        db.close()
        # both read the old columns before either adds any, as two processes starting together can
        real, gate = sqlite3.connect, threading.Barrier(2, timeout=1)

        class Racing(sqlite3.Connection):
            def execute(self, sql, *args):
                result = super().execute(sql, *args)
                if sql.startswith("PRAGMA table_info"):
                    rows = result.fetchall()
                    try:
                        gate.wait()
                    except threading.BrokenBarrierError:
                        pass  # the other one waits on the write lock: what the fix does
                    return iter(rows)
                return result

        errors, opened = [], []

        def open_store():
            try:
                opened.append(memory.Memory(self.folder))
            except Exception as e:  # noqa: BLE001 - the test reports any failure
                errors.append(e)

        from unittest import mock
        with mock.patch.object(memory.sqlite3, "connect", lambda *a, **k: real(*a, factory=Racing, check_same_thread=False, **k)):
            threads = [threading.Thread(target=open_store) for _ in range(2)]
            for t in threads:
                t.start()
            for t in threads:
                t.join(30)
        for mem in opened:
            self.addCleanup(mem.close)
        self.assertEqual(errors, [])
        self.assertEqual([i["text"] for i in opened[0].items()], ["Sam lives in Leeds"])

    def test_import_skips_what_is_not_a_record(self):
        mem = self.memory()
        good = {"uid": "a1", "kind": "fact", "text": "Sam has a red bike", "reason": "", "created": 1.0, "updated": 1.0,
                "deleted": False}
        bad = [None, "x", {**good, "uid": ""}, {**good, "uid": 5}, {**good, "kind": "mood"}, {**good, "text": 3},
               {**good, "updated": "soon"}, {**good, "created": True}, {**good, "text": "   "}, {**good, "uid": "u" * 65}]
        self.assertEqual(mem.import_records(bad), 0)
        self.assertEqual(mem.import_records([good]), 1)
        self.assertEqual([(i["uid"], i["text"]) for i in mem.items()], [("a1", "Sam has a red bike")])

    def test_store_from_before_sync_gets_uids(self):
        import sqlite3
        db = sqlite3.connect(str(self.folder / "memory.db"))
        db.executescript("""CREATE TABLE items (id INTEGER PRIMARY KEY, kind TEXT, text TEXT, reason TEXT, created REAL,
            updated REAL); CREATE VIRTUAL TABLE items_fts USING fts5(text, reason);
            CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT);
            INSERT INTO items VALUES (1, 'fact', 'Sam lives in Leeds', '', 1.0, 1.0), (2, 'fact', 'Sam has a dog', '', 2.0, 2.0);
            INSERT INTO items_fts (rowid, text, reason) VALUES (1, 'Sam lives in Leeds', ''), (2, 'Sam has a dog', '');""")
        db.commit()
        db.close()
        mem = self.memory()
        uids = [i["uid"] for i in mem.items()]
        self.assertEqual(([i["id"] for i in mem.items()], len(set(uids)), all(len(u) == 32 for u in uids)), ([1, 2], 2, True))
        self.assertEqual(mem.search("Leeds", 5)[0]["id"], 1)
        mem.close()
        self.assertEqual([i["uid"] for i in self.memory().items()], uids)  # kept on reopening

    def test_off_item_is_listed_but_never_reaches_a_model(self):
        mem = self.memory()
        bees = mem.add("fact", "Sam keeps bees on the roof")
        mem.add("fact", "Sam rows on Sundays")
        before, version = mem._get(bees)["updated"], mem.version()
        mem.set_off(bees, True)
        self.assertEqual(mem.version(), version + 1)
        self.assertGreater(mem._get(bees)["updated"], before)
        self.assertEqual([(i["text"], i["off"]) for i in mem.items()],
                         [("Sam keeps bees on the roof", True), ("Sam rows on Sundays", False)])
        self.assertNotIn("bees", memory.about_block(mem, self.settings))
        self.assertIn("Sundays", memory.about_block(mem, self.settings))
        self.assertEqual(mem.search("bees roof", 5), [])
        self.assertEqual(memory.relevant_block(mem, "bees roof", self.settings), "")
        self.assertIsNone(mem.add("fact", "Sam keeps bees on the roof"))  # still counts: "already remembered"
        mem.edit(bees, "Sam keeps bees in the garden")  # still editable, and stays off
        self.assertEqual((mem.search("garden", 5), mem._get(bees)["off"]), ([], True))
        mem.set_off(bees, False)
        self.assertIn("garden", memory.about_block(mem, self.settings))
        self.assertEqual(mem.search("garden", 5)[0]["id"], bees)
        mem.delete(bees)
        with self.assertRaises(KeyError):
            mem.set_off(bees, True)

    def test_sync_carries_off(self):
        mem = self.memory()
        rec = {"uid": "a1", "kind": "fact", "text": "Sam has a red bike", "reason": "", "created": 1.0, "updated": 1.0,
               "deleted": False}
        mem.import_records([{**rec, "off": True}])
        self.assertEqual([i["off"] for i in mem.items()], [True])
        self.assertEqual([r["off"] for r in mem.export()], [True])
        mem.import_records([{**rec, "updated": 2.0}])  # an older PC's record has no "off": on, newer wins
        self.assertEqual([i["off"] for i in mem.items()], [False])
        mem.import_records([{**rec, "off": True, "updated": 1.5}])  # older: ignored
        self.assertEqual([i["off"] for i in mem.items()], [False])

    def test_cli_off_on_and_enabled(self):
        env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}

        def run(*args):
            done = subprocess.run([sys.executable, str(HERE / "memory.py"), str(self.folder), *args],
                                  capture_output=True, text=True, cwd=str(self.folder), env=env, timeout=60)
            return done.returncode, json.loads(done.stdout) if done.returncode == 0 else done.stdout.strip()

        new_id = run("add", "fact", "Likes", "strong", "tea")[1]["id"]
        self.assertEqual(run("off", str(new_id)), (0, {"ok": True, "version": 2}))
        listed = run("list")[1]
        self.assertEqual(([i["off"] for i in listed["items"]], listed["version"], listed["enabled"]), ([True], 2, True))
        self.assertEqual(run("on", str(new_id)), (0, {"ok": True, "version": 3}))
        self.assertEqual(run("list")[1]["items"][0]["off"], False)
        self.assertEqual(run("enabled", "off"), (0, {"ok": True, "enabled": False}))
        saved = json.loads((self.folder / "settings.json").read_text(encoding="utf-8"))
        self.assertEqual((saved["memory_enabled"], saved["memory_lookup"]), (False, 5))  # other keys kept
        self.assertFalse(run("list")[1]["enabled"])
        self.assertEqual(run("enabled", "on"), (0, {"ok": True, "enabled": True}))
        for bad in (("off", "999"), ("on",), ("enabled", "maybe"), ("enabled",)):
            code, out = run(*bad)
            self.assertEqual(code, 1, bad)
            self.assertTrue(out.startswith("ERROR: "), bad)

    def test_cli_round_trip(self):
        env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}

        def run(*args):
            done = subprocess.run([sys.executable, str(HERE / "memory.py"), str(self.folder), *args],
                                  capture_output=True, text=True, cwd=str(self.folder), env=env, timeout=60)
            return done.returncode, done.stdout.strip().splitlines()

        code, out = run("add", "fact", "Likes", "strong", "tea")
        self.assertEqual(code, 0)
        new_id = json.loads(out[0])["id"]
        self.assertEqual(json.loads(run("add", "fact", "likes strong tea")[1][0]), {"id": None})
        self.assertEqual(json.loads(run("edit", str(new_id), "Likes", "green", "tea")[1][0]), {"ok": True, "version": 2})
        listed = json.loads(run("list")[1][0])
        self.assertEqual(([i["text"] for i in listed["items"]], listed["version"]), (["Likes green tea"], 2))
        self.assertEqual(json.loads(run("delete", str(new_id))[1][0]), {"ok": True, "version": 3})
        exported = json.loads(run("export")[1][0])["records"]
        self.assertEqual([(r["text"], r["deleted"]) for r in exported], [("", True)])
        sent = self.folder / "sent.json"
        sent.write_text(json.dumps({"records": [{"uid": "b2", "kind": "fact", "text": "Owns a kayak", "reason": "",
                                                 "created": 1.0, "updated": 1.0, "deleted": False}]}), encoding="utf-8")
        merged = json.loads(run("import", str(sent))[1][0])
        self.assertEqual((merged["changed"], [r["text"] for r in merged["records"]]), (1, ["", "Owns a kayak"]))
        (self.folder / "bad.json").write_text("[]", encoding="utf-8")
        for bad in (("delete", "999"), ("add", "mood", "x"), ("frobnicate",), ("edit", "x", "y"), ("delete", str(new_id)),
                    ("import", str(self.folder / "bad.json")), ("import", str(self.folder / "none.json"))):
            code, out = run(*bad)
            self.assertEqual(code, 1, bad)
            self.assertEqual(len(out), 1, bad)
            self.assertTrue(out[0].startswith("ERROR: "), bad)


if __name__ == "__main__":
    unittest.main()
