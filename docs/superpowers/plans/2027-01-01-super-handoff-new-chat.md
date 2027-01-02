# Super-handoff to a New Chat: Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** When the owner invokes super-handoff (or asks for the work in a new chat), the app asks "New chat or here?" before
sending. With New chat, the model writes the handoff and passes it to a `start_chat` tool, and the app starts a new chat
with it as the first message.

**Architecture:**
- **Launcher, before sending:** a `Choose` dialog asks the question, and the answer goes into the request as `handoff`.
- **Engine:** with `handoff.target == "new_chat"`, the answering model (Chat) or lead (Code) gets `start_chat`, which emits
  `chat_handoff`.
- **Launcher, after the turn:** `chat_handoff` is turned into a new saved chat whose first turn runs in the background.

**Tech Stack:** Python engine (`engine/orchestrator.py`, unittest); WPF .NET 8 launcher (`launcher/AgentOrchestrator`,
`--self-test`).

**Spec:** `docs/superpowers/specs/2027-01-01-hand-off-to-new-chat-design.md`

## Global Constraints

- The triggers, in the owner's latest message only:
  - `/super-handoff`, `$super-handoff`, or `super-handoff` as a whole word
  - a plain request for the work "in a new/fresh/separate chat"
- The question comes before anything is sent. Its options are **New chat**, **Here** and **Cancel**.
- Cancel sends nothing and leaves the message in the input box.
- The request field is `handoff: {"target": "new_chat" | "here", "agent": <role>}`.
- The engine tool is `start_chat(title, prompt)`:
  - `prompt` is required and at most 16000 characters
  - one call per turn
  - an outer markdown code fence is removed
  - helpers (delegate workers) never get it
- The event is `chat_handoff {title, prompt, agent}`.
- No second confirmation after New chat.
- The new chat:
  - is of the same kind (Chat or Code), in the same project group, with the same folders and granted tools
  - uses the agent picked in the dialog (default: the current one)
  - runs its first turn in the background, while the owner stays in the original chat
- A hosted agent is named as such in the dialog.
- In the original chat: "Continued in a new chat: «title»" links to the new chat, and a line follows when its first reply
  ends. Both are display-only; the model doesn't see them.
- If no `start_chat` call is made: "No handoff was sent to a new chat".
- The super-handoff skill is used unchanged, from `AppSettings.SkillsRoot\super-handoff`.
- Repo rules:
  - public repo, so no personal info in code or comments
  - commit with `git commit -F <file>`, ending `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`
  - never `--no-verify`

## Review Focus

- **The skill is turned off in Settings:** a New chat turn must still get super-handoff. The launcher adds its folder to
  the turn's skills. Test in Task 2.
- **A model that prints the handoff in the reply and never calls `start_chat`:** the owner gets the "No handoff was sent"
  line, and no empty chat is created. Test in Task 3 (manual gate).
- **A prompt still wrapped in the skill's outer fence:** the new chat's first message must be the inner prompt only. Test
  in Task 1.
- **Another turn already running in the background when the handoff arrives:** the new chat must wait, not be dropped.
  Manual gate in Task 3.
- **Trigger false positives** ("see HANDOFF.md", "a new chat bubble style"): no dialog should appear. Test in Task 2.

---

### Task 1: Engine `start_chat`

**Files:**
- Modify: `engine/orchestrator.py`: new helpers next to `START_PROJECT_TOOL` (around line 7810); wired into `chat_turn`
  (line 5934, after `request_extras`) and `lead_setup` (line 7868, next to the `asked_to_start` block)
- Test: `tests/test_orchestrator.py`: `ChatTests` (helper `self.chat`, line 3033) and `CodeTests` (helper `self.code`,
  line 4541; model it on `test_start_project_skill_starts_the_run_only_when_the_user_invokes_it`)

**Interfaces:**
- Produces:
  - `START_CHAT_TOOL`
  - `HANDOFF_PROMPT_LIMIT = 16000`
  - `strip_fence(text: str) -> str`
  - `handoff_extras(request: dict) -> tuple[list[dict], dict, str]`: returns `([], {}, "")` unless
    `request["handoff"]["target"] == "new_chat"`
  - the event `emit("chat_handoff", title=..., prompt=..., agent=...)`

- [ ] **Step 1: Write the failing tests**
  - `ChatTests.test_start_chat_only_when_the_user_chose_a_new_chat`:
    - With `handoff={"target":"new_chat","agent":"planner"}` and replies
      `[tool_call("start_chat", title="T", prompt="```markdown\n# Go\n```"), "Sent."]`:
      - `start_chat` is in `log[0]["tools"]`
      - `log[0]["system"]` contains "The user chose to continue in a new chat"
      - exactly one `chat_handoff` event, with `prompt == "# Go"`, `title == "T"` and `agent == "planner"`
    - With `handoff={"target":"here"}`, and with no `handoff`, `start_chat` isn't offered.
  - `ChatTests.test_start_chat_refuses_an_empty_long_or_second_prompt`:
    - an empty prompt's tool result contains "empty"
    - a prompt of 16001 characters is refused
    - a second call in one turn is refused, and there is exactly one `chat_handoff`
  - `CodeTests.test_start_chat_is_the_leads_only`:
    - the Code lead gets `start_chat` with `handoff` new_chat
    - the delegate worker's tools (its own `log` entry) don't include it

