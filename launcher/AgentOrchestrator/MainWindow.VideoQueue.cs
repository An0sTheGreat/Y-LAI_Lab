using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace AgentOrchestrator;

// A video waiting or rendering. Done: the saved mp4, or a ComfyException (a failure, Cancel, taken out of the queue). OutFolder: another
// PC's video (MainWindow.Share.cs), saved there and kept out of the gallery (null: VideoGen.VideosFolder); Gone cancels that job alone.
internal sealed record QueuedVideo(VideoJob Job, bool ForChat, TaskCompletionSource<string> Done, string? OutFolder = null, CancellationToken Gone = default);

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
    internal Func<ComfyRunner>? _videoRunnerForSmoke; // --video-smoke: a runner pointed at FakeComfy
    internal Func<bool, Task>? _videoRestoreForSmoke; // --video-smoke: a spy in place of RestoreAfterImageAsync(chat)
    private static readonly HttpClient VideoHttp = new() { Timeout = TimeSpan.FromSeconds(60) }; // each API call; a render polls, so it never waits this long

    internal event Action? VideoChanged;
    internal bool VideoBusy => _videoCts is not null || _videoQueue.Count > 0; // until the run has handed the GPU back and restored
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

    internal void CancelVideos() => _videoCts?.Cancel();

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
        var missing = VideoGen.MissingModels(VideoGen.ModelRoots(engine, _settings.VideoGen.ModelsFolder));
        reason = missing.Count == 0 ? "" : $"{missing.Count} model file{(missing.Count == 1 ? " is" : "s are")} missing: " + string.Join(", ", missing.Select(m => m.Name));
        return missing.Count == 0;
    }

    // Window closing: the run ends and our own ComfyUI stops now (Desktop's StopAsync does nothing), so it can't outlive the app.
    private void StopVideoServer()
    {
        _videoCts?.Cancel();
        if (_videoServer is not { } srv)
            return;
        try { srv.StopAsync().Wait(TimeSpan.FromSeconds(5)); } // its task continues off the UI thread (ConfigureAwait(false))
        catch (Exception x) { Log($"Video: ComfyUI did not stop: {x.Message}"); }
    }

    // A turn on this PC's GPU (onThisGpu: a local, Strata or Basalt worker) waits while a video holds it; its model comes back with the
    // video's restore. A turn's own generate_video can't wait on this: it runs after the turn started.
    internal async Task WaitForVideoAsync(bool onThisGpu)
    {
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

    private async Task RunVideoSegmentAsync(CancellationToken ct)
    {
        var runner = _videoRunnerForSmoke?.Invoke() ?? new ComfyRunner(VideoHttp);
        var (freed, forChat) = (false, false);
        ComfyServer? srv = null;
        var saved = new List<(QueuedVideo Video, string Mp4)>(); // chats': completed after the restore
        List<QueuedVideo> failed = [];
        ComfyException? error = null;
        try
        {
            while (ImageBusy) // a picture first; it waits in turn while this run holds the GPU, so the check and the take stay on this thread
            {
                SetVideoState(0, "Waiting for the picture to finish…");
                await Task.Delay(250, ct);
            }
            _videoOnGpu = freed = true;
            SetVideoState(0, "Freeing the GPU…");
            await FreeGpuForImageAsync(new ImageSettings(), ct);
            await PushOffGpuAsync("a video");
            StopImageServer();
            var engine = CurrentVideoEngine() ?? throw new ComfyException("ComfyUI isn't installed: set it up on the Video Generation tab.");
            SetVideoState(0, "Starting ComfyUI server…");
            srv = _videoServer = await runner.StartAsync(engine, _settings.VideoGen, VideoGen.DesktopPort(AppDataFolder), ct, started: s => _videoServer = s);
            var template = VideoGen.LoadTemplate();
            while (_videoQueue.Count > 0)
            {
                var next = _videoQueue[0];
                forChat |= next.ForChat;
                var frame = next.Job.FirstFrame is { Length: > 0 } f ? f : null;
                SetVideoState(0, "Queued…");
                string mp4;
                using (var one = CancellationTokenSource.CreateLinkedTokenSource(ct, next.Gone))
                    try
                    {
                        mp4 = await runner.RenderAsync(srv, VideoGen.FillWorkflow(template, next.Job, frame is null ? null : Path.GetFileName(frame), "video/yl-video"),
                            frame, next.OutFolder ?? VideoGen.VideosFolder, new Progress<(double Fraction, string Step)>(p => SetVideoState(p.Fraction * 100, p.Step)), one.Token);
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
                if (next.ForChat)
                    saved.Add((next, mp4));
                else
                {
                    next.Done.TrySetResult(mp4);
                    if (next.OutFolder is null)
                        ShowNewVideo(mp4);
                }
                SetVideoState(100, "Done");
                if (saved.Count > 0 && _videoQueue.Count > 0 && !_videoQueue[0].ForChat)
                    break; // a chat's video is saved: its model comes back now, the page's videos go on in a new run
            }
        }
        catch (Exception x)
        {
            var cancelled = ct.IsCancellationRequested;
            error = cancelled ? new ComfyException("The video was cancelled.") : x as ComfyException ?? new ComfyException(x.Message);
            failed.AddRange(_videoQueue);
            _videoQueue.Clear();
            forChat |= failed.Any(v => v.ForChat);
            SetVideoState(0, cancelled ? "Cancelled" : "Failed: " + error.Message);
            if (!cancelled)
                Log($"Video generation failed: {error.Message}");
            if (cancelled && srv is not null)
                try { await runner.InterruptAsync(srv); } // Desktop's server goes on rendering otherwise
                catch (Exception y) { Log($"Video: ComfyUI's interrupt failed: {y.Message}"); }
        }
        finally
        {
            if (srv is not null)
                try { await runner.ReleaseAsync(srv); }
                catch (Exception x) { Log($"Video: ComfyUI did not hand the GPU back: {x.Message}"); } // the restore still runs
            _videoServer = null;
            if (freed)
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
        try
        {
            var seed = ev.TryGetProperty("seed", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt64(out var n) ? n : -1;
            var seconds = ev.TryGetProperty("seconds", out var sec) && sec.ValueKind == JsonValueKind.Number && sec.TryGetInt32(out var sn) ? sn : _settings.VideoGen.Seconds;
            var (image, aspect) = (Str(ev, "image"), Str(ev, "aspect"));
            var job = new VideoJob(Str(ev, "prompt"), Str(ev, "negative"), image.Length > 0 ? image : null, seconds, _settings.VideoGen.Fps, seed, aspect.Length > 0 ? aspect : "16:9", _settings.VideoGen.Megapixels);
            if (reply is not null)
            {
                DetachAnswer(reply); // text that streamed before the call stays above the card and the video
                card = ShowPendingVideo(reply, job.Aspect, job.FirstFrame);
            }
            mine = EnqueueVideo(job, forChat: true);
            VideoChanged += Progress;
            Progress();
            try { video = await mine; }
            finally { VideoChanged -= Progress; }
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
}
