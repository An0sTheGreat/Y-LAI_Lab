# Video Shots Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An optional "Split long videos into shots" switch. When it's on, a text model splits a long video prompt into
3–6 s shots. The app renders the shots chained (each starts from the last frame of the one before) and joins them into
one seamless MP4.

**Architecture:** The engine owns the split: `split_video_prompt` asks a role's model, and `parse_shots` validates the
reply. The chat calls it inside `generate_video`; the tab and the phone app call it through a new `--split-video` engine
command. The launcher's video queue renders a job's shots on one ComfyUI server within one GPU hold. It saves each shot's
last frame through two extra workflow nodes. A small PyAV script, run with the video engine's own Python, joins the shots.

**Tech Stack:** C# WPF .NET 8 (launcher), Python 3 (engine, `unittest`), ComfyUI with PyAV (`av`), LTX 2.5 workflow JSON.

**Spec:** `docs/superpowers/specs/2026-12-29-video-shots-design.md`

## Global Constraints

- The feature is an option, off by default (`VideoGenSettings.SplitShots = false`). With it off, every path renders exactly as it does today.
- Split rule: split when the duration is 10 s or more, or there are more than 3 beats. Never split under 6 s. 2 to 5 shots, each 3 to 6 whole seconds (4 to 6 preferred), adding up to the duration.
- Maximum duration: 30 s with SplitShots on, 20 s with it off. One shot is never longer than 20 s.
- Every shot's prompt opens with the original prompt's style anchor and subject/scene description, word for word. Beats keep their order and are never added or dropped.
- One seed per job, shared by every shot. Shot k > 1 starts from shot k−1's last frame, held with the job's FrameStrength and Compression.
- The joined video drops the first video frame of every shot after the first, drops the matching 1/fps s of its audio, and crossfades the audio for 40 ms at each join.
- Split failure: render as one shot with the original prompt (capped at 20 s), and log the reason. Join failure: keep the shots, fail the job with the join's error.
- No split for jobs rendered on another PC (`VideoOnPrimary`) or sent from another PC (`OutFolder` set).
- The text model and ComfyUI never hold the GPU together.
- The repo is public: no personal info anywhere; say "the owner".
- Never stop or reconfigure the owner's Comfy Desktop or its server on port 8000.
- Commit to master with `git commit -F <file>`, the message ending `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never `--no-verify`, never commit `dist/`. Commit only the files your task names: the checkout holds the owner's uncommitted files (`launcher/AgentOrchestrator/Tandem.cs`, `evals/deepeval/bench.py`, untracked items).
- Builds and app runs go hidden, at BelowNormal priority. Build: `dotnet build launcher\AgentOrchestrator\AgentOrchestrator.csproj -c Debug -nologo -v q -clp:ErrorsOnly "-p:OutDir=<scratch>\build\\"`. Run the app's checks from the repo root with `AGENT_ORCHESTRATOR_DATA=<scratch>\aodata`: `"<scratch>\build\Y-LAI Lab.exe" --self-test` (exit 0) and `--video-smoke` (prints `video-smoke: OK`).
- Engine tests: `python -m unittest tests.test_orchestrator -k <name>` from the repo root.

## Review Focus

1. A split model reply wrapped in prose or a code fence, or with shot totals off by a few seconds: the reply is still used, and the totals are corrected (Task 1, `test_parse_shots_*`).
2. A shot's audio that is shorter than its video, or has no audio stream: the join still succeeds, padding with silence (Task 3, `test_join_handles_missing_audio`).
3. Cancel during shot 2 of 4: the job fails as "cancelled", shot 1 stays on disk, and the GPU is restored (Task 5, smoke case "shots cancel").
4. Turning SplitShots off while a job with a Duration over 20 s is in the box: the Duration clamps back to 20 (Task 6, smoke case "switch off clamps").
5. A job enqueued while another video holds the GPU: it shows "Waiting to plan shots…" and is planned only after that render releases the GPU (Task 6, smoke case "plan waits").

---

### Task 1: Engine split (`split_video_prompt`, `parse_shots`)

**Files:**
- Modify: `engine/orchestrator.py` (next to `chat_title`, ~line 4612)
- Test: `tests/test_orchestrator.py`

**Interfaces:**
- Produces: `parse_shots(text: str, prompt: str, seconds: int) -> list[dict]`: a list of `{"seconds": int, "prompt": str}`. A single item `[{"seconds": seconds, "prompt": prompt}]` means one shot.
- Produces: `split_video_prompt(config: dict, role: str, prompt: str, seconds: int, fps: int) -> list[dict]`: the same shape. It never raises; on any failure it returns one shot and prints the reason.
- Produces: constants `SHOT_MIN = 3`, `SHOT_MAX = 6`, `SHOTS_MAX = 5`, `SPLIT_NEVER_UNDER = 6`, `VIDEO_MAX_SPLIT_SECONDS = 30`, and the instruction text `SPLIT_PROMPT`.

- [ ] **Step 1: Write the failing tests**

```python
def test_parse_shots_reads_a_fenced_array(self):
    text = 'Here:\n```json\n[{"seconds": 5, "prompt": "A"}, {"seconds": 5, "prompt": "B"}]\n```'
    self.assertEqual(orchestrator.parse_shots(text, "orig", 10), [{"seconds": 5, "prompt": "A"}, {"seconds": 5, "prompt": "B"}])

