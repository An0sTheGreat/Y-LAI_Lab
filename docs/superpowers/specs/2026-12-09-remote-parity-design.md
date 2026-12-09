# Remote parity: Remote mode works like sitting at the primary

Status: design, 2026-12-09. Approach chosen by the owner: **1, mirror the app page by page, in two stages**, with Model Hub,
Text to Speech and Learning left as primary-only.

## 1. Why

Remote mode (synced-build step 5, `docs/superpowers/plans/2026-12-09-remote-mode.md`) runs the primary's chats and code chats in
another PC's chat and Code views. In use, the owner found that most of the app disappears in Remote: the sidebar keeps only
the chat list (no Model Control, Creator Suite, Intelligence Lab, New or Search), the chat box's model picker is the plain
worker chip instead of the Tandem picker, chats cannot be deleted, the terminal opens on the PC the app runs on, and the folder
browsers are a Windows folder dialog and a folders-only list.

The owner's goal, in their words: Remote mode should **effectively be like sitting in front of the primary PC's screen**, with
**full management of the primary**. Basalt and Strata available remotely are "extremely important".

## 2. Goals

1. In Remote, the sidebar has every section it has in Synced, and each page acts on the primary (directly, or through the
   shared Synced profile that already reaches the primary).
2. The chat box picker in a remote chat is the same Tandem picker as in Local/Synced: Workflow (Lead / Tandem / Lead + Review),
   Automatic swaps, the Lead and Partner lists, "Next message goes to Partner", and the helper-role picks.
3. Remote chats can be deleted, renamed, archived, moved between projects; projects can be made, renamed and deleted; Search
   finds the primary's chats.
4. The terminal in Remote is the primary's terminal.
5. A new **explorer-style file browser**, themed to the app, opened from a new title-bar button placed right of Terminal and left
   of the Editor button. In Local and Synced it browses this PC; in Remote it browses the primary. Full management: open, edit
   and save text files, rename, delete, move, copy, new folder, and copying files between this PC and the primary.
6. Basalt and Strata are fully usable from Remote: the pills, presets, Start with on agents, and Model Settings, as they work in
   Synced today.

## 3. Non-goals

- **Model Hub, Text to Speech and Learning are primary-only.** In Remote their sidebar entries stay visible but disabled, with
  the tooltip "On the primary PC only" (*my call*: visible keeps the sidebar the same shape in every mode; hidden would also be
  fine).
- Streaming the primary's real window (approach 2) is not built.
- No new listeners, ports, keys or pairing: only the primary's existing web API over `tailscale serve`, Tailscale identity only.
- The phone app is not redesigned. It may use new routes later; that is not part of this work.

## 4. Anti-goals

- A remote action that runs or saves on the wrong PC (a terminal command, a file write, a model start meant for the primary
  landing on this PC, or the reverse). Every action in Remote states and uses one target: the primary.
- Anything that lets someone other than the owner's Tailscale identity reach the new routes.
- Remote mode silently changing this PC's own settings, files or chats.

## 5. Constraints

- The primary's web API is the only channel (WebServer.cs gate, `Tailscale.State.OwnerOrigins`). Remote mode already talks to it
  through `PrimaryClient` (PrimaryClient.cs), with its offline handling (`RemoteUnavailableException`, the offline banner,
  backoff).
- **Full access.** The primary's file routes (`/api/pc/files`, `/api/pc/file`) already require the primary's Full access
  setting. The new write routes and the file browser in Remote require it too. Without it the browser shows "Full access is off
  on the primary (Settings there)". The terminal follows whatever rule `/api/terminal` already applies.
- Remote mode never writes this PC's chat store, and never runs tools, files or processes on this PC on the primary's behalf
  (the existing Remote mode rule).
- The repo is public: no personal names, hosts or addresses in code, tests, docs or commits.
- The Remote mode switch in Settings > Connections (off hides Remote) stays as built.

## 6. Approaches (decided in conversation)

1. **Mirror the app page by page (chosen).** Every page in Remote shows and acts on the primary, in this app's own look;
   missing routes are added to the primary. Biggest build; future features need their remote path too.
2. Stream the primary's real window and send input back. Literally its screen and future-proof, but hard to build well, laggy on
   weak links, and the primary's own screen shows everything. Off-the-shelf tools (RustDesk, Parsec over Tailscale) already do
   this without building anything.
3. Synced pages plus remote "machine" features only. Fastest, but heavy pages would run on the second PC, so not "the primary's
   screen".

The owner chose 1, in two stages, and removed Model Hub, Text to Speech and Learning from stage two.

