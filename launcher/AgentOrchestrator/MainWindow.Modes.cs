using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;

namespace AgentOrchestrator;

// The mode switch at the top of the sidebar (SYNCED-BUILD.md): Local runs this device's own setup, Synced the one shared with the
// primary, and Remote works inside the primary. Each mode's setup is a profile (Profiles.cs); a switch saves the outgoing one, writes
// the incoming one into settings.json and the worker configs, and restarts the app on it. Synced and Remote share one profile, so a
// switch between them only changes SyncMode. The primary has no modes: "★ Primary" instead.
public partial class MainWindow
{
    // Connected to a primary: its host and the key to reach it (FeedsConnected adds "uses the primary").
    private bool ConnectedToPrimary => !_settings.ShareModels && _settings.ShareHost.Length > 0 && WebKey(ModelShare.KeyEnv) is not null;

    // Synced or Remote: this PC uses the primary (its syncs, its offline banner); both run on the synced profile.
    private bool UsesPrimary => _settings.SyncMode is "synced" or "remote";

    // Remote mode: chats, files and tools are the primary's (read again by each caller; no event).
    private bool InRemote => !_settings.ShareModels && _settings.SyncMode == "remote";

    private void RefreshModeSwitch()
    {
        var (primary, mode) = (_settings.ShareModels, _settings.SyncMode);
        ModeSwitch.Visibility = primary ? Visibility.Collapsed : Visibility.Visible;
        PrimaryBadge.Visibility = primary ? Visibility.Visible : Visibility.Collapsed;
        ModeLocal.IsChecked = mode == "local";
        ModeSynced.IsChecked = mode == "synced";
        ModeRemote.IsChecked = mode == "remote";
        ModeSynced.IsEnabled = ConnectedToPrimary || mode == "synced";
        ModeRemote.IsEnabled = ConnectedToPrimary || mode == "remote";
        ModeRemote.Visibility = _settings.RemoteMode ? Visibility.Visible : Visibility.Collapsed;
        RemoteModeToggle.IsChecked = _settings.RemoteMode;
        RemoteModeTitle.Visibility = RemoteModeRow.Visibility = RemoteModeHint.Visibility = primary ? Visibility.Collapsed : Visibility.Visible; // does nothing on the primary
        RefreshSyncStatus(); // MainWindow.Sync.cs
        RemoteFollowMode(); // MainWindow.RemoteChat.cs: the list and chat view follow a switch to or from Remote
    }

