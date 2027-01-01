# One-pass Storyboard Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A storyboard of up to 20 s renders as one MiniMax H3 video, planned by a writer that sees the first frame, with each shot's picture pinned on its cut.

**Architecture:** The engine asks the writer once for the whole plan (the format proven on the second test scene) and builds every prompt from it in code. Pictures in the scene prompt are named by token (`<Picture shot2>`); the launcher numbers them, pins them and sends one job. Painting adds the first frame as a reference through the image server already in use.

**Tech Stack:** Python 3 stdlib (`engine/orchestrator.py`), C# / WPF .NET (`launcher/AgentOrchestrator`), plain JS (`web/js/storyboard.js`), ComfyUI, sd-server.

**Spec:** `docs/superpowers/specs/2026-12-31-one-pass-storyboard-design.md`

## Global Constraints

- One H3 render up to 20 s (`VideoGen.MaxSeconds`); longer storyboards, LTX, and a missing reference build keep today's shot-by-shot path.
- At most nine reference pictures; the rest are pinned without being a reference. Every pin lies inside the clip.
- Shots are 2 to 10 whole seconds and add up to the length picked. An idea with no cut is one shot.
- Size: the Quality picked, lowered to 92% of the card's memory by `EstimateVramGb`; sides round down to 32.
- No more permanent buttons than today. No new programs. Ask the owner before copying or downloading the LoRA.
- Work in a worktree. Commit by path. Never stage `dist/*.exe`, `docs/concepts/storyboard-concept.html` or files of other sessions. No story text or pictures from the owner in the repo; tests use the lighthouse keeper.
- The running app uses the engine from the main checkout, so nothing merges before Task 6 passes. Publish only when the owner says so.

## Decisions this plan makes

- The writer's format is the second test's, not the shot planner's: it also gives place, framing, opening and ending, which the picture prompts need. Code maps it to the plan keys (`look`, `in_view`) that `h3_shots` reads, so the shot-by-shot path still works.
- No `<Subject N>` for the place: the second test had four places and kept each in its shot's text.
- The Look box holds the style words and LoRA tags every picture is painted with. People's looks live in the plan's cast.
- The character crops are cut when the board is sent, from the picture the writer saw.

## Review Focus

1. The writer gives no box, or one outside the picture: that character stays text only and nothing fails. (Task 1)
2. The owner drops another picture on shot 1 after writing: the old boxes are not used on it. (Task 5)
3. A storyboard picture was deleted before Generate: the video falls back to shot by shot and the log says why. (Task 3)
4. One cast name inside another ("the keeper", "the keeper's son"): each gets their own subject number. (Task 1)
5. A writer that can't take the picture answers with an error: it is asked again without it, and the page says so. (Task 2)

---

### Task 1: The scene plan and its prompt

**Files:** Modify `engine/orchestrator.py` (beside `h3_clip`); Test `tests/test_orchestrator.py`

**Interfaces — Produces:**
- `scene_plan(text: str) -> dict`: a writer's reply as the kept plan, `{}` when it has no usable shot: `look`, `music`, `sound`, `cast` [{`name`, `look`, `voice`, `box`?}], `shots` [{`seconds`, `in_view`, `camera`, `summary`, `place`, `framing`, `action`, `opening`, `shown`, `sound`}], `ending` {`in_view`, `place`, `picture`, `camera`, `shown`}.
- `scene_problem(plan: dict, seconds: int, idea: str) -> str`: why to ask again, `""` when fine.
- `fit_seconds(lengths: list[int], total: int) -> list[int]`
- `scene_picture(plan: dict, look: str, k: int) -> str`: the picture prompt of shot `k`, or of the ending when `k == len(shots)`.
- `h3_scene(plan: dict, ending: bool = True) -> str`: tokens `<Picture first>`, `<Picture cast1>`, `<Picture shot2>`, `<Picture end>`.

- [ ] **Step 1: Write the failing tests**, on a `KEEPER` reply (style, one cast member with a box, shots of 6/4/4/6 s where shot 3 has nobody, an ending with nobody, the line "Welcome home."):

