using System.Reflection;
using System.Text.Json;

namespace AgentOrchestrator;

// The host's UI thread (WPF: its Dispatcher): what reads or changes the window's state runs there.
public interface IUiDispatcher
{
    Task<T> InvokeAsync<T>(Func<T> f);
    Task InvokeAsync(Action a);
    void Post(Action a);
}

// What the phone app's API (WebApi) needs of the app it runs in, by route family (docs/superpowers/plans/linux-webapi-host-members.md).
// Hello and the conversation list are shaped by WebApi from the state below; every other family's members still answer whole
// routes, shaped by the host (MainWindow's Web* partials). Members run on the UI thread where WebApi says so (as before).
internal interface IAppHost
{
    // The route families WebApi asks: conversations, send/stop, code/projects, images, voice, settings, workers/models, skills,
    // terminal/browser, basalt/strata, memory, knowledge, search, system, unload, sync/share. A family this host lacks answers 501.
    bool Supports(string routeFamily);

    // hello (never gated: the page asks it first)
    string PcName { get; }
    string Version { get; }
    string DnsName { get; } // "" while Tailscale is not known
    string Login { get; }

    // sync/share
    Task<object> Pcs();

    // conversations
    ConversationStore.SidebarView ConversationView();
    string? RunningId { get; }
    bool ProjectsOn { get; } // Settings > Projects
    string WorkerName(string conversationId); // as the desktop names it; "" when unknown
    (int, object) Conversation(string id);
    (int, object) OpenEvents(string id);
    (int, object) PicturePreview(string id);
    (int, object) DeleteChat(string id);
    (int, object) RenameChat(string id, JsonElement body);
    (int, object) ArchiveChat(string id, JsonElement body);
    (int, object) MoveChat(string id, JsonElement body);
    (int, object) Steer(string id, JsonElement body); // Send now on a queued message: steers it into the running reply
    (int, object) File(string? path, int width);

    // send/stop (the chat's composer too)
    (int, object) Answer(JsonElement body);
    (int, object) Stop(JsonElement body);
    (int, object) Send(JsonElement body);
    (int, object) Upload(string? fileName, byte[] body);
    Task<List<ImageShare.Model>?> SharedImageModels();
    (int, object) Composer(List<ImageShare.Model>? shared);
    (int, object) SetComposer(JsonElement body, List<ImageShare.Model>? shared);

    // code/projects
    (int, object) NewProject(JsonElement body);
    (int, object) RenameProject(string id, JsonElement body);
    (int, object) DeleteProject(string id);
    (int, object) Code(string method, string rest, IReadOnlyDictionary<string, string> query, JsonElement body);
    (int, object) FsDirs(string? path);

    // skills
    Task<(int, object)> Skills();
    (int, object) Skill(string? key);
    (int, object) SetSkill(JsonElement body);
    (int, object) FavoriteSkill(JsonElement body);
    (int, object) NewSkill(JsonElement body);
    (int, object) SaveSkill(JsonElement body);

    // settings
    object Settings();
    (int, object) SetSettings(JsonElement body);
    (int, object) ResetStats();
    (int, object) Usage();

    // images
    (int, object) DeletePicture(string path);
    (int, object) Images(List<ImageShare.Model>? shared);
    (int, object) ImagesStatus();
    (int, object) ImagesPreview();
    (int, object) ImagesPicture(string? path);
    (int, object) GenerateImages(JsonElement body, List<ImageShare.Model>? shared);
    (int, object) CancelImages();
    (int, object) UnqueueImages(JsonElement body);

    // terminal/browser (a browser screenshot comes back as bytes, never a control)
    (int, object) Terminal(string? since);
    (int, object) TerminalPost(string action, JsonElement body);
    (int, object) Browser();
    Task<(int, object)> BrowserShot();
    Task<(int, object)> BrowserAct(string action, JsonElement body);

    // workers/models
    (int, object) Workers();
    (int, object) AddWorker();
    Task<(int, object)> Worker(string role);
    Task<(int, object)> WorkerPost(string rest, JsonElement body);
    Task<(int, object)> LocalModels();
    (int, object) Favorite(JsonElement body);
    Task<(int, object)> PrimaryModels();
    (int, object) RemoteServices();
    Task<(int, object)> RemoteModels(string service, string baseUrl);
    Task<(int, object)> RemoteProviders(string model);

