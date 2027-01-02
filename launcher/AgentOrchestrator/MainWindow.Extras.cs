using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;

namespace AgentOrchestrator;

// The composer's Search / Tools toggles, shared by the Chat and Code views, and the skills sent (the Skills page sets them). Each message sends them in its
// request (LauncherLogic.Extras); orchestrator.py turns them into tools.
public partial class MainWindow
{
    // initProject: also the init-projMD skill, for a Code conversation "Create PROJECT.md with a model…" started.
    // message: also every skill it names as "/name" or "$name" (skill completion), switched on or not.
    private LauncherLogic.Extras CurrentExtras(bool initProject = false, string? message = null) =>
        new(_settings.UseSearch, _settings.UseTools,
            AllSkills().Where(s => HasSkill(s) || InvokesSkill(message, s.Name) ||
                initProject && Path.GetFileName(s.Folder).Equals(InitProjectSkill, StringComparison.OrdinalIgnoreCase))
                .Select(s => s.Folder).ToList(), Vision: _settings.UseVision, Emoji: _settings.Emoji, RepeatGuard: _settings.RepeatGuard,
            Computer: _settings.ComputerUse ? _settings.ComputerApps.Select(ComputerLogic.AppName).ToList() : [],
            ImageGen: (_settings.ChatImage.SharedModel.Length == 0 || _settings.ShareHost.Length > 0) // the primary PC's: only while connected
                ? AgentOrchestrator.ImageGen.ChatRequest(_settings.ChatImage, _settings.ImageKeepBoth) : null,
            VideoGen: _settings.VideoGen.ChatsCanMakeVideos && VideoSourceReady(out _) ? new(_settings.VideoGen.Seconds, _settings.VideoGen.Fps, _settings.VideoGen.SplitShots && !VideoOnPrimary, WriterWire(ShotPlannerRole()), VideoGen.ShortName(_settings.VideoGen.Model), ChatsFilm) : null);

    // The user's skills (AppSettings.SkillsRoot) and the ones bundled with the app (<workflow root>\skills).
    private List<LauncherLogic.Skill> AllSkills() =>
        LauncherLogic.ListSkills(AppSettings.SkillsRoot, _workflowRoot is null ? null : Path.Combine(_workflowRoot, "skills"));

    private void RefreshExtras()
    {
        foreach (var (search, tools) in new[] { (ChatSearchToggle, ChatToolsToggle), (CodeSearchToggle, CodeToolsToggle) })
        {
            search.IsChecked = _settings.UseSearch;
            (search == ChatSearchToggle ? ChatVisionToggle : CodeVisionToggle).IsChecked = _settings.UseVision;
            tools.IsChecked = _settings.UseTools;
        }
        ChatResearchToggle.IsChecked = _settings.UseResearch;
        RefreshImageChip();
        RefreshVision();
        ShowRemoteComposer(); // a remote chat's chips are the primary's
    }

    // The missing-tool prompt's grants. A tool's plain name, as the engine's TOOL_PLAIN (any other: its name, spaced).
    internal static string ToolPlain(string tool) => tool switch
    {
        "generate_image" => "making pictures", "generate_video" => "making videos", "browser" => "the browser", "computer" => "computer control", "delegate" => "handing work to other workers",
        _ => tool.Replace('_', ' '),
    };

    // The open Chat and Code conversations' granted tools as chips in their composer's row, each lit; a click turns it off.
    private void RefreshGrantedChips()
    {
        foreach (var (row, conv) in new[] { (ChatChipRow, _chatConv), (CodeChipRow, _codeConv) })
        {
            if (row is null) // before the window's controls exist
                continue;
            foreach (var old in row.Children.OfType<FrameworkElement>().Where(x => x.Tag is "granted").ToList())
                row.Children.Remove(old);
            foreach (var tool in conv?.GrantedTools ?? [])
                row.Children.Add(GrantedChip(ToolPlain(tool), "Turned on for this conversation", () => Ungrant(conv!, tool)));
        }
        ShowRemoteComposer();
    }

