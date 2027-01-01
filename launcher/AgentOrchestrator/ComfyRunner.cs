using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// A ComfyUI to render on. Ours: the app started it (StopAsync kills its process tree); otherwise Comfy Desktop's (StopAsync does nothing).
// InputDir/OutputDir: its --input-directory and --output-directory (null: not known), where RenderAsync's removeCopies deletes its files.
internal sealed record ComfyServer(string BaseUrl, bool Ours, Func<Task> StopAsync, string? InputDir = null, string? OutputDir = null);

internal class ComfyException(string message) : Exception(message);
internal sealed class ComfyGoneException(string message) : ComfyException("ComfyUI stopped answering: " + message); // it crashed, or was stopped

// The ComfyUI client: Desktop's server when it answers, else a hidden one of our own on a free port; a render goes upload → prompt →
// history → view. The video queue (MainWindow.VideoQueue.cs) drives it, one GPU job at a time.
internal sealed class ComfyRunner(HttpClient http)
{
    internal static TimeSpan? DelayOverride; // tests: a shorter VideoGen.ShutdownDelay
    internal Func<VideoEngine, VideoGenSettings, int, Action<ComfyServer>?, CancellationToken, Task<ComfyServer>>? StartOverride { get; set; } // smokes: a start that fails or is held

    // Every ComfyUI we start joins this job, which lives as long as the app: when the app exits or crashes, Windows kills it and its children.
    private static readonly KillOnCloseJob Job = new();

    // Our own server's folders and model-paths YAML.
    public static string RunFolder => RunFolderOverride ?? Path.Combine(VideoGen.EngineRoot, "run");
    public static string LogPath => Path.Combine(RunFolder, "comfyui.log"); // the last server this app started, its output with times
    internal static string? RunFolderOverride; // tests: a temp folder

    public async Task<ComfyServer?> DesktopServingAsync(int port, CancellationToken ct)
    {
        var url = $"http://127.0.0.1:{port}";
        var (input, output) = VideoGen.DesktopFolders(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        return await AnswersAsync(url, ct).ConfigureAwait(false) ? new ComfyServer(url, false, () => Task.CompletedTask, input, output) : null;
    }

    // GET /system_stats answers within 2 s.
    internal async Task<bool> AnswersAsync(string url, CancellationToken ct)
    {
        using var within = CancellationTokenSource.CreateLinkedTokenSource(ct);
        within.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var r = await http.GetAsync(url + "/system_stats", within.Token).ConfigureAwait(false);
            return r.IsSuccessStatusCode;
        }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    // Desktop's server when it answers on desktopPort (checked on every start, so two ComfyUIs never run), else e.Python main.py on a
    // free port, hidden, waited on up to 180 s. A process that exits first, or a timeout, throws with its last 20 output lines.
    // started: our server as soon as its process runs, before it answers, so the window closing can stop one still starting.
    public async Task<ComfyServer> StartAsync(VideoEngine e, VideoGenSettings s, int desktopPort, CancellationToken ct, Action<ComfyServer>? started = null)
    {
        if (StartOverride is not null)
            return await StartOverride(e, s, desktopPort, started, ct).ConfigureAwait(false);
        if (await DesktopServingAsync(desktopPort, ct).ConfigureAwait(false) is { } desktop)
            return desktop;

        var input = Path.Combine(RunFolder, "input");
        var output = Path.Combine(RunFolder, "output");
        // our own ComfyUI's working copies (results are in the gallery already): emptied outright, not via the Recycle Bin,
        // which every server start would otherwise fill with scratch files; one in use is left
        foreach (var dir in new[] { input, output })
            if (Directory.Exists(dir))
                foreach (var entry in Directory.EnumerateFileSystemEntries(dir).ToList())
                    try { if (Directory.Exists(entry)) Directory.Delete(entry, true); else File.Delete(entry); }
                    catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        var yaml = e.ModelPathsYaml;
        if (yaml is null)
        {
            yaml = Path.Combine(RunFolder, "model-paths.yaml");
            var models = s.ModelsFolder.Length > 0 ? s.ModelsFolder : Path.Combine(Path.GetDirectoryName(e.MainPy)!, "models");
            File.WriteAllText(yaml, VideoGen.ModelPathsYaml(models));
        }
        var port = FakeComfy.FreePort();
        var psi = new ProcessStartInfo(e.Python)
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(e.MainPy)!,
        };
        foreach (var a in VideoGen.ServerArgs(e, s.StartupArgs, port, input, output, yaml))
            psi.ArgumentList.Add(a);
        var lines = new Queue<string>();
        StreamWriter? log = null; // the server's whole output, for reading its step speeds and model loads afterwards
        try { log = new StreamWriter(LogPath, false) { AutoFlush = true }; }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        void Line(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            lock (lines)
            {
                log?.WriteLine($"{DateTime.Now:HH:mm:ss}  {text}");
                lines.Enqueue(text);
                if (lines.Count > 20)
                    lines.Dequeue();
            }
        }
        string Tail()
        {
            lock (lines)
                return string.Join("\n", lines);
        }
        var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, a) => Line(a.Data); // read for the server's whole life, or a full pipe would stall it
        p.ErrorDataReceived += (_, a) => Line(a.Data);
        try { p.Start(); }
        catch (System.ComponentModel.Win32Exception x)
        {
            p.Dispose();
            throw new ComfyException($"Couldn't start ComfyUI ({e.Python}): {x.Message}");
        }
        Job.Assign(p); // ponytail: best effort; a refused job leaves the Kill below as the only stop
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        var stop = new Lazy<Task>(async () => // once, however many callers (release, window closing)
        {
            try { p.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { } // already exited
            await p.WaitForExitAsync().ConfigureAwait(false);
            p.Dispose();
            lock (lines)
                log?.Dispose();
            log = null;
        });
        var srv = new ComfyServer($"http://127.0.0.1:{port}", true, () => stop.Value, input, output);
        started?.Invoke(srv);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(180);
            while (true)
            {
                if (p.HasExited)
                {
                    p.WaitForExit(); // flush the output handlers
                    throw new ComfyException("ComfyUI stopped while starting. Its last output:\n" + Tail());
                }
                if (await AnswersAsync(srv.BaseUrl, ct).ConfigureAwait(false))
                    return srv;
                if (DateTime.UtcNow > deadline)
                    throw new ComfyException("ComfyUI didn't start within 3 minutes. Its last output:\n" + Tail());
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            await srv.StopAsync().ConfigureAwait(false);
            throw;
        }
    }

