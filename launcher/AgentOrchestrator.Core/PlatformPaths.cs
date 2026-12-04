using System.Collections;

namespace AgentOrchestrator;

public static class PlatformPaths
{
    // The launcher's data folder: AGENT_ORCHESTRATOR_DATA on both systems, else %APPDATA%\Agent Orchestrator (Windows) or
    // $XDG_DATA_HOME/y-lai-lab (default ~/.local/share/y-lai-lab).
    public static string DataRoot(IDictionary? env = null, bool? windows = null)
    {
        // without a table, the process's own (case-insensitive on Windows)
        string? Get(string k) => (env is null ? Environment.GetEnvironmentVariable(k) : env[k] as string) is { Length: > 0 } v ? v : null;
        if (Get("AGENT_ORCHESTRATOR_DATA") is { } over) return over;
        if (windows ?? OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Agent Orchestrator");
        return Path.Combine(Get("XDG_DATA_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share"), "y-lai-lab");
    }

    // A program's file name: ".exe" on Windows only.
    public static string Exe(string baseName, bool? windows = null) => (windows ?? OperatingSystem.IsWindows()) ? baseName + ".exe" : baseName;

    internal static void SelfTest()
    {
        void Check(bool ok, string what) { if (!ok) throw new InvalidOperationException("PlatformPaths: " + what); }
        var over = new Hashtable { ["AGENT_ORCHESTRATOR_DATA"] = "/o", ["XDG_DATA_HOME"] = "/x" };
        Check(DataRoot(over, true) == "/o" && DataRoot(over, false) == "/o", "the data override wins on both systems");
        Check(DataRoot(new Hashtable { ["XDG_DATA_HOME"] = "/x" }, false) == Path.Combine("/x", "y-lai-lab"), "XDG_DATA_HOME");
        var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "y-lai-lab");
        Check(DataRoot(new Hashtable(), false) == home && DataRoot(new Hashtable { ["XDG_DATA_HOME"] = "" }, false) == home, "the default under ~/.local/share");
        Check(DataRoot(new Hashtable(), true) == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Agent Orchestrator"), "the Windows root");
        Check(Exe("tailscale", false) == "tailscale" && Exe("tailscale", true) == "tailscale.exe", "executable names");
        if (OperatingSystem.IsWindows()) // the process's variables by any case, as Windows names them
        {
            var before = Environment.GetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA");
            try
            {
                Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", null);
                Environment.SetEnvironmentVariable("agent_orchestrator_data", @"C:\lower");
                Check(DataRoot() == @"C:\lower", "the data override in another case");
            }
            finally
            {
                Environment.SetEnvironmentVariable("agent_orchestrator_data", null);
                Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", before);
            }
        }
    }
}
