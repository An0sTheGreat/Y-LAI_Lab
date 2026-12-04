using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Windows;

namespace AgentOrchestrator;

// Synced mode's settings, workers, presets and built-in roles as records (SYNCED-BUILD.md, SettingsRecords.cs): a save records
// what changed since the last snapshot (RecordSettings, RecordRoles); records taken from the primary (or, on the primary, from a
// device) are applied to the settings and config.json, then the UI shows them (ApplyRecords, RefreshAfterSync).
public partial class MainWindow
{
    // The primary, or a device in Synced mode with the key.
    private bool SyncsRecords => _settings.ShareModels || FeedsConnected;
    private JsonObject? _syncedSettings; // the settings last recorded or applied
    private Dictionary<string, string> _syncedRoles = []; // role -> its config.json object, paths stripped, last recorded or applied
    private bool _applying; // records being applied (or a profile swapped in): its saves are not edits to record
    private bool _workersStale; // workers or roles arrived while the models worked: the cards reload on the next tick

    private JsonObject SettingsJson() => JsonSerializer.SerializeToNode(_settings)!.AsObject();

    private void InitSyncApply()
    {
        _syncedSettings = SettingsJson(); // the first snapshot: nothing recorded
        _syncedRoles = ReadRoles();
        _settings.Saved += RecordSettings;
        _tailnetTimer.Tick += (_, _) =>
        {
            if (!_workersStale || ModelsWorking)
                return;
            _applying = true;
            try { ReloadSyncedWorkers(); _syncedRoles = ReadRoles(); }
            finally { _applying = false; }
        };
    }

    private void RecordSettings()
    {
        if (!SyncsRecords || _applying)
            return;
        var now = SettingsJson();
        foreach (var (kind, id, payload) in SettingsRecords.Diff(_syncedSettings ?? now, now))
            RecordChange(kind, id, payload is null ? null : JsonSerializer.SerializeToElement(payload));
        _syncedSettings = now;
    }

    // The built-in roles' config.json objects (WorkerConfigTargets()[0]), paths stripped; empty when there is none.
    private Dictionary<string, string> ReadRoles(bool stripped = true)
    {
        var roles = new Dictionary<string, string>();
        try
        {
            if (_workflowRoot is null || WorkerConfigTargets() is not [var path, ..] || !File.Exists(path)
                || (JsonNode.Parse(File.ReadAllText(path)) as JsonObject)?["roles"] is not JsonObject all)
                return roles;
            foreach (var role in LauncherLogic.BuiltInRoles.Concat(LauncherLogic.FollowerRoles))
                if (all[role] is JsonObject o)
                    roles[role] = stripped ? SettingsRecords.Role(o.ToJsonString()) : o.ToJsonString();
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException) { }
        return roles;
    }

    // After a successful WriteConfigs or SyncCustomWorkers: each built-in role that changed is one "role" record.
    private void RecordRoles()
    {
        if (!SyncsRecords || _applying)
            return;
        var now = ReadRoles();
        foreach (var (role, text) in now)
            if (_syncedRoles.GetValueOrDefault(role) != text)
                RecordChange("role", role, JsonSerializer.Deserialize<JsonElement>(text));
        _syncedRoles = now;
    }

    private void ApplyRecords(IReadOnlyList<SyncRecord> changed)
    {
        if (changed.Count == 0)
            return;
        _applying = true;
        try
        {
            var current = SettingsJson();
            var next = SettingsRecords.Apply(current, changed);
            if (!JsonNode.DeepEquals(current, next) && next.Deserialize<AppSettings>() is { } incoming)
            {
                foreach (var p in typeof(AppSettings).GetProperties(BindingFlags.Instance | BindingFlags.Public))
                    if (p.SetMethod is { IsPublic: true } && p.GetMethod is { IsPublic: true } && !Profiles.DeviceOnly.Contains(p.Name)
                        && p.GetCustomAttribute<JsonIgnoreAttribute>() is null)
                        p.SetValue(_settings, p.GetValue(incoming));
                _settings.Save();
            }
            _syncedSettings = SettingsJson();
            ApplyRoles(changed.Where(r => r.Kind == "role" && r.Payload is not null).ToList());
            RefreshAfterSync(changed.Select(r => r.Kind == "setting" ? r.Id : r.Kind).ToHashSet());
            _syncedRoles = ReadRoles(); // what the reload's SyncCustomWorkers wrote too
        }
        finally { _applying = false; }
    }

    // Each role record into config.json with this PC's paths; the other roles as they are (ApplyPresetRoles resets a follower
    // the preset lacks).
    private void ApplyRoles(List<SyncRecord> roles)
    {
        if (roles.Count == 0 || _workflowRoot is null || WorkerConfigTargets() is not { Length: > 0 } targets)
            return;
        var preset = new WorkerPreset { Name = "sync", Roles = ReadRoles(stripped: false) };
        foreach (var r in roles)
            preset.Roles[r.Id] = SettingsRecords.Role(r.Payload!.Value.GetRawText(), preset.Roles.GetValueOrDefault(r.Id, ""));
        try
        {
            if (WriteConfigs(targets, path => LauncherLogic.ApplyPresetRoles(path, preset) ? null : $"{path} is missing") is { } problem)
                Log("Sync: the built-in roles were not written: " + problem);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            Log("Sync: the built-in roles were not written: " + x.Message);
        }
    }

