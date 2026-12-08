# Tandem as a workflow, with Lead and Partner pickers and "Start with Basalt/Strata"

Status: approved by the owner 2026-12-08 (no project runs in Tandem). Replaces the **What the user sees** and **Settings** parts of
`2026-12-08-tandem-mode-design.md` (per-agent Tandem sections). That doc's stuck signals, caps, engine interface
(`tandem` request map, `tandem_swap`, `tandem_ready`, the `tandem` status event) and tuning stay as they are.

## Why
Tandem shipped (publish da638a7) as a section on every agent's page. The owner wants it to be a **workflow**, chosen the
way Lead + Reviewer and the others are chosen, with its own agent (PARTNER). He also wants any agent to run on Basalt
or Strata without needing a separate "Basalt" or "Strata" agent, so that Lead and Partner can both be Basalt or both
be Strata with different presets (Qwen4 as Lead, Flash Next as Partner).

## Goals
- Tandem is a fourth option in Settings > Models & Agents > Workflow. Automatic swaps sits right under it.
- PARTNER is a built-in agent with its own model settings. In Tandem the agents read LEAD > PARTNER > VOICE.
- In Tandem, the chat box picker has two columns: Lead on the left and Partner on the right, listing agents only.
- Any agent can be set to **Start with Basalt** or **Start with Strata**, with a preset or custom start settings.

## Non-goals
- No change to the stuck detection, the caps or the hand-over messages (they are tuned).
- No chains of more than two agents. No Pi-engine turns.
- The separate "Basalt" and "Strata" agents keep working as they do today. They are not removed or migrated.

## Anti-goals
- Picking a model in the chat box. In Tandem the picker lists agents only, and models are set up in Model settings.
- A hand-over that loses a tool the Lead was using, which is why the purpose is shared.

## Approaches considered
1. **Chosen: PARTNER as a built-in role plus a per-agent "Start with" setting.** This reuses the engine's Tandem as it
   is: the request still says "this lead's partner is that agent". The Lead and Partner pickers only choose which two
   agents those are.
2. Keep per-agent pairs and only add a workflow switch. Rejected: it gives no PARTNER agent, and no LEAD > PARTNER >
   VOICE.
3. Pair only the separate Basalt and Strata agents. Rejected: LEAD itself could not run on Basalt or Strata, which is
   the main ask.

## What the user sees

### Settings > Models & Agents > Workflow
- The radios are Lead + Reviewer, Lead + Implementer + Reviewer, Lead only, and **Tandem (Lead + Partner)**.
- When Tandem is selected, an **Automatic swaps** switch shows right under it, indented. It is on by default.
  - Its description (Show descriptions): "When the Lead gets stuck, its Partner takes over until the problem is
    fixed. Off: the chat only says it looks stuck."
- Like the workflow itself, both settings reach every device from the primary.
- In Tandem there is no Implementer or Reviewer. Both run as the Lead (`same_as: planner`), as in Lead only.

### Agents (Model settings tabs, the rail, the agent list)
- In Tandem the order is **LEAD, PARTNER, VOICE**, then any custom workers. PARTNER shows only in Tandem, the way
  IMPLEMENTER shows only in the three-agent workflow.
- PARTNER has the usual model settings, like any built-in agent. With no model set, it uses the Lead's model, like
  the other helpers.
- The **Tandem section on agent pages is removed** (desktop and phone), along with the Fast pack and Deep pack rows.
  Saved per-agent Tandem entries from da638a7 are ignored when loading and dropped on the next save.

### Start with Basalt / Start with Strata (any agent's model settings, desktop and phone)
- Near the top of the agent's model settings, where it is easy to find, there are two switches: **Start with
  Basalt** and **Start with Strata**. At most one can be on.
- Turning one on shows a dropdown:
  - The saved presets of that server's start pill (Basalt presets or Strata presets).
  - **Custom**, which shows the same controls as that pill, laid out as the pill lays them out.
    - Basalt's controls: model (pack), Vision, Uncensored when it applies, Context, KV, Spec, One at a time, RAM
      reserve, and the rest.
    - Strata's controls: Model, Vision, Projection, Context, engine options.
