using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace AgentOrchestrator;

// Start with Basalt / Start with Strata on an agent's Model section (Tandem.cs StartWith; spec 2026-12-08-tandem-workflow): two
// switches, at most one on, then the server's presets and Custom; Custom shows the pill's main rows (the pill's own row builders),
// its other settings taken from the pill's current choices. Saved at once, as the pill's choices are. While on, the agent's own
// model controls and Context length hide: it runs on that server (BasaltWorker/StrataWorker, the request's role_remote).
public partial class MainWindow
{
    private bool _basaltSettingsOpen = true, _strataSettingsOpen = true; // BASALT / STRATA SETTINGS expanded (this session)

    // shown: run after each change of the switches, so the page hides what the server ignores. Settings: BASALT or STRATA SETTINGS, the
    // page places it (below Context length): every row of the pill's popover (BasaltRows, StrataRows), a preset filling them, a row
    // changed by hand Custom.
    // Preset: the hidden dropdown holding the agent's preset (the server's presets, then Custom) while on, else null; the presets
    // band's Preset button lists and picks from it. Menu: that button's menu while on (ServerPresetMenu), else null.
    private (StackPanel Panel, StackPanel Settings, Func<ComboBox?> Preset, Func<ContextMenu?> Menu) StartWithPanel(RoleCard card, IReadOnlyList<UIElement> own, Action shown)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 10, 0, 6), Tag = "StartWith" };
        var section = new StackPanel { Tag = "BasaltSettings" };
        var switches = new StackPanel();
        var detail = new StackPanel { Visibility = Visibility.Collapsed };
        ComboBox? current = null;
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
                e.Visibility = w is null ? Visibility.Visible : Visibility.Collapsed;
            switches.Children[0].Visibility = own.Count > 0 && w is not null ? Visibility.Collapsed : Visibility.Visible; // the line over the first switch: the band's own line is above it
            panel.Margin = new Thickness(0, w is null ? 10 : -8, 0, 6);
            detail.Children.Clear();
            section.Children.Clear();
            section.Visibility = w is null ? Visibility.Collapsed : Visibility.Visible;
            current = null;
            showing = false;
            shown();
            if (w is null)
                return;
            var basalt = w.Kind == "basalt";
            // Preset: the server's presets, then Custom; a deleted preset stays listed while its copy is used
            var presets = (basalt ? BasaltPresetList().Select(p => p.Name) : _settings.StrataPresets.Select(p => p.Name)).Order(NaturalOrder).ToList();
            var box = new ComboBox { Tag = "StartWithPreset", MinWidth = 140, MaxWidth = 220, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            foreach (var name in presets)
                box.Items.Add(new ComboBoxItem { Content = name, Tag = name });
            if (StartOf(card.Role) is { Deleted: true, Label: var gone })
                box.Items.Add(new ComboBoxItem { Content = $"{gone} (deleted): its settings are kept", Tag = gone });
            box.Items.Add(new ComboBoxItem { Content = "Custom", Tag = "" });
            box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == w.Preset) ?? box.Items[^1];
            current = box;
            shown(); // again, the dropdown set: the presets band shows its preset
            PopoverRow(detail, box, "Preset", basalt ? "A Basalt preset, or Custom" : "A Strata preset, or Custom");
            box.SelectionChanged += (_, _) =>
            {
                var name = (string)((ComboBoxItem)box.SelectedItem).Tag;
                if (name == w.Preset)
                    return;
                SetStartWith(card.Role, w.Kind, name);
                Show();
            };
            // the header's chevron folds the rows (as the workflow prompts')
            var title = basalt ? "Basalt" : "Strata";
            section.Tag = title + "Settings";
            bool Open() => basalt ? _basaltSettingsOpen : _strataSettingsOpen;
            var header = (TextBlock)PopoverSection(section, title + " settings", form: true);
            var rows = new StackPanel { Tag = title + "SettingsRows", Visibility = Open() ? Visibility.Visible : Visibility.Collapsed };
            section.Children.Add(rows);
            void Chevron() => header.Text = (Open() ? "▾  " : "▸  ") + title.ToUpperInvariant() + " SETTINGS";
            (header.Cursor, header.Tag) = (System.Windows.Input.Cursors.Hand, title + "SettingsToggle");
            header.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;
                if (basalt)
                    _basaltSettingsOpen = !_basaltSettingsOpen;
                else
                    _strataSettingsOpen = !_strataSettingsOpen;
                rows.Visibility = Open() ? Visibility.Visible : Visibility.Collapsed;
                Chevron();
            };
            Chevron();
            if (basalt)
            {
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
            var t = Copy(StartOf(card.Role)?.Strata ?? w.Strata ?? StrataChoices());
            var (_, _, _, _, _, strataShown, wireStrata) = StrataRows(rows, t, "A model Strata has installed; Preset default starts the launch preset's own", form: true);
            // a row changed by hand: Custom, with what the rows show
            wireStrata(() =>
            {
                (w.Preset, w.Strata) = ("", strataShown(""));
                _settings.Save();
                box.SelectedItem = box.Items[^1];
            });
        }
        // The band's Preset menu while on, as its model presets': Save to the agent's preset, Save as preset…, then the server's
        // presets and Custom to pick; one of this PC's own has an overwrite and a delete button (a connected PC's Basalt presets
        // are the primary's: picked only).
        ContextMenu? Menu()
        {
            if (_settings.StartWith.GetValueOrDefault(card.Role) is not { Kind: "basalt" or "strata" } w || current is not { } box)
                return null;
            var basalt = w.Kind == "basalt";
            var editable = !basalt || _settings.ShareHost.Length == 0;
            var names = (basalt ? BasaltPresetList().Select(p => p.Name) : _settings.StrataPresets.Select(p => p.Name)).ToList();
            var menu = new ContextMenu { Placement = PlacementMode.Bottom };
            MenuItem Item(string header, Action act)
            {
                var item = new MenuItem { Header = header };
                item.Click += (_, _) => act();
                return item;
            }
            // the agent's settings now as the preset `name` (replacing one of that name), then its preset
            void Store(string name)
            {
                if (basalt)
                {
                    var p = Copy(w.Basalt ?? BasaltChoices());
                    p.Name = name;
                    var at = _settings.BasaltPresets.FindIndex(x => x.Name == name);
                    if (at >= 0)
                        _settings.BasaltPresets[at] = p;
                    else
                        _settings.BasaltPresets.Add(p);
                }
                else
                {
                    var p = Copy(w.Strata ?? StrataChoices());
                    p.Name = name;
                    var at = _settings.StrataPresets.FindIndex(x => x.Name == name);
                    if (at >= 0)
                        _settings.StrataPresets[at] = p;
                    else
                        _settings.StrataPresets.Add(p);
                }
                _settings.BasaltPresets.Sort((a, b) => NaturalOrder.Compare(a.Name, b.Name)); // kept in name order (the pills list them so too)
                _settings.StrataPresets.Sort((a, b) => NaturalOrder.Compare(a.Name, b.Name));
                _settings.Save();
                SetStartWith(card.Role, w.Kind, name);
                Show();
            }
            void Delete(string name)
            {
                if (basalt)
                {
                    _settings.BasaltPresets.RemoveAll(p => p.Name == name);
                    if (_settings.BasaltPreset == name)
                        _settings.BasaltPreset = "";
                }
                else
                {
                    _settings.StrataPresets.RemoveAll(p => p.Name == name);
                    if (_settings.StrataUserPreset == name)
                        _settings.StrataUserPreset = "";
                }
                _settings.Save();
                Show(); // the agent on it keeps its copy (StartOf: deleted)
            }
            if (editable && w.Preset.Length > 0 && names.Contains(w.Preset))
                menu.Items.Add(Item($"Save to “{w.Preset}”", () => Store(w.Preset)));
            if (editable)
                menu.Items.Add(Item("Save as preset…", () =>
                {
                    if (SidebarAsk("Save preset", $"Name this set of {(basalt ? "Basalt" : "Strata")} settings. Names sharing the part before \" | \" are one entry in the pill's Preset, their sizes on its slider.",
                            "Save", w.Preset)?.Trim() is not { Length: > 0 } name)
                        return;
                    if (names.Contains(name) && SidebarAsk("Replace preset", $"Replace the preset {name}?", "Replace") is null)
                        return;
                    Store(name);
                }));
            if (menu.Items.Count > 0)
                menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = basalt ? "BASALT PRESETS" : "STRATA PRESETS", IsEnabled = false, FontSize = 10.5 });
            foreach (var option in box.Items.OfType<ComboBoxItem>().ToList())
            {
                var name = (string)option.Tag;
                var item = new MenuItem { Header = option.Content, Tag = name, IsCheckable = true, IsChecked = option == box.SelectedItem, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                item.Click += (_, _) => box.SelectedItem = option;
                if (editable && name.Length > 0 && names.Contains(name))
                    item.Header = ServerPresetRow((string)option.Content, menu, () =>
                    {
                        if (SidebarAsk("Overwrite preset", $"Are you sure? The preset {name} gets this agent's settings now.", "Yes") is not null)
                            Store(name);
                    }, () =>
                    {
                        if (SidebarAsk("Delete preset", $"Delete the preset {name}?", "Delete") is not null)
                            Delete(name);
                    });
                menu.Items.Add(item);
            }
            return menu;
        }

        Show();
        return (panel, section, () => current, Menu);
    }

    // Names in alphanumeric order: digit runs compare as numbers ("Flash Next | 64K" before "| 128K"), the rest ignoring case.
    private static readonly IComparer<string> NaturalOrder = Comparer<string>.Create((a, b) =>
    {
        var (x, y) = (System.Text.RegularExpressions.Regex.Split(a, @"(\d+)"), System.Text.RegularExpressions.Regex.Split(b, @"(\d+)"));
        for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            var c = i % 2 == 1 && long.TryParse(x[i], out var m) && long.TryParse(y[i], out var n) ? m.CompareTo(n) : string.Compare(x[i], y[i], StringComparison.OrdinalIgnoreCase);
            if (c != 0)
                return c;
        }
        return x.Length.CompareTo(y.Length);
    });

    // A server preset's row in the band's menu, as a model preset's: its name, then overwrite and a red ✕ (each closes the menu, not
    // picking the preset).
    private Grid ServerPresetRow(string label, ContextMenu menu, Action overwrite, Action delete)
    {
        Button Glyph(string text, string tag, string tip, bool icon)
        {
            var b = new Button { Content = text, Tag = tag, ToolTip = tip, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(icon ? 14 : 4, 0, 0, 0), FontSize = icon ? 12 : 11,
                MinWidth = 0, BorderThickness = new Thickness(0), Cursor = System.Windows.Input.Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Focusable = false };
            b.SetResourceReference(FrameworkElement.StyleProperty, "GhostButton");
            b.Background = System.Windows.Media.Brushes.Transparent;
            if (icon)
                b.FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets");
            else
                b.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0x66, 0x7A));
            return b;
        }
        var save = Glyph("\uE74E", "ServerPresetOverwrite", $"Overwrite the preset {label} with this agent's settings", true);
        var remove = Glyph("\u2715", "ServerPresetDelete", $"Delete the preset {label}", false);
        save.Click += (_, e) => { e.Handled = true; menu.IsOpen = false; overwrite(); };
        remove.Click += (_, e) => { e.Handled = true; menu.IsOpen = false; delete(); };
        Grid.SetColumn(save, 1);
        Grid.SetColumn(remove, 2);
        return new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition { Width = GridLength.Auto } },
            Children = { new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, save, remove },
        };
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
            SyncCustomWorkers(); // a custom agent's model may have come from it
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
            preset ??= _settings.StrataPresets.Any(p => p.Name == _settings.StrataUserPreset) ? _settings.StrataUserPreset : "";
            var live = _settings.StrataPresets.FirstOrDefault(p => p.Name == preset);
            if (preset.Length > 0 && live is null && preset != old?.Preset)
                return "No such Strata preset";
            var t = Copy(live ?? (old?.Strata ?? StrataChoices()));
            if (preset.Length == 0)
                t.Name = "";
            _settings.StartWith[role] = new StartWith { Kind = kind, Preset = preset, Strata = t };
        }
        _settings.Save();
        SyncCustomWorkers(); // a custom agent started there has a model now (its card warning, config.json)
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
                map[card.Role] = new { base_url = url, model, api_key_env = key, timeout_seconds = 600, send_extra_body = true, server = start.Kind }; // both servers take top_k, min_p, repetition_penalty and chat_template_kwargs
            }
        return map.Count > 0 ? map : null;
    }
}