    // voice
    (int, object) DictateState();
    Task<(int, object)> Dictate(byte[] body);
    (int, object) VoiceState();
    (int, object) SetVoice(JsonElement body);
    Task<(int, object)> Speak(JsonElement body);
    Task<(int, object)> SpeakPlan(JsonElement body);

    // system, unload, memory, knowledge, basalt/strata
    Task<(int, object)> SystemStats();
    Task<(int, object)> Unload();
    Task<(int, object)> Memory();
    Task<(int, object)> SetMemory(JsonElement body);
    Task<(int, object)> Knowledge(IReadOnlyDictionary<string, string> query);
    Task<(int, object)> SetKnowledge(JsonElement body);
    Task<(int, object)> Strata();
    Task<(int, object)> SetStrata(JsonElement body);
    Task<(int, object)> Basalt();
    Task<(int, object)> SetBasalt(JsonElement body);
}

// The phone app's API (WebServer has checked the caller): routing, request parsing and the moved families' JSON.
internal sealed class WebApi(IAppHost host, IUiDispatcher ui)
{
    public static readonly (int, object) NotFound = (404, new { error = "Not found" });
    public static readonly (int, object) Unsupported = (501, new { error = "not available on this PC yet" });

    public async Task<(int Status, object Body)> Handle(string method, string path, IReadOnlyDictionary<string, string> query, byte[] body, string contentType, string? fileName)
    {
        var (family, run) = Route(method, path, query, body, fileName);
        if (run is null)
            return NotFound;
        if (family is not null && !host.Supports(family))
            return Unsupported;
        return await run();
    }

