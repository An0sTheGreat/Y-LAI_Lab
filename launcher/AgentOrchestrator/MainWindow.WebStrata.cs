using System.Text.Json;
using System.Windows;

namespace AgentOrchestrator;

// The phone app's Start Strata button (web/js/strata.js): GET /api/strata = the title bar pill's state, POST {"action":"start"|"stop"}
// runs the pill's start or stop (MainWindow.Strata.cs) when the state calls for it, so the phone runs the desktop's own start and stop.
public partial class MainWindow
{
    // UI thread. A connected PC first asks the primary, since its mirror only refreshes every 10 s while the window shows.
    private async Task<(int, object)> WebStrata()
    {
        if (_settings.ShareHost.Length > 0 && !_strataPolling)
            await StrataPollAsync();
        return (200, WebStrataState());
    }

    private object WebStrataState() => new
    {
        state = _strataState,
        error = _strataError,
        seconds = _strataState == "starting" ? (int)(DateTime.Now - _strataSince).TotalSeconds : 0,
        vision = _settings.StrataVision, // the last choices, as the PC's Strata popover shows them
        projection = _settings.StrataProjection,
        context = _settings.StrataContext,
        contexts = Strata.Contexts,
        // the PC popover's Engine rows (Strata.EngineOptions; "" = the launch preset's own) and its presets
        engineOptions = Strata.EngineOptions.Select(o => new { key = o.Key, name = o.Name, hint = o.Hint, label = o.Default, values = o.Values }),
        engine = _settings.StrataEngine,
        models = _strataModels.Select(m => new { id = m.Value, name = m.Name }), // the Model row's installed models ("" = the preset's own)
        model = _settings.StrataModel,
        presets = _settings.StrataPresets.Select(p => new { name = p.Name, vision = p.Vision, projection = p.Projection, context = p.Context, engine = p.Engine, model = p.Model }),
        preset = _settings.StrataUserPreset,
        loading = WebModelLoading(), // a chat model loading here, as the PC's message box spins for it (Strata starting is `state`)
    };

    // Load models, or a turn's own model load ("loading" until "model"): the PC's message box line (RefreshChatInput).
    private string? WebModelLoading() => _loadingRole is not null ? $"Loading {_loadingTitle}…"
        : _chatBusy && _turnLoading is not null ? $"Loading the {_turnLoading} model…" : null;

