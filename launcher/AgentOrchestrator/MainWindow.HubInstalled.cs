using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Fit = AgentOrchestrator.HubLogic.Fit;

namespace AgentOrchestrator;

// The Model Hub's Installed view (the Browse | Installed switch): every model on this PC in the Models folders, the hub's
// Save to, the Images page's folder, the image models folder and the Hugging Face cache. Chat GGUFs as the model picker
// finds them (a split model is one row, its parts summed); image models (ImageGen.ScanFolder) with their parts. A name
// filter, an All/Chat/Image filter, each folder's total and the grand total.
public partial class MainWindow
{
    // Role: Model, Text encoder, LoRA, VAE...; InUse: the Images page runs with this file; Shared: another installed image
    // model lists it too. A chat model's parts are its split files.
    internal sealed record HubInstalledPart(string Role, string Path, long Bytes, bool InUse, bool Shared);
    internal sealed record HubInstalledModel(string Name, bool Image, string Path, long Bytes, List<HubInstalledPart> Parts);
    internal sealed record HubInstalledScan(List<HubInstalledModel> Models, List<(string Folder, long Bytes)> Folders, long Total);

    private Task<HubInstalledScan> _hubInstalled = Task.FromResult(new HubInstalledScan([], [], 0));
    private bool _hubShowInstalled;
    private string _hubInstalledKind = "All";
    private readonly HashSet<string> _hubExpanded = new(StringComparer.OrdinalIgnoreCase);
    private UIElement[] _hubBrowseOnly = [];
    private FrameworkElement _hubInstalledHost = new Border();
    private TextBox _hubInstalledFilter = new();
    private StackPanel _hubInstalledRows = new(), _hubInstalledTotals = new(), _hubInstalledKinds = new();
    private Button _hubModeBrowse = new(), _hubModeInstalled = new();

    private static readonly Regex HubSplitPart = new(@"-\d{5}-of-(\d{5})\.gguf$", RegexOptions.IgnoreCase);

