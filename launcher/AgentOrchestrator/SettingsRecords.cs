using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// Synced mode's settings as records (SYNCED-BUILD.md): AppSettings JSON (default options, PascalCase) <-> SyncRecords.
// The list members below sync one record per item; every other member not in Profiles.DeviceOnly is one "setting" record
// (id = the member name, payload = its value). Nested device paths, GPU picks and LoRA picks never go into a record; on Apply this
// PC keeps its own (a path only while the item names the same model or recipe; otherwise it is left empty for the PC to resolve).
internal static class SettingsRecords
{
    static string Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    public static readonly Dictionary<string, (string Kind, Func<JsonNode, string> Id)> Lists = new()
    {
        ["Workers"] = ("worker", w => Text(w["Id"])),
        ["Presets"] = ("worker-preset", p => Text(p["Name"])),
        ["ChatPresets"] = ("chat-preset", p => Text(p["Name"])),
        // the app keeps presets of the same name and model apart by quant (MainWindow.ModelSettings PresetOtherQuant)
        ["ModelPresets"] = ("model-preset", p => JsonSerializer.Serialize(new[] { Text(p["Name"]), Text(p["Model"]), Text(p["Quant"]) })),
        ["BasaltPresets"] = ("basalt-preset", p => Text(p["Name"])),
        ["StrataPresets"] = ("strata-preset", p => Text(p["Name"])),
    };

    // Dictionary members that sync one record per key (id = the key): an edit to one agent's Start with carries only that agent's.
    public static readonly Dictionary<string, string> Maps = new() { ["StartWith"] = "start-with" };

    // Every per-item kind (Lists' and Maps').
    public static IEnumerable<string> ItemKinds => Lists.Values.Select(l => l.Kind).Concat(Maps.Values);

    // A member synced per item. Its whole-value "setting" record (an app before 2026-12-09 sent BasaltPresets, StrataPresets and
    // StartWith so) is ignored on Apply, so a PC not yet updated cannot replace every item with its own copy.
    static bool PerItem(string member) => Lists.ContainsKey(member) || Maps.ContainsKey(member);

    // Members that travel in a record of their own kind, never as a "setting": the profile's name and time ("profile", MainWindow.SyncApply.cs).
    public static readonly HashSet<string> OwnRecord = ["ProfileName", "ProfileChanged"];

    // Changes from before to after, payloads path-stripped. A null payload: a list item removed.
    public static List<(string Kind, string Id, JsonNode? Payload)> Diff(JsonObject before, JsonObject after)
    {
        var changes = new List<(string, string, JsonNode?)>();
        foreach (var (name, value) in after)
        {
            if (Profiles.DeviceOnly.Contains(name) || OwnRecord.Contains(name))
                continue;
            if (Lists.TryGetValue(name, out var list) || Maps.ContainsKey(name))
            {
                if (list.Kind is null)
                    list = (Maps[name], _ => "");
                var old = Items(before[name], list.Id);
                var now = Items(value, list.Id);
                foreach (var (id, item) in now)
                {
                    var stripped = StripPaths(list.Kind, id, item);
                    if (!old.TryGetValue(id, out var was) || !JsonNode.DeepEquals(StripPaths(list.Kind, id, was), stripped))
                        changes.Add((list.Kind, id, stripped));
                }
                foreach (var id in old.Keys)
                    if (!now.ContainsKey(id))
                        changes.Add((list.Kind, id, null));
            }
            else if (value is not null && (before[name] is not { } was || !JsonNode.DeepEquals(StripPaths("setting", name, was), StripPaths("setting", name, value))))
                changes.Add(("setting", name, StripPaths("setting", name, value)));
        }
        return changes;
    }

    // A device's changes held until its first pull (MainWindow.SyncApply.cs EndHold): those the pull did not bring.
    public static List<(string Kind, string Id, JsonNode? Payload)> HeldChanges(JsonObject before, JsonObject after, IReadOnlySet<(string Kind, string Id)> pulled) =>
        Diff(before, after).Where(c => !pulled.Contains((c.Kind, c.Id))).ToList();

