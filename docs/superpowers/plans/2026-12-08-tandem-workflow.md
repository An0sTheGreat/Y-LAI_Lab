# Tandem as a workflow Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Tandem becomes a fourth workflow (Lead + Partner). It has a built-in PARTNER agent, a two-column Lead/Partner picker in the chat box, and a per-agent "Start with Basalt / Start with Strata" switch.

**Architecture:**
- The engine's Tandem logic (stuck signals, `tandem_swap`, `tandem_ready`) is unchanged. It only learns a `partner` role.
- The launcher replaces the per-agent `AppSettings.Tandem` map with four things:
  - `WorkflowMode == "tandem"` plus `TandemAuto`.
  - A Lead pick and a Partner pick per conversation.
  - A per-agent `StartWith` setting.
- An agent with `StartWith` counts as a Basalt or Strata agent everywhere the app already checks for one.

**Tech Stack:** C# WPF .NET 8 (launcher), Python (engine, unittest), plain JS ES modules (phone app, `node --test`).

**Spec:** `docs/superpowers/specs/2026-12-08-tandem-workflow-design.md`. It builds on `docs/superpowers/specs/2026-12-08-tandem-mode-design.md` (engine interface, stuck signals).

## Global Constraints
- Workflow radio label: `Tandem (Lead + Partner)`. The switch under it is `Automatic swaps`, on by default. Its description: "When the Lead gets stuck, its Partner takes over until the problem is fixed. Off: the chat only says it looks stuck."
- Agent order in Tandem: `LEAD,PARTNER,VOICE`, then custom workers. PARTNER is shown only in Tandem.
- In Tandem, Implementer and Reviewer run as the planner (`same_as: planner`). There are no project runs: the `CodeStartButton` ("Start project") is hidden, and a run request is refused.
- Picker note, verbatim: "In Tandem mode, only agents are shown here. Set them up in Model settings."
- Strata-on-both-sides line, verbatim: "Each hand-over restarts Strata (a few minutes)."
- Chip text: `<Lead name> ⇄ <Partner name>  ▾`.
- Restart status: `Switching Basalt to <preset or pack>…` or `Switching Strata to <preset or model>…`.
- Deleted preset line on the agent page: `<name> (deleted): its settings are kept`.
- Pick fallbacks:
  - Lead falls back to `planner`.
  - Partner falls back to `partner`, or to `planner` if `partner` is the Lead.
  - Sending is never blocked.
- In Tandem, every turn (a manual "Next message: Partner" turn included) uses the Lead's purpose.
- The existing Tandem engine tests (`TandemTests`, 13) pass with their assertions unchanged.
- Builds run at below-normal priority. Smokes run behind the user's windows. Commit with `git commit -F <file> -- <paths>` to master.

## Review Focus
1. **Lead and Partner end up the same agent**, for example after the Lead is changed through Code's conversation switch. Expect the fallback, never a self-pair in the request. Task 2 test `PairFallsBackWhenSame`.
2. **A Start-with preset renamed or deleted after an agent picked it.** Expect the stored copy to be used, and the deleted line shown. Task 2 test `StartWithDeletedPresetUsesCopy`.
3. **Leaving Tandem while a PARTNER tab is selected.** Expect the selection to move to LEAD, as for IMPLEMENTER today. Task 3 smoke check.
4. **Start with Basalt on an agent while Basalt is running the same settings.** Expect no restart. Task 4 smoke check.
5. **A phone saving workflow `tandem` while a reply runs.** Expect the same refusal as the other modes. Task 6 webapp-smoke check.

---

### Task 1: Engine accepts the `partner` role

**Files:**
- Modify: `engine/orchestrator.py`: the config role checks near line 1852 (`BUILTIN_ROLES`) and line 1945 (`same_as` handling), and wherever a role's client is built (`tandem_for`).
- Test: `tests/test_orchestrator.py`, class `TandemTests`.

