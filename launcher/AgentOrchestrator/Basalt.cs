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

    public const int MaxReplies = 5; // Multi's --max-running, and the most replies at once
    // GET /metrics on 127.0.0.1 -> (status, body), as Probe.
    public static Func<int, Task<(int Status, string Body)>> Metrics = async port =>
    {
        try
        {
            using var reply = await Http.GetAsync($"http://127.0.0.1:{port}/metrics");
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

    // The setting, else basalt.exe on PATH, else the release zip's own (components\Basalt), else the default build.
    public static string Exe(string setting) =>
        setting.Trim().Length > 0 ? setting.Trim()
        : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Where(d => d.Length > 0).Select(d => Path.Combine(d.Trim(), "basalt.exe")).FirstOrDefault(File.Exists)
          ?? Bundled() ?? DefaultExe;
    // Basalt's own release layout (bin\basalt.exe beside serve\, tools\, data\ and requirements.txt), else the 1.0.1 zip's spot.
    public const string BundledBinExe = @"Basalt\bin\basalt.exe", BundledExe = @"Basalt\basalt.exe";
    public static string? Bundled(string? root = null) => LauncherLogic.Bundled(BundledBinExe, root) ?? LauncherLogic.Bundled(BundledExe, root);

    // `basalt.exe serve` runs `python -m serve.server` from the folder above the exe's, with its .venv's python, else python on
    // PATH. A release ships no venv, so its first start makes one (SetupPythonAsync); a Basalt with its own .venv or no
    // package list is left alone.
    public static bool NeedsPythonSetup(string exe) =>
        Path.GetDirectoryName(Path.GetDirectoryName(exe)) is { Length: > 0 } root && File.Exists(Path.Combine(root, "serve", "server.py"))
        && PipArgs(root) is not null && !File.Exists(Path.Combine(root, ".venv", "Scripts", "python.exe"));

    // What pip installs: requirements.txt (Basalt before 0.8.0), else pyproject.toml's pinned [project] dependencies (0.8.0 on;
    // made for `uv sync`, which not every PC has, and its pins are uv.lock's). Null: neither.
    public static string[]? PipArgs(string root)
    {
        if (File.Exists(Path.Combine(root, "requirements.txt")))
            return ["-r", Path.Combine(root, "requirements.txt")];
        var toml = Path.Combine(root, "pyproject.toml");
        if (!File.Exists(toml)
            || System.Text.RegularExpressions.Regex.Match(File.ReadAllText(toml), @"(?ms)^\[project\].*?^dependencies\s*=\s*\[(.*?)\]") is not { Success: true } list)
            return null;
        var pins = System.Text.RegularExpressions.Regex.Matches(list.Groups[1].Value, "\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToArray();
        return pins.Length > 0 ? pins : null;
    }

    // A Python 3.12+ (the py launcher, else python on PATH) makes <root>\.venv and pip installs PipArgs into it, all hidden
    // and logged to log. Null when done, else why not; a half-made .venv is removed so the next start tries again.
    public static async Task<string?> SetupPythonAsync(string exe, string log)
    {
        var root = Path.GetDirectoryName(Path.GetDirectoryName(exe))!;
        (string File, string[] Pre)? python = null;
        foreach (var (file, pre) in new[] { ("py", new[] { "-3" }), ("python", Array.Empty<string>()) })
            if (await RunLoggedAsync(file, log, [.. pre, "--version"]) is (0, var said)
                && System.Text.RegularExpressions.Regex.Match(said, @"Python 3\.(\d+)") is { Success: true } m && int.Parse(m.Groups[1].Value) >= 12)
            {
                python = (file, pre);
                break;
            }
        if (python is not { } py)
            return "Basalt needs Python 3.12 or newer on PATH";
        var venv = Path.Combine(root, ".venv");
        if (await RunLoggedAsync(py.File, log, [.. py.Pre, "-m", "venv", venv]) is (0, _)
            && await RunLoggedAsync(Path.Combine(venv, "Scripts", "python.exe"), log, ["-m", "pip", "install", "--disable-pip-version-check", .. PipArgs(root)!]) is (0, _))
            return null;
        try { Directory.Delete(venv, true); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        return "Basalt's Python packages didn't install: " + LastLine(log);
    }

    private static async Task<(int Code, string Output)> RunLoggedAsync(string file, string log, string[] args)
    {
        var info = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);
        string output;
        int code;
        try
        {
            using var process = Process.Start(info)!;
            var (stdout, stderr) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
            await process.WaitForExitAsync();
            (output, code) = (await stdout + await stderr, process.ExitCode);
        }
        catch (Exception x) when (x is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { (output, code) = (x.Message + "\n", -1); }
        try { File.AppendAllText(log, $"> {file} {string.Join(' ', args)}\n{output}"); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        return (code, output);
    }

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
        "inkling2" => new() { Kv = "int8", Spec = 4, Vision = true },
        _ => null,
    };

    // The effort levels of a pack with no chat template section, whose format Basalt renders in code (serve/models/<arch>.py:
    // the levels it takes and its default); null: an arch with a template, or unknown. Off is reasoning_effort "none".
    // ponytail: per-arch list; extend it when Basalt adds a template-less model.
    public static (string[] Levels, string? Default)? CodeEfforts(string? arch) => arch switch
    {
        "mistral5" => (["low", "high", "max"], "high"), // medium runs as high, none as low
        "museglimmer" => (["off", "low", "medium", "high", "xhigh"], "xhigh"),
        _ => null,
    };

    // Basalt 0.7.3's per-family options: Table I/O (--ple-io: the n-gram table's rows read from the SSD, or locked in RAM) for the
    // packs with one (Qwen4-35B-A3B, DeepSeek, Hy4); Drafter (--drafter) for Qwen4-35B-A3B; Learn expert placement
    // (--expert-profile-save) and Relaxed drafting for Flash Next. A pack they don't apply to is never passed them (ServeArgs).
    public static bool FlashNext(string? arch, string name) => arch == "qwen4exp" && name.Contains("Flash-Next", StringComparison.OrdinalIgnoreCase);
    public static bool TakesDrafter(string? arch, string name) => arch == "qwen4exp" && !FlashNext(arch, name);
    public static bool TakesTableIo(string? arch, string name) => arch is "deepseek41" or "hy4flash" || TakesDrafter(arch, name);
    public static readonly string[] PleIos = ["direct", "ram"], Drafters = ["", "dflash2", "mtp", "dmtp"]; // "": the engine's own
    // Where a pack's learned expert placement is kept: <profiles>\<pack name>.prof
    public static string ProfileFile(string profiles, string pack) => Path.Combine(profiles, PackName(pack) + ".prof");

    // The --kv formats each architecture's adapter takes (src/models/*: the rest are refused at the flags); an unknown or
    // unreadable pack is offered them all.
    public static readonly string[] KvAll = ["fp16", "fp8", "int8", "nvfp4", "k8v4", "k8v5"];
    // Basalt 0.8.0 refuses --kv q4_0 (it was a second spelling of nvfp4, the same packed block): a choice saved before it runs as nvfp4.
    public static string KvChoice(string kv) => kv == "q4_0" ? "nvfp4" : kv;
    private static readonly Dictionary<string, string[]> KvByArch = new()
    {
        ["qwen4exp"] = ["fp16", "int8", "nvfp4", "k8v4", "k8v5"],
        ["qwen35"] = ["fp16", "int8", "nvfp4", "k8v5"], ["qwen35moe"] = ["fp16", "int8", "nvfp4", "k8v5"],
        ["inkling2"] = ["fp16", "fp8", "int8", "nvfp4"],
        ["gemma4"] = ["fp16", "fp8"], ["hy4flash"] = ["fp16", "fp8"],
        ["deepseek41"] = ["fp8", "fp16"], ["ernie55"] = ["fp8", "fp16"],
    };
    public static string[] KvFormats(string? arch) => arch is not null && KvByArch.TryGetValue(arch, out var kv) ? kv : KvAll;

    // The pack's general.architecture: the header's section table, then the meta section's JSON (a few MB, never the weights),
    // as tools/model_file.py writes them. Cached per path; null when it can't be read.
    private static readonly Dictionary<string, (string? Arch, bool Tower)> Arches = new(StringComparer.OrdinalIgnoreCase);
    public static string? PackArch(string pack) => PackMeta(pack).Arch;
    // Tower: the vision tower stored with the text tensors (Mistral 5, Muse Glimmer): gguf_kv's `<arch>.vision.block_count`,
    // the key Basalt's serve/models read.
    private static (string? Arch, bool Tower) PackMeta(string pack)
    {
        lock (Arches)
        {
            if (Arches.TryGetValue(pack, out var known))
                return known;
            string? arch = null;
            var keys = new HashSet<string>();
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
                                if (json.TokenType == JsonTokenType.PropertyName && json.CurrentDepth == 2)
                                {
                                    var key = json.GetString()!;
                                    if (key == "general.architecture" && arch is null)
                                        arch = json.Read() && json.TokenType == JsonTokenType.String ? json.GetString() : null;
                                    else
                                        keys.Add(key);
                                }
                        }
                        break;
                    }
                }
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException or JsonException) { }
            return Arches[pack] = (arch, arch is not null && keys.Contains(arch + ".vision.block_count"));
        }
    }

    // The pack's chat template: its `tokenizer/chat_template.jinja` section (the header's section table, then that section only).
    // Cached per path; null when there is none or it can't be read (another PC's pack).
    private static readonly Dictionary<string, string?> Templates = new(StringComparer.OrdinalIgnoreCase);
    public static string? PackTemplate(string pack)
    {
        lock (Templates)
        {
            if (Templates.TryGetValue(pack, out var known))
                return known;
            string? template = null;
            try
            {
                using var file = File.OpenRead(pack);
                using var r = new BinaryReader(file);
                if (r.ReadBytes(8).AsSpan().SequenceEqual("BASALTMF"u8) && r.ReadUInt32() == 2)
                {
                    var count = r.ReadUInt32();
                    file.Position = 64;
                    for (var i = 0; i < count && i < 511; i++)
                    {
                        var name = Encoding.UTF8.GetString(r.ReadBytes(64)).TrimEnd('\0');
                        var (offset, size) = (r.ReadInt64(), r.ReadInt64());
                        r.ReadBytes(48);
                        if (name != "tokenizer/chat_template.jinja")
                            continue;
                        if (size is > 0 and < 4 << 20)
                        {
                            file.Position = offset;
                            template = Encoding.UTF8.GetString(r.ReadBytes((int)size));
                        }
                        break;
                    }
                }
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException) { }
            return Templates[pack] = template;
        }
    }

    // Whether the pack can read pictures: the `vision/mmproj` section Basalt's --vision reads (a loose mmproj file beside
    // the pack is ignored, and the server refuses the model), or a tower stored with the text tensors (PackMeta). The section
    // check is not cached, since a projector can be added to a pack. null when it can't be read (another PC's pack).
    public static bool? PackVision(string pack) => PackHas(pack, "vision/mmproj") is var section && section is false && PackMeta(pack).Tower ? true : section;

    // Whether the pack's section table names this section (dmtp: the drafter Drafter's DMTP needs); null when it can't be read.
    // The pack section each --drafter needs: the DFlash 2 block drafter, the MTP head (mtp/dense, ...), the DMTP block drafter.
    public static string DrafterSection(string drafter) => drafter == "mtp" ? "mtp/dense" : drafter;

    public static bool? PackHas(string pack, string section)
    {
        try
        {
            using var file = File.OpenRead(pack);
            using var r = new BinaryReader(file);
            if (!r.ReadBytes(8).AsSpan().SequenceEqual("BASALTMF"u8) || r.ReadUInt32() != 2)
                return null;
            var count = r.ReadUInt32();
            file.Position = 64;
            for (var i = 0; i < count && i < 511; i++)
            {
                if (Encoding.UTF8.GetString(r.ReadBytes(64)).TrimEnd('\0') == section)
                    return true;
                r.ReadBytes(64); // offset, size, SHA-256
            }
            return false;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    // A pack of a header and a meta section (general.architecture `arch`), with an empty vision/mmproj section when `vision`
    // and `<arch>.vision.block_count` in the meta when `tower`: the self-test's and --basalt-smoke's.
    internal static void WriteTestPack(string path, string arch, bool vision = false, string? template = null, bool dmtp = false, bool tower = false)
    {
        var meta = Encoding.UTF8.GetBytes("{\"format\":\"basalt\",\"gguf_kv\":{\"general.architecture\":\"" + arch + "\"" +
            (tower ? ",\"" + arch + ".vision.block_count\":24" : "") + "}}");
        var sections = new List<(string Name, byte[] Data)> { ("meta", meta) };
        if (vision)
            sections.Add(("vision/mmproj", []));
        if (dmtp)
            sections.Add(("dmtp", []));
        if (template is not null)
            sections.Add(("tokenizer/chat_template.jinja", Encoding.UTF8.GetBytes(template)));
        long data = 64 + 128 * sections.Count; // after the 64-byte header and the 128-byte entries
        using var w = new BinaryWriter(File.Create(path));
        w.Write("BASALTMF"u8);
        w.Write(2u);
        w.Write((uint)sections.Count);
        w.Write(data + sections.Sum(x => (long)x.Data.Length));
        w.Write(new byte[40]);
        var at = data;
        foreach (var (section, bytes) in sections)
        {
            var name = new byte[64];
            Encoding.UTF8.GetBytes(section).CopyTo(name, 0);
            w.Write(name);
            w.Write(at);
            w.Write((long)bytes.Length);
            w.Write(new byte[48]);
            at += bytes.Length;
        }
        foreach (var (_, bytes) in sections)
            w.Write(bytes);
    }

    public static string[] ServeArgs(string pack, int port, int context, bool vision, bool oneAtATime, string kv = "int8", int spec = 4, int ramReserve = DefaultRamReserve, int kvResident = 0, int residentGib = 0, int vramReserve = 0, string? refusalFile = null,
        string? arch = null, string pleIo = "direct", string drafter = "", bool learnPlacement = false, string? profiles = null, bool relaxedDrafting = false)
    {
        // --fit-max-tokens: a max_tokens over the room the prompt leaves is shortened to it, not refused with a 400
        var args = new List<string> { "serve", "--model", pack, "--port", port.ToString(), "--max-context", context.ToString(), "--kv", KvAll.Contains(KvChoice(kv)) ? KvChoice(kv) : "int8", "--fit-max-tokens" };
        if (kvResident > 0)
            args.AddRange(["--kv-resident", kvResident.ToString()]);
        args.AddRange(["--max-running", oneAtATime ? "1" : MaxReplies.ToString()]); // Single or Multi; since 0.7.2 none also means 1
        if (spec > 0)
            args.AddRange(["--spec", spec.ToString()]);
        args.AddRange(["--vision", vision ? "dynamic" : "off", "--ram-reserve-mib", (ramReserve >= 0 ? ramReserve : DefaultRamReserve).ToString()]);
        if (residentGib > 0)
            args.AddRange(["--resident-budget-gib", residentGib.ToString()]);
        if (vramReserve > 0) // room for the desktop's VRAM to grow after the load, so the elastic KV still finds some
            args.AddRange(["--vram-reserve-mib", vramReserve.ToString()]);
        // Uncensored: the refusal direction projected out of every layer (Flash Next only). Basalt 0.12's --adapter, which
        // replaced --control-vector-scaled / --cvec-mode / --cvec-dir; options follow commas, so a path with a comma would not parse.
        // ponytail: no version check, an engine before 0.12 refuses the flag; gate on its version if old engines must keep the switch
        if (refusalFile is not null)
            args.AddRange(["--adapter", refusalFile.Replace('\\', '/') + ",scale=1.0,mode=project"]);
        // arch: the pack's (PackArch); an option its family doesn't take is left out
        var name = PackName(pack);
        if (pleIo == "ram" && TakesTableIo(arch, name))
            args.AddRange(["--ple-io", "ram"]);
        if (drafter is "dflash2" or "mtp" or "dmtp" && TakesDrafter(arch, name) && PackHas(pack, DrafterSection(drafter)) != false) // a pack without it is refused at start
            args.AddRange(["--drafter", drafter]);
        if (learnPlacement && profiles is not null && FlashNext(arch, name)) // saved every 10 minutes and on exit; the next start places from it
        {
            var file = ProfileFile(profiles, pack);
            args.AddRange(["--expert-profile-save", file]);
            if (File.Exists(file))
                args.AddRange(["--expert-profile", file]);
        }
        if (relaxedDrafting && FlashNext(arch, name))
            args.Add("--relaxed-drafting"); // its value is optional (a threshold in (0, 1]); "true" is refused as an unknown argument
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

    // The slots Basalt started (/metrics' live.slots.total; it may start fewer than --max-running asks); 1 when unreadable.
    public static int SlotsFrom(string metricsJson)
    {
        try { return JsonNode.Parse(metricsJson)?["live"]?["slots"]?["total"]?.GetValue<int>() is > 0 and var n ? n : 1; }
        catch (Exception x) when (x is JsonException or InvalidOperationException or FormatException) { return 1; }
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

    // After a stop, Windows takes several seconds to hand back the RAM the last server had page-locked (Flash Next: up to 39 GiB).
    // A start that plans its experts' RAM copy before then copies less and reads the rest from the SSD, slow until restarted. So a
    // start soon after a stop (RecentStop) waits until free RAM stops climbing: less than SettleStep over a SettleWindow, at most
    // MaxSettle. FreeRam is the seam the self-test and --basalt-smoke replace.
    public static Func<long> FreeRam = SystemStats.AvailableRam;
    public static TimeSpan RecentStop = TimeSpan.FromSeconds(60), SettleWindow = TimeSpan.FromSeconds(1.5), MaxSettle = TimeSpan.FromSeconds(15);
    public const long SettleStep = 256L << 20;

    // The seconds waited.
    public static async Task<double> SettleRamAsync()
    {
        var started = DateTime.UtcNow;
        var last = FreeRam();
        while (DateTime.UtcNow - started < MaxSettle)
        {
            await Task.Delay(SettleWindow).ConfigureAwait(false); // off the UI thread: the self-test waits on it there
            var free = FreeRam();
            if (free - last < SettleStep)
                break;
            last = free;
        }
        return (DateTime.UtcNow - started).TotalSeconds;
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
        Assert(on == @"serve --model W:\m\a b.basalt --port 8090 --max-context 131072 --kv int8 --fit-max-tokens --max-running 1 --spec 4 --vision dynamic --ram-reserve-mib 4096", "the serve args: " + on);
        var off = string.Join(' ', ServeArgs(@"W:\m\a b.basalt", 8090, 131072, false, false));
        Assert(off == @"serve --model W:\m\a b.basalt --port 8090 --max-context 131072 --kv int8 --fit-max-tokens --max-running 5 --spec 4 --vision off --ram-reserve-mib 4096", "the serve args, vision off, Multi: " + off);
        var fp8 = string.Join(' ', ServeArgs(@"W:\m\a b.basalt", 8090, 98304, true, true, "fp8", 0));
        Assert(fp8 == @"serve --model W:\m\a b.basalt --port 8090 --max-context 98304 --kv fp8 --fit-max-tokens --max-running 1 --vision dynamic --ram-reserve-mib 4096", "the serve args, kv fp8, spec 0: " + fp8);
        var bogus = string.Join(' ', ServeArgs("p", 1, 2, false, false, "bogus", 2));
        Assert(bogus == "serve --model p --port 1 --max-context 2 --kv int8 --fit-max-tokens --max-running 5 --spec 2 --vision off --ram-reserve-mib 4096", "an unknown kv is int8: " + bogus);
        Assert(SlotsFrom("""{"live":{"slots":{"total":3,"active":0}}}""") == 3 && SlotsFrom("{}") == 1 && SlotsFrom("nope") == 1, "the slot count from /metrics");
        var ram = string.Join(' ', ServeArgs("p", 1, 2, false, false, "int8", 0, 10240));
        Assert(ram.EndsWith("--ram-reserve-mib 10240") && ServeArgs("p", 1, 2, false, false, "int8", 0, 0)[^1] == "0"
            && ServeArgs("p", 1, 2, false, false, "int8", 0, -1)[^1] == "4096", "the ram reserve: " + ram);
        var resident = string.Join(' ', ServeArgs("p", 1, 131072, false, true, "int8", 4, 0, 32768, 32));
        Assert(resident == "serve --model p --port 1 --max-context 131072 --kv int8 --fit-max-tokens --kv-resident 32768 --max-running 1 --spec 4 --vision off --ram-reserve-mib 0 --resident-budget-gib 32", "kv resident: " + resident);
        Assert(string.Join(' ', ServeArgs("p", 1, 2, false, false, "int8", 0, 0, 0, 0, 1536)).EndsWith("--vram-reserve-mib 1536") && !string.Join(' ', ServeArgs("p", 1, 2, false, false)).Contains("vram"), "the vram reserve");
        Assert(ServeArgs(@"W:\m\a b.basalt", 8090, 131072, true, true)[2] == @"W:\m\a b.basalt", "the pack is one argument");
        var unc = ServeArgs("p", 1, 2, false, false, refusalFile: @"W:\m s\Flash-Next-refusal-direction.gguf");
        Assert(string.Join('|', unc).EndsWith("|--ram-reserve-mib|4096|--adapter|W:/m s/Flash-Next-refusal-direction.gguf,scale=1.0,mode=project")
            && unc.Length == ServeArgs("p", 1, 2, false, false).Length + 2 && !ServeArgs("p", 1, 2, false, false).Any(a => a.StartsWith("--adapter")),
            "the Uncensored flags: " + string.Join(' ', unc));

        Assert(Defaults("qwen4exp", "Qwen3.8-Flash-Next-IQ3") is { Kv: "int8", KvResident: 32768, RamReserve: 0, ResidentGib: 35, Spec: 4, OneAtATime: true }
            && Defaults("qwen4exp", "Qwen4-35B") is { Kv: "int8", KvResident: 32768, RamReserve: 4096, ResidentGib: 0, Spec: 12, OneAtATime: true }
            && Defaults("inkling2", "Inkling") is { Kv: "int8", Spec: 4, Vision: true } && Defaults(null, "x") is null && Defaults("gemma4", "g") is null, "the family defaults");
        Assert(ServeArgs("p", 1, 2, false, false, "k8v5")[8] == "k8v5" && ServeArgs("p", 1, 2, false, false, "q4_0")[8] == "nvfp4", "the 4- and 5-bit kv formats pass; a saved q4_0 runs as nvfp4");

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

            // A release zip's Basalt: bin\basalt.exe first, else the 1.0.1 zip's components\Basalt\basalt.exe.
            var zip = Path.Combine(tmp, "zip");
            Directory.CreateDirectory(Path.Combine(zip, @"components\Basalt\bin"));
            File.WriteAllText(Path.Combine(zip, "components", BundledExe), "");
            Assert(Bundled(zip) == Path.Combine(zip, "components", BundledExe), "the old bundled spot");
            File.WriteAllText(Path.Combine(zip, "components", BundledBinExe), "");
            Assert(Bundled(zip) == Path.Combine(zip, "components", BundledBinExe) && Bundled(tmp) is null, "the bundled bin\\basalt.exe first");
            // First start: a root with serve\server.py and requirements.txt but no .venv needs its Python set up.
            var root = Path.Combine(zip, @"components\Basalt");
            var exe = Path.Combine(root, @"bin\basalt.exe");
            Directory.CreateDirectory(Path.Combine(root, "serve"));
            File.WriteAllText(Path.Combine(root, @"serve\server.py"), "");
            Assert(!NeedsPythonSetup(exe), "no package list: left alone");
            File.WriteAllText(Path.Combine(root, "pyproject.toml"), "[project]\nname = \"basalt\"\ndependencies = [\n    \"numpy==2.5.3\",\n    \"pyyaml==6.0.3\",      # gguf-py's\n]\n\n[dependency-groups]\ntest = [\n    \"pytest==9.1.1\",\n]\n");
            Assert(NeedsPythonSetup(exe) && PipArgs(root) is ["numpy==2.5.3", "pyyaml==6.0.3"], "a 0.8.0 release root installs pyproject's pins: " + string.Join(' ', PipArgs(root) ?? []));
            File.WriteAllText(Path.Combine(root, "requirements.txt"), "");
            Assert(NeedsPythonSetup(exe) && PipArgs(root) is ["-r", _], "an older release root installs requirements.txt");
            Directory.CreateDirectory(Path.Combine(root, @".venv\Scripts"));
            File.WriteAllText(Path.Combine(root, @".venv\Scripts\python.exe"), "");
            Assert(!NeedsPythonSetup(exe) && !NeedsPythonSetup(@"C:\basalt.exe"), "a root with its .venv is left alone");
            var q = Path.Combine(tmp, "q.basalt");
            WriteTestPack(q, "qwen4exp");
            Assert(PackArch(q) == "qwen4exp" && PackArch(Path.Combine(tmp, "B.basalt")) is null && PackArch(Path.Combine(tmp, "missing.basalt")) is null && PackArch(log) is null, "the pack's architecture");
            Assert(!KvFormats(PackArch(q)).Contains("fp8") && KvFormats(PackArch(q)).Contains("int8") && KvFormats("inkling2").Contains("fp8") && KvFormats(null) == KvAll, "the kv formats a pack takes");
            // Image support: a vision/mmproj section in the pack; none, or no pack to read, is not.
            var v = Path.Combine(tmp, "v.basalt");
            WriteTestPack(v, "qwen4exp", vision: true);
            var t = Path.Combine(tmp, "t.basalt");
            WriteTestPack(t, "inkling2", vision: true, template: "{%- set effort_map = {\"none\": 0.0, \"low\": 0.2, \"max\": 0.99} -%}{{ reasoning_effort }}");
            Assert(PackTemplate(t)!.Contains("effort_map") && PackArch(t) == "inkling2" && PackVision(t) == true && PackTemplate(q) is null && PackTemplate(log) is null &&
                PackTemplate(Path.Combine(tmp, "missing.basalt")) is null, "the pack's chat template");
            Assert(PackVision(v) == true && PackArch(v) == "qwen4exp" && PackVision(q) == false && PackVision(Path.Combine(tmp, "missing.basalt")) is null && PackVision(log) is null,
                "the pack's vision projector: " + PackVision(v) + " " + PackVision(q));
            // A tower stored with the text tensors (Mistral 5, Muse Glimmer) reads pictures too.
            var m5 = Path.Combine(tmp, "m5.basalt");
            WriteTestPack(m5, "mistral5", tower: true);
            Assert(PackVision(m5) == true && PackArch(m5) == "mistral5", "a pack with its vision tower built in: " + PackVision(m5));
            // Its format is rendered in code (no template section): the efforts come from CodeEfforts.
            Assert(PackTemplate(m5) is null && CodeEfforts(PackArch(m5)) is { Levels: ["low", "high", "max"], Default: "high" } && CodeEfforts("qwen4exp") is null,
                "a template-less pack's efforts");

            // The refusal file: beside a Flash Next pack's folder (any case); none for another model, or with no file there.
            var fn = Path.Combine(tmp, "Qwen3.8-Flash-Next-IQ3_basalt", "Qwen3.8-Flash-Next-IQ3.basalt");
            Directory.CreateDirectory(Path.GetDirectoryName(fn)!);
            Assert(RefusalFile(fn) is null, "no refusal file yet");
            var rf = Path.Combine(tmp, "Huihui-Qwen3.8-FLASH-NEXT-Refusal-Direction-r.gguf");
            File.WriteAllText(rf, "");
            Assert(RefusalFile(fn) == rf && RefusalFile(Path.Combine(tmp, "Qwen4-35B_basalt", "Qwen4-35B.basalt")) is null, "the refusal file: " + RefusalFile(fn));

            // Table I/O and Drafter: Qwen4-35B-A3B (Table I/O also DeepSeek and Hy4); the defaults are left out.
            const string q4 = @"W:\m\Qwen4-35B-A3B.basalt", fnx = @"W:\m\Qwen3.8-Flash-Next-IQ3.basalt";
            string More(string pack, string? arch, string pleIo = "direct", string drafter = "", bool learn = false, string? profiles = null, bool relaxed = false) =>
                string.Join(' ', ServeArgs(pack, 1, 2, false, false, "int8", 0, arch: arch, pleIo: pleIo, drafter: drafter, learnPlacement: learn, profiles: profiles, relaxedDrafting: relaxed)[16..]); // after --ram-reserve-mib 4096
            Assert(More(q4, "qwen4exp", "ram") == "--ple-io ram" && More(@"W:\m\DS.basalt", "deepseek41", "ram") == "--ple-io ram" && More(@"W:\m\Hy.basalt", "hy4flash", "ram") == "--ple-io ram"
                && More(q4, "qwen4exp", "direct") == "" && More(fnx, "qwen4exp", "ram") == "" && More(@"W:\m\I.basalt", "inkling2", "ram") == "" && More(q4, null, "ram") == "",
                "Table I/O: " + More(q4, "qwen4exp", "ram") + " / " + More(fnx, "qwen4exp", "ram"));
            Assert(More(q4, "qwen4exp", drafter: "dflash2") == "--drafter dflash2" && More(q4, "qwen4exp", drafter: "mtp") == "--drafter mtp" && More(q4, "qwen4exp", drafter: "dmtp") == "--drafter dmtp"
                && More(q4, "qwen4exp") == "" && More(q4, "qwen4exp", drafter: "bogus") == "" && More(fnx, "qwen4exp", drafter: "mtp") == "" && More(@"W:\m\Hy.basalt", "hy4flash", drafter: "mtp") == "",
                "Drafter: " + More(q4, "qwen4exp", drafter: "mtp"));
            // Learn expert placement and Relaxed drafting: Flash Next only; --expert-profile once the learned file exists.
            var profiles = Path.Combine(tmp, "profiles");
            var prof = Path.Combine(profiles, "Qwen3.8-Flash-Next-IQ3.prof");
            Assert(More(fnx, "qwen4exp", learn: true, profiles: profiles) == "--expert-profile-save " + prof && More(fnx, "qwen4exp", profiles: profiles) == ""
                && More(q4, "qwen4exp", learn: true, profiles: profiles) == "" && More(fnx, "qwen4exp", learn: true) == "", "Learn expert placement, no file yet: " + More(fnx, "qwen4exp", learn: true, profiles: profiles));
            Directory.CreateDirectory(profiles);
            File.WriteAllText(prof, "");
            Assert(More(fnx, "qwen4exp", learn: true, profiles: profiles) == $"--expert-profile-save {prof} --expert-profile {prof}", "Learn expert placement, the file there: " + More(fnx, "qwen4exp", learn: true, profiles: profiles));
            Assert(More(fnx, "qwen4exp", relaxed: true) == "--relaxed-drafting" && More(fnx, "qwen4exp") == "" && More(q4, "qwen4exp", relaxed: true) == "" && More(fnx, null, relaxed: true) == "",
                "Relaxed drafting: " + More(fnx, "qwen4exp", relaxed: true));
            // DMTP is offered only for a pack with a dmtp section
            var dm = Path.Combine(tmp, "dm.basalt");
            WriteTestPack(dm, "qwen4exp", dmtp: true);
            Assert(string.Join(' ', ServeArgs(q, 1, 2, false, false, "int8", 0, arch: "qwen4exp", drafter: "mtp")).Contains("--drafter") == false && DrafterSection("mtp") == "mtp/dense",
                "a drafter the pack lacks is left out (Basalt refuses it at start)");
            Assert(PackHas(dm, "dmtp") == true && PackHas(q, "dmtp") == false && PackHas(Path.Combine(tmp, "missing.basalt"), "dmtp") is null, "the pack's dmtp section");
        }
        finally { Directory.Delete(tmp, true); }

        // A preset keeps Uncensored; one saved before it loads with it off.
        Assert(JsonSerializer.Deserialize<BasaltPreset>(JsonSerializer.Serialize(new BasaltPreset { Name = "u", Uncensored = true })) is { Uncensored: true }
            && JsonSerializer.Deserialize<BasaltPreset>("""{"Name":"old","Pack":"p","Vision":false}""") is { Uncensored: false, Vision: false }
            && JsonSerializer.Deserialize<AppSettings>("{}") is { BasaltUncensored: false }, "the presets' Uncensored");
        // ...and the 0.7.3 options; one saved before them loads with the defaults
        Assert(JsonSerializer.Deserialize<BasaltPreset>(JsonSerializer.Serialize(new BasaltPreset { PleIo = "ram", Drafter = "mtp", LearnPlacement = true, RelaxedDrafting = true }))
                is { PleIo: "ram", Drafter: "mtp", LearnPlacement: true, RelaxedDrafting: true }
            && JsonSerializer.Deserialize<BasaltPreset>("""{"Name":"old","Pack":"p","Kv":"int8","Spec":12}""") is { PleIo: "direct", Drafter: "", LearnPlacement: false, RelaxedDrafting: false }
            && JsonSerializer.Deserialize<AppSettings>("{}") is { BasaltPleIo: "direct", BasaltDrafter: "", BasaltLearnPlacement: false, BasaltRelaxedDrafting: false }, "the presets' 0.7.3 options");
        // SettleRam: waits while free RAM climbs by a step or more each window, stops once it levels; MaxSettle bounds a climb
        var (freeRam, window, most) = (FreeRam, SettleWindow, MaxSettle);
        try
        {
            (SettleWindow, MaxSettle) = (TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(5));
            var reads = new Queue<long>([10L << 30, 20L << 30, 30L << 30, (30L << 30) + 1, 99L << 30]);
            FreeRam = () => reads.Count > 0 ? reads.Dequeue() : 0;
            SettleRamAsync().GetAwaiter().GetResult();
            Assert(reads.Count == 1, $"settle stops once free RAM levels: {reads.Count} reads left");
            (MaxSettle, FreeRam) = (TimeSpan.FromMilliseconds(30), () => DateTime.UtcNow.Ticks * 1000);
            Assert(SettleRamAsync().GetAwaiter().GetResult() < 2, "settle gives up after MaxSettle");
        }
        finally { (FreeRam, SettleWindow, MaxSettle) = (freeRam, window, most); }
        Assert(PackName(@"W:\m\Qwen.basalt") == "Qwen" && Exe(" C:\\b\\basalt.exe ") == @"C:\b\basalt.exe", "the pack's name and the exe setting");
        var head = Strata.ForwardHead(["POST /basalt/v1/chat/completions HTTP/1.1", "Host: a", "Authorization: Bearer share"], "", Prefix);
        Assert(string.Join("|", head!) == "POST /v1/chat/completions HTTP/1.1|Host: a", "the forwarded head: " + string.Join("|", head!));
        Assert(Strata.ForwardHead(["GET /basalt/v1/../health HTTP/1.1", "Host: a"], "", Prefix) is null, "a target that could leave /v1/ is refused");

    }
}
