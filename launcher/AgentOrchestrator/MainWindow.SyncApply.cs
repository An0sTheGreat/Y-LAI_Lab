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
        _heldUntilPull = !_settings.ShareModels;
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

    // Settings, workers, presets and roles are not recorded when Frozen, not syncing or applying, nor on a device while its primary
    // is too old to sync (404): its first join has not run, so its own setup must not wait in the outbox for the primary's update.
    private bool NotRecordingSetup => _settings.Frozen || !SyncsRecords || _applying || _heldUntilPull
        || _syncNeedsUpdate && !_settings.ShareModels && _sync.Epoch.Length == 0 && !_sync.Forgot; // a joined device keeps recording

    // A PC that starts as a device holds its setup changes (they stay in the snapshot's diff) until this session's first pull
    // (EndHold): its settings may be days behind the primary's, and a save stamped now would beat newer edits made elsewhere.
    // ponytail: held changes live in memory; a restart before the primary answers drops them from sync (the PC keeps them).
    private bool _heldUntilPull;

    // The first pull's records are taken (about to be applied), or this PC answered a device as the primary: what was held is
    // recorded now, except the keys the pull brought, which take the primary's (ApplyRecords).
    private void EndHold(IReadOnlyList<SyncRecord> pulled)
    {
        if (!_heldUntilPull)
            return;
        _heldUntilPull = false;
        if (NotRecordingSetup)
            return;
        var keys = pulled.Select(r => (r.Kind, r.Id)).ToHashSet();
        var (settings, roles) = (SettingsJson(), ReadRoles());
        var held = SettingsRecords.HeldChanges(_syncedSettings ?? settings, settings, keys);
        (_syncedSettings, var rolesBefore, _syncedRoles) = (settings, _syncedRoles, roles);
        foreach (var (kind, id, payload) in held)
            RecordChange(kind, id, payload is null ? null : JsonSerializer.SerializeToElement(payload));
        foreach (var (role, text) in roles)
            if (rolesBefore.GetValueOrDefault(role) != text && !keys.Contains(("role", role)))
                RecordChange("role", role, JsonSerializer.Deserialize<JsonElement>(text));
    }

    private void RecordSettings()
    {
        if (NotRecordingSetup)
            return; // _syncedSettings stays: an edit meanwhile is still a change once the primary syncs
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
        if (NotRecordingSetup)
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
        if (apply.Where(r => StoreKinds.Contains(r.Kind)).ToList() is { Count: > 0 } stores)
        {
            _storesArriving.AddRange(stores); // before any await: a scan skips these
            _ = ApplyStoresAsync(stores);
            apply = apply.Except(stores).ToList();
        }
        if (apply.Where(r => r.Kind is "profile" or "usage").ToList() is { Count: > 0 } mine)
        {
            ApplyProfileRecords(mine);
            apply = apply.Except(mine).ToList();
        }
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

    // ---- the profile ("profile" record, id "me": name, picture, when it changed) and usage ("usage" records, one per PC by name)

    private string _pcName = Environment.MachineName; // this PC's usage record id; StoreSyncSmoke plays two PCs

    // After the name or picture is edited here (MainWindow.Profile.cs); never for one taken from another PC (_applying).
    // ownTime: stamped with the profile's own edit time, not now, so a newer edit still on its way from another PC wins (the seed, and
    // a push from a not-yet-updated PC).
    private void RecordProfile(bool ownTime = false)
    {
        if (_settings.Frozen || !SyncsRecords || _applying)
            return;
        var own = OwnProfile();
        var at = own.Changed.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(own.Changed, DateTimeKind.Utc) : own.Changed.ToUniversalTime();
        if (ownTime && _sync.Get("profile", "me") is { } held && held.Changed >= at)
            return; // the store already holds a newer profile: recording an older one would beat it by the store's +1 ms floor
        RecordChange("profile", "me", StoreRecords.ProfilePayload(own.Name, own.Png, own.Changed), ownTime ? at : null);
    }

    // The primary only, once (each sync, SyncNowAsync): a profile not edited since this update has no record, and an updated PC no
    // longer asks /share/profile, so one joining now would never get it. Never a device: its fresh record would beat the primary's.
    private void SeedProfile()
    {
        if (_settings.ShareModels && _sync.Get("profile", "me") is null) // a primary's own SyncMode is usually "local": not checked
            RecordProfile(ownTime: true);
    }

    // The primary only (each sync, and before each Exchange in ServeSync): every setting, list item and built-in role with no record
    // yet is recorded as of the Unix epoch, so a joining device gets the primary's untouched setup and any real edit beats it.
    // Never a device: its own setup must not reach the primary.
    private void SeedSetup()
    {
        if (!_settings.ShareModels || _settings.Frozen)
            return;
        var seeds = SettingsRecords.Diff(new JsonObject(), SettingsJson()).Select(c => (c.Kind, c.Id, c.Payload is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(c.Payload)))
            .Concat(ReadRoles().Select(r => ("role", r.Key, (JsonElement?)JsonSerializer.Deserialize<JsonElement>(r.Value))));
        var seeded = false;
        foreach (var (kind, id, payload) in seeds)
            if (payload is not null && _sync.Get(kind, id) is null)
            {
                _sync.Put(kind, id, payload, Environment.MachineName, DateTime.UnixEpoch);
                seeded = true;
            }
        if (seeded)
            SaveSync();
    }

    // Each Tailscale tick (TailnetTickAsync): this PC's own usage, when it changed since its record.
    private void RecordOwnUsage()
    {
        if (_settings.Frozen || !SyncsRecords || _applying)
            return;
        if (StoreRecords.UsageChange(_stats.Own(), _sync.Get("usage", _pcName)) is { } payload)
            RecordChange("usage", _pcName, payload);
    }

    // The profile taken with its own time (TakeProfile), not recorded back; other PCs' usage into Others, never this PC's own.
    private void ApplyProfileRecords(List<SyncRecord> records)
    {
        _applying = true;
        try
        {
            if (records.LastOrDefault(r => r is { Kind: "profile", Id: "me", Deleted: false, Payload: not null }) is { } r
                && StoreRecords.ProfileFrom(r.Payload!.Value) is var (name, png, changed))
                TakeProfile(new(name, png ?? "", changed), picture: png is not null);
            if (StoreRecords.TakeUsage(_stats, records, _pcName))
            {
                _stats.Save();
                RefreshProfile();
            }
        }
        catch (Exception x) { Log("Sync: the profile or usage from another PC was not applied: " + x.Message); }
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
        if (kinds.Contains("worker") || kinds.Contains("role") || kinds.Contains("WorkflowMode") || kinds.Contains("start-with")) // Start with gives a custom agent its model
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

    // ---- memory and the Knowledge feeds as records (StoreRecords.cs)

    private static readonly HashSet<string> StoreKinds = ["memory-item", "feed", "skill"];
    // A scan and an apply never overlap: a scan between a feed record's arrival and its apply would read the feed as removed here.
    private readonly SemaphoreSlim _storesOne = new(1, 1);
    private bool _memoryStale, _feedsStale; // an apply failed: the next scan applies every record of that kind first
    // Feed and skill records merged into the store but not yet written here: handed to ApplyStoresAsync (until it is done), or
    // taken by a SyncNowAsync still in its rounds (_syncTaking). A scan meanwhile leaves them alone: feeds.json or the skills
    // folder is behind for them, so it would record the arrived item as removed (or a removed one as added) on every PC. Memory
    // needs no such guard: a missing item is never a removal there, and an older one never replaces a newer record
    // (StoreRecords.MemoryChanges).
    private readonly List<SyncRecord> _storesArriving = [];
    private List<SyncRecord> _syncTaking = [];
    private HashSet<string> Arriving(string kind) => _storesArriving.Concat(_syncTaking).Where(r => r.Kind == kind).Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
    // Skills whose record did not write here (a locked file): the scan tries them again first, and leaves them alone until they do.
    private readonly HashSet<string> _skillsStale = new(StringComparer.OrdinalIgnoreCase);
    private Action<string> _recycleSkill = LauncherLogic.Recycle; // StoreSyncSmoke watches it
    // <data>\sync\skills-here.json: each skill this PC has had on disk -> the record hash an apply last wrote there, or "" when the
    // folder holds this PC's own content. Kept across restarts: a scan tombstones only a skill this PC had (one whose record never
    // landed here is written again, never deleted everywhere); a folder still holding what an apply wrote is behind the store, not
    // an edit; an apply sends a folder holding anything else to the Recycle Bin before it writes over it.
    private (string Path, Dictionary<string, string> Ids)? _skillsHere;
    private bool _skillsHereChanged;

    private Dictionary<string, string> SkillsHere()
    {
        var path = Path.Combine(AppSettings.DataRoot, "sync", "skills-here.json");
        if (_skillsHere is not { } here || here.Path != path)
            _skillsHere = here = (path, new(ReadHere<Dictionary<string, string>>(path) ?? [], StringComparer.OrdinalIgnoreCase));
        return here.Ids;
    }

    private void SaveSkillsHere()
    {
        if (_skillsHereChanged && _skillsHere is { } here && SaveHere(here.Path, here.Ids))
            _skillsHereChanged = false;
    }

    // <data>\sync\feeds-here.json: each feed url this PC has had in feeds.json, as a scan read it there or an apply wrote it (an
    // apply leaves exactly what it wrote). Kept across restarts, as skills-here: a scan tombstones only a url in it; a live record
    // neither here nor in feeds.json never landed (set-feeds failed, or a quit or a Frozen switch before its apply) and is written
    // again. Feeds stay with Synced too (Profiles.StoreFolder).
    private (string Path, HashSet<string> Urls)? _feedsHere;

    private HashSet<string> FeedsHere()
    {
        var path = Path.Combine(AppSettings.DataRoot, "sync", "feeds-here.json");
        if (_feedsHere is not { } here || here.Path != path)
            _feedsHere = here = (path, new(ReadHere<List<string>>(path) ?? []));
        return here.Urls;
    }

    // A here-file: null when there is none or it cannot be read now (nothing tombstoned, more kept). A damaged one is set aside
    // (<name>.bad-<time>, kept for a look, never written over) and read as empty.
    private T? ReadHere<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null; }
        catch (JsonException)
        {
            try { File.Move(path, path + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")); }
            catch (Exception y) when (y is IOException or UnauthorizedAccessException) { }
            Log($"Sync: {Path.GetFileName(path)} could not be read; it was set aside");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        return null;
    }

    // Written whole (a temp file, then moved over it); false (logged) when it could not be.
    private bool SaveHere(string path, object value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value));
            File.Move(path + ".tmp", path, overwrite: true);
            return true;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log($"Sync: could not save {Path.GetFileName(path)}: " + x.Message); return false; }
    }

    private static string? SkillHash(SyncRecord r) =>
        r.Payload is { ValueKind: JsonValueKind.Object } p && p.TryGetProperty("hash", out var h) && h.ValueKind == JsonValueKind.String ? h.GetString() : null;
    // The old memory and feed syncs (MemorySync.cs, FeedSync.cs) give way once the primary answers /share/sync.
    private bool StoresAsRecords => SyncsRecords && !_syncNeedsUpdate;

    // Before each sync round (SyncNowAsync): this PC's memory and feeds, each change one record.
    private async Task ScanStoresAsync()
    {
        await ScanMemoryAsync();
        await ScanFeedsAsync();
        await ScanSkillsAsync();
    }

    // memory.py export against the memory-item records: also after a Memory page change and a chat turn that saved memory.
    private async Task ScanMemoryAsync()
    {
        if (_settings.Frozen || !SyncsRecords)
            return;
        await _storesOne.WaitAsync();
        try
        {
            if (_memoryStale && !await ImportMemoryRecordsAsync(_sync.Records.Where(r => r.Kind == "memory-item").ToList()))
                return;
            var (export, error) = await RunLearningAsync("memory.py", LauncherLogic.LearningFolder, "export");
            if (export is not { ValueKind: JsonValueKind.Object } e || !e.TryGetProperty("records", out var records) || records.ValueKind != JsonValueKind.Array)
            {
                Log("Sync: this PC's memory was not read: " + error);
                return;
            }
            if (_settings.Frozen || !SyncsRecords)
                return;
            var items = records.EnumerateArray().Select(r => JsonNode.Parse(r.GetRawText())).OfType<JsonObject>();
            foreach (var (id, payload) in StoreRecords.MemoryChanges(items, uid => _sync.Get("memory-item", uid)))
                RecordChange("memory-item", id, JsonSerializer.SerializeToElement(payload));
        }
        finally { _storesOne.Release(); }
    }

    // feeds.json against the feed records. change: a knowledge.py command run first (add-feed, remove-feed; feeds for
    // ServeFeedsAsync), under the same lock (an apply
    // meanwhile would write the recorded list over it); its answer is returned.
    private async Task<(JsonElement? Result, string? Error)> ScanFeedsAsync(params string[] change)
    {
        if (_settings.Frozen || !SyncsRecords)
            return change.Length > 0 ? await RunLearningAsync("knowledge.py", [LauncherLogic.LearningFolder, .. change]) : (null, null);
        await _storesOne.WaitAsync();
        try
        {
            if (_feedsStale)
                await SetFeedsAsync();
            var done = change.Length > 0 ? await RunLearningAsync("knowledge.py", [LauncherLogic.LearningFolder, .. change]) : (null, null);
            if (_feedsStale || _settings.Frozen || !SyncsRecords)
                return done;
            if (ReadFeedsFile() is not { } feeds) // none yet (knowledge.py seeds it) or unreadable: never read as every feed removed
                return done;
            var (arriving, had) = (Arriving("feed"), FeedsHere());
            var urls = feeds.OfType<JsonObject>().Select(f => StoreRecords.FeedUrl(f["url"])).OfType<string>().ToHashSet();
            var changed = urls.Count(had.Add) > 0;
            foreach (var (id, payload) in StoreRecords.FeedChanges(feeds.OfType<JsonObject>().Where(f => !arriving.Contains(StoreRecords.FeedUrl(f["url"]) ?? "")),
                _sync.Records.Where(r => !(r.Kind == "feed" && arriving.Contains(r.Id))), had))
            {
                changed |= payload is null && had.Remove(id);
                RecordChange("feed", id, payload is null ? null : JsonSerializer.SerializeToElement(payload));
            }
            if (changed)
                SaveHere(_feedsHere!.Value.Path, had);
            // Behind the store: a live record that never landed here (neither in feeds.json nor ever had). Written again, after this
            // PC's own changes are recorded (set-feeds writes the recorded list, so an unrecorded local add would be lost).
            if (_sync.Records.Any(r => r is { Kind: "feed", Deleted: false } && !arriving.Contains(r.Id) && StoreRecords.FeedUrl(r.Id) == r.Id && !urls.Contains(r.Id) && !had.Contains(r.Id)))
                await SetFeedsAsync();
            return done;
        }
        finally { _storesOne.Release(); }
    }

    // The skills folder (AppSettings.SkillsRoot) against the skill records, each change one record with the folder as its payload:
    // before each sync round and in place of the old skill sync (SyncSkillsAsync). Not while the old one may run (StoresAsRecords):
    // it writes the folder without the lock. No await between the folder's read and the records, so ServeSkills (UI thread) can't
    // write between them.
    // ponytail: hashes every skill on the UI thread each round (the old sync did too); a cached hash by write time if it shows.
    private async Task ScanSkillsAsync(TimeSpan? wait = null)
    {
        if (_settings.Frozen || !StoresAsRecords)
            return;
        if (!await _storesOne.WaitAsync(wait ?? Timeout.InfiniteTimeSpan))
            return; // busy past the wait (the primary answering a sync): an apply still recycles an unrecorded edit
        try
        {
            var root = AppSettings.SkillsRoot;
            if (_settings.Frozen || !StoresAsRecords || !Directory.Exists(root)) // none yet: never read as every skill removed
                return;
            ApplySkills(_skillsStale.ToList(), again: true);
            var (skip, here) = (Arriving("skill"), SkillsHere());
            var states = SkillStates(root).Where(s => !skip.Contains(s.Name)).ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var name in states.Keys.Where(n => here.TryAdd(n, "")))
                _skillsHereChanged = true;
            // Behind the store (a write that failed, before a restart too): a record that never landed here, or a folder still as
            // an apply wrote it. Written again, never recorded back or tombstoned.
            var behind = _sync.Records.Where(r => r.Kind == "skill" && !skip.Contains(r.Id) && (states.GetValueOrDefault(r.Id) is { } s
                ? here.GetValueOrDefault(r.Id) is { Length: > 0 } wrote && wrote == s.Hash && (r.Deleted || SkillHash(r) != wrote)
                : !r.Deleted && !here.ContainsKey(r.Id))).Select(r => r.Id).ToList();
            ApplySkills(behind, again: true);
            skip.UnionWith(_skillsStale);
            skip.UnionWith(behind);
            var local = states.Values.Where(s => !skip.Contains(s.Name)).ToList();
            foreach (var (id, deleted) in StoreRecords.SkillChanges(local, _sync.Records.Where(r => !(r.Kind == "skill" && skip.Contains(r.Id)))))
            {
                _skillsHereChanged = true;
                if (deleted)
                {
                    here.Remove(id);
                    RecordChange("skill", id, null);
                    continue;
                }
                here[id] = ""; // this PC's own content now
                var state = local.First(s => s.Name == id);
                RecordChange("skill", id, JsonSerializer.SerializeToElement(new
                {
                    hash = state.Hash, modified = state.Modified, files = ReadSkillFolder(root, id).Files.Select(f => new { path = f.Path, data = f.Data }),
                }));
            }
            var tooBig = local.Where(s => s.Size > SkillSyncCap).Select(s => s.Name).ToList();
            _skillsNote = tooBig.Count > 0 ? $"Over {SkillSyncCap >> 20} MB, so not synced with the main PC: {string.Join(", ", tooBig)}" : null;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log("Sync: this PC's skills were not read: " + x.Message); }
        finally
        {
            SaveSkillsHere();
            _storesOne.Release();
        }
    }

    // The store's current record for each skill: a live one written (staged, WriteSkillFolder), a tombstone's folder to the Recycle
    // Bin. A folder holding content no record here has (a local edit not scanned yet, or one that lost to a newer edit elsewhere)
    // goes to the Recycle Bin before it is written over. One that fails to write goes in _skillsStale; one that is refused (not a
    // skill) is skipped, and never landing here it is never tombstoned (SkillsHere). again: a retry, its refusal logged before.
    private void ApplySkills(IEnumerable<string> ids, bool again = false)
    {
        var (root, here) = (AppSettings.SkillsRoot, SkillsHere());
        foreach (var id in ids)
        {
            if (_sync.Get("skill", id) is not { } r)
                continue;
            _skillsStale.Remove(id);
            var folder = Path.Combine(root, id);
            try
            {
                if (r.Deleted || r.Payload is null)
                {
                    if (SkillNameOk(id) && Directory.Exists(folder))
                        _recycleSkill(folder);
                    _skillsHereChanged |= here.Remove(id);
                }
                else if (r.Payload.Value.Deserialize<SkillPayload>(SkillJson) is not { Files: not null } skill)
                {
                    if (!again)
                        Log($"Sync: skipped a skill from another PC: {id}");
                }
                else
                {
                    Directory.CreateDirectory(root);
                    var mine = SkillNameOk(id) ? SkillStateOf(folder) : null;
                    var keep = SkillNameOk(id) && Directory.Exists(folder) // a folder that is no skill here (no SKILL.md) is kept too
                        && (mine is not { } m || m.Hash != skill.Hash && !(here.GetValueOrDefault(id) is { Length: > 0 } wrote && wrote == m.Hash));
                    if (WriteSkillFolder(root, new(id, skill.Files.Select(f => f with { Modified = skill.Modified }).ToList()), keep ? _recycleSkill : null) is { } refused)
                    {
                        if (!again)
                            Log($"Sync: skipped a skill from another PC: {id}: {refused}");
                    }
                    else
                    {
                        here[id] = skill.Hash ?? "";
                        _skillsHereChanged = true;
                    }
                }
            }
            catch (JsonException) { if (!again) Log($"Sync: skipped a skill from another PC: {id}"); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                _skillsStale.Add(id);
                if (!Directory.Exists(folder)) // recycled, then not written: it never landed here, so no scan reads it as deleted
                    _skillsHereChanged |= here.Remove(id);
                Log($"Sync: the skill {id} from another PC was not saved: {x.Message}");
            }
        }
        SaveSkillsHere();
    }

    // Records taken from another PC (ApplyRecords): memory items into memory.py import, on any feed change the whole recorded
    // list into knowledge.py set-feeds, and each skill into the skills folder; then the Memory or Skills page drawn again. Never throws.
    private async Task ApplyStoresAsync(List<SyncRecord> records)
    {
        var memory = false;
        await _storesOne.WaitAsync();
        try
        {
            // Frozen again after each await: a mode switch's stores are not this mode's (SwapProfiles waits for this lock too)
            if (_settings.Frozen)
                return;
            if (records.Where(r => r.Kind == "memory-item").ToList() is { Count: > 0 } items)
                memory = await ImportMemoryRecordsAsync(items);
            if (_settings.Frozen)
                return;
            if (records.Any(r => r.Kind == "feed"))
                await SetFeedsAsync();
            if (_settings.Frozen)
                return;
            ApplySkills(records.Where(r => r.Kind == "skill").Select(r => r.Id).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        }
        catch (Exception x) { Log("Sync: memory or feeds from another PC were not applied: " + x.Message); }
        finally
        {
            foreach (var r in records)
                _storesArriving.Remove(r);
            _storesOne.Release();
        }
        if (memory && _learningPage == "mk")
            _ = RefreshMemory();
        if (records.Any(r => r.Kind == "skill"))
            RefreshSkillsPageIfShown();
    }

    private async Task<bool> ImportMemoryRecordsAsync(List<SyncRecord> records)
    {
        var json = new JsonObject { ["records"] = new JsonArray(records.Where(r => r.Payload is not null).Select(r => JsonNode.Parse(r.Payload!.Value.GetRawText())).ToArray()) };
        var (_, error) = await ImportMemoryAsync(LauncherLogic.LearningFolder, json.ToJsonString());
        if (_memoryStale = error is not null)
            Log("Sync: memory from another PC was not saved: " + error);
        return error is null;
    }

    private async Task SetFeedsAsync()
    {
        ReadFeedsFile(); // a damaged one is set aside first, or set-feeds fails on it every time
        var list = new JsonArray(StoreRecords.FeedList(_sync.Records).ToArray<JsonNode?>()).ToJsonString();
        var (result, error) = await RunLearningAsync("knowledge.py", LauncherLogic.LearningFolder, "set-feeds", list);
        if (_feedsStale = result is not { ValueKind: JsonValueKind.Array })
            Log("Sync: the feeds from another PC were not saved: " + error);
        else
        {
            _feeds = result!.Value;
            var here = FeedsHere();
            here.Clear(); // exactly what it wrote: a url it dropped (a tombstone) is no longer had here
            here.UnionWith(result.Value.EnumerateArray().Select(f => f.ValueKind == JsonValueKind.Object && f.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null).OfType<string>());
            SaveHere(_feedsHere!.Value.Path, here);
            RenderKnowledgePage(null);
        }
    }

    // <LearningFolder>eeds.json; null when there is none or it cannot be read now. One that does not read as a list is set aside
    // (feeds.json.bad-<time>, never deleted) and the feeds marked stale, so the next scan or apply writes a fresh one from the records.
    private JsonArray? ReadFeedsFile()
    {
        var file = Path.Combine(LauncherLogic.LearningFolder, "feeds.json");
        try
        {
            if (!File.Exists(file))
                return null;
            if (JsonNode.Parse(File.ReadAllText(file)) is JsonArray list)
                return list;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return null; }
        catch (JsonException) { }
        var aside = $"{file}.bad-{DateTime.Now:yyyyMMdd-HHmmss}";
        try
        {
            File.Move(file, aside);
            _feedsStale = true;
            Log($"Sync: feeds.json did not read as a list of feeds; set aside as {Path.GetFileName(aside)}");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        return null;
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
            _heldUntilPull = false; // as the primary, until the hold's own checks below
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

            // A device before this session's first pull: saves are held; the pull's keys take the primary's, the rest are recorded.
            (_heldUntilPull, _syncedSettings) = (true, SettingsJson());
            var (waitingBefore, emojiNow) = (_sync.Waiting, _settings.Emoji == "less" ? "more" : "less");
            (_settings.Theme, _settings.Emoji) = ("Glass", emojiNow); // the stale copy's Theme, and an edit nobody else made
            _settings.Save();
            if (_sync.Waiting != waitingBefore || _sync.Get("setting", "Theme")?.Device != "OTHER")
                return Fail($"a save before the first pull records nothing ({_sync.Waiting} waiting, was {waitingBefore})");
            var pulled = R("setting", "Theme", "Oled");
            EndHold([pulled]);
            ApplyRecords([pulled]);
            if (_heldUntilPull || _settings.Theme != "Oled" || _sync.Get("setting", "Theme")?.Device != "OTHER"
                || _sync.Get("setting", "Emoji") is not { Payload: { } e } || e.GetString() != emojiNow || _sync.Get("setting", "Emoji")!.Device == "OTHER")
                return Fail($"after the first pull the primary's Theme stands and the held Emoji is recorded (Theme {_settings.Theme}, {_sync.Get("setting", "Theme")?.Device})");
        }
        finally
        {
            (_chatBusy, _settings.Frozen, _syncPending, _heldUntilPull) = (false, false, [], false);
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

    // --webapp-smoke, after MemorySyncSmoke: memory and feeds on the record path. This window is device A, then device B (each its
    // own scratch data folder and store), with a fake primary on loopback:ModelShare.ImagePort answering /share/sync from a scratch
    // store: a memory added on A appears in B; a feed removed on A goes from B; a feed arriving during a local add on A leaves both;
    // a damaged feeds.json is set aside and written again; a skill made on A appears on B, and deleted on A goes to B's Recycle Bin;
    // a skill arriving while a scan runs is neither tombstoned nor brought back; the old /share/memory, /share/feeds and
    // /share/skills are never called. Every folder is the smoke's own, in a temp folder (AGENT_ORCHESTRATOR_DATA points there for its run).
    internal async Task<string?> StoreSyncSmoke()
    {
        var dataBefore = Environment.GetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA");
        if (dataBefore is null || !Path.GetFullPath(dataBefore).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
            return $"refused: AGENT_ORCHESTRATOR_DATA must be a temp folder, not {dataBefore ?? "unset (the real data)"}";
        var (profileBefore, statsBefore, themeBefore) = ((_settings.ProfileName, _settings.ProfilePicture, _settings.ProfileChanged), JsonSerializer.Serialize(_stats), _settings.Theme);
        var (root, host, sharing, keyBefore, mode, store) = (_workflowRoot, _settings.ShareHost, _settings.ShareModels, Environment.GetEnvironmentVariable(ModelShare.KeyEnv), _settings.SyncMode, _sync);
        _workflowRoot = LauncherLogic.FindWorkflowRoot();
        var area = Path.Combine(Path.GetTempPath(), $"AgentOrchestrator-smoke-stores-{Guid.NewGuid():N}"); // swept as other smoke folders if left
        var (a, b, p) = (Path.Combine(area, "A"), Path.Combine(area, "B"), SyncStore.Open(Path.Combine(area, "P")));
        var old = new List<string>();
        var busy = false; // the primary answers 503
        var oldPrimary = false; // the primary's app predates /share/sync: it answers 404
        var olderProtocol = false; // the primary's app syncs an older protocol: its Exchange answers 426
        var primary = new ImageShare.Server(System.Net.IPAddress.Loopback, ModelShare.ImagePort, 1, () => "smoke-key", async (r, _) =>
        {
            if (r.Path != ImageShare.SyncPath || oldPrimary)
            {
                if (r.Path is ImageShare.MemoryPath or ImageShare.FeedsPath or ImageShare.SkillsPath or ImageShare.ProfilePath or ImageShare.UsagePath)
                    lock (old)
                        old.Add(r.Path);
                return ImageShare.Error(404, "No such path: " + r.Path);
            }
            if (busy)
                return ImageShare.Error(503, "Smoke: busy");
            return await Dispatcher.InvokeAsync(() => new ImageShare.Response(200, JsonSerializer.Serialize(p.Exchange(JsonSerializer.Deserialize<SyncRequest>(r.Body, SyncStore.Web)! is var asked
                && olderProtocol ? asked with { Protocol = SyncStore.Protocol + 1 } : asked, "SMOKE-PRIMARY"), SyncStore.Web)));
        });
        var stores = new Dictionary<string, SyncStore> { [a] = SyncStore.Open(Path.Combine(a, "sync")), [b] = SyncStore.Open(Path.Combine(b, "sync")) };
        async Task Sync(string side) // this window as that device: one sync, and its apply finished
        {
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", side);
            _sync = stores[side];
            await SyncNowAsync();
            await _storesOne.WaitAsync();
            _storesOne.Release();
        }
        async Task<string> Texts(string side) => (await RunLearningAsync("memory.py", Path.Combine(side, "learning"), "list")).Result is { } l
            ? string.Join("|", l.GetProperty("items").EnumerateArray().Select(i => Str(i, "text")).Order()) : "(none)";
        string Feeds(string side) => File.ReadAllText(Path.Combine(side, "learning", "feeds.json"));
        try
        {
            // A first join forgets only the setup kinds: memory, feed, skill, profile and usage records stay, to merge as a union.
            var forget = SyncStore.Open(Path.Combine(area, "F"));
            string[] kinds = ["memory-item", "feed", "skill", "profile", "usage", "setting", "role", .. SettingsRecords.ItemKinds];
            foreach (var kind in kinds)
                forget.Put(kind, "smoke", JsonSerializer.SerializeToElement("x"), "SMOKE-F", DateTime.UtcNow);
            forget.Forget(FirstJoinKinds);
            if (string.Join(" ", forget.Records.Select(r => r.Kind).Order()) != "feed memory-item profile skill usage")
                return $"a first join's Forget keeps memory-item, feed, skill, profile and usage records only: [{string.Join(" ", forget.Records.Select(r => r.Kind))}]";
            (_settings.ShareHost, _settings.ShareModels, _settings.SyncMode, _syncNeedsUpdate) = ("127.0.0.1", false, "synced", false);
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, "smoke-key");
            foreach (var side in new[] { a, b })
            {
                Directory.CreateDirectory(Path.Combine(side, "learning"));
                File.WriteAllText(Path.Combine(side, "learning", "feeds.json"), """[{"url":"https://keep.example/rss"},{"url":"https://drop.example/rss"}]""");
            }
            await RunLearningAsync("memory.py", Path.Combine(a, "learning"), "add", "fact", "Smoke A knows Sam keeps bees");
            await Sync(a);
            await Sync(b);
            if (!(await Texts(b)).Contains("Smoke A knows Sam keeps bees"))
                return $"a memory added on A did not reach B: B [{await Texts(b)}], A [{await Texts(a)}]";
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", a);
            _sync = stores[a];
            await KnowledgeAsync("remove-feed", "https://drop.example/rss");
            await Sync(a);
            await Sync(b);
            if (Feeds(b).Contains("drop.example") || !Feeds(b).Contains("keep.example"))
                return $"a feed removed on A did not go from B: B {Feeds(b)}, A {Feeds(a)}";
            // A feed from another PC arriving (as ServeSync takes it) while a local add is running: both stay, in the store and feeds.json.
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", a);
            _sync = stores[a];
            var adding = ScanFeedsAsync("add-feed", "https://mine.example/rss");
            var other = new SyncRecord("feed", "https://other.example/rss", 1, DateTime.UtcNow, "OTHER", false, JsonSerializer.SerializeToElement(new { url = "https://other.example/rss" }));
            _sync.Merge(other);
            ApplyRecords([other]);
            await adding;
            await _storesOne.WaitAsync();
            _storesOne.Release();
            foreach (var url in new[] { "https://other.example/rss", "https://mine.example/rss" })
                if (_sync.Get("feed", url) is not { Deleted: false } || !Feeds(a).Contains(url))
                    return $"{url} was lost when a feed arrived during a local add: store {(_sync.Get("feed", url) is { } r ? r.Deleted ? "tombstone" : "live" : "none")}, A {Feeds(a)}";
            // A damaged feeds.json is set aside and written again from the records.
            File.WriteAllText(Path.Combine(a, "learning", "feeds.json"), "{ not json");
            await ScanFeedsAsync();
            await ScanFeedsAsync();
            if (!Feeds(a).Contains("other.example") || Directory.GetFiles(Path.Combine(a, "learning"), "feeds.json.bad-*") is not [var bad] || File.ReadAllText(bad) != "{ not json")
                return $"a damaged feeds.json was not set aside and written again: A {Feeds(a)}";
            // A feed record merged but never written to feeds.json (set-feeds failed, or a quit before its apply), then a restart (every
            // memory-only guard gone, feeds-here.json read again): a scan does not tombstone it on every PC, and writes it here.
            // Again with feeds-here.json damaged: set aside, and nothing tombstoned.
            foreach (var (url, damaged) in new[] { ("https://unwritten.example/rss", false), ("https://unwritten2.example/rss", true) })
            {
                _sync.Merge(new SyncRecord("feed", url, 1, DateTime.UtcNow, "OTHER", false, JsonSerializer.SerializeToElement(new { url })));
                if (damaged)
                    File.WriteAllText(Path.Combine(a, "sync", "feeds-here.json"), "{ not json");
                (_feedsHere, _feedsStale, _syncTaking) = (null, false, []);
                _storesArriving.Clear();
                await ScanFeedsAsync();
                if (_sync.Get("feed", url) is not { Deleted: false, Device: "OTHER" } || !Feeds(a).Contains(url))
                    return $"a feed record never written here was tombstoned by a scan after a restart{(damaged ? " (feeds-here.json damaged)" : "")}, or not written: store {(_sync.Get("feed", url) is { Deleted: true } ? "tombstone" : "live")}, A {Feeds(a)}";
                if (damaged && Directory.GetFiles(Path.Combine(a, "sync"), "feeds-here.json.bad-*").Length != 1)
                    return "a damaged feeds-here.json was not set aside";
            }
            // Removed here once it was written: now it is a tombstone.
            await KnowledgeAsync("remove-feed", "https://unwritten.example/rss");
            if (_sync.Get("feed", "https://unwritten.example/rss") is not { Deleted: true })
                return "a feed this PC had in feeds.json, removed here, was not tombstoned";
            // Skills: made on A, on B; deleted on A, B's to the Recycle Bin (watched, so the smoke's folders never go there).
            var recycled = new List<string>();
            _recycleSkill = path => { recycled.Add(path + "|" + (File.Exists(Path.Combine(path, "SKILL.md")) ? File.ReadAllText(Path.Combine(path, "SKILL.md")).Split("---\n")[^1] : string.Join(",", Directory.GetFiles(path).Select(Path.GetFileName)))); Directory.Delete(path, true); };
            string Skill(string side, string name) => Path.Combine(side, "skills", name, "SKILL.md");
            Directory.CreateDirectory(Path.GetDirectoryName(Skill(a, "smoke-skill"))!);
            File.WriteAllText(Skill(a, "smoke-skill"), "---\nname: smoke-skill\n---\nmade on A");
            await Sync(a);
            await Sync(b);
            if (!File.Exists(Skill(b, "smoke-skill")) || File.ReadAllText(Skill(b, "smoke-skill")) != File.ReadAllText(Skill(a, "smoke-skill")))
                return "a skill made on A did not reach B";
            Directory.Delete(Path.Combine(a, "skills", "smoke-skill"), true);
            await Sync(a);
            await Sync(b);
            if (Directory.Exists(Path.Combine(b, "skills", "smoke-skill")) || recycled is not [var binned] || !binned.StartsWith(b, StringComparison.OrdinalIgnoreCase))
                return $"a skill deleted on A did not go to B's Recycle Bin: B {Directory.Exists(Path.Combine(b, "skills", "smoke-skill"))}, recycled [{string.Join(" ", recycled)}]";
            // A skill from another PC taken in a sync's rounds, not yet written: a scan does not tombstone it.
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", a);
            _sync = stores[a];
            var when = DateTime.UtcNow;
            string Hash(string text) // as the sending PC's scan computes it
            {
                var folder = Path.Combine(area, "hash", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "SKILL.md"), "---\nname: smoke-taken\n---\n" + text);
                return SkillStateOf(folder)!.Hash;
            }
            SyncRecord Other(bool deleted, string text = "made elsewhere") => new("skill", "smoke-taken", 1, when = when.AddSeconds(1), "OTHER", deleted, deleted ? null : JsonSerializer.SerializeToElement(new
            {
                hash = Hash(text), modified = when, files = new[] { new { path = "SKILL.md", data = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("---\nname: smoke-taken\n---\n" + text)) } },
            }));
            var taken = Other(false);
            _sync.Merge(taken);
            _syncTaking = [taken];
            await ScanSkillsAsync();
            _syncTaking = [];
            if (_sync.Get("skill", "smoke-taken") is not { Deleted: false, Device: "OTHER" })
                return "a skill taken in a sync's rounds was tombstoned by a scan before it was written";
            ApplyRecords([taken]);
            if (!File.Exists(Skill(a, "smoke-taken")))
                return "a skill from another PC was not written";
            // Edited here and not scanned yet when a newer edit arrives: the local folder goes to the Recycle Bin, never deleted.
            File.WriteAllText(Skill(a, "smoke-taken"), "---\nname: smoke-taken\n---\nedited here");
            var newer = Other(false, "edited elsewhere");
            _sync.Merge(newer);
            ApplyRecords([newer]);
            await _storesOne.WaitAsync();
            _storesOne.Release();
            if (!File.ReadAllText(Skill(a, "smoke-taken")).EndsWith("edited elsewhere") || !recycled.Any(r => r.EndsWith("|edited here")))
                return $"a local edit written over by a skill from another PC did not go to the Recycle Bin: recycled [{string.Join(" ", recycled)}]";
            // Turned off here (SKILL.md renamed, other files kept) when a newer edit arrives: the folder goes to the Recycle Bin too.
            File.Move(Skill(a, "smoke-taken"), Skill(a, "smoke-taken") + ".off");
            var again = Other(false, "edited elsewhere again");
            _sync.Merge(again);
            ApplyRecords([again]);
            await _storesOne.WaitAsync();
            _storesOne.Release();
            if (!recycled.Any(r => r.EndsWith("|SKILL.md.off")))
                return $"a skill folder with no SKILL.md written over by a skill from another PC did not go to the Recycle Bin: recycled [{string.Join(" ", recycled)}], folder [{string.Join(" ", Directory.GetFileSystemEntries(Path.GetDirectoryName(Skill(a, "smoke-taken"))!).Select(Path.GetFileName))}], stale [{string.Join(" ", _skillsStale)}], store {_sync.Get("skill", "smoke-taken")?.Device} {_sync.Get("skill", "smoke-taken")?.Changed:o} vs {again.Changed:o}";
            // A skill whose record failed to write here (a file in its way), then the app restarted: a scan does not tombstone it.
            File.WriteAllText(Path.Combine(a, "skills", "smoke-stale"), "in the way");
            var stale = new SyncRecord("skill", "smoke-stale", 1, when = when.AddSeconds(1), "OTHER", false, Other(false).Payload);
            _sync.Merge(stale);
            ApplyRecords([stale]);
            await _storesOne.WaitAsync();
            _storesOne.Release();
            (_skillsHere, _skillsHereChanged) = (null, false); // the restart: memory gone, skills-here.json read again
            _skillsStale.Clear();
            await ScanSkillsAsync();
            if (_sync.Get("skill", "smoke-stale") is not { Deleted: false, Device: "OTHER" })
                return "a skill that failed to write here was tombstoned by a scan after a restart";
            File.Delete(Path.Combine(a, "skills", "smoke-stale"));
            await ScanSkillsAsync();
            if (!File.Exists(Skill(a, "smoke-stale")) || _sync.Get("skill", "smoke-stale") is not { Deleted: false, Device: "OTHER" })
                return $"a skill that failed to write here was not written once the way was clear: stale [{string.Join(" ", _skillsStale)}], [{string.Join(" ", Directory.GetFileSystemEntries(Path.Combine(a, "skills")).Select(Path.GetFileName))}]";
            // A skill made here, its deletion elsewhere waiting for its apply behind a scan: the scan does not bring it back.
            Directory.CreateDirectory(Path.GetDirectoryName(Skill(a, "smoke-mine"))!);
            File.WriteAllText(Skill(a, "smoke-mine"), "---\nname: smoke-mine\n---\nmade on A");
            await ScanSkillsAsync();
            await _storesOne.WaitAsync();
            var scan = ScanSkillsAsync();
            var deletion = new SyncRecord("skill", "smoke-mine", 1, DateTime.UtcNow.AddMinutes(1), "OTHER", true, null);
            _sync.Merge(deletion);
            ApplyRecords([deletion]);
            _storesOne.Release();
            await scan;
            await _storesOne.WaitAsync();
            _storesOne.Release();
            if (_sync.Get("skill", "smoke-mine") is not { Deleted: true, Device: "OTHER" } || File.Exists(Skill(a, "smoke-mine")))
                return $"a skill deleted elsewhere came back when a scan ran before its apply: store {(_sync.Get("skill", "smoke-mine") is { Deleted: false } ? "live" : "tombstone")}, A {File.Exists(Skill(a, "smoke-mine"))}";
            // Profile and usage: a picture and name set on A reach B with A's time and are not recorded back; A's usage is in B's
            // Combined(); a record under B's own id never touches B's own usage; the old /share/profile and /share/usage are skipped.
            void Usage(long tokens)
            {
                (_stats.Lifetime, _stats.LongestTaskSeconds) = (0, 0);
                _stats.Daily.Clear();
                _stats.Others.Clear();
                _stats.Add(tokens, DateTime.Now);
            }
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", a);
            (_sync, _pcName) = (stores[a], "SMOKE-A");
            Usage(1000);
            var picture = Path.Combine(area, "smoke-avatar.png");
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(2, 2, 96, 96,
                System.Windows.Media.PixelFormats.Bgra32, null, new byte[16], 8)));
            using (var file = File.Create(picture))
                encoder.Save(file);
            _settings.ProfileName = "Smoke A";
            SetPicture(picture); // records the profile
            RecordOwnUsage();
            if (_sync.Get("profile", "me") is not { Payload: { } sent } || StoreRecords.ProfileFrom(sent) is not ("Smoke A", { Length: > 0 }, var sentAt) || _sync.Get("usage", "SMOKE-A") is null)
                return "a picture set on A recorded no profile with its name and picture, or A's usage no usage record";
            await Sync(a);
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", b);
            (_sync, _pcName) = (stores[b], "SMOKE-B");
            Usage(5);
            (_settings.ProfileName, _settings.ProfilePicture, _settings.ProfileChanged) = ("Smoke B", "", DateTime.MinValue);
            RecordOwnUsage();
            await Sync(b);
            if (_settings.ProfileName != "Smoke A" || _settings.ProfileChanged != sentAt || !_settings.ProfilePicture.StartsWith(b, StringComparison.OrdinalIgnoreCase) || !File.Exists(_settings.ProfilePicture))
                return $"a profile renamed on A did not show on B with A's time and picture: B {_settings.ProfileName} {_settings.ProfileChanged:o} [{_settings.ProfilePicture}]";
            if (_sync.Waiting != 0 || _sync.Get("profile", "me") is not { } held || StoreRecords.ProfileFrom(held.Payload!.Value)?.Changed != sentAt)
                return $"a profile taken from A was recorded back on B ({_sync.Waiting} waiting)";
            if (_stats.Others.GetValueOrDefault("SMOKE-A")?.Lifetime != 1000 || _stats.Combined().Lifetime != 1005 || _stats.Lifetime != 5)
                return $"A's usage is not in B's Combined(): own {_stats.Lifetime}, combined {_stats.Combined().Lifetime}, others [{string.Join(" ", _stats.Others.Keys)}]";
            var mine = new SyncRecord("usage", "SMOKE-B", 1, DateTime.UtcNow.AddMinutes(1), "OTHER", false, JsonSerializer.SerializeToElement(new UsageStats { Lifetime = 999 }));
            _sync.Merge(mine);
            ApplyRecords([mine]);
            if (_stats.Lifetime != 5 || _stats.Others.ContainsKey("SMOKE-B"))
                return $"a usage record under B's own id from another PC changed B's own usage ({_stats.Lifetime})";
            ApiKeys.Save(ModelShare.KeyEnv, "Smoke", "smoke-key"); // in B's temp data folder: the old paths run only with a saved key
            await SyncProfileAsync();
            lock (old)
                if (old.Count > 0)
                    return "the old paths were called: " + string.Join(" ", old);
            // Local mode, still paired: the old /share/profile and /share/usage are never asked (its profile is its own).
            _settings.SyncMode = "local";
            await SyncProfileAsync();
            _settings.SyncMode = "synced";
            lock (old)
                if (old.Count > 0)
                    return "a PC in Local mode exchanged its profile or usage with the primary: " + string.Join(" ", old);
            // The seed: a primary whose store has no profile records its own at its sync; a device with none records nothing.
            (_settings.ShareModels, _sync, _settings.ProfileName, _settings.SyncMode) = (true, SyncStore.Open(Path.Combine(area, "P2")), "Smoke Primary", "local");
            await SyncNowAsync(); // a primary's SyncMode is "local" (Profiles.Decide): it still seeds
            _settings.SyncMode = "synced";
            if (_sync.Get("profile", "me") is not { Deleted: false, Payload: { } seeded } || StoreRecords.ProfileFrom(seeded)?.Name != "Smoke Primary")
                return "a primary with no profile record did not record its own at its sync";
            (_settings.ShareModels, _sync) = (false, SyncStore.Open(Path.Combine(area, "B2")));
            SeedProfile();
            if (_sync.Get("profile", "me") is not null || _sync.Waiting != 0)
                return "a device with no profile record recorded its own (it would beat the primary's)";
            // A first join: C's own Oled (recorded, newer than the primary's Gold) is never sent; the primary's Gold applies over it,
            // and C's own setup is kept as its Local profile (local.json, a copy of its stores, the live ones left in place).
            // Its first sync fails (503) and an edit is made before the next (as after a restart): Forget does not run again on it.
            var (c, at) = (Path.Combine(area, "C"), DateTime.UtcNow);
            p = SyncStore.Open(Path.Combine(area, "P3"));
            (_settings.ShareModels, _sync, _settings.Theme) = (true, p, "Gold"); // the primary's Gold, never edited there: only its seed records it
            SeedSetup();
            Directory.CreateDirectory(Path.Combine(c, "learning"));
            File.WriteAllText(Path.Combine(c, "learning", "feeds.json"), "[]");
            stores[c] = SyncStore.Open(Path.Combine(c, "sync"));
            stores[c].Put("setting", "Theme", JsonSerializer.SerializeToElement("Oled"), "SMOKE-C", at);
            (_settings.ShareModels, _settings.SyncMode, _settings.Theme) = (false, "synced", "Oled");
            // The primary's app too old to sync (404): the first join waits (nothing kept, nothing forgotten), and a setting saved
            // meanwhile is not recorded, so it never waits in the outbox for the primary's update. It runs once the primary answers.
            olderProtocol = true; // an older protocol (426) waits the same way
            await Sync(c);
            olderProtocol = false;
            if (_sync.Forgot || !_syncNeedsUpdate || File.Exists(Profiles.PathOf("local")))
                return $"a first join against a primary on an older protocol (426) ran: Forgot {_sync.Forgot}, needs update {_syncNeedsUpdate}, local.json {File.Exists(Profiles.PathOf("local"))}";
            _syncNeedsUpdate = false;
            oldPrimary = true;
            await Sync(c);
            oldPrimary = false;
            if (_sync.Forgot || !_syncNeedsUpdate || File.Exists(Profiles.PathOf("local")))
                return $"a first join against an older primary (404) ran: Forgot {_sync.Forgot}, needs update {_syncNeedsUpdate}, local.json {File.Exists(Profiles.PathOf("local"))}";
            _settings.Theme = "Smoke404";
            RecordSettings();
            _settings.Theme = "Oled";
            if (_sync.Records.Any(r => r.Kind == "setting" && r.Device == Environment.MachineName))
                return "a setting saved while the primary is too old to sync was recorded (it would be sent once the primary updates)";
            busy = true;
            await Sync(c);
            busy = false;
            stores[c] = SyncStore.Open(Path.Combine(c, "sync"));
            stores[c].Put("setting", "SmokeEdit", JsonSerializer.SerializeToElement("Blue"), Environment.MachineName, DateTime.UtcNow);
            await Sync(c);
            if (p.Get("setting", "SmokeEdit")?.Payload?.GetString() != "Blue")
                return "an edit made after a failed first sync was not sent: the first join's Forget ran again";
            if (p.Records.Any(r => r.Kind == "setting" && r.Device == "SMOKE-C") || _sync.Records.Any(r => r.Kind == "setting" && r.Device == "SMOKE-C"))
                return "the first-join outbox holds no setting records: C's own Oled was sent to the primary or kept in C's store";
            if (_settings.Theme != "Gold")
                return $"a first join: the primary's Gold applies over C's own Oled (Theme {_settings.Theme})";
            if (p.Get("setting", "Theme") is not { Changed: var seededAt } || seededAt != DateTime.UnixEpoch)
                return $"a primary's untouched Theme was not seeded as of the Unix epoch ({p.Get("setting", "Theme")?.Changed:o})";
            if (Profiles.Read(Profiles.PathOf("local"), out _)?.Settings["Theme"]?.GetValue<string>() != "Oled")
                return "a first join: local.json holds Oled (C's own setup)";
            if (!File.Exists(Path.Combine(Profiles.StoreFolder("local"), "feeds.json")) || !File.Exists(Path.Combine(c, "learning", "feeds.json")))
                return "a first join copies C's stores into StoreFolder(local) and leaves the live ones in place";
            _sync.Put("setting", "SmokeEdit", JsonSerializer.SerializeToElement("Green"), Environment.MachineName, DateTime.UtcNow);
            await Sync(c);
            if (p.Get("setting", "SmokeEdit")?.Payload?.GetString() != "Green")
                return "after the first join, a new setting edit was not sent on the next sync";
            // A device's edit beats the seeded value, and the primary's next seed leaves it alone.
            _sync.Put("setting", "Theme", JsonSerializer.SerializeToElement("Flat"), Environment.MachineName, DateTime.UtcNow);
            await Sync(c);
            (_settings.ShareModels, _sync) = (true, p);
            SeedSetup();
            (_settings.ShareModels, _sync) = (false, stores[c]);
            if (p.Get("setting", "Theme")?.Payload?.GetString() != "Flat")
                return $"a device's Theme edit did not beat the primary's seeded one ({p.Get("setting", "Theme")?.Payload})";
            // Taking over as the primary changes nothing when its sync fails (the primary answers 503), or in Local mode.
            busy = true;
            if (await TakeOverPrimaryAsync(confirmed: true) || _settings.ShareModels || !Toasted("SMOKE-PRIMARY's synced setup could not be copied here, so this PC was not made the primary"))
                return "a take-over whose sync failed (503) went ahead";
            busy = false;
            // Sharing turned on in Synced mode while the primary isn't answering (ShareToggle_Click's offline path): refused, unchanged.
            _syncOffline = true;
            var fresh = await FreshPrimaryStoreAsync();
            _syncOffline = false;
            if (fresh || _settings.ShareModels || !ReferenceEquals(_sync, stores[c])
                || !Toasted("SMOKE-PRIMARY (the primary) isn't answering. Make this PC the primary once it's back, or disconnect from it first."))
                return "sharing turned on in Synced mode while the primary is offline was not refused (there would be two primaries)";
            var d = Path.Combine(area, "D");
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", d);
            (_sync, _settings.SyncMode) = (SyncStore.Open(Path.Combine(d, "sync")), "local");
            if (await TakeOverPrimaryAsync(confirmed: true) || _settings.ShareModels || File.Exists(Profiles.PathOf("local")) || !Toasted("Switch this PC to Synced first, then make it the primary"))
                return "a take-over in Local mode was not refused, or it changed something";
            (_sync, _settings.SyncMode) = (stores[c], "synced");
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", c);
            // C becomes the primary: its store keeps its records and answers under a new epoch
            var epoch = _sync.Epoch;
            _settings.ShareModels = true;
            await ServeSync(new ImageShare.Request("POST", ImageShare.SyncPath, [], JsonSerializer.SerializeToUtf8Bytes(new SyncRequest(SyncStore.Protocol, "SMOKE-D", 0, []), SyncStore.Web)));
            _settings.ShareModels = false;
            if (epoch.Length == 0 || _sync.Epoch == epoch || _sync.Get("setting", "Theme") is null)
                return $"a new primary's epoch differs from its previous one, and its store keeps its records ({epoch} -> {_sync.Epoch})";
            // A once-Synced PC in Local mode, not paired, turns sharing on: its store from the old primary is set aside, not served
            var e = Path.Combine(area, "E", "sync");
            Directory.CreateDirectory(e);
            File.WriteAllText(Path.Combine(e, "records.json"), JsonSerializer.Serialize(new { schema = 1, primary = "OLD-PRIMARY", pulled = 3, next = 3, outbox = Array.Empty<string>(),
                records = new[] { new SyncRecord("feed", "https://old.example/rss", 1, DateTime.UtcNow, "OLD-PRIMARY", false, JsonSerializer.SerializeToElement(new { url = "https://old.example/rss" })) }, epoch = "old" }, SyncStore.Web));
            (_sync, _settings.SyncMode) = (SyncStore.Open(e), "local");
            if (_sync.PrimaryName != "OLD-PRIMARY" || _sync.Get("feed", "https://old.example/rss") is null)
                return "the smoke's old-primary store did not load";
            if (!await FreshPrimaryStoreAsync(e) || _sync.Records.Any() || !Directory.GetFiles(e, "records.json.before-primary-*").Any())
                return "a Local PC turning sharing on kept another primary's records (its scans would tombstone them everywhere)";
            (_sync, _settings.SyncMode) = (stores[c], "synced");
            return null;
        }
        finally
        {
            primary.Dispose();
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", dataBefore);
            (_workflowRoot, _settings.ShareHost, _settings.ShareModels, _settings.SyncMode, _sync) = (root, host, sharing, mode, store);
            (_memoryStale, _feedsStale, _recycleSkill, _syncTaking, _syncOffline, _syncNeedsUpdate) = (false, false, LauncherLogic.Recycle, [], false, false);
            _skillsStale.Clear();
            (_skillsHere, _skillsHereChanged, _feedsHere) = (null, false, null);
            (_settings.ProfileName, _settings.ProfilePicture, _settings.ProfileChanged) = profileBefore;
            if (_settings.Theme != themeBefore)
            {
                _settings.Theme = themeBefore;
                ApplyTheme();
            }
            var stats = JsonSerializer.Deserialize<UsageStats>(statsBefore)!;
            (_stats.Lifetime, _stats.Daily, _stats.LongestTaskSeconds, _stats.Others, _pcName, _pictureFrom) = (stats.Lifetime, stats.Daily, stats.LongestTaskSeconds, stats.Others, Environment.MachineName, null);
            RefreshProfile();
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, keyBefore);
            try { Directory.Delete(area, true); } catch (IOException) { }
        }
    }
}