**Interfaces:**
- Produces: `roles.partner` in `config.json` is valid, with its own model or `{"same_as": "planner"}`. `tandem_for(config, "planner")`, with `TANDEM = {"planner": {"deep": "partner", "auto": True}}`, builds the partner's client. `partner` is not a delegate or review target, and is not in the delegate tool's `worker` enum.

- [ ] **Step 1: Write the failing tests** in `TandemTests`:
  - `test_partner_role_is_a_deep_side`: a config with `roles.partner` (its own base_url and model) and `TANDEM = {"planner": {"deep": "partner", "auto": True}}`. Two failing test runs after edits hand over to the `partner` client. The swap event has `agent == "planner"` and `to == "deep"`.
  - `test_partner_same_as_planner_accepted`: config validation passes with `roles.partner = {"same_as": "planner"}`.
  - `test_partner_not_delegate_target`: the delegate tool schema's `worker` enum does not contain `"partner"`.
- [ ] **Step 2:** Run `python -m unittest tests.test_orchestrator.TandemTests -v`. Expect the new tests to FAIL and the 13 old ones to pass.
- [ ] **Step 3:** Accept `partner` where `reviewer` is accepted for config and `same_as`, and not in the delegate or review paths. Whether `partner` joins `BUILTIN_ROLES` is your call. If it does, fixtures that build roles from the tuple grow a role, and no assertion changes.
- [ ] **Step 4:** Run `python -m unittest tests.test_orchestrator -v 2>&1 | tail -3`. Expect OK.
- [ ] **Step 5:** Commit `engine/orchestrator.py tests/test_orchestrator.py`: "Tandem workflow: the engine accepts a partner role".

### Task 2: Settings model and Tandem core (launcher, no UI)

**Files:**
- Modify: `launcher/AgentOrchestrator/Models.cs`. `AppSettings`:
  - Remove `Tandem` (ignored on load, dropped on save).
  - Add `TandemAuto` (bool, default true) and `ChatPartner` (string, default `"partner"`).
  - `AddedRoles` gives `["partner"]` for `"tandem"`.
  - Add a per-agent `StartWith` (see Produces).
- Modify: `launcher/AgentOrchestrator/Tandem.cs`. Replace the per-agent API with the functions below and update `SelfTest`.
- Modify: the Code conversation model (`ConversationStore.cs`). Add `Partner` (string, empty means the default), saved like `Worker`.

**Interfaces:**
- Produces:
  - `record StartWith(string Kind /* "basalt"|"strata" */, string Preset /* "" = custom */, BasaltPreset? Basalt, StrataUserPreset? Strata)`, stored as `AppSettings.StartWith: Dictionary<string agentId, StartWith>`.
  - `Tandem.Pair(AppSettings s, string lead, string partner, Func<string,bool> exists) -> (string Lead, string Partner)`. This applies the Global Constraints fallbacks.
  - `Tandem.Request(AppSettings s, (string Lead, string Partner) pair, bool suggestOnly) -> Dictionary<string, object>?`. It returns `{lead: {deep: partner, auto: TandemAuto && !suggestOnly}}` when `WorkflowMode == "tandem"`, and null otherwise.
  - `Tandem.SwapTarget(pair, to) -> string agentId`.
  - `Tandem.StartSettings(AppSettings s, string agent) -> (string Kind, BasaltPreset? Basalt, StrataUserPreset? Strata, string Label, bool Deleted)?`. This is the live preset by name if it exists, else the stored copy (`Deleted` true). Custom has an empty name.
  - `Tandem.Line` is unchanged. The `TandemNextDeep` one-shot is kept.