    // One job: uploads the first frame into node 395 (ComfyUI may rename it), queues the prompt, follows /ws for the step and its
    // fraction (StepOf), polls the history once a second, then saves <outFolder>\<yyyyMMdd-HHmmss>-<seed>.mp4 and a .json sidecar of
    // the job. Returns the mp4. removeCopies (another PC's video): ComfyUI's own output file and the uploaded frame are deleted after,
    // whatever the outcome; a folder not known is logged (log) and the copy stays.
    public async Task<string> RenderAsync(ComfyServer srv, JsonObject workflow, string? firstFrame, string outFolder, IProgress<(double Fraction, string Step)> progress, CancellationToken ct,
        bool removeCopies = false, Action<string>? log = null, string? lastFrameTo = null, string? reference = null, string? overlapVideo = null, IReadOnlyList<string>? pictures = null)
    {
        workflow = (JsonObject)workflow.DeepClone();
        var clientId = Guid.NewGuid().ToString("N");
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task? watch = null;
        JsonNode? uploaded = null, file = null, still = null, referenced = null, overlapped = null;
        var placed = new List<JsonNode>();
        async Task<JsonNode> Upload(string path, string node, string what, string input = "image") // into ComfyUI's input folder, its name into node's input
        {
            using var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false)), "image", Path.GetFileName(path));
            using var up = await http.PostAsync(srv.BaseUrl + "/upload/image", form, ct).ConfigureAwait(false);
            var done = JsonNode.Parse(await Ok(up, "upload " + what, ct).ConfigureAwait(false))!;
            var name = (string)done["name"]!;
            workflow[node]!["inputs"]![input] = done["subfolder"]?.GetValue<string>() is { Length: > 0 } sub ? sub + "/" + name : name;
            return done;
        }
        try
        {
            if (firstFrame is not null && workflow.ContainsKey("395")) // a scene's is among its pictures
                uploaded = await Upload(firstFrame, "395", "the first frame").ConfigureAwait(false);
            for (var i = 0; i < pictures?.Count; i++) // a storyboard in one pass (VideoJob.Scene)
                placed.Add(await Upload(pictures[i], $"h3:pic{i}", "a picture of the storyboard").ConfigureAwait(false));
            if (reference is not null && workflow.ContainsKey("h3:ref")) // H3's split shots: the first frame again, as the character reference
                referenced = await Upload(reference, "h3:ref", "the reference picture").ConfigureAwait(false);
            if (overlapVideo is not null && workflow.ContainsKey("h3:prev")) // H3's overlapping shots: the previous shot, its tail opening this one
                overlapped = await Upload(overlapVideo, "h3:prev", "the previous shot", "file").ConfigureAwait(false);
            watch = WatchAsync(srv.BaseUrl, clientId, workflow, progress, watching.Token);

            using var queued = await http.PostAsync(srv.BaseUrl + "/prompt",
                new StringContent(new JsonObject { ["prompt"] = workflow, ["client_id"] = clientId }.ToJsonString(), Encoding.UTF8, "application/json"), ct).ConfigureAwait(false);
            var reply = JsonNode.Parse(await queued.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            if (!queued.IsSuccessStatusCode || reply?["node_errors"] is JsonObject { Count: > 0 })
                throw new ComfyException("ComfyUI refused the job: " + PromptErrors(reply, queued.StatusCode));
            var id = (string)reply!["prompt_id"]!;

            JsonNode entry;
            while (true)
            {
                using var h = await http.GetAsync($"{srv.BaseUrl}/history/{id}", ct).ConfigureAwait(false);
                if (JsonNode.Parse(await Ok(h, "read the job's history", ct).ConfigureAwait(false))?[id] is { } done)
                {
                    entry = done;
                    break;
                }
                await Task.Delay(1000, ct).ConfigureAwait(false);
            }
            var status = entry["status"];
            if (status?["messages"]?.AsArray().FirstOrDefault(m => (string?)m?[0] == "execution_error")?[1] is { } error)
                throw new ComfyException($"ComfyUI failed in {(string?)error["node_type"]}: {(string?)error["exception_message"]}");
            if ((string?)status?["status_str"] == "error")
                throw new ComfyException("ComfyUI stopped the job before it finished.");
            var outputs = entry["outputs"]?.AsObject().SelectMany(o => o.Value?.AsObject().Select(v => v.Value).OfType<JsonArray>() ?? [])
                .SelectMany(a => a).OfType<JsonObject>().Where(f => f["filename"] is not null && (string?)f["type"] == "output").ToList() ?? [];
            static bool Png(JsonObject f) => ((string)f["filename"]!).EndsWith(".png", StringComparison.OrdinalIgnoreCase);
            file = outputs.FirstOrDefault(f => !Png(f)) ?? throw new ComfyException("ComfyUI finished without a video.");
            if (lastFrameTo is not null)
            {
                still = outputs.FirstOrDefault(Png) ?? throw new ComfyException("ComfyUI finished without the last frame.");
                using var pic = await http.GetAsync(ViewUrl(srv, still), ct).ConfigureAwait(false);
                if (!pic.IsSuccessStatusCode)
                    throw new ComfyException($"Couldn't fetch the last frame from ComfyUI ({(int)pic.StatusCode}).");
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(lastFrameTo))!);
                await File.WriteAllBytesAsync(lastFrameTo, await pic.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            }

            using var view = await http.GetAsync(ViewUrl(srv, file), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!view.IsSuccessStatusCode)
                throw new ComfyException($"Couldn't fetch the video from ComfyUI ({(int)view.StatusCode}).");
            return await SaveAsync(workflow, firstFrame, outFolder, (target, c) => view.Content.CopyToAsync(target, c), ct).ConfigureAwait(false);
        }
        catch (HttpRequestException x) { throw new ComfyGoneException(x.Message); }
        finally
        {
            watching.Cancel();
            if (watch is not null)
                await watch.ConfigureAwait(false);
            if (removeCopies)
            {
                Remove(srv.InputDir, uploaded, "the first frame");
                Remove(srv.InputDir, referenced, "the reference picture");
                Remove(srv.InputDir, overlapped, "the previous shot");
                foreach (var one in placed)
                    Remove(srv.InputDir, one, "a picture of the storyboard");
                Remove(srv.OutputDir, file, "the video");
                Remove(srv.OutputDir, still, "the last frame");
            }
        }
        void Remove(string? folder, JsonNode? made, string what)
        {
            if (made is null || ((string?)made["name"] ?? (string?)made["filename"]) is not { Length: > 0 } name)
                return;
            if (folder is null || Inside(folder, (string?)made["subfolder"] ?? "", name) is not { } path)
            {
                log?.Invoke($"Video: ComfyUI's copy of {what} could not be removed (its folder is not known)");
                return;
            }
            try { File.Delete(path); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { log?.Invoke($"Video: ComfyUI's copy of {what} could not be removed: {x.Message}"); }
        }
    }

    private static string ViewUrl(ComfyServer srv, JsonNode f) =>
        $"{srv.BaseUrl}/view?filename={Uri.EscapeDataString((string)f["filename"]!)}&subfolder={Uri.EscapeDataString((string?)f["subfolder"] ?? "")}&type=output";

    // <folder>\<subfolder>\<name>, or null when that leaves the folder.
    internal static string? Inside(string folder, string subfolder, string name)
    {
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(root, subfolder, name));
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase) && Path.GetFileName(path) == name ? path : null;
    }

    // The node input FillWorkflow set (VideoGen.cs holds the node ids).
    private static JsonNode? Input(JsonObject w, string node, string name) => w[node]?["inputs"]?[name]?.DeepClone();

    // <outFolder>\<yyyyMMdd-HHmmss>-<seed>.mp4 written by write, and its .json sidecar of the job (a render here, or one from the primary PC).
    // extra: keys written into the sidecar over the job's (a joined video's "shots" and full "seconds").
    public static async Task<string> SaveAsync(JsonObject workflow, string? firstFrame, string outFolder, Func<Stream, CancellationToken, Task> write, CancellationToken ct,
        JsonObject? extra = null)
    {
        var seed = Input(workflow, "398:339", "noise_seed");
        var mp4 = Path.Combine(outFolder, $"{DateTime.Now:yyyyMMdd-HHmmss}-{seed}.mp4");
        Directory.CreateDirectory(outFolder);
        await using (var target = File.Create(mp4))
            await write(target, ct).ConfigureAwait(false);
        var sidecar = new JsonObject
        {
            ["prompt"] = Input(workflow, "398:376", "value"), ["negative"] = Input(workflow, "398:373", "text"),
            ["seconds"] = Input(workflow, "398:362", "value"), ["fps"] = Input(workflow, "398:361", "value"),
            ["seed"] = seed, ["firstFrame"] = firstFrame,
        };
        foreach (var (key, value) in extra ?? [])
            sidecar[key] = value?.DeepClone();
        await File.WriteAllTextAsync(Path.ChangeExtension(mp4, ".json"), sidecar.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), ct).ConfigureAwait(false);
        return mp4;
    }

    private static async Task<string> Ok(HttpResponseMessage r, string what, CancellationToken ct)
    {
        var text = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return r.IsSuccessStatusCode ? text : throw new ComfyException($"Couldn't {what} ({(int)r.StatusCode}): {text}");
    }

    // /prompt's refusal: its error message, then each node's class and its errors' messages and details.
    private static string PromptErrors(JsonNode? reply, HttpStatusCode code)
    {
        var parts = new List<string>();
        if ((string?)reply?["error"]?["message"] is { } message)
            parts.Add(message);
        if (reply?["node_errors"] is JsonObject nodes)
            foreach (var (id, node) in nodes)
                foreach (var err in node?["errors"]?.AsArray() ?? [])
                    parts.Add($"{(string?)node?["class_type"] ?? id}: {(string?)err?["message"]}: {(string?)err?["details"]}".TrimEnd(' ', ':'));
        return parts.Count > 0 ? string.Join("; ", parts) : $"HTTP {(int)code}";
    }

    // The job's step from one /ws message: "executing" -> the node now running, by its _meta.title, else its class_type (node null: the
    // job ended: no step); "progress" -> "<its node> · Step v/max" and v/max as the fraction (a message naming no node: running's).
    internal static (string Step, double? Fraction)? StepOf(JsonNode? m, JsonObject workflow, string running)
    {
        string Name(string id) => (string?)workflow[id]?["_meta"]?["title"] ?? (string?)workflow[id]?["class_type"] ?? id;
        var (type, data) = ((string?)m?["type"], m?["data"]);
        var id = (string?)data?["node"];
        if (type == "executing" && id is not null)
            return (Name(id), null);
        var max = type == "progress" ? data?["max"]?.GetValue<double>() ?? 0 : 0;
        if (max <= 0)
            return null;
        var value = data!["value"]!.GetValue<double>();
        return ($"{(id is null ? running : Name(id))} · Step {value:0}/{max:0}".TrimStart(' ', '·'), value / max);
    }

    // The step and fraction from ComfyUI's messages (the fraction stays while the next node runs); a socket that fails or closes only
    // loses them.
    private static async Task WatchAsync(string baseUrl, string clientId, JsonObject workflow, IProgress<(double Fraction, string Step)> progress, CancellationToken ct)
    {
        try
        {
            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri("ws" + baseUrl["http".Length..] + "/ws?clientId=" + clientId), ct).ConfigureAwait(false);
            var buffer = new byte[64 * 1024];
            using var message = new MemoryStream();
            var (running, fraction) = ("", 0.0);
            while (ws.State == WebSocketState.Open)
            {
                var r = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (r.MessageType == WebSocketMessageType.Close)
                    return;
                if (r.MessageType == WebSocketMessageType.Text)
                    message.Write(buffer, 0, r.Count); // binary messages are preview frames: skipped
                if (!r.EndOfMessage || message.Length == 0)
                    continue;
                var m = JsonNode.Parse(message.ToArray());
                message.SetLength(0);
                if (StepOf(m, workflow, running) is not var (step, f))
                    continue;
                if (f is { } v)
                    fraction = v;
                else
                    running = step;
                progress.Report((fraction, step));
            }
        }
        catch (Exception x) when (x is WebSocketException or OperationCanceledException or JsonException or InvalidOperationException) { }
    }

    public async Task InterruptAsync(ComfyServer srv)
    {
        try { (await http.PostAsync(srv.BaseUrl + "/interrupt", null).ConfigureAwait(false)).Dispose(); }
        catch (HttpRequestException) { } // the server is gone: nothing to interrupt
    }

    // Hands the GPU back: our own server stops; Desktop's unloads its models. Then the delay, so the memory is free when the caller goes on.
    public async Task ReleaseAsync(ComfyServer srv)
    {
        if (srv.Ours)
            await srv.StopAsync().ConfigureAwait(false);
        else
        {
            try
            {
                (await http.PostAsync(srv.BaseUrl + "/free", new StringContent("""{"unload_models":true,"free_memory":true}""", Encoding.UTF8, "application/json"))
                    .ConfigureAwait(false)).Dispose();
            }
            catch (HttpRequestException) { } // Desktop closed: its memory is free anyway
        }
        await Task.Delay(DelayOverride ?? VideoGen.ShutdownDelay).ConfigureAwait(false);
    }

    private sealed class Null<T> : IProgress<T>
    {
        public void Report(T value) { }
    }

    internal static void SelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException($"ComfyUI client self-test: {what}");
        }
        // the step a /ws message shows: a node's title, else its class (text to video's blank first frame has none); a progress message's step
        var steps = VideoGen.FillWorkflow(VideoGen.LoadTemplate(), new VideoJob("a cat", "", null, 5, 24, 42, "16:9", 1.0), null, "yl-video");
        static JsonNode Ws(string json) => JsonNode.Parse(json)!;
        Check(StepOf(Ws("""{"type":"executing","data":{"node":"398:384","prompt_id":"p"}}"""), steps, "") is ("Load Diffusion Model", null), "executing names the node's title");
        Check(StepOf(Ws("""{"type":"executing","data":{"node":"395"}}"""), steps, "") is ("EmptyImage", null), "a node without a title: its class_type");
        Check(StepOf(Ws("""{"type":"progress","data":{"value":1,"max":2,"node":"398:344"}}"""), steps, "") is ("SamplerCustomAdvanced · Step 1/2", 0.5), "progress: the node's step");
        Check(StepOf(Ws("""{"type":"progress","data":{"value":3,"max":4}}"""), steps, "Load VAE") is ("Load VAE · Step 3/4", 0.75), "progress naming no node: the running one's");
        Check(StepOf(Ws("""{"type":"executing","data":{"node":null}}"""), steps, "x") is null && StepOf(Ws("""{"type":"status","data":{}}"""), steps, "x") is null, "the end and other messages: no step");

        var dir = Directory.CreateTempSubdirectory("ao-comfy-").FullName;
        DelayOverride = TimeSpan.FromMilliseconds(200);
        try
        {
            Task.Run(async () => // Task.Run: no UI-thread deadlock
            {
                using var http = new HttpClient();
                var runner = new ComfyRunner(http);
                using var fake = new FakeComfy();
                var srv = new ComfyServer($"http://127.0.0.1:{fake.Port}", false, () => Task.CompletedTask);
                var frame = Path.Combine(dir, "frame.png");
                File.WriteAllBytes(frame, [1, 2, 3]);
                var workflow = VideoGen.FillWorkflow(VideoGen.LoadTemplate(), new VideoJob("a cat", "", frame, 5, 24, 42, "16:9", 1.0), "frame.png", "yl-video");

                // a render with a first frame: upload, prompt, history, view; the mp4 and its sidecar land in the folder
                var mp4 = await runner.RenderAsync(srv, workflow, frame, dir, new Null<(double, string)>(), CancellationToken.None);
                Check(fake.Calls.Where(c => c != "/ws").SequenceEqual(["/upload/image", "/prompt", "/history/" + FakeComfy.PromptId, "/view"]),
                    "render calls: " + string.Join(", ", fake.Calls));
                Check(File.Exists(mp4) && mp4.EndsWith("-42.mp4") && Path.GetDirectoryName(mp4) == dir && File.ReadAllBytes(mp4).SequenceEqual(FakeComfy.Video), "render saves the mp4");
                Check(File.Exists(Path.ChangeExtension(mp4, ".json")) && File.ReadAllText(Path.ChangeExtension(mp4, ".json")).Contains("a cat"), "render writes the sidecar");
                Check((string?)fake.LastPrompt?["395"]?["inputs"]?["image"] == FakeComfy.UploadedName, "the prompt loads the uploaded first frame");

                // a storyboard in one pass: each picture uploaded into its own node
                var (calls, sceneJob) = (fake.Calls.Count, new VideoJob("a cat", "", frame, 10, 24, 43, "16:9", 1.0, VideoGen.MiniMaxH3, Scene: new("x", [new("first", frame, 0), new("end", frame, 10)], 960, 544)));
                var scene = await runner.RenderAsync(srv, VideoGen.FillWorkflow(VideoGen.LoadTemplate(), sceneJob, null, "yl-video"), frame, dir, new Null<(double, string)>(), CancellationToken.None, pictures: [frame, frame]);
                Check(fake.Calls.Skip(calls).Count(c => c == "/upload/image") == 2 && (string?)fake.LastPrompt?["h3:pic1"]?["inputs"]?["image"] == FakeComfy.UploadedName
                    && File.ReadAllText(Path.ChangeExtension(scene, ".json")).Contains("frame.png"), "a scene's pictures are uploaded, its first frame kept in the sidecar");

                // a shot of several: the last frame is saved too, the video still the mp4 output
                var shotDir = Path.Combine(dir, "shot");
                var lastPng = Path.Combine(dir, "last.png");
                var shot = await runner.RenderAsync(srv, VideoGen.FillWorkflow(VideoGen.LoadTemplate(), new VideoJob("a cat", "", frame, 5, 24, 42, "16:9", 1.0), "frame.png", "yl-video", lastFrame: true),
                    frame, shotDir, new Null<(double, string)>(), CancellationToken.None, lastFrameTo: lastPng);
                Check(shot.EndsWith(".mp4") && File.ReadAllBytes(shot).SequenceEqual(FakeComfy.Video) && File.ReadAllBytes(lastPng).SequenceEqual(FakeComfy.Frame), "render fetches the last frame beside the mp4");
                try
                {
                    await runner.RenderAsync(srv, workflow, frame, shotDir, new Null<(double, string)>(), CancellationToken.None, lastFrameTo: lastPng);
                    Check(false, "a render asked for a last frame it didn't save must throw");
                }
                catch (ComfyException e) { Check(e.Message.Contains("without the last frame"), "no last frame: " + e.Message); }
                var withShots = await SaveAsync(workflow, frame, shotDir, (s, c) => Task.CompletedTask, CancellationToken.None, new JsonObject { ["shots"] = "x-shots/shots.json", ["seconds"] = 12 });
                var side = JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(withShots, ".json")))!;
                Check((string?)side["shots"] == "x-shots/shots.json" && (int?)side["seconds"] == 12 && (string?)side["prompt"] == "a cat", "the sidecar takes extra keys");

                fake.FailPrompt = true;
                try
                {
                    await runner.RenderAsync(srv, workflow, null, dir, new Null<(double, string)>(), CancellationToken.None);
                    Check(false, "a refused prompt must throw");
                }
                catch (ComfyException e) { Check(e.Message.Contains(FakeComfy.NodeError), "refused prompt carries node_errors: " + e.Message); }
                fake.FailPrompt = false;

                fake.ExecutionError = "Allocation on device";
                try
                {
                    await runner.RenderAsync(srv, workflow, null, dir, new Null<(double, string)>(), CancellationToken.None);
                    Check(false, "an execution error must throw");
                }
                catch (ComfyException e) { Check(e.Message.Contains("Allocation on device"), "execution error message: " + e.Message); }
                fake.ExecutionError = null;

                // outputs holding non-object arrays (a text node's strings, "animated" first) still find the mp4; only previews: no video
                fake.Outputs = new JsonObject
                {
                    ["9"] = new JsonObject { ["text"] = new JsonArray("a note") },
                    ["75"] = new JsonObject { ["animated"] = new JsonArray(true), ["images"] = new JsonArray(new JsonObject { ["filename"] = "v.mp4", ["subfolder"] = "", ["type"] = "output" }) },
                };
                Check(File.Exists(await runner.RenderAsync(srv, workflow, null, dir, new Null<(double, string)>(), CancellationToken.None)), "render past non-object outputs");
                fake.Outputs = new JsonObject { ["75"] = new JsonObject { ["animated"] = new JsonArray(true), ["images"] = new JsonArray(new JsonObject { ["filename"] = "p.png", ["subfolder"] = "", ["type"] = "temp" }) } };
                try
                {
                    await runner.RenderAsync(srv, workflow, null, dir, new Null<(double, string)>(), CancellationToken.None);
                    Check(false, "previews only must throw");
                }
                catch (ComfyException e) { Check(e.Message.Contains("finished without a video"), "previews only message: " + e.Message); }
                fake.Outputs = null;

                // release: Desktop's server is told to free memory; ours is stopped and nothing is posted; both wait the delay
                var stops = 0;
                fake.Calls.Clear();
                var clock = Stopwatch.StartNew();
                await runner.ReleaseAsync(new ComfyServer(srv.BaseUrl, false, () => { stops++; return Task.CompletedTask; }));
                Check(fake.Calls.SequenceEqual(["/free"]) && stops == 0 && clock.ElapsedMilliseconds >= 180, "release of Desktop's server");
                fake.Calls.Clear();
                clock.Restart();
                await runner.ReleaseAsync(new ComfyServer(srv.BaseUrl, true, () => { stops++; return Task.CompletedTask; }));
                Check(fake.Calls.Count == 0 && stops == 1 && clock.ElapsedMilliseconds >= 180, "release of our own server");

                // Desktop serving: no launch (this engine's Python doesn't exist, so a launch would throw)
                var ghost = new VideoEngine(Path.Combine(dir, "no-python.exe"), Path.Combine(dir, "main.py"), null, "folder");
                var used = await runner.StartAsync(ghost, new VideoGenSettings(), fake.Port, CancellationToken.None);
                Check(!used.Ours && used.BaseUrl == srv.BaseUrl, "desktop serving means no launch");
                Check(await runner.DesktopServingAsync(FakeComfy.FreePort(), CancellationToken.None) is null, "a closed port isn't Desktop");

                // our own launch: a "Python" that exits at once (where.exe refuses ComfyUI's flags) throws with its output; the YAML names the models folder
                RunFolderOverride = Path.Combine(dir, "run");
                var leftovers = new[] { Path.Combine(RunFolder, "input", "old.png"), Path.Combine(RunFolder, "output", "video", "old.mp4") };
                foreach (var f in leftovers)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(f)!);
                    File.WriteAllText(f, "x");
                }
                var recycleWas = MediaFiles.Recycle;
                MediaFiles.Recycle = p => throw new InvalidOperationException("the run folder is scratch: never sent to the Recycle Bin");
                var quits = new VideoEngine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "where.exe"), Path.Combine(dir, "main.py"), null, "folder");
                try
                {
                    await runner.StartAsync(quits, new VideoGenSettings { ModelsFolder = Path.Combine(dir, "models") }, FakeComfy.FreePort(), CancellationToken.None);
                    Check(false, "a server that exits must throw");
                }
                catch (ComfyException e) { Check(e.Message.Contains("stopped while starting") && e.Message.Split('\n') is [_, { Length: > 0 }, ..], "exit message carries output: " + e.Message); }
                finally { MediaFiles.Recycle = recycleWas; }
                Check(Directory.GetFileSystemEntries(Path.Combine(RunFolder, "input")).Length == 0 && Directory.GetFileSystemEntries(Path.Combine(RunFolder, "output")).Length == 0,
                    "our own server starts with its input and output emptied");
                Check(File.ReadAllText(Path.Combine(RunFolder, "model-paths.yaml")).Contains(Path.Combine(dir, "models")) && Directory.Exists(Path.Combine(RunFolder, "input")), "own server's run folder");
            }).GetAwaiter().GetResult();

            // the job: a long-running child assigned to it is killed when the job's handle closes (the app exiting or crashing)
            using (var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!)
            {
                try
                {
                    var job = new KillOnCloseJob();
                    Check(job.Assign(child), "the child joins the job");
                    job.Dispose();
                    Check(child.WaitForExit(5000), "closing the job kills its process");
                }
                finally
                {
                    if (!child.HasExited)
                        child.Kill(entireProcessTree: true);
                }
            }
        }
        finally
        {
            DelayOverride = null;
            RunFolderOverride = null;
            Directory.Delete(dir, true);
        }
    }
}