- While a switch is on, the agent talks to that server. Its own model settings stay saved underneath, greyed out, and
  come back when the switch is turned off.
- **Before that agent's turn**, the app makes sure the server is running with the agent's settings. If it is off, the
  app starts it. If it is running with different settings, the app restarts it, and the status reads "Switching Basalt
  to <preset or pack>…" (or "Strata"). The turn waits, as it does today for the Basalt agent.
  - "Different settings" means any setting the preset holds.
- A manual start or stop from the pill still works as today. The next turn of an agent with Start with may restart
  the server to its own settings.

### The chat box picker (desktop Chat and Code; phone options menu)
Outside Tandem, the picker is exactly as today. In Tandem (concept shown to the owner 2026-12-08):
```
Options…
───────────────────────────────────────────────
 Lead                    │ Partner
 ✓ Lead                  │   Lead          (greyed)
   Qwen4 · Basalt preset │ ✓ Partner
   Partner     (greyed)  │   Flash Next · Basalt preset
   Chat                  │   Chat
   …every agent…         │   …every agent…
 ⓘ In Tandem mode, only agents are shown here. Set them up in Model settings.
───────────────────────────────────────────────
 Next message: Partner                     [ ]
───────────────────────────────────────────────
 Purpose · Lead and Partner
 ✓ Default                  Images
   General Communications   Coding
   Research                 Web Development …
```
- **Two columns of agents**, themed like the existing menu. Each row shows the agent's name with its model, or its
  Start-with preset, in small text under it, plus the existing Load button.
  - The agent picked on one side is greyed out on the other, because an agent can't be its own partner.
  - "Model settings" in the note opens the Models window, as "Options…" does.
  - Agents that today's picker leaves out (VOICE and other follower roles) stay out.
- The **Lead pick** is today's "To:" choice: `ChatWorker` for Chat, and the conversation's worker for Code.
  - The **Partner pick** is saved beside it the same way (a new `ChatPartner`, and the Code conversation's
    partner). Both default to LEAD and PARTNER.
- **Next message: Partner** is today's one-shot hand-over, under the columns.
- **Purpose · Lead and Partner** sets the Lead's purpose. In Tandem the Partner works under the Lead's purpose,
  including on a "Next message: Partner" turn. The purposes are laid out in two columns, so the menu doesn't get
  taller.
- **The chip** reads "<Lead> ⇄ <Partner> ▾", using the agents' names.
- The phone's options menu gets the same two columns, the note, the switch and the shared purpose. It follows the
  approved phone look in `docs/concepts/web-code-chat-concept.html`.

## How it works
- **Workflow:** `AppSettings.WorkflowMode` gains `"tandem"`, and `AppSettings.TandemAuto` (bool, default true) holds
  Automatic swaps.
  - `AddedRoles` for tandem is `["partner"]`.
  - `config.json` gains a built-in role `partner`. The engine's role checks must accept it as they accept
    `reviewer`: with no model of its own it is `same_as: planner`.
  - The run request's `workflow` is sent as `"solo"` and `tandem` carries the pair. The builder may add a distinct
    engine value only if solo's behaviour would be wrong for it.
- **The pair in a turn:** the request's `tandem` map is `{"<lead id>": {"deep": "<partner id>", "auto": TandemAuto}}`,
  built from the conversation's Lead and Partner picks.
  - **No project runs in Tandem** (the owner, 2026-12-08: the old project system is clunky and Tandem may replace it): with
    Tandem selected the "Start project" button is hidden and no project run starts. The other workflows keep it as today.
  - On a connected PC, `auto` is false when either side is on Basalt or Strata, as today.
- **Making a side ready (`tandem_swap`, and the turn start):**
  - Start with Basalt: Basalt runs with that agent's preset or custom settings. This generalises today's
    `BasaltReadyForTurnAsync(pack)` from a pack to a whole set of settings, and keeps the restore-on-failure
    behaviour.
  - Start with Strata: Strata runs with that agent's settings, the same way.
  - Otherwise the side is made ready as today: the Basalt or Strata agent, a local model, or a remote API.
