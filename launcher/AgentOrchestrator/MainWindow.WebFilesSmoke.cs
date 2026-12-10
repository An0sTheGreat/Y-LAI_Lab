using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AgentOrchestrator;

public partial class MainWindow
{
    // The web app lock over the running server (WebAppSmoke, while on): off, routes answer without a token; no secret, unlock and
    // the switch are refused; wrong and right passwords, PINs refused and taken; on, every route but the sign-in ones is 401 Locked
    // without the token (an SSE stream among them) and answers with it, a PIN's too; the last secret can't go while on; a token from
    // before a change dies, and so does a stream open across one (the lock turning on too), or across the switch moving without a
    // change, at its keepalive; Full access off is still 403. Leaves the lock off, no password or PIN, and Full access as it found it.
    private async Task<bool> LockSmoke(int port)
    {
        static bool Fail(string what) { Console.Error.WriteLine($"webapp-smoke: lock: {what}"); return false; }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        Task<WebSmokeReply> Send(string path, object? json = null) => FilesSmokeSend(http, port, path, json);
        static string? Error(WebSmokeReply r) => r.Body?["error"]?.ToString();
        static string Ft(string path, string token) => path + (path.Contains('?') ? '&' : '?') + "ft=" + Uri.EscapeDataString(token);
        // an events stream that answered 200 and sent its hello, or null
        async Task<SseClient?> Opened(string path)
        {
            var s = await SseClient.Open(port, path);
            using var hello = new CancellationTokenSource(SseClient.Within);
            try
            {
                if (s.Head.StartsWith("HTTP/1.1 200") && (await s.Next(hello.Token))["e"]?.ToString() == "hello")
                    return s;
            }
            catch (Exception) { }
            s.Dispose();
            return null;
        }
        // true once the stream ends (its last chunk, or the connection gone) within 3 s: before any keepalive but a shortened one
        static async Task<bool> Ends(SseClient s)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await s.Next(deadline.Token); return false; } // an event: still open
            catch (OperationCanceledException) { return false; }
            catch (Exception) { return true; } // the last chunk is not a frame, or nothing more to read
        }
        var temp = Uri.EscapeDataString(Path.GetTempPath().TrimEnd('\\'));
        string[] gets = ["/api/conversations", "/api/files/list?dir=" + temp, "/api/terminal", "/api/fs/dirs?path=" + temp, "/api/pc/files?dir=" + temp];
        var codeNew = new { folder = "not\\full" }; // 400 once past the gate: no conversation is made
        var fullAccess = _settings.FullAccess;
        string? chat = null;
        try
        {
            _settings.FullAccess = true;
            SetWebLock(false);
            SetPin(null);
            SetFilePassword(null);
            if (await Send("/api/lock/state") is not { Status: 200, Body: { } state } || state["locked"]?.GetValue<bool>() != false || state["passwordSet"]?.GetValue<bool>() != false ||
                state["pin"]?.GetValue<bool>() != false || state["password"]?.GetValue<bool>() != false || state["name"]?.ToString() != ProfileName || state["pcName"]?.ToString() != Environment.MachineName)
                return Fail($"state with no secret: {(await Send("/api/lock/state")).Body}");
            foreach (var path in gets)
                if ((await Send(path)).Status != 200)
                    return Fail($"{path} with the lock off is {(await Send(path)).Status}, not 200");
            if (await Send("/api/unlock", new { password = "x" }) is not { Status: 409 } none || Error(none) != "NoPassword")
                return Fail("unlock with no secret set is not 409 NoPassword");
            FullAccessToggle.IsChecked = true;
            if (await Send("/api/settings", new { key = "fullAccess", value = false }) is not { Status: 403 } bare || !_settings.FullAccess)
                return Fail("Full access changed from the web app with the sign-in off");
            if (SetWebLock(true) || _settings.WebLock || AppSettings.Load().WebLock || WebLockToggle.IsChecked == true)
                return Fail("the lock turned on with no password or PIN");

            if (!SetFilePassword("right horse") || FilePasswordButton.Content as string != "Change…")
                return Fail("setting the password through Settings");
            if (await Send("/api/unlock", new { password = "wrong horse" }) is not { Status: 401 } wrong || Error(wrong) != "WrongPassword"
                || !_log.ToString().Contains("Web app: wrong password or PIN (1 in a row)"))
                return Fail("a wrong password is not 401 WrongPassword, logged");
            if (SetPin("123") || SetPin("12345a") || _settings.PinHash is not null)
                return Fail("a PIN of 3 digits or with a letter was taken");
            if (!SetPin("2468") || PinButton.Content as string != "Change…" || PinRemoveButton.Visibility != System.Windows.Visibility.Visible || await Send("/api/lock/state") is not { Body: { } both } || both["pin"]?.GetValue<bool>() != true || both["password"]?.GetValue<bool>() != true ||
                both["passwordSet"]?.GetValue<bool>() != true || both["locked"]?.GetValue<bool>() != false)
                return Fail($"state with a password and a PIN: {(await Send("/api/lock/state")).Body}");
            if (!SetWebLock(true) || !AppSettings.Load().WebLock || WebLockToggle.IsChecked != true)
                return Fail("the lock did not turn on with a password set, in Settings too");

            if (_store.Create("", "chat") is not { } conv)
                return Fail("no chat for the stream");
            _store.Save(conv);
            chat = conv.Id;
            var events = $"/api/conversation/{chat}/events";
            foreach (var path in gets)
                if (await Send(path) is not { Status: 401 } locked || Error(locked) != "Locked" || (await Send(Ft(path, "made-up"))).Status != 401)
                    return Fail($"{path} with the lock on, without a token or with a made-up one, is not 401 Locked");
            if (await Send("/api/code/new", codeNew) is not { Status: 401 } lockedNew || Error(lockedNew) != "Locked")
                return Fail("code/new with the lock on, without a token, is not 401 Locked");
            using (var stream = await SseClient.Open(port, events))
                if (!stream.Head.StartsWith("HTTP/1.1 401"))
                    return Fail($"the events stream without a token: {stream.Head.Split('\r')[0]}");
            if ((await Send("/api/hello")).Status != 200 || await Send("/api/lock/state") is not { Status: 200, Body: { } onState } || onState["locked"]?.GetValue<bool>() != true ||
                (await Send("/api/profile/picture")).Status == 401)
                return Fail("hello, lock/state or profile/picture is not open with the lock on");

            if (await Send("/api/unlock", new { password = "right horse" }) is not { Status: 200, Body: { } unlocked } || unlocked["token"]?.ToString() is not { Length: 43 } token)
                return Fail("the right password gives no token");
            foreach (var path in gets)
                if ((await Send(Ft(path, token))).Status != 200)
                    return Fail($"{path} with the token is {(await Send(Ft(path, token))).Status}, not 200");
            if (await Send(Ft("/api/code/new", token), codeNew) is not { Status: 400 })
                return Fail("code/new with the token is not past the gate (400)");
            if ((await Send(Ft("/api/lock/state", token))).Body?["signedIn"]?.GetValue<bool>() != true || (await Send("/api/lock/state")).Body?["signedIn"]?.GetValue<bool>() != false)
                return Fail("lock/state's signedIn is not true with the token and false without it");
            if (await Send(Ft("/api/settings", token), new { key = "fullAccess", value = false }) is not { Status: 200 } || _settings.FullAccess)
                return Fail("Full access not changed from the web app behind the sign-in");
            FullAccessToggle.IsChecked = _settings.FullAccess = true; // the file routes below need it
            using (var stream = await SseClient.Open(port, Ft(events, token)))
                if (!stream.Head.StartsWith("HTTP/1.1 200"))
                    return Fail($"the events stream with the token: {stream.Head.Split('\r')[0]}");
            if (await Send("/api/unlock", new { password = "2468" }) is not { Status: 200, Body: { } byPin } || byPin["token"]?.ToString() is not { Length: 43 } pinToken ||
                (await Send(Ft("/api/conversations", pinToken))).Status != 200)
                return Fail("the PIN gives no token that opens the web app");

            using (var live = await Opened(Ft(events, token)))
            {
                if (live is null)
                    return Fail("no events stream with the token");
                if (!SetPin(null) || SetFilePassword(null) || _settings.FilePasswordHash is null)
                    return Fail("the last secret went while the lock is on");
                if (!await Ends(live))
                    return Fail("an events stream open with a token outlived a change to the PIN");
            }
            if ((await Send(Ft("/api/conversations", token))).Status != 401)
                return Fail("a token from before a change still opens the web app");
            if (await Send("/api/unlock", new { password = "right horse" }) is not { Status: 200, Body: { } again } || again["token"]?.ToString() is not { } fresh)
                return Fail("no token after the change");
            var keepAlive = _webApp!.KeepAlive;
            try
            {
                _webApp.KeepAlive = TimeSpan.FromMilliseconds(200);
                using var watched = await Opened(Ft(events, fresh));
                // the switch moved without a Reset, as a failed save's rollback does after SetWebLock's: the next keepalive ends it
                _settings.WebLock = false;
                if (watched is null || !await Ends(watched))
                    return Fail("an events stream outlived the switch moving under it");
            }
            finally
            {
                _settings.WebLock = true;
                _webApp.KeepAlive = keepAlive;
            }
            _settings.FullAccess = false;
            if (await Send(Ft("/api/files/list?dir=" + temp, fresh)) is not { Status: 403 } off || Error(off) != "FullAccessOff")
                return Fail("Full access off is not 403 FullAccessOff");
            if (!SetWebLock(false) || !SetWebLock(true) || (await Send(Ft("/api/conversations", fresh))).Status != 401)
                return Fail("a token from before the lock went off and on still opens the web app");
            SetWebLock(false);
            using (var open = await Opened(events))
            {
                if (open is null)
                    return Fail("no events stream with the lock off");
                SetWebLock(true);
                if (!await Ends(open))
                    return Fail("an events stream opened with the lock off outlived the lock turning on");
            }
            return true;
        }
        finally
        {
            _settings.FullAccess = fullAccess;
            SetWebLock(false);
            SetPin(null);
            SetFilePassword(null);
            if (chat is not null)
                _store.Delete(chat);
        }
    }

    // The owner's request to the running server; json: a POST with that body; raw: a POST with those bytes as the body.
    private static async Task<HttpResponseMessage> FilesSmokeCall(HttpClient http, int port, string path, object? json = null, byte[]? raw = null)
    {
        using var request = new HttpRequestMessage(json is null && raw is null ? HttpMethod.Get : HttpMethod.Post, $"http://127.0.0.1:{port}{path}")
            { Content = raw is not null ? new ByteArrayContent(raw) : json is null ? null : new StringContent(JsonSerializer.Serialize(json), Encoding.UTF8, "application/json") };
        request.Headers.Add("Tailscale-User-Login", "smoke@example.com");
        return await http.SendAsync(request);
    }

    private static async Task<WebSmokeReply> FilesSmokeSend(HttpClient http, int port, string path, object? json = null, byte[]? raw = null)
    {
        using var response = await FilesSmokeCall(http, port, path, json, raw);
        var text = await response.Content.ReadAsStringAsync();
        try { return new((int)response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null); }
        catch (JsonException) { return new((int)response.StatusCode, null); }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern uint GetShortPathNameW(string longPath, char[] shortPath, uint size);

    // The explorer's reading routes over a temporary tree (WebAppSmoke, while on): list, places, thumb, text, download, zip, and
    // refused paths, NTFS aliases of the hidden names among them; a zip whose file fails partway, and a picture too big to thumbnail.
    // Leaves no password, Full access as it found it, and no tree.
    private async Task<bool> FilesReadSmoke(int port)
    {
        static bool Fail(string what) { Console.Error.WriteLine($"webapp-smoke: files read: {what}"); return false; }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var root = Path.Combine(Path.GetTempPath(), "ao-files-smoke-" + Guid.NewGuid().ToString("N")[..8]);
        var fullAccess = _settings.FullAccess;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "sub", ".git"));
            File.WriteAllText(Path.Combine(root, "a.txt"), "hello files");
            File.WriteAllText(Path.Combine(root, "sub", "b.txt"), "b");
            File.WriteAllText(Path.Combine(root, "sub", ".git", "x"), "x");
            File.WriteAllText(Path.Combine(root, "sub", "api_key.txt"), "secret");
            var big = new byte[30 << 20];
            new Random(7).NextBytes(big);
            File.WriteAllBytes(Path.Combine(root, "big.bin"), big);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(64, 64, 96, 96, PixelFormats.Gray8, null, new byte[64 * 64], 64)));
            using (var file = File.Create(Path.Combine(root, "pic.png")))
                png.Save(file);

            _settings.FullAccess = true;
            SetFilePassword("smoke horse");
            SetWebLock(true); // every route asks for the token (LockSmoke checks the lock off too)
            if (await FilesSmokeSend(http, port, "/api/unlock", new { password = "smoke horse" }) is not { Status: 200, Body: { } unlocked } || unlocked["token"]?.ToString() is not { } token)
                return Fail("no token");
            var ft = "&ft=" + Uri.EscapeDataString(token);
            string Q(string p) => Uri.EscapeDataString(p);
            Task<WebSmokeReply> Send(string path) => FilesSmokeSend(http, port, path + ft);
            if ((await FilesSmokeSend(http, port, "/api/files/list?dir=" + Q(root))).Status != 401)
                return Fail("list without the token is not 401");

            if (await Send("/api/files/list?dir=" + Q(root)) is not { Status: 200, Body: { } list } || list["items"]?.AsArray() is not { } items ||
                items.FirstOrDefault(i => i?["name"]?.ToString() == "a.txt") is not { } a || a["size"]?.GetValue<long>() != 11 || a["dir"]?.GetValue<bool>() != false ||
                a["mtime"]?.GetValue<long>() is not > 0 || a["type"]?.ToString() != "TXT file" ||
                items.FirstOrDefault(i => i?["name"]?.ToString() == "sub") is not { } subItem || subItem["dir"]?.GetValue<bool>() != true)
                return Fail($"list of the tree: {(await Send("/api/files/list?dir=" + Q(root))).Body}");
            if (await Send("/api/files/list?dir=" + Q(Path.Combine(root, "sub"))) is not { Status: 200, Body: { } subList } ||
                subList["items"]?.AsArray().Select(i => i?["name"]?.ToString()).ToList() is not ["b.txt"])
                return Fail("list of sub shows .git or api_key.txt");
            var hid = Path.Combine(root, "hid");
            Directory.CreateDirectory(Path.Combine(hid, ".git"));
            File.WriteAllText(Path.Combine(hid, "plain.txt"), "p");
            File.WriteAllText(Path.Combine(hid, "ghost.txt"), "g");
            File.SetAttributes(Path.Combine(hid, "ghost.txt"), FileAttributes.Hidden);
            File.WriteAllText(Path.Combine(hid, "api_key.txt"), "secret");
            List<string> Names(JsonNode? body) => body?["items"]?.AsArray().Select(i => i?["name"]?.ToString() ?? "").ToList() ?? [];
            var plainHid = await Send("/api/files/list?dir=" + Q(hid));
            var showHid = await Send("/api/files/list?dir=" + Q(hid) + "&hidden=1");
            if (plainHid.Status != 200 || !Names(plainHid.Body).SequenceEqual(["plain.txt"]))
                return Fail($"plain list shows hidden items: {plainHid.Body}");
            if (showHid.Status != 200 || !Names(showHid.Body).OrderBy(n => n).SequenceEqual(["ghost.txt", "plain.txt"]) ||
                showHid.Body?["items"]?.AsArray().First(i => i?["name"]?.ToString() == "ghost.txt")?["hidden"]?.GetValue<bool>() != true ||
                showHid.Body["items"]!.AsArray().First(i => i?["name"]?.ToString() == "plain.txt")?["hidden"]?.GetValue<bool>() == true)
                return Fail($"hidden=1 list: {showHid.Body}");
            if (await Send("/api/files/list?dir=") is not { Status: 200, Body: { } drives } || drives["items"]?.AsArray().Count is not > 0)
                return Fail("no dir does not list the drives");
            if (await Send("/api/files/places?x=1") is not { Status: 200, Body: { } places } || places["home"]?.ToString() != Home ||
                places["drives"]?.AsArray() is not { Count: > 0 } placeDrives || placeDrives.Any(d => d?["total"]?.GetValue<long>() is not > 0))
                return Fail("places: no home or drives with a total");

            using (var thumb = await FilesSmokeCall(http, port, "/api/files/thumb?path=" + Q(Path.Combine(root, "pic.png")) + ft))
            {
                var bytes = await thumb.Content.ReadAsByteArrayAsync();
                if ((int)thumb.StatusCode != 200 || thumb.Content.Headers.ContentType?.MediaType != "image/jpeg" ||
                    BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0].PixelWidth is not (> 0 and <= 256))
                    return Fail($"thumb: {(int)thumb.StatusCode} {thumb.Content.Headers.ContentType}");
            }
            if ((await Send("/api/files/thumb?path=" + Q(Path.Combine(root, "a.txt")))).Status != 404)
                return Fail("a thumb of a text file is not 404");

            if (await Send("/api/files/text?path=" + Q(Path.Combine(root, "a.txt"))) is not { Status: 200, Body: { } text } || text["text"]?.ToString() != "hello files" ||
                text["mtime"]?.GetValue<long>() != a["mtime"]?.GetValue<long>() ||
                text["mtime"]?.GetValue<long>() != new DateTimeOffset(File.GetLastWriteTimeUtc(Path.Combine(root, "a.txt"))).ToUnixTimeMilliseconds())
                return Fail($"text of a.txt: {(await Send("/api/files/text?path=" + Q(Path.Combine(root, "a.txt")))).Body}");
            if (await Send("/api/files/text?path=" + Q(Path.Combine(root, "pic.png"))) is not { Status: 415, Body: { } notText } || notText["error"]?.ToString() != "NotText")
                return Fail("text of pic.png is not 415 NotText");

            using (var download = await FilesSmokeCall(http, port, "/api/files/download?path=" + Q(Path.Combine(root, "big.bin")) + ft))
            {
                var bytes = await download.Content.ReadAsByteArrayAsync();
                if ((int)download.StatusCode != 200 || !bytes.AsSpan().SequenceEqual(big) ||
                    download.Content.Headers.ContentDisposition is not { DispositionType: "attachment", FileNameStar: "big.bin" })
                    return Fail($"download of 30 MB: {(int)download.StatusCode}, {bytes.Length} bytes, {download.Content.Headers.ContentDisposition}");
            }

            using (var zipped = await FilesSmokeCall(http, port, "/api/files/zip?paths=" + Q(Path.Combine(root, "sub")) + ft))
            {
                var bytes = await zipped.Content.ReadAsByteArrayAsync();
                if ((int)zipped.StatusCode != 200 || zipped.Content.Headers.ContentDisposition is not { DispositionType: "attachment", FileNameStar: "sub.zip" })
                    return Fail($"zip: {(int)zipped.StatusCode} {zipped.Content.Headers.ContentDisposition}");
                using var archive = new ZipArchive(new MemoryStream(bytes));
                var names = archive.Entries.Select(e => e.FullName).ToList();
                if (!names.Contains("sub/b.txt") || names.Any(n => n.Contains(".git") || n.Contains("api_key.txt")) ||
                    new StreamReader(archive.GetEntry("sub/b.txt")!.Open()).ReadToEnd() != "b")
                    return Fail("zip of sub: " + string.Join(", ", names));
            }

            // a file that fails partway through a zip (another handle's lock on it): the download fails, not a whole zip without it
            var lockedDir = Path.Combine(root, "locked");
            Directory.CreateDirectory(lockedDir);
            File.WriteAllBytes(Path.Combine(lockedDir, "l.bin"), new byte[1 << 20]);
            using (var hold = new FileStream(Path.Combine(lockedDir, "l.bin"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                hold.Lock(0, hold.Length);
                try
                {
                    using var lockedZip = await FilesSmokeCall(http, port, "/api/files/zip?paths=" + Q(lockedDir) + ft);
                    return Fail($"a zip whose file fails partway answered {(int)lockedZip.StatusCode} with {(await lockedZip.Content.ReadAsByteArrayAsync()).Length} bytes");
                }
                catch (HttpRequestException) { }
                hold.Unlock(0, hold.Length);
            }

            // a picture too big to decode (20000 x 20000, 400 megapixels): no thumbnail, not a 500 or a full decode
            var huge = new PngBitmapEncoder();
            huge.Frames.Add(BitmapFrame.Create(BitmapSource.Create(20000, 20000, 96, 96, PixelFormats.BlackWhite, null, new byte[2500 * 20000], 2500)));
            using (var file = File.Create(Path.Combine(root, "huge.png")))
                huge.Save(file);
            if ((await Send("/api/files/thumb?path=" + Q(Path.Combine(root, "huge.png")))).Status is not 404 and var hugeStatus)
                return Fail($"a thumb of a 400-megapixel picture is {hugeStatus}, not 404");

            // NTFS aliases of the hidden names: streams, a trailing dot, and .git's 8.3 short name when the volume makes them
            var aliases = new List<string> { Path.Combine(root, "sub", "api_key.txt::$DATA"), Path.Combine(root, "sub", ".git::$INDEX_ALLOCATION"), Path.Combine(root, "sub", "api_key.txt.") };
            var shortName = new char[32768];
            var shortLength = GetShortPathNameW(Path.Combine(root, "sub", ".git"), shortName, (uint)shortName.Length);
            if (shortLength > 0 && Path.GetFileName(new string(shortName, 0, (int)shortLength)) is { } gitShort && !gitShort.Equals(".git", StringComparison.OrdinalIgnoreCase))
                aliases.AddRange([Path.Combine(root, "sub", gitShort), Path.Combine(root, "sub", gitShort, "x")]);
            else
                Console.Error.WriteLine("webapp-smoke: files read: no 8.3 short name for .git on this volume, that case skipped");
            foreach (var bad in aliases.Concat([@"..\x", @"\\server\x"]))
                foreach (var route in new[] { "list?dir=", "thumb?path=", "text?path=", "download?path=", "zip?paths=" })
                    if (await Send("/api/files/" + route + Q(bad)) is not { Status: 400 } refused || refused.Body?["error"]?.ToString() != "BadPath")
                        return Fail($"{route}{bad} is not 400 BadPath");
            return true;
        }
        finally
        {
            _settings.FullAccess = fullAccess;
            SetWebLock(false);
            SetFilePassword(null);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    // The explorer's writing routes over a temporary tree (WebAppSmoke, while on): save and a stale save, mkdir, rename and its
    // refusals, copy's clashes, a move into itself and a plain move, delete to the Recycle Bin (a file made here) and for good, and a
    // chunked upload, finished, clashing and cancelled. Leaves no password, Full access as it found it, and no tree.
    private async Task<bool> FilesWriteSmoke(int port)
    {
        static bool Fail(string what) { Console.Error.WriteLine($"webapp-smoke: files write: {what}"); return false; }
        static string? Error(WebSmokeReply r) => r.Body?["error"]?.ToString();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var root = Path.Combine(Path.GetTempPath(), "ao-files-smoke-" + Guid.NewGuid().ToString("N")[..8]);
        string In(params string[] parts) => Path.Combine([root, .. parts]);
        static long Mtime(string path) => new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds();
        static string? Read(string path) => File.Exists(path) ? File.ReadAllText(path) : null;
        var fullAccess = _settings.FullAccess;
        try
        {
            Directory.CreateDirectory(In("d"));
            Directory.CreateDirectory(In("m", "child"));
            File.WriteAllBytes(In("a.txt"), [0xEF, 0xBB, 0xBF, (byte)'o', (byte)'n', (byte)'e']);
            File.SetLastWriteTimeUtc(In("a.txt"), new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)); // so the save's mtime differs
            File.WriteAllText(In("d", "a.txt"), "other");
            File.WriteAllText(In("r.txt"), "r");

            _settings.FullAccess = true;
            SetFilePassword("smoke horse");
            SetWebLock(true); // every route asks for the token (LockSmoke checks the lock off too)
            if (await FilesSmokeSend(http, port, "/api/unlock", new { password = "smoke horse" }) is not { Status: 200, Body: { } unlocked } || unlocked["token"]?.ToString() is not { } token)
                return Fail("no token");
            Task<WebSmokeReply> Post(string route, object? json = null, byte[]? raw = null) =>
                FilesSmokeSend(http, port, "/api/files/" + route + (route.Contains('?') ? '&' : '?') + "ft=" + Uri.EscapeDataString(token), json, raw);
            if ((await FilesSmokeSend(http, port, "/api/files/mkdir", new { path = In("x") })).Status != 401 || Directory.Exists(In("x")))
                return Fail("a POST without the token is not 401");

            var old = Mtime(In("a.txt"));
            if (await Post("save", new { path = In("a.txt"), text = "two", mtime = old }) is not { Status: 200, Body: { } saved } || saved["mtime"]?.GetValue<long>() != Mtime(In("a.txt")) ||
                !File.ReadAllBytes(In("a.txt")).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'t', (byte)'w', (byte)'o' }))
                return Fail("save round trip, its BOM kept");
            if (await Post("save", new { path = In("a.txt"), text = "three", mtime = old }) is not { Status: 409, Body: { } } stale || Error(stale) != "Stale" ||
                stale.Body["mtime"]?.GetValue<long>() != saved["mtime"]?.GetValue<long>() || File.ReadAllText(In("a.txt")) != "two")
                return Fail("save with an old mtime is not 409 Stale with the file unchanged");
            if ((await Post("save", new { path = In("a.txt"), mtime = Mtime(In("a.txt")) })).Status != 400 || File.ReadAllText(In("a.txt")) != "two")
                return Fail("save without text is not 400 with the file unchanged");

            if ((await Post("mkdir", new { path = In("new") })).Status != 200 || !Directory.Exists(In("new")) || await Post("mkdir", new { path = In("new") }) is not { Status: 409 })
                return Fail("mkdir, then mkdir of a path that exists");
            if ((await Post("mkdir", new { path = In("CON") })).Status != 400)
                return Fail("mkdir CON is not 400");
            if ((await Post("rename", new { path = In("a.txt"), name = @"x\y.txt" })).Status != 400 ||
                await Post("rename", new { path = In("a.txt"), name = "api_key.txt" }) is not { Status: 400 } hidden || Error(hidden) != "HiddenName" || !File.Exists(In("a.txt")))
                return Fail(@"rename to a name with a \ or to api_key.txt is not refused");
            if ((await Post("rename", new { path = In("r.txt"), name = "r2.txt" })).Status != 200 || !File.Exists(In("r2.txt")) ||
                await Post("rename", new { path = In("r2.txt"), name = "a.txt" }) is not { Status: 409 } exists || Error(exists) != "Exists")
                return Fail("rename, then rename onto a name there");

            var copy = new { paths = new[] { In("a.txt") }, dest = In("d"), clash = "ask" };
            if (await Post("copy", copy) is not { Status: 409, Body: { } } clashed || Error(clashed) != "Clash" ||
                clashed.Body["names"]?.AsArray().Select(n => n?.ToString()).ToList() is not ["a.txt"] || File.ReadAllText(In("d", "a.txt")) != "other" || Directory.GetFiles(In("d")).Length != 1)
                return Fail("copy with ask onto a name there is not 409 Clash with the tree unchanged");
            if (await Post("copy", copy with { clash = "both" }) is not { Status: 200, Body: { } both } || both["done"]?.GetValue<int>() != 1 ||
                File.ReadAllText(In("d", "a (2).txt")) != "two" || File.ReadAllText(In("d", "a.txt")) != "other")
                return Fail("copy keeping both does not make a (2).txt");
            if ((await Post("copy", copy with { clash = "replace" })).Status != 200 || !File.ReadAllBytes(In("d", "a.txt")).SequenceEqual(File.ReadAllBytes(In("a.txt"))))
                return Fail("copy replacing does not overwrite");
            if (await Post("copy", copy with { dest = In(".git") }) is not { Status: 400 } toHidden || Error(toHidden) != "HiddenName")
                return Fail("copy to a .git folder is not 400 HiddenName");

            if ((await Post("move", new { paths = new[] { In("m") }, dest = In("m", "child"), clash = "ask" })).Status != 400 || !Directory.Exists(In("m", "child")))
                return Fail("moving a folder into its own child is not 400");
            if ((await Post("move", new { paths = new[] { In("d", "a (2).txt") }, dest = In("new"), clash = "ask" })).Status != 200 ||
                !File.Exists(In("new", "a (2).txt")) || File.Exists(In("d", "a (2).txt")))
                return Fail("a move");
            // two items of one name from different folders: a clash with each other, so "ask" asks and "replace" keeps both
            Directory.CreateDirectory(In("p"));
            Directory.CreateDirectory(In("q"));
            Directory.CreateDirectory(In("e"));
            File.WriteAllText(In("p", "a.txt"), "p");
            File.WriteAllText(In("q", "a.txt"), "q");
            var twins = new { paths = new[] { In("p", "a.txt"), In("q", "a.txt") }, dest = In("e"), clash = "ask" };
            if (await Post("move", twins) is not { Status: 409 } twinClash || Error(twinClash) != "Clash" ||
                Read(In("p", "a.txt")) != "p" || Read(In("q", "a.txt")) != "q" || Directory.GetFiles(In("e")).Length != 0)
                return Fail("a move of two same-named files with ask is not 409 Clash with both unchanged");
            if ((await Post("move", twins with { clash = "replace" })).Status != 200 || Read(In("e", "a.txt")) != "p" || Read(In("e", "a (2).txt")) != "q")
                return Fail("a move of two same-named files with replace does not keep both");

            var recycled = In("ao-files-smoke-recycled.txt");
            File.WriteAllText(recycled, "made by the webapp smoke");
            if (await Post("delete", new { paths = new[] { recycled }, permanent = false }) is var recycle && (recycle.Status != 200 || File.Exists(recycled)))
                return Fail($"delete to the Recycle Bin: {recycle.Status} {recycle.Body}");
            if ((await Post("delete", new { paths = new[] { In("new", "a (2).txt") }, permanent = true })).Status != 200 || File.Exists(In("new", "a (2).txt")))
                return Fail("a permanent delete");

            var upload = new byte[20 << 20];
            new Random(11).NextBytes(upload);
            Task<WebSmokeReply> Chunk(string name, int offset, int length) =>
                Post($"upload?dir={Uri.EscapeDataString(root)}&name={name}&offset={offset}&total={upload.Length}", raw: upload[offset..(offset + length)]);
            foreach (var (offset, length) in new[] { (0, 8 << 20), (8 << 20, 8 << 20), (16 << 20, 4 << 20) })
                if (await Chunk("up.bin", offset, length) is { Status: not 200 } chunk)
                    return Fail($"upload chunk at {offset}: {chunk.Status} {chunk.Body}");
            if (!File.ReadAllBytes(In("up.bin")).AsSpan().SequenceEqual(upload) || File.Exists(In("up.bin.part~")))
                return Fail("the uploaded file is not byte for byte, or its .part~ is left");
            if (await Chunk("up.bin", 0, 8 << 20) is not { Status: 409 } upClash || Error(upClash) != "Clash" || File.Exists(In("up.bin.part~")))
                return Fail("an upload onto a name there is not 409 Clash before any bytes");
            File.WriteAllText(In("old.bin.part~"), "abandoned"); // as a crash leaves one: an offset-0 chunk into its folder deletes it
            File.SetLastWriteTimeUtc(In("old.bin.part~"), DateTime.UtcNow.AddMinutes(-11));
            if ((await Chunk("up2.bin", 0, 8 << 20)).Status != 200 || !File.Exists(In("up2.bin.part~")) ||
                (await Post("upload/cancel", new { dir = root, name = "up2.bin" })).Status != 200 || File.Exists(In("up2.bin.part~")) || File.Exists(In("up2.bin")))
                return Fail("a cancelled upload leaves its .part~ or a file");
            if (File.Exists(In("old.bin.part~")))
                return Fail("a .part~ 11 minutes old is left after an offset-0 upload into its folder");
            // an upload named with the 8.3 short name of api_key.txt is checked as api_key.txt, not written over it
            Directory.CreateDirectory(In("k"));
            File.WriteAllText(In("k", "api_key.txt"), "secret");
            var keyShort = new char[32768];
            var keyShortLength = GetShortPathNameW(In("k", "api_key.txt"), keyShort, (uint)keyShort.Length);
            if (keyShortLength > 0 && Path.GetFileName(new string(keyShort, 0, (int)keyShortLength)) is { } keyAlias && !keyAlias.Equals("api_key.txt", StringComparison.OrdinalIgnoreCase))
            {
                if (await Post($"upload?dir={Uri.EscapeDataString(In("k"))}&name={Uri.EscapeDataString(keyAlias)}&offset=0&total=1&clash=replace", raw: [1]) is not { Status: 400 } upShort ||
                    Error(upShort) != "HiddenName" || Read(In("k", "api_key.txt")) != "secret")
                    return Fail($"an upload named {keyAlias} (api_key.txt's short name) is not 400 HiddenName with the file unchanged");
            }
            else
                Console.Error.WriteLine("webapp-smoke: files write: no 8.3 short name for api_key.txt on this volume, that case skipped");
            // an upload named as a junction into System32 (one needs no privilege): refused by the target's own check, not kept apart as "sys (2)"
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{In("k", "sys")}\" \"{Environment.SystemDirectory}\"") { CreateNoWindow = true, UseShellExecute = false })!.WaitForExit();
            if (!Directory.Exists(In("k", "sys")))
                Console.Error.WriteLine("webapp-smoke: files write: no junction made, the upload onto one skipped");
            else if (await Post($"upload?dir={Uri.EscapeDataString(In("k"))}&name=sys&offset=0&total=1&clash=replace", raw: [1]) is not { Status: 400 } upLink || Error(upLink) != "BadPath" ||
                File.Exists(In("k", "sys (2)")))
                return Fail("an upload named as a junction into System32 is not 400 BadPath");
            if (await Post($"upload?dir={Uri.EscapeDataString(root)}&name=api_key.txt&offset=0&total=1", raw: [1]) is not { Status: 400 } upHidden || Error(upHidden) != "HiddenName" ||
                File.Exists(In("api_key.txt.part~")))
                return Fail("an upload named api_key.txt is not 400 HiddenName");
            return true;
        }
        finally
        {
            _settings.FullAccess = fullAccess;
            SetWebLock(false);
            SetFilePassword(null);
            try { Directory.Delete(In("k", "sys")); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { } // the junction alone, never what it points to
            try { Directory.Delete(root, recursive: true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        }
    }
}
