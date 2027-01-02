using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgentOrchestrator;

// One card in the right-hand column: model identity plus live speed and per-turn token totals.
internal sealed class RoleCard : INotifyPropertyChanged
{
    private string _modelName = "Not loaded", _weights = "—", _quant = "—", _status = "Idle", _tps = "—";
    private bool _isActive, _selected;
    private string _title;
    private long _bankedPrompt, _bankedCompletion, _livePrompt, _liveCompletion;

    // role is the stable id: planner/implementer/reviewer for built-in workers, a guid for user-created ones.
    public RoleCard(string role, string? title = null, bool custom = false)
    {
        Role = role;
        IsCustom = custom;
        _title = title ?? DefaultTitle(role);
    }

    // The planner's tab: the built-in roles it currently covers ("Planner · Implementer · Reviewer"); "" on other tabs.
    private string _covers = "";
    public string Covers { get => _covers; set { if (_covers != value) { _covers = value; Raise(nameof(Covers)); Raise(nameof(HasCovers)); Raise(nameof(TabTip)); } } }
    public bool HasCovers => _covers.Length > 0;

    // VOICE's tab while calls run on MAIN's model (roles.voice absent or "same_as": "planner").
    private bool _followsMain;
    public bool FollowsMain { get => _followsMain; set { if (_followsMain != value) { _followsMain = value; Raise(nameof(FollowsMain)); Raise(nameof(TabTip)); } } }

    public string Role { get; }
    public bool IsCustom { get; }
    public bool IsBuiltIn => !IsCustom;
    public string Title { get => _title; set => Set(ref _title, value); } // a built-in worker can be renamed too: its Role stays what the workflow uses
    // A built-in worker's own name before any rename (LEAD, VOICE, IMPLEMENTER...).
    public static string DefaultTitle(string role) => role == "planner" ? "LEAD" : role.ToUpperInvariant();
    // The worker tab whose settings the column shows (MainWindow.WorkerTabs.cs); a selected tab stays shown even when Hidden.
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    // Collapsed in the worker panel (MainWindow.RefreshCardVisibility: an implementer or reviewer not added).
    private bool _hidden;
    public bool Hidden { get => _hidden; set => Set(ref _hidden, value); }
    // The card groups (MainWindow.RefreshCardVisibility): LEAD and VOICE always on, the others helpers. The first helper
    // has a line before it in the Target agent track; helpers are a little fainter.
    private bool _groupStart;
    public bool GroupStart { get => _groupStart; set => Set(ref _groupStart, value); }
    private double _groupOpacity = 1;
    public double GroupOpacity { get => _groupOpacity; set => Set(ref _groupOpacity, value); }
    // Display name, weights and quantization of the assigned model (custom workers keep these in settings).
    public string? ModelId { get; set; }
    public string? ModelVariant { get; set; }
    // Custom workers' settings (kind, prompt, sampling, model path); written back by MainWindow.CurrentWorkers.
    public WorkerSetting Config { get; set; } = new();
    // Why the orchestrator would ignore this custom worker (null = fine); refreshed by MainWindow.RefreshSetupProblems.
    private string? _setupProblem;
    public string? SetupProblem { get => _setupProblem; set { if (_setupProblem != value) { _setupProblem = value; Raise(nameof(SetupProblem)); Raise(nameof(HasSetupProblem)); Raise(nameof(SetupTip)); Raise(nameof(TabTip)); } } }
    public bool HasSetupProblem => _setupProblem is not null;
    public string SetupTip => $"The orchestrator will skip this worker: {_setupProblem}";
    public string ModelName { get => _modelName; private set => Set(ref _modelName, value); }
    public string Weights { get => _weights; private set => Set(ref _weights, value); }
    public string Quant { get => _quant; private set => Set(ref _quant, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public string TokensPerSec { get => _tps; private set => Set(ref _tps, value); }
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }
    public string TurnTotal => (_bankedPrompt + _bankedCompletion + _livePrompt + _liveCompletion).ToString("N0");
    public string TurnDetail => $"↑ {_bankedPrompt + _livePrompt:N0} prompt   ↓ {_bankedCompletion + _liveCompletion:N0} generated";
    // Tokens this worker used in the last completed task ("—" before one completes); unchanged while the next task runs.
    public string TaskTokens => _taskTokens?.ToString("N0") ?? "—";
    // Compact forms for the worker tab (1.5k, 2M); the full numbers are in its tooltip.
    public string TaskTokensShort => _taskTokens is { } t ? Compact(t) : "—";
    public string TurnTotalShort => Compact(_bankedPrompt + _bankedCompletion + _livePrompt + _liveCompletion);
    // The Target agent segment's tip: what the old worker tab showed (the segment itself is the dot and the title).
    public string TabTip => string.Join("\n", new[] { Title, HasCovers ? "Covers " + Covers : "", FollowsMain ? "Same as LEAD" : "", ModelName,
        HasSetupProblem ? "⚠ Setup incomplete" : "", TokensPerSec, $"Last task: {TaskTokens} tokens · this turn: {TurnTotal} tokens" }.Where(s => s.Length > 0));
    private static string Compact(long n) => n switch
    {
        < 1000 => n.ToString(),
        < 1_000_000 => (n / 1000.0).ToString("0.#") + "k",
        _ => (n / 1_000_000.0).ToString("0.#") + "M",
    };
    private long _taskSum; // usage-confirmed tokens since task_start: what the turn totals settle on, never live estimates
    private long? _taskTokens;

    public void BeginTask() => _taskSum = 0;

    public void EndTask()
    {
        _taskTokens = _taskSum;
        Raise(nameof(TaskTokens));
        Raise(nameof(TaskTokensShort));
        Raise(nameof(TabTip));
    }

    public void SetModel(LauncherLogic.ModelInfo info)
    {
        ModelName = info.Name;
        Weights = info.Weights;
        Quant = info.Quant;
    }

    public void BeginTurn()
    {
        _bankedPrompt = _bankedCompletion = _livePrompt = _liveCompletion = 0;
        _recent.Clear();
        TokensPerSec = "—";
        NotifyTotals();
    }

    // A finished model call: its own numbers replace whatever the live poller had estimated.
    public void AddUsage(long prompt, long completion, double tps)
    {
        _bankedPrompt += prompt;
        _bankedCompletion += completion;
        _taskSum += prompt + completion;
        _livePrompt = _liveCompletion = 0;
        _recent.Clear();
        if (tps > 0)
            TokensPerSec = FormatRate(tps);
        NotifyTotals();
    }

    // llama-server's live row for the call that is running right now.
    public void SetLive(long prompt, long completion, double? decodeTps, double? promptTps)
    {
        _livePrompt = prompt;
        if (_liveCompletion > 0) // streamed deltas are counted exactly; the monitor only supplies the prompt side
        {
            NotifyTotals();
            return;
        }
        _liveCompletion = completion;
        if (decodeTps > 0)
            TokensPerSec = FormatRate(decodeTps.Value);
        else if (promptTps > 0)
            TokensPerSec = $"Prompt: {promptTps.Value:N0} tok/s";
        NotifyTotals();
    }

    // Streamed delta chunks (about one token each) since the last usage event; the rate uses a ~1 s sliding window.
    public long LiveCompletion => _liveCompletion;

    public void AddDeltas(int count, long nowMs)
    {
        _liveCompletion += count;
        _recent.Enqueue((nowMs, count));
        while (_recent.Count > 1 && nowMs - _recent.Peek().Ms > WindowMs)
            _recent.Dequeue();
        var (first, firstCount) = _recent.Peek();
        if (nowMs > first) // the oldest batch only marks where the window starts
            TokensPerSec = FormatRate((_recent.Sum(r => (double)r.Count) - firstCount) * 1000.0 / (nowMs - first));
        NotifyTotals();
    }

    private const long WindowMs = 1000;
    private readonly Queue<(long Ms, int Count)> _recent = new();

    public void ClearLive()
    {
        _livePrompt = _liveCompletion = 0;
        _recent.Clear();
        NotifyTotals();
    }

    private static string FormatRate(double d) => (d >= 10 ? d.ToString("0.0") : d.ToString("0.00")) + " tok/s";

    private void NotifyTotals()
    {
        Raise(nameof(TurnTotal));
        Raise(nameof(TurnTotalShort));
        Raise(nameof(TabTip));
        Raise(nameof(TurnDetail));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        Raise(name!);
    }

    private void Raise(string name)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        if (name is nameof(Title) or nameof(ModelName) or nameof(TokensPerSec))
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(TabTip)));
    }
}

