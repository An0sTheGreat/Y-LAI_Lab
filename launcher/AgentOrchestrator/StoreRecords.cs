using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// The stores beside the settings as records (SYNCED-BUILD.md 5.1): memory.py's export as "memory-item" records (id = uid) and
// feeds.json as "feed" records (id = url), the user's skills as "skill" records (id = folder name). Pure: the scans (MainWindow.SyncApply.cs) record what these return.
internal static class StoreRecords
{
    // Each export record that is new, or whose updated is newer than its stored record's. A deleted one stays a payload with
    // deleted:true (memory keeps its own tombstones), never a store tombstone.
    public static List<(string Id, JsonNode? Payload)> MemoryChanges(IEnumerable<JsonObject> export, Func<string, SyncRecord?> get)
    {
        var changes = new List<(string, JsonNode?)>();
        foreach (var item in export)
        {
            if (item["uid"]?.GetValueKind() != JsonValueKind.String || item["updated"]?.GetValueKind() != JsonValueKind.Number)
                continue;
            var uid = item["uid"]!.GetValue<string>();
            var stored = get(uid) is { Payload: { ValueKind: JsonValueKind.Object } p } && p.TryGetProperty("updated", out var u) && u.TryGetDouble(out var d) ? d : (double?)null;
            if (stored is null || item["updated"]!.GetValue<double>() > stored)
                changes.Add((uid, item.DeepClone()));
        }
        return changes;
    }

    // A feed url as knowledge.py set_feeds keeps it: trimmed, http(s) with a host; null for anything it would drop.
    public static string? FeedUrl(JsonNode? url) =>
        url?.GetValueKind() == JsonValueKind.String && url.GetValue<string>().Trim() is var u && Uri.TryCreate(u, UriKind.Absolute, out var parsed)
            && parsed.Scheme is "http" or "https" && parsed.Host.Length > 0 ? u : null;

    // Each local feed (its url as FeedUrl keeps it) not recorded live, or recorded differently (its title); a tombstone for each
    // live record missing locally that this PC has had (had: synceeds-here.json). One it never had is behind, never removed.
    public static List<(string Id, JsonNode? Payload)> FeedChanges(IEnumerable<JsonObject> feeds, IEnumerable<SyncRecord> current, IReadOnlySet<string> had)
    {
        var live = current.Where(r => r.Kind == "feed" && !r.Deleted && r.Payload is not null && FeedUrl(r.Id) == r.Id)
            .ToDictionary(r => r.Id, r => JsonNode.Parse(r.Payload!.Value.GetRawText()));
        var changes = new List<(string, JsonNode?)>();
        var here = new HashSet<string>();
        foreach (var local in feeds)
        {
            if (FeedUrl(local["url"]) is not { } url || !here.Add(url))
                continue;
            var feed = local.DeepClone().AsObject();
            feed["url"] = url;
            if (!live.TryGetValue(url, out var was) || !JsonNode.DeepEquals(was, feed))
                changes.Add((url, feed));
        }
        changes.AddRange(live.Keys.Where(url => !here.Contains(url) && had.Contains(url)).Select(url => (url, (JsonNode?)null)));
        return changes;
    }

    // The live feeds, oldest record first (an added feed goes to the end, as knowledge.py adds it).
    public static List<JsonObject> FeedList(IEnumerable<SyncRecord> feedRecords) =>
        feedRecords.Where(r => r.Kind == "feed" && !r.Deleted && r.Payload is { ValueKind: JsonValueKind.Object } && FeedUrl(r.Id) == r.Id) // a legacy untrimmed id: never written back
            .OrderBy(r => r.Changed).Select(r => JsonNode.Parse(r.Payload!.Value.GetRawText())!.AsObject()).ToList();

    // Each local skill not recorded live or recorded with another hash; a tombstone for each live record whose folder is gone (names
    // in any case, as Windows). A skill over SkillSyncCap is never recorded, nor tombstoned while its folder is here.
    public static List<(string Id, bool Deleted)> SkillChanges(IEnumerable<MainWindow.SkillState> local, IEnumerable<SyncRecord> current)
    {
        var live = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in current.Where(r => r.Kind == "skill" && !r.Deleted && r.Payload is { ValueKind: JsonValueKind.Object }))
            live[r.Id] = r.Payload!.Value.TryGetProperty("hash", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() : null;
        var here = local.ToList();
        var changes = here.Where(s => s.Size <= MainWindow.SkillSyncCap && (!live.TryGetValue(s.Name, out var was) || was != s.Hash)).Select(s => (s.Name, false)).ToList();
        changes.AddRange(live.Keys.Where(id => !here.Any(s => s.Name.Equals(id, StringComparison.OrdinalIgnoreCase))).Select(id => (id, true)));
        return changes;
    }

