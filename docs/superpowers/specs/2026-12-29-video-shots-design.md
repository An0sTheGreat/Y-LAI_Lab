# Video shots: long videos rendered as chained shots and joined into one

Status: approved approach (B), 2026-12-29. Builder-checked before handover.

## Intent

The owner makes image-to-video clips with LTX 2.5 through Y-LAI Lab. They want results as close to Kling 4.5 as the local
model allows: the character's look and the scene must stay accurate for the whole video. Kling holds a character through 15 s
and five beats. LTX loses the character when one clip carries many beats or long, fast action. Splitting a long idea into
short shots is the harness change that helps most. Each shot starts from the previous shot's last frame, and every shot's
prompt repeats the same style and character description. The owner writes prompts by hand with their own
image-to-video-prompter skill (`%APPDATA%\Y-LAI Lab\skills`), or asks the chat to write one. The app's text model does the
splitting.

## Goals

- One prompt in, one video out. When a video needs it, the app's text model splits it into shots. The app renders the shots
  in a row, each starting from the previous shot's last frame, and joins them into one MP4 that plays as one continuous take.
- The owner's rule decides when to split: a duration of 10 s or more, or more than 3 beats. Otherwise the prompt renders as
  one shot, as today.
- It works the same from the Video Generation tab, from the chat's `generate_video` and from the phone web app.
- It is not tied to any video model: chaining shots works for any image-to-video model the tab may run later.

## Non-goals

- Best quality mode (the full, non-distilled model with CFG). Deferred by the owner.
- Cuts to a new camera angle. That would need a separate picture per shot.
- Changes to the owner's prompter skill or to `generate_video`'s general prompt guidance (`video_gen_extras` in
  `engine/orchestrator.py`). The tool gets no LTX-specific wording.
- Renders sent to another PC (RenderOn = primary). Those render as one shot, unsplit, as today.

## Anti-goals (a failure even if it works)

- Shots that drift: a later shot with a different style, costume or face because its prompt lost the description.
- A rewritten idea. The split may divide and lightly re-time the owner's beats, but must not add, drop or reorder story beats.
- Audible pops or a visible stutter (a repeated frame) at the joins.
- A split failure that loses the video. If the split fails, the prompt renders as one shot and the log says why.

## Constraints

- The repo is public: no personal info in code, comments or docs ("the owner").
- Never stop or reconfigure the owner's Comfy Desktop or its server (port 8000). The queue already renders on Desktop's
  server when it answers, else starts its own hidden ComfyUI (`ComfyRunner.StartAsync`).
- One GPU: the text model must be off the GPU before ComfyUI renders. The video queue's existing push-off and restore
  (`PushOffGpuAsync` / `RestoreAfterImageAsync`, `MainWindow.VideoQueue.cs`) stay in charge of that.
- LTX frame counts: length = seconds × fps + 1 (node 398:378). With whole seconds at 24 fps this is always 8n + 1.
- No new installs: the joiner uses the video engine's own Python (`VideoEngine.Python`), whose ComfyUI already ships PyAV
  (`av`), which ComfyUI's SaveVideo uses. The app has no ffmpeg of its own.

## Approaches considered

- **A. A shot list in the tab, plus an optional `shots` list on `generate_video`.** The owner or their skill writes each
  shot. This keeps the owner's skill in control, but it means pasting shots by hand and changing the general tool.
- **B. One prompt; the app's text model splits it (picked).** The owner said the prompting is the text model's job anyway,
  and they can still ask the prompter skill to plan shots. Trade-off: the split model can misjudge beats, and it costs a
  text-model call before every render.
- **C. The chat calls `generate_video` once per shot.** Rejected: the chat never gets a shot's last frame back, so it can't
  chain the shots.

## Design

### Settings and UI

- `VideoGenSettings.SplitShots` (bool, default **false**). Shots are an option beside today's video generation, not a
  replacement (owner, 2026-12-29): with the switch off, every path renders exactly as it does today. A checkbox on the tab, "Split long videos into shots", below the Mode
  row. Its tooltip gives the rule (10 s or more, or more than 3 beats; shots of 4 to 6 s).
