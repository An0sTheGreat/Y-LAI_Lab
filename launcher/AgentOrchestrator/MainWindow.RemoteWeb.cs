using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace AgentOrchestrator;

// Remote mode (docs/superpowers/specs/2026-12-09-remote-parity-design.md): the primary's own web app (https://<primary>/, the
// phone's, vouched for by tailscale serve) in a WebView2 in place of the sidebar and MainView, under a strip with the mode switch
// (moved there while it shows) and the primary's name. Leaving disposes the WebView2, and its browser process and connections go
// with it; entering again makes a fresh one. The native Remote views (MainWindow.RemoteChat.cs, RemoteCode.cs) stay in the code
// for this test build, shown only with _remoteNative (the smoke's checks of them); their list refresh and timer stay off otherwise.
public partial class MainWindow
{
    internal WebView2? _remoteWeb;
    internal bool _remoteNative; // test only: Remote shows the native views instead of the web app
    private int _remoteWebOpen; // each open's number: a leave or a newer open makes an older one's late answer stale
    private (Panel Home, int At)? _modeSwitchHome; // where the mode switch sits in the sidebar, while the strip has it

    private (HorizontalAlignment Align, Thickness Margin)? _modeSwitchLook; // its alignment and margin in the sidebar

    private bool RemoteNativeShown => InRemote && _remoteNative;

    // RemoteFollowMode: Remote entered (on) or left.
    private void RemoteWebShow(bool on)
    {
        if (on == (RemoteWebHost.Visibility == Visibility.Visible))
            return;
        SidePane.Visibility = MainView.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        RemoteWebHost.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        TerminalButton.ToolTip = on ? "The primary's terminal" : "Terminal: PowerShell in the chat's folder"; // as in MainWindow.xaml
        EditorButton.ToolTip = on ? "The primary's files" : "Editor: files from the replies open here";
        BrowserButton.ToolTip = on ? "The primary's browser" : "Browser: links and the pages the model reads open here";
        if (on && ModeSwitch.Parent is Panel home)
        {
            _modeSwitchHome = (home, home.Children.IndexOf(ModeSwitch));
            home.Children.Remove(ModeSwitch);
            _modeSwitchLook = (ModeSwitch.HorizontalAlignment, ModeSwitch.Margin);
            ModeSwitch.HorizontalAlignment = HorizontalAlignment.Left;
            ModeSwitch.Margin = new Thickness(216, 0, 0, 0); // the web app's pinned sidebar width (styles.css: body.pinned .drawer): the chat title's left edge
            RemoteWebStrip.Children.Add(ModeSwitch);
            RemoteWebOpen();
        }
        else if (!on && _modeSwitchHome is { } back)
        {
            RemoteWebClose();
            RemoteWebStrip.Children.Remove(ModeSwitch);
            if (_modeSwitchLook is { } look)
            {
                ModeSwitch.HorizontalAlignment = look.Align;
                ModeSwitch.Margin = look.Margin;
            }
            back.Home.Children.Insert(back.At, ModeSwitch);
            _modeSwitchHome = null;
        }
    }

    private async void RemoteWebOpen()
    {
        var open = ++_remoteWebOpen;
        RemoteWebMessage.Visibility = Visibility.Collapsed;
        RemoteWebName.Text = "Looking for the primary…";
        (string Name, PrimaryClient Client)? found;
        try { found = await _remoteFind(); }
        catch (Exception x) when (x is RemoteUnavailableException or HttpRequestException) { found = null; }
        if (open != _remoteWebOpen) // left, or opened again, meanwhile
            return;
        if (found is not { } primary)
        {
            RemoteWebName.Text = "";
            RemoteWebFail("The primary isn't reachable");
            return;
        }
        RemoteWebName.Text = $"Running on {primary.Name}";
        var web = _remoteWeb = new WebView2 { CreationProperties = new CoreWebView2CreationProperties { UserDataFolder = Path.Combine(AppSettings.DataRoot, "webview-remote") } };
        web.CoreWebView2InitializationCompleted += (_, a) => { if (!a.IsSuccess && web == _remoteWeb) RemoteWebFail($"The web view could not start: {a.InitializationException?.Message}"); };
        web.NavigationCompleted += (_, a) => // a navigation the page itself cancelled or superseded (its reload) is no failure
        {
            if ((!a.IsSuccess && a.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled || a.HttpStatusCode >= 400) && web == _remoteWeb)
                RemoteWebFail("Turn on the phone app on the primary");
        };
        web.Source = primary.Client.BaseUri; // starts the WebView2 once it is in the tree
        RemoteWebArea.Children.Insert(0, web);
    }

    // The message and Retry in place of the page; the WebView2 waits hidden until Retry or a leave disposes it. The mode stays.
    private void RemoteWebFail(string message)
    {
        if (_remoteWeb is { } web)
            web.Visibility = Visibility.Collapsed;
        RemoteWebMessageText.Text = message;
        RemoteWebMessage.Visibility = Visibility.Visible;
    }

    private void RemoteWebClose()
    {
        _remoteWebOpen++;
        RemoteWebMessage.Visibility = Visibility.Collapsed;
        if (_remoteWeb is not { } web)
            return;
        _remoteWeb = null;
        RemoteWebArea.Children.Remove(web);
        web.Dispose(); // its browser process and the web app's event streams close
    }

    // The title bar's Terminal, Editor and Browser in Remote (true: handled here): the web app's workspace tab ('terminal', 'files',
    // 'browser'; web/js/tools.js aoOpenWorkspace), or nothing while no page shows (the message and Retry). This PC's own panels
    // stay hidden with MainView.
    private bool RemoteWorkspace(string tab)
    {
        if (!InRemote || _remoteNative)
            return false;
        if (_remoteWeb?.CoreWebView2 is { } core && RemoteWebMessage.Visibility != Visibility.Visible)
            _ = core.ExecuteScriptAsync($"window.aoOpenWorkspace?.('{tab}')");
        return true;
    }

    private void RemoteWebRetry_Click(object sender, RoutedEventArgs e)
    {
        RemoteWebClose();
        RemoteWebOpen();
    }
}
