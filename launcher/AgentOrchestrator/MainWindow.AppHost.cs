using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace AgentOrchestrator;

// This window as the phone app's host (Core's WebApi, IAppHost): state for the families WebApi shapes itself, the Web* partials'
// handlers for the rest. Every family is supported here.
public partial class MainWindow : IAppHost
{
    private sealed class WpfUi(Dispatcher dispatcher) : IUiDispatcher
    {
        public Task<T> InvokeAsync<T>(Func<T> f) => dispatcher.InvokeAsync(f).Task;
        public Task InvokeAsync(Action a) => dispatcher.InvokeAsync(a).Task;
        public void Post(Action a) => dispatcher.BeginInvoke(a);
    }

    private global::AgentOrchestrator.WebApi? _webApiRoutes;
    private global::AgentOrchestrator.WebApi WebApiRoutes => _webApiRoutes ??= new(this, new WpfUi(Dispatcher));

    bool IAppHost.Supports(string routeFamily) => true;

    string IAppHost.PcName => Environment.MachineName;
    string IAppHost.Version => typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";
    string IAppHost.DnsName => _webTailnet?.DnsName ?? "";
    string IAppHost.Login => _webTailnet?.Login ?? "";

    Task<object> IAppHost.Pcs() => WebPcs();

    ConversationStore.SidebarView IAppHost.ConversationView() => _store.View();
    string? IAppHost.RunningId => RunningId;
    bool IAppHost.ProjectsOn => _settings.Projects;
    string IAppHost.WorkerName(string conversationId) => WebWorker(_store.Get(conversationId));
    (int, object) IAppHost.Conversation(string id) => WebConversation(id);
    (int, object) IAppHost.OpenEvents(string id) => WebEventsOpen(id);
    (int, object) IAppHost.PicturePreview(string id) => WebPicturePreview(id);
    (int, object) IAppHost.DeleteChat(string id) => WebDeleteChat(id);
    (int, object) IAppHost.RenameChat(string id, JsonElement body) => WebRenameChat(id, body);
    (int, object) IAppHost.ArchiveChat(string id, JsonElement body) => WebArchiveChat(id, body);
    (int, object) IAppHost.MoveChat(string id, JsonElement body) => WebMoveChat(id, body);
    (int, object) IAppHost.Steer(string id, JsonElement body) => WebSteer(id, body);
    (int, object) IAppHost.File(string? path, int width) => WebFile(path, width);

    (int, object) IAppHost.Answer(JsonElement body) => RemoteAct("POST", "/api/answer", body);
    (int, object) IAppHost.Stop(JsonElement body) => WebDialog(WebPromptOpen() ? DialogOpen : RemoteAct("POST", "/api/stop", body));
    (int, object) IAppHost.Send(JsonElement body) => WebDialog(WebPromptOpen() ? DialogOpen : WebSend(body));
    (int, object) IAppHost.Upload(string? fileName, byte[] body) => WebUpload(fileName, body);
    Task<List<ImageShare.Model>?> IAppHost.SharedImageModels() => WebSharedImageModels();
    (int, object) IAppHost.Composer(List<ImageShare.Model>? shared) => WebComposer(shared);
    (int, object) IAppHost.SetComposer(JsonElement body, List<ImageShare.Model>? shared) => WebComposerSet(body, shared);

    (int, object) IAppHost.NewProject(JsonElement body) => WebNewProject(body);
    (int, object) IAppHost.RenameProject(string id, JsonElement body) => WebRenameProject(id, body);
    (int, object) IAppHost.DeleteProject(string id) => WebDeleteProject(id);
    (int, object) IAppHost.Code(string method, string rest, IReadOnlyDictionary<string, string> query, JsonElement body) => WebCode(method, rest, query, body);
    (int, object) IAppHost.FsDirs(string? path) => WebFsDirs(path);

    Task<(int, object)> IAppHost.Skills() => WebSkillsAsync();
    (int, object) IAppHost.Skill(string? key) => WebSkill(key);
    (int, object) IAppHost.SetSkill(JsonElement body) => WebSetSkill(body);
    (int, object) IAppHost.FavoriteSkill(JsonElement body) => WebFavoriteSkill(body);
    (int, object) IAppHost.NewSkill(JsonElement body) => WebNewSkill(body);
    (int, object) IAppHost.SaveSkill(JsonElement body) => WebSaveSkill(body);

