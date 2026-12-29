using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AgentOrchestrator;

// The Video Generation page (the sidebar's Video Generation): LTX 2.5 through a headless ComfyUI (VideoGen.cs, VideoSetup.cs), rendered by
// the one video queue (MainWindow.VideoQueue.cs). Built as the Images page is: the header, the settings card on the left, the stage with
// the gallery (<data>\videos\*.mp4, each with its settings as <name>.json) on the right.
public partial class MainWindow
{
    private TextBlock _vidBand = null!, _vidEngineText = null!, _vidModelsText = null!, _vidFirstText = null!, _vidStatus = null!, _vidVramHint = null!;
    private TextBlock _vidQueueText = null!, _vidGalleryHead = null!, _vidPlaceholder = null!;
    private Button _vidInstall = null!, _vidDownload = null!, _vidGenerate = null!, _vidCancel = null!, _vidSage = null!, _vidPlay = null!;
    private FrameworkElement _vidTokenRow = null!;
    private PasswordBox _vidToken = null!;
    private TextBox _vidPrompt = null!, _vidNegative = null!, _vidSeconds = null!, _vidFps = null!, _vidSeed = null!, _vidArgs = null!;
    private ComboBox _vidAspect = null!, _vidModel = null!, _vidEncoder = null!;

    // The Text encoder picker: its labels for the model (its own marked recommended), the setting's choice selected.
    private void ShowVideoEncoder()
    {
        var v = _settings.VideoGen;
        var chosen = VideoGen.ModelsFor(v.Model, v.TextEncoder)[1];
        _vidEncoder.ItemsSource = VideoGen.EncoderLabels(v.Model);
        _vidEncoder.SelectedIndex = Math.Max(0, VideoGen.TextEncoders.ToList().IndexOf(chosen));
    }
    private CheckBox _vidChats = null!;
    private CheckBox _vidSplit = null!, _vidTwos = null!;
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

    private void VideoSettingsEdited()
    {
        _settings.Save();
        VideoSettingsChanged?.Invoke();
    }

    // The Quality slider (AppSettings.VideoGen.Megapixels), the size it makes and the VRAM estimate against the card (the tab's and the chat
    // chip's). now: the duration, frame rate and source size the lines use. Show redraws it from the settings.
    private (FrameworkElement Block, Action Show) VideoQualityBlock(string tag, Func<(int Seconds, int Fps, (int W, int H) Source)> now)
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
        void Show()
        {
            var (seconds, fps, source) = now();
            var mp = _settings.VideoGen.Megapixels = VideoGen.ClampMegapixels(_settings.VideoGen.Megapixels);
            if (slider.Value != mp)
                slider.Value = mp;
            var (w, h) = VideoGen.ScaledSize(source.W, source.H, mp);
            size.Text = $"{mp:0.00} MP · about {w}×{h}";
            var estimate = VideoGen.EstimateVramGb(mp, seconds, fps);
            var total = VideoTotalGb();
            var band = VideoGen.VramBand(estimate, total);
            vram.Text = total > 0 ? $"≈ {estimate:0.0} GB of {total:0} GB VRAM" + (band == "red" ? " · likely to run out of GPU memory: lower Quality or Duration" : "") : $"≈ {estimate:0.0} GB VRAM";
            dot.Visibility = band.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            dot.Fill = (Brush)new BrushConverter().ConvertFromString(band switch { "red" => "#F87171", "amber" => "#F7C873", _ => "#6BCB77" })!;
            dot.Tag = band; // --video-smoke reads it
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
        return (new StackPanel { Children = { slider, size, new DockPanel { Margin = new Thickness(0, 2, 0, 0), Children = { dot, vram } } } }, Show);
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
        var radius = (CornerRadius)FindResource("ControlRadius");
        Border Section(UIElement child, bool band = false, bool last = false)
        {
            var b = new Border { Child = child, Padding = new Thickness(18, band ? 6 : 10, 18, band ? 6 : 10), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1) };
            b.SetResourceReference(Border.BorderBrushProperty, "Border");
            if (band)
                b.Background = new SolidColorBrush(Color.FromArgb(0x26, 0, 0, 0));
            return b;
        }

