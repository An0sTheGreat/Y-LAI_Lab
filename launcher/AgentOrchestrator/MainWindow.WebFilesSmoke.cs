using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

public partial class MainWindow
{
    // The file access lock over the running server (WebAppSmoke, while on): no password, wrong and right ones, the token on
    // /api/pc/files, a token from before SetPassword, and Full access off. Leaves no password and Full access as it found it.
    private async Task<bool> FileLockSmoke(int port)
    {
        static bool Fail(string what) { Console.Error.WriteLine($"webapp-smoke: file lock: {what}"); return false; }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        async Task<WebSmokeReply> Send(string path, object? json = null)
        {
            using var request = new HttpRequestMessage(json is null ? HttpMethod.Get : HttpMethod.Post, $"http://127.0.0.1:{port}{path}")
                { Content = json is null ? null : new StringContent(JsonSerializer.Serialize(json), Encoding.UTF8, "application/json") };
            request.Headers.Add("Tailscale-User-Login", "smoke@example.com");
            using var response = await http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            try { return new((int)response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null); }
            catch (JsonException) { return new((int)response.StatusCode, null); }
        }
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
}
