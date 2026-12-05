using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Stats = AgentOrchestrator.SystemStats;

namespace AgentOrchestrator;

// The phone app's host without a window (Program.cs): hello, the conversation list, reading and deleting one, send/stop of a
// Chat turn, the other PCs, Settings (desktop-only ones kept as sent, applied by nothing here), the model lists. Every other family answers 501 (WebApi.Unsupported), which the phone app shows as not available on this PC.
// Members run on UiLoop's one thread, so the state below needs no lock; the engine's reader posts back onto it.
internal sealed class HeadlessHost(IUiDispatcher ui, Func<Tailscale.State?> tailnet) : IAppHost
{
    private static readonly string[] Families = ["conversations", "send/stop", "settings", "workers/models", "sync/share", "system"];
    private readonly ConversationStore _store = Loaded(new(AppSettings.DataRoot));
    private static ConversationStore Loaded(ConversationStore store) { store.Load(); return store; }
    private readonly AppSettings _settings = Shared(AppSettings.Load());
    private static AppSettings Shared(AppSettings s) { RemoteCatalog.ShareHost = s.ShareHost; return s; } // the Primary PC service, as the window sets it
    private readonly UsageStats _stats = UsageStats.Load();
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan }; // RemoteCatalog caps each request at 15 s
    private static readonly HttpClient ProbeHttp = new() { Timeout = TimeSpan.FromSeconds(3) };
    private readonly WebEvents _events = new();
    private Process? _run; // the running turn's engine
    private string _replyText = "";
    private volatile bool _stopped; // Stop was asked for the run in flight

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
        var hello = JsonSerializer.Serialize(new { e = "hello", busy, queued = 0, queue = Array.Empty<object>(), prompt = (object?)null, reply = busy ? new { text = _replyText, status = "" } : null, picture = (object?)null, events = (object?)null });
        return (200, new WebServer.EventStream(hello, _events.Subscribe(id, life.Token), life));
    }

    public (int, object) DeleteChat(string id) =>
        _store.Get(id) is null ? NoSuch : id == RunningId ? (409, new { error = "Stop its reply or run first" }) : (200, new { ok = _store.Delete(id) });

    // ponytail: a second copy of the desktop's Chat turn (MainWindow.Chat.cs RunTurn/FinishChatTurn is woven into its WPF views):
    // one engine run per send, no queue, attachments, summary, suggestion or custom-worker sync. Move RunTurn's UI-free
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
        if (WorkflowRoot() is not { } root)
            return (500, new { error = "The engine folder (engine/orchestrator.py) was not found beside this host." });
        var c = id.Length == 0 ? _store.Create("", "chat") : _store.Get(id);
        if (c is null)
            return (404, new { error = "No such conversation" });
        if (id.Length == 0)
            c.Worker = ChatTarget();
        var title = c.Messages.Count == 0;
        var run = "";
        var request = "";
        // The message is stored only once the engine has started: a failed start leaves the conversation as it was, so the phone's
        // retry (it keeps the text in its box) stores it once. The desktop stores it first and shows the failure as the reply.
        var msg = new LauncherLogic.ChatMessage("user", text, DateTimeOffset.Now);
        try
        {
            run = RunFolderOf(c.Id);
            request = Path.Combine(run, "request.json");
            var folder = LauncherLogic.PrepareChatFolder("", root, _settings.Workers, out _, keep: Path.Combine(run, "chat")).Path;
            System.IO.File.WriteAllText(request, LauncherLogic.BuildChatRequest(c.Worker, [.. c.Messages, msg], ChatExtras(root, text), title: title, effort: EffortFor(c.Worker)));
            var info = LauncherLogic.BuildChatStartInfo(LauncherLogic.FindPython(), root, folder, request);
            LauncherLogic.ApplyRuntimeEnv(info, LauncherLogic.LlamaServerPath, _settings.ModelsFolder); // llama-server and the models folder, as the desktop does
            ApplyEngineEnv(info);
            _run = StartEngine(info);
        }
        catch (Exception x)
        {
            // Any failure before the engine runs (a corrupt worker-config.json throws JsonException): c was never touched, so only
            // the files this send made go. Best effort: a cleanup failure must not hide the start failure.
            if (request.Length > 0)
                try { System.IO.File.Delete(request); } catch (Exception) { }
            if (id.Length == 0)
            {
                try { _store.Delete(c.Id); } catch (Exception) { } // the conversation this send created, and its run folder (request, chat/config.json)
                if (run.Length > 0)
                    try { Directory.Delete(run, true); } catch (Exception) { }
            }
            return (500, new { error = x.Message });
        }
        c.Messages.Add(msg);
        // The engine is running: a failed save must not orphan it. The message stays in memory and Pump's final save writes it again.
        try { (SaveOnSend ?? _store.Save)(c); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"chat {c.Id}: not saved: {x.Message}"); }
        (RunningId, _replyText, _stopped) = (c.Id, "", false);
        _events.Publish(c.Id, State(true));
        _ = Task.Run(() => Pump(_run, c.Id, request));
        return (200, new { id = c.Id, queued = false });
    }

    // The composer's choices as a chat run carries them (MainWindow.CurrentExtras for Chat; the computer-use and image options are the desktop's).
    // As MainWindow.CurrentExtras(message:) sends them: every skill that is on, plus any the message names as "/name" or "$name".
    private LauncherLogic.Extras ChatExtras(string root, string message) =>
        new(_settings.UseSearch, _settings.UseTools, ListedSkills(root).Where(k => HasSkill(k) || InvokesSkill(message, Path.GetFileName(k.Folder))).Select(k => k.Folder).ToList(), Vision: _settings.UseVision, Emoji: _settings.Emoji,
            Research: _settings.UseResearch);

    // MainWindow.InvokesSkill: a skill the message names as "/name" or "$name" (word-bounded, any case).
    private static bool InvokesSkill(string? message, string name) =>
        message is { Length: > 0 } && System.Text.RegularExpressions.Regex.IsMatch(message, $@"(?<![\w-])[/$]{System.Text.RegularExpressions.Regex.Escape(name)}(?![\w-])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private List<LauncherLogic.Skill> ListedSkills(string? root) => LauncherLogic.ListSkills(AppSettings.SkillsRoot, root is null ? null : Path.Combine(root, "skills"));

    // The user's skills are on when listed in Skills; the bundled ones unless listed in SkillsOff (MainWindow.HasSkill).
    private bool HasSkill(LauncherLogic.Skill skill) => skill.BuiltIn
        ? !_settings.SkillsOff.Contains(Path.GetFileName(skill.Folder), StringComparer.OrdinalIgnoreCase)
        : _settings.Skills.Contains(Path.GetFileName(skill.Folder), StringComparer.OrdinalIgnoreCase);

    private static readonly string[] AnyEfforts = ["off", "low", "medium", "high", "xhigh", "max"]; // a remote API, or a template that could not be read

    // The roles the chat may be sent to: the Lead and the workflow's added workers (MainWindow.ListedWorkers).
    // The worker a chat is sent to: the chosen one while it is listed, else the Lead (MainWindow.TalkTarget).
    private string ChatTarget() => ListedRoles().Contains(_settings.ChatWorker) ? _settings.ChatWorker : "planner";

    private List<string> ListedRoles() => ["planner", .. _settings.AddedRoles.Where(r => LauncherLogic.BuiltInRoles.Contains(r) && r != "planner")];

    // The effort levels a worker's model takes (MainWindow.EffortInfo): a remote API any, a thinking model its chat template's, else none.
    private string[] EffortLevels(string role)
    {
        JsonObject? entry = null;
        try { entry = ReadWorkerConfig()?.Config["roles"]?[role is "implementer" or "reviewer" && !_settings.AddedRoles.Contains(role) ? "planner" : role] as JsonObject; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        if (LauncherLogic.IsRemote(entry))
            return AnyEfforts;
        var (load, folder) = (entry?["auto_load"] as JsonObject, _settings.ModelsFolder ?? "");
        if (!LauncherLogic.IsThinkingModel(entry?["model"]?.ToString() ?? load?["model_path"]?.ToString() ?? entry?["display_name"]?.ToString() ?? "", load, folder))
            return [];
        var template = LauncherLogic.ReadGgufChatTemplate(LauncherLogic.ResolveGguf(load, folder, LauncherLogic.HubCache()));
        return LauncherLogic.EffortLevels(template) is { Length: > 0 } own ? own : AnyEfforts;
    }

    // The effort a request carries: the chosen one when the worker's model takes it, else "" (the model's default).
    private string EffortFor(string role) => _settings.ChatEffort is { Length: > 0 } chosen && EffortLevels(role).Contains(chosen) ? chosen : "";

    // The rest of the desktop's ApplyRuntime for a chat run (MainWindow.Runtime.cs; ApplyPiEnv is Code-only): the edited prompts,
    // the Ponytail level (removed when off) and the several-models mode.
    private void ApplyEngineEnv(ProcessStartInfo info)
    {
        info.Environment["AGENT_ORCHESTRATOR_PROMPTS"] = Path.Combine(AppSettings.DataRoot, "prompts");
        if (_settings.Ponytail is "lite" or "full" or "ultra")
            info.Environment["AGENT_ORCHESTRATOR_PONYTAIL"] = _settings.Ponytail;
        else
            info.Environment.Remove("AGENT_ORCHESTRATOR_PONYTAIL");
        info.Environment["AGENT_ORCHESTRATOR_MULTI_MODEL"] = _settings.MultiModel;
    }

    // Starts the engine; a seam for the self-test.
    internal Func<ProcessStartInfo, Process> StartEngine { get; init; } = info => Process.Start(info)!;

    // Where a conversation's run files go, and how Send saves the conversation once the engine runs; seams for the self-test.
    internal Func<string, string> RunFolderOf { get; init; } = RunFolder;
    internal Func<ConversationStore.Conversation, bool>? SaveOnSend { get; init; }

    // A conversation's run files (request.json, the kept chat folder): <data>/host-runs/<id>, only this user's (0700) off Windows.
    internal static string RunFolder(string id)
    {
        var root = Path.Combine(AppSettings.DataRoot, "host-runs");
        var folder = Directory.CreateDirectory(Path.Combine(root, id)).FullName;
        if (!OperatingSystem.IsWindows())
            foreach (var d in new[] { root, folder })
                System.IO.File.SetUnixFileMode(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return folder;
    }

    // The engine's lines (off the UI thread): its events go to the phone as they come; at the end the reply is saved on the UI thread.
    // Whatever happens here, the run ends (RunningId is cleared); a failure is saved as the reply's note and the phone told (saved).
    private async Task Pump(Process process, string id, string request)
    {
        string? reply = null, title = null;
        var failed = "";
        var answering = true; // the desktop's stage: only text in the "answer" (or "lead") stage is the answer; thinking and other stages (delegate, ...) are not kept. Every engine path sends chat_stage before its first delta, so the initial value only covers a stage-less stream.
        try
        {
            var stderr = process.StandardError.ReadToEndAsync();
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (LauncherLogic.TryParseEvent(line) is not { } ev)
                    continue;
                var json = line[LauncherLogic.EventPrefix.Length..];
                _events.Publish(id, json);
                var (kind, text) = (Str(ev, "e"), Str(ev, "text"));
                var deltaKind = kind == "delta" ? Str(ev, "kind") : "";
                if (kind == "chat_stage")
                    answering = Str(ev, "stage") is "answer" or "lead";
                if (deltaKind == "text")
                {
                    if (answering)
                        ui.Post(() => _replyText += text);
                }
                else if (kind == "delta" || kind == "chat_stage") // thinking, a tool call or a new stage ends an answer chunk (the desktop's DetachAnswer)
                    ui.Post(() => { if (_replyText.Length > 0 && !_replyText.EndsWith("\n\n")) _replyText += "\n\n"; });
                else if (kind is "chat_reply")
                    reply = text;
                else if (kind == "chat_title")
                    title = text;
            }
            await process.WaitForExitAsync();
            failed = process.ExitCode != 0 && reply is null ? (await stderr).Trim() : "";
            if (failed.Length == 0 && process.ExitCode != 0 && reply is null)
                failed = $"The chat failed (exit code {process.ExitCode}).";
        }
        catch (Exception x)
        {
            Console.Error.WriteLine($"chat {id}: the engine run failed: {x}");
            failed = x.Message;
        }
        finally
        {
            try { System.IO.File.Delete(request); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            ui.Post(() =>
            {
                try
                {
                    if (_store.Get(id) is { } c)
                    {
                        // As the desktop's FinishChatTurn: the final reply wins; a stopped or failed turn keeps what of the answer arrived, with a note.
                        var kept = _replyText.Trim();
                        if (reply is not null)
                            c.Messages.Add(new("assistant", reply, DateTimeOffset.Now));
                        else if (_stopped || failed.Length > 0)
                        {
                            var note = _stopped ? "(Stopped before the reply finished.)" : $"(The reply failed: {failed.Split('\n')[^1]})";
                            c.Messages.Add(new("assistant", kept.Length > 0 ? $"{kept}\n\n{note}" : note, DateTimeOffset.Now));
                        }
                        else if (kept.Length > 0)
                            c.Messages.Add(new("assistant", kept, DateTimeOffset.Now));
                        if (title is { Length: > 0 } && c.Title is null)
                            c.Title = title;
                        _store.Save(c);
                    }
                }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"chat {id}: not saved: {x.Message}"); }
                finally
                {
                    (RunningId, _run, _replyText) = (null, null, "");
                    process.Dispose();
                    _events.Publish(id, State(false)); // the phone's Stop button follows this (chat.js applyEvent: state)
                    _events.Publish(id, """{"e":"saved"}""");
                }
            });
        }
    }

    // The desktop's WebState shape (MainWindow.WebApp.cs); nothing queues here and the status line is not kept.
    private static string State(bool busy) => JsonSerializer.Serialize(new { e = "state", busy, queued = 0, prompt = (object?)null, status = "", queue = Array.Empty<object>() });

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    public (int, object) Stop(JsonElement body)
    {
        if (RunningId is null || WebApi.Field(body, "id") != RunningId)
            return (409, new { error = "Nothing is running there." });
        StopRun();
        return (200, new { ok = true });
    }

    // What was said so far is kept (Pump saves it when the engine has exited).
    // keepModels: the phone's Stop keeps a llama-server the engine started loaded, as the desktop's Stop does; host shutdown
    // (false) kills the whole tree, as the desktop's OnClosing does before it stops the recorded servers.
    internal void StopRun(bool keepModels = true)
    {
        _stopped = true;
        try
        {
            if (_run is { } engine)
            {
                if (keepModels) LauncherLogic.KillTreeExceptLlama(engine);
                else engine.Kill(true);
            }
        }
        catch (InvalidOperationException) { }
    }

    public (int, object) Answer(JsonElement body) => (409, new { error = "That request was already answered." });

    private static readonly (int, object) NoSuch = (404, new { error = "No such conversation" });
    private static readonly (int, object) No = WebApi.Unsupported;

    // Supported families' members this host does not have yet: 501 like an unsupported family.
    public (int, object) PicturePreview(string id) => No;
    public (int, object) RenameChat(string id, JsonElement body) => No;
    public (int, object) ArchiveChat(string id, JsonElement body) => No;
    public (int, object) MoveChat(string id, JsonElement body) => No;
    public (int, object) Steer(string id, JsonElement body) => No; // nothing queues here (queued is always 0)
    public (int, object) File(string? path, int width) => WebApi.NotFound;
    public (int, object) Upload(string? fileName, byte[] body) => No;
    public Task<List<ImageShare.Model>?> SharedImageModels() => Task.FromResult<List<ImageShare.Model>?>(null);
    // ---- composer (MainWindow.WebComposer / WebComposerSet): the toggles, effort, worker, skills and Show Favorites. Image generation is
    // the desktop's: imageGen reads as an empty, disabled one (no models, no size) and a set that names it is 501. On the UI thread.
    public (int, object) Composer(List<ImageShare.Model>? shared)
    {
        var worker = ChatTarget();
        return (200, new
        {
            search = _settings.UseSearch, research = _settings.UseResearch, tools = _settings.UseTools, vision = _settings.UseVision,
            effort = EffortFor(worker), efforts = EffortLevels(worker), worker,
            workers = ListedRoles().Select(r => new { role = r, name = r == "planner" ? "Lead" : RoleTitle(r) }).ToList(),
            skills = ListedSkills(WorkflowRoot()).Select(k => new
            {
                name = System.IO.Path.GetFileName(k.Folder), on = HasSkill(k), description = k.Description,
                favorite = _settings.FavoriteSkills.Contains(k.Name, StringComparer.OrdinalIgnoreCase),
            }).ToList(),
            favoritesOnly = _settings.SlashFavoritesOnly,
            imageGen = new
            {
                model = "", name = "", models = Array.Empty<object>(), aspect = "", aspects = Array.Empty<object>(), width = 0, height = 0, unlocked = false,
                size = "", steps = 0, autoAspect = false, autoShortSide = 0, resolutions = Array.Empty<object>(),
            },
        });
    }

    public (int, object) SetComposer(JsonElement body, List<ImageShare.Model>? shared)
    {
        if (body.ValueKind != JsonValueKind.Object)
            return (400, new { error = "Expected a JSON object" });
        if (body.TryGetProperty("imageGen", out _))
            return No;
        bool? Flag(string name) => body.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
        string? Text(string name) => body.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var (worker, effort) = (Text("worker"), Text("effort"));
        var all = ListedSkills(WorkflowRoot());
        var toggles = body.TryGetProperty("skills", out var s) && s.ValueKind == JsonValueKind.Array
            ? s.EnumerateArray().Select(t => (Skill: all.FirstOrDefault(k => System.IO.Path.GetFileName(k.Folder).Equals(WebApi.Field(t, "name"), StringComparison.OrdinalIgnoreCase)),
                On: t.ValueKind == JsonValueKind.Object && t.TryGetProperty("on", out var on) && on.ValueKind == JsonValueKind.True)).ToList() : [];
        if (worker is not null && !ListedRoles().Contains(worker) || effort is not null && effort.Length > 0 && !LauncherLogic.EffortValues.Contains(effort) || toggles.Any(t => t.Skill is null))
            return (400, new { error = "No such worker, effort or skill" });
        (_settings.UseSearch, _settings.UseTools, _settings.UseVision) = (Flag("search") ?? _settings.UseSearch, Flag("tools") ?? _settings.UseTools, Flag("vision") ?? _settings.UseVision);
        if (Flag("research") is { } research) // as the PC's Research chip: on turns Search on too
            (_settings.UseResearch, _settings.UseSearch) = (research, _settings.UseSearch || research);
        (_settings.ChatWorker, _settings.ChatEffort) = (worker ?? _settings.ChatWorker, effort ?? _settings.ChatEffort);
        foreach (var (skill, on) in toggles)
        {
            var (list, key) = (skill!.BuiltIn ? _settings.SkillsOff : _settings.Skills, System.IO.Path.GetFileName(skill.Folder));
            list.RemoveAll(k => k.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (on != skill.BuiltIn) // as SetSkill: a user skill on, or a bundled one off
                list.Add(key);
        }
        if (Flag("favoritesOnly") is { } favoritesOnly)
            _settings.SlashFavoritesOnly = favoritesOnly;
        _settings.Save();
        return Composer(shared);
    }

    // ---- sync/share: this PC first, then the owner's other PCs on the tailnet, each asked for its /api/hello (MainWindow.WebPcs).
    public async Task<object> Pcs()
    {
        var t = tailnet();
        var peers = t?.MyWindowsPcs.Where(p => p.DnsName.Length > 0).ToList() ?? [];
        var answers = await Task.WhenAll(peers.Select(async p =>
        {
            try { return JsonNode.Parse(await ProbeHttp.GetStringAsync($"https://{p.DnsName}/api/hello")) as JsonObject; }
            catch (Exception x) when (x is HttpRequestException or TaskCanceledException or JsonException) { return null; }
        }));
        return peers.Select((p, i) => new { pc = answers[i]?["pc"]?.ToString() ?? p.Name, dnsName = p.DnsName, online = answers[i] is not null, self = false })
            .Prepend(new { pc = PcName, dnsName = t?.DnsName ?? "", online = true, self = true }).ToList();
    }

    // ---- settings: the shape of MainWindow.WebSettings. The desktop-only ones (theme, accent, links, computer use...) are kept as
    // sent for the desktop app on this data folder; nothing here applies them. Start with Windows and Share models are refused.
    // ponytail: themes and accents copied from MainWindow (WebThemes, AccentColors, AccentKey); move them to Core if they change.
    private static readonly (string Key, string Name)[] Themes =
        [("Flat", "Flat"), ("Gold", "Track Gold"), ("Glass", "Liquid Glass"), ("Oled", "OLED"), ("Graphite", "Graphite"),
         ("Parchment", "Parchment"), ("ParchmentDark", "Dark Parchment"), ("Beautiful", "Beautiful UI")];
    private static readonly (string Key, string Name, string Color)[] Accents =
        [("Green", "Green", "#3DDC84"), ("Aqua", "Aqua", "#1FC8C8"), ("Purple", "Purple", "#9B6BFF"), ("LightBlue", "Light blue", "#6EA8FF"),
         ("Navy", "Navy blue", "#2B4FB0"), ("Gold", "Track gold", "#D4A017"), ("Blue", "Flat blue", "#4C8DFF"), ("Pink", "Pink", "#FF6FB5"),
         ("Orange", "Orange", "#FF8A3D"), ("Silver", "Light gray", "#C0C0C0"), ("Peru", "Peru", "#CF8E4E"), ("Clay", "Clay", "#C15F3C")];
    private string AccentKey => _settings.ThemeAccents.TryGetValue(_settings.Theme, out var key) && Accents.Any(x => x.Key == key) ? key
        : _settings.Theme switch { "Gold" => "Gold", "Glass" => "LightBlue", "Oled" => "Purple", "Graphite" => "Silver", "Parchment" or "ParchmentDark" => "Clay", _ => "Blue" };

    public object Settings()
    {
        var (s, all) = (_settings, _stats.Combined());
        return new
        {
            general = new
            {
                startWithWindows = false, notifyWhenDone = s.NotifyWhenDone, linkOpen = s.LinkOpen, followTabs = s.FollowTabs is >= 3 and <= 10 ? s.FollowTabs : 11,
                computerUse = s.ComputerUse, computerApps = s.ComputerApps, stats = $"{UsageStats.Short(all.Lifetime)} tokens · longest task {UsageStats.Duration(all.LongestTaskSeconds)}",
                phoneApp = new { on = true, address = DnsName.Length > 0 ? $"https://{DnsName}/" : "" },
            },
            appearance = new
            {
                theme = s.Theme, themes = Themes.Select(t => new { key = t.Key, name = t.Name }), accent = AccentKey,
                accents = Accents.Select(a => new { key = a.Key, name = a.Name, color = a.Color }), centerChat = s.CenterChat,
                readingSize = s.ReadingSize, emoji = s.Emoji, contextPercent = s.ContextPercent, suggestNext = s.SuggestNext,
            },
            models = new { keepLoaded = s.ChatKeepLoaded, multiModel = s.MultiModel, share = new { on = s.ShareModels } },
            agents = new { workflow = s.WorkflowMode, codeEngine = s.CodeEngine, fullAccess = s.FullAccess, sandboxNetwork = s.SandboxNetwork },
            plugins = new { ponytail = s.Ponytail },
            about = new { version = LauncherLogic.VersionText(), pc = PcName },
        };
    }

    // {key, value}: one setting by the GET's leaf name, checked as the desktop checks it, then saved.
    public (int, object) SetSettings(JsonElement body)
    {
        var (s, key) = (_settings, WebApi.Field(body, "key"));
        var value = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("value", out var v) ? v : default;
        bool? flag = value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
        var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : null;
        bool Flag(Action<bool> set) { if (flag is { } f) set(f); return flag is not null; }
        bool Pick(string[] allowed, Action<string> set) { if (text is not null && allowed.Contains(text)) { set(text); return true; } return false; }
        if (key is "startWithWindows" or "share" or "share.on")
            return (409, new { error = "Not available on this PC" });
        if (key is "workflow" or "codeEngine" && RunningId is not null && text != (key == "workflow" ? s.WorkflowMode : s.CodeEngine))
            return (409, new { error = "Wait for the reply or run to finish" });
        bool? ok = key switch
        {
            "notifyWhenDone" => Flag(f => s.NotifyWhenDone = f),
            "linkOpen" => Pick(["", "app", "default"], t => s.LinkOpen = t),
            "followTabs" => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var tabs) && tabs is >= 3 and <= 11 && (s.FollowTabs = tabs == 11 ? 0 : tabs) >= 0,
            "computerUse" => Flag(f => s.ComputerUse = f),
            "theme" => Pick(Themes.Select(t => t.Key).ToArray(), t => s.Theme = t),
            "accent" => Pick(Accents.Select(a => a.Key).ToArray(), t => s.ThemeAccents[s.Theme] = t),
            "centerChat" => Flag(f => s.CenterChat = f),
            "readingSize" => Pick(["compact", "comfortable", "large"], t => s.ReadingSize = t),
            "emoji" => Pick(["none", "less", "standard", "more"], t => s.Emoji = t),
            "contextPercent" => Flag(f => s.ContextPercent = f),
            "suggestNext" => Flag(f => s.SuggestNext = f),
            "keepLoaded" => Flag(f => s.ChatKeepLoaded = f),
            "multiModel" => Pick(["never", "fit", "always"], t => s.MultiModel = t),
            "workflow" => Pick(["dual", "tri", "solo"], t => s.WorkflowMode = t),
            "codeEngine" => Pick(["", "pi"], t => s.CodeEngine = t),
            "fullAccess" => Flag(f => s.FullAccess = f),
            "sandboxNetwork" => Flag(f => s.SandboxNetwork = f),
            "ponytail" => Pick(["", "lite", "full", "ultra"], t => s.Ponytail = t),
            _ => null,
        };
        if (ok is null)
            return (400, new { error = $"Unknown setting {key}" });
        if (ok == false)
            return (400, new { error = $"Bad value for {key}" });
        s.Save();
        return (200, new { ok = true, settings = Settings() });
    }

    public (int, object) ResetStats()
    {
        (_stats.Lifetime, _stats.LongestTaskSeconds) = (0, 0);
        _stats.Daily.Clear();
        _stats.Others.Clear(); // until the PCs next sync (each keeps its own)
        _stats.Save();
        return (200, new { ok = true, settings = Settings() });
    }

    public (int, object) Usage()
    {
        var (all, today) = (_stats.Combined(), DateTime.Today);
        return (200, new
        {
            lifetime = _stats.Lifetime, combined = all.Lifetime, longestTask = all.LongestTaskSeconds,
            peak = all.Peak, longestStreak = all.LongestStreak, currentStreak = all.CurrentStreak(today),
            days = Enumerable.Range(-6, 7).Select(i => UsageStats.Key(today.AddDays(i))).Select(day => new { day, tokens = all.Daily.GetValueOrDefault(day) }).ToList(),
            pcs = _stats.Others.Select(o => new { name = o.Key, lifetime = o.Value.Lifetime }).Prepend(new { name = PcName, lifetime = _stats.Lifetime }).ToList(),
        });
    }

    // ---- workers/models: the model lists and favorites (MainWindow.WebModels.cs); editing a worker stays on the desktop (501).
    // The installed GGUFs as the desktop's picker lists them (FetchModelChoicesAsync + DescribeChoices), read off the UI thread.
    // ponytail: an image model is told by its missing tokenizer only (the picker also checks the architecture list); uncached.
    public async Task<(int, object)> LocalModels()
    {
        var (folder, favorites) = await ui.InvokeAsync(() => (_settings.ModelsFolder ?? "", _settings.LocalFavorites.ToHashSet()));
        var models = await Task.Run(() => LauncherLogic.FindLocalGgufs(folder, LauncherLogic.HubCache())
            .Select(g => (Label: ModelShare.DisplayId(g), Gguf: g)).DistinctBy(x => x.Label).OrderBy(x => x.Label, StringComparer.OrdinalIgnoreCase)
            .Select(x =>
            {
                var meta = LauncherLogic.ReadGgufMetadata(x.Gguf.File);
                var (size, vision) = VramEstimate.FileSizes(x.Gguf.File);
                var image = meta is not null && !meta.ContainsKey("tokenizer.ggml.model");
                var quant = x.Gguf.Variant is { Length: > 0 } q ? q : LauncherLogic.QuantOfFileType(meta?.GetValueOrDefault("general.file_type"));
                return new
                {
                    label = x.Label, display = x.Label.Split("  ·  ")[0], group = image ? "image" : vision > 0 ? "vision" : "text", size,
                    quant = quant.Length > 0 ? quant : "—", favorite = favorites.Contains(x.Label), pickable = !image,
                };
            }).ToList());
        return (200, new { models });
    }

    // {kind: local|remote, id, on}: a starred local model (its label) or remote one ("<service id>|<model id>").
    public (int, object) Favorite(JsonElement body)
    {
        var (kind, id) = (WebApi.Field(body, "kind"), WebApi.Field(body, "id").Trim());
        bool? on = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("on", out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
        if (kind is not ("local" or "remote") || id.Length == 0 || on is null)
            return (400, new { error = "Send kind (local or remote), id and on" });
        var list = kind == "local" ? _settings.LocalFavorites : _settings.RemoteFavorites;
        list.Remove(id);
        if (on == true)
            list.Add(id);
        _settings.Save();
        return (200, new { ok = true });
    }

    private static bool NetFailure(Exception e) => e is HttpRequestException or TaskCanceledException or InvalidOperationException or UriFormatException or JsonException;
    private static bool HasKey(string keyEnv) => keyEnv.Trim() is { Length: > 0 } name && (ApiKeys.Has(name) || Environment.GetEnvironmentVariable(name) is { Length: > 0 });
    private static string? Key(string name) => name.Trim() is not { Length: > 0 } n ? null
        : ApiKeys.Get(n) is { Length: > 0 } key ? key : Environment.GetEnvironmentVariable(n) is { Length: > 0 } env ? env : null;

    public async Task<(int, object)> PrimaryModels()
    {
        if (await ui.InvokeAsync(() => _settings.ShareHost) is not { Length: > 0 } host)
            return (404, new { error = "No primary PC is set" });
        try
        {
            var models = await RemoteCatalog.FetchModelsAsync(Http, ModelShare.ChatUrl(host), Key(ModelShare.KeyEnv), CancellationToken.None);
            return (200, new { host, models = models.Select(m => new { id = m.Id }).ToList() });
        }
        catch (Exception e) when (NetFailure(e)) { return (502, new { error = "Could not list the primary PC's models: " + e.Message }); }
    }

    public (int, object) RemoteServices() => (200, new
    {
        services = RemoteCatalog.Services.Select(s => new
        {
            id = s.Id, name = s.Name, baseUrl = s.BaseUrl, keyEnv = s.KeyEnv, hasKey = HasKey(s.KeyEnv), hasProviders = s.HasProviders, modelsNeedKey = s.ModelsNeedKey,
        }).ToList(),
        favorites = _settings.RemoteFavorites.ToList(),
    });

    // ponytail: a custom baseUrl may be any address this PC reaches (a LAN one too), as the desktop's; owner-only route, no key sent.
    public async Task<(int, object)> RemoteModels(string id, string baseUrl)
    {
        if (RemoteCatalog.Services.FirstOrDefault(s => s.Id == id) is not { } service)
            return (400, new { error = "Unknown service" });
        var custom = service.BaseUrl.Length == 0;
        var url = custom ? baseUrl.Trim() : service.BaseUrl;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return (400, new { error = "Send the custom server's http(s) address as baseUrl" });
        var key = custom ? null : Key(service.KeyEnv);
        if (service.ModelsNeedKey && !custom && key is null)
            return (409, new { error = $"Add a key for {service.Name} on the PC" });
        try
        {
            var models = await RemoteCatalog.FetchModelsAsync(Http, url, key, CancellationToken.None);
            return (200, new
            {
                models = models.Select(m => new { id = m.Id, name = m.Name, vision = (bool?)null, priceIn = m.InputPerM, priceOut = m.OutputPerM, context = m.ContextLength }).ToList(),
            });
        }
        catch (Exception e) when (NetFailure(e)) { return (502, new { error = $"Could not load {service.Name}'s models: {e.Message}" }); }
    }

    public async Task<(int, object)> RemoteProviders(string model)
    {
        if (model.Trim().Length == 0)
            return (400, new { error = "Send the model's id" });
        try
        {
            var rows = await RemoteCatalog.FetchProvidersAsync(Http, model, CancellationToken.None, Key("OPENROUTER_API_KEY"));
            return (200, new
            {
                providers = rows.Select(r => new
                {
                    name = r.Name, tag = r.Tag, priceIn = r.InputPerM, priceOut = r.OutputPerM, latency = r.LatencySeconds, tps = r.ThroughputTps, uptime = r.Uptime,
                    quant = r.Quantization, vision = r.Vision,
                }).ToList(),
            });
        }
        catch (Exception e) when (NetFailure(e)) { return (502, new { error = "Could not load OpenRouter's providers: " + e.Message }); }
    }

    // ---- the workers' models: a built-in role's choice of a local GGUF, a Remote API service or the primary PC (the desktop's
    // WebPickModel / WebToLocal / WebApplyRemote / WebUsePrimary, MainWindow.WebModels.cs). Written to <data>/worker-config.json
    // (LauncherLogic.EnsureWorkerConfig, the desktop's ActiveConfigPath with no project), which PrepareChatFolder copies into
    // each chat's folder: the checkout's engine/config.json is a tracked template and is never written. Custom workers, VOICE,
    // option editing (save, vram), presets, rename/remove/shown stay on the desktop (501; an unknown role is 404).
    internal Func<string?> WorkflowRoot { get; init; } = LauncherLogic.FindWorkflowRoot;
    private const string WorkerBusyText = "Wait for the reply or run to finish";

    private static readonly JsonSerializerOptions ConfigJson = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string RoleTitle(string role) => char.ToUpperInvariant(role[0]) + role[1..];

    // The worker config's text, the roles it holds. UI thread.
    private (string Root, string Path, JsonObject Config)? ReadWorkerConfig()
    {
        if (WorkflowRoot() is not { } root)
            return null;
        var path = LauncherLogic.EnsureWorkerConfig(root);
        return (root, path, JsonNode.Parse(System.IO.File.ReadAllText(path))!.AsObject());
    }

    private static readonly (int, object) NoEngineFolder = (500, new { error = "The engine folder (engine/orchestrator.py) was not found beside this host." });
    private static bool IsEditableRole(string role) => LauncherLogic.BuiltInRoles.Contains(role);

    private string Source(LauncherLogic.RemoteRole? remote) => remote is null ? "local"
        : _settings.ShareHost is { Length: > 0 } host && remote.BaseUrl.Trim().TrimEnd('/') == ModelShare.ChatUrl(host) ? "primary" : "api";

    // A catalog GGUF as the desktop's picker names it (FetchModelChoicesAsync): Label, Display (the name stored as display_name),
    // LoadPath (auto_load.model_path), Variant, Expected (expected_model_contains), File (a GGUF outside the Hugging Face cache).
    private sealed record Choice(string Label, string Display, string LoadPath, string? Variant, string Expected, string? File, string Path);

    private List<Choice> Choices() => LauncherLogic.FindLocalGgufs(_settings.ModelsFolder ?? "", LauncherLogic.HubCache()).Select(g =>
    {
        if (g.Repo.Length > 0)
            return new Choice(ModelShare.DisplayId(g), g.Repo, g.Repo, g.Variant.Length > 0 ? g.Variant : null, g.Repo.Split('/')[^1], null, g.File);
        var name = System.IO.Path.GetFileNameWithoutExtension(g.File);
        return new Choice(name, name, name, g.Variant.Length > 0 ? g.Variant : null, name, g.File, g.File);
    }).DistinctBy(c => c.Label).ToList();

    private static void SetRoleModel(JsonObject settings, Choice choice)
    {
        var load = (settings["auto_load"] ??= new JsonObject()).AsObject();
        load["model_path"] = choice.LoadPath;
        if (choice.Variant is null) load.Remove("gguf_variant"); else load["gguf_variant"] = choice.Variant;
        if (choice.File is null) load.Remove("gguf_file"); else load["gguf_file"] = choice.File;
        settings["expected_model_contains"] = choice.Expected;
        settings["display_name"] = choice.Display;
    }

    internal static void WriteConfig(string path, JsonObject root)
    {
        var temp = path + ".tmp";
        try
        {
            System.IO.File.WriteAllText(temp, root.ToJsonString(ConfigJson));
            System.IO.File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try { System.IO.File.Delete(temp); } catch (Exception) { }
            throw;
        }
    }

    public (int, object) Workers()
    {
        try
        {
            if (ReadWorkerConfig() is not { } cfg)
                return NoEngineFolder;
            var roles = cfg.Config["roles"] as JsonObject ?? [];
            return (200, new
            {
                busy = RunningId is not null,
                workers = LauncherLogic.BuiltInRoles.Where(r => roles[r] is JsonObject).Select(r =>
                {
                    var (source, name, quant) = Describe(roles[r]!);
                    return new { role = r, title = RoleTitle(r), custom = false, kind = "", shown = r == "planner" || _settings.ChatCards.Contains(r), source, model = name, quant, problem = "" };
                }).ToList(),
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NullReferenceException or InvalidOperationException)
        {
            return (500, new { error = "Could not read config.json: " + e.Message });
        }
    }

    private (string Source, string Name, string Quant) Describe(JsonNode role)
    {
        if (LauncherLogic.IsRemote(role))
        {
            var remote = RemoteOf(role);
            return (Source(remote), LauncherLogic.RemoteModelInfo(remote.Model).Name, "Remote");
        }
        var load = role["auto_load"];
        var id = (string?)role["display_name"] ?? (string?)load?["model_path"];
        if (id is null)
            return ("local", "Not loaded", "—");
        var info = LauncherLogic.DescribeModel(id, (string?)load?["gguf_variant"]);
        return ("local", info.Name, info.Quant);
    }

    private static LauncherLogic.RemoteRole RemoteOf(JsonNode settings)
    {
        var provider = settings["sampling"]?["extra_body"]?["provider"];
        return new((string?)settings["base_url"] ?? "", (string?)settings["model"] ?? "", (string?)settings["api_key_env"] ?? "", settings["timeout_seconds"]?.ToJsonString() ?? "",
            string.Join(", ", (provider?["order"] as JsonArray ?? []).Select(p => (string?)p ?? "")), provider?["sort"]?.ToString() == "price",
            provider?["max_price"]?["prompt"]?.ToString() ?? "", provider?["max_price"]?["completion"]?.ToString() ?? "");
    }

    // GET /api/worker/{role}: the worker's model and source. Its option editors (options, presets) are the desktop's: listed empty.
    public Task<(int, object)> Worker(string role) => ui.InvokeAsync(() => WorkerBody(role));

    private (int, object) WorkerBody(string role)
    {
        if (!IsEditableRole(role))
            return WebApi.NotFound;
        try
        {
            if (ReadWorkerConfig() is not { } cfg)
                return NoEngineFolder;
            if (cfg.Config["roles"]?[role] is not JsonObject settings)
                return WebApi.NotFound;
            var (source, name, quant) = Describe(settings);
            var remote = LauncherLogic.IsRemote(settings) ? RemoteOf(settings) : null;
            var path = (string?)settings["auto_load"]?["model_path"];
            var (variant, file) = ((string?)settings["auto_load"]?["gguf_variant"], (string?)settings["auto_load"]?["gguf_file"]);
            var label = remote is null && path is not null
                ? Choices().FirstOrDefault(c => c.LoadPath == path && c.Variant == variant && (file is null || c.File == file))?.Label ?? "" : "";
            return (200, new
            {
                role, title = RoleTitle(role), followsMain = false, source,
                model = new { name, quant, label },
                remote = remote is null ? null : new
                {
                    service = RemoteCatalog.ServiceFor(remote.BaseUrl)?.Id ?? "custom", baseUrl = remote.BaseUrl, model = remote.Model, keyEnv = remote.KeyEnv, hasKey = HasKey(remote.KeyEnv),
                    provider = remote.Provider, sortPrice = remote.SortPrice, maxInput = remote.MaxInput, maxOutput = remote.MaxOutput,
                },
                options = Array.Empty<object>(), custom = (object?)null,
                presets = new { active = "", groups = Array.Empty<object>() },
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NullReferenceException or InvalidOperationException)
        {
            return (500, new { error = "Could not read config.json: " + e.Message });
        }
    }

    public (int, object) AddWorker() => No; // custom workers are the desktop's

    // POST /api/worker/{role}/model {label} | local | primary {model} | remote {service, baseUrl, model, ...}. One write of the
    // worker config, on the UI thread, refused while a reply runs (the desktop's ModelsWorking / CodeBusy guard).
    public Task<(int, object)> WorkerPost(string rest, JsonElement body) => ui.InvokeAsync(() => EditWorker(rest, body));

    private (int, object) EditWorker(string rest, JsonElement body)
    {
        var cut = rest.IndexOf('/');
        if (cut <= 0)
            return WebApi.NotFound;
        var (role, action) = (rest[..cut], rest[(cut + 1)..]);
        if (!IsEditableRole(role))
            return WebApi.NotFound;
        if (action is not ("model" or "local" or "primary" or "remote"))
            return action is "save" or "vram" or "rename" or "remove" or "shown" || action.StartsWith("preset/") ? No : WebApi.NotFound;
        if (RunningId is not null)
            return (409, new { error = WorkerBusyText });
        try
        {
            if (ReadWorkerConfig() is not { } cfg)
                return NoEngineFolder;
            if (cfg.Config["roles"]?[role] is not JsonObject settings)
                return WebApi.NotFound;
            var template = LauncherLogic.TemplateConfig(cfg.Root);
            var wasRemote = LauncherLogic.IsRemote(settings);
            (int, object)? refused = action switch
            {
                "model" => PickLocal(cfg.Config, role, wasRemote, WebApi.Field(body, "label"), template),
                "local" => wasRemote ? Problem(LauncherLogic.WriteRemoteRole(cfg.Config, role, null, template)) : null,
                "primary" => UsePrimary(cfg.Config, role, WebApi.Field(body, "model").Trim(), template),
                _ => ApplyRemote(cfg.Config, role, settings, wasRemote, body, template),
            };
            if (refused is { } r)
                return r;
            WriteConfig(cfg.Path, cfg.Config);
            var worker = WorkerBody(role).Item2;
            return (200, new { ok = true, note = "", worker });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NullReferenceException or InvalidOperationException)
        {
            return (500, new { error = "Could not update config.json: " + e.Message });
        }
    }

    private static (int, object)? Problem(string? problem) => problem is null ? null : (400, new { error = problem });

    private (int, object)? PickLocal(JsonObject root, string role, bool wasRemote, string label, string template)
    {
        if (Choices().FirstOrDefault(c => c.Label == label) is not { } choice)
            return (400, new { error = "That model isn't on the PC" });
        var meta = LauncherLogic.ReadGgufMetadata(choice.Path);
        if (meta is not null && !meta.ContainsKey("tokenizer.ggml.model"))
            return (400, new { error = "An image model can't run as a worker" });
        if (wasRemote && LauncherLogic.WriteRemoteRole(root, role, null, template) is { } failed)
            return (400, new { error = failed });
        SetRoleModel(root["roles"]![role]!.AsObject(), choice);
        return null;
    }

    private (int, object)? UsePrimary(JsonObject root, string role, string model, string template)
    {
        if (_settings.ShareHost is not { Length: > 0 } host)
            return (404, new { error = "No primary PC is set" });
        if (model.Length == 0)
            return (400, new { error = "Send the model's id" });
        return Problem(LauncherLogic.WriteRemoteRole(root, role, new(ModelShare.ChatUrl(host), model, ModelShare.KeyEnv, ""), template));
    }

    // The key variable never comes from the phone: a catalog service's own; a custom server's the worker's current one while the
    // address stays the same, else none, which is refused (a new custom server is set up on the PC, where its key is chosen).
    private (int, object)? ApplyRemote(JsonObject root, string role, JsonObject settings, bool wasRemote, JsonElement body, string template)
    {
        if (RemoteCatalog.Services.FirstOrDefault(s => s.Id == WebApi.Field(body, "service")) is not { } service)
            return (400, new { error = "Unknown service" });
        string Text(string name) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetRawText() : WebApi.Field(body, name).Trim();
        var custom = service.BaseUrl.Length == 0;
        var url = custom ? Text("baseUrl").TrimEnd('/') : service.BaseUrl;
        var keyEnv = service.KeyEnv;
        if (custom)
        {
            var now = wasRemote ? RemoteOf(settings) : null;
            keyEnv = now is not null && now.BaseUrl.Trim().TrimEnd('/') == url ? now.KeyEnv : "";
            if (keyEnv.Trim().Length == 0)
                return (400, new { error = "A new custom server is set up on the PC's Remote API page, where its key variable is chosen" });
        }
        var sort = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("sortPrice", out var s) && s.ValueKind == JsonValueKind.True;
        var remote = service.HasProviders
            ? new LauncherLogic.RemoteRole(url, Text("model"), keyEnv, "", Text("provider"), sort, Text("maxInput"), Text("maxOutput"))
            : new LauncherLogic.RemoteRole(url, Text("model"), keyEnv, "");
        return Problem(LauncherLogic.WriteRemoteRole(root, role, remote, template));
    }

    // Unsupported families: WebApi answers 501 before calling these.
    private static NotSupportedException Never => new("WebApi gates this family (Supports)");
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
    public (int, object) DictateState() => throw Never;
    public Task<(int, object)> Dictate(byte[] body) => throw Never;
    public (int, object) VoiceState() => throw Never;
    public (int, object) SetVoice(JsonElement body) => throw Never;
    public Task<(int, object)> Speak(JsonElement body) => throw Never;
    public Task<(int, object)> SpeakPlan(JsonElement body) => throw Never;
    // MainWindow.WebSystem's response: this PC's snapshot, then each online PC's asked from here (Stats.MonitoredPcs; this PC alone without Tailscale).
    // This host does not track the engine's llama-server ports, so Model is null; Busy is a running chat turn.
    public async Task<(int, object)> SystemStats()
    {
        var (list, busy) = await ui.InvokeAsync(() => (Stats.MonitoredPcs(tailnet()), RunningId is not null));
        using var cut = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var results = await Task.WhenAll(list.Select(async pc => pc.Self ? (Stats.PeerStatus.Ok, await Stats.CollectAsync(null, busy)) : await Stats.FetchPeerStats(pc, cut.Token)));
        var since = DateTime.Now - Process.GetCurrentProcess().StartTime;
        var known = tailnet() is not null;
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        return (200, new
        {
            pcs = list.Select((pc, i) => new
            {
                key = pc.Key,
                name = pc.Name,
                self = pc.Self,
                status = Stats.Settle(results[i].Item1, since, known).ToString().ToLowerInvariant(),
                now = results[i].Item1 == Stats.PeerStatus.Ok && results[i].Item2 is { } s ? JsonSerializer.SerializeToElement(s, web) : (JsonElement?)null,
            }),
        });
    }
    public Task<(int, object)> Unload() => throw Never;
    public Task<(int, object)> Memory() => throw Never;
    public Task<(int, object)> SetMemory(JsonElement body) => throw Never;
    public Task<(int, object)> Knowledge(IReadOnlyDictionary<string, string> query) => throw Never;
    public Task<(int, object)> SetKnowledge(JsonElement body) => throw Never;
    public Task<(int, object)> Strata() => throw Never;
    public Task<(int, object)> SetStrata(JsonElement body) => throw Never;
    public Task<(int, object)> Basalt() => throw Never;
    public Task<(int, object)> SetBasalt(JsonElement body) => throw Never;

    // A temp data folder with one stored chat and settings naming a models folder with one GGUF: the list shows the chat, an
    // unsupported family answers 501, hello names this PC, settings read what is stored and a write is saved, the GGUF is listed.
    internal static void SelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("Headless host self-test: " + what);
        }
        const string variable = "AGENT_ORCHESTRATOR_DATA";
        var (before, data) = (Environment.GetEnvironmentVariable(variable), Path.Combine(Path.GetTempPath(), $"y-lai-lab-host-test-{Guid.NewGuid():N}"));
        var hubBefore = Environment.GetEnvironmentVariable("HF_HUB_CACHE");
        Environment.SetEnvironmentVariable(variable, data);
        Environment.SetEnvironmentVariable("HF_HUB_CACHE", Path.Combine(data, "no-hub")); // never the real cache
        try
        {
            var store = new ConversationStore(AppSettings.DataRoot);
            var stored = store.Create("", "chat")!;
            stored.Messages.Add(new("user", "hello there", DateTimeOffset.Now));
            store.Save(stored);
            var models = Directory.CreateDirectory(Path.Combine(data, "models")).FullName;
            System.IO.File.WriteAllBytes(Path.Combine(models, "TestModel-Q4_K_M.gguf"), new byte[64]);
            new AppSettings { ModelsFolder = models, Emoji = "less" }.Save();
            using var ui = new UiLoop();
            var api = new WebApi(new HeadlessHost(ui, () => null), ui);
            (int, JsonElement) Call(string method, string path, string json = "")
            {
                var (status, body) = api.Handle(method, path, new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes(json), "", null).GetAwaiter().GetResult();
                return (status, JsonSerializer.SerializeToElement(body));
            }
            var (s, list) = Call("GET", "/api/conversations");
            Check(s == 200 && list.GetProperty("recents").EnumerateArray().Any(e => e.GetProperty("id").GetString() == stored.Id), "conversations: " + list);
            Check(Call("POST", "/api/images/generate").Item1 == 501, "images answer 501");
            var (h, hello) = Call("GET", "/api/hello");
            Check(h == 200 && hello.GetProperty("pc").GetString() == Environment.MachineName, "hello: " + hello);
            static string Emoji(JsonElement settings) => settings.GetProperty("appearance").GetProperty("emoji").GetString()!;
            var (g, settings) = Call("GET", "/api/settings");
            Check(g == 200 && Emoji(settings) == "less", "settings read the stored value: " + settings);
            var (w, wrote) = Call("POST", "/api/settings", """{"key":"emoji","value":"more"}""");
            Check(w == 200 && Emoji(wrote.GetProperty("settings")) == "more" && Emoji(Call("GET", "/api/settings").Item2) == "more" && AppSettings.Load().Emoji == "more",
                "a settings write is saved: " + wrote);
            Check(Call("POST", "/api/settings", """{"key":"emoji","value":"lots"}""").Item1 == 400, "a bad value is 400");
            var (m, local) = Call("GET", "/api/models/local");
            Check(m == 200 && local.GetProperty("models").EnumerateArray().Any(e => e.GetProperty("label").GetString() == "TestModel-Q4_K_M"), "local models: " + local);
            // The workers' models, on a temp workflow root (a copy of the template's shape): changes go to <data>/worker-config.json, never to engine/config.json.
            var wf = Directory.CreateDirectory(Path.Combine(data, "wf", "engine")).Parent!.FullName;
            System.IO.File.WriteAllText(Path.Combine(wf, "engine", "orchestrator.py"), "");
            var templateText = """{"roles":{"planner":{"base_url":"http://127.0.0.1:8899/v1","timeout_seconds":600,"auto_load":{"model_path":"unsloth/Qwen3.5-4B-GGUF","gguf_variant":"Q4_K_M"},"display_name":"Qwen3.5-4B"},"implementer":{"base_url":"http://127.0.0.1:8899/v1","auto_load":{"model_path":"x/y-GGUF"}},"reviewer":{"base_url":"http://127.0.0.1:8899/v1","auto_load":{"model_path":"x/z-GGUF"}}}}""";
            var template = Path.Combine(wf, "engine", "config.json");
            System.IO.File.WriteAllText(template, templateText);
            var realTemplate = LauncherLogic.FindWorkflowRoot() is { } realRoot ? LauncherLogic.TemplateConfig(realRoot) : null;
            var realBefore = realTemplate is null ? null : System.IO.File.ReadAllBytes(realTemplate);
            var workerConfig = Path.Combine(data, "worker-config.json");
            var wapi = new WebApi(new HeadlessHost(ui, () => null) { WorkflowRoot = () => wf, StartEngine = _ => new Process() }, ui);
            (int, JsonElement) WCall(string method, string path, string json = "")
            {
                var (status, body) = wapi.Handle(method, path, new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes(json), "", null).GetAwaiter().GetResult();
                return (status, JsonSerializer.SerializeToElement(body));
            }
            JsonNode Role(string role) => JsonNode.Parse(System.IO.File.ReadAllText(workerConfig))!["roles"]![role]!;
            var (ws, list2) = WCall("GET", "/api/workers");
            Check(ws == 200 && list2.GetProperty("workers").EnumerateArray().Any(e => e.GetProperty("role").GetString() == "planner" && e.GetProperty("source").GetString() == "local"), "workers: " + list2);
            var (picked, pickedBody) = WCall("POST", "/api/worker/planner/model", """{"label":"TestModel-Q4_K_M"}""");
            Check(picked == 200 && Role("planner")["auto_load"]!["model_path"]!.ToString() == "TestModel-Q4_K_M" && Role("planner")["auto_load"]!["gguf_file"] is not null, "a local model is chosen: " + pickedBody + Role("planner"));
            var (_, one) = WCall("GET", "/api/worker/planner");
            Check(one.GetProperty("source").GetString() == "local" && one.GetProperty("model").GetProperty("label").GetString() == "TestModel-Q4_K_M", "the worker reads the choice: " + one);
            Check(WCall("POST", "/api/worker/planner/model", """{"label":"nope"}""").Item1 == 400, "an unknown model is 400");
            var (rs, rb) = WCall("POST", "/api/worker/planner/remote", """{"service":"openrouter","model":"openai/gpt-4o-mini"}""");
            Check(rs == 200 && Role("planner")["auto_load"] is null && Role("planner")["base_url"]!.ToString().Contains("openrouter") && Role("planner")["model"]!.ToString() == "openai/gpt-4o-mini"
                && Role("planner")["api_key_env"]!.ToString() == "OPENROUTER_API_KEY", "a remote service is applied: " + rb + Role("planner"));
            var (_, two) = WCall("GET", "/api/worker/planner");
            Check(two.GetProperty("source").GetString() == "api" && two.GetProperty("remote").GetProperty("model").GetString() == "openai/gpt-4o-mini", "the worker reads the remote: " + two);
            Check(WCall("POST", "/api/worker/planner/remote", """{"service":"custom","baseUrl":"http://example.test/v1","model":"m"}""").Item1 == 400, "a new custom server is refused");
            Check(WCall("POST", "/api/worker/planner/local").Item1 == 200 && Role("planner")["auto_load"]!["model_path"]!.ToString() == "TestModel-Q4_K_M" && Role("planner")["model"] is null, "back to local restores the model: " + Role("planner"));
            Check(WCall("POST", "/api/worker/planner/remote", """{"service":"openrouter","model":"a/b"}""").Item1 == 200 && WCall("POST", "/api/worker/planner/model", """{"label":"TestModel-Q4_K_M"}""").Item1 == 200
                && Role("planner")["auto_load"] is not null && Role("planner")["model"] is null, "choosing a local model on a remote worker switches it: " + Role("planner"));
            Check(WCall("GET", "/api/worker/nobody").Item1 == 404 && WCall("POST", "/api/worker/planner/save", "{}").Item1 == 501, "an unknown worker is 404, option saving 501");
            Check(System.IO.File.ReadAllText(template) == templateText && (realTemplate is null || System.IO.File.ReadAllBytes(realTemplate).SequenceEqual(realBefore!)), "the engine's config.json template is not written");
            // The next chat runs on it: the chat folder's config.json is a copy of the worker config.
            var (cs, chat) = WCall("POST", "/api/send", """{"text":"hi"}""");
            Check(cs == 200, "the chat's send: " + chat);
            var chatId = chat.GetProperty("id").GetString()!;
            Check(JsonNode.Parse(System.IO.File.ReadAllText(Path.Combine(data, "host-runs", chatId, "chat", "config.json")))!["roles"]!["planner"]!["auto_load"]!["model_path"]!.ToString() == "TestModel-Q4_K_M", "the next chat runs on the chosen model");
            // A worker edit is refused while a reply runs.
            var busyHost = new HeadlessHost(ui, () => null)
            {
                WorkflowRoot = () => wf,
                StartEngine = _ => Process.Start(new ProcessStartInfo("sh") { ArgumentList = { "-c", "sleep 30" }, RedirectStandardOutput = true, RedirectStandardError = true })!,
            };
            var busyApi = new WebApi(busyHost, ui);
            var configBefore = System.IO.File.ReadAllText(workerConfig);
            Check(busyApi.Handle("POST", "/api/send", new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes("""{"text":"busy"}"""), "", null).GetAwaiter().GetResult().Item1 == 200, "the busy send");
            Check(busyApi.Handle("POST", "/api/worker/planner/local", new Dictionary<string, string>(), [], "", null).GetAwaiter().GetResult().Item1 == 409
                && busyApi.Handle("POST", "/api/worker/planner/remote", new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes("""{"service":"openrouter","model":"a/b"}"""), "", null).GetAwaiter().GetResult().Item1 == 409
                && System.IO.File.ReadAllText(workerConfig) == configBefore, "a busy run refuses worker edits");
            ui.InvokeAsync(() => { busyHost.StopRun(); return 0; }).GetAwaiter().GetResult();
            for (var i = 0; i < 100 && ui.InvokeAsync(() => busyHost.RunningId).GetAwaiter().GetResult() is not null; i++)
                Thread.Sleep(50);
            var (sy, system) = Call("GET", "/api/system");
            Check(sy == 200 && system.GetProperty("pcs").EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Object } me && me.GetProperty("self").GetBoolean()
                && me.GetProperty("status").GetString() == "ok" && me.GetProperty("now").GetProperty("ramTotal").GetInt64() > 0, "system: " + system);

            // The composer: read and set through /api/composer, and the next send's request carries the choices (effort, search, research, skills).
            System.IO.File.WriteAllText(workerConfig, templateText); // the planner on the thinking template model again, whatever the checks above set
            Directory.CreateDirectory(Path.Combine(wf, "skills", "demo"));
            System.IO.File.WriteAllText(Path.Combine(wf, "skills", "demo", "SKILL.md"), "---\nname: demo\ndescription: A demo\n---\nbody");
            JsonNode? composed = null;
            var cHost = new HeadlessHost(ui, () => null)
            {
                WorkflowRoot = () => wf,
                StartEngine = i => { composed = JsonNode.Parse(System.IO.File.ReadAllText(i.ArgumentList[i.ArgumentList.IndexOf("--chat") + 1])); return new Process(); },
            };
            var capi = new WebApi(cHost, ui);
            (int, JsonElement) Compose(string method, string json = "")
            {
                var (status, body) = capi.Handle(method, "/api/composer", new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes(json), "", null).GetAwaiter().GetResult();
                return (status, JsonSerializer.SerializeToElement(body));
            }
            var (cg, comp) = Compose("GET");
            Check(cg == 200 && comp.GetProperty("worker").GetString() == "planner" && comp.GetProperty("workers").EnumerateArray().Any(x => x.GetProperty("role").GetString() == "planner" && x.GetProperty("name").GetString() == "Lead")
                && comp.GetProperty("efforts").EnumerateArray().Any(x => x.GetString() == "high") && comp.GetProperty("effort").GetString() == "" && !comp.GetProperty("research").GetBoolean()
                && comp.GetProperty("skills").EnumerateArray().Any(x => x.GetProperty("name").GetString() == "demo" && x.GetProperty("on").GetBoolean())
                && comp.GetProperty("imageGen").GetProperty("models").GetArrayLength() == 0, "composer read: " + comp);
            var (ce, effortSet) = Compose("POST", """{"effort":"high"}""");
            Check(ce == 200 && effortSet.GetProperty("effort").GetString() == "high" && AppSettings.Load().ChatEffort == "high", "composer effort is saved: " + effortSet);
            Check(Compose("POST", """{"research":true}""").Item2.GetProperty("search").GetBoolean() && AppSettings.Load() is { UseResearch: true, UseSearch: true }, "research turns search on");
            Check(Compose("POST", """{"skills":[{"name":"demo","on":false}],"favoritesOnly":true,"vision":false}""").Item1 == 200 && AppSettings.Load() is { SlashFavoritesOnly: true, UseVision: false } fav && fav.SkillsOff.Contains("demo"), "skills, favoritesOnly and vision are saved");
            Check(Compose("POST", """{"effort":"loud"}""").Item1 == 400 && Compose("POST", """{"worker":"nobody"}""").Item1 == 400 && Compose("POST", """{"skills":[{"name":"nope","on":true}]}""").Item1 == 400, "an invalid effort, worker or skill is 400");
            Check(Compose("POST", """{"imageGen":{"aspect":"1:1"}}""").Item1 == 501, "an imageGen set is refused");
            var (csent, csBody) = new WebApi(cHost, ui).Handle("POST", "/api/send", new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes("""{"text":"hi"}"""), "", null).GetAwaiter().GetResult();
            Check(csent == 200 && composed is not null && (string?)composed["effort"] == "high" && (bool?)composed["research"] == true && (bool?)composed["search"] == true && (bool?)composed["vision"] == false
                && composed["skills"]!.AsArray().Count == 0, "the next send carries the composer's choices: " + composed);
            Compose("POST", """{"effort":"","research":false,"vision":true,"favoritesOnly":false,"skills":[{"name":"demo","on":true}]}""");
            for (var i = 0; i < 100 && ui.InvokeAsync(() => cHost.RunningId).GetAwaiter().GetResult() is not null; i++)
                Thread.Sleep(50);
            // A skill that is off still goes along when the message names it as /name or $name (CurrentExtras(message:)); an unnamed one does not.
            Compose("POST", """{"skills":[{"name":"demo","on":false}]}""");
            bool DemoSent(string text)
            {
                composed = null;
                var (st, _) = new WebApi(cHost, ui).Handle("POST", "/api/send", new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { text })), "", null).GetAwaiter().GetResult();
                Check(st == 200 && composed is not null, "the send for " + text);
                for (var i = 0; i < 100 && ui.InvokeAsync(() => cHost.RunningId).GetAwaiter().GetResult() is not null; i++)
                    Thread.Sleep(50);
                return composed!["skills"]!.AsArray().Any(x => (x?.ToString() ?? "").EndsWith("demo"));
            }
            Check(DemoSent("$demo hi") && DemoSent("please run /Demo now") && !DemoSent("hi") && !DemoSent("$demonstrate hi"), "an off skill goes along only when the message names it");
            Compose("POST", """{"skills":[{"name":"demo","on":true}]}""");
            // A new chat's worker is the chosen one only while the workflow lists it (the composer's TalkTarget), else the Lead.
            var settingsNow = AppSettings.Load();
            var chatWorkerBefore = settingsNow.ChatWorker;
            settingsNow.ChatWorker = "reviewer";
            var modeBefore = settingsNow.WorkflowMode;
            settingsNow.WorkflowMode = "solo"; // reviewer is not listed
            settingsNow.Save();
            var wHost = new HeadlessHost(ui, () => null) { WorkflowRoot = () => wf, StartEngine = _ => new Process() };
            var (wst, wbody) = new WebApi(wHost, ui).Handle("POST", "/api/send", new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes("""{"text":"hi"}"""), "", null).GetAwaiter().GetResult();
            Check(wst == 200 && Loaded(new(AppSettings.DataRoot)).Get(JsonSerializer.SerializeToElement(wbody).GetProperty("id").GetString()!)!.Worker == "planner", "an unlisted chat worker falls back to the Lead on a new chat");
            for (var i = 0; i < 100 && ui.InvokeAsync(() => wHost.RunningId).GetAwaiter().GetResult() is not null; i++)
                Thread.Sleep(50);
            (settingsNow.ChatWorker, settingsNow.WorkflowMode) = (chatWorkerBefore, modeBefore);
            settingsNow.Save();

            // An engine run that throws (here: a process never started) still ends: RunningId is cleared, the failure saved as
            // the reply, the run files are under the data folder (request.json deleted), and the next Send is taken.
            ProcessStartInfo? started = null;
            var failing = new HeadlessHost(ui, () => null) { StartEngine = i => { started = i; return new Process(); } };
            var send = new WebApi(failing, ui);
            (int, JsonElement) Send(string json)
            {
                var (status, body) = send.Handle("POST", "/api/send", new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes(json), "", null).GetAwaiter().GetResult();
                return (status, JsonSerializer.SerializeToElement(body));
            }
            var (sent, first) = Send("""{"text":"hi"}""");
            Check(sent == 200, "the first send: " + first);
            var id = first.GetProperty("id").GetString()!;
            string? EngineEnv(string key) => started is not null && started.Environment.TryGetValue(key, out var v) ? v : null;
            Check(EngineEnv("AGENT_ORCHESTRATOR_LLAMA_SERVER") == LauncherLogic.LlamaServerPath, "the engine gets AGENT_ORCHESTRATOR_LLAMA_SERVER");
            Check(EngineEnv("AGENT_ORCHESTRATOR_GGUF_DIRS") == models, "the engine gets AGENT_ORCHESTRATOR_GGUF_DIRS = the models folder");
            Check(EngineEnv("AGENT_ORCHESTRATOR_PROMPTS") == Path.Combine(data, "prompts"), "the engine gets AGENT_ORCHESTRATOR_PROMPTS = <data>/prompts");
            Check(EngineEnv("AGENT_ORCHESTRATOR_MULTI_MODEL") == "never", "the engine gets AGENT_ORCHESTRATOR_MULTI_MODEL = the setting");
            Check(EngineEnv("AGENT_ORCHESTRATOR_PONYTAIL") is null, "no Ponytail level leaves AGENT_ORCHESTRATOR_PONYTAIL unset");
            // Ponytail set and the multi-model mode reach the engine; Ponytail off removes a value the host inherited.
            var ponyBefore = Environment.GetEnvironmentVariable("AGENT_ORCHESTRATOR_PONYTAIL");
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_PONYTAIL", "stale");
            try
            {
                ProcessStartInfo? pony = null;
                void SendWith(AppSettings settings, string text)
                {
                    settings.Save();
                    var h = new HeadlessHost(ui, () => null) { StartEngine = i => { pony = i; return new Process(); } };
                    Check(new WebApi(h, ui).Handle("POST", "/api/send", new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes($$"""{"text":"{{text}}"}"""), "", null).GetAwaiter().GetResult().Item1 == 200, "the " + text + " send");
                    for (var i = 0; i < 100 && ui.InvokeAsync(() => h.RunningId).GetAwaiter().GetResult() is not null; i++)
                        Thread.Sleep(50);
                }
                SendWith(new AppSettings { ModelsFolder = models, Emoji = "less", Ponytail = "full", MultiModel = "fit" }, "on");
                Check(pony!.Environment["AGENT_ORCHESTRATOR_PONYTAIL"] == "full" && pony.Environment["AGENT_ORCHESTRATOR_MULTI_MODEL"] == "fit", "Ponytail and multi-model reach the engine");
                SendWith(new AppSettings { ModelsFolder = models, Emoji = "less", Ponytail = "" }, "off");
                Check(!pony!.Environment.TryGetValue("AGENT_ORCHESTRATOR_PONYTAIL", out var left) || left is null, "Ponytail off removes an inherited AGENT_ORCHESTRATOR_PONYTAIL");
            }
            finally
            {
                Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_PONYTAIL", ponyBefore);
                new AppSettings { ModelsFolder = models, Emoji = "less" }.Save();
            }
            for (var i = 0; i < 100 && ui.InvokeAsync(() => failing.RunningId).GetAwaiter().GetResult() is not null; i++)
                Thread.Sleep(50);
            Check(ui.InvokeAsync(() => failing.RunningId).GetAwaiter().GetResult() is null, "a failed engine run left RunningId set");
            Check(ui.InvokeAsync(() => failing._store.Get(id)!.Messages[^1]).GetAwaiter().GetResult() is { Role: "assistant" } note && note.Content.StartsWith("(The reply failed: "),
                "the failure is saved as the reply");
            var run = Path.Combine(data, "host-runs", id);
            Check(Directory.Exists(Path.Combine(run, "chat")) && !System.IO.File.Exists(Path.Combine(run, "request.json")), "the run files are under the data folder");
            if (!OperatingSystem.IsWindows())
                Check(System.IO.File.GetUnixFileMode(Path.GetDirectoryName(run)!) == (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute), "host-runs is 0700");
            // A run that answers: the phone is told state busy=true when it starts and busy=false (then saved) when it ends.
            var steady = new HeadlessHost(ui, () => null)
            {
                StartEngine = i => Process.Start(new ProcessStartInfo("sh") { ArgumentList = { "-c", $"echo '{LauncherLogic.EventPrefix}{{\"e\":\"chat_reply\",\"text\":\"ok\"}}'" },
                    RedirectStandardOutput = true, RedirectStandardError = true })!,
            };
            var seen = steady._events.Subscribe(stored.Id, CancellationToken.None);
            var (ran, ranBody) = new WebApi(steady, ui).Handle("POST", "/api/send", new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes($$"""{"id":"{{stored.Id}}","text":"go"}"""), "", null).GetAwaiter().GetResult();
            Check(ran == 200, "the run's send: " + JsonSerializer.Serialize(ranBody));
            var order = new List<string>();
            for (var i = 0; i < 100 && !order.Contains("saved"); i++)
            {
                while (seen.TryRead(out var line))
                    order.Add(JsonDocument.Parse(line).RootElement is var e && Str(e, "e") == "state" ? "state:" + e.GetProperty("busy").GetBoolean() : Str(e, "e"));
                Thread.Sleep(50);
            }
            Check(order.IndexOf("state:True") is var on && on >= 0 && order.IndexOf("state:False") is var off && off > on && order.IndexOf("saved") > off, "state events around a run: " + string.Join(",", order));
            // A run stopped partway keeps the streamed answer (kind "text" deltas; thinking and non-answer stages are not kept) and a note, as the desktop does.
            var partial = new HeadlessHost(ui, () => null)
            {
                StartEngine = i => Process.Start(new ProcessStartInfo("sh")
                {
                    ArgumentList = { "-c", $"echo '{LauncherLogic.EventPrefix}{{\"e\":\"chat_stage\",\"role\":\"lead\",\"stage\":\"answer\",\"title\":\"Lead\"}}'; echo '{LauncherLogic.EventPrefix}{{\"e\":\"delta\",\"role\":\"lead\",\"kind\":\"thinking\",\"text\":\"hmm\"}}'; echo '{LauncherLogic.EventPrefix}{{\"e\":\"delta\",\"role\":\"lead\",\"kind\":\"text\",\"text\":\"A\"}}'; echo '{LauncherLogic.EventPrefix}{{\"e\":\"delta\",\"role\":\"lead\",\"kind\":\"thinking\",\"text\":\"more\"}}'; echo '{LauncherLogic.EventPrefix}{{\"e\":\"delta\",\"role\":\"lead\",\"kind\":\"text\",\"text\":\"B\"}}'; echo '{LauncherLogic.EventPrefix}{{\"e\":\"chat_stage\",\"role\":\"worker\",\"stage\":\"delegate\",\"title\":\"Worker\"}}'; echo '{LauncherLogic.EventPrefix}{{\"e\":\"delta\",\"role\":\"worker\",\"kind\":\"text\",\"text\":\"WORKER\"}}'; echo '{LauncherLogic.EventPrefix}{{\"e\":\"chat_stage\",\"role\":\"lead\",\"stage\":\"answer\",\"title\":\"Lead\"}}'; echo '{LauncherLogic.EventPrefix}{{\"e\":\"delta\",\"role\":\"lead\",\"kind\":\"text\",\"text\":\"C\"}}'; sleep 30" },
                    RedirectStandardOutput = true, RedirectStandardError = true,
                })!,
            };
            var cut = new WebApi(partial, ui);
            Check(cut.Handle("POST", "/api/send", new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes($$"""{"id":"{{stored.Id}}","text":"go"}"""), "", null).GetAwaiter().GetResult().Item1 == 200, "the partial run's send");
            for (var i = 0; i < 100 && !(ui.InvokeAsync(() => partial._replyText).GetAwaiter().GetResult() is "A\n\nB\n\nC"); i++)
                Thread.Sleep(50);
            partial.StopRun();
            for (var i = 0; i < 100 && ui.InvokeAsync(() => partial.RunningId).GetAwaiter().GetResult() is not null; i++)
                Thread.Sleep(50);
            var lastSaved = ui.InvokeAsync(() => partial._store.Get(stored.Id)!.Messages[^1]).GetAwaiter().GetResult();
            Check(lastSaved is { Role: "assistant" } && lastSaved.Content == "A\n\nB\n\nC\n\n(Stopped before the reply finished.)", "a stopped run keeps the streamed answer: " + lastSaved.Content);
            // Stop kills the engine and its children but leaves a child named llama-server loaded (a copy of sleep stands in for it).
            if (OperatingSystem.IsLinux())
            {
                var fakes = Directory.CreateDirectory(Path.Combine(data, "stop-test")).FullName;
                var fakeLlama = Path.Combine(fakes, "llama-server");
                System.IO.File.Copy("/bin/sleep", fakeLlama);
                System.IO.File.SetUnixFileMode(fakeLlama, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var (llamaPid, otherPid) = (Path.Combine(fakes, "llama.pid"), Path.Combine(fakes, "other.pid"));
                foreach (var keep in new[] { true, false }) // the phone's Stop keeps the models loaded; host shutdown does not
                {
                foreach (var f in new[] { llamaPid, otherPid }) System.IO.File.Delete(f);
                Process? engine = null;
                int? llama = null, other = null;
                int? ReadPid(string file) => System.IO.File.Exists(file) && int.TryParse(System.IO.File.ReadAllText(file).Trim(), out var n) ? n : null;
                try
                {
                    var stopping = new HeadlessHost(ui, () => null)
                    {
                        StartEngine = i => engine = Process.Start(new ProcessStartInfo("sh")
                        {
                            ArgumentList = { "-c", $"'{fakeLlama}' 60 & echo $! > '{llamaPid}'; sleep 60 & echo $! > '{otherPid}'; wait" },
                            RedirectStandardOutput = true, RedirectStandardError = true,
                        })!,
                    };
                    Check(new WebApi(stopping, ui).Handle("POST", "/api/send", new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes("""{"text":"stop"}"""), "", null).GetAwaiter().GetResult().Item1 == 200, "the stop test's send");
                    for (var i = 0; i < 100 && (ReadPid(llamaPid) is null || ReadPid(otherPid) is null); i++)
                        Thread.Sleep(50);
                    (llama, other) = (ReadPid(llamaPid), ReadPid(otherPid));
                    Check(llama is not null && other is not null, "the stop test's children started");
                    ui.InvokeAsync(() => { stopping.StopRun(keep); return 0; }).GetAwaiter().GetResult();
                    for (var i = 0; i < 100 && ui.InvokeAsync(() => stopping.RunningId).GetAwaiter().GetResult() is not null; i++)
                        Thread.Sleep(50);
                    static bool Alive(int pid) { try { using var p = Process.GetProcessById(pid); return !p.HasExited; } catch (ArgumentException) { return false; } }
                    for (var i = 0; i < 100 && Alive(other!.Value); i++)
                        Thread.Sleep(50);
                    Check(!Alive(other!.Value), "Stop kills the engine's other children");
                    if (keep)
                        Check(Alive(llama!.Value), "Stop leaves the engine's llama-server loaded");
                    else
                    {
                        for (var i = 0; i < 100 && Alive(llama!.Value); i++)
                            Thread.Sleep(50);
                        Check(!Alive(llama!.Value), "shutdown kills the engine's llama-server too");
                    }
                }
                finally
                {
                    foreach (var pid in new[] { llama, other, ReadPid(llamaPid), ReadPid(otherPid) }.Where(p => p is not null).Distinct())
                        try { using var p = Process.GetProcessById(pid!.Value); p.Kill(); } catch (Exception x) when (x is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
                    try { engine?.Kill(true); } catch (Exception x) when (x is InvalidOperationException) { }
                }
                }
            }
            // An engine that fails to start stores nothing: the retry (the phone keeps the text) leaves exactly one copy, and a new
            // conversation made by the failed send is not left behind.
            var starts = 0;
            var flaky = new HeadlessHost(ui, () => null)
            {
                StartEngine = i => starts++ == 0 ? throw new InvalidOperationException("no engine")
                    : Process.Start(new ProcessStartInfo("sh") { ArgumentList = { "-c", "exit 0" }, RedirectStandardOutput = true, RedirectStandardError = true })!,
            };
            var retry = new WebApi(flaky, ui);
            (int, object) Flaky(string json) => retry.Handle("POST", "/api/send", new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes(json), "", null).GetAwaiter().GetResult();
            int Copies() => ui.InvokeAsync(() => flaky._store.Get(stored.Id)!.Messages.Count(m => m.Role == "user" && m.Content == "retry me")).GetAwaiter().GetResult();
            int Files() => Directory.EnumerateFileSystemEntries(data, "*", SearchOption.AllDirectories)
                .Count(f => f != Path.Combine(data, "host-runs") && !f.StartsWith(Path.Combine(data, "wf"))); // conversations and every run file (a leftover run folder counts)
            int DiskCopies() { var d = new ConversationStore(AppSettings.DataRoot); d.Load(); return d.Get(stored.Id)?.Messages.Count(m => m.Content == "retry me") ?? 0; }
            var chats = Files();
            Check(Flaky("""{"text":"fresh"}""").Item1 == 500 && Files() == chats, "a failed start in a new conversation leaves no conversation");
            // a failure that is not an IO error (a corrupt worker-config.json throws JsonException) is handled the same way
            var goodConfig = Path.Combine(data, "worker-config.json");
            var had = System.IO.File.Exists(goodConfig) ? System.IO.File.ReadAllBytes(goodConfig) : null;
            System.IO.File.WriteAllText(goodConfig, "{ not json");
            try
            {
                Check(Flaky("""{"text":"fresh"}""").Item1 == 500 && Files() == chats, "a corrupt worker-config leaves no conversation or run folder in a new send");
                Check(Flaky($$"""{"id":"{{stored.Id}}","text":"retry me"}""").Item1 == 500 && Copies() == 0, "a corrupt worker-config stores no message in memory");
                Check(DiskCopies() == 0, "a corrupt worker-config stores no message on disk");
            }
            finally { if (had is null) System.IO.File.Delete(goodConfig); else System.IO.File.WriteAllBytes(goodConfig, had); }
            // A run folder that cannot be made leaves no conversation behind.
            var noFolder = new WebApi(new HeadlessHost(ui, () => null) { RunFolderOf = _ => throw new UnauthorizedAccessException("read-only") }, ui);
            Check(noFolder.Handle("POST", "/api/send", new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes("""{"text":"fresh"}"""), "", null).GetAwaiter().GetResult().Item1 == 500 && Files() == chats,
                "a run folder that cannot be made leaves no conversation");
            // A save that fails once the engine runs does not orphan it: the run is registered, the message stays in memory, Stop reaches the engine.
            Process? kept = null;
            var unsaved = new HeadlessHost(ui, () => null)
            {
                StartEngine = i => kept = Process.Start(new ProcessStartInfo("sh") { ArgumentList = { "-c", "sleep 60" }, RedirectStandardOutput = true, RedirectStandardError = true })!,
                SaveOnSend = _ => throw new IOException("disk full"),
            };
            try
            {
                var unsavedApi = new WebApi(unsaved, ui);
                Check(unsavedApi.Handle("POST", "/api/send", new Dictionary<string, string>(), System.Text.Encoding.UTF8.GetBytes($$"""{"id":"{{stored.Id}}","text":"unsaved"}"""), "", null).GetAwaiter().GetResult().Item1 == 200, "a failed save after the start still takes the send");
                Check(ui.InvokeAsync(() => unsaved.RunningId).GetAwaiter().GetResult() == stored.Id, "a failed save after the start still registers the run");
                Check(ui.InvokeAsync(() => unsaved._store.Get(stored.Id)!.Messages.Any(m => m.Content == "unsaved")).GetAwaiter().GetResult(), "a failed save keeps the message in memory");
                ui.InvokeAsync(() => { unsaved.StopRun(); return 0; }).GetAwaiter().GetResult();
                Check(kept!.WaitForExit(5000), "Stop reaches the engine after a failed save");
                for (var i = 0; i < 100 && ui.InvokeAsync(() => unsaved.RunningId).GetAwaiter().GetResult() is not null; i++)
                    Thread.Sleep(50);
            }
            finally { try { if (kept is { HasExited: false }) kept.Kill(true); } catch (InvalidOperationException) { } }
            // A config write that fails leaves no .tmp behind (the target being a directory makes the move fail after the temp is written).
            var blocked = Path.Combine(data, "blocked-config.json");
            Directory.CreateDirectory(blocked);
            try { WriteConfig(blocked, new JsonObject()); Check(false, "WriteConfig onto a directory should throw"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            Check(!System.IO.File.Exists(blocked + ".tmp"), "a failed WriteConfig leaves no .tmp");
            starts = 0;
            Check(Flaky($$"""{"id":"{{stored.Id}}","text":"retry me"}""").Item1 == 500 && Copies() == 0, "a failed start stores no message");
            Check(Flaky($$"""{"id":"{{stored.Id}}","text":"retry me"}""").Item1 == 200, "the retry is taken");
            for (var i = 0; i < 100 && ui.InvokeAsync(() => flaky.RunningId).GetAwaiter().GetResult() is not null; i++)
                Thread.Sleep(50);
            Check(Copies() == 1, "the retry leaves exactly one copy: " + Copies());
            var (again, second) = Send($$"""{"id":"{{id}}","text":"again"}""");
            Check(again == 200, "the next send after a failed run: " + second);
            for (var i = 0; i < 100 && ui.InvokeAsync(() => failing.RunningId).GetAwaiter().GetResult() is not null; i++)
                Thread.Sleep(50);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, before);
            Environment.SetEnvironmentVariable("HF_HUB_CACHE", hubBefore);
            try { Directory.Delete(data, true); } catch (IOException) { }
        }
    }
}