    private async Task<(int, object)> WebStrataSet(JsonElement body)
    {
        var action = WebField(body, "action");
        if (action is not ("start" or "stop" or "save" or "delete"))
            return (400, new { error = "The body is not {\"action\":\"start\"|\"stop\"|\"save\"|\"delete\"}" });
        var size = body.TryGetProperty("context", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var n) && Strata.Contexts.Contains(n) ? n : 0;
        // the Engine rows: only a listed key with a listed value (as Strata.LaunchArgs passes them)
        Dictionary<string, string>? engine = body.TryGetProperty("engine", out var e) && e.ValueKind == JsonValueKind.Object
            ? e.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.String && Strata.EngineOptions.Any(o => o.Key == x.Name && o.Values.Contains(x.Value.GetString())))
                .ToDictionary(x => x.Name, x => x.Value.GetString()!) : null;
        // the Model row: "" (the launch preset's own) or a Strata.IsModel value; missing or another shape = unchanged
        var model = body.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String && m.GetString() is { } mv && (mv.Length == 0 || Strata.IsModel(mv)) ? mv : null;
        if (action is "save" or "delete") // the popover's Save as preset… and Delete
        {
            var name = WebField(body, "name").Trim();
            if (name.Length == 0)
                return (400, new { error = "The preset has no name" });
            var at = _settings.StrataPresets.FindIndex(p => p.Name == name);
            if (action == "delete")
            {
                if (at < 0)
                    return (404, new { error = "No preset of that name" });
                _settings.StrataPresets.RemoveAt(at);
                if (_settings.StrataUserPreset == name)
                    _settings.StrataUserPreset = "";
            }
            else
            {
                var saved = new StrataUserPreset { Name = name, Vision = WebBool(body, "vision") ?? true, Projection = WebBool(body, "projection") ?? true, Context = size > 0 ? size : Strata.DefaultContext, Engine = engine ?? [], Model = model ?? "" };
                if (at >= 0)
                    _settings.StrataPresets[at] = saved;
                else
                    _settings.StrataPresets.Add(saved);
                _settings.StrataUserPreset = name;
            }
            _settings.Save();
            return (200, WebStrataState());
        }
        if (action == "start" && _strataState == "off")
        {
            if (size > 0)
                _settings.StrataContext = size; // saved with the toggles by StrataStartAsync, as the PC's window does; anything else: the saved one
            if (engine is not null)
                _settings.StrataEngine = engine; // as the popover's Start: the next start's rows
            if (model is not null)
                _settings.StrataModel = model;
            if (body.TryGetProperty("preset", out var pr) && pr.ValueKind == JsonValueKind.String)
                _settings.StrataUserPreset = _settings.StrataPresets.Any(p => p.Name == pr.GetString()) ? pr.GetString()! : ""; // "": Custom
            SelectEngineWorker(EnsureStrataWorker()); // as the pill's start: Chat and Code talk to Strata
            await StrataStartAsync(WebBool(body, "vision") ?? _settings.StrataVision, WebBool(body, "projection") ?? _settings.StrataProjection); // no popover on the PC
        }
        else if (action == "stop" && _strataState != "off")
            await StrataPressAsync(); // not off: the press stops it
        return action == "start" && _strataState == "off"
            ? (500, new { error = _strataError.Length > 0 ? _strataError : "Strata did not start" })
            : (200, WebStrataState());
    }

    // --strata-smoke, after StrataSmoke: the phone's GET and POST start and stop Strata through the pill's code (a fake CLI).
    internal async Task<bool> WebStrataSmoke()
    {
        bool Fail(string why) { Console.Error.WriteLine("strata-smoke (web): " + why); return false; }
        var fake = "stopped";
        var windows = 0;
        Strata.Runner = (_, _, args, _) =>
        {
            var line = string.Join(' ', args);
            if (line == "profile list")
                return Task.FromResult((0, "smoke-profile  0000\n"));
            if (line.StartsWith("launch --list-presets"))
                return Task.FromResult((0, """{"ok": true, "presets": [{"name": "Best Speed"}]}"""));
            if (line.StartsWith("launch --status"))
                return Task.FromResult((0, fake == "stopped" ? """{"ok": true, "running": []}"""
                    : """{"ok": true, "running": [{"name": "best-speed", "profile": "launch-best-speed", "state": "starting"}]}"""));
            if (line.StartsWith("launch --preset"))
            {
                fake = "loading";
                windows += Dispatcher.Invoke(() => OwnedWindows.OfType<DialogShell>().Count(w => w.IsVisible) + (_strataPopover is { IsOpen: true } ? 1 : 0)); // the phone's start opens nothing on the PC
            }
            if (line.StartsWith("launch --stop") || line.StartsWith("runtime stop"))
                fake = "stopped";
            return Task.FromResult(line.StartsWith("runtime status")
                ? fake == "stopped" ? (3, """{"ok": false, "error": {"code": 3, "message": "not running"}}""")
                : (0, $$"""{"ok": true, "state": "{{fake}}", "generation_ready": {{(fake == "ready" ? "true" : "false")}}, "api_url": "http://127.0.0.1:1"}""")
                : (0, """{"ok": true}"""));
        };
        string Json((int Status, object Body) r) => r.Status + " " + JsonSerializer.Serialize(r.Body);
        var api = (string method, object? body) => WebApi(method, "/api/strata", new Dictionary<string, string>(),
            body is null ? [] : JsonSerializer.SerializeToUtf8Bytes(body), "application/json", null);

        if (Json(await api("GET", null)) is var off && !off.StartsWith("200 {\"state\":\"off\""))
            return Fail("GET before a start: " + off);
        (_settings.ChatWorker, _settings.CodeTalkWorker) = ("", ""); // the pill's start (StrataSmoke) picked it already
        _settings.Save();
        if (Json(await api("POST", new { action = "start" })) is var started && !started.StartsWith("200 {\"state\":\"starting\"") || !StrataText.Text.StartsWith("Strata 0:"))
            return Fail($"POST start: {started}, the pill shows \"{StrataText.Text}\"");
        if (EnsureStrataWorker()!.Role is var sw && (AppSettings.Load() is not { } picked || picked.ChatWorker != sw || picked.CodeTalkWorker != sw || !picked.ChatCards.Contains(sw)))
            return Fail("the phone's start did not pick the Strata worker");
        await api("POST", new { action = "start" }); // already starting: no second press (it would stop Strata)
        if (_strataState != "starting")
            return Fail("a second start stopped Strata: " + _strataState);
        fake = "ready";
        for (var i = 0; i < 100 && _strataState != "running"; i++)
            await Task.Delay(100);
        if (Json(await api("GET", null)) is var running && !running.StartsWith("200 {\"state\":\"running\""))
            return Fail("GET once ready: " + running);
        if (Json(await api("POST", new { action = "stop" })) is var stopped && !stopped.StartsWith("200 {\"state\":\"off\"") || System.Windows.Automation.AutomationProperties.GetName(StrataPill) != "Strata: off")
            return Fail($"POST stop: {stopped}, the pill shows \"{StrataText.Text}\"");
        if (windows != 0)
            return Fail("the phone's start opened a window or the popover on the PC");

        // The phone's toggles: a start with them launches with them and saves them; GET shows the saved ones.
        (_settings.StrataVision, _settings.StrataProjection) = (true, true);
        var launched = "";
        var runner = Strata.Runner;
        Strata.Runner = (c, d, args, ct) => { if (string.Join(' ', args) is var l && l.StartsWith("launch --preset")) launched = l; return runner(c, d, args, ct); };
        if (Json(await api("POST", new { action = "start", vision = false, projection = true })) is var chosen && !chosen.StartsWith("200 {\"state\":\"starting\"")
            || _settings is not { StrataVision: false, StrataProjection: true } || !chosen.Contains("\"vision\":false,\"projection\":true"))
            return Fail($"POST start with toggles: {chosen}, saved {_settings.StrataVision}/{_settings.StrataProjection}");
        if (Json(await api("GET", null)) is var shown && !shown.Contains("\"vision\":false,\"projection\":true"))
            return Fail("GET after a start with toggles: " + shown);
        if (!launched.Contains("--vision off"))
            return Fail("Vision off did not reach the launch: " + launched);
        await api("POST", new { action = "stop" });

        // The phone's Context: a size from Strata.Contexts reaches the launch and is saved; GET shows it; another size is ignored.
        _settings.StrataContext = Strata.Contexts[0];
        if (Json(await api("POST", new { action = "start", context = 262144 })) is var big && !big.StartsWith("200 {\"state\":\"starting\"")
            || !launched.Contains("--context 262144") || AppSettings.Load().StrataContext != 262144)
            return Fail($"POST start with context 262144: {big}, launch [{launched}], saved {AppSettings.Load().StrataContext}");
        if (Json(await api("GET", null)) is var sized && !sized.Contains("\"context\":262144"))
            return Fail("GET after a start with context 262144: " + sized);
        await api("POST", new { action = "stop" });
        await api("POST", new { action = "start", context = 1000 });
        if (!launched.Contains("--context 262144"))
            return Fail("a context outside Strata.Contexts was used: " + launched);
        await api("POST", new { action = "stop" });

        // The Engine rows and presets, as the popover: a start's rows reach the launch and are saved (an unlisted key or value is
        // dropped); Save as preset… and Delete change the PC's list; GET shows the rows and the presets.
        var (engineBefore, presetsBefore, userPreset, modelBefore) = (_settings.StrataEngine, _settings.StrataPresets, _settings.StrataUserPreset, _settings.StrataModel);
        try
        {
            if (Json(await api("POST", new { action = "start", engine = new Dictionary<string, string> { ["kv"] = "q4_0", ["prefill"] = "4096", ["kv-resident"] = "7", ["nope"] = "1" } })) is var tuned
                && !tuned.StartsWith("200 {\"state\":\"starting\"") || !launched.Contains("--kv q4_0") || !launched.Contains("--set prefill=4096") || launched.Contains("kv-resident")
                || AppSettings.Load().StrataEngine is not { Count: 2 } kept || kept["kv"] != "q4_0")
                return Fail($"POST start with engine rows: {tuned}, launch [{launched}], saved {JsonSerializer.Serialize(AppSettings.Load().StrataEngine)}");
            await api("POST", new { action = "stop" });
            // The Model row: a family's size reaches the launch as --model and --family and is saved; a value of another shape is not.
            if (Json(await api("POST", new { action = "start", model = "coder/iq3_s" })) is var withModel && !withModel.Contains("\"model\":\"coder/iq3_s\"")
                || !launched.Contains(" --model iq3_s --family coder") || AppSettings.Load().StrataModel != "coder/iq3_s")
                return Fail($"POST start with a model: {withModel}, launch [{launched}]");
            await api("POST", new { action = "stop" });
            await api("POST", new { action = "start", model = "x & y" });
            if (!launched.Contains(" --model iq3_s --family coder") || launched.Contains("x & y") || _settings.StrataModel != "coder/iq3_s")
                return Fail($"a model of another shape: launch [{launched}], saved {_settings.StrataModel}");
            await api("POST", new { action = "stop" });
            _settings.StrataPresets = [];
            if (Json(await api("POST", new { action = "save", name = "Web | 64K", vision = false, projection = true, context = 65536, engine = new { mtp = "off" }, model = "swift/iq3_xxs" })) is var saved
                && !saved.Contains("\"presets\":[{\"name\":\"Web | 64K\",\"vision\":false,\"projection\":true,\"context\":65536,\"engine\":{\"mtp\":\"off\"},\"model\":\"swift/iq3_xxs\"}],\"preset\":\"Web | 64K\"")
                || !saved.Contains("\"engineOptions\":[{\"key\":\"kv\"") || AppSettings.Load().StrataPresets is not [{ Name: "Web | 64K", Context: 65536 }])
                return Fail("Save as preset: " + saved);
            if ((await api("POST", new { action = "save", name = " " })).Item1 != 400 || (await api("POST", new { action = "delete", name = "Nope" })).Item1 != 404)
                return Fail("a nameless save or an unknown delete was not refused");
            if (Json(await api("POST", new { action = "delete", name = "Web | 64K" })) is var deleted && !deleted.Contains("\"presets\":[],\"preset\":\"\"") || AppSettings.Load().StrataPresets.Count != 0)
                return Fail("Delete: " + deleted);
        }
        finally
        {
            (_settings.StrataEngine, _settings.StrataPresets, _settings.StrataUserPreset, _settings.StrataModel) = (engineBefore, presetsBefore, userPreset, modelBefore);
            _settings.Save();
        }
        Strata.Runner = runner;
        if ((await api("POST", new { action = "toggle" })).Item1 != 400)
            return Fail("an unknown action was not refused");
        // a model loading (Load models): the phone's message box spins with the PC's words
        (_loadingRole, _loadingTitle) = ("smoke", "Smoke Model");
        var loading = Json(await api("GET", null));
        _loadingRole = null;
        if (!loading.Contains("\"loading\":\"Loading Smoke Model") || !Json(await api("GET", null)).Contains("\"loading\":null"))
            return Fail("GET while a model loads: " + loading);
        return true;
    }
}
