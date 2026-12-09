using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// The primary did not answer: no connection, or no answer within PrimaryClient.Deadline.
internal sealed class RemoteUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

// The desktop's client for the primary PC's phone web API (https://<primary>/api/..., through tailscale serve, which vouches for
// the owner). A primary that does not answer is a RemoteUnavailableException; one that refuses is its status: SendAsync and the
// (int, JsonObject) calls return it with the body ({error}), the others throw an HttpRequestException with it and that error.
internal sealed class PrimaryClient(Uri baseUri, HttpClient http)
{
    // Until the answer starts, as the /api/pcs probe; an upload's body and an event stream have none.
    internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(3);
    private static readonly HttpClient Shared = new(new SocketsHttpHandler { ConnectTimeout = Deadline }) { Timeout = Timeout.InfiniteTimeSpan };

    public static PrimaryClient For(string dnsName) => new(new Uri($"https://{dnsName}/"), Shared);

    public Task<JsonObject> ConversationsAsync(CancellationToken ct = default) => Get("api/conversations", ct);
    public Task<JsonObject> ConversationAsync(string id, CancellationToken ct = default) => Get($"api/conversation/{Uri.EscapeDataString(id)}", ct);
    public Task<JsonObject> CommandsAsync(CancellationToken ct = default) => Get("api/commands", ct);
    public Task<JsonObject> ComposerAsync(string? id = null, CancellationToken ct = default) => Get("api/composer" + Query(("id", id)), ct);
    public Task<JsonObject> DirsAsync(string path, CancellationToken ct = default) => Get("api/fs/dirs" + Query(("path", path)), ct);
    // A code chat: its snapshot (part ""), or "files" (dir), "file" (path), "changes", "diff" (path, msg), "runlog".
    public Task<JsonObject> CodeAsync(string id, string part = "", CancellationToken ct = default, params (string, string?)[] query) =>
        Get($"api/code/{Uri.EscapeDataString(id)}{(part.Length > 0 ? "/" + part : "")}{Query(query)}", ct);

    // id "" starts a new chat; uploadedFiles: UploadAsync's paths. 200 {id, queued, notice}, or the refusal's {error}.
    public Task<(int Status, JsonObject Body)> SendAsync(string id, string text, IReadOnlyList<string>? uploadedFiles = null, CancellationToken ct = default) =>
        Post("api/send", new JsonObject { ["id"] = id, ["text"] = text, ["attachments"] = new JsonArray([.. (uploadedFiles ?? []).Select(f => (JsonNode?)f)]) }, ct);
    public Task<(int Status, JsonObject Body)> CodeNewAsync(string folder, CancellationToken ct = default) => Post("api/code/new", new JsonObject { ["folder"] = folder }, ct);
    public Task<(int Status, JsonObject Body)> SetComposerAsync(JsonObject change, CancellationToken ct = default) => Post("api/composer", change, ct);
    public async Task StopAsync(string id, CancellationToken ct = default) => Ok(await Post("api/stop", new JsonObject { ["id"] = id }, ct));
    // {id, choice, nonce}: the answer to the state event's prompt
    public async Task AnswerAsync(JsonObject answer, CancellationToken ct = default) => Ok(await Post("api/answer", answer, ct));

    // The file copied into the primary's pasted\ folder; its path there, for SendAsync.
    public async Task<string> UploadAsync(string localPath, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, "api/upload")) { Content = new StreamContent(File.OpenRead(localPath)) };
        request.Headers.Add("X-File-Name", Uri.EscapeDataString(Path.GetFileName(localPath)));
        using var response = await Send(request, false, ct);
        return Ok((response.Status, await Body(response.Message, ct)))["path"]!.ToString();
    }

    // The conversation's live events (hello first), as the phone gets them; the keepalive pings dropped. Ends when the primary
    // closes the stream; a dropped connection is a RemoteUnavailableException.
    public async IAsyncEnumerable<JsonObject> EventsAsync(string id, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, $"api/conversation/{Uri.EscapeDataString(id)}/events"));
        using var response = await Send(request, true, ct);
        if (response.Status != 200)
            Ok((response.Status, await Body(response.Message, ct)));
        using var reader = new StreamReader(await response.Message.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
        while (true)
        {
            string? line;
            try { line = await reader.ReadLineAsync(ct); }
            catch (Exception x) when (x is IOException or HttpRequestException) { throw new RemoteUnavailableException($"{baseUri.Host}: the event stream dropped", x); }
            if (line is null)
                yield break;
            if (line.StartsWith("data: ") && JsonNode.Parse(line[6..]) is JsonObject e && e["e"]?.ToString() != "ping")
                yield return e;
        }
    }

    private async Task<JsonObject> Get(string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, path));
        using var response = await Send(request, true, ct);
        return Ok((response.Status, await Body(response.Message, ct)));
    }

    private async Task<(int, JsonObject)> Post(string path, JsonObject body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, path)) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        using var response = await Send(request, true, ct);
        return (response.Status, await Body(response.Message, ct));
    }

    private sealed record Answer(int Status, HttpResponseMessage Message) : IDisposable
    {
        public void Dispose() => Message.Dispose();
    }

    // The response by its headers; `deadline`: they must start within Deadline (else, as with no connection, unavailable).
    private async Task<Answer> Send(HttpRequestMessage request, bool deadline, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (deadline)
            limit.CancelAfter(Deadline);
        try
        {
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            return new((int)response.StatusCode, response);
        }
        catch (HttpRequestException x) { throw new RemoteUnavailableException($"{baseUri.Host} did not answer: {x.Message}", x); }
        catch (OperationCanceledException x) when (!ct.IsCancellationRequested) { throw new RemoteUnavailableException($"{baseUri.Host} did not answer within {Deadline.TotalSeconds:0} s", x); }
    }

    private async Task<JsonObject> Body(HttpResponseMessage response, CancellationToken ct)
    {
        try { return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct)) as JsonObject ?? []; }
        catch (JsonException) { return []; } // not the web API's JSON (a proxy's page): the status says it
        catch (Exception x) when (x is IOException or HttpRequestException) { throw new RemoteUnavailableException($"{baseUri.Host}: the answer dropped", x); }
    }

    private static JsonObject Ok((int Status, JsonObject Body) answer) => answer.Status is >= 200 and < 300 ? answer.Body
        : throw new HttpRequestException(answer.Body["error"]?.ToString() ?? $"HTTP {answer.Status}", null, (System.Net.HttpStatusCode)answer.Status);

    private static string Query(params (string Name, string? Value)[] pairs) =>
        pairs.Where(p => p.Value is not null).Select(p => $"{p.Name}={Uri.EscapeDataString(p.Value!)}").ToList() is { Count: > 0 } set ? "?" + string.Join("&", set) : "";
}
