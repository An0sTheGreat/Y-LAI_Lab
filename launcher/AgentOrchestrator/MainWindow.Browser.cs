using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AgentOrchestrator;

// The in-app browser: a page in the right column, in place of the worker details, opened by the globe beside the context
// ring. Links in replies open in it, and with "Follow the model" on it shows each search and page the model reads. It has
// tabs, one WebView2 (the Edge engine Windows ships) each, made as they open; their data stays in <data>\browser.
public partial class MainWindow
{
    private sealed class BrowserTab
    {
        public required WebView2 Web;
        public required ToggleButton Chip;
        public required TextBlock Title;
        public string Url = "";
        public readonly List<string> Errors = new(); // its page's script errors since it started loading
        public TaskCompletionSource<bool>? Loaded;
        // the model's mouse and keyboard (MainWindow.BrowserInput.cs): the last screenshot's size and the page's viewport then,
        // where its pointer is, whether it is acting (its right clicks show no context menu), and what the last action did
        public int ShotW, ShotH;
        public double ShotViewW, ShotViewH, MouseX, MouseY;
        public bool HasMouse, Driving, Pointer, Capturing; // Pointer: the model's pointer is on this page (until its reply ends)
        public bool Intercepting, Picker; // the phone's file picker interception is on; a picker was intercepted (MainWindow.WebTools.cs)
        public string Done = "", Dialog = ""; // Dialog: a script dialog or file picker the page opened while the model acted
        public int Downloads; // its downloads in progress: the browser is not freed meanwhile (--mem-report sets it to fake one)
    }

    private readonly List<BrowserTab> _tabs = new();
    private BrowserTab? _tab; // the shown one
    private WebView2? _web => _tab?.Web;
    private const string BrowserHome = "https://duckduckgo.com/";
    internal static TimeSpan WebIdle = TimeSpan.FromMinutes(5); // a closed browser or terminal pane frees its WebView2 after this (--mem-report shortens it)
    private System.Windows.Threading.DispatcherTimer? _webIdle;
    // While their WebView2s are freed: the tabs that had a page (address and title), which of them was shown, and which the model's
    // following opened (oldest first). They come back as the browser opens; only the shown one loads then, each other as it is first shown.
    private List<(string Url, string Title)>? _parkedTabs;
    private int _parkedShown;
    private List<int> _parkedFollow = new();
    private int _browserCalls; // the model's browser calls in flight
    private Func<string, string, MessageBoxButton, MessageBoxResult> _messageBox = MessageBox.Show; // a page's dialog on the PC; --webapp-smoke records it instead

    private void Browser_Click(object sender, RoutedEventArgs e)
    {
        if (RemoteWorkspace("browser"))
            return;
        if (BrowserPanel.IsVisible)
            CloseBrowser();
        else
            OpenBrowser(null);
    }

    private void BrowserClose_Click(object sender, RoutedEventArgs e) => CloseBrowser();

    // url null: the last page, else the home page. trusted: a file:// page the engine already checked (the model's browser tool).
    // navigate false: only open (the model's browser tool loads its page once the column has slid open).
    private void OpenBrowser(string? url, bool trusted = false, bool navigate = true)
    {
        StopColumnTween(); // a slide still running finishes first
        RestoreParkedTabs();
        if (!BrowserPanel.IsVisible)
        {
            ShowColumnPage(BrowserPanel); // from the rail the column slides open
            BrowserFollowToggle.IsChecked = _settings.BrowserFollow;
            BrowserInputToggle.IsChecked = _settings.BrowserInput;
            _settings.BrowserOpen = true;
            _settings.Save();
        }
        if (navigate && (url is not null || _web is null))
            Navigate(url ?? (_settings.BrowserUrl.Length > 0 ? _settings.BrowserUrl : BrowserHome), trusted);
    }

    // Back to the worker rail.
    private void CloseBrowser()
    {
        _settings.BrowserOpen = false;
        _settings.Save();
        ShowWorkerRail(); // hides the browser
    }

    // In the shown tab (the first one if none is open).
    private void Navigate(string text, bool trusted = false)
    {
        if ((trusted ? text : BrowserUrl(text)) is not { } url || (_tab ?? NewTab()) is not { } tab)
            return;
        tab.Errors.Clear();
        tab.Url = BrowserAddress.Text = url;
        if (tab.Web.CoreWebView2 is { } core)
            core.Navigate(url);
        else
        {
            if (tab.Loaded is not { Task.IsCompleted: false })
                tab.Loaded = new TaskCompletionSource<bool>(); // BrowserReady waits for it
            tab.Web.Source = new Uri(url); // the first page: this starts the engine
        }
    }

    // The shown tab's first page loaded (at most 20 s): the engine starts with it.
    private async Task BrowserReady()
    {
        if (_tab?.Loaded is { } loaded)
            await Task.WhenAny(loaded.Task, Task.Delay(20000));
    }

