using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AgentOrchestrator;

// --multi-reply-smoke: replies through a stand-in engine (an orchestrator.py that prints events), checked per chat.
// M0: one chat, one reply in Single mode: the view and the saved history hold it, and nothing is left busy afterwards.
// M1: two replies' interleaved output, drained by one pump tick: each reply holds only its own (ReplyQueuesCheck).
// 4a, 4b: a tick that moves to another turn, and the pump's end (TurnSwitchCheck). S1: each view's Stop, S3: the only running
// reply's, Q1: Enter after the current turn ended (StopRoutingCheck). M6: a phone send beside a desktop reply, M8: no delete of
// either, P1: the phone's Stop for the chat it names, M7: closing with two running (SideBySideCheck).
// T6, T6b: tool answers go to the reply that asked; its picture waits for the others (ToolAnswerCheck).
// C1, L1: each reply's card and live speed (OwnTurnCheck). R1: a project run's live speed (RunPollCheck). M2, M3 (M3b), M4 (M4b, M4c), S2, MS1, M5, G3: side by side (SideBySideCheck).
// MS2: a project run asked for while another reply runs says why it can't start (RefusedRunCheck).
public partial class MainWindow
{
    internal async Task<bool> MultiReplySmoke()
    {
        static bool Fail(string check, string why) { Console.Error.WriteLine($"multi-reply-smoke: {check}: {why}"); return false; }
        var (root, project) = (_workflowRoot, _projectPath);
        var engine = Path.Combine(AppSettings.DataRoot, "multi-reply-engine");
        Directory.CreateDirectory(Path.Combine(engine, "engine"));
        File.WriteAllText(LauncherLogic.EngineFile(engine, "orchestrator.py"), "import json\n" +
            "def ev(**e): print('@@AO ' + json.dumps(e), flush=True)\n" +
            "ev(e='delta', role='planner', kind='text', text='Reply A1')\nev(e='chat_reply', role='planner', text='Reply A1')\n");
        File.WriteAllText(LauncherLogic.EngineFile(engine, "config.json"), """{"roles": {}}""");
        var placeholder = !File.Exists(LauncherLogic.LlamaServerPath); // a turn needs the runtime there; the stand-in engine never runs it
        try
        {
            (_workflowRoot, _projectPath) = (engine, "");
            if (placeholder)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LauncherLogic.LlamaServerPath)!);
                File.WriteAllBytes(LauncherLogic.LlamaServerPath, []);
            }
            if (!await RunTurn(_chat, "Hello A", ChatTarget()!.Role, role => ChatRequest(role, "Hello A"), LauncherLogic.BuildChatStartInfo, "Chat"))
                return Fail("M0", "the turn did not complete");
            var shown = _chat.Panel.Children.OfType<FrameworkElement>().Select(e => e.Tag).OfType<ChatReply>().Select(r => r.Final).ToList();
            if (shown is not ["Reply A1"])
                return Fail("M0", $"the view shows [{string.Join(", ", shown)}]");
            if (_chatConv is null || _store.Get(_chatConv.Id)?.Messages is not [{ Role: "user" } user, { Role: "assistant", Content: "Reply A1" }] || !user.Content.StartsWith("Hello A"))
                return Fail("M0", $"the saved history: {System.Text.Json.JsonSerializer.Serialize(_chatConv is null ? null : _store.Get(_chatConv.Id)?.Messages)}");
            if (_chatBusy || _turns.Count != 0)
                return Fail("M0", $"busy {_chatBusy}, {_turns.Count} turns running afterwards");
            if (ReplyQueuesCheck() is { } why)
                return Fail("M1", why);
            if ((TurnSwitchCheck() ?? RefusedRunCheck() ?? WebTurnsCheck() ?? StopRoutingCheck() ?? OwnTurnCheck() ?? await ToolAnswerCheck() ?? await SideBySideCheck(engine) ?? await RunPollCheck()) is { } failed)
            {
                Console.Error.WriteLine($"multi-reply-smoke: {failed}");
                return false;
            }
            return true;
        }
        finally
        {
            (_workflowRoot, _projectPath) = (root, project);
            if (placeholder)
                File.Delete(LauncherLogic.LlamaServerPath);
        }
    }

    // MS2: Multi, a Code reply's project run asked for (Start) while a chat's reply still runs: no run starts, and a toast says why.
    private string? RefusedRunCheck()
    {
        const string wait = "Wait for the other replies to finish, then start the run.";
        var (prev, oneAtATime, projects, mode, code) = (_cur, _settings.BasaltOneAtATime, _settings.Projects, _settings.WorkflowMode, _codeConv);
        var a = new ChatTurn { Busy = true, Conv = _chat };
        try
        {
            (_settings.BasaltOneAtATime, _settings.Projects, _settings.WorkflowMode) = (false, true, "solo");
            _codeConv = new ConversationStore.Conversation { Id = "multi-reply-run", Project = true };
            _turns.Add(a);
            StartCodeProject();
            if (_process is not null)
                return "MS2: the project run started while a chat's reply runs";
            return ToastsOf(wait).Count > 0 ? null : "MS2: Start did nothing and said nothing while a chat's reply runs";
        }
        finally
        {
            _turns.Remove(a);
            Use(prev);
            (_settings.BasaltOneAtATime, _settings.Projects, _settings.WorkflowMode, _codeConv) = (oneAtATime, projects, mode, code);
            foreach (var t in ToastsOf(wait))
                ToastStack.Children.Remove(t);
        }
    }

    // 4a: a tick whose first turn's drain ends it and starts another leaves that one current, not the one current before.
    // 4b: two replies end one after the other: the pump runs until the last has ended, then stops. Returns "check: why not".
    private string? TurnSwitchCheck()
    {
        var prev = _cur;
        var (a, b, c) = (new ChatTurn { Busy = true, Conv = _chat }, new ChatTurn { Busy = true, Conv = _chat }, new ChatTurn { Busy = true, Conv = _chat });
        try
        {
            _turns.AddRange([b, a]);
            Use(a);
            EachTurn(() =>
            {
                if (_cur == b) // b's drain: b ends and c starts
                {
                    _turns.Remove(b);
                    _turns.Add(c);
                    Use(c);
                }
            });
            if (_cur != c)
                return $"4a: after the tick the current turn is {(_cur == a ? "A" : _cur == b ? "B" : "another")}, not the one B's end started";
            _turns.Remove(c);
            _turns.Add(b);
            StartPump();
            Use(a);
            SetChatBusy(false);
            if (!_pump.IsEnabled || !_quiet.IsEnabled)
                return "4b: the pump stopped while B still runs";
            Use(b);
            SetChatBusy(false);
            if (_pump.IsEnabled || _quiet.IsEnabled)
                return "4b: the pump ticks on after the last reply ended";
            return null;
        }
        finally
        {
            _turns.RemoveAll(t => t == a || t == b || t == c);
            Use(prev);
            StopPump();
        }
    }

    // S1: a Chat reply and a Code reply at once in Multi, the chat's current: the Code view's Stop, and Ctrl+Shift+X with the Code
    // view shown, stop the Code reply only; the Chat view's Stop, and Ctrl+Shift+X with it shown, the chat's only; a third chat with no reply of its own shows no
    // Stop, and its Stop stops nothing. The turns' processes never started: a stop only marks them. Returns "check: why not".
    private string? StopRoutingCheck()
    {
        var (prev, oneAtATime) = (_cur, _settings.BasaltOneAtATime);
        var (a, k) = (new ChatTurn { Busy = true, Conv = _chat, Process = new System.Diagnostics.Process() },
            new ChatTurn { Busy = true, Conv = _code, Process = new System.Diagnostics.Process() });
        string Stopped() => (a.StopRequested, k.StopRequested) switch { (true, true) => "both", (true, false) => "the chat's", (false, true) => "the Code one", _ => "neither" };
        string? Stop(object sender, string what, string expected)
        {
            (a.StopRequested, k.StopRequested) = (false, false);
            Use(a);
            if (sender is Key)
            {
                Keyboard.ClearFocus();
                WindowShortcut(Key.X, shift: true);
            }
            else
                StopWork_Click(sender, new RoutedEventArgs());
            return Stopped() == expected ? null : $"S1: {what} stopped {Stopped()}, not {expected}";
        }
        try
        {
            _settings.BasaltOneAtATime = false;
            _turns.AddRange([a, k]);
            ShowView(chat: true);
            var failed =Stop(CodeStop, "the Code view's Stop", "the Code one") ?? Stop(ChatStop, "the Chat view's Stop", "the chat's")
                ?? Stop(Key.X, "Ctrl+Shift+X in the Chat view", "the chat's");
            if (failed is not null)
                return failed;
            ShowView(chat: false);
            failed = Stop(Key.X, "Ctrl+Shift+X in the Code view", "the Code one");
            ShowView(chat: true);
            if (failed is not null)
                return failed;
            Use(a);
            NewChat_Click(this, new RoutedEventArgs()); // a's chat parks: the third one shows
            RefreshChatInput();
            if (ChatStop.Visibility == Visibility.Visible)
                return "S1: a chat with no reply of its own shows Stop";
            if (Stop(ChatStop, "a third chat's Stop", "neither") is { } none)
                return none;
            _turns.Remove(k); // S3: only the chat's reply runs: Ctrl+Shift+X in a third chat stops that one
            if (Stop(Key.X, "Ctrl+Shift+X in a third chat with one reply running", "the chat's") is { } only)
                return only.Replace("S1:", "S3:");
            // Q1: Enter in a chat whose current turn has ended, another reply running and no slot free: the message queues, it
            // never becomes the ended turn's interruption
            _turns.Remove(a);
            _turns.Add(k);
            var ended = new ChatTurn { Conv = _chat };
            Use(ended);
            ChatInput.Text = "after the end";
            SendOrQueue(_chat, interrupts: true);
            var queued = _chatQueue.Count;
            _chatQueue.Clear();
            RefreshQueue(_chat);
            return queued == 1 && ended.Interruption is null ? null : $"Q1: Enter in a chat whose turn ended {(ended.Interruption is not null ? "interrupted the ended turn" : "was not queued")}";
        }
        finally
        {
            _turns.RemoveAll(t => t == a || t == k);
            Use(a);
            if (_parked is not null)
                UnparkChatTurn();
            Use(prev);
            _settings.BasaltOneAtATime = oneAtATime;
            a.Process!.Dispose();
            k.Process!.Dispose();
            RefreshChatInput();
        }
    }

    // W1: a Code reply running beside the chat's, the chat's current: the phone's Code screen shows it busy (its Stop works).
    // W2: the Code one current: the chat's queued message offers Send now on the phone, and the phone's steer goes into the
    // chat's reply. The turns' processes never started. Returns "check: why not".
    private string? WebTurnsCheck()
    {
        var (prev, oneAtATime, code) = (_cur, _settings.BasaltOneAtATime, _codeConv);
        var (a, k) = (new ChatTurn { Busy = true, Conv = _chat, Steers = true, Process = new System.Diagnostics.Process() },
            new ChatTurn { Busy = true, Conv = _code, Process = new System.Diagnostics.Process() });
        var item = new QueuedMessage("Steer me", []);
        try
        {
            if (_chatConv?.Id is not { } chatId)
                return "W1: no saved chat";
            _settings.BasaltOneAtATime = false;
            _codeConv = new ConversationStore.Conversation { Id = "multi-reply-code" };
            _turns.AddRange([a, k]);
            Use(a);
            if (!System.Text.Json.JsonSerializer.Serialize(WebCodeSnapshot(_codeConv)).Contains("\"busy\":true"))
                return "W1: the phone's Code screen shows the running Code reply idle";
            _chatQueue.Add(item);
            Use(k);
            if (WebQueue(chatId) is not [var row] || !System.Text.Json.JsonSerializer.Serialize(row).Contains("\"canSteer\":true"))
                return "W2: the chat's queued message offers no Send now on the phone";
            var steer = WebSteer(chatId, WebBody(System.Text.Encoding.UTF8.GetBytes("""{"index":0}""")));
            if (steer.Item1 != 200 || !a.Steering.Values.Any(s => s.Item == item))
                return $"W2: the phone's steer answered {steer.Item1} {System.Text.Json.JsonSerializer.Serialize(steer.Item2)}";
            return _cur == k ? null : "W2: the steer left the chat's reply current";
        }
        finally
        {
            _turns.RemoveAll(t => t == a || t == k);
            _chatQueue.Remove(item);
            Use(prev);
            (_settings.BasaltOneAtATime, _codeConv) = (oneAtATime, code);
            a.Process!.Dispose();
            k.Process!.Dispose();
            RefreshQueue(_chat);
        }
    }

    // C1: a chat reply on LEAD and a Code reply on VOICE at once in Multi: the Code one's first activity leaves the chat's card
    // active. L1: with the Code one current, the Chat view polls the chat's live speed and shows its loading line, not the Code
    // one's; the Code view polls the Code one's. The turns' processes never started. Returns "check: why not".
    private string? OwnTurnCheck()
    {
        var (prev, oneAtATime) = (_cur, _settings.BasaltOneAtATime);
        var (lead, voice) = (CardFor("planner")!, CardFor("voice")!);
        var (a, k) = (new ChatTurn { Busy = true, Conv = _chat, Role = "planner", ActiveRole = "planner", Process = new System.Diagnostics.Process() },
            new ChatTurn { Busy = true, Conv = _code, Role = "voice", Loading = "Voice", Process = new System.Diagnostics.Process() });
        try
        {
            _settings.BasaltOneAtATime = false;
            _turns.AddRange([a, k]);
            (lead.IsActive, lead.Status) = (true, "Working");
            Use(k);
            Activate("voice", "Working");
            if (!lead.IsActive || lead.Status != "Working")
                return $"C1: the Code reply's first activity left the chat's card active {lead.IsActive}, \"{lead.Status}\"";
            ShowView(chat: true);
            RefreshChatInput();
            if (PolledTurn() != a || _chat.Busy.Text.Contains("Loading the Voice model"))
                return $"L1: the Chat view polls the {(PolledTurn() == k ? "Code" : "other")} reply, status \"{_chat.Busy.Text}\"";
            ShowView(chat: false);
            if (PolledTurn() != k)
                return "L1: the Code view polls the chat's reply";
            return null;
        }
        finally
        {
            ShowView(chat: true);
            _turns.RemoveAll(t => t == a || t == k);
            foreach (var card in new[] { lead, voice })
                (card.IsActive, card.Status) = (false, "Idle");
            Use(prev);
            _settings.BasaltOneAtATime = oneAtATime;
            a.Process!.Dispose();
            k.Process!.Dispose();
            RefreshChatInput();
        }
    }

    // R1: a project run in Multi (no reply running, the run's process set): the poll shows its card's reading progress and
    // speed, as in Single. Returns "check: why not".
    private async Task<string?> RunPollCheck()
    {
        if (FakeSlots(() => { }, out var port) is not { } listener)
            return "R1: no port";
        var (oneAtATime, run, role, state, last, ports) = (_settings.BasaltOneAtATime, _process, _cur.ActiveRole, _llamaStateFile, _llamaLast, _llamaPorts);
        var card = CardFor("planner")!;
        var status = card.Status;
        try
        {
            if (_turns.Count != 0)
                return $"R1: {_turns.Count} replies still running";
            _settings.BasaltOneAtATime = false;
            card.BeginTurn();
            _llamaStateFile = Path.Combine(AppSettings.DataRoot, "llama-poll.json");
            File.WriteAllText(_llamaStateFile, $$"""{"pid": 1, "port": {{port}}}""");
            (_llamaLast, _llamaPorts) = (new(), new());
            (_process, _cur.ActiveRole) = (System.Diagnostics.Process.GetCurrentProcess(), "planner"); // the stand-in run
            for (var read = 0; read < 2; read++)
            {
                await Task.Delay(200);
                Poll_Tick(null, EventArgs.Empty);
                for (var waits = 0; _polling && waits < 250; waits++)
                    await Task.Delay(20);
            }
            return card.Status == "Reading prompt 1,000 / 2,000" && card.TokensPerSec.StartsWith("Prompt:") ? null
                : $"R1: a project run's card shows \"{card.Status}\" | \"{card.TokensPerSec}\"";
        }
        finally
        {
            listener.Stop();
            _settings.BasaltOneAtATime = oneAtATime;
            (_process, _cur.ActiveRole, _llamaStateFile, _llamaLast, _llamaPorts) = (run, role, state, last, ports);
            card.Status = status;
            card.BeginTurn(); // and its speed and live counts
        }
    }

    // M2: two chats' replies at once in Multi (a stand-in Basalt worker, 3 slots): B starts while A runs, B is released first,
    // and each saved chat holds only its own message and reply. M3: a third starts; a fourth waits for a free slot (its row and
    // hint say so) and starts when one ends. G3: in Single a second chat's send queues as today and goes when the first ends.
    // The engine waits for a go-file per message ("Hello W" waits for go-W) and replies "Reply W1". Returns "check: why not".
    private async Task<string?> SideBySideCheck(string engine)
    {
        var script = LauncherLogic.EngineFile(engine, "orchestrator.py");
        var dir = Path.GetDirectoryName(script)!;
        File.WriteAllText(script, "import json, os, sys, time\n" +
            "def ev(**e): print('@@AO ' + json.dumps(e), flush=True)\n" +
            "req = open(sys.argv[sys.argv.index('--chat') + 1], encoding='utf-8').read()\n" +
            $"k = next(x for x in '{Keys}' if 'Hello ' + x in req)\n" +
            "go = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'go-' + k)\n" +
            "while not os.path.exists(go): time.sleep(0.05)\n" +
            "if k == 'R' and not json.loads(req).get('rerun'): ev(e='tool_rerun', tool='web'); sys.exit(0)\n" +
            "ev(e='delta', role='planner', kind='text', text='Reply ' + k + '1')\n" +
            "while k in 'DE': time.sleep(0.05)\n" + // M7: streaming when the app closes
            "ev(e='chat_reply', role='planner', text='Reply ' + k + '1')\n" +
            "if k in 'KL':\n    ev(e='suggesting')\n    while not os.path.exists(go + '-next'): time.sleep(0.05)\n" +
            "    ev(e='suggestion', text='Next ' + k)\n");
        var (oneAtATime, slots, hook, mode) = (_settings.BasaltOneAtATime, BasaltSlotsHook, AlongsideWorkerHook, _settings.WorkflowMode);
        var ids = new Dictionary<char, string>();
        async Task<bool> Until(Func<bool> done)
        {
            for (var i = 0; i < 300 && !done(); i++)
                await Task.Delay(50);
            return done();
        }
        async Task<bool> Start(char k) // a new chat, "Hello k" sent from its composer: true when its reply started
        {
            NewChat_Click(this, new RoutedEventArgs());
            ChatInput.Text = $"Hello {k}";
            SendOrQueue(_chat);
            var view = _chat;
            if (!await Until(() => TurnOf(view)?.Process is not null))
                return false;
            ids[k] = _chatConv!.Id;
            return true;
        }
        void Go(char k) => File.WriteAllText(Path.Combine(dir, "go-" + k), "");
        static IEnumerable<TextBlock> Texts(DependencyObject d) => LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>()
            .SelectMany(k => k is TextBlock t ? [t] : Texts(k));
        string? Saved(char k) => _store.Get(ids[k])?.Messages is [{ Role: "user" } user, { Role: "assistant" } reply] && user.Content.StartsWith($"Hello {k}")
            && reply.Content == $"Reply {k}1" ? null : System.Text.Json.JsonSerializer.Serialize(_store.Get(ids[k])?.Messages);
        try
        {
            (_settings.BasaltOneAtATime, BasaltSlotsHook, AlongsideWorkerHook, _settings.WorkflowMode) = (false, 3, _ => true, "solo");
            if (!await Start('W'))
                return "M2: A's reply did not start";
            if (!await Start('X') || _turns.Count != 2)
                return $"M2: B's reply did not start beside A's ({_turns.Count} running)";
            NewChat_Click(this, new RoutedEventArgs());
            RefreshChatInput();
            if (ChatHint.Text != "Enter to send, Shift+Enter for a new line")
                return $"M2: a third chat's hint, while two reply, says \"{ChatHint.Text}\"";
            if (!await Start('Y') || _turns.Count != 3)
                return $"M3: a third reply did not start ({_turns.Count} running)";
            NewChat_Click(this, new RoutedEventArgs());
            ChatInput.Text = "Hello Z";
            SendOrQueue(_chat);
            var waiting = _chat;
            RefreshChatInput();
            if (_turns.Count != 3 || TurnOf(waiting) is not null || _chatQueue.Count != 1)
                return $"M3: the fourth did not queue ({_turns.Count} running, {_chatQueue.Count} queued)";
            if (!Texts(ChatQueueList).Any(t => t.Text == "Waiting for a free slot…") || _chat.Busy.Text != "Waiting for a free slot…")
                return $"M3: the fourth's row and hint say [{string.Join(", ", Texts(ChatQueueList).Select(t => t.Text))}] and \"{_chat.Busy.Text}\"";
            Go('X');
            if (!await Until(() => TurnOf(waiting)?.Process is not null))
                return $"M3: the fourth did not start when B ended ({_turns.Count} running, {_chatQueue.Count} queued)";
            ids['Z'] = _chatConv!.Id;
            foreach (var k in "WYZ")
                Go(k);
            if (!await Until(() => !_chatBusy))
                return $"M2: {_turns.Count} replies still running";
            foreach (var k in "WXYZ")
                if (Saved(k) is { } saved)
                    return $"{(k == 'Z' ? "M3" : "M2")}: chat {k} saved {saved}";

            // M3b: every slot taken and a fourth waiting; a parked reply is stopped: the fourth starts, its message not back in its input
            if (!await Start('N') || TurnOf(_chat) is not { } stopped || !await Start('O') || !await Start('P') || _turns.Count != 3)
                return $"M3b: three replies did not start ({_turns.Count} running)";
            NewChat_Click(this, new RoutedEventArgs());
            ChatInput.Text = "Hello Q";
            SendOrQueue(_chat);
            var fourth = _chat;
            StopTurn(stopped);
            if (!await Until(() => TurnOf(fourth)?.Process is not null))
                return $"M3b: the fourth did not start when a reply was stopped (its input \"{fourth.Input.Text}\", {_chatQueue.Count} queued)";
            if (fourth.Input.Text.Contains("Hello Q"))
                return "M3b: the fourth's message is back in its input";
            foreach (var k in "OPQ")
                Go(k);
            if (!await Until(() => !_chatBusy))
                return $"M3b: {_turns.Count} replies still running";

            // M4: A (S) ends while B (T) runs: the header, B's card and B's Stop stay; that Stop stops B
            if (!await Start('S'))
                return "M4: A's reply did not start";
            var endedA = TurnOf(_chat)!;
            if (!await Start('T') || _turns.Count != 2)
                return $"M4: the two replies did not start ({_turns.Count} running)";
            var b = TurnOf(_chat)!;
            var card = CardFor(b.Role)!;
            (card.IsActive, card.Status) = (true, "Replying"); // B streaming on it
            Go('S');
            if (!await Until(() => _turns.Count == 1))
                return "M4: A did not end";
            if (StatusText.Text != "Replying" || !card.IsActive || ChatStop.Visibility != Visibility.Visible)
                return $"M4: with B still running the header says \"{StatusText.Text}\", B's card active {card.IsActive}, Stop {ChatStop.Visibility}";
            if (!_poll.IsEnabled) // M4c
                return "M4c: live speed stopped with A's end while B still runs";
            // M4b: A's turn is current where it ended (RunTurn's end): B's chat still reads as B's reply, the sidebar marks only B,
            // a pump tick makes B current again, and Enter in B's chat interrupts B (not queued for later)
            Use(endedA);
            RefreshChatInput();
            if (!_chat.Busy.Text.StartsWith("Replying…") || !ChatHint.Text.StartsWith("Enter interrupts"))
                return $"M4b: with A ended B's chat says \"{_chat.Busy.Text}\", hint \"{ChatHint.Text}\"";
            OpenChatConversation(ids['S']); // A's chat, with no reply now (B's parks)
            Use(endedA);
            if (RunningIds is var running && !running.SetEquals([ids['T']]))
                return $"M4b: the sidebar marks {running.Count} chats running ({(running.Contains(ids['S']) ? "A's too" : "not B's")})";
            OpenChatConversation(ids['T']); // B's back
            EachTurn(() => { });
            if (_cur != b)
                return $"M4b: after a pump tick the current turn is {(_cur == endedA ? "A's, which ended" : "another")}, not B's";
            Use(endedA);
            ChatInput.Text = "Hello T again";
            SendOrQueue(_chat, interrupts: true);
            if (_chatQueue.Count != 0)
                return "M4b: Enter in B's chat queued the message instead of interrupting B";
            if (!await Until(() => TurnOf(_chat) is { Process: not null } next && next != b))
                return "M4b: the interrupting message did not start a reply in B's chat";
            StopWork_Click(ChatStop, new RoutedEventArgs());
            if (!await Until(() => !_chatBusy))
                return "M4: Stop did not stop B";
            if (Saved('S') is { } savedA)
                return $"M4: A saved {savedA}";
            if (_store.Get(ids['T'])?.Messages is not [.., { Role: "assistant" } stoppedB] || !stoppedB.Content.Contains("Stopped"))
                return $"M4: B saved {System.Text.Json.JsonSerializer.Serialize(_store.Get(ids['T'])?.Messages)}";
            if (StatusText.Text != "Ready")
                return $"M4: after both ended the header says \"{StatusText.Text}\"";

            // S2: A ends at "suggesting" while parked and B starts in the chat shown: A's suggestion is still being made, and the
            // phone's chips go to each one's own chat
            if (!await Start('K'))
                return "S2: A's reply did not start";
            var (viewA, pidA) = (_chat, TurnOf(_chat)!.Process!.Id);
            NewChat_Click(this, new RoutedEventArgs()); // A parks
            Go('K');
            if (!await Until(() => TurnOf(viewA) is null))
                return "S2: A did not end at \"suggesting\"";
            if (!await Start('L'))
                return "S2: B's reply did not start";
            var viewB = _chat;
            Go('L');
            if (!await Until(() => !_chatBusy))
                return "S2: B did not end";
            await Task.Delay(300);
            if (!Alive(pidA))
                return "S2: B's start stopped A's suggestion";
            if (SuggestWebIdOf(viewA) != ids['K'] || SuggestWebIdOf(viewB) != ids['L'])
                return $"S2: A's suggestion goes to {(SuggestWebIdOf(viewA) == ids['L'] ? "B's" : "another")} chat";

            // MS1: 2 slots, F replying and A's suggestion still being made: a send in a third chat G never makes a third request
            BasaltSlotsHook = 2;
            if (!await Start('F') || _turns.Count != 1 || !_suggestProcesses.ContainsValue(viewA))
                return $"MS1: F did not start beside A's suggestion ({_turns.Count} running, {_suggestProcesses.Count} suggestions)";
            if (!await Start('G') || _turns.Count + _suggestProcesses.Count > 2)
                return $"MS1: {_turns.Count} replies and {_suggestProcesses.Count} suggestions on 2 slots";
            Go('F');
            Go('G');
            if (!await Until(() => !_chatBusy))
                return $"MS1: {_turns.Count} replies still running";
            BasaltSlotsHook = 3;

            // M5: a re-run (a tool granted) whose end let another chat's turn start: it still runs again and ends, nothing left busy
            if (!await Start('R'))
                return "M5: the reply did not start";
            var rerunIn = _chat;
            RerunGateHook = () => _turnId++; // another chat's turn started while the grant turn wound down
            Go('R');
            if (!await Until(() => !_chatBusy && _turns.Count == 0))
                return $"M5: the re-run left {_turns.Count} replies running, busy {_chatBusy}";
            RerunGateHook = null;
            if (_store.Get(_chatConv?.Id ?? "")?.Messages is not [.., { Role: "assistant", Content: "Reply R1" }] || _chat != rerunIn)
                return $"M5: the re-run's chat saved {System.Text.Json.JsonSerializer.Serialize(_store.Get(_chatConv?.Id ?? "")?.Messages)}";

            // M6: A replies on the desktop; the phone's send to a new chat B starts B at once while A streams in its parked view,
            // the phone shows both replying, and each saves its own. M8: neither running chat can be deleted.
            if (!await Start('A'))
                return "M6: A's reply did not start";
            var (viewA6, turnA6) = (_chat, TurnOf(_chat)!);
            static string Json(object o) => System.Text.Json.JsonSerializer.Serialize(o);
            var sent = WebSend(WebBody(System.Text.Encoding.UTF8.GetBytes("""{"id":"","text":"Hello B"}""")));
            if (sent is not (200, var sentBody) || !Json(sentBody).Contains("\"queued\":false"))
                return $"M6: the phone's send answered {sent.Item1} {Json(sent.Item2)}";
            if (!await Until(() => TurnOf(_chat)?.Process is not null) || _turns.Count != 2 || turnA6.ParkedView != viewA6)
                return $"M6: B did not start beside A ({_turns.Count} running, A {(turnA6.ParkedView == viewA6 ? "parked" : "not parked")})";
            ids['B'] = _chatConv!.Id;
            foreach (var k in "AB")
                if (ConversationNow(ids[k]) is not { Busy: true } || !System.Text.RegularExpressions.Regex.IsMatch(Json(WebConversations().Item2), $"\"id\":\"{ids[k]}\"[^}}]*\"busy\":true"))
                    return $"M6: the phone shows chat {k} not replying";
            foreach (var k in "AB")
                if (WebDeleteChat(ids[k]) is not (409, _) || !RunningIds.Contains(ids[k]))
                    return $"M8: deleting running chat {k} was not refused";
            Go('A');
            Go('B');
            if (!await Until(() => !_chatBusy))
                return $"M6: {_turns.Count} replies still running";
            foreach (var k in "AB")
                if (Saved(k) is { } saved6)
                    return $"M6: chat {k} saved {saved6}";

            // P1: the phone's Stop for a parked chat C stops C, not D shown on the desktop
            if (!await Start('C') || TurnOf(_chat) is not { } turnC || !await Start('D') || TurnOf(_chat) is not { } turnD)
                return "P1: C and D did not start";
            Use(turnD);
            if (RemoteAct("POST", "/api/stop", WebBody(System.Text.Encoding.UTF8.GetBytes($$"""{"id":"{{ids['C']}}"}"""))) is not (200, _) || !turnC.StopRequested || turnD.StopRequested)
                return $"P1: the phone's Stop for C stopped {(turnD.StopRequested ? "D" : "neither")}";
            if (!await Until(() => !_turns.Contains(turnC)))
                return "P1: C did not stop";

            // M7: closing with D (parked) and E (shown) running, each streaming its first text: both are saved with their text so
            // far and the interrupted note, and both engines have exited
            if (!await Start('E') || _turns.Count != 2)
                return $"M7: E did not start beside D ({_turns.Count} running)";
            Go('D');
            Go('E');
            if (!await Until(() => _turns.All(t => t.Reply?.AnswerText.ToString().StartsWith("Reply ") == true)))
                return "M7: D and E did not stream";
            var engines = _turns.Select(t => t.Process!).ToList();
            var gone = new ChatTurn { Busy = true, Conv = _chat, Process = new System.Diagnostics.Process() }; // M9: no process behind it
            _turns.Insert(0, gone); // the first one closed: the others are still saved and stopped
            try { SaveInterruptedTurn(); }
            catch (Exception x)
            {
                engines.ForEach(p => p.Kill(entireProcessTree: true)); // the smoke ends now, not at its time limit
                return $"M9: closing threw {x.GetType().Name} on a reply whose engine is gone";
            }
            finally { _turns.Remove(gone); }
            foreach (var k in "DE")
                if (_store.Get(ids[k])?.Messages is not [.., { Role: "assistant" } note] || !note.Content.StartsWith($"Reply {k}1") || !note.Content.EndsWith(InterruptedReply))
                    return $"M7: chat {k} saved {Json(_store.Get(ids[k])?.Messages!)}";
            if (engines.Count(p => !p.HasExited) is var alive && alive > 0)
                return $"M7: {alive} engine processes still running after the close";
            if (!await Until(() => !_chatBusy))
                return $"M7: {_turns.Count} replies still running";

            _settings.BasaltOneAtATime = true; // G3: Single
            if (!await Start('U'))
                return "G3: the first reply did not start in Single";
            NewChat_Click(this, new RoutedEventArgs());
            ChatInput.Text = "Hello V";
            SendOrQueue(_chat);
            var second = _chat;
            if (_turns.Count != 1 || TurnOf(second) is not null || _chatQueue.Count != 1 || !Texts(ChatQueueList).Any(t => t.Text == "Queued"))
                return $"G3: in Single the second send did not queue ({_turns.Count} running, {_chatQueue.Count} queued)";
            Go('U');
            if (!await Until(() => TurnOf(second)?.Process is not null))
                return "G3: the queued message did not go when the first reply ended";
            ids['V'] = _chatConv!.Id;
            Go('V');
            if (!await Until(() => !_chatBusy))
                return "G3: the second reply did not end";
            var single = Saved('U') ?? Saved('V');
            return single is null ? null : $"G3: saved {single}";
        }
        finally
        {
            RerunGateHook = null;
            foreach (var k in Keys)
                Go(k); // nothing left waiting
            foreach (var k in "KL")
                File.WriteAllText(Path.Combine(dir, $"go-{k}-next"), "");
            await Until(() => !_chatBusy);
            await Task.Delay(500); // K's and L's suggestions end
            (_settings.BasaltOneAtATime, BasaltSlotsHook, AlongsideWorkerHook, _settings.WorkflowMode) = (oneAtATime, slots, hook, mode);
            foreach (var k in Keys)
                File.Delete(Path.Combine(dir, "go-" + k));
            foreach (var k in "KL")
                File.Delete(Path.Combine(dir, $"go-{k}-next"));
        }
    }

    private const string Keys = "ABCDEFGKLNOPQRSTUVWXYZ"; // the stand-in engine's messages: "Hello A" ... "Hello Z"

    // Pid alive (the check's own engine processes only).
    private static bool Alive(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    // T6: two replies, A shown and B parked, each with an engine that writes what it hears to a file. A's browser call returns
    // while B is current: its screenshot joins A's reply and the answer A's engine. A's approval is answered while B drains
    // (the dialog's loop): A's engine hears it and A's status says it runs the command. T6b: A's picture while B runs waits,
    // saying so on A, and is answered only once B ends (no image model chosen: an error answer, as soon as it goes).
    // T6d: B's browser call queued behind A's runs as B's reply, though A is current. T6e: B stopped while its approval and its
    // browser call wait behind A's: no dialog, no status on A, and the browser call answers an error without running.
    // T6c: A and B both ask for a picture: one goes, the other once that reply ends. T6f: while A's picture waits, a send in Code
    // queues rather than starting beside it.
    private async Task<string?> ToolAnswerCheck()
    {
        var (prev, choice, image) = (_cur, _codeChoice, _settings.ChatImage);
        var calls = new List<TaskCompletionSource<(string Result, string? Image)>>(); // T6d, T6e: the browser calls made, in order
        var ran = new List<ChatTurn>(); // and the turn current as each ran
        var (a, b) = (new ChatTurn { Busy = true }, new ChatTurn { Busy = true });
        var files = (A: Path.Combine(AppSettings.DataRoot, "t6-heard-a.txt"), B: Path.Combine(AppSettings.DataRoot, "t6-heard-b.txt"));
        static System.Diagnostics.Process Hearing(string file) => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(LauncherLogic.FindPython(),
            ["-c", "import sys\nf = open(sys.argv[1], 'a')\nfor l in sys.stdin: f.write(l); f.flush()", file])
            { UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true })!;
        static string Heard(string file) // the engine still has it open for writing
        {
            try
            {
                using var read = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                return read.ReadToEnd();
            }
            catch (IOException) { return ""; }
        }
        static async Task<bool> Until(Func<bool> done)
        {
            for (var i = 0; i < 100 && !done(); i++)
                await Task.Delay(50);
            return done();
        }
        void EventOf(ChatTurn t, string json) { Use(t); HandleChatEvent(System.Text.Json.JsonDocument.Parse(json).RootElement.Clone()); }
        void Event(string json) => EventOf(a, json);
        bool CodeSendQueues() // a send in Code with Multi on Basalt (3 slots)
        {
            var keep = (_settings.BasaltOneAtATime, BasaltSlotsHook, AlongsideWorkerHook, _settings.WorkflowMode);
            (_settings.BasaltOneAtATime, BasaltSlotsHook, AlongsideWorkerHook, _settings.WorkflowMode) = (false, 3, _ => true, "solo");
            try { return Queues(_code); }
            finally { (_settings.BasaltOneAtATime, BasaltSlotsHook, AlongsideWorkerHook, _settings.WorkflowMode) = keep; }
        }
        try
        {
            Use(b);
            _turn = _chat;
            _reply = AddReply("planner");
            _chatProcess = Hearing(files.B);
            ParkChatTurn();
            Use(a);
            _turn = _chat;
            _reply = AddReply("planner");
            _chatProcess = Hearing(files.A);
            _turns.AddRange([a, b]);

            var shot = new TaskCompletionSource<(string Result, string? Image)>();
            BrowserCallHook = () => shot.Task;
            Event("""{"e": "browser", "role": "planner", "id": "b1", "action": "screenshot"}""");
            Use(b); // B's lines drain while the browser works
            shot.SetResult(("SCREENSHOT", "data:image/png;base64,AAAA"));
            if (!await Until(() => Heard(files.A).Contains("\"b1\"")))
                return $"T6: A's engine did not hear its browser answer (B's heard \"{Heard(files.B).Trim()}\"; shots {a.Shots.Count}/{b.Shots.Count}, A's engine {(a.Process!.HasExited ? "exited" : "running")})";
            if (a.Shots.Count != 1 || b.Shots.Count != 0)
                return $"T6: A's screenshot joined {(b.Shots.Count > 0 ? "B's reply" : "no reply")}";

            _codeChoice = _ => { Use(b); return "allow"; }; // B drains while the approval dialog is open
            Event("""{"e": "approval", "role": "planner", "id": "p1", "kind": "network", "detail": "curl example", "key": "curl"}""");
            if (!await Until(() => Heard(files.A).Contains("\"p1\"") || Heard(files.B).Contains("\"p1\"")) || Heard(files.B).Contains("\"p1\""))
                return $"T6: the approval was answered to {(Heard(files.B).Contains("\"p1\"") ? "B's engine" : "no engine")}";
            if (!a.Reply!.Status.Text.EndsWith("is running a command…") || b.Reply!.Status.Text.EndsWith("is running a command…"))
                return $"T6: after the approval A's status says \"{a.Reply.Status.Text}\", B's \"{b.Reply!.Status.Text}\"";

            BrowserCallHook = () =>
            {
                ran.Add(_cur);
                calls.Add(new());
                return calls[^1].Task;
            };
            EventOf(a, """{"e": "browser", "role": "planner", "id": "b2", "action": "screenshot"}"""); // A's call holds the browser
            EventOf(b, """{"e": "browser", "role": "planner", "id": "b3", "action": "screenshot"}"""); // B's waits
            Use(a);
            calls[0].SetResult(("SCREENSHOT", null));
            if (!await Until(() => calls.Count == 2))
                return "T6d: B's browser call did not run after A's";
            if (ran[1] != b)
                return "T6d: B's queued browser call ran as A's reply";
            calls[1].SetResult(("SCREENSHOT", null));
            if (!await Until(() => Heard(files.B).Contains("\"b3\"")))
                return "T6d: B's engine did not hear its browser answer";

            var asked = false;
            _codeChoice = _ => { asked = true; return "allow"; };
            EventOf(a, """{"e": "browser", "role": "planner", "id": "b4", "action": "screenshot"}""");
            EventOf(b, """{"e": "approval", "role": "planner", "id": "p2", "kind": "network", "detail": "wget example", "key": "wget"}""");
            EventOf(b, """{"e": "browser", "role": "planner", "id": "b5", "action": "screenshot"}""");
            Use(a);
            SetChatStatus("Replying…");
            b.Busy = false;
            _turns.Remove(b); // B is stopped
            calls[2].SetResult(("SCREENSHOT", null));
            var b5 = await Until(() => Heard(files.B).Contains("\"b5\""));
            if (asked)
                return "T6e: a stopped reply's approval opened its dialog";
            if (a.Reply.Status.Text != "Replying…")
                return $"T6e: a stopped reply's approval set A's status: \"{a.Reply.Status.Text}\"";
            if (calls.Count != 3 || !b5 || !Heard(files.B).Contains("the reply ended"))
                return $"T6e: a stopped reply's queued browser call {(calls.Count != 3 ? "ran" : "was not answered \"the reply ended\"")}";
            b.Busy = true;
            _turns.Add(b); // B runs again
            _codeChoice = _ => { b.Busy = false; _turns.Remove(b); return "allow"; }; // B is stopped while its dialog is open
            EventOf(b, """{"e": "approval", "role": "planner", "id": "p3", "kind": "network", "detail": "scp example", "key": "scp"}""");
            if (b.Reply!.Status.Text.EndsWith("is running a command…") || a.Reply.Status.Text != "Replying…")
                return $"T6e: after a stopped reply's dialog B's status says \"{b.Reply.Status.Text}\", A's \"{a.Reply.Status.Text}\"";
            b.Busy = true;
            _turns.Add(b); // B runs again for the checks below

            _settings.ChatImage = new ImageSettings { RecipeId = "" }; // no image model: answered at once when it goes
            Event("""{"e": "image", "role": "planner", "id": "i2", "prompt": "a lighthouse"}""");
            EventOf(b, """{"e": "image", "role": "planner", "id": "i3", "prompt": "a harbour"}""");
            if (!await Until(() => Heard(files.A).Contains("\"i2\"") || Heard(files.B).Contains("\"i3\"")))
                return "T6c: A's and B's pictures wait for each other";
            await Task.Delay(700);
            if (Heard(files.A).Contains("\"i2\"") == Heard(files.B).Contains("\"i3\""))
                return "T6c: A's and B's pictures went together";
            var (first, second, secondFile, secondId) = Heard(files.A).Contains("\"i2\"") ? (a, b, files.B, "\"i3\"") : (b, a, files.A, "\"i2\"");
            first.Busy = false;
            _turns.Remove(first); // the reply whose picture went ends
            if (!await Until(() => Heard(secondFile).Contains(secondId)))
                return "T6c: the other picture did not go when the first reply ended";
            first.Busy = true;
            _turns.Add(first);

            if (CodeSendQueues())
                return "T6f: with nothing waiting a send in Code queues";
            Event("""{"e": "image", "role": "planner", "id": "i1", "prompt": "a lighthouse"}""");
            Use(b);
            await Task.Delay(700);
            if (Heard(files.A).Contains("\"i1\"") || a.Reply.Status.Text != "Waiting for other replies before the picture…")
                return $"T6b: with B running A's picture {(Heard(files.A).Contains("\"i1\"") ? "was answered" : $"did not wait (status \"{a.Reply.Status.Text}\")")}";
            if (!CodeSendQueues())
                return "T6f: while A's picture waits a send in Code would start beside it";
            b.Busy = false;
            _turns.Remove(b); // B ends
            if (!await Until(() => Heard(files.A).Contains("\"i1\"")))
                return "T6b: A's picture did not go when B ended";
            return null;
        }
        finally
        {
            (BrowserCallHook, _codeChoice, _settings.ChatImage) = (null, choice, image);
            foreach (var call in calls)
                call.TrySetResult(("", null)); // a call a failed check left waiting frees the lane
            _turns.Remove(a);
            _turns.Remove(b);
            foreach (var t in new[] { a, b })
                if (t.Process is { } p)
                {
                    try { p.Kill(); p.WaitForExit(2000); } catch (InvalidOperationException) { }
                    p.Dispose();
                }
            Use(b);
            if (_parked is not null)
                UnparkChatTurn();
            Use(prev);
            File.Delete(files.A);
            File.Delete(files.B);
        }
    }

    // M1: two replies at once, B's chat parked and A's shown, their output interleaved: one pump tick puts each one's text, and
    // the code its tool call writes, into its own reply only. Returns why not.
    private string? ReplyQueuesCheck()
    {
        var prev = _cur;
        var (a, b) = (new ChatTurn { Busy = true }, new ChatTurn { Busy = true });
        static string Delta(string kind, string text) => LauncherLogic.EventPrefix +
            System.Text.Json.JsonSerializer.Serialize(new { e = "delta", role = "planner", kind, text, name = kind == "tool" ? "write" : "" });
        try
        {
            Use(b);
            _turn = _chat;
            _reply = AddReply("planner");
            ParkChatTurn();
            Use(a);
            _turn = _chat;
            _reply = AddReply("planner");
            _turns.AddRange([a, b]);
            foreach (var (t, text) in new[] { (a, "Reply A1"), (b, "Reply B1"), (a, " Reply A2"), (b, " Reply B2") })
                t.Lines.Enqueue(Delta("text", text));
            EachTurn(DrainLines);
            var said = (A: a.Reply!.AnswerText.ToString(), B: b.Reply!.AnswerText.ToString());
            if (said != ("Reply A1 Reply A2", "Reply B1 Reply B2"))
                return $"the replies say \"{said.A}\" and \"{said.B}\"";
            a.Lines.Enqueue(Delta("tool", "{\"path\": \"a.py\", \"content\": \"A code"));
            b.Lines.Enqueue(Delta("tool", "{\"path\": \"b.py\", \"content\": \"B code"));
            EachTurn(DrainLines);
            var code = (A: a.ToolBlock?.Text.ToString(), B: b.ToolBlock?.Text.ToString());
            if (code != ("A code", "B code") || !a.Reply.Content.Children.Contains(a.ToolBlock!.Expander!) || !b.Reply.Content.Children.Contains(b.ToolBlock!.Expander!))
                return $"the tool calls write \"{code.A}\" and \"{code.B}\"";
            if (_cur != a)
                return "the drain left another turn current";
            return null;
        }
        finally
        {
            _turns.Remove(a);
            _turns.Remove(b);
            Use(b);
            if (_parked is not null)
                UnparkChatTurn();
            Use(prev);
        }
    }
}
