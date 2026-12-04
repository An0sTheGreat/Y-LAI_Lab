# Linux Build, Part 1 (Engine, Shared Core, Interim Host) Implementation Plan

> **Revised 2026-12-04** after 153 master commits: engine moved to `engine/`, tests to `tests/` (run as `python -m unittest tests.<module>` from the repo root); app renamed **Y-LAI Lab**; new Basalt, Strata, Synced-build, Research and Knowledge code; 15 `MainWindow.Web*.cs` partials. Work happens in the **`linux` branch worktree at `Y:\Programs\Y-LAI LAB\Linux`**; master is merged in regularly and the shared-core changes go back to master once proven. Line numbers below are as of `df732c1`; locate by function name when they drift.

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make the engine run on Linux, pull the UI-free launcher code into a cross-platform `AgentOrchestrator.Core`
library that the WPF app keeps using, and ship an interim Linux console host that serves the existing phone app.

**Architecture:** `orchestrator.py`/`sandbox.py` get small POSIX branches (process groups, bubblewrap). A new `net8.0`
class library takes the classes that already have no WPF dependency, plus portable versions of the few that do; the
WPF project references it. A new `net8.0` console project (`AgentOrchestrator.Host`) runs `WebServer` with the phone-app
API on top of the core. Avalonia UI work is **Part 2+**, planned separately once a Linux install exists to check against.

**Tech Stack:** Python 3.11 stdlib; .NET 8 (WPF stays `net8.0-windows10.0.17763.0`); bubblewrap + pasta on Linux.

**Spec:** `docs/superpowers/specs/2026-11-30-linux-build-design.md` (milestones 1–3).

## Global Constraints

- `orchestrator.py`, `sandbox.py`, `training.py` stay stdlib-only.
- Windows behaviour must not change: every Windows code path keeps its current flags, names and output.
- Linux data root: `$XDG_DATA_HOME/y-lai-lab`, default `~/.local/share/y-lai-lab` (new install, new name; Windows keeps `%APPDATA%\Agent Orchestrator`); `AGENT_ORCHESTRATOR_DATA` still overrides on both OSes.
- Linux sandbox network: none by default; granted network = outbound internet only, never loopback.
- API keys on Linux: Secret Service via `secret-tool`; fallback a `0600` file in the data root. No migration from Windows.
- Work on the `linux` branch in `Y:\Programs\Y-LAI LAB\Linux`; never commit to master from there; merge master in before each task that touches `launcher/`; narrowest checks only (no full UI smoke, no full `test_orchestrator.py` run) unless the user asks.
- Commit messages via `git commit -F <file>` (PowerShell 5.1 mangles here-strings).
- C# self-tests: static `SelfTest()` methods that `throw` on failure, run by `--self-test`; pass = exit code 0.
- Linux-only checks cannot run from Windows (dual boot). Each task's Linux gate is listed under **Linux checklist** and is run later on the Linux install, not by the implementer.

## Review Focus

1. **Windows paths in self-tests run on Linux** (`C:\m\Lead-27B.gguf` in `LauncherLogic.SelfTest`): case-insensitive, backslash paths must not be asserted as portable — the host's self-test runs only checks that hold on both OSes (Task 7 test `CoreSelfTest_RunsOnPosixPaths`).
2. **A killed run leaves llama-server or a sandboxed command alive on Linux** — process-group kill must take the whole tree (Task 1 test `test_kill_tree_posix_kills_group`, Task 3 `test_bwrap_args_die_with_parent`).
3. **`bwrap`/`pasta` missing** — commands must fail with a message naming the package, not a stack trace (Task 3 test `test_run_without_bwrap_names_package`).
4. **Secret Service not running** (no KWallet session, SSH login) — keys fall back to the `0600` file instead of failing to save (Task 6 test `SecretStore_FallsBackToFile`).
5. **Release has no Linux CUDA asset** for llama.cpp/sd.cpp — picker falls back to Vulkan, never to a Windows zip (Task 8 test `PickLinux_NoCuda_TakesVulkan`).

---

### Task 1: Engine process helpers (POSIX-aware)

