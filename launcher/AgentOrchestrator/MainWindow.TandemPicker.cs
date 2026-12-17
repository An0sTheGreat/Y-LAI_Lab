using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace AgentOrchestrator;

// The chat box picker (the owner's concept, 2026-12-08), top to bottom: WORKFLOW, a segmented Lead | Tandem | Lead + Review |
// Tri-Model (Tri-Model only with projects on), Automatic swaps under Tandem; one column per role of the workflow (Lead; Lead and
// Partner; Lead and Reviewer; Lead, Implementer and Reviewer), each listing every agent with its model or preset and an engine
// badge; the workflow's notes; PURPOSE chips (Chat); Model settings…. Any agent can play any role: the Reviewer and Implementer
// picks go to the engine as role_agents. The chip reads "Lead ⇄ Partner" in Tandem.
public partial class MainWindow
{
    public const string TandemPickerNote = "In Tandem mode, only agents are shown here. Set them up in Model settings.";
    public const string TandemSoloLine = "Same agent on both sides: the Lead works alone.";
    public const string TandemStrataLine = "Each hand-over restarts Strata (a few minutes).";

    // The conversation's pair as the picker shows it (its target leads).
    // Solo (the same agent on both sides) included.
    private (string Lead, string Partner)? PickerPair(Conversation c) => TargetOf(c) is { } lead ? PickedPair(c, lead.Role) : null;

    // The chip: "<Lead> ⇄ <Partner>  ▾" in Tandem ("<Lead> only  ▾" Solo), else null (the caller's own text).
    private string? TandemChip(Conversation? c) => c is null || PickerPair(c) is not var (lead, partner) ? null
        : lead == partner ? $"{ChatName(CardFor(lead), lead)} only  ▾"
        : $"{ChatName(CardFor(lead), lead)} ⇄ {ChatName(CardFor(partner), partner)}  ▾";

    // Purpose for the request: the Partner works under the Lead's (the engine's purpose_from).
    private Dictionary<string, object>? TandemPurposeFrom() => _tandemPair is var (lead, partner) ? new() { [partner] = lead } : null;

    private void PickPartner(Conversation c, string role)
    {
        if (c.IsCode)
        {
            if (!EnsureCodeConversation(SelectedProjectPath()) || _codeConv is not { } conv)
                return;
            conv.Partner = role;
            StoreDo(() => _store.Save(conv));
        }
        else
        {
            _settings.ChatPartner = role;
            _settings.Save();
        }
        RefreshChatTarget();
        c.Input.Focus();
    }

    // What an agent runs on: its model (or Start with preset) and the engine, Basalt, Strata, llama.cpp or API.
    private (string Detail, string Engine) AgentEngine(RoleCard card) =>
        StartOf(card.Role) is { } start ? (start.Label, start.Kind == "basalt" ? "Basalt" : "Strata")
        : (card.ModelName, BasaltWorker(card.Role) ? "Basalt" : StrataWorker(card.Role) ? "Strata" : LocalWorker(card.Role) ? "llama.cpp" : "API");

    private string AgentDetail(RoleCard card) => AgentEngine(card) is var (detail, engine) ? $"{detail} · {engine}" : "";

    // The workflows in the picker's order; Tri-Model only while projects are on (Settings' Projects).
    public static readonly (string Id, string Name, string Hint)[] Workflows =
    [
        ("solo", "Lead", "The lead does everything alone. Fastest; best with a strong model."),
        ("tandem", "Tandem", "Lead + Partner: when the lead gets stuck its partner takes over, then hands back. No project runs."),
        ("dual", "Lead + Review", "The lead does the work and the reviewer checks every finished item."),
        ("tri", "Tri-Model", "The lead plans, the implementer writes every change, and the reviewer checks each item."),
    ];

    private IEnumerable<(string Id, string Name, string Hint)> ShownWorkflows() => Workflows.Where(w => w.Id != "tri" || _settings.Projects || _settings.WorkflowMode == "tri");

    // The workflow's role columns.
    public static string[] WorkflowRoles(string mode) => mode switch
    {
        "tandem" => ["Lead", "Partner"], "dual" => ["Lead", "Reviewer"], "tri" => ["Lead", "Implementer", "Reviewer"], _ => ["Lead"],
    };