- The longest video goes from 20 s to 30 s when SplitShots is on (owner's decision, 2026-12-29): five 6 s shots. One
  shot stays capped at 20 s, a VRAM limit. The tab's Duration field, `VideoGen.MaxSeconds`, the phone app's limits and
  `generate_video`'s schema (`VIDEO_MAX_SECONDS`, `max_seconds` in the `video_gen` request) follow: 30 with the split on,
  20 with it off. A job over 20 s that ends up unsplit (the split is off, fails, or renders on another PC) is capped at
  20 s, and the log says so.
- The tab's VRAM estimate uses the longest shot (6 s) instead of the full Duration when SplitShots is on and Duration is
  10 s or more, because each shot renders on its own.
- The queue's progress reads "Shot 2 of 4 · <step>" while a split job renders.
- The chat follows the same setting: the launcher's `video_gen` request dictionary carries `split`.

### The split (one shared function, in the engine)

`split_video_prompt(prompt, seconds, fps)` in `engine/orchestrator.py` asks a text model for a JSON list of shots
`[{"seconds": n, "prompt": "..."}]`, with thinking off and a low temperature, like `chat_title`. The instruction tells the model:

- Count the beats (a beat is one visible change: an action, a reaction, a camera arrival). If the duration is under 10 s
  and there are 3 beats or fewer, return the prompt unchanged as one shot.
- Otherwise make 2 to 5 shots of 3 to 6 whole seconds each (4 to 6 preferred), adding up to the requested duration. A
  video under 6 s is never split, whatever its beats: it renders as one shot. Keep the beats in order,
  never adding or dropping one.
- Each shot's prompt opens with the original prompt's style anchor and its subject and scene description, copied word for
  word. Then come only that shot's beats, starting from where the previous shot ended, with one audio sentence. A shot
  after the first describes the subject as it stands at that moment (its pose and place), not as the first frame showed it.
- Reply with the JSON only.

Validation in code: parse the JSON. Clamp each shot to 3 through 6 s. Correct the last shot so the total matches the
duration (when that would push it out of range, spread the difference). If the reply has no usable shots, fall back to one
shot with the original prompt and log the reason.

Who calls it:

- **Chat:** the engine's `generate_video` handler calls it with the answering model while that model is still loaded, before
  `unload_models()`. It sends the shot list in the `video` launcher call (`shots`: the list; absent = one shot).
- **Tab and phone web app:** the launcher runs a one-off engine request (like the suggestion side call) with the Chat role's
  model, before the job's render takes the GPU. The engine unloads that model when the request ends. The launcher shows
  "Planning shots…" meanwhile.
- When SplitShots is off, or the job renders on another PC, no split is made. Jobs that another PC sends to this one (they
  arrive with an `OutFolder`, `MainWindow.Share.cs`) also render unsplit.
- Timing against the GPU: a tab or phone job is split when it is enqueued, while nothing renders. A job enqueued while a
  video run holds the GPU waits, marked "Waiting to plan shots"; the run renders only jobs already planned. When it ends
  (its normal release and restore), the queue plans what is waiting and starts a new run. So the text model and ComfyUI
  are never on the GPU together. The one-off request goes through the engine's usual model loading, so a Chat model the
  owner keeps loaded with matching settings is reused, not loaded twice.

### Rendering a split job (`MainWindow.VideoQueue.cs`)

- `VideoJob` gains `Shots` (a list of `(int Seconds, string Prompt)`, null = one shot). A queued job with shots renders them
  one after another on the same ComfyUI server, within the same GPU hold (one push-off, one restore).
- Shot 1 uses the job's first frame (or none, for text to video). Shot k > 1 uses shot k−1's last frame as its first frame,
  held with the tab's FrameStrength and Compression. All shots use the job's seed (a random seed is drawn once per job) and
  its negative, fps, aspect, megapixels and model.
- Last frame: `FillWorkflow` gains an option that adds `ImageFromBatch` (the last index, length 1) on the decoded frames
  (node 398:374's output) followed by `SaveImage`. The runner collects that PNG with the shot's MP4.
- Cancel stops the whole job. Finished shots stay on disk.

### Joining (`VideoJoin`, new)

- A small Python script, run with the engine's Python (`VideoEngine.Python`) and hidden like the server. It reads the shot
  MP4s with PyAV, drops the first video frame of every shot after the first (it repeats the previous shot's last frame) and
  the matching 1/fps s of its audio, and crossfades the audio for about 40 ms at each join. It writes one H.264 + AAC MP4.
  Exit code and stderr go to the log.
- The joined video takes the place a one-shot video takes today (the videos folder, the sidecar, the chat result, the phone's
  player). The shots and a `shots.json` of their prompts go in a `<video name>-shots` folder beside it.
- If the join fails, the shots are kept and the job fails with the join's error.

- The joined video's sidecar records the original prompt and the full duration, like a one-shot video, plus
  `"shots": "<video name>-shots/shots.json"`. Reusing a joined video's settings in the tab fills in the original prompt, so
  generating again plans the shots again.

### Chat result

`VideoGen.ChatResult` mentions the shot count when there was more than one ("Made from 3 shots."). The rest is unchanged.

## Decided by the owner

- Approach B. Split when the video is 10 s or more or has more than 3 beats. Seamless joining is wanted. The prompter skill
  and the general video tool stay as they are. Best quality is deferred. With splitting on, the maximum is 30 s.
  Splitting is an option, off by default; today's generation stays as it is.

## Calls made in this design (for the owner to check)

- Shots are 3 to 6 s (4 to 6 preferred), with 2 to 5 per video. Videos under 6 s are never split. With the switch on
  and the tab's default Duration of 10 s, every render splits, which follows the owner's rule.
- Jobs queued during a render are planned after it ends, so the text model and ComfyUI never share the GPU.
- A joined video's sidecar keeps the original prompt, so reuse plans the shots again.
- Jobs other PCs send to this one render unsplit.
- Which model splits: the answering model in chat, the Chat role's model in the tab and phone app.
- One seed per job, shared by all shots.
- Shots and their prompts are kept beside the joined video.
- Remote renders stay unsplit.

## Left to the builder

- The one-off engine request's exact shape and how the launcher starts it (follow the suggestion side call).
- The PyAV encode settings (keep the shots' resolution and fps; a quality close to ComfyUI's SaveVideo default).
- Self-test coverage: the split's validation (totals, clamping, fallback), `FillWorkflow`'s last-frame nodes, the join on two
  tiny generated clips with audio (frame count = sum − (shots − 1)), and a `--video-smoke` case with a fake split and the
  FakeComfy server.
