using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;

namespace AgentOrchestrator;

// --screenshots <folder>: the README's pictures. The caller seeds the data folder (AGENT_ORCHESTRATOR_DATA) with a chat
// and a Code conversation; they are rendered off-screen in several looks, as --ui-smoke's snapshots are.
public partial class MainWindow
{
    // Saves a picture of target (rendered without a screen) as a PNG.
    internal static void SavePicture(FrameworkElement target, string path) => SavePicture(Picture(target, target), path);

    // At the monitor's DPI, or at 96 DPI (one pixel per DIP: --screenshots' 1920x1080 window is 1920x1080 px whatever the scaling).
    private static RenderTargetBitmap Picture(Visual visual, FrameworkElement size, bool at96 = false)
    {
        var dpi = at96 ? new DpiScale(1, 1) : VisualTreeHelper.GetDpi(size);
        var bitmap = new RenderTargetBitmap((int)Math.Round(size.ActualWidth * dpi.DpiScaleX), (int)Math.Round(size.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    private static void SavePicture(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        encoder.Save(file);
    }

    // A project run part-way through, as the events of a Start project run draw it: the Lead works an item, the Reviewer
    // checks it, and a rule marks each switch from one model to the other.
    private async Task RunPictureAsync(Func<Task> settle)
    {
        foreach (var json in new[]
        {
            """{"e":"model","role":"planner","id":"Qwen3.5-4B Q4_K_M"}""",
            """{"e":"message","role":"planner","text":"Item 2 of 4: the forecast fetch. The page skeleton is in place, so I'll add `weather.js` and call it from `index.html`.","final":false}""",
            """{"e":"tool","role":"planner","name":"write_file","args":"{\"path\":\"weather.js\"}","result":"Wrote weather.js (38 lines)"}""",
            """{"e":"tool","role":"planner","name":"run_checks","args":"{}","result":"fetch test: passed (4 of 4)"}""",
            """{"e":"message","role":"planner","text":"weather.js fetches the forecast, caches it for ten minutes and the fetch test passes. Item 2 is ready for review.","final":false}""",
            """{"e":"model","role":"reviewer","id":"Qwen3.5-4B Q4_K_M"}""",
            """{"e":"message","role":"reviewer","text":"PASS. The fetch is cached, errors fall back to the last forecast, and nothing outside weather.js changed.","final":false}""",
            """{"e":"model","role":"planner","id":"Qwen3.5-4B Q4_K_M"}""",
            """{"e":"message","role":"planner","text":"Item 2 is recorded in STATE.md. Item 3 of 4: the today card.","final":false}""",
        })
            _lines.Enqueue(LauncherLogic.EventPrefix + json);
        DrainLines();
        await settle();
    }

    internal async Task RunScreenshotsAsync(string folder)
    {
        _settingsShow = window => { window.ShowActivated = false; window.Show(); };
        _dialogsQuiet = true;
        // Paths a picture may show stay neutral: the Hugging Face cache (Model Hub's folder chip, the Images page's models line).
        Environment.SetEnvironmentVariable("HF_HUB_CACHE", @"C:\Models\huggingface\hub");
        // and the sidebar's profile row: a sample name, never the Windows user name it falls back to (memory only, never saved).
        _settings.ProfileName = "Sam";
        RefreshProfile();
        static Task Settle() => Task.Delay(800);
        var view = _store.View();
        var entries = view.Ungrouped.Concat(view.Groups.SelectMany(g => g.Items)).ToList();
        var chat = entries.FirstOrDefault(e => e.Kind == "chat");
        var code = entries.FirstOrDefault(e => e.Kind != "chat");
        // The status bar's folder: the seeded project's, never the folder the app runs from.
        if (code is not null && _store.Get(code.Id)?.Folder is { Length: > 0 } seeded)
            ProjectPath = seeded;
        void Look(string theme, string accent)
        {
            _settings.Theme = theme;
            _settings.ThemeAccents[theme] = accent;
            ApplyTheme();
        }
        // The window's picture, with a popup window or popover's content (its own window, which a WPF picture leaves out) drawn at its place.
        BitmapSource Shot(FrameworkElement? over = null, Point at = default)
        {
            if (over is null)
                return Picture(this, this, at96: true);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(Picture(this, this, at96: true), new Rect(0, 0, ActualWidth, ActualHeight));
                dc.DrawImage(Picture(over, over, at96: true), new Rect(at, new Size(over.ActualWidth, over.ActualHeight)));
            }
            return Picture(visual, this, at96: true);
        }
        void Save(string name, BitmapSource picture) => SavePicture(picture, Path.Combine(folder, name + ".png"));
        void Snap(string name) => Save(name, Shot());
        // A dialog as it shows on screen: centred over the window's picture.
        void SnapDialog(string name, Window dialog) => Save(name, Shot(dialog, new Point((ActualWidth - dialog.ActualWidth) / 2, (ActualHeight - dialog.ActualHeight) / 2)));
        // A part of a picture: area, kept inside the window.
        BitmapSource Crop(BitmapSource picture, Rect area)
        {
            area.Intersect(new Rect(0, 0, ActualWidth, ActualHeight));
            return new CroppedBitmap(picture, new Int32Rect((int)area.X, (int)area.Y, (int)area.Width, (int)area.Height));
        }
        Rect Bounds(FrameworkElement e, double padX, double padY)
        {
            var r = new Rect(e.TranslatePoint(new Point(), this), new Size(e.ActualWidth, e.ActualHeight));
            r.Inflate(padX, padY);
            return r;
        }
        // The browser's page is a WebView2 window, which a WPF picture leaves blank: its own capture is drawn over that spot.
        async Task SnapBrowser(string name)
        {
            if (_web?.CoreWebView2 is not { } core)
                return;
            using var shot = new MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, shot);
            shot.Position = 0;
            var page = BitmapFrame.Create(shot, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var window = Picture(this, this, at96: true);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawImage(window, new Rect(0, 0, ActualWidth, ActualHeight));
                dc.DrawImage(page, new Rect(_web.TranslatePoint(new Point(), this), new Size(_web.ActualWidth, _web.ActualHeight)));
            }
            SavePicture(Picture(visual, this, at96: true), Path.Combine(folder, name + ".png"));
        }

        await Settle();
        // Tandem, the main workflow: Lead and Partner, the Partner starting with Basalt on a sample pack (empty files: nothing runs).
        var packs = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(AppSettings.DataRoot.TrimEnd('\\', '/'))!, "models")).FullName; // beside the seeded data: a neutral path, never the user's temp folder
        foreach (var pack in new[] { "Qwen4-27B.basalt", "Flash-Next-80B.basalt" })
            File.WriteAllText(Path.Combine(packs, pack), "");
        File.WriteAllText(Path.Combine(packs, "basalt.exe"), "");
        (_settings.BasaltModelsDir, _settings.BasaltExe) = (packs, Path.Combine(packs, "basalt.exe"));
        SetWorkflow("tandem");
        _settings.StartWith = new() { [Tandem.Partner] = new StartWith { Kind = "basalt", Basalt = BasaltChoices(Path.Combine(packs, "Flash-Next-80B.basalt")) } };
        await Settle();
        // Graphite with its light-gray accent (the app's default look) comes first: chat-Graphite is the README's opening picture.
        foreach (var (theme, accent) in new[] { ("Graphite", "Silver"), ("ParchmentDark", "Clay"), ("Parchment", "Clay"), ("Oled", "Purple"), ("Glass", "LightBlue"), ("Gold", "Gold") })
        {
            Look(theme, accent);
            if (chat is not null)
            {
                OpenChatConversation(chat.Id);
                ShowView(chat: true);
                await Settle();
                ChatScroll.ScrollToTop(); // from the first message, headings and all
                await Settle();
                Snap("chat-" + theme);
            }
        }
        Look("Graphite", "Silver");
        // The Profile window on made-up figures (memory only, never saved): a year of use on this PC and a second one, an OpenRouter
        // credit (a sample key: the credit lookup is held off while the picture is taken) and the demo PCs on the tailnet.
        {
            var random = new Random(3);
            _stats.Others["Laptop"] = new UsageStats();
            for (var d = 0; d < 120; d++)
                if (random.NextDouble() < 0.7)
                    (d % 2 == 0 ? _stats : _stats.Others["Laptop"]).Daily[UsageStats.Key(DateTime.Today.AddDays(-d))] = random.Next(200_000, 9_000_000);
            (_stats.Lifetime, _stats.LongestTaskSeconds) = (_stats.Daily.Values.Sum(), 4 * 3600 + 27 * 60);
            _stats.Others["Laptop"].Lifetime = _stats.Others["Laptop"].Daily.Values.Sum();
            Tailscale.Device Pc(string name, string ip, bool online) => new("1", name, "windows", System.Net.IPAddress.Parse(ip), online, "");
            var tailnetBefore = _tailnet;
            _tailnet = new("Running", Pc("Studio-PC", "100.64.0.1", true), [Pc("Laptop", "100.64.0.2", true), Pc("Media-PC", "100.64.0.3", true), Pc("Old-Desktop", "100.64.0.4", false)],
                "you@example.com", "", "", []);
            var keyBefore = Environment.GetEnvironmentVariable(ImageKeyEnv);
            Environment.SetEnvironmentVariable(ImageKeyEnv, "sample");
            (_credit, _creditBusy) = (12.48m, true);
            _profileShow = w => { w.ShowActivated = false; w.Show(); };
            OpenProfile();
            await Settle();
            if (_profileWindow is { } profile)
            {
                SnapDialog("profile", profile);
                profile.Close();
            }
            (_profileShow, _creditBusy, _creditAgain, _tailnet) = (null, false, false, tailnetBefore);
            Environment.SetEnvironmentVariable(ImageKeyEnv, keyBefore);
            await Settle();
        }
        if (chat is not null)
        {
            // The title bar's Strata pill: its start popover (Vision, Projection, Context), then running with its details. Nothing
            // runs Strata: --screenshots' Strata.Runner answers nothing (App.xaml.cs) and the states are set here.
            OpenChatConversation(chat.Id);
            ShowView(chat: true);
            await Settle();
            foreach (var (state, name) in new[] { ("off", "strata-pill"), ("running", "strata-running") })
            {
                (_strataState, _strataSince, _strataContextSize) = (state, DateTime.Now.AddMinutes(-12), state == "running" ? 262144 : 0);
                RefreshStrata();
                _strataTps = state == "running" ? 46 : 0;
                RefreshStrata();
                OpenStrataPopover();
                await Settle();
                var card = (FrameworkElement)_strataPopover!.Child;
                var at = StrataPill.TranslatePoint(new Point(0, StrataPill.ActualHeight + _strataPopover.VerticalOffset), this);
                at.X = Math.Min(at.X, ActualWidth - card.ActualWidth - 8); // kept on screen, as the popup keeps itself
                Save(name, Crop(Shot(card, at), new Rect(Math.Max(0, at.X - 300), 0, 960, at.Y + Math.Max(card.ActualHeight, 200) + 60)));
                _strataPopover.IsOpen = false;
            }
            (_strataState, _strataTps) = ("off", 0);
            RefreshStrata();
            // The Basalt pill's start popover on the sample packs.
            OpenBasaltPopover();
            await Settle();
            var basaltCard = (FrameworkElement)_basaltPopover!.Child;
            var basaltAt = BasaltPill.TranslatePoint(new Point(0, BasaltPill.ActualHeight + _basaltPopover.VerticalOffset), this);
            basaltAt.X = Math.Min(basaltAt.X, ActualWidth - basaltCard.ActualWidth - 8);
            Save("basalt-pill", Crop(Shot(basaltCard, basaltAt), new Rect(Math.Max(0, basaltAt.X - 300), 0, 960, basaltAt.Y + Math.Max(basaltCard.ActualHeight, 200) + 60)));
            _basaltPopover.IsOpen = false;
            // The message box's picker in each workflow (its role columns), on the message box: opened once, then each workflow's
            // segment clicked, which keeps it open.
            var flowBefore = _settings.WorkflowMode;
            if (_settings.WorkflowMode != "tandem")
                SetWorkflow("tandem");
            await Settle();
            ChatTarget_Click(ChatTargetChip, new RoutedEventArgs());
            foreach (var flow in new[] { "tandem", "solo", "dual", "tri" })
            {
                if (ChatTargetChip.ContextMenu is not { } picker)
                    break;
                if (flow != "tandem" && SmokeFind<System.Windows.Controls.Primitives.ToggleButton>(picker, t => ("workflow:" + flow).Equals(t.Tag)) is { } seg)
                    seg.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await Settle();
                if (!picker.IsOpen)
                {
                    Console.Error.WriteLine($"screenshots: the picker closed on the {flow} segment");
                    break;
                }
                var boxAt = ChatComposer.TranslatePoint(new Point(), this); // the picker sits on the message box, as wide as it
                var pickerAt = new Point(boxAt.X, Math.Max(0, boxAt.Y - picker.ActualHeight));
                Save(flow == "tandem" ? "tandem-picker" : $"picker-{flow}", Crop(Shot(picker, pickerAt), new Rect(Math.Max(0, pickerAt.X - 40), Math.Max(0, pickerAt.Y - 20), picker.ActualWidth + 80, picker.ActualHeight + ChatComposer.ActualHeight + 60)));
            }
            if (ChatTargetChip.ContextMenu is { } open)
                open.IsOpen = false;
            if (_settings.WorkflowMode != flowBefore)
                SetWorkflow(flowBefore);
            // A popup over the window: the app behind it blurred and dimmed (MainWindow.Dim.cs).
            var confirm = BuildAskDialog("Delete chat", "Delete \"Regex for ISO dates\"? This can't be undone.", "Delete", null).Dialog;
            confirm.ShowActivated = false;
            confirm.Show();
            await Settle();
            SnapDialog("dialog-dim", confirm);
            confirm.Close();
            await Settle();
        }
        // The model's to-do list over the message box, whole and folded to the current item.
        if (entries.FirstOrDefault(e => e.Kind == "chat" && _store.Get(e.Id)?.Todo is { Count: > 0 }) is { } todo)
        {
            OpenChatConversation(todo.Id);
            ShowView(chat: true);
            await Settle();
            Snap("todo-card");
            _settings.TodoCollapsed = true; // memory only
            RefreshTodoCards();
            await Settle();
            Snap("todo-card-collapsed");
            _settings.TodoCollapsed = false;
            RefreshTodoCards();
        }
        if (code is not null)
        {
            ShowView();
            OpenCodeConversation(code.Id);
            await Settle();
            Snap("code");
            Save("code-header", Crop(Shot(), Bounds((FrameworkElement)CodeStartButton.Parent, 16, 14)));
            await RunPictureAsync(Settle);
            Snap("project");
            OpenWorkerTab(CardFor("planner"));
            await Settle();
            Snap("workers");
            // The Partner's page: Start with Basalt on, with its pack.
            OpenWorkerTab(CardFor(Tandem.Partner));
            await Settle();
            Snap("start-with");
            // and scrolled to its BASALT SETTINGS section; then the same page with Start with Strata (a sample model list: nothing runs Strata)
            async Task SnapSection(string tag, string name)
            {
                if (SmokeFind<StackPanel>(this, p => tag.Equals(p.Tag)) is { } section)
                {
                    section.BringIntoView();
                    await Settle();
                    Snap(name);
                }
            }
            await SnapSection("BasaltSettings", "start-with-basalt");
            var (startBefore, modelsBefore) = (_settings.StartWith, _strataModels);
            (_strataModels, _settings.StartWith) = ([("flash-next/q4_k", "Flash Next Q4_K"), ("qwen4/iq3_xxs", "Qwen4 IQ3_XXS")],
                new() { [Tandem.Partner] = new StartWith { Kind = "strata", Preset = "", Strata = StrataChoices() } });
            OpenWorkerTab(CardFor("planner"));
            OpenWorkerTab(CardFor(Tandem.Partner));
            await Settle();
            await SnapSection("StrataSettings", "start-with-strata");
            (_strataModels, _settings.StartWith) = (modelsBefore, startBefore);
            ShowView();
            OpenBrowser("https://github.com/ggml-org/llama.cpp");
            await Task.Delay(8000); // the page loads from the network
            await SnapBrowser("browser");
            CloseBrowser();
        }
        // Search over the Code view: a seeded word, All conversations.
        OpenSearch();
        SearchBox.Text = "dashboard";
        await Settle();
        await _searchRun;
        Snap("search");
        CloseSearch();
        // The call view over the chat, speaking: the visualizer fed made-up levels (no microphone, no model, no call).
        if (chat is not null)
        {
            OpenChatConversation(chat.Id);
            ShowView(chat: true);
            ShowCallState(CallState.Speaking);
            var random = new Random(7);
            for (var i = 0; i < 40; i++)
            {
                CallVisual.Feed(Enumerable.Range(0, 16).Select(b => (float)(0.25 + 0.6 * random.NextDouble() * Math.Exp(-b / 6.0))).ToArray(), true);
                await Task.Delay(50);
            }
            Snap("voice");
            ShowCallState(CallState.Idle);
            await Settle();
            ShowView();
        }
        // The Images page on the seeded pictures (<data>\images); each model's quant list as shipped, so nothing asks Hugging Face.
        foreach (var recipe in ImageGen.Recipes)
            _imgQuantLists.TryAdd(recipe.Id, [recipe.Files[0]]);
        OpenImages();
        await Settle();
        Snap("images");
        // and the README's hero (tools/screenshots/hero-frame.html) in a smaller window, so its text reads at README size
        (Width, Height) = (1440, 900);
        await Settle();
        Snap("hero-desktop");
        (Width, Height) = (1920, 1080);
        await Settle();
        CloseImages();
        CloseVideos();
        CloseTts();
        CloseSystemMonitor();
        // Model Hub on the canned /api/models replies, the first model's detail open.
        HubHttpHandlerFactory = () => new HubFakeHandler();
        (_hubHttp, HubVramGiBOverride, HubRamGiBOverride) = (null, 16, 64);
        _hubPageCache.Clear();
        OpenModelHub();
        await _hubTask;
        await Settle();
        if (HubRows().FirstOrDefault() is { } first)
        {
            SmokeClick(first);
            await _hubDetailTask;
        }
        await Settle();
        Snap("model-hub");
        CloseModelHub();
        // Memory & Knowledge on the seeded learning folder (<data>\learning), read by memory.py and knowledge.py: Memory (one item
        // off), then scrolled to Knowledge's feeds.
        OpenMemoryKnowledge();
        for (var i = 0; i < 150 && !MemoryKnowledgeDrawn; i++)
            await Task.Delay(100);
        await Settle();
        Snap("memory");
        _knowledgePart!.BringIntoView();
        await Settle();
        Snap("knowledge");
        CloseLearning();
        OpenSkills();
        await Settle();
        Snap("skills");
        CloseSkills();
        // The Remote API page on the canned OpenRouter replies, a model chosen, two providers ticked, enough providers to scroll,
        // the table sorted by input price, Cheapest on and a max output price.
        _remoteHttp = new HttpClient(new RemoteApiFakeHandler { ExtraProviders = 6, PricedModels = true }); // max out 0.5 below hides two models and the Extras
        _settings.RemoteHelpShown = true; // memory only: no first-use popup over the picture
        OpenRemoteApi("reviewer", new LauncherLogic.RemoteRole("https://openrouter.ai/api/v1", "z-ai/glm-5.3-flash", "OPENROUTER_API_KEY", "", "relace/fp4, gmicloud/fp8", SortPrice: true, MaxOutput: "0.5"));
        await Task.WhenAll(_remoteModelsTask, _remoteProvidersTask);
        if (SmokeFind<Button>(RemoteApiView, b => b.Tag as string == "sort:3") is { } byInput)
            SmokeClick(byInput);
        await Settle();
        Snap("remote-api");
        ShowView();
        OpenSettings();
        await Settle();
        if (_settingsWindow is { } settings)
        {
            foreach (var tab in SettingsTabs.Children.OfType<RadioButton>().Where(t => t.Tag as string == "Appearance"))
                tab.IsChecked = true;
            await Settle();
            SnapDialog("settings-appearance", settings);
            settings.Close();
            await Settle();
        }
        // Text to Speech's Studio.
        OpenTts();
        await Settle();
        await Settle();
        Snap("tts");
        CloseTts();
        // System Monitoring on a made-up round (no stats are read for it): this PC and a second PC on the tailnet, with a minute's history.
        OpenSystemMonitor();
        SystemMonitor.Updated -= ShowPcStats;
        const long Gb = 1L << 30;
        List<(double, double?)> History(int seed, bool gpu)
        {
            var random = new Random(seed);
            return Enumerable.Range(0, SystemMonitor.History).Select(i => (25 + 30 * Math.Sin(i / 4.0 + seed) + 10 * random.NextDouble(), gpu ? 55 + 30 * Math.Sin(i / 5.0) + 8 * random.NextDouble() : (double?)null)).ToList();
        }
        ShowPcStats([
            new(new("Studio-PC", null, true), SystemStats.PeerStatus.Ok,
                new("Studio-PC", 38, 21 * Gb, 64 * Gb, 72, 11 * Gb, 16 * Gb, 64, "Qwen3.5-4B Q4_K_M", true, DateTime.Now), History(1, true)),
            new(new("Laptop", System.Net.IPAddress.Parse("100.64.0.2"), false), SystemStats.PeerStatus.Ok,
                new("Laptop", 12, 7 * Gb, 16 * Gb, null, null, null, null, null, false, DateTime.Now), History(2, false)),
        ]);
        await Settle();
        Snap("system-monitor");
        CloseSystemMonitor();
        // The PROJECT.md start screen: a new Code conversation in the seeded folder without one (beside the project's).
        if (code is not null && _store.Get(code.Id)?.Folder is { Length: > 0 } project
            && Path.Combine(Path.GetDirectoryName(project.TrimEnd('\\', '/'))!, "landing-page") is var landing && Directory.Exists(landing))
        {
            NewCodeConversation(landing, preset: false);
            await Settle();
            Snap("project-start");
        }
        Directory.Delete(packs, true);
    }
}
