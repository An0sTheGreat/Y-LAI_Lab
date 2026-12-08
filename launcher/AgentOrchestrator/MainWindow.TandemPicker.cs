using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace AgentOrchestrator;

// The Tandem workflow's chat box picker (spec 2026-12-08-tandem-workflow): two columns of agents, Lead on the left and Partner on
// the right, the side picked on one greyed on the other; a note that only agents show here; the Strata line when both sides are on
// Strata; "Next message: Partner"; then (Chat) the shared purpose, which is the Lead's, in two columns. The chip reads "Lead ⇄ Partner".
public partial class MainWindow
{
    public const string TandemPickerNote = "In Tandem mode, only agents are shown here. Set them up in Model settings.";
    public const string TandemStrataLine = "Each hand-over restarts Strata (a few minutes).";

    // The conversation's pair as the picker shows it (its target leads).
    private (string Lead, string Partner)? PickerPair(Conversation c) => TargetOf(c) is { } lead ? TandemPairFor(c, lead.Role) : null;

    // The chip: "<Lead> ⇄ <Partner>  ▾" in Tandem, else null (the caller's own text).
    private string? TandemChip(Conversation? c) =>
        c is not null && PickerPair(c) is var (lead, partner) ? $"{ChatName(CardFor(lead), lead)} ⇄ {ChatName(CardFor(partner), partner)}  ▾" : null;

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

    private ContextMenu BuildTandemMenu(Button chip, Conversation c)
    {
        var menu = new ContextMenu { PlacementTarget = chip, Placement = PlacementMode.Top, Tag = "TandemPicker" };
        var (lead, partner) = PickerPair(c)!.Value;
        var options = new MenuItem { Header = "Options…", ToolTip = "Model settings for these agents" };
        options.Click += (_, _) => Dispatcher.InvokeAsync(() => OpenModelOptions(c), System.Windows.Threading.DispatcherPriority.Background);
        menu.Items.Add(options);
        Separator Line() => new() { Style = (Style)FindResource("MenuSeparator") };
        menu.Items.Add(Line());

        TextBlock Small(string text, double size = 11)
        {
            var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            return t;
        }
        // One column: its header, then every agent the picker lists (its model, or its Start with preset, under its name)
        StackPanel Column(string title, string picked, string other, Action<string> pick)
        {
            var column = new StackPanel { Margin = new Thickness(0, 0, 4, 0), Tag = title };
            column.Children.Add(new TextBlock { Text = title, FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 2, 0, 4) });
            foreach (var card in ListedWorkers(c))
            {
                var name = ChatName(card, card.Role);
                var detail = Tandem.StartSettings(_settings, card.Role) is { } start ? $"{start.Label} · {(start.Kind == "basalt" ? "Basalt" : "Strata")}" : card.ModelName;
                var item = new MenuItem
                {
                    Header = new StackPanel { Children = { new TextBlock { Text = name }, Small(detail) } },
                    IsChecked = card.Role == picked, IsEnabled = card.Role != other && (card.IsBuiltIn || card.SetupProblem is null),
                    Tag = card.Role, ToolTip = card.Role == other ? $"{name} is the other side" : detail,
                };
                System.Windows.Automation.AutomationProperties.SetName(item, $"{title}: {name}");
                item.Click += (_, _) => { menu.IsOpen = false; if (card.Role != picked) pick(card.Role); };
                column.Children.Add(item);
            }
            return column;
        }
        var columns = new Grid { Tag = "TandemColumns", MinWidth = 460 };
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        var leadColumn = Column("Lead", lead, partner, role => PickWorker(c, role));
        var partnerColumn = Column("Partner", partner, lead, role => PickPartner(c, role));
        var divider = new Border { BorderThickness = new Thickness(1, 0, 0, 0), Child = partnerColumn, Padding = new Thickness(4, 0, 0, 0) };
        divider.SetResourceReference(Border.BorderBrushProperty, "Hover");
        Grid.SetColumn(divider, 1);
        columns.Children.Add(leadColumn);
        columns.Children.Add(divider);
        menu.Items.Add(columns);

        // the note (its click opens Model settings) and, both sides on Strata, the restart line
        var note = new MenuItem { Header = Small(TandemPickerNote), Tag = "TandemNote", ToolTip = "Open Model settings" };
        note.Click += (_, _) => Dispatcher.InvokeAsync(() => OpenModelOptions(c), System.Windows.Threading.DispatcherPriority.Background);
        menu.Items.Add(note);
        if (StrataWorker(lead) && StrataWorker(partner))
            menu.Items.Add(new MenuItem { Header = Small(TandemStrataLine), IsHitTestVisible = false, Focusable = false, Tag = "TandemStrata" });

        menu.Items.Add(Line());
        var next = new MenuItem { Header = $"Next message: {ChatName(CardFor(partner), partner)}", IsCheckable = true, IsChecked = _settings.TandemNextDeep, Tag = "TandemNext",
            ToolTip = "The next message goes to the Partner; the one after comes back" };
        next.Click += (_, _) => _settings.TandemNextDeep = next.IsChecked;
        menu.Items.Add(next);

        // Chat: the shared purpose (the Lead's; the Partner works under it), two columns
        if (!c.IsCode && CardFor(lead) is { } leader)
        {
            menu.Items.Add(Line());
            menu.Items.Add(new MenuItem { Header = "Purpose · Lead and Partner", IsHitTestVisible = false, Focusable = false, FontSize = 11 });
            var now = Purposes.Of(leader.Config.Purpose).Id;
            var grid = new UniformGrid { Columns = 2, Tag = "TandemPurposes" };
            foreach (var p in Purposes.All)
            {
                var item = new MenuItem { Header = p.Name, IsChecked = p.Id == now, ToolTip = p.Description.Length > 0 ? p.Description : null, Tag = "purpose:" + p.Id };
                item.Click += (_, _) => { menu.IsOpen = false; if (p.Id != now) Forget(SaveChatPurpose(leader.Role, p.Id)); };
                grid.Children.Add(item);
            }
            menu.Items.Add(grid);
        }
        return menu;
    }
}
