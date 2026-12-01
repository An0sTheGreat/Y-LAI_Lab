using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;

namespace AgentOrchestrator;

// Start Strata (docs/superpowers/specs/2026-12-01-start-strata-design.md): the sidebar button starts Strata on the primary PC,
// here or (on a connected PC) through the primary's GET/POST /share/strata. On the primary, Strata makes way for every other
// GPU model: a local chat model's load (FreeGpuForChat), a share request that loads a router model, an image server's start.
public partial class MainWindow
{
    private volatile string _strataState = "off"; // "off" | "starting" | "running"; a connected PC mirrors the primary's
    private string _strataError = "", _strataModel = Strata.DefaultModel;
    private volatile int _strataPort = 8080;
    private int _strataGen; // a new one for every start and stop: a stale poll is ignored
    private DateTime _strataSince;
    private DispatcherTimer? _strataTimer;
    private int _strataTicks;
    private bool _strataPolling;
    private int _strataDown; // polls in a row, while starting, that found Strata stopped or failed

    private string StrataCommand => Strata.Command(_settings.StrataCommand);

    private void InitStrata()
    {
        _strataTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _strataTimer.Tick += (_, _) => StrataTick();
        _strataTimer.Start();
        RefreshStrata();
        if (_settings.ShareHost.Length == 0)
            Forget(StrataProbeAsync()); // Strata may be running from before AO started
    }

    private async Task StrataProbeAsync()
    {
        var gen = _strataGen;
        if (await StrataProfileAsync() is not { } profile)
            return;
        var status = Strata.ParseStatus(await Strata.RunAsync(StrataCommand, "runtime", "status", "--profile", profile, "--output", "json") is var (code, output) ? code : 0, output);
        if (gen != _strataGen)
            return;
        if (status.Ready)
            await StrataReadyAsync(status, gen);
        else if (!status.Down) // still loading: the button shows it and the polls carry on
        {
            (_strataState, _strataSince, _strataDown) = ("starting", DateTime.Now, 0);
            RefreshStrata();
        }
    }

    private async Task<string?> StrataProfileAsync()
    {
        if (_settings.StrataProfile.Trim() is { Length: > 0 } set)
            return set;
        var (_, output) = await Strata.RunAsync(StrataCommand, "profile", "list");
        return Strata.FirstProfile(output);
    }

    private void RefreshStrata()
    {
        StrataText.Text = _strataState switch
        {
            "starting" => $"Starting Strata… {(int)(DateTime.Now - _strataSince).TotalMinutes}:{(DateTime.Now - _strataSince).Seconds:00}",
            "running" => "Strata running",
            _ => "Start Strata",
        };
        StrataButton.ToolTip = _strataState == "off" ? "Start Strata on the primary PC" : "Stop Strata";
    }

    // Each second: the label's clock; every 2 s while starting, the state (here: Strata's status; a connected PC: the primary's);
    // a connected PC also looks every 10 s while the sidebar shows.
    private void StrataTick()
    {
        _strataTicks++;
        RefreshStrata();
        var connected = _settings.ShareHost.Length > 0;
        if (_strataPolling || !(_strataState == "starting" && _strataTicks % (int)Strata.Poll.TotalSeconds == 0 || connected && !_settings.SidebarCollapsed && IsVisible && _strataTicks % 10 == 0))
            return;
        Forget(StrataPollAsync());
    }