- [ ] **Step 1: Write failing `Tandem.SelfTest` asserts:**
  - `PairFallsBackWhenSame`: `Pair(s, "x", "x", _ => true) == ("x", "partner")`. `Pair(s, "partner", "partner", _ => true) == ("partner", "planner")`.
  - `PairFallsBackWhenMissing`: `Pair(s, "gone", "gone2", a => a is "planner" or "partner") == ("planner", "partner")`.
  - `RequestOnlyInTandem`: with `WorkflowMode = "dual"`, `Request` is null. With `"tandem"` and `TandemAuto = false`, the request is `{"planner": {deep: "partner", auto: false}}`.
  - `StartWithLiveFollowsEdits`: an agent's StartWith names the preset "Qwen4". Changing `BasaltPresets["Qwen4"].Context` changes `StartSettings(...).Basalt.Context`.
  - `StartWithDeletedPresetUsesCopy`: removing the preset leaves `StartSettings` returning the stored copy with `Deleted == true`.
  - `OldTandemMapDropped`: loading JSON with a `"Tandem": {...}` key doesn't throw, and saving writes no `Tandem` key.
- [ ] **Step 2:** Build `dotnet build launcher/AgentOrchestrator -c Release` at below-normal priority, then run `"…\Y-LAI Lab.exe" --self-test`. Expect the build to fail, or the self-test to exit 1 naming these.
- [ ] **Step 3:** Implement the Produces block. Callers of the removed per-agent API (`Tandem.Of`, `TurnStart`, the ModelSettings and WebModels Tandem rows) are rewired in Tasks 3–6. In this task, leave them compiling against the new API. The minimal change is fine: the To: menu "Next message" uses the pair.
- [ ] **Step 4:** Run `--self-test`. Expect exit 0.
- [ ] **Step 5:** Commit: "Tandem workflow: settings and pair core".

### Task 3: Workflow radio, PARTNER agent, no project runs (desktop)

**Files:**
- Modify: `MainWindow.xaml` near line 2356: add `WorkflowTandemRadio` and an indented `TandemAutoToggle`, which is visible only while it is checked.
- Modify: `MainWindow.xaml.cs`. In `Workflow_Checked` and `ShowWorkflowMode`, `SetWorkflow("tandem")` gets `removedRoles: ["implementer","reviewer"]` and shows `partner`. The card order is `LEAD,PARTNER,VOICE`.
- Modify: `LauncherLogic.cs`. `EnsureWorkerConfig` creates `roles.partner` as `same_as: planner` when it is missing. The run request is refused in Tandem.
- Modify: `MainWindow.ModelSettings.cs` around line 640: delete the per-agent Tandem section.
- Modify: `MainWindow.Code.cs` (or wherever `CodeStartButton` visibility is set): hide it while `WorkflowMode == "tandem"`.
- Test: the `--ui-smoke` workflow block (`MainWindow.xaml.cs` around 1400).

**Interfaces:**
- Consumes: `AppSettings.TandemAuto` and `AddedRoles` (Task 2).
- Produces: a built-in card with role `"partner"` and title `PARTNER`. `CardFor("partner")`.

- [ ] **Step 1: Add the smoke checks.**
  - After `WorkflowTandemRadio.IsChecked = true`, all of these hold:
    - `_settings.WorkflowMode == "tandem"`, and `AppSettings.Load()` agrees.
    - `Order() == "LEAD,PARTNER,VOICE"`.
    - `TandemAutoToggle.IsVisible` and `IsChecked`.
    - `CodeStartButton.Visibility != Visible`.
    - `RoleConfig("partner")?["same_as"] == "planner"`.
    - `RoleConfig("reviewer")?["same_as"] == "planner"`.
    - No per-agent Tandem controls on LEAD's tab.
  - After `SelectWorker(CardFor("partner"))` and then `WorkflowDualRadio.IsChecked = true`: `_shownWorker == main`, `Order() == "LEAD,VOICE,REVIEWER"`, `TandemAutoToggle` is not visible, and `CodeStartButton` is visible.
- [ ] **Step 2:** Build and run `--ui-smoke`. Expect exit 1 at the new check.
- [ ] **Step 3:** Implement the Files list above.
- [ ] **Step 4:** Run `--ui-smoke` and `--self-test`. Expect exit 0 for both.
- [ ] **Step 5:** Commit: "Tandem workflow: the workflow radio, the PARTNER agent, no project runs".

### Task 4: Start with Basalt / Start with Strata (desktop)

