using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Controls;

namespace AgentOrchestrator;

// The followed knowledge feeds, one list for every PC: the primary PC (the one sharing its models) owns it, and serves it on its
// share listener (GET/POST ImageShare.FeedsPath, the share key, as the other /share/ paths). A connected PC (ShareHost set) reads
// and changes the primary's list there, from its Knowledge page and its phone's /api/knowledge, and keeps its own feeds.json in
// step (knowledge.py set-feeds), so its own fetches use the same feeds: at start once the link answers, when its Knowledge page
// opens and after each change. Its first sync with a primary adds the feeds only it had there first (AppSettings.FeedsSyncedHost).
// Each PC fetches and keeps its own claims. While the primary does not answer, the page shows the local list read-only.
public partial class MainWindow
{
    internal const string FeedsOfflineLine = "Can't reach the main PC; showing this PC's last synced feeds";
    internal const string FeedsOfflineWhy = "Can't reach the main PC, so feeds can't be added or removed until it answers again.";
    private bool _feedsOffline; // a connected PC whose last sync failed
    private bool _feedsStartSynced;

    // Local mode (MainWindow.Modes.cs) stops the memory, feeds and skills syncs; SyncNowAsync uses the same gate.
    private bool FeedsConnected => ConnectedToPrimary && _settings.SyncMode != "local" && !_settings.Frozen; // Frozen: a mode switch's stores

    // knowledge.py <args> on this PC's learning folder; on a connected PC the feeds list and its changes are the primary PC's.
    // Once the primary answers /share/sync, a change stays here and the scan records it (MainWindow.SyncApply.cs).
    private Task<(JsonElement? Result, string? Error)> KnowledgeAsync(params string[] args) =>
        StoresAsRecords && args is ["add-feed" or "remove-feed", _] ? ScanFeedsAsync(args)
        : FeedsConnected && !StoresAsRecords && args is ["feeds"] or ["add-feed" or "remove-feed", _]
            ? SyncFeedsAsync(args.Length == 2 ? args[0].Replace("-feed", "") : null, args.Length == 2 ? args[1] : null)
            : RunLearningAsync("knowledge.py", [LauncherLogic.LearningFolder, .. args]);