- [ ] **Step 2: Run them to see them fail**
  - Run: `C:\Python314\python.exe -m unittest tests.test_orchestrator -k start_chat`
  - Expected: FAIL (no `start_chat`).

- [ ] **Step 3: Implement in `engine/orchestrator.py`**
  - `strip_fence(text)`: if the stripped text's first line starts with three backticks and its last line is three
    backticks, return the lines between them; otherwise return the text stripped.
  - `handoff_extras`: the handler raises `WorkflowError` in three cases:
    - an empty prompt: "the prompt is empty"
    - a prompt over the limit: "the prompt is over 16000 characters; shorten it"
    - a second call: "start_chat was already called; this turn's handoff is sent"
  - On success the handler emits `chat_handoff` and returns: "Sent to a new chat: it starts after this reply. Tell the
    user in one sentence and stop."
  - The note (system addition) is: "The user chose to continue in a new chat. Load the super-handoff skill, write the
    handoff, then pass the prompt inside its code block to start_chat; do not print it in the reply."
  - Add the tools, handlers and note in `chat_turn` and `lead_setup`. Helpers get their tools through `delegator`, which
    never receives them.

- [ ] **Step 4: Run the tests to see them pass**
  - Run: the Step 2 command, then `C:\Python314\python.exe -m unittest tests.test_orchestrator -k start_project`
  - Expected: all OK.

- [ ] **Step 5: Commit** `engine/orchestrator.py` and `tests/test_orchestrator.py` with the message "Engine: start_chat
  sends a super-handoff to a new chat".

### Task 2: Launcher: ask before sending, and put `handoff` in the request

**Files:**
- Modify: `launcher/AgentOrchestrator/LauncherLogic.cs`:
  - `HandoffAsked`
  - a `handoff` parameter on `BuildChatRequest` (line 400) and `BuildCodeRequest` (line 521)
  - self-test asserts next to the existing BuildChatRequest asserts (around line 2538)
- Modify: `launcher/AgentOrchestrator/MainWindow.Chat.cs`:
  - `SendChat` (line 1009) and `ChatRequest`
  - the same hook in `SendCode` (`MainWindow.Code.cs` line 118)
- Create: `launcher/AgentOrchestrator/MainWindow.Handoff.cs`: the dialog and the Task 3 code (partial class)

**Interfaces:**
- Consumes: the request field from the Global Constraints.
- Produces:
  - `LauncherLogic.HandoffAsked(string text) -> bool`
  - `BuildChatRequest(..., Dictionary<string, object>? handoff = null)` and the same for `BuildCodeRequest`, serialized as
    `handoff`
  - `bool AskHandoff(Conversation c, string text, out Dictionary<string, object>? handoff)`: returns false when the owner
    cancels (the Cancel button, or the dialog is closed)
  - the current turn's handoff, in a per-turn field `ChatTurn.Handoff`, which `ChatRequest` and the Code request read

- [ ] **Step 1: Write the failing self-test asserts** (in `LauncherLogic` next to the BuildChatRequest asserts)
  - `HandoffAsked` is true for:
    - `/super-handoff`
    - `$super-handoff focus on tests`
    - `run super-handoff`
    - `do this in a fresh chat`
    - `hand it off to a new chat please`
  - `HandoffAsked` is false for:
    - `see HANDOFF.md`
    - `/handoff`
    - `a new chat bubble style`
    - `super-handoffs are neat`
  - `BuildChatRequest("planner", msgs, handoff: new() { ["target"] = "new_chat", ["agent"] = "planner" })` serializes
    `handoff.target == "new_chat"`.
  - A request without it serializes `handoff` as null.

- [ ] **Step 2: Build and run the self-test to see them fail**
  - Run: `dotnet build launcher/AgentOrchestrator/AgentOrchestrator.csproj -c Debug`, then run the built exe with
    `--self-test`. Launch it hidden, through the WMI process-create route the project uses for the app.
  - Expected: a build error (no `HandoffAsked`), or a nonzero self-test exit.

