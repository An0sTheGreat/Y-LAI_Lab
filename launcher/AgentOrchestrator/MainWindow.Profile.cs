using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AgentOrchestrator;

// The sidebar's profile: picture, name and lifetime usage (UsageStats), counted from every model call's usage event.
public partial class MainWindow
{
    private readonly UsageStats _stats = UsageStats.Load();
    private readonly Stopwatch _statsTask = new(); // the chat turn or project run in progress, for Longest task
    private bool _profileOpen; // the Profile window shows
    private DialogShell? _profileWindow;
    private Action<DialogShell>? _profileShow; // --ui-smoke: shows it without blocking (ShowDialog otherwise)
    private TextBox? _profileName; // its name box
    private DispatcherTimer? _creditTimer;

    private string ProfileName => _settings.ProfileName.Trim() is { Length: > 0 } n ? n : Environment.UserName;

    // A model call's prompt + generated tokens.
    private void RecordUsage(long tokens)
    {
        _stats.Add(tokens, DateTime.Now);
        _stats.Save();
        RefreshProfile();
        RefreshCredit(); // the call may have spent OpenRouter credit (nothing while the page is closed)
    }

    // busy: a chat turn or project run starts; otherwise one ends and its time may be the new longest.
    private void TimeTask(bool busy)
    {
        if (busy)
            _statsTask.Restart();
        else if (_statsTask.IsRunning)
        {
            _statsTask.Stop();
            _stats.AddTask(_statsTask.Elapsed);
            _stats.Save();
        }
    }

    private void RefreshProfile()
    {
        var all = _stats.Combined(); // every connected PC's
        ProfileNameText.Text = ProfileName;
        ProfileTokensText.Text = $"{UsageStats.Short(all.Lifetime)} lifetime tokens";
        ProfileAvatar.Content = Avatar(30);
        RailAvatar.Content = Avatar(26);
        StatsSummary.Text = $"{UsageStats.Short(all.Lifetime)} tokens · longest task {UsageStats.Duration(all.LongestTaskSeconds)}";
    }

