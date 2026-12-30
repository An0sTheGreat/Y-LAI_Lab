using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// The phone app's Models and Agents screens (MainWindow.WebApp.cs routes /api/workers, /api/worker/{role}/..., /api/models/local,
// /api/favorites): the workers as the desktop lists them, a worker's options as its worker tab shows them, and every write
// through the desktop's own calls (AddCustomWorker, RenameTo, SetChatCard, RemoveWorker, SaveWorkerModel, AssignModel), so
// the desktop shows the change. Never a dialog: a save while the models work says when it takes effect instead.
public partial class MainWindow
{
    private const string WebBusyText = "Wait for the reply or run to finish";
    private const string WebLoadNote = "Takes effect from the next load";

    // A worker as its tab reads it: Path/Role the built-in role's config.json and roles.<role> (the planner's while VOICE
    // follows MAIN), Current its configured values, Load its auto_load (for its GGUF), Inherited a custom worker's Implementer values.
    private sealed record WebWorkerState(RoleCard Card, string Path, JsonObject? Role, bool FollowsMain, LauncherLogic.RemoteRole? Remote,
        Dictionary<string, string> Current, JsonObject? Load, Dictionary<string, string>? Inherited, string Folder, string Hub, int Version);

    private sealed record WebGgufRead(Dictionary<string, string>? Meta, (long Model, long Vision) Files, long MtpHead);

    // UI thread; throws when config.json can't be read (as ModelSettingsBody's read).
    private WebWorkerState WebState(RoleCard card)
    {
        var (folder, hub, w) = (_settings.ModelsFolder ?? "", LauncherLogic.HubCache(), LauncherLogic.RunsHere(card.Config, _settings.ShareHost, OwnModel)); // as this PC runs it
        if (card.IsCustom)
            return new(card, "", null, false, w.Remote, ModelOptions.Effective(w),
                w.ModelPath is { } p ? new JsonObject { ["model_path"] = p, ["gguf_variant"] = w.ModelVariant, ["gguf_file"] = w.GgufFile } : null,
                LauncherLogic.InheritedOptions(ActiveConfigPath(), LauncherLogic.TemplateConfig(_workflowRoot)), folder, hub, _localModelsVersion);
        var path = ActiveConfigPath();
        var roles = JsonNode.Parse(File.ReadAllText(path))!["roles"]!.AsObject();
        var follows = LauncherLogic.FollowsLead(card.Role, roles);
        var role = roles[follows ? "planner" : card.Role]!.AsObject();
        return new(card, path, role, follows, LauncherLogic.ReadRemoteRole(path, follows ? "planner" : card.Role), ModelOptions.Read(role),
            role["auto_load"]?.DeepClone() as JsonObject, null, folder, hub, _localModelsVersion);
    }

    // The worker's GGUF header and file sizes, off the UI thread; cached per load, folder and models version.
    // ponytail: never evicted; one small entry per model a worker pointed at while the app runs.
    private readonly ConcurrentDictionary<string, WebGgufRead> _webGguf = new();
    private Task<WebGgufRead> WebGguf(WebWorkerState s)
    {
        var key = $"{s.Version}|{s.Folder}|{s.Hub}|{s.Load?.ToJsonString()}";
        return _webGguf.TryGetValue(key, out var hit) ? Task.FromResult(hit) : Task.Run(() =>
        {
            var (meta, files, head) = VramEstimate.Read(LauncherLogic.ResolveGguf(s.Load, s.Folder, s.Hub));
            return _webGguf[key] = new(meta, files, head);
        });
    }

    // The installed models as the picker lists them (FindLocalGgufs + DescribeChoices), off the UI thread; cached until the
    // models version, folder or Hugging Face cache changes.
    private (int Version, string Folder, string Hub, List<PickerEntry> Entries)? _webLocal;
    private async Task<List<PickerEntry>> WebLocalEntries()
    {
        var (version, folder, hub) = await Dispatcher.InvokeAsync(() => (_localModelsVersion, _settings.ModelsFolder ?? "", LauncherLogic.HubCache()));
        if (_webLocal is { } cached && cached.Version == version && cached.Folder == folder && cached.Hub == hub
            && await Task.Run(() => cached.Entries.All(e => File.Exists(e.File)))) // a file deleted outside the app changes no version
            return cached.Entries;
        var choices = await FetchModelChoicesAsync();
        var entries = await Task.Run(() => DescribeChoices(choices, folder, hub).Where(e => File.Exists(e.File)).ToList()); // only files on disk
        _webLocal = (version, folder, hub, entries);
        return entries;
    }

    // Reads the worker on the UI thread and its GGUF off it, then runs act on the UI thread with them and its defaults (Base:
    // ModelOptions.Defaults, none for a remote worker). Unknown role: 404.
    private async Task<(int, object)> WebWithWorker(string role, Func<WebWorkerState, Dictionary<string, string>, WebGgufRead, (int, object)> act)
    {
        WebWorkerState? s;
        try { s = await Dispatcher.InvokeAsync(() => CardFor(role) is { } card ? WebState(card) : null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NullReferenceException or InvalidOperationException)
        {
            return (500, new { error = "Could not read config.json: " + e.Message });
        }
        if (s is null)
            return WebNotFound;
        var steps = await Dispatcher.InvokeAsync(AppToolSteps);
        var gguf = await WebGguf(s);
        var bases = WebBases(s, gguf, s.Card.Config.Purpose, steps);
        return await Dispatcher.InvokeAsync(() => act(s, bases, gguf));
    }

    private string WebSource(LauncherLogic.RemoteRole? remote) => remote is null ? "local"
        : _settings.ShareHost is { Length: > 0 } host && remote.BaseUrl.Trim().TrimEnd('/') == ModelShare.ChatUrl(host) ? "primary" : "api";

    // Whether the key a remote worker names is there (never the key itself).
    private static bool WebHasKey(string keyEnv) =>
        keyEnv.Trim() is { Length: > 0 } name && (ApiKeys.Has(name) || Environment.GetEnvironmentVariable(name) is { Length: > 0 });

    private static string WebPickerGroup(string group) => group == PickerGroups[1] ? "vision" : group == PickerGroups[2] ? "image" : "text";

    private (int, object) WebWorkers() => (200, new
    {
        busy = ModelsWorking,
        purposes = Purposes.All.Select(p => new { id = p.Id, name = p.Name, description = p.Description }), // Add worker's sheet, in the desktop picker's order
        workers = _cards.Where(c => c.Role != Tandem.Partner || _settings.WorkflowMode == "tandem").Select(c => // PARTNER: the Tandem workflow's only
        {
            LauncherLogic.RemoteRole? remote;
            try { remote = WebState(c).Remote; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NullReferenceException or InvalidOperationException) { remote = null; }
            return new
            {
                role = c.Role, title = c.Title, custom = c.IsCustom, kind = c.IsCustom ? c.Config.Kind : "", shown = c.Role == "planner" || _settings.ChatCards.Contains(c.Role),
                source = WebSource(remote), model = c.ModelName, quant = c.Quant, problem = c.SetupProblem ?? "",
            };
        }).ToList(),
    });

    // purpose: the phone's purpose sheet's answer (a Purposes id, "" Default); absent or unknown is refused, so no worker skips the choice.
    private (int, object) WebAddWorker(JsonElement body) => ModelsWorking ? (409, new { error = WebBusyText })
        : body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("purpose", out _) || Purposes.All.All(p => p.Id != WebField(body, "purpose"))
            ? (400, new { error = "Pick what the worker is for" })
        : (200, new { role = AddCustomWorker(WebField(body, "purpose"), select: false).Role });

    // GET /api/worker/{role}: options as the worker tab's editors show them (value: ModelOptions.Prefill; default: Base).
    private async Task<(int, object)> WebWorker(string role)
    {
        var entries = await WebLocalEntries();
        List<ModelPreset>? shared;
        try { shared = await WebPrimaryPresets(role); }
        catch (Exception e) when (WebNetFailure(e)) { shared = []; } // ponytail: the primary PC unreachable lists no presets; the preset routes say why
        var packs = await WebStartPacksAsync(role);
        var (load, loadError) = await WebPrimaryLoad(role);
        return await WebWithWorker(role, (s, bases, _) => (200, WebWorkerBody(s, bases, entries, shared, packs, load, loadError)));
    }

    // A worker on the primary PC's shared model: its load options (auto_load keys but the quant, the primary's file) live
    // there (GET /share/load), as the desktop's Model Settings reads them. (null, ""): not such a worker; (null, error): unread.
    private static readonly HashSet<string> WebPrimaryLoadKeys = ModelOptions.All.Where(o => o.Target == "auto_load" && o.Key != "gguf_variant").Select(o => o.Key).ToHashSet();
    private async Task<(Dictionary<string, string>? Load, string Error)> WebPrimaryLoad(string role)
    {
        if (await Dispatcher.InvokeAsync(() => WebPrimaryTarget(role)) is not { } t)
            return (null, "");
        try { return (await _webShareLoad(t.Host, t.Model, null), ""); }
        catch (Exception e) when (WebNetFailure(e)) { return (null, "The load options run on the primary PC and could not be read: " + e.Message); }
    }

    // The primary PC's host and the shared model a worker runs there; null for any other worker. UI thread.
    private (string Host, string Model)? WebPrimaryTarget(string role)
    {
        try { return CardFor(role) is { } card && WebState(card).Remote is { } r && WebSource(r) == "primary" ? (_settings.ShareHost, r.Model.Trim()) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NullReferenceException or InvalidOperationException) { return null; }
    }

    // GET /share/load (changes null) or POST it, then the answer read again; the smoke swaps in a stand-in.
    private Func<string, string, IReadOnlyDictionary<string, string>?, Task<Dictionary<string, string>>> _webShareLoad = async (host, model, changes) =>
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var (url, key) = (ModelShare.ImagesUrl(host), WebKey(ModelShare.KeyEnv) ?? "");
        if (changes is not null)
            await ImageShare.SaveLoadAsync(http, url, key, model, changes, CancellationToken.None);
        return changes is not null ? [] : await ImageShare.FetchLoadAsync(http, url, key, model, CancellationToken.None);
    };

    // Save for a primary-PC worker: the phone's changed load options go to the primary first (POST /share/load, checked as the
    // desktop checks them), then the rest as for any worker (WebSaveWorker keeps this PC's load values for a remote worker).
    private async Task<(int, object)> WebSaveWorkerPost(string role, JsonElement body)
    {
        var sent = false;
        if (WebFields(body) is { } phone && phone.Where(p => WebPrimaryLoadKeys.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value.Trim().Length == 0 ? "" : p.Value) is { Count: > 0 } changes
            && await Dispatcher.InvokeAsync(() => WebPrimaryTarget(role)) is { } t)
        {
            var errors = ModelOptions.Apply(new JsonObject { ["auto_load"] = new JsonObject { ["model_path"] = t.Model } }, changes, includeLoad: true);
            if (errors.Count > 0)
                return (400, new { errors });
            try { await _webShareLoad(t.Host, t.Model, changes); }
            catch (Exception e) when (WebNetFailure(e)) { return (502, new { error = "Not saved on the primary PC: " + e.Message }); }
            Log($"Phone: load options saved on the primary PC for {t.Model}");
            sent = true;
        }
        var result = await WebWithWorker(role, (s, bases, gguf) => WebSaveWorker(s, bases, body, gguf));
        return await WebSaved(role, sent && result.Item1 == 200 ? (200, "Saved on the primary PC: the model reloads there on its next use") : result);
    }

