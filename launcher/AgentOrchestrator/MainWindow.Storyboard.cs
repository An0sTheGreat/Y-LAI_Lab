using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AgentOrchestrator;

// The Storyboard page (the sidebar's Storyboard): the user's idea, written by a chat model into a look, a video prompt with a
// camera cut per shot and each shot's picture prompt (engine --storyboard, orchestrator.storyboard_write), painted with the
// Images page's model, then handed to Video Generation. Two equal columns in a 16:9 area: the idea on the left, four shot cards
// a page on the right. Repaints and rewrites wait in one queue, so nothing locks while another runs. The board is kept in
// <data>\storyboard\board.json and comes back after a restart (not its queue); Send keeps its shots and stills for the Video tab.
public partial class MainWindow
{
    private const string BoardShootAs = "Shoot it as: "; // a camera picked from the list, as the writer is asked for it
    private static readonly string[] BoardCameras = ["Over the shoulder", "Side view", "Wide shot", "Low angle", "Close-up", "Extreme close-up", "From above", "From behind"];
    private static readonly int[] BoardLengths = [30, 25, 20, 15, 10]; // seconds; a shot each 5 s
    private static readonly string[] BoardAspects = ["16:9", "4:3", "3:2", "21:9", "1:1", "3:4", "2:3", "9:16"];

    private sealed class BoardShot
    {
        public int Index, Seconds;
        public double At; // seconds into the shot where its still happens; 0: the shot opens on it
        public string Before = ""; // then, how the shot opens
        public string Prompt = "", Action = "", Summary = "", Picture = "", Still = "", Camera = "", Failed = "";
        public string Painted = ""; // BoardKey as the still was painted
        public bool Own, Setting; // shot 1 on the user's own picture; the camera list is being set by the page, not picked
        public int Try; // how often its picture was painted again for a fault, while Paint the stills runs
        public bool End; // the picture the video ends on: the card after the last shot, 0 s
        public int[] People = []; // who of the cast is in its picture, by number: painted from their own pictures (ShotPeople)
        public string Note = ""; // what the last paint couldn't do
        public bool Dropped; // the still is a picture the user dropped on the shot: Paint the stills leaves it
        public Border Card = null!, Over = null!;
        public Image View = null!;
        public TextBlock Empty = null!, State = null!;
        public Button? Fix; // under a note of faults: puts them in the change box
        public ComboBox? CameraBox, AtBox;
        public TextBox? Text;
    }

    // One of the cast: their own picture, painted first, or the user's. Every shot they are in is painted from it, and the video model gets it.
    private sealed class BoardFace(string name, string prompt, string still)
    {
        public readonly string Name = name, Prompt = prompt; // Prompt "": they are cut out of the user's first frame
        public string Still = still;
    }

    private readonly List<BoardFace> _sbCast = [];
    private WrapPanel _sbFaces = null!;

    private sealed class BoardJob(BoardShot shot, string? change, long seed)
    {
        public readonly BoardShot Shot = shot;
        public readonly string? Change = change; // null: paint it
        public readonly long Seed = seed;
    }

    private TextBox _sbIdea = null!, _sbOriginal = null!, _sbLook = null!;
    private ComboBox _sbWriter = null!, _sbLength = null!, _sbAspect = null!, _sbRes = null!;
    private Button _sbWrite = null!, _sbPaint = null!, _sbSend = null!, _sbCancel = null!, _sbClearPicture = null!, _sbPrev = null!, _sbNext = null!;
    private Button _sbIdentity = null!; // shown once a paint found Krea 2's identity LoRA missing, until it is there
    private string _sbIdentityFolder = ""; // where it belongs: the recipe's LoRA folder
    private Button _sbBack = null!; // the user's storyboard from before a film took the tab (MainWindow.Film.cs)
    private Image _sbThumb = null!;
    private TextBlock _sbStatus = null!, _sbShape = null!, _sbWho = null!, _sbRange = null!, _sbEmpty = null!;
    private Grid _sbShots = null!, _sbRoot = null!;
    private StackPanel _sbPager = null!;
    private ScrollViewer _sbScroll = null!;
    private readonly List<BoardShot> _board = [];
    private readonly List<BoardJob> _sbQueue = [];
    private BoardJob? _sbJob; // the queue's running job
    private bool _sbPumping, _sbWriting, _sbStopped;
    private bool _sbBlank; // the shots are being written anew: the page hides the old ones (_sbWriting is also a look at their pictures)
    private int _sbPage;
    private string _sbPicture = "", _sbPictureShape = "", _sbVideoPrompt = "";
    private string _sbBoxed = ""; // the picture the plan's boxes around its people were drawn on
    private string _sbScene = ""; // the board as H3 prompts, one for each render (orchestrator.storyboard_scenes), as JSON
    private JsonNode? _sbPlan;
    private long _sbSeed; // one seed for every still of a board
    private CancellationTokenSource? _sbCts; // the running write or job
    private string _sbFile = Path.Combine(AppSettings.DataRoot, "storyboard", "board.json");
    private DispatcherTimer? _sbSave; // a change is saved a second later

    private string BoardAspect => _sbAspect.SelectedItem as string ?? "16:9";
    private string BoardResolution => _sbRes.SelectedItem as string ?? "1080p";
    private string BoardWriterName => (_sbWriter.SelectedItem as ComboBoxItem)?.Content as string ?? "the writer";
    private string BoardKey(BoardShot s) => $"{s.Picture}\n{BoardAspect}\n{BoardResolution}" + string.Concat(s.People.Select(Face).OfType<string>().Select(p => "\n" + p));
    private static string BoardName(BoardShot s) => s.End ? "Ending" : $"Shot {s.Index + 1}";
    private bool BoardStale(BoardShot s) => !s.Own && !s.Dropped && s.Still.Length > 0 && s.Painted != BoardKey(s);

