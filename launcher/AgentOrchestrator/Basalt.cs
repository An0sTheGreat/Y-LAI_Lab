using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// Basalt (docs/superpowers/plans/2026-12-04-basalt.md): a faster, Blackwell-only fork of Strata on the primary PC. It has no CLI
// wrapper: AO runs one `basalt.exe serve` itself and reads its state from GET /health. Spawn, Probe, Leftovers and Kill are the
// seams the self-test and --basalt-smoke replace, so no test runs the real basalt.exe.
internal static class Basalt
{
    public const string DefaultExe = @"W:\Basalt\source\bin\basalt.exe", DefaultModelsDir = @"W:\.llm_models", WorkerTitle = "Basalt",
        SharePath = "/share/basalt", Prefix = "/basalt/v1/";
    // The chat worker's key variable: Basalt binds 127.0.0.1 and checks no key, but a remote worker needs a variable that holds
    // something (the orchestrator refuses an empty key), so AO sets it to a placeholder in its own process only.
    public const string KeyEnv = "BASALT_API_KEY";
    public const int DefaultPort = 8090; // not 8080: Strata's
    // The Context sizes Basalt offers: Strata's, then 384K, 512K and 1M (Inkling 2 Mini reads up to 1,048,576 tokens).
    public static readonly int[] Contexts = [.. Strata.Contexts, 393216, 524288, 1048576];
    public static readonly TimeSpan Poll = TimeSpan.FromSeconds(2), GiveUp = TimeSpan.FromMinutes(10), MakeWayBound = TimeSpan.FromSeconds(30); // loads take 12-25 s