    // UI thread (inside WebWithWorker's act); packs: Start with's, read off it (WebStartPacksAsync).
    // primaryLoad: a primary-PC worker's load options as the primary has them (WebPrimaryLoad); loadError: they could not be read,
    // so its load rows are left out, as the desktop hides them.
    private object WebWorkerBody(WebWorkerState s, Dictionary<string, string> bases, List<PickerEntry> entries, List<ModelPreset>? shared, List<object> packs,
        Dictionary<string, string>? primaryLoad = null, string loadError = "")
    {
        var (card, r, shown) = (s.Card, s.Remote, ModelOptions.Prefill(s.Current, bases));
        if (primaryLoad is not null)
            foreach (var key in WebPrimaryLoadKeys)
                shown[key] = primaryLoad.GetValueOrDefault(key, "");
        var (path, variant, file) = (s.Load?["model_path"]?.ToString(), s.Load?["gguf_variant"]?.ToString(), s.Load?["gguf_file"]?.ToString());
        var label = r is null && path is not null
            ? entries.FirstOrDefault(e => e.Choice.LoadPath == path && e.Choice.Variant == variant && (file is null || e.Choice.File == file))?.Choice.Label ?? "" : "";
        return new
        {
            role = card.Role, title = card.Title, followsMain = s.FollowsMain, source = WebSource(r), // custom: the object below, null for a built-in
            // missing: the saved model's file is not among the models on this PC's disk
            model = new { name = card.ModelName, quant = card.Quant, label,
                missing = r is null && path is not null && !entries.Any(e => e.Choice.LoadPath == path && (file is null || e.Choice.File == file)) },
            remote = r is null ? null : new
            {
                service = RemoteCatalog.ServiceFor(r.BaseUrl)?.Id ?? "custom", baseUrl = r.BaseUrl, model = r.Model, keyEnv = r.KeyEnv, hasKey = WebHasKey(r.KeyEnv),
                provider = r.Provider, sortPrice = r.SortPrice, maxInput = r.MaxInput, maxOutput = r.MaxOutput,
            },
            loadError,
            options = ModelOptions.All.Where(o => loadError.Length == 0 || !WebPrimaryLoadKeys.Contains(o.Key)).Select(o => (Option: o, Group: SettingsGroupOf(o.Key))).Select(x => new
            {
                key = x.Option.Key, label = x.Option.Label, group = x.Group, kind = x.Option.Kind.ToString(), value = shown[x.Option.Key],
                @default = bases.GetValueOrDefault(x.Option.Key, ""), min = x.Option.Min == double.MinValue ? (double?)null : x.Option.Min,
                max = x.Option.Max >= int.MaxValue ? (double?)null : x.Option.Max, choices = x.Option.Values,
                help = ModelOptions.Descriptions.GetValueOrDefault(x.Option.Key, x.Option.Help), advanced = AdvancedGroups.Contains(x.Group),
                apiOnly = ModelOptions.ApiOnly.Contains(x.Option.Key), load = x.Option.Target == "auto_load", // hidden for a Remote API worker, as on the desktop
            }).ToList(),
            custom = card.IsCustom ? new { kind = card.Config.Kind, description = card.Config.Description, systemPrompt = card.Config.SystemPrompt } : null,
            chatSystemPrompt = card.IsCustom || s.FollowsMain ? null : s.Role?["chat_system_prompt"]?.ToString() ?? "", // SYSTEM PROMPT (CHAT); null: not offered (a custom worker's is in custom)
            presets = WebPresetsBody(s, shown, shared),
            purpose = Purposes.Of(card.Config.Purpose).Id, // the Purpose select: these items, as the desktop header's
            purposes = Purposes.All.Select(p => new { id = p.Id, name = p.Name, description = p.Description }),
            startWith = WebStartWith(card.Role, packs), // Start with Basalt / Strata
        };
    }

