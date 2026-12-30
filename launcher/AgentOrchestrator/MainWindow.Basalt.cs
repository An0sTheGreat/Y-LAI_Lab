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
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace AgentOrchestrator;

// Start Basalt (docs/superpowers/plans/2026-12-04-basalt.md): the title bar's Basalt pill runs one `basalt.exe serve` on the primary
// PC and follows it through GET /health. Shaped as MainWindow.Strata.cs; Basalt has no CLI, so AO holds the server's Spawn task.
public partial class MainWindow
{
    private volatile string _basaltState = "off"; // "off" | "starting" | "running"
    private string _basaltError = "", _basaltModel = "", _basaltPack = "", _basaltLog = "";
    private string _basaltPresetName = ""; // the preset the running Basalt started from; "" = none
    private List<BasaltPreset> _basaltPrimaryPresets = []; // a connected PC: the primary's presets (name, pack, context, vision)
    private int _basaltGen; // a new one for every start and stop: a stale poll is ignored
    private int _basaltContextSize; // the running Basalt's context; 0 = unknown (started elsewhere)
    private DateTime _basaltSince;
    private Task<int>? _basaltServer; // this start's Spawn: completes when the server process ends
    private DispatcherTimer? _basaltTimer;
    private int _basaltTicks;
    private bool _basaltPolling, _basaltPulse, _basaltSettingUp; // setting up: a release's first start makes its Python venv
    private double _basaltTps; // the last reply's tok/s on a Basalt worker since it ran; 0 = none
    private IReadOnlyList<string> _basaltPacks = []; // the packs the popover lists (a connected PC: the primary's)
    private int _basaltDown; // looks in a row that found a Basalt not started here down
    private int _basaltStopping; // stops in flight: a probe then sees a server that is about to end
    internal static bool NoBasaltWatch; // smokes: no background looks for a Basalt started elsewhere (App sets it)
    private int _basaltSlots = 1; // replies Basalt runs at once: 1, or in Multi its /metrics slot count (at most Basalt.MaxReplies)
    internal int? BasaltSlotsHook; // --multi-reply-smoke: a slot count that Basalt being off doesn't reset
    internal int BasaltSlots => BasaltSlotsHook ?? _basaltSlots;
    private bool MultiReplyOn => !_settings.BasaltOneAtATime; // Replies at once: Multi

    private string BasaltModelsDir => _settings.BasaltModelsDir.Trim() is { Length: > 0 } dir ? dir : Basalt.DefaultModelsDir;

