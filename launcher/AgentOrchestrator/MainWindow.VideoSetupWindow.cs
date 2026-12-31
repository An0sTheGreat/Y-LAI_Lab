using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AgentOrchestrator;

// The Video tab's setup window (docs/superpowers/specs/2026-12-30-video-setup-window-design.md): what this PC still needs for the picked
// model (VideoSetup.Needed: ComfyUI, the missing model files, optional Sage Attention), each with its own button, and Download all /
// Cancel. It runs the tab's own setup steps (RunVideoSetupAsync), so the tab and the phone show the same progress.
public partial class MainWindow
{
    private DialogShell? _vidSetupWin;
    private Action? _vidSetupRedraw; // the open window's list, redrawn when the setup changes (RefreshVideoSetup)
    private bool? _vidSageHas; // ComfyUI has Sage Attention (asked of its Python once a window opens; null: not known yet)

    // What the window lists now; sage: null asks nothing and lists Sage unless known to be there.
    private List<VideoSetup.SetupItem> VideoSetupNeeded()
    {
        var s = _settings.VideoGen;
        var engine = CurrentVideoEngine();
        var missing = engine is null ? VideoGen.ModelsFor(s.Model, s.TextEncoder, s.SplitShots)
            : VideoGen.MissingModels(VideoGen.ModelRoots(engine, s.ModelsFolder), s.Model, s.TextEncoder, s.SplitShots);
        return [.. VideoSetup.Needed(engine is not null, engine is not null && _vidSageHas == true, missing, s.Upscale && VideoSetup.UpscalerExe() is null)];
    }

    private async Task RefreshVideoSageAsync()
    {
        if (CurrentVideoEngine() is not { } engine)
            return;
        _vidSageHas = await Task.Run(() => { try { return VideoSetup.HasSageAttention(engine); } catch (Exception) { return false; } });
        _vidSetupRedraw?.Invoke();
    }

    // Download all: ComfyUI, then the files, then Sage Attention when asked for, stopping at the first step that fails or is cancelled.
    internal async Task<bool> VideoSetupAllAsync(bool sage)
    {
        if (CurrentVideoEngine() is null && !await InstallVideoEngineAsync())
            return false;
        if (CurrentVideoEngine() is null)
            return false;
        if (VideoSetupNeeded().Any(i => i.Kind == "file") && !await DownloadVideoModelsAsync())
            return false;
        if (VideoSetupNeeded().Any(i => i.Kind == "upscaler") && !await InstallVideoUpscalerAsync())
            return false;
        if (!sage)
            return true;
        await RefreshVideoSageAsync();
        return _vidSageHas == true || await AddVideoSageAsync();
    }

    // One row's step: a model file waits for ComfyUI (its folder is ComfyUI's).
    private Task<bool> VideoSetupItemAsync(VideoSetup.SetupItem item) => item.Kind switch
    {
        "engine" => InstallVideoEngineAsync(),
        "sage" => AddVideoSageAsync(),
        "upscaler" => InstallVideoUpscalerAsync(),
        _ => DownloadVideoModelsAsync(item.Id),
    };