    // The save's chatSystemPrompt (roles.<role>.chat_system_prompt, blank removes it); null when the phone didn't send one.
    private static string? WebChatPrompt(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty("chatSystemPrompt", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : null;

    // Start with Basalt / Strata (MainWindow.StartWith.cs): the kind, the preset ("": Custom), whether it was deleted, and the presets;
    // basalt / strata: the settings it starts with while on (BASALT / STRATA SETTINGS' rows); packs: the Model row's, the agent's
    // saved pack kept when gone (WebStartPacksAsync, none unless Basalt is on); engine: the engine rows are this PC's (as /api/basalt);
    // strata.engineOptions: Strata's Engine rows (Strata.EngineOptions, as the desktop's StrataRows; "" is the default). UI thread.
    private object WebStartWith(string role, List<object> packs)
    {
        var on = StartOf(role);
        var b = WebStartBasaltOf(role);
        var t = on?.Kind == "strata" ? on.Strata ?? _settings.StartWith[role].Strata ?? StrataChoices() : null;
        return new
        {
            kind = on?.Kind ?? "", preset = on is null ? "" : _settings.StartWith[role].Preset, deleted = on?.Deleted == true,
            presets = new { basalt = BasaltPresetList().Select(p => p.Name).ToList(), strata = _settings.StrataPresets.Select(p => p.Name).ToList() },
            basalt = b is null ? null : new { pack = b.Pack, context = b.Context, kv = b.Kv, spec = b.Spec, vision = b.Vision, uncensored = b.Uncensored, oneAtATime = b.OneAtATime,
                ramReserve = b.RamReserve, kvResident = b.KvResident, residentGib = b.ResidentGib, vramReserve = b.VramReserve, pleIo = b.PleIo, drafter = b.Drafter,
                learnPlacement = b.LearnPlacement, relaxedDrafting = b.RelaxedDrafting },
            strata = t is null ? null : new { vision = t.Vision, projection = t.Projection, context = t.Context, engine = t.Engine, model = t.Model,
                models = _strataModels.Select(m => new { id = m.Value, name = m.Name }).ToList(),
                engineOptions = Strata.EngineOptions.Select(o => new { key = o.Key, label = o.Name, kind = "Choice", choices = o.Values, @default = o.Default, help = o.Hint }).ToList() },
            packs,
            engine = _settings.ShareHost.Length == 0,
        };
    }

    // The Basalt settings the agent starts with (null: it doesn't start with Basalt). UI thread.
    private BasaltPreset? WebStartBasaltOf(string role) =>
        StartOf(role) is { Kind: "basalt" } on ? on.Basalt ?? _settings.StartWith[role].Basalt ?? BasaltChoices() : null;

    // Start with's packs, their files read off the UI thread; none unless the agent starts with Basalt (the Model row is only then shown).
    private async Task<List<object>> WebStartPacksAsync(string role)
    {
        var (b, connected) = await Dispatcher.InvokeAsync(() => (WebStartBasaltOf(role), _settings.ShareHost.Length > 0));
        if (b is null)
            return [];
        var packs = await BasaltPackListAsync();
        return await Task.Run(() => WebPacks(packs, b.Pack, connected));
    }

    // POST /api/worker/{role}/startwith {kind, preset?, basalt?, strata?}: as the desktop's switches and preset list (SetStartWith);
    // basalt / strata: a row changed by hand, saved as Custom (StartWithPanel's wire). 400 with why.
    private async Task<(int, object)> WebSaveStartWith(string role, JsonElement body)
    {
        var packs = await BasaltPackListAsync();
        var (status, result) = await Dispatcher.InvokeAsync(() => CardFor(role) is not { } card ? WebNotFound : WebSetStartWith(card, body, packs));
        if (status != 200)
            return (status, result);
        var packList = await WebStartPacksAsync(role);
        return (200, new { ok = true, startWith = await Dispatcher.InvokeAsync(() => WebStartWith(role, packList)) });
    }

    private (int, object) WebSetStartWith(RoleCard card, JsonElement body, IReadOnlyList<string> packs)
    {
        string? Text(string name) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var kind = Text("kind") ?? "";
        var rows = body.ValueKind == JsonValueKind.Object ? body.EnumerateObject().Where(x => x.Name is "basalt" or "strata").ToList() : [];
        if (rows.Count == 0)
        {
            if (SetStartWith(card.Role, kind, Text("preset")) is { } error)
                return (400, new { error });
        }
        else if (rows is not [{ Value.ValueKind: JsonValueKind.Object } row] || row.Name != kind)
            return (400, new { error = "Send the settings of the kind that is on" });
        else if (_settings.StartWith.GetValueOrDefault(card.Role) is not { } w || w.Kind != kind)
            return (400, new { error = $"Start with {(kind == "basalt" ? "Basalt" : "Strata")} is off" });
        else if ((kind == "basalt" ? WebStartBasalt(card.Role, w, row.Value, packs) : WebStartStrata(card.Role, w, row.Value)) is { } error)
            return (400, new { error });
        WebRefreshTab(card);
        return WebOk;
    }

    // A Basalt row changed by hand: the agent's settings with the given ones (each one the rows offer), Custom. null, or why not.
    // A connected PC starts the primary's Basalt with the primary's engine settings (as /api/basalt's start): only the pack, vision
    // and context are taken, the engine rows ignored.
    private string? WebStartBasalt(string role, StartWith w, JsonElement o, IReadOnlyList<string> packs)
    {
        var connected = _settings.ShareHost.Length > 0;
        if (connected)
            o = JsonSerializer.SerializeToElement(o.EnumerateObject().Where(x => x.Name is "pack" or "vision" or "context").ToDictionary(x => x.Name, x => x.Value));
        var from = StartOf(role)?.Basalt ?? w.Basalt ?? BasaltChoices();
        var pack = o.TryGetProperty("pack", out _) ? WebField(o, "pack") : from.Pack;
        if (!packs.Contains(pack, StringComparer.OrdinalIgnoreCase) && pack != from.Pack)
            return "That model is not one of the Basalt models";
        if (WebBasaltChoice(o, pack, from) is not { } b || o.TryGetProperty("pleIo", out _) && !Basalt.PleIos.Contains(WebField(o, "pleIo")))
            return "A setting is not one the PC offers";
        (b.PleIo, b.Drafter) = (WebField(o, "pleIo") is { Length: > 0 } io ? io : from.PleIo, o.TryGetProperty("drafter", out _) ? WebField(o, "drafter") : from.Drafter);
        (b.LearnPlacement, b.RelaxedDrafting) = (WebBool(o, "learnPlacement") ?? from.LearnPlacement, WebBool(o, "relaxedDrafting") ?? from.RelaxedDrafting);
        // a drafter the pack lacks is refused at start: given, or the pack changed, it must be one the pack holds
        if (!connected && (o.TryGetProperty("drafter", out _) || o.TryGetProperty("pack", out _)) && b.Drafter.Length > 0 && !WebDrafters(pack).Contains(b.Drafter))
            return "That pack has no such drafter";
        (w.Preset, w.Basalt) = ("", b);
        _settings.Save();
        return null;
    }

    // A Strata row changed by hand, as WebStartBasalt: the context, model and engine rows each one the rows offer.
    private string? WebStartStrata(string role, StartWith w, JsonElement o)
    {
        var t = Copy(StartOf(role)?.Strata ?? w.Strata ?? StrataChoices());
        t.Name = "";
        if (o.TryGetProperty("context", out var c))
        {
            if (c.ValueKind != JsonValueKind.Number || !c.TryGetInt32(out var size) || !Strata.Contexts.Contains(size))
                return "That context length is not one Strata offers";
            t.Context = size;
        }
        if (o.TryGetProperty("model", out var m))
        {
            if (m.ValueKind != JsonValueKind.String || m.GetString() is { Length: > 0 } mv && !Strata.IsModel(mv))
                return "That is not a Strata model";
            t.Model = m.GetString()!;
        }
        if (o.TryGetProperty("engine", out var e))
        {
            if (e.ValueKind != JsonValueKind.Object || e.EnumerateObject().Any(x => x.Value.ValueKind != JsonValueKind.String
                    || !Strata.EngineOptions.Any(opt => opt.Key == x.Name && (x.Value.GetString() == "" || opt.Values.Contains(x.Value.GetString())))))
                return "An engine setting is not one Strata offers";
            t.Engine = e.EnumerateObject().Where(x => x.Value.GetString() != "").ToDictionary(x => x.Name, x => x.Value.GetString()!);
        }
        (t.Vision, t.Projection) = (WebBool(o, "vision") ?? t.Vision, WebBool(o, "projection") ?? t.Projection);
        (w.Preset, w.Strata) = ("", t);
        _settings.Save();
        return null;
    }

    // POST /api/worker/{role}/load: the picker's Load, as the desktop's (LoadRoleAsync): 202 while it loads, 409 while a reply, run or
    // another load works. The phone follows it through the status bar's events as the desktop's progress bar does.
    private (int, object) WebLoadWorker(RoleCard card)
    {
        if (_chatBusy || _process is not null || _loadingRole is not null)
            return (409, new { error = "Wait for the reply, run or load to finish" });
        Forget(LoadRoleAsync(card.Role, card.Title));
        return (202, new { ok = true, loading = card.Role });
    }

    // POST /api/worker/{role}/...: remove, rename, shown and tandem on the UI thread; the rest read the worker's GGUF first.
    private async Task<(int, object)> WebWorkerPost(string rest, JsonElement body)
    {
        var cut = rest.IndexOf('/');
        if (cut <= 0)
            return WebNotFound;
        var (role, action) = (rest[..cut], rest[(cut + 1)..]);
        // A locked worker (its Model settings padlock) still runs; only its model settings refuse to change.
        if (action is "primary" or "remote" or "preset/apply" or "save" or "model" or "local" or "rename" &&
            await Dispatcher.InvokeAsync(() => CardFor(role)?.Config.Locked == true))
            return (423, new { error = WorkerSetting.LockedText });
        return action switch
        {
            "primary" => await WebSaved(role, await Dispatcher.InvokeAsync(() => WebUsePrimary(role, WebField(body, "model").Trim()))),
            "remote" => await WebSaved(role, await Dispatcher.InvokeAsync(() => WebApplyRemote(role, body))),
            "preset/apply" or "preset/save" or "preset/delete" => await WebPreset(role, action["preset/".Length..], body),
            "load" => await Dispatcher.InvokeAsync(() => CardFor(role) is { } card ? WebLoadWorker(card) : WebNotFound),
            "startwith" => await WebSaveStartWith(role, body),
            "remove" or "rename" or "shown" => await Dispatcher.InvokeAsync(() => CardFor(role) is not { } card ? WebNotFound
                : action == "remove" ? WebRemoveWorker(card) : action == "rename" ? WebRenameWorker(card, body) : WebShowWorker(card, body)),
            "save" => await WebSaveWorkerPost(role, body),
            "vram" => await WebWithWorker(role, (s, bases, gguf) => WebVram(s, bases, gguf, body)),
            "model" => await WebPickModel(role, WebField(body, "label")),
            "local" => await WebSaved(role, await WebWithWorker(role, (s, _, _) => WebToLocal(s))),
            _ => WebNotFound,
        };
    }

    private static readonly (int, object) WebOk = (200, new { ok = true });

    private (int, object) WebRemoveWorker(RoleCard card)
    {
        if (!card.IsCustom)
            return (403, new { error = "A built-in worker can't be removed" });
        if (ModelsWorking)
            return (409, new { error = WebBusyText });
        HoldWorkerTab(() =>
        {
            var selected = card.IsSelected;
            RemoveWorker(card);
            if (selected) // its tab is gone: LEAD's shows, as when a shown tab is hidden
                SelectWorker(CardFor("planner"));
        });
        Log($"{card.Title}: removed");
        return WebOk;
    }

    private (int, object) WebRenameWorker(RoleCard card, JsonElement body)
    {
        if (!card.IsCustom)
            return (403, new { error = "A built-in worker can't be renamed" });
        if (RenameTo(card, WebField(body, "title")) is { } problem)
            return (400, new { error = problem });
        WebRefreshTab(card);
        return WebOk;
    }

    private (int, object) WebShowWorker(RoleCard card, JsonElement body)
    {
        if (card.Role == "planner")
            return (403, new { error = "LEAD is always shown in Chat" });
        if (WebFlag(body, "shown") is not { } shown)
            return (400, new { error = "Bad value for shown" });
        SetChatCard(card.Role, shown, select: false);
        return WebOk;
    }

    private static bool? WebFlag(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    // body.fields as strings (null: not an object; absent: none).
    private static Dictionary<string, string>? WebFields(JsonElement body) =>
        body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("fields", out var f) ? new()
        : f.ValueKind != JsonValueKind.Object ? null
        : f.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.ValueKind switch { JsonValueKind.String => p.Value.GetString()!, JsonValueKind.Null => "", _ => p.Value.GetRawText() });

    // The worker tab shows the phone's change, unless the desktop has unsaved edits there (RefreshWorkerTab without force): then
    // the last write wins, by design. The phone's save is on disk, the tab keeps its edits, and the desktop's Save overwrites the
    // phone's values with them. Only the routes that force the tab's rebuild (primary, remote) refuse while it is dirty.
    private void WebRefreshTab(RoleCard card) => HoldWorkerTab(() =>
    {
        PrefillCards();
        if (card.IsSelected)
            RefreshWorkerTab();
    });

    // A write's answer: {ok, note, worker} (the worker read again), or the write's refusal as it is.
    private async Task<(int, object)> WebSaved(string role, (int Status, object Body) result)
    {
        if (result.Status != 200 || result.Body is not string note)
            return result;
        var worker = await WebWorker(role);
        return (200, new { ok = true, note, worker = worker.Item2 });
    }

    // the defaults a worker's fields start from under a purpose: the remote layer, or the local model's
    private static Dictionary<string, string> WebBases(WebWorkerState s, WebGgufRead gguf, string? purpose, string steps)
        => s.Remote is not null ? Purposes.Layer(purpose, new Dictionary<string, string>(), "100")
            : ModelOptions.Defaults(gguf.Meta, s.Load?["model_path"] is not null, s.Inherited, purpose, steps);

    // The desktop Save's data part (SaveWorkerModel): every field the tab would post (Prefill) with the phone's laid over it.
    // purpose (optional): a Purposes id; a new one re-derives the defaults the fields fall back to, as the desktop's Purpose box.
    private (int, object) WebSaveWorker(WebWorkerState s, Dictionary<string, string> bases, JsonElement body, WebGgufRead gguf)
    {
        if (WebFields(body) is not { } phone)
            return (400, new { error = "fields must be an object" });
        string? purpose = null;
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("purpose", out _))
        {
            if (Purposes.All.All(p => p.Id != WebField(body, "purpose")))
                return (400, new { errors = new Dictionary<string, string> { ["Purpose"] = "Unknown purpose" } });
            purpose = WebField(body, "purpose");
            if (purpose != Purposes.Of(s.Card.Config.Purpose).Id)
                bases = WebBases(s, gguf, purpose, AppToolSteps());
        }
        if (phone.Keys.FirstOrDefault(k => ModelOptions.All.All(o => o.Key != k)) is { } unknown)
            return (400, new { errors = new Dictionary<string, string> { [unknown] = "Unknown option" } });
        var (card, w) = (s.Card, s.Card.Config);
        if (!card.IsCustom && !string.Equals(ActiveConfigPath(), s.Path, StringComparison.OrdinalIgnoreCase))
            return (409, new { error = "The project changed on the PC: open the worker again" });
        var shown = ModelOptions.Prefill(s.Current, bases);
        var fields = new Dictionary<string, string>(shown);
        foreach (var (key, value) in phone)
            fields[key] = value;
        if (s.Remote is not null) // a remote worker's load options keep their values (unchecked and unshown there; the desktop's Save keeps them too)
            foreach (var o in ModelOptions.All.Where(o => o.Target == "auto_load"))
                fields[o.Key] = s.Current.GetValueOrDefault(o.Key, "");
        WorkerEdit? edit = null;
        if (card.IsCustom)
        {
            var c = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("custom", out var given) && given.ValueKind == JsonValueKind.Object ? given : default;
            string Text(string name, string now) => c.ValueKind == JsonValueKind.Object && c.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : now;
            edit = new(Text("title", card.Title), Text("kind", w.Kind), Text("description", w.Description), Text("systemPrompt", w.SystemPrompt));
            if (edit.Kind is not ("specialist" or "reviewer"))
                return (400, new { errors = new Dictionary<string, string> { ["Kind"] = "Kind is specialist or reviewer" } });
        }
        // VOICE on MAIN's model keeps following it until a value of its own is saved
        else if (s.FollowsMain && (purpose ?? s.Card.Config.Purpose) == s.Card.Config.Purpose && fields.All(p => shown[p.Key] == p.Value))
            return (200, ModelsWorking ? WebLoadNote : "");
        Dictionary<string, string> errors;
        try
        {
            errors = SaveWorkerModel(card, s.Path, s.Role, fields, null, s.Remote, s.Remote, bases, edit,
                card.IsCustom || s.FollowsMain ? "" : WebChatPrompt(body) ?? s.Role!["chat_system_prompt"]?.ToString() ?? "", card.IsCustom && s.Remote is null ? gguf.Meta : null, purpose);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NullReferenceException or InvalidOperationException)
        {
            Log($"Could not update config.json: {e.Message}");
            return (500, new { error = "Could not update config.json: " + e.Message });
        }
        if (errors.Count > 0)
            return (400, new { errors });
        WebRefreshTab(card);
        return (200, ModelsWorking ? WebLoadNote : "");
    }

    // The GPU estimate for the shown values with the phone's laid over them (bytes; nulls when the model's GGUF says too little).
    private (int, object) WebVram(WebWorkerState s, Dictionary<string, string> bases, WebGgufRead gguf, JsonElement body)
    {
        if (WebFields(body) is not { } phone)
            return (400, new { error = "fields must be an object" });
        _gpuMemory ??= Task.Run(LauncherLogic.GpuMemoryBytes);
        var options = ModelOptions.Prefill(s.Current, bases);
        foreach (var (key, value) in phone)
            options[key] = value;
        var estimate = s.Remote is not null ? null
            : VramEstimate.WithWhole(gguf.Meta, gguf.Files.Model, gguf.Files.Vision, options.ToDictionary(p => p.Key, p => p.Value.Trim()), gguf.MtpHead);
        return (200, new
        {
            gpu = estimate is { } e ? new { weights = e.Gpu.Weights, kv = e.Gpu.Kv, compute = e.Gpu.Compute, vision = e.Gpu.Vision, total = e.Gpu.Total } : null,
            whole = estimate?.Whole,
            gpuTotal = _gpuMemory is { IsCompletedSuccessfully: true, Result: > 0 } t ? t.Result : null,
        });
    }

    // A local model for the worker: a built-in role's Save with only the choice; a custom worker's AssignModel (an empty Save
    // would drop its options).
    private async Task<(int, object)> WebPickModel(string role, string label)
    {
        var entry = (await WebLocalEntries()).FirstOrDefault(e => e.Choice.Label == label);
        // a custom worker keeps the model's sampling values (AssignModel): its GGUF header, read here off the UI thread
        var (folder, hub) = await Dispatcher.InvokeAsync(() => (_settings.ModelsFolder ?? "", LauncherLogic.HubCache()));
        var meta = entry?.Choice is { } c ? await Task.Run(() => LauncherLogic.ReadGgufMetadata(LauncherLogic.ResolveGguf(
            new JsonObject { ["model_path"] = c.LoadPath, ["gguf_variant"] = c.Variant, ["gguf_file"] = c.File }, folder, hub))) : null;
        return await WebSaved(role, await WebWithWorker(role, (s, _, _) =>
        {
            if (ModelsWorking)
                return (409, new { error = WebBusyText });
            if (entry is null)
                return (400, new { error = "That model isn't on the PC" });
            if (entry.Group == PickerGroups[2])
                return (400, new { error = "An image model can't run as a worker" });
            if (s.Card.IsCustom)
            {
                if (AssignModel(s.Card, entry.Choice, meta) is { } refused) // locked while the model list was read
                    return (423, new { error = refused });
                WebRefreshTab(s.Card);
                return (200, "");
            }
            return WebSaveRole(s, entry.Choice);
        }));
    }

    // Switch to Local: an API or primary-PC worker back on its local model (the desktop Save's toLocal).
    private (int, object) WebToLocal(WebWorkerState s)
    {
        if (ModelsWorking)
            return (409, new { error = WebBusyText });
        if (s.Remote is null)
            return (200, "");
        if (!s.Card.IsCustom)
            return WebSaveRole(s, null);
        var w = s.Card.Config;
        // its stored values as they are (nothing inherited is dropped or added), Remote cleared and its local model restored
        var errors = SaveWorkerModel(s.Card, "", null, ModelOptions.Prefill(s.Current, new Dictionary<string, string>()), null, null, s.Remote, new(),
            new(s.Card.Title, w.Kind, w.Description, w.SystemPrompt), "");
        if (errors.Count > 0)
            return (400, new { errors });
        WebRefreshTab(s.Card);
        return (200, "");
    }

    // A built-in role's Save with no option changes: a model choice, or (choice null) Switch to Local.
    private (int, object) WebSaveRole(WebWorkerState s, ModelChoice? choice)
    {
        if (!string.Equals(ActiveConfigPath(), s.Path, StringComparison.OrdinalIgnoreCase))
            return (409, new { error = "The project changed on the PC: open the worker again" });
        Dictionary<string, string> errors;
        try { errors = SaveWorkerModel(s.Card, s.Path, s.Role, new(), choice, null, s.Remote, new(), null, s.FollowsMain ? "" : s.Role!["chat_system_prompt"]?.ToString() ?? ""); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NullReferenceException or InvalidOperationException)
        {
            Log($"Could not update config.json: {e.Message}");
            return (500, new { error = "Could not update config.json: " + e.Message });
        }
        if (errors.Count > 0)
            return (400, new { errors });
        WebRefreshTab(s.Card);
        return (200, "");
    }

    private async Task<(int, object)> WebLocalModels()
    {
        var entries = await WebLocalEntries();
        var favorites = await Dispatcher.InvokeAsync(() => _settings.LocalFavorites.ToHashSet());
        return (200, new
        {
            models = entries.Select(e => new
            {
                label = e.Choice.Label, display = e.Name, group = WebPickerGroup(e.Group), size = e.Bytes, quant = e.Quant,
                favorite = favorites.Contains(e.Choice.Label), pickable = e.Group != PickerGroups[2],
            }).ToList(),
        });
    }

    // {kind: local|remote, id, on}: a starred local model (its label) or remote one ("<service id>|<model id>").
    private (int, object) WebFavorite(JsonElement body)
    {
        var (kind, id) = (WebField(body, "kind"), WebField(body, "id").Trim());
        if (kind is not ("local" or "remote") || id.Length == 0 || WebFlag(body, "on") is not { } on)
            return (400, new { error = "Send kind (local or remote), id and on" });
        var list = kind == "local" ? _settings.LocalFavorites : _settings.RemoteFavorites;
        list.Remove(id);
        if (on)
            list.Add(id);
        _settings.Save();
        return WebOk;
    }

    // ---- the primary PC, Remote API services and presets: keys stay on the PC (only hasKey goes out); lists load with the stored key.
    private static bool WebNetFailure(Exception e) => e is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException or JsonException;

    private static string? WebKey(string name) => name.Trim() is not { Length: > 0 } n ? null
        : ApiKeys.Get(n) is { Length: > 0 } key ? key : Environment.GetEnvironmentVariable(n) is { Length: > 0 } env ? env : null;

    private async Task<(int, object)> WebPrimaryModels()
    {
        if (await Dispatcher.InvokeAsync(() => _settings.ShareHost) is not { Length: > 0 } host)
            return (404, new { error = "No primary PC is set" });
        try
        {
            var models = await RemoteCatalog.FetchModelsAsync(_remoteHttp, ModelShare.ChatUrl(host), WebKey(ModelShare.KeyEnv), CancellationToken.None);
            return (200, new { host, models = models.Select(m => new { id = m.Id }).ToList() });
        }
        catch (Exception e) when (WebNetFailure(e)) { return (502, new { error = "Could not list the primary PC's models: " + e.Message }); }
    }

    // A primary PC model for the worker, as Model Settings' UsePrimaryModel (no unsaved-edits dialog: the phone has none open).
    private (int, object) WebUsePrimary(string role, string model)
    {
        if (CardFor(role) is not { } card)
            return WebNotFound;
        if (_settings.ShareHost is not { Length: > 0 } host)
            return (404, new { error = "No primary PC is set" });
        if (CodeBusy)
            return (409, new { error = WebBusyText });
        if (WebWorkerEditsRefusal() is { } dirty)
            return dirty;
        if (model.Length == 0)
            return (400, new { error = "Send the model's id" });
        return ApplyRemoteRole(card, new(ModelShare.ChatUrl(host), model, ModelShare.KeyEnv, ""), "in Settings › Connections") is { } problem ? (400, new { error = problem }) : (200, "");
    }

    // ApplyRemoteRole rebuilds the worker tab, discarding its edits: the desktop asks first (DiscardWorkerEdits), the phone refuses.
    private (int, object)? WebWorkerEditsRefusal() => WorkerEditsPending ? (409, new { error = "Save or discard the worker settings on the PC first" }) : null;

    private (int, object) WebRemoteServices() => (200, new
    {
        services = RemoteCatalog.Services.Select(s => new
        {
            id = s.Id, name = s.Name, baseUrl = s.BaseUrl, keyEnv = s.KeyEnv, hasKey = WebHasKey(s.KeyEnv), hasProviders = s.HasProviders, modelsNeedKey = s.ModelsNeedKey,
        }).ToList(),
        favorites = _settings.RemoteFavorites.ToList(),
    });

    // A service's model list with its stored key (a custom URL's: none); vision is per provider on OpenRouter, so null here.
    // ponytail: a custom baseUrl may be any address the PC reaches, a LAN one too; the route is the owner's only and sends no key.
    private async Task<(int, object)> WebRemoteModels(string id, string baseUrl)
    {
        if (RemoteCatalog.Services.FirstOrDefault(s => s.Id == id) is not { } service)
            return (400, new { error = "Unknown service" });
        var custom = service.BaseUrl.Length == 0;
        var url = custom ? baseUrl.Trim() : service.BaseUrl;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return (400, new { error = "Send the custom server's http(s) address as baseUrl" });
        var key = custom ? null : WebKey(service.KeyEnv);
        if (service.ModelsNeedKey && !custom && key is null)
            return (409, new { error = $"Add a key for {service.Name} on the PC" });
        try
        {
            var models = await RemoteCatalog.FetchModelsAsync(_remoteHttp, url, key, CancellationToken.None);
            return (200, new
            {
                models = models.Select(m => new { id = m.Id, name = m.Name, vision = (bool?)null, priceIn = m.InputPerM, priceOut = m.OutputPerM, context = m.ContextLength }).ToList(),
            });
        }
        catch (Exception e) when (WebNetFailure(e)) { return (502, new { error = $"Could not load {service.Name}'s models: {e.Message}" }); }
    }

    // OpenRouter's providers for a model; tag is what the worker's provider order lists.
    private async Task<(int, object)> WebRemoteProviders(string model)
    {
        if (model.Trim().Length == 0)
            return (400, new { error = "Send the model's id" });
        try
        {
            var rows = await RemoteCatalog.FetchProvidersAsync(_remoteHttp, model, CancellationToken.None, WebKey("OPENROUTER_API_KEY"));
            return (200, new
            {
                providers = rows.Select(r => new
                {
                    name = r.Name, tag = r.Tag, priceIn = r.InputPerM, priceOut = r.OutputPerM, latency = r.LatencySeconds, tps = r.ThroughputTps, uptime = r.Uptime,
                    quant = r.Quantization, vision = r.Vision,
                }).ToList(),
            });
        }
        catch (Exception e) when (WebNetFailure(e)) { return (502, new { error = "Could not load OpenRouter's providers: " + e.Message }); }
    }

    // {service, baseUrl (custom only), model, provider, sortPrice, maxInput, maxOutput (services with providers only)} -> ApplyRemoteRole.
    // The key variable never comes from the phone: a catalog service's own; a custom server's the worker's current one while the
    // address stays the same, else none, which is refused (a new custom server is set up on the PC, where its key is chosen).
    private (int, object) WebApplyRemote(string role, JsonElement body)
    {
        if (CardFor(role) is not { } card)
            return WebNotFound;
        if (RemoteCatalog.Services.FirstOrDefault(s => s.Id == WebField(body, "service")) is not { } service)
            return (400, new { error = "Unknown service" });
        if (CodeBusy) // as the Remote API page's Apply
            return (409, new { error = WebBusyText });
        if (WebWorkerEditsRefusal() is { } dirty)
            return dirty;
        string Text(string name) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetRawText() : WebField(body, name).Trim();
        var custom = service.BaseUrl.Length == 0;
        var url = custom ? Text("baseUrl").TrimEnd('/') : service.BaseUrl;
        var keyEnv = service.KeyEnv;
        if (custom)
        {
            LauncherLogic.RemoteRole? now;
            try { now = WebState(card).Remote; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NullReferenceException or InvalidOperationException) { now = null; }
            keyEnv = now is not null && now.BaseUrl.Trim().TrimEnd('/') == url ? now.KeyEnv : "";
            if (keyEnv.Trim().Length == 0)
                return (400, new { error = "A new custom server is set up on the PC's Remote API page, where its key variable is chosen" });
        }
        var remote = service.HasProviders // the price settings are OpenRouter's
            ? new LauncherLogic.RemoteRole(url, Text("model"), keyEnv, "", Text("provider"), WebFlag(body, "sortPrice") == true, Text("maxInput"), Text("maxOutput"))
            : new LauncherLogic.RemoteRole(url, Text("model"), keyEnv, "");
        return ApplyRemoteRole(card, remote, "on the PC's Remote API page") is { } problem ? (400, new { error = problem }) : (200, "");
    }

    // The primary PC's presets when the worker runs there (null: it doesn't); throws when they can't be read.
    private async Task<List<ModelPreset>?> WebPrimaryPresets(string role)
    {
        var host = (await Dispatcher.InvokeAsync(() => WebPrimaryTarget(role)))?.Host;
        if (host is null)
            return null;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        return ModelShare.ParsePresets(await ImageShare.FetchPresetsAsync(http, ModelShare.ImagesUrl(host), WebKey(ModelShare.KeyEnv) ?? "", CancellationToken.None));
    }

    // The model a worker's presets are for (its remote model id, else the card's name) and its quantization ("" remote or none).
    private static (string Model, string Quant) WebPresetModel(WebWorkerState s, Dictionary<string, string> shown) => s.Remote is { } r ? (r.Model.Trim(), "")
        : (s.Card.ModelName, shown.GetValueOrDefault("gguf_variant", "").Trim() is { Length: > 0 } v ? v : s.Card.Quant is "—" ? "" : s.Card.Quant);

    private object WebPresetsBody(WebWorkerState s, Dictionary<string, string> shown, List<ModelPreset>? shared)
    {
        var (model, quant) = WebPresetModel(s, shown);
        var active = shared is null && _settings.ActiveModelPresets.GetValueOrDefault(s.Card.Role) is { Length: > 0 } name
            && _settings.ModelPresets.Any(p => PresetMine(p, model, quant) && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ? name : "";
        return new
        {
            active,
            groups = ModelPresetGroups(shared ?? _settings.ModelPresets, model, quant, s.Remote is not null || shared is not null).Where(g => g.Items.Count > 0)
                .Select(g => new { name = g.Name, items = g.Items.Select(p => new { name = p.Name, model = p.Model, quant = p.Quant }).ToList() }).ToList(),
        };
    }

    // The named preset, in the menu's order (this model's, other quantizations', other models').
    private static ModelPreset? WebFindPreset(IReadOnlyList<ModelPreset> presets, string model, string quant, bool mineOnly, string name) =>
        ModelPresetGroups(presets, model, quant, mineOnly).SelectMany(g => g.Items).FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    // apply {name} -> {fields, systemPrompt ("": none, keep the current), model (the preset's model when another's, else null)}; save {name, fields} / delete {name} -> {ok, presets}. On the primary PC: its presets, changed there.
    private async Task<(int, object)> WebPreset(string role, string action, JsonElement body)
    {
        var name = WebField(body, "name").Trim();
        if (name.Length == 0)
            return (400, new { error = "Send the preset's name" });
        List<ModelPreset>? shared;
        try { shared = await WebPrimaryPresets(role); }
        catch (Exception e) when (WebNetFailure(e)) { return (502, new { error = "Could not read the primary PC's presets: " + e.Message }); }
        var host = "";
        var done = await WebWithWorker(role, (s, bases, _) => { host = _settings.ShareHost; return WebPresetAct(s, bases, action, name, body, shared); });
        if (done.Item2 is not string change) // done here, or refused
            return done;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            shared = ModelShare.ParsePresets(await ImageShare.ChangePresetAsync(http, ModelShare.ImagesUrl(host), WebKey(ModelShare.KeyEnv) ?? "", change, CancellationToken.None));
        }
        catch (Exception e) when (WebNetFailure(e)) { return (502, new { error = $"The preset was not {(action == "save" ? "saved" : "deleted")} on the primary PC: {e.Message}" }); }
        return await WebWithWorker(role, (s, bases, _) => (200, new { ok = true, presets = WebPresetsBody(s, ModelOptions.Prefill(s.Current, bases), shared) }));
    }

    // UI thread. A string answer is the change to send to the primary PC.
    private (int, object) WebPresetAct(WebWorkerState s, Dictionary<string, string> bases, string action, string name, JsonElement body, List<ModelPreset>? shared)
    {
        var shown = ModelOptions.Prefill(s.Current, bases);
        var (model, quant) = WebPresetModel(s, shown);
        var mineOnly = s.Remote is not null || shared is not null;
        var (card, w) = (s.Card, s.Card.Config);
        object Listed() => new { ok = true, presets = WebPresetsBody(s, shown, shared) };
        if (action == "save")
        {
            if (WebFields(body) is not { } phone)
                return (400, new { error = "fields must be an object" });
            if (phone.Keys.FirstOrDefault(k => ModelOptions.All.All(o => o.Key != k)) is { } unknown)
                return (400, new { errors = new Dictionary<string, string> { [unknown] = "Unknown option" } });
            foreach (var (key, value) in phone)
                shown[key] = value;
            // as the desktop's ShownOptions / ShownPrompt: the options shown but the quantization, the prompt when set
            var options = shown.Where(p => p.Key != "gguf_variant" && p.Value.Trim().Length > 0).ToDictionary(p => p.Key, p => p.Value);
            var prompt = card.IsCustom ? (w.SystemPrompt.Trim().Length > 0 ? w.SystemPrompt : "")
                : s.FollowsMain ? "" : s.Role?["chat_system_prompt"]?.ToString() ?? "";
            if (shared is not null)
                return (200, ModelShare.PresetChangeJson("save", name, model, options, prompt));
            var same = _settings.ModelPresets.FindIndex(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && PresetSameModel(p, model) && !PresetOtherQuant(p, model, quant));
            PutModelPreset(card.Role, new ModelPreset { Name = name, Model = model, Quant = quant, Options = options, SystemPrompt = prompt }, same); // a same name: replaced (the phone asked)
            return (200, Listed());
        }
        if (WebFindPreset(shared ?? _settings.ModelPresets, model, quant, mineOnly, name) is not { } preset)
            return (404, new { error = "No such preset" });
        if (action == "delete")
        {
            if (shared is not null)
                return (200, ModelShare.PresetChangeJson("delete", preset.Name, preset.Model, new Dictionary<string, string>(), ""));
            RemoveModelPreset(preset);
            return (200, Listed());
        }
        // apply: values only; load options only with a local model to load (as the desktop's Apply)
        var load = s.Remote is null && s.Load?["model_path"] is not null;
        var fields = preset.Options.Where(p => p.Value.Trim().Length > 0 && ModelOptions.All.FirstOrDefault(o => o.Key == p.Key) is { } o && (load || o.Target != "auto_load"))
            .ToDictionary(p => p.Key, p => p.Value);
        if (shared is null) // the primary PC's is not a local preset Save to could overwrite
            SetActiveModelPreset(card.Role, preset.Name);
        return (200, new { fields, systemPrompt = preset.SystemPrompt.Trim().Length > 0 ? preset.SystemPrompt : "",
            model = preset.Model.Length > 0 && !PresetSameModel(preset, model) ? preset.Model : null });
    }

    // The routes above (WebAppSmoke, while on), on the smoke's data folder with a fake catalog (RemoteApiFakeHandler: no network):
    // services and key status, a service needing a key with none 409, models and providers, a custom worker put on a stub service (the
    // key variable the worker's, never the phone's; refused while busy or with unsaved desktop edits) and back to local, primary models with no primary PC 404, and a preset saved, listed, applied and deleted. The primary PC's presets
    // (ImageShare to ModelShare.ImagesUrl, a fixed https host or port 8782) are not stubbed.
    private async Task<bool> WebModelsSmoke2(int port)
    {
        static bool Fail(string what) { Console.Error.WriteLine($"webapp-smoke: models 2: {what}"); return false; }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        async Task<(int Status, JsonNode? Body)> Send(string path, string? json = null)
        {
            using var request = new HttpRequestMessage(json is null ? HttpMethod.Get : HttpMethod.Post, $"http://127.0.0.1:{port}{path}")
                { Content = json is null ? null : new StringContent(json, Encoding.UTF8, "application/json") };
            request.Headers.Add("Tailscale-User-Login", "smoke@example.com");
            using var response = await http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            return ((int)response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
        }
        if (!ActiveConfigPath().StartsWith(AppSettings.DataRoot, StringComparison.OrdinalIgnoreCase))
            return Fail($"the active config is not the smoke's: {ActiveConfigPath()}");
        var (remoteHttp, shareHost, mistral) = (_remoteHttp, _settings.ShareHost, Environment.GetEnvironmentVariable("MISTRAL_API_KEY"));
        string? custom = null;
        try
        {
            _remoteHttp = new HttpClient(new RemoteApiFakeHandler());
            _settings.ShareHost = "";
            Environment.SetEnvironmentVariable("MISTRAL_API_KEY", null); // this process only

            var sv = await Send("/api/remote/services");
            var services = sv.Body?["services"]?.AsArray();
            if (sv.Status != 200 || sv.Body?["favorites"] is not JsonArray || services?.FirstOrDefault(x => x!["id"]!.ToString() == "openrouter") is not { } or ||
                or["hasProviders"]?.GetValue<bool>() != true || or["keyEnv"]?.ToString() != "OPENROUTER_API_KEY" ||
                services.FirstOrDefault(x => x!["id"]!.ToString() == "mistral")?["hasKey"]?.GetValue<bool>() != false)
                return Fail($"services: {sv.Status} {sv.Body}");
            var nokey = await Send("/api/remote/models?service=mistral");
            if (nokey.Status != 409 || nokey.Body?["error"]?.ToString() != "Add a key for Mistral on the PC")
                return Fail($"models with no key: {nokey.Status} {nokey.Body}");
            var ms = await Send("/api/remote/models?service=openrouter");
            if (ms.Status != 200 || ms.Body?["models"]?.AsArray() is not { Count: 3 } models || models[0]?["id"]?.ToString() != "openai/gpt-4o-mini" || models[0]?["context"] is null)
                return Fail($"models: {ms.Status} {ms.Body}");
            var pv = await Send("/api/remote/providers?model=z-ai/glm-5.3-flash");
            if (pv.Status != 200 || pv.Body?["providers"]?.AsArray() is not { Count: > 0 } rows || rows[0]?["tag"] is null || rows[0]?["priceIn"] is null)
                return Fail($"providers: {pv.Status} {pv.Body}");
            if ((await Send("/api/primary/models")).Status != 404)
                return Fail("primary models with no primary PC were not 404");

            custom = (await Send("/api/workers/add", """{"purpose":""}""")).Body?["role"]?.ToString();
            var w = "/api/worker/" + custom;
            // the key variable is never the phone's: a new custom address is refused, the same one keeps the worker's
            var fresh = await Send(w + "/remote", """{"service":"custom","baseUrl":"http://127.0.0.1:9/v1","model":"stub-model","keyEnv":"SMOKE_PHONE_KEY"}""");
            if (fresh.Status != 400 || CardFor(custom)!.Config.Remote is not null)
                return Fail($"a new custom server from the phone: {fresh.Status} {fresh.Body}");
            CardFor(custom)!.Config.Remote = new("http://127.0.0.1:9/v1", "old-model", "SMOKE_KEEP_KEY", "");
            var ap = await Send(w + "/remote", """{"service":"custom","baseUrl":"http://127.0.0.1:9/v1/","model":"stub-model","keyEnv":"SMOKE_PHONE_KEY","provider":"x","maxInput":"1"}""");
            if (ap.Status != 200 || ap.Body?["worker"]?["source"]?.ToString() != "api" || ap.Body["worker"]?["remote"]?["model"]?.ToString() != "stub-model" ||
                CardFor(custom)!.Config.Remote is not { KeyEnv: "SMOKE_KEEP_KEY", Provider: "", MaxInput: "" } || (await Send(w)).Body?["model"]?["name"] is null)
                return Fail($"apply remote (keyEnv {CardFor(custom)!.Config.Remote?.KeyEnv}): {ap.Status} {ap.Body}");
            var moved = await Send(w + "/remote", """{"service":"custom","baseUrl":"https://phone.example.invalid/v1","model":"stub-model","keyEnv":"SMOKE_PHONE_KEY"}""");
            if (moved.Status != 400 || CardFor(custom)!.Config.Remote is not { KeyEnv: "SMOKE_KEEP_KEY", BaseUrl: "http://127.0.0.1:9/v1" })
                return Fail($"another custom address from the phone: {moved.Status} {moved.Body}");
            _chatBusy = true;
            try
            {
                var busy = await Send(w + "/remote", """{"service":"openrouter","model":"openai/gpt-4o-mini"}""");
                if (busy.Status != 409 || busy.Body?["error"]?.ToString() != WebBusyText || CardFor(custom)!.Config.Remote?.Model != "stub-model")
                    return Fail($"remote while busy: {busy.Status} {busy.Body}");
            }
            finally { _chatBusy = false; }
            var (shownWas, dirtyWas) = (_shownWorker, _workerDirty);
            try
            {
                (_shownWorker, _workerDirty) = (_shownWorker ?? CardFor("planner"), () => true); // the desktop's worker tab with unsaved edits
                var dirty = await Send(w + "/remote", """{"service":"openrouter","model":"openai/gpt-4o-mini"}""");
                if (dirty.Status != 409 || dirty.Body?["error"]?.ToString() != "Save or discard the worker settings on the PC first" || CardFor(custom)!.Config.Remote?.Model != "stub-model")
                    return Fail($"remote with unsaved desktop edits: {dirty.Status} {dirty.Body}");
            }
            finally { (_shownWorker, _workerDirty) = (shownWas, dirtyWas); }
            if ((await Send(w + "/remote", """{"service":"nope","model":"x"}""")).Status != 400 || (await Send("/api/worker/nope/remote", """{"service":"openrouter","model":"x"}""")).Status != 404)
                return Fail("a bad service or role was not refused");

            var ps = await Send(w + "/preset/save", """{"name":"Smoke preset","fields":{"temperature":"0.55"}}""");
            if (ps.Status != 200 || ps.Body?["presets"]?["active"]?.ToString() != "Smoke preset" ||
                ps.Body["presets"]?["groups"]?.AsArray().FirstOrDefault(g => g!["name"]!.ToString() == "THIS MODEL")?["items"]?.AsArray()
                    .Any(i => i!["name"]!.ToString() == "Smoke preset" && i["model"]!.ToString() == "stub-model") != true ||
                (await Send(w)).Body?["presets"]?["groups"]?.AsArray().Count is not > 0)
                return Fail($"preset save: {ps.Status} {ps.Body}");
            var pa = await Send(w + "/preset/apply", """{"name":"smoke preset"}""");
            if (pa.Status != 200 || pa.Body?["fields"]?["temperature"]?.ToString() != "0.55" || ((JsonObject)pa.Body["fields"]!).ContainsKey("max_seq_length") ||
                pa.Body["systemPrompt"]?.ToString() != "" || pa.Body is not JsonObject applied || !applied.ContainsKey("model") || applied["model"] is not null)
                return Fail($"preset apply: {pa.Status} {pa.Body}");
            var pd = await Send(w + "/preset/delete", """{"name":"Smoke preset"}""");
            if (pd.Status != 200 || _settings.ModelPresets.Any(p => p.Name == "Smoke preset") || pd.Body?["presets"]?["groups"]?.AsArray().Count != 0 ||
                (await Send(w + "/preset/delete", """{"name":"Smoke preset"}""")).Status != 404)
                return Fail($"preset delete: {pd.Status} {pd.Body}");

            // a worker on the primary PC's shared model: its load options are the primary's (GET /share/load), Save posts the changed
            // ones there (not into the worker's own options), a bad one is refused before, and an unreachable primary leaves them out
            static string? Value(JsonNode? worker, string key) => worker?["options"]?.AsArray().FirstOrDefault(o => o!["key"]!.ToString() == key)?["value"]?.ToString();
            var (shareLoad, kept, posted) = (_webShareLoad, new Dictionary<string, string> { ["reasoning_budget"] = "0" }, new List<IReadOnlyDictionary<string, string>>());
            try
            {
                _settings.ShareHost = "primary.test";
                CardFor(custom)!.Config.Remote = new(ModelShare.ChatUrl("primary.test"), "Muse", ModelShare.KeyEnv, "");
                _webShareLoad = (host, model, changes) =>
                {
                    if (host != "primary.test" || model != "Muse")
                        throw new HttpRequestException($"asked {host} for {model}");
                    if (changes is null)
                        return Task.FromResult(new Dictionary<string, string>(kept));
                    posted.Add(changes);
                    foreach (var (k, v) in changes)
                        if (v.Length == 0) kept.Remove(k); else kept[k] = v;
                    return Task.FromResult(new Dictionary<string, string>());
                };
                var pw = await Send(w);
                if (pw.Body?["source"]?.ToString() != "primary" || Value(pw.Body, "reasoning_budget") != "0" || pw.Body["loadError"]?.ToString() != "")
                    return Fail($"a primary-PC worker's load options: {pw.Status} {pw.Body}");
                var sl = await Send(w + "/save", """{"fields":{"reasoning_budget":"32768","temperature":"0.61"}}""");
                if (sl.Status != 200 || posted is not [{ Count: 1 } sent] || sent["reasoning_budget"] != "32768" || Value(sl.Body?["worker"], "reasoning_budget") != "32768" ||
                    !$"{sl.Body?["note"]}".Contains("primary PC") || CardFor(custom)!.Config.ModelOptions.GetValueOrDefault("reasoning_budget") is { Length: > 0 } ||
                    CardFor(custom)!.Config.ModelOptions.GetValueOrDefault("temperature") != "0.61")
                    return Fail($"a primary-PC worker's save: {sl.Status} {sl.Body} posted {posted.Count}");
                if ((await Send(w + "/save", """{"fields":{"reasoning_budget":"lots"}}""")).Status != 400 || posted.Count != 1)
                    return Fail("a bad load option was sent to the primary PC");
                _webShareLoad = (_, _, _) => throw new HttpRequestException("down");
                var down = await Send(w);
                if ($"{down.Body?["loadError"]}".Length == 0 || down.Body?["options"]?.AsArray().Any(o => o!["key"]!.ToString() == "reasoning_budget") != false ||
                    (await Send(w + "/save", """{"fields":{"reasoning_budget":"1"}}""")).Status != 502)
                    return Fail($"an unreachable primary PC: {down.Body?["loadError"]}");
            }
            finally { (_webShareLoad, _settings.ShareHost) = (shareLoad, ""); }

            var lo = await Send(w + "/local", "{}");
            if (lo.Status != 200 || lo.Body?["worker"]?["source"]?.ToString() != "local")
                return Fail($"back to local: {lo.Status} {lo.Body}");
            return true;
        }
        finally
        {
            (_remoteHttp, _settings.ShareHost) = (remoteHttp, shareHost);
            Environment.SetEnvironmentVariable("MISTRAL_API_KEY", mistral);
            _settings.ModelPresets.RemoveAll(p => p.Name == "Smoke preset");
            if (custom is not null && CardFor(custom) is { } left)
                RemoveWorker(left);
        }
    }

    // The routes above (WebAppSmoke, while on), on the smoke's own data folder (its worker config, a models folder with one
    // stand-in GGUF, an empty Hugging Face cache): the list (LEAD first); add, rename (a bad title 400), shown; a worker's options;
    // a sampling value saved to config.json (LEAD) and settings.json (a custom worker) and read back, a bad one 400; the GPU
    // estimate with no model; the local list; a model picked; a stand-in remote worker's key status and Switch to Local; a
    // favorite on and off; add while busy 409; remove (a built-in 403); unknown roles 404.
    private async Task<bool> WebModelsSmoke(int port)
    {
        static bool Fail(string what) { Console.Error.WriteLine($"webapp-smoke: models: {what}"); return false; }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        async Task<(int Status, JsonNode? Body)> Send(string path, string? json = null)
        {
            using var request = new HttpRequestMessage(json is null ? HttpMethod.Get : HttpMethod.Post, $"http://127.0.0.1:{port}{path}")
                { Content = json is null ? null : new StringContent(json, Encoding.UTF8, "application/json") };
            request.Headers.Add("Tailscale-User-Login", "smoke@example.com");
            using var response = await http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            return ((int)response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
        }
        async Task<JsonArray> Workers() => (await Send("/api/workers")).Body!["workers"]!.AsArray();
        static JsonNode? Option(JsonNode? worker, string key) => worker?["options"]?.AsArray().FirstOrDefault(o => o!["key"]!.ToString() == key);

        if (!ActiveConfigPath().StartsWith(AppSettings.DataRoot, StringComparison.OrdinalIgnoreCase))
            return Fail($"the active config is not the smoke's: {ActiveConfigPath()}");
        var (folder, hubWas) = (_settings.ModelsFolder, Environment.GetEnvironmentVariable("HF_HUB_CACHE"));
        var models = Path.Combine(AppSettings.DataRoot, "smoke-models");
        Directory.CreateDirectory(models);
        Directory.CreateDirectory(Path.Combine(AppSettings.DataRoot, "smoke-hub"));
        File.WriteAllBytes(Path.Combine(models, "smoke-model.gguf"), [0x47, 0x47, 0x55, 0x46, 3, 0, 0, 0]); // a header and nothing else
        string? custom = null;
        try
        {
            _settings.ModelsFolder = models;
            Environment.SetEnvironmentVariable("HF_HUB_CACHE", Path.Combine(AppSettings.DataRoot, "smoke-hub"));

            var list = await Send("/api/workers");
            if (list.Status != 200 || list.Body?["busy"] is null || list.Body["workers"]?.AsArray() is not [{ } lead, ..] || lead["role"]?.ToString() != "planner" ||
                lead["shown"]?.GetValue<bool>() != true || lead["source"] is null || lead["model"] is null || lead["problem"] is null)
                return Fail($"list: {list.Status} {list.Body}");
            // VOICE, the calls' agent, comes right after LEAD (no COMPACTOR), and its page answers
            var roles = list.Body["workers"]!.AsArray().Select(x => x?["role"]?.ToString()).ToList();
            if (roles.Contains("compactor") || roles.IndexOf("voice") != roles.IndexOf("planner") + 1 ||
                await Send("/api/worker/voice") is not { Status: 200, Body: { } voiceWorker } || voiceWorker["options"] is not JsonArray)
                return Fail($"voice in the list: {string.Join(",", roles)}");

            // Add worker's purpose sheet: the purposes in the picker's order; Cancel posts nothing, and a post without a known purpose adds none
            var count = _cards.Count;
            if (list.Body["purposes"]?.AsArray().Select(p => p?["id"]?.ToString()).SequenceEqual(Purposes.All.Select(p => p.Id)) != true ||
                (await Send("/api/workers/add", "{}")).Status != 400 || (await Send("/api/workers/add", """{"purpose":"nope"}""")).Status != 400 || _cards.Count != count)
                return Fail($"the purposes, or an add without one: {list.Body["purposes"]?.ToJsonString()} {_cards.Count - count}");
            var reviewer = (await Send("/api/workers/add", """{"purpose":"review"}""")).Body?["role"]?.ToString();
            if (CardFor(reviewer ?? "") is not { Config: { Purpose: "review", Kind: "reviewer" } } rv)
                return Fail($"a review worker from the phone: {reviewer}");
            RemoveWorkerNow(rv);
            var a = await Send("/api/workers/add", """{"purpose":""}""");
            custom = a.Body?["role"]?.ToString();
            if (a.Status != 200 || custom is null || (await Workers()).FirstOrDefault(w => w!["role"]!.ToString() == custom) is not { } added || added["custom"]?.GetValue<bool>() != true)
                return Fail($"add: {a.Status} {a.Body}");
            var w = "/api/worker/" + custom;
            if ((await Send(w + "/rename", """{"title":"Phone worker"}""")).Status != 200 ||
                (await Workers()).First(x => x!["role"]!.ToString() == custom)!["title"]?.ToString() != "Phone worker")
                return Fail("rename");
            if ((await Send(w + "/rename", """{"title":"  "}""")).Status != 400 || (await Send("/api/worker/planner/rename", """{"title":"X"}""")).Status != 403)
                return Fail("a blank title or a built-in's rename was not refused");
            foreach (var on in new[] { true, false })
                if ((await Send(w + "/shown", $$"""{"shown":{{(on ? "true" : "false")}}}""")).Status != 200 || _settings.ChatCards.Contains(custom) != on ||
                    (await Workers()).First(x => x!["role"]!.ToString() == custom)!["shown"]?.GetValue<bool>() != on)
                    return Fail($"shown {on}");

            var lw = await Send("/api/worker/planner");
            if (lw.Status != 200 || Option(lw.Body, "temperature") is not { } temperature || Option(lw.Body, "max_seq_length")?["load"]?.GetValue<bool>() != true ||
                temperature["load"]?.GetValue<bool>() != false ||
                temperature["group"]?.ToString() != "Sampling" || lw.Body!["custom"] is not null || lw.Body["presets"]?["active"]?.ToString() != "")
                return Fail($"worker: {lw.Status} {lw.Body}");

            var s = await Send("/api/worker/planner/save", """{"fields":{"temperature":"0.42"}}""");
            var planner = JsonNode.Parse(File.ReadAllText(ActiveConfigPath()))!["roles"]!["planner"]!.AsObject();
            if (s.Status != 200 || s.Body?["ok"]?.GetValue<bool>() != true || s.Body["note"] is null || ModelOptions.Read(planner)["temperature"] != "0.42" ||
                Option(s.Body["worker"], "temperature")?["value"]?.ToString() != "0.42")
                return Fail($"save LEAD: {s.Status} {s.Body}");
            var cs = await Send(w + "/save", """{"fields":{"temperature":"0.37"},"custom":{"title":"Phone worker","kind":"reviewer","description":"From the phone.","systemPrompt":"Be brief."}}""");
            var saved = AppSettings.Load().Workers.FirstOrDefault(x => x.Id == custom);
            if (cs.Status != 200 || saved?.ModelOptions.GetValueOrDefault("temperature") != "0.37" || saved.Kind != "reviewer" || saved.SystemPrompt != "Be brief." ||
                Option(cs.Body?["worker"], "temperature")?["value"]?.ToString() != "0.37" || cs.Body?["worker"]?["custom"]?["description"]?.ToString() != "From the phone.")
                return Fail($"save custom: {cs.Status} {cs.Body}");
            // the Purpose select: its items the desktop's, a pick saved and read back, an unknown one 400
            var ps0 = await Send(w + "/save", """{"fields":{},"purpose":"research"}""");
            var pr = await Send(w);
            if (ps0.Status != 200 || AppSettings.Load().Workers.First(x => x.Id == custom).Purpose != "research" || pr.Body?["purpose"]?.ToString() != "research" ||
                pr.Body["purposes"]?.AsArray().Any(p => p?["id"]?.ToString() == "research") != true || (await Send(w + "/save", """{"fields":{},"purpose":"nope"}""")).Status != 400)
                return Fail($"the purpose: {ps0.Status} {ps0.Body} / {pr.Body?["purpose"]}");
            var bad = await Send("/api/worker/planner/save", """{"fields":{"temperature":"hot"}}""");
            if (bad.Status != 400 || bad.Body?["errors"]?["temperature"] is null)
                return Fail($"a bad value: {bad.Status} {bad.Body}");

            // The Tandem workflow: the per-agent route is gone; the composer's "Next message: <partner>" shows in Tandem only, with the
            // Chat's Partner pick, and sets the one-shot (a non-bool 400)
            var mode = _settings.WorkflowMode;
            (_settings.WorkflowMode, _settings.ChatPartner) = ("tandem", custom);
            if ((await Send("/api/worker/planner/tandem", "{}")).Status != 404)
                return Fail("the per-agent Tandem route still answers");
            var tc = await Send("/api/composer", """{"worker":"planner"}""");
            if (tc.Body?["tandem"]?["partner"]?.ToString() != "Phone worker" || (await Send("/api/composer", """{"tandemNext":1}""")).Status != 400 || _settings.TandemNextDeep
                || (await Send("/api/composer", """{"tandemNext":true}""")).Body?["tandemNext"]?.GetValue<bool>() != true || !_settings.TandemNextDeep)
                return Fail($"Next message: {tc.Status} {tc.Body?["tandem"]}");
            // the Partner pick: the Lead itself is Solo (no pair, so no Next message), an unknown agent refused, another listed agent
            if ((await Send("/api/composer", """{"partner":"planner"}""")) is not { Status: 200 } solo || solo.Body?["tandem"] is not null || _settings.ChatPartner != "planner"
                || (await Send("/api/composer", """{"partner":"nobody"}""")).Status != 400
                || (await Send("/api/composer", $$"""{"partner":"{{custom}}"}""")).Status != 200 || _settings.ChatPartner != custom)
                return Fail("the Partner pick");
            // the picker's fields: the workflow and its order, the role picks, each agent's engine; Tandem's Automatic swaps
            var pk = (await Send("/api/composer", "{}")).Body;
            if (pk?["workflow"]?.ToString() != "tandem" || pk["workflows"]?.AsArray().Select(f => f?["id"]?.ToString()).FirstOrDefault() != "solo"
                || pk["roles"]?["partner"]?.ToString() != custom || pk["roles"]?["lead"]?.ToString() != "planner"
                || pk["workers"]?.AsArray().FirstOrDefault()?["engine"]?.ToString() is not ("Basalt" or "Strata" or "llama.cpp" or "API")
                || (await Send("/api/composer", """{"tandemAuto":false}""")).Body?["tandemAuto"]?.GetValue<bool>() != false || _settings.TandemAuto
                || (await Send("/api/composer", """{"tandemAuto":true}""")).Status != 200 || !_settings.TandemAuto
                || (await Send("/api/composer", """{"reviewer":"nobody"}""")).Status != 400 || (await Send("/api/composer", """{"workflow":"nope"}""")).Status != 400
                || (await Send("/api/worker/nobody/load", "{}")).Status != 404)
                return Fail($"the picker's fields: {pk?.ToJsonString()[..Math.Min(400, pk?.ToJsonString().Length ?? 0)]}");
            if ((await Send("/api/worker/planner/startwith", """{"kind":"basalt","preset":"no such preset"}""")).Status != 400
                || await Send("/api/worker/planner/startwith", """{"kind":"strata","preset":""}""") is not { Status: 200 } sw || sw.Body?["startWith"]?["kind"]?.ToString() != "strata"
                || AppSettings.Load().StartWith.GetValueOrDefault("planner") is not { Kind: "strata", Preset: "" }
                || (await Send("/api/worker/planner")).Body?["startWith"]?["kind"]?.ToString() != "strata"
                || (await Send("/api/worker/planner/startwith", """{"kind":""}""")).Status != 200 || AppSettings.Load().StartWith.ContainsKey("planner")
                || (await Send("/api/worker/planner")).Body?["startWith"]?["packs"] is not JsonArray { Count: 0 }) // no packs read while Basalt is off
                return Fail("Start with from the phone");
            // Custom rows from the phone: the agent's Basalt settings and the packs with their drafters (a pack without a drafter
            // section has none), a changed row saved as Custom, a drafter the pack lacks refused; the saved pack kept when gone; Strata alike
            var (packsDir, startWas, shareWas) = (_settings.BasaltModelsDir, _settings.StartWith, _settings.ShareHost);
            var packDir = Path.Combine(AppSettings.DataRoot, "smoke-packs");
            try
            {
                Directory.CreateDirectory(packDir);
                var (plain, dm) = (Path.Combine(packDir, "Qwen4-plain.basalt"), Path.Combine(packDir, "Qwen4-dmtp.basalt"));
                Basalt.WriteTestPack(plain, "qwen4exp");
                Basalt.WriteTestPack(dm, "qwen4exp", vision: true, dmtp: true);
                _settings.BasaltModelsDir = packDir;
                var mine = BasaltChoices(dm);
                (mine.Name, mine.Drafter) = ("", "");
                _settings.StartWith = new() { ["planner"] = new StartWith { Kind = "basalt", Basalt = mine } };
                static List<string> Drafters(JsonNode? sw, string pack) =>
                    [.. sw?["packs"]?.AsArray().FirstOrDefault(x => x?["path"]?.ToString() == pack)?["drafters"]?.AsArray().Select(x => x!.ToString()) ?? ["none"]];
                var bs = (await Send("/api/worker/planner")).Body?["startWith"];
                static JsonNode? Pack(JsonNode? sw, string pack) => sw?["packs"]?.AsArray().FirstOrDefault(x => x?["path"]?.ToString() == pack);
                if (bs?["basalt"]?["pack"]?.ToString() != dm || Drafters(bs, plain).Count != 0 || !Drafters(bs, dm).SequenceEqual(["dmtp"]) || bs["engine"]?.GetValue<bool>() != true
                    || Pack(bs, plain)?["takesDrafter"]?.GetValue<bool>() != true || Pack(bs, plain)?["vision"]?.GetValue<bool>() != false || Pack(bs, dm)?["vision"]?.GetValue<bool>() != true)
                    return Fail($"the agent's Basalt settings: {bs?.ToJsonString()}");
                var spec = await Send("/api/worker/planner/startwith", """{"kind":"basalt","basalt":{"spec":8}}""");
                if (spec.Status != 200 || _settings.StartWith["planner"] is not { Preset: "", Basalt: { Spec: 8 } kept } || kept.Pack != dm || spec.Body?["startWith"]?["basalt"]?["spec"]?.GetValue<int>() != 8)
                    return Fail($"a Basalt row saved as Custom: {spec.Status} {spec.Body}");
                var lacks = await Send("/api/worker/planner/startwith", JsonSerializer.Serialize(new { kind = "basalt", basalt = new { pack = plain, drafter = "dmtp" } }));
                var holds = await Send("/api/worker/planner/startwith", JsonSerializer.Serialize(new { kind = "basalt", basalt = new { drafter = "dmtp" } }));
                if (lacks.Status != 400 || holds.Status != 200 || _settings.StartWith["planner"].Basalt is not { Drafter: "dmtp" } held || held.Pack != dm
                    || (await Send("/api/worker/planner/startwith", """{"kind":"basalt","basalt":{"spec":5}}""")).Status != 400)
                    return Fail($"a drafter the pack lacks, or a spec not offered: {lacks.Status} {holds.Status}");
                var gonePack = Path.Combine(packDir, "gone", "Gone.basalt");
                _settings.StartWith["planner"].Basalt!.Pack = gonePack;
                var gp = (await Send("/api/worker/planner")).Body?["startWith"]?["packs"]?.AsArray();
                if (gp?.LastOrDefault()?["path"]?.ToString() != gonePack || gp.Last()!["missing"]?.GetValue<bool>() != true || gp.Count(x => x?["missing"]?.GetValue<bool>() == true) != 1
                    || (await Send("/api/worker/planner/startwith", """{"kind":"basalt","basalt":{"spec":2}}""")).Status != 200 || _settings.StartWith["planner"].Basalt?.Pack != gonePack)
                    return Fail($"the agent's pack not on this PC: {gp?.ToJsonString()}");
                // a connected PC: the engine rows are the primary's, so ignored (a spec not offered, an unknown drafter); vision still saved
                var visionWas = _settings.StartWith["planner"].Basalt!.Vision;
                _settings.ShareHost = "startwith-smoke.invalid";
                var cp = await Send("/api/worker/planner/startwith", JsonSerializer.Serialize(new { kind = "basalt", basalt = new { spec = 5, drafter = "nope", vision = !visionWas } }));
                _settings.ShareHost = shareWas;
                if (cp.Status != 200 || _settings.StartWith["planner"].Basalt is not { Spec: 2, Drafter: "dmtp" } cb || cb.Vision == visionWas)
                    return Fail($"engine rows from a connected PC: {cp.Status} {cp.Body}");
                if ((await Send("/api/worker/planner/startwith", """{"kind":"strata","strata":{"context":4096}}""")).Status != 400
                    || (await Send("/api/worker/planner/startwith", """{"kind":"strata","preset":""}""")).Status != 200)
                    return Fail("Strata rows while Basalt is on");
                var size = Strata.Contexts[0];
                var st = await Send("/api/worker/planner/startwith", JsonSerializer.Serialize(new { kind = "strata", strata = new { context = size, engine = new { parallel = "2" } } }));
                if (st.Status != 200 || _settings.StartWith["planner"] is not { Preset: "", Strata: { } custom2 } || custom2.Context != size || custom2.Engine.GetValueOrDefault("parallel") != "2"
                    || st.Body?["startWith"]?["strata"]?["models"] is not JsonArray || st.Body["startWith"]?["strata"]?["context"]?.GetValue<int>() != size
                    || st.Body["startWith"]?["strata"]?["engineOptions"] is not JsonArray { Count: > 0 } eo || eo[0]?["choices"] is not JsonArray { Count: > 0 }
                    || st.Body["startWith"]?["packs"] is not JsonArray { Count: 0 }
                    || (await Send("/api/worker/planner/startwith", """{"kind":"strata","strata":{"engine":{"parallel":"3"}}}""")).Status != 400)
                    return Fail($"a Strata row saved as Custom: {st.Status} {st.Body}");
            }
            finally
            {
                (_settings.BasaltModelsDir, _settings.StartWith, _settings.ShareHost) = (packsDir, startWas, shareWas);
                _settings.Save();
                try { Directory.Delete(packDir, true); } catch (IOException) { }
            }
            // Load: refused while another load works (no real load is started here)
            _loadingRole = "planner";
            var busyLoad = (await Send("/api/worker/planner/load", "{}")).Status;
            _loadingRole = null;
            if (busyLoad != 409)
                return Fail($"Load while loading: {busyLoad}");
            (_settings.WorkflowMode, _settings.ChatPartner, _settings.TandemNextDeep) = (mode, Tandem.Partner, false);
            if ((await Send("/api/composer", "{}")).Body?["tandem"] is not null)
                return Fail("Next message outside the Tandem workflow");
            _settings.Save();

            var v = await Send(w + "/vram", """{"fields":{"max_seq_length":"8192"}}""");
            if (v.Status != 200 || v.Body is not JsonObject vram || !vram.ContainsKey("gpu") || vram["gpu"] is not null || vram["whole"] is not null || !vram.ContainsKey("gpuTotal"))
                return Fail($"vram with no model: {v.Status} {v.Body}");

            var l = await Send("/api/models/local");
            // other smokes (--ui-smoke) may have put models of their own in this data folder: find ours by label
            var model = l.Body?["models"]?.AsArray().OfType<JsonNode>().FirstOrDefault(x => x["label"]?.ToString() == "smoke-model");
            if (l.Status != 200 || model is null || model["group"]?.ToString() != "text" ||
                model["pickable"]?.GetValue<bool>() != true || model["favorite"]?.GetValue<bool>() != false || model["size"] is null || model["quant"] is null)
                return Fail($"local models: {l.Status} {l.Body}");
            var m = await Send(w + "/model", """{"label":"smoke-model"}""");
            if (m.Status != 200 || CardFor(custom)?.Config.ModelPath != "smoke-model" || m.Body?["worker"]?["model"]?["label"]?.ToString() != "smoke-model" ||
                AppSettings.Load().Workers.First(x => x.Id == custom).ModelOptions.GetValueOrDefault("temperature") != "0.37")
                return Fail($"model: {m.Status} {m.Body}");
            if ((await Send(w + "/model", """{"label":"nope"}""")).Status != 400)
                return Fail("an unknown model was not 400");

            CardFor(custom)!.Config.Remote = new("https://api.example.invalid/v1", "m", "SMOKE_NO_SUCH_KEY", "");
            var r = await Send(w);
            if (r.Body?["source"]?.ToString() != "api" || r.Body["remote"]?["hasKey"]?.GetValue<bool>() != false || r.Body["remote"]?["service"]?.ToString() != "custom" ||
                r.Body["remote"]?["keyEnv"]?.ToString() != "SMOKE_NO_SUCH_KEY")
                return Fail($"a remote worker: {r.Body}");
            var lo = await Send(w + "/local", "{}");
            if (lo.Status != 200 || CardFor(custom)!.Config.Remote is not null || lo.Body?["worker"]?["source"]?.ToString() != "local")
                return Fail($"local: {lo.Status} {lo.Body}");

            foreach (var on in new[] { true, false })
                if ((await Send("/api/favorites", $$"""{"kind":"local","id":"smoke-model","on":{{(on ? "true" : "false")}}}""")).Status != 200 ||
                    AppSettings.Load().LocalFavorites.Contains("smoke-model") != on ||
                    (await Send("/api/models/local")).Body?["models"]?.AsArray().FirstOrDefault(x => x?["label"]?.ToString() == "smoke-model")?["favorite"]?.GetValue<bool>() != on)
                    return Fail($"favorite {on}");
            if ((await Send("/api/favorites", """{"kind":"other","id":"x","on":true}""")).Status != 400)
                return Fail("a bad favorite was not 400");
            // Only models on disk: a hub repo left with lock files only is not listed; a model deleted outside the app (no version
            // change) leaves the list, and the worker saved on it says its model is missing
            var hubDir = Path.Combine(AppSettings.DataRoot, "smoke-hub");
            Directory.CreateDirectory(Path.Combine(hubDir, ".locks", "models--org--Gone-GGUF"));
            File.WriteAllText(Path.Combine(hubDir, ".locks", "models--org--Gone-GGUF", "x.lock"), "");
            Directory.CreateDirectory(Path.Combine(hubDir, "models--org--Gone-GGUF", "refs"));
            var gone = Path.Combine(models, "smoke-gone.gguf");
            File.WriteAllBytes(gone, [0x47, 0x47, 0x55, 0x46, 3, 0, 0, 0]);
            _localModelsVersion++; // as the app's own download does
            static List<string> Labels(JsonNode? body) => [.. body?["models"]?.AsArray().Select(x => x?["label"]?.ToString() ?? "") ?? []];
            var withGone = Labels((await Send("/api/models/local")).Body);
            var picked = await Send(w + "/model", """{"label":"smoke-gone"}""");
            if (!withGone.Contains("smoke-gone") || withGone.Any(x => x.Contains("Gone-GGUF")) || picked.Body?["worker"]?["model"]?["missing"]?.GetValue<bool>() != false)
                return Fail($"models on disk: [{string.Join(", ", withGone)}], picked {picked.Status} {picked.Body?["worker"]?["model"]}");
            File.Delete(gone);
            var afterDelete = Labels((await Send("/api/models/local")).Body);
            if (afterDelete.Contains("smoke-gone") || (await Send(w)).Body?["model"]?["missing"]?.GetValue<bool>() != true)
                return Fail($"a model deleted outside the app: listed [{string.Join(", ", afterDelete)}], or not missing on its worker");

            _chatBusy = true;
            try
            {
                var busy = await Send("/api/workers/add", """{"purpose":""}""");
                if (busy.Status != 409 || busy.Body?["error"]?.ToString() != WebBusyText || (await Send(w + "/remove", "{}")).Status != 409)
                    return Fail($"add or remove while busy: {busy.Status} {busy.Body}");
            }
            finally { _chatBusy = false; }

            if ((await Send(w + "/remove", "{}")).Status != 200 || (await Workers()).Any(x => x!["role"]!.ToString() == custom) || CardFor(custom) is not null)
                return Fail("remove");
            if ((await Send("/api/worker/planner/remove", "{}")).Status != 403 || CardFor("planner") is null)
                return Fail("a built-in's remove was not 403");
            if ((await Send("/api/worker/nope")).Status != 404 || (await Send("/api/worker/nope/save", "{}")).Status != 404 ||
                (await Send("/api/worker/nope/rename", """{"title":"x"}""")).Status != 404 || (await Send("/api/worker/planner/nope", "{}")).Status != 404)
                return Fail("an unknown role or action was not 404");
            return true;
        }
        finally
        {
            _settings.ModelsFolder = folder;
            Environment.SetEnvironmentVariable("HF_HUB_CACHE", hubWas);
            if (custom is not null && CardFor(custom) is { } left)
                RemoveWorker(left);
        }
    }
}
