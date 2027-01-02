using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace AgentOrchestrator;

// The Synced build's records on the wire (SYNCED-BUILD.md, SyncStore.cs): the primary PC (the one sharing its models) answers
// POST ImageShare.SyncPath on its share listener with the share key, as the other /share/ paths; a connected PC (FeedsConnected)
// sends its outbox and takes what it lacks, on each Tailscale tick and 2 s after a local change (RecordChange). Both keep
// <data>\sync\records.json. Never sent anywhere but the primary PC.
public partial class MainWindow
{
    private SyncStore _sync = SyncStore.Open(Path.Combine(AppSettings.DataRoot, "sync"));
    private readonly SemaphoreSlim _syncOne = new(1, 1);
    private int _syncDebounce; // RecordChange's latest call; an older one's delay ends without syncing
    // For the status (Task 5): a sync in progress, the primary not reachable, the primary's app too old to sync (it answered
    // 404), the last sync that reached it (UTC), and the records that sync took.
    private bool _syncing, _syncOffline, _syncNeedsUpdate;
    private DateTime? _syncedAt;
    private IReadOnlyList<SyncRecord> _syncLastChanges = [];
    internal event Action? SyncStateChanged;

    // A local edit to one record (null payload = delete): kept at once, sent to the primary 2 s after the last of a burst.
    internal void RecordChange(string kind, string id, JsonElement? payload, DateTime? at = null)
    {
        Dispatcher.VerifyAccess(); // the store is not thread-safe
        _sync.Put(kind, id, payload, Environment.MachineName, at ?? DateTime.UtcNow);
        SaveSync();
        _ = SyncAfterDebounceAsync(++_syncDebounce);
    }

    private void SaveSync()
    {
        try { _sync.Save(); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log("Sync: could not save the sync store: " + x.Message); }
    }

    private async Task SyncAfterDebounceAsync(int call)
    {
        await Task.Delay(TimeSpan.FromSeconds(2));
        if (call == _syncDebounce)
            await SyncNowAsync();
    }

    // The primary PC's POST /share/sync, on the UI thread (SyncStore is used from it only). Skills arriving: this PC's skills are
    // scanned first, so an edit here not yet recorded meets them as a record (newest wins), never as a folder written over.
    private async Task<ImageShare.Response> ServeSync(ImageShare.Request request)
    {
        if (!_settings.ShareModels)
            return ImageShare.Error(403, "This PC is not the primary");
        SyncRequest? asked;
        try { asked = JsonSerializer.Deserialize<SyncRequest>(request.Body, SyncStore.Web); }
        catch (JsonException) { asked = null; }
        if (SyncStore.Invalid(asked, DateTime.UtcNow) is { } refused)
            return ImageShare.Error(400, refused);
        if (asked!.Changes.Any(c => c.Kind == "skill"))
            await ScanSkillsAsync(TimeSpan.FromSeconds(10)); // inside the client's 30 s timeout
        EndHold([]); // MainWindow.SyncApply.cs: a PC that became the primary this session records what it held
        SeedSetup(); // MainWindow.SyncApply.cs: the primary's untouched setup, before a joining device pulls
        var taken = new List<SyncRecord>();
        var reply = _sync.Exchange(asked!, Environment.MachineName, taken); // a newer protocol: HttpError 426, answered by the server
        SaveSync();
        ApplyRecords(taken); // MainWindow.SyncApply.cs
        return new(200, JsonSerializer.Serialize(reply, SyncStore.Web));
    }

