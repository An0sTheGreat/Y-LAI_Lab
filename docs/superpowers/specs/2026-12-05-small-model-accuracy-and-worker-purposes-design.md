# Small-model accuracy and worker purposes — design

Date: 2026-12-05. Status: draft for the owner's approval.

## Why

The owner runs small local models (Qwen 3.8 Flash Next on Basalt/Strata, 27B GGUFs on llama-server) as Agent Orchestrator's
workers. Small models follow the first few instructions closely and lose the rest, get confused by long tool lists, and
pay heavily when a long conversation has to be re-read because the start of the prompt changed. The goal is answers that
are more accurate and turns that are faster, without the user having to hand-tune each worker. A worker should be set up
for what it is used for (chatting, research, coding…) in one click, and picking its model afterwards must not undo that.

## Goals

1. **Worker purposes.** A custom worker gets a purpose when it is created; any worker's purpose can be changed later. The
   purpose sets the worker's role prompt, sampling and tool set, layered so that picking a model never clobbers it and the
   user's own edits always win.
2. **Custom workers start from the Lead prompt**, not the stock "You are an implementer" text.
3. **Shorter prompts, hard rules first.**
4. **Fewer tools per turn.**
5. **A stable prompt start**, so Basalt / llama-server reuse the stored conversation instead of re-reading it.
6. **Tuning that removes whole classes of mistakes:** per-purpose sampling, tool calls that cannot come out malformed
   where the server supports it, and checks that run by themselves after file edits.
7. **A tidy MODEL PRESETS header**: one row, uniform controls, with the new Purpose dropdown.

## Non-goals

- The thinking-effort pill above the chat box is unchanged: the level the user picks there wins, as now. Purposes do not
  set a thinking level.
- No change to how models are downloaded, loaded or shared, or to Basalt/Strata themselves.
- No new purposes beyond the list below; no user-defined purposes (Default + edits covers that).

## Anti-goals (a failure even if it works)

- Picking or changing a worker's model silently changes a value the user typed, or drops the purpose's adjustments.
- An existing worker behaves differently after the update without the user choosing a purpose for it.
- Prompts get shorter by losing a rule that prevents real damage (claiming results it did not get, writing outside the
  folders, skipping verification).

## Approaches considered

- **A. The purpose is a layer under the user's edits (chosen by the owner).** The worker stores its purpose id. Its effective
  settings are `app defaults → model's recommended values (GGUF metadata) → inherited Implementer values (custom local
  workers, as today) → purpose → what the user typed`. A model change recomputes the lower layers and the purpose applies on
  top again; typed values stay.
- B. The purpose writes fixed values at creation. Simplest, but its values become indistinguishable from typed ones, never
  adapt to the model picked later, and changing purpose cannot tell its values from the user's.
- C. The purpose is applied like a model preset when the model is picked. Reuses presets, but overwrites whatever the fields
  hold, the user's edits included.

## The purposes

Each has a name, a one-line description (shown in the picker and the dropdown), a role text appended to the base prompt,
a sampling style and a tool profile.

