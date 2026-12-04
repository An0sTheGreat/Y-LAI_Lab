using System.IO;
using System.Net.Http;
using System.Text.Json;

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
    internal void RecordChange(string kind, string id, JsonElement? payload)
    {
        Dispatcher.VerifyAccess(); // the store is not thread-safe
        _sync.Put(kind, id, payload, Environment.MachineName, DateTime.UtcNow);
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

    // The primary PC's POST /share/sync, on the UI thread (SyncStore is used from it only).
    private ImageShare.Response ServeSync(ImageShare.Request request)
    {
        if (!_settings.ShareModels)
            return ImageShare.Error(403, "This PC is not the primary");
        SyncRequest? asked;
        try { asked = JsonSerializer.Deserialize<SyncRequest>(request.Body, SyncStore.Web); }
        catch (JsonException) { asked = null; }
        if (SyncStore.Invalid(asked, DateTime.UtcNow) is { } refused)
            return ImageShare.Error(400, refused);
        var reply = _sync.Exchange(asked!, Environment.MachineName); // a newer protocol: HttpError 426, answered by the server
        SaveSync();
        return new(200, JsonSerializer.Serialize(reply, SyncStore.Web));
    }

    // A connected PC: one sync with the primary (one at a time; a call during one runs after it). Unreachable sets _syncOffline;
    // an older primary (404) sets _syncNeedsUpdate; another refusal is logged. SyncStateChanged fires after each.
    private async Task SyncNowAsync()
    {
        if (!FeedsConnected)
            return;
        await _syncOne.WaitAsync();
        try
        {
            _syncing = true;
            SyncStateChanged?.Invoke();
            var (primary, key) = (ModelShare.ImagesUrl(_settings.ShareHost), WebKey(ModelShare.KeyEnv) ?? "");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            try
            {
                var (taken, _) = await _sync.SyncAsync(Environment.MachineName, async sent =>
                    JsonSerializer.Deserialize<SyncReply>(await ImageShare.SyncAsync(http, primary, key, JsonSerializer.Serialize(sent, SyncStore.Web), CancellationToken.None), SyncStore.Web)
                        is { Primary: not null, Changes: not null } reply ? reply : throw new JsonException("The primary PC's sync reply is not a SyncReply"));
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
            SaveSync(); // what the rounds before a failure applied
        }
        finally
        {
            _syncing = false;
            _syncOne.Release();
            SyncStateChanged?.Invoke();
        }
    }
}
