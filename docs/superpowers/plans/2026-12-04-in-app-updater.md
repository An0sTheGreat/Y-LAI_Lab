# In-app updater Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The published app notices a newer publish on `origin/master`, shows an accent update icon left of the call button, lists what changed in a centred window, and on Update closes, pulls and restarts in the tray.

**Architecture:** `Updater.cs` holds pure logic (stamp parsing, which publish commits are newer, CHANGELOG sections, the helper script text) plus a small git runner. `MainWindow.Update.cs` runs the check at start and every 4 hours, shows the icon and the window, and starts a hidden PowerShell helper that waits for the app to exit, runs `git pull --ff-only`, and relaunches. `publish.ps1` stamps the source commit and refuses to publish without a CHANGELOG section for it.

**Tech Stack:** WPF .NET 8 (launcher/AgentOrchestrator), git CLI, Windows PowerShell 5.1 for the helper.

**Spec:** docs/superpowers/specs/2026-12-04-in-app-updater-design.md

## Global Constraints

- Source is git, not GitHub releases: `git fetch` then publish commits on `origin/master` newer than the stamped one.
- A publish commit's subject is exactly `Publish the launcher built from <sha>`; `<sha>` (the built-from commit) is the version.
- The exe's stamp is the commit it was built from (the same `<sha>`), read from `AssemblyInformationalVersion` (`1.1.0+<40-hex sha>`).
- `CHANGELOG.md` at the repo root: newest section first, heading `## <first 7 of sha> — yyyy-MM-dd`, then short plain-language bullets.
- Window: centred on the app (DialogShell), one section per missed version, newest first; buttons **Update** and **Cancel**. Cancel changes nothing.
- Update: if a reply or task is running, ask first. Then close the app, helper waits for exit, `git pull --ff-only`, relaunch with `--tray`. On failure the app restarts (not in the tray) and shows why.
- Only the published app updates: the check runs only when the exe's folder is `<repo root>\dist`. Never in smokes, self-test, screenshots or dev modes.
- Builds and tests run at BelowNormal priority without the shared compiler (see the build command in Task 1).
- No new NuGet packages.

## Review Focus

1. Offline or no git on PATH: the check fails quietly, no icon, no error toast. (Task 2: `CheckAsync` returns null when the runner fails.)
2. A running build whose stamp is not on `origin/master` (local unpushed build): no icon. (Task 1 test `NewerVersions` with an unknown stamp → empty.)
3. A missed version with no CHANGELOG section: its section still shows, with "No notes for this version." (Task 1 test.)
4. Repo path with spaces or an apostrophe (`Y:\Programs\Agent Setup`, `C:\Users\O'Neil`): helper script still quotes correctly. (Task 1 test on `HelperScript`, Task 2 live check.)
5. Pull fails (local changes conflict): the app comes back visible with the git message, not silently in the tray. (Task 2 live check, failing case.)

---

### Task 1: Updater logic, stamp and changelog

**Files:**
- Create: `launcher/AgentOrchestrator/Updater.cs`
- Create: `CHANGELOG.md` (repo root)
- Modify: `publish.ps1`
- Modify: `launcher/AgentOrchestrator/App.xaml.cs` (register `Updater.SelfTest();` in the `--self-test` list)

**Interfaces:**
- Produces (all `internal static` in `internal static class Updater`):
  - `record UpdateVersion(string PublishSha, string BuiltFrom, string Date)` (nested or top-level in Updater.cs)
  - `string? Stamp(string informationalVersion)` — the 40-hex sha after `+`, lowercased; null when absent or not 40 hex.
  - `List<UpdateVersion> NewerVersions(string logOutput, string stamp)` — `logOutput` is `git log` output with one commit per line, fields joined by `\x1f`: `%H`, `%s`, `%cs`, newest first. Keeps lines whose subject is `Publish the launcher built from <sha>` and whose `<sha>` ≠ `stamp` (case-insensitive); keeps the log's order.
  - `List<(UpdateVersion Version, string Notes)> Sections(string changelog, IReadOnlyList<UpdateVersion> versions)` — for each version (same order), the text under the `## ` heading whose first token equals `BuiltFrom[..7]`, trimmed, up to the next `## `; `"No notes for this version."` when none.
  - `string HelperScript(int pid, string repo, string exe, string failFile)` — Windows PowerShell text: wait for `pid` to exit (up to 60 s, no error if already gone), `git -C <repo> pull --ff-only origin master 2>&1`, on exit 0 `Start-Process <exe> -ArgumentList '--tray'`, otherwise write the git output to `failFile` (UTF-8) and `Start-Process <exe> -ArgumentList '--update-failed', <failFile quoted>`. Every path embedded as a single-quoted literal with `'` doubled.
  - `Task<(int Code, string Output)> Git(string repo, string args, int timeoutMs = 60000)` — runs `git -C "<repo>" <args>`, no window, removes every `GIT_*` variable from the child environment; on start failure or timeout returns `(-1, message)` and kills the child on timeout.
  - `void SelfTest()` — throws `InvalidOperationException("Updater self-test failed: ...")` on any failed check.

