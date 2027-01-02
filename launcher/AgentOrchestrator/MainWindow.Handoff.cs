using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace AgentOrchestrator;

// Super-handoff to a new chat: before a message that asks for it is sent, "New chat or here?" (the answer goes into the
// request as `handoff`; the engine's start_chat then brings the handoff back as chat_handoff).
public partial class MainWindow
{
    // typed: the owner's own words (not the attachments). No trigger: true, handoff null. False: the owner cancelled (Cancel,
    // or the dialog closed), so nothing is sent. New chat: {target: "new_chat", agent: the one picked}; Here: {target: "here",
    // agent: the current one}.
    private bool AskHandoff(Conversation c, string typed, out Dictionary<string, object>? handoff)
    {
        handoff = null;
        if (!LauncherLogic.HandoffAsked(typed))
            return true;
        var current = TargetOf(c)?.Role ?? "planner";
        var agents = _cards.Where(k => !k.Hidden && !LauncherLogic.FollowerRoles.Contains(k.Role)).ToList(); // the target chip's list
        var box = new ComboBox { Margin = new Thickness(0, 10, 0, 0), MinWidth = 240, HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var card in agents)
            box.Items.Add(new ComboBoxItem { Content = ChatName(card, card.Role), Tag = card.Role });
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == current) ?? (box.Items.Count > 0 ? box.Items[0] : null);
        var hosted = new TextBlock { Text = "This agent is hosted: the handoff leaves this PC.", TextWrapping = TextWrapping.Wrap, MaxWidth = 460,
            Margin = new Thickness(0, 8, 0, 0), Foreground = (System.Windows.Media.Brush)FindResource("Muted") };
        string Picked() => (box.SelectedItem as ComboBoxItem)?.Tag as string ?? current;
        void ShowHosted() => hosted.Visibility = HostedAgent(Picked()) ? Visibility.Visible : Visibility.Collapsed;
        box.SelectionChanged += (_, _) => ShowHosted();
        ShowHosted();
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = "Write the handoff and start it in a new chat, or write it here?", TextWrapping = TextWrapping.Wrap, MaxWidth = 460 });
        body.Children.Add(box);
        body.Children.Add(hosted);
        _choiceBody = body;
        var answer = Choose(remote: c.IsCode ? _codeConv?.Id : _chatConv?.Id, "Start this in a new chat?",
            $"Write the handoff and start it in a new chat with {ChatName(CardFor(current), current)}{(HostedAgent(current) ? " (hosted: the handoff leaves this PC)" : "")}, or write it here?",
            ("New chat", "new"), ("Here", "here"), ("Cancel", "cancel")); // the PC shows Choose's own Cancel; the phone gets this one
        if (answer is null or "cancel")
        {
            _handoffCancelled = true; // RemoteSend: the phone's Cancel is no refusal
            return false;
        }
        handoff = new() { ["target"] = answer == "new" ? "new_chat" : "here", ["agent"] = answer == "new" ? Picked() : current };
        return true;
    }

    // The engine's serves_privately for an agent: false for Start with Basalt/Strata and a local model; a remote model is
    // hosted unless its address is this PC or one of the owner's PCs (a shared model included).
    private bool HostedAgent(string role)
    {
        if (StartOf(role) is not null)
            return false;
        var card = CardFor(role);
        string? url = card?.Config.Remote?.BaseUrl;
        if (card is not { IsCustom: true })
            try { url = File.Exists(ActiveConfigPath()) ? LauncherLogic.ReadRemoteRole(ActiveConfigPath(), ConfigRole(role))?.BaseUrl : null; }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or NullReferenceException) { }
        return url is not null && !LauncherLogic.PrimaryShareRemote(new(url, "", "", "")) && !LauncherLogic.ServesPrivately(url);
    }

    private bool _handoffCancelled; // the last AskHandoff was cancelled (RemoteSend clears it before its send)

    // New chat handoffs not started yet (another turn was running): retried when a turn ends. Noted: its "Queued" note is shown.
    private readonly List<(string Origin, string Title, string Prompt, string Agent, bool Noted)> _handoffQueue = new();
    private readonly Dictionary<string, (string Origin, string Title)> _handoffFirst = new(); // a new chat's id -> its origin, until its first reply ends

    // A turn's last finish (FinishChatTurn, not a re-run), its turn current and its conversation saved: a new chat's first
    // reply is noted in its origin; a completed New chat turn's handoff is queued (none: a note says so); the queue starts
    // once this turn has wound down (its own queued messages go first). A failed turn's handoff already sent goes too (its
    // prompt was written); a stopped turn hands nothing off.
    private void AfterHandoffTurn(Conversation origin, ConversationStore.Conversation? originSaved, bool stopped)
    {
        if (originSaved is not null && _handoffFirst.Remove(originSaved.Id, out var first))
            AddHandoffNote(LiveView(first.Origin), _store.Get(first.Origin),
                new($"New chat «{first.Title}» {(_turnCompleted ? "finished its first reply" : "ended without a reply")}", originSaved.Id));
        if (_turnHandoff?.GetValueOrDefault("target") as string == "new_chat" && originSaved is not null)
        {
            if (!stopped && _cur.HandoffEvent is { } ev)
                _handoffQueue.Add((originSaved.Id, LauncherLogic.HandoffTitle(ev.Title, ev.Prompt), ev.Prompt, ev.Agent, false));
            else if (_turnCompleted)
                AddHandoffNote(origin, originSaved, new("No handoff was sent to a new chat"));
        }
        _cur.HandoffEvent = null; // acted on once
        if (_handoffQueue.Count > 0)
            Dispatcher.InvokeAsync(() => Forget(StartQueuedHandoffs()), DispatcherPriority.ContextIdle); // below AfterTurn's SendQueued (Background)
    }

    private bool _handoffStarting; // one pass at a time: a start waits for its request (StartHandoff)

    private async Task StartQueuedHandoffs()
    {
        if (_handoffStarting)
            return;
        _handoffStarting = true;
        try { await StartQueuedHandoffsOnce(); }
        finally { _handoffStarting = false; }
    }

    private bool _handoffRetry; // a retry is due: a dialog held the queue back

    // A dialog open at the PC holds the queue back (a start inside its loop would open the chat under it): retried each second
    // until it closes (or at the next turn's end).
    private async Task RetryHandoffsAfterDialog()
    {
        if (_handoffRetry)
            return;
        _handoffRetry = true;
        do await Task.Delay(1000);
        while (_handoffStarting); // a pass still under way (it may be past this one): the next pass picks it up
        _handoffRetry = false;
        await StartQueuedHandoffs();
    }

    private async Task StartQueuedHandoffsOnce()
    {
        for (var i = 0; i < _handoffQueue.Count; i++)
        {
            var h = _handoffQueue[i];
            if (_store.Get(h.Origin) is not { } origin) // its chat was deleted meanwhile
            {
                Log($"Handoff «{h.Title}» dropped: its chat was deleted");
                _handoffQueue.RemoveAt(i--);
                continue;
            }
            var code = origin.Kind != "chat";
            var agent = CardFor(h.Agent) is not null ? h.Agent : origin.Worker;
            var dialog = System.Windows.Interop.ComponentDispatcher.IsThreadModal || Disabled(this);
            if (dialog)
                Forget(RetryHandoffsAfterDialog());
            var now = LauncherLogic.HandoffStartsNow(_chatBusy, _chatBusy && CanRunAlongside(code ? _code : _chat, agent),
                dialog || _sendingQueued || _process is not null || _loadingRole is not null || _localApiLoading || InCall || InRemote || _remote is not null, _chatQueue.Count + _codeQueue.Count);
            _handoffQueue.RemoveAt(i);
            if (now && await StartHandoff(origin, h.Title, h.Prompt, agent))
            {
                i--;
                continue;
            }
            if (!h.Noted)
                AddHandoffNote(LiveView(h.Origin), origin, new($"Queued: «{h.Title}»"));
            _handoffQueue.Insert(i, h with { Noted = true });
        }
    }

    // The new chat (same kind, group, folders and granted tools as origin), its first message sent with agent; then the view
    // shown before comes back and the reply goes on parked. False: not started (the empty chat is deleted again).
    private async Task<bool> StartHandoff(ConversationStore.Conversation origin, string title, string prompt, string agent)
    {
        var code = origin.Kind != "chat";
        var (wasChat, wasCode, back, worker) = (NavChat.IsChecked == true, NavCode.IsChecked == true, code ? _codeConv?.Id : _chatConv?.Id, _settings.ChatWorker);
        ConversationStore.Conversation? made = null;
        if (!StoreDo(() => made = _store.Create(code ? origin.Folder : "", code ? "code" : "chat")) || made is null)
            return false;
        (made.Title, made.Worker, made.GrantedTools) = (title, agent, origin.GrantedTools?.ToList());
        if (code)
            made.Folders = origin.Folders.ToList();
        StoreDo(() =>
        {
            _store.Save(made);
            if (_store.GroupOf(origin.Id) is { } group)
                _store.MoveToGroup(made.Id, group);
        });
        var queued = new QueuedMessage(prompt, []); // queued: no question, the composer keeps what is typed
        if (code)
        {
            OpenCodeConversation(made.Id);
            if (_codeConv?.Id == made.Id)
                Forget(SendCode(queued: queued));
        }
        else
        {
            if (ChatTurnShown || MultiReplyOn && TurnOf(_chat) is not null)
            {
                if (TurnOf(_chat) is { } shown)
                    Use(shown);
                ParkChatTurn();
            }
            ClearConversation(_chat);
            _chatConv = made;
            _settings.ChatWorker = agent;
            SendChat(queued);
        }
        var turn = TurnOf(code ? _code : _chat); // the refusals come before the first await (the gate above: no load waits)
        // its request reads the view shown (history, summary, session, granted tools, scratch folder): the view stays on the new
        // chat until the request is written (a Strata or Basalt start, a picture's restore can come first) or the turn has ended
        while (turn is { Busy: true, RequestFile: var file } && !(file is not null && File.Exists(file)))
            await Task.Delay(100);
        var started = turn is not null;
        if (back is not null && back != made.Id) // the reply parks (ParkChatTurn, CloseCodeConversation)
        {
            if (code)
                OpenCodeConversation(back);
            else
                OpenChatConversation(back);
        }
        else if (code && !started)
            CloseCodeConversation();
        else if (!code)
        {
            if (TurnOf(_chat) is { } mine)
                Use(mine);
            if (ChatTurnShown)
                ParkChatTurn();
            ClearChatConversation();
            _settings.ChatWorker = worker; // an unsaved new chat was shown: its agent, not the handoff's
        }
        if (wasChat || wasCode)
            ShowView(chat: wasChat);
        if (!started)
        {
            StoreDo(() => _store.Delete(made.Id));
            RefreshSidebarList();
            return false;
        }
        _handoffFirst[made.Id] = (origin.Id, title);
        AddHandoffNote(LiveView(origin.Id), _store.Get(origin.Id), new($"Continued in a new chat: «{title}»", made.Id));
        return true;
    }

    // A conversation's view: shown, or a running reply's parked one (null: only in the store).
    private Conversation? LiveView(string id) =>
        _chatConv?.Id == id ? _chat : _codeConv?.Id == id ? _code
            : _turns.FirstOrDefault(t => t.ParkedConv?.Id == id)?.ParkedView ?? (_codeParked?.Conv?.Id == id ? _codeParked.View : null);

    // A display-only line under origin's last reply: its view and its saved conversation (never the model's messages).
    private void AddHandoffNote(Conversation? view, ConversationStore.Conversation? saved, LauncherLogic.ChatNote note)
    {
        if (view is not null)
        {
            LauncherLogic.AddNote(view.History, note);
            view.Panel.Children.Add(HandoffNoteView(note));
        }
        if (saved is not null && !ReferenceEquals(saved.Messages, view?.History))
        {
            LauncherLogic.AddNote(saved.Messages, note);
            StoreDo(() => _store.Save(saved));
        }
    }

    private TextBlock HandoffNoteView(LauncherLogic.ChatNote note)
    {
        var line = CompactionNote(note.Text);
        if (note.Open is { } id)
        {
            (line.Cursor, line.TextDecorations) = (Cursors.Hand, TextDecorations.Underline);
            line.MouseLeftButtonUp += (_, _) =>
            {
                if (_store.Get(id) is { } c)
                {
                    if (c.Kind == "chat")
                        OpenChatConversation(id);
                    else
                        OpenCodeConversation(id);
                }
            };
        }
        return line;
    }
}
