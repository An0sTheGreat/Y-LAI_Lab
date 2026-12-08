# Missing-Tool Prompt Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** When a worker's purpose dropped a tool the request needs, the model asks for it and the user turns it on for this message or this conversation; granted tools show as removable chips; the PC options get a Purpose row.

**Architecture:** The engine offers `ask_for_tool` (only when the purpose dropped tools), asks through the existing launcher approval path with a third answer, and adds the granted tool to the running loop. Conversation grants are saved on the launcher's `Conversation` and sent back as `granted_tools`, which `purpose_drops` honours. Pi turns re-run the message after a grant. A `run_command` backstop turns known workarounds into the same prompt.

**Tech Stack:** Python 3 engine (`engine/orchestrator.py`, unittest), C# .NET 8 WPF launcher (`--self-test`), vanilla JS phone app (`web/js`, node tests).

**Spec:** `docs/superpowers/specs/2026-12-07-missing-tool-prompt-design.md`

## Global Constraints

- Only tools the purpose dropped on the turn's surface (`purpose_drops(purpose, surface)`) can be asked for or granted; never a new tool.
- Answers: "Enable <plain name> for this message", "Enable <plain name> for this conversation", "No". Plain names: generate_image → "making pictures", browser → "the browser", computer → "computer control", delegate → "handing work to other workers", any other → the tool name with underscores as spaces.
- Grants apply to the answering model only (Chat worker / Code lead), never to delegates.
- No answer, no launcher, or a stopped turn = No. Never granted automatically, whatever the command permissions.
- A new conversation starts with no grants; the worker's own settings never change from the prompt.
- Computer control keeps its own "Allow for this reply" check after a grant.
- Plain wording in all UI text; no tool ids shown to the user.
- Commit only your own paths with `git commit -F <file> -- <paths>`; message files UTF-8 without BOM. Narrowest tests only; builds at below-normal priority; self-test and smokes run behind other windows.

## Review Focus

- A purpose that drops nothing: `ask_for_tool` is not offered at all (pinned in Task 1).
- A tool granted for the message is gone on the next turn; a conversation grant survives a restart of the app (pinned in Tasks 1 and 4).
- The model asks for a tool that was not dropped (or a made-up name): a plain error result, no prompt (pinned in Task 1).
- The backstop must not catch ordinary installs (`pip install requests`, `npm install`) (pinned in Task 2).
- Removing a chip mid-turn affects the next turn only (pinned in Task 5).

---

### Task 1: Engine grants and `ask_for_tool` (built-in loop)

**Files:** Modify `engine/orchestrator.py` (purpose_drops ~1040, ask_user ~5432, the chat/Code lead tool setup ~4870 and ~6460, code_loop). Test: `tests/test_orchestrator.py`.

**Interfaces:**
- Produces: request field `granted_tools: list[str]`; module global `GRANTED_TOOLS: set[str]` set per turn from it; `purpose_drops(purpose, surface)` subtracts `GRANTED_TOOLS` for the answering role only (delegates keep theirs).
- Produces: `ask_scope(kind: str, detail: str, reason: str) -> str` returning `"message"`, `"conversation"` or `""` from the launcher's answer line `{"id", "allow", "scope"}` (`allow` false or no launcher → `""`).
- Produces: tool `ask_for_tool(tool: str, reason: str)`; its description lists the dropped tools as `name: job`. Approval event kind `"tool"`, `detail` = the plain name, `key` = the tool name.
- Produces: event `tool_granted` with `tool` (emitted for a `conversation` answer).

- [ ] **Step 1: Write failing tests** in `ChatTests`:
  - `test_ask_for_tool_is_offered_only_when_the_purpose_drops_tools`: a Coding worker's chat turn offers `ask_for_tool` and its description names `generate_image`; a Default (drops nothing) worker's does not.
  - `test_a_granted_tool_joins_the_turn_and_a_conversation_grant_is_reported`: script the model to call `ask_for_tool(tool="generate_image")`, the launcher answers `{"allow": true, "scope": "conversation"}`; the next model call's tools include `generate_image`, a `tool_granted` event with `tool="generate_image"` is emitted; with `scope: "message"` no event, tool still added this turn.
  - `test_a_refused_or_unknown_tool_request_is_answered_without_a_prompt_twice`: answer no → result says the user declined and a second `ask_for_tool` for the same tool returns that without asking again; `tool="browser_x"` (not dropped) → error result, no approval event.
  - `test_granted_tools_from_the_request_are_offered_from_the_start`: request `granted_tools: ["generate_image"]` on a Coding worker → `generate_image` in the first call's tools; a delegate's tools still lack it.
- [ ] **Step 2:** Run `python -m unittest -q -k ask_for_tool -k granted_tool tests.test_orchestrator` → FAIL.
- [ ] **Step 3:** Implement. Keep the dropped tools' schemas and handlers aside when `purpose_tools`/`purpose_handlers` filter them, so a grant can add them to the same `tools` list and `handlers` dict `code_loop` reads each step (check `code_loop` does not copy them; if it does, read them through a shared holder).
- [ ] **Step 4:** Rerun the step-2 command → PASS; then `python -m unittest -q -k purpose -k image -k approval tests.test_orchestrator` → OK.
- [ ] **Step 5:** Commit "Missing-tool prompt: ask_for_tool and grants in the engine".

### Task 2: Workaround backstop in `run_command`

**Files:** Modify `engine/orchestrator.py` (the run_command handlers: `command_runner` and the sandbox runner). Test: `tests/test_orchestrator.py`.

**Interfaces:**
- Consumes: Task 1's `ask_scope`, grant mechanics and `GRANTED_TOOLS`.
- Produces: `workaround_for(command: str, dropped: set[str]) -> str` returning the tool name a command works around, `""` for none.

