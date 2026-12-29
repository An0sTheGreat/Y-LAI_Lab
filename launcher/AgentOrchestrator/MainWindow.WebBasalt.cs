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
        return (200, await WebBasaltStateAsync());
    }

    // BasaltPackList off the UI thread: the phone asks every few seconds and this PC's list is a recursive scan.
    private Task<IReadOnlyList<string>> BasaltPackListAsync() =>
        _settings.ShareHost.Length > 0 ? Task.FromResult(_basaltPacks) : Task.Run(() => Basalt.FindPacks(BasaltModelsDir));

    // The state with the packs, their files read off the UI thread.
    private async Task<object> WebBasaltStateAsync()
    {
        var packs = await BasaltPackListAsync();
        var connected = _settings.ShareHost.Length > 0;
        return WebBasaltState(packs, await Task.Run(() => WebPacks(packs, null, connected)));
    }

    // The packs as the phone lists them, then saved (an agent's pack) when not among them, as the desktop's rows add it.
    // kv: the formats the pack's model takes; defaults: its family's engine settings for a Custom start (the PC popover's)
    // refusal: Uncensored is offered for it (a Flash Next pack with its refusal file here); drafters: the --drafter ids the pack
    // holds (a pack without one is refused at start); takesTableIo, takesDrafter, flashNext: its family's own rows; vision: false for a
    // pack without a vision projector (the desktop's GateVision locks the switch off); missing: saved, not on this PC
    private static List<object> WebPacks(IReadOnlyList<string> packs, string? saved, bool connected) =>
    [
        .. packs.Select(p => (Path: p, Missing: false))
            .Concat(saved is { Length: > 0 } && !packs.Contains(saved, StringComparer.OrdinalIgnoreCase) ? [(saved, true)] : [])
            .Select(p => (p.Path, p.Missing, Arch: Basalt.PackArch(p.Path), Name: Basalt.PackName(p.Path)))
            .Select(p => new { path = p.Path, name = p.Name, kv = Basalt.KvFormats(p.Arch), refusal = !connected && Basalt.RefusalFile(p.Path) is not null,
                defaults = Basalt.Defaults(p.Arch, p.Name) is { } d ? WebBasaltEngine(d) : null, drafters = WebDrafters(p.Path),
                takesTableIo = Basalt.TakesTableIo(p.Arch, p.Name), takesDrafter = Basalt.TakesDrafter(p.Arch, p.Name),
                vision = connected || Basalt.PackVision(p.Path) != false, flashNext = Basalt.FlashNext(p.Arch, p.Name), missing = p.Missing }),
    ];

    // The pack's drafters, as Basalt.ServeArgs passes them: a family that takes one, a section the pack holds (one that can't be
    // read, another PC's: all but DMTP, as the desktop's FillDrafter).
    private static List<string> WebDrafters(string pack) =>
        [.. Basalt.Drafters.Where(d => d.Length > 0 && Basalt.TakesDrafter(Basalt.PackArch(pack), Basalt.PackName(pack)) && (Basalt.PackHas(pack, Basalt.DrafterSection(d)) ?? d != "dmtp"))];

    private object WebBasaltState(IReadOnlyList<string> packs, List<object> packList) => new
    {
        state = _basaltState,
        error = _basaltError,
        model = _basaltModel,
        pack = _basaltState != "off" ? _basaltPack : _settings.BasaltPack, // off: the last choice, as the PC's popover shows it
        packs = packList,
        engine = _settings.ShareHost.Length == 0, // a connected PC starts the primary's Basalt with the primary's engine settings (no rows)
        saved = WebBasaltEngine(new() { Kv = _settings.BasaltKv, KvResident = _settings.BasaltKvResident, Spec = _settings.BasaltSpec, OneAtATime = _settings.BasaltOneAtATime,
            RamReserve = _settings.BasaltRamReserve, ResidentGib = _settings.BasaltResidentGib, VramReserve = _settings.BasaltVramReserve }),
        lists = new { kvResident = Basalt.KvResidents, spec = Basalt.Specs, ramReserve = Basalt.RamReserves.Select(gb => gb * 1024), residentGib = Basalt.ResidentGibs, vramReserve = Basalt.VramReserves, guardOffCap = Basalt.GuardOffCap },
        vision = _settings.BasaltVision,
        uncensored = _settings.BasaltUncensored,
        context = _settings.BasaltContext,
        contexts = Basalt.Contexts,
        presets = BasaltPresetsFor(BasaltPresetList(), packs).Select(p => new { name = p.Name, pack = p.Pack, context = p.Context, vision = p.Vision, uncensored = p.Uncensored, engine = WebBasaltEngine(p) }),
        preset = _basaltState != "off" ? _basaltPresetName : _settings.BasaltPreset, // off: the last chosen
        since = _basaltState == "starting" ? (int)(DateTime.Now - _basaltSince).TotalSeconds : 0, // seconds since the start
    };

    private static object WebBasaltEngine(BasaltPreset p) => new { kv = p.Kv, kvResident = p.KvResident, spec = p.Spec, oneAtATime = p.OneAtATime, ramReserve = p.RamReserve, residentGib = p.ResidentGib, vramReserve = p.VramReserve };

    // The engine rows of a start or a save: each a listed value (kv one the pack's model takes), a missing one the saved one; the
    // RAM guard off with Auto for the experts gets the 35 GB cap, as the popover. null: a value not offered.
    // from: the saved values a missing one keeps (null: the pill's).
    private BasaltPreset? WebBasaltChoice(JsonElement body, string pack, BasaltPreset? from = null)
    {
        from ??= BasaltChoices();
        int Int(string key, int saved, int[] list) => body.TryGetProperty(key, out var v) ? v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && list.Contains(n) ? n : -1 : saved;
        var kv = WebField(body, "kv") is { Length: > 0 } k ? k : from.Kv;
        var p = new BasaltPreset
        {
            Pack = pack, Kv = kv, Vision = WebBool(body, "vision") ?? from.Vision, OneAtATime = WebBool(body, "oneAtATime") ?? from.OneAtATime,
            Context = Int("context", from.Context, Basalt.Contexts),
            KvResident = Int("kvResident", from.KvResident, Basalt.KvResidents), Spec = Int("spec", from.Spec, Basalt.Specs),
            RamReserve = Int("ramReserve", from.RamReserve, [.. Basalt.RamReserves.Select(gb => gb * 1024)]),
            ResidentGib = Int("residentGib", from.ResidentGib, Basalt.ResidentGibs), VramReserve = Int("vramReserve", from.VramReserve, Basalt.VramReserves),
            Uncensored = WebBool(body, "uncensored") ?? from.Uncensored, // a switch only: the refusal file is always this PC's own
        };
        if (body.TryGetProperty("uncensored", out var u) && u.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return null;
        if (!Basalt.KvFormats(Basalt.PackArch(pack)).Contains(kv) || new[] { p.Context, p.KvResident, p.Spec, p.RamReserve, p.ResidentGib, p.VramReserve }.Contains(-1))
            return null;
        if (p is { RamReserve: 0, ResidentGib: 0 })
            p.ResidentGib = Basalt.GuardOffCap;
        return p;
    }

    // The phone names a pack by path, or a preset by name: only one of the list (this PC's, or the primary's) is started.
    private async Task<(int, object)> WebBasaltSet(JsonElement body)
    {
        var action = WebField(body, "action");
        if (action is not ("start" or "stop" or "save" or "delete"))
            return (400, new { error = "The body is not {\"action\":\"start\"|\"stop\"|\"save\"|\"delete\"}" });
        if (action is "save" or "delete") // the popover's Save as preset… and Delete: this PC's presets only, as the popover
        {
            if (_settings.ShareHost.Length > 0)
                return (409, new { error = "The presets are the primary PC's: change them there" });
            var name = WebField(body, "name").Trim();
            if (name.Length == 0)
                return (400, new { error = "The preset has no name" });
            var at = _settings.BasaltPresets.FindIndex(p => p.Name == name);
            if (action == "delete")
            {
                if (at < 0)
                    return (404, new { error = "No preset of that name" });
                _settings.BasaltPresets.RemoveAt(at);
                if (_settings.BasaltPreset == name)
                    _settings.BasaltPreset = "";
            }
            else
            {
                var packs = await BasaltPackListAsync();
                if (!packs.Contains(WebField(body, "pack"), StringComparer.OrdinalIgnoreCase))
                    return (400, new { error = "That model is not one of this PC's Basalt models" });
                if (WebBasaltChoice(body, WebField(body, "pack")) is not { } saved)
                    return (400, new { error = "A setting is not one the PC offers" });
                saved.Name = name;
                if (at >= 0)
                    _settings.BasaltPresets[at] = saved;
                else
                    _settings.BasaltPresets.Add(saved);
                _settings.BasaltPreset = name;
            }
            _settings.Save();
            return (200, await WebBasaltStateAsync());
        }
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
                var start = BasaltStartAsync(preset.Pack, preset.Vision, preset.Name); // saves the pack before its first await
                SelectEngineWorker(EnsureBasaltWorker()); // as the pill's start: Chat and Code talk to Basalt
                await start;
            }
            else if (_basaltState == "off") // still off after the look at the primary: the start goes ahead
            {
                if (body.TryGetProperty("context", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var size) && Basalt.Contexts.Contains(size))
                    _settings.BasaltContext = size; // saved with the others by BasaltStartAsync
                pack = pack.Length > 0 ? pack : BasaltDefaultPack(packs);
                if (_settings.ShareHost.Length == 0) // the engine rows, as the popover's Start saves them (a connected PC: the primary's)
                {
                    if (WebBasaltChoice(body, pack) is not { } s)
                        return (400, new { error = "A setting is not one the PC offers" });
                    (_settings.BasaltKv, _settings.BasaltKvResident, _settings.BasaltSpec, _settings.BasaltOneAtATime, _settings.BasaltRamReserve, _settings.BasaltResidentGib, _settings.BasaltVramReserve, _settings.BasaltUncensored)
                        = (s.Kv, s.KvResident, s.Spec, s.OneAtATime, s.RamReserve, s.ResidentGib, s.VramReserve, s.Uncensored);
                }
                var start = BasaltStartAsync(pack, WebBool(body, "vision") ?? _settings.BasaltVision, ""); // chosen by hand: Custom
                SelectEngineWorker(EnsureBasaltWorker());
                await start;
            }
        }
        else if (action == "stop" && _basaltState != "off")
            await BasaltPressAsync(); // not off: the press stops it
        return action == "start" && _basaltState == "off"
            ? (500, new { error = _basaltError.Length > 0 ? _basaltError : "Basalt did not start" })
            : (200, await WebBasaltStateAsync());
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
            (_settings.ChatWorker, _settings.CodeTalkWorker) = ("", ""); // the pill's start (BasaltSmoke) picked it already
            _settings.Save();
            if (Json(await api("POST", new { action = "start", pack, context = 262144 })) is var started && !started.StartsWith("200 {\"state\":\"starting\"")
                || !Spawns().Contains($"--model {pack} ") || !Spawns().Contains("--max-context 262144") || AppSettings.Load() is not { BasaltContext: 262144 } saved || saved.BasaltPack != pack)
                return Fail($"POST start: {started}, spawns [{Spawns()}]");
            if (EnsureBasaltWorker()!.Role is var bw && (AppSettings.Load() is not { } picked || picked.ChatWorker != bw || picked.CodeTalkWorker != bw || !picked.ChatCards.Contains(bw)))
                return Fail("the phone's start did not pick the Basalt worker");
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
                || Spawns() != $"serve --model {pack} --port {_settings.BasaltPort} --max-context 65536 --kv fp16 --fit-max-tokens --max-running 5 --vision off --ram-reserve-mib 4096"
                || AppSettings.Load() is not { BasaltPreset: "Web", BasaltKv: "fp16", BasaltSpec: 0 })
                return Fail($"POST start with a preset: {preset}, spawns [{Spawns()}]");
            await api("POST", new { action = "stop" });

            // The engine rows, as the popover's Start: each reaches the serve and is saved; the guard off with Auto takes 35 GB;
            // a value not offered is refused before anything spawns. GET lists the rows and the pack's KV formats.
            if (Json(await api("GET", null)) is var listed && (!listed.Contains("\"engine\":true") || !listed.Contains("\"kv\":[\"fp16\",\"fp8\",\"int8\"") || !listed.Contains("\"guardOffCap\":35")))
                return Fail("GET's engine rows: " + listed);
            lock (spawns) spawns.Clear();
            if ((await api("POST", new { action = "start", pack, kv = "nope" })).Item1 != 400 || (await api("POST", new { action = "start", pack, spec = 3 })).Item1 != 400 || spawns.Count > 0)
                return Fail($"a value not offered: spawns [{Spawns()}]");
            if (Json(await api("POST", new { action = "start", pack, context = 65536, kv = "fp16", spec = 2, oneAtATime = false, kvResident = 20480, ramReserve = 0, residentGib = 0, vramReserve = 1024 })) is var custom
                && !custom.StartsWith("200 {\"state\":\"starting\"") || !Spawns().Contains("--kv fp16 --fit-max-tokens --kv-resident 20480 --max-running 5 --spec 2") || !Spawns().Contains("--ram-reserve-mib 0 --resident-budget-gib 35 --vram-reserve-mib 1024")
                || AppSettings.Load() is not { BasaltKv: "fp16", BasaltSpec: 2, BasaltOneAtATime: false, BasaltResidentGib: 35, BasaltVramReserve: 1024, BasaltPreset: "" })
                return Fail($"POST start with engine rows: {custom}, spawns [{Spawns()}]");
            await api("POST", new { action = "stop" });
            // Uncensored: only a bool is taken (a path is refused), and the refusal file is the PC's own, beside the pack's folder.
            var un = Path.Combine(tmp, "fn", "Qwen3.8-Flash-Next.basalt");
            var rf = Path.Combine(tmp, "Flash-Next-refusal-direction.gguf");
            Directory.CreateDirectory(Path.GetDirectoryName(un)!);
            File.WriteAllText(un, "");
            File.WriteAllText(rf, "");
            lock (spawns) spawns.Clear();
            if ((await api("POST", new { action = "start", pack = un, uncensored = @"C:\x.gguf" })).Item1 != 400 || spawns.Count > 0)
                return Fail($"a non-bool uncensored: spawns [{Spawns()}]");
            if (Json(await api("GET", null)) is var listedUn && !listedUn.Contains("\"refusal\":true"))
                return Fail("GET's refusal: " + listedUn);
            if (Json(await api("POST", new { action = "start", pack = un, uncensored = true })) is var unStarted && !unStarted.StartsWith("200")
                || !Spawns().EndsWith($"--control-vector-scaled {rf.Replace('\\', '/')}:1.0 --cvec-mode project --cvec-dir per-layer") || AppSettings.Load() is not { BasaltUncensored: true })
                return Fail($"POST start uncensored: {unStarted}, spawns [{Spawns()}]");
            await api("POST", new { action = "stop" });
            // Save as preset… and Delete
            if (Json(await api("POST", new { action = "save", name = "Web2", pack, context = 98304, kv = "int8", spec = 4, oneAtATime = true, kvResident = 0, ramReserve = 4096, residentGib = 0, vramReserve = 0 })) is var savedPreset
                && !savedPreset.Contains("{\"name\":\"Web2\"") || !savedPreset.Contains("\"preset\":\"Web2\"") || AppSettings.Load().BasaltPresets.Find(p => p.Name == "Web2") is not { Context: 98304, RamReserve: 4096 })
                return Fail("Save as preset: " + savedPreset);
            if ((await api("POST", new { action = "save", name = "X", pack = @"C:\Windows\x.basalt" })).Item1 != 400 || (await api("POST", new { action = "delete", name = "Nope" })).Item1 != 404)
                return Fail("a save of a foreign pack or an unknown delete was not refused");
            if (Json(await api("POST", new { action = "delete", name = "Web2" })) is var deleted && deleted.Contains("Web2") || AppSettings.Load().BasaltPresets.Any(p => p.Name == "Web2"))
                return Fail("Delete: " + deleted);
            var host = _settings.ShareHost;
            try
            {
                _settings.ShareHost = "basalt-smoke.invalid"; // a connected PC whose primary never answers (.invalid never resolves)
                if ((await api("POST", new { action = "delete", name = "Web" })).Item1 != 409)
                    return Fail("a connected PC changed the primary's presets");
                if (Json(await api("POST", new { action = "start" })) is var unreachable && (!unreachable.StartsWith("500") || !unreachable.Contains("Cannot reach the primary PC")))
                    return Fail("a start with the primary out of reach does not say why: " + unreachable);
            }
            finally { _settings.ShareHost = host; }
            return true;
        }
        finally { Directory.Delete(tmp, true); }
    }
}