```python
def test_scene_prompt_names_each_picture_on_its_cut(self):
    plan = orchestrator.scene_plan(json.dumps(KEEPER))
    prompt = orchestrator.h3_scene(plan)
    for line in ("<Subject 1> is the keeper in <Picture cast1>:", "<Picture first> is the first frame of [Shot 1].",
                 "<Picture shot2> is the first frame of [Shot 2].", "<Picture shot3> ([Shot 3] first frame): fully_preserved",
                 "<Picture end> is the last frame of [Shot 4].", "[Shot 2] At 00:06.000, the shot cuts to ", "[Shot 3] At 00:10.000, ",
                 "[Shot 4] At 00:14.000, ", "The shot begins from <Picture shot4>.", "The shot ends on <Picture end>.",
                 "<Subject 1> (S1), in a low voice, says: <d>[English] Welcome home.</d>"):
        self.assertEqual(prompt.count(line), 1, line)
    self.assertNotIn("the keeper turns", prompt)          # people go by their subject number
    self.assertNotIn("<Picture end>", orchestrator.h3_scene(plan, ending=False))

def test_scene_plan_drops_a_bad_box_and_keeps_names_apart(self):
    for box in (None, [0.1, 0.2], [0.5, 0, 0.4, 1], [0, 0, 1.4, 1], "left"):
        plan = orchestrator.scene_plan(json.dumps({**KEEPER, "cast": [{**KEEPER["cast"][0], "box": box}]}))
        self.assertNotIn("box", plan["cast"][0])
        self.assertIn("<Subject 1> is the keeper in <Picture first>:", orchestrator.h3_scene(plan))
    two = {**KEEPER, "cast": [KEEPER["cast"][0], {"name": "the keeper's son", "look": "a tall boy"}]}
    two["shots"] = [{**KEEPER["shots"][0], "who": ["the keeper", "the keeper's son"], "action": "The keeper waves to the keeper's son."}, *KEEPER["shots"][1:]]
    self.assertIn("<Subject 1> waves to <Subject 2>.", orchestrator.h3_scene(orchestrator.scene_plan(json.dumps(two))))

def test_scene_problem_and_seconds(self):
    plan = orchestrator.scene_plan(json.dumps(KEEPER))
    self.assertEqual(orchestrator.scene_problem(plan, 20, 'She says "Welcome home."'), "")
    self.assertIn("add up to 20", orchestrator.scene_problem(plan, 15, ""))
    self.assertIn("Farewell", orchestrator.scene_problem(plan, 20, 'She says "Farewell."'))
    whole = {**plan, "shots": [{**plan["shots"][0], "seconds": 20}]}
    self.assertEqual(orchestrator.scene_problem(whole, 20, ""), "")      # no cuts: one shot of the whole length
    self.assertEqual(orchestrator.fit_seconds([6, 4, 4, 4], 20), [6, 5, 5, 4])
    self.assertEqual(orchestrator.fit_seconds([10, 10, 5], 20), [7, 8, 5])
    self.assertEqual(orchestrator.fit_seconds([1, 9], 10), [2, 8])

def test_scene_picture_describes_only_what_it_shows(self):
    plan = orchestrator.scene_plan(json.dumps(KEEPER))
    close = orchestrator.scene_picture(plan, "Soft gouache anime. <lora:style:1>", 3)
    self.assertTrue(close.startswith("Soft gouache anime. Close-up"))
    self.assertTrue(close.endswith("<lora:style:1>"))
    self.assertEqual(close.count("The keeper is the only person in the picture."), 1)
    self.assertNotIn("rubber boots", close)               # "shown" replaces the whole look
    self.assertIn("There is nobody in the picture.", orchestrator.scene_picture(plan, "x", 4))
```

