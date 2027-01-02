using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace AgentOrchestrator;

// Code view: a conversation with the lead (the Planner, the primary agent; it may delegate to the other workers) about a folder (`orchestrator.py --code`), whose tool calls read and edit
// its files; a project run's output lands in the same conversation. Turns share the Chat plumbing (RunTurn); one turn of either kind at a time.
public partial class MainWindow
{
    private readonly List<LauncherLogic.CodeFolder> CodeExtraFolders = new(); // folders beyond the project the worker may use
    private Action? _startProjectHook; // --run-smoke: stands in for StartCodeProject (no engine is started)

    // The conversation's worker: the lead (it does the work and may delegate to the other workers), or the worker a chat
    // talked to before it worked in a folder (a Remote API model, say), while it is set up.
    private RoleCard? CodeTarget() => TalkTarget(_codeConv?.Worker ?? _settings.CodeTalkWorker); // no conversation yet: the last pick

    // A project run or a Code reply keeps working while the user opens another Code conversation: its view and state are parked
    // off screen and keep collecting its output; opening that conversation again brings them back (as ParkChatTurn does for Chat).
    // Only one thing works at a time (RunTurn refuses a second), so one parked view is enough: a finished one it replaces is saved.
    private sealed class ParkedCode
    {
        public required Conversation View;
        public required ConversationStore.Conversation? Conv;
        public required string Folder;
        public required List<LauncherLogic.CodeFolder> Folders;
        public required Dictionary<string, ContextSnapshot> Contexts;
        public ContextSnapshot? Context;
        public QueuedMessage? Unsent; // an interruption whose turn ended parked: back in the input when the conversation is opened (AfterTurn)
    }

    private ParkedCode? _codeParked; // kept after the work ends, until its conversation is opened or another one is parked
    private readonly Dictionary<string, QueuedMessage> _codeUnsent = new(); // a replaced parked entry's Unsent, by conversation id (OpenCodeConversation)
    private Conversation? _runCode; // the project run's conversation (ResetRunView)
    private string _runProject = ""; // the project run's folder (Start_Click)
    private Conversation RunConv => _runCode ?? _code;
    private bool CodeWorking => _process is not null && RunConv == _code || _chatBusy && _turn == _code;

    private ParkedCode? ParkedOf(Conversation c) => _codeParked is { } p && p.View == c ? p : null;
    private ConversationStore.Conversation? CodeConvOf(Conversation c) => ParkedOf(c) is { } p ? p.Conv : _codeConv;
    private Dictionary<string, ContextSnapshot> ContextsOf(Conversation c) => ParkedOf(c)?.Contexts ?? _codeContexts;

    // A measured call of `owner`'s turn or run: on the cards when it is shown, else kept with its parked view.
    private void CodeContextOf(Conversation owner, ContextSnapshot s)
    {
        if (ParkedOf(owner) is not { } p)
        {
            SetCodeContext(s);
            return;
        }
        var role = s.Role ?? CodeLead;
        p.Contexts[role] = s;
        if (role == CodeLead)
            p.Context = s;
    }

    private void ParkCode()
    {
        var view = _code;
        Unqueue(view); // queued for the conversation being left: back to the input, not sent into the next one
        if (_codeParked is { Unsent: { } unsent, Conv: { } left })
            _codeUnsent[left.Id] = unsent; // the entry it replaces: its interruption stays its own, back in its input when opened
        _codeParked = new ParkedCode { View = view, Conv = _codeConv, Folder = ProjectPath, Folders = CodeExtraFolders.ToList(), Contexts = new(_codeContexts), Context = _codeContext };
        var panel = new StackPanel { Margin = view.Panel.Margin, MaxWidth = view.Panel.MaxWidth };
        _code = new Conversation { IsCode = true, Panel = panel, Scroll = CodeScroll, Empty = CodeEmpty, Jump = CodeJumpPill, Send = CodeSend, Stop = CodeStop,
            Plus = CodePlus, Chip = CodeTargetChip, Input = CodeInput, Hint = CodeHint, Busy = CodeBusyText };
        // what the work still touches: stand-ins, so the conversation on screen is left alone
        (view.Scroll, view.Empty, view.Jump) = (new ScrollViewer(), new StackPanel(), new Button());
        CodeScroll.Content = CodePanel = panel;
        CodeEmpty.Visibility = Visibility.Visible;
        _codeConv = null;
        CodeExtraFolders.Clear();
        ShowContext(true, null);
        Jump(_code);
    }

    // p: the parked entry, taken before CloseCodeConversation, which may park the shown conversation in its place.
    private void UnparkCode(ParkedCode p)
    {
        if (_codeParked == p)
            _codeParked = null;
        var view = p.View;
        (view.Scroll, view.Empty, view.Jump, view.Follow) = (CodeScroll, CodeEmpty, CodeJumpPill, true);
        _code = view;
        CodeScroll.Content = CodePanel = view.Panel;
        CodeEmpty.Visibility = view.Panel.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _codeConv = p.Conv;
        ProjectPath = p.Folder;
        CodeExtraFolders.AddRange(p.Folders);
        ShowContext(true, null);
        foreach (var (role, s) in p.Contexts)
            _codeContexts[role] = s;
        if (p.Context is { } lead)
            ShowContext(true, lead);
        else
            RefreshCodeContextStack();
        RefreshCodeFolders();
        RefreshChatTarget();
        Jump(view);
        RestoreUnsent(p.Unsent);
    }

    // A parked turn's interruption, back in the shown conversation's input.
    private void RestoreUnsent(QueuedMessage? unsent)
    {
        if (unsent is null)
            return;
        _codeQueue.Insert(0, unsent);
        Unqueue(_code, unsent);
    }

    // action "chat" sends the typed message; "write_project" asks the worker (the Planner, say) to write PROJECT.md from
    // the conversation so far, with no user message.
    // True when the turn completed with a reply.
    private Task<bool> SendCode(string action = "chat", string? worker = null, QueuedMessage? queued = null)
    {
        var project = SelectedProjectPath();
        var folderless = !LauncherLogic.FolderUsable(project);
        if (folderless && action != "chat")
        {
            SetStatus("Choose a folder", "#F7C873");
            Toast("Choose a folder first", "#F7C873");
            return Task.FromResult(false);
        }
        if (!folderless && (RefuseWorkflowRoot(project) || !CodeEngineReady()))
            return Task.FromResult(false);
        _turnImages = [];
        var text = action != "chat" ? null : queued is null ? ComposeMessage(_code, CodeInput.Text.Trim()) : ComposeMessage(_code, queued.Text, queued.Attachments);
        var handoff = queued?.Handoff; // a queued one was asked when it queued (SendOrQueue)
        if (text is { Length: 0 } || text is not null && queued is null && !AskHandoff(_code, CodeInput.Text, out handoff) || !EnsureCodeConversation(project))
            return Task.FromResult(false); // Cancel: nothing sent, the message stays in the box
        var (request, startInfo) = CodeTurn(action, text, project);
        return RunTurn(_code, text, worker ?? CodeTarget()!.Role, request, startInfo, folderless ? "Code (no folder)" : $"Code ({action})", queued is not null, handoff: handoff);
    }

