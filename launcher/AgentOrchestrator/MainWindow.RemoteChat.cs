using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace AgentOrchestrator;

// The chat open in the Chat view while it is the primary's (Remote mode): Id "" until its first send creates it there.
internal sealed class RemoteChat(string name, PrimaryClient client, string id)
{
    public string Name { get; } = name;
    public PrimaryClient Client { get; } = client;
    public string Id { get; set; } = id;
    public bool Code { get; init; } // a code chat: the Code view shows it (ViewOf)
    public string Folder { get; set; } = ""; // a code chat's folder on the primary (its /api/code/{id}); "" until read
    public string Dir { get; set; } = ""; // the folder its files panel shows; "": its own folder
    public CancellationTokenSource? Pump { get; set; } // its event pump (StartRemotePump)
    public TimeSpan? CloseWait { get; set; } // the wait before reopening a stream the primary keeps closing right after hello
    public JsonObject? Commands { get; set; } // the primary's "/" list (/api/commands); null until fetched (RemoteCommands)
    public bool CommandsFetching { get; set; }
    public JsonObject? Prompt { get; set; } // the primary's permission prompt (hello's and state's `prompt`); null: none
    public string? Answered { get; set; } // the nonce of the prompt answered here: its card stays gone until the primary drops it
    public JsonObject? Composer { get; set; } // the primary's composer (/api/composer) the chips show; null until read
    public int ComposerReads { get; set; } // only the latest read applies
}

// Remote mode's sidebar and chat view (SYNCED-BUILD.md 5): the list is the primary's /api/conversations, kept in memory only and
// fetched on focus, on the sidebar showing and every 5 s while the window shows; a row opens that chat's history here. Nothing of
// it is written to this PC's store.
public partial class MainWindow
{
    // The primary's chat the Chat view shows; null: this PC's own (or none in Remote yet). Another one (or none) stops the
    // old one's event pump and ends its live display.
    private RemoteChat? _remote
    {
        get => _remoteChat;
        set
        {
            if (value == _remoteChat)
                return;
            _remoteChat?.Pump?.Cancel();
            EndRemoteLive();
            var wasCode = _remoteChat is { Code: true };
            if (wasCode) // only the open remote chat's view shows one: the Code view goes blank
                ClearConversation(_code);
            _remoteChat = value;
            if (wasCode)
                RemoteCodeClosed(); // its panels too
            RemoteComposerFollow(value);
        }
    }
    private RemoteChat? _remoteChat;
    private Conversation ViewOf(RemoteChat r) => r.Code ? _code : _chat; // the view that shows it

    // Remote entered, or a code chat of the primary's opening: the Code view lets go of this PC's conversation and folder without
    // closing it (CloseCodeConversation writes the store), so Start project, the folder and the chips have nothing here to act on.
    private void DetachLocalCode()
    {
        _codeConv = null;
        ClearConversation(_code);
        CodeExtraFolders.Clear();
        RefreshCodeFolders();
        ProjectPath = ""; // refreshes the header and composer (RefreshCodeFolder); no settings write
    }
    private bool _remoteLive, _remoteSending; // _remoteLive: the primary's turn streams into the Chat view (_chatBusy with no process)

    // The primary: its name and client. The smoke points it at a loopback stub.
    internal Func<Task<(string Name, PrimaryClient Client)?>> _remoteFind = null!;
    private (string Name, PrimaryClient Client)? _remotePrimary; // found once, dropped when it stops answering
    private JsonObject? _remoteList; // its last /api/conversations (memory only)
    private bool _remoteShown, _remoteFetching;
    private DispatcherTimer? _remoteTimer;
    // The primary stopped answering a call or the event pump (PrimaryOfflineBanner, the composer greyed) until one answers again.
    private bool _remoteOffline;
    internal TimeSpan _remoteRetry = TimeSpan.FromSeconds(3); // the first retry while it is away, doubling to 30 s; the smoke shortens it
    private TimeSpan? _remoteWait; // the list refresh's current backoff; null: it answers (every 5 s)

