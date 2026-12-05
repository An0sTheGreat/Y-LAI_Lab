using System.Diagnostics;
using System.Text;

namespace AgentOrchestrator;

// A secret (an API key) as the value kept in keys.json. Windows: a base64 DPAPI blob for this Windows user (WindowsProtect and
// WindowsUnprotect, set by the Windows app at startup: DPAPI stays out of this library). Elsewhere: the desktop keyring through
// secret-tool (stored "secret-tool:<label>"), or without one a file only this user can read, <data>/secrets/<label> (stored "file:<label>").
public static class SecretStore
{
    internal static Func<byte[], byte[]>? WindowsProtect, WindowsUnprotect;

    // (args, stdin) -> (exit code, stdout) of secret-tool; -1 when it cannot be run. A seam for the self-test.
    internal static Func<string[], string?, (int Exit, string Out)> RunTool = Run;

    private const string Tool = "secret-tool:", OwnFile = "file:";

    public static string Protect(string label, string plain, bool? windows = null)
    {
        if (windows ?? OperatingSystem.IsWindows())
            return Convert.ToBase64String((WindowsProtect ?? throw new InvalidOperationException("DPAPI is not set up."))(Encoding.UTF8.GetBytes(plain)));
        if (RunTool(["store", $"--label=Y-LAI Lab {label}", "service", "y-lai-lab", "key", label], plain).Exit == 0)
            return Tool + label;
        var path = SecretFile(label);
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.WriteAllText(path, plain);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return OwnFile + label;
    }

    // The secret; null when it is missing, another Windows user's, or damaged. A named value is looked up by the label it names
    // (a rename whose re-store failed keeps the old one), not the caller's.
    public static string? Unprotect(string label, string stored, bool? windows = null)
    {
        if (stored.StartsWith(Tool, StringComparison.Ordinal))
            return RunTool(["lookup", "service", "y-lai-lab", "key", stored[Tool.Length..]], null) is (0, var found) ? found.TrimEnd('\r', '\n') : null;
        if (stored.StartsWith(OwnFile, StringComparison.Ordinal))
            return SecretFile(stored[OwnFile.Length..]) is var file && File.Exists(file) ? File.ReadAllText(file) : null;
        if (!(windows ?? OperatingSystem.IsWindows()))
            return null; // a DPAPI blob off Windows
        try
        {
            return Encoding.UTF8.GetString((WindowsUnprotect ?? throw new InvalidOperationException("DPAPI is not set up."))(Convert.FromBase64String(stored)));
        }
        catch (Exception x) when (x is System.Security.Cryptography.CryptographicException or FormatException)
        {
            return null;
        }
    }

    // Deletes the keyring entry or file a stored value names; a DPAPI blob has nothing outside keys.json.
    public static void Forget(string stored, bool? windows = null)
    {
        if (stored.StartsWith(Tool, StringComparison.Ordinal))
            RunTool(["clear", "service", "y-lai-lab", "key", stored[Tool.Length..]], null);
        else if (stored.StartsWith(OwnFile, StringComparison.Ordinal))
            File.Delete(SecretFile(stored[OwnFile.Length..]));
    }

    // The file a stored "file:<label>" value names; null for any other value.
    internal static string? FileOf(string stored) => stored.StartsWith(OwnFile, StringComparison.Ordinal) ? SecretFile(stored[OwnFile.Length..]) : null;

    // A stored value that names its secret ("secret-tool:…", "file:…"); a DPAPI blob is base64, which has no ':'.
    internal static bool Named(string stored) => stored.Contains(':');

    // The label escaped to one file name: no '/', and never "." or "..".
    private static string SecretFile(string label)
    {
        var name = Uri.EscapeDataString(label);
        if (name is "" or "." or "..")
            throw new ArgumentException("A secret's label cannot be empty, \".\" or \"..\".");
        return Path.Combine(AppSettings.DataRoot, "secrets", name);
    }

