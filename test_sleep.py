"""Tests for sleep.py (self-learning phase 3): the sorter, the example set and the dataset builder. Temp folders only."""
import json
import random
import tempfile
import unittest
from pathlib import Path

import learning
import sleep

T = 1_000_000.0
KNOWN = {"rank": 3, "name": "known_answer"}
TESTS = {"rank": 1, "name": "tests"}


def log_row(fp: str, verdict: str, t: float, reply: str = "The answer is 4.", family: str = "gsm8k",
            grader: dict = KNOWN, goal: str | None = None) -> dict:
    return {"time": t, "fingerprint": fp, "family": family, "kind": family, "attempt": 1, "scheduled": None,
            "build": None, "goal": goal or f"Question {fp}?", "reply": reply, "verdict": verdict, "grader": grader,
            "detail": "", "seconds": 1.0}


def task(fp: str, family: str = "gsm8k", subject: str | None = None, prompt: str | None = None) -> dict:
    return {"fingerprint": fp, "kind": family, "family": family, "subject": subject or fp, "input_version": "v",
            "source": family, "payload": {"prompt": prompt or f"Question {fp}?", "text": prompt or f"Question {fp}?"},
            "check": {"type": "answer", "answer": "4"}}


def read_jsonl(path: Path) -> list[dict]:
    return [json.loads(l) for l in path.read_text(encoding="utf-8").splitlines() if l.strip()] if path.exists() else []


class TempFolder(unittest.TestCase):
    def setUp(self):
        self._tmp = tempfile.TemporaryDirectory()
        self.folder = Path(self._tmp.name)
        self.addCleanup(self._tmp.cleanup)
        self.settings = dict(learning.DEFAULTS)

    def ledger(self) -> "learning.Ledger":
        ledger = learning.Ledger(self.folder / "ledger.db")
        self.addCleanup(ledger.close)
        return ledger

    def examples(self) -> "sleep.Examples":
        examples = sleep.Examples(self.folder)
        self.addCleanup(examples.close)
        return examples

    def log(self, *rows: dict) -> None:
        log = learning.WorkLog(self.folder)
        for row in rows:
            log.append(row)

    def build(self, night: int, seed: int = 0):
        train, heldout, stats = sleep.build_dataset(self.folder, night, self.settings, random.Random(seed))
        return read_jsonl(train), read_jsonl(heldout), stats


