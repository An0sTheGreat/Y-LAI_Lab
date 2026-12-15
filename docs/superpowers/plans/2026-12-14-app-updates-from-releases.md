# App updates from GitHub Releases Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Each publish uploads the exe to a GitHub pre-release instead of Git LFS, and the in-app updater downloads it from there.

**Architecture:** `Updater.cs` gains pure helpers (release repo from the origin URL, asset URL, stamp check, download) and a helper
script that verifies the downloaded file by hash, moves the checkout to the downloaded publish's commit, then swaps the exe.
`MainWindow.Update.cs` downloads before closing. `publish.ps1` creates the `app-<sha7>` pre-release. The exe in git stays frozen.

**Tech Stack:** .NET 8 WPF (C#), Windows PowerShell 5.1 helper script, git, `gh` CLI (publish side only).

**Spec:** `docs/superpowers/specs/2026-12-14-app-updates-from-releases-design.md`

## Global Constraints

- Tag `app-<sha7>` (the built-from commit's first 7 characters), pre-release, not latest, title `Y-LAI Lab app <sha7>`, one asset
  named `Y-LAI-Lab.exe`, notes = that version's CHANGELOG section.
- Download URL: `https://github.com/<owner>/<repo>/releases/download/app-<sha7>/Y-LAI-Lab.exe`; `<owner>/<repo>` from
  `git remote get-url origin`; no sign-in.
- Downloaded to `dist\Y-LAI Lab.exe.new`; the helper always swaps and restarts `dist\Y-LAI Lab.exe`; copies over
  `dist\Agent Orchestrator.exe` only if it exists.
- The checkout moves to the downloaded publish commit (`git fetch origin master`, `git merge --ff-only <PublishSha>`), not the
  tip; a checkout already containing it counts as success.
- No commit touches `dist/Y-LAI Lab.exe` again; skip-worktree is set on it by the helper's swap and by `publish.ps1`.
- No new NuGet packages. Repo is public: no personal info in code, comments or docs ("the owner").
- Build: `dotnet build "Y:\Programs\Agent Setup\launcher\AgentOrchestrator\AgentOrchestrator.csproj" -c Release` (name the
  csproj: a stale `*_wpftmp.csproj` sits beside it). Run tests hidden at BelowNormal:
  `$p = Start-Process "<bin>\Y-LAI Lab.exe" -ArgumentList '--self-test' -WindowStyle Hidden -PassThru; $null = $p.Handle; $p.WaitForExit(); $p.ExitCode`
  (same for `--updater-check`), where `<bin>` = `launcher\AgentOrchestrator\bin\Release\net8.0-windows10.0.17763.0`. 0 = pass.
- Commits: message in a file, `git commit -F <file> -- <paths>`, ending `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
  Never stage `evals/deepeval/bench.py`, `launcher/AgentOrchestrator/Tandem.cs`, the `docs/concepts/desktop` deletions, or
  untracked files you didn't create. Never `--no-verify`.

## Review Focus

1. A download cut off or a wrong file (proxy page, older build): the stamp check rejects it, `.new` is deleted, the app stays
   open with the reason (Task 1 self-test: wrong stamp, 404).
2. The release not uploaded yet (404) when another PC checks: a plain "not available yet" reason, nothing changed (Task 1).
3. A checkout already at or past the publish commit (the owner's own): the merge step succeeds without changes (Task 2 smoke).
4. A leftover `.new` from a close the user cancelled: the helper only swaps a file whose SHA-256 matches what the app verified
   (Task 2 smoke: wrong hash → `--update-failed`, no merge).
5. The exe still locked a moment after exit (antivirus): the move retries, and a final failure restarts the old exe with
   `--update-failed` (manual review of the script; Task 2 self-test checks the retry loop is present).

---

### Task 1: Updater helpers and download

**Files:**
- Modify: `launcher/AgentOrchestrator/Updater.cs`

**Interfaces:**
- Produces:
  - `internal const string AssetName = "Y-LAI-Lab.exe";`
  - `internal static string? ReleaseRepo(string originUrl)`: `"owner/repo"` for `https://github.com/o/r`, `https://github.com/o/r.git`,
    `git@github.com:o/r.git`, `ssh://git@github.com/o/r.git` (trailing whitespace/newline allowed); null otherwise.
  - `internal static string AssetUrl(string repo, string sha7)` → `https://github.com/{repo}/releases/download/app-{sha7}/Y-LAI-Lab.exe`
  - `internal static bool StampMatches(string? productVersion, string sha7)`: `Stamp(productVersion)` starts with `sha7`
    (ignore case) and `sha7.Length >= 7`.
  - `internal static async Task<(string? Hash, string? Error)> DownloadExeAsync(HttpClient http, string url, string target, string sha7, CancellationToken token)`:
    deletes `target`, streams the body to it, then checks `StampMatches(FileVersionInfo.GetVersionInfo(target).ProductVersion, sha7)`.
    Success → (uppercase hex SHA-256 of the file, null). Any failure → deletes `target`, returns (null, reason): 404 →
    `"This version's download isn't on GitHub yet. Try again in a few minutes."`; other HTTP status → `"GitHub answered <code>."`;
    `HttpRequestException`/`IOException`/timeout → the exception message; stamp mismatch → `"The downloaded file isn't version <sha7>."`.

- [ ] **Step 1: Add self-test checks to `Updater.SelfTest`** (before the new code exists, so the build fails):

```csharp
Check(ReleaseRepo("https://github.com/o/r\n") == "o/r" && ReleaseRepo("https://github.com/o/r.git") == "o/r" &&
      ReleaseRepo("git@github.com:o/r.git") == "o/r" && ReleaseRepo("ssh://git@github.com/o/r.git") == "o/r", "release repo");
Check(ReleaseRepo("https://gitlab.com/o/r.git") is null && ReleaseRepo("") is null, "not a GitHub remote");
Check(AssetUrl("o/r", "abc1234") == "https://github.com/o/r/releases/download/app-abc1234/Y-LAI-Lab.exe", "asset url");
Check(StampMatches("1.0.0+" + a, a[..7]) && StampMatches("1.0.0+" + a.ToUpperInvariant(), a[..7]), "stamp matches");
Check(!StampMatches("1.0.0+" + b, a[..7]) && !StampMatches("1.0.0", a[..7]) && !StampMatches(null, a[..7]) && !StampMatches("1.0.0+" + a, "aaa"), "stamp rejects");
```

  and a download check with a stub `HttpMessageHandler` (a private nested class in `Updater`, returning a given status and the
  running exe's bytes as a stream), target in `Path.GetTempPath()`:
  - 404 → `Error` contains `"isn't on GitHub yet"`, target doesn't exist.
  - 200 with `Environment.ProcessPath` bytes and `sha7` = the first 7 of `Stamp(<running exe's ProductVersion>)` → `Hash` equals
    `Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Environment.ProcessPath!)))`, target exists; delete it after.
  - 200 with the same bytes and `sha7 = "0000000"` → `Error` contains `"isn't version 0000000"`, target doesn't exist.
  - Skip the two 200 cases (not the 404) when the running exe has no stamp, so a build without git still passes.
  `SelfTest` is synchronous: run the async calls with `.GetAwaiter().GetResult()`.

- [ ] **Step 2: Build; expect compile errors** naming `ReleaseRepo`, `AssetUrl`, `StampMatches`, `DownloadExeAsync`.

- [ ] **Step 3: Implement the four members and `AssetName` in `Updater.cs`** with the signatures above.

- [ ] **Step 4: Build and run `--self-test`.** Expected: build `0 Error(s)`, exit code 0.

- [ ] **Step 5: Commit** `Updater: release asset URL, stamp check and download` (`-- launcher/AgentOrchestrator/Updater.cs`).

### Task 2: Helper script: verify, move to the publish commit, swap

**Files:**
- Modify: `launcher/AgentOrchestrator/Updater.cs` (`HelperScript`, its self-test line)
- Modify: `launcher/AgentOrchestrator/MainWindow.Update.cs` (`UpdaterCheckAsync`, the `--updater-check` smoke)

**Interfaces:**
- Consumes: nothing from Task 1.
- Produces: `internal static string HelperScript(int pid, string repo, string exe, string failFile, string publishSha, string newHash, int waitSeconds = 60)`.
  The new file is `exe + ".new"`. The spec's second stamp check before the swap is done as a SHA-256 match against the file
  the app already stamp-checked (PowerShell can't read the stamp of the smoke's fake, and the hash also rules out a leftover).
  Script order:
  1. Wait for `pid` (as today; still running → `.new` deleted, reason in `failFile`, exit, no restart, as today).
  2. `.new` missing, or `(Get-FileHash -Algorithm SHA256).Hash -ne newHash` → delete `.new`, `failFile` = `"The downloaded update was missing or changed, so nothing was updated."`, restart `exe` with `--update-failed`. No git.
  3. `git fetch origin master`, then if `git merge-base --is-ancestor <publishSha> HEAD` succeeds skip the merge, else
     `git merge --ff-only <publishSha>`; same no-prompt env vars and 15-minute limit as today's pull (one limit for both). Any
     failure → delete `.new`, git output to `failFile`, restart with `--update-failed`.
  4. Move `.new` over `exe` (`Move-Item -Force`, up to 20 tries 500 ms apart). Still failing → `failFile` =
     `"The new version was downloaded but couldn't replace the app: <error>"`, delete `.new`, restart the old `exe` with `--update-failed`.
  5. If `Join-Path (Split-Path exe) 'Agent Orchestrator.exe'` exists, `Copy-Item -Force` the new exe over it (failure ignored).
  6. `git -C <repo> update-index --skip-worktree -- "dist/<exe file name>"` (failure ignored: the path may be untracked).
  7. Restart `exe` with `--tray`.

- [ ] **Step 1: Update the helper-script self-test line** to the new signature and assert the script contains `merge --ff-only`,
  `merge-base`, `--is-ancestor`, the hash passed in, `Get-FileHash`, `--skip-worktree`, and `Move-Item` inside a retry loop
  (`for (`), and no longer contains `'pull'`.

- [ ] **Step 2: Extend `UpdaterCheckAsync`** (`--updater-check`). Keep its fake `fake.cmd` (records its arguments to `ran.txt`).
  Each run writes `fake.cmd.new` = a cmd that records `NEW %*` to `ran.txt`, and passes its SHA-256 as `newHash`. Cases:
  1. `behind` at "one", origin at "three" (commits one, two, three); `publishSha` = two's sha → `ran.txt` contains `NEW` and
     `--tray`; `behind`'s `a.txt` is `two` (not three); `fake.cmd.new` gone.
  2. Same, `publishSha` = one's sha (already contained) → `--tray`, `NEW`, `a.txt` still `two`.
  3. Wrong `newHash` (`"00"`) → `--update-failed`, `failFile` contains `"missing or changed"`, `a.txt` unchanged, `.new` gone.
  4. A local edit to `a.txt` and `publishSha` = three's sha → `--update-failed` with git's text, `.new` gone, old fake kept
     (`ran.txt` has no `NEW`).
  5. The existing stuck-app case, with the new signature: no merge, no restart, `.new` gone.
  The fake is restored (rewritten as the recording cmd) before each case, since a successful case replaces it.

- [ ] **Step 3: Build; expect a compile error** at the two `HelperScript` call sites (`StartPendingUpdate` keeps the old call
  until Task 3: give it the new arguments now with `_updatePending` still a string — use `""` for `publishSha` and `newHash`
  and a `// Task 3` comment, so this task compiles on its own).

- [ ] **Step 4: Rewrite `HelperScript`** to the order above.

- [ ] **Step 5: Build, run `--self-test` and `--updater-check`.** Expected: both exit 0; `--updater-check` prints `updater-check: ok`.

- [ ] **Step 6: Commit** `Updater helper: verify the download, move to its publish, swap the exe`
  (`-- launcher/AgentOrchestrator/Updater.cs launcher/AgentOrchestrator/MainWindow.Update.cs`).

### Task 3: Download from the Updates dialog

**Files:**
- Modify: `launcher/AgentOrchestrator/MainWindow.Update.cs`
- Modify: `launcher/AgentOrchestrator/MainWindow.Modes.cs` (only if `_updatePending`'s new type needs it; it sets it to null)

**Interfaces:**
- Consumes: `Updater.ReleaseRepo`, `Updater.AssetUrl`, `Updater.DownloadExeAsync` (Task 1); `Updater.HelperScript` (Task 2).
- Produces: `private sealed record PendingUpdate(string Repo, string PublishSha, string Hash);` and `_updatePending` of type
  `PendingUpdate?`.

- [ ] **Step 1: In `InitUpdates`**, delete `<dir of Environment.ProcessPath>\Y-LAI Lab.exe.new` when that dir is named `dist`
  (IO errors ignored).
- [ ] **Step 2: The app section's Update press** (the `updateApp` callback given to `UpdateSection` from `UpdateButton_Click`) no
  longer closes the dialog first. It: disables the button with `"Downloading…"`; runs `CheckForUpdateAsync()` again (null or empty
  → the reason `"Nothing newer to install."`); reads `git remote get-url origin` with `Updater.Git` and `Updater.ReleaseRepo`
  (null → `"This copy isn't from GitHub, so updates can't be downloaded."`); calls `DownloadExeAsync` for `Newer[0]` (sha7 =
  first 7 of `BuiltFrom`) into `<repo>\dist\Y-LAI Lab.exe.new` with a shared `HttpClient` (10-minute timeout). On error: the
  reason in a wrapped muted `TextBlock` under that section's header (replacing an earlier one), the button back to its caption,
  `Log("App update: " + reason)`. On success: `_updatePending = new(repo, Newer[0].PublishSha, hash)`, close the dialog, `Quit()`.
  The `updateApp = true` flag after `ShowDialog` goes away; `UpdateButton_Click` no longer calls `Quit` itself.
- [ ] **Step 3: `StartPendingUpdate`** passes `Path.Combine(p.Repo, "dist", "Y-LAI Lab.exe")` as `exe`, `p.PublishSha`, `p.Hash`.
- [ ] **Step 4: Build, run `--self-test`, `--updater-check` and `--ui-smoke`.** Expected: all exit 0.
- [ ] **Step 5: Commit** `Updates: download the new exe from its release before closing`.

### Task 4: Publish to a release, freeze the exe, docs

**Files:**
- Modify: `publish.ps1`, `README.md`, `docs/reference.md`, `CHANGELOG.md`
- Modify (local, untracked): `.git/hooks/pre-commit`

- [ ] **Step 1: `publish.ps1`.** Header comment: the exe goes to a GitHub pre-release; `dist/Y-LAI Lab.exe` in git is frozen.
  Before building, after the CHANGELOG check: refuse with a plain `Write-Error` + `exit 1` when `gh auth status` fails
  (`"Sign in to GitHub CLI first: gh auth login"`) or when `git fetch origin master` then `git merge-base --is-ancestor $sha origin/master`
  fails (`"Push <sha7> first: the release tag points at it."`). After the build: `git update-index --skip-worktree -- "dist/Y-LAI Lab.exe"`;
  copy the exe to `$env:TEMP\Y-LAI-Lab.exe`; write that version's CHANGELOG section (lines after `## <sha7>` up to the next `## `)
  to a temp notes file (UTF-8, no BOM); if `gh release view app-<sha7>` succeeds → `gh release upload app-<sha7> <file> --clobber`,
  else `gh release create app-<sha7> <file> --prerelease --latest=false --target $sha --title "Y-LAI Lab app <sha7>" --notes-file <notes>`;
  a failing `gh` exits with its code. Delete the temp files.
- [ ] **Step 2: Pre-commit guard.** Make `.git/hooks/pre-commit` stop on the existing guard's failure (`|| exit 1`) and then
  refuse a staged `dist/Y-LAI Lab.exe`: `git diff --cached --name-only | grep -qx 'dist/Y-LAI Lab.exe'` → print
  `"dist/Y-LAI Lab.exe is frozen: publishes go to GitHub releases."` and `exit 1`. Check: stage a touched copy → commit refused;
  `git reset -q -- "dist/Y-LAI Lab.exe"` after.
- [ ] **Step 3: README.md.** In the clone steps of both agent prompts (Option 1 step 2, Option 2 step 2) and the release manual
  steps, add: download `Y-LAI-Lab.exe` from the newest `app-` release on the Releases page and save it as
  `Y-LAI_Lab\dist\Y-LAI Lab.exe` (the clone's own copy is an older build that can't update itself). Change the "how to update"
  lines (Option 1 finish line, release agent prompt finish line) to the Update button only, dropping `git pull`. Keep Git LFS
  in the prerequisites.
- [ ] **Step 4: docs/reference.md** line 45: the exe comes from a GitHub release per publish; `git pull` no longer brings it.
- [ ] **Step 5: CHANGELOG.md**, under `## Next publish` › `### Desktop App`, first the disclaimer verbatim from the spec, then:
  `- Updates download the new app from its GitHub release instead of Git LFS, and bring the rest of the app to the same version.`
- [ ] **Step 6: Build and run `--self-test`** (publish.ps1 is not run here: it needs the app closed and creates a real release).
  Expected: exit 0.
- [ ] **Step 7: Commit** `Publish to a GitHub release per version; the exe in git is frozen`
  (`-- publish.ps1 README.md docs/reference.md CHANGELOG.md`).

## After the branch is merged (the owner's go-ahead, not part of the tasks)

- The first release publish uses the routine without the "commit the exe" step; check the release is a pre-release with the
  asset and "Latest" is unchanged. Update the session memory for the publish routine.
- Replace the exe by hand on the owner's other PCs once; the next publish then checks the Update button end to end.