    private ToggleButton GrantedChip(string name, string on, Action off)
    {
        var chip = new ToggleButton { Content = name + "  ✕", IsChecked = true, Tag = "granted", ToolTip = $"{on}. Click to turn {name} off from the next message." };
        chip.SetResourceReference(StyleProperty, "ChipToggle");
        System.Windows.Automation.AutomationProperties.SetName(chip, "Turn off " + name);
        chip.Click += (_, _) => off();
        return chip;
    }

    // Removes a grant from the conversation and saves it: its next turn goes without the tool. False: it had none.
    private bool Ungrant(ConversationStore.Conversation c, string tool)
    {
        if (c.GrantedTools?.Remove(tool) != true)
            return false;
        StoreDo(() => _store.Save(c));
        RefreshGrantedChips();
        return true;
    }

    private void ExtraToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_remote is not null && ChatChipRow.Children.Contains((UIElement)sender)) // the primary's, never this PC's settings
        {
            SetRemoteComposer(new JsonObject { [(string)((FrameworkElement)sender).Tag] = ((ToggleButton)sender).IsChecked == true });
            return;
        }
        var on = ((ToggleButton)sender).IsChecked == true;
        switch (((FrameworkElement)sender).Tag as string)
        {
            case "search":
                _settings.UseSearch = on;
                break;
            case "research": // Research searches the web: turning it on turns Search on too
                _settings.UseResearch = on;
                _settings.UseSearch |= on;
                break;
            case "vision":
                _settings.UseVision = on;
                break;
            default:
                _settings.UseTools = on;
                break;
        }
        _settings.Save();
        RefreshExtras();
    }

    // The Vision switches turn grey, with a tip saying why, while the model a message goes to cannot see: Chat's target, or
    // Code's lead (MAIN). Read off the UI thread (the Hugging Face cache may be large); only the latest read applies.
    private int _visionRead;

    private async void RefreshVision()
    {
        if (_chat is null || _workflowRoot is null)
            return;
        var mine = ++_visionRead;
        var (folder, hub) = (_settings.ModelsFolder ?? "", LauncherLogic.HubCache());
        var leads = new[] { ChatTarget(), CardFor("planner") };
        var loads = leads.Select(card => card is null ? null : VisionLoad(card)).ToArray();
        var seeing = await Task.Run(() => loads.Select(load => LauncherLogic.CanSee(load, folder, hub)).ToArray());
        if (mine != _visionRead)
            return;
        // An agent set to Start with Basalt or Strata sees by that start's Vision switch, not its own model's
        for (var i = 0; i < leads.Length; i++)
            if (leads[i] is { } lead && StartOf(lead.Role) is { } start)
                seeing[i] = start.Basalt?.Vision ?? start.Strata?.Vision ?? seeing[i];
        foreach (var (toggle, sees) in new[] { (ChatVisionToggle, seeing[0]), (CodeVisionToggle, seeing[1]) })
        {
            toggle.IsEnabled = sees;
            toggle.ToolTip = sees ? "Send attached images and browser screenshots to the model" : "Vision is not supported for the selected model(s).";
        }
        FollowLeadVision(leads[0]?.Role ?? "", seeing[0]);
        ShowRemoteComposer();
    }

    // The message box's Vision follows the Lead's own vision setting: set to it whenever the Lead or its setting changes; a click
    // between changes still turns it on or off for the turns after.
    private string? _visionFollowed;

    private void FollowLeadVision(string lead, bool sees)
    {
        var key = $"{lead}|{sees}";
        if (key == _visionFollowed)
            return;
        _visionFollowed = key;
        if (_settings.UseVision == sees)
            return;
        _settings.UseVision = sees;
        _settings.Save();
        ChatVisionToggle.IsChecked = CodeVisionToggle.IsChecked = sees;
    }

    // The auto_load a card's model loads with (a custom worker's from its settings), or null for a remote role or none.
    private JsonObject? VisionLoad(RoleCard card)
    {
        if (card.IsCustom)
            return card.Config.ModelPath is { } path ? new JsonObject { ["model_path"] = path, ["gguf_variant"] = card.Config.ModelVariant, ["gguf_file"] = card.Config.GgufFile } : null;
        try
        {
            var roles = JsonNode.Parse(File.ReadAllText(ActiveConfigPath()))?["roles"] as JsonObject;
            var role = LauncherLogic.FollowsLead(card.Role, roles) ? "planner" : ConfigRole(card.Role);
            return roles?[role]?["auto_load"]?.DeepClone() as JsonObject;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException) { return null; }
    }

    // ---- thinking effort: one choice (_settings.ChatEffort) for Chat and Code, sent only when the model it reaches thinks

    private static readonly (string Value, string Label)[] Efforts =
        [("", "Default"), ("off", "Off (no thinking)"), ("minimal", "Minimal"), ("low", "Low"), ("medium", "Medium"), ("high", "High"), ("xhigh", "Extra high"), ("max", "Max")];
    private static readonly string[] AnyEfforts = ["off", "low", "medium", "high", "xhigh", "max"]; // a remote API, or a template that could not be read

    // The effort levels a worker's model takes besides Default (empty: it does not think), from the model saved in the active
    // config.json (roles[role] for a built-in worker, its custom_workers entry for a custom one), loaded or not: the GGUF's
    // chat template when it can be read (LauncherLogic.EffortLevels), else IsThinkingModel and every level.
    private string[] EffortLevels(RoleCard? card) => EffortInfo(card).Levels;

    // The levels, and the level Default resolves to (the template's reasoning_effort|default(...), LauncherLogic.EffortDefault;
    // null for a remote API, an unreadable template or one that sets none).
    private (string[] Levels, string? Default) EffortInfo(RoleCard? card)
    {
        if (card is null)
            return ([], null);
        // a worker on Basalt: the pack it starts (its own Start with pack, else the running or default one) carries its own
        // template, or Basalt renders the model's format in code (Basalt.CodeEfforts); Off is reasoning_effort "none" there
        var pack = BasaltWorker(card.Role) ? new[] { StartOf(card.Role)?.Basalt?.Pack ?? "", _basaltPack, _settings.BasaltPack }.FirstOrDefault(p => p.Length > 0) : null;
        if (pack is not null && Basalt.PackTemplate(pack) is null && Basalt.CodeEfforts(Basalt.PackArch(pack)) is { } code)
            return code;
        if (pack is not null && Basalt.PackTemplate(pack) is { } packTemplate)
        {
            var levels = LauncherLogic.EffortLevels(packTemplate)!.ToList();
            if (!levels.Contains("off") && packTemplate.Contains("\"none\"", StringComparison.Ordinal))
                levels.Insert(0, "off");
            return ([.. levels], LauncherLogic.EffortDefault(packTemplate));
        }
        // a worker on Strata with a picked model: Strata reads that family's efforts itself (Strata.Efforts)
        if (StrataWorker(card.Role) && Strata.Efforts((StartOf(card.Role)?.Strata ?? StrataChoices()).Model) is { } strata)
            return strata;
        JsonObject? entry = null;
        try
        {
            var path = ActiveConfigPath();
            if (File.Exists(path))
            {
                var root = JsonNode.Parse(File.ReadAllText(path));
                entry = card.IsCustom
                    ? root?["custom_workers"]?.AsArray().OfType<JsonObject>().FirstOrDefault(w => w["id"]?.ToString() == card.Role)
                    : root?["roles"]?[ConfigRole(card.Role)] as JsonObject; // a not-added role runs as the planner
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        if (LauncherLogic.IsRemote(entry)) // a remote API decides for itself (and ignores a level its model lacks); names say little there
            return (AnyEfforts, null);
        // a custom worker is written to config.json only when a run starts: until then its own settings name the model
        var load = entry?["auto_load"] as JsonObject ?? VisionLoad(card);
        var folder = _settings.ModelsFolder ?? "";
        if (!LauncherLogic.IsThinkingModel(entry?["model"]?.ToString() ?? load?["model_path"]?.ToString() ?? card.Config.ModelPath ?? card.ModelName, load, folder))
            return ([], null);
        var template = LauncherLogic.ReadGgufChatTemplate(LauncherLogic.ResolveGguf(load, folder, LauncherLogic.HubCache()));
        return (LauncherLogic.EffortLevels(template) is { Length: > 0 } own ? own : AnyEfforts, LauncherLogic.EffortDefault(template));
    }

    private bool Thinks(RoleCard? card) => EffortLevels(card).Length > 0;

    // The effort a request carries: the chosen one when the target worker's model takes it, else "" (the model's default).
    private string EffortFor(RoleCard? card) => _settings.ChatEffort is { Length: > 0 } chosen && EffortLevels(card).Contains(chosen) ? chosen : "";

    private static string EffortLabel(string value) => Efforts.FirstOrDefault(e => e.Value == value).Label ?? "Default";

    private static string EffortChip(string value) => $"Effort: {EffortLabel(value).Split(" (")[0]}  ▾"; // "Off", "Extra high"

    // The menu's choices for a model taking `levels`: Default, then those levels in Efforts' order.
    private static IEnumerable<(string Value, string Label)> EffortChoices(string[] levels) => Efforts.Where(e => e.Value.Length == 0 || levels.Contains(e.Value));

    // A remote API (or an unreadable template) is offered Extra high between High and Max, and a saved Extra high survives
    // settings.json and labels the chip in full.
    internal static void EffortSelfTest()
    {
        if (string.Join(",", EffortChoices(AnyEfforts).Select(e => e.Label)) != "Default,Off (no thinking),Low,Medium,High,Extra high,Max" ||
            AppSettings.Parse(JsonSerializer.Serialize(new AppSettings { ChatEffort = "xhigh" })).ChatEffort != "xhigh" ||
            EffortChip("xhigh") != "Effort: Extra high  ▾" || EffortChip("off") != "Effort: Off  ▾" || EffortChip("") != "Effort: Default  ▾")
            throw new InvalidOperationException("Effort menu: Extra high missing or not kept");
    }

    // The worker the box talks to and its saved model ("Lead · Qwen3.8 27B"), loaded or not.
    private string EffortTarget(RoleCard card) => $"{ChatName(card, card.Role)} · {card.ModelName}";

    private void RefreshEffort()
    {
        if (_chat is null)
            return; // before InitChat
        foreach (var (chip, card) in new[] { (ChatEffortChip, ChatTarget()), (CodeEffortChip, CodeTarget()) })
        {
            var levels = EffortLevels(card);
            var sent = EffortFor(card);
            chip.Content = EffortChip(sent);
            chip.IsEnabled = levels.Length > 0;
            chip.ToolTip = levels.Length == 0 ? "This model doesn't think"
                : $"How much {EffortTarget(card!)} thinks before it answers" +
                  (sent != _settings.ChatEffort ? $" ({EffortLabel(_settings.ChatEffort)} is not one of its levels: it gets Default)" : "");
        }
        ShowRemoteComposer();
    }

    private void Effort_Click(object sender, RoutedEventArgs e) =>
        (sender == ChatEffortChip && _remote is { } r ? ChatEffortChip.ContextMenu = RemoteComposerMenu(ChatEffortChip, "effort", EffortChoices(RemoteEfforts(r.Composer)))
            : BuildEffortMenu((FrameworkElement)sender)).IsOpen = true;

    // Only the levels the target's saved model takes, under a line naming it.
    private ContextMenu BuildEffortMenu(FrameworkElement target)
    {
        var menu = NewPresetMenu(target);
        menu.Placement = PlacementMode.Top;
        var card = target == CodeEffortChip ? CodeTarget() : ChatTarget();
        var (levels, fallback) = EffortInfo(card);
        if (card is not null)
        {
            var heading = new TextBlock { Text = EffortTarget(card), FontSize = 11, Margin = new Thickness(8, 4, 8, 4), Tag = "EffortTarget" };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            menu.Items.Add(heading);
            menu.Items.Add(new Separator());
        }
        var sent = EffortFor(card);
        foreach (var (value, label) in EffortChoices(levels))
        {
            var item = PresetItem(label, () =>
            {
                _settings.ChatEffort = value;
                _settings.Save();
                RefreshEffort();
            });
            item.IsChecked = value == sent;
            if (value.Length == 0 && fallback is not null) // what Default really is: "Default (Extra high)", the level in grey
            {
                var header = new TextBlock();
                header.Inlines.Add(new Run(label));
                var resolved = new Run($"  ({EffortLabel(fallback)})");
                resolved.SetResourceReference(TextElement.ForegroundProperty, "Muted");
                header.Inlines.Add(resolved);
                (item.Header, item.Tag) = (header, label);
                item.ToolTip = $"Sends no effort: this model's template then uses {EffortLabel(fallback)}";
            }
            menu.Items.Add(item);
        }
        return menu;
    }

    // Skill keys are folder names, so they compare like Windows paths: ignoring case. The user's skills are on when listed in
    // Skills; the bundled ones are on unless listed in SkillsOff, so every skill the app ships starts on.
    private bool HasSkill(LauncherLogic.Skill skill) => skill.BuiltIn
        ? !_settings.SkillsOff.Contains(Path.GetFileName(skill.Folder), StringComparer.OrdinalIgnoreCase)
        : _settings.Skills.Contains(Path.GetFileName(skill.Folder), StringComparer.OrdinalIgnoreCase);

    private void SetSkill(string key, bool on, bool builtIn = false)
    {
        var list = builtIn ? _settings.SkillsOff : _settings.Skills;
        list.RemoveAll(s => string.Equals(s, key, StringComparison.OrdinalIgnoreCase));
        if (on != builtIn) // a user skill turned on, or a bundled one turned off
            list.Add(key);
        _settings.Save();
        RefreshExtras();
    }

    // Creates <skills>\<name>\SKILL.md from a template, turns it on and opens it for editing.
    private void NewSkill()
    {
        if (SkillsReadOnly)
        {
            Toast(SkillsOfflineWhy, "#F7C873");
            return;
        }
        if (SidebarAsk("New skill", "Name the skill. Its SKILL.md opens so you can write when to use it and its instructions.", "Create", "") is not { } raw)
            return;
        var name = raw.Trim();
        var folder = Path.Combine(AppSettings.SkillsRoot, name);
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.')) // Windows drops a trailing dot
        {
            Toast("A skill name can't contain \\ / : * ? \" < > | or end with a dot", "#F7C873");
            return;
        }
        if (Directory.Exists(folder))
        {
            Toast("A skill with that name already exists", "#F7C873");
            return;
        }
        var file = Path.Combine(folder, "SKILL.md");
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(file, $"---\nname: {name}\ndescription: When to use this skill, in one sentence.\n---\n\n# {name}\n\n" +
                "Step-by-step instructions the model follows when it uses this skill.\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Toast($"Could not create the skill: {e.Message}", "#FF667A");
            return;
        }
        SetSkill(name, true);
        if (SkillsView.Visibility == Visibility.Visible)
            RenderSkillsPage();
        _ = SyncSkillsAsync(); // to the primary PC (MainWindow.SkillSync.cs); later edits in the editor go on the next sync
        if (_codeChoice is null) // not under --ui-smoke
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
    }
}