// A Windows job object with JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE: closing its handle (Dispose, or the app's exit or crash) kills every
// process in it, and the processes they started.
internal sealed class KillOnCloseJob : IDisposable
{
    private IntPtr _handle = CreateJobObject(IntPtr.Zero, null);

    public KillOnCloseJob()
    {
        var info = new ExtendedLimits { Basic = new BasicLimits { LimitFlags = 0x2000 } }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if (_handle != IntPtr.Zero)
            SetInformationJobObject(_handle, 9 /* JobObjectExtendedLimitInformation */, ref info, System.Runtime.InteropServices.Marshal.SizeOf<ExtendedLimits>());
    }

    public bool Assign(Process p)
    {
        try { return _handle != IntPtr.Zero && AssignProcessToJobObject(_handle, p.Handle); }
        catch (InvalidOperationException) { return false; } // already exited
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero)
            CloseHandle(_handle);
        _handle = IntPtr.Zero;
    }

    private struct BasicLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; // IO_COUNTERS
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, int length);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}

// An in-process ComfyUI for tests and smokes: one prompt id, a few bytes standing in for the mp4. FailPrompt: /prompt answers 400 with
// node_errors; ExecutionError: the history reports that error. Calls: every path asked for, in order. Steps: /ws takes the socket and,
// once each prompt is posted, sends StepMessages; that prompt's history waits until they are sent.
internal sealed class FakeComfy : IDisposable
{
    public const string PromptId = "fake-prompt";
    public const string UploadedName = "first-frame (1).png";
    public const string NodeError = "Value not in list: ckpt_name";
    public static readonly byte[] Video = "not really an mp4"u8.ToArray();
    public static readonly byte[] Frame = "not really a png"u8.ToArray(); // a workflow's saved last frame (VideoGen.FillWorkflow lastFrame)