- [ ] **Step 1: Write the self-test** in `Updater.SelfTest()` with these checks:

```csharp
var a = new string('a', 40); var b = new string('b', 40); var c = new string('c', 40);
Check(Stamp("1.1.0+" + a.ToUpperInvariant()) == a, "stamp");
Check(Stamp("1.1.0") is null && Stamp("1.1.0+abc") is null, "no stamp");
var log = string.Join("\n",
    $"p3\x1fPublish the launcher built from {c}\x1f2026-12-06",
    $"x1\x1fSynced build 4: something\x1f2026-12-06",
    $"p2\x1fPublish the launcher built from {b}\x1f2026-12-05",
    $"p1\x1fPublish the launcher built from {a}\x1f2026-12-04");
var newer = NewerVersions(log, a);
Check(newer.Select(v => v.BuiltFrom).SequenceEqual([c, b]) && newer[0].PublishSha == "p3" && newer[0].Date == "2026-12-06", "newer");
Check(NewerVersions("", a).Count == 0, "empty log");
var md = $"# Changelog\n\n## {c[..7]} — 2026-12-06\n- Third\n\n## {a[..7]} — 2026-12-04\n- First\n";
var s = Sections(md, newer);
Check(s[0].Notes == "- Third" && s[1].Notes == "No notes for this version.", "sections");
var script = HelperScript(42, @"C:\Users\O'Neil\Agent Setup", @"C:\Users\O'Neil\Agent Setup\dist\Agent Orchestrator.exe", @"C:\T\fail.txt");
Check(script.Contains(@"'C:\Users\O''Neil\Agent Setup'") && script.Contains("--ff-only") && script.Contains("'--tray'") && script.Contains("42"), "helper script");
```
(`Check(bool, string)` is a local function that throws with the label.)

- [ ] **Step 2: Build and run the self-test; expect it to fail to compile** (Updater members missing).

Build: `powershell -NoProfile -Command "$p=Start-Process -FilePath dotnet -ArgumentList 'build launcher/AgentOrchestrator/AgentOrchestrator.csproj -p:UseSharedCompilation=false -v:q -nologo -clp:ErrorsOnly' -NoNewWindow -PassThru; $h=$p.Handle; $p.PriorityClass='BelowNormal'; $p.WaitForExit(); exit $p.ExitCode"`

- [ ] **Step 3: Implement the Interfaces above in `Updater.cs`.**

- [ ] **Step 4: Build, then run** `"launcher/AgentOrchestrator/bin/Debug/net8.0-windows10.0.17763.0/Agent Orchestrator.exe" --self-test`. Expected: exit 0.

- [ ] **Step 5: Stamp and CHANGELOG in `publish.ps1`.** Before `dotnet publish`: `$sha = (git -C $PSScriptRoot rev-parse HEAD).Trim()`; refuse (`Write-Error "CHANGELOG.md has no section for $($sha.Substring(0,7)): add one first."; exit 1`) unless `CHANGELOG.md` has a line starting `## $($sha.Substring(0,7))`. Pass `-p:SourceRevisionId=$sha` to `dotnet publish`. Create `CHANGELOG.md` with a `# Changelog` heading and one line explaining the format (no version sections yet: the first one is written at the next publish).

- [ ] **Step 6: Check the stamp lands.** Run `dotnet build ... -p:SourceRevisionId=<HEAD sha>` (same low-priority wrapper) and read the attribute: `powershell -NoProfile -Command "(Get-Item 'launcher/AgentOrchestrator/bin/Debug/net8.0-windows10.0.17763.0/Agent Orchestrator.dll').VersionInfo.ProductVersion"`. Expected: `1.1.0+<HEAD sha>` (only once; if the SDK already appends one, keep the default and drop the explicit property).

- [ ] **Step 7: Commit** `Updater.cs`, `App.xaml.cs`, `publish.ps1`, `CHANGELOG.md` with `git commit -F <msg file> -- <paths>`.

---

### Task 2: Check, icon, window and update flow

**Files:**
- Create: `launcher/AgentOrchestrator/MainWindow.Update.cs`
- Modify: `launcher/AgentOrchestrator/MainWindow.xaml` (call row, ~line 1362: column 0)
- Modify: `launcher/AgentOrchestrator/App.xaml.cs` (`--update-failed <file>`, `--updater-check`, `NoUpdateCheck` in test modes)

