# Phone app: gestures, Memory, Send now, New chat, chat Browser — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Seven phone web app additions the owner asked for on 2026-12-04: swipe gestures (back, drawer), pull to refresh, a Memory page in the drawer, Send now on queued messages, one "New chat" button on Chats, and the Browser in regular chats.

**Architecture:** Most of it is phone-only JS/HTML/CSS in `launcher/AgentOrchestrator/web`. Two items need the PC's API: Memory (a new `/api/memory`, mirroring `/api/knowledge`) and Send now (the queue's items in the conversation state, plus `POST /api/conversation/{id}/steer`). The gesture logic is one pure function in `util.js` so Node can test it.

**Tech Stack:** Vanilla ES modules (`h.js`, `registerScreen`, `makeRouter`), `node:test` for `web/test/*.test.mjs`, C# WPF partials `MainWindow.Web*.cs`, and the `--webapp-smoke` UI smoke.

**Spec:** the owner's request (quoted):
1. Swiping right with a finger in a chat goes back to the main screen that lists the chats.
2. Swiping right on the Chats screen opens the left nav (the drawer).
3. Swiping down with a finger refreshes the web app, as other apps do.
4. Memory in the drawer, showing the memory of whichever PC the phone is connected to, above the existing Knowledge item.
5. A message queued from the phone while a model works gets a "Send now" button that sends it into the running reply, as the desktop does.
6. On the Chats tab, the two bottom-right buttons (New project, New code chat) become a single "New chat".
7. Browser access in regular chats too: a browser icon like the desktop's, to the left of the thinking toggle.

## Global Constraints

- Branch off master, merge with `--ff-only` and push. Commit message goes in a scratch file and is committed with `git commit -F`. Commit only this plan's files: the checkout is shared with the desktop session.
- Launch, quit or read AO only through a WMI-created process. Run smokes hidden (`bin\smoke-run.ps1` via `Invoke-CimMethod`, then delete it). Build with the explicit `AgentOrchestrator.csproj`.
- Publishing needs the owner's direct OK in this chat.
- Before touching the checkout, check that the desktop session isn't publishing.
- Gestures are off while the drawer is pinned (`pinned` media query in main.js: ≥1000 px wide and ≥561 px high), and inside the viewer, sheets, the composer and anything that scrolls sideways.
- Run the Node tests with `node --test web/test/`. They must stay green; there are 177 today.

## Review Focus

1. **A sideways scroll mistaken for a swipe:** a wide table (`.tablewrap`), a code block (`pre`), the chip row or a segment bar should scroll, not go back. The fix: the start target has a horizontally scrollable ancestor, so no swipe. This is tested in Task 1 through `swipeIntent`'s `blocked` input.
2. **A vertical scroll read as a swipe right:** a diagonal flick while reading should not leave the chat. Require |dx| > 2·|dy| and dx ≥ 60 px. Tested in Task 1.
3. **A pull-down mid-scroll reloading the app:** a refresh only fires when the gesture *started* with the scroller at `scrollTop === 0`. Tested in Task 1.
4. **Send now racing the turn's end:** the phone taps Send now just as the turn finishes. Steer then has no running turn: return 409 "The reply has finished; it will be sent next", and the message stays queued. Covered by the smoke in Task 4.
5. **Memory on a connected PC whose primary is offline:** it shows read-only, with the desktop's `MemoryOfflineLine`. Add, Edit and Delete are disabled, and a POST returns 409 with `MemoryOfflineWhy`. Covered by the smoke in Task 3.

---

### Task 1: Gestures: swipe right (back / drawer) and pull to refresh (items 1–3)

**Files:**
- Modify: `web/js/util.js` (add a pure `swipeIntent`)
- Modify: `web/js/main.js` (one touch listener set on `#app`; it uses `back()`, `toggleDrawer()` and `pinned`)
- Modify: `web/styles.css` (pull indicator)
- Modify: `web/index.html` (a `<div class="pullhint" id="pullhint">` at the top of `#app`)
- Test: `web/test/util.test.mjs`

**Interfaces:**
- Produces: `swipeIntent({ dx, dy, ms, startedAtTop, blocked }) → 'right' | 'pull' | null`
  - `'right'` when `!blocked && dx >= 60 && Math.abs(dx) > 2 * Math.abs(dy) && ms < 600`.
  - `'pull'` when `!blocked && startedAtTop && dy >= 80 && Math.abs(dy) > 2 * Math.abs(dx)`.
  - Otherwise `null`.