    // A call to the primary answered (true) or found it away (false): the banner, the composer and the refresh's pace follow.
    // The mode never changes by itself.
    private void RemoteReached(bool reached)
    {
        reached |= !InRemote;
        _remoteWait = reached ? null : Backoff(_remoteWait);
        RemoteTimerPace(_remoteWait ?? TimeSpan.FromSeconds(5));
        if (_remoteOffline == !reached)
            return;
        _remoteOffline = !reached;
        RefreshSyncStatus();
        RefreshChatInput();
    }

    // The next wait after `wait`: _remoteRetry first, then doubling to 30 s.
    private TimeSpan Backoff(TimeSpan? wait) => wait is { } w ? TimeSpan.FromTicks(Math.Min(w.Ticks * 2, TimeSpan.FromSeconds(30).Ticks)) : _remoteRetry;

    private void RemoteTimerPace(TimeSpan next)
    {
        if (_remoteTimer is { } t && t.Interval != next)
            t.Interval = next;
    }

    private void InitRemote()
    {
        _remoteFind ??= async () => await FindPrimaryAsync() is { } p ? (p.Name, PrimaryClient.For(p.DnsName)) : null;
        _remoteTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _remoteTimer.Tick += (_, _) => _ = RefreshRemoteListAsync();
        Activated += (_, _) => _ = RefreshRemoteListAsync();
        SidebarList.IsVisibleChanged += (_, _) => { if (SidebarList.IsVisible) _ = RefreshRemoteListAsync(); };
        IsVisibleChanged += (_, _) => RemoteTimerFollow();
        StateChanged += (_, _) => RemoteTimerFollow();
    }

    private void RemoteTimerFollow()
    {
        if (_remoteTimer is not null)
            _remoteTimer.IsEnabled = RemoteNativeShown && IsVisible && WindowState != WindowState.Minimized; // off under the web app (MainWindow.RemoteWeb.cs)
    }

    // RefreshModeSwitch: Remote entered or left (a live Synced <-> Remote switch too). The view and list change sides.
    private void RemoteFollowMode()
    {
        if (_remoteTimer is null)
            InitRemote();
        if (InRemote == _remoteShown)
            return;
        _remoteShown = InRemote;
        RemoteWebShow(InRemote && !_remoteNative); // the primary's web app in place of these views (MainWindow.RemoteWeb.cs)
        (_remotePrimary, _remoteList) = (null, null);
        RemoteReached(true); // a fresh start: no banner until a call finds it away
        RemoteStrip.Visibility = InRemote ? Visibility.Visible : Visibility.Collapsed;
        RemoteStrip.Text = "Looking for the primary…";
        if (ChatTurnShown)
            ParkChatTurn(); // a turn of this PC's carries on, parked
        ClearChatConversation(); // the list follows InRemote
        if (InRemote)
            DetachLocalCode();
        else
            ProjectPath = StartupProject(); // this PC's last folder again, as at startup
        RefreshCodeFolder(); // the empty state's button: New code chat (the primary's) or Add a folder (this PC's)
        RemoteTimerFollow();
        if (InRemote) // after the caller's work: a switch there and straight back fetches nothing
            Dispatcher.InvokeAsync(() => _ = RefreshRemoteListAsync(), DispatcherPriority.Background);
    }

    internal async Task RefreshRemoteListAsync()
    {
        if (!RemoteNativeShown || _remoteFetching) // none under the web app (MainWindow.RemoteWeb.cs)
            return;
        _remoteFetching = true;
        var before = _remoteList?.ToJsonString();
        try
        {
            _remotePrimary ??= await _remoteFind(); // with none, the refresh's backoff spaces FindPrimaryAsync's probes
            _remoteList = _remotePrimary is { } p ? await p.Client.ConversationsAsync() : null;
        }
        catch (Exception x) when (x is RemoteUnavailableException or HttpRequestException)
        {
            (_remotePrimary, _remoteList) = (null, null); // found again next time
        }
        finally
        {
            _remoteFetching = false;
        }
        if (!InRemote)
            return;
        RemoteReached(_remoteList is not null);
        if (_remote is { Id.Length: > 0, Pump: null } back && _remoteList is not null)
            StartRemotePump(back); // the primary answers again: the open chat's pump, whose hello shows its history fresh
        RemoteStrip.Text = _remotePrimary is { } primary ? $"Running on {primary.Name}: files and tools are that PC's" : "The primary isn't reachable";
        if (_remote is null && _chatConv is null && _remotePrimary is { } found) // the blank chat view is a new chat there
            _remote = new(found.Name, found.Client, "");
        if (_remoteList?.ToJsonString() != before)
            RefreshSidebarList(); // rebuilt only on a change, so the hover highlight stays
    }