- [ ] **Step 2:** `python -m unittest tests.test_orchestrator -k scene_` fails with `has no attribute 'scene_plan'`.
- [ ] **Step 3: Implement.** Prompt layout and wording follow MiniMax's reference format in this order: `subject_definitions`, `summary` (`[keyframe completion + reference generation] The target video is one N-second scene in K shots with …`), `retention_analysis`, `detailed_description` (`<look>, with fluid motion that never freezes.` then the shots), `overall_soundscape`, `non_diegetic_music`. A shot reads `[Shot k] At mm:ss.mmm, the shot cuts to <framing>. The shot begins from <Picture shotk>. <place>. <action>`; shot 1 `[Shot 1] The scene opens on <framing>.` Names are replaced longest first, whole words, any case. A box counts when it is four numbers with 0 ≤ left < right ≤ 1 and 0 ≤ top < bottom ≤ 1. `fit_seconds` lifts every shot to 2 s, then moves one second at a time: added to the shortest (first on a tie), taken from the longest. `scene_problem` checks the sum, 2–10 s (a lone shot is exempt), names outside the cast, and each quoted line of the idea.
- [ ] **Step 4:** the same command passes.
- [ ] **Step 5:** commit `engine/orchestrator.py tests/test_orchestrator.py`: "Storyboard: a scene's plan as one H3 prompt".

### Task 2: The writer sees the picture and plans once