    // The picture in a circle, or the name's initial on the accent colour.
    private FrameworkElement Avatar(double size)
    {
        var circle = new Ellipse { Width = size, Height = size };
        if (LoadPicture() is { } picture)
        {
            circle.Fill = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
            return circle;
        }
        circle.SetResourceReference(Shape.FillProperty, "Accent");
        var initial = new TextBlock { Text = ProfileName[..1].ToUpperInvariant(), FontSize = size * 0.45, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        return new Grid { Width = size, Height = size, Children = { circle, initial } };
    }

    private BitmapImage? _picture;
    private string? _pictureFrom;

    private BitmapImage? LoadPicture()
    {
        var path = _settings.ProfilePicture;
        if (path == _pictureFrom)
            return _picture;
        _pictureFrom = path;
        _picture = null;
        if (path.Length == 0 || !File.Exists(path))
            return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad; // read now: the file is not kept open
            image.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            image.DecodePixelWidth = 160;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            _picture = image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { }
        return _picture;
    }

    private async void Profile_Click(object sender, RoutedEventArgs e)
    {
        if (!NoTailnet)
            _tailnet = await Tailscale.StatusAsync(); // the page's Tailscale part as it is now (well under a second)
        SyncStatsListener();
        OpenProfile();
    }

    // The Profile window (as Settings: a large pop-up over the app), built afresh on each open so its stats are current; the credit
    // refreshes every 30 s while it shows.
    private void OpenProfile()
    {
        if (_profileWindow is { } open)
        {
            open.Activate();
            return;
        }
        var host = new Border { Margin = new Thickness(0, -16, 0, 0) }; // the title nearer the top, as the web app's
        var window = _profileWindow = new DialogShell(this, null, host, large: true) { Tag = host };
        (window.MaxHeight, window.SizeToContent) = (window.Height, SizeToContent.Height); // as tall as the page, scrolling only past the large size
        BuildProfilePage();
        _profileOpen = true;
        if (_creditTimer is null)
        {
            _creditTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _creditTimer.Tick += (_, _) => RefreshCredit();
        }
        _creditTimer.Start();
        RefreshCredit();
        window.Closed += (_, _) =>
        {
            SaveProfileName();
            _profileName = null; // a name synced later is not overwritten by this box's
            _profileOpen = false;
            _profileWindow = null;
            _creditTimer?.Stop();
        };
        if (_profileShow is { } show)
            show(window);
        else
            window.ShowDialog();
    }

    // Another page or view opening: the window goes (its Closed saves the name).
    private void CloseProfile() => _profileWindow?.Close();

    private void BuildProfilePage()
    {
        SaveProfileName(); // built again while open: the old box's edit first
        TextBlock Text(string text, string brush = "TextPrimary", double size = 12, FontWeight? weight = null)
        {
            var t = new TextBlock { Text = text, FontSize = size, FontWeight = weight ?? FontWeights.Normal, TextAlignment = TextAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return t;
        }
        TextBlock Header(string name) => new() { Text = name.ToUpperInvariant(), Style = (Style)FindResource("SectionHeader"), Margin = new Thickness(0, 0, 0, 12) };
        // A hairline across the window between its sections.
        Border Line()
        {
            var line = new Border { Height = 1, Margin = new Thickness(0, 16, 0, 12) };
            line.SetResourceReference(Border.BackgroundProperty, "Border");
            return line;
        }
        // As the web app's Profile (web/styles.css #profwin): the title, one centred row of picture, name and credit, then Usage, the
        // year of activity and the PCs, each under a hairline; it fits without scrolling in a 900 x 700 window.
        var body = new StackPanel { Margin = new Thickness(16, 0, 16, 0) };
        var title = new TextBlock { Text = "Profile", FontFamily = (FontFamily)FindResource("DisplayFont"), FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        body.Children.Add(title);

        var who = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var avatar = Avatar(76);
        avatar.VerticalAlignment = VerticalAlignment.Center;
        who.Children.Add(avatar);
        var nameColumn = new StackPanel { Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _profileName = new TextBox { Text = ProfileName, FontSize = 16, FontWeight = FontWeights.SemiBold, Width = 240, HorizontalContentAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(12, 8, 12, 8), ToolTip = "Your name (empty: the Windows user name)" };
        AutomationProperties.SetName(_profileName, "Profile name");
        _profileName.LostFocus += (_, _) => SaveProfileName();
        _profileName.KeyDown += (_, k) => { if (k.Key == Key.Enter) SaveProfileName(); };
        nameColumn.Children.Add(_profileName);
        var pictureRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        Button Link(string label, Action click)
        {
            var b = new Button { Content = label, Padding = new Thickness(8, 3, 8, 3), FontSize = 12, Margin = new Thickness(2, 0, 2, 0) };
            b.SetResourceReference(StyleProperty, "GhostButton");
            b.Click += (_, _) => { click(); BuildProfilePage(); };
            return b;
        }
        pictureRow.Children.Add(Link("Change picture…", ChoosePicture));
        if (_settings.ProfilePicture.Length > 0)
            pictureRow.Children.Add(Link("Remove", () => SetPicture(null)));
        nameColumn.Children.Add(pictureRow);
        who.Children.Add(nameColumn);

        // The OpenRouter credit card: a green dot, "OpenRouter credit" and the amount; hidden without a key.
        var dot = new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(Color.FromRgb(0x3D, 0xDC, 0x84)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        var creditLabel = Text("OpenRouter\ncredit", "Muted", 13);
        (creditLabel.TextAlignment, creditLabel.VerticalAlignment, creditLabel.Margin) = (TextAlignment.Left, VerticalAlignment.Center, new Thickness(0, 0, 14, 0));
        _creditAmount = Text(RemoteCatalog.CreditAmount(_credit), size: 28, weight: FontWeights.SemiBold);
        _creditAmount.VerticalAlignment = VerticalAlignment.Center;
        _creditCard = new Border { Margin = new Thickness(36, 0, 0, 0), Padding = new Thickness(20, 12, 20, 12), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center, Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, creditLabel, _creditAmount } } };
        _creditCard.SetResourceReference(Border.BackgroundProperty, "AppBackground");
        _creditCard.SetResourceReference(Border.BorderBrushProperty, "Border");
        if (OpenRouterKey is null)
            _creditCard.Visibility = Visibility.Collapsed;
        who.Children.Add(_creditCard);
        body.Children.Add(who);

        body.Children.Add(Line());
        body.Children.Add(Header("Usage"));
        var stats = _stats.Combined(); // every connected PC's
        var tiles = new UniformGrid { Columns = 6 };
        foreach (var (value, label) in new[]
        {
            (UsageStats.Short(stats.Lifetime), "Lifetime tokens"), (UsageStats.Short(stats.Peak), "Peak tokens"),
            (UsageStats.Duration(stats.LongestTaskSeconds), "Longest task"), (Days(stats.LongestStreak), "Longest streak"),
            (Days(stats.CurrentStreak(DateTime.Today)), "Current streak"), (stats.ActiveDayCount.ToString(), "Active days"),
        })
        {
            var big = Text(value, size: 24, weight: FontWeights.SemiBold);
            big.FontFamily = (FontFamily)FindResource("DisplayFont");
            tiles.Children.Add(new StackPanel { Margin = new Thickness(4, 0, 4, 4), Children = { big, Text(label, "Muted", 12) } });
        }
        body.SizeChanged += (_, s) => tiles.Columns = s.NewSize.Width < 640 ? 3 : 6; // 3x2 when narrow
        body.Children.Add(tiles);

        body.Children.Add(Line());
        var pcs = _stats.Others.Count + 1;
        var activity = Header($"Token activity · last 52 weeks · {pcs} PC{(pcs == 1 ? "" : "s")}");
        activity.HorizontalAlignment = HorizontalAlignment.Center;
        body.Children.Add(activity);
        body.Children.Add(new Viewbox { Child = Heatmap(stats, 52), StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Center });
        var legend = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        legend.Children.Add(Text("Less ", "Muted", 11.5));
        for (var level = 0; level <= 4; level++)
            legend.Children.Add(HeatCell(level, future: false));
        legend.Children.Add(Text(" More", "Muted", 11.5));
        body.Children.Add(legend);

        body.Children.Add(Line());
        body.Children.Add(Header("PCs"));
        body.Children.Add(TailnetSection(() => { }));

        if (_profileWindow?.Tag is Border host)
            host.Child = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Tag = "ProfilePage" };
    }

    // The window's name box as the profile name: on Enter, on leaving the box and on closing the window.
    private void SaveProfileName()
    {
        if (_profileName is { } box && box.Text.Trim() != ProfileName)
            SetProfileName(box.Text);
    }

    // The profile name (blank: the Windows user name), from the window's box or POST /api/profile.
    private void SetProfileName(string name)
    {
        _settings.ProfileName = name.Trim();
        _settings.ProfileChanged = DateTime.UtcNow;
        _settings.Save();
        RefreshProfile();
        RecordProfile(); // MainWindow.SyncApply.cs
    }

    private Border? _creditCard; // the Profile page's OpenRouter credit card
    private TextBlock? _creditAmount; // and its amount
    private decimal? _credit; // the last figure, kept through failures
    private bool _creditBusy, _creditAgain, _creditViaKey;
    internal Func<string, Task<decimal?>>? _webCredit; // GET /api/profile's credit lookup; --webapp-smoke stubs it, never OpenRouter (null: FetchCreditAsync)

    private static string? OpenRouterKey => Environment.GetEnvironmentVariable(ImageKeyEnv) is { Length: > 0 } key ? key : null;

    // The OpenRouter credit under the name, only while the page is open: on opening, every 30 s, and after each model call or OpenRouter
    // picture. One request at a time (one asked for meanwhile runs after it); a failure keeps the last figure, dimmed, the reason its tooltip.
    // /credits gives the account's credit but takes only a management key; on its 403 the session uses /key, the key's own limit left.
    private async void RefreshCredit()
    {
        if (!_profileOpen || OpenRouterKey is not { } key)
            return;
        if (_creditBusy)
        {
            _creditAgain = true;
            return;
        }
        _creditBusy = true;
        string? problem = null;
        try
        {
            var got = await FetchCreditAsync(key);
            if (got is null)
                problem = _creditViaKey ? "This key has no credit limit, and OpenRouter shows the account's credit only to a management key."
                    : "OpenRouter's reply had no credit figure.";
            _credit = got ?? _credit;
        }
        catch (Exception e) // async void: nothing may escape; the reason goes in the tooltip, never a toast
        {
            problem = e.Message;
        }
        finally { _creditBusy = false; }
        if (_creditCard is { } card && _creditAmount is { } amount)
        {
            amount.Text = RemoteCatalog.CreditAmount(_credit);
            card.Opacity = problem is null ? 1 : 0.55;
            card.ToolTip = problem is null ? null : "Couldn't update: " + problem;
        }
        if (_creditAgain)
        {
            _creditAgain = false;
            RefreshCredit();
        }
    }

    // The account's credit (/credits); on its 403, the key's own limit left (/key) from then on. null: the reply had no figure.
    private async Task<decimal?> FetchCreditAsync(string key)
    {
        if (!_creditViaKey)
            try { return await RemoteCatalog.FetchCreditAsync(_remoteHttp, "credits", key, CancellationToken.None); }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Forbidden) { _creditViaKey = true; }
        return await RemoteCatalog.FetchCreditAsync(_remoteHttp, "key", key, CancellationToken.None);
    }

    private static string Days(int n) => n == 1 ? "1 day" : $"{n} days";

    // One square per day, a column per week (oldest left), on a darker well: a day with use is shaded in four steps by its share of
    // the busiest day shown (as the web app's heatLevels); one without is a grey cell, and the rest of this week (still to come) a fainter one.
    private static FrameworkElement Heatmap(UsageStats stats, int weeks)
    {
        var grid = new UniformGrid { Rows = 7, Columns = weeks, HorizontalAlignment = HorizontalAlignment.Center };
        var today = DateTime.Today;
        var days = HeatmapDays(weeks);
        var max = Math.Max(1, days.Max(d => stats.Daily.GetValueOrDefault(UsageStats.Key(d))));
        for (var row = 0; row < 7; row++)
            for (var col = 0; col < weeks; col++)
            {
                var day = days[col * 7 + row];
                var tokens = stats.Daily.GetValueOrDefault(UsageStats.Key(day));
                var cell = HeatCell(tokens > 0 ? (int)Math.Min(4, Math.Ceiling(4.0 * tokens / max)) : 0, day > today);
                cell.ToolTip = day > today ? null : $"{day:ddd d MMM yyyy}: {tokens:N0} tokens";
                grid.Children.Add(cell);
            }
        var well = new Border { Child = grid, Padding = new Thickness(12), BorderThickness = new Thickness(1), Tag = "Heatmap" };
        well.SetResourceReference(Border.BackgroundProperty, "AppBackground");
        well.SetResourceReference(Border.BorderBrushProperty, "Border");
        well.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        return well;
    }

    // A heatmap square: level 0 a grey day without use (fainter still to come), 1-4 the accent ever stronger (the legend's too).
    private static Border HeatCell(int level, bool future)
    {
        var cell = new Border { Width = 10, Height = 10, Margin = new Thickness(1.5), CornerRadius = new CornerRadius(2) };
        cell.SetResourceReference(Border.BackgroundProperty, level > 0 ? "Accent" : "Muted");
        cell.Opacity = level > 0 ? new[] { 0.35, 0.55, 0.78, 1 }[level - 1] : future ? 0.06 : 0.18;
        return cell;
    }

    // The heatmap's days, a column of 7 per week from a Sunday, the last column this week's (GET /api/profile sends them too).
    private static List<DateTime> HeatmapDays(int weeks)
    {
        var today = DateTime.Today;
        var start = today.AddDays(-(int)today.DayOfWeek - 7 * (weeks - 1)); // a Sunday
        return Enumerable.Range(0, weeks * 7).Select(i => start.AddDays(i)).ToList();
    }

    private void ChoosePicture()
    {
        var dialog = new OpenFileDialog { Title = "Choose a profile picture", Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All files|*.*" };
        if (dialog.ShowDialog(this) == true)
            SetPicture(dialog.FileName);
    }

    // Copies the picture into the data folder, so moving or deleting the original keeps it; null removes it.
    // `quiet`: no desktop toasts (the web route answers the caller itself).
    private void SetPicture(string? source, bool quiet = false)
    {
        try
        {
            foreach (var old in Directory.Exists(AppSettings.DataRoot) ? Directory.GetFiles(AppSettings.DataRoot, "avatar.*") : Array.Empty<string>())
                File.Delete(old);
            var path = "";
            if (source is not null)
            {
                path = System.IO.Path.Combine(AppSettings.DataRoot, "avatar" + System.IO.Path.GetExtension(source).ToLowerInvariant());
                Directory.CreateDirectory(AppSettings.DataRoot);
                File.Copy(source, path, overwrite: true);
            }
            _settings.ProfilePicture = path;
            _settings.ProfileChanged = DateTime.UtcNow;
            _settings.Save();
            _pictureFrom = null; // reload even when the path is the same
            if (path.Length > 0 && LoadPicture() is null)
            {
                if (!quiet)
                    Toast("That file isn't a picture this app can show", "#FF667A");
                SetPicture(null, quiet);
                return;
            }
            RefreshProfile();
            RecordProfile();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (!quiet)
                Toast($"Couldn't save the picture: {e.Message}", "#FF667A");
        }
    }

    // The profile as the other PCs get it (ImageShare.ProfilePath): the picture as the sidebar shows it (160 px wide), as PNG.
    private ImageShare.Profile OwnProfile()
    {
        var png = "";
        if (LoadPicture() is { } picture)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(picture));
            using var bytes = new MemoryStream();
            encoder.Save(bytes);
            png = Convert.ToBase64String(bytes.ToArray());
        }
        return new(_settings.ProfileName, png, ProfileStamp);
    }