    // Tabs freed while the browser was closed come back, hosted whether or not the pane shows; only the shown one loads now, each
    // other as it is first shown. False when none were freed.
    private bool RestoreParkedTabs()
    {
        if (_parkedTabs is not { } parked || _tabs.Count > 0)
            return false;
        _parkedTabs = null;
        var made = new List<BrowserTab>();
        foreach (var (address, title) in parked)
        {
            if (NewTab() is not { } tab)
                break; // the browser can't start
            tab.Url = address; // no page yet: it loads as it is shown (SelectTab)
            tab.Title.Text = title;
            tab.Chip.ToolTip = address;
            made.Add(tab);
        }
        _followTabs.AddRange(_parkedFollow.Where(i => i < made.Count).Select(i => made[i]));
        if (made.Count > _parkedShown)
            SelectTab(made[_parkedShown]);
        return true;
    }

    // Before the phone's call that needs a live page: tabs freed while the browser was closed come back with the pane as it was
    // (closed, BrowserOpen unchanged, freed again once idle), and (wait) the shown tab's page loads if it is still starting.
    private async Task EnsureBrowserRestored(bool wait = true)
    {
        if (RestoreParkedTabs() && !BrowserShown)
            ArmWebIdle();
        if (wait)
            await BrowserReady();
    }

    // The tabs as the user knows them: the open ones, or while they are freed the ones that come back.
    private List<(string Title, string Url, bool Shown)> TabEntries() =>
        _parkedTabs is { } parked && _tabs.Count == 0
            ? parked.Select((p, i) => (p.Title, p.Url, i == _parkedShown)).ToList()
            : _tabs.Select(t => (TabTitle(t), t.Url, t == _tab)).ToList();

