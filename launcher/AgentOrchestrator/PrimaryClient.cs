using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// The primary did not answer: no connection, no answer to a GET within PrimaryClient.Deadline, or tailscale serve's 502-504 (AO or
// its phone app is off there).
internal sealed class RemoteUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

// The desktop's client for the primary PC's phone web API (https://<primary>/api/..., through tailscale serve, which vouches for
// the owner). A primary that does not answer is a RemoteUnavailableException; one that refuses is its status: SendAsync and the
// (int, JsonObject) calls return it with the body ({error}), the others throw an HttpRequestException with it and that error.
internal sealed class PrimaryClient(Uri baseUri, HttpClient http)
{
    // A GET's answer must start within Deadline (/api/composer may wait 5 s for the shared image models); a POST waits as long as it
    // takes, since a POST given up on may still have run there (a send resent would run twice). Every call connects within 3 s.
    internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static readonly HttpClient Shared = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(3) }) { Timeout = Timeout.InfiniteTimeSpan };

    public static PrimaryClient For(string dnsName) => new(new Uri($"https://{dnsName}/"), Shared);
    public Uri BaseUri => baseUri; // Remote's web view opens the primary's web app here (MainWindow.RemoteWeb.cs)

    public Task<JsonObject> ConversationsAsync(CancellationToken ct = default) => Get("api/conversations", ct);
    public Task<JsonObject> ConversationAsync(string id, CancellationToken ct = default) => Get($"api/conversation/{Uri.EscapeDataString(id)}", ct);
    public Task<JsonObject> CommandsAsync(CancellationToken ct = default) => Get("api/commands", ct);
    public Task<JsonObject> ComposerAsync(string? id = null, CancellationToken ct = default) => Get("api/composer" + Query(("id", id)), ct);
    public Task<JsonObject> DirsAsync(string path, CancellationToken ct = default) => Get("api/fs/dirs" + Query(("path", path)), ct);
    // A code chat: its snapshot (part ""), or "files" (dir), "file" (path), "changes", "diff" (path, msg), "runlog".
    public Task<JsonObject> CodeAsync(string id, string part = "", IReadOnlyList<(string, string?)>? query = null, CancellationToken ct = default) =>
        Get($"api/code/{Uri.EscapeDataString(id)}{(part.Length > 0 ? "/" + part : "")}{Query([.. query ?? []])}", ct);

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
        using var response = await Send(request, null, ct);
        return Ok((response.Status, await Body(response.Message, ct)))["path"]!.ToString();
    }

    // An event stream with nothing on it (no event, no ping) for this long is the primary gone: 3x its 15 s ping. The smoke shortens it.
    internal static TimeSpan Silence { get; set; } = TimeSpan.FromSeconds(45);

    // The conversation's live events (hello first), as the phone gets them; the keepalive pings dropped. Ends when the primary
    // closes the stream; a dropped connection or a Silence without a frame is a RemoteUnavailableException. A cancel closes the
    // connection at once.
    public async IAsyncEnumerable<JsonObject> EventsAsync(string id, [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, $"api/conversation/{Uri.EscapeDataString(id)}/events"));
        using var response = await Send(request, Deadline, ct);
        if (response.Status != 200)
            Ok((response.Status, await Body(response.Message, ct)));
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct); // the caller's cancel, or the watchdog's
        using var close = idle.Token.Register(response.Dispose);
        using var reader = new StreamReader(await response.Message.Content.ReadAsStreamAsync(ct), Encoding.UTF8);
        while (true)
        {
            string? line;
            idle.CancelAfter(Silence); // pings count: any line restarts it
            try { line = await reader.ReadLineAsync(idle.Token); }
            catch (Exception x) when (x is IOException or HttpRequestException or OperationCanceledException or ObjectDisposedException)
            {
                ct.ThrowIfCancellationRequested();
                throw new RemoteUnavailableException(idle.IsCancellationRequested ? $"{baseUri.Host}: the event stream went silent" : $"{baseUri.Host}: the event stream dropped", x);
            }
            idle.CancelAfter(Timeout.InfiniteTimeSpan); // the caller's time with an event is not silence
            if (line is null)
                yield break;
            if (line.StartsWith("data: ") && Event(line[6..]) is { } e && e["e"]?.ToString() != "ping")
                yield return e;
        }
    }

    private static JsonObject? Event(string json)
    {
        try { return JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; } // a garbled frame is skipped; the stream goes on
    }

    private async Task<JsonObject> Get(string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, path));
        using var response = await Send(request, Deadline, ct);
        return Ok((response.Status, await Body(response.Message, ct)));
    }

    private async Task<(int, JsonObject)> Post(string path, JsonObject body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, path)) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        using var response = await Send(request, null, ct);
        return (response.Status, await Body(response.Message, ct));
    }

    private sealed record Answer(int Status, HttpResponseMessage Message) : IDisposable
    {
        public void Dispose() => Message.Dispose();
    }

    // The response by its headers, which must start within `deadline` if one is given (else, as with no connection, unavailable).
    private async Task<Answer> Send(HttpRequestMessage request, TimeSpan? deadline, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        if (deadline is { } d)
            limit.CancelAfter(d);
        try
        {
            var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if ((int)response.StatusCode is 502 or 503 or 504) // tailscale serve with nothing behind it: the primary is off, not refusing
            {
                response.Dispose();
                throw new RemoteUnavailableException($"{baseUri.Host} is not serving (HTTP {(int)response.StatusCode})");
            }
            return new((int)response.StatusCode, response);
        }
        catch (HttpRequestException x) { throw new RemoteUnavailableException($"{baseUri.Host} did not answer: {x.Message}", x); }
        catch (OperationCanceledException x) when (!ct.IsCancellationRequested) // our deadline, else the handler's connect timeout
        {
            throw new RemoteUnavailableException(limit.IsCancellationRequested ? $"{baseUri.Host} did not answer within {deadline?.TotalSeconds:0} s" : $"{baseUri.Host} did not connect", x);
        }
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
