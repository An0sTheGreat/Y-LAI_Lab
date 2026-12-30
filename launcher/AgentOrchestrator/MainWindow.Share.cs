using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AgentOrchestrator;

// Settings > Connections > Share models with my other PCs (ModelShare.cs, docs/superpowers/specs/2026-11-19-share-models-design.md).
// Primary PC: the switch starts llama-server in router mode on 127.0.0.1:ModelShare.ChatPort (the share key from ApiKeys
// under ModelShare.OwnKeyEnv), with <data>\share\models.ini written from the local chat GGUFs on each start, and the ImageShare
// server on ModelShare.ImagePort (which proxies /v1/ to llama-server). ImageShare binds this PC's Tailscale IPv4 and the code
// carries that fixed address. llama-server restarts after a backoff (ModelShare.Backoff) when it exits while on;
// both stop when the switch goes off or the app closes. Other PC: Connect checks a connection code against
// ModelShare.ChatUrl's /models and keeps its host
// (AppSettings.ShareHost) and key (ApiKeys, ModelShare.KeyEnv); the Remote API page then lists "Primary PC". Connect (and
// Copy presets) also copies the primary PC's model presets for its shared models (GET /share/presets, ModelShare.PresetsJson).
public partial class MainWindow
{
    private Process? _shareProcess;
    private ImageShare.Server? _imageShare; // the images half, on ModelShare.ImagePort; it keeps running across llama-server restarts
    private volatile List<ModelShare.SharedModel> _sharedModels = []; // the models.ini of the last launch: /share/presets lists their presets
    private int _shareGeneration, _shareFailures; // a new generation for every launch and stop: stale exits and restarts are ignored
    private string _shareState = "Off"; // off: why; on: llama-server's state ("" = running)
    private IPAddress? _shareIp; // while sharing: the Tailscale address ImageShare binds
    private const string ShareLabel = "Primary PC"; // the name of the key Connect saves under ModelShare.KeyEnv
    // Asleep: llama-server stopped after ShareIdle with no request that loads a model; ImageShare stays up, answers the model list
    // (_shareAsleepModels: the router's own, every model unloaded) and starts llama-server again for anything else.
    internal static TimeSpan ShareIdle = TimeSpan.FromHours(1);
    private volatile bool _shareAsleep;
    private volatile string? _shareAsleepModels;
    private Task? _shareWaking;

    private void InitShare()
    {
        var idle = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        idle.Tick += (_, _) => SleepShareIfIdle();
        idle.Start();
        RemoteCatalog.ShareHost = _settings.ShareHost;
        ShareNote(_settings.ShareHost.Length > 0 ? $"Connected to {_settings.ShareHost}" : "");
        if (_settings.ShareHost.Length > 0)
            Forget(RefreshPrimaryVideoAsync()); // the first chat after a start can make videos on the primary PC
        if (_settings.ShareModels)
            StartShare();
        else
            RefreshShare();
        InitTailnet(); // PCs on the same Tailscale account connect by themselves (MainWindow.Tailnet.cs)
    }

    private async void ShareToggle_Click(object sender, RoutedEventArgs e)
    {
        if (ShareToggle.IsChecked != true)
        {
            StopShare();
            _shareState = "Off";
            SaveShare(false);
            return;
        }
        if (ConnectedToPrimary && !_syncOffline ? !await TakeOverPrimaryAsync() : !await FreshPrimaryStoreAsync())
        {
            RefreshShare();
            return;
        }
        StartShare();
    }

