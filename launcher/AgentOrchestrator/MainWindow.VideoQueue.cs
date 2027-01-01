using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// A video waiting or rendering. Done: the saved mp4, or a ComfyException (a failure, Cancel, taken out of the queue). OutFolder: another
// PC's video (MainWindow.Share.cs), saved there and kept out of the gallery (null: VideoGen.VideosFolder); Gone cancels that job alone.
// Waited: someone waits for the model it pushed off (a chat, another PC's chat model here): restored as a chat's, completed after it.
internal sealed record QueuedVideo(VideoJob Job, bool ForChat, TaskCompletionSource<string> Done, string? OutFolder = null, CancellationToken Gone = default)
{
    public bool Waited => ForChat || OutFolder is not null;
}

// The one video queue: the tab, the chat's generate_video and the web app all go through EnqueueVideo (on the UI thread). A run takes
// the GPU as a picture does (after any picture, which waits in turn while a video holds it), starts ComfyUI once, renders the queue in
// order, then hands the GPU back (ReleaseAsync) and restores what it pushed off, always, even after a failure or Cancel. The page's
// videos complete as each is saved; a chat's once its model is back.
public partial class MainWindow
{
    private readonly List<QueuedVideo> _videoQueue = []; // [0]: the running one
    private CancellationTokenSource? _videoCts; // the run's; null: no run
    private bool _videoOnGpu; // a run holds the GPU: pictures wait (StartImageServerAsync), the pictures' restore too (RestoreNowAsync)
    private volatile ComfyServer? _videoServer; // the run's ComfyUI, from its start (set off the UI thread then); window closing stops ours (StopVideoServer)
    // Our ComfyUI kept open WarmFor after a run of the page's videos, so the next one skips the start and the model loads; it ends then, on
    // Unload all models, or when anything else wants this PC's GPU (GpuMakeWayAsync, a local planner). The run's restore waits for its end.
    private ComfyServer? _warmVideo;
    private System.Windows.Threading.DispatcherTimer? _warmTimer;
    internal static TimeSpan WarmFor = TimeSpan.FromMinutes(5); // --video-smoke: zero (each run releases) but for its own check
    internal Func<ComfyRunner>? _videoRunnerForSmoke; // --video-smoke: a runner pointed at FakeComfy
    internal Func<bool, Task>? _videoRestoreForSmoke; // --video-smoke: a spy in place of RestoreAfterImageAsync(chat)
    private static readonly HttpClient VideoHttp = new() { Timeout = TimeSpan.FromSeconds(60) }; // each API call; a render polls, so it never waits this long

    internal event Action? VideoChanged;
    internal bool VideoBusy => _videoCts is not null || _videoQueue.Count > 0 || _plans > 0; // until the run has handed the GPU back and restored; jobs being planned (VideoShots)
    internal IReadOnlyList<QueuedVideo> VideoQueue => [.. _videoQueue];
    internal (double Percent, string Status) VideoState { get; private set; } = (0, ""); // Status: the run's step (ComfyUI's running node while it renders)

    private void SetVideoState(double percent, string status)
    {
        VideoState = (percent, status);
        VideoChanged?.Invoke();
    }

