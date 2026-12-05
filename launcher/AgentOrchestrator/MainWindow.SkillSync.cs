using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Controls;

namespace AgentOrchestrator;

// The user's own skills (AppSettings.SkillsRoot, never the app's bundled <workflow root>\skills, which git brings), one set for
// every PC: the primary PC (the one sharing its models) owns them and serves them on its share listener (ImageShare.SkillsPath, the
// share key, as the other /share/ paths). A connected PC (ShareHost set) mirrors them, whole folders, at start once the link
// answers, when its Skills page (or the phone's) opens and after each change made in the app. Each skill's content hash as both
// PCs last agreed on it (AppSettings.SkillsSynced) tells an edit or delete here from one there; the first sync with a primary
// (AppSettings.SkillsSyncedHost) is a union. Changed on both: the newer edit wins and the other is kept beside it as
// "<name>.conflict-<pc>-<time>"; deleted on one and edited on the other: the edit wins. A skill over SkillSyncCap stays on its own
// PC. The on/off switches stay per-PC; a skill new to a PC arrives on. While the primary does not answer, the page is read-only.
// Once the primary answers /share/sync, skills are "skill" records instead (MainWindow.SyncApply.cs) and this sync gives way; the
// primary still serves /share/skills to a PC with an older app.
public partial class MainWindow
{
    internal const string SkillsOfflineLine = "Can't reach the main PC; showing this PC's last synced skills";
    internal const string SkillsOfflineWhy = "Can't reach the main PC, so skills can't be made or edited until it answers again.";
    internal const long SkillSyncCap = 5 << 20;
    private bool _skillsOffline; // a connected PC whose last sync failed to reach the primary
    private bool _skillsStartSynced;
    private string? _skillsNote; // the last sync's other trouble: skills over the cap, or a refusal
    private readonly SemaphoreSlim _skillsSyncing = new(1, 1);
    private static readonly JsonSerializerOptions SkillJson = new(JsonSerializerDefaults.Web);

    internal sealed record SkillState(string Name, string Hash, DateTime Modified, long Size);
    internal sealed record SkillManifest(string Pc, List<SkillState> Skills);
    internal sealed record SkillFile(string Path, string Data, DateTime Modified);
    internal sealed record SkillFolder(string Name, List<SkillFile> Files);
    internal sealed record SkillPayload(string Hash, DateTime Modified, List<SkillFile> Files); // a "skill" record's (MainWindow.SyncApply.cs)

    private bool SkillsReadOnly => _skillsOffline && FeedsConnected && !StoresAsRecords; // FeedsConnected: a connected PC with the share key

    // Every folder under root with a SKILL.md (not a sync's own .sync-* folder): a hash of its files (relative paths and bytes),
    // its newest file's time and its size. Over SkillSyncCap: no hash (it is not read).
    internal static List<SkillState> SkillStates(string root) =>
        (Directory.Exists(root) ? Directory.GetDirectories(root) : []).Where(f => !Path.GetFileName(f).StartsWith(".sync-", StringComparison.Ordinal))
            .Select(SkillStateOf).OfType<SkillState>().ToList();