**Files:**
- Modify: `MainWindow.ModelSettings.cs`. Near the top of every agent's tab:
  - Two switches, `Start with Basalt` and `Start with Strata`. At most one is on.
  - A dropdown of that server's presets plus `Custom`.
  - Custom shows that pill's controls. Reuse the pill-building code in `MainWindow.Basalt.cs` and `MainWindow.Strata.cs`; extract a shared builder if it is inline.
  - While a switch is on, the agent's own model controls are greyed.
  - When the preset was deleted, show the deleted line.
- Modify: `MainWindow.Basalt.cs`.
  - `BasaltWorker(role)` is true when `StartSettings(role)?.Kind == "basalt"`.
  - Generalise `BasaltReadyForTurnAsync(string? pack)` to `BasaltReadyForTurnAsync(BasaltPreset? want)`. It stops and starts only when a running Basalt differs in any field the preset holds. On failure, the previous settings restart, as `BasaltSwap` does today.
- Modify: `MainWindow.Strata.cs`.
  - `StrataWorker(role)` is true for `Kind == "strata"`.
  - `StrataReadyForTurnAsync(StrataUserPreset? want)` follows the same rule.
- Modify: the per-turn endpoint. An agent with StartWith talks to the server's local address with its served model id. Vision and context come from the start settings. Find where `ReadRemoteRole`/`BasaltUrl` feed the request.
- Test: the `--basalt-smoke` (fake seams) steps after step 32.

**Interfaces:**
- Consumes: `Tandem.StartSettings` (Task 2).
- Produces: `BasaltReadyForTurnAsync(BasaltPreset?)` and `StrataReadyForTurnAsync(StrataUserPreset?)`, which Task 5 uses for swaps.

- [ ] **Step 1: Add basalt-smoke steps.**
  - 33: LEAD on StartWith preset A. A turn with Basalt off starts A. The fake serve line has A's pack and context.
  - 34: The same turn with Basalt already running A causes no stop.
  - 35: Basalt running B causes a stop and a start with A, and the status `Switching Basalt to A…`.
  - 36: Deleting preset A leaves the turn using the copy, and the tab shows `A (deleted): its settings are kept`.
  - 37: With the switch off, `BasaltWorker("planner")` is false again and LEAD's own model settings are unchanged.
- [ ] **Step 2:** Run `--basalt-smoke`. Expect exit 1 at 33.
- [ ] **Step 3:** Implement the Files list above.
- [ ] **Step 4:** Run `--basalt-smoke` and `--self-test`. Expect exit 0 for both.
- [ ] **Step 5:** Commit: "Tandem workflow: Start with Basalt or Strata on any agent".

### Task 5: Two-column Lead/Partner picker and the turn (desktop)

**Files:**
- Modify: `MainWindow.Chat.cs` `ChatTarget_Click` (line ~361). In Tandem, build the two-column menu:
  - The columns list `ListedWorkers(c)`. The other side's pick is greyed.
  - Then the note (its "Model settings" link opens `OpenModelOptions(c)`), the Strata line when both sides are Strata, and `Next message: <Partner>`.
  - Then `Purpose · Lead and Partner`, in two columns, which saves the Lead's purpose through `SaveChatPurpose`.
  - Outside Tandem, the menu is unchanged.
  - Template or popup is your call. It must match `MenuSeparator` and the existing item styles and be keyboard-usable.
- Modify: `RefreshChatTarget` (line ~174). In Tandem, the chip reads `<Lead> ⇄ <Partner>  ▾`.
- Modify: the turn start (line ~1000) and `TandemRequest()` (`MainWindow.Basalt.cs:261`).
  - Use `Tandem.Pair` with `ChatWorker`/`ChatPartner` (Chat), or the conversation's `Worker`/`Partner` (Code).
  - A `TandemNextDeep` turn runs on the Partner with the Lead's purpose.
  - Swaps resolve through `Tandem.SwapTarget` and make the side ready with Task 4's functions.
- Test: the `--ui-smoke` chat-picker block (`MainWindow.ModelSettings.cs` around 2040) and the `--basalt-smoke` swap steps.

