# Updates Center and Strata Popover Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The side bar's update icon covers the app, Strata, Basalt, llama.cpp and Pi, with full notes and Update buttons; the Strata popover gets two columns and a model picker.

**Architecture:** A new `ComponentUpdates.cs` holds the pure logic (installed version, latest, notes between, per component) behind injectable fetch seams, self-tested; `MainWindow.Updates*.cs` extends the existing app updater's icon and window with one section per component and their Update actions; the web app reads the same list. The Strata popover change is layout plus a Model row fed by the Strata terminal's model list.

**Tech Stack:** C# .NET 8 WPF (`--self-test`, `--webapp-smoke`), vanilla JS phone app (node tests), GitHub releases API, npm registry.

**Spec:** `docs/superpowers/specs/2026-12-07-updates-center-and-strata-popover-design.md`

## Global Constraints

- Sources: Strata = GitHub releases `Niko1221/Strata`; Basalt = GitHub releases `jesdga95/basalt`; llama.cpp = `LauncherLogic.LlamaReleaseUrl`; Pi = npm registry `@earendil-works/pi-coding-agent`; the app = the existing `Updater`.
- Checked at start and every 6 hours; a failed check shows nothing and retries later; no automatic updates, no downgrades.
- Never stop a running Strata, Basalt or llama-server without asking. Basalt's Update only shows/opens its rebuild steps.
- Pi's Update notes the app was tested with `LauncherLogic.PiVersion`.
- The app's notes: `### Desktop App` / `### Web App` headings inside a CHANGELOG section are shown as such; sections without them show as today.
- The phone shows the list read-only.
- Plain wording; no personal data or keys in any request (unauthenticated public APIs only).
- Builds at below-normal priority; tests never contact the real network or run the real Strata/Basalt (fetch seams are faked); never launch the app normally or touch %APPDATA% data.

## Review Focus

- Offline or rate-limited GitHub (403/429): no error shown, the icon unchanged, a retry later (Task 1).
- A component that is not installed (no Basalt source, no Pi): no section, no error (Task 1).
- Strata's terminal version maps to no release: shown as "installed version unknown", no false update (Task 1).
- Pressing Update while that server is running asks first; No leaves it running (Task 3).
- Two Update presses at once (double click): one run (Task 3).

---

### Task 1: `ComponentUpdates` logic

**Files:** Create `launcher/AgentOrchestrator/ComponentUpdates.cs`; register its self-test in `App.xaml.cs`.

**Interfaces — produces:**
- `record ComponentUpdate(string Id, string Name, string Installed, string Latest, List<ReleaseNote> Notes, string Action)` with `Id` in `app|strata|basalt|llama|pi`, `Action` in `update|steps`.
- `record ReleaseNote(string Version, string Date, string Body)`.
- `static Task<List<ComponentUpdate>> CheckAsync(Func<string, Task<string>> get, ComponentPaths paths)` returning only components with something newer.
- Per component: `InstalledStrata(string terminalDir)`, `InstalledBasalt(string sourceDir)` (via `git describe --tags`), `InstalledLlama(string llamaDir)`, `InstalledPi(string piDir)` (node_modules package.json), and `NotesBetween(installed, releasesJson)`.

- [ ] **Step 1:** Self-test checks with fixture JSON: Strata releases (map terminal 0.1.70 → 0.2.23, latest 0.2.28, notes of 0.2.24-0.2.28 newest first), Basalt `v0.6.2-516-g60e7b913` → notes of v0.7.0 and v0.7.1, llama.cpp `b6100` → every newer build's first line, Pi `1.4.0` vs registry latest; offline (`get` throws) → empty list; not installed → no entry; unknown Strata mapping → no entry.
- [ ] **Step 2:** Build and `--self-test` → the new checks fail.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Build and `--self-test` → exit 0.
- [ ] **Step 5:** Commit "Updates: component versions and notes".

### Task 2: The icon and the window (PC), the CHANGELOG headings, the phone list

**Files:** the existing app-update icon and window (grep `Updater` use in `MainWindow*.cs`), `MainWindow.WebApp.cs` (`/api/updates`), `web/js/` (settings or a small updates view), `web/test/*.test.mjs`, `CHANGELOG.md` header text, `project_preferences.md` (publish steps: notes go under `### Desktop App` / `### Web App`).

**Interfaces:** consumes Task 1's `CheckAsync` and records; produces `/api/updates` → `{ items: [{id, name, installed, latest, notes: [{version, date, body}]}] }`.

- [ ] **Step 1:** Tests: webapp-smoke check that `/api/updates` returns the faked list; node test that the phone renders one section per item, newest note first, with no Update button; self-test that a CHANGELOG section with `### Desktop App` / `### Web App` splits into the two labelled parts.
- [ ] **Step 2:** Run them → fail.
- [ ] **Step 3:** Implement: the check at start and every 6 hours (Task 1, real `get` with the app's HttpClient, a short timeout), the icon's dot and count with a tooltip naming the items, the window's sections with installed → latest and collapsible notes.
- [ ] **Step 4:** Build, `--self-test`, `--webapp-smoke`, `node --test launcher/AgentOrchestrator/web/test/*.test.mjs` → pass.
- [ ] **Step 5:** Commit "Updates: one icon and window for every component".

### Task 3: The Update buttons

**Files:** the updates window code from Task 2; reuse the existing llama.cpp download (`LauncherLogic` release pick + its installer in `MainWindow*`), the Pi install (`MainWindow.Pi.cs`), Strata's command runner (`Strata.RunAsync`).

- [ ] **Step 1:** Self-test checks on the decision logic: Update on a running server asks (seam) and No does nothing; Strata runs `update` through `Strata.RunAsync`'s command seam; Pi installs the registry's latest; Basalt's action opens the building guide URL `https://github.com/jesdga95/basalt/blob/<latest tag>/docs/building.md`; a second press while one runs is ignored.
- [ ] **Step 2:** Build and `--self-test` → fail.
- [ ] **Step 3:** Implement; after a successful update the component's section clears and the icon count drops.
- [ ] **Step 4:** Build and `--self-test` → exit 0.
- [ ] **Step 5:** Commit "Updates: Update buttons".

### Task 4: Strata popover: two columns and a Model picker (PC and phone)

**Files:** `MainWindow.Strata.cs` (the popover), `Strata.cs` (launch args, model list parse), `MainWindow.WebStrata.cs`, `web/js/strata.js`, tests. **Depends on** the updated Strata terminal (`strata update` in `W:\Strata\terminal`); if it is still 0.1.70, build the two columns, and for the picker use whatever JSON model list the installed terminal offers and report what was missing.

- [ ] **Step 1:** Tests: self-test that the model list JSON parses to plain names and ids, that `LaunchArgs` passes the chosen model, that a preset saves and restores its model; Strata smoke (stand-in terminal) that the popover shows Model and two Engine columns; node test for the phone's Model row.
- [ ] **Step 2:** Run → fail.
- [ ] **Step 3:** Implement (Engine rows in two columns; Preset, Model, Projection, Context and Start full width; Basalt unchanged).
- [ ] **Step 4:** Build, `--self-test`, `--strata-smoke` if it runs without windows (else say so), node tests → pass.
- [ ] **Step 5:** Commit "Strata: two-column settings and a Model picker".
