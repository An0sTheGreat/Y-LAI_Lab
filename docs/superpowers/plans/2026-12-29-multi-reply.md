# Multi-reply Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Chats on Basalt reply side by side, up to Basalt's real slot count (at most 5), behind a Single/Multi setting. Single
mode behaves exactly as today.

**Architecture:** Every per-reply field on `MainWindow` moves into a `ChatTurn` object. The app keeps a list of running turns and
one "current" turn (`_cur`). The old field names become properties of `_cur`, so existing code reads the same names. Every entry
point that handles one reply (its output lines, the awaits in `RunTurn`, tool callbacks) sets `_cur` to that reply first. Basalt
starts with `--max-running 5` in Multi, and the app reads the real slot count from Basalt's `/metrics`.

**Tech Stack:** WPF .NET 8 launcher (`launcher/AgentOrchestrator`), Python engine (`engine/orchestrator.py`), the embedded phone
web app (`launcher/AgentOrchestrator/web`).

**Spec:** `docs/superpowers/specs/2026-12-29-multi-reply-design.md`

## Global Constraints

- Branch `multi-reply` in worktree `.claude/worktrees/multi-reply`. Nothing is merged to master or published without the owner's
  word.
- Single mode (the default) must keep today's behaviour and code path. Multi is off for Tandem, Dual and Tri workflows, voice
  calls, Remote mode on a connected PC, project runs, and non-Basalt workers.