**Interfaces:**
- Consumes: `Tandem.Pair`, `Tandem.Request`, `Tandem.SwapTarget` (Task 2), the ready functions (Task 4), `CardFor("partner")` (Task 3).

- [ ] **Step 1: Add smoke checks.**
  - In Tandem, `Dropdown(ChatTargetChip)` shows two columns. Picking `Chat` under Lead sets `ChatWorker == "chat-id"` and greys `Chat` under Partner.
  - The note text matches verbatim, and the chip reads `Chat ⇄ PARTNER  ▾`.
  - Picking a purpose writes the Lead's purpose only.
  - `RunRequest`/the chat request carries `tandem == {"<lead>": {"deep": "partner", "auto": true}}`.
  - With both sides Strata, the Strata line shows.
  - basalt-smoke 38: Lead on preset A and Partner on preset B (both Basalt). A `tandem_swap` to deep starts B, and to fast starts A.
- [ ] **Step 2:** Run both smokes. Expect exit 1 at the new checks.
- [ ] **Step 3:** Implement the Files list above.
- [ ] **Step 4:** Run `--ui-smoke`, `--basalt-smoke` and `--self-test`. Expect exit 0 for all three.
- [ ] **Step 5:** Commit: "Tandem workflow: the Lead and Partner picker".

### Task 6: Phone app

**Files:**
- Modify: `MainWindow.WebSettings.cs` (line ~40/109).
  - `workflow` allows `"tandem"`. Add a `tandemAuto` key.
  - Saving `tandem` while a reply runs gets the same refusal as the other modes.
- Modify: `MainWindow.WebModels.cs`.
  - Remove the `/api/worker/{role}/tandem` route and its smoke lines (around 892–901).
  - Add a `startWith` field to the worker read and save: kind, preset, custom settings.
- Modify: `MainWindow.WebApp.cs` (lines ~581 and ~665). The composer state gives `{tandem: {lead, partner, agents:[{id,name,model}], strataBoth}}` in Tandem. Add a route to save the Lead and Partner picks.
- Modify: `web/js/settings.js` line 103: add the `tandem` radio with the Automatic swaps switch under it.
- Modify: `web/js/agents.js`:
  - Remove `tandemCard` and `tandemRows`.
  - Add a Start-with card: two switches, a preset select, and Custom fields like `basalt.js`/`strata.js` sheets, reusing their field builders.
- Modify: `web/js/composer.js`: the options menu shows two columns, the note, the Strata line, Next message and the shared purpose in Tandem, following `docs/concepts/web-code-chat-concept.html`.
- Test: `web/*.test.mjs` (agents, composer, settings) and `--webapp-smoke`.

**Interfaces:**
- Consumes: the Task 2 settings and the Task 4 StartWith shape.

- [ ] **Step 1: Write failing node tests.**
  - `agents.test.mjs`: the Start-with card renders the preset select only while a switch is on. There is no `tandemcard`.
  - `composer.test.mjs`: with `o.tandem`, the two columns render, the other side's pick is disabled, and the note text is verbatim.
  - `settings.test.mjs` (or the existing settings test): the `tandem` radio shows the Automatic swaps switch.
- [ ] **Step 2: Write failing webapp-smoke checks.**
  - `POST workflow "tandem"` gives 200 and the desktop radio follows. While busy, it gives the refusal.
  - `/api/worker/planner/tandem` gives 404.
  - The picks route saves `ChatPartner`.
  - The worker save round-trips `startWith`.
- [ ] **Step 3:** Run `node --test launcher/AgentOrchestrator/web/` and `--webapp-smoke`. Expect FAIL for both.
- [ ] **Step 4:** Implement the Files list above.
- [ ] **Step 5:** Run the same two commands. Expect all pass and exit 0.
- [ ] **Step 6:** Commit: "Tandem workflow: the phone app".

### Final
- Whole-branch review against the spec.
- Then merge to master, push, and publish with the standard procedure. Add a CHANGELOG section with Desktop App and Web App parts.
- The publish needs the owner's OK to close the app.
