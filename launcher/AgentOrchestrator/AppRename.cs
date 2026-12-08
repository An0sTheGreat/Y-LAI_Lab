using System.IO;

namespace AgentOrchestrator;

// The app was renamed from Agent Orchestrator to Y-LAI Lab: the old exe hands its start to the new one, and the data folder
// moves once to %APPDATA%\Y-LAI Lab with a junction left at the old path (so anything holding the old path still works).
static class AppRename
{
    public const string NewName = "Y-LAI Lab", OldName = "Agent Orchestrator";

    // The sibling Y-LAI Lab.exe when this is the old Agent Orchestrator.exe and the new one is beside it; else null.
    public static string? ForwardTarget(string exePath, Func<string, bool> exists)
    {
        if (!Path.GetFileName(exePath).Equals(OldName + ".exe", StringComparison.OrdinalIgnoreCase))
            return null;
        var target = Path.Combine(Path.GetDirectoryName(exePath) ?? "", NewName + ".exe");
        return exists(target) ? target : null;
    }

    // The override when set; else the new folder, unless only the old one exists (a move that failed or has not run yet).
    public static string DataFolder(string appData, string? overrideDir, Func<string, bool> exists)
    {
        if (!string.IsNullOrEmpty(overrideDir))
            return overrideDir;
        string newDir = Path.Combine(appData, NewName), oldDir = Path.Combine(appData, OldName);
        return exists(newDir) || !exists(oldDir) ? newDir : oldDir;
    }

    // Once: the old folder moves whole to the new name (one rename, so never partly) and a junction takes its place. Any
    // failure is logged and this run keeps using the old folder (DataFolder); never throws.
    public static void Migrate(string appData, string? overrideDir, Action<Exception>? log = null)
    {
        if (!string.IsNullOrEmpty(overrideDir))
            return;
        string newDir = Path.Combine(appData, NewName), oldDir = Path.Combine(appData, OldName);
        try
        {
            var oldAttr = new DirectoryInfo(oldDir).Attributes; // -1 when nothing is at the old path at all; a junction (even a dangling one) has ReparsePoint
            if (Directory.Exists(newDir))
            {
                if ((int)oldAttr == -1 && File.Exists(Path.Combine(newDir, MovedMarker))) // moved by us earlier but the junction failed: retry it
                    MakeJunction(oldDir, newDir);
                return;
            }
            if (!Directory.Exists(oldDir) || oldAttr.HasFlag(FileAttributes.ReparsePoint))
                return;
            Directory.Move(oldDir, newDir);
            File.WriteAllText(Path.Combine(newDir, MovedMarker), "");
            MakeJunction(oldDir, newDir);
        }
        catch (Exception x) { if (log is null) App.LogCrash(x); else log(x); }
    }

    const string MovedMarker = "moved-from-agent-orchestrator";

