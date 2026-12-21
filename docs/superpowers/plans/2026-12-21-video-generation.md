# Video Generation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Y-LAI Lab makes LTX 2.5 videos through a headless ComfyUI, from a Video Generation tab, from chats (`generate_video`), and from the web app.

**Architecture:** Pure logic (`VideoGen.cs`: workflow filling, model list, engine detection, arguments) feeds a ComfyUI client (`ComfyRunner.cs`) and a setup helper (`VideoSetup.cs`). One video queue in the window (`MainWindow.VideoQueue.cs`) owns the GPU hand-off, reusing the picture path's free/restore, and serves the tab (`MainWindow.VideoGen.cs`), the chat tool (engine `video_gen_extras` → launcher `"video"` request) and the web routes (`MainWindow.WebVideos.cs`, `web/js/videos.js`).

**Tech Stack:** WPF .NET 8 (`MediaElement`, `ClientWebSocket`, `HttpClient`, no new packages), Python engine (`engine/orchestrator.py`, unittest via pytest), vanilla JS web app (`node --test`).

**Spec:** `docs/superpowers/specs/2026-12-21-video-generation-design.md`

## Global Constraints

- Work on a branch `video-generation`; merge to `master` and push at the end (the owner's standing rule). Commit with `git commit -F <utf-8 file, no BOM> -- <paths>`, message ending `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never `--no-verify`. Never commit `dist/Y-LAI Lab.exe`, `evals/deepeval/bench.py`, `launcher/AgentOrchestrator/Tandem.cs` or the owner's untracked files (including `LTX 2.5 Image to Video.json`, read-only).
- Never edit files with PowerShell `Get-Content`/`Set-Content`.
- Public repo: no personal details. Say "the owner". No user names or user paths in code, tests, docs or the shipped workflow.
- Build hidden at BelowNormal priority: `dotnet build launcher/AgentOrchestrator/AgentOrchestrator.csproj -c Debug`. Self-test: `launcher/AgentOrchestrator/bin/Debug/net8.0-windows10.0.17763.0/Y-LAI Lab.exe --self-test`, run hidden; pass = exit 0 and no `Unhandled` in stderr. New `SelfTest()` methods are registered in `App.xaml.cs` beside `Markdown.SelfTest();`.
- Engine tests: `python -m pytest tests/test_orchestrator.py -k <name> -q`. Web tests: `node --test launcher/AgentOrchestrator/web/test/<file>.test.mjs`. Narrowest check per change. No full suites unless asked.
- Smokes and the real app run behind the owner's windows. Launch, quit or test the real app only through a WMI-created process (`Invoke-CimMethod Win32_Process Create`), because Claude's AppData is virtualised.
- Never stop, restart or reconfigure the owner's Comfy Desktop or its server (port 8000). Stop only processes this code started, by pid. Never match processes by name.
- Pins (exact): model repo `Lightricks/LTX-2.5` at revision `69ecadd4932572caf956135d41cbcdbd697aa442`; package `https://github.com/Comfy-Org/ComfyUI/releases/download/v0.49.0/ComfyUI_windows_portable_nvidia.7z`, 2061674932 bytes, `sha256:e9b0c0ca2cb171082f814489e106e377aaa20034aa3a9acb3ffd32667e95405d`.
- Model files (name, ComfyUI folder = repo folder, bytes): `ltx-2.5-22b-distilled-transformer-nvfp4.safetensors` diffusion_models 18721548408; `gemma4-12b-with-proj-ltx-2.5-comfy-int8-convrot.safetensors` text_encoders 15372969374; `ltx-2.5-video-vae-bf16.safetensors` vae 1472223346; `ltx-2.5-audio-vae-bf16.safetensors` vae 364866540; `ltx-2.5-latent-spatial-upscaler-x2-bf16-1.0.safetensors` latent_upscale_models 995778752. Never `gemma4_e2b_it_int8_convrot`.
- Defaults: 10 s, 24 fps, random seed, aspect `16:9` for text to video; duration 1–20 s; shutdown delay 3 s; "Chats can make videos" on.
- The token is saved only with `ApiKeys.Save("HF_TOKEN", "Hugging Face", token)`. It is never shown back, logged or sent anywhere but Hugging Face.

## Review Focus

1. Comfy Desktop opens or closes between jobs: before starting its own server the app checks Desktop's port again, and never runs two ComfyUIs (Task 3 test `desktop serving → no launch`).
2. The app closes mid-render: its own ComfyUI must not outlive it (Task 4 smoke `window closing stops an own server`).
3. ComfyUI fails to start (a bad startup flag): the status shows ComfyUI's last output lines, and the chat's models still come back (Task 4 smoke `start failure still restores`).
4. iPhone playback: `/api/videos/file` answers `Range` requests with 206 and `Content-Range`, and an unsatisfiable range with 416 (Task 8 smoke).
5. A saved chat whose video file was later deleted: it reopens with a "video missing" line instead of an error (Task 7 test).

---

### Task 1: Video logic (`VideoGen.cs`) and the shipped workflow

**Files:**
- Create: `launcher/AgentOrchestrator/VideoGen.cs`, `prompts/ltx-2.5-video.json`
- Modify: `launcher/AgentOrchestrator/Models.cs` (settings), `launcher/AgentOrchestrator/App.xaml.cs` (register `VideoGen.SelfTest()`)

**Interfaces:**
- Produces:
  - `public sealed class VideoGenSettings { string Prompt=""; string Negative=""; string FirstFrame=""; int Seconds=10; int Fps=24; string Aspect="16:9"; long Seed=-1; string StartupArgs=""; bool StartupArgsSet; string EngineFolder=""; string ModelsFolder=""; bool ChatsCanMakeVideos=true; }`, as `AppSettings.VideoGen` (`Models.cs`, beside `ImageGen`).
  - `internal sealed record VideoJob(string Prompt, string Negative, string? FirstFrame, int Seconds, int Fps, long Seed, string Aspect)`.
  - `internal sealed record VideoModelFile(string Name, string Folder, long Size)`.
  - `internal sealed record VideoEngine(string Python, string MainPy, string? ModelPathsYaml, string Source)`, where `Source` is `"desktop"`, `"folder"` or `"installed"`.
  - `internal static class VideoGen`:
    - Constants: `ModelRepo`, `ModelRevision`, `IReadOnlyList<VideoModelFile> Models`, `MinSeconds=1`, `MaxSeconds=20`, `TimeSpan ShutdownDelay=3 s`, `string[] Aspects={"16:9","9:16","1:1"}`, `string VideosFolder => <DataRoot>\videos`, `string EngineRoot => <DataRoot>\video-engine`.
    - `JsonObject LoadTemplate()`, reading `prompts/ltx-2.5-video.json` under `LauncherLogic.FindWorkflowRoot()`.
    - `JsonObject FillWorkflow(JsonObject template, VideoJob job, string? uploadedImage, string prefix)`.
    - `(int W, int H) AspectSize(string aspect)`.
    - `IReadOnlyList<VideoModelFile> MissingModels(IEnumerable<string> modelRoots)`.
    - `IReadOnlyList<string> ModelRoots(VideoEngine e, string modelsFolder)`.
    - `VideoEngine? FindDesktop(string appData)`, `VideoEngine? FromFolder(string folder)`, `VideoEngine? Installed(string engineRoot)`.
    - `string ModelPathsYaml(string modelsFolder)`.
    - `IReadOnlyList<string> ServerArgs(VideoEngine e, string userArgs, int port, string inputDir, string outputDir, string modelPathsYaml)`.
    - `int DesktopPort(string appData)`, 8000 when Desktop's config doesn't say.
    - `string ChatResult(VideoJob job, int w, int h, string file)`.
    - `string? ResultVideo(string text)`.
    - `void SelfTest()`.

- [ ] **Step 1: Write `prompts/ltx-2.5-video.json`.** Copy the owner's export. Remove nodes `398:393`, `398:380`, `398:383`, `398:382`, `398:381` and set `398:364.inputs.text` to `["398:376", 0]`. Set `398:376.inputs.value` to `""` and `395.inputs.image` to `"first-frame.png"`. (Ruling: the enhance branch is stripped once in the shipped file instead of at runtime. Same result, less code.)
- [ ] **Step 2: Write the failing self-test `VideoGen.SelfTest()`.** Use the file's own `Check(bool, string)` that throws. Assertions:

```csharp
var t = LoadTemplate();
Check(!t.ToJsonString().Contains("gemma4_e2b") && t["398:364"]!["inputs"]!["text"]!.ToJsonString() == """["398:376",0]""", "template: enhance branch gone");
Check((string)t["398:376"]!["inputs"]!["value"]! == "" && (string)t["395"]!["inputs"]!["image"]! == "first-frame.png", "template: cleaned");
var w = FillWorkflow(t, new("a fox runs", "blur", @"C:\x\f.png", 7, 30, 123, "16:9"), "up.png", "y-lai/v1");
Check((string)w["398:376"]!["inputs"]!["value"]! == "a fox runs" && (string)w["398:373"]!["inputs"]!["text"]! == "blur" && (string)w["395"]!["inputs"]!["image"]! == "up.png", "fill: prompt, negative, image");
Check((int)w["398:362"]!["inputs"]!["value"]! == 7 && (int)w["398:361"]!["inputs"]!["value"]! == 30 && (long)w["398:339"]!["inputs"]!["noise_seed"]! == 123 && (long)w["398:338"]!["inputs"]!["noise_seed"]! == 123, "fill: seconds, fps, seed");
Check((string)w["75"]!["inputs"]!["filename_prefix"]! == "y-lai/v1" && (bool)w["398:363"]!["inputs"]!["value"]! == false, "fill: prefix, image to video");
var tv = FillWorkflow(t, new("sky", "", null, 5, 24, 1, "9:16"), null, "p");
Check((bool)tv["398:363"]!["inputs"]!["value"]! && (string)tv["395"]!["class_type"]! == "EmptyImage" && (int)tv["395"]!["inputs"]!["width"]! == 1080 && (int)tv["395"]!["inputs"]!["height"]! == 1920, "fill: text to video");
Check(FillWorkflow(t, new("p", "", null, 99, 24, 1, "16:9"), null, "p")["398:362"]!["inputs"]!["value"]!.GetValue<int>() == MaxSeconds, "fill: seconds capped");
Check(!t.ToJsonString().Contains("a fox runs"), "fill: template untouched");
Check(AspectSize("16:9") == (1920, 1080) && AspectSize("1:1") == (1080, 1080) && AspectSize("bad") == (1920, 1080), "aspects");
Check(Models.Count == 5 && Models.Sum(m => m.Size) == 36927386420, "model list");
// MissingModels: a temp root with vae/ltx-2.5-audio-vae-bf16.safetensors at its exact size -> 4 missing; at the wrong size -> 5
var args = ServerArgs(new("py.exe", @"C:\c\main.py", null, "folder"), "--use-sage-attention --port 1", 8199, @"C:\i", @"C:\o", @"C:\m.yaml");
Check(args[0] == @"C:\c\main.py" && args.IndexOf("--use-sage-attention") < args.LastIndexOf("--port") && args[args.LastIndexOf("--port") + 1] == "8199" && args.Contains("--disable-auto-launch") && args.Contains("127.0.0.1"), "server args: user first, app last");
Check(ServerArgs(new("py.exe", "m.py", null, "folder"), "--x \"a b\"", 1, "i", "o", "y").Contains("a b"), "server args: quoted user value");
Check(ModelPathsYaml(@"D:\models").Contains(@"base_path: D:\models") && ModelPathsYaml(@"D:\models").Contains("latent_upscale_models: latent_upscale_models"), "model paths yaml");
var line = ChatResult(new("a fox", "", null, 10, 24, 5, "16:9"), 1344, 768, @"C:\v\a.mp4");
Check(line.StartsWith("Video generated and shown to the user.") && ResultVideo(line) == @"C:\v\a.mp4" && ResultVideo("hello") is null, "chat result line");
// FindDesktop on a fake %APPDATA% tree (temp dir) laid out like Comfy Desktop's config -> Python, main.py, YAML found; an empty tree -> null
// FromFolder: a temp folder with main.py and python_embeded\python.exe -> Source "folder"; without a Python -> null
```

- [ ] **Step 3: Build and run the self-test.** Expected: FAIL (does not compile, or `VideoGen` missing).
- [ ] **Step 4: Implement `VideoGen.cs` and `VideoGenSettings`.** `FillWorkflow` deep-clones the template. `ServerArgs` splits user args the way a command line does (quotes kept together) and puts them before the app's flags: `--listen 127.0.0.1 --port <p> --disable-auto-launch --input-directory --output-directory --extra-model-paths-config`. `FindDesktop` reads the owner's PC's Comfy Desktop layout as the reference (inspect `%APPDATA%\ComfyUI\config.json` and `%APPDATA%\Comfy Desktop\` through a WMI-created process, since Claude's view of AppData is virtualised), and the self-test fakes that layout. `ResultVideo` takes the `Saved: <path>.` field of a `ChatResult` line.
- [ ] **Step 5: Build and run the self-test.** Expected: PASS.
- [ ] **Step 6: Commit** `VideoGen.cs`, `Models.cs`, `App.xaml.cs` and `prompts/ltx-2.5-video.json`: "Video generation: the workflow, models and ComfyUI arguments".

