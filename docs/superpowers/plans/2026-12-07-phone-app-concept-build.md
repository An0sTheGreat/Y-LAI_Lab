# Phone app concept build — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** the phone web app takes the approved concept's look across every screen, keeping every feature.

**Architecture:** restyle `launcher/AgentOrchestrator/web` in place (ids and API routes kept where tests/smokes pin them);
small C# additions in `MainWindow.Web*.cs` / `WebServer.cs` where the phone needs new data (Projects setting, chat to-dos,
browser viewport, woff2 MIME).

**Tech Stack:** vanilla JS modules + CSS (`web/`), `node --test web/test/*.mjs`; C# WPF host, smokes `--webapp-smoke`
(hidden: `Start-Process -WindowStyle Minimized`, `AGENT_ORCHESTRATOR_DATA` = a temp folder; read `$p.Handle` before waiting).
Preview: `.claude/launch.json` "phone-app-dev" (`--webapp-dev 8799`), exe `bin\Debug\net8.0-windows10.0.17763.0\Agent Orchestrator.exe`.

**Spec:** `docs/superpowers/specs/2026-12-07-phone-app-concept-build-design.md` (requirements R1–R13). Look reference:
`docs/concepts/web-code-chat-concept.html` — copy its CSS values and keyframes.

## Global Constraints
- Every rule applies to all 20 views, not only the concept's screens. Nothing existing is removed unless the spec says so.
- Commit with `git commit -F <file>`; never `git add -A` (other people's files are dirty in the main checkout).
- PowerShell 5.1 mangles UTF-8 when writing files: edit with the Edit tool or Python (`newline=''`), never `Set-Content`.
- Smokes and the app run hidden; never kill a process you did not start.

## Review Focus
1. Phone portrait Chat/Code at 390x844: no segment bar, ⋯ menu opens the sheet, composer has no top line.
2. A real iPad (pinned, 1180x820) with the sidebar collapsed: header cross still exact; the sidebar button reachable on every view.
3. A switch created by JS after load (agents, skills, settings, speak) gets the liquid flip; first paint does not animate.
4. Browser with no tab open on the PC (404 from `/api/browser/shot`): a clean "no tab" state, never the broken-image alt text.
5. Chat to-dos after a reload (from `conv.Todo`) and live (tool event `todo`) — both draw; a chat with no to-do shows no card.

---

### Task 1: Foundation — Geist, scroll bars, composer line, switches, motion (R1–R5)
**Files:** `web/styles.css`, `web/sw.js`, `web/index.html` (About credit), `web/js/main.js` (`[data-switch]` flip ~140),
`WebServer.cs` (MIME ~280 and its asset check ~330), remove `web/assets/fonts/Inter-*.ttf`, `JetBrainsMono-Regular.ttf`.
- [ ] `.woff2` served as `font/woff2`; the WebServer asset check asserts `/assets/fonts/Geist-Variable.woff2` is `font/woff2`.
- [ ] `sw.js` SHELL lists exactly the two woff2 (sw.test pins SHELL = directory listing).
- [ ] Scroll bars themed (replace the hide rule ~202), composer border-top gone, `.switch` = concept `.sw` incl. `moved` class added on flip by main.js and by every JS switch creator's flip path, motion tokens and press rules.
- [ ] Gates: `node --test web/test/*.mjs` all pass; build; `--webapp-smoke` exit 0; preview screenshot of Settings (switch) and a chat.

### Task 2: iPad sidebar and header cross (R6, R7)
**Files:** `web/styles.css` (`body.pinned` ~917), `web/index.html` (drawer header button, per-view header button), `web/js/main.js` (pinned toggle, localStorage).
- [ ] 216px, collapsible with remembered state; header heights equal to the sidebar header on every pinned view.
- [ ] Gates: node tests; preview at 1180x820: measure each view's header bottom vs the sidebar header bottom (equal), open and collapsed.

### Task 3: Workspace column and sheet for Chat and Code (R8, R9)
**Files:** `web/index.html` (code segbar 158-165, panes 169-267, chat view 95+), `web/styles.css` (grid 145-151, 922), `web/js/code.js`, `web/js/chat.js` (browser screen 633), `web/js/tools.js` (`mountBrowser`, terminal card), `web/test/index.test.mjs` if ids move (keep `pane-browser`, `browserbody`, `browserhost` ids).
- [ ] Portrait: no segbar; ⋯ items open a bottom sheet with Files/Browser/Terminal(/Run). Landscape: collapsible, resizable column (grip, min 300/330, max 60%, remembered), starts collapsed. Terminal its own tab. Standard chats get the same three (Files = the chat's PC folders, or an empty state when it has none).
- [ ] Gates: node tests; `--webapp-smoke`; preview at 390x844, 844x390, 1180x820 for chat and code.

### Task 4: To-do card, Projects setting, task strip (R10–R12)
**Files:** `web/index.html` (`#codetodo` 170 → over the composer; a chat to-do card), `web/js/code.js` (`drawTodo` 104), `web/js/chat.js`, `web/js/settings.js` (rows 66-116), `MainWindow.WebSettings.cs` (+`projects`, its smoke), chat payload with `todo` (`MainWindow.WebApp.cs`/`WebCode.cs` `KeepWebTodo` 20-37), `web/test/settings.test.mjs`.
- [ ] Settings `projects` switch reads/writes `AppSettings.Projects` (smoke asserts both); off hides New Project/Projects/project controls.
- [ ] Task strip only for `project && projects on`.
- [ ] To-do card in chat and code over the composer, fold/unfold, count only when folded inline; chat to-dos live + on reload.
- [ ] Gates: node tests; `--webapp-smoke` (WebSettingsSmoke covers projects); preview.

### Task 5: Browser (R13)
**Files:** `web/index.html` 239-267, `web/js/tools.js` 64-216, `web/styles.css`, `MainWindow.WebTools.cs` (shot 116-133; viewport if added).
- [ ] Diagnose and fix the broken shot first (test that pins it, e.g. in WebToolsSmoke or a node test of the shot handling).
- [ ] Full-bleed page, `object-fit: contain`, controls per orientation, Keyboard tray, ⋯ switches, tap ring, compact mode with open-full button.
- [ ] Gates: node tests; `--webapp-smoke`; preview at the three sizes.