    private async Task StrataPollAsync()
    {
        _strataPolling = true;
        var gen = _strataGen;
        try
        {
            if (_settings.ShareHost.Length > 0)
            {
                var reply = await StrataShareAsync(HttpMethod.Get, null);
                if (gen == _strataGen)
                    StrataFromPrimary(reply);
                return;
            }
            if (_strataState != "starting")
                return;
            if (DateTime.Now - _strataSince > Strata.GiveUp)
            {
                await StrataStopHereAsync();
                StrataFailed($"Strata was not ready after {Strata.GiveUp.TotalMinutes:0} minutes");
                return;
            }
            var profile = await StrataProfileAsync() ?? "";
            var (code, output) = await Strata.RunAsync(StrataCommand, "runtime", "status", "--profile", profile, "--output", "json");
            if (gen != _strataGen)
                return;
            var status = Strata.ParseStatus(code, output);
            if (status.Ready)
                await StrataReadyAsync(status, gen);
            else if (!status.Down)
                _strataDown = 0;
            else if (++_strataDown >= 2) // twice in a row: it stopped by itself (a failed load, say), not a moment before it starts
                StrataFailed(status.Error.Length > 0 ? status.Error : "Strata stopped while starting");
        }
        catch (InvalidOperationException) { } // a connected PC: the primary is out of reach; the next look tries again
        finally { _strataPolling = false; }
    }

