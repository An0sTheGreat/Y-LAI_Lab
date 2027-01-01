# One-pass Storyboard: a scene rendered as one H3 video

Status: approved by the owner on 2026-12-31. Plan: `docs/superpowers/plans/2026-12-31-one-pass-storyboard.md`.

## Intent

The owner wants Storyboard videos as close to Kling 4.5 as the local models allow, above all in cinematography: the camera does what
the idea says, cuts land where the idea cuts, and the characters and the place stay the same. They also want it simple: a picture and
an idea in, a video out.

Today Storyboard renders each shot on its own and joins them. Every shot is forced to be a cut, and each one resets the faces, the
place, the light and the pacing.

## What the tests showed (2026-12-31, the owner's 20 s duel, RTX 5080 16 GB)

| | Setup | Result |
|---|---|---|
| Storyboard today | 5 shots, 0.4 MP | the stab happens twice, freezes, the look changes between shots |
| Test 1 | one pass, 0.5 MP, references only | all beats once, lively; cuts up to 2 s late |
| Test 2 | one pass, 0.5 MP, 9 pinned pictures | cuts on the frame; freezes where a picture was pinned later than H3 got there |
| Test 3 | two 10 s halves, 1.0 MP | sharper; the second half jumped back to the opening picture |
| Test 4 | one pass, 0.5 MP, pictures pinned only at the cuts and the ending | all beats once, cuts at 5.0, 10.0 and 14.7 s, same courtyard, no long freeze |

Test 4 is the setup to build. A second scene then checked it: one elderly character, no fight, four places, English speech, shots of 6, 4, 4
and 6 s, another art style, no style LoRA. This time Claude planned it from the picture and a five-sentence idea in 36 s, and a prototype
built every prompt from that plan. Result: cuts at exactly 6.0, 10.0 and 14.0 s, every beat once, the climb and the closing pull-back each
in one take, no freeze, 12 min 42 s. Two of its four pictures needed a fix first (a coat in the wrong colour, a lamp lit too early; the lamp
stayed slightly lit).

What made it work:

- Each shot's opening picture is pinned on its cut, and the last frame on the ending. Nothing is pinned in between by default.
- The pictures keep the look's full text and LoRA, add the first frame as a reference, and describe the first frame's own light and place.
- A full opening picture may only be a reference for the part of the video that starts on it. Otherwise H3 returns to it. This is most
  likely also why today's last shots snap back to the opening framing.

## Goals

- One H3 render for a storyboard of up to 20 s, with a cut only where the idea has one.
- Both characters tied to a picture, not only the first.
- Pictures that keep the characters, the place and the light of the first frame.
- A writer that sees the first frame.

## Non-goals (each its own step afterwards, in this order)

1. A vision model that checks each picture before the render and repaints a wrong one: an extra arm, a wrong coat, a missing sword, the wrong
   light. It moved to the front because both scenes needed it: without it the owner has to look at every picture.
2. Subtitles drawn by the app, and the sound brought to a normal level (the second scene's was about 15 dB quieter than the duel's). H3 speaks the
   lines on time, but in three of four duel tests it drew subtitles late or left some out.
3. Sharpening the approved draft to 1.0 MP or more. It needs a download and is untested on this PC.
4. Scenes over 20 s in one pass. They keep today's shot-by-shot render.
5. LTX. It keeps today's path.

## Anti-goals

- A storyboard that renders but drops or repeats a beat of the idea.
- More buttons than today. The owner said it is already too complicated.

## Approaches considered

- **A. One pass, pictures pinned at the cuts (picked, test 4).** Shared context and sound. Changing one shot means rendering the scene again.
- **B. One render per shot with opening, key and ending pictures.** One shot can be redone, but the scene still resets at each cut.
- **C. Two halves at 1.0 MP (test 3).** Sharper, but it breaks the scene at the join and takes twice as long.

## Design

### 1. The plan (`engine/orchestrator.py`)

- `storyboard_write` plans the idea directly, in one request, in the second test's format (style, cast, shots with place, framing, action
  and opening, the ending), mapped to the planner's keys. The separate script step goes, and with it the forced cuts and the rule that splits a camera move to two places
  (`STORYBOARD_SCRIPT`, `CAMERA_MOVE`, `camera_moves_twice`, `dropped_camera`).