    private readonly HttpListener _listener = new();
    public int Port { get; }
    public List<string> Calls { get; } = [];
    public bool FailPrompt { get; set; }
    public int Crashes { get; set; } // this many next prompts get no answer: the server died
    public string? ExecutionError { get; set; }
    public JsonObject? LastPrompt { get; private set; }
    public List<JsonObject> Prompts { get; } = []; // every prompt posted, in order
    public List<string> Uploads { get; } = []; // every /upload/image body, as text
    public int PendAfter { get; set; } = int.MaxValue; // prompts after this many stay pending (a render that never ends)
    public JsonObject? Outputs { get; set; } // the history's outputs; null: one SaveVideo mp4
    public bool Pending { get; set; } // the history doesn't have the job yet: a render that never ends (until cancelled)
    public bool Steps { get; set; }
    public static readonly string[] StepMessages = [
        """{"type":"executing","data":{"node":"398:384","prompt_id":"fake-prompt"}}""", // Load Diffusion Model (its _meta.title)
        """{"type":"executing","data":{"node":"395","prompt_id":"fake-prompt"}}""", // text to video's EmptyImage: no title
        """{"type":"progress","data":{"value":1,"max":2,"node":"398:344","prompt_id":"fake-prompt"}}""",
    ];
    private int _prompts, _stepsSent; // prompts posted; the last one whose steps went out