- [ ] **Step 3: Implement**
  - `HandoffAsked`:
    - match `(?<![\w-])[/$]?super-handoff(?![\w-])`, case-insensitive
    - or match `\b(new|fresh|separate)\s+(chat|session)\b` when the same message also has `\b(in|to|into|start|hand|do)\b`
      before it
  - `AskHandoff`:
    - Use `Choose("Start this in a new chat?", ...)` with `("New chat","new")`, `("Here","here")` and `("Cancel","cancel")`; a null answer (dialog closed) counts as Cancel.
    - Set `_choiceBody` to a panel holding:
      - the question
      - a ComboBox of the chat's agents (the same list as the target chip), defaulting to `ChatTarget()` or the Code target
      - a line "This agent is hosted: the handoff leaves this PC." when the picked card isn't local. Use the same check the
        app already uses for the memory and hosted refusal.
    - Pass the conversation's remote id, so the phone app can answer, the way the sandbox approvals do (grep
      `Choose(remote`).
  - In `SendChat` and `SendCode`, before `RunTurn`: if `HandoffAsked(text)` is true and `AskHandoff` returns false, return
    without sending and keep the input text. When the answer is New chat:
    - store it on the turn
    - add `Path.Combine(AppSettings.SkillsRoot, "super-handoff")` to the extras' `Skills` when that folder exists and
      isn't already listed
  - Here and Cancel add nothing to the request. Here still sends `handoff.target = "here"`.

- [ ] **Step 4: Build and run the self-test to see them pass**
  - Run: the Step 2 commands.
  - Expected: build OK, self-test exit 0.

- [ ] **Step 5: Commit** the files above with the message "Launcher: super-handoff asks new chat or here before sending".

### Task 3: Launcher: start the new chat from `chat_handoff`

**Files:**
- Modify: `launcher/AgentOrchestrator/MainWindow.Chat.cs`: `case "chat_handoff"` in the event switch, next to `case
  "code_start"` (line 1910)
- Modify: `launcher/AgentOrchestrator/MainWindow.Handoff.cs`
- Modify: `FinishChatTurn` (`MainWindow.Chat.cs` line 1486) and `CodeTurnFinished` (`MainWindow.Code.cs` line 176), so
  each calls `AfterHandoffTurn`

**Interfaces:**
- Consumes: the `chat_handoff` event fields `title`, `prompt` and `agent` (Task 1); `ChatTurn.Handoff` (Task 2).
- Produces:
  - `ChatTurn.HandoffEvent` (`(string Title, string Prompt, string Agent)?`)
  - `AfterHandoffTurn(Conversation origin, ConversationStore.Conversation? originSaved)`
  - `_handoffQueue` (`List<(...)>`), drained in `AfterHandoffTurn` and in the next `FinishChatTurn`

- [ ] **Step 1: Implement**
  - **The event:** `case "chat_handoff"` stores the fields on the current turn.
  - **`AfterHandoffTurn`**, called once the origin turn is saved. If the turn chose New chat:
    - **No event:** add the note "No handoff was sent to a new chat" to the origin reply, the way `CompactionNote` lines
      are added.
    - **An event:**
      1. Create the new conversation: `NewStoredChat()` for Chat; the Code equivalent for Code, with the origin's folder,
         folders, group and granted tools.
      2. Open it (`OpenChatConversation` or `OpenCodeConversation`), set its target to the event's agent, and send the
         prompt as a `QueuedMessage` through `SendChat(queued)` or `SendCode(queued: ...)`.
      3. Reopen the origin. Opening another conversation parks the running turn (`ParkChatTurn`).
      4. Add the note "Continued in a new chat: «title»", clickable to open it.
    - **If the send is refused because another turn is running:** put the handoff in `_handoffQueue`. The note reads
      "Queued: «title»", and the queue is retried at the next `FinishChatTurn`.
  - **When the new chat's first turn finishes:** add "New chat «title» finished its first reply" to the origin's saved
    conversation as a display-only note. Use the same store field the origin's other notes use, not a history message.

- [ ] **Step 2: Build and run the self-test**
  - Run: as in Task 2, Step 2.
  - Expected: build OK, self-test exit 0.

- [ ] **Step 3: Manual gates** (for the reviewer and the owner, on the running app)
  - **M1:** `/super-handoff` with a local agent, then New chat. A new chat appears in the sidebar, in the same group, with
    the prompt as its first message and no code fence. Its reply runs while the origin stays open, and both notes appear.
  - **M2:** Here writes the handoff in the chat, and no new chat appears.
  - **M3:** Cancel sends nothing, and the text stays in the input box.
  - **M4:** The model replies without calling `start_chat`. The "No handoff was sent" note appears, and no chat is
    created.
  - **M5:** With another chat's turn running in the background, the note reads "Queued", and the chat starts when that
    turn ends.

- [ ] **Step 4: Commit** with the message "Launcher: start_chat's handoff opens a new chat in the background", then add a
  "## Next publish" CHANGELOG bullet: "Super-handoff can continue the work in a new chat".
