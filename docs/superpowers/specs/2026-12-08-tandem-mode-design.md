# Tandem mode: a fast model that hands hard spots to a deep one

Approved by the owner 2026-12-08 ("Design will be approved. Autonomously build it"). Generalised the same day ("make this
doable with any models at any role"): a Tandem pairs any two agents, not just two Basalt packs. The sections below
are the current design.

## Why
On this PC Qwen4-35B (Basalt) answers about 4x faster than Qwen3.8 Flash Next, with about the same accuracy on short
questions. Flash Next is still worth having for hard spots. Tandem mode works on Qwen4 and hands over to Flash Next
only when Qwen4 is stuck, then hands back. It follows the "two tries" rule: two failed attempts at the same check, then
escalate.

## What the user sees
- **Agent settings, on any agent's page** (desktop Model Settings, the agent's tab; phone Settings > Agents > the
  agent), a Tandem section:
  - **Tandem mode** (off by default): this agent does the work and hands hard spots to its partner.
  - **Hand hard spots to**: any other agent (built-in roles and custom workers, local, Basalt, Strata or remote API).
  - **Deep pack** (shown when the partner is the Basalt agent) and **Fast pack** (shown when this agent is the Basalt
    agent): which Basalt pack each side runs, so two packs of the one Basalt agent can pair (Qwen4 + Flash Next).
  - **Automatic swaps** (on by default): off means the app only suggests a hand-over.
- **In a turn**, a status line when it swaps: "Switching to Flash Next: `npm test` failed twice after edits", then
  "Back to Qwen4: `npm test` passes now." On the phone too.
- **Manual hand-over**: while the chat's agent has Tandem on, the chat options menu (desktop and phone) has "Next
  message: <partner>". The next turn runs on the partner (its pack); the one after goes back.
- With Automatic swaps off, a stuck turn shows "<agent> looks stuck: <reason>. Use Next message: <partner> to hand it
  over." once; the turn carries on under the existing guards.

## How it works
- Settings live per agent (keyed by the agent's id: a built-in role or a custom worker id), so any agent can be the
  fast side or the deep side, and a delegated worker or a project run's role with Tandem on gets it too.
- **Turn start (launcher):** the turn's agent is made ready as today; when it is the Basalt agent with Tandem on and a
  Fast pack, that pack is the one loaded. A manual hand-over runs the turn as the partner (with its Deep pack).
- **Mid-turn (engine, any tool loop whose agent has Tandem on):** the stuck detector trips; with automatic swaps the
  engine asks the launcher to make the partner ready (`tandem_swap`), then continues the same conversation on the
  partner's model after a short hand-over note. When the check that got it stuck passes, it asks to make the fast
  agent ready again and switches back.
- **Making an agent ready (launcher), honoring "models loaded at a time":**
  - Basalt agent: Basalt runs that pack (stop + start when another pack runs; Basalt holds one pack per GPU).
  - Strata agent: Strata is started as for a turn.
  - Local agent (this PC's llama-server): the GPU is freed of Basalt/Strata as for a turn; the engine then loads the
    model through its own loader, which follows the setting (Never: the other model is unloaded; If they fit: both
    stay when they fit; Load anyway: both stay).
  - Remote API agent: nothing to load.

## Stuck signals (engine; tuned by the test runs)
A "try" is a failing check followed by edits. Stuck is any of:
1. **Same check failing twice after edits:** a `run_command`/`run_checks` result with a non-zero EXIT for the same
   command, with at least one file edit between the two failures.
2. **The repeat guard's first warning** (the same call with the same result past CALL_REPEATS).
3. **The text-loop detector** firing.
4. **The step cap** reached in the fast phase.
Not stuck: a command failing again with no edit between (that is REPEAT_NOTE's case), or a new, different failure.

**Solved:** in the deep phase, the command that tripped signal 1 passes (EXIT 0). Other signals have no command to
re-run: the deep model then finishes the turn and the next turn starts on the fast model.

**Caps:** at most 2 hand-overs per turn. If the deep model trips a stuck signal, or a third hand-over is due, the turn
stops with "Both models got stuck on <reason>" and what was tried. A failed swap (Basalt didn't come up) goes back to
the fast pack, says so, and the turn ends with that error.

## Interface (engine and launcher must agree)
- **Request** (Chat, Code and project-run requests): `"tandem": {"<agent id>": {"deep": "<partner agent id>", "auto": true|false}, ...}`,
  one entry per agent with Tandem on and a valid partner. The engine names both sides with its own display names.
  A manual hand-over turn is just a turn whose `worker` is the partner (no tandem entry is needed for it).
- **Swap request** (engine to launcher, via `launcher_call`): event `"tandem_swap"` with `id`, `agent` (the fast
  agent's id, whose settings name the partner and packs), `to` ("deep"|"fast"), `reason`. The launcher makes that
  side's agent ready and answers `{"id", "ok": true, "model": "<served model id>"}` (model only for Basalt/Strata) or
  `{"id", "ok": false, "error": "<text>"}`. The engine then switches to that agent's client and sampling, and its model
  (the answer's, else its own loader's). Without a launcher, the answer is none: no swap.
- **Status event**: `emit("tandem", phase="deep"|"fast"|"stuck"|"suggest", reason=..., model=<display name>)`.
- **Settings** (`AppSettings.Tandem`): a map agent id -> `{On (false), Deep (""), DeepPack (""), FastPack (""),
  Auto (true)}`; plus a one-shot `TandemNextDeep` (not saved).

## Out of scope (v1)
More than two agents in a chain, per-chat Tandem settings, Pi-engine turns.

## Tests
- Engine (pytest, fake client and fake launcher): each stuck signal trips; no trip on a repeat without edits or on a
  new failure; auto off emits one suggest and never swaps; solved swaps back; deep-phase stuck stops the turn; two
  hand-overs cap; failed swap ends the turn; manual "deep" phase never swaps.
- Launcher (self-test and Basalt smoke with fakes): the request carries `tandem` only when it applies; the pre-turn
  ensure picks the fast pack, or the deep pack once for a manual hand-over; the swap handler stops and starts with the
  right pack and answers with the served model; settings and phone round trip.
- Tuning (real Basalt, Qwen4 + Flash Next): a few Code tasks in a scratch project, from easy (expect no hand-over) to
  hard (expect one), recording hand-overs, false alarms, whether the deep model solved it, and time; thresholds
  adjusted from what they show.
