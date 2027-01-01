using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// Video shots (Video Generation's "Direct longer videos"): a job's shots render one after another on the run's ComfyUI,
// each starting from the last frame of the one before, with one seed; engine\video_join.py (run with the video engine's own
// Python, which has PyAV) joins them into one video. The joined video is saved as a one-shot video is; its shots and their
// prompts go in a "<video>-shots" folder beside it. A Cancel or a failed join leaves the shots in their working folder.
public partial class MainWindow
{
    internal Func<string, int, IReadOnlyList<string>, bool, CancellationToken, Task>? _videoJoinForSmoke; // --video-smoke: a join without PyAV
    internal Func<string, string, CancellationToken, Task>? _videoUpscaleForSmoke; // --video-smoke: (in, out) an upscale without Real-ESRGAN
    internal Func<string, int, int, Task<IReadOnlyList<VideoShot>>>? _videoSplitForSmoke; // --video-smoke: a plan without the engine
    private readonly SemaphoreSlim _planGate = new(1, 1);
    private CancellationTokenSource _planCts = new(); // CancelVideos cancels and replaces it
    private bool _planning; // a plan's text model may be on the GPU
    private int _plans; // jobs waiting to plan or planning
    internal string? VideoError; // the last video's failure, for the web app's red card: until it is closed (POST /api/videos/dismiss) or a video starts

