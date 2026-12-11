# Web Model Settings Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The web app's per-agent model page looks and works like the desktop's Model Settings, as in the approved concept.

**Architecture:** The server's `GET /api/worker/{role}` gains the agent's Basalt/Strata start settings and the pack list,
and `POST .../startwith` takes Custom settings, as the desktop's StartWithPanel saves them. `web/js/agents.js` rebuilds
the agent page into the concept's sections, laid out wide (≥ 768 px) or stacked (phone) by CSS.

**Tech Stack:** C# (.NET 8 WPF app serving the web app), vanilla ES modules + CSS (`launcher/AgentOrchestrator/web`), node:test.

**Spec:** `docs/superpowers/specs/2026-12-11-web-model-settings-design.md`; the look: `docs/concepts/web-model-settings-concept.html`.

## Global Constraints

- The concept file is the visual and behavioural reference; copy its section order, labels and hints verbatim, except
  its "Concept controls" toolbar and invented demo data.
- Theme: `web/styles.css` tokens only; no new fonts, no external requests.
- Wide layout at `min-width: 768px` (the app's existing breakpoint); below it the stacked phone layout.
- Start with Basalt/Strata on: the llama.cpp Model card and Context length card are hidden (desktop `ModelSettings.cs:1092,1096`).
- A row changed by hand in BASALT/STRATA SETTINGS saves at once as Custom (`StartWith.Preset = ""`, `StartWith.Basalt|Strata` = the rows), as `MainWindow.StartWith.cs:111-127`.
- A connected PC (`_settings.ShareHost` non-empty): packs and presets are the primary's (`BasaltPackList()`, `BasaltPresetList()`); preset writes stay refused (existing 409s).
- Public repo: no personal names or paths in code, tests or comments.
- Builds: `dotnet build launcher/AgentOrchestrator/AgentOrchestrator.csproj -c Release -p:UseSharedCompilation=false -v q -nologo` at BelowNormal priority. Web tests: `node --test $(ls launcher/AgentOrchestrator/web/test/*.mjs)` from the repo root (passing the directory loads nothing). Never launch the app normally; `--self-test` and `--webapp-smoke` run hidden.
- Commits with `git commit -F <file>`, ending `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never `--no-verify`.

## Review Focus

- A pack saved on an agent that is no longer on disk: listed with "(not on this PC)" and kept, not silently replaced.
- Changing the pack to one that lacks the saved Drafter: the Drafter resets to the pack's default before saving (Basalt refuses a missing drafter at start).
- Connected PC: Custom rows still save per agent (they are this PC's agent settings) though preset Save is refused.
- Switching agent tabs with unsaved option edits asks before discarding.
- A worker on Remote API: no Start with, no engine section, no Memory/Speed/Server columns.

---

### Task 1: Server — Start with detail, Custom save, missing model

**Files:**
- Modify: `launcher/AgentOrchestrator/MainWindow.WebModels.cs` (`WebStartWith` ~167, `WebSaveStartWith` ~178, `WebWorkerBody` ~128, `WebLocalEntries` ~58)
- Modify: `launcher/AgentOrchestrator/MainWindow.WebBasalt.cs` (extract the pack JSON at ~30 into a reusable method)
- Test: the web app smoke checks in `MainWindow.WebApp.cs` (`WebAppSmoke`), plus a static self-test for the JSON helpers if pure

**Interfaces:**
- Produces `startWith` in `GET /api/worker/{role}`:
  `{ kind, preset, deleted, presets:{basalt:[name], strata:[name]}, basalt: BasaltJson|null, strata: StrataJson|null, packs: [PackJson], engine: bool }`
  - `BasaltJson` = the agent's effective `BasaltPreset` (preset's while it exists, else the kept copy, else `BasaltChoices()`), camelCase: `pack, context, kv, spec, vision, oneAtATime, ramReserve, kvResident, residentGib, vramReserve, pleIo, drafter, learnPlacement, relaxedDrafting`.
  - `PackJson` = `{ path, name, kv:[formats], drafters:[ids the pack holds, via Basalt.PackHas(pack, Basalt.DrafterSection(d)) != false], takesTableIo, flashNext, missing }` — `missing: true` only for a saved pack not in the list (appended, as the desktop does).
  - `StrataJson` = the agent's effective `StrataUserPreset` camelCase, plus `models: [names]` as `strata.js` lists them.
  - `engine` = `_settings.ShareHost.Length == 0` (engine rows editable) — mirror `/api/basalt`.
- Produces `POST /api/worker/{role}/startwith` body `{ kind, preset?, basalt?: BasaltJson, strata?: StrataJson }`: with `basalt`/`strata` present → Custom with those values (validated: pack in the list or the agent's saved pack; drafter one the pack holds or ""; numbers within `Basalt.*` lists). 400 with a reason otherwise. Response as today plus the new `startWith`.
- Produces `model.missing: bool` in the worker body: true when the worker has a `model_path` whose file does not exist.
- `GET /api/models/local` lists only entries whose file exists.

- [ ] **Step 1:** Find why removed models still list: compare `WebLocalEntries` / `FetchModelChoicesAsync` sources against the disk (the owner's hub cache holds `.locks/models--*` folders with no snapshot files). Write the smoke check first: a fake models folder with one real GGUF and one hub repo folder holding only `.locks` → the list has exactly the real one.
- [ ] **Step 2:** Smoke checks for the worker body: Start with Basalt Custom on an agent → `startWith.basalt.pack` equals it, `packs[].drafters` for a pack file without a drafter section is `[]`; POST startwith with `basalt` saves Custom (`_settings.StartWith[role].Preset == ""`, `.Basalt.Spec` updated); a drafter the pack lacks → 400; a worker whose model file is deleted → `model.missing == true`.
- [ ] **Step 3:** Run `--webapp-smoke` hidden; expect the new checks to fail.
- [ ] **Step 4:** Implement the above.
- [ ] **Step 5:** Build, `--self-test` (exit 0), `--webapp-smoke` (exit 0).
- [ ] **Step 6:** Commit "Web: agent Start with detail and Custom Basalt/Strata settings; only models on disk listed".

### Task 2: Web — the Model Settings page (wide and phone)

**Files:**
- Modify: `launcher/AgentOrchestrator/web/js/agents.js` (the agent page `draw()` ~135 and its cards)
- Modify: `launcher/AgentOrchestrator/web/styles.css`
- Test: `launcher/AgentOrchestrator/web/test/agents.test.mjs`, `web/test/styles.test.mjs`

**Interfaces:**
- Consumes Task 1's `startWith`, `packs`, `model.missing`, and the existing option fields (`group`, `advanced`, `apiOnly`, `load`).
- Produces pure, exported helpers (tested): `settingsColumns(options, {advanced, engine})` → ordered `[{group, options}]` (Sampling, Output, Other; plus Memory, Speed, Server when `advanced && engine === ''`); `drafterFor(pack, current)` → `current` if in `pack.drafters`, else `pack.drafters[0] ?? ''`; `engineOf(w)` → `'basalt'|'strata'|'api'|'llama'`.

- [ ] **Step 1: Tests** in agents.test.mjs:
  - `settingsColumns` with advanced off → groups `['Sampling','Output','Other']`; advanced on, engine '' → adds `['Memory','Speed','Server']`; advanced on, engine 'basalt' → still the three.
  - `drafterFor({drafters:['dflash2']}, 'mtp')` → `'dflash2'`; `drafterFor({drafters:[]}, 'mtp')` → `''`; keeps a valid current.
  - `engineOf` for startWith kind basalt / strata, source api, else llama.
  - styles.test.mjs: a `@media (min-width: 768px)` rule targets the agent page's grid (`.ms-grid` or the class you choose — assert that name).
- [ ] **Step 2:** Run the web tests; expect the new ones to fail.
- [ ] **Step 3:** Build the page per the concept: agent tabs (from the agents list the page already loads), MODEL PRESETS band (engine badge, Purpose, Preset, VRAM chip from the existing `/vram`, Revert, Save, lock), START WITH switches (existing `/startwith`), engine section (llama.cpp Model card with the missing chip and source seg + Context; or BASALT SETTINGS rows posting `startwith` with `basalt` on each change; or STRATA SETTINGS), SYSTEM PROMPT (CHAT) (the option group of that name), SETTINGS with Advanced and the columns from `settingsColumns`. Phone: cards stacked, tabs as a scrolling chip row, sticky Revert/Save bar. Keep the existing sheets (model picker, presets, remote API).
- [ ] **Step 4:** Web tests pass (all files).
- [ ] **Step 5:** Commit "Web: agent Model Settings like the desktop's (wide and phone)".

### Task 3: Check in the browser and finish

- [ ] **Step 1:** Build, `--webapp-smoke` hidden (exit 0); full web tests green.
- [ ] **Step 2:** Manual gate for the reviewer (screenshots of the page served by the smoke build at 1280 px and 390 px, Basalt and llama.cpp agents).
- [ ] **Step 3:** CHANGELOG `## Next publish` / `### Web App` bullet; commit.
