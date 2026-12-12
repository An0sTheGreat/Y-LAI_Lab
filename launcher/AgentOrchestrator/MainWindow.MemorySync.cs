using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Controls;

namespace AgentOrchestrator;

// The memory (memory.py's memory.db), one for every PC: the primary PC (the one sharing its models) keeps it, and merges a
// connected PC's on its share listener (POST ImageShare.MemoryPath, the share key, as the other /share/ paths). A connected PC
// (ShareHost set) keeps a synced copy, so its chats still use memory while the link is down: it sends its whole store
// (memory.py export, tombstones included) and imports the primary's merged store back (memory.py import: newest change wins
// per uid; the first sync is a deduplicated union). At start once the link answers, every MemorySyncEvery while connected,
// when the Memory page opens, after each change there, and after a chat turn that saved memory. Never sent anywhere but the
// primary PC. While the primary does not answer, the page is read-only (chats still read this PC's copy).
public partial class MainWindow
{
    internal const string MemoryOfflineLine = "Can't reach the main PC; showing this PC's last synced memory (chats here still use it)";
    internal const string MemoryOfflineWhy = "Can't reach the main PC, so memory can't be added, edited or deleted here until it answers again.";
    private static readonly TimeSpan MemorySyncEvery = TimeSpan.FromMinutes(5);
    private bool _memoryOffline; // a connected PC whose last sync failed to reach the primary
    private string? _memoryNote; // the last sync's other trouble (the primary refused it)
    private DateTime _memorySynced; // the last sync that reached the primary (UTC); MinValue = none since start
    private readonly SemaphoreSlim _memorySyncing = new(1, 1);

    private bool MemoryReadOnly => _memoryOffline && FeedsConnected; // FeedsConnected: a connected PC with the share key

