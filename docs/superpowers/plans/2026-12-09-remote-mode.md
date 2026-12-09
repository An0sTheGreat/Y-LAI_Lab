# Remote Mode Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Turn on the mode switch's third position, Remote: on a non-primary PC the sidebar lists only the primary's chats,
and opening or starting one runs it on the primary, shown in this PC's own chat view, linked live with the phone.

**Architecture:** Synced-build step 5 (SYNCED-BUILD.md §2, §7). It applies the remote-chats plan
(`2026-12-01-remote-chats.md`, Tasks 1, 2, 5, 6 kept) narrowed to the primary: the "Runs on" picker and the multi-PC
mixed list (its Tasks 3-4) are replaced by the mode itself. The desktop becomes a client of the primary's existing phone
web API (`https://<primary MagicDNS>/api/...` over `tailscale serve`, Tailscale identity only).

**Tech Stack:** C# / .NET 8 WPF (launcher/AgentOrchestrator), the existing WebServer/web API.

**Spec:** SYNCED-BUILD.md (§2 table, §4 primary offline, §7 chats; approved 2026-12-04) and
docs/superpowers/specs/2026-12-01-remote-chats-design.md (the chat mechanics; its picker and mixed list are superseded).

## Global Constraints

- No new ports, listeners, keys or pairing: only the primary's existing web API over `tailscale serve`, authenticated by
  Tailscale identity (WebServer.cs gate, `Tailscale.State.OwnerOrigins`).
- Remote connects to the primary only. The primary is the tailnet PC whose `/api/pcs`-style probe answers `primary: true`.
- A chat is stored only on the primary; the Remote PC never writes a copy (no `_store` writes; any cache is in memory).
- Like the phone: a remote turn runs in the primary's own chat slot (`RemoteSend`); one chat runs at a time on the primary;
  a 409 from the primary is shown as the primary's own message and the text stays in the composer.