### Task 2: Setup: install the engine, download models, Sage Attention, the token (`VideoSetup.cs`)

**Files:**
- Create: `launcher/AgentOrchestrator/VideoSetup.cs`
- Modify: `launcher/AgentOrchestrator/App.xaml.cs` (register `VideoSetup.SelfTest()`)

**Interfaces:**
- Consumes: `VideoGen.EngineRoot`, `VideoGen.Models`, `ModelRepo`, `ModelRevision`, `VideoGen.Installed`.
- Produces: `internal static class VideoSetup`:
  - `Task<VideoEngine> InstallAsync(HttpClient http, IProgress<(long Done, long Total)> progress, CancellationToken ct)`. Downloads to `<EngineRoot>.7z.part`, checks the exact size and sha256, extracts with `%WINDIR%\System32\tar.exe -xf`, deletes the archive, and returns `VideoGen.Installed(EngineRoot)!`. A wrong size or hash throws `VideoSetupException("The download didn't match …")`.
  - `Task DownloadModelsAsync(HttpClient http, string modelsFolder, IProgress<HubProgress> progress, CancellationToken ct)`. Uses `new HubDownloader(http, modelsFolder, HubLayout.Flat, HubDownloader.EnvToken(), folder: modelsFolder).DownloadAsync(VideoGen.ModelRepo, VideoGen.ModelRevision, missing as HubDownloadFile("<folder>/<name>", size), …)`. A refusal shows the downloader's existing gated message.
  - `bool HasSageAttention(VideoEngine e)`: runs `<python> -c "import sageattention"`, exit 0 means true.
  - `Task AddSageAttentionAsync(VideoEngine e, IProgress<string> log, CancellationToken ct)`: runs `<python> -m pip install "triton-windows>=3.6,<3.7" sageattention==1.0.6`, then checks `HasSageAttention`. If the check fails it throws `VideoSetupException` with pip's last lines.
  - `void SaveToken(string token)`: calls `ApiKeys.Save("HF_TOKEN", "Hugging Face", token.Trim())`. A blank token throws `ArgumentException`.
  - `bool VerifyPackage(string path, long size, string sha256)`.
  - `void SelfTest()`.