    // A connected PC: one sync with the primary (one at a time; a call during one runs after it). Unreachable sets _syncOffline;
    // an older primary (404) sets _syncNeedsUpdate; another refusal is logged. SyncStateChanged fires after each.
    private async Task SyncNowAsync()
    {
        SeedProfile(); // MainWindow.SyncApply.cs
        SeedSetup();
        await ScanStoresAsync(); // memory and feeds as records first (MainWindow.SyncApply.cs); the primary records its own this way
        if (!FeedsConnected)
            return;
        await _syncOne.WaitAsync();
        try
        {
            _syncing = true;
            SyncStateChanged?.Invoke();
            var (primary, key) = (ModelShare.ImagesUrl(_settings.ShareHost), WebKey(ModelShare.KeyEnv) ?? "");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            if (_sync.Pulled == 0 && _sync.Epoch.Length == 0 && !_sync.Forgot) // a first join: nothing pulled from a primary yet, once
            {
                // An empty probe first (Since past every Version: no records back): a primary not reachable, or too old to sync
                // (404, or 426 for an older protocol), leaves the first join for later rather than spending it. Any other answer
                // proves the primary can sync.
                try { await ImageShare.SyncAsync(http, primary, key, JsonSerializer.Serialize(new SyncRequest(SyncStore.Protocol, Environment.MachineName, long.MaxValue, []), SyncStore.Web), CancellationToken.None); }
                catch (Exception x) when (x is HttpRequestException or TaskCanceledException || x is InvalidOperationException { Message: ImageShare.CannotReach })
                {
                    _syncOffline = true;
                    return;
                }
                catch (InvalidOperationException x) when (ImageShare.SyncTooOld(x.Message))
                {
                    (_syncOffline, _syncNeedsUpdate) = (false, true);
                    return;
                }
                catch (InvalidOperationException) { }
                if (!await KeepLocalAsync())
                    return; // never apply the primary's over a setup not kept
                _sync.Forget(FirstJoinKinds); // memory, skills and feeds stay: they merge as a union
                (_syncedSettings, _syncedRoles) = (SettingsJson(), ReadRoles()); // nor what a hold kept (EndHold): none of this PC's own setup goes
            }
            var taken = new List<SyncRecord>(); // also the rounds' before a failure
            _syncTaking = taken; // merged before ApplyRecords hands them on: a feed scan meanwhile leaves them alone
            try
            {
                await _sync.SyncAsync(Environment.MachineName, async sent =>
                    JsonSerializer.Deserialize<SyncReply>(await ImageShare.SyncAsync(http, primary, key, JsonSerializer.Serialize(sent, SyncStore.Web), CancellationToken.None), SyncStore.Web)
                        is { Primary: not null, Changes: not null } reply ? reply : throw new JsonException("The primary PC's sync reply is not a SyncReply"), taken);
                (_syncOffline, _syncNeedsUpdate, _syncedAt, _syncLastChanges) = (false, false, DateTime.UtcNow, taken);
                EndHold(taken); // MainWindow.SyncApply.cs: this session's first pull ends the hold, before its records apply
            }
            catch (Exception x) when (x is HttpRequestException or TaskCanceledException || x is InvalidOperationException { Message: ImageShare.CannotReach })
            {
                _syncOffline = true;
            }
            catch (InvalidOperationException x) when (x.Message == ImageShare.SyncMissing)
            {
                (_syncOffline, _syncNeedsUpdate) = (false, true);
            }
            catch (Exception x) when (x is InvalidOperationException or JsonException)
            {
                (_syncOffline, _syncNeedsUpdate) = (false, false); // any other answer proves the primary has the endpoint
                Log("Sync: " + x.Message);
            }
            if (_sync.Unsaved) // records taken, outbox entries cleared or the primary's Version moved, even in rounds before a failure
                SaveSync();
            ApplyRecords(taken); // MainWindow.SyncApply.cs
        }
        finally
        {
            _syncTaking = [];
            _syncing = false;
            _syncOne.Release();
            SyncStateChanged?.Invoke();
        }
    }
    // A first join never sends this PC's own setup: the primary's applies over it (kept as the Local profile).
    private static readonly HashSet<string> FirstJoinKinds = ["setting", "role", .. SettingsRecords.ItemKinds];