    // The primary PC's list (after action "add"/"remove" of url, when given) replaces this PC's; the answer is the saved list.
    // Unreachable: a sync answers this PC's own list (_feedsOffline shows it read-only), a change answers FeedsOfflineWhy.
    private async Task<(JsonElement? Result, string? Error)> SyncFeedsAsync(string? action = null, string? url = null)
    {
        var (host, key, folder) = (_settings.ShareHost, WebKey(ModelShare.KeyEnv) ?? "", LauncherLogic.LearningFolder);
        string? list = null;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var primary = ModelShare.ImagesUrl(host);
            if (_settings.FeedsSyncedHost != host && (await RunLearningAsync("knowledge.py", folder, "feeds")).Result is { ValueKind: JsonValueKind.Array } mine)
            {
                list = await ImageShare.FetchFeedsAsync(http, primary, key, CancellationToken.None);
                using var theirs = JsonDocument.Parse(list);
                var urls = theirs.RootElement.EnumerateArray().Select(f => Str(f, "url")).ToHashSet();
                foreach (var only in mine.EnumerateArray().Select(f => Str(f, "url")).Where(u => u.Length > 0 && !urls.Contains(u)))
                    list = await ImageShare.ChangeFeedAsync(http, primary, key, "add", only, CancellationToken.None);
            }
            if (action is not null)
                list = await ImageShare.ChangeFeedAsync(http, primary, key, action, url ?? "", CancellationToken.None);
            list ??= await ImageShare.FetchFeedsAsync(http, primary, key, CancellationToken.None);
        }
        catch (Exception x) when (x is InvalidOperationException or HttpRequestException or TaskCanceledException or JsonException)
        {
            if (action is not null && x is InvalidOperationException { Message: not ImageShare.CannotReach })
                return (null, x.Message); // the primary refused the change (not an http(s) address)
            _feedsOffline = true;
            return action is null ? await RunLearningAsync("knowledge.py", folder, "feeds") : (null, FeedsOfflineWhy);
        }
        _feedsOffline = false;
        var saved = await RunLearningAsync("knowledge.py", folder, "set-feeds", list);
        if (saved.Result is not null && _settings.FeedsSyncedHost != host)
        {
            _settings.FeedsSyncedHost = host;
            _settings.Save();
        }
        return saved;
    }

    // Each Tailscale tick (MainWindow.Tailnet.cs) until one sync reaches the primary after start.
    private async Task SyncFeedsAtStartAsync()
    {
        if (_feedsStartSynced || !FeedsConnected || StoresAsRecords)
            return;
        await SyncFeedsAsync();
        _feedsStartSynced = !_feedsOffline;
    }

    // The primary PC's GET/POST /share/feeds: its own knowledge.py list, or one added or removed; a change redraws its own page.
    private async Task<ImageShare.Response> ServeFeedsAsync(ImageShare.Request request)
    {
        string[] args = ["feeds"];
        if (request.Method == "POST")
        {
            var (action, url) = ("", "");
            try
            {
                using var body = JsonDocument.Parse(request.Body);
                (action, url) = (WebField(body.RootElement, "action"), WebField(body.RootElement, "url").Trim());
            }
            catch (JsonException) { }
            if (action is not ("add" or "remove") || url.Length == 0)
                return ImageShare.Error(400, "Send {\"action\": \"add\" or \"remove\", \"url\"}");
            args = [action + "-feed", url];
        }
        var (result, error) = await ScanFeedsAsync(args); // under the feed records' lock, and the change recorded (MainWindow.SyncApply.cs)
        if (result is not { ValueKind: JsonValueKind.Array } list)
            return ImageShare.Error(400, error ?? "No feeds list");
        if (request.Method == "POST")
        {
            _feeds = list;
            RenderKnowledgePage(null);
        }
        return new(200, list.GetRawText());
    }

    // --webapp-smoke, after WebKnowledgeSmoke: this window as a connected PC with a fake primary on loopback:ModelShare.ImagePort.
    // The first sync adds this PC's own feeds there; the phone's add goes to the primary's list; the primary's list replaces this
    // PC's on the next sync; an unreachable primary leaves this PC's list read-only, with the line, on the phone and the page.
    internal async Task<string?> FeedSyncSmoke()
    {
        var (root, host, sharing, synced, keyBefore, mode) = (_workflowRoot, _settings.ShareHost, _settings.ShareModels, _settings.FeedsSyncedHost, Environment.GetEnvironmentVariable(ModelShare.KeyEnv), _settings.SyncMode);
        _workflowRoot = LauncherLogic.FindWorkflowRoot();
        _feedsStartSynced = true; // the Tailscale tick stays out of it
        var theirs = new List<string> { "https://both.example/rss", "https://primary.example/rss" };
        var primary = new ImageShare.Server(System.Net.IPAddress.Loopback, ModelShare.ImagePort, 1, () => "smoke-key", (r, _) =>
        {
            if (r.Path == ImageShare.SyncPath) // an older primary: the old sync stays on
                return Task.FromResult(ImageShare.Error(404, "No such path: " + r.Path));
            lock (theirs)
            {
                if (r.Method == "POST" && JsonDocument.Parse(r.Body).RootElement is var b)
                {
                    theirs.Remove(Str(b, "url"));
                    if (Str(b, "action") == "add")
                        theirs.Add(Str(b, "url"));
                }
                return Task.FromResult(new ImageShare.Response(200, JsonSerializer.Serialize(theirs.Select(u => new { url = u }))));
            }
        });
        string Local() => string.Join(" ", JsonDocument.Parse(File.ReadAllText(Path.Combine(LauncherLogic.LearningFolder, "feeds.json"))).RootElement.EnumerateArray().Select(f => Str(f, "url")));
        string Theirs() { lock (theirs) return string.Join(" ", theirs); }
        async Task<(int, string)> Call(string method, string body = "{}")
        {
            var (status, result) = await WebApi(method, "/api/knowledge", new Dictionary<string, string>(), Encoding.UTF8.GetBytes(body), "application/json", null);
            return (status, JsonSerializer.Serialize(result, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })); // "can't" as written
        }
        TextBlock? Line() => _knowledgeSection is { } k ? SmokeFind<TextBlock>(k, t => t.Text == FeedsOfflineLine) : null;
        Button? Find(string tag) => _knowledgeSection is { } k ? SmokeFind<Button>(k, b => tag.Equals(b.Tag)) : null;
        try
        {
            (_settings.ShareHost, _settings.ShareModels, _settings.FeedsSyncedHost, _settings.SyncMode, _syncNeedsUpdate) = ("127.0.0.1", false, "", "synced", true); // Local mode never syncs; a primary without /share/sync
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, "smoke-key");
            File.WriteAllText(Path.Combine(LauncherLogic.LearningFolder, "feeds.json"), """[{"url":"https://here.example/rss"},{"url":"https://both.example/rss"}]""");
            var (s, j) = await Call("GET");
            const string union = "https://both.example/rss https://primary.example/rss https://here.example/rss";
            if (s != 200 || Theirs() != union || Local() != union || !j.Contains("primary.example") || j.Contains(FeedsOfflineLine) || _settings.FeedsSyncedHost != "127.0.0.1")
                return $"the first sync is not a union: primary [{Theirs()}], here [{Local()}], {s} {j}";
            (s, j) = await Call("POST", """{"action":"add-feed","url":"https://added.example/rss"}""");
            if (s != 200 || !Theirs().EndsWith("https://added.example/rss") || !Local().EndsWith("https://added.example/rss"))
                return $"the add did not go to the primary: primary [{Theirs()}], here [{Local()}], {s} {j}";
            lock (theirs)
                theirs.RemoveAll(u => u.Contains("here.example") || u.Contains("both.example"));
            (s, j) = await Call("GET");
            if (s != 200 || Local() != "https://primary.example/rss https://added.example/rss" || j.Contains("here.example"))
                return $"the primary's list did not replace this PC's: primary [{Theirs()}], here [{Local()}], {s} {j}";
            primary.Dispose();
            (s, j) = await Call("GET");
            if (s != 200 || !j.Contains(FeedsOfflineLine) || !j.Contains("primary.example"))
                return $"unreachable: {s} {j}";
            (s, j) = await Call("POST", """{"action":"remove-feed","url":"https://primary.example/rss"}""");
            if (s != 400 || !j.Contains("Can't reach the main PC") || !Local().Contains("primary.example"))
                return $"a change while unreachable: {s} {j}, here [{Local()}]";
            OpenLearning("mk");
            for (var waited = 0; waited < 10000 && (Line() is null || Find("FeedRemove:https://primary.example/rss") is null); waited += 50)
                await Task.Delay(50);
            var (add, remove) = (Find("FeedAdd"), Find("FeedRemove:https://primary.example/rss"));
            if (Line() is null || add is not { IsEnabled: false } || remove is not { IsEnabled: false } || remove.ToolTip as string != FeedsOfflineWhy)
                return $"the page while unreachable: line {Line() is not null}, add {add?.IsEnabled}, remove {remove?.IsEnabled}";
            CloseLearning();
            return null;
        }
        finally
        {
            primary.Dispose();
            (_workflowRoot, _settings.ShareHost, _settings.ShareModels, _settings.FeedsSyncedHost, _settings.SyncMode) = (root, host, sharing, synced, mode);
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, keyBefore);
            (_feedsOffline, _syncNeedsUpdate) = (false, false);
        }
    }
}
