using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;

namespace AgentOrchestrator;

// Skill and command completion in the Chat and Code message boxes: typing "/" or "$" and part of a name anywhere in the
// message (at its start or after a space or new line, so never inside "src/app" or a URL) lists the matching skills (and,
// for a "/" that starts the message, the app's commands such as /compact) above the box, each with what it does. Up/Down
// move the highlight, Tab cycles (writes the next row into the box, Shift+Tab the one before; the list stays), Enter completes
// that word alone ("/name "), a click completes, Escape closes, and so does a
// space or moving the caret off the word. A message that names a skill this way sends it with the turn (CurrentExtras),
// switched on or not.
public partial class MainWindow
{
    private static readonly Regex SkillToken = new(@"(?<!\S)([/$])([\w.-]*)\z"); // on the text before the caret
    private static readonly Regex ArgToken = new(@"\A/([\w.-]+) (\w*)\z"); // a command's argument in progress: "/ponytail u"

    private Popup? _skillPopup;
    private StackPanel? _skillRows;
    private ScrollViewer? _skillScroll;
    private ToggleButton? _skillFavorites;
    private TextBox? _skillInput;
    private int _skillIndex;
    private bool _skillCycled; // Tab has written a row into the box: the next Tab moves on (RefreshSkillCompletion resets it)
    private bool _skillWriting; // Tab is writing a row into the box: that change neither refilters nor closes the list
    private readonly HashSet<TextBox> _skillWatched = new();

    // The app's own commands ("/" only) rather than skills: /compact runs in the engine, the others in the launcher
    // (RunLocalCommand). Args: the words completed after "/name ".
    private static readonly (string Name, string Help, (string Name, string Help)[] Args)[] Commands =
    {
        ("clear", "Start this conversation over with no history: same name, project and folders", []),
        ("compact", "Summarize the conversation now (add what to keep: /compact keep the API decisions)", []),
        ("image", "<prompt>: paint it now with the chat's image model and size, without asking the chat model", []),
        ("ponytail", "Ponytail for every model: the smallest change that works (off, lite, full, ultra)",
            [("off", "Turn Ponytail off"), ("lite", "Build what was asked; name the smaller option"),
             ("full", "Shortest complete change (the default)"), ("ultra", "Also push back on what the request does not need")]),
    };

    // A message that is one of those commands (as the engine reads it: "/name", then anything after a space).
    private static bool IsCommand(string text) => Commands.Any(c => Regex.IsMatch(text, $@"\A\s*/{c.Name}(\s|\z)", RegexOptions.IgnoreCase));

    // The commands the launcher answers itself, before anything is sent or queued; true when the box held one.
    // /clear: a new conversation where this one is (its folder and sidebar project), as the "+" buttons start one.
    // /ponytail [off|lite|full|ultra]: the global level (Settings > Ponytail); no word means full.
    // /image <prompt>: ImageCommand.
    // remote (RemoteSend: the phone or another PC): never a dialog at the PC. What the PC shows as a toast is also the send's
    // notice (_remoteNotice), and a refusal is the send's 409 (_remoteRefused).
    private bool RunLocalCommand(Conversation c, bool remote = false)
    {
        void Tell(string text)
        {
            if (remote)
                _remoteNotice = text;
            Toast(text);
        }
        void Refuse(string text)
        {
            if (remote)
                _remoteRefused = text;
            else
                Toast(text, "#F7C873");
        }
        if (Regex.Match(c.Input.Text, @"\A\s*/image(?:\s+(.*))?\z", RegexOptions.IgnoreCase | RegexOptions.Singleline) is { Success: true } image)
        {
            ImageCommand(c, image.Groups[1].Value.Trim(), Refuse);
            return true;
        }
        var m = Regex.Match(c.Input.Text, @"\A\s*/(clear|ponytail)(?:\s+(\w*))?\s*\z", RegexOptions.IgnoreCase);
        if (!m.Success)
            return false;
        var arg = m.Groups[2].Value.ToLowerInvariant();
        if (m.Groups[1].Value.Equals("ponytail", StringComparison.OrdinalIgnoreCase))
        {
            if (arg is not ("" or "off" or "lite" or "full" or "ultra"))
            {
                Refuse("Use /ponytail off, lite, full or ultra");
                return true;
            }
            c.Input.Clear();
            Tell(SetPonytail(arg is "off" ? "" : arg is "" ? "full" : arg));
            return true;
        }
        if (arg.Length > 0)
            return false; // "/clear something" is a message
        c.Input.Clear();
        // The conversation is replaced in place: the old one is deleted and a fresh one (a new id, so Pi's session starts over
        // too) takes its name, sidebar project and folders, with no messages, summary or context.
        static string? KeptTitle(ConversationStore.Conversation old, int shown) =>
            old.Title ?? (old.Messages.Count > 0 || shown > 0 ? ConversationStore.TitleOf(old) : null); // untitled and empty: the next message names it
        if (!c.IsCode)
        {
            var old = _chatConv;
            var group = old is { } saved ? _store.GroupOf(saved.Id) : _newChatGroup;
            var streaming = ChatTurnShown;
            var title = old is null ? null : KeptTitle(old, _chat.History.Count);
            if (streaming)
                ParkChatTurn(); // a reply still streaming finishes into its own chat, which stays
            ClearChatConversation();
            _newChatGroup = group;
            if (old is not null && !streaming)
            {
                StoreDo(() => _store.Delete(old.Id));
                StoreDo(() => _chatConv = NewStoredChat());
                if (_chatConv is { } fresh)
                {
                    (fresh.Title, fresh.Worker) = (title, old.Worker);
                    StoreDo(() => _store.Save(fresh));
                }
                RefreshSidebarList();
            }
        }
        else if (_codeConv is { } open && !CodeWorking && !(_chatBusy && _turn.IsCode))
        {
            var (title, group, folders) = (KeptTitle(open, _code.History.Count), _store.GroupOf(open.Id), CodeExtraFolders.ToList());
            CloseCodeConversation();
            StoreDo(() => _store.Delete(open.Id));
            if (EnsureCodeConversation(SelectedProjectPath()) && _codeConv is { } fresh)
            {
                fresh.Title = title;
                if (group is not null)
                    StoreDo(() => _store.MoveToGroup(fresh.Id, group));
                CodeExtraFolders.AddRange(folders);
                RefreshCodeFolders();
                SaveCodeConversation();
            }
            RefreshChatTarget();
        }
        else if (remote && WorkerEditsUnsaved) // a new conversation would ask at the PC to discard them
            Refuse("The PC has unsaved worker changes: save or discard them there, then /clear again");
        else if (_codeConv is { } busy) // a run or reply is using it: a new conversation beside it, as before
            NewCodeConversation(busy.Folder, _store.GroupOf(busy.Id));
        else
            ClearConversation(_code);
        return true;
    }

