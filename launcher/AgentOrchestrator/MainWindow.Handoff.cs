using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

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
            return false;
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
}