- [ ] **Step 1: Write the failing tests** in `util.test.mjs`:
  - `swipeIntent({dx:90,dy:10,ms:200,startedAtTop:false,blocked:false}) === 'right'`
  - `swipeIntent({dx:90,dy:60,ms:200,...}) === null` (diagonal)
  - `swipeIntent({dx:40,dy:0,ms:200,...}) === null` (too short)
  - `swipeIntent({dx:90,dy:0,ms:900,...}) === null` (too slow, a drag)
  - `swipeIntent({dx:90,dy:0,ms:200,blocked:true}) === null`
  - `swipeIntent({dx:5,dy:100,ms:300,startedAtTop:true,blocked:false}) === 'pull'`
  - `swipeIntent({dx:5,dy:100,ms:300,startedAtTop:false,...}) === null`
- [ ] **Step 2:** Run `node --test web/test/util.test.mjs`. Expect: FAIL (`swipeIntent` is not exported).
- [ ] **Step 3: Implement `swipeIntent`** in util.js.
- [ ] **Step 4: Wire it in main.js:**
  - On `touchstart` (passive, one finger only), record x, y, time, `blocked` and `startedAtTop`.
    - `blocked` is true when the target is inside `.sheet`, `#viewer`, `.composer`/footer, `input`, `textarea` or `[contenteditable]`, when any ancestor up to the view has `scrollWidth > clientWidth` with overflow-x auto/scroll, when the drawer is open, or when `pinned.matches` is true.
    - `startedAtTop` uses the open view's scroller (`.view.on .vbody`; in a chat, the message list) and checks `scrollTop === 0`.
  - On `touchmove` (passive), when the gesture looks like a pull, set `#pullhint`'s height to min(dy, 100) and its opacity to match. Never call preventDefault, so native scrolling stays untouched.
  - On `touchend`, call `swipeIntent`:
    - `'right'` on `chat` or `code` → `back()`.
    - `'right'` on `chats` → `toggleDrawer()`, only if it is closed.
    - `'right'` on any other screen → `back()`.
    - `'pull'` → `location.reload()`. The SW serves the shell, so this stays fast.
    - Afterwards, reset `#pullhint`.
- [ ] **Step 5:** Run `node --test web/test/`. Expect: all PASS.
- [ ] **Step 6: Check in the dev preview `phone-app-dev`** (unregister the SW and clear caches first). Use `resize_window` mobile and dispatch synthetic `TouchEvent`s through `javascript_tool`:
  - A swipe right in a chat lands on Chats.
  - A swipe right on Chats opens the drawer.
  - A swipe right that starts on a wide table scrolls it and stays put.
  - A pull at the top shows the hint and reloads.
  - Take a screenshot as proof.
- [ ] **Step 7: Commit:** "Phone app: swipe right goes back / opens the drawer; pull down refreshes".

### Task 2: One "New chat" button on Chats (item 6)

**Files:**
- Modify: `web/index.html:87-90` (the `.fabs`)
- Modify: `web/js/chats.js:112` (the `#newproject` listener)
- Test: `web/test/index.test.mjs`

- [ ] **Step 1: Write the failing test:** `#view-chats`'s `.fabs` contains exactly one `button.fab`, and it has `data-newchat` and the text "New chat". It contains no `id="newproject"` and no `data-open="view-code"`.
- [ ] **Step 2:** Run `node --test web/test/index.test.mjs`. Expect: FAIL.
- [ ] **Step 3: Change the markup:** replace the two fabs with `<button class="fab" data-newchat><svg class="ic sm"><use href="#i-plus"/></svg> New chat</button>`. main.js already handles `data-newchat`. Delete the `#newproject` listener line in chats.js.
  - Keep `newProject()` only if something else still calls it. If nothing does, delete it too.
  - New projects are still made from the desktop or the Code tab, so don't build a replacement.
- [ ] **Step 4:** Run `node --test web/test/`. Expect: PASS.
- [ ] **Step 5: Commit:** "Phone app: Chats has one New chat button".

### Task 3: Memory in the drawer (item 4)

**Files:**
- Create: `MainWindow.WebMemory.cs` (GET/POST `/api/memory` plus `WebMemorySmoke`; model it on `MainWindow.WebKnowledge.cs`)
- Modify: `MainWindow.WebApp.cs` (two routes next to `/api/knowledge`; call `WebMemorySmoke` from the `--webapp-smoke` list where `WebKnowledgeSmoke` is called)
- Create: `web/js/memory.js` (modeled on `web/js/knowledge.js`)
- Modify: `web/index.html`:
  - a `<section class="view spage" id="view-memory">` next to `view-knowledge`;
  - the drawer item `<button class="drawer-item" data-open="view-memory">…Memory</button>` directly above the Knowledge item (line 543);
  - `<script type="module" src="js/memory.js">` beside knowledge.js.