**Files:** Modify `engine/orchestrator.py` (`ClaudeWriter.complete`, everything from `STORYBOARD_LOOK` to `storyboard_revise`, `split_video_prompt`'s `kept` and `check_moves`); Test `tests/test_orchestrator.py`

**Interfaces**
- Consumes: Task 1.
- Produces, for the launcher:
  - request `{worker, idea, look, seconds, has_picture, picture}`; `look` is the Original prompt, `picture` a `data:` URL (absent: none).
  - answer `{look, video_prompt, plan, scene, saw_picture, shots: [{seconds, prompt, cut, camera, action, summary, picture, refer, still_at: 0}], ending: {camera, picture, refer}}`. `ending` and `scene` only up to 20 s. `picture` is `""` for shot 1 with `has_picture`. `refer`: somebody from the cast is in it. `prompt`: the shot's own prompt for the shot-by-shot path.
  - revise request `{worker, revise: {index, look, plan, change}}`, `index == len(shots)` for the ending; answer `{camera, action, picture, refer, prompt, scene, plan}`.

- [ ] **Step 1: Write the failing tests.**
  - `test_storyboard_plans_once_from_the_picture`: a fake client that returns `KEEPER`; with `picture` the user message is a list holding an `image_url` part with that URL; one call in all; four shots with `cut` `[False, True, True, True]`, `picture` of shot 1 `""`, `refer` `[True, True, False, True]`, `ending["refer"]` False, `saw_picture` True, and `scene == h3_scene(plan)`.
  - `test_storyboard_keeps_a_whip_inside_its_shot`: an idea with a whip to one person, a snap back and two cuts; the fake plan has three shots with both moves in shot 1; the answer has three shots and shot 1's action holds both places; no second call.
  - `test_storyboard_asks_again_then_fits`: replies that add up to 18 s; `PLAN_TRIES` more calls, each told `add up to 20`; the last one's seconds still sum to 20.
  - `test_storyboard_writer_without_eyes`: a client that raises `WorkflowError` on a list message: asked again with text only, `saw_picture` False, and no `box` in the plan. A local role whose `vision_problem` is set gets text at once.
  - `test_storyboard_over_20_seconds_keeps_shot_prompts`: 30 s: no `scene`, no `ending`, every later shot's prompt holds `<Picture 2> is the first frame of [Shot 1].` and its framing.
  - `test_storyboard_revise_rebuilds_the_scene`: changing shot 2 returns its new picture and a `scene` with the new action; index 4 changes the ending.
  - extend `test_a_claude_writer_runs_claude_code_with_its_model_and_effort`: a message with a picture runs with `--input-format stream-json --output-format stream-json --verbose`, its stdin holds a base64 `image` block, and the answer is read from the `"type": "result"` line.
  - Delete the three tests of the removed rules (`…a_look_shots_and_a_still_prompt_per_shot`, `…lands_a_later_still_partway_in…`, `…gives_a_second_camera_move_its_own_shot`): the spec removes that behaviour.
- [ ] **Step 2:** `python -m unittest tests.test_orchestrator -k storyboard -k claude_writer` fails.
- [ ] **Step 3: Implement.** One constant `STORYBOARD_PLAN` with the writer's format and rules (exact copy below; `SECONDS` and `START` are replaced), temperature 0.4, 8000 tokens. `START` is one of: seen — "You are shown the picture the video starts on, and the user's idea."; unseen — "The video starts on the user's picture, which you can't see: go by the original prompt and the idea, and leave out \"box\"."; none — "There is no picture yet: the first shot's \"opening\" is painted and the video starts on it. Leave out \"box\"." The video prompt is one `Shot k (n s), <framing>: <action>` line per shot, built by code. Remove `STORYBOARD_LOOK`, `STORYBOARD_SCRIPT`, `CAMERA_MOVE`, `camera_sentences`, `dropped_camera`, `camera_moves_twice`, `STORYBOARD_STILL_RULES`, `STORYBOARD_STILL`, `STORYBOARD_MOMENT`, `storyboard_still`.

```text
You plan a SECONDS-second video that one video model renders in a single pass. START Reply with JSON only:
{"style": "one or two sentences: the picture's art style, line work, palette and grain",
 "cast": [{"name": "short name used everywhere, like 'the keeper'", "look": "age, face, hair, build and clothes exactly as in the picture; nothing they hold", "voice": "their voice in a few words", "box": [left, top, right, bottom] as fractions of the picture, tight around the whole person}],
 "shots": [{"seconds": whole number, "who": ["names in this shot"], "camera": "the framing in 2 to 5 words", "summary": "what happens, in one sentence", "place": "the place as this shot sees it: what closes the background, the weather, where the light comes from and its colour", "framing": "the camera setup the shot opens on and where everyone is in the frame", "action": "what happens, in order, with the camera's moves", "opening": "the frozen first instant as a still picture: the framing, each person's pose, what each hand holds or touches, where they look", "shown": {"name": "the words of their look that this framing shows, always with the collar and its colour; a close-up of a face shows no trousers or boots"}}],
 "ending": {"who": ["names"], "camera": "as above", "place": "as above, at the last instant", "picture": "the frozen last instant as a still picture", "shown": {"name": "as above"}},
 "sound": "ambience and effects through the whole video", "music": "one continuous score and how it develops"}
Rules:
- A new shot only where the idea cuts. A follow, whip, swing or pull-back stays inside its shot. Keep every beat, camera direction and spoken line of the idea, in order, and add none.
- Shots are 2 to 10 seconds, give each the time its beats need, and add up to exactly SECONDS. An idea with no cut is one shot of the whole length.
- The first shot starts exactly as the picture stands. Never ask for something the picture already shows, and say first how people get from that pose into the action.
- Name each camera move with its amplitude (small, large) and speed (slow, medium, fast). Actions run on from each other: nobody holds a pose and waits.
- Write a spoken line as: NAME, in VOICE, says: <d>[English] the words</d>, with the language it is in.
- With an original prompt, take "style" and every "look" from it, in its own words.
- Everywhere but in "look", call people only by their cast names and never describe their looks. "opening" and "ending" are still pictures: no movement, sound or speech in them. They say only what is there, never what is missing or not yet: for a lamp still out, "a black, dark lamp room". Name the shot size first and keep to it: a close-up is the face filling the picture, with nothing below the shoulders and nothing in the hands.
- Keep the place and its light the same between shots unless the idea goes somewhere else; then carry over the weather, the time of day and the palette.
```

- [ ] **Step 4:** the same command passes, then `python -m unittest tests.test_orchestrator -k shot -k h3 -k video` (the shot planner these lines were shared with).
- [ ] **Step 5:** commit: "Storyboard: the writer sees the picture and plans the scene once".

### Task 3: One render

**Files:** Modify `VideoGen.cs`, `ComfyRunner.cs` (`RenderAsync`), `MainWindow.VideoShots.cs` (`EnqueuePlannedVideoAsync`), `MainWindow.VideoQueue.cs` (the one-shot branch), all in `launcher/AgentOrchestrator`; Test `VideoGen.SelfTest`

**Interfaces — Produces:**
- `record ScenePicture(string Name, string Path, double? At = null, double Into = 0)`: `At` seconds into the video where it is pinned (null: a reference only), `Into` how far into its shot that is.
- `record VideoScene(string Prompt, IReadOnlyList<ScenePicture> Pictures, int Width = 0, int Height = 0)`; `VideoJob` gains `VideoScene? Scene = null`.
- `VideoGen.ScenePrompt(VideoScene) -> string`, `SceneSize(int w, int h, double mp) -> (int W, int H)`, `FitMegapixels(double mp, int seconds, double totalGb) -> double`, `SavedScene(string folder, string prompt, int seconds) -> VideoScene?`; `SaveStoryboard(…, VideoScene? scene = null)`; `SavedPlan(…, int least = 2)`.
- `ComfyRunner.RenderAsync(…, IReadOnlyList<string>? pictures = null)`: picture `i` uploaded into node `h3:pic<i>`.

- [ ] **Step 1: Write the failing checks** in `VideoGen.SelfTest`:
  - eleven pictures, a 20 s job: `ref_images.ref_image_0` to `_8` and no `_9`; eleven `MiniMaxH3AddGuide` nodes less the crops, each fed by the one before, the sampler's guider by the last; every `frame_idx` in 0..480, the ending at 480; `Linked(...)`; the reference build and its LoRA at Quality's 12 steps; width 960, height 544; no `first_frame`.
  - `ScenePrompt`: tokens become 1..9 in list order; a crop that isn't there becomes `<Picture 1>`; for a tenth picture its two lines and its "begins from" sentence are gone; `Into: 1.5` at 7.5 s gives `is the frame at 7.50 seconds, in [Shot 2].` and no `begins from <Picture 3>`; no token is left.
  - `SceneSize(1280, 720, 0.51) == (960, 544)`, `SceneSize(1280, 720, 1.0) == (1344, 768)`; `FitMegapixels(1.0, 20, 15.92)` is 0.50 to 0.52, `(1.0, 10, 15.92) == 1.0`, `(1.0, 20, 0) == 1.0`.
  - a saved storyboard's scene reads back the same; null once one of its pictures is deleted; a one-shot storyboard is found with `least: 1`.
- [ ] **Step 2:** `dotnet build launcher/AgentOrchestrator -c Debug` then the built exe with `--self-test`: it fails on the new checks.
- [ ] **Step 3: Implement.** `EnqueuePlannedVideoAsync`: with `split && h3`, 20 s or less, the reference build ready and a `SavedScene`, enqueue `job with { Scene }` before the shot-by-shot lookup; log which of the two it took, and why when a picture is gone. The queue's one-shot branch fits the megapixels to `VideoTotalGb()`, sets the size from the first picture, sets `Sent = ScenePrompt(scene)` (so the sidecar keeps both prompts as today), and adds the size to the status line. `Unsplit` leaves `Scene` alone.
- [ ] **Step 4:** `--self-test` passes, then `--video-smoke` (the queue and chained shots still work).
- [ ] **Step 5:** commit: "Video: a storyboard renders as one H3 clip with its pictures pinned at the cuts".

### Task 4: Painting from the first frame

**Files:** Modify `ImageGen.cs`, `MainWindow.ImageGen.cs` (`GenerateLocalAsync`); Test `ImageGen.ImageGenSelfTest`

**Interfaces — Produces:**
- `ImageGen.IdentityLora`: `new ImageFile(LoraFlag, "conradlocke/krea2-identity-edit", "krea2_identity_edit_v1_1_r64.safetensors", 457111048)`.
- `ImageSettings.RefImage` (string, `[JsonIgnore]`, `""` = none).
- `ImageGen.WithReference(ImageSettings s, string picture, string? loraDir) -> string`: sets `RefImage` and puts the LoRA first in `Loras` at 1.0; returns why not, `""` when done ("only Krea 2 paints from a picture", "its LoRA isn't installed").

- [ ] **Step 1: Write the failing checks:** with the LoRA file in a temp folder the request's `lora` holds both LoRAs, and `RefImage` is set; with five LoRAs picked the identity one is still sent; without the file, with another recipe, or with a shared or remote model, the settings are unchanged and the reason is returned.
- [ ] **Step 2:** `--self-test` fails on them.
- [ ] **Step 3: Implement.** `GenerateLocalAsync` adds `ref_images` (an array with the file as base64) and `ref_image_args` `"preset=krea2_edit,pass_to_vlm=false"` beside `init_image`.
- [ ] **Step 4:** `--self-test` passes. One real picture through sd-server with the test copy of the LoRA keeps the keeper's face and coat (looked at by eye); a wrong field name would paint a stranger.
- [ ] **Step 5:** commit: "Images: Krea 2 can paint from a reference picture".

### Task 5: The Storyboard page and the phone app

**Files:** Modify `MainWindow.Storyboard.cs`, `MainWindow.WebStoryboard.cs`, `web/js/storyboard.js`; Test `web/test/storyboard.test.mjs`, `--storyboard-live` with an `@plan.json`

**Interfaces — Consumes:** Task 2's answers, Task 3's `SaveStoryboard`, Task 4's `WithReference`.

- [ ] **Step 1: Write the failing tests.** Web: `cardName({ index: 1, seconds: 4 }) === 'Shot 2 · 4 s'`, `cardName({ index: 4, end: true }) === 'Ending'`, `queueLine({ running: { shot: 4, kind: 'paint' }, waiting: [] }, [{}, {}, {}, {}, { end: true }]) === 'Painting the ending'`. Live (`@plan.json`, no GPU): the report gains `scene: 6 pictures, pins 0 6 10 14 20` for the keeper plan, `scene: 5 pictures` after another picture is dropped on shot 1, and the restored board is the same.
- [ ] **Step 2:** `node --test launcher/AgentOrchestrator/web/test/storyboard.test.mjs` fails.
- [ ] **Step 3: Implement.**
  - Writing sends the first frame as `ChatCopy`'s data URL. When it was not seen, the status adds: "The writer can't see pictures, so it worked from your text."
  - The ending is one more card after the shots, headed "Ending", 0 s, without "Picture at". Send works from one shot and its ending; `SavedShot` and `SavedBoard` gain `End`, `Refer` and `Scene` with defaults, so an old board still opens.
  - Paint calls `WithReference` with card 1's picture for a card whose `refer` is true; the reason it can't is shown on the card, which is still painted.
  - Send cuts each boxed character from card 1's picture (4% wider and 6% taller on each side, kept inside) into the storyboards folder, only while that card is still the owner's picture the writer saw, and saves the scene: first, crops, shots, ending.
  - Rewrite takes the new `scene`. "Picture at" keeps its list; its tooltip adds: "A picture set later than the action gets there makes the video wait for it."
  - New boards start at 720p. `StoryboardLiveAsync` uses 20 s.
  - `SentStoryboard` finds one-shot boards and shots from 2 s.
- [ ] **Step 4:** the web test, `--self-test` and `--storyboard-live <folder> @plan.json` pass; its page pictures are looked at.
- [ ] **Step 5:** commit: "Storyboard: an ending picture, pictures painted from your first frame, sent as one scene".

### Task 6: The LoRA, both scenes, and the merge

**Files:** Modify `MainWindow.Storyboard.cs`, `README.md`, `CHANGELOG.md` (`## Next publish`), the spec's status line

- [ ] **Step 1: Ask the owner** to copy `krea2_identity_edit_v1_1_r64.safetensors` (436 MB, already on this PC from an earlier test) into their Krea LoRA folder. Wait for the answer.
- [ ] **Step 2:** for PCs without it: while Krea 2 is the image model and the file is missing, the Storyboard shows "Get the character reference (436 MB)"; it downloads with `HubDownloader` into the recipe's LoRA folder and then disappears.
- [ ] **Step 3:** both test scenes once through the app from a data folder of their own: write, paint, send, generate at Quality. Expect for each: cuts within 0.3 s of the plan, every beat once, no freeze over 0.5 s, 15 to 18 minutes in all. Report what differs from the prototype's videos.
- [ ] **Step 4:** run the checks of Tasks 1 to 5 again on the merged tree, merge to `master`, push, and ask "Publish now?".