    // A first join, or this PC becoming the primary (MainWindow.Share.cs): its own setup is kept as its Local profile - settings and
    // workers in local.json, a copy of its memory, skills and feeds in StoreFolder("local") - each only if Local has none yet.
    // false (logged): not kept.
    private async Task<bool> KeepLocalAsync()
    {
        await _storesOne.WaitAsync(); // no scan or apply while the stores are copied
        try
        {
            if (_settings.Frozen)
                return false;
            if (!File.Exists(Profiles.PathOf("local")))
                Profiles.Write(Profiles.PathOf("local"), SettingsJson(),
                    LauncherLogic.CapturePreset("local", WorkerConfigTargets() is [var config, ..] ? config : "", CurrentWorkers()));
            if (Profiles.KeepStores(AppSettings.DataRoot, LauncherLogic.LearningFolder, "local") is not { } problem)
                return true;
            Log("Sync: this PC's memory, skills and feeds were not kept as its Local profile: " + problem);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            Log("Sync: this PC's setup was not kept as its Local profile: " + x.Message);
        }
        finally { _storesOne.Release(); }
        return false;
    }

    // ---- the status under the sidebar's top strip: the primary line, the indicator (its panel on a click) and the offline banner

    // The indicator's text, first match winning.
    internal static string SyncLine(bool primary, string mode, bool syncing, bool offline, bool needsUpdate, int waiting, DateTime? last, DateTime now)
    {
        if (primary)
            return "★ Primary";
        if (mode == "local")
            return "Local mode · not syncing";
        if (needsUpdate)
            return "The primary's app needs an update to sync";
        if (syncing)
            return "Syncing…";
        if (offline)
            return waiting > 0 ? $"Primary offline · {waiting} change{(waiting == 1 ? "" : "s")} waiting" : "Primary offline";
        if (last is not { } at)
            return "Not synced yet";
        var ago = now - at;
        return ago < TimeSpan.FromMinutes(1) ? "Synced · just now" : ago < TimeSpan.FromHours(1) ? $"Synced · {(int)ago.TotalMinutes}m ago" : $"Synced · {(int)ago.TotalHours}h ago";
    }

    internal static string PrimaryLine(bool primary, string primaryName) =>
        primary ? "★ This PC · primary" : primaryName.Length > 0 ? $"★ {primaryName} · primary" : "★ primary not found yet";

    // The line at the top of Settings: where a change made here goes. A primary's own SyncMode is usually "local"; it still syncs.
    internal static string SyncScopeLine(bool primary, string mode, string primaryName) =>
        primary ? "This PC is the primary: changes here reach every device."
        : mode == "local" ? "Local mode: changes here stay on this PC."
        : $"Synced from {primaryName} (primary): changes here reach every device.";

    // System Monitoring's ★: this PC while it shares; otherwise the peer at ShareHost.
    internal static bool IsPrimaryPc(SystemStats.Peer pc, bool shareModels, string shareHost) =>
        shareModels ? pc.Self : !pc.Self && shareHost.Length > 0 && pc.Ip?.ToString() == shareHost;

    // Settings controls bound to a Profiles.DeviceOnly member (control name -> member): each gets a "This device only" chip.
    // The microphone has no control in Settings (it is picked on the voice page), so it has no chip.
    internal static readonly Dictionary<string, string> DeviceOnlyControls = new()
    {
        ["ShareToggle"] = "ShareModels", ["ShareCodeInput"] = "ShareHost", ["WebAppToggle"] = "WebAppOn", ["LocalApiToggle"] = "LocalApi",
        ["ModelsFoldersList"] = "ModelsFolder", ["ImageModelsFoldersList"] = "ImageModelsFolder", ["ImageDownloadFolderText"] = "ImageDownloadFolder", ["PttKeyBox"] = "PushToTalkKey", ["ComputerToggle"] = "ComputerUse", ["ComputerAddButton"] = "ComputerApps",
        ["FullAccessToggle"] = "FullAccess", ["SandboxNetworkToggle"] = "SandboxNetwork", ["MultiModelOptions"] = "MultiModel",
        ["RemoteModeToggle"] = "RemoteMode", ["FilePasswordButton"] = "FilePasswordHash", ["WebLockToggle"] = "WebLock", ["PinButton"] = "PinHash",
    };