    // The tab's and the web app's videos: with "Direct longer videos" on, a video of SplitNeverUnder s or more rendered on this
    // PC is planned first (the chat worker's model, engine --split-video), after any video holding the GPU hands it back; a plan of
    // one shot renders the prompt whole, at most MaxSeconds, and a failed plan fails the video (one long shot crashed H3). Chats plan in
    // the engine (orchestrator.video_gen_extras).
    // One plan at a time, and never beside a GPU run: a run waits while _planning (RunVideoSegmentAsync, StartImageServerAsync).
    // Cancel (CancelVideos) ends the jobs waiting to plan or planning too; they count as busy meanwhile.
    // Unsplit, the planner still rewrites the prompt as one clip, as VideoJob.Sent: for MiniMax H3 its own format with each cut a numbered
    // shot (orchestrator.h3_clip), for LTX one paragraph (orchestrator.LTX_PROMPT); "Use the shot planner" off sends it as typed. a saved rewrite of the same prompt and length is reused while "Plan the shots again" is off.
    // Another PC's video (outFolder: its temp folder, ct: it hanging up) is planned here too, with its own split and replan.
    internal async Task<string> EnqueuePlannedVideoAsync(VideoJob job, bool forChat, CancellationToken ct = default, string? outFolder = null, bool? askedSplit = null, bool? askedReplan = null, bool? askedPlan = null)
    {
        VideoError = null;
        if (outFolder is null && _settings.ShareHost.Length > 0 && PrimaryVideoInfo is not { Ready: true })
            await RefreshPrimaryVideoAsync(); // a connected PC whose last word from the primary was a failure (it was restarting): asked again
                                              // before this PC renders it itself, with no ComfyUI to do it
        var replan = askedReplan ?? _settings.VideoGen.ReplanShots;
        Task<string> EnqueueVideo(VideoJob j, bool chat) => this.EnqueueVideo(j, chat, outFolder, outFolder is null ? default : ct);
        var planned = (askedPlan ?? _settings.VideoGen.UsePlanner) && !VideoOnPrimary; // a synced PC's video is planned on the primary
        var h3 = _settings.VideoGen.Model == VideoGen.MiniMaxH3 && planned;
        var split = (askedSplit ?? _settings.VideoGen.SplitShots) && job.Seconds >= VideoGen.SplitNeverUnder && planned;
        var ltx = planned && !h3 && !split; // LTX in one clip: rewritten in its own style
        if (!planned)
            return await EnqueueVideo(VideoGen.Unsplit(job), forChat);
        if (!split && !replan && VideoGen.SavedSent(VideoGen.VideosFolder, job.Prompt, Math.Min(job.Seconds, VideoGen.MaxSeconds)) is { } sent
            && sent.Contains("integrated_multimodal_description:") == h3) // ponytail: H3's rewrite has its field, LTX's paragraph none
        {
            Log("Shots: the rewritten prompt reused from an earlier video with this prompt (Plan the shots again is off)");
            return await EnqueueVideo(VideoGen.Unsplit(job) with { Sent = sent }, forChat);
        }
        if (split && h3 && H3ReferenceInstalled()) // the Storyboard tab's plan for this prompt, even when planning again; without one it is directed as a film
        {
            await (_gpuMemory ??= Task.Run(LauncherLogic.GpuMemoryBytes)); // the phone can start one before the Video page was ever opened
            var (boards, most) = (VideoGen.StoryboardsFolder, VideoGen.ScenePartSeconds(job.Megapixels, VideoTotalGb()));
            if (job.FirstFrame is not { Length: > 0 } || VideoGen.SavedPlan(boards, job.Prompt, job.Seconds, VideoGen.BoardShotMin, least: 1) is null)
                if (FilmRefusal() is { } refused)
                    Log($"Shots: not directed as a film: {refused}");
                else
                {
                    boards = VideoGen.FilmsFolder;
                    if (replan || VideoGen.SavedScenes(boards, job.Prompt, job.Seconds, most, film: job) is null)
                    {
                        using var filming = CancellationTokenSource.CreateLinkedTokenSource(ct, _planCts.Token);
                        job = await FilmAsync(job, forChat, filming.Token);
                    }
                }
            if (VideoGen.SavedScenes(boards, job.Prompt, job.Seconds, most, boards == VideoGen.FilmsFolder ? job : null) is [var scene, .. var more])
            {
                Log($"Shots: the Storyboard of this prompt in {(more.Count == 0 ? "one render" : $"{more.Count + 1} renders")}, with {scene.Pictures.Count + more.Sum(s => s.Pictures.Count)} pictures");
                return await EnqueueVideo(job with { Scene = more.Count == 0 ? scene : null, Parts = more.Count == 0 ? null : [scene, .. more], FirstFrame = scene.Pictures[0].Path,
                    Sent = string.Join("\n\n", more.Prepend(scene).Select(VideoGen.ScenePrompt)) }, forChat);
            }
            if (job.FirstFrame is { Length: > 0 } && VideoGen.SavedPlan(boards, job.Prompt, job.Seconds, VideoGen.BoardShotMin) is { } board)
            {
                Log($"Shots: the Storyboard of this prompt shot by shot (one of its pictures is gone, or it is from an older version): "
                    + $"{board.Count} shots, {board.Count(x => x.Picture is not null)} stills");
                return await EnqueueVideo(job with { Shots = board }, forChat);
            }
        }
        if (split && !replan && VideoGen.SavedPlan(VideoGen.VideosFolder, job.Prompt, job.Seconds,
                _settings.VideoGen.Model == VideoGen.MiniMaxH3 ? VideoGen.H3ShotMin : VideoGen.ShotMin) is { } saved)
        {
            Log($"Shots: {saved.Count} shots reused from an earlier video with this prompt (Plan the shots again is off)");
            return await EnqueueVideo(job with { Shots = saved }, forChat);
        }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct, _planCts.Token);
        IReadOnlyList<VideoShot> shots = [];
        var why = "the plan kept the prompt whole or was unusable";
        _plans++;
        var gated = false;
        try
        {
            if (_videoOnGpu || ImageBusy || _planning)
                SetVideoState(0, "Waiting to plan shots…");
            await _planGate.WaitAsync(cancel.Token);
            gated = true;
            while (_videoOnGpu || ImageBusy) // the text model and ComfyUI never hold the GPU together
                await Task.Delay(250, cancel.Token);
            if (LocalWorker(ShotPlannerRole()) || ServerAgent(ShotPlannerRole())) // a planner on this GPU: a kept ComfyUI closes first (a cloud one leaves it open)
                await EndWarmVideoAsync();
            _planning = true; // on this thread, with no await since the check: no run takes the GPU in between
            SetVideoState(0, split ? "Planning shots…" : h3 ? "Writing H3's prompt…" : "Writing LTX's prompt…");
            var frame = job.FirstFrame is { Length: > 0 } f ? f : null;
            var mode = ltx ? "ltx" : !h3 ? "" : split && H3ReferenceReady(frame) ? "reference" : frame is not null ? "first frame" : "text";
            try { shots = await PlanShotsAsync(job.Prompt, split ? job.Seconds : Math.Min(job.Seconds, VideoGen.MaxSeconds), job.Fps, cancel.Token, mode, split); }
            catch (Exception x) when (x is not OperationCanceledException) { why = x.Message; }
        }
        catch (OperationCanceledException)
        {
            SetVideoState(0, "Cancelled");
            throw new ComfyException("The video was cancelled.");
        }
        finally
        {
            _planning = false;
            if (gated)
                _planGate.Release();
            _plans--;
            VideoChanged?.Invoke();
        }
        if (shots.Count > 1)
            return await EnqueueVideo(job with { Shots = shots, Seconds = Math.Min(shots.Sum(s => s.Seconds), VideoGen.MaxSplitSeconds) }, forChat);
        if ((h3 || ltx) && shots is [{ } one] && one.Prompt != job.Prompt)
            return await EnqueueVideo(VideoGen.Unsplit(job) with { Sent = one.Prompt }, forChat);
        if (split)
        {
            var failed = "The shot plan failed: " + why;
            Log("Shots: " + failed);
            if (outFolder is null)
                VideoError = failed;
            SetVideoState(0, "Failed: " + failed);
            throw new ComfyException(failed);
        }
        Log("Shots: the prompt couldn't be rewritten, sending it as typed: " + why);
        return await EnqueueVideo(VideoGen.Unsplit(job), forChat);
    }

    // The shot planner's role: the Video tab's pick while that worker is listed, else the Lead.
    private string ShotPlannerRole() => WriterChoices().Any(c => c.Id == _settings.VideoGen.ShotPlanner) ? _settings.VideoGen.ShotPlanner : "planner";

    // The workers a Shot planner picker lists: the chat's worker picker's (the Lead first).
    private List<RoleCard> ShotPlanners() => [.. _cards.Where(k => !k.Hidden && (k.IsCustom ? k.SetupProblem is null : true)).OrderBy(k => k.Role != "planner")];

    // H3's reference build on disk and a first frame for it: every shot of a split video shows the first frame as the character reference.
    private bool H3ReferenceReady(string? frame) => frame is not null && H3ReferenceInstalled();

    private bool H3ReferenceInstalled() => _settings.VideoGen.Model == VideoGen.MiniMaxH3 && CurrentVideoEngine() is { } engine
        && !VideoGen.MissingModels(VideoGen.ModelRoots(engine, _settings.VideoGen.ModelsFolder), VideoGen.MiniMaxH3, _settings.VideoGen.TextEncoder, shots: true).Intersect(VideoGen.H3RefModels).Any();

    // engine --split-video {worker, prompt, seconds, fps, h3, split} in the folder chat turns use; its last line is {"shots": [...]}. h3:
    // the engine's h3_shots mode ("" for LTX); with split off one shot, its prompt rewritten into H3's format.
    private async Task<IReadOnlyList<VideoShot>> PlanShotsAsync(string prompt, int seconds, int fps, CancellationToken ct, string h3 = "", bool split = true)
    {
        if (_videoSplitForSmoke is { } fake)
            return await fake(prompt, seconds, fps);
        var root = await RunEngineJsonAsync(new JsonObject { ["worker"] = WriterWire(ShotPlannerRole()), ["prompt"] = prompt, ["seconds"] = seconds, ["fps"] = fps,
            ["shotMin"] = _settings.VideoGen.Model == VideoGen.MiniMaxH3 ? VideoGen.H3ShotMin : VideoGen.ShotMin, ["h3"] = h3, ["split"] = split }, // H3: 5 s or more
            "--split-video", Log, ct); // the engine's "Shots: …" lines
        return ReadShots(root, h3.Length > 0 ? 1 : 2) ?? [];
    }

    // One engine request (flag: --split-video, --storyboard) in the folder chat turns use: its other lines go to `line` as they
    // come, its last one is the answer. Throws ComfyException with the engine's "error".
    private async Task<JsonElement> RunEngineJsonAsync(JsonObject request, string flag, Action<string> line, CancellationToken ct)
    {
        if (_workflowRoot is null || !RuntimeReady())
            throw new ComfyException("the engine isn't ready");
        var file = Path.Combine(Path.GetTempPath(), $"AgentOrchestrator-split-{Guid.NewGuid():N}.json");
        var prepared = LauncherLogic.PrepareChatFolder(SelectedProjectPath(), _workflowRoot, RunWorkers(), out _);
        try
        {
            File.WriteAllText(file, request.ToJsonString());
            var info = LauncherLogic.BuildSplitStartInfo(LauncherLogic.FindPython(), _workflowRoot, prepared.Path, file, flag);
            ApplyRuntime(info);
            using var p = Process.Start(info) ?? throw new ComfyException("the engine didn't start");
            var errors = p.StandardError.ReadToEndAsync(CancellationToken.None);
            var last = "";
            try
            {
                while (await p.StandardOutput.ReadLineAsync(ct) is { } said)
                    if (said.StartsWith('{'))
                        last = said;
                    else
                        line(said);
                await p.WaitForExitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { } // already exited
                throw;
            }
            if (last.Length == 0)
                throw new ComfyException((await errors).Trim() is { Length: > 0 } e ? e.Split('\n')[^1] : $"the engine exited {p.ExitCode}");
            using var doc = JsonDocument.Parse(last);
            if (doc.RootElement.TryGetProperty("error", out var failed) && failed.GetString() is { Length: > 0 } why)
                throw new ComfyException(why); // for --split-video: the planner's plans couldn't be used (orchestrator.ShotPlanError)
            return doc.RootElement.Clone();
        }
        finally
        {
            try { File.Delete(file); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            if (prepared.IsTemp)
                try { Directory.Delete(prepared.Path, true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
    }

    // owner's "shots" (the engine's plan: orchestrator.split_video_prompt) as VideoShots, each ShotMin..ShotMax s (one alone its own length);
    // null with fewer than least.
    private static List<VideoShot>? ReadShots(JsonElement owner, int least = 2)
    {
        if (!owner.TryGetProperty("shots", out var sh) || sh.ValueKind != JsonValueKind.Array)
            return null;
        List<VideoShot> shots = [.. sh.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object && x.TryGetProperty("seconds", out var xs) && xs.ValueKind == JsonValueKind.Number && xs.TryGetInt32(out _))
            .Select(x => new VideoShot(x.GetProperty("seconds").GetInt32(), Str(x, "prompt"), x.TryGetProperty("cut", out var c) && c.ValueKind == JsonValueKind.True)).Where(x => x.Prompt.Length > 0)];
        if (shots.Count > 1)
            shots = [.. shots.Select(x => x with { Seconds = Math.Clamp(x.Seconds, VideoGen.ShotMin, VideoGen.ShotMax) })];
        return shots.Count >= least ? shots : null;
    }

    private async Task<string> RenderShotsAsync(ComfyRunner runner, JsonObject template, QueuedVideo next, CancellationToken ct)
    {
        var job = next.Job;
        var shots = job.Shots!;
        var seed = job.Seed >= 0 ? job.Seed : Random.Shared.NextInt64(1L << 48); // one look for every shot
        var s = _settings.VideoGen;
        var home = next.OutFolder ?? VideoGen.VideosFolder; // another PC's video: its temp folder, never this PC's gallery
        var work = Path.Combine(home, "shots-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(work);
        var files = new List<string>();
        var frame = job.FirstFrame is { Length: > 0 } f ? f : null;
        var reference = H3ReferenceReady(frame) ? frame : null;
        for (var k = 0; k < shots.Count; k++)
        {
            var (shot, n, last) = (shots[k], k, k == shots.Count - 1);
            if (k > 0)
                frame = VideoGen.ShotStart(shot, reference is not null, frame); // a storyboard's still in place of the last frame
            var one = job with { Prompt = shot.Prompt, Seconds = shot.Seconds, Seed = seed, FirstFrame = frame, Shots = null,
                Model = s.Model, Encoder = s.TextEncoder, Mode = s.Mode, FrameStrength = s.FrameStrength, Compression = s.Compression };
            var still = last ? null : Path.Combine(work, $"shot{k + 1}-last.png");
            var onStill = k > 0 && shot.Picture is { } picture && picture == frame; // a storyboard's still: the shot's first frame, or At seconds in
            var at = onStill ? shot.At : 0;
            if (at > 0)
                one = one with { Prompt = VideoGen.PlaceStill(shot.Prompt, at, shot.Before) };
            SetVideoState((double)n / shots.Count * 100, $"Shot {n + 1} of {shots.Count} · Queued…");
            // H3 with its reference build: each later shot overlaps the last, but a cut is drawn fresh with the last frame as <Picture 2>
            var prev = reference is not null && k > 0 && !shot.Cut ? files[k - 1] : null;
            var shotStart = Stopwatch.GetTimestamp();
            var made = await RenderAsync(runner, now => runner.RenderAsync(now, VideoGen.FillWorkflow(template, one, frame is null ? null : Path.GetFileName(frame), "video/yl-shot", lastFrame: !last,
                    uploadedReference: reference is null ? null : Path.GetFileName(reference), uploadedOverlap: prev is null ? null : Path.GetFileName(prev),
                    overlapFrom: k > 0 ? VideoGen.H3ShotFrames(shots[k - 1].Seconds, k > 1 && !shots[k - 1].Cut) : 0, openOnImage: onStill, stillAt: at),
                frame, work, new Progress<(double Fraction, string Step)>(p => SetVideoState((n + p.Fraction) / shots.Count * 100, $"Shot {n + 1} of {shots.Count} · {p.Step}")), ct,
                log: line => Dispatcher.BeginInvoke(() => Log(line)), lastFrameTo: still, reference: reference, overlapVideo: prev), ct);
            Log($"Video time: shot {k + 1} of {shots.Count} rendered in {VideoTook(shotStart)} (the steps and loads in {ComfyRunner.LogPath})");
            var named = Path.Combine(work, $"shot{k + 1}.mp4"); // every shot has the same seed: SaveAsync's names would collide
            File.Move(made, named);
            File.Move(Path.ChangeExtension(made, ".json"), Path.ChangeExtension(named, ".json"));
            files.Add(named);
            frame = still;
        }

        var mp4 = await SaveJoinedAsync(template, job with { Seed = seed, Shots = null }, files, VideoGen.JoinOverlaps(shots, reference is not null), work, home, ct);
        var name = Path.GetFileNameWithoutExtension(mp4);
        var sidecar = Path.ChangeExtension(mp4, ".json");
        var side = JsonNode.Parse(File.ReadAllText(sidecar))!.AsObject();
        side["shots"] = name + "-shots/shots.json";
        File.WriteAllText(sidecar, side.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(work, "shots.json"), VideoGen.ShotsJson(shots).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Directory.Move(work, Path.Combine(home, name + "-shots"));
        if (next.OutFolder is null) // another PC's temp folder: the share code deletes it whole
            MediaFiles.KeepOnlyPlan(Path.Combine(home, name + "-shots")); // the clips and stills go; the plan stays for a regenerate
        return mp4;
    }

    // The rendered pieces joined into the job's one video, in `home` with its sidecar.
    private async Task<string> SaveJoinedAsync(JsonObject template, VideoJob whole, IReadOnlyList<string> files, int[]? overlaps, string work, string home, CancellationToken ct)
    {
        SetVideoState(99, "Joining the shots…");
        var joinStart = Stopwatch.GetTimestamp();
        var joined = Path.Combine(work, "joined.mp4");
        try { await JoinShotsAsync(joined, whole.Fps, files, _settings.VideoGen.OnTwos, ct, overlaps); }
        catch (Exception x) when (x is not OperationCanceledException and not ComfyException) { throw new ComfyException("Couldn't join the shots: " + x.Message); }
        Log($"Video time: shots joined in {VideoTook(joinStart)}");
        var mp4 = await ComfyRunner.SaveAsync(VideoGen.FillWorkflow(template, whole, null, "video/yl-video"), whole.FirstFrame, home,
            async (target, c) => { await using var from = File.OpenRead(joined); await from.CopyToAsync(target, c); }, CancellationToken.None, // joined: a Cancel now keeps it whole
            new JsonObject { ["seconds"] = whole.Seconds });
        File.Delete(joined);
        return mp4;
    }

    // A storyboard too long, or picked too fine, for one render (VideoJob.Parts): each part rendered with its own pictures, all at one size and
    // seed, and joined at the cuts they meet at. Each part's sound is levelled first: H3's loudness differs from render to render.
    private async Task<string> RenderPartsAsync(ComfyRunner runner, JsonObject template, QueuedVideo next, CancellationToken ct)
    {
        var job = next.Job with { Seed = next.Job.Seed >= 0 ? next.Job.Seed : Random.Shared.NextInt64(1L << 48) };
        var (parts, s) = (job.Parts!, _settings.VideoGen);
        var home = next.OutFolder ?? VideoGen.VideosFolder;
        var work = Path.Combine(home, "shots-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(work);
        var (w, h) = await SceneSizeAsync(parts[0].Pictures[0].Path, job.Megapixels, parts.Max(p => p.Seconds));
        var files = new List<string>();
        foreach (var (part, n) in parts.Select((p, i) => (p, i)))
        {
            var one = job with { Parts = null, Scene = part with { Width = w, Height = h }, Seconds = part.Seconds, Sent = VideoGen.ScenePrompt(part), Model = s.Model, Encoder = s.TextEncoder, Mode = s.Mode };
            var start = Stopwatch.GetTimestamp();
            var made = await RenderAsync(runner, now => runner.RenderAsync(now, VideoGen.FillWorkflow(template, one, null, "video/yl-shot"), part.Pictures[0].Path, work,
                new Progress<(double Fraction, string Step)>(p => SetVideoState((n + p.Fraction) / parts.Count * 100, $"Part {n + 1} of {parts.Count} · {p.Step} · {w}×{h}")), ct,
                log: line => Dispatcher.BeginInvoke(() => Log(line)), pictures: part.Pictures.Select(p => p.Path).ToList()), ct);
            Log($"Video time: part {n + 1} of {parts.Count} rendered in {VideoTook(start)}");
            var named = Path.Combine(work, $"part{n + 1}.mp4");
            File.Move(made, named);
            await LevelSoundAsync(named, ct);
            files.Add(named);
        }
        var mp4 = await SaveJoinedAsync(template, job with { Parts = null }, files, new int[parts.Count - 1], work, home, ct);
        StampSent(mp4, job);
        Directory.Delete(work, recursive: true);
        return mp4;
    }

    // The size a storyboard renders at: its first picture's shape, at the Quality picked or the most the card holds for that length.
    private async Task<(int W, int H)> SceneSizeAsync(string picture, double megapixels, int seconds)
    {
        var (w, h) = ImageMetadata.PixelSize(picture);
        if (w == 0)
            throw new ComfyException("The storyboard's first picture couldn't be read.");
        await (_gpuMemory ??= Task.Run(LauncherLogic.GpuMemoryBytes)); // the phone can start one before the Video page was ever opened
        var size = VideoGen.SceneSize(w, h, VideoGen.FitMegapixels(megapixels, seconds, VideoTotalGb()));
        Log($"Video: the storyboard renders at {size.W}x{size.H} ({megapixels:0.00} MP picked)");
        return size;
    }

    // Upscale to 1080p (VideoGenSettings.Upscale), in place: engine\video_upscale.py with the video engine's Python and Real-ESRGAN.
    // No upscaler installed, or a failure, keeps the video as rendered (the log says why); a Cancel kills it.
    private async Task UpscaleVideoAsync(string mp4, CancellationToken ct)
    {
        var temp = Path.ChangeExtension(mp4, ".1080p.mp4");
        SetVideoState(99, $"Upscaling to {VideoGen.UpscaleName(_settings.VideoGen.UpscaleHeight)}…");
        try
        {
            await RunUpscalerAsync(mp4, temp, _settings.VideoGen.UpscaleHeight, ct);
            File.Move(temp, mp4, overwrite: true);
        }
        catch (Exception x) when (x is not OperationCanceledException) { Log("Video: the upscale to 1080p failed, keeping the video as rendered: " + x.Message); }
        finally
        {
            try { File.Delete(temp); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
    }

    internal string? _vidUpscaling; // the gallery video being upscaled (UpscaleCopyAsync)
    // "<name>-1080p.mp4", "-2k" or "-4k"
    private static string UpscaledName(string mp4, int height) =>
        Path.Combine(Path.GetDirectoryName(mp4)!, $"{Path.GetFileNameWithoutExtension(mp4)}-{VideoGen.UpscaleName(height).ToLowerInvariant()}.mp4");
    private static bool IsUpscaled(string mp4) =>
        VideoGen.UpscaleSizes.Any(s => Path.GetFileNameWithoutExtension(mp4).EndsWith("-" + s.Name, StringComparison.OrdinalIgnoreCase));

    // Why the gallery's Upscale can't start for this video now; null: it can. upscaler: the reason is a missing upscaler.
    private (string Why, bool Upscaler)? UpscaleBlocked(string mp4, int height)
    {
        if (VideoBusy || _vidUpscaling is not null)
            return ("Wait for the video that's rendering or upscaling to finish.", false);
        if (IsUpscaled(mp4))
            return ("This video is already upscaled: upscale the original instead.", false);
        if (File.Exists(UpscaledName(mp4, height)))
            return ($"This video is already upscaled to {VideoGen.UpscaleName(height)}.", false);
        if (_videoUpscaleForSmoke is null && VideoSetup.UpscalerExe() is null)
            return ("The upscaler isn't installed: turn on Upscale to 1080p on the Video tab and download it from the setup card.", true);
        return null;
    }

    // The gallery's Upscale: "<name>-1080p.mp4" with a copy of the sidecar, beside the video (the original is kept). The caller checked
    // UpscaleBlocked. ponytail: no Cancel, and a render queued meanwhile shares the GPU with it (Real-ESRGAN is small); a queue gate if that bites.
    private async Task UpscaleCopyAsync(string mp4, int height)
    {
        var output = UpscaledName(mp4, height);
        var temp = Path.ChangeExtension(output, ".part.mp4");
        _vidUpscaling = mp4;
        SetVideoState(0, $"Upscaling {Path.GetFileName(mp4)} to {VideoGen.UpscaleName(height)}…");
        try
        {
            await RunUpscalerAsync(mp4, temp, height, CancellationToken.None);
            File.Move(temp, output);
            var sidecar = Path.ChangeExtension(mp4, ".json");
            if (File.Exists(sidecar))
                File.Copy(sidecar, Path.ChangeExtension(output, ".json"));
            SetVideoState(100, $"Upscaled to {VideoGen.UpscaleName(height)}");
            Toast("Upscaled: " + Path.GetFileName(output));
        }
        catch (Exception x)
        {
            Log($"Video: the upscale to {VideoGen.UpscaleName(height)} failed: " + x.Message);
            SetVideoState(0, "Upscale failed: " + x.Message);
            Toast("The upscale failed (see the log)", "#FF667A");
        }
        finally
        {
            _vidUpscaling = null;
            try { File.Delete(temp); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            RefreshVideoGallery();
        }
    }

    // engine\video_upscale.py with the video engine's Python and Real-ESRGAN: src upscaled into output; a Cancel kills it.
    private async Task RunUpscalerAsync(string mp4, string temp, int height, CancellationToken ct)
    {
            if (_videoUpscaleForSmoke is { } fake)
                await fake(mp4, temp, ct);
            else
            {
                var exe = VideoSetup.UpscalerExe() ?? throw new ComfyException("the upscaler isn't installed (the Video tab's setup window installs it)");
                var engine = CurrentVideoEngine() ?? throw new ComfyException("ComfyUI isn't installed");
                var script = LauncherLogic.EngineFile(LauncherLogic.FindWorkflowRoot() ?? throw new ComfyException("The app's engine folder wasn't found."), "video_upscale.py");
                var psi = new ProcessStartInfo(engine.Python) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
                foreach (var a in new[] { script, exe, mp4, temp, VideoGen.UpscaleSize(height).ToString() })
                    psi.ArgumentList.Add(a);
                using var p = Process.Start(psi) ?? throw new ComfyException("Couldn't start the video engine's Python.");
                var error = p.StandardError.ReadToEndAsync(CancellationToken.None);
                _ = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
                try { await p.WaitForExitAsync(ct); }
                catch (OperationCanceledException)
                {
                    try { p.Kill(entireProcessTree: true); }
                    catch (InvalidOperationException) { } // already exited
                    throw;
                }
                if (p.ExitCode != 0)
                    throw new ComfyException((await error).Trim());
            }
    }

    // Anime timing on 2s (VideoGenSettings.OnTwos) for a one-shot video, in place; a failure keeps the video as rendered.
    private async Task RetimeOnTwosAsync(string mp4, int fps, CancellationToken ct)
    {
        var temp = Path.ChangeExtension(mp4, ".twos.mp4");
        SetVideoState(99, "Anime timing (on 2s)…");
        try
        {
            await JoinShotsAsync(temp, fps, [mp4], true, ct);
            File.Move(temp, mp4, overwrite: true);
        }
        catch (Exception x) when (x is not OperationCanceledException) { Log("Video: anime timing (on 2s) failed, keeping the video as rendered: " + x.Message); }
        finally
        {
            try { File.Delete(temp); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
    }

    // engine\video_join.py [--twos] <out> <fps> <shots…> with the video engine's Python, hidden; a Cancel kills it.
    // overlaps: the frames each later shot repeats of the one before (VideoGen.JoinOverlaps: 1 its last frame, H3's overlap, 0 a cut), dropped by the joiner.
    private async Task JoinShotsAsync(string output, int fps, IReadOnlyList<string> shots, bool twos, CancellationToken ct, int[]? overlaps = null)
    {
        if (_videoJoinForSmoke is { } fake)
        {
            await fake(output, fps, shots, twos, ct);
            return;
        }
        await RunJoinScriptAsync([.. twos ? ["--twos"] : Array.Empty<string>(), .. overlaps is { } o && o.Any(x => x != 1) ? ["--overlap", string.Join(",", o)] : Array.Empty<string>(), output, fps.ToString(), .. shots], ct);
    }

    // A quiet video's sound brought to a normal level, in place, its picture untouched; a failure keeps the video as rendered.
    private async Task LevelSoundAsync(string mp4, CancellationToken ct)
    {
        if (_videoJoinForSmoke is not null || _videoRunnerForSmoke is not null)
            return; // a smoke test's video is no video
        var temp = Path.ChangeExtension(mp4, ".level.mp4");
        try
        {
            await RunJoinScriptAsync(["--level", temp, mp4], ct);
            if (File.Exists(temp)) // none: it was loud enough
                File.Move(temp, mp4, overwrite: true);
        }
        catch (Exception x) when (x is not OperationCanceledException) { Log("Video: the sound couldn't be brought to level, keeping it as rendered: " + x.Message); }
        finally
        {
            try { File.Delete(temp); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
    }

    private async Task RunJoinScriptAsync(string[] args, CancellationToken ct)
    {
        var engine = CurrentVideoEngine() ?? throw new ComfyException("ComfyUI isn't installed: set it up on the Video Generation tab.");
        var script = LauncherLogic.EngineFile(LauncherLogic.FindWorkflowRoot() ?? throw new ComfyException("The app's engine folder wasn't found."), "video_join.py");
        var psi = new ProcessStartInfo(engine.Python) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args.Prepend(script))
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new ComfyException("Couldn't start the video engine's Python.");
        var error = p.StandardError.ReadToEndAsync(CancellationToken.None);
        _ = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
        try { await p.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { } // already exited
            throw;
        }
        if (p.ExitCode != 0)
            throw new ComfyException("Couldn't join the shots: " + (await error).Trim());
    }
}
