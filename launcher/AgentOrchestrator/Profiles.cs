using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// Local and Synced profiles (SYNCED-BUILD.md): each mode's own setup, kept in <data>\profiles\<mode>.json as
// {"schema":1,"settings":{...},"workers":{...}}. Settings are AppSettings as Save writes them, less the DeviceOnly members,
// which stay with this PC whatever the mode.
internal static class Profiles
{
    // AppSettings members a profile never holds. A new member holding a path, window or UI layout, hardware, or connection
    // detail goes here; anything else belongs to the profile.
    public static readonly HashSet<string> DeviceOnly =
    [
        "WindowLeft", "WindowTop", "WindowWidth", "WindowHeight", "WindowMaximized", "DetailsWidth", "SidebarCollapsed",
        "LastProject", "LastConversation", "SelectedWorker",
        "ModelsFolder", "ImageModelsFolder", "HubDownloadFolder",
        "ShareModels", "ShareHost", "LocalApi", "LocalApiPort", "WebAppOn", "WebAppPort",
        "Microphone", "CallMicMode", "PushToTalkKey",
        "ComputerApps",
        "StrataCommand", "StrataDataDir", "StrataProjectionFile",
        "BrowserUrl", "BrowserOpen",
        "FeedsSyncedHost", "FeedsFetchedUtc", "SkillsSyncedHost", "SkillsSynced",
        "LoadSeconds", "RemoteHelpShown", "Once",
        "MultiModel", "HubFitsGpu", // hardware: how many models this PC's GPU holds, and which fit it
        "ImageParts", "ImageLoras", // the image files picked on this PC (text encoders, LoRAs)
        "Tts", "CustomVoices", "TtsStudio", "ChatterboxVoices",
        "SyncMode",
        "SidebarSectionsCollapsed", "TodoCollapsed",
        // the profile picture is a path; name and picture sync as the "profile" record (SettingsRecords.OwnRecord, MainWindow.SyncApply.cs)
        "ProfilePicture",
        // this device's command sandbox and computer use: tools run here in Synced mode, so another PC never loosens them
        "FullAccess", "SuperAccess", "SandboxNetwork", "CommandPermissions", "ComputerUse",
    ];

    public static string Folder => Path.Combine(AppSettings.DataRoot, "profiles");
    public static string PathOf(string profile) => Path.Combine(Folder, profile + ".json");
    // A mode's own memory, skills and Knowledge feeds while another mode runs (SwapStores). <data>\sync\skills-here.json is not
    // among them: it describes the Synced skills folder, and Local never scans, so it stays with Synced.
    public static string StoreFolder(string profile) => Path.Combine(Folder, profile);

    // The live stores (<data>\skills, memory.db with its -wal and -shm, feeds.json) go into StoreFolder(from), and StoreFolder(to)'s
    // take their place; a `to` with no StoreFolder yet starts as a copy of the outgoing ones. All or nothing: a step that fails (a
    // memory.db held open by an engine) moves everything back and returns the problem. null: swapped.
    public static string? SwapStores(string dataRoot, string learning, string from, string to)
    {
        if (from == to)
            return null;
        string[] live = [Path.Combine(dataRoot, "skills"), Path.Combine(learning, "feeds.json"),
            .. new[] { "", "-wal", "-shm" }.Select(end => Path.Combine(learning, "memory.db" + end))];
        var (outgoing, incoming) = (StoreFolder(from), StoreFolder(to));
        static string In(string folder, string path) => Path.Combine(folder, Path.GetFileName(path));
        static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
        static void Move(string source, string target)
        {
            if (Directory.Exists(source))
                Directory.Move(source, target);
            else
                File.Move(source, target);
        }
        static void Copy(string source, string target)
        {
            if (File.Exists(source))
            {
                File.Copy(source, target);
                return;
            }
            Directory.CreateDirectory(target);
            foreach (var entry in Directory.EnumerateFileSystemEntries(source))
                Copy(entry, Path.Combine(target, Path.GetFileName(entry)));
        }

        if (live.FirstOrDefault(p => Exists(p) && Exists(In(outgoing, p))) is { } clash)
            return $"{In(outgoing, clash)} is in the way: move it out of {outgoing}, then switch";
        var first = !Directory.Exists(incoming);
        var madeOutgoing = !Directory.Exists(outgoing);
        var done = new List<(string Source, string Target)>();
        try
        {
            if (first) // a first `to` starts as a copy: the outgoing stores stay whole, moved below like any other switch
                foreach (var p in live.Where(Exists))
                    Copy(p, In(incoming, p));
            Directory.CreateDirectory(incoming);
            Directory.CreateDirectory(outgoing);
            Directory.CreateDirectory(learning);
            foreach (var p in live.Where(Exists))
            {
                Move(p, In(outgoing, p));
                done.Add((p, In(outgoing, p)));
            }
            foreach (var p in live.Where(p => Exists(In(incoming, p))))
            {
                Move(In(incoming, p), p);
                done.Add((In(incoming, p), p));
            }
            return null;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            var (problem, back) = (x.Message, true);
            done.Reverse();
            foreach (var (source, target) in done)
            {
                try { Move(target, source); }
                catch (Exception y) when (y is IOException or UnauthorizedAccessException) { (problem, back) = ($"{problem}; {target} could not be moved back to {source}: {y.Message}", false); }
            }
            try
            {
                if (first && back && Directory.Exists(incoming)) // only the copy made above, its originals all back in place
                    LauncherLogic.Recycle(incoming);
                if (madeOutgoing && Directory.Exists(outgoing) && !Directory.EnumerateFileSystemEntries(outgoing).Any())
                    Directory.Delete(outgoing);
            }
            catch (Exception y) when (y is IOException or UnauthorizedAccessException) { }
            return problem;
        }
    }