    // How a Code turn runs: with no usable folder (none yet, or gone) as a chat (--chat, no folder tools), else in the folder.
    private (Func<string, string> Request, Func<string, string, string, string, System.Diagnostics.ProcessStartInfo> StartInfo) CodeTurn(string action, string? text, string project) =>
        LauncherLogic.FolderUsable(project) ? (role => CodeRequest(action, role, text, project), LauncherLogic.BuildCodeStartInfo)
            : (role =>
            {
                var (said, images) = ForModel(_code, text);
                return LauncherLogic.BuildChatRequest(role, _code.History.Append(new LauncherLogic.ChatMessage("user", said ?? "")), CurrentExtras(message: SaidSoFar(_code.History, text)) with { Images = images },
                    title: _code.History.Count == 0, effort: EffortFor(CardFor(role)), summary: _code.Summary ?? "", summaryCovers: _code.SummaryCovers, memoryUsed: _code.MemoryUsed, grantedTools: _codeConv?.GrantedTools, tandem: TandemRequest(), roleRemote: RoleRemoteRequest(), purposeFrom: TandemPurposeFrom(), session: _codeConv?.Id ?? "", handoff: _turnHandoff);
            }, LauncherLogic.BuildChatStartInfo);

    // The request of a Code turn; text null: no user message.
    private string CodeRequest(string action, string role, string? text, string project)
    {
        var (said, images) = ForModel(_code, text);
        return LauncherLogic.BuildCodeRequest(action, role, said is null ? _code.History : _code.History.Append(new LauncherLogic.ChatMessage("user", said)),
            project, CodeExtraFolders, CurrentExtras(initProject: (_code.History.FirstOrDefault()?.Content ?? text) == InitProjectMessage, message: SaidSoFar(_code.History, text)) with { Images = images }, title: action == "chat" && _code.History.Count == 0, effort: EffortFor(CardFor(role)),
            summary: action == "chat" ? _code.Summary ?? "" : "", summaryCovers: action == "chat" ? _code.SummaryCovers : 0, // write_project reads it all
            engine: _settings.CodeEngine, session: _codeConv?.Id ?? "", piHome: LauncherLogic.PiHome, sandboxNetwork: _settings.SandboxNetwork, permissions: _settings.CommandPermissions, fullAccess: _settings.FullAccess, superAccess: _settings.FullAccess,
            review: _settings.ReviewEveryTurn, memoryUsed: _code.MemoryUsed,
            todo: _codeConv?.Todo?.Select(t => (t.State switch { "done" => "[x] ", "doing" => "[-] ", _ => "[ ] " }) + t.Text), grantedTools: _codeConv?.GrantedTools, tandem: TandemRequest(), roleRemote: RoleRemoteRequest(), purposeFrom: TandemPurposeFrom(), roleAgents: RoleAgentsRequest(), handoff: _turnHandoff);
    }

    // A Code turn or run never gets write access to the Agent Orchestrator folder (templates, prompts, orchestrator.py).
    private bool RefuseWorkflowRoot(string project)
    {
        if (!LauncherLogic.OverlapsWorkflowRoot(project, _workflowRoot))
            return false;
        SetStatus("Choose a project folder", "#F7C873");
        Toast(WorkflowRootRefusal, "#F7C873");
        return true;
    }

    private const string WorkflowRootRefusal = "Choose a project folder — the Y-LAI Lab folder itself can't be a Code project";

    // A completed Code turn: its exchange is in the history. When the worker asked for the run (and the folder was not
    // changed meanwhile: the run would start in another folder) the user is asked; only Start starts it. The Start project
    // button and Ctrl+Enter, the user's own, start it at once. StartCodeProject refuses a folder without PROJECT.md.
    // A turn that finished parked (the user is in another conversation) is saved to its own; its run request is dropped.
    private void CodeTurnFinished(Conversation? of = null)
    {
        SaveCodeConversation(of);
        var requested = _codeStartRequested && IsProjectShown && (of is null || ParkedOf(of) is null) && SameFolder(SelectedProjectPath(), _codeConv?.Folder);
        _codeStartRequested = false;
        if (requested && Choose("Start the project run?", $"The model asked to start the project run in {Path.GetFileName(SelectedProjectPath().TrimEnd('\\', '/'))}.",
                ("Start", "start"), ("Not now", "later")) == "start")
            StartCodeProject();
    }

    // One tool call: the name and its path or pattern as the title, the result folded inside.
    private void AddCodeTool(string name, string args, string result)
    {
        if (_reply is not { } r)
            return;
        r.ToolCalls++;
        foreach (var (file, added, removed, edits) in ToolFileChanges(name, args))
        {
            r.Files[file] = r.Files.TryGetValue(file, out var so) ? (so.Added + added, so.Removed + removed) : (added, removed);
            (r.Edits.TryGetValue(file, out var list) ? list : r.Edits[file] = []).AddRange(edits);
        }
        var live = EndToolBlock(); // the code the call streamed is already a section: the result joins it
        var body = BodyText(result, mono: true, muted: false, conv: _turn);
        Expander expander;
        if (live?.Expander is { Content: StackPanel section } open)
        {
            section.Children.Add(body);
            ((TextBlock)((StackPanel)open.Header).Children[0]).Text = name;
            live.Preview!.Text = ToolTarget(args);
            expander = open;
        }
        else
        {
            UIElement content = body;
            if (ToolCode(args) is { } code) // a call that carried code (replayed, or not streamed): the code, then the result
            {
                var raw = BodyText(code, mono: false, muted: false, conv: _turn);
                content = new StackPanel { Children = { raw, MarkdownView(raw), body } };
            }
            expander = BuildToolExpander(name, ToolTarget(args), content, out _);
            expander.Margin = new Thickness(0, 2, 0, 2);
            r.Content.Children.Add(expander);
        }
        ShowPendingShot(r); // a browser screenshot: under its step
        FadeIn(expander);
        if (!_turn.Follow)
            Reveal(_turn.Jump, true, slide: 10);
    }

