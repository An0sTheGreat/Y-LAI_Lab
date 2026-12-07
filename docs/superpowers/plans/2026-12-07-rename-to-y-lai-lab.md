# Rename to Y-LAI Lab Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Everything a user sees, the exe and the data folder say Y-LAI Lab, and existing installs move over by themselves.

**Architecture:** A small pure `AppRename` class in the launcher decides forwarding (old exe → new sibling) and the data
folder, and does the one-time move + junction at startup, before anything reads `DataRoot`. The exe name comes from the
csproj; publish writes the build under both names during the transition. The rest is a text sweep.

**Tech Stack:** WPF .NET 8 (launcher), Python 3 (engine, MCP server), PowerShell (publish).

**Spec:** `docs/superpowers/specs/2026-12-07-rename-to-y-lai-lab-design.md`

## Global Constraints

- New name, exactly: `Y-LAI Lab`. Exe `Y-LAI Lab.exe`; data folder `%APPDATA%\Y-LAI Lab`; Run value `Y-LAI Lab`; Pictures folder `Pictures\Y-LAI Lab`.
- Old name, exactly: `Agent Orchestrator` (exe `Agent Orchestrator.exe`, data `%APPDATA%\Agent Orchestrator`).
- Internals keep the old name: C# namespace, `launcher/AgentOrchestrator` folder, csproj file name, `AGENT_ORCHESTRATOR_*` and `AO_*` env vars, temp prefixes, `@@AO`, `.agent-orchestrator` project folders, sandbox profile prefix, user-agent strings, the MCP server id `agent-orchestrator-images`.
- `AGENT_ORCHESTRATOR_DATA`, when set, wins and no migration runs (tests and smokes rely on it).
- Never move data partly: a failed move leaves the old folder in use for that run.
- Tests: narrowest check per task (owner's rule); no full suites. Builds at below-normal priority. Smokes behind the owner's windows.
- Commit straight to master with `git commit -F <file> -- <own paths>`; other sessions share this checkout.
- Do not mention any NSFW LoRA in docs.

## Review Focus

1. A second copy of the app is running (old exe) when the new one starts: the move fails; the new copy must run on the old folder, not an empty new one. (Task 1 test `DataRoot` with only old present.)
2. The old path is already a junction (second start after migrating): no second move, no error. (Task 1 test.)
3. The updater on an un-updated PC restarts `dist\Agent Orchestrator.exe` after the pull: it must forward to `Y-LAI Lab.exe` with the same arguments (`--tray`, `--update-failed <file>`). (Task 1 test on `ForwardTarget`, Task 3 publish writes both files.)
4. Start with Windows was off: startup must not turn it on while removing the old value. (Task 2 smoke.)
5. A PC that hasn't migrated yet runs the images MCP server or /image skill: it must still find keys/port in the old folder. (Task 4 fallback.)

---

### Task 1: Forwarding and the data folder (launcher)

**Files:**
- Create: `launcher/AgentOrchestrator/AppRename.cs`
- Modify: `launcher/AgentOrchestrator/Models.cs:446-449` (`DataRoot`), `launcher/AgentOrchestrator/App.xaml.cs` (`OnStartup`, self-test list)

**Interfaces:**
- Produces: `static class AppRename` with
  - `const string NewName = "Y-LAI Lab", OldName = "Agent Orchestrator";`
  - `static string? ForwardTarget(string exePath, Func<string, bool> exists)` — the sibling `Y-LAI Lab.exe` when `exePath`'s file name is `Agent Orchestrator.exe` (case-insensitive) and the sibling exists; else null.
  - `static string DataFolder(string appData, string? overrideDir, Func<string, bool> exists)` — `overrideDir` if non-empty; else `<appData>\Y-LAI Lab` if it exists; else `<appData>\Agent Orchestrator` if it exists; else `<appData>\Y-LAI Lab`.
  - `static void Migrate(string appData, string? overrideDir)` — when no override, new folder missing and old folder exists and is not a reparse point: `Directory.Move(old, new)`, then create a junction at old pointing to new (`cmd /c mklink /J "<old>" "<new>"`, hidden, waited). Any exception: log it (the app's existing log helper if reachable, else Debug) and return; never throws.
  - `static void SelfTest()`.
- `Models.DataRoot` becomes `AppRename.DataFolder(GetFolderPath(ApplicationData), Environment.GetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA"), Directory.Exists)`.

- [ ] **Step 1: Write `AppRename.SelfTest()`** with these checks (fake `exists` sets):
  - `ForwardTarget(@"C:\a\dist\Agent Orchestrator.exe", {C:\a\dist\Y-LAI Lab.exe})` == `@"C:\a\dist\Y-LAI Lab.exe"`
  - `ForwardTarget(@"C:\a\dist\agent orchestrator.EXE", same)` forwards (case-insensitive)
  - `ForwardTarget(@"C:\a\dist\Y-LAI Lab.exe", same)` == null; `ForwardTarget(@"C:\a\dist\Agent Orchestrator.exe", {})` == null
  - `DataFolder(@"C:\R", @"D:\x", {})` == `@"D:\x"`; `DataFolder(@"C:\R", null, {C:\R\Agent Orchestrator})` == `@"C:\R\Agent Orchestrator"`;
    `DataFolder(@"C:\R", "", {C:\R\Agent Orchestrator, C:\R\Y-LAI Lab})` == `@"C:\R\Y-LAI Lab"`; `DataFolder(@"C:\R", null, {})` == `@"C:\R\Y-LAI Lab"`
  - `Migrate` on a real temp folder: old holds `a.txt` → after, `<tmp>\Y-LAI Lab\a.txt` exists, `<tmp>\Agent Orchestrator` is a reparse point and `<tmp>\Agent Orchestrator\a.txt` reads the same text; a second `Migrate` changes nothing and does not throw; with an override set nothing moves.
  Throw `InvalidOperationException("AppRename …")` on failure, as the other self-tests do. Add `AppRename.SelfTest();` to the `--self-test` list in `App.xaml.cs`.
- [ ] **Step 2: Build and run `--self-test`; expect it to fail to compile or fail `AppRename`** (class not written yet).
- [ ] **Step 3: Implement `AppRename`** per the interface, and wire `OnStartup`: first thing, `ForwardTarget(Environment.ProcessPath, File.Exists)` → when non-null, `Process.Start` it with the same `e.Args` (ArgumentList, not a joined string) and `Shutdown()`/return. Then, on the normal start path only (not `--quit`, `--self-test`, any `--*-smoke`, `--screenshots`), before anything touches `DataRoot`, `AppRename.Migrate(appData, override)`. A self-test or smoke run from Claude's shell must never move the owner's data (the shell's `%APPDATA%` is virtualised). Switch `Models.DataRoot` as above.
- [ ] **Step 4: Build and run `--self-test`.** Expect `selftest=ok` (the repo's `b.sh`-style build: `dotnet build -c Release` at BelowNormal, then `"<bin>\Y-LAI Lab.exe" --self-test` once Task 3 renames the assembly; until then the old exe name).
- [ ] **Step 5: Commit** `AppRename.cs`, `Models.cs`, `App.xaml.cs`: "Rename: forward the old exe to Y-LAI Lab.exe and move the data folder once (junction at the old path)".

### Task 2: Start with Windows

**Files:** Modify `launcher/AgentOrchestrator/MainWindow.Tray.cs:102-110` and its `--ui-smoke` block (~:160-180).

**Interfaces:** Consumes `AppRename.NewName`, `AppRename.OldName`.

- [ ] **Step 1: Extend the Tray UI-smoke check:** write the legacy value `"Agent Orchestrator" = "\"C:\old\Agent Orchestrator.exe\" --tray"` under `_runKey`, call the new `MigrateRunValue()`, expect the legacy value gone and `"Y-LAI Lab" == $"\"{Environment.ProcessPath}\" --tray"`. Then with no legacy value and Start with Windows off, `MigrateRunValue()` leaves no `"Y-LAI Lab"` value.
- [ ] **Step 2: Run the UI smoke (behind windows); expect it to fail** at the new check.
- [ ] **Step 3: Implement:** `RunValue = AppRename.NewName`; `internal void MigrateRunValue()` — if the legacy value exists, delete it and write the new value with this exe's path; otherwise do nothing. Call it once at startup after the window's init.
- [ ] **Step 4: Run the UI smoke; expect the Start with Windows checks to pass** ("handle is invalid" from CopyFromScreen is environmental).
- [ ] **Step 5: Commit** `MainWindow.Tray.cs`: "Rename: Start with Windows moves to the Y-LAI Lab Run value".

### Task 3: The exe name and publish

**Files:** Modify `launcher/AgentOrchestrator/AgentOrchestrator.csproj:10` (`AssemblyName` → `Y-LAI Lab`), `publish.ps1`.

- [ ] **Step 1: Change `AssemblyName`.** Build; expect `bin\...\Y-LAI Lab.exe`. Grep the launcher for hard-coded `"Agent Orchestrator.exe"` / `Get-Process 'Agent Orchestrator'` uses that look for the app's own exe (not the Computer self-test's sample path) and switch them to the new name or `Environment.ProcessPath`.
- [ ] **Step 2: `publish.ps1`:** refuse while a process named `Y-LAI Lab` or `Agent Orchestrator` runs (message: "Close Y-LAI Lab first…"). After `dotnet publish` succeeds, `Copy-Item "$dist\Y-LAI Lab.exe" "$dist\Agent Orchestrator.exe" -Force` with the comment `# ponytail: the old name stays for the transition (old copies' updater restarts it; it forwards to Y-LAI Lab.exe). Drop it once every PC has updated.`
- [ ] **Step 3: Verify:** build + `--self-test` ok on `Y-LAI Lab.exe`; manual forward check: copy the built exe beside itself as `Agent Orchestrator.exe` in a scratch folder, run it with `--self-test`, expect it to exit and the `Y-LAI Lab.exe` process to run the self-test (exit 0). Do not run publish.ps1 here.
- [ ] **Step 4: Commit** csproj, publish.ps1 and any switched references: "Rename: the exe is Y-LAI Lab.exe; publish keeps the old name for the transition".

### Task 4: Visible text, engine, MCP, web and docs

**Files:** the visible-text sites the recon found, including `MainWindow.xaml:7,2146,2407`, `App.xaml.cs:274`, `MainWindow.Tray.cs:25,27,77`, `MainWindow.Notify.cs:38`, `MainWindow.Share.cs:508,568`, `MainWindow.HubInstalled.cs:474,508`, `LocalApi.cs:183`, `MainWindow.Code.cs:171,818`, `web/index.html:11,526`, `web/manifest.webmanifest:2`, `web/signedout.html:7,13`, `MainWindow.WebApp.cs:1652`, `engine/orchestrator.py:7217` + `tests/test_orchestrator.py:3781,5983`, `engine/sandbox.py:655` (default data folder), `prompts/*` where they name the app to the model, `mcp/ao_images.py` (text, `OUT` Pictures folder, `DATA` default), `mcp/README.md`, `README.md` (the "formerly" note), `docs/reference.md`, `docs/phone-app.md`, `.github/ISSUE_TEMPLATE/bug_report.yml:37`, `.github/ISSUE_TEMPLATE/config.yml:4` (repo URL → `An0sTheGreat/Y-LAI_Lab`).

- [ ] **Step 1: Engine test first:** update the two assertions (`tests/test_orchestrator.py:3781,5983`) to "overlaps the Y-LAI Lab folder"; run them; expect FAIL.
- [ ] **Step 2: Change the engine message**; run the two tests; expect PASS.
- [ ] **Step 3: `sandbox.py` and `mcp/ao_images.py` data default:** `override or (new if new exists else old if old exists else new)` with the same names as Task 1. `OUT` default `Pictures\Y-LAI Lab`. Keep `serverInfo.name` "agent-orchestrator-images". Check: `python -I -c "import sys; sys.path.insert(0,'mcp'); import ao_images; print(ao_images.DATA)"` prints an existing folder.
- [ ] **Step 4: Sweep the visible strings** listed above and any other user-visible "Agent Orchestrator" / "AO" in launcher and web text (`git grep -n "Agent Orchestrator" -- launcher/AgentOrchestrator web prompts`), leaving internals per Global Constraints. Docs: say Y-LAI Lab; mention the old exe and data folder only where a user needs them (the README note: the old `Agent Orchestrator.exe` still opens the app, the data now lives in `%APPDATA%\Y-LAI Lab`).
- [ ] **Step 5: Verify:** build + `--self-test`; the web app smoke if one covers `index.html` (`--webapp-smoke`, behind windows); `git grep -n "Agent Orchestrator" -- launcher/AgentOrchestrator/*.xaml launcher/AgentOrchestrator/web` shows nothing user-visible left.
- [ ] **Step 6: Commit** the touched files: "Rename: Y-LAI Lab in the app, phone app, engine messages, MCP server and docs".

### Task 5: Publish and check the migration (orchestrator, with the owner)

- [ ] Add the CHANGELOG section for HEAD (the app is now Y-LAI Lab; data moved; old exe still opens it; Strata, Basalt and own-PC models get memory — from 118c0d1).
- [ ] Ask the owner before closing; quit the running copy with its own exe's `--quit` via WMI; run `publish.ps1`; check `dist\Y-LAI Lab.exe` ProductVersion `1.1.0+<sha>` and that `dist\Agent Orchestrator.exe` matches it.
- [ ] Commit CHANGELOG and both exes: "Publish the launcher built from <sha>"; push.
- [ ] Relaunch `dist\Y-LAI Lab.exe --tray` via WMI (non-sandboxed). Through a WMI-created process write to a file on Y:: whether `%APPDATA%\Y-LAI Lab` exists, whether `%APPDATA%\Agent Orchestrator` is a junction to it, the Run key values, the running process path. Expect: new folder present, old a junction, only `Y-LAI Lab` in Run (if it was on), process `dist\Y-LAI Lab.exe`.
- [ ] Run the /image skill's `--models` once; expect a model list (it reads the old path through the junction).