    // When the profile last changed; one set before the PCs synced it (no time saved) still counts as newer than an untouched one.
    private DateTime ProfileStamp => _settings.ProfileChanged > DateTime.MinValue ? _settings.ProfileChanged
        : _settings.ProfileName.Trim().Length > 0 || _settings.ProfilePicture.Length > 0 ? DateTime.MinValue.AddTicks(1) : DateTime.MinValue;

    // Another PC's newer profile in place of this one's, keeping its time so the two agree from then on. picture false: the name
    // only (the other PC's picture was too big to travel), this PC's picture kept.
    private void TakeProfile(ImageShare.Profile profile, bool picture = true)
    {
        try
        {
            var path = _settings.ProfilePicture;
            if (picture)
            {
                foreach (var old in Directory.Exists(AppSettings.DataRoot) ? Directory.GetFiles(AppSettings.DataRoot, "avatar.*") : Array.Empty<string>())
                    File.Delete(old);
                path = "";
                if (profile.Png.Length > 0)
                {
                    path = System.IO.Path.Combine(AppSettings.DataRoot, "avatar.png");
                    Directory.CreateDirectory(AppSettings.DataRoot);
                    File.WriteAllBytes(path, Convert.FromBase64String(profile.Png));
                }
            }
            (_settings.ProfileName, _settings.ProfilePicture, _settings.ProfileChanged) = (profile.Name.Trim(), path, profile.Changed);
            _settings.Save();
            _pictureFrom = null;
            RefreshProfile();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            Log($"Profile: couldn't take the other PC's profile: {e.Message}");
        }
    }

    private void ResetStats_Click(object sender, RoutedEventArgs e)
    {
        if (SidebarAsk("Reset usage stats", "Set lifetime tokens, peak tokens, longest task and streaks back to zero? This can't be undone.", "Reset") is null)
            return;
        ResetStats();
    }

    // Lifetime tokens, peak tokens, longest task and streaks back to zero (Reset usage stats, and the phone app's).
    private void ResetStats()
    {
        _stats.Lifetime = 0;
        _stats.Daily.Clear();
        _stats.LongestTaskSeconds = 0;
        _stats.Others.Clear(); // each PC keeps its own; the other PCs' come back from their "usage" records (MainWindow.SyncApply.cs)
        if (SyncsRecords)
            StoreRecords.TakeUsage(_stats, _sync.Records, _pcName);
        _stats.Save();
        RefreshProfile();
    }
}
