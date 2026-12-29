# Multi-reply: several chats replying at once on Basalt

Status: draft, written 2026-12-29 for the owner's review. Test build on branch `multi-reply`, merged later only on the owner's word.

## Why

Today the app runs one reply at a time. A message in a second chat waits in the queue until the first reply ends. The owner wants
chats to reply side by side with no queueing. Each reply gets slower while others run, and gets its full speed back as soon as the
others end. The first target is Basalt running Qwen4-35B-A3B, which can serve several requests at once (`--max-running N`, up to 64).

## Goals

- A setting, **Replies at once: Single / Multi (up to 5)**, in Basalt's settings popover. It replaces today's "One at a time"
  switch (`BasaltOneAtATime`, `Basalt.cs`) and defaults to Single.
- With Multi on and the chat's worker on Basalt, sending a message in another chat starts its reply at once. Up to the number of
  slots Basalt actually started (at most 5) can run together. Each chat shows its own "Replying…", Stop and context.
- Phone chats behave the same way: a phone send starts its reply alongside any others.
- Single mode stays exactly today's behaviour and code path.

## Non-goals (this test build)

- llama.cpp workers (Glimmer and others). They come later, through llama-server's Parallel slots (`n_parallel`, `-np`).
- Two Code replies at once (Code can park only one reply, and two could edit the same project files).
- Project runs (`_process`) alongside replies: they swap models.
- Tandem, Dual and Tri workflows, voice calls, and Remote mode on a connected PC: Multi is off for these.

## Anti-goals

- One chat's text, pictures, tools or saved history landing in another chat. This is the failure that matters most.
- Single mode getting slower or behaving differently.
- Out-of-memory crashes or a Basalt restart while replies run.

## Approaches considered

1. **Current-reply switch (picked by the owner).** Everything one reply owns moves into a reply object, and the app keeps a list
   of them. Existing code keeps reading the reply's state through the same names, which now point at the reply being handled at
   that moment. Each reply's output, waits and callbacks set that pointer before they run. Smaller diff, and Single mode is
   unchanged. Risk: a spot that forgets to set the pointer writes into the wrong chat. Tests that run replies with interleaved
   output cover this.
2. **Full rework.** The same reply object, but every method takes its reply as a parameter. Cleanest, but it touches nearly every
   chat file and is the most likely to break Single mode. Not picked.
3. **A separate runner for the extra replies.** Dropped: it copies the ~200-line event handler (`HandleChatEvent`) and loses
   tools, pictures and steering.

## Design

### Basalt

- Multi starts Basalt with `--max-running 5`. Single passes `--max-running 1`. Since Basalt 0.7.2, leaving the flag out also
  means 1, so today's "One at a time" off does nothing (`Basalt.ServeArgs`, `Basalt.cs:373`). This fixes that.
- The KV-on-the-card limit (`--kv-resident`, 32768 in the Qwen4 preset) stays as configured. Each slot holds its own resident
  block of about 0.7 GiB at int8 on Qwen4, so 5 slots use roughly 3.5 GiB of extra VRAM. That leaves fewer experts on the card, so
  even a lone reply runs a bit slower in Multi.
- Basalt may start fewer slots than asked when they don't fit (its start log says how many). The app reads the real number, from
  the start log or `/health`, and allows that many replies at once. The popover shows it, for example "Multi: 3 replies at once".