- Modify: `web/sw.js` (add `js/memory.js` to the shell list, if the list is explicit)
- Test: `web/test/memory.test.mjs`, and the `--webapp-smoke` case.

**Interfaces:**
- Consumes (desktop, `MainWindow.LearningPages.cs` / `MainWindow.MemorySync.cs`):
  - `SyncMemoryAsync()`
  - `RunLearningAsync("memory.py", LauncherLogic.LearningFolder, "list" | "add" kind text | "edit" id text | "delete" id)`
  - `MemoryReadOnly`, `MemoryOfflineLine`, `MemoryOfflineWhy`, `_memoryNote`
  - Call the engine directly. Don't use `ChangeMemory`, because it re-renders the desktop page; after a change, call `RenderMemoryPage` only if that page is open, so the desktop stays in step.
- Produces:
  - `GET /api/memory` → `{ items: [{ id, kind, text, reason, created, updated }] (newest first), readOnly: bool, note: string|null, kinds: ["fact","preference","decision","wording"] }`
  - `POST /api/memory` with `{ action: "add", kind, text }`, `{ action: "edit", id, text }` or `{ action: "delete", id }`:
    - success → 200 with the same shape as GET;
    - read-only → 409 `{ error: MemoryOfflineWhy }`;
    - an unknown kind, empty text or a bad action → 400;
    - the engine's error → 400 `{ error }`.
- Per-PC visibility comes for free: the drawer's PC switch (`pcs.js` / main.js "talks to another PC in place") changes `api.base`, so `/api/memory` reads the memory of the PC the phone is talking to. memory.js reloads in its `show` and when the PC changes, using the same hook knowledge.js uses. The page subtitle reads `data-pc-subtitle`.
- Phone UI, matching the desktop page:
  - a kind select and text box with Add;
  - "N ITEMS";
  - cards newest first, each with "KIND · Added d MMM yyyy (· edited …)", the text, "Reason: …", and Edit (inline box plus Save) and Delete (via the existing `sheet-confirm`);
  - read-only: the note line shows, and the controls are disabled.

- [ ] **Step 1: Write the failing tests:**
  - `memory.test.mjs`: test the pure helpers memory.js exports, `memoryHead(item)` → `"FACT · Added 3 Dec 2026"` / `"… · edited 4 Dec 2026"` (epoch seconds in, local date out) and `memoryCount(n)` → `"1 ITEM"` / `"2 ITEMS"`.
  - `index.test.mjs`: the drawer's Memory item comes before Knowledge, and `#view-memory` exists.
