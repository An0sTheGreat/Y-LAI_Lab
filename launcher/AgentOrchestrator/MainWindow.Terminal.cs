using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AgentOrchestrator;

// The terminal: PowerShell in a Windows pseudo console (ConPty.cs), drawn by xterm.js in a WebView2, in the right column in
// place of the worker rail (as the browser and the editor are). It starts in the chat's project folder (else the user's
// folder) the first time it opens and keeps running while hidden (its WebView2 is freed after a while hidden: ArmWebIdle); New
// starts another in the folder of the chat shown now.
public partial class MainWindow
{
    private WebView2? _termWeb;
    private ConPty? _pty;
    private short _termCols = 100, _termRows = 30;
    private readonly object _termOut = new(); // guards _termRing, _termSent and _termPageReady (the reader thread writes)
    private long _termSent; // _termRing's seq up to which the page has been sent: the flush and the replay share it, so a chunk goes once
    private bool _termPageReady; // the page has posted ready (and been replayed): only then does the flush send
    private DispatcherTimer? _termFlush;

    private void Terminal_Click(object sender, RoutedEventArgs e)
    {
        if (RemoteWorkspace("terminal"))
            return;
        if (TerminalPanel.IsVisible)
            ShowWorkerRail();
        else
            OpenTerminal();
    }

    private void TerminalClose_Click(object sender, RoutedEventArgs e) => ShowWorkerRail();

    private void TerminalNew_Click(object sender, RoutedEventArgs e)
    {
        if (_termWeb?.CoreWebView2 is null)
            StopTerminal();
        else
            RestartTerminal();
    }

    // New (the panel's button, or the phone's restart): another PowerShell, the page and the phone's buffer emptied.
    private void RestartTerminal()
    {
        StopTerminal();
        lock (_termOut)
        {
            _termRing.Clear();
            _termSent = _termRing.Seq;
        }
        _termWeb?.CoreWebView2?.PostWebMessageAsJson("""{"t":"reset"}""");
        StartTerminal();
    }

