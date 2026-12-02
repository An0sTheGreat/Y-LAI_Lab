"""~30-minute comparison run: seeded samples of MMLU-Pro, GPQA Diamond and MATH-500 against the local model.

    .venv\\Scripts\\python bench.py [minutes=32]

Zero-shot, thinking on, temperature 0.6 / top_p 0.95 (Qwen's recommended thinking settings), max 12k tokens.
Questions are asked round-robin across the benchmarks so a time cut leaves each one evenly sampled.
Every answer is appended to results/raw.jsonl as it arrives; rerunning skips questions already there.
"""
import json
import random
import re
import sys
import time
from pathlib import Path

from local import model  # sets telemetry / offline env first

from datasets import load_dataset

SEED, N = 42, {"MMLU-Pro": 35, "GPQA Diamond": 30, "MATH-500": 30}
OUT = Path(__file__).with_name("results") / "raw.jsonl"
MC_TAIL = "\n\nThink it through, then end with a final line of the form 'Answer: X' where X is the option letter."


def mmlu_pro():
    d = load_dataset("TIGER-Lab/MMLU-Pro", split="test")
    for i in random.Random(SEED).sample(range(len(d)), N["MMLU-Pro"]):
        r = d[i]
        opts = "\n".join(f"{chr(65 + k)}. {o}" for k, o in enumerate(r["options"]))
        yield f"mmlupro-{r['question_id']}", f"{r['question']}\n\n{opts}{MC_TAIL}", r["answer"]


def gpqa():
    d = load_dataset("fingertap/GPQA-Diamond", split="test")  # ungated mirror; options already shuffled into A-D
    for i in random.Random(SEED).sample(range(len(d)), N["GPQA Diamond"]):
        yield f"gpqa-{i}", d[i]["question"] + MC_TAIL, d[i]["answer"].strip()


def math500():
    d = load_dataset("HuggingFaceH4/MATH-500", split="test")
    for i in random.Random(SEED).sample(range(len(d)), N["MATH-500"]):
        r = d[i]
        yield r["unique_id"], r["problem"] + "\n\nPut your final answer in \\boxed{}.", r["answer"]


def boxed(text):
    """Contents of the last \\boxed{...}, braces matched."""
    i = text.rfind("\\boxed{")
    if i < 0:
        return None
    i, depth, start = i + 7, 1, i + 7
    while i < len(text) and depth:
        depth += {"{": 1, "}": -1}.get(text[i], 0)
        i += 1
    return text[start:i - 1] if depth == 0 else None


def norm(s):
    s = re.sub(r"\\text\{([^}]*)\}", r"\1", s or "")
    for a, b in [("\\left", ""), ("\\right", ""), ("\\!", ""), ("\\,", ""), ("dfrac", "frac"), ("tfrac", "frac"),
                 ("^\\circ", ""), ("^{\\circ}", ""), ("\\$", ""), ("$", ""), (" ", "")]:
        s = s.replace(a, b)
    return s.rstrip(".").lower()


def letter(text):
    m = re.findall(r"Answer:\s*\**\s*\(?([A-J])\b", text) or re.findall(r"\\boxed\{\s*\(?([A-J])\)?\s*\}", text)
    return m[-1] if m else None


def main():
    minutes = float(sys.argv[1]) if len(sys.argv) > 1 else 32
    OUT.parent.mkdir(exist_ok=True)
    done = {json.loads(l)["id"] for l in OUT.open(encoding="utf-8")} if OUT.exists() else set()
    queues = {"MMLU-Pro": list(mmlu_pro()), "GPQA Diamond": list(gpqa()), "MATH-500": list(math500())}
    order = [(b, q) for k in range(max(N.values())) for b, qs in queues.items() if k < len(qs) for q in [qs[k]]]
    m = model()
    client = m.load_model(async_mode=False).with_options(timeout=900)
    t0 = time.time()
    for bench, (qid, prompt, gold) in order:
        if qid in done:
            continue
        if time.time() - t0 > minutes * 60:
            print("time budget reached")
            break
        t = time.time()
        r = client.chat.completions.create(model=m.name, messages=[{"role": "user", "content": prompt}],
                                           temperature=0.6, top_p=0.95, max_tokens=12000)
        text = r.choices[0].message.content or ""
        pred = boxed(text) if bench == "MATH-500" else letter(text)
        ok = norm(pred) == norm(gold) if bench == "MATH-500" else pred == gold
        rec = dict(id=qid, bench=bench, gold=gold, pred=pred, correct=ok, secs=round(time.time() - t, 1),
                   tokens=r.usage.completion_tokens, finish=r.choices[0].finish_reason, tail=text[-300:])
        with OUT.open("a", encoding="utf-8") as f:
            f.write(json.dumps(rec, ensure_ascii=False) + "\n")
        print(f"{bench:13} {qid:28} gold={gold!s:12.12} pred={pred!s:12.12} {'OK ' if ok else 'XX '} {rec['secs']:6}s "
              f"{rec['tokens']} tok {rec['finish']}  [{(time.time() - t0) / 60:.1f} min]", flush=True)


if __name__ == "__main__":
    assert boxed(r"so \boxed{\frac{1}{2}} done") == r"\frac{1}{2}" and letter("x\nAnswer: **C**") == "C"
    assert norm(r"\dfrac{\pi}{2}") == norm(r"\frac{\pi}{2}") and norm(r"10^\circ") == "10"
    main()