    private (string? Family, Func<Task<(int, object)>>? Run) Route(string method, string path, IReadOnlyDictionary<string, string> query, byte[] body, string? fileName)
    {
        const string one = "/api/conversation/";
        const string project = "/api/project/";
        const string worker = "/api/worker/";
        const string conversations = "conversations", send = "send/stop", code = "code/projects", skills = "skills", settings = "settings", images = "images",
            tools = "terminal/browser", models = "workers/models", voice = "voice", strata = "basalt/strata";
        (string?, Func<Task<(int, object)>>?) none = (null, null); // no route: 404 whatever the host supports
        JsonElement B() => Body(body);
        string Id(string prefix, string suffix) => path[prefix.Length..^suffix.Length];
        return (method, path) switch
        {
            ("GET", "/api/hello") => (null, () => Task.FromResult((200, Hello()))),
            ("GET", "/api/pcs") => ("sync/share", async () => (200, await host.Pcs())),
            ("GET", "/api/conversations") => (conversations, () => ui.InvokeAsync(Conversations)),
            ("GET", one + "events") => none, // no id: the events route below would slice past it
            ("GET", _) when path.StartsWith(one) && path.EndsWith("/events") => (conversations, () => ui.InvokeAsync(() => host.OpenEvents(Id(one, "/events")))),
            ("GET", one + "picture") => none, // no id, as with events
            ("GET", _) when path.StartsWith(one) && path.EndsWith("/picture") => (conversations, () => ui.InvokeAsync(() => host.PicturePreview(Id(one, "/picture")))),
            ("POST", "/api/answer") => (send, () => ui.InvokeAsync(() => host.Answer(B()))),
            ("POST", "/api/stop") => (send, () => ui.InvokeAsync(() => host.Stop(B()))),
            ("POST", "/api/send") => (send, () => ui.InvokeAsync(() => host.Send(B()))),
            ("POST", "/api/upload") => (send, () => Task.FromResult(host.Upload(fileName, body))),
            ("POST", one + "delete") => none, // no id, as with events
            ("POST", _) when path.StartsWith(one) && path.EndsWith("/delete") => (conversations, () => ui.InvokeAsync(() => host.DeleteChat(Id(one, "/delete")))),
            ("POST", one + "rename" or one + "archive" or one + "move" or one + "steer") => none, // no id, as with delete
            ("POST", _) when path.StartsWith(one) && path.EndsWith("/steer") => (send, () => ui.InvokeAsync(() => host.Steer(Id(one, "/steer"), B()))),
            ("POST", _) when path.StartsWith(one) && path.EndsWith("/rename") => (conversations, () => ui.InvokeAsync(() => host.RenameChat(Id(one, "/rename"), B()))),
            ("POST", _) when path.StartsWith(one) && path.EndsWith("/archive") => (conversations, () => ui.InvokeAsync(() => host.ArchiveChat(Id(one, "/archive"), B()))),
            ("POST", _) when path.StartsWith(one) && path.EndsWith("/move") => (conversations, () => ui.InvokeAsync(() => host.MoveChat(Id(one, "/move"), B()))),
            ("POST", "/api/projects") => (code, () => ui.InvokeAsync(() => host.NewProject(B()))),
            ("POST", project + "rename" or project + "delete") => none, // no id
            ("POST", _) when path.StartsWith(project) && path.EndsWith("/rename") => (code, () => ui.InvokeAsync(() => host.RenameProject(Id(project, "/rename"), B()))),
            ("POST", _) when path.StartsWith(project) && path.EndsWith("/delete") => (code, () => ui.InvokeAsync(() => host.DeleteProject(Id(project, "/delete")))),
            ("GET", "/api/skills") => (skills, () => ui.InvokeAsync(host.Skills).Unwrap()),
            ("GET", "/api/skill") => (skills, () => ui.InvokeAsync(() => host.Skill(query.GetValueOrDefault("key")))),
            ("POST", "/api/skills/set") => (skills, () => ui.InvokeAsync(() => host.SetSkill(B()))),
            ("POST", "/api/skills/favorite") => (skills, () => ui.InvokeAsync(() => host.FavoriteSkill(B()))),
            ("POST", "/api/skills/new") => (skills, () => ui.InvokeAsync(() => host.NewSkill(B()))),
            ("POST", "/api/skills/save") => (skills, () => ui.InvokeAsync(() => host.SaveSkill(B()))),
            ("GET", "/api/usage") => (settings, () => ui.InvokeAsync(host.Usage)),
            ("POST", "/api/picture/delete") => (images, () => ui.InvokeAsync(() => host.DeletePicture(Field(B(), "path")))),
            ("GET", "/api/composer") => (send, () => ui.InvokeAsync(async () => host.Composer(await host.SharedImageModels())).Unwrap()),
            ("POST", "/api/composer") => (send, () => ui.InvokeAsync(async () => host.SetComposer(B(), await host.SharedImageModels())).Unwrap()),
            ("GET", "/api/images") => (images, () => ui.InvokeAsync(async () => host.Images(await host.SharedImageModels())).Unwrap()),
            ("GET", "/api/images/status") => (images, () => ui.InvokeAsync(host.ImagesStatus)),
            ("GET", "/api/images/preview") => (images, () => ui.InvokeAsync(host.ImagesPreview)),
            ("GET", "/api/images/picture") => (images, () => Task.FromResult(host.ImagesPicture(query.GetValueOrDefault("path")))),
            ("POST", "/api/images/generate") => (images, () => ui.InvokeAsync(async () => host.GenerateImages(B(), await host.SharedImageModels())).Unwrap()),
            ("POST", "/api/images/cancel") => (images, () => ui.InvokeAsync(host.CancelImages)),
            ("POST", "/api/images/unqueue") => (images, () => ui.InvokeAsync(() => host.UnqueueImages(B()))),
            ("GET", _) when path.StartsWith(one) => (conversations, () => ui.InvokeAsync(() => host.Conversation(path[one.Length..]))),
            ("GET", "/api/file") => (conversations, () => Task.FromResult(host.File(query.GetValueOrDefault("path"), int.TryParse(query.GetValueOrDefault("w"), out var w) ? w : 0))),
            ("GET", "/api/settings") => (settings, async () => (200, await ui.InvokeAsync(host.Settings))),
            ("POST", "/api/settings") => (settings, () => ui.InvokeAsync(() => host.SetSettings(B()))),
            ("POST", "/api/settings/reset-stats") => (settings, () => ui.InvokeAsync(host.ResetStats)),
            ("GET", "/api/fs/dirs") => (code, () => Task.FromResult(host.FsDirs(query.GetValueOrDefault("path")))),
            ("GET", "/api/terminal") => (tools, () => ui.InvokeAsync(() => host.Terminal(query.GetValueOrDefault("since")))),
            ("POST", "/api/terminal/input" or "/api/terminal/new") => (tools, () => ui.InvokeAsync(() => host.TerminalPost(path["/api/terminal/".Length..], B()))),
            ("GET", "/api/browser") => (tools, () => ui.InvokeAsync(host.Browser)),
            ("GET", "/api/browser/shot") => (tools, () => ui.InvokeAsync(host.BrowserShot).Unwrap()),
            ("POST", _) when path.StartsWith("/api/browser/") => (tools, () => ui.InvokeAsync(() => host.BrowserAct(path["/api/browser/".Length..], B())).Unwrap()),
            _ when path.StartsWith("/api/code/") => (code, () => ui.InvokeAsync(() => host.Code(method, path["/api/code/".Length..], query, B()))),
            ("GET", "/api/workers") => (models, () => ui.InvokeAsync(host.Workers)),
            ("POST", "/api/workers/add") => (models, () => ui.InvokeAsync(host.AddWorker)),
            ("GET", _) when path.StartsWith(worker) => (models, () => host.Worker(path[worker.Length..])),
            ("POST", _) when path.StartsWith(worker) => (models, () => host.WorkerPost(path[worker.Length..], B())),
            ("GET", "/api/models/local") => (models, host.LocalModels),
            ("POST", "/api/favorites") => (models, () => ui.InvokeAsync(() => host.Favorite(B()))),
            ("GET", "/api/primary/models") => (models, host.PrimaryModels),
            ("GET", "/api/dictate") => (voice, () => Task.FromResult(host.DictateState())),
            ("POST", "/api/dictate") => (voice, () => host.Dictate(body)),
            ("GET", "/api/system") => ("system", host.SystemStats),
            ("POST", "/api/unload") => ("unload", () => ui.InvokeAsync(host.Unload).Unwrap()),
            ("GET", "/api/memory") => ("memory", () => ui.InvokeAsync(host.Memory).Unwrap()),
            ("POST", "/api/memory") => ("memory", () => ui.InvokeAsync(() => host.SetMemory(B())).Unwrap()),
            ("GET", "/api/knowledge") => ("knowledge", () => ui.InvokeAsync(() => host.Knowledge(query)).Unwrap()),
            ("POST", "/api/knowledge") => ("knowledge", () => ui.InvokeAsync(() => host.SetKnowledge(B())).Unwrap()),
            ("GET", "/api/strata") => (strata, () => ui.InvokeAsync(host.Strata).Unwrap()),
            ("POST", "/api/strata") => (strata, () => ui.InvokeAsync(() => host.SetStrata(B())).Unwrap()),
            ("GET", "/api/basalt") => (strata, () => ui.InvokeAsync(host.Basalt).Unwrap()),
            ("POST", "/api/basalt") => (strata, () => ui.InvokeAsync(() => host.SetBasalt(B())).Unwrap()),
            ("GET", "/api/voice") => (voice, () => ui.InvokeAsync(host.VoiceState)),
            ("POST", "/api/voice") => (voice, () => ui.InvokeAsync(() => host.SetVoice(B()))),
            ("POST", "/api/speak") => (voice, () => host.Speak(B())),
            ("POST", "/api/speak/plan") => (voice, () => host.SpeakPlan(B())),
            ("GET", "/api/remote/services") => (models, () => ui.InvokeAsync(host.RemoteServices)),
            ("GET", "/api/remote/models") => (models, () => host.RemoteModels(query.GetValueOrDefault("service") ?? "", query.GetValueOrDefault("baseUrl") ?? "")),
            ("GET", "/api/remote/providers") => (models, () => host.RemoteProviders(query.GetValueOrDefault("model") ?? "")),
            _ => none,
        };
    }

