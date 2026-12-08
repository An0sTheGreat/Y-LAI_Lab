# Rename: Agent Orchestrator → Y-LAI Lab (design)

Status: draft for approval, 2026-12-07.

## Intent

Finish the rename the README started: everything a user sees, the exe and the data folder say **Y-LAI Lab**. Existing
installs (this PC, the other PCs, the phone) move over by themselves through the normal in-app update, with nothing lost
and nothing to redo by hand.

## Scope (chosen: "Visible + exe + data")

**Changes**
- Visible text: window title, tray tooltip and menu ("Open Y-LAI Lab"), notifications, dialogs (firewall hints, Hub,
  Local API, Code), the web app (`index.html`, `manifest.webmanifest` name, `signedout.html`, the app-name record), the
  engine's user-facing message about overlapping the app folder (and its two tests), prompts that name the app, docs,
  the issue templates (also the stale `agent-orchestrator` repo URL in `.github/ISSUE_TEMPLATE/config.yml`).
- The exe: `AssemblyName` "Y-LAI Lab" → `dist\Y-LAI Lab.exe`. `publish.ps1` finds and quits either name.
- The data folder: `%APPDATA%\Y-LAI Lab`.
- Start with Windows: Run value "Y-LAI Lab".
- The images MCP server text and Pictures folder (`Pictures\Y-LAI Lab`), keeping the MCP server's registered name.

**Stays (internals, invisible to users)**
- C# namespace and the `launcher/AgentOrchestrator` folder, csproj file name, `AGENT_ORCHESTRATOR_*` env vars, temp
  folder prefixes, the `@@AO` protocol, `.agent-orchestrator` state folders inside projects, sandbox profile prefixes,
  user-agent strings, the MCP server id `agent-orchestrator-images` (renaming it breaks existing `claude mcp add`
  registrations), `AO_*` env vars.

## Migration

**1. The updater on old copies.** An old copy's update helper pulls, then restarts the exact path it ran from
(`dist\Agent Orchestrator.exe`). If that file vanished the app would not come back. So for a transition period
`publish.ps1` writes the same build to both `dist\Y-LAI Lab.exe` and `dist\Agent Orchestrator.exe`.
When the build starts as `Agent Orchestrator.exe` and `Y-LAI Lab.exe` sits beside it, it starts `Y-LAI Lab.exe` with the
same arguments and exits. Taskbar pins and shortcuts to the old exe keep working the same way.
Cost: a second ~94 MB LFS object per publish while the old file is kept. Drop the old file with a later publish once every
PC has updated (your call; the plan adds a note to the CHANGELOG then).

**2. The data folder.** On start, when `%APPDATA%\Y-LAI Lab` does not exist and `%APPDATA%\Agent Orchestrator` does (and
no `AGENT_ORCHESTRATOR_DATA` override is set), the app **moves** the old folder to the new name (same drive, instant),
then leaves a **directory junction** at the old path pointing to the new one.
- Change from the option you picked ("copied, old kept as backup"): the data folder holds chats, memory, learning
  builds and TTS output and is large enough that a copy would be slow and double the space. A move plus junction keeps
  everything in one place and still lets anything that reads the old path (the images MCP server, the /image skill,
  an older copy during the transition) work unchanged.
- If the move fails (a file in use, e.g. a second copy running), nothing changes: the app keeps using the old folder this
  run and tries again next start. It never runs with half a move.
- The engine and sandbox get the folder from the launcher (`AGENT_ORCHESTRATOR_DATA` is set for them); their own default
  in `sandbox.py` changes to the new name too.

**3. Start with Windows.** On start, if the Run value "Agent Orchestrator" exists, it is removed and "Y-LAI Lab" is
written with the new exe's path (only if Start with Windows was on).

**4. Quit.** `--quit` signals a quit event named from the exe path. During the transition `publish.ps1` quits whichever
copy is running, by its own exe. `publish.ps1` refuses while either exe runs: the owner closes it, or the publisher asks first
and then quits it with `--quit` (the owner's "ask before closing" preference).

**5. Other PCs and the phone.** Each PC migrates itself on its first start of the new build (steps 1-3). Sharing and sync
use ports and keys, not names: nothing to redo. Windows will ask once to let "Y-LAI Lab" through the firewall, because the
exe path is new (the sharing text already says to allow it). The phone shows the new name; an existing home-screen icon
keeps its old label until it is added again.

**6. Claude's sandbox.** Publishing keeps launching through WMI, now `dist\Y-LAI Lab.exe --tray`. The real-data move
happens in that non-sandboxed run.

## Tests

- Self-test: the forwarding decision (old name + new sibling → forward; new name → run; old name alone → run), and the
  data-folder decision (move when only old exists; nothing when new exists or an override is set).
- UI smoke: Start with Windows writes "Y-LAI Lab" and removes the old value.
- One engine test pair updated for the new folder message.
- Manual: publish, check the app reopens as `Y-LAI Lab.exe`, the data moved with the junction in place, the chats are
  there, Start with Windows points at the new exe, and the /image skill still works.

## Left to the builder

Exact wording of each visible string (plain, as today), and where the forwarding and migration code lives (startup in
`App.xaml.cs`).