    // The "profile" record's payload (id "me"). A picture over AvatarCap stays on this PC: no "png", so the others keep theirs.
    public const int AvatarCap = 1024 * 1024;
    public static JsonElement ProfilePayload(string name, string png, DateTime changed) =>
        JsonSerializer.SerializeToElement(png.Length * 3L / 4 > AvatarCap ? (object)new { name, changed } : new { name, png, changed });

    // null: not a profile payload. Png null: the picture was too big to travel, keep this PC's.
    public static (string Name, string? Png, DateTime Changed)? ProfileFrom(JsonElement p) =>
        p.ValueKind == JsonValueKind.Object && p.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
            && p.TryGetProperty("changed", out var c) && c.TryGetDateTime(out var changed)
            ? (n.GetString()!, p.TryGetProperty("png", out var png) && png.ValueKind == JsonValueKind.String ? png.GetString() : null, changed)
            : null;

    // This PC's own usage when it differs from its stored "usage" record; null when the record already holds it.
    public static JsonElement? UsageChange(UsageStats own, SyncRecord? stored)
    {
        var now = JsonSerializer.SerializeToNode(own);
        return stored is { Deleted: false, Payload: { } p } && JsonNode.DeepEquals(JsonNode.Parse(p.GetRawText()), now) ? null : JsonSerializer.SerializeToElement(now);
    }

