using System.IO;
using System.Text.Json;

namespace AgentOrchestrator;

// The phone app's Start Basalt button (web/js/basalt.js): GET /api/basalt = the title bar pill's state and the packs, POST
// {"action":"start"|"stop"} runs the pill's start or stop (MainWindow.Basalt.cs) when the state calls for it.
public partial class MainWindow
{
    // UI thread. A connected PC first asks the primary, since its mirror only refreshes every 10 s while the window shows.
    private async Task<(int, object)> WebBasalt()
    {
        if (_settings.ShareHost.Length > 0 && !_basaltPolling)
            await BasaltPollAsync();
        return (200, WebBasaltState(await BasaltPackListAsync()));
    }

    // BasaltPackList off the UI thread: the phone asks every few seconds and this PC's list is a recursive scan.
    private Task<IReadOnlyList<string>> BasaltPackListAsync() =>
        _settings.ShareHost.Length > 0 ? Task.FromResult(_basaltPacks) : Task.Run(() => Basalt.FindPacks(BasaltModelsDir));

    private object WebBasaltState(IReadOnlyList<string> packs) => new
    {
        state = _basaltState,
        error = _basaltError,
        model = _basaltModel,
        pack = _basaltState != "off" ? _basaltPack : _settings.BasaltPack, // off: the last choice, as the PC's popover shows it
        packs = packs.Select(p => new { path = p, name = Basalt.PackName(p) }),
        vision = _settings.BasaltVision,
        context = _settings.BasaltContext,
        contexts = Basalt.Contexts,
        presets = BasaltPresetsJson(packs),
        preset = _basaltState != "off" ? _basaltPresetName : _settings.BasaltPreset, // off: the last chosen
        since = _basaltState == "starting" ? (int)(DateTime.Now - _basaltSince).TotalSeconds : 0, // seconds since the start
    };

    // The phone names a pack by path, or a preset by name: only one of the list (this PC's, or the primary's) is started.
    private async Task<(int, object)> WebBasaltSet(JsonElement body)
    {
        var action = WebField(body, "action");
        if (action is not ("start" or "stop"))
            return (400, new { error = "The body is not {\"action\":\"start\"|\"stop\"}" });
        if (action == "start" && _basaltState == "off")
        {
            if (_settings.ShareHost.Length > 0 && !_basaltPolling)
                await BasaltPollAsync(); // the primary's packs
            var packs = await BasaltPackListAsync();
            var pack = WebField(body, "pack");
            if (pack.Length > 0 && !packs.Contains(pack, StringComparer.OrdinalIgnoreCase))
                return (400, new { error = "That model is not one of the primary PC's Basalt models" });
            var presetName = WebField(body, "preset");
            var preset = BasaltPresetNamed(BasaltPresetsFor(BasaltPresetList(), packs).ToList(), presetName);
            if (presetName.Length > 0 && preset is null)
                return (400, new { error = "That preset is not one of the primary PC's Basalt presets" });
            if (_basaltState == "off" && preset is not null)
            {
                _settings.BasaltContext = preset.Context; // saved with the others by BasaltStartAsync
                await BasaltStartAsync(preset.Pack, preset.Vision, preset.Name);
            }
            else if (_basaltState == "off") // still off after the look at the primary: the start goes ahead
            {
                if (body.TryGetProperty("context", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var size) && Basalt.Contexts.Contains(size))
                    _settings.BasaltContext = size; // saved with the others by BasaltStartAsync
                await BasaltStartAsync(pack.Length > 0 ? pack : BasaltDefaultPack(packs), WebBool(body, "vision") ?? _settings.BasaltVision, ""); // chosen by hand: Custom
            }
        }
        else if (action == "stop" && _basaltState != "off")
            await BasaltPressAsync(); // not off: the press stops it
        return action == "start" && _basaltState == "off"
            ? (500, new { error = _basaltError.Length > 0 ? _basaltError : "Basalt did not start" })
            : (200, WebBasaltState(await BasaltPackListAsync()));
    }