def test_parse_shots_corrects_the_total(self):
    shots = orchestrator.parse_shots('[{"seconds":6,"prompt":"A"},{"seconds":6,"prompt":"B"},{"seconds":6,"prompt":"C"}]', "orig", 15)
    self.assertEqual(sum(s["seconds"] for s in shots), 15)
    self.assertTrue(all(3 <= s["seconds"] <= 6 for s in shots))

def test_parse_shots_falls_back_to_one_shot(self):
    for bad in ("no json", "[]", '[{"seconds":5}]', "[" + ",".join(['{"seconds":4,"prompt":"x"}'] * 6) + "]",
                '[{"seconds":6,"prompt":"A"},{"seconds":6,"prompt":"B"}]'):  # 12 s can't make 30
        self.assertEqual(orchestrator.parse_shots(bad, "orig", 30 if "B" in bad else 10), [{"seconds": 30 if "B" in bad else 10, "prompt": "orig"}])

def test_parse_shots_one_item_keeps_the_original_prompt(self):
    self.assertEqual(orchestrator.parse_shots('[{"seconds":8,"prompt":"rewritten"}]', "orig", 8), [{"seconds": 8, "prompt": "orig"}])

def test_split_video_prompt_skips_short_videos_and_survives_failure(self):
    with patch.object(orchestrator, "role_settings", side_effect=AssertionError("no model call under 6 s")):
        self.assertEqual(orchestrator.split_video_prompt({}, "planner", "p", 5, 24), [{"seconds": 5, "prompt": "p"}])
    with patch.object(orchestrator, "role_settings", side_effect=orchestrator.WorkflowError("down")):
        self.assertEqual(orchestrator.split_video_prompt({}, "planner", "p", 12, 24), [{"seconds": 12, "prompt": "p"}])
