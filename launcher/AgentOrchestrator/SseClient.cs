using System.IO;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// An events stream read off a raw socket, so the framing is checked as sent: chunked, one `data:` frame or keepalive per chunk.
internal sealed class SseClient : IDisposable
{
    private readonly System.Net.Sockets.TcpClient _tcp = new();
    private Stream _stream = Stream.Null;
    public string Head = "";
    public int KeepAlives;
    public static readonly TimeSpan Within = TimeSpan.FromSeconds(10); // every read's deadline: keepalives never extend it

    // `post`: a POST instead, whose Content-Length promises more than `post`, all it sends (WebApiSmoke: a body never read).
    public static async Task<SseClient> Open(int port, string path, string? login = "smoke@example.com", string? site = null, string? post = null)
    {
        var c = new SseClient();
        await c._tcp.ConnectAsync(System.Net.IPAddress.Loopback, port);
        c._stream = c._tcp.GetStream();
        var request = $"{(post is null ? "GET" : "POST")} {path} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n" + (login is null ? "" : $"Tailscale-User-Login: {login}\r\n") +
            (site is null ? "" : $"Sec-Fetch-Site: {site}\r\n") + (post is null ? "" : $"Content-Type: application/json\r\nContent-Length: {post.Length + 1000}\r\n") + "\r\n" + post;
        await c._stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes(request));
        using var deadline = new CancellationTokenSource(Within);
        for (string line; (line = await c.Line(deadline.Token)).Length > 0;)
            c.Head += line + "\r\n";
        return c;
    }

    private async Task<string> Line(CancellationToken deadline)
    {
        var bytes = new List<byte>();
        var one = new byte[1];
        while (await _stream.ReadAsync(one, deadline) == 1 && one[0] != '\n')
            bytes.Add(one[0]);
        return System.Text.Encoding.ASCII.GetString(bytes.ToArray()).TrimEnd('\r');
    }

    // The next event by the deadline (keepalives counted and skipped); throws when a chunk is not exactly one frame.
    public async Task<JsonNode> Next(CancellationToken deadline)
    {
        while (true)
        {
            var size = Convert.ToInt32(await Line(deadline), 16);
            var data = new byte[size + 2];
            await _stream.ReadExactlyAsync(data, deadline);
            var text = System.Text.Encoding.UTF8.GetString(data, 0, size);
            if (text == WebServer.PingFrame)
            {
                KeepAlives++;
                continue;
            }
            if (!text.StartsWith("data: ") || !text.EndsWith("\n\n") || text[..^2].Contains('\n'))
                throw new InvalidDataException($"not one frame: {text}");
            return JsonNode.Parse(text[6..^2])!;
        }
    }

    public void Dispose() => _tcp.Dispose();
}
