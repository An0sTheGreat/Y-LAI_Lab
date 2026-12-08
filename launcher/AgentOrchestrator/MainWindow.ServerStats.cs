using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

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
    private const double StatsHeight = 330;
    private const int StatsRows = 8;
    private readonly ServerStats _basaltStats = new(false), _strataStats = new(true);
    private DispatcherTimer? _statsTimer;
    private bool _statsOpen;

    private void StatsToggle_Click(object sender, RoutedEventArgs e) => SetStats(!_statsOpen);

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
        var slide = new DoubleAnimation(open ? StatsHeight : 0, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 240 : 0)) { EasingFunction = Decelerate };
        slide.Completed += (_, _) =>
        {
            if (_statsOpen)
                return;
            StatsPanel.Visibility = Visibility.Collapsed;
            StatsRoom(0); // its border kept 1 px to the end
        };
        StatsPanel.BeginAnimation(HeightProperty, slide);
    }

    private void StatsPanel_SizeChanged(object sender, SizeChangedEventArgs e) => StatsRoom(e.NewSize.Height);

    private void StatsRoom(double height)
    {
        MainView.Margin = new Thickness(0, 0, 0, height);
        ToastStack.Margin = new Thickness(0, 0, 20, 16 + height);
    }

    // A column per running server (side by side when both run); a connected PC's servers run on the primary PC, so their logs are there.
    private void DrawStats()
    {
        var now = DateTime.Now;
        var connected = _settings.ShareHost.Length > 0;
        var columns = new List<StackPanel>();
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
                    columns.Add(StatsNote(name, name + " runs on the primary PC: its live stats show there."));
                continue;
            }
            stats.Poll(dir, pattern, now);
            columns.Add(StatsColumn(name, name == "Strata" ? _strataModel : _basaltModel, stats, dir, now));
        }
        if (columns.Count == 0)
            columns.Add(StatsNote("Server stats", "No server is running. Start Strata or Basalt from the sidebar to see live numbers here."));
        StatsBody.Columns = columns.Count;
        StatsBody.Children.Clear();
        columns.ForEach(c => StatsBody.Children.Add(c));
    }

    private static readonly CultureInfo StatsCulture = CultureInfo.InvariantCulture;

    // What basalt-stats.ps1 printed, line for line; speeds green from 80 tok/s, amber from 50, red below.
    private StackPanel StatsColumn(string name, string model, ServerStats s, string dir, DateTime now)
    {
        var column = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        Brush Speed(double v) => v >= 80 ? StrataGreen : v >= 50 ? StrataAmber : StrataStopBrush;
        StatsLine(column, $" {name.ToUpperInvariant()} LIVE", "Accent");
        StatsLine(column, " " + (s.LogPath.Length > 0 ? Path.GetFileName(s.LogPath) : "waiting for a log in " + dir) + "   " + now.ToString("HH:mm:ss", StatsCulture), "Muted");
        StatsLine(column, " " + (s.Strata ? (model + "  " + s.Info).Trim() : s.Info.Length > 0 ? s.Info : model), "Muted");
        if (s.Now is { } live)
            StatsLine(column, " " + live.Text, live.Tps < 0 ? "Muted" : Speed(live.Tps), 8);
        else
            StatsLine(column, " idle         last activity " + (s.Last == default ? "-" : s.Last.ToString("HH:mm:ss", StatsCulture)), "Muted", 8);
        if (s.Replies.Count > 0)
            StatsLine(column, s.Average(out var avg), Speed(avg));
        else
            StatsLine(column, " AVERAGE  no finished replies yet", "Muted");
        StatsLine(column, "   time    tokens   tok/s  drafts   dl     hit   pcie    ttft  end      prompt (cached)", "Muted", 8);
        foreach (var r in s.Replies.TakeLast(StatsRows).Reverse())
            StatsLine(column, r.Row(), Speed(r.Tps));
        StatsLine(column, " ALERTS", s.Alerts.Count > 0 ? StrataStopBrush : "Muted", 8);
        foreach (var alert in s.Alerts)
            StatsLine(column, " " + alert, StrataStopBrush);
        return column;
    }

    private StackPanel StatsNote(string title, string text)
    {
        var column = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        StatsLine(column, " " + title.ToUpperInvariant(), "Accent");
        StatsLine(column, " " + text, "Muted", 8);
        return column;
    }

    // brush: a Brush, or a theme brush's key.
    private void StatsLine(Panel column, string text, object brush, double gap = 0)
    {
        var line = new TextBlock { Text = text, FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, gap, 0, 0) };
        if (brush is string key)
            line.SetResourceReference(TextBlock.ForegroundProperty, key);
        else
            line.Foreground = (Brush)brush;
        column.Children.Add(line);
    }

    // ---- --basalt-smoke, first: the gauge lifts the panel; no server shows the note; Basalt's log (a reply appended while open)
    // and Strata's (an earlier start before its "ready:") show side by side, then Strata alone; the gauge lowers it. No real server.

    internal async Task<bool> ServerStatsSmoke()
    {
        bool Fail(string why) { Console.Error.WriteLine("server-stats-smoke: " + why); return false; }
        string Shown() => string.Join("\n", StatsBody.Children.OfType<StackPanel>().SelectMany(p => p.Children.OfType<TextBlock>()).Select(t => t.Text));
        var strataLogs = StrataLogs;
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
            if (StatsPanel.ActualHeight < StatsHeight - 1 || MainView.Margin.Bottom < StatsHeight - 1)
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
            SmokeClick(StatsToggle);
            await Task.Delay(500);
            if (StatsPanel.Visibility != Visibility.Collapsed || MainView.Margin.Bottom != 0 || _statsTimer!.IsEnabled)
                return Fail($"the panel did not close: {StatsPanel.Visibility}, {StatsPanel.ActualHeight}, {MainView.Margin.Bottom}, {_statsTimer!.IsEnabled}");
            return true;
        }
        finally
        {
            (_basaltState, _strataState, StrataLogs) = ("off", "off", strataLogs);
            if (_statsOpen)
                SetStats(false);
            try { Directory.Delete(tmp, true); }
            catch (IOException) { }
        }
    }
}
