using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// Video shots (Video Generation's "Split long videos into shots"): a job's shots render one after another on the run's ComfyUI,
// each starting from the last frame of the one before, with one seed; engine\video_join.py (run with the video engine's own
// Python, which has PyAV) joins them into one video. The joined video is saved as a one-shot video is; its shots and their
// prompts go in a "<video>-shots" folder beside it. A Cancel or a failed join leaves the shots in their working folder.
public partial class MainWindow
{
    internal Func<string, int, IReadOnlyList<string>, CancellationToken, Task>? _videoJoinForSmoke; // --video-smoke: a join without PyAV

    private async Task<string> RenderShotsAsync(ComfyRunner runner, ComfyServer srv, JsonObject template, QueuedVideo next, CancellationToken ct)
    {
        var job = next.Job;
        var shots = job.Shots!;
        var seed = job.Seed >= 0 ? job.Seed : Random.Shared.NextInt64(1L << 48); // one look for every shot
        var s = _settings.VideoGen;
        var work = Path.Combine(VideoGen.VideosFolder, "shots-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(work);
        var files = new List<string>();
        var frame = job.FirstFrame is { Length: > 0 } f ? f : null;
        for (var k = 0; k < shots.Count; k++)
        {
            var (shot, n, last) = (shots[k], k, k == shots.Count - 1);
            var one = job with { Prompt = shot.Prompt, Seconds = shot.Seconds, Seed = seed, FirstFrame = frame, Shots = null,
                Model = s.Model, FrameStrength = s.FrameStrength, Compression = s.Compression };
            var still = last ? null : Path.Combine(work, $"shot{k + 1}-last.png");
            SetVideoState((double)n / shots.Count * 100, $"Shot {n + 1} of {shots.Count} · Queued…");
            var made = await runner.RenderAsync(srv, VideoGen.FillWorkflow(template, one, frame is null ? null : Path.GetFileName(frame), "video/yl-shot", lastFrame: !last),
                frame, work, new Progress<(double Fraction, string Step)>(p => SetVideoState((n + p.Fraction) / shots.Count * 100, $"Shot {n + 1} of {shots.Count} · {p.Step}")), ct,
                log: line => Dispatcher.BeginInvoke(() => Log(line)), lastFrameTo: still);
            var named = Path.Combine(work, $"shot{k + 1}.mp4"); // every shot has the same seed: SaveAsync's names would collide
            File.Move(made, named);
            File.Move(Path.ChangeExtension(made, ".json"), Path.ChangeExtension(named, ".json"));
            files.Add(named);
            frame = still;
        }

        SetVideoState(99, "Joining the shots…");
        var joined = Path.Combine(work, "joined.mp4");
        try { await JoinShotsAsync(joined, job.Fps, files, ct); }
        catch (Exception x) when (x is not OperationCanceledException and not ComfyException) { throw new ComfyException("Couldn't join the shots: " + x.Message); }
        var whole = job with { Seed = seed, Shots = null };
        var mp4 = await ComfyRunner.SaveAsync(VideoGen.FillWorkflow(template, whole, null, "video/yl-video"), job.FirstFrame, VideoGen.VideosFolder,
            async (target, c) => { await using var from = File.OpenRead(joined); await from.CopyToAsync(target, c); }, CancellationToken.None, // joined: a Cancel now keeps it whole
            new JsonObject { ["seconds"] = job.Seconds });
        var name = Path.GetFileNameWithoutExtension(mp4);
        var sidecar = Path.ChangeExtension(mp4, ".json");
        var side = JsonNode.Parse(File.ReadAllText(sidecar))!.AsObject();
        side["shots"] = name + "-shots/shots.json";
        File.WriteAllText(sidecar, side.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        File.Delete(joined);
        File.WriteAllText(Path.Combine(work, "shots.json"), new JsonArray([.. shots.Select(x => new JsonObject { ["seconds"] = x.Seconds, ["prompt"] = x.Prompt })])
            .ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Directory.Move(work, Path.Combine(VideoGen.VideosFolder, name + "-shots"));
        return mp4;
    }

    // engine\video_join.py <out> <fps> <shots…> with the video engine's Python, hidden; a Cancel kills it.
    private async Task JoinShotsAsync(string output, int fps, IReadOnlyList<string> shots, CancellationToken ct)
    {
        if (_videoJoinForSmoke is { } fake)
        {
            await fake(output, fps, shots, ct);
            return;
        }
        var engine = CurrentVideoEngine() ?? throw new ComfyException("ComfyUI isn't installed: set it up on the Video Generation tab.");
        var script = LauncherLogic.EngineFile(LauncherLogic.FindWorkflowRoot() ?? throw new ComfyException("The app's engine folder wasn't found."), "video_join.py");
        var psi = new ProcessStartInfo(engine.Python) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in new[] { script, output, fps.ToString() }.Concat(shots))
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
