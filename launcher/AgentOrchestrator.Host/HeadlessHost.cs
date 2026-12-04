using System.Diagnostics;
using System.Text.Json;

namespace AgentOrchestrator;

// The phone app's host without a window (Program.cs): hello, the conversation list, reading and deleting one, and send/stop of a
// Chat turn. Every other family answers 501 (WebApi.Unsupported), which the phone app shows as not available on this PC.
// Members run on UiLoop's one thread, so the state below needs no lock; the engine's reader posts back onto it.
internal sealed class HeadlessHost(IUiDispatcher ui, Func<Tailscale.State?> tailnet) : IAppHost
{
    private static readonly string[] Families = ["conversations", "send/stop"];
    private readonly ConversationStore _store = Loaded(new(AppSettings.DataRoot));
    private static ConversationStore Loaded(ConversationStore store) { store.Load(); return store; }
    private readonly AppSettings _settings = AppSettings.Load();
    private readonly WebEvents _events = new();
    private Process? _run; // the running turn's engine
    private string _replyText = "";

    public bool Supports(string routeFamily) => Families.Contains(routeFamily);

    public string PcName => Environment.MachineName;
    public string Version => typeof(WebApi).Assembly.GetName().Version?.ToString(3) ?? "";
    public string DnsName => tailnet()?.DnsName ?? "";
    public string Login => tailnet()?.Login ?? "";

    public ConversationStore.SidebarView ConversationView() => _store.View();
    public string? RunningId { get; private set; }
    public bool ProjectsOn => _settings.Projects;
    public string WorkerName(string conversationId) => _store.Get(conversationId)?.Worker ?? "";

    public (int, object) Conversation(string id)
    {
        if (_store.Get(id) is not { } c)
            return NoSuch;
        var busy = id == RunningId;
        return (200, new
        {
            id, title = ConversationStore.TitleOf(c), kind = WebApi.Kind(c.Kind), worker = c.Worker, busy, queued = 0, prompt = (object?)null,
            reply = busy ? new { text = _replyText, status = "" } : null, context = (object?)null,
            messages = c.Messages.Select(m => new { role = m.Role, text = m.Content, time = m.Time, stats = m.Stats, worker = (string?)null, images = new List<string>() }).ToList(),
        });
    }

    public (int, object) OpenEvents(string id)
    {
        if (_store.Get(id) is null)
            return NoSuch;
        var busy = id == RunningId;
        var life = new CancellationTokenSource();
        var hello = JsonSerializer.Serialize(new { e = "hello", busy, queued = 0, prompt = (object?)null, reply = busy ? new { text = _replyText, status = "" } : null, picture = (object?)null, events = (object?)null });
        return (200, new WebServer.EventStream(hello, _events.Subscribe(id, life.Token), life));
    }

    public (int, object) DeleteChat(string id) =>
        _store.Get(id) is null ? NoSuch : id == RunningId ? (409, new { error = "Stop its reply or run first" }) : (200, new { ok = _store.Delete(id) });

    // ponytail: a second copy of the desktop's Chat turn (MainWindow.Chat.cs RunTurn/FinishChatTurn is woven into its WPF views):
    // one engine run per send, no queue, attachments, summary, effort, suggestion or custom-worker sync. Move RunTurn's UI-free
    // part into Core when the Linux desktop needs it, and have both hosts call that.
    public (int, object) Send(JsonElement body)
    {
        var (id, text) = (WebApi.Field(body, "id"), WebApi.Field(body, "text").Trim());
        if (text.Length == 0)
            return (400, new { error = "Empty message" });
        if (text.StartsWith('/'))
            return (400, new { error = "Slash commands only work at the PC." });
        if (RunningId is not null)
            return (409, new { error = "A reply is running; stop it first." });
        if (LauncherLogic.FindWorkflowRoot() is not { } root)
            return (500, new { error = "The engine folder (engine/orchestrator.py) was not found beside this host." });
        var c = id.Length == 0 ? _store.Create("", "chat") : _store.Get(id);
        if (c is null)
            return (404, new { error = "No such conversation" });
        if (id.Length == 0)
            c.Worker = _settings.ChatWorker;
        var title = c.Messages.Count == 0;
        c.Messages.Add(new("user", text, DateTimeOffset.Now));
        _store.Save(c);
        var request = Path.Combine(Path.GetTempPath(), $"y-lai-lab-chat-{Guid.NewGuid():N}.json");
        try
        {
            var folder = LauncherLogic.PrepareChatFolder("", root, _settings.Workers, out _, keep: Path.Combine(Path.GetTempPath(), "y-lai-lab-chat-" + c.Id)).Path;
            System.IO.File.WriteAllText(request, LauncherLogic.BuildChatRequest(c.Worker, c.Messages, title: title));
            _run = Process.Start(LauncherLogic.BuildChatStartInfo(LauncherLogic.FindPython(), root, folder, request))!;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            System.IO.File.Delete(request);
            return (500, new { error = x.Message });
        }
        (RunningId, _replyText) = (c.Id, "");
        _ = Task.Run(() => Pump(_run, c.Id, request));
        return (200, new { id = c.Id, queued = false });
    }