    public static JsonElement Body(byte[] body)
    {
        try { return JsonDocument.Parse(body).RootElement.Clone(); }
        catch (JsonException) { return default; }
    }

    public static string Field(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    public static string Kind(string kind) => kind == "chat" ? "chat" : "code";

    private object Hello() => new { pc = host.PcName, dnsName = host.DnsName, user = host.Login, version = host.Version, shell = WebServer.Shell };

    // On the UI thread.
    public (int, object) Conversations()
    {
        var (view, running, projects) = (host.ConversationView(), host.RunningId, host.ProjectsOn);
        var item = (ConversationStore.Entry e) => new { id = e.Id, title = e.Title, kind = Kind(e.Kind), updated = e.Updated, busy = e.Id == running, folder = e.Folder,
            worker = host.WorkerName(e.Id), project = e.Project };
        List<object> Items(IEnumerable<ConversationStore.Entry> entries, bool inProjects) => entries.Where(e => e.Project == inProjects).Select(item).ToList<object>();
        // projects (the API's name for the sidebar's groups) and recents hold regular chats only; project conversations are in
        // projectChats while Settings has Projects on, archived ones in archived (flagged); with it off they are left out
        return (200, new
        {
            projects = view.Groups.Select(g => new { id = g.Id, name = g.Name, kind = g.Kind, items = Items(g.Items, false) }).ToList(),
            recents = Items(view.Ungrouped, false),
            projectChats = projects ? Items(view.Groups.SelectMany(g => g.Items).Concat(view.Ungrouped), true) : [],
            archived = view.Archived.Where(e => projects || !e.Project).Select(item).ToList(),
        });
    }

    // A fake host (DispatchProxy: only the members a check reaches answer; any other throws) on an inline dispatcher.
    internal static void SelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException($"Web API self-test: {what}");
        }
        var api = new WebApi(FakeHost.Create(), new InlineUi());
        (int, JsonElement) Get(string path)
        {
            var (status, body) = api.Handle("GET", path, new Dictionary<string, string>(), [], "", null).GetAwaiter().GetResult();
            return (status, JsonSerializer.SerializeToElement(body));
        }
        var (s, hello) = Get("/api/hello");
        Check(s == 200 && hello.GetProperty("pc").GetString() == "FAKE-PC" && hello.GetProperty("version").GetString() == "9.8.7", "hello: " + hello);
        var (c, list) = Get("/api/conversations");
        Check(c == 200 && string.Join(",", list.GetProperty("recents").EnumerateArray().Select(e => e.GetProperty("id").GetString() + ":" + e.GetProperty("worker").GetString()))
            == "first:Lead,second:Coder", "conversations: " + list);
        Check(Get("/api/x").Item1 == 404 && Get("/api/conversation/events").Item1 == 404, "an unknown route");
        Check(api.Handle("POST", "/api/conversation/steer", new Dictionary<string, string>(), [], "", null).GetAwaiter().GetResult().Status == 404, "steer without an id: 404");
        var (v, voice) = Get("/api/voice"); // the fake supports every family but voice
        Check(v == 501 && voice.GetProperty("error").GetString() == "not available on this PC yet", $"an unsupported family: {v} {voice}");
    }

    private sealed class InlineUi : IUiDispatcher
    {
        public Task<T> InvokeAsync<T>(Func<T> f) => Task.FromResult(f());
        public Task InvokeAsync(Action a) { a(); return Task.CompletedTask; }
        public void Post(Action a) => a();
    }

    public class FakeHost : DispatchProxy
    {
        internal static IAppHost Create() => Create<IAppHost, FakeHost>();

        protected override object? Invoke(MethodInfo? m, object?[]? args) => m!.Name switch
        {
            nameof(IAppHost.Supports) => (string)args![0]! != "voice",
            "get_" + nameof(IAppHost.PcName) => "FAKE-PC",
            "get_" + nameof(IAppHost.Version) => "9.8.7",
            "get_" + nameof(IAppHost.DnsName) or "get_" + nameof(IAppHost.Login) => "",
            "get_" + nameof(IAppHost.RunningId) => null,
            "get_" + nameof(IAppHost.ProjectsOn) => false,
            nameof(IAppHost.ConversationView) => new ConversationStore.SidebarView([],
                [new("first", "First", "", DateTime.Now, "chat"), new("second", "Second", "", DateTime.Now, "code")], [], false),
            nameof(IAppHost.WorkerName) => (string)args![0]! == "first" ? "Lead" : "Coder",
            _ => throw new NotSupportedException("the fake host has no " + m.Name),
        };
    }
}