    private static (int, string) Run(string[] args, string? stdin)
    {
        try
        {
            var info = new ProcessStartInfo("secret-tool") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args)
                info.ArgumentList.Add(a);
            using var process = Process.Start(info);
            if (process is null)
                return (-1, "");
            if (stdin is not null)
                process.StandardInput.Write(stdin);
            process.StandardInput.Close();
            var output = process.StandardOutput.ReadToEndAsync();
            if (process.WaitForExit(60_000)) // a keyring unlock prompt waits for the user
                return (process.ExitCode, output.GetAwaiter().GetResult());
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { } // it exited meanwhile
            return (-1, "");
        }
        catch (Exception x) when (x is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return (-1, ""); } // no secret-tool
    }

    internal static void SelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException($"SecretStore self-test failed: {what}");
        }
        var (runBefore, dataBefore) = (RunTool, Environment.GetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA"));
        var area = Path.Combine(Path.GetTempPath(), $"AgentOrchestrator-secrets-{Guid.NewGuid():N}");
        try
        {
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", area);

            // SecretStore_UsesSecretTool: a keyring that takes the key; lookup returns what it holds
            var calls = new List<(string[] Args, string? Stdin)>();
            RunTool = (args, stdin) => { calls.Add((args, stdin)); return (0, args[0] == "lookup" ? "sk-from-keyring\n" : ""); };
            var stored = Protect("openrouter", "sk-or-1", windows: false);
            Check(stored == "secret-tool:openrouter" && calls is [{ Stdin: "sk-or-1" } store] &&
                  store.Args.SequenceEqual(["store", "--label=Y-LAI Lab openrouter", "service", "y-lai-lab", "key", "openrouter"]), "store through secret-tool");
            Check(Unprotect("openrouter", stored, windows: false) == "sk-from-keyring" &&
                  calls[^1].Args.SequenceEqual(["lookup", "service", "y-lai-lab", "key", "openrouter"]), "lookup through secret-tool");
            RunTool = (_, _) => (1, "");
            Check(Unprotect("openrouter", stored, windows: false) is null, "a key missing from the keyring");

            // SecretStore_FallsBackToFile: no keyring, a file only this user reads
            stored = Protect("openrouter", "sk-or-2", windows: false);
            var file = Path.Combine(area, "secrets", "openrouter");
            Check(stored == "file:openrouter" && File.ReadAllText(file) == "sk-or-2" && Unprotect("openrouter", stored, windows: false) == "sk-or-2", "the file fallback");
            if (!OperatingSystem.IsWindows())
                Check(File.GetUnixFileMode(file) == (UnixFileMode.UserRead | UnixFileMode.UserWrite) &&
                      File.GetUnixFileMode(Path.GetDirectoryName(file)!) == (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute), "the file is 0600 in a 0700 folder");
            Check(Unprotect("gone", "file:gone", windows: false) is null && Unprotect("x", "AAAA", windows: false) is null, "a missing file, a DPAPI blob off Windows");
            // a value is found by the label it names, whatever the caller calls it now (a rename whose re-store failed)
            Check(Unprotect("renamed", "file:openrouter", windows: false) == "sk-or-2", "a file value by its stored label");
            RunTool = (args, _) => (0, args is ["lookup", .., "old"] ? "sk-old\n" : "");
            Check(Unprotect("new", "secret-tool:old", windows: false) == "sk-old", "a keyring value by its stored label");
            RunTool = (_, _) => (1, "");
            Check(Protect("A/../b", "x", windows: false) == "file:A/../b" && File.Exists(Path.Combine(area, "secrets", "A%2F..%2Fb")), "a label is one file name");
            // SecretStore_Forget: a keyring entry is cleared, a file deleted, a DPAPI blob left alone
            calls.Clear();
            RunTool = (args, stdin) => { calls.Add((args, stdin)); return (0, ""); };
            Forget("secret-tool:ao KEY/x", windows: false);
            Check(calls is [{ Stdin: null } clear] && clear.Args.SequenceEqual(["clear", "service", "y-lai-lab", "key", "ao KEY/x"]), "forget clears the keyring entry");
            Forget("file:openrouter", windows: false);
            Check(!File.Exists(file), "forget deletes the file");
            Forget("file:openrouter", windows: false);
            Forget("AAAA", windows: false);
            Check(calls.Count == 1, "forget of a blob or a missing file runs nothing");
            RunTool = (_, _) => (1, "");
            try { Protect("..", "x", windows: false); throw new InvalidOperationException("SecretStore self-test failed: \"..\" was a file name"); } catch (ArgumentException) { }
        }
        finally
        {
            RunTool = runBefore;
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", dataBefore);
            try { Directory.Delete(area, true); } catch (IOException) { }
        }
    }
}