    // One skill folder's state; null when it has no SKILL.md.
    internal static SkillState? SkillStateOf(string folder)
    {
        if (!File.Exists(Path.Combine(folder, "SKILL.md")))
            return null;
        var files = SkillFiles(folder);
        var size = files.Sum(f => f.Info.Length);
        var hash = "";
        if (size <= SkillSyncCap)
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var (relative, info) in files)
            {
                sha.AppendData(Encoding.UTF8.GetBytes(relative + "\0" + info.Length + "\0"));
                sha.AppendData(File.ReadAllBytes(info.FullName));
            }
            hash = Convert.ToHexString(sha.GetHashAndReset());
        }
        return new(Path.GetFileName(folder), hash, files.Max(f => f.Info.LastWriteTimeUtc), size);
    }

    private static List<(string Relative, FileInfo Info)> SkillFiles(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(f => (Path.GetRelativePath(folder, f).Replace('\\', '/'), new FileInfo(f)))
            .OrderBy(f => f.Item1, StringComparer.Ordinal).ToList();

    private static SkillFolder ReadSkillFolder(string root, string name, string? asName = null) =>
        new(asName ?? name, SkillFiles(Path.Combine(root, name)).Select(f => new SkillFile(f.Relative, Convert.ToBase64String(File.ReadAllBytes(f.Info.FullName)), f.Info.LastWriteTimeUtc)).ToList());

    // A skill's folder name: one plain folder under the skills folder (as NewSkill's check).
    private static bool SkillNameOk(string name) =>
        name.Length > 0 && name is not ("." or "..") && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.EndsWith('.');

    // The folder as sent, in place of root\<name>: written beside it first, then swapped in, so a refused or failed write leaves
    // the old one whole. recycle: the old folder goes there (the Recycle Bin, under its own name) instead of being deleted.
    // null = written; else why not.
    internal static string? WriteSkillFolder(string root, SkillFolder skill, Action<string>? recycle = null)
    {
        if (skill.Files.Any(f => f.Path is null || f.Data is null))
            return "Each file needs a path and data";
        if (!SkillNameOk(skill.Name))
            return $"Not a skill name: {skill.Name}";
        if (!skill.Files.Any(f => f.Path.Equals("SKILL.md", StringComparison.OrdinalIgnoreCase)))
            return "A skill needs a SKILL.md";
        if (skill.Files.Any(f => f.Path.Split('/') is var parts && parts.Any(p => !SkillNameOk(p))))
            return "A skill's files must stay inside its folder";
        var bytes = new List<byte[]>();
        try { bytes = skill.Files.Select(f => Convert.FromBase64String(f.Data)).ToList(); }
        catch (FormatException) { return "A file's data is not base64"; }
        if (bytes.Sum(b => (long)b.Length) > SkillSyncCap)
            return $"{skill.Name} is over {SkillSyncCap >> 20} MB, so it stays on its own PC";
        var swapped = false;
        var (folder, staging, aside) = (Path.Combine(root, skill.Name), Path.Combine(root, ".sync-" + Guid.NewGuid().ToString("N")), Path.Combine(root, ".sync-" + Guid.NewGuid().ToString("N")));
        try
        {
            for (var i = 0; i < bytes.Count; i++)
            {
                var file = Path.Combine([staging, .. skill.Files[i].Path.Split('/')]);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, bytes[i]);
                File.SetLastWriteTimeUtc(file, skill.Files[i].Modified); // the edit's own time, which decides a later conflict
            }
            if (Directory.Exists(folder))
            {
                if (recycle is not null)
                    recycle(folder);
                else
                    Directory.Move(folder, aside); // a rename: a locked file fails it whole
            }
            try { Directory.Move(staging, folder); }
            catch (IOException) when (Directory.Exists(aside))
            {
                Directory.Move(aside, folder); // if this fails too, the old folder stays in aside: never deleted below
                throw;
            }
            swapped = true;
            return null;
        }
        finally
        {
            foreach (var left in (swapped ? new[] { staging, aside } : [staging]).Where(Directory.Exists))
                try { Directory.Delete(left, true); }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { } // a .sync-* leftover: every scan passes it by
        }
    }

    private static string ManifestJson(string root) => JsonSerializer.Serialize(new SkillManifest(Environment.MachineName, SkillStates(root)), SkillJson);

    // The primary PC's GET/POST /share/skills on root: the manifest, one folder (?name=), or a put or delete, answered with the
    // manifest. added: a skill new to root (not a conflict copy), to switch on.
    internal static ImageShare.Response ServeSkills(ImageShare.Request request, string root, Action<string>? added = null)
    {
        try
        {
            if (request.Method == "GET")
            {
                if (System.Web.HttpUtility.ParseQueryString(request.Query)["name"] is not { } name)
                    return new(200, ManifestJson(root));
                return SkillNameOk(name) && File.Exists(Path.Combine(root, name, "SKILL.md"))
                    ? new(200, JsonSerializer.Serialize(ReadSkillFolder(root, name), SkillJson)) : ImageShare.Error(404, "No such skill");
            }
            using var body = JsonDocument.Parse(request.Body);
            var (action, skillName) = (Str(body.RootElement, "action"), Str(body.RootElement, "name"));
            if (action == "delete" && SkillNameOk(skillName))
            {
                if (Directory.Exists(Path.Combine(root, skillName)))
                    LauncherLogic.Recycle(Path.Combine(root, skillName)); // the Recycle Bin: a synced delete can be undone
            }
            else if (action == "put" && body.RootElement.Deserialize<SkillFolder>(SkillJson) is { Name: not null, Files: not null } skill)
            {
                var isNew = !Directory.Exists(Path.Combine(root, skill.Name));
                Directory.CreateDirectory(root);
                if (WriteSkillFolder(root, skill) is { } refused)
                    return ImageShare.Error(400, refused);
                if (isNew && !skill.Name.Contains(".conflict-", StringComparison.Ordinal))
                    added?.Invoke(skill.Name);
            }
            else
                return ImageShare.Error(400, "Send {\"action\": \"put\", \"name\", \"files\"} or {\"action\": \"delete\", \"name\"}");
            return new(200, ManifestJson(root));
        }
        catch (JsonException) { return ImageShare.Error(400, "The body is not JSON"); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return ImageShare.Error(409, x.Message); }
    }

    // This PC as the primary: its own skills folder; one arriving from the other PC is switched on here, and the page redrawn.
    private ImageShare.Response ServeSkills(ImageShare.Request request)
    {
        var response = ServeSkills(request, AppSettings.SkillsRoot, name => SetSkill(name, true));
        if (request.Method == "POST")
            RefreshSkillsPageIfShown();
        return response;
    }

    // Each Tailscale tick (MainWindow.Tailnet.cs) until one sync reaches the primary after start.
    private async Task SyncSkillsAtStartAsync()
    {
        if (_skillsStartSynced || !FeedsConnected || StoresAsRecords)
            return;
        await SyncSkillsAsync();
        _skillsStartSynced = !_skillsOffline;
    }

    // A connected PC: its skills and the primary's made the same (one sync at a time); then its Skills page redrawn.
    private async Task SyncSkillsAsync()
    {
        if (StoresAsRecords) // skills are records (MainWindow.SyncApply.cs): a sync with the primary (its scan first; the primary
        {                    // only scans), then the page drawn again once what it took is written
            await SyncNowAsync();
            await _storesOne.WaitAsync();
            _storesOne.Release();
            RefreshSkillsPageIfShown();
            return;
        }
        if (!FeedsConnected)
            return;
        await _skillsSyncing.WaitAsync();
        try { await SyncSkillsOnceAsync(); }
        finally { _skillsSyncing.Release(); }
        RefreshSkillsPageIfShown();
    }

    private async Task SyncSkillsOnceAsync()
    {
        var (host, key, root) = (_settings.ShareHost, WebKey(ModelShare.KeyEnv) ?? "", AppSettings.SkillsRoot);
        var agreed = new Dictionary<string, string>(_settings.SkillsSyncedHost == host ? _settings.SkillsSynced : new(), StringComparer.OrdinalIgnoreCase);
        var tooBig = new List<string>();
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
            var primary = ModelShare.ImagesUrl(host);
            var theirs = JsonSerializer.Deserialize<SkillManifest>(await ImageShare.FetchSkillsAsync(http, primary, key, null, CancellationToken.None), SkillJson)!;
            Directory.CreateDirectory(root);
            var mine = SkillStates(root).ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
            var remote = theirs.Skills.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);

            async Task Push(string name, string? asName = null)
            {
                var skill = ReadSkillFolder(root, name, asName);
                await ImageShare.ChangeSkillAsync(http, primary, key, JsonSerializer.Serialize(new { action = "put", skill.Name, skill.Files }, SkillJson), CancellationToken.None);
            }
            async Task Pull(string name, string? asName = null)
            {
                var skill = JsonSerializer.Deserialize<SkillFolder>(await ImageShare.FetchSkillsAsync(http, primary, key, name, CancellationToken.None), SkillJson)!;
                var isNew = !Directory.Exists(Path.Combine(root, asName ?? name));
                if (WriteSkillFolder(root, skill with { Name = asName ?? name }) is { } refused)
                    throw new InvalidOperationException(refused);
                if (isNew && asName is null)
                    SetSkill(name, true);
            }
            string Backup(string name, SkillState older, string pc) => $"{name}.conflict-{pc}-{older.Modified.ToLocalTime():yyyyMMdd-HHmmss}";

            foreach (var name in mine.Keys.Union(remote.Keys, StringComparer.OrdinalIgnoreCase).ToList())
            {
                var (here, there) = (mine.GetValueOrDefault(name), remote.GetValueOrDefault(name));
                if (here is { Size: > SkillSyncCap } || there is { Size: > SkillSyncCap })
                {
                    tooBig.Add(name);
                    continue;
                }
                var was = agreed.GetValueOrDefault(name);
                if (here?.Hash == there?.Hash)
                    continue;
                if (there?.Hash == was) // changed here only
                {
                    if (here is null)
                        await ImageShare.ChangeSkillAsync(http, primary, key, JsonSerializer.Serialize(new { action = "delete", name }, SkillJson), CancellationToken.None);
                    else
                        await Push(name);
                }
                else if (here?.Hash == was) // changed there only
                {
                    if (there is null)
                        LauncherLogic.Recycle(Path.Combine(root, name));
                    else
                        await Pull(name);
                }
                else if (here is null) // deleted here, edited there: the edit wins
                    await Pull(name);
                else if (there is null)
                    await Push(name);
                else if (here.Modified >= there.Modified) // both edited: the newer wins, the older kept beside it
                {
                    var backup = Backup(name, there, theirs.Pc);
                    await Pull(name, backup);
                    await Push(backup);
                    await Push(name);
                }
                else
                {
                    var backup = Backup(name, here, Environment.MachineName);
                    if (WriteSkillFolder(root, ReadSkillFolder(root, name, backup)) is { } refused)
                        throw new InvalidOperationException(refused);
                    await Push(backup);
                    await Pull(name);
                }
            }
        }
        catch (Exception x) when (x is HttpRequestException or TaskCanceledException || x is InvalidOperationException { Message: ImageShare.CannotReach })
        {
            _skillsOffline = true;
            return;
        }
        catch (Exception x) when (x is InvalidOperationException or JsonException or IOException or UnauthorizedAccessException)
        {
            (_skillsOffline, _skillsNote) = (false, "Skills didn't sync with the main PC: " + x.Message);
            return;
        }
        _skillsOffline = false;
        _skillsNote = tooBig.Count > 0 ? $"Over {SkillSyncCap >> 20} MB, so not synced with the main PC: {string.Join(", ", tooBig)}" : null;
        _settings.SkillsSyncedHost = host;
        _settings.SkillsSynced = SkillStates(root).Where(s => !tooBig.Contains(s.Name, StringComparer.OrdinalIgnoreCase)).ToDictionary(s => s.Name, s => s.Hash);
        _settings.Save();
    }

    // --webapp-smoke, after FeedSyncSmoke: this window as a connected PC with a fake primary on loopback:ModelShare.ImagePort, serving
    // a folder of its own with ServeSkills. The first sync is a union, and a skill edited on both keeps the newer and a backup of the
    // older; a skill made or saved on the phone here reaches the primary; one made or edited there reaches this PC; the bundled
    // skills are untouched; an unreachable primary leaves the skills read-only, with the line, on the phone and the page.
    internal async Task<string?> SkillSyncSmoke()
    {
        var (root, host, sharing, syncedHost, synced, on, keyBefore) = (_workflowRoot, _settings.ShareHost, _settings.ShareModels, _settings.SkillsSyncedHost,
            _settings.SkillsSynced, _settings.Skills.ToList(), Environment.GetEnvironmentVariable(ModelShare.KeyEnv));
        var mode = _settings.SyncMode;
        _workflowRoot = LauncherLogic.FindWorkflowRoot();
        _skillsStartSynced = true; // the Tailscale tick stays out of it
        var (mine, theirs) = (AppSettings.SkillsRoot, Path.Combine(AppSettings.DataRoot, "smoke-primary-skills"));
        var bundled = _workflowRoot is null ? null : Path.Combine(_workflowRoot, "skills");
        string Bundled() => bundled is null ? "" : string.Join(" ", SkillStates(bundled).Select(s => s.Name + s.Hash + s.Modified.Ticks));
        var bundledBefore = Bundled();
        var primary = new ImageShare.Server(System.Net.IPAddress.Loopback, ModelShare.ImagePort, 1, () => "smoke-key", (r, _) => Task.FromResult(r.Path == ImageShare.SyncPath
            ? ImageShare.Error(404, "No such path: " + r.Path) : ServeSkills(r, theirs))); // an older primary: the record sync stays off
        void Write(string folder, string name, string body, DateTime? when = null)
        {
            Directory.CreateDirectory(Path.Combine(folder, name));
            var file = Path.Combine(folder, name, "SKILL.md");
            File.WriteAllText(file, $"---\nname: {name}\ndescription: smoke\n---\n{body}\n");
            if (when is { } w)
                File.SetLastWriteTimeUtc(file, w);
        }
        string Read(string folder, string name) => File.Exists(Path.Combine(folder, name, "SKILL.md")) ? File.ReadAllText(Path.Combine(folder, name, "SKILL.md")).Split("---\n")[^1].Trim() : "(none)";
        string? Conflict(string folder) => Directory.GetDirectories(folder, "smoke-both.conflict-*").Select(Path.GetFileName).SingleOrDefault();
        async Task<(int, string)> Call(string method, string path, string body = "{}")
        {
            var (status, result) = await WebApi(method, path, new Dictionary<string, string>(), Encoding.UTF8.GetBytes(body), "application/json", null);
            return (status, JsonSerializer.Serialize(result, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        }
        async Task<bool> Until(Func<bool> done)
        {
            for (var waited = 0; waited < 10000 && !done(); waited += 50)
                await Task.Delay(50);
            return done();
        }
        try
        {
            (_settings.ShareHost, _settings.ShareModels, _settings.SkillsSyncedHost, _settings.SyncMode, _syncNeedsUpdate) = ("127.0.0.1", false, "", "synced", true); // Local mode never syncs
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, "smoke-key");
            Directory.CreateDirectory(theirs);
            Write(mine, "smoke-here", "made here");
            Write(theirs, "smoke-there", "made there");
            Write(mine, "smoke-both", "older, here", DateTime.UtcNow.AddHours(-2));
            Write(theirs, "smoke-both", "newer, there", DateTime.UtcNow.AddHours(-1));
            var (s, j) = await Call("GET", "/api/skills");
            var backup = Conflict(mine);
            if (s != 200 || Read(theirs, "smoke-here") != "made here" || Read(mine, "smoke-there") != "made there" || !j.Contains("smoke-there") ||
                Read(mine, "smoke-both") != "newer, there" || Read(theirs, "smoke-both") != "newer, there" || backup is null ||
                !backup.StartsWith($"smoke-both.conflict-{Environment.MachineName}-") || Read(mine, backup) != "older, here" || Read(theirs, backup) != "older, here" ||
                _settings.SkillsSyncedHost != "127.0.0.1" || !_settings.Skills.Contains("smoke-there"))
                return $"the first sync: {s} {j}; here [{string.Join(" ", SkillStates(mine).Select(x => x.Name))}], there [{string.Join(" ", SkillStates(theirs).Select(x => x.Name))}]";
            (s, j) = await Call("POST", "/api/skills/new", """{"name":"smoke-new","description":"made on the phone"}""");
            if (s != 200 || !await Until(() => File.Exists(Path.Combine(theirs, "smoke-new", "SKILL.md"))))
                return $"a skill made here did not reach the primary: {s} {j}";
            (s, j) = await Call("POST", "/api/skills/save", """{"key":"smoke-here","text":"---\nname: smoke-here\n---\nsaved here"}""");
            if (s != 200 || !await Until(() => Read(theirs, "smoke-here") == "saved here"))
                return $"a skill saved here did not reach the primary: {s} {j}, there: {Read(theirs, "smoke-here")}";
            Write(theirs, "smoke-there", "edited there");
            Write(theirs, "smoke-there-new", "new there");
            (s, j) = await Call("GET", "/api/skills");
            if (s != 200 || Read(mine, "smoke-there") != "edited there" || Read(mine, "smoke-there-new") != "new there" || Read(mine, "smoke-here") != "saved here")
                return $"the primary's edit and new skill did not reach this PC: {s} {j}";
            if (Bundled() != bundledBefore || SkillStates(theirs).Any(x => bundled is not null && Directory.Exists(Path.Combine(bundled, x.Name))))
                return "a bundled skill was synced or changed";
            primary.Dispose();
            (s, j) = await Call("GET", "/api/skills");
            if (s != 200 || !j.Contains(SkillsOfflineLine) || !j.Contains("smoke-there-new"))
                return $"unreachable: {s} {j}";
            (s, j) = await Call("POST", "/api/skills/new", """{"name":"smoke-offline","description":""}""");
            if (s != 409 || !j.Contains("Can't reach the main PC") || Directory.Exists(Path.Combine(mine, "smoke-offline")))
                return $"a new skill while unreachable: {s} {j}";
            OpenSkills();
            Button? New() => SmokeFind<Button>(SkillsView, b => "SkillsNew".Equals(b.Tag));
            if (!await Until(() => SmokeFind<TextBlock>(SkillsView, t => t.Text == SkillsOfflineLine) is not null) || New() is not { IsEnabled: false } n || n.ToolTip as string != SkillsOfflineWhy)
                return $"the page while unreachable: line {SmokeFind<TextBlock>(SkillsView, t => t.Text == SkillsOfflineLine) is not null}, New skill {New()?.IsEnabled}";
            CloseSkills();
            return null;
        }
        finally
        {
            primary.Dispose();
            (_workflowRoot, _settings.ShareHost, _settings.ShareModels, _settings.SkillsSyncedHost, _settings.SkillsSynced, _settings.Skills, _settings.SyncMode) = (root, host, sharing, syncedHost, synced, on, mode);
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, keyBefore);
            (_skillsOffline, _skillsNote, _syncNeedsUpdate) = (false, null, false);
            foreach (var folder in new[] { theirs }.Concat(Directory.Exists(mine) ? Directory.GetDirectories(mine, "smoke-*") : []))
                if (Directory.Exists(folder))
                    Directory.Delete(folder, true);
        }
    }
}
