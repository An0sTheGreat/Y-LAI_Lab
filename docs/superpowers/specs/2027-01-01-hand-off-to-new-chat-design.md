# Super-handoff to a new chat

Status: draft for the owner's approval (2027-01-01, revised after the owner's feedback).

## Intent

The owner uses the **super-handoff** skill (`skills\super-handoff` in the app's skills folder) to write a standalone
continuation prompt. When they invoke it in a chat, the app first asks whether the work should continue in a new chat:

- **Yes:** the model writes the super-handoff, and the app starts a new chat with it as the first message. The new chat
  does the work.
- **No:** the model writes the super-handoff the way the owner asked, either in the chat or to a file, as the skill does
  today. No new chat is started.

This gives the owner a clean context for the next piece of work without copying and pasting.

## Goals

- The question comes first, before any of the handoff is written, so the model writes it for the right destination.
- The question appears only when the owner's message invokes super-handoff (`/super-handoff`, `$super-handoff`, or
  `super-handoff` as a word), or asks for the work "in a new/fresh/separate chat", which also uses super-handoff.
- Yes needs no second confirmation: the handoff goes straight to the new chat once it's written.
- The new chat is an ordinary saved chat: same kind (Chat or Code), same project and folders, same granted tools. It uses
  the agent picked on the card, which defaults to the current one. It appears in the sidebar, and its reply runs in the
  background.
- The original chat links to the new one, and shows a line when the new chat's first reply ends.

## Non-goals

- No chats the model starts on its own initiative. Only the owner's own message triggers the question.
- No change to the super-handoff skill itself. The app uses it as it is.
- No parallel runs beyond what the app already allows: one background turn at a time.

## Anti-goals

- A handoff that leaves the PC without the owner knowing. If the chosen agent is hosted, the card says so.
- A new chat that starts with the skill's wrapper text instead of the prompt itself.

## Approaches

1. **The launcher asks before sending (chosen).** When the owner sends a message that triggers it, the launcher shows
   the card before the turn starts. The answer goes into the request, so the model knows from the start where the
   handoff is going. This doesn't spend model time on a question, and it works the same for every agent, including
   Strata, Basalt and hosted ones.
2. **The model asks mid-turn, through a tool that waits for the owner's answer.** This is more flexible, but the turn
   would wait on the owner with the model loaded, and some agents would be slow to call the tool first. Rejected.
3. **The model writes the handoff first, then the card asks.** This is what the first draft proposed. The owner rejected
   it: the handoff should be written for its destination.

## Design

### Launcher (send path)

- `HandoffAsked(text)`: a regex check on the outgoing message for the triggers listed under Goals.
- When it matches, the launcher shows the **new-chat card** above the input box before sending. The card has:
  - the question "Start this in a new chat?"
  - the agent the new chat will use: the current one, with a picker
  - a notice when that agent is hosted
  - **New chat**, **Here** and **Cancel** buttons. Cancel returns the owner to editing the message.
- The choice goes into the chat request as `handoff: {"target": "new_chat" | "here", "agent": <role>}`.
- The phone app (WebCode) shows the same card.

### Engine (`engine/orchestrator.py`)

- The super-handoff skill is loaded for the turn as it is now, whenever the message invokes it. A plain "in a new chat"
  request also loads it.
- **With `handoff.target == "new_chat"`:**
  - The turn gets a `start_chat` tool: `function_tool("start_chat", ...)` with `title` and `prompt` (the handoff prompt's
    Markdown; required).
  - The turn also gets a note: "The user chose to continue in a new chat. Write the super-handoff, then pass the prompt
    inside its code block to start_chat; do not print it in the reply. Then tell the user in one sentence."
  - The handler checks that the prompt isn't empty and isn't over about 16k characters. If the prompt is still wrapped in
    a markdown code fence, the handler removes the outer fence. It then emits `chat_handoff {title, prompt, agent}`. At
    most one call per turn.
  - Helpers never get the tool.
- **With `handoff.target == "here"`, or no `handoff` field:** nothing changes. The skill writes the handoff where the
  owner asked, in the chat or to a file.

### Launcher (after the turn)

- `case "chat_handoff"`:
  1. Creates a saved conversation of the same kind in the same project group, with the same folders and granted tools
     (through `_store.Create` and `MoveToGroup`, as `NewStoredChat` does).
  2. Sets its agent and sends the prompt as its first user message.
  3. Runs that turn in the background (`ParkChatTurn`), so the owner stays in the original chat.
  - If another turn is already running in the background, the new chat waits and shows "Queued".
- **In the original chat:** a line "Continued in a new chat: «title»" links to the new chat. A second line appears when
  the new chat's first reply ends. Both lines are display-only; the model doesn't see them.
- **If the model ends its turn without calling `start_chat`:** a line says "No handoff was sent to a new chat", and
  nothing is created.

### Tests

- Launcher self-test:
  - `HandoffAsked` matches `/super-handoff`, `$super-handoff`, and "do this in a fresh chat".
  - It doesn't match "handoff.md" or ordinary chat text.
  - A `chat_handoff` event creates one chat in the same group, with the prompt as its first message.
- Engine:
  - `start_chat` is offered only with `handoff.target == "new_chat"`, and never to helpers.
  - The handler emits `chat_handoff` and removes an outer code fence.
  - It refuses an empty prompt and a second call.
  - With `here`, the turn has no `start_chat`.

## Left to the builder

- The exact wording of the trigger phrases, the card's text and the notice.
- The card's layout, which should follow the existing Start project prompt and the approved concept look.
- What happens if the model's prompt goes over the limit.
