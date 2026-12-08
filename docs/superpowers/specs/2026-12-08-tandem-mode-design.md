# Tandem mode: a fast model that hands hard spots to a deep one

Approved by the owner 2026-12-08 ("Design will be approved. Autonomously build it").

## Why
On this PC Qwen4-35B (Basalt) answers about 4x faster than Qwen3.8 Flash Next, with about the same accuracy on short
questions. Flash Next is still worth having for hard spots. Tandem mode works on Qwen4 and hands over to Flash Next
only when Qwen4 is stuck, then hands back. It follows the "two tries" rule: two failed attempts at the same check, then
escalate.

## What the user sees
- **Agent settings, Basalt worker's page** (desktop Model Settings tab for the Basalt worker; phone Settings > Agents >
  the Basalt worker), a Tandem section:
  - **Tandem mode** (off by default).
  - **Fast model** and **Deep model**: two Basalt packs (pickers listing Basalt's packs).
  - **Automatic swaps** (on by default): off means the app only suggests a hand-over.
- **In a Code turn**, a status line when it swaps: "Switching to Flash Next: `npm test` failed twice after edits",
  then "Back to Qwen4: `npm test` passes now." On the phone too.
- **Manual hand-over**: while Tandem mode is on, the chat options menu (desktop and phone) has "Next message: deep
  model". The next turn (Chat or Code) runs on the deep model; the one after goes back to the fast model.
- With Automatic swaps off, a stuck turn shows "Qwen4 looks stuck: <reason>. Use Next message: deep model to hand it
  over." once; the turn carries on under the existing guards.

## How it works
- **Turn start (launcher):** when the turn's worker is the Basalt worker and Tandem mode is on with two different packs,
  the launcher makes sure the right pack is loaded first (the fast one, or the deep one for a manual hand-over),
  swapping if Basalt runs the other. So a hand-back that didn't happen mid-turn happens at the next turn.
- **Mid-turn (engine, Code turns' lead loop only):** a stuck detector watches the tool results. When it trips and
  swaps are automatic, the engine asks the launcher to swap packs and waits. The deep model then continues the same
  conversation (it sees everything so far) after a short hand-over note written from facts. When the check that got
  the fast model stuck passes, the engine asks to swap back and the fast model carries on after a note.
- **Swaps (launcher):** Basalt holds one pack per GPU, so a swap is stop + start of Basalt with the other pack
  (12-25 s). This holds for every "models loaded at a time" setting: Never and If they fit swap (two packs never fit
  this card together); Load anyway also swaps, because two Basalt servers on one card crash rather than spill.
  (Ruling: Basalt pairs only in v1. Other worker kinds keep the engine's own MultiModel handling.)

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
- **Request** (Code and Chat requests, only when Tandem applies to this turn's worker):
  `"tandem": {"auto": true|false, "fast": "<fast model display name>", "deep": "<deep model display name>", "phase": "fast"|"deep"}`.
  `phase` is the phase the turn starts in ("deep" for a manual hand-over; then no mid-turn swaps happen).
- **Swap request** (engine to launcher, via `launcher_call`): event `"tandem_swap"` with `id`, `to` ("deep"|"fast"),
  `reason` (plain text). Answer line: `{"id", "ok": true, "model": "<model id Basalt now serves>"}` or
  `{"id", "ok": false, "error": "<text>"}`. Without a launcher, the answer is none: no swap.
- **Status event** (engine to launcher): `emit("tandem", phase="deep"|"fast"|"stuck"|"suggest", reason=..., model=<display name>)`.
  The launcher shows it as a status line in the turn (desktop and phone).
- **Settings** (`AppSettings`): `TandemMode` (bool, false), `TandemFastPack`, `TandemDeepPack` (pack paths, ""),
  `TandemAutoSwap` (bool, true); a one-shot `TandemNextDeep` (bool, not persisted across app restarts is fine).

## Out of scope (v1)
Chat turns' mid-turn swaps (Chat has no checks to fail), Strata or local GGUF pairs, more than two models, per-chat
Tandem settings.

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