    static void MakeJunction(string link, string target)
    {
        var mklink = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "/c", "mklink", "/J", link, target })
            mklink.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(mklink)!;
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new IOException($"mklink /J \"{link}\" \"{target}\" exited {process.ExitCode}");
    }

    public static void SelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("AppRename: " + what);
        }
        static Func<string, bool> Set(params string[] paths) => p => paths.Contains(p, StringComparer.OrdinalIgnoreCase);

        var dist = Set(@"C:\a\dist\Y-LAI Lab.exe");
        Check(ForwardTarget(@"C:\a\dist\Agent Orchestrator.exe", dist) == @"C:\a\dist\Y-LAI Lab.exe", "ForwardTarget: the old exe forwards to its sibling");
        Check(ForwardTarget(@"C:\a\dist\agent orchestrator.EXE", dist) == @"C:\a\dist\Y-LAI Lab.exe", "ForwardTarget: case-insensitive");
        Check(ForwardTarget(@"C:\a\dist\Y-LAI Lab.exe", dist) is null, "ForwardTarget: the new exe never forwards");
        Check(ForwardTarget(@"C:\a\dist\Agent Orchestrator.exe", Set()) is null, "ForwardTarget: no sibling, no forward");

        Check(DataFolder(@"C:\R", @"D:\x", Set()) == @"D:\x", "DataFolder: the override wins");
        Check(DataFolder(@"C:\R", null, Set(@"C:\R\Agent Orchestrator")) == @"C:\R\Agent Orchestrator", "DataFolder: only the old folder");
        Check(DataFolder(@"C:\R", "", Set(@"C:\R\Agent Orchestrator", @"C:\R\Y-LAI Lab")) == @"C:\R\Y-LAI Lab", "DataFolder: both, the new one");
        Check(DataFolder(@"C:\R", null, Set()) == @"C:\R\Y-LAI Lab", "DataFolder: neither, the new one");

        // Migrate on a real temp folder (never the user's %APPDATA%)
        var root = Path.Combine(Path.GetTempPath(), $"AppRename-test-{Guid.NewGuid():N}");
        string Old = Path.Combine(root, OldName), New = Path.Combine(root, NewName);
        try
        {
            Directory.CreateDirectory(Old);
            File.WriteAllText(Path.Combine(Old, "a.txt"), "kept");
            Migrate(root, null);
            Check(File.Exists(Path.Combine(New, "a.txt")), "Migrate: the data is in the new folder");
            Check(new DirectoryInfo(Old).Attributes.HasFlag(FileAttributes.ReparsePoint), "Migrate: a junction at the old path");
            Check(File.ReadAllText(Path.Combine(Old, "a.txt")) == "kept", "Migrate: the old path reads the same data");
            Migrate(root, null);
            Check(File.ReadAllText(Path.Combine(New, "a.txt")) == "kept" && new DirectoryInfo(Old).Attributes.HasFlag(FileAttributes.ReparsePoint),
                "Migrate: a second run changes nothing");
        }
        finally { App.DeleteSmokeData(root); } // removes the junction itself, not through it; retries while a just-deleted file is still pending
        root = Path.Combine(Path.GetTempPath(), $"AppRename-test-{Guid.NewGuid():N}");
        (Old, New) = (Path.Combine(root, OldName), Path.Combine(root, NewName));
        try
        {
            Directory.CreateDirectory(Old);
            Migrate(root, Path.Combine(root, "override"));
            Check(Directory.Exists(Old) && !Directory.Exists(New) && !new DirectoryInfo(Old).Attributes.HasFlag(FileAttributes.ReparsePoint),
                "Migrate: with an override nothing moves");
        }
        finally { App.DeleteSmokeData(root); }
        // only the new folder exists (the junction failed last time): it is retried
        root = Path.Combine(Path.GetTempPath(), $"AppRename-test-{Guid.NewGuid():N}");
        (Old, New) = (Path.Combine(root, OldName), Path.Combine(root, NewName));
        try
        {
            Directory.CreateDirectory(New);
            File.WriteAllText(Path.Combine(New, "a.txt"), "kept");
            Migrate(root, null);
            Check(!Directory.Exists(Old), "Migrate: a new folder we did not move gets no junction");
            File.WriteAllText(Path.Combine(New, MovedMarker), "");
            Migrate(root, null);
            Check(new DirectoryInfo(Old).Attributes.HasFlag(FileAttributes.ReparsePoint) && File.ReadAllText(Path.Combine(Old, "a.txt")) == "kept",
                "Migrate: the missing junction is retried");
        }
        finally { App.DeleteSmokeData(root); }
        // the move fails (a file in the old folder is open): the old folder stays, nothing is half done, and the old folder keeps being used
        root = Path.Combine(Path.GetTempPath(), $"AppRename-test-{Guid.NewGuid():N}");
        (Old, New) = (Path.Combine(root, OldName), Path.Combine(root, NewName));
        try
        {
            Directory.CreateDirectory(Old);
            using (new FileStream(Path.Combine(Old, "a.txt"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                Migrate(root, null, _ => { }); // not the real crash.log
            Check(Directory.Exists(Old) && !new DirectoryInfo(Old).Attributes.HasFlag(FileAttributes.ReparsePoint) && !Directory.Exists(New),
                "Migrate: a failed move leaves the old folder as it was");
            Check(DataFolder(root, null, Directory.Exists) == Old, "DataFolder: after a failed move the old folder is used");
        }
        finally { App.DeleteSmokeData(root); }
        // the old path is already a junction (elsewhere) and there is no new folder: nothing moves
        root = Path.Combine(Path.GetTempPath(), $"AppRename-test-{Guid.NewGuid():N}");
        (Old, New) = (Path.Combine(root, OldName), Path.Combine(root, NewName));
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "third"));
            MakeJunction(Old, Path.Combine(root, "third"));
            Migrate(root, null);
            Check(new DirectoryInfo(Old).Attributes.HasFlag(FileAttributes.ReparsePoint) && !Directory.Exists(New), "Migrate: a junction at the old path is left alone");
        }
        finally { App.DeleteSmokeData(root); }
    }
}