    // The engine's lines (off the UI thread): its events go to the phone as they come; at the end the reply is saved on the UI thread.
    private async Task Pump(Process process, string id, string request)
    {
        string? reply = null, title = null;
        var stderr = process.StandardError.ReadToEndAsync();
        while (await process.StandardOutput.ReadLineAsync() is { } line)
        {
            if (LauncherLogic.TryParseEvent(line) is not { } ev)
                continue;
            var json = line[LauncherLogic.EventPrefix.Length..];
            _events.Publish(id, json);
            var (kind, text) = (Str(ev, "e"), Str(ev, "text"));
            if (kind == "delta" && Str(ev, "kind") == "answer")
                ui.Post(() => _replyText += text);
            else if (kind is "chat_reply")
                reply = text;
            else if (kind == "chat_title")
                title = text;
        }
        await process.WaitForExitAsync();
        var failed = process.ExitCode != 0 && reply is null ? (await stderr).Trim() : "";
        try { System.IO.File.Delete(request); } catch (IOException) { }
        ui.Post(() =>
        {
            if (_store.Get(id) is { } c)
            {
                if (reply is not null || _replyText.Length > 0)
                    c.Messages.Add(new("assistant", reply ?? _replyText, DateTimeOffset.Now));
                else if (failed.Length > 0)
                    c.Messages.Add(new("assistant", "The engine stopped: " + failed.Split('\n')[^1], DateTimeOffset.Now));
                if (title is { Length: > 0 } && c.Title is null)
                    c.Title = title;
                _store.Save(c);
            }
            (RunningId, _run, _replyText) = (null, null, "");
            process.Dispose();
            _events.Publish(id, """{"e":"saved"}""");
        });
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    public (int, object) Stop(JsonElement body)
    {
        if (RunningId is null || WebApi.Field(body, "id") != RunningId)
            return (409, new { error = "Nothing is running there." });
        StopRun();
        return (200, new { ok = true });
    }

    // What was said so far is kept (Pump saves it when the engine has exited).
    internal void StopRun()
    {
        try { _run?.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
    }

    public (int, object) Answer(JsonElement body) => (409, new { error = "That request was already answered." });

    private static readonly (int, object) NoSuch = (404, new { error = "No such conversation" });
    private static readonly (int, object) No = WebApi.Unsupported;

    // Supported families' members this host does not have yet: 501 like an unsupported family.
    public (int, object) PicturePreview(string id) => No;
    public (int, object) RenameChat(string id, JsonElement body) => No;
    public (int, object) ArchiveChat(string id, JsonElement body) => No;
    public (int, object) MoveChat(string id, JsonElement body) => No;
    public (int, object) File(string? path, int width) => WebApi.NotFound;
    public (int, object) Upload(string? fileName, byte[] body) => No;
    public Task<List<ImageShare.Model>?> SharedImageModels() => Task.FromResult<List<ImageShare.Model>?>(null);
    public (int, object) Composer(List<ImageShare.Model>? shared) => No;
    public (int, object) SetComposer(JsonElement body, List<ImageShare.Model>? shared) => No;

    // Unsupported families: WebApi answers 501 before calling these.
    private static NotSupportedException Never => new("WebApi gates this family (Supports)");
    public Task<object> Pcs() => throw Never;
    public (int, object) NewProject(JsonElement body) => throw Never;
    public (int, object) RenameProject(string id, JsonElement body) => throw Never;
    public (int, object) DeleteProject(string id) => throw Never;
    public (int, object) Code(string method, string rest, IReadOnlyDictionary<string, string> query, JsonElement body) => throw Never;
    public (int, object) FsDirs(string? path) => throw Never;
    public Task<(int, object)> Skills() => throw Never;
    public (int, object) Skill(string? key) => throw Never;
    public (int, object) SetSkill(JsonElement body) => throw Never;
    public (int, object) FavoriteSkill(JsonElement body) => throw Never;
    public (int, object) NewSkill(JsonElement body) => throw Never;
    public (int, object) SaveSkill(JsonElement body) => throw Never;
    public object Settings() => throw Never;
    public (int, object) SetSettings(JsonElement body) => throw Never;
    public (int, object) ResetStats() => throw Never;
    public (int, object) Usage() => throw Never;
    public (int, object) DeletePicture(string path) => throw Never;
    public (int, object) Images(List<ImageShare.Model>? shared) => throw Never;
    public (int, object) ImagesStatus() => throw Never;
    public (int, object) ImagesPreview() => throw Never;
    public (int, object) ImagesPicture(string? path) => throw Never;
    public (int, object) GenerateImages(JsonElement body, List<ImageShare.Model>? shared) => throw Never;
    public (int, object) CancelImages() => throw Never;
    public (int, object) UnqueueImages(JsonElement body) => throw Never;
    public (int, object) Terminal(string? since) => throw Never;
    public (int, object) TerminalPost(string action, JsonElement body) => throw Never;
    public (int, object) Browser() => throw Never;
    public Task<(int, object)> BrowserShot() => throw Never;
    public Task<(int, object)> BrowserAct(string action, JsonElement body) => throw Never;
    public (int, object) Workers() => throw Never;
    public (int, object) AddWorker() => throw Never;
    public Task<(int, object)> Worker(string role) => throw Never;
    public Task<(int, object)> WorkerPost(string rest, JsonElement body) => throw Never;
    public Task<(int, object)> LocalModels() => throw Never;
    public (int, object) Favorite(JsonElement body) => throw Never;
    public Task<(int, object)> PrimaryModels() => throw Never;
    public (int, object) RemoteServices() => throw Never;
    public Task<(int, object)> RemoteModels(string service, string baseUrl) => throw Never;
    public Task<(int, object)> RemoteProviders(string model) => throw Never;
    public (int, object) DictateState() => throw Never;
    public Task<(int, object)> Dictate(byte[] body) => throw Never;
    public (int, object) VoiceState() => throw Never;
    public (int, object) SetVoice(JsonElement body) => throw Never;
    public Task<(int, object)> Speak(JsonElement body) => throw Never;
    public Task<(int, object)> SpeakPlan(JsonElement body) => throw Never;
    public Task<(int, object)> SystemStats() => throw Never;
    public Task<(int, object)> Unload() => throw Never;
    public Task<(int, object)> Knowledge(IReadOnlyDictionary<string, string> query) => throw Never;
    public Task<(int, object)> SetKnowledge(JsonElement body) => throw Never;
    public Task<(int, object)> Strata() => throw Never;
    public Task<(int, object)> SetStrata(JsonElement body) => throw Never;
    public Task<(int, object)> Basalt() => throw Never;
    public Task<(int, object)> SetBasalt(JsonElement body) => throw Never;

    // A temp data folder with one stored chat: the list shows it, an unsupported family answers 501, hello names this PC.
    internal static void SelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("Headless host self-test: " + what);
        }
        const string variable = "AGENT_ORCHESTRATOR_DATA";
        var (before, data) = (Environment.GetEnvironmentVariable(variable), Path.Combine(Path.GetTempPath(), $"y-lai-lab-host-test-{Guid.NewGuid():N}"));
        Environment.SetEnvironmentVariable(variable, data);
        try
        {
            var store = new ConversationStore(AppSettings.DataRoot);
            var stored = store.Create("", "chat")!;
            stored.Messages.Add(new("user", "hello there", DateTimeOffset.Now));
            store.Save(stored);
            using var ui = new UiLoop();
            var api = new WebApi(new HeadlessHost(ui, () => null), ui);
            (int, JsonElement) Call(string method, string path)
            {
                var (status, body) = api.Handle(method, path, new Dictionary<string, string>(), [], "", null).GetAwaiter().GetResult();
                return (status, JsonSerializer.SerializeToElement(body));
            }
            var (s, list) = Call("GET", "/api/conversations");
            Check(s == 200 && list.GetProperty("recents").EnumerateArray().Any(e => e.GetProperty("id").GetString() == stored.Id), "conversations: " + list);
            Check(Call("POST", "/api/images/generate").Item1 == 501, "images answer 501");
            var (h, hello) = Call("GET", "/api/hello");
            Check(h == 200 && hello.GetProperty("pc").GetString() == Environment.MachineName, "hello: " + hello);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, before);
            try { Directory.Delete(data, true); } catch (IOException) { }
        }
    }
}
