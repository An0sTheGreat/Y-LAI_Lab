# Web File Explorer Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An Explorer-style file manager in the web app (Details / List / Thumbnails, full file management, upload and
download). It sits behind a file access password set on the PC, asked for each time the web app opens.

**Architecture:**
- The PC gets new `/api/files/*` routes in a new `MainWindow.WebFiles.cs`, gated by Full access and a token from
  `FileAccessLock` (a new pure class).
- Large downloads stream through a new `WebServer.FileBody` response.
- The web app gets a new `web/js/files.js` view, ported from the approved concept.

**Tech Stack:** C# .NET 8 WPF (HttpListener `WebServer`), plain ES-module JS, `Microsoft.VisualBasic.FileIO.FileSystem` for the
Recycle Bin, `System.IO.Compression.ZipArchive` for zips, and `Rfc2898DeriveBytes.Pbkdf2` for the password hash.

**Spec:** `docs/superpowers/specs/2026-12-09-web-file-explorer-design.md`. Concept (the look, the interactions, the copy):
`docs/concepts/web-file-explorer-concept.html`.

## Global Constraints

- Every `/api/files/*` route except `state` and `unlock`: 403 `{error:"FullAccessOff"}` when Full access is off, 401
  `{error:"Locked"}` without a valid token, 409 `{error:"NoPassword"}` when no password is set. The existing `/api/pc/files` and
  `/api/pc/file` get the same token rule.
- The token is a query parameter `ft` on every gated route, GET or POST. The web app keeps it in memory only: never
  localStorage, never a cookie.
- Tokens: 32 random bytes in base64url. They expire 8 hours after unlock and all die when the password is set, changed or
  removed.
- Lockout: after 5 wrong passwords in a row, 1 minute, doubling each time (1, 2, 4… minutes). A correct password resets it. Each
  wrong attempt goes in the log as `Files: wrong file access password (n in a row)`.
- The hash is PBKDF2-SHA256, 210,000 iterations, a 16-byte salt and a 32-byte hash, stored device-only as
  `FilePasswordHash`/`FilePasswordSalt` (base64). Never synced.
- Paths: `WebPcPath` (MainWindow.WebCode.cs:34) for every path argument. There is no list of protected folders. Hidden names
  (`.git`, `api_key.txt`, the existing rule) are left out of listings and zips, and renaming *to* one is refused (400
  `{error:"HiddenName"}`).
- Copy (UI strings) verbatim from the concept and spec. Examples: "Set a file access password on the primary (Settings >
  Connections)", "Moved … to the primary's Recycle Bin", "Replace or skip?", Replace / Skip / Keep both.
- The repo is public: no personal names, hosts or addresses in code, tests or docs.
- Builds run at below-normal priority. Smokes never touch the owner's files: temporary folders only. The real Strata and Basalt
  are never started.

## Review Focus

