using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AgentOrchestrator;

// The Text to Speech tab: the app's web tab. A WebView2 in TtsView, made on the first OpenTts (its own <DataRoot>\tts-web) and
// disposed TtsIdle after CloseTts unless reopened, shows web/desktop/tts.html from the embedded web/ files at https://ao-tts.local
// (no port, no network: every other request is answered 404 and every other navigation cancelled). The page talks to C# through
// TtsBridge; ApplyTheme pushes the theme's colours to it.
public partial class MainWindow
{
    private const string TtsOrigin = "https://ao-tts.local";
    private WebView2CompositionControl? _ttsWeb;
    private TtsBridge? _ttsBridge;
    private string _ttsTab = "studio"; // the sub-tab to show once the page has loaded
    private DispatcherTimer? _ttsIdleTimer;
    internal TimeSpan TtsIdle = TimeSpan.FromSeconds(60); // how long a closed tab keeps its WebView2
    internal List<string>? TtsRequests; // --tts-smoke: every URI the page navigated to or asked for

    // tab: "studio", "voices", "reading" or "dictation" (the page's hash).
    private void OpenTts(string tab = "studio")
    {
        CloseRemoteApi();
        CloseModelHub();
        CloseModelSettings();
        CloseSkills();
        CloseLearning();
        CloseImages();
        _ttsIdleTimer?.Stop();
        _ttsTab = tab;
        Reveal(CodeView, false);
        Reveal(ChatView, false);
        Reveal(TtsView, true);
        if (_ttsWeb is { } shown)
        {
            shown.Visibility = Visibility.Visible;
            if (shown.CoreWebView2 is { } core) // else the first navigation takes _ttsTab
                _ = core.ExecuteScriptAsync("location.hash = " + JsonSerializer.Serialize(tab));
            return;
        }
        WebView2CompositionControl web;
        try
        {
            var back = ((SolidColorBrush)Resources["AppBackground"]).Color; // no white flash before the page's theme arrives
            web = new WebView2CompositionControl
            {
                CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = Path.Combine(AppSettings.DataRoot, "tts-web") },
                DefaultBackgroundColor = System.Drawing.Color.FromArgb(back.R, back.G, back.B),
            };
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or InvalidOperationException or System.Runtime.InteropServices.COMException or IOException)
        {
            TtsFailed(e);
            return;
        }
        TtsView.Children.Clear(); // a failure's message
        TtsView.Children.Add(web);
        _ttsWeb = web;
        web.CoreWebView2InitializationCompleted += (_, e) =>
        {
            if (_ttsWeb != web) // disposed while the engine started
                return;
            if (!e.IsSuccess)
            {
                TtsFailed(e.InitializationException);
                return;
            }
            var core = web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            var bridge = _ttsBridge = new TtsBridge(json =>
            {
                if (_ttsWeb == web) // a no-op once disposed
                    try { core.PostWebMessageAsJson(json); } catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or ObjectDisposedException) { }
            });
            bridge.Register("ping", _ => Task.FromResult<object?>("pong"));
            RegisterStudio(bridge);
            RegisterTtsSettings(bridge);
            RegisterTtsVoices(bridge);
            core.WebMessageReceived += async (_, m) =>
            {
                if (m.Source.StartsWith(TtsOrigin + "/", StringComparison.OrdinalIgnoreCase)) // only the page's own messages
                    await bridge.Receive(m.WebMessageAsJson);
            };
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, r) =>
            {
                var uri = r.Request.Uri;
                TtsRequests?.Add(uri);
                r.Response = uri.StartsWith(TtsOrigin + "/", StringComparison.OrdinalIgnoreCase) && WebServer.Asset(new Uri(uri).AbsolutePath) is { } asset
                    ? core.Environment.CreateWebResourceResponse(typeof(WebServer).Assembly.GetManifestResourceStream(asset.Resource), 200, "OK", "Content-Type: " + asset.Type)
                    : core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
            };
            core.NavigationStarting += (_, n) =>
            {
                TtsRequests?.Add(n.Uri);
                n.Cancel = !n.Uri.StartsWith(TtsOrigin + "/", StringComparison.OrdinalIgnoreCase);
            };
            core.NewWindowRequested += (_, w) => w.Handled = true; // no new windows
            core.NavigationCompleted += (_, n) =>
            {
                if (!n.IsSuccess)
                    return;
                PushTtsTheme();
                _ = core.ExecuteScriptAsync("location.hash = " + JsonSerializer.Serialize(_ttsTab)); // the tab asked for since the page was made
            };
            core.Navigate($"{TtsOrigin}/desktop/tts.html#{_ttsTab}");
        };
        _ = web.EnsureCoreWebView2Async();
    }

    // A key pressed in the page (WebView2 hands the page's accelerator keys to WPF as KeyDown; OnPreviewKeyDown sends them here):
    // the window's Ctrl shortcuts (WindowShortcut) apply, except the keys the page edits with: Ctrl+Enter (Speak),
    // Ctrl+A/C/V/X/Z/Y, the arrows, Home and End. True: the window took it (the page doesn't see it). The window has no Alt
    // shortcuts; push to talk is a global low-level hook (MainWindow.PushToTalk.cs), so it is heard whatever has focus.
    internal bool TtsForward(Key key, ModifierKeys mods) =>
        (mods & (ModifierKeys.Control | ModifierKeys.Alt)) == ModifierKeys.Control && !TtsPageKeeps(key, mods) && WindowShortcut(key, mods.HasFlag(ModifierKeys.Shift));

    // The keep-list as a decision: true when the page keeps the key (it is not a Ctrl key, or one the page edits with).
    internal static bool TtsPageKeeps(Key key, ModifierKeys mods) =>
        (mods & (ModifierKeys.Control | ModifierKeys.Alt)) != ModifierKeys.Control
        || key is Key.Enter or Key.A or Key.C or Key.V or Key.X or Key.Z or Key.Y or Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End;

    // Hides the tab; its WebView2 is disposed TtsIdle later unless the tab opens again.
    private void CloseTts()
    {
        var wasShown = TtsView.Visibility == Visibility.Visible;
        Reveal(TtsView, false);
        if (_ttsWeb is not { } web || !wasShown || _ttsIdleTimer?.IsEnabled == true) // already closed: the idle clock keeps running
            return;
        web.Visibility = Visibility.Collapsed; // at once: a WebView2's window doesn't fade with Reveal
        _ttsIdleTimer ??= new DispatcherTimer(TtsIdle, DispatcherPriority.Background, (_, _) =>
        {
            _ttsIdleTimer!.Stop();
            DisposeTts();
        }, Dispatcher);
        _ttsIdleTimer.Stop();
        _ttsIdleTimer.Interval = TtsIdle;
        _ttsIdleTimer.Start();
    }

    private void DisposeTts()
    {
        StudioHalt(cancelMaking: false); // the take stays, and an export in flight finishes: Play resumes it in the next page
        _ttsBridge = null;
        _readingBridge = null; // nothing is computed for a closed tab
        DropChatterboxDrafts();
        _ttsWeb?.Dispose();
        _ttsWeb = null;
        TtsView.Children.Clear();
    }

    // No WebView2 runtime (or it failed to start): TtsView says so.
    private void TtsFailed(Exception? e)
    {
        DisposeTts();
        var message = new TextBlock
        {
            Text = e is WebView2RuntimeNotFoundException
                ? "Text to Speech needs the Microsoft Edge WebView2 Runtime, which this PC doesn't have. Install it from Microsoft (search \"WebView2 Runtime\"), then reopen Text to Speech."
                : $"Text to Speech could not start: {e?.Message}",
            TextWrapping = TextWrapping.Wrap, MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        message.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        TtsView.Children.Add(message);
    }

    // The theme's colours as the page's CSS variables (#rrggbb), on load and on every ApplyTheme.
    private void PushTtsTheme()
    {
        if (_ttsBridge is not { } bridge)
            return;
        string Hex(string key) => ((SolidColorBrush)Resources[key]).Color is var c ? $"#{c.R:x2}{c.G:x2}{c.B:x2}" : "";
        bridge.Push("theme", new
        {
            side = Hex("NavBackground"), main = Hex("AppBackground"), field = Hex("Card"), raised = Hex("Hover"), line = Hex("Border"),
            text = Hex("TextPrimary"), muted = Hex("Muted"), accent = Hex("Accent"), accent2 = Hex("AccentLight"), onaccent = Hex("OnAccent"),
            danger = "#ff667a", // the app's error colour (LearningRed), hard-coded in C# too
            dark = _settings.Theme != "Parchment",
        });
    }
}