    // The installed models under these folders and the cache. An image model's parts: for each of its recipe's files, those
    // ImageGen.Choices finds (nearest the model first), else the file of that name beside it or where Paths would take it
    // (a tokenizer.json is not a scanned kind). In use: the parts of the Images page's model as it runs (its picks, its Turbo
    // switch). A GGUF in an image model's own folder (its encoder) is that model's part, not a chat model.
    internal static HubInstalledScan HubScanInstalled(string[] folders, string hubCache, string modelsRoot, ImageSettings images,
        IReadOnlyDictionary<string, Dictionary<string, string>> picks, ISet<string> loraOff)
    {
        // a cache snapshot's file may be a link to its blob
        static long Size(string p) { try { var f = new FileInfo(p); return (f.ResolveLinkTarget(true) as FileInfo ?? f).Length; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; } }
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        static string Full(string p) => Path.GetFullPath(p).TrimEnd('\\');
        var roots = folders.Append(hubCache).Where(f => f.Length > 0 && Directory.Exists(f)).Select(Full).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var (found, files) = ImageGen.ScanFolder(roots);
        var local = found.FirstOrDefault(m => images.LocalModel.Length > 0 && Same(m.Path, images.LocalModel));
        var running = local?.Recipe ?? ImageGen.Recipe(images.RecipeId);
        var inUse = ImageGen.Paths(running.Turbo(!loraOff.Contains(running.Id)), local?.Path ?? "", files, modelsRoot, picks.GetValueOrDefault(running.Id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var imageParts = found.Select(m =>
        {
            var paths = ImageGen.Paths(m.Recipe, m.Path, files, modelsRoot, picks.GetValueOrDefault(m.Recipe.Id));
            var own = Path.GetDirectoryName(m.Path)!;
            List<(string Role, string Path)> list = [("Model", m.Path)];
            for (var i = 1; i < m.Recipe.Files.Length; i++)
            {
                var f = m.Recipe.Files[i];
                var choices = ImageGen.Choices(f, m.Path, files);
                if (choices.Count == 0)
                    choices = [.. new[] { Path.Combine(own, Path.GetFileName(f.Path)), paths[i] }.Where(File.Exists).Take(1)];
                list.AddRange(choices.Select(p => (HubPartRole(f), p)));
            }
            return (Model: m, Parts: list);
        }).ToList();
        var models = imageParts.Select(x => new HubInstalledModel(Path.GetFileNameWithoutExtension(x.Model.Path), true, x.Model.Path, Size(x.Model.Path),
            [.. x.Parts.Select(p => new HubInstalledPart(p.Role, p.Path, Size(p.Path), inUse.Contains(p.Path),
                p.Role != "Model" && imageParts.Any(o => o.Model != x.Model && o.Parts.Any(q => Same(q.Path, p.Path)))))])).ToList();

        var taken = imageParts.SelectMany(x => x.Parts.Where(p => Same(Path.GetDirectoryName(p.Path)!, Path.GetDirectoryName(x.Model.Path)!)).Select(p => p.Path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var g in LauncherLogic.FindLocalGgufs(LauncherLogic.JoinModelFolders(roots.Where(r => !Same(r, Full(hubCache)))), hubCache).DistinctBy(g => g.File, StringComparer.OrdinalIgnoreCase))
        {
            if (taken.Contains(g.File))
                continue;
            var name = Path.GetFileName(g.File);
            List<string> split = HubSplitPart.IsMatch(name) ? [.. Directory.EnumerateFiles(Path.GetDirectoryName(g.File)!, HubSplitPart.Replace(name, "-*-of-$1.gguf")).Order()] : [g.File];
            models.Add(new(HubSplitPart.Replace(name, ".gguf")[..^5], false, g.File, split.Sum(Size), [.. split.Select(p => new HubInstalledPart("Part", p, Size(p), false, false))]));
        }
        models = [.. models.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)];

        // a file under two folders (one inside the other) counts in both folders' totals, once in the grand total
        var all = models.SelectMany(m => m.Parts).DistinctBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToList();
        var perFolder = roots.Select(r => (Folder: r, Bytes: all.Where(p => p.Path.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase)).Sum(p => p.Bytes))).Where(f => f.Bytes > 0).ToList();
        return new(models, perFolder, all.Sum(p => p.Bytes));
    }

    // "Browse | Installed · N" above the search row.
    private FrameworkElement HubModeSwitch()
    {
        Button Segment(string tag, string text, bool installed)
        {
            var b = new Button { Tag = tag, Content = text, Style = (Style)FindResource("GhostButton"), Height = 28, Padding = new Thickness(14, 0, 14, 0), FontSize = 12.5 };
            b.Click += (_, _) => HubMode(installed);
            return b;
        }
        (_hubModeBrowse, _hubModeInstalled) = (Segment("HubModeBrowse", "Browse", false), Segment("HubModeInstalled", "Installed", true));
        var segments = new Border
        {
            Padding = new Thickness(3), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { _hubModeBrowse, _hubModeInstalled } },
        };
        segments.SetResourceReference(Border.BackgroundProperty, "Card");
        segments.SetResourceReference(Border.BorderBrushProperty, "ControlBorder");
        return segments;
    }

    private static void HubSegmentOn(Button b, bool on)
    {
        b.SetResourceReference(BackgroundProperty, on ? "Hover" : "Card");
        b.SetResourceReference(ForegroundProperty, on ? "TextPrimary" : "Muted");
    }

    // Browse (search, results, detail) or Installed (rescanned each time it is shown).
    private void HubMode(bool installed)
    {
        _hubShowInstalled = installed;
        HubSegmentOn(_hubModeBrowse, !installed);
        HubSegmentOn(_hubModeInstalled, installed);
        foreach (var e in _hubBrowseOnly)
            e.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        _hubInstalledHost.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        if (installed)
            HubRescanInstalled();
    }

    // Scans off the UI thread; the switch's count and the list follow.
    private void HubRescanInstalled()
    {
        string[] folders = [.. LauncherLogic.ModelFolders(_settings.ModelsFolder), _settings.HubDownloadFolder, ImageModelsFolder, ImageGen.ModelsRoot];
        var (cache, images, picks, off) = (LauncherLogic.HubCache(), _settings.ImageGen, new Dictionary<string, Dictionary<string, string>>(_settings.ImageParts), _settings.ImageLoraOff.ToHashSet());
        _hubInstalled = Task.Run(() =>
        {
            try { return HubScanInstalled(folders, cache, ImageGen.ModelsRoot, images, picks, off); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new HubInstalledScan([], [], 0); }
        });
        _hubInstalled.ContinueWith(t =>
        {
            _hubModeInstalled.Content = $"Installed · {t.Result.Models.Count}";
            HubShowInstalled();
        }, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.FromCurrentSynchronizationContext());
    }