    private async void OpenTerminal()
    {
        ShowColumnPage(TerminalPanel);
        if (_termWeb is not null)
        {
            _termWeb.Focus();
            return;
        }
        try
        {
            _termPageReady = false;
            var web = _termWeb = new WebView2 { CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = Path.Combine(AppSettings.DataRoot, "browser") } };
            TerminalHost.Children.Add(web);
            await web.EnsureCoreWebView2Async();
            web.CoreWebView2.Settings.AreDevToolsEnabled = false;
            web.CoreWebView2.Settings.IsStatusBarEnabled = false;
            web.CoreWebView2.WebMessageReceived += (_, a) => TerminalMessageIn(a.WebMessageAsJson);
            web.DefaultBackgroundColor = System.Drawing.Color.Transparent;
            web.NavigateToString(TerminalPage(Resource("xterm.css"), Resource("xterm.js"), Resource("addon-fit.js"), TerminalTheme()));
        }
        catch (Exception x) when (x is WebView2RuntimeNotFoundException or InvalidOperationException or System.Runtime.InteropServices.COMException or IOException)
        {
            TerminalMessage.Text = $"The terminal could not start: {x.Message}";
            TerminalMessage.Visibility = Visibility.Visible;
            _termWeb = null;
        }
    }

    private static string Resource(string name)
    {
        using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream(name)!;
        return new StreamReader(stream).ReadToEnd();
    }

    // The page: xterm.js and its fit add-on inline (no files or network), the terminal filling it. It posts keys
    // ({t:"i"}), its size ({t:"r"}) and once ready ({t:"ready"}); it takes output ({t:"o"}), a theme and a reset.
    internal static string TerminalPage(string css, string js, string fit, string theme) => $$"""
        <!doctype html><html><head><meta charset="utf-8"><style>{{css}}
        html,body{margin:0;height:100%;overflow:hidden;background:transparent}#t{height:100%}
        .xterm-viewport::-webkit-scrollbar{width:8px}.xterm-viewport::-webkit-scrollbar-thumb{background:rgba(128,128,128,.35);border-radius:4px}
        </style></head><body><div id="t"></div>
        <script>{{js}}</script><script>{{fit}}</script><script>
        const term = new Terminal({fontFamily: "'Cascadia Mono', 'JetBrains Mono', Consolas, monospace", fontSize: 13, cursorBlink: true,
          scrollback: 5000, allowTransparency: true, theme: {{theme}}});
        const fit = new FitAddon.FitAddon();
        term.loadAddon(fit);
        term.open(document.getElementById('t'));
        const post = m => chrome.webview.postMessage(m);
        // Ctrl+C copies when text is selected (else it interrupts, as in any terminal); Ctrl+V pastes
        term.attachCustomKeyEventHandler(e => {
          if (e.type === 'keydown' && e.ctrlKey && e.key === 'c' && term.hasSelection()) { navigator.clipboard.writeText(term.getSelection()); term.clearSelection(); return false; }
          if (e.type === 'keydown' && e.ctrlKey && e.key === 'v') { navigator.clipboard.readText().then(t => term.paste(t)); return false; }
          return true;
        });
        term.element.addEventListener('contextmenu', e => { e.preventDefault(); navigator.clipboard.readText().then(t => term.paste(t)); });
        term.onData(d => post({t: 'i', d}));
        term.onResize(s => post({t: 'r', cols: s.cols, rows: s.rows}));
        new ResizeObserver(() => { try { fit.fit(); } catch {} }).observe(document.body);
        chrome.webview.addEventListener('message', e => {
          const m = e.data;
          if (m.t === 'o') term.write(m.d);
          else if (m.t === 'theme') term.options.theme = m.theme;
          else if (m.t === 'reset') term.reset();
        });
        fit.fit();
        post({t: 'ready', cols: term.cols, rows: term.rows});
        term.focus();
        </script></body></html>
        """;

    // The theme's colours for xterm.js: the card as the background, the text colour, the accent for the cursor.
    private string TerminalTheme()
    {
        string Hex(string key, string fallback) => TryFindResource(key) is SolidColorBrush b ? $"#{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}" : fallback;
        var accent = Hex("Accent", "#7C8CFF");
        return JsonSerializer.Serialize(new { background = "#00000000", foreground = Hex("TextPrimary", "#E6E6E6"), cursor = accent, cursorAccent = Hex("Card", "#202020"),
            selectionBackground = accent + "55" });
    }

    // After a theme change.
    private void RefreshTerminalTheme() => _termWeb?.CoreWebView2?.PostWebMessageAsJson($$"""{"t":"theme","theme":{{TerminalTheme()}}}""");

    private void TerminalMessageIn(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var m = doc.RootElement;
            switch (m.GetProperty("t").GetString())
            {
                case "i":
                    _pty?.Write(m.GetProperty("d").GetString() ?? "");
                    break;
                case "r":
                    (_termCols, _termRows) = ((short)m.GetProperty("cols").GetInt32(), (short)m.GetProperty("rows").GetInt32());
                    _pty?.Resize(_termCols, _termRows);
                    break;
                case "ready":
                    (_termCols, _termRows) = ((short)m.GetProperty("cols").GetInt32(), (short)m.GetProperty("rows").GetInt32());
                    string replay;
                    lock (_termOut) // a new page shows what was written before it (even a PowerShell that has ended), then the flush goes on from here
                    {
                        replay = _termRing.Replay();
                        _termSent = _termRing.Seq;
                        _termPageReady = true;
                    }
                    if (replay.Length > 0)
                        _termWeb?.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { t = "o", d = replay }));
                    if (_pty is null)
                        StartTerminal();
                    else
                        _pty.Resize(_termCols, _termRows);
                    break;
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { }
    }

    // PowerShell in the chat's project folder (a usable one), else the user's folder.
    private void StartTerminal()
    {
        var project = SelectedProjectPath();
        var folder = LauncherLogic.FolderUsable(project) ? project : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        TerminalFolder.Text = folder;
        TerminalFolder.ToolTip = folder;
        try
        {
            var pty = _pty = new ConPty("powershell.exe -NoLogo", folder, _termCols, _termRows);
            pty.Output += text =>
            {
                lock (_termOut) // a late chunk from a PowerShell already replaced (New) must not land in the emptied buffer
                    if (_pty == pty)
                        TermAppend(text);
            };
            pty.Exited += () => Dispatcher.InvokeAsync(() =>
            {
                if (_pty != pty)
                    return;
                _pty = null;
                TermAppend("\r\n\x1b[90m[PowerShell ended: press New to start another]\x1b[0m\r\n");
            });
            pty.Start();
        }
        catch (Exception x) when (x is System.ComponentModel.Win32Exception or IOException)
        {
            TermAppend($"\x1b[31mPowerShell could not start: {x.Message}\x1b[0m\r\n");
        }
        // output goes to the page at most once a frame, in one message
        _termFlush ??= new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) =>
        {
            string text;
            lock (_termOut)
            {
                if (!_termPageReady || _termRing.Seq == _termSent)
                    return;
                text = _termRing.Since(_termSent, out _termSent);
            }
            _termWeb?.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { t = "o", d = text }));
        }, Dispatcher);
        _termFlush.Start();
    }

    // The ring: the output's last TermRing.Max chars (about 5000 lines), and the modes a TUI sets once (alternate screen, bracketed
    // paste, mouse) as they were where it starts, so a new page is put back in them before the ring replays.
    internal static void TermRingSelfTest()
    {
        const string Alt = "\x1b[?1049h", Exit = "\x1b[?1049l";
        var r = new TermRing();
        r.Append("a" + Alt + "b");
        r.Append(new string('x', TermRing.Max));
        if (!r.Replay().StartsWith(Alt + "x", StringComparison.Ordinal))
            throw new InvalidOperationException("Terminal: a TUI started before the ring's window must lead the replay with its alternate screen");
        r.Append(Exit);
        if (!r.Replay().StartsWith(Alt + "x", StringComparison.Ordinal) || !r.Replay().EndsWith(Exit, StringComparison.Ordinal))
            throw new InvalidOperationException("Terminal: a TUI that ends within the window starts in its alternate screen and leaves it there");
        // PowerShell's output, then vim within the window (the ring trimmed once since): the history replays on the normal screen,
        // vim's own 1049h switches, its 1049l (:q) brings the history back
        var v = new TermRing();
        v.Append(new string('p', TermRing.Max));
        v.Append("PS> vim" + Alt + "vim screen");
        if (!v.Replay().StartsWith("p", StringComparison.Ordinal) || !v.Replay().Contains("PS> vim" + Alt))
            throw new InvalidOperationException("Terminal: a 1049h within the kept output must not lead the replay");
        // mode sequences split between two chunks, longer than a few chars, then trimmed
        var s = new TermRing();
        s.Append("\x1b[?1000;1002;1003;10");
        s.Append("06h\x1b[?20");
        s.Append("04h");
        s.Append(new string('z', TermRing.Max));
        if (!s.Replay().StartsWith("\x1b[?1000h\x1b[?1002h\x1b[?1003h\x1b[?1006h\x1b[?2004hz", StringComparison.Ordinal))
            throw new InvalidOperationException("Terminal: split and combined mode sequences must be tracked");
        // a trim that would split a mode sequence goes past its end
        var c = new TermRing();
        var cut = TermRing.Max + 100 - TermRing.Max * 3 / 4;
        c.Append(new string('a', cut - 3) + Alt + new string('b', TermRing.Max + 100 - cut - 5));
        if (!c.Replay().StartsWith(Alt + "b", StringComparison.Ordinal))
            throw new InvalidOperationException("Terminal: a trim must not split a mode sequence");
        // the phone's first read: the newest chars, led by the modes where they start
        var t = new TermRing();
        t.Append("xw" + Alt + new string('y', 1000));
        if (t.Tail(500, out var tailSeq) != Alt + new string('y', 500) || tailSeq != t.Seq || t.Tail(5000, out _) != t.Replay())
            throw new InvalidOperationException("Terminal: the tail must start in the modes set where it starts");
        if (!t.Tail(1009, out _).StartsWith("w" + Alt, StringComparison.Ordinal))
            throw new InvalidOperationException("Terminal: a 1049h within the tail must not lead it");
        r.Append(new string('z', 2 * TermRing.Max) + "END");
        var all = r.Replay();
        if (!all.EndsWith("END", StringComparison.Ordinal) || all.Length > TermRing.Max + 64 || all.Contains('a'))
            throw new InvalidOperationException("Terminal: the ring must keep the newest output and stay bounded");
        var tail = r.Since(r.Seq - 3, out var seq);
        if (tail != "END" || seq != r.Seq || r.Since(seq + 5, out _).Length == 0)
            throw new InvalidOperationException("Terminal: Since must give what followed, the whole ring when out of range");
    }

    // Ends the PowerShell (the app closing, or New).
    private void StopTerminal()
    {
        var pty = _pty;
        _pty = null;
        pty?.Dispose();
    }

    // --self-test: a program in the pseudo console runs in the given folder and its output comes back.
    internal static void TerminalSelfTest()
    {
        TermRingSelfTest();
        var folder = Path.GetTempPath();
        var got = new StringBuilder();
        using var done = new ManualResetEventSlim();
        using (var pty = new ConPty("cmd.exe /c cd & echo terminal-ok", folder, 120, 30))
        {
            pty.Output += text => { lock (got) got.Append(text); if (got.ToString().Contains("terminal-ok")) done.Set(); };
            pty.Start();
            done.Wait(TimeSpan.FromSeconds(10));
        }
        string text;
        lock (got) text = got.ToString();
        if (!text.Contains("terminal-ok") || !text.Contains(folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Terminal: a pseudo console's output did not come back: '{text}'");
        // the editor colours its text as a reply's code block: the same pieces at the same offsets, a block comment across lines whole
        const string code = "def f():\n    /* a\n b */ return \"s\"  # note\n";
        var spans = CodeColorizer.Spans(code, "py");
        var pieces = Markdown.Highlight(code, "py");
        var expected = new List<(int, int, string)>();
        var at = 0;
        foreach (var (piece, key) in pieces)
        {
            if (key is not null && piece.Length > 0)
                expected.Add((at, at + piece.Length, key));
            at += piece.Length;
        }
        if (at != code.Length || spans.Count == 0 || !spans.SequenceEqual(expected) || spans.Any(s => code[s.Start..s.End] != pieces.First(p => p.Color == s.Key && code.IndexOf(p.Text, s.Start, StringComparison.Ordinal) == s.Start).Text))
            throw new InvalidOperationException("Editor: its colours must be the code block's pieces at their offsets");
        // a Markdown file formatted in a narrow editor wraps by word: a paragraph's first letters share a line
        var view = MarkdownView("# Endless Descent — PROJECT.md\n\nWorking title: Endless Descent, a roguelite reimagining told in plain words.");
        var host = new System.Windows.Controls.ContentControl { Content = view };
        host.Measure(new Size(270, 600));
        host.Arrange(new Rect(0, 0, 270, 600));
        host.UpdateLayout();
        var body = (System.Windows.Documents.Paragraph)view.Document.Blocks.LastBlock;
        var first = body.ContentStart.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Forward);
        var (a, b) = (first.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward), first.GetPositionAtOffset(6)!.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward));
        if (a.IsEmpty || b.IsEmpty || Math.Abs(a.Top - b.Top) > 1 || b.Left - a.Left < 20)
            throw new InvalidOperationException($"Editor: a formatted Markdown file must wrap by word at 270 px (letters 1 and 7 at {a} and {b})");
        // wide, its text is a centred column of at most PageWidth, as Notepad++'s sheet
        host.Measure(new Size(2000, 600));
        host.Arrange(new Rect(0, 0, 2000, 600));
        host.UpdateLayout();
        var left = body.ContentStart.GetInsertionPosition(System.Windows.Documents.LogicalDirection.Forward).GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward).Left;
        if (Math.Abs(left - (2000 - PageWidth) / 2) > 4)
            throw new InvalidOperationException($"Editor: a formatted Markdown file must be centred in a wide panel (text starts at {left})");
        var page = TerminalPage("CSS", "JS", "FIT", """{"background":"#000"}""");
        if (!page.Contains("<style>CSS") || !page.Contains("<script>JS</script><script>FIT</script>") || !page.Contains("""theme: {"background":"#000"}"""))
            throw new InvalidOperationException("Terminal: the page must carry xterm.js, its fit add-on and the theme inline");
    }
}

