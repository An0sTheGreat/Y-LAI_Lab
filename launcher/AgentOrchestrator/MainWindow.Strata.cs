using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace AgentOrchestrator;

// Start Strata (docs/superpowers/specs/2026-12-01-start-strata-design.md): the sidebar button starts Strata on the primary PC,
// here or (on a connected PC) through the primary's GET/POST /share/strata. On the primary, Strata makes way for every other
// GPU model: a local chat model's load (FreeGpuForChat), a share request that loads a router model, an image server's start.
public partial class MainWindow
{
    private volatile string _strataState = "off"; // "off" | "starting" | "running"; a connected PC mirrors the primary's
    private string _strataError = "", _strataModel = Strata.DefaultModel;
    private volatile int _strataPort = 8080;
    private int _strataGen; // a new one for every start and stop: a stale poll is ignored
    private DateTime _strataSince;
    private DispatcherTimer? _strataTimer;
    private int _strataTicks;
    private bool _strataPolling;
    private int _strataDown; // polls in a row, while starting, that found Strata stopped or failed

    private Task<(int Code, string Output)>? _strataLaunch; // this start's `launch` call (Strata.Launch), until it stops or fails

    private string StrataCommand => Strata.Command(_settings.StrataCommand);

    private Task<(int Code, string Output)> StrataRunAsync(params string[] args) =>
        Strata.RunAsync(StrataCommand, Strata.DataDir(_settings.StrataDataDir, StrataCommand), args);

    // Strata's status: of the first thing `launch` runs (started here, by dist/Strata.bat or Strata's app), else of the profile
    // setting's (or the first profile's) runtime; null when there is no profile to ask. While a launch from here is at work and not
    // listed yet (stopping the old server), it is starting: another profile's runtime says nothing about it.
    private async Task<Strata.Status?> StrataStatusAsync()
    {
        var running = Strata.Running((await StrataRunAsync("launch", "--status", "--output", "json")).Output);
        if (running is not [_, ..] && _strataLaunch is { IsCompleted: false })
            return new(false, "starting", 8080, "");
        if ((running is [var first, ..] ? first : await StrataProfileAsync()) is not { } profile)
            return null;
        var (code, output) = await StrataRunAsync("runtime", "status", "--profile", profile, "--output", "json");
        return Strata.ParseStatus(code, output);
    }

    private void InitStrata()
    {
        _strataTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _strataTimer.Tick += (_, _) => StrataTick();
        _strataTimer.Start();
        RefreshStrata();
        if (_settings.ShareHost.Length == 0)
        {
            Forget(StrataProbeAsync()); // Strata may be running from before AO started
            Forget(StrataModelsAsync()); // the phone's Model row has them before the PC's popover opens
        }
    }

    private async Task StrataWatchAsync()
    {
        try { await StrataProbeAsync(); }
        finally { _strataPolling = false; }
    }

    private async Task StrataProbeAsync()
    {
        var gen = _strataGen;
        if (await StrataStatusAsync() is not { } status || gen != _strataGen)
            return;
        if (status.Ready)
            await StrataReadyAsync(status, gen);
        else if (!status.Down) // still loading: the button shows it and the polls carry on
        {
            (_strataState, _strataSince, _strataDown) = ("starting", DateTime.Now, 0);
            RefreshStrata();
        }
    }

    private async Task<string?> StrataProfileAsync()
    {
        if (_settings.StrataProfile.Trim() is { Length: > 0 } set)
            return set;
        var (_, output) = await StrataRunAsync("profile", "list");
        return Strata.FirstProfile(output);
    }

    // The title bar's pill: a dot (grey off, pulsing amber starting, green running) and "Strata", the start's clock or the last
    // reply's tok/s on a Strata worker; the open popover follows.
    private void RefreshStrata()
    {
        if (_strataState != "running")
            _strataTps = 0;
        if (_strataState == "off")
            _strataContextSize = 0;
        var since = DateTime.Now - _strataSince;
        var clock = $"{(int)since.TotalMinutes}:{since.Seconds:00}";
        var speed = _strataTps > 0 ? $"{_strataTps:0} tok/s" : "";
        StrataText.Text = _strataState switch { "starting" => "Strata " + clock, "running" when speed.Length > 0 => "Strata " + speed, "off" when Strata.Updating => "Strata updating…", _ => "Strata" };
        if (_strataState == "starting" || ChatStrataSpin.Visibility == Visibility.Visible)
            RefreshChatInput(); // the message box's spinner and clock
        StrataDot.Fill = _strataState switch { "starting" => StrataAmber, "running" => StrataGreen, _ => StrataGrey };
        var pulse = _strataState == "starting" && SystemParameters.ClientAreaAnimation;
        if (pulse != _strataPulse)
        {
            _strataPulse = pulse;
            StrataDot.BeginAnimation(OpacityProperty, pulse ? new DoubleAnimation(1, 0.3, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever } : null);
        }
        AutomationProperties.SetName(StrataPill, _strataState switch { "starting" => "Strata: starting " + clock, "running" => "Strata: running" + (speed.Length > 0 ? ", " + speed : ""), _ => "Strata: off" });
        StrataPill.ToolTip = _strataState != "off" ? "Strata on the primary PC: details and Stop" : Strata.Updating ? "Strata is updating; start it once the update is done" : "Start Strata on the primary PC";
        if (_strataPopover is { IsOpen: true })
            FillStrataPopover();
    }

    private static readonly SolidColorBrush StrataStopBrush = Frozen(0xFF, 0x66, 0x7A), StrataGrey = Frozen(0x66, 0x70, 0x85), StrataAmber = Frozen(0xF7, 0xC8, 0x73),
        StrataGreen = Frozen(0x4C, 0xC3, 0x8A);
    private static SolidColorBrush Frozen(byte r, byte g, byte b) { var brush = new SolidColorBrush(Color.FromRgb(r, g, b)); brush.Freeze(); return brush; }
    private bool _strataPulse;
    private double _strataTps; // the last reply's tok/s on a Strata worker since it ran; 0 = none
    private int _strataContextSize; // the running Strata's context; 0 = unknown (started elsewhere)

    // A reply's usage (MainWindow.Chat.cs): on a Strata worker (Flash Next Fast, or a remote worker whose base_url is Strata's) the pill shows its speed.
    private void StrataReply(string role, double tps)
    {
        if (tps <= 0 || _strataState != "running" || !StrataWorker(role))
            return;
        _strataTps = tps;
        RefreshStrata();
    }

    private bool StrataUrl(string url) => url.Contains(Strata.Prefix.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
        || Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsLoopback && uri.Port == _strataPort;

    private bool StrataWorker(string role)
    {
        if (StartOf(role)?.Kind is { } kind)
            return kind == "strata"; // Start with: that server, whatever the agent's own model is
        var card = CardFor(role);
        if (card?.Title.Equals(Strata.WorkerTitle, StringComparison.OrdinalIgnoreCase) == true)
            return true;
        string? url = card?.Config.Remote?.BaseUrl;
        if (card is not { IsCustom: true })
            try { url = File.Exists(ActiveConfigPath()) ? LauncherLogic.ReadRemoteRole(ActiveConfigPath(), ConfigRole(role))?.BaseUrl : null; }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or NullReferenceException) { }
        return url is not null && StrataUrl(url);
    }
    internal static bool NoStrataWatch; // smokes: no background looks for a Strata started elsewhere (App sets it)

    // Each second: the label's clock; every 2 s while starting, the state (here: Strata's status; a connected PC: the primary's);
    // a connected PC also looks every 10 s while the window shows; the primary, while off, every 15 s (a Strata started from
    // dist/Strata.bat, Strata's app or the command line shows as running, so the pill can stop it).
    private void StrataTick()
    {
        _strataTicks++;
        RefreshStrata();
        var connected = _settings.ShareHost.Length > 0;
        if (!connected && !NoStrataWatch && !_strataPolling && _strataState == "off" && !Strata.Updating && _strataTicks % 15 == 0) // not the update's test start
        {
            _strataPolling = true;
            Forget(StrataWatchAsync());
            return;
        }
        if (_strataPolling || !(_strataState == "starting" && _strataTicks % (int)Strata.Poll.TotalSeconds == 0 || connected && IsVisible && _strataTicks % 10 == 0))
            return;
        Forget(StrataPollAsync());
    }

    private async Task StrataPollAsync()
    {
        _strataPolling = true;
        var gen = _strataGen;
        try
        {
            if (_settings.ShareHost.Length > 0)
            {
                var reply = await StrataShareAsync(HttpMethod.Get, null);
                if (gen == _strataGen)
                    StrataFromPrimary(reply);
                return;
            }
            if (_strataState != "starting")
                return;
            if (DateTime.Now - _strataSince > Strata.GiveUp)
            {
                await StrataStopHereAsync();
                StrataFailed($"Strata was not ready after {Strata.GiveUp.TotalMinutes:0} minutes");
                return;
            }
            var status = await StrataStatusAsync() ?? new(false, "stopped", 8080, "");
            if (gen != _strataGen)
                return;
            if (status.Ready)
                await StrataReadyAsync(status, gen);
            else if (!status.Down || _strataLaunch is { IsCompleted: false }) // loading, or launch still at work (stopping the old one, a download)
                _strataDown = 0;
            else if (++_strataDown >= 2) // twice in a row: it stopped by itself (a failed load, say), not a moment before it starts
                StrataFailed(_strataLaunch is { IsCompletedSuccessfully: true, Result: var (c, o) } && c != 0 ? Strata.Message(o) ?? $"strata exited with code {c}"
                    : status.Error.Length > 0 ? status.Error : "Strata stopped while starting");
        }
        catch (InvalidOperationException) { } // a connected PC: the primary is out of reach; the next look tries again
        finally { _strataPolling = false; }
    }