    // The Installed view: the filter box and kind buttons over a card with the rows and the folders' totals.
    private FrameworkElement BuildHubInstalled()
    {
        _hubInstalledFilter = new TextBox { Tag = "HubInstalledFilter", Height = 34, Padding = new Thickness(12, 0, 12, 0), VerticalContentAlignment = VerticalAlignment.Center };
        var hint = RemoteMuted("Filter installed models");
        (hint.IsHitTestVisible, hint.VerticalAlignment, hint.Margin) = (false, VerticalAlignment.Center, new Thickness(27, 0, 0, 0));
        _hubInstalledFilter.TextChanged += (_, _) =>
        {
            hint.Visibility = _hubInstalledFilter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            HubShowInstalled();
        };
        _hubInstalledKinds = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var kind in new[] { "All", "Chat", "Image" })
        {
            var b = new Button { Tag = "HubInstalledKind:" + kind, Content = kind, Style = (Style)FindResource("GhostButton"), Height = 34, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(10, 0, 0, 0) };
            b.Click += (_, _) =>
            {
                _hubInstalledKind = kind;
                HubShowInstalled();
            };
            _hubInstalledKinds.Children.Add(b);
        }
        DockPanel.SetDock(_hubInstalledKinds, Dock.Right);
        var filters = new DockPanel { Children = { _hubInstalledKinds, new Grid { Children = { _hubInstalledFilter, hint } } } };
        DockPanel.SetDock(filters, Dock.Top);
        _hubInstalledRows = new StackPanel { Tag = "HubInstalledRows" };
        _hubInstalledTotals = new StackPanel { Tag = "HubInstalledTotals", Margin = new Thickness(0, 10, 0, 0) };
        var scroll = new ScrollViewer { Content = new StackPanel { Children = { _hubInstalledRows, _hubInstalledTotals } }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var card = HubCard(scroll, new Thickness(14));
        card.Margin = new Thickness(0, 16, 0, 0);
        return new DockPanel { Tag = "HubInstalledHost", Margin = new Thickness(0, 16, 0, 0), Visibility = Visibility.Collapsed, Children = { filters, card } };
    }

    private void HubShowInstalled()
    {
        if (!_hubInstalled.IsCompletedSuccessfully)
            return;
        var scan = _hubInstalled.Result;
        foreach (var b in _hubInstalledKinds.Children.OfType<Button>())
            HubSegmentOn(b, b.Content as string == _hubInstalledKind);
        var q = _hubInstalledFilter.Text.Trim();
        var shown = scan.Models.Where(m => _hubInstalledKind switch { "Chat" => !m.Image, "Image" => m.Image, _ => true } &&
            (q.Length == 0 || m.Name.Contains(q, StringComparison.OrdinalIgnoreCase))).ToList();
        _hubInstalledRows.Children.Clear();
        if (scan.Models.Count == 0)
            _hubInstalledRows.Children.Add(HubNote("No models on this PC yet — Browse to find one.", "HubInstalledEmpty"));
        else if (shown.Count == 0)
            _hubInstalledRows.Children.Add(HubNote("No installed models match.", "HubInstalledNoMatch"));
        foreach (var m in shown)
            _hubInstalledRows.Children.Add(HubInstalledRow(m));
        _hubInstalledTotals.Children.Clear();
        DockPanel Line(string tag, string label, string tip, long bytes, bool total)
        {
            var size = RemoteMuted(HubLogic.FormatSize(bytes));
            size.Tag = tag + "Size";
            DockPanel.SetDock(size, Dock.Right);
            var name = RemoteMuted(label);
            (name.ToolTip, name.TextTrimming) = (tip, TextTrimming.CharacterEllipsis);
            if (total)
                foreach (var t in new[] { size, name })
                {
                    t.FontWeight = FontWeights.SemiBold;
                    t.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
                }
            return new DockPanel { Tag = tag, Margin = new Thickness(12, 2, 12, 2), Children = { size, name } };
        }
        if (scan.Models.Count > 0)
        {
            foreach (var (folder, bytes) in scan.Folders)
                _hubInstalledTotals.Children.Add(Line("HubInstalledFolder:" + folder, HubShortPath(folder), folder, bytes, false));
            _hubInstalledTotals.Children.Add(Line("HubInstalledTotal", "Total on disk", "Each file once", scan.Total, true));
        }
    }

