using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AgentOrchestrator;

// One reply's state: a ChatTurn per RunTurn (a re-run keeps its turn's). The old field names are properties of the current
// turn (_cur), so the code that handles a reply reads them as before; whatever handles one reply sets _cur to it first
// (RunTurn after each await). One turn runs at a time today (RunTurn's _chatBusy gate), so _cur is always it.
public partial class MainWindow
{
    private sealed class ChatTurn
    {
        public bool Busy; // its reply is running (SetChatBusy)
        public readonly ConcurrentQueue<string> Lines = new(); // its engine's output, applied by the pump (DrainLines)
        public Conversation Conv = null!; // _turn
        public ChatReply? Reply;
        public Process? Process;
        public bool StopRequested, Completed;
        public string? Error, Folder, RequestFile, TempFolder;
        public string? PendingUser;
        public DateTimeOffset PendingUserTime;
        public List<string> UserImages = new(), Shots = new();
        public string? PendingShot;
        public readonly List<(string Said, string Text, DateTimeOffset Time, List<string> Images)> Steered = new();
        public readonly Dictionary<string, (QueuedMessage Item, string Text, List<string> Images)> Steering = new();
        public bool Steers;
        public string Worker = "", Role = "";
        public string? Loading, Title, RerunTool, ActiveRole;
        public DateTime Began;
        public long PendingSaved;
        public (string Lead, string Partner)? TandemPair;
        public readonly List<StreamBlock> Closed = new();
        public readonly Dictionary<string, CallLive> CallLive = new();
        public readonly StringBuilder ToolArgs = new();
        public StreamBlock? ToolBlock; // the code its streaming tool call is writing (ShowToolCall)
        public int ToolShown;
        public DispatcherTimer? CommandTimer;
        public double QuietSince;
        public string QuietTool = "";
        public (TextBlock Line, string Saved, string Shown)? QuietShown;
        public double LlamaProgressMs = double.MinValue;
        public TaskCompletionSource? Suggesting;
        public QueuedMessage? Interruption;
        public bool CodeStartRequested;
        public Dictionary<string, object>? Handoff; // super-handoff's answer (AskHandoff), sent as the request's handoff; null: not asked
        public (string Title, string Prompt, string Agent)? HandoffEvent; // its last chat_handoff (a re-run's replaces the one before)
        public bool TurnPicture; // _chatTurnPicture
        public long WaitingAlone; // its picture or video waits for the other replies (WaitAloneAsync): its place in line; 0: not waiting
        // its chat's view while parked off screen (ParkChatTurn)
        public Conversation? ParkedView;
        public ConversationStore.Conversation? ParkedConv;
        public ContextSnapshot? ParkedContext;
        public Dictionary<string, ContextSnapshot> ParkedContexts = new();
    }

    private ChatTurn _cur = new(); // the turn being handled; an idle placeholder before the first
    private readonly List<ChatTurn> _turns = new(); // the running ones
    private bool _busyHeld; // _chatBusy as a lock: models in use without a reply (dictation, loads, settings, ...)
    private readonly SemaphoreSlim _toolLane = new(1, 1); // the browser, the computer tool and approval prompts: one reply's call at a time

    private long _aloneLine; // the last place in line WaitAloneAsync gave

    // Multi: a reply's picture or video waits until it is the only reply running (what: "picture" or "video"), its status saying so.
    // Replies that are themselves waiting don't count: when every running reply waits, they go one at a time, in the order they
    // asked. False: the reply ended meanwhile. Single: never waits (one reply runs).
    private async Task<bool> WaitAloneAsync(Process? asker, string what)
    {
        if (TurnOf(asker) is not { } mine || _turns.Count(t => t.Busy) < 2)
            return true;
        mine.WaitingAlone = ++_aloneLine;
        try
        {
            SetChatStatus($"Waiting for other replies before the {what}…");
            while (TurnOf(asker) is not null && _turns.Any(t => t != mine && t.Busy && (t.WaitingAlone == 0 || t.WaitingAlone < mine.WaitingAlone)))
                await Task.Delay(250);
        }
        finally { mine.WaitingAlone = 0; }
        if (TurnOf(asker) is not { } turn)
            return false;
        Use(turn);
        SetChatStatus($"Making a {what}…");
        return true;
    }