- At most 5 replies at once, and never more than Basalt's `live.slots.total` from `GET /metrics`.
- Basalt args: Multi → `--max-running 5`; Single → `--max-running 1`. Every other serve arg is unchanged.
- Session header on Basalt requests: `x-session-id: <conversation id>`.
- Waiting notes, exact copy: "Waiting for a free slot…", "Waiting for other replies before the picture…" (videos say "…before the
  video…").
- Setting label "Replies at once", choices "Single" and "Multi (up to 5)". The popover shows the real count when Basalt runs:
  "Multi: N replies at once".
- Public repo: no personal info in code, comments, tests or commits. Say "the owner".
- Commits: `git commit -F <file>`, message ending `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never `--no-verify`.
  Never commit `dist/`.
- Builds: `dotnet build -c Debug -nologo -v q -clp:ErrorsOnly` in `launcher/AgentOrchestrator`, run hidden at BelowNormal
  priority.
- Smokes run behind the owner's windows (the smoke modes already do this). Never start the real Basalt, Strata or Comfy from a
  smoke.
- Never stop processes you didn't start, and stop yours by pid. Never touch the owner's tray app or Basalt.
- Edit files only with the Edit/Write tools, never PowerShell Get-Content/Set-Content.

## Review Focus

1. **Two replies streaming at once with interleaved output.** Each chat's view, saved history, pictures and file chips hold only
   its own reply. Pinned by `--multi-reply-smoke` checks M1–M3 (Task 4, Task 5).
2. **One reply ends while another streams.** Cards, the header and live speed stay "Replying" for the one still running, and the
   running chat's Stop still works. Pinned by M4 (Task 5).
3. **A phone send into chat B while chat A replies on the desktop.** B starts at once, A keeps streaming in its parked view, and
   both save. Pinned by M6 (Task 7).
4. **A tool answer arriving after another reply became current**, for example the browser or picture callback finishing late. The
   answer goes to the asking reply's process and view. Pinned by M5 (Task 6).
5. **Closing the app with two replies running.** Both are saved with the interrupted note, and both engine processes are stopped.
   Pinned by M7 (Task 7).

---

## Testing approach

- A new smoke mode, **`--multi-reply-smoke`**, lives in `MainWindow.MultiReplySmoke.cs` and is registered in `App.xaml.cs` beside
  `--run-smoke`. It follows `WebSendSmoke`'s stand-in engine pattern (`MainWindow.WebApp.cs`): it writes a fake `orchestrator.py`
  into a temp workflow root.
  - The fake engine prints `@@AO {json}` events.
  - Before each step it waits for a go-file named for its request. The smoke releases the files in an order it chooses, which
    interleaves the replies' output.
- The fake engine prints a different text per conversation (`"Reply A1"`, `"Reply B1"`, …), so a leak shows up as the wrong text in
  a chat.
- Basalt is stood in for with the `--basalt-smoke` seams (`Basalt.Spawn`, `Basalt.Probe`). A new seam, `Basalt.Metrics`, returns
  the `/metrics` body.
- Each check is named M1…M8, and the smoke prints `multi-reply-smoke: <check>: <why>` on failure.
- Narrow checks per task: build, `--self-test` when `LauncherLogic`/`Basalt.cs` logic changes, and `--multi-reply-smoke`.
- Full `--ui-smoke` runs once after Task 3 and once at the end, because breaking Single mode is the main risk. This is an exception
  to the owner's minimal-testing rule, so the controller asks the owner before each run.

---

### Task 1: Basalt Single/Multi and the real slot count

**Files:**
- Modify: `launcher/AgentOrchestrator/Basalt.cs` (`ServeArgs`, self-test asserts near lines 480–500, new `Metrics` seam and
  `SlotsFrom`)
- Modify: `launcher/AgentOrchestrator/MainWindow.Basalt.cs` (the popover's `oneAtATime` toggle near line 863; the start path near
  line 537; a new `_basaltSlots`)
- Modify: `launcher/AgentOrchestrator/Models.cs` (comment on `BasaltOneAtATime`: false now means Multi)

**Interfaces:**
- Produces: `internal int BasaltSlots` on MainWindow. It is 1 unless Basalt is running in Multi, in which case it holds
  `live.slots.total` from `/metrics`, capped at 5.
- Produces: `public static Func<int, Task<(int Status, string Body)>> Metrics` on `Basalt` (GET `/metrics` on the port).
- Produces: `public static int SlotsFrom(string metricsJson)`. It returns `live.slots.total`, or 1 when that is missing or
  unparsable.
- Produces: `bool MultiReplyOn => !_settings.BasaltOneAtATime`.

- [ ] **Step 1: Update the self-test asserts in `Basalt.cs` first.**
  - With `oneAtATime: true` the args end `--max-running 1` in the same place as today.
  - With `oneAtATime: false` they carry `--max-running 5` in that place.
  - Add `SlotsFrom("""{"live":{"slots":{"total":3,"active":0}}}""") == 3`, `SlotsFrom("{}") == 1` and `SlotsFrom("nope") == 1`.
- [ ] **Step 2: Build and run `--self-test`.** Expect FAIL on the new asserts.
- [ ] **Step 3: Implement.**
  - `ServeArgs`: always pass `--max-running`, with 1 or 5.
  - Add `SlotsFrom` and the `Metrics` seam.
  - After Basalt reports running, read `/metrics` once into `BasaltSlots` (1 when Single, or when the read fails). Reset it to 1
    when Basalt stops.
  - Popover:
    - The toggle becomes "Replies at once" with Single and Multi (up to 5), with a status line "Multi: N replies at once" while
      Basalt runs.
    - Changing it while `_chatBusy` toasts "Wait for the replies to finish" and reverts.
    - Otherwise it saves and restarts Basalt as other engine settings do.
  - Presets keep their `OneAtATime` as today.
- [ ] **Step 4: Build, `--self-test` and `--basalt-smoke`.** Expect PASS (update the smoke's expected serve-arg strings at
  `MainWindow.Basalt.cs:1275` and `:1822` to include `--max-running 1`).
- [ ] **Step 5: Commit** ("Basalt: Replies at once, Single or Multi, and the real slot count").

### Task 2: Session header on Basalt requests

**Files:**
- Modify: `launcher/AgentOrchestrator/LauncherLogic.cs` (`BuildChatRequest`, new optional `session` parameter, written as
  `"session"`, and its self-test near line 2456)
- Modify: `launcher/AgentOrchestrator/MainWindow.Chat.cs` (`ChatRequest` passes `_chatConv?.Id`) and the Code request builder (it
  passes `_codeConv?.Id`)
- Modify: `engine/orchestrator.py` (`ApiClient`: a `session` attribute; `_request_at` and `_stream_chat` add `x-session-id` when it
  is set; the chat path sets it from `request.get("session")`)
- Test: `engine/test_orchestrator.py`, one new test `test_session_header_sent`

**Interfaces:**
- Produces: request JSON key `"session"` (string, omitted when empty). `ApiClient.session: str`.

- [ ] **Step 1: Write `test_session_header_sent`.** It builds an `ApiClient` with `session="conv-1"`, patches `urlopen` to capture
  the `Request`, calls `_stream_chat`, and asserts `req.get_header("X-session-id") == "conv-1"`. A second client without a session
  asserts the header is absent.
- [ ] **Step 2: Run** `python -m unittest test_orchestrator.<Class>.test_session_header_sent` in `engine/`. Expect FAIL.
- [ ] **Step 3: Implement.** Also add a launcher self-test assert: `BuildChatRequest(..., session: "c1")` has `"session":"c1"`, and
  it is absent without one.
- [ ] **Step 4: Run** the one unittest, a build and `--self-test`. Expect PASS.
- [ ] **Step 5: Commit** ("Engine: name the conversation's session on each request").

### Task 3: `ChatTurn` and the current-reply switch, no behaviour change

**Files:**
- Create: `launcher/AgentOrchestrator/MainWindow.Turns.cs`
- Modify: every file that declares the moved fields (`MainWindow.Chat.cs`, `MainWindow.Queue.cs`, `MainWindow.xaml.cs`,
  `MainWindow.ImageGen.cs`, `MainWindow.Thinking.cs` and any others the inventory finds). The declarations are removed there, and
  their uses stay.

**Interfaces:**
- Produces (in `MainWindow.Turns.cs`):
  - `private sealed class ChatTurn`. It holds every per-reply field as a public field with the same type and initial value. Start
    from the inventory in the spec, "The reply object", and add any per-reply field found by grepping the files it touches. It
    also holds `public bool Busy;`, its own `ConcurrentQueue<string> Lines`, and the parked-view fields (`ParkedView`,
    `ParkedConv`, `ParkedContext`, `ParkedContexts`).
  - `private ChatTurn _cur = new();` (an idle placeholder, never null).
  - `private readonly List<ChatTurn> _turns = new();` (running turns only).
  - `private ChatTurn? TurnOf(Process? asker)` and `private ChatTurn? TurnOf(Conversation c)`.
  - `private void Use(ChatTurn t) => _cur = t;`.
  - Properties with the old names: `private Conversation _turn { get => _cur.Conv; set => _cur.Conv = value; }`, and the same for
    each moved field.
  - `_chatBusy` becomes `private bool _chatBusy { get => _busyHeld || _turns.Any(t => t.Busy); set => _busyHeld = value; }`.
    `SetChatBusy(busy)` sets `_cur.Busy` and adds or removes `_cur` in `_turns`; it no longer assigns `_chatBusy`.
  - `_parked`, `_parkedConv`, `_parkedContext`, `_parkedContexts` become properties of `_cur`'s parked fields.
- Ruling for the implementer: `RunTurn` creates a new `ChatTurn` per turn, unless it's a re-run, which reuses the old one. It calls
  `Use(turn)` at its start and again after every `await`. This task leaves the single-turn gate (`_chatBusy && !rerun`) in place,
  so only one turn ever runs.

- [ ] **Step 1: Create the smoke harness.**
  - Add `MainWindow.MultiReplySmoke.cs` with check **M0**: one chat, one reply through the fake engine in Single mode. The view
    shows "Reply A1", the saved history is user then assistant "Reply A1", `_chatBusy` is false afterwards, and `_turns` is
    empty.
  - Register `--multi-reply-smoke` in `App.xaml.cs`.
- [ ] **Step 2: Build and run** `--multi-reply-smoke`. Expect FAIL (`_turns` doesn't exist).
- [ ] **Step 3: Move the fields.**
  - Move the fields into `ChatTurn` and add the properties, `_cur` and `Use`.
  - Make `SetChatBusy` per turn as described in Interfaces.
  - In `RunTurn`, create the turn and re-`Use` it after each await (`LocalApiLoadDone`, `WaitForVideoAsync`, `RestoreNowAsync`,
    `ReadyAgentAsync`, `FreeGpuForChatAsync`, `WaitForExitAsync`/`WhenAny`).
- [ ] **Step 4: Build, `--self-test` and `--multi-reply-smoke`.** Expect PASS. Then, with the owner's OK, run the full
  `--ui-smoke` once. Expect PASS, the same result as master.
- [ ] **Step 5: Commit** ("Chat: a reply's state lives in its ChatTurn (no change in behaviour)").

### Task 4: Each reply's own output queue and pump

**Files:**
- Modify: `MainWindow.Chat.cs` (`RunTurn`'s `Read` enqueues into `turn.Lines`), `MainWindow.xaml.cs` (`DrainLines`, `StartPump`,
  `StopPump`, the silence timer)
- Modify: `MainWindow.MultiReplySmoke.cs`

**Interfaces:**
- Consumes: `ChatTurn.Lines`, `Use`, `_turns`.
- Produces: one `_pump` and one `_quiet` timer for the whole app. Each tick drains every running turn's `Lines` with `Use(turn)`
  around its drain, then restores the previous `_cur`. Project runs keep the shared `_lines`. The pump stops when no turn runs and
  no project run streams.

- [ ] **Step 1: Add check M1.**
  - Two `ChatTurn`s on two conversations (one shown, one parked), built directly the way the existing smokes build a turn.
  - Enqueue interleaved delta lines for each ("Reply A1", "Reply B1", "Reply A2", …).
  - Run one drain, then assert each conversation's reply text holds only its own deltas, in order.
- [ ] **Step 2: Build and run the smoke.** Expect FAIL on M1.
- [ ] **Step 3: Implement** per-turn draining. The silence timer's state (`_quietShown`, `_quietTool`) is per turn.
- [ ] **Step 4: Build, then run the smoke (M0, M1).** Expect PASS.
- [ ] **Step 5: Commit** ("Chat: each reply's output drains into its own chat").

### Task 5: Replies side by side, including the gate, parking and what a finished reply resets

**Files:**
- Modify: `MainWindow.Turns.cs` (gate), `MainWindow.Chat.cs` (`RunTurn`'s gate, `ParkChatTurn`/`UnparkChatTurn`,
  `OpenChatConversation`, `NewChat_Click`, `FinishChatTurn`, `SaveChatConversation`, `RunningId`, `ChatTurnShown`,
  `RefreshChatInput`), `MainWindow.Queue.cs` (`Queues`, `SendOrQueue`, `AfterTurn`), `MainWindow.Sidebar.cs` (running markers),
  `MainWindow.xaml.cs` (`Activate`, cards), `MainWindow.Profile.cs` (`TimeTask`)
- Modify: `MainWindow.MultiReplySmoke.cs`

**Interfaces:**
- Consumes: `BasaltSlots`, `MultiReplyOn` (Task 1), `ChatTurn` (Task 3).
- Produces: `private bool CanRunAlongside(Conversation c, string role)` in `MainWindow.Turns.cs`. It returns true when all of these
  hold:
  - `MultiReplyOn` and `BasaltSlots > 1`;
  - `BasaltWorker(role)`, and every running turn's role is a Basalt worker;
  - `TurnOf(c) is null`;
  - the new turn isn't Code while a Code turn runs;
  - the workflow is solo, `!InCall`, `!InRemote`, `_process is null`, `_loadingRole is null`, and no picture or video holds the GPU
    (`ImageBusy` false and no video running);
  - `_turns.Count < BasaltSlots`.
- Produces: `private IReadOnlySet<string> RunningIds`. `RunningId` stays as "the current turn's id" for existing callers.
  Deletion checks and sidebar markers use `RunningIds`.
- Rulings for the implementer:
  - `RunTurn` refuses as today unless `!_chatBusy || CanRunAlongside(c, role)`.
  - `Queues` becomes "this conversation has a running turn, or `_chatBusy` and not `CanRunAlongside`".
  - With `_turns.Count == BasaltSlots`, the message queues as today in its conversation, and its row and hint read "Waiting for a
    free slot…".
  - `AfterTurn` of any turn sends the shown conversation's queued message when it can now run.
  - Parking: the parked fields live on each `ChatTurn`.
    - Opening a chat whose turn is parked unparks it.
    - Before that, if the chat on screen has a running turn, park it.
    - `NewChat_Click` and `OpenChatConversation` park the shown running turn whatever other turns are parked.
  - `FinishChatTurn`:
    - cards go Idle only for roles no other running turn uses;
    - `StopLocalServer` runs only when no other turn runs;
    - the header ("Ready"), `SetActivity(false)` and `TimeTask(false)` happen only when `_turns` becomes empty;
    - `_chatClosed` and `_callLive` are per turn.
  - The suggested next message (`_suggestion`, `_suggestProcess`, its `_turnId` tag) is per conversation. A turn starting in one
    chat doesn't drop another chat's suggestion. `StopSpeaking()` in `StartTurn` runs only when the turn's conversation is the one
    being read aloud.
  - The composer's hint in a conversation with no reply of its own, while others run and it can run alongside: "Enter to send,
    Shift+Enter for a new line".

- [ ] **Step 1: Add checks M2, M3 and M4, using the fake engine and a stand-in Basalt worker with `BasaltSlots = 3`.**
  - **M2:** Send in chat A, then open chat B and send. B's turn starts while A's runs (`_turns.Count == 2`). Release B's go-file
    first, then A's. Each saved conversation holds only its own user message and reply.
  - **M3:** A third send in chat C starts. A fourth in chat D queues with "Waiting for a free slot…". When one turn ends, D starts.
  - **M4:** When A ends while B runs, the header still reads "Replying", B's card is still active, and B's Stop is visible and
    stops B only. In Single mode (`BasaltOneAtATime = true`), B's send queues as today.
- [ ] **Step 2: Build and run the smoke.** Expect FAIL on M2–M4.
- [ ] **Step 3: Implement** the gate, parking and finishing as ruled above.
- [ ] **Step 4: Build and run the smoke (M0–M4).** Expect PASS.
- [ ] **Step 5: Commit** ("Chat: replies on Basalt run side by side in Multi").

### Task 6: Tools answer the reply that asked; shared tools take turns; pictures wait

**Files:**
- Modify: `MainWindow.Chat.cs` (the `approval`/`browser`/`image`/`video`/`computer` cases pass the turn), `MainWindow.ImageGen.cs`
  (`AnswerImageAsync`, lines ~1915/1980/2038 compare `asker == _chatProcess`), `MainWindow.VideoQueue.cs` (~364),
  `MainWindow.Browser*.cs`/`MainWindow.Computer.cs` (their `Answer…Async`), `MainWindow.Permissions.cs:55`,
  `MainWindow.Sandbox.cs:26,73`
- Modify: `MainWindow.MultiReplySmoke.cs`

**Interfaces:**
- Consumes: `TurnOf(Process?)`, `Use`.
- Produces: `private readonly SemaphoreSlim _toolLane = new(1, 1);`. The browser, the computer tool and approval prompts each take
  it for the length of one call.
- Rulings for the implementer:
  - Every `Answer…Async` calls `Use(TurnOf(asker) ?? _cur)` after each await, before it touches reply state.
  - Answers are written to `asker`, never `_chatProcess ?? _process`.
  - `AnswerImageAsync` and `AnswerVideoAsync`: while `_turns.Count(t => t.Busy) > 1`, set that reply's status to "Waiting for
    other replies before the picture…" (or "…before the video…") and wait, polling every 250 ms, until it's the only one. Then
    continue as today.

- [ ] **Step 1: Add check M5.**
  - Two running turns A and B. A's fake engine asks for a browser call.
  - While the stub browser answer is pending, B's lines drain (so `_cur` is B).
  - When the stub returns, the answer is written to A's process's stdin and A's view shows the status.
  - Also: an image request from A while B runs shows the waiting note on A, and it only proceeds after B ends. Stand in for the
    picture with the existing `--ui-smoke` image stub seams.
- [ ] **Step 2: Build and run the smoke.** Expect FAIL on M5.
- [ ] **Step 3: Implement** per the rulings.
- [ ] **Step 4: Build and run the smoke (M0–M5).** Expect PASS.
- [ ] **Step 5: Commit** ("Chat: tools answer the reply that asked; pictures wait for the other replies").

### Task 7: Stop, closing, the sidebar and the phone

**Files:**
- Modify: `MainWindow.Chat.cs` (`StopTurn`, `StopWork_Click`, `SaveInterruptedTurn`), `MainWindow.xaml.cs` (closing handler,
  Ctrl+Shift+X), `MainWindow.Sidebar.cs` (delete refusal uses `RunningIds`), `MainWindow.WebApp.cs` (`WebStatus`, per-conversation
  busy in web events and state), `MainWindow.Remote.cs` (`RemoteSend` returns `queued: false` when it started at once),
  `web/js/*` only if the phone reads a global busy flag
- Modify: `MainWindow.MultiReplySmoke.cs`

**Interfaces:**
- Consumes: `RunningIds`, `TurnOf(Conversation)`.
- Produces: `StopTurn(ChatTurn t)`. The Stop button and Ctrl+Shift+X stop `TurnOf(shown conversation)`.
  `SaveInterruptedTurn()` saves every running turn. The closing handler kills every turn's process with
  `LauncherLogic.KillTreeExceptLlama`.

- [ ] **Step 1: Add checks M6, M7 and M8.**
  - **M6:** A runs on the desktop. `POST /api/send` for chat B (as `WebSendSmoke` does) starts B at once (`queued:false`). A keeps
    streaming in its parked view. Both save their own replies. The phone's state shows both as replying.
  - **M7:** With two running, call the closing path's save-and-kill. Both conversations are saved with `InterruptedReply`, and both
    fake engine processes have exited.
  - **M8:** Deleting a chat whose reply runs is refused for both running chats, not only the current one.
- [ ] **Step 2: Build and run the smoke.** Expect FAIL on M6–M8.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Build and run the smoke (M0–M8), `--webapp-smoke`, and `node --test` in `web/` if the web JS changed.** Expect PASS.
- [ ] **Step 5: Commit** ("Chat: Stop, closing, the sidebar and the phone know every running reply").

### Task 8: Full check, the changelog, and the real-Basalt measurement

**Files:**
- Modify: `CHANGELOG.md` (under `## Next publish`, a "Multi-reply (test build)" bullet). CHANGELOG is LF-only.

- [ ] **Step 1:** With the owner's OK, run the full `--ui-smoke` and `--self-test` once. Expect PASS.
- [ ] **Step 2:** Commit the changelog.
- [ ] **Step 3 (manual, the owner says when the GPU is free):**
  - Start the worktree's Debug build in its own data folder against the real Basalt, with Qwen4-35B-A3B at the owner's preset and
    Multi.
  - Record the start log's slot line, `/metrics` `live.slots.total`, VRAM and free RAM.
  - Record per-reply speed with 1, 2 and 5 replies.
  - Report the numbers. Stop only the Basalt this step started, by pid.