| Purpose | Description (as shown) | Role text gist | Sampling | Tools |
|---|---|---|---|---|
| Default | Starts from the Lead prompt and the model's own settings. Tune everything yourself. | none | model's own | today's set |
| General Communications | Everyday questions, writing and conversation. | answer directly, plain language | model's own | utilities, web search when switched on, image generation, memory; no browser/computer unless the user switched them on |
| Research | Finds and checks facts on the web, with sources. | search before answering factual questions, cite sources, say when unsure | precise | web search + fetch always, utilities, memory |
| Coding | Writes and fixes code precisely. | read before editing, smallest complete change, verify | precise | file tools, run_command, run_checks, todo; no image generation or computer |
| Web Development | Builds and fixes web pages and web apps. | as Coding, plus check pages in the browser | precise | Coding's + browser |
| Program Development | Larger multi-file programs and apps. | as Coding, plus keep a todo checklist and run the build/tests | precise, max tool steps raised (builder picks, at least 1.5× today's default) | Coding's |
| Code Review | Checks changes for bugs and missed requirements; changes nothing. | the existing reviewer prompt | precise | read-only file tools, run_checks. Sets Kind = Extra reviewer |

Role texts are at most about 60 words each; the builder writes them in the style of the existing prompts.

**Sampling styles** (applied on top of the model's recommended values):
- *Model's own*: no change.
- *Precise*: temperature = min(model's recommended, 0.6); top_p = min(model's recommended, 0.95). Nothing else changes
  (going below 0.6 makes thinking models repeat themselves). A remote API model with no recommended values gets
  temperature 0.6, top_p 0.95.

**Tool profiles** filter what a turn offers; they never add a tool the user's switches or access level do not allow
(e.g. Coding in Chat without Full/Super access still has no file tools). Default offers exactly today's set.

**Built-in roles** (Lead, Implementer, Reviewer) also get the Purpose dropdown and start on **Default**. **Existing custom
workers** start on Default too.

**Where a purpose applies** (calls made while writing this up):
- **Role text lives in the engine, not the prompt field.** The engine appends the purpose's role text under the worker's
  "YOUR ROLE" header; the System prompt box holds only what the user typed, added after it. The box shows the purpose's
  text above it, read-only, as a hint ("Added by Coding: …"). Changing purpose never touches the box.
- **Kind:** Code Review sets a custom worker's Kind to Extra reviewer; moving it to another purpose sets Kind back to
  Specialist. Built-in roles have no Kind; for them Code Review means sampling and role text only.
- **Tool profiles** filter Chat turns. In Code, the lead always keeps the Code tool set (file tools, todo, run_checks,
  run_command, delegate); a profile there removes only extras (browser, image generation, computer). Delegated
  sub-agents keep their own tool sets.
- **Sampling and role text** apply wherever the worker answers: Chat, Code, and when it is delegated to.
- Program Development's raised tool-step limit applies to its own turns only.
- A typed temperature or top_p is never capped by Precise; the "from <purpose>" hint shows only where the purpose actually
  changed the value.

## Creating a worker: the purpose picker

"Custom worker…" (desktop + menu, and the phone app's Add worker) first opens a window:

```
 New worker — what will you use it for?
 ┌────────────────────────────────────────────────────────┐
 │ Default                                                │
 │   Starts from the Lead prompt and the model's own…     │
 │ General Communications                                 │
 │   Everyday questions, writing and conversation.        │
 │ Research          …                                    │
 │ Coding            …                                    │
 │ Web Development   …                                    │
 │ Program Development …                                  │
 │ Code Review       …                                    │
 └────────────────────────────────────────────────────────┘
                                              [Cancel]
```

One click on a row creates the worker with that purpose (title "WORKER n" as now) and opens its tab; Cancel creates
nothing. The window uses the app's existing dialog style and is mirrored to the phone app the way other choices are.
The model is still picked afterwards, as now.

## Changing purpose later: the MODEL PRESETS header

The header becomes one row of uniform controls (same height, the app's dropdown style), never wrapping:

```
 MODEL PRESETS  [Qwen3.8-27B-Uncensored]  Purpose [Coding ▾]  Preset [Qwen 3.8 27B Unc… ▾]      Revert  [Save]  🔓
```

- **Purpose ▾**: the purposes with their descriptions. Choosing one updates the fields that still show defaults and the
  role-text hint above the prompt box; typed values and the typed prompt stay. Nothing is written until Save, like every
  other field.
- **Preset ▾** replaces today's "Presets" text button and the separate "Save to '…'" button: its label shows the preset
  last applied or saved (or "None"), its menu keeps today's items, with "Save to '<name>'" first when a preset is active.
- The model chip and the preset label trim with an ellipsis; Revert, Save and the padlock stay right, as now. The padlock
  greys the Purpose dropdown like the rest.
- Fields that came from the purpose say so (e.g. the field hint reads "from Coding"), as model defaults do today.
- The phone app's worker settings get the same Purpose dropdown.

## The layering rule (the core of A)

- The purpose is stored on the worker (new field, id string; "" = Default).
- The purpose is part of the *defaults*, so the existing rule "a value equal to its default is not stored" keeps working:
  only what the user typed is stored, and every default (model, inherited, purpose) is recomputed whenever the model or
  purpose changes.
- Applying a model preset fills fields as today: those become typed values.
- What reaches the engine (config.json `roles.*` / `custom_workers[]`) is the effective result, plus the purpose id so the
  engine can apply the tool profile and role text.

## Prompts (goal 3)

- Rewrite `prompts/lead.txt`, `lead_pi.txt`, `chat.txt`, `ponytail.txt`, and trim `implementer.txt`, `planner.txt`,
  `reviewer.txt`: the five or six rules that prevent real mistakes come first (claim only what tools showed; read before
  editing; stay in the folders; verify before finishing; ask only when blocked), then how to work, then the rest.
- Move what is rarely needed out of the always-sent prompt: the PROJECT.md / start-project instructions become a short
  pointer to the existing init-projMD and start-project skills.
- Targets: lead.txt at most about 550 words (from about 1,030), ponytail.txt at most about 200 (from about 520), chat.txt
  at most about 180. No rule in the anti-goals may be lost; a reviewer checks old against new.
- Ponytail is added only to coding work: Code turns and workers whose purpose is Coding, Web Development, Program
  Development or Code Review (and Default in Code). Not to General Communications or Research chats.

## Fewer tools (goal 4)

- The turn's tool list = today's list filtered by the worker's purpose profile.
- In Chat, General Communications gets no `delegate` and no `browser`; Research keeps `browser` (reading pages helps) but
  not `delegate`. `computer` stays wherever the user approved apps. No new toggles.

## A stable prompt start (goal 5)

Within one conversation the system prompt and tool list should be byte-identical from turn to turn unless the user
changed a setting. Specifically:
- The memory "about you" block moves from the system prompt to the per-message note (where knowledge and relevant memory
  already go).
- Notes that carry changing values (the image note's size, "PROJECT.md exists: yes/no") move to the per-message note or
  are dropped.
- Tools are listed in a fixed order.
- A check (self-test or smoke) builds the system prompt and tool list twice for consecutive turns of one conversation and
  asserts they are identical.

## Accuracy tuning (goal 6)

- Per-purpose sampling: above.
- **Tool calls that cannot come out malformed.** llama-server already runs with `--jinja`, which constrains tool calls
  for supported templates; the builder confirms Flash Next / Qwen templates are covered. For Basalt and Strata the builder
  checks whether their OpenAI endpoint constrains tool calls; if one offers an option, AO turns it on; if neither does,
  that is reported, not built around.
- **Checks after edits.** In a Code turn, when the model gives its final reply after editing files and has not run
  run_checks or a command since its last edit, the engine runs run_checks itself. If checks fail, their output goes back
  to the model as a note and it continues; at most two such rounds per turn, then the reply stands with the failure shown.
  Projects with no checks are unaffected. This applies to every Code turn (any worker, any purpose), with no switch; each
  run is bounded by run_checks' existing time limits.

## What changes for everyone, and what doesn't

- The prompt rewrites, the stable prompt start, the fixed tool order and the checks after edits apply to all workers,
  Default included: they are the point of goals 3–6. "Existing workers behave the same" means their stored settings and
  tools are untouched until a purpose is chosen.
- One deliberate exception: a custom worker whose System prompt was left blank used to get the stock implementer or
  reviewer text; it now gets the Lead prompt (goal 2). Workers with a typed prompt keep it. Sampling inheritance from the
  Implementer stays as today.

## What's left to the builder

Exact role texts, the max-tool-steps number for Program Development, how the field hints show "from <purpose>", the
dropdown's exact visuals within the app's existing styles, and how the phone app lays out the picker.
