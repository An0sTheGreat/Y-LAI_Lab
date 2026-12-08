using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AgentOrchestrator;

// Server stats (the gauge in the status bar, left of the eye): a panel that rises above the status bar with live numbers for
// the running Basalt and Strata, read from their logs as the old basalt-stats.ps1 read Basalt's: Basalt's
// <data>\logs\basalt-*.log (one per start) and Strata's %LOCALAPPDATA%\Strata\runtime\launch-<preset>.server.log (one per
// preset; each start appends after a "ready:" line). Redrawn twice a second while open; closed, nothing is read.
internal sealed class ServerStats(bool strata)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    internal sealed record Reply(string At, int Tok, double Tps, double? Acc, string Dl, string Ttft, string End, double Hit, double Pcie, string Prompt)
    {
        public string Row() => string.Format(Inv, " {0,8}  {1,7}  {2,6}  {3,6}  {4,4}  {5,6}  {6,5}  {7,6}  {8,-6}  {9}", At, Tok, Tps,
            Acc is { } a ? a.ToString(Inv) + "%" : "-", Dl, Hit.ToString(Inv) + "%", Pcie.ToString(Inv) + "%", Ttft, End, Prompt);
    }

    private static readonly Regex BasaltDone = new(@"done\s+pp=(\d+)/(\d+)c.*?tg=(\d+) ([\d.]+)t/s(?: acc=(\d+)%)?(?: dl=([\d.]+))?.*?ttft=([\d.]+)s.*?end=(\w+).*?hit=([\d.]+)%\s+pcie=([\d.]+)%"),
        BasaltLive = new(@"live \| s\d+ tg=(\d+)/\d+ ([\d.]+)t/s"),
        BasaltModel = new(@"^\[server\] (\S+\s+ctx=\d+.*)"),
        StrataDone = new(@"\[strata\] done: (\d+) tokens in \d+ s \((?:([\d.]+) tok/s|no speed)\) \((\w+)[^)]*\), expert cache ([\d.]+)% hit \(\+([\d.]+)%"),
        StrataLive = new(@"\[strata\] (?:thinking|answering|writing a tool call)\b.*?: (\d+) of .*? tokens, ([\d.]+) tok/s"),
        StrataPrompt = new(@"\[strata\] reading the prompt: ([\d,]+) of ([\d,]+) tokens"),
        StrataReady = new(@"^ready: .*?context (\d+) tokens(, images on)?"),
        Bad = new("error|stopped|RAM critical|RAM low|waits for room|ends at|out of memory", RegexOptions.IgnoreCase);

    public readonly bool Strata = strata;
    public string Info = "", LogPath = "";
    public (string Text, double Tps)? Now; // generating (or Strata reading the prompt: Tps -1) until the reply is done
    public DateTime Last;
    public readonly List<Reply> Replies = [];
    public readonly List<string> Alerts = []; // the last 4
    private string _prompt = "-"; // Strata: the prompt size of the reply at work, when it said
    private StreamReader? _reader;

    private static double D(Match m, int g) => double.Parse(m.Groups[g].Value, Inv);
    private static int I(Match m, int g) => int.Parse(m.Groups[g].Value, Inv);

    public void Feed(string line, DateTime now)
    {
        Last = now;
        var at = now.ToString("HH:mm:ss", Inv);
        Match m;
        if (Strata && (m = StrataReady.Match(line)).Success) // a new start in the same log: its numbers only
        {
            Replies.Clear();
            Alerts.Clear();
            (Now, _prompt) = (null, "-");
            Info = string.Format(Inv, "context {0:N0} tokens{1}", I(m, 1), m.Groups[2].Success ? ", images on" : "");
        }
        else if (!Strata && (m = BasaltDone.Match(line)).Success)
        {
            Replies.Add(new(at, I(m, 3), D(m, 4), m.Groups[5].Success ? D(m, 5) : null, m.Groups[6].Success ? m.Groups[6].Value : "-",
                m.Groups[7].Value + "s", m.Groups[8].Value, D(m, 9), D(m, 10), $"{m.Groups[1].Value} ({m.Groups[2].Value})"));
            Now = null;
        }
        else if (Strata && (m = StrataDone.Match(line)).Success)
        {
            Replies.Add(new(at, I(m, 1), m.Groups[2].Success ? D(m, 2) : 0, null, "-", "-", m.Groups[3].Value, D(m, 4), D(m, 5), _prompt));
            (Now, _prompt) = (null, "-");
        }
        else if ((m = (Strata ? StrataLive : BasaltLive).Match(line)).Success)
            Now = (string.Format(Inv, "GENERATING   {0,7} tokens   {1,6} tok/s", m.Groups[1].Value, m.Groups[2].Value), D(m, 2));
        else if (Strata && (m = StrataPrompt.Match(line)).Success)
            (Now, _prompt) = (($"READING      {m.Groups[1].Value} of {m.Groups[2].Value} prompt tokens", -1), m.Groups[2].Value);
        else if (!Strata && (m = BasaltModel.Match(line)).Success)
            Info = m.Groups[1].Value.Trim();
        else if (Bad.IsMatch(line))
        {
            Alerts.Add(at + "  " + line.Trim());
            if (Alerts.Count > 4)
                Alerts.RemoveAt(0);
        }
    }

    // The script's AVERAGE: the tokens over the time they took, the best speed, drafts accepted and cache hit weighted by tokens.
    public string Average(out double avg)
    {
        var tok = Replies.Sum(r => r.Tok);
        var seconds = Replies.Sum(r => r.Tok / Math.Max(r.Tps, 0.1));
        avg = seconds > 0 ? tok / seconds : 0;
        var drafts = Replies.Where(r => r.Acc is not null).ToList();
        var acc = drafts.Count == 0 ? "-" : (drafts.Sum(r => r.Acc!.Value * r.Tok) / Math.Max(drafts.Sum(r => r.Tok), 1)).ToString("N0", Inv) + "%";
        return string.Format(Inv, " AVERAGE  {0:N1} tok/s   best {1:N1}   drafts {2}   cache hit {3:N1}%   {4} replies, {5:N0} tokens",
            avg, Replies.Max(r => r.Tps), acc, Replies.Sum(r => r.Hit * r.Tok) / Math.Max(tok, 1), Replies.Count, tok);
    }

    // Follows the newest log in dir from its start; a newer one (a restart) starts over.
    public void Poll(string dir, string pattern, DateTime now)
    {
        try
        {
            var newest = Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles(pattern).MaxBy(f => f.LastWriteTimeUtc)?.FullName : null;
            if (newest is not null && newest != LogPath)
            {
                Close();
                _reader = new StreamReader(new FileStream(newest, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                LogPath = newest;
            }
            while (_reader?.ReadLine() is { } line)
                Feed(line, now);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void Close()
    {
        _reader?.Dispose();
        (_reader, LogPath, Info, Now, _prompt, Last) = (null, "", "", null, "-", default);
        Replies.Clear();
        Alerts.Clear();
    }
}

public partial class MainWindow
{
    // Where Strata writes each preset's server log; --basalt-smoke points it at its own folder.
    internal static string StrataLogs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Strata", "runtime");
    private const int StatsRows = 8;
    private readonly ServerStats _basaltStats = new(false), _strataStats = new(true);
    private DispatcherTimer? _statsTimer;
    private bool _statsOpen;

    // A console per server, in this order: the Terminal page's xterm.js in a WebView2 under the Terminal page's header strip.
    // Made when the panel opens, disposed when it has closed.
    private static readonly string[] StatsKeys = ["Strata", "Basalt", "Note"];
    private readonly Dictionary<string, StatsConsole> _statsConsoles = [];

    private sealed class StatsConsole
    {
        public readonly DockPanel Root = new();
        public readonly TextBlock Title = new(), Folder = new();
        public WebView2? Web;
        public bool Ready;
        public string Text = "", Sent = "", Plain = "";
    }

    private void StatsToggle_Click(object sender, RoutedEventArgs e) => SetStats(!_statsOpen);

    private double StatsTarget => Math.Clamp(_settings.StatsHeight, 160, Math.Max(160, ActualHeight * 0.75));

    // Rises or sinks over 240 ms as the sidebar slides (at once when Windows' animations are off); the page above makes room.
    private void SetStats(bool open)
    {
        _statsOpen = open;
        StatsToggle.ToolTip = open ? "Hide server stats" : "Show live server stats";
        if (open)
        {
            StatsPanel.Visibility = Visibility.Visible;
            DrawStats();
            _statsTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => DrawStats(), Dispatcher);
            _statsTimer.Start();
        }
        else
        {
            _statsTimer?.Stop();
            _basaltStats.Close();
            _strataStats.Close();
        }
        var slide = new DoubleAnimation(open ? StatsTarget : 0, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 240 : 0)) { EasingFunction = Decelerate };
        slide.Completed += (_, _) =>
        {
            if (_statsOpen)
                return;
            StatsPanel.Visibility = Visibility.Collapsed;
            StatsRoom(0); // its border kept 1 px to the end
            foreach (var c in _statsConsoles.Values)
                c.Web?.Dispose();
            _statsConsoles.Clear();
            StatsBody.Children.Clear();
        };
        StatsPanel.BeginAnimation(HeightProperty, slide);
    }

    private void StatsPanel_SizeChanged(object sender, SizeChangedEventArgs e) => StatsRoom(e.NewSize.Height);

    private void StatsRoom(double height)
    {
        MainView.Margin = new Thickness(0, 0, 0, height);
        ToastStack.Margin = new Thickness(0, 0, 20, 16 + height);
    }

    // The top edge: dragging up makes it taller; the height is saved when the drag ends.
    private void StatsGrip_DragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        var height = Math.Clamp(StatsPanel.ActualHeight - e.VerticalChange, 160, Math.Max(160, ActualHeight * 0.75));
        StatsPanel.BeginAnimation(HeightProperty, null);
        StatsPanel.Height = height;
        _settings.StatsHeight = height;
    }

    private void StatsGrip_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e) => _settings.Save();

    // A column per running server (side by side when both run); a connected PC's servers run on the primary PC, so their logs are there.
    private void DrawStats()
    {
        var now = DateTime.Now;
        var connected = _settings.ShareHost.Length > 0;
        var shown = new List<string>();
        foreach (var (name, running, stats, dir, pattern) in new[]
        {
            ("Strata", _strataState != "off", _strataStats, StrataLogs, "launch-*.server.log"),
            ("Basalt", _basaltState != "off", _basaltStats, LogsRoot, "basalt-*.log"),
        })
        {
            if (!running || connected)
            {
                stats.Close();
                if (running)
                    SetConsole(name, name.ToUpperInvariant() + " LIVE", "", [(name + " runs on the primary PC: its live stats show there.", "Muted")]);
                else
                    continue;
            }
            else
            {
                stats.Poll(dir, pattern, now);
                StatsColumn(name, name == "Strata" ? _strataModel : _basaltModel, stats, dir, now);
            }
            shown.Add(name);
        }
        if (shown.Count == 0)
        {
            SetConsole("Note", "SERVER STATS", "", [("No server is running. Start Strata or Basalt from the sidebar to see live numbers here.", "Muted")]);
            shown.Add("Note");
        }
        foreach (var (key, c) in _statsConsoles)
            c.Root.Visibility = shown.Contains(key) ? Visibility.Visible : Visibility.Collapsed;
        StatsBody.Columns = shown.Count;
    }

    private static readonly CultureInfo StatsCulture = CultureInfo.InvariantCulture;

    // What basalt-stats.ps1 printed, line for line; speeds green from 80 tok/s, amber from 50, red below.
    private void StatsColumn(string name, string model, ServerStats s, string dir, DateTime now)
    {
        var lines = new List<(string, object)>();
        object Speed(double v) => v >= 80 ? StrataGreen : v >= 50 ? StrataAmber : StrataStopBrush;
        lines.Add((s.Strata ? (model + "  " + s.Info).Trim() : s.Info.Length > 0 ? s.Info : model, "Muted"));
        if (s.Now is { } live)
            lines.Add((live.Text, live.Tps < 0 ? "Muted" : Speed(live.Tps)));
        else
            lines.Add(("idle         last activity " + (s.Last == default ? "-" : s.Last.ToString("HH:mm:ss", StatsCulture)), "Muted"));
        lines.Add(s.Replies.Count > 0 ? (s.Average(out var avg).TrimStart(), Speed(avg)) : ("AVERAGE  no finished replies yet", "Muted"));
        lines.Add(("", "Muted"));
        lines.Add(("  time    tokens   tok/s  drafts   dl     hit   pcie    ttft  end      prompt (cached)", "Muted"));
        foreach (var r in s.Replies.TakeLast(StatsRows).Reverse())
            lines.Add((r.Row().Substring(1), Speed(r.Tps)));
        lines.Add(("", "Muted"));
        lines.Add(("ALERTS", s.Alerts.Count > 0 ? StrataStopBrush : "Muted"));
        foreach (var alert in s.Alerts)
            lines.Add((alert, StrataStopBrush));
        var folder = (s.LogPath.Length > 0 ? Path.GetFileName(s.LogPath) : "waiting for a log in " + dir) + "   " + now.ToString("HH:mm:ss", StatsCulture);
        SetConsole(name, name.ToUpperInvariant() + " LIVE", folder, lines);
    }

    // The lines as the console shows them: each in its colour (a Brush, or a theme brush's key), not wrapped, the screen redrawn.
    private void SetConsole(string key, string title, string folder, List<(string Text, object Brush)> lines)
    {
        var c = StatsConsoleFor(key);
        c.Title.Text = title;
        c.Folder.Text = folder;
        c.Plain = string.Join("\n", lines.Select(l => l.Text));
        c.Text = "\x1b[?25l\x1b[?7l\x1b[H\x1b[2J\x1b[3J" + string.Join("\r\n", lines.Select(l =>
            ((l.Brush as SolidColorBrush ?? TryFindResource((string)l.Brush) as SolidColorBrush) is { } b ? $"\x1b[38;2;{b.Color.R};{b.Color.G};{b.Color.B}m" : "") + l.Text + "\x1b[0m"));
        WriteConsole(c);
    }

    private void WriteConsole(StatsConsole c)
    {
        if (!c.Ready || c.Text == c.Sent || c.Web?.CoreWebView2 is not { } core)
            return;
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { t = "o", d = c.Text }));
        c.Sent = c.Text;
    }

    // The Terminal page's look: its header strip (the chevron hides the panel), then the bordered card holding xterm.js.
    private StatsConsole StatsConsoleFor(string key)
    {
        if (_statsConsoles.TryGetValue(key, out var c))
            return c;
        c = _statsConsoles[key] = new StatsConsole();
        var head = new DockPanel { Margin = new Thickness(7, 8, 7, 6) };
        var close = new Button { Style = (Style)FindResource("GhostButton"), Width = 26, Height = 26, Padding = new Thickness(0), Margin = new Thickness(-6, 0, 4, 0),
            ToolTip = "Hide server stats", Content = new TextBlock { Text = "", Style = (Style)FindResource("RailGlyph"), FontSize = 12 } };
        System.Windows.Automation.AutomationProperties.SetName(close, "Hide server stats");
        close.Click += (_, _) => SetStats(false);
        DockPanel.SetDock(close, Dock.Left);
        c.Title.Style = (Style)FindResource("SectionHeader");
        c.Title.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(c.Title, Dock.Left);
        c.Folder.Margin = new Thickness(12, 0, 8, 0);
        c.Folder.FontSize = 11.5;
        c.Folder.VerticalAlignment = VerticalAlignment.Center;
        c.Folder.TextTrimming = TextTrimming.CharacterEllipsis;
        c.Folder.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        head.Children.Add(close);
        head.Children.Add(c.Title);
        head.Children.Add(c.Folder);
        DockPanel.SetDock(head, Dock.Top);
        var host = new Grid();
        var card = new Border { Margin = new Thickness(0, 0, 6, 0), BorderThickness = new Thickness(1), Padding = new Thickness(8, 6, 2, 6), Child = host };
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
        card.SetResourceReference(Border.BackgroundProperty, "Card");
        card.SetResourceReference(Border.CornerRadiusProperty, "ControlRadius");
        c.Root.Children.Add(head);
        c.Root.Children.Add(card);
        StatsBody.Children.Insert(_statsConsoles.Keys.Count(k => Array.IndexOf(StatsKeys, k) < Array.IndexOf(StatsKeys, key)), c.Root);
        StartConsole(c, host);
        return c;
    }

    private async void StartConsole(StatsConsole c, Grid host)
    {
        try
        {
            var web = c.Web = new WebView2 { CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = Path.Combine(AppSettings.DataRoot, "browser") } };
            host.Children.Add(web);
            await web.EnsureCoreWebView2Async();
            web.CoreWebView2.Settings.AreDevToolsEnabled = false;
            web.CoreWebView2.Settings.IsStatusBarEnabled = false;
            web.CoreWebView2.WebMessageReceived += (_, a) =>
            {
                if (!a.WebMessageAsJson.Contains("\"t\":\"ready\""))
                    return;
                c.Ready = true;
                c.Sent = "";
                WriteConsole(c);
            };
            web.DefaultBackgroundColor = System.Drawing.Color.Transparent;
            // Read only: no cursor, no keys, and it doesn't take the focus from the chat
            web.NavigateToString(TerminalPage(Resource("xterm.css"), Resource("xterm.js"), Resource("addon-fit.js"), TerminalTheme())
                .Replace("cursorBlink: true", "cursorBlink: false, disableStdin: true").Replace("term.focus();", ""));
        }
        catch (Exception x) when (x is WebView2RuntimeNotFoundException or InvalidOperationException or System.Runtime.InteropServices.COMException or IOException or ObjectDisposedException)
        {
            host.Children.Clear();
            var note = new TextBlock { Text = "The console could not start: " + x.Message, Margin = new Thickness(12), TextWrapping = TextWrapping.Wrap };
            note.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            host.Children.Add(note);
            c.Web = null;
        }
    }

    // After a theme change (with the terminal's).
    private void RefreshStatsTheme()
    {
        foreach (var c in _statsConsoles.Values)
            c.Web?.CoreWebView2?.PostWebMessageAsJson($$"""{"t":"theme","theme":{{TerminalTheme()}}}""");
    }

    // ---- --basalt-smoke, first: the gauge lifts the panel; no server shows the note; Basalt's log (a reply appended while open)
    // and Strata's (an earlier start before its "ready:") show side by side, then Strata alone; the gauge lowers it. No real server.

    internal async Task<bool> ServerStatsSmoke()
    {
        bool Fail(string why) { Console.Error.WriteLine("server-stats-smoke: " + why); return false; }
        string Shown() => string.Join("\n", _statsConsoles.Values.Where(c => c.Root.Visibility == Visibility.Visible).Select(c => c.Title.Text + "  " + c.Folder.Text + "\n" + c.Plain));
        var strataLogs = StrataLogs;
        var statsHeight = _settings.StatsHeight;
        var tmp = Path.Combine(Path.GetTempPath(), "server-stats-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        Directory.CreateDirectory(LogsRoot);
        StrataLogs = tmp;
        var basaltLog = Path.Combine(LogsRoot, "basalt-20260101-000000-000.log");
        try
        {
            (_basaltState, _strataState) = ("off", "off");
            SmokeClick(StatsToggle);
            await Task.Delay(500);
            if (StatsPanel.ActualHeight < StatsTarget - 1 || MainView.Margin.Bottom < StatsTarget - 1)
                return Fail($"the panel did not rise: {StatsPanel.ActualHeight}, {MainView.Margin.Bottom}");
            if (!Shown().Contains("No server is running"))
                return Fail("no empty note: " + Shown());

            File.WriteAllLines(basaltLog, [
                "[server] smoke-model  ctx=131072 kv=int8",
                "[server] s1 done  pp=5304/0c 2.1s 2493t/s  tg=2793 95.4t/s acc=65% dl=1.9  ttft=2.2s  end=stop  hit=98.6%  pcie=3.6%",
                "[server] s1 done  pp=11657/8096c 0.9s 4072t/s  tg=158 102.6t/s acc=69% dl=2.1  ttft=0.9s  end=stop  hit=97.3%  pcie=5.6%",
                "[server] live | s1 tg=1105/32768 76.9t/s | total 77t/s",
                "[server] error: out of memory"]);
            _basaltState = "running";
            await Task.Delay(800);
            var shown = Shown();
            foreach (var want in new[] { "BASALT LIVE", "smoke-model  ctx=131072", "GENERATING", "1105 tokens", "76.9 tok/s", "95.8 tok/s", "best 102.6",
                         "drafts 65%", "cache hit 98.5%", "2 replies, 2,951 tokens", "11657 (8096)", "error: out of memory" })
                if (!shown.Contains(want))
                    return Fail($"Basalt's column lacks \"{want}\": {shown}");
            // the Terminal page's console draws it
            var basalt = _statsConsoles["Basalt"];
            for (var i = 0; i < 40 && !(basalt.Ready && basalt.Sent == basalt.Text); i++)
                await Task.Delay(250);
            if (!basalt.Ready || basalt.Web is null || basalt.Sent != basalt.Text || !basalt.Text.Contains("\x1b[38;2;"))
                return Fail($"Basalt's console did not draw: ready {basalt.Ready}, web {basalt.Web is not null}");
            File.AppendAllLines(basaltLog, ["[server] s1 done  pp=100/0c 0.1s  tg=50 50.0t/s  ttft=0.1s  end=length  hit=90.0%  pcie=1.0%"]);
            await Task.Delay(800);
            if (!Shown().Contains("3 replies") || Shown().Contains("GENERATING"))
                return Fail("the reply added while open: " + Shown());

            File.WriteAllLines(Path.Combine(tmp, "launch-best-speed.server.log"), [
                "ready: http://127.0.0.1:8080/v1  (OpenAI: /v1/chat/completions, context 65536 tokens, API key required)",
                "[strata] done: 600 tokens in 12 s (51.5 tok/s) (length, cancel=False), expert cache 87.9% hit (+11.0% of the routed experts over PCIe)",
                "[strata] stopped",
                "ready: http://127.0.0.1:8080/v1  (OpenAI: /v1/chat/completions, Anthropic: /v1/messages, context 131072 tokens, images on, API key required)",
                "[strata] reading the prompt: 56,487 of 56,492 tokens, 19 s so far",
                "[strata] writing a tool call: browser: 314 of max 13108 tokens, 38.8 tok/s, 28 s",
                "[strata] done: 352 tokens in 28 s (39.9 tok/s) (stop, cancel=False), expert cache 81.5% hit (+19.8% of the routed experts over PCIe)",
                "[strata] reading the prompt: 8,192 of 20,000 tokens, 2 s so far"]);
            _strataState = "running";
            await Task.Delay(800);
            shown = Shown();
            if (StatsBody.Columns != 2 || !shown.Contains("BASALT LIVE"))
                return Fail("Strata and Basalt are not side by side: " + shown);
            foreach (var want in new[] { "STRATA LIVE", "context 131,072 tokens, images on", "READING      8,192 of 20,000 prompt tokens", "1 replies, 352 tokens",
                         "39.9", "81.5%", "19.8%", "56,492" })
                if (!shown.Contains(want))
                    return Fail($"Strata's column lacks \"{want}\": {shown}");
            if (shown.Contains("51.5") || shown.Contains("stopped"))
                return Fail("the earlier Strata start's numbers stayed: " + shown);

            _basaltState = "off";
            await Task.Delay(800);
            if (StatsBody.Columns != 1 || Shown().Contains("BASALT"))
                return Fail("Basalt stopped but its column stayed: " + Shown());
            var before = StatsPanel.ActualHeight; // dragging the top edge up 40 px
            StatsGrip.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(0, -40) { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
            await Task.Delay(100);
            if (Math.Abs(StatsPanel.ActualHeight - before - 40) > 1 || Math.Abs(_settings.StatsHeight - StatsPanel.ActualHeight) > 1 || Math.Abs(MainView.Margin.Bottom - StatsPanel.ActualHeight) > 1)
                return Fail($"the drag did not resize: {before} -> {StatsPanel.ActualHeight}, saved {_settings.StatsHeight}, room {MainView.Margin.Bottom}");
            SmokeClick(StatsToggle);
            await Task.Delay(500);
            if (StatsPanel.Visibility != Visibility.Collapsed || MainView.Margin.Bottom != 0 || _statsTimer!.IsEnabled)
                return Fail($"the panel did not close: {StatsPanel.Visibility}, {StatsPanel.ActualHeight}, {MainView.Margin.Bottom}, {_statsTimer!.IsEnabled}");
            return true;
        }
        finally
        {
            (_basaltState, _strataState, StrataLogs) = ("off", "off", strataLogs);
            _settings.StatsHeight = statsHeight;
            if (_statsOpen)
                SetStats(false);
            try { Directory.Delete(tmp, true); }
            catch (IOException) { }
        }
    }
}
