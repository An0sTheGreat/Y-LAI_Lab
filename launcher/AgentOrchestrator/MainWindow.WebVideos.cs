using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// The phone app's Video Generation page: the form's last-used settings and what the PC has (engine, models, Sage Attention), the
// gallery, generate into the video queue (MainWindow.VideoQueue.cs), the queue's status, the setup steps (the tab's own runner), and a
// video's bytes with Range (the phone's player seeks). Everything runs on the UI thread, as the images routes do.
public partial class MainWindow
{
    private static string? WebVideoPath(string? path) // a full path to an mp4 directly inside the videos folder; null for anything else
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path))
            return null;
        var full = Path.GetFullPath(path);
        var folder = Path.GetFullPath(VideoGen.VideosFolder);
        return string.Equals(Path.GetDirectoryName(full), folder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) &&
            full.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null;
    }

    private static string WebVideoUrl(string mp4) => "/api/videos/file?path=" + Uri.EscapeDataString(mp4) + "&v=" + File.GetLastWriteTimeUtc(mp4).Ticks;

    private async Task<(int, object)> WebVideos()
    {
        var s = _settings.VideoGen;
        var engine = CurrentVideoEngine();
        var ready = VideoSourceReady(out var reason); // the primary PC's when videos render there
        var missing = engine is null ? VideoGen.ModelsFor(s.Model, s.TextEncoder) : VideoGen.MissingModels(VideoGen.ModelRoots(engine, s.ModelsFolder), s.Model, s.TextEncoder);
        // ponytail: asks Python each time (about a second), the page asks once on opening; cache it if the page ever polls this route
        var sage = engine is not null && await Task.Run(() => { try { return VideoSetup.HasSageAttention(engine); } catch (Exception) { return false; } });
        _vidSageHas = engine is null ? null : sage; // the setup list's Sage row
        var gallery = Directory.Exists(VideoGen.VideosFolder)
            ? new DirectoryInfo(VideoGen.VideosFolder).GetFiles("*.mp4").OrderByDescending(f => f.LastWriteTimeUtc).Take(200).Select(f => f.FullName).ToList() : [];
        await (_gpuMemory ??= Task.Run(LauncherLogic.GpuMemoryBytes)); // VideoTotalGb reads it
        return (200, new
        {
            settings = new
            {
                prompt = s.Prompt, negative = s.Negative, seconds = s.Seconds, fps = s.Fps, aspect = s.Aspect, seed = s.Seed, chatsCanMakeVideos = s.ChatsCanMakeVideos, megapixels = s.Megapixels,
                model = s.Model, encoder = VideoGen.ModelsFor(s.Model, s.TextEncoder)[1].Name, // the encoder's file, the recommended one when TextEncoder is ""
                split = s.SplitShots, onTwos = s.OnTwos, replan = s.ReplanShots, plan = s.UsePlanner, upscale = s.Upscale, upscaleTo = VideoGen.UpscaleSize(s.UpscaleHeight), mode = s.Mode, strength = s.FrameStrength, compression = s.Compression,
                planner = ShotPlannerRole(),
                // the saved first frame (the tab's, or the last one the phone sent): the page shows it and keeps using it until replaced or cleared
                storyboard = WebVideoBoard(), // a sent storyboard: its stills, and the settings it locks
                firstFrame = File.Exists(s.FirstFrame) ? new { name = Path.GetFileName(s.FirstFrame), url = "/api/videos/frame?v=" + File.GetLastWriteTimeUtc(s.FirstFrame).Ticks } : null,
            },
            // the Shot planner picker: the chat's worker picker's list, the Lead marked default
            planners = ShotPlanners().Select(k => new { id = k.Role, name = ChatName(k, k.Role) + (k.Role == "planner" ? " (default)" : "") }).ToList(),
            // the Source pickers (the desktop's, ModelIds' order), each encoder with the models that can use it, each model's recommended
            // encoder and note, Fast and Quality's knobs
            models = VideoGen.ModelNames.Select((name, i) => new { id = VideoGen.ModelId(i), name, note = VideoGen.ModelNote(VideoGen.ModelId(i)) }).ToList(),
            encoders = VideoGen.ModelIds.SelectMany(m => VideoGen.EncodersFor(m).Select((e, k) => (e, name: VideoGen.EncoderNamesFor(m)[k]))).DistinctBy(x => x.e.Name)
                .Select(x => new { id = x.e.Name, x.name, models = VideoGen.ModelIds.Where(m => VideoGen.EncodersFor(m).Contains(x.e)).ToList() }).ToList(),
            recommended = VideoGen.ModelIds.ToDictionary(m => m, m => VideoGen.RecommendedEncoder(m).Name),
            modes = new
            {
                fast = new { strength = VideoGen.FastStrength, compression = VideoGen.FastCompression },
                balanced = new { strength = VideoGen.BalancedStrength, compression = VideoGen.BalancedCompression },
                quality = new { strength = VideoGen.QualityStrength, compression = VideoGen.QualityCompression },
                ultra = new { strength = VideoGen.QualityStrength, compression = VideoGen.QualityCompression }, // LTX: as Quality
            },
            aspects = VideoGen.Aspects, minSeconds = VideoGen.MinSeconds, maxSeconds = VideoGen.MaxSecondsFor(_settings.VideoGen.SplitShots), minMegapixels = VideoGen.MinMegapixels, maxMegapixels = VideoGen.MaxMegapixels,
            // the Quality line's estimate, computed on the page from these (VideoGen.EstimateVramGb's constants) and the card's total
            vram = new { fixedGb = VideoGen.VramFixedGb, perMpFrameGb = VideoGen.VramPerMpFrameGb, totalGb = VideoTotalGb(),
                byModel = new Dictionary<string, object> { [VideoGen.MiniMaxH3] = new { fixedGb = VideoGen.H3VramFixedGb, perMpFrameGb = VideoGen.H3VramPerMpFrameGb, fps = 24 } } },
            onPrimary = VideoOnPrimary, // a connected PC: videos render on the primary PC (its card above)
            ready, reason, engine = engine is null ? null : new { source = engine.Source },
            missing = missing.Select(m => new { name = m.Name, size = m.Size }).ToList(),
            tokenNeeded = _vidRetry, // a model download was refused (RunVideoSetupAsync)
            sage = new { has = sage, canAdd = engine is not null && !sage && _vidSetupCts is null },
            setupItems = WebSetupItems(), // the setup sheet's list: only what this PC still needs (VideoSetup.Needed)
            gallery = gallery.Select(path =>
            {
                var info = ReadVideoSidecar(path);
                return new
                {
                    path, url = WebVideoUrl(path), prompt = info?["prompt"]?.ToString() ?? "", seed = info?["seed"]?.GetValue<long>(), seconds = info?["seconds"]?.GetValue<int>(),
                    took = info?["took"]?.GetValue<double>(), fps = info?["fps"]?.GetValue<int>(), width = (int?)info?["width"]?.GetValue<int>(), height = (int?)info?["height"]?.GetValue<int>(),
                };
            }).ToList(),
        });
    }

    // setup: an install, model download or Sage Attention in progress (the tab's runner), with its bar and words.
    private (int, object) WebVideosStatus() => (200, new
    {
        busy = VideoBusy, percent = VideoState.Percent, status = VideoState.Status, error = VideoBusy ? null : VideoError,
        queue = VideoQueue.Select((v, i) => new { index = i, prompt = v.Job.Prompt, seed = v.Job.Seed }).ToList(),
        setup = new { running = _vidSetupCts is not null, percent = _vidProgress?.Value ?? 0, text = _vidSetupCts is not null ? _vidStatus?.Text ?? "" : "" },
    });

    private (int, object) WebVideosGenerate(JsonElement body)
    {
        var s = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("settings", out var v) && v.ValueKind == JsonValueKind.Object ? v : default;
        if (s.ValueKind != JsonValueKind.Object)
            return (400, new { error = "Expected {settings}" });
        double? Number(string name) => s.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number ? n.GetDouble() : null;
        var prompt = WebField(s, "prompt").Trim();
        if (prompt.Length == 0)
            return (400, new { error = "Write a prompt first" });
        var aspect = WebField(s, "aspect") is { Length: > 0 } a ? a : "16:9";
        if (!VideoGen.Aspects.Contains(aspect))
            return (400, new { error = "No such aspect ratio" });
        var page = _settings.VideoGen; // the form's values are the page's last-used, as the images route's; a field left out keeps its own
        var model = s.TryGetProperty("model", out _) ? WebField(s, "model") : page.Model;
        if (!VideoGen.ModelIds.Contains(model))
            return (400, new { error = "No such video model" });
        var mode = WebField(s, "mode") is { Length: > 0 } md ? md : page.Mode;
        if (!VideoGen.Modes.Contains(mode))
            return (400, new { error = "No such mode" });
        var planner = WebField(s, "planner") is { Length: > 0 } pl ? pl : ShotPlannerRole();
        if (planner != ShotPlannerRole() && ShotPlanners().All(k => k.Role != planner))
            return (400, new { error = "No such shot planner" });
        if (!VideoSourceReady(out var reason))
            return (409, new { error = reason });
        if (_vidSetupCts is not null)
            return (409, new { error = "A setup step is running" });
        if (WebVideoBoardRefusal(s, WebField(body, "firstFrame").Length > 0 || WebBool(body, "keepFrame") != true) is { } locked)
            return (409, new { error = locked });
        page.UsePlanner = WebBool(s, "plan") ?? page.UsePlanner;
        page.Upscale = WebBool(s, "upscale") ?? page.Upscale;
        if (s.ValueKind == JsonValueKind.Object && s.TryGetProperty("upscaleTo", out var to) && to.TryGetInt32(out var height))
            page.UpscaleHeight = VideoGen.UpscaleSize(height);
        var split = (WebBool(s, "split") ?? page.SplitShots) && page.UsePlanner; // no planner, no shots // before Duration's clamp: 30 s with shots, else 20
        var seconds = (int)Math.Clamp(Number("seconds") ?? page.Seconds, VideoGen.MinSeconds, VideoGen.MaxSecondsFor(split));
        var fps = (int)Math.Clamp(Number("fps") ?? _settings.VideoGen.Fps, 1, 60);
        var seed = Number("seed") is >= 0 and var sd ? (long)sd : -1;
        var megapixels = VideoGen.ClampMegapixels(Number("megapixels") ?? _settings.VideoGen.Megapixels);
        var negative = WebField(s, "negative");
        var strength = VideoGen.ClampStrength(Number("strength") ?? page.FrameStrength);
        var compression = (int)Math.Clamp(Math.Round(Number("compression") ?? page.Compression), 0, 100);
        var encoder = model == page.Model ? page.TextEncoder : ""; // a new model starts on its recommended encoder
        if (WebField(s, "encoder") is { Length: > 0 } enc && VideoGen.EncodersFor(model).Any(e => e.Name == enc))
            encoder = enc == VideoGen.RecommendedEncoder(model).Name ? "" : enc; // the recommended one is stored as ""
        string? frame = null;
        if (WebField(body, "firstFrame") is { Length: > 0 } b64)
            try
            {
                var bytes = Convert.FromBase64String(b64.Contains(',') ? b64[(b64.IndexOf(',') + 1)..] : b64); // a data: URL's payload too
                frame = Path.Combine(VideoGen.VideosFolder, "frames", $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24] + (bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8 ? ".jpg" : ".png"));
                Directory.CreateDirectory(Path.GetDirectoryName(frame)!);
                File.WriteAllBytes(frame, bytes);
            }
            catch (Exception x) when (x is FormatException or IOException or UnauthorizedAccessException) { return (400, new { error = "The first frame isn't a picture" }); }
        else if (WebBool(body, "keepFrame") == true && File.Exists(page.FirstFrame)) // the page showed the saved one and left it
            frame = page.FirstFrame;
        page.FirstFrame = frame ?? ""; // kept for the next visit, an app update's reload too (and the tab shows it)
        (page.Prompt, page.Negative, page.Seconds, page.Fps, page.Aspect, page.Seed, page.Megapixels) = (prompt, negative, seconds, fps, aspect, seed, megapixels);
        (page.Model, page.TextEncoder, page.SplitShots, page.OnTwos) = (model, encoder, split, WebBool(s, "onTwos") ?? page.OnTwos);
        page.ReplanShots = WebBool(s, "replan") ?? page.ReplanShots;
        (page.Mode, page.FrameStrength, page.Compression) = (mode, strength, compression);
        page.ShotPlanner = planner == "planner" ? "" : planner; // the Lead is stored as ''
        if (_vidPrompt is not null)
            ApplyVideoSettings(page);
        VideoSettingsEdited(); // saved; the tab and the chat chip's video column show it
        RefreshExtras(); // ready or not with this model's files
        var job = EnqueuePlannedVideoAsync(new VideoJob(prompt, negative, frame, seconds, fps, seed, aspect, megapixels), false);
        _ = job.ContinueWith(t => Log($"Video generation from the web app failed: {t.Exception!.GetBaseException().Message}"), TaskContinuationOptions.OnlyOnFaulted); // the status shows it; observed here
        return (200, new { queued = 1 });
    }

    private (int, object) WebVideosDismiss()
    {
        VideoError = null; // the red card's ✕
        return (200, new { ok = true });
    }

    private (int, object) WebVideosCancel()
    {
        CancelVideos();
        for (var i = VideoQueue.Count - 1; i >= 1; i--) // the waiting ones too, as the images route's Cancel
            UnqueueVideo(i);
        return (200, new { ok = true });
    }

    private (int, object) WebVideosUnqueue(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty("index", out var i) && i.TryGetInt32(out var index) && UnqueueVideo(index) ? (200, new { ok = true }) : WebNotFound;

    private List<object> WebSetupItems() => [.. VideoSetupNeeded().Select(i => (object)new { kind = i.Kind, id = i.Id, name = i.Name, size = i.Size, optional = i.Optional })];

    // install, models, sage, token: the tab's own steps (they report through its page, so it is built first); "another folder" is the PC's.
    // The setup sheet's: model (picks the model to set up; replies with its list), file (one model file by name), all (Download all, with
    // sage: Sage Attention too), cancel (stops the running step).
    private (int, object) WebVideosSetup(JsonElement body)
    {
        var action = WebField(body, "action");
        if (action is not ("install" or "models" or "sage" or "token" or "model" or "file" or "all" or "cancel" or "upscaler"))
            return (400, new { error = "No such setup step" });
        if (action == "cancel")
        {
            _vidSetupCts?.Cancel();
            return (200, new { ok = true });
        }
        if (action == "model")
        {
            var model = WebField(body, "model");
            if (!VideoGen.ModelIds.Contains(model))
                return (400, new { error = "No such model" });
            if (model != _settings.VideoGen.Model && _settings.VideoGen.Model == VideoGen.MiniMaxH3 && SentStoryboard() is not null)
                return (409, new { error = "A storyboard is set: Reset it to change the model" });
            if (model != _settings.VideoGen.Model)
            {
                (_settings.VideoGen.Model, _settings.VideoGen.TextEncoder) = (model, ""); // a model starts on its recommended encoder
                if (_vidPrompt is not null)
                    ApplyVideoSettings(_settings.VideoGen);
                VideoSettingsEdited();
                RefreshExtras();
                RefreshVideoSetup();
            }
            return (200, new { items = WebSetupItems() });
        }
        var file = WebField(body, "name");
        if (action == "file" && !VideoSetupNeeded().Any(i => i.Kind == "file" && i.Id == file))
            return (400, new { error = "That file isn't needed" });
        if (action == "token")
        {
            try { VideoSetup.SaveToken(WebField(body, "token")); } // never echoed, logged or kept
            catch (ArgumentException) { return (400, new { error = "Paste the token first" }); }
            if (!_vidRetry)
                return (200, new { ok = true });
            _vidRetry = false;
            action = "models"; // the refused download, tried again
        }
        if (_vidSetupCts is not null || VideoBusy)
            return (409, new { error = "Something is already running" });
        if (VideosView.Children.Count == 0)
            BuildVideosPage();
        var step = action switch
        {
            "install" => InstallVideoEngineAsync(), "models" => DownloadVideoModelsAsync(), "file" => DownloadVideoModelsAsync(file),
            "all" => VideoSetupAllAsync(WebBool(body, "sage") == true), "upscaler" => InstallVideoUpscalerAsync(), _ => AddVideoSageAsync(),
        };
        _ = step.ContinueWith(t => Log($"Video setup from the web app failed: {t.Exception!.GetBaseException().Message}"), TaskContinuationOptions.OnlyOnFaulted);
        return (200, new { ok = true });
    }

    // Bytes with Range: WebServer answers it (FileBody.Ranged); 404 for anything not directly in the videos folder.
    // download: saved to the phone (an attachment named for the file), else played (ranged).
    // The saved first frame's bytes (GET /api/videos/frame), for the page's thumbnail.
    private (int, object) WebVideosFrame() => _settings.VideoGen.FirstFrame is { Length: > 0 } f && File.Exists(f)
        ? (200, new WebServer.FileBody(f, Path.GetExtension(f).ToLowerInvariant() switch { ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", _ => "image/png" }, null))
        : WebNotFound;

    private static (int, object) WebVideosFile(string? path, bool download = false) =>
        WebVideoPath(path) is not { } full ? WebNotFound
        : (200, download ? new WebServer.FileBody(full, "video/mp4", Path.GetFileName(full)) : new WebServer.FileBody(full, "video/mp4", null) { Ranged = true });

    // The gallery's Upscale: starts it (202) and returns; the copy shows in the gallery when done. 409 with the reason when it can't start.
    private (int, object) WebVideosUpscale(JsonElement body)
    {
        if (WebVideoPath(WebField(body, "path")) is not { } full)
            return WebNotFound;
        var height = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("height", out var h) && h.TryGetInt32(out var asked) ? VideoGen.UpscaleSize(asked)
            : VideoGen.UpscaleSize(_settings.VideoGen.UpscaleHeight);
        if (UpscaleBlocked(full, height) is { } no)
            return (409, new { error = no.Why });
        _ = UpscaleCopyAsync(full, height);
        return (202, new { started = true });
    }

    private (int, object) WebVideosDelete(JsonElement body)
    {
        if (WebVideoPath(WebField(body, "path")) is not { } full)
            return WebNotFound;
        if (string.Equals(full, _vidShown, StringComparison.OrdinalIgnoreCase) && _vidPlayer is not null)
            ShowVideo(null);
        var gone = MediaFiles.DeleteVideo(full, MediaFiles.Kept(_settings.VideoGen.FirstFrame, _videoQueue));
        RefreshVideoGallery();
        if (!gone)
            return (409, new { error = "Couldn't delete all of it (in use on the PC?)" });
        return (200, new { ok = true });
    }

    // --webapp-smoke: against FakeComfy and a fake engine folder (as --video-smoke), a temp videos folder holding a 1000-byte fake mp4:
    // the gallery lists it; download=1 is the whole file as an attachment named for it; Range 0-99 is 206 with Content-Range and 100 bytes, 900- is 100 bytes, 5000- is 416; a path outside the
    // folder is 404; a blank prompt is 400, an unknown mode or model too, and no engine 409; the page lists the models, encoders, each model's
    // recommended one and the modes; generate (one with a first frame) queues, shows busy, and saves (its look clamped); unqueue of
    // an unknown index is 404; the token is saved and never echoed; the seams and the previous key are restored.
    private async Task<bool> WebVideosSmoke(int port)
    {
        static bool Fail(string what) { Console.Error.WriteLine($"webapp-smoke: videos: {what}"); return false; }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Add("Tailscale-User-Login", "smoke@example.com");
        async Task<(int Status, JsonNode? Body)> Call(string path, object? post = null)
        {
            using var response = post is null ? await http.GetAsync($"http://127.0.0.1:{port}{path}")
                : await http.PostAsync($"http://127.0.0.1:{port}{path}", new StringContent(JsonSerializer.Serialize(post), System.Text.Encoding.UTF8, "application/json"));
            var text = await response.Content.ReadAsStringAsync();
            try { return ((int)response.StatusCode, JsonNode.Parse(text)); }
            catch (JsonException) { return ((int)response.StatusCode, null); }
        }
        async Task<(int Status, string? ContentRange, string? AcceptRanges, string? Type, int Length)> Bytes(string path, string? range)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/api/videos/file?path=" + Uri.EscapeDataString(path));
            if (range is not null)
                request.Headers.TryAddWithoutValidation("Range", range);
            using var response = await http.SendAsync(request);
            return ((int)response.StatusCode, response.Content.Headers.ContentRange?.ToString() ?? (response.Headers.TryGetValues("Content-Range", out var cr) ? cr.First() : null),
                response.Headers.TryGetValues("Accept-Ranges", out var ar) ? ar.First() : null, response.Content.Headers.ContentType?.MediaType, (await response.Content.ReadAsByteArrayAsync()).Length);
        }
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8DwHwAFBQIAX8jx0gAAAABJRU5ErkJggg==");
        var engineFolder = Path.Combine(AppSettings.DataRoot, "fake-comfy-web");
        var models = Path.Combine(AppSettings.DataRoot, "fake-video-models-web");
        var smokeVideos = Path.Combine(AppSettings.DataRoot, "smoke-videos-web");
        var outside = Path.Combine(AppSettings.DataRoot, "smoke-videos-outside.mp4");
        var (settingsBefore, engineSeam) = (JsonSerializer.Serialize(_settings.VideoGen), _videoEngineForSmoke);
        var (label, before, hadHf) = (ApiKeys.Active("HF_TOKEN"), ApiKeys.Get("HF_TOKEN"), ApiKeys.Labels("HF_TOKEN").Contains("Hugging Face"));
        using var fake = new FakeComfy();
        using var comfyHttp = new HttpClient();
        try
        {
            if (VideoBusy || ImageBusy)
                return Fail("a job is already running");
            Directory.CreateDirectory(Path.Combine(engineFolder, "python_embeded"));
            File.WriteAllText(Path.Combine(engineFolder, "main.py"), "");
            File.WriteAllText(Path.Combine(engineFolder, "python_embeded", "python.exe"), "");
            foreach (var m in VideoGen.Models)
            {
                Directory.CreateDirectory(Path.Combine(models, m.Folder));
                using var f = new FileStream(Path.Combine(models, m.Folder, m.Name), FileMode.Create);
                DeviceIoControl(f.SafeFileHandle, 0x900C4 /* FSCTL_SET_SPARSE */, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
                f.SetLength(m.Size);
            }
            Directory.CreateDirectory(smokeVideos);
            VideoGen.VideosFolderOverride = smokeVideos;
            var mp4 = Path.Combine(smokeVideos, "smoke-web.mp4");
            File.WriteAllBytes(mp4, new byte[1000]);
            File.WriteAllBytes(outside, new byte[1000]);
            File.WriteAllText(Path.ChangeExtension(mp4, ".json"), """{"prompt":"a smoke web cat","seconds":5,"fps":24,"seed":7}""");
            File.SetLastWriteTimeUtc(mp4, DateTime.UtcNow.AddMinutes(-5));
            (_settings.VideoGen.EngineFolder, _settings.VideoGen.ModelsFolder, _settings.VideoGen.StartupArgsSet) = (engineFolder, models, true);
            (_settings.VideoGen.Model, _settings.VideoGen.TextEncoder, _settings.VideoGen.SplitShots, _settings.VideoGen.OnTwos) = ("", "", false, false); // LTX 2.5, whose files are faked
            ComfyRunner.DelayOverride = TimeSpan.FromMilliseconds(100);
            _videoRestoreForSmoke = _ => Task.CompletedTask;
            _videoRunnerForSmoke = () => new ComfyRunner(comfyHttp)
            {
                StartOverride = (_, _, _, _, _) => Task.FromResult(new ComfyServer($"http://127.0.0.1:{fake.Port}", true, () => Task.CompletedTask)),
            };
            _videoEngineForSmoke = () => null;

            if (await Call("/api/videos/generate", new { settings = new { prompt = "  " } }) is not (400, _))
                return Fail("a blank prompt was not 400");
            if (await Call("/api/videos/generate", new { settings = new { prompt = "a cat" } }) is not (409, { } noEngine) || noEngine["error"]?.ToString() != "ComfyUI isn't installed")
                return Fail("no engine was not 409 with its reason");
            _videoEngineForSmoke = null; // the fake folder, with its models present
            if (await Call("/api/videos") is not (200, { } page) || page["ready"]?.GetValue<bool>() != true || page["engine"]?["source"]?.ToString() != "folder" ||
                page["missing"]?.AsArray().Count != 0 || page["settings"]?["seconds"] is null || page["sage"]?["has"] is null ||
                page["gallery"]?.AsArray().FirstOrDefault() is not { } first || first["path"]?.ToString() != mp4 || first["prompt"]?.ToString() != "a smoke web cat" || first["seconds"]?.GetValue<int>() != 5 ||
                page["models"]?[1]?["id"]?.ToString() != VideoGen.Uncensored || page["encoders"]?.AsArray().Count != VideoGen.ModelIds.SelectMany(VideoGen.EncodersFor).Distinct().Count() ||
                page["models"]?[2]?["id"]?.ToString() != VideoGen.MiniMaxH3 || page["models"]?[2]?["note"]?.ToString().Contains("US, EU, UK") != true ||
                page["recommended"]?[VideoGen.Uncensored]?.ToString() != VideoGen.RecommendedEncoder(VideoGen.Uncensored).Name || page["settings"]?["encoder"]?.ToString() != VideoGen.Models[1].Name ||
                page["modes"]?["quality"]?["compression"]?.GetValue<int>() != VideoGen.QualityCompression || page["settings"]?["split"]?.GetValue<bool>() != false)
                return Fail("the page: " + (await Call("/api/videos")).Body?.ToJsonString());
            // a sent storyboard: its stills by shot, a generate that would drop it refused, Reset clears it
            var (planWas, splitWas) = (_settings.VideoGen.UsePlanner, _settings.VideoGen.SplitShots);
            var still = Path.Combine(smokeVideos, "smoke-still.png");
            File.WriteAllBytes(still, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAcAAAADCAIAAADQoYKSAAAAEUlEQVR4nGNocFDARAwkiAIAZqASYVoVAr8AAAAASUVORK5CYII="));
            VideoGen.SaveStoryboard(VideoGen.StoryboardsFolder, "a smoke board", 10, [new VideoShot(5, "one"), new VideoShot(5, "two", true, still)]);
            (_settings.VideoGen.Prompt, _settings.VideoGen.Seconds, _settings.VideoGen.FirstFrame, _settings.VideoGen.UsePlanner, _settings.VideoGen.SplitShots) = ("a smoke board", 10, still, true, true);
            var board = (await Call("/api/videos")).Body?["settings"]?["storyboard"];
            if (board?["shots"]?.AsArray().Count != 2 || board["locked"]?["split"]?.GetValue<bool>() != true || board["locked"]?["model"] is not null ||
                board["shots"]![1]!["still"]?.ToString() is not { } stillUrl || (int)(await http.GetAsync($"http://127.0.0.1:{port}{stillUrl}")).StatusCode != 200 || (int)(await http.GetAsync($"http://127.0.0.1:{port}/api/videos/boardstill?i=2")).StatusCode != 404)
                return Fail($"the sent storyboard: {board}");
            if (await Call("/api/videos/generate", new { settings = new { prompt = "something else" }, keepFrame = true }) is not (409, _) ||
                await Call("/api/videos/generate", new { settings = new { prompt = "a smoke board", split = false }, keepFrame = true }) is not (409, _) ||
                await Call("/api/videos/generate", new { settings = new { prompt = "a smoke board" } }) is not (409, _)) // the first frame dropped
                return Fail("a generate that drops the storyboard was not refused");
            if ((await Call("/api/videos/boardreset", new { })).Status != 200 || (await Call("/api/videos")).Body?["settings"]?["storyboard"] is not null || _settings.VideoGen.FirstFrame != "")
                return Fail("Reset left the storyboard");
            (_settings.VideoGen.UsePlanner, _settings.VideoGen.SplitShots) = (planWas, splitWas);

            if (await Bytes(mp4, null) is not (200, null, "bytes", "video/mp4", 1000))
                return Fail("the whole file: " + await Bytes(mp4, null));
            if (await Bytes(mp4, "bytes=0-99") is not (206, "bytes 0-99/1000", _, _, 100))
                return Fail("bytes=0-99: " + await Bytes(mp4, "bytes=0-99"));
            if (await Bytes(mp4, "bytes=900-") is not (206, "bytes 900-999/1000", _, _, 100))
                return Fail("bytes=900-: " + await Bytes(mp4, "bytes=900-"));
            using (var dl = await http.GetAsync($"http://127.0.0.1:{port}/api/videos/file?download=1&path=" + Uri.EscapeDataString(mp4)))
                if ((int)dl.StatusCode != 200 || dl.Content.Headers.ContentDisposition is not { DispositionType: "attachment" } cd || cd.FileNameStar != Path.GetFileName(mp4)
                    || (await dl.Content.ReadAsByteArrayAsync()).Length != 1000)
                    return Fail("the download: " + dl.StatusCode + " " + dl.Content.Headers.ContentDisposition);
            if (await Bytes(mp4, "bytes=5000-") is not (416, "bytes */1000", _, _, 0))
                return Fail("bytes=5000-: " + await Bytes(mp4, "bytes=5000-"));
            foreach (var path in new[] { outside, Path.Combine(smokeVideos, "..", "smoke-videos-outside.mp4"), Path.Combine(smokeVideos, "frames", "x.mp4"), "smoke-web.mp4", "" })
                if ((await Bytes(path, null)).Status != 404)
                    return Fail($"{path} was not 404");

            if (await Call("/api/videos/generate", new { settings = new { prompt = "a web cat", seconds = 99, fps = 0, seed = 11, aspect = "4:3" } }) is not (400, _))
                return Fail("an unknown aspect was not 400");
            if ((await Call("/api/videos/generate", new { settings = new { prompt = "a web cat", mode = "slow" } })).Status != 400 || (await Call("/api/videos/generate", new { settings = new { prompt = "a web cat", model = "other" } })).Status != 400)
                return Fail("an unknown mode or model was not 400");
            if (await Call("/api/videos/generate", new { settings = new { prompt = "a web cat", seconds = 99, fps = 0, seed = 11, model = "", encoder = VideoGen.Models[1].Name, split = true, plan = false, onTwos = false, mode = "quality", strength = 5, compression = 150.4 }, firstFrame = Convert.ToBase64String(png) }) is not (200, { } queued) || queued["queued"]?.GetValue<int>() != 1)
                return Fail("generate with a first frame");
            if (!File.Exists(_settings.VideoGen.FirstFrame) || await Call("/api/videos") is not (200, { } kept) || kept["settings"]?["firstFrame"]?["url"] is null)
                return Fail("the sent first frame was not kept for the page: " + _settings.VideoGen.FirstFrame);
            using (var thumb = await http.GetAsync($"http://127.0.0.1:{port}/api/videos/frame"))
                if ((int)thumb.StatusCode != 200 || (await thumb.Content.ReadAsByteArrayAsync()).Length != new FileInfo(_settings.VideoGen.FirstFrame).Length)
                    return Fail("the kept first frame's bytes: " + thumb.StatusCode);
            if (_settings.VideoGen is not { Mode: "quality", FrameStrength: 1.0, Compression: 100, TextEncoder: "", SplitShots: false, UsePlanner: false })
                return Fail("the page's look and encoder were not saved (strength clamped to 1, compression to 100, the recommended encoder as \"\"; the planner off, so no split)");
            _settings.VideoGen.UsePlanner = true;
            if (await Call("/api/videos/status") is not (200, { } busy) || busy["busy"]?.GetValue<bool>() != true || busy["queue"]?[0]?["prompt"]?.ToString() != "a web cat" || busy["queue"]?[0]?["seed"]?.GetValue<long>() != 11)
                return Fail("the status while queued: " + (await Call("/api/videos/status")).Body?.ToJsonString());
            if ((await Call("/api/videos/unqueue", new { index = 5 })).Status != 404 || (await Call("/api/videos/unqueue", new { index = 0 })).Status != 404)
                return Fail("unqueue of an unknown or running index was not 404");
            for (var i = 0; i < 100 && VideoBusy; i++)
                await Task.Delay(100);
            if (VideoBusy)
                return Fail("the job never finished: " + VideoState.Status);
            var saved = (await Call("/api/videos")).Body?["gallery"]?.AsArray().FirstOrDefault(g => g?["seed"]?.GetValue<long>() == 11);
            if (saved is null || saved["prompt"]?.ToString() != "a web cat" || saved["seconds"]?.GetValue<int>() != 20 || saved["fps"]?.GetValue<int>() != 1)
                return Fail("the saved job (seconds clamped to 20, fps to 1): " + saved?.ToJsonString());
            lock (fake.Calls)
                if (!fake.Calls.Contains("/upload/image"))
                    return Fail("the first frame was not uploaded");
            if (await Call("/api/videos/delete", new { path = saved["path"]!.ToString() }) is not (200, _) || File.Exists(saved["path"]!.ToString()) || File.Exists(Path.ChangeExtension(saved["path"]!.ToString(), ".json")))
                return Fail("delete");
            if ((await Call("/api/videos/delete", new { path = outside })).Status != 404 || !File.Exists(outside))
                return Fail("delete outside the folder was not 404");

            // the gallery's Upscale: a "-1080p" copy with the sidecar beside the original; a second one is 409, outside the folder 404
            _videoUpscaleForSmoke = (src, output, ct) => File.WriteAllBytesAsync(output, [.. File.ReadAllBytes(src), 7], ct);
            try
            {
                var copy = Path.Combine(smokeVideos, "smoke-web-1080p.mp4");
                if ((await Call("/api/videos/upscale", new { path = mp4 })).Status != 202)
                    return Fail("upscale did not start");
                for (var i = 0; i < 100 && _vidUpscaling is not null; i++)
                    await Task.Delay(50);
                if (!File.Exists(copy) || new FileInfo(copy).Length != 1001 || !File.Exists(Path.ChangeExtension(copy, ".json")) || new FileInfo(mp4).Length != 1000)
                    return Fail($"upscale: copy {File.Exists(copy)}, its sidecar {File.Exists(Path.ChangeExtension(copy, ".json"))}, original {new FileInfo(mp4).Length} bytes");
                if (await Call("/api/videos/upscale", new { path = mp4 }) is not (409, { } again) || again["error"]?.ToString() != "This video is already upscaled to 1080p."
                    || (await Call("/api/videos/upscale", new { path = outside })).Status != 404)
                    return Fail("a second upscale was not 409, or outside the folder not 404");
                // 4K is its own copy, "-4k"; an upscaled copy isn't upscaled again
                var fourK = Path.Combine(smokeVideos, "smoke-web-4k.mp4");
                if ((await Call("/api/videos/upscale", new { path = mp4, height = 2160 })).Status != 202)
                    return Fail("upscale to 4K did not start");
                for (var i = 0; i < 100 && _vidUpscaling is not null; i++)
                    await Task.Delay(50);
                if (!File.Exists(fourK) || (await Call("/api/videos/upscale", new { path = copy, height = 2160 })).Status != 409)
                    return Fail($"upscale to 4K: copy {File.Exists(fourK)}, or an upscaled copy upscaled again");
                foreach (var f in new[] { copy, fourK })
                {
                    File.Delete(f);
                    File.Delete(Path.ChangeExtension(f, ".json"));
                }
            }
            finally { _videoUpscaleForSmoke = null; }

            if ((await Call("/api/videos/setup", new { action = "other" })).Status != 400)
                return Fail("an unknown setup step was not 400");
            if ((await Call("/api/videos/setup", new { action = "model", model = "other" })).Status != 400 || (await Call("/api/videos/setup", new { action = "file", name = "none.safetensors" })).Status != 400)
                return Fail("setup sheet: an unknown model or an unneeded file was not 400");
            var modelWas = _settings.VideoGen.Model;
            if (await Call("/api/videos/setup", new { action = "model", model = VideoGen.MiniMaxH3 }) is not (200, { } picked) || _settings.VideoGen.Model != VideoGen.MiniMaxH3
                || picked["items"]?.AsArray().Count(i => i?["kind"]?.ToString() == "file") != VideoSetupNeeded().Count(i => i.Kind == "file"))
                return Fail("setup sheet: picking MiniMax H3 didn't save it or list its files");
            await Call("/api/videos/setup", new { action = "model", model = modelWas });
            if ((await Call("/api/videos/setup", new { action = "token", token = "  " })).Status != 400)
                return Fail("a blank token was not 400");
            var tokenReply = await http.PostAsync($"http://127.0.0.1:{port}/api/videos/setup", new StringContent("""{"action":"token","token":"hf_web_test"}""", System.Text.Encoding.UTF8, "application/json"));
            var tokenText = await tokenReply.Content.ReadAsStringAsync();
            if ((int)tokenReply.StatusCode != 200 || tokenText.Contains("hf_web_test") || ApiKeys.Get("HF_TOKEN") != "hf_web_test")
                return Fail($"the token: {(int)tokenReply.StatusCode} {tokenText}, saved {ApiKeys.Get("HF_TOKEN") == "hf_web_test"}");
            return true;
        }
        finally
        {
            if (before is not null && label is not null)
                ApiKeys.Save("HF_TOKEN", label, before);
            if (!hadHf || before is null)
                ApiKeys.Remove("HF_TOKEN", "Hugging Face");
            (_videoRunnerForSmoke, _videoRestoreForSmoke, _videoEngineForSmoke, ComfyRunner.DelayOverride) = (null, null, engineSeam, null);
            VideoGen.VideosFolderOverride = null;
            _settings.VideoGen = JsonSerializer.Deserialize<VideoGenSettings>(settingsBefore)!;
            _settings.Save();
            foreach (var dir in new[] { engineFolder, models, smokeVideos })
                try { Directory.Delete(dir, true); } catch (DirectoryNotFoundException) { }
            File.Delete(outside);
        }
    }
}