    // A bordered row: name, kind, folder and size; an image model's row opens to its parts.
    private Border HubInstalledRow(HubInstalledModel m)
    {
        var size = HubSizeLabel(m.Bytes);
        (size.Tag, size.VerticalAlignment, size.Margin) = ("HubInstalledSize", VerticalAlignment.Center, new Thickness(10, 0, 0, 0));
        DockPanel.SetDock(size, Dock.Right);
        var name = new TextBlock { Text = m.Name, FontSize = 13.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = m.Path };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        var kind = HubPill(m.Image ? "Image" : "Chat");
        (kind.Margin, kind.VerticalAlignment) = (new Thickness(10, 0, 0, 0), VerticalAlignment.Center);
        var where = RemoteMuted(HubShortPath(Path.GetDirectoryName(m.Path)!));
        (where.Margin, where.VerticalAlignment, where.ToolTip, where.TextTrimming) = (new Thickness(10, 0, 0, 0), VerticalAlignment.Center, m.Path, TextTrimming.CharacterEllipsis);
        var line = new StackPanel { Orientation = Orientation.Horizontal, Children = { name, kind, where } };
        var body = new StackPanel();
        var row = new Border { Tag = "HubInstalled:" + m.Path, Child = body, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 6) };
        row.SetResourceReference(Border.BorderBrushProperty, "ControlBorder");
        if (!m.Image)
        {
            body.Children.Add(new DockPanel { Children = { size, line } });
            return row;
        }
        var open = _hubExpanded.Contains(m.Path);
        var chevron = new TextBlock { Text = open ? "" : "", FontFamily = HubIconFont, FontSize = 10, Width = 18, VerticalAlignment = VerticalAlignment.Center };
        chevron.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        line.Children.Insert(0, chevron);
        var parts = new StackPanel { Tag = "HubInstalledParts", Margin = new Thickness(18, 6, 0, 0), Visibility = open ? Visibility.Visible : Visibility.Collapsed };
        foreach (var p in m.Parts)
            parts.Children.Add(HubInstalledPartRow(p));
        var head = new Button
        {
            Tag = "HubInstalledExpand", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = "Show its parts",
            Content = new DockPanel { Children = { size, line } },
        };
        head.Click += (_, _) =>
        {
            open = !_hubExpanded.Remove(m.Path) && _hubExpanded.Add(m.Path);
            parts.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            chevron.Text = open ? "" : "";
        };
        body.Children.Add(head);
        body.Children.Add(parts);
        return row;
    }

    // A part: its role, file name, "in use" and "shared" and its size.
    private DockPanel HubInstalledPartRow(HubInstalledPart p)
    {
        var size = HubSizeLabel(p.Bytes);
        (size.Tag, size.VerticalAlignment, size.Margin) = ("HubInstalledPartSize", VerticalAlignment.Center, new Thickness(10, 0, 0, 0));
        DockPanel.SetDock(size, Dock.Right);
        var marks = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (p.InUse)
            marks.Children.Add(HubPill("in use", new SolidColorBrush(HubFitColor(Fit.Fits)!.Value)));
        if (p.Shared)
            marks.Children.Add(HubPill("shared"));
        foreach (Border pill in marks.Children)
            pill.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(marks, Dock.Right);
        var role = RemoteMuted(p.Role);
        (role.Width, role.VerticalAlignment) = (110, VerticalAlignment.Center);
        DockPanel.SetDock(role, Dock.Left);
        var file = new TextBlock { Text = Path.GetFileName(p.Path), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = p.Path };
        file.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        return new DockPanel { Tag = "HubInstalledPart:" + Path.GetFileName(p.Path), Margin = new Thickness(0, 3, 0, 3), Children = { size, marks, role, file } };
    }
}
