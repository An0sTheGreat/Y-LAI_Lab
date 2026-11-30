using System.Text.Json;

namespace AgentOrchestrator;

// The Text to Speech page's message bridge (MainWindow.TtsPage.cs carries it over CoreWebView2.PostWebMessageAsJson and
// WebMessageReceived; it holds no UI). page → C#: { id, cmd, args }; the reply: { id, ok: true, result } or { id, ok: false,
// error } (a handler's exception gives its message; an unregistered cmd gives "unknown command <cmd>"); C# → page events:
// { event, data }.
internal sealed class TtsBridge(Action<string> post)
{
    private readonly Dictionary<string, Func<JsonElement, Task<object?>>> _handlers = new();

    public void Register(string cmd, Func<JsonElement, Task<object?>> handler) => _handlers[cmd] = handler;

    public void Push(string evt, object data) => post(JsonSerializer.Serialize(new { @event = evt, data }));

    // One message from the page, answered through post.
    public async Task Receive(string json)
    {
        JsonElement id = default;
        object reply;
        try
        {
            using var message = JsonDocument.Parse(json);
            var root = message.RootElement;
            id = root.GetProperty("id").Clone();
            var cmd = root.GetProperty("cmd").GetString() ?? "";
            var args = root.TryGetProperty("args", out var a) ? a.Clone() : default;
            reply = _handlers.TryGetValue(cmd, out var handler)
                ? new { id, ok = true, result = await handler(args) }
                : new { id, ok = false, error = "unknown command " + cmd };
        }
        catch (Exception e)
        {
            reply = new { id, ok = false, error = e.Message };
        }
        post(JsonSerializer.Serialize(reply));
    }
}
