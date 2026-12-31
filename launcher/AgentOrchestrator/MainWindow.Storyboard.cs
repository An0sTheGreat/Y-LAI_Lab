using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AgentOrchestrator;

// The Storyboard page (the sidebar's Storyboard): the user's idea, written by a chat model into a look, a video prompt with a
// camera cut per shot and each shot's picture prompt (engine --storyboard, orchestrator.storyboard_write), painted with the
// Images page's model, then handed to Video Generation.
// ponytail: the board lives in memory until the app closes; Send keeps its shots and stills for the Video tab.
public partial class MainWindow
{
    private static readonly string[] BoardCameras = ["Over the shoulder", "Side view", "Wide shot", "Low angle", "Close-up", "Extreme close-up", "From above", "From behind"];

    private sealed class BoardShot
    {
        public int Index, Seconds;
        public string Prompt = "", Action = "", Summary = "", Picture = "", Still = "";
        public bool Own, Setting; // shot 1 on the user's own picture; the camera is being set from the writer's answer
        public ComboBox Camera = null!;
        public TextBox Text = null!;
        public Border Frame = null!;
        public TextBlock Note = null!;
    }

    private TextBox _sbIdea = null!, _sbOriginal = null!, _sbLook = null!;
    private ComboBox _sbWriter = null!, _sbLength = null!;
    private Button _sbWrite = null!, _sbPaint = null!, _sbSend = null!, _sbCancel = null!, _sbClearPicture = null!;
    private Image _sbThumb = null!;
    private TextBlock _sbStatus = null!;
    private StackPanel _sbScript = null!, _sbShots = null!;
    private ScrollViewer _sbScroll = null!;
    private readonly List<BoardShot> _board = [];
    private string _sbPicture = "", _sbVideoPrompt = "";
    private JsonNode? _sbPlan;
    private long _sbSeed;
    private CancellationTokenSource? _sbCts; // a board's writing or painting is running

