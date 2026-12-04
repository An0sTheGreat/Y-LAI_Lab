# Linux build of Agent Orchestrator — design

Date: 2026-11-30. Status: approved 2026-12-01. Plan only; implementation is a later step.

## Intent

The user wants to use Agent Orchestrator on Linux **exactly as on Windows — every feature — with a lower hardware footprint**.
A headless or phone-only server is not enough; it has to be a real desktop app there.

Target machine: **KDE Plasma on Wayland, NVIDIA RTX 5080 (Blackwell), CUDA** — the same PC as Windows, dual-booted from
another SSD.

## Goals

- A native Linux desktop app with feature parity: chat, code and project runs, workers/models, Model Hub, images, voice
  (dictation, TTS incl. Chatterbox and Kokoro, calls), memory/knowledge/learning pages, browser pane, terminal, editor, skills,
  themes, system monitoring, phone app over Tailscale, computer use.
- Memory footprint at or below today's WPF app: no always-on browser engine for the main UI.
- One shared core used by both the Windows (WPF) and Linux (Avalonia) front ends, so features are written once.
- The same data layout and engine (`orchestrator.py`, stdlib-only) on both platforms.

- **Linux as the primary PC (added 2026-12-04, user request).** The user wants to run the Linux install as the
  Synced build's primary (SYNCED-BUILD.md) with other PCs — Windows ones included — in Synced or Remote mode against it.
  So the Linux build must serve the primary's whole role, not only the phone app: the share listener (`/share/sync`,
  `/share/load`, image sharing, `/share/strata`, the Basalt proxy), the record store's master copy, Remote mode (another
  PC drives the Linux primary's chats, files and commands — those run in the Linux sandbox), and inference for every
  device (llama-server, sd.cpp, Strata, Basalt on Linux). Cross-OS rules: paths, API keys and hardware stay device-only
  (already so in SYNCED-BUILD.md section 6); anything a synced record keys by a file path (e.g. Model Settings saved for
  a shared model) must key by something OS-neutral (model file name/hash) so a Windows device and a Linux primary agree;
  settings that only mean something on one OS (DirectML, Windows paths) are carried but ignored where they don't apply.

## Non-goals

- Moving Windows off WPF. Windows keeps the WPF app during this work; switching Windows to Avalonia is a separate decision
  once Linux reaches parity (my call, stated to the user).
- GNOME, X11-only desktops, AMD/ROCm or other distros as first-class targets. They may work; they are not tested.
- macOS.
- A headless/server-only Linux product (it appears only as an interim milestone, below).

## Anti-goals

- A Linux build that is heavier than Windows (e.g. an Electron/web shell for the whole UI) — the user rejected exactly that
  trade when moving the TTS tab from web to WPF.
- Forking the logic: two copies of chat/run/image/voice code that drift apart.
- Weakening the command sandbox on Linux (model commands must not run unconfined).
- Breaking or slowing the Windows app while the core is extracted.

## Constraints

