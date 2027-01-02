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
        "ModelsFolder", "ImageModelsFolder", "ImageDownloadFolder", "HubDownloadFolder",
        "ShareModels", "ShareHost", "LocalApi", "LocalApiPort", "WebAppOn", "WebAppPort",
        "Microphone", "CallMicMode", "PushToTalkKey",
        "ComputerApps",
        "StrataCommand", "StrataDataDir", "StrataProjectionFile", "BasaltExe", "BasaltModelsDir", "BasaltPack",
        "BrowserUrl", "BrowserOpen",
        "FeedsSyncedHost", "FeedsFetchedUtc", "SkillsSyncedHost", "SkillsSynced",
        "LoadSeconds", "RemoteHelpShown", "StoryboardHelpShown", "Once",
        "MultiModel", "HubFitsGpu", // hardware: how many models this PC's GPU holds, and which fit it
        "ImageParts", "ImageLoras", // the image files picked on this PC (text encoders, LoRAs)
        "Tts", "CustomVoices", "TtsStudio", "ChatterboxVoices",
        "SyncMode", "RemoteMode",
        "FilePasswordHash", "FilePasswordSalt", "WebLock", "PinHash", "PinSalt", // the web app lock: this PC's, asked on this PC's web app
        "SidebarSectionsCollapsed", "TodoCollapsed",
        "VideoVolume", "VideoMuted", // this PC's speakers
        // the profile picture is a path; name and picture sync as the "profile" record (SettingsRecords.OwnRecord, MainWindow.SyncApply.cs)
        "ProfilePicture",
        // this device's command sandbox and computer use: tools run here in Synced mode, so another PC never loosens them
        "FullAccess", "SuperAccess", "SandboxNetwork", "CommandPermissions", "ComputerUse",
    ];

    public static string Folder => Path.Combine(AppSettings.DataRoot, "profiles");
    // Synced and Remote share one profile, as both use the primary: "remote" is the synced profile, its file and its stores.
    private static string Of(string mode) => mode == "remote" ? "synced" : mode;
    public static string PathOf(string profile) => Path.Combine(Folder, Of(profile) + ".json");
    // A mode's own memory, skills and Knowledge feeds while another mode runs (SwapStores). <data>\sync\skills-here.json is not
    // among them: it describes the Synced skills folder, and Local never scans, so it stays with Synced.
    public static string StoreFolder(string profile) => Path.Combine(Folder, Of(profile));
    // On disk ({"from","to","time"}) from before a swap's first copy or move until the switch is whole: written by SwapStores,
    // deleted by it after a complete move-back, else by SwapProfiles once settings.json is written or the stores are swapped back.
    public static string SwappingPath => Path.Combine(Folder, "swapping");

    // At start: a switch that never finished (a crash, a failed move-back) leaves the marker. Then the app runs Frozen (no sync,
    // scan or apply, no settings saved) and the returned line says where the data is; nothing is moved back by itself.
    public static string? UnfinishedSwitch(string folder, AppSettings settings)
    {
        var marker = Path.Combine(folder, "swapping");
        if (!File.Exists(marker))
            return null;
        settings.Frozen = true;
        var (from, to) = ("one mode", "another");
        try
        {
            if (JsonNode.Parse(File.ReadAllText(marker)) is JsonObject m)
                (from, to) = (m["from"]?.ToString() ?? from, m["to"]?.ToString() ?? to);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException) { }
        return $"A mode switch from {from} to {to} didn't finish; your data is safe in {Path.Combine(folder, Of(from))}, {Path.Combine(folder, Of(to))}, "
            + $"{AppSettings.SkillsRoot} and {LauncherLogic.LearningFolder}. Syncing is off: put each mode's memory, skills and feeds back, then delete {marker} and restart.";
    }

    // The live stores: <data>\skills, feeds.json, memory.db with its -journal, -wal and -shm.
    private static string[] Live(string dataRoot, string learning) => [Path.Combine(dataRoot, "skills"), Path.Combine(learning, "feeds.json"),
        .. new[] { "", "-journal", "-wal", "-shm" }.Select(end => Path.Combine(learning, "memory.db" + end))];
    private static string In(string folder, string path) => Path.Combine(folder, Path.GetFileName(path));
    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    private static void Copy(string source, string target)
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

    // A first join or a PC becoming the primary: a copy of the live stores becomes StoreFolder(profile), unless it exists (never
    // written over). The live stores stay where they are. Copied beside it first, so a failed copy leaves no half folder; null = done.
    // A folder with none of memory.db, skills and feeds.json (what SwapStores leaves for the running mode) counts as absent.
    public static string? KeepStores(string dataRoot, string learning, string profile)
    {
        var (folder, partial) = (StoreFolder(profile), StoreFolder(profile) + ".copying");
        if (new[] { "memory.db", "skills", "feeds.json" }.Any(name => Exists(Path.Combine(folder, name))))
            return null;
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder); // only an empty one: anything left in it fails here, kept and reported
            if (Directory.Exists(partial)) // a copy a crash cut short: only ever this routine's own
                Directory.Delete(partial, true);
            Directory.CreateDirectory(partial);
            foreach (var p in Live(dataRoot, learning).Where(Exists))
                Copy(p, In(partial, p));
            Directory.Move(partial, folder);
            return null;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            try { Directory.Delete(partial, true); } catch (Exception y) when (y is IOException or UnauthorizedAccessException) { }
            return x.Message;
        }
    }

    // The live stores (<data>\skills, memory.db with its -journal, -wal and -shm, feeds.json) go into StoreFolder(from), and
    // StoreFolder(to)'s take their place; a `to` with no StoreFolder yet starts as a copy of the outgoing ones. All or nothing: a
    // step that fails (a memory.db held open by an engine) moves everything back and returns the problem. null: swapped, and the
    // SwappingPath marker is left for the caller to delete once the switch is whole. A marker there before (a swap back) is kept.
    public static string? SwapStores(string dataRoot, string learning, string from, string to)
    {
        if (Of(from) == Of(to))
            return null;
        var live = Live(dataRoot, learning);
        var (outgoing, incoming) = (StoreFolder(from), StoreFolder(to));
        static void Move(string source, string target)
        {
            if (Directory.Exists(source))
                Directory.Move(source, target);
            else
                File.Move(source, target);
        }

        // anything already in StoreFolder(from), even a stale -wal with no live one, would be paired with the moved memory.db
        if (live.FirstOrDefault(p => Exists(In(outgoing, p))) is { } clash)
            return $"{In(outgoing, clash)} is in the way: move it out of {outgoing}, then switch";
        var first = !Directory.Exists(incoming);
        var madeOutgoing = !Directory.Exists(outgoing);
        var marked = !File.Exists(SwappingPath);
        var done = new List<(string Source, string Target)>();
        try
        {
            Directory.CreateDirectory(Folder);
            if (marked)
                File.WriteAllText(SwappingPath, new JsonObject { ["from"] = from, ["to"] = to, ["time"] = DateTime.UtcNow.ToString("o") }.ToJsonString());
            Directory.CreateDirectory(incoming); // before the copy: with no skills folder, feeds.json and memory.db are copied into it
            if (first) // a first `to` starts as a copy: the outgoing stores stay whole, moved below like any other switch
                foreach (var p in live.Where(Exists))
                    Copy(p, In(incoming, p));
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
            catch (Exception y) when (y is IOException or UnauthorizedAccessException or OperationCanceledException) // a cancelled error dialog
            {
                problem = $"{problem}; the first copy in {incoming} was left there: {y.Message}";
            }
            try
            {
                if (marked && back) // whole again: nothing to warn about at the next start
                    File.Delete(SwappingPath);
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

    // Remote mode off hides Remote, so a settings.json with both (only a hand edit) falls back to Synced.
    public static void Normalize(AppSettings s)
    {
        if (!s.RemoteMode && s.SyncMode == "remote")
            s.SyncMode = "synced";
    }

    // The mode once pairing or a connection code sets ShareHost: Synced, unless the user ever chose Local (its profile exists).
    // A PC Decide put in Local only because it was not connected yet would otherwise stay there, its syncs stopped.
    // Remote is a choice too, though it writes no profile (a switch from Synced swaps none).
    public static string AfterPairing(string mode, bool chose) => chose || mode == "remote" ? mode : "synced";

    // The user has switched modes at least once: a switch writes the profile it leaves, so either file means a choice was made.
    public static bool Chose(string folder) => File.Exists(Path.Combine(folder, "local.json")) || File.Exists(Path.Combine(folder, "synced.json"));

    // Why a switch from one mode to another is refused; null = allowed (or no switch at all).
    public static string? SwitchRefusal(string from, string to, bool primary, bool connected, bool working, bool remoteOn = true) =>
        from == to ? null
        : to == "remote" && !remoteOn ? "Remote mode is off (Settings > Connections)"
        : working && !(from is "synced" or "remote" && to is "synced" or "remote") ? WaitToSwitch // Synced <-> Remote never restarts: a running reply carries on
        : primary ? "This PC is the primary: its setup is the synced one"
        : to is "synced" or "remote" && !connected ? "Connect to the primary first (Settings > Connections)"
        : null;

    public const string WaitToSwitch = "Wait for the reply or run to finish, then switch";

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
                File.WriteAllBytes(Path.Combine(learning, "memory.db-journal"), [6]); // memory.py's rollback journal
                File.WriteAllText(Path.Combine(learning, "feeds.json"), """[{"url":"https://synced.example/rss"}]""");
                static string Tree(string dir) => !Directory.Exists(dir) ? "" : string.Join("|", Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                    .Select(f => Path.GetRelativePath(dir, f)).Order().Select(f => f + "=" + Convert.ToBase64String(File.ReadAllBytes(Path.Combine(dir, f)))));
                var syncedStores = Tree(skills) + "#" + Tree(learning);
                Assert(SwapStores(stores, learning, "synced", "local") is null && Tree(skills) + "#" + Tree(learning) == syncedStores
                    && File.ReadAllText(Path.Combine(StoreFolder("synced"), "skills", "mine", "SKILL.md")) == "synced skill"
                    && File.Exists(Path.Combine(StoreFolder("synced"), "memory.db-wal")) && Tree(StoreFolder("local")) == "","a first Local starts as a copy of the synced stores, kept in StoreFolder(synced)");
                Assert(File.Exists(Path.Combine(StoreFolder("synced"), "memory.db-journal")) && !File.Exists(Path.Combine(StoreFolder("local"), "memory.db-journal")),
                    "memory.db-journal goes with memory.db into StoreFolder(synced)");
                Assert(File.Exists(SwappingPath), "a swap leaves the marker until the switch is whole");
                File.Delete(SwappingPath); // as SwapProfiles once settings.json is written
                File.WriteAllText(Path.Combine(skills, "mine", "SKILL.md"), "local edit");
                Directory.CreateDirectory(Path.Combine(skills, "local-only"));
                File.WriteAllText(Path.Combine(skills, "local-only", "SKILL.md"), "local skill");
                File.WriteAllBytes(Path.Combine(learning, "memory.db"), [9]);
                Assert(SwapStores(stores, learning, "local", "synced") is null && Tree(skills) + "#" + Tree(learning) == syncedStores,
                    "back to Synced: its memory.db, skills and feeds byte-identical");
                File.Delete(SwappingPath);
                Assert(File.ReadAllText(Path.Combine(StoreFolder("local"), "skills", "local-only", "SKILL.md")) == "local skill"
                    && File.ReadAllBytes(Path.Combine(StoreFolder("local"), "memory.db")).SequenceEqual(new byte[] { 9 }), "Local's own skill and memory stay in StoreFolder(local)");
                var everything = Tree(stores);
                string? lockedProblem;
                using (new FileStream(Path.Combine(learning, "memory.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) // as an engine holding it
                    lockedProblem = SwapStores(stores, learning, "synced", "local");
                Assert(lockedProblem is not null && Tree(stores) == everything, $"a locked memory.db stops the swap and leaves every file where it was ({lockedProblem})");
                File.WriteAllBytes(Path.Combine(StoreFolder("synced"), "memory.db-shm"), [7]); // stale, with no live -shm
                Assert(SwapStores(stores, learning, "synced", "local") is not null && File.Exists(Path.Combine(learning, "memory.db")),
                    "anything already in StoreFolder(from) refuses the swap");
                File.Delete(Path.Combine(StoreFolder("synced"), "memory.db-shm"));

                // a first switch on a PC with no skills folder
                var bare = Path.Combine(root, "bare");
                Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", bare);
                var bareLearning = Path.Combine(bare, "learning");
                Directory.CreateDirectory(bareLearning);
                File.WriteAllBytes(Path.Combine(bareLearning, "memory.db"), [1]);
                File.WriteAllText(Path.Combine(bareLearning, "feeds.json"), "[]");
                var noSkills = SwapStores(bare, bareLearning, "synced", "local");
                Assert(noSkills is null && File.Exists(Path.Combine(StoreFolder("synced"), "memory.db")) && File.Exists(Path.Combine(bareLearning, "memory.db")),
                    $"a first switch with no skills folder swaps ({noSkills})");

                // the start-up check: a marker left by an unfinished switch freezes the app and says where the data is
                var start = new AppSettings();
                Assert(UnfinishedSwitch(Path.Combine(root, "no-profiles"), start) is null && !start.Frozen, "no marker: the app starts as usual");
                File.WriteAllText(SwappingPath, """{"from":"synced","to":"local","time":"2026-12-04T00:00:00Z"}""");
                Assert(UnfinishedSwitch(Folder, start) is { } line && line.Contains(StoreFolder("synced")) && line.Contains(StoreFolder("local")) && start.Frozen,
                    "a marker at start: Frozen, and the line names each mode's folder");
            }
            finally { Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", data); }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }

        var hand = new AppSettings { RemoteMode = false, SyncMode = "remote" };
        Normalize(hand);
        var kept = new AppSettings { SyncMode = "remote" };
        Normalize(kept);
        Assert(hand.SyncMode == "synced" && kept.SyncMode == "remote", "Normalize: Remote mode off with SyncMode remote falls back to synced; on, it stays");
        Assert(Decide(new AppSettings { ShareHost = "100.1.1.1" }) == "synced" && Decide(new AppSettings()) == "local", "Decide: synced with a ShareHost, else local");
        Assert(AfterPairing("local", false) == "synced", "AfterPairing: an undecided PC moves to Synced");
        Assert(AfterPairing("local", true) == "local" && AfterPairing("synced", true) == "synced", "AfterPairing: a PC that chose Local stays as it is");
        Assert(AfterPairing("remote", false) == "remote", "AfterPairing: a PC in Remote (no profile written: Synced to Remote swaps none) stays in Remote");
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
        Assert(SwitchRefusal("local", "remote", false, true, false) is null, "local to remote while connected: allowed");
        Assert(SwitchRefusal("synced", "remote", false, false, false) == "Connect to the primary first (Settings > Connections)", "refused to remote while not connected");
        Assert(SwitchRefusal("remote", "synced", false, true, true) is null && SwitchRefusal("synced", "remote", false, true, true) is null, "synced and remote swap while working (no restart)");
        Assert(SwitchRefusal("remote", "local", false, true, true) == WaitToSwitch && SwitchRefusal("synced", "local", false, true, true) == WaitToSwitch, "to local waits: it restarts the app");
        Assert(SwitchRefusal("synced", "synced", false, false, false) is null, "no switch: allowed");
        Assert(SwitchRefusal("local", "synced", false, true, false) is null, "local to synced while connected: allowed");
        Assert(SwitchRefusal("synced", "remote", false, true, false, remoteOn: false) == "Remote mode is off (Settings > Connections)", "refused to remote while Remote mode is off");
        Assert(SwitchRefusal("local", "remote", false, false, false, remoteOn: false) == "Remote mode is off (Settings > Connections)", "Remote mode off is the reason before not connected");
        Assert(SwitchRefusal("remote", "synced", false, true, false, remoteOn: false) is null, "remote to synced while Remote mode is off: allowed");
    }
}