    private DialogShell? _sbHelp;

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
        EnsureBoard();
        FillBoardWriters();
        Reveal(CodeView, false);
        Reveal(ChatView, false);
        Reveal(StoryboardView, true);
        if (!_settings.StoryboardHelpShown)
        {
            _settings.StoryboardHelpShown = true;
            _settings.Save();
            ShowStoryboardHelp();
        }
    }

    // "How it works": the four steps, then what the page itself can't tell (the cuts above all). Modeless, so the page can be used beside it.
    private void ShowStoryboardHelp()
    {
        if (_sbHelp is { } open)
        {
            if (!_dialogsQuiet)
                open.Activate();
            return;
        }
        var page = new StackPanel { Margin = new Thickness(0, 0, 16, 0) }; // clear of the scroll bar
        void Part(string tag, string head, string text)
        {
            var words = BoardMuted(text);
            (words.FontSize, words.Margin) = (13, new Thickness(0, 2, 0, 0));
            page.Children.Add(new StackPanel { Tag = "help:" + tag, Margin = new Thickness(0, 0, 0, 12), Children = { new TextBlock { Text = head, FontWeight = FontWeights.SemiBold }, words } });
        }
        Part("idea", "1. Say what should happen", "Write your idea and pick a length. Start from your own picture if you have one.");
        Part("write", "2. Write the shots", "The writer describes the picture each shot starts on, and the one the video ends on. Change any of it.");
        Part("paint", "3. Paint the stills", "Every shot gets its picture. Repaint one you don't like, or drop your own on it.");
        Part("send", "4. Send to Video Generation", "The video is set up there for you. Press Generate.");
        page.Children.Add(BoardHead("Good to know"));
        Part("cuts", "You decide the cuts", "When you describe a scene step by step, write \u201CCut to\u201D wherever you want a new shot. Without it you get one long shot, because zooms, whip-pans and "
            + "follows stay inside a shot. When you only give a short idea, the writer picks the cuts.");
        var example = BoardMuted("He raises his sword and a ball of lightning grows above it. Cut to a low angle in front of him: he throws it at the camera. Cut to the mountains: it hits and they explode.");
        (example.FontSize, example.FontStyle, example.Margin) = (13, FontStyles.Italic, new Thickness(0));
        var quote = new Border { Child = example, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 12) };
        quote.SetResourceReference(Border.BackgroundProperty, "DialogInput");
        quote.SetResourceReference(Border.CornerRadiusProperty, "SmallRadius");
        page.Children.Add(quote);
        Part("long", "Cut more in a busy scene", "Only the start of each shot and the end of the video have a picture. The video model makes up the rest. Allow about 2 seconds for each thing that "
            + "happens; 20 seconds with several big moments works best as 3 or 4 shots.");
        Part("one", "Change one shot", "Say what to change beside it and press Rewrite, or pick another camera. Then press Repaint. The other shots stay as they are.");
        Part("check", "Blue text beside a picture", "Paint the stills looks at every picture and paints one with a fault again, up to two times. The text says what is still off. Press Fix this, then Rewrite and Repaint. If you like the picture, leave it.");
        Part("at", "Leave \u201CPicture at\u201D on Start", "The shot then opens on its picture. Pick a later time only for a picture of something that happens in the middle of the shot.");
        Part("people", "Use your own characters", "The people under step 2 are used in every shot. Drop a picture on one to make them look like it.");
        Part("ending", "End where the last shot is", "The ending picture should show the same place as the last shot. When it shows somewhere else, the video jumps to it.");
        var ok = new Button { Content = "Got it", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(16, 4, 16, 4), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0), IsDefault = true };
        DockPanel.SetDock(ok, Dock.Bottom);
        var body = new DockPanel { Width = 580, Children = { ok, new ScrollViewer { Content = page, MaxHeight = Math.Max(300, Math.Min(680, ActualHeight - 240)), VerticalScrollBarVisibility = ScrollBarVisibility.Auto } } };
        var dialog = _sbHelp = new DialogShell(this, "How the Storyboard works", body) { ShowActivated = !_dialogsQuiet };
        ok.Click += (_, _) => dialog.Close();
        dialog.Closed += (_, _) => _sbHelp = null;
        dialog.Show();
    }

    private void EnsureBoard()
    {
        if (StoryboardView.Children.Count > 0)
            return;
        BuildStoryboardPage();
        FillBoardWriters();
        LoadBoardState();
        _sbSave = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _sbSave.Tick += (_, _) => SaveBoardState();
        StoryboardChanged += () =>
        {
            if (!_sbSave.IsEnabled)
                _sbSave.Start(); // not restarted by later changes, so a long job's progress can't hold the save off
        };
        Application.Current.Exit += (_, _) =>
        {
            if (_sbSave.IsEnabled)
                SaveBoardState();
        };
    }

    private void FillBoardWriters()
    {
        var writer = (_sbWriter.SelectedItem as ComboBoxItem)?.Tag as string ?? ShotPlannerRole();
        _sbWriter.ItemsSource = WriterChoices().Select(c => new ComboBoxItem { Tag = c.Id, Content = c.Name }).ToList();
        _sbWriter.SelectedItem = _sbWriter.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == writer) ?? _sbWriter.Items.Cast<ComboBoxItem>().FirstOrDefault();
    }

    private void BuildStoryboardPage()
    {
        _sbIdea = BoardBox("StoryboardIdea");
        _sbOriginal = BoardBox("StoryboardOriginal");
        _sbLook = BoardBox("StoryboardLook");
        _sbWriter = BoardCombo("StoryboardWriter", null, 170);
        _sbEffort = EffortBox(BoardCombo("StoryboardEffort", null, 100));
        _sbEffortLabel = BoardLabel("Effort");
        _sbWriter.SelectionChanged += (_, _) => ShowEfforts();
        _sbWriter.DropDownOpened += (_, _) => FillBoardWriters(); // workers added or removed since, Claude's models named
        _sbLength = BoardCombo("StoryboardLength", BoardLengths, 80);
        (_sbLength.ItemStringFormat, _sbLength.SelectedItem) = ("{0} s", 20);
        _sbAspect = BoardCombo("StoryboardAspect", BoardAspects, 80);
        _sbRes = BoardCombo("StoryboardResolution", ImageGen.AutoResolutions.Where(r => r.Short >= 480).Select(r => r.Label).ToList(), 90);
        (_sbAspect.SelectedItem, _sbRes.SelectedItem) = ("16:9", "720p"); // larger than a 20 s video, and painted in half 1080p's time
        _sbAspect.SelectionChanged += (_, _) => MarkBoard();
        _sbRes.SelectionChanged += (_, _) => MarkBoard();
        _sbThumb = new Image { Height = 34, Margin = new Thickness(8, 0, 0, 0), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        _sbThumb.MouseLeftButtonUp += (_, _) => ShowImage(_sbPicture);
        _sbClearPicture = BoardButton("✕", "StoryboardClearPicture", () => SetBoardPicture(""));
        _sbClearPicture.Visibility = Visibility.Collapsed;
        var pick = BoardButton("Start from my picture", "StoryboardPicture", () =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Pictures|*.png;*.jpg;*.jpeg;*.webp;*.bmp", Title = "The picture the video starts on" };
            if (dialog.ShowDialog(this) == true)
                SetBoardPicture(dialog.FileName);
        });
        pick.Margin = new Thickness(0);
        _sbShape = BoardMuted("");
        _sbWrite = BoardButton("Write the shots", "StoryboardWrite", () => BoardToast(BoardWrite()), primary: true);
        _sbPaint = BoardButton("Paint the stills", "StoryboardPaint", () => BoardToast(BoardPaintAll()), primary: true);
        _sbCancel = BoardButton("Cancel", "StoryboardCancel", CancelBoard);
        _sbIdentity = BoardButton($"Get the character reference ({ImageGen.IdentityLora.Size / (1 << 20)} MB)", "StoryboardIdentity", () => Forget(GetIdentityAsync()));
        _sbIdentity.ToolTip = "A LoRA that lets Krea 2 paint your first frame's people again in every shot. Without it they are painted from their description.";
        _sbIdentity.Visibility = Visibility.Collapsed;
        _sbBack = BoardButton("Back to my storyboard", "StoryboardBack", BringBoardBack);
        _sbBack.ToolTip = "A film made from the Video tab is shown here. This brings back the storyboard you had before it.";
        _sbBack.Visibility = Visibility.Collapsed;
        _sbStatus = BoardMuted("Paint the stills unlocks once the shots are written.");
        (_sbStatus.Tag, _sbStatus.VerticalAlignment) = ("StoryboardStatus", VerticalAlignment.Center);
        DockPanel.SetDock(_sbCancel, Dock.Right);
        WrapPanel Row(params UIElement[] children)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            foreach (var child in children)
                row.Children.Add(child);
            return row;
        }
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 0, 6), Children = { _sbBack, _sbIdentity, _sbWrite, _sbPaint } };
        var star = new GridLength(1, GridUnitType.Star);
        var ideaRows = BoardRows(
            (GridLength.Auto, BoardMuted("What should happen? Your own words are fine.")),
            (star, BoardField(_sbIdea)),
            (GridLength.Auto, BoardMuted("Original prompt (optional): the one that made your picture. Left empty, the writer writes the look.")),
            (star, BoardField(_sbOriginal)),
            (GridLength.Auto, Row(BoardLabel("Writer"), _sbWriter, _sbEffortLabel, _sbEffort, BoardLabel("Length"), _sbLength)),
            (GridLength.Auto, Row(pick, _sbThumb, _sbClearPicture, new Border { Width = 14 }, BoardLabel("Aspect"), _sbAspect, BoardLabel("Resolution"), _sbRes)),
            (GridLength.Auto, _sbShape),
            (GridLength.Auto, buttons),
            (GridLength.Auto, new DockPanel { Children = { _sbCancel, _sbStatus } }));

        _sbSend = BoardButton("Send to Video Generation", "StoryboardSend", () => BoardToast(BoardSend(show: true)), primary: true);
        DockPanel.SetDock(_sbSend, Dock.Right);
        var sendHint = BoardMuted("Unlocks when every still is painted.");
        sendHint.VerticalAlignment = VerticalAlignment.Center;
        _sbWho = BoardHead("2 · What the writer wrote");
        var title = new TextBlock { Text = "Storyboard", FontSize = 22, FontFamily = (FontFamily)FindResource("DisplayFont"), FontWeight = FontWeights.SemiBold };
        var help = BoardButton("How it works", "StoryboardHelp", ShowStoryboardHelp);
        DockPanel.SetDock(help, Dock.Right);
        var left = BoardRows(
            (GridLength.Auto, new DockPanel { Children = { help, title } }),
            (GridLength.Auto, BoardMuted("Say what you want. A chat model writes it out shot by shot, with a camera for each.")),
            (GridLength.Auto, BoardHead("1 · Your idea")),
            (new GridLength(2, GridUnitType.Star), BoardCard(ideaRows)),
            (GridLength.Auto, _sbWho),
            (new GridLength(3, GridUnitType.Star), BoardCard(BoardRows((GridLength.Auto, _sbFaces = new WrapPanel()), (GridLength.Auto, BoardMuted("The look, used in every shot")), (star, BoardField(_sbLook))))),
            (GridLength.Auto, BoardHead("3 · Make the video")),
            (GridLength.Auto, BoardCard(new DockPanel { Children = { _sbSend, sendHint } })));
        (left.RowDefinitions[3].MinHeight, left.RowDefinitions[5].MinHeight) = (380, 120);

        _sbPrev = BoardButton("‹", "StoryboardPrev", () => TurnBoard(-1));
        _sbNext = BoardButton("›", "StoryboardNext", () => TurnBoard(1));
        _sbPrev.FontSize = _sbNext.FontSize = 18;
        (_sbPrev.Padding, _sbNext.Padding) = (new Thickness(16, 2, 16, 4), new Thickness(16, 2, 16, 4));
        _sbRange = BoardLabel("");
        (_sbRange.Tag, _sbRange.Margin) = ("StoryboardRange", new Thickness(14, 0, 8, 0));
        _sbPager = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10), Children = { _sbPrev, _sbRange, _sbNext } };
        _sbShots = new Grid();
        for (var i = 0; i < 4; i++)
            _sbShots.RowDefinitions.Add(new RowDefinition { Height = star });
        _sbEmpty = BoardMuted("");
        (_sbEmpty.HorizontalAlignment, _sbEmpty.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        var right = BoardRows((GridLength.Auto, _sbPager), (star, new Grid { Children = { _sbEmpty, _sbShots } }));

        _sbRoot = new Grid { Tag = "StoryboardPage", Margin = new Thickness(24, 18, 24, 18) };
        _sbRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = star });
        _sbRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        _sbRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = star });
        Grid.SetColumn(right, 2);
        _sbRoot.Children.Add(left);
        _sbRoot.Children.Add(right);
        _sbScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _sbRoot };
        // The whole page in one screen, 16:9 at most and centred on anything wider; a window too short for four cards scrolls.
        _sbScroll.SizeChanged += (_, _) =>
        {
            _sbRoot.Height = Math.Max(760, _sbScroll.ActualHeight - 36);
            _sbRoot.MaxWidth = _sbRoot.Height * 16 / 9;
        };
        StoryboardView.Children.Add(_sbScroll);
        foreach (var box in new[] { _sbIdea, _sbOriginal, _sbLook })
            box.TextChanged += (_, _) => StoryboardChanged?.Invoke();
        foreach (var combo in new[] { _sbWriter, _sbLength })
            combo.SelectionChanged += (_, _) => StoryboardChanged?.Invoke();
        DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock)).AddValueChanged(_sbStatus, (_, _) => StoryboardChanged?.Invoke());
        ShowBoardPage();
        MarkBoard();
    }

    private static Grid BoardRows(params (GridLength Height, UIElement Child)[] rows)
    {
        var grid = new Grid();
        foreach (var (height, child) in rows)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = height });
            Grid.SetRow(child, grid.RowDefinitions.Count - 1);
            grid.Children.Add(child);
        }
        return grid;
    }

    private TextBlock BoardMuted(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        return t;
    }

    private static TextBlock BoardLabel(string text) => new() { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };

    private TextBlock BoardHead(string text) => new() { Text = text.ToUpperInvariant(), Style = (Style)FindResource("SectionHeader"), Margin = new Thickness(0, 12, 0, 8) };

    private static TextBox BoardBox(string tag) => new()
    {
        Tag = tag, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(10, 6, 10, 6),
        Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Top,
    };

    // A text box on the theme's set-apart input ground (Field is the card's own shade in Graphite), its edge lit while typing.
    private static Border BoardField(TextBox box)
    {
        var field = new Border { Child = box, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 8) };
        field.SetResourceReference(Border.CornerRadiusProperty, "SmallRadius");
        field.SetResourceReference(Border.BackgroundProperty, "DialogInput");
        field.SetResourceReference(Border.BorderBrushProperty, "Border");
        field.IsKeyboardFocusWithinChanged += (_, _) => field.SetResourceReference(Border.BorderBrushProperty, field.IsKeyboardFocusWithin ? "Accent" : "Border");
        return field;
    }

    private static ComboBox BoardCombo(string tag, System.Collections.IEnumerable? items, double width)
    {
        var combo = new ComboBox { Tag = tag, ItemsSource = items, MinWidth = width, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        combo.SetResourceReference(Control.BackgroundProperty, "DialogInput");
        combo.SetResourceReference(Control.BorderBrushProperty, "Border");
        return combo;
    }

    private Button BoardButton(string text, string tag, Action click, bool primary = false)
    {
        var b = new Button { Content = text, Tag = tag, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        if (primary)
            b.Style = (Style)FindResource("PrimaryButton");
        else // outlined like the boxes beside it
        {
            b.SetResourceReference(Control.BackgroundProperty, "DialogInput");
            b.SetResourceReference(Control.BorderBrushProperty, "Border");
        }
        b.Click += (_, _) => click();
        return b;
    }

    private static Border BoardCard(UIElement child)
    {
        var card = new Border { Child = child, Padding = new Thickness(14, 10, 14, 10), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.CornerRadiusProperty, "CardRadius");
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

    private static double BoardRatio(string aspect) => aspect.Split(':') is [var w, var h] ? double.Parse(w) / double.Parse(h) : 1;

    private static string BoardShape(BitmapSource picture) => BoardAspects.MinBy(a => Math.Abs(Math.Log(BoardRatio(a) * picture.PixelHeight / picture.PixelWidth)))!;

    private void ShowBoardPicture(string path)
    {
        _sbPicture = path;
        var thumb = path.Length > 0 ? BoardBitmap(path, 320) : null;
        (_sbThumb.Source, _sbThumb.Visibility, _sbClearPicture.Visibility) = (thumb, thumb is null ? Visibility.Collapsed : Visibility.Visible, path.Length > 0 ? Visibility.Visible : Visibility.Collapsed);
        _sbPictureShape = thumb is null ? "" : BoardShape(thumb);
    }

    // The user's picture ("" clears it): the video starts on it and takes its shape, so Aspect follows it; the prompt it carries
    // (its own settings text, or the .json this app saves beside its pictures) fills Original prompt.
    private void SetBoardPicture(string path)
    {
        if (path.Length > 0)
            path = KeepOwnPicture(path);
        ShowBoardPicture(path);
        if (_sbPictureShape.Length > 0)
            _sbAspect.SelectedItem = _sbPictureShape;
        MarkBoard();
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

    // Every card's state, the buttons and the shape note, from the board and the queue.
    private void MarkBoard()
    {
        if (_sbShots is null)
            return; // the page is still being built
        foreach (var s in _board)
        {
            var running = _sbJob?.Shot == s ? _sbJob.Change is not null ? "Rewriting…" : s.Try == 0 ? "Painting…" : $"Painting again (try {s.Try + 1} of {StillRepaints + 1})…" : "";
            var waiting = string.Join(", ", _sbQueue.Select((j, i) => (j, i)).Where(x => x.j.Shot == s).Select(x => $"{(x.j.Change is null ? "paint" : "rewrite")} #{x.i + 1}"));
            s.State.Text = string.Join(" · ", new[] { running, waiting.Length > 0 ? "Queued: " + waiting : "" }.Where(t => t.Length > 0));
            if (s.State.Text.Length == 0)
                s.State.Text = s.Failed.Length > 0 ? s.Failed : s.Note;
            s.State.Visibility = s.State.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (s.Fix is not null)
                s.Fix.Visibility = s.State.Text.StartsWith(LookAtThis, StringComparison.Ordinal) ? Visibility.Visible : Visibility.Collapsed;
            var painting = running.StartsWith("Painting", StringComparison.Ordinal);
            var stale = BoardStale(s);
            s.View.Opacity = painting ? 0.3 : stale ? 0.4 : 1;
            s.Over.Visibility = stale && !painting ? Visibility.Visible : Visibility.Collapsed;
            s.Empty.Text = painting ? "Painting…" : "Not painted yet\nDrop a picture here";
            s.Empty.Visibility = s.View.Source is null ? Visibility.Visible : Visibility.Collapsed;
        }
        var busy = _sbJob is not null || _sbQueue.Count > 0 || _filming;
        _sbWrite.IsEnabled = !busy && !_sbWriting; // writing again replaces every card
        _sbPaint.IsEnabled = !_sbWriting && !_filming && _board.Any(s => !s.Own);
        _sbSend.IsEnabled = !busy && !_sbWriting && _board.Count > 0 && _board.All(s => File.Exists(s.Still));
        _sbCancel.Visibility = busy || _sbWriting ? Visibility.Visible : Visibility.Collapsed;
        var off = _sbPictureShape.Length > 0 && BoardAspect != _sbPictureShape;
        _sbShape.Text = off ? $"The video takes your picture's shape ({_sbPictureShape}), so these stills won't match it." : "";
        _sbShape.Visibility = off ? Visibility.Visible : Visibility.Collapsed;
        StoryboardChanged?.Invoke();
    }

    private void TurnBoard(int by)
    {
        _sbPage += by;
        ShowBoardPage();
    }

    // Four cards a page, the arrows above them once there are more.
    // What the pager says of a page of four cards; the ending is the last card, not a shot (pageOf in storyboard.js says the same).
    private static string BoardRange(int cards, int page, bool ending)
    {
        var (shots, from) = (ending ? cards - 1 : cards, page * 4 + 1);
        var to = Math.Min(shots, from + 3);
        return from > shots ? "Ending" : (from == to ? $"Shot {from}" : $"Shots {from}-{to}") + $" of {shots}" + (ending && cards <= from + 3 ? " and the ending" : "");
    }

    private void ShowBoardPage()
    {
        var pages = Math.Max(1, (_board.Count + 3) / 4);
        _sbPage = Math.Clamp(_sbPage, 0, pages - 1);
        foreach (var s in _board)
        {
            s.Card.Visibility = s.Index / 4 == _sbPage ? Visibility.Visible : Visibility.Collapsed;
            s.Card.Margin = new Thickness(0, s.Index % 4 == 0 ? 0 : 12, 0, 0);
            Grid.SetRow(s.Card, s.Index % 4);
        }
        _sbPager.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        _sbRange.Text = BoardRange(_board.Count, _sbPage, _board.Any(s => s.End));
        (_sbPrev.IsEnabled, _sbNext.IsEnabled) = (_sbPage > 0, _sbPage < pages - 1);
        _sbShots.Visibility = _sbBlank ? Visibility.Collapsed : Visibility.Visible;
        _sbEmpty.Text = _sbBlank ? $"{BoardWriterName} is writing the shots…" : "Your shots appear here.";
        _sbEmpty.Visibility = _sbBlank || _board.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CancelBoard()
    {
        _sbStopped = true;
        _sbQueue.Clear();
        _sbCts?.Cancel(); // painting registers CancelImageGen on it
        _sbStatus.Text = "Cancelled";
        foreach (var s in _board.Where(s => s.CameraBox is not null))
            SetCamera(s, s.Camera); // a camera still waiting goes back to the one the prompt has
        MarkBoard();
    }

    // One engine --storyboard request with the writer's model, after any video or picture holding the GPU hands it back.
    private async Task<JsonElement> AskBoardAsync(JsonObject request, CancellationToken ct)
    {
        var writer = (_sbWriter.SelectedItem as ComboBoxItem)?.Tag as string ?? "planner";
        request["worker"] = WriterWire(writer);
        var gated = false;
        _plans++;
        try
        {
            if (_videoOnGpu || ImageBusy || _planning)
                _sbStatus.Text = "Waiting for the GPU…";
            await _planGate.WaitAsync(ct);
            gated = true;
            while (_videoOnGpu || ImageBusy || _chatBusy && !_filmForChat)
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

    // What went wrong, null when the shots are written.
    private async Task<string?> WriteBoardAsync()
    {
        if (_sbWriting || _sbPumping)
            return "the board is busy";
        using var cts = new CancellationTokenSource();
        (_sbCts, _sbWriting, _sbBlank) = (cts, true, true);
        ShowBoardPage();
        MarkBoard();
        try
        {
            var picture = _sbPicture;
            var writer = BoardWriterName;
            var made = await AskBoardAsync(new JsonObject { ["idea"] = _sbIdea.Text.Trim(), ["look"] = _sbOriginal.Text.Trim(), ["seconds"] = (int)_sbLength.SelectedItem, ["has_picture"] = picture.Length > 0,
                ["picture"] = picture.Length > 0 && BoardBitmap(picture, 32) is not null ? ChatCopy(picture).DataUrl : null }, cts.Token);
            ShowBoard(made, picture);
            _sbWho.Text = $"2 · What {writer} wrote".ToUpperInvariant();
            var blind = picture.Length > 0 && !(made.TryGetProperty("saw_picture", out var saw) && saw.GetBoolean());
            _sbStatus.Text = "Done. Check the shots, then paint." + (blind ? " The writer can't see pictures, so it worked from your text." : "");
            return null;
        }
        catch (OperationCanceledException) { return _sbStatus.Text = "Cancelled"; }
        catch (Exception x) when (x is ComfyException or IOException or JsonException or InvalidOperationException or KeyNotFoundException or System.ComponentModel.Win32Exception)
        {
            Log($"Storyboard failed: {x.Message}");
            _sbStatus.Text = "Failed: " + x.Message;
            return x.Message;
        }
        finally
        {
            (_sbCts, _sbWriting, _sbBlank) = (null, false, false);
            ShowBoardPage();
            MarkBoard();
        }
    }

    // The engine's plan as cards.
    private void ShowBoard(JsonElement made, string picture)
    {
        _sbLook.Text = Str(made, "look");
        (_sbVideoPrompt, _sbScene) = (Str(made, "video_prompt"), made.TryGetProperty("scenes", out var scenes) ? scenes.GetRawText() : "");
        _sbPlan = made.TryGetProperty("plan", out var plan) ? JsonNode.Parse(plan.GetRawText()) : null;
        (_sbSeed, _sbBoxed) = (Random.Shared.Next(), picture);
        _board.Clear();
        _sbShots.Children.Clear();
        _sbCast.Clear();
        if (made.TryGetProperty("cast", out var cast))
            _sbCast.AddRange(cast.EnumerateArray().Select(c => new BoardFace(Str(c, "name"), Str(c, "picture"), Str(c, "still")))); // still: the live test's
        _sbPage = 0;
        foreach (var shot in made.GetProperty("shots").EnumerateArray())
            AddBoardShot(new BoardShot
            {
                Index = _board.Count, Seconds = shot.GetProperty("seconds").GetInt32(), Prompt = Str(shot, "prompt"), Action = Str(shot, "action"),
                Summary = Str(shot, "summary"), Picture = Str(shot, "picture"), Camera = Str(shot, "camera"), Own = _board.Count == 0 && picture.Length > 0,
                Still = _board.Count == 0 ? picture : "",
                At = shot.TryGetProperty("still_at", out var at) ? at.GetDouble() : 0, People = BoardPeople(shot),
            });
        if (made.TryGetProperty("ending", out var ending))
            AddBoardShot(new BoardShot { Index = _board.Count, End = true, Summary = "The video ends on this picture.", Picture = Str(ending, "picture"), Camera = Str(ending, "camera"), People = BoardPeople(ending) });
        ShowFaces();
    }

    private static int[] BoardPeople(JsonElement made) => made.TryGetProperty("people", out var people) ? [.. people.EnumerateArray().Select(p => p.GetInt32())] : [];

    // The cast's own pictures over the look: a click opens one, a dropped or picked picture takes its place, Paint again makes another.
    private void ShowFaces()
    {
        _sbFaces.Children.Clear();
        for (var k = 1; k <= _sbCast.Count; k++)
        {
            var (who, face) = (k, _sbCast[k - 1]);
            var still = CastPicture(who);
            var frame = new Border { Width = 54, Height = 84, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), AllowDrop = true, Cursor = Cursors.Hand, Tag = "StoryboardFace",
                ToolTip = $"{face.Name}: painted first, then used for every shot they are in. Drop a picture here to use your own.",
                Child = new Image { Source = still is null ? null : BoardBitmap(still, 240), Stretch = Stretch.UniformToFill } };
            frame.SetResourceReference(Border.BackgroundProperty, "Field");
            frame.SetResourceReference(Border.BorderBrushProperty, "Border");
            System.Windows.Automation.AutomationProperties.SetName(frame, face.Name);
            frame.MouseLeftButtonUp += (_, _) =>
            {
                if (still is not null)
                    ShowImage(still, [still], 0);
            };
            frame.DragOver += (_, e) => (e.Effects, e.Handled) = (DroppedImage(e) is null ? DragDropEffects.None : DragDropEffects.Copy, true);
            frame.Drop += (_, e) =>
            {
                e.Handled = true;
                if (DroppedImage(e) is { } path)
                    BoardToast(BoardSetFace(who, path));
            };
            var (own, again) = (new MenuItem { Header = "Use my own picture…" }, new MenuItem { Header = "Paint again", IsEnabled = face.Prompt.Length > 0 && still is not null });
            own.Click += (_, _) =>
            {
                var pick = new Microsoft.Win32.OpenFileDialog { Filter = "Pictures|*.png;*.jpg;*.jpeg;*.webp;*.bmp" };
                if (pick.ShowDialog(this) == true)
                    BoardToast(BoardSetFace(who, pick.FileName));
            };
            again.Click += (_, _) => BoardToast(BoardSetFace(who, null));
            frame.ContextMenu = new ContextMenu { Items = { own, again } };
            var name = BoardMuted(face.Name);
            (name.MaxWidth, name.TextWrapping, name.TextTrimming, name.FontSize) = (76, TextWrapping.NoWrap, TextTrimming.CharacterEllipsis, 11);
            _sbFaces.Children.Add(new StackPanel { Margin = new Thickness(0, 0, 10, 8), Children = { frame, name } });
        }
    }

    // path: the user's picture of one of the cast; null: theirs is painted again, and the shots they are in with it. What stopped it, or null.
    private string? BoardSetFace(int who, string? path)
    {
        if (who < 1 || who > _sbCast.Count)
            return "No such character";
        if (_sbWriting || _sbPumping || _filming)
            return "The characters are locked while jobs run";
        if (path is not null && BoardBitmap(path, 320) is null)
            return "That picture couldn't be opened";
        _sbCast[who - 1].Still = path is null ? "" : KeepOwnPicture(path);
        ShowFaces();
        Forget(path is not null || _sbPlan?["cast"]?[who - 1]?["written"] is not null ? RecastAsync(who, path is not null) : PaintFacesShotsAsync(who));
        return null;
    }

    // The shots' words follow one of the cast's new picture (orchestrator.storyboard_recast; no model): the user's own is described by nothing but
    // itself, so the writer's words for somebody else don't fight it. Their shots are stale then; for a picture painted again they are painted too.
    private async Task RecastAsync(int who, bool own)
    {
        _sbWriting = true;
        MarkBoard();
        try
        {
            var made = await RunEngineJsonAsync(new JsonObject { ["recast"] = new JsonObject { ["plan"] = _sbPlan?.DeepClone(), ["who"] = who, ["own"] = own, ["look"] = _sbLook.Text.Trim() } }, "--storyboard", Log, CancellationToken.None);
            (_sbPlan, _sbScene) = (JsonNode.Parse(made.GetProperty("plan").GetRawText()), made.GetProperty("scenes").GetRawText());
            foreach (var s in _board.Where(s => !s.Own && s.People.Contains(who)))
                s.Text!.Text = made.GetProperty("pictures")[s.Index].GetString()!;
        }
        catch (Exception x) when (x is ComfyException or IOException or JsonException or InvalidOperationException or KeyNotFoundException or System.ComponentModel.Win32Exception)
        {
            Log($"Storyboard: the shots' words still describe the character as written: {x.Message}");
        }
        finally
        {
            _sbWriting = false;
            MarkBoard();
        }
        if (!own)
            await PaintFacesShotsAsync(who);
    }

    private async Task PaintFacesShotsAsync(int who)
    {
        MarkBoard();
        if (_board.Where(s => !s.Own && !s.Dropped && s.People.Contains(who)).ToList() is { Count: > 0 } shots)
            await PaintAllAsync(shots);
    }

    private void AddBoardShot(BoardShot s)
    {
        _board.Add(s);
        var star = new GridLength(1, GridUnitType.Star);
        s.View = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(s.View, BitmapScalingMode.HighQuality);
        s.Empty = BoardMuted("");
        s.Empty.TextAlignment = TextAlignment.Center;
        (s.Empty.HorizontalAlignment, s.Empty.VerticalAlignment) = (HorizontalAlignment.Center, VerticalAlignment.Center);
        s.Over = new Border
        {
            Child = new TextBlock { Text = "Changed: Repaint", FontSize = 12 }, Padding = new Thickness(8, 4, 8, 4), CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
        };
        s.Over.SetResourceReference(Border.BackgroundProperty, "Panel");
        var frame = new Border { Child = new Grid { Children = { s.Empty, s.View, s.Over } }, Cursor = Cursors.Hand, Background = Brushes.Transparent };
        frame.SetResourceReference(Border.CornerRadiusProperty, "SmallRadius");
        frame.MouseLeftButtonUp += (_, _) => OpenStill(s);
        (frame.AllowDrop, frame.BorderThickness, frame.BorderBrush) = (true, new Thickness(2), Brushes.Transparent);
        void Over(object _, DragEventArgs e)
        {
            var takes = DroppedImage(e) is not null;
            (e.Effects, e.Handled) = (takes ? DragDropEffects.Copy : DragDropEffects.None, true);
            if (takes)
                frame.SetResourceReference(Border.BorderBrushProperty, "Accent");
        }
        frame.DragEnter += Over;
        frame.DragOver += Over;
        frame.DragLeave += (_, _) => frame.BorderBrush = Brushes.Transparent;
        frame.Drop += (_, e) =>
        {
            (frame.BorderBrush, e.Handled) = (Brushes.Transparent, true);
            if (DroppedImage(e) is { } path)
                BoardToast(BoardSetStill(s.Index, path));
        };
        s.State = BoardMuted("");
        s.State.FontWeight = FontWeights.SemiBold;
        s.State.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        var line = BoardMuted(s.Summary.Length > 0 ? s.Summary : s.Action);
        (line.ToolTip, line.MaxHeight, line.TextTrimming, line.Margin) = (s.Action, 34, TextTrimming.CharacterEllipsis, new Thickness(0, 4, 0, 0));
        var when = new DockPanel { LastChildFill = false };
        if (s.Index > 0 && !s.End) // shot 1's picture is the video's start, the ending its last frame
        {
            s.AtBox = BoardCombo("StoryboardStillAt", Enumerable.Range(0, Math.Max(0, s.Seconds - 1) * 2 + 1)
                .Select(i => i == 0 ? "Start" : FormattableString.Invariant($"{i / 2.0:0.#} s")).ToList(), 90);
            s.AtBox.ToolTip = "When this picture happens in the shot. Start: the shot opens on it. Later: the video moves into it, and waits for it if the action gets there first.";
            ShowAt(s);
            s.AtBox.SelectionChanged += (_, _) =>
            {
                if (s.Setting || s.AtBox.SelectedIndex < 0)
                    return;
                s.At = s.AtBox.SelectedIndex / 2.0;
                MarkBoard();
            };
            var label = BoardMuted("Picture at");
            (label.VerticalAlignment, label.Margin) = (VerticalAlignment.Center, new Thickness(0, 0, 8, 0));
            when.Margin = new Thickness(0, 6, 0, 0);
            when.Children.Add(label);
            when.Children.Add(s.AtBox);
        }
        var fixRow = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left };
        var picture = BoardRows((star, frame), (GridLength.Auto, when), (GridLength.Auto, s.State), (GridLength.Auto, fixRow), (GridLength.Auto, line));

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6), LastChildFill = true };
        Grid words;
        if (s.Own)
        {
            head.Children.Add(BoardLabel($"Shot {s.Index + 1} · {s.Seconds} s"));
            words = BoardRows((GridLength.Auto, head), (GridLength.Auto, BoardMuted("Your picture: the video starts on it.")));
        }
        else
        {
            s.CameraBox = BoardCombo("StoryboardCamera", null, 150);
            s.CameraBox.Margin = new Thickness(0);
            SetCamera(s, s.Camera);
            s.CameraBox.SelectionChanged += (_, _) =>
            {
                if (!s.Setting && s.CameraBox.SelectedItem is string picked)
                    QueueBoard(new BoardJob(s, BoardShootAs + picked, _sbSeed));
            };
            var camera = BoardMuted("Camera");
            (camera.VerticalAlignment, camera.Margin) = (VerticalAlignment.Center, new Thickness(0, 0, 8, 0));
            DockPanel.SetDock(s.CameraBox, Dock.Right);
            DockPanel.SetDock(camera, Dock.Right);
            head.Children.Add(s.CameraBox);
            head.Children.Add(camera);
            head.Children.Add(BoardLabel(s.End ? "Ending" : $"Shot {s.Index + 1} · {s.Seconds} s"));
            s.Text = BoardBox("StoryboardShotPrompt");
            s.Text.Text = s.Picture;
            s.Text.TextChanged += (_, _) =>
            {
                s.Picture = s.Text.Text.Trim();
                MarkBoard();
            };
            var ask = new TextBox { Tag = "StoryboardAsk", Padding = new Thickness(10, 5, 10, 5), Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
            var hint = BoardMuted("Ask for a change, e.g. show his face close up");
            (hint.IsHitTestVisible, hint.TextWrapping, hint.TextTrimming, hint.Margin) = (false, TextWrapping.NoWrap, TextTrimming.CharacterEllipsis, new Thickness(12, 0, 8, 0));
            hint.VerticalAlignment = VerticalAlignment.Center;
            ask.TextChanged += (_, _) => hint.Visibility = ask.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var askField = BoardField(ask);
            askField.Margin = new Thickness(0);
            s.Fix = BoardButton("Fix this", "StoryboardFix", () =>
            {
                ask.Text = "Change the picture so it no longer has these faults, with a simpler framing if it needs one: " + s.Note[LookAtThis.Length..];
                ask.Focus();
                ask.CaretIndex = ask.Text.Length;
            });
            s.Fix.ToolTip = "Puts these faults in the box beside it, to change if you like. Then press Rewrite, and Repaint.";
            (s.Fix.Margin, s.Fix.Visibility) = (new Thickness(0, 2, 0, 4), Visibility.Collapsed);
            fixRow.Children.Add(s.Fix);
            void Rewrite()
            {
                if (BoardEnqueue(s.Index, "rewrite", ask.Text) is null)
                    ask.Text = "";
            }
            ask.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter)
                    Rewrite();
            };
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    BoardButton("Rewrite", "StoryboardRewrite", Rewrite),
                    BoardButton("Repaint", "StoryboardRepaint", () => BoardEnqueue(s.Index, "paint")),
                },
            };
            DockPanel.SetDock(actions, Dock.Right);
            var askRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0), Children = { actions, new Grid { Children = { askField, hint } } } };
            var field = BoardField(s.Text);
            field.Margin = new Thickness(0);
            words = BoardRows((GridLength.Auto, head), (star, field), (GridLength.Auto, askRow));
        }
        var columns = new Grid();
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(45, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(55, GridUnitType.Star) });
        Grid.SetColumn(words, 2);
        columns.Children.Add(picture);
        columns.Children.Add(words);
        s.Card = BoardCard(columns);
        s.Card.Padding = new Thickness(10);
        _sbShots.Children.Add(s.Card);
        LoadStill(s);
    }

    // The list showing the shot's camera (the writer's own words join it), without asking for a rewrite.
    private static void SetCamera(BoardShot s, string camera)
    {
        var cameras = camera.Length == 0 || BoardCameras.Contains(camera, StringComparer.OrdinalIgnoreCase) ? BoardCameras : [camera, .. BoardCameras];
        s.Setting = true;
        s.CameraBox!.ItemsSource = cameras;
        s.CameraBox.SelectedItem = cameras.FirstOrDefault(c => c.Equals(camera, StringComparison.OrdinalIgnoreCase));
        s.Setting = false;
    }

    // The list showing when the shot's still happens, without counting as a pick.
    private static void ShowAt(BoardShot s)
    {
        if (s.AtBox is null)
            return;
        s.Setting = true;
        s.AtBox.SelectedIndex = Math.Clamp((int)Math.Round(s.At * 2), 0, s.AtBox.Items.Count - 1);
        s.Setting = false;
    }

    private static void LoadStill(BoardShot s) => s.View.Source = File.Exists(s.Still) ? BoardBitmap(s.Still, 960) : null;

    // A still full screen in the app, Left and Right through the painted ones.
    private void OpenStill(BoardShot s)
    {
        if (!File.Exists(s.Still))
            return;
        var stills = _board.Select(x => x.Still).Where(File.Exists).ToList();
        ShowImage(s.Still, stills, stills.IndexOf(s.Still));
    }

    private void QueueBoard(BoardJob job)
    {
        if (_sbWriting || job.Change is null && _sbQueue.LastOrDefault(j => j.Shot == job.Shot) is { Change: null })
            return; // that still is already waiting to be painted
        (job.Shot.Failed, _sbStopped) = ("", false);
        _sbQueue.Add(job);
        MarkBoard();
        Forget(PumpBoardAsync());
    }

    private Func<Task>? _boardPaintForSmoke; // --video-smoke: the waiting paints without an image model

    private async Task PumpBoardAsync()
    {
        if (_sbPumping)
            return;
        _sbPumping = true;
        try
        {
            while (_sbQueue.Count > 0)
                await (_sbQueue[0].Change is null ? _boardPaintForSmoke?.Invoke() ?? PaintQueuedAsync() : RewriteQueuedAsync());
            if (!_sbStopped)
                _sbStatus.Text = _board.FirstOrDefault(s => s.Failed.Length > 0) is { } failed ? $"{BoardName(failed)}: {failed.Failed}" : "Queue finished.";
        }
        finally
        {
            _sbPumping = false;
            MarkBoard();
        }
    }

    private async Task RewriteQueuedAsync()
    {
        var job = _sbQueue[0];
        _sbQueue.RemoveAt(0);
        var s = job.Shot;
        using var cts = new CancellationTokenSource();
        (_sbCts, _sbJob) = (cts, job);
        MarkBoard();
        try
        {
            var made = await AskBoardAsync(new JsonObject { ["revise"] = new JsonObject { ["index"] = s.Index, ["look"] = _sbLook.Text.Trim(), ["plan"] = _sbPlan?.DeepClone(), ["change"] = job.Change } }, cts.Token);
            (s.End ? _board[s.Index - 1] : s).Action = Str(made, "action"); // the last shot runs into the ending
            (_sbScene, s.People) = (made.GetProperty("scenes").GetRawText(), BoardPeople(made));
            if (Str(made, "prompt") is { Length: > 0 } prompt)
                s.Prompt = prompt;
            if (made.TryGetProperty("plan", out var plan))
                _sbPlan = JsonNode.Parse(plan.GetRawText());
            s.Text!.Text = Str(made, "picture");
            // a typed change may move the camera; a picked one stays as picked
            s.Camera = job.Change!.StartsWith(BoardShootAs, StringComparison.Ordinal) ? job.Change[BoardShootAs.Length..]
                : Str(made, "camera") is { Length: > 0 } camera ? camera : s.Camera;
        }
        catch (OperationCanceledException) { }
        catch (Exception x) when (x is ComfyException or IOException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log($"Storyboard rewrite failed: {x.Message}");
            s.Failed = "Rewrite failed: " + x.Message;
        }
        finally
        {
            (_sbCts, _sbJob) = (null, null);
            if (!_sbQueue.Any(j => j.Shot == s && j.Change is not null))
                SetCamera(s, s.Camera);
            MarkBoard();
        }
    }

    // The waiting paints up to the next rewrite, as one image job, with the Images page's model and settings at the board's
    // aspect and resolution.
    private async Task PaintQueuedAsync()
    {
        using var cts = new CancellationTokenSource();
        _sbCts = cts;
        try
        {
            while (ImageBusy)
            {
                _sbStatus.Text = "Waiting for the image generator…";
                await Task.Delay(250, cts.Token);
            }
            ScanImageFolder();
            if (ImagesView.Children.Count == 0)
                BuildImagesPage(); // the job paints through the page's status and Low VRAM controls
            var page = ReadImageSettings();
            if ((_imgRemoteMode && page.RemoteModel.Length == 0) || (_imgSharedMode && page.SharedModel.Length == 0))
            {
                Toast("Choose an image model on the Images page first", "#F7C873");
                foreach (var waiting in _sbQueue.Where(j => j.Change is null))
                    waiting.Shot.Failed = "Not painted: choose an image model on the Images page";
                _sbQueue.RemoveAll(j => j.Change is null);
                return;
            }
            var multiple = ImageGen.ChatModel(page)?.Recipe?.Multiple ?? 16;
            await RunImageJob(async ct =>
            {
                using var stop = cts.Token.Register(CancelImageGen);
                while (!cts.IsCancellationRequested && _sbQueue is [{ Change: null } job, ..])
                {
                    _sbQueue.RemoveAt(0);
                    await PaintShotAsync(job, page, multiple, ct);
                }
            });
        }
        catch (OperationCanceledException) { }
        finally
        {
            _sbCts = null;
            MarkBoard();
        }
    }

    // The identity LoRA from Hugging Face into the folder sd-server takes the recipe's LoRAs from (it loads none from elsewhere).
    private async Task GetIdentityAsync()
    {
        var file = ImageGen.IdentityLora;
        _sbIdentity.IsEnabled = false;
        try
        {
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AgentOrchestrator");
            var progress = new Progress<HubProgress>(p => _sbStatus.Text = $"Getting the character reference… {p.DoneBytes >> 20} of {file.Size >> 20} MB");
            await new HubDownloader(http, ImageGen.ModelsRoot, HubLayout.Flat, HubDownloader.EnvToken()).DownloadAsync(file.Repo, "main", [new HubDownloadFile(file.Path, file.Size)], progress, CancellationToken.None);
            Directory.CreateDirectory(_sbIdentityFolder);
            File.Move(ImageGen.LocalPath(ImageGen.ModelsRoot, file), Path.Combine(_sbIdentityFolder, file.Path), overwrite: true);
            _sbIdentity.Visibility = Visibility.Collapsed;
            _sbStatus.Text = "The character reference is here: Paint the stills again to use it.";
        }
        catch (Exception x) // a download can fail in as many ways as the network and the disk can; the button stays for another try
        {
            Log($"Storyboard: the character reference couldn't be downloaded: {x.Message}");
            _sbStatus.Text = "The character reference couldn't be downloaded: " + x.Message;
        }
        finally { _sbIdentity.IsEnabled = true; }
    }

    private async Task PaintShotAsync(BoardJob job, ImageSettings page, int multiple, CancellationToken ct)
    {
        var s = job.Shot;
        ImageSettings Run(string prompt, long seed, string aspect)
        {
            var made = JsonSerializer.Deserialize<ImageSettings>(JsonSerializer.Serialize(page))!;
            (made.Prompt, made.Negative, made.Batch, made.InitImage, made.Seed, made.Aspect) = (prompt, "", 1, "", seed, aspect);
            (made.Width, made.Height) = ImageGen.AutoSize(ImageGen.AutoResolutions.First(r => r.Label == BoardResolution).Short, aspect, multiple);
            return made;
        }
        var run = Run(s.Picture, job.Seed, BoardAspect);
        if (run.Prompt.Length == 0)
        {
            s.Failed = "Not painted: its prompt is empty";
            return;
        }
        var recipe = ImageGen.Recipe(run.RecipeId);
        var loras = ImageGen.LoraFolder(recipe, run.LocalModel, _imgFolderFiles, ImageGen.ModelsRoot, _settings.ImageParts.GetValueOrDefault(recipe.Id));
        var why = _sbCast.Count == 0 ? "" : ImageGen.WithReference(Run("", 0, BoardAspect), [], loras); // can it paint somebody from a picture at all?
        if (why == ImageGen.NoIdentityLora && loras is not null)
            (_sbIdentityFolder, _sbIdentity.Visibility) = (loras, Visibility.Visible);
        _sbJob = job;
        var (before, name) = (s.Still, BoardName(s));
        s.Note = "";
        MarkBoard();
        _imgStatusTap = (text, _) => _sbStatus.Text = name + (s.Try > 0 ? $", again to mend a fault (try {s.Try + 1} of {StillRepaints + 1})" : "") + $": {text}" + (_sbQueue.Count > 0 ? $" · {_sbQueue.Count} waiting" : "");
        try
        {
            await FreeGpuForImageAsync(run, ct);
            async Task<string?> Paint(ImageSettings settings, string what)
            {
                _sbStatus.Text = $"Painting {what}…";
                var files = await PaintAsync(settings, () => Toast("Not enough GPU memory: trying again with Low VRAM"), ct);
                return files.Select(f => f.Final).FirstOrDefault(File.Exists);
            }
            foreach (var face in _sbCast.Where(f => why.Length == 0 && f.Prompt.Length > 0 && !File.Exists(f.Still)).ToList())
            {
                name = face.Name;
                face.Still = await Paint(Run(face.Prompt, Random.Shared.Next(), "9:16"), face.Name) ?? "";
                ShowFaces();
            }
            name = BoardName(s);
            var (key, people) = (BoardKey(s), ShotPeople(s));
            if (people.Count > 0)
                why = ImageGen.WithReference(run, people, loras);
            else if (s.People.Length > 0 && why.Length == 0)
                why = "nobody in it has a picture yet";
            s.Note = s.People.Length > 0 && s.Index > 0 && why.Length > 0 ? $"Painted from its text alone: {why}" : "";
            var file = await Paint(run, s.End ? "the ending" : $"shot {s.Index + 1}");
            if (s.Still != before)
                return; // a picture was dropped on the shot meanwhile
            if (file is not null)
            {
                (s.Still, s.Painted, s.Dropped) = (file, key, false);
                LoadStill(s);
            }
            else
                s.Failed = "Not painted: " + _imgStatus.Text;
        }
        catch (Exception x) when (x is not OperationCanceledException)
        {
            s.Failed = "Not painted: " + x.Message.Split('\n')[0];
            throw; // the image job logs it
        }
        finally
        {
            (_imgStatusTap, _sbJob) = (null, null);
            MarkBoard();
        }
    }

    // The pictures a shot's people are painted from: each one's own, from left to right; without any the first frame, which copies its view too.
    private IReadOnlyList<string> ShotPeople(BoardShot s)
    {
        var own = s.People.Select(CastPicture).OfType<string>().ToList();
        return own.Count == 0 && s.People.Length > 0 && s.Index > 0 && File.Exists(_board[0].Still) ? [_board[0].Still] : own;
    }

    // The board on Video Generation: its video prompt, length and first frame filled in, and its shots and stills kept where that
    // tab looks first for this prompt (VideoGen.SaveStoryboard). The video takes the first frame's shape. show: the desktop goes
    // to that tab (the web app's Send leaves it where it is). Returns what stopped it, or null.
    internal string? BoardSend(bool show = false)
    {
        EnsureBoard();
        if (_sbWriting || _sbPumping || _filming || _board.Count == 0 || !_board.All(s => File.Exists(s.Still)))
            return "Paint every still first";
        if (show)
            OpenVideos();
        else if (VideosView.Children.Count == 0)
            BuildVideosPage();
        var v = _settings.VideoGen;
        (v.Prompt, v.Seconds, v.FirstFrame, v.SplitShots, v.UsePlanner) = (_sbVideoPrompt, _board.Sum(s => s.Seconds), _board[0].Still, true, true);
        ApplyVideoSettings(v);
        v.Prompt = _vidPrompt.Text; // the box's own text is the key the queue looks the storyboard up by
        VideoSettingsEdited();
        _settings.Save();
        try
        {
            SaveBoard(VideoGen.StoryboardsFolder, _vidPrompt.Text);
            ShowVideoStoryboard();
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
        {
            return "The storyboard couldn't be saved: " + x.Message;
        }
        Toast(v.Model == VideoGen.MiniMaxH3 ? "Storyboard sent: press Generate" : "Sent. The stills need MiniMax H3: choose it here before Generate", v.Model == VideoGen.MiniMaxH3 ? null : "#F7C873");
        return null;
    }

    private void SaveBoard(string folder, string prompt, string from = "") => VideoGen.SaveStoryboard(folder, prompt, _board.Sum(s => s.Seconds),
        [.. _board.Where(s => !s.End).Select(s => new VideoShot(s.Seconds, s.Prompt, s.Index > 0, s.Index > 0 ? s.Still : null, s.Index > 0 ? s.At : 0, s.Index > 0 ? s.Before : ""))],
        BoardScenes(), from);

    // The board's renders (VideoGen.SavedScenes): the part's first frame, each character's own picture, every later
    // shot's picture on its cut (or further in, "Picture at"), and the ending. null for a board from before this. Another picture
    // on shot 1 than the one the boxes were drawn on: its characters go by the whole picture.
    private List<VideoScene>? BoardScenes()
    {
        if (_sbScene.Length == 0)
            return null;
        List<VideoScene> made = [];
        foreach (var part in JsonNode.Parse(_sbScene)!.AsArray())
        {
            var (from, count) = ((int)part!["from"]!, (int)part["shots"]!);
            List<ScenePicture> pictures = [new("first", _board[from].Still, 0)];
            for (var k = 1; k <= ((_sbPlan?["cast"] as JsonArray)?.Count ?? 0); k++)
                if (((string)part["prompt"]!).Contains($"<Picture cast{k}>") && CastPicture(k) is { } person)
                    pictures.Add(new($"cast{k}", person));
            double cut = _board[from].Seconds;
            foreach (var s in _board.Skip(from + 1).Take(count - 1))
            {
                pictures.Add(new($"shot{s.Index - from + 1}", s.Still, cut + s.At, s.At));
                cut += s.Seconds;
            }
            if (_board.ElementAtOrDefault(from + count) is { End: true } end)
                pictures.Add(new("end", end.Still, cut));
            made.Add(new((string)part["prompt"]!, pictures, Seconds: (int)part["seconds"]!, Most: (int)part["most"]!));
        }
        return made;
    }

    // The own picture of one of the cast, by number, painted or the user's; null without one.
    private string? Face(int who) => _sbCast.ElementAtOrDefault(who - 1)?.Still is { } still && File.Exists(still) ? still : null;

    // The same, or else they are cut out of the first frame where the writer saw them; null without a box on this picture.
    private string? CastPicture(int who)
    {
        if (Face(who) is { } own)
            return own;
        if (who < 1 || _board[0].Still != _sbBoxed || (_sbPlan?["cast"] as JsonArray)?.ElementAtOrDefault(who - 1)?["box"] is not JsonArray { Count: 4 } box)
            return null;
        var at = box.Select(v => v!.GetValue<double>()).ToArray();
        var key = $"{_sbBoxed} {string.Join(" ", at)}";
        if (!_sbCuts.TryGetValue(key, out var cut) || !File.Exists(cut))
            if (!File.Exists(_sbBoxed))
                return null; // the user deleted the picture
            else
                _sbCuts[key] = cut = CutOut(_sbBoxed, at, VideoGen.StoryboardsFolder);
        return cut;
    }

    private readonly Dictionary<string, string> _sbCuts = []; // CastPicture's files, by picture and box

    // The part of a picture a box marks (left, top, right, bottom as fractions), a little wider than the writer drew it, as its own file.
    private static string CutOut(string picture, double[] box, string folder)
    {
        var frame = BitmapFrame.Create(new MemoryStream(File.ReadAllBytes(picture)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        int X(double v) => (int)(Math.Clamp(v, 0, 1) * frame.PixelWidth);
        int Y(double v) => (int)(Math.Clamp(v, 0, 1) * frame.PixelHeight);
        var (left, top) = (X(box[0] - 0.04), Y(box[1] - 0.06));
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(new CroppedBitmap(frame, new Int32Rect(left, top, Math.Max(1, X(box[2] + 0.04) - left), Math.Max(1, Y(box[3] + 0.06) - top)))));
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"cast-{Guid.NewGuid():N}.png");
        using var file = File.Create(path);
        png.Save(file);
        return path;
    }

    // The board as the web app sees it (MainWindow.WebStoryboard.cs): one board, shared with this page. UI thread only; nothing
    // here opens a dialog, and each method returns what stopped it, or null. StoryboardChanged: something in the state moved.
    internal event Action? StoryboardChanged;

    internal sealed record StoryboardShot(int Index, int Seconds, string Camera, string[] Cameras, string Prompt, string Action, string Summary, string Still, bool Own, bool Stale, string State, double At = 0, bool End = false);
    internal sealed record StoryboardJob(int Shot, string Kind); // Kind: paint, rewrite or camera
    internal sealed record StoryboardWriter(string Role, string Name);
    internal sealed record StoryboardState(string Idea, string Original, string Writer, StoryboardWriter[] Writers, int Seconds, int[] Lengths,
        string Aspect, string[] Aspects, string Resolution, string[] Resolutions, string Picture, string Look, string Heading, string Status, string Note,
        bool Writing, bool CanWrite, bool CanPaint, bool CanSend, StoryboardShot[] Shots, StoryboardJob? Running, StoryboardJob[] Waiting);

    internal StoryboardState BoardState()
    {
        EnsureBoard();
        static StoryboardJob Job(BoardJob j) => new(j.Shot.Index, j.Change is null ? "paint" : j.Change.StartsWith(BoardShootAs, StringComparison.Ordinal) ? "camera" : "rewrite");
        return new(_sbIdea.Text, _sbOriginal.Text, (_sbWriter.SelectedItem as ComboBoxItem)?.Tag as string ?? ShotPlannerRole(),
            [.. WriterChoices().Select(c => new StoryboardWriter(c.Id, c.Name))], (int)_sbLength.SelectedItem, BoardLengths,
            BoardAspect, BoardAspects, BoardResolution, [.. _sbRes.Items.Cast<string>()], _sbPicture, _sbLook.Text, _sbWho.Text, _sbStatus.Text, _sbShape.Text,
            _sbWriting, _sbWrite.IsEnabled, _sbPaint.IsEnabled, _sbSend.IsEnabled,
            [.. _board.Select(s => new StoryboardShot(s.Index, s.Seconds, s.CameraBox?.SelectedItem as string ?? s.Camera, s.CameraBox is null ? [] : [.. s.CameraBox.Items.Cast<string>()],
                s.Picture, s.Action, s.Summary, s.Still, s.Own, BoardStale(s), s.State.Text, s.At, s.End))],
            _sbJob is null ? null : Job(_sbJob), [.. _sbQueue.Select(Job)]);
    }

    // null leaves that input as it is.
    internal string? BoardSetInputs(string? idea = null, string? original = null, string? writer = null, int? seconds = null, string? aspect = null, string? resolution = null)
    {
        EnsureBoard();
        ComboBoxItem? Writer() => _sbWriter.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == writer);
        if (writer is not null && Writer() is null)
            FillBoardWriters();
        if (writer is not null && Writer() is null)
            return "That writer isn't available";
        if (seconds is { } length && !BoardLengths.Contains(length))
            return "Unknown length";
        if (aspect is not null && !BoardAspects.Contains(aspect) || resolution is not null && !_sbRes.Items.Contains(resolution))
            return "Unknown shape or resolution";
        if (idea is not null)
            _sbIdea.Text = idea;
        if (original is not null)
            _sbOriginal.Text = original;
        if (writer is not null)
            _sbWriter.SelectedItem = Writer();
        if (seconds is { } s)
            _sbLength.SelectedItem = s;
        if (aspect is not null)
            _sbAspect.SelectedItem = aspect;
        if (resolution is not null)
            _sbRes.SelectedItem = resolution;
        return null;
    }

    internal string? BoardSetPicture(string path)
    {
        EnsureBoard();
        if (path.Length > 0 && BoardBitmap(path, 32) is null)
            return "That picture couldn't be opened";
        SetBoardPicture(path);
        return null;
    }

    // The user's own picture as a shot's still (dropped on its thumbnail): used for the video as it is.
    internal string? BoardSetStill(int index, string path)
    {
        EnsureBoard();
        if (_sbWriting)
            return "The shots are still being written";
        if (index < 0 || index >= _board.Count)
            return "No such shot";
        if (BoardBitmap(path, 320) is not { } picture)
            return "That picture couldn't be opened";
        var s = _board[index];
        _sbQueue.RemoveAll(j => j.Shot == s && j.Change is null); // a waiting paint would cover it
        (s.Still, s.Dropped, s.Failed) = (KeepOwnPicture(path), true, "");
        if (index == 0)
            _sbPictureShape = BoardShape(picture); // the video takes its shape
        LoadStill(s);
        MarkBoard();
        return null;
    }

    internal string? BoardWrite()
    {
        EnsureBoard();
        if (_sbIdea.Text.Trim().Length == 0)
            return "Say what should happen first";
        if (_sbWriting || _sbPumping || _sbQueue.Count > 0 || _filming)
            return "Write is locked while jobs run";
        _filmBoard = false;
        Forget(WriteBoardAsync());
        return null;
    }

    internal string? BoardPaintAll()
    {
        EnsureBoard();
        if (_sbWriting || _filming)
            return "The shots are still being written";
        var shots = _board.Where(s => !s.Own && !s.Dropped).ToList();
        if (shots.Count == 0)
            return _board.Count == 0 ? "Write the shots first" : "Every shot has your own picture; Repaint replaces one";
        Forget(PaintAllAsync(shots));
        return null;
    }

    private async Task PaintAllAsync(List<BoardShot> all)
    {
        _filming = true;
        try { await PaintCheckedAsync(all, CancellationToken.None); }
        catch (OperationCanceledException) { }
        finally
        {
            _filming = false;
            MarkBoard();
        }
    }

    // kind: paint, rewrite (text: the change) or camera (text: one of the shot's Cameras).
    internal string? BoardEnqueue(int index, string kind, string text = "")
    {
        if (BoardShotAt(index, out var s) is { } error)
            return error;
        switch (kind)
        {
            case "paint":
                QueueBoard(new BoardJob(s, null, Random.Shared.Next()));
                return null;
            case "rewrite":
                if (text.Trim().Length == 0)
                    return "Say what to change first";
                QueueBoard(new BoardJob(s, text.Trim(), _sbSeed));
                return null;
            case "camera":
                if (s.CameraBox!.Items.Cast<string>().FirstOrDefault(c => c.Equals(text, StringComparison.OrdinalIgnoreCase)) is not { } camera)
                    return "Unknown camera";
                s.CameraBox.SelectedItem = camera; // its SelectionChanged queues the rewrite
                return null;
            default:
                return "Unknown action";
        }
    }

    internal string? BoardEditShot(int index, string prompt)
    {
        if (BoardShotAt(index, out var s) is { } error)
            return error;
        s.Text!.Text = prompt; // marks the still stale
        return null;
    }

    // The shot's "Picture at" list picked from the phone; its own handler keeps it.
    internal string? BoardSetAt(int index, double at)
    {
        if (BoardShotAt(index, out var s) is { } error)
            return error;
        var pick = at * 2;
        if (s.AtBox is null || pick != Math.Floor(pick) || pick < 0 || pick >= s.AtBox.Items.Count)
            return "That shot's picture can't happen then";
        s.AtBox.SelectedIndex = (int)pick;
        return null;
    }

    internal string? BoardSetLook(string text)
    {
        EnsureBoard();
        _sbLook.Text = text;
        return null;
    }

    internal string? BoardCancel()
    {
        EnsureBoard();
        CancelBoard();
        return null;
    }

    private string? BoardShotAt(int index, out BoardShot shot)
    {
        EnsureBoard();
        shot = null!;
        if (_sbWriting)
            return "The shots are still being written";
        if (index < 0 || index >= _board.Count)
            return "No such shot";
        if (_board[index].Own)
            return "Shot 1 is your picture";
        shot = _board[index];
        return null;
    }

    private void BoardToast(string? problem)
    {
        if (problem is not null)
            Toast(problem, "#F7C873");
    }

    private sealed record SavedShot(int Seconds, string Prompt, string Action, string Summary, string Picture, string Still, string Camera, string Painted, bool Own, bool Dropped, double At = 0, string? Before = null, bool End = false, int[]? People = null);
    private sealed record SavedBoard(string Idea, string Original, string Writer, int Seconds, string Aspect, string Resolution, string Picture, string Look,
        string Heading, string VideoPrompt, string? Plan, long Seed, int Page, SavedShot[] Shots, string? Scene = null, string? Boxed = null, bool Film = false, SavedFace[]? Cast = null);
    private sealed record SavedFace(string Name, string Prompt, string Still);

    private void SaveBoardState()
    {
        _sbSave?.Stop();
        var saved = new SavedBoard(_sbIdea.Text, _sbOriginal.Text, (_sbWriter.SelectedItem as ComboBoxItem)?.Tag as string ?? "", (int)_sbLength.SelectedItem,
            BoardAspect, BoardResolution, _sbPicture, _sbLook.Text, _sbWho.Text, _sbVideoPrompt, _sbPlan?.ToJsonString(), _sbSeed, _sbPage,
            [.. _board.Select(s => new SavedShot(s.Seconds, s.Prompt, s.Action, s.Summary, s.Picture, s.Still, s.Camera, s.Painted, s.Own, s.Dropped, s.At, s.Before, s.End, s.People))], _sbScene, _sbBoxed, _filmBoard,
            [.. _sbCast.Select(f => new SavedFace(f.Name, f.Prompt, f.Still))]);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_sbFile)!);
            File.WriteAllText(_sbFile + ".tmp", JsonSerializer.Serialize(saved));
            File.Move(_sbFile + ".tmp", _sbFile, overwrite: true);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log($"The storyboard couldn't be saved: {x.Message}"); }
    }

    // A film's length joins the list when it isn't one of them.
    private void SetBoardLength(int seconds)
    {
        if (!BoardLengths.Contains(seconds) && !_sbLength.Items.Contains(seconds))
            _sbLength.ItemsSource = BoardLengths.Append(seconds).OrderDescending().ToList();
        _sbLength.SelectedItem = seconds;
    }

    private void LoadBoardState()
    {
        SavedBoard? saved;
        try
        {
            if (!File.Exists(_sbFile))
                return;
            saved = JsonSerializer.Deserialize<SavedBoard>(File.ReadAllText(_sbFile));
            if (saved?.Shots is null)
                return;
            _sbPlan = saved.Plan is { } plan ? JsonNode.Parse(plan) : null;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException)
        {
            Log($"The saved storyboard couldn't be read: {x.Message}");
            try { File.Copy(_sbFile, _sbFile + ".bad", overwrite: true); } // the next save replaces it
            catch (Exception copy) when (copy is IOException or UnauthorizedAccessException) { }
            return;
        }
        (_sbIdea.Text, _sbOriginal.Text, _sbLook.Text) = (saved.Idea, saved.Original, saved.Look);
        _sbWriter.SelectedItem = _sbWriter.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == saved.Writer) ?? _sbWriter.SelectedItem;
        SetBoardLength(saved.Seconds);
        (_sbAspect.SelectedItem, _sbRes.SelectedItem) = (saved.Aspect, saved.Resolution);
        ShowBoardPicture(saved.Picture);
        (_sbWho.Text, _sbVideoPrompt, _sbSeed, _sbScene) = (saved.Heading, saved.VideoPrompt, saved.Seed, saved.Scene ?? "");
        (_sbBoxed, _filmBoard) = (saved.Boxed ?? saved.Picture, saved.Film);
        _sbBack.Visibility = _filmBoard && File.Exists(BoardBefore) ? Visibility.Visible : Visibility.Collapsed;
        _sbCast.Clear();
        _sbCast.AddRange((saved.Cast ?? []).Select(f => new BoardFace(f.Name, f.Prompt, f.Still)));
        foreach (var shot in saved.Shots)
            AddBoardShot(new BoardShot
            {
                Index = _board.Count, Seconds = shot.Seconds, Prompt = shot.Prompt, Action = shot.Action, Summary = shot.Summary, Picture = shot.Picture,
                Still = shot.Still, Camera = shot.Camera, Painted = shot.Painted, Own = shot.Own, Dropped = shot.Dropped, At = shot.At, Before = shot.Before ?? "", End = shot.End, People = shot.People ?? [],
            });
        if (_board.Count > 0 && _board[0].Dropped && BoardBitmap(_board[0].Still, 320) is { } first)
            _sbPictureShape = BoardShape(first);
        _sbPage = saved.Page;
        ShowFaces();
        if (_board.Count > 0)
            _sbStatus.Text = "Your storyboard is back.";
        ShowBoardPage();
        MarkBoard();
    }

    private Border? _vidBoard; // Video Generation's Storyboard section
    private WrapPanel _vidBoardStills = null!;
    private TextBlock _vidBoardNote = null!;

    // The storyboard Video Generation has for its prompt, length and first frame (the queue's own lookup), null without one.
    internal List<VideoShot>? SentStoryboard() => _settings.VideoGen is { FirstFrame.Length: > 0 } v
        ? VideoGen.SavedPlan(VideoGen.StoryboardsFolder, v.Prompt, v.Seconds, VideoGen.BoardShotMin, least: 1) : null;

    // Its stills on the tab, by shot, and the settings that would drop or change it locked until Reset. A model or switch that is
    // not set for a storyboard stays open, so it can be.
    private void ShowVideoStoryboard()
    {
        if (_vidBoard is null)
            return;
        var v = _settings.VideoGen;
        var shots = SentStoryboard();
        var on = shots is not null;
        _vidBoard.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        (_vidPrompt.IsReadOnly, _vidPrompt.Opacity) = (on, on ? 0.5 : 1);
        var seconds = (FrameworkElement)((FrameworkElement)_vidSeconds.Parent).Parent; // the whole stepper
        (seconds.IsEnabled, seconds.Opacity) = (!on, on ? 0.4 : 1);
        (_vidFirstZone.IsEnabled, _vidFirstZone.Opacity) = (!on, on ? 0.5 : 1);
        _vidModel.IsEnabled = !(on && v.Model == VideoGen.MiniMaxH3);
        _vidPlan.IsEnabled = !(on && v.UsePlanner);
        _vidSplit.IsEnabled = v.UsePlanner && !(on && v.SplitShots);
        _vidReplan.IsEnabled = _vidPlanner.IsEnabled = !on; // neither is used with a storyboard
        _vidBoardStills.Children.Clear();
        if (shots is null)
            return;
        var stills = shots.Select((s, i) => i == 0 ? v.FirstFrame : s.Picture ?? "").ToList();
        var there = stills.Where(File.Exists).ToList();
        for (var i = 0; i < stills.Count; i++)
        {
            var path = stills[i];
            var image = new Image { Width = 116, Height = 66, Stretch = Stretch.Uniform, Source = File.Exists(path) ? BoardBitmap(path, 232) : null };
            var frame = new Border { Child = image, Width = 116, Height = 66, Cursor = Cursors.Hand };
            frame.SetResourceReference(Border.BackgroundProperty, "Field");
            frame.SetResourceReference(Border.CornerRadiusProperty, "SmallRadius");
            frame.MouseLeftButtonUp += (_, _) =>
            {
                if (File.Exists(path))
                    ShowImage(path, there, there.IndexOf(path));
            };
            var label = BoardMuted($"Shot {i + 1} · {shots[i].Seconds} s" + (File.Exists(path) ? "" : " · picture missing"));
            _vidBoardStills.Children.Add(new StackPanel { Width = 116, Margin = new Thickness(0, 0, 8, 6), Children = { frame, label } });
        }
        _vidBoardNote.Text = v.Model != VideoGen.MiniMaxH3 ? "Choose MiniMax H3 to use these stills."
            : !v.UsePlanner || !v.SplitShots ? "Turn on the shot planner and Direct longer videos to use these stills."
            : BoardUse();
    }

    internal static string BoardUse() => "Generate films these in one pass, or in parts that meet at a cut. Reset to change the prompt, length or first frame.";

    // Takes the storyboard off the tab (the saved files and the Storyboard tab's board stay): no prompt or first frame, nothing locked.
    internal void ResetVideoStoryboard()
    {
        if (VideosView.Children.Count == 0)
            BuildVideosPage();
        _vidPrompt.Text = _settings.VideoGen.Prompt = "";
        SetFirstFrame("");
        VideoSettingsEdited();
    }

    // --storyboard-live (App.xaml.cs): the page in a 1920x1080 window, saved as <folder>\*.png with report.txt. An idea
    // "@plan.json" shows that plan with its "still" pictures (layout only, no GPU); any other idea is a real write, paint,
    // queued camera change and repaint (uses the GPU; "?idea" stops after writing, "!idea" also sends the board and renders it). Without a data
    // folder of its own nothing is sent to Video Generation and no setting is saved.
    internal async Task<bool> StoryboardLiveAsync(string folder, string idea, string picture)
    {
        Directory.CreateDirectory(folder);
        _sbFile = Path.Combine(folder, "board.json"); // never the user's board
        (Width, Height) = (1920, 1080);
        _settings.StoryboardHelpShown = true; // memory only: no guide over the pictures
        OpenStoryboard();
        var report = "";
        async Task Shoot(string name, FrameworkElement? view = null)
        {
            await Task.Delay(800);
            view ??= StoryboardView;
            var shot = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var copy = new DrawingVisual(); // the whole view, not just what is drawn in it
            using (var d = copy.RenderOpen())
            {
                var all = new Rect(0, 0, view.ActualWidth, view.ActualHeight);
                d.DrawRectangle(Background, null, all);
                d.DrawRectangle(new VisualBrush(view) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = all }, null, all);
            }
            shot.Render(copy);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(shot));
            using var file = File.Create(Path.Combine(folder, name + ".png"));
            png.Save(file);
        }
        async Task Idle()
        {
            while (_sbPumping || _sbQueue.Count > 0 || _filming)
                await Task.Delay(500);
        }
        if (idea.StartsWith('*')) // "*prompt": Generate itself, from the prompt to the film, in a data folder of its own with its settings
        {
            if (Environment.GetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA") is not { Length: > 0 })
                return false;
            var (v, film, started) = (_settings.VideoGen, "", DateTime.Now);
            try { film = await EnqueuePlannedVideoAsync(new(idea[1..], "", picture.Length > 0 ? picture : null, v.Seconds, 24, 424242, v.Aspect, v.Megapixels), false); }
            catch (ComfyException x) { report = $"failed: {x.Message}\n"; }
            await Shoot("page1");
            TurnBoard(1);
            await Shoot("page2");
            File.WriteAllText(Path.Combine(folder, "report.txt"), report + $"video: {film}\ntook: {DateTime.Now - started:h\\:mm\\:ss}\nscene prompt:\n{_sbScene}\n"
                + string.Join("\n", _board.Select(s => $"--- {BoardName(s)} {s.Seconds} s: {s.Still} {s.Failed}{s.Note}\n{s.Picture}")));
            return File.Exists(film);
        }
        if (idea.StartsWith('@'))
        {
            using var plan = JsonDocument.Parse(File.ReadAllText(idea[1..]));
            if (picture.Length > 0)
                SetBoardPicture(picture);
            ShowBoard(plan.RootElement, picture);
            foreach (var (shot, s) in plan.RootElement.GetProperty("shots").EnumerateArray().Zip(_board))
                if (Str(shot, "still") is { Length: > 0 } still)
                {
                    (s.Still, s.Painted) = (still, BoardKey(s));
                    LoadStill(s);
                }
            if (_board[^1] is { End: true } last)
            {
                (last.Still, last.Painted) = (Str(plan.RootElement.GetProperty("ending"), "still"), BoardKey(last));
                LoadStill(last);
            }
            ShowBoardPage();
            MarkBoard();
            await Shoot("page1");
            TurnBoard(1);
            await Shoot("page2");
            TurnBoard(-1);
            Width = 2560;
            await Shoot("wide");
            var changes = 0; // the web app's way in (nothing here starts a job)
            StoryboardChanged += () => changes++;
            report = $"web: {BoardWrite()} | {BoardEnqueue(99, "paint")} | {BoardEnqueue(1, "camera", "nope")} | edit {BoardEditShot(1, "x")} | inputs {BoardSetInputs(idea: "y", seconds: 30, aspect: "4:3")}\n";
            report += $"changes: {changes}\n{JsonSerializer.Serialize(BoardState() with { Shots = [BoardState().Shots[1]] })}\n";
        }
        else
        {
            var (writeOnly, render) = (idea.StartsWith('?'), idea.StartsWith('!')); // "?idea": the writer only; "!idea": on to the video
            _sbIdea.Text = idea.TrimStart('?', '!');
            _sbLength.SelectedItem = 20;
            if (picture.Length > 0)
                SetBoardPicture(picture);
            await WriteBoardAsync();
            report = $"write: {_sbStatus.Text}\n";
            if (_board.Count > 1 && !writeOnly)
            {
                _sbPaint.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await Task.Delay(3000);
                if (render)
                {
                    await Idle();
                    await Shoot("painted");
                    return await RenderLiveAsync(folder, report, Shoot);
                }
                SetCamera(_board[^1], _board[^1].Camera); // then a picked camera and a repaint, queued behind the paints
                _board[^1].CameraBox!.SelectedItem = "Side view";
                QueueBoard(new BoardJob(_board[^1], null, Random.Shared.Next()));
                report += $"queued while painting: {_board[^1].State.Text} | write enabled {_sbWrite.IsEnabled}, paint enabled {_sbPaint.IsEnabled}\n";
                await Shoot("queued");
                await Idle();
            }
            await Shoot("page1");
            TurnBoard(1);
            await Shoot("page2");
            SaveBoard(Path.Combine(folder, "storyboards"), _sbVideoPrompt);
            var kept = VideoGen.SavedPlan(Path.Combine(folder, "storyboards"), _sbVideoPrompt, _board.Sum(s => s.Seconds), VideoGen.BoardShotMin, least: 1);
            report += $"status: {_sbStatus.Text}\nsaved plan for Video Generation: {kept?.Count ?? 0} shots\nsend enabled: {_sbSend.IsEnabled}\n";
        }
        string Scene() => BoardScenes() is [var scene, ..] scenes
            ? $"scene: {scenes.Count} ways, {scene.Pictures.Count} pictures, pins {string.Join(" ", scene.Pictures.Where(p => p.At is not null).Select(p => FormattableString.Invariant($"{p.At}")))}\n" : "scene: none\n";
        if (_board.Count > 1 && _board.All(s => File.Exists(s.Still))) // the one-pass render's pictures; another first frame has no characters cut out of it
            report += Scene() + $"another picture on shot 1: {BoardSetStill(0, _board[0].Still)} | {Scene()}";
        if (_sbCast.Count > 0 && File.Exists(_board[0].Still)) // the user's own picture of somebody: the shots' words follow it
        {
            while (_sbWriting) // the web app's Write above, where there is an idea and an engine
                await Task.Delay(100);
            report += $"own face: {BoardSetFace(1, _board[0].Still)} | locked: {BoardSetFace(1, _board[0].Still)}";
            while (_sbWriting)
                await Task.Delay(100);
            report += $" | {string.Join(" | ", _board.Select(s => $"{s.People.Contains(1)} {s.Picture.Contains("exactly as in their own picture")} {BoardStale(s)}"))}\n";
        }
        if (_board.Count > 1) // a dropped picture, then the board saved and read back into a new page
        {
            report += $"drop: {BoardSetStill(1, _board[0].Still.Length > 0 ? _board[0].Still : picture)} | stale {BoardStale(_board[1])}\n";
            SaveBoardState();
            var was = JsonSerializer.Serialize(BoardState() with { Status = "" });
            _board.Clear();
            StoryboardView.Children.Clear();
            BuildStoryboardPage();
            FillBoardWriters();
            LoadBoardState();
            var now = JsonSerializer.Serialize(BoardState() with { Status = "" });
            report += $"restored the same: {was == now}\n" + (was == now ? "" : $"was {was}\nnow {now}\n");
            await Shoot("restored");
        }
        // Send and Reset on Video Generation: only with its own data folder, so no real setting or saved storyboard is touched
        if (_board.Count > 1 && Environment.GetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA") is { Length: > 0 })
        {
            _settings.VideoGen.Model = VideoGen.MiniMaxH3;
            foreach (var s in _board.Skip(1).ToList())
                BoardSetStill(s.Index, _board[0].Still);
            string Locks() => $"prompt {(_vidPrompt.IsReadOnly ? "locked" : "open")}, duration {(((FrameworkElement)((FrameworkElement)_vidSeconds.Parent).Parent).IsEnabled ? "open" : "locked")}, " +
                $"first frame {(_vidFirstZone.IsEnabled ? "open" : "locked")}, model {(_vidModel.IsEnabled ? "open" : "locked")}, split {(_vidSplit.IsEnabled ? "open" : "locked")}, planner {(_vidPlan.IsEnabled ? "open" : "locked")}";
            report += $"send: {BoardSend(show: true)} | shots {SentStoryboard()?.Count ?? 0} | {Locks()}\n";
            await Shoot("video", VideosView);
            ReadVideoSettings(); // what Generate does first
            _settings.VideoGen.Mode = "balanced";
            VideoSettingsEdited();
            report += $"after balanced look: shots {SentStoryboard()?.Count ?? 0}\n";
            ResetVideoStoryboard();
            report += $"reset: shots {SentStoryboard()?.Count ?? 0} | section {_vidBoard!.Visibility} | {Locks()}\n";
            await Shoot("video-reset", VideosView);
        }
        File.WriteAllText(Path.Combine(folder, "report.txt"), report +
            string.Join("\n", _board.Select(s => $"--- shot {s.Index + 1} camera: {s.Camera} stale: {BoardStale(s)} still: {s.Still}\npicture: {s.Picture}")));
        StopImageServer();
        return _board.Count > 1 && _board.All(s => File.Exists(s.Still));
    }

    // --storyboard-live "!idea": the painted board sent to Video Generation and rendered there, in a data folder of its own.
    private async Task<bool> RenderLiveAsync(string folder, string report, Func<string, FrameworkElement?, Task> shoot)
    {
        var made = "";
        if (Environment.GetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA") is { Length: > 0 } && _board.All(s => File.Exists(s.Still)))
        {
            _settings.VideoGen.Model = VideoGen.MiniMaxH3;
            _settings.VideoGen.Mode = "quality";
            report += $"send: {BoardSend(show: true)}\n";
            await shoot("video", VideosView);
            var v = _settings.VideoGen;
            StopImageServer();
            try { made = await EnqueuePlannedVideoAsync(new(v.Prompt, "", v.FirstFrame, v.Seconds, 24, 424242, v.Aspect, v.Megapixels), false); }
            catch (ComfyException x) { report += $"render failed: {x.Message}\n"; }
        }
        File.WriteAllText(Path.Combine(folder, "report.txt"), report + $"video: {made}\nscene prompt:\n{_sbScene}\n"
            + string.Join("\n", _board.Select(s => $"--- {BoardName(s)} {s.Seconds} s: {s.Still} {s.Failed}{s.Note}\n{s.Picture}")));
        return File.Exists(made);
    }
}
