# In-app updater: design (approved by the owner, 2026-12-04; build after synced-build step 3)

## What
- **Update icon** in the accent colour, to the left of the call button above the profile row. Shown only when an update is available.
- **Changelog window.** Clicking the icon opens a window centred on the app, listing every change from this version to the newest. When several versions were skipped, it shows one section per missed version, newest first.
  - **Update** closes the app, pulls, and restarts it in the tray. If a reply or task is running, it asks first.
  - **Cancel** closes the window and changes nothing.

## How (the owner's choices and mine)
- **Source: git, not GitHub releases** (*my call*). Every PC runs from a checkout of the private repo and already updates with `git pull`, so this reuses each PC's existing git sign-in.
- **Version stamp.** `publish.ps1` stamps the commit it built from into the exe, the same commit named in "Publish the launcher built from <sha>".
- **Check** at start and every few hours: `git fetch`, then look for publish commits on `origin/master` newer than the stamped one.
- **Changelog: a curated `CHANGELOG.md`** (the owner's choice). Each publish adds a short, plain-language section headed by the version (the publish commit) and date. The window shows the sections between the running version and the newest.
- **Updating:**
  1. A small helper process waits for the app to exit (as `--after <pid>` does).
  2. It runs `git pull --ff-only`.
  3. It relaunches with `--tray`.
  - On failure (local changes, no network), the app restarts as it was and shows why.

## Not in scope
Auto-installing without a click, downloading from GitHub release pages, and updating PCs that don't run from a git checkout.
