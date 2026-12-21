using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AgentOrchestrator;

// The tailnet phone app's server: http://127.0.0.1:<port>/ only, published on the tailnet by `tailscale serve`, which adds
// Tailscale-User-Login to every request it proxies. Every path, the page and its files included, needs that header naming
// the PC's own Tailscale user (`ownerLogin`); anything else gets 403. "/" and the embedded web\ files are the app;
// /api/* goes to `api` (MainWindow.WebApp.cs), which answers (status, JSON body).
internal sealed class WebServer
{
    public record Response(int Status, string Type, byte[] Body)
    {
        public IReadOnlyDictionary<string, string>? Headers { get; init; } // extra headers (exposed to the PC's other origins)
    }

    // What the API answers an events route with (it goes through every gate like any API answer): `Hello` first, then `Events`
    // until they end, the phone goes away, the server stops or `Life` is cancelled; `Life` is cancelled then (it ends the
    // subscription). `Allowed`, asked at each keepalive: false ends the stream (the web app lock, MainWindow.WebApi).
    public sealed record EventStream(string Hello, System.Threading.Channels.ChannelReader<string> Events, CancellationTokenSource Life)
        : Response(200, "text/event-stream; charset=utf-8", [])
    {
        public Func<bool>? Allowed { get; init; }
    }

    // A file on the PC (the explorer's download), streamed from disk whatever its size, as an attachment named `DownloadName`.
    // Ranged: played, not downloaded (a video): inline, with Accept-Ranges and the request's Range answered (206, or 416 past the end).
    public sealed record FileBody(string Path, string Type, string? DownloadName) : Response(200, Type, [])
    {
        public bool Ranged { get; init; }
    }

    // "bytes=a-b", "bytes=a-" or "bytes=-n" against a file of `size` bytes: the (first, last) it names, null for no range or one this
    // server ignores (several, malformed: the whole file), (-1, -1) when it starts past the end.
    internal static (long First, long Last)? ParseRange(string? header, long size)
    {
        if (header is null || !header.StartsWith("bytes=") || header.Contains(',') || header["bytes=".Length..].Split('-') is not [var a, var b])
            return null;
        long first, last;
        if (a.Length == 0 && long.TryParse(b, out var tail) && tail > 0)
            (first, last) = (Math.Max(0, size - tail), size - 1);
        else if (long.TryParse(a, out first) && first >= 0 && (b.Length == 0 ? (last = size - 1) >= 0 : long.TryParse(b, out last) && last >= first))
            last = Math.Min(last, size - 1);
        else
            return null;
        return first >= size ? (-1, -1) : (first, last);
    }

    // A zip of files and folders on the PC, written straight to the response: folders recursed, each entry relative to its path's
    // parent, hidden names (MainWindow.WebShown) and links inside a folder left out.
    public sealed record ZipBody(IReadOnlyList<string> Paths, string DownloadName) : Response(200, "application/zip", []);

    private const int CopyBuffer = 80 << 10;

    // `fileName`: the request's X-File-Name header (/api/upload's file, URL-encoded), null without one.
    public delegate Task<(int Status, object Body)> WebApi(string method, string path, IReadOnlyDictionary<string, string> query, byte[] body, string contentType, string? fileName);

    private const int MaxBody = 25 << 20;
    internal const int PictureBody = 5 << 20; // POST /api/profile/picture's own limit, so a bigger body is refused unread
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Func<string?> _owner;
    private readonly Func<IReadOnlyList<string>?> _origins;
    private readonly WebApi _api;
    private HttpListener? _listener;
    private readonly CancellationTokenSource _stopping = new(); // ends the open event streams

    internal TimeSpan KeepAlive { get; set; } = TimeSpan.FromSeconds(15); // an event stream's ping event (PingFrame), when nothing else was sent

    // --webapp-dev only (dev, never the app's own server): the login a request without Tailscale-User-Login is taken to have;
    // only this PC's connections reach Handle at all.
    internal string? DevLogin { get; init; }

    // `ownerLogin`: the PC's Tailscale login; `ownerOrigins`: https://<DnsName> of this PC and the owner's other PCs
    // (Tailscale.State.OwnerOrigins), which may call the API and whose pictures the page may show. Both are asked on every
    // request: null while Tailscale is not known.
    public WebServer(Func<string?> ownerLogin, Func<IReadOnlyList<string>?> ownerOrigins, WebApi api) =>
        (_owner, _origins, _api) = (ownerLogin, ownerOrigins, api);

