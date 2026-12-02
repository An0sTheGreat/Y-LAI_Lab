"""Chart + table: bench.py's results/raw.jsonl against published scores.

    py -3 chart.py      (needs matplotlib; system Python has it, the .venv does not)
"""
import json
import math
from pathlib import Path

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt  # noqa: E402

HERE = Path(__file__).parent / "results"
ME = "Qwen3.8 Flash Next IQ3_XXS (yours)"
BENCHES = ["MMLU-Pro", "GPQA Diamond", "MATH-500"]
DS = "https://github.com/deepseek-ai/DeepSeek-V3"
Q3 = "https://arxiv.org/abs/2505.09388"
# model: {bench: (score, source, full_MATH_not_500)}
PUBLISHED = {
    "GPT-4o (May 2024)": {"MMLU-Pro": (72.6, DS), "GPQA Diamond": (49.9, DS), "MATH-500": (74.6, DS)},
    "GPT-4.1": {"GPQA Diamond": (66.3, "https://openai.com/index/gpt-4-1/")},
    "Claude 3.5 Sonnet (Oct 2024)": {"MMLU-Pro": (78.0, DS), "GPQA Diamond": (65.0, DS), "MATH-500": (78.3, DS)},
    "DeepSeek-V3": {"MMLU-Pro": (75.9, DS), "GPQA Diamond": (59.1, DS), "MATH-500": (90.2, DS)},
    "Llama 3.3 70B": {"MMLU-Pro": (68.9, L := "https://huggingface.co/meta-llama/Llama-3.3-70B-Instruct"),
                      "GPQA Diamond": (50.5, L), "MATH-500": (77.0, L, True)},
    "Qwen3-32B (thinking)": {"GPQA Diamond": (68.4, Q3), "MATH-500": (97.2, Q3)},
    "Qwen3-8B (thinking)": {"GPQA Diamond": (62.0, Q3), "MATH-500": (97.4, Q3)},
    "Gemma 3 27B": {"MMLU-Pro": (67.5, G := "https://arxiv.org/abs/2503.19786"), "GPQA Diamond": (42.4, G),
                    "MATH-500": (89.0, G, True)},
    "Mistral Small 3.1 24B": {"MMLU-Pro": (66.8, M := "https://huggingface.co/mistralai/Mistral-Small-3.1-24B-Instruct-2503"),
                              "GPQA Diamond": (46.0, M), "MATH-500": (69.3, M, True)},
    # Frontier models: Vals.ai leaderboards (archived Sept 2026 as saturated), checked 2026-12-02.
    "Claude Opus 5": {"MMLU-Pro": (91.6, VP := "https://www.vals.ai/benchmarks/mmlu_pro"),
                      "GPQA Diamond": (93.4, VG := "https://www.vals.ai/benchmarks/gpqa")},
    "GPT-5.6 Luna": {"MMLU-Pro": (86.0, VP), "GPQA Diamond": (91.7, VG)},
    "Gemini 3 Pro": {"MMLU-Pro": (90.1, VP), "GPQA Diamond": (91.7, VG),
                     "MATH-500": (96.4, VM := "https://www.vals.ai/benchmarks/math500")},
    "Grok 4": {"MMLU-Pro": (85.3, VP), "GPQA Diamond": (88.1, VG), "MATH-500": (96.2, VM)},
    "GPT-5": {"MMLU-Pro": (86.5, VP), "GPQA Diamond": (85.6, VG), "MATH-500": (96.0, VM)},
}
FRONTIER = {"Claude Opus 5", "GPT-5.6 Luna", "Gemini 3 Pro", "Grok 4", "GPT-5"}
# Asked for, searched, nothing published on these three benchmarks (2026-12-02).
NO_SCORE = {
    "Claude Opus 5.5": "launch post, Artificial Analysis, Epoch AI and Vals.ai list none of the three",
    "GPT-6 Luna": "OpenAI's GPT-6 Sol/Luna launch post and Artificial Analysis list none of the three",
    '"GPT Soul"': "no OpenAI model by this name; OpenAI's tier is \"Sol\" (GPT-6 Sol), not looked up",
}


