using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// The stores beside the settings as records (SYNCED-BUILD.md 5.1): memory.py's export as "memory-item" records (id = uid) and
// feeds.json as "feed" records (id = url). Pure: the scans (MainWindow.SyncApply.cs) record what these return.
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

    // Each local feed not recorded live, or recorded differently (its title); a tombstone for each live record missing locally.
    public static List<(string Id, JsonNode? Payload)> FeedChanges(IEnumerable<JsonObject> feeds, IEnumerable<SyncRecord> current)
    {
        var live = current.Where(r => r.Kind == "feed" && !r.Deleted && r.Payload is not null).ToDictionary(r => r.Id, r => JsonNode.Parse(r.Payload!.Value.GetRawText()));
        var changes = new List<(string, JsonNode?)>();
        var here = new HashSet<string>();
        foreach (var feed in feeds)
        {
            if (feed["url"]?.GetValueKind() != JsonValueKind.String || !here.Add(feed["url"]!.GetValue<string>()))
                continue;
            var url = feed["url"]!.GetValue<string>();
            if (!live.TryGetValue(url, out var was) || !JsonNode.DeepEquals(was, feed))
                changes.Add((url, feed.DeepClone()));
        }
        changes.AddRange(live.Keys.Where(url => !here.Contains(url)).Select(url => (url, (JsonNode?)null)));
        return changes;
    }

    // The live feeds, oldest record first (an added feed goes to the end, as knowledge.py adds it).
    public static List<JsonObject> FeedList(IEnumerable<SyncRecord> feedRecords) =>
        feedRecords.Where(r => r.Kind == "feed" && !r.Deleted && r.Payload is { ValueKind: JsonValueKind.Object })
            .OrderBy(r => r.Changed).Select(r => JsonNode.Parse(r.Payload!.Value.GetRawText())!.AsObject()).ToList();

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
        var changes = FeedChanges([O("""{"url":"https://a/rss"}"""), O("""{"url":"https://c/rss","title":"C"}""")], feeds);
        Assert(changes.Count == 2 && changes[0] is ("https://c/rss", { }) && changes[1] is ("https://b/rss", null),
            "a new url is recorded, a removed one becomes a tombstone, a removed tombstone stays as it is: " + string.Join(",", changes.Select(c => c.Id)));
        Assert(FeedChanges([O("""{"url":"https://a/rss","title":"A"}""")], feeds) is [("https://a/rss", { }), ("https://b/rss", null)], "a feed's new title is recorded");
        Assert(string.Join(" ", FeedList(feeds).Select(f => f["url"]!.GetValue<string>())) == "https://a/rss https://b/rss", "FeedList ignores tombstones");
    }
}
