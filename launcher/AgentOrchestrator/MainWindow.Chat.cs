using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AgentOrchestrator;

// Chat view: a conversation with one worker, which may delegate parts to the others.
// Every message starts one `orchestrator.py --chat` process; its events stream into the reply under construction.
// The Code view's conversation (MainWindow.Code.cs) runs on the same plumbing: one turn at a time, of either kind.
public partial class MainWindow
{
    // A reply's own state (_chatProcess, _reply, _turn, ...) lives in its ChatTurn (MainWindow.Turns.cs).

    // A conversation kind's own controls, history and scroll state.
    private sealed class Conversation
    {
        public required bool IsCode;
        public required StackPanel Panel;
        public required ScrollViewer Scroll;
        public required FrameworkElement Empty;
        public required Button Jump, Send, Stop, Plus, Chip;
        public required TextBox Input;
        public required TextBlock Hint, Busy;
        public readonly List<LauncherLogic.ChatMessage> History = new();
        public int LastTurn; // _turnId of its latest turn: Multi tells its own suggestion's turn by it (SuggestionLine)
        public string? SuggestWebId; // Multi: the phone stream its latest turn's suggestion goes to ("suggesting")
        public int Opened; // counted up by ClearConversation: another conversation shows here now (a late dictated phrase checks it)
        public bool Follow = true;
        public long Tokens; // all turns of this conversation (saved with it)
        public string? Summary; // the engine's summary of History[..SummaryCovers] (history_compacted; saved with it)
        public int SummaryCovers;
        public bool MemoryUsed; // memory touched a turn (memory_used; saved with it): the engine refuses hosted models
        public string? Scratch; // the temp folder a chat without a project works in: kept across its turns, so its files stay
        public (string File, string Line)? LastPicture; // the chat's last generated picture, for the model with the next message only
        public bool Owns(object o) => o == Input || o == Send || o == Stop || o == Scroll || o == Jump || o == Plus || o == Chip;
    }

    private Conversation _chat = null!, _code = null!; // _turn (its ChatTurn's): the conversation of the running (or last) turn

    // A chat turn keeps running while the user opens another chat: its view (panel, history, context) is parked off screen and
    // keeps streaming there (_parked, _parkedConv, _parkedContext, _parkedContexts: its ChatTurn's); opening that chat again
    // brings it back, and the turn's end saves it wherever it is.

    // The saved conversation a reply or project run is using (null: none): it cannot be deleted meanwhile.
    private string? RunningId => _process is not null ? CodeConvOf(RunConv)?.Id : !_chatBusy ? null : _turn.IsCode ? CodeConvOf(_turn)?.Id : _parked is not null ? _parkedConv?.Id : _chatConv?.Id;

    private bool ChatTurnShown => _chatBusy && !_remoteLive && !_turn.IsCode && _turn == _chat; // the primary's turn is never parked here

    private void ParkChatTurn()
    {
        var turn = _parked = _chat;
        (_parkedConv, _parkedContext, _parkedContexts) = (_chatConv, _chatContext, new(_chatContexts));
        var panel = new StackPanel { Margin = turn.Panel.Margin, MaxWidth = turn.Panel.MaxWidth };
        _chat = new Conversation { IsCode = false, Panel = panel, Scroll = ChatScroll, Empty = ChatEmpty, Jump = ChatJumpPill, Send = ChatSend, Stop = ChatStop,
            Plus = ChatPlus, Chip = ChatTargetChip, Input = ChatInput, Hint = ChatHint, Busy = ChatBusyText };
        // what the turn still touches while it streams: stand-ins, so the chat on screen is left alone
        (turn.Scroll, turn.Empty, turn.Jump) = (new ScrollViewer(), new StackPanel(), new Button());
        ChatScroll.Content = panel;
        _chatConv = null;
    }

    private void UnparkChatTurn()
    {
        var turn = _parked!;
        (turn.Scroll, turn.Empty, turn.Jump, turn.Follow) = (ChatScroll, ChatEmpty, ChatJumpPill, true);
        _chat = turn;
        ChatScroll.Content = turn.Panel;
        ChatEmpty.Visibility = turn.Panel.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _chatConv = _parkedConv;
        ShowContext(false, null);
        foreach (var (role, s) in _parkedContexts)
            _chatContexts[role] = s;
        ShowContext(false, _parkedContext);
        (_parked, _parkedConv, _parkedContext, _parkedContexts) = (null, null, null, new());
        Jump(turn);
    }

    // The running turn's context: shown, or kept for its parked view.
    private void TurnContext(ContextSnapshot? s)
    {
        if (_turn == _parked)
        {
            _parkedContext = s;
            if (s?.Role is { } role)
                _parkedContexts[role] = s;
        }
        else if (ParkedOf(_turn) is not null) // a Code reply parked: kept with its view
        {
            if (s is not null)
                CodeContextOf(_turn, s);
        }
        else if (_turn.IsCode && s is not null)
            SetCodeContext(s);
        else
            ShowContext(_turn.IsCode, s);
    }
    private List<LauncherLogic.ChatMessage> _chatHistory => _chat.History;
    private Conversation ConvOf(object sender) => _code.Owns(sender) ? _code : _chat;
    private RoleCard? TargetOf(Conversation c) => c.IsCode ? CodeTarget() : ChatTarget();

    // One assistant reply: sections (thinking, Plan / Draft / Review) above the prominent answer.
    private sealed class ChatReply
    {
        public StackPanel Content = null!;
        public TextBlock Status = null!;
        public Button Copy = null!;
        public Button Speak = null!; // read aloud / stop (MainWindow.SpeakOut.cs)
        public string Role = "";     // the worker that wrote it: its voice reads it
        public StackPanel Footer = null!; // timestamp and copy icon, shown once the reply is complete
        public TextBlock Stamp = null!;
        public TextBlock Stats = null!; // the footer's call / turn / task tokens
        public string? Last, Pending; // stats of the last call; of a call whose text streamed into the answer, not yet shown
        public long TurnTokens;
        public long Started = Stopwatch.GetTimestamp(); // the turn's start, for its length in the footer
        public string Stage = "answer", StageTitle = "";
        public string? LastRole; // the model whose block was added last, to rule off the next model's
        public StreamBlock? Block;
        public TextBox? Answer; // the answer as it streams (plain text); hidden once the final reply is rendered
        public RichTextBox? Rendered; // the answer as formatted Markdown, re-rendered as it streams
        public readonly StringBuilder AnswerText = new();
        public readonly List<string> Earlier = new(); // answer text that streamed before a tool call: shown, and saved with the final reply
        public int ToolCalls; // the turn's tool calls, and the lines each file got (name -> added, removed): the chips under the work
        public readonly Dictionary<string, (int Added, int Removed)> Files = new();
        public readonly Dictionary<string, List<LauncherLogic.FileEdit>> Edits = new(); // each file's replaces, in order
        public string? Final;
    }

    private void InitChat()
    {
        _chat = _turn = new Conversation { IsCode = false, Panel = ChatPanel, Scroll = ChatScroll, Empty = ChatEmpty, Jump = ChatJumpPill, Send = ChatSend, Stop = ChatStop,
            Plus = ChatPlus, Chip = ChatTargetChip, Input = ChatInput, Hint = ChatHint, Busy = ChatBusyText };
        _code = new Conversation { IsCode = true, Panel = CodePanel, Scroll = CodeScroll, Empty = CodeEmpty, Jump = CodeJumpPill, Send = CodeSend, Stop = CodeStop,
            Plus = CodePlus, Chip = CodeTargetChip, Input = CodeInput, Hint = CodeHint, Busy = CodeBusyText };
        RefreshExtras();
        RefreshPermissions();
        InitAttachments();
        InitComposerLanding();
        InitNotify();
        InitStartup();
        InitComputer();
        RefreshPonytailSetting();
        if (CardFor(_settings.ChatWorker) is null)
            _settings.ChatWorker = "planner";
        RefreshSettingsControls(); // MainWindow.SyncApply.cs
        ApplyChatWidth();
        ShowContext(false, null);
        ShowContext(true, null);
        RefreshChatTarget();
        RefreshChatInput();
    }

    private RoleCard? ChatTarget() => TalkTarget(_settings.ChatWorker);

    // A worker a conversation may talk to (shown, not VOICE), else the lead.
    private RoleCard? TalkTarget(string? role) => CardFor(role ?? "") is { Hidden: false, Role: not "voice" } target ? target : CardFor("planner");

    private static string ChatName(RoleCard? card, string role) =>
        card is { IsCustom: true } ? card.Title : role == "planner" ? "Lead" : RoleName(role);

    private static string RoleName(string role) => role.Length == 0 ? role : char.ToUpperInvariant(role[0]) + role[1..];

    private void RefreshChatTarget()
    {
        var target = ChatTarget();
        ChatTargetChip.Content = TandemChip(_chat) ?? $"To: {ChatName(target, target?.Role ?? "")}  ▾";
        RefreshLeadChip();
        RefreshCardVisibility();
        RefreshEffort();
        RefreshPresetButtons();
        RefreshVision();
        RefreshContextPins(); // the Lead and Partner (and whether they get a card each) follow the chat's worker and pair
    }

    // The Code view talks to its conversation's worker (the lead unless a chat moved there): its chip names it; its model
    // shows in the dropdown.
    private void RefreshLeadChip() => CodeTargetChip.Content = TandemChip(_code) ?? $"{ChatName(CodeTarget(), CodeTarget()?.Role ?? "")}  ▾";

    // Both views: the Implementer and Reviewer tabs and rail dots follow the workflow mode (AppSettings.AddedRoles); a role it
    // leaves out runs as LEAD (the planner), and its tab lists the roles it covers.
    private void RefreshCardVisibility()
    {
        var chat = ChatShown; // Chat shows LEAD (and PARTNER in Tandem) and the agents added to it; Code follows the workflow mode
        var tandem = _settings.WorkflowMode == "tandem";
        foreach (var card in _cards)
            card.Hidden = card.Role == Tandem.Partner ? !tandem : chat ? card.Role != "planner" && !_settings.ChatCards.Contains(card.Role)
                : card.IsBuiltIn && card.Role is not ("planner" or "voice") && !_settings.AddedRoles.Contains(card.Role);
        if (CardFor("planner") is { } main)
        {
            var covered = Roles.Where(r => r == "planner" || r != Tandem.Partner && !LauncherLogic.FollowerRoles.Contains(r) && CardFor(r) is not { Hidden: false }).Select(RoleName).ToList();
            main.Covers = covered.Count > 1 ? string.Join(" · ", covered) : ""; // no Covers line for the planner alone
        }
        if (_shownWorker is { Hidden: true })
            SelectWorker(CardFor("planner"));
        // The groups: LEAD and VOICE always work; the Implementer, Reviewer and custom workers only when the workflow or
        // the lead calls them. A line in the Target agent track starts the helpers, which are a little fainter.
        var firstHelper = true;
        foreach (var card in _cards.Where(c => !c.Hidden))
        {
            var core = card.Role is "planner" or "voice" or Tandem.Partner; // Tandem's PARTNER works with LEAD
            card.GroupStart = !core && firstHelper;
            card.GroupOpacity = core ? 1 : 0.82;
            firstHelper &= core;
        }
        PushReading(); // the Text to Speech tab's worker rows follow the shown cards
    }

    // Chat's own agents and presets; the test build has one set for every conversation (Code's)
    private bool ChatShown => !AppSettings.Unified && NavChat.IsChecked == true;

    // The workers c's target chip lists below Options…: LEAD, the shown roles and the custom workers (Remote API ones, say),
    // in Code as in Chat. Hidden follows the view on screen.
    private List<RoleCard> ListedWorkers(Conversation c) => _cards.Where(k => !k.Hidden && !LauncherLogic.FollowerRoles.Contains(k.Role)).ToList(); // VOICE only talks in calls