**Files:**
- Modify: `engine/orchestrator.py` — `llama_alive` (1237), nvidia-smi call (1292), llama-server `Popen` (1700), browser kill (2829), command spawn/kill (5921, 5932, 5954, 5973), 6765
- Modify: `engine/training.py` (34, 59); `engine/sandbox.py` `CREATE_NO_WINDOW` uses (164, 426) go through `HIDDEN`
- Test: `tests/test_orchestrator.py` — new class `ProcessHelperTests`

**Interfaces:**
- Produces (in `orchestrator.py`, reused by `training.py` via import):
  - `HIDDEN: dict` — `{"creationflags": CREATE_NO_WINDOW}` on Windows, `{}` on POSIX
  - `detached_kwargs(posix: bool = os.name != "nt") -> dict` — Windows: `creationflags=NEW_PROCESS_GROUP|DETACHED_PROCESS|NO_WINDOW`; POSIX: `{"start_new_session": True}`
  - `kill_tree(pid: int, posix: bool = os.name != "nt") -> None` — Windows: `taskkill /F /T /PID` with `HIDDEN`; POSIX: `os.killpg(os.getpgid(pid), signal.SIGKILL)`, `ProcessLookupError` ignored
  - `pid_is(pid: int, name: str, posix: bool = os.name != "nt") -> bool` — Windows: the existing `tasklist` check; POSIX: `name` in `/proc/<pid>/comm` or `/proc/<pid>/cmdline`