class Sorter(TempFolder):
    def test_sort_piles(self):
        ledger = self.ledger()
        ledger.add(task("parked"))
        for i in range(3):
            ledger.record("parked", "fail", T + i, self.settings)
        self.log(log_row("old", "pass", T - 10),  # before the window: not sorted
                 log_row("a", "pass", T + 1),
                 log_row("m", "pass", T + 2, reply="```python\ndef f():\n    return 1\n```", family="mbpp", grader=TESTS),
                 log_row("b", "fail", T + 3, reply="The answer is 5."),
                 log_row("j", "pass", T + 4, grader={"rank": 2, "name": "judge"}))
        piles = sleep.sort_log(self.folder, T, 1)
        self.assertEqual(piles, {"verified": 2, "examples_added": 2, "skill_notes": 0, "parked": 1, "left_in_log": 2})
        examples = self.examples()
        self.assertEqual(sorted(e["fingerprint"] for e in examples.new_since(1)), ["a", "m"])
        self.assertEqual([r["fingerprint"] for r in read_jsonl(self.folder / "parked.jsonl")], ["parked"])
        self.assertEqual(read_jsonl(self.folder / "skill_notes.jsonl"), [])

    def test_failed_then_fixed_is_a_skill_note(self):
        self.log(log_row("z", "fail", T - 100, reply="The answer is 1."),  # failed before the window, fixed inside it
                 log_row("x", "fail", T + 1, reply="The answer is 5."),
                 log_row("x", "pass", T + 2, reply="The answer is 4."),
                 log_row("y", "pass", T + 3),
                 log_row("y", "fail", T + 4, reply="The answer is 7."),  # passed then failed: no note
                 log_row("z", "pass", T + 5))
        piles = sleep.sort_log(self.folder, T, 1)
        self.assertEqual(piles["skill_notes"], 2)
        notes = {n["fingerprint"]: n for n in read_jsonl(self.folder / "skill_notes.jsonl")}
        self.assertEqual(notes["x"], {"fingerprint": "x", "family": "gsm8k", "prompt": "Question x?",
                                      "failing_reply": "The answer is 5.", "passing_reply": "The answer is 4.",
                                      "time": T + 2})
        self.assertEqual(notes["z"]["failing_reply"], "The answer is 1.")
        self.assertNotIn("y", notes)

    def test_parked_goes_to_parked_list(self):
        ledger = self.ledger()
        ledger.add(task("p", family="bbh", subject="snarks/1"))
        ledger.add(task("q"))
        for i in range(3):
            ledger.record("p", "fail", T + i, self.settings)
        ledger.record("q", "fail", T, self.settings)  # failed once: retried, not parked
        sleep.sort_log(self.folder, T, 1)
        self.assertEqual(read_jsonl(self.folder / "parked.jsonl"),
                         [{"fingerprint": "p", "family": "bbh", "prompt": "Question p?",
                           "check": {"type": "answer", "answer": "4"}, "attempts": 3}])

    def test_sort_is_idempotent(self):
        ledger = self.ledger()
        ledger.add(task("p"))
        for i in range(3):
            ledger.record("p", "fail", T + i, self.settings)
        self.log(log_row("x", "fail", T + 1, reply="no"), log_row("x", "pass", T + 2), log_row("a", "pass", T + 3))
        first = sleep.sort_log(self.folder, T, 1)
        files = {name: (self.folder / name).read_bytes() for name in ("skill_notes.jsonl", "parked.jsonl")}
        examples = self.examples()
        version = examples.version()
        second = sleep.sort_log(self.folder, T, 1)
        self.assertEqual((first["examples_added"], first["skill_notes"], first["parked"]), (2, 1, 1))
        self.assertEqual((second["examples_added"], second["skill_notes"], second["parked"]), (0, 0, 0))
        self.assertEqual({name: (self.folder / name).read_bytes() for name in files}, files)
        self.assertEqual(examples.version(), version)

    def test_code_reply_trimmed_to_passing_block(self):
        code_reply = "Sure, here it is:\n```py\ndef f(x):\n    return x + 1\n```\nIt adds one. Hope this helps!"
        self.log(log_row("m", "pass", T + 1, reply=code_reply, family="mbpp", grader=TESTS),
                 log_row("a", "pass", T + 2, reply="Two plus two.\nThe answer is 4."))
        sleep.sort_log(self.folder, T, 1)
        replies = {e["fingerprint"]: e["reply"] for e in self.examples().new_since(1)}
        self.assertEqual(replies["m"], "```python\ndef f(x):\n    return x + 1\n```")
        self.assertEqual(replies["a"], "Two plus two.\nThe answer is 4.")  # known-answer replies are kept as given


class ExampleSet(TempFolder):
    def test_add_dedupes_and_flags_first_night_as_anchors(self):
        examples = self.examples()
        self.assertTrue(examples.add("a", "gsm8k", "Q a", "R", "known_answer", "student", 2))
        version = examples.version()
        self.assertFalse(examples.add("a", "gsm8k", "Q a", "R", "known_answer", "student", 3))
        self.assertEqual(examples.version(), version)  # a duplicate changes nothing
        self.assertTrue(examples.add("b", "gsm8k", "Q b", "R", "known_answer", "student", 3))
        self.assertGreater(examples.version(), version)
        self.assertEqual([e["fingerprint"] for e in examples.anchors()], ["a"])
        self.assertEqual([e["fingerprint"] for e in examples.older(3)], ["a"])
        self.assertEqual([e["fingerprint"] for e in examples.new_since(3)], ["b"])