- [ ] **Step 1: Write the failing self-test.**
  - `VerifyPackage` is true for a temp file whose size and sha256 match, and false when one byte changes.
  - `InstallAsync` against a fake `HttpMessageHandler` serving 3 bytes ends in a `VideoSetupException` containing "didn't match", and leaves no `.part` file.
  - `SaveToken("  ")` throws.
  - The `HubDownloadFile` names built for a missing-models list are exactly `"vae/ltx-2.5-audio-vae-bf16.safetensors"` and so on. Expose them through `internal static IReadOnlyList<HubDownloadFile> DownloadList(IEnumerable<VideoModelFile>)`.
- [ ] **Step 2: Build and run the self-test.** Expected: FAIL.
- [ ] **Step 3: Implement `VideoSetup.cs`.** Download the package with a plain `HttpClient` stream (resume via `Range` when a `.part` file exists). Run child processes hidden, with `CreateNoWindow`.
- [ ] **Step 4: Build and run the self-test.** Expected: PASS.
- [ ] **Step 5: Manual gate.** Run `tar.exe -tf` on the real package in a scratch folder and confirm it lists `ComfyUI_windows_portable\python_embeded\python.exe`. If `tar.exe` can't read the 7z, rule in the ledger and fetch `7zr.exe` from 7-zip.org pinned by sha256 instead.
- [ ] **Step 6: Commit:** "Video generation: install ComfyUI, download the models, add Sage Attention".