    // The tool lane for asker's call, with asker's reply made current (another may have been while it waited). A free lane
    // (Single: always) is taken at once. False: the call waited behind another reply's, and meanwhile the reply (or run) that
    // asked ended: the lane is not held, and nothing may act for it.
    private async Task<bool> TakeLaneAsync(Process? asker)
    {
        if (!_toolLane.Wait(0))
        {
            var mine = TurnOf(asker);
            await _toolLane.WaitAsync();
            bool exited;
            try { exited = asker is { HasExited: true }; }
            catch (InvalidOperationException) { exited = true; }
            if (exited || mine is not null && TurnOf(asker) is null)
            {
                _toolLane.Release();
                return false;
            }
        }
        Use(TurnOf(asker) ?? _cur);
        return true;
    }

    private ChatTurn? TurnOf(Process? asker) => asker is null ? null : _turns.FirstOrDefault(t => t.Process == asker);
    private ChatTurn? TurnOf(Conversation c) => _turns.FirstOrDefault(t => t.Conv == c);
    private void Use(ChatTurn t) => _cur = t;
    // Live speed's turn: Multi, the shown view's own reply when it has one; otherwise the current one
    private ChatTurn PolledTurn() => MultiReplyOn && TurnOf(NavChat.IsChecked == true ? _chat : _code) is { } shown ? shown : _cur;

    internal Func<string, bool>? AlongsideWorkerHook; // --multi-reply-smoke: stands in for BasaltWorker in the gate

    // Multi: a reply in c on role can start while others run, each on Basalt, up to its slot count, with nothing else holding the
    // models (a project run, a load, a call, Remote, a picture or video or one waiting to go, Tandem/Dual/Tri).
    private bool CanRunAlongside(Conversation c, string role)
    {
        var basalt = AlongsideWorkerHook ?? BasaltWorker;
        return MultiReplyOn && BasaltSlots > 1 && basalt(role) && _turns.All(t => basalt(t.Role) && t.WaitingAlone == 0) && TurnOf(c) is null
            && !(c.IsCode && _turns.Any(t => t.Conv.IsCode)) && _settings.WorkflowMode == "solo" && !InCall && !InRemote
            && _process is null && _loadingRole is null && !ImageBusy && !VideoBusy && _turns.Count < BasaltSlots;
    }

    // Multi with every slot taken: a message to a conversation with no reply of its own waits ("Waiting for a free slot…").
    private bool WaitsForSlot(Conversation c) => MultiReplyOn && BasaltSlots > 1 && _turns.Count >= BasaltSlots && TurnOf(c) is null;

    // The saved conversations replies (and a project run) are using: none of them can be deleted meanwhile. RunningId for each
    // running turn, and the current one's as before (Multi: not one that ended while others run, unless a project run is going).
    private IReadOnlySet<string> RunningIds
    {
        get
        {
            var (prev, ids) = (_cur, new HashSet<string>());
            var withPrev = !MultiReplyOn || prev.Busy || _process is not null || _turns.Count == 0;
            foreach (var t in (withPrev ? _turns.Append(prev) : _turns).Distinct().ToList())
            {
                Use(t);
                if (RunningId is { } id)
                    ids.Add(id);
            }
            Use(prev);
            return ids;
        }
    }

    // The running turn using saved conversation id (null: none).
    private ChatTurn? TurnRunningIn(string id)
    {
        var prev = _cur;
        try { return _turns.FirstOrDefault(t => { Use(t); return RunningId == id; }); }
        finally { Use(prev); }
    }

    // read with id's own running reply current (Multi; the phone's per-conversation state), whichever turn was
    private T AsTurnIn<T>(string id, Func<T> read)
    {
        var prev = _cur;
        if (MultiReplyOn && TurnRunningIn(id) is { } own)
            Use(own);
        try { return read(); }
        finally { Use(prev); }
    }

    // a reply is running, or the lock is held
    private bool _chatBusy { get => _busyHeld || _turns.Any(t => t.Busy); set => _busyHeld = value; }