- A new shot starts only where the idea changes camera setup by a cut. A whip, a follow or a pull-back stays inside its shot. Shots are
  2 to 10 s and add up to the length picked. An idea with no cuts is one shot, which Storyboard must now accept.
- New `h3_scene(plan, seconds, pictures)` writes one prompt in MiniMax's reference format: a `<Subject N>` for each character, the
  place in each shot's own text, a line for each pinned picture with its time, then `[Shot 1]` and `[Shot k] At mm:ss.mmm, the shot cuts to ...`. It reuses
  `clip_timing`. The test's prompt builder is the model for its wording.

### 2. The writer sees the picture

- The first frame goes to the writer with the plan request: as an image block for Claude (`--input-format stream-json`, checked and
  working), or as `image_url` for a local model that has a vision projector. A writer that can't see works from text, as today, and the
  page says so.
- Its look text then describes what is in the picture: who stands where, what has already happened, the light and the place.
- It also returns each character's box in the picture. The launcher crops it as that character's reference. With no usable box, that
  character stays text only.

### 3. The pictures (`MainWindow.Storyboard.cs`, `ImageGen.cs`)

- One opening picture per shot, as today, and one ending picture for the last shot. The first shot uses the owner's own picture.
- Painting keeps the look's words and LoRA tags as today, and adds the first frame as a reference (`ref_images` on the painting server
  already in use) with the `krea2_identity_edit` LoRA.
- The writer's rules for a picture prompt gain these, each from a picture that went wrong in the tests: describe each person once; say "one
  person alone" when it is one; a look never includes what someone holds; a close-up names only what it shows, with the collar and its
  colour; each shot has its own place and light, carried over from the first frame unless the story moves.
- A picture with nobody from the cast in it is painted from text only, in the same style words.
- Without that LoRA on disk, or with an image model other than Krea 2, pictures are painted from text as today and the card says so.
- "Picture at" stays for the owner to move a picture into its shot. The default is the shot's opening. Its tooltip says that a picture
  pinned later than the action gets there makes the video wait for it.

### 4. The render (`VideoGen.cs`, `MainWindow.VideoShots.cs`)

- `H3Workflow` takes a list of references (at most nine, H3's limit) and a list of pins (picture, frame). Each pin is one more
  `MiniMaxH3AddGuide` in a chain. Pictures past the nine are pinned without being a reference.
- A storyboard of 20 s or less on H3's reference build renders as this one job. Longer ones, LTX, and a missing reference build take
  today's path.
- Size: the Quality picked on the Video tab, lowered to what the card can hold for that length (`EstimateVramGb`). On 16 GB that is about
  0.5 MP for 20 s and 1.0 MP for 10 s. The status line names the size used. Sides round to 32, so 16:9 stays close to 16:9.
- The stills stay in the storyboards folder, so changing one picture and rendering again needs no other repaint.

## Constraints

- No new programs. The one new file is the identity-edit LoRA (about 436 MB), fetched from the setup card like the other model files, or copied
  from disk when it is already there. Ask the owner before downloading it.
- 16 GB GPU: painting, the writer's local model and ComfyUI never share it (the existing gates stay).
- The phone app shows the same board. It gets the ending picture as one more card.
- Public repo: no personal details, no story text or test pictures from the owner in the repo.

## Expected cost of a 20 s storyboard on this PC

About 2 minutes of painting and 13 minutes of rendering. Pictures are painted at 1280x720, larger than the video: 41 s each with the
reference and 16 s without, instead of 73 s at 1920x1088. The second scene was painted this way and held up.

## Checks

- Engine: a test that an idea with a whip and two cuts gives three shots and keeps both camera places in one of them; a test that
  `h3_scene` names every pinned picture once, with times that match the plan.
- Launcher: the existing workflow checks gain one for nine references, chained pins inside the clip, and the size limit by length.
- By eye: both test scenes once through the app, next to these results.

## Risks

- Two scenes, one seed each. Fast action is still weaker than Kling's: swords bend for a few frames and motion is drawn at 8 to 12 pictures a second.
- A model's box around a character may be poor. Claude's was good on the second scene with a small margin added; a local writer is untested.
- H3 may reach a cut slightly early (0.3 s in test 4) or add a small move of its own (an overhead sword swing in test 4).
