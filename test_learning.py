"""Tests for learning.py (self-learning phase 1). Temp folders and fakes only: no network, GPU or sandbox."""
import json
import tempfile
import unittest
from pathlib import Path

import learning

DAY = 86400.0


def answer_task(fp: str, family: str = "gsm8k", source: str = "gsm8k", kind: str | None = None) -> dict:
    return {"fingerprint": fp, "kind": kind or family, "family": family, "subject": fp, "input_version": "v" + fp,
            "source": source, "payload": {"prompt": "What is 2+2?"}, "check": {"type": "answer", "answer": "4"}}


class TempFolder(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.folder = Path(self._tmp.name)
        self.addCleanup(self._tmp.cleanup)

    def ledger(self) -> "learning.Ledger":
        ledger = learning.Ledger(self.folder / "ledger.db")
        self.addCleanup(ledger.close)
        return ledger


class SettingsLedgerWorkLog(TempFolder):
    def test_settings_defaults_written_and_user_values_win(self):
        settings = learning.load_settings(self.folder)
        self.assertEqual(settings, learning.DEFAULTS)
        written = json.loads((self.folder / "settings.json").read_text(encoding="utf-8"))
        self.assertEqual(written, learning.DEFAULTS)
        (self.folder / "settings.json").write_text(json.dumps({"retry_cap": 5}), encoding="utf-8")
        settings = learning.load_settings(self.folder)
        self.assertEqual(settings["retry_cap"], 5)
        self.assertEqual(settings["recheck_days"], [1, 7, 30])

    def test_ledger_add_refuses_known_fingerprint(self):
        ledger = self.ledger()
        self.assertTrue(ledger.add(answer_task("a")))
        self.assertFalse(ledger.add(answer_task("a")))
        task = ledger.get("a")
        self.assertEqual((task["state"], task["attempts"], task["check"]), ("queued", 0, {"type": "answer", "answer": "4"}))
        self.assertIsNone(ledger.get("missing"))
        self.assertEqual(len(ledger.all()), 1)

    def test_pass_schedules_rechecks_1_7_30_days(self):
        ledger, settings, t = self.ledger(), dict(learning.DEFAULTS), 1_000_000.0
        ledger.add(answer_task("a"))
        ledger.record("a", "pass", t, settings)
        task = ledger.get("a")
        self.assertEqual((task["state"], task["next_due"], task["due_reason"]), ("passed", t + DAY, "recheck"))
        self.assertEqual(ledger.due(t + DAY - 1), [])
        self.assertEqual([d["fingerprint"] for d in ledger.due(t + DAY)], ["a"])
        ledger.record("a", "pass", t + DAY, settings)
        self.assertEqual(ledger.get("a")["next_due"], t + 7 * DAY)
        ledger.record("a", "pass", t + 7 * DAY, settings)
        self.assertEqual(ledger.get("a")["next_due"], t + 30 * DAY)
        ledger.record("a", "pass", t + 30 * DAY, settings)
        task = ledger.get("a")
        self.assertEqual((task["state"], task["next_due"], task["passes"], task["attempts"]), ("passed", None, 4, 4))
        self.assertEqual(ledger.due(t + 1000 * DAY), [])

    def test_fail_retries_then_parks_at_cap(self):
        ledger, settings, t = self.ledger(), dict(learning.DEFAULTS), 1_000_000.0
        ledger.add(answer_task("a"))
        ledger.record("a", "fail", t, settings)
        task = ledger.get("a")
        self.assertEqual((task["state"], task["next_due"], task["due_reason"]), ("failed", t + DAY, "retry"))
        ledger.record("a", "fail", t + DAY, settings)
        self.assertEqual(ledger.get("a")["state"], "failed")
        ledger.record("a", "fail", t + 2 * DAY, settings)
        task = ledger.get("a")
        self.assertEqual((task["state"], task["next_due"], task["attempts"], task["last_verdict"]),
                         ("parked", None, 3, "fail"))
        self.assertEqual(ledger.due(t + 1000 * DAY), [])

    def test_worklog_rows_span_days_in_order(self):
        log = learning.WorkLog(self.folder)
        log.append({"time": 2 * DAY + 5, "n": 3})
        log.append({"time": 0.0, "n": 1})
        log.append({"time": 0.0 + 60, "n": 2})
        self.assertEqual(sorted(p.name for p in (self.folder / "log").iterdir()), ["1970-01-01.jsonl", "1970-01-03.jsonl"])
        self.assertEqual([r["n"] for r in learning.WorkLog(self.folder).rows()], [1, 2, 3])


GSM8K_TRAIN = [{"question": "Tom has 3 apples and buys 4. How many?", "answer": "3+4=7\n#### 7"},
               {"question": "A farm sells 1,000 eggs and 200 more. How many?", "answer": "so\n#### 1,200"},
               {"question": "  tom has 3 APPLES and buys 4.   How many?", "answer": "#### 7"},  # duplicate of row 0
               {"question": "Sam reads 5 pages a day for 6 days. How many pages?", "answer": "#### 30"}]  # exam copy
GSM8K_TEST = [{"question": "Sam reads 5 pages a day for 6 days. How many pages?", "answer": "#### 30"},
              {"question": "Ann has 9 pens and loses 2. How many left?", "answer": "#### 7"}]
MBPP_IDS = [1, 2, 11, 12, 13, 510, 511]


def jsonl(rows: list[dict]) -> bytes:
    return "".join(json.dumps(r) + "\n" for r in rows).encode()


def mbpp_row(i: int) -> dict:
    return {"task_id": i, "text": f"Write a function f{i} that returns {i}.", "code": f"def f{i}():\n    return {i}",
            "test_list": [f"assert f{i}() == {i}", f"assert f{i}() > -1", f"assert f{i}() != None"],
            "test_setup_code": "", "challenge_test_list": []}


def fake_files(gsm8k_train: list[dict] = GSM8K_TRAIN) -> dict:
    files = {}
    for source in learning.SOURCES:
        for url in source["urls"]:
            if source["family"] == "gsm8k":
                files[url] = jsonl(gsm8k_train if url.endswith("train.jsonl") else GSM8K_TEST)
            elif source["family"] == "bbh":
                task = url.rsplit("/", 1)[1][:-len(".json")]
                files[url] = json.dumps({"examples": [{"input": f"{task} puzzle number {i}", "target": "(A)"}
                                                      for i in range(10)]}).encode()
            else:
                files[url] = jsonl([mbpp_row(i) for i in MBPP_IDS])
    return files


class Importer(TempFolder):
    NOW = 1_800_000_000.0

    def run_import(self, folder: Path | None = None, files: dict | None = None) -> dict:
        files = files or fake_files()
        return learning.import_sets(folder or self.folder, fetch=lambda url: files[url], now=self.NOW)

    def exam_rows(self, folder: Path, family: str, half: str) -> list[dict]:
        path = folder / "exam" / family / f"{half}.jsonl"
        return [json.loads(l) for l in path.read_text(encoding="utf-8").splitlines()]

    def exam_bytes(self, folder: Path) -> dict:
        return {str(p.relative_to(folder)): p.read_bytes() for p in sorted((folder / "exam").rglob("*.jsonl"))}

    def test_import_splits_exam_before_queueing(self):
        result = self.run_import()
        self.assertEqual(len(learning.SOURCES[1]["urls"]), 27)
        tasks = self.ledger().all()
        prompts = [t["payload"]["prompt"] for t in tasks]
        for family, exam_size in (("gsm8k", 2), ("bbh", 27 * 3), ("mbpp", 4)):
            exam = self.exam_rows(self.folder, family, "visible") + self.exam_rows(self.folder, family, "hidden")
            self.assertEqual(len(exam), exam_size, family)
            self.assertEqual(result[family]["exam_visible"] + result[family]["exam_hidden"], exam_size)
            for row in exam:
                self.assertFalse(any(row["text"] in p for p in prompts), row["text"])
        self.assertEqual(result["gsm8k"], {"tasks": 2, "exam_visible": 1, "exam_hidden": 1, "duplicates": 1})
        self.assertNotIn("train/3", {t["subject"] for t in tasks})  # a train copy of an exam question
        self.assertEqual(result["bbh"]["tasks"], 27 * 7)
        self.assertEqual(sorted(t["subject"] for t in tasks if t["family"] == "mbpp"), ["1", "2", "511"])
        eggs = next(t for t in tasks if "eggs" in t["payload"]["prompt"])
        self.assertEqual(eggs["check"], {"type": "answer", "answer": "1200"})
        self.assertTrue(eggs["payload"]["prompt"].endswith("Finish with: The answer is <answer>."))
        mbpp = next(t for t in tasks if t["subject"] == "511")
        self.assertEqual(mbpp["check"], {"type": "tests", "code": "\n".join(mbpp_row(511)["test_list"]), "setup": ""})
        self.assertIn("assert f511() == 511", mbpp["payload"]["prompt"])
        navigate = next(t for t in tasks if t["family"] == "bbh" and t["subject"].startswith("navigate/"))
        self.assertEqual((navigate["kind"], navigate["source"]), ("bbh", "bbh"))

    def test_exam_halves_are_disjoint_and_stable(self):
        other = self.folder / "other"
        self.run_import(self.folder / "one")
        self.run_import(other)
        self.assertEqual(self.exam_bytes(self.folder / "one"), self.exam_bytes(other))
        for family in ("gsm8k", "bbh", "mbpp"):
            visible = {r["subject"] for r in self.exam_rows(other, family, "visible")}
            hidden = {r["subject"] for r in self.exam_rows(other, family, "hidden")}
            self.assertFalse(visible & hidden, family)
            self.assertLessEqual(abs(len(visible) - len(hidden)), 1, family)

    def test_reimport_adds_nothing_and_keeps_exam(self):
        self.run_import()
        before, tasks_before = self.exam_bytes(self.folder), len(self.ledger().all())
        # Changed exam settings must not move the existing exam: its files are the truth once written.
        (self.folder / "settings.json").write_text(json.dumps({"exam_seed": 7, "exam_fraction": 0.5}), encoding="utf-8")
        result = self.run_import()
        self.assertEqual({f: r["tasks"] for f, r in result.items()}, {"gsm8k": 0, "bbh": 0, "mbpp": 0})
        self.assertEqual(self.exam_bytes(self.folder), before)
        self.assertEqual(len(self.ledger().all()), tasks_before)

    def test_changed_item_is_new_task(self):
        self.run_import()
        ledger = self.ledger()
        old = next(t for t in ledger.all() if t["subject"] == "train/1")
        changed = [GSM8K_TRAIN[0], dict(GSM8K_TRAIN[1], question="A farm sells 1,000 eggs and 300 more.")] + GSM8K_TRAIN[2:]
        result = self.run_import(files=fake_files(changed))
        self.assertEqual(result["gsm8k"]["tasks"], 1)
        rows = [t for t in ledger.all() if t["subject"] == "train/1"]
        self.assertEqual(len(rows), 2)
        self.assertEqual(ledger.get(old["fingerprint"]), old)
        new = next(t for t in rows if t["fingerprint"] != old["fingerprint"])
        self.assertNotEqual(new["input_version"], old["input_version"])

    def test_manifest_records_licence_and_sha256(self):
        import hashlib
        files = fake_files()
        self.run_import(files=files)
        manifest = json.loads((self.folder / "problem-sets" / "manifest.json").read_text(encoding="utf-8"))
        self.assertEqual(set(manifest), set(files))
        for url, entry in manifest.items():
            self.assertEqual(entry["sha256"], hashlib.sha256(files[url]).hexdigest())
            self.assertEqual(entry["fetched"], "2027-01-15")
            self.assertEqual((self.folder / "problem-sets" / entry["file"]).read_bytes(), files[url])
        licences = {e["family"]: e["licence"] for e in manifest.values()}
        self.assertEqual(licences, {"gsm8k": "MIT", "bbh": "MIT", "mbpp": "CC BY 4.0"})

    def test_fingerprint_normalises_text(self):
        check = {"type": "answer", "answer": "7"}
        self.assertEqual(learning.fingerprint("gsm8k", "a", "Tom  HAS 3", check),
                         learning.fingerprint("gsm8k", "a", "tom has 3 ", check))
        self.assertNotEqual(learning.fingerprint("gsm8k", "a", "tom has 3", check)[0],
                            learning.fingerprint("gsm8k", "b", "tom has 3", check)[0])


if __name__ == "__main__":
    unittest.main()