    private void OpenStoryboard()
    {
        CloseRemoteApi();
        CloseModelHub();
        CloseModelSettings();
        CloseSkills();
        CloseLearning();
        CloseImages();
        CloseTts();
        CloseVideos(); // hides this page too, shown again below
        CloseSystemMonitor();
        CloseProfile();
        if (StoryboardView.Children.Count == 0)
            BuildStoryboardPage();
        var writer = (_sbWriter.SelectedItem as ComboBoxItem)?.Tag as string ?? ShotPlannerRole();
        _sbWriter.ItemsSource = ShotPlanners().Select(k => new ComboBoxItem { Tag = k.Role, Content = ChatName(k, k.Role) }).ToList();
        _sbWriter.SelectedItem = _sbWriter.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == writer) ?? _sbWriter.Items.Cast<ComboBoxItem>().FirstOrDefault();
        Reveal(CodeView, false);
        Reveal(ChatView, false);
        Reveal(StoryboardView, true);
    }

    private void BuildStoryboardPage()
    {
        _sbIdea = BoardBox("StoryboardIdea", 3);
        _sbOriginal = BoardBox("StoryboardOriginal", 2);
        _sbLook = BoardBox("StoryboardLook", 3);
        _sbWriter = new ComboBox { Tag = "StoryboardWriter", MinWidth = 170, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        _sbLength = new ComboBox { Tag = "StoryboardLength", ItemsSource = new[] { 20, 15, 10 }, ItemStringFormat = "{0} s", SelectedIndex = 0, MinWidth = 80, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        _sbThumb = new Image { Height = 40, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
        _sbClearPicture = BoardButton("✕", "StoryboardClearPicture", () => SetBoardPicture(""));
        _sbClearPicture.Visibility = Visibility.Collapsed;
        _sbWrite = BoardButton("Write the shots", "StoryboardWrite", () => Forget(WriteBoardAsync()), primary: true);
        _sbCancel = BoardButton("Cancel", "StoryboardCancel", CancelBoard);
        _sbCancel.Visibility = Visibility.Collapsed;
        _sbStatus = BoardMuted("");
        _sbStatus.Tag = "StoryboardStatus";
        var pick = BoardButton("Start from my picture", "StoryboardPicture", () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Pictures|*.png;*.jpg;*.jpeg;*.webp;*.bmp", Title = "The picture the video starts on" };
            if (dialog.ShowDialog(this) == true)
                SetBoardPicture(dialog.FileName);
        });
        var right = new StackPanel { Orientation = Orientation.Horizontal, Children = { _sbCancel, _sbWrite } };
        DockPanel.SetDock(right, Dock.Right);
        var left = new WrapPanel
        {
            Children = { BoardLabel("Writer"), _sbWriter, BoardLabel("Length"), _sbLength, pick, _sbThumb, _sbClearPicture },
        };
        var idea = BoardCard(new StackPanel
        {
            Children =
            {
                BoardMuted("What should happen? Your own words are fine."), BoardField(_sbIdea),
                BoardMuted("Original prompt (optional): the one that made your picture. Left empty, the writer writes the look."), BoardField(_sbOriginal),
                new DockPanel { Margin = new Thickness(0, 4, 0, 0), Children = { right, left } },
                _sbStatus,
            },
        });
        _sbShots = new StackPanel();
        _sbPaint = BoardButton("Paint the stills", "StoryboardPaint", () => Forget(PaintBoardAsync(_board.Where(s => !s.Own).ToList())), primary: true);
        _sbSend = BoardButton("Send to Video Generation", "StoryboardSend", SendBoard, primary: true);
        _sbPaint.HorizontalAlignment = _sbSend.HorizontalAlignment = HorizontalAlignment.Right;
        _sbScript = new StackPanel
        {
            Visibility = Visibility.Collapsed,
            Children =
            {
                BoardHead("2 · What the writer wrote"),
                BoardCard(new StackPanel { Children = { BoardMuted("The look, used in every shot"), BoardField(_sbLook) } }),
                _sbShots, _sbPaint,
                BoardHead("3 · Make the video"),
                _sbSend,
            },
        };
        var title = new TextBlock { Text = "Storyboard", FontSize = 22, FontFamily = (FontFamily)FindResource("DisplayFont"), FontWeight = FontWeights.SemiBold };
        _sbScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel
            {
                Tag = "StoryboardPage", MaxWidth = 960, Margin = new Thickness(24, 18, 24, 24),
                Children = { title, BoardMuted("Say what you want. A chat model writes it out shot by shot, with a camera for each."), BoardHead("1 · Your idea"), idea, _sbScript },
            },
        };
        StoryboardView.Children.Add(_sbScroll);
    }

    private TextBlock BoardMuted(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return t;
    }

    private static TextBlock BoardLabel(string text) => new() { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };

    private TextBlock BoardHead(string text) => new() { Text = text.ToUpperInvariant(), Style = (Style)FindResource("SectionHeader"), Margin = new Thickness(0, 18, 0, 8) };

    private static TextBox BoardBox(string tag, int lines) => new()
    {
        Tag = tag, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinLines = lines, MaxLines = 8, Padding = new Thickness(10, 6, 10, 6),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    // A text box on its own ground: the theme's boxes carry none.
    private static Border BoardField(TextBox box)
    {
        var field = new Border { Child = box, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 8) };
        field.SetResourceReference(Border.BackgroundProperty, "Field");
        field.SetResourceReference(Border.BorderBrushProperty, "Border");
        return field;
    }

    private Button BoardButton(string text, string tag, Action click, bool primary = false)
    {
        var b = new Button { Content = text, Tag = tag, Style = (Style)FindResource(primary ? "PrimaryButton" : "GhostButton"), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        b.Click += (_, _) => click();
        return b;
    }

    private static Border BoardCard(UIElement child)
    {
        var card = new Border { Child = child, Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 0, 0, 10), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
        return card;
    }

    private static BitmapImage? BoardBitmap(string path, int width)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            (bitmap.CacheOption, bitmap.DecodePixelWidth, bitmap.UriSource) = (BitmapCacheOption.OnLoad, width, new Uri(path));
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException) { return null; }
    }

    // The user's picture ("" clears it): the video starts on it, and the prompt it carries (its own settings text, or the .json this
    // app saves beside its pictures) fills Original prompt.
    private void SetBoardPicture(string path)
    {
        _sbPicture = path;
        var thumb = path.Length > 0 ? BoardBitmap(path, 160) : null;
        (_sbThumb.Source, _sbThumb.Visibility, _sbClearPicture.Visibility) = (thumb, thumb is null ? Visibility.Collapsed : Visibility.Visible, path.Length > 0 ? Visibility.Visible : Visibility.Collapsed);
        if (path.Length == 0)
            return;
        var prompt = ImageMetadata.Parse(ImageMetadata.ReadParameters(path))?.Prompt ?? "";
        try
        {
            if (prompt.Length == 0 && File.Exists(Path.ChangeExtension(path, ".json")))
                prompt = JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(path, ".json")))?["Prompt"]?.GetValue<string>() ?? "";
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        if (prompt.Length > 0)
            _sbOriginal.Text = prompt;
        _sbStatus.Text = prompt.Length > 0 ? "Its original prompt was read from the picture." : "This picture carries no prompt: paste the one that made it, or the writer writes the look from your idea.";
    }

    private void CancelBoard()
    {
        _sbCts?.Cancel(); // painting registers CancelImageGen on it
    }

    private void BoardRunning(CancellationTokenSource? cts)
    {
        _sbCts = cts;
        _sbWrite.IsEnabled = _sbPaint.IsEnabled = _sbShots.IsEnabled = cts is null;
        _sbSend.IsEnabled = cts is null && _board.Count > 1 && _board.All(s => File.Exists(s.Still));
        _sbCancel.Visibility = cts is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // One engine --storyboard request with the writer's model, after any video or picture holding the GPU hands it back.
    private async Task<JsonElement> AskBoardAsync(JsonObject request, CancellationToken ct)
    {
        var writer = (_sbWriter.SelectedItem as ComboBoxItem)?.Tag as string ?? "planner";
        request["worker"] = writer;
        var gated = false;
        _plans++;
        try
        {
            if (_videoOnGpu || ImageBusy || _planning)
                _sbStatus.Text = "Waiting for the GPU…";
            await _planGate.WaitAsync(ct);
            gated = true;
            while (_videoOnGpu || ImageBusy || _chatBusy)
                await Task.Delay(250, ct);
            StopImageServer(); // the picture model leaves the GPU to the writer
            if (LocalWorker(writer) || ServerAgent(writer))
                await EndWarmVideoAsync();
            _planning = true;
            _sbStatus.Text = "Loading the writer…";
            return await RunEngineJsonAsync(request, "--storyboard", line =>
            {
                Log(line);
                if (line.StartsWith("Storyboard: ", StringComparison.Ordinal) || line.StartsWith("Shots: ", StringComparison.Ordinal))
                    _sbStatus.Text = line[(line.IndexOf(' ') + 1)..] + "…";
            }, ct);
        }
        finally
        {
            _planning = false;
            if (gated)
                _planGate.Release();
            _plans--;
            VideoChanged?.Invoke();
        }
    }

    private async Task WriteBoardAsync()
    {
        if (_sbIdea.Text.Trim().Length == 0)
        {
            Toast("Say what should happen first", "#F7C873");
            return;
        }
        if (_sbCts is not null)
            return;
        using var cts = new CancellationTokenSource();
        BoardRunning(cts);
        try
        {
            var picture = _sbPicture;
            var made = await AskBoardAsync(new JsonObject { ["idea"] = _sbIdea.Text.Trim(), ["look"] = _sbOriginal.Text.Trim(), ["seconds"] = (int)_sbLength.SelectedItem, ["fps"] = 24, ["has_picture"] = picture.Length > 0 }, cts.Token);
            ShowBoard(made, picture);
            _sbStatus.Text = "Done. Check the shots below, then paint.";
        }
        catch (OperationCanceledException) { _sbStatus.Text = "Cancelled"; }
        catch (Exception x) when (x is ComfyException or IOException or JsonException or InvalidOperationException or KeyNotFoundException or System.ComponentModel.Win32Exception)
        {
            Log($"Storyboard failed: {x.Message}");
            _sbStatus.Text = "Failed: " + x.Message;
        }
        finally { BoardRunning(null); }
    }

    // The engine's plan as cards.
    private void ShowBoard(JsonElement made, string picture)
    {
        _sbLook.Text = Str(made, "look");
        _sbVideoPrompt = Str(made, "video_prompt");
        _sbPlan = made.TryGetProperty("plan", out var plan) ? JsonNode.Parse(plan.GetRawText()) : null;
        _sbSeed = Random.Shared.Next(); // one seed for every still
        _board.Clear();
        _sbShots.Children.Clear();
        foreach (var shot in made.GetProperty("shots").EnumerateArray())
            AddBoardShot(new BoardShot
            {
                Index = _board.Count, Seconds = shot.GetProperty("seconds").GetInt32(), Prompt = Str(shot, "prompt"), Action = Str(shot, "action"),
                Summary = Str(shot, "summary"), Picture = Str(shot, "picture"), Own = _board.Count == 0 && picture.Length > 0, Still = _board.Count == 0 ? picture : "",
            }, Str(shot, "camera"));
        _sbScript.Visibility = Visibility.Visible;
    }

    private void AddBoardShot(BoardShot s, string camera)
    {
        _board.Add(s);
        s.Frame = new Border { Width = 320, Height = 180, CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand };
        s.Frame.SetResourceReference(Border.BackgroundProperty, "Panel");
        s.Frame.MouseLeftButtonUp += (_, _) =>
        {
            if (File.Exists(s.Still))
                Process.Start(new ProcessStartInfo(s.Still) { UseShellExecute = true });
        };
        s.Note = BoardMuted("");
        var line = BoardMuted(s.Summary.Length > 0 ? s.Summary : s.Action);
        (line.ToolTip, line.MaxHeight, line.TextTrimming) = (s.Action, 66, TextTrimming.CharacterEllipsis);
        var left = new StackPanel { Width = 320, Margin = new Thickness(0, 0, 14, 0), Children = { s.Frame, s.Note, line } };
        var right = new StackPanel { Children = { BoardLabel($"Shot {s.Index + 1} · {s.Seconds} s") } };
        if (s.Own)
            right.Children.Add(BoardMuted("Your picture: the video starts on it."));
        else
        {
            s.Camera = new ComboBox { Tag = "StoryboardCamera", Margin = new Thickness(0, 6, 0, 6), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 200 };
            SetCamera(s, camera);
            s.Camera.SelectionChanged += (_, _) =>
            {
                if (!s.Setting && s.Camera.SelectedItem is string picked)
                    Forget(ReviseShotAsync(s, $"Shoot it as: {picked}"));
            };
            s.Text = BoardBox("StoryboardShotPrompt", 4);
            s.Text.Text = s.Picture;
            s.Text.TextChanged += (_, _) =>
            {
                s.Picture = s.Text.Text.Trim();
                MarkStale(s);
            };
            var ask = new TextBox { Tag = "StoryboardAsk", Padding = new Thickness(8, 4, 8, 4), ToolTip = "Ask the writer for a change, e.g. show his face close up" };
            var rewrite = BoardButton("Rewrite", "StoryboardRewrite", () =>
            {
                if (ask.Text.Trim().Length > 0)
                    Forget(ReviseShotAsync(s, ask.Text.Trim()));
            });
            var repaint = BoardButton("Repaint", "StoryboardRepaint", () =>
            {
                _sbSeed = Random.Shared.Next();
                Forget(PaintBoardAsync([s]));
            });
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { rewrite, repaint } };
            DockPanel.SetDock(buttons, Dock.Right);
            right.Children.Add(s.Camera);
            right.Children.Add(BoardField(s.Text));
            right.Children.Add(BoardMuted("Ask for a change"));
            right.Children.Add(new DockPanel { Children = { buttons, BoardField(ask) } });
        }
        DockPanel.SetDock(left, Dock.Left);
        _sbShots.Children.Add(BoardCard(new DockPanel { Children = { left, right } }));
        ShowStill(s);
    }

    // The dropdown showing the writer's camera (its own words join the list), without asking for a rewrite.
    private static void SetCamera(BoardShot s, string camera)
    {
        var cameras = camera.Length == 0 || BoardCameras.Contains(camera, StringComparer.OrdinalIgnoreCase) ? BoardCameras : [camera, .. BoardCameras];
        s.Setting = true;
        s.Camera.ItemsSource = cameras;
        s.Camera.SelectedItem = cameras.FirstOrDefault(c => c.Equals(camera, StringComparison.OrdinalIgnoreCase));
        s.Setting = false;
    }

    private void ShowStill(BoardShot s)
    {
        var bitmap = File.Exists(s.Still) ? BoardBitmap(s.Still, 640) : null;
        s.Frame.Child = bitmap is null ? new TextBlock { Text = "Not painted yet", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6 }
            : new Image { Source = bitmap, Stretch = Stretch.Uniform };
        (s.Note.Text, s.Frame.Opacity) = ("", 1);
    }

    private static void MarkStale(BoardShot s)
    {
        if (File.Exists(s.Still))
            (s.Note.Text, s.Frame.Opacity) = ("Changed: Repaint to see it.", 0.45);
    }

    private async Task ReviseShotAsync(BoardShot s, string change)
    {
        if (_sbCts is not null)
            return;
        using var cts = new CancellationTokenSource();
        BoardRunning(cts);
        try
        {
            var made = await AskBoardAsync(new JsonObject { ["revise"] = new JsonObject { ["index"] = s.Index, ["look"] = _sbLook.Text.Trim(), ["action"] = s.Action, ["plan"] = _sbPlan?.DeepClone(), ["change"] = change } }, cts.Token);
            s.Action = Str(made, "action");
            if (Str(made, "prompt") is { Length: > 0 } prompt)
                s.Prompt = prompt;
            if (made.TryGetProperty("plan", out var plan))
                _sbPlan = JsonNode.Parse(plan.GetRawText());
            s.Text.Text = Str(made, "picture"); // marks the still stale
            if (!change.StartsWith("Shoot it as: ", StringComparison.Ordinal) && Str(made, "camera") is { Length: > 0 } camera)
                SetCamera(s, camera); // a typed change may move the camera; a picked one stays as picked
            _sbStatus.Text = $"Shot {s.Index + 1} rewritten.";
        }
        catch (OperationCanceledException) { _sbStatus.Text = "Cancelled"; }
        catch (Exception x) when (x is ComfyException or IOException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log($"Storyboard rewrite failed: {x.Message}");
            _sbStatus.Text = "Failed: " + x.Message;
        }
        finally { BoardRunning(null); }
    }

    // The stills, one after another in one image job, with the Images page's model and settings at 16:9 (at most 1920 wide).
    private async Task PaintBoardAsync(List<BoardShot> shots)
    {
        if (_sbCts is not null)
            return;
        if (ImageBusy)
        {
            Toast("The image generator is busy", "#F7C873");
            return;
        }
        ScanImageFolder();
        if (ImagesView.Children.Count == 0)
            BuildImagesPage(); // the job paints through the page's status and Low VRAM controls
        var page = ReadImageSettings();
        if ((_imgRemoteMode && page.RemoteModel.Length == 0) || (_imgSharedMode && page.SharedModel.Length == 0))
        {
            Toast("Choose an image model on the Images page first", "#F7C873");
            return;
        }
        var multiple = ImageGen.ChatModel(page)?.Recipe?.Multiple ?? 16;
        using var cts = new CancellationTokenSource();
        BoardRunning(cts);
        var painted = 0;
        try
        {
            await RunImageJob(async ct =>
            {
                using var stop = cts.Token.Register(CancelImageGen);
                foreach (var s in shots)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    var run = JsonSerializer.Deserialize<ImageSettings>(JsonSerializer.Serialize(page))!;
                    (run.Prompt, run.Negative, run.Batch, run.InitImage, run.Seed, run.Aspect) = (s.Picture, "", 1, "", _sbSeed, "16:9");
                    (run.Width, run.Height) = ImageGen.Size("16:9", Math.Min(1920, Math.Max(page.Width, page.Height)), multiple);
                    if (run.Prompt.Length == 0)
                        continue;
                    _sbStatus.Text = $"Painting shot {s.Index + 1}…";
                    s.Frame.Opacity = 0.45;
                    _imgStatusTap = (text, _) => _sbStatus.Text = $"Shot {s.Index + 1}: {text}";
                    try
                    {
                        await FreeGpuForImageAsync(run, ct);
                        var files = await PaintAsync(run, () => Toast("Not enough GPU memory: trying again with Low VRAM"), ct);
                        s.Still = files.Select(f => f.Final).FirstOrDefault(File.Exists) ?? "";
                        painted += s.Still.Length > 0 ? 1 : 0;
                    }
                    finally
                    {
                        _imgStatusTap = null;
                        ShowStill(s);
                    }
                }
            });
            _sbStatus.Text = painted == shots.Count ? "Stills painted." : cts.IsCancellationRequested ? "Cancelled" : "Not every still was painted: " + _imgStatus.Text;
        }
        finally { BoardRunning(null); }
    }

    // The board on Video Generation: its video prompt, length and first frame filled in, and its shots and stills kept where that
    // tab looks first for this prompt (VideoGen.SaveStoryboard).
    private void SendBoard()
    {
        if (_board.Count < 2 || !_board.All(s => File.Exists(s.Still)))
        {
            Toast("Paint every still first", "#F7C873");
            return;
        }
        OpenVideos();
        var v = _settings.VideoGen;
        (v.Prompt, v.Seconds, v.FirstFrame, v.SplitShots, v.UsePlanner) = (_sbVideoPrompt, _board.Sum(s => s.Seconds), _board[0].Still, true, true);
        ApplyVideoSettings(v);
        VideoSettingsEdited();
        _settings.Save();
        try
        {
            SaveBoard(VideoGen.StoryboardsFolder, _vidPrompt.Text);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            Toast("The storyboard couldn't be saved: " + x.Message, "#FF667A");
            return;
        }
        Toast(v.Model == VideoGen.MiniMaxH3 ? "Storyboard sent: press Generate" : "Sent. The stills need MiniMax H3: choose it here before Generate", v.Model == VideoGen.MiniMaxH3 ? null : "#F7C873");
    }

    private void SaveBoard(string folder, string prompt) => VideoGen.SaveStoryboard(folder, prompt, _board.Sum(s => s.Seconds),
        [.. _board.Select(s => new VideoShot(s.Seconds, s.Prompt, s.Index > 0, s.Index > 0 ? s.Still : null))]);

    // --storyboard-live (App.xaml.cs): a real write and paint through the page, its picture saved as <folder>\storyboard.png with
    // report.txt beside it. Uses the GPU; nothing is sent to Video Generation and no setting is saved.
    internal async Task<bool> StoryboardLiveAsync(string folder, string idea, string picture)
    {
        Directory.CreateDirectory(folder);
        OpenStoryboard();
        _sbIdea.Text = idea;
        _sbLength.SelectedItem = 10;
        if (picture.Length > 0)
            SetBoardPicture(picture);
        await WriteBoardAsync();
        var wrote = _sbStatus.Text;
        if (_board.Count > 1)
            await PaintBoardAsync(_board.Where(s => !s.Own).ToList());
        var changed = "";
        if (_board.Count > 1) // a camera change, then its repaint
        {
            await ReviseShotAsync(_board[^1], "Shoot it as: Side view");
            changed = $"rewrite: {_sbStatus.Text} {_board[^1].Note.Text}\n";
            await PaintBoardAsync([_board[^1]]);
        }
        SaveBoard(Path.Combine(folder, "storyboards"), _sbVideoPrompt);
        var kept = VideoGen.SavedPlan(Path.Combine(folder, "storyboards"), _sbVideoPrompt, _board.Sum(s => s.Seconds), VideoGen.H3ShotMin);
        var page = (FrameworkElement)_sbScroll.Content;
        page.UpdateLayout();
        var shot = new RenderTargetBitmap((int)page.ActualWidth + 48, (int)page.ActualHeight + 42, 96, 96, PixelFormats.Pbgra32);
        var ground = new DrawingVisual();
        using (var d = ground.RenderOpen())
            d.DrawRectangle(Background, null, new Rect(0, 0, shot.PixelWidth, shot.PixelHeight));
        shot.Render(ground);
        var copy = new DrawingVisual(); // the page is centred in the window, so it is drawn through a brush
        using (var d = copy.RenderOpen())
            d.DrawRectangle(new VisualBrush(page), null, new Rect(24, 18, page.ActualWidth, page.ActualHeight));
        shot.Render(copy);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(shot));
        using (var file = File.Create(Path.Combine(folder, "storyboard.png")))
            png.Save(file);
        File.WriteAllText(Path.Combine(folder, "report.txt"), $"write: {wrote}\n{changed}status: {_sbStatus.Text}\nsaved plan for Video Generation: {kept?.Count ?? 0} shots\nvideo prompt:\n{_sbVideoPrompt}\nlook:\n{_sbLook.Text}\n" +
            string.Join("\n", _board.Select(s => $"--- shot {s.Index + 1} still: {s.Still}\naction: {s.Action}\npicture: {s.Picture}")));
        StopImageServer();
        return _board.Count > 1 && _board.All(s => File.Exists(s.Still));
    }
}
