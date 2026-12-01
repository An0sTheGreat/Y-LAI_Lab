using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// Strata (docs/superpowers/specs/2026-12-01-start-strata-design.md): a separate local inference server on the primary PC, run
// through its CLI. Commands run hidden, off the UI thread, one at a time; Runner is the self-test's and --strata-smoke's seam.
internal static class Strata
{
    public const string DefaultCommand = @"W:\Strata\terminal\current\bin\strata.cmd", KeyEnv = "STRATA_API_KEY", WorkerTitle = "Flash Next Fast",
        DefaultModel = "qwen3.8-flash-next-iq3_xxs", SharePath = "/share/strata", Prefix = "/strata/v1/";
    public static readonly TimeSpan Poll = TimeSpan.FromSeconds(2), GiveUp = TimeSpan.FromMinutes(20);

    // (command, args) -> (exit code, stdout). The real one runs the command hidden; tests put a fake here.
    public static Func<string, string[], Task<(int Code, string Output)>> Runner = RunHiddenAsync;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<(int Code, string Output)> RunAsync(string command, params string[] args)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(() => Runner(command, args)).ConfigureAwait(false); }
        finally { Gate.Release(); }
    }

    private static async Task<(int, string)> RunHiddenAsync(string command, string[] args)
    {
        var info = new ProcessStartInfo(command) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        try
        {
            using var process = Process.Start(info) ?? throw new InvalidOperationException("strata did not start");
            var error = process.StandardError.ReadToEndAsync();
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            return (process.ExitCode, output.Trim().Length > 0 ? output : await error);
        }
        catch (Exception x) when (x is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return (-1, JsonSerializer.Serialize(new { ok = false, error = new { message = $"Could not run {command}: {x.Message}" } }));
        }
    }

    // The setting, else strata.cmd on PATH, else the default install.
    public static string Command(string setting) =>
        setting.Trim().Length > 0 ? setting.Trim()
        : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(d => d.Length > 0).Select(d => Path.Combine(d.Trim(), "strata.cmd")).FirstOrDefault(File.Exists)
          ?? DefaultCommand;

    // `strata profile list`: the first line's first word ("launch-iq3_xxs-128k  4a873be040381b8c").
    public static string? FirstProfile(string output) =>
        output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0)?.Split(' ', '\t')[0] is { Length: > 0 } p && !p.StartsWith('{') ? p : null;

    public sealed record Status(bool Ready, string State, int Port, string Error);

    // `runtime status --output json`: ready = generation_ready; the port from api_url (8080 when absent); Error from error.message.
    public static Status ParseStatus(int code, string output)
    {
        JsonNode? json = null;
        try { json = JsonNode.Parse(output); }
        catch (JsonException) { }
        var port = Uri.TryCreate((string?)json?["api_url"], UriKind.Absolute, out var url) ? url.Port : 8080;
        var error = Message(output) ?? (code == 0 ? "" : $"strata exited with code {code}");
        return new(json?["generation_ready"]?.GetValueKind() == JsonValueKind.True, (string?)json?["state"] ?? (error.Length > 0 ? "stopped" : ""), port, json?["ok"]?.GetValueKind() == JsonValueKind.True ? "" : error);
    }

    // error.message (or a string error) of a Strata JSON reply; null when none.
    public static string? Message(string output)
    {
        try
        {
            var error = JsonNode.Parse(output)?["error"];
            return error is JsonValue ? (string?)error : (string?)error?["message"];
        }
        catch (Exception x) when (x is JsonException or InvalidOperationException) { return output.Trim().Length > 0 && !output.TrimStart().StartsWith('{') ? output.Trim() : null; }
    }

    // A request's head for Strata: /strata/v1/... becomes /v1/..., Connection: close in place of the client's, and the client's
    // Authorization (the share key) replaced by Strata's own key ("" = none sent).
    public static string[] ForwardHead(string[] lines, string key)
    {
        var first = lines[0].Split(' ');
        first[1] = first[1][Prefix.Length..].Insert(0, "/v1/");
        var head = new List<string> { string.Join(' ', first) };
        head.AddRange(lines.Skip(1).Where(l => l[..l.IndexOf(':')].Trim() is var name && !name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)));
        if (key.Length > 0)
            head.Add("Authorization: Bearer " + key);
        return [.. head];
    }

    // A share request that loads a router model: POST /v1/chat/completions or /v1/completions (not GETs like /v1/models).
    public static bool LoadsModel(string method, string path) =>
        method == "POST" && (path == "/v1/chat/completions" || path == "/v1/completions");

    public static void SelfTest()
    {
        static void Assert(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("Strata: " + what);
        }
        Assert(FirstProfile("launch-iq3_xxs-128k  4a873be040381b8c\r\nother 1\r\n") == "launch-iq3_xxs-128k" && FirstProfile("\n") is null && FirstProfile("{\"ok\":false}") is null, "the profile");
        Assert(ParseStatus(0, """{"ok": true, "state": "ready", "generation_ready": true, "api_url": "http://127.0.0.1:8090"}""") is { Ready: true, State: "ready", Port: 8090, Error: "" }, "a ready status");
        Assert(ParseStatus(0, """{"ok": true, "state": "loading", "generation_ready": false}""") is { Ready: false, State: "loading", Port: 8080, Error: "" }, "a loading status");
        Assert(ParseStatus(3, """{"schema_version": 1, "ok": false, "error": {"code": 3, "message": "stopped by itself"}}""") is { Ready: false, State: "stopped", Error: "stopped by itself" }, "a failed status");
        Assert(Message("""{"error":"no profile"}""") == "no profile" && Message("plain text") == "plain text" && Message("{}") is null, "messages");
        var head = ForwardHead(["POST /strata/v1/chat/completions?x=1 HTTP/1.1", "Host: a", "authorization: Bearer share", "Content-Length: 2"], "sk");
        Assert(string.Join("|", head) == "POST /v1/chat/completions?x=1 HTTP/1.1|Host: a|Content-Length: 2|Authorization: Bearer sk", "the forwarded head: " + string.Join("|", head));
        Assert(LoadsModel("POST", "/v1/chat/completions") && LoadsModel("POST", "/v1/completions") && !LoadsModel("GET", "/v1/models") && !LoadsModel("POST", "/v1/embeddings2"), "which share requests load a model");
        Assert(Command(" C:\\x\\strata.cmd ") == @"C:\x\strata.cmd", "the command setting wins");
    }
}
