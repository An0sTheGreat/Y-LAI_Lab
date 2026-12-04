using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// Synced mode's settings as records (SYNCED-BUILD.md): AppSettings JSON (default options, PascalCase) <-> SyncRecords.
// The list members below sync one record per item; every other member not in Profiles.DeviceOnly is one "setting" record
// (id = the member name, payload = its value). Nested device paths never go into a record, and on Apply this PC keeps its own.
internal static class SettingsRecords
{
    static string Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    public static readonly Dictionary<string, (string Kind, Func<JsonNode, string> Id)> Lists = new()
    {
        ["Workers"] = ("worker", w => Text(w["Id"])),
        ["Presets"] = ("worker-preset", p => Text(p["Name"])),
        ["ChatPresets"] = ("chat-preset", p => Text(p["Name"])),
        ["ModelPresets"] = ("model-preset", p => Text(p["Name"]) + "|" + Text(p["Model"])),
    };

    // Changes from before to after, payloads path-stripped. A null payload: a list item removed.
    public static List<(string Kind, string Id, JsonNode? Payload)> Diff(JsonObject before, JsonObject after)
    {
        var changes = new List<(string, string, JsonNode?)>();
        foreach (var (name, value) in after)
        {
            if (Profiles.DeviceOnly.Contains(name))
                continue;
            if (Lists.TryGetValue(name, out var list))
            {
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

    // current with the records' values. DeviceOnly members and nested device paths keep current's; existing list items keep their
    // positions, new ones are appended. Unknown kinds, DeviceOnly members and setting tombstones are ignored.
    public static JsonObject Apply(JsonObject current, IEnumerable<SyncRecord> records)
    {
        var result = current.DeepClone().AsObject();
        foreach (var r in records)
        {
            if (r.Kind == "setting")
            {
                if (r.Deleted || r.Payload is not { } p || Profiles.DeviceOnly.Contains(r.Id) || Lists.ContainsKey(r.Id))
                    continue;
                var value = JsonNode.Parse(p.GetRawText());
                if (value is not null)
                    Paths("setting", r.Id, value, result[r.Id]);
                result[r.Id] = value;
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

    // Removes the device paths from node, then puts back local's (this PC's) value of each where local has one.
    static void Paths(string kind, string member, JsonNode node, JsonNode? local)
    {
        switch (kind, member)
        {
            case ("setting", "ImageGen" or "ChatImage"):
                Keep(node, local, "LocalModel", "InitImage");
                break;
            case ("setting", "ImageQuants") when node is JsonObject quants:
                foreach (var (recipe, file) in quants)
                    if (file is not null)
                        Keep(file, local?[recipe], "Local");
                break;
            case ("worker", _):
                Keep(node, local, "ModelPath", "GgufFile");
                break;
            case ("worker-preset" or "chat-preset", _) when node is JsonObject:
                // a preset's worker cards are workers too, and its roles are config.json objects whose auto_load holds the model's path
                if (node["Workers"] is JsonArray workers)
                    foreach (var w in workers)
                        if (w is JsonObject)
                            Keep(w, (local?["Workers"] as JsonArray)?.FirstOrDefault(l => l is JsonObject && Text(l["Id"]) == Text(w["Id"])), "ModelPath", "GgufFile");
                if (node["Roles"] is JsonObject roles)
                    foreach (var (role, text) in roles.ToList())
                        if (RoleWithoutPaths(Text(text), Text(local?["Roles"]?[role])) is { } kept)
                            roles[role] = kept;
                break;
        }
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

    // The role's JSON with auto_load's model_path/gguf_file (also under local_settings, where a Remote switch keeps them) taken
    // from local; null when nothing changed or the text is not a JSON object.
    static string? RoleWithoutPaths(string text, string local)
    {
        try
        {
            if (JsonNode.Parse(text) is not JsonObject role)
                return null;
            var mine = local == "" ? null : JsonNode.Parse(local) as JsonObject;
            var before = role.ToJsonString();
            Keep(role["auto_load"] ?? new JsonObject(), mine?["auto_load"], "model_path", "gguf_file");
            Keep(role["local_settings"]?["auto_load"] ?? new JsonObject(), mine?["local_settings"]?["auto_load"], "model_path", "gguf_file");
            var after = role.ToJsonString();
            return after == before ? null : after;
        }
        catch (JsonException) { return null; }
    }

    static Dictionary<string, JsonNode> Items(JsonNode? list, Func<JsonNode, string> id)
    {
        var items = new Dictionary<string, JsonNode>();
        if (list is JsonArray a)
            foreach (var item in a)
                if (item is not null)
                    items[id(item)] = item;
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

        applied = Apply(O("""{"ModelPresets":[{"Name":"Fast","Model":"Qwen"},{"Name":"Slow","Model":"Qwen"}]}"""), [R("model-preset", "Fast|Qwen", null, deleted: true)]);
        Assert(applied["ModelPresets"]!.AsArray().Count == 1 && Text(applied["ModelPresets"]![0]!["Name"]) == "Slow", "a tombstoned model-preset is removed");

        applied = Apply(O("""{"Presets":[{"Name":"P","Workers":[{"Id":"w","ModelPath":"C:\\m.gguf"}],"Roles":{"lead":"{\"auto_load\":{\"model_path\":\"C:\\\\lead.gguf\"}}"}}]}"""),
            [R("worker-preset", "P", """{"Name":"P","Workers":[{"Id":"w","ModelPath":"D:\\x.gguf","Title":"T"}],"Roles":{"lead":"{\"auto_load\":{\"model_path\":\"D:\\\\x.gguf\",\"ctx\":8}}"}}""")]);
        var preset = applied["Presets"]![0]!;
        Assert(Text(preset["Workers"]![0]!["ModelPath"]) == "C:\\m.gguf" && Text(preset["Workers"]![0]!["Title"]) == "T"
            && JsonNode.Parse(Text(preset["Roles"]!["lead"]))!["auto_load"]!.ToJsonString() == """{"ctx":8,"model_path":"C:\\lead.gguf"}""",
            "an applied preset keeps this PC's worker and role model paths");
    }
}
