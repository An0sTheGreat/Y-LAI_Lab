# Film from one prompt

Status: built on 2026-12-31 on the owner's word ("extreme autonomy ... from a simple prompt to a complete film, fully local"). It builds on
`2026-12-31-one-pass-storyboard-design.md`.

## What it does

Generate on the Video tab, the phone, a connected PC, or a chat's video tool takes one sentence (and a first frame, when there is one) and
returns a finished film. Nothing is asked in between.

1. **Write.** The shot planner gets `STORYBOARD_PLAN`. A detailed idea is followed beat by beat; a bare premise is directed: a small story, about one
   shot every 5 s, each from another place, with a reason for each camera move.
2. **Paint.** Shot 1 first, unless the user gave a first frame. Every other picture is painted from it with Krea 2's identity LoRA. Somebody alone in a
   picture is painted from their own part of the first frame, so clothes don't pass between people and the camera can stand elsewhere.
3. **Check.** The planner looks at each picture next to the first frame and lists serious faults, with words that should mend them. A faulty picture is
   painted again at most twice; the try with the fewest faults stays. Looking at shot 1 also gives each person's box.
4. **Film.** One H3 render with every picture pinned on its cut (`h3_scene`), then the sound is brought to level.

## Where it lives

- `engine/orchestrator.py`: `storyboard_write`, `storyboard_check`, `scene_reference`, `storyboard_model` (a local model's thinking is capped and its
  vision goes on the GPU).
- `MainWindow.Film.cs`: `FilmAsync` (the whole run), `PaintCheckedAsync`, `CheckStillsAsync`. It works the Storyboard tab's own board, so the film can
  be changed there afterwards. `EnqueuePlannedVideoAsync` calls it when the prompt has no storyboard of its own.
- `engine/video_join.py --level`: the sound.

## Findings worth keeping

- A reference picture's own view wins over "seen from behind" unless the words describe the back (no face, eyes or glasses).
- The whole first frame as a reference copies its background and mixes two people's clothes; a cut-out of one person does neither.
- A model's box comes back with a name of its own ("robot" for "the robot") or in thousandths.
- Muse Glimmer thinks for thousands of tokens by default; 500 are enough to check a picture, 2000 to write a film.
