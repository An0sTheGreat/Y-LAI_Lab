# Web app: per-agent Model Settings like the desktop's

Approved 2026-12-11 by the owner from the clickable concept `docs/concepts/web-model-settings-concept.html` ("Yep that
looks perfect. Go ahead and build it").

## Why

On the web app (phones, large screens, and the desktop in Remote mode, which shows the web pages), an agent's model page
cannot pick a Basalt pack, only a Basalt preset. Its llama.cpp Model row stays visible while Start with Basalt/Strata is
on, and it shows a saved model that is no longer on disk. The desktop's Model Settings page does all of this right. The
owner wants the web page to look and work like the desktop's.

## Goals

- Wide screens (≥ 768 px): the concept's layout. Target-agent tabs, MODEL PRESETS band (engine badge, Purpose, Preset,
  VRAM chip, Revert, Save, lock), START WITH switches, the engine section, SYSTEM PROMPT (CHAT), SETTINGS with Advanced
  and Sampling / Output / Other columns (Memory / Speed / Server added by Advanced, for llama.cpp only).
- Phones (< 768 px): the same sections stacked as cards; tabs as a scrolling chip row; a sticky Revert/Save bar.
- Start with Basalt on: the llama.cpp Model card and its Context row hide; BASALT SETTINGS shows the pack picker (packs
  on disk, the primary's when connected), Vision, Context, and the engine rows the pack takes (KV cache, Speculative
  tokens, Drafter limited to the drafters the pack holds, Table I/O, Learn expert placement, Relaxed drafting, One at a
  time, VRAM/RAM reserve). Changing a row makes the agent's Start with preset Custom, saved at once, exactly as the
  desktop's StartWithPanel does (`MainWindow.StartWith.cs`). Strata the same with its rows.
- The llama.cpp picker lists only models whose files are on disk. A saved model that is gone shows "Not on this PC —
  pick another".
- Remote / Synced / Local: the scope line says where the settings live, as the desktop's does.

## Non-goals

- No change to the desktop's own Model Settings page.
- No new settings that the desktop doesn't have.
- The concept's "Concept controls" toolbar is not part of the app.

## Constraints

- The web app's look (web/styles.css tokens; the approved phone look in `docs/concepts/web-code-chat-concept.html`).
- Same endpoints style: `GET /api/worker/{role}`, `POST /api/worker/{role}/...` in `MainWindow.WebModels.cs`; Basalt
  data shapes as `/api/basalt` sends them (`MainWindow.WebBasalt.cs`).
- A connected PC (ShareHost set) uses the primary's Basalt packs and presets; preset writes stay refused there, as now.
- Public repo: no personal names.

## Approaches

1. **Rework the existing agent page (chosen).** Extend `GET /api/worker/{role}`'s `startWith` with the agent's Basalt or
   Strata settings and the pack list, accept them on `POST .../startwith` as Custom, and rebuild `web/js/agents.js`'s
   page into the concept's sections with a wide and a narrow layout. Reuses every endpoint already there.
2. A separate Model Settings page beside the agent page. Rejected: two pages editing the same agent.
3. Embed the desktop's WPF page. Not possible on the web.

## Left to the builder

Component structure inside agents.js, exact CSS, how the VRAM chip is fed (the existing `/vram` endpoint), test names.