// Terminal output kept for a page that opens later and for the phone: the last Max chars, the total ever written (Seq), and which of
// the modes a TUI sets once (alternate screen, bracketed paste, mouse) were set where the ring starts. The caller locks.
internal sealed class TermRing
{
    internal const int Max = 1024 * 1024; // about 5000 lines of typical output, the scrollback xterm kept
    private static readonly Regex ModeSeq = new(@"\x1b\[\?([0-9;]+)([hl])", RegexOptions.Compiled);
    private static readonly HashSet<int> Tracked = [1000, 1002, 1003, 1006, 1049, 2004];
    private readonly StringBuilder _buf = new();
    private readonly SortedDictionary<int, bool> _head = []; // the modes where the ring starts: changed only by text trimmed off its front
    internal long Seq { get; private set; } // chars ever written: the end of the ring

    // Modes are read from the ring's own text as it is trimmed, so a sequence split between two chunks is whole by then.
    internal void Append(string text)
    {
        _buf.Append(text);
        Seq += text.Length;
        if (_buf.Length <= Max)
            return;
        var cut = Whole(_buf.Length - Max * 3 / 4); // down to three quarters, so a full buffer is not moved on every chunk
        Apply(_head, _buf.ToString(0, cut)); // ponytail: a cut can still split another escape sequence or a surrogate pair; xterm.js skips it
        _buf.Remove(0, cut);
    }