    // The lines a file-writing tool call added and removed: a whole-file write adds its lines; a replace adds the new text's lines
    // and removes the old text's (`edits` arrays too). Other tools change no file.
    internal static List<(string File, int Added, int Removed, List<LauncherLogic.FileEdit> Edits)> ToolFileChanges(string name, string args)
    {
        var changes = new List<(string, int, int, List<LauncherLogic.FileEdit>)>();
        if (name is not ("write_file" or "replace_text" or "write" or "edit" or "str_replace"))
            return changes;
        static int Lines(string? text) => string.IsNullOrEmpty(text) ? 0 : text.Count(c => c == (char)10) + (text.EndsWith((char)10) ? 0 : 1);
        static string? Get(JsonElement o, params string[] keys) =>
            keys.Select(k => o.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null).FirstOrDefault(s => s is not null);
        try
        {
            using var doc = JsonDocument.Parse(args);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Get(root, "path", "file_path") is not { Length: > 0 } path)
                return changes;
            var file = path.Replace('/', '\\'); // as given (relative to the folders the model works in); the chip shows its name
            (int Added, int Removed) total = (0, 0);
            var pairs = new List<LauncherLogic.FileEdit>();
            void Add(string? old, string? now)
            {
                total = (total.Added + Lines(now), total.Removed + Lines(old));
                pairs.Add(new(old ?? "", now ?? ""));
            }
            if (root.TryGetProperty("edits", out var edits) && edits.ValueKind == JsonValueKind.Array)
                foreach (var e in edits.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
                    Add(Get(e, "oldText", "old_string", "old"), Get(e, "newText", "new_string", "new"));
            else
                Add(Get(root, "oldText", "old_string", "old_str", "old"), Get(root, "content", "newText", "new_string", "new_str", "new"));
            if (total != (0, 0))
                changes.Add((file, total.Added, total.Removed, pairs));
        }
        catch (JsonException) { }
        return changes;
    }

    // A finished turn's changes: its tool calls, files and the folders the model works in (saved with the reply). Null: no calls.
    // A parked turn's folders are its own conversation's, not the one shown.
    private LauncherLogic.ChatChanges? TurnChanges(ChatReply r) => r.ToolCalls == 0 ? null : ParkedOf(_turn) is { } p ? TurnChanges(r, p.Folder, p.Folders)
        : TurnChanges(r, SelectedProjectPath(), CodeExtraFolders);

    private LauncherLogic.ChatChanges TurnChanges(ChatReply r, string project, List<LauncherLogic.CodeFolder> extra) =>
        new(r.ToolCalls, r.Files.Select(f => new LauncherLogic.FileChange(f.Key, f.Value.Added, f.Value.Removed,
                // ponytail: edits over 300k characters are not kept (the file opens without its Changes view)
                r.Edits.TryGetValue(f.Key, out var e) && e.Sum(x => x.Old.Length + x.New.Length) <= 300_000 ? e : null)).ToList(),
            new[] { project }.Concat(extra.Select(f => f.Path)).Append(_turnFolder ?? "").Where(f => f.Length > 0).ToList());