    // Sharing turned on in Local mode, not taking over a primary that answers: a store whose records came from another primary
    // describes that network's Synced setup, not this PC's live Local stores, so its scans as the primary would tombstone every
    // synced feed and skill missing here on every device that pairs. It starts empty instead (records.json kept aside as a backup):
    // its scans only add. Deletions made on the old network are forgotten, so a pairing device may bring those items back.
    // Synced and still connected (so its primary is not answering): refused, or there would be two primaries.
    private async Task<bool> FreshPrimaryStoreAsync(string? folder = null)
    {
        if (UsesPrimary && ConnectedToPrimary)
        {
            Toast($"{PrimaryLabel} (the primary) isn't answering. Make this PC the primary once it's back, or disconnect from it first.", "#F7C873");
            return false;
        }
        if (UsesPrimary || _sync.PrimaryName.Length == 0 || _sync.PrimaryName == Environment.MachineName)
            return true;
        folder ??= Path.Combine(AppSettings.DataRoot, "sync");
        if (!await _syncOne.WaitAsync(TimeSpan.FromSeconds(10)))
        {
            Toast("A sync is running; try again in a moment", "#FF667A");
            return false;
        }
        try
        {
            if (!await _storesOne.WaitAsync(TimeSpan.FromSeconds(10)))
            {
                Toast("A sync is running; try again in a moment", "#FF667A");
                return false;
            }
            try
            {
                var file = Path.Combine(folder, "records.json");
                if (File.Exists(file))
                    File.Move(file, file + ".before-primary-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                _sync = SyncStore.Open(folder);
                _sync.Save();
                Log("Sync: this PC is now the primary; the records from its old primary were set aside");
                return true;
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                Toast("Could not make this PC the primary: " + x.Message, "#FF667A");
                return false;
            }
            finally { _storesOne.Release(); }
        }
        finally { _syncOne.Release(); }
    }

    // Changing the primary (SYNCED-BUILD.md, option A), asked first: the old primary's synced setup comes here (one full sync), and
    // this PC's own setup is kept as its Local profile. The store keeps its records; its first answer as the primary mints a new
    // epoch (SyncStore.Exchange), so every device sends and pulls everything again. The old primary steps down when it next pairs.
    // Refused in Local mode: its sync store still holds the Synced records, so its scans as the primary would tombstone every synced
    // feed and skill not in its Local stores. confirmed: the question already answered (StoreSyncSmoke).
    private string PrimaryLabel => _sync.PrimaryName.Length > 0 ? _sync.PrimaryName : _settings.ShareHost;

    private async Task<bool> TakeOverPrimaryAsync(bool confirmed = false)
    {
        if (!UsesPrimary)
        {
            Toast("Switch this PC to Synced first, then make it the primary", "#F7C873");
            return false;
        }
        var name = PrimaryLabel;
        if (!confirmed && AskDialog("Make this PC the primary?", $"{name}'s synced setup is copied here first; this PC's own setup is kept as its Local profile.", "Make primary") is null)
            return false;
        ShareToggle.IsEnabled = false;
        try
        {
            var synced = _syncedAt;
            await SyncNowAsync();
            if (_syncedAt == synced) // only a whole exchange stamps it: not run (Frozen, a first join not kept) or refused (401, 426, 503...)
            {
                Toast($"{name}'s synced setup could not be copied here, so this PC was not made the primary", "#FF667A");
                return false;
            }
            if (!await KeepLocalAsync())
            {
                Toast("This PC's own setup could not be kept as its Local profile, so it was not made the primary", "#FF667A");
                return false;
            }
            return true;
        }
        finally { ShareToggle.IsEnabled = true; }
    }

    private void StartShare()
    {
        // Wanted on from here: a start that fails (Tailscale not up yet at boot, the port still held by the app that just quit,
        // llama-server being replaced) keeps the switch on and tries again (ShareRetry); only the switch turns it off.
        SaveShare(true);
        if (!File.Exists(LauncherLogic.LlamaServerPath))
        {
            ShareRetry("llama-server is not installed: download it under Model runtime");
            return;
        }
        if ((_shareIp = ModelShare.TailscaleIp()) is null)
        {
            ShareRetry("Tailscale is not connected: sign in to Tailscale");
            return;
        }
        // The saved key, read from the store itself (not the environment, which can hold another value), so the same key
        // serves across restarts; a new one only when none can be read.
        if (ApiKeys.Get(ModelShare.OwnKeyEnv) is { Length: > 0 } saved)
            Environment.SetEnvironmentVariable(ModelShare.OwnKeyEnv, saved);
        else
            ApiKeys.Save(ModelShare.OwnKeyEnv, "Default", ModelShare.NewKey());
        _shareFailures = 0;
        SaveShare(true);
        LaunchShare(++_shareGeneration, asleep: true); // llama-server waits for the first PC that uses a model
    }

    // asleep: everything but llama-server itself, which WakeShare starts when another PC first uses a model.
    private async void LaunchShare(int generation, bool asleep = false)
    {
        _shareAsleep = asleep;
        _shareState = asleep ? "Starting…" : "Starting llama-server…";
        RefreshShare();
        var presets = _settings.ModelPresets.ToList();
        var models = await Task.Run(() => ModelShare.LocalModels(_settings.ModelsFolder, LauncherLogic.HubCache(), WorkerConfigForShare(), presets, ModelShare.ReadOverrides()));
        if (generation != _shareGeneration)
            return;
        // a router a previous app left running holds the port with the models.ini it read at its start: it goes first, and
        // a port still taken (another program) is reported, not started over (the new router would sit there unbound)
        var (portTaken, stopped) = await Task.Run(() =>
        {
            var pids = new List<int>();
            foreach (var old in LauncherLogic.ShareRouters(ModelShare.IniPath))
                using (old)
                    try
                    {
                        old.Kill(entireProcessTree: true);
                        old.WaitForExit(5000);
                        pids.Add(old.Id);
                    }
                    catch (Exception x) when (x is InvalidOperationException or Win32Exception) { } // gone already, or not ours to stop
            return (System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == ModelShare.ChatPort), pids);
        });
        foreach (var pid in stopped)
            Log($"Share models: stopped a leftover llama-server router (pid {pid})");
        if (generation != _shareGeneration)
            return;
        if (portTaken)
        {
            StopShare();
            ShareRetry($"Failed: port {ModelShare.ChatPort} is in use by another program");
            return;
        }
        _sharedModels = models;
        var info =new ProcessStartInfo(LauncherLogic.LlamaServerPath) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "--host", "127.0.0.1", "--port", $"{ModelShare.ChatPort}", "--api-key", Environment.GetEnvironmentVariable(ModelShare.OwnKeyEnv) ?? "",
                     "--models-preset", ModelShare.IniPath, "--models-max", "1" })
            info.ArgumentList.Add(arg);
        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        try
        {
            Directory.CreateDirectory(ModelShare.Folder);
            File.WriteAllText(ModelShare.IniPath, ModelShare.Ini(models));
            StartImageShare(_shareIp!, ModelShare.ImagePort);
            if (asleep)
            {
                process.Dispose();
                _shareAsleepModels = null; // the list is built from these models until llama-server has run
                _shareState = "Waiting: llama-server starts when another PC uses a model";
                RefreshShare();
                Log($"Share models: {models.Count} models on Tailscale at {_shareIp}:{ModelShare.ImagePort}; llama-server starts when another PC uses one");
                return;
            }
            process.Start();
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or SocketException)
        {
            process.Dispose();
            StopShare();
            ShareRetry("Failed: " + x.Message);
            return;
        }
        var started = DateTime.Now;
        _shareProcess = process;
        Log($"Share models: llama-server (pid {process.Id}) on 127.0.0.1:{ModelShare.ChatPort}, {models.Count} models, on Tailscale at {_shareIp}:{ModelShare.ImagePort}");
        _shareState = "";
        RefreshShare();
        process.Exited += (_, _) => Dispatcher.InvokeAsync(async () =>
        {
            if (generation != _shareGeneration)
                return;
            var code = process.ExitCode;
            (_shareProcess, _shareFailures) = (null, DateTime.Now - started > TimeSpan.FromMinutes(1) ? 0 : _shareFailures);
            var wait = ModelShare.Backoff(_shareFailures++);
            var next = ++_shareGeneration;
            _shareState = $"llama-server exited with code {code} (restarting in {wait.TotalSeconds:0} s)";
            RefreshShare();
            await Task.Delay(wait);
            if (next == _shareGeneration && _settings.ShareModels)
                LaunchShare(next);
        });
    }

    // <data>\worker-config.json, where this PC's workers keep their load options; null when missing or unreadable.
    private static System.Text.Json.Nodes.JsonNode? WorkerConfigForShare()
    {
        try { return System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(AppSettings.DataRoot, "worker-config.json"))); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    // Idempotent: the servers stop (llama-server by its own pid), and any pending restart is dropped.
    private void StopShare()
    {
        _imageShare?.Dispose();
        _imageShare = null;
        _shareGeneration++;
        _shareAsleep = false;
        KillShareProcess();
    }

    // Each minute: llama-server stops once no other PC has used a shared model for ShareIdle (MainWindow fields above).
    private async void SleepShareIfIdle()
    {
        if (!_settings.ShareModels || _shareAsleep || _shareProcess is null || _imageShare?.ChatIdleFor(ShareIdle) != true)
            return;
        var generation = _shareGeneration;
        var models = await AsleepModelsAsync();
        if (generation != _shareGeneration || _shareProcess is null || _imageShare?.ChatIdleFor(ShareIdle) != true)
            return;
        _shareAsleepModels = models;
        _shareAsleep = true; // first: a request during the kill wakes it instead of reaching the dying process
        _shareGeneration++; // its exit is not a crash to restart from
        KillShareProcess();
        _shareState = $"Asleep: unused for {ShareIdle.TotalMinutes:0} minutes · llama-server starts again when another PC uses a model";
        RefreshShare();
        Log($"Share models: llama-server stopped after {ShareIdle.TotalMinutes:0} minutes unused; it starts again when another PC uses a model");
    }

    // The router's model list as the other PCs read it while asleep: every model unloaded, so each shows the context it loads with.
    private static async Task<string?> AsleepModelsAsync()
    {
        try
        {
            using var http = SharedChatClient();
            var list = System.Text.Json.Nodes.JsonNode.Parse(await http.GetStringAsync("/v1/models"));
            foreach (var model in (list?["data"] as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>())
            {
                model.Remove("meta");
                if (model["status"] is System.Text.Json.Nodes.JsonObject status)
                    status["value"] = "unloaded";
            }
            return list?.ToJsonString();
        }
        catch (Exception x) when (x is HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException) { return null; }
    }

    // ImageShare's BeforeUpstream, on its thread: another PC's chat request waits while a video or picture holds this PC's GPU or its
    // restore runs (Strata, Basalt or the shared model coming back), and one for Strata or Basalt while that server starts, polled at
    // most 5 minutes; then it goes on (still down: the "not running" 502). No job and the server up: no wait at all.
    internal async Task ShareBeforeUpstreamAsync(string prefix, CancellationToken ct)
    {
        var until = DateTime.UtcNow + TimeSpan.FromMinutes(5);
        while (DateTime.UtcNow < until && (_videoOnGpu || ImageBusy || Volatile.Read(ref _restoring) > 0
            || prefix == Basalt.Prefix && _basaltState == "starting" || prefix == Strata.Prefix && _strataState == "starting"))
            await Task.Delay(500, ct);
    }

    // ImageShare's BeforeChat, on its thread. Asleep: the model list (other PCs ask every minute) is answered here and never wakes
    // it, nor waits on a wake (their 5 s timeout would count the primary gone); anything else starts llama-server and waits until
    // it answers (up to two minutes) before the request goes through.
    private async Task<ImageShare.Response?> ShareBeforeChatAsync(ImageShare.Request request)
    {
        var waking = _shareWaking is { IsCompleted: false } w ? w : null; // woken by another request a moment ago: not answering yet
        if (!_shareAsleep && waking is null)
            return null;
        if (request.Method is "GET" or "HEAD" && request.Path.TrimEnd('/') == "/v1/models")
            return new(200, _shareAsleepModels ?? JsonSerializer.Serialize(new
            {
                @object = "list",
                // --ctx-size as the router lists it: the other PCs read the context a model loads with from status.args
                data = _sharedModels.Select(m => new { id = m.Id, @object = "model", status = new { value = "unloaded",
                    args = m.Load?.Where(l => l.Key == "ctx-size").SelectMany(l => new[] { "--ctx-size", l.Value }).ToArray() ?? [] } })
            }));
        await (waking ?? await Dispatcher.InvokeAsync(WakeShare));
        return null;
    }

    private Task WakeShare()
    {
        if (_shareAsleep && _settings.ShareModels)
        {
            Log("Share models: another PC asked for a model; llama-server starts again");
            _shareFailures = 0;
            // the wait first: LaunchShare clears _shareAsleep at once, and a request in between must find a wake to wait on
            _shareWaking = Task.Run(async () =>
            {
                using var http = SharedChatClient();
                for (var until = DateTime.UtcNow.AddMinutes(2); DateTime.UtcNow < until; await Task.Delay(250))
                    try
                    {
                        using var reply = await http.GetAsync("/v1/models");
                        if (reply.IsSuccessStatusCode)
                            return;
                    }
                    catch (Exception x) when (x is HttpRequestException or TaskCanceledException) { }
            });
            LaunchShare(++_shareGeneration); // clears _shareAsleep
        }
        return _shareWaking ?? Task.CompletedTask;
    }

    // llama-server again with a new models.ini (ImageShare stays up): changed load options apply at its next load.
    private void RestartShareServer()
    {
        if (!_settings.ShareModels)
            return;
        _shareGeneration++; // its exit is not a crash to restart from
        KillShareProcess();
        _shareFailures = 0;
        LaunchShare(++_shareGeneration, asleep: _shareAsleep);
    }

    private void KillShareProcess()
    {
        if (_shareProcess is not { } process)
            return;
        _shareProcess = null;
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(3000);
        }
        catch (Exception x) when (x is InvalidOperationException or Win32Exception) { } // already gone
    }

    // Idempotent; the key is read on every request, so New key signs other PCs out at once. Also --image-share-loopback (App.xaml.cs).
    internal void StartImageShare(IPAddress ip, int port) =>
        _imageShare ??= new ImageShare.Server(ip, port, ModelShare.ChatPort, () => Environment.GetEnvironmentVariable(ModelShare.OwnKeyEnv) ?? "", ServeImageShareAsync)
            { Pair = ServePairAsync, Strata = StrataUpstream, Basalt = BasaltUpstream, MakeWay = () => GpuMakeWayAsync("a shared chat model"), BeforeChat = ShareBeforeChatAsync,
              BeforeUpstream = ShareBeforeUpstreamAsync };

    // On the server's thread: the model list scans the folder here; a generation runs on the UI thread like the page's own.
    private async Task<ImageShare.Response> ServeImageShareAsync(ImageShare.Request request, CancellationToken ct)
    {
        if (request.Path == ImageShare.UnloadPath)
        {
            await UnloadSharedChatModelsAsync(ct);
            await Dispatcher.InvokeAsync(() => { if (!ImageBusy) StopImageServer(); }); // the image models too, unless a picture is being made
            await StrataSweepAsync("Unload all on another PC"); // and every Strata
            await BasaltSweepAsync("Unload all on another PC"); // and every Basalt
            return new(200, "{}");
        }
        if (request.Path == ImageShare.ProfilePath)
            return await Dispatcher.InvokeAsync(() =>
            {
                if (request.Method == "POST")
                {
                    if (ImageShare.ParseProfile(System.Text.Encoding.UTF8.GetString(request.Body)) is not { } theirs)
                        return ImageShare.Error(400, "Not a profile");
                    if (ImageShare.ProfileSync(ProfileStamp, theirs.Changed) == "pull")
                    {
                        TakeProfile(theirs);
                        RecordProfile(ownTime: true); // a not-yet-updated PC's edit: the updated ones get it as the "profile" record
                    }
                }
                return new ImageShare.Response(200, ImageShare.ProfileJson(OwnProfile()));
            });
        if (request.Path == ImageShare.UsagePath)
            return await Dispatcher.InvokeAsync(() =>
            {
                if (_stats.Receive(System.Text.Encoding.UTF8.GetString(request.Body), Environment.MachineName) is not { } reply)
                    return ImageShare.Error(400, "Not a usage report");
                _stats.Save();
                RefreshProfile();
                return new ImageShare.Response(200, reply);
            });
        if (request.Path == ImageShare.PresetsPath)
            return await Dispatcher.InvokeAsync(() =>
            {
                if (request.Method == "POST") // the other PC saved or deleted one: this PC's presets are the one set both use
                {
                    if (ModelShare.ApplyPresetChange(_settings.ModelPresets, _sharedModels, System.Text.Encoding.UTF8.GetString(request.Body)) is { } refused)
                        return ImageShare.Error(400, refused);
                    _settings.Save();
                }
                return new ImageShare.Response(200, ModelShare.PresetsJson(_settings.ModelPresets.ToList(), _sharedModels));
            });
        if (request.Path == Strata.SharePath)
            return await ServeStrataAsync(request);
        if (request.Path == Basalt.SharePath)
            return await ServeBasaltAsync(request);
        if (request.Path == ImageShare.FeedsPath)
            return await await Dispatcher.InvokeAsync(() => ServeFeedsAsync(request)); // MainWindow.FeedSync.cs
        if (request.Path == ImageShare.MemoryPath)
            return await await Dispatcher.InvokeAsync(() => ServeMemoryAsync(request)); // MainWindow.MemorySync.cs
        if (request.Path == ImageShare.SkillsPath)
            return await Dispatcher.InvokeAsync(() => ServeSkills(request)); // MainWindow.SkillSync.cs
        if (request.Path == ImageShare.SyncPath)
            return await await Dispatcher.InvokeAsync(() => ServeSync(request)); // MainWindow.Sync.cs
        if (request.Path == ImageShare.LoadPath)
            return await Dispatcher.InvokeAsync(() => ServeShareLoad(request));
        if (request.Path == ImageShare.EstimatePath)
            return ImageShare.ServeEstimate(System.Text.Encoding.UTF8.GetString(request.Body), id => _sharedModels.FirstOrDefault(m => m.Id == id)?.Model,
                await (_gpuMemory ??= Task.Run(LauncherLogic.GpuMemoryBytes)));
        if (request.Path == ImageShare.ModelsPath)
            return new(200, ImageShare.ModelsJson(ImageShare.Models(ImageGen.ScanImages(ImageGen.ModelsRoot, await Dispatcher.InvokeAsync(() => ImageModelsFolders.Append(_settings.HubDownloadFolder).ToArray())).Models)));
        if (request.Path == ImageShare.VideoInfoPath)
        {
            var (ready, reason) = await Dispatcher.InvokeAsync(() => (VideoReady(out var why), why));
            var total = await (_gpuMemory ??= Task.Run(LauncherLogic.GpuMemoryBytes)) is long bytes ? bytes / (double)(1L << 30) : 0;
            return new(200, ImageShare.VideoJson(new ImageShare.VideoInfo(ready, reason, total, VideoGen.VramFixedGb, VideoGen.VramPerMpFrameGb, VideoGen.MaxSeconds)));
        }
        if (request.Path == ImageShare.VideoGeneratePath)
            return await await Dispatcher.InvokeAsync(() => GenerateVideoForShareAsync(request.Body, request.Progress!, ct));
        ImageSettings? asked;
        try { asked = JsonSerializer.Deserialize<ImageSettings>(request.Body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); }
        catch (JsonException) { asked = null; }
        return asked is null ? ImageShare.Error(400, "The body is not image settings JSON") : await await Dispatcher.InvokeAsync(() => GenerateForShareAsync(asked, request.Progress!, ct));
    }

    // GET /share/load?model=<id>: a shared model's saved load options (ModelShare.SavedOptions). POST: saves them as this PC's own
    // (<data>\share\overrides.json), then llama-server restarts with the new models.ini. On the UI thread: one save at a time.
    private ImageShare.Response ServeShareLoad(ImageShare.Request request)
    {
        var overrides = ModelShare.ReadOverrides();
        var config = WorkerConfigForShare();
        Dictionary<string, string>? Saved(string id) => _sharedModels.FirstOrDefault(m => m.Id == id) is { } m
            ? ModelShare.SavedOptions(m.Model, m.Id, config, _settings.ModelPresets, overrides) : null;
        if (request.Method == "GET")
            return Saved(System.Web.HttpUtility.ParseQueryString(request.Query)["model"] ?? "") is { } options
                ? new(200, ModelShare.LoadJson(options)) : ImageShare.Error(404, "No such shared model");
        var reply = ModelShare.SaveLoad(System.Text.Encoding.UTF8.GetString(request.Body), overrides, Saved);
        if (reply.Status != 200)
            return reply;
        try { File.WriteAllText(ModelShare.OverridesPath, JsonSerializer.Serialize(overrides)); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return ImageShare.Error(500, "Could not save the settings: " + x.Message); }
        Log("Share models: load options saved from another PC");
        RestartShareServer();
        return reply;
    }

    // The shared llama-server's loaded chat models, unloaded (its router's POST /models/unload); best effort: a failure leaves
    // them and the generation's own Low VRAM retry and memory message follow. The ids it unloaded.
    private static async Task<List<string>> UnloadSharedChatModelsAsync(CancellationToken ct)
    {
        var unloaded = new List<string>();
        try
        {
            using var http = SharedChatClient();
            using var list = System.Text.Json.JsonDocument.Parse(await http.GetStringAsync("/models", ct));
            foreach (var model in list.RootElement.GetProperty("data").EnumerateArray())
                if (model.TryGetProperty("status", out var status) && status.TryGetProperty("value", out var value) && value.GetString() is "loaded" or "loading"
                    && model.GetProperty("id").GetString() is { } id)
                {
                    (await http.PostAsync("/models/unload", System.Net.Http.Json.JsonContent.Create(new { model = id }), ct)).Dispose();
                    unloaded.Add(id);
                }
        }
        catch (Exception x) when (x is System.Net.Http.HttpRequestException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException or TaskCanceledException) { }
        return unloaded;
    }

    // The shared llama-server loads id again (its router's POST /models/load); best effort: the next chat request loads it anyway.
    private static async Task LoadSharedChatModelAsync(string id)
    {
        try
        {
            using var http = SharedChatClient();
            (await http.PostAsync("/models/load", System.Net.Http.Json.JsonContent.Create(new { model = id }))).Dispose();
        }
        catch (Exception x) when (x is System.Net.Http.HttpRequestException or InvalidOperationException or TaskCanceledException) { }
    }

    private static System.Net.Http.HttpClient SharedChatClient()
    {
        var http = new System.Net.Http.HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{ModelShare.ChatPort}"), Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Authorization = new("Bearer", Environment.GetEnvironmentVariable(ModelShare.OwnKeyEnv) ?? "");
        return http;
    }

    // One generation for the other PC through the Images page's job (409 while one runs), in a temp folder that is deleted after.
    // progress: this request's {"progress","status"} line (ImageShare.Request.Progress, its heartbeat reads it off the UI thread).
    private async Task<ImageShare.Response> GenerateForShareAsync(ImageSettings asked, System.Runtime.CompilerServices.StrongBox<string?> progress, CancellationToken ct)
    {
        ScanImageFolder();
        if (ImagesView.Children.Count == 0)
            BuildImagesPage();
        if (ImageBusy)
            return ImageShare.Error(409, "Busy generating another picture");
        if (ImageShare.Resolve(asked.RecipeId, _imgLocal) is not var (recipe, local))
            return ImageShare.Error(400, $"No such model: {asked.RecipeId}");
        var run = ImageShare.Run(asked, recipe, local);
        if (run.Prompt.Length == 0)
            return ImageShare.Error(400, "The prompt is empty");
        var fraction = 0.0;
        _imgStatusTap = (text, done) => progress.Value = ImageShare.ProgressJson(fraction = done ?? fraction, text);
        List<ImageShare.Picture>? pictures;
        _chatPicture = true; // another PC's chat waits for the model it pushes off: Strata or Basalt comes back as for this PC's chat picture
        // the GPU for the picture: the shared chat models leave (the next chat request loads its model again)
        try { pictures = await GenerateInTempAsync(run, "another PC", async c => _restoreShared ??= (await UnloadSharedChatModelsAsync(c)).FirstOrDefault(), ct); }
        finally { (_imgStatusTap, _chatPicture) = (null, false); }
        return pictures is null ? ImageShare.Error(500, _imgStatus.Text) : new(200, ImageShare.PicturesJson(pictures));
    }

    // One video for another PC on this PC's own queue (after any videos and pictures ahead of it), rendered into a temp folder that is
    // deleted once its bytes are read: never in the Videos gallery. ct (the other PC hanging up) takes this job alone out of the queue.
    private async Task<ImageShare.Response> GenerateVideoForShareAsync(byte[] body, System.Runtime.CompilerServices.StrongBox<string?> progress, CancellationToken ct)
    {
        ImageShare.VideoAsk? asked;
        try { asked = JsonSerializer.Deserialize<ImageShare.VideoAsk>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web)); }
        catch (JsonException) { asked = null; }
        if (asked is null)
            return ImageShare.Error(400, "The body is not a video job");
        if (!VideoReady(out var reason))
            return ImageShare.Error(409, reason);
        if ((asked.Prompt ?? "").Trim().Length == 0)
            return ImageShare.Error(400, "The prompt is empty");
        var folder = Path.Combine(Path.GetTempPath(), $"AgentOrchestrator-share-video-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(folder);
            var aspect = VideoGen.Aspects.Contains(asked.Aspect) ? asked.Aspect : "16:9";
            var mp = VideoGen.ClampMegapixels(asked.Megapixels);
            var (w, h) = VideoGen.AspectSize(aspect);
            string? frame = null;
            if (asked.FirstFrame is { Length: > 0 } frameBase64)
            {
                var ext = Path.GetExtension(asked.FirstFrameName ?? "").TrimStart('.').ToLowerInvariant(); // never the caller's name in a path
                frame = Path.Combine(folder, "first-frame." + (ext is "png" or "jpg" or "jpeg" or "webp" ? ext : "png"));
                try { await File.WriteAllBytesAsync(frame, Convert.FromBase64String(frameBase64), ct); }
                catch (FormatException) { return ImageShare.Error(400, "The first frame is not base64"); }
                try // the workflow scales the frame itself to the megapixels
                {
                    using var read = File.OpenRead(frame);
                    var decoded = System.Windows.Media.Imaging.BitmapFrame.Create(read, System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation, System.Windows.Media.Imaging.BitmapCacheOption.None);
                    (w, h) = (decoded.PixelWidth, decoded.PixelHeight);
                }
                catch (Exception x) when (x is NotSupportedException or FileFormatException or ArgumentException or IOException) { } // ComfyUI says what it makes of it
            }
            var seed = asked.Seed >= 0 ? asked.Seed : Random.Shared.NextInt64(1L << 48); // chosen here, so the reply can carry it
            var plan = asked.Plan ?? _settings.VideoGen.UsePlanner;
            var split = (asked.Split ?? _settings.VideoGen.SplitShots) && plan;
            var job = new VideoJob(asked.Prompt!.Trim(), asked.Negative ?? "", frame, Math.Clamp(asked.Seconds, VideoGen.MinSeconds, VideoGen.MaxSecondsFor(split)),
                Math.Clamp(asked.Fps, 1, 60), seed, aspect, mp);
            Task<string>? mine = null;
            int Mine() => _videoQueue.FindIndex(v => v.OutFolder == folder); // its folder is its own; -1 while it is planned
            void Tap() => progress.Value = Mine() is var at && at > 0
                ? ImageShare.ProgressJson(0, "Waiting for the video ahead…") : ImageShare.ProgressJson(VideoState.Percent / 100, VideoState.Status);
            VideoChanged += Tap;
            try
            {
                mine = EnqueuePlannedVideoAsync(job, forChat: false, ct, folder, split, asked.Replan, plan); // planned here as this PC's own are
                Tap();
                using var drop = ct.Register(() => Dispatcher.BeginInvoke(() => // a waiting job leaves the queue; the running one ends in the run (QueuedVideo.Gone)
                {
                    if (Mine() is > 0 and var i)
                        UnqueueVideo(i);
                }));
                var mp4 = await mine;
                var (width, height) = VideoGen.ScaledSize(w, h, mp);
                var bytes = await File.ReadAllBytesAsync(mp4, ct);
                return new(200, await Task.Run(() => ImageShare.VideoJson(new ImageShare.VideoResult(Convert.ToBase64String(bytes), seed, width, height)))); // off the UI thread: tens of MB
            }
            catch (ComfyException x) { return ImageShare.Error(500, x.Message); }
            finally { VideoChanged -= Tap; }
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) // its message names this PC's folders: logged here, not sent
        {
            Log("Video for another PC: " + x.Message);
            return ImageShare.Error(500, "The primary PC could not read or write the video's files");
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
    }

    // One picture job for another PC or an app (forWhom, on the status line) in a temp folder deleted after; ct cancels it, freeGpu runs first.
    // Null when it failed or was cancelled: RunImageJob showed which on the status line ("Failed: …" or "Cancelled").
    private async Task<List<ImageShare.Picture>?> GenerateInTempAsync(ImageSettings run, string forWhom, Func<CancellationToken, Task> freeGpu, CancellationToken ct)
    {
        var folder = Path.Combine(Path.GetTempPath(), $"AgentOrchestrator-share-{Guid.NewGuid():N}");
        List<ImageShare.Picture>? reply = null;
        try
        {
            await RunImageJob(async jobCt =>
            {
                using var stop = ct.Register(CancelImageGen);
                ImageStatus($"Generating for {forWhom}…", indeterminate: true);
                await freeGpu(jobCt);
                var pictures = new List<ImageShare.Picture>();
                foreach (var (written, _, seed) in (await GenerateLocalAsync(run, folder, null, jobCt)).Where(f => File.Exists(f.Written)))
                    pictures.Add(new(Convert.ToBase64String(await File.ReadAllBytesAsync(written, jobCt)), seed));
                reply = pictures;
                ImageStatus($"Done for {forWhom} · seed {run.Seed}", 1);
            });
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
        return reply;
    }

    // A start that failed: the reason shows, the switch stays on, and the start runs again in ShareRetryDelay (unless the
    // switch was turned off, or another start began, meanwhile).
    internal static TimeSpan ShareRetryDelay = TimeSpan.FromSeconds(30);
    private void ShareRetry(string why)
    {
        _shareState = $"{why} · trying again in {ShareRetryDelay.TotalSeconds:0} s";
        RefreshShare();
        Log("Share models: " + why);
        var generation = _shareGeneration;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = ShareRetryDelay };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_settings.ShareModels && generation == _shareGeneration && _shareProcess is null)
                StartShare();
        };
        timer.Start();
    }

    private void SaveShare(bool on)
    {
        _settings.ShareModels = on;
        _settings.Save();
        RefreshShare();
    }

    private void RefreshShare()
    {
        ShareToggle.IsChecked = _settings.ShareModels;
        ShareTitleText.Text = _settings.ShareModels ? "★ This PC is the primary" : "This PC is the primary";
        var tailscale = _settings.ShareModels && _shareIp is { } at && _imageShare is not null ? at.ToString() : null;
        var online = tailscale is null ? "" : $"Online on Tailscale at {tailscale}, a fixed address: the connection code stays the same when sharing restarts. " +
              "The first time, Windows may ask to allow \"Y-LAI Lab\" through the firewall: allow it";
        ShareStateText.Text = _settings.ShareModels ? string.Join(" · ", new[] { online, _shareState }.Where(t => t.Length > 0)) : _shareState;
        var key = Environment.GetEnvironmentVariable(ModelShare.OwnKeyEnv);
        var host = key is { Length: > 0 } ? tailscale : null;
        ShareCodePanel.Visibility = host is null ? Visibility.Collapsed : Visibility.Visible;
        ShareCodeBox.Text = host is null ? "" : ModelShare.Code(host, key!);
        RefreshModeSwitch(); // the primary's badge, or the switch
    }

    private void ShareCopy_Click(object sender, RoutedEventArgs e) => CopyToClipboard(ShareCodeBox.Text, "Connection code copied", "No connection code yet");

    // A new key signs the other PCs out: the server restarts with it.
    private void ShareNewKey_Click(object sender, RoutedEventArgs e)
    {
        ApiKeys.Save(ModelShare.OwnKeyEnv, "Default", ModelShare.NewKey());
        if (_settings.ShareModels)
        {
            StopShare();
            _shareFailures = 0;
            LaunchShare(++_shareGeneration, asleep: true); // the other PCs are signed out until they have the new code
        }
        RefreshShare();
        Toast("New key: other PCs need the new connection code");
    }

    private void ShareNote(string text, bool error = false)
    {
        ShareConnectState.Text = text;
        if (error)
            ShareConnectState.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x66, 0x7A));
        else
            ShareConnectState.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
    }

    private async void ShareConnect_Click(object sender, RoutedEventArgs e)
    {
        if (ModelShare.ParseCode(ShareCodeInput.Text) is not var (host, key))
        {
            ShareNote("That is not a connection code: copy it from Settings > Connections on the primary PC (it starts with ao-share://).", error: true);
            return;
        }
        ShareConnectButton.IsEnabled = false;
        ShareNote($"Connecting to {host}…");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var models = await RemoteCatalog.FetchModelsAsync(http, ModelShare.ChatUrl(host), key, CancellationToken.None);
            ApiKeys.Save(ModelShare.KeyEnv, ShareLabel, key);
            _settings.ShareHost = RemoteCatalog.ShareHost = host;
            Forget(RefreshPrimaryVideoAsync()); // videos can render on the primary PC
            RefreshWorkerTab(); // the Run on the primary PC switch follows (kept while edits are unsaved)
            PairedWithPrimary();
            _settings.Save();
            RefreshModeSwitch(); // Synced becomes available, or not
            ShareCodeInput.Clear();
            ShareNote($"Connected to {host}: {models.Count} models · {await CopySharedPresetsAsync(http, host, key)}");
        }
        catch (Exception x) when (x is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            ShareNote($"Could not connect to {host}: " + (x is TaskCanceledException
                ? "no answer in 10 s. Is the primary PC on and sharing its models? " +
                "Are both PCs signed in to Tailscale, and is Y-LAI Lab allowed through the primary PC's firewall?" : x.Message), error: true);
        }
        finally
        {
            ShareConnectButton.IsEnabled = true;
        }
    }

    // The primary PC's presets for its shared models into this PC's (ModelShare.MergePresets): "N presets copied", or why not.
    private async Task<string> CopySharedPresetsAsync(HttpClient http, string host, string key)
    {
        if (SyncsRecords && !_syncNeedsUpdate) // the presets arrive as records (MainWindow.SyncApply.cs)
            return "presets sync with the primary";
        try
        {
            var count = ModelShare.MergePresets(_settings.ModelPresets,
                ModelShare.ParsePresets(await ImageShare.FetchPresetsAsync(http, ModelShare.ImagesUrl(host), key, CancellationToken.None)));
            _settings.Save();
            return $"{count} presets copied";
        }
        catch (Exception x) when (x is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
        {
            return "presets not copied: " + (x is TaskCanceledException ? "no answer in 10 s" : x.Message);
        }
    }

    private async void ShareCopyPresets_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.ShareHost is not { Length: > 0 } host || ApiKeys.Get(ModelShare.KeyEnv) is not { Length: > 0 } key)
        {
            ShareNote("Not connected: paste the primary PC's connection code and Connect first.", error: true);
            return;
        }
        var button = (Button)sender;
        button.IsEnabled = false;
        ShareNote($"Copying presets from {host}…");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var result = await CopySharedPresetsAsync(http, host, key);
        ShareNote(char.ToUpperInvariant(result[0]) + result[1..], error: result.StartsWith("presets not", StringComparison.Ordinal));
        button.IsEnabled = true;
    }

    private void ShareDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (ApiKeys.Labels(ModelShare.KeyEnv).Contains(ShareLabel))
            ApiKeys.Remove(ModelShare.KeyEnv, ShareLabel);
        _settings.ShareHost = RemoteCatalog.ShareHost = "";
        PrimaryVideoDisconnected();
        RefreshWorkerTab(); // the Run on the primary PC switch follows (kept while edits are unsaved)
        _settings.Save();
        RefreshModeSwitch(); // Synced becomes available, or not
        ShareNote("Not connected");
    }

    // --ui-smoke: the section is on the Settings Models page, and a pasted bad code shows the error and connects nothing.
    private bool ShareSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine($"ui-smoke: share models: {what}"); return false; }
        if (SettingsPageOf(ShareToggle) is null)
            return Fail("the Share section is not in Settings > Connections");
        var host = _settings.ShareHost;
        ShareCodeInput.Text = "ao-share://100.64.0.1.evil.com?key=nope";
        ShareConnectButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        if (!ShareConnectState.Text.StartsWith("That is not a connection code") || _settings.ShareHost != host || ApiKeys.Has(ModelShare.KeyEnv))
            return Fail($"a bad code: {ShareConnectState.Text}");
        ShareCodeInput.Clear();
        ShareNote("");
        // the Images page offers the primary PC only while connected
        if (ImagesView.Children.Count == 0)
            BuildImagesPage();
        var remotePc = SmokeFind<RadioButton>(ImagesView, b => b.Tag as string == "ImagesConnectionRemote");
        _settings.ShareHost = "100.101.102.103";
        ShowImageSource();
        var connected = remotePc?.IsEnabled;
        _settings.ShareHost = "";
        ShowImageSource();
        _settings.ShareHost = host;
        if (connected != true || remotePc!.IsEnabled || remotePc.ToolTip as string != "Connect to a primary PC in Settings › Connections")
            return Fail($"Remote PC is enabled {connected} connected and {remotePc?.IsEnabled} not");
        ShowImageSource();
        return true;
    }

    private static StackPanel? SettingsPageOf(DependencyObject element)
    {
        for (var at = element; at is not null; at = VisualTreeHelper.GetParent(at) ?? LogicalTreeHelper.GetParent(at))
            if (at is StackPanel { Tag: "Connections" } panel)
                return panel;
        return null;
    }
}
