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


if __name__ == "__main__":
    unittest.main()