- [ ] **Step 2:** Run `node --test web/test/`. Expect: FAIL.
- [ ] **Step 3: Implement `memory.js`** and the markup, using `registerScreen('memory', { mount, show })`.
- [ ] **Step 4: Implement `MainWindow.WebMemory.cs`** with `WebMemory()` and `WebMemorySet(JsonElement? body)`, then add the routes.
  - `WebMemorySmoke` runs add → GET contains it → edit → delete → gone, then a bad kind gives 400.
  - It also forces `_memoryOffline = true` with `FeedsConnected` on (or the smoke's equivalent), checks that POST gives 409 and that GET has `readOnly: true`, and restores the state in a `finally`.
  - Smoke items carry a unique text so they can be cleaned up.
- [ ] **Step 5:** Run `node --test web/test/`, build `AgentOrchestrator.csproj` and run `--webapp-smoke` hidden. Expect: PASS, and the smoke prints no failure.
- [ ] **Step 6: Commit:** "Phone app: Memory in the drawer (the connected PC's memory)".

### Task 4: Send now on a queued message (item 5)

**Files:**
- Modify: `MainWindow.Remote.cs:63-74` (`ConversationNow`: add the queue's items)
- Modify: `MainWindow.WebApp.cs` (`WebState` and the hello/GET carry `queue`; a route `POST /api/conversation/{id}/steer`)
- Modify: `MainWindow.Queue.cs` (a small `WebSteer(string id, int index)` beside `Steer`)
- Modify: `web/js/chat.js:15,56,60,430-432` (`live.queue`, and the queue chip becomes rows)
- Modify: `web/styles.css`
- Test: `web/test/chat.test.mjs`, and the `--webapp-smoke` case (in `MainWindow.WebExtrasSmoke.cs`).

**Interfaces:**
- Produces:
  - Each queue item in state: `{ text: string, files: int, steering: bool, canSteer: bool }`.
    - `canSteer` uses the desktop's own condition: `c == _turn && _chatBusy && _turnSteers && !IsCommand(item.Text) && !steering`.
    - The WebState JSON gains `queue`, and `queued` stays as the count, so older phone pages still work.
  - `POST /api/conversation/{id}/steer` with body `{ index: int }`:
    - success → 200 `{ ok: true }`;
    - not the running turn, or not steerable → 409 `{ error: "The reply has finished; it will be sent next" }` or `"This message can't go into the running reply"`;
    - bad index → 404.
  - `WebSteer` calls the existing `Steer(item)`, so the desktop's row shows "Steering…" too.
- Phone UI: `.queue` lists one row per item: "Queued" or "Steering…", the text (one line, ellipsis), and a "Send now" button when `canSteer` is true. Tapping it posts `/steer`; an error goes to `fail()`.

- [ ] **Step 1: Write the failing tests** in `chat.test.mjs`:
  - The reducer keeps `queue` from both `hello` and `state`, so `live.queue` deep-equals the event's `queue`.
  - A missing `queue` gives `[]`.
- [ ] **Step 2:** Run `node --test web/test/chat.test.mjs`. Expect: FAIL.
- [ ] **Step 3: Implement the reducer change and the queue rows.** `emptyLive` gets `queue: []`.
- [ ] **Step 4: Implement the C#:**
  - `ConversationNow` returns the items; the tuple gains `Queue` and its callers update.
  - `WebSteer` and the route.
  - The smoke: with no turn running, steer → 409 and the item is still queued; a bad index → 404. A live steer needs a running turn, which the UI smoke already covers for the desktop (`SendNow` in MainWindow.xaml.cs:4897).
- [ ] **Step 5:** Run `node --test web/test/`, build, and run `--webapp-smoke` hidden. Expect: PASS.
- [ ] **Step 6: Check in the dev preview:** use the fake EventSource to inject a `state` with two queue items, one `canSteer`. Only that row shows Send now, and tapping it posts `/steer`. Take a screenshot.
- [ ] **Step 7: Commit:** "Phone app: Send now on a queued message steers it into the running reply".

### Task 5: Browser in regular chats (item 7)

**Files:**
- Modify: `web/index.html`:
  - in `#view-chat`'s header, `<button class="iconbtn" data-browser aria-label="Browser"><svg class="ic"><use href="#i-globe"/></svg></button>` immediately before the `data-thinking` button (around line 101); use the same icon as the desktop's `BrowserButton`, or `#i-globe` if none matches;
  - a `<section class="view immersive" id="view-browser">` with a back header and an empty `<div id="browserhost">`.
- Modify: `web/js/tools.js` (export `mountBrowser(host)`: it moves `#pane-browser`'s content node into `host`, and back into `#pane-browser` when the Code tab's Browser pane is shown again)
- Modify: `web/js/main.js` or `chat.js`: `data-browser` → go to the `browser` screen; `registerScreen('browser', { show: () => mountBrowser($('#browserhost')) })`.
- Test: `web/test/index.test.mjs`.

**Notes:**
- The PC has one browser and the pane's ids are unique, so move the existing node instead of cloning it. tools.js's IntersectionObserver poller already follows the element wherever it is on screen, so polling starts and stops by itself.
- Back and the swipe from Task 1 return to the chat.

- [ ] **Step 1: Write the failing test:** in `#view-chat`, a `data-browser` button comes before `data-thinking`, and `#view-browser` and `#browserhost` exist.
- [ ] **Step 2:** Run `node --test web/test/index.test.mjs`. Expect: FAIL.
- [ ] **Step 3: Implement** the markup, `mountBrowser` and the screen.
- [ ] **Step 4:** Run `node --test web/test/`. Expect: PASS.
- [ ] **Step 5: Check in the dev preview** that:
  - the chat's globe opens the Browser screen with the shot and the controls;
  - Back returns to the chat;
  - the Code tab's Browser pane still shows the pane afterwards.
  - Take a screenshot.
- [ ] **Step 6: Commit:** "Phone app: the Browser from a regular chat".

### Finish

- [ ] Run `node --test web/test/`, then build and run `--webapp-smoke` once on the merged branch (via a runner).
- [ ] Merge with `--ff-only` to master and push. Ask the owner before publishing.