    // Send, the stop icon beside it while a reply or a project run is using the models, the lock while a reply streams,
    // and why sending is unavailable. A turn of either kind locks both.
    private void RefreshChatInput()
    {
        if (_chat is null)
            return; // before InitChat
        var runActive = _process is not null;
        foreach (var c in new[] { _chat, _code })
        {
            var own = MultiReplyOn ? TurnOf(c) : _chatBusy && _turn == c ? _cur : null; // Multi: c's own reply, whichever is current
            var mine = own is not null;
            // the target chip (the picker) stays open too: a change applies from the next message (PickWorkflow)
            c.Stop.Visibility = (MultiReplyOn && _turns.Count > 0 ? mine : _chatBusy) || runActive ? Visibility.Visible : Visibility.Collapsed; // Multi: its own reply's
            var hasInput = c.Input.Text.Trim().Length > 0 || AttachmentsOf(c).Count > 0;
            var away = _remoteOffline; // Remote with the primary away: greyed, the text kept (MainWindow.RemoteChat.cs)
            c.Input.IsEnabled = !away;
            c.Send.IsEnabled = !runActive && _workflowRoot is not null && hasInput && !away;
            c.Send.Visibility = hasInput ? Visibility.Visible : Visibility.Collapsed;
            c.Send.ToolTip = mine ? "Interrupt (Enter): stops the reply and sends this, then it carries on; Ctrl+Enter steers it in instead"
                : Queues(c) ? "Queue (Enter): sent when the current reply finishes" : "Send (Enter)";
            // The status sits beside the stop square (top row); the bottom row keeps only the idle hint.
            var queued = QueueOf(c).Count > 0 ? $" {QueueOf(c).Count} queued." : "";
            var status = runActive ? $"A project run is using the models; {(c.IsCode ? "Code" : "chat")} is available when it finishes."
                : mine ? "Replying…" + queued : WaitsForSlot(c) && QueueOf(c).Count > 0 ? "Waiting for a free slot…" : _chatBusy ? $"{(_turn.IsCode == c.IsCode ? (c.IsCode ? "Another conversation's" : "Another chat's") : c.IsCode ? "A chat" : "A Code")} reply is using the models;" + queued
                : "";
            // A model loading (Strata starting: a turn waiting for it, a start after a picture, the pill's; Load models; a turn's own
            // model load): a spinner and what loads in the box
            string? loading = null;
            if (_strataState == "starting")
            {
                var since = DateTime.Now - _strataSince;
                loading = (mine && _strataWaitCts is not null ? "Starting Strata, the message goes when it is ready… " : "Strata is starting… ")
                    + $"{(int)since.TotalMinutes}:{since.Seconds:00}";
            }
            else if (_basaltState == "starting")
            {
                var since = DateTime.Now - _basaltSince;
                loading = (mine && _basaltWaitCts is not null ? "Starting Basalt, the message goes when it is ready… " : "Basalt is starting… ")
                    + $"{(int)since.TotalMinutes}:{since.Seconds:00}";
            }
            else if (_loadingRole is not null)
                loading = $"Loading {_loadingTitle}…";
            else if (_chatBusy && (MultiReplyOn && own is not null ? own : _cur).Loading is { } turnLoading) // Multi: c's own reply's
                loading = $"Loading the {turnLoading} model…";
            if (loading is not null)
                status = loading + (status.Length > 0 && !mine ? " · " + status : "");
            var spinning = loading is not null;
            var spin = c.IsCode ? CodeStrataSpin : ChatStrataSpin;
            if ((spin.Visibility == Visibility.Visible) != spinning)
            {
                spin.Visibility = spinning ? Visibility.Visible : Visibility.Collapsed;
                spin.RenderTransform.BeginAnimation(RotateTransform.AngleProperty, spinning
                    ? new System.Windows.Media.Animation.DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever } : null);
            }
            c.Busy.Margin = new Thickness(spinning ? 18 : 0, 0, 8, 0);
            c.Busy.Text = status;
            c.Busy.ToolTip = status;
            c.Busy.Visibility = status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            // Placeholder, as Claude's: in the empty box only, saying what Enter does now.
            c.Hint.Text = runActive ? "" : own is not null ? (own.Steers ? "Enter interrupts · Ctrl+Enter steers" : "Enter interrupts · Ctrl+Enter queues")
                : _chatBusy && Queues(c) ? "Enter to queue for later, Shift+Enter for a new line" : ShownSuggestion(c) ?? "Enter to send, Shift+Enter for a new line";
            c.Hint.Visibility = c.Input.Text.Length == 0 && c.Hint.Text.Length > 0 && _dictationBox != c.Input ? Visibility.Visible : Visibility.Collapsed;
        }
        ChatKeepToggle.IsEnabled = !_chatBusy;
        MultiModelOptions.IsEnabled = !_chatBusy && !runActive; // the engine reads it when it starts
        LoadModelsButton.IsEnabled = !_chatBusy && !runActive && _loadingRole is null;
        LoadModelsDot.Fill = _loadingRole is not null ? StrataAmber : ModelsLoaded ? StrataGreen : StrataGrey; // the pill's dot, as Strata's
        var loadPulse = _loadingRole is not null && SystemParameters.ClientAreaAnimation;
        if (loadPulse != _loadModelsPulse)
        {
            _loadModelsPulse = loadPulse;
            LoadModelsDot.BeginAnimation(OpacityProperty, loadPulse ? new System.Windows.Media.Animation.DoubleAnimation(1, 0.3, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever } : null);
        }
        CodeFoldersList.IsEnabled = AddCodeFolderButton.IsEnabled = !_chatBusy && !runActive;
        var hasMd = HasProjectMd();
        var runs = IsProjectShown && _settings.WorkflowMode != "tandem" && !InRemote; // projects only, no project runs in Tandem, none on this PC in Remote
        CodeChipBar.Visibility = InRemote ? Visibility.Collapsed : Visibility.Visible; // Remote: every Code chip is this PC's (settings, permissions, workers)
        CodeStartButton.Visibility = runs ? Visibility.Visible : Visibility.Collapsed;
        CodeStartButton.IsEnabled = !_chatBusy && !runActive && _workflowRoot is not null && hasMd && runs; // off: Ctrl+Enter starts nothing
        CodeProjectButton.Content = IsProjectShown ? "Project  \u25BE" : "Folders…";
        CodeStartButton.ToolTip = hasMd ? "Start or resume the project run in this folder (Ctrl+Enter)"
            : "This folder has no PROJECT.md: create one with a model or add one to start the project";
        CodeProjectButton.IsEnabled = !_chatBusy && !runActive && SelectedProjectPath().Length > 0 && !InRemote;
    }

    // ---- worker menu (+ button and target chip)

    private ContextMenu BuildWorkerMenu(FrameworkElement target, Conversation? c = null, IEnumerable<RoleCard>? cards = null)
    {
        c ??= _chat;
        RefreshSetupProblems();
        var menu = new ContextMenu { PlacementTarget = target, Placement = PlacementMode.Top };
        foreach (var card in cards ?? _cards.Where(k => !k.Hidden))
        {
            var name = ChatName(card, card.Role);
            var detail = AgentDetail(card); // its model (or Start with preset) and what runs it
            var broken = card.IsCustom ? card.SetupProblem : null;
            object header = broken is null ? name : $"{name}  —  {broken}";
            if (broken is null && !(LauncherLogic.FollowerRoles.Contains(card.Role) && card.FollowsMain)) // a follower on the Lead's model has none of its own
            {
                // Load: this worker's model now, before the first message (as the title bar's Load models), without picking it
                var load = new Button { Content = "⤓ Load", FontSize = 11, Padding = new Thickness(7, 1, 7, 1), Margin = new Thickness(14, 0, 0, 0),
                    ToolTip = $"Load {name}'s model now, so the first reply doesn't wait for it", IsEnabled = !_chatBusy && _loadingRole is null && _process is null };
                load.SetResourceReference(StyleProperty, "GhostButton");
                System.Windows.Automation.AutomationProperties.SetName(load, "Load " + name);
                load.Click += (_, e) =>
                {
                    e.Handled = true;
                    menu.IsOpen = false;
                    Forget(LoadRoleAsync(card.Role, card.Title));
                };
                DockPanel.SetDock(load, Dock.Right);
                header = new DockPanel { LastChildFill = true, Children = { load, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center } } };
            }
            var item = new MenuItem
            {
                Header = header,
                IsChecked = card.Role == TargetOf(c)?.Role,
                IsEnabled = broken is null,
                InputGestureText = broken is null ? detail : "", // the chip names only the worker: its model shows here
                ToolTip = broken is null ? detail : card.SetupTip,
                Tag = card.Role,
            };
            item.Click += (_, _) => PickWorker(c, card.Role);
            menu.Items.Add(item);
        }
        return menu;
    }

    // Picking a worker makes it Chat's target, or the open Code conversation's (saved with it; a new one starts on the last pick).
    private void PickWorker(Conversation c, string role)
    {
        if (c.IsCode)
        {
            if (TalkTarget(role)?.Role != role || !EnsureCodeConversation(SelectedProjectPath()) || _codeConv is not { } conv) // a hidden worker: no change
                return;
            conv.Worker = role;
            StoreDo(() => _store.Save(conv));
            _settings.CodeTalkWorker = role; // the next new Code conversation starts on it too
            _settings.Save();
        }
        else
        {
            _settings.ChatWorker = role;
            _settings.Save();
        }
        RefreshChatTarget();
        c.Input.Focus();
    }

    private void PickChatWorker(string role) => PickWorker(_chat, role);

    // The target chip: the picker (upward): the workflow, its role columns of agents, the purpose, Model settings….
    private void ChatTarget_Click(object sender, RoutedEventArgs e)
    {
        var chip = (Button)sender;
        var c = ConvOf(sender);
        if (chip == ChatTargetChip && _remote is { } r) // a remote chat: the primary's workers, picked there
        {
            (chip.ContextMenu = RemoteComposerMenu(chip, "worker", RemoteWorkers(r.Composer))).IsOpen = true;
            return;
        }
        (chip.ContextMenu = BuildPicker(chip, c)).IsOpen = true; // every workflow: its role columns (MainWindow.TandemPicker.cs)
    }

    // The phone's route for a Purpose pick (WebSaveWorker: the desktop Save's data part with the new purpose); a refusal is a toast.
    private async Task SaveChatPurpose(string role, string purpose)
    {
        var (status, body) = await WebWorkerPost(role + "/save", JsonSerializer.SerializeToElement(new { fields = new { }, purpose }));
        if (status != 200)
            Toast("The purpose was not saved: " + (JsonSerializer.SerializeToNode(body) is { } why ? why["error"]?.ToString() ?? why["errors"]?.ToJsonString() : ""), "#FF667A");
        RefreshChatTarget();
    }

    // The target's worker tab (Code: the lead's, the Planner).
    private void OpenModelOptions(Conversation c) => OpenWorkerTab(TargetOf(c));

    // Centered: the conversations keep ChatWidth in the middle of the column (a Stretch element narrower than its slot is
    // centered); off: they fill it. The roomier reading sizes keep lines at a comfortable length, as ChatGPT does.
    private double ChatWidth => _settings.ReadingSize == "compact" ? 860 : 800;

    // The reading size's text: replies and the user's messages.
    private double ReadingFont => _settings.ReadingSize switch { "compact" => 14, "large" => 17.5, _ => 16 };

    private void ApplyChatWidth()
    {
        Markdown.Roomy = _settings.ReadingSize != "compact";
        foreach (var part in new FrameworkElement?[] { _chat.Panel, _parked?.Panel, CodePanel, ChatComposer, CodeComposer, ChatTodo, CodeTodo }.OfType<FrameworkElement>())
            part.MaxWidth = _settings.CenterChat ? ChatWidth : double.PositiveInfinity;
    }

    private void SuggestNext_Click(object sender, RoutedEventArgs e)
    {
        _settings.SuggestNext = SuggestNextToggle.IsChecked == true;
        _settings.Save();
        DropSuggestion(); // off: the one shown goes too; on: the next reply brings one
        if (!_settings.SuggestNext)
            PublishWebEvent(_suggestWebId, JsonSerializer.Serialize(new { e = "suggestion", text = "" })); // and the phone's chip
    }

    private void ContextPercent_Click(object sender, RoutedEventArgs e)
    {
        _settings.ContextPercent = ContextPercentToggle.IsChecked == true;
        _settings.Save();
        RefreshContextPins();
    }

    private static void SelectTagged(ComboBox box, string tag) =>
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag) ?? box.Items[0];

    // Reading size: the messages on screen take it now (a streaming reply's rest renders in it too).
    private void ReadingSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ReadingSizeBox.SelectedItem is not ComboBoxItem { Tag: string size } || size == _settings.ReadingSize)
            return;
        var old = ReadingFont;
        _settings.ReadingSize = size;
        _settings.Save();
        ApplyChatWidth();
        RefreshContextPins();
        foreach (var panel in new[] { _chat.Panel, _parked?.Panel, CodePanel }.OfType<Panel>())
            Restyle(panel, old);
    }

    // The answers' and user messages' text (thinking and tool output keep their smaller size) and the replies' footers.
    private void Restyle(DependencyObject root, double old)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().ToList())
        {
            if (child is TextBox { FontStyle: var style } box && style != FontStyles.Italic && box.FontSize == old)
                box.FontSize = ReadingFont;
            if (child is TextBlock emojiBubble && emojiBubble.FontSize == old) // a message with emoji (Markdown.EmojiTextBlock)
                emojiBubble.FontSize = ReadingFont;
            if (child is RichTextBox { Tag: MarkdownState state } view)
            {
                Render(view);
                continue;
            }
            Restyle(child, old);
        }
    }

    // --ui-smoke: a reading size re-renders the reply on screen in its text size and spacing (a first heading with no room
    // above it), and the emoji setting goes with the next request.
    private bool ReadingSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine($"ui-smoke: reading size: {what}"); return false; }
        var (size, emoji, turn) = (_settings.ReadingSize, _settings.Emoji, _turn);
        RichTextBox? View() => SmokeFind<RichTextBox>(_chat.Panel, v => v.Tag is MarkdownState);
        try
        {
            ClearConversation(_chat);
            Replay(_chat, [new("user", "Hi"), new("assistant", "## Plan\n\nFirst paragraph.\n\nSecond paragraph.")], "planner");
            foreach (var (tag, font, roomy) in new[] { ("large", 17.5, true), ("compact", 14.0, false), ("comfortable", 16.0, true) })
            {
                SelectTagged(ReadingSizeBox, tag);
                if (View() is not { Document: var doc } || doc.FontSize != font || Markdown.Roomy != roomy || doc.Blocks.FirstBlock.Margin.Top != 0 ||
                    ((Paragraph)doc.Blocks.LastBlock).Margin.Bottom != (roomy ? 14 : 8))
                    return Fail($"{tag}: {View()?.Document.FontSize}");
            }
            SelectTagged(EmojiBox, "none");
            if (System.Text.Json.Nodes.JsonNode.Parse(LauncherLogic.BuildChatRequest("planner", [], CurrentExtras()))?["emoji"]?.GetValue<string>() != "none" || _settings.Emoji != "none")
                return Fail("the emoji setting");
            return true;
        }
        finally
        {
            SelectTagged(ReadingSizeBox, size);
            SelectTagged(EmojiBox, emoji);
            ClearConversation(_chat);
            _turn = turn;
        }
    }

    // The status bar's eye: the folder path shown or hidden (for screenshots), saved.
    private void FooterPath_Click(object sender, RoutedEventArgs e)
    {
        _settings.ShowFooterPath = !_settings.ShowFooterPath;
        _settings.Save();
        ShowFooterPath();
    }

    private void ShowFooterPath()
    {
        FooterLeft.Visibility = _settings.ShowFooterPath ? Visibility.Visible : Visibility.Hidden;
        FooterPathGlyph.Text = _settings.ShowFooterPath ? "" : ""; // an eye; the eye struck through
        FooterPathToggle.ToolTip = _settings.ShowFooterPath ? "Hide the folder path" : "Show the folder path";
    }

    // Code's Reviewer chip: the Reviewer checks each Code turn at its end (orchestrator.reviewed_turn); off, turns run as before.
    private void ReviewerToggle_Click(object sender, RoutedEventArgs e)
    {
        _settings.ReviewEveryTurn = CodeReviewerToggle.IsChecked == true;
        _settings.Save();
    }

    private void Emoji_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (EmojiBox.SelectedItem is not ComboBoxItem { Tag: string emoji } || emoji == _settings.Emoji)
            return;
        _settings.Emoji = emoji;
        _settings.Save();
    }

    private void CenterChat_Click(object sender, RoutedEventArgs e)
    {
        _settings.CenterChat = CenterChatToggle.IsChecked == true;
        _settings.Save();
        ApplyChatWidth();
        RefreshContextPins();
    }

    // Load models (the title bar's top left): a menu to load one worker's model now, before the first message, so a 3-model,
    // 2-model or Lead-only setup has the model it is about to use ready; and Unload all models. Greyed out while working.
    // Shown in a popover like Strata's and Basalt's (PopoverCard), just below the title bar.
    private Popup? _loadModelsPopover;
    private DateTime _loadModelsClosedAt;

    private void LoadModels_Click(object sender, RoutedEventArgs e)
    {
        if (DateTime.UtcNow - _loadModelsClosedAt < TimeSpan.FromMilliseconds(400)) // the press that closed it: its release must not reopen it
            return;
        var rows = new StackPanel();
        var card = PopoverCard("Load models");
        card.Width = 260;
        card.Child = rows;
        var popup = new Popup { Child = card, PlacementTarget = LoadModelsButton, Placement = PlacementMode.Bottom, AllowsTransparency = true,
            StaysOpen = false, PopupAnimation = PopupAnimation.Fade, VerticalOffset = BelowTitleBar(LoadModelsButton) };
        void Row(string text, Action click, bool enabled = true)
        {
            var b = new Button { Content = text, Style = (Style)FindResource("GhostButton"), HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(-10, 0, -10, 0), IsEnabled = enabled };
            b.Click += (_, _) => { popup.IsOpen = false; click(); };
            rows.Children.Add(b);
        }
        rows.Children.Add(new TextBlock { Text = "LOAD MODELS", Style = (Style)FindResource("SectionHeader"), Margin = new Thickness(0, 0, 0, 8) });
        foreach (var role in Roles)
        {
            var card2 = CardFor(role);
            // a worker not set up (its tab hidden) or VOICE on the Lead's model has nothing of its own to load: not listed
            if (role != "planner" && (card2 is null || card2.Hidden || LauncherLogic.FollowerRoles.Contains(role) && card2.FollowsMain))
                continue;
            var title = card2?.Title ?? role.ToUpperInvariant();
            Row($"Load {title}", () => Forget(LoadRoleAsync(role, title)));
        }
        // custom workers: the engine's --load-role takes a custom worker id as well
        var custom = _cards.Where(c => c.IsCustom).ToList();
        if (custom.Count > 0)
            rows.Children.Add(PopoverLine());
        foreach (var c in custom)
            Row($"Load {c.Title}", () => Forget(LoadRoleAsync(c.Role, c.Title)));
        rows.Children.Add(PopoverLine());
        Row("Unload all models", () => UnloadModels_Click(LoadModelsButton, new RoutedEventArgs()), AnythingLoaded);
        popup.Closed += (_, _) =>
        {
            if (Mouse.LeftButton == MouseButtonState.Pressed)
                _loadModelsClosedAt = DateTime.UtcNow;
        };
        _loadModelsPopover = popup;
        popup.IsOpen = true;
    }

    private string? _loadingRole; // the role Load models is loading; null: none
    private string _loadingTitle = ""; // its name, for the message box's spinner

    // One engine process loads the role's model with the chat's config.json (as a message would) and leaves it loaded.
    private async Task LoadRoleAsync(string role, string title)
    {
        await LocalApiLoadDone();
        // Start with Basalt/Strata, or a Basalt/Strata worker: that server starts as a turn starts it (ReadyAgentAsync), not the
        // engine's --load-role, which reads config.json's own (maybe long gone) GGUF
        var server = ServerAgent(role);
        if (_chatBusy || _process is not null || _loadingRole is not null || !SaveWorkerEditsFirst() || !server && (_workflowRoot is null || !RuntimeReady()))
            return;
        if (!server && !SyncCustomWorkers(new List<string>()))
        {
            Toast("Not loaded: config.json could not be updated", "#FF667A");
            return;
        }
        (_loadingRole, _loadingTitle) = (role, title);
        LoadModelsText.Text = $"Loading {title}…";
        // llama-server reports no load progress: the bar fills at the pace of this role's last load (20 s the first time),
        // holds at 95% if this one takes longer, and fills on success
        var started = DateTime.Now;
        var expected = _settings.LoadSeconds.GetValueOrDefault(role, 20);
        LoadModelsProgress.Value = 0;
        LoadModelsProgress.Visibility = Visibility.Visible;
        var pace = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        pace.Tick += (_, _) => LoadModelsProgress.Value = Math.Min(0.95, (DateTime.Now - started).TotalSeconds / expected);
        pace.Start();
        RefreshChatInput();
        string? folder = null, temp = null, error = null;
        try
        {
            if (server)
                await ReadyAgentAsync(role); // throws why not
            else
            {
                var prepared = LauncherLogic.PrepareChatFolder(SelectedProjectPath(), _workflowRoot!, RunWorkers(), out _);
                (folder, temp) = (prepared.Path, prepared.IsTemp ? prepared.Path : null);
                var info = LauncherLogic.BuildLoadRoleStartInfo(LauncherLogic.FindPython(), _workflowRoot, folder, role);
                await FreeGpuForChatAsync(role);
                ApplyRuntime(info);
                using var process = new Process { StartInfo = info };
                var output = new System.Collections.Concurrent.ConcurrentQueue<string>();
                process.OutputDataReceived += (_, a) => { if (a.Data is not null) output.Enqueue(a.Data); };
                process.ErrorDataReceived += (_, a) => { if (a.Data is not null) output.Enqueue(a.Data); };
                Log($"Loading {title} in {folder}");
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                await process.WaitForExitAsync();
                foreach (var line in output)
                    Log(line);
                if (process.ExitCode != 0)
                    error = output.LastOrDefault(l => l.StartsWith("ERROR:")) ?? $"the engine exited with code {process.ExitCode}";
            }
        }
        catch (Exception x) when (x is IOException or InvalidOperationException or OperationCanceledException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            error = x.Message;
        }
        finally
        {
            if (temp is not null)
                try { Directory.Delete(temp, true); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            pace.Stop();
            _loadingRole = null;
            RefreshChatInput();
        }
        if (error is null)
        {
            var took = (DateTime.Now - started).TotalSeconds;
            if (took > 3) // a model already loaded answers at once: not a load time
            {
                _settings.LoadSeconds[role] = took;
                _settings.Save();
            }
            LoadModelsProgress.Value = 1;
            await Task.Delay(400);
        }
        if (_loadingRole is null)
        {
            LoadModelsText.Text = "Load models";
            LoadModelsProgress.Visibility = Visibility.Collapsed;
        }
        if (error is null)
            Toast($"{title} loaded");
        else
            Toast($"{title} not loaded: {error}", "#FF667A");
    }

    // Unload all models: stops the local llama-server now and, when this PC is connected to a primary PC, asks it to unload
    // its shared chat model; with Keep models loaded on, this frees the memory without the round trip through Settings.
    private async void UnloadModels_Click(object sender, RoutedEventArgs e)
    {
        var (text, warn) = await UnloadAllAsync();
        Toast(text, warn ? "#F7C873" : null);
    }

    // The work behind Unload all models (the menu item and the phone's Settings > Models): the toast's text, and whether the
    // primary PC failed (a warning).
    internal async Task<(string Text, bool Warn)> UnloadAllAsync()
    {
        UnloadLocalModels();
        await EndWarmVideoAsync(); // a ComfyUI kept open after a video
        await StrataSweepAsync("Unload all"); // the primary PC: every Strata, also one started another way (a connected PC's goes through /share/unload)
        await BasaltSweepAsync("Unload all"); // and every Basalt
        var remote = "";
        if (_settings.ShareHost.Length > 0)
        {
            LoadModelsButton.IsEnabled = false;
            try
            {
                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                await ImageShare.UnloadAsync(http, ModelShare.ImagesUrl(_settings.ShareHost), Environment.GetEnvironmentVariable(ModelShare.KeyEnv) ?? "", CancellationToken.None);
                remote = " here and on the primary PC";
            }
            catch (Exception x) when (x is InvalidOperationException or System.Net.Http.HttpRequestException or TaskCanceledException)
            {
                RefreshChatInput();
                return ("Unloaded here; the primary PC: " + x.Message, true);
            }
        }
        RefreshChatInput();
        return ("Models unloaded" + remote, false);
    }

    // This PC's models leave memory (Unload all, Start Strata): the chat server, the image server, the speech models.
    private void UnloadLocalModels()
    {
        if (_process is null) // a run may be using the local server
            StopLocalServer();
        if (!ImageBusy) // a generation may be using sd-server
            StopImageServer();
        WorkerContextsCleared();
        // the speech models too: reading and dictation stop, then Chatterbox (GPU), Kokoro and the recognizer are freed off the UI thread
        EndCall();
        StopSpeaking();
        StopDictation();
        _ = Task.Run(() => { Chatterbox.Unload(); Tts.Release(); Speech.Release(); });
    }

    private bool _loadModelsPulse;
    private bool ModelsLoaded => _modelsLoadedStub?.Invoke() ?? File.Exists(_llamaStateFile);

    // Unload all models has something to do: a chat model, the image model (sd-server, kept after a picture), Strata, a speech
    // Basalt, a speech model, or a connected PC (the primary PC's state is not known here).
    internal bool AnythingLoaded => ModelsLoaded || _sdServer is not null || _warmVideo is not null || _strataState != "off" || _basaltState != "off" || _settings.ShareHost.Length > 0
        || Chatterbox.Loaded || Tts.Loaded || Speech.Loaded;
    private Func<bool>? _modelsLoadedStub; // --ui-smoke (CallSmoke): whether a chat model is loaded

    // Off: stop the local server right now (the toggle is locked while a reply streams).
    private void ChatKeep_Click(object sender, RoutedEventArgs e)
    {
        _settings.ChatKeepLoaded = ChatKeepToggle.IsChecked == true;
        _settings.Save();
        if (_settings.ChatKeepLoaded)
            return;
        if (_process is null) // a run may be using the local server
            StopLocalServer();
    }

    // ---- input

    private void ChatInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshChatInput();
        RefreshSkillCompletion((TextBox)sender);
    }

    private void ChatInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DictationKey((TextBox)sender, e))
            return;
        if (SkillCompletionKey((TextBox)sender, e.Key))
        {
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None && sender is TextBox { Text.Length: 0 } box && ShownSuggestion(ConvOf(sender)) is { } suggested)
        {
            box.Text = suggested; // real, editable text; the gray one shows again whenever the box is empty
            box.CaretIndex = suggested.Length;
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && RevealDictation())
        {
            e.Handled = true; // any Enter while listening (Shift+Enter too) only stops it and shows the text
            return;
        }
        if (e.Key != Key.Enter || (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            return; // Shift+Enter inserts a new line
        e.Handled = true;
        var steers = (Keyboard.Modifiers & ModifierKeys.Control) != 0; // while a reply runs: Ctrl+Enter steers, Enter interrupts
        if (ConvOf(sender).Send.IsEnabled)
            SendOrQueue(ConvOf(sender), interrupts: !steers, steers: steers);
    }

    private void Send(Conversation c)
    {
        if (c.IsCode)
            Forget(SendCode());
        else
            SendChat();
    }

    private void ChatSend_Click(object sender, RoutedEventArgs e)
    {
        if (!RevealDictation())
            SendOrQueue(ConvOf(sender), interrupts: true); // as Enter
    }

    // The stop icon (and Ctrl+Shift+X): stops the project run, else the reply. Multi: the reply in the view's conversation,
    // whichever turn was current; none there: the only one running, if one is.
    private void StopWork_Click(object sender, RoutedEventArgs e) =>
        StopWork(sender, e, MultiReplyOn ? TurnOf(ConvOf(sender)) ?? (_turns.Count == 1 ? _turns[0] : null) : _cur);

    // target: the reply to stop (Multi: the view's, or the one the phone names; null: none). Single: always the current one.
    private void StopWork(object sender, RoutedEventArgs e, ChatTurn? target)
    {
        InterruptCall(); // in a call, the stop icon stops its speech too
        StopSpeaking();
        if (_remoteLive && _remote is { } remote) // the primary's turn (MainWindow.RemoteChat.cs)
            Forget(StopPrimary(remote));
        else if (_process is not null)
            Stop_Click(sender, e);
        else if (MultiReplyOn && _turns.Count > 0)
        {
            if (target is not null)
                StopTurn(target);
        }
        else
            StopTurn(_cur);
    }

    // The running reply t stops (InterruptWith too), made current; RunTurn's end keeps what it said and did so far (FinishChatTurn).
    private void StopTurn(ChatTurn t)
    {
        Use(t);
        if (_chatBusy && _chatProcess is { } p)
        {
            try
            {
                _chatStopRequested = true;
                LauncherLogic.KillTreeExceptLlama(p); // the loaded models stay up until Unload model or app close
                Log("Chat stop requested.");
            }
            catch (InvalidOperationException) { } // already gone
        }
        else if (_chatBusy && (_strataWaitCts ?? _basaltWaitCts) is { } wait) // waiting for Strata or Basalt to start: the message is not sent (it keeps starting)
        {
            _chatStopRequested = true;
            wait.Cancel();
        }
        else if (_chatBusy) // /image paints with no process
            CancelImageGen();
    }

    private void NewChat_Click(object sender, RoutedEventArgs e)
    {
        EndCall(); // another conversation: the call's chat is left as saved
        if (MultiReplyOn && TurnOf(_chat) is { } shown)
            Use(shown); // the reply on screen parks, whichever turn was current
        if (ChatTurnShown)
            ParkChatTurn();
        ShowView(chat: true);
        ClearChatConversation();
        ChatInput.Focus();
    }

    // ---- saved Chat-view conversations (the sidebar lists them with the Code ones)

    private ConversationStore.Conversation? _chatConvSaved; // the open saved one; null until a chat's first reply saves it
    private ConversationStore.Conversation? _chatConv { get => _chatConvSaved; set { _chatConvSaved = value; RefreshGrantedChips(); } } // its granted tools' chips follow it

    // A project's "+" chat, saved into that project at its first reply.
    private string? _newChatGroup;

    private ConversationStore.Conversation? NewStoredChat()
    {
        var c = _store.Create("", "chat");
        if (c is not null && _newChatGroup is { } group)
            _store.MoveToGroup(c.Id, group);
        _newChatGroup = null;
        return c;
    }

    private void ClearChatConversation()
    {
        ClearConversation(_chat);
        _chatConv = null;
        _newChatGroup = null;
        _remote = InRemote && _remotePrimary is { } p ? new(p.Name, p.Client, "") : null; // Remote: a new chat on the primary
        RefreshSidebarList();
    }

    // After a completed Chat turn: the first reply creates the saved chat, later ones update it.
    // A new conversation's first turn may bring a model-written title (chat_title, _turnTitle); it is kept until the user renames.

    private void SaveChatConversation()
    {
        var parked = _parked is not null && _turn == _parked; // a turn's end while the user is in another chat
        var ui = parked ? _parked! : _chat;
        if (!parked && _remote is not null) // the primary's chat: it saves there, never here
        {
            RefreshSidebarList();
            return;
        }
        if (!parked && _chatConv is null)
            StoreDo(() => _chatConv = NewStoredChat());
        if ((parked ? _parkedConv : _chatConv) is { } c)
        {
            (c.Worker, c.Messages) = (parked ? _turnWorker : _settings.ChatWorker, ui.History.ToList());
            c.Context = parked ? _parkedContext : _chatContext;
            c.Contexts = new(parked ? _parkedContexts : _chatContexts);
            c.Tokens = ui.Tokens;
            (c.Summary, c.SummaryCovers) = (ui.Summary, ui.SummaryCovers);
            c.MemoryUsed |= ui.MemoryUsed; // never unmarked
            c.Title ??= TakeTurnTitle();
            StoreDo(() => _store.Save(c));
        }
        RefreshSidebarList();
    }

    private string? TakeTurnTitle()
    {
        var title = string.IsNullOrWhiteSpace(_turnTitle) ? null : _turnTitle.Trim();
        _turnTitle = null;
        return title;
    }

    // A sidebar row: shows the saved chat in the Chat view with its mode and worker. Refused while a reply streams.
    // While a chat replies, its view is parked and comes back when its chat is opened again.
    private void OpenChatConversation(string id)
    {
        _remote = null; // this PC's own chat
        _newReplies.Remove(id); // its new reply is seen
        if (_chatConv?.Id != id)
            EndCall(); // another conversation: the call's chat is left as saved
        if (MultiReplyOn && _chatConv?.Id != id && TurnOf(_chat) is { } shown)
        {
            Use(shown); // Multi: the reply on screen parks first, whatever others are parked
            ParkChatTurn();
        }
        if (MultiReplyOn && _turns.FirstOrDefault(t => t.ParkedConv?.Id == id) is { } back)
            Use(back); // its parked view comes back below
        if (_parked is not null && _parkedConv?.Id == id)
        {
            Unqueue(_chat); // queued for the chat being left: back to the input, not sent into this one
            UnparkChatTurn();
            ShowView(chat: true);
            return;
        }
        if (_chatConv?.Id != id && _store.Get(id) is { } saved)
        {
            if (ChatTurnShown)
                ParkChatTurn();
            ClearConversation(_chat);
            _chatConv = saved;
            if (CardFor(saved.Worker) is not null)
                _settings.ChatWorker = saved.Worker;
            _settings.Save();
            Replay(_chat, saved.Messages, ChatTarget()?.Role ?? "");
            foreach (var (role, s) in saved.Contexts ?? []) // absent in chats saved before per-worker contexts
                _chatContexts[role] = s;
            ShowContext(false, saved.Context);
            _chat.Tokens = saved.Tokens ?? 0;
            (_chat.Summary, _chat.SummaryCovers) = (saved.Summary, saved.SummaryCovers);
            _chat.MemoryUsed = saved.MemoryUsed;
        }
        ShowView(chat: true);
    }

    // Saved messages into a cleared conversation: user bubbles and finished replies.
    // A running turn (in another conversation) keeps its _turn and _reply.
    private void Replay(Conversation c, List<LauncherLogic.ChatMessage> messages, string role)
    {
        var keep = _chatBusy ? (_turn, _reply) : (c, null);
        _turn = c;
        foreach (var message in messages)
            if (message.Role == "user")
                AddUserBubble(message.Content, message.Time, message.Images);
            else
            {
                var reply = _reply = AddReply(role);
                SetChatFinal(message.Content);
                if (ThumbRow(message.Images, 160, HorizontalAlignment.Left) is { } shots) // its browser screenshots
                {
                    shots.Margin = new Thickness(0, 6, 0, 0);
                    reply.Content.Children.Add(shots);
                }
                AddFileChips(reply.Content, message.Changes); // its tool calls and changed files, as when it finished
                foreach (var note in message.Notes ?? [])
                    reply.Content.Children.Add(HandoffNoteView(note));
                reply.Status.Visibility = Visibility.Collapsed;
                SetStamp(reply.Stamp, message.Time);
                if (message.Stats is { } stats)
                    reply.Stats.ToolTip = reply.Stats.Text = stats;
                reply.Footer.Visibility = Visibility.Visible;
            }
        (_turn, _reply) = keep;
        c.History.AddRange(messages);
    }

    private void ClearConversation(Conversation c)
    {
        Unqueue(c); // queued for the conversation being closed: back to the input, not sent into the next one
        if (!c.IsCode)
            DropSuggestion(MultiReplyOn ? c : null); // Multi: a parked chat's, still being made, goes on
        c.Opened++;
        c.Panel.Children.Clear();
        c.History.Clear();
        c.Tokens = 0;
        (c.Summary, c.SummaryCovers) = (null, 0);
        c.MemoryUsed = false;
        c.Scratch = null;
        c.LastPicture = null;
        if (c == _turn) // a running turn elsewhere keeps its reply
            _reply = null;
        c.Empty.Visibility = Visibility.Visible;
        ShowContext(c.IsCode, null);
        Jump(c);
    }

    // ---- sending

    // queued: a message from the queue instead of the composer (which keeps what is being typed).
    private void SendChat(QueuedMessage? queued = null)
    {
        var text = queued is null ? ComposeMessage(_chat, ChatInput.Text.Trim()) : ComposeMessage(_chat, queued.Text, queued.Attachments);
        var handoff = queued?.Handoff;
        if (text.Length > 0 && (queued is not null || AskHandoff(_chat, ChatInput.Text, out handoff))) // a queued one was asked when it queued (SendOrQueue)
            Forget(RunTurn(_chat, text, ChatTarget()!.Role, role => ChatRequest(role, text),
                LauncherLogic.BuildChatStartInfo, "Chat", queued is not null, handoff: handoff));
    }

    // The request of a Chat turn: the stored summary stands in for the messages it covers.
    private string ChatRequest(string role, string text)
    {
        var (said, images) = ForModel(_chat, text);
        return LauncherLogic.BuildChatRequest(role, _chatHistory.Append(new LauncherLogic.ChatMessage("user", said!)), CurrentExtras(message: SaidSoFar(_chatHistory, text)) with { Images = images, Research = _settings.UseResearch && !InCall }, title: _chatHistory.Count == 0 && !InCall, voice: InCall,
            suggest: _settings.SuggestNext && !InCall && _settings.ChatKeepLoaded, // keep-loaded off stops the server at the turn's end, under the side call
            effort: EffortFor(CardFor(role)), summary: _chat.Summary ?? "", summaryCovers: _chat.SummaryCovers, memoryUsed: _chat.MemoryUsed, grantedTools: _chatConv?.GrantedTools,
            permissions: _settings.CommandPermissions, fullAccess: _settings.FullAccess, superAccess: _settings.FullAccess, tandem: TandemRequest(), roleRemote: RoleRemoteRequest(), purposeFrom: TandemPurposeFrom(), session: _chatConv?.Id ?? "", handoff: _turnHandoff);
    }

    // The user's message as the model gets it: the first one after a picture carries it (ImageGen.TakeLastPicture); a command,
    // or no message (a Code action), goes as it is.
    // After an interruption (_resuming) it starts with the interrupted note.
    private (string? Text, List<string> Images) ForModel(Conversation c, string? text)
    {
        if (text is null || IsCommand(text))
            return (text, _turnImages);
        var (said, images) = ImageGen.TakeLastPicture(ref c.LastPicture, text, _turnImages, _settings.UseVision);
        return (_resuming ? Resumed(said) : said, images);
    }

    // Shared by Chat and Code: the checks, then one orchestrator process whose events stream into a new reply in c.
    // text null: no user message (a Code action such as write_project). buildRequest gets the target role.
    // True when the turn completed with a reply.
    // rerun: the same message again after a Pi turn ended on a tool grant (no new bubble; it is in the history once).
    private async Task<bool> RunTurn(Conversation c, string? text, string role, Func<string, string> buildRequest,
        Func<string, string, string, string, ProcessStartInfo> buildStartInfo, string label, bool queued = false, bool rerun = false,
        Dictionary<string, object>? handoff = null) // handoff: AskHandoff's answer, the new turn's (a re-run keeps its turn's)
    {
        var reuse = rerun ? _cur : null; // a re-run goes on in its turn's ChatTurn
        await LocalApiLoadDone();
        if (reuse is not null)
            Use(reuse);
        var pair = rerun ? _tandemPair : TandemPairFor(c, role); // a re-run keeps its turn's pair and agent (its request is the same)
        if (!rerun && _settings.TandemNextDeep && pair is var (_, partner))
            role = partner; // "Next message: Partner": used up below once the turn starts
        if (_loadingRole is not null)
        {
            Toast("Wait for the model to finish loading", "#F7C873");
            return false;
        }
        if ((_chatBusy && !rerun && !CanRunAlongside(c, role)) || _process is not null || _workflowRoot is null || !SaveWorkerEditsFirst() || !RuntimeReady()) // a re-run: still busy from its turn
            return false;
        var skipped = new List<string>();
        if (!SyncCustomWorkers(skipped))
        {
            Toast("Message not sent: config.json could not be updated", "#FF667A");
            return false;
        }
        if (CardFor(role) is { IsCustom: true, SetupProblem: { } problem } target)
        {
            Toast($"{ChatName(target, target.Role)} cannot be used: {problem}", "#F7C873");
            return false;
        }
        foreach (var reason in skipped)
            Log($"Not written to config.json, so it will not take part: {reason}");

        var t = reuse ?? new ChatTurn { Handoff = handoff }; // only now: a refused send leaves the running turn current
        Use(t);
        var requestFile = _chatRequestFile = Path.Combine(Path.GetTempPath(), $"AgentOrchestrator-chat-{Guid.NewGuid():N}.json");
        var exitCode = -1;
        string? failure = null;
        string? request = null;
        _tandemPair = pair; // the running turn's pair, for its swaps (a refused send above leaves the running one alone)
        if (!rerun)
            _settings.TandemNextDeep = false; // the turn starts: "Next message: <partner>" is used up (a refused send above keeps it)
        StartTurn(c, text, role, queued, rerun);
        var turn = c.LastTurn = ++_turnId;
        var suggesting = _suggesting = new TaskCompletionSource();
        var handedOver = false;
        if (text is not null && !queued)
            c.Input.Clear();
        try
        {
            await WaitForVideoAsync(LocalWorker(role) || ServerAgent(role)); // a video holds this PC's GPU: its restore brings the model back
            Use(t);
            await RestoreNowAsync(); // pictures' wait still running: the model they displaced starts now
            Use(t);
            if (ServerAgent(role))
            {
                await ReadyAgentAsync(role); // throws why not
                Use(t);
            }
            // without a project the chat works in its own temp folder (named for the saved conversation when it has one), kept
            // after the turn so the files the model wrote stay there
            c.Scratch ??= Path.Combine(Path.GetTempPath(), $"AgentOrchestrator-chat-{(c.IsCode ? _codeConv?.Id : _chatConv?.Id) ?? Guid.NewGuid().ToString("N")}");
            var prepared = LauncherLogic.PrepareChatFolder(SelectedProjectPath(), _workflowRoot, RunWorkers(), out var tempSkipped, keep: c.Scratch);
            var folder = _turnFolder = prepared.Path;
            if (prepared.IsTemp)
            {
                foreach (var reason in tempSkipped)
                    Log($"Not written to config.json, so it will not take part: {reason}");
            }
            Directory.CreateDirectory(LauncherLogic.LearningFolder); // memory and knowledge work from the first chat, not only once a page was opened
            File.WriteAllText(requestFile, request = buildRequest(role));
            var startInfo = buildStartInfo(LauncherLogic.FindPython(), _workflowRoot, folder, requestFile);
            await FreeGpuForChatAsync(role);
            Use(t);
            ApplyRuntime(startInfo);
            var process = _chatProcess = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            // Once the turn has ended at "suggesting" the process only brings the suggestion: its other lines never reach a later turn.
            var tag = (turn, c, c.Opened);
            void Read(string? line)
            {
                if (line is not null && !SuggestionLine(line, tag) && !handedOver)
                    t.Lines.Enqueue(line);
            }
            process.OutputDataReceived += (_, args) => Read(args.Data);
            process.ErrorDataReceived += (_, args) => Read(args.Data);
            Log($"{label} in {folder}");
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _poll.Start(); // live speed from llama-server's /slots
            StartPump();
            var exited = process.WaitForExitAsync();
            var first = await Task.WhenAny(exited, suggesting.Task);
            Use(t);
            if (first == exited)
                exitCode = process.ExitCode;
            else // "suggesting": the reply is done; the turn ends now and the process goes on to the suggestion alone
            {
                (exitCode, handedOver) = (0, true);
                _suggestProcesses[process] = c;
                Forget(EndSuggestion(process));
            }
        }
        catch (OperationCanceledException) when (t.StopRequested) { } // Stop while it waited for Strata
        catch (Exception exception)
        {
            failure = exception.Message;
            Log($"ERROR: {exception.Message}");
        }
        finally
        {
            Use(t); // after an await that threw
            if (!_turns.Any(x => x != t && x.Busy)) // another reply still streams: its live speed goes on
                _poll.Stop();
            StopPump();
            _suggesting = null;
            if (!handedOver)
                _chatProcess?.Dispose();
            _chatProcess = null;
            CleanupChatTemp();
        }
        var completed = false;
        string? rerunTool = null;
        var latest = _turnId; // a turn started after this one's end began is its follow-up (others may have started meanwhile in Multi)
        try
        {
            DrainLines();
            // a tool_rerun turn that ended cleanly (not stopped): no reply; the message runs again with the tool
            var granted = _rerunTool is { Length: > 0 } && request is not null && exitCode == 0 && failure is null && !_chatStopRequested ? _rerunTool : null;
            _rerunTool = null;
            if (FinishChatTurn(exitCode, _chatStopRequested, failure, rerun: granted is not null))
                Toast(c.IsCode ? "Code stopped" : "Chat stopped", "#F7C873");
            completed = t.Completed; // its own: a follow-up turn its end started (CodeTurnFinished) is current now
            rerunTool = granted; // only once the turn wound down: an exception before leaves the app idle, as any turn
        }
        finally
        {
            // An exception after the process ended must not leave the app busy (unless a newer turn already started). A
            // re-run stays busy (no "Ready", no new-reply dot, no other turn in between) until it starts or is refused.
            if ((t.Busy || _chatBusy && _turns.Count == 0) && _turnId == latest && rerunTool is null)
                SetChatBusy(false);
            RefreshCodeFolder(); // a folder change during the turn takes effect now that its history is saved
            if (_turnId == latest && rerunTool is null)
                AfterTurn(completed); // the next queued message, or the queue back into the input
        }
        if (rerunTool is not null)
            RerunGateHook?.Invoke();
        if (rerunTool is null || _turnId != latest && !(MultiReplyOn && t.Busy)) // Multi: another chat's turn started meanwhile
            return completed;
        var ran = false;
        try
        {
            if (MultiReplyOn)
                Use(t); // the re-run goes on in t, not whichever started meanwhile
            ran = await RunTurn(c, text, role, _ => LauncherLogic.RerunRequest(request!, rerunTool), buildStartInfo, label, queued: true, rerun: true);
        }
        finally
        {
            // refused at its checks (a model loading, worker edits not saved, no runtime, ...): no turn started, so the
            // message stays with what arrived and a note, as a turn that ended without a reply, and the queue goes on
            if (_turnId == latest || MultiReplyOn && t.Busy) // Multi: others may have started meanwhile; still busy = not re-run
            {
                Use(t); // only then: a newer turn (one started while the re-run's end waited on a dialog) stays current
                FinishChatTurn(0, false, $"{rerunTool} was turned on, but the message could not run again.");
                RefreshCodeFolder();
                AfterTurn(false);
            }
        }
        return ran;
    }

    // ---- the suggested next message (Chat): the engine's side call after the reply (orchestrator.chat_suggestion)

    private string? _suggestion; // shown gray in the empty Chat box until a new turn or another conversation
    private readonly Dictionary<Process, Conversation> _suggestProcesses = new(); // finished turns' engines, still making the suggestion (Single: one)
    private string? _suggestWebId; // the conversation the latest turn's suggestion belongs to (its phone chip)

    private string? SuggestWebIdOf(Conversation c) => MultiReplyOn ? c.SuggestWebId : _suggestWebId; // Multi: each chat's own
    internal Action? RerunGateHook; // --multi-reply-smoke: another chat's turn starting while a grant turn winds down (a dialog's loop)

    private string? ShownSuggestion(Conversation c) => !c.IsCode && !_chatBusy && _process is null ? _suggestion : null;

    // A turn's engine line (any thread): true when it was the suggestion, which then shows if its turn is still the latest
    // and its conversation still the one shown (tag: _turnId, the conversation and its Opened when the turn started). The
    // phone's chip gets it whatever the desktop shows (a newer turn anywhere drops it, as StartTurn stops its process).
    private bool SuggestionLine(string line, (int Turn, Conversation Conv, int Opened) tag)
    {
        if (LauncherLogic.TryParseEvent(line) is not { } ev || Str(ev, "e") != "suggestion")
            return false;
        var text = Str(ev, "text").Trim();
        Dispatcher.BeginInvoke(() =>
        {
            if (tag.Turn != (MultiReplyOn ? tag.Conv.LastTurn : _turnId) || !_settings.SuggestNext || text.Length == 0)
                return;
            PublishWebEvent(SuggestWebIdOf(tag.Conv), JsonSerializer.Serialize(new { e = "suggestion", text }));
            if (tag.Conv != _chat || tag.Conv.Opened != tag.Opened)
                return;
            _suggestion = text;
            RefreshChatInput();
        });
        return true;
    }

    private async Task EndSuggestion(Process process)
    {
        await process.WaitForExitAsync();
        _suggestProcesses.Remove(process);
        process.Dispose();
    }

    // A new turn, another conversation, the setting off or the app closing: the suggestion goes, and one still being made is
    // stopped (never the llama-server it talks to). of (Multi): only that conversation's; null: every one.
    private void DropSuggestion(Conversation? of = null)
    {
        if (_suggestion is not null)
        {
            _suggestion = null;
            RefreshChatInput();
        }
        foreach (var (p, _) in _suggestProcesses.Where(x => of is null || x.Value == of).ToList())
        {
            _suggestProcesses.Remove(p);
            try { LauncherLogic.KillTreeExceptLlama(p); }
            catch (InvalidOperationException) { } // already gone
        }
    }

    private int _turnId; // RunTurn's count: tells a turn's own cleanup from one a follow-up turn (StartCodeProject) started

    // Runs a turn without awaiting it; a fault reaches the dispatcher (and fails --ui-smoke) instead of vanishing in the Task.
    private static async void Forget(Task task) => await task;

    private Task _toTurn = Task.CompletedTask; // the lines written to a turn's stdin, one after another

    // One line to the stdin of the process that asked (a turn's or a run's), off the UI thread: a long steer waits until the
    // engine reads it, which must not freeze the window. Every writer comes through here, so lines never interleave.
    private void ToTurn(Process? asker, string line)
    {
        if (asker is null)
            return;
        _toTurn = Write(_toTurn);
        async Task Write(Task before)
        {
            await before;
            try
            {
                await Task.Run(() => { asker.StandardInput.WriteLine(line); asker.StandardInput.Flush(); });
            }
            catch (Exception) { } // the turn already ended (or any failure): a faulted write would stop every later one
        }
    }

    // Deletes the turn's request file and the temp folder (never a real project). Idempotent: the app closing mid-reply
    // and the turn's own cleanup may both run it.
    private void CleanupChatTemp()
    {
        var (file, folder) = (_chatRequestFile, _chatTempFolder);
        _chatRequestFile = _chatTempFolder = null;
        if (file is not null)
            try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (folder is not null)
            try { Directory.Delete(folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // The user's message (none for a Code action) and an empty reply appear, and the GPU-sharing lock goes on.

    private void StartChatTurn(string text) => StartTurn(_chat, text, ChatTarget()?.Role ?? "");

    // queued: the message came from the queue, so the composer's attachments belong to the next message and stay.
    // rerun: the message is shown and kept from the turn the grant ended; only a new reply.
    private void StartTurn(Conversation c, string? text, string role, bool queued = false, bool rerun = false)
    {
        if (!rerun) // a re-run keeps the steers of the turn it follows: their bubbles stay, and they are saved with the turn
            _steered.Clear();
        _turnSteers = text is not null && !IsCommand(text);
        _turn = c;
        _turnWorker = _settings.ChatWorker;
        _turnRole = role;
        _turnLoading = null;
        _pendingUser = text;
        _codeStartRequested = false;
        _rerunTool = null;
        _turnTitle = null; // a title from an earlier, unsaved turn never lands on this one
        if (!MultiReplyOn || c == _chat) // Multi: a turn in another chat leaves the one shown its suggestion
            DropSuggestion(MultiReplyOn ? c : null); // sent (or another turn): the last reply's suggestion is over
        // Multi: a finished reply's suggestion still holds a Basalt slot; this reply needing it takes it (the oldest goes first)
        foreach (var p in MultiReplyOn ? _suggestProcesses.Keys.Take(_turns.Count(t => t != _cur) + 1 + _suggestProcesses.Count - BasaltSlots).ToList() : [])
        {
            _suggestProcesses.Remove(p);
            try { LauncherLogic.KillTreeExceptLlama(p); }
            catch (InvalidOperationException) { } // already gone
        }
        if (!rerun)
        {
            _pendingUserTime = Now();
            _turnUserImages = text is null ? [] : _turnImages.ToList();
        }
        _turnBegan = DateTime.UtcNow; // the wall clock (Now() can be a test's): files made after it are the turn's (CreatedNote)
        (_turnShots, _pendingShot) = ([], null);
        if (text is not null)
        {
            if (!rerun)
                AddUserBubble(text, _pendingUserTime, _turnUserImages);
            if (!rerun || c != _parked) // a parked chat's pending save would land in the chat shown
                SavePendingTurn(c, text);
            if (!queued)
            {
                AttachmentsOf(c).Clear(); // they went with this message
                RefreshAttachments(c);
            }
        }
        if (!MultiReplyOn || _speakingButton is not { } reading || c.Panel.IsAncestorOf(reading)) // Multi: another chat's reading goes on
            StopSpeaking(); // a new reply
        if (rerun && _reply is { Content.Parent: Panel { Parent: Panel holder } root })
            holder.Children.Remove(root); // the partial reply of the turn the grant ended (left there in case the re-run was refused)
        _reply = AddReply(role);
        _chatError = null;
        _chatStopRequested = false;
        _activeRole = null;
        if (!rerun) // a re-run: still busy from the turn it follows
            SetChatBusy(true);
        CallTurnStarted(c);
    }

    // The user's message bubble and an empty reply (header, content, status, Copy), added to _turn's conversation.
    private void AddUserBubble(string text, DateTimeOffset? time, IReadOnlyList<string>? images = null)
    {
        var photos = ThumbRow(images, 120, HorizontalAlignment.Right);
        var shownText = BubbleText(text, photos is null ? null : images!.Where(File.Exists));
        // with emoji: a TextBlock, which can show them in colour (not selectable; Copy below copies the message)
        FrameworkElement box = Markdown.HasEmoji(shownText) ? Markdown.EmojiTextBlock(shownText, ReadingFont).WithForeground("TextPrimary")
            : BodyText(shownText, mono: false, muted: false, conv: _turn);
        box.SetValue(TextElement.FontSizeProperty, ReadingFont);
        box.SetValue(TextElement.FontWeightProperty, Markdown.TextWeight); // as replies: Light
        var bubble = new Border
        {
            Child = box, Padding = new Thickness(14, 10, 14, 10), MaxWidth = 640,
            HorizontalAlignment = HorizontalAlignment.Right, // no outline: a quiet fill, as Claude's
        };
        bubble.SetResourceReference(Border.BackgroundProperty, "UserBubble"); // Hover; in Graphite with a lean of the accent
        bubble.SetResourceReference(Border.CornerRadiusProperty, "CardRadius");
        var (row, stamp, _) = MessageFooter(HorizontalAlignment.Right, () => TypedText(text)); // Copy: what the user wrote, not the attached files
        SetStamp(stamp, time);
        var message = new StackPanel { Children = { bubble, row }, Margin = new Thickness(60, 10, 0, 6), HorizontalAlignment = HorizontalAlignment.Right };
        if (photos is not null)
        {
            photos.Margin = new Thickness(0, 0, -6, 0); // the last thumbnail's gap
            message.Children.Insert(0, photos);
        }
        if (photos is not null && shownText is "(see the attachments)" or "")
            bubble.Visibility = Visibility.Collapsed; // photos alone: no empty bubble under them
        ChatAdd(message);
    }

    // ---- message footers: a muted relative timestamp (exact time on hover) and a copy icon under every message

    private readonly List<(TextBlock Label, DateTimeOffset Time)> _stamps = new();
    private DispatcherTimer? _stampTimer; // one for the window; a minute is as fine as the text gets
    internal Func<DateTimeOffset> Now = () => DateTimeOffset.Now; // --ui-smoke steps its own
    private Action<string>? _copyMessageHook; // --ui-smoke: receives the copied message instead of the clipboard

    private (StackPanel Row, TextBlock Stamp, Button Copy) MessageFooter(HorizontalAlignment align, Func<string> text)
    {
        var stamp = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 4, 0) };
        stamp.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var glyph = new TextBlock { Text = Markdown.CopyGlyph, FontSize = 12 };
        glyph.SetResourceReference(StyleProperty, "RailGlyph");
        var copy = new Button { Content = glyph, Width = 24, Height = 24, Padding = new Thickness(0), ToolTip = "Copy", Cursor = System.Windows.Input.Cursors.Hand };
        copy.SetResourceReference(StyleProperty, "GhostButton");
        copy.Click += (_, _) =>
        {
            if (_copyMessageHook is { } hook)
                hook(text());
            else
                CopyToClipboard(text(), "Copied", "Nothing to copy");
            glyph.Text = Markdown.CopiedGlyph; // a check for a moment
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            timer.Tick += (_, _) => { timer.Stop(); glyph.Text = Markdown.CopyGlyph; };
            timer.Start();
        };
        _stampTimer ??= StartStampTimer();
        return (new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = align, Margin = new Thickness(0, 2, 0, 0), Children = { stamp, copy } }, stamp, copy);
    }

    private DispatcherTimer StartStampTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        timer.Tick += (_, _) => RefreshStamps();
        timer.Start();
        return timer;
    }

    // Shows the time (nothing for an old saved message without one) and keeps it fresh.
    private void SetStamp(TextBlock label, DateTimeOffset? time)
    {
        _stamps.RemoveAll(s => s.Label == label);
        if (time is not { } t)
        {
            label.Text = "";
            return;
        }
        label.ToolTip = t.ToLocalTime().ToString("f");
        label.Text = LauncherLogic.RelativeTime(t, Now());
        _stamps.Add((label, t));
    }

    internal void RefreshStamps()
    {
        _stamps.RemoveAll(s => PresentationSource.FromVisual(s.Label) is null); // cleared conversations
        foreach (var (label, time) in _stamps)
            label.Text = LauncherLogic.RelativeTime(time, Now());
    }

    private ChatReply AddReply(string role)
    {
        var root = new StackPanel { Margin = new Thickness(0, 8, 0, 14) };
        var reply = new ChatReply { Content = new StackPanel() };
        root.Tag = reply; // View thinking finds the replies by it
        var header = new TextBlock { Text = ChatName(CardFor(role), role), Margin = new Thickness(2, 0, 0, 6) };
        header.SetResourceReference(StyleProperty, "SectionHeader");
        header.SetResourceReference(TextBlock.ForegroundProperty, "AccentLight");
        reply.Status = new TextBlock { Text = "Starting…", FontStyle = FontStyles.Italic, FontSize = 12, Margin = new Thickness(2, 4, 0, 0) };
        reply.Status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        // a soft shimmer while the model works (the line only shows then)
        reply.Status.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.5, 1, TimeSpan.FromMilliseconds(900))
            { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever });
        (reply.Footer, reply.Stamp, reply.Copy) = MessageFooter(HorizontalAlignment.Left, () => reply.Final ?? reply.AnswerText.ToString());
        reply.Role = role;
        reply.Footer.Children.Add(reply.Speak = SpeakButton(reply));
        reply.Footer.Visibility = Visibility.Collapsed;
        if (Markdown.Roomy) // the stats stand back from the answer
            (reply.Footer.Margin, reply.Footer.Opacity) = (new Thickness(0, 10, 0, 0), 0.8);
        reply.Stats = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        reply.Stats.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        reply.Footer.Children.Add(reply.Stats);
        root.Children.Add(header);
        root.Children.Add(reply.Content);
        root.Children.Add(reply.Status);
        root.Children.Add(reply.Footer);
        ChatAdd(root);
        return reply;
    }

    // After the process ended (its output already applied): close the open section, show errors, remember the exchange.
    // Returns true when the turn counts as stopped: a clean exit with the final reply wins over a Stop that came too late.
    // rerun: the turn ended on a tool grant (tool_rerun): its partial reply goes, nothing is saved, the re-run follows.
    private bool FinishChatTurn(int exitCode, bool stopped, string? failure, bool rerun = false)
    {
        var c = _turn;
        var id = RunningId; // null once SetChatBusy(false) ran
        var completed = false;
        var kept = false; // a stopped or failed turn kept in the history: the message and what of the reply arrived
        string? callAnswer = null; // a call speaks the rest of a completed reply
        HideCallStep(); // a call's step bubble ends with the turn
        FlushMarkdown(); // a stopped or failed turn shows all it received
        if (rerun)
            EndChatBlock(); // the partial reply goes when the re-run starts (StartTurn); a refused re-run keeps it with a note
        if (!rerun && _reply is { } reply)
        {
            EndChatBlock();
            reply.Status.Visibility = Visibility.Collapsed;
            var changes = TurnChanges(reply);
            AddFileChips(reply.Content, changes);
            var answer = reply.Final ?? (reply.AnswerText.Length > 0 ? reply.AnswerText.ToString() : null);
            stopped &= !(failure is null && exitCode == 0 && reply.Final is not null);
            string? problem = stopped ? null : failure is not null || exitCode != 0 ? failure ?? _chatError ?? $"The chat failed (exit code {exitCode})."
                : answer is null ? "The worker returned no reply." : null;
            // what the reply showed: the engine's final reply is only the text after the last tool call
            var shownText = LauncherLogic.ShownReply(reply.Earlier, answer);
            var stats = answer is not null && (reply.Pending ?? reply.Last) is { } call
                ? $"{call} · {LauncherLogic.TotalsLine(reply.TurnTokens, c.Tokens)} · {LauncherLogic.TurnTime(Stopwatch.GetElapsedTime(reply.Started))}" : null;
            if (stopped)
                AddChatNote(reply, "Stopped.");
            else if (problem is not null)
                AddChatNote(reply, problem, error: true);
            if ((stopped || problem is not null) && _pendingUser is { } lost)
            {
                var note = stopped ? "(Stopped before the reply finished.)" : $"(The reply failed: {problem})";
                c.History.AddRange(TurnMessages(lost));
                // what streamed before its tool calls (the progress lines) stays with the note, not only the note
                var keptText = shownText ?? string.Join("\n\n", reply.Earlier.Where(t => t.Length > 0));
                c.History.Add(new LauncherLogic.ChatMessage("assistant", keptText.Length > 0 ? $"{keptText.TrimEnd()}\n\n{note}" : note, Now(), TurnShots(), stats, changes));
                kept = true;
            }
            if (!stopped && problem is null)
            {
                if (reply.Final is null)
                    SetChatFinal(answer);
                callAnswer = answer;
                if (_pendingUser is { } user) // a turn without a user message stays out of the history: roles must alternate
                {
                    c.History.AddRange(TurnMessages(user));
                    c.History.Add(new LauncherLogic.ChatMessage("assistant", shownText!, Now(), TurnShots(), stats, changes));
                }
                completed = true;
                // a Markdown or text file the turn created opens for review; not in a call (spoken), nor over unsaved edits
                if (c != _parked && ParkedOf(c) is null && !InCall && !EditorChanged && CreatedNote(changes, _turnBegan) is { } note)
                    OpenEditor(note);
                if (_turn != _parked && ParkedOf(_turn) is null) // Read replies aloud: only the conversation shown, after the turn has wound down
                    Dispatcher.BeginInvoke(() => ReadFinished(reply));
            }
            if (answer is not null)
            {
                SetStamp(reply.Stamp, Now());
                if (stats is not null)
                    reply.Stats.ToolTip = reply.Stats.Text = stats;
            }
            reply.Footer.Visibility = answer is null ? Visibility.Collapsed : Visibility.Visible;
        }
        CallTurnFinished(c, callAnswer);
        var others = _turns.Where(t => t != _cur).ToList(); // Multi: replies still running, their cards and model in use
        foreach (var card in _cards.Where(k => !others.Any(t => t.Role == k.Role || t.ActiveRole == k.Role)))
        {
            card.ClearLive();
            card.IsActive = false;
            card.Status = "Idle";
        }
        _activeRole = null;
        _chatClosed.Clear();
        _callLive.Clear();
        if (!_settings.ChatKeepLoaded && !InCall && others.Count == 0) // a call keeps its model between turns (EndCall stops it)
            StopLocalServer();
        if (rerun) // still busy until the re-run starts or is refused (no "Ready", no new-reply dot); its steers not delivered
        {          // to the process that ended are queued rows again
            EndRunningCommand();
            _steering.Clear();
            RefreshQueue(_chat);
            RefreshQueue(_code);
        }
        else
            SetChatBusy(false);
        if (c.Input.IsVisible)
            c.Input.Focus();
        _turnCompleted = completed;
        if (c.IsCode && completed)
            CodeTurnFinished(c);
        else if (completed || kept) // a failed or stopped turn too: the message and what arrived, with a note (roles alternate)
        {
            if (c.IsCode)
                SaveCodeConversation(c);
            else
                SaveChatConversation();
        }
        if (completed || kept)
            PublishWebEvent(id, """{"e":"saved"}""");
        if (!rerun)
            AfterHandoffTurn(c, c.IsCode ? CodeConvOf(c) : c == _parked ? _parkedConv : _chatConv, stopped);
        if (_turn == _parked && !rerun) // its chat is saved; the parked view goes (opening the chat loads it from the store)
            (_parked, _parkedConv, _parkedContext) = (null, null, null);
        return stopped;
    }

    // Closing mid-reply: every running reply's message and reply so far stay saved, with the interrupted note, and its engine
    // stops, so it cannot overwrite the note.
    private void SaveInterruptedTurn()
    {
        var prev = _cur;
        foreach (var t in _turns.Append(_cur).Distinct().ToList())
        {
            try
            {
                if (t.Process is not { HasExited: false } process)
                    continue;
                Use(t);
                DrainLines(); // the reply's last output first
                if (_chatBusy && _pendingUser is { } user)
                    SavePendingTurn(_turn, user, _reply?.AnswerText.ToString() ?? "");
                process.Kill(entireProcessTree: true);
                process.WaitForExit(2000);
            }
            catch (Exception x) when (x is InvalidOperationException or System.ComponentModel.Win32Exception) { } // its engine is gone: the others still save and stop
        }
        Use(prev);
    }

    internal const string InterruptedReply = "(No reply: the app closed before this reply finished.)";

    // Saved before the reply streams, so a crash or a killed app keeps the message, with a note in place of the reply. The
    // turn's end saves over it: the real exchange, or the history without it when the turn failed.
    // partial: the reply's text so far (saved again while it streams, and when the app closes), kept before the note.
    private void SavePendingTurn(Conversation c, string text, string partial = "")
    {
        if (c == _chat && _remote is not null) // the primary's chat: never saved here
            return;
        _pendingSaved = Environment.TickCount64;
        var reply = partial.Trim().Length > 0 ? $"{partial.TrimEnd()}\n\n{InterruptedReply}" : InterruptedReply;
        var pending = new List<LauncherLogic.ChatMessage>(c.History);
        pending.AddRange(TurnMessages(text));
        pending.Add(new("assistant", reply, _pendingUserTime, TurnShots()));
        if (c.IsCode)
        {
            if (CodeConvOf(c) is { } code) // a parked Code reply: its own conversation
            {
                (code.Messages, code.Summary, code.SummaryCovers) = (pending, c.Summary, c.SummaryCovers);
                code.MemoryUsed |= c.MemoryUsed;
                StoreDo(() => _store.Save(code));
            }
        }
        else
        {
            var parked = c == _parked; // a parked reply: its own chat, never the one shown (nor a new one)
            if (!parked && _chatConv is null)
                StoreDo(() => _chatConv = NewStoredChat());
            if ((parked ? _parkedConv : _chatConv) is { } chat)
            {
                (chat.Worker, chat.Messages, chat.Summary, chat.SummaryCovers) = (parked ? _turnWorker : _settings.ChatWorker, pending, c.Summary, c.SummaryCovers);
                chat.MemoryUsed |= c.MemoryUsed;
                StoreDo(() => _store.Save(chat));
            }
        }
        RefreshSidebarList();
    }

    internal const string SteeredReply = "(Still working when the next message arrived.)";

    // The turn's messages before its final reply, for the history: the user's, then per delivered steer the reply so far
    // (a placeholder when a tool call cleared it: empty messages are dropped and roles must alternate) and the steered message.
    private IEnumerable<LauncherLogic.ChatMessage> TurnMessages(string user)
    {
        yield return new("user", user, _pendingUserTime, _turnUserImages.Count > 0 ? _turnUserImages : null);
        foreach (var (said, text, time, images) in _steered)
        {
            yield return new("assistant", said.Trim().Length > 0 ? said.TrimEnd() : SteeredReply, time);
            yield return new("user", text, time, images.Count > 0 ? images : null);
        }
    }

    private void SetChatBusy(bool busy)
    {
        if (!busy && _chatBusy)
            NoteReplyDone(RunningId); // the dot on its row, unless it is open
        _cur.Busy = busy; // _chatBusy follows (the lock, _busyHeld, is left alone)
        _turns.Remove(_cur);
        if (busy)
            _turns.Add(_cur);
        if (!busy && _turns.Count == 0 && _process is null)
            StopPump(); // the last reply ended (a refused re-run's too): the pump stops with it
        if (!busy)
            EndRunningCommand(); // a turn that ended mid-command: no timer left ticking
        if (!busy)
            _steering.Clear(); // never delivered: queued rows again, sent as the next turn (or back in the input) as usual
        RefreshQueue(_chat); // Send now while a turn runs
        RefreshQueue(_code);
        if (_turns.Count == (busy ? 1 : 0)) // the first reply starts, the last one ends (Multi: others run on meanwhile)
        {
            AddWorkerButton.IsEnabled = !busy; // model settings and presets stay open: a Save applies from the next load (ModelsWorking)
            RefreshPresetButtons();
            SetStatus(busy ? "Replying" : "Ready", busy ? "#8B7CFF" : "#667085");
            SetActivity(busy);
            TimeTask(busy);
        }
        RefreshChatInput();
        RefreshSidebarList(); // the running chat's marker
    }

    // ---- streaming into the reply

    private void NoteChatLine(string line)
    {
        var t = line.Trim();
        if (t.StartsWith("ERROR", StringComparison.OrdinalIgnoreCase))
            _chatError = t.Length > 6 ? t[6..].TrimStart(':', ' ') : t;
    }

    private void HandleChatEvent(JsonElement ev)
    {
        var role = Str(ev, "role");
        var card = CardForActivity(role);
        var name = ChatName(card, role);
        QueueRegroup(); // View thinking off: the event's new steps fold into their row once it is handled
        switch (Str(ev, "e"))
        {
            case "loading":
                EndChatBlock();
                Activate(role, "Loading model");
                if (_turn.IsCode)
                    WorkerContextsCleared();
                SetChatStatus($"Loading the {name} model…");
                Log($"[{name}] loading {Str(ev, "path")} ...");
                RecordLlamaPort(card, ev);
                _turnLoading = name;
                RefreshChatInput(); // the message box's spinner
                break;
            case "unloading":
                Toast($"Unloading {Str(ev, "model")} to make room", "#F7C873");
                break;
            case "notice": // the engine changed something the user chose (an effort level the model lacks)
                Toast(Str(ev, "text"), "#F7C873");
                break;
            case "model":
                EndChatBlock();
                Activate(role, "Working");
                RecordLlamaPort(card, ev);
                card?.SetModel(ModelInfoFor(role, Str(ev, "id")));
                if (_turnLoading is not null)
                {
                    _turnLoading = null;
                    RefreshChatInput();
                }
                SetChatStatus($"{name} is working…");
                Log($"[{name}] {Str(ev, "id")}");
                break;
            case "done":
                EndChatBlock();
                break;
            case "usage":
                Activate(role, "Working");
                card?.AddUsage((long)Num(ev, "prompt"), (long)Num(ev, "completion"), Num(ev, "tps"));
                RecordUsage((long)(Num(ev, "prompt") + Num(ev, "completion")));
                ChatUsage(role, LauncherLogic.StatsLine(name, Num(ev, "tps"), (long)Num(ev, "completion"), (long)Num(ev, "prompt")), Num(ev, "tps"), (long)(Num(ev, "prompt") + Num(ev, "completion")));
                StrataReply(role, Num(ev, "tps"));
                BasaltReply(role, Num(ev, "tps"));
                break;
            case "chat_stage":
                EndChatBlock();
                // The lead's text (Code) streams as the answer; a delegation's goes into a section named after the sub-agent.
                if (_reply is { } r)
                    (r.Stage, r.StageTitle) = Str(ev, "stage") switch
                    {
                        "lead" => ("answer", ""),
                        "delegate" => ("delegate", name),
                        var s => (s, Str(ev, "title")),
                    };
                if (Str(ev, "stage") == "delegate")
                    CallStepDelegated(name); // a call's bubble: "Asking Reviewer"
                // Before its first output the model reads the whole prompt (conversation, files, images): nothing to show yet
                SetChatStatus($"{name} is reading the conversation (no output yet)…");
                break;
            case "chat_reply" or "code_reply": // the pictures it names shown and kept (ChatPictures.cs), so this is what shows and is saved
                SetChatFinal(ChatPictures.Keep(Str(ev, "text"), ChatPictures.Folder, ChatPictures.OwnFolders.Select(f => Path.Combine(AppSettings.DataRoot, f)), _turnShots));
                break;
            case "status": // Research mode's steps (orchestrator.research_reply): "Searching 3 of 6: …", "Writing the report…"
                SetChatStatus(Str(ev, "text"));
                break;
            case "chat_title":
                _turnTitle = Str(ev, "text");
                break;
            case "memory_used": // the turn's conversation (saved at the turn's end, as its summary): hosted models can't continue it
                _turn.MemoryUsed = true;
                break;
            case "tool_granted": // a tool turned on for the conversation (the missing-tool prompt): saved now, sent with its later turns
                if (_store.Get(RunningId ?? "") is { } grantedIn && Str(ev, "tool") is { Length: > 0 } granted && !(grantedIn.GrantedTools ??= []).Contains(granted))
                {
                    grantedIn.GrantedTools.Add(granted);
                    StoreDo(() => _store.Save(grantedIn));
                    RefreshGrantedChips();
                }
                break;
            case "tool_rerun": // a Pi turn ended on a grant: RunTurn sends the message again with it (its done/usage that follow end nothing)
                _rerunTool = Str(ev, "tool");
                break;
            case "memory_saved" when Num(ev, "count") > 0: // the turn remembered something: to the primary PC (MainWindow.MemorySync.cs)
                _ = SyncMemoryOnTickAsync(now: true);
                break;
            case "suggesting": // the reply is complete: RunTurn ends the turn, the suggestion arrives on its own (SuggestionLine)
                _suggestWebId = _turn.SuggestWebId = RunningId; // the phone's stream it goes to, whatever the desktop shows by then
                _suggesting?.TrySetResult();
                break;
            // A Send now message reached the model: the reply so far closes, the message shows as the user's and the reply
            // goes on below it, as a reopened conversation shows it.
            case "steered":
                if (!_steering.Remove(Str(ev, "key"), out var steered))
                    break;
                QueueOf(_turn).Remove(steered.Item);
                RefreshQueue(_turn.IsCode ? _code : _chat);
                FlushMarkdown();
                EndChatBlock();
                var before = _reply;
                if (before is not null)
                    before.Status.Visibility = Visibility.Collapsed;
                _steered.Add((before?.Final ?? before?.AnswerText.ToString() ?? "", steered.Text, Now(), steered.Images));
                AddUserBubble(steered.Text, Now(), steered.Images);
                _reply = AddReply(role);
                (_reply.TurnTokens, _reply.Started) = (before?.TurnTokens ?? 0, before?.Started ?? _reply.Started);
                if (_pendingUser is { } steeredUser && _turn != _parked)
                    SavePendingTurn(_turn, steeredUser); // a crash keeps the steered message
                break;
            case "context":
                TurnContext(ContextSnapshot.From(ev));
                break;
            case "tool":
                EndChatBlock();
                _toolArgs.Clear();
                if (_reply is { Pending: { } step } stepReply) // text before a tool call: its call's stats under it
                {
                    stepReply.Pending = null;
                    var line = new TextBlock { Text = step, FontSize = 11, Margin = new Thickness(2, 2, 0, 4), TextWrapping = TextWrapping.Wrap, Tag = "stats" };
                    line.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                    stepReply.Content.Children.Add(line);
                }
                if (_reply is { } toolReply)
                    DetachAnswer(toolReply);
                Activate(role, "Using tools");
                SetChatStatus($"{name} is working…"); // the tool has run (its result is shown); the model reads it next
                if (!_remoteLive) // the primary's tool call is a line here: never this PC's browser, files or call step
                    BrowserFollowTool(Str(ev, "name"), ev.TryGetProperty("args", out var shown) && shown.ValueKind != JsonValueKind.String ? shown.GetRawText() : Str(ev, "args"), Str(ev, "result"));
                AddCodeTool(Str(ev, "name"), ev.TryGetProperty("args", out var args) && args.ValueKind != JsonValueKind.String ? args.GetRawText() : Str(ev, "args"), Str(ev, "result"));
                if (!_remoteLive)
                    CallStepDone(Str(ev, "name"), args.ValueKind is JsonValueKind.String or JsonValueKind.Undefined ? Str(ev, "args") : args.GetRawText(), Str(ev, "result"));
                break;
            // compacted: the engine summarized earlier steps to fit the context window; history_compacted: earlier messages,
            // before the turn (the summary is kept, so later turns send it in their place). Their print lines are in the log.
            case "compacted" or "history_compacted":
                if (Str(ev, "e") == "history_compacted" && Str(ev, "summary") is { Length: > 0 } summary)
                    (_turn.Summary, _turn.SummaryCovers) = (summary, (int)Num(ev, "covers"));
                // the ring drops now, not at the next call's context event; in Code, the compacted worker's card
                if ((_turn == _parked ? _parkedContexts.GetValueOrDefault(role) ?? _parkedContext : _turn.IsCode ? ContextsOf(_turn).GetValueOrDefault(role.Length > 0 ? role : CodeLead) : _chatContexts.GetValueOrDefault(role) ?? ContextOf(false)) is { } full)
                    TurnContext(full.Compacted((long)Num(ev, "after")));
                EndChatBlock();
                if (_reply is { } compactReply)
                {
                    DetachAnswer(compactReply); // text after it starts below the line
                    compactReply.Content.Children.Add(CompactionNote(CompactedLine(ev)));
                    compactReply.Content.Children.Add(CompactionRule());
                }
                break;
            case "slimmed": // older tool results now go to the model as one-line notes: the ring's drop is explained
                EndChatBlock();
                if (_reply is { } slimReply)
                {
                    DetachAnswer(slimReply);
                    slimReply.Content.Children.Add(CompactionNote(SlimmedLine(ev)));
                }
                break;
            case "command": // run_command started or ended a command: shown with a timer and a Stop while it runs
                if (Str(ev, "state") == "start")
                    ShowRunningCommand(Str(ev, "command"));
                else
                {
                    EndRunningCommand();
                    SetChatStatus($"{name} is reading the output…");
                }
                break;
            case "tandem_swap": // Tandem mode: the engine asks for the other side's agent (a Basalt pack swap: stop + start, 12-25 s) and waits for the answer
                SetChatStatus($"Tandem mode: switching to the {(Str(ev, "to") == "deep" ? "partner" : "first agent")}…");
                Forget(AnswerTandemSwapAsync(ev, _chatProcess));
                break;
            case "tandem_ready": // Tandem mode: a delegate's swap during the lead's tool batch; the lead's agent made ready again
                Forget(AnswerTandemReadyAsync(ev, _chatProcess));
                break;
            case "tandem": // Tandem mode's hand-overs and hints: a line in the turn
                EndChatBlock();
                if (_reply is { } tandemReply)
                {
                    DetachAnswer(tandemReply);
                    tandemReply.Content.Children.Add(CompactionNote(Tandem.Line(Str(ev, "phase"), Str(ev, "reason"), Str(ev, "model"), Str(ev, "partner"))));
                }
                break;
            case "approval": // the sandboxed run_command asks for network or more folders: the user decides
                SetChatStatus("Waiting for your approval…");
                Forget(AnswerApprovalAsync(ev, _chatProcess, $"{name} is running a command…")); // answered (or allowed earlier): no longer waiting
                break;
            case "browser": // the model's browser tool: the in-app browser opens on the page
                SetChatStatus("Looking at the page in the browser…");
                Forget(AnswerBrowserAsync(ev, _chatProcess));
                break;
            case "image": // the model's generate_image tool (Image Gen): painted with the Images page's generation
                SetChatStatus("Making a picture…");
                Forget(AnswerImageAsync(ev, _chatProcess));
                break;
            case "video": // the model's generate_video tool: rendered by the video queue (MainWindow.VideoQueue.cs)
                SetChatStatus("Making a video…");
                Forget(AnswerVideoAsync(ev, _chatProcess));
                break;
            case "computer": // the model's computer tool: one window of an approved application (MainWindow.Computer.cs)
                SetChatStatus("Using an application on your computer… (Esc stops it)");
                Forget(AnswerComputerAsync(ev, _chatProcess));
                break;
            case "code_project":
                Log($"[{name}] wrote {Str(ev, "path")}");
                Toast("PROJECT.md written");
                break;
            case "code_start":
                _codeStartRequested = true;
                break;
            case "chat_handoff": // start_chat: acted on once the turn ends (AfterHandoffTurn)
                _cur.HandoffEvent = (Str(ev, "title"), Str(ev, "prompt"), Str(ev, "agent"));
                break;
        }
    }

    private static string SlimmedLine(JsonElement ev) =>
        $"Older tool results left out to save context · {Num(ev, "results"):0} results · {Tokens((long)Num(ev, "before"))} → {Tokens((long)Num(ev, "after"))} tokens";

    private static string CompactedLine(JsonElement ev) => $"Context compacted · {Tokens((long)Num(ev, "before"))} → {Tokens((long)Num(ev, "after"))} tokens";

    // The usage event follows the call's done: the line goes to every block that call closed (sections now, the answer's in the footer).
    private void ChatUsage(string role, string line, double tps, long total)
    {
        if (_reply is not { } r)
            return;
        r.TurnTokens += total;
        _turn.Tokens += total;
        r.Last = line;
        _callLive.Remove(role);
        foreach (var block in _chatClosed.Where(b => b.Role == role).ToList())
        {
            _chatClosed.Remove(block);
            if (block.Expander is null)
                r.Pending = line;
            else
                AddStatsLine(block, line, tps);
        }
    }

    // A command the model runs, in the reply's status: "Running npm test … 0:45  Stop". Stop ends that one command (its
    // process tree): the model gets the output so far and the turn goes on (the engine's {"stop_command": true}).

    private void ShowRunningCommand(string command)
    {
        EndRunningCommand();
        if (_reply is not { } r)
            return;
        var shown = command.Replace('\n', ' ').Trim();
        shown = shown.Length > 70 ? shown[..69] + "…" : shown;
        var (started, process, time) = (DateTime.Now, _chatProcess, new Run());
        var stop = new Hyperlink(new Run("Stop")) { ToolTip = "End this command: the model gets its output so far and goes on", FontStyle = FontStyles.Normal };
        stop.SetResourceReference(TextElement.ForegroundProperty, "AccentLight");
        stop.Click += (_, _) =>
        {
            ToTurn(process, """{"stop_command": true}""");
            stop.IsEnabled = false;
        };
        void Tick()
        {
            var spent = DateTime.Now - started;
            time.Text = $" … {(int)spent.TotalMinutes}:{spent.Seconds:00}   ";
        }
        r.Status.Inlines.Clear();
        r.Status.Inlines.Add(new Run("Running "));
        r.Status.Inlines.Add(new Run(shown) { FontFamily = AppFonts.Mono });
        r.Status.Inlines.Add(time);
        r.Status.Inlines.Add(stop);
        r.Status.Visibility = Visibility.Visible;
        Tick();
        _commandTimer = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(1), System.Windows.Threading.DispatcherPriority.Normal, (_, _) => Tick(), Dispatcher);
    }

    private void EndRunningCommand()
    {
        _commandTimer?.Stop();
        _commandTimer = null;
    }

    private void SetChatStatus(string text)
    {
        if (_reply is not { } r)
            return;
        r.Status.Text = text;
        r.Status.Visibility = _pendingPicture is null && !r.Content.Children.OfType<FrameworkElement>().Any(e => e.Tag is "PendingVideoCard")
            ? Visibility.Visible : Visibility.Collapsed; // a picture or video being made: its card says it
    }

    // A Code turn's tool call as its arguments stream (a whole-file write can take minutes): its name, file and size so far
    // in the reply's status, so a long call is visibly alive. Reset when other output or the call's result arrives.
    private static readonly System.Text.RegularExpressions.Regex ToolPath = new("\"(?:path|file_path)\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");

    // The first such argument that is not empty: the browser's script call sends "text": "" beside its code.
    private static readonly System.Text.RegularExpressions.Regex ToolBody = new("\"(?:content|contents|text|new_string|newText|new_str|code)\"\\s*:\\s*\"(?!\")");

    // The JSON string that starts at `start` (just past its opening quote) as far as it has streamed: escapes decoded, a cut-off
    // escape held back, and it ends at the closing quote.
    internal static string JsonPrefix(string s, int start)
    {
        var sb = new StringBuilder();
        for (var i = start; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '"')
                break;
            if (c != '\\')
            {
                sb.Append(c);
                continue;
            }
            if (i + 1 >= s.Length)
                break;
            var e = s[++i];
            if (e == 'u')
            {
                if (i + 4 >= s.Length || !int.TryParse(s.AsSpan(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out var code))
                    break;
                sb.Append((char)code);
                i += 4;
            }
            else
                sb.Append(e switch { 'n' => '\n', 't' => '\t', 'r' => '\0', 'b' => '\b', 'f' => '\f', _ => e });
        }
        return sb.Replace("\0", "").ToString();
    }

    // The streamed JSON string decoder and the code a finished call carried.
    internal static void ToolCallSelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("Tool call self-test failed: " + what);
        }
        // a file chip's path: the newest of the folders' files of that name; the first folder when none has it
        var area = Directory.CreateTempSubdirectory("ao-chips-").FullName;
        try
        {
            var (project, scratch) = (Directory.CreateDirectory(Path.Combine(area, "project")).FullName, Directory.CreateDirectory(Path.Combine(area, "scratch")).FullName);
            File.WriteAllText(Path.Combine(scratch, "package.json"), "old");
            File.SetLastWriteTimeUtc(Path.Combine(scratch, "package.json"), DateTime.UtcNow.AddMinutes(-5));
            File.WriteAllText(Path.Combine(project, "package.json"), "new");
            Check(ChipPath("package.json", [scratch, "", project]) == Path.Combine(project, "package.json") &&
                  ChipPath("gone.txt", [project, scratch]) == Path.Combine(project, "gone.txt") && ChipPath(@"C:\x\a.txt", [project]) == @"C:\x\a.txt",
                "a file chip's path is the newest file of that name");
        }
        finally { Directory.Delete(area, true); }
        const string args ="""{"content": "<p class=\"a\">hi</p>\n\tx\\y é", "path": "i.html"}""";
        var at = ToolBody.Match(args);
        var decoded = at.Success ? JsonPrefix(args, at.Index + at.Length) : "";
        Check(decoded == "<p class=\"a\">hi</p>\n\tx\\y é", "decoded string: " + decoded);
        Check(JsonPrefix("""ab\""", 0) == "ab" && JsonPrefix("""ab\u00""", 0) == "ab" && JsonPrefix("""ab\n""", 0) == "ab\n", "a cut-off escape is held back");
        Check(!ToolBody.Match("""{"path": "a"}""").Success && ToolBody.Match("""{"path": "a", "new_string": "x""").Success, "which arguments carry code");
        var wrote = ToolFileChanges("write_file", """{"path":"src/app.js","content":"a\nb\nc"}""");
        var replaced = ToolFileChanges("replace_text", """{"path":"C:\\x\\app.js","old":"a\nb","new":"c"}""");
        var edited = ToolFileChanges("edit", """{"path":"m.ts","edits":[{"oldText":"x","newText":"y\nz"},{"oldText":"p\nq","newText":"r"}]}""");
        var diff = DiffView("a\r\nB x\r\nc\r\nd\r\n", [new("b x", "B x")]);
        Check(diff.Text == "a\nb x\nB x\nc\nd" && new string(diff.Kinds) == " -+  " && diff.Numbers.SequenceEqual([1, 0, 2, 3, 4]) &&
              new string(DiffView("x\ny", [new("", "x\ny")]).Kinds) == "++" && new string(DiffView("q", [new("a", "zz")]).Kinds) == " " &&
              new string(DiffView("k\nm\nn", [new("k\nl\nm", "k\nm")]).Kinds) == " -  ", "the Changes view: removed lines above, added green, whole lines, gone edits left out");
        static IEnumerable<(string, int, int)> Counts(List<(string File, int Added, int Removed, List<LauncherLogic.FileEdit> Edits)> c) => c.Select(x => (x.File, x.Added, x.Removed));
        Check(Counts(wrote).SequenceEqual([(@"src\app.js", 3, 0)]) && Counts(replaced).SequenceEqual([(@"C:\x\app.js", 1, 2)]) && Counts(edited).SequenceEqual([("m.ts", 3, 3)]) &&
              edited[0].Edits.SequenceEqual([new LauncherLogic.FileEdit("x", "y\nz"), new("p\nq", "r")]) && wrote[0].Edits.SequenceEqual([new LauncherLogic.FileEdit("", "a\nb\nc")]) &&
              ToolFileChanges("read_file", """{"path":"a"}""").Count == 0 && ToolFileChanges("write", "not json").Count == 0, "the lines each tool call changed");
        Check(AutoScrollSpeed(0) == 0 && AutoScrollSpeed(12) == 0 && AutoScrollSpeed(-12) == 0 && AutoScrollSpeed(40) > 0 && AutoScrollSpeed(-40) < 0 &&
              AutoScrollSpeed(100) > AutoScrollSpeed(40) && AutoScrollSpeed(5000) == 6000 && AutoScrollSpeed(-5000) == -6000, "middle-click scroll speed: dead zone, direction, faster further out, capped");
        Check(ThoughtFor(TimeSpan.FromMilliseconds(400)) == "Thought for under a second" && ThoughtFor(TimeSpan.FromSeconds(1.2)) == "Thought for 1 second" &&
              ThoughtFor(TimeSpan.FromSeconds(4.4)) == "Thought for 4 seconds", "the thinking duration line");
        Check(ToolCode("""{"path":"a.py","content":"print(1)"}""") =="```py\nprint(1)\n```" && ToolCode("""{"path":"a.py"}""") is null && ToolCode("not json") is null,
            "a finished call's code block");
    }



    // _toolBlock: the code a streaming tool call is writing, shown as a section like thinking; _toolShown: characters of it
    // already in the block. Both the turn's (MainWindow.Turns.cs).

    // The file or text a tool call is writing, as it streams: a collapsible section (folded into the THINKING row with View
    // thinking off) whose code shows in a colour-coded block. Calls without such an argument show only the status line.
    private void ShowToolCall(ChatReply r, string role, string args, string name, string path)
    {
        if (ToolBody.Match(args) is not { Success: true } m)
            return;
        var body = JsonPrefix(args, m.Index + m.Length);
        if (_toolBlock is null)
        {
            DetachAnswer(r);
            _toolBlock = StartToolBlock(r, role, name, path);
            _toolShown = 0;
        }
        var block = _toolBlock;
        if (body.Length > _toolShown)
        {
            var more = body[_toolShown..];
            _toolShown = body.Length;
            block.Text.Append(more);
            block.Body.AppendText(more);
            RenderSoon(block.View!);
        }
        block.Label!.Text = name.Length > 0 ? name : "tool call";
        var lines = block.Text.ToString().Count(c => c == (char)10) + 1;
        block.Preview!.Text = $"{path.Trim()}  ·  {lines:N0} {(lines == 1 ? "line" : "lines")}  ·  {_toolShown:N0} characters".TrimStart(' ', '·');
        if (!_turn.Follow)
            Reveal(_turn.Jump, true, slide: 10);
    }

    private StreamBlock StartToolBlock(ChatReply r, string role, string name, string path)
    {
        var block = new StreamBlock { Role = role, Kind = "toolcall" };
        if (r.LastRole is not null && r.LastRole != role)
            r.Content.Children.Add(ModelSwitchRule());
        r.LastRole = role;
        block.Body = BodyText($"```{LanguageOf(path)}\n", mono: false, muted: false, conv: _turn);
        block.View = MarkdownView(block.Body);
        var content = new StackPanel();
        content.Children.Add(block.Body);
        content.Children.Add(block.View);
        block.Expander = BuildToolExpander(name.Length > 0 ? name : "tool call", "", content, out block.Preview);
        block.Label = (TextBlock)((StackPanel)block.Expander.Header).Children[0];
        block.Expander.Expanded += (_, _) => { if (!block.Programmatic) block.Touched = true; };
        block.Expander.Collapsed += (_, _) => { if (!block.Programmatic) block.Touched = true; };
        r.Content.Children.Add(block.Expander);
        FadeIn(block.Expander);
        SetPulse(block, true);
        return block;
    }

    private static string LanguageOf(string path) => System.IO.Path.GetExtension(path.Trim()).TrimStart('.').ToLowerInvariant();

    // The call ended (it ran, or the model went on to other output): the code block closes, and the section folds unless opened.
    // Returns the block so a tool's result can join it.
    private StreamBlock? EndToolBlock()
    {
        if (_toolBlock is not { } block)
            return null;
        _toolBlock = null;
        block.Body.AppendText("\n```");
        Render(block.View!);
        SetPulse(block, false);
        Fold(block);
        return block;
    }

    private void AppendChatDelta(string role, string kind, string text, string name = "")
    {
        Activate(role, kind == "thinking" ? "Thinking" : kind == "tool" ? "Using tools" : "Working");
        if (_reply is not { } r)
            return;
        QueueRegroup();
        if (kind == "tool")
        {
            if (_toolArgs.Length == 0 && _callSentences is not null && r.AnswerText.Length > 0) // a call's text before its tool call
            {   // (its spoken "I'll do that") is read now, not after the work; what it says after starts a new sentence
                CallHandOver(r.AnswerText.ToString(), final: true);
                if (!char.IsWhiteSpace(r.AnswerText[^1]))
                    r.AnswerText.Append("\n\n");
            }
            var fresh = _toolArgs.Length == 0 || name.Length > 0 && _callStepTool.Length > 0 && name != _callStepTool; // a name missing from a delta is not a new call
            _toolArgs.Append(text);
            if (CallTurnRunning)
                CallStepDelta(kind, name, _toolArgs.ToString(), fresh); // the bubble above the call's orb
            var path = ToolPath.Match(_toolArgs.ToString()) is { Success: true } m ? " " + System.IO.Path.GetFileName(m.Groups[1].Value.Replace("\\\\", "\\")) : "";
            SetChatStatus($"Writing {(name.Length > 0 ? name + path : path.Length > 0 ? path.TrimStart() : "a tool call")}… {_toolArgs.Length:N0} characters");
            ShowToolCall(r, role, _toolArgs.ToString(), name, path);
            return; // the call's result joins its section once it has run (AddCodeTool)
        }
        var abandoned = _toolArgs.Length > 0; // a tool call cut off, or one that never ran
        _toolArgs.Clear();
        if (CallTurnRunning)
            CallStepDelta(kind, name, "", fresh: false, abandoned); // text after the last step: the bubble leaves
        EndToolBlock(); // a call cut off, or one that never ran, is followed by other output
        r.Status.Visibility = Visibility.Collapsed; // the thinking or text itself shows what is happening
        if (r.Block is null || r.Block.Kind != kind)
        {
            EndChatBlock();
            r.Block = StartChatBlock(r, role, kind);
        }
        var block = r.Block;
        block.Text.Append(text);
        block.Body.AppendText(text);
        if (kind == "text" && _pendingUser is { } user && Environment.TickCount64 - _pendingSaved > 10_000)
            SavePendingTurn(_turn, user, r.AnswerText.ToString() + (block.Expander is null ? "" : text)); // a crash keeps most of it
        if (block.View is { } view)
            RenderSoon(view);
        if (block.Expander is null)
        {
            r.AnswerText.Append(text);
            if (_callSentences is not null) // a call reads it; the whole answer each time is no cost to pay without one
                CallDelta(r.AnswerText.ToString());
        }
        else if (block.Preview is not null && block.Text.Length <= 300)
            block.Preview.Text = PreviewFor(block);
        if (!_turn.Follow)
            Reveal(_turn.Jump, true, slide: 10);
    }

    private StreamBlock StartChatBlock(ChatReply r, string role, string kind)
    {
        var block = new StreamBlock { Role = role, Kind = kind };
        if (r.LastRole is not null && r.LastRole != role) // another model takes over inside this reply
            r.Content.Children.Add(ModelSwitchRule());
        r.LastRole = role;
        if (kind == "text" && r.Stage == "answer")
        {
            block.Body = EnsureAnswer(r); // the answer streams straight into the prominent text, not a section
            block.View = r.Rendered;
            r.Content.Children.Add(block.Live = NewLiveLine());
            return block;
        }
        DetachAnswer(r);
        block.Body = BodyText("", mono: false, muted: kind == "thinking", conv: _turn);
        block.View = MarkdownView(block.Body);
        var content = new StackPanel();
        content.Children.Add(block.Body);
        content.Children.Add(block.View);
        var stage = r.StageTitle.Length > 0 ? r.StageTitle : r.Stage;
        var title = kind == "thinking" ? (r.Stage == "delegate" ? $"THINKING  ·  {stage.ToUpperInvariant()}" : "THINKING") : stage.ToUpperInvariant();
        block.Expander = BuildExpander(title, "", content, out block.Preview);
        block.Label = (TextBlock)((StackPanel)block.Expander.Header).Children[0];
        block.Expander.Expanded += (_, _) => { if (!block.Programmatic) block.Touched = true; };
        block.Expander.Collapsed += (_, _) => { if (!block.Programmatic) block.Touched = true; };
        r.Content.Children.Add(block.Expander);
        r.Content.Children.Add(block.Live = NewLiveLine()); // outside the section, so it shows while the section is folded
        if (kind == "thinking" && _settings.ViewThinking)
            FocusThinking(_turn.Panel); // it opens; the conversation's older thinking shuts
        FadeIn(block.Expander);
        SetPulse(block, true);
        return block;
    }

    // Answer text that streamed before a tool call or a new section stays where it is; text after them starts a new answer
    // below, so the reply reads in the order it happened. The final reply replaces only that last answer.
    private void DetachAnswer(ChatReply r)
    {
        if (r.Answer is null || r.Final is not null)
            return;
        if (r == _reply) // a call: this answer's last sentence is read now, and the next answer's sentences count from its start
        {
            CallHandOver(r.AnswerText.ToString(), final: true);
            _callQueued = 0;
        }
        if (r.AnswerText.ToString().Trim() is { Length: > 0 } shown)
            r.Earlier.Add(shown);
        (r.Answer, r.Rendered) = (null, null);
        r.AnswerText.Clear();
    }

    private TextBox EnsureAnswer(ChatReply r)
    {
        if (r.Answer is not null)
            return r.Answer;
        var box = r.Answer = BodyText("", mono: false, muted: false, conv: _turn);
        box.FontSize = ReadingFont;
        box.Margin = new Thickness(2, 4, 0, 0);
        r.Content.Children.Add(box);
        r.Rendered = MarkdownView(box);
        r.Content.Children.Add(r.Rendered);
        return box;
    }

    // The orchestrator's final reply is authoritative: it replaces whatever streamed into the answer.
    private void SetChatFinal(string text)
    {
        if (_reply is not { } r)
            return;
        r.Final = text;
        // A model that answered inside its thinking (a template that opens <think> and a model that never closes it): the
        // engine sends that text as the reply, so the section repeating it goes and the answer shows once.
        if (r.Answer is null)
            foreach (var section in r.Content.Children.OfType<Expander>().ToList())
                if (section.Content is StackPanel { Children.Count: > 0 } body && body.Children[0] is TextBox thought && thought.Text.Trim() == text.Trim())
                    r.Content.Children.Remove(section);
        r.AnswerText.Clear().Append(text);
        if (ImageGen.ResultCaption(text) is null)
        {
            EnsureAnswer(r).Text = text;
            ShowMarkdown(r);
        }
        else if (r.Answer is not null) // a picture's reply: its saved line is for the model; the picture says it all, so nothing shows
        {
            r.Answer.Text = "";
            ShowMarkdown(r);
        }
        if (!_turn.Follow)
            Reveal(_turn.Jump, true, slide: 10);
    }

    // Streamed text (the answer and the thinking / stage sections) shows as Markdown with coloured code: the TextBox keeps the
    // raw text, hidden, and a read-only RichTextBox shows it rendered. While it streams, every frame reveals a little more of
    // it (a typewriter) and re-renders only the tail after its last finished block.
    private sealed class MarkdownState
    {
        public required TextBox Raw;
        public int Shown; // characters of Raw.Text on screen
        public int Stable, StableBlocks; // the kept prefix (Markdown.StableLength) and the document blocks rendered from it
        // A code block still open at the tail: new code is appended to its lines plain, and coloured every ColourEveryMs
        public Panel? OpenCode; // its listing, a text block per line; null: none, or rebuild the tail next frame
        public string OpenFence = "", OpenLanguage = "";
        public int OpenCodeAt, OpenShown; // where its code starts in the text; the characters on screen when last appended to
        public int Coloured, ColourFrom; // its lines coloured for good (from the top), and where the next line starts in the text
        public double ColouredAt; // when the block was last coloured
    }

    // An unfinished code block's new lines are coloured at most about 9 times a second; the frames between only append the
    // new code uncoloured, so a long listing streams as fast as text does. Neither touches the lines already coloured.
    private const double ColourEveryMs = 110;

    private readonly HashSet<RichTextBox> _markdownDirty = new(); // views still revealing
    private bool _framing; // OnMarkdownFrame is subscribed
    private double _frameAt;
    private Func<double> _clockMs = () => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency; // --ui-smoke steps its own

    private RichTextBox MarkdownView(TextBox raw)
    {
        var view = new RichTextBox
        {
            IsReadOnly = true, IsDocumentEnabled = true, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(0), Margin = raw.Margin, FontFamily = FontFamily, Cursor = Cursors.IBeam, Tag = new MarkdownState { Raw = raw },
        };
        view.SetResourceReference(TextBoxBase.SelectionBrushProperty, "AccentLight");
        ForwardWheel(view, _turn);
        raw.Visibility = Visibility.Collapsed;
        Render(view);
        return view;
    }

    // All of the raw text, rendered from scratch.
    private void Render(RichTextBox view)
    {
        var s = (MarkdownState)view.Tag;
        var text = s.Raw.Text;
        view.Document = DocumentOf(s, text);
        Markdown.NoTopMargin(view.Document.Blocks.FirstBlock);
        WireCodeBlocks(view.Document.Blocks);
        (s.Shown, s.Stable, s.StableBlocks, s.OpenCode) = (text.Length, 0, 0, null);
    }

    private static FlowDocument DocumentOf(MarkdownState s, string markdown) =>
        Markdown.ToDocument(markdown, s.Raw.FontSize, muted: s.Raw.FontStyle == FontStyles.Italic); // BodyText's muted text is italic

    private void WireCodeBlocks(IEnumerable<Block> blocks)
    {
        foreach (var card in Markdown.CodeBlocks(blocks))
        {
            // on screen only while loaded: a re-render's new document unloads the old cards
            card.Loaded += (_, _) => { _codeBlocks.Add(card); PinCodeButtons(); };
            card.Unloaded += (_, _) => _codeBlocks.Remove(card);
            CopyButtonOf(card).Click += (sender, _) => CopyCode((Button)sender);
        }
    }

    // The first `shown` characters: the previous tail's blocks go, newly finished blocks are rendered once and kept, and
    // the unfinished tail is rendered again.
    // text: the raw text, of which s.Shown characters show. Nothing here may cost more as the reply grows, but for a finished
    // block (rendered once) and the tail after it: an open code block takes only its new code, without the whole text.
    private void RenderShown(RichTextBox view, MarkdownState s, string text)
    {
        var now = _clockMs();
        if (s.OpenCode is { } open && s.Shown > s.OpenShown && !ClosesFence(s, text))
        {
            AppendCode(open, text[s.OpenShown..s.Shown]);
            s.OpenShown = s.Shown;
            if (now - s.ColouredAt >= ColourEveryMs)
                ColourCode(s, open, text, now);
            return;
        }
        var shown = text[..s.Shown];
        var blocks = view.Document.Blocks;
        while (blocks.Count > s.StableBlocks)
        {
            var last = blocks.LastBlock;
            blocks.Remove(last);
            foreach (var card in Markdown.CodeBlocks([last]))
                _codeBlocks.Remove(card);
        }
        var stable = Markdown.StableLength(shown, s.Stable);
        if (stable > s.Stable)
        {
            s.StableBlocks += AddBlocks(view, s, shown[s.Stable..stable]);
            s.Stable = stable;
        }
        AddBlocks(view, s, shown[stable..]);
        s.OpenCode = null;
        if (Markdown.OpenCodeStart(shown, stable) is { } at && blocks.LastBlock is BlockUIContainer { Child: Border openCard } && Markdown.CodeBlocks([blocks.LastBlock]).Any() &&
            CodeTextOf(openCard) is { } code)
        {
            (s.OpenFence, s.OpenLanguage) = Markdown.FenceOf(shown[(shown.LastIndexOf('\n', at - 2) + 1)..(at - 1)]);
            (s.OpenCode, s.OpenCodeAt, s.OpenShown, s.Coloured, s.ColourFrom, s.ColouredAt) = (code, at, shown.Length, 0, at, now);
            // the code it copies is cut from the text when clicked (its Tag, which the document may serialize, stays a string):
            // rebuilding it on every frame would cost more as it grows
            OpenCopies.AddOrUpdate(CopyButtonOf(openCard), () => s.Raw.Text[s.OpenCodeAt..s.OpenShown].Replace("\r\n", "\n"));
        }
    }

    // Whether the lines completed since the open block last grew close it (all before them were checked as they came).
    private static bool ClosesFence(MarkdownState s, string text)
    {
        for (int at = text.LastIndexOf('\n', s.OpenShown - 1) + 1, end; at < s.Shown && (end = text.IndexOf('\n', at, s.Shown - at)) >= 0; at = end + 1)
            if (text.AsSpan(at, end - at).TrimStart().StartsWith(s.OpenFence))
                return true;
        return false;
    }

    // New code onto the open block's last line, and new lines below it, in the block's plain code colour.
    private static void AppendCode(Panel listing, string code)
    {
        var parts = code.Replace("\r", "").Split('\n');
        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0)
                listing.Children.Add(Markdown.CodeLine());
            if (parts[i].Length > 0)
                ((TextBlock)listing.Children[^1]).Inlines.Add(new Run(parts[i]));
        }
    }

    // Colours the open block's lines from the first one not coloured for good: highlighting the code from there gives what
    // highlighting all of it would, as long as no token runs across that line's start. The lines before the last (which may
    // still grow) are kept, but from a line where a token that can span lines (a block comment, a template string, a string
    // continued by a backslash) may have opened without closing, or one that runs into the last line.
    // ponytail: an opener that never closes keeps colouring from its line on each tick (as all of the block was before).
    private static void ColourCode(MarkdownState s, Panel listing, string text, double now)
    {
        s.ColouredAt = now;
        var pieces = Markdown.Highlight(text[s.ColourFrom..s.Shown].Replace("\r", ""), s.OpenLanguage);
        var lines = Markdown.CodeLines(pieces);
        for (var i = 0; i < lines.Count && s.Coloured + i < listing.Children.Count; i++)
            Markdown.SetCodeLine((TextBlock)listing.Children[s.Coloured + i], lines[i]);
        var keep = lines.Count - 1;
        var line = 0;
        var spans = new List<(int First, int Last)>(); // the lines of tokens that span lines
        foreach (var (piece, color) in pieces)
        {
            var breaks = piece.Count(c => c == '\n');
            if (color is null && (piece.Contains("/*") || piece.Contains("<!--") || piece.Contains('`') || piece.Contains("\\\n")))
                keep = Math.Min(keep, line);
            else if (color is not null && breaks > 0)
                spans.Add((line, line + breaks));
            line += breaks;
        }
        for (var i = spans.Count - 1; i >= 0; i--)
            if (spans[i].Last >= keep)
                keep = Math.Min(keep, spans[i].First);
        for (var i = 0; i < keep; i++)
            s.ColourFrom = text.IndexOf('\n', s.ColourFrom) + 1;
        s.Coloured += keep;
    }

    private int AddBlocks(RichTextBox view, MarkdownState s, string markdown)
    {
        var source = DocumentOf(s, markdown);
        var moved = source.Blocks.ToList();
        if (view.Document.Blocks.Count == 0)
            Markdown.NoTopMargin(moved.FirstOrDefault());
        WireCodeBlocks(moved);
        foreach (var block in moved)
        {
            source.Blocks.Remove(block); // a block belongs to one document at a time
            view.Document.Blocks.Add(block);
        }
        return moved.Count;
    }

    // ---- code blocks: a copy button that stays at the top right of the block's visible part

    private readonly HashSet<Border> _codeBlocks = new(); // rendered code blocks currently loaded
    private Action<string>? _copyCodeHook; // --ui-smoke: receives the copied code instead of the clipboard
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Button, Func<string>> OpenCopies = new(); // open blocks' Copy

    private static Button CopyButtonOf(Border card) => (Button)((Grid)card.Child).Children[1];
    // An unfinished block's listing (Markdown.OpenListing under its header); null for a closed block's.
    private static Panel? CodeTextOf(Border card) => ((Border)((StackPanel)((Grid)card.Child).Children[0]).Children[1]).Child as Panel;

    private void CopyCode(Button copy)
    {
        var code = OpenCopies.TryGetValue(copy, out var cut) ? cut() : (string)copy.Tag;
        if (_copyCodeHook is { } hook)
            hook(code);
        else
            CopyToClipboard(code, "Code copied", "Code block is empty");
        var label = (TextBlock)copy.Content;
        Markdown.CopyLabel(label, copied: true); // a check and "Copied" while the toast shows
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        timer.Tick += (_, _) => { timer.Stop(); Markdown.CopyLabel(label, copied: false); };
        timer.Start();
    }

    // While a block's top is scrolled above its conversation's viewport the button slides down with the viewport's top,
    // until it meets the block's bottom padding; then it leaves with the block.
    private void PinCodeButtons()
    {
        foreach (var card in _codeBlocks)
        {
            var scroll = _chat.Scroll.IsAncestorOf(card) ? _chat.Scroll : _code.Scroll.IsAncestorOf(card) ? _code.Scroll : null;
            if (scroll is null || !card.IsVisible)
                continue;
            var copy = CopyButtonOf(card);
            var top = card.TransformToAncestor(scroll).Transform(new Point()).Y;
            var room = card.ActualHeight - card.Padding.Top - card.Padding.Bottom - copy.ActualHeight;
            ((TranslateTransform)copy.RenderTransform).Y = Math.Clamp(-top, 0, Math.Max(0, room));
        }
    }

    // New text for a view: frames run (on WPF's render loop) until every view shows all of its text.
    private void RenderSoon(RichTextBox view)
    {
        _markdownDirty.Add(view);
        if (_framing)
            return;
        _framing = true;
        _frameAt = _clockMs();
        CompositionTarget.Rendering += OnMarkdownFrame;
    }

    private void OnMarkdownFrame(object? sender, EventArgs e) => MarkdownFrame();

    // At most one reveal every RevealEveryMs (about 20 redraws a second), not every screen frame.
    internal const double RevealEveryMs = 50;

    // One reveal: each streaming view shows more of what it received, max(1, backlog * dt / 120 ms) characters rounded to a
    // whole word, so a burst is caught up within about 120 ms and the text never lags far behind.
    private void MarkdownFrame()
    {
        var now = _clockMs();
        var dt = now - _frameAt;
        if (dt < RevealEveryMs)
            return;
        _frameAt = now;
        foreach (var view in _markdownDirty.ToList())
        {
            var s = (MarkdownState)view.Tag;
            var text = s.Raw.Text;
            var backlog = text.Length - s.Shown;
            if (backlog > 0)
            {
                s.Shown = WordEnd(text, s.Shown, s.Shown + Math.Clamp((int)Math.Ceiling(backlog * dt / 120), 1, backlog));
                if (s.Shown < text.Length && char.IsHighSurrogate(text[s.Shown - 1]))
                    s.Shown++; // never half an emoji
                RenderShown(view, s, text);
            }
            if (s.Shown >= text.Length)
                _markdownDirty.Remove(view);
        }
        if (_markdownDirty.Count == 0)
            StopFrames();
    }

    // Where a reveal from `shown` aiming at `target` stops: after the first whitespace at or past the target, else after the
    // last one before it; a backlog with no whitespace at all (a long token still arriving) shows up to the target.
    internal static int WordEnd(string text, int shown, int target)
    {
        for (var i = target - 1; i < text.Length; i++)
            if (char.IsWhiteSpace(text[i]))
                return i + 1;
        for (var i = target - 2; i >= shown; i--)
            if (char.IsWhiteSpace(text[i]))
                return i + 1;
        return target;
    }

    internal static void WordEndSelfTest()
    {
        // shown 0, aiming 2 chars into "Hello world": on to the space after Hello; a partial tail word waits for its space;
        // a backlog with no space at all shows up to the target
        if (WordEnd("Hello world", 0, 2) != 6 || WordEnd("one two thr", 0, 9) != 8 || WordEnd("one two thr", 4, 5) != 8 ||
            WordEnd("abcdefgh", 0, 3) != 3 || WordEnd("a\nb", 0, 1) != 2)
            throw new InvalidOperationException("Streaming: reveals do not stop at whole words");
    }

    private void StopFrames()
    {
        if (_framing)
            CompositionTarget.Rendering -= OnMarkdownFrame;
        _framing = false;
    }

    // The turn ended: everything still revealing shows in full, rendered from scratch.
    private void FlushMarkdown()
    {
        foreach (var view in _markdownDirty)
            Render(view);
        _markdownDirty.Clear();
        StopFrames();
    }

    // The final reply replaces whatever streamed; it and every section still revealing show in full now.
    private void ShowMarkdown(ChatReply r)
    {
        EnsureAnswer(r);
        _markdownDirty.Add(r.Rendered!);
        FlushMarkdown();
    }

    private void EndChatBlock()
    {
        if (_reply?.Block is not { } block)
            return;
        _reply.Block = null;
        block.Ended = Stopwatch.GetTimestamp();
        if (block.Kind == "thinking" && block.Expander is not null)
            block.Expander.DataContext = Stopwatch.GetElapsedTime(block.Started, block.Ended).TotalSeconds; // the folded row sums these
        _chatClosed.Add(block);
        DropLive(block); // the call's live line moves to its next block; its usage event adds the exact stats
        if (block.Expander is null)
            return;
        SetPulse(block, false);
        if (block.Preview is not null)
            block.Preview.Text = PreviewFor(block);
        Fold(block);
    }

    private void AddChatNote(ChatReply r, string text, bool error = false)
    {
        var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 8, 0, 0), FontSize = 12 };
        if (error)
            note.Foreground = (Brush)new BrushConverter().ConvertFromString("#FF667A")!;
        else
            note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        r.Content.Children.Add(note);
    }

    // ---- conversation list

    // Adds to the running turn's conversation.
    private void ChatAdd(UIElement element)
    {
        _turn.Empty.Visibility = Visibility.Collapsed;
        _turn.Panel.Children.Add(element);
        if (!_turn.Follow)
            Reveal(_turn.Jump, true, slide: 10);
        FadeIn(element);
    }

    // Same follow-the-tail rule as Model Output: stay at the end unless the user scrolled up.
    private void ChatScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        var c = ConvOf(sender);
        PinCodeButtons();
        if (e.VerticalChange != 0 && e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0)
        {
            c.Follow = c.Scroll.VerticalOffset >= c.Scroll.ScrollableHeight - 8;
            if (c.Follow)
                Reveal(c.Jump, false, slide: 10);
        }
        else if (c.Follow && (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0))
            c.Scroll.ScrollToEnd();
    }

    private void ChatJump_Click(object sender, RoutedEventArgs e) => Jump(ConvOf(sender));

    private void Jump(Conversation c)
    {
        c.Follow = true;
        c.Scroll.ScrollToEnd();
        Reveal(c.Jump, false, slide: 10);
    }

}