    // RefreshSidebarList in Remote: New chat, then the primary's projects (groups), recents and project chats. Rows are tagged
    // "remote:<id>", never one of this PC's ids.
    private void AddRemoteList()
    {
        SidebarList.Children.Add(SidebarAction("", "New chat", NewSidebarChat));
        SidebarList.Children.Add(SidebarAction("", "New code chat", NewRemoteCodeChat));
        if (_remoteList is not { } list)
            return;
        IEnumerable<JsonObject> Items(JsonNode? items) => items?.AsArray().OfType<JsonObject>() ?? [];
        void Header(string text)
        {
            var header = new TextBlock { Text = text, Margin = new Thickness(8, 14, 0, 6) };
            header.SetResourceReference(StyleProperty, "SectionHeader");
            SidebarList.Children.Add(header);
        }
        foreach (var group in Items(list["projects"]))
        {
            Header(group["name"]?.ToString() is { Length: > 0 } name ? name : "Group");
            foreach (var item in Items(group["items"]))
                SidebarList.Children.Add(RemoteRow(item, indent: true));
        }
        Header("RECENTS");
        foreach (var item in Items(list["recents"]))
            SidebarList.Children.Add(RemoteRow(item, indent: false));
        if (Items(list["projectChats"]).ToList() is { Count: > 0 } projects)
        {
            Header("PROJECTS");
            foreach (var item in projects)
                SidebarList.Children.Add(RemoteRow(item, indent: false));
        }
    }

    private ToggleButton RemoteRow(JsonObject item, bool indent)
    {
        var id = item["id"]?.ToString() ?? "";
        var row = new ToggleButton
        {
            Content = new TextBlock { Text = item["title"]?.ToString() ?? "", TextTrimming = TextTrimming.CharacterEllipsis },
            Tag = "remote:" + id, IsChecked = _remote?.Id == id, Padding = new Thickness(14, 6, 30, 6), Margin = new Thickness(indent ? 12 : 0, 0, 0, 1),
        };
        row.SetResourceReference(StyleProperty, "NavToggle");
        row.Click += (_, _) => OpenRemoteChat(id, code: item["kind"]?.ToString() == "code");
        return row;
    }

    // A row of the primary's: its history in the Chat view (user and assistant text; pictures, tool chips and contexts are not
    // shown), fetched once, by its event pump on hello.
    internal void OpenRemoteChat(string id, bool code = false)
    {
        if (_remotePrimary is not { } p)
            return;
        EndCall();
        if (ChatTurnShown)
            ParkChatTurn();
        ClearChatConversation();
        if (code && _codeConv is not null) // one of this PC's (opened from Search) leaves the view
            DetachLocalCode();
        _remote = new RemoteChat(p.Name, p.Client, id) { Code = code };
        if (code)
            RemoteCodeOpened(); // its files, changes and run log beside it, read on its hello
        StartRemotePump(_remote);
        ShowView(chat: !code);
        RefreshSidebarList(); // its row highlighted
    }

    // New code chat in Remote (the sidebar's, the Code view's, the Code-view send's toast): the phone's folder browser
    // (web/js/code.js drawDirs/pickFolder) on the primary's /api/fs/dirs, never this PC's folder dialog. "Use this folder" posts
    // {folder} to /api/code/new: the new chat opens in the Code view; a refusal (the workflow root's 409) shows its text and the
    // browser stays open. Nothing is saved here.
    private Func<RemoteFolders, Task>? _remoteFoldersHook; // --remote-smoke drives the browser in place of showing it

    private void NewRemoteCodeChat() => Forget(BrowseRemoteFolders());

