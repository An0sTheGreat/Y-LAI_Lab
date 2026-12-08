# Pictures a model makes show in the chat (short design)

**Why:** a chat that makes a chart or picture (with code, a skill, a tool) only says "saved to C:\...\x.png". The owner wants
the picture placed in the conversation where it belongs, as ChatGPT does, on the PC and on the phone.

**Today:** both chat views already draw `![alt](C:\path.png)` inline (desktop `Markdown.cs` `LocalPicture`/`PictureElement`,
phone `web/js/markdown.js` `localPicture` → `/api/file`). Models are never told this, and the phone's `/api/file` serves only
pictures inside the app's `images`, `pasted` and `screenshots` folders.

**Goals:** a saved picture shows in the reply where it is mentioned, on both PC and phone, and keeps showing if the original is
moved or deleted. Several pictures together sit side by side with captions.
**Non-goals:** web image URLs (still never load), pictures in thinking or tool output, editing pictures.
**Anti-goals:** a reply that shows a file the model never named; any file other than a picture leaving the PC.

## Approaches
1. Tell the model only (a prompt line). Small, but depends on the model, and the phone can't load outside pictures.
2. **Picked: both.** The prompt line, plus the PC keeps and shows every picture a reply names even when the model forgets.

## Design
- **Prompt** (`engine/orchestrator.py`, chat and code system text): "When you save a picture or chart, show it in your answer
  with `![short caption](full path)` on its own line where it belongs."
- **Keeping** (C#, one function, applied to `chat_reply`/`code_reply` text before `SetChatFinal`, so the shown, saved and
  phone copies are the same): for each picture path in the reply that exists on this PC (in `![..](..)`, in backticks, or
  bare `C:\...\x.png`):
  - not already in an app picture folder → copied to `<data>\chatpictures\<yyyyMMdd-HHmmss>-<name>` (same file once per
    reply), and the reply points at the copy;
  - a path named in text (backticks or bare) gets a `![<file name>](<copy>)` line added after its line; an existing
    `![..](path)` is just repointed.
  - `/api/file` also serves `chatpictures`.
- **Layout:** a paragraph of only pictures with two or more shows them side by side, wrapping (PC: each at most ~272 px
  wide; phone: two per row), caption (alt) under each; one picture stays as today (560 px max on PC).

**Left to the builder:** the exact path regex (spaces only inside backticks or `![]()`), caption styling, tests in the
existing `--webapp-smoke`/chat smoke and `web/test`.