    // DeviceOnly members with no control in Settings (the self-test: every member is mapped above or listed here).
    internal static readonly HashSet<string> DeviceOnlyNoControl =
    [
        "WindowLeft", "WindowTop", "WindowWidth", "WindowHeight", "WindowMaximized", "DetailsWidth", "SidebarCollapsed", "SidebarSectionsCollapsed", "TodoCollapsed", // window layout
        "LastProject", "LastConversation", "SelectedWorker", "BrowserUrl", "BrowserOpen", "RemoteHelpShown", "StoryboardHelpShown", "Once", // where the app left off
        "HubDownloadFolder", "ImageParts", "ImageLoras", "StrataCommand", "StrataDataDir", "StrataProjectionFile", // picked on their own pages or by detection
        "LocalApiPort", "WebAppPort", "ProfilePicture", // ports are fixed or set by the app; the picture is on the Profile page, synced as a record
        "Microphone", "CallMicMode", // voice page and call bar
        "VideoVolume", "VideoMuted", // a video player's volume button
        "FeedsSyncedHost", "FeedsFetchedUtc", "SkillsSyncedHost", "SkillsSynced", "LoadSeconds", "HubFitsGpu", "SyncMode", // bookkeeping and measurements
        "Tts", "CustomVoices", "TtsStudio", "ChatterboxVoices", // voice pages
        "SuperAccess", "CommandPermissions", // no Settings control
        "FilePasswordSalt", "PinSalt", // beside FilePasswordHash and PinHash, whose buttons have the chip
        "BasaltExe", "BasaltModelsDir", "BasaltPack", // set from the Basalt pill, not a Settings control
    ];

    private bool _deviceChipsAdded;

    // The scope line of Settings and of Model Settings; RefreshSyncStatus (so Connect, Disconnect, the share toggle, a switch and each
    // sync) keeps them current while a page is open.
    private void RefreshScopeText()
    {
        var connected = ConnectedToPrimary; // a PC not paired keeps its changes whatever its mode says
        SyncScopeText.Text = ModelScopeText.Text = SyncScopeLine(_settings.ShareModels, connected ? _settings.SyncMode : "local",
            _sync.PrimaryName.Length > 0 ? _sync.PrimaryName : _settings.ShareHost);
    }

