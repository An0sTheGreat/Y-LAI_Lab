using System.Globalization;
using System.Text.Json;

namespace AgentOrchestrator;

// The phone's Memory page (the drawer's Memory, web/js/memory.js): the memory of the PC the phone talks to, through the same
// memory.py as the PC's Memory & Knowledge > Memory. A connected PC syncs with the primary (SyncMemoryAsync) before listing and
// after each change, and is read-only while the primary doesn't answer, as the PC's page. A change also redraws the PC's page.
public partial class MainWindow
{
    private static readonly string[] MemoryKinds = ["fact", "preference", "decision", "wording"];

    // GET /api/memory: the items newest first, whether chats use memory (enabled), whether changes are refused (and why), and the last sync's trouble.
    private async Task<(int, object)> WebMemory(string? note = null)
    {
        await SyncMemoryAsync();
        var (list, error) = await RunLearningAsync("memory.py", LauncherLogic.LearningFolder, "list");
        if (_learningPage == "mk")
            RenderMemoryPage(list, error, note);
        if (list is null && error is not null)
            return (500, new { error });
        var items = list is { ValueKind: JsonValueKind.Object } l && l.TryGetProperty("items", out var i) && i.ValueKind == JsonValueKind.Array
            ? i.EnumerateArray().Reverse().ToList() : [];
        var enabled = !(list is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.False);
        var readOnly = MemoryReadOnly;
        return (200, new { items, kinds = MemoryKinds, enabled, readOnly, why = readOnly ? MemoryOfflineWhy : null,
            note = note ?? (readOnly ? MemoryOfflineLine : null), error = error ?? _memoryNote });
    }

    // POST /api/memory {action: add (kind, text) | edit (id, text) | delete (id) | off (id) | on (id) | enabled (value: true|false)}:
    // the list again, as GET. enabled is this PC's own switch, so a read-only connected PC takes it too.
    private async Task<(int, object)> WebMemorySet(JsonElement body)
    {
        if (WebMemoryArgs(body) is not { } args)
            return (400, new { error = "Unknown action, or its kind, text, id or value is missing." });
        if (MemoryReadOnly && args[0] != "enabled")
            return (409, new { error = MemoryOfflineWhy });
        var (result, error) = await RunLearningAsync("memory.py", [LauncherLogic.LearningFolder, .. args]);
        if (error is not null)
            return (400, new { error });
        var copy = result is { ValueKind: JsonValueKind.Object } r && r.TryGetProperty("id", out var made) && made.ValueKind == JsonValueKind.Null;
        return await WebMemory(copy ? "Already remembered." : null);
    }

    // a POST body as memory.py's arguments after the folder; null when the action or what it needs is missing
    internal static string[]? WebMemoryArgs(JsonElement body)
    {
        var (action, text, kind) = (WebField(body, "action"), WebField(body, "text").Trim(), WebField(body, "kind"));
        var id = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("id", out var i) && i.TryGetInt64(out var n) ? n.ToString(CultureInfo.InvariantCulture) : null;
        var value = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("value", out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : (bool?)null;
        return action switch
        {
            "add" when MemoryKinds.Contains(kind) && text.Length > 0 => ["add", kind, text],
            "edit" when id is not null && text.Length > 0 => ["edit", id, text],
            "delete" or "off" or "on" when id is not null => [action, id],
            "enabled" when value is { } on => ["enabled", on ? "on" : "off"],
            _ => null,
        };
    }

    // --webapp-smoke: the real memory.py on the smoke's own data folder; adds, edits and deletes an item and refuses a bad kind.
    internal async Task<string?> WebMemorySmoke()
    {
        var root = _workflowRoot;
        _workflowRoot = LauncherLogic.FindWorkflowRoot();
        try
        {
            System.IO.Directory.CreateDirectory(LauncherLogic.LearningFolder);
            async Task<(int, JsonElement)> Call(string method, object? body = null)
            {
                var (status, result) = await WebApi(method, "/api/memory", new Dictionary<string, string>(), body is null ? [] : JsonSerializer.SerializeToUtf8Bytes(body), "application/json", null);
                return (status, JsonSerializer.SerializeToElement(result));
            }
            var text = "smoke memory " + Guid.NewGuid().ToString("N")[..8];
            JsonElement? Item(JsonElement j, string t) => j.TryGetProperty("items", out var items)
                ? items.EnumerateArray().Cast<JsonElement?>().FirstOrDefault(x => x!.Value.GetProperty("text").GetString() == t) : null;
            var (s, j) = await Call("POST", new { action = "add", kind = "fact", text });
            if (s != 200 || Item(j, text) is not { } added)
                return "add: " + s + " " + j;
            var id = added.GetProperty("id").GetInt64();
            (s, j) = await Call("POST", new { action = "edit", id, text = text + " edited" });
            if (s != 200 || Item(j, text + " edited") is null)
                return "edit: " + s + " " + j;
            (s, j) = await Call("GET");
            if (s != 200 || Item(j, text + " edited") is null || j.GetProperty("readOnly").GetBoolean() || !j.GetProperty("enabled").GetBoolean())
                return "GET: " + s + " " + j;
            (s, j) = await Call("POST", new { action = "delete", id });
            if (s != 200 || Item(j, text + " edited") is not null)
                return "delete: " + s + " " + j;
            (s, j) = await Call("POST", new { action = "add", kind = "nonsense", text });
            if (s != 400)
                return "a bad kind: " + s + " " + j;
            (s, j) = await Call("POST", new { action = "off" });
            if (s != 400)
                return "off without an id: " + s + " " + j;
            (s, j) = await Call("POST", new { action = "enabled", value = "yes" });
            if (s != 400)
                return "enabled without true or false: " + s + " " + j;
            return null;
        }
        finally { _workflowRoot = root; }
    }
}