- [ ] **Step 1: Write the failing tests** — `test_detached_kwargs_windows` (creationflags equals the three flags OR'd), `test_detached_kwargs_posix` (`== {"start_new_session": True}`), `test_kill_tree_posix_kills_group` (patch `os.getpgid` → 4242, `os.killpg` mock; assert `killpg(4242, signal.SIGKILL)`), `test_kill_tree_posix_ignores_gone` (`getpgid` raises `ProcessLookupError`; no raise), `test_pid_is_posix_reads_proc` (patch `Path.read_text`/`read_bytes` to return `llama-server`; assert True for `"llama-server"`, False for `"chrome"`). Use `getattr(signal, "SIGKILL", 9)` so they run on Windows.
- [ ] **Step 2: Run** `python -m unittest tests.test_orchestrator.ProcessHelperTests -v` — Expected: FAIL (`AttributeError: ... detached_kwargs`).
- [ ] **Step 3: Implement the four helpers** next to `llama_alive`; replace every `creationflags=` / `taskkill` / `tasklist` use in `orchestrator.py` and `training.py` with them. `llama_alive(pid)` becomes `isinstance(pid, int) and pid_is(pid, "llama-server")`.
- [ ] **Step 4: Run** `python -m unittest tests.test_orchestrator.ProcessHelperTests -v` → PASS; then the existing llama tests: `python -m unittest tests.test_orchestrator -k llama -v` → PASS (Windows behaviour unchanged).
- [ ] **Step 5: Commit** — `Engine: process spawn/kill helpers with POSIX branches`.

**Linux checklist:** start a chat on a local model; Stop it; `pgrep llama-server` shows none left once the run ends.

### Task 2: Executable names, browser discovery, autostart

**Files:**
- Modify: `engine/orchestrator.py` — llama-server error text (1659), `find_browser` (2757), Startup folder in the path list (5817)
- Test: `tests/test_orchestrator.py` — `PlatformNameTests`

**Interfaces:**
- Produces: `exe(base: str, posix: bool = os.name != "nt") -> str` (`"llama-server"` → `"llama-server.exe"` on Windows only); `autostart_dir(env: Mapping, posix: bool) -> Path` (Windows: the existing `APPDATA\Microsoft\Windows\Start Menu\Programs\Startup`; POSIX: `$XDG_CONFIG_HOME/autostart`, default `~/.config/autostart`).
- `find_browser(configured=None)` on POSIX: `shutil.which` over `("microsoft-edge", "google-chrome", "chromium", "chromium-browser")`, first hit.

- [ ] **Step 1: Write failing tests** — `test_exe_suffix` (`exe("sd-server", posix=True) == "sd-server"`, `posix=False` → `"sd-server.exe"`), `test_autostart_dir_posix` (`{"XDG_CONFIG_HOME": "/x"}` → `Path("/x/autostart")`; `{}` → `Path.home()/".config/autostart"`), `test_find_browser_posix_order` (patch `os.name`-guard via a `posix` param on an inner `_browser_candidates(posix)`; `shutil.which` mock returns a path only for `"chromium"` → that path).
- [ ] **Step 2: Run** `python -m unittest tests.test_orchestrator.PlatformNameTests -v` → FAIL.
- [ ] **Step 3: Implement** `exe`, `autostart_dir`, `_browser_candidates(posix) -> list[str]`; use them at the three sites. Error text keeps `llama-server` wording without a hard-coded `.exe` on POSIX.
- [ ] **Step 4: Run** the same command → PASS; `python -m unittest tests.test_orchestrator -k browser -v` → PASS.
- [ ] **Step 5: Commit** — `Engine: POSIX executable names, browser discovery and autostart folder`.

### Task 3: Linux sandbox backend (bubblewrap)

**Files:**
- Create: `engine/sandbox_linux.py`
- Modify: `engine/sandbox.py` — at module end, `if os.name != "nt": from sandbox_linux import container_sid, sync_grants, setup_done, run, environment_protected  # noqa` (override the Windows-only functions; shared helpers `redact`, `secret_values`, `SECRET_ENV`, `BLOCKED`, `NETWORK_BLOCKED`, `OUTPUT_LIMIT` stay in `sandbox.py`)
- Modify: `engine/orchestrator.py` — where `sandbox.setup_done()` picks powershell/cmd: shell is `"bash"` on POSIX
- Test: `tests/test_sandbox_linux.py`

**Interfaces:**
- Produces (in `sandbox_linux.py`, same signatures as `sandbox.py` so `orchestrator.py` is unchanged):
  - `container_sid(name: str) -> tuple[None, str]` — returns `(None, name)`
  - `sync_grants(name: str, sid: str, wanted: dict[str, str], state_dir: Path) -> None` — writes `wanted` to `<state_dir>/<name>.json`; nothing else (bwrap binds per run)
  - `setup_done() -> bool` → `True`; `environment_protected() -> bool` → `False`
  - `bwrap_args(grants: dict[str, str], cwd: str, temp: Path, network: bool) -> list[str]` — pure
  - `run(name, command, cwd, temp, *, shell="bash", network=False, timeout=120.0, stop=None) -> tuple[int | None, str]` — reads grants from the state json, executes `bwrap_args(...) + [shell, "-lc", command]`, prefixed with `["pasta", "--config-net", "--no-map-gw", "--quiet", "--"]` when `network`; env from `sandbox.clean_env`; output clipped to `OUTPUT_LIMIT` and `redact`ed; on timeout/stop kills the process group (Task 1 `kill_tree`) and returns `None`.
- `bwrap_args` rules: `--ro-bind / /`, `--dev /dev`, `--proc /proc`, `--tmpfs /tmp`, `--bind <temp> <temp>`, each `write` grant `--bind p p`, each `read` grant `--ro-bind p p`, each `<write grant>/.git` re-bound `--ro-bind` (mirrors Windows' read-only `.git`), `--unshare-pid`, `--unshare-ipc`, `--die-with-parent`, `--new-session`, `--chdir <cwd>`, `--unshare-net` **only when `network` is False** (pasta owns the netns otherwise). Home is hidden: `--tmpfs $HOME` before the grant binds.

- [ ] **Step 1: Write failing tests** (`test_sandbox_linux.py`, `unittest`): `test_bwrap_args_no_network_unshares_net` (`"--unshare-net" in args`), `test_bwrap_args_network_leaves_net_to_pasta` (`network=True` → `"--unshare-net" not in args`), `test_bwrap_args_write_and_read_grants` (`--bind /p /p` and `--ro-bind /r /r` present, write bind after `--tmpfs $HOME`), `test_bwrap_args_git_read_only` (`/p/.git` exists in a temp dir → `--ro-bind /p/.git /p/.git` after `--bind /p /p`), `test_bwrap_args_die_with_parent` (`--die-with-parent` and `--unshare-pid` present), `test_run_without_bwrap_names_package` (`shutil.which` → None; `run(...)` returns `(1, msg)` with `"bubblewrap"` in msg), `test_run_network_without_pasta_names_package` (same, `"passt"` in msg). Plus `test_real_bwrap_blocks_home` decorated `@unittest.skipUnless(shutil.which("bwrap"), "Linux only")`: writing to `~/x` fails, writing to a granted temp folder works.
- [ ] **Step 2: Run** `python -m unittest tests.test_sandbox_linux -v` → FAIL (module missing); the real-bwrap test is skipped on Windows.
- [ ] **Step 3: Implement** `sandbox_linux.py` per the interface; add the dispatch line to `sandbox.py` and the bash choice to `orchestrator.py`.
- [ ] **Step 4: Run** `python -m unittest tests.test_sandbox_linux -v` → PASS (1 skipped); `python -c "import sys; sys.path.insert(0,'engine'); import sandbox, orchestrator"` → no error (Windows path untouched).
- [ ] **Step 5: Commit** — `Sandbox: bubblewrap backend for Linux (no network by default, internet-only via pasta)`.

**Linux checklist:** `python -m unittest tests.test_sandbox_linux -v` → 0 skipped, all pass; a granted-network command can `curl https://example.com` but not `curl http://127.0.0.1:<llama port>`.

### Task 4: `AgentOrchestrator.Core` project with the UI-free classes

**Files:**
- Create: `launcher/AgentOrchestrator.Core/AgentOrchestrator.Core.csproj` (`net8.0`, `Nullable`/`ImplicitUsings` on, `RootNamespace AgentOrchestrator`, `<InternalsVisibleTo Include="Agent Orchestrator" />` and `<InternalsVisibleTo Include="AgentOrchestrator.Host" />`; package refs moved from the WPF csproj only for what moved classes use: `QRCoder`, `org.k2fsa.sherpa.onnx`, `Microsoft.ML.OnnxRuntime.Managed`)
- Move (`git mv`, namespace unchanged) — candidates, decided by the Core build, not by this list (master has grown to 133 files; also try `Basalt.cs`, `Strata.cs`, the Synced-build record store/sync classes and any other file with no `System.Windows`/`DllImport`): `ConversationStore.cs`, `Markdown.cs`, `UsageStats.cs`, `VramEstimate.cs`, `Models.cs`, `ModelOptions.cs`, `RemoteCatalog.cs`, `ModelHubLogic.cs`, `ModelHubDownload.cs`, `ImageMetadata.cs`, `WebServer.cs`, `WebEvents.cs`, `Tailscale.cs`, `SpeechText.cs`, `TtsBridge.cs`, `ModelShare.cs`, `ImageShare.cs`, `LocalApi.cs` — a file that fails to compile in `net8.0` (WPF/Win32 use found) moves back and is listed in the commit message for a later task.
- Modify: `launcher/AgentOrchestrator/AgentOrchestrator.csproj` — `<ProjectReference Include="..\AgentOrchestrator.Core\AgentOrchestrator.Core.csproj" />`; remove moved package refs only if nothing left uses them
- Create: `launcher/AgentOrchestrator.Core/CoreSelfTest.cs`
- Modify: `App.xaml.cs` `--self-test` block — calls `CoreSelfTest.Run()` in place of the moved classes' individual `SelfTest()` calls
- Modify: `publish.ps1` — none expected (project reference flows into the single-file publish); verify

**Interfaces:**
- Produces: `public static class CoreSelfTest { public static void Run(); }` — calls `SelfTest()` of every moved class that has one, in the order `App.xaml.cs` used.

- [ ] **Step 1: Create the csproj and move files**; build: `dotnet build launcher/AgentOrchestrator.Core -c Debug` — Expected: `Build succeeded` (fix by moving offenders back, not by adding Windows refs to Core).
- [ ] **Step 2: Build the WPF app:** `dotnet build launcher/AgentOrchestrator/AgentOrchestrator.csproj -c Debug` → `Build succeeded`, 0 errors.
- [ ] **Step 3: Run self-tests** with a scratch data root: `$env:AGENT_ORCHESTRATOR_DATA="<scratch>"; (Start-Process "launcher/AgentOrchestrator/bin/Debug/net8.0-windows10.0.17763.0/Agent Orchestrator.exe" --self-test -Wait -PassThru).ExitCode` → `0`.
- [ ] **Step 4: Publish check:** `publish.ps1` into a scratch `-o` copy (edit nothing) → single exe produced. (Do not overwrite `dist\`; publishing for real is the usual post-push step.)
- [ ] **Step 5: Commit** — `Core: AgentOrchestrator.Core (net8.0) with the launcher's UI-free classes`.

### Task 5: Platform paths in Core

**Files:**
- Create: `launcher/AgentOrchestrator.Core/PlatformPaths.cs`
- Modify: `Models.cs:412` (`DataRoot`) and every `"llama-server.exe"` / `"sd-server.exe"` / `"tailscale.exe"` literal in Core and WPF files (≈30 sites; grep `\.exe"`)

**Interfaces:**
- Produces: `public static class PlatformPaths`
  - `string DataRoot(IDictionary? env = null, bool? windows = null)` — `AGENT_ORCHESTRATOR_DATA` if set; Windows: `%APPDATA%\Agent Orchestrator`; else `$XDG_DATA_HOME/y-lai-lab`, default `~/.local/share/y-lai-lab`
  - `string Exe(string baseName, bool? windows = null)` — `.exe` suffix on Windows only
  - `void SelfTest()` — added to `CoreSelfTest.Run()`
- `Models.DataRoot => PlatformPaths.DataRoot()`.

- [ ] **Step 1: Write `PlatformPaths.SelfTest()`** asserting: env override wins on both OSes; `windows:false` with `XDG_DATA_HOME=/x` → `/x/y-lai-lab`; `windows:false` without it → ends with `.local/share/y-lai-lab`; `Exe("tailscale", windows:false) == "tailscale"`, `windows:true` → `"tailscale.exe"`.
- [ ] **Step 2: Build + run self-test** (Task 4 Step 3 command) → non-zero exit (methods missing → build fails first; that is the failing state).
- [ ] **Step 3: Implement** and replace the literals.
- [ ] **Step 4: Build both projects + self-test** → exit `0`.
- [ ] **Step 5: Commit** — `Core: platform data root (XDG on Linux) and executable names`.

### Task 6: Secret storage for API keys

**Files:**
- Create: `launcher/AgentOrchestrator.Core/SecretStore.cs`
- Move + modify: `ApiKeys.cs` → Core; replace `ProtectedData.Protect/Unprotect` with `SecretStore`
- Modify: WPF csproj keeps `System.Security.Cryptography.ProtectedData` only via Core's Windows branch (Core references the package; calls guarded by `OperatingSystem.IsWindows()`)

**Interfaces:**
- Produces: `public static class SecretStore`
  - `string Protect(string label, string plain)` → value stored in the keys file: Windows: base64 DPAPI blob (current format, unchanged); Linux: `"secret-tool:" + label` after `secret-tool store --label="Agent Orchestrator <label>" service y-lai-lab key <label>` (stdin = plain) succeeds, else `"file:" + label` after writing `<DataRoot>/secrets/<label>` with mode `0600` (`File.SetUnixFileMode`)
  - `string? Unprotect(string label, string stored)` — inverse; `null` when missing
  - `internal static Func<string[], string?, (int Exit, string Out)> RunTool` — swappable for tests
  - `void SelfTest()`

- [ ] **Step 1: Write `SecretStore.SelfTest()`** (Linux branches forced by an internal `windows:false` parameter, `RunTool` faked): `SecretStore_UsesSecretTool` (fake exit 0 → stored `"secret-tool:openrouter"`, `Unprotect` calls `lookup` and returns the fake output); `SecretStore_FallsBackToFile` (fake exit 1 → stored `"file:openrouter"`, file under a temp `DataRoot` holds the key, round-trips); on Windows the existing DPAPI round trip still holds.
- [ ] **Step 2: Build + self-test** → fails.
- [ ] **Step 3: Implement**; `ApiKeys` uses it; existing `ApiKeys.SelfTest` (legacy `sk-legacy` DPAPI case) runs only when `OperatingSystem.IsWindows()`.
- [ ] **Step 4: Build + self-test** → exit `0`.
- [ ] **Step 5: Commit** — `Core: API keys via Secret Service on Linux, 0600 file fallback; DPAPI unchanged on Windows`.

**Linux checklist:** save an OpenRouter key in the host; `secret-tool lookup service y-lai-lab key <label>` prints it; with KWallet closed, saving still works and `stat -c %a` on the fallback file shows `600`.

### Task 7: Portable system stats and process listing

**Files:**
- Move + modify: `SystemStats.cs` → Core (drop its `System.Windows` use; split readers)
- Move + modify: `LauncherLogic.cs` → Core; its one WPF method `IsInsideButton` moves to `MainWindow.xaml.cs`; the `ntdll`/`kernel32` process enumeration gets a POSIX branch
- Modify: `CoreSelfTest.cs`

**Interfaces:**
- Produces (in `SystemStats`):
  - `internal static (long TotalKb, long AvailableKb) ParseMeminfo(string text)` — `MemTotal`, `MemAvailable`
  - `internal static (long Idle, long Total) ParseProcStat(string firstLine)` — idle = idle + iowait, total = sum of the first 8 fields
  - Linux `ReadMachine()` reads `/proc/meminfo`, `/proc/stat`; `ReadGpu()` unchanged (`nvidia-smi` exists on Linux)
- Produces (in `LauncherLogic`): `internal static string? CommandLineOf(int pid)` — Windows: existing ntdll path; POSIX: `/proc/<pid>/cmdline` with NULs → spaces.

- [ ] **Step 1: Write self-tests** — `ParseMeminfo` on a 3-line sample (`MemTotal: 65536000 kB`, `MemFree: …`, `MemAvailable: 32768000 kB`) → `(65536000, 32768000)`; `ParseProcStat("cpu  10 0 5 80 5 0 0 0 0 0")` → `(85, 100)`; `CoreSelfTest_RunsOnPosixPaths`: `LauncherLogic.SelfTest()` cases that use `C:\`-style paths are wrapped in `if (OperatingSystem.IsWindows())`, and an equivalent `/m/Lead-27B.gguf` case runs on every OS.
- [ ] **Step 2: Build + self-test** → fails.
- [ ] **Step 3: Implement**; `CoreSelfTest.Run()` now also calls `LauncherLogic.SelfTest()` and `SystemStats` checks; remove the duplicate call from `App.xaml.cs`.
- [ ] **Step 4: Build both + self-test** → exit `0`.
- [ ] **Step 5: Commit** — `Core: SystemStats and LauncherLogic portable (/proc on Linux)`.

### Task 8: Linux runtime asset picking (llama.cpp, sd.cpp)

**Files:**
- Modify: `LauncherLogic.cs` `PickLlamaAssets` (~728), `ImageGen.cs` `PickAssets` (~650) — `ImageGen.cs` moves to Core in this task if it compiles there (else stays; the picker is a pure function either way)
- Modify: the download/unzip sites in `MainWindow.Runtime.cs` and `ImageGen.cs` to accept `.tar.gz`/`.zip` and `chmod +x` (`File.SetUnixFileMode`) the server binary on Linux

**Interfaces:**
- Produces: `PickLlamaAssets(string releaseJson, bool nvidia, string? nvidiaSmi = null, bool? windows = null)` and `ImageGen.PickAssets(string releaseJson, bool nvidia, bool? windows = null)` — on Linux: an asset matching `(?i)(ubuntu|linux).*x64.*cuda` when `nvidia`, else `(?i)(ubuntu|linux).*x64.*vulkan`, else `(?i)(ubuntu|linux).*x64` (CPU); **never** a `win` asset. `Flavour` is `"cuda"`, `"vulkan"` or `"cpu"`.

- [ ] **Step 1: Write self-tests** using the existing fixture style (`ImageGen.cs:1058` list): `PickLinux_NoCuda_TakesVulkan` (fixture with `sd-…-bin-Linux-Ubuntu-26.04-x86_64-vulkan.zip` and win zips, `nvidia:true, windows:false` → the Linux vulkan URL, flavour `vulkan`); `PickLinux_Cuda_WhenPresent` (add `…-Linux-…-x86_64-cuda12.zip` → that one); same two for a llama.cpp-shaped fixture (`llama-b…-bin-ubuntu-x64.zip`, `llama-b…-bin-ubuntu-vulkan-x64.zip`); Windows cases unchanged.
- [ ] **Step 2: Build + self-test** → fails.
- [ ] **Step 3: Implement** the `windows:false` branches and the archive/chmod handling.
- [ ] **Step 4: Build + self-test** → exit `0`.
- [ ] **Step 5: Commit** — `Runtimes: pick Linux llama.cpp/sd.cpp builds (CUDA, else Vulkan, else CPU)`.

**Linux checklist:** on the 5080, the picked llama-server starts and `nvidia-smi` shows it on the GPU; if the build is Vulkan, note tokens/s for the Part 2 decision on a local CUDA build.

### Task 9: Phone-app API seam out of `MainWindow`

**Files:**
- Create: `launcher/AgentOrchestrator.Core/WebApi.cs`, `launcher/AgentOrchestrator.Core/IAppHost.cs`, `launcher/AgentOrchestrator.Core/IUiDispatcher.cs`
- Modify: all 15 `MainWindow.Web*.cs` partials (`WebApp`, `WebBasalt`, `WebCode`, `WebImages`, `WebKnowledge`, `WebManage`, `WebModels`, `WebSearch`, `WebSettings`, `WebStrata`, `WebSystem`, `WebTools`, `WebUnload`, `WebVoice`; `WebExtrasSmoke` stays WPF-side) — routing and JSON shaping move to `WebApi`; what remains in `MainWindow` is the `IAppHost` implementation
- Test: `launcher/AgentOrchestrator.Core/WebApi.SelfTest` with a fake `IAppHost`; existing `--webapp-smoke` must still pass

**Interfaces:**
- Produces:
  - `public interface IUiDispatcher { Task<T> InvokeAsync<T>(Func<T> f); void Post(Action a); }` — WPF impl wraps `Dispatcher`; the host's impl runs inline on a single-threaded `SynchronizationContext`
  - `public interface IAppHost` — **exactly** the `MainWindow` members the `MainWindow.Web*.cs` partials read or call today, each re-typed with Core types only. Step 1 produces the list; group members by route family (conversations, send/stop, code/projects, images, voice, settings, workers/models, skills, terminal/browser).
  - `public sealed class WebApi(IAppHost host, IUiDispatcher ui)` with `Task<WebServer.Response> HandleAsync(WebServer.Request r)` — the function `WebServer` already calls as `api`
- Rule: a route whose logic needs a WPF control (e.g. browser screenshot from WebView2) goes through an `IAppHost` member that returns data, never a control.

- [ ] **Step 1: Inventory** — list every `MainWindow` member referenced from the `MainWindow.Web*.cs` files (Roslyn-free: grep identifiers, confirm by removing the partial modifier in a scratch build). Save as `docs/superpowers/plans/linux-webapi-host-members.md`; that list is `IAppHost`.
- [ ] **Step 2: Write `WebApi.SelfTest()`** with a fake host: `GET /api/hello` returns the host's name/version JSON; `GET /api/conversations` returns the fake's two conversations in order; an unknown `/api/x` → 404; a route the host reports unsupported (`IAppHost.Supports(route) == false`) → 501 `{"error":"not available on this PC yet"}`.
- [ ] **Step 3: Build + self-test** → fails.
- [ ] **Step 4: Move routing to `WebApi`**, implement `IAppHost`/`IUiDispatcher` in `MainWindow`, wire `WebServer` to `WebApi.HandleAsync`.
- [ ] **Step 5: Build + self-test** → `0`; run `--webapp-smoke` (behind other windows, per the repo's smoke convention) → passes as before.
- [ ] **Step 6: Commit** — `Core: phone-app API (WebApi) behind IAppHost; MainWindow implements it`.

### Task 10: Interim Linux host (`AgentOrchestrator.Host`)

**Files:**
- Create: `launcher/AgentOrchestrator.Host/AgentOrchestrator.Host.csproj` (`net8.0`, `OutputType Exe`, `AssemblyName y-lai-lab-host`, references Core)
- Create: `launcher/AgentOrchestrator.Host/Program.cs`, `launcher/AgentOrchestrator.Host/HeadlessHost.cs`
- Create: `publish-linux.sh` (repo root, beside `publish.ps1`) — `dotnet publish launcher/AgentOrchestrator.Host -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -o dist-linux` (AppImage packaging is Part 3, with the UI)
- Modify: `.gitattributes` — `dist-linux/*` via LFS like `dist/*.exe`

**Interfaces:**
- Consumes: `WebApi`, `IAppHost`, `IUiDispatcher`, `WebServer`, `Tailscale`, `PlatformPaths`, `CoreSelfTest`
- Produces: `y-lai-lab-host [--self-test] [--port N]` —
  - `--self-test`: `CoreSelfTest.Run()`; exit 0
  - default: start `WebServer` on `127.0.0.1:<port>` (default: the WPF app's phone-app port), run `tailscale serve` exactly as `MainWindow.WebApp.cs` does, print the tailnet URL; Ctrl+C/SIGTERM turns Serve off and exits
- `HeadlessHost : IAppHost` supports, in this task: hello, conversations list/read/delete, send/stop (runs `engine/orchestrator.py` the way `LauncherLogic` builds the engine command), settings read/write, local and remote model lists, PCs. Every other route — including Basalt, Strata (Windows binaries today) and Synced-build sync — : `Supports == false` (501, the phone app shows its existing error state). Each later feature is a Part 2 task.

- [ ] **Step 1: Write the failing check** — `dotnet run --project launcher/AgentOrchestrator.Host -- --self-test` → fails (project missing).
- [ ] **Step 2: Create the project and `Program.cs` with `--self-test`** → exit 0.
- [ ] **Step 3: Implement `HeadlessHost`** for the listed routes; add `HeadlessHost.SelfTest()` (temp `AGENT_ORCHESTRATOR_DATA` with one stored conversation: `/api/conversations` lists it; `/api/images/generate` → 501) to `CoreSelfTest`-style run in `--self-test`.
- [ ] **Step 4: Windows smoke** — `dotnet run --project launcher/AgentOrchestrator.Host -- --port 18765` with a scratch data root and the WPF app's `--webapp-dev` login rule; `curl http://127.0.0.1:18765/api/hello` (with the dev header) → JSON with the host name. Stop it by pid.
- [ ] **Step 5: `bash publish-linux.sh` under WSL or Git Bash with the .NET SDK** → `dist-linux/y-lai-lab-host` exists (cross-publish from Windows works for `linux-x64`).
- [ ] **Step 6: Commit** — `Host: interim Linux console host serving the phone app on the shared core`; then commit `dist-linux/` separately (`Publish the Linux host built from <sha>`).

**Linux checklist (end of Part 1):** on the Linux install: `./dist-linux/y-lai-lab-host --self-test` → exit 0; run it, open the tailnet URL on the phone, list chats, send a message to a local model (CUDA or Vulkan llama-server), Stop it, confirm no llama-server is left after quitting; an unsupported tab shows the phone app's error state, not a crash.

---

## Part 1b — Linux as the primary (next plan, written after Part 1 lands)

User goal (2026-12-04): the Linux install is the primary; Windows PCs connect in Synced/Remote mode. Builds on the
interim host, headless first (the desktop UI comes in Part 2):
- The host runs the share listener (`ImageShare`, already in Core) with `/share/sync` + `SyncStore` as master,
  `/share/load` model sharing (llama-server on Linux), image sharing (sd.cpp on Linux), `/share/strata` and the Basalt
  proxy (Linux builds of both), and the Remote-mode routes (chats, files, commands run on the Linux primary).
- Cross-OS audit of synced records: anything keyed by a full file path becomes OS-neutral; Windows-only settings are
  carried, not applied. Test pair: the Linux primary + one Windows PC in Synced mode, then Remote mode.
- Send/stop stops being a second copy: the desktop chat flow (RunTurn/StartTurn/FinishChatTurn) moves into Core, since
  Remote mode needs the full flow (queue, attachments, effort) on the primary.

## Part 2+ (separate plans, not in scope here)

- **Planned for Part 2 (2026-12-04):** Basalt and Strata on Linux. Both publish Linux x64 builds (Basalt's docs: "Linux x64 is where the engine is tested and benchmarked"; its Linux archives need glibc 2.38+, or its CUDA 13 container); Strata's CLI documents Linux paths (`~/.local/share/strata`). The app drives their Linux builds the same way it drives the Windows ones; Synced build: the Linux install as a sync device (`/share/sync`); in-app updater for the AppImage.

- **Part 2 — Avalonia UI, core pages** (spec milestone 4): chat, code/project runs, workers/models, settings, Model Hub, tray; each page moves its `MainWindow.*` logic into Core behind `IAppHost`-style seams first (feature by feature), then gets an Avalonia view. Written after the Part 1 Linux checklist has run, using what it showed (Vulkan vs CUDA, KDE tray behaviour).
- **Part 3 — Avalonia UI, the rest + AppImage** (milestone 5–6): images, voice/TTS/Chatterbox (CUDA EP), audio over PipeWire, browser pane/terminal (WebKitGTK, lazy), editor (AvaloniaEdit), computer use and push-to-talk via portals, AppImage, README Linux section.
