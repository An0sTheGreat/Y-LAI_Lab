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
    private bool _workersStale; // WorkflowMode arrived while the models worked or the worker tab had unsaved edits: the cards reload on the next tick
    private List<SyncRecord> _syncPending = []; // worker, role and preset records that arrived meanwhile: applied on the next tick
    private static readonly HashSet<string> CardKinds = ["worker", "role", "worker-preset", "chat-preset"];
    // The cards must not be reloaded now: a reply or run works, or the shown worker has unsaved edits (DiscardWorkerEdits).
    private bool CardsBusy => ModelsWorking || WorkerEditsUnsaved;

    private JsonObject SettingsJson() => JsonSerializer.SerializeToNode(_settings)!.AsObject();

    private void InitSyncApply()
    {
        _syncedSettings = SettingsJson(); // the first snapshot: nothing recorded
        _syncedRoles = ReadRoles();
        _settings.Saved += RecordSettings;
        _tailnetTimer.Tick += (_, _) => ApplyPendingRecords();
    }

    // The held card records (or a held reload) once the cards are free.
    private void ApplyPendingRecords()
    {
        if (CardsBusy || _settings.Frozen)
            return;
        if (_syncPending.Count > 0)
        {
            var held = _syncPending;
            _syncPending = [];
            ApplyRecords(held);
        }
        else if (_workersStale)
        {
            _applying = true;
            try { ReloadSyncedWorkers(); _syncedRoles = ReadRoles(); }
            finally { _applying = false; }
        }
    }

    // The close is certain (OnClosing): held card records go into settings.json and config.json without reloading the cards, so
    // a quit during a reply or with unsaved worker edits never loses them (the store has already moved past them).
    private void FlushPendingRecords()
    {
        if (_settings.Frozen || _syncPending.Count == 0)
            return;
        var held = _syncPending.Where(r => _sync.Get(r.Kind, r.Id) is { } now && now.Changed == r.Changed && now.Device == r.Device).ToList();
        _syncPending = [];
        _applying = true;
        try
        {
            try { ApplySettings(held); }
            catch (Exception x) when (x is JsonException or InvalidOperationException)
            {
                foreach (var r in held)
                    try { ApplySettings([r]); }
                    catch (Exception y) when (y is JsonException or InvalidOperationException) { Log($"Sync: skipped a setting from another PC: {r.Kind} {r.Id}"); }
            }
            ApplyRoles(held.Where(r => r.Kind == "role" && r.Payload is { ValueKind: JsonValueKind.Object }).ToList());
        }
        catch (Exception x) { Log("Sync: the held changes from another PC were not all saved: " + x.Message); }
        finally { _applying = false; }
    }

    private void RecordSettings()
    {
        if (_settings.Frozen || !SyncsRecords || _applying)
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
        if (_settings.Frozen || !SyncsRecords || _applying)
            return;
        var now = ReadRoles();
        foreach (var (role, text) in now)
            if (_syncedRoles.GetValueOrDefault(role) != text)
                RecordChange("role", role, JsonSerializer.Deserialize<JsonElement>(text));
        _syncedRoles = now;
    }

    // Never throws: it runs after a background sync (SyncNowAsync, ServeSync). Card records wait while CardsBusy; a record a newer
    // one (a local edit, say) replaced in the store meanwhile is not applied; one that does not fit AppSettings is skipped.
    private void ApplyRecords(IReadOnlyList<SyncRecord> changed)
    {
        if (_settings.Frozen || changed.Count == 0)
            return;
        var hold = CardsBusy;
        _syncPending.AddRange(changed.Where(r => hold && CardKinds.Contains(r.Kind)));
        var apply = changed.Where(r => !(hold && CardKinds.Contains(r.Kind))
            && _sync.Get(r.Kind, r.Id) is { } now && now.Changed == r.Changed && now.Device == r.Device).ToList();
        if (apply.Count == 0)
            return;
        _applying = true;
        try
        {
            try { ApplySettings(apply); }
            catch (Exception x) when (x is JsonException or InvalidOperationException) // one at a time: a bad one does not block the rest
            {
                foreach (var r in apply)
                    try { ApplySettings([r]); }
                    catch (Exception y) when (y is JsonException or InvalidOperationException) { Log($"Sync: skipped a setting from another PC: {r.Kind} {r.Id}"); }
            }
            _syncedSettings = SettingsJson();
            ApplyRoles(apply.Where(r => r.Kind == "role" && r.Payload is { ValueKind: JsonValueKind.Object }).ToList());
            RefreshAfterSync(apply.Select(r => r.Kind == "setting" ? r.Id : r.Kind).ToHashSet());
            _syncedRoles = ReadRoles(); // what the reload's SyncCustomWorkers wrote too
        }
        catch (Exception x) { Log("Sync: the changes from another PC were not all applied: " + x.Message); } // never the error dialog
        finally { _applying = false; }
    }

    // records into _settings (every member but the DeviceOnly ones), saved. Throws JsonException or InvalidOperationException when
    // they do not make an AppSettings; _settings is then unchanged.
    private void ApplySettings(List<SyncRecord> records)
    {
        var current = SettingsJson();
        var next = SettingsRecords.Apply(current, records);
        if (JsonNode.DeepEquals(current, next) || next.Deserialize<AppSettings>() is not { } incoming)
            return;
        foreach (var p in typeof(AppSettings).GetProperties(BindingFlags.Instance | BindingFlags.Public))
            if (p.SetMethod is { IsPublic: true } && p.GetMethod is { IsPublic: true } && !Profiles.DeviceOnly.Contains(p.Name)
                && p.GetCustomAttribute<JsonIgnoreAttribute>() is null)
                p.SetValue(_settings, p.GetValue(incoming));
        _settings.Save();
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

    // ApplyPreset's reload of the cards; while CardsBusy it waits for the next tick (_workersStale).
    private void ReloadSyncedWorkers()
    {
        if (CardsBusy)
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

    // The Settings page's controls (and the chat chips' switches) from _settings: at start (InitChat), and after records are
    // applied. Handlers that check _initializing stay out; the others find the value already saved.
    private void RefreshSettingsControls()
    {
        var was = _initializing;
        _initializing = true;
        try
        {
            ChatKeepToggle.IsChecked = _settings.ChatKeepLoaded;
            RefreshMultiModel();
            CenterChatToggle.IsChecked = _settings.CenterChat;
            ContextPercentToggle.IsChecked = _settings.ContextPercent;
            SuggestNextToggle.IsChecked = _settings.SuggestNext;
            ChatThinkingToggle.IsChecked = CodeThinkingToggle.IsChecked = _settings.ViewThinking;
            CodeReviewerToggle.IsChecked = _settings.ReviewEveryTurn;
            ShowFooterPath();
            SelectTagged(ReadingSizeBox, _settings.ReadingSize);
            SelectTagged(EmojiBox, _settings.Emoji);
            SelectTagged(LinkOpenBox, _settings.LinkOpen);
            FollowTabsSlider.Value = _settings.FollowTabs is >= 3 and <= 10 ? _settings.FollowTabs : 11;
            FollowTabs_Changed(FollowTabsSlider, new RoutedPropertyChangedEventArgs<double>(0, FollowTabsSlider.Value)); // the label
            ShowWorkflowMode();
            ShowSettingHints();
            InitNotify();
            RefreshPonytailSetting();
            SandboxNetworkToggle.IsChecked = _settings.SandboxNetwork;
            FullAccessToggle.IsChecked = _settings.FullAccess;
            ComputerToggle.IsChecked = _settings.ComputerUse;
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
    // control and is not recorded back; an applied worker renames its card and keeps this PC's model path; a bad record is
    // skipped; a superseded one is not applied; card records wait while the models work; a frozen window changes nothing.
    private bool SettingsSyncSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine($"ui-smoke: settings sync: {what}"); return false; }
        var at = DateTime.UtcNow.AddMinutes(1);
        SyncRecord R(string kind, string id, object payload) // taken from another PC: in the store, as Exchange leaves it
        {
            var r = new SyncRecord(kind, id, 1, at = at.AddSeconds(1), "OTHER", false, JsonSerializer.SerializeToElement(payload));
            _sync.Merge(r);
            return r;
        }
        var (store, theme, primary, workers) = (_sync, _settings.Theme, _settings.ShareModels, _settings.Workers.Select(w => w.Clone()).ToList());
        var (center, emoji) = (_settings.CenterChat, _settings.Emoji);
        var scratch = Path.Combine(AppSettings.DataRoot, "settings-sync-smoke");
        try
        {
            _sync = SyncStore.Open(scratch);
            _settings.ShareModels = false; // the set-up, not syncing (this smoke runs in Local mode): nothing recorded
            _settings.Theme = "Graphite";
            _settings.Workers.Add(new WorkerSetting { Id = "smoke-sync-w", Title = "A", Custom = true, ModelPath = @"C:\m\a.gguf" });
            _settings.Save();
            ReloadSyncedWorkers();
            SaveWorkers(); // the built-in cards in _settings too, as after any save
            _settings.ShareModels = true;
            (_syncedSettings, _syncedRoles) = (SettingsJson(), ReadRoles());

            _settings.Theme = "Oled";
            _settings.Save();
            if (_sync.Waiting != 1 || _sync.Get("setting", "Theme") is not { Payload: { } oled } || oled.GetString() != "Oled")
                return Fail($"a saved Theme is one setting|Theme record in the outbox ({_sync.Waiting} waiting)");

            ApplyRecords([R("setting", "Theme", "Gold")]);
            if (_settings.Theme != "Gold" || ThemeGoldRadio.IsChecked != true)
                return Fail($"an applied Theme sets the setting and its radio ({_settings.Theme}, Gold radio {ThemeGoldRadio.IsChecked})");
            if (_sync.Waiting != 1 || _sync.Get("setting", "Theme")?.Device != "OTHER")
                return Fail($"an applied record is not re-recorded ({_sync.Waiting} waiting, {_sync.Get("setting", "Theme")?.Device})");

            ApplyRecords([R("worker", "smoke-sync-w", new { Id = "smoke-sync-w", Title = "B", Custom = true, ModelPath = @"D:\other.gguf" })]);
            if (CardFor("smoke-sync-w") is not { } card || card.Title != "B" || card.Config.ModelPath != @"C:\m\a.gguf")
                return Fail($"an applied worker renames its card and keeps this PC's ModelPath ({CardFor("smoke-sync-w")?.Title}, {CardFor("smoke-sync-w")?.Config.ModelPath})");
            if (_sync.Waiting != 1)
                return Fail($"an applied worker is not re-recorded ({_sync.Waiting} waiting)");

            var less = _settings.Emoji == "less" ? "more" : "less";
            try { ApplyRecords([R("setting", "Theme", 5), R("setting", "Emoji", less)]); }
            catch (Exception x) { return Fail("a bad record throws out of ApplyRecords: " + x.Message); }
            if (_settings.Emoji != less || _settings.Theme != "Gold")
                return Fail($"a bad record is skipped and the rest applied (Emoji {_settings.Emoji}, Theme {_settings.Theme})");

            var stale = R("setting", "Theme", "Parchment");
            _settings.Theme = "Flat";
            _settings.Save(); // a local edit after it was taken: newer
            ApplyRecords([stale]);
            if (_settings.Theme != "Flat")
                return Fail($"a record a local edit superseded is not applied ({_settings.Theme})");

            ApplyRecords([R("setting", "CenterChat", !_settings.CenterChat)]);
            if (CenterChatToggle.IsChecked != _settings.CenterChat || _settings.CenterChat == center)
                return Fail($"an applied CenterChat shows on its switch ({_settings.CenterChat}, switch {CenterChatToggle.IsChecked})");

            _chatBusy = true; // a reply works: the cards stay as they are
            ApplyRecords([R("worker", "smoke-sync-w", new { Id = "smoke-sync-w", Title = "C", Custom = true }),
                R("worker", "smoke-sync-n", new { Id = "smoke-sync-n", Title = "N", Custom = true })]);
            if (_settings.Workers.FirstOrDefault(w => w.Id == "smoke-sync-w")?.Title != "B" || _settings.Workers.Any(w => w.Id == "smoke-sync-n")
                || _syncPending.Count != 2)
                return Fail($"worker records wait while a reply works ({_settings.Workers.FirstOrDefault(w => w.Id == "smoke-sync-w")?.Title}, {_syncPending.Count} pending)");
            var waiting = _sync.Waiting;
            SaveWorkers(); // the cards saved meanwhile: neither worker is recorded back (or tombstoned)
            if (_sync.Waiting != waiting || _sync.Get("worker", "smoke-sync-w")?.Device != "OTHER" || _sync.Get("worker", "smoke-sync-n")?.Device != "OTHER")
                return Fail($"a save while worker records wait records none of them ({_sync.Waiting} waiting, was {waiting})");
            ApplyPendingRecords(); // still working: they keep waiting
            _chatBusy = false;
            ApplyPendingRecords(); // the next tick
            if (CardFor("smoke-sync-w")?.Title != "C" || CardFor("smoke-sync-n") is null || _syncPending.Count != 0)
                return Fail($"waiting worker records apply on the next free tick ({CardFor("smoke-sync-w")?.Title}, {CardFor("smoke-sync-n")?.Title}, {_syncPending.Count} pending)");

            _chatBusy = true; // held again, then the app closes before the next free tick
            ApplyRecords([R("worker", "smoke-sync-w", new { Id = "smoke-sync-w", Title = "D", Custom = true })]);
            FlushPendingRecords(); // OnClosing
            _chatBusy = false;
            if (_syncPending.Count != 0 || !File.ReadAllText(Path.Combine(AppSettings.DataRoot, "settings.json")).Contains("\"Title\":\"D\""))
                return Fail($"a held worker record reaches settings.json when the app closes ({_syncPending.Count} pending)");

            byte[] Disk() => [.. File.ReadAllBytes(AppSettings.FilePath), .. WorkerConfigTargets().Where(File.Exists).SelectMany(File.ReadAllBytes)];
            var disk = Disk();
            _settings.Frozen = true;
            ApplyRecords([R("setting", "Theme", "Glass"), R("worker", "smoke-sync-w", new { Id = "smoke-sync-w", Title = "D", Custom = true })]);
            _settings.Frozen = false;
            if (_settings.Theme != "Flat" || !Disk().SequenceEqual(disk))
                return Fail($"a frozen window applies nothing ({_settings.Theme})");
        }
        finally
        {
            (_chatBusy, _settings.Frozen, _syncPending) = (false, false, []);
            _applying = true; // the restore is not an edit
            (_settings.Theme, _settings.ShareModels, _settings.Workers, _settings.CenterChat, _settings.Emoji) = (theme, primary, workers, center, emoji);
            _settings.Save();
            ApplyTheme();
            ApplyChatWidth();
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
