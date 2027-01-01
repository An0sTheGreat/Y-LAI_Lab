using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AgentOrchestrator;

// The Video Generation page (the sidebar's Video Generation): LTX 2.5 through a headless ComfyUI (VideoGen.cs, VideoSetup.cs), rendered by
// the one video queue (MainWindow.VideoQueue.cs). Built as the Images page is: the header, the settings card on the left, the stage with
// the gallery (<data>\videos\*.mp4, each with its settings as <name>.json) on the right.
public partial class MainWindow
{
    private TextBlock _vidBand = null!, _vidEngineText = null!, _vidFirstText = null!, _vidStatus = null!, _vidVramHint = null!;
    private TextBlock _vidSourceText = null!, _vidMissingText = null!, _vidRtxNote = null!, _vidFirstHint = null!, _vidAspectLabel = null!;
    private System.Windows.Shapes.Ellipse _vidSourceDot = null!;
    private System.Windows.Shapes.Rectangle _vidFirstStroke = null!;
    private StackPanel _vidFiles = null!, _vidSetup = null!, _vidFirstActs = null!;
    private Border _vidFilesFoot = null!, _vidFirstIcon = null!;
    private Image _vidFirstThumb = null!;
    private Grid _vidFirstZone = null!;
    private Action<bool>? _vidShowSetup, _vidFirstHover; // open the Source section; light the first-frame box while a picture is dragged over
    private bool _vidNeededSetup; // the last refresh found this PC's setup missing something: the Source section opened by itself
    private TextBlock _vidQueueText = null!, _vidGalleryHead = null!, _vidPlaceholder = null!;
    private Button _vidInstall = null!, _vidDownload = null!, _vidGenerate = null!, _vidCancel = null!, _vidSage = null!, _vidPlay = null!;
    private FrameworkElement _vidTokenRow = null!;
    private PasswordBox _vidToken = null!;
    private TextBox _vidPrompt = null!, _vidNegative = null!, _vidSeconds = null!, _vidFps = null!, _vidSeed = null!, _vidArgs = null!;
    private ComboBox _vidAspect = null!, _vidModel = null!, _vidEncoder = null!, _vidPlanner = null!, _vidUpscaleSize = null!;

    // The Text encoder picker: its labels for the model (its own marked recommended), the setting's choice selected.
    private void ShowVideoEncoder()
    {
        var v = _settings.VideoGen;
        var chosen = VideoGen.ModelsFor(v.Model, v.TextEncoder)[1];
        _vidEncoder.ItemsSource = VideoGen.EncoderLabels(v.Model);
        _vidEncoder.SelectedIndex = Math.Max(0, VideoGen.EncodersFor(v.Model).ToList().IndexOf(chosen));
    }
    private CheckBox _vidChats = null!;
    private Border _vidSetupCard = null!;
    private ComboBox _vidSetupModel = null!;
    private CheckBox _vidSplit = null!, _vidTwos = null!, _vidReplan = null!, _vidPlan = null!, _vidUpscale = null!;
    private ProgressBar _vidProgress = null!;
    private MediaElement _vidPlayer = null!;
    private Slider _vidScrub = null!;
    private StackPanel _vidGallery = null!;
    private string _vidFirst = "", _vidShown = "";
    private CancellationTokenSource? _vidSetupCts; // an install, model download or Sage Attention in progress
    private bool _vidRetry; // a model download was refused: Save on the token row tries it again
    private bool _vidSageChecked; // the first-ready Sage Attention check ran this session
    private RadioButton _vidThisPc = null!, _vidPrimaryPc = null!; // the header pill's Render on: shown when both PCs can render
    private Action? _vidQualityShow; // the tab's Quality line, redrawn
    private event Action? VideoSettingsChanged; // Quality, Duration or Chats can make videos changed (the tab or the chat chip's video column)

    // The Shot planner picker's items (ShotPlanners, the Lead marked default) with the current pick selected.
    private void ShowVideoPlanner()
    {
        if (_vidPlanner is null)
            return;
        var role = ShotPlannerRole();
        _vidPlanner.ItemsSource = WriterChoices().Select(c => new ComboBoxItem { Tag = c.Id, Content = c.Name + (c.Id == "planner" ? " (default)" : "") }).ToList();
        _vidPlanner.SelectedItem = ((List<ComboBoxItem>)_vidPlanner.ItemsSource).FirstOrDefault(i => (string)i.Tag == role);
        ShowEfforts(); // a pick made on the phone
    }

    private void VideoSettingsEdited()
    {
        _settings.Save();
        VideoSettingsChanged?.Invoke();
    }