    // /image <prompt>: painted now with the chat's image model and size (AppSettings.ChatImage, Image Gen on or off), the chat model
    // not asked. A turn of its own: the user's line, then a reply with the picture whose saved text is the ChatResult line (shown as
    // its caption), so later turns know the picture. Refused, as other commands run at once, while a reply or a run uses the GPU.
    // Painted on this PC with Keep both off: the chat model is unloaded first, as a turn's end does with Keep loaded off.
    private void ImageCommand(Conversation c, string prompt, Action<string> refuse)
    {
        if (prompt.Length == 0)
            refuse("Use /image <prompt>");
        else if (ImageGen.ChatModel(_settings.ChatImage) is null)
            refuse("Choose an image model in the Image Gen menu first");
        else if (_chatBusy || _process is not null || _loadingRole is not null)
            refuse("A reply or run is using the GPU: try /image when it finishes");
        else if (ImageBusy)
            refuse("The image generator is busy");
        else if (!c.IsCode || EnsureCodeConversation(SelectedProjectPath()))
            Forget(ImageTurn(c, c.Input.Text.Trim(), prompt));
    }

    // RemoteSend's answer for a remote command (RunLocalCommand): its 200's notice (_remoteNotice) or its 409 (_remoteRefused).
    // Neither goes into the conversation: as at the PC, a command's answer is never history.
    private string? _remoteNotice, _remoteRefused;

    private async Task ImageTurn(Conversation c, string text, string prompt)
    {
        c.Input.Clear();
        _turnImages = [];
        StartTurn(c, text, (c.IsCode ? CodeTarget() : ChatTarget())?.Role ?? "", queued: true); // queued: the composer's attachments stay there
        SetChatStatus("Making a picture…");
        if (!_settings.ImageKeepBoth && _settings.ChatImage is { SharedModel: "", RemoteModel: "" })
            StopLocalServer();
        string result;
        var cancelled = false; // the composer's stop or the Images page's Cancel
        try { (result, _, cancelled) = await PaintForChatAsync(prompt, null, null, null); }
        catch (Exception x) // the turn must end whatever broke
        {
            Log($"Image Gen failed: {x.Message}");
            result = "ERROR: " + x.Message;
        }
        var error = result.StartsWith("ERROR: ", StringComparison.Ordinal) ? result[7..] : null;
        if (error is null && _reply is { } reply)
        {
            SetChatFinal(result);
            ShowPendingShot(reply);
        }
        FinishChatTurn(cancelled ? -1 : 0, cancelled, cancelled ? null : error);
        AfterTurn(_turnCompleted);
    }

    // Settings > Ponytail shows the saved level; a click there saves it as /ponytail does.
    private void RefreshPonytailSetting()
    {
        _ponytailShowing = true;
        foreach (var radio in PonytailLevels.Children.OfType<RadioButton>())
            radio.IsChecked = (string)radio.Tag == _settings.Ponytail;
        _ponytailShowing = false;
    }

    private bool _ponytailShowing;

    private void Ponytail_Checked(object sender, RoutedEventArgs e)
    {
        if (!_ponytailShowing && sender is RadioButton { Tag: string level } && level != _settings.Ponytail)
            Toast(SetPonytail(level));
    }

    // Saves the level; what to tell the user.
    private string SetPonytail(string level)
    {
        _settings.Ponytail = level;
        _settings.Save();
        RefreshPonytailSetting();
        return level.Length == 0 ? "Ponytail off" : $"Ponytail {level}: on from the next message";
    }