    // Other PCs' "usage" records into stats.Others; a record under this PC's own id never touches it. True when any was taken.
    public static bool TakeUsage(UsageStats stats, IEnumerable<SyncRecord> records, string self)
    {
        var took = false;
        foreach (var r in records.Where(r => r.Kind == "usage" && !r.Deleted && r.Payload is { ValueKind: JsonValueKind.Object } && !r.Id.Equals(self, StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                if (r.Payload!.Value.Deserialize<UsageStats>() is not { } usage)
                    continue;
                usage.Others = new(); // only a PC's own figures travel
                stats.Others[r.Id] = usage;
                took = true;
            }
            catch (JsonException) { }
        }
        return took;
    }

    public static void SelfTest()
    {
        static void Assert(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("StoreRecords: " + what);
        }
        static JsonObject O(string json) => JsonNode.Parse(json)!.AsObject();
        var t0 = new DateTime(2026, 12, 4, 8, 0, 0, DateTimeKind.Utc);
        SyncRecord R(string kind, string id, string? json, int minute = 0) =>
            new(kind, id, 1, t0.AddMinutes(minute), "P", json is null, json is null ? null : JsonSerializer.Deserialize<JsonElement>(json));

        var stored = new Dictionary<string, SyncRecord>
        {
            ["same"] = R("memory-item", "same", """{"uid":"same","text":"a","updated":10.5,"deleted":false}"""),
            ["older"] = R("memory-item", "older", """{"uid":"older","text":"b","updated":10.5,"deleted":false}"""),
            ["gone"] = R("memory-item", "gone", """{"uid":"gone","text":"c","updated":10.5,"deleted":false}"""),
        };
        var memory = MemoryChanges([O("""{"uid":"new","text":"n","updated":1,"deleted":false}"""), O("""{"uid":"same","text":"a","updated":10.5,"deleted":false}"""),
            O("""{"uid":"older","text":"b2","updated":11.25,"deleted":false}"""), O("""{"uid":"gone","text":"","updated":12,"deleted":true}""")], stored.GetValueOrDefault);
        Assert(string.Join(",", memory.Select(c => c.Id)) == "new,older,gone", "a new and an updated uid are emitted, an unchanged one skipped: " + string.Join(",", memory.Select(c => c.Id)));
        Assert(memory.All(c => c.Payload is not null) && memory[2].Payload!["deleted"]!.GetValue<bool>() && memory[1].Payload!["text"]!.GetValue<string>() == "b2",
            "a deleted export is a payload with deleted:true, not a tombstone");

        List<SyncRecord> feeds = [R("feed", "https://a/rss", """{"url":"https://a/rss"}""", 1), R("feed", "https://b/rss", """{"url":"https://b/rss"}""", 2),
            R("feed", "https://old/rss", null, 3)];
        HashSet<string> had = ["https://a/rss", "https://b/rss", "https://old/rss"];
        var changes = FeedChanges([O("""{"url":"https://a/rss"}"""), O("""{"url":"https://c/rss","title":"C"}""")], feeds, had);
        Assert(changes.Count == 2 && changes[0] is ("https://c/rss", { }) && changes[1] is ("https://b/rss", null),
            "a new url is recorded, a removed one becomes a tombstone, a removed tombstone stays as it is: " + string.Join(",", changes.Select(c => c.Id)));
        Assert(FeedChanges([O("""{"url":"https://a/rss","title":"A"}""")], feeds, had) is [("https://a/rss", { }), ("https://b/rss", null)], "a feed's new title is recorded");
        Assert(FeedChanges([O("""{"url":"https://a/rss"}""")], feeds, new HashSet<string> { "https://a/rss" }) is [],
            "a live feed this PC never had (its record not written here yet) is not tombstoned");
        Assert(FeedChanges([O("""{"url":" https://a/rss "}"""), O("""{"url":"https://b/rss"}"""), O("""{"url":"ftp://x/rss"}"""), O("""{"url":"https:///none"}""")], feeds, had) is [],
            "a url is trimmed before it is compared, and one set_feeds would drop (not http(s), no host) is never recorded");
        Assert(FeedChanges([O("""{"url":"https://a/rss "}""")], [R("feed", "https://a/rss ", """{"url":"https://a/rss "}""")], new HashSet<string> { "https://a/rss " }) is [("https://a/rss", { } trimmed)]
            && trimmed["url"]!.GetValue<string>() == "https://a/rss", "an untrimmed url is recorded trimmed, and a live record under an untrimmed id is never tombstoned");
        Assert(FeedList([R("feed", "https://a/rss ", """{"url":"https://a/rss "}"""), R("feed", "https://b/rss", """{"url":"https://b/rss"}""")]) is [{ } only] && only["url"]!.GetValue<string>() == "https://b/rss",
            "a legacy untrimmed feed record is never written back to feeds.json (it could never be unfollowed)");
        Assert(string.Join(" ", FeedList(feeds).Select(f => f["url"]!.GetValue<string>())) == "https://a/rss https://b/rss", "FeedList ignores tombstones");

        MainWindow.SkillState S(string name, string hash, long size = 10) => new(name, hash, t0, size);
        List<SyncRecord> skills = [R("skill", "edited", """{"hash":"H1"}"""), R("skill", "same", """{"hash":"H3"}"""), R("skill", "gone", """{"hash":"H4"}"""),
            R("skill", "dropped", null), R("skill", "big", """{"hash":"H5"}""")];
        var skillChanges = StoreRecords.SkillChanges([S("new", "N"), S("edited", "H2"), S("Same", "H3"), S("big", "", MainWindow.SkillSyncCap + 1)], skills);
        Assert(string.Join(",", skillChanges.Select(c => c.Id + (c.Deleted ? "-" : "+"))) == "new+,edited+,gone-",
            "a new and an edited skill are changes, a removed one a tombstone; an unchanged, a big and an old tombstone nothing: " + string.Join(",", skillChanges.Select(c => c.Id + (c.Deleted ? "-" : "+"))));

        Assert(ProfileFrom(ProfilePayload("Sam", "iVBO", t0)) is ("Sam", "iVBO", var when) && when == t0 && ProfileFrom(ProfilePayload("Sam", "", t0)) is (_, "", _),
            "a profile payload round trips; no picture is an empty png");
        Assert(ProfileFrom(ProfilePayload("Sam", new string('A', AvatarCap / 3 * 4 + 8), t0)) is ("Sam", null, _), "a picture over the cap is left out: the name only");
        Assert(ProfileFrom(JsonSerializer.SerializeToElement(new { name = 5 })) is null, "a payload without a name string is not a profile");

        var own = new UsageStats { Lifetime = 7 };
        Assert(UsageChange(own, null) is { } first && UsageChange(own, R("usage", "PC", first.GetRawText())) is null && UsageChange(new UsageStats { Lifetime = 8 }, R("usage", "PC", first.GetRawText())) is not null,
            "usage is a change when new or different, not when the record holds it");
        var stats = new UsageStats { Lifetime = 5 };
        Assert(TakeUsage(stats, [R("usage", "OTHER", """{"Lifetime":100,"Others":{"X":{"Lifetime":1}}}"""), R("usage", "me", """{"Lifetime":999}"""), R("usage", "BAD", "[1]")], "ME")
            && stats.Others.Keys.Single() == "OTHER" && stats.Others["OTHER"].Others.Count == 0 && stats.Lifetime == 5 && stats.Combined().Lifetime == 105,
            "other PCs' usage goes into Others; a record under this PC's own id (any case) changes nothing");
    }
}
