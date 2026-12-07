# Inline chat pictures Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** a picture a chat or code reply names shows inline on the PC and the phone, kept as a copy, side by side when several.

**Architecture:** one prompt line in the engine; one C# pass over the final reply text (`chat_reply`/`code_reply`) that copies
named pictures into `<data>\chatpictures` and adds/repoints `![..](..)` lines; `/api/file` serves that folder; both Markdown
renderers lay out an all-picture paragraph as a wrapping row.

**Tech Stack:** Python engine (`engine/orchestrator.py`, tests `tests/test_orchestrator.py`), C# WPF (`launcher/AgentOrchestrator`),
phone JS (`web/js`, tests `web/test/*.mjs`, `node --test`).

**Spec:** `docs/superpowers/specs/2026-12-07-inline-chat-pictures-design.md`

## Global Constraints
- Web image URLs never load; only files that exist on this PC.
- Picture types: .png .jpg .jpeg .webp .gif .bmp (as `Markdown.PictureTypes` / `localPicture`).
- Copies go to `Path.Combine(AppSettings.DataRoot, "chatpictures")`, named `<yyyyMMdd-HHmmss>-<file name>`.
- Smokes run hidden with `AGENT_ORCHESTRATOR_DATA` set to a temp folder.

## Review Focus
1. A path with spaces in backticks (`C:\My Charts\a b.png`) is found; a bare path stops at whitespace.
2. A path to a file that does not exist, or a non-picture (`.csv`), is left as text, nothing copied.
3. The same path named twice in one reply is copied once and its picture added once.
4. A picture already in `images`/`pasted`/`screenshots`/`chatpictures` is not copied again.
5. A reply with no pictures comes back byte-identical (generated-picture lines, `ImageGen.ResultCaption`, untouched).

---

### Task 1: Prompt line

**Files:** Modify `engine/orchestrator.py` (`request_extras`, ~line 4273); Test `tests/test_orchestrator.py`

- [ ] Test `test_request_extras_tells_pictures`: `request_extras({})[2]` contains `"![" ` and `"PICTURES"`.
- [ ] Add a `PICTURE_NOTE` constant: "PICTURES\nWhen you save a picture or chart to a file, show it in your answer with
  `![short caption](its full path)` on its own line where it belongs; several in a row show side by side." Append it to
  `notes` unconditionally in `request_extras`.
- [ ] `python -m pytest tests/test_orchestrator.py -k request_extras -q` passes. Commit.

### Task 2: Keep and place pictures (C#)

**Files:** Create `launcher/AgentOrchestrator/ChatPictures.cs`; Modify `MainWindow.Chat.cs:1575` (the `chat_reply or code_reply` case),
`MainWindow.WebApp.cs:685` (`WebFile` folders); smoke in `ChatPictures.cs`, run from `--webapp-smoke` (`WebAppSmoke`).

**Interfaces:** Produces `static string ChatPictures.Keep(string reply, string folder)`; `folder` = the chatpictures folder.

- [ ] Smoke `ChatPicturesSmoke()` in a temp folder, asserting the 5 Review Focus cases plus:
  `"Chart saved: \`<tmp>\\a b.png\` (daily)"` → output keeps the line and adds `\n\n![a b.png](<folder>\\<stamp>-a b.png)`, and the
  copy exists; `"![Chart](<tmp>\\c.png)"` → becomes `![Chart](<copy>)`.
- [ ] Implement `Keep`: regexes for `![alt](path)`, `` `path` `` and bare `[A-Za-z]:\\[^\s`*"<>|?]+\.(ext)`; existing picture
  files only; copy once per reply (dictionary original→copy); for mentions, insert the picture lines after the mentioning line.
- [ ] Call it in the `chat_reply`/`code_reply` case: `SetChatFinal(ChatPictures.Keep(Str(ev, "text"), …folder))`; add
  `"chatpictures"` to `WebFile`'s folders.
- [ ] Build; `--webapp-smoke` exits 0; with `Keep`'s copy step set aside the smoke fails. Commit.

### Task 3: Side-by-side layout

**Files:** Modify `Markdown.cs` (paragraph rendering / `PictureElement`), `web/js/markdown.js` + `web/styles.css`; Test `web/test/markdown.test.mjs`.

- [ ] Web test: a paragraph `![a](C:\x.png)\n![b](C:\y.png)` renders one block with class `picrow` holding two figures with
  captions `a`, `b`; a single picture renders as today.
- [ ] Phone: all-picture paragraph with ≥2 → `div.picrow` of `figure` (img + figcaption); CSS two per row, wrapping.
- [ ] PC: all-picture paragraph with ≥2 → a `WrapPanel` of pictures at `MaxWidth` 272 with the alt as a caption under each.
- [ ] `node --test web/test/*.mjs` passes; build; check in the phone preview and a PC chat with two pictures. Commit.