    // The files a turn changed, as the site's file chips under a "N tool calls" line: the name, +added in green, −removed in red.
    private void AddFileChips(StackPanel content, LauncherLogic.ChatChanges? changes)
    {
        if (changes is null || changes.ToolCalls == 0 || content.Children.OfType<Border>().Any(b => b.Tag as string == "file-chips"))
            return;
        var wrap = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        void AddChip(LauncherLogic.FileChange f)
        {
            var (file, added, removed, edits) = f;
            var text = new TextBlock { FontFamily = AppFonts.Mono, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
            text.Inlines.Add(new Run(Path.GetFileName(file)));
            if (added > 0)
                text.Inlines.Add(new Run("  +" + added) { Foreground = new SolidColorBrush(Color.FromRgb(0x3C, 0xBB, 0x72)) });
            if (removed > 0)
                text.Inlines.Add(new Run("  −" + removed) { Foreground = new SolidColorBrush(Color.FromRgb(0xEE, 0x5C, 0x61)) });
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            // a click opens the file in the editor; a right click offers the text app and the file's folder
            // the model may have written it in the project, an extra folder or the chat's own folder: each use finds the newest
            string Full() => ChipPath(file, changes.Folders);
            var full = Full();
            var chip = new Border { Child = text, Height = 28, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
                ToolTip = full, Cursor = System.Windows.Input.Cursors.Hand, Tag = "file-chip" };
            chip.ToolTipOpening += (_, _) => chip.ToolTip = Full();
            chip.SetResourceReference(Border.BackgroundProperty, "Card");
            chip.SetResourceReference(Border.BorderBrushProperty, "BorderStrong");
            chip.MouseEnter += (_, _) => chip.SetResourceReference(Border.BackgroundProperty, "Hover");
            chip.MouseLeave += (_, _) => chip.SetResourceReference(Border.BackgroundProperty, "Card");
            chip.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                OpenEditor(Full(), edits); // its lines this turn changed, green and red
            };
            chip.MouseRightButtonUp += (_, e) =>
            {
                e.Handled = true;
                var full = Full();
                var menu = NewPresetMenu(chip);
                menu.Items.Add(PresetItem("Open in editor", () => OpenEditor(full)));
                menu.Items.Add(PresetItem("Open in text app", () => OpenInTextApp(full), File.Exists(full)));
                menu.Items.Add(PresetItem("Open containing folder", () => ShowInFolder(full), Directory.Exists(Path.GetDirectoryName(full))));
                menu.IsOpen = true;
            };
            wrap.Children.Add(chip);
        }
        foreach (var f in changes.Files.Take(6))
            AddChip(f);
        if (changes.Files.Count > 6) // "+N more": a click shows the rest, each a chip like the first six
        {
            var label = new TextBlock { Text = $"+{changes.Files.Count - 6} more", FontFamily = AppFonts.Mono, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var more = new Border { Child = label, Height = 28, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 6, 6), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand, Tag = "file-chips-more", ToolTip = "Show every changed file", Background = Brushes.Transparent };
            more.SetResourceReference(Border.BorderBrushProperty, "Border");
            more.MouseEnter += (_, _) => more.SetResourceReference(Border.BackgroundProperty, "Hover");
            more.MouseLeave += (_, _) => more.Background = Brushes.Transparent;
            more.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                wrap.Children.Remove(more);
                foreach (var f in changes.Files.Skip(6))
                    AddChip(f);
            };
            wrap.Children.Add(more);
        }
        var header = new TextBlock { Text = $"{changes.ToolCalls} tool {(changes.ToolCalls == 1 ? "call" : "calls")}" + (changes.Files.Count > 0 ? $" · {changes.Files.Count} {(changes.Files.Count == 1 ? "file" : "files")} changed" : ""), FontSize = 12.5 };
        header.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var box = new StackPanel { Children = { header } };
        if (changes.Files.Count > 0)
            box.Children.Add(wrap);
        var block = new Border { Child = box, Tag = "file-chips", Margin = new Thickness(0, 8, 0, 2), Padding = new Thickness(0, 10, 0, 0), BorderThickness = new Thickness(0, 1, 0, 0) };
        block.SetResourceReference(Border.BorderBrushProperty, "Border");
        content.Children.Add(block);
    }

    // A changed file's path: as given when absolute, else under each folder the model works in, the one changed last (the
    // first when none has it yet).
    internal static string ChipPath(string file, IEnumerable<string> bases)
    {
        if (Path.IsPathRooted(file))
            return file;
        var candidates = bases.Where(b => b.Length > 0).Select(b => { try { return Path.GetFullPath(Path.Combine(b, file)); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; } })
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return candidates.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() ?? candidates.FirstOrDefault() ?? file;
    }

    // A tool call's code (its content, text or new_string argument) as a fenced block named for the file's extension, else null.
    internal static string? ToolCode(string args)
    {
        try
        {
            using var doc = JsonDocument.Parse(args);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return null;
            var root = doc.RootElement;
            foreach (var key in new[] { "content", "contents", "text", "new_string", "newText", "new_str", "code" })
                if (root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } text)
                    return $"```{LanguageOf(root.TryGetProperty("path", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "")}\n{text}\n```";
            return null;
        }
        catch (JsonException) { return null; }
    }

    // "path" or "pattern" when the arguments have one, else the first string argument.
    internal static string ToolTarget(string args)
    {
        try
        {
            using var doc = JsonDocument.Parse(args);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return "";
            foreach (var key in new[] { "path", "pattern" })
                if (doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
                    return v.GetString()!;
            return doc.RootElement.EnumerateObject().FirstOrDefault(p => p.Value.ValueKind == JsonValueKind.String).Value is { ValueKind: JsonValueKind.String } first
                ? Preview(first.GetString()!) : "";
        }
        catch (JsonException) { return ""; }
    }

    // ---- view

    // The header and empty state follow the project folder. The open conversation belongs to its folder: another folder
    // closes it (the next message there starts a new one). While a turn runs nothing changes; RunTurn calls this again
    // when the turn ends. Also called when the window is activated (PROJECT.md may have been added or removed outside).
    private void RefreshCodeFolder()
    {
        if (_chatBusy)
            return;
        var shown = SelectedProjectPath();
        if (_codeConv is { } open && !SameFolder(shown, open.Folder))
            CloseCodeConversation();
        RefreshCodeFolders();
        var usable = LauncherLogic.FolderUsable(shown);
        ShowCodeFolderName(_remote is { Code: true } remote ? remote.Folder : shown); // a code chat of the primary's: its folder there
        CodeAddFolder.Visibility = shown.Length == 0 && !InRemote ? Visibility.Visible : Visibility.Collapsed;
        // a folder that is gone: the conversation still opens and chats without it until another is chosen
        CodeFolderMissingText.Text = $"Folder not found: {shown}";
        CodeFolderMissingBar.Visibility = shown.Length > 0 && !usable ? Visibility.Visible : Visibility.Collapsed;
        var hasMd = HasProjectMd();
        (CodeEmptyTitle.Text, CodeEmptyText.Text) = !usable
            ? ("New code conversation", "Chat as you would in Chat. Add a folder when the lead should read, search and edit its files.")
            : !IsProjectShown ? ("Start a conversation", "Message the lead below: it can read, search and edit the files in this folder.")
            : hasMd ? ("Start a conversation", "Message the lead below: it can work through PROJECT.md with you. Or press Start project for an autonomous run.")
            : ("Add a PROJECT.md to start a project", "Discuss the project with the lead, then say init-projMD: it writes PROJECT.md and you can " +
                "ask it to begin work. Start project runs it autonomously instead.");
        var noMd = usable && !hasMd && IsProjectShown; // the PROJECT.md screen (projects only); the description moves into the (i) beside the title
        CodeEmptyInfo.ToolTip = noMd ? CodeEmptyText.Text : null;
        CodeEmptyInfo.Visibility = noMd ? Visibility.Visible : Visibility.Collapsed;
        CodeEmptyText.Visibility = noMd ? Visibility.Collapsed : Visibility.Visible;
        if (InRemote) // no folder of this PC's: the primary's (BrowseRemoteFolders)
            (CodeEmptyTitle.Text, CodeEmptyText.Text) = ("New code chat", $"Code chats run on {_remotePrimary?.Name ?? "the primary"} in Remote: pick one of its folders, or open one of its code chats in the sidebar.");
        CodeEmptyChoose.Content = InRemote ? "New code chat…" : "Add a folder…";
        CodeEmptyChoose.Visibility = !usable ? Visibility.Visible : Visibility.Collapsed;
        CodeEmptyInit.Visibility = CodeEmptyAddMd.Visibility = noMd ? Visibility.Visible : Visibility.Collapsed;
        RefreshChatInput(); // the Project menu needs a folder; Start project needs PROJECT.md
    }

    private void ShowCodeFolderName(string folder)
    {
        CodeFolderText.Text = folder.Length == 0 ? "No folder" : Path.GetFileName(folder.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : folder;
        CodeFolderText.ToolTip = folder.Length == 0 ? null : folder;
    }

    // The open conversation is a project (+ New Project) and Settings has Projects on: only then the project UI (Start
    // project, the PROJECT.md screen, the Project menu's PROJECT.md and run items, the model's start_project prompt).
    private bool IsProjectShown => ProjectOn(_codeConv);
    private bool ProjectOn(ConversationStore.Conversation? c) => _settings.Projects && c is { Project: true };
    // Projects off: a project conversation is hidden everywhere (sidebar, Search, the phone) and not opened by id.
    private bool ProjectHidden(ConversationStore.Conversation? c) => !_settings.Projects && c is { Project: true };

    // A cheap check, repeated on every refresh: the user may add or delete the file outside the app.
    private bool HasProjectMd() => SelectedProjectPath() is { Length: > 0 } folder && File.Exists(Path.Combine(folder, "PROJECT.md"));

    private void CodeChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        if (InRemote) // never this PC's folder dialog: the primary's folders
            NewRemoteCodeChat();
        else
            ChooseCodeFolder();
    }

    // Add a folder (CodeAddFolder, the empty state's) or Choose a folder (CodeFolderMissing): the open conversation works
    // in the picked folder from now on, with its tools, PROJECT.md and Start project.
    private void ChooseCodeFolder()
    {
        if (!CodeBusy && PickFolder("Choose the folder to work in") is { } picked)
            UseCodeFolder(picked);
    }

    private void UseCodeFolder(string picked)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(picked));
        if (CodeBusy || RefuseWorkflowRoot(folder) || !DiscardWorkerEdits())
            return;
        if (_codeConv is { } c) // before the switch, which would close a conversation of another folder
        {
            c.Folder = folder;
            StoreDo(() => _store.Save(c));
        }
        ProjectPath = folder;
        RefreshSidebarList();
    }

    private void CodeEmptyAddMd_Click(object sender, RoutedEventArgs e) => UseProjectMd();

    // Copies the workflow root's PROJECT.md template into a folder that has none, then opens it to be filled in.
    private void StartProjectMdFromTemplate()
    {
        var folder = SelectedProjectPath();
        if (_chatBusy || _process is not null || _workflowRoot is null || folder.Length == 0 || !Directory.Exists(folder) || RefuseWorkflowRoot(folder))
            return;
        var target = Path.Combine(folder, "PROJECT.md");
        try
        {
            if (!File.Exists(target))
            {
                File.Copy(LauncherLogic.TemplateFile(_workflowRoot, "PROJECT.md"), target);
                Log($"PROJECT.md template copied into {folder}");
                Toast("PROJECT.md added from the template; fill it in, then press Start project");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log($"Could not copy the PROJECT.md template: {exception.Message}");
            Toast("Could not copy the PROJECT.md template", "#FF667A");
            return;
        }
        RefreshCodeFolder();
        RefreshPrimary();
        EditProject_Click(this, new RoutedEventArgs());
    }

    private const string InitProjectSkill = "init-projMD"; // bundled in <workflow root>\skills
    // The first message of a "Create PROJECT.md with a model…" conversation; every turn of a conversation that starts with
    // it carries the init-projMD skill (CodeRequest). The worker writes the file itself, from the skill's template.
    private const string InitProjectMessage = "Use the init-projMD skill to create PROJECT.md for this folder. Inspect the folder first, then ask me what you need. " +
        "When we agree, save it with write_file as PROJECT.md in the project root.";

    private void CodeEmptyInit_Click(object sender, RoutedEventArgs e) => Forget(CreateProjectMdWithModel());

    // Pick a worker (the Planner by default), make it the Single target and send InitProjectMessage: it interviews the user
    // in this conversation and writes PROJECT.md; RefreshCodeFolder after the turn then enables Start project.
    private Task<bool> CreateProjectMdWithModel()
    {
        var folder = SelectedProjectPath();
        if (_chatBusy || _process is not null || folder.Length == 0 || RefuseWorkflowRoot(folder))
            return Task.FromResult(false);
        if (!AllSkills().Any(s => Path.GetFileName(s.Folder).Equals(InitProjectSkill, StringComparison.OrdinalIgnoreCase)))
        {
            Toast("The init-projMD skill is missing from the app's skills folder", "#FF667A");
            return Task.FromResult(false);
        }
        if (ChooseWorker("Create PROJECT.md with a model", "Who should interview you about the project and write PROJECT.md?") is not { } role)
            return Task.FromResult(false);
        CodeInput.Text = InitProjectMessage;
        return SendCode(worker: role); // the chosen worker takes this first turn; later turns go to the lead
    }

    // A worker to talk to: the Planner first and checked, then the others; a custom worker the orchestrator would skip is
    // listed off, with why. Its role, or null when cancelled.
    private string? ChooseWorker(string title, string message)
    {
        if (_codeChoice is { } answer)
            return answer(title);
        RefreshSetupProblems();
        var list = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var card in _cards.Where(k => !k.Hidden).OrderBy(k => k.Role != "planner"))
        {
            var broken = card.IsCustom ? card.SetupProblem : null;
            list.Children.Add(new RadioButton { Content = $"{ChatName(card, card.Role)} — {broken ?? card.ModelName}", Tag = card.Role, IsEnabled = broken is null,
                ToolTip = broken is null ? null : card.SetupTip, Margin = new Thickness(0, 4, 0, 4) });
        }
        var radios = list.Children.OfType<RadioButton>().ToList();
        if (radios.FirstOrDefault(r => r.IsEnabled) is { } first)
            first.IsChecked = true;
        string? result = null;
        DialogShell? dialog = null;
        var ok = new Button { Content = "Start", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(14, 5, 14, 5), IsDefault = true,
            IsEnabled = radios.Any(r => r.IsEnabled) };
        ok.Click += (_, _) => { result = radios.FirstOrDefault(r => r.IsChecked == true)?.Tag as string; dialog!.Close(); };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        cancel.Click += (_, _) => dialog!.Close();
        var panel = new StackPanel { MinWidth = 320 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 });
        panel.Children.Add(list);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0), Children = { cancel, ok } });
        dialog = new DialogShell(this, title, panel);
        dialog.ShowDialog();
        return result;
    }

    private void CodeStart_Click(object sender, RoutedEventArgs e) => StartCodeProject();

    // ---- folder, conversation lifecycle, extra folders, start

    private readonly ConversationStore _store = new(AppSettings.DataRoot); // every saved conversation (Code and Chat) and the sidebar's order
    private ConversationStore.Conversation? _codeConvOpen; // the open one (the store's own instance); null: none yet
    private ConversationStore.Conversation? _codeConv { get => _codeConvOpen; set { _codeConvOpen = value; RefreshGrantedChips(); } } // its granted tools' chips follow it

    // Test hooks for --ui-smoke: pick a folder and answer Choose (by its title) without showing a dialog.
    private Func<string?>? _codeFolderPick;
    private Func<string, string?>? _codeChoice;
    private (string Message, string Labels) _codeChoiceSeen; // what the last hooked Choose showed besides its title: the message, the option labels joined by "|"

    private string? PickFolder(string title, string? initial = null)
    {
        if (_codeFolderPick is { } pick)
            return pick();
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title, InitialDirectory = initial ?? (Directory.Exists(ProjectPath) ? ProjectPath : _workflowRoot) };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    // A message and buttons (the first is the default); the chosen value, or null when cancelled.
    private string? Choose(string title, string message, params (string Label, string Value)[] options) => Choose(remote: null, title, message, options);

    // `remote`: the conversation the remote page shows it in and may answer it from (only the sandbox's approvals pass one);
    // null: the PC only, and an open remote one stays hidden while this is on top of it.
    private UIElement? _choiceBody; // the next Choose shows this in place of its message (the remote page still gets the message)
    private bool _choiceBodyAnswers; // the next Choose's _choiceBody holds the options itself (ChoosePurpose's rows): only Cancel below it

    private string? Choose(string? remote, string title, string message, params (string Label, string Value)[] options)
    {
        var bodyAnswers = _choiceBodyAnswers;
        _choiceBodyAnswers = false;
        if (_codeChoice is { } answer)
        {
            _choiceBody = null;
            _codeChoiceSeen = (message, string.Join("|", options.Select(o => o.Label)));
            return answer(title);
        }
        string? result = null;
        DialogShell? dialog = null;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var cancel = new Button { Content = "Cancel", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
        cancel.Click += (_, _) => dialog!.Close();
        buttons.Children.Add(cancel);
        foreach (var (label, value) in bodyAnswers ? [] : options.Reverse().Where(o => o.Value != "cancel")) // a "cancel" option: for the phone, which has no Cancel of its own
        {
            var button = new Button { Content = label, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(8, 0, 0, 0), IsDefault = value == options[0].Value };
            if (button.IsDefault)
                button.Style = (Style)FindResource("PrimaryButton");
            button.Click += (_, _) => { result = value; dialog!.Close(); };
            buttons.Children.Add(button);
        }
        var panel = new StackPanel();
        panel.Children.Add(_choiceBody ?? new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 }); // an approval brings its own card
        _choiceBody = null;
        panel.Children.Add(buttons);
        dialog = new DialogShell(this, title, panel) { ShowActivated = !_dialogsQuiet };
        // While it is open the remote page shows it with its choices; an answer from there (with its nonce) resolves it as a click would.
        // With the phone app on, every popup is mirrored there (in the running conversation, or "" when none runs).
        var outer = _remotePrompt;
        var shownIn = remote ?? (_webApp is not null ? RunningId ?? "" : null);
        _remotePrompt = shownIn is null ? null
            : new RemotePrompt(shownIn, Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)), title, message, options, dialog,
                value => { result = value; dialog.Close(); }, Mirrored: remote is null);
        try { dialog.ShowDialog(); }
        finally { _remotePrompt = outer; }
        return result;
    }

    // Pick the folder (unless given: a project's "+") and start a new conversation there (with the "Lead" preset, or an older
    // "Main" one, when there is one), in sidebar project `groupId` when given. Earlier ones stay in the sidebar; a folder may have several.
    private void NewCodeConversation(string? folder = null, string? groupId = null, bool preset = true)
    {
        if ((folder ?? PickFolder("Choose the folder to work in")) is not { } chosen || !DiscardWorkerEdits()) // the switch below rebuilds the tab
            return;
        CloseCodeConversation();
        ProjectPath = chosen;
        ShowView();
        if (!EnsureCodeConversation(SelectedProjectPath()))
            return;
        if (groupId is not null)
            StoreChange(() => _store.MoveToGroup(_codeConv!.Id, groupId));
        WorkerPreset? Named(string name) => _settings.Presets.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (preset && !CodeBusy && (Named("Lead") ?? Named("Main")) is { } lead) // not under work that is using the workers
            ApplyPreset(lead);
        RefreshCodeFolders();
        RefreshChatTarget();
    }

    // Opens the conversation when none is: a message or an extra folder in a folder with no conversation starts one.
    private bool EnsureCodeConversation(string project)
    {
        if (_codeConv is not null)
            return true;
        if (!StoreDo(() =>
            {
                if ((_codeConv = _store.Create(project)) is { } made)
                {
                    made.Worker = TalkTarget(_settings.CodeTalkWorker)?.Role ?? "planner"; // the last pick, not always the lead
                    _store.Save(made);
                }
            }) || _codeConv is null)
            return false;
        _settings.LastConversation = _codeConv.Id;
        _settings.Save();
        RefreshSidebarList();
        return true;
    }

    // A sidebar row: shows the saved conversation in the Code view, in its own folder. A working conversation (a project run
    // or a Code reply) is parked meanwhile (CloseCodeConversation); its row brings it back.
    private void OpenCodeConversation(string id)
    {
        if (_codeConv?.Id != id && ProjectHidden(_store.Get(id))) // Projects off: a project stays closed (LastConversation at startup, the phone)
            return;
        _newReplies.Remove(id); // its new reply is seen
        if (_codeConv?.Id != id && _codeParked is { } parked && parked.Conv?.Id == id)
        {
            if (DiscardWorkerEdits())
            {
                CloseCodeConversation(); // a working one shown is parked in its place (this one's work has ended: one at a time)
                UnparkCode(parked);
                _settings.LastConversation = id;
                _settings.Save();
            }
        }
        else if (_codeConv?.Id != id && _store.Get(id) is { } conversation)
        {
            if (conversation.Folder.Length > 0 && !Path.IsPathFullyQualified(conversation.Folder)) // hand-edited or damaged ("": no folder yet)
            {
                Toast("This chat has no folder, so it can't be opened", "#FF667A");
                RefreshSidebarList();
                return;
            }
            if (!DiscardWorkerEdits()) // the switch below rebuilds the tab
            {
                RefreshSidebarList();
                return;
            }
            CloseCodeConversation();
            ProjectPath = conversation.Folder;
            _codeConv = conversation; // before the replay: CodeTarget is its worker
            ResumeCodeConversation(conversation, SelectedProjectPath());
            RestoreUnsent(_codeUnsent.Remove(id, out var unsent) ? unsent : null);
            _settings.LastConversation = id;
            _settings.Save();
        }
        RefreshCodeFolder(); // the project UI follows the conversation now open (ProjectPath's refresh ran before _codeConv was set)
        ShowView();
        RefreshSidebarList();
    }

    // Empties the Code view. A conversation left with nothing in it (no messages, extra folders or title) is deleted
    // rather than kept as clutter, unless it was moved into a project or archived.
    private void CloseCodeConversation()
    {
        if (CodeWorking)
        {
            ParkCode();
            RefreshCodeFolders();
            RefreshSidebarList();
            return; // LastConversation stays the working one: the app reopens it after a restart
        }
        if (_codeConv is { Title: null } c && _code.History.Count == 0 && CodeExtraFolders.Count == 0 && !_store.IsOrganized(c.Id))
            StoreDo(() => _store.Delete(c.Id));
        _codeConv = null;
        ClearConversation(_code);
        CodeExtraFolders.Clear();
        RefreshCodeFolders();
        if (_settings.LastConversation.Length > 0)
        {
            _settings.LastConversation = "";
            _settings.Save();
        }
        RefreshSidebarList();
    }

    // A store write that failed (disk full, access denied) is reported instead of ending the app. So is a store that
    // could not read everything at startup: it is read-only, and the change is not attempted.
    private bool StoreDo(Action change)
    {
        try
        {
            if (!_store.ReadOnly)
                change(); // Load included: it is what may turn the store read-only
            if (!_store.ReadOnly)
                return true;
            Log($"Conversations could not be loaded ({_store.LoadError}); changes to them are not saved until the launcher restarts");
            Toast("Conversations could not be loaded; changes won't be saved", "#FF667A");
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"Could not save the conversations: {e.Message}");
            Toast("Could not save the conversations", "#FF667A");
            return false;
        }
    }

    // Shows a saved conversation in the (cleared) Code view: its extra folders, worker and messages. Extra folders that
    // are gone, are the project, or repeat one are dropped; Full edit inside the Agent Orchestrator folder becomes Read only.
    private void ResumeCodeConversation(ConversationStore.Conversation saved, string project)
    {
        foreach (var folder in saved.Folders)
        {
            var dropped = !Directory.Exists(folder.Path) ? "it no longer exists" : SamePath(folder.Path, project) ? "it is the project folder"
                : CodeExtraFolders.Any(f => SamePath(f.Path, folder.Path)) ? "it is listed twice" : null;
            if (dropped is not null)
                Log($"Code: dropped the extra folder {folder.Path}: {dropped}");
            else if (folder.Access == "write" && LauncherLogic.OverlapsWorkflowRoot(folder.Path, _workflowRoot))
            {
                CodeExtraFolders.Add(folder with { Access = "read" });
                Log($"Code: {folder.Path} is in the Agent Orchestrator folder, so it is Read only");
            }
            else
                CodeExtraFolders.Add(folder);
        }
        Replay(_code, saved.Messages, CodeTarget()?.Role ?? "planner");
        ShowContext(true, null); // clears every worker's card
        foreach (var (role, s) in saved.Contexts ?? [])
            _codeContexts[role] = s;
        if (saved.Context is { } lead && !_codeContexts.ContainsKey(lead.Role ?? CodeLead)) // saved before per-worker contexts
            _codeContexts[lead.Role ?? CodeLead] = lead;
        ShowContext(true, _codeContexts.GetValueOrDefault(CodeLead) ?? saved.Context);
        _code.Tokens = saved.Tokens ?? 0;
        (_code.Summary, _code.SummaryCovers) = (saved.Summary, saved.SummaryCovers);
        _code.MemoryUsed = saved.MemoryUsed;
        RefreshCodeFolders();
        RefreshChatTarget();
        ShowPreviousRunOutput(saved.Id);
    }

    // After a completed turn or an extra-folder change; the sidebar shows the new title and time.
    // of: a turn's view, which may be parked (then its own conversation, folders and contexts are saved).
    private void SaveCodeConversation(Conversation? of = null)
    {
        var view = of ?? _code;
        var p = ParkedOf(view);
        if (CodeConvOf(view) is not { } c)
            return;
        c.Folders = (p?.Folders ?? CodeExtraFolders).ToList();
        c.Messages = view.History.ToList();
        c.Context = p is null ? _codeContext : p.Context;
        c.Contexts = new(ContextsOf(view));
        c.Tokens = view.Tokens;
        (c.Summary, c.SummaryCovers) = (view.Summary, view.SummaryCovers);
        c.MemoryUsed |= view.MemoryUsed;
        c.Title ??= TakeTurnTitle();
        StoreDo(() => _store.Save(c));
        RefreshSidebarList();
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    // SamePath for full paths that may be empty ("no folder").
    private static bool SameFolder(string a, string? b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b ?? ""), StringComparison.OrdinalIgnoreCase);

    private void AddCodeFolder_Click(object sender, RoutedEventArgs e)
    {
        var project = SelectedProjectPath();
        if (!LauncherLogic.FolderUsable(project)) // no folder to add to: the first one becomes the conversation's
        {
            ChooseCodeFolder();
            return;
        }
        if (_chatBusy || _process is not null || RefuseWorkflowRoot(project) || PickFolder("Choose a folder the worker may use") is not { } picked)
            return;
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(picked));
        if (SamePath(path, project))
        {
            Toast("That is the project folder; the worker can already edit it", "#F7C873");
            return;
        }
        if (CodeExtraFolders.Any(f => SamePath(f.Path, path)))
        {
            Toast("That folder is already added", "#F7C873");
            return;
        }
        // an added folder is one the worker may edit, without asking; the Agent Orchestrator folder only ever Read only
        var access = LauncherLogic.OverlapsWorkflowRoot(path, _workflowRoot) ? "read" : "write";
        if (access == "read")
            Toast("The Y-LAI Lab folder is added Read only", "#F7C873");
        if (!EnsureCodeConversation(project))
            return;
        CodeExtraFolders.Add(new LauncherLogic.CodeFolder(path, access));
        RefreshCodeFolders();
        SaveCodeConversation();
    }

    private void RemoveCodeFolder(LauncherLogic.CodeFolder folder)
    {
        if (_chatBusy || _process is not null || !CodeExtraFolders.Remove(folder))
            return;
        RefreshCodeFolders();
        SaveCodeConversation();
    }

    // ---- Project menu: per-folder setup (PROJECT.md, task limits, extra folders, run once)

    private Func<string?>? _projectMdPick; // --ui-smoke: the PROJECT.md to use, without the file dialog

    private void CodeProject_Click(object sender, RoutedEventArgs e)
    {
        if (!CodeProjectButton.IsEnabled)
            return;
        if (IsProjectShown)
            BuildProjectMenu().IsOpen = true;
        else // a regular code chat: only its extra folders
            ShowCodeFolders();
    }

    private ContextMenu BuildProjectMenu()
    {
        var menu = NewPresetMenu(CodeProjectButton);
        menu.Items.Add(PresetItem("Use a PROJECT.md…", UseProjectMd));
        menu.Items.Add(PresetItem("Edit PROJECT.md", () => EditProject_Click(this, new RoutedEventArgs()), File.Exists(Path.Combine(SelectedProjectPath(), "PROJECT.md"))));
        // No Task limits… here: the lead project run ignores task limits (only the legacy --pipeline reads them).
        menu.Items.Add(PresetItem("Folders…", () => Dispatcher.InvokeAsync(ShowCodeFolders, System.Windows.Threading.DispatcherPriority.Background)));
        menu.Items.Add(new Separator { Style = (Style)FindResource("MenuSeparator") });
        var once = PresetItem("Stop after the first finished item", () => { }); // a checkable item toggles itself before Click
        once.IsCheckable = true;
        once.IsChecked = _settings.Once;
        once.Click += (_, _) => { _settings.Once = once.IsChecked; _settings.Save(); };
        menu.Items.Add(once);
        menu.Items.Add(new Separator { Style = (Style)FindResource("MenuSeparator") });
        menu.Items.Add(PresetItem("Open run logs", () => OpenLogs_Click(this, new RoutedEventArgs())));
        menu.Items.Add(PresetItem("Copy run log", () => CopyLog_Click(this, new RoutedEventArgs())));
        return menu;
    }

    // Copies a chosen file in as the folder's PROJECT.md; an existing one is kept (Use) or moved to a backup first (Replace).
    private void UseProjectMd()
    {
        var folder = SelectedProjectPath();
        if (_chatBusy || _process is not null || folder.Length == 0 || !Directory.Exists(folder) || RefuseWorkflowRoot(folder))
            return;
        string? source;
        if (_projectMdPick is { } pick)
            source = pick();
        else
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose a PROJECT.md", Filter = "Markdown files (*.md)|*.md|All files (*.*)|*.*" };
            source = dialog.ShowDialog(this) == true ? dialog.FileName : null;
        }
        if (source is null)
            return;
        var target = Path.Combine(folder, "PROJECT.md");
        try
        {
            if (SamePath(source, target))
            {
                Toast("That is already this folder's PROJECT.md", "#F7C873");
                return;
            }
            if (string.IsNullOrWhiteSpace(File.ReadAllText(source)))
            {
                Toast("That PROJECT.md is empty", "#F7C873");
                return;
            }
            string? backup = null;
            if (File.Exists(target))
            {
                var choice = AskExistingProjectMd(target);
                if (choice == ExistingProjectMdChoice.Use)
                    Log("Using the existing PROJECT.md");
                if (choice != ExistingProjectMdChoice.Replace)
                    return;
                backup = LauncherLogic.BackupProjectMd(folder);
            }
            File.Copy(source, target);
            Log($"PROJECT.md copied from {source} into {folder}" + (backup is null ? "" : $"; previous saved as {backup}"));
            Toast(backup is null ? "PROJECT.md added" : $"PROJECT.md replaced; previous saved as {backup}");
            RefreshCodeFolder();
            RefreshPrimary();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log($"Could not use that PROJECT.md: {exception.Message}");
            Toast("Could not use that PROJECT.md", "#FF667A");
        }
    }

    // The extra-folder list lives in a hidden XAML host (CodeFoldersHost) and is lent to a dialog while it is open.
    private void ShowCodeFolders()
    {
        RefreshCodeFolders();
        CodeFoldersHost.Content = null;
        var dialog = new DialogShell(this, "Folders", CodeFoldersPanel);
        dialog.Closed += (_, _) => { ((Panel)CodeFoldersPanel.Parent).Children.Remove(CodeFoldersPanel); CodeFoldersHost.Content = CodeFoldersPanel; };
        dialog.ShowDialog();
    }

    // The Folders list: name (full path in the tooltip), access chip, remove.
    private void RefreshCodeFolders()
    {
        var hasProject = SelectedProjectPath().Length > 0;
        CodeFoldersList.Children.Clear();
        foreach (var folder in CodeExtraFolders)
        {
            var remove = new Button { Content = "×", Padding = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Remove this folder" };
            remove.SetResourceReference(StyleProperty, "GhostButton");
            remove.Click += (_, _) => RemoveCodeFolder(folder);
            var chip = new Border { Child = new TextBlock { Text = folder.Access == "write" ? "Full edit" : "Read only", FontSize = 10 }, VerticalAlignment = VerticalAlignment.Center };
            chip.SetResourceReference(StyleProperty, "Chip");
            var name = new TextBlock { Text = Path.GetFileName(folder.Path) is { Length: > 0 } n ? n : folder.Path, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center, ToolTip = folder.Path };
            DockPanel.SetDock(remove, Dock.Right);
            DockPanel.SetDock(chip, Dock.Right);
            CodeFoldersList.Children.Add(new DockPanel { Margin = new Thickness(8, 2, 0, 2), Children = { remove, chip, name } });
        }
        CodeFoldersEmpty.Text = hasProject ? "Only the project folder" : "Choose a project folder first";
        CodeFoldersEmpty.Visibility = CodeExtraFolders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AddCodeFolderButton.Visibility = hasProject ? Visibility.Visible : Visibility.Collapsed;
    }

    // Initializes the missing workflow files, then starts the normal run. The folder must already have a PROJECT.md:
    // without one nothing starts and no model is asked to write it; the user adds it (with a model, Add PROJECT.md… or the template).
    private void StartCodeProject()
    {
        if (InRemote || !IsProjectShown || _settings.WorkflowMode == "tandem") // Remote (runs are the primary's), a regular chat, Projects off or Tandem: nothing starts (before the smoke's hook, so ProjectSmoke checks it)
            return;
        if (_startProjectHook is { } hook)
        {
            hook();
            return;
        }
        if (MultiReplyOn && _turns.Any(t => t.Busy)) // Multi: a Code reply asked for the run while other replies still run
        {
            Toast("Wait for the other replies to finish, then start the run.", "#F7C873");
            return;
        }
        var folder = SelectedProjectPath();
        if (_chatBusy || _process is not null || _workflowRoot is null)
            return;
        if (folder.Length == 0 || !Directory.Exists(folder))
        {
            Toast("Choose a folder first", "#F7C873");
            return;
        }
        if (RefuseWorkflowRoot(folder))
            return;
        if (!HasProjectMd())
        {
            SetStatus("Add a PROJECT.md first", "#F7C873");
            Toast("Project not started: add a PROJECT.md to this folder (create it with a model, or Add PROJECT.md…)", "#F7C873");
            RefreshCodeFolder();
            return;
        }
        // A run keeps its folder's conversation in the sidebar (with no chat yet it would count as empty and be dropped),
        // so the project can be found again after the app closes; the run's log is in the logs folder (Log).
        if (EnsureCodeConversation(folder) && _codeConv is { Title: null } conv)
        {
            conv.Title = $"{Path.GetFileName(folder.TrimEnd('\\', '/'))} · project run";
            StoreDo(() => _store.Save(conv));
            RefreshSidebarList();
        }
        try
        {
            var copied = LauncherLogic.InitializeProject(_workflowRoot, folder, customConfigFile: LauncherLogic.EnsureWorkerConfig(_workflowRoot));
            if (copied.Length > 0)
                Log($"Added: {string.Join(", ", copied)}");
            PrefillCards();
            RefreshPrimary();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"Initialization failed: {e.Message}");
            Toast("Project not started: initialization failed", "#FF667A");
            return;
        }
        Start_Click(this, new RoutedEventArgs()); // its output streams into this conversation
        if (_process is null) // refused (a declined restart, say) or failed to start: Start_Click set the run before its first await
            Toast("PROJECT.md and the workflow files are ready, but the run was not started", "#F7C873");
    }
}