    public FakeComfy()
    {
        Port = FreePort();
        _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
        _listener.Start();
        _ = Task.Run(Loop);
    }

    public static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    public void Dispose() => _listener.Close();

    private async Task Loop()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext c;
            try { c = await _listener.GetContextAsync().ConfigureAwait(false); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            try { await Serve(c).ConfigureAwait(false); }
            catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException) { }
        }
    }

    private async Task Serve(HttpListenerContext c)
    {
        var path = c.Request.Url!.AbsolutePath;
        lock (Calls)
            Calls.Add(path);
        if (path == "/ws" && Steps && c.Request.IsWebSocketRequest)
        {
            _ = Task.Run(() => Socket(c)); // held open: the loop serves the render's other calls meanwhile
            return;
        }
        string body;
        using (var reader = new StreamReader(c.Request.InputStream))
            body = await reader.ReadToEndAsync().ConfigureAwait(false);
        if (path == "/upload/image")
            lock (Uploads)
                Uploads.Add(body);
        if (path == "/prompt" && Crashes > 0)
        {
            Crashes--;
            c.Response.Abort();
            return;
        }
        if (path == "/prompt" && !FailPrompt)
        {
            LastPrompt = JsonNode.Parse(body)?["prompt"] as JsonObject;
            lock (Prompts)
                if (LastPrompt is not null)
                    Prompts.Add(LastPrompt);
            Interlocked.Increment(ref _prompts);
        }
        var history = Pending || Volatile.Read(ref _prompts) > PendAfter || (Steps && Volatile.Read(ref _stepsSent) < Volatile.Read(ref _prompts)) ? new JsonObject() : ExecutionError is { } error
            ? new JsonObject { [PromptId] = new JsonObject { ["outputs"] = new JsonObject(), ["status"] = new JsonObject { ["status_str"] = "error", ["completed"] = false,
                ["messages"] = new JsonArray(new JsonArray("execution_error", new JsonObject { ["node_type"] = "SamplerCustomAdvanced", ["exception_message"] = error })) } } }
            : new JsonObject { [PromptId] = new JsonObject { ["outputs"] = Outputs?.DeepClone() ?? new JsonObject { ["75"] = new JsonObject { ["images"] = new JsonArray(
                new JsonObject { ["filename"] = "yl-video_00001_.mp4", ["subfolder"] = "video", ["type"] = "output" }), ["animated"] = new JsonArray(true) } },
                ["status"] = new JsonObject { ["status_str"] = "success", ["completed"] = true, ["messages"] = new JsonArray() } } };
        if (history[PromptId]?["outputs"] is JsonObject made && Outputs is null && LastPrompt?["yl:lastsave"]?["inputs"]?["filename_prefix"]?.GetValue<string>() is { } still)
            made["yl:lastsave"] = new JsonObject { ["images"] = new JsonArray(new JsonObject { ["filename"] = still + "_00001_.png", ["subfolder"] = "", ["type"] = "output" }) };
        var (code, reply) = path switch
        {
            "/system_stats" => (200, """{"system":{"comfyui_version":"fake"},"devices":[]}"""),
            "/upload/image" => (200, new JsonObject { ["name"] = UploadedName, ["subfolder"] = "", ["type"] = "input" }.ToJsonString()),
            "/prompt" when FailPrompt => (400, new JsonObject
            {
                ["error"] = new JsonObject { ["type"] = "prompt_outputs_failed_validation", ["message"] = "Prompt outputs failed validation" },
                ["node_errors"] = new JsonObject { ["398:341"] = new JsonObject { ["class_type"] = "CheckpointLoaderSimple",
                    ["errors"] = new JsonArray(new JsonObject { ["type"] = "value_not_in_list", ["message"] = "Value not in list", ["details"] = NodeError }) } },
            }.ToJsonString()),
            "/prompt" => (200, new JsonObject { ["prompt_id"] = PromptId, ["number"] = 0, ["node_errors"] = new JsonObject() }.ToJsonString()),
            "/history/" + PromptId => (200, history.ToJsonString()),
            "/view" => (200, ""),
            "/interrupt" or "/free" => (200, ""),
            _ => (404, ""),
        };
        c.Response.StatusCode = code;
        var bytes = path == "/view" ? (c.Request.QueryString["filename"]?.EndsWith(".png") == true ? Frame : Video) : Encoding.UTF8.GetBytes(reply);
        await c.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        c.Response.Close();
    }

    private async Task Socket(HttpListenerContext c)
    {
        try
        {
            using var ws = (await c.AcceptWebSocketAsync(null).ConfigureAwait(false)).WebSocket;
            for (var i = 0; i < 200 && Volatile.Read(ref _stepsSent) >= Volatile.Read(ref _prompts); i++) // the render's prompt
                await Task.Delay(50).ConfigureAwait(false);
            var prompts = Volatile.Read(ref _prompts);
            foreach (var m in StepMessages)
                await ws.SendAsync(Encoding.UTF8.GetBytes(m), WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false);
            Volatile.Write(ref _stepsSent, prompts);
            await ws.ReceiveAsync(new byte[16], CancellationToken.None).ConfigureAwait(false); // until the client goes
        }
        catch (Exception e) when (e is WebSocketException or HttpListenerException or ObjectDisposedException or IOException) { }
    }
}
