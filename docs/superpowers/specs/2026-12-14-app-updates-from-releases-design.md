# App updates from GitHub Releases

Approved approach: one GitHub release per publish (the owner, 2026-12-14).

## Why

Every publish commits `dist/Y-LAI Lab.exe` (about 90 MB) to Git LFS, and GitHub keeps every LFS version ever pushed. The repo
has reached about 10 GB of LFS storage, the free limit. The in-app updater is the only reason the exe is in git: its Update
button runs `git pull` and restarts the exe the pull brought. The goal is to stop LFS growing while every install, however old,
keeps updating with the same Update button.

## Goals

- A publish adds nothing to LFS: the exe goes to a GitHub release instead.
- Every existing install keeps working. Installs on the old updater are told, in their own Updates dialog, to replace the exe
  once by hand; from then on the Update button brings each new build.
- The update keeps its current shape: the same check (publish commits on `origin/master`), the same notes (CHANGELOG.md), the same
  Update button, the same `git pull` for the rest of the checkout (Python engine, docs, web files), and the same restart.

## Non-goals

- Freeing the existing 10 GB. That needs GitHub Support (or deleting and recreating the repo) and is the owner's call. This design
  makes it possible: after the changeover only one LFS version (the frozen exe) is still needed.
- Changing the release zip (`Y-LAI-Lab-<version>-win-x64.zip`, made by hand) or how "Latest" is used.
- Signing the exe.

## Anti-goals

- **Deleting the exe from git.** An install still on the old updater pulls to the tip of master; a commit that removes the exe
  deletes it on that PC, and the old helper then cannot restart the app. The exe stays tracked forever, frozen.
- An install that is left without a working exe after any failure (download, check, pull, swap).
- The exe and the rest of the checkout coming from different publishes: the engine and web files in git must match the exe.

## Approaches

- **One pre-release per publish, tagged `app-<sha7>` (chosen).** The updater downloads exactly the build it checked for, older
  builds stay available, and "Latest" stays on the zip release. Cost: a long releases list.
- **One release whose asset each publish overwrites.** A fixed download link and a tidy page, but no way back, and a download
  during an upload can get the old or a partial file.
- **Keep the exe in LFS and publish less often.** Rejected: it only slows the growth, and LFS is already at its limit.

For the changeover, a last LFS publish carrying the new updater (so old installs would move over by themselves) was rejected by
the owner: it needs room in LFS. Old installs get a one-time disclaimer instead (see The changeover).

## How it works today (for reference)

- `MainWindow.Update.cs` `CheckForUpdateAsync`: the running exe must be `<checkout>\dist\*.exe`; its stamp (`1.1.0+<40-hex sha>`,
  `Updater.Stamp`) is the commit it was built from; `git fetch origin master`, then `git log <stamp>..origin/master`; commits whose
  subject starts `Publish the launcher built from <sha7>` are the newer versions (`Updater.NewerVersions`, newest first).
- Update closes the app (`Quit`, which asks when a task runs); once the close is certain, `Updater.HelperScript` runs hidden:
  waits for the app to exit (60 s), `git pull --ff-only origin master` (15 min limit, never prompts), restarts the exe with
  `--tray`, or with `--update-failed <file>` showing the git output.
- `publish.ps1` refuses while the app runs and when CHANGELOG.md has no `## <sha7>` section for HEAD, builds single-file into
  `dist\`, and copies `Y-LAI Lab.exe` to `Agent Orchestrator.exe` (the old name, gitignored, for old copies' restarts).
- The publish routine around it: stamp the CHANGELOG heading, close the app, run `publish.ps1`, commit CHANGELOG.md and the exe
  as `Publish the launcher built from <sha7>`, push, relaunch.

## The design

### Releases (publish side)

- Each publish creates a GitHub **pre-release** tagged `app-<sha7>` (the commit the exe was built from, the same 7 characters as the
  CHANGELOG heading and the publish subject), targeting that commit, with one asset named `Y-LAI-Lab.exe` (no space: GitHub
  renames spaces in asset names). Title `Y-LAI Lab app <sha7>`; notes are that version's CHANGELOG section. Pre-release keeps
  "Latest" on the hand-made zip release that the README links to.
- `publish.ps1` creates the release with `gh` after a successful build, so the release exists **before** the publish commit is
  pushed (an install that sees the publish commit always finds its exe). It refuses when `gh` is missing or not signed in, or when
  the built-from commit is not on `origin` (a tag can't target an unpushed commit), each with a plain error.
- A publish whose tag already exists (a rebuild of the same commit) replaces the asset (`gh release upload --clobber`) instead of
  failing.
- The publish commit holds CHANGELOG.md only; its subject stays `Publish the launcher built from <sha7>` (the updater's check reads
  it). The routine's "commit the exe" step goes away (memory and `publish.ps1`'s header comment say so).
- Old `app-*` releases are kept (release storage is free, and they allow going back). *(My call: no pruning.)*

### Download (app side, before closing)

- On Update, the app first checks again (`CheckForUpdateAsync`, which fetches), so it never acts on a check up to 6 hours old.
  It then downloads the **newest** version's asset (`Newer[0].BuiltFrom`, its first 7 characters) from
  `https://github.com/<owner>/<repo>/releases/download/app-<sha7>/Y-LAI-Lab.exe` to `dist\Y-LAI Lab.exe.new`, while still running.
  The Updates dialog stays open (modal) through the download: its Update button disabled with a "Downloading…" label, and on
  failure the reason shown there. *(My call: the click no longer closes the dialog first.)*
- The repo is public, so the download needs no sign-in (a fork of a public repo is public too).
- Any `dist\Y-LAI Lab.exe.new` is deleted at app start and before each download, so a leftover from a cancelled close is never
  used.
