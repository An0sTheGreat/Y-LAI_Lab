# SPIKE — self-learning phase 0. Throwaway; not app code.

Nothing here ships (publish.ps1 builds only the launcher) and nothing in the app imports it.
Plan: `docs/superpowers/plans/2026-11-29-self-learning-phase0-spike.md`.
Spec: `docs/Self-Learning Small Model Design Spec (Gemma 4 E2B first).md`, Phases row 0.

Train one LoRA on Gemma 4 E2B from 200 GSM8K examples, load it in llama-server as an adapter (`--lora`) and as a merged
GGUF, and score both against the base on 250 held-out GSM8K test questions.

- Venv: `spikes/phase0-lora/.venv` (Python 3.12, gitignored). Pinned versions: `requirements.txt`.
- Data: `spikes/phase0-lora/out/` (gitignored). GSM8K, `openai/gsm8k` config `main`, MIT licence.
- Models and builds: `W:\.llm_models\spike-phase0\`.

## Commands

(Filled in as each step runs.)

## Results

(Filled in by Task 4.)
