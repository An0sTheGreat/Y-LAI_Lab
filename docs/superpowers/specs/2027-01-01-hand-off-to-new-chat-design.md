# Hand off to a new chat

Status: draft for the owner's approval (2027-01-01).

## Intent

In a chat or Code conversation, the owner can say "do this in a fresh chat" (or type `/handoff`). The model then writes a
self-contained brief, and once the owner confirms, a new chat starts from that brief and does the work. The idea matches
Claude Code's super-handoff and its "start a session" feature. The owner gets a clean context for the new work, and the
current chat stays focused.

## Goals

- The model can propose a new chat only when the owner asked for one in words, or with `/handoff`, in their latest
  message.
- The brief stands on its own: the goal, the current state, the important files, the decisions to keep, what was already
  tried, and where to start.
- Nothing starts until the owner clicks Start. They can edit the brief first.
- The new chat is an ordinary saved chat: same kind (Chat or Code), same project and folders, same agent unless the owner
  changes it. It appears in the sidebar and its reply runs in the background.
- The original chat links to the new one, and gets a short note when the new chat's first reply ends.

## Non-goals

- No chats the model starts on its own initiative, and no "propose a follow-up" cards. The owner always asks first.
- No parallel runs beyond what the app already allows: one background turn at a time.
- No new long-running agent framework. The new chat is a normal turn, and the owner steers it like any other chat.

## Anti-goals

- A brief that leaves the PC without the owner knowing. If the chosen agent is hosted, the card says so.
- A handoff that silently drops the owner's attachments or folders.

## Approaches

1. **An engine tool plus a launcher card (chosen).** Add a new `start_chat` tool, offered the same way `start_project`
   is: only on a turn whose latest user message asks for it. The tool emits a `chat_handoff` event with the brief. The
   launcher shows a card, and Start creates the chat. This reuses an existing, tested pattern, keeps the owner's consent
   step, and adds no new process.
2. **A `/handoff` command the launcher handles with no tool.** The launcher sends a fixed "write a handoff" prompt and
   opens a new chat with the reply. It's simpler, but it only covers the `/handoff` case: "do this in a fresh chat" in
   plain words wouldn't work, and the model can't fold the handoff into the reply it's already writing.
3. **Reuse `delegate`.** The helper already gets a brief, but its work stays inside the current reply and is never a chat
   the owner can open or steer. Rejected: it's the opposite of the fresh, separate chat the owner wants.

## Design

### Engine (`engine/orchestrator.py`)

- `HANDOFF_WORDS`: a regex like `START_WORDS`. It matches `/handoff` or `$handoff`, plus plain phrases such as
  "fresh/new/separate chat/session" next to "do/start/hand off/in". `asked_to_hand_off(request)` checks only the latest
  user message, the way `asked_to_start` does.
- `START_CHAT_TOOL`, a `function_tool("start_chat", ...)` with these fields:
  - `title` (short)
  - `brief` (the full handoff, in Markdown; required)
  - `files` (list, optional)
  It's offered to the lead of Chat turns and Code turns, only when `asked_to_hand_off`. Helpers never get it.
- The handler checks that the brief isn't empty and isn't over about 12k characters. It then emits
  `chat_handoff {title, brief, files}` and returns: "Asked the user to start a new chat with this brief: it starts only if
  they choose Start. Tell them in a sentence and stop."
- A bundled `skills/handoff/SKILL.md` gives the brief's layout: objective, current state, files (and why each matters),
  decisions to keep, failed approaches, checks already run, open questions, and "Start here". Its description names
  `/handoff`, so a user skill of the same name replaces it, as with start-project.
- At most one `start_chat` per turn. A second call returns an error telling the model to put everything in one brief.

### Launcher

- `case "chat_handoff"` in the event switch (next to `code_start`) shows a **handoff card** under the reply:
  - the title
  - the brief, which the owner can expand and edit
  - the agent it will use: the current one, with a picker
  - a hosted-model notice when that agent isn't served on this PC
  - **Start** and **Not now** buttons
- **Start:**
  1. Creates a saved conversation of the same kind in the same project group, with the same folders and granted tools
     (through `_store.Create` and `MoveToGroup`, as `NewStoredChat` does).
  2. Sends the brief as its first user message, with the current chat's attachments that the brief's `files` list names.
  3. Runs that turn parked (`ParkChatTurn`), so the owner stays in the original chat.
  - If another turn is already parked, Start waits until it ends and the card says "Queued".
- **In the original chat:** the card becomes a link to the new chat. When the new chat's first reply ends, one line is
  added: "New chat «title» finished its first reply", with a link. It isn't sent to the model. It's display-only, like
  other trace lines.
- **Not now:** the card is dismissed. The brief stays in the reply's trace, so the owner can copy it.
- **The phone app (WebCode):** shows the same card, with Start and Not now.

### Tests

- Engine:
  - `start_chat` is offered only when the latest user message asks for a hand-off.
  - It emits `chat_handoff` with the brief.
  - It refuses an empty brief and a second call.
  - Helpers never get it.
- Launcher self-test:
  - The card's Start creates one chat in the same group, with the brief as its first message.
  - Not now creates nothing.
  - The hosted-model notice shows for a hosted agent.

## Left to the builder

- The exact wording of the trigger phrases, the card's text and the notice.
- The card's layout, which should follow the existing Start project prompt and the approved concept look.
- How the brief is clipped or split if a model writes one over the limit.