    // changed: the setting members and the other record kinds that arrived.
    private void RefreshAfterSync(IReadOnlySet<string> kinds)
    {
        if (kinds.Contains("Theme") || kinds.Contains("ThemeAccents"))
            ApplyTheme();
        if (kinds.Contains("CenterChat") || kinds.Contains("ReadingSize"))
            ApplyChatWidth();
        if (kinds.Contains("ImageQuants"))
            foreach (var (id, main) in _settings.ImageQuants)
                ImageGen.SetQuant(id, main);
        RefreshPresetButtons();
        RefreshSidebarList();
        if (kinds.Contains("worker") || kinds.Contains("role") || kinds.Contains("WorkflowMode"))
            ReloadSyncedWorkers();
        RefreshSettingsControls();
    }

    // ApplyPreset's reload of the cards; while the models work it waits for the next tick (_workersStale).
    private void ReloadSyncedWorkers()
    {
        if (ModelsWorking)
        {
            _workersStale = true;
            return;
        }
        _workersStale = false;
        var keepRole = _shownWorker?.Role;
        HoldWorkerTab(() =>
        {
            _cards.Clear();
            LoadWorkers();
            SyncCustomWorkers(); // config.json's custom workers follow the cards
            PrefillCards();
            SelectWorker(_cards.FirstOrDefault(c => c.Role == keepRole) ?? FirstVisibleWorker());
            RefreshWorkerTab(force: true);
        });
    }

    // The Settings page's controls from _settings (at start, and after records are applied); their handlers stay out meanwhile.
    private void RefreshSettingsControls()
    {
        var was = _initializing;
        _initializing = true;
        try
        {
            ThemeFlatRadio.IsChecked = _settings.Theme == "Flat";
            ThemeGoldRadio.IsChecked = _settings.Theme == "Gold";
            ThemeGlassRadio.IsChecked = _settings.Theme == "Glass";
            ThemeOledRadio.IsChecked = _settings.Theme == "Oled";
            ThemeGraphiteRadio.IsChecked = _settings.Theme == "Graphite";
            ThemeParchmentRadio.IsChecked = _settings.Theme == "Parchment";
            ThemeParchmentDarkRadio.IsChecked = _settings.Theme == "ParchmentDark";
            ThemeBeautifulRadio.IsChecked = _settings.Theme == "Beautiful";
        }
        finally { _initializing = was; }
    }

    // --ui-smoke, on a scratch store as the primary: a save records the change; an applied record changes the setting and its
    // control and is not recorded back; an applied worker renames its card and keeps this PC's model path.
    private bool SettingsSyncSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine($"ui-smoke: settings sync: {what}"); return false; }
        static SyncRecord R(string kind, string id, object payload) =>
            new(kind, id, 1, DateTime.UtcNow.AddMinutes(1), "OTHER", false, JsonSerializer.SerializeToElement(payload));
        var (store, theme, primary, workers) = (_sync, _settings.Theme, _settings.ShareModels, _settings.Workers.Select(w => w.Clone()).ToList());
        var scratch = Path.Combine(AppSettings.DataRoot, "settings-sync-smoke");
        try
        {
            _sync = SyncStore.Open(scratch);
            _settings.ShareModels = false; // the set-up, not syncing (this smoke runs in Local mode): nothing recorded
            _settings.Theme = "Graphite";
            _settings.Workers.Add(new WorkerSetting { Id = "smoke-sync-w", Title = "A", Custom = true, ModelPath = @"C:\m\a.gguf" });
            _settings.Save();
            ReloadSyncedWorkers();
            _settings.ShareModels = true;
            (_syncedSettings, _syncedRoles) = (SettingsJson(), ReadRoles());

            _settings.Theme = "Oled";
            _settings.Save();
            if (_sync.Waiting != 1 || _sync.Get("setting", "Theme") is not { Payload: { } oled } || oled.GetString() != "Oled")
                return Fail($"a saved Theme is one setting|Theme record in the outbox ({_sync.Waiting} waiting)");

            ApplyRecords([R("setting", "Theme", "Gold")]);
            if (_settings.Theme != "Gold" || ThemeGoldRadio.IsChecked != true)
                return Fail($"an applied Theme sets the setting and its radio ({_settings.Theme}, Gold radio {ThemeGoldRadio.IsChecked})");
            if (_sync.Waiting != 1 || _sync.Get("setting", "Theme")?.Payload?.GetString() != "Oled")
                return Fail($"an applied record is not re-recorded ({_sync.Waiting} waiting)");

            ApplyRecords([R("worker", "smoke-sync-w", new { Id = "smoke-sync-w", Title = "B", Custom = true, ModelPath = @"D:\other.gguf" })]);
            if (CardFor("smoke-sync-w") is not { } card || card.Title != "B" || card.Config.ModelPath != @"C:\m\a.gguf")
                return Fail($"an applied worker renames its card and keeps this PC's ModelPath ({CardFor("smoke-sync-w")?.Title}, {CardFor("smoke-sync-w")?.Config.ModelPath})");
            if (_sync.Waiting != 1)
                return Fail($"an applied worker is not re-recorded ({_sync.Waiting} waiting)");
        }
        finally
        {
            _applying = true; // the restore is not an edit
            (_settings.Theme, _settings.ShareModels, _settings.Workers) = (theme, primary, workers);
            _settings.Save();
            ApplyTheme();
            RefreshSettingsControls();
            ReloadSyncedWorkers();
            _applying = false;
            _syncedSettings = SettingsJson();
            _sync = store;
            try { Directory.Delete(scratch, true); } catch (IOException) { }
        }
        return true;
    }
}
