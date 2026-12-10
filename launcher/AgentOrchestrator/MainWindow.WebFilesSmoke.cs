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
    // The file access lock over the running server (WebAppSmoke, while on): no password, wrong and right ones, the token on
    // /api/pc/files, a token from before SetPassword, and Full access off. Leaves no password and Full access as it found it.
    private async Task<bool> FileLockSmoke(int port)
    {
        static bool Fail(string what) { Console.Error.WriteLine($"webapp-smoke: file lock: {what}"); return false; }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        Task<WebSmokeReply> Send(string path, object? json = null) => FilesSmokeSend(http, port, path, json);
        static string? Error(WebSmokeReply r) => r.Body?["error"]?.ToString();
        var dir = "/api/pc/files?dir=" + Uri.EscapeDataString(Path.GetTempPath().TrimEnd('\\'));
        var fullAccess = _settings.FullAccess;
        try
        {
            _settings.FullAccess = true;
            SetFilePassword(null);
            if (await Send("/api/files/state") is not { Status: 200, Body: { } state } || state["passwordSet"]?.GetValue<bool>() != false || state["fullAccess"]?.GetValue<bool>() != true)
                return Fail($"state with no password: {(await Send("/api/files/state")).Body}");
            if (await Send("/api/files/unlock", new { password = "x" }) is not { Status: 409 } none || Error(none) != "NoPassword" ||
                await Send(dir) is not { Status: 409 } noneFiles || Error(noneFiles) != "NoPassword")
                return Fail("unlock or pc/files with no password set is not 409 NoPassword");

            if (!SetFilePassword("right horse") || FilePasswordButton.Content as string != "Change…" || (await Send("/api/files/state")).Body?["passwordSet"]?.GetValue<bool>() != true)
                return Fail("setting the password through Settings");
            if (await Send("/api/files/unlock", new { password = "wrong horse" }) is not { Status: 401 } wrong || Error(wrong) != "WrongPassword"
                || !_log.ToString().Contains("Files: wrong file access password (1 in a row)"))
                return Fail("a wrong password is not 401 WrongPassword, logged");
            if (await Send("/api/files/unlock", new { password = "right horse" }) is not { Status: 200, Body: { } unlocked } || unlocked["token"]?.ToString() is not { Length: 43 } token)
                return Fail("the right password gives no token");
            var withToken = dir + "&ft=" + Uri.EscapeDataString(token);
            if (await Send(dir) is not { Status: 401 } locked || Error(locked) != "Locked" || (await Send(dir + "&ft=made-up")).Status != 401)
                return Fail("pc/files without a token, or with a made-up one, is not 401 Locked");
            if ((await Send(withToken)).Status != 200 || (await Send("/api/pc/file?path=" + Uri.EscapeDataString(Path.Combine(Path.GetTempPath(), "none.txt")) + "&ft=" + Uri.EscapeDataString(token))).Status != 404)
                return Fail("pc/files or pc/file with the token");

            SetFilePassword("right horse");
            if ((await Send(withToken)).Status != 401)
                return Fail("a token from before SetPassword is refused");
            if (await Send("/api/files/unlock", new { password = "right horse" }) is not { Status: 200, Body: { } again } || again["token"]?.ToString() is not { } fresh)
                return Fail("no token after setting the password again");
            _settings.FullAccess = false;
            if (await Send(dir + "&ft=" + Uri.EscapeDataString(fresh)) is not { Status: 403 } off || Error(off) != "FullAccessOff")
                return Fail("Full access off is not 403 FullAccessOff");
            return true;
        }
        finally
        {
            _settings.FullAccess = fullAccess;
            SetFilePassword(null);
        }
    }

    // The owner's request to the running server; json: a POST with that body.
    private static async Task<HttpResponseMessage> FilesSmokeCall(HttpClient http, int port, string path, object? json = null)
    {
        using var request = new HttpRequestMessage(json is null ? HttpMethod.Get : HttpMethod.Post, $"http://127.0.0.1:{port}{path}")
            { Content = json is null ? null : new StringContent(JsonSerializer.Serialize(json), Encoding.UTF8, "application/json") };
        request.Headers.Add("Tailscale-User-Login", "smoke@example.com");
        return await http.SendAsync(request);
    }

    private static async Task<WebSmokeReply> FilesSmokeSend(HttpClient http, int port, string path, object? json = null)
    {
        using var response = await FilesSmokeCall(http, port, path, json);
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
            if (await FilesSmokeSend(http, port, "/api/files/unlock", new { password = "smoke horse" }) is not { Status: 200, Body: { } unlocked } || unlocked["token"]?.ToString() is not { } token)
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
            SetFilePassword(null);
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