    // The matching commands and skills for the word at the caret, with what each does and which section it is in ("command",
    // "skill", or "" for a command's argument); empty when it is not a "/name" or "$name" in progress. Show Favorites
    // (AppSettings.SlashFavoritesOnly) keeps only starred skills; hidden: how many matching skills it left out.
    private List<(string Name, string Help, string Section)> SkillMatches(string text, int caret) => SkillMatches(text, caret, out _);

    // remote: the primary's list (RemoteCommands) in place of this PC's commands and skills.
    private List<(string Name, string Help, string Section)> SkillMatches(string text, int caret, out int hidden, JsonObject? remote = null)
    {
        hidden = 0;
        if (CompletionToken(text, caret, ArgCommands(remote)) is not var (start, _, head, typed))
            return [];
        bool Fits(string n) => n.StartsWith(typed, StringComparison.OrdinalIgnoreCase) && !n.Equals(typed, StringComparison.OrdinalIgnoreCase);
        if (remote is not null)
        {
            static (string Name, string Help) Item(JsonObject o) => (o["name"]?.ToString() ?? "", o["help"]?.ToString() ?? "");
            var cmds = Items(remote["commands"]);
            if (head.Length > 1)
                return Items(cmds.FirstOrDefault(c => head.Equals($"/{c["name"]} ", StringComparison.OrdinalIgnoreCase))?["args"])
                    .Select(Item).Where(a => Fits(a.Name)).Select(a => (a.Name, a.Help, "")).ToList();
            var theirs = head == "/" && start == 0 ? cmds.Select(Item).Where(c => Fits(c.Name)).Select(c => (c.Name, c.Help, "command")).ToList() : [];
            return [.. theirs, .. Items(remote["skills"]).Select(Item).Where(s => Fits(s.Name)).OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(s => (s.Name, s.Help, "skill"))];
        }
        if (head.Length > 1) // a command's argument; the level on now is marked
            return Commands.First(c => head == $"/{c.Name} ").Args.Where(a => Fits(a.Name))
                .Select(a => (a.Name, a.Help + (a.Name == (_settings.Ponytail is "" ? "off" : _settings.Ponytail) && head == "/ponytail " ? " (on now)" : ""), "")).ToList();
        var commands = head == "/" && start == 0 ? Commands.Where(c => Fits(c.Name)).Select(c => (c.Name, c.Help, "command")).ToList() : [];
        var skills = AllSkills().DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Where(s => Fits(s.Name))
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase).Select(s => (s.Name, s.Description, "skill")).ToList();
        if (_settings.SlashFavoritesOnly)
        {
            var all = skills.Count;
            skills = skills.Where(s => IsFavoriteSkill(s.Name)).ToList();
            hidden = all - skills.Count;
        }
        return [.. commands, .. skills];
    }

    // What completion replaces, for the caret at `caret`: text[Start..End] is the head ("/", "$" or "/command ") and the
    // whole word under the caret, Typed the part of it before the caret; null when the caret is not in or just after a
    // "/name" or "$name" that starts the text or follows whitespace, or a "/command arg" that starts the text.
    // argCommands: the commands that take args (null: this PC's).
    internal static (int Start, int End, string Head, string Typed)? CompletionToken(string text, int caret, IEnumerable<string>? argCommands = null)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        var end = caret + Regex.Match(text[caret..], @"\A[\w.-]*").Length;
        if (SkillToken.Match(text[..caret]) is { Success: true } m)
            return (m.Index, end, m.Groups[1].Value, m.Groups[2].Value);
        if (ArgToken.Match(text[..caret]) is { Success: true } a &&
            (argCommands ?? Commands.Where(c => c.Args.Length > 0).Select(c => c.Name)).Contains(a.Groups[1].Value, StringComparer.OrdinalIgnoreCase))
            return (0, caret + Regex.Match(text[caret..], @"\A\w*").Length, $"/{a.Groups[1].Value.ToLowerInvariant()} ", a.Groups[2].Value);
        return null;
    }

    // The text with the word at the caret completed to `name` and one space after it (an existing one is kept), the rest
    // untouched, and the caret after that space; null when there is nothing to complete.
    internal static (string Text, int Caret)? CompleteToken(string text, int caret, string name, IEnumerable<string>? argCommands = null)
    {
        if (CompletionToken(text, caret, argCommands) is not var (start, end, head, _))
            return null;
        var rest = text[end..];
        var done = text[..start] + head + name + " ";
        return (done + (rest.StartsWith(' ') ? rest[1..] : rest), done.Length);
    }

    // --self-test: the word at the caret is found at the start, after a space or a new line, never inside a path or URL,
    // and completing it keeps the text around it.
    internal static void SkillCompleteSelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("Skill completion self-test failed: " + what);
        }
        // "|" marks the caret.
        static (int Start, int End, string Head, string Typed)? At(string marked) => CompletionToken(marked.Replace("|", ""), marked.IndexOf('|'));
        Check(At("/sta|") == (0, 4, "/", "sta"), "at the start");
        Check(At("fix this /sta|") == (9, 13, "/", "sta"), "after text and a space");
        Check(At("first line\n/sta|") == (11, 15, "/", "sta"), "after a new line");
        Check(At("run /st|art-pro now") == (4, 14, "/", "st"), "caret inside the word");
        Check(At("$ini|") == (0, 4, "$", "ini"), "$ prefix");
        Check(At("src/app|") is null && At("src/|") is null, "inside a path");
        Check(At("see https://a/b|") is null && At("https://a/|") is null, "inside a URL");
        Check(At("a /b|") == (2, 4, "/", "b"), "'a /b'");
        Check(At("please /|") == (7, 8, "/", "") && At("/|") == (0, 1, "/", ""), "a lone / at the end");
        Check(At("run /start-project |") is null && At("/start-project |now") is null, "after a completed word");
        Check(At("run /sta| x") == (4, 8, "/", "sta"), "text after the word");
        Check(At("|/sta") is null, "caret before the slash");
        Check(At("/ponytail u|") == (0, 11, "/ponytail ", "u") && At("x /ponytail u|") is null, "a command's argument at the start only");
        Check(CompleteToken("please run /sta", 15, "start-project") == ("please run /start-project ", 26), "completes at the end");
        Check(CompleteToken("run /sta now", 8, "start-project") == ("run /start-project now", 19), "keeps the text after, no second space");
        Check(CompleteToken("run /st,x", 7, "start-project") == ("run /start-project ,x", 19), "adds a space before other text");
        Check(CompleteToken("run /st|art", 7, "start-project") == ("run /start-project |art", 19), "only up to the word's end");
        Check(CompleteToken("a\n/sta\nb", 6, "start-project") == ("a\n/start-project \nb", 17), "second line");
        Check(CompleteToken("run /st", 6, "start-project") == ("run /start-project ", 19), "caret mid-word replaces the whole word");
        Check(CompleteToken("/ponytail u", 11, "ultra") == ("/ponytail ultra ", 16), "a command's argument");
        Check(CompleteToken("src/app", 7, "x") is null, "nothing to complete");
    }

    private static IEnumerable<JsonObject> Items(JsonNode? items) => (items as JsonArray)?.OfType<JsonObject>() ?? [];

    // The primary's commands that take args, for a remote list; null: this PC's.
    private static IEnumerable<string>? ArgCommands(JsonObject? remote) =>
        remote is null ? null : Items(remote["commands"]).Where(c => Items(c["args"]).Any()).Select(c => c["name"]?.ToString() ?? "");

    // The Chat view's "/" list while a remote chat is open: the primary's /api/commands, fetched once per open chat and again
    // while it is empty (as the phone); empty until it lands or when the fetch fails, never this PC's. Null: this PC's own list.
    private JsonObject? RemoteCommands(TextBox input)
    {
        if (!InRemote || _remote is not { } r || input != ChatInput && !(input == CodeInput && r.Code)) // the Code view too, in a remote code chat
            return null;
        if (!r.CommandsFetching && !Items(r.Commands?["commands"]).Any() && !Items(r.Commands?["skills"]).Any())
            _ = FetchRemoteCommands(r);
        return r.Commands ?? new JsonObject();
    }

    private async Task FetchRemoteCommands(RemoteChat r)
    {
        r.CommandsFetching = true;
        try
        {
            r.Commands = await r.Client.CommandsAsync();
        }
        catch (Exception) // the primary unreachable or a bad answer: no list, fetched again on the next "/"
        {
            return;
        }
        finally
        {
            r.CommandsFetching = false;
        }
        if (_remote == r && (ChatInput.IsKeyboardFocusWithin || _skillCompletionTest is not null))
            RefreshSkillCompletion(ChatInput); // a "/" typed while it was fetching lists it now
    }

    private void RefreshSkillCompletion(TextBox input)
    {
        if (_skillWriting)
            return;
        _skillCycled = false;
        if (_skillWatched.Add(input))
        {
            input.LostKeyboardFocus += (_, _) => { if (_skillInput == input) CloseSkillCompletion(); };
            // Moving the caret refilters or closes an open list; only typing opens one (so arrowing through lines does not).
            input.SelectionChanged += (_, _) => { if (_skillInput == input) RefreshSkillCompletion(input); };
        }
        var names = SkillMatches(input.Text, input.CaretIndex, out var hidden, RemoteCommands(input));
        // Show Favorites hiding every match still opens the list: its switch is there to turn off
        if (names.Count == 0 && hidden == 0 || !input.IsKeyboardFocusWithin && _skillCompletionTest is null)
        {
            CloseSkillCompletion();
            return;
        }
        if (_skillPopup is null)
        {
            _skillRows = new StackPanel { Margin = new Thickness(4) };
            // a long list (many skills) scrolls, the highlighted row kept in view (HighlightSkill)
            _skillScroll = new ScrollViewer { Content = _skillRows, MaxHeight = 440, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
            // under the rows: Show Favorites at the left (only starred skills), and a muted line saying the box filters them
            var hint = new TextBlock { Text = "Type to search commands", FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(hint, Dock.Right);
            _skillFavorites = new ToggleButton { Style = (Style)FindResource("ChipToggle"), Focusable = false, IsChecked = _settings.SlashFavoritesOnly,
                ToolTip = "Only the skills starred on the Skills page (commands always show)", HorizontalAlignment = HorizontalAlignment.Left,
                Content = new StackPanel { Orientation = Orientation.Horizontal, Children = {
                    new TextBlock { Text = "\uE735", Style = (Style)FindResource("RailGlyph"), FontSize = 11, Margin = new Thickness(0, 0, 5, 0) }, new TextBlock { Text = "Show Favorites" } } } };
            System.Windows.Automation.AutomationProperties.SetName(_skillFavorites, "Show Favorites");
            _skillFavorites.Click += (_, _) =>
            {
                _settings.SlashFavoritesOnly = _skillFavorites.IsChecked == true;
                _settings.Save();
                if (_skillInput is { } box)
                    RefreshSkillCompletion(box);
            };
            var footer = new DockPanel { Margin = new Thickness(10, 2, 14, 8), Children = { hint, _skillFavorites } };
            var card = new Border { Child = new DockPanel { Children = { WithDock(footer, Dock.Bottom), _skillScroll } }, BorderThickness = new Thickness(1), MinWidth = 260, CornerRadius = new CornerRadius(14) };
            card.SetResourceReference(Border.BackgroundProperty, "Card");
            card.SetResourceReference(Border.BorderBrushProperty, "Border");
            _skillPopup = new Popup { Child = card, Placement = PlacementMode.Top, VerticalOffset = -6, AllowsTransparency = true, StaysOpen = true };
        }
        _skillRows!.Children.Clear();
        _skillFavorites!.IsChecked = _settings.SlashFavoritesOnly;
        // with both kinds listed, a heading over each: the app's commands, then the skills
        var sections = names.Select(n => n.Section).Where(s => s.Length > 0).Distinct().Count() > 1 || hidden > 0 && names.Any(n => n.Section == "command");
        string? section = null;
        void Heading(string text)
        {
            var head = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, _skillRows.Children.Count == 0 ? 4 : 10, 12, 3) };
            head.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _skillRows.Children.Add(head);
        }
        foreach (var (name, help, kind) in names)
        {
            if (sections && kind != section)
            {
                section = kind;
                Heading(kind == "command" ? "COMMANDS" : _settings.SlashFavoritesOnly ? "FAVORITE SKILLS" : "SKILLS");
            }
            var text = new TextBlock { FontSize = 13, MaxWidth = 520, TextTrimming = TextTrimming.CharacterEllipsis };
            text.Inlines.Add(new Run(name) { FontWeight = FontWeights.SemiBold }); // the whole command in bold, its hint dim
            if (help.Length > 0)
            {
                var hint = new Run("   " + help) { FontSize = 12 };
                hint.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                text.Inlines.Add(hint);
            }
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            var row = new Border { Child = text, Padding = new Thickness(12, 6, 12, 6), Tag = name, Cursor = Cursors.Hand, CornerRadius = new CornerRadius(9) };
            row.MouseLeftButtonUp += (_, e) => { e.Handled = true; CompleteSkill(input, name); };
            row.MouseEnter += (_, _) => HighlightSkill(SkillRowList().IndexOf(row));
            _skillRows.Children.Add(row);
        }
        if (hidden > 0 && !names.Any(n => n.Section == "skill")) // Show Favorites left out every matching skill
        {
            if (sections)
                Heading("FAVORITE SKILLS");
            var none = new TextBlock { Text = _settings.FavoriteSkills.Count == 0 ? "No favourites yet: star skills on the Skills page" : $"No favourite matches ({hidden} other skill{(hidden == 1 ? "" : "s")})",
                FontSize = 12, Margin = new Thickness(12, 4, 12, 6) };
            none.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _skillRows.Children.Add(none);
        }
        _skillInput = input;
        _skillPopup.PlacementTarget = input;
        _skillPopup.IsOpen = true;
        HighlightSkill(0);
    }

    // The rows one can pick (the headings and Show Favorites' empty line are not).
    private List<Border> SkillRowList() => _skillRows?.Children.OfType<Border>().ToList() ?? [];

    private static FrameworkElement WithDock(FrameworkElement e, Dock dock)
    {
        DockPanel.SetDock(e, dock);
        return e;
    }

    private void HighlightSkill(int index)
    {
        var rows = SkillRowList();
        if (rows.Count == 0)
            return;
        _skillIndex = (index % rows.Count + rows.Count) % rows.Count; // wraps
        for (var i = 0; i < rows.Count; i++)
        {
            if (i == _skillIndex)
            {
                rows[i].SetResourceReference(Border.BackgroundProperty, "Hover");
                rows[i].BringIntoView();
            }
            else
                rows[i].Background = null;
        }
    }

    private void CompleteSkill(TextBox input, string name)
    {
        CloseSkillCompletion();
        if (CompleteToken(input.Text, input.CaretIndex, name, ArgCommands(RemoteCommands(input))) is not var (text, caret))
            return;
        input.Text = text;
        input.CaretIndex = caret;
        RefreshSkillCompletion(input); // "/ponytail " lists its words next
        input.Focus();
    }

    private void CloseSkillCompletion()
    {
        if (_skillPopup is not null)
            _skillPopup.IsOpen = false;
        _skillInput = null;
    }

    // The message box's keys while the list is open; true when handled.
    private bool SkillCompletionKey(TextBox input, Key key)
    {
        if (_skillPopup is not { IsOpen: true } || _skillInput != input || _skillRows is null)
            return false;
        switch (key)
        {
            case Key.Down:
                HighlightSkill(_skillIndex + 1);
                return true;
            case Key.Up:
                HighlightSkill(_skillIndex - 1);
                return true;
            case Key.Tab: // cycles: the highlighted row is written into the box ("/name"), the list stays; Shift+Tab goes back
                if (SkillRowList() is not { Count: > 0 } list)
                    return false;
                var back = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                if (_skillCycled || back)
                    HighlightSkill(_skillIndex + (back ? -1 : 1));
                _skillCycled = true;
                if (CompletionToken(input.Text, input.CaretIndex, ArgCommands(RemoteCommands(input))) is var (start, end, head, _))
                {
                    var name = (string)list[_skillIndex].Tag;
                    _skillWriting = true;
                    try
                    {
                        input.Text = input.Text[..start] + head + name + input.Text[end..];
                        input.CaretIndex = start + head.Length + name.Length;
                    }
                    finally { _skillWriting = false; }
                }
                return true;
            case Key.Enter when (Keyboard.Modifiers & ModifierKeys.Shift) == 0:
                if (SkillRowList() is not { Count: > 0 } rows)
                    return false; // nothing to pick (Show Favorites hid every match): the key does its usual thing
                CompleteSkill(input, (string)rows[Math.Min(_skillIndex, rows.Count - 1)].Tag);
                return true;
            case Key.Escape:
                CloseSkillCompletion();
                return true;
            default:
                return false;
        }
    }

    // A skill the message names as "/name" or "$name" (word-bounded, any case).
    private static bool InvokesSkill(string? message, string name) =>
        message is { Length: > 0 } && Regex.IsMatch(message, $@"(?<![\w-])[/$]{Regex.Escape(name)}(?![\w-])", RegexOptions.IgnoreCase);

    // The user's messages so far and the new one (null: none), as CurrentExtras' `message`: a skill one of them invoked stays with the
    // conversation, so "continue" after "/skill do this" can still load it (a skill switched off is otherwise sent only with the message
    // that names it).
    private static string SaidSoFar(IEnumerable<LauncherLogic.ChatMessage> history, string? text) =>
        string.Join("\n", history.Where(m => m.Role == "user").Select(m => m.Content).Append(text ?? ""));

    internal static void SaidSoFarSelfTest()
    {
        LauncherLogic.ChatMessage[] chat = [new("user", "/tcs-add-activeband add these"), new("assistant", "Log in first.")];
        if (!InvokesSkill(SaidSoFar(chat, "Logged in, go ahead"), "tcs-add-activeband") || !InvokesSkill(SaidSoFar(chat, null), "tcs-add-activeband")
            || InvokesSkill(SaidSoFar([new("user", "add these"), new("assistant", "/tcs-add-activeband")], "go"), "tcs-add-activeband"))
            throw new InvalidOperationException("A skill invoked earlier in a conversation is not kept for its later messages (only the user's).");
    }

    private Func<bool>? _skillCompletionTest; // --ui-smoke: lets the list open without keyboard focus

    // --ui-smoke: typing "/st" lists start-project (bundled); Down/Up wrap, Enter completes to "/start-project ", Tab cycles, an exact
    // name or a second word closes the list, Escape closes it; a message naming a skill sends it. Mid-message too: "please
    // run /sta" lists it and Enter completes that word alone without sending; a second line works, a URL or path does not
    // list, a space or moving the caret off the word closes.
    private bool SkillCompletionSmoke(Action<string, FrameworkElement?> snap)
    {
        static bool Fail(string what) { Console.Error.WriteLine($"ui-smoke: skill completion: {what}"); return false; }
        var (text, test) = (CodeInput.Text, _skillCompletionTest);
        _skillCompletionTest = () => true;
        // As typing does: the caret is after the new character when the text changes.
        void Type(string before, string after = "")
        {
            CodeInput.Text = before + after;
            CodeInput.CaretIndex = before.Length;
            RefreshSkillCompletion(CodeInput);
        }
        void Press(Key key) => CodeInput.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(this)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        bool Lists(string name) => _skillPopup is { IsOpen: true } && _skillRows!.Children.OfType<Border>().Any(b => (string)b.Tag == name);
        try
        {
            // "/" alone: COMMANDS over the app's commands, then SKILLS; Show Favorites keeps only starred skills, and with none
            // matching it still opens (its switch is there) with a line saying so
            var (favorites, favoritesOnly) = (_settings.FavoriteSkills.ToList(), _settings.SlashFavoritesOnly);
            try
            {
                _settings.SlashFavoritesOnly = false;
                Type("/");
                var heads = _skillRows!.Children.OfType<TextBlock>().Select(h => h.Text).ToList();
                if (heads is not ["COMMANDS", "SKILLS"] || _skillRows.Children[0] is not TextBlock || SkillRowList() is not [{ Tag: "clear" }, ..] || !Lists("start-project"))
                    return Fail($"'/' sections: [{string.Join(",", heads)}], first row {SkillRowList().FirstOrDefault()?.Tag}");
                (_settings.FavoriteSkills, _settings.SlashFavoritesOnly) = (["Start-Project"], true);
                Type("/");
                var skills = SkillRowList().Select(r => (string)r.Tag).Where(n => Commands.All(c => c.Name != n)).ToList();
                if (skills is not ["start-project"] || !Lists("compact") || _skillFavorites!.IsChecked != true)
                    return Fail($"Show Favorites listed [{string.Join(",", skills)}]");
                Type("$init");
                if (_skillPopup is not { IsOpen: true } || SkillRowList().Count != 0 || SkillCompletionKey(CodeInput, Key.Tab))
                    return Fail("Show Favorites hiding every match: the list did not stay open, or Tab was taken");
            }
            finally { (_settings.FavoriteSkills, _settings.SlashFavoritesOnly) = (favorites, favoritesOnly); }
            Type("/st");
            if (!Lists("start-project"))
                return Fail("'/st' does not list start-project");
            var count = SkillRowList().Count;
            SkillCompletionKey(CodeInput, Key.Up);
            if (_skillIndex != count - 1)
                return Fail("Up does not wrap to the last");
            SkillCompletionKey(CodeInput, Key.Down);
            var index = _skillRows.Children.OfType<Border>().ToList().FindIndex(b => (string)b.Tag == "start-project");
            HighlightSkill(index);
            if (!SkillCompletionKey(CodeInput, Key.Enter) || CodeInput.Text != "/start-project " || _skillPopup!.IsOpen)
                return Fail($"Enter completed to '{CodeInput.Text}'");
            // Tab cycles: each press writes the next row into the box and the list stays (same rows); Enter then completes it
            Type("/");
            var all = SkillRowList().Select(r => (string)r.Tag).ToList();
            if (!SkillCompletionKey(CodeInput, Key.Tab) || CodeInput.Text != "/" + all[0] || !_skillPopup.IsOpen ||
                !SkillCompletionKey(CodeInput, Key.Tab) || CodeInput.Text != "/" + all[1] || SkillRowList().Count != all.Count ||
                !SkillCompletionKey(CodeInput, Key.Enter) || CodeInput.Text != "/" + all[1] + " " || _skillPopup.IsOpen)
                return Fail($"Tab cycling over [{string.Join(",", all.Take(2))}] gave '{CodeInput.Text}', open {_skillPopup.IsOpen}");
            Type("/start-project");
            if (_skillPopup.IsOpen)
                return Fail("an exact name still lists");
            Type("$init");
            if (!_skillPopup.IsOpen || !SkillCompletionKey(CodeInput, Key.Escape) || _skillPopup.IsOpen)
                return Fail("Escape does not close");
            Type("/comp");
            if (!_skillPopup.IsOpen || !SkillCompletionKey(CodeInput, Key.Enter) || CodeInput.Text != "/compact ")
                return Fail($"'/comp' completed to '{CodeInput.Text}'");
            Type("/pony");
            if (!SkillCompletionKey(CodeInput, Key.Enter) || CodeInput.Text != "/ponytail " || !_skillPopup.IsOpen || SkillRowList().Count != 4)
                return Fail($"'/pony' completed to '{CodeInput.Text}' without listing its 4 levels");
            Type("/ponytail u");
            if (!SkillCompletionKey(CodeInput, Key.Enter) || CodeInput.Text != "/ponytail ultra " || _skillPopup.IsOpen)
                return Fail($"'/ponytail u' completed to '{CodeInput.Text}'");
            Type("/clear ");
            if (_skillPopup.IsOpen)
                return Fail("/clear lists words");
            Type("$comp");
            if (_skillPopup.IsOpen)
                return Fail("commands listed after $");
            Type("please /comp");
            if (_skillPopup.IsOpen)
                return Fail("commands listed mid-message, where they are not commands");

            // Mid-message: Down never moves the caret, Enter completes the word and does not send (sending empties the box).
            Type("please run /sta");
            if (!Lists("start-project"))
                return Fail("'please run /sta' does not list start-project");
            snap("37-skill-completion", (FrameworkElement)_skillPopup.Child);
            Press(Key.Down);
            if (CodeInput.CaretIndex != 15 || !_skillPopup.IsOpen)
                return Fail("Down moved the caret");
            HighlightSkill(_skillRows.Children.OfType<Border>().ToList().FindIndex(b => (string)b.Tag == "start-project"));
            Press(Key.Enter);
            if (CodeInput.Text != "please run /start-project " || CodeInput.CaretIndex != CodeInput.Text.Length || _skillPopup.IsOpen)
                return Fail($"Enter mid-message gave '{CodeInput.Text}' (caret {CodeInput.CaretIndex})");
            if (SkillCompletionKey(CodeInput, Key.Enter))
                return Fail("Enter is still taken after completing, so the message cannot be sent");
            Type("run /sta", " on this repo");
            if (!Lists("start-project"))
                return Fail("a word with text after it does not list");
            HighlightSkill(_skillRows.Children.OfType<Border>().ToList().FindIndex(b => (string)b.Tag == "start-project"));
            Press(Key.Enter);
            if (CodeInput.Text != "run /start-project on this repo" || CodeInput.CaretIndex != 19)
                return Fail($"the text after the word became '{CodeInput.Text}' (caret {CodeInput.CaretIndex})");
            Type("fix this /sta", " now");
            Press(Key.Escape);
            if (_skillPopup.IsOpen || CodeInput.Text != "fix this /sta now")
                return Fail("Escape mid-message changed the text or left the list");
            Type("first line\n/sta");
            if (!Lists("start-project"))
                return Fail("a second line's word does not list");
            HighlightSkill(_skillRows.Children.OfType<Border>().ToList().FindIndex(b => (string)b.Tag == "start-project"));
            Press(Key.Enter);
            if (CodeInput.Text != "first line\n/start-project ")
                return Fail($"the second line completed to '{CodeInput.Text}'");
            foreach (var path in new[] { "see https://example.com/sta", "src/sta", "a/sta" })
            {
                Type(path);
                if (_skillPopup.IsOpen)
                    return Fail($"'{path}' lists");
            }
            Type("run /sta now");
            CodeInput.CaretIndex = 2;
            if (_skillPopup.IsOpen)
                return Fail("moving the caret off the word leaves the list");
            Type("run /sta ");
            if (_skillPopup.IsOpen)
                return Fail("a space leaves the list");
            if (!InvokesSkill("please /start-project now", "start-project") || InvokesSkill("restart-project", "start-project") ||
                !CurrentExtras(message: "$init-projMD").Skills.Any(s => s.EndsWith("init-projMD", StringComparison.OrdinalIgnoreCase)) ||
                !CurrentExtras(message: "please run /start-project now").Skills.Any(s => s.EndsWith("start-project", StringComparison.OrdinalIgnoreCase)))
                return Fail("a named skill is not sent");
            return true;
        }
        finally
        {
            CodeInput.Text = text;
            CloseSkillCompletion();
            _skillCompletionTest = test;
        }
    }

    // --ui-smoke: /ponytail sets the level (Settings > Ponytail and the engine's environment follow), a wrong word keeps the
    // box, /clear empties the chat, "/clear something" and mid-message commands are messages.
    private bool LocalCommandSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine($"ui-smoke: local commands: {what}"); return false; }
        var (level, text) = (_settings.Ponytail, ChatInput.Text);
        string? Env()
        {
            var info = new System.Diagnostics.ProcessStartInfo();
            info.Environment["AGENT_ORCHESTRATOR_PONYTAIL"] = "stale";
            ApplyRuntime(info);
            return info.Environment.TryGetValue("AGENT_ORCHESTRATOR_PONYTAIL", out var v) ? v : null;
        }
        bool Checked(string tag) => PonytailLevels.Children.OfType<RadioButton>().Single(r => (string)r.Tag == tag).IsChecked == true;
        try
        {
            ChatInput.Text = "/ponytail ultra ";
            if (!RunLocalCommand(_chat) || _settings.Ponytail != "ultra" || ChatInput.Text.Length > 0 || !Checked("ultra") || Env() != "ultra")
                return Fail($"/ponytail ultra gave '{_settings.Ponytail}', env '{Env()}'");
            ChatInput.Text = "/PONYTAIL";
            if (!RunLocalCommand(_chat) || _settings.Ponytail != "full")
                return Fail("/ponytail alone is not full");
            ChatInput.Text = "/ponytail loud";
            if (!RunLocalCommand(_chat) || _settings.Ponytail != "full" || ChatInput.Text != "/ponytail loud")
                return Fail("a wrong level changed something");
            PonytailLevels.Children.OfType<RadioButton>().Single(r => (string)r.Tag == "lite").IsChecked = true;
            if (_settings.Ponytail != "lite")
                return Fail("Settings > Ponytail does not save");
            ChatInput.Text = "/ponytail off";
            if (!RunLocalCommand(_chat) || _settings.Ponytail != "" || !Checked("") || Env() is not null)
                return Fail($"/ponytail off left '{_settings.Ponytail}', env '{Env()}'");
            foreach (var message in new[] { "/clear the cache", "please /clear", "/ponytailx" })
            {
                ChatInput.Text = message;
                if (RunLocalCommand(_chat))
                    return Fail($"'{message}' was taken as a command");
            }
            _chat.History.Add(new LauncherLogic.ChatMessage("user", "x"));
            ChatInput.Text = "/clear";
            if (!RunLocalCommand(_chat) || _chat.History.Count != 0 || ChatInput.Text.Length > 0 || _chatConv is not null)
                return Fail("/clear left the chat");
            var (chosen, shown) = (_settings.ChatImage, _chat.Panel.Children.Count);
            try
            {
                ChatInput.Text = "/image  ";
                if (!RunLocalCommand(_chat) || _chatBusy || _chat.History.Count != 0 || _chat.Panel.Children.Count != shown || ChatInput.Text != "/image  ")
                    return Fail("/image with no prompt was not refused");
                _settings.ChatImage = new() { RecipeId = "nope" }; // no model
                ChatInput.Text = "/IMAGE a cat";
                if (!RunLocalCommand(_chat) || _chatBusy || ImageBusy || _chat.History.Count != 0 || _chat.Panel.Children.Count != shown || ChatInput.Text != "/IMAGE a cat")
                    return Fail("/image with no image model started something");
                if (!IsCommand("/image a cat") || SkillMatches("/ima", 4) is not [("image", _, _), ..])
                    return Fail("/image is not in the command list");
            }
            finally
            {
                _settings.ChatImage = chosen;
            }
            return true;
        }
        finally
        {
            ChatInput.Text = text;
            _settings.Ponytail = level;
            _settings.Save();
            RefreshPonytailSetting();
        }
    }
}