    // current with the records' values. DeviceOnly members and nested device paths keep current's; existing list items keep their
    // positions, new ones are appended. Unknown kinds, DeviceOnly members and setting tombstones are ignored.
    public static JsonObject Apply(JsonObject current, IEnumerable<SyncRecord> records)
    {
        var result = current.DeepClone().AsObject();
        foreach (var r in records)
        {
            if (r.Kind == "setting")
            {
                if (r.Deleted || r.Payload is not { } p || Profiles.DeviceOnly.Contains(r.Id) || OwnRecord.Contains(r.Id) || PerItem(r.Id))
                    continue;
                var value = JsonNode.Parse(p.GetRawText());
                if (value is not null)
                    Paths("setting", r.Id, value, result[r.Id]);
                result[r.Id] = value;
                continue;
            }
            if (Maps.FirstOrDefault(m => m.Value == r.Kind).Key is { } map)
            {
                if (result[map] is not JsonObject entries)
                    result[map] = entries = [];
                if (r.Deleted || r.Payload is null)
                    entries.Remove(r.Id);
                else
                    entries[r.Id] = JsonNode.Parse(r.Payload.Value.GetRawText());
                continue;
            }
            var (member, list) = Lists.FirstOrDefault(l => l.Value.Kind == r.Kind);
            if (member is null)
                continue;
            if (result[member] is not JsonArray items)
                result[member] = items = [];
            var at = -1;
            for (var i = 0; i < items.Count && at < 0; i++)
                if (items[i] is { } item && list.Id(item) == r.Id)
                    at = i;
            if (r.Deleted || r.Payload is not { } payload)
            {
                if (at >= 0)
                    items.RemoveAt(at);
                continue;
            }
            if (JsonNode.Parse(payload.GetRawText()) is not JsonObject node)
                continue;
            Paths(r.Kind, r.Id, node, at >= 0 ? items[at] : null);
            if (at >= 0)
                items[at] = node;
            else
                items.Add(node);
        }
        return result;
    }

    // A copy of payload without the nested device paths.
    public static JsonNode StripPaths(string kind, string idOrMember, JsonNode payload)
    {
        var copy = payload.DeepClone();
        Paths(kind, idOrMember, copy, null);
        return copy;
    }

    static readonly string[] Hardware = ["gpu_ids", "tensor_split"]; // ModelOptions keys: this PC's GPUs

    static JsonNode? At(JsonNode? node, string key) => node is JsonObject o ? o[key] : null;

    // Removes the device-only fields from node, then puts back local's (this PC's) value of each where local has one and, for a
    // path, local names the same model (or recipe). local null: strip only.
    static void Paths(string kind, string member, JsonNode node, JsonNode? local)
    {
        switch (kind, member)
        {
            case ("setting", "ImageGen" or "ChatImage"):
                Keep(node, local, "Loras"); // AppSettings.ImageLoras' copy (LorasOf): files in this PC's LoRA folder
                Keep(node, Text(At(node, "RecipeId")) == Text(At(local, "RecipeId")) ? local : null, "LocalModel", "InitImage");
                break;
            case ("setting", "ImageQuants") when node is JsonObject quants:
                foreach (var (recipe, file) in quants)
                    if (file is not null)
                        Keep(file, At(local, recipe), "Local");
                break;
            case ("worker", _):
                Worker(node, local);
                break;
            case ("model-preset", _):
                Keep(At(node, "Options") ?? new JsonObject(), At(local, "Options"), Hardware);
                break;
            case ("worker-preset" or "chat-preset", _):
                // a preset's worker cards are workers too, and its roles are config.json objects whose auto_load holds the model's path
                if (At(node, "Workers") is JsonArray workers)
                    foreach (var w in workers)
                        if (w is not null)
                            Worker(w, (At(local, "Workers") as JsonArray)?.FirstOrDefault(l => Text(At(l, "Id")) == Text(At(w, "Id"))));
                if (At(node, "Roles") is JsonObject roles)
                    foreach (var (role, text) in roles.ToList())
                        if (RoleWithoutPaths(Text(text), Text(At(At(local, "Roles"), role))) is { } kept)
                            roles[role] = kept;
                break;
        }
    }

    static void Worker(JsonNode node, JsonNode? local)
    {
        if (node is not JsonObject w)
            return;
        var same = local is JsonObject && new[] { "ModelId", "ModelExpected", "ModelVariant" }.All(k => Text(w[k]) == Text(At(local, k)));
        ModelPath(w, same ? local : null, "ModelPath");
        Keep(w, same ? local : null, "GgufFile");
        Keep(At(w, "ModelOptions") ?? new JsonObject(), At(local, "ModelOptions"), Hardware);
    }