    // OpenSettings: the scope line, and the chips once (SettingsContent outlives each Settings window).
    private void RefreshSyncScope()
    {
        RefreshScopeText();
        if (_deviceChipsAdded)
            return;
        _deviceChipsAdded = true;
        foreach (var name in DeviceOnlyControls.Keys)
        {
            if (FindName(name) is not FrameworkElement control || control.Parent is not Panel panel)
                continue;
            var text = new TextBlock { Text = "This device only", FontSize = 10.5 };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var chip = new Border { Child = text, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 1, 7, 2),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Tag = "DeviceOnlyChip" };
            chip.SetResourceReference(Border.BorderBrushProperty, "Border");
            var at = panel.Children.IndexOf(control);
            if (panel is DockPanel) // beside it, left of a right-docked control; before the row's filling last child
            {
                DockPanel.SetDock(chip, Dock.Right);
                chip.Margin = new Thickness(0, 0, 10, 0);
                panel.Children.Insert(at == panel.Children.Count - 1 ? at : at + 1, chip);
            }
            else // a list in a page: above it
            {
                chip.Margin = new Thickness(0, 0, 0, 6);
                panel.Children.Insert(at, chip);
            }
        }
    }

    // The last sync's records counted by kind, in the order first taken: "3 settings, 1 worker".
    internal static string SyncChanges(IEnumerable<string> kinds)
    {
        var counted = kinds.GroupBy(k => k).Select(g => $"{g.Count()} {g.Key.Replace('-', ' ')}{(g.Count() == 1 ? "" : "s")}").ToList();
        return counted.Count == 0 ? "Nothing changed" : string.Join(", ", counted);
    }

    private Popup? _syncPanel;

    // On SyncStateChanged, each Tailscale tick (so "Xm ago" stays current) and with the mode switch.
    private void RefreshSyncStatus()
    {
        var (primary, mode) = (_settings.ShareModels, _settings.SyncMode);
        PrimaryLineText.Text = PrimaryLine(primary, _sync.PrimaryName);
        RefreshScopeText();
        SyncIndicator.Visibility = primary ? Visibility.Collapsed : Visibility.Visible; // the strip's ★ Primary says it
        SyncIndicatorText.Text = SyncLine(primary, mode, _syncing, _syncOffline, _syncNeedsUpdate, _sync.Waiting, _syncedAt, DateTime.UtcNow);
        SyncIndicatorDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
            mode == "local" ? "#667085" : _syncNeedsUpdate || _syncing ? "#F7C873" : _syncOffline ? "#FF667A" // SyncLine's order
            : _sync.Waiting > 0 || _syncedAt is null ? "#F7C873" : "#5BD6A2"));
        var offline = !primary && UsesPrimary && (_syncOffline || _remoteOffline); // _remoteOffline: Remote's calls (MainWindow.RemoteChat.cs)
        PrimaryOfflineBanner.Visibility = offline ? Visibility.Visible : Visibility.Collapsed;
        SwitchUnfinishedBanner.Visibility = _switchUnfinished is null ? Visibility.Collapsed : Visibility.Visible; // MainWindow.Modes.cs
        SwitchUnfinishedText.Text = _switchUnfinished ?? "";
        PrimaryOfflineText.Text = _sync.PrimaryName.Length > 0 ? $"{_sync.PrimaryName} (primary) is offline" : "The primary is offline";
        if (_syncPanel is { IsOpen: true })
            FillSyncPanel();
    }

    private void SyncIndicator_Click(object sender, RoutedEventArgs e)
    {
        if (_syncPanel is null)
        {
            var card = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(14, 12, 14, 14), Width = 260 };
            card.SetResourceReference(Border.BackgroundProperty, "Card");
            card.SetResourceReference(Border.BorderBrushProperty, "Border");
            card.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
            AutomationProperties.SetName(card, "Sync");
            _syncPanel = new Popup { Child = card, PlacementTarget = SyncIndicator, Placement = PlacementMode.Bottom, VerticalOffset = 6, AllowsTransparency = true,
                StaysOpen = false, PopupAnimation = PopupAnimation.Fade };
        }
        FillSyncPanel();
        _syncPanel.IsOpen = true;
    }

    private void FillSyncPanel()
    {
        var body = new StackPanel();
        void Line(string text, bool head = false)
        {
            var t = new TextBlock { Text = text, FontSize = head ? 13 : 11.5, FontWeight = head ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, head ? 0 : 4, 0, 0) };
            t.SetResourceReference(TextBlock.ForegroundProperty, head ? "TextPrimary" : "Muted");
            body.Children.Add(t);
        }
        Line(SyncIndicatorText.Text, head: true);
        Line(_syncedAt is { } at ? $"Last synced {at.ToLocalTime():g}" : "Not synced yet");
        Line(SyncChanges(_syncLastChanges.Select(r => r.Kind)));
        Line(PrimaryLine(_settings.ShareModels, _sync.PrimaryName));
        var now = new Button { Content = "Sync now", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(14, 5, 14, 5), HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 12, 0, 0), IsEnabled = FeedsConnected && !_syncing };
        AutomationProperties.SetName(now, "Sync now");
        now.Click += async (_, _) => await SyncNowAsync();
        body.Children.Add(now);
        ((Border)_syncPanel!.Child).Child = body;
    }

    private void SwitchToLocal_Click(object sender, RoutedEventArgs e) => SwitchMode("local");

    // --self-test: the sync line's every row, first match winning, the change summary and both primary lines.
    internal static void SyncLineSelfTest()
    {
        var now = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        void Is(string got, string want)
        {
            if (got != want)
                throw new InvalidOperationException($"Sync line: \"{got}\", not \"{want}\"");
        }
        Is(SyncLine(true, "synced", true, true, true, 3, null, now), "★ Primary");
        Is(SyncLine(false, "local", true, true, true, 3, null, now), "Local mode · not syncing");
        Is(SyncLine(false, "synced", true, true, true, 3, null, now), "The primary's app needs an update to sync"); // the 404 row
        Is(SyncLine(false, "synced", true, true, false, 3, null, now), "Syncing…");
        Is(SyncLine(false, "synced", false, true, false, 3, null, now), "Primary offline · 3 changes waiting");
        Is(SyncLine(false, "synced", false, true, false, 1, now, now), "Primary offline · 1 change waiting");
        Is(SyncLine(false, "synced", false, true, false, 0, now, now), "Primary offline");
        Is(SyncLine(false, "synced", false, false, false, 2, null, now), "Not synced yet");
        Is(SyncLine(false, "synced", false, false, false, 0, now.AddSeconds(-20), now), "Synced · just now");
        Is(SyncLine(false, "synced", false, false, false, 0, now.AddMinutes(-5).AddSeconds(-30), now), "Synced · 5m ago");
        Is(SyncLine(false, "synced", false, false, false, 0, now.AddMinutes(-59), now), "Synced · 59m ago");
        Is(SyncLine(false, "synced", false, false, false, 0, now.AddHours(-3).AddMinutes(-10), now), "Synced · 3h ago");
        Is(PrimaryLine(true, "DESK"), "★ This PC · primary");
        Is(PrimaryLine(false, "DESK"), "★ DESK · primary");
        Is(PrimaryLine(false, ""), "★ primary not found yet");
        Is(SyncScopeLine(false, "synced", "HOME-PC"), "Synced from HOME-PC (primary): changes here reach every device.");
        Is(SyncScopeLine(true, "local", ""), "This PC is the primary: changes here reach every device."); // a primary's mode is usually local
        Is(SyncScopeLine(false, "local", "HOME-PC"), "Local mode: changes here stay on this PC.");
        var (self, peer) = (new SystemStats.Peer("ME", System.Net.IPAddress.Parse("100.64.0.1"), true), new SystemStats.Peer("HOME-PC", System.Net.IPAddress.Parse("100.64.0.2"), false));
        if (!IsPrimaryPc(self, true, "") || IsPrimaryPc(peer, true, "100.64.0.2") || !IsPrimaryPc(peer, false, "100.64.0.2") || IsPrimaryPc(self, false, "100.64.0.1") || IsPrimaryPc(peer, false, ""))
            throw new InvalidOperationException("self-test failed: IsPrimaryPc");
        foreach (var (control, member) in DeviceOnlyControls)
            if (!Profiles.DeviceOnly.Contains(member))
                throw new InvalidOperationException($"self-test failed: DeviceOnlyControls maps {control} to {member}, not a DeviceOnly member");
        foreach (var member in Profiles.DeviceOnly)
            if (!DeviceOnlyControls.ContainsValue(member) && !DeviceOnlyNoControl.Contains(member))
                throw new InvalidOperationException($"self-test failed: DeviceOnly member {member} has no chip in DeviceOnlyControls and is not in DeviceOnlyNoControl");
        Is(SyncChanges([]), "Nothing changed");
        Is(SyncChanges(["setting", "worker", "setting", "memory-item", "setting"]), "3 settings, 1 worker, 1 memory item");
    }
}