    // A pane leaving the right column: WebIdle later, a browser and a terminal that are not shown free their WebView2 (and with
    // the last one the Edge processes end); the terminal's PowerShell keeps running. Not while the model or the phone browses.
    private void ArmWebIdle()
    {
        if (_webIdle is null)
        {
            _webIdle = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, Dispatcher);
            _webIdle.Tick += WebIdleTick;
        }
        _webIdle.Stop();
        _webIdle.Interval = WebIdle;
        _webIdle.Start();
    }

    private void WebIdleTick(object? sender, EventArgs e)
    {
        _webIdle!.Stop();
        if (BrowserPanel.Visibility != Visibility.Visible && _tabs.Count > 0 &&
            (_browserCalls > 0 || _pointerOwner is not null || PhoneBrowsing || _tabs.Any(t => t.Downloads > 0 || t.Web.CoreWebView2?.IsDocumentPlayingAudio == true)))
            _webIdle.Start(); // in use (or a download or a page's sound would stop): the browser later; the terminal below still goes
        else if (BrowserPanel.Visibility != Visibility.Visible && _tabs.Count > 0)
        {
            var kept = _tabs.Where(t => t.Url.Length > 0).ToList();
            _parkedTabs = kept.Select(t => (t.Url, t.Title.Text)).ToList();
            _parkedShown = Math.Max(kept.IndexOf(_tab!), 0);
            _parkedFollow = _followTabs.Select(t => kept.IndexOf(t)).Where(i => i >= 0).ToList();
            foreach (var tab in _tabs.ToList())
            {
                _tabs.Remove(tab);
                BrowserHost.Children.Remove(tab.Web);
                BrowserTabStrip.Children.Remove(tab.Chip);
                tab.Loaded?.TrySetResult(false);
                tab.Web.Dispose();
            }
            _followTabs.Clear();
            _tab = null;
        }
        if (TerminalPanel.Visibility != Visibility.Visible && _termWeb is { } term)
        {
            _termWeb = null; // OpenTerminal makes another; its page shows what PowerShell wrote meanwhile
            TerminalHost.Children.Remove(term);
            term.Dispose();
        }
    }

    private void OpenTab(string url, bool trusted = false)
    {
        if (NewTab() is not null)
            Navigate(url, trusted);
    }

    private void BrowserNewTab_Click(object sender, RoutedEventArgs e) => OpenTab(BrowserHome);

    // A new, blank tab, shown. Null when the browser can't start.
    private BrowserTab? NewTab()
    {
        if (BrowserMessage.IsVisible)
            return null;
        WebView2 web;
        try
        {
            web = new WebView2 { CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = Path.Combine(AppSettings.DataRoot, "browser") } };
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or InvalidOperationException or System.Runtime.InteropServices.COMException or IOException)
        {
            BrowserFailed(e);
            return null;
        }
        var title = new TextBlock { Text = "New tab", MaxWidth = 130, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var close = new Button { Content = "\u00D7", FontSize = 12, Padding = new Thickness(4, 0, 2, 0), Margin = new Thickness(4, 0, 0, 0), ToolTip = "Close tab",
            VerticalAlignment = VerticalAlignment.Center };
        close.SetResourceReference(StyleProperty, "BareButton");
        var chip = new ToggleButton { Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { title, close } } };
        chip.SetResourceReference(StyleProperty, "ChipToggle");
        var tab = new BrowserTab { Web = web, Chip = chip, Title = title };
        chip.Click += (_, _) => SelectTab(tab);
        chip.MouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle)
                CloseTab(tab);
        };
        close.Click += (_, e) =>
        {
            e.Handled = true; // not the chip's click
            CloseTab(tab);
        };
        web.CoreWebView2InitializationCompleted += (_, e) =>
        {
            if (!_tabs.Contains(tab)) // closed while the engine started (its start then fails)
                return;
            if (!e.IsSuccess)
            {
                BrowserFailed(e.InitializationException);
                return;
            }
            // the page's script errors, for the model's browser tool
            Forget(web.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.enable", "{}"));
            web.CoreWebView2.GetDevToolsProtocolEventReceiver("Runtime.exceptionThrown").DevToolsProtocolEventReceived += (_, a) =>
                tab.Errors.Add(ExceptionText(a.ParameterObjectAsJson));
            web.CoreWebView2.GetDevToolsProtocolEventReceiver("Runtime.consoleAPICalled").DevToolsProtocolEventReceived += (_, a) =>
            {
                if (ConsoleError(a.ParameterObjectAsJson) is { } line)
                    tab.Errors.Add(line);
            };
            // pop-ups and target=_blank links open in a new tab, not in a separate window
            web.CoreWebView2.NewWindowRequested += (_, a) =>
            {
                a.Handled = true;
                OpenTab(a.Uri, trusted: true);
            };
            // downloads in progress (the default download UI unchanged) keep the browser from being freed while closed
            web.CoreWebView2.DownloadStarting += (_, a) =>
            {
                var op = a.DownloadOperation;
                var counted = true;
                tab.Downloads++;
                op.StateChanged += (_, _) =>
                {
                    var running = op.State == CoreWebView2DownloadState.InProgress; // an interrupted one can resume
                    if (running != counted)
                        tab.Downloads += (counted = running) ? 1 : -1;
                };
            };
            web.CoreWebView2.DocumentTitleChanged += (_, _) => RefreshTab(tab);
            web.CoreWebView2.ContextMenuRequested += (_, a) => a.Handled = tab.Driving; // the model's right click acts on the page only
            // The page's alert/confirm/beforeunload: the default dialogs are off (a setting that only applies from the start, and one the
            // model could never answer), so they come here. The model's own actions, and the phone's browsing (its calls and the grace
            // after them), cancel them and are told; the user at the PC gets a message box.
            web.CoreWebView2.Settings.AreDefaultScriptDialogsEnabled = false;
            web.CoreWebView2.ScriptDialogOpening += (_, a) =>
            {
                if (tab.Driving || PhoneBrowsing)
                    tab.Dialog += $"a {a.Kind} dialog said \"{a.Message}\" and was cancelled\n";
                else if (a.Kind != CoreWebView2ScriptDialogKind.Prompt && // a prompt (text entry) is cancelled
                         _messageBox(a.Message, tab.Title.Text, a.Kind == CoreWebView2ScriptDialogKind.Alert ? MessageBoxButton.OK : MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                    a.Accept();
            };
            // a file picker the phone's input opened, intercepted (WebInterceptPickers) so it never shows on the PC
            web.CoreWebView2.GetDevToolsProtocolEventReceiver("Page.fileChooserOpened").DevToolsProtocolEventReceived += (_, _) =>
            {
                tab.Picker = true;
                tab.Dialog += "a file picker opened and was closed\n";
            };
        };
        web.NavigationCompleted += (_, done) =>
        {
            tab.Loaded?.TrySetResult(done.IsSuccess);
            if (web.Source?.AbsoluteUri is { } shown)
            {
                tab.Url = shown;
                if (tab == _tab)
                {
                    BrowserAddress.Text = shown;
                    _settings.BrowserUrl = shown;
                    _settings.Save();
                }
            }
            if (tab.Pointer && tab.HasMouse && !tab.Capturing && web.CoreWebView2 is { } core) // a new page has no pointer: put it back where it was
                Forget(Ring(core, tab.MouseX, tab.MouseY, tab.MouseX, tab.MouseY, 0, click: false));
            RefreshTab(tab);
            RefreshBrowserButtons();
        };
        BrowserHost.Children.Add(web);
        BrowserTabStrip.Children.Add(chip);
        _tabs.Add(tab);
        SelectTab(tab);
        return tab;
    }

    private void SelectTab(BrowserTab tab)
    {
        _tab = tab;
        foreach (var t in _tabs)
        {
            t.Web.Visibility = t == tab ? Visibility.Visible : Visibility.Collapsed;
            t.Chip.IsChecked = t == tab;
        }
        if (tab.Web.Source is null && tab.Url.Length > 0)
            Navigate(tab.Url, trusted: true); // a tab restored after its WebView2 was freed loads as it is first shown
        BrowserAddress.Text = tab.Url;
        if (tab.Url.Length > 0)
        {
            _settings.BrowserUrl = tab.Url;
            _settings.Save();
        }
        RefreshBrowserButtons();
        tab.Chip.BringIntoView();
    }

    // The last tab closing closes the browser; it opens again on the home page.
    private void CloseTab(BrowserTab tab)
    {
        var at = _tabs.IndexOf(tab);
        _tabs.Remove(tab);
        BrowserHost.Children.Remove(tab.Web);
        BrowserTabStrip.Children.Remove(tab.Chip);
        tab.Loaded?.TrySetResult(false);
        tab.Web.Dispose();
        if (_tab != tab)
            return;
        _tab = null;
        if (_tabs.Count > 0)
        {
            SelectTab(_tabs[Math.Min(at, _tabs.Count - 1)]);
            return;
        }
        BrowserAddress.Text = _settings.BrowserUrl = "";
        CloseBrowser();
    }

    private static string TabTitle(BrowserTab tab) =>
        tab.Web.CoreWebView2?.DocumentTitle is { Length: > 0 } title ? title
        : tab.Web.CoreWebView2 is null && tab.Title.Text is { Length: > 0 } saved && saved != "New tab" ? saved // restored, not shown yet
        : Uri.TryCreate(tab.Url, UriKind.Absolute, out var uri) ? (uri.IsFile ? Path.GetFileName(uri.LocalPath) : uri.Host) : "New tab";

    private void RefreshTab(BrowserTab tab)
    {
        tab.Title.Text = TabTitle(tab);
        tab.Chip.ToolTip = tab.Url.Length > 0 ? tab.Url : null;
    }

    private void BrowserFailed(Exception? e)
    {
        BrowserHost.Children.Clear();
        BrowserTabStrip.Children.Clear();
        foreach (var t in _tabs)
            t.Loaded?.TrySetResult(false); // a model call waiting on a page reads the error now
        _tabs.Clear();
        _tab = null;
        BrowserMessage.Text = e is WebView2RuntimeNotFoundException
            ? "The browser needs the Microsoft Edge WebView2 Runtime, which this PC doesn't have. Install it from Microsoft (search \"WebView2 Runtime\"), then reopen the browser."
            : $"The browser could not start: {e?.Message}";
        BrowserMessage.Visibility = Visibility.Visible;
    }

    private void RefreshBrowserButtons()
    {
        BrowserBack.IsEnabled = _web?.CanGoBack == true;
        BrowserForward.IsEnabled = _web?.CanGoForward == true;
    }

    private void BrowserBack_Click(object sender, RoutedEventArgs e) => _web?.GoBack();

    private void BrowserForward_Click(object sender, RoutedEventArgs e) => _web?.GoForward();

    private void BrowserReload_Click(object sender, RoutedEventArgs e) => _web?.Reload();

    private void BrowserExternal_Click(object sender, RoutedEventArgs e)
    {
        if (BrowserUrl(_web?.Source?.AbsoluteUri ?? BrowserAddress.Text) is { } url)
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    private void BrowserAddress_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        Navigate(BrowserAddress.Text);
    }

    private void BrowserFollow_Click(object sender, RoutedEventArgs e)
    {
        _settings.BrowserFollow = BrowserFollowToggle.IsChecked == true;
        _settings.Save();
    }

    // A link in a reply: opens where Settings > General > Open links in says; the first one asks (and remembers).
    private void OpenLink(string url)
    {
        if (_settings.LinkOpen is not ("app" or "default"))
        {
            if (Choose("Open links", "Where should links from replies open? You can change this later in Settings > General > Links.",
                    ("In-app browser", "app"), ("Default browser", "default")) is not { } where)
                return;
            _settings.LinkOpen = where;
            _settings.Save();
            SelectTagged(LinkOpenBox, where);
        }
        if (_settings.LinkOpen == "default")
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Toast($"Could not open the link: {e.Message}", "#F7C873"); }
        }
        else
            OpenBrowser(url);
    }

    private void LinkOpen_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (LinkOpenBox.SelectedItem is not ComboBoxItem { Tag: string where } || where == _settings.LinkOpen)
            return;
        _settings.LinkOpen = where;
        _settings.Save();
    }

    // A model's web_search or fetch_page: shown in the open browser when it follows the model. A file the model wrote or
    // edited (result: not an error) reloads each tab's local page that is that file or sits in its folder (its CSS,
    // scripts, images), so the changes show live.
    private void BrowserFollowTool(string tool, string args, string result = "")
    {
        if (tool is "write" or "edit" or "write_file" or "replace_text")
        {
            if (!result.StartsWith("ERROR") && BrowserPanel.IsVisible && ToolTarget(args) is { Length: > 0 } raw && SelectedProjectPath() is var project)
            {
                try
                {
                    var full = Path.GetFullPath(Path.IsPathRooted(raw) || project.Length == 0 ? raw : Path.Combine(project, raw));
                    foreach (var t in _tabs)
                        if (t.Web.Source is { IsFile: true } page &&
                            full.StartsWith(Path.GetDirectoryName(Path.GetFullPath(page.LocalPath)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                            t.Web.Reload();
                }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { }
            }
            return;
        }
        if (!_settings.BrowserFollow || tool is not ("web_search" or "fetch_page"))
            return;
        try
        {
            using var doc = JsonDocument.Parse(args);
            var key = tool == "fetch_page" ? "url" : "query";
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(key, out var value) && value.GetString() is { Length: > 0 } text &&
                BrowserUrl(tool == "fetch_page" ? text : SearchUrl(text)) is { } url)
                FollowTo(url);
        }
        catch (JsonException) { }
    }

    // Follow the model: each search or page opens the browser (sliding in) in a tab of its own, at most FollowTabs of them
    // (Settings > General > Links); past that the oldest one the model opened shows the next page. The user's own tabs are
    // never taken, and the user can open more.
    private readonly List<BrowserTab> _followTabs = new(); // oldest first
    private int FollowTabs => _settings.FollowTabs is >= 3 and <= 10 ? _settings.FollowTabs : int.MaxValue; // 0: unlimited

    private void FollowTabs_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FollowTabsValue is null) // the slider's first value, while the window is built
            return;
        var stop = (int)Math.Round(FollowTabsSlider.Value);
        FollowTabsValue.Text = stop >= 11 ? "Unlimited" : $"{stop} tabs";
        var value = stop >= 11 ? 0 : stop;
        if (_settings is null || !IsLoaded || value == _settings.FollowTabs) // only the user's moves save
            return;
        _settings.FollowTabs = value;
        _settings.Save();
    }

    private void FollowTo(string url)
    {
        _followTabs.RemoveAll(t => !_tabs.Contains(t)); // closed by the user
        if (!BrowserPanel.IsVisible)
            OpenBrowser(null, navigate: false);
        BrowserTab tab;
        if (_followTabs.Count >= FollowTabs)
        {
            tab = _followTabs[0];
            _followTabs.RemoveAt(0);
            SelectTab(tab);
        }
        else if (NewTab() is { } fresh)
            tab = fresh;
        else
            return; // the browser can't start
        _followTabs.Add(tab);
        Navigate(url);
    }

    private static string SearchUrl(string words) => BrowserHome + "?q=" + Uri.EscapeDataString(words);

    // What the address box (or a link) leads to: an http(s) address as is, a bare domain over https, other words a search.
    // Null for nothing, or another scheme (file:, javascript:...).
    internal static string? BrowserUrl(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
            return null;
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme.Length > 1)
            return uri.Scheme is "http" or "https" ? uri.AbsoluteUri : null;
        return !text.Contains(' ') && text.Contains('.') && Uri.TryCreate("https://" + text, UriKind.Absolute, out var site) ? site.AbsoluteUri : SearchUrl(text);
    }

    // ---- the model's browser tool (orchestrator.browser_handler): a "browser" request answered on the asking process's stdin

    // open: the browser opens (expanding the column) on the page the engine checked (a file in the chat's folders, or a web
    // address), in the shown tab or (new_tab) a new one; then, or for read (of tab N, which it shows), the page's address,
    // title, script errors and visible text go back to the model (the engine pages through the text). screenshot: tab N
    // shown, scrolled to the first `find` match, as a JPEG data URL in "image". tabs: the open tabs, numbered.
    private Process? _pointerOwner;
    private System.Windows.Threading.DispatcherTimer? _pointerWatch;

    // The model's pointer lives as long as the reply that used it: the asking process exiting (as computer use's StartWatch sees it) or a new reply removes it.
    private void EndBrowserPointer()
    {
        _pointerWatch?.Stop();
        _pointerOwner = null;
        foreach (var t in _tabs.ToList()) // every tab: a drive still in flight may have drawn one after the flag was last read
        {
            t.Pointer = false;
            if (t.Web.CoreWebView2 is { } core)
                Forget(RemovePointer(core));
        }
    }

    private void WatchBrowserPointer(Process? asker)
    {
        if (!ReferenceEquals(asker, _pointerOwner))
            EndBrowserPointer(); // a new reply
        _pointerOwner = asker;
        _pointerWatch ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(1), System.Windows.Threading.DispatcherPriority.Background, (_, _) =>
        {
            bool ended;
            try
            {
                ended = _pointerOwner is null || _pointerOwner.HasExited;
            }
            catch (InvalidOperationException)
            {
                ended = true; // disposed
            }
            if (ended)
                EndBrowserPointer();
        }, Dispatcher);
        _pointerWatch.Start();
    }

    internal Func<Task<(string Result, string? Image)>>? BrowserCallHook; // --multi-reply-smoke: stands in for the browser's call

    private async Task AnswerBrowserAsync(JsonElement ev, Process? asker)
    {
        double? Opt(string name) => ev.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
        var input = new BrowserInput(Opt("x"), Opt("y"), Opt("to_x"), Opt("to_y"), Opt("dx"), Opt("dy"), Str(ev, "button") is { Length: > 0 } button ? button : "left",
            Math.Max((int)Num(ev, "clicks"), 1), Str(ev, "text"), Str(ev, "keys"), !(ev.TryGetProperty("shot", out var shot) && shot.ValueKind == JsonValueKind.False));
        string result;
        string? image;
        if (!await TakeLaneAsync(asker)) // one reply drives the browser at a time
        {
            ToTurn(asker, JsonSerializer.Serialize(new { id = Str(ev, "id"), result = "ERROR: the reply ended", image = (string?)null }));
            return;
        }
        try
        {
            WatchBrowserPointer(asker);
            (result, image) = await (BrowserCallHook?.Invoke() ?? BrowserAnswerAsync(Str(ev, "action"), Str(ev, "url"),
                ev.TryGetProperty("new_tab", out var flag) && flag.ValueKind == JsonValueKind.True, (int)Num(ev, "tab"), Str(ev, "find"), input, Str(ev, "code")));
        }
        finally { _toolLane.Release(); }
        Use(TurnOf(asker) ?? _cur); // another reply may be current now: the screenshot joins the asker's
        bool gone;
        try
        {
            gone = asker is null || asker.HasExited;
        }
        catch (InvalidOperationException)
        {
            gone = true;
        }
        if (gone && (_pointerOwner is null || ReferenceEquals(_pointerOwner, asker)))
            EndBrowserPointer(); // the reply ended while the drive ran: the drive's own pointer must not outlive it
        NoteShot(image);
        ToTurn(asker, JsonSerializer.Serialize(new { id = Str(ev, "id"), result, image }));
    }

    private async Task<(string Result, string? Image)> BrowserAnswerAsync(string action, string url, bool newTab, int number, string find, BrowserInput? input = null, string code = "")
    {
        string result;
        string? image = null;
        _browserCalls++;
        try
        {
            if (action is "click" or "move" or "drag" or "scroll" or "type" or "key")
                (result, image) = await DriveAsync(action, number, find, input ?? new BrowserInput(null, null, null, null, null, null, "left", 1, "", "", true));
            else if (action == "tabs")
                result = TabEntries().Count == 0 ? "No tabs are open." : TabList();
            else if (action == "open")
            {
                if (!BrowserPanel.IsVisible)
                {
                    OpenBrowser(null, navigate: false); // the same slide as the globe button, before the engine starts loading
                    await Task.Delay(320);
                }
                var tab = newTab && _tabs.Count > 0 ? NewTab() : _tab ?? NewTab();
                if (tab is null)
                    result = $"ERROR: {BrowserMessage.Text}";
                else
                {
                    var loaded = tab.Loaded = new TaskCompletionSource<bool>();
                    Navigate(url, trusted: url.StartsWith("file:", StringComparison.OrdinalIgnoreCase));
                    if (await Task.WhenAny(loaded.Task, Task.Delay(20000)) != loaded.Task)
                        Log($"Browser: {url} was still loading after 20 s; reading it as it is");
                    await Task.Delay(400); // scripts that run just after load
                    result = await Report();
                }
            }
            else
            {
                if (!BrowserPanel.IsVisible)
                {
                    OpenBrowser(null);
                    await BrowserReady(); // tabs freed while closed load again
                }
                if (number > _tabs.Count || number < 0)
                    result = $"ERROR: there is no tab {number}; the open tabs:\n{TabList()}";
                else
                {
                    if (number > 0)
                        SelectTab(_tabs[number - 1]);
                    await BrowserReady(); // a restored tab loads as it is first shown
                    if (action is not ("screenshot" or "zoom" or "script"))
                        result = await Report();
                    else if (_tab?.Web.CoreWebView2 is not { } core)
                        result = await Report(); // the error
                    else if (action == "zoom")
                        (result, image) = await ZoomBrowserAsync(_tab, core, input ?? new BrowserInput(null, null, null, null, null, null, "left", 1, "", "", true));
                    else if (action == "script")
                        result = await ScriptAsync(_tab, core, code);
                    else
                    {
                        await Task.Delay(320); // a column that just opened lays the page out first
                        var found = find == "" || await core.ExecuteScriptAsync(FindScript(find)) == "true";
                        await Task.Delay(150);
                        var (taken, note) = await CaptureAsync(_tab, core);
                        if (taken is null)
                            return ("ERROR: the screenshot did not finish within 15 s; use read", null);
                        image = taken;
                        result = $"TAB: {_tabs.IndexOf(_tab) + 1} of {_tabs.Count}\nURL: {core.Source}\nTITLE: {core.DocumentTitle}\n" +
                                 (found ? find == "" ? "SCREENSHOT: the part of the page the tab shows" : $"SCREENSHOT: scrolled to the first \"{find}\""
                                     : $"SCREENSHOT: \"{find}\" is not on the page, so this is the part the tab shows") + (note.Length > 0 ? "\n" + note : "");
                    }
                }
            }
        }
        catch (Exception e) // the model's call is answered whatever happens (its caller is forgotten, so nothing may escape)
        {
            (result, image) = ($"ERROR: the browser failed: {e.Message}", null);
        }
        finally { _browserCalls--; }
        return (result, image);
        Task<string> Report() =>
            _tab?.Web.CoreWebView2 is { } core ? PageReport(_tab, core) : Task.FromResult(BrowserMessage.IsVisible ? $"ERROR: {BrowserMessage.Text}" : "ERROR: the browser has no page yet");
    }

    // Sites the user let the model run scripts on, until the app closes: an http(s) page's origin, else the whole URL.
    private readonly HashSet<string> _scriptOrigins = new(StringComparer.OrdinalIgnoreCase);

    // How long a script (and the turning of its value into JSON) may take; the smoke shortens it.
    internal static TimeSpan ScriptLimit = TimeSpan.FromSeconds(60);
    private const int ScriptCap = 400_000; // characters of the value the engine gets, like the page's text

    // Runs in the page on a script's object value: [its JSON's length, the first `cap` characters], or null when it has none.
    private const string StringifyScript = """
        function (cap) { if (this instanceof Node) return null;
                         let s; try { s = JSON.stringify(this); } catch (e) { return null; }
                         if (s === undefined) s = 'undefined';
                         return [s.length, s.slice(0, cap)]; }
        """;

    // The model's 'script': `code` evaluated in the tab's page (CDP Runtime.evaluate in REPL mode: an expression or a block
    // ending in a value, top-level await allowed, top-level declarations kept for the next call), its value as JSON. Command
    // permissions other than Allow All ask once per site per app session, in the same popup the sandbox's approvals use (the
    // phone may answer it).
    private async Task<string> ScriptAsync(BrowserTab tab, CoreWebView2 core, string code)
    {
        var web = Uri.TryCreate(core.Source, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";
        var site = web ? u!.GetLeftPart(UriPartial.Authority) : core.Source; // file/about/data: the whole URL
        var guard = "";
        if (_settings.CommandPermissions != "all")
        {
            if (!_scriptOrigins.Contains(site))
            {
                if (Choose(remote: RunningId, "Allow scripts on this site?", $"Let the model run scripts on {site}? It will show each script in the chat.",
                        ("Allow", "allow"), ("Deny", "deny")) != "allow")
                    return $"ERROR: the user declined scripts on {site}";
                _scriptOrigins.Add(site);
            }
            // The page can change during the approval or before the call reaches it, so the check runs with the code itself.
            // On the same line and not wrapped: REPL mode keeps the code's top-level declarations for the next call.
            guard = $"if (location.{(web ? "origin" : "href")} !== {JsonSerializer.Serialize(site)}) throw \"AO-navigated\"; ";
        }
        var json = await Cdp("Runtime.evaluate", new { expression = guard + code, awaitPromise = true, replMode = true, objectGroup = "ao-script" });
        if (json is null)
            return $"ERROR: the script did not finish within {ScriptLimit.TotalSeconds:0} s";
        var root = (await Task.Run(() => JsonDocument.Parse(json))).RootElement; // a long string value comes whole
        if (root.TryGetProperty("exceptionDetails", out var thrown))
            return thrown.TryGetProperty("exception", out var ex) && ex.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String && v.GetString() == "AO-navigated"
                ? "ERROR: the page changed to another site before the script ran; open it again and retry"
                : "ERROR: " + ExceptionText(json);
        var result = root.GetProperty("result");
        string text;
        int? length = null;
        if (result.TryGetProperty("unserializableValue", out var odd)) // NaN, Infinity, -0, 1n
            text = odd.GetString() ?? "";
        else if (result.TryGetProperty("objectId", out var id)) // the page turns it into JSON and cuts it, so only the cut part comes back
        {
            var made = await Cdp("Runtime.callFunctionOn", new { objectId = id.GetString(), functionDeclaration = StringifyScript, arguments = new[] { new { value = ScriptCap } }, returnByValue = true });
            _ = core.CallDevToolsProtocolMethodAsync("Runtime.releaseObjectGroup", """{"objectGroup":"ao-script"}""").ContinueWith(t => t.Exception);
            if (made is null)
                return $"ERROR: turning the result into JSON did not finish within {ScriptLimit.TotalSeconds:0} s";
            var back = JsonDocument.Parse(made).RootElement;
            if (back.TryGetProperty("exceptionDetails", out _))
                return "ERROR: " + ExceptionText(made);
            if (back.GetProperty("result").GetProperty("value") is not { ValueKind: JsonValueKind.Array } pair)
                return "ERROR: the result can't be turned into JSON; return plain values (strings, numbers, arrays, objects)";
            (length, text) = (pair[0].GetInt32(), pair[1].GetString() ?? "");
        }
        else
            text = result.TryGetProperty("value", out var value) ? value.GetRawText() : "undefined";
        length ??= text.Length;
        return $"TAB: {_tabs.IndexOf(tab) + 1} of {_tabs.Count}\nURL: {core.Source}\nSCRIPT RESULT:\n" + // the engine cuts it to the model's window
               (length > ScriptCap ? $"{text[..Math.Min(text.Length, ScriptCap)]}\n… [cut: {ScriptCap} of {length} characters]" : text);

        // A DevTools call within ScriptLimit; null when it runs over.
        async Task<string?> Cdp(string method, object args)
        {
            var run = core.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(args));
            if (await Task.WhenAny(run, Task.Delay(ScriptLimit)) == run)
                return await run;
            _ = run.ContinueWith(t => t.Exception);
            _ = core.CallDevToolsProtocolMethodAsync("Runtime.terminateExecution", "{}").ContinueWith(t => t.Exception); // a loop that never ends would hang the page
            // A script that only awaits has nothing running to stop, and V8 would stop the page's own next handler instead: this takes it.
            _ = core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", """{"expression":"0"}""").ContinueWith(t => t.Exception);
            return null;
        }
    }

    // Scrolls the first shown element whose text contains `find` (any case) to the top; "true" when there is one.
    private static string FindScript(string find) =>
        $$"""
        (() => { const q = {{JsonSerializer.Serialize(find.ToLowerInvariant())}}; const w = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
                 while (w.nextNode()) {
                     const p = w.currentNode.parentElement; // only shown text: not a script's data (GitHub's README is in one too)
                     if (!p || p.closest("script, style, noscript, template") || !p.getClientRects().length) continue;
                     if (w.currentNode.nodeValue.toLowerCase().includes(q)) { p.scrollIntoView({ block: "start" }); return true; }
                 }
                 return false; })()
        """;

    // The page's text, main content first: the first <article> (a README, a post), else <main>, then the rest of the page.
    private const string PageTextScript = """
        (() => { const all = document.body ? document.body.innerText : '';
                 const m = document.querySelector('article') || document.querySelector('main, [role=main]');
                 const main = m ? m.innerText.trim() : '';
                 if (main.length < 200 || main.length > all.length * 0.95) return all;
                 const at = all.indexOf(main);
                 return 'MAIN CONTENT:\n' + main + '\n\nREST OF THE PAGE:\n' + (at < 0 ? all : all.slice(0, at) + all.slice(at + main.length)); })()
        """;

    private string TabList() => string.Join("\n", TabEntries().Select((t, i) => $"{i + 1}. {t.Title} - {t.Url}{(t.Shown ? " (shown)" : "")}"));

    private async Task<string> PageReport(BrowserTab tab, CoreWebView2 core)
    {
        var json = await core.ExecuteScriptAsync(PageTextScript);
        var text = JsonSerializer.Deserialize<string>(json) ?? "";
        var errors = tab.Errors.Count == 0 ? "none" : string.Join("\n", tab.Errors.Distinct().Take(20).Select(e => "- " + e));
        return $"TAB: {_tabs.IndexOf(tab) + 1} of {_tabs.Count}\nURL: {core.Source}\nTITLE: {core.DocumentTitle}\nSCRIPT ERRORS: {errors}\n\n" +
               $"VISIBLE TEXT:\n{(text.Length > 400_000 ? text[..400_000] : text)}"; // the engine cuts it to the model's window

    }

    // Runtime.exceptionThrown: "message (url:line)".
    internal static string ExceptionText(string json)
    {
        try
        {
            var d = JsonDocument.Parse(json).RootElement.GetProperty("exceptionDetails");
            var message = d.TryGetProperty("exception", out var ex) && ex.TryGetProperty("description", out var desc) ? desc.GetString() : d.GetProperty("text").GetString();
            var at = d.TryGetProperty("url", out var u) ? $" ({u.GetString()}:{(d.TryGetProperty("lineNumber", out var l) ? l.GetInt32() + 1 : 0)})" : "";
            return (message ?? "error").Split('\n')[0] + at;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return "a script error"; }
    }

    // Runtime.consoleAPICalled of type "error": its arguments as text; null for other types.
    internal static string? ConsoleError(string json)
    {
        try
        {
            var root = JsonDocument.Parse(json).RootElement;
            if (root.GetProperty("type").GetString() != "error")
                return null;
            return "console.error: " + string.Join(" ", root.GetProperty("args").EnumerateArray()
                .Select(a => a.TryGetProperty("value", out var v) ? v.ToString() : a.TryGetProperty("description", out var d) ? d.GetString() : ""));
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    internal static void BrowserSelfTest()
    {
        if (ExceptionText("""{"exceptionDetails":{"text":"Uncaught","url":"file:///C:/p/index.html","lineNumber":4,"exception":{"description":"ReferenceError: x is not defined\n    at y"}}}""")
                != "ReferenceError: x is not defined (file:///C:/p/index.html:5)" ||
            ConsoleError("""{"type":"error","args":[{"type":"string","value":"boom"},{"type":"number","value":2}]}""") != "console.error: boom 2" ||
            ConsoleError("""{"type":"log","args":[]}""") is not null)
            throw new InvalidOperationException("Browser error parsing");
        if (BrowserUrl("https://example.org/a?b=1") != "https://example.org/a?b=1" || BrowserUrl("example.org") != "https://example.org/" ||
            BrowserUrl("what is wpf") != BrowserHome + "?q=what%20is%20wpf" || BrowserUrl("javascript:alert(1)") is not null ||
            BrowserUrl(@"file:///C:/x") is not null || BrowserUrl("  ") is not null || BrowserUrl("localhost") != BrowserHome + "?q=localhost")
            throw new InvalidOperationException("BrowserUrl");
        BrowserInputLogic.SelfTest();
    }
}