## 7. What gets built

### Stage one

**7.1 Sidebar in Remote.** `RefreshSidebarList` (MainWindow.Sidebar.cs:79-83) currently returns early into `AddRemoteList`.
Instead, Remote builds the same sections as Synced (New, Search, Model Control, Creator Suite, Intelligence Lab), with the chat
and code lists replaced by the primary's (today's remote list: its projects, recents and project chats).
- Pages that already reach the primary through the shared Synced profile behave exactly as in Synced: Model Settings, Remote
  API, Skills, Memory & Knowledge, System Monitoring. Images uses the primary's image models as in Synced.
- Model Hub, Text to Speech and Learning: disabled, "On the primary PC only" (section 3).
- New opens a new remote chat; Search searches the primary's chats (the primary's conversation list and titles; full-text search
  of the primary's chats only if a route for it exists, else titles: *builder checks*).

**7.2 Chat management in Remote.** The remote sidebar rows get the same context menu as local rows: rename, archive, delete, move
to a project; projects get new / rename / delete. They call the primary's existing routes (`/api/conversation/{id}/delete`,
`/archive`, `/rename`, `/move`, `/api/projects`, `/api/project/{id}/rename`, `/delete`). Deleting the chat that is running is
refused by the primary (409); show its text. Delete asks for confirmation as the local delete does.

**7.3 The Tandem picker in remote chats.** The chat box's target chip in a remote chat becomes the same Tandem picker as locally
(MainWindow.TandemPicker.cs), fed by the primary's `GET /api/composer` (workflow, workflows, tandem {partner, lead, …},
tandemAuto, tandemNext, workers, role picks) and writing through `POST /api/composer` (partner, workflow, reviewer/implementer
agents, tandemAuto, tandemNext). A refused write (409, e.g. workflow change during a reply) shows its text and reverts. The
per-chat partner: the desktop keeps a partner per chat (`conv.Partner`) while the primary's API has one global `ChatPartner`;
in Remote the picker uses and sets the primary's value (*my call*: the primary owns the chat, so its rule applies).