    public int? Port { get; private set; }

    // The first free port from `port` (20 tries). False when none is.
    public bool Start(int port)
    {
        for (var p = port; p < port + 20 && p <= 65535; p++)
        {
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{p}/");
            try { listener.Start(); }
            catch (HttpListenerException)
            {
                listener.Close();
                continue;
            }
            (_listener, Port) = (listener, p);
            _ = Task.Run(() => Loop(listener));
            return true;
        }
        return false;
    }

    public void Stop()
    {
        _stopping.Cancel();
        _listener?.Close();
        (_listener, Port) = (null, null);
    }

    private async Task Loop(HttpListener listener)
    {
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = Serve(context);
        }
    }

    private async Task Serve(HttpListenerContext context)
    {
        var (request, response) = (context.Request, context.Response);
        var (streaming, aborted) = (false, false);
        try
        {
            var path = request.Url?.AbsolutePath ?? "/";
            var origins = _origins() ?? [];
            response.Headers["Content-Security-Policy"] = Csp(origins);
            response.Headers["X-Frame-Options"] = "DENY";
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["Referrer-Policy"] = "no-referrer"; // the lock's token travels in URLs (?ft=)
            if (path == "/api/file" && request.QueryString["v"] is not null)
                response.Headers["Cache-Control"] = "private, max-age=31536000, immutable"; // v is the picture's write time: a changed picture is a new URL
            else if (path.StartsWith("/api/"))
                response.Headers["Cache-Control"] = "no-store";
            else if (path == "/sw.js")
                response.Headers["Cache-Control"] = "no-cache"; // the browser revalidates the service worker on every load, so updates reach phones
            if (AllowedOrigin(request.Headers["Origin"], origins) is { } origin)
            {
                response.Headers["Access-Control-Allow-Origin"] = origin;
                response.Headers["Vary"] = "Origin";
                if (request.HttpMethod == "OPTIONS")
                {
                    response.Headers["Access-Control-Allow-Methods"] = "GET, POST, PUT, DELETE";
                    response.Headers["Access-Control-Allow-Headers"] = AllowHeaders;
                    response.Headers["Access-Control-Max-Age"] = "600";
                }
            }
            // http.sys routes on the Host header, so a LAN device naming 127.0.0.1 could reach the port and forge the
            // header: only this PC's connections (tailscaled's Serve proxy) count.
            if (!IPAddress.IsLoopback(request.RemoteEndPoint.Address))
            {
                response.StatusCode = 403;
                return;
            }
            var query = request.QueryString.AllKeys.OfType<string>().ToDictionary(k => k, k => request.QueryString[k] ?? "");
            // identity first: a non-owner's body is never read (Handle answers it 403 without one)
            var login = request.Headers["Tailscale-User-Login"] ?? DevLogin;
            var body = path.StartsWith("/api/") && IsOwner(login, _owner()) ? await ReadBody(request, path == "/api/profile/picture" ? PictureBody : MaxBody) : [];
            var r = await Handle(request.HttpMethod, path, login, query, body, request.ContentType ?? "",
                request.Headers["Origin"], request.Headers["Sec-Fetch-Site"], request.Headers["Host"], request.Headers["X-File-Name"], request.Headers["Accept"]);
            if (r is EventStream stream)
            {
                using (stream.Life)
                using (var ends = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token, stream.Life.Token))
                    try { await StreamEvents(response, stream, KeepAlive, ends.Token); }
                    finally { stream.Life.Cancel(); } // ends the subscription
                return;
            }
            if (((r as FileBody)?.DownloadName ?? (r as ZipBody)?.DownloadName) is { } download)
                r = r with { Headers = new Dictionary<string, string> { ["Content-Disposition"] = Attachment(download) } };
            FileStream? source = null;
            if (r is FileBody file)
                try { source = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, CopyBuffer, useAsync: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { r = Json(403, new { error = e.Message }); }
            await using var opened = source;
            response.StatusCode = r.Status;
            response.ContentType = r.Type;
            long start = 0, length = source?.Length ?? 0;
            if (source is not null && r is FileBody { Ranged: true })
            {
                response.Headers["Accept-Ranges"] = "bytes";
                if (ParseRange(request.Headers["Range"], source.Length) is var (first, last))
                    if (first < 0)
                    {
                        (response.StatusCode, source) = (416, null); // the empty body below
                        response.Headers["Content-Range"] = $"bytes */{length}";
                    }
                    else
                    {
                        (response.StatusCode, start, length) = (206, first, last - first + 1);
                        response.Headers["Content-Range"] = $"bytes {first}-{last}/{source.Length}";
                        source.Position = start;
                    }
            }
            foreach (var (name, value) in r.Headers ?? new Dictionary<string, string>())
                response.Headers[name] = value;
            if (r.Headers is { Count: > 0 } && response.Headers["Access-Control-Allow-Origin"] is not null)
                response.Headers["Access-Control-Expose-Headers"] = string.Join(", ", r.Headers.Keys);
            if (source is not null)
            {
                // exactly the length announced: a file that grows meanwhile is cut there, one that shrinks fails the download
                var left = response.ContentLength64 = length;
                var buffer = new byte[CopyBuffer];
                streaming = true;
                for (int read; left > 0; left -= read)
                {
                    if ((read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)))) == 0)
                        throw new EndOfStreamException();
                    await response.OutputStream.WriteAsync(buffer.AsMemory(0, read));
                }
            }
            else if (r is ZipBody zip)
            {
                response.SendChunked = true;
                streaming = true;
                await Task.Run(() => WriteZip(zip.Paths, response.OutputStream));
            }
            else
            {
                response.ContentLength64 = r.Body.Length;
                await response.OutputStream.WriteAsync(r.Body);
            }
        }
        catch (Exception) // the phone went away, or the server stopped: nothing to answer
        {
            // or a file failed partway: a reset, so the phone sees a failed download and not a short file or a zip without it
            if (streaming)
                try { response.Abort(); aborted = true; } catch (Exception) { }
        }
        finally
        {
            if (!aborted)
                try { response.Close(); } catch (Exception) { }
        }
    }

    // Server-Sent Events: the hello, then each event as it comes, one write and flush per frame (with chunked encoding, one
    // chunk each), and a ping event after `keepAlive` without one; until the events end, the phone goes away (a write fails),
    // `ct` is cancelled or, at a ping, the stream is no longer `Allowed`.
    private static async Task StreamEvents(HttpListenerResponse response, EventStream stream, TimeSpan keepAlive, CancellationToken ct)
    {
        response.StatusCode = 200;
        response.ContentType = stream.Type;
        response.SendChunked = true;
        async Task Send(byte[] frame)
        {
            await response.OutputStream.WriteAsync(frame, ct);
            await response.OutputStream.FlushAsync(ct);
        }
        await Send(SseFrame(stream.Hello));
        while (true)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
            wait.CancelAfter(keepAlive);
            try
            {
                if (!await stream.Events.WaitToReadAsync(wait.Token))
                    return;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                if (stream.Allowed?.Invoke() == false)
                    return;
                await Send(KeepAliveFrame);
                continue;
            }
            while (stream.Events.TryRead(out var json))
                await Send(SseFrame(json));
        }
    }

    internal static string Attachment(string name) => "attachment; filename*=UTF-8''" + Uri.EscapeDataString(name);

    // ZipBody's zip, entry by entry: ZipArchive writes to a stream it cannot seek (data descriptors), so nothing is buffered whole.
    // A file that cannot be read, or a folder that cannot be listed, is left out.
    private static void WriteZip(IReadOnlyList<string> paths, Stream output)
    {
        using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var listing = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
        foreach (var path in paths)
        {
            var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) ?? path;
            var pending = new Stack<FileSystemInfo>([Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path)]);
            while (pending.TryPop(out var item))
            {
                var name = Path.GetRelativePath(parent, item.FullName).Replace(Path.DirectorySeparatorChar, '/');
                if (item is DirectoryInfo dir)
                {
                    archive.CreateEntry(name.TrimEnd('/') + "/");
                    // a link could lead anywhere WebPcPath refuses (System32, a network path), or loop; System32 itself is refused by name
                    foreach (var child in dir.EnumerateFileSystemInfos("*", listing).Where(c => c.LinkTarget is null && MainWindow.WebShown(c) && MainWindow.WebPcPath(c.FullName) is not null))
                        pending.Push(child);
                    continue;
                }
                FileStream source;
                try { source = new FileStream(item.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, CopyBuffer); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                using (source)
                using (var entry = archive.CreateEntry(name, CompressionLevel.Fastest).Open())
                    source.CopyTo(entry, CopyBuffer);
            }
        }
    }

    internal const string PingFrame = "data: {\"e\":\"ping\"}\n\n"; // an event, not a comment: EventSource hides comments, and the phone's watchdog counts what it sees
    private static readonly byte[] KeepAliveFrame = Encoding.UTF8.GetBytes(PingFrame);

    // The request's body; null when it is over `max`.
    private static async Task<byte[]?> ReadBody(HttpListenerRequest request, int max = MaxBody)
    {
        if (request.ContentLength64 > max)
            return null;
        using var buffer = new MemoryStream();
        var chunk = new byte[65536];
        int read;
        while ((read = await request.InputStream.ReadAsync(chunk)) > 0)
        {
            if (buffer.Length + read > max)
                return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    // `login`: the request's Tailscale-User-Login; `body`: null when it was over the limit.
    // `origin`, `fetchSite`, `host`, `accept`: the request's Origin, Sec-Fetch-Site, Host and Accept headers.
    public async Task<Response> Handle(string method, string path, string? login, IReadOnlyDictionary<string, string> query, byte[]? body, string contentType,
        string? origin = null, string? fetchSite = null, string? host = null, string? fileName = null, string? accept = null)
    {
        // A browser opening the page while signed out of Tailscale (or as someone else) gets signedout.html's instructions
        // with the 403: a static page, no data; anything else gets the plain 403, whose SignedOut tells the page to reload (and so
        // get signedout.html), which no other 403 says.
        if (!IsOwner(login, _owner()))
            return method == "GET" && path == "/" && accept?.Contains("text/html", StringComparison.OrdinalIgnoreCase) == true
                ? Embedded(403, Asset("/signedout.html")!.Value) : Json(403, new { error = "SignedOut" });
        if (method == "OPTIONS")
            return new Response(204, "text/plain", []);
        if (path.StartsWith("/api/"))
        {
            // Serve adds the owner's login to whatever the owner's device sends, so a page on another site could call the
            // API as the owner (CSRF): only this page and the user's other PCs may; tools that send no Origin still can.
            // --webapp-dev's page is plain http on 127.0.0.1, so there (only) its own http origin is this page too.
            var known = origin is not null && (string.Equals(origin, "https://" + host, StringComparison.OrdinalIgnoreCase) || AllowedOrigin(origin, _origins() ?? []) is not null ||
                DevLogin is not null && string.Equals(origin, "http://" + host, StringComparison.OrdinalIgnoreCase));
            if (!known && (fetchSite == "cross-site" || origin is not null && method is not ("GET" or "HEAD")))
                return Json(403, new { error = "Cross-site request refused" });
            if (body is null)
                return Json(413, new { error = path == "/api/upload" ? "The file is over 25 MB" : path == "/api/profile/picture" ? "The picture is over 5 MB" : "Too large (25 MB at most)" });
            try
            {
                var (status, result) = await _api(method, path, query, body, contentType, fileName);
                return result as Response ?? Json(status, result); // a Response is sent as it is (/api/file's bytes)
            }
            catch (Exception e) { return Json(500, new { error = e.Message }); }
        }
        if (Asset(path) is not var (resource, type))
            return Json(404, new { error = "Not found" });
        if (method != "GET")
            return Json(405, new { error = "Method not allowed" });
        return Embedded(200, (resource, type));
    }

    private static Response Embedded(int status, (string Resource, string Type) asset)
    {
        using var stream = typeof(WebServer).Assembly.GetManifestResourceStream(asset.Resource)!;
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return new Response(status, asset.Type, copy.ToArray());
    }

    private static Response Json(int status, object body) => new(status, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(body, JsonOptions));

    public static bool IsOwner(string? headerLogin, string? owner) =>
        !string.IsNullOrEmpty(headerLogin) && !string.IsNullOrEmpty(owner) && string.Equals(headerLogin, owner, StringComparison.OrdinalIgnoreCase);

    // `origin` when it is one of the owner's PCs (`origins`: https://<DnsName>, the default port), else null: another
    // account's device or a shared-in node on the same tailnet is a foreign site like any other.
    public static string? AllowedOrigin(string? origin, IReadOnlyList<string> origins) =>
        origin is not null && origins.Contains(origin, StringComparer.OrdinalIgnoreCase) ? origin : null;

    // The page may call (connect-src) and show pictures from (img-src: another PC's /api/file) the owner's PCs, no other site;
    // blob: is the page's own object URLs (the browser pane's screenshot is fetched, then shown as one). 'self' never covers blob:.
    // media-src: read-aloud plays each clip as a blob: URL and unlocks the player with a data: one. Scripts stay 'self' only
    // (the dictation worklet is a file, web/js/dictate-worklet.js). style-src-elem 'unsafe-inline': xterm.js (the wide terminal)
    // draws its colours and cell sizes through <style> elements it writes.
    internal static string Csp(IReadOnlyList<string> origins)
    {
        var sources = string.Join(' ', origins.Prepend("'self'"));
        return "default-src 'self'; style-src-attr 'unsafe-inline'; style-src-elem 'self' 'unsafe-inline'" + (origins.Count == 0 ? "" : $"; connect-src {sources}") + $"; img-src {sources} blob:; media-src 'self' blob: data:";
    }

    // The embedded file for a request path ("/" is index.html) and its content type; null for anything not embedded.
    public static (string Resource, string Type)? Asset(string path)
    {
        if (!path.StartsWith('/') || path.Contains("..") || path.Contains('\\'))
            return null;
        // the desktop terminal panel's xterm.js, served as is for the web app's wide terminal (tools.js loads it on first show)
        var resource = path is "/vendor/xterm.js" or "/vendor/xterm.css" or "/vendor/addon-fit.js" ? path[8..] : "web" + (path == "/" ? "/index.html" : path);
        return typeof(WebServer).Assembly.GetManifestResourceInfo(resource) is null ? null : (resource, ContentType(resource));
    }

    internal static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".ttf" => "font/ttf",
        ".woff2" => "font/woff2",
        ".webmanifest" => "application/manifest+json",
        ".png" => "image/png",
        ".json" => "application/json",
        _ => "application/octet-stream",
    };

    // The app shell's identity: the first 12 hex digits of a SHA-256 over every embedded web/ file's name and bytes (in name
    // order). /api/hello sends it as `shell`; main.js registers sw.js?v=<shell>, whose cache is named by it, so every publish
    // that changes a web/ file installs a new worker and cache (the csproj Version does not change with a publish).
    internal static string ShellHash(IEnumerable<(string Name, byte[] Bytes)> files)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (name, bytes) in files.OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            sha.AppendData(Encoding.UTF8.GetBytes($"{name}\n{bytes.Length}\n"));
            sha.AppendData(bytes);
        }
        return Convert.ToHexString(sha.GetHashAndReset())[..12].ToLowerInvariant();
    }

    public static readonly string Shell = ShellHash(typeof(WebServer).Assembly.GetManifestResourceNames()
        .Where(n => n.StartsWith("web/", StringComparison.Ordinal)).Select(n => (n, Embedded(200, (n, "")).Body)));

    // The request headers another of the owner's PCs' pages may send: the upload's file name rides in X-File-Name.
    internal const string AllowHeaders = "Content-Type, X-File-Name";

    public static byte[] SseFrame(string json) => Encoding.UTF8.GetBytes($"data: {json}\n\n");
    // --self-test: the identity gate, the owner's PCs' origins, the CSP, asset lookup, routing and the SSE frame.
    internal static void SelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException($"Web server self-test: {what}");
        }
        Check(IsOwner("me@x.com", "ME@x.com") && !IsOwner(null, "me@x.com") && !IsOwner("me@x.com", null) && !IsOwner("a@x.com", "b@x.com") &&
            !IsOwner("", ""), "owner check");
        string[] mine = ["https://pc.tail1234.ts.net", "https://laptop.tail1234.ts.net"]; // this PC and the owner's laptop
        Check(AllowedOrigin("https://laptop.tail1234.ts.net", mine) == "https://laptop.tail1234.ts.net" &&
            AllowedOrigin("https://theirs.tail1234.ts.net", mine) is null && // another account's device (or a shared-in node) on the tailnet
            AllowedOrigin("http://laptop.tail1234.ts.net", mine) is null && AllowedOrigin("https://evil.com", mine) is null &&
            AllowedOrigin("https://laptop.tail1234.ts.net.evil.com", mine) is null && AllowedOrigin("https://a.laptop.tail1234.ts.net", mine) is null &&
            AllowedOrigin("https://laptop.tail1234.ts.net:8443", mine) is null && AllowedOrigin("https://laptop.tail1234.ts.net", []) is null &&
            AllowedOrigin(null, mine) is null, "the owner's PCs' origins only");
        const string sources = "'self' https://pc.tail1234.ts.net https://laptop.tail1234.ts.net";
        Check(Csp(mine).Contains("default-src 'self'") && Csp(mine).Contains("; connect-src " + sources + ";") && Csp(mine).Contains("; img-src " + sources + " blob:;") &&
            !Csp(mine).Contains('*') && Csp(mine).Contains("style-src-attr 'unsafe-inline'") && Csp([]).Contains("style-src-attr 'unsafe-inline'") &&
            !Csp([]).Contains("connect-src") && Csp([]).Contains("; img-src 'self' blob:;") && Csp(mine).EndsWith("; media-src 'self' blob: data:") &&
            Csp([]).EndsWith("; media-src 'self' blob: data:") && !Csp(mine).Contains("script-src") && Asset("/js/dictate-worklet.js") is (_, var worklet) &&
            worklet.StartsWith("text/javascript"), "content security policy: " + Csp(mine));
        Check(Asset("/") is ("web/index.html", var html) && html.StartsWith("text/html") && Asset("/styles.css") is (_, var css) && css.StartsWith("text/css") &&
            Asset("/assets/fonts/Geist-Variable.woff2") is (_, "font/woff2") && Asset("/manifest.webmanifest") is (_, "application/manifest+json") &&
            Asset("/icons/icon-192.png") is (_, "image/png") && ContentType("x.json") == "application/json" &&
            Asset("/sw.js") is (_, var sw) && sw.StartsWith("text/javascript") && Asset("/vendor/xterm.js") is ("xterm.js", var xjs) && xjs.StartsWith("text/javascript") &&
            Asset("/vendor/xterm.css") is ("xterm.css", var xcss) && xcss.StartsWith("text/css") && Asset("/vendor/addon-fit.js") is ("addon-fit.js", _) &&
            Asset("/vendor/AgentOrchestrator.g.resources") is null && Csp([]).Contains("style-src-elem 'self' 'unsafe-inline'"), "assets");
        Check(AllowHeaders.Split(", ").Order().SequenceEqual(["Content-Type", "X-File-Name"]), "preflight headers: " + AllowHeaders);
        (string, byte[])[] files = [("web/a.js", [1, 2]), ("web/b.css", [3])], edited = [("web/a.js", [1, 2]), ("web/b.css", [4])];
        Check(ShellHash(files) == ShellHash(files.Reverse()) && ShellHash(files) != ShellHash(edited) &&
            ShellHash([("web/a", [1])]) != ShellHash([("web/a\u0001", [])]) && ShellHash(files).Length == 12 &&
            Shell.Length == 12 && Shell != typeof(WebServer).Assembly.GetName().Version?.ToString(3), "shell hash: " + Shell);
        Check(Asset("/../settings.json") is null && Asset("/web/index.html") is null && Asset("/x\\y") is null && Asset("/missing.js") is null &&
            Asset("") is null, "refused assets");
        Check(SseFrame("{\"e\":\"delta\"}").SequenceEqual(Encoding.UTF8.GetBytes("data: {\"e\":\"delta\"}\n\n")), "SSE frame");

        var server = new WebServer(() => "me@x.com", () => mine, (method, path, query, body, type, _) =>
            Task.FromResult((200, (object)new { method, path, q = query.GetValueOrDefault("q"), length = body.Length, type })));
        Response Call(string method, string path, string? login = "Me@x.com", byte[]? body = null, string? origin = null, string? site = null) =>
            server.Handle(method, path, login, new Dictionary<string, string> { ["q"] = "1" }, body ?? [], "application/json", origin, site, "pc.tail1234.ts.net")
                .GetAwaiter().GetResult();
        Check(Call("POST", "/api/send", origin: "https://evil.com", site: "cross-site").Status == 403 && Call("POST", "/api/send", origin: "https://evil.com").Status == 403 &&
            Call("DELETE", "/api/x", origin: "https://evil.com").Status == 403 && Call("GET", "/api/x", origin: "https://evil.com", site: "cross-site").Status == 403 &&
            Call("GET", "/api/x", site: "cross-site").Status == 403 && Call("POST", "/api/send", origin: "https://theirs.tail1234.ts.net", site: "same-site").Status == 403,
            "cross-site API calls (another account's device on the tailnet too): 403");
        Check(Call("POST", "/api/send", origin: "https://pc.tail1234.ts.net", site: "same-origin").Status == 200 &&
            Call("POST", "/api/send", origin: "https://laptop.tail1234.ts.net", site: "same-site").Status == 200 && Call("POST", "/api/send").Status == 200,
            "same origin, another tailnet PC and no Origin reach the API");
        var noSuffix = new WebServer(() => "me@x.com", () => null, (_, _, _, _, _, _) => Task.FromResult((200, (object)new { })));
        Check(noSuffix.Handle("POST", "/api/x", "me@x.com", new Dictionary<string, string>(), [], "", "https://PC.tail1234.ts.net", "same-origin", "pc.tail1234.ts.net")
            .GetAwaiter().GetResult().Status == 200, "same origin by the Host header, the owner's PCs unknown");
        Check(Call("GET", "/", null).Status == 403 && Call("GET", "/", "other@x.com").Status == 403 && Call("GET", "/api/conversations", null).Status == 403 &&
            Call("OPTIONS", "/api/hello", null).Status == 403 && Call("GET", "/missing.js", null).Status == 403, "no owner header: 403 everywhere");
        const string browser = "text/html,application/xhtml+xml,*/*;q=0.8";
        Response Page(string path, string? login) => server.Handle("GET", path, login, new Dictionary<string, string>(), [], "", accept: browser).GetAwaiter().GetResult();
        foreach (var login in new[] { null, "other@x.com" })
            Check(Page("/", login) is { Status: 403 } signedOut && signedOut.Type.StartsWith("text/html") &&
                Encoding.UTF8.GetString(signedOut.Body).Contains("<title>Signed out · Y-LAI Lab</title>") &&
                Page("/api/hello", login) is { Status: 403 } refused && refused.Type.StartsWith("application/json") && Page("/styles.css", login).Type.StartsWith("application/json"),
                "signed out: the page GET gets signedout.html with its 403, anything else the plain 403");
        // The page reloads (to get signedout.html) on this body only, so the other 403s must not send it.
        Check(Encoding.UTF8.GetString(Call("GET", "/api/hello", null).Body) == """{"error":"SignedOut"}""" &&
            !Encoding.UTF8.GetString(Call("POST", "/api/send", origin: "https://evil.com").Body).Contains("SignedOut"), "signed out: the API's 403 says SignedOut, a refused origin does not");
        // --webapp-dev's page is http://127.0.0.1:<port>: its own origin reaches the API there, never on the app's server.
        var dev = new WebServer(() => "me@x.com", () => null, (_, _, _, _, _, _) => Task.FromResult((200, (object)new { }))) { DevLogin = "me@x.com" };
        Response Local(WebServer s, string origin) => s.Handle("POST", "/api/x", "me@x.com", new Dictionary<string, string>(), [], "", origin, "same-origin", "127.0.0.1:48741")
            .GetAwaiter().GetResult();
        Check(Local(dev, "http://127.0.0.1:48741").Status == 200 && Local(dev, "http://127.0.0.1:9999").Status == 403 && Local(dev, "http://evil.com").Status == 403 &&
            Local(noSuffix, "http://127.0.0.1:48741").Status == 403, "the dev page's own http origin reaches the API under --webapp-dev only");
        Check(Call("GET", "/") is { Status: 200 } page && page.Type.StartsWith("text/html") && page.Body.Length > 1000, "the page");
        var api = Call("POST", "/api/send", body: [1, 2, 3]);
        Check(api.Status == 200 && api.Type.StartsWith("application/json") &&
            Encoding.UTF8.GetString(api.Body) == """{"method":"POST","path":"/api/send","q":"1","length":3,"type":"application/json"}""", "the API: " + Encoding.UTF8.GetString(api.Body));
        Check(server.Handle("POST", "/api/send", "me@x.com", new Dictionary<string, string>(), null, "").GetAwaiter().GetResult().Status == 413, "too large: 413");
        Check(Call("OPTIONS", "/api/hello").Status == 204 && Call("GET", "/missing.js").Status == 404 && Call("POST", "/").Status == 405, "routing");
        var failing = new WebServer(() => "me@x.com", () => null, (_, _, _, _, _, _) => throw new InvalidOperationException("boom"));
        Check(failing.Handle("GET", "/api/x", "me@x.com", new Dictionary<string, string>(), [], "").GetAwaiter().GetResult() is { Status: 500 } boom &&
            Encoding.UTF8.GetString(boom.Body).Contains("boom"), "an API exception: 500");
    }
}