    private async Task BrowseRemoteFolders()
    {
        if (_remotePrimary is not { } p)
            return;
        var b = new RemoteFolders(this, p.Name, p.Client);
        await b.Go("");
        if (_remoteFoldersHook is { } hook)
        {
            await hook(b);
            return;
        }
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        cancel.Click += (_, _) => b.Dialog?.Close();
        (b.Use.Style, b.Use.Padding, b.Use.Margin) = ((Style)FindResource("PrimaryButton"), new Thickness(14, 5, 14, 5), new Thickness(8, 0, 0, 0));
        var panel = new StackPanel { Width = 440, Children =
        {
            b.Where, b.Error,
            new ScrollViewer { Content = b.List, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 8, 0, 0) },
            new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0), Children = { b.Use, cancel } },
        } };
        b.Dialog = new DialogShell(this, $"New code chat on {p.Name}: pick a folder", panel) { ShowActivated = !_dialogsQuiet };
        b.Dialog.ShowDialog();
    }

    private sealed class RemoteFolders
    {
        private readonly MainWindow _w;
        private readonly string _name;
        private readonly PrimaryClient _client;
        public string Folder { get; private set; } = ""; // the shown one; "" = the drives (no "Use this folder")
        public List<string> Rows { get; } = []; // as shown: ".." (or "Drives") when inside a folder, then each folder's name
        public StackPanel List { get; } = new();
        public TextBlock Where { get; } = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        public TextBlock Error { get; } = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
        public Button Use { get; } = new() { Content = "Use this folder", Visibility = Visibility.Collapsed };
        public Task Pending { get; private set; } = Task.CompletedTask; // the last row's or Use's call
        public bool Opened { get; private set; } // the new chat opened (and the browser closed)
        public DialogShell? Dialog { get; set; }

        public RemoteFolders(MainWindow w, string name, PrimaryClient client)
        {
            (_w, _name, _client) = (w, name, client);
            Error.SetResourceReference(TextBlock.ForegroundProperty, "WipAmber");
            Use.Click += (_, _) => Pending = Pick();
        }

        public async Task Go(string folder)
        {
            JsonObject r;
            try { r = await _client.DirsAsync(folder); }
            catch (Exception x) when (x is RemoteUnavailableException or HttpRequestException) { Show(x.Message); return; }
            Folder = r["path"]?.ToString() ?? "";
            Where.Text = Folder.Length > 0 ? Folder : _name;
            Use.Visibility = Folder.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            Rows.Clear();
            List.Children.Clear();
            var parent = r["parent"]?.ToString() ?? "";
            if (Folder.Length > 0)
                Add(parent.Length > 0 ? ".." : "Drives", parent);
            foreach (var d in r["dirs"]?.AsArray().OfType<JsonObject>() ?? [])
                Add(d["name"]?.ToString() ?? "", d["path"]?.ToString() ?? "");
            Show(null);
        }

        private void Add(string label, string folder)
        {
            var row = new Button { Content = label, Tag = label, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 1) };
            row.SetResourceReference(FrameworkElement.StyleProperty, "SidebarRow");
            row.Click += (_, _) => Pending = Go(folder);
            Rows.Add(label);
            List.Children.Add(row);
        }

        private async Task Pick()
        {
            if (Folder.Length == 0)
                return;
            (int Status, JsonObject Body) answer;
            try { answer = await _client.CodeNewAsync(Folder); }
            catch (RemoteUnavailableException x) { Show(x.Message); return; }
            if (answer.Status is >= 200 and < 300 && answer.Body["id"]?.ToString() is { Length: > 0 } id)
            {
                Opened = true;
                Dialog?.Close();
                _w.OpenRemoteChat(id, code: true);
                Forget(_w.RefreshRemoteListAsync()); // its row, once the primary lists it
                return;
            }
            Show(answer.Body["error"]?.ToString() is { Length: > 0 } error ? error : $"{_name} refused it (HTTP {answer.Status})");
        }

        private void Show(string? error)
        {
            Error.Text = error ?? "";
            Error.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void ShowRemoteHistory(RemoteChat r, JsonObject conv)
    {
        ClearConversation(ViewOf(r));
        Replay(ViewOf(r), (conv["messages"]?.AsArray().OfType<JsonObject>() ?? []).Select(m => new LauncherLogic.ChatMessage(
            m["role"]?.ToString() ?? "", m["text"]?.ToString() ?? "", DateTimeOffset.TryParse(m["time"]?.ToString(), out var t) ? t : null,
            Stats: m["stats"]?.ToString())).ToList(), ChatTarget()?.Role ?? "");
    }

    // Remote's send (SendOrQueue): the attachments uploaded, then the text, to _remote's chat (a new chat, Id "", takes the
    // returned id and its pump starts). A refusal is its text in a toast and the composer keeps the message; a slash command's
    // notice shows in the view until the history is next shown, never in the history. Nothing goes into this PC's store.
    private async Task SendToPrimary()
    {
        if (_remote is not { } r)
        {
            Toast("The primary isn't reachable", "#F7C873");
            return;
        }
        var view = ViewOf(r);
        var (text, files) = (view.Input.Text.Trim(), AttachmentsOf(view).ToList());
        if (text.Length == 0 && files.Count == 0 || _remoteSending || _remoteOffline) // offline: the text waits in the greyed composer
            return;
        _remoteSending = true; // a second Enter while the first is on its way sends nothing twice
        try
        {
            var uploaded = new List<string>();
            foreach (var file in files)
                uploaded.Add(await r.Client.UploadAsync(file));
            var (status, body) = await r.Client.SendAsync(r.Id, text, uploaded);
            RemoteReached(true);
            if (status != 200)
            {
                Toast(body["error"]?.ToString() is { Length: > 0 } why ? why : $"{r.Name} did not take it (HTTP {status})", "#FF667A");
                return;
            }
            if (view.Input.Text.Trim() == text)
                view.Input.Clear();
            AttachmentsOf(view).RemoveAll(files.Contains);
            RefreshAttachments(view);
            if (_remote != r)
                return;
            if (body["notice"]?.ToString() is { Length: > 0 } notice)
            {
                var line = new TextBlock { Text = notice, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 6, 0, 6), Tag = "RemoteNotice" };
                line.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                view.Panel.Children.Add(line);
                view.Empty.Visibility = Visibility.Collapsed;
            }
            if (r.Id.Length == 0 && body["id"]?.ToString() is { Length: > 0 } id)
            {
                r.Id = id;
                StartRemotePump(r);
                RefreshSidebarList();
                _ = RefreshRemoteListAsync();
            }
        }
        catch (RemoteUnavailableException)
        {
            RemoteReached(false); // the banner says it; the composer keeps the text
        }
        catch (Exception x) when (x is HttpRequestException or IOException)
        {
            Toast($"Could not send to {r.Name}: {x.Message}", "#FF667A");
        }
        finally
        {
            _remoteSending = false;
        }
    }

    // StopWork_Click while the primary's turn streams here.
    private async Task StopPrimary(RemoteChat r)
    {
        try { await r.Client.StopAsync(r.Id); }
        catch (RemoteUnavailableException) { RemoteReached(false); }
        catch (HttpRequestException x)
        {
            Toast($"Could not stop it on {r.Name}: {x.Message}", "#FF667A");
        }
    }

    // What of the primary's events reaches the chat view (through _lines and DrainLines, as a local turn's). The rest (approval,
    // browser, image, computer, tandem_swap, usage, memory_saved, ...) would act on this PC's own tools, models and files.
    private static readonly HashSet<string> RemoteShown = ["delta", "tool", "chat_stage", "status", "done", "tandem", "compacted", "slimmed"];

    private void StartRemotePump(RemoteChat r)
    {
        r.Pump?.Cancel();
        var pump = r.Pump = new CancellationTokenSource();
        _ = Task.Run(() => PumpRemoteAsync(r, pump.Token));
    }

    // The open chat's events, on a pool thread; each applied on the UI thread in order. Busy comes from them alone: hello's and
    // state's busy, saved (the turn's end), and shown output (deltas can come before the state poll's busy). The history is
    // fetched on hello (so once on opening, and fresh on a reconnect), at a turn's start (it holds the sent message) and at its
    // end (it holds the saved reply). Its end leaves r.Pump null, and the list refresh starts it again once the primary answers;
    // the primary gone (a dropped or silent stream) shows the banner at once.
    private async Task PumpRemoteAsync(RemoteChat r, CancellationToken ct)
    {
        var (live, more) = (false, false); // more: an event came after hello
        Exception? end = null, crash = null;
        try
        {
            await foreach (var e in r.Client.EventsAsync(r.Id, ct))
            {
                var kind = e["e"]?.ToString() ?? "";
                more |= kind != "hello";
                if (RemoteRunEvents.Contains(kind)) // a run's: the run log's line only, never _lines (MainWindow.RemoteCode.cs)
                {
                    await Dispatcher.InvokeAsync(() => RemoteCodeEvent(r, e));
                    continue;
                }
                var shown = RemoteShown.Contains(kind);
                if (!shown && kind is not ("hello" or "state" or "saved"))
                    continue;
                var busy = kind is "hello" or "state" ? e["busy"]?.GetValue<bool>() == true : kind != "saved" && (live || kind != "done");
                var history = kind is "hello" or "saved" || busy && !live ? await r.Client.ConversationAsync(r.Id, ct) : null;
                live = busy;
                await Dispatcher.InvokeAsync(() => RemoteEvent(r, e, busy, history));
            }
        }
        catch (RemoteUnavailableException x) { end = x; }
        catch (HttpRequestException x) when (x.StatusCode == System.Net.HttpStatusCode.NotFound) { end = x; }
        catch (OperationCanceledException) { }
        catch (Exception x) { crash = x; } // a malformed event (a busy that is no bool): the pump ends through the tail, which retries
        await Dispatcher.InvokeAsync(() =>
        {
            if (_remote != r || r.Pump?.Token != ct) // closed (the setter ended its display), or another pump took over
                return;
            EndRemoteLive();
            if (crash is not null)
                Log($"Remote chat events from {r.Name}: {crash.GetType().Name}: {crash.Message}");
            if (end is HttpRequestException gone) // a 404 (the chat is gone there): r.Pump stays, so no retry; any other status retries below
            {
                Toast($"Could not open the chat on {r.Name}: {gone.Message}", "#FF667A");
                return;
            }
            r.Pump = null;
            if (end is not null)
                RemoteReached(false);
            // the primary closed it (its app quitting?): the refresh soon finds which. Closed right after hello again and again, it
            // waits longer each time, with no banner (the primary answers)
            else if (_remoteWait is null)
                RemoteTimerPace((r.CloseWait = more ? null : Backoff(r.CloseWait)) ?? _remoteRetry);
        });
    }

    private void RemoteEvent(RemoteChat r, JsonObject e, bool busy, JsonObject? history)
    {
        if (_remote != r) // another chat opened meanwhile
            return;
        if (e["e"]?.ToString() == "hello")
            RemoteReached(true);
        if (history is not null)
        {
            EndRemoteLive();
            ShowRemoteHistory(r, history);
        }
        RemoteCodeEvent(r, e); // the run log's line; hello, done and saved read the panels again
        if (e["e"]?.ToString() is "hello" or "state")
            r.Prompt = e["prompt"] as JsonObject;
        if (e["e"]?.ToString() == "state" && r.Composer is { } composer && ComposerFields.Where(e.ContainsKey).ToList() is { Count: > 0 } fields)
        {
            foreach (var key in fields)
                composer[key] = e[key]?.DeepClone();
            ShowRemoteComposer();
        }
        ShowRemotePrompt(r); // after the history, which wipes the view
        if (!busy)
            EndRemoteLive();
        else if (!_remoteLive && !_chatBusy && _process is null) // _chatBusy: a turn of this PC's (parked) has the chat machinery; _process: a project run has _lines and the pump
            BeginRemoteLive(r);
        if (!_remoteLive)
            return;
        foreach (var node in e["e"]?.ToString() == "hello" ? e["events"]?.AsArray() ?? [] : [e]) // hello: the turn's events so far
            if (node is JsonObject ev && RemoteShown.Contains(ev["e"]?.ToString() ?? ""))
                _lines.Enqueue(LauncherLogic.EventPrefix + ev.ToJsonString());
    }

    // The primary's permission prompt as a card in the chat, as the phone shows it: a choice answers the primary with its nonce.
    // Never this PC's own approval path (AnswerApproval, Choose): its modal could not close when the phone or the primary answers
    // first. The card goes when answered here or when the prompt leaves the primary's state; a new nonce replaces it.
    private void ShowRemotePrompt(RemoteChat r)
    {
        var nonce = r.Prompt?["nonce"]?.ToString() is { } n && n != r.Answered ? n : null;
        var view = ViewOf(r);
        var old = view.Panel.Children.OfType<Border>().FirstOrDefault(b => Equals(b.Tag, "RemoteApproval"));
        if (old is not null && Equals(old.DataContext, nonce))
            return;
        view.Panel.Children.Remove(old);
        if (nonce is null)
            return;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = r.Prompt!["title"]?.ToString(), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = r.Prompt["message"]?.ToString(), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        body.Children.Add(buttons);
        var card = new Border { Tag = "RemoteApproval", DataContext = nonce, Child = body, Padding = new Thickness(12), Margin = new Thickness(0, 6, 0, 6),
            CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderStrong");
        foreach (var choice in r.Prompt["choices"]?.AsArray().OfType<JsonObject>() ?? [])
        {
            var value = choice["value"]?.ToString() ?? "";
            var button = new Button { Content = choice["label"]?.ToString(), Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0) };
            if (buttons.Children.Count == (r.Prompt["choices"]?.AsArray().Count ?? 0) - 1) // the last is the default, as the phone's (an "Allow" first is never it)
                button.Style = (Style)FindResource("PrimaryButton");
            button.Click += async (_, _) =>
            {
                buttons.IsEnabled = false;
                try
                {
                    await r.Client.AnswerAsync(new JsonObject { ["id"] = r.Id, ["nonce"] = nonce, ["choice"] = value });
                    r.Answered = nonce;
                    view.Panel.Children.Remove(card);
                }
                catch (RemoteUnavailableException) { RemoteReached(false); }
                catch (Exception x) when (x is HttpRequestException or IOException) { Toast(x.Message, "#FF667A"); } // the primary's 409 text
                finally { buttons.IsEnabled = true; }
            };
            buttons.Children.Add(button);
        }
        view.Panel.Children.Add(card);
        view.Empty.Visibility = Visibility.Collapsed;
    }

    // ---- the Chat composer's chips in a remote chat: the primary's /api/composer, read on open and after each change; a change
    // posts there as the phone does. This PC's settings are never touched: a local chat (or leaving Remote) shows them again.
    // Image Gen is hidden: its dropdown edits this PC's image settings.
    private static readonly string[] ComposerFields = ["search", "research", "tools", "vision", "effort", "efforts", "worker", "workers", "granted"];

    private void RemoteComposerFollow(RemoteChat? r)
    {
        if (r is not null)
        {
            ShowRemoteComposer();
            _ = ReadRemoteComposer(r);
            return;
        }
        ChatImageGenToggle.Visibility = Visibility.Visible;
        foreach (var t in new[] { ChatSearchToggle, ChatResearchToggle, ChatToolsToggle }) // ShowRemoteComposer greyed them when the read failed
            t.IsEnabled = true;
        ChatTargetChip.IsEnabled = true;
        RefreshExtras();
        RefreshChatTarget();
        RefreshGrantedChips();
    }

    private async Task ReadRemoteComposer(RemoteChat r)
    {
        var mine = ++r.ComposerReads;
        try
        {
            var composer = await r.Client.ComposerAsync(r.Id.Length > 0 ? r.Id : null);
            if (mine == r.ComposerReads)
                r.Composer = composer;
        }
        catch (RemoteUnavailableException) { RemoteReached(false); }
        catch (HttpRequestException) { }
        if (_remote == r)
            ShowRemoteComposer();
    }

    // The change, with the chat's id, as the phone posts it; a refusal toasts its text and the chips go back to the primary's state.
    private async void SetRemoteComposer(JsonObject change)
    {
        if (_remote is not { } r)
            return;
        change["id"] = r.Id;
        try
        {
            var (status, body) = await r.Client.SetComposerAsync(change);
            if (status != 200)
                Toast(body["error"]?.ToString() ?? $"{r.Name} refused the change ({status})", "#FF667A");
        }
        catch (RemoteUnavailableException) { RemoteReached(false); }
        catch (Exception x) when (x is HttpRequestException or IOException) { Toast(x.Message, "#FF667A"); }
        ShowRemoteComposer();
        await ReadRemoteComposer(r);
    }

    private static IEnumerable<(string Value, string Label)> RemoteWorkers(JsonObject? c) =>
        c?["workers"]?.AsArray().OfType<JsonObject>().Select(w => (w["role"]?.ToString() ?? "", w["name"]?.ToString() ?? w["role"]?.ToString() ?? "")) ?? [];

    private static string[] RemoteEfforts(JsonObject? c) => c?["efforts"]?.AsArray().Select(e => e?.ToString() ?? "").ToArray() ?? [];

    // The chips over what the local refreshes set (each calls this last); nothing while the chat is this PC's.
    private void ShowRemoteComposer()
    {
        if (_remote is not { } r || ChatChipRow is null)
            return;
        var c = r.Composer;
        ChatImageGenToggle.Visibility = Visibility.Collapsed;
        foreach (var (toggle, key) in new[] { (ChatSearchToggle, "search"), (ChatResearchToggle, "research"), (ChatToolsToggle, "tools"), (ChatVisionToggle, "vision") })
            (toggle.IsChecked, toggle.IsEnabled) = (c?[key]?.GetValue<bool>() == true, c is not null);
        var worker = c?["worker"]?.ToString() ?? "";
        (ChatEffortChip.Content, ChatEffortChip.IsEnabled, ChatEffortChip.ToolTip) = (EffortChip(c?["effort"]?.ToString() ?? ""), RemoteEfforts(c).Length > 0, $"How much the worker on {r.Name} thinks before it answers");
        (ChatTargetChip.Content, ChatTargetChip.IsEnabled) = ($"To: {(c is null ? "…" : RemoteWorkers(c).FirstOrDefault(w => w.Value == worker).Label ?? worker)}  ▾", c is not null);
        foreach (var old in ChatChipRow.Children.OfType<FrameworkElement>().Where(x => x.Tag is "granted").ToList())
            ChatChipRow.Children.Remove(old);
        foreach (var g in c?["granted"]?.AsArray().OfType<JsonObject>() ?? [])
        {
            var tool = g["tool"]?.ToString() ?? "";
            ChatChipRow.Children.Add(GrantedChip(g["name"]?.ToString() ?? tool, $"Turned on for this chat on {r.Name}", () => SetRemoteComposer(new JsonObject { ["ungrant"] = tool })));
        }
    }

    // The effort or worker chip's menu in a remote chat: the primary's choices; a pick posts {key: value}.
    private ContextMenu RemoteComposerMenu(FrameworkElement chip, string key, IEnumerable<(string Value, string Label)> choices)
    {
        var menu = NewPresetMenu(chip);
        menu.Placement = PlacementMode.Top;
        foreach (var (value, label) in choices)
        {
            var item = PresetItem(label, () => SetRemoteComposer(new JsonObject { [key] = value }));
            item.IsChecked = value == _remote?.Composer?[key]?.ToString();
            menu.Items.Add(item);
        }
        return menu;
    }

    // The primary's turn as a local one streams (StartTurn's reply and busy state, with no message of its own: the history shows it).
    private void BeginRemoteLive(RemoteChat r)
    {
        _remoteLive = true;
        (_turn, _pendingUser, _chatError, _chatStopRequested) = (ViewOf(r), null, null, false);
        _activeRole = null;
        _reply = AddReply(ChatTarget()?.Role ?? "");
        SetChatBusy(true);
        StartPump();
    }

    // Its end, as FinishChatTurn's display part; never FinishChatTurn itself, which saves to this PC's store.
    private void EndRemoteLive()
    {
        if (!_remoteLive)
            return;
        StopPump();
        DrainLines();
        FlushMarkdown();
        EndChatBlock();
        if (_reply is { } reply)
            reply.Status.Visibility = Visibility.Collapsed;
        foreach (var card in _cards)
        {
            card.ClearLive();
            card.IsActive = false;
            card.Status = "Idle";
        }
        _activeRole = null;
        _remoteLive = false;
        SetChatBusy(false);
    }
}