    // A model path that is a Hugging Face repo id ("org/Model-GGUF") syncs as it is; a file path is this PC's.
    static void ModelPath(JsonObject o, JsonNode? local, string field)
    {
        if (Text(o[field]) is { Length: > 0 } path && !Path.IsPathRooted(path))
            return;
        Keep(o, local, field);
    }

    static void Keep(JsonNode node, JsonNode? local, params string[] fields)
    {
        if (node is not JsonObject o)
            return;
        foreach (var f in fields)
        {
            o.Remove(f);
            if (local is JsonObject l && l.TryGetPropertyValue(f, out var mine))
                o[f] = mine?.DeepClone();
        }
    }

    // A built-in role's config.json object (a "role" record): text with local's device fields; local "" strips them.
    public static string Role(string text, string local = "") => RoleWithoutPaths(text, local) ?? text;

    // The role's JSON with auto_load's device fields (also under local_settings, where a Remote switch keeps them) taken from local;
    // null when nothing changed or the text is not a JSON object. A local that is not JSON keeps nothing.
    static string? RoleWithoutPaths(string text, string local)
    {
        JsonObject? mine = null;
        try { mine = JsonNode.Parse(local) as JsonObject; }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { }
        try
        {
            if (JsonNode.Parse(text) is not JsonObject role)
                return null;
            var before = role.ToJsonString();
            AutoLoad(role, mine);
            AutoLoad(At(role, "local_settings"), At(mine, "local_settings"));
            var after = role.ToJsonString();
            return after == before ? null : after;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; }
    }

    // scope: a role or its local_settings. Its auto_load's paths stay this PC's while the scope names the same model (the keys
    // LauncherLogic writes beside model_path); its GPU picks always do.
    static void AutoLoad(JsonNode? scope, JsonNode? local)
    {
        if (At(scope, "auto_load") is not JsonObject load)
            return;
        var mine = At(local, "auto_load");
        var same = mine is JsonObject && Text(At(scope, "expected_model_contains")) == Text(At(local, "expected_model_contains"))
            && Text(At(scope, "display_name")) == Text(At(local, "display_name")) && Text(load["gguf_variant"]) == Text(At(mine, "gguf_variant"));
        ModelPath(load, same ? mine : null, "model_path");
        Keep(load, same ? mine : null, "gguf_file");
        Keep(load, mine, Hardware);
    }

    static Dictionary<string, JsonNode> Items(JsonNode? list, Func<JsonNode, string> id)
    {
        var items = new Dictionary<string, JsonNode>();
        if (list is JsonArray a)
            foreach (var item in a)
                if (item is not null)
                    items[id(item)] = item;
        if (list is JsonObject map) // a Maps member: by key
            foreach (var (key, item) in map)
                if (item is not null)
                    items[key] = item;
        return items;
    }