- Changing Single/Multi restarts Basalt, so the switch is refused while any reply runs.
- Basalt presets carry `OneAtATime` today. The new setting is stored the same way, so a preset keeps its choice.
- The engine sends a session header (`x-session-id` set to the conversation id) on Basalt requests. Each chat then stays on its
  own slot and its next message continues from the K/V already there (see Basalt's `running.md`, "Session affinity"). Today no
  session header is sent.
- RAM: Basalt stops a request when free RAM stays under `--ram-reserve-mib` (4096) for 10 s. Each extra slot keeps its
  conversation in RAM, and each reply runs its own Python engine process. This needs measuring on the real machine.

### The reply object

These per-reply fields move from `MainWindow` into a reply object (an incomplete list; the plan's inventory step finds the rest):
`_turn`, `_reply`, `_chatProcess`, `_chatRequestFile`, `_chatTempFolder`, `_turnFolder`, `_pendingUser`, `_pendingUserTime`,
`_turnUserImages`, `_steered`, `_steering`, `_turnSteers`, `_turnWorker`, `_turnRole`, `_turnLoading`, `_turnTitle`, `_turnShots`,
`_pendingShot`, `_turnBegan`, `_rerunTool`, `_tandemPair`, `_chatError`, `_chatStopRequested`, `_activeRole`, `_chatClosed`,
`_callLive`, `_toolArgs`, `_quietTool`, `_quietShown`, `_llamaProgressMs`, `_turnId`, `_suggesting`, `_interruption`,
`_codeStartRequested`, `_chatTurnPicture`, `_pendingSaved`, `_turnCompleted`.

- The old names become properties of the current reply. In Single mode there is only ever one, so behaviour is unchanged.
- `RunTurn` sets the current reply again after every `await`.
- Each reply has its own line queue. The pump applies each reply's lines with that reply set as current (today: one `_lines`
  queue, one `_pump` and one `_quiet` timer).
- Test seams that assign these fields directly (`LlamaPoll.cs`, `Search.cs`, `WebApp.cs`, the smokes) keep working through the
  property setters.

### "Busy" split in two

- `_chatBusy` today means both "a reply is running" and a short "models are in use" lock. About 30 places set the lock: dictation,
  model loads, unloads, Local API, sync apply, attachments, model settings, web settings.
- It becomes "a reply is running or the lock is held", which every lock check keeps using.
- Each conversation separately knows whether its own reply is running. The composer, Stop, the hint line, the sidebar marker and
  the phone read that.

### Parking several chats

- Today one running chat can be parked off screen while another chat is shown (`_parked`, `_parkedConv`, `_parkedContext`,
  `_parkedContexts`).
- This becomes a map from conversation id to parked view. Opening a parked chat brings it back, after parking the chat being left
  if its reply is still running.
- A reply that ends while parked saves its own conversation (today's `SaveChatConversation` parked branch, made per entry).
- Phone sends open the conversation on the desktop (`RemoteSend` calls `OpenChatConversation`), so they depend on this.
- `RunningId` becomes a set of running ids. Deleting any chat in it is refused.

### What a finished reply resets

`FinishChatTurn` today:
- sets every worker card to Idle and clears live stats;
- clears `_chatClosed` and `_callLive`;
- stops the local server when "keep loaded" is off;
- sets the header to "Ready" and stops the activity animation and the task timer (`SetChatBusy`);
- sends the next queued message (`AfterTurn`).

With several replies:
- A card goes idle only when no running reply uses that worker.
- The header, animation and timer go idle only when no reply is running.
- Per-reply lists are cleared for that reply only.
- The local server stops only when no reply is running.
- "Reply finished" notifications stay per reply.
- The suggested next message (`_suggestion`) is per conversation, and a reply starting in one chat doesn't drop another chat's
  suggestion. Read-aloud stops only for the conversation being replied to.

### Tools that answer later

- `AnswerImageAsync`, `AnswerVideoAsync`, `AnswerBrowserAsync`, `AnswerComputerAsync`, the sandbox approval and the permission
  answers (`Permissions.cs`, `Sandbox.cs`) receive the asking process. After their awaits, though, they read `_chatProcess`,
  `_reply` and `_turnRole`.
- They look up the reply by its process instead.
- Answers go to the process that asked, not `_chatProcess ?? _process`.
- The in-app browser, the computer tool and approval prompts each exist once. Their calls take turns: a second reply's tool call
  waits until the first one's is answered. Other replies keep streaming meanwhile.

### Pictures and videos

- A picture or video stops Basalt to free the GPU and restarts it afterwards (`_restoreBasalt`, `ImageGen.cs`). That would cut off
  the other replies.
- A picture or video request from a reply waits, shown as "Waiting for other replies before the picture…", until its reply is the
  only one running. Then it runs as today.
- A new reply sent while a picture is running waits for the picture, as today.

### Gate: when a new reply may start alongside

The checks in `RunTurn` (`_chatBusy && !rerun` refuses today) and `SendOrQueue` start a reply at once when all of these hold:
- Multi is on and Basalt is running with more than one slot;
- the new reply's worker is on Basalt, and every running reply is on Basalt;
- this conversation has no reply of its own running (in that conversation, Enter still interrupts and Ctrl+Enter still steers, as
  today);
- the new reply is a Chat reply, or a Code reply while no other Code reply runs;
- the workflow is Solo, no call is active and this PC isn't in Remote mode;
- no project run, model load or picture holds the models;
- fewer replies are running than Basalt's slot count.

Otherwise the message waits as today.

### Defaults the owner can change

1. **More messages than free slots:** the next one waits for the first free slot, shown as "waiting for a free slot".
2. **A chat on a non-Basalt model while Basalt replies run:** it waits for them to finish, since both models can't fit on the
   16 GB GPU.
3. **A picture or video request:** it waits until its reply is the only one running (see Pictures and videos).

### Stop and closing

- Each chat's Stop button stops that chat's reply. Ctrl+Shift+X stops the reply of the chat on screen.
- Closing the app saves every running reply's partial text with the interrupted note (`SaveInterruptedTurn`, for each reply) and
  stops every reply's engine process.

### Phone

- Per-conversation running state in the web events and status: `WebStatus` reads the conversation's own reply, not `_reply`.
- A send to a chat that can start at once returns `queued: false`.

### Engine

- Each reply already runs its own `orchestrator.py` process with its own scratch folder.
- Memory and knowledge open their SQLite databases per use (`orchestrator.py`, learning tools), so concurrent writes wait on
  SQLite's lock (5 s default) rather than fail. Watch for `database is locked` in testing.
- New: the session header on Basalt requests (see Basalt above).

## Testing

- A fake engine runs three replies at once with interleaved deltas, tools and a picture request. Checks:
  - each chat's view and saved history hold only its own text and files;
  - cards and the header go idle only after the last reply ends;
  - Stop in one chat leaves the others running;
  - closing mid-reply saves every reply.
- Phone send into a second chat while one replies: it starts at once, and both save correctly.
- The existing chat, queue, parking, phone and call smokes stay green in Single mode.
- One real run when the owner says the GPU is free: Basalt with `--max-running 5` on Qwen4 at the owner's settings. Read the
  slot count, VRAM and RAM, and the per-reply speed with 1, 2 and 5 replies.

## Unverified, to check first

- How many slots Basalt starts for Qwen4 with `--kv-resident 32768` on the 16 GB card. Basalt's docs list kv-resident's per-slot
  windows for Flash-Next. Qwen4's behaviour with it is assumed to be the same.
- Whether `/health` reports the slot count, or only the start log does.
- The full list of per-reply fields. The inventory above comes from reading `MainWindow.Chat.cs`, `Queue.cs`, `xaml.cs`,
  `ImageGen.cs` and `VideoQueue.cs`, not every file.

## Left to the builder

- The reply object's name and which file it lives in.
- How the pump schedules several replies' lines.
- The wording of the waiting notes.