- `orchestrator.py` stays stdlib-only.
- .NET 8 (the Windows app's runtime); Avalonia 11.x supports net8.
- Dual boot: Windows and Linux never run at the same time, so no Linux check can run from the Windows session (see Testing).
- Data stays where each OS expects it: `%APPDATA%\Agent Orchestrator` on Windows, `$XDG_DATA_HOME/y-lai-lab`
  (default `~/.local/share/y-lai-lab`; revised 2026-12-04 for the Y-LAI Lab name) on Linux; same internal layout.
- Distribution stays "one file, no installer": an AppImage on Linux (the dist `.exe` stays on Windows).
- Repo conventions apply: work on master, no full UI smoke / full unittest runs unless asked, no personal info in docs.

## What is Windows-only today (survey)

| Area | Today | Linux replacement |
|---|---|---|
| UI | WPF + WinForms NotifyIcon; `MainWindow.xaml` 211 KB, ~65k lines C# in 112 files, mostly `MainWindow.*` partials | Avalonia 11 UI (approach A) |
| Phone-app API | handlers in `MainWindow.WebApp.cs` (+ `MainWindow.Web*.cs`), 59 `Dispatcher` calls into the WPF thread | moved into the shared core; `WebServer.cs` (HttpListener) already portable |
| Browser pane, terminal view, screenshots | WebView2 (8 files) | WebKitGTK webview embedded in Avalonia, created only when opened |
| Terminal | ConPTY P/Invoke (`ConPty.cs`) + xterm.js | `forkpty`/`openpty` via libc P/Invoke; xterm.js in the same lazy webview |
| Editor | AvalonEdit | AvaloniaEdit (same API family) |
| Audio in/out | NAudio (12 files) | a small audio interface in core; Linux implementation over PipeWire/PulseAudio (choice left to builder, see below) |
| Speech (Parakeet, VAD, Kokoro) | sherpa-onnx with win-x64 natives | sherpa-onnx linux-x64 natives (same NuGet family) |
| Chatterbox | onnxruntime with DirectML `onnxruntime.dll` | onnxruntime CUDA execution provider (linux-x64 GPU build), CPU fallback |
| Images | sd.cpp `sd-server.exe`, win cuda12 zip | sd.cpp Linux build; releases ship Linux Vulkan — use it, or a CUDA build (see open items) |
| LLMs | `llama-server.exe` downloaded per hardware (`MainWindow.Runtime.cs`) | llama.cpp Linux build: CUDA if available for Blackwell, else Vulkan |
| Direct2D | Vortice.Direct2D1 (1 file) | Skia (Avalonia's renderer) |
| System stats | `GlobalMemoryStatusEx`, `GetSystemTimes`, `nvidia-smi` (`SystemStats.cs`) | `/proc/meminfo`, `/proc/stat`, `nvidia-smi` (exists on Linux) |
| Tray, notifications | WinForms NotifyIcon | Avalonia `TrayIcon` (KDE StatusNotifierItem) and freedesktop notifications |
| Computer use | `SendInput`, low-level keyboard hook, window focus APIs (`MainWindow.Computer.cs`, 84 KB) | Wayland: XDG Desktop Portal (ScreenCast + RemoteDesktop) — see Computer use |
| Command sandbox | Windows AppContainer in `sandbox.py` (114 ctypes/AppContainer refs) | bubblewrap (`bwrap`) on Linux, same approval flow |
| Engine process control | `CREATE_NO_WINDOW`, `DETACHED_PROCESS`, `taskkill /T`, `.exe` names, Edge/Chrome paths, Startup folder (~18 spots in `orchestrator.py`, also `training.py`) | POSIX process groups (`start_new_session`, `killpg`), no suffix, Chromium/Chrome paths, XDG autostart |
| Tailscale | `tailscale.exe` (`Tailscale.cs`, `ImageShare.cs`) | `tailscale` CLI; `tailscale serve` works the same |
| Registry | 1 file | XDG config / not needed |
| Publish | `publish.ps1`, `win-x64` single file into `dist\` (Git LFS) | `publish-linux.sh`: `linux-x64` self-contained, packed as an AppImage into `dist-linux/` |

Already portable: most non-window classes (`ConversationStore`, `ImageGen`, `Tts`, `Speech`, `ModelHub*`, `WebServer`,
`WebEvents`, `Tailscale`, `UsageStats`, `VramEstimate`, `Models`, `RemoteCatalog`, `ImageShare`, `LocalApi`)
reference no `System.Windows`; only `Chatterbox.cs` and `SystemStats.cs` do. Not portable despite that: `ApiKeys.cs` (DPAPI
`ProtectedData`), native folder/file dialogs (`Microsoft.Win32.OpenFolderDialog`), the `ntdll`/`kernel32` process
enumeration in `LauncherLogic.cs`, and global push-to-talk (`MainWindow.PushToTalk.cs`, `WH_KEYBOARD_LL`). The phone web app (`web/`) is unchanged.

## Approaches

**A. Native Avalonia UI on a shared core — chosen by the user.** Extract the working logic out of the WPF window into a
cross-platform library; build an Avalonia front end for Linux on it. Lightest footprint (Skia-drawn UI, web engine only
for the browser pane/terminal, created on first open). Biggest job: the main window and its code-behind are ported by hand.
Leaves the door open to one UI for both OSes later.

**B. Web UI in a thin native shell.** Grow the phone app into the full desktop UI inside a system webview (WebKitGTK /
WebView2). Most reuse, but a browser engine always runs (~150–300 MB more) — against the footprint goal. Rejected.

**C. Windows build under Wine.** WPF + WebView2 + CUDA runtimes under Wine are unreliable. Rejected.

## Design

### 1. Shared core (`AgentOrchestrator.Core`, `net8.0`)

- New class library referenced by the WPF app and the new Avalonia app. Moves in: the UI-free classes listed above, plus
  the logic now embedded in `MainWindow.*` partials (chat/send flow, project runs, image queue, worker/model management,
  settings, voice orchestration, the phone-app API handlers from `MainWindow.Web*.cs`).
- The UI thread is reached through a small abstraction (`IUiDispatcher`: post/invoke) and state change notifications
  (events or observable view-models), never WPF types. Each front end supplies its dispatcher.
- Platform services behind interfaces with one Windows and one Linux implementation, selected at startup:
  `IAudio` (capture, playback, device list), `IPty`, `ISystemStats`, `ITray/INotify` (front-end side), `IComputerControl`,
  `IPaths` (data root, runtime file names), `IRuntimeDownloads` (which release asset to fetch).
  These are the only interfaces; anything with one implementation stays a plain class.
- The extraction is done **feature by feature, interleaved with the Avalonia port** (my call, open to the user's correction):
  move one feature's logic into the core with the WPF app still working, then port that page to Avalonia, then the next.
  Linux runs early instead of after a whole-app refactor; the WPF app picks up the shared core as it goes. Milestone 1 is
  only what the first Linux pages need (engine host, conversations, settings, phone-app API).

### Data, keys and models across the dual boot (my calls)

- App data (chats, settings, memory) is **not shared** between the Windows and Linux installs; no migration. Each OS keeps
  its own data root.
- **API keys**: DPAPI is Windows-only. Linux stores them in the Secret Service (KWallet on KDE) via `libsecret`, falling
  back to a `0600` file in the data root when no Secret Service is running. Keys are re-entered on Linux.
- **Models are shared**: the Windows models folder / Hugging Face cache on the NTFS drive can be picked as the Linux models
  folder (the existing "models folder you choose" setting), so multi-GB models aren't downloaded twice. The README notes
  mounting the NTFS drive read-write (ntfs3) and that Windows Fast Startup must be off for that.

### 2. Engine (`orchestrator.py`, `training.py`, `sandbox.py`)

- Process spawn/kill through two helpers (Windows flags vs `start_new_session=True` + `os.killpg`), replacing the ~18 spots.
- Executable names without `.exe` on POSIX; browser discovery adds `chromium`, `google-chrome`, `microsoft-edge` on PATH.
- Startup-folder check → XDG autostart on Linux.
- `sandbox.py`: a Linux backend using bubblewrap — read-only binds of the system, read-write bind of the project folder,
  new PID namespace. **Network: the same rules as the Windows AppContainer sandbox** — none by default
  (`--unshare-net`); when a command is granted network, outbound internet only and **never loopback** (sandbox.py:
  "loopback stays blocked even then"), via `pasta --config-net --no-map-gw` around bwrap. Same approval protocol to the launcher. `bwrap` is a
  documented dependency (preinstalled on KDE distros via Flatpak).
- Stays stdlib-only.

### 3. Runtimes on Linux (RTX 5080 → needs CUDA 12.8+ builds)

- **llama-server**: the Runtime page picks a Linux asset; CUDA if a Blackwell-capable Linux CUDA build is available,
  otherwise Vulkan (works on NVIDIA). Same for **sd.cpp**.
- **Chatterbox**: onnxruntime GPU (CUDA EP) for linux-x64; CPU fallback.
- **sherpa-onnx**: linux-x64 natives.
- **Pi / Unsloth trainer**: npm and Python paths made POSIX-aware; trainer runtime install on Linux uses the CUDA wheels.

### 4. Avalonia front end (`AgentOrchestrator.Linux` project, `net8.0`)

- Ports `MainWindow.xaml` and the `MainWindow.*` UI partials page by page, keeping the existing look, themes and fonts
  (Inter, Newsreader, JetBrains Mono). Rule from earlier work: the port keeps every existing setting and behaviour.
- AvaloniaEdit for the editor; WebKitGTK webview (embedded via a native control host) for the browser pane and the
  terminal's xterm.js, both created only when first opened and released when closed (matches the queued
  "lazy Browser/Terminal" memory work).
- Tray via Avalonia `TrayIcon` (works on KDE); close-to-tray and `--quit` behave as on Windows.
- Phone app: the same `WebServer` and `tailscale serve`, unchanged for the phone.

### 5. Computer use on Wayland

- KDE Wayland gives no global `SendInput`/screenshot. Use the XDG Desktop Portal: **ScreenCast** for screenshots of the
  approved window and **RemoteDesktop** for pointer/keyboard injection; the user approves once in KDE's portal dialog
  (the restore token is kept so it isn't asked every time).
- Esc-to-stop: listen through the portal session's input stream, or a global shortcut registered via the portal.
- Expected gap: picking "one window of an approved application" may become "a window or screen the user picks in the
  portal dialog". Accepted as Wayland's limit; documented in-app.

### 5b. Push-to-talk on Wayland (my pick, open to the user's correction)

- Global push-to-talk (and computer use's Esc-to-stop) through the XDG **GlobalShortcuts** portal: KDE shows a dialog once
  to bind the key, then the app gets press/release while unfocused. No `input`-group permission change.
- Fallback when the portal isn't available: push-to-talk works only while the app is focused.

### 6. Packaging

- `publish-linux.sh`: `dotnet publish -r linux-x64 --self-contained -p:PublishSingleFile=true`, packed with
  `appimagetool` into `dist-linux/Agent Orchestrator-x86_64.AppImage` (Git LFS, like `dist/`).
- Runtime deps documented in the README (Linux section): Python 3.11+, NVIDIA driver with CUDA 12.8+, `bwrap`,
  `libwebkit2gtk-4.1`, PipeWire (pulse compat), Tailscale (optional).

### Milestones (each usable on its own)

1. **Core extracted on Windows** — WPF app unchanged for the user, logic in `AgentOrchestrator.Core`.
2. **Engine + runtimes on Linux** — `orchestrator.py` runs projects and chats on Linux; llama-server/sd.cpp/speech run.
3. **Interim: headless Linux host** — a tiny console host on the core serving the existing phone app on Linux
   (usable from the phone or a desktop browser while the UI is built).
4. **Avalonia UI, core pages** — chat, code/project runs, workers/models, settings, Model Hub, tray.
5. **Avalonia UI, the rest** — images, voice/TTS/calls, memory/knowledge/learning, browser pane, terminal, editor, system
   monitor, skills.
6. **Computer use + sandbox parity, AppImage, README.**

## Testing

- Windows-side work (core extraction, engine changes) is checked on Windows as today (narrowest tests, no full suites
  unless asked). Pure-logic Linux pieces (paths, `/proc` parsing, process groups) get unit tests that also run under WSL.
- Linux-only behaviour (Avalonia UI, KDE tray, portals, bwrap, CUDA on the 5080, AppImage) can only be checked when the PC
  is booted into Linux. Each Linux milestone ends with: a short checklist in the plan, run either by the user or by a
  Claude Code session on the Linux install (same repo cloned there; it reports back through the commit history / notes).

## Left to the builder

- Linux audio library: PipeWire native, PulseAudio (`libpulse-simple`) P/Invoke, or `pw-record`/`pw-play` subprocesses —
  pick the lightest that supports device choice and low-latency push-to-talk.
- WebKitGTK embedding route in Avalonia (native control host vs a maintained wrapper package), checked against the
  Avalonia version.
- Whether llama.cpp / sd.cpp publish Linux CUDA builds for Blackwell; if not, Vulkan prebuilt by default with an optional
  local CUDA build documented.
- Exact split of `MainWindow.*` partials into core vs UI, and the order of the extraction steps.
- How the existing tests (`test_orchestrator.py`, C# tests) run on Linux; the narrowest checks per milestone.