class Dataset(TempFolder):
    def add(self, examples, fp, family, night, prompt=None):
        examples.add(fp, family, prompt or f"Question {fp}?", f"The answer is {fp}.", "known_answer", "student", night)

    def test_dataset_messages_format(self):
        self.settings["heldout_fraction"] = 0
        examples = self.examples()
        self.add(examples, "a", "gsm8k", 1)
        train, heldout, stats = self.build(1)
        self.assertEqual(train, [{"messages": [{"role": "user", "content": "Question a?"},
                                               {"role": "assistant", "content": "The answer is a."}],
                                  "family": "gsm8k", "fingerprint": "a"}])
        self.assertEqual(heldout, [])
        self.assertTrue((self.folder / "nights" / "1" / "train.jsonl").exists())
        self.assertTrue((self.folder / "nights" / "1" / "heldout.jsonl").exists())

    def test_dataset_mix_cap_and_heldout(self):
        self.settings.update(train_cap=40, heldout_fraction=0.1, replay_fraction=0.3, anchor_fraction=0.1)
        examples = self.examples()
        for i in range(20):
            self.add(examples, f"n1-{i}", "gsm8k", 1)  # the first night: anchors
            self.add(examples, f"n2-{i}", "gsm8k", 2)  # an earlier night: replay
        for family, count in (("gsm8k", 50), ("backlog", 5), ("mbpp", 30)):
            for i in range(count):
                self.add(examples, f"{family}-{i}", family, 3)
        train, heldout, stats = self.build(3)
        new = [r for r in train + heldout if not r["fingerprint"].startswith(("n1-", "n2-"))]
        self.assertEqual(len(new), 40)  # the cap
        by_family = {f: sum(r["family"] == f for r in new) for f in ("gsm8k", "backlog", "mbpp")}
        self.assertEqual(by_family["backlog"], 5)
        self.assertLessEqual(abs(by_family["gsm8k"] - by_family["mbpp"]), 1)  # evenly across families
        self.assertEqual(len(heldout), 4)
        self.assertTrue(all(r in new for r in heldout))  # only new examples are held out
        self.assertEqual(sum(r["fingerprint"].startswith("n2-") for r in train), 12)  # replay 0.3 x 40
        self.assertEqual(sum(r["fingerprint"].startswith("n1-") for r in train), 4)  # anchors 0.1 x 40
        self.assertEqual(len(train), 36 + 12 + 4)
        self.assertEqual({r["fingerprint"] for r in train} & {r["fingerprint"] for r in heldout}, set())
        self.assertEqual(len({r["fingerprint"] for r in train}), len(train))  # deduped
        self.assertEqual((stats["new"], stats["train"], stats["heldout"], stats["replay"], stats["anchors"]),
                         (40, 52, 4, 12, 4))

    def test_exam_items_never_in_dataset(self):
        """An exam item in the example set (either half, any family, by fingerprint or by normalised prompt) makes the
        builder refuse the whole night with ValueError; nothing is written."""
        gsm = {"subject": "test/0", "text": "How many apples?", "check": {"type": "answer", "answer": "3"},
               "family": "gsm8k"}
        gsm["prompt"] = learning.student_prompt(gsm["text"], gsm["check"])
        mbpp = {"subject": "11", "text": "Write f.", "check": {"type": "tests", "code": "assert f()", "setup": ""},
                "family": "mbpp"}
        mbpp["prompt"] = learning.student_prompt(mbpp["text"], mbpp["check"])
        learning._write_jsonl(self.folder / "exam" / "gsm8k" / "hidden.jsonl", [gsm])
        learning._write_jsonl(self.folder / "exam" / "mbpp" / "visible.jsonl", [mbpp])
        mbpp_fp = learning.fingerprint("mbpp", mbpp["subject"], mbpp["text"], mbpp["check"])[0]
        smuggled = [("hidden half, prompt re-spaced and re-cased", "s1", "gsm8k", "  " + gsm["prompt"].upper() + " "),
                    ("hidden half, bare text", "s2", "backlog", "how many   APPLES?"),
                    ("visible half, fingerprint", mbpp_fp, "mbpp", "Some other wording")]
        examples = self.examples()
        for night, (case, fp, family, prompt) in enumerate(smuggled, start=1):
            with self.subTest(case):
                self.add(examples, f"clean{night}", "gsm8k", night)
                self.add(examples, fp, family, night, prompt=prompt)
                with self.assertRaises(ValueError):
                    self.build(night)
                self.assertFalse((self.folder / "nights" / str(night) / "train.jsonl").exists())
                examples.db.execute("DELETE FROM examples WHERE fingerprint = ?", (fp,))
                examples.db.commit()

    def test_general_tasks_never_in_dataset(self):
        self.settings["heldout_fraction"] = 0.5
        ledger = self.ledger()
        ledger.add(task("gen", family="bbh", subject="navigate/3", prompt="Walk two steps."))
        ledger.add(task("gen2", family="bbh", subject="snarks/0", prompt="Which is sarcastic?"))
        ledger.add(task("ok", family="bbh", subject="boolean_expressions/1", prompt="not True is"))
        examples = self.examples()
        self.add(examples, "gen", "bbh", 1, prompt="Walk two steps.")
        self.add(examples, "gen2", "bbh", 1, prompt="Which is sarcastic?")
        self.add(examples, "copy", "backlog", 1, prompt="walk TWO steps.")  # a general item's text under another name
        self.add(examples, "ok", "bbh", 1, prompt="not True is")
        self.add(examples, "g", "gsm8k", 1)
        train, heldout, stats = self.build(1)
        written = {r["fingerprint"] for r in train + heldout}
        self.assertEqual(written, {"ok", "g"})
        self.assertEqual(stats["excluded_general"], 3)


if __name__ == "__main__":
    unittest.main()