**Interfaces:**
- Consumes: everything Task 1 produces.
- Produces:
  - `internal static bool NoUpdateCheck` on MainWindow (set true in every smoke, `--screenshots`, `--webapp-dev`, `--image-share-loopback`, `--image-chat-live`, next to `NoFeedSchedule = true`).
  - `internal string? UpdateFailedFile` on MainWindow, set by App before `Show()` from `--update-failed <file>`.
  - `private async Task<List<UpdateVersion>?> CheckForUpdateAsync()` — null when not the published app, git fails, or the stamp is missing.
  - `private void InitUpdates()` — called once from the normal startup path (after `InitTray`).

- [ ] **Step 1: XAML.** Wrap `CallMicModeButton` in a `StackPanel Grid.Column="0" Orientation="Horizontal" HorizontalAlignment="Right"` and put before it `UpdateButton`: `GhostButton` style, 32×32, `Margin="0,0,8,0"`, `Visibility="Collapsed"`, `ToolTip="Update available"`, `AutomationProperties.Name="Update available"`, `Click="UpdateButton_Click"`, glyph `&#xE896;` in `RailGlyph` style, FontSize 14, `Foreground="{DynamicResource Accent}"`. Move `HorizontalAlignment`/`Grid.Column` off the mic button onto the panel.

- [ ] **Step 2: Check.** In `MainWindow.Update.cs`: repo = parent of the exe's folder, only when that folder's name is `dist` (case-insensitive) and `git rev-parse --show-toplevel` from it returns that parent; stamp = `Updater.Stamp(InformationalVersion of the entry assembly)`. Then `fetch --quiet origin master`, then `log <stamp>..origin/master --format=%H%x1f%s%x1f%cs`, then `NewerVersions`. Any non-zero git code → null. `InitUpdates` runs the check 30 s after start and every 4 hours (DispatcherTimer), off the UI thread, and sets `UpdateButton.Visibility` to Visible when the list is non-empty, Collapsed otherwise. Does nothing when `NoUpdateCheck`.

- [ ] **Step 3: Window.** `UpdateButton_Click`: re-read `git show origin/master:CHANGELOG.md` (empty string on failure), build `Updater.Sections`, and open `new DialogShell(this, "Update available", body)`: per section a bold `<sha7> · <date>` line, then the notes in a wrapping TextBlock; the list in a ScrollViewer `MaxHeight=420`, `MinWidth=460`; then right-aligned **Cancel** and **Update** (accent, default). Cancel closes the dialog.

- [ ] **Step 4: Update.** If `_chatBusy || _process is not null || ImageBusy`, ask with `Choose("Update now?", "A reply or task is still running. Updating closes the app and stops it.", ("Update", "update"), ("Cancel", ""))`; anything but `"update"` stops. Then write `Updater.HelperScript(Environment.ProcessId, repo, Environment.ProcessPath!, %TEMP%\AgentOrchestrator-update-failed.txt)` and start `powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand <base64 UTF-16LE>` with `CreateNoWindow = true`, then call `Quit()` (the tray's quit path). If the helper fails to start, toast "Couldn't start the update: <message>" and stay open.

- [ ] **Step 5: Failed restart.** App: `--update-failed <file>` → `main.UpdateFailedFile = file` (normal startup, not hidden in the tray even if `--tray` is also present). After the window shows, read the file (ignore a missing one), delete it, and open a DialogShell "Update didn't finish" with the text: "The app restarted on the version it had. Git said:" and the git output in a monospace, selectable TextBox (read-only, max 12 lines, scrolls).

- [ ] **Step 6: Live check of the helper — `--updater-check`.** App: `--updater-check` makes a temp folder, runs `git init --bare origin`, clones it to `work` and `behind`, commits one file in `work` and pushes, clones/pulls so `behind` is one commit back, writes a `fake.cmd` in `behind` that creates `ran.txt` holding its arguments, then runs `HelperScript(<pid of an exited process, e.g. a finished cmd /c exit>, behind, fake.cmd, fail.txt)` through the same EncodedCommand launch and waits up to 60 s for `ran.txt`. Pass: `behind` has the new commit and `ran.txt` contains `--tray`. Then makes `behind` conflict (edit the file uncommitted, push another change from `work`), runs again: pass when `ran.txt` contains `--update-failed` and `fail.txt` is non-empty. Prints `updater-check: ok` and exits 0, otherwise prints the failing step and exits 1. Strips `GIT_*` from child environments, deletes the temp folder at the end.

Run: `"launcher/AgentOrchestrator/bin/Debug/net8.0-windows10.0.17763.0/Agent Orchestrator.exe" --updater-check`. Expected: `updater-check: ok`, exit 0.

- [ ] **Step 7: Build, self-test, `--updater-check`, and `--ui-smoke`** (behind windows, low priority). All exit 0.

- [ ] **Step 8: Commit** the three files.

**Manual gates (reviewer / the owner):** the icon sits left of the call button in the accent colour only when an update exists; the window is centred on the app and lists missed versions newest first; Cancel changes nothing; a real update on a second PC restarts in the tray.