    // --basalt-smoke, after BasaltSmoke: the phone's GET and POST start and stop Basalt through the pill's code (fake seams).
    internal async Task<bool> WebBasaltSmoke()
    {
        bool Fail(string why) { Console.Error.WriteLine("basalt-smoke (web): " + why); return false; }
        var spawns = new List<string>();
        Basalt.Spawn = (exe, args, _) => { lock (spawns) spawns.Add(string.Join(' ', args)); return new TaskCompletionSource<int>().Task; };
        Basalt.Probe = _ => Task.FromResult((0, ""));
        (Basalt.Leftovers, Basalt.Kill) = (() => [], _ => { });
        string Spawns() { lock (spawns) return string.Join("|", spawns); }
        var tmp = Path.Combine(Path.GetTempPath(), "basalt-websmoke-" + Guid.NewGuid().ToString("N"));
        var pack = Path.Combine(tmp, "web.basalt");
        Directory.CreateDirectory(tmp);
        File.WriteAllText(pack, "");
        File.WriteAllText(Path.Combine(tmp, "basalt.exe"), "");
        (_settings.BasaltModelsDir, _settings.BasaltExe, _settings.BasaltContext) = (tmp, Path.Combine(tmp, "basalt.exe"), Strata.Contexts[0]);
        string Json((int Status, object Body) r) => r.Status + " " + JsonSerializer.Serialize(r.Body);
        var api = (string method, object? body) => WebApi(method, "/api/basalt", new Dictionary<string, string>(),
            body is null ? [] : JsonSerializer.SerializeToUtf8Bytes(body), "application/json", null);
        try
        {
            if (Json(await api("GET", null)) is var off && (!off.StartsWith("200 {\"state\":\"off\"") || !off.Contains(JsonSerializer.Serialize(pack))))
                return Fail("GET before a start: " + off);
            if (Json(await api("POST", new { action = "start", pack = @"C:\Windows\x.basalt" })) is var foreign && !foreign.StartsWith("400") || Spawns().Length > 0 || _basaltState != "off")
                return Fail($"a foreign pack: {foreign}, spawns [{Spawns()}]");
            if (Json(await api("POST", new { action = "start", pack, context = 262144 })) is var started && !started.StartsWith("200 {\"state\":\"starting\"")
                || !Spawns().Contains($"--model {pack} ") || !Spawns().Contains("--max-context 262144") || AppSettings.Load() is not { BasaltContext: 262144 } saved || saved.BasaltPack != pack)
                return Fail($"POST start: {started}, spawns [{Spawns()}]");
            await api("POST", new { action = "start", pack }); // already starting: no second press (it would stop Basalt)
            if (_basaltState != "starting" || spawns.Count != 1)
                return Fail($"a second start: state {_basaltState}, spawns [{Spawns()}]");
            if (Json(await api("POST", new { action = "stop" })) is var stopped && !stopped.StartsWith("200 {\"state\":\"off\""))
                return Fail("POST stop: " + stopped);
            if ((await api("POST", new { action = "toggle" })).Item1 != 400)
                return Fail("an unknown action was not refused");
            // A preset by name: its values, saved; an unknown name is refused.
            _settings.BasaltPresets = [new() { Name = "Web", Pack = pack, Context = 65536, Kv = "fp16", Spec = 0, Vision = false, OneAtATime = false }];
            lock (spawns) spawns.Clear();
            if ((await api("POST", new { action = "start", preset = "Nope" })).Item1 != 400 || spawns.Count > 0)
                return Fail($"an unknown preset: spawns [{Spawns()}]");
            if (Json(await api("POST", new { action = "start", preset = "Web" })) is var preset && !preset.Contains("\"preset\":\"Web\"")
                || Spawns() != $"serve --model {pack} --port {_settings.BasaltPort} --max-context 65536 --kv fp16 --vision off --ram-reserve-mib 4096"
                || AppSettings.Load() is not { BasaltPreset: "Web", BasaltKv: "fp16", BasaltSpec: 0 })
                return Fail($"POST start with a preset: {preset}, spawns [{Spawns()}]");
            await api("POST", new { action = "stop" });
            var host = _settings.ShareHost;
            try
            {
                _settings.ShareHost = "basalt-smoke.invalid"; // a connected PC whose primary never answers (.invalid never resolves)
                if (Json(await api("POST", new { action = "start" })) is var unreachable && (!unreachable.StartsWith("500") || !unreachable.Contains("Cannot reach the primary PC")))
                    return Fail("a start with the primary out of reach does not say why: " + unreachable);
            }
            finally { _settings.ShareHost = host; }
            return true;
        }
        finally { Directory.Delete(tmp, true); }
    }
}
