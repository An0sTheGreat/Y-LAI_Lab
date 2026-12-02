# DeepEval

Capability tests for local models with [DeepEval](https://deepeval.com/docs/introduction). It has its own
virtual environment; Agent Orchestrator's engine stays standard-library only.

The model under test is whatever is loaded on the app's chat llama-server (`http://127.0.0.1:8899/v1`).
The LLM-as-judge metrics use DeepSeek V4.1 Flash 1017 on OpenRouter. Benchmarks such as GSM8K score by
exact match and need no judge. Telemetry is off, and benchmarks read only the local Hugging Face cache.

## Setup (once)

```powershell
cd "Y:\Programs\Agent Setup\evals\deepeval"
py -3.12 -m venv .venv
.venv\Scripts\python -m pip install -r requirements.txt
copy .env.example .env   # then put your OpenRouter key in JUDGE_API_KEY
```

## Run

Load a chat model in Agent Orchestrator first.

```powershell
.venv\Scripts\python gsm8k.py 20 3          # GSM8K: 20 problems, 3-shot, chain of thought
.venv\Scripts\deepeval test run test_example.py   # 2 questions, GEval (judge) + regex check
```

Each judged test case sends its question, expected answer and the model's answer to OpenRouter.

To test another server, set `EVAL_BASE_URL`, `EVAL_MODEL` or `EVAL_API_KEY` in `.env`. For a model
served by Strata use `EVAL_BASE_URL=http://127.0.0.1:8080/v1` and Strata's key in `EVAL_API_KEY`.
Without `JUDGE_BASE_URL` the judge is the model under test, and nothing leaves the PC.

## Results

| Date | Model | Run | Score |
|---|---|---|---|
| 2026-12-01 | qwen3.8-flash-next-iq3_xxs (Strata) | GSM8K, first 20 test problems, 3-shot, CoT | 0.95 (19/20) |
| 2026-12-01 | qwen3.8-flash-next-iq3_xxs (Strata) | `test_example.py`, judge DeepSeek V4.1 Flash 1017 | 2/2 passed, GEval 1.0 on both |
| 2026-12-02 | qwen3.8-flash-next-iq3_xxs (Strata) | `bench.py 32`: MMLU-Pro, seeded sample, 0-shot, thinking on | 0.85 (11/13, 95% CI 58-96%) |
| 2026-12-02 | qwen3.8-flash-next-iq3_xxs (Strata) | `bench.py 32`: GPQA Diamond, same settings | 0.77 (10/13, 95% CI 50-92%) |
| 2026-12-02 | qwen3.8-flash-next-iq3_xxs (Strata) | `bench.py 32`: MATH-500, same settings | 1.00 (12/12, 95% CI 76-100%; one answer regraded by hand) |

The 2026-12-02 run against published scores is charted in `results/comparison.png`, with sources in
`results/comparison_table.md`. Published numbers come from other harnesses, prompts and shot counts, so
the comparison is indicative. With 12-13 questions per benchmark the margin of error is about ±20 points.

## Comparison run

```powershell
.venv\Scripts\python bench.py 32   # ~32 minutes, round-robin over MMLU-Pro, GPQA Diamond, MATH-500
py -3 chart.py                      # results/comparison.png and comparison_table.md (system Python has matplotlib)
```

`bench.py` asks zero-shot with thinking on (temperature 0.6, top_p 0.95, max 12k tokens), from samples fixed
by seed 42. It appends each answer to `results/raw.jsonl` and skips ones already there, so a rerun continues
where the last stopped; delete the file to start over. Its first run downloads the datasets (unset
`HF_HUB_OFFLINE`). GPQA Diamond comes from the ungated mirror `fingertap/GPQA-Diamond`. MATH-500 answers are
matched as normalised strings, so check the misses in `raw.jsonl` by hand.

## Files

- `local.py`: builds models from the `EVAL_*` and `JUDGE_*` settings. Its `SchemaModel` asks the server
  for schema-constrained JSON, which DeepEval's own `LocalModel` does not, so local models stop failing
  with "invalid JSON".
- `gsm8k.py`: the GSM8K benchmark. Other DeepEval benchmarks (MMLU, BBH and so on) download their
  datasets from Hugging Face on first use. Unset `HF_HUB_OFFLINE` to allow that.
- `test_example.py`: the example eval. Add cases to `CASES`.