    // The agent that plays a helper role ("reviewer", "implementer"): the pick, or the role itself (its own settings).
    private string RoleAgent(string role) => _settings.RoleAgents.TryGetValue(role, out var agent) && agent != role && AgentExists(agent) ? agent : role;

    // The request's "role_agents": the helper roles of the workflow given to another agent; null when none is.
    private Dictionary<string, object>? RoleAgentsRequest()
    {
        var roles = _settings.WorkflowMode switch { "dual" => new[] { "reviewer" }, "tri" => ["implementer", "reviewer"], _ => [] };
        var picks = roles.Where(r => RoleAgent(r) != r).ToDictionary(r => r, r => (object)RoleAgent(r));
        return picks.Count > 0 ? picks : null;
    }

    private void SetRoleAgent(string role, string agent)
    {
        if (agent == role)
            _settings.RoleAgents.Remove(role);
        else
            _settings.RoleAgents[role] = agent;
        _settings.Save();
        RefreshChatTarget();
    }

    // Every agent a column lists: the listed workers, and the helper roles' own workers (so their own settings can be picked back).
    private List<RoleCard> PickerAgents(Conversation? c = null)
    {
        var agents = ListedWorkers(c ?? _chat).ToList();
        foreach (var role in new[] { "implementer", "reviewer" })
            if (WorkflowRoles(_settings.WorkflowMode).Contains(char.ToUpperInvariant(role[0]) + role[1..]) && CardFor(role) is { } own && !agents.Contains(own))
                agents.Insert(0, own);
        return agents;
    }

    // The agent a column has picked.
    private string ColumnPick(Conversation c, string column) => column switch
    {
        "Lead" => TargetOf(c)?.Role ?? "planner",
        "Partner" => PickerPair(c)?.Partner ?? Tandem.Partner,
        _ => RoleAgent(column.ToLowerInvariant()),
    };

    private void PickColumn(Conversation c, string column, string agent)
    {
        if (column == "Lead")
            PickWorker(c, agent);
        else if (column == "Partner")
            PickPartner(c, agent);
        else
            SetRoleAgent(column.ToLowerInvariant(), agent);
    }

    // A workflow picked in the chat box: as Settings applied it. While a reply runs it applies from the next message (the turn's
    // request and its engine's config.json were read when it started); a project run still refuses it.
    private void PickWorkflow(string mode)
    {
        if (mode == _settings.WorkflowMode)
            return;
        if (_process is not null)
        {
            Toast("Wait for the reply or run to finish", "#F7C873");
            return;
        }
        SetWorkflow(mode);
    }

    // The engine badges' tints: the text color, and the same at a low alpha behind it (reads on the light and dark themes).
    private static readonly Dictionary<string, Color> EngineTints = new()
    {
        ["Basalt"] = Color.FromRgb(0xE8, 0x92, 0x4A), ["Strata"] = Color.FromRgb(0xA7, 0x8B, 0xFA),
        ["llama.cpp"] = Color.FromRgb(0x3F, 0xB8, 0xA8), ["API"] = Color.FromRgb(0x5B, 0x9B, 0xF0),
    };