    // A chat job goes to the front: after the running one and any chats already waiting.
    internal Task<string> EnqueueVideo(VideoJob job, bool forChat, string? outFolder = null, CancellationToken gone = default)
    {
        var video = new QueuedVideo(job, forChat, new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously), outFolder, gone);
        _videoQueue.Insert(!forChat || _videoQueue.Count == 0 ? _videoQueue.Count : 1 + _videoQueue.Skip(1).TakeWhile(v => v.ForChat).Count(), video);
        VideoChanged?.Invoke();
        if (_videoCts is null)
            _ = RunVideosAsync();
        return video.Done.Task;
    }

    internal void CancelVideos()
    {
        _videoCts?.Cancel();
        _planCts.Cancel(); // the jobs waiting to plan or planning (EnqueuePlannedVideoAsync)
        _planCts = new();
    }

    // A job with shots that renders on another PC, or came from one, renders as one shot of its original prompt (at most VideoGen.MaxSeconds).
    private VideoJob UnsplitForAnotherPc(VideoJob job)
    {
        if (job.Shots is { Count: > 1 })
            Log("Shots: not used for a render on another PC");
        return VideoGen.Unsplit(job);
    }

    // A waiting video leaves the queue; the running one (index 0) can't: Cancel stops it.
    internal bool UnqueueVideo(int index)
    {
        if (index < 1 || index >= _videoQueue.Count)
            return false;
        var video = _videoQueue[index];
        _videoQueue.RemoveAt(index);
        video.Done.TrySetException(new ComfyException("The video was taken out of the queue."));
        VideoChanged?.Invoke();
        return true;
    }

    // The ComfyUI to use: the folder the owner picked, the one this app installed, else Comfy Desktop's.
    internal Func<VideoEngine?>? _videoEngineForSmoke; // --video-smoke: forces "no engine" whatever this PC has
    internal VideoEngine? CurrentVideoEngine() => _videoEngineForSmoke is { } seam ? seam() :
        (_settings.VideoGen.EngineFolder.Length > 0 ? VideoGen.FromFolder(_settings.VideoGen.EngineFolder) : null)
        ?? VideoGen.Installed(VideoGen.EngineRoot) ?? VideoGen.FindDesktop(AppDataFolder);

    private static string AppDataFolder => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    internal bool VideoReady(out string reason)
    {
        if (CurrentVideoEngine() is not { } engine)
        {
            reason = "ComfyUI isn't installed";
            return false;
        }
        var missing = VideoGen.MissingModels(VideoGen.ModelRoots(engine, _settings.VideoGen.ModelsFolder), _settings.VideoGen.Model, _settings.VideoGen.TextEncoder);
        reason = missing.Count == 0 ? "" : $"{missing.Count} model file{(missing.Count == 1 ? " is" : "s are")} missing: " + string.Join(", ", missing.Select(m => m.Name));
        return missing.Count == 0;
    }

    // A connected PC: the primary PC's /videos/info for Host, or Error (ImageShare's VideoUpdate, CannotReach...). Fetched when the tab or
    // the chip's popover opens, at start when connected, and when VideoSourceReady finds none for this host or one older than
    // PrimaryVideoMaxAge (the old one is used meanwhile); never per keystroke. A failed render on the primary marks it failed.
    private (string Host, ImageShare.VideoInfo? Info, string Error)? _primaryVideo;
    private DateTime _primaryVideoAt; // when _primaryVideo was set (UTC)
    internal TimeSpan PrimaryVideoMaxAge = TimeSpan.FromSeconds(60); // --video-smoke shortens it
    private Task? _primaryVideoFetch;
    internal string? _primaryUrlForSmoke; // --video-smoke: a loopback fake primary in place of ModelShare.ImagesUrl(ShareHost)
    private string PrimaryUrl => _primaryUrlForSmoke ?? ModelShare.ImagesUrl(_settings.ShareHost);
    private static string ShareKey => Environment.GetEnvironmentVariable(ModelShare.KeyEnv) ?? "";
    private ImageShare.VideoInfo? PrimaryVideoInfo => _primaryVideo is { } p && p.Host == _settings.ShareHost ? p.Info : null;

    internal Task RefreshPrimaryVideoAsync()
    {
        if (_settings.ShareHost.Length == 0)
            return Task.CompletedTask;
        if (_primaryVideoFetch is { IsCompleted: false } running) // one at a time; a finished one (even synchronously) is never reused
            return running;
        return _primaryVideoFetch = Fetch(_settings.ShareHost);
        async Task Fetch(string host)
        {
            try { _primaryVideo = (host, await ImageShare.FetchVideoInfoAsync(VideoHttp, PrimaryUrl, ShareKey, default), ""); }
            catch (Exception x) { _primaryVideo = (host, null, x.Message); } // shown where the reason is
            _primaryVideoAt = DateTime.UtcNow;
            RefreshVideoSetup();
            VideoSettingsChanged?.Invoke(); // the Quality lines' card
        }
    }

    // Disconnected: the old primary's card is dropped (a later connection asks afresh) and the tab and Quality lines redraw for this PC.
    internal void PrimaryVideoDisconnected()
    {
        _primaryVideo = null;
        RefreshVideoSetup();
        VideoSettingsChanged?.Invoke();
    }

    // Where videos render: the primary PC (connected) or this PC. "this"/"primary" count only while both can render (the tab's choice);
    // otherwise, and for "auto": this PC when it's ready, else the primary when it says ready.
    internal bool VideoOnPrimary => _settings.ShareHost.Length > 0
        && (VideoBothReady ? _settings.VideoGen.RenderOn == "primary" : !VideoReady(out _) && PrimaryVideoInfo is { Ready: true });

    // Both can render: the tab offers "Render on".
    internal bool VideoBothReady => _settings.ShareHost.Length > 0 && PrimaryVideoInfo is { Ready: true } && VideoReady(out _);

    // The chosen source's readiness (chats, the tab, the web app).
    internal bool VideoSourceReady(out string reason)
    {
        if (_settings.ShareHost.Length > 0 && (_primaryVideo?.Host != _settings.ShareHost || DateTime.UtcNow - _primaryVideoAt > PrimaryVideoMaxAge))
            _ = RefreshPrimaryVideoAsync(); // a new connection, or an old answer: asked again, the old one used meanwhile
        if (!VideoOnPrimary)
            return VideoReady(out reason);
        reason = _primaryVideo is not { } p || p.Host != _settings.ShareHost ? "Asking the primary PC…"
            : p.Info is { Ready: true } ? "" : p.Error.Length > 0 ? p.Error : "The primary PC: " + p.Info!.Reason;
        return reason.Length == 0;
    }

    // The card the VRAM estimate is against (GB, 0: unknown): the primary PC's while videos render there.
    private double VideoTotalGb() => VideoOnPrimary ? PrimaryVideoInfo?.TotalGb ?? 0
        : _gpuMemory is { IsCompletedSuccessfully: true, Result: long bytes and > 0 } ? bytes / (double)(1L << 30) : 0;

    private void KeepVideoWarm(ComfyServer srv)
    {
        _warmVideo = srv;
        if (_warmTimer is null)
        {
            _warmTimer = new System.Windows.Threading.DispatcherTimer();
            _warmTimer.Tick += async (_, _) => await EndWarmVideoAsync();
        }
        _warmTimer.Stop();
        _warmTimer.Interval = WarmFor;
        _warmTimer.Start();
        Log($"Video: ComfyUI stays open {WarmFor.TotalMinutes:0} minutes for the next video");
    }

    // The kept ComfyUI stops and what the run pushed off the GPU comes back, as at a run's end; restore false: the GPU's next user
    // (a picture, a chat model) takes it over, and the pushed-off models stay noted for its own restore. Nothing when none is kept.
    internal async Task EndWarmVideoAsync(bool restore = true)
    {
        if (_warmVideo is not { } srv)
            return;
        _warmVideo = null;
        _warmTimer?.Stop();
        var runner = _videoRunnerForSmoke?.Invoke() ?? new ComfyRunner(VideoHttp);
        try { await runner.ReleaseAsync(srv); }
        catch (Exception x) { Log($"Video: ComfyUI did not hand the GPU back: {x.Message}"); }
        Log("Video: ComfyUI closed");
        if (restore)
            try { await (_videoRestoreForSmoke?.Invoke(false) ?? RestoreAfterImageAsync(chat: false)); }
            catch (Exception x) { Log($"Video: the model it pushed off did not come back: {x.Message}"); }
        VideoChanged?.Invoke();
    }

    // Window closing: the run ends and our own ComfyUI stops now (Desktop's StopAsync does nothing), so it can't outlive the app.
    private void StopVideoServer()
    {
        _videoCts?.Cancel();
        _warmTimer?.Stop();
        if ((_videoServer ?? _warmVideo) is not { } srv)
            return;
        try { srv.StopAsync().Wait(TimeSpan.FromSeconds(5)); } // its task continues off the UI thread (ConfigureAwait(false))
        catch (Exception x) { Log($"Video: ComfyUI did not stop: {x.Message}"); }
    }

    // A turn on this PC's GPU (onThisGpu: a local, Strata or Basalt worker) waits while a video holds it; its model comes back with the
    // video's restore. A turn's own generate_video can't wait on this: it runs after the turn started.
    internal async Task WaitForVideoAsync(bool onThisGpu)
    {
        if (onThisGpu)
            await EndWarmVideoAsync();
        if (!onThisGpu || !_videoOnGpu)
            return;
        var (text, dot, shown) = (StatusText.Text, StatusDot.Fill, StatusPill.Visibility);
        SetStatus("Waiting for the video to finish…", "#F7C873");
        while (_videoOnGpu) // ponytail: the turn's Stop doesn't end this wait (no process yet); the video's Cancel does
            await Task.Delay(250);
        (StatusText.Text, StatusDot.Fill, StatusPill.Visibility) = (text, dot, shown);
    }

    private async Task RunVideosAsync()
    {
        using var cts = _videoCts = new CancellationTokenSource();
        try { await RunVideoSegmentAsync(cts.Token); }
        finally
        {
            _videoCts = null;
            if (_videoQueue.Count > 0) // the page's videos after a chat's, or queued after a Cancel took the rest: a new run
                _ = RunVideosAsync();
            VideoChanged?.Invoke();
        }
    }

    // A connected PC's run on the primary PC: no GPU freeing, no ComfyUI, no restore. Each job goes with its frame; the mp4 comes back into
    // VideoGen.VideosFolder with its sidecar, as a render here saves it. Cancel cancels the request; a failure ends every job left.
    private async Task RunVideosOnPrimaryAsync(CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        var (url, key, host) = (PrimaryUrl, ShareKey, _settings.ShareHost);
        var shown = new Progress<ImageShare.ProgressLine>(p => { if (VideoBusy) SetVideoState(p.Progress * 100, "Primary PC: " + p.Status); }); // posts to the UI thread
        try
        {
            var template = VideoGen.LoadTemplate();
            while (_videoQueue.Count > 0 && _videoQueue[0].OutFolder is null) // another PC's video renders here (RunVideoSegmentAsync), never onward
            {
                var next = _videoQueue[0];
                var job = UnsplitForAnotherPc(next.Job);
                var frame = job.FirstFrame is { Length: > 0 } f ? f : null;
                SetVideoState(0, "Primary PC: Queued…");
                var sentAt = Stopwatch.GetTimestamp(); // its time here: sent to the primary PC until saved on this one (GenTime)
                var made = await ImageShare.GenerateVideoAsync(http, url, key, new(job.Prompt, job.Negative, job.Seconds, job.Fps, job.Seed, job.Aspect, job.Megapixels,
                    frame is null ? null : Convert.ToBase64String(await Task.Run(() => FirstFrameJpeg(frame), ct)), frame is null ? null : "first-frame.jpg",
                    _settings.VideoGen.SplitShots, _settings.VideoGen.ReplanShots, _settings.VideoGen.UsePlanner), ct, shown); // the primary plans the shots
                var bytes = Convert.FromBase64String(made.Video);
                var mp4 = await ComfyRunner.SaveAsync(VideoGen.FillWorkflow(template, job with { Seed = made.Seed }, null, "video/yl-video"), frame, VideoGen.VideosFolder,
                    (target, c) => target.WriteAsync(bytes, c).AsTask(), CancellationToken.None); // the video is here: a Cancel now keeps it whole
                GenTime.Stamp(mp4, Stopwatch.GetElapsedTime(sentAt));
                _videoQueue.RemoveAt(0);
                next.Done.TrySetResult(mp4);
                if (!next.ForChat)
                    ShowNewVideo(mp4);
                SetVideoState(100, "Done");
            }
        }
        catch (Exception x)
        {
            var cancelled = ct.IsCancellationRequested;
            var error = new ComfyException(cancelled ? "The video was cancelled." : x.Message);
            List<QueuedVideo> failed = [.. _videoQueue];
            _videoQueue.Clear();
            SetVideoState(0, cancelled ? "Cancelled" : "Failed: " + error.Message);
            if (!cancelled)
            {
                VideoError = error.Message; // the web app's red card
                Log($"Video generation on the primary PC failed: {error.Message}");
                await RefreshPrimaryVideoAsync(); // asked again: a primary that is down is marked so (chats lose generate_video until it answers),
                                                  // one that failed only this video (a shot plan, ComfyUI) stays where videos render
            }
            foreach (var video in failed)
                video.Done.TrySetException(error);
        }
    }

    // The first frame as the primary PC gets it: a JPEG at most 2048 px long (never upscaled), well inside its body cap and read timeout;
    // its workflow rescales to the megapixels anyway.
    internal static byte[] FirstFrameJpeg(string file)
    {
        var frame = System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(File.ReadAllBytes(file)), System.Windows.Media.Imaging.BitmapCreateOptions.None,
            System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        var scale = Math.Min(1, 2048.0 / Math.Max(frame.PixelWidth, frame.PixelHeight));
        var encoder = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 92 };
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(scale < 1
            ? new System.Windows.Media.Imaging.TransformedBitmap(frame, new System.Windows.Media.ScaleTransform(scale, scale)) : frame));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    // Every job whose other PC hung up (QueuedVideo.Gone) leaves the queue; true: none is left.
    private bool DropGoneVideos()
    {
        foreach (var gone in _videoQueue.Where(v => v.Gone.IsCancellationRequested).ToList())
        {
            _videoQueue.Remove(gone);
            gone.Done.TrySetException(new ComfyException("The other PC hung up."));
        }
        return _videoQueue.Count == 0;
    }

    private async Task<ComfyServer> StartVideoServerAsync(ComfyRunner runner, VideoEngine engine, CancellationToken ct)
    {
        SetVideoState(0, "Starting ComfyUI server…");
        var start = Stopwatch.GetTimestamp();
        var srv = _videoServer = await runner.StartAsync(engine, _settings.VideoGen, VideoGen.DesktopPort(AppDataFolder), ct, started: s => _videoServer = s);
        Log($"Video time: ComfyUI {(srv.Ours ? "started" : "answered (Comfy Desktop's)")} in {VideoTook(start)}");
        return srv;
    }

    // One render on the run's ComfyUI. Ours can crash (seen: an access violation while loading a model, on a PC with bad RAM): it is started again and the
    // render tried once more, so a film's story and pictures aren't lost to it.
    private async Task<string> RenderAsync(ComfyRunner runner, Func<ComfyServer, Task<string>> render, CancellationToken ct)
    {
        var srv = _videoServer!;
        try { return await render(srv); }
        catch (ComfyGoneException x) when (srv.Ours && !ct.IsCancellationRequested && CurrentVideoEngine() is not null)
        {
            Log($"Video: {x.Message} Starting it again for one more try (its last words are in {ComfyRunner.LogPath})");
            await srv.StopAsync();
            return await render(await StartVideoServerAsync(runner, CurrentVideoEngine()!, ct));
        }
    }

    private async Task RunVideoSegmentAsync(CancellationToken ct)
    {
        if (VideoOnPrimary && _videoQueue[0].OutFolder is null)
        {
            await RunVideosOnPrimaryAsync(ct);
            return;
        }
        var runner = _videoRunnerForSmoke?.Invoke() ?? new ComfyRunner(VideoHttp);
        var (freed, forChat) = (false, false);
        ComfyServer? srv = null;
        var saved = new List<(QueuedVideo Video, string Mp4)>(); // chats': completed after the restore
        List<QueuedVideo> failed = [];
        ComfyException? error = null;
        try
        {
            while (ImageBusy || _planning) // a picture or a shots plan first; each waits in turn while this run holds the GPU, so the check and the take stay on this thread
            {
                SetVideoState(0, _planning ? "Waiting for the shots plan…" : "Waiting for the picture to finish…");
                await Task.Delay(250, ct);
            }
            if (DropGoneVideos())
                return; // nobody left to render for: the GPU stays as it is
            _videoOnGpu = freed = true;
            var jobStart = Stopwatch.GetTimestamp(); // the first job's time includes the GPU freed and ComfyUI started (GenTime)
            var warm = _warmVideo; // taken before the freeing below, which would end it
            (_warmVideo, srv) = (null, null);
            _warmTimer?.Stop();
            SetVideoState(0, "Freeing the GPU…");
            await FreeGpuForImageAsync(new ImageSettings(), ct, forChat: _videoQueue.Any(v => v.ForChat));
            await PushOffGpuAsync("a video");
            StopImageServer();
            Log($"Video time: GPU freed in {VideoTook(jobStart)}");
            var engine = CurrentVideoEngine() ?? throw new ComfyException("ComfyUI isn't installed: set it up on the Video Generation tab.");
            if (DropGoneVideos())
                return; // no ComfyUI started for nobody; the restore still runs
            if (warm is not null && await runner.AnswersAsync(warm.BaseUrl, ct))
            {
                srv = _videoServer = warm;
                Log("Video time: ComfyUI was still open");
            }
            else
            {
                if (warm is not null)
                    await warm.StopAsync(); // it stopped answering: gone, or stuck
                srv = await StartVideoServerAsync(runner, engine, ct);
            }
            var template = VideoGen.LoadTemplate();
            while (_videoQueue.Count > 0)
            {
                var next = _videoQueue[0];
                forChat |= next.Waited;
                var frame = next.Job.FirstFrame is { Length: > 0 } f ? f : null;
                SetVideoState(0, "Queued…");
                string mp4;
                using (var one = CancellationTokenSource.CreateLinkedTokenSource(ct, next.Gone))
                    try
                    {
                        var job = next.Job; // another PC's job too: planned here (GenerateVideoForShareAsync)
                        if (job.Shots is { Count: > 1 })
                            mp4 = await RenderShotsAsync(runner, template, next, one.Token);
                        else if (job.Parts is { Count: > 1 })
                            mp4 = await RenderPartsAsync(runner, template, next, one.Token);
                        else
                        {
                            var size = ""; // a storyboard in one pass: its size, in the status line
                            if (job.Scene is { } scene)
                            {
                                var (w, h) = await SceneSizeAsync(scene.Pictures[0].Path, job.Megapixels, job.Seconds);
                                (job, size, frame) = (job with { Scene = scene with { Width = w, Height = h } }, $" · {w}×{h}", null);
                            }
                            mp4 = await RenderAsync(runner, now => runner.RenderAsync(now, VideoGen.FillWorkflow(template, job with { Model = _settings.VideoGen.Model, Encoder = _settings.VideoGen.TextEncoder, Mode = _settings.VideoGen.Mode, FrameStrength = _settings.VideoGen.FrameStrength, Compression = _settings.VideoGen.Compression }, frame is null ? null : Path.GetFileName(frame), "video/yl-video"),
                                next.Job.FirstFrame is { Length: > 0 } start ? start : null, next.OutFolder ?? VideoGen.VideosFolder, new Progress<(double Fraction, string Step)>(p => SetVideoState(p.Fraction * 100, p.Step + size)), one.Token,
                                removeCopies: next.OutFolder is not null, log: line => Dispatcher.BeginInvoke(() => Log(line)), pictures: job.Scene?.Pictures.Select(p => p.Path).ToList()), one.Token);
                            if (job.Sent.Length > 0) // the sidecar keeps the prompt as typed (the gallery, a reused plan) and H3's rewrite beside it
                                StampSent(mp4, job);
                            if (next.OutFolder is null && _settings.VideoGen.OnTwos) // this PC's video: another PC's job keeps its own timing
                                await RetimeOnTwosAsync(mp4, job.Fps, one.Token);
                        }
                        await LevelSoundAsync(mp4, one.Token);
                        if (next.OutFolder is null && _settings.VideoGen.Upscale) // this PC's video, one shot or joined
                            await UpscaleVideoAsync(mp4, one.Token);
                    }
                    catch (Exception) when (next.Gone.IsCancellationRequested && !ct.IsCancellationRequested) // the other PC hung up: only its job ends
                    {
                        _videoQueue.RemoveAt(0);
                        next.Done.TrySetException(new ComfyException("The other PC hung up."));
                        try { await runner.InterruptAsync(srv); }
                        catch (Exception y) { Log($"Video: ComfyUI's interrupt failed: {y.Message}"); }
                        continue;
                    }
                _videoQueue.RemoveAt(0);
                Log($"Video time: {Path.GetFileName(mp4)} made in {VideoTook(jobStart)} in all");
                if (next.OutFolder is null)
                    GenTime.Stamp(mp4, Stopwatch.GetElapsedTime(jobStart));
                jobStart = Stopwatch.GetTimestamp();
                if (next.Waited)
                    saved.Add((next, mp4));
                else
                {
                    next.Done.TrySetResult(mp4);
                    if (next.OutFolder is null)
                        ShowNewVideo(mp4);
                }
                SetVideoState(100, "Done");
                if (saved.Count > 0 && _videoQueue.Count > 0 && !_videoQueue[0].Waited)
                    break; // a chat's video is saved: its model comes back now, the page's videos go on in a new run
            }
        }
        catch (Exception x)
        {
            var cancelled = ct.IsCancellationRequested;
            error = cancelled ? new ComfyException("The video was cancelled.") : x as ComfyException ?? new ComfyException(x.Message);
            failed.AddRange(_videoQueue);
            _videoQueue.Clear();
            forChat |= failed.Any(v => v.Waited);
            SetVideoState(0, cancelled ? "Cancelled" : "Failed: " + error.Message);
            if (!cancelled)
            {
                if (failed.Any(v => v.OutFolder is null)) // this PC's own: another PC's failure shows there
                    VideoError = error.Message;
                Log($"Video generation failed: {error.Message}");
            }
            if (cancelled && srv is not null)
                try { await runner.InterruptAsync(srv); } // Desktop's server goes on rendering otherwise
                catch (Exception y) { Log($"Video: ComfyUI's interrupt failed: {y.Message}"); }
        }
        finally
        {
            srv = _videoServer ?? srv; // started again after a crash (RenderAsync)
            var keep = srv is { Ours: true } && error is null && !forChat && WarmFor > TimeSpan.Zero; // a chat's model comes back now
            if (keep)
                KeepVideoWarm(srv!);
            else if (srv is not null)
                try { await runner.ReleaseAsync(srv); }
                catch (Exception x) { Log($"Video: ComfyUI did not hand the GPU back: {x.Message}"); } // the restore still runs
            _videoServer = null;
            if (freed && !keep)
                try { await (_videoRestoreForSmoke?.Invoke(forChat) ?? RestoreAfterImageAsync(chat: forChat)); }
                catch (Exception x) { Log($"Video: the model it pushed off did not come back: {x.Message}"); }
            _videoOnGpu = false;
            foreach (var (video, mp4) in saved)
                video.Done.TrySetResult(mp4);
            foreach (var video in failed)
                video.Done.TrySetException(error!);
            VideoChanged?.Invoke();
        }
    }

    // The chat model's generate_video (the request's video_gen): a chat job in the queue, which completes once the chat's model is
    // back on the GPU. The turn's reply (shown, parked or not, so a chat switch can't lose it) shows the video now and keeps its ChatResult line (saved with the reply, so a
    // reopened chat plays it again: Markdown's video line). Meanwhile its card (ShowPendingVideo) shows the step and percent, which
    // the player replaces; a failure removes it. Every outcome answers ("ERROR: …"), as the engine waits without a timeout; nothing
    // may escape this async void-like handler.
    private async Task AnswerVideoAsync(JsonElement ev, Process? asker)
    {
        string result, video = "";
        var reply = asker is not null && asker == _chatProcess ? _reply : null;
        Task<string>? mine = null;
        PendingCard? card = null;
        void Progress()
        {
            var (percent, step) = _videoQueue.Skip(1).Any(v => v.Done.Task == mine) ? (0.0, "Waiting for the video ahead…") : VideoState; // the queue's state is the running job's
            if (card is { } c)
            {
                PendingCardStep(c, step, percent > 0 ? percent / 100 : null);
                WebCardProgress(c.Step.Text, percent > 0 ? percent / 100 : null, video: true);
            }
            if (_reply == reply && reply is not null)
                SetChatStatus(percent > 0 ? $"Making a video… {step} · {percent:0}%" : $"Making a video… {step}");
        }
        if (!await WaitAloneAsync(asker, "video"))
        {
            ToTurn(asker, JsonSerializer.Serialize(new { id = Str(ev, "id"), result = "ERROR: the reply ended", video }));
            return;
        }
        try
        {
            var seed = ev.TryGetProperty("seed", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var n) ? n : -1;
            var seconds = ev.TryGetProperty("seconds", out var sec) && sec.ValueKind == JsonValueKind.Number && sec.TryGetInt32(out var sn) ? sn : _settings.VideoGen.Seconds;
            var (image, aspect) = (Str(ev, "image"), Str(ev, "aspect"));
            var shots = ReadShots(ev);
            seconds = shots is null ? Math.Min(seconds, ChatsFilm ? VideoGen.MaxSplitSeconds : VideoGen.MaxSeconds) : Math.Min(shots.Sum(x => x.Seconds), VideoGen.MaxSplitSeconds);
            var job = new VideoJob(Str(ev, "prompt"), Str(ev, "negative"), image.Length > 0 ? image : null, seconds, _settings.VideoGen.Fps, seed, aspect.Length > 0 ? aspect : "16:9", _settings.VideoGen.Megapixels,
                Shots: shots);
            if (reply is not null)
            {
                DetachAnswer(reply); // text that streamed before the call stays above the card and the video
                card = ShowPendingVideo(reply, job.Aspect, job.FirstFrame);
            }
            mine = shots is null && ChatsFilm && job.Seconds >= VideoGen.SplitNeverUnder ? EnqueuePlannedVideoAsync(job, forChat: true) : EnqueueVideo(job, forChat: true);
            VideoChanged += Progress;
            Progress();
            try { video = await mine; }
            finally { VideoChanged -= Progress; }
            Use(TurnOf(asker) ?? _cur);
            result = VideoGen.ChatResult(job, 0, 0, video); // ponytail: 0x0, the sidecar has no size; read the mp4's header if the model needs it
            if (reply is not null)
            {
                reply.Earlier.Add(result);
                var at = card is { } c ? reply.Content.Children.IndexOf(c.Root) : -1;
                reply.Content.Children.Insert(at >= 0 ? at : reply.Content.Children.Count, Markdown.VideoElement(video)); // in the card's place
                EndWebVideo(video); // the phone's player in its card's place too
            }
        }
        catch (Exception x) // a ComfyException (failed, cancelled, taken out of the queue) or anything else: the engine must hear back
        {
            Log($"Video generation for the chat failed: {x.Message}");
            result = "ERROR: " + x.Message;
        }
        finally
        {
            if (card is { } c)
            {
                RemovePendingCard(c);
                EndWebVideo(null);
            }
        }
        ToTurn(asker, JsonSerializer.Serialize(new { id = Str(ev, "id"), result, video }));
    }

    // A render phase's time for the log's "Video time:" lines (GenTime.Text: 42s, 3m 05s)
    private static string VideoTook(long since) => GenTime.Text(Stopwatch.GetElapsedTime(since).TotalSeconds);

    private static void StampSent(string mp4, VideoJob job)
    {
        var side = Path.ChangeExtension(mp4, ".json");
        try
        {
            var o = JsonNode.Parse(File.ReadAllText(side))!.AsObject();
            (o["prompt"], o["sent"]) = (job.Prompt, job.Sent);
            File.WriteAllText(side, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { } // the video stands without it
    }
}