    private ConcurrentQueue<string> _lines => _cur.Lines;
    private Conversation _turn { get => _cur.Conv; set => _cur.Conv = value; }
    private ChatReply? _reply { get => _cur.Reply; set => _cur.Reply = value; }
    private Process? _chatProcess { get => _cur.Process; set => _cur.Process = value; }
    private bool _chatStopRequested { get => _cur.StopRequested; set => _cur.StopRequested = value; }
    private bool _turnCompleted { get => _cur.Completed; set => _cur.Completed = value; }
    private string? _chatError { get => _cur.Error; set => _cur.Error = value; }
    private string? _turnFolder { get => _cur.Folder; set => _cur.Folder = value; }
    private string? _chatRequestFile { get => _cur.RequestFile; set => _cur.RequestFile = value; }
    private string? _chatTempFolder { get => _cur.TempFolder; set => _cur.TempFolder = value; }
    private string? _pendingUser { get => _cur.PendingUser; set => _cur.PendingUser = value; }
    private DateTimeOffset _pendingUserTime { get => _cur.PendingUserTime; set => _cur.PendingUserTime = value; }
    private List<string> _turnUserImages { get => _cur.UserImages; set => _cur.UserImages = value; }
    private List<string> _turnShots { get => _cur.Shots; set => _cur.Shots = value; }
    private string? _pendingShot { get => _cur.PendingShot; set => _cur.PendingShot = value; }
    private List<(string Said, string Text, DateTimeOffset Time, List<string> Images)> _steered => _cur.Steered;
    private Dictionary<string, (QueuedMessage Item, string Text, List<string> Images)> _steering => _cur.Steering;
    private bool _turnSteers { get => _cur.Steers; set => _cur.Steers = value; }
    private string _turnWorker { get => _cur.Worker; set => _cur.Worker = value; }
    private string _turnRole { get => _cur.Role; set => _cur.Role = value; }
    private string? _turnLoading { get => _cur.Loading; set => _cur.Loading = value; }
    private string? _turnTitle { get => _cur.Title; set => _cur.Title = value; }
    private string? _rerunTool { get => _cur.RerunTool; set => _cur.RerunTool = value; }
    private string? _activeRole { get => _cur.ActiveRole; set => _cur.ActiveRole = value; }
    private DateTime _turnBegan { get => _cur.Began; set => _cur.Began = value; }
    private long _pendingSaved { get => _cur.PendingSaved; set => _cur.PendingSaved = value; }
    private (string Lead, string Partner)? _tandemPair { get => _cur.TandemPair; set => _cur.TandemPair = value; }
    private List<StreamBlock> _chatClosed => _cur.Closed;
    private Dictionary<string, CallLive> _callLive => _cur.CallLive;
    private StringBuilder _toolArgs => _cur.ToolArgs;
    private StreamBlock? _toolBlock { get => _cur.ToolBlock; set => _cur.ToolBlock = value; }
    private int _toolShown { get => _cur.ToolShown; set => _cur.ToolShown = value; }
    private DispatcherTimer? _commandTimer { get => _cur.CommandTimer; set => _cur.CommandTimer = value; }
    private double _quietSince { get => _cur.QuietSince; set => _cur.QuietSince = value; }
    private string _quietTool { get => _cur.QuietTool; set => _cur.QuietTool = value; }
    private (TextBlock Line, string Saved, string Shown)? _quietShown { get => _cur.QuietShown; set => _cur.QuietShown = value; }
    private double _llamaProgressMs { get => _cur.LlamaProgressMs; set => _cur.LlamaProgressMs = value; }
    private TaskCompletionSource? _suggesting { get => _cur.Suggesting; set => _cur.Suggesting = value; }
    private QueuedMessage? _interruption { get => _cur.Interruption; set => _cur.Interruption = value; }
    private bool _codeStartRequested { get => _cur.CodeStartRequested; set => _cur.CodeStartRequested = value; }
    private Dictionary<string, object>? _turnHandoff => _cur.Handoff;
    private bool _chatTurnPicture { get => _cur.TurnPicture; set => _cur.TurnPicture = value; } // its picture ends the reply: the restore waits (RestoreLater)
    private Conversation? _parked { get => _cur.ParkedView; set => _cur.ParkedView = value; }
    private ConversationStore.Conversation? _parkedConv { get => _cur.ParkedConv; set => _cur.ParkedConv = value; }
    private ContextSnapshot? _parkedContext { get => _cur.ParkedContext; set => _cur.ParkedContext = value; }
    private Dictionary<string, ContextSnapshot> _parkedContexts { get => _cur.ParkedContexts; set => _cur.ParkedContexts = value; }
}
