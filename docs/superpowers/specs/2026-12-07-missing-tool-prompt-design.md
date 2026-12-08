# Missing-tool prompt: turn a purpose's dropped tool on for a message or a conversation (design)

Status: approved by the owner 2026-12-07 (approach 1, removable chips).

## Intent

A worker's purpose drops tools (Coding drops making pictures, the browser and computer control; General drops the
browser and delegation; see `prompts/purposes.json`, `drop_chat` / `drop_code`). When the user asks for something only a
dropped tool can do, the model cannot do it and improvises: asked to turn an attached cat photo into a demon, the Basalt
worker (Coding) tried to install packages and download image models. Instead, the app should notice and ask the user
whether to turn that one tool on, for this message or for the rest of the conversation.

## Goals

- The model asks for a dropped tool when the request needs it; the user answers with one tap.
- Three answers: **Enable <tool> for this message**, **Enable <tool> for this conversation**, **No**.
  - This message: the tool is on until the model finishes answering the current message.
  - This conversation: the tool is on for every later turn of this conversation (saved with it).
  - No: the model is told the user declined and answers without it.
- A new conversation always starts with the worker's own purpose. The worker's settings never change.
- Per tool: each dropped tool is asked for and granted on its own.
- Works the same in Chat and Code, on the PC and on the phone.
- A backstop for models that do not ask: a command that works around a dropped tool shows the same prompt instead of
  running.
- The PC's chat options menu gets a Purpose picker, as the phone's options sheet has (a45d2ff). It sets the Chat worker's
  purpose, as Settings > Agents does.

## Non-goals

- No change to the worker's purpose from the prompt (the Purpose picker is the way to do that).
- No word matching on the user's message, no extra model call per message.
- No new tools: only the tools the purpose dropped can be granted (a purpose only filters, `purpose_tools`).

## Anti-goals

- A prompt on every message, or one the user has already answered: once a tool is granted or refused, the model is not
  offered `ask_for_tool` for it again in that message (refused) or at all (granted).
- A grant that leaks into another conversation or into the worker's settings.
- Blocking ordinary commands: only the workaround patterns below trigger the backstop.

## Approaches considered

1. **The model asks (chosen).** A small `ask_for_tool` tool, offered only when the purpose dropped at least one tool, lists
   the dropped tools by name and one-line job. The model calls it with the tool and a short reason; the user answers on
   the existing approval card. Plus the workaround backstop. Costs one short tool in the list; the model knows best what
   it needs.
2. Word matching on the user's message against each dropped tool's job. Free, but often wrong ("draw a diagram in code")
   and misses other wordings. Dropped.
3. A separate check (a quick model call) on every message. Accurate, but adds delay to every message and may need a model
   loaded. Dropped.

## How it works

**Engine (`engine/orchestrator.py`)**
- The request gets `granted_tools`: the conversation's granted tool names (from the launcher). `purpose_drops` leaves
  these out of the drop set, so they are offered from the turn's start.
- `ask_for_tool(tool, reason)`: offered when the purpose drops at least one tool not already granted. Its description
  lists those tools ("generate_image: make and edit pictures", "browser: open and read web pages", ...). Its handler asks
  the user through the existing approval path (`ask_user` / `launcher_call("approval")`) with kind `tool`, the tool's
  plain name and the model's reason; the answer is `message`, `conversation` or no.
  - Granted: the tool (and its handler, kept aside when the purpose filtered it) is added to the running loop's tools, so
    the model can call it on its next step of the same turn. A `conversation` answer also emits a `tool_granted` event
    so the launcher saves it on the conversation.
  - Refused: the result tells the model the user declined and to answer without it; `ask_for_tool` is not offered for
    that tool again this turn.
- Backstop: before `run_command` runs, a command matching a workaround for a dropped, ungranted tool gets the same prompt
  instead of running:
  - for `generate_image`: installing image-generation packages (diffusers, stable-diffusion, comfyui and the like) or
    downloading model weights (.safetensors, .gguf, .ckpt, Hugging Face downloads);
  - for `browser`: installing or driving browser automation (playwright, selenium, puppeteer).
  If the user grants the tool, the command is not run and the model is told the tool is now available; if not, the
  command goes through the normal command permissions.
- Pi turns: Pi's tool list is fixed when Pi starts. `ask_for_tool` is a gateway tool there; a grant ends the turn after
  the answer and the launcher re-sends the same message with the tool granted (`message` grants live only for that
  re-sent turn).

**Launcher (PC) and phone**
- The approval card shows the request ("<worker> wants to make pictures: <reason>") with the three answers. The phone's
  approval card gets the same three buttons.
- `Conversation` gets `GrantedTools` (list of names, absent in older files), sent as `granted_tools` with each turn of
  that conversation; `tool_granted` adds to it. A new conversation starts with none.
- Granted tools show as chips in the chat's options menu (PC and phone), each with an ✕ that removes the grant from the
  conversation (from its next turn).
- The chat options menu on the PC gets a Purpose row, like the phone's options sheet, saving the Chat worker's purpose.

## Constraints

- Plain wording on the card and in the menu; no tool ids shown to the user ("make pictures", "use the browser", "control
  the PC", "hand work to another worker").
- Memory privacy rules unchanged; granting a tool does not change which models may see memory.
- Existing approval behaviour (commands, Allow similar) unchanged.

## Calls made in the design

- **Pi turns:** when a grant ends a Pi turn, its partial reply is dropped and the same message runs again with the tool
  on; the user's message is not added twice. One grant per Pi turn: a second `ask_for_tool` waits for the re-run.
- **Computer control:** granting it only makes the tool available; its own "Allow for this reply" check before the first
  desktop action stays, as a second safety step.
- **Delegation:** grants apply to the answering model (the Chat worker or the Code lead) only. A worker it hands work
  to keeps its own purpose's tools.
- **Nobody answers** (no launcher, stdin closed, the card left unanswered when the turn is stopped): counts as No. A grant
  is never given automatically, whatever the command permissions say.
- **Which tools:** only the tools dropped on the turn's surface (Chat or Code), as `purpose_drops` gives them; every name
  in `drop_chat`/`drop_code` is a real tool.
- **Chat and Code:** both kinds of conversation save `GrantedTools` the same way (ConversationStore).

## Left to the builder

The exact wording of each tool's plain name and the card text; where the kept-aside handlers live; the exact workaround
patterns (kept short, tested); how the phone's card lays out three buttons.
