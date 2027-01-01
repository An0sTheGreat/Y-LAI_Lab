# Film from one prompt

Status: built on 2026-12-31 on the owner's word ("extreme autonomy ... from a simple prompt to a complete film, fully local"). It builds on
`2026-12-31-one-pass-storyboard-design.md`.

## What it does

Generate on the Video tab, the phone, a connected PC, or a chat's video tool takes one sentence (and a first frame, when there is one) and
returns a finished film. Nothing is asked in between.

1. **Write.** The shot planner gets `STORYBOARD_PLAN`. A detailed idea is followed beat by beat; a bare premise is directed: a small story, about one
   shot every 5 s, each from another place, with a reason for each camera move.
2. **Cast.** Everybody gets their own picture first: full length, alone, before a plain wall (`scene_portrait`). Who is seen in the user's first
   frame is cut out of it instead. The user can put a picture of their own in its place.
3. **Paint.** Each shot's picture is painted from the pictures of the people in it, with Krea 2's identity LoRA. So nobody has to be in shot 1, the
   camera can stand anywhere, and two people keep their own clothes.
4. **Check.** The planner looks at each picture next to its people's own pictures and lists serious faults, with words that should mend them. A faulty
   picture is painted again at most twice; the try with the fewest faults stays.
5. **Film.** One H3 render with every picture pinned on its cut (`h3_scene`), then the sound is brought to level. A film over 20 s, or at a Quality the
   card can't hold for its whole length, is rendered in even parts that meet at a cut (`scene_parts`). Every way to cut it is saved with the storyboard,
   and the Quality picked when it is filmed decides.

## Where it lives

- `engine/orchestrator.py`: `storyboard_write`, `storyboard_check`, `scene_reference`, `storyboard_model` (a local model's thinking is capped and its
  vision goes on the GPU).
- `MainWindow.Film.cs`: `FilmAsync` (the whole run), `PaintCheckedAsync`, `CheckStillsAsync`. It works the Storyboard tab's own board, so the film can
  be changed there afterwards. `EnqueuePlannedVideoAsync` calls it when the prompt has no storyboard of its own.
- `engine/video_join.py --level`: the sound.

## Findings worth keeping

- A reference picture's own view wins over "seen from behind" unless the words describe the back (no face, eyes or glasses).
- The whole first frame as a reference copies its background and mixes two people's clothes. One picture for each person does neither, also with two
  of them in the shot (42 s to paint, 22 s with one).
- Krea places people from left to right in the order it gets their pictures, whatever the words say, so the engine orders them by the side the plan
  gives each (`scene_people`). It also has to be told how many there are, or it paints one of them twice.
- A boot or a hand in the foreground: describe and reference only who is really in view, or the whole person is painted.
- The writer's rules must not hold examples a story could use: a small model copies them word for word.
- A render that is given the picture of somebody who comes later can show them early, so each part knows only its own people.
- Two alike pictures at the start and end of a shot hold the camera still, whatever the action says.
- A model's box comes back in thousandths at times.
- Muse Glimmer thinks for thousands of tokens by default; 500 are enough to check a picture, 2000 to write a film.