// Speech output: Voice is a built-in Kokoro name (Tts.Voices) or a CustomVoices name; WorkerVoices maps a worker role to one.
internal sealed class TtsSettings
{
    // The main voice; setting it sets Engine to the voice's ("cb:" = Chatterbox), so Engine follows wherever a voice is chosen.
    public string Voice { get => _voice; set { _voice = value; _engine = EngineOf(value); } }
    private string _voice = AgentOrchestrator.Tts.Default;
    // Which engine reads replies and calls (Text to Speech › Reading & playback): "kokoro" or "chatterbox"; a file without it takes the saved voice's.
    public string Engine { get => _engine ?? EngineOf(_voice); set => _engine = value; }
    private string? _engine;
    public string OtherVoice { get; set; } = ""; // the other engine's main voice, back when the engine is switched back
    public static string EngineOf(string voice) => voice.StartsWith(VoiceChoice.ChatterboxPrefix, StringComparison.OrdinalIgnoreCase) ? "chatterbox" : "kokoro";
    public string Model { get; set; } = "full"; // the Kokoro build: "full" (fp32) or "compact" (int8), TtsModels
    public double Speed { get; set; } = 1.0;
    public double Volume { get; set; } = 1.0;
    public int SentencePauseMs { get; set; } = 250;
    public string Device { get; set; } = ""; // the speaker by its Windows name (SpeechPlayer); "" = the Windows default
    public bool SkipCode { get; set; } = true;
    public bool ReadHeadings { get; set; } = true;
    public bool TableSummary { get; set; } = true;
    public bool ReadThinking { get; set; }
    public int MaxChars { get => _maxChars; set => _maxChars = Math.Clamp(value, 100, 100_000); } // a hand-edited file too
    private int _maxChars = 4000;
    public bool AutoRead { get; set; }
    public bool CallBargeIn { get; set; } // a call keeps listening while the model speaks, and the user's voice stops it (headphones)
    public Dictionary<string, string> WorkerVoices { get; set; } = new();
}

// A custom voice: built-in voice name -> weight (Tts.Weights normalises them to 1).
internal sealed class CustomVoice
{
    public string Name { get; set; } = "";
    public Dictionary<string, double> Mix { get; set; } = new();
}