```

- [ ] **Step 2: Run them and check they fail** with `AttributeError: ... has no attribute 'parse_shots'`.

Run: `python -m unittest tests.test_orchestrator -k parse_shots -k split_video_prompt`

- [ ] **Step 3: Implement both functions**

- `parse_shots` takes the text from the first `[` to the last `]`. It keeps items that have an int `seconds` and a non-empty string `prompt`.
  - It falls back to one shot when the reply has 0 usable items or more than `SHOTS_MAX`.
  - With exactly one item, it returns the original prompt.
  - Otherwise it clamps each shot to 3–6 s, then spreads the difference from the requested total over the shots, starting with the last and staying within 3–6 s. If the total still can't be reached, it falls back.
- `split_video_prompt` returns one shot straight away when `seconds < SPLIT_NEVER_UNDER`. Otherwise it follows `chat_title`'s pattern: `role_settings`, then `ensure_model(role, False)`, then `complete`. Settings: `temperature` 0.2, `enable_thinking` False, `max_tokens` 4000, events muted.
  - The messages are a system message `SPLIT_PROMPT` and a user message `f"DURATION: {seconds} s at {fps} fps\n\nPROMPT:\n{prompt}"`.
  - It catches `WorkflowError`, `OSError` and `ValueError`.
- `SPLIT_PROMPT` states the spec's rules in plain words:
  - A beat is one visible change.
  - Under 10 s with 3 beats or fewer: return one item.
  - Otherwise 2 to 5 shots of 3 to 6 whole seconds (4 to 6 preferred), adding up to the duration.
  - Keep the beats in order; add none and drop none.
  - Each shot's prompt opens with the original style anchor and subject/scene description, word for word. Then come only that shot's beats, starting where the previous shot ended, with the subject described as it stands at that moment.
  - One audio sentence per shot.
  - Reply with the JSON array only.

- [ ] **Step 4: Run the tests** (same command). Expected: OK.
- [ ] **Step 5: Commit** `engine/orchestrator.py` and `tests/test_orchestrator.py`: "Engine: split a long video prompt into shots".

### Task 2: Engine entry points (chat `generate_video`, `--split-video`)

**Files:**
- Modify: `engine/orchestrator.py` (`video_gen_extras` ~6310, its two callers ~5098 and ~7004, `main` argparse ~7915)
- Test: `tests/test_orchestrator.py`

**Interfaces:**
- Consumes: `split_video_prompt` (Task 1).
- Produces:
  - `video_gen_extras(request, splitter: Callable[[str, int, int], list[dict]] | None = None)`. When `request["video_gen"]["split"]` is true and `splitter` is given, `generate_video` calls `splitter(prompt, seconds, fps)` before `unload_models()`, and adds `shots=<list>` to the `video` launcher call when the list has 2 or more items.
  - The duration cap is `min(max_seconds, 30)` with `split` on, and `min(max_seconds, 20)` with it off.
  - The callers pass `lambda p, s, f: split_video_prompt(config, role, p, s, f)`, where `role` is the answering role.
- Produces: the CLI `orchestrator.py --project <folder> --split-video <request.json>`. The request file holds `{"worker": str, "prompt": str, "seconds": int, "fps": int}`. The command prints `json.dumps({"shots": [...]})` as its last stdout line and exits 0. It sets `CHAT_MODE = True`, so the model stays loaded for the launcher's GPU push-off to handle.

- [ ] **Step 1: Write the failing tests**
  - `test_generate_video_splits_before_unloading`: with `VIDEO_GEN` plus `"split": True, "max_seconds": 30`, a splitter that returns two shots, and patched `unload_models` and `launcher_call`. Call `make("a fox", duration=12)`. Assert the order is `["split", "unload", "video"]`, that `sent[0]["shots"]` has 2 items, and that `seconds == 12`. Then `make("a fox", duration=99)` sends `seconds == 30`.
  - `test_generate_video_without_split_is_unchanged`: `split` absent and a splitter given. The splitter is never called, no `shots` key is sent, and `duration=99` sends 20.
  - `test_split_video_cli_prints_shots`: write a request file into a temp dir, patch `split_video_prompt` to return two shots, and run `main()` with `sys.argv` set. Assert that the last printed line parses to `{"shots": [...]}` and that the exit code is 0.
- [ ] **Step 2: Run them and check they fail.** Run: `python -m unittest tests.test_orchestrator -k generate_video -k split_video_cli`
- [ ] **Step 3: Implement** the interfaces above. In the `generate_video` tool schema, `duration` reads "Seconds, 1 to {top}". Leave the rest of the tool description unchanged: no LTX wording.
- [ ] **Step 4: Run them** (same command, plus the existing `-k video_gen_extras`). Expected: OK.
- [ ] **Step 5: Commit** `engine/orchestrator.py` and `tests/test_orchestrator.py`: "Engine: generate_video and --split-video plan shots when asked".

### Task 3: Joiner script (`engine/video_join.py`)

**Files:**
- Create: `engine/video_join.py`
- Create: `tests/test_video_join.py`

**Interfaces:**
- Produces: the CLI `<python> engine/video_join.py <out.mp4> <fps> <shot1.mp4> <shot2.mp4> [...]`. It exits 0 and writes `out.mp4`. On failure it exits non-zero with one line on stderr.
- Produces: `join(out: str, fps: int, shots: list[str]) -> None` (importable, for the test).
- Rules (from the spec):
  - Video: the frames of shot 1, then each later shot without its first frame. Encode with H.264 (`libx264`, `crf` 18, `yuv420p`) at the shots' size and `fps`.
  - Audio: resample to the first shot's sample rate, stereo. Drop `round(rate / fps)` samples from the start of each shot after the first. Linear crossfade of 40 ms at each join. Pad a shot whose audio is shorter than its video, or missing, with silence to the video's length. Encode as AAC.
  - No audio in any shot: write video only.

- [ ] **Step 1: Write the failing tests** (`unittest`; skip the module when `import av` fails). A helper makes a 64×64 clip of `n` frames at 24 fps with a 440 Hz tone for `n/24` s, using PyAV.
  - `test_join_drops_the_repeated_frames`: two clips of 25 frames each, joined. Assert the output has 49 frames, and that its audio duration is within 0.05 s of 49/24.
  - `test_join_handles_missing_audio`: a clip with no audio and a clip with audio. The output has 49 frames and an audio stream.
  - `test_join_three_shots`: three clips of 25 frames give 73 frames.
- [ ] **Step 2: Run them and check they fail.** Run: `"C:/ComfyUI/.venv/Scripts/python.exe" -m unittest tests.test_video_join` (the Python that has PyAV; only read and run it, never install into it). Expected: `ModuleNotFoundError: video_join`.
- [ ] **Step 3: Implement `join`** and the `__main__` block in `engine/video_join.py`, using only the standard library and `av` (plus `numpy`, which ships with ComfyUI).
- [ ] **Step 4: Run the tests** (same command). Expected: OK, 3 tests.
- [ ] **Step 5: Commit** both files: "Video join: chain shots into one MP4 with PyAV".

### Task 4: Last frame from the workflow, and the runner fetching it

**Files:**
- Modify: `launcher/AgentOrchestrator/VideoGen.cs` (`VideoJob`, `FillWorkflow`, `SelfTest`)
- Modify: `launcher/AgentOrchestrator/ComfyRunner.cs` (`RenderAsync`, `SaveAsync`, `FakeComfy` if it lives there)

**Interfaces:**
- Produces: `VideoJob` gains `IReadOnlyList<VideoShot>? Shots = null`, where `internal sealed record VideoShot(int Seconds, string Prompt);` lives in `VideoGen.cs`.
- Produces: `FillWorkflow(template, job, uploadedImage, prefix, bool lastFrame = false)`. With `lastFrame` set it adds two nodes:
  - `"yl:last"`: `ImageFromBatch` with `image` = `["398:374", 0]`, `batch_index` = seconds × fps (ComfyUI clamps it to the last frame) and `length` = 1.
  - `"yl:lastsave"`: `SaveImage` with `images` = `["yl:last", 0]` and `filename_prefix` = `prefix + "-last"`.
- Produces: `RenderAsync(..., string? lastFrameTo = null)`. The video is the output whose filename ends in `.mp4`, not the first output any more. With `lastFrameTo` set, it fetches the `.png` output into that path, and fails with "ComfyUI finished without the last frame." when there is none. `removeCopies` also removes the PNG.
- Produces: `SaveAsync(..., JsonObject? extra = null)`. The keys of `extra` are written into the sidecar, overriding the defaults.
- Produces: `VideoGen.MaxSplitSeconds = 30`, `ShotMin = 3`, `ShotMax = 6`, `SplitNeverUnder = 6`.

- [ ] **Step 1: Write the failing self-test lines** in `VideoGen.SelfTest`:
  - `FillWorkflow(t, new(... 5 s, 24 fps ...), "up.png", "p", lastFrame: true)` has `yl:last` with `batch_index` 120, `image` `["398:374",0]` and `length` 1, plus `yl:lastsave` with prefix `p-last`.
  - The default call has neither node.
  - Add a FakeComfy test in `ComfyRunner.SelfTest`: a render with `lastFrameTo` returns the `.mp4` and writes the PNG.
- [ ] **Step 2: Build and run `--self-test`.** Expected: a non-zero exit with a "Video generation self-test: ..." message.
- [ ] **Step 3: Implement** the interfaces above. When the workflow has `yl:lastsave`, FakeComfy reports a `.png` output beside its video.
- [ ] **Step 4: Build and run `--self-test` and `--video-smoke`.** Expected: exit 0, and `video-smoke: OK`.
- [ ] **Step 5: Commit** both files: "Video: workflow saves a shot's last frame; the runner fetches it".

### Task 5: The queue renders shots and joins them

**Files:**
- Create: `launcher/AgentOrchestrator/MainWindow.VideoShots.cs`
- Modify: `launcher/AgentOrchestrator/MainWindow.VideoQueue.cs` (the render call ~line 298, `AnswerVideoAsync` ~383)
- Modify: `launcher/AgentOrchestrator/MainWindow.VideoSmoke.cs`
- Modify: `launcher/AgentOrchestrator/VideoGen.cs` (`ChatResult`)

**Interfaces:**
- Consumes: Task 4's `VideoShot`, `FillWorkflow(lastFrame)`, `RenderAsync(lastFrameTo)`, `SaveAsync(extra)`, and Task 3's CLI.
- Produces: `private async Task<string> RenderShotsAsync(ComfyRunner runner, ComfyServer srv, JsonObject template, QueuedVideo next, CancellationToken ct)` in `MainWindow.VideoShots.cs`. It returns the joined MP4's path, and the queue loop calls it in place of `RenderAsync` when `next.Job.Shots is { Count: > 1 }`. In order:
  1. Draw the seed once: the job's, or random when -1.
  2. Render each shot into `<VideosFolder>\shots-<guid>`, using the job with `Prompt`, `Seconds` and `Seed` overridden. Pass `lastFrame: true` to `FillWorkflow` for every shot but the last. Shot k > 1 uses shot k−1's PNG as its first frame. Each shot also gets the `Model`, `FrameStrength` and `Compression` overrides the one-shot path applies.
  3. Progress reads `"Shot {k} of {n} · {step}"`, as the fraction `(k − 1 + f) / n`.
  4. Join by running `CurrentVideoEngine()!.Python` on `LauncherLogic.EngineFile(root, "video_join.py")` with the args `<tmp.mp4> <fps> <shots…>`, hidden. Wait for it with `ct`, and on cancel kill its process tree. A non-zero exit throws `ComfyException("Couldn't join the shots: " + stderr)`.
  5. Save the joined file with `SaveAsync`. The workflow is shot 1's, the prompt and seconds are the job's originals, and `extra` = `{"shots": "<name>-shots/shots.json"}`.
  6. Rename the shot folder to `<name>-shots` and write `shots.json` there (`[{seconds, prompt}]`).
- Produces: `AnswerVideoAsync` reads the event's optional `shots` array into `job.Shots`. Its seconds are capped at 20 with no shots, and at 30 with them.
- Produces: a job with shots that renders on another PC (`RunVideosOnPrimaryAsync`), or that came from another PC
  (`OutFolder` set), ignores its shots. It renders the original prompt as one shot capped at 20 s, and logs
  "Shots: not used for a render on another PC". Add the smoke case "remote ignores shots".
- Produces: `VideoGen.ChatResult` adds `" Made from {n} shots."` when `job.Shots` has 2 or more items.

- [ ] **Step 1: Write the failing smoke cases** in `MainWindow.VideoSmoke.cs` (FakeComfy, the fake engine Python). Point the joiner at a fake script for the smoke through a `_videoJoinForSmoke` hook (`Func<string, int, IReadOnlyList<string>, CancellationToken, Task>?`). The hook concatenates the files and records its arguments.
  - "shots chain": a job with 3 shots of 4 s each. FakeComfy receives 3 prompts. Prompt 2's image is shot 1's PNG and prompt 3's is shot 2's. All three use the same `noise_seed`. Shots 1–2 have `yl:lastsave` and shot 3 doesn't. The result is one MP4 in the videos folder, with a sidecar whose `"shots"` key is set and `"seconds"` 12, plus a `-shots` folder holding 3 MP4s and `shots.json`. The progress text contained "Shot 2 of 3".
  - "shots cancel": cancel while shot 2 renders. The job fails with "The video was cancelled.", the shot 1 file still exists, and the restore ran (the existing restore spy).
  - "join fails": the hook throws. The job fails with "Couldn't join the shots", and the shots folder is kept.
- [ ] **Step 2: Build and run `--video-smoke`.** Expected: a failure on "shots chain".
- [ ] **Step 3: Implement** the interfaces above.
- [ ] **Step 4: Build and run `--self-test` and `--video-smoke`.** Expected: exit 0, and `video-smoke: OK`.
- [ ] **Step 5: Commit** the four files: "Video queue: render a job's shots chained and join them".

### Task 6: Tab switch, planning before the queue, limits

**Files:**
- Modify: `launcher/AgentOrchestrator/VideoGen.cs` (`VideoGenSettings.SplitShots`)
- Modify: `launcher/AgentOrchestrator/MainWindow.VideoGen.cs` (the switch, Duration limit, VRAM estimate, `GenerateVideoAsync` ~592)
- Modify: `launcher/AgentOrchestrator/MainWindow.WebVideos.cs` (~line 87–104), `MainWindow.WebApp.cs` (video limits ~658)
- Modify: `launcher/AgentOrchestrator/LauncherLogic.cs` (`video_gen` ~423 and ~542, a `BuildSplitStartInfo`)
- Modify: `launcher/AgentOrchestrator/MainWindow.VideoSmoke.cs`

**Interfaces:**
- Consumes: Task 2's `--split-video` CLI, and Task 5's `job.Shots`.
- Produces:
  - `VideoGenSettings.SplitShots` (bool, default false).
  - `VideoGen.MaxSecondsFor(bool split) => split ? MaxSplitSeconds : MaxSeconds`, used by the tab, the phone app's limits and both `video_gen` request objects (`max_seconds`, plus `split = SplitShots && !VideoOnPrimary`).
- Produces: `LauncherLogic.BuildSplitStartInfo(string python, string workflowRoot, string folder, string requestFile)`, mirroring `BuildChatStartInfo` with `--split-video`.
- Produces: `internal async Task<string> EnqueuePlannedVideoAsync(VideoJob job, bool forChat, CancellationToken ct = default)`. The tab and the phone app call it in place of `EnqueueVideo`. The rules, in order:
  1. It enqueues the job as is when: SplitShots is off, `job.Seconds < SplitNeverUnder`, or `VideoOnPrimary` is true. Text-to-video jobs split the same way as image-to-video ones.
  2. Otherwise, while `_videoOnGpu`, it shows "Waiting to plan shots…" and waits.
  3. Then it shows "Planning shots…" and runs the split process: the worker is `_settings.ChatWorker` and the folder is the one chat turns use. It reads the last stdout line.
  4. It sets `job.Shots` when there are 2 or more shots. Otherwise it caps `Seconds` at 20 and logs "Shots: planning failed, rendering one shot: <reason>".
  5. It enqueues the job.
- UI: a checkbox "Split long videos into shots" (`Tag = "VideosSplitShots"`) below the Mode row, with the tooltip "Videos of 10 s or more, or with more than 3 beats, render as 3 to 6 s shots chained from each other and joined into one video. Up to 30 s." Unticking it clamps the Duration box to 20. With the switch on and Duration ≥ 10, the VRAM estimate uses 6 s.

- [ ] **Step 1: Write the failing smoke cases.** Fake the split process through a `_videoSplitForSmoke` hook (`Func<string, int, int, Task<IReadOnlyList<VideoShot>>>?`).
  - "split off unchanged": with SplitShots off, a 12 s job reaches FakeComfy as one prompt, and the hook is never called.
  - "plan waits": while a video run holds the GPU, a planned job's hook call starts only after that run's restore. The status read "Waiting to plan shots…".
  - "switch off clamps": tick, set Duration to 25, untick. Duration reads 20.
  - "split fails": the hook throws on a 25 s job. One FakeComfy prompt arrives with seconds 20.
  - Request JSON: `BuildChatRequest(..., VideoGen: new(10, 24))` with SplitShots on carries `split: true` and `max_seconds: 30`.
- [ ] **Step 2: Build and run `--video-smoke`.** Expected: a failure on "split off unchanged" (the hook or the `split` key is missing).
- [ ] **Step 3: Implement** the interfaces above. `LauncherLogic`'s `video_gen` takes the split flag through `VideoGenRequest` (add `bool Split = false`).
- [ ] **Step 4: Build and run `--self-test` and `--video-smoke`.** Expected: exit 0, and `video-smoke: OK`.
- [ ] **Step 5: Commit** the six files: "Video Generation: optional shots switch, planned by the chat model".

### Task 7: Changelog and the full check

**Files:**
- Modify: `CHANGELOG.md` (a `## Next publish` section at the top, `### Desktop App` and `### Web App` bullets in plain words)

- [ ] **Step 1: Add the section.** Desktop: the optional switch, the chained shots, joining, up to 30 s. Web: the phone app's longer limit when the switch is on.
- [ ] **Step 2: Run the full check once:** `--self-test`, `--video-smoke`, `python -m unittest tests.test_orchestrator` and the PyAV join test. Expected: all pass.
- [ ] **Step 3: Commit `CHANGELOG.md`** and push master. Do not publish: the owner says "Publish" for that.
