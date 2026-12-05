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
        await ScanStoresAsync(); // memory and feeds as records first (MainWindow.SyncApply.cs); the primary records its own this way
        if (!FeedsConnected)
            return;
        await _syncOne.WaitAsync();
        try
        {
            if (_sync.Pulled == 0 && _sync.Epoch.Length == 0 && !_sync.Forgot) // a first join: nothing pulled from a primary yet, once
            {
                if (!await KeepLocalAsync())
                    return; // never apply the primary's over a setup not kept
                _sync.Forget(FirstJoinKinds); // memory, skills and feeds stay: they merge as a union
            }
            _syncing = true;
            SyncStateChanged?.Invoke();
            var (primary, key) = (ModelShare.ImagesUrl(_settings.ShareHost), WebKey(ModelShare.KeyEnv) ?? "");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            var taken = new List<SyncRecord>(); // also the rounds' before a failure
            _syncTaking = taken; // merged before ApplyRecords hands them on: a feed scan meanwhile leaves them alone
            try
            {
                await _sync.SyncAsync(Environment.MachineName, async sent =>
                    JsonSerializer.Deserialize<SyncReply>(await ImageShare.SyncAsync(http, primary, key, JsonSerializer.Serialize(sent, SyncStore.Web), CancellationToken.None), SyncStore.Web)
                        is { Primary: not null, Changes: not null } reply ? reply : throw new JsonException("The primary PC's sync reply is not a SyncReply"), taken);
                (_syncOffline, _syncNeedsUpdate, _syncedAt, _syncLastChanges) = (false, false, DateTime.UtcNow, taken);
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
    private static readonly HashSet<string> FirstJoinKinds = ["setting", "role", .. SettingsRecords.Lists.Values.Select(l => l.Kind)];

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
        SyncIndicator.Visibility = primary ? Visibility.Collapsed : Visibility.Visible; // the strip's ★ Primary says it
        SyncIndicatorText.Text = SyncLine(primary, mode, _syncing, _syncOffline, _syncNeedsUpdate, _sync.Waiting, _syncedAt, DateTime.UtcNow);
        SyncIndicatorDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(
            mode == "local" ? "#667085" : _syncNeedsUpdate || _syncing ? "#F7C873" : _syncOffline ? "#FF667A" // SyncLine's order
            : _sync.Waiting > 0 || _syncedAt is null ? "#F7C873" : "#5BD6A2"));
        var offline = !primary && mode == "synced" && _syncOffline;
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
        Is(SyncChanges([]), "Nothing changed");
        Is(SyncChanges(["setting", "worker", "setting", "memory-item", "setting"]), "3 settings, 1 worker, 1 memory item");
    }
}