    public static void SelfTest()
    {
        static void Assert(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("SettingsRecords: " + what);
        }
        static JsonObject O(string json) => JsonNode.Parse(json)!.AsObject();
        static SyncRecord R(string kind, string id, string? payload, bool deleted = false) =>
            new(kind, id, 1, DateTime.UtcNow, "B", deleted, payload is null ? null : JsonSerializer.Deserialize<JsonElement>(payload));

        var d = Diff(O("""{"Theme":"Gold"}"""), O("""{"Theme":"Oled"}"""));
        Assert(d.Count == 1 && d[0].Kind == "setting" && d[0].Id == "Theme" && Text(d[0].Payload) == "Oled", "a changed setting is one setting record");
        Assert(Diff(O("""{"ShareHost":"a"}"""), O("""{"ShareHost":"b"}""")).Count == 0, "Diff ignores ShareHost (DeviceOnly)");

        d = Diff(O("""{"Workers":[{"Id":"w","Name":"A","ModelPath":"C:\\m\\a.gguf"},{"Id":"x","Name":"X"}]}"""),
                 O("""{"Workers":[{"Id":"w","Name":"B","ModelPath":"C:\\m\\a.gguf"},{"Id":"x","Name":"X"}]}"""));
        Assert(d.Count == 1 && d[0].Kind == "worker" && d[0].Id == "w" && Text(d[0].Payload!["Name"]) == "B", "a renamed worker is one worker record");
        Assert(Diff(O("""{"Workers":[{"Id":"w","ModelPath":"C:\\a.gguf"}]}"""), O("""{"Workers":[{"Id":"w","ModelPath":"D:\\a.gguf"}]}""")).Count == 0,
            "a worker whose only change is its path records nothing");

        d = Diff(O("""{"Presets":[{"Name":"P","Workers":[]},{"Name":"Q","Workers":[]}]}"""), O("""{"Presets":[{"Name":"Q","Workers":[]}]}"""));
        Assert(d.Count == 1 && d[0] is ("worker-preset", "P", null), "a removed preset gives a null payload");

        var everything = Diff(O("{}"), O("""
            {"Workers":[{"Id":"w","ModelPath":"C:\\m\\a.gguf","GgufFile":"C:\\m\\b.gguf"}],
             "Presets":[{"Name":"P","Workers":[{"Id":"w","ModelPath":"C:\\m\\a.gguf"}],"Roles":{"implementer":"{\"auto_load\":{\"model_path\":\"C:\\\\m\\\\a.gguf\",\"ctx\":4}}"}}],
             "ImageGen":{"RecipeId":"r","LocalModel":"C:\\i\\x.safetensors","InitImage":"C:\\i\\in.png"},
             "ChatImage":{"LocalModel":"C:\\i\\y.safetensors"},
             "ImageQuants":{"r":{"Flag":"--diffusion-model","Repo":"o/r","Path":"q.gguf","Size":1,"Local":"C:\\i\\q.gguf"}}}
            """));
        var all = string.Join("\n", everything.Select(c => c.Payload?.ToJsonString()));
        Assert(everything.Count == 5 && !all.Contains("ModelPath") && !all.Contains("GgufFile") && !all.Contains("LocalModel") && !all.Contains("InitImage")
            && !all.Contains("Local\"") && !all.Contains("model_path") && all.Contains("ctx"), "Diff payloads never carry a device path");

        var applied = Apply(O("""{"Workers":[{"Id":"v","Name":"V"},{"Id":"w","ModelPath":"C:\\m\\a.gguf","Name":"A"}]}"""),
            [R("worker", "w", """{"Id":"w","Name":"B","ModelPath":"D:\\other.gguf"}"""), R("worker", "n", """{"Id":"n","Name":"N","GgufFile":"D:\\n.gguf"}""")]);
        var ws = applied["Workers"]!.AsArray();
        Assert(Text(ws[1]!["Name"]) == "B" && Text(ws[1]!["ModelPath"]) == "C:\\m\\a.gguf", "an applied worker keeps this PC's ModelPath");
        Assert(ws.Count == 3 && Text(ws[0]!["Id"]) == "v" && Text(ws[2]!["Id"]) == "n" && ws[2]!["GgufFile"] is null,
            "existing items keep their positions, a new one is appended without the sender's path");

        var current = O("""{"ShareHost":"100.1.1.1","Theme":"Gold","ImageGen":{"Steps":8,"LocalModel":"C:\\mine.gguf"}}""");
        applied = Apply(current, [R("setting", "ShareHost", "\"100.9.9.9\""), R("setting", "Theme", null, deleted: true), R("mystery", "x", "1"),
            R("setting", "ImageGen", """{"Steps":20,"LocalModel":"D:\\theirs.gguf"}""")]);
        Assert(Text(applied["ShareHost"]) == "100.1.1.1" && Text(applied["Theme"]) == "Gold" && applied["mystery"] is null,
            "a DeviceOnly setting, a setting tombstone and an unknown kind change nothing");
        Assert((int)applied["ImageGen"]!["Steps"]! == 20 && Text(applied["ImageGen"]!["LocalModel"]) == "C:\\mine.gguf", "an applied ImageGen keeps this PC's LocalModel");

        applied = Apply(O("""{"ModelPresets":[{"Name":"Fast","Model":"Qwen"},{"Name":"Slow","Model":"Qwen"}]}"""), [R("model-preset", """["Fast","Qwen",""]""", null, deleted: true)]);
        Assert(applied["ModelPresets"]!.AsArray().Count == 1 && Text(applied["ModelPresets"]![0]!["Name"]) == "Slow", "a tombstoned model-preset is removed");

        applied = Apply(O("""{"Presets":[{"Name":"P","Workers":[{"Id":"w","ModelPath":"C:\\m.gguf"}],"Roles":{"lead":"{\"auto_load\":{\"model_path\":\"C:\\\\lead.gguf\"}}"}}]}"""),
            [R("worker-preset", "P", """{"Name":"P","Workers":[{"Id":"w","ModelPath":"D:\\x.gguf","Title":"T"}],"Roles":{"lead":"{\"auto_load\":{\"model_path\":\"D:\\\\x.gguf\",\"ctx\":8}}"}}""")]);
        var preset = applied["Presets"]![0]!;
        Assert(Text(preset["Workers"]![0]!["ModelPath"]) == "C:\\m.gguf" && Text(preset["Workers"]![0]!["Title"]) == "T"
            && JsonNode.Parse(Text(preset["Roles"]!["lead"]))!["auto_load"]!.ToJsonString() == """{"ctx":8,"model_path":"C:\\lead.gguf"}""",
            "an applied preset keeps this PC's worker and role model paths");

        // Model presets of the same name and model but another quant are separate records.
        const string q4 = """{"Name":"Fast","Model":"Qwen","Quant":"Q4","SystemPrompt":""}""", q8 = """{"Name":"Fast","Model":"Qwen","Quant":"Q8","SystemPrompt":""}""";
        d = Diff(O($$"""{"ModelPresets":[{{q4}},{{q8}}]}"""), O($$"""{"ModelPresets":[{{q4}},{{q8.Replace("\"\"}", "\"hi\"}")}}]}"""));
        Assert(d.Count == 1 && d[0].Id == """["Fast","Qwen","Q8"]""" && Text(d[0].Payload!["SystemPrompt"]) == "hi", "editing one quant's preset records only that one");
        d = Diff(O($$"""{"ModelPresets":[{{q4}},{{q8}}]}"""), O($$"""{"ModelPresets":[{{q8}}]}"""));
        Assert(d.Count == 1 && d[0] is ("model-preset", """["Fast","Qwen","Q4"]""", null), "deleting one quant's preset tombstones only that one");
        applied = Apply(O($$"""{"ModelPresets":[{{q4}},{{q8}}]}"""), [R(d[0].Kind, d[0].Id, null, deleted: true)]);
        Assert(applied["ModelPresets"]!.AsArray().Count == 1 && Text(applied["ModelPresets"]![0]!["Quant"]) == "Q8", "the quant's tombstone removes only it");

        // A path stays this PC's only for the same model; a repo id is no path; GPU and LoRA picks never leave the PC.
        applied = Apply(O("""
            {"Workers":[{"Id":"a","ModelId":"X","ModelPath":"C:\\x.gguf","GgufFile":"C:\\x1.gguf","ModelOptions":{"gpu_ids":"0,1","tensor_split":"3,1"}},
                        {"Id":"b","ModelId":"X","ModelPath":"C:\\x.gguf","GgufFile":"C:\\x1.gguf"}],
             "ImageGen":{"RecipeId":"r1","LocalModel":"C:\\l.gguf","InitImage":"C:\\in.png","Loras":[{"File":"mine"}]}}
            """), [R("worker", "a", """{"Id":"a","ModelId":"Y","ModelOptions":{"gpu_ids":"2","temperature":"0.4"}}"""),
                   R("worker", "b", """{"Id":"b","ModelId":"X","Title":"T"}"""),
                   R("setting", "ImageGen", """{"RecipeId":"r2","Loras":[{"File":"theirs"}]}""")]);
        ws = applied["Workers"]!.AsArray();
        Assert(ws[0]!["ModelPath"] is null && ws[0]!["GgufFile"] is null, "a worker whose model changed applies with empty paths");
        Assert(ws[0]!["ModelOptions"]!.ToJsonString() == """{"temperature":"0.4","gpu_ids":"0,1","tensor_split":"3,1"}""", "an applied worker keeps this PC's GPUs");
        Assert(Text(ws[1]!["ModelPath"]) == "C:\\x.gguf" && Text(ws[1]!["GgufFile"]) == "C:\\x1.gguf", "a worker with the same model keeps this PC's paths");
        Assert(applied["ImageGen"]!["LocalModel"] is null && applied["ImageGen"]!["InitImage"] is null && applied["ImageGen"]!["Loras"]!.ToJsonString() == """[{"File":"mine"}]""",
            "another recipe drops this PC's model and init image; LoRA picks stay this PC's");
        d = Diff(O("{}"), O("""{"Workers":[{"Id":"h","ModelPath":"org/Model-GGUF","ModelOptions":{"gpu_ids":"0"}}],"ModelPresets":[{"Name":"N","Options":{"tensor_split":"1,1","top_k":"5"}}],"ImageGen":{"Loras":[{"File":"x"}]}}"""));
        all = string.Join("\n", d.Select(c => c.Payload?.ToJsonString()));
        Assert(d.Count == 3 && all.Contains("org/Model-GGUF") && all.Contains("top_k") && !all.Contains("gpu_ids") && !all.Contains("tensor_split") && !all.Contains("Loras"),
            "a repo id syncs unstripped; GPU and LoRA picks never do");

        // Roles: a local that is not JSON keeps nothing; local_settings.auto_load follows its own model; GPUs stay.
        applied = Apply(O("""{"ChatPresets":[{"Name":"C","Roles":{"lead":"not json","coder":"{\"display_name\":\"M\",\"auto_load\":{\"gpu_ids\":[0]},\"local_settings\":{\"display_name\":\"M\",\"auto_load\":{\"model_path\":\"C:\\\\m.gguf\"}}}"}}]}"""),
            [R("chat-preset", "C", """{"Name":"C","ChatCards":["coder"],"Roles":{"lead":"{\"auto_load\":{\"model_path\":\"D:\\\\x.gguf\",\"tensor_split\":[1]}}","coder":"{\"display_name\":\"M\",\"auto_load\":{\"gpu_ids\":[5]},\"local_settings\":{\"display_name\":\"M\",\"auto_load\":{\"model_path\":\"D:\\\\t.gguf\"}}}"}}""")]);
        var roles = applied["ChatPresets"]![0]!["Roles"]!;
        Assert(Text(roles["lead"]) == """{"auto_load":{}}""", "a role over local text that is not JSON keeps none of the sender's paths or GPUs");
        Assert(Text(roles["coder"]) == """{"display_name":"M","auto_load":{"gpu_ids":[0]},"local_settings":{"display_name":"M","auto_load":{"model_path":"C:\\m.gguf"}}}"""
            && applied["ChatPresets"]![0]!["ChatCards"]!.ToJsonString() == """["coder"]""", "a chat preset applies with this PC's local_settings path and GPUs");
        applied = Apply(O("""{"ChatPresets":[{"Name":"C","Roles":{"coder":"{\"local_settings\":{\"display_name\":\"M\",\"auto_load\":{\"model_path\":\"C:\\\\m.gguf\"}}}"}}]}"""),
            [R("chat-preset", "C", """{"Name":"C","Roles":{"coder":"{\"local_settings\":{\"display_name\":\"N\",\"auto_load\":{\"model_path\":\"D:\\\\n.gguf\"}}}"}}""")]);
        Assert(Text(applied["ChatPresets"]![0]!["Roles"]!["coder"]) == """{"local_settings":{"display_name":"N","auto_load":{}}}""",
            "local_settings.auto_load for another model drops the path");
        d = Diff(O("""{"ChatPresets":[]}"""), O("""{"ChatPresets":[{"Name":"C","Roles":{"lead":"{\"auto_load\":{\"model_path\":\"C:\\\\a.gguf\",\"ctx\":2}}"}}]}"""));
        Assert(d.Count == 1 && d[0].Kind == "chat-preset" && Text(d[0].Payload!["Roles"]!["lead"]) == """{"auto_load":{"ctx":2}}""", "a new chat preset records without its path");

        // Start with and the Basalt/Strata presets sync per entry: one edit carries only its entry, and a whole-value record from an
        // app that is not updated yet changes nothing.
        const string sw = """{"StartWith":{"a":{"Kind":"basalt","Preset":"Q"},"b":{"Kind":"strata","Preset":""}},"BasaltPresets":[{"Name":"Q","Context":1},{"Name":"R","Context":2}],"StrataPresets":[{"Name":"T"}]}""";
        d = Diff(O(sw), O(sw.Replace("\"Preset\":\"\"", "\"Preset\":\"T\"").Replace("\"Context\":2", "\"Context\":3")));
        Assert(d.Count == 2 && d.Any(c => c is ("start-with", "b", not null)) && d.Any(c => c is ("basalt-preset", "R", not null)),
            "one Start with or Basalt preset edit is one record of that entry: " + string.Join(",", d.Select(c => c.Kind + "/" + c.Id)));
        d = Diff(O(sw), O(sw.Replace(""","b":{"Kind":"strata","Preset":""}""", "")));
        Assert(d.Count == 1 && d[0] is ("start-with", "b", null), "an agent's Start with turned off is that entry's tombstone");
        applied = Apply(O(sw), [R("start-with", "b", """{"Kind":"basalt","Preset":"R"}"""), R("start-with", "a", null, deleted: true), R("strata-preset", "U", """{"Name":"U"}""")]);
        Assert(applied["StartWith"]!.ToJsonString() == """{"b":{"Kind":"basalt","Preset":"R"}}""" && applied["StrataPresets"]!.AsArray().Count == 2,
            "a Start with record sets or removes only its agent; a new Strata preset is added");
        applied = Apply(O(sw), [R("setting", "StartWith", """{"z":{"Kind":"basalt"}}"""), R("setting", "BasaltPresets", "[]"), R("setting", "StrataPresets", "[]")]);
        Assert(JsonNode.DeepEquals(applied, O(sw)), "an older app's whole-value StartWith or preset list record changes nothing");

        // A device's changes held until its first pull: the keys the pull brought take the primary's; the rest are recorded.
        var held = HeldChanges(O(sw), O(sw.Replace("\"Preset\":\"Q\"", "\"Preset\":\"R\"").Replace("\"Preset\":\"\"", "\"Preset\":\"T\"")),
            new HashSet<(string, string)> { ("start-with", "a") });
        Assert(held.Count == 1 && held[0] is ("start-with", "b", not null), "a held change the first pull also brought is dropped, the others kept");

        // Round trip: B's records applied over A give B, less what stays on each PC.
        var a = O("""
            {"Theme":"Gold","ShareHost":"1","Workers":[{"Id":"w","ModelId":"X","ModelPath":"C:\\a.gguf","ModelOptions":{"gpu_ids":"0"}},{"Id":"gone"}],
             "Presets":[{"Name":"P","Workers":[{"Id":"w","ModelPath":"C:\\a.gguf"}],"Roles":{}}],"ModelPresets":[{"Name":"F","Model":"Q","Quant":"Q4","Options":{}}]}
            """);
        var b = O("""
            {"Theme":"Oled","ShareHost":"2","Workers":[{"Id":"w","ModelId":"Y","ModelPath":"D:\\b.gguf","ModelOptions":{"gpu_ids":"1","top_k":"3"}},{"Id":"new","Title":"N"}],
             "Presets":[{"Name":"P","Workers":[{"Id":"w","ModelPath":"D:\\b.gguf","Title":"T"}],"Roles":{}},{"Name":"P2","Workers":[],"Roles":{}}],
             "ModelPresets":[{"Name":"F","Model":"Q","Quant":"Q4","Options":{"tensor_split":"1","top_p":"0.9"}}]}
            """);
        static JsonObject Bare(JsonObject s)
        {
            var bare = new JsonObject();
            foreach (var (name, value) in s)
                if (!Profiles.DeviceOnly.Contains(name) && value is not null)
                    bare[name] = Lists.TryGetValue(name, out var list)
                        ? new JsonArray([.. value.AsArray().Select(i => StripPaths(list.Kind, list.Id(i!), i!))])
                        : StripPaths("setting", name, value);
            return bare;
        }
        var trip = Apply(a, Diff(a, b).Select(c => R(c.Kind, c.Id, c.Payload?.ToJsonString(), deleted: c.Payload is null)));
        Assert(JsonNode.DeepEquals(Bare(trip), Bare(b)), "Apply(A, Diff(A, B)) is B less device fields: " + Bare(trip).ToJsonString());
    }
}
