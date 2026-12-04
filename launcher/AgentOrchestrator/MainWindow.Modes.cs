using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;

namespace AgentOrchestrator;

// The mode switch at the top of the sidebar (SYNCED-BUILD.md): Local runs this device's own setup, Synced the one shared with the
// primary (Remote comes later). Each mode's setup is a profile (Profiles.cs); a switch saves the outgoing one, writes the incoming
// one into settings.json and the worker configs, and restarts the app on it. The primary has no modes: "★ Primary" instead.
public partial class MainWindow
{
    // Connected to a primary: its host and the key to reach it (FeedsConnected adds "not in Local mode").
    private bool ConnectedToPrimary => !_settings.ShareModels && _settings.ShareHost.Length > 0 && WebKey(ModelShare.KeyEnv) is not null;

    private void RefreshModeSwitch()
    {
        var (primary, mode) = (_settings.ShareModels, _settings.SyncMode);
        ModeSwitch.Visibility = primary ? Visibility.Collapsed : Visibility.Visible;
        PrimaryBadge.Visibility = primary ? Visibility.Visible : Visibility.Collapsed;
        ModeLocal.IsChecked = mode == "local";
        ModeSynced.IsChecked = mode == "synced";
        ModeRemote.IsChecked = mode == "remote";
        ModeSynced.IsEnabled = ConnectedToPrimary || mode == "synced";
    }

    private void Mode_Click(object sender, RoutedEventArgs e)
    {
        RefreshModeSwitch(); // the toggle shows the mode this PC runs in until a switch restarts it
        SwitchMode((string)((FrameworkElement)sender).Tag);
    }

    private void SwitchMode(string to)
    {
        if (Profiles.SwitchRefusal(_settings.SyncMode, to, _settings.ShareModels, ConnectedToPrimary, ModelsWorking) is { } refused)
        {
            Toast(refused, "#F7C873");
            return;
        }
        if (_settings.SyncMode == to || !DiscardWorkerEdits()) // unsaved worker edits would cancel the close after the swap
            return;
        if (to == "local" && !File.Exists(Profiles.PathOf("local")) &&
            AskDialog("Switch to Local", "Your synced setup is kept; Local uses this device's own", "Switch") is null)
            return;
        if (!SwapProfiles(to))
            return;
        Process.Start(Environment.ProcessPath!, $"--after {Environment.ProcessId}"); // App.OnStartup waits for this process to end
        Quit();
    }

    // The swap without the restart (the --ui-smoke calls it): false, with a toast, when nothing was switched. On true the new
    // settings.json is written and _settings is Frozen: this window's settings never save over it.
    internal bool SwapProfiles(string to)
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
            var outgoing = LauncherLogic.CapturePreset(from, LauncherLogic.EnsureWorkerConfig(_workflowRoot!), CurrentWorkers());
            Profiles.Write(Profiles.PathOf(from), current, outgoing);
            var (settings, workers) = incoming ?? (current, outgoing); // the first use of a profile starts as a copy of this one
            var targets = WorkerConfigTargets();
            if (targets.Length > 0 && WriteConfigs(targets, path => LauncherLogic.ApplyPresetRoles(path, workers) ? null : $"{path} is missing") is { } missing)
            {
                Toast($"Could not switch: {missing}", "#FF667A");
                return false;
            }
            var next = AppSettings.Parse(Profiles.Overlay(current, settings).ToJsonString());
            next.Workers = workers.Workers;
            next.SyncMode = to;
            next.Save();
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            Toast($"Could not switch: {x.Message}", "#FF667A");
            return false;
        }
        _settings.Frozen = true;
        return true;
    }

    // --ui-smoke: the switch on a fresh data folder (no ShareHost): Local, Synced unavailable, Remote not yet. Then, in that scratch
    // folder, the badge on a primary, and the swap: Synced (Gold) to Local, Oled there, back to Synced. Synchronous: no tick runs a
    // sync against the made-up primary meanwhile.
    private bool ModeSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine($"ui-smoke: mode switch: {what}"); return false; }
        if (ModeLocal is null || ModeSynced is null || ModeRemote is null)
            return Fail("ModeLocal, ModeSynced and ModeRemote exist");
        if (ModeRemote.IsEnabled)
            return Fail("Remote is not enabled");
        if (ModeLocal.IsChecked != true || ModeSynced.IsEnabled)
            return Fail($"a fresh folder is Local with Synced unavailable (local {ModeLocal.IsChecked}, synced enabled {ModeSynced.IsEnabled})");

        var saved = (_settings.Theme, _settings.ShareHost, _settings.SyncMode, _settings.ShareModels);
        var key = Environment.GetEnvironmentVariable(ModelShare.KeyEnv);
        var file = Path.Combine(AppSettings.DataRoot, "settings.json");
        string? Saved(string name) => JsonNode.Parse(File.ReadAllText(file))?[name]?.GetValue<string>();
        try
        {
            _settings.ShareModels = true;
            RefreshModeSwitch();
            if (ModeSwitch.Visibility != Visibility.Collapsed || PrimaryBadge.Visibility != Visibility.Visible || PrimaryBadge.Text != "★ Primary")
                return Fail("the primary shows ★ Primary in place of the switch");
            _settings.ShareModels = false;

            (_settings.Theme, _settings.ShareHost, _settings.SyncMode) = ("Gold", "100.64.0.1", "synced");
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, "smoke-key"); // this process only
            _settings.Save();
            RefreshModeSwitch();
            if (ModeSynced.IsChecked != true || !ModeSynced.IsEnabled || !FeedsConnected)
                return Fail("connected in Synced: Synced shows and the memory, feeds and skills syncs run");
            if (!SwapProfiles("local") || !_settings.Frozen || Saved("Theme") != "Gold" || Saved("SyncMode") != "local" || Saved("ShareHost") != "100.64.0.1")
                return Fail("the first switch to Local starts from the synced setup and keeps ShareHost");
            _settings.Theme = "Oled";
            _settings.Save();
            if (Saved("Theme") != "Gold")
                return Fail("the closing window's Frozen settings never save over the switch's");

            (_settings.Frozen, _settings.SyncMode, _settings.Theme) = (false, "local", "Oled"); // as the restarted app, after a change
            if (FeedsConnected)
                return Fail("Local mode stops the memory, feeds and skills syncs");
            if (!SwapProfiles("synced") || Saved("Theme") != "Gold" || Saved("ShareHost") != "100.64.0.1" || Saved("SyncMode") != "synced")
                return Fail($"back to Synced: its own Gold and the ShareHost (theme {Saved("Theme")}, host {Saved("ShareHost")})");
            if (JsonNode.Parse(File.ReadAllText(Profiles.PathOf("local")))?["settings"]?["Theme"]?.GetValue<string>() != "Oled")
                return Fail("local.json keeps Local's Oled");
        }
        finally
        {
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, key);
            _settings.Frozen = false;
            (_settings.Theme, _settings.ShareHost, _settings.SyncMode, _settings.ShareModels) = saved;
            _settings.Save();
            try { Directory.Delete(Profiles.Folder, true); } catch (IOException) { }
            RefreshModeSwitch();
        }
        return true;
    }
}
