using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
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
    public static readonly int[] KvResidents = [0, 20480, 32768, 65536, 98304, 131072]; // the popover's KV resident list (0: Off)
    public static readonly int[] Specs = [0, 2, 4, 6, 8, 12, 16]; // the popover's Spec list (0: Off)
    public static readonly int[] ResidentGibs = [0, 16, 24, 32, 35, 40, 48]; // GB: the popover's RAM for experts list (0: Auto)
    public static readonly int[] VramReserves = [0, 1024, 1536, 2048, 3072]; // MiB: the popover's VRAM reserve list (0: Default)
    public const int GuardOffCap = 35; // GB of experts' RAM when the RAM guard is off and none is set: all free RAM is unsafe

    // A Custom start's engine settings for a pack's family (its architecture and name); null: no family known.
    public static BasaltPreset? Defaults(string? arch, string name) => arch switch
    {
        "qwen4exp" when name.Contains("Flash-Next", StringComparison.OrdinalIgnoreCase) => new() { Kv = "int8", KvResident = 32768, RamReserve = 0, ResidentGib = GuardOffCap, Spec = 4, OneAtATime = true },
        "qwen4exp" => new() { Kv = "int8", KvResident = 32768, RamReserve = DefaultRamReserve, Spec = 12, OneAtATime = true },
        "inkling2" => new() { Kv = "fp8", Spec = 4, Vision = true },
        _ => null,
    };

    // The --kv formats each architecture's adapter takes (src/models/*: the rest are refused at the flags); an unknown or
    // unreadable pack is offered them all.
    public static readonly string[] KvAll = ["fp16", "fp8", "int8", "q4_0", "nvfp4", "k8v4", "k8v5"];
    private static readonly Dictionary<string, string[]> KvByArch = new()
    {
        ["qwen4exp"] = ["fp16", "int8", "q4_0", "nvfp4", "k8v4", "k8v5"],
        ["qwen35"] = ["fp16", "int8", "nvfp4", "k8v5"], ["qwen35moe"] = ["fp16", "int8", "nvfp4", "k8v5"],
        ["inkling2"] = ["fp16", "fp8", "int8", "nvfp4"],
        ["gemma4"] = ["fp16", "fp8"], ["hy4flash"] = ["fp16", "fp8"],
        ["deepseek41"] = ["fp8", "fp16"], ["ernie55"] = ["fp8", "fp16"],
    };
    public static string[] KvFormats(string? arch) => arch is not null && KvByArch.TryGetValue(arch, out var kv) ? kv : KvAll;

    // The pack's general.architecture: the header's section table, then the meta section's JSON (a few MB, never the weights),
    // as tools/model_file.py writes them. Cached per path; null when it can't be read.
    private static readonly Dictionary<string, string?> Arches = new(StringComparer.OrdinalIgnoreCase);
    public static string? PackArch(string pack)
    {
        lock (Arches)
        {
            if (Arches.TryGetValue(pack, out var known))
                return known;
            string? arch = null;
            try
            {
                using var file = File.OpenRead(pack);
                using var r = new BinaryReader(file);
                if (r.ReadBytes(8).AsSpan().SequenceEqual("BASALTMF"u8) && r.ReadUInt32() == 2)
                {
                    var count = r.ReadUInt32();
                    file.Position = 64;
                    for (var i = 0; i < count && i < 511; i++) // 511: what a 64 KiB header holds
                    {
                        var name = Encoding.UTF8.GetString(r.ReadBytes(64)).TrimEnd('\0');
                        var (offset, size) = (r.ReadInt64(), r.ReadInt64());
                        r.ReadBytes(48);
                        if (name != "meta")
                            continue;
                        if (size is > 0 and < 256 << 20)
                        {
                            file.Position = offset;
                            var json = new Utf8JsonReader(r.ReadBytes((int)size));
                            while (json.Read()) // gguf_kv's keys are at depth 2
                                if (json.TokenType == JsonTokenType.PropertyName && json.CurrentDepth == 2 && json.ValueTextEquals("general.architecture"))
                                {
                                    arch = json.Read() && json.TokenType == JsonTokenType.String ? json.GetString() : null;
                                    break;
                                }
                        }
                        break;
                    }
                }
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException or JsonException) { }
            return Arches[pack] = arch;
        }
    }

    // A pack of a header and a meta section only, its general.architecture `arch`: the self-test's and --basalt-smoke's.
    internal static void WriteTestPack(string path, string arch)
    {
        var meta = Encoding.UTF8.GetBytes("{\"format\":\"basalt\",\"gguf_kv\":{\"general.architecture\":\"" + arch + "\"}}");
        using var w = new BinaryWriter(File.Create(path));
        var name = new byte[64];
        "meta"u8.CopyTo(name);
        w.Write("BASALTMF"u8);
        w.Write(2u);
        w.Write(1u);
        w.Write(192L + meta.Length);
        w.Write(new byte[40]);
        w.Write(name);
        w.Write(192L); // after the 64-byte header and the one 128-byte entry
        w.Write((long)meta.Length);
        w.Write(new byte[48]);
        w.Write(meta);
    }

    public static string[] ServeArgs(string pack, int port, int context, bool vision, bool oneAtATime, string kv = "int8", int spec = 4, int ramReserve = DefaultRamReserve, int kvResident = 0, int residentGib = 0, int vramReserve = 0, string? refusalFile = null)
    {
        var args = new List<string> { "serve", "--model", pack, "--port", port.ToString(), "--max-context", context.ToString(), "--kv", KvAll.Contains(kv) ? kv : "int8" };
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
        if (refusalFile is not null) // Uncensored: the refusal direction projected out of every layer (Flash Next only)
            args.AddRange(["--control-vector-scaled", refusalFile.Replace('\\', '/') + ":1.0", "--cvec-mode", "project", "--cvec-dir", "per-layer"]);
        return [.. args];
    }

    // Flash Next's refusal direction, the Uncensored switch's control vector: the first *Flash-Next*refusal-direction*.gguf in the
    // folder that holds the pack's folder (W:\.llm_models\x\x.basalt -> W:\.llm_models). null: not a Flash Next pack, or none there.
    public static string? RefusalFile(string pack)
    {
        if (!Path.GetFileName(pack).Contains("Flash-Next", StringComparison.OrdinalIgnoreCase) || Path.GetDirectoryName(Path.GetDirectoryName(pack)) is not { Length: > 0 } dir || !Directory.Exists(dir))
            return null;
        try
        {
            return Directory.EnumerateFiles(dir, "*Flash-Next*refusal-direction*.gguf", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true })
                .Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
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

    // ---- Tandem mode (docs/superpowers/specs/2026-12-08-tandem-mode-design.md): a fast pack, and a deep one for hard spots

    // One turn's Tandem: the pack to load before it, and the request's "tandem" (display names, the phase it starts in).
    public sealed record TandemTurn(string Pack, bool Auto, string Fast, string Deep, string Phase);

    // A turn on the Basalt worker: null when Tandem does not apply (off, a pack unset or both the same); else the fast pack, or
    // the deep one when "Next message: deep model" was chosen (used up here: the turn after is fast again).
    public static TandemTurn? Tandem(AppSettings s, bool basaltWorker)
    {
        if (!basaltWorker || !s.TandemMode || s.TandemFastPack.Length == 0 || s.TandemDeepPack.Length == 0
            || s.TandemFastPack.Equals(s.TandemDeepPack, StringComparison.OrdinalIgnoreCase))
            return null;
        var deep = s.TandemNextDeep;
        s.TandemNextDeep = false;
        return new(deep ? s.TandemDeepPack : s.TandemFastPack, s.TandemAutoSwap, PackName(s.TandemFastPack), PackName(s.TandemDeepPack), deep ? "deep" : "fast");
    }

    // The engine's "tandem_swap" (to "deep" or "fast"): Basalt swapped to that pack by `swap` (the model it then serves, or
    // throws with why it did not start), and the answer line for the engine.
    public static async Task<string> TandemSwapAnswer(string id, string to, AppSettings s, Func<string, Task<string>> swap)
    {
        var pack = to == "deep" ? s.TandemDeepPack : s.TandemFastPack;
        try
        {
            if (pack.Length == 0)
                throw new InvalidOperationException("Tandem mode has no " + (to == "deep" ? "deep" : "fast") + " model set");
            return JsonSerializer.Serialize(new { id, ok = true, model = await swap(pack) });
        }
        catch (Exception x) when (x is InvalidOperationException or IOException or OperationCanceledException) { return JsonSerializer.Serialize(new { id, ok = false, error = x.Message }); }
    }

    // The status line of the engine's "tandem" event, in the turn (the phone's chat.js tandemLine says the same).
    public static string TandemLine(string phase, string reason, string model) => phase switch
    {
        "deep" => $"Switching to {model}: {reason}",
        "fast" => $"Back to {model}: {reason}",
        "suggest" => $"{model} looks stuck: {reason}. Use Next message: deep model to hand it over.",
        _ => $"Both models got stuck on {reason}",
    };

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
        var unc = ServeArgs("p", 1, 2, false, false, refusalFile: @"W:\m s\Flash-Next-refusal-direction.gguf");
        Assert(string.Join('|', unc).EndsWith("|--ram-reserve-mib|4096|--control-vector-scaled|W:/m s/Flash-Next-refusal-direction.gguf:1.0|--cvec-mode|project|--cvec-dir|per-layer")
            && unc.Length == ServeArgs("p", 1, 2, false, false).Length + 6 && !ServeArgs("p", 1, 2, false, false).Any(a => a.StartsWith("--cvec") || a.StartsWith("--control")),
            "the Uncensored flags: " + string.Join(' ', unc));

        Assert(Defaults("qwen4exp", "Qwen3.8-Flash-Next-IQ3") is { Kv: "int8", KvResident: 32768, RamReserve: 0, ResidentGib: 35, Spec: 4, OneAtATime: true }
            && Defaults("qwen4exp", "Qwen4-35B") is { Kv: "int8", KvResident: 32768, RamReserve: 4096, ResidentGib: 0, Spec: 12, OneAtATime: true }
            && Defaults("inkling2", "Inkling") is { Kv: "fp8", Spec: 4, Vision: true } && Defaults(null, "x") is null && Defaults("gemma4", "g") is null, "the family defaults");
        Assert(ServeArgs("p", 1, 2, false, false, "k8v5")[8] == "k8v5" && ServeArgs("p", 1, 2, false, false, "q4_0")[8] == "q4_0", "the 4- and 5-bit kv formats pass");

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
            var q = Path.Combine(tmp, "q.basalt");
            WriteTestPack(q, "qwen4exp");
            Assert(PackArch(q) == "qwen4exp" && PackArch(Path.Combine(tmp, "B.basalt")) is null && PackArch(Path.Combine(tmp, "missing.basalt")) is null && PackArch(log) is null, "the pack's architecture");
            Assert(!KvFormats(PackArch(q)).Contains("fp8") && KvFormats(PackArch(q)).Contains("int8") && KvFormats("inkling2").Contains("fp8") && KvFormats(null) == KvAll, "the kv formats a pack takes");

            // The refusal file: beside a Flash Next pack's folder (any case); none for another model, or with no file there.
            var fn = Path.Combine(tmp, "Qwen3.8-Flash-Next-IQ3_basalt", "Qwen3.8-Flash-Next-IQ3.basalt");
            Directory.CreateDirectory(Path.GetDirectoryName(fn)!);
            Assert(RefusalFile(fn) is null, "no refusal file yet");
            var rf = Path.Combine(tmp, "Huihui-Qwen3.8-FLASH-NEXT-Refusal-Direction-r.gguf");
            File.WriteAllText(rf, "");
            Assert(RefusalFile(fn) == rf && RefusalFile(Path.Combine(tmp, "Qwen4-35B_basalt", "Qwen4-35B.basalt")) is null, "the refusal file: " + RefusalFile(fn));
        }
        finally { Directory.Delete(tmp, true); }

        // A preset keeps Uncensored; one saved before it loads with it off.
        Assert(JsonSerializer.Deserialize<BasaltPreset>(JsonSerializer.Serialize(new BasaltPreset { Name = "u", Uncensored = true })) is { Uncensored: true }
            && JsonSerializer.Deserialize<BasaltPreset>("""{"Name":"old","Pack":"p","Vision":false}""") is { Uncensored: false, Vision: false }
            && JsonSerializer.Deserialize<AppSettings>("{}") is { BasaltUncensored: false }, "the presets' Uncensored");
        Assert(PackName(@"W:\m\Qwen.basalt") == "Qwen" && Exe(" C:\\b\\basalt.exe ") == @"C:\b\basalt.exe", "the pack's name and the exe setting");
        var head = Strata.ForwardHead(["POST /basalt/v1/chat/completions HTTP/1.1", "Host: a", "Authorization: Bearer share"], "", Prefix);
        Assert(string.Join("|", head!) == "POST /v1/chat/completions HTTP/1.1|Host: a", "the forwarded head: " + string.Join("|", head!));
        Assert(Strata.ForwardHead(["GET /basalt/v1/../health HTTP/1.1", "Host: a"], "", Prefix) is null, "a target that could leave /v1/ is refused");

        var t = new AppSettings { TandemMode = true, TandemFastPack = @"W:\m\Qwen4.basalt", TandemDeepPack = @"W:\m\Flash Next.basalt" };
        Assert(Tandem(t, false) is null && Tandem(new AppSettings { TandemFastPack = "a", TandemDeepPack = "b" }, true) is null
            && Tandem(new AppSettings { TandemMode = true, TandemFastPack = "a", TandemDeepPack = "A" }, true) is null
            && Tandem(new AppSettings { TandemMode = true, TandemFastPack = "a" }, true) is null, "Tandem off, unset or one pack: none");
        Assert(Tandem(t, true) is { Pack: @"W:\m\Qwen4.basalt", Phase: "fast", Auto: true, Fast: "Qwen4", Deep: "Flash Next" }, "Tandem's turn: the fast pack");
        t.TandemNextDeep = true;
        Assert(Tandem(t, true) is { Pack: @"W:\m\Flash Next.basalt", Phase: "deep" } && !t.TandemNextDeep && Tandem(t, true) is { Phase: "fast" }, "a manual hand-over: deep once");
        var asked = new List<string>();
        Task<string> Swap(string pack) { asked.Add(pack); return Task.FromResult("served-" + PackName(pack)); }
        Assert(TandemSwapAnswer("s1", "deep", t, Swap).Result == """{"id":"s1","ok":true,"model":"served-Flash Next"}"""
            && TandemSwapAnswer("s2", "fast", t, Swap).Result == """{"id":"s2","ok":true,"model":"served-Qwen4"}"""
            && asked.SequenceEqual([t.TandemDeepPack, t.TandemFastPack]), "a swap starts the asked pack and answers with the served model: " + string.Join("|", asked));
        Assert(TandemSwapAnswer("s3", "deep", t, _ => throw new InvalidOperationException("out of memory")).Result == """{"id":"s3","ok":false,"error":"out of memory"}""", "a failed swap answers ok:false");
        Assert(JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(t)) is { TandemMode: true, TandemAutoSwap: true, TandemDeepPack: @"W:\m\Flash Next.basalt" }
            && JsonSerializer.Deserialize<AppSettings>("{}") is { TandemMode: false, TandemAutoSwap: true, TandemFastPack: "", TandemNextDeep: false }
            && !JsonSerializer.Serialize(new AppSettings { TandemNextDeep = true }).Contains("TandemNextDeep"), "the Tandem settings round trip");
        Assert(TandemLine("deep", "`npm test` failed twice after edits", "Flash Next") == "Switching to Flash Next: `npm test` failed twice after edits", "Tandem's status line");
    }
}