    private async Task StrataReadyAsync(Strata.Status status, int gen)
    {
        _strataPort = status.Port;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            _strataModel = (string?)JsonNode.Parse(await http.GetStringAsync($"http://127.0.0.1:{status.Port}/health"))?["model"] is { Length: > 0 } model ? model : _strataModel;
        }
        catch (Exception x) when (x is HttpRequestException or TaskCanceledException or JsonException) { }
        if (gen != _strataGen)
            return; // stopped while /health answered
        var was = _strataState;
        (_strataState, _strataError) = ("running", "");
        RefreshStrata();
        if (was == "starting")
            ShowModelLoaded("Strata");
        EnsureStrataWorker(); // the port and model /health named
    }

    // "Strata loaded" (or Basalt): a pill over the message box for a few seconds (a toast when neither Chat nor Code shows).
    private void ShowModelLoaded(string name)
    {
        RefreshChatInput(); // the spinner off
        if (!ChatScroll.IsVisible && !CodeScroll.IsVisible)
        {
            Toast(name + " loaded");
            return;
        }
        ChatReadyText.Text = CodeReadyText.Text = name + " loaded";
        foreach (var pill in new[] { ChatStrataReady, CodeStrataReady })
        {
            pill.Visibility = Visibility.Visible;
            var show = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(4) };
            show.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            show.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.25))));
            show.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(3.4))));
            show.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(4))));
            show.Completed += (_, _) => pill.Visibility = Visibility.Collapsed;
            pill.BeginAnimation(OpacityProperty, show);
        }
    }

    // A turn to a Strata worker (Chat.cs RunTurn) while Strata is off or starting: it starts with the last choices (here or through
    // the primary) and the turn waits until it is ready, its reply and the message box saying so; Stop ends the wait (Strata keeps
    // starting). Null when Strata is ready, else why the message was not sent.
    private CancellationTokenSource? _strataWaitCts;
    // want: an agent's Start with settings: a Strata running or starting with others is stopped and started with them (they become the
    // pill's saved choices).
    private async Task<string?> StrataReadyForTurnAsync(StrataUserPreset? want = null)
    {
        if (want is not null && _strataState != "off" && (_settings.ShareHost.Length > 0 ? want.Model.Length > 0 && want.Model != _strataModel : !Tandem.SameStart(want, StrataChoices())))
        {
            SetChatStatus($"Switching Strata to {(want.Name.Length > 0 ? want.Name : want.Model.Length > 0 ? want.Model : "its settings")}…");
            await StrataActAsync(null);
        }
        if (want is not null && _strataState == "off" && _settings.ShareHost.Length == 0)
            (_settings.StrataUserPreset, _settings.StrataVision, _settings.StrataProjection, _settings.StrataContext, _settings.StrataEngine, _settings.StrataModel) =
                (want.Name, want.Vision, want.Projection, want.Context, new(want.Engine), want.Model);
        if (_strataState == "running")
            return null;
        using var wait = _strataWaitCts = new CancellationTokenSource();
        try
        {
            if (_strataState == "off")
            {
                SetChatStatus("Strata is off: starting it. This takes a few minutes; the message goes when it is ready.");
                Toast("Starting Strata for this message");
                await StrataStartAsync(_settings.StrataVision, _settings.StrataProjection);
                if (_strataState == "off")
                    return "Strata did not start" + (_strataError.Length > 0 ? ": " + _strataError : "");
            }
            while (_strataState == "starting")
            {
                var since = DateTime.Now - _strataSince;
                SetChatStatus($"Waiting for Strata to start… {(int)since.TotalMinutes}:{since.Seconds:00}");
                _llamaProgressMs = _clockMs(); // a live status: the silence timer leaves it alone (ShowQuiet)
                RefreshChatInput();
                await Task.Delay(1000, wait.Token);
            }
            return _strataState == "running" ? null : "Strata stopped while starting" + (_strataError.Length > 0 ? ": " + _strataError : "");
        }
        finally
        {
            _strataWaitCts = null;
            RefreshChatInput();
        }
    }

    // The choices Strata runs with (or starts with next): the pill's saved ones (Name its chosen preset, not StrataPreset, the launch preset).
    private StrataUserPreset StrataChoices() => new() { Name = _settings.StrataUserPreset, Vision = _settings.StrataVision, Projection = _settings.StrataProjection,
        Context = _settings.StrataContext, Engine = new(_settings.StrataEngine), Model = _settings.StrataModel };

    private void StrataFailed(string message)
    {
        _strataGen++;
        (_strataState, _strataError, _strataLaunch) = ("off", message, null);
        RefreshStrata();
        Toast("Strata: " + message, "#FF667A");
    }

    // The pill: while off the popover offers the start (StrataPressAsync); otherwise it shows the details and Stop.
    private async void StrataPill_Click(object sender, RoutedEventArgs e)
    {
        if (DateTime.UtcNow - _strataPopoverClosedAt < TimeSpan.FromMilliseconds(400)) // the press that closed it: its release must not reopen it
            return;
        if (_strataState == "off")
            await StrataPressAsync();
        else
            OpenStrataPopover();
    }

    // Off: the popover's choices, then the start with them (nothing when it is dismissed); otherwise the stop (the phone's Stop too).
    internal async Task StrataPressAsync()
    {
        if (_strataState != "off")
            await StrataActAsync(null);
        else if (await ChooseStrataAsync() is { } chosen)
        {
            SelectEngineWorker(EnsureStrataWorker());
            await StrataStartAsync(chosen.Vision, chosen.Projection);
        }
    }

    // The whole start without the popover (its Start, and the phone's web app): here, or on a connected PC through the primary.
    // A start (Strata off) saves the choices (AppSettings.StrataVision/StrataProjection) as the next ones shown.
    internal Task StrataStartAsync(bool vision, bool projection)
    {
        if (_strataState == "off")
        {
            (_settings.StrataVision, _settings.StrataProjection) = (vision, projection);
            _settings.Save();
        }
        return StrataActAsync((vision, projection));
    }

    // Start with the choices, or stop (null).
    private async Task StrataActAsync((bool Vision, bool Projection)? start)
    {
        var stop = start is null;
        var choice = start ?? default;
        StrataPill.IsEnabled = false;
        try
        {
            if (_settings.ShareHost.Length > 0)
            {
                try
                {
                    var reply = await StrataShareAsync(HttpMethod.Post, stop ? (object)new { action = "stop" } : new { action = "start", vision = choice.Vision, projection = choice.Projection, context = _settings.StrataContext, engine = _settings.StrataEngine, model = _settings.StrataModel });
                    _strataGen++;
                    StrataFromPrimary(reply);
                    if (!stop)
                    {
                        _strataContextSize = _settings.StrataContext;
                        EnsureStrataWorker();
                    }
                }
                catch (InvalidOperationException x) { Toast("Strata: " + x.Message, "#FF667A"); }
                return;
            }
            if ((stop ? await StrataStopHereAsync() : await StrataStartHereAsync(choice.Vision, choice.Projection)) is { } error)
                StrataFailed(error);
        }
        finally { StrataPill.IsEnabled = true; }
    }

    // ---- the popover under the pill (styled as the image chip's): built for the state it opens in, rebuilt when that changes

    private Popup? _strataPopover;
    private string? _strataPopoverState; // the state the content shows
    private TextBlock? _strataPopoverLive; // its clock, or the running details
    private string _strataVram = "";
    private DateTime _strataPopoverClosedAt;
    private TaskCompletionSource<(bool Vision, bool Projection)?>? _strataChoice; // the open start's answer: the choices, or null when dismissed

    // The popover's start: Vision and Projection from the last choices (StrataStartAsync saves them), Context (saved here); null when dismissed.
    private Task<(bool Vision, bool Projection)?> ChooseStrataAsync()
    {
        _strataChoice?.TrySetResult(null);
        var choice = (_strataChoice = new()).Task;
        OpenStrataPopover();
        return choice;
    }

    private void OpenStrataPopover()
    {
        if (_strataPopover is null)
        {
            var card = PopoverCard("Strata");
            var popup = _strataPopover = new Popup { Child = card, PlacementTarget = StrataPill, Placement = PlacementMode.Bottom, VerticalOffset = 6, AllowsTransparency = true,
                StaysOpen = false, PopupAnimation = PopupAnimation.Fade };
            // the Context dropdown takes the mouse, and StaysOpen=false closes only while the popup holds it: a press in the window closes it (as the image chip)
            PreviewMouseDown += (_, _) =>
            {
                if (popup.IsOpen)
                    (_strataPopoverClosedAt, popup.IsOpen) = (DateTime.UtcNow, false);
            };
            KeyEventHandler esc = (_, e) =>
            {
                if (e.Key == Key.Escape && popup.IsOpen)
                    (popup.IsOpen, e.Handled) = (false, true);
            };
            PreviewKeyDown += esc;
            card.PreviewKeyDown += esc;
            popup.Closed += (_, _) =>
            {
                if (Mouse.LeftButton == MouseButtonState.Pressed)
                    _strataPopoverClosedAt = DateTime.UtcNow;
                var answer = _strataChoice;
                _strataChoice = null;
                answer?.TrySetResult(null);
            };
        }
        _strataPopoverState = null; // fresh controls, from the saved choices
        FillStrataPopover();
        if (_strataState == "off" && _settings.ShareHost.Length == 0)
            Forget(StrataModelsAsync()); // a model installed meanwhile shows once the list is in
        _strataPopover.VerticalOffset = BelowTitleBar(StrataPill);
        _strataPopover.IsOpen = true;
    }

    private void FillStrataPopover()
    {
        var connected = _settings.ShareHost.Length > 0;
        if (_strataState == "running" && !connected)
            Forget(StrataVramAsync()); // the System Monitor's sample, read only while the popover is open
        var since = DateTime.Now - _strataSince;
        if (_strataPopoverState == _strataState)
        {
            if (_strataPopoverLive is { } live)
                live.Text = StrataLive(since);
            return;
        }
        _strataPopoverState = _strataState;
        var body = new StackPanel();
        TextBlock Line(string text, bool head = false, double top = 0)
        {
            var t = new TextBlock { Text = text, FontSize = head ? 13 : 11.5, FontWeight = head ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, top, 0, 0) };
            t.SetResourceReference(TextBlock.ForegroundProperty, head ? "TextPrimary" : "Muted");
            return t;
        }
        Button Action(string label, string name, bool primary)
        {
            var b = new Button { Content = label, Style = (Style)FindResource(primary ? "PrimaryButton" : "GhostButton"), Padding = new Thickness(14, 5, 14, 5), HorizontalAlignment = HorizontalAlignment.Right };
            if (!primary)
                b.Foreground = StrataStopBrush;
            AutomationProperties.SetName(b, name);
            body.Children.Add(PopoverLine());
            body.Children.Add(b);
            return b;
        }
        _strataPopoverLive = null;
        if (_strataState == "off")
        {
            body.Children.Add(PopoverHeadline(connected ? "Start Strata on the primary PC" : "Start Strata"));
            var presetRows = new StackPanel(); // the Preset rows, above the choices they set
            body.Children.Add(presetRows);
            // Shown: what the controls show, as a preset: Save as preset… stores it, Start saves its engine rows as the next start's.
            var (model, vision, projection, context, apply, Shown, wire) = StrataRows(body, StrataChoices(), "An installed model; Preset default starts the preset's own");
            _strataModelBox = model;
            // A preset sets Model, Vision, Projection, Context and every engine row; any of them changed by hand afterwards is Custom again.
            // This PC's presets, connected too: they only fill the controls.
            var (chosen, byHand) = PopoverPresets(presetRows, _settings.StrataPresets, p => p.Name, p => p.Context, _settings.StrataUserPreset, "Saved choices", apply, p =>
            {
                if (PopoverAsk(_strataPopover!, "Delete preset", $"Delete the preset {p.Name}?", "Delete") is null)
                    return;
                _settings.StrataPresets.Remove(p);
                if (_settings.StrataUserPreset == p.Name)
                    _settings.StrataUserPreset = "";
                _settings.Save();
                _strataPopoverState = null;
                FillStrataPopover();
            });
            wire(byHand);
            var start = Action("Start", "Start Strata", primary: true);
            start.IsDefault = true;
            PopoverSaveBeside(start).Click += (_, _) =>
            {
                var size = (int)((ComboBoxItem)context.SelectedItem).Tag;
                if (PopoverPresetName(_strataPopover!, $"{(chosen() is { } c ? PresetGroup(c.Name) : "Flash Next")} | {size / 1024}K", _settings.StrataPresets.Select(p => p.Name)) is not { } name)
                    return;
                var saved = Shown(name); // every row as shown
                var at = _settings.StrataPresets.FindIndex(p => p.Name == name);
                if (at >= 0)
                    _settings.StrataPresets[at] = saved;
                else
                    _settings.StrataPresets.Add(saved);
                _settings.StrataUserPreset = name;
                _settings.Save();
                _strataPopoverState = null;
                FillStrataPopover();
            };
            start.Click += (_, _) =>
            {
                _settings.StrataUserPreset = chosen()?.Name ?? "";
                (_settings.StrataContext, _settings.StrataEngine, _settings.StrataModel) = (Shown("").Context, Shown("").Engine, Shown("").Model); // saved with the toggles by StrataStartAsync
                var answer = _strataChoice;
                _strataChoice = null;
                answer?.TrySetResult((vision.IsChecked == true, projection.IsChecked == true));
                _strataPopover!.IsOpen = false;
            };
        }
        else
        {
            _strataModelBox = null;
            body.Children.Add(PopoverHeadline("Strata", PopoverBig(_strataState == "starting" ? "Starting" : "Running")));
            if (_strataState != "starting")
                body.Children.Add(Line(_strataModel, head: true, top: 6));
            body.Children.Add(_strataPopoverLive = Line(StrataLive(since), top: 4));
            AutomationProperties.SetName(_strataPopoverLive, "Strata details");
            Action("Stop", "Stop Strata", primary: false).Click += async (_, _) =>
            {
                _strataPopover!.IsOpen = false;
                await StrataActAsync(null);
            };
        }
        ((Border)_strataPopover!.Child).Width = _strataState == "off" ? 640 : 340; // the start's two Engine columns; Basalt's card stays 340
        ((Border)_strataPopover!.Child).Child = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(240, ActualHeight - 90) }; // long: it scrolls within the window
    }

    // The Model row's list (Strata.Models): from `models list` here, from the primary's share on a connected PC (StrataFromPrimary).
    private List<(string Value, string Name)> _strataModels = [];
    private ComboBox? _strataModelBox; // the open start popover's Model row
    private bool _strataModelsFilling;

    private async Task StrataModelsAsync()
    {
        if (Strata.Models((await StrataRunAsync("models", "list", "--output", "json")).Output) is { } list)
            StrataModelsIn(list);
    }

    private async Task RefillStrataModelsAsync(ComboBox box)
    {
        await StrataModelsAsync();
        FillStrataModels(box, (string?)(box.SelectedItem as ComboBoxItem)?.Tag ?? "");
    }

    private void StrataModelsIn(List<(string Value, string Name)> list)
    {
        if (list.SequenceEqual(_strataModels))
            return;
        _strataModels = list;
        if (_strataModelBox is { } box)
            FillStrataModels(box, (string?)(box.SelectedItem as ComboBoxItem)?.Tag ?? "");
    }

    // "Preset default" ("" = the launch preset's own), then the list; a chosen model not in it (not installed, or the list not in
    // yet) stays, by its value.
    private void FillStrataModels(ComboBox box, string selected)
    {
        _strataModelsFilling = true;
        box.Items.Clear();
        box.Items.Add(new ComboBoxItem { Content = "Preset default", Tag = "" });
        foreach (var (value, name) in _strataModels)
            box.Items.Add(new ComboBoxItem { Content = name, Tag = value, ToolTip = value });
        if (selected.Length > 0 && !_strataModels.Any(m => m.Value == selected))
            box.Items.Add(new ComboBoxItem { Content = selected, Tag = selected });
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == selected);
        _strataModelsFilling = false;
    }

    // Starting: the clock; running: context, VRAM (the primary only: a connected PC's GPU is not Strata's) and the last reply's speed.
    private string StrataLive(TimeSpan since)
    {
        if (_strataState == "starting")
            return $"Loading the model… {(int)since.TotalMinutes}:{since.Seconds:00}" + (_settings.ShareHost.Length > 0 ? " on the primary PC" : "");
        var lines = new List<string>();
        if (_strataContextSize > 0)
            lines.Add($"Context {_strataContextSize / 1024}k");
        if (_settings.ShareHost.Length == 0 && _strataVram.Length > 0)
            lines.Add("VRAM " + _strataVram);
        lines.Add(_strataTps > 0 ? $"Last reply {_strataTps:0} tok/s" : "No reply yet");
        return string.Join("\n", lines);
    }

    private async Task StrataVramAsync()
    {
        var s = await SystemStats.CollectAsync(null, false);
        const double Gb = 1024.0 * 1024 * 1024;
        _strataVram = s is { VramUsed: { } used, VramTotal: { } total and > 0 } ? $"{used / Gb:0.0} / {total / Gb:0.0} GB" : "";
        if (_strataPopoverLive is { } live && _strataPopoverState == "running")
            live.Text = StrataLive(TimeSpan.Zero);
    }

    // The Strata rows the pill's popover and an agent's Start with (Model settings) share, set from `from`: Model, Vision, Projection,
    // Context and the Engine rows (Strata.EngineOptions, "" the launch preset's own first; the pill two columns, form one). form: Model
    // settings' look. Apply sets every row from a preset; Shown reads them as one; Wire hooks byHand to every row (the model list
    // coming in is not a change by hand).
    private (ComboBox Model, ToggleButton Vision, ToggleButton Projection, ComboBox Context, Action<StrataUserPreset> Apply, Func<string, StrataUserPreset> Shown, Action<Action> Wire)
        StrataRows(StackPanel body, StrataUserPreset from, string modelHint, bool form = false)
    {
        var model = new ComboBox { Tag = "Model", MinWidth = 140, MaxWidth = 300, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        AutomationProperties.SetName(model, "Model");
        FillStrataModels(model, from.Model);
        if (form)
            Forget(RefillStrataModelsAsync(model)); // Model Settings: a model installed since the app started shows once the list is in
        PopoverRow(body, model, "Model", modelHint, form);
        var vision = PopoverToggle(body, "Vision", "On: pictures are read on the CPU", "Off: text only", from.Vision, form);
        var projection = PopoverToggle(body, "Projection", "On: experimental speed projection, layers 4-44", "Off", from.Projection, form);
        var context = PopoverContext(body, from.Context, null, form);
        PopoverSection(body, "Engine", form);
        var engineFrom = body.Children.Count;
        // the pill: two columns, a pair to a grid row (the pair's lines level)
        var columns = new Grid { Tag = "Engine columns", ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() } };
        if (!form)
            body.Children.Add(columns);
        var engine = new Dictionary<string, ComboBox>();
        foreach (var (o, i) in Strata.EngineOptions.Select((o, i) => (o, i)))
        {
            var cell = body;
            if (!form)
            {
                if (i % 2 == 0)
                    columns.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                cell = new StackPanel { Margin = i % 2 == 0 ? new Thickness(0, 0, 12, 0) : new Thickness(12, 0, 0, 0) };
                Grid.SetRow(cell, i / 2);
                Grid.SetColumn(cell, i % 2);
                columns.Children.Add(cell);
            }
            var box = engine[o.Key] = new ComboBox { Tag = o.Name, MinWidth = 90, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            AutomationProperties.SetName(box, o.Name);
            box.Items.Add(new ComboBoxItem { Content = o.Default, Tag = "" });
            foreach (var v in o.Values)
                box.Items.Add(new ComboBoxItem { Content = v, Tag = v });
            PopoverRow(cell, box, o.Name, o.Hint, form);
        }
        if (form)
            FormColumns(body, engineFrom, 3);
        foreach (var line in columns.Children.OfType<StackPanel>().SelectMany(c => c.Children.OfType<Border>()).Where(b => b.Height == 1))
            line.Margin = new Thickness(0, 6, 0, 6); // the engine rows tighter, as Basalt's; within their column
        void SetEngine(Dictionary<string, string> values)
        {
            foreach (var (key, box) in engine)
                box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == values.GetValueOrDefault(key, "")) ?? box.Items[0];
        }
        SetEngine(from.Engine);
        void Apply(StrataUserPreset p)
        {
            vision.IsChecked = p.Vision;
            projection.IsChecked = p.Projection;
            context.SelectedItem = context.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == p.Context) ?? context.SelectedItem;
            SetEngine(p.Engine);
            FillStrataModels(model, p.Model);
        }
        StrataUserPreset Shown(string name) => new()
        {
            Name = name, Vision = vision.IsChecked == true, Projection = projection.IsChecked == true, Context = (int)((ComboBoxItem)context.SelectedItem).Tag,
            Engine = engine.Select(e => (e.Key, Value: (string)((ComboBoxItem)e.Value.SelectedItem).Tag)).Where(e => e.Value.Length > 0).ToDictionary(e => e.Key, e => e.Value),
            Model = (string)((ComboBoxItem)model.SelectedItem).Tag,
        };
        void Wire(Action byHand)
        {
            foreach (var toggle in new[] { vision, projection })
            {
                toggle.Checked += (_, _) => byHand();
                toggle.Unchecked += (_, _) => byHand();
            }
            foreach (var box in engine.Values.Prepend(context))
                box.SelectionChanged += (_, _) => byHand();
            model.SelectionChanged += (_, _) => { if (!_strataModelsFilling) byHand(); };
        }
        return (model, vision, projection, context, Apply, Shown, Wire);
    }

    // The popovers (Strata's, Basalt's) look as the Model Settings card: the panel shade, the large radius, sections in small
    // capitals with a line between them, dropdowns as pills on the field shade.
    private static Border PopoverCard(string name)
    {
        var card = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(18, 14, 18, 16), Width = 340 };
        card.SetResourceReference(Border.BackgroundProperty, "Panel");
        card.SetResourceReference(Border.BorderBrushProperty, "Border");
        card.SetResourceReference(Border.CornerRadiusProperty, "CardRadius");
        AutomationProperties.SetName(card, name);
        return card;
    }

    // A line across the card between its sections.
    private static Border PopoverLine()
    {
        var line = new Border { Height = 1, Margin = new Thickness(-18, 12, -18, 12) };
        line.SetResourceReference(Border.BackgroundProperty, "Border");
        return line;
    }

    // A section's name in small capitals, its figure (if any) in large type at the right.
    private DockPanel PopoverHeadline(string name, TextBlock? value = null)
    {
        var row = new DockPanel();
        if (value is not null)
        {
            DockPanel.SetDock(value, Dock.Right);
            row.Children.Add(value);
        }
        row.Children.Add(new TextBlock { Text = name.ToUpperInvariant(), Style = (Style)FindResource("SectionHeader"), VerticalAlignment = VerticalAlignment.Center });
        return row;
    }

    private TextBlock PopoverBig(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 22, FontWeight = FontWeights.Bold, FontFamily = (FontFamily)FindResource("DisplayFont"), VerticalAlignment = VerticalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        return t;
    }

    // A title-bar pill's popover offset: its top 6 px below the title bar's bottom edge, not the pill's.
    private double BelowTitleBar(FrameworkElement pill) => TitleBar.ActualHeight - pill.TranslatePoint(new Point(0, pill.ActualHeight), TitleBar).Y + 6;

    // A popover row, a line above it: the name and a muted hint on the left, the control on the right.
    // form: Model settings' look instead (the name, the control under it, the hint, no line).
    private TextBlock PopoverRow(StackPanel rows, FrameworkElement control, string name, string hint, bool form = false)
    {
        var hintText = new TextBlock { FontSize = form ? 10.5 : 11.5, TextWrapping = TextWrapping.Wrap, Text = hint, Margin = new Thickness(0, 3, 0, 0) };
        hintText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        if (control is ComboBox)
        {
            control.SetResourceReference(Control.BackgroundProperty, "Field");
            control.SetResourceReference(Control.BorderBrushProperty, "Border");
        }
        if (form)
        {
            (control.Margin, control.HorizontalAlignment) = (new Thickness(0, 4, 0, 0), HorizontalAlignment.Left);
            if (control is ComboBox)
                (control.MinWidth, control.MaxWidth, control.Width) = (0, double.PositiveInfinity, 260);
            rows.Children.Add(new StackPanel { Margin = new Thickness(0, 10, 0, 0), Children = { new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, FontSize = 12 }, control, hintText } });
            return hintText;
        }
        DockPanel.SetDock(control, Dock.Right);
        rows.Children.Add(PopoverLine());
        rows.Children.Add(new DockPanel
        {
            Children = { control, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { PopoverHeadline(name), hintText } } },
        });
        return hintText;
    }

    // A sub-header over the rows after it (the popovers' Engine), a line above it; form: Model settings' line across the card and
    // header (a TextBlock). The header returned.
    private FrameworkElement PopoverSection(StackPanel rows, string name, bool form = false)
    {
        if (!form)
        {
            rows.Children.Add(PopoverLine());
            rows.Children.Add(PopoverHeadline(name));
            return (FrameworkElement)rows.Children[^1];
        }
        var line = new Border { Height = 1, Margin = new Thickness(-20, 16, -20, 18) };
        line.SetResourceReference(Border.BackgroundProperty, "Border");
        var header = new TextBlock { Text = name.ToUpperInvariant(), Style = (Style)FindResource("SectionHeader") };
        rows.Children.Add(line);
        rows.Children.Add(header);
        return header;
    }

    // Model settings' engine rows (form): the rows from `from` on moved into columns FormColumn wide, at most `max` across and
    // left-aligned, fewer as the card narrows (a hidden row takes no cell).
    private const double FormColumn = 330;
    private static void FormColumns(StackPanel body, int from, int max)
    {
        var wrap = new WrapPanel { Tag = "Engine form columns", ItemWidth = FormColumn, MaxWidth = FormColumn * max, HorizontalAlignment = HorizontalAlignment.Left };
        while (body.Children.Count > from)
        {
            var row = body.Children[from];
            body.Children.RemoveAt(from);
            if (row is FrameworkElement f)
                f.Margin = new Thickness(f.Margin.Left, f.Margin.Top, 24, f.Margin.Bottom);
            wrap.Children.Add(row);
        }
        body.Children.Add(wrap);
    }

    // A toggle row whose hint says what on and off mean.
    private ToggleButton PopoverToggle(StackPanel rows, string name, string on, string off, bool value, bool form = false) =>
        PopoverToggleRow(rows, name, on, off, value, form).Toggle;

    // The toggle and its hint line, for a row that sometimes says something else (Basalt's Vision on a pack without a projector).
    private (ToggleButton Toggle, TextBlock Hint) PopoverToggleRow(StackPanel rows, string name, string on, string off, bool value, bool form = false)
    {
        var toggle = new ToggleButton { Style = (Style)FindResource("ToggleSwitch"), IsChecked = value, Tag = name, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        AutomationProperties.SetName(toggle, name);
        var hint = PopoverRow(rows, toggle, name, "", form);
        void Show() => hint.Text = toggle.IsChecked == true ? on : off;
        toggle.Checked += (_, _) => Show();
        toggle.Unchecked += (_, _) => Show();
        Show();
        return (toggle, hint);
    }

    // The Context row (sizes: Strata.Contexts unless given), the saved size selected: a slider locking to each size (a tick at
    // each), the size large at the right. The returned dropdown, hidden, holds the choice: the slider moves its selection, so
    // the start, the presets and the smokes read and set it as before.
    private ComboBox PopoverContext(StackPanel rows, int selected, int[]? sizes = null, bool form = false)
    {
        sizes ??= Strata.Contexts;
        var context = new ComboBox { Tag = "Context", Visibility = Visibility.Collapsed };
        AutomationProperties.SetName(context, "Context");
        foreach (var size in sizes)
            context.Items.Add(new ComboBoxItem { Content = $"{size / 1024}k", Tag = size, IsSelected = size == selected });
        if (context.SelectedIndex < 0)
            context.SelectedIndex = 0;
        var slider = new Slider { Tag = "Context slider", Minimum = 0, Maximum = sizes.Length - 1, TickFrequency = 1, IsSnapToTickEnabled = true,
            TickPlacement = TickPlacement.BottomRight, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetName(slider, "Context");
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        TextBox? tokens = null;
        if (form)
        {
            // Model settings: any size, as the agent's own Context length: the slider in 1,024 steps up to the largest size, the box
            // any number up to it. A size off the list gets its own entry in the dropdown (one at a time), so Shown and Wire read it as before.
            (slider.Minimum, slider.Maximum, slider.TickFrequency, slider.TickPlacement, slider.SmallChange, slider.LargeChange) = (1024, sizes[^1], 1024, TickPlacement.None, 1024, 8192);
            ComboBoxItem? own = null;
            var syncing = false;
            void Pick(int size)
            {
                var item = context.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i != own && (int)i.Tag == size);
                var old = own;
                if (item is null)
                    context.Items.Add(item = own = new ComboBoxItem { Content = size.ToString("N0", inv), Tag = size });
                else
                    own = null;
                context.SelectedItem = item;
                if (old is not null && old != item)
                    context.Items.Remove(old);
            }
            if (selected > 0 && !sizes.Contains(selected))
                Pick(selected);
            var box = tokens = new TextBox { Tag = "Context tokens", Width = 90, Height = 26, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 8, 0) };
            AutomationProperties.SetName(box, "Context tokens");
            void FromChoice()
            {
                syncing = true;
                var size = (int)((ComboBoxItem)context.SelectedItem).Tag;
                slider.Value = size;
                box.Text = size.ToString(inv);
                syncing = false;
            }
            context.SelectionChanged += (_, _) => FromChoice();
            slider.ValueChanged += (_, e) =>
            {
                if (!syncing)
                    Pick((int)Math.Round(e.NewValue));
            };
            void FromBox()
            {
                if (int.TryParse(box.Text.Trim(), System.Globalization.NumberStyles.Integer, inv, out var n) && n >= 1024)
                    Pick(Math.Min(n, sizes[^1]));
                else
                    FromChoice();
            }
            box.LostFocus += (_, _) => FromBox();
            box.KeyDown += (_, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter)
                    FromBox();
            };
            FromChoice();
        }
        else
            slider.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty, new System.Windows.Data.Binding(nameof(ComboBox.SelectedIndex)) { Source = context, Mode = System.Windows.Data.BindingMode.TwoWay });
        var value = PopoverBig("");
        void Show() => value.Text = (int)((ComboBoxItem)context.SelectedItem).Tag is var n && form ? n.ToString("N0", inv) : $"{n / 1024}K";
        context.SelectionChanged += (_, _) => Show();
        Show();
        TextBlock End(string text)
        {
            var t = new TextBlock { Text = text, FontSize = form ? 10.5 : 11.5, Margin = new Thickness(0, 2, 0, 0) };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            return t;
        }
        var last = End(form ? sizes[^1].ToString("N0", inv) : $"{sizes[^1] / 1024}K");
        DockPanel.SetDock(last, Dock.Right);
        var hint = End("How much text it remembers. More leaves less graphics memory for experts, so answers can be slower");
        hint.TextWrapping = TextWrapping.Wrap;
        var head = PopoverHeadline("Context", value);
        if (form) // the name as Model settings' row labels
        {
            head.Children.RemoveAt(head.Children.Count - 1);
            head.Children.Add(new TextBlock { Text = "Context", FontWeight = FontWeights.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        }
        else
            rows.Children.Add(PopoverLine());
        var row = new StackPanel { Margin = new Thickness(0, form ? 10 : 0, 0, 0), Children = { head, hint, slider, new DockPanel { Children = { last, End(form ? "1,024" : $"{sizes[0] / 1024}K") } }, context } };
        if (tokens is not null) // the box at the right, as the agent's own "tokens configured"
        {
            var configured = End("tokens configured");
            (configured.VerticalAlignment, configured.Margin) = (VerticalAlignment.Center, new Thickness(0, 0, 8, 0));
            tokens.SetResourceReference(Control.BackgroundProperty, "Field");
            tokens.SetResourceReference(Control.BorderBrushProperty, "Border");
            row.Children.Insert(1, new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 0, 0), Children = { configured, tokens } });
        }
        rows.Children.Add(row);
        return context;
    }

    // A preset's group: its name's part before " | ", or all of it.
    private static string PresetGroup(string name) => name.Split(" | ", 2)[0];

    // The Preset row ("Custom", then one entry per group) and under it, while a group is picked, the Context Preset slider over
    // its presets by context, its end sizes below. Moving it applies that preset (apply); the named one is picked to start with.
    // ByHand, wired to the controls a preset sets, goes back to Custom. delete: a Delete under the slider (null: none).
    private (Func<T?> Chosen, Action ByHand) PopoverPresets<T>(StackPanel rows, IEnumerable<T> presets, Func<T, string> nameOf, Func<T, int> contextOf,
        string selected, string hint, Action<T> apply, Action<T>? delete, Func<IEnumerable<T>, string>? tip = null) where T : class
    {
        string SizeOf(T p) => nameOf(p).Split(" | ", 2) is [_, var size] ? size : $"{contextOf(p) / 1024}K";
        TextBlock End()
        {
            var t = new TextBlock { FontSize = 11.5 };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            return t;
        }
        var box = new ComboBox { Tag = "Preset", MinWidth = 140, MaxWidth = 190, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        AutomationProperties.SetName(box, "Preset");
        box.Items.Add(new ComboBoxItem { Content = "Custom" });
        foreach (var g in presets.GroupBy(p => PresetGroup(nameOf(p))))
            box.Items.Add(new ComboBoxItem { Content = g.Key, Tag = g.OrderBy(contextOf).ToList(), ToolTip = tip?.Invoke(g) });
        PopoverRow(rows, box, "Preset", hint);
        var sizes = new Slider { Tag = "Context Preset", Minimum = 0, TickFrequency = 1, IsSnapToTickEnabled = true, TickPlacement = TickPlacement.BottomRight, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetName(sizes, "Context Preset");
        var (value, first, last) = (PopoverBig(""), End(), End());
        DockPanel.SetDock(last, Dock.Right);
        var sizeRow = new StackPanel { Visibility = Visibility.Collapsed, Children = { PopoverLine(), PopoverHeadline("Context Preset", value), sizes, new DockPanel { Children = { last, first } } } };
        rows.Children.Add(sizeRow);
        T? Chosen() => (box.SelectedItem as ComboBoxItem)?.Tag is List<T> g ? g[(int)sizes.Value] : null;
        if (delete is not null)
        {
            var remove = new Button { Content = "Delete", Tag = "Delete preset", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(10, 3, 10, 3),
                HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
            AutomationProperties.SetName(remove, "Delete preset");
            remove.Click += (_, _) => { if (Chosen() is { } p) delete(p); };
            sizeRow.Children.Add(remove);
        }
        var applying = false;
        void Apply()
        {
            if (Chosen() is not { } p)
                return;
            value.Text = SizeOf(p);
            applying = true;
            apply(p);
            applying = false;
        }
        // A group picked: its sizes on the slider, at the named preset when it is one of them.
        box.SelectionChanged += (_, _) =>
        {
            var g = (box.SelectedItem as ComboBoxItem)?.Tag as List<T>;
            sizeRow.Visibility = g is null ? Visibility.Collapsed : Visibility.Visible;
            if (g is null)
                return;
            sizes.Maximum = g.Count - 1;
            sizes.IsEnabled = g.Count > 1;
            (first.Text, last.Text) = (SizeOf(g[0]), g.Count > 1 ? SizeOf(g[^1]) : "");
            sizes.Value = Math.Max(0, g.FindIndex(p => nameOf(p) == selected));
            Apply();
        };
        sizes.ValueChanged += (_, _) => Apply();
        box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is List<T> g && g.Any(p => nameOf(p) == selected)) ?? box.Items[0];
        return (Chosen, () => { if (!applying) box.SelectedIndex = 0; });
    }

    // "Save as preset…" left of the popover's Start, on its row.
    private Button PopoverSaveBeside(Button start)
    {
        var save = new Button { Content = "Save as preset…", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(0, 0, 8, 0) };
        AutomationProperties.SetName(save, "Save as preset");
        var rows = (Panel)start.Parent;
        rows.Children.Remove(start);
        rows.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { save, start } });
        return save;
    }

    // Save as preset…'s name, def offered; a name taken is replaced only when that is confirmed. null: cancelled.
    private string? PopoverPresetName(Popup popover, string def, IEnumerable<string> taken)
    {
        if (PopoverAsk(popover, "Save preset", "Name this preset. Names sharing the part before \" | \" are one Preset entry, their sizes on its slider.", "Save", def)?.Trim() is not { Length: > 0 } name)
            return null;
        return !taken.Contains(name) || PopoverAsk(popover, "Replace preset", $"Replace the preset {name}?", "Replace") is not null ? name : null;
    }

    // A question over an open popover: it stays open meanwhile (the dialog taking the focus would close it, dismissing its start).
    private string? PopoverAsk(Popup popover, string title, string message, string ok, string? input = null)
    {
        popover.StaysOpen = true;
        try { return SidebarAsk(title, message, ok, input); }
        finally { popover.StaysOpen = false; }
    }

    // The primary PC: the other models leave the GPU (as Unload all), then Strata starts as dist/Strata.bat starts it (headless);
    // it polls until ready. The error or null.
    private async Task<string?> StrataStartHereAsync(bool vision, bool projection, int? context = null, IReadOnlyDictionary<string, string>? engine = null, string? model = null)
    {
        if (_strataState != "off")
            return null;
        await EndWarmVideoAsync(); // a ComfyUI kept open after a video
        if (Strata.Updating) // the updates window's Strata update (Strata.RunAsync refuses the launch too)
            return Strata.UpdatingMessage;
        var gen = ++_strataGen;
        (_strataState, _strataError, _strataSince, _strataDown, _strataLaunch) = ("starting", "", DateTime.Now, 0, null);
        RefreshStrata();
        UnloadLocalModels();
        await UnloadSharedChatModelsAsync(CancellationToken.None);
        await BasaltMakeWayAsync("Strata");
        var (code, output) = _settings.StrataPreset.Trim().Length > 0 ? (0, "") : await StrataRunAsync("launch", "--list-presets", "--output", "json");
        if (Strata.Preset(_settings.StrataPreset, output) is not { } preset)
            return code != 0 ? Strata.Message(output) ?? $"strata exited with code {code}" : "no Strata launch preset found (strata launch --list-presets)";
        if (gen != _strataGen)
            return null; // stopped meanwhile
        var size = context is { } c && c >= 1024 && c <= Strata.Contexts[^1] ? c : _settings.StrataContext; // the agent's or a connected PC's choice, else this PC's
        var launch = StrataRunAsync(Strata.LaunchArgs(StrataCommand, preset, vision, projection, size, _settings.StrataProjectionFile, engine ?? _settings.StrataEngine, model ?? _settings.StrataModel));
        (_strataLaunch, _strataContextSize) = (Strata.Launch, size); // before the StartTimeout wait: the polls meanwhile know a launch is at work
        (code, output) = await launch;
        if (gen != _strataGen)
            return null;
        if (code is not (0 or Strata.StillLoading))
            return Strata.Message(output) ?? $"strata exited with code {code}";
        Log($"Strata starting (preset {preset}, vision {(vision ? "cpu" : "off")}, projection {(projection ? "on" : "off")}, context {size / 1024}k)");
        return null;
    }

    // `launch --stop`; when launch runs nothing and no launch from here is at work (it may not be listed yet), the runtime of the
    // profile setting (or the first profile): one started another way.
    private async Task<string?> StrataStopHereAsync()
    {
        var fromHere = _strataLaunch is { IsCompleted: false };
        _strataGen++;
        (_strataState, _strataLaunch) = ("off", null);
        RefreshStrata();
        var (code, output) = !fromHere && Strata.Running((await StrataRunAsync("launch", "--status", "--output", "json")).Output) is []
            ? await StrataRunAsync("runtime", "stop", "--profile", await StrataProfileAsync() ?? "", "--json")
            : await StrataRunAsync("launch", "--stop");
        Log("Strata stopped" + (code == 0 ? "" : $" (exit code {code})"));
        return code == 0 ? null : Strata.Message(output) ?? $"strata exited with code {code}";
    }

    // Strata makes way for another model on this GPU (the primary only: a connected PC's own models use its own GPU). Any thread.
    // Done when the stop is, or after Strata.MakeWayBound: a stuck stop never holds a load (or another PC's chat) for longer.
    private async Task StrataMakeWayAsync(string why)
    {
        if (_settings.ShareHost.Length > 0 || _strataState == "off")
            return;
        var stop = Dispatcher.InvokeAsync(async () =>
        {
            if (_strataState == "off")
                return;
            Log($"Strata stopped to make room for {why}");
            await StrataStopHereAsync();
        }).Task.Unwrap();
        if (await Task.WhenAny(stop, Task.Delay(Strata.MakeWayBound)) != stop)
            Dispatcher.Invoke(() => Log($"Strata had not stopped after {Strata.MakeWayBound.TotalSeconds:0} s; {why} goes ahead"));
    }

    // Unload all on the primary PC: Strata as the button knows it (StrataMakeWayAsync), then any launch Strata still lists
    // (`launch --stop`: one started from dist/Strata.bat, Strata's app or the command line), then any Strata engine process
    // still running, ended (Strata.Leftovers). A connected PC: nothing here (its Unload all asks the primary). Any thread.
    private async Task StrataSweepAsync(string why)
    {
        if (_settings.ShareHost.Length > 0)
            return;
        await StrataMakeWayAsync(why);
        if (Strata.Running((await StrataRunAsync("launch", "--status", "--output", "json")).Output) is [_, ..])
            await StrataRunAsync("launch", "--stop");
        var left = Strata.Leftovers();
        foreach (var (pid, _) in left)
            Strata.Kill(pid);
        await Dispatcher.InvokeAsync(() =>
        {
            if (left.Count > 0)
                Log($"{why}: ended {left.Count} Strata process(es) still running ({string.Join(", ", left.Select(l => $"{l.Name} {l.Pid}"))})");
            (_restoreStrata, _restoreShared) = (null, null); // Unload all: nothing comes back after a picture
            if (_strataState != "off")
            {
                _strataGen++;
                (_strataState, _strataLaunch) = ("off", null);
                RefreshStrata();
            }
        });
    }

    // Whether role runs on a local model: a remote API worker (Flash Next Fast, which is Strata itself) never makes Strata leave.
    private bool LocalWorker(string role)
    {
        if (IsClaude(role))
            return false; // a Claude writer: nothing of it is on this GPU
        if (StartOf(role) is not null)
            return false; // Start with Basalt/Strata: that server, not its own local model
        if (CardFor(role) is { IsCustom: true } card)
            return LauncherLogic.RunsHere(card.Config, _settings.ShareHost, OwnModel).Remote is null;
        try
        {
            var path = ActiveConfigPath();
            return !File.Exists(path) || !LauncherLogic.IsRemote(JsonNode.Parse(File.ReadAllText(path))?["roles"]?[ConfigRole(role)]);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return true; }
    }

    // ---- the share: GET /share/strata = the state, POST {"action":"start"|"stop"} (on the primary PC)

    private string StrataJson() => JsonSerializer.Serialize(new { state = _strataState, error = _strataError, model = _strataModel, models = _strataModels.Select(m => new { id = m.Value, name = m.Name }) });

    private async Task<ImageShare.Response> ServeStrataAsync(ImageShare.Request request)
    {
        if (request.Method == "GET")
            return new(200, await Dispatcher.InvokeAsync(StrataJson));
        string? action = null;
        bool? vision = null, projection = null; // the connected PC's choices; missing = this PC's last ones
        int? context = null;
        Dictionary<string, string>? engine = null; // its engine rows (Strata.LaunchArgs passes only listed values)
        string? model = null; // its Model row (Strata.LaunchArgs passes only a Strata.IsModel value)
        try
        {
            var body = JsonNode.Parse(Encoding.UTF8.GetString(request.Body));
            (action, vision, projection, context) = ((string?)body?["action"], (bool?)body?["vision"], (bool?)body?["projection"], (int?)body?["context"]);
            engine = (body?["engine"] as JsonObject)?.ToDictionary(e => e.Key, e => (string?)e.Value ?? "");
            model = (string?)body?["model"];
        }
        catch (Exception x) when (x is JsonException or InvalidOperationException or FormatException) { action = null; }
        if (action is not ("start" or "stop"))
            return ImageShare.Error(400, "The body is not {\"action\":\"start\"|\"stop\"}");
        return await await Dispatcher.InvokeAsync(async () =>
        {
            var error = action == "start" ? await StrataStartHereAsync(vision ?? _settings.StrataVision, projection ?? _settings.StrataProjection, context, engine, model) : await StrataStopHereAsync();
            if (error is not null)
            {
                StrataFailed(error);
                return ImageShare.Error(500, error);
            }
            return new ImageShare.Response(200, StrataJson());
        });
    }

    private (int Port, string Key) StrataUpstream() => (_strataPort, ApiKeys.Get(Strata.KeyEnv) ?? "");

    // A connected PC's call to the primary's /share/strata; InvalidOperationException with the message when it fails.
    private async Task<string> StrataShareAsync(HttpMethod method, object? payload)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        using var request = new HttpRequestMessage(method, ModelShare.ImagesUrl(_settings.ShareHost) + Strata.SharePath);
        if (payload is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        request.Headers.Authorization = new("Bearer", Environment.GetEnvironmentVariable(ModelShare.KeyEnv) ?? "");
        try
        {
            using var response = await http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            return response.IsSuccessStatusCode ? body : throw new InvalidOperationException(ImageShare.ErrorText((int)response.StatusCode, body));
        }
        catch (Exception x) when (x is HttpRequestException or TaskCanceledException) { throw new InvalidOperationException(ImageShare.CannotReach, x); }
    }

    private void StrataFromPrimary(string json)
    {
        JsonNode? reply = null;
        try { reply = JsonNode.Parse(json); }
        catch (JsonException) { }
        var (was, state) = (_strataState, (string?)reply?["state"] is "starting" or "running" ? (string)reply!["state"]! : "off");
        if (state == "starting" && was != "starting")
            _strataSince = DateTime.Now;
        _strataState = state;
        _strataModel = (string?)reply?["model"] is { Length: > 0 } m ? m : _strataModel;
        if (reply?["models"] is JsonArray models) // the primary's installed models, for this PC's Model row
            StrataModelsIn(models.Select(r => (Value: (string?)r?["id"] ?? "", Name: (string?)r?["name"] ?? "")).Where(r => Strata.IsModel(r.Value)).ToList());
        RefreshStrata();
        if (was == "starting" && state == "running")
            Toast("Strata is ready on the primary PC");
        else if (was == "starting" && state == "off" && (string?)reply?["error"] is { Length: > 0 } error)
            Toast("Strata: " + error, "#FF667A");
    }

    private RoleCard? FindStrataWorker() =>
        _cards.FirstOrDefault(c => c.IsCustom && c.Config.Remote is { BaseUrl: var url } && StrataUrl(url))
        ?? _cards.FirstOrDefault(c => c.IsCustom && c.Title.Equals(Strata.WorkerTitle, StringComparison.OrdinalIgnoreCase));

    // A custom worker goes to Strata: here, or on a connected PC through the primary's share. One already pointing at Strata
    // (whatever its name: the user may have renamed it, say "Qwen 3.8 Flash Next") is the one; "Flash Next Fast" is made only
    // when none does. Its other settings (timeout, limits) stay.
    // Null when there is none and the user removed it (RemovedEngineWorkers): not made again.
    private RoleCard? EnsureStrataWorker()
    {
        var card = FindStrataWorker();
        if (card is null && _settings.RemovedEngineWorkers.Contains("strata"))
            return null;
        card ??= NewEngineWorker(Strata.WorkerTitle);
        var (url, key) = _settings.ShareHost.Length > 0 ? (ModelShare.ImagesUrl(_settings.ShareHost) + Strata.Prefix.TrimEnd('/'), ModelShare.KeyEnv)
            : ($"http://127.0.0.1:{_strataPort}/v1", Strata.KeyEnv);
        var remote = card.Config.Remote is { } r ? r with { BaseUrl = url, Model = _strataModel, KeyEnv = key } : new LauncherLogic.RemoteRole(url, _strataModel, key, "600");
        if (card.Config.Remote == remote)
            return card;
        SetCustomRemote(card, remote); // exempt from the worker lock on purpose: Strata's worker follows the model Strata runs
        SyncCustomWorkers();
        SaveWorkers();
        Log($"{card.Title}: Strata at {remote.BaseUrl}");
        return card;
    }

    // The app ships with a Strata worker and a Basalt worker: at start each is made when none points at its engine and this PC
    // (or the primary, on a connected PC) has the engine. A user's renamed or edited one is left as it is.
    private void EnsureEngineWorkers()
    {
        if (NoStrataWatch || NoBasaltWatch)
            return; // a smoke: its own workers
        var connected = _settings.ShareHost.Length > 0;
        if (FindStrataWorker() is null && (connected || File.Exists(StrataCommand)))
            EnsureStrataWorker();
        if (FindBasaltWorker() is null && (connected || Basalt.FindPacks(BasaltModelsDir).Count > 0))
            EnsureBasaltWorker();
    }

    private RoleCard NewEngineWorker(string title)
    {
        var card = AddCustomWorker(select: false);
        card.Title = title;
        if (!_settings.ChatCards.Contains(card.Role))
            _settings.ChatCards.Add(card.Role); // shown in Chat's picker too
        return card;
    }

    // Strata or Basalt started from its pill: its worker becomes the target in Chat and Code (the open Code conversation too, unless
    // a reply is running), shown in Chat if it was not.
    private void SelectEngineWorker(RoleCard? card)
    {
        if (card is null) // removed by the user: the server starts, Chat and Code keep their worker
            return;
        if (!_settings.ChatCards.Contains(card.Role))
            _settings.ChatCards.Add(card.Role);
        (_settings.ChatWorker, _settings.CodeTalkWorker) = (card.Role, card.Role);
        if (_codeConv is { } conv && !_chatBusy && conv.Worker != card.Role)
        {
            conv.Worker = card.Role;
            StoreDo(() => _store.Save(conv));
        }
        _settings.Save();
        RefreshCardVisibility();
        RefreshChatTarget();
    }

    // ---- --strata-smoke (App.xaml.cs): the off-screen window with a fake Strata CLI and a fake primary PC; nothing real starts.

    internal async Task<bool> StrataSmoke()
    {
        await Task.Delay(300);
        bool Fail(string why) { Console.Error.WriteLine("strata-smoke: " + why); return false; }
        _dialogsQuiet = true;
        const string cmd = @"X:\Smoke\terminal\current\bin\strata.cmd"; // a fixed path: the launch's argv is known
        (_settings.StrataCommand, _settings.StrataDataDir, _settings.StrataPreset, _settings.StrataProfile) = (cmd, "", "", "");
        const string off = " --set control-vector-scaled=off --set control-vector-layer-range=off --set cvec-mode=off --set cvec-dir=off --restart --no-tui";
        const string on = @" --set control-vector-scaled=X:\Smoke\terminal\current\data\experimental-speed-projection\Qwen3.8-Flash-Next-experimental-speed-projection.gguf:1.0"
            + " --set control-vector-layer-range=4-44 --set cvec-mode=project --set cvec-dir=per-layer --restart --no-tui";
        var calls = new List<string>();
        var (fakeState, launchEnv) = ("stopped", "");
        var (launched, hangPresets, stopDelay, stopDone, launchCancelled) = (false, false, 0, false, false);
        var quietLaunch = false; // set: `launch --preset` leaves Strata stopped and unlisted (still stopping the old server)
        TaskCompletionSource? hangLaunch = null; // set: `launch --preset` answers only when it completes, as a 10-30 minute load
        (Strata.ShortTimeout, Strata.StopTimeout, Strata.StartTimeout, Strata.MakeWayBound) = (TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4));
        Strata.Runner = async (command, dataDir, args, ct) =>
        {
            lock (calls)
                calls.Add(string.Join(' ', args));
            switch (args)
            {
                case ["profile", "list"]:
                    return (0, "smoke-profile  0000\n");
                case ["models", "list", ..]:
                    return (0, """{"ok": true, "models": [{"id": "iq3_xxs", "name": "qwen3.8-flash-next-iq3_xxs", "component_status": "present"}, {"id": "swift-iq3_xxs", "name": "swift-1.5-iq3_xxs", "component_status": "present"}, {"id": "iq3_s", "component_status": "missing_or_invalid"}]}""");
                case ["launch", "--list-presets", ..]:
                    if (hangPresets)
                        await new TaskCompletionSource().Task; // never answers, and never looks at its cancel
                    return (0, """{"ok": true, "presets": [{"name": "Office"}, {"name": "Best Speed"}]}""");
                case ["launch", "--status", ..]:
                    return (0, launched && fakeState != "stopped" ? """{"ok": true, "running": [{"name": "best-speed", "profile": "launch-best-speed", "state": "starting"}]}""" : """{"ok": true, "running": []}""");
                case ["launch", "--preset", ..]:
                    launchEnv = command + "|" + dataDir;
                    if (!quietLaunch)
                        (launched, fakeState) = (true, "loading");
                    ct.Register(() => launchCancelled = true); // a kill would take the server with it
                    if (hangLaunch is { } loading)
                        await loading.Task;
                    return (0, "");
                case ["launch", "--stop"] or ["runtime", "stop", ..]:
                    stopDone = false;
                    await Task.Delay(stopDelay);
                    (fakeState, launched, stopDone) = ("stopped", false, true);
                    return (0, """{"ok": true}""");
                case ["runtime", "status", ..]:
                    return fakeState == "stopped" ? (3, """{"ok": false, "error": {"code": 3, "message": "not running"}}""")
                        : fakeState == "failed" ? (3, """{"ok": false, "error": {"code": 3, "message": "smoke load failed"}}""")
                        : (0, $$"""{"ok": true, "state": "{{fakeState}}", "generation_ready": {{(fakeState == "ready" ? "true" : "false")}}, "api_url": "http://127.0.0.1:1"}""");
                default:
                    return (0, """{"ok": true}""");
            }
        };
        int Count(string start) { lock (calls) return calls.Count(c => c.StartsWith(start)); }
        bool Saw(string start) { lock (calls) return calls.Any(c => c.StartsWith(start)); }
        string Calls() { lock (calls) return string.Join("|", calls); }
        void Clear() { lock (calls) calls.Clear(); }
        async Task<bool> Until(Func<bool> done)
        {
            for (var i = 0; i < 100 && !done(); i++)
                await Task.Delay(100);
            return done();
        }
        // Answers the pill's popover the next press opens: the toggles (null = as shown), then Start or a dismissal. What it showed,
        // or null when no popover opened.
        Task<(bool Vision, bool Projection)?> Answer(bool start, bool? vision = null, bool? projection = null, int? context = null) => Dispatcher.InvokeAsync(async () =>
        {
            for (var i = 0; i < 100; i++)
            {
                if (_strataPopover is { IsOpen: true, Child: var dialog }
                    && SmokeFind<ToggleButton>(dialog, t => "Vision".Equals(t.Tag)) is { } v && SmokeFind<ToggleButton>(dialog, t => "Projection".Equals(t.Tag)) is { } p)
                {
                    (bool, bool) shown = (v.IsChecked == true, p.IsChecked == true);
                    v.IsChecked = vision ?? shown.Item1;
                    p.IsChecked = projection ?? shown.Item2;
                    if (context is { } size && SmokeFind<ComboBox>(dialog, c => "Context".Equals(c.Tag)) is { } box)
                        box.SelectedItem = box.Items.OfType<ComboBoxItem>().First(i => (int)i.Tag == size);
                    if (start)
                        SmokeClick(SmokeFind<Button>(dialog, b => b.Content as string == "Start")!);
                    else
                        _strataPopover.IsOpen = false; // clicked away
                    return ((bool, bool)?)shown;
                }
                await Task.Delay(50);
            }
            return null;
        }).Task.Unwrap();
        async Task<(bool Vision, bool Projection)?> PressStart(bool start, bool? vision = null, bool? projection = null, int? context = null)
        {
            var answer = Answer(start, vision, projection, context);
            await StrataPressAsync();
            return await answer;
        }
        async Task<string?> Running()
        {
            fakeState = "loading";
            await StrataStartHereAsync(true, true);
            fakeState = "ready";
            if (!await Until(() => _strataState == "running"))
                return "Strata never came up";
            Clear();
            return null;
        }

        string Pill() => AutomationProperties.GetName(StrataPill);
        // The primary PC: the pill starts grey "Strata"; a press opens the popover with Vision, Projection and Context; a dismissal
        // starts nothing; Start launches with the popover's choices (shown from the saved ones) and saves them; starting (amber,
        // clock) -> running (green) -> the popover's Stop.
        if (StrataText.Text != "Strata" || StrataDot.Fill != StrataGrey || Pill() != "Strata: off")
            return Fail($"the pill starts as \"{StrataText.Text}\" ({Pill()})");
        SmokeClick(StrataPill);
        if (_strataPopover is not { IsOpen: true, Child: var offCard } || SmokeFind<ToggleButton>(offCard, t => "Vision".Equals(t.Tag)) is null
            || SmokeFind<ToggleButton>(offCard, t => "Projection".Equals(t.Tag)) is null || SmokeFind<ComboBox>(offCard, c => "Context".Equals(c.Tag)) is null
            || SmokeFind<Button>(offCard, b => b.Content as string == "Start") is null)
            return Fail("the pill's press while off did not open the popover with Vision, Projection, Context and Start");
        // Model (Preset default, then the installed models by plain name, once `models list` is in) under Preset; the Engine rows
        // in two columns of a wider card.
        if (!await Until(() => SmokeFind<ComboBox>(offCard, c => "Model".Equals(c.Tag)) is { Items.Count: 3 })
            || SmokeFind<ComboBox>(offCard, c => "Model".Equals(c.Tag)) is not { SelectedIndex: 0 } modelRow
            || string.Join("|", modelRow.Items.OfType<ComboBoxItem>().Select(i => $"{i.Tag}={i.Content}")) != "=Preset default|iq3_xxs=Qwen3.8-Flash-Next IQ3_XXS|swift/iq3_xxs=Swift 1.5 IQ3_XXS"
            || SmokeFind<Grid>(offCard, g => "Engine columns".Equals(g.Tag)) is not { ColumnDefinitions.Count: 2 } engineColumns
            || engineColumns.Children.OfType<StackPanel>().Count(c => Grid.GetColumn(c) == 1) != Strata.EngineOptions.Length / 2
            || SmokeFind<ComboBox>(engineColumns, c => "KV".Equals(c.Tag)) is null || ((Border)offCard).Width != 640)
            return Fail("the popover does not show Model with the installed models and the Engine rows in two columns");
        _strataPopover.IsOpen = false;
        (_settings.StrataVision, _settings.StrataProjection, _settings.StrataContext) = (true, true, Strata.Contexts[0]);
        if (await PressStart(false, false, false) is not (true, true) || Calls().Split('|').Any(c => c.Length > 0 && !c.StartsWith("models list")) || _strataState != "off" || _settings is not { StrataVision: true, StrataProjection: true })
            return Fail($"Cancel: state {_strataState}, calls [{Calls()}]");
        if (await PressStart(true, projection: false, context: 262144) is not (true, true) || !Saw("launch --preset Best Speed --vision cpu" + off + " --context 262144") || launchEnv != cmd + @"|X:\Smoke"
            || !StrataText.Text.StartsWith("Strata 0:0") || StrataDot.Fill != StrataAmber)
            return Fail($"after Start: \"{StrataText.Text}\", env {launchEnv}, calls [{Calls()}]");
        if (_settings is not { StrataVision: true, StrataProjection: false, StrataContext: 262144 } || AppSettings.Load() is not { StrataVision: true, StrataProjection: false, StrataContext: 262144 })
            return Fail("Start did not save the choices");
        fakeState = "ready";
        if (!await Until(() => Pill() == "Strata: running") || StrataText.Text != "Strata" || StrataDot.Fill != StrataGreen)
            return Fail($"never running: \"{StrataText.Text}\" ({Pill()})");
        Clear();
        SmokeClick(StrataPill);
        if (_strataPopover is not { IsOpen: true, Child: var runCard } || SmokeFind<TextBlock>(runCard, t => t.Text == _strataModel) is null
            || SmokeFind<TextBlock>(runCard, t => t.Text.Contains("Context 256k")) is null || SmokeFind<Button>(runCard, b => b.Content as string == "Stop") is not { } stopButton)
            return Fail("the pill's press while running did not open the popover with the model, context and Stop");
        SmokeClick(stopButton);
        if (!await Until(() => Saw("launch --stop")) || Saw("runtime stop") || StrataText.Text != "Strata" || Pill() != "Strata: off" || _strataPopover.IsOpen)
            return Fail($"after the popover's Stop: \"{StrataText.Text}\" ({Pill()}), calls [{Calls()}]");
        if (await PressStart(false) is not (true, false))
            return Fail("the popover did not show the saved choices");

        // StrataStartAsync (the phone's Start): no window; it launches with its choices and saves them.
        Clear();
        var popped = Answer(false); // dismisses a popover, should one open
        await StrataStartAsync(false, true);
        if (await popped is not null || !Saw("launch --preset Best Speed --vision off" + on) || _strataState != "starting"
            || AppSettings.Load() is not { StrataVision: false, StrataProjection: true })
            return Fail($"StrataStartAsync: state {_strataState}, calls [{Calls()}]");
        await StrataStartAsync(true, false); // already starting: nothing starts, nothing is saved
        if (_strataState != "starting" || AppSettings.Load() is not { StrataVision: false, StrataProjection: true })
            return Fail($"StrataStartAsync while starting: state {_strataState}, saved {AppSettings.Load().StrataVision}/{AppSettings.Load().StrataProjection}");
        await StrataPressAsync();
        if (_strataState != "off")
            return Fail("Stop after StrataStartAsync");

        // Strata started another way (launch runs nothing): Stop stops the profile's runtime.
        if (await Running() is { } e0) return Fail(e0);
        launched = false;
        await StrataPressAsync();
        if (!Saw("runtime stop --profile smoke-profile --json") || Saw("launch --stop") || _strataState != "off")
            return Fail($"the runtime stop fallback: calls [{Calls()}]");

        // A hung `launch --list-presets`: it fails at its limit with that message, and the next press works (the gate is free).
        hangPresets = true;
        var answered = Answer(true);
        var press = StrataPressAsync();
        if (await Task.WhenAny(press, Task.Delay(10000)) != press || await answered is null || _strataState != "off" || !_strataError.Contains("did not finish"))
            return Fail($"a hung strata call: done {press.IsCompleted}, state {_strataState}, error \"{_strataError}\"");
        hangPresets = false;
        Clear();
        answered = Answer(true);
        press = StrataPressAsync();
        if (await Task.WhenAny(press, Task.Delay(10000)) != press || await answered is null || !Saw("launch --preset") || _strataState != "starting")
            return Fail($"after a hung call the next start: state {_strataState}, calls [{Calls()}]");

        // Strata stops by itself while starting: its error is toasted within two polls, not after 20 minutes.
        await Until(() => !_strataPolling); // a status call already in flight would answer "loading" and count as a third
        fakeState = "failed";
        Clear();
        if (!await Until(() => _strataState == "off") || !ToastsOf("Strata: smoke load failed").Any() || Count("runtime status") > 2)
            return Fail($"a failed start: state {_strataState}, error \"{_strataError}\", status calls {Count("runtime status")}");

        // A launch still loading (it answers only when the model is ready): the press stops waiting for it, the polls and Stop run
        // meanwhile, and it is never cancelled (a kill would take the server with it).
        hangLaunch = new TaskCompletionSource();
        Clear();
        answered = Answer(true);
        press = StrataPressAsync();
        if (await Task.WhenAny(press, Task.Delay(10000)) != press || await answered is null || !Saw("launch --preset") || _strataState != "starting")
            return Fail($"a loading launch held the start: done {press.IsCompleted}, state {_strataState}, calls [{Calls()}]");
        if (!await Until(() => Saw("runtime status")) || _strataState != "starting")
            return Fail($"no status while the launch loads: state {_strataState}, calls [{Calls()}]");
        Clear();
        press = StrataPressAsync();
        if (await Task.WhenAny(press, Task.Delay(10000)) != press || !Saw("launch --stop") || _strataState != "off")
            return Fail($"Stop while the launch loads: done {press.IsCompleted}, state {_strataState}, calls [{Calls()}]");
        var cancelled = launchCancelled;
        hangLaunch.SetResult();
        hangLaunch = null;
        if (cancelled)
            return Fail("the loading launch was cancelled");

        // `launch --restart` still stopping the old server (launch --status lists nothing, the runtime is stopped) through several
        // polls, all inside the StartTimeout window: the start keeps waiting on the launch, then runs.
        (quietLaunch, hangLaunch, fakeState, launched, Strata.StartTimeout) = (true, new TaskCompletionSource(), "stopped", false, TimeSpan.FromSeconds(10));
        Clear();
        answered = Answer(true);
        press = StrataPressAsync();
        var shownUnlisted = await answered; // the popover answers after the press returns (the window answered inside it)
        for (var i = 0; i < 50 && _strataState == "starting"; i++)
            await Task.Delay(100);
        if (shownUnlisted is null || _strataState != "starting" || Count("launch --status") < 2)
            return Fail($"an unlisted launch failed the start: state {_strataState}, error \"{_strataError}\", calls [{Calls()}]");
        (launched, fakeState) = (true, "ready");
        if (!await Until(() => _strataState == "running"))
            return Fail($"the unlisted launch never ran: state {_strataState}");
        hangLaunch.SetResult();
        if (await Task.WhenAny(press, Task.Delay(10000)) != press)
            return Fail("the start never finished after its launch did");
        await StrataPressAsync();

        // Stop in that window stops the launch (`launch --stop`), never the first profile's runtime.
        (hangLaunch, fakeState, launched, Strata.StartTimeout) = (new TaskCompletionSource(), "stopped", false, TimeSpan.FromSeconds(2));
        Clear();
        answered = Answer(true);
        press = StrataPressAsync();
        if (!await Until(() => Saw("launch --preset")) || await answered is null)
            return Fail("no launch for the stop in the unlisted window");
        Clear();
        await StrataPressAsync();
        if (!Saw("launch --stop") || Saw("runtime stop") || _strataState != "off")
            return Fail($"Stop of an unlisted launch: state {_strataState}, calls [{Calls()}]");
        hangLaunch.SetResult();
        (hangLaunch, quietLaunch) = (null, false);
        if (await Task.WhenAny(press, Task.Delay(10000)) != press)
            return Fail("the stopped start never finished");

        // Unload all stops Strata.
        if (await Running() is { } e1) return Fail(e1);
        UnloadModels_Click(this, new RoutedEventArgs());
        if (!await Until(() => Saw("launch --stop")) || _strataState != "off")
            return Fail("Unload all did not stop Strata");

        // A Flash Next Fast turn (remote) keeps Strata; a local worker's turn and an image server's start stop it.
        var flash = new RoleCard("cw-smoke-flash", Strata.WorkerTitle, custom: true)
            { Config = new WorkerSetting { Id = "cw-smoke-flash", Title = Strata.WorkerTitle, Custom = true, Remote = new LauncherLogic.RemoteRole("http://127.0.0.1:8080/v1", Strata.DefaultModel, Strata.KeyEnv, "600") } };
        var local = new RoleCard("cw-smoke-local", "Smoke local", custom: true) { Config = new WorkerSetting { Id = "cw-smoke-local", Title = "Smoke local", Custom = true } };
        _cards.Add(flash);
        _cards.Add(local);
        try
        {
            if (await Running() is { } e2) return Fail(e2);
            FreeGpuForChat(flash.Role);
            await Task.Delay(300);
            if (Saw("launch --stop") || _strataState != "running")
                return Fail("a Flash Next Fast turn stopped Strata");
            // the pill shows the speed of the last reply on a Strata worker; a local worker's reply leaves it
            StrataReply(flash.Role, 41.2);
            StrataReply(local.Role, 99);
            if (StrataText.Text != "Strata 41 tok/s" || Pill() != "Strata: running, 41 tok/s")
                return Fail($"the pill after a Flash Next Fast reply: \"{StrataText.Text}\" ({Pill()})");
            FreeGpuForChat(local.Role);
            if (!await Until(() => Saw("launch --stop")) || _strataState != "off")
                return Fail("a local worker's turn did not stop Strata");
            if (await Running() is { } e3) return Fail(e3);
            try { await StartImageServerAsync([], CancellationToken.None); }
            catch (Exception) { } // no sd-server in the smoke's data folder: only the make-way before it matters
            if (!Saw("launch --stop") || _strataState != "off")
                return Fail("an image generation did not stop Strata");

            // A turn's engine starts after Strata's stop has finished (the callers await FreeGpuForChatAsync, then Start).
            if (await Running() is { } e4) return Fail(e4);
            stopDelay = 500;
            await FreeGpuForChatAsync(local.Role);
            stopDelay = 0;
            if (!stopDone || _strataState != "off")
                return Fail($"the engine would start before Strata stopped: stop done {stopDone}");

            // A project run led by a remote worker makes way when its Reviewer is local; Lead only (solo) does not.
            var (conv, mode) = (_codeConv, _settings.WorkflowMode);
            try
            {
                _codeConv = new ConversationStore.Conversation { Worker = flash.Role };
                _settings.WorkflowMode = "solo";
                if (await Running() is { } e5) return Fail(e5);
                StrataMakeWayForRun();
                await Task.Delay(300);
                if (Saw("launch --stop") || RunLead != flash.Role)
                    return Fail($"a solo run led by Flash Next Fast stopped Strata (lead {RunLead})");
                _settings.WorkflowMode = "dual";
                StrataMakeWayForRun();
                if (!await Until(() => Saw("launch --stop")) || _strataState != "off")
                    return Fail("a run with a remote Lead and a local Reviewer did not stop Strata");
            }
            finally { (_codeConv, _settings.WorkflowMode) = (conv, mode); }
        }
        finally
        {
            _cards.Remove(flash);
            _cards.Remove(local);
        }

        // A connected PC: the button asks the primary (a fake share server) with the window's choices and points its Flash Next Fast
        // worker there.
        var asked = new List<string>();
        var primaryState = "off";
        using var primary = new ImageShare.Server(System.Net.IPAddress.Loopback, ModelShare.ImagePort, 1, () => "smoke-key", (r, _) =>
        {
            lock (asked)
                asked.Add(r.Method + " " + r.Path + " " + Encoding.UTF8.GetString(r.Body));
            if (r.Method == "POST")
                primaryState = Encoding.UTF8.GetString(r.Body).Contains("start") ? "starting" : "off";
            return Task.FromResult(new ImageShare.Response(200, JsonSerializer.Serialize(new { state = primaryState, error = "", model = "smoke-model" })));
        });
        var (host, keyBefore) = (_settings.ShareHost, Environment.GetEnvironmentVariable(ModelShare.KeyEnv));
        var ownFlash = new RoleCard("cw-smoke-flash2", Strata.WorkerTitle, custom: true) { Config = new WorkerSetting { Id = "cw-smoke-flash2", Title = Strata.WorkerTitle, Custom = true } };
        while (FindStrataWorker() is { } madeHere) // the primary-PC steps made one pointing at this PC's Strata
            _cards.Remove(madeHere);
        _cards.Add(ownFlash);
        try
        {
            _settings.ShareHost = "127.0.0.1"; // the fake primary on loopback:ModelShare.ImagePort (a real share binds the Tailscale address)
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, "smoke-key");
            Clear();
            if (await PressStart(true, false, true) is null || asked.FirstOrDefault() is not { } first || first != "POST /share/strata {\"action\":\"start\",\"vision\":false,\"projection\":true,\"context\":262144,\"engine\":{},\"model\":\"\"}"
                || Saw("launch") || Saw("runtime"))
                return Fail($"the connected PC asked [{string.Join("|", asked)}], ran [{Calls()}]");
            if (ownFlash.Config.Remote is not { Model: "smoke-model", KeyEnv: ModelShare.KeyEnv } r || r.BaseUrl != $"http://127.0.0.1:{ModelShare.ImagePort}/strata/v1")
                return Fail($"the Flash Next Fast worker: {ownFlash.Config.Remote}");
            if (!StrataText.Text.StartsWith("Strata 0:"))
                return Fail($"the connected PC's pill: \"{StrataText.Text}\"");
            primaryState = "running";
            if (!await Until(() => Pill() == "Strata: running"))
                return Fail($"the connected PC never showed the primary's running Strata: \"{StrataText.Text}\"");
            await StrataPressAsync();
            if (!asked.Any(a => a.StartsWith("POST /share/strata {\"action\":\"stop\"}")) || Pill() != "Strata: off")
                return Fail($"the connected PC's Stop: asked [{string.Join("|", asked)}], \"{StrataText.Text}\"");
        }
        finally
        {
            _cards.Remove(ownFlash);
            _settings.ShareHost = host;
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, keyBefore);
        }

        // The primary serves a connected PC's start: with its choices when the body carries them (not saved here), else its own.
        (_settings.StrataVision, _settings.StrataProjection) = (true, false);
        ImageShare.Request Post(string body) => new("POST", Strata.SharePath, new(), Encoding.UTF8.GetBytes(body));
        foreach (var (body, want) in new[] { ("""{"action":"start","vision":false,"projection":true,"context":98304}""", "launch --preset Best Speed --vision off" + on + " --context 98304"), ("""{"action":"start"}""", "launch --preset Best Speed --vision cpu" + off) })
        {
            Clear();
            if ((await ServeStrataAsync(Post(body))).Status != 200 || !Saw(want) || _settings is not { StrataVision: true, StrataProjection: false })
                return Fail($"the share's start {body}: calls [{Calls()}], saved {_settings.StrataVision}/{_settings.StrataProjection}");
            if ((await ServeStrataAsync(Post("""{"action":"stop"}"""))).Status != 200 || !Saw("launch --stop") || _strataState != "off")
                return Fail($"the share's stop: state {_strataState}, calls [{Calls()}]");
        }

        // Unload all: a Strata the button never started (launch lists it, the button is off) is stopped, and an engine process
        // still running after that is ended.
        Clear();
        (launched, fakeState) = (true, "ready");
        var killed = new List<int>();
        var (leftovers, kill) = (Strata.Leftovers, Strata.Kill);
        (Strata.Leftovers, Strata.Kill) = (() => [(4242, "strata-vision")], killed.Add);
        _restoreStrata = (true, true, 131072); // a picture pushed it off: Unload all means it stays off
        try
        {
            await UnloadAllAsync();
            if (!Saw("launch --stop") || killed is not [4242] || _strataState != "off" || _restoreStrata is not null)
                return Fail($"Unload all with a Strata started elsewhere: calls [{Calls()}], killed [{string.Join(",", killed)}], state {_strataState}, restore {_restoreStrata}");
        }
        finally { (Strata.Leftovers, Strata.Kill) = (leftovers, kill); }

        // After the last image job: Strata, which a chat's picture pushed off the GPU, starts again with its own choices; with Keep
        // both on, or a chat model loaded meanwhile, it does not.
        var (keepBoth, loadedStub) = (_settings.ImageKeepBoth, _modelsLoadedStub);
        try
        {
            var loaded = false;
            (_settings.ImageKeepBoth, _modelsLoadedStub) = (false, () => loaded);
            // only a chat's own picture brings it back: one from the Images page (or an app) leaves it off
            foreach (var (chat, keep, chatLoaded, want) in new[] { (true, false, false, true), (false, false, false, false), (true, false, true, false) })
            {
                Clear();
                (_settings.ImageKeepBoth, loaded, _chatPicture) = (keep, chatLoaded, chat);
                _restoreStrata = (false, true, 196608);
                try { await RestoreAfterImageAsync(); }
                finally { _chatPicture = false; }
                if (Saw("launch --preset Best Speed --vision off" + on + " --context 196608") != want || _restoreStrata is not null)
                    return Fail($"restore after a picture (chat {chat}, Keep both {keep}, chat model loaded {chatLoaded}): calls [{Calls()}]");
                if (want && (await StrataStopHereAsync()) is { } stopError)
                    return Fail("restore after a picture: stop " + stopError);
            }
            // a chat's own picture on a Strata worker: the running turn does not hold Strata back
            Clear();
            (_settings.ImageKeepBoth, loaded, _chatBusy, _chatPicture) = (false, false, true, true);
            _restoreStrata = (false, true, 196608);
            try { await RestoreAfterImageAsync(); }
            finally { (_chatBusy, _chatPicture) = (false, false); }
            if (!Saw("launch --preset Best Speed --vision off" + on + " --context 196608"))
                return Fail($"restore after a chat's picture: calls [{Calls()}]");
            await StrataStopHereAsync();
            // and Keep both does not hold for a chat's picture
            Clear();
            (_settings.ImageKeepBoth, _chatPicture) = (true, true);
            _restoreStrata = (false, true, 196608);
            try { await RestoreAfterImageAsync(); }
            finally { _chatPicture = false; }
            if (!Saw("launch --preset Best Speed --vision off" + on + " --context 196608"))
                return Fail($"restore after a chat's picture with Keep both on: calls [{Calls()}]");
            await StrataStopHereAsync();
            // a chat's film: its pictures leave Strata off and remembered, for the film's video to give back
            Clear();
            (_settings.ImageKeepBoth, loaded, _filmForChat) = (false, false, true);
            _restoreStrata = (false, true, 196608);
            try { await RestoreAfterImageAsync(); }
            finally { _filmForChat = false; }
            if (Saw("launch --preset Best Speed") || _restoreStrata is null)
                return Fail($"a film's picture for a chat: remembered {_restoreStrata is not null}, calls [{Calls()}]");
            _restoreStrata = null;
            // a turn's pictures in a row: Strata comes back RestoreDelay after the last one, not between them; a message sent
            // meanwhile brings it back at once
            var delay = RestoreDelay;
            try
            {
                RestoreDelay = TimeSpan.FromMilliseconds(400);
                (_settings.ImageKeepBoth, loaded) = (false, false);
                Clear();
                _restoreStrata = (false, true, 196608);
                RestoreLater();
                await Task.Delay(250);
                RestoreLater(); // the next picture ended: the wait starts again
                await Task.Delay(250);
                if (Saw("launch --preset Best Speed") || _restoreStrata is null || _restoreTimer is not { IsEnabled: true })
                    return Fail($"Strata came back between a turn's pictures: calls [{Calls()}]");
                for (var i = 0; i < 50 && !Saw("launch --preset Best Speed"); i++) // the wait ends, then the start runs
                    await Task.Delay(100);
                if (!Saw("launch --preset Best Speed --vision off" + on + " --context 196608"))
                    return Fail($"Strata did not come back after a turn's pictures: calls [{Calls()}]");
                await StrataStopHereAsync();
                Clear();
                _restoreStrata = (false, true, 196608);
                RestoreLater();
                await RestoreNowAsync();
                if (!Saw("launch --preset Best Speed --vision off" + on + " --context 196608"))
                    return Fail($"a message during the wait did not bring Strata back: calls [{Calls()}]");
                await StrataStopHereAsync();
            }
            finally { (RestoreDelay, _restoreStrata) = (delay, null); _restoreTimer?.Stop(); }
        }
        finally { (_settings.ImageKeepBoth, _modelsLoadedStub) = (keepBoth, loadedStub); }

        // A message to a Strata worker while Strata is off: it starts with the last choices, the turn waits until it is ready
        // (null), and the message box shows the spinner meanwhile.
        Clear();
        (_settings.StrataVision, _settings.StrataProjection) = (true, false);
        var ready = StrataReadyForTurnAsync();
        if (!await Until(() => Saw("launch --preset Best Speed --vision cpu" + off)) || ready.IsCompleted || ChatStrataSpin.Visibility != Visibility.Visible)
            return Fail($"a message to a Strata worker while off: calls [{Calls()}], waiting {!ready.IsCompleted}, spinner {ChatStrataSpin.Visibility}");
        fakeState = "ready";
        if (await Task.WhenAny(ready, Task.Delay(15000)) != ready || await ready is { } notReady || _strataState != "running" || ChatStrataSpin.Visibility == Visibility.Visible
            || ChatStrataReady.Visibility != Visibility.Visible && CodeStrataReady.Visibility != Visibility.Visible && ChatScroll.IsVisible)
            return Fail($"the turn's wait for Strata: done {ready.IsCompleted}, state {_strataState}, spinner {ChatStrataSpin.Visibility}");
        await StrataStopHereAsync();

        // Any chat model loading (Load models; a turn's own load) spins there too, saying what loads.
        (_loadingRole, _loadingTitle) = ("smoke", "Coder");
        RefreshChatInput();
        var loadShown = (ChatStrataSpin.Visibility, ChatBusyText.Text);
        (_loadingRole, _chatBusy, _turnLoading) = (null, true, "Lead");
        RefreshChatInput();
        var turnShown = (CodeStrataSpin.Visibility, CodeBusyText.Text);
        (_chatBusy, _turnLoading) = (false, null);
        RefreshChatInput();
        if (loadShown is not (Visibility.Visible, "Loading Coder…") || turnShown.Visibility != Visibility.Visible || !turnShown.Text.StartsWith("Loading the Lead model…")
            || ChatStrataSpin.Visibility == Visibility.Visible)
            return Fail($"a model loading: Load models {loadShown}, a turn's load {turnShown}, after {ChatStrataSpin.Visibility}");

        // Presets: a group's slider (by context) applies Vision, Projection and Context; a toggle by hand is Custom again; Save as
        // preset… keeps the controls' values and shows it chosen; Delete removes it.
        _settings.StrataPresets = [new() { Name = "Flash Next | 256K", Vision = true, Projection = false, Context = 262144,
            Engine = new() { ["kv"] = "k8v4", ["drafting"] = "mtp", ["spec"] = "6", ["prompt-cache-spread"] = "on" }, Model = "swift/iq3_xxs" }, new() { Name = "Flash Next | 64K", Vision = false, Projection = true, Context = 65536 }];
        (_settings.StrataUserPreset, _settings.StrataVision, _settings.StrataProjection, _settings.StrataContext) = ("", true, true, 131072);
        SmokeClick(StrataPill);
        if (_strataPopover is not { IsOpen: true, Child: var presetCard } || SmokeFind<ComboBox>(presetCard, c => "Preset".Equals(c.Tag)) is not { Items.Count: 2, SelectedIndex: 0 } presetBox
            || SmokeFind<Slider>(presetCard, s => "Context Preset".Equals(s.Tag)) is not { } presetSlider || SmokeFind<ComboBox>(presetCard, c => "Context".Equals(c.Tag)) is not { } presetContext
            || SmokeFind<ToggleButton>(presetCard, t => "Vision".Equals(t.Tag)) is not { } presetVision || SmokeFind<ToggleButton>(presetCard, t => "Projection".Equals(t.Tag)) is not { } presetProjection)
            return Fail("presets: the popover does not show Preset (Custom, Flash Next) and the Context Preset slider");
        presetBox.SelectedIndex = 1;
        if (presetSlider.Value != 0 || (presetVision.IsChecked, presetProjection.IsChecked) != (false, true) || (presetContext.SelectedItem as ComboBoxItem)?.Tag is not 65536)
            return Fail("presets: Flash Next did not apply its 64K preset first");
        presetSlider.Value = 1;
        if ((presetVision.IsChecked, presetProjection.IsChecked) != (true, false) || (presetContext.SelectedItem as ComboBoxItem)?.Tag is not 262144 || presetBox.SelectedIndex != 1)
            return Fail("presets: the slider at 1 did not apply the 256K preset");
        presetProjection.IsChecked = true;
        if (presetBox.SelectedIndex != 0)
            return Fail("presets: Projection by hand did not go back to Custom");
        var ask = _codeChoice;
        _codeChoice = _ => "Mine | 256K"; // the name, and yes
        SmokeClick(SmokeFind<Button>(presetCard, b => b.Content as string == "Save as preset…")!);
        if (_settings.StrataPresets.Find(p => p.Name == "Mine | 256K") is not { Vision: true, Projection: true, Context: 262144 } || AppSettings.Load() is not { StrataUserPreset: "Mine | 256K", StrataPresets.Count: 3 }
            || _strataPopover is not { IsOpen: true, Child: var savedCard } || SmokeFind<ComboBox>(savedCard, c => "Preset".Equals(c.Tag)) is not { SelectedItem: ComboBoxItem { Content: "Mine" } })
            return Fail("presets: Save as preset did not add Mine | 256K with the controls' values, chosen");
        SmokeClick(SmokeFind<Button>(savedCard, b => "Delete preset".Equals(b.Tag))!);
        _codeChoice = ask;
        if (_settings.StrataPresets.Count != 2 || AppSettings.Load() is not { StrataUserPreset: "", StrataPresets.Count: 2 } || _strataPopover is not { Child: var deletedCard }
            || SmokeFind<ComboBox>(deletedCard, c => "Preset".Equals(c.Tag)) is not { Items.Count: 2, SelectedIndex: 0 })
            return Fail("presets: Delete did not remove Mine | 256K");
        // Engine rows: a preset with them, applied and saved unchanged, is the same JSON; one changed by hand is Custom; a Custom
        // start passes them (flags and --set) and saves them.
        var same = JsonSerializer.Serialize(_settings.StrataPresets[0]).Replace("Flash Next | 256K", "Same | 256K");
        SmokeFind<ComboBox>(deletedCard, c => "Preset".Equals(c.Tag))!.SelectedIndex = 1;
        SmokeFind<Slider>(deletedCard, s => "Context Preset".Equals(s.Tag))!.Value = 1;
        _codeChoice = _ => "Same | 256K";
        SmokeClick(SmokeFind<Button>(deletedCard, b => b.Content as string == "Save as preset…")!);
        _codeChoice = ask;
        if (JsonSerializer.Serialize(_settings.StrataPresets.Find(p => p.Name == "Same | 256K")) is var resaved && resaved != same)
            return Fail($"presets: a preset with engine rows, applied and saved unchanged: {resaved}, not {same}");
        SmokeFind<ComboBox>(deletedCard, c => "Prefill".Equals(c.Tag))!.SelectedIndex = 1; // auto
        if (SmokeFind<ComboBox>(deletedCard, c => "Preset".Equals(c.Tag)) is not { SelectedIndex: 0 })
            return Fail("presets: Prefill by hand did not go back to Custom");
        Clear();
        SmokeClick(SmokeFind<Button>(deletedCard, b => b.Content as string == "Start")!);
        if (!await Until(() => Saw("launch --preset")) || !Calls().Contains(" --model iq3_xxs --family swift --kv k8v4 --drafting mtp --set spec=6 --set prefill=auto --set prompt-cache-spread=on")
            || AppSettings.Load() is not { StrataModel: "swift/iq3_xxs", StrataEngine: { Count: 5 } savedEngine } || savedEngine.GetValueOrDefault("prefill") != "auto")
            return Fail($"presets: the Custom start: calls [{Calls()}], saved {JsonSerializer.Serialize(AppSettings.Load().StrataEngine)}, model {AppSettings.Load().StrataModel}");
        await StrataActAsync(null);
        (_settings.StrataEngine, _settings.StrataModel) = ([], "");
        return true;
    }
}