### Task 3: ComfyUI client (`ComfyRunner.cs`)

**Files:**
- Create: `launcher/AgentOrchestrator/ComfyRunner.cs` (includes `internal sealed class FakeComfy`, an in-process HTTP fake that later smokes reuse)
- Modify: `launcher/AgentOrchestrator/App.xaml.cs` (register `ComfyRunner.SelfTest()`)

**Interfaces:**
- Consumes: `VideoEngine`, `VideoGenSettings`, `VideoGen.ServerArgs`, `ModelPathsYaml`, `DesktopPort`, `ShutdownDelay`.
- Produces:
  - `internal sealed record ComfyServer(string BaseUrl, bool Ours, Func<Task> StopAsync)`.
  - `internal sealed class ComfyException(string message) : Exception(message)`.
  - `internal sealed class ComfyRunner(HttpClient http)`:
    - `Task<ComfyServer?> DesktopServingAsync(int port, CancellationToken ct)`: `GET /system_stats` within 2 s.
    - `Task<ComfyServer> StartAsync(VideoEngine e, VideoGenSettings s, int desktopPort, CancellationToken ct)`: uses Desktop's server when it answers on `desktopPort` (the caller passes `VideoGen.DesktopPort(appData)`), otherwise starts `e.Python` with `ServerArgs` on a free port. Waits up to 180 s for `/system_stats`. If the process exits first, throws `ComfyException` with its last 20 output lines. `StopAsync` kills the process tree by pid and awaits its exit.
    - `Task<string> RenderAsync(ComfyServer srv, JsonObject workflow, string? firstFrame, string outFolder, IProgress<double> progress, CancellationToken ct)`. Uploads with `POST /upload/image` (multipart `image`), queues with `POST /prompt {prompt, client_id}`, and reports progress from `/ws?clientId=` (optional: a failed socket only loses the percent). Polls `GET /history/<id>` once a second, downloads the `SaveVideo` output via `GET /view`, saves `<outFolder>\<yyyyMMdd-HHmmss>-<seed>.mp4` plus a `.json` sidecar with the job, and returns the mp4 path. `node_errors` or `execution_error` become a `ComfyException` with ComfyUI's message.
    - `Task InterruptAsync(ComfyServer srv)`: `POST /interrupt`.
    - `Task ReleaseAsync(ComfyServer srv)`: for our own server, `await srv.StopAsync()`; otherwise `POST /free {"unload_models":true,"free_memory":true}`. Then `await Task.Delay(VideoGen.ShutdownDelay)` either way.
  - `internal sealed class FakeComfy : IDisposable` (`int Port`; `List<string> Calls`; `bool FailPrompt`; `string? ExecutionError`; serves `/system_stats`, `/upload/image`, `/prompt`, `/history/<id>`, `/view`, `/interrupt`, `/free`).