    // Settings > Connections > Remote mode (device-only): off hides Remote from the switch and SwitchRefusal refuses it. Off while
    // in Remote is the user's own switch to Synced (as SwitchMode's: no swap, no restart; RemoteFollowMode closes the remote
    // chat); refused, the toggle staying on, while a turn runs. It governs only this PC's Remote, never other PCs' use of its API.
    private void RemoteModeToggle_Click(object sender, RoutedEventArgs e)
    {
        var (on, before) = (RemoteModeToggle.IsChecked == true, (_settings.RemoteMode, _settings.SyncMode));
        if (!on && InRemote)
        {
            if (SwitchWorking)
            {
                Toast(Profiles.WaitToSwitch, "#F7C873");
                RefreshModeSwitch(); // the toggle back on
                return;
            }
            _settings.SyncMode = "synced";
        }
        _settings.RemoteMode = on;
        if (!_settings.TrySave())
        {
            (_settings.RemoteMode, _settings.SyncMode) = before;
            Toast(_switchUnfinished ?? (_settings.Frozen ? "Restart the app first" : "Could not save: settings.json could not be written"), "#FF667A");
        }
        RefreshModeSwitch();
    }

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        RefreshModeSwitch(); // the toggle shows the mode this PC runs in until a switch restarts it
        SwitchMode((string)((FrameworkElement)sender).Tag);
    }

    // Whenever OnClosing would ask "Task running", which can keep this window open, Frozen, after the swap (a turn of the primary's too)
    private bool SwitchWorking => ModelsWorking || _chatProcess is { HasExited: false } || _process is { HasExited: false };

    private void SwitchMode(string to)
    {
        if (Profiles.SwitchRefusal(_settings.SyncMode, to, _settings.ShareModels, ConnectedToPrimary, SwitchWorking, _settings.RemoteMode) is { } refused)
        {
            Toast(refused, "#F7C873");
            return;
        }
        if (_settings.SyncMode == to)
            return;
        if (UsesPrimary && to is "synced" or "remote") // one profile (SYNCED-BUILD.md 2): no swap, no restart
        {
            var from = _settings.SyncMode;
            _settings.SyncMode = to;
            if (!_settings.TrySave()) // Frozen (a switch made, the restart pending), unreadable at start, or locked
            {
                _settings.SyncMode = from;
                Toast(_switchUnfinished ?? (_settings.Frozen ? "Restart the app before switching again" : "Could not switch: settings.json could not be written"), "#FF667A");
            }
            RefreshModeSwitch();
            return;
        }
        if (to == "local" && !File.Exists(Profiles.PathOf("local")) &&
            AskDialog("Switch to Local", "Your synced setup is kept; Local uses this device's own", "Switch") is null)
            return;
        if (!DiscardWorkerEdits()) // unsaved worker edits would cancel the close after the swap
            return;
        if (!SwapProfiles(to))
            return;
        _relaunchTo = to;
        Quit(); // OnClosing starts the new instance once the close is certain (Relaunch)
    }

    // Pairing or a connection code set ShareHost: an undecided PC moves to Synced (Profiles.AfterPairing), and its old syncs then
    // start as a first join (a union: nothing deleted on the primary, nothing dropped here). The caller saves.
    private void PairedWithPrimary()
    {
        var before = _settings.SyncMode;
        _settings.SyncMode = Profiles.AfterPairing(before, Profiles.Chose(Profiles.Folder));
        if (_settings.SyncMode != before)
            (_settings.FeedsSyncedHost, _settings.SkillsSyncedHost) = ("", "");
    }

    private string? _relaunchTo; // the mode a switch restarts the app in, until this window closes

    // The end of OnClosing, the close now certain: the app starts again, in the mode just switched to.
    private void Relaunch()
    {
        StartPendingUpdate(); // the updater's helper (MainWindow.Update.cs)
        if (_relaunchTo is null)
            return;
        try { Process.Start(Environment.ProcessPath!, $"--after {Environment.ProcessId}"); } // App.OnStartup waits for this process to end
        catch (Exception x) when (x is System.ComponentModel.Win32Exception or InvalidOperationException) { } // settings.json holds the switch: the next start runs in it
    }

    // OnClosing kept the window open: settings.json already holds the switched mode, so this window's settings stay Frozen (they
    // would write the old mode back over it) until the user restarts.
    private void RelaunchStopped()
    {
        _updatePending = null; // an update waits for a close that didn't happen
        if (_relaunchTo is not { } to)
            return;
        _relaunchTo = null;
        Toast($"Restart the app to finish switching to {char.ToUpperInvariant(to[0])}{to[1..]}", "#F7C873");
    }

    // The swap without the restart (the --ui-smoke calls it): false, with a toast, when nothing was switched. On true the new
    // settings.json is written and _settings is Frozen: this window's settings never save over it.
    internal bool SwapProfiles(string to)
    {
        if (_settings.LoadFailed) // the next settings.json would be written over the unreadable one
        {
            Toast("Settings could not be read at start, so the mode can't be switched: restart the app first", "#FF667A");
            return false;
        }
        if (_workflowRoot is null)
        {
            Toast("The worker config could not be found, so the mode can't be switched", "#FF667A");
            return false;
        }
        // Frozen: a switch already made (its stores live, this window's SyncMode the old one) or one that never finished (the marker)
        if (_settings.Frozen || File.Exists(Profiles.SwappingPath))
        {
            Toast(_switchUnfinished ?? "Restart the app before switching again", "#FF667A");
            return false;
        }
        // No scan or apply of the stores meanwhile (MainWindow.SyncApply.cs): one would write this mode's records into the other's.
        // Held from here; let go on a failure, kept on success (the window is Frozen and closes).
        if (!_storesOne.Wait(0))
        {
            Toast("A sync is running; try again in a moment", "#F7C873");
            return false;
        }
        if (!SwapProfilesHeld(to))
        {
            _storesOne.Release();
            return false;
        }
        return true;
    }

    // A switch that could not move the stores back: nothing more is synced, scanned, applied or saved, and the marker brings the
    // same warning back at the next start (Profiles.UnfinishedSwitch).
    private string StoresStuck(string from, string to, string stuck)
    {
        _settings.Frozen = true;
        _switchUnfinished = Profiles.UnfinishedSwitch(Profiles.Folder, _settings) ?? stuck;
        RefreshSyncStatus();
        return $"; the memory, skills and feeds could not all be moved back ({stuck}). Syncing is off. {from}'s are in {Profiles.StoreFolder(from)} or live, "
            + $"{to}'s in {Profiles.StoreFolder(to)} or live (live: {AppSettings.SkillsRoot}, {LauncherLogic.LearningFolder})";
    }

    private string? _switchUnfinished; // the start-up check's line (Profiles.UnfinishedSwitch), shown in the sidebar until a restart

    private bool SwapProfilesHeld(string to)
    {
        var from = _settings.SyncMode;
        var incoming = Profiles.Read(Profiles.PathOf(to), out var problem);
        if (problem is not null)
        {
            Toast(problem, "#FF667A");
            return false;
        }
        var current = JsonSerializer.SerializeToNode(_settings)!.AsObject();
        try
        {
            var targets = WorkerConfigTargets(); // the outgoing roles from the file the incoming ones overwrite
            var outgoing = LauncherLogic.CapturePreset(from, targets.Length > 0 ? targets[0] : LauncherLogic.EnsureWorkerConfig(_workflowRoot), CurrentWorkers());
            Profiles.Write(Profiles.PathOf(from), current, outgoing);
            var (settings, workers) = incoming ?? (current, outgoing); // the first use of a profile starts as a copy of this one
            var next = AppSettings.Parse(Profiles.Overlay(current, settings).ToJsonString());
            next.Workers = workers.Workers;
            next.SyncMode = to;
            // Back to Synced or Remote: the first feeds and skills syncs are a first join again (a union), so what Local added stays and what it
            // deleted is not deleted on the primary (SkillsSynced only counts while SkillsSyncedHost is the primary's).
            if (to is "synced" or "remote")
            {
                next.FeedsSyncedHost = "";
                next.SkillsSyncedHost = "";
            }
            // Each mode's own memory, skills and feeds (Profiles.SwapStores): moved in before settings.json, which they follow back out
            // if it or the roles fail. A first switch to `to` copies them, and that copy goes to the Recycle Bin if the switch fails.
            var (dataRoot, learning, first) = (AppSettings.DataRoot, LauncherLogic.LearningFolder, !Directory.Exists(Profiles.StoreFolder(to)));
            if (Profiles.SwapStores(dataRoot, learning, from, to) is { } locked)
            {
                // SwapStores deletes the marker once everything is back; still there, something is not
                Toast($"Could not switch: {(File.Exists(Profiles.SwappingPath) ? StoresStuck(from, to, locked) : locked)}", "#FF667A");
                return false;
            }
            string StoresBack()
            {
                if (Profiles.SwapStores(dataRoot, learning, to, from) is { } stuck)
                    return StoresStuck(from, to, stuck); // the marker stays: SwapStores keeps one it did not write
                File.Delete(Profiles.SwappingPath);
                if (first)
                    try { LauncherLogic.Recycle(Profiles.StoreFolder(to)); }
                    catch (Exception x) when (x is IOException or UnauthorizedAccessException or OperationCanceledException) // a cancelled error dialog
                    {
                        return $"; the first copy in {Profiles.StoreFolder(to)} was left there ({x.Message})";
                    }
                return "";
            }
            // settings.json first, as it can fail without changing anything; the roles after it, which put it back if they fail
            var before = File.Exists(AppSettings.FilePath) ? File.ReadAllBytes(AppSettings.FilePath) : null;
            if (!next.TrySave())
            {
                Toast("Could not switch: settings.json could not be written" + StoresBack(), "#FF667A");
                return false;
            }
            string? missing;
            _applying = true; // the incoming profile's roles are not an edit to record (MainWindow.SyncApply.cs)
            try { missing = targets.Length > 0 ? WriteConfigs(targets, path => LauncherLogic.ApplyPresetRoles(path, workers) ? null : $"{path} is missing") : null; }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { missing = x.Message; }
            finally { _applying = false; }
            if (missing is not null)
            {
                if (before is null)
                    File.Delete(AppSettings.FilePath);
                else
                    File.WriteAllBytes(AppSettings.FilePath, before);
                Toast($"Could not switch: {missing}{StoresBack()}", "#FF667A");
                return false;
            }
            File.Delete(Profiles.SwappingPath); // the switch is whole
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // the marker is there from the first move until the switch is whole: a throw meanwhile leaves the stores as they are
            Toast($"Could not switch: {x.Message}{(File.Exists(Profiles.SwappingPath) ? StoresStuck(_settings.SyncMode, to, x.Message) : "")}", "#FF667A");
            return false;
        }
        _settings.Frozen = true;
        return true;
    }

    // --ui-smoke: the switch on a fresh data folder (no ShareHost): Local, Synced and Remote unavailable. Then, in that scratch
    // folder, the badge on a primary, Synced to Remote and back (no swap), and the swap: Synced (Gold) to Local, Oled there, to Remote
    // and back, then back to Synced. Synchronous: no tick runs a sync against the made-up primary meanwhile. A Synced skill deleted in
    // Local is still there back in Synced.
    private bool ModeSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine($"ui-smoke: mode switch: {what}"); return false; }
        if (ModeLocal is null || ModeSynced is null || ModeRemote is null)
            return Fail("ModeLocal, ModeSynced and ModeRemote exist");
        if (ModeRemote.IsEnabled)
            return Fail("a fresh folder (not connected): Remote is unavailable");
        if (ModeLocal.IsChecked != true || ModeSynced.IsEnabled)
            return Fail($"a fresh folder is Local with Synced unavailable (local {ModeLocal.IsChecked}, synced enabled {ModeSynced.IsEnabled})");
        if (SyncIndicatorText.Text != "Local mode · not syncing" || SyncIndicator.Visibility != Visibility.Visible)
            return Fail($"the sync indicator shows Local mode · not syncing (it shows \"{SyncIndicatorText.Text}\")");

        var saved = (_settings.Theme, _settings.ShareHost, _settings.SyncMode, _settings.ShareModels, _settings.FeedsSyncedHost, _settings.SkillsSyncedHost);
        var key = Environment.GetEnvironmentVariable(ModelShare.KeyEnv);
        var file = Path.Combine(AppSettings.DataRoot, "settings.json");
        string? Saved(string name) => JsonNode.Parse(File.ReadAllText(file))?[name]?.GetValue<string>();
        var loadFailed = typeof(AppSettings).GetProperty(nameof(AppSettings.LoadFailed))!; // its private init
        var hadSkills = Directory.Exists(AppSettings.SkillsRoot);
        var skill = Path.Combine(AppSettings.SkillsRoot, "smoke-mode-skill", "SKILL.md"); // a Synced skill, in the smoke's own folder
        try
        {
            _settings.ShareModels = true;
            RefreshModeSwitch();
            if (ModeSwitch.Visibility != Visibility.Collapsed || PrimaryBadge.Visibility != Visibility.Visible || PrimaryBadge.Text != "★ Primary")
                return Fail("the primary shows ★ Primary in place of the switch");
            _settings.ShareModels = false;

            (_settings.Theme, _settings.ShareHost, _settings.SyncMode) = ("Gold", "100.64.0.1", "synced");
            (_settings.FeedsSyncedHost, _settings.SkillsSyncedHost) = ("100.64.0.1", "100.64.0.1"); // as after Synced's first syncs
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, "smoke-key"); // this process only
            _settings.Save();
            Directory.CreateDirectory(Path.GetDirectoryName(skill)!);
            File.WriteAllText(skill, "synced skill");
            RefreshModeSwitch();
            if (ModeSynced.IsChecked != true || !ModeSynced.IsEnabled || !FeedsConnected)
                return Fail("connected in Synced: Synced shows and the memory, feeds and skills syncs run");
            if (!ModeRemote.IsEnabled)
                return Fail("connected: Remote is available");
            // Synced and Remote share the synced profile: a switch between them only changes SyncMode, with no swap and no restart
            string[] Entries() => Directory.Exists(Profiles.Folder) ? Directory.GetFileSystemEntries(Profiles.Folder, "*", SearchOption.AllDirectories) : [];
            var entries = Entries();
            _syncOffline = true; // the primary not answering
            RefreshSyncStatus();
            var syncedBanner = PrimaryOfflineBanner.Visibility == Visibility.Visible;
            SwitchMode("remote");
            if (_settings.SyncMode != "remote" || !InRemote || !UsesPrimary || _settings.Frozen || Saved("SyncMode") != "remote" || ModeRemote.IsChecked != true
                || !FeedsConnected || !Entries().SequenceEqual(entries) || !File.Exists(skill))
                return Fail($"Synced to Remote changes only SyncMode (mode {_settings.SyncMode}, saved {Saved("SyncMode")}, frozen {_settings.Frozen}): no profile swap, no restart, the syncs run");
            if (!syncedBanner || PrimaryOfflineBanner.Visibility != Visibility.Visible)
                return Fail($"the primary offline banner shows in Remote as in Synced (synced {syncedBanner}, remote {PrimaryOfflineBanner.Visibility})");
            _syncOffline = false;
            SwitchMode("synced");
            if (_settings.SyncMode != "synced" || InRemote || _settings.Frozen || Saved("SyncMode") != "synced" || ModeSynced.IsChecked != true || !Entries().SequenceEqual(entries))
                return Fail("Remote back to Synced changes only SyncMode");
            if (!SwapProfiles("local") || !_settings.Frozen || Saved("Theme") != "Gold" || Saved("SyncMode") != "local" || Saved("ShareHost") != "100.64.0.1")
                return Fail("the first switch to Local starts from the synced setup and keeps ShareHost");
            if (!File.Exists(skill) || !File.Exists(Path.Combine(Profiles.StoreFolder("synced"), "skills", "smoke-mode-skill", "SKILL.md")))
                return Fail("the first Local starts with a copy of the synced skills, which are kept in StoreFolder(synced)");
            Directory.Delete(Path.GetDirectoryName(skill)!, true); // deleted in Local
            _settings.Theme = "Oled";
            _settings.Save();
            if (Saved("Theme") != "Gold")
                return Fail("the closing window's Frozen settings never save over the switch's");

            if (File.Exists(Profiles.SwappingPath))
                return Fail("a whole switch deletes its marker");
            (_settings.Frozen, _settings.SyncMode, _settings.Theme) = (false, "local", "Oled"); // as the restarted app, after a change
            _storesOne.Release(); // a switch keeps the stores' lock: this window closes
            if (FeedsConnected)
                return Fail("Local mode stops the memory, feeds and skills syncs");
            // Local to Remote swaps the synced profile in (synced.json and its stores), as Local to Synced does; Remote to Local swaps it out
            if (!SwapProfiles("remote") || !_settings.Frozen || Saved("Theme") != "Gold" || Saved("ShareHost") != "100.64.0.1" || Saved("SyncMode") != "remote")
                return Fail($"Local to Remote: the synced profile's Gold and the ShareHost (theme {Saved("Theme")}, host {Saved("ShareHost")}, mode {Saved("SyncMode")})");
            if (Saved("FeedsSyncedHost") != "" || Saved("SkillsSyncedHost") != "")
                return Fail("Local to Remote: the feeds and skills syncs start as a first join");
            if (!File.Exists(skill) || File.ReadAllText(skill) != "synced skill" || File.Exists(Path.Combine(Profiles.Folder, "remote.json")))
                return Fail("Local to Remote brings the synced stores back, with no remote profile of its own");
            (_settings.Frozen, _settings.SyncMode, _settings.Theme) = (false, "remote", "Gold"); // the restarted app, in Remote
            _storesOne.Release();
            if (!SwapProfiles("local") || Saved("Theme") != "Oled" || Saved("SyncMode") != "local" || File.Exists(skill)
                || !File.Exists(Path.Combine(Profiles.StoreFolder("synced"), "skills", "smoke-mode-skill", "SKILL.md")) || Directory.Exists(Path.Combine(Profiles.Folder, "remote")))
                return Fail($"Remote to Local: Local's Oled, and the synced stores kept in StoreFolder(synced) (theme {Saved("Theme")})");
            (_settings.Frozen, _settings.SyncMode, _settings.Theme) = (false, "local", "Oled"); // the restarted app, in Local again
            _storesOne.Release();
            if (!SwapProfiles("synced") || Saved("Theme") != "Gold" || Saved("ShareHost") != "100.64.0.1" || Saved("SyncMode") != "synced")
                return Fail($"back to Synced: its own Gold and the ShareHost (theme {Saved("Theme")}, host {Saved("ShareHost")})");
            if (Saved("FeedsSyncedHost") != "" || Saved("SkillsSyncedHost") != "")
                return Fail($"back to Synced: the feeds and skills syncs start as a first join (feeds {Saved("FeedsSyncedHost")}, skills {Saved("SkillsSyncedHost")})");
            if (JsonNode.Parse(File.ReadAllText(Profiles.PathOf("local")))?["settings"]?["Theme"]?.GetValue<string>() != "Oled")
                return Fail("local.json keeps Local's Oled");
            if (!File.Exists(skill) || File.ReadAllText(skill) != "synced skill" || Directory.Exists(Path.Combine(Profiles.StoreFolder("local"), "skills", "smoke-mode-skill")))
                return Fail("a skill deleted in Local is still there back in Synced");

            _settings.Frozen = false; // the restarted app (in Synced) again: switches that change nothing
            _storesOne.Release();
            var bytes = File.ReadAllBytes(file);
            var configs = WorkerConfigTargets().Select(File.ReadAllText).ToArray();
            loadFailed.SetValue(_settings, true); // as if settings.json could not be read at start
            var refused = SwapProfiles("local");
            loadFailed.SetValue(_settings, false);
            if (refused || !File.ReadAllBytes(file).SequenceEqual(bytes))
                return Fail("settings that could not be read at start are never switched, nor written over");
            bool locked;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) // readable, but it cannot be replaced
                locked = SwapProfiles("local");
            if (locked || _settings.Frozen || !File.ReadAllBytes(file).SequenceEqual(bytes) || !WorkerConfigTargets().Select(File.ReadAllText).SequenceEqual(configs))
                return Fail("a settings.json that cannot be written stops the switch before the roles change");
            if (!File.Exists(skill) || Directory.Exists(Path.Combine(Profiles.StoreFolder("synced"), "skills")))
                return Fail("a switch that settings.json stopped moves Synced's memory, skills and feeds back");
            if (File.Exists(Profiles.SwappingPath))
                return Fail("a switch moved back whole deletes its marker");

            _storesOne.Wait(0); // a scan or apply of the stores running
            var busy = SwapProfiles("local");
            _storesOne.Release();
            if (busy || !File.ReadAllBytes(file).SequenceEqual(bytes) || !File.Exists(skill) || Directory.Exists(Path.Combine(Profiles.StoreFolder("synced"), "skills"))
                || File.Exists(Profiles.SwappingPath))
                return Fail("a switch during a sync of the stores is refused and changes nothing");

            Directory.Delete(Profiles.StoreFolder("local"), true); // a first Local again: its copy goes when settings.json stops the switch
            bool firstLocked;
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                firstLocked = SwapProfiles("local");
            if (firstLocked || _settings.Frozen || !File.ReadAllBytes(file).SequenceEqual(bytes) || !File.Exists(skill) || Directory.Exists(Profiles.StoreFolder("local"))
                || Directory.Exists(Path.Combine(Profiles.StoreFolder("synced"), "skills")) || File.Exists(Profiles.SwappingPath))
                return Fail("a first switch that settings.json stopped moves the stores back and recycles the copy");
        }
        finally
        {
            if (_storesOne.CurrentCount == 0) // a switch made before a failed check
                _storesOne.Release();
            loadFailed.SetValue(_settings, false);
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, key);
            (_settings.Frozen, _syncOffline) = (false, false);
            (_settings.Theme, _settings.ShareHost, _settings.SyncMode, _settings.ShareModels, _settings.FeedsSyncedHost, _settings.SkillsSyncedHost) = saved;
            _settings.Save();
            try { Directory.Delete(Profiles.Folder, true); } catch (IOException) { }
            try { Directory.Delete(hadSkills ? Path.GetDirectoryName(skill)! : AppSettings.SkillsRoot, true); } catch (IOException) { } // the smoke's own folder
            RefreshModeSwitch();
        }
        return true;
    }
}
