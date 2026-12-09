# Remote parity: Remote mode shows the primary's web app

Status: design, 2026-12-09, approved by the owner in conversation. This replaces the earlier "mirror the app page by page"
version of this document.

## Why

The owner wants Remote mode to be "effectively like sitting in front of the primary PC's screen", with full management of the
primary. The primary's phone web app already does almost all of that: chats and code chats (with delete, rename, archive,
projects), the Tandem picker in the composer, Basalt and Strata, Images, Skills, Memory, Knowledge, System Monitoring, Settings,
and a workspace panel with Files, Browser, Terminal and Run that act on the primary. It has a wide layout from 768 px. Showing
it inside the desktop app in Remote gives near-parity at a fraction of the cost of rebuilding each page, and every web app
improvement then reaches Remote and the phone at once.

## Approaches

1. **Show the primary's web app inside the desktop app (chosen).** Cheapest; parity follows the web app; one UI to improve.
2. Mirror the desktop app page by page through the web API (the previous design). Native look, but a large build, and every
   feature needs a second, remote path.
3. Stream the primary's real window. Literally its screen, but hard to build well and laggy; off-the-shelf tools already do it.

## Design

- **Entering Remote.** The window's main content (sidebar and chat/code area) is replaced by an embedded WebView2 pointed at the
  primary's web app: `https://{primary MagicDNS}/`, the primary found as today (`FindPrimaryAsync`: the tailnet PC whose probe
  answers `primary: true`). It authenticates the same way the phone does (Tailscale identity through `tailscale serve`); no new
  keys, ports or pairing.
- **The way back.** A slim strip at the top keeps the Local | Synced | Remote switch and the primary's name, so the owner can
  always switch out. The desktop title bar stays.
- **Leaving Remote** (to Synced or Local, or the Settings > Connections Remote mode switch turned off) disposes the WebView2
  entirely: its pages, connections (the event streams) and browser process go, freeing the memory. Entering Remote again creates
  a fresh one.
- **The primary unreachable** (no primary found, offline, or its web app off): the area shows a short message ("The primary isn't
  reachable" / "Turn on the phone app on the primary") with a Retry button, and the existing offline banner. The mode never
  changes by itself.
- **WebView2 data** lives in its own user-data folder for Remote, apart from the terminal's and the in-app browser's.
- **The native Remote views** built earlier (the remote chat list, chat view, code panels) are no longer shown in Remote. They
  stay in the code for this first test build and are removed once the owner is happy with the web app view.
- **Left as primary-only:** Model Hub, Text to Speech and Learning (not in the web app; the owner wants them on the primary only).

## Later, after the owner has tried it

- Full file management in the web app's Files tab: rename, delete (Recycle Bin), move, new folder, edit and save, upload, and
  copying between the PC you're on and the primary. These are new routes on the primary plus web UI, so the phone gets them too.
- Remove the unused native Remote views.
- Any layout fixes the test shows.

## Constraints

- Only the primary's existing web API over `tailscale serve`, authenticated by Tailscale identity.
- Never write this PC's chats or settings from Remote.
- Public repo: no personal names, hosts or addresses.

## Testing

A `--remote-smoke` check against a loopback stub serving a page: entering Remote shows the web view at the stub's address and
hides the native sidebar; leaving Remote disposes it (no WebView2 left, no open connection); an unreachable primary shows the
message and Retry. The real check is the owner trying it on the second PC.