    public static JsonObject Strip(JsonObject settings)
    {
        var copy = settings.DeepClone().AsObject();
        foreach (var name in DeviceOnly)
            copy.Remove(name);
        return copy;
    }

    // The profile's settings with this PC's device-only members (from current) in place of any it carries.
    public static JsonObject Overlay(JsonObject current, JsonObject profile)
    {
        var merged = Strip(profile);
        foreach (var name in DeviceOnly)
            if (current.TryGetPropertyValue(name, out var value))
                merged[name] = value?.DeepClone();
        return merged;
    }

    // Atomic: a temp file, then moved over the profile. Device-only members are left out whatever the caller passes.
    public static void Write(string path, JsonObject settings, WorkerPreset workers)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var file = new JsonObject { ["schema"] = 1, ["settings"] = Strip(settings), ["workers"] = JsonSerializer.SerializeToNode(workers) };
        File.WriteAllText(path + ".tmp", file.ToJsonString());
        File.Move(path + ".tmp", path, overwrite: true);
    }

    // Missing: null, problem null. Damaged: null, problem set, the file renamed aside (kept). Unreadable (locked, no access):
    // null, problem set, the file left where it is.
    public static (JsonObject Settings, WorkerPreset Workers)? Read(string path, out string? problem)
    {
        problem = null;
        if (!File.Exists(path))
            return null;
        try
        {
            JsonObject? settings = null;
            WorkerPreset? workers = null;
            try
            {
                var file = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                settings = file?["settings"] as JsonObject;
                workers = file?["workers"] is JsonObject w ? w.Deserialize<WorkerPreset>() : null;
                _ = settings?.Deserialize<AppSettings>(); // a member of the wrong type is damage here, not a throw in the swap
            }
            catch (JsonException) { settings = null; }
            if (settings is not null && workers is not null)
                return (settings.DeepClone().AsObject(), workers);
            var aside = $"{path}.damaged-{DateTime.Now:yyyyMMddHHmmss}";
            for (var n = 1; File.Exists(aside); n++)
                aside = $"{path}.damaged-{DateTime.Now:yyyyMMddHHmmss}-{n}";
            File.Move(path, aside);
            problem = $"The {Path.GetFileNameWithoutExtension(path)} profile was damaged; it was kept as {Path.GetFileName(aside)}";
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            problem = $"The {Path.GetFileNameWithoutExtension(path)} profile could not be read: {x.Message}";
        }
        return null;
    }

    // The starting SyncMode for settings from before modes (SyncMode ""): synced when connected to a primary, else local.
    public static string Decide(AppSettings s) => s.ShareHost != "" ? "synced" : "local";

    // The mode once pairing or a connection code sets ShareHost: Synced, unless the user ever chose Local (its profile exists).
    // A PC Decide put in Local only because it was not connected yet would otherwise stay there, its syncs stopped.
    public static string AfterPairing(string mode, bool chose) => chose ? mode : "synced";

    // The user has switched modes at least once: a switch writes the profile it leaves, so either file means a choice was made.
    public static bool Chose(string folder) => File.Exists(Path.Combine(folder, "local.json")) || File.Exists(Path.Combine(folder, "synced.json"));

    // Why a switch from one mode to another is refused; null = allowed (or no switch at all).
    public static string? SwitchRefusal(string from, string to, bool primary, bool connected, bool working) =>
        from == to ? null
        : working ? "Wait for the reply or run to finish, then switch"
        : primary ? "This PC is the primary: its setup is the synced one"
        : to == "remote" ? "Remote mode comes in a later update"
        : to == "synced" && !connected ? "Connect to the primary first (Settings > Connections)"
        : null;

    public static void SelfTest()
    {
        static void Assert(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("Profiles: " + what);
        }
        static string? Str(JsonObject o, string name) => o[name]?.GetValue<string>();

        foreach (var name in DeviceOnly)
            Assert(typeof(AppSettings).GetProperty(name) is not null, $"DeviceOnly names an AppSettings member ({name})");

        var real = JsonSerializer.SerializeToNode(new AppSettings { ShareHost = "100.1.1.1", Theme = "Gold" })!.AsObject();
        var stripped = Strip(real);
        Assert(!stripped.ContainsKey("ShareHost") && Str(stripped, "Theme") == "Gold", "Strip drops ShareHost and keeps Theme");
        Assert(Str(real, "ShareHost") == "100.1.1.1", "Strip leaves its input as it was");

        var over = Overlay(new JsonObject { ["ShareHost"] = "100.1.1.1", ["Theme"] = "Gold" }, new JsonObject { ["Theme"] = "Oled", ["ShareHost"] = "x" });
        Assert(Str(over, "ShareHost") == "100.1.1.1" && Str(over, "Theme") == "Oled", "Overlay keeps current's device-only members and the profile's others");

        var root = Path.Combine(Path.GetTempPath(), "ao-profiles-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            var synced = Path.Combine(root, "synced.json");
            Write(synced, new JsonObject { ["Theme"] = "Oled", ["ShareHost"] = "100.1.1.1" }, new WorkerPreset { Workers = [new() { Id = "a" }, new() { Id = "b" }] });
            var back = Read(synced, out var problem);
            Assert(back is { } b && Str(b.Settings, "Theme") == "Oled" && b.Workers.Workers.Count == 2 && problem is null, "a Write then Read round trip keeps settings and workers");
            Assert(!back!.Value.Settings.ContainsKey("ShareHost"), "Write leaves device-only members out of the profile");

            // ProfileDamaged: a damaged profile is set aside (kept) and Read says so
            var local = Path.Combine(root, "local.json");
            File.WriteAllText(local, "{bad");
            Assert(Read(local, out problem) is null && problem is not null, "a damaged profile reads as null with a problem");
            var aside = Directory.GetFiles(root, "local.json.damaged-*");
            Assert(aside.Length == 1 && File.ReadAllText(aside[0]) == "{bad" && !File.Exists(local), "a damaged profile is set aside and kept");

            Assert(Read(Path.Combine(root, "missing.json"), out problem) is null && problem is null, "a missing profile reads as null with no problem");

            foreach (var (name, text) in new[] { ("typed", "{\"settings\":{\"Theme\":5},\"workers\":{}}") })
            {
                var odd = Path.Combine(root, name + ".json");
                File.WriteAllText(odd, text);
                Assert(Read(odd, out problem) is null && problem is not null && Directory.GetFiles(root, name + ".json.damaged-*").Length == 1,
                    "a profile with a member of the wrong type is damage: set aside");
            }
            Assert(Strip(JsonSerializer.SerializeToNode(new AppSettings { ProfilePicture = @"C:\x\avatar.png", FullAccess = true })!.AsObject()) is var s
                && !s.ContainsKey("ProfilePicture") && !s.ContainsKey("FullAccess"), "the profile picture (a path) and the command sandbox stay on the device");

            // unreadable (locked): null with a problem, and the file stays where it is
            using (new FileStream(synced, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert(Read(synced, out problem) is null && problem is not null, "an unreadable profile reads as null with a problem");
            Assert(File.Exists(synced) && Directory.GetFiles(root, "synced.json.damaged-*").Length == 0, "an unreadable profile is left in place");

            // a mode switch freezes the closing window's settings: they never write over the settings.json it wrote
            var data = Environment.GetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA");
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", Path.Combine(root, "data"));
            try
            {
                var frozen = new AppSettings { Theme = "Oled", Frozen = true };
                frozen.Save();
                var file = Path.Combine(root, "data", "settings.json");
                Assert(!File.Exists(file), "a Frozen AppSettings never writes settings.json");
                frozen.Frozen = false;
                frozen.Save();
                Assert(File.Exists(file) && AppSettings.Parse(File.ReadAllText(file)).Theme == "Oled", "an AppSettings no longer Frozen saves again");

                // SwapStores: each mode its own memory, skills and feeds
                var stores = Path.Combine(root, "data");
                Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", stores); // StoreFolder in the scratch folder
                var (skills, learning) = (Path.Combine(stores, "skills"), Path.Combine(stores, "learning"));
                Directory.CreateDirectory(Path.Combine(skills, "mine"));
                Directory.CreateDirectory(learning);
                File.WriteAllText(Path.Combine(skills, "mine", "SKILL.md"), "synced skill");
                File.WriteAllBytes(Path.Combine(learning, "memory.db"), [1, 2, 3]);
                File.WriteAllBytes(Path.Combine(learning, "memory.db-wal"), [4, 5]);
                File.WriteAllText(Path.Combine(learning, "feeds.json"), """[{"url":"https://synced.example/rss"}]""");
                static string Tree(string dir) => !Directory.Exists(dir) ? "" : string.Join("|", Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                    .Select(f => Path.GetRelativePath(dir, f)).Order().Select(f => f + "=" + Convert.ToBase64String(File.ReadAllBytes(Path.Combine(dir, f)))));
                var syncedStores = Tree(skills) + "#" + Tree(learning);
                Assert(SwapStores(stores, learning, "synced", "local") is null && Tree(skills) + "#" + Tree(learning) == syncedStores
                    && File.ReadAllText(Path.Combine(StoreFolder("synced"), "skills", "mine", "SKILL.md")) == "synced skill"
                    && File.Exists(Path.Combine(StoreFolder("synced"), "memory.db-wal")) && Tree(StoreFolder("local")) == "","a first Local starts as a copy of the synced stores, kept in StoreFolder(synced)");
                File.WriteAllText(Path.Combine(skills, "mine", "SKILL.md"), "local edit");
                Directory.CreateDirectory(Path.Combine(skills, "local-only"));
                File.WriteAllText(Path.Combine(skills, "local-only", "SKILL.md"), "local skill");
                File.WriteAllBytes(Path.Combine(learning, "memory.db"), [9]);
                Assert(SwapStores(stores, learning, "local", "synced") is null && Tree(skills) + "#" + Tree(learning) == syncedStores,
                    "back to Synced: its memory.db, skills and feeds byte-identical");
                Assert(File.ReadAllText(Path.Combine(StoreFolder("local"), "skills", "local-only", "SKILL.md")) == "local skill"
                    && File.ReadAllBytes(Path.Combine(StoreFolder("local"), "memory.db")).SequenceEqual(new byte[] { 9 }), "Local's own skill and memory stay in StoreFolder(local)");
                var everything = Tree(stores);
                string? lockedProblem;
                using (new FileStream(Path.Combine(learning, "memory.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) // as an engine holding it
                    lockedProblem = SwapStores(stores, learning, "synced", "local");
                Assert(lockedProblem is not null && Tree(stores) == everything, $"a locked memory.db stops the swap and leaves every file where it was ({lockedProblem})");
            }
            finally { Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", data); }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }

        Assert(Decide(new AppSettings { ShareHost = "100.1.1.1" }) == "synced" && Decide(new AppSettings()) == "local", "Decide: synced with a ShareHost, else local");
        Assert(AfterPairing("local", false) == "synced", "AfterPairing: an undecided PC moves to Synced");
        Assert(AfterPairing("local", true) == "local" && AfterPairing("synced", true) == "synced", "AfterPairing: a PC that chose Local stays as it is");
        var chosen = Path.Combine(Path.GetTempPath(), "ao-profiles-chose-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(chosen);
            Assert(!Chose(chosen), "Chose: no profile file, no choice yet");
            File.WriteAllText(Path.Combine(chosen, "synced.json"), "{}"); // Synced -> Local writes only synced.json
            Assert(Chose(chosen), "Chose: a PC that switched Synced -> Local (only synced.json) chose, so pairing keeps it Local");
        }
        finally { try { Directory.Delete(chosen, true); } catch (IOException) { } }

        Assert(SwitchRefusal("local", "synced", false, true, true) == "Wait for the reply or run to finish, then switch", "refused while working");
        Assert(SwitchRefusal("synced", "local", true, false, false) == "This PC is the primary: its setup is the synced one", "refused on the primary");
        Assert(SwitchRefusal("local", "synced", false, false, false) == "Connect to the primary first (Settings > Connections)", "refused to synced while not connected");
        Assert(SwitchRefusal("local", "remote", false, true, false) == "Remote mode comes in a later update", "refused to remote");
        Assert(SwitchRefusal("synced", "synced", false, false, false) is null, "no switch: allowed");
        Assert(SwitchRefusal("local", "synced", false, true, false) is null, "local to synced while connected: allowed");
    }
}