- `<owner>/<repo>` comes from `git remote get-url origin` (https or ssh GitHub URLs), so a fork updates from its own releases.
  Not a GitHub remote: the update fails with that reason.
- Check before anything closes: the downloaded file's product version (`FileVersionInfo.ProductVersion`) must carry a stamp
  (`Updater.Stamp`) that starts with that sha7. A missing asset (404, e.g. a release still uploading), a network error, a wrong
  stamp or a full disk: the `.new` file is deleted, the app stays open and says why in the Update dialog; nothing else changed.
- Only after a good download does the app close (`Quit`, as today) and start the helper.

### Helper (after the app exits)

Same as today, plus the swap. The helper is given the downloaded version's publish commit (`Newer[0].PublishSha`) and sha7.

1. Wait for the app to exit (60 s; still running → no pull, no swap, `.new` deleted, reason shown as today).
2. Bring the checkout to **that publish commit**, not the tip: `git fetch origin master`, then `git merge --ff-only <PublishSha>`.
   Commits pushed after it (unpublished engine changes, a newer publish) wait for the next update, so the checkout always matches
   the exe. *(My call; today's helper pulls the tip.)* A checkout already past that commit (the owner's own) counts as success.
3. Merge succeeded and `.new` exists and its stamp still starts with the sha7 (checked again here) → move it over
   `dist\Y-LAI Lab.exe` (retry for a few seconds while the file is still locked). The helper always swaps and restarts
   `dist\Y-LAI Lab.exe`, never the old name: `Agent Orchestrator.exe` exists only on PCs that ran `publish.ps1` (it is gitignored),
   and it only forwards to `Y-LAI Lab.exe`. If it exists, copy the new exe over it too. Then mark the tracked exe
   `git update-index --skip-worktree "dist/Y-LAI Lab.exe"` so the replaced file doesn't show as a change and never blocks a pull.
4. Fetch or merge failed → delete `.new`, keep the old exe, restart with `--update-failed` (as today). The exe never moves ahead
   of the checkout.
5. Swap failed → the old exe is still in place: restart it with `--update-failed` and the reason.
6. Restart with `--tray` as today.

### The changeover

No bridge publish (the owner, 2026-12-14): LFS is at its free limit, so nothing more is pushed to it.

1. **The frozen exe** is the one already in LFS: the publish `96c805f7`, built from `7be6b80`. It has the old updater. No commit
   touches `dist/Y-LAI Lab.exe` again.
2. **The first release publish** ships the new updater, `publish.ps1` and the release step. It and every later publish: release
   only, CHANGELOG-only commit.
3. **Installs on the old updater can't take these updates by themselves**: their Update pulls the checkout but restarts the same
   old exe. They learn this from their own Updates dialog, which shows the CHANGELOG notes of every newer publish (read from
   `origin/master`). So the first release publish's CHANGELOG section opens, under `### Desktop App`, with the disclaimer (the
   owner's ask), as its first line:
   "**Older versions can't install this update by themselves.** To keep automatic updates, download `Y-LAI-Lab.exe` from the
   newest app release (https://github.com/An0sTheGreat/Y-LAI_Lab/releases), close the app, and replace `dist\Y-LAI Lab.exe` with
   it. Updates install by themselves again from then on."
   An old app any number of versions behind shows that section among the newer ones. Apps on the new updater are at or past that
   version, so they never show it.
4. An install that replaced its exe by hand: the tracked exe now differs from the checkout; pulls still work (no commit touches
   it), and the new updater's first swap marks it skip-worktree.
5. The owner's own checkout: `publish.ps1` builds over the tracked exe, so it also sets skip-worktree on it (same command), keeping
   `git status` clean and the exe out of `git add -A`.
6. A guard against slipping back: the repo's pre-commit hook (`.git` guard hooks already exist) or `publish.ps1` refuses a commit
   that changes `dist/Y-LAI Lab.exe`. *(Builder's choice of where; it must not be bypassable by accident.)*

Known limit: an old app whose user presses Update anyway pulls newer engine and web files while keeping its old exe, until they
replace the exe as the disclaimer says.

### Docs

- README: a clone fetches the frozen exe (old updater), so the clone install steps and agent prompts add one step: download
  `Y-LAI-Lab.exe` from the newest app release into `dist\` as `Y-LAI Lab.exe`. Git LFS is still needed for the clone itself.
  Manual updating by plain `git pull` no longer brings a new exe: point the "how to update" lines (the agent prompts' finish line,
  the Option 1 line) at the Update button. The next release zip, made by hand, carries the current exe.
- `docs/reference.md`: the line saying the exe is stored with Git LFS so `git pull` brings the latest.
- CHANGELOG: the first release publish's section carries the disclaimer above, then a Desktop App line for the change.

## Tests

- `Updater.SelfTest` (runs in `--self-test`): the release URL for an origin URL (https with and without `.git`, ssh, a non-GitHub
  remote → none); the stamp check (right sha7 accepted; other sha, no stamp rejected); the helper script swaps only after a
  successful pull and sets skip-worktree.
- The existing updater smoke in `MainWindow.Update.cs` (a real clone, pull and restart with a fake exe) extended: a `.new` file is
  swapped in on success, deleted on a failed pull.
- No test talks to GitHub. Manual checks on the first release publish: the release appears as a pre-release with the asset,
  "Latest" is unchanged, and an old app's Updates dialog shows the disclaimer. On the publish after it: a PC whose exe was
  replaced by hand updates through the Update button.

## Left to the builder

- Download code (HttpClient, timeout, progress or not), the exact dialog wording, and the retry details of the swap.
- Where the "no exe commits" guard lives.