- [ ] **Step 1: Write failing test** `test_workaround_commands_ask_for_the_dropped_tool`: with `{"generate_image","browser"}` dropped, `workaround_for` gives `generate_image` for `pip install diffusers torch`, `huggingface-cli download x/y`, `curl -LO https://h/m.safetensors`, `wget m.gguf`; `browser` for `pip install playwright`, `npm i puppeteer`; `""` for `pip install requests`, `npm install`, `git clone x`, and for `pip install diffusers` when `generate_image` is not dropped. And through a chat turn: the model runs `pip install diffusers`, the user grants → the command is not run, the result says making pictures is now available.
- [ ] **Step 2:** Run `python -m unittest -q -k workaround tests.test_orchestrator` → FAIL.
- [ ] **Step 3:** Implement with one short regex per tool; on a grant skip the command, on No let it go through the normal command permissions.
- [ ] **Step 4:** Rerun → PASS.
- [ ] **Step 5:** Commit "Missing-tool prompt: workaround commands ask for the tool instead".

### Task 3: Pi turns

**Files:** Modify `engine/orchestrator.py` (`pi_lead_turn`, PiGateway tool list). Test: `tests/test_orchestrator.py`.

**Interfaces:**
- Consumes: Task 1's `ask_for_tool`, `ask_scope`.
- Produces: event `tool_rerun` with `tool` and `scope`; after it the Pi turn ends with no reply saved.

- [ ] **Step 1: Write failing test** `test_a_pi_grant_ends_the_turn_for_a_rerun`: a Pi turn (existing Pi test fakes) whose model calls `ask_for_tool` answered `message` emits `tool_rerun` (tool, scope `message`) and ends without a `chat_reply`; answered No continues the turn.
- [ ] **Step 2:** Run `python -m unittest -q -k pi_grant tests.test_orchestrator` → FAIL.
- [ ] **Step 3:** Implement: `ask_for_tool` as a gateway tool in Pi turns; on a grant emit `tool_rerun` and stop Pi.
- [ ] **Step 4:** Rerun → PASS; `python -m unittest -q -k pi_ tests.test_orchestrator` → OK.
- [ ] **Step 5:** Commit "Missing-tool prompt: Pi turns re-run after a grant".

### Task 4: Launcher: the prompt, saved grants, re-run

**Files:** Modify `launcher/AgentOrchestrator/MainWindow.Sandbox.cs` (AnswerApproval), `ConversationStore.cs` (Conversation), `LauncherLogic.cs` (BuildChatRequest, BuildCodeRequest, self-test), the turn event handling in `MainWindow.Chat.cs` (events `tool_granted`, `tool_rerun`).

**Interfaces:**
- Consumes: approval kind `"tool"` (detail = plain name, reason), events `tool_granted`/`tool_rerun`.
- Produces: `Conversation.GrantedTools: List<string>?` (absent in older files); request field `granted_tools`; the answer line `{id, allow, scope}`.

- [ ] **Step 1: Write failing self-test checks** in LauncherLogic's self-test: `BuildChatRequest(..., grantedTools: ["generate_image"])` writes `"granted_tools":["generate_image"]`, and `[]` when none; same for `BuildCodeRequest`.
- [ ] **Step 2:** Build (below-normal) and run `--self-test` → fails on the new check.
- [ ] **Step 3:** Implement: kind `"tool"` in AnswerApproval asks through `Choose(remote: RunningId, ...)` with title "Turn on <detail>?", the reason, and choices "Enable <detail> for this message" (`message`), "Enable <detail> for this conversation" (`conversation`), "No" (`deny`); never answered by Allow similar; reply `{id, allow, scope}`. `tool_granted` adds to the running conversation's `GrantedTools` and saves it. `tool_rerun` sends the same user message again as a new turn without adding it to history again and drops the partial reply; with `scope` `message` that turn's request adds the tool to `granted_tools` for that turn only, with `conversation` it is already saved. Each turn's request sends the conversation's `GrantedTools`.
- [ ] **Step 4:** Build and `--self-test` → exit 0.
- [ ] **Step 5:** Commit "Missing-tool prompt: the launcher asks, saves grants and re-runs Pi turns".

### Task 5: Chips and the Purpose row (PC and phone)

**Files:** Modify the PC composer options (the popover with ChatSearchToggle/ChatVisionToggle in `MainWindow.xaml` / `MainWindow.Extras.cs`), `MainWindow.WebApp.cs` (`WebComposer`, `WebComposerSet`), `web/js/composer.js`, `web/index.html`, `web/test/*.test.mjs`.

**Interfaces:**
- Consumes: `Conversation.GrantedTools`, the existing phone Purpose row (`drawPurpose`, `/api/worker/{role}/save`).
- Produces: `/api/composer` gains `granted: [{tool, name}]` for the open conversation; `/api/composer` set accepts `ungrant: "<tool>"`.

- [ ] **Step 1: Write failing tests:** a node test that `drawGranted` renders one chip per granted tool with its plain name and an ✕ that posts `{ungrant: tool}`; a webapp-smoke check that `ungrant` removes the tool from the conversation's `GrantedTools`.
- [ ] **Step 2:** Run `node --test web/test` and the web smoke → FAIL.
- [ ] **Step 3:** Implement the chips on both, and a Purpose row in the PC options matching the phone's (same purposes list, saves the Chat worker's purpose as Settings > Agents does). A removed grant applies from the next turn.
- [ ] **Step 4:** Rerun → PASS; build and `--self-test` → exit 0.
- [ ] **Step 5:** Commit "Missing-tool prompt: removable grant chips and the PC Purpose row".
