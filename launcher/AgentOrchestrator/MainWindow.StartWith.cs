using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace AgentOrchestrator;

// Start with Basalt / Start with Strata on an agent's Model section (Tandem.cs StartWith; spec 2026-12-08-tandem-workflow): two
// switches, at most one on, then the server's presets and Custom; Custom shows the pill's main rows (the pill's own row builders),
// its other settings taken from the pill's current choices. Saved at once, as the pill's choices are. While on, the agent's own
// model controls are greyed: it runs on that server (BasaltWorker/StrataWorker, the request's role_remote).
public partial class MainWindow
{
    private bool _basaltSettingsOpen = true; // BASALT SETTINGS expanded (this session)

    // shown: run after each change of the switches, so the page hides what the server ignores. Basalt: BASALT SETTINGS, the page
    // places it (below Context length): every row of the pill's popover (BasaltRows), a preset filling them, a row changed by hand Custom.
    private (StackPanel Panel, StackPanel Basalt) StartWithPanel(RoleCard card, IReadOnlyList<UIElement> own, Action shown)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 10, 0, 6), Tag = "StartWith" };
        var section = new StackPanel { Tag = "BasaltSettings" };
        var switches = new StackPanel();
        var detail = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        panel.Children.Add(switches);
        panel.Children.Add(detail);
        var basaltOn = PopoverToggle(switches, "Start with Basalt", "This agent runs on Basalt, started with the settings below", "Runs on Basalt with these settings", false);
        var strataOn = PopoverToggle(switches, "Start with Strata", "This agent runs on Strata, started with the settings below", "Runs on Strata with these settings", false);
        (basaltOn.Tag, strataOn.Tag) = ("StartWithBasalt", "StartWithStrata");
        var showing = false;

        void Turn(string kind, bool on)
        {
            if (showing)
                return;
            SetStartWith(card.Role, on ? kind : "", null);
            Show();
        }
        basaltOn.Click += (_, _) => Turn("basalt", basaltOn.IsChecked == true);
        strataOn.Click += (_, _) => Turn("strata", strataOn.IsChecked == true);

        void Show()
        {
            showing = true;
            var w = _settings.StartWith.GetValueOrDefault(card.Role) is { Kind: "basalt" or "strata" } on ? on : null;
            basaltOn.IsChecked = w?.Kind == "basalt";
            strataOn.IsChecked = w?.Kind == "strata";
            foreach (var e in own)
                (e.IsEnabled, e.Opacity) = (w is null, w is null ? 1 : 0.45);
            detail.Children.Clear();
            section.Children.Clear();
            section.Visibility = w?.Kind == "basalt" ? Visibility.Visible : Visibility.Collapsed;
            showing = false;
            shown();
            if (w is null)
                return;
            var basalt = w.Kind == "basalt";
            // Preset: the server's presets, then Custom; a deleted preset stays listed while its copy is used
            var presets = basalt ? BasaltPresetList().Select(p => p.Name).ToList() : _settings.StrataPresets.Select(p => p.Name).ToList();
            var box = new ComboBox { Tag = "StartWithPreset", MinWidth = 140, MaxWidth = 220, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            foreach (var name in presets)
                box.Items.Add(new ComboBoxItem { Content = name, Tag = name });
            if (StartOf(card.Role) is { Deleted: true, Label: var gone })
                box.Items.Add(new ComboBoxItem { Content = $"{gone} (deleted): its settings are kept", Tag = gone });
            box.Items.Add(new ComboBoxItem { Content = "Custom", Tag = "" });
            box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == w.Preset) ?? box.Items[^1];
            PopoverRow(detail, box, "Preset", basalt ? "A Basalt preset, or Custom" : "A Strata preset, or Custom");
            box.SelectionChanged += (_, _) =>
            {
                var name = (string)((ComboBoxItem)box.SelectedItem).Tag;
                if (name == w.Preset)
                    return;
                SetStartWith(card.Role, w.Kind, name);
                Show();
            };
            if (basalt)
            {
                // the header's chevron folds the rows (as the workflow prompts')
                var header = (TextBlock)PopoverSection(section, "Basalt settings", form: true);
                var rows = new StackPanel { Tag = "BasaltSettingsRows", Visibility = _basaltSettingsOpen ? Visibility.Visible : Visibility.Collapsed };
                section.Children.Add(rows);
                void Chevron() => header.Text = (_basaltSettingsOpen ? "▾  " : "▸  ") + "BASALT SETTINGS";
                (header.Cursor, header.Tag) = (System.Windows.Input.Cursors.Hand, "BasaltSettingsToggle");
                header.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    _basaltSettingsOpen = !_basaltSettingsOpen;
                    rows.Visibility = _basaltSettingsOpen ? Visibility.Visible : Visibility.Collapsed;
                    Chevron();
                };
                Chevron();
                // the preset's settings while it exists, else the kept copy
                var b = Copy(StartOf(card.Role)?.Basalt ?? w.Basalt ?? BasaltChoices());
                var packs = BasaltPackList();
                var (_, _, _, _, _, shownRows, wire) = BasaltRows(rows, [.. packs.Concat(packs.Contains(b.Pack, StringComparer.OrdinalIgnoreCase) || b.Pack.Length == 0 ? [] : [b.Pack])],
                    "A .basalt model", b, form: true);
                // a row changed by hand: Custom, with what the rows show
                wire(() =>
                {
                    (w.Preset, w.Basalt) = ("", shownRows(""));
                    _settings.Save();
                    box.SelectedItem = box.Items[^1];
                }, () => w.Preset.Length == 0);
                return;
            }
            if (w.Preset.Length > 0)
                return;
            {
                var t = w.Strata ??= StrataChoices();
                t.Name = "";
                var model = new ComboBox { Tag = "StartWithModel", MinWidth = 140, MaxWidth = 190, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
                model.Items.Add(new ComboBoxItem { Content = "The launch preset's", Tag = "", IsSelected = t.Model.Length == 0 });
                foreach (var (value, name) in _strataModels.Concat(t.Model.Length > 0 && _strataModels.All(m => m.Value != t.Model) ? [(t.Model, t.Model)] : []))
                    model.Items.Add(new ComboBoxItem { Content = name, Tag = value, IsSelected = value == t.Model });
                PopoverRow(detail, model, "Model", "A model Strata has installed");
                var vision = PopoverToggle(detail, "Vision", "On: pictures are read when sent", "Off: text only", t.Vision);
                var projection = PopoverToggle(detail, "Projection", "On: the refusal projection", "Off", t.Projection);
                var context = PopoverContext(detail, t.Context);
                void Changed()
                {
                    (t.Model, t.Vision, t.Projection, t.Context) = ((string)((ComboBoxItem)model.SelectedItem).Tag, vision.IsChecked == true, projection.IsChecked == true,
                        (int)((ComboBoxItem)context.SelectedItem).Tag);
                    _settings.Save();
                }
                model.SelectionChanged += (_, _) => Changed();
                vision.Click += (_, _) => Changed();
                projection.Click += (_, _) => Changed();
                context.SelectionChanged += (_, _) => Changed();
            }
        }
        Show();
        return (panel, section);
    }

    // An agent's Start with, from the switches or the phone. kind "": off. preset null: the pill's chosen preset when it has one, else
    // Custom with the pill's choices; "": Custom (from the agent's settings so far, else the pill's); a name: that preset, or the
    // agent's own deleted one (its copy). Null when saved, else why not.
    internal string? SetStartWith(string role, string kind, string? preset)
    {
        if (kind == "")
        {
            _settings.StartWith.Remove(role);
            _settings.Save();
            return null;
        }
        if (kind is not ("basalt" or "strata"))
            return "Start with takes basalt, strata or nothing";
        var old = _settings.StartWith.GetValueOrDefault(role) is { } o && o.Kind == kind ? o : null;
        if (kind == "basalt")
        {
            preset ??= BasaltPresetNamed(BasaltPresetList(), _settings.BasaltPreset)?.Name ?? "";
            var live = BasaltPresetNamed(BasaltPresetList(), preset);
            if (preset.Length > 0 && live is null && preset != old?.Preset)
                return "No such Basalt preset";
            var b = Copy(live ?? (old?.Basalt ?? BasaltChoices(_settings.BasaltPack)));
            if (preset.Length == 0)
                b.Name = "";
            _settings.StartWith[role] = new StartWith { Kind = kind, Preset = preset, Basalt = b };
        }
        else
        {
            preset ??= _settings.StrataPresets.Any(p => p.Name == _settings.StrataPreset) ? _settings.StrataPreset : "";
            var live = _settings.StrataPresets.FirstOrDefault(p => p.Name == preset);
            if (preset.Length > 0 && live is null && preset != old?.Preset)
                return "No such Strata preset";
            var t = Copy(live ?? (old?.Strata ?? StrataChoices()));
            if (preset.Length == 0)
                t.Name = "";
            _settings.StartWith[role] = new StartWith { Kind = kind, Preset = preset, Strata = t };
        }
        _settings.Save();
        return null;
    }

    private static T Copy<T>(T value) where T : class => System.Text.Json.JsonSerializer.Deserialize<T>(System.Text.Json.JsonSerializer.Serialize(value))!;

    // The request's "role_remote": each agent set to Start with, pointed at that server (as the Basalt and Strata agents are), so
    // the engine talks to it whatever the agent's own model settings say.
    private Dictionary<string, object>? RoleRemoteRequest()
    {
        var map = new Dictionary<string, object>();
        foreach (var card in _cards)
            if (StartOf(card.Role) is { } start)
            {
                var basalt = start.Kind == "basalt";
                var (url, key) = _settings.ShareHost.Length > 0
                    ? (ModelShare.ImagesUrl(_settings.ShareHost) + (basalt ? Basalt.Prefix : Strata.Prefix).TrimEnd('/'), ModelShare.KeyEnv)
                    : basalt ? ($"http://127.0.0.1:{_settings.BasaltPort}/v1", Basalt.KeyEnv) : ($"http://127.0.0.1:{_strataPort}/v1", Strata.KeyEnv);
                var model = basalt ? (_basaltState != "off" && start.Basalt!.Pack.Equals(_basaltPack, StringComparison.OrdinalIgnoreCase) && _basaltModel.Length > 0 ? _basaltModel : Basalt.PackName(start.Basalt!.Pack))
                    : start.Strata!.Model.Length > 0 ? start.Strata.Model : _strataModel.Length > 0 ? _strataModel : Strata.DefaultModel;
                map[card.Role] = new { base_url = url, model, api_key_env = key, timeout_seconds = 600 };
            }
        return map.Count > 0 ? map : null;
    }
}