- The primary is a valid host only while its phone web app is on; this feature never turns it on.
- Header strip in Remote mode: "Running on {name}: files and tools are that PC's".
- Synced and Remote share one profile (SYNCED-BUILD.md §2): Synced <-> Remote swaps no profile and needs no restart
  (*plan's call*: only `SyncMode` changes and the sidebar reloads). Local -> Remote swaps in the Synced profile and restarts,
  exactly as Local -> Synced does.
- Primary offline in Remote mode: the existing `PrimaryOfflineBanner` ("{name} (primary) is offline", Switch to Local);
  the mode never changes by itself.
- The phone app keeps working unchanged except where Task 1 extends it.
- Name the new client `PrimaryClient` (`MainWindow.RemoteApi.cs` is already the OpenRouter "Remote API" page).
- Repo is public: no personal names, hosts or addresses in code, tests or commits ("the owner"; placeholder `tail0000.ts.net`).
- Checks per "Minimal testing": the narrowest smoke that proves the task, run minimized behind other windows. Never start
  the real Strata or Basalt in a test. Builds at below-normal priority.

## Review Focus

1. **The primary is mid-reply or has a dialog open** when a Remote message arrives: the 409 reason shows in the chat, the
   message stays in the composer. (Task 4 test.)
2. **The primary goes offline mid-stream**: the offline banner shows, the composer greys, and streaming resumes with a fresh
   history fetch when it is back. (Task 4 test.)
3. **The same chat open on the primary, a Remote PC and the phone**: all show the same deltas; Stop from any stops it for
   all. (Task 4 test, two subscribers.)
4. **A switch while a remote turn streams**: Remote -> Synced/Local is refused with "Wait for the reply or run to finish,
   then switch", as a local turn is today. (Task 3 test.)
5. **A slash command whose result is a dialog on the primary**, sent remotely: the result arrives in the chat; nothing modal
   is left open on the primary. (Task 1 test.)

---

### Task 1: The primary accepts every slash command remotely, and publishes its catalog

Unchanged from `2026-12-01-remote-chats.md` Task 1 (files, interfaces, steps), with these current facts: the refusal is
`MainWindow.Remote.cs:91` (the regex that lets only `/image` and `/compact` through); the smoke flag is `--webapp-smoke`.
Commit: "Remote slash commands: every command works from another PC and the phone".

### Task 2: `PrimaryClient`, the client for the primary's web API

As `2026-12-01-remote-chats.md` Task 2, with the class renamed `PrimaryClient` (file `PrimaryClient.cs`) and
`RemoteUnavailableException` kept. The `SseClient` move is from `MainWindow.WebApp.cs:1157` to `SseClient.cs`.

**Interfaces (changes from the old plan):**
- Produces: `Task<(string Name, string DnsName)?> FindPrimaryAsync()` on MainWindow: the `_webTailnet.MyWindowsPcs` peer
  whose `_webProbe` answer has `primary: true` (the logic `WebPcs` already runs, `MainWindow.WebApp.cs:769`); null when none
  answers. `PrimaryClient.For(string dnsName)` builds `https://{dnsName}/`.
- No `RemotePc` list or `RemotePcsAsync`: Remote reaches the primary only.

Smoke: `--remote-smoke` (new flag in App.xaml.cs beside `--webapp-smoke`), part 1 as the old plan's Task 2 Step 1, plus:
`FindPrimaryAsync` with a stub probe picks the peer answering `primary: true` and returns null when none does.
Commit: "PrimaryClient: the desktop's client for the primary's web API".

### Task 3: The Remote position of the mode switch

**Files:**
- Modify: `Profiles.cs` (`SwitchRefusal`, its SelfTest), `MainWindow.Modes.cs` (`RefreshModeSwitch`, `SwitchMode`),
  `MainWindow.xaml` (`ModeRemote`: drop `IsEnabled="False"` and the "later update" tooltip),
  `MainWindow.Sync.cs` (`RefreshSyncStatus`: the offline banner and sync line cover Remote as Synced)

**Interfaces:**
- Consumes: `FindPrimaryAsync` (Task 2).
- Produces: `bool InRemote => !_settings.ShareModels && _settings.SyncMode == "remote"`; `event`-free: callers re-read it.
  `SwitchRefusal(from, to, primary, connected, working)`: `to == "remote"` follows the same rules as `to == "synced"`
  ("Connect to the primary first (Settings > Connections)" when not connected); the "later update" line is removed.
  Everything that treats `"synced"` as "uses the primary" (FeedsConnected, sync scans, `PrimaryOfflineBanner`) treats
  `"remote"` the same: use one helper `bool UsesPrimary => _settings.SyncMode is "synced" or "remote"`.

- [ ] **Step 1: Tests.** Profiles SelfTest: `SwitchRefusal("local","remote",false,true,false) == null`;
  `SwitchRefusal("synced","remote",false,false,false) == "Connect to the primary first (Settings > Connections)"`;
  `SwitchRefusal("remote","synced",false,true,true) == "Wait for the reply or run to finish, then switch"` (Review Focus 4).
  `--ui-smoke` mode section: `ModeRemote.IsEnabled` when connected; Synced -> Remote changes `SyncMode` without a profile
  swap or `Frozen`; Local -> Remote goes through `SwapProfiles("synced")`-equivalent swap (the profile file is `synced.json`).
- [ ] **Step 2: Run** → FAIL. **Step 3: Implement.** A remote turn counts as `working` in `SwitchMode`.
- [ ] **Step 4: Run** the Profiles self-test and `--ui-smoke` → pass. Negative gate: restore the "later update" line, rerun,
  expect FAIL; restore.
- [ ] **Step 5: Commit** "Mode switch: Remote, sharing the Synced profile".

### Task 4: Remote mode's sidebar and chat view

Merges the old plan's Task 5 (chat view) with the narrowed list. **Files:** Create `MainWindow.RemoteChat.cs`; modify
`MainWindow.Sidebar.cs` (the list build), `MainWindow.xaml.cs` (`DrainLines`), `MainWindow.Chat.cs` (turn state, Send,
Stop, New chat), `MainWindow.xaml` (the header strip).

**Interfaces:**
- Consumes: `PrimaryClient`, `FindPrimaryAsync`, `InRemote`.
- Produces: `RemoteChat? _remote` (as the old plan's Task 5: primary name, client, conversation id, the event pump's CTS),
  and while `InRemote`: the sidebar shows only the primary's `ConversationsAsync` list (recents, projects, project chats as
  the phone's `/api/conversations` gives them), refreshed on focus, on sidebar open and every 5 s while visible; the strip
  "Running on {name}: files and tools are that PC's" above the list; New chat opens an empty remote chat whose first send
  creates it on the primary; history, events, send (uploads first), stop, composer chips, `/` autocomplete and permission
  answers all go through `PrimaryClient`. This PC's own chats are untouched and come back on switching to Synced/Local.

- [ ] **Step 1: Smoke part 2** (`--remote-smoke`, against a stub primary on loopback): in Remote the list holds only the stub
  primary's chats and the strip; opening one renders its history; a send streams deltas into the chat view; a second
  subscriber gets the same deltas; Stop ends it for both; with the primary's `DesktopDialogOpen` true a send shows the 409
  text and the text stays in the composer; killing the stub mid-stream shows the offline banner and greys the composer,
  and bringing it back resumes with a fresh history fetch; `_store` is unchanged throughout; switching to Synced shows this
  PC's own list again.
- [ ] **Step 2: Run** → FAIL. **Step 3: Implement.** **Step 4: Run** `--remote-smoke`, `--webapp-smoke` → exit 0.
- [ ] **Step 5: Commit** "Remote mode: the primary's chats in the sidebar and chat view".

### Task 5: Remote code chats

As `2026-12-01-remote-chats.md` Task 6, plus New code chat in Remote: a folder browser fed by the primary's
`/api/fs/dirs`, the chosen folder going to `CodeNewAsync`, the primary's refusal (e.g. the workflow root) shown as its error.
Panels are read-only, as the phone's. Commit: "Remote mode: code chats with the primary's files, changes and run log".

### Task 6: Publish and the real two-PC check (with the owner)

- [ ] Only when the owner says so (publishing restarts the app): publish per the routine, update the second PC, switch it to
  Remote, start a chat that moves a file on the primary, watch the same reply on the phone, stop a reply from the phone,
  switch back to Synced. Report what was seen; anything that failed goes back to its task.
- [ ] SYNCED-BUILD.md: step 5 marked built; README's mode section gains Remote.