// The Text to Speech tab's Studio: where MP3s are saved ("" = TtsStudio.DefaultFolder), their bitrate, open-after-export.
internal sealed class TtsStudioSettings
{
    public string Folder { get; set; } = "";
    public int Kbps { get; set; } = 192;
    public bool OpenAfter { get; set; }
}

internal sealed class AppSettings
{
    public TtsStudioSettings TtsStudio { get; set; } = new();
    // Worker cards in display order. Built-in workers keep their fixed title; their models live in the project's config.json.
    public List<WorkerSetting> Workers { get; set; } = new();
    // Settings > Models & Agents: "dual" (Lead + Reviewer: the lead does the work), "solo" (Lead only) or "tri" (Lead + Implementer + Reviewer). Settings
    // from before it: tri when the Implementer had been added through "+", else dual (Load).
    public string WorkflowMode { get; set; } = "dual";
    // The built-in roles the workflow shows; a role not in it runs as the planner ("same_as": "planner").
    [JsonIgnore]
    public List<string> AddedRoles => WorkflowMode switch { "tri" => ["implementer", "reviewer"], "solo" => [], "tandem" => [Tandem.Partner], _ => ["reviewer"] };
    // Settings files from before WorkflowMode: the built-in roles added through "+". Read once by Load, never written.
    [JsonPropertyName("AddedRoles"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? OldAddedRoles { get; set; }
    // The one-time move to AddedRoles (MainWindow.MigrateRoles) has run; a new user's settings start with it done.
    public bool RolesMigrated { get; set; }
    // Named worker sets, global across projects.
    public List<WorkerPreset> Presets { get; set; } = new();
    // Named sets of Model settings option fields (ModelOptions keys), global across workers.
    public List<ModelPreset> ModelPresets { get; set; } = new();
    public string Theme { get; set; } = "Graphite"; // its default accent is light gray (Silver)
    public Dictionary<string, string> ThemeAccents { get; set; } = new();
    public double DetailsWidth { get; set; } = 340;
    public bool PromptsExpanded { get; set; } // the worker settings' system prompts show (collapsed by default)
    public bool ChatPromptCollapsed { get; set; } // the worker settings' SYSTEM PROMPT (CHAT) folded
    public bool ModelSettingsCollapsed { get; set; } // the worker settings' SETTINGS groups folded
    public bool ModelAdvanced { get; set; } // the worker settings' Advanced switch: the Memory, Speed, Output and Server groups
    public string LastProject { get; set; } = "";
    public bool Once { get; set; } = true;
    public string SelectedWorker { get; set; } = ""; // the worker tab shown in the details column ("" = the first)
    public bool SidebarCollapsed { get; set; }
    public bool TodoCollapsed { get; set; } // the to-do cards over the message boxes show only the current item (MainWindow.Todo.cs)
    // Every video player's volume (0-1, the level kept while muted) and mute: chat videos and the Video Generation tab (Markdown.VolumeButton).
    public double VideoVolume { get; set; } = 1.0;
    public bool VideoMuted { get; set; }
    // The sidebar's section headers (MODEL CONTROL, CHAT, ...) the user collapsed; empty = all expanded. (SidebarCollapsed is the whole sidebar.)
    public List<string> SidebarSectionsCollapsed { get; set; } = new();
    public bool Projects { get; set; } = true; // Settings: off hides + New Project, the PROJECTS section and every project control (projects stay saved)
    // The sidebar's profile: a display name ("" = the Windows user name) and the picture copied into the data folder.
    public string ProfileName { get; set; } = "";
    public string ProfilePicture { get; set; } = "";
    public DateTime ProfileChanged { get; set; } // UTC, when the name or picture was last edited here or taken from another PC
    // The Chat view's target worker id (it may delegate to the others). Older settings files' ChatMode / CodeMode / CodeWorker are
    // ignored on load.
    public string ChatWorker { get; set; } = "planner";
    // The worker last picked in Code's chip: a new Code conversation starts on it (each conversation keeps its own afterwards).
    public string CodeTalkWorker { get; set; } = "planner";
    // Thinking effort sent with Chat and Code messages: "" (the model's default), off, low, medium, high or max.
    public string ChatEffort { get; set; } = "";
    public string ActivePreset { get; set; } = "";     // the Code preset last applied or saved: "Save to current preset" overwrites it
    public string ActiveChatPreset { get; set; } = ""; // the same for Chat's presets
    public Dictionary<string, string> ActiveModelPresets { get; set; } = new(); // per worker id: the model preset it last applied or saved
    // true: chat models stay loaded until the app closes; false: each turn unloads the models it loaded.
    public bool ChatKeepLoaded { get; set; } = true;
    public DateTime? FeedsFetchedUtc { get; set; } // the knowledge feeds' last fetch (MainWindow.LearningPages.cs: again after 24 hours)
    public string FeedsSyncedHost { get; set; } = ""; // a connected PC: the primary PC its own feeds were first merged into (MainWindow.FeedSync.cs)
    // After a Chat reply the model suggests the user's next message (gray in the empty box, Tab fills it).
    public bool SuggestNext { get; set; } = true;
    // Several models at once (the engine's AGENT_ORCHESTRATOR_MULTI_MODEL): "never" (loading one unloads the other), "fit"
    // (side by side while they fit in free GPU memory, the oldest unloaded first) or "always" (the rest spills into RAM).
    public string MultiModel { get; set; } = "never";
    // Chat and Code conversations (messages and the message box) at a readable width in the middle of the column.
    public bool CenterChat { get; set; } = true;
    // Replies' and messages' text: "compact" (the denser layout), "comfortable" or "large" (ChatGPT-like spacing).
    public string ReadingSize { get; set; } = "comfortable";
    // How many emoji the models put in replies (an instruction the engine adds): "none", "less", "standard" or "more".
    public string Emoji { get; set; } = "standard";
    // Code's Reviewer chip (Review every turn): the Reviewer checks each Code turn at its end (orchestrator.reviewed_turn).
    public bool ReviewEveryTurn { get; set; }
    // The toggle beside CHAT and CODE: off, each run of a reply's thinking and tool steps folds into one THINKING row.
    public bool ViewThinking { get; set; } = true;
    // Chat's own agent details: the agents its column shows besides LEAD (roles or custom worker ids; none by default) and
    // its own presets. The agents' models and settings are the same as Code's.
    public List<string> ChatCards { get; set; } = new();
    public List<WorkerPreset> ChatPresets { get; set; } = new();
    // Where a link in a reply opens: "" (ask on the first click), "app" (the in-app browser) or "default" (the system's).
    public string LinkOpen { get; set; } = "";
    // The most browser tabs the model opens on its own (Follow the model): 3 to 10; 0 = unlimited. The user's own are extra.
    public int FollowTabs { get; set; } = 5;
    public double StatsHeight { get; set; } = 380; // the server stats panel's height (its top edge drags it)
    public bool ShowFooterPath { get; set; } = true; // the status bar's folder path (the eye beside it hides it)
    public bool HideSettingHints { get; set; } // the Settings window shows only each setting's title and control, not its description
    // Centered conversations: the context ring keeps its card open beside the conversation until clicked again.
    public bool ContextPinned { get; set; }
    public bool ContextPercent { get; set; } // the Context card shows the used share as a number beside its ring
    // The in-app browser: open in the right column, its last page, and whether it opens the pages the model reads.
    public bool BrowserOpen { get; set; }
    public string BrowserUrl { get; set; } = "";
    public bool BrowserFollow { get; set; } = true;
    public bool BrowserInput { get; set; } = true; // the model may click, type, scroll and press keys in the browser (MainWindow.BrowserInput.cs)
    // Computer use (Options > General, MainWindow.Computer.cs): the lead may drive one window of an approved application
    // with the real mouse and keyboard. Off by default; ComputerApps are the approved programs' full .exe paths.
    public bool ComputerUse { get; set; }
    public List<string> ComputerApps { get; set; } = new();
    public string ModelsFolder { get; set; } = ""; // searched for GGUF files besides the Hugging Face cache; "" = none
    // Who runs a Code turn's agent loop: "" (the built-in engine) or "pi" (Pi from <data>\pi, LauncherLogic.PiCli).
    public string CodeEngine { get; set; } = "";
    // Whether sandboxed model commands (run_command) may use the network without asking; off: each use is approved.
    public bool SandboxNetwork { get; set; }
    // Full access: model commands (run_command) run as the user with no sandbox; CommandPermissions still decides when they ask.
    public bool FullAccess { get; set; }
    // Unused: Full access now also gives Super access (the file tools on every drive except System32); kept so old settings files still load.
    public bool SuperAccess { get; set; }
    public bool RemoteHelpShown { get; set; } // the Remote API page's "Create an API key" popup showed once (MainWindow.RemoteApi.cs)
    public bool StoryboardHelpShown { get; set; } // the Storyboard's guide opened by itself once (MainWindow.Storyboard.cs)
    public string HubSort { get; set; } = "trending"; // the Model Hub's sort (HubLogic.Sorts id)
    public bool HubOnlyFit { get; set; } // unused (replaced by HubFitsGpu); kept so older settings files still load
    public bool HubFitsGpu { get; set; } // the Model Hub hides models whose smallest weights are larger than the GPU's memory
    public int HubKinds { get; set; } = 1; // the Model Hub's model types (HubLogic.HubKind flags); 1 = Text & vision
    public List<string> HubBrands { get; set; } = new(); // the Model Hub's brand filter (HubBrand keys, "other"); empty = all
    public string HubDownloadFolder { get; set; } = ""; // where the Model Hub saves (root\<repo name>\<file>); "" = the Hugging Face cache
    public List<string> RemoteFavorites { get; set; } = new(); // the Remote API page's starred models, "<service id>|<model id>", in the order starred
    public Dictionary<string, double> LoadSeconds { get; set; } = new(); // how long Load models last took per role: its bar's pace
    public List<string> LocalFavorites { get; set; } = new(); // local models starred in Model Settings' model list (their labels), in the order starred
    // The phone app over Tailscale (WebServer.cs, MainWindow.WebApp.cs): its server on 127.0.0.1:WebAppPort (the next free port
    // when taken), published on the tailnet by `tailscale serve`. On: the user's choice, kept while Tailscale is not ready.
    public bool WebAppOn { get; set; }
    public int WebAppPort { get; set; } = 8790;
    // Ponytail (prompts/ponytail.txt) added after every model's system prompt: "" (off), lite, full or ultra (/ponytail).
    public string Ponytail { get; set; } = "";
    // Text to Speech › Dictation: the microphone dictation listens to, by its Windows name (Speech.DeviceNumber); "" = the Windows default.
    public string Microphone { get; set; } = "";
    // A call's microphone (the button left of the call button): "open" (heard whenever it listens) or "hotkey" (only while
    // PushToTalkKey is held), and that key (Settings > Controls), as MainWindow.FormatKeyCombo writes it.
    public string CallMicMode { get; set; } = "open";
    public string PushToTalkKey { get; set; } = "F8";
    // Text to Speech › Reading & playback (Tts.cs, SpeechText.cs): the reading voice and rules, and the saved custom blends.
    public TtsSettings Tts { get; set; } = new();
    public List<CustomVoice> CustomVoices { get; set; } = new();
    // Text to Speech › Voices › Chatterbox voices (MainWindow.ChatterboxVoices.cs); chosen anywhere a voice name is stored as "cb:" + Name.
    public List<ChatterboxVoice> ChatterboxVoices { get; set; } = [];
    public bool DeletePermanently { get; set; } // General's "Deleted files go to": false = Recycle Bin, true = Delete permanently (MediaFiles.cs)
    public bool NotifyWhenDone { get; set; } // a desktop notification when a reply or project run finishes (MainWindow.Notify.cs)
    public string CommandPermissions { get; set; } = "safe"; // run_command: "ask", "safe" or "all" (the Code composer's permissions dropup)
    // Window position and size in device-independent pixels; null until the window has been closed once.
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }

    public string LastConversation { get; set; } = ""; // the Code conversation open at exit, reopened at startup

    // The composer's extras (Chat and Code): web search, utilities, and the skills turned on (folder names under SkillsRoot).
    public bool UseSearch { get; set; }
    public bool UseResearch { get; set; } // Chat only: Research mode (the request's "research"); on, it also sends search
    public bool UseVision { get; set; } = true; // off: no image or screenshot reaches a model (the request's "vision")
    public bool RepeatGuard { get; set; } = true; // the model picker's Repeat guard (the request's "repeat_guard"); off: the engine lets a tool call repeat
    public bool UseTools { get; set; }
    public List<string> Skills { get; set; } = new();
    // The skills bundled with the app start on; these are the ones the user switched off (folder names). A newly bundled skill is on.
    public List<string> SkillsOff { get; set; } = new();
    public static string SkillsRoot => Path.Combine(DataRoot, "skills");
    // A connected PC: the primary PC its own skills were first merged into, and each user skill's content hash as both PCs last
    // agreed on it (folder name: hash), which tells an edit or delete here from one there (MainWindow.SkillSync.cs).
    public string SkillsSyncedHost { get; set; } = "";
    public Dictionary<string, string> SkillsSynced { get; set; } = new();
    public ImageSettings ImageGen { get; set; } = new(); // the Images page's last-used settings (MainWindow.ImageGen.cs)
    public VideoGenSettings VideoGen { get; set; } = new(); // the Video Generation tab's last-used settings (VideoGen.cs)
    // The composer's Image Gen, always on once a model is chosen: the chat model may call generate_image (the request's "image_gen",
    // MainWindow.ImageGen.cs AnswerImageAsync). ChatImage: the chat's own image model (RecipeId/LocalModel, SharedModel or RemoteModel, as on the page) and size (Aspect, the
    // Width/Height boxes, SizeUnlocked); nothing else of it is read. ImageKeepBoth: the image model stays loaded beside the chat model.
    public ImageSettings ChatImage { get; set; } = new() { RecipeId = "" }; // "": no model chosen yet (ImageGen.ChatModel null), so nothing downloads unasked
    public bool ImageKeepBoth { get; set; }
    public int ChatImageSteps { get; set; } // the chip's Steps box: the chat's sampling steps, 0 = the model's own (ImageGen.ChatRun)
    public Dictionary<string, ImageFile> ImageQuants { get; set; } = []; // recipe id -> the quant picked for its main model (ImageGen.SetQuant)
    public Dictionary<string, Dictionary<string, string>> ImageParts { get; set; } = []; // recipe id -> part flag (--llm, --lora-model-dir) -> the file picked for it (ImageGen.Paths' picks)
    public List<string> ImageLoraOff { get; set; } = []; // recipe ids whose Turbo LoRA switch is off (ImageRecipe.Turbo); on by default
    public Dictionary<string, double> ImageLoraStrength { get; set; } = []; // recipe id -> its turbo LoRA's strength on the Images page (ImageSettings.LoraStrength); absent = 1
    public Dictionary<string, List<LoraPick>> ImageLoras { get; set; } = []; // recipe id -> the LoRA slots picked on the Images page, in order (ImageSettings.Loras); absent = none
    // Settings files from 1e7a979: one Extra LoRA (and its strength) per recipe. Read once by Parse into ImageLoras' slot 1, never written.
    [JsonPropertyName("ImageExtraLora"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? OldExtraLora { get; set; }
    [JsonPropertyName("ImageExtraLoraStrength"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, double>? OldExtraLoraStrength { get; set; }
    public bool ImageHideMissing { get; set; } // the chat's Image Gen chip: models not downloaded are left out (the current pick stays); the Images page always leaves them out
    public string ImageModelsFolder { get; set; } = ""; // the folders of image models already on this PC, joined by ';'; "" = the Hugging Face cache
    public string ImageDownloadFolder { get; set; } = ""; // where image models download (ImageGen.ModelsRoot); "" = <data>\image-models
    // Settings > Connections > Share models (MainWindow.Share.cs, ModelShare.cs). ShareModels: this PC serves its models on its
    // Tailscale address. ShareHost: on the other PC, the primary PC's Tailscale IPv4 while connected ("" = not). Keys: ApiKeys.
    public bool ShareModels { get; set; }
    // Settings > Connections > Local API for my apps (MainWindow.LocalApi.cs): 127.0.0.1:LocalApiPort for this PC's own programs; the port is settings.json only.
    public bool LocalApi { get; set; }
    public int LocalApiPort { get; set; } = 8830;
    public string ShareHost { get; set; } = "";
    // The mode this PC runs in (Profiles.cs): "local", "synced" or "remote"; "" = not decided yet (MainWindow sets it once with Profiles.Decide).
    public string SyncMode { get; set; } = "";
    // Settings > Connections > Remote mode (MainWindow.Modes.cs): off hides Remote from this PC's mode switch. Device-only.
    public bool RemoteMode { get; set; } = true;
    // Settings > Security > Password (FileAccessLock.cs, MainWindow.FileAccess.cs): its PBKDF2-SHA256 hash and salt,
    // base64; null = no password, so the web app's file routes answer NoPassword. Device-only, never synced.
    public string? FilePasswordHash { get; set; }
    public string? FilePasswordSalt { get; set; }
    // The web app lock (MainWindow.FileAccess.cs): on, every web app route but WebLockGate's exempt ones asks for the token that
    // the password or the PIN (4-8 digits; its hash and salt as the password's) unlocks. Device-only, never synced.
    public bool WebLock { get; set; }
    public string? PinHash { get; set; }
    public string? PinSalt { get; set; }
    // Start Strata (Strata.cs): its CLI ("" = strata.cmd on PATH, else the default install) and profile ("" = the first in `strata profile list`).
    public string StrataCommand { get; set; } = "";
    public string StrataProfile { get; set; } = "";
    // Its STRATA_DATA_DIR ("" = the folder above the install's terminal\), launch preset ("" = "Best Speed", else the first saved
    // one) and the Start Strata window's last choices (as dist/Strata.bat: both on).
    public string StrataDataDir { get; set; } = "";
    public string StrataPreset { get; set; } = "";
    public bool StrataVision { get; set; } = true;
    public bool StrataProjection { get; set; } = true;
    public int StrataContext { get; set; } = Strata.DefaultContext; // tokens; Strata's own default, 128k
    public Dictionary<string, string> StrataEngine { get; set; } = []; // the Engine rows (Strata.EngineOptions) by key; missing = the launch preset's own
    public string StrataModel { get; set; } = ""; // the Model row (a Strata.Models value); "" = the launch preset's own
    // The popover's saved choices (each PC its own: they only fill the controls) and the last picked one's name ("" = Custom).
    public List<StrataUserPreset> StrataPresets { get; set; } = [];
    public string StrataUserPreset { get; set; } = "";
    public List<string> FavoriteSkills { get; set; } = []; // skill names starred on the Skills page (any case)
    public bool SlashFavoritesOnly { get; set; } // the "/" list's Show Favorites: only starred skills (commands always show)
    public string StrataProjectionFile { get; set; } = ""; // Projection on: this vector (.gguf) in place of the install's, while it exists; "" = the install's
    // Start Basalt (Basalt.cs): its exe ("" = basalt.exe on PATH, else the default build), the folder searched for packs ("" =
    // Basalt.DefaultModelsDir), the last chosen pack (full path) and the popover's last choices. OneAtATime: Replies at once,
    // true = Single (--max-running 1), false = Multi (--max-running 5, chats reply side by side).
    public string BasaltExe { get; set; } = "";
    public string BasaltModelsDir { get; set; } = "";
    public string BasaltPack { get; set; } = "";
    public bool BasaltVision { get; set; } = true;
    public bool BasaltUncensored { get; set; } // Flash Next's refusal direction on (Basalt.RefusalFile): the popover's Uncensored
    public int BasaltContext { get; set; } = Strata.DefaultContext;
    public bool BasaltOneAtATime { get; set; } = true;
    public int BasaltPort { get; set; } = Basalt.DefaultPort;
    // The last start's --kv and --spec (0 = left out), the saved presets and the last chosen one's name ("" = Custom).
    public string BasaltKv { get; set; } = "int8";
    public int BasaltSpec { get; set; } = 4;
    public int BasaltRamReserve { get; set; } = Basalt.DefaultRamReserve;
    public int BasaltKvResident { get; set; }
    public int BasaltResidentGib { get; set; }
    public int BasaltVramReserve { get; set; }
    public string BasaltPleIo { get; set; } = "direct"; // BasaltPreset's 0.7.3 options, the popover's last choices
    public string BasaltDrafter { get; set; } = "";
    public bool BasaltLearnPlacement { get; set; }
    public bool BasaltRelaxedDrafting { get; set; }
    public List<BasaltPreset> BasaltPresets { get; set; } = [];
    public List<string> RemovedEngineWorkers { get; set; } = []; // "basalt"/"strata": the user removed that engine's worker, so it is not made again
    public string BasaltPreset { get; set; } = "";
    // The Tandem workflow (Tandem.cs): Automatic swaps (off: a stuck Lead is only reported), the Chat's Partner pick (its Lead is
    // ChatWorker), and each agent's Start with Basalt / Strata by agent id. TandemNextDeep: the picker's "Next message: Partner",
    // for one turn; not kept across restarts.
    public bool TandemAuto { get; set; } = true;
    public string ChatPartner { get; set; } = Tandem.Partner;
    // The chat box picker's helper-role picks: "reviewer"/"implementer" -> the agent that plays it (absent: the role's own worker)
    public Dictionary<string, string> RoleAgents { get; set; } = [];
    public Dictionary<string, StartWith> StartWith { get; set; } = [];
    [JsonIgnore]
    public bool TandemNextDeep { get; set; }

    // The launcher's data folder (settings, conversations, worker config): %APPDATA%\Y-LAI Lab, or the old Agent Orchestrator
    // folder until it has moved (AppRename). AGENT_ORCHESTRATOR_DATA redirects it (used by UI tests so real data stays untouched).
    public static string DataRoot => AppRename.DataFolder(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA"), Directory.Exists);

    // One conversation view: a chat until it works in a folder (then a Code conversation), and the sidebar's Chat and Code sections.
    public const bool Unified = true;

    internal static string FilePath => Path.Combine(DataRoot, "settings.json");

    public static AppSettings Load()
    {
        if (!File.Exists(FilePath))
            return new() { RolesMigrated = true, WorkflowMode = "solo" }; // a new user: nothing to migrate, and Lead only
        try
        {
            return Parse(File.ReadAllText(FilePath));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new() { LoadFailed = true }; }
    }

    // settings.json's text, migrated. Members of removed settings (Remote access's, ShareNetwork) are ignored, as any unknown
    // member is; a primary PC host that is not a Tailscale IP (an old connection code) is dropped.
    internal static AppSettings Parse(string json)
    {
        var settings = JsonSerializer.Deserialize<AppSettings>(json) ?? new();
        if (settings.OldAddedRoles is { } old)
            (settings.WorkflowMode, settings.OldAddedRoles) = (old.Contains("implementer") ? "tri" : "dual", null);
        foreach (var (id, file) in settings.OldExtraLora ?? [])
            if (file.Length > 0)
                settings.ImageLoras.TryAdd(id, [new(file, settings.OldExtraLoraStrength?.GetValueOrDefault(id, 0.8) ?? 0.8)]);
        (settings.OldExtraLora, settings.OldExtraLoraStrength) = (null, null);
        // the removed COMPACTOR worker (compaction runs on the chat's own model): its keyed settings go (its card is never loaded)
        settings.ActiveModelPresets.Remove("compactor");
        settings.LoadSeconds.Remove("compactor");
        settings.ChatCards.Remove("compactor");
        if (!ModelShare.IsTailscaleHost(settings.ShareHost))
            settings.ShareHost = "";
        // An old Strata bug filed a user preset's name as the launch preset (StrataPreset): back where it belongs.
        if (settings.StrataPreset.Length > 0 && settings.StrataPresets.Any(p => p.Name == settings.StrataPreset))
        {
            if (settings.StrataUserPreset.Length == 0)
                settings.StrataUserPreset = settings.StrataPreset;
            settings.StrataPreset = "";
        }
        return settings;
    }

    // settings.json exists but could not be read (locked, unreadable, bad JSON): these are defaults, so Save never
    // writes them over the user's file.
    [JsonIgnore]
    public bool LoadFailed { get; private init; }

    // A mode switch (MainWindow.Modes.cs) wrote the next settings.json itself: these, still held by the closing window, never save over it.
    [JsonIgnore]
    internal bool Frozen { get; set; }

    public void Save() => TrySave();

    // After each successful write of settings.json (MainWindow.SyncApply.cs records the change for Synced mode).
    public event Action? Saved;

    // True when settings.json was written: false when it could not be (locked, no permission) or must not be (LoadFailed, Frozen).
    internal bool TrySave()
    {
        if (LoadFailed || Frozen)
            return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this));
            File.Move(FilePath + ".tmp", FilePath, overwrite: true);
            Saved?.Invoke();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

internal sealed class WorkerSetting
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public bool Custom { get; set; }
    public string? ModelId { get; set; }      // custom workers only
    public string? ModelVariant { get; set; } // custom workers only
    // Custom workers only. ModelPath/ModelExpected rebuild auto_load.model_path and expected_model_contains
    // (ModelId is the display name, ModelVariant the gguf_variant).
    public string? ModelPath { get; set; }
    public string? ModelExpected { get; set; }
    public string? GgufFile { get; set; } // auto_load.gguf_file: a llama.cpp model file outside the Hugging Face cache
    // Start with Basalt/Strata as it applies now (Tandem.StartSettings' Label; null: off). Not saved: CurrentWorkers sets it.
    // Such a worker has its model there: the request's role_remote points the engine at that server.
    [JsonIgnore] public string? StartLabel { get; set; }
    public LauncherLogic.RemoteRole? Remote { get; set; } // custom workers only: a remote API model (the Remote API page) instead of ModelPath
    // Custom workers only, while Remote is set: the local ModelId and ModelVariant it had, which Switch to Local restores.
    public string? LocalModelId { get; set; }
    public string? LocalModelVariant { get; set; }
    public string Kind { get; set; } = "specialist"; // "specialist" | "reviewer"
    public string Description { get; set; } = "";
    public string SystemPrompt { get; set; } = "";
    public string Purpose { get; set; } = ""; // a Purposes id; "" = Default (also when absent in older settings.json)
    // The model's GGUF header sampling values, keys as in the header ("general.sampling.temp" ...), so config.json can be
    // written without reopening the GGUF. Set when the model is assigned.
    public Dictionary<string, string> ModelSampling { get; set; } = new();
    // Same text form as the built-in Settings dialog; "" = inherit the Implementer's value.
    public string Temperature { get; set; } = "";
    public string MaxTokens { get; set; } = "";
    public string RepetitionPenalty { get; set; } = "";
    public string ReasoningBudget { get; set; } = "";
    public string ContextLength { get; set; } = "";
    public string Thinking { get; set; } = "Auto";
    // The Model settings window's fields (ModelOptions table keys; only non-empty ones). Supersedes the six above.
    public Dictionary<string, string> ModelOptions { get; set; } = new();
    // The Model settings lock (its padlock): while set, nothing may change this worker's model settings; it still runs.
    // Absent in older settings.json: unlocked.
    public bool Locked { get; set; }
    internal const string LockedText = "This worker is locked";

    public WorkerSetting Clone()
    {
        var copy = (WorkerSetting)MemberwiseClone();
        copy.ModelOptions = new Dictionary<string, string>(ModelOptions);
        copy.ModelSampling = new Dictionary<string, string>(ModelSampling);
        return copy;
    }

    // A worker saved before the lock existed loads unlocked; a locked one stays locked through a load and a Clone.
    internal static void SelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("WorkerSetting: " + what);
        }
        var old = AppSettings.Parse("""{"Workers":[{"Id":"planner","Title":"LEAD"}]}""").Workers;
        Check(old.Count == 1 && !old[0].Locked, "a worker without Locked loads unlocked");
        var locked = AppSettings.Parse("""{"Workers":[{"Id":"planner","Locked":true}]}""").Workers;
        Check(locked.Count == 1 && locked[0].Locked && locked[0].Clone().Locked, "a locked worker loads and clones locked");
    }
}

internal sealed class ModelPreset
{
    public string Name { get; set; } = "";
    public Dictionary<string, string> Options { get; set; } = new();
    public string SystemPrompt { get; set; } = ""; // "" = none stored (blank, or the worker kind's default when saved)
    // The model it was saved for (the picker's name for it): presets list only for that model, whatever the role.
    // "" = saved before presets had a model: listed for every model.
    public string Model { get; set; } = "";
    // The quantization of that model it was saved with ("IQ3_S"); "" = any (saved before presets kept it, or none known).
    public string Quant { get; set; } = "";
}

// A named Basalt start (the popover's Preset): the pack (full path) and the serve choices.
internal sealed class BasaltPreset
{
    public string Name { get; set; } = "";
    public string Pack { get; set; } = "";
    public int Context { get; set; } = Strata.DefaultContext;
    public string Kv { get; set; } = "int8";
    public int Spec { get; set; } = 4;
    public bool Vision { get; set; } = true;
    public bool Uncensored { get; set; } // the refusal direction on (Flash Next only); false in a preset saved before it
    public bool OneAtATime { get; set; } = true;
    public int RamReserve { get; set; } = Basalt.DefaultRamReserve; // --ram-reserve-mib (0: the guard off)
    public int KvResident { get; set; } // --kv-resident (0: left out)
    public int ResidentGib { get; set; } // --resident-budget-gib (0: left out)
    public int VramReserve { get; set; } // --vram-reserve-mib: VRAM kept free beside the model (0: left out, the engine's 700)
    // Basalt 0.7.3's per-family options (Basalt.ServeArgs passes them only to a pack that takes them); a preset saved before them
    // loads with these defaults
    public string PleIo { get; set; } = "direct"; // Table I/O: --ple-io ram, else left out
    public string Drafter { get; set; } = ""; // --drafter dflash2|mtp|dmtp ("": left out)
    public bool LearnPlacement { get; set; } // --expert-profile-save (Flash Next)
    public bool RelaxedDrafting { get; set; } // --relaxed-drafting true (Flash Next)
}

// A named Strata start (the popover's Preset): the toggles and the context. Not StrataPreset, the `strata launch` preset.
internal sealed class StrataUserPreset
{
    public string Name { get; set; } = "";
    public bool Vision { get; set; } = true;
    public bool Projection { get; set; } = true;
    public int Context { get; set; } = Strata.DefaultContext;
    public Dictionary<string, string> Engine { get; set; } = []; // as AppSettings.StrataEngine
    public string Model { get; set; } = ""; // as AppSettings.StrataModel
}

// A named snapshot of the worker cards plus each built-in role's roles.<role> object from the project's config.json.
internal sealed class WorkerPreset
{
    public string Name { get; set; } = "";
    public List<WorkerSetting> Workers { get; set; } = new();
    public Dictionary<string, string> Roles { get; set; } = new(); // built-in role -> its config.json object as JSON; empty when saved without a project config
    // config.json task_limits as JSON; "{}" = none set (the defaults); null = saved without a project config, or before presets carried it.
    public string? TaskLimits { get; set; }
    // A Chat preset (AppSettings.ChatPresets): the agents Chat shows besides LEAD. null: a Code preset.
    public List<string>? ChatCards { get; set; }
}
