# Small-Model Accuracy and Worker Purposes Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Worker purposes (picked when a custom worker is created, changeable in the MODEL PRESETS header) that set role text, sampling and tools without being undone by a later model pick, plus shorter prompts, fewer tools, a stable prompt start, constrained tool calls where available and automatic checks after edits.

**Architecture:** One definitions file, `prompts/purposes.json`, read by both the launcher (C#) and the engine (Python). The launcher stores a purpose id per worker, folds the purpose into the option *defaults* (so typed values still win and model changes recompute it) and writes the purpose id plus its effective sampling into config.json. The engine reads the purpose id per role to add the role text, filter tools and decide Ponytail.

**Tech Stack:** WPF .NET 8 (launcher/AgentOrchestrator), Python 3 engine (engine/orchestrator.py, unittest), the phone web app (launcher/AgentOrchestrator/web/js).

**Spec:** docs/superpowers/specs/2026-12-05-small-model-accuracy-and-worker-purposes-design.md

## Global Constraints

- Work on branch `small-model-accuracy` in its own worktree at `Y:\Programs\AO-small-model-accuracy` (the owner: "a separate branch from master so we can easily revert"). Never commit to master; never merge without the owner.
- The effort pill is unchanged: "the level the user picks there wins, as now. Purposes do not set a thinking level."
- Purposes, in this order, with these descriptions verbatim:
  - Default: "Starts from the Lead prompt and the model's own settings. Tune everything yourself."
  - General Communications: "Everyday questions, writing and conversation."
  - Research: "Finds and checks facts on the web, with sources."
  - Coding: "Writes and fixes code precisely."
  - Web Development: "Builds and fixes web pages and web apps."
  - Program Development: "Larger multi-file programs and apps."
  - Code Review: "Checks changes for bugs and missed requirements; changes nothing."
- Precise sampling: "temperature = min(model's recommended, 0.6); top_p = min(model's recommended, 0.95)". No recommended value known: 0.6 / 0.95. A typed value is never capped.
- Layer order: app defaults → model's recommended (GGUF) → inherited Implementer values (custom local workers) → purpose → typed.
- Built-in roles and existing custom workers start on Default. A blank custom System prompt now means the Lead prompt (no stock implementer/reviewer text).
- Profiles never add a tool the user's switches or access level do not allow. In Code the lead always keeps file tools, todo, run_checks, run_command, delegate.
- Prompt word targets: lead.txt ≤ 550, ponytail.txt ≤ 200, chat.txt ≤ 180.
- Checks after edits: every Code turn, at most two rounds, no switch.
- Builds: `bash "$TEMP/b.sh"` from the worktree root (BelowNormal, `-p:UseSharedCompilation=false`; prints `build=` and `selftest=`). Python: `C:\Python314\python.exe -m unittest tests.test_orchestrator -k <pattern>` from the worktree root. UI smoke: `"launcher\AgentOrchestrator\bin\Debug\net8.0-windows10.0.17763.0\Agent Orchestrator.exe" --ui-smoke` (and `--webapp-smoke`) started with Start-Process, BelowNormal, not minimized, behind the user's windows.
- Commit with `git commit -F <file> -- <paths>`; message ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.

## Review Focus

1. A worker with a typed temperature changes model in the settings window: the typed value stays, the purpose's top_p is recomputed from the new model. (Test in Task 4.)
2. A remote API worker on Coding has no GGUF metadata: config.json gets temperature 0.6 and top_p 0.95. (Test in Task 4.)
3. A settings file saved before this change (no `Purpose` field) loads as Default, and config.json is written exactly as before except a blank-prompt custom worker's `system_prompt`. (Test in Task 4.)
4. A locked worker: the Purpose dropdown is greyed with the rest, and picking a model card leaves its purpose alone. (Test in Task 6.)
5. The phone app's Add worker shows the purpose choice, and cancelling it creates no worker. (Test in Task 5.)

---

### Task 1: Purpose definitions and the engine's use of them

**Files:**
- Create: `prompts/purposes.json`
- Modify: `engine/orchestrator.py` (role_block ~4356, custom worker validation ~1769, run_chat tool assembly ~4741-4751, lead_loop ~6249-6250, lead_setup extras, with_ponytail ~1018)
- Test: `tests/test_orchestrator.py`

**Interfaces:**
- Produces `prompts/purposes.json`: a JSON array in picker order; each item `{"id": str, "name": str, "description": str, "sampling": "own"|"precise", "kind": "reviewer"|null, "role_text": str, "ponytail": bool, "drop_chat": [str], "drop_code": [str], "tool_steps_factor": number}`. Ids: `""` (Default), `general`, `research`, `coding`, `web`, `program`, `review`.
- Produces (Python): `purposes() -> list[dict]` (cached read), `purpose_of(config, role, worker) -> dict` (custom worker: `worker.get("purpose")`; built-in: `roles[role].get("purpose")`; unknown or missing → Default), `purpose_tools(tools: list[dict], purpose: dict, surface: "chat"|"code") -> list[dict]`.
- Config keys consumed: `custom_workers[].purpose`, `roles.<role>.purpose` (Task 4 writes them).

Values for the file (role texts ≤ 60 words, in the existing prompts' plain style; the builder writes them):

| id | sampling | kind | ponytail | drop_chat | drop_code | tool_steps_factor |
|---|---|---|---|---|---|---|
| "" | own | null | false | [] | [] | 1 |
| general | own | null | false | ["delegate","browser"] | [] | 1 |
| research | precise | null | false | ["delegate"] | [] | 1 |
| coding | precise | null | true | ["generate_image","computer","browser"] | ["generate_image","computer","browser"] | 1 |
| web | precise | null | true | ["generate_image","computer"] | ["generate_image","computer"] | 1 |
| program | precise | null | true | ["generate_image","computer","browser"] | ["generate_image","computer","browser"] | 1.5 |
| review | precise | "reviewer" | true | ["generate_image","computer","browser","delegate"] | ["generate_image","computer","browser"] | 1 |

Ponytail: Code turns always get it (when the global level is on); Chat turns only when the purpose's `ponytail` is true.

Ruling carried from the spec: the table's "web search + fetch always" for Research yields to "profiles never add a tool the user's switches do not allow": Research's role text tells it to search whenever the web tools are offered; it does not switch search on.

- [ ] **Step 1: Write the failing tests** in `OrchestratorTests`:
  - `test_purposes_file_order_and_defaults`: `[p["id"] for p in orchestrator.purposes()] == ["", "general", "research", "coding", "web", "program", "review"]`; Default's `role_text == ""`, `drop_chat == drop_code == []`.
  - `test_purpose_of_custom_and_builtin`: a config with `custom_workers=[{"id":"w1","title":"T","purpose":"coding",...}]` → `purpose_of(cfg,"w1",worker)["id"] == "coding"`; `roles.planner.purpose="research"` → `"research"`; `purpose:"nope"` → `""`.
  - `test_purpose_tools_filters_only`: tools named delegate, browser, read_file → general/chat keeps only read_file; Default keeps all three; coding/code never drops `read_file`, `todo`, `run_checks`, `run_command`, `delegate`.
  - `test_role_block_purpose_then_typed`: worker `{"title":"T","purpose":"coding","system_prompt":"Be brief."}` → block contains Coding's role_text, then "Be brief.", in that order; `system_prompt:""` with Default → `role_block` returns `""` (the base prompt alone = the Lead prompt).
  - `test_custom_worker_blank_prompt_accepted`: config validation accepts a custom worker with `system_prompt: ""` (no "missing system_prompt").
  - `test_ponytail_chat_only_for_coding_purposes`: with `AGENT_ORCHESTRATOR_PONYTAIL=full`, a Chat turn's system message for a General worker has no `=== PONYTAIL`, for a Coding worker it has one; a Code turn has it for Default.
- [ ] **Step 2: Run** `C:\Python314\python.exe -m unittest tests.test_orchestrator -k purpose -k ponytail_chat -k blank_prompt` → FAIL (missing functions).
- [ ] **Step 3: Implement** the file and functions above; `role_block` emits `=== YOUR ROLE: <title> ===` followed by role_text and the typed prompt (blank parts skipped; nothing at all → `""`); run_chat filters its final tool list with `purpose_tools(..., "chat")`; lead_loop/lead_setup with `"code"`; `with_ponytail` takes the surface and purpose (Chat skips when `ponytail` is false).
- [ ] **Step 4: Run** the same tests, then `-k chat -k lead -k ponytail -k custom_worker` → PASS.
- [ ] **Step 5: Commit** `prompts/purposes.json engine/orchestrator.py tests/test_orchestrator.py` — "Purposes: definitions, role text, tool profiles and Ponytail by purpose (engine)".

### Task 2: A stable prompt start

**Files:**
- Modify: `engine/orchestrator.py` (learning_extras ~4486-4498 and its caller ~4749-4760; image_gen_extras note; folders_context ~6501; run_chat/lead tool order)
- Test: `tests/test_orchestrator.py`

**Interfaces:**
- Consumes Task 1's `purpose_tools`.
- Produces: `learning_extras` returns the memory "about" block inside `turn_note` (per-message), not in the system note; the image note and folders_context carry no value that changes between turns (image size and "PROJECT.md exists" move to the per-message note or go).

- [ ] **Step 1: Write the failing test** `test_chat_prompt_start_is_stable_across_turns`: build a Chat turn's system prompt and tool list twice (patch the model call to capture the request), with a different memory about-block and a different image size between the two; assert `system_1 == system_2` and `[t["function"]["name"] for t in tools_1] == [... tools_2]`. Same for a Code lead turn with PROJECT.md created between the turns: `test_code_prompt_start_is_stable_across_turns`.
- [ ] **Step 2: Run** `-k prompt_start_is_stable` → FAIL.
- [ ] **Step 3: Implement** the moves above; keep tool order deterministic (the order the code builds them; no set iteration).
- [ ] **Step 4: Run** `-k prompt_start_is_stable -k memory -k knowledge -k image -k folders` → PASS.
- [ ] **Step 5: Commit** — "Chat and Code: the system prompt and tools stay identical between turns".

### Task 3: Checks after edits

**Files:**
- Modify: `engine/orchestrator.py` (code_loop ~5029; lead_loop ~6253)
- Test: `tests/test_orchestrator.py`

**Interfaces:**
- Produces: `code_loop(..., check_edits: Callable[[], str] | None = None)`. Called when the model replies without tool calls; `""` accepts the reply, text is appended as a user message and the loop continues. Separate from `nudge` (a nudge changes how a picture ends the turn; this must not).
- lead_loop wraps the write_file/replace_text handlers to mark "edited since the last check", run_checks/run_command to clear it, and passes a `check_edits` that runs `run_checks(config, folders)` when edited, at most `AUTO_CHECK_ROUNDS = 2` times per turn; a failing result returns `"CHECKS AFTER YOUR EDITS FAILED — fix them, then reply:\n" + result`, a pass returns `""`. A project where run_checks finds nothing to check returns `""`.

- [ ] **Step 1: Write the failing tests:**
  - `test_lead_runs_checks_after_edits`: scripted model: write_file, then a plain reply; run_checks patched to fail once then pass → the model is called again after the failure, and the final reply is the second plain reply; run_checks called twice.
  - `test_lead_auto_checks_stop_after_two_rounds`: run_checks always fails → exactly 2 automatic runs, then the reply stands.
  - `test_lead_no_auto_check_without_edits` and `test_lead_no_auto_check_after_model_ran_checks`: no automatic run.
- [ ] **Step 2: Run** `-k auto_check -k runs_checks_after_edits` → FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** those plus `-k code_loop -k lead` → PASS.
- [ ] **Step 5: Commit** — "Code: the project's checks run by themselves after edits (two rounds at most)".

### Task 4: The purpose layer in the launcher

**Files:**
- Create: `launcher/AgentOrchestrator/Purposes.cs`
- Modify: `Models.cs` (WorkerSetting ~511-541), `ModelOptions.cs` (Defaults ~215), `LauncherLogic.cs` (WriteCustomWorkers ~1931, DefaultSystemPrompt ~1849), `MainWindow.ModelSettings.cs` (Base()/Derive ~683-733, built-in role Save ~1741-1766, prompt box ~558), `MainWindow.xaml.cs` (AssignModel ~6186), `MainWindow.WebModels.cs` (phone AssignModel ~311-330), `App.xaml.cs` (self-test list)
- Test: `Purposes.SelfTest()` (run by `--self-test`), LauncherLogic's existing custom-worker self-test (~3015-3060)

**Interfaces:**
- Consumes `prompts/purposes.json` (Task 1), found as `Path.Combine(LauncherLogic.FindWorkflowRoot()!, "prompts", "purposes.json")`.
- Produces (C#):
  - `internal sealed record Purpose(string Id, string Name, string Description, string Sampling, string? Kind, string RoleText, double ToolStepsFactor)`.
  - `internal static class Purposes { IReadOnlyList<Purpose> All; Purpose Of(string? id); Dictionary<string,string> Layer(string? id, IReadOnlyDictionary<string,string> baseDefaults); void SelfTest(); }` — `Layer` returns only the keys it changes: precise → `temperature`, `top_p` per the Global Constraints (invariant culture, no trailing zeros: "0.6"); factor > 1 and a numeric `max_tool_steps` in base → `ceil(base × factor)`.
  - `WorkerSetting.Purpose` (string, default `""`), `WorkerSetting.ModelSampling` (`Dictionary<string,string>`: the model's `general.sampling.*` header values, kept so config.json can be written without reopening the GGUF).
  - `ModelOptions.Defaults(meta, load, inherited = null, string? purpose = null)`: the existing chain, then `Purposes.Layer(purpose, result)` on top.
  - config.json: `custom_workers[].purpose` and `roles.<role>.purpose` (Default writes no key), plus the purpose's values for keys the user did not type.
- Write rule: base = `ModelOptions.Defaults(w.ModelSampling, load, inherited: values read from the entry after Inherit)`; `ModelOptions.Apply(entry, Purposes.Layer(w.Purpose, base), includeLoad)`, then the existing `Apply(entry, ModelOptions.Effective(w), ...)` (typed wins).
- A blank custom `SystemPrompt` writes `system_prompt: ""`; `DefaultSystemPrompt` is no longer used for prefill or writing. Kind follows the purpose: Code Review → `"reviewer"`, any other purpose chosen → `"specialist"`.
- AssignModel (desktop and phone) reads the new model's GGUF header off the UI thread (`VramEstimate.Read(LauncherLogic.ResolveGguf(...))`), stores its sampling values in `ModelSampling`, then saves and syncs as today. It never touches `Purpose` or `ModelOptions`.
- The settings window's `Base()` passes the worker's purpose; the prompt box shows the purpose's role text above it, read-only ("Added by <Name>: …"), hidden for Default; fields whose shown default came from the purpose say "from <Name>" where model defaults say theirs.

- [ ] **Step 1: Write the failing self-tests** (in `Purposes.SelfTest`, plus the custom-worker block of LauncherLogic's self-test):
  - order and names equal the Global Constraints list;
  - `Layer("coding", {temperature:"0.8", top_p:"1"})` = `{temperature:"0.6", top_p:"0.95"}`; `Layer("coding", {temperature:"0.3", top_p:"0.8"})` = `{}`; `Layer("coding", {})` = `{temperature:"0.6", top_p:"0.95"}`; `Layer("", anything)` = `{}`; `Layer("program", {max_tool_steps:"30"})` contains `max_tool_steps:"45"`;
  - Review Focus 2: a remote custom worker with `Purpose="coding"` and no typed values writes `sampling.temperature == 0.6` and `sampling.top_p == 0.95`;
  - a typed `temperature` "0.9" on a Coding worker writes 0.9;
  - Review Focus 3: a WorkerSetting deserialized from JSON without `Purpose` has `Purpose == ""`, and WriteCustomWorkers' output for it equals today's except `system_prompt` (now `""` when blank);
  - `Purpose="review"` writes `kind:"reviewer"`.
- [ ] **Step 2: Run** `bash "$TEMP/b.sh"` → `selftest=127` with the new failure message.
- [ ] **Step 3: Implement** the interfaces above.
- [ ] **Step 4: Run** `bash "$TEMP/b.sh"` → `build=0 selftest=0`.
- [ ] **Step 5: Add the UI-smoke check** (ModelSettings smoke, next to "a model's defaults" ~2703): Review Focus 1 — on a Coding custom worker type temperature 0.9, switch the model in the picker to one whose stub meta says top_p 0.8 → temperature box still 0.9, top_p box shows 0.8 (min rule), and its hint says "from Coding" only where the purpose changed the value. Run `--ui-smoke` → exit 0.
- [ ] **Step 6: Commit** — "Purposes in the launcher: a layer under typed values, written to config.json; blank prompts mean the Lead prompt".

### Task 5: The purpose picker when a worker is created

**Files:**
- Create: `launcher/AgentOrchestrator/MainWindow.Purposes.cs`
- Modify: `MainWindow.xaml.cs` (AddCustomWorker ~6106-6120), `MainWindow.WebModels.cs` (`/api/workers/add` ~111), `web/js/agents.js` (~96-101)
- Test: `--ui-smoke` (a new `PurposePickerSmoke`), `--webapp-smoke`

**Interfaces:**
- Consumes `Purposes.All` (Task 4).
- Produces `string? ChoosePurpose()`: null = cancelled. Desktop: built on the existing `Choose` with `_choiceBody` set to a list of rows (name semibold, description muted under it; a click on a row is the answer), titled "New worker — what will you use it for?", with Cancel only at the bottom. The phone gets it through Choose's existing mirroring (option values = purpose ids, labels = names).
- `AddCustomWorker(string purpose)`: creates the worker as today with `Purpose = purpose` and Kind from the purpose, then opens its tab. Cancel creates nothing.

- [ ] **Step 1: Write the failing smoke** `PurposePickerSmoke`: answer the picker with "coding" → one new worker with `Purpose == "coding"`, Kind "specialist", tab shown; answer null → worker count unchanged; answer "review" → Kind "reviewer".
- [ ] **Step 2: Run** `--ui-smoke` → exits non-zero at the new check.
- [ ] **Step 3: Implement**; the phone's Add worker waits for the mirrored choice before posting (Review Focus 5); extend the web-app smoke: cancelling the phone's choice adds no worker.
- [ ] **Step 4: Run** `--ui-smoke` and `--webapp-smoke` → exit 0.
- [ ] **Step 5: Commit** — "New custom worker: pick what it's for first".

### Task 6: One-row MODEL PRESETS header with the Purpose dropdown

**Files:**
- Modify: `MainWindow.ModelSettings.cs` (header ~1200-1230 and ~1430-1490; menu ~1299), `web/js/agents.js` + `MainWindow.WebModels.cs` (phone worker settings fields)
- Test: `--ui-smoke` (existing preset checks ~2496-2517 updated; a new header check)

**Interfaces:**
- Consumes Task 4's `Purposes`, `ModelOptions.Defaults(..., purpose)` and the field-hint text.
- Layout, left to right in one row (no WrapPanel; never wraps): `MODEL PRESETS` label, model chip (ellipsis, max 260), `Purpose` ComboBox (the app's ComboBox style, items "Name" with the description as each item's tooltip and as the box's tooltip), `Preset` dropdown button (the same height and style as the ComboBox; label = active preset name trimmed to 18 chars with "…", else "None"; its menu = today's menu, with "Save to “<name>”" first when a preset is active). Right side as today: Revert, Save, padlock. The separate `saveTo` button is removed.
- Changing Purpose: rederives fields still showing defaults (as a model change does), updates the role-text hint and the Kind for custom workers; marks the tab dirty; nothing written until Save. The padlock disables it with the rest (Review Focus 4).
- Phone: the worker settings page gets a Purpose select with the same items, sent with the other fields.

- [ ] **Step 1: Update/add the smoke checks:** the old `SavePresetButton` assertions (~2512) become: the Preset button's label is "smoke-before" and its menu's first item is "Save to “smoke-before”"; new checks: header children are in one horizontal row (no WrapPanel) and every control's `ActualHeight` is equal; choosing "Coding" in the Purpose box on a worker with model temperature 0.8 changes the temperature box to 0.6 and marks the tab dirty; Revert restores; with the worker locked the Purpose box `IsEnabled == false`; after locking, `AssignModel` on that worker leaves `Purpose` unchanged.
- [ ] **Step 2: Run** `--ui-smoke` → fails at the first new check.
- [ ] **Step 3: Implement**; extend `--webapp-smoke` for the phone Purpose select (round-trips "research").
- [ ] **Step 4: Run** `--ui-smoke` and `--webapp-smoke` → exit 0. Take a screenshot of the header (the smoke's snap helper) for the owner.
- [ ] **Step 5: Commit** — "MODEL PRESETS header: one row, Purpose and Preset dropdowns".

### Task 7: Shorter prompts, hard rules first

**Files:**
- Modify: `prompts/lead.txt`, `prompts/lead_pi.txt`, `prompts/chat.txt`, `prompts/ponytail.txt`, `prompts/implementer.txt`, `prompts/planner.txt`, `prompts/reviewer.txt`
- Test: `tests/test_orchestrator.py`

**Interfaces:**
- lead.txt keeps a one-line pointer for PROJECT.md: on init-projMD / start-project, `load_skill` the skill of that name and follow it (the skills already carry the steps).
- Every prompt opens with its hard rules (claim only what tools showed; read before editing; stay in the folders, never api_key.txt or .git; verify before finishing; ask only when blocked) — the ones that apply to that role.

- [ ] **Step 1: Write the failing test** `test_prompts_short_and_keep_hard_rules`: word counts (`len(text.split())`) lead.txt ≤ 550, ponytail.txt ≤ 200, chat.txt ≤ 180; lead.txt and lead_pi.txt contain "api_key.txt", ".git", "read_file" (lead) / "read" (Pi), "init-projMD", "start-project"; chat.txt still contains "never claim a tool result you did not get" or an equivalent sentence the test pins once written; ponytail.txt contains "{level}" and the "Never cut:" line.
- [ ] **Step 2: Run** `-k prompts_short` → FAIL (lead.txt is about 1,030 words).
- [ ] **Step 3: Rewrite** the prompts. Before committing, diff old against new and list in the commit message every rule removed and where it went (skill, merged sentence, or dropped as redundant).
- [ ] **Step 4: Run** `-k prompts_short -k lead -k chat -k ponytail -k pi` → PASS.
- [ ] **Step 5: Commit** — "Prompts: shorter, hard rules first; PROJECT.md steps live in their skills".

### Task 8: Tool calls that cannot come out malformed

**Files:**
- Modify (only if a server offers an option): `engine/orchestrator.py` (`request_defaults` ~1827)
- Test: `tests/test_orchestrator.py` (only with a code change)

**Interfaces:** none new unless a server needs a request field.

- [ ] **Step 1: Check** llama-server: AO starts it with `--jinja` (orchestrator.py:1542); confirm from llama.cpp's docs that this constrains tool calls for the Qwen 3.8 / Flash Next template family, and record the finding.
- [ ] **Step 2: Check** Basalt (`W:\Basalt\source\serve`, read only) and Strata (`W:\Strata\terminal\current\serve`, read only) for tool-call constraining on their OpenAI endpoint and any request option that turns it on. Never start either server for this.
- [ ] **Step 3:** If an option exists and is off by default, send it from `request_defaults` for that server's base_url, with a test `test_request_turns_on_tool_grammar_for_<server>`; otherwise no code.
- [ ] **Step 4: Commit** (if code) — "Tool calls: the server's constrained decoding on where it offers it"; in every case write the findings into the ledger and the final report.

### Task 9: Whole-branch check

- [ ] **Step 1: Run** `bash "$TEMP/b.sh"` (build=0, selftest=0), `C:\Python314\python.exe -m unittest tests.test_orchestrator` (full engine suite, once), `--ui-smoke`, `--webapp-smoke` → all pass.
- [ ] **Step 2:** Final whole-branch review (fresh reviewer) per the execution skill; fix Critical/Important in one pass.
- [ ] **Step 3:** Push the branch (`git push -u origin small-model-accuracy`); do not merge. Report to the owner with the header screenshot, rulings and deferred minors.