        // MODEL INFO band: what is missing (engine, models) or ready, with the card's RTX 50-series note
        _vidBand = Muted("", 11.5);
        _vidBand.Tag = "VideosBand";
        var bandHead = Head("Model info", 0);
        bandHead.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(bandHead, Dock.Left);
        var band = Section(new DockPanel { Children = { bandHead, _vidBand } }, band: true);
        band.CornerRadius = new CornerRadius(radius.TopLeft, radius.TopRight, 0, 0);

        // MODEL: LTX 2.5, the engine line (Install / Use another folder), the model checklist (Download missing), the token row once refused
        _vidEngineText = Muted("", 11.5);
        _vidEngineText.VerticalAlignment = VerticalAlignment.Center;
        _vidInstall = Small("Install video engine", "VideosInstall", InstallVideoEngineAsync);
        var useFolder = Small("Use another ComfyUI folder…", "VideosUseFolder", () => { UseVideoFolder(); return Task.CompletedTask; });
        var engineButtons = new StackPanel { Orientation = Orientation.Horizontal, Children = { _vidInstall, useFolder } };
        DockPanel.SetDock(engineButtons, Dock.Right);
        _vidModelsText = Muted("", 11.5);
        _vidModelsText.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x66, 0x7A));
        _vidModelsText.Tag = "VideosModels";
        _vidDownload = Small("Download missing", "VideosDownload", DownloadVideoModelsAsync);
        _vidDownload.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(_vidDownload, Dock.Right);
        _vidToken = new PasswordBox { Tag = "VideosToken", Width = 200, Height = 28, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "A Hugging Face access token (read): saved encrypted on this PC, never shown again" };
        var licence = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, FontSize = 11.5, Margin = new Thickness(0, 0, 8, 0) };
        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("accept the licence")) { NavigateUri = new Uri("https://huggingface.co/" + VideoGen.ModelRepo) };
        link.RequestNavigate += (_, e) => Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        licence.Inlines.AddRange(new System.Windows.Documents.Inline[] { new System.Windows.Documents.Run("Hugging Face refused the download: "), link, new System.Windows.Documents.Run(", then paste a token") });
        var saveToken = Small("Save", "VideosSaveToken", SaveVideoTokenAsync);
        _vidTokenRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed, Children = { licence, _vidToken, saveToken } };
        // LTX 2.5 or the uncensored merge: this PC's renders use it; its files are the checklist
        _vidModel = new ComboBox { Tag = "VideosModel", Margin = new Thickness(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 300,
            ItemsSource = VideoGen.ModelNames, ToolTip = "Image or text to video, with sound",
            SelectedIndex = _settings.VideoGen.Model == VideoGen.Uncensored ? 1 : 0 };
        _vidModel.SelectionChanged += (_, _) =>
        {
            var model = _vidModel.SelectedIndex == 1 ? VideoGen.Uncensored : "";
            if (model == _settings.VideoGen.Model)
                return;
            (_settings.VideoGen.Model, _settings.VideoGen.TextEncoder) = (model, ""); // a model starts on its recommended encoder
            ShowVideoEncoder();
            VideoSettingsEdited(); // the chat chip's video column shows it
            RefreshVideoSetup();
            RefreshExtras();
        };
        // the text encoder: the model's recommended one ("" in the settings) or the other model's
        _vidEncoder = new ComboBox { Tag = "VideosEncoder", Margin = new Thickness(0, 0, 0, 6), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 300,
            ToolTip = "The text model that reads the prompt. Each video model has a recommended one; picking a model goes back to it." };
        System.Windows.Automation.AutomationProperties.SetName(_vidEncoder, "Text encoder");
        ShowVideoEncoder();
        _vidEncoder.SelectionChanged += (_, _) =>
        {
            if (_vidEncoder.SelectedIndex < 0)
                return;
            var chosen = VideoGen.TextEncoders[_vidEncoder.SelectedIndex];
            var encoder = chosen == VideoGen.RecommendedEncoder(_settings.VideoGen.Model) ? "" : chosen.Name;
            if (encoder == _settings.VideoGen.TextEncoder)
                return;
            _settings.VideoGen.TextEncoder = encoder;
            VideoSettingsEdited();
            RefreshVideoSetup(); // the checklist follows the encoder
            RefreshExtras();
        };
        var modelSection = Section(Inline("Model", new StackPanel
        {
            Children =
            {
                _vidModel,
                Inline("Text encoder", _vidEncoder),
                new DockPanel { Children = { engineButtons, _vidEngineText } },
                new DockPanel { Margin = new Thickness(0, 6, 0, 0), Children = { _vidDownload, _vidModelsText } },
                _vidTokenRow,
            },
        }));

        // PROMPTS: positive and negative side by side, as Images
        TextBox PromptBox(string tag) => new() { Tag = tag, Padding = new Thickness(10, 4, 10, 4), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
        DockPanel PromptCell(string label, TextBox box)
        {
            var head = Head(label, 4);
            DockPanel.SetDock(head, Dock.Top);
            return new DockPanel { Children = { head, AttachPromptFade(box) } };
        }
        _vidPrompt = PromptBox("VideosPrompt");
        _vidNegative = PromptBox("VideosNegative");
        var promptsSection = Section(Pair(0, PromptCell("Positive prompt", _vidPrompt), PromptCell("Negative prompt", _vidNegative)));

        // PARAMETERS: the first frame (drop, Browse, Clear), Duration, Frame rate, Aspect (text to video only: a first frame sets its own)
        _vidFirstText = Muted("None: text to video", 11.5);
        (_vidFirstText.VerticalAlignment, _vidFirstText.TextWrapping, _vidFirstText.TextTrimming) = (VerticalAlignment.Center, TextWrapping.NoWrap, TextTrimming.CharacterEllipsis);
        var browse = Small("Browse…", "VideosFirstBrowse", () =>
        {
            var dialog = new OpenFileDialog { Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp" };
            if (dialog.ShowDialog(this) == true)
                SetFirstFrame(dialog.FileName);
            return Task.CompletedTask;
        });
        var clear = Small("✕", "VideosFirstClear", () => { SetFirstFrame(""); return Task.CompletedTask; });
        clear.ToolTip = "Clear the first frame";
        foreach (var b in new[] { clear, browse })
            DockPanel.SetDock(b, Dock.Right);
        var firstZone = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(10, 6, 6, 6), Tag = "VideosFirstZone", ToolTip = "Drop a picture here (or anywhere on the page) to start the video from it",
            Child = new DockPanel { Children = { clear, browse, _vidFirstText } } };
        firstZone.SetResourceReference(Border.BorderBrushProperty, "Border");
        firstZone.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        _vidSeconds = Field("VideosSeconds", $"Seconds, {VideoGen.MinSeconds} to {VideoGen.MaxSecondsFor(_settings.VideoGen.SplitShots)}");
        _vidFps = Field("VideosFps", "Frames per second, 1 to 60");
        foreach (var box in new[] { _vidSeconds, _vidFps })
        {
            box.LostKeyboardFocus += (_, _) => ReadVideoSettings();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) ReadVideoSettings(); };
        }
        _vidAspect = new ComboBox { Tag = "VideosAspect", ItemsSource = VideoGen.Aspects, ToolTip = "Text to video only: a first frame keeps its own shape" };
        int Box(TextBox box, int fallback, int lo, int hi) => Math.Clamp(int.TryParse(box.Text.Trim(), out var v) ? v : fallback, lo, hi);
        int Estimated(int seconds) => _settings.VideoGen.SplitShots && seconds >= 10 ? VideoGen.ShotMax : seconds; // a split video renders a shot at a time
        var (quality, showQuality) = VideoQualityBlock("VideosQuality", () => (Estimated(Box(_vidSeconds, _settings.VideoGen.Seconds, VideoGen.MinSeconds, VideoGen.MaxSecondsFor(_settings.VideoGen.SplitShots))),
            Box(_vidFps, _settings.VideoGen.Fps, 1, 60), VideoSource(_vidFirst, _vidAspect.SelectedItem as string ?? VideoGen.Aspects[0])));
        _vidQualityShow = showQuality;
        foreach (var box in new[] { _vidSeconds, _vidFps })
            box.TextChanged += (_, _) => _vidQualityShow?.Invoke();
        _vidAspect.SelectionChanged += (_, _) => _vidQualityShow?.Invoke();
        var qualityLabel = new TextBlock { Text = "Quality", FontWeight = FontWeights.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 8, 0) };
        DockPanel.SetDock(qualityLabel, Dock.Left);
        // MODE: Fast or Quality sets the first frame's strength and compression to its defaults; both sliders stay the owner's to adjust
        var vs = _settings.VideoGen;
        (vs.FrameStrength, vs.Compression) = (VideoGen.ClampStrength(vs.FrameStrength), Math.Clamp(vs.Compression, 0, 100));
        (Slider Bar, TextBlock Value) Knob(string tag, string name, double lo, double hi, double step, double value, string tip)
        {
            var bar = new Slider { Tag = tag, Minimum = lo, Maximum = hi, TickFrequency = step, IsSnapToTickEnabled = true, SmallChange = step, LargeChange = step * 5,
                IsMoveToPointEnabled = true, Value = value, VerticalAlignment = VerticalAlignment.Center, ToolTip = tip };
            System.Windows.Automation.AutomationProperties.SetName(bar, name);
            var text = new TextBlock { Tag = tag + "Value", FontSize = 11.5, Width = 40, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            DockPanel.SetDock(text, Dock.Right);
            return (bar, text);
        }
        var (strength, strengthText) = Knob("VideosStrength", "First frame strength", VideoGen.MinStrength, VideoGen.MaxStrength, 0.05, vs.FrameStrength,
            "How firmly the video keeps the first frame: 1.0 holds the character and style, lower lets the model redraw them");
        var (compression, compressionText) = Knob("VideosCompression", "Compression", 0, 100, 1, vs.Compression,
            "How much the first frame is compressed before rendering: less keeps faces and detail, more gives the model room to move");
        void ShowKnobs() => (strengthText.Text, compressionText.Text) = ($"{vs.FrameStrength:0.00}", $"{vs.Compression} %");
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
                VideoSettingsEdited();
            };
            return b;
        }
        var modes = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = {
                Mode("FAST", "fast", VideoGen.FastStrength, VideoGen.FastCompression, $"First frame strength {VideoGen.FastStrength:0.0}, compression {VideoGen.FastCompression} %: the original workflow"),
                Mode("QUALITY", "quality", VideoGen.QualityStrength, VideoGen.QualityCompression, $"First frame strength {VideoGen.QualityStrength:0.0}, compression {VideoGen.QualityCompression} %: keeps the character's face and style") } } };
        modes.SetResourceReference(Border.BorderBrushProperty, "Border");
        modes.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        ShowKnobs();
        _vidSplit = new CheckBox { Content = "Split long videos into shots", Tag = "VideosSplitShots", Margin = new Thickness(0, 8, 0, 0), IsChecked = vs.SplitShots,
            ToolTip = "Videos of 10 s or more, or with more than 3 beats, render as 3 to 6 s shots chained from each other and joined into one video. Up to 30 s." };
        _vidSplit.SetResourceReference(ForegroundProperty, "TextPrimary");
        _vidSplit.Click += (_, _) =>
        {
            vs.SplitShots = _vidSplit.IsChecked == true;
            _vidSeconds.ToolTip = $"Seconds, {VideoGen.MinSeconds} to {VideoGen.MaxSecondsFor(vs.SplitShots)}";
            ReadVideoSettings(); // off: Duration back to at most 20
            _vidQualityShow?.Invoke();
        };
        _vidTwos = new CheckBox { Content = "Anime timing (on 2s)", Tag = "VideosOnTwos", Margin = new Thickness(16, 8, 0, 0), IsChecked = vs.OnTwos, ToolTip = "Holds every other frame for two, like hand-drawn anime on 2s: 12 drawings a second in a 24 fps video. Applied to the finished video; the sound is unchanged." };
        _vidTwos.SetResourceReference(ForegroundProperty, "TextPrimary");
        _vidTwos.Click += (_, _) => { vs.OnTwos = _vidTwos.IsChecked == true; VideoSettingsEdited(); };
        var paramsSection = Section(new StackPanel
        {
            Children = { Inline("First frame", firstZone), Pair(8, Inline("Duration (s)", _vidSeconds), Inline("Frame rate", _vidFps), Inline("Aspect", _vidAspect)),
                new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { qualityLabel, quality } },
                Pair(8, Inline("Mode", modes)),
                new StackPanel { Orientation = Orientation.Horizontal, Children = { _vidSplit, _vidTwos } },
                Pair(8, Inline("First frame strength", new DockPanel { Children = { strengthText, strength } }),
                    Inline("Compression", new DockPanel { Children = { compressionText, compression } })) },
        });

        // ADVANCED SETTINGS (collapsible): Seed, Startup arguments, Add Sage Attention, Chats can make videos
        _vidSeed = Field("VideosSeed", "Empty: a random seed (recorded with the video)");
        _vidArgs = Field("VideosArgs", "Extra ComfyUI startup flags, e.g. --use-sage-attention");
        _vidArgs.LostKeyboardFocus += (_, _) =>
        {
            (_settings.VideoGen.StartupArgs, _settings.VideoGen.StartupArgsSet) = (_vidArgs.Text.Trim(), true);
            _settings.Save();
        };
        _vidSage = Small("Add Sage Attention", "VideosSage", AddVideoSageAsync);
        _vidSage.ToolTip = "Installs Sage Attention into the video engine's Python (faster renders) and adds its flag";
        _vidChats = new CheckBox { Content = "Chats can make videos", Tag = "VideosChats", VerticalAlignment = VerticalAlignment.Center, ToolTip = "Lets the chat model call generate_video" };
        _vidChats.SetResourceReference(ForegroundProperty, "TextPrimary");
        _vidChats.Click += (_, _) =>
        {
            _settings.VideoGen.ChatsCanMakeVideos = _vidChats.IsChecked == true;
            VideoSettingsEdited();
        };
        DockPanel.SetDock(_vidSage, Dock.Right);
        var advanced = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0),
            Children = { Pair(0, Inline("Seed", _vidSeed), _vidChats), new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { _vidSage, Inline("Startup arguments", _vidArgs) } } } };
        var toggle = new Button { Content = "▸  ADVANCED SETTINGS", Tag = "VideosAdvanced", Style = (Style)FindResource("BareButton"), HorizontalAlignment = HorizontalAlignment.Left, FontSize = 11 };
        toggle.SetResourceReference(ForegroundProperty, "Muted");
        toggle.Click += (_, _) =>
        {
            var show = advanced.Visibility != Visibility.Visible;
            advanced.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            toggle.Content = (show ? "▾" : "▸") + "  ADVANCED SETTINGS";
        };
        var advancedSection = Section(new StackPanel { Children = { toggle, advanced } }, band: true);

        // GENERATE: Generate, the queue count, Cancel (the page's videos and setup)
        _vidGenerate = new Button { Content = "Generate", Tag = "VideosGenerate", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(16, 7, 16, 7) };
        _vidGenerate.Click += async (_, _) => await GenerateVideoAsync();
        _vidQueueText = Muted("", 11.5);
        (_vidQueueText.VerticalAlignment, _vidQueueText.Margin, _vidQueueText.Tag) = (VerticalAlignment.Center, new Thickness(10, 0, 0, 0), "VideosQueue");
        _vidCancel = new Button { Content = "Cancel", Tag = "VideosCancel", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(12, 3, 12, 3), Visibility = Visibility.Collapsed, Margin = new Thickness(10, 0, 0, 0) };
        _vidCancel.Click += (_, _) => { _vidSetupCts?.Cancel(); CancelVideos(); };
        foreach (var e in new FrameworkElement[] { _vidCancel, _vidQueueText })
            DockPanel.SetDock(e, Dock.Right);
        var generateSection = Section(new DockPanel { Children = { _vidCancel, _vidQueueText, _vidGenerate } }, last: true);

        // the card: the prompts take the height the other sections leave
        var cardGrid = new Grid();
        var sections = new FrameworkElement[] { band, modelSection, promptsSection, paramsSection, advancedSection, generateSection };
        for (var i = 0; i < sections.Length; i++)
        {
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = sections[i] == promptsSection ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            Grid.SetRow(sections[i], i);
            cardGrid.Children.Add(sections[i]);
        }
        foreach (var field in new Control[] { _vidPrompt, _vidNegative, _vidSeconds, _vidFps, _vidAspect, _vidModel, _vidSeed, _vidArgs, _vidToken })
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
        void Over(object _, DragEventArgs e)
        {
            if (DroppedImage(e) is null)
                return;
            (e.Effects, e.Handled) = (DragDropEffects.Copy, true);
        }
        VideosView.PreviewDragEnter += Over;
        VideosView.PreviewDragOver += Over;
        VideosView.PreviewDrop += (_, e) =>
        {
            if (DroppedImage(e) is not { } path)
                return;
            e.Handled = true;
            SetFirstFrame(path);
        };

        ApplyVideoSettings(_settings.VideoGen);
        VideoSettingsChanged += () => // the chat chip's video column changed them
        {
            _vidChats.IsChecked = _settings.VideoGen.ChatsCanMakeVideos;
            _vidModel.SelectedIndex = _settings.VideoGen.Model == VideoGen.Uncensored ? 1 : 0;
            ShowVideoEncoder();
            RefreshVideoSetup(); // the checklist: that model's files
            if (_vidSeconds.Text != _settings.VideoGen.Seconds.ToString())
                _vidSeconds.Text = _settings.VideoGen.Seconds.ToString();
            _vidQualityShow?.Invoke();
        };
        VideoChanged += ShowVideoState;
        ShowVideoState();
    }

    private void SetFirstFrame(string path)
    {
        _vidFirst = path;
        _vidFirstText.Text = path.Length > 0 ? Path.GetFileName(path) : "None: text to video";
        _vidFirstText.ToolTip = path.Length > 0 ? path : null;
        _vidAspect.IsEnabled = path.Length == 0;
        _settings.VideoGen.FirstFrame = path;
        _settings.Save();
        _vidQualityShow?.Invoke();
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
        var missing = engine is null ? VideoGen.ModelsFor(model, encoder) : VideoGen.MissingModels(VideoGen.ModelRoots(engine, _settings.VideoGen.ModelsFolder), model, encoder);
        _vidEngineText.Text = engine is null ? "ComfyUI: not found" : $"ComfyUI ({engine.Source}): {Path.GetDirectoryName(engine.MainPy)}";
        _vidEngineText.ToolTip = engine?.MainPy;
        _vidInstall.Visibility = engine is null ? Visibility.Visible : Visibility.Collapsed;
        _vidModelsText.Text = string.Join("\n", missing.Select(m => "✗ " + m.Name)); // only what is missing, in red; all there: hidden
        _vidModelsText.Visibility = missing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _vidDownload.Visibility = engine is not null && missing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _vidSage.IsEnabled = engine is not null && _vidSetupCts is null;
        _vidBand.Text = VideoOnPrimary ? $"Renders on the primary PC ({_settings.ShareHost})" + (ready ? "" : " · " + reason) : (engine is null ? "Install video engine (ComfyUI) to make videos"
            : ready ? $"Ready · ComfyUI from {engine.Source}" : reason) + (model == VideoGen.Uncensored ? "" : " · the model file is made for RTX 50-series cards");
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
    private async Task RunVideoSetupAsync(string what, Func<CancellationToken, Task> work)
    {
        if (_vidSetupCts is not null || VideoBusy)
            return;
        using var cts = _vidSetupCts = new CancellationTokenSource();
        RefreshVideoSetup();
        ShowVideoState();
        _vidStatus.Text = what + "…";
        try
        {
            await work(cts.Token);
            _vidStatus.Text = what + ": done";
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
    }

    private static string VideoGb(long bytes) => $"{bytes / 1e9:0.0} GB";

    private Task InstallVideoEngineAsync() => RunVideoSetupAsync("Installing the video engine", async ct =>
    {
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; // follows GitHub's redirect to its CDN
        await VideoSetup.InstallAsync(http, new Progress<(long Done, long Total)>(p =>
        {
            (_vidProgress.IsIndeterminate, _vidProgress.Value) = (false, 100.0 * p.Done / Math.Max(1, p.Total));
            _vidStatus.Text = $"Downloading ComfyUI: {VideoGb(p.Done)} of {VideoGb(p.Total)}";
        }), ct);
    });

    private Task DownloadVideoModelsAsync() => RunVideoSetupAsync("Downloading the models", async ct =>
    {
        var engine = CurrentVideoEngine() ?? throw new VideoSetupException("Install the video engine first.");
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan }; // HubDownloader follows the hub's redirects itself
        await VideoSetup.DownloadModelsAsync(http, VideoGen.ModelRoots(engine, _settings.VideoGen.ModelsFolder)[0], new Progress<HubProgress>(p =>
        {
            (_vidProgress.IsIndeterminate, _vidProgress.Value) = (false, 100.0 * p.DoneBytes / Math.Max(1, p.TotalBytes));
            _vidStatus.Text = $"Downloading {p.File}: {VideoGb(p.DoneBytes)} of {VideoGb(p.TotalBytes)}";
        }), ct, _settings.VideoGen.Model, _settings.VideoGen.TextEncoder);
        _vidTokenRow.Visibility = Visibility.Collapsed;
    });

    private Task AddVideoSageAsync() => RunVideoSetupAsync("Adding Sage Attention", async ct =>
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

    // ponytail: the newest 200 videos, each a tile with the video glyph and its prompt (no frame grab); a thumbnail frame if tiles prove hard to tell apart.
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
            var glyph = new TextBlock { Text = "\uE714", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 26, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            var thumb = new Border { Width = 104, Height = 104, Margin = new Thickness(0, 0, 8, 0), CornerRadius = new CornerRadius(10), Tag = path, Cursor = Cursors.Hand,
                ToolTip = prompt.Length > 0 ? prompt : Path.GetFileName(path), Child = new Grid { Children = { glyph, label } } };
            thumb.SetResourceReference(Border.BackgroundProperty, "Panel");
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
            Item("Delete", () =>
            {
                if (SidebarAsk("Delete video", $"Delete {Path.GetFileName(path)} for good? It isn't moved to the Recycle Bin.", "Delete") is null)
                    return;
                if (string.Equals(path, _vidShown, StringComparison.OrdinalIgnoreCase))
                    ShowVideo(null);
                try
                {
                    foreach (var file in new[] { path, Path.ChangeExtension(path, ".json") }.Where(File.Exists))
                        File.Delete(file);
                }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Toast($"Couldn't delete it: {x.Message}", "#FF667A"); }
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