- [ ] **Step 1: Write the failing self-test, using `FakeComfy`.**
  - `RenderAsync` with a first frame calls, in order, `/upload/image`, `/prompt`, `/history/…`, `/view`. It returns an existing `.mp4` in the temp folder with a sidecar.
  - `FailPrompt` throws `ComfyException` carrying the fake's `node_errors` text.
  - `ExecutionError = "Allocation on device"` throws a `ComfyException` containing it.
  - `ReleaseAsync` on `ComfyServer(url, false, …)` posts `/free` and doesn't call `StopAsync`.
  - On `Ours: true` it calls `StopAsync` once and posts nothing.
  - Both take at least `ShutdownDelay`. Shorten it in the test through `internal static TimeSpan DelayOverride`.
  - Desktop serving means no launch: `StartAsync` with `desktopPort` set to the fake's port returns `Ours == false` and starts no process (the engine's `Python` is a path that doesn't exist, so a launch would throw).
- [ ] **Step 2: Build and run the self-test.** Expected: FAIL.
- [ ] **Step 3: Implement `ComfyRunner.cs` and `FakeComfy`.**
- [ ] **Step 4: Build and run the self-test.** Expected: PASS.
- [ ] **Step 5: Commit:** "Video generation: the ComfyUI client".

### Task 4: The video queue and the GPU hand-off (`MainWindow.VideoQueue.cs`)

**Files:**
- Create: `launcher/AgentOrchestrator/MainWindow.VideoQueue.cs`, `launcher/AgentOrchestrator/MainWindow.VideoSmoke.cs`
- Modify: `launcher/AgentOrchestrator/App.xaml.cs` (`--video-smoke`, wired like `--strata-smoke`), `launcher/AgentOrchestrator/MainWindow.ImageGen.cs` (pictures wait while `VideoBusy`), window closing (stop an own server)