    object IAppHost.Settings() => WebSettings();
    (int, object) IAppHost.SetSettings(JsonElement body) => WebSettingsSet(body);
    (int, object) IAppHost.ResetStats() => WebResetStats();
    (int, object) IAppHost.Usage() => WebUsage();

    // a picture of images\ only; refused while the PC holds it open
    (int, object) IAppHost.DeletePicture(string path)
    {
        if (WebPicturePath(path, ["images"]) is not { } picture || !File.Exists(picture))
            return WebNotFound;
        ShredPictures([picture]);
        return File.Exists(picture) ? (409, new { error = "Couldn't delete it (in use on the PC?)" }) : (200, new { ok = true });
    }
    (int, object) IAppHost.Images(List<ImageShare.Model>? shared) => WebImages(shared);
    (int, object) IAppHost.ImagesStatus() => WebImagesStatus();
    (int, object) IAppHost.ImagesPreview() => WebImagesPreview();
    (int, object) IAppHost.ImagesPicture(string? path) => WebImagesPicture(path);
    (int, object) IAppHost.GenerateImages(JsonElement body, List<ImageShare.Model>? shared) => WebImagesGenerate(body, shared);
    (int, object) IAppHost.CancelImages() => WebImagesCancel();
    (int, object) IAppHost.UnqueueImages(JsonElement body) => WebImagesUnqueue(body);

    (int, object) IAppHost.Terminal(string? since) => WebTerminal(since);
    (int, object) IAppHost.TerminalPost(string action, JsonElement body) => WebTerminalPost(action, body);
    (int, object) IAppHost.Browser() => WebBrowser();
    Task<(int, object)> IAppHost.BrowserShot() => WebBrowserShot();
    Task<(int, object)> IAppHost.BrowserAct(string action, JsonElement body) => WebBrowserAct(action, body);

    (int, object) IAppHost.Workers() => WebWorkers();
    (int, object) IAppHost.AddWorker() => WebAddWorker();
    Task<(int, object)> IAppHost.Worker(string role) => WebWorker(role);
    Task<(int, object)> IAppHost.WorkerPost(string rest, JsonElement body) => WebWorkerPost(rest, body);
    Task<(int, object)> IAppHost.LocalModels() => WebLocalModels();
    (int, object) IAppHost.Favorite(JsonElement body) => WebFavorite(body);
    Task<(int, object)> IAppHost.PrimaryModels() => WebPrimaryModels();
    (int, object) IAppHost.RemoteServices() => WebRemoteServices();
    Task<(int, object)> IAppHost.RemoteModels(string service, string baseUrl) => WebRemoteModels(service, baseUrl);
    Task<(int, object)> IAppHost.RemoteProviders(string model) => WebRemoteProviders(model);

    (int, object) IAppHost.DictateState() => WebDictateState();
    Task<(int, object)> IAppHost.Dictate(byte[] body) => WebDictate(body);
    (int, object) IAppHost.VoiceState() => WebVoiceState();
    (int, object) IAppHost.SetVoice(JsonElement body) => WebVoiceSet(body);
    Task<(int, object)> IAppHost.Speak(JsonElement body) => WebSpeak(body);
    Task<(int, object)> IAppHost.SpeakPlan(JsonElement body) => WebSpeakPlan(body);

    Task<(int, object)> IAppHost.SystemStats() => WebSystem();
    Task<(int, object)> IAppHost.Unload() => WebUnload();
    Task<(int, object)> IAppHost.Memory() => WebMemory();
    Task<(int, object)> IAppHost.SetMemory(JsonElement body) => WebMemorySet(body);
    Task<(int, object)> IAppHost.Knowledge(IReadOnlyDictionary<string, string> query) => WebKnowledge(query);
    Task<(int, object)> IAppHost.SetKnowledge(JsonElement body) => WebKnowledgeSet(body);
    Task<(int, object)> IAppHost.Strata() => WebStrata();
    Task<(int, object)> IAppHost.SetStrata(JsonElement body) => WebStrataSet(body);
    Task<(int, object)> IAppHost.Basalt() => WebBasalt();
    Task<(int, object)> IAppHost.SetBasalt(JsonElement body) => WebBasaltSet(body);
}