def wilson(k, n, z=1.96):
    """95% Wilson interval, in percent."""
    p, d = k / n, 1 + z * z / n
    c, h = (p + z * z / (2 * n)) / d, z * math.sqrt(p * (1 - p) / n + z * z / (4 * n * n)) / d
    return 100 * (c - h), 100 * (c + h)


rows = [json.loads(l) for l in (HERE / "raw.jsonl").open(encoding="utf-8")]
mine = {}
for b in BENCHES:
    rs = [r for r in rows if r["bench"] == b]
    k, n = sum(r["correct"] for r in rs), len(rs)
    mine[b] = (100 * k / n, k, n, *wilson(k, n))

fig, axes = plt.subplots(len(BENCHES), 1, figsize=(8, 13.5), dpi=150)
for ax, b in zip(axes, BENCHES):
    bars = [(m, v[b][0], len(v[b]) > 2) for m, v in PUBLISHED.items() if b in v] + [(ME, mine[b][0], False)]
    bars.sort(key=lambda x: x[1])
    y = range(len(bars))
    for i, (m, s, full) in zip(y, bars):
        me = m == ME
        ax.barh(i, s, height=0.7, color="#3987e5" if me else "#8f8f8f" if m in FRONTIER else "#c4c4c4", hatch="///" if full else None,
                edgecolor="white", linewidth=0)
        if me:
            lo, hi = mine[b][3], mine[b][4]
            ax.errorbar(s, i, xerr=[[s - lo], [hi - s]], fmt="none", ecolor="#1c5cab", capsize=4, lw=1.5)
            ax.text(min(hi, 100) + 1.5, i, f"{s:.0f}% ({mine[b][1]}/{mine[b][2]}; CI {lo:.0f}-{hi:.0f})",
                    va="center", fontsize=8.5, color="#1c1c1c", weight="bold")
        else:
            ax.text(s + 1.5, i, f"{s:.1f}" + ("  (full MATH)" if full else ""), va="center", fontsize=8.5, color="#444")
    ax.set_yticks(list(y), [m for m, *_ in bars], fontsize=9)
    for t in ax.get_yticklabels():
        if t.get_text() == ME:
            t.set_weight("bold")
    ax.set_xlim(0, 145)
    ax.set_xticks(range(0, 101, 20))
    ax.set_title(b, loc="left", fontsize=12, weight="bold")
    ax.grid(axis="x", color="#e6e6e6", lw=0.8)
    ax.set_axisbelow(True)
    for s in ("top", "right", "left"):
        ax.spines[s].set_visible(False)
    ax.tick_params(axis="y", length=0)
axes[-1].set_xlabel("Accuracy (%)")
fig.suptitle("Your local model vs published scores (indicative)", x=0.02, ha="left", fontsize=14, weight="bold")
fig.text(0.02, 0.005, "Published numbers come from different harnesses, prompts and shot counts; yours: zero-shot, thinking on, "
         "small seeded samples.\nGrey: published (sources in comparison_table.md); dark grey: frontier models (Vals.ai). "
         "Hatched: full MATH, not MATH-500.\nNo published score on these benchmarks: Claude Opus 5.5, GPT-6 Luna, "
         "\"GPT Soul\" (no such model; OpenAI's tier is Sol).",
         fontsize=7.5, color="#555")
fig.tight_layout(rect=(0, 0.045, 1, 0.975))
fig.savefig(HERE / "comparison.png")

md = ["| Model | " + " | ".join(BENCHES) + " |", "|---|" + "---|" * len(BENCHES)]
md.append(f"| **{ME}** | " + " | ".join(f"**{mine[b][0]:.0f}** ({mine[b][1]}/{mine[b][2]}, 95% CI {mine[b][3]:.0f}-{mine[b][4]:.0f})"
                                         for b in BENCHES) + " |")
for m, v in PUBLISHED.items():
    md.append(f"| {m} | " + " | ".join(
        (f"[{v[b][0]}]({v[b][1]})" + (" (full MATH)" if len(v[b]) > 2 else "")) if b in v else "n/a" for b in BENCHES) + " |")
md += [f"| {m} | no published score ({why}) | | |" for m, why in NO_SCORE.items()]
(HERE / "comparison_table.md").write_text("\n".join(md) + "\n", encoding="utf-8")
print("\n".join(md))