    private static Border EngineBadge(string engine)
    {
        var tint = EngineTints.GetValueOrDefault(engine, Colors.Gray);
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x30, tint.R, tint.G, tint.B)), CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 1, 7, 2),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Tag = "Engine",
            Child = new TextBlock { Text = engine, FontSize = 10.5, Foreground = new SolidColorBrush(tint) },
        };
    }

    private ContextMenu BuildTandemMenu(Button chip, Conversation c) => BuildPicker(chip, c);

    // The message box of a conversation, its empty text and scroller (MainWindow.Landing.cs).
    private (FrameworkElement Box, FrameworkElement Empty, ScrollViewer Scroll) ComposerOf(Conversation c) =>
        c.IsCode ? (CodeComposer, CodeEmpty, CodeScroll) : (ChatComposer, ChatEmpty, ChatScroll);

    private const double PickerGap = 8; // between the picker and the message box
    private double _pickerHeight; // the open picker's height: an empty conversation centres it and the box together (PlaceComposer)
    private FrameworkElement? _pickerBox;

    // The picker sits on the message box, as wide as it, with no gap; an empty conversation centres the two together.
    private ContextMenu BuildPicker(Button chip, Conversation c)
    {
        var (box, empty, scroll) = ComposerOf(c);
        var menu = new ContextMenu { PlacementTarget = box, Placement = PlacementMode.Top, Tag = "Picker", Style = (Style)FindResource("PickerMenu"), Width = Math.Max(420, box.ActualWidth), VerticalOffset = -PickerGap };
        void Fit()
        {
            (_pickerHeight, _pickerBox) = (menu.ActualHeight + PickerGap, box);
            PlaceComposer(box, empty, scroll.Content as Panel, animate: false);
            menu.VerticalOffset = menu.VerticalOffset == -PickerGap ? -PickerGap - 0.01 : -PickerGap; // a new offset re-places the popup on the moved box
        }
        menu.Opened += (_, _) => Dispatcher.BeginInvoke(Fit, System.Windows.Threading.DispatcherPriority.Loaded);
        menu.Closed += (_, _) =>
        {
            (_pickerHeight, _pickerBox) = (0, null);
            PlaceComposer(box, empty, scroll.Content as Panel, animate: true);
        };
        FillPicker(menu, c, () => Dispatcher.BeginInvoke(Fit, System.Windows.Threading.DispatcherPriority.Loaded));
        return menu;
    }

    // The picker's rows; refit: after a workflow pick rebuilds them in place (the picker stays open).
    private void FillPicker(ContextMenu menu, Conversation c, Action refit)
    {
        RefreshSetupProblems();
        menu.Items.Clear();
        var mode = _settings.WorkflowMode is "tandem" or "dual" or "tri" ? _settings.WorkflowMode : "solo";
        Separator Line() => new() { Style = (Style)FindResource("MenuSeparator"), Margin = new Thickness(0, 6, 0, 2) };
        TextBlock Muted(string text, double size = 11, string brush = "Muted")
        {
            var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 4, 10, 0) };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }
        TextBlock Label(string text) { var t = Muted(text.ToUpperInvariant(), 10.5); t.Margin = new Thickness(10, 6, 10, 6); t.Tag = "Label"; return t; }
        MenuItem Static(FrameworkElement content, string tag) => new() { Header = content, IsHitTestVisible = false, Focusable = false, Tag = tag, Padding = new Thickness(0) };

        // WORKFLOW: the segmented track, then Automatic swaps under Tandem
        menu.Items.Add(Static(Label("Workflow"), "WorkflowHeader"));
        var track = new Border { Padding = new Thickness(3), Margin = new Thickness(8, 0, 8, 0), CornerRadius = (CornerRadius)FindResource("ControlRadius"), Tag = "Workflows" };
        track.SetResourceReference(Border.BackgroundProperty, "Panel");
        var segments = new UniformGrid { Rows = 1 };
        foreach (var w in ShownWorkflows())
        {
            var seg = new ToggleButton { Content = w.Name, IsChecked = mode == w.Id, ToolTip = w.Hint, Tag = "workflow:" + w.Id, Style = (Style)FindResource("HeaderSeg"), FontSize = 12, Padding = new Thickness(10, 5, 10, 5) };
            System.Windows.Automation.AutomationProperties.SetName(seg, "Workflow: " + w.Name);
            seg.Click += (_, _) =>
            {
                seg.IsChecked = mode == w.Id;
                PickWorkflow(w.Id);
                FillPicker(menu, c, refit); // stays open: the new workflow's columns
                refit();
            };
            segments.Children.Add(seg);
        }
        track.Child = segments;
        menu.Items.Add(track);
        if (mode == "tandem")
        {
            var auto = new MenuItem { Header = "Automatic swaps", IsCheckable = true, IsChecked = _settings.TandemAuto, StaysOpenOnClick = true, Tag = "TandemAuto", Margin = new Thickness(0, 4, 0, 0),
                InputGestureText = "the partner takes over when the lead is stuck",
                ToolTip = "When the Lead gets stuck, its Partner takes over until the problem is fixed. Off: the chat only says it looks stuck." };
            auto.Click += (_, _) => { _settings.TandemAuto = auto.IsChecked; _settings.Save(); ShowWorkflowMode(); };
            menu.Items.Add(auto);
        }
        menu.Items.Add(Line());

        // The role columns: every agent in each (a helper role's own worker first, so its own settings can be picked back)
        var columns = WorkflowRoles(mode);
        var grid = new Grid { Tag = "RoleColumns" };
        var listed = ListedWorkers(c).ToList();
        for (var i = 0; i < columns.Length; i++)
        {
            var column = columns[i];
            var agents = listed.ToList();
            if (column is "Implementer" or "Reviewer" && CardFor(column.ToLowerInvariant()) is { } own && !agents.Contains(own))
                agents.Insert(0, own);
            var picked = ColumnPick(c, column);
            var panel = new StackPanel { Tag = column };
            panel.Children.Add(Label(column));
            foreach (var card in agents)
            {
                var name = ChatName(card, card.Role);
                var broken = card.IsCustom ? card.SetupProblem : null;
                var (detail, engine) = AgentEngine(card);
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                var sub = Muted(broken ?? detail, 11);
                (sub.TextWrapping, sub.TextTrimming, sub.Margin) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis, new Thickness(0, 1, 0, 0));
                text.Children.Add(sub);
                var row = new DockPanel { LastChildFill = true };
                if (columns.Length == 1 && broken is null && !(LauncherLogic.FollowerRoles.Contains(card.Role) && card.FollowsMain))
                {
                    var load = new Button { Content = "⤓", FontSize = 13, Width = 26, Padding = new Thickness(0), Margin = new Thickness(6, 0, 0, 0), Tag = "Load",
                        ToolTip = $"Load {name}'s model now, so the first reply doesn't wait for it", IsEnabled = !_chatBusy && _loadingRole is null && _process is null };
                    load.SetResourceReference(StyleProperty, "GhostButton");
                    System.Windows.Automation.AutomationProperties.SetName(load, "Load " + name);
                    load.Click += (_, e) => { e.Handled = true; menu.IsOpen = false; Forget(LoadRoleAsync(card.Role, card.Title)); };
                    DockPanel.SetDock(load, Dock.Right);
                    row.Children.Add(load);
                }
                if (broken is null)
                {
                    var badge = EngineBadge(engine);
                    DockPanel.SetDock(badge, Dock.Right);
                    row.Children.Add(badge);
                }
                row.Children.Add(text);
                var item = new MenuItem
                {
                    Header = row, IsChecked = card.Role == picked, IsEnabled = broken is null || card.IsBuiltIn, Tag = card.Role,
                    ToolTip = broken is null ? $"{detail} · {engine}" : card.SetupTip, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                };
                System.Windows.Automation.AutomationProperties.SetName(item, $"{column}: {name}");
                item.Click += (_, _) => { menu.IsOpen = false; if (card.Role != picked) PickColumn(c, column, card.Role); };
                panel.Children.Add(item);
            }
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            UIElement cell = panel;
            if (i > 0)
            {
                var divider = new Border { BorderThickness = new Thickness(1, 0, 0, 0), Child = panel, Padding = new Thickness(4, 0, 0, 0), Margin = new Thickness(4, 0, 0, 0) };
                divider.SetResourceReference(Border.BorderBrushProperty, "Hover");
                cell = divider;
            }
            Grid.SetColumn(cell, i);
            grid.Children.Add(cell);
        }
        menu.Items.Add(grid);

        // The workflow's notes
        var lead = ColumnPick(c, "Lead");
        if (mode == "tandem" && PickerPair(c) is var (pairLead, partner))
        {
            if (pairLead == partner)
                menu.Items.Add(Static(Muted($"Same agent on both sides: {ChatName(CardFor(pairLead), pairLead)} works alone.", 11, "AccentLight"), "TandemSolo"));
            else
            {
                menu.Items.Add(Static(Muted(TandemPickerNote), "TandemNote"));
                if (StrataWorker(pairLead) && StrataWorker(partner))
                    menu.Items.Add(Static(Muted(TandemStrataLine), "TandemStrata"));
                var next = new MenuItem { Header = $"Next message goes to {ChatName(CardFor(partner), partner)}", IsCheckable = true, IsChecked = _settings.TandemNextDeep, Tag = "TandemNext",
                    Margin = new Thickness(0, 4, 0, 0), ToolTip = "The next message goes to the Partner; the one after comes back" };
                next.Click += (_, _) => _settings.TandemNextDeep = next.IsChecked;
                menu.Items.Add(next);
            }
        }
        else if (mode is "dual" or "tri")
        {
            var picks = columns.Select(col => ColumnPick(c, col)).ToList();
            var twice = picks.GroupBy(p => p).FirstOrDefault(g => g.Count() > 1)?.Key;
            menu.Items.Add(Static(twice is not null
                ? Muted($"{ChatName(CardFor(twice), twice)} fills more than one role: it plays each in turn.", 11, "AccentLight")
                : Muted(mode == "tri" ? "Projects: the lead plans, the implementer writes, the reviewer checks. Chats go to the lead." : "Projects: the lead works, the reviewer checks each item. Chats go to the lead."), "RoleNote"));
        }

        // PURPOSE (Chat): the Lead's; in Tandem the Partner works under it
        if (!c.IsCode && CardFor(lead) is { } leader)
        {
            menu.Items.Add(Line());
            var solo = mode != "tandem" || PickerPair(c) is var (l, p) && l == p;
            menu.Items.Add(Static(Label(solo ? $"{ChatName(leader, leader.Role)}'s purpose" : "Purpose · lead and partner"), "PurposeHeader"));
            var now = Purposes.Of(leader.Config.Purpose).Id;
            var chips = new WrapPanel { Tag = "Purposes", Margin = new Thickness(8, 0, 8, 4) };
            foreach (var pur in Purposes.All)
            {
                var chip2 = new ToggleButton { Content = pur.Name, IsChecked = pur.Id == now, ToolTip = pur.Description.Length > 0 ? pur.Description : null, Tag = "purpose:" + pur.Id,
                    Style = (Style)FindResource("PurposeChip") };
                chip2.Click += (_, _) => { menu.IsOpen = false; if (pur.Id != now) Forget(SaveChatPurpose(leader.Role, pur.Id)); };
                chips.Children.Add(chip2);
            }
            menu.Items.Add(chips);
        }

        // The engine's repeat guard (AppSettings.RepeatGuard), Chat and Code alike
        menu.Items.Add(Line());
        var guard = new ToggleButton { Style = (Style)FindResource("ToggleSwitch"), Tag = "RepeatGuard", IsChecked = _settings.RepeatGuard, VerticalAlignment = VerticalAlignment.Center,
            LayoutTransform = new ScaleTransform(0.75, 0.75) }; // as View thinking's
        System.Windows.Automation.AutomationProperties.SetName(guard, "Repeat guard");
        guard.Click += (_, _) => { _settings.RepeatGuard = guard.IsChecked == true; _settings.Save(); };
        guard.Margin = new Thickness(10, 0, 0, 0); // just after its label
        var guardText = new TextBlock { Text = "Repeat guard", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        menu.Items.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(10, 4, 8, 4),
            Background = Brushes.Transparent, ToolTip = RepeatGuardTip, Children = { guardText, guard } });

        // Model settings… for the Lead
        var options = new MenuItem { Header = "Model settings…", Tag = "Options", ToolTip = "Model settings for these agents" };
        options.Click += (_, _) => Dispatcher.InvokeAsync(() => OpenModelOptions(c), System.Windows.Threading.DispatcherPriority.Background);
        menu.Items.Add(options);
    }

    // The picker's Repeat guard tooltip (the web picker's is the same, composer.js).
    internal const string RepeatGuardTip = "On: when a model makes the same tool call and gets the same result more than 3 times in one reply, it is warned, " +
        "and after 3 warnings the reply stops, so a looping model cannot run on. Off: repeated calls run freely, for work that retries the same " +
        "step (a page still loading, a list read again). The reply's tool-call limit still applies.";
}