    private void InitBasalt()
    {
        // Basalt checks no key, but the orchestrator refuses a remote worker with an empty one: a placeholder, this process only.
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Basalt.KeyEnv)))
            Environment.SetEnvironmentVariable(Basalt.KeyEnv, "no-key");
        _basaltTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _basaltTimer.Tick += (_, _) => BasaltTick();
        _basaltTimer.Start();
        RefreshBasalt();
        if (_settings.ShareHost.Length == 0)
            Forget(BasaltProbeAsync()); // Basalt may be running from before AO started
    }

    // The pill: a dot (grey off, pulsing amber starting, green running) and "Basalt", the start's clock or the last reply's tok/s.
    private void RefreshBasalt()
    {
        if (_basaltState != "running")
            _basaltTps = 0;
        if (_basaltState == "off")
            (_basaltPack, _basaltContextSize, _basaltVram, _basaltPresetName, _basaltSlots) = ("", 0, "", "", 1);
        var since = DateTime.Now - _basaltSince;
        var clock = $"{(int)since.TotalMinutes}:{since.Seconds:00}";
        var speed = _basaltTps > 0 ? $"{_basaltTps:0} tok/s" : "";
        BasaltText.Text = _basaltState switch { "starting" when _basaltSettingUp => "Basalt setup " + clock, "starting" => "Basalt " + clock, "running" when speed.Length > 0 => "Basalt " + speed, _ => "Basalt" };
        if (_basaltState == "starting" || ChatStrataSpin.Visibility == Visibility.Visible)
            RefreshChatInput(); // the message box's spinner and clock
        BasaltDot.Fill = _basaltState switch { "starting" => StrataAmber, "running" => StrataGreen, _ => StrataGrey };
        var pulse = _basaltState == "starting" && SystemParameters.ClientAreaAnimation;
        if (pulse != _basaltPulse)
        {
            _basaltPulse = pulse;
            BasaltDot.BeginAnimation(OpacityProperty, pulse ? new DoubleAnimation(1, 0.3, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever } : null);
        }
        AutomationProperties.SetName(BasaltPill, _basaltState switch { "starting" when _basaltSettingUp => $"{SettingUpBasalt} {clock}", "starting" => "Basalt: starting " + clock, "running" => "Basalt: running" + (speed.Length > 0 ? ", " + speed : ""), _ => "Basalt: off" });
        BasaltPill.ToolTip = _basaltState == "starting" && _basaltSettingUp ? SettingUpBasalt : _basaltState == "off" ? "Start Basalt on the primary PC" : "Basalt on the primary PC: details and Stop";
        if (_basaltPopover is { IsOpen: true })
            FillBasaltPopover();
    }

    private void BasaltReply(string role, double tps)
    {
        if (tps <= 0 || _basaltState != "running" || !BasaltWorker(role))
            return;
        _basaltTps = tps;
        RefreshBasalt();
    }

    private bool BasaltUrl(string url) => url.Contains(Basalt.Prefix.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
        || Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsLoopback && uri.Port == _settings.BasaltPort;

    private bool BasaltWorker(string role)
    {
        if (StartOf(role)?.Kind is { } kind)
            return kind == "basalt"; // Start with: that server, whatever the agent's own model is
        var card = CardFor(role);
        if (card?.Title.Equals(Basalt.WorkerTitle, StringComparison.OrdinalIgnoreCase) == true)
            return true;
        string? url = card?.Config.Remote?.BaseUrl;
        if (card is not { IsCustom: true })
            try { url = File.Exists(ActiveConfigPath()) ? LauncherLogic.ReadRemoteRole(ActiveConfigPath(), ConfigRole(role))?.BaseUrl : null; }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or NullReferenceException) { }
        return url is not null && BasaltUrl(url);
    }

    // Each second: the clock; every Basalt.Poll while starting, the state (here: /health; a connected PC: the primary's), and a
    // connected PC every 10 s while the window shows; while off on the primary, every 15 s, a look for a Basalt started by hand
    // (it then shows as running, so the pill can stop it).
    private void BasaltTick()
    {
        _basaltTicks++;
        RefreshBasalt();
        if (_basaltPolling)
            return;
        var connected = _settings.ShareHost.Length > 0;
        if (_basaltState == "starting" && _basaltTicks % (int)Basalt.Poll.TotalSeconds == 0 || connected && IsVisible && _basaltTicks % 10 == 0)
        {
            _basaltPolling = true;
            Forget(BasaltPollAsync());
        }
        else if (!connected && !NoBasaltWatch && _basaltState == "off" && _basaltTicks % 15 == 0)
        {
            _basaltPolling = true;
            Forget(BasaltWatchAsync());
        }
        else if (!connected && !NoBasaltWatch && _basaltState == "running" && _basaltServer is not { IsCompleted: false } && _basaltTicks % 15 == 0)
        {
            _basaltPolling = true;
            Forget(BasaltWatchRunningAsync());
        }
    }

    private async Task BasaltWatchRunningAsync()
    {
        try { await BasaltCheckRunningAsync(); }
        finally { _basaltPolling = false; }
    }

    // A running Basalt this AO did not spawn (found by the probe, e.g. after AO restarted): BasaltEndedAsync watches only its own
    // server, so /health is looked at instead; two looks in a row that find it down turn the pill off (a chat then starts it again).
    private async Task BasaltCheckRunningAsync()
    {
        var gen = _basaltGen;
        var (status, body) = await Basalt.Probe(_settings.BasaltPort);
        if (gen != _basaltGen || _basaltState != "running" || _basaltServer is { IsCompleted: false })
            return;
        if (Basalt.ParseHealth(status, body).State != "down")
            _basaltDown = 0;
        else if (++_basaltDown >= 2)
            BasaltFailed("Basalt stopped");
    }

    private async Task BasaltWatchAsync()
    {
        try { await BasaltProbeAsync(); }
        finally { _basaltPolling = false; }
    }

    // A ready Basalt on BasaltPort while the pill is off: one started by hand or before AO.
    private async Task BasaltProbeAsync()
    {
        if (_basaltStopping > 0)
            return; // the server being stopped still answers until it ends
        var gen = _basaltGen;
        var (status, body) = await Basalt.Probe(_settings.BasaltPort);
        if (gen == _basaltGen && _basaltState == "off" && Basalt.ParseHealth(status, body) is { State: "ready" } health)
            BasaltReady(health);
    }

    private async Task BasaltPollAsync()
    {
        _basaltPolling = true;
        var gen = _basaltGen;
        try
        {
            if (_settings.ShareHost.Length > 0)
            {
                var reply = await BasaltShareAsync(HttpMethod.Get, null);
                if (gen == _basaltGen)
                    BasaltFromPrimary(reply);
                return;
            }
            if (_basaltState != "starting")
                return;
            if (DateTime.Now - _basaltSince > Basalt.GiveUp)
            {
                await BasaltStopHereAsync();
                BasaltFailed($"Basalt was not ready after {Basalt.GiveUp.TotalMinutes:0} minutes");
                return;
            }
            var (status, body) = await Basalt.Probe(_settings.BasaltPort);
            if (gen != _basaltGen)
                return;
            var server = _basaltServer; // after the look: a poll begun during the make-way had none yet
            var health = Basalt.ParseHealth(status, body);
            if (server is { IsCompleted: true }) // it exited by itself while loading (out of memory, a bad pack), or just after /health answered ready: its log says why
                BasaltFailed(Basalt.LastLine(_basaltLog) is { Length: > 0 } last ? last : $"Basalt exited with code {(server.IsCompletedSuccessfully ? server.Result : -1)}");
            else if (health.State == "ready")
                BasaltReady(health);
        }
        catch (InvalidOperationException) { } // a connected PC: the primary is out of reach; the next look tries again
        finally { _basaltPolling = false; }
    }

    private void BasaltReady(Basalt.Health health)
    {
        var was = _basaltState;
        (_basaltState, _basaltError, _basaltDown) = ("running", "", 0);
        if (health.Model.Length > 0)
            _basaltModel = health.Model;
        if (health.MaxContext > 0)
            _basaltContextSize = health.MaxContext;
        RefreshBasalt();
        if (was == "starting")
            ShowModelLoaded("Basalt");
        EnsureBasaltWorker();
        if (was != "running" && MultiReplyOn && _settings.ShareHost.Length == 0) // a connected PC: Multi is off
            Forget(BasaltSlotsAsync());
    }

    // Multi: the slots Basalt really started, read once it is ready (a failed read leaves 1).
    private async Task BasaltSlotsAsync()
    {
        var gen = _basaltGen;
        var (status, body) = await Basalt.Metrics(_settings.BasaltPort);
        if (gen == _basaltGen && _basaltState == "running" && status == 200)
            _basaltSlots = Math.Min(Basalt.MaxReplies, Basalt.SlotsFrom(body));
    }

    // A turn to a Basalt worker while Basalt is off or starting: it starts with the saved choices and the turn waits until it is
    // ready; Stop ends the wait (Basalt keeps starting). Null when Basalt is ready, else why the message was not sent.
    private CancellationTokenSource? _basaltWaitCts;
    // want: an agent's Start with settings, or a swap's: a Basalt running or starting with other settings (Tandem.SameStart) is stopped
    // and started with them, which become the pill's saved choices.
    private async Task<string?> BasaltReadyForTurnAsync(BasaltPreset? want = null)
    {
        if (want is not null && _basaltState != "off" && (_settings.ShareHost.Length > 0 ? !want.Pack.Equals(_basaltPack, StringComparison.OrdinalIgnoreCase)
            : !Tandem.SameStart(want, BasaltChoices()))) // a connected PC: the primary keeps the other choices
        {
            SetChatStatus($"Switching Basalt to {BasaltLabel(want)}…");
            await BasaltStopHereAsync();
        }
        if (_basaltState == "running")
            return null;
        using var wait = _basaltWaitCts = new CancellationTokenSource();
        try
        {
            if (_basaltState == "off")
            {
                SetChatStatus("Basalt is off: starting it. The message goes when it is ready.");
                Toast("Starting Basalt for this message");
                await (want is not null ? BasaltStartWithAsync(want)
                    : BasaltStartAsync(BasaltDefaultPack(BasaltPackList()), _settings.BasaltVision)); // a connected PC with no list yet: "", the primary's own
                if (_basaltState == "off")
                    return "Basalt did not start" + (_basaltError.Length > 0 ? ": " + _basaltError : "");
            }
            while (_basaltState == "starting")
            {
                var since = DateTime.Now - _basaltSince;
                SetChatStatus($"Waiting for Basalt to start… {(int)since.TotalMinutes}:{since.Seconds:00}");
                _llamaProgressMs = _clockMs(); // a live status: the silence timer leaves it alone (ShowQuiet)
                RefreshChatInput();
                await Task.Delay(1000, wait.Token);
            }
            return _basaltState == "running" ? null : "Basalt stopped while starting" + (_basaltError.Length > 0 ? ": " + _basaltError : "");
        }
        finally
        {
            _basaltWaitCts = null;
            RefreshChatInput();
        }
    }

    // ---- the Tandem workflow (Tandem.cs): the turn's pair, the request map, and the engine's "tandem_swap" and "tandem_ready"

    private List<string> AgentIds() => _cards.Select(c => c.Role).ToList();
    private bool AgentExists(string id) => _cards.Any(c => c.Role == id);
    private bool ServerAgent(string id) => BasaltWorker(id) || StrataWorker(id);

    // A conversation's pair in the Tandem workflow: its Lead (the turn's agent) and its Partner pick (Chat: ChatPartner; Code: the
    // conversation's), with Tandem.Pair's fallbacks; null in the other workflows.
    // The pair a turn runs with: null outside Tandem, and when Solo (the Lead alone).
    private (string Lead, string Partner)? TandemPairFor(Conversation c, string lead) => PickedPair(c, lead) is { } p && !Tandem.Solo(p) ? p : null;

    // The pair as picked, Solo included (the chat box picker).
    private (string Lead, string Partner)? PickedPair(Conversation c, string lead) => _settings.WorkflowMode != "tandem" ? null
        : Tandem.Pair(_settings, lead, c.IsCode ? _codeConv?.Partner ?? "" : _settings.ChatPartner, AgentExists);

    // The Chat's pair (its target leads), for the phone's composer.
    private (string Lead, string Partner)? ChatTandemPair() => _settings.WorkflowMode == "tandem" && ChatTarget() is { } lead
        && Tandem.Pair(_settings, lead.Role, _settings.ChatPartner, AgentExists) is var p && !Tandem.Solo(p) ? p : null;

    // A connected PC asks the primary to start Basalt and Strata, so a pair with either side on them only suggests.
    private Dictionary<string, object>? TandemRequest() => Tandem.Request(_settings, _tandemPair,
        _settings.ShareHost.Length > 0 && _tandemPair is var (lead, partner) && (ServerAgent(lead) || ServerAgent(partner)));

    // An agent made ready as for a turn (Start with: with its own settings), then the served model id (null: none is served); throws
    // why not. model: the model a delegate's swap left running (tandem_ready), naming the pack a plain Basalt agent ran.
    private async Task<string?> ReadyAgentAsync(string agent, string model = "")
    {
        if (StrataWorker(agent))
            return await StrataReadyForTurnAsync(StartOf(agent)?.Strata) is { } error ? throw new InvalidOperationException(error) : _strataModel;
        if (BasaltWorker(agent))
        {
            var want = StartOf(agent)?.Basalt ?? (Tandem.PackFor(model, BasaltPackList()) is { } pack ? BasaltChoices(pack) : null);
            if (want is null)
                return await BasaltReadyForTurnAsync() is { } error ? throw new InvalidOperationException(error) : _basaltModel;
            return await Tandem.SwapStart(want, _basaltState != "off" ? BasaltChoices() : null, w => BasaltReadyForTurnAsync(w), () => _basaltModel, BasaltLabel);
        }
        if (LocalWorker(agent))
            await FreeGpuForChatAsync(agent);
        return null;
    }

    // An agent's Start with as it applies now, with this PC's Basalt presets (a connected PC: the primary's).
    private StartSetting? StartOf(string agent) => Tandem.StartSettings(_settings, agent, BasaltPresetList());

    private static string BasaltLabel(BasaltPreset p) => p.Name.Length > 0 ? p.Name : Basalt.PackName(p.Pack);

    // The choices Basalt runs with (or starts with next): the pill's saved ones, with this pack when given.
    private BasaltPreset BasaltChoices(string? pack = null) => new()
    {
        Name = _settings.BasaltPreset, Pack = pack ?? (_basaltPack.Length > 0 ? _basaltPack : _settings.BasaltPack), Context = _settings.BasaltContext,
        Kv = _settings.BasaltKv, Spec = _settings.BasaltSpec, Vision = _settings.BasaltVision, Uncensored = _settings.BasaltUncensored,
        OneAtATime = _settings.BasaltOneAtATime, RamReserve = _settings.BasaltRamReserve, KvResident = _settings.BasaltKvResident,
        ResidentGib = _settings.BasaltResidentGib, VramReserve = _settings.BasaltVramReserve,
        PleIo = _settings.BasaltPleIo, Drafter = _settings.BasaltDrafter, LearnPlacement = _settings.BasaltLearnPlacement, RelaxedDrafting = _settings.BasaltRelaxedDrafting,
    };

    // A start's engine choices saved as the pill's next ones (context: its Context too).
    private void KeepBasaltEngine(BasaltPreset p, bool context = false)
    {
        if (context)
            _settings.BasaltContext = p.Context;
        (_settings.BasaltKv, _settings.BasaltKvResident, _settings.BasaltSpec, _settings.BasaltOneAtATime, _settings.BasaltRamReserve, _settings.BasaltResidentGib, _settings.BasaltVramReserve, _settings.BasaltUncensored)
            = (p.Kv, p.KvResident, p.Spec, p.OneAtATime, p.RamReserve, p.ResidentGib, p.VramReserve, p.Uncensored);
        (_settings.BasaltPleIo, _settings.BasaltDrafter, _settings.BasaltLearnPlacement, _settings.BasaltRelaxedDrafting) = (p.PleIo, p.Drafter, p.LearnPlacement, p.RelaxedDrafting);
    }

    // The asked side made ready without holding up the window, then the answer.
    private async Task<string> AnswerTandemSwapAsync(JsonElement ev, System.Diagnostics.Process? asker)
    {
        var line = await Tandem.SwapAnswer(Str(ev, "id"), Str(ev, "agent"), Str(ev, "to"), _tandemPair, a => ReadyAgentAsync(a));
        ToTurn(asker, line);
        return line; // --basalt-smoke reads it
    }

    // The engine's "tandem_ready": the lead made ready again as it was after a delegate's swap.
    private async Task<string> AnswerTandemReadyAsync(JsonElement ev, System.Diagnostics.Process? asker)
    {
        var model = Str(ev, "model");
        var line = await Tandem.ReadyAnswer(Str(ev, "id"), Str(ev, "agent"), AgentExists, a => ReadyAgentAsync(a, model));
        ToTurn(asker, line);
        return line; // --basalt-smoke reads it
    }

    private void BasaltFailed(string message)
    {
        _basaltGen++;
        (_basaltState, _basaltError, _basaltServer) = ("off", message, null);
        RefreshBasalt();
        Toast("Basalt: " + message, "#FF667A");
    }

    private async void BasaltPill_Click(object sender, RoutedEventArgs e)
    {
        if (DateTime.UtcNow - _basaltPopoverClosedAt < TimeSpan.FromMilliseconds(400)) // the press that closed it: its release must not reopen it
            return;
        if (_basaltState == "off")
            await BasaltPressAsync();
        else
            OpenBasaltPopover();
    }

    // Off: the popover's choices, then the start with them (nothing when it is dismissed); otherwise the stop.
    internal async Task BasaltPressAsync()
    {
        if (_basaltState != "off")
        {
            await BasaltActAsync(null);
            return;
        }
        if (_settings.ShareHost.Length > 0 && !_basaltPolling)
            await BasaltPollAsync(); // the primary's packs for the popover
        if (_basaltState != "off")
            OpenBasaltPopover(); // the primary's Basalt is up already
        else if (await ChooseBasaltAsync() is { } chosen)
        {
            var start = BasaltStartAsync(chosen.Pack, chosen.Vision, chosen.Preset); // saves the chosen pack before its first await
            SelectEngineWorker(EnsureBasaltWorker());
            await start;
        }
    }

    // The start without the popover (its Start, a chat turn, the phone): here, or on a connected PC through the primary. A start
    // (Basalt off) saves the choices as the next ones shown; a pack that is not in the list is not kept. preset: the chosen one's
    // name ("" = Custom: the saved kv and spec stay; null = the saved choice stays, a chat turn's start); here, a preset's kv, spec
    // and one-at-a-time are saved too (a connected PC sends the name: the primary uses its own).
    // A start with these settings: a live preset by its name, else Custom with its settings saved as the pill's (a connected PC sends
    // the pack, vision and name; the primary uses its own).
    private Task BasaltStartWithAsync(BasaltPreset want)
    {
        var named = want.Name.Length > 0 && BasaltPresetNamed(BasaltPresetList(), want.Name) is { } live && Tandem.SameStart(live, want);
        if (!named && _settings.ShareHost.Length == 0 && _basaltState == "off")
            KeepBasaltEngine(want, context: true);
        return BasaltStartAsync(want.Pack, want.Vision, named ? want.Name : "");
    }

    internal Task BasaltStartAsync(string pack, bool vision, string? preset = null)
    {
        if (_basaltState == "off")
        {
            if (BasaltPackList().Contains(pack, StringComparer.OrdinalIgnoreCase))
                _settings.BasaltPack = pack;
            _settings.BasaltVision = vision;
            if (preset is not null)
                _settings.BasaltPreset = preset;
            if (_settings.ShareHost.Length == 0 && BasaltPresetNamed(_settings.BasaltPresets, preset) is { } p)
                KeepBasaltEngine(p, context: true);
            _settings.Save();
        }
        return BasaltActAsync((pack, vision, preset));
    }

    // The presets a start may name: this PC's, or on a connected PC the primary's (its last answer).
    // the listed reserve nearest `mib`
    private static void SelectRam(ComboBox ram, int mib) =>
        ram.SelectedItem = ram.Items.OfType<ComboBoxItem>().MinBy(i => Math.Abs((int)i.Tag - mib));

    private IReadOnlyList<BasaltPreset> BasaltPresetList() => _settings.ShareHost.Length > 0 ? _basaltPrimaryPresets : _settings.BasaltPresets;

    private static BasaltPreset? BasaltPresetNamed(IReadOnlyList<BasaltPreset> presets, string? name) =>
        name is { Length: > 0 } ? presets.FirstOrDefault(p => p.Name == name) : null;

    // The presets whose pack is one of these, for the popover, the share and the phone.
    private static IEnumerable<BasaltPreset> BasaltPresetsFor(IReadOnlyList<BasaltPreset> presets, IReadOnlyList<string> packs) =>
        presets.Where(p => packs.Contains(p.Pack, StringComparer.OrdinalIgnoreCase));

    // The packs a start may name: this PC's, or on a connected PC the primary's (its last answer).
    private IReadOnlyList<string> BasaltPackList() => _settings.ShareHost.Length > 0 ? _basaltPacks : Basalt.FindPacks(BasaltModelsDir);

    // The saved pack when it is one of these, else the first; "" when there are none.
    private string BasaltDefaultPack(IReadOnlyList<string> packs) =>
        packs.FirstOrDefault(p => p.Equals(_settings.BasaltPack, StringComparison.OrdinalIgnoreCase)) ?? packs.FirstOrDefault() ?? "";

    // Start with the choices, or stop (null): here, or on a connected PC by asking the primary.
    private async Task BasaltActAsync((string Pack, bool Vision, string? Preset)? start)
    {
        BasaltPill.IsEnabled = false;
        try
        {
            if (_settings.ShareHost.Length > 0)
            {
                try
                {
                    var reply = await BasaltShareAsync(HttpMethod.Post, start is { } c ? new { action = "start", pack = c.Pack, vision = c.Vision, context = _settings.BasaltContext, preset = c.Preset ?? "" } : new { action = "stop" });
                    _basaltGen++;
                    BasaltFromPrimary(reply);
                    if (start is not null && _basaltState != "off")
                        EnsureBasaltWorker();
                }
                catch (InvalidOperationException x)
                {
                    _basaltError = x.Message; // a turn's or the phone's "did not start" says why
                    Toast("Basalt: " + x.Message, "#FF667A");
                }
                return;
            }
            if ((start is { } s ? await BasaltStartHereAsync(s.Pack, s.Vision, preset: BasaltPresetNamed(_settings.BasaltPresets, s.Preset)) : await BasaltStopHereAsync()) is { } error)
                BasaltFailed(error);
        }
        finally { BasaltPill.IsEnabled = true; }
    }

    // The primary PC: the other models leave the GPU (as Strata's start: the card holds one), then `basalt.exe serve` with the
    // pack (one of this PC's: another PC may name any path), polled until ready. A preset gives every choice; without one the kv,
    // spec and one-at-a-time are the saved ones.
    private const string SettingUpBasalt = "Setting up Basalt (first start, downloads its Python packages)";

    private async Task<string?> BasaltStartHereAsync(string pack, bool vision, int? context = null, BasaltPreset? preset = null)
    {
        if (_basaltState != "off" || _settings.ShareHost.Length > 0) // a connected PC starts the primary's (/share/basalt), never one here
            return null;
        await EndWarmVideoAsync(); // a ComfyUI kept open after a video
        if (preset is not null)
            (pack, vision, context) = (preset.Pack, preset.Vision, preset.Context);
        var (kv, spec, oneAtATime, ram, resident, budget, vramReserve, uncensored) = preset is not null ? (preset.Kv, preset.Spec, preset.OneAtATime, preset.RamReserve, preset.KvResident, preset.ResidentGib, preset.VramReserve, preset.Uncensored) : (_settings.BasaltKv, _settings.BasaltSpec, _settings.BasaltOneAtATime, _settings.BasaltRamReserve, _settings.BasaltKvResident, _settings.BasaltResidentGib, _settings.BasaltVramReserve, _settings.BasaltUncensored);
        if (ram == 0 && budget == 0) // the RAM guard off plans from all free RAM: capped
            budget = Basalt.GuardOffCap;
        var dir = BasaltModelsDir;
        var packs = Basalt.FindPacks(dir);
        if (packs.Count == 0)
            return $"No Basalt model found in {dir}";
        if (!packs.Contains(pack, StringComparer.OrdinalIgnoreCase))
            return "That model is not one of this PC's Basalt models";
        if (vision && Basalt.PackVision(pack) == false) // Basalt refuses --vision for a pack without a projector: started text only
        {
            vision = false;
            Log($"Basalt: {Basalt.PackName(pack)} has no vision projector, started with vision off");
            Toast($"Basalt: {Basalt.PackName(pack)} has no vision projector, so it starts text only", "#F7C873");
        }
        var exe = Basalt.Exe(_settings.BasaltExe);
        if (!File.Exists(exe))
            return "Basalt not found at " + exe;
        var size = context is { } c && c >= 1024 && c <= Basalt.Contexts[^1] ? c : _settings.BasaltContext; // any size Model settings allows
        var log = Path.Combine(LogsRoot, $"basalt-{DateTime.Now:yyyyMMdd-HHmmss-fff}.log");
        try
        {
            Directory.CreateDirectory(LogsRoot); // cmd's redirect needs the folder
            foreach (var old in Directory.GetFiles(LogsRoot, "basalt-*.log"))
                try { File.Delete(old); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { } // still held: kept
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return "The log folder cannot be written: " + x.Message; }
        var gen = ++_basaltGen;
        (_basaltState, _basaltError, _basaltSince, _basaltPack, _basaltLog, _basaltContextSize, _basaltModel, _basaltServer) = ("starting", "", DateTime.Now, pack, log, size, "", null);
        _basaltPresetName = preset?.Name ?? "";
        RefreshBasalt();
        BasaltPill.IsEnabled = true; // the make-way can take a while: the popover's Stop stays reachable
        if (Basalt.NeedsPythonSetup(exe)) // a release's first start, before the GPU is cleared: minutes of downloads
        {
            _basaltSettingUp = true;
            RefreshBasalt();
            Toast(SettingUpBasalt);
            Log($"Basalt: {SettingUpBasalt}, log {log}");
            var setup = await Basalt.SetupPythonAsync(exe, log);
            _basaltSettingUp = false;
            if (gen != _basaltGen)
                return null; // stopped meanwhile
            if (setup is not null)
                return setup;
            RefreshBasalt();
        }
        UnloadLocalModels();
        await UnloadSharedChatModelsAsync(CancellationToken.None);
        await StrataMakeWayAsync("Basalt");
        if (gen != _basaltGen)
            return null; // stopped meanwhile
        if (DateTime.UtcNow - _basaltStoppedAt < Basalt.RecentStop) // a quick restart: the last server's locked RAM comes back first
        {
            var waited = await Basalt.SettleRamAsync();
            Log($"Basalt: waited {waited:0.0} s for the last server's RAM to come back");
            if (gen != _basaltGen)
                return null;
        }
        var refusal = uncensored ? Basalt.RefusalFile(pack) : null; // always found here, never taken from a request
        var more = preset ?? BasaltChoices(pack); // the 0.7.3 options; ServeArgs leaves out those the pack's family doesn't take
        var profiles = Path.Combine(AppSettings.DataRoot, "basalt", "profiles"); // Learn expert placement's files
        if (more.LearnPlacement)
            try { Directory.CreateDirectory(profiles); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return "The expert placement folder cannot be written: " + x.Message; }
        var server = _basaltServer = Basalt.Spawn(exe, Basalt.ServeArgs(pack, _settings.BasaltPort, size, vision, oneAtATime, kv, spec, ram, resident, budget, vramReserve, refusal,
            Basalt.PackArch(pack), more.PleIo, more.Drafter, more.LearnPlacement, profiles, more.RelaxedDrafting), log);
        Forget(BasaltEndedAsync(server, gen));
        Log($"Basalt starting ({Basalt.PackName(pack)}, vision {(vision ? "on" : "off")}{(refusal is null ? "" : ", uncensored")}, context {size / 1024}k, port {_settings.BasaltPort})");
        return null;
    }

    // The server started here ended by itself once ready (a crash, out of memory): the pill goes off and says why. A stop moves
    // _basaltGen first; a server that ends while loading is BasaltPollAsync's.
    private DateTime _basaltStoppedAt = DateTime.MinValue; // the last Basalt stop (or crash): a quick restart waits for its RAM

    private async Task BasaltEndedAsync(Task<int> server, int gen)
    {
        await server;
        _basaltStoppedAt = DateTime.UtcNow;
        if (gen == _basaltGen && _basaltState == "running")
            BasaltFailed(Basalt.LastLine(_basaltLog) is { Length: > 0 } last ? last : "Basalt stopped");
    }

    // Every Basalt server running ends: the one started here, and one started by hand or before AO (the pill showed it running).
    private async Task<string?> BasaltStopHereAsync()
    {
        var left = await BasaltEndAllAsync();
        Log($"Basalt stopped ({left.Count} process(es) ended)");
        return null;
    }

    // The pill off and every Basalt process ended, as one stop: a look (probe or poll) in flight is stale and one starting now
    // skips, so a server that answered ready just before it ends never shows as running. UI thread.
    private async Task<IReadOnlyList<(int Pid, string Name)>> BasaltEndAllAsync()
    {
        _basaltGen++;
        (_basaltState, _basaltServer) = ("off", null);
        RefreshBasalt();
        _basaltStopping++;
        try
        {
            return await Task.Run(() =>
            {
                var found = Basalt.Leftovers();
                foreach (var (pid, _) in found)
                    Basalt.Kill(pid);
                return found;
            });
        }
        finally
        {
            _basaltStopping--;
            _basaltStoppedAt = DateTime.UtcNow; // a start within Basalt.RecentStop waits for its RAM (BasaltStartAsync)
        }
    }

    // The Basalt a picture pushed off the GPU (its pack, vision and context; null: none): it starts again after the last image
    // job (RestoreAfterImageAsync), as Strata does.
    private (string Pack, bool Vision, int Context)? _restoreBasalt;

    // Basalt makes way for another model on this GPU (the primary only), as StrataMakeWayAsync: done when the stop is, or after
    // Basalt.MakeWayBound. Any thread.
    private async Task BasaltMakeWayAsync(string why)
    {
        if (_settings.ShareHost.Length > 0 || _basaltState == "off")
            return;
        var stop = Dispatcher.InvokeAsync(async () =>
        {
            if (_basaltState == "off")
                return;
            Log($"Basalt stopped to make room for {why}");
            await BasaltStopHereAsync();
        }).Task.Unwrap();
        if (await Task.WhenAny(stop, Task.Delay(Basalt.MakeWayBound)) != stop)
            Dispatcher.Invoke(() => Log($"Basalt had not stopped after {Basalt.MakeWayBound.TotalSeconds:0} s; {why} goes ahead"));
    }

    // Unload all on the primary PC: Basalt as the pill knows it, then any Basalt server still running (one the pill never saw,
    // still loading by hand, say), ended; nothing comes back after a picture. Any thread.
    private async Task BasaltSweepAsync(string why)
    {
        if (_settings.ShareHost.Length > 0)
            return;
        await Dispatcher.InvokeAsync(async () =>
        {
            if (_basaltState != "off")
                Log($"Basalt stopped to make room for {why}");
            var left = await BasaltEndAllAsync(); // also with the pill off: a look in flight at a hand-started one must not show it running
            if (left.Count > 0)
                Log($"{why}: ended {left.Count} Basalt process(es) still running ({string.Join(", ", left.Select(l => $"{l.Name} {l.Pid}"))})");
            _restoreBasalt = null;
        }).Task.Unwrap();
    }

    // Any model about to load on this GPU (a local chat model, a shared one, an image model, a project run): Strata and Basalt leave.
    private Task GpuMakeWayAsync(string why) => Task.WhenAll(EndWarmVideoAsync(restore: false), StrataMakeWayAsync(why), BasaltMakeWayAsync(why)); // a kept ComfyUI too (MainWindow.VideoQueue.cs)

    // The primary PC: a custom worker goes to the local Basalt. One already pointing at it (whatever its name) is the one; else one
    // titled "Basalt"; else a new one.
    private RoleCard? FindBasaltWorker() =>
        _cards.FirstOrDefault(c => c.IsCustom && c.Config.Remote is { BaseUrl: var url } && BasaltUrl(url))
        ?? _cards.FirstOrDefault(c => c.IsCustom && c.Title.Equals(Basalt.WorkerTitle, StringComparison.OrdinalIgnoreCase));

    // Null when there is none and the user removed it (RemovedEngineWorkers): not made again.
    private RoleCard? EnsureBasaltWorker()
    {
        var card = FindBasaltWorker();
        if (card is null && _settings.RemovedEngineWorkers.Contains("basalt"))
            return null;
        card ??= NewEngineWorker(Basalt.WorkerTitle);
        var model = new[] { _basaltModel, Basalt.PackName(_basaltPack), Basalt.PackName(_settings.BasaltPack) }.FirstOrDefault(m => m.Length > 0) ?? "basalt";
        var (url, key) = _settings.ShareHost.Length > 0 // a connected PC: through the primary's share
            ? (ModelShare.ImagesUrl(_settings.ShareHost) + Basalt.Prefix.TrimEnd('/'), ModelShare.KeyEnv)
            : ($"http://127.0.0.1:{_settings.BasaltPort}/v1", Basalt.KeyEnv);
        var remote = card.Config.Remote is { } r ? r with { BaseUrl = url, Model = model, KeyEnv = key } : new LauncherLogic.RemoteRole(url, model, key, "600");
        if (card.Config.Remote == remote)
            return card;
        SetCustomRemote(card, remote); // exempt from the worker lock on purpose: Basalt's worker follows the model Basalt runs
        SyncCustomWorkers();
        SaveWorkers();
        Log($"{card.Title}: Basalt at {remote.BaseUrl}");
        return card;
    }

    // ---- the popover under the pill (as Strata's): built for the state it opens in, rebuilt when that changes

    private Popup? _basaltPopover;
    private string? _basaltPopoverState;
    private TextBlock? _basaltPopoverLive;
    private string _basaltVram = "";
    private DateTime _basaltPopoverClosedAt;
    private TaskCompletionSource<(string Pack, bool Vision, string Preset)?>? _basaltChoice;

    private Task<(string Pack, bool Vision, string Preset)?> ChooseBasaltAsync()
    {
        _basaltChoice?.TrySetResult(null);
        var choice = (_basaltChoice = new()).Task;
        OpenBasaltPopover();
        return choice;
    }

    private void OpenBasaltPopover()
    {
        if (_basaltPopover is null)
        {
            var card = PopoverCard("Basalt");
            var popup = _basaltPopover = new Popup { Child = card, PlacementTarget = BasaltPill, Placement = PlacementMode.Bottom, VerticalOffset = 6, AllowsTransparency = true,
                StaysOpen = false, PopupAnimation = PopupAnimation.Fade };
            PreviewMouseDown += (_, _) =>
            {
                if (popup.IsOpen)
                    (_basaltPopoverClosedAt, popup.IsOpen) = (DateTime.UtcNow, false);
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
                    _basaltPopoverClosedAt = DateTime.UtcNow;
                var answer = _basaltChoice;
                _basaltChoice = null;
                answer?.TrySetResult(null);
            };
        }
        _basaltPopoverState = null;
        FillBasaltPopover();
        _basaltPopover.VerticalOffset = BelowTitleBar(BasaltPill);
        _basaltPopover.IsOpen = true;
    }

    private void FillBasaltPopover()
    {
        if (_basaltState == "running")
            Forget(BasaltVramAsync());
        var since = DateTime.Now - _basaltSince;
        if (_basaltPopoverState == _basaltState)
        {
            if (_basaltPopoverLive is { } live)
                live.Text = BasaltLive(since);
            return;
        }
        _basaltPopoverState = _basaltState;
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
        _basaltPopoverLive = null;
        if (_basaltState == "off")
        {
            body.Children.Add(PopoverHeadline("Start Basalt"));
            var connected = _settings.ShareHost.Length > 0;
            var dir = connected ? "the primary PC's models folder" : BasaltModelsDir;
            if (!connected) // a connected PC lists the primary's (BasaltFromPrimary)
                _basaltPacks = Basalt.FindPacks(dir);
            Func<BasaltPreset?>? chosen = null;
            var presetRows = new StackPanel(); // the Preset rows, above Model; filled once the controls a preset sets exist
            body.Children.Add(_basaltPacks.Count == 0 ? Line($"No Basalt model found in {dir}", top: 12) : presetRows);
            var (model, vision, context, engine, apply, Shown, wire) = BasaltRows(body, _basaltPacks, "A .basalt model in " + dir, BasaltChoices(_settings.BasaltPack));
            if (model is not null)
            {
                // A preset sets Model, Vision, Context and every engine row; any of them changed by hand afterwards is Custom again.
                // A connected PC lists the primary's and can't change them.
                (chosen, var byHand) = PopoverPresets(presetRows, BasaltPresetsFor(BasaltPresetList(), _basaltPacks), p => p.Name, p => p.Context, _settings.BasaltPreset,
                    "Saved choices, speed settings included", apply, connected ? null : p =>
                    {
                        if (PopoverAsk(_basaltPopover!, "Delete preset", $"Delete the preset {p.Name}?", "Delete") is null)
                            return;
                        _settings.BasaltPresets.Remove(p);
                        if (_settings.BasaltPreset == p.Name)
                            _settings.BasaltPreset = "";
                        _settings.Save();
                        _basaltPopoverState = null;
                        FillBasaltPopover();
                    }, g => string.Join("\n", g.Select(p => p.Pack).Distinct()));
                wire(byHand, () => chosen() is null); // Custom (a preset applying picks its own)
            }
            // Shown: what the controls show, as a preset: Save as preset… stores it, Start saves it as the next start's choices.
            var start = Action("Start", "Start Basalt", primary: true);
            (start.IsDefault, start.IsEnabled) = (true, model is not null);
            if (model is not null && engine) // engine: not on a connected PC
                PopoverSaveBeside(start).Click += (_, _) =>
                {
                    // every row as shown
                    var (pack, size) = ((string)((ComboBoxItem)model.SelectedItem).Tag, (int)((ComboBoxItem)context.SelectedItem).Tag);
                    if (PopoverPresetName(_basaltPopover!, $"{(chosen!() is { } c ? PresetGroup(c.Name) : Basalt.PackName(pack))} | {size / 1024}K", _settings.BasaltPresets.Select(p => p.Name)) is not { } name)
                        return;
                    var saved = Shown(name);
                    var at = _settings.BasaltPresets.FindIndex(p => p.Name == name);
                    if (at >= 0)
                        _settings.BasaltPresets[at] = saved;
                    else
                        _settings.BasaltPresets.Add(saved);
                    _settings.BasaltPreset = name;
                    _settings.Save();
                    _basaltPopoverState = null;
                    FillBasaltPopover();
                };
            start.Click += (_, _) =>
            {
                _settings.BasaltContext = (int)((ComboBoxItem)context.SelectedItem).Tag; // saved with the others by BasaltStartAsync
                if (engine)
                    KeepBasaltEngine(Shown(""));
                var answer = _basaltChoice;
                _basaltChoice = null;
                answer?.TrySetResult(((string)((ComboBoxItem)model!.SelectedItem).Tag, vision.IsChecked == true, chosen?.Invoke()?.Name ?? ""));
                _basaltPopover!.IsOpen = false;
            };
        }
        else
        {
            body.Children.Add(PopoverHeadline("Basalt", PopoverBig(_basaltState == "starting" ? "Starting" : "Running")));
            if (_basaltState != "starting" && _basaltModel.Length > 0)
                body.Children.Add(Line(_basaltModel, head: true, top: 6));
            body.Children.Add(_basaltPopoverLive = Line(BasaltLive(since), top: 4));
            AutomationProperties.SetName(_basaltPopoverLive, "Basalt details");
            Action("Stop", "Stop Basalt", primary: false).Click += async (_, _) =>
            {
                _basaltPopover!.IsOpen = false;
                await BasaltActAsync(null);
            };
        }
        ((Border)_basaltPopover!.Child).Child = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(240, ActualHeight - 90) }; // long: it scrolls within the window
    }

    // The Basalt rows the pill's popover and an agent's Start with (Model settings) share, set from `from`: Model (none without packs),
    // Vision, Uncensored, Context and, on the PC that runs Basalt (Engine), the engine rows. form: Model settings' look. Apply sets every
    // row from a preset; Shown reads them as one (from's values for rows not shown); Wire hooks byHand to every row and, the model
    // changed while custom(), the family's engine defaults (Basalt.Defaults).
    private (ComboBox? Model, ToggleButton Vision, ComboBox Context, bool Engine, Action<BasaltPreset> Apply, Func<string, BasaltPreset> Shown, Action<Action, Func<bool>> Wire)
        BasaltRows(StackPanel body, IReadOnlyList<string> packs, string modelHint, BasaltPreset from, bool form = false)
    {
        var connected = _settings.ShareHost.Length > 0;
        ComboBox? model = null;
        if (packs.Count > 0)
        {
            model = new ComboBox { Tag = "Model", MinWidth = 140, MaxWidth = 190, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            AutomationProperties.SetName(model, "Model");
            foreach (var pack in packs)
                model.Items.Add(new ComboBoxItem { Content = Basalt.PackName(pack), Tag = pack, ToolTip = pack, IsSelected = pack.Equals(from.Pack, StringComparison.OrdinalIgnoreCase) });
            if (model.SelectedIndex < 0)
                model.SelectedIndex = 0;
            PopoverRow(body, model, "Model", modelHint, form);
        }
        const string visionOn = "On: pictures are read when sent", visionOff = "Off: text only";
        var (vision, visionHint) = PopoverToggleRow(body, "Vision", visionOn, visionOff, from.Vision, form);
        // A pack without a vision projector (Basalt.PackVision) can't read pictures, and Basalt refuses it with --vision: the switch
        // is off and locked there. The choice it holds (by hand or a preset's) comes back on a pack that has one, and is what a
        // preset keeps; the start turns it off for such a pack.
        var wantVision = from.Vision;
        vision.Checked += (_, _) => { if (vision.IsEnabled) wantVision = true; };
        vision.Unchecked += (_, _) => { if (vision.IsEnabled) wantVision = false; };
        void GateVision(bool? want = null)
        {
            wantVision = want ?? wantVision;
            var none = !connected && model?.SelectedItem is ComboBoxItem { Tag: string p } && Basalt.PackVision(p) == false;
            vision.IsEnabled = !none; // before IsChecked: a locked switch's change is not a choice
            vision.IsChecked = !none && wantVision;
            visionHint.Text = none ? "This model file has no vision projector, so it can't read pictures" : wantVision ? visionOn : visionOff;
        }
        GateVision();
        if (model is not null)
            model.SelectionChanged += (_, _) => GateVision();
        // Uncensored: shown for a Flash Next pack with its refusal file (Basalt.RefusalFile), on the PC that runs Basalt
        var uncensoredRow = new StackPanel();
        var uncensored = PopoverToggle(uncensoredRow, "Uncensored", "Removes refusals (Flash Next only)", "Removes refusals (Flash Next only)", from.Uncensored, form);
        body.Children.Add(uncensoredRow);
        void ShowUncensored() => uncensoredRow.Visibility = !connected && model?.SelectedItem is ComboBoxItem { Tag: string p } && Basalt.RefusalFile(p) is not null ? Visibility.Visible : Visibility.Collapsed;
        ShowUncensored();
        if (model is not null)
            model.SelectionChanged += (_, _) => ShowUncensored();
        var context = PopoverContext(body, from.Context, Basalt.Contexts, form);
        ComboBox? ram = null, kv = null, kvResident = null, spec = null, budget = null, vramReserve = null; // a connected PC starts the primary's Basalt with the primary's engine settings
        ComboBox? replies = null; // Replies at once: Tag true = Single (BasaltPreset.OneAtATime), false = Multi
        var setReplies = false; // a preset or the family's defaults setting it: not refused
        void SelectReplies(bool one) { setReplies = true; replies!.SelectedIndex = one ? 0 : 1; setReplies = false; }
        ComboBox? pleIo = null, drafter = null;
        ToggleButton? learn = null, relaxed = null;
        StackPanel? tableIoRow = null, drafterRow = null, learnRow = null, relaxedRow = null;
        static void SelectTag(ComboBox box, string tag) => box.SelectedItem = box.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == tag) ?? box.Items[0];
        // Drafter's choices: only the drafters the pack holds (Basalt refuses a missing one at the start)
        void FillDrafter(string want)
        {
            drafter!.Items.Clear();
            var pack = model?.SelectedItem is ComboBoxItem { Tag: string p } ? p : null;
            foreach (var (tag, label) in new[] { ("", "Default"), ("dflash2", "DFlash 2"), ("mtp", "MTP"), ("dmtp", "DMTP") })
                // only the drafters the pack holds (an unreadable pack, another PC's: all but DMTP)
                if (tag == "" || (pack is null ? tag != "dmtp" : Basalt.PackHas(pack, Basalt.DrafterSection(tag)) is { } has ? has : tag != "dmtp"))
                    drafter.Items.Add(new ComboBoxItem { Content = label, Tag = tag, ToolTip = tag == "dmtp" ? "Needs the pack's dmtp section; a pack without it is refused at start" : null });
            SelectTag(drafter, want);
        }
        void ShowMore()
        {
            var (arch, name) = model?.SelectedItem is ComboBoxItem { Tag: string p } ? (Basalt.PackArch(p), Basalt.PackName(p)) : (null, "");
            static Visibility If(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
            (tableIoRow!.Visibility, drafterRow!.Visibility) = (If(Basalt.TakesTableIo(arch, name)), If(Basalt.TakesDrafter(arch, name)));
            (learnRow!.Visibility, relaxedRow!.Visibility) = (If(Basalt.FlashNext(arch, name)), If(Basalt.FlashNext(arch, name)));
        }
        string? Arch() => model?.SelectedItem is ComboBoxItem { Tag: string pack } ? Basalt.PackArch(pack) : null;
        // The formats the chosen pack's model takes, `want` selected when one of them, else int8, else the first.
        void FillKv(string want)
        {
            kv!.Items.Clear();
            foreach (var format in Basalt.KvFormats(Arch()))
                kv.Items.Add(new ComboBoxItem { Content = format, Tag = format });
            var items = kv.Items.OfType<ComboBoxItem>().ToList();
            kv.SelectedItem = items.Find(i => (string)i.Tag == Basalt.KvChoice(want)) ?? items.Find(i => (string)i.Tag == "int8") ?? items[0];
        }
        // A row of numbered choices, the one nearest `selected` chosen.
        (ComboBox Box, TextBlock Hint) Pick(string name, string hint, int[] values, Func<int, string> label, int selected)
        {
            var box = new ComboBox { Tag = name, MinWidth = 90, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            AutomationProperties.SetName(box, name);
            foreach (var v in values)
                box.Items.Add(new ComboBoxItem { Content = label(v), Tag = v });
            SelectRam(box, selected);
            return (box, PopoverRow(body, box, name, hint, form));
        }
        if (!connected)
        {
            PopoverSection(body, "Engine", form);
            var engineFrom = body.Children.Count;
            kv = new ComboBox { Tag = "KV", MinWidth = 90, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            AutomationProperties.SetName(kv, "KV");
            FillKv(from.Kv);
            if (model is not null)
                model.SelectionChanged += (_, _) => FillKv((string)((ComboBoxItem)kv.SelectedItem).Tag);
            PopoverRow(body, kv, "KV", "The conversation memory's format: int8 is the usual; fp16 is exact but twice the size", form);
            kvResident = Pick("KV resident", "Conversation memory kept on the graphics card; the rest waits in RAM. Off lets it grow into the experts' room, which long chats can run out of",
                Basalt.KvResidents, c => c == 0 ? "Off" : $"{c / 1024}K", from.KvResident == 0 && Arch() == "qwen4exp" ? 32768 : from.KvResident).Box; // Flash Next and Qwen4 default to 32K
            spec = Pick("Spec", "Words drafted ahead each step; Off leaves it to the engine", Basalt.Specs, n => n == 0 ? "Off" : $"{n}", from.Spec).Box;
            replies = new ComboBox { Tag = "Replies at once", MinWidth = 90, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            AutomationProperties.SetName(replies, "Replies at once");
            replies.Items.Add(new ComboBoxItem { Content = "Single", Tag = true });
            replies.Items.Add(new ComboBoxItem { Content = "Multi (up to 5)", Tag = false });
            SelectReplies(from.OneAtATime);
            var keptReplies = from.OneAtATime;
            // Basalt restarts for a change, so none while a reply runs: the choice goes back
            replies.SelectionChanged += (_, _) =>
            {
                if (Of(replies, keptReplies) == keptReplies)
                    return;
                if (_chatBusy && !setReplies)
                {
                    SelectReplies(keptReplies);
                    Toast("Wait for the replies to finish");
                    return;
                }
                keptReplies = Of(replies, keptReplies);
            };
            PopoverRow(body, replies, "Replies at once", "Single: one reply at a time, a little faster. Multi: chats reply side by side, as many as Basalt fits", form);
            ram = Pick("RAM reserve", "RAM kept free for other programs; replies stop when free RAM stays under it. Off: never stopped, as Strata",
                [.. Basalt.RamReserves.Select(gb => gb * 1024)], m => m == 0 ? "Off" : $"{m / 1024} GB", from.RamReserve).Box;
            const string budgetSays = "The most RAM the experts' copy takes. Auto: the engine plans it from the free RAM";
            (budget, var budgetHint) = Pick("RAM for experts", budgetSays, Basalt.ResidentGibs, g => g == 0 ? "Auto" : $"{g} GB", from.ResidentGib);
            vramReserve = Pick("VRAM reserve", "VRAM kept free beside the model for the desktop to grow into. Default: the engine's 700 MiB",
                Basalt.VramReserves, m => m == 0 ? "Default" : $"{m} MiB", from.VramReserve).Box;
            // Basalt 0.7.3's per-family rows, each shown only for a pack whose family takes it (Basalt.TakesTableIo and the rest)
            StackPanel Hideable(Action<StackPanel> add) // its own panel, so it hides whole (a hidden one takes no form cell)
            {
                var holder = new StackPanel();
                add(holder);
                if (!form)
                    foreach (var line in holder.Children.OfType<Border>().Where(b => b.Height == 1))
                        line.Margin = new Thickness(-18, 6, -18, 6); // the engine rows tighter
                body.Children.Add(holder);
                return holder;
            }
            ComboBox Choice(string name, string hint)
            {
                var box = new ComboBox { Tag = name, MinWidth = 90, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0), ToolTip = hint };
                AutomationProperties.SetName(box, name);
                return box;
            }
            const string pleIoSays = "RAM locks the model's n-gram table in memory at start (roughly 10+ GB; reads faster). SSD reads it from disk and takes no RAM.";
            const string drafterSays = "Which drafter guesses ahead; Default leaves it to the engine";
            const string learnSays = "Basalt learns which experts this card needs and saves it every 10 minutes and on exit; the next start places them from it.";
            const string relaxedSays = "Faster prose under sampling; changes output slightly. Tool calls, JSON and greedy replies stay exact.";
            pleIo = Choice("Table I/O", pleIoSays);
            pleIo.Items.Add(new ComboBoxItem { Content = "SSD (default)", Tag = "direct" });
            pleIo.Items.Add(new ComboBoxItem { Content = "RAM", Tag = "ram" });
            SelectTag(pleIo, from.PleIo);
            tableIoRow = Hideable(row => PopoverRow(row, pleIo, "Table I/O", pleIoSays, form));
            drafter = Choice("Drafter", drafterSays);
            FillDrafter(from.Drafter);
            drafterRow = Hideable(row => PopoverRow(row, drafter, "Drafter", drafterSays, form));
            learnRow = Hideable(row => learn = PopoverToggle(row, "Learn expert placement", learnSays, learnSays, from.LearnPlacement, form));
            relaxedRow = Hideable(row => relaxed = PopoverToggle(row, "Relaxed drafting", relaxedSays, relaxedSays, from.RelaxedDrafting, form));
            learn!.ToolTip = learnSays;
            relaxed!.ToolTip = relaxedSays;
            ShowMore();
            if (model is not null)
                model.SelectionChanged += (_, _) => { FillDrafter(Of(drafter, "")); ShowMore(); };
            // The RAM guard off needs a cap on the experts' RAM: Auto is not offered then, 35 GB taken in its place.
            void Guard()
            {
                var off = (int)((ComboBoxItem)ram.SelectedItem).Tag == 0;
                budgetHint.Text = off ? "With the RAM guard off, Basalt needs a cap on the RAM it takes for experts" : budgetSays;
                if (off && (int)((ComboBoxItem)budget.SelectedItem).Tag == 0)
                    SelectRam(budget, Basalt.GuardOffCap);
            }
            ram.SelectionChanged += (_, _) => Guard();
            budget.SelectionChanged += (_, _) => Guard();
            Guard();
            if (form)
                FormColumns(body, engineFrom, 2);
            if (!form)
                foreach (var line in body.Children.Cast<UIElement>().Skip(engineFrom).OfType<Border>().Where(b => b.Height == 1))
                    line.Margin = new Thickness(-18, 6, -18, 6); // the engine rows tighter
        }
        // The family's engine settings (Basalt.Defaults), for a Custom start on another model.
        void Defaults()
        {
            if (model?.SelectedItem is not ComboBoxItem { Tag: string pack } || ram is null || Basalt.Defaults(Basalt.PackArch(pack), Basalt.PackName(pack)) is not { } d)
                return;
            FillKv(d.Kv);
            SelectRam(kvResident!, d.KvResident);
            SelectRam(spec!, d.Spec);
            SelectReplies(d.OneAtATime);
            SelectRam(ram, d.RamReserve);
            SelectRam(budget!, d.ResidentGib);
            SelectRam(vramReserve!, d.VramReserve);
            (learn!.IsChecked, relaxed!.IsChecked) = (d.LearnPlacement, d.RelaxedDrafting);
            SelectTag(pleIo!, d.PleIo);
            SelectTag(drafter!, d.Drafter);
            if (Basalt.PackArch(pack) == "inkling2")
                GateVision(d.Vision);
        }
        void Apply(BasaltPreset p)
        {
            if (model?.Items.OfType<ComboBoxItem>().FirstOrDefault(i => p.Pack.Equals((string)i.Tag, StringComparison.OrdinalIgnoreCase)) is { } item)
                model.SelectedItem = item;
            GateVision(p.Vision);
            uncensored.IsChecked = p.Uncensored;
            context.SelectedItem = context.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (int)i.Tag == p.Context) ?? context.SelectedItem;
            if (ram is not null)
            {
                FillKv(p.Kv);
                SelectRam(kvResident!, p.KvResident);
                SelectRam(spec!, p.Spec);
                SelectReplies(p.OneAtATime);
                SelectRam(ram, p.RamReserve);
                SelectRam(budget!, p.ResidentGib);
                SelectRam(vramReserve!, p.VramReserve);
                (learn!.IsChecked, relaxed!.IsChecked) = (p.LearnPlacement, p.RelaxedDrafting);
                SelectTag(pleIo!, p.PleIo);
                SelectTag(drafter!, p.Drafter);
            }
        }
        // a row's value, or from's while it is not shown (or a KV list refilling)
        static T Of<T>(ComboBox? box, T kept) => box?.SelectedItem is ComboBoxItem { Tag: T v } ? v : kept;
        BasaltPreset Shown(string name) => new()
        {
            Name = name, Pack = Of(model, from.Pack), Vision = wantVision, Context = Of(context, from.Context), Kv = Of(kv, from.Kv),
            KvResident = Of(kvResident, from.KvResident), Spec = Of(spec, from.Spec), OneAtATime = Of(replies, from.OneAtATime),
            RamReserve = Of(ram, from.RamReserve), ResidentGib = Of(budget, from.ResidentGib), VramReserve = Of(vramReserve, from.VramReserve),
            Uncensored = uncensoredRow.Visibility == Visibility.Visible && uncensored.IsChecked == true, // a hidden row's switch is not saved
            // the 0.7.3 rows: as shown, the default while hidden (none on a connected PC: from's)
            PleIo = tableIoRow is null ? from.PleIo : tableIoRow.Visibility == Visibility.Visible ? Of(pleIo, "direct") : "direct",
            Drafter = drafterRow is null ? from.Drafter : drafterRow.Visibility == Visibility.Visible ? Of(drafter, "") : "",
            LearnPlacement = learnRow is null ? from.LearnPlacement : learnRow.Visibility == Visibility.Visible && learn!.IsChecked == true,
            RelaxedDrafting = relaxedRow is null ? from.RelaxedDrafting : relaxedRow.Visibility == Visibility.Visible && relaxed!.IsChecked == true,
        };
        void Wire(Action byHand, Func<bool> custom)
        {
            if (model is not null)
            {
                model.SelectionChanged += (_, _) => byHand();
                model.SelectionChanged += (_, _) => { if (custom()) Defaults(); };
            }
            context.SelectionChanged += (_, _) => byHand();
            foreach (var box in new[] { ram, kv, kvResident, spec, budget, vramReserve, pleIo, drafter, replies })
                if (box is not null)
                    box.SelectionChanged += (_, _) => byHand();
            foreach (var toggle in new[] { vision, uncensored, learn, relaxed })
                if (toggle is not null)
                {
                    toggle.Checked += (_, _) => byHand();
                    toggle.Unchecked += (_, _) => byHand();
                }
        }
        return (model, vision, context, ram is not null, Apply, Shown, Wire);
    }

    // Starting: the clock; running: the pack, context, VRAM and the last reply's speed.
    private string BasaltLive(TimeSpan since)
    {
        if (_basaltState == "starting")
            return $"Loading the model… {(int)since.TotalMinutes}:{since.Seconds:00}";
        var lines = new List<string>();
        if (_basaltPresetName.Length > 0)
            lines.Add("Preset " + _basaltPresetName);
        if (_basaltPack.Length > 0)
            lines.Add(Basalt.PackName(_basaltPack));
        if (_basaltContextSize > 0)
            lines.Add($"Context {_basaltContextSize / 1024}k");
        if (_basaltVram.Length > 0)
            lines.Add("VRAM " + _basaltVram);
        if (MultiReplyOn && _settings.ShareHost.Length == 0)
            lines.Add($"Multi: {_basaltSlots} replies at once");
        lines.Add(_basaltTps > 0 ? $"Last reply {_basaltTps:0} tok/s" : "No reply yet");
        return string.Join("\n", lines);
    }

    private async Task BasaltVramAsync()
    {
        var s = await SystemStats.CollectAsync(null, false);
        const double Gb = 1024.0 * 1024 * 1024;
        if (_basaltState != "running")
            return; // stopped while it sampled: off shows no VRAM
        _basaltVram = s is { VramUsed: { } used, VramTotal: { } total and > 0 } ? $"{used / Gb:0.0} / {total / Gb:0.0} GB" : "";
        if (_basaltPopoverLive is { } live && _basaltPopoverState == "running")
            live.Text = BasaltLive(TimeSpan.Zero);
    }

    // ---- the share: GET /share/basalt = the state and the packs, POST {"action":"start"|"stop"} (on the primary PC)

    // The packs are scanned before the UI thread is asked (a recursive scan, every few seconds per connected PC).
    private string BasaltJson(IReadOnlyList<string> packs) => JsonSerializer.Serialize(new
    {
        state = _basaltState, error = _basaltError, model = _basaltModel, pack = _basaltPack,
        packs = packs.Select(p => new { path = p, name = Basalt.PackName(p) }),
        vision = _settings.BasaltVision, context = _basaltContextSize > 0 ? _basaltContextSize : _settings.BasaltContext,
        presets = BasaltPresetsJson(packs), preset = _basaltState != "off" ? _basaltPresetName : _settings.BasaltPreset,
    });

    // UI thread: the presets another PC or the phone may name (vision too, so a connected PC's popover shows it).
    private object BasaltPresetsJson(IReadOnlyList<string> packs) =>
        BasaltPresetsFor(BasaltPresetList(), packs).Select(p => new { name = p.Name, pack = p.Pack, context = p.Context, vision = p.Vision }).ToList();

    // Another PC names a pack by path: only one of this PC's packs is started (a foreign path is refused before anything spawns).
    // Missing choices are this PC's saved ones; a named preset (one of this PC's, its pack too) gives them all. A remote start saves nothing.
    private async Task<ImageShare.Response> ServeBasaltAsync(ImageShare.Request request)
    {
        var packs = Basalt.FindPacks(BasaltModelsDir); // the share's thread, not the UI's
        if (request.Method == "GET")
            return new(200, await Dispatcher.InvokeAsync(() => BasaltJson(packs)));
        string? action = null, pack = null, presetName = null;
        bool? vision = null;
        int? context = null;
        try
        {
            var body = JsonNode.Parse(Encoding.UTF8.GetString(request.Body));
            (action, pack, vision, context, presetName) = ((string?)body?["action"], (string?)body?["pack"], (bool?)body?["vision"], (int?)body?["context"], (string?)body?["preset"]);
        }
        catch (Exception x) when (x is JsonException or InvalidOperationException or FormatException) { action = null; }
        if (action is not ("start" or "stop"))
            return ImageShare.Error(400, "The body is not {\"action\":\"start\"|\"stop\"}");
        return await await Dispatcher.InvokeAsync(async () =>
        {
            string? error;
            if (action == "start")
            {
                var preset = BasaltPresetNamed(_settings.BasaltPresets, presetName);
                if (presetName is { Length: > 0 } && preset is null)
                    return ImageShare.Error(400, "That preset is not one of the primary PC's Basalt presets");
                pack = preset?.Pack ?? (pack is { Length: > 0 } ? pack : BasaltDefaultPack(packs));
                if (packs.Count > 0 && !packs.Contains(pack, StringComparer.OrdinalIgnoreCase))
                    return ImageShare.Error(400, "That model is not one of the primary PC's Basalt models");
                error = await BasaltStartHereAsync(pack, vision ?? _settings.BasaltVision, context, preset); // no packs: its "No Basalt model found"
            }
            else
                error = await BasaltStopHereAsync();
            if (error is not null)
            {
                BasaltFailed(error);
                return ImageShare.Error(500, error);
            }
            return new ImageShare.Response(200, BasaltJson(packs));
        });
    }

    private (int Port, string Key) BasaltUpstream() => (_settings.BasaltPort, "");

    // A connected PC's call to the primary's /share/basalt; InvalidOperationException with the message when it fails.
    private async Task<string> BasaltShareAsync(HttpMethod method, object? payload)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        using var request = new HttpRequestMessage(method, ModelShare.ImagesUrl(_settings.ShareHost) + Basalt.SharePath);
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

    // A connected PC mirrors the primary's Basalt: its state, model, pack and context, and its packs for the popover.
    private void BasaltFromPrimary(string json)
    {
        JsonNode? reply = null;
        try { reply = JsonNode.Parse(json); }
        catch (JsonException) { }
        var (was, state) = (_basaltState, (string?)reply?["state"] is "starting" or "running" ? (string)reply!["state"]! : "off");
        if (state == "starting" && was != "starting")
            _basaltSince = DateTime.Now;
        _basaltState = state;
        (_basaltModel, _basaltError) = ((string?)reply?["model"] ?? "", (string?)reply?["error"] ?? "");
        if (reply?["packs"] is JsonArray packs)
            _basaltPacks = packs.Select(p => (string?)p?["path"]).OfType<string>().ToList();
        if (reply?["presets"] is JsonArray presets)
            _basaltPrimaryPresets = presets.Select(p => new BasaltPreset { Name = (string?)p?["name"] ?? "", Pack = (string?)p?["pack"] ?? "", Context = (int?)p?["context"] ?? 0, Vision = (bool?)p?["vision"] ?? true })
                .Where(p => p.Name.Length > 0).ToList();
        RefreshBasalt(); // off clears the pack, context and preset
        if (state != "off")
            (_basaltPack, _basaltContextSize, _basaltPresetName) = ((string?)reply?["pack"] ?? "", (int?)reply?["context"] ?? 0, (string?)reply?["preset"] ?? "");
        if (state == "running") // the model /health named, however it got there (one found running after the primary restarted never was "starting")
            EnsureBasaltWorker(); // (no change: nothing saved)
        if (was == "starting" && state == "running")
            Toast("Basalt is ready on the primary PC");
        else if (was == "starting" && state == "off" && (string?)reply?["error"] is { Length: > 0 } error)
            Toast("Basalt: " + error, "#FF667A");
    }

    // ---- --basalt-smoke (App.xaml.cs): the off-screen window with fake Spawn/Probe/Leftovers/Kill; nothing real starts.

    internal async Task<bool> BasaltSmoke()
    {
        await Task.Delay(300);
        bool Fail(string why) { Console.Error.WriteLine("basalt-smoke: " + why); return false; }
        _dialogsQuiet = true;
        var spawns = new List<string>();
        var killed = new List<int>();
        TaskCompletionSource<int>? server = null;
        var health = (Status: 0, Body: "");
        var probes = 0;
        Basalt.Spawn = (exe, args, _) =>
        {
            lock (spawns)
                spawns.Add(exe + " " + string.Join(' ', args));
            return (server = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        };
        Basalt.Probe = _ => { Interlocked.Increment(ref probes); return Task.FromResult(health); };
        Basalt.Leftovers = () => server is { Task.IsCompleted: false } ? [(4242, "basalt")] : [];
        Basalt.Kill = pid => { lock (killed) killed.Add(pid); server?.TrySetResult(0); };
        (Basalt.FreeRam, Basalt.SettleWindow) = (() => 0, TimeSpan.FromMilliseconds(10)); // a restart's RAM wait: level at once, short
        const string Ready = """{"status":"ok","model":"smoke-basalt","loaded":true,"loading":false}""";
        string Spawns() { lock (spawns) return string.Join("|", spawns); }
        async Task<bool> Until(Func<bool> done)
        {
            for (var i = 0; i < 100 && !done(); i++)
                await Task.Delay(100);
            return done();
        }
        string Pill() => AutomationProperties.GetName(BasaltPill);
        var tmp = Path.Combine(Path.GetTempPath(), "basalt-smoke-" + Guid.NewGuid().ToString("N"));
        var (one, two) = (Path.Combine(tmp, "one.basalt"), Path.Combine(tmp, "two", "Two.basalt"));
        Directory.CreateDirectory(Path.Combine(tmp, "two"));
        File.WriteAllText(one, "");
        File.WriteAllText(two, "");
        var exe = Path.Combine(tmp, "basalt.exe"); // never run: Spawn is fake; it exists, as BasaltStartHereAsync asks
        File.WriteAllText(exe, "");
        (_settings.BasaltModelsDir, _settings.BasaltExe, _settings.BasaltPort) = (tmp, exe, 18090);
        var runner = Strata.Runner; // checks 12-15 fake Strata's CLI
        try
        {
            // Answers the popover the next press opens: Preset, Model, Vision, Context (null = as shown), then Start or a dismissal.
            Task<bool> Answer(bool start, string? model = null, bool? vision = null, int? context = null, string? preset = null) => Dispatcher.InvokeAsync(async () =>
            {
                for (var i = 0; i < 100; i++)
                {
                    if (_basaltPopover is { IsOpen: true, Child: var dialog } && SmokeFind<ToggleButton>(dialog, t => "Vision".Equals(t.Tag)) is { } v)
                    {
                        if (preset is not null && SmokeFind<ComboBox>(dialog, c => "Preset".Equals(c.Tag)) is { } p)
                        {
                            p.SelectedItem = p.Items.OfType<ComboBoxItem>().First(i => i.Tag is List<BasaltPreset> g && g.Any(x => x.Name == preset));
                            SmokeFind<Slider>(dialog, s => "Context Preset".Equals(s.Tag))!.Value = ((List<BasaltPreset>)((ComboBoxItem)p.SelectedItem).Tag).FindIndex(x => x.Name == preset);
                        }
                        v.IsChecked = vision ?? v.IsChecked;
                        if (model is not null && SmokeFind<ComboBox>(dialog, c => "Model".Equals(c.Tag)) is { } m)
                            m.SelectedItem = m.Items.OfType<ComboBoxItem>().First(i => (string)i.Content == model);
                        if (context is { } size && SmokeFind<ComboBox>(dialog, c => "Context".Equals(c.Tag)) is { } box)
                            box.SelectedItem = box.Items.OfType<ComboBoxItem>().First(i => (int)i.Tag == size);
                        if (start)
                            SmokeClick(SmokeFind<Button>(dialog, b => b.Content as string == "Start")!);
                        else
                            _basaltPopover.IsOpen = false;
                        return true;
                    }
                    await Task.Delay(50);
                }
                return false;
            }).Task.Unwrap();
            async Task<bool> PressStart(bool start, string? model = null, bool? vision = null, int? context = null, string? preset = null)
            {
                var answer = Answer(start, model, vision, context, preset);
                await BasaltPressAsync();
                return await answer;
            }

            // 1. The pill starts grey "Basalt", off.
            if (BasaltText.Text != "Basalt" || BasaltDot.Fill != StrataGrey || Pill() != "Basalt: off")
                return Fail($"1: the pill starts as \"{BasaltText.Text}\" ({Pill()})");
            // 2. A press opens the popover with Model (2 packs), Vision, Context and Start, no Projection; a dismissal spawns nothing.
            SmokeClick(BasaltPill);
            if (_basaltPopover is not { IsOpen: true, Child: var offCard } || SmokeFind<ComboBox>(offCard, c => "Model".Equals(c.Tag)) is not { Items.Count: 2 }
                || SmokeFind<ToggleButton>(offCard, t => "Vision".Equals(t.Tag)) is null || SmokeFind<ComboBox>(offCard, c => "Context".Equals(c.Tag)) is null
                || SmokeFind<Button>(offCard, b => b.Content as string == "Start") is null || SmokeFind<ToggleButton>(offCard, t => "Projection".Equals(t.Tag)) is not null)
                return Fail("2: the popover does not show Model (2), Vision, Context and Start without Projection");
            _basaltPopover.IsOpen = false;
            if (!await PressStart(false) || Spawns().Length > 0 || _basaltState != "off")
                return Fail($"2: a dismissal: state {_basaltState}, spawns [{Spawns()}]");
            // 3. Start with Two, Vision off, 256k: the serve line, the amber clock, the choices saved.
            if (!await PressStart(true, "Two", false, 262144)
                || Spawns() != $@"{exe} serve --model {two} --port 18090 --max-context 262144 --kv int8 --fit-max-tokens --max-running 1 --spec 4 --vision off --ram-reserve-mib 4096"
                || !BasaltText.Text.StartsWith("Basalt 0:0") || BasaltDot.Fill != StrataAmber)
                return Fail($"3: after Start: \"{BasaltText.Text}\", spawns [{Spawns()}]");
            if (AppSettings.Load() is not { BasaltVision: false, BasaltContext: 262144 } saved || saved.BasaltPack != two)
                return Fail("3: Start did not save the choices");
            // 4. 503, then ready: running, and a "Basalt" worker on the local server with /health's model.
            health = (503, """{"status":"starting"}""");
            var seen = probes;
            if (!await Until(() => probes > seen) || _basaltState != "starting")
                return Fail($"4: a 503 health: state {_basaltState}");
            health = (200, Ready);
            ChatReadyText.Text = CodeReadyText.Text = "";
            if (!await Until(() => Pill() == "Basalt: running") || BasaltDot.Fill != StrataGreen)
                return Fail($"4: never running: \"{BasaltText.Text}\" ({Pill()})");
            if (ChatReadyText.Text != "Basalt loaded" || CodeReadyText.Text != "Basalt loaded")
                return Fail($"4: the ready pill says \"{ChatReadyText.Text}\" / \"{CodeReadyText.Text}\"");
            if (_cards.FirstOrDefault(c => c.IsCustom && c.Title == Basalt.WorkerTitle) is not { Config.Remote: { BaseUrl: "http://127.0.0.1:18090/v1", Model: "smoke-basalt" } } worker)
                return Fail("4: no Basalt worker on http://127.0.0.1:18090/v1 with model smoke-basalt");
            // 5. A reply on that worker: the pill shows its speed.
            BasaltReply(worker.Role, 88.4);
            if (BasaltText.Text != "Basalt 88 tok/s")
                return Fail($"5: the pill after a reply: \"{BasaltText.Text}\"");
            // 6. The running popover: the model, the context, Stop; Stop ends the server.
            SmokeClick(BasaltPill);
            if (_basaltPopover is not { IsOpen: true, Child: var runCard } || SmokeFind<TextBlock>(runCard, t => t.Text == "smoke-basalt") is null
                || SmokeFind<TextBlock>(runCard, t => t.Text.Contains("Context 256k")) is null || SmokeFind<Button>(runCard, b => b.Content as string == "Stop") is not { } stop)
                return Fail("6: the running popover does not show the model, the context and Stop");
            _basaltVram = "1.0 / 16.0 GB";
            SmokeClick(stop);
            if (!await Until(() => killed.Contains(4242) && _basaltState == "off") || Pill() != "Basalt: off")
                return Fail($"6: Stop: killed [{string.Join(",", killed)}], state {_basaltState}");
            if (_basaltPack != "" || _basaltContextSize != 0 || _basaltVram != "")
                return Fail($"6: off keeps pack \"{_basaltPack}\", context {_basaltContextSize}, VRAM \"{_basaltVram}\"");
            // 7. The server exits by itself while starting: off within two polls, its exit code toasted.
            health = (0, "");
            var e7 = await BasaltStartHereAsync(two, true);
            if (e7 is not null || _basaltState != "starting")
                return Fail($"7: the start: {e7}, state {_basaltState}");
            server!.SetResult(1);
            seen = probes;
            if (!await Until(() => _basaltState == "off") || probes - seen > 2 || !ToastsOf("Basalt: Basalt exited with code 1").Any())
                return Fail($"7: an exit while starting: state {_basaltState}, polls {probes - seen}, error \"{_basaltError}\"");
            // 8. A message to the Basalt worker while off starts it with the saved choices; the turn waits (spinner) until ready.
            lock (spawns) spawns.Clear();
            var ready = BasaltReadyForTurnAsync();
            if (!await Until(() => Spawns().Contains($"--model {two} ") && Spawns().Contains("--max-context 262144") && Spawns().Contains("--vision off")) || ready.IsCompleted
                || ChatStrataSpin.Visibility != Visibility.Visible)
                return Fail($"8: a message while off: spawns [{Spawns()}], waiting {!ready.IsCompleted}, spinner {ChatStrataSpin.Visibility}");
            health = (200, Ready);
            if (await Task.WhenAny(ready, Task.Delay(15000)) != ready || await ready is { } notReady || _basaltState != "running" || ChatStrataSpin.Visibility == Visibility.Visible)
                return Fail($"8: the turn's wait: done {ready.IsCompleted}, state {_basaltState}");
            await BasaltStopHereAsync();
            // 9. A Basalt already ready on the port (started by hand): the probe shows it running without a spawn.
            lock (spawns) spawns.Clear();
            await BasaltProbeAsync();
            if (_basaltState != "running" || Spawns().Length > 0)
                return Fail($"9: the probe: state {_basaltState}, spawns [{Spawns()}]");
            await BasaltStopHereAsync();
            // 10. A pack that is not one of this PC's is refused; with none on disk the popover says so and Start is disabled.
            health = (0, "");
            if (await BasaltStartHereAsync(@"C:\elsewhere\x.basalt", true) != "That model is not one of this PC's Basalt models" || Spawns().Length > 0 || _basaltState != "off")
                return Fail($"10: a foreign pack: spawns [{Spawns()}], state {_basaltState}");
            File.Delete(one);
            File.Delete(two);
            if (await BasaltStartHereAsync("", true) is not { } none || !none.StartsWith("No Basalt model found") || Spawns().Length > 0)
                return Fail($"10: no packs: spawns [{Spawns()}]");
            var opened = Answer(false);
            var pressed = BasaltPressAsync();
            if (_basaltPopover is not { IsOpen: true, Child: var emptyCard } || SmokeFind<TextBlock>(emptyCard, t => t.Text.StartsWith("No Basalt model found")) is null
                || SmokeFind<Button>(emptyCard, b => b.Content as string == "Start") is not { IsEnabled: false })
                return Fail("10: the popover with no packs does not say so or leaves Start enabled");
            if (!await opened || await Task.WhenAny(pressed, Task.Delay(5000)) != pressed || Spawns().Length > 0)
                return Fail("10: the popover with no packs");

            // One model on the GPU. Strata's CLI is faked as --strata-smoke fakes it; its calls go into spawns too, so the order shows.
            File.WriteAllText(two, "");
            var basaltAtLaunch = "";
            Strata.Runner = (_, _, args, _) =>
            {
                lock (spawns)
                    spawns.Add("strata " + string.Join(' ', args));
                if (args is ["launch", "--preset", ..])
                    basaltAtLaunch = _basaltState;
                return Task.FromResult(args switch
                {
                    ["launch", "--list-presets", ..] => (0, """{"ok": true, "presets": [{"name": "Best Speed"}]}"""),
                    ["launch", "--status", ..] => (0, """{"ok": true, "running": [{"name": "best-speed", "profile": "launch-best-speed", "state": "ready"}]}"""),
                    _ => (0, """{"ok": true}"""),
                });
            };
            async Task<string?> Running()
            {
                health = (200, Ready);
                if (await BasaltStartHereAsync(two, false) is { } error)
                    return error;
                if (!await Until(() => _basaltState == "running"))
                    return "Basalt never came up";
                lock (spawns) spawns.Clear();
                lock (killed) killed.Clear();
                return null;
            }
            bool Killed(int pid) { lock (killed) return killed.Contains(pid); }
            // 11. A local worker's turn makes Basalt leave; a Basalt worker's (a remote one) does not.
            var local = new RoleCard("cw-smoke-local", "Smoke local", custom: true) { Config = new WorkerSetting { Id = "cw-smoke-local", Title = "Smoke local", Custom = true } };
            _cards.Add(local);
            try
            {
                if (await Running() is { } e11) return Fail("11: " + e11);
                FreeGpuForChat(worker.Role);
                await Task.Delay(300);
                if (_basaltState != "running" || Killed(4242))
                    return Fail($"11: a Basalt worker's turn: state {_basaltState}, killed [{string.Join(",", killed)}]");
                FreeGpuForChat(local.Role);
                if (!await Until(() => Killed(4242) && _basaltState == "off"))
                    return Fail($"11: a local worker's turn: state {_basaltState}, killed [{string.Join(",", killed)}]");
            }
            finally { _cards.Remove(local); }
            // 12. Strata's start while Basalt runs: Basalt is off before Strata's launch.
            if (await Running() is { } e12) return Fail("12: " + e12);
            if (await StrataStartHereAsync(true, true) is { } strataError || basaltAtLaunch != "off" || !Killed(4242) || !Spawns().Contains("strata launch --preset"))
                return Fail($"12: Strata's start: Basalt {basaltAtLaunch} at the launch, killed [{string.Join(",", killed)}], calls [{Spawns()}]");
            await StrataStopHereAsync();
            // 13. Basalt's start while Strata runs: `launch --stop` before the spawn.
            lock (spawns) spawns.Clear();
            health = (0, "");
            _strataState = "running";
            await BasaltStartHereAsync(two, false);
            var calls = Spawns();
            if (calls.IndexOf("strata launch --stop") is not (>= 0 and var stopAt) || calls.IndexOf("basalt.exe serve") < stopAt || _strataState != "off")
                return Fail($"13: Basalt's start while Strata runs: [{calls}], Strata {_strataState}");
            await BasaltStopHereAsync();
            // 14. Unload all with Basalt off but a Basalt process left: it is ended, and nothing comes back after a picture.
            var leftovers = Basalt.Leftovers;
            Basalt.Leftovers = () => [(5151, "basalt")];
            _restoreBasalt = (two, false, 262144);
            try
            {
                await UnloadAllAsync();
                if (!Killed(5151) || _restoreBasalt is not null)
                    return Fail($"14: Unload all: killed [{string.Join(",", killed)}], restore {_restoreBasalt}");
            }
            finally { Basalt.Leftovers = leftovers; }
            // 15. A chat's picture pushes Basalt off and it comes back with the same pack and context; after the Images page's it stays off.
            var (keepBoth, loadedStub) = (_settings.ImageKeepBoth, _modelsLoadedStub);
            try
            {
                (_settings.ImageKeepBoth, _modelsLoadedStub) = (false, () => false);
                foreach (var chat in new[] { true, false }) // only a chat's own picture brings Basalt back, not the Images page's
                {
                    if (await Running() is { } e15) return Fail("15: " + e15);
                    try { await StartImageServerAsync([], CancellationToken.None); }
                    catch (Exception) { } // no sd-server in the smoke's data folder: only the make-way before it matters
                    if (_basaltState != "off" || !Killed(4242) || _restoreBasalt is not var (pack, _, context) || pack != two || context != 262144)
                        return Fail($"15: the picture: state {_basaltState}, restore {_restoreBasalt}");
                    lock (spawns) spawns.Clear();
                    _chatPicture = chat;
                    try { await RestoreAfterImageAsync(); }
                    finally { _chatPicture = false; }
                    var again = Spawns().Contains($"--model {two} ") && Spawns().Contains("--max-context 262144");
                    if (again != chat || _restoreBasalt is not null)
                        return Fail($"15: the restore after a picture (chat {chat}): spawns [{Spawns()}]");
                    await BasaltStopHereAsync();
                }
            }
            finally { (_settings.ImageKeepBoth, _modelsLoadedStub) = (keepBoth, loadedStub); }

            // 16. The server started here exits once running: the pill goes off and says so.
            if (await Running() is { } e16) return Fail("16: " + e16);
            server!.SetResult(3);
            if (!await Until(() => _basaltState == "off") || !ToastsOf("Basalt: Basalt stopped").Any() || _basaltPack != "")
                return Fail($"16: an exit while running: state {_basaltState}, pack \"{_basaltPack}\"");
            // 17. A look while a stop is ending the server (it still answers ready) leaves the pill off.
            if (await Running() is { } e17) return Fail("17: " + e17);
            using (var gate = new ManualResetEventSlim())
            {
                var kill = Basalt.Kill;
                Basalt.Kill = pid => { gate.Wait(5000); kill(pid); };
                var stopping = BasaltStopHereAsync();
                await BasaltProbeAsync();
                var during = _basaltState;
                gate.Set();
                await stopping;
                Basalt.Kill = kill;
                if (during != "off" || _basaltState != "off")
                    return Fail($"17: a probe during the stop: {during}, then {_basaltState}");
            }
            // 18. No basalt.exe at the setting's path: said so, nothing spawns.
            lock (spawns) spawns.Clear();
            _settings.BasaltExe = Path.Combine(tmp, "missing.exe");
            var e18 = await BasaltStartHereAsync(two, false);
            _settings.BasaltExe = exe;
            if (e18 != "Basalt not found at " + Path.Combine(tmp, "missing.exe") || Spawns().Length > 0 || _basaltState != "off")
                return Fail($"18: a missing exe: \"{e18}\", spawns [{Spawns()}]");
            // 19. A start with a pack that is not in the list does not save it.
            _settings.BasaltPack = two;
            _settings.Save();
            await BasaltStartAsync(@"C:\elsewhere\x.basalt", true);
            if (AppSettings.Load().BasaltPack != two || _settings.BasaltPack != two || Spawns().Length > 0)
                return Fail($"19: a foreign pack was saved: {AppSettings.Load().BasaltPack}");
            // 20. A Basalt found running (not started here) that a picture pushes off comes back with the saved pack; with the saved
            // pack gone from disk, with the first one.
            (keepBoth, loadedStub) = (_settings.ImageKeepBoth, _modelsLoadedStub);
            try
            {
                foreach (var saved20 in new[] { two, Path.Combine(tmp, "gone.basalt") })
                {
                    (_settings.BasaltPack, health) = (saved20, (200, Ready));
                    await BasaltProbeAsync();
                    (_settings.ImageKeepBoth, _modelsLoadedStub, _restoreBasalt) = (false, () => false, null);
                    try { await StartImageServerAsync([], CancellationToken.None); }
                    catch (Exception) { }
                    if (_restoreBasalt is not var (found, _, _) || found != two)
                        return Fail($"20: the restore of a Basalt found running (saved {saved20}): {_restoreBasalt}");
                    _restoreBasalt = null;
                }
            }
            finally { (_settings.ImageKeepBoth, _modelsLoadedStub) = (keepBoth, loadedStub); }
            await BasaltStopHereAsync();

            // 21. The share on the primary: GET lists the packs; a listed pack starts with its context and is not saved; a foreign
            // pack is 400 and nothing spawns; with no packs on disk, 500.
            (_settings.BasaltPack, health) = ("", (0, ""));
            _settings.Save();
            lock (spawns) spawns.Clear();
            ImageShare.Request Share(string method, string body) => new(method, Basalt.SharePath, new(), Encoding.UTF8.GetBytes(body));
            if (await ServeBasaltAsync(Share("GET", "")) is not { Status: 200 } listed || !listed.Json.Contains(JsonSerializer.Serialize(two)))
                return Fail("21: GET does not list the packs");
            var s21 = await ServeBasaltAsync(Share("POST", $$"""{"action":"start","pack":{{JsonSerializer.Serialize(two)}},"context":98304}"""));
            if (s21.Status != 200 || !Spawns().Contains($"--model {two} ") || !Spawns().Contains("--max-context 98304") || _settings.BasaltPack != "" || AppSettings.Load().BasaltPack != "")
                return Fail($"21: a listed pack: {s21}, spawns [{Spawns()}], saved \"{_settings.BasaltPack}\"");
            await ServeBasaltAsync(Share("POST", """{"action":"stop"}"""));
            lock (spawns) spawns.Clear();
            if (await ServeBasaltAsync(Share("POST", """{"action":"start","pack":"C:\\Windows\\x.basalt"}""")) is not { Status: 400 } refused
                || !refused.Json.Contains("not one of the primary PC") || Spawns().Length > 0 || _basaltState != "off")
                return Fail($"21: a foreign pack: spawns [{Spawns()}], state {_basaltState}");
            File.Delete(two);
            if (await ServeBasaltAsync(Share("POST", """{"action":"start"}""")) is not { Status: 500 } none21 || !none21.Json.Contains("No Basalt model found") || Spawns().Length > 0)
                return Fail($"21: no packs: spawns [{Spawns()}]");
            File.WriteAllText(two, "");

            // 22. A connected PC against a fake primary: the popover lists the primary's pack, Start and Stop and a turn's start go
            // to /share/basalt, nothing spawns here, and the Basalt worker points at the primary's /basalt/v1.
            var asked = new List<string>();
            var primaryState = "off";
            string Asked() { lock (asked) return string.Join("|", asked); }
            using var primary = new ImageShare.Server(System.Net.IPAddress.Loopback, ModelShare.ImagePort, 1, () => "smoke-key", (r, _) =>
            {
                var text = Encoding.UTF8.GetString(r.Body);
                lock (asked)
                    asked.Add(r.Method + " " + r.Path + " " + text);
                if (r.Method == "POST")
                    primaryState = text.Contains("\"start\"") ? "starting" : "off";
                return Task.FromResult(new ImageShare.Response(200, JsonSerializer.Serialize(new { state = primaryState, error = "", model = primaryState == "running" ? "smoke-primary" : "",
                    pack = @"P:\a.basalt", packs = new[] { new { path = @"P:\a.basalt", name = "a" } }, vision = true, context = 131072,
                    presets = new[] { new { name = "Remote fast", pack = @"P:\a.basalt", context = 98304, vision = false } } })));
            });
            var (host, keyBefore) = (_settings.ShareHost, Environment.GetEnvironmentVariable(ModelShare.KeyEnv));
            try
            {
                _settings.ShareHost = "127.0.0.1";
                Environment.SetEnvironmentVariable(ModelShare.KeyEnv, "smoke-key");
                lock (spawns) spawns.Clear();
                if (!await PressStart(true, "a", true) || !Asked().Contains("POST /share/basalt {\"action\":\"start\",\"pack\":\"P:\\\\a.basalt\",\"vision\":true,\"context\":") || Spawns().Length > 0)
                    return Fail($"22: the connected start asked [{Asked()}], spawned [{Spawns()}]");
                if (worker.Config.Remote is not { KeyEnv: ModelShare.KeyEnv } wr || wr.BaseUrl != $"http://127.0.0.1:{ModelShare.ImagePort}/basalt/v1")
                    return Fail($"22: the Basalt worker: {worker.Config.Remote}");
                if (_settings.ChatWorker != worker.Role || _settings.CodeTalkWorker != worker.Role || !_settings.ChatCards.Contains(worker.Role))
                    return Fail($"22: the pill's start did not pick the Basalt worker: chat {_settings.ChatWorker}, code {_settings.CodeTalkWorker}");
                primaryState = "running";
                if (!await Until(() => Pill() == "Basalt: running") || worker.Config.Remote?.Model != "smoke-primary")
                    return Fail($"22: never showed the primary's running Basalt: {Pill()}, worker {worker.Config.Remote}");
                await BasaltPressAsync();
                if (!Asked().Contains("POST /share/basalt {\"action\":\"stop\"}") || Pill() != "Basalt: off")
                    return Fail($"22: the connected Stop: asked [{Asked()}], {Pill()}");
                lock (asked) asked.Clear();
                if (!await PressStart(true, preset: "Remote fast") || !Asked().Contains("\"vision\":false,\"context\":98304,\"preset\":\"Remote fast\"}") || Spawns().Length > 0)
                    return Fail($"22: the connected start with the primary's preset asked [{Asked()}], spawned [{Spawns()}]");
                await BasaltPressAsync(); // starting: the press stops it
                lock (asked) asked.Clear();
                var turn = BasaltReadyForTurnAsync();
                if (!await Until(() => Asked().Contains("POST /share/basalt {\"action\":\"start\"")))
                    return Fail($"22: a turn on the connected PC asked [{Asked()}]");
                primaryState = "running";
                if (await Task.WhenAny(turn, Task.Delay(15000)) != turn || await turn is { } notReady22 || Spawns().Length > 0)
                    return Fail($"22: the turn's wait: done {turn.IsCompleted}, spawns [{Spawns()}]");
                await BasaltPressAsync();
            }
            finally
            {
                _settings.ShareHost = host;
                Environment.SetEnvironmentVariable(ModelShare.KeyEnv, keyBefore);
            }

            // Looks held in flight: the fake /health answers only when told to.
            var probe = Basalt.Probe;
            var leftovers23 = Basalt.Leftovers;
            try
            {
                // 23. Unload all while a look at a Basalt started by hand (the pill off) is in flight: it answers ready after the
                // sweep ended the server, and the pill stays off.
                var held = new TaskCompletionSource<(int, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
                Basalt.Probe = _ => { Interlocked.Increment(ref probes); return held.Task; };
                Basalt.Leftovers = () => [(6161, "basalt")];
                lock (killed) killed.Clear();
                var look = BasaltProbeAsync();
                await UnloadAllAsync();
                held.SetResult((200, Ready));
                await look;
                if (_basaltState != "off" || !Killed(6161))
                    return Fail($"23: Unload all during a look: state {_basaltState}, killed [{string.Join(",", killed)}]");
                Basalt.Leftovers = leftovers23;
                // 24. The server exits just after /health answered ready: the pill goes off, not running.
                var answered = new TaskCompletionSource<(int, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
                Basalt.Probe = _ => { Interlocked.Increment(ref probes); return answered.Task; };
                seen = probes;
                if (await BasaltStartHereAsync(two, false) is { } e24 || !await Until(() => probes > seen))
                    return Fail($"24: the start was never polled: {_basaltState}");
                server!.SetResult(1);
                await Task.Delay(200); // its end is seen while still starting
                answered.SetResult((200, Ready));
                if (!await Until(() => _basaltState == "off"))
                    return Fail($"24: a server that ended after answering ready: state {_basaltState}");
            // 25. A Basalt found running (not spawned here) that dies: two looks that find it down turn the pill off.
            Basalt.Probe = _ => Task.FromResult((200, Ready));
            await BasaltProbeAsync();
            if (_basaltState != "running")
                return Fail($"25: the found Basalt is not running: {_basaltState}");
            Basalt.Probe = _ => Task.FromResult((0, ""));
            await BasaltCheckRunningAsync();
            var afterOne = _basaltState;
            await BasaltCheckRunningAsync();
            if (afterOne != "running" || _basaltState != "off")
                return Fail($"25: a found Basalt that died: after one look {afterOne}, after two {_basaltState}");
            }
            finally { (Basalt.Probe, Basalt.Leftovers) = (probe, leftovers23); }

            // 26. Presets: one with kv fp8, spec 0 and 96k chosen in the popover starts with its values and saves them; one whose pack
            // is gone is not listed; Model by hand is Custom again (the kv and spec stay); the share starts one by name; an unknown
            // name, or one whose pack is gone, is 400.
            File.WriteAllText(one, "");
            health = (0, "");
            _settings.BasaltPresets = [new() { Name = "Fast", Pack = two, Context = 98304, Kv = "fp8", Spec = 0, Vision = false, OneAtATime = false, RamReserve = 10240 },
                new() { Name = "Gone", Pack = Path.Combine(tmp, "gone.basalt") }];
            (_settings.BasaltPreset, _settings.BasaltKv, _settings.BasaltSpec, _settings.BasaltContext, _settings.BasaltPack, _settings.BasaltVision) = ("", "int8", 4, 131072, one, true);
            lock (spawns) spawns.Clear();
            var fast = $"--port 18090 --max-context 98304 --kv fp8 --fit-max-tokens --max-running 5 --vision off --ram-reserve-mib 10240";
            var metrics = Basalt.Metrics;
            Basalt.Metrics = _ => Task.FromResult((200, """{"live":{"slots":{"total":3,"active":0,"queue_depth":0}}}"""));
            if (!await PressStart(true, preset: "Fast") || Spawns() != $"{exe} serve --model {two} {fast}")
                return Fail($"26: the preset's start: spawns [{Spawns()}]");
            if (AppSettings.Load() is not { BasaltPreset: "Fast", BasaltKv: "fp8", BasaltSpec: 0, BasaltOneAtATime: false, BasaltContext: 98304, BasaltVision: false, BasaltRamReserve: 10240 } saved26 || saved26.BasaltPack != two)
                return Fail("26: the preset's start did not save its values");
            health = (200, Ready);
            if (!await Until(() => _basaltState == "running") || !BasaltLive(TimeSpan.Zero).StartsWith("Preset Fast\n"))
                return Fail($"26: the running details: {BasaltLive(TimeSpan.Zero)}");
            // Multi: the slots Basalt reports, in the details; 1 again once it stops
            if (!await Until(() => BasaltSlots == 3) || !BasaltLive(TimeSpan.Zero).Contains("\nMulti: 3 replies at once\n"))
                return Fail($"26: Multi's slots {BasaltSlots}, details: {BasaltLive(TimeSpan.Zero)}");
            await BasaltStopHereAsync();
            Basalt.Metrics = metrics;
            if (BasaltSlots != 1)
                return Fail($"26: the slots after the stop: {BasaltSlots}");
            health = (0, "");
            SmokeClick(BasaltPill);
            if (_basaltPopover is not { IsOpen: true, Child: var card26 } || SmokeFind<ComboBox>(card26, c => "Preset".Equals(c.Tag)) is not { Items.Count: 2 } presetBox
                || (presetBox.SelectedItem as ComboBoxItem)?.Content as string != "Fast" || SmokeFind<ComboBox>(card26, c => "Model".Equals(c.Tag)) is not { } modelBox
                || SmokeFind<ComboBox>(card26, c => "RAM reserve".Equals(c.Tag)) is not { Items.Count: 8, SelectedItem: ComboBoxItem { Content: "10 GB" } }
                || SmokeFind<Slider>(card26, s => "Context Preset".Equals(s.Tag)) is not { Maximum: 0, IsEnabled: false, Parent: StackPanel { Visibility: Visibility.Visible } }
                || SmokeFind<TextBlock>(card26, t => t.Text == "96K") is null)
                return Fail("26: the popover does not show Custom and Fast, Fast chosen with its 10 GB RAM reserve and a still 96K slider");
            modelBox.SelectedItem = modelBox.Items.OfType<ComboBoxItem>().First(i => (string)i.Content == "one");
            if ((presetBox.SelectedItem as ComboBoxItem)?.Content as string != "Custom")
                return Fail("26: Model by hand left the preset chosen");
            // Replies at once: refused while a reply runs (the choice goes back), taken otherwise
            var replies26 = SmokeFind<ComboBox>(card26, c => "Replies at once".Equals(c.Tag))!;
            _chatBusy = true;
            replies26.SelectedIndex = 0;
            _chatBusy = false;
            var refused26 = replies26.SelectedIndex;
            replies26.SelectedIndex = 0;
            var taken26 = replies26.SelectedIndex;
            replies26.SelectedIndex = 1;
            if ((refused26, taken26, replies26.SelectedIndex) != (1, 0, 1))
                return Fail($"26: Replies at once: busy {refused26}, idle {taken26}, back {replies26.SelectedIndex}");
            lock (spawns) spawns.Clear();
            SmokeClick(SmokeFind<Button>(card26, b => b.Content as string == "Start")!);
            if (!await Until(() => Spawns().Length > 0) || Spawns() != $"{exe} serve --model {one} {fast}" || AppSettings.Load().BasaltPreset != "")
                return Fail($"26: Custom after the preset: spawns [{Spawns()}], saved preset \"{AppSettings.Load().BasaltPreset}\"");
            await BasaltStopHereAsync();
            // the RAM reserve by hand is Custom again, and starts and saves its value
            SmokeClick(BasaltPill);
            if (_basaltPopover is not { IsOpen: true, Child: var card26b } || SmokeFind<ComboBox>(card26b, c => "Preset".Equals(c.Tag)) is not { } presetB
                || SmokeFind<ComboBox>(card26b, c => "RAM reserve".Equals(c.Tag)) is not { } ramBox)
                return Fail("26: the popover did not open again");
            presetB.SelectedIndex = 1; // Fast
            ramBox.SelectedItem = ramBox.Items.OfType<ComboBoxItem>().First(i => (string)i.Content == "6 GB");
            if ((presetB.SelectedItem as ComboBoxItem)?.Content as string != "Custom")
                return Fail("26: the RAM reserve by hand left the preset chosen");
            lock (spawns) spawns.Clear();
            SmokeClick(SmokeFind<Button>(card26b, b => b.Content as string == "Start")!);
            if (!await Until(() => Spawns().Length > 0) || !Spawns().EndsWith("--ram-reserve-mib 6144") || AppSettings.Load().BasaltRamReserve != 6144)
                return Fail($"26: the RAM reserve by hand: spawns [{Spawns()}], saved {AppSettings.Load().BasaltRamReserve}");
            await BasaltStopHereAsync();
            _settings.BasaltRamReserve = Basalt.DefaultRamReserve;
            (_settings.BasaltKv, _settings.BasaltSpec) = ("int8", 4);
            lock (spawns) spawns.Clear();
            if (await ServeBasaltAsync(Share("GET", "")) is not { Status: 200 } listed26 || !listed26.Json.Contains("\"presets\":[{\"name\":\"Fast\"") || listed26.Json.Contains("Gone"))
                return Fail("26: GET does not list Fast alone");
            if (await ServeBasaltAsync(Share("POST", """{"action":"start","preset":"Fast"}""")) is not { Status: 200 } || Spawns() != $"{exe} serve --model {two} {fast}")
                return Fail($"26: the share's start with Fast: spawns [{Spawns()}]");
            await ServeBasaltAsync(Share("POST", """{"action":"stop"}"""));
            lock (spawns) spawns.Clear();
            foreach (var bad in new[] { "Nope", "Gone" })
                if (await ServeBasaltAsync(Share("POST", $$"""{"action":"start","preset":"{{bad}}"}""")) is not { Status: 400 } || Spawns().Length > 0 || _basaltState != "off")
                    return Fail($"26: the preset {bad} was not refused: spawns [{Spawns()}]");

            // 27. "A | 128K" and "A | 256K" are one Preset entry "A" with a two-position Context Preset slider; position 1 applies
            // 256K and Start reports the full name; reopened, A at 256K is chosen; Context by hand is Custom, the slider hidden.
            _settings.BasaltPresets = [new() { Name = "A | 128K", Pack = two, Context = 131072 }, new() { Name = "A | 256K", Pack = two, Context = 262144 }];
            _settings.BasaltPreset = "";
            SmokeClick(BasaltPill);
            if (_basaltPopover is not { IsOpen: true, Child: var card27 } || SmokeFind<ComboBox>(card27, c => "Preset".Equals(c.Tag)) is not { Items.Count: 2 } preset27
                || (preset27.Items[1] as ComboBoxItem)?.Content as string != "A" || SmokeFind<Slider>(card27, s => "Context Preset".Equals(s.Tag)) is not { } slider27
                || SmokeFind<ComboBox>(card27, c => "Context".Equals(c.Tag)) is not { } context27)
                return Fail("27: \"A | 128K\" and \"A | 256K\" are not one Preset entry \"A\"");
            preset27.SelectedIndex = 1;
            if (slider27 is not { Maximum: 1, Value: 0, IsEnabled: true, Parent: StackPanel { Visibility: Visibility.Visible } } || (context27.SelectedItem as ComboBoxItem)?.Tag is not 131072)
                return Fail("27: A does not show a two-position slider at 128K");
            slider27.Value = 1;
            if ((context27.SelectedItem as ComboBoxItem)?.Tag is not 262144 || SmokeFind<TextBlock>(card27, t => t.Text == "256K") is null)
                return Fail("27: the slider at 1 did not apply 256K");
            lock (spawns) spawns.Clear();
            SmokeClick(SmokeFind<Button>(card27, b => b.Content as string == "Start")!);
            if (!await Until(() => Spawns().Length > 0) || !Spawns().Contains("--max-context 262144") || AppSettings.Load().BasaltPreset != "A | 256K")
                return Fail($"27: the start: spawns [{Spawns()}], saved preset \"{AppSettings.Load().BasaltPreset}\"");
            await BasaltStopHereAsync();
            SmokeClick(BasaltPill);
            if (_basaltPopover is not { IsOpen: true, Child: var card27b } || SmokeFind<ComboBox>(card27b, c => "Preset".Equals(c.Tag)) is not { SelectedIndex: 1 } preset27b
                || SmokeFind<Slider>(card27b, s => "Context Preset".Equals(s.Tag)) is not { Value: 1 } slider27b || SmokeFind<ComboBox>(card27b, c => "Context".Equals(c.Tag)) is not { } context27b)
                return Fail("27: reopened, A at 256K is not chosen");
            context27b.SelectedItem = context27b.Items.OfType<ComboBoxItem>().First(i => (int)i.Tag == 65536);
            if (preset27b.SelectedIndex != 0 || slider27b.Parent is not StackPanel { Visibility: Visibility.Collapsed })
                return Fail("27: Context by hand did not go back to Custom with the slider hidden");
            _basaltPopover.IsOpen = false;

            // 28. Save as preset…: every row as shown (A | 128K applied, then changed by hand); the popover then shows it chosen.
            // Delete removes it.
            _settings.BasaltPresets = [new() { Name = "A | 128K", Pack = two, Context = 131072, Spec = 2, KvResident = 32768, VramReserve = 1536 }];
            _settings.BasaltPreset = "A | 128K";
            SmokeClick(BasaltPill);
            if (_basaltPopover is not { IsOpen: true, Child: var card28 } || SmokeFind<ComboBox>(card28, c => "Preset".Equals(c.Tag)) is not { SelectedIndex: 1 }
                || SmokeFind<ComboBox>(card28, c => "Context".Equals(c.Tag)) is not { } context28 || SmokeFind<ComboBox>(card28, c => "RAM reserve".Equals(c.Tag)) is not { } ram28
                || SmokeFind<ComboBox>(card28, c => "Model".Equals(c.Tag)) is not { } model28 || SmokeFind<ToggleButton>(card28, t => "Vision".Equals(t.Tag)) is not { } vision28)
                return Fail("28: the popover did not open on A | 128K");
            model28.SelectedItem = model28.Items.OfType<ComboBoxItem>().First(i => (string)i.Content == "one");
            vision28.IsChecked = false;
            context28.SelectedItem = context28.Items.OfType<ComboBoxItem>().First(i => (int)i.Tag == 65536);
            ram28.SelectedItem = ram28.Items.OfType<ComboBoxItem>().First(i => (string)i.Content == "6 GB");
            foreach (var (tag, to) in new[] { ("KV", "fp16"), ("KV resident", "96K") })
            {
                var box28 = SmokeFind<ComboBox>(card28, c => tag.Equals(c.Tag))!;
                box28.SelectedItem = box28.Items.OfType<ComboBoxItem>().First(i => (string)i.Content == to);
            }
            var ask = _codeChoice;
            _codeChoice = _ => "B | 64K"; // the name, and yes
            SmokeClick(SmokeFind<Button>(card28, b => b.Content as string == "Save as preset…")!);
            if (_settings.BasaltPresets.Find(p => p.Name == "B | 64K") is not { Context: 65536, Vision: false, RamReserve: 6144, Kv: "fp16", KvResident: 98304, Spec: 2, VramReserve: 1536 } b28 || b28.Pack != one
                || AppSettings.Load() is not { BasaltPreset: "B | 64K", BasaltPresets.Count: 2 }
                || _basaltPopover is not { IsOpen: true, Child: var card28b } || SmokeFind<ComboBox>(card28b, c => "Preset".Equals(c.Tag)) is not { SelectedItem: ComboBoxItem { Content: "B" } }
                || SmokeFind<ComboBox>(card28b, c => "Context".Equals(c.Tag))?.SelectedItem is not ComboBoxItem { Tag: 65536 })
                return Fail("28: Save as preset did not add B | 64K with the controls' values, chosen");
            SmokeClick(SmokeFind<Button>(card28b, b => "Delete preset".Equals(b.Tag))!);
            _codeChoice = ask;
            if (_settings.BasaltPresets.Any(p => p.Name == "B | 64K") || AppSettings.Load() is not { BasaltPreset: "", BasaltPresets.Count: 1 } || _basaltPopover is not { Child: var card28c }
                || SmokeFind<ComboBox>(card28c, c => "Preset".Equals(c.Tag)) is not { Items.Count: 2, SelectedIndex: 0 })
                return Fail("28: Delete did not remove B | 64K");
            _basaltPopover.IsOpen = false;

            // 28b. A pack without a vision projector: Vision off and locked, and a start asked for vision sends --vision off with a
            // toast; a pack with one gives Vision back, and its start sends --vision dynamic.
            var (nv, wv) = (Path.Combine(tmp, "nv.basalt"), Path.Combine(tmp, "wv.basalt"));
            Basalt.WriteTestPack(nv, "qwen4exp");
            Basalt.WriteTestPack(wv, "qwen4exp", vision: true);
            (_settings.BasaltPreset, _settings.BasaltPack, _settings.BasaltVision) = ("", nv, true);
            SmokeClick(BasaltPill);
            if (_basaltPopover is not { IsOpen: true, Child: var card28d } || SmokeFind<ToggleButton>(card28d, t => "Vision".Equals(t.Tag)) is not { IsEnabled: false, IsChecked: false } vision28d
                || SmokeFind<ComboBox>(card28d, c => "Model".Equals(c.Tag)) is not { } model28d)
                return Fail("28b: a pack without a projector does not lock Vision off");
            model28d.SelectedItem = model28d.Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == wv);
            if (vision28d is not { IsEnabled: true, IsChecked: true })
                return Fail("28b: a pack with a projector does not give Vision back");
            _basaltPopover.IsOpen = false;
            foreach (var (pack, want) in new[] { (nv, "--vision off"), (wv, "--vision dynamic") })
            {
                lock (spawns) spawns.Clear();
                var e28 = await BasaltStartHereAsync(pack, true);
                if (e28 is not null || !await Until(() => Spawns().Length > 0) || !Spawns().Contains(want)
                    || (pack == nv && !ToastsOf("Basalt: nv has no vision projector, so it starts text only").Any()))
                    return Fail($"28b: the start of {Path.GetFileName(pack)}: {e28}, spawns [{Spawns()}]");
                await BasaltStopHereAsync();
            }
            File.Delete(nv);
            File.Delete(wv);

            // 29. A Flash Next pack (qwen4exp) refuses fp8: a saved fp8 shows KV int8 with no fp8 listed, and Start sends it, with the
            // 32K KV resident such a pack defaults to; a preset sets both rows, and either by hand is Custom again.
            var q = Path.Combine(tmp, "q.basalt");
            Basalt.WriteTestPack(q, "qwen4exp");
            _settings.BasaltPresets = [new() { Name = "Q | 64K", Pack = q, Context = 65536, Kv = "k8v5", KvResident = 65536 }];
            (_settings.BasaltPreset, _settings.BasaltPack, _settings.BasaltKv, _settings.BasaltKvResident) = ("", q, "fp8", 0);
            SmokeClick(BasaltPill);
            if (_basaltPopover is not { IsOpen: true, Child: var card29 } || SmokeFind<ComboBox>(card29, c => "KV".Equals(c.Tag)) is not { } kv29
                || kv29.Items.OfType<ComboBoxItem>().Any(i => (string)i.Tag == "fp8") || (kv29.SelectedItem as ComboBoxItem)?.Tag as string != "int8"
                || SmokeFind<ComboBox>(card29, c => "KV resident".Equals(c.Tag))?.SelectedItem is not ComboBoxItem { Tag: 32768, Content: "32K" })
                return Fail("29: a qwen4exp pack with a saved fp8 does not show KV int8 without fp8 and KV resident 32K");
            lock (spawns) spawns.Clear();
            SmokeClick(SmokeFind<Button>(card29, b => b.Content as string == "Start")!);
            if (!await Until(() => Spawns().Length > 0) || !Spawns().Contains("--kv int8 --fit-max-tokens --kv-resident 32768 ") || AppSettings.Load() is not { BasaltKv: "int8", BasaltKvResident: 32768 })
                return Fail($"29: the start: spawns [{Spawns()}]");
            await BasaltStopHereAsync();
            SmokeClick(BasaltPill);
            if (_basaltPopover is not { IsOpen: true, Child: var card29b } || SmokeFind<ComboBox>(card29b, c => "Preset".Equals(c.Tag)) is not { } preset29
                || SmokeFind<ComboBox>(card29b, c => "KV".Equals(c.Tag)) is not { } kv29b || SmokeFind<ComboBox>(card29b, c => "KV resident".Equals(c.Tag)) is not { } res29)
                return Fail("29: the popover did not open again");
            foreach (var (box, to) in new[] { (kv29b, "fp16"), (res29, "96K") })
            {
                preset29.SelectedIndex = 1; // Q
                if ((kv29b.SelectedItem as ComboBoxItem)?.Tag as string != "k8v5" || (res29.SelectedItem as ComboBoxItem)?.Tag is not 65536)
                    return Fail("29: the preset Q did not set KV k8v5 and KV resident 64K");
                box.SelectedItem = box.Items.OfType<ComboBoxItem>().First(i => (string)i.Content == to);
                if (preset29.SelectedIndex != 0)
                    return Fail($"29: {box.Tag} by hand left the preset chosen");
            }
            _basaltPopover.IsOpen = false;

            // 30. Every engine row: a preset applied and saved unchanged is the same preset, field by field; Model switched on
            // Custom takes the family's defaults; the RAM guard Off with Auto takes 35 GB; a Custom start sends every row.
            var fn = Path.Combine(tmp, "Qwen3.8-Flash-Next.basalt");
            Basalt.WriteTestPack(fn, "qwen4exp");
            var f30 = new BasaltPreset { Name = "F | 128K", Pack = fn, Context = 131072, Kv = "int8", Spec = 4, Vision = false, OneAtATime = true, RamReserve = 0, KvResident = 32768, ResidentGib = 35, VramReserve = 1536 };
            (_settings.BasaltPresets, _settings.BasaltPreset) = ([f30], f30.Name);
            var json30 = JsonSerializer.Serialize(f30);
            SmokeClick(BasaltPill);
            ask = _codeChoice;
            _codeChoice = _ => "F | 128K"; // the name, and yes to replacing it
            if (_basaltPopover is not { IsOpen: true, Child: var card30 })
                return Fail("30: the popover did not open on F | 128K");
            SmokeClick(SmokeFind<Button>(card30, b => b.Content as string == "Save as preset…")!);
            _codeChoice = ask;
            if (_settings.BasaltPresets is not [var f30b] || JsonSerializer.Serialize(f30b) != json30)
                return Fail($"30: F | 128K saved unchanged is not identical: {JsonSerializer.Serialize(_settings.BasaltPresets)}");
            ComboBox Box30(string tag) => SmokeFind<ComboBox>(_basaltPopover!.Child, c => tag.Equals(c.Tag))!;
            int At30(string tag) => (int)((ComboBoxItem)Box30(tag).SelectedItem).Tag;
            Box30("Preset").SelectedIndex = 0;
            Box30("Model").SelectedItem = Box30("Model").Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == q);
            if ((At30("Spec"), At30("RAM reserve"), At30("KV resident"), At30("RAM for experts")) != (12, 4096, 32768, 0))
                return Fail($"30: Qwen4 on Custom: spec {At30("Spec")}, ram {At30("RAM reserve")}, resident {At30("KV resident")}, experts {At30("RAM for experts")}");
            Box30("Model").SelectedItem = Box30("Model").Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == fn);
            if ((At30("Spec"), At30("RAM reserve"), At30("RAM for experts")) != (4, 0, 35))
                return Fail($"30: Flash Next on Custom: spec {At30("Spec")}, ram {At30("RAM reserve")}, experts {At30("RAM for experts")}");
            Box30("RAM for experts").SelectedIndex = 0; // Auto, with the guard Off
            if (At30("RAM for experts") != 35 || SmokeFind<TextBlock>(_basaltPopover!.Child, t => t.Text.StartsWith("With the RAM guard off")) is null)
                return Fail($"30: Off with Auto: experts {At30("RAM for experts")}");
            Box30("VRAM reserve").SelectedItem = Box30("VRAM reserve").Items.OfType<ComboBoxItem>().First(i => (int)i.Tag == 2048);
            lock (spawns) spawns.Clear();
            SmokeClick(SmokeFind<Button>(_basaltPopover!.Child, b => b.Content as string == "Start")!);
            if (!await Until(() => Spawns().Length > 0) || !Spawns().Contains("--kv int8 --fit-max-tokens --kv-resident 32768 --max-running 1 --spec 4 --vision off --ram-reserve-mib 0 --resident-budget-gib 35 --vram-reserve-mib 2048")
                || AppSettings.Load() is not { BasaltPreset: "", BasaltSpec: 4, BasaltOneAtATime: true, BasaltRamReserve: 0, BasaltResidentGib: 35, BasaltVramReserve: 2048, BasaltKvResident: 32768 })
                return Fail($"30: the Custom start: spawns [{Spawns()}]");
            await BasaltStopHereAsync();

            // 31. Uncensored: shown for a Flash Next pack with a refusal file beside its folder, not for another pack or a Flash Next
            // one without; on, the start adds the refusal direction and saves the choice.
            var un = Path.Combine(tmp, "fn31", "Qwen3.8-Flash-Next-31.basalt");
            var rf = Path.Combine(tmp, "Huihui-Qwen3.8-Flash-Next-refusal-direction-r.gguf");
            Directory.CreateDirectory(Path.GetDirectoryName(un)!);
            Basalt.WriteTestPack(un, "qwen4exp");
            File.WriteAllText(rf, "");
            (_settings.BasaltPresets, _settings.BasaltPreset, _settings.BasaltUncensored) = ([], "", false);
            SmokeClick(BasaltPill);
            if (_basaltPopover is not { IsOpen: true, Child: var card31 } || SmokeFind<ToggleButton>(card31, t => "Uncensored".Equals(t.Tag)) is not { } unc31)
                return Fail("31: the popover has no Uncensored switch");
            bool Shows31(string pack)
            {
                Box30("Model").SelectedItem = Box30("Model").Items.OfType<ComboBoxItem>().First(i => (string)i.Tag == pack);
                return ((FrameworkElement)((FrameworkElement)unc31.Parent).Parent).Visibility == Visibility.Visible; // its row
            }
            if (Shows31(one) || Shows31(fn) || !Shows31(un))
                return Fail($"31: Uncensored shown: one {Shows31(one)}, Flash Next without a file {Shows31(fn)}, with {Shows31(un)}");
            unc31.IsChecked = true;
            lock (spawns) spawns.Clear();
            SmokeClick(SmokeFind<Button>(_basaltPopover!.Child, b => b.Content as string == "Start")!);
            if (!await Until(() => Spawns().Length > 0) || !Spawns().EndsWith($"--control-vector-scaled {rf.Replace('\\', '/')}:1.0 --cvec-mode project --cvec-dir per-layer")
                || AppSettings.Load() is not { BasaltUncensored: true })
                return Fail($"31: the Uncensored start: spawns [{Spawns()}]");
            await BasaltStopHereAsync();

            // 32. The Tandem workflow: a tandem_swap to a Partner set to Start with Basalt (Custom, pack one) stops Basalt, starts that
            // pack and answers with its model; a swap asked by an agent that is not the pair's lead is refused.
            var helper = new RoleCard("cw-smoke-tandem", "Smoke helper", custom: true) { Config = new WorkerSetting { Id = "cw-smoke-tandem", Title = "Smoke helper", Custom = true } };
            _cards.Add(helper);
            var (pairBefore, startBefore, modeBefore) = (_tandemPair, _settings.StartWith, _settings.WorkflowMode);
            try
            {
                _settings.WorkflowMode = "tandem";
                _settings.StartWith = new() { [helper.Role] = new StartWith { Kind = "basalt", Basalt = BasaltChoices(one) } };
                _tandemPair = ("planner", helper.Role);
                if (!BasaltWorker(helper.Role) || StrataWorker(helper.Role))
                    return Fail("32: Start with Basalt does not make the helper a Basalt agent");
                if (await Running() is { } e32) return Fail("32: " + e32);
                using var swap = JsonDocument.Parse("""{"type":"tandem_swap","id":"t32","agent":"planner","to":"deep","reason":"stuck"}""");
                var answer32 = await AnswerTandemSwapAsync(swap.RootElement, null);
                if (!Killed(4242) || !Spawns().Contains($"--model {one} ") || answer32 != """{"id":"t32","ok":true,"model":"smoke-basalt"}""")
                    return Fail($"32: the swap: killed [{string.Join(",", killed)}], spawns [{Spawns()}], answer {answer32}");
                using var wrong = JsonDocument.Parse($$"""{"type":"tandem_swap","id":"w32","agent":"{{helper.Role}}","to":"deep","reason":"stuck"}""");
                if (await AnswerTandemSwapAsync(wrong.RootElement, null) != $$"""{"id":"w32","ok":false,"error":"{{helper.Role}} has no Tandem partner"}""")
                    return Fail("32: a swap asked by the Partner was answered");
                await BasaltStopHereAsync();
                // a send refused (a model still loading) keeps "Next message: <partner>" for the next one
                (_settings.TandemNextDeep, _loadingRole) = (true, "planner");
                var sent32 = await RunTurn(_chat, "hi", "planner", _ => "{}", LauncherLogic.BuildChatStartInfo, "Chat");
                (_loadingRole, var next32, _settings.TandemNextDeep) = (null, _settings.TandemNextDeep, false);
                if (sent32 || !next32 || _tandemPair != ("planner", helper.Role))
                    return Fail($"32: a refused send: sent {sent32}, Next message still set {next32}, the running pair {_tandemPair}");
            }
            finally
            {
                _cards.Remove(helper);
                (_tandemPair, _settings.StartWith, _settings.WorkflowMode) = (pairBefore, startBefore, modeBefore);
            }
            // 33-37. Start with Basalt on LEAD: off, a turn starts its settings; running them, nothing restarts; running others, a
            // restart; a deleted preset keeps its copy (the page says so); the request points LEAD at Basalt; off again, LEAD is itself.
            var startsBefore = _settings.StartWith;
            try
            {
                var mine = BasaltChoices(q);
                mine.Name = "";
                _settings.StartWith = new() { ["planner"] = new StartWith { Kind = "basalt", Basalt = mine } };
                await BasaltStopHereAsync();
                lock (spawns) spawns.Clear();
                health = (200, Ready);
                if (await ReadyAgentAsync("planner") is null || !Spawns().Contains($"--model {q} "))
                    return Fail($"33: a turn with Basalt off did not start LEAD's settings: spawns [{Spawns()}]");
                lock (spawns) spawns.Clear();
                lock (killed) killed.Clear();
                await ReadyAgentAsync("planner");
                if (Spawns().Length > 0 || killed.Count > 0)
                    return Fail($"34: Basalt running LEAD's settings restarted: spawns [{Spawns()}]");
                await BasaltStopHereAsync();
                // 34b. a named preset whose context differs from the pill's: started once, then no restart
                _settings.BasaltPresets.Add(new BasaltPreset { Name = "S34", Pack = q, Context = _settings.BasaltContext == 65536 ? 131072 : 65536, Vision = mine.Vision });
                _settings.StartWith["planner"] = new StartWith { Kind = "basalt", Preset = "S34", Basalt = Copy(_settings.BasaltPresets[^1]) };
                await BasaltStopHereAsync();
                lock (spawns) spawns.Clear();
                await ReadyAgentAsync("planner");
                var started34 = Spawns();
                lock (spawns) spawns.Clear();
                lock (killed) killed.Clear();
                await ReadyAgentAsync("planner");
                if (!started34.Contains($"--model {q} ") || Spawns().Length > 0 || killed.Count > 0)
                    return Fail($"34b: a named preset restarted Basalt: first [{started34}], again [{Spawns()}]");
                _settings.BasaltPresets.RemoveAt(_settings.BasaltPresets.Count - 1);
                _settings.StartWith["planner"] = new StartWith { Kind = "basalt", Basalt = mine };
                await BasaltStopHereAsync();
                if (await Running() is { } e35) return Fail("35: " + e35); // now running another pack
                                await ReadyAgentAsync("planner");
                if (!Killed(4242) || !Spawns().Contains($"--model {q} "))
                    return Fail($"35: Basalt running other settings was not restarted with LEAD's: spawns [{Spawns()}]");
                if (RoleRemoteRequest() is not { } rr35 || JsonSerializer.Serialize(rr35) is var json35 && (!json35.Contains($"127.0.0.1:{_settings.BasaltPort}/v1") || !json35.Contains("\"planner\"") || !json35.Contains("\"send_extra_body\":true")))
                    return Fail("35: the request does not point LEAD at Basalt");
                _settings.StartWith["planner"] = new StartWith { Kind = "basalt", Preset = "Gone preset", Basalt = mine };
                var advancedBefore = _settings.ModelAdvanced;
                _settings.ModelAdvanced = true; // the llama rows' groups show
                if (StartOf("planner") is not { Deleted: true, Basalt.Pack: var kept } || kept != q
                    || ModelSettingsBody(CardFor("planner")!, () => { }, () => { }, "Close") is not { Body: var page36 }
                    || SmokeFind<ComboBox>(page36, c => "StartWithPreset".Equals(c.Tag)) is not { SelectedItem: ComboBoxItem { Content: "Gone preset (deleted): its settings are kept" } })
                    return Fail("36: a deleted preset: the copy and the page's line");
                // 36b: Start with on hides what only the app's llama-server reads (GPU layers, its Memory group, the timeout) and keeps
                // what each request sends (Temperature); turned off, they show again.
                static bool Shown(DependencyObject? e)
                {
                    for (; e is not null; e = LogicalTreeHelper.GetParent(e))
                        if (e is UIElement { Visibility: not Visibility.Visible })
                            return false;
                    return true;
                }
                Control Editor(string key) => SmokeFind<Control>(page36, c => key.Equals(c.Tag))!;
                if (Shown(Editor("gpu_layers")) || Shown(Editor("timeout_seconds")) || Shown(Editor("cache_type_kv")) || !Shown(Editor("temperature")) || !Shown(Editor("max_tokens"))
                    || !Shown(Editor("reasoning_budget")) || Shown(Editor("max_seq_length")) || Shown(SmokeFind<StackPanel>(page36, p => "OwnModel".Equals(p.Tag))))
                    return Fail("36b: Start with on: the llama rows, the agent's own model or Context length show, or the sampling ones or Basalt's thinking budget hide");
                // 36c: BASALT SETTINGS below Context length, above System prompt (Chat), with the pill's rows; a row changed with a preset
                // picked goes Custom and is saved; picking the preset again fills the rows; the header folds them.
                int At(DependencyObject e, Panel p)
                {
                    for (var c = e; c is not null; c = LogicalTreeHelper.GetParent(c))
                        if (LogicalTreeHelper.GetParent(c) == p)
                            return p.Children.IndexOf((UIElement)c);
                    return -1;
                }
                var section36 = SmokeFind<StackPanel>(page36, p => "BasaltSettings".Equals(p.Tag))!;
                var model36 = (Panel)section36.Parent;
                var chat36 = SmokeFind<StackPanel>(page36, p => "ChatPromptSection".Equals(p.Tag))!;
                ComboBox Row36(string tag) => SmokeFind<ComboBox>(section36, c => tag.Equals(c.Tag))!;
                if (!Shown(section36) || At(section36, model36) <= At(Editor("max_seq_length"), model36) || At(model36, (Panel)chat36.Parent) >= At(chat36, (Panel)chat36.Parent)
                    || new[] { "Model", "KV", "KV resident", "Spec", "RAM reserve", "RAM for experts", "VRAM reserve" }.Any(t => Row36(t) is not { } r || !Shown(r))
                    || SmokeFind<Slider>(section36, s => "Context slider".Equals(s.Tag)) is not { } slider36 || !Shown(slider36) // Context: its slider (the dropdown hides)
                    || Row36("Replies at once") is not { } one36 || !Shown(one36))
                    return Fail("36c: BASALT SETTINGS is not below Context length and above System prompt (Chat), or misses a row");
                _settings.BasaltPresets.Add(new BasaltPreset { Name = "S36", Pack = q, Context = 65536, Kv = "int8", Vision = mine.Vision, Uncensored = true }); // on, though its row is hidden here (no refusal file): never saved
                try
                {
                    page36 = ModelSettingsBody(CardFor("planner")!, () => { }, () => { }, "Close")!.Value.Body; // its Preset box lists S36
                    section36 = SmokeFind<StackPanel>(page36, p => "BasaltSettings".Equals(p.Tag))!;
                    ComboBox Preset36() => SmokeFind<ComboBox>(page36, c => "StartWithPreset".Equals(c.Tag))!;
                    bool Custom36() => Preset36().SelectedItem is ComboBoxItem { Tag: "" } && _settings.StartWith["planner"].Preset == "";
                    void Pick36() => Preset36().SelectedItem = Preset36().Items.OfType<ComboBoxItem>().First(i => "S36".Equals(i.Tag));
                    Pick36();
                    if (_settings.StartWith["planner"].Preset != "S36" || (int)((ComboBoxItem)Row36("Context").SelectedItem).Tag != 65536)
                        return Fail("36c: picking a preset did not fill the rows");
                    var ctx36 = Row36("Context");
                    ctx36.SelectedItem = ctx36.Items.OfType<ComboBoxItem>().First(i => (int)i.Tag == 131072);
                    if (!Custom36() || _settings.StartWith["planner"].Basalt is not { Context: 131072, Name: "" })
                        return Fail("36c: Context changed with a preset picked is not saved as Custom");
                    Pick36();
                    if (_settings.StartWith["planner"].Preset != "S36" || (int)((ComboBoxItem)Row36("Context").SelectedItem).Tag != 65536)
                        return Fail("36c: picking the preset again did not fill the rows from it");
                    var kv36 = Row36("KV");
                    kv36.SelectedItem = kv36.Items.OfType<ComboBoxItem>().First(i => (string)i.Tag != "int8");
                    if (!Custom36() || _settings.StartWith["planner"].Basalt?.Kv is not { } k36 || k36 == "int8" || _settings.StartWith["planner"].Basalt!.Context != 65536)
                        return Fail("36c: KV changed with a preset picked is not saved as Custom");
                    if (Basalt.RefusalFile(q) is not null || _settings.StartWith["planner"].Basalt!.Uncensored)
                        return Fail("36c: Uncensored (its row hidden) was saved with the Custom start");
                    section36 = SmokeFind<StackPanel>(page36, p => "BasaltSettings".Equals(p.Tag))!;
                    var fold36 = SmokeFind<TextBlock>(section36, t => "BasaltSettingsToggle".Equals(t.Tag))!;
                    var rows36 = SmokeFind<StackPanel>(section36, p => "BasaltSettingsRows".Equals(p.Tag))!;
                    fold36.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                    var folded = rows36.Visibility != Visibility.Visible && fold36.Text.StartsWith("▸");
                    fold36.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                    if (!folded || rows36.Visibility != Visibility.Visible || !fold36.Text.StartsWith("▾"))
                        return Fail("36c: the BASALT SETTINGS header does not fold and unfold its rows");
                    // opening the page on a named preset, then layout, turns nothing into Custom
                    _settings.StartWith["planner"] = new StartWith { Kind = "basalt", Preset = "S36", Basalt = Copy(_settings.BasaltPresets.Find(p => p.Name == "S36")!) };
                    page36 = ModelSettingsBody(CardFor("planner")!, () => { }, () => { }, "Close")!.Value.Body;
                    page36.Measure(new Size(700, 4000)); // layout, then what it queued
                    await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    if (Preset36().SelectedItem is not ComboBoxItem { Tag: "S36" } || _settings.StartWith["planner"].Preset != "S36")
                        return Fail("36e: opening Model settings on the Basalt preset S36 turned it into Custom");
                }
                finally
                {
                    _settings.BasaltPresets.RemoveAll(p => p.Name == "S36");
                }
                var off36 =SmokeFind<ToggleButton>(page36, b => "StartWithBasalt".Equals(b.Tag))!;
                off36.IsChecked = false;
                off36.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                _settings.ModelAdvanced = advancedBefore;
                if (_settings.StartWith.ContainsKey("planner") || !Shown(Editor("gpu_layers")) || !Shown(Editor("timeout_seconds")) || !Shown(Editor("temperature")))
                    return Fail("36b: Start with off: the llama rows stay hidden");
                _settings.StartWith.Remove("planner");
                if (BasaltWorker("planner") || RoleRemoteRequest() is not null)
                    return Fail("37: LEAD off Start with is still a Basalt agent");
                await BasaltStopHereAsync();
                // 37b: the picker's Load (and the phone's POST /api/worker/planner/load) on LEAD set to Start with Basalt starts its pack
                // through Basalt, never the engine's --load-role (config.json's own GGUF; no workflow root here, so it cannot run)
                var root37 = _workflowRoot;
                _settings.StartWith["planner"] = new StartWith { Kind = "basalt", Basalt = mine };
                (_workflowRoot, health) = (null, (200, Ready));
                lock (spawns) spawns.Clear();
                try
                {
                    if (WebLoadWorker(CardFor("planner")!) is not (202, _) || !await Until(() => Spawns().Contains($"--model {q} ") && _loadingRole is null && _basaltState == "running"))
                        return Fail($"37b: Load on a Start with Basalt LEAD did not start its pack: spawns [{Spawns()}], state {_basaltState}");
                }
                finally
                {
                    (_workflowRoot, _) = (root37, _settings.StartWith.Remove("planner"));
                }
                await BasaltStopHereAsync();
                // 36d: Start with Strata: STRATA SETTINGS there too with the Strata pill's rows; a preset fills them, a row changed by hand
                // (Context, an engine row) saves Custom with them; picking it again refills; the header folds. A turn starts its settings,
                // the preset's name the pill's chosen preset, not the launch preset.
                var (modelsBefore, strataPresetsBefore) = (_strataModels, _settings.StrataPresets);
                var pillBefore = (_settings.StrataPreset, _settings.StrataUserPreset, _settings.StrataVision, _settings.StrataProjection, _settings.StrataContext, _settings.StrataEngine, _settings.StrataModel);
                try
                {
                    _strataModels = [("swift/iq3_xxs", "Swift IQ3_XXS")];
                    _settings.StrataPresets = [new StrataUserPreset { Name = "T36", Context = 65536, Engine = { ["kv"] = "int8" }, Model = "swift/iq3_xxs" }];
                    _settings.StartWith["planner"] = new StartWith { Kind = "strata", Preset = "T36", Strata = Copy(_settings.StrataPresets[0]) };
                    var page36d = ModelSettingsBody(CardFor("planner")!, () => { }, () => { }, "Close")!.Value.Body;
                    var section36d = SmokeFind<StackPanel>(page36d, p => "StrataSettings".Equals(p.Tag))!;
                    var chat36d = SmokeFind<StackPanel>(page36d, p => "ChatPromptSection".Equals(p.Tag))!;
                    ComboBox Row36d(string tag) => SmokeFind<ComboBox>(section36d, c => tag.Equals(c.Tag))!;
                    ComboBox Preset36d() => SmokeFind<ComboBox>(page36d, c => "StartWithPreset".Equals(c.Tag))!;
                    int Tag36d(string row) => (int)((ComboBoxItem)Row36d(row).SelectedItem).Tag;
                    if (section36d is null || !Shown(section36d) || At(section36d, (Panel)section36d.Parent) <= At(SmokeFind<Control>(page36d, c => "max_seq_length".Equals(c.Tag))!, (Panel)section36d.Parent)
                        || At((Panel)section36d.Parent, (Panel)chat36d.Parent) >= At(chat36d, (Panel)chat36d.Parent)
                        || Strata.EngineOptions.Select(o => o.Name).Append("Model").Any(t => Row36d(t) is not { } r || !Shown(r))
                        || new[] { "Vision", "Projection" }.Any(t => SmokeFind<ToggleButton>(section36d, b => t.Equals(b.Tag)) is not { } b || !Shown(b))
                        || SmokeFind<Slider>(section36d, s => "Context slider".Equals(s.Tag)) is not { } slider36d || !Shown(slider36d)
                        || Tag36d("Context") != 65536 || Row36d("Model").SelectedItem is not ComboBoxItem { Tag: "swift/iq3_xxs" })
                        return Fail("36d: STRATA SETTINGS is not below Context length and above System prompt (Chat), misses a row, or does not show the preset");
                    bool Custom36d() => Preset36d().SelectedItem is ComboBoxItem { Tag: "" } && _settings.StartWith["planner"].Preset == "";
                    void Pick36d() => Preset36d().SelectedItem = Preset36d().Items.OfType<ComboBoxItem>().First(i => "T36".Equals(i.Tag));
                    var ctx36d = Row36d("Context");
                    ctx36d.SelectedItem = ctx36d.Items.OfType<ComboBoxItem>().First(i => (int)i.Tag == 131072);
                    if (!Custom36d() || _settings.StartWith["planner"].Strata is not { Context: 131072, Name: "", Model: "swift/iq3_xxs" } c36 || c36.Engine.GetValueOrDefault("kv") != "int8")
                        return Fail("36d: Context changed with a preset picked is not saved as Custom");
                    Pick36d();
                    if (_settings.StartWith["planner"].Preset != "T36" || Tag36d("Context") != 65536)
                        return Fail("36d: picking the preset again did not fill the rows from it");
                    var par36d = Row36d("Parallel");
                    par36d.SelectedItem = par36d.Items.OfType<ComboBoxItem>().First(i => "4".Equals(i.Tag));
                    if (!Custom36d() || _settings.StartWith["planner"].Strata is not { Context: 65536 } e36 || e36.Engine.GetValueOrDefault("parallel") != "4")
                        return Fail("36d: an engine row changed with a preset picked is not saved as Custom");
                    // any size, typed in the tokens box (the agent's own Context length hidden meanwhile)
                    var tokens36d = SmokeFind<TextBox>(page36d, t => "Context tokens".Equals(t.Tag))!;
                    tokens36d.Text = "70000";
                    tokens36d.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
                    if (!Custom36d() || _settings.StartWith["planner"].Strata is not { Context: 70000 } || Tag36d("Context") != 70000
                        || Shown(SmokeFind<Control>(page36d, c => "max_seq_length".Equals(c.Tag))!))
                        return Fail("36d: a typed context of 70000 is not saved, or the agent's own Context length still shows");
                    // the band's Preset menu: Save as preset… stores the agent's settings and picks them; the row's ✕ deletes it (the agent keeps its copy)
                    var band36d = SmokeFind<Button>(page36d, b => "ModelPresets".Equals(b.Tag))!;
                    var ask36d = _codeChoice;
                    _codeChoice = title => title == "Save preset" ? "Mine36" : "yes";
                    MenuItem? Menu36d(Func<MenuItem, bool> which)
                    {
                        SmokeClick(band36d);
                        var found = band36d.ContextMenu?.Items.OfType<MenuItem>().FirstOrDefault(which);
                        band36d.ContextMenu!.IsOpen = false;
                        return found;
                    }
                    try
                    {
                        Menu36d(i => "Save as preset…".Equals(i.Header))?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        if (_settings.StrataPresets.FirstOrDefault(p => p.Name == "Mine36") is not { Context: 70000 } || _settings.StartWith["planner"].Preset != "Mine36"
                            || Menu36d(i => i.Header is string h && h.StartsWith("Save to")) is not { Header: "Save to “Mine36”" })
                            return Fail("36d: Save as preset… in the band did not store the agent's Strata settings and pick them");
                        if (Menu36d(i => "Mine36".Equals(i.Tag))?.Header is not Grid row36d || SmokeFind<Button>(row36d, b => "ServerPresetDelete".Equals(b.Tag)) is not { } del36d)
                            return Fail("36d: the band's menu has no delete for the agent's own Strata preset");
                        SmokeClick(del36d);
                        if (_settings.StrataPresets.Any(p => p.Name == "Mine36") || StartOf("planner") is not { Deleted: true, Strata.Context: 70000 })
                            return Fail("36d: deleting the preset in the band did not remove it, or the agent lost its settings");
                    }
                    finally { _codeChoice = ask36d; }
                    section36d = SmokeFind<StackPanel>(page36d, p => "StrataSettings".Equals(p.Tag))!;
                    var fold36d = SmokeFind<TextBlock>(section36d, t => "StrataSettingsToggle".Equals(t.Tag))!;
                    var rows36d = SmokeFind<StackPanel>(section36d, p => "StrataSettingsRows".Equals(p.Tag))!;
                    fold36d.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                    var folded36d = rows36d.Visibility != Visibility.Visible && fold36d.Text.StartsWith("▸");
                    fold36d.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                    if (!folded36d || rows36d.Visibility != Visibility.Visible || !fold36d.Text.StartsWith("▾"))
                        return Fail("36d: the STRATA SETTINGS header does not fold and unfold its rows");
                    // a turn: the preset's settings start, launched with the launch preset (Best Speed), the name the pill's chosen preset
                    Pick36d();
                    _settings.StrataPreset = "";
                    lock (spawns) spawns.Clear();
                    var ready36d = StrataReadyForTurnAsync(StartOf("planner")!.Strata);
                    await Until(() => Spawns().Contains("strata launch --preset"));
                    _strataWaitCts?.Cancel();
                    try { await ready36d; } catch (OperationCanceledException) { }
                    var launch36d = Spawns();
                    await StrataStopHereAsync();
                    if (!launch36d.Contains("strata launch --preset Best Speed") || !launch36d.Contains("--context 65536") || !launch36d.Contains("--kv int8")
                        || _settings.StrataPreset != "" || _settings.StrataUserPreset != "T36")
                        return Fail($"36d: a turn did not start the preset's settings: calls [{launch36d}], launch preset '{_settings.StrataPreset}', chosen '{_settings.StrataUserPreset}'");
                    // opening the page on a named preset, then layout, turns nothing into Custom
                    _settings.StartWith["planner"] = new StartWith { Kind = "strata", Preset = "T36", Strata = Copy(_settings.StrataPresets[0]) };
                    page36d = ModelSettingsBody(CardFor("planner")!, () => { }, () => { }, "Close")!.Value.Body;
                    page36d.Measure(new Size(700, 4000)); // layout, then what it queued
                    await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                    if (Preset36d().SelectedItem is not ComboBoxItem { Tag: "T36" } || _settings.StartWith["planner"].Preset != "T36")
                        return Fail("36e: opening Model settings on the Strata preset T36 turned it into Custom");
                }
                finally
                {
                    (_strataModels, _settings.StrataPresets) = (modelsBefore, strataPresetsBefore);
                    (_settings.StrataPreset, _settings.StrataUserPreset, _settings.StrataVision, _settings.StrataProjection, _settings.StrataContext, _settings.StrataEngine, _settings.StrataModel) = pillBefore;
                    _settings.StartWith.Remove("planner");
                }
            }
            finally
            {
                _settings.StartWith = startsBefore;
            }
            // 37. Presets in alphanumeric order; the Basalt worker the app made, removed by the user, is not made again
            if (NaturalOrder.Compare("Flash Next | 64K", "Flash Next | 128K") >= 0 || NaturalOrder.Compare("apple", "Banana") >= 0 || NaturalOrder.Compare("A 2", "A 2") != 0)
                return Fail("37: preset names are not in alphanumeric order");
            var removedBefore = _settings.RemovedEngineWorkers.ToList();
            try
            {
                RemoveWorker(EnsureBasaltWorker()!);
                if (FindBasaltWorker() is not null || EnsureBasaltWorker() is not null || !_settings.RemovedEngineWorkers.Contains("basalt"))
                    return Fail("37: a removed Basalt worker was made again");
            }
            finally
            {
                _settings.RemovedEngineWorkers = removedBefore;
            }
            return true;
        }
        finally
        {
            Directory.Delete(tmp, true);
            Strata.Runner = runner;
        }
    }
}
