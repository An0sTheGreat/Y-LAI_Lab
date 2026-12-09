# Web app file explorer

Status: design, 2026-12-09, for the owner's approval.

## Why

Remote mode now shows the primary's web app, and the owner wants full management of the primary from it. The web app's Files
tab today is a read-only list (`GET /api/pc/files`, `GET /api/pc/file`, text only, Full access required). The owner asked for
"a themed explorer-style window, with list, details, thumbnails, etc." It lives in the web app, so the phone gets it too, and
in Remote it manages the primary.

## Approaches

1. **An explorer view inside the web app, backed by new file routes on the PC (chosen).** One build serves Remote, the phone
   and the browser. Copying between PCs uses what browsers already do: drag files in (or Upload) to send them, Download to
   fetch them.
2. A native WPF explorer in the desktop app, talking to the primary's routes in Remote. It would give a native look, but Remote
   now *is* the web app, and the phone would get nothing.
3. A two-pane "This PC / the primary" commander inside the web app. The page can't see the local disk, so this would need the
   desktop host to bridge it. Drag-in and Download cover the same need with no bridge.

## What the owner sees

Wide screens show a full explorer. The Files tab gets an "Open explorer" button, and the drawer and the Remote title-bar Editor
button open it. On phones it's a single column with the same actions.

    [<][>][^]  [ C: > Users > ... > project            ] [search]  [Details|List|Thumbnails] [Sort]
    +----------------+---------------------------------------------------------------------+
    | Quick access   | Name                Date modified     Type        Size              |
    |  Home          | src                 12/9 14:02        Folder                        |
    |  Desktop       | README.md           12/9 13:40        MD file     4 KB              |
    |  Documents     | logo.png            12/9 13:12        PNG image   82 KB             |
    |  Downloads     |                                                                     |
    |  Pictures      |                                                                     |
    |  This chat's   |                                                                     |
    |   folder       |                                                                     |
    | Drives         |                                                                     |
    |  C:  W:  Y:    |                                                                     |
    +----------------+---------------------------------------------------------------------+
    | 3 items · 1 selected (82 KB)                                     [Upload] [New folder] |

- **Views:**
  - **Details:** columns for name, date modified, type and size, each sortable.
  - **List:** compact names, in columns that wrap.
  - **Thumbnails:** a grid. Images show real previews, made on the PC as small JPEGs. Other files show a type icon.
  - The chosen view and sort are remembered per device.
- **Navigation:**
  - Back, forward and up buttons, and a breadcrumb bar you can click to type a path.
  - Double-click opens a folder.
  - Search filters the current folder by name. Recursive search is out of scope (*my call*).
- **Selection:** click, Ctrl-click, Shift-click, Ctrl+A, and a rubber-band drag in the empty area on wide screens.
- **Actions,** from the toolbar, the right-click menu and the keyboard:
  - Open, New folder, Rename (F2).
  - Delete (Del) sends to the PC's **Recycle Bin**. Shift+Del deletes permanently after a confirmation (*my call*, as in
    Explorer).
  - Cut, Copy and Paste (Ctrl+X/C/V) within the PC.
  - Dragging onto a folder moves; holding Ctrl copies.
  - Refresh (F5).
  - Download and Upload.
- **Opening a file:**
  - A folder: navigates into it.
  - A text file (the editor's rule: at most 2 MB, no NUL): opens in a themed editor view, **editable**. Save writes it back. If
    the file changed on the PC since it was opened, you're asked Overwrite or Reload (*my call*).
  - An image: shows a preview.
  - Anything else: downloads.
- **Between PCs:**
  - Drag files from Windows Explorer into the window, or use Upload, to copy them into the current folder on the PC.
  - Download saves the selected files to this device. Several files or a folder download as one zip.
  - In Remote, this is how files move between the PC you're at and the primary.
  - Big files go in chunks, with progress and Cancel. A cancelled upload deletes its partial file (*my call*).
- **Name clashes** on paste, move or upload ask Replace, Skip or Keep both, the way Explorer does.
- **Theme:** the app's own CSS variables and icons in light and dark, and the same card, border and accent language as the rest of
  the web app.

## The routes on the PC

All are owner-only, through the existing web gate, and require the PC's **Full access** setting (the same 403 `FullAccessOff` as
today). Every path goes through the existing `WebPcPath` rule: fully qualified, no UNC or `\\?\` forms, no `..`. The names the
current routes hide (`.git`, `api_key.txt`) stay hidden. The routes cover:
- listing a folder with name, kind, size, modified time and type;
- the drives and special folders for Quick access;
- a thumbnail of an image;
- reading a text file with its modified time, and downloading any file or a zip of several;
- saving a text file, with a modified-time precondition;
- uploading in chunks;
- new folder, rename, move, copy, delete to the Recycle Bin, and permanent delete.

Route names and JSON shapes follow the `/api/pc/...` style and are left to the builder. The existing `/api/pc/files` and
`/api/fs/dirs` keep working for their current callers.

## Not in this

- Recursive search, file previews beyond text and images, and running programs on the PC.
- A two-pane commander (approach 3).
- Any change to who can reach the web API.

## Anti-goals

- A file changed or deleted on the wrong PC.
- A path trick that reaches outside real drives.
- A partial upload left behind looking like a real file.

## Testing

Use `--webapp-smoke` against a temporary folder. Check each route, including the refusals: Full access off, a `..` or UNC path,
and a stale save. Check that delete lands in the Recycle Bin, using a file the smoke made. Check that the chunked upload
reassembles the bytes exactly, that the zip download holds the selected files, and that a thumbnail is a small JPEG. The UI is
checked as far as the smoke can drive it; the owner tries the rest on the second PC.