1. A token in a reload or another tab must not unlock anything. Pinned in Task 1 by `FileLockSmoke` ("a token from before
   SetPassword is refused").
2. A cancelled or interrupted upload must leave no `*.part~` file, and a finished one must match byte for byte. Pinned in Task 3.
3. A stale save (the file changed since it was read) must never overwrite silently. Pinned in Task 3, "save with an old mtime → 409
   Stale".
4. A zip of a folder must leave out `api_key.txt` and `.git`. Pinned in Task 2.
5. `..`, UNC or `\\?\` paths in *any* argument, including move and copy destinations and rename names with separators, must be
   refused. Pinned in Task 3: "rename with a name containing `\` → 400".

---

### Task 1: The file access password and lock

**Files:**
- Create: `launcher/AgentOrchestrator/FileAccessLock.cs`
- Modify: `Models.cs` (AppSettings: `FilePasswordHash`, `FilePasswordSalt`, device-only, wherever `RemoteMode` is listed as
  device-only), `MainWindow.WebApp.cs` (routes in the `WebApi` switch near line 438), `MainWindow.WebCode.cs` (gate
  `WebPcFiles`/`WebPcFile`), `MainWindow.xaml` and a code-behind (Settings > Connections row), the self-test and webapp-smoke
  files.

**Interfaces:**
- Produces:
  - `sealed class FileAccessLock`
  - `static (string Hash, string Salt) HashPassword(string password)`
  - `static bool Verify(string password, string hash, string salt)`
  - `string? Unlock(string password, string? hash, string? salt, DateTime now, out TimeSpan retryAfter)`, which returns a token or
    null
  - `bool Check(string? token, DateTime now)`
  - `void Reset()`, which drops all tokens
  - in MainWindow: `private (int, object)? FilesGate(IReadOnlyDictionary<string,string> query)`, which returns null when allowed or
    the refusal tuple
- Routes:
  - `GET /api/files/state` → `{passwordSet, fullAccess}`
  - `POST /api/files/unlock {password}` → 200 `{token}` | 401 `{error:"WrongPassword"}` | 429 `{error:"TooMany", retryAfter:
    seconds}` | 409 `NoPassword`

- [ ] **Step 1: Write the failing checks.** In the self-test, add `FileAccessLock` cases:
  - `Verify` is true for the right password and false for a wrong one.
  - Five wrong tries → the 6th `Unlock` with the *right* password returns null and `retryAfter` is about 60 s.
  - After `now + 61 s` the right password unlocks.
  - Another 5 wrong tries → `retryAfter` is about 120 s.
  - A token checks true; at `now + 8h + 1s` it checks false.
  - After `Reset()`, an earlier token checks false.

  In webapp-smoke, add `FileLockSmoke`:
  - With no password set, `/api/files/unlock` → 409 `NoPassword`.
  - Set a password through the settings code path.
  - Wrong → 401. Right → token.
  - `/api/pc/files?dir=<temp>` without `ft` → 401; with `ft` → 200.
  - Set the password again → the old token → 401 ("a token from before SetPassword is refused").
  - Full access off → 403.
- [ ] **Step 2: Build and run** `--self-test` and `--webapp-smoke`. Expected: both FAIL on the new checks.
- [ ] **Step 3: Implement** `FileAccessLock`, the settings fields, the two routes and `FilesGate`. Apply `FilesGate` to
  `/api/pc/files` and `/api/pc/file`.
- [ ] **Step 4: Settings > Connections:** a "File access password" row under Full access, with the hint "Asked each time the web
  app opens, before it can browse or change files". The button reads Set… or Change…, plus Remove. It opens a small themed dialog
  with a PasswordBox and a confirm box; it refuses empty input and a mismatch. Saving calls `Reset()`. Follow how the Remote mode
  row was added.
- [ ] **Step 5: Run** `--self-test`, `--webapp-smoke` and `--remote-smoke`. Expected: exit 0. Negative gate: remove the
  `Reset()` call in the set-password path, rebuild, and watch `FileLockSmoke` fail. Restore and rebuild.
- [ ] **Step 6: Commit:** "Files: a file access password on the PC; file routes need its token".

### Task 2: Reading routes (listing, places, thumbnails, text, download, zip)

**Files:**
- Create: `launcher/AgentOrchestrator/MainWindow.WebFiles.cs`
- Modify: `WebServer.cs` (a streamed file body), `MainWindow.WebApp.cs` (the switch), the webapp-smoke file.

**Interfaces:**
- Consumes: `FilesGate` (Task 1).
- Produces:
  - `public record FileBody(string Path, string Type, string DownloadName)`, which WebServer streams with `Content-Disposition:
    attachment; filename*=UTF-8''…`
  - `public record ZipBody(IReadOnlyList<string> Paths, string DownloadName)`, which WebServer streams as a zip written straight to
    the response
- Routes, all gated:
  - `GET /api/files/list?dir=` → `{dir, items:[{name, dir:bool, size, mtime(ms), type}]}`. Hidden names are left out, and so are
    unreadable entries. No `dir` lists the drives.
  - `GET /api/files/places` → `{home, desktop, documents, downloads, pictures, drives:[{name, free, total}]}`
  - `GET /api/files/thumb?path=&w=` → a JPEG at most `w` px wide (default 256, clamp 64-512) for png, jpg, jpeg, gif, webp, bmp,
    else 404. Reuse the chat-picture downscale at MainWindow.WebApp.cs ~line 880.
  - `GET /api/files/text?path=` → `{text, mtime}`, using the existing `WebTextFile` rules (2,000,000 bytes, no NUL), else 415
    `{error:"NotText"}`.
  - `GET /api/files/download?path=` → `FileBody`, for any size.
  - `GET /api/files/zip?paths=<p1>|<p2>&name=` → `ZipBody`. It recurses folders, leaves out hidden names, and stores entries
    relative to each path's parent.

- [ ] **Step 1: Write the failing smoke** `FilesReadSmoke`. It runs against a temp tree holding `a.txt`, `pic.png` (generate a
  64×64), `sub\b.txt`, `sub\.git\x`, `sub\api_key.txt` and a 30 MB file, and checks:
  - list hides `.git`/`api_key.txt` and has sizes and mtimes;
  - places has drives with total > 0;
  - thumb returns `image/jpeg` with width ≤ 256;
  - text of a.txt round-trips its mtime, and text of pic.png → 415;
  - download of the 30 MB file is byte-identical and `Content-Disposition` names it;
  - the zip of `sub` holds `sub/b.txt` and no `.git` or `api_key.txt` entry;
  - `path=..\\x` and `\\\\server\\x` → 400.
- [ ] **Step 2: Run** `--webapp-smoke`. Expected: FAIL.
- [ ] **Step 3: Implement** the routes and the two streamed bodies. They stream from disk with no full buffering: an 80 KB copy
  buffer, and the zip writes to the response stream.
- [ ] **Step 4: Run** `--webapp-smoke` and `--self-test`. Expected: exit 0.
- [ ] **Step 5: Commit:** "Files: list, places, thumbnails, text, streamed download and zip".

### Task 3: Writing routes (save, new folder, rename, move, copy, delete, upload)

**Files:**
- Modify: `MainWindow.WebFiles.cs`, `MainWindow.WebApp.cs`, the webapp-smoke file.

**Interfaces:**
- Consumes: `FilesGate`, the Task 2 helpers.
- Routes, all gated POST with JSON unless noted:
  - `/api/files/save {path, text, mtime}`: a different mtime on disk → 409 `{error:"Stale", mtime}`; else write UTF-8 (keep an
    existing BOM) and return `{mtime}`.
  - `/api/files/mkdir {path}` → `{path}`. It refuses if the path exists.
  - `/api/files/rename {path, name}`: a name with `\ / : * ? " < > |` → 400. A hidden name → 400 `HiddenName`. A clash → 409
    `{error:"Exists"}`.
  - `/api/files/move` and `/api/files/copy {paths:[…], dest, clash:"ask"|"replace"|"skip"|"both"}`.
    - With "ask" and any clash: 409 `{error:"Clash", names:[…]}`, and nothing changes.
    - "replace" overwrites a file, or merges into a folder (files inside replaced).
    - "both" names the copy `name (2).ext`, then (3) and so on.
    - Moving a folder into itself → 400.
    - The result is `{done:n}`.
  - `/api/files/delete {paths, permanent}`: `permanent:false` → the Recycle Bin via
    `FileSystem.DeleteFile/DeleteDirectory(…, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin)`. If that throws, 500
    `{error:"RecycleFailed"}`, and the UI offers permanent. `true` → a real delete.
  - Upload: `POST /api/files/upload?dir=&name=&offset=&total=&ft=` with a raw body (a chunk of 8 MB or less). It writes to
    `<dir>\<name>.part~` at `offset`. When `offset + body == total`, it renames to the final name, using `clash` the same way, a
    query param defaulting to "ask"; the 409 is checked at offset 0, before any bytes. `POST /api/files/upload/cancel {dir, name}`
    deletes the `.part~`.

- [ ] **Step 1: Write the failing smoke** `FilesWriteSmoke` (temp tree only):
  - save round-trips;
  - save with an old mtime → 409 Stale, and the file is unchanged;
  - mkdir;
  - rename with a name containing `\` → 400; rename to `api_key.txt` → 400 HiddenName;
  - copy with ask onto an existing name → 409 Clash with the names, and the tree is unchanged; "both" makes `a (2).txt`;
    "replace" overwrites;
  - move a folder into its own child → 400; a normal move;
  - delete `permanent:false` of a smoke-made file → gone from the folder (Recycle Bin), `permanent:true` → gone;
  - upload a 20 MB random file in three chunks → byte-identical, no `.part~` left;
  - a second upload cancelled after one chunk → no `.part~` and no final file.
- [ ] **Step 2: Run** `--webapp-smoke`. Expected: FAIL.
- [ ] **Step 3: Implement** the routes.
- [ ] **Step 4: Run** `--webapp-smoke` and `--self-test`. Expected: exit 0. Negative gate: drop the mtime check in save, rebuild,
  and watch "save with an old mtime" fail. Restore and rebuild.
- [ ] **Step 5: Commit:** "Files: save, new folder, rename, move, copy, Recycle Bin delete, chunked upload".

### Task 3b: The lock covers the whole web app, and is optional

Spec section "The lock: one password for the whole web app" is binding and replaces the per-route token rule of Task 1.

**Files:** `Models.cs`/`Profiles.cs` (device-only `WebLock` bool, default false), `MainWindow.FileAccess.cs`,
`MainWindow.WebApp.cs` (one gate before the `WebApi` switch), `WebServer.cs` only if the gate belongs there,
`MainWindow.WebFilesSmoke.cs`, `MainWindow.xaml`. Also the Task 1 deferred minors: no token minted after a password change (a
generation counter bumped by `Reset()`), the wrong-count returned from `Unlock`, `Check` not blocked by PBKDF2.

**PIN (owner, 2026-12-09):** besides the password, an optional PIN of 4-8 digits (`^[0-9]{4,8}$`, refused otherwise), stored as
device-only `PinHash`/`PinSalt` with the same PBKDF2 rules. `Unlock` accepts the secret if it matches either; one shared lockout
counter. The lock switch needs at least one of the two. The Security tab has Set / Change / Remove for the PIN beside the
password's. `/api/lock/state` adds `pin: bool, password: bool`. Changing or removing either calls `Reset()`. Add self-test cases:
the PIN unlocks, "123" and "12345a" are refused at set time, wrong PINs count toward the same lockout as wrong passwords.

**Interfaces:**
- Routes renamed: `GET /api/lock/state` → `{locked: bool (WebLock on), passwordSet, pcName}`; `POST /api/unlock {password}` (same
  answers as Task 1's unlock). Remove `/api/files/state` and `/api/files/unlock`.
- One `WebLockGate(method, path, query)` before the switch: when `WebLock` is on and the path is not exempt → NoPassword / Locked.
  Exempt: `/api/hello`, `/api/lock/state`, `/api/unlock`, `/api/profile/picture`, static assets, and every PC-to-PC route (find them: the share / sync /
  records / probe routes Synced and model sharing use; list them in the report).
- `FilesGate` keeps only the Full access check (the token is the global gate's job).
- Token expiry becomes sliding: 8 hours since its last use.

- [ ] **Step 1: Failing checks.** `LockSmoke`: lock off → `/api/conversations`, `/api/files/list`, `/api/terminal` answer without
  `ft`; lock on → those, plus `/api/fs/dirs`, `/api/code/new`, an SSE `/api/conversation/{id}/events`, return 401 Locked without
  `ft` and work with it; `/api/hello` and `/api/lock/state` stay open; a PC-to-PC route the Synced smoke uses still works with the
  lock on; turning the lock on with no password is refused. Self-test: an unlock racing a password change gets no token; a token
  used at +7h59m is still valid at +15h (sliding), and an unused one dies at +8h.
- [ ] **Step 2: Run** `--webapp-smoke`, `--self-test`. Expected: FAIL.
- [ ] **Step 3: Implement.** A new Settings tab **Security** (follow how the existing tabs are built and listed): the switch
  "Require a password to open the web app" (hint "Asked once each time the web app opens, in Remote mode or on the phone"), the
  password row moved here from Connections, and Full access moved here from System (update the ui-smoke check that pins it on
  System). Turning the switch on with no password opens the set dialog first. `/api/lock/state` also returns `name` (the profile
  name) for the sign-in screen.
- [ ] **Step 4: Run** `--webapp-smoke`, `--self-test`, `--remote-smoke`, and the Synced smoke if one exists. Expected: exit 0.
  Negative gate: exempt `/api/terminal` by mistake, see `LockSmoke` fail, restore.
- [ ] **Step 5: Commit** "Web app lock: one password opens the whole session; optional".

### Task 4: The explorer in the web app

**Files:**
- Create: `launcher/AgentOrchestrator/web/js/files.js`, `web/test/files.test.mjs` (follow the existing web Node tests in
  `web/test/`)
- Modify: `web/index.html` (the explorer view, the unlock sheet, icons from the concept that `index.html` lacks), `web/styles.css`,
  `web/js/main.js` (routing, and the service worker list if `files.js` must be cached), `web/js/tools.js` (`aoOpenWorkspace('files')`
  opens the explorer), `web/js/api.js` (append `ft` to file routes).

**Interfaces:**
- Consumes: the routes of Tasks 1-3.
- Produces pure helpers exported from files.js and tested in Node:
  - `sortItems(items, key, dir)`: folders first; name uses `localeCompare` with numeric
  - `keepBothName(existingNames, name)` → `"a (2).txt"`
  - `chunks(total, size = 8 << 20)` → `[{offset, length}]`
  - `crumbs(path)` → the drive and parts

- [ ] **Step 1: Write the failing Node test** `files.test.mjs`, covering the four helpers with these cases:
  - `keepBothName(['a.txt','a (2).txt'],'a.txt')==='a (3).txt'` and `keepBothName([],'noext')==='noext (2)'`;
  - `chunks(20e6)` has 3 entries summing to 20e6, and `chunks(0)` has 1 entry of length 0;
  - `sortItems` puts folders first and orders `file2` before `file10`;
  - `crumbs('C:\\Users\\x')` gives `['C:','Users','x']`.
- [ ] **Step 2: Run** the web Node tests (the command the existing tests use). Expected: FAIL (no module).
- [ ] **Step 3: Implement** files.js by porting the concept's layout and interactions onto the real routes:
  - the sidebar: This chat (only when opened from a chat), Quick access from `places`, and Drives with free-space bars;
  - back, forward, up, an editable breadcrumb, search in the folder, and Details / List / Thumbnails (thumbnails via
    `/api/files/thumb`), with the view and sort kept in localStorage;
  - selection: click, Ctrl, Shift, Ctrl+A, arrows, and a rubber band on wide screens;
  - the context menu and keys (F2, Del, Shift+Del with confirm, Ctrl+X/C/V, Ctrl+Shift+N, F5, Enter, Backspace, Alt+arrows);
  - drag onto folders to move (Ctrl copies), and drag files in from the desktop to upload with progress and Cancel;
  - the Upload button and the Download button (one file → `download`, several or a folder → `zip`, both by setting
    `location`/an `<a download>` with `ft`);
  - clash prompts that resend with the chosen `clash`;
  - the text editor with Save and the Stale → Overwrite/Reload prompt; the image preview with previous/next;
  - the status bar and toasts (Undo is left out: the Recycle Bin is the undo).

  Opened from the Files tab ("Open explorer"), the drawer item "Files", and `aoOpenWorkspace('files')`. Phones get the concept's
  phone layout.
- [ ] **Step 4: The sign-in screen.** At start the web app calls `/api/lock/state`; when locked it shows a full-screen themed
  sign-in before anything else loads, like signing in to Windows: when a PIN is set the PIN box shows first
  (`inputmode="numeric"`, digits only, max 8) with "Sign-in options" below to switch to the password (only the set ones show);
  the profile picture (`/api/profile/picture`, open while
  locked), "Hello, {name}", and under it the password field with a go-arrow button; Enter or the arrow signs in. Wrong password →
  the field shakes and "Wrong password"; 429 → "Too many tries — wait N s". `api.js` adds `ft` to every request, EventSource and
  built URL (pictures, thumbnails, downloads). A 401 `Locked` mid-session shows the sign-in again and retries. Lock off → no
  screen. The explorer itself has no password UI.
- [ ] **Step 5: Run** the Node tests, `--webapp-smoke` and `--self-test`. Expected: pass.
- [ ] **Step 6: Commit:** "Web app: an Explorer-style file browser (Details, List, Thumbnails, full management)".

### Task 5: Replace the old Files card, docs

**Files:**
- Modify: `web/index.html` and `web/js/code.js` (the old `#pcfiles` read-only list becomes an "Open explorer" button in the PC's
  mode; the chat's own file list `#codefiles` stays), `CHANGELOG.md` (under `## Next publish`), and `README.md` (one bullet under
  the web app).

- [ ] **Step 1:** Swap `#pcfiles` for the button that opens the explorer at the chat's folder. Check that `--webapp-smoke` still
  passes; update any check of `#pcfiles` that the change retires, and name it in the report.
- [ ] **Step 2:** CHANGELOG:
  - `### Web App`: "Files is now an Explorer-style file browser: Details, List and Thumbnails views, rename, move, copy, delete to
    the Recycle Bin, edit text files, upload by dragging files in, and download files or zipped folders. It asks for a file access
    password set on the PC each time the app opens."
  - `### Desktop App`: "Settings > Connections has a file access password for the web app's file browser."
- [ ] **Step 3: Run** `--webapp-smoke`, `--remote-smoke` and `--self-test`. Expected: exit 0.
- [ ] **Step 4: Commit:** "Files tab opens the explorer; changelog and README".