    private async Task StrataReadyAsync(Strata.Status status, int gen)
    {
        _strataPort = status.Port;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            _strataModel = (string?)JsonNode.Parse(await http.GetStringAsync($"http://127.0.0.1:{status.Port}/health"))?["model"] is { Length: > 0 } model ? model : _strataModel;
        }
        catch (Exception x) when (x is HttpRequestException or TaskCanceledException or JsonException) { }
        if (gen != _strataGen)
            return; // stopped while /health answered
        var was = _strataState;
        (_strataState, _strataError) = ("running", "");
        RefreshStrata();
        if (was == "starting")
            Toast("Strata is ready");
    }

    private void StrataFailed(string message)
    {
        _strataGen++;
        (_strataState, _strataError) = ("off", message);
        RefreshStrata();
        Toast("Strata: " + message, "#FF667A");
    }

    private async void StrataButton_Click(object sender, RoutedEventArgs e) => await StrataPressAsync();

    internal async Task StrataPressAsync()
    {
        StrataButton.IsEnabled = false;
        try
        {
            var stop = _strataState != "off";
            if (_settings.ShareHost.Length > 0)
            {
                try
                {
                    var reply = await StrataShareAsync(HttpMethod.Post, stop ? "stop" : "start");
                    _strataGen++;
                    StrataFromPrimary(reply);
                    if (!stop)
                        EnsureStrataWorker();
                }
                catch (InvalidOperationException x) { Toast("Strata: " + x.Message, "#FF667A"); }
                return;
            }
            if ((stop ? await StrataStopHereAsync() : await StrataStartHereAsync()) is { } error)
                StrataFailed(error);
        }
        finally { StrataButton.IsEnabled = true; }
    }

    // The primary PC: the other models leave the GPU (as Unload all), then Strata starts; it polls until ready. The error or null.
    private async Task<string?> StrataStartHereAsync()
    {
        if (_strataState != "off")
            return null;
        var gen = ++_strataGen;
        (_strataState, _strataError, _strataSince, _strataDown) = ("starting", "", DateTime.Now, 0);
        RefreshStrata();
        UnloadLocalModels();
        await UnloadSharedChatModelsAsync(CancellationToken.None);
        if (await StrataProfileAsync() is not { } profile)
            return "no Strata profile found (strata profile list)";
        var (code, output) = await Strata.RunAsync(StrataCommand, "runtime", "start", "--profile", profile, "--json");
        if (gen != _strataGen)
            return null; // stopped meanwhile
        if (code != 0)
            return Strata.Message(output) ?? $"strata exited with code {code}";
        Log($"Strata starting (profile {profile})");
        return null;
    }

    private async Task<string?> StrataStopHereAsync()
    {
        _strataGen++;
        _strataState = "off";
        RefreshStrata();
        var profile = await StrataProfileAsync() ?? "";
        var (code, output) = await Strata.RunAsync(StrataCommand, "runtime", "stop", "--profile", profile, "--json");
        Log("Strata stopped" + (code == 0 ? "" : $" (exit code {code})"));
        return code == 0 ? null : Strata.Message(output) ?? $"strata exited with code {code}";
    }

    // Strata makes way for another model on this GPU (the primary only: a connected PC's own models use its own GPU). Any thread.
    // Done when the stop is, or after Strata.MakeWayBound: a stuck stop never holds a load (or another PC's chat) for longer.
    private async Task StrataMakeWayAsync(string why)
    {
        if (_settings.ShareHost.Length > 0 || _strataState == "off")
            return;
        var stop = Dispatcher.InvokeAsync(async () =>
        {
            if (_strataState == "off")
                return;
            Log($"Strata stopped to make room for {why}");
            await StrataStopHereAsync();
        }).Task.Unwrap();
        if (await Task.WhenAny(stop, Task.Delay(Strata.MakeWayBound)) != stop)
            Dispatcher.Invoke(() => Log($"Strata had not stopped after {Strata.MakeWayBound.TotalSeconds:0} s; {why} goes ahead"));
    }

    // Whether role runs on a local model: a remote API worker (Flash Next Fast, which is Strata itself) never makes Strata leave.
    private bool LocalWorker(string role)
    {
        if (CardFor(role) is { IsCustom: true } card)
            return card.Config.Remote is null;
        try
        {
            var path = ActiveConfigPath();
            return !File.Exists(path) || !LauncherLogic.IsRemote(JsonNode.Parse(File.ReadAllText(path))?["roles"]?[ConfigRole(role)]);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return true; }
    }

    // ---- the share: GET /share/strata = the state, POST {"action":"start"|"stop"} (on the primary PC)

    private string StrataJson() => JsonSerializer.Serialize(new { state = _strataState, error = _strataError, model = _strataModel });

    private async Task<ImageShare.Response> ServeStrataAsync(ImageShare.Request request)
    {
        if (request.Method == "GET")
            return new(200, await Dispatcher.InvokeAsync(StrataJson));
        string? action = null;
        try { action = (string?)JsonNode.Parse(Encoding.UTF8.GetString(request.Body))?["action"]; }
        catch (Exception x) when (x is JsonException or InvalidOperationException) { }
        if (action is not ("start" or "stop"))
            return ImageShare.Error(400, "The body is not {\"action\":\"start\"|\"stop\"}");
        return await await Dispatcher.InvokeAsync(async () =>
        {
            var error = action == "start" ? await StrataStartHereAsync() : await StrataStopHereAsync();
            if (error is not null)
            {
                StrataFailed(error);
                return ImageShare.Error(500, error);
            }
            return new ImageShare.Response(200, StrataJson());
        });
    }

    private (int Port, string Key) StrataUpstream() => (_strataPort, ApiKeys.Get(Strata.KeyEnv) ?? "");

    // A connected PC's call to the primary's /share/strata; InvalidOperationException with the message when it fails.
    private async Task<string> StrataShareAsync(HttpMethod method, string? action)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        using var request = new HttpRequestMessage(method, ModelShare.ImagesUrl(_settings.ShareHost) + Strata.SharePath);
        if (action is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(new { action }), Encoding.UTF8, "application/json");
        request.Headers.Authorization = new("Bearer", Environment.GetEnvironmentVariable(ModelShare.KeyEnv) ?? "");
        try
        {
            using var response = await http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            return response.IsSuccessStatusCode ? body : throw new InvalidOperationException(ImageShare.ErrorText((int)response.StatusCode, body));
        }
        catch (Exception x) when (x is HttpRequestException or TaskCanceledException) { throw new InvalidOperationException(ImageShare.CannotReach, x); }
    }

    private void StrataFromPrimary(string json)
    {
        JsonNode? reply = null;
        try { reply = JsonNode.Parse(json); }
        catch (JsonException) { }
        var (was, state) = (_strataState, (string?)reply?["state"] is "starting" or "running" ? (string)reply!["state"]! : "off");
        if (state == "starting" && was != "starting")
            _strataSince = DateTime.Now;
        _strataState = state;
        _strataModel = (string?)reply?["model"] is { Length: > 0 } m ? m : _strataModel;
        RefreshStrata();
        if (was == "starting" && state == "running")
            Toast("Strata is ready on the primary PC");
        else if (was == "starting" && state == "off" && (string?)reply?["error"] is { Length: > 0 } error)
            Toast("Strata: " + error, "#FF667A");
    }

    // A connected PC: its custom worker "Flash Next Fast" goes to Strata through the primary's share (created when missing).
    private void EnsureStrataWorker()
    {
        var card = _cards.FirstOrDefault(c => c.IsCustom && c.Title.Equals(Strata.WorkerTitle, StringComparison.OrdinalIgnoreCase));
        if (card is null)
        {
            card = AddCustomWorker(select: false);
            card.Title = Strata.WorkerTitle;
        }
        var remote = new LauncherLogic.RemoteRole(ModelShare.ImagesUrl(_settings.ShareHost) + Strata.Prefix.TrimEnd('/'), _strataModel, ModelShare.KeyEnv, "600");
        if (card.Config.Remote == remote)
            return;
        SetCustomRemote(card, remote);
        SyncCustomWorkers();
        SaveWorkers();
        Log($"{Strata.WorkerTitle}: Strata on the primary PC at {remote.BaseUrl}");
    }

    // ---- --strata-smoke (App.xaml.cs): the off-screen window with a fake Strata CLI and a fake primary PC; nothing real starts.

    internal async Task<bool> StrataSmoke()
    {
        await Task.Delay(300);
        bool Fail(string why) { Console.Error.WriteLine("strata-smoke: " + why); return false; }
        var calls = new List<string>();
        var fakeState = "stopped";
        var (hang, stopDelay, stopDone) = (false, 0, false);
        (Strata.ShortTimeout, Strata.StopTimeout, Strata.StartTimeout, Strata.MakeWayBound) = (TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4));
        Strata.Runner = async (_, args, _) =>
        {
            var line = string.Join(' ', args);
            lock (calls)
                calls.Add(line);
            if (line == "profile list")
                return (0, "smoke-profile  0000\n");
            if (line.StartsWith("runtime start"))
            {
                if (hang)
                    await new TaskCompletionSource().Task; // never answers, and never looks at its cancel
                fakeState = "loading";
            }
            if (line.StartsWith("runtime stop"))
            {
                stopDone = false;
                await Task.Delay(stopDelay);
                (fakeState, stopDone) = ("stopped", true);
            }
            return line.StartsWith("runtime status")
                ? fakeState == "stopped" ? (3, """{"ok": false, "error": {"code": 3, "message": "not running"}}""")
                : fakeState == "failed" ? (3, """{"ok": false, "error": {"code": 3, "message": "smoke load failed"}}""")
                : (0, $$"""{"ok": true, "state": "{{fakeState}}", "generation_ready": {{(fakeState == "ready" ? "true" : "false")}}, "api_url": "http://127.0.0.1:1"}""")
                : (0, """{"ok": true}""");
        };
        int Count(string start) { lock (calls) return calls.Count(c => c.StartsWith(start)); }
        bool Saw(string start) { lock (calls) return calls.Any(c => c.StartsWith(start)); }
        void Clear() { lock (calls) calls.Clear(); }
        async Task<bool> Until(Func<bool> done)
        {
            for (var i = 0; i < 100 && !done(); i++)
                await Task.Delay(100);
            return done();
        }

        // The primary PC: start -> starting (clock) -> running -> stop.
        if (StrataText.Text != "Start Strata")
            return Fail($"the button starts as \"{StrataText.Text}\"");
        await StrataPressAsync();
        if (!Saw("runtime start --profile smoke-profile --json") || !StrataText.Text.StartsWith("Starting Strata… 0:0"))
            return Fail($"after Start: \"{StrataText.Text}\", calls [{string.Join("|", calls)}]");
        fakeState = "ready";
        if (!await Until(() => StrataText.Text == "Strata running"))
            return Fail($"never running: \"{StrataText.Text}\"");
        Clear();
        await StrataPressAsync();
        if (!Saw("runtime stop --profile smoke-profile --json") || StrataText.Text != "Start Strata")
            return Fail($"after Stop: \"{StrataText.Text}\"");

        // A CLI call that never ends: it fails at its limit with that message, and the next press works (the gate is free).
        hang = true;
        var press = StrataPressAsync();
        if (await Task.WhenAny(press, Task.Delay(10000)) != press || _strataState != "off" || !_strataError.Contains("did not finish"))
            return Fail($"a hung strata call: done {press.IsCompleted}, state {_strataState}, error \"{_strataError}\"");
        hang = false;
        Clear();
        press = StrataPressAsync();
        if (await Task.WhenAny(press, Task.Delay(10000)) != press || !Saw("runtime start") || _strataState != "starting")
            return Fail($"after a hung call the next start: state {_strataState}, calls [{string.Join("|", calls)}]");

        // Strata stops by itself while starting: its error is toasted within two polls, not after 20 minutes.
        fakeState = "failed";
        Clear();
        if (!await Until(() => _strataState == "off") || !ToastsOf("Strata: smoke load failed").Any() || Count("runtime status") > 2)
            return Fail($"a failed start: state {_strataState}, error \"{_strataError}\", status calls {Count("runtime status")}");

        async Task<string?> Running()
        {
            fakeState = "loading";
            await StrataStartHereAsync();
            fakeState = "ready";
            if (!await Until(() => _strataState == "running"))
                return "Strata never came up";
            Clear();
            return null;
        }
        // Unload all stops Strata.
        if (await Running() is { } e1) return Fail(e1);
        UnloadModels_Click(this, new RoutedEventArgs());
        if (!await Until(() => Saw("runtime stop")) || _strataState != "off")
            return Fail("Unload all did not stop Strata");

        // A Flash Next Fast turn (remote) keeps Strata; a local worker's turn and an image server's start stop it.
        var flash = new RoleCard("cw-smoke-flash", Strata.WorkerTitle, custom: true)
            { Config = new WorkerSetting { Id = "cw-smoke-flash", Title = Strata.WorkerTitle, Custom = true, Remote = new LauncherLogic.RemoteRole("http://127.0.0.1:8080/v1", Strata.DefaultModel, Strata.KeyEnv, "600") } };
        var local = new RoleCard("cw-smoke-local", "Smoke local", custom: true) { Config = new WorkerSetting { Id = "cw-smoke-local", Title = "Smoke local", Custom = true } };
        _cards.Add(flash);
        _cards.Add(local);
        try
        {
            if (await Running() is { } e2) return Fail(e2);
            FreeGpuForChat(flash.Role);
            await Task.Delay(300);
            if (Saw("runtime stop") || _strataState != "running")
                return Fail("a Flash Next Fast turn stopped Strata");
            FreeGpuForChat(local.Role);
            if (!await Until(() => Saw("runtime stop")) || _strataState != "off")
                return Fail("a local worker's turn did not stop Strata");
            if (await Running() is { } e3) return Fail(e3);
            try { await StartImageServerAsync([], CancellationToken.None); }
            catch (Exception) { } // no sd-server in the smoke's data folder: only the make-way before it matters
            if (!Saw("runtime stop") || _strataState != "off")
                return Fail("an image generation did not stop Strata");

            // A turn's engine starts after Strata's stop has finished (the callers await FreeGpuForChatAsync, then Start).
            if (await Running() is { } e4) return Fail(e4);
            stopDelay = 500;
            await FreeGpuForChatAsync(local.Role);
            stopDelay = 0;
            if (!stopDone || _strataState != "off")
                return Fail($"the engine would start before Strata stopped: stop done {stopDone}");

            // A project run led by a remote worker makes way when its Reviewer is local; Lead only (solo) does not.
            var (conv, mode) = (_codeConv, _settings.WorkflowMode);
            try
            {
                _codeConv = new ConversationStore.Conversation { Worker = flash.Role };
                _settings.WorkflowMode = "solo";
                if (await Running() is { } e5) return Fail(e5);
                StrataMakeWayForRun();
                await Task.Delay(300);
                if (Saw("runtime stop") || RunLead != flash.Role)
                    return Fail($"a solo run led by Flash Next Fast stopped Strata (lead {RunLead})");
                _settings.WorkflowMode = "dual";
                StrataMakeWayForRun();
                if (!await Until(() => Saw("runtime stop")) || _strataState != "off")
                    return Fail("a run with a remote Lead and a local Reviewer did not stop Strata");
            }
            finally { (_codeConv, _settings.WorkflowMode) = (conv, mode); }
        }
        finally
        {
            _cards.Remove(flash);
            _cards.Remove(local);
        }

        // A connected PC: the button asks the primary (a fake share server) and points its Flash Next Fast worker there.
        var asked = new List<string>();
        var primaryState = "off";
        using var primary = new ImageShare.Server(System.Net.IPAddress.Loopback, ModelShare.ImagePort, 1, () => "smoke-key", (r, _) =>
        {
            lock (asked)
                asked.Add(r.Method + " " + r.Path + " " + Encoding.UTF8.GetString(r.Body));
            if (r.Method == "POST")
                primaryState = Encoding.UTF8.GetString(r.Body).Contains("start") ? "starting" : "off";
            return Task.FromResult(new ImageShare.Response(200, JsonSerializer.Serialize(new { state = primaryState, error = "", model = "smoke-model" })));
        });
        var (host, keyBefore) = (_settings.ShareHost, Environment.GetEnvironmentVariable(ModelShare.KeyEnv));
        var ownFlash = new RoleCard("cw-smoke-flash2", Strata.WorkerTitle, custom: true) { Config = new WorkerSetting { Id = "cw-smoke-flash2", Title = Strata.WorkerTitle, Custom = true } };
        _cards.Add(ownFlash);
        try
        {
            _settings.ShareHost = "127.0.0.1"; // the fake primary on loopback:ModelShare.ImagePort (a real share binds the Tailscale address)
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, "smoke-key");
            Clear();
            await StrataPressAsync();
            if (asked.FirstOrDefault() is not { } first || !first.StartsWith("POST /share/strata {\"action\":\"start\"}") || Saw("runtime"))
                return Fail($"the connected PC asked [{string.Join("|", asked)}], ran [{string.Join("|", calls)}]");
            if (ownFlash.Config.Remote is not { Model: "smoke-model", KeyEnv: ModelShare.KeyEnv } r || r.BaseUrl != $"http://127.0.0.1:{ModelShare.ImagePort}/strata/v1")
                return Fail($"the Flash Next Fast worker: {ownFlash.Config.Remote}");
            if (!StrataText.Text.StartsWith("Starting Strata"))
                return Fail($"the connected PC's button: \"{StrataText.Text}\"");
            primaryState = "running";
            if (!await Until(() => StrataText.Text == "Strata running"))
                return Fail($"the connected PC never showed the primary's running Strata: \"{StrataText.Text}\"");
            await StrataPressAsync();
            if (!asked.Any(a => a.StartsWith("POST /share/strata {\"action\":\"stop\"}")) || StrataText.Text != "Start Strata")
                return Fail($"the connected PC's Stop: asked [{string.Join("|", asked)}], \"{StrataText.Text}\"");
        }
        finally
        {
            _cards.Remove(ownFlash);
            _settings.ShareHost = host;
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, keyBefore);
        }
        return true;
    }
}