    internal void Clear()
    {
        _buf.Clear();
        _head.Clear();
    }

    // The modes set where the ring starts, then the ring: a page that did not see the sequences before it is put back in those
    // modes; the ones the ring itself sets (a vim started within it) take effect in their place, as they did.
    internal string Replay() => Prefix(_head) + _buf;

    // The newest `chars` of the ring (all of it when shorter), led by the modes set where they start, and the seq they end at.
    internal string Tail(int chars, out long seq)
    {
        seq = Seq;
        if (_buf.Length <= chars)
            return Replay();
        var from = Whole(_buf.Length - chars);
        var modes = new SortedDictionary<int, bool>(_head);
        Apply(modes, _buf.ToString(0, from));
        return Prefix(modes) + _buf.ToString(from, _buf.Length - from);
    }

    // `at`, moved past the end of a mode sequence (of up to 64 chars) that straddles it, so a cut never splits one.
    private int Whole(int at)
    {
        var from = Math.Max(at - 64, 0);
        var esc = _buf.ToString(from, at - from).LastIndexOf('\x1b');
        if (esc < 0)
            return at;
        var m = ModeSeq.Match(_buf.ToString(from + esc, Math.Min(128, _buf.Length - from - esc)));
        return m.Success && m.Index == 0 && from + esc + m.Length > at ? from + esc + m.Length : at;
    }

    private static void Apply(SortedDictionary<int, bool> modes, string text)
    {
        foreach (Match m in ModeSeq.Matches(text))
            foreach (var p in m.Groups[1].Value.Split(';'))
                if (int.TryParse(p, out var mode) && Tracked.Contains(mode))
                    modes[mode] = m.Groups[2].Value == "h";
    }

    private static string Prefix(SortedDictionary<int, bool> modes) => string.Concat(modes.Where(m => m.Value).Select(m => $"\x1b[?{m.Key}h"));

    // What followed `since` (the whole ring when it is older than the ring, missing (-1) or ahead), and the seq it ends at.
    internal string Since(long since, out long seq)
    {
        seq = Seq;
        var start = seq - _buf.Length;
        var from = since >= start && since <= seq ? since : start;
        return _buf.ToString((int)(from - start), (int)(seq - from));
    }
}