    // (exe, args, log) -> the exit code once the server process ends; -1 when it could not start. The server outlives AO, so AO
    // holds none of its pipes (one that breaks when AO quits could kill it): cmd sends its output to the log.
    public static Func<string, string[], string, Task<int>> Spawn = async (exe, args, log) =>
    {
        try
        {
            if (args.Prepend(exe).Any(a => a.Contains('"')))
                return -1; // LaunchLine cannot quote it
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), Strata.LaunchLine(exe, args, log)) { UseShellExecute = false, CreateNoWindow = true };
            using var process = Process.Start(info)!;
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        catch (Exception x) when (x is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return -1; }
    };

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };
    // GET /health on 127.0.0.1 -> (status, body); (0, "") when nothing answers in time.
    public static Func<int, Task<(int Status, string Body)>> Probe = async port =>
    {
        try
        {
            using var reply = await Http.GetAsync($"http://127.0.0.1:{port}/health");
            return ((int)reply.StatusCode, await reply.Content.ReadAsStringAsync());
        }
        catch (Exception x) when (x is HttpRequestException or OperationCanceledException or IOException) { return (0, ""); }
    };

    // The Basalt servers running (one started by hand, or by an AO that has since quit): basalt.exe and its vision helper. The
    // bench and probe tools are left alone.
    public static Func<IReadOnlyList<(int Pid, string Name)>> Leftovers = () =>
    {
        var found = new List<(int, string)>();
        foreach (var p in Process.GetProcesses())
            using (p)
                if (p.ProcessName.ToLowerInvariant() is "basalt" or "basalt-vision")
                    found.Add((p.Id, p.ProcessName));
        return found;
    };
    public static Action<int> Kill = Strata.KillTree;

    // The setting, else basalt.exe on PATH, else the default build.
    public static string Exe(string setting) =>
        setting.Trim().Length > 0 ? setting.Trim()
        : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(d => d.Length > 0).Select(d => Path.Combine(d.Trim(), "basalt.exe")).FirstOrDefault(File.Exists)
          ?? DefaultExe;

    // Every pack (*.basalt) under the models folder, at any depth; none when the folder is missing.
    public static IReadOnlyList<string> FindPacks(string root) =>
        Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "*.basalt", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Order(StringComparer.OrdinalIgnoreCase).ToList()
            : [];

    public static string PackName(string path) => Path.GetFileNameWithoutExtension(path);

    // The best measured start. --max-running 1 is 6% faster but queues the phone's and other PCs' requests, so it is a setting.
    // --ram-reserve-mib is always passed (4096 unless a preset says otherwise): without it a load can fail. The engine's RAM guard
    // stops a request once free RAM stays under it for 10 s, and a model whose experts sit in RAM (Flash Next) loads until free RAM
    // sits on it, so other programs growing by a GB stop replies whatever its size; 0 turns the guard off (as Strata runs).
    // kvResident: --kv-resident, the KV cells kept on the card, the rest in RAM (Flash Next, as Strata: a long chat cannot run
    // the card out of KV room); 0 leaves it out. residentGib: --resident-budget-gib, the most GiB of experts held in RAM; with the
    // guard off the engine otherwise plans its RAM copy from all the free RAM and a load can run out (0 leaves it out). No --host: Basalt then binds 127.0.0.1 and needs no key.
    // kv: the KV cache's type (anything else is int8). spec: the draft tokens; 0 leaves --spec out (the engine's own default: for a
    // pack with a drafter, a full block).
    public const int DefaultRamReserve = 4096;
    public static readonly int[] RamReserves = [0, 2, 4, 6, 8, 10, 12, 16]; // GB: the popover's RAM reserve list (0: Off)
    public static string[] ServeArgs(string pack, int port, int context, bool vision, bool oneAtATime, string kv = "int8", int spec = 4, int ramReserve = DefaultRamReserve, int kvResident = 0, int residentGib = 0, int vramReserve = 0)
    {
        var args = new List<string> { "serve", "--model", pack, "--port", port.ToString(), "--max-context", context.ToString(), "--kv", kv is "int8" or "fp8" or "fp16" or "nvfp4" ? kv : "int8" };
        if (kvResident > 0)
            args.AddRange(["--kv-resident", kvResident.ToString()]);
        if (oneAtATime)
            args.AddRange(["--max-running", "1"]);
        if (spec > 0)
            args.AddRange(["--spec", spec.ToString()]);
        args.AddRange(["--vision", vision ? "dynamic" : "off", "--ram-reserve-mib", (ramReserve >= 0 ? ramReserve : DefaultRamReserve).ToString()]);
        if (residentGib > 0)
            args.AddRange(["--resident-budget-gib", residentGib.ToString()]);
        if (vramReserve > 0) // room for the desktop's VRAM to grow after the load, so the elastic KV still finds some
            args.AddRange(["--vram-reserve-mib", vramReserve.ToString()]);
        return [.. args];
    }

    // State: "ready" (it answers chat), "loading" (on its way) or "down". Model: what a chat request sends as its model.
    public sealed record Health(string State, string Model, int MaxContext);

    // GET /health: 503 while the server registers, then 200 with loaded false until the model is in, then loaded true. Anything
    // else (nothing answered, a body that is not Basalt's) is down.
    public static Health ParseHealth(int status, string body)
    {
        try
        {
            if (JsonNode.Parse(body) is not JsonObject json)
                return new("down", "", 0);
            var loaded = json["loaded"]?.GetValueKind();
            var state = status == 503 || status == 200 && loaded == JsonValueKind.False ? "loading" : status == 200 && loaded == JsonValueKind.True ? "ready" : "down";
            return new(state, (string?)json["model"] ?? "", (int?)json["max_context"] ?? 0);
        }
        catch (Exception x) when (x is JsonException or InvalidOperationException or FormatException) { return new("down", "", 0); }
    }

    // The log's last non-blank line: why a server that exited by itself stopped. The server may still hold the file.
    public static string LastLine(string log)
    {
        try
        {
            using var reader = new StreamReader(new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            var last = "";
            while (reader.ReadLine() is { } line)
                last = line.Trim().Length > 0 ? line.Trim() : last;
            return last;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException) { return ""; }
    }

    public static void SelfTest()
    {
        static void Assert(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("Basalt: " + what);
        }
        Assert(Contexts[^3..] is [393216, 524288, 1048576] && Contexts.Contains(Strata.DefaultContext), "the context sizes");
        var on = string.Join(' ', ServeArgs(@"W:\m\a b.basalt", 8090, 131072, true, true));
        Assert(on == @"serve --model W:\m\a b.basalt --port 8090 --max-context 131072 --kv int8 --max-running 1 --spec 4 --vision dynamic --ram-reserve-mib 4096", "the serve args: " + on);
        var off = string.Join(' ', ServeArgs(@"W:\m\a b.basalt", 8090, 131072, false, false));
        Assert(off == @"serve --model W:\m\a b.basalt --port 8090 --max-context 131072 --kv int8 --spec 4 --vision off --ram-reserve-mib 4096", "the serve args, vision off, many at a time: " + off);
        var fp8 = string.Join(' ', ServeArgs(@"W:\m\a b.basalt", 8090, 98304, true, true, "fp8", 0));
        Assert(fp8 == @"serve --model W:\m\a b.basalt --port 8090 --max-context 98304 --kv fp8 --max-running 1 --vision dynamic --ram-reserve-mib 4096", "the serve args, kv fp8, spec 0: " + fp8);
        var bogus = string.Join(' ', ServeArgs("p", 1, 2, false, false, "bogus", 2));
        Assert(bogus == "serve --model p --port 1 --max-context 2 --kv int8 --spec 2 --vision off --ram-reserve-mib 4096", "an unknown kv is int8: " + bogus);
        var ram = string.Join(' ', ServeArgs("p", 1, 2, false, false, "int8", 0, 10240));
        Assert(ram.EndsWith("--ram-reserve-mib 10240") && ServeArgs("p", 1, 2, false, false, "int8", 0, 0)[^1] == "0"
            && ServeArgs("p", 1, 2, false, false, "int8", 0, -1)[^1] == "4096", "the ram reserve: " + ram);
        var resident = string.Join(' ', ServeArgs("p", 1, 131072, false, true, "int8", 4, 0, 32768, 32));
        Assert(resident == "serve --model p --port 1 --max-context 131072 --kv int8 --kv-resident 32768 --max-running 1 --spec 4 --vision off --ram-reserve-mib 0 --resident-budget-gib 32", "kv resident: " + resident);
        Assert(string.Join(' ', ServeArgs("p", 1, 2, false, false, "int8", 0, 0, 0, 0, 1536)).EndsWith("--vram-reserve-mib 1536") && !string.Join(' ', ServeArgs("p", 1, 2, false, false)).Contains("vram"), "the vram reserve");
        Assert(ServeArgs(@"W:\m\a b.basalt", 8090, 131072, true, true)[2] == @"W:\m\a b.basalt", "the pack is one argument");

        Assert(ParseHealth(200, """{"status":"ok","model":"qwen3.8-flash-next","max_context":131072,"loaded":true,"loading":false}""")
            == new Health("ready", "qwen3.8-flash-next", 131072), "a ready health");
        Assert(ParseHealth(503, """{"status":"starting"}""").State == "loading" && ParseHealth(200, """{"status":"ok","loaded":false,"loading":true}""").State == "loading", "a loading health");
        Assert(ParseHealth(0, "").State == "down" && ParseHealth(200, "not json").State == "down", "a down health");

        var tmp = Path.Combine(Path.GetTempPath(), "basalt-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(tmp, "a"));
            foreach (var file in new[] { @"a\x.basalt", "B.basalt", "c.gguf" })
                File.WriteAllText(Path.Combine(tmp, file), "");
            var packs = FindPacks(tmp);
            Assert(packs.SequenceEqual([Path.Combine(tmp, @"a\x.basalt"), Path.Combine(tmp, "B.basalt")]), "the packs: " + string.Join(", ", packs));
            Assert(FindPacks(Path.Combine(tmp, "missing")).Count == 0 && FindPacks("").Count == 0, "no packs in a missing folder");
            var log = Path.Combine(tmp, "basalt.log");
            File.WriteAllText(log, "a\n\nerror: out of memory\n\n");
            Assert(LastLine(log) == "error: out of memory" && LastLine(Path.Combine(tmp, "missing.log")) == "" && LastLine("") == "", "the log's last line");
        }
        finally { Directory.Delete(tmp, true); }

        Assert(PackName(@"W:\m\Qwen.basalt") == "Qwen" && Exe(" C:\\b\\basalt.exe ") == @"C:\b\basalt.exe", "the pack's name and the exe setting");
        var head = Strata.ForwardHead(["POST /basalt/v1/chat/completions HTTP/1.1", "Host: a", "Authorization: Bearer share"], "", Prefix);
        Assert(string.Join("|", head!) == "POST /v1/chat/completions HTTP/1.1|Host: a", "the forwarded head: " + string.Join("|", head!));
        Assert(Strata.ForwardHead(["GET /basalt/v1/../health HTTP/1.1", "Host: a"], "", Prefix) is null, "a target that could leave /v1/ is refused");
    }
}