    // memory.py import of records (a {"records": [...]} JSON) on folder, through a file beside its memory.db (a store can be
    // longer than a command line); the engine's answer is the merged store.
    private async Task<(JsonElement? Result, string? Error)> ImportMemoryAsync(string folder, string records)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"memory-sync-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(file, records);
            return await RunLearningAsync("memory.py", folder, "import", file);
        }
        finally { File.Delete(file); }
    }

    // Each Tailscale tick (MainWindow.Tailnet.cs): the first sync after start, then one every MemorySyncEvery; the Memory page,
    // when shown, is drawn again with it. Also after a chat turn that saved memory (MainWindow.Chat.cs, now = true).
    private async Task SyncMemoryOnTickAsync(bool now = false)
    {
        if (StoresAsRecords) // memory items are records (MainWindow.SyncApply.cs): the tick's sync scans them
        {
            if (now)
                await ScanMemoryAsync();
            return;
        }
        if (!FeedsConnected || !now && DateTime.UtcNow - _memorySynced < MemorySyncEvery)
            return;
        if (_learningPage == "mk")
            await RefreshMemory(); // syncs first
        else
            await SyncMemoryAsync();
    }

    // A connected PC: its memory and the primary's made the same (one sync at a time); true when this PC's store changed.
    private async Task<bool> SyncMemoryAsync()
    {
        if (StoresAsRecords) // the primary too: its own changes recorded at once
        {
            await ScanMemoryAsync();
            return false;
        }
        if (!FeedsConnected)
            return false;
        await _memorySyncing.WaitAsync();
        try { return await SyncMemoryOnceAsync(); }
        finally { _memorySyncing.Release(); }
    }

    private async Task<bool> SyncMemoryOnceAsync()
    {
        var (host, key, folder) = (_settings.ShareHost, WebKey(ModelShare.KeyEnv) ?? "", LauncherLogic.LearningFolder);
        var (mine, error) = await RunLearningAsync("memory.py", folder, "export");
        if (mine is null)
        {
            _memoryNote = "Memory didn't sync with the main PC: " + error;
            return false;
        }
        string merged;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            merged = await ImageShare.SyncMemoryAsync(http, ModelShare.ImagesUrl(host), key, mine.Value.GetRawText(), CancellationToken.None);
        }
        catch (Exception x) when (x is HttpRequestException or TaskCanceledException || x is InvalidOperationException { Message: ImageShare.CannotReach })
        {
            _memoryOffline = true;
            return false;
        }
        catch (InvalidOperationException x)
        {
            (_memoryOffline, _memoryNote) = (false, "Memory didn't sync with the main PC: " + x.Message);
            return false;
        }
        _memoryOffline = false;
        var (result, importError) = await ImportMemoryAsync(folder, merged);
        _memoryNote = importError is null ? null : "Memory didn't sync with the main PC: " + importError;
        if (importError is null)
            _memorySynced = DateTime.UtcNow;
        return result is { } r && r.TryGetProperty("changed", out var changed) && changed.TryGetInt32(out var n) && n > 0;
    }

    // The primary PC's POST /share/memory on folder: the connected PC's records merged in, answered with the merged store.
    internal async Task<ImageShare.Response> ServeMemoryAsync(ImageShare.Request request, string folder)
    {
        var (result, error) = await ImportMemoryAsync(folder, Encoding.UTF8.GetString(request.Body));
        return result is { } r ? new(200, r.GetRawText()) : ImageShare.Error(400, error ?? "No memory store");
    }

    // This PC as the primary: its own memory; a change from the other PC redraws its Memory page.
    private async Task<ImageShare.Response> ServeMemoryAsync(ImageShare.Request request)
    {
        var response = await ServeMemoryAsync(request, LauncherLogic.LearningFolder);
        if (response.Status == 200 && JsonDocument.Parse(response.Json).RootElement.TryGetProperty("changed", out var c) && c.GetInt32() > 0 && _learningPage == "mk")
            _ = RefreshMemory();
        return response;
    }

    // --webapp-smoke, after SkillSyncSmoke: this window as a connected PC with a fake primary on loopback:ModelShare.ImagePort,
    // serving a learning folder of its own with ServeMemoryAsync. The page opening syncs: a union with one copy of what both
    // remembered; a memory added on this page reaches the primary; one added and one edited there reach this PC; a delete here
    // goes there; an unreachable primary leaves the page read-only, with the line, and this PC's copy still readable by chats.
    // Both stores are the smoke's own, in a temp folder it makes: for its run AGENT_ORCHESTRATOR_DATA points there, so this
    // window's LearningFolder is that folder's, and the data folder it was started with (its memory.db) is never opened.
    internal async Task<string?> MemorySyncSmoke()
    {
        var dataBefore = Environment.GetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA");
        if (dataBefore is null || !Path.GetFullPath(dataBefore).StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase))
            return $"refused: AGENT_ORCHESTRATOR_DATA must be a temp folder, not {dataBefore ?? "unset (the real data)"}";
        var configured = Path.Combine(LauncherLogic.LearningFolder, "memory.db");
        static (bool, long, DateTime) Stamp(string file) => File.Exists(file) ? (true, new FileInfo(file).Length, File.GetLastWriteTimeUtc(file)) : (false, 0, default);
        var configuredBefore = Stamp(configured);
        var (root, host, sharing, keyBefore, mode) = (_workflowRoot, _settings.ShareHost, _settings.ShareModels, Environment.GetEnvironmentVariable(ModelShare.KeyEnv), _settings.SyncMode);
        _workflowRoot = LauncherLogic.FindWorkflowRoot();
        _memorySynced = DateTime.MaxValue; // the Tailscale tick stays out of it
        var area = Path.Combine(Path.GetTempPath(), $"AgentOrchestrator-smoke-memory-{Guid.NewGuid():N}"); // swept as other smoke folders if left
        var (mine, theirs) = (Path.Combine(area, "learning"), Path.Combine(area, "primary-learning")); // mine: LearningFolder once area is the data folder
        var primary = new ImageShare.Server(System.Net.IPAddress.Loopback, ModelShare.ImagePort, 1, () => "smoke-key", (r, _) => r.Path == ImageShare.SyncPath // an older primary: the old sync stays on
            ? Task.FromResult(ImageShare.Error(404, "No such path: " + r.Path)) : ServeMemoryAsync(r, theirs));
        async Task<string> Texts(string folder) => (await RunLearningAsync("memory.py", folder, "list")).Result is { } l
            ? string.Join("|", l.GetProperty("items").EnumerateArray().Select(i => Str(i, "text")).Order()) : "(none)";
        async Task<string> Id(string folder, string text) => (await RunLearningAsync("memory.py", folder, "list")).Result!.Value.GetProperty("items")
            .EnumerateArray().First(i => Str(i, "text") == text).GetProperty("id").GetRawText();
        async Task<bool> Until(Func<Task<bool>> done)
        {
            for (var waited = 0; waited < 15000; waited += 100)
            {
                if (await done())
                    return true;
                await Task.Delay(100);
            }
            return false;
        }
        TextBlock? Line() => _memorySection is { } m ? SmokeFind<TextBlock>(m, t => t.Text == MemoryOfflineLine) : null;
        Button? Find(string tag) => _memorySection is { } m ? SmokeFind<Button>(m, b => tag.Equals(b.Tag)) : null;
        try
        {
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", area);
            (_settings.ShareHost, _settings.ShareModels, _settings.SyncMode, _syncNeedsUpdate) = ("127.0.0.1", false, "synced", true); // Local mode never syncs; a primary without /share/sync
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, "smoke-key");
            Directory.CreateDirectory(theirs);
            await RunLearningAsync("memory.py", mine, "add", "fact", "Smoke here only knows Sam keeps bees");
            await RunLearningAsync("memory.py", mine, "add", "preference", "Smoke Sam likes strong green tea");
            await RunLearningAsync("memory.py", theirs, "add", "fact", "Smoke the primary knows Sam rows on Sundays");
            await RunLearningAsync("memory.py", theirs, "add", "preference", "smoke sam likes strong green tea.");
            OpenLearning("mk"); // the page opening syncs
            if (!await Until(async () => await Texts(mine) is var t && t == await Texts(theirs) && t.Split('|').Length == 3 && t.Contains("keeps bees") &&
                    t.Contains("rows on Sundays") && t.Contains("likes strong green tea", StringComparison.OrdinalIgnoreCase) && Find("MemoryAdd") is { IsEnabled: true }))
                return $"the first sync: here [{await Texts(mine)}], there [{await Texts(theirs)}]";
            await ChangeMemory("add", "fact", "Smoke added on this page");
            if (!(await Texts(theirs)).Contains("Smoke added on this page"))
                return $"a memory added here did not reach the primary: there [{await Texts(theirs)}]";
            await RunLearningAsync("memory.py", theirs, "add", "fact", "Smoke added on the primary");
            await RunLearningAsync("memory.py", theirs, "edit", await Id(theirs, "Smoke the primary knows Sam rows on Sundays"), "Smoke Sam rows on Saturdays now");
            await RefreshMemory(); // as the page opening again
            if (await Texts(mine) is var here && (!here.Contains("Smoke added on the primary") || !here.Contains("Saturdays") || here.Contains("Sundays") ||
                Find("MemoryDelete:" + await Id(mine, "Smoke added on the primary")) is null))
                return $"the primary's new and edited memory did not reach this PC: here [{here}]";
            await ChangeMemory("delete", await Id(mine, "Smoke here only knows Sam keeps bees"));
            if ((await Texts(theirs)).Contains("bees"))
                return $"a delete here did not reach the primary: there [{await Texts(theirs)}]";
            primary.Dispose();
            await RefreshMemory();
            var add = Find("MemoryAdd");
            var delete = Find("MemoryDelete:" + await Id(mine, "Smoke added on the primary"));
            if (Line() is null || add is not { IsEnabled: false } || delete is not { IsEnabled: false } || delete.ToolTip as string != MemoryOfflineWhy)
                return $"the page while unreachable: line {Line() is not null}, add {add?.IsEnabled}, delete {delete?.IsEnabled}";
            // Turn off is a change (refused while unreachable); Use memory in chats is this PC's own switch (still works)
            var toggle = Find("MemoryToggle:" + await Id(mine, "Smoke added on the primary"));
            var use = _memorySection is { } ms ? SmokeFind<System.Windows.Controls.Primitives.ToggleButton>(ms, b => "MemoryEnabled".Equals(b.Tag)) : null;
            if (toggle is not { IsEnabled: false } || use is not { IsEnabled: true, IsChecked: true })
                return $"the page while unreachable: turn off {toggle?.IsEnabled}, use memory {use?.IsEnabled} {use?.IsChecked}";
            if (!(await Texts(mine)).Contains("Smoke added on the primary"))
                return $"this PC's copy while unreachable: [{await Texts(mine)}]";
            CloseLearning();
            if (Stamp(configured) != configuredBefore || File.Exists(configured + ".smoke-kept"))
                return $"the data folder's own memory.db was touched: {configured}";
            return null;
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", dataBefore);
            primary.Dispose();
            (_workflowRoot, _settings.ShareHost, _settings.ShareModels, _settings.SyncMode) = (root, host, sharing, mode);
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, keyBefore);
            (_memoryOffline, _memoryNote, _memorySynced, _syncNeedsUpdate) = (false, null, DateTime.MinValue, false);
            try { Directory.Delete(area, true); } catch (IOException) { }
        }
    }
}