    private void ShowVideoSetupWindow()
    {
        if (_vidSetupWin is { IsVisible: true })
        {
            _vidSetupWin.Activate();
            return;
        }
        TextBlock Muted(string text, double size = 12)
        {
            var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            return t;
        }
        Button Ghost(string text, string tag) => new() { Content = text, Tag = tag, Style = (Style)FindResource("GhostButton"), Padding = new Thickness(12, 4, 12, 4), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        var model = Muted("", 12);
        var rows = new StackPanel { Tag = "VideoSetupRows" };
        var sageBox = new CheckBox { Tag = "VideoSetupSage", IsChecked = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "Install Sage Attention too with Download all (optional: faster renders)" };
        var total = Muted("", 12);
        var bar = new ProgressBar { Height = 4, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 10, 0, 6), Visibility = Visibility.Hidden }; // shown while a step runs
        var status = Muted("", 11.5);
        // a refused gated file: the licence link and a token box, Save trying the downloads again
        var token = new PasswordBox { Tag = "VideoSetupToken", Width = 200, Height = 28, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "A Hugging Face access token (read): saved encrypted on this PC" };
        var licence = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Margin = new Thickness(0, 0, 8, 0) };
        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("accept the licence")) { NavigateUri = new Uri("https://huggingface.co/" + VideoGen.ModelRepo) };
        link.RequestNavigate += (_, e) => Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        licence.Inlines.AddRange(new System.Windows.Documents.Inline[] { new System.Windows.Documents.Run("Hugging Face refused a download: "), link, new System.Windows.Documents.Run(", then paste a token") });
        var saveToken = Ghost("Save", "VideoSetupSaveToken");
        DockPanel.SetDock(saveToken, Dock.Right);
        DockPanel.SetDock(token, Dock.Right);
        var tokenRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed, Children = { saveToken, token, licence } };
        var all = new Button { Content = "Download all", Tag = "VideoSetupAll", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(16, 5, 16, 5) };
        var cancel = new Button { Content = "Cancel", Tag = "VideoSetupCancel", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "Stops what is downloading and closes" };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Children = { cancel, all } };
        var list = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(0, 4, 0, 4), Margin = new Thickness(0, 10, 0, 0),
            Child = new ScrollViewer { Content = rows, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
        list.SetResourceReference(Border.BackgroundProperty, "Field");
        list.SetResourceReference(Border.BorderBrushProperty, "Border");
        var body = new StackPanel { Width = 640, Children = { model, list, total, bar, status, tokenRow, buttons } };
        var dialog = _vidSetupWin = new DialogShell(this, "Set up video generation", body);

        void Draw()
        {
            var items = VideoSetupNeeded();
            var engine = CurrentVideoEngine();
            var running = _vidSetupCts is not null;
            model.Text = $"{VideoGen.ShortName(_settings.VideoGen.Model)}: what this PC still needs. Anything already installed isn't listed.";
            rows.Children.Clear();
            foreach (var item in items)
            {
                var size = Muted($"{item.Size / 1e9:0.0} GB", 11.5);
                size.Margin = new Thickness(10, 0, 10, 0);
                size.VerticalAlignment = VerticalAlignment.Center;
                var go = Ghost(item.Kind switch { "engine" => "Install", "sage" => "Install", _ => "Download" }, "VideoSetupItem");
                var waits = item.Kind is "file" or "sage" && engine is null; // the upscaler needs no ComfyUI to install
                go.IsEnabled = !running && !waits && !VideoBusy;
                go.ToolTip = waits ? "Installs after ComfyUI (Download all does both)" : null;
                go.Click += async (_, _) => await VideoSetupItemAsync(item);
                var name = new TextBlock { Text = item.Name, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = item.Name };
                if (item.Kind == "file")
                    name.FontFamily = AppFonts.Mono;
                DockPanel.SetDock(go, Dock.Right);
                DockPanel.SetDock(size, Dock.Right);
                var row = new DockPanel { Margin = new Thickness(12, 5, 8, 5), Children = { go, size } };
                if (item.Optional)
                {
                    DockPanel.SetDock(sageBox, Dock.Left);
                    (sageBox.Parent as Panel)?.Children.Remove(sageBox);
                    row.Children.Add(sageBox);
                    var optional = Muted("  optional", 11);
                    optional.VerticalAlignment = VerticalAlignment.Center;
                    DockPanel.SetDock(optional, Dock.Right);
                    row.Children.Add(optional);
                }
                row.Children.Add(name);
                rows.Children.Add(row);
            }
            if (items.Count == 0)
                rows.Children.Add(new TextBlock { Text = "✓  Everything this model needs is installed.", Margin = new Thickness(12, 8, 12, 8), FontSize = 12 });
            var needed = items.Where(i => !i.Optional || sageBox.IsChecked == true).ToList();
            var target = engine is null ? VideoGen.EngineRoot : VideoGen.ModelRoots(engine, _settings.VideoGen.ModelsFolder)[0];
            long? free = null;
            try { free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(target))!).AvailableFreeSpace; } catch (Exception x) when (x is IOException or ArgumentException or UnauthorizedAccessException) { }
            total.Text = (needed.Count == 0 ? items.Count == 0 ? "Nothing to download" : "Nothing required · tick Sage Attention to add it"
                : $"{needed.Count} to download · {needed.Sum(i => i.Size) / 1e9:0.0} GB") + (free is { } f ? $" · {f / 1e9:0} GB free on {Path.GetPathRoot(Path.GetFullPath(target))}" : "");
            total.Margin = new Thickness(2, 8, 0, 0);
            all.IsEnabled = !running && !VideoBusy && needed.Count > 0;
            tokenRow.Visibility = _vidRetry ? Visibility.Visible : Visibility.Collapsed;
        }
        sageBox.Click += (_, _) => Draw();
        _vidSetupRedraw = Draw;
        // the running step's bar and words, the tab's own
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        tick.Tick += (_, _) =>
        {
            var running = _vidSetupCts is not null;
            (bar.Visibility, bar.IsIndeterminate, bar.Value) = (running ? Visibility.Visible : Visibility.Hidden, running && _vidProgress.IsIndeterminate, running ? _vidProgress.Value : bar.Value);
            status.Text = _vidStatus.Text;
        };
        all.Click += async (_, _) => await VideoSetupAllAsync(sageBox.IsChecked == true);
        cancel.Click += (_, _) =>
        {
            _vidSetupCts?.Cancel();
            dialog.Close();
        };
        saveToken.Click += async (_, _) =>
        {
            if (token.Password.Trim().Length == 0)
                return;
            try { VideoSetup.SaveToken(token.Password); }
            catch (Exception x)
            {
                status.Text = "Couldn't save the token: " + x.Message;
                return;
            }
            token.Clear();
            _vidRetry = false;
            Toast("Hugging Face token saved");
            await DownloadVideoModelsAsync();
        };
        dialog.Closed += (_, _) =>
        {
            tick.Stop();
            if (_vidSetupWin == dialog)
                (_vidSetupWin, _vidSetupRedraw) = (null, null);
        };
        Draw();
        tick.Start();
        _ = RefreshVideoSageAsync(); // Sage's row goes once its Python says it has it
        dialog.Show();
    }
}
