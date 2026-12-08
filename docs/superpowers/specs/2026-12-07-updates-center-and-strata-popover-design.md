# Updates for every component, and a two-column Strata popover with a model picker (design)

Status: approved by the owner 2026-12-07 (Update buttons).

## Part 1: one updates icon for everything

**Intent.** The update icon at the bottom left of the side bar today shows only app updates. It should light up when any
part the app runs on has a newer version, and the updates window should say what changed in each, from the installed
version to the latest, with a button to update.

**Components and where their versions come from**

| Component | Installed version | Latest and notes | Update button does |
|---|---|---|---|
| The app | the exe's stamp (as today) | publishes on origin/master and CHANGELOG.md (as today) | the existing updater (pull, restart) |
| Strata | the terminal's manifest (`W:\Strata\terminal\current\manifest.json`, `version`) mapped to its Strata release | GitHub releases of Niko1221/Strata | `strata update` in that terminal, with Strata stopped first (asks if it is running) |
| Basalt | `git describe` of the Basalt source folder (from the exe setting's folder) | GitHub releases of jesdga95/basalt | nothing automatic: shows the rebuild steps from Basalt's building guide and a button that opens them; a source rebuild is long and can fail |
| llama.cpp | the installed build tag (the `llama.cpp` folder's release) | GitHub releases of ggml-org/llama.cpp | the existing llama.cpp download of the newest matching build (CUDA flavour kept), with llama-server stopped first |
| Pi | the installed package version in `<data>\pi` | npm registry for `@earendil-works/pi-coding-agent` | npm install of the latest into `<data>\pi`, with a note that the app was tested with its pinned version (today 1.4.0) |

**Behaviour**
- Checked at start and every 6 hours, quietly; a failed check (offline) shows nothing and tries again later.
- The icon shows a dot and a count when anything is newer; its tooltip names them.
- The updates window: one section per component with an update, each with installed → latest, an Update button (as in
  the table) and the full notes of every release in between, newest first, each release's notes collapsible. llama.cpp
  publishes a build for almost every commit, so its section lists each build's one-line note.
- Strata, Basalt and llama.cpp servers that are running are never stopped without asking.
- **The app's notes are split into Desktop App and Web App.** From now on each CHANGELOG section has `### Desktop App` and
  `### Web App` headings, and the window shows them as such; older sections without headings show as they are. The
  publish steps and project_preferences.md say so.
- The phone shows the same list read-only (no Update buttons there).

**Non-goals.** No automatic updates; no Basalt build from inside the app; no downgrades.

## Part 2: the Strata popover

- **Two columns** for the Engine settings (KV through Cache spread), at a width that keeps each row's description readable;
  Preset, Projection, Context and the Start row stay full width. Basalt keeps one column.
- **Model picker** at the top, under Preset: the Strata models installed on this PC (from the terminal's model list),
  shown by their plain names (e.g. "DeepSeek V4.1 Flash"). Starting passes the chosen model to `strata launch`; a preset
  saves its model; choosing a preset sets the picker. Models the terminal cannot run yet are not listed.
- The phone's Strata sheet gets the same Model row.
- **Dependency.** The app runs Strata through `W:\Strata\terminal`, still 0.1.70 (Nov 27), which predates the newer models.
  The picker is built against the updated terminal (`strata update`), so the update comes first.

## Left to the builder

Exact layout widths, how the terminal lists its installed models (its JSON command), how a Strata terminal version maps to
a release (each release names the Control version it ships), the check's caching.
