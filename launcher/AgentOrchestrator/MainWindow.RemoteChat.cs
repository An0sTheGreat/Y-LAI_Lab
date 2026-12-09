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
}

// Remote mode's sidebar and chat view (SYNCED-BUILD.md 5): the list is the primary's /api/conversations, kept in memory only and
// fetched on focus, on the sidebar showing and every 5 s while the window shows; a row opens that chat's history here. Nothing of
// it is written to this PC's store.
public partial class MainWindow
{
    private RemoteChat? _remote; // the primary's chat the Chat view shows; null: this PC's own (or none in Remote yet)

    // The primary: its name and client. The smoke points it at a loopback stub.
    internal Func<Task<(string Name, PrimaryClient Client)?>> _remoteFind = null!;
    private (string Name, PrimaryClient Client)? _remotePrimary; // found once, dropped when it stops answering
    private JsonObject? _remoteList; // its last /api/conversations (memory only)
    private bool _remoteShown, _remoteFetching;
    private DispatcherTimer? _remoteTimer;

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
            _remoteTimer.IsEnabled = InRemote && IsVisible && WindowState != WindowState.Minimized;
    }

    // RefreshModeSwitch: Remote entered or left (a live Synced <-> Remote switch too). The view and list change sides.
    private void RemoteFollowMode()
    {
        if (_remoteTimer is null)
            InitRemote();
        if (InRemote == _remoteShown)
            return;
        _remoteShown = InRemote;
        (_remotePrimary, _remoteList) = (null, null);
        RemoteStrip.Visibility = InRemote ? Visibility.Visible : Visibility.Collapsed;
        RemoteStrip.Text = "Looking for the primary…";
        if (ChatTurnShown)
            ParkChatTurn(); // a turn of this PC's carries on, parked
        ClearChatConversation(); // the list follows InRemote
        RemoteTimerFollow();
        if (InRemote) // after the caller's work: a switch there and straight back fetches nothing
            Dispatcher.InvokeAsync(() => _ = RefreshRemoteListAsync(), DispatcherPriority.Background);
    }

    internal async Task RefreshRemoteListAsync()
    {
        if (!InRemote || _remoteFetching)
            return;
        _remoteFetching = true;
        var before = _remoteList?.ToJsonString();
        try
        {
            // ponytail: no primary means a fresh FindPrimaryAsync probe every refresh; 4c's offline handling backs off
            _remotePrimary ??= await _remoteFind();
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
        row.Click += (_, _) => _ = OpenRemoteChat(id);
        return row;
    }

    // A row of the primary's: its history in the Chat view (user and assistant text; pictures, tool chips and contexts are not shown).
    internal async Task OpenRemoteChat(string id)
    {
        if (_remotePrimary is not { } p)
            return;
        EndCall();
        if (ChatTurnShown)
            ParkChatTurn();
        ClearChatConversation();
        var remote = _remote = new RemoteChat(p.Name, p.Client, id);
        ShowView(chat: true);
        RefreshSidebarList(); // its row highlighted
        JsonObject conv;
        try { conv = await p.Client.ConversationAsync(id); }
        catch (Exception x) when (x is RemoteUnavailableException or HttpRequestException)
        {
            Toast($"Could not open the chat on {p.Name}: {x.Message}", "#FF667A");
            return;
        }
        if (_remote != remote) // another opened meanwhile
            return;
        var messages = (conv["messages"]?.AsArray().OfType<JsonObject>() ?? []).Select(m => new LauncherLogic.ChatMessage(
            m["role"]?.ToString() ?? "", m["text"]?.ToString() ?? "", DateTimeOffset.TryParse(m["time"]?.ToString(), out var t) ? t : null,
            Stats: m["stats"]?.ToString())).ToList();
        Replay(_chat, messages, ChatTarget()?.Role ?? "");
    }

    // Remote's send (SendOrQueue): Remote mode slice 4b sends through _remote's client (a new chat: Id "" takes the returned id).
    // Until then nothing is sent, and never into this PC's store.
    private void RemoteSend()
    {
        Toast(_remote is null ? "The primary isn't reachable" : $"Sending to {_remote.Name} is not built yet", "#F7C873");
    }
}