**7.4 The primary's terminal.** In Remote, the Terminal button opens the terminal panel attached to the primary's terminal through
`GET /api/terminal?since=`, `POST /api/terminal/input`, `POST /api/terminal/new` (WebTools.cs:32-67), drawn in the same xterm.js
panel. The panel's header says it is the primary's. Outside Remote it is unchanged (this PC's ConPTY). Whether the primary's
terminal is the same session the primary's own desktop shows, or a separate one, follows what `/api/terminal` already does
(*builder checks and states it*).

**7.5 The file browser.** A new right-column page (like the Terminal and Editor pages), opened by a new title-bar button between
`TerminalButton` and `EditorButton` (MainWindow.xaml:1295-1310), with a folder icon from Segoe Fluent Icons.

Text sketch:

    [<] [>] [^]  [ C: > Users > ... > project        ] [search]
    +-----------------+--------------------------------------------------+
    | Quick access    | Name              Date modified   Type    Size   |
    |  Desktop        | src               12/9 14:02      Folder         |
    |  Documents      | README.md         12/9 13:40      MD      4 KB   |
    |  Downloads      | app.py            12/9 13:12      PY      12 KB  |
    | This PC         |                                                  |
    |  C:  W:  Y:     |                                                  |
    +-----------------+--------------------------------------------------+
    | 3 items   |   Browsing: the primary (Remote)  /  This PC          |

- Left: Quick access (Desktop, Documents, Downloads, the current chat's project folder) and the drives. Right: a details list
  (name, date modified, type, size), sortable by column, double-click to open a folder.
- Toolbar: back, forward, up, an editable path/breadcrumb bar, and search within the current folder (name match, *my call*:
  recursive search is out of scope).
- Actions (toolbar, right-click menu, keys): open, new folder, rename (F2), delete (Del), cut/copy/paste (Ctrl+X/C/V), refresh
  (F5). Drag and drop within the list and onto folders moves (copies with Ctrl), as in Explorer.
- **Delete goes to the Recycle Bin** of the PC it runs on; Shift+Del deletes permanently after a confirmation, as in Explorer
  (*my call*: matches Explorer and is recoverable).
- **Open:** text files open in the Editor page, editable, and Save writes back to the PC they came from (in Remote: the primary,
  through a write route). Images show a preview. Other files: in Local/Synced they open with their Windows app; in Remote, "Open
  on the primary" starts them there and "Copy to this PC" copies them here (*my call*).
- **Copying between PCs (Remote only):** the browser has a second pane toggle, "This PC", so the two PCs sit side by side; drag
  or copy/paste between them copies the files over the web API (upload to the primary, download from it). Large files go in
  chunks with a progress bar and can be cancelled. A name clash asks Replace / Skip / Keep both, as Explorer does.
- In Local and Synced it browses this PC directly (no web API). In Remote it browses the primary through new routes; the
  footer always names which PC is shown.
- What it never shows: the same things the primary's routes already hide (`.git`, `api_key.txt`) stay hidden.

**7.6 New routes on the primary.** Added to the web API, owner-only, Full access required:
- list a folder with files and details (extending `/api/pc/files`, or a new route that returns size, modified time, type);
- read a file (text, existing `/api/pc/file`), and download any file in chunks;
- write a text file (save from the Editor), upload a file in chunks;
- rename, move, copy, new folder, delete to the Recycle Bin, delete permanently;
- open a file with its Windows app on the primary;
- the drives and the special folders (Desktop, Documents, Downloads) for Quick access.
Each is a plain JSON route on the existing server; every path is validated (no reads or writes outside real drives, no device
paths). The existing `/api/fs/dirs` stays for the folder picker.

### Stage two

**7.7 The primary's in-app browser.** In Remote, the Browser button shows the primary's in-app browser through the existing
`/api/browser`, `/api/browser/shot` and `/api/browser/{action}` routes (screenshots plus clicks, typing, navigation), with a
header saying it is the primary's. Outside Remote it is unchanged.

**7.8 Basalt and Strata from Remote.** Confirm and fill gaps so the Basalt and Strata pills, their presets and popovers, Start with
on agents, and Model Settings act on the primary's servers exactly as they do in Synced today (the `/share` start/stop paths and
`/api/basalt`, `/api/strata`). Expected to be mostly verification plus small fixes.

**7.9 The primary's settings.** In Remote, Settings shows the primary's settings: the synced ones as in Synced, and the primary's
device-only settings (hardware, connections, ports) read and written through `GET/POST /api/settings`, clearly labelled as the
primary's. This PC's own device-only settings that matter for Remote itself (the Remote mode switch, this PC's connection to the
primary) stay this PC's and are labelled so. Which settings `/api/settings` already covers, and what it would need, is for the
builder to map (*builder checks*).

## 7a. Answers to the builder check

- **Full access** is one global setting on the primary (`AppSettings.FullAccess`, already checked by `/api/pc/files` and
  `/api/pc/file` with 403 `FullAccessOff`). No per-path allow-list. The new routes use the same check; path validation means real
  drive paths only (no device paths, no `\\?\` or `\\.\` forms, no reserved names) and the hidden names stay hidden. The project
  folder is not treated differently.
- **The terminal is shared.** `/api/terminal` reads and writes the primary's own desktop terminal (`_pty`, `_termRing`), as the
  phone does. That is what "sitting at the primary's screen" means, so Remote attaches to that same session (*my call*). The
  panel header says "The primary's terminal".
- **Picker coverage.** Adding fields to `GET/POST /api/composer` is in scope wherever the desktop picker needs one it lacks. One
  global partner on the primary is accepted (section 7.3).
- **Save conflicts.** The write route takes the file's last-modified time as a precondition; if the file changed since it was
  opened, the Editor asks "Overwrite" or "Reload" (*my call*: no silent last-write-wins).
- **Recycle Bin** works: the web server runs inside the primary's desktop app, in the signed-in user's session. If a delete to the
  Recycle Bin fails anyway, the browser shows the error and offers permanent delete after a confirmation.
- **Transfers:** no size limit or quota. Chunked, cancellable, with progress. A cancelled or interrupted upload or download deletes
  its partial file; no resume (*my call*). Routes stay under the existing gate's body limit by chunk size.
- **Order: Basalt and Strata first.** 7.8 moves to the start of stage one, because the owner called it extremely important and it
  is mostly verification (*my call*). Stage one ships on its own.

## 8. Left to the builder

- Exact icons, spacing and colours, following the app's existing themes and the editor/terminal pages.
- How the file browser's list is virtualised for large folders.
- Chunk size and retry for transfers.
- Route names and JSON shapes for 7.6, following the existing `/api/pc/...` style.
- Order of work inside each stage.

## 9. Testing

As the rest of Remote mode: `--remote-smoke` against a loopback stub primary for the remote paths, `--self-test` for logic, the
web smoke for new routes. Every new primary route gets a smoke check, including a refused path (outside a drive, Full access
off). The file browser's local mode gets checks against a temporary folder. Smokes never touch the owner's real files or start
the real Strata or Basalt.