- **Purpose:** in Tandem the turn always uses the Lead's purpose, including a manual hand-over turn.
- **Start with, outside Tandem:** the same switch works in every workflow. Any agent with it on gets the server ready
  before its turn.
- **Phone routes:**
  - The phone needs routes to read and save `WorkflowMode` + `TandemAuto`, each agent's Start-with setting, and the
    Partner pick.
  - The per-agent `/api/worker/{role}/tandem` route is removed.

## Settled details (from the builder check; all my calls, for the owner to check)
- **A Start-with preset is a live reference, with a fallback.** The agent stores the preset's name and a copy of its
  settings. While the preset exists, the agent uses the preset as it is now, so edits to it carry over. If the preset
  is deleted, the agent keeps using the copy, and its page shows "<name> (deleted): its settings are kept". Custom is
  stored in the same shape, with no name.
- **Both sides on the same server** is allowed, and each hand-over restarts that server, as the owner already accepted.
  When Lead and Partner are both on Strata, the picker shows one muted line under the columns: "Each hand-over
  restarts Strata (a few minutes)." There is no such line for Basalt (3–25 s).
- **How the redirect works: reuse the Basalt/Strata agent plumbing.** While Start with Basalt is on, the agent
  counts as a Basalt agent everywhere the app checks for one: `BasaltWorker(role)` is true, and the endpoint is
  Basalt's local server with the served model id. The same goes for Strata. Vision and context come from the
  preset or custom settings, not from the agent's own settings. Its own settings are untouched and come back when
  the switch is off.
- **The `partner` role in the engine** is only a Tandem partner. It is not a delegate target, not a review target,
  and never runs project tasks. The engine accepts `roles.partner` in config (own model, or `same_as: planner`) and
  can build a client for it. Whether it joins `BUILTIN_ROLES` is the builder's call. Test fixtures built from that
  tuple may grow a role; no Tandem test's assertions change.
- **Stale picks:** the Lead and Partner picks stay stored when the workflow changes. When a pick names an agent that
  no longer exists, or Partner equals Lead, the picker and the turn fall back:
  - Lead falls back to LEAD.
  - Partner falls back to PARTNER, or to LEAD if PARTNER is the Lead.
  - Sending is never blocked.
- **The columns list every agent today's picker lists, in both columns:** built-in agents, custom workers, and the
  Basalt and Strata agents. Any agent can be either side, PARTNER included as Lead. The only rule is that the two
  sides differ.
- **A stop during a Tandem turn:** if the user stops Basalt or Strata from its pill mid-turn, the turn ends there (as
  Stop does today). There is no restart until the next turn. "Several models at once" with a local partner works as
  today: making the local side ready first frees the GPU of Basalt and Strata.
- **Sync:**
  - `WorkflowMode`, `TandemAuto` and each agent's Start-with setting live with the agent settings, so they reach
    every device from the primary.
  - Basalt and Strata run on the primary, and a connected PC asks the primary to start them, as today. So the
    preset names refer to the primary's presets, which the phone already reads (`/api/basalt` presets).
  - The Lead and Partner picks are saved the way `ChatWorker` and the Code conversation's worker are saved today.

## Constraints
- Basalt and Strata each hold one model. When both sides are on the same server, every hand-over restarts it:
  about 3–25 s for Basalt, a few minutes for Strata. A local llama-server partner follows "Several models at once",
  as today.
- The existing engine tests for Tandem must keep passing unchanged. Engine changes are limited to accepting the
  `partner` role.
- Desktop and phone ship together, in one publish.

## Left to the builder
- How the two-column menu is built in WPF (a templated ContextMenu or a Popup). It must look like the existing menu
  and be keyboard-usable.
- Where exactly in the agent page the Start-with switches sit, so long as they are near the top and not hidden in an
  expander.
- How the Custom controls are shared with the pills: reuse the pill-building code rather than copying it.
- Smoke and self-test coverage. At minimum:
  - The workflow radio round trip, with Automatic swaps.
  - The LEAD, PARTNER, VOICE order.
  - The two-column picker's picks and the greying.
  - The request's `tandem` map built from the picks.
  - The Start-with restart only when the settings differ.
  - The phone routes.