**Interfaces:**
- Consumes: `ComfyRunner`, `ComfyServer`, `VideoGen.*`, and the picture path's `FreeGpuForImageAsync` / `RestoreAfterImageAsync` / `StopImageServer` / `ImageBusy` (`MainWindow.ImageGen.cs`).
- Produces:
  - `internal sealed record QueuedVideo(VideoJob Job, bool ForChat, TaskCompletionSource<string> Done)`.
  - `Task<string> EnqueueVideo(VideoJob job, bool forChat)`: the saved mp4 path, or throws `ComfyException`. A chat job goes to the front.
  - `void CancelVideos()`, `bool UnqueueVideo(int index)` (index 0 is the running one, which can't be unqueued), `bool VideoBusy`, `IReadOnlyList<QueuedVideo> VideoQueue`, `(double Percent, string Status) VideoState`, `event Action? VideoChanged`.
  - `VideoEngine? CurrentVideoEngine()`: from settings, an install, or Desktop. `bool VideoReady(out string reason)`: an engine and no missing models.
  - `internal Func<ComfyRunner>? _videoRunnerForSmoke`: the smoke swaps in a runner pointed at `FakeComfy`.
- Flow per run (one GPU job at a time):
  1. Wait while `ImageBusy`.
  2. Free the GPU as a picture does, with `forChat` carried into the restore. Stop a loaded image server.
  3. Start the server.
  4. Render each queued job in turn.
  5. After the queue empties, or on cancel or error, `ReleaseAsync`.
  6. Restore what step 2 pushed off.
  7. Complete the chat job's `Done`.

  The restore always runs, even on errors.

- [ ] **Step 1: Write the failing smoke `VideoSmoke()`** (`--video-smoke`, hidden window, `FakeComfy`, `DelayOverride` 200 ms, a fake engine). Checks:
  - Two `EnqueueVideo` calls are both saved in order with one start and one release.
  - A restore spy records that it ran after the release returned, and no earlier than the delay after the stop.
  - With `ImageBusy` faked true, the video doesn't start until it clears.
  - Start failure still restores: a runner whose `StartAsync` throws `ComfyException("bad flag\nline2")` makes `EnqueueVideo` throw that message, `VideoState.Status` contains `bad flag`, and the restore spy still ran.
  - Window closing stops an own server: with an own fake server running, calling the window's close cleanup invokes its `StopAsync`.
  - `CancelVideos` mid-render posts `/interrupt`, then releases.
- [ ] **Step 2: Build and run** the smoke hidden via WMI. Expected: FAIL.
- [ ] **Step 3: Implement the queue.** Reuse the picture path's free/restore. Don't copy it; factor out only what both need.
- [ ] **Step 4: Build, run the smoke and the self-test.** Expected: PASS.
- [ ] **Step 5: Commit:** "Video generation: one queue, and the GPU handed over and back".

### Task 5: The Video Generation tab (`MainWindow.VideoGen.cs`)

**Files:**
- Create: `launcher/AgentOrchestrator/MainWindow.VideoGen.cs`
- Modify: `launcher/AgentOrchestrator/MainWindow.xaml` (a `VideosView` grid beside `ImagesView`), `launcher/AgentOrchestrator/MainWindow.Sidebar.cs` (a "Video Generation" action after "Images", both places it's added), the other pages' `Close*` lists, `MainWindow.VideoSmoke.cs` (tab checks)

**Interfaces:**
- Consumes: Task 4's queue API, `VideoGen`, `VideoSetup`, `_settings.VideoGen`.
- Produces: `void OpenVideos()`, `void CloseVideos()`, `void RefreshVideoGallery()`. The gallery is every `*.mp4` in `VideoGen.VideosFolder`, newest first, each with its sidecar.
- Layout: built like `BuildImagesPage` (same `Section`, card, header and right-column structure and resources). The sections are listed in the spec under "The tab". Additions:
  - The Model section has the Hugging Face row, shown after a refused download: a licence link to `https://huggingface.co/Lightricks/LTX-2.5`, a `PasswordBox`, and Save, which calls `VideoSetup.SaveToken`, clears the box, and retries.
  - Startup arguments: on first ready, when `!StartupArgsSet` and `HasSageAttention`, the box gets `--use-sage-attention`.
  - The band notes that the model file is made for RTX 50-series cards. "Use another ComfyUI folder…" (a folder browse, `VideoGen.FromFolder`) sits beside Install.
  - The stage is a `MediaElement` (`LoadedBehavior=Manual`) with play/pause and a slider.
  - The first frame takes a drop like `HookImageDrop`.

- [ ] **Step 1: Add tab checks to `VideoSmoke`.**
  - Opening the tab builds a page tagged `VideosPage`.
  - With no engine, Generate is disabled and the band text contains "Install video engine".
  - With a fake ready engine and the models present in a temp root, Generate is enabled.
  - Duration 0 is clamped to 1 and 30 to 20.
  - Saving token `"hf_test"` makes `ApiKeys.Get("HF_TOKEN") == "hf_test"` and empties the box. Restore the previous key after.
  - The gallery lists a fake `.mp4` plus its sidecar from a temp videos folder.
- [ ] **Step 2: Build and run.** Expected: FAIL.
- [ ] **Step 3: Implement the tab.**
- [ ] **Step 4: Build and run the smoke and the self-test.** Expected: PASS.
- [ ] **Step 5: Manual gate.** Screenshot the Images and Video Generation tabs side by side (hidden window, `RenderTargetBitmap`). Check that they share the same skeleton. Send the screenshot to the owner.
- [ ] **Step 6: Commit:** "Video generation: the Video Generation tab".

### Task 6: Engine: the `generate_video` tool and purposes

**Files:**
- Modify: `engine/orchestrator.py`, `prompts/purposes.json`, `tests/test_orchestrator.py`

**Interfaces:**
- Consumes: the request's `video_gen` (`{"seconds": int, "fps": int, "max_seconds": 20, "model": "LTX 2.5"}`, or absent).
- Produces:
  - `VIDEO_MAX_SECONDS = 20`.
  - `def video_gen_extras(request: dict[str, Any]) -> tuple[list[dict], dict[str, Any], str]`, returning `([], {}, "")` without `video_gen`.
  - The tool `generate_video(prompt, image="", duration=None, negative="", seed=None, aspect="")`. The handler calls `unload_models()`, then `launcher_call("video", prompt=, negative=, image=, seconds=, seed=, aspect=)`, and returns the answer's `result`. With no app answering it returns `"ERROR: video generation is only there when the app runs this turn"`.
  - `TOOL_PLAIN["generate_video"] = "making videos"`, `TOOL_JOBS["generate_video"] = "make videos"`.

- [ ] **Step 1: Write failing tests in `tests/test_orchestrator.py`.**
  - `test_video_gen_extras_absent_without_request`: `video_gen_extras({}) == ([], {}, "")`.
  - `test_video_gen_extras_tool_and_note`: one tool named `generate_video`, with `prompt` required, and "LTX 2.5" in the note.
  - `test_generate_video_rejects_bad_image`: `image="relative.png"` and a missing absolute path each raise `WorkflowError` mentioning "full path".
  - `test_generate_video_clamps_duration`: with `launcher_call` patched, `duration=99` sends `seconds=20`, `duration=None` sends the request's `seconds`, and `unload_models` is called before `launcher_call`.
  - `test_purposes_video_follows_image`: for every purpose in `orchestrator.purposes()` and both lists, `("generate_video" in p[k]) == ("generate_image" in p[k])`.
  - `test_chat_and_code_offer_generate_video`: the chat and code tool lists include `generate_video` when `video_gen` is set, and a purpose that drops it keeps it aside through `purpose_extras`. Follow `image_gen_extras`' existing tests at ~3700.
  - `test_pi_turn_has_no_video_gen`: following the `image_gen` cut at ~7339.
- [ ] **Step 2: Run them.** Expected: FAIL.
- [ ] **Step 3: Implement.**
  - `video_gen_extras` goes beside `image_gen_extras`. Wire it at ~5094 (chat) and ~6896 (code) through `purpose_extras` with its note, like `generate_image`, and cut `video_gen` from Pi requests.
  - Add `generate_video` to `drop_chat` and `drop_code` of `coding`, `web`, `program` and `review` in `purposes.json`.
  - Add one sentence to the Images purpose's `role_text`: "Make a video with generate_video when the user asks for one; to animate a picture, set image to its full path."
- [ ] **Step 4: Run them.** Expected: PASS. Also run `-k purpose` and `-k image_gen` for neighbours.
- [ ] **Step 5: Commit:** "Video generation: the generate_video tool, offered wherever pictures are".

### Task 7: Launcher: videos in chats

**Files:**
- Modify:
  - `launcher/AgentOrchestrator/LauncherLogic.cs`: a `video_gen` request field: a `VideoGenRequest? videoGen` parameter on `BuildChatRequest`/`BuildCodeRequest`, like `ImageGenRequest`. The window passes `new(Seconds, Fps)` only when `VideoReady` and `ChatsCanMakeVideos`.
  - `MainWindow.xaml.cs`: `case "video": Forget(AnswerVideoAsync(ev, _process));`.
  - `MainWindow.CallStep.cs`: `"generate_video" => ("\uE714", "Making a video", Arg("prompt"))`, plus the label list.
  - `MainWindow.Extras.cs`: `"generate_video" => "making videos"`.
  - `Markdown.cs`: a video element.
  - The chat's picture-display path, wherever `ImageGen.ResultCaption`/`ChatResult` lines become a picture.
  - `ChatPictures.OwnFolders` gets `"videos"`.

**Interfaces:**
- Consumes: `EnqueueVideo(job, forChat: true)`, `VideoGen.ChatResult`, `ResultVideo`.
- Produces:
  - `Task AnswerVideoAsync(JsonObject ev, Process? asker)` answers `{"result": <ChatResult line or "ERROR: …">, "video": <path>}`.
  - `public static Action<string, FrameworkElement>? Markdown.OpenVideo`.
  - `Markdown.VideoElement(string path)`: a `MediaElement` with play/pause, scrubber and Open, or a "video missing: <file name>" line when the file is gone.

- [ ] **Step 1: Write failing checks.**
  - In `LauncherLogic.SelfTest`: `BuildChatRequest` with video ready carries `"video_gen":{"seconds":10,"fps":24,…}`, and without it has no `video_gen`.
  - In `Markdown.SelfTest`: rendering a `ChatResult` video line with an existing temp `.mp4` gives one `MediaElement`. With a deleted file it gives the "video missing" text and doesn't throw (Review Focus 5).
- [ ] **Step 2: Build and run the self-test.** Expected: FAIL.
- [ ] **Step 3: Implement.** Trace how a `generate_image` picture shows and saves in a chat (`AnswerImageAsync`, `PaintForChatAsync`, the reply's `ChatResult` line, `ResultCaption`) and give videos the same path. A progress line ("Making a video… 42%") comes from `VideoChanged` while the turn waits.
- [ ] **Step 4: Build and run the self-test.** Expected: PASS.
- [ ] **Step 5: Commit:** "Video generation: videos made and shown in chats".

### Task 8: Web routes (`MainWindow.WebVideos.cs`)

**Files:**
- Create: `launcher/AgentOrchestrator/MainWindow.WebVideos.cs`
- Modify: `launcher/AgentOrchestrator/MainWindow.WebApp.cs` (routes beside `/api/images*` at ~446; `WebVideosSmoke` added to the `--webapp-smoke` chain at ~1117)

**Interfaces:**
- Consumes: Tasks 4 and 5's queue, gallery and setup APIs.
- Produces:
  - `GET /api/videos` → `{settings, ready, reason, engine:{source}, missing:[{name,size}], tokenNeeded, sage:{has, canAdd}, gallery:[{path,prompt,seed,seconds,fps,width,height}]}`.
  - `GET /api/videos/status` → `{busy, percent, status, queue:[{prompt,seed}]}`.
  - `POST /api/videos/generate {settings, firstFrame?: base64 png/jpg}` → `{queued}`. A blank prompt gives 400. Not ready gives 409 with the reason.
  - `POST /api/videos/cancel`, `POST /api/videos/unqueue {index}`. An unknown index gives 404.
  - `POST /api/videos/setup {action: "install"|"models"|"sage"|"token", token?}`. Not "use another folder", which is desktop-only.
  - `GET /api/videos/file?path=` serves `video/mp4` from `VideosFolder` only (anything else gives 404), with `Accept-Ranges: bytes`, `Range` → 206 plus `Content-Range`, and an unsatisfiable range → 416.
  - `DELETE`, with the same delete route shape as images.

- [ ] **Step 1: Write the failing `WebVideosSmoke`.** It mirrors `WebImagesSmoke`'s `Call` helper and uses `FakeComfy` plus a temp videos folder holding a 1000-byte fake mp4. Checks:
  - The gallery lists it.
  - `Range: bytes=0-99` gives 206, `Content-Range: bytes 0-99/1000`, and 100 bytes.
  - `bytes=900-` gives 100 bytes.
  - `bytes=5000-` gives 416.
  - A path outside the folder gives 404.
  - A blank prompt gives 400.
  - Generate, then status shows busy, then the job is saved.
  - Unqueue index 5 gives 404.
  - Setup `token` saves `HF_TOKEN`. Restore the previous key after.
- [ ] **Step 2: Build and run** `--webapp-smoke` hidden via WMI. Expected: FAIL.
- [ ] **Step 3: Implement the routes.**
- [ ] **Step 4: Build and run** `--webapp-smoke`. Expected: PASS.
- [ ] **Step 5: Commit:** "Video generation: the web app's video routes".

### Task 9: The web app's Video Generation page and chat videos

**Files:**
- Create: `launcher/AgentOrchestrator/web/js/videos.js`, `launcher/AgentOrchestrator/web/test/videos.test.mjs`
- Modify:
  - `web/index.html`: `<script type="module" src="js/videos.js">`, `<section class="view spage" id="view-videos">`, a tab and a drawer item `data-open="view-videos"` after Images, and an icon symbol `#i-video`.
  - `web/styles.css`.
  - `web/js/markdown.js` or `web/js/chat.js`: a video line becomes `<video controls playsinline preload="metadata" src="/api/videos/file?path=…">`.
  - `web/sw.js`: never cache `/api/videos/file`.

**Interfaces:**
- Consumes: Task 8's routes.
- Produces: pure exports tested by Node, plus the DOM part loaded only in a page, like `images.js`:
  - `formToJob(form) -> {prompt, negative, seconds, fps, aspect, seed}`, which clamps seconds to 1–20 and turns a blank seed into -1.
  - `setupView(state) -> {show: "install"|"models"|"token"|"ready", text}`.
  - `stageView(status, sawBusy)`.
  - `videoSrc(path)`.

- [ ] **Step 1: Write the failing `videos.test.mjs`.**
  - `formToJob({seconds:"0"}).seconds === 1` and `formToJob({seconds:"99"}).seconds === 20`.
  - A blank seed gives `-1`.
  - `setupView({engine:null})` gives `show === "install"`, and `{engine:{}, missing:[1], tokenNeeded:true}` gives `"token"`.
  - `videoSrc("C:\\v\\a b.mp4") === "/api/videos/file?path=C%3A%5Cv%5Ca%20b.mp4"`.
  - The chat renderer turns a `ChatResult` video line into a `<video` with `playsinline`.
  - Also add to `index.test.mjs`/`sw.test.mjs`: the tab exists, and the file route is never cached.
- [ ] **Step 2: Run** `node --test launcher/AgentOrchestrator/web/test/videos.test.mjs` (plus `index`, `sw` and `chat`). Expected: FAIL.
- [ ] **Step 3: Implement.** Follow `images.js` and `docs/concepts/web-code-chat-concept.html`, the approved look.
- [ ] **Step 4: Run the same tests.** Expected: PASS. Rebuild, because `web/**` is embedded.
- [ ] **Step 5: Commit:** "Video generation: the web app's Video Generation page and chat videos".

### Task 10: Changelog and the real run

**Files:**
- Modify: `CHANGELOG.md` (under `## Next publish`: Desktop App and Web App bullets in the owner's plain style)

- [ ] **Step 1: Write the changelog bullets.** Cover the tab, chat videos, the web page, the token box and startup arguments, and the RTX 50-series note.
- [ ] **Step 2: Real end-to-end on the owner's PC** (Debug build via WMI, Comfy Desktop closed):
  1. A 10-second video from a picture in the tab plays, and the gallery shows it.
  2. In a chat, "animate this picture" with an attachment plays inline. Confirm from the log that ComfyUI's process exited, the delay passed, and then the chat model loaded.
  3. Open the web app and play the video on the iPhone page (the owner checks on the device).
  4. With Comfy Desktop open, a tab video renders on Desktop's server, and `/free` is called. The owner's Desktop isn't closed.
- [ ] **Step 3: Pinned install trial.** In a scratch data root (an environment override or `--data-root`, whichever the app supports), run Install video engine, point the models folder at the existing model folder, and render one 3-second video. Try Add Sage Attention there: if it fails, remove the button (desktop and web) and say so in the changelog (the spec's fallback). Then delete the scratch engine.
- [ ] **Step 4: Run** `--self-test`, `--video-smoke`, `--webapp-smoke` and the new or changed web and engine tests once. Expected: all PASS.
- [ ] **Step 5: Commit** the changelog, merge `video-generation` into `master` and push. Then ask the owner "Publish now?".