    // The Quality slider (AppSettings.VideoGen.Megapixels), the size it makes and the VRAM estimate against the card (the tab's and the chat
    // chip's). now: the duration, frame rate and source size the lines use. Show redraws it from the settings.
    // meter: the tab's look (the concept): "Quality" and the size on one line, the slider, the estimate as a bar against the card, its line.
    private (FrameworkElement Block, Action Show) VideoQualityBlock(string tag, Func<(int Seconds, int Fps, (int W, int H) Source)> now, bool meter = false)
    {
        var slider = new Slider { Tag = tag, Minimum = VideoGen.MinMegapixels, Maximum = VideoGen.MaxMegapixels, TickFrequency = 0.05, IsSnapToTickEnabled = true,
            SmallChange = 0.05, LargeChange = 0.25, IsMoveToPointEnabled = true, Value = _settings.VideoGen.Megapixels, VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "The video's size in megapixels: higher is sharper, slower and needs more VRAM" };
        System.Windows.Automation.AutomationProperties.SetName(slider, "Quality");
        var size = new TextBlock { Tag = tag + "Size", FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) };
        size.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var vram = new TextBlock { Tag = tag + "Vram", FontSize = 11.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        vram.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        DockPanel.SetDock(dot, Dock.Left);
        var fill = new Border { CornerRadius = new CornerRadius(3) };
        var track = new Border { CornerRadius = new CornerRadius(3) };
        track.SetResourceReference(Border.BackgroundProperty, "Field");
        var bar = new Grid { Height = 5, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed, Children = { track, fill } };
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumnSpan(track, 2);
        void Show()
        {
            var (seconds, fps, source) = now();
            var mp = _settings.VideoGen.Megapixels = VideoGen.ClampMegapixels(_settings.VideoGen.Megapixels);
            if (slider.Value != mp)
                slider.Value = mp;
            var (w, h) = VideoGen.ScaledSize(source.W, source.H, mp);
            size.Text = $"{mp:0.00} MP · about {w}×{h}";
            var estimate = VideoGen.EstimateVramGb(mp, seconds, fps, _settings.VideoGen.Model);
            var total = VideoTotalGb();
            var band = VideoGen.VramBand(estimate, total);
            vram.Text = total > 0 ? $"≈ {estimate:0.0} GB of {total:0} GB VRAM" + (band == "red" ? " · likely to run out of GPU memory: lower Quality or Duration" : "") : $"≈ {estimate:0.0} GB VRAM";
            dot.Visibility = band.Length > 0 && !meter ? Visibility.Visible : Visibility.Collapsed;
            dot.Fill = (Brush)new BrushConverter().ConvertFromString(band switch { "red" => "#F87171", "amber" => "#F7C873", _ => "#6BCB77" })!;
            dot.Tag = band; // --video-smoke reads it
            bar.Visibility = meter && band.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            var share = Math.Clamp(estimate / Math.Max(total, 0.1), 0.02, 1);
            (bar.ColumnDefinitions[0].Width, bar.ColumnDefinitions[1].Width, fill.Background) = (new GridLength(share, GridUnitType.Star), new GridLength(1 - share + 1e-6, GridUnitType.Star), dot.Fill);
        }
        slider.ValueChanged += (_, _) =>
        {
            var v = VideoGen.ClampMegapixels(slider.Value);
            if (v == _settings.VideoGen.Megapixels)
                return;
            _settings.VideoGen.Megapixels = v;
            Show();
            VideoSettingsEdited();
        };
        _gpuMemory ??= Task.Run(LauncherLogic.GpuMemoryBytes);
        if (!_gpuMemory.IsCompleted)
            _gpuMemory.ContinueWith(_ => Show(), TaskScheduler.FromCurrentSynchronizationContext());
        Show();
        var vramLine = new DockPanel { Margin = new Thickness(0, meter ? 5 : 2, 0, 0), Children = { dot, vram } };
        if (!meter)
            return (new StackPanel { Children = { slider, size, vramLine } }, Show);
        var label = new TextBlock { Text = "Quality", FontWeight = FontWeights.SemiBold, FontSize = 12.5, Margin = new Thickness(0, 0, 8, 0) };
        (size.Margin, size.VerticalAlignment, label.VerticalAlignment) = (new Thickness(0), VerticalAlignment.Bottom, VerticalAlignment.Bottom);
        return (new StackPanel { Children = { new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2), Children = { label, size } }, slider, bar, vramLine } }, Show);
    }

    // The source the size line scales: the first frame's own size (read from the file), else the aspect's.
    private static (int W, int H) VideoSource(string firstFrame, string aspect)
    {
        if (firstFrame.Length > 0)
            try
            {
                using var f = File.OpenRead(firstFrame);
                var frame = System.Windows.Media.Imaging.BitmapFrame.Create(f, System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation, System.Windows.Media.Imaging.BitmapCacheOption.None);
                if (frame.PixelWidth > 0 && frame.PixelHeight > 0)
                    return (frame.PixelWidth, frame.PixelHeight);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException) { }
        return VideoGen.AspectSize(aspect);
    }

    private void OpenVideos()
    {
        CloseRemoteApi();
        CloseModelHub();
        CloseModelSettings();
        CloseSkills();
        CloseLearning();
        CloseImages();
        CloseTts();
        CloseSystemMonitor();
        CloseProfile();
        Reveal(StoryboardView, false);
        if (VideosView.Children.Count == 0)
            BuildVideosPage();
        _ = RefreshPrimaryVideoAsync(); // redraws the setup once the primary PC answers
        RefreshVideoSetup();
        RefreshVideoGallery();
        Reveal(CodeView, false);
        Reveal(ChatView, false);
        Reveal(VideosView, true);
    }

    private void CloseVideos()
    {
        _vidPlayer?.Pause();
        Reveal(VideosView, false);
        Reveal(StoryboardView, false); // every other page's opener closes Videos, so the Storyboard goes with it
    }

    private void BuildVideosPage()
    {
        TextBlock Muted(string text, double size = 12)
        {
            var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            return t;
        }
        TextBlock Head(string text, double bottom = 6) =>
            new() { Text = text.ToUpperInvariant(), Style = (Style)FindResource("SectionHeader"), Margin = new Thickness(0, 0, 0, bottom), VerticalAlignment = VerticalAlignment.Center };
        DockPanel Inline(string label, UIElement control)
        {
            var l = new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            DockPanel.SetDock(l, Dock.Left);
            return new DockPanel { Children = { l, control } };
        }
        UniformGrid Pair(double top, params FrameworkElement[] cells)
        {
            for (var i = 0; i < cells.Length; i++)
                cells[i].Margin = new Thickness(i == 0 ? 0 : 8, 0, i == cells.Length - 1 ? 0 : 8, 0);
            var grid = new UniformGrid { Rows = 1, Margin = new Thickness(0, top, 0, 0) };
            foreach (var c in cells)
                grid.Children.Add(c);
            return grid;
        }
        Button Small(string text, string tag, Func<Task> click)
        {
            var b = new Button { Content = text, Tag = tag, Style = (Style)FindResource("GhostButton"), Padding = new Thickness(9, 3, 9, 3), FontSize = 11, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            b.Click += async (_, _) => await click();
            return b;
        }
        TextBox Field(string tag, string tip = "") => new() { Tag = tag, ToolTip = tip.Length > 0 ? tip : null, Height = 32, Padding = new Thickness(10, 0, 10, 0), VerticalContentAlignment = VerticalAlignment.Center };
        // The card, as the concept (docs/concepts/video-gen-left-column-concept.html): Source, Prompt, First frame, Shot, Look, Options and
        // Advanced, each a section with its label; Generate at the foot, always in view
        Border Section(UIElement child, bool last = false)
        {
            var b = new Border { Child = child, Padding = new Thickness(18, 14, 18, 14), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1) };
            b.SetResourceReference(Border.BorderBrushProperty, "Border");
            return b;
        }
        TextBlock Chevron()
        {
            var t = Muted("›", 14);
            (t.RenderTransformOrigin, t.RenderTransform, t.VerticalAlignment) = (new Point(0.5, 0.5), new RotateTransform(), VerticalAlignment.Center);
            return t;
        }
        // a fold: a chevron and its words that show or hide a panel; the words can change (the negative prompt's count)
        (Button Toggle, TextBlock Words, Action<bool> Show) Fold(string text, string tag, FrameworkElement panel, bool head = false)
        {
            var chev = Chevron();
            var words = head ? Head(text, 0) : Muted(text, 12);
            (words.VerticalAlignment, words.Margin, words.TextWrapping) = (VerticalAlignment.Center, new Thickness(6, 0, 0, 0), TextWrapping.NoWrap);
            var b = new Button { Tag = tag, Style = (Style)FindResource("BareButton"), HorizontalAlignment = HorizontalAlignment.Left, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { chev, words } } };
            void Show(bool show)
            {
                panel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                ((RotateTransform)chev.RenderTransform).Angle = show ? 90 : 0;
            }
            b.Click += (_, _) => Show(panel.Visibility != Visibility.Visible);
            return (b, words, Show);
        }
        // a setup row: its name in a 110 px column, the control beside it
        Grid Row(string label, UIElement control, bool top = false)
        {
            var l = Muted(label, 12);
            (l.VerticalAlignment, l.Margin) = (top ? VerticalAlignment.Top : VerticalAlignment.Center, new Thickness(0, top ? 6 : 0, 8, 0));
            var g = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(control, 1);
            g.Children.Add(l);
            g.Children.Add(control);
            return g;
        }

        // 1. SOURCE: one line (the model, its text encoder, where it renders and whether it is ready) that opens to the model, the text
        // encoder, the engine and the model files; it opens by itself when this PC's setup is missing something
        _vidSourceDot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        _vidSourceText = new TextBlock { FontSize = 13, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Tag = "VideosSourceText" };
        _vidBand = Muted("", 11.5);
        (_vidBand.Tag, _vidBand.TextWrapping, _vidBand.TextTrimming) = ("VideosBand", TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
        var where = new Border { Child = _vidBand, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(20), Padding = new Thickness(10, 2, 10, 3), Margin = new Thickness(10, 0, 8, 0), MaxWidth = 300, VerticalAlignment = VerticalAlignment.Center };
        where.SetResourceReference(Border.BorderBrushProperty, "Border");
        var sourceChev = Chevron();
        DockPanel.SetDock(_vidSourceDot, Dock.Left);
        DockPanel.SetDock(sourceChev, Dock.Right);
        DockPanel.SetDock(where, Dock.Right);
        var sourceRow = new Border { Background = Brushes.Transparent, Cursor = Cursors.Hand, Focusable = true, Tag = "VideosSource", FocusVisualStyle = null,
            ToolTip = "The video model, text encoder, engine and model files", Child = new DockPanel { Children = { _vidSourceDot, sourceChev, where, _vidSourceText } } };
        _vidEngineText = Muted("", 11.5);
        (_vidEngineText.VerticalAlignment, _vidEngineText.TextWrapping, _vidEngineText.TextTrimming) = (VerticalAlignment.Center, TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
        _vidInstall = Small("Install video engine", "VideosInstall", InstallVideoEngineAsync);
        var useFolder = Small("Use another folder…", "VideosUseFolder", () => { UseVideoFolder(); return Task.CompletedTask; });
        useFolder.ToolTip = "Use another ComfyUI folder";
        var engineButtons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _vidInstall, useFolder } };
        DockPanel.SetDock(engineButtons, Dock.Right);
        // the model files: each with ✓ or ✕ and its size; Download missing under them while any is missing
        _vidFiles = new StackPanel { Tag = "VideosModels" };
        _vidMissingText = Muted("", 12);
        _vidMissingText.VerticalAlignment = VerticalAlignment.Center;
        _vidDownload = Small("Download missing", "VideosDownload", () => DownloadVideoModelsAsync());
        DockPanel.SetDock(_vidDownload, Dock.Right);
        _vidFilesFoot = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(12, 8, 8, 4), Margin = new Thickness(0, 4, 0, 0), Child = new DockPanel { Children = { _vidDownload, _vidMissingText } } };
        _vidFilesFoot.SetResourceReference(Border.BorderBrushProperty, "Border");
        var filesBox = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(0, 4, 0, 4), Child = new StackPanel { Children = { _vidFiles, _vidFilesFoot } } };
        filesBox.SetResourceReference(Border.BackgroundProperty, "Field");
        filesBox.SetResourceReference(Border.BorderBrushProperty, "Border");
        _vidToken = new PasswordBox { Tag = "VideosToken", Width = 200, Height = 28, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "A Hugging Face access token (read): saved encrypted on this PC, never shown again" };
        var licence = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Margin = new Thickness(0, 0, 8, 0) };
        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("accept the licence")) { NavigateUri = new Uri("https://huggingface.co/" + VideoGen.ModelRepo) };
        link.RequestNavigate += (_, e) => Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        licence.Inlines.AddRange(new System.Windows.Documents.Inline[] { new System.Windows.Documents.Run("Hugging Face refused the download: "), link, new System.Windows.Documents.Run(", then paste a token") });
        var saveToken = Small("Save", "VideosSaveToken", SaveVideoTokenAsync);
        _vidTokenRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed, Children = { licence, _vidToken, saveToken } };
        // LTX 2.5 or the uncensored merge: this PC's renders use it; its files are the checklist
        _vidModel = new ComboBox { Tag = "VideosModel", ItemsSource = VideoGen.ModelNames, ToolTip = "Image or text to video, with sound",
            SelectedIndex = VideoGen.ModelIndex(_settings.VideoGen.Model) };
        _vidModel.SelectionChanged += (_, _) =>
        {
            var model = VideoGen.ModelId(_vidModel.SelectedIndex);
            if (model == _settings.VideoGen.Model)
                return;
            (_settings.VideoGen.Model, _settings.VideoGen.TextEncoder) = (model, ""); // a model starts on its recommended encoder
            ShowVideoEncoder();
            VideoSettingsEdited(); // the chat chip's video column shows it
            RefreshVideoSetup();
            RefreshExtras();
        };
        // the text encoder: the model's recommended one ("" in the settings) or the other model's
        _vidEncoder = new ComboBox { Tag = "VideosEncoder", ToolTip = "The text model that reads the prompt. Each video model has a recommended one; picking a model goes back to it." };
        System.Windows.Automation.AutomationProperties.SetName(_vidEncoder, "Text encoder");
        ShowVideoEncoder();
        _vidEncoder.SelectionChanged += (_, _) =>
        {
            if (_vidEncoder.SelectedIndex < 0)
                return;
            var encoders = VideoGen.EncodersFor(_settings.VideoGen.Model);
            if (_vidEncoder.SelectedIndex >= encoders.Count)
                return;
            var chosen = encoders[_vidEncoder.SelectedIndex];
            var encoder = chosen == VideoGen.RecommendedEncoder(_settings.VideoGen.Model) ? "" : chosen.Name;
            if (encoder == _settings.VideoGen.TextEncoder)
                return;
            _settings.VideoGen.TextEncoder = encoder;
            VideoSettingsEdited();
            RefreshVideoSetup(); // the checklist follows the encoder
            RefreshExtras();
        };
        _vidRtxNote = Muted("The LTX 2.5 model file is made for RTX 50-series cards.", 11.5);
        _vidRtxNote.Margin = new Thickness(0, 10, 0, 0);
        _vidSetup = new StackPanel { Visibility = Visibility.Collapsed, Tag = "VideosSetup", Margin = new Thickness(0, 4, 0, 0), Children =
        {
            Row("Video model", _vidModel), Row("Text encoder", _vidEncoder), Row("Engine", new DockPanel { Children = { engineButtons, _vidEngineText } }),
            Row("Model files", filesBox, top: true), _vidTokenRow, _vidRtxNote,
        } };
        void ShowSetup(bool show)
        {
            _vidSetup.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            ((RotateTransform)sourceChev.RenderTransform).Angle = show ? 90 : 0;
        }
        _vidShowSetup = ShowSetup;
        sourceRow.MouseLeftButtonUp += (_, _) => ShowSetup(_vidSetup.Visibility != Visibility.Visible);
        sourceRow.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space))
                return;
            e.Handled = true;
            ShowSetup(_vidSetup.Visibility != Visibility.Visible);
        };
        // the new user's card: pick the model, then one window downloads what it needs (MainWindow.VideoSetupWindow.cs)
        _vidSetupModel = new ComboBox { Tag = "VideosSetupModel", ItemsSource = VideoGen.ModelNames, SelectedIndex = VideoGen.ModelIndex(_settings.VideoGen.Model), MinWidth = 200 };
        System.Windows.Automation.AutomationProperties.SetName(_vidSetupModel, "Video model to set up");
        _vidSetupModel.SelectionChanged += (_, _) => _vidModel.SelectedIndex = _vidSetupModel.SelectedIndex; // the Source picker's own setting
        _vidModel.SelectionChanged += (_, _) => _vidSetupModel.SelectedIndex = _vidModel.SelectedIndex;
        var setupAll = new Button { Content = "Download all required files", Tag = "VideosSetupAll", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(14, 5, 14, 5),
            Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        setupAll.Click += (_, _) => ShowVideoSetupWindow();
        DockPanel.SetDock(setupAll, Dock.Right);
        var setupHead = new TextBlock { Text = "Set up video generation", FontWeight = FontWeights.SemiBold, FontSize = 13 };
        _vidSetupCard = new Border { Tag = "VideosSetupCard", BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 12),
            Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed, Child = new StackPanel { Children = {
                setupHead, Muted("Pick a model; the window lists what this PC still needs (ComfyUI, the model's files, Sage Attention) to review and download.", 11.5),
                new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { setupAll, _vidSetupModel } } } } };
        _vidSetupCard.SetResourceReference(Border.BackgroundProperty, "Field");
        _vidSetupCard.SetResourceReference(Border.BorderBrushProperty, "Accent");
        var sourceSection = Section(new StackPanel { Children = { _vidSetupCard, sourceRow, _vidSetup } });

        // 2. PROMPT: one box; the negative prompt folds into its foot, which shows how many terms it holds and the prompt's word count
        TextBox PromptBox(string tag) => new() { Tag = tag, Padding = new Thickness(12, 10, 12, 10), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top, BorderThickness = new Thickness(0), Background = Brushes.Transparent, FontSize = 13.5 };
        _vidPrompt = PromptBox("VideosPrompt");
        _vidNegative = PromptBox("VideosNegative");
        (_vidNegative.MinHeight, _vidNegative.MaxHeight, _vidNegative.FontSize) = (58, 140, 13);
        var negHead = Head("Negative", 0);
        negHead.Margin = new Thickness(12, 8, 0, 0);
        var negBorder = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Visibility = Visibility.Collapsed, Child = new StackPanel { Children = { negHead, _vidNegative } } };
        negBorder.SetResourceReference(Border.BorderBrushProperty, "Border");
        var (negToggle, negWords, _) = Fold("Negative prompt", "VideosNegativeToggle", negBorder);
        var words = Muted("", 11.5);
        words.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(words, Dock.Right);
        void Count()
        {
            var terms = _vidNegative.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
            negWords.Text = "Negative prompt · " + (terms > 0 ? $"{terms} term{(terms == 1 ? "" : "s")}" : "empty");
            var n = _vidPrompt.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            words.Text = n > 0 ? $"{n} word{(n == 1 ? "" : "s")}" : "";
        }
        _vidPrompt.TextChanged += (_, _) => Count();
        _vidNegative.TextChanged += (_, _) => Count();
        Count();
        var promptBar = new DockPanel { Margin = new Thickness(12, 4, 12, 8), Children = { words, negToggle } };
        DockPanel.SetDock(promptBar, Dock.Bottom);
        DockPanel.SetDock(negBorder, Dock.Bottom);
        var promptBox = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), MinHeight = 190, Child = new DockPanel { Children = { promptBar, negBorder, AttachPromptFade(_vidPrompt) } } };
        promptBox.SetResourceReference(Border.BackgroundProperty, "Field");
        promptBox.SetResourceReference(Border.BorderBrushProperty, "Border");
        promptBox.IsKeyboardFocusWithinChanged += (_, _) => promptBox.SetResourceReference(Border.BorderBrushProperty, promptBox.IsKeyboardFocusWithin ? "Accent" : "Border");
        var promptHead = Head("Prompt", 8);
        DockPanel.SetDock(promptHead, Dock.Top);
        var promptsSection = Section(new DockPanel { Children = { promptHead, promptBox } });

        // The Storyboard tab's shots and stills for this prompt, above it (ShowVideoStoryboard): shown only while there are some
        var reset = Small("Reset", "VideosBoardReset", () => { ResetVideoStoryboard(); return Task.CompletedTask; });
        reset.ToolTip = "Takes the storyboard off this tab: clears the prompt and first frame and unlocks the settings. The Storyboard tab keeps its board.";
        DockPanel.SetDock(reset, Dock.Right);
        _vidBoardStills = new WrapPanel { Tag = "VideosBoardStills" };
        _vidBoardNote = Muted("", 11.5);
        _vidBoard = Section(new StackPanel { Children = { new DockPanel { Margin = new Thickness(0, 0, 0, 8), Children = { reset, Head("Storyboard", 0) } }, _vidBoardStills, _vidBoardNote } });
        _vidBoard.Visibility = Visibility.Collapsed;

        // 3. FIRST FRAME: drop a picture on the box (or anywhere on the page), or click the box to browse; with a picture: its thumbnail,
        // Replace and ✕. Aspect is off while there is one: the picture keeps its own shape.
        void Browse()
        {
            var dialog = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp" };
            if (dialog.ShowDialog(this) == true)
                SetFirstFrame(KeepOwnPicture(dialog.FileName));
        }
        _vidFirstText = new TextBlock { FontSize = 13, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis };
        _vidFirstHint = Muted("", 11.5);
        (_vidFirstHint.TextWrapping, _vidFirstHint.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
        var glyph = new TextBlock { Text = "\uE91B", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        _vidFirstIcon = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 14, 0), Child = glyph };
        _vidFirstIcon.SetResourceReference(Border.BackgroundProperty, "Field");
        _vidFirstThumb = new Image { Width = 96, Height = 60, Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 14, 0), Visibility = Visibility.Collapsed,
            Clip = new RectangleGeometry(new Rect(0, 0, 96, 60), 8, 8) };
        var replace = Small("Replace", "VideosFirstBrowse", () => { Browse(); return Task.CompletedTask; });
        var clear = Small("✕", "VideosFirstClear", () => { SetFirstFrame(""); return Task.CompletedTask; });
        clear.ToolTip = "Remove the first frame";
        _vidFirstActs = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, Children = { replace, clear } };
        foreach (var e in new FrameworkElement[] { _vidFirstIcon, _vidFirstThumb })
            DockPanel.SetDock(e, Dock.Left);
        DockPanel.SetDock(_vidFirstActs, Dock.Right);
        var firstWords = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { _vidFirstText, _vidFirstHint } };
        _vidFirstStroke = new System.Windows.Shapes.Rectangle { RadiusX = 12, RadiusY = 12, StrokeThickness = 1.5, StrokeDashArray = { 4, 3 }, Fill = Brushes.Transparent };
        _vidFirstStroke.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Border");
        var dropWords = new TextBlock { Text = "Drop to use as the first frame", FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        dropWords.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        var dropCover = new Border { CornerRadius = new CornerRadius(12), Visibility = Visibility.Collapsed, IsHitTestVisible = false, Child = dropWords };
        dropCover.SetResourceReference(Border.BackgroundProperty, "Card");
        _vidFirstZone = new Grid { Tag = "VideosFirstZone", Cursor = Cursors.Hand, Focusable = true, FocusVisualStyle = null, ToolTip = "Drop a picture here (or anywhere on the page), or click to browse",
            Children = { _vidFirstStroke, new Border { Padding = new Thickness(12), Child = new DockPanel { Children = { _vidFirstIcon, _vidFirstThumb, _vidFirstActs, firstWords } } }, dropCover } };
        _vidFirstZone.MouseLeftButtonUp += (_, e) =>
        {
            if (_vidFirst.Length > 0 || e.Handled)
                return; // with a picture: Replace browses
            e.Handled = true;
            Browse();
        };
        _vidFirstZone.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space))
                return;
            e.Handled = true;
            Browse();
        };
        // a picture dragged over the page: the box lights up (the drop handler below calls it)
        void FirstFrameHover(bool on)
        {
            _vidFirstStroke.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, on ? "Accent" : "Border");
            _vidFirstStroke.StrokeDashArray = on || _vidFirst.Length > 0 ? null : new DoubleCollection { 4, 3 };
            dropCover.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        _vidFirstHover = FirstFrameHover;
        var firstAside = Muted("optional · text to video without one", 11.5);
        firstAside.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(firstAside, Dock.Right);
        var firstSection = Section(new StackPanel { Children = { new DockPanel { Margin = new Thickness(0, 0, 0, 8), Children = { firstAside, Head("First frame", 0) } }, _vidFirstZone } });

        // 4. SHOT: Duration, Frame rate and Aspect in a row, Quality under them with the VRAM estimate as a meter
        _vidSeconds = Field("VideosSeconds", $"Seconds, {VideoGen.MinSeconds} to {VideoGen.MaxSecondsFor(_settings.VideoGen.SplitShots)}");
        _vidFps = Field("VideosFps", "Frames per second, 1 to 60");
        foreach (var box in new[] { _vidSeconds, _vidFps })
        {
            box.LostKeyboardFocus += (_, _) => ReadVideoSettings();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) ReadVideoSettings(); };
        }
        FrameworkElement Stepper(TextBox box, string unit, Func<int> max)
        {
            (box.BorderThickness, box.Background, box.HorizontalContentAlignment, box.Padding, box.Height) = (new Thickness(0), Brushes.Transparent, HorizontalAlignment.Center, new Thickness(0), 30);
            Button Step(string text, int by)
            {
                var b = new Button { Content = text, Style = (Style)FindResource("BareButton"), Width = 28, FontSize = 15, Focusable = false, VerticalContentAlignment = VerticalAlignment.Center,
                    Padding = new Thickness(9, 4, 0, 4), ToolTip = by < 0 ? "Less" : "More" };
                b.SetResourceReference(ForegroundProperty, "Muted");
                b.Click += (_, _) =>
                {
                    var v = int.TryParse(box.Text.Trim(), out var n) ? n : 0;
                    box.Text = Math.Clamp(v + by, 1, max()).ToString();
                    ReadVideoSettings();
                };
                return b;
            }
            var minus = Step("−", -1);
            var plus = Step("+", 1);
            var u = Muted(unit, 12);
            (u.VerticalAlignment, u.Margin) = (VerticalAlignment.Center, new Thickness(0, 0, 2, 0));
            DockPanel.SetDock(minus, Dock.Left);
            DockPanel.SetDock(plus, Dock.Right);
            DockPanel.SetDock(u, Dock.Right);
            var border = new Border { BorderThickness = new Thickness(1), Height = 32, Child = new DockPanel { Children = { minus, plus, u, box } } };
            border.SetResourceReference(Border.BackgroundProperty, "Field");
            border.SetResourceReference(Border.BorderBrushProperty, "Border");
            border.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
            return border;
        }
        // Aspect: its segments are the face of a ComboBox that holds the choice (the page reads it as before)
        _vidAspect = new ComboBox { Tag = "VideosAspect", ItemsSource = VideoGen.Aspects };
        var aspectSegs = new StackPanel { Orientation = Orientation.Horizontal, ToolTip = "Text to video only: a first frame keeps its own shape" };
        foreach (var a in VideoGen.Aspects)
        {
            var seg = new RadioButton { Content = a, GroupName = "VideosAspectSeg", Style = (Style)FindResource("HeaderSeg"), Tag = "VideosAspect" + a, Padding = new Thickness(9, 4, 9, 4) };
            seg.Click += (_, _) => _vidAspect.SelectedItem = a;
            aspectSegs.Children.Add(seg);
        }
        _vidAspect.SelectionChanged += (_, _) =>
        {
            foreach (RadioButton seg in aspectSegs.Children)
                seg.IsChecked = (string)seg.Content == _vidAspect.SelectedItem as string;
        };
        _vidAspect.IsEnabledChanged += (_, _) => (aspectSegs.IsEnabled, aspectSegs.Opacity) = (_vidAspect.IsEnabled, _vidAspect.IsEnabled ? 1 : 0.4);
        var aspectBox = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(2), Height = 32, HorizontalAlignment = HorizontalAlignment.Left, Child = aspectSegs };
        aspectBox.SetResourceReference(Border.BorderBrushProperty, "Border");
        aspectBox.SetResourceReference(Border.BackgroundProperty, "Field");
        aspectBox.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        int Box(TextBox box, int fallback, int lo, int hi) => Math.Clamp(int.TryParse(box.Text.Trim(), out var v) ? v : fallback, lo, hi);
        int Estimated(int seconds) => _settings.VideoGen.SplitShots && seconds >= 10 ? VideoGen.ShotMax : seconds; // a split video renders a shot at a time
        var (quality, showQuality) = VideoQualityBlock("VideosQuality", () => (Estimated(Box(_vidSeconds, _settings.VideoGen.Seconds, VideoGen.MinSeconds, VideoGen.MaxSecondsFor(_settings.VideoGen.SplitShots))),
            Box(_vidFps, _settings.VideoGen.Fps, 1, 60), VideoSource(_vidFirst, _vidAspect.SelectedItem as string ?? VideoGen.Aspects[0])), meter: true);
        _vidQualityShow = showQuality;
        foreach (var box in new[] { _vidSeconds, _vidFps })
            box.TextChanged += (_, _) => _vidQualityShow?.Invoke();
        _vidAspect.SelectionChanged += (_, _) => _vidQualityShow?.Invoke();
        quality.Margin = new Thickness(0, 14, 0, 0);
        FrameworkElement Cell(UIElement label, UIElement control, double left, double right) =>
            new StackPanel { Margin = new Thickness(left, 0, right, 0), Children = { label, control } };
        TextBlock CellLabel(string text) { var t = Muted(text, 12); t.Margin = new Thickness(0, 0, 0, 5); return t; }
        _vidAspectLabel = CellLabel("Aspect");
        (_vidAspectLabel.TextWrapping, _vidAspectLabel.TextTrimming) = (TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
        var shotRow = new UniformGrid { Rows = 1, Children = {
            Cell(CellLabel("Duration"), Stepper(_vidSeconds, "s", () => VideoGen.MaxSecondsFor(_settings.VideoGen.SplitShots)), 0, 5),
            Cell(CellLabel("Frame rate"), Stepper(_vidFps, "fps", () => 60), 5, 5),
            Cell(_vidAspectLabel, aspectBox, 5, 0) } };
        var shotSection = Section(new StackPanel { Children = { Head("Shot", 8), shotRow, quality } });

        // 5. LOOK: Fast or Quality sets the first frame's strength and compression to its defaults; Fine-tune shows both sliders, which stay
        // the owner's to adjust
        var vs = _settings.VideoGen;
        (vs.FrameStrength, vs.Compression) = (VideoGen.ClampStrength(vs.FrameStrength), Math.Clamp(vs.Compression, 0, 100));
        (Slider Bar, TextBlock Value) Knob(string tag, string name, double lo, double hi, double step, double value, string tip)
        {
            var bar = new Slider { Tag = tag, Minimum = lo, Maximum = hi, TickFrequency = step, IsSnapToTickEnabled = true, SmallChange = step, LargeChange = step * 5,
                IsMoveToPointEnabled = true, Value = value, VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
            System.Windows.Automation.AutomationProperties.SetName(bar, name);
            var text = new TextBlock { Tag = tag + "Value", FontSize = 12, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            return (bar, text);
        }
        var (strength, strengthText) = Knob("VideosStrength", "First frame strength", VideoGen.MinStrength, VideoGen.MaxStrength, 0.05, vs.FrameStrength,
            "How firmly the video keeps the first frame: 1.0 holds the character and style, lower lets the model redraw them");
        var (compression, compressionText) = Knob("VideosCompression", "Compression", 0, 100, 1, vs.Compression,
            "How much the first frame is compressed before rendering: less keeps faces and detail, more gives the model room to move");
        Button? tuneToggle = null;
        StackPanel tune = null!;
        var lookSummary = Muted("", 12);
        (lookSummary.VerticalAlignment, lookSummary.Margin, lookSummary.TextWrapping, lookSummary.TextTrimming) = (VerticalAlignment.Center, new Thickness(12, 0, 8, 0), TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
        lookSummary.Tag = "VideosLookSummary";
        void ShowKnobs()
        {
            (strengthText.Text, compressionText.Text) = ($"{vs.FrameStrength:0.00}", $"{vs.Compression} %");
            var h3 = vs.Model == VideoGen.MiniMaxH3; // its steps follow the mode; the first frame's strength and compression are LTX's
            lookSummary.Text = h3 ? VideoGen.H3StepsText(vs.Mode) : $"Strength {vs.FrameStrength:0.00} · Compression {vs.Compression} %";
            if (tuneToggle is not null)
                tuneToggle.Visibility = h3 ? Visibility.Collapsed : Visibility.Visible;
            if (h3 && tune is not null)
                tune.Visibility = Visibility.Collapsed;
        }
        strength.ValueChanged += (_, _) =>
        {
            if (VideoGen.ClampStrength(strength.Value) is var v && v != vs.FrameStrength) { vs.FrameStrength = v; ShowKnobs(); VideoSettingsEdited(); }
        };
        compression.ValueChanged += (_, _) =>
        {
            if ((int)Math.Round(compression.Value) is var v && v != vs.Compression) { vs.Compression = v; ShowKnobs(); VideoSettingsEdited(); }
        };
        RadioButton Mode(string text, string mode, double s, int c, string tip)
        {
            var b = new RadioButton { Content = text, Tag = "VideosMode" + text, GroupName = "VideosMode", Style = (Style)FindResource("HeaderSeg"), ToolTip = tip, IsChecked = vs.Mode == mode };
            b.Click += (_, _) =>
            {
                vs.Mode = mode;
                (strength.Value, compression.Value) = (s, c); // their ValueChanged saves them
                ShowKnobs(); // H3's steps
                VideoSettingsEdited();
            };
            return b;
        }
        var modes = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = {
                Mode("FAST", "fast", VideoGen.FastStrength, VideoGen.FastCompression, $"First frame strength {VideoGen.FastStrength:0.0}, compression {VideoGen.FastCompression} %: the original workflow. MiniMax H3: a 4-step turbo LoRA at 4 steps"),
                Mode("BALANCED", "balanced", VideoGen.BalancedStrength, VideoGen.BalancedCompression, $"First frame strength {VideoGen.BalancedStrength:0.00}, compression {VideoGen.BalancedCompression} %. MiniMax H3: the 8-step turbo LoRA at 8 steps"),
                Mode("QUALITY", "quality", VideoGen.QualityStrength, VideoGen.QualityCompression, $"First frame strength {VideoGen.QualityStrength:0.0}, compression {VideoGen.QualityCompression} %: keeps the character's face and style. MiniMax H3: the 8-step turbo LoRA at 12 steps"),
                Mode("ULTRA", "ultra", VideoGen.QualityStrength, VideoGen.QualityCompression, "MiniMax H3: 20 steps without a turbo LoRA, the slowest and finest. LTX: as Quality") } } };
        modes.SetResourceReference(Border.BorderBrushProperty, "Border");
        modes.SetResourceReference(Border.BackgroundProperty, "Field");
        modes.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        ShowKnobs();
        Grid KnobRow(string name, Slider bar, TextBlock value)
        {
            var label = Muted(name, 12.5);
            label.VerticalAlignment = VerticalAlignment.Center;
            var g = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            Grid.SetColumn(bar, 1);
            Grid.SetColumn(value, 2);
            g.Children.Add(label);
            g.Children.Add(bar);
            g.Children.Add(value);
            return g;
        }
        tune = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0), Children = { KnobRow("First frame strength", strength, strengthText), KnobRow("Compression", compression, compressionText) } };
        (tuneToggle, _, _) = Fold("Fine-tune", "VideosFineTune", tune);
        ShowKnobs();
        DockPanel.SetDock(modes, Dock.Left);
        DockPanel.SetDock(tuneToggle, Dock.Right);
        var lookSection = Section(new StackPanel { Children = { Head("Look", 8), new DockPanel { Children = { modes, tuneToggle, lookSummary } }, tune } });

        // 6. OPTIONS: switches, each with one line on what it does; the row's words toggle it too
        FrameworkElement Option(CheckBox box, string title, string note, double top)
        {
            (box.Style, box.VerticalAlignment, box.Margin) = ((Style)FindResource("ToggleSwitch"), VerticalAlignment.Center, new Thickness(12, 0, 0, 0));
            System.Windows.Automation.AutomationProperties.SetName(box, title);
            var t = new TextBlock { Text = title, FontSize = 13 };
            t.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            DockPanel.SetDock(box, Dock.Right);
            var row = new DockPanel { Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(0, top, 0, 0), Children = { box, new StackPanel { Children = { t, Muted(note, 11.5) } } } };
            row.MouseLeftButtonUp += (_, e) =>
            {
                if (e.Handled)
                    return; // the switch itself: it toggled
                box.IsChecked = box.IsChecked != true;
                box.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            };
            return row;
        }
        _vidSplit = new CheckBox { Tag = "VideosSplitShots", IsChecked = vs.SplitShots,
            ToolTip = "Videos of 6 s or more. MiniMax H3: the planner writes the story from your prompt, a picture is painted and checked for each shot, and the film renders in one pass, or in parts that meet at a cut when it is over 20 s or the Quality picked is too fine for your card at once. LTX: shots of 3 to 6 s, joined. Up to 30 s." };
        _vidSplit.Click += (_, _) =>
        {
            vs.SplitShots = _vidSplit.IsChecked == true;
            _vidSeconds.ToolTip = $"Seconds, {VideoGen.MinSeconds} to {VideoGen.MaxSecondsFor(vs.SplitShots)}";
            ReadVideoSettings(); // off: Duration back to at most 20
            _vidQualityShow?.Invoke();
            RefreshVideoSetup(); // H3: the checklist adds or drops its reference build
        };
        _vidPlan = new CheckBox { Tag = "VideosUsePlanner", IsChecked = vs.UsePlanner,
            ToolTip = "On: the shot planner splits long videos into shots, or rewrites the prompt into the video model's own format. Off: the prompt goes to the model as typed, as one clip." };
        _vidPlan.Click += (_, _) =>
        {
            vs.UsePlanner = _vidPlan.IsChecked == true;
            _vidSplit.IsEnabled = vs.UsePlanner;
            if (!vs.UsePlanner && _vidSplit.IsChecked == true)
            {
                _vidSplit.IsChecked = false; // no planner, no shots
                _vidSplit.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }
            VideoSettingsEdited();
        };
        _vidSplit.IsEnabled = vs.UsePlanner;
        _vidUpscale = new CheckBox { Tag = "VideosUpscale", IsChecked = vs.Upscale,
            ToolTip = "Each finished video is upscaled to 1080p with Real-ESRGAN's anime video model (about 45 MB, installed from the setup window). Adds a minute or two per video." };
        _vidUpscale.Click += (_, _) =>
        {
            vs.Upscale = _vidUpscale.IsChecked == true;
            VideoSettingsEdited();
            RefreshVideoSetup(); // the setup card and window list the upscaler while it's missing
            if (vs.Upscale && VideoSetup.UpscalerExe() is null)
                ShowVideoSetupWindow();
        };
        _vidTwos = new CheckBox { Tag = "VideosOnTwos", IsChecked = vs.OnTwos, ToolTip = "Holds every other frame for two, like hand-drawn anime on 2s: 12 drawings a second in a 24 fps video. Applied to the finished video; the sound is unchanged." };
        _vidTwos.Click += (_, _) => { vs.OnTwos = _vidTwos.IsChecked == true; VideoSettingsEdited(); };
        _vidReplan = new CheckBox { Tag = "VideosReplanShots", IsChecked = vs.ReplanShots,
            ToolTip = "Off: a split video with the same prompt and duration as an earlier one reuses its shots, so a regenerate changes only the seed. On: the shots are planned again." };
        _vidReplan.Click += (_, _) => { vs.ReplanShots = _vidReplan.IsChecked == true; VideoSettingsEdited(); };
        _vidUpscaleSize = new ComboBox { Tag = "VideosUpscaleSize", HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = VideoGen.UpscaleSizes.Select(s => s.Name).ToList(),
            SelectedIndex = Array.FindIndex(VideoGen.UpscaleSizes, s => s.Height == VideoGen.UpscaleSize(vs.UpscaleHeight)),
            ToolTip = "The upscale's size. 4K takes about four times as long as 1080p and its frames need several GB of free disk while it runs." };
        System.Windows.Automation.AutomationProperties.SetName(_vidUpscaleSize, "Upscale size");
        _vidUpscaleSize.SelectionChanged += (_, _) =>
        {
            if (_vidUpscaleSize.SelectedIndex < 0 || VideoGen.UpscaleSizes[_vidUpscaleSize.SelectedIndex].Height == vs.UpscaleHeight)
                return;
            vs.UpscaleHeight = VideoGen.UpscaleSizes[_vidUpscaleSize.SelectedIndex].Height;
            VideoSettingsEdited();
        };
        var upscaleRow = new StackPanel { Margin = new Thickness(0, 8, 0, 0), Children = {
            Option(_vidUpscale, "Upscale finished videos", "Real-ESRGAN's anime model sharpens each finished video to the size below.", 0),
            new Border { Margin = new Thickness(0, 6, 0, 0), Child = Row("Upscale size", _vidUpscaleSize) } } };
        var twosRow = Option(_vidTwos, "Anime timing (on 2s)", "Every other frame held for two: 12 drawings a second. Sound unchanged.", 0);
        var twosLine = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 0), Margin = new Thickness(0, 8, 0, 0), Child = twosRow };
        twosLine.SetResourceReference(Border.BorderBrushProperty, "Border");
        // Shot planner: the worker that writes the shots (the chat's worker picker's list), the Lead unless picked
        _vidPlanner = new ComboBox { Tag = "VideosPlanner", HorizontalAlignment = HorizontalAlignment.Stretch,
            ToolTip = "The model that splits a long video's prompt into shots, for this tab, the phone and chats. The Lead unless you pick another." };
        System.Windows.Automation.AutomationProperties.SetName(_vidPlanner, "Shot planner");
        ShowVideoPlanner();
        _vidPlanner.DropDownOpened += (_, _) => ShowVideoPlanner(); // workers added or removed since
        _vidPlanner.SelectionChanged += (_, _) =>
        {
            if (_vidPlanner.SelectedItem is not ComboBoxItem { Tag: string role } || role == ShotPlannerRole())
                return;
            vs.ShotPlanner = role == "planner" ? "" : role; // the Lead is stored as ""
            VideoSettingsEdited();
            ShowEfforts();
            RefreshExtras(); // chats plan with it from the next message
        };
        _vidEffort = EffortBox(new ComboBox { Tag = "VideosEffort", HorizontalAlignment = HorizontalAlignment.Stretch });
        _vidEffortRow = Row("Effort", _vidEffort); // shown for a Claude planner
        ShowEfforts();
        var optionsSection = Section(new StackPanel { Children = { Head("Options", 8),
            Option(_vidPlan, "Use the shot planner", "Off: the prompt goes to the model as typed, as one clip, with no shots.", 0),
            new Border { Margin = new Thickness(0, 8, 0, 0), Child = Option(_vidSplit, "Direct longer videos", "6 s or more. MiniMax H3: writes the story, paints and checks each shot, films it in one pass. LTX: 3–6 s shots, joined.", 0) },
            new Border { Margin = new Thickness(0, 8, 0, 0), Child = Row("Shot planner", _vidPlanner) },
            _vidEffortRow,
            new Border { Margin = new Thickness(0, 8, 0, 0), Child = Option(_vidReplan, "Plan the shots again", "Off: the same prompt and duration reuse the last video's shots; only the seed changes.", 0) }, upscaleRow, twosLine } });

        // 7. ADVANCED (folded): Seed, Startup arguments with Add Sage Attention, Chats can make videos
        _vidSeed = Field("VideosSeed", "Empty: a random seed (recorded with the video)");
        _vidArgs = Field("VideosArgs", "Extra ComfyUI startup flags, e.g. --use-sage-attention");
        _vidArgs.FontFamily = AppFonts.Mono;
        _vidArgs.LostKeyboardFocus += (_, _) =>
        {
            (_settings.VideoGen.StartupArgs, _settings.VideoGen.StartupArgsSet) = (_vidArgs.Text.Trim(), true);
            _settings.Save();
        };
        _vidSage = Small("Add Sage Attention", "VideosSage", AddVideoSageAsync);
        _vidSage.ToolTip = "Installs Sage Attention into the video engine's Python (faster renders) and adds its flag";
        DockPanel.SetDock(_vidSage, Dock.Right);
        _vidChats = new CheckBox { Tag = "VideosChats" };
        _vidChats.Click += (_, _) =>
        {
            _settings.VideoGen.ChatsCanMakeVideos = _vidChats.IsChecked == true;
            VideoSettingsEdited();
        };
        var advanced = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0), Children = {
            Row("Seed", _vidSeed), Row("Startup arguments", new DockPanel { Children = { _vidSage, _vidArgs } }),
            Option(_vidChats, "Chats can make videos", "Lets the chat model call generate_video", 12) } };
        var (advancedToggle, _, _) = Fold("Advanced", "VideosAdvanced", advanced, head: true);
        var advancedSection = Section(new StackPanel { Children = { advancedToggle, advanced } }, last: true);

        // 8. GENERATE, always in view under the scrolling sections: the queue count, Cancel (the page's videos and setup), Generate
        _vidGenerate = new Button { Content = "Generate", Tag = "VideosGenerate", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(22, 8, 22, 8), FontSize = 14 };
        _vidGenerate.Click += async (_, _) => await GenerateVideoAsync();
        _vidQueueText = Muted("", 12);
        (_vidQueueText.VerticalAlignment, _vidQueueText.Tag) = (VerticalAlignment.Center, "VideosQueue");
        _vidCancel = new Button { Content = "Cancel", Tag = "VideosCancel", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(12, 5, 12, 5), Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 10, 0) };
        _vidCancel.Click += (_, _) => { _vidSetupCts?.Cancel(); CancelVideos(); };
        foreach (var e in new FrameworkElement[] { _vidGenerate, _vidCancel })
            DockPanel.SetDock(e, Dock.Right);
        var footer = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(18, 12, 18, 12), Child = new DockPanel { Children = { _vidGenerate, _vidCancel, _vidQueueText } } };
        footer.SetResourceReference(Border.BorderBrushProperty, "Border");

        // the card: the sections scroll above the footer; the prompt takes the height they leave
        var content = new Grid();
        var sections = new FrameworkElement[] { sourceSection, _vidBoard, promptsSection, firstSection, shotSection, lookSection, optionsSection, advancedSection };
        for (var i = 0; i < sections.Length; i++)
        {
            content.RowDefinitions.Add(new RowDefinition { Height = sections[i] == promptsSection ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetRow(sections[i], i);
            content.Children.Add(sections[i]);
        }
        var scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        scroll.ScrollChanged += (_, e) => { if (e.ViewportHeightChange != 0) content.MinHeight = e.ViewportHeight; }; // the sections fill the card until they need to scroll
        var cardGrid = new Grid();
        cardGrid.RowDefinitions.Add(new RowDefinition());
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(footer, 1);
        cardGrid.Children.Add(scroll);
        cardGrid.Children.Add(footer);
        foreach (var field in new Control[] { _vidModel, _vidEncoder, _vidSeed, _vidArgs, _vidToken })
        {
            field.SetResourceReference(Control.BackgroundProperty, "Field");
            field.SetResourceReference(Control.BorderBrushProperty, "Border");
        }
        var card = new Border { Child = cardGrid, BorderThickness = new Thickness(1), Tag = "VideosCard", ClipToBounds = true };
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
        card.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");

        // right: the stage (the video playing, play/pause and a scrubber), the progress, status, VRAM hint and the gallery
        _vidPlayer = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Stop, ScrubbingEnabled = true, Stretch = Stretch.Uniform, Tag = "VideosPlayer" };
        _vidPlaceholder = Muted("Generated videos appear here", 13);
        (_vidPlaceholder.HorizontalAlignment, _vidPlaceholder.VerticalAlignment, _vidPlaceholder.IsHitTestVisible) = (HorizontalAlignment.Center, VerticalAlignment.Center, false);
        _vidPlay = new Button { Content = "\uE768", Tag = "VideosPlay", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Style = (Style)FindResource("GhostButton"), Padding = new Thickness(9, 3, 9, 3), ToolTip = "Play or pause" };
        _vidScrub = new Slider { Tag = "VideosScrub", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), IsMoveToPointEnabled = true };
        var playing = false;
        var moving = false; // the timer sets the slider: no seek back
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        tick.Tick += (_, _) => { moving = true; _vidScrub.Value = _vidPlayer.Position.TotalSeconds; moving = false; };
        void Play(bool on)
        {
            playing = on;
            if (on) { _vidPlayer.Play(); tick.Start(); } else { _vidPlayer.Pause(); tick.Stop(); }
            _vidPlay.Content = on ? "\uE769" : "\uE768";
        }
        _vidPlay.Click += (_, _) => Play(!playing && _vidPlayer.Source is not null);
        _vidPlayer.MediaOpened += (_, _) => _vidScrub.Maximum = _vidPlayer.NaturalDuration.HasTimeSpan ? _vidPlayer.NaturalDuration.TimeSpan.TotalSeconds : 0;
        _vidPlayer.MediaEnded += (_, _) => { _vidPlayer.Position = TimeSpan.Zero; Play(false); };
        _vidScrub.ValueChanged += (_, _) => { if (!moving) _vidPlayer.Position = TimeSpan.FromSeconds(_vidScrub.Value); };
        _vidPlayer.Tag = (Action<bool>)Play; // ShowVideo starts it
        var volume = Markdown.VolumeButton(_vidPlayer);
        volume.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(_vidPlay, Dock.Left);
        DockPanel.SetDock(volume, Dock.Right);
        var controls = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { _vidPlay, volume, _vidScrub } };
        DockPanel.SetDock(controls, Dock.Bottom);
        var stage = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(12), ClipToBounds = true,
            Child = new DockPanel { Children = { controls, new Grid { Children = { _vidPlayer, _vidPlaceholder } } } } };
        stage.SetResourceReference(Border.BackgroundProperty, "Panel");
        stage.SetResourceReference(Border.BorderBrushProperty, "Border");
        stage.SetResourceReference(Border.CornerRadiusProperty, "CardRadius");
        _vidProgress = new ProgressBar { Height = 4, Maximum = 100, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0) };
        _vidStatus = Muted("", 12);
        (_vidStatus.Tag, _vidStatus.Margin) = ("VideosStatus", new Thickness(0, 6, 0, 0));
        _vidVramHint = Muted("A video needs the whole GPU: chat models are unloaded while it renders and come back after.", 11.5);
        _vidVramHint.Margin = new Thickness(0, 4, 0, 0);
        _vidGallery = new StackPanel { Orientation = Orientation.Horizontal, Tag = "VideosGallery" };
        _vidGalleryHead = Muted("", 11);
        DockPanel.SetDock(_vidGalleryHead, Dock.Right);
        var galleryScroll = new ScrollViewer { Content = _vidGallery, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Height = 122, Margin = new Thickness(0, 8, 0, 0) };
        galleryScroll.PreviewMouseWheel += (_, e) => { galleryScroll.ScrollToHorizontalOffset(galleryScroll.HorizontalOffset - e.Delta); e.Handled = true; };
        var galleryCard = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(18, 12, 18, 10), Margin = new Thickness(0, 12, 0, 0),
            Child = new StackPanel { Children = { new DockPanel { Children = { _vidGalleryHead, Head("Gallery", 0) } }, galleryScroll } } };
        galleryCard.SetResourceReference(Border.BackgroundProperty, "Card");
        galleryCard.SetResourceReference(Border.BorderBrushProperty, "Border");
        galleryCard.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        var right = new Grid { Tag = "VideosRight", Margin = new Thickness(16, 0, 0, 0) };
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 120 });
        foreach (var _ in new[] { 1, 2, 3, 4 })
            right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (var (element, row) in new (UIElement, int)[] { (stage, 0), (_vidProgress, 1), (_vidStatus, 2), (_vidVramHint, 3), (galleryCard, 4) })
        {
            Grid.SetRow(element, row);
            right.Children.Add(element);
        }

        // the header: the title left, CONNECTION (this PC only) in a pill exactly centred, the model badge right
        var title = new TextBlock { Text = "Video Generation", FontFamily = (FontFamily)FindResource("DisplayFont"), FontSize = 18, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var local = new RadioButton { Content = "THIS PC", GroupName = "VideosConnection", Style = (Style)FindResource("HeaderSeg"), IsChecked = true, ToolTip = "Videos render on this PC" };
        var primaryPc = new RadioButton { Content = "PRIMARY PC", GroupName = "VideosConnection", Style = (Style)FindResource("HeaderSeg"), Visibility = Visibility.Collapsed, ToolTip = "Videos render on the primary PC" };
        (_vidThisPc, _vidPrimaryPc) = (local, primaryPc);
        void RenderOn(string where) // only while the choice is offered: the lone THIS PC pill changes nothing
        {
            if (!VideoBothReady)
                return;
            _settings.VideoGen.RenderOn = where;
            VideoSettingsEdited();
            RefreshVideoSetup();
        }
        local.Click += (_, _) => RenderOn("this");
        primaryPc.Click += (_, _) => RenderOn("primary");
        var segments = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left, Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { local, primaryPc } } };
        segments.SetResourceReference(Border.BorderBrushProperty, "Border");
        segments.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        var connectionHead = Head("Connection", 3);
        (connectionHead.FontSize, connectionHead.Margin) = (9, new Thickness(4, 0, 0, 3));
        var pill = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(30), Padding = new Thickness(20, 6, 20, 6), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Child = new StackPanel { Children = { connectionHead, segments } } };
        pill.SetResourceReference(Border.BackgroundProperty, "Panel");
        pill.SetResourceReference(Border.BorderBrushProperty, "Border");
        var badgeText = new TextBlock { Text = "LTX 2.5", FontSize = 11, FontFamily = AppFonts.Mono };
        badgeText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var badge = new Border { Child = badgeText, Padding = new Thickness(10, 3, 10, 3), CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        badge.SetResourceReference(Border.BackgroundProperty, "Hover");
        badge.SetResourceReference(Border.BorderBrushProperty, "Border");
        var header = new Grid { MinHeight = 56, Margin = new Thickness(0, 0, 0, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        foreach (var (element, column) in new (UIElement, int)[] { (title, 0), (pill, 1), (badge, 2) })
        {
            Grid.SetColumn(element, column);
            header.Children.Add(element);
        }

        // the card about 575 wide, narrower (to 420) as the window narrows, the right column the rest (as Images)
        var page = new Grid { Tag = "VideosPage", Margin = new Thickness(19, 8, 19, 16) };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        var leftColumn = new ColumnDefinition { Width = new GridLength(575) };
        page.ColumnDefinitions.Add(leftColumn);
        page.ColumnDefinitions.Add(new ColumnDefinition());
        page.SizeChanged += (_, e) => leftColumn.Width = new GridLength(Math.Clamp(e.NewSize.Width - 560, 420, 575));
        Grid.SetColumnSpan(header, 2);
        Grid.SetRow(card, 1);
        Grid.SetRow(right, 1);
        Grid.SetColumn(right, 1);
        page.Children.Add(header);
        page.Children.Add(card);
        page.Children.Add(right);
        VideosView.Children.Add(page);

        // a picture dropped anywhere on the page becomes the first frame (preview events: the prompt boxes don't take it)
        VideosView.Background ??= Brushes.Transparent;
        VideosView.AllowDrop = true;
        var hoverOff = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) }; // drag-over repeats while the picture is over the page
        hoverOff.Tick += (_, _) => { hoverOff.Stop(); FirstFrameHover(false); };
        void Over(object _, DragEventArgs e)
        {
            if (DroppedImage(e) is null)
                return;
            (e.Effects, e.Handled) = (DragDropEffects.Copy, true);
            FirstFrameHover(true);
            hoverOff.Stop();
            hoverOff.Start();
        }
        VideosView.PreviewDragEnter += Over;
        VideosView.PreviewDragOver += Over;
        VideosView.PreviewDrop += (_, e) =>
        {
            hoverOff.Stop();
            FirstFrameHover(false);
            if (DroppedImage(e) is not { } path)
                return;
            e.Handled = true;
            if (!_vidFirstZone.IsEnabled)
                Toast("Press Reset on the storyboard to change the first frame", "#F7C873");
            else
                SetFirstFrame(KeepOwnPicture(path));
        };

        ApplyVideoSettings(_settings.VideoGen);
        VideoSettingsChanged += () => // the chat chip's video column changed them
        {
            _vidChats.IsChecked = _settings.VideoGen.ChatsCanMakeVideos;
            _vidModel.SelectedIndex = VideoGen.ModelIndex(_settings.VideoGen.Model);
            ShowVideoEncoder();
            RefreshVideoSetup(); // the checklist: that model's files
            if (_vidSeconds.Text != _settings.VideoGen.Seconds.ToString())
                _vidSeconds.Text = _settings.VideoGen.Seconds.ToString();
            // the web app's page: split, on 2s, the mode and its sliders
            (_vidSplit.IsChecked, _vidTwos.IsChecked, _vidReplan.IsChecked, _vidPlan.IsChecked, _vidSplit.IsEnabled, _vidUpscale.IsChecked) = (vs.SplitShots, vs.OnTwos, vs.ReplanShots, vs.UsePlanner, vs.UsePlanner, vs.Upscale);
            _vidUpscaleSize.SelectedIndex = Array.FindIndex(VideoGen.UpscaleSizes, x => x.Height == VideoGen.UpscaleSize(vs.UpscaleHeight));
            (strength.Value, compression.Value) = (vs.FrameStrength, vs.Compression);
            foreach (RadioButton m in ((StackPanel)modes.Child).Children)
                m.IsChecked = (string)m.Tag == "VideosMode" + vs.Mode.ToUpperInvariant();
            ShowKnobs();
            ShowVideoPlanner();
            _vidQualityShow?.Invoke();
            ShowVideoStoryboard(); // also re-applies the lock over the switches set above
        };
        VideoChanged += ShowVideoState;
        ShowVideoState();
    }

    private void SetFirstFrame(string path)
    {
        _vidFirst = path;
        var has = path.Length > 0;
        _vidFirstText.Text = has ? Path.GetFileName(path) : "Drop a picture, or click to browse";
        _vidFirstText.ToolTip = has ? path : null;
        ImageSource? thumb = null;
        if (has)
            try
            {
                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit();
                (bitmap.CacheOption, bitmap.DecodePixelWidth, bitmap.UriSource) = (System.Windows.Media.Imaging.BitmapCacheOption.OnLoad, 192, new Uri(path));
                bitmap.EndInit();
                bitmap.Freeze();
                thumb = bitmap;
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException) { } // gone or not a picture: the icon
        _vidFirstThumb.Source = thumb;
        (_vidFirstThumb.Visibility, _vidFirstIcon.Visibility) = thumb is null ? (Visibility.Collapsed, Visibility.Visible) : (Visibility.Visible, Visibility.Collapsed);
        _vidFirstActs.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        _vidFirstZone.Cursor = has ? null : Cursors.Hand;
        var (w, h) = has ? VideoSource(path, VideoGen.Aspects[0]) : (0, 0);
        _vidFirstHint.Text = has ? $"{w}×{h} · its own shape is kept" : "PNG, JPG or WebP · anywhere on the page works too";
        _vidFirstHover?.Invoke(false); // solid once there is a picture
        _vidAspect.IsEnabled = !has;
        _vidAspectLabel.Text = has ? "Aspect · from the picture" : "Aspect";
        _settings.VideoGen.FirstFrame = path;
        _settings.Save();
        _vidQualityShow?.Invoke();
        ShowVideoStoryboard();
    }

    private void ApplyVideoSettings(VideoGenSettings s)
    {
        _vidPrompt.Text = s.Prompt;
        _vidNegative.Text = s.Negative;
        _vidSeconds.Text = s.Seconds.ToString();
        _vidFps.Text = s.Fps.ToString();
        _vidAspect.SelectedItem = VideoGen.Aspects.Contains(s.Aspect) ? s.Aspect : VideoGen.Aspects[0];
        _vidSeed.Text = s.Seed >= 0 ? s.Seed.ToString() : "";
        _vidArgs.Text = s.StartupArgs;
        _vidChats.IsChecked = s.ChatsCanMakeVideos;
        _vidSplit.IsChecked = s.SplitShots;
        _vidTwos.IsChecked = s.OnTwos;
        _vidReplan.IsChecked = s.ReplanShots;
        (_vidPlan.IsChecked, _vidSplit.IsEnabled, _vidUpscale.IsChecked) = (s.UsePlanner, s.UsePlanner, s.Upscale);
        _vidUpscaleSize.SelectedIndex = Array.FindIndex(VideoGen.UpscaleSizes, x => x.Height == VideoGen.UpscaleSize(s.UpscaleHeight));
        SetFirstFrame(s.FirstFrame); // redraws the Quality line
    }

    // The page's values into the settings (saved): Duration clamped to 1-20 s (30 with shots) and Frame rate to 1-60, the boxes showing what is used.
    private VideoGenSettings ReadVideoSettings()
    {
        var s = _settings.VideoGen;
        s.Seconds = Math.Clamp(int.TryParse(_vidSeconds.Text.Trim(), out var sec) ? sec : s.Seconds, VideoGen.MinSeconds, VideoGen.MaxSecondsFor(s.SplitShots));
        s.Fps = Math.Clamp(int.TryParse(_vidFps.Text.Trim(), out var fps) ? fps : s.Fps, 1, 60);
        (_vidSeconds.Text, _vidFps.Text) = (s.Seconds.ToString(), s.Fps.ToString());
        (s.Prompt, s.Negative, s.FirstFrame) = (_vidPrompt.Text, _vidNegative.Text, _vidFirst);
        s.Aspect = _vidAspect.SelectedItem as string ?? VideoGen.Aspects[0];
        s.Seed = long.TryParse(_vidSeed.Text.Trim(), out var seed) && seed >= 0 ? seed : -1;
        VideoSettingsEdited();
        return s;
    }

    // The engine line, the model checklist, the band and Generate, from what is on this PC now. The first time the engine is ready
    // with no startup arguments chosen yet, Sage Attention (if the engine has it) puts its flag in the box.
    private void RefreshVideoSetup()
    {
        if (_vidBand is null)
            return;
        var engine = CurrentVideoEngine();
        var ready = VideoSourceReady(out var reason); // the primary PC's when videos render there: this PC's setup stays, but doesn't block
        var model = _settings.VideoGen.Model;
        var encoder = _settings.VideoGen.TextEncoder;
        var shots = _settings.VideoGen.SplitShots; // H3: its reference build too, listed and downloaded, never needed to be ready
        var missing = engine is null ? VideoGen.ModelsFor(model, encoder, shots) : VideoGen.MissingModels(VideoGen.ModelRoots(engine, _settings.VideoGen.ModelsFolder), model, encoder, shots);
        _vidEngineText.Text = engine is null ? "ComfyUI: not found" : $"ComfyUI ({engine.Source}): {Path.GetDirectoryName(engine.MainPy)}";
        _vidEngineText.ToolTip = engine?.MainPy;
        _vidInstall.Visibility = engine is null ? Visibility.Visible : Visibility.Collapsed;
        _vidFiles.Children.Clear(); // every file of the model and encoder: ✓ there, ✕ missing, with its size
        foreach (var file in VideoGen.ModelsFor(model, encoder, shots))
        {
            var gone = missing.Any(m => m.Name == file.Name);
            var mark = new TextBlock { Text = gone ? "✕" : "✓", Width = 16, FontSize = 12, Foreground = new SolidColorBrush(gone ? Color.FromRgb(0xF8, 0x71, 0x71) : Color.FromRgb(0x6B, 0xCB, 0x77)) };
            var size = new TextBlock { Text = $"{file.Size / (double)(1L << 30):0.0} GB", FontSize = 11.5, Margin = new Thickness(8, 0, 0, 0) };
            size.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var name = new TextBlock { Text = file.Name, FontFamily = AppFonts.Mono, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = file.Name };
            DockPanel.SetDock(mark, Dock.Left);
            DockPanel.SetDock(size, Dock.Right);
            _vidFiles.Children.Add(new DockPanel { Margin = new Thickness(12, 4, 12, 4), Children = { mark, size, name } });
        }
        _vidMissingText.Text = $"{missing.Count} missing · {missing.Sum(m => m.Size) / (double)(1L << 30):0.0} GB";
        _vidFilesFoot.Visibility = missing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _vidDownload.Visibility = engine is not null && missing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _vidSetupCard.Visibility = !VideoOnPrimary && (engine is null || missing.Count > 0 || _settings.VideoGen.Upscale && VideoSetup.UpscalerExe() is null) ? Visibility.Visible : Visibility.Collapsed;
        _vidSetupRedraw?.Invoke();
        _vidSage.IsEnabled = engine is not null && _vidSetupCts is null;
        _vidBand.Text = VideoOnPrimary ? $"Primary PC ({_settings.ShareHost}) · " + (ready ? "ready" : reason) : engine is null ? "Install video engine (ComfyUI) to make videos"
            : ready ? "This PC · ready" : reason;
        _vidBand.ToolTip = _vidBand.Text;
        var encoderName = VideoGen.EncoderNamesFor(model)[Math.Max(0, VideoGen.EncodersFor(model).ToList().IndexOf(VideoGen.ModelsFor(model, encoder)[1]))];
        _vidSourceText.Text = VideoGen.ShortName(model) + "  ·  " + encoderName.Replace(" (LTX 2.5)", "").Replace(" (community merge)", "").Replace(" (MiniMax H3)", "");
        _vidSourceDot.Fill = new SolidColorBrush(ready ? Color.FromRgb(0x6B, 0xCB, 0x77) : Color.FromRgb(0xF7, 0xC8, 0x73));
        _vidRtxNote.Text = model == VideoGen.MiniMaxH3 ? VideoGen.ModelNote(model) + " H3 renders at 24 fps with no negative prompt; Fast, Balanced and Quality run turbo LoRAs at 4, 8 and 12 steps, Ultra 20 steps without one."
            : "The LTX 2.5 model file is made for RTX 50-series cards.";
        _vidRtxNote.Visibility = model == VideoGen.Uncensored ? Visibility.Collapsed : Visibility.Visible;
        var needs = !ready && !VideoOnPrimary; // this PC's setup is missing something: the section opens once; on the primary PC it stays tucked away
        if (needs && !_vidNeededSetup)
            _vidShowSetup?.Invoke(true);
        _vidNeededSetup = needs;
        _vidGenerate.IsEnabled = ready && _vidSetupCts is null;
        var both = VideoBothReady; // Render on: offered only when either PC could render
        (_vidPrimaryPc.Visibility, _vidPrimaryPc.IsChecked, _vidThisPc.IsChecked) = (both ? Visibility.Visible : Visibility.Collapsed, both && VideoOnPrimary, !(both && VideoOnPrimary));
        _vidGenerate.ToolTip = ready ? null : reason;
        if (ready && !_settings.VideoGen.StartupArgsSet && !_vidSageChecked && engine is not null)
        {
            _vidSageChecked = true;
            _ = Task.Run(() => { try { return VideoSetup.HasSageAttention(engine); } catch (Exception) { return false; } }).ContinueWith(t =>
            {
                if (!t.Result || _settings.VideoGen.StartupArgsSet)
                    return;
                (_vidArgs.Text, _settings.VideoGen.StartupArgs, _settings.VideoGen.StartupArgsSet) = ("--use-sage-attention", "--use-sage-attention", true);
                _settings.Save();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    private void ShowVideoState()
    {
        if (_vidStatus is null)
            return;
        var (percent, status) = VideoState;
        var busy = VideoBusy;
        _vidProgress.Visibility = busy || _vidSetupCts is not null ? Visibility.Visible : Visibility.Collapsed;
        if (busy)
        {
            (_vidProgress.IsIndeterminate, _vidProgress.Value) = (percent <= 0, percent);
            _vidStatus.Text = percent > 0 ? $"{status} · {percent:0}%" : status;
        }
        else if (_vidSetupCts is null && status.Length > 0)
            _vidStatus.Text = status;
        var waiting = VideoQueue.Count - (busy && VideoQueue.Count > 0 ? 1 : 0);
        _vidQueueText.Text = waiting > 0 ? $"{waiting} queued" : "";
        _vidCancel.Visibility = busy || _vidSetupCts is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task GenerateVideoAsync()
    {
        var s = ReadVideoSettings();
        if (s.Prompt.Trim().Length == 0)
        {
            Toast("Write a prompt first", "#F7C873");
            return;
        }
        try
        {
            await EnqueuePlannedVideoAsync(new VideoJob(s.Prompt, s.Negative, s.FirstFrame.Length > 0 ? s.FirstFrame : null, s.Seconds, s.Fps, s.Seed, s.Aspect, s.Megapixels), false); // the queue shows it (ShowNewVideo)
        }
        catch (ComfyException) { } // the status line shows it (the queue's state)
    }

    // A page's video (this tab's or the web app's) was saved: the stage shows it, the gallery lists it; it plays only with the page in view.
    private void ShowNewVideo(string mp4)
    {
        if (_vidPlayer is null)
            return;
        ShowVideo(mp4);
        if (VideosView.Visibility != Visibility.Visible)
            ((Action<bool>)_vidPlayer.Tag)(false);
        RefreshVideoGallery();
    }

    // A setup step (install, model download, Sage Attention): one at a time, its progress in the bar and status, Cancel stops it.
    // true: the step finished (false: busy, cancelled or failed; its words are on the status line).
    private async Task<bool> RunVideoSetupAsync(string what, Func<CancellationToken, Task> work)
    {
        if (_vidSetupCts is not null || VideoBusy)
            return false;
        var ok = false;
        using var cts = _vidSetupCts = new CancellationTokenSource();
        RefreshVideoSetup();
        ShowVideoState();
        _vidStatus.Text = what + "…";
        try
        {
            await work(cts.Token);
            _vidStatus.Text = what + ": done";
            ok = true;
        }
        catch (Exception x) when (x is OperationCanceledException)
        {
            _vidStatus.Text = what + ": cancelled";
        }
        catch (Exception x) // any failure (InvalidDataException, TimeoutException, Win32Exception...) is shown, never thrown into the dispatcher
        {
            _vidStatus.Text = what + " failed: " + x.Message;
            Log($"Video setup ({what}): {x.Message}");
            if (x.Message.Contains("refused the download", StringComparison.OrdinalIgnoreCase))
                (_vidTokenRow.Visibility, _vidRetry) = (Visibility.Visible, true);
        }
        finally
        {
            _vidSetupCts = null;
            var result = _vidStatus.Text; // ShowVideoState would replace it with the queue's last status
            RefreshVideoSetup();
            ShowVideoState();
            _vidStatus.Text = result;
        }
        return ok;
    }

    private static string VideoGb(long bytes) => $"{bytes / 1e9:0.0} GB";

    private Task<bool> InstallVideoEngineAsync() => RunVideoSetupAsync("Installing the video engine", async ct =>
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; // follows GitHub's redirect to its CDN
        await VideoSetup.InstallAsync(http, new Progress<(long Done, long Total)>(p =>
        {
            (_vidProgress.IsIndeterminate, _vidProgress.Value) = (false, 100.0 * p.Done / Math.Max(1, p.Total));
            _vidStatus.Text = $"Downloading ComfyUI: {VideoGb(p.Done)} of {VideoGb(p.Total)}";
        }), ct);
    });

    // only: one file (the setup window's row), else every missing one.
    private Task<bool> DownloadVideoModelsAsync(string? only = null) => RunVideoSetupAsync(only is null ? "Downloading the models" : "Downloading " + only, async ct =>
    {
        var engine = CurrentVideoEngine() ?? throw new VideoSetupException("Install the video engine first.");
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan }; // HubDownloader follows the hub's redirects itself
        await VideoSetup.DownloadModelsAsync(http, VideoGen.ModelRoots(engine, _settings.VideoGen.ModelsFolder)[0], new Progress<HubProgress>(p =>
        {
            (_vidProgress.IsIndeterminate, _vidProgress.Value) = (false, 100.0 * p.DoneBytes / Math.Max(1, p.TotalBytes));
            _vidStatus.Text = $"Downloading {p.File}: {VideoGb(p.DoneBytes)} of {VideoGb(p.TotalBytes)}";
        }), ct, _settings.VideoGen.Model, _settings.VideoGen.TextEncoder, _settings.VideoGen.SplitShots, only);
        _vidTokenRow.Visibility = Visibility.Collapsed;
    });

    private Task<bool> InstallVideoUpscalerAsync() => RunVideoSetupAsync("Installing the upscaler", async ct =>
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; // follows GitHub's redirect to its CDN
        await VideoSetup.InstallUpscalerAsync(http, new Progress<(long Done, long Total)>(p =>
        {
            (_vidProgress.IsIndeterminate, _vidProgress.Value) = (false, 100.0 * p.Done / Math.Max(1, p.Total));
            _vidStatus.Text = $"Downloading the upscaler: {VideoGb(p.Done)} of {VideoGb(p.Total)}";
        }), ct);
    });

    private Task<bool> AddVideoSageAsync() => RunVideoSetupAsync("Adding Sage Attention", async ct =>
    {
        var engine = CurrentVideoEngine() ?? throw new VideoSetupException("Install the video engine first.");
        await VideoSetup.AddSageAttentionAsync(engine, new Progress<string>(line => _vidStatus.Text = line), ct);
        if (!_vidArgs.Text.Contains("--use-sage-attention"))
            _vidArgs.Text = (_vidArgs.Text.Trim() + " --use-sage-attention").Trim();
        (_settings.VideoGen.StartupArgs, _settings.VideoGen.StartupArgsSet) = (_vidArgs.Text, true);
        _settings.Save();
    });

    // Save on the token row: the token saved (never shown back), the box emptied, and a refused download tried again. A failed save
    // (DPAPI, the keys file) shows its message, never the token.
    internal Action<string>? _videoSaveTokenForSmoke; // --video-smoke: a save that throws
    private async Task SaveVideoTokenAsync()
    {
        if (_vidToken.Password.Trim().Length == 0)
            return;
        try { (_videoSaveTokenForSmoke ?? VideoSetup.SaveToken)(_vidToken.Password); }
        catch (Exception x)
        {
            _vidStatus.Text = "Couldn't save the token: " + x.Message;
            Toast("Couldn't save the Hugging Face token", "#F7C873");
            return;
        }
        _vidToken.Clear();
        Toast("Hugging Face token saved");
        if (_vidRetry)
        {
            _vidRetry = false;
            await DownloadVideoModelsAsync();
        }
    }

    private void UseVideoFolder()
    {
        var dialog = new OpenFolderDialog { Title = "A ComfyUI folder (the portable package's, or ComfyUI's own)" };
        if (dialog.ShowDialog(this) != true)
            return;
        if (VideoGen.FromFolder(dialog.FolderName) is null)
        {
            Toast("No ComfyUI with its Python in that folder", "#F7C873");
            return;
        }
        _settings.VideoGen.EngineFolder = dialog.FolderName;
        _settings.Save();
        RefreshVideoSetup();
    }

    // A tile's picture: the shell's thumbnail of the video (Explorer's, from its thumbnail cache), two at a time off the UI thread; the
    // glyph and the prompt (its tooltip still) give way to it. None (no thumbnailer for the file): the tile stays as it was.
    private static readonly SemaphoreSlim VideoThumbGate = new(2);
    private static async Task ShowVideoThumbAsync(string path, Border tile, UIElement glyph, UIElement label)
    {
        await VideoThumbGate.WaitAsync();
        BitmapSource? picture;
        try
        {
            var done = new TaskCompletionSource<BitmapSource?>();
            var thread = new Thread(() => done.SetResult(ShellThumb(path, 208))) { IsBackground = true }; // the shell's thumbnailers want STA
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            picture = await done.Task;
        }
        finally { VideoThumbGate.Release(); }
        if (picture is null)
            return;
        tile.Background = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
        glyph.Visibility = label.Visibility = Visibility.Collapsed;
    }

    private static BitmapSource? ShellThumb(string path, int size)
    {
        var bitmap = IntPtr.Zero;
        try
        {
            var iid = new Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"); // IShellItemImageFactory
            ShellItemImages(path, IntPtr.Zero, ref iid, out var images);
            images.GetImage(new ThumbSize { Cx = size, Cy = size }, 0x1 | 0x8, out bitmap); // SIIGBF_BIGGERSIZEOK | SIIGBF_THUMBNAILONLY: never the file's icon
            var source = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        catch (Exception x) when (x is COMException or ArgumentException or FileNotFoundException or UnauthorizedAccessException) { return null; }
        finally
        {
            if (bitmap != IntPtr.Zero)
                DeleteThumbBitmap(bitmap);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ThumbSize { public int Cx, Cy; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory { void GetImage(ThumbSize size, int flags, out IntPtr bitmap); }

    [DllImport("shell32.dll", EntryPoint = "SHCreateItemFromParsingName", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void ShellItemImages(string path, IntPtr bindContext, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory images);

    [DllImport("gdi32.dll", EntryPoint = "DeleteObject")]
    private static extern bool DeleteThumbBitmap(IntPtr bitmap);

    // The stage plays this video (null: none).
    private void ShowVideo(string? path)
    {
        _vidShown = path ?? "";
        _vidPlayer.Source = path is null ? null : new Uri(path);
        _vidPlaceholder.Visibility = path is null ? Visibility.Visible : Visibility.Collapsed;
        _vidScrub.Value = 0;
        ((Action<bool>)_vidPlayer.Tag)(path is not null);
        foreach (var thumb in _vidGallery.Children.OfType<Border>())
            MarkThumb(thumb, _vidShown);
    }

    private static void MarkThumb(Border thumb, string shown)
    {
        var on = string.Equals(thumb.Tag as string, shown, StringComparison.OrdinalIgnoreCase);
        thumb.BorderThickness = new Thickness(on ? 2 : 1);
        thumb.SetResourceReference(Border.BorderBrushProperty, on ? "Accent" : "Border");
    }

    // The newest 200 videos, each a tile with the video glyph and its prompt until the shell's thumbnail of it (Explorer's) loads.
    private void RefreshVideoGallery()
    {
        if (_vidGallery is null)
            return;
        _vidGallery.Children.Clear();
        var videos = Directory.Exists(VideoGen.VideosFolder)
            ? new DirectoryInfo(VideoGen.VideosFolder).GetFiles("*.mp4").OrderByDescending(f => f.LastWriteTimeUtc).Take(200).Select(f => f.FullName).ToList() : [];
        _vidGalleryHead.Text = videos.Count == 0 ? "Nothing yet" : $"{videos.Count}{(videos.Count == 200 ? "+" : "")}";
        if (!videos.Contains(_vidShown, StringComparer.OrdinalIgnoreCase))
            ShowVideo(videos.FirstOrDefault()); // the newest, until one is picked
        foreach (var path in videos)
        {
            var info = ReadVideoSidecar(path);
            var prompt = info?["prompt"]?.GetValue<string>() ?? "";
            var label = new TextBlock { Text = (info?["seconds"] is { } sec ? $"{sec} s · " : "") + (prompt.Length > 0 ? prompt : Path.GetFileNameWithoutExtension(path)),
                FontSize = 10.5, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 42, Margin = new Thickness(6, 0, 6, 6), VerticalAlignment = VerticalAlignment.Bottom };
            label.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var took = info?["took"] is JsonValue tv && tv.TryGetValue<double>(out var tk) ? tk : (double?)null;
            if (took is not null)
                label.Margin = new Thickness(6, 0, 6, 28); // the time's tag sits under it
            var glyph = new TextBlock { Text = "\uE714", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 26, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var thumb = new Border { Width = 104, Height = 104, Margin = new Thickness(0, 0, 8, 0), CornerRadius = new CornerRadius(10), Tag = path, Cursor = Cursors.Hand,
                ToolTip = prompt.Length > 0 ? prompt : Path.GetFileName(path), Child = new Grid { Children = { glyph, label } } };
            if (took is { } t)
                ((Grid)thumb.Child).Children.Add(TookBadge(t));
            thumb.SetResourceReference(Border.BackgroundProperty, "Panel");
            _ = ShowVideoThumbAsync(path, thumb, glyph, label);
            MarkThumb(thumb, _vidShown);
            DragOut(thumb, () => path);
            thumb.MouseLeftButtonDown += (_, e) => { ShowVideo(path); e.Handled = true; };
            var menu = new ContextMenu();
            void Item(string header, Action click)
            {
                var item = new MenuItem { Header = header };
                item.Click += (_, _) => click();
                menu.Items.Add(item);
            }
            Item("Open", () => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }));
            Item("Show in folder", () => ShowInFolder(path));
            if (info is not null)
                Item("Use settings", () =>
                {
                    var s = _settings.VideoGen;
                    s.Prompt = info["prompt"]?.GetValue<string>() ?? s.Prompt;
                    s.Negative = info["negative"]?.GetValue<string>() ?? s.Negative;
                    s.Seconds = info["seconds"]?.GetValue<int>() ?? s.Seconds;
                    s.Fps = info["fps"]?.GetValue<int>() ?? s.Fps;
                    s.Seed = info["seed"]?.GetValue<long>() ?? s.Seed;
                    s.FirstFrame = info["firstFrame"]?.GetValue<string>() is { } f && File.Exists(f) ? f : "";
                    ApplyVideoSettings(s);
                    ReadVideoSettings();
                });
            var upscale = new MenuItem { Header = "Upscale to" }; // a copy at 1080p, 2K or 4K beside the video
            foreach (var (height, name) in VideoGen.UpscaleSizes)
            {
                var size = new MenuItem { Header = name };
                size.Click += async (_, _) =>
                {
                    if (UpscaleBlocked(path, height) is { } no)
                    {
                        if (!no.Upscaler)
                        {
                            Toast(no.Why, "#FF667A");
                            return;
                        }
                        if (SidebarAsk("Upscale to " + name, "The upscaler isn't installed. Download Real-ESRGAN (about 45 MB) and upscale this video?", "Download") is null
                            || !await InstallVideoUpscalerAsync() || UpscaleBlocked(path, height) is not null)
                            return;
                    }
                    await UpscaleCopyAsync(path, height);
                };
                upscale.Items.Add(size);
            }
            menu.Items.Add(upscale);
            Item("Delete", () =>
            {
                if (SidebarAsk("Delete video", _settings.DeletePermanently ? $"Delete {Path.GetFileName(path)} for good? It isn't moved to the Recycle Bin."
                        : $"Delete {Path.GetFileName(path)}? It goes to the Recycle Bin.", "Delete") is null)
                    return;
                if (string.Equals(path, _vidShown, StringComparison.OrdinalIgnoreCase))
                    ShowVideo(null);
                if (!MediaFiles.DeleteVideo(path, MediaFiles.Kept(_settings.VideoGen.FirstFrame, _videoQueue)))
                    Toast("Couldn't delete all of it (in use?)", "#FF667A");
                RefreshVideoGallery();
            });
            thumb.ContextMenu = menu;
            _vidGallery.Children.Add(thumb);
        }
    }

    private static JsonObject? ReadVideoSidecar(string mp4)
    {
        try { return JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(mp4, ".json"))) as JsonObject; }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }
}
