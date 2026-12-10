using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Windows;

namespace AgentOrchestrator;

public partial class MainWindow
{
    // --remote-smoke (App.xaml.cs), never the network: FindPrimaryAsync over a faked tailnet with a stub probe, then PrimaryClient
    // against this window's own web API on a loopback port (this PC stands in for the primary) with a stand-in engine whose delta
    // waits for a gate file: a send to a new chat returns its id and the chat is listed; its events are hello then the delta (the
    // keepalive pings dropped); stop ends the turn; the commands list ponytail; an upload lands in pasted\; a closed port and a
    // host that never answers a GET are RemoteUnavailableException (at once, by the GET's deadline), a POST waits for its caller, and
    // tailscale serve's 502 is unavailable too.
    internal async Task<bool> RemoteSmoke()
    {
        if (!await RemoteClientSmoke() || !await RemoteWebSmoke())
            return false;
        _remoteNative = true; // the native Remote views' checks, kept while they stay in the code (MainWindow.RemoteWeb.cs)
        try { return await RemoteListSmoke() && await RemoteRoundSmoke() && await RemoteCodeSmoke(); }
        finally { _remoteNative = false; }
    }

    // Remote shows the primary's web app (MainWindow.RemoteWeb.cs), here a loopback page: entering makes the web view, which loads
    // the page, with the sidebar and MainView hidden and the mode switch in the strip; leaving disposes it (the field null, the
    // control out of the tree, its browser process gone) and brings the sidebar back. No primary, or a page that fails, shows the
    // message and Retry with the mode unchanged; Retry then loads it. This PC's chats and settings stay untouched throughout.
    private async Task<bool> RemoteWebSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine($"remote-smoke: web view: {what}"); return false; }
        static async Task<bool> Until(Func<bool> done, int ms = 20000)
        {
            for (var waited = 0; waited < ms && !done(); waited += 50)
                await Task.Delay(50);
            return done();
        }
        static string Snapshot() => string.Join("\n", Directory.GetFiles(AppSettings.DataRoot, "*", SearchOption.AllDirectories)
            .Where(f => f.Contains(Path.DirectorySeparatorChar + "conversations" + Path.DirectorySeparatorChar) || Path.GetFileName(f) is "sidebar.json" or "settings.json")
            .Order().Select(f => f + " " + Convert.ToBase64String(File.ReadAllBytes(f))));
        static bool Shown(UIElement e) => e.Visibility == Visibility.Visible;

        var page = new TcpListener(IPAddress.Loopback, 0); // the stub primary's web app: one tiny page for every request
        page.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var c = await page.AcceptTcpClientAsync();
                    _ = Task.Run(async () => // each on its own: the browser may open a connection it never sends on
                    {
                        using (c)
                            try
                            {
                                var s = c.GetStream();
                                var head = new List<byte>();
                                var one = new byte[1];
                                while (!System.Text.Encoding.ASCII.GetString([.. head]).EndsWith("\r\n\r\n") && await s.ReadAsync(one) == 1)
                                    head.Add(one[0]);
                                var body = "<!doctype html><html><head><title>Stub primary</title><script>window.aoOpenWorkspace = t => (window.opened ??= []).push(t)</script></head><body>stub</body></html>"u8.ToArray();
                                await s.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
                                await s.WriteAsync(body);
                            }
                            catch (Exception x) when (x is SocketException or ObjectDisposedException or IOException) { }
                    });
                }
            }
            catch (Exception x) when (x is SocketException or ObjectDisposedException or IOException) { } // stopped
        });
        var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var closedPort = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        var url = $"http://127.0.0.1:{((IPEndPoint)page.LocalEndpoint).Port}/";
        using var http = new HttpClient();
        Func<Task<(string, PrimaryClient)?>> At(string at) => () => Task.FromResult<(string, PrimaryClient)?>(("STUB", new PrimaryClient(new Uri(at), http)));
        bool Loaded() => _remoteWeb?.CoreWebView2 is { DocumentTitle: "Stub primary" } core && core.Source == url && Shown(_remoteWeb) && !Shown(RemoteWebMessage);
        bool Message(string text) => Shown(RemoteWebMessage) && RemoteWebMessageText.Text == text && RemoteWebRetry.IsVisible
            && _settings.SyncMode == "remote" && ModeRemote.IsChecked == true && (_remoteWeb is null || !_remoteWeb.IsVisible);
        void Retry() => RemoteWebRetry.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        var (mode, find) = (_settings.SyncMode, _remoteFind);
        var before = Snapshot();
        try
        {
            _remoteFind = At(url);
            _settings.SyncMode = "synced";
            RefreshModeSwitch();
            _settings.SyncMode = "remote"; // as SwitchMode's live Synced <-> Remote switch, which saves it and calls this
            RefreshModeSwitch();
            if (!await Until(Loaded))
                return Fail($"entering Remote: the web view {(_remoteWeb is null ? "is missing" : $"shows {_remoteWeb.CoreWebView2?.Source} \"{_remoteWeb.CoreWebView2?.DocumentTitle}\"")}, not the stub's page {url}");
            if (SidePane.IsVisible || MainView.IsVisible || !RemoteWebHost.IsVisible)
                return Fail($"in Remote: sidebar {SidePane.Visibility}, MainView {MainView.Visibility}, web host {RemoteWebHost.Visibility}");
            if (ModeSwitch.Parent != RemoteWebStrip || !ModeSwitch.IsVisible || RemoteWebName.Text != "Running on STUB")
                return Fail($"the strip: mode switch in {(ModeSwitch.Parent as FrameworkElement)?.Name}, visible {ModeSwitch.IsVisible}, \"{RemoteWebName.Text}\"");

            // the title bar's Terminal, Editor and Browser open the web app's workspace tabs (its aoOpenWorkspace), not this PC's panels
            var opened = "";
            void Title(Action<object, RoutedEventArgs> click) => click(this, new RoutedEventArgs());
            Title(Terminal_Click); Title(Editor_Click); Title(Browser_Click);
            for (var i = 0; i < 100 && opened != "[\"terminal\",\"files\",\"browser\"]"; i++)
            {
                await Task.Delay(50);
                opened = System.Text.Json.JsonSerializer.Deserialize<string>(await _remoteWeb!.CoreWebView2.ExecuteScriptAsync("JSON.stringify(window.opened ?? [])")) ?? "";
            }
            if (opened != "[\"terminal\",\"files\",\"browser\"]" || TerminalPanel.Visibility == Visibility.Visible || BrowserPanel.Visibility == Visibility.Visible)
                return Fail($"the title bar's buttons in Remote: the page got {opened}, terminal panel {TerminalPanel.Visibility}, browser panel {BrowserPanel.Visibility}");
            if (TerminalButton.ToolTip as string != "The primary's terminal" || EditorButton.ToolTip as string != "The primary's files" || BrowserButton.ToolTip as string != "The primary's browser")
                return Fail($"the title bar's tooltips in Remote: {TerminalButton.ToolTip}, {EditorButton.ToolTip}, {BrowserButton.ToolTip}");

            var web = _remoteWeb!;
            var browser = Process.GetProcessById((int)web.CoreWebView2.BrowserProcessId);
            _settings.SyncMode = "synced";
            RefreshModeSwitch();
            if (_remoteWeb is not null || web.Parent is not null || System.Windows.Media.VisualTreeHelper.GetParent(web) is not null)
                return Fail($"leaving Remote kept the web view: field {_remoteWeb is not null}, parent {web.Parent}");
            if (!SidePane.IsVisible || !MainView.IsVisible || RemoteWebHost.IsVisible || ModeSwitch.Parent == RemoteWebStrip)
                return Fail($"back in Synced: sidebar {SidePane.Visibility}, MainView {MainView.Visibility}, web host {RemoteWebHost.Visibility}, mode switch in {(ModeSwitch.Parent as FrameworkElement)?.Name}");
            if (!await Until(() => browser.HasExited))
                return Fail($"the web view's browser process ({browser.Id}) is still running after leaving Remote");

            _remoteFind = () => Task.FromResult<(string, PrimaryClient)?>(null); // no primary answers
            _settings.SyncMode = "remote";
            RefreshModeSwitch();
            if (!await Until(() => Message("The primary isn't reachable")))
                return Fail($"no primary: \"{RemoteWebMessageText.Text}\", message {RemoteWebMessage.Visibility}, mode {_settings.SyncMode}, web view {_remoteWeb is not null}");
            _remoteFind = At($"http://127.0.0.1:{closedPort}/"); // found, but its page fails
            Retry();
            if (!await Until(() => Message("Turn on the phone app on the primary")))
                return Fail($"a page that fails: \"{RemoteWebMessageText.Text}\", message {RemoteWebMessage.Visibility}, mode {_settings.SyncMode}");
            var panels = (TerminalPanel.Visibility, BrowserPanel.Visibility, _pty);
            Title(Terminal_Click); Title(Editor_Click); Title(Browser_Click); // no page: the buttons do nothing
            if ((TerminalPanel.Visibility, BrowserPanel.Visibility, _pty) != panels || !Message("Turn on the phone app on the primary"))
                return Fail($"the title bar's buttons with no page: terminal panel {TerminalPanel.Visibility}, browser panel {BrowserPanel.Visibility}");
            _remoteFind = At(url);
            Retry();
            if (!await Until(Loaded))
                return Fail($"Retry: the web view shows {_remoteWeb?.CoreWebView2?.Source}, message {RemoteWebMessage.Visibility}");
            _settings.SyncMode = "synced";
            RefreshModeSwitch();
            if (_remoteWeb is not null || !SidePane.IsVisible)
                return Fail("leaving Remote after Retry kept the web view");
            return Snapshot() == before || Fail("this PC's chats or settings changed in Remote");
        }
        finally
        {
            (_settings.SyncMode, _remoteFind) = (mode, find);
            RefreshModeSwitch();
            page.Stop();
        }
    }

    private async Task<bool> RemoteClientSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine($"remote-smoke: {what}"); return false; }
        static async Task<bool> Until(Func<bool> done)
        {
            for (var waited = 0; waited < 5000 && !done(); waited += 50)
                await Task.Delay(50);
            return done();
        }

        // the primary: the peer whose hello says primary: true (the status read when this PC's phone app has none); none: null
        const string tailnet = """
            {"BackendState":"Running","Self":{"UserID":1,"HostName":"home","DNSName":"home.tail0000.ts.net."},
             "CurrentTailnet":{"MagicDNSSuffix":"tail0000.ts.net"},"User":{"1":{"LoginName":"smoke@example.com"}},
             "Peer":{"k1":{"UserID":1,"HostName":"laptop","OS":"windows","DNSName":"laptop.tail0000.ts.net.","Online":true},
                     "k2":{"UserID":1,"HostName":"desk","OS":"windows","DNSName":"desk.tail0000.ts.net.","Online":true}}}
            """;
        var (knownTailnet, probe, status) = (_webTailnet, _webProbe, _webStatus);
        try
        {
            _webTailnet = Tailscale.ParseStatus(tailnet);
            _webProbe = (dns, _) => Task.FromResult(dns switch
            {
                "laptop.tail0000.ts.net" => JsonNode.Parse("""{"pc":"LAPTOP","primary":false}"""),
                "desk.tail0000.ts.net" => JsonNode.Parse("""{"pc":"DESK","primary":true}"""),
                _ => null,
            });
            if (await FindPrimaryAsync() is var found && found != ("DESK", "desk.tail0000.ts.net"))
                return Fail($"the primary: {found}");
            _webProbe = (dns, _) => Task.FromResult(dns == "laptop.tail0000.ts.net" ? JsonNode.Parse("""{"pc":"LAPTOP"}""") : null);
            if (await FindPrimaryAsync() is { } none)
                return Fail($"no peer says primary, found {none}");
            _webProbe = (dns, _) => Task.FromResult(dns == "laptop.tail0000.ts.net" ? JsonNode.Parse("""{"pc":"LAPTOP","primary":true}""") : null);
            (_webTailnet, _webStatus) = (null, () => Task.FromResult(Tailscale.ParseStatus(tailnet)));
            if (await FindPrimaryAsync() is var read && read != ("LAPTOP", "laptop.tail0000.ts.net"))
                return Fail($"the primary from a status read: {read}");
        }
        finally
        {
            (_webTailnet, _webProbe, _webStatus) = (knownTailnet, probe, status);
        }

        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; // the client's own deadline is under test
        http.DefaultRequestHeaders.Add("Tailscale-User-Login", "smoke@example.com"); // what tailscale serve adds

        // unreachable: a closed port at once; a host that takes the connection and never answers by a GET's deadline, while a POST
        // (a send may still run there) waits on; tailscale serve's 502 (AO off there) for a GET, a send and the events
        var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var closedPort = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start(); // never accepted: its backlog completes the connect, nothing answers
        var gateway = new TcpListener(IPAddress.Loopback, 0);
        gateway.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var c = await gateway.AcceptTcpClientAsync();
                    var s = c.GetStream();
                    var head = new List<byte>();
                    var one = new byte[1];
                    while (!System.Text.Encoding.ASCII.GetString([.. head]).EndsWith("\r\n\r\n") && await s.ReadAsync(one) == 1)
                        head.Add(one[0]);
                    var length = System.Text.RegularExpressions.Regex.Match(System.Text.Encoding.ASCII.GetString([.. head]), @"(?im)^Content-Length: *(\d+)") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;
                    await s.ReadExactlyAsync(new byte[length]); // the whole request read, so the 502 is what the client sees, not a reset
                    await s.WriteAsync("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
                }
            }
            catch (Exception x) when (x is SocketException or ObjectDisposedException or IOException) { } // stopped
        });
        try
        {
            async Task<string?> Unavailable(string what, Func<Task> call, TimeSpan within)
            {
                var watch = Stopwatch.StartNew();
                var task = call();
                if (await Task.WhenAny(task, Task.Delay(within + TimeSpan.FromSeconds(5))) != task)
                    return $"{what}: no answer after {(within + TimeSpan.FromSeconds(5)).TotalSeconds} s";
                return task.Exception?.InnerException is not RemoteUnavailableException || watch.Elapsed > within
                    ? $"{what}: {task.Status} {task.Exception?.InnerException?.GetType().Name} after {watch.Elapsed.TotalSeconds:0.0} s" : null;
            }
            PrimaryClient At(int port) => new(new Uri($"http://127.0.0.1:{port}/"), http);
            var (silentPort, gatewayPort) = (((IPEndPoint)silent.LocalEndpoint).Port, ((IPEndPoint)gateway.LocalEndpoint).Port);
            if (await Unavailable("a closed port", () => At(closedPort).ConversationsAsync(), TimeSpan.FromSeconds(3)) is { } refused)
                return Fail(refused);
            if (await Unavailable("a host that never answers", () => At(silentPort).ConversationsAsync(), PrimaryClient.Deadline + TimeSpan.FromMilliseconds(500)) is { } hung)
                return Fail(hung);
            using (var gaveUp = new CancellationTokenSource())
            {
                var post = At(silentPort).SendAsync("", "hi", null, gaveUp.Token);
                await Task.WhenAny(post, Task.Delay(PrimaryClient.Deadline + TimeSpan.FromSeconds(1))); // past a GET's deadline: still waiting
                if (post.IsCompleted)
                    return Fail($"a send to a host that never answers ended by itself: {post.Status} {post.Exception?.InnerException?.GetType().Name} (only its caller gives up)");
                gaveUp.Cancel();
                await Task.WhenAny(post, Task.Delay(TimeSpan.FromSeconds(3)));
                if (!post.IsCanceled)
                    return Fail($"a send whose caller gave up: {post.Status} {post.Exception?.InnerException?.GetType().Name}");
            }
            if ((await Unavailable("a GET answered 502", () => At(gatewayPort).CommandsAsync(), TimeSpan.FromSeconds(3)) ??
                await Unavailable("a send answered 502", () => At(gatewayPort).SendAsync("", "hi"), TimeSpan.FromSeconds(3)) ??
                await Unavailable("events answered 502", async () => { await foreach (var _ in At(gatewayPort).EventsAsync("x")) { } }, TimeSpan.FromSeconds(3))) is { } gatewayFail)
                return Fail(gatewayFail);
        }
        finally
        {
            silent.Stop();
            gateway.Stop();
        }

        var (root, projectPath, choice, notify, quiet) = (_workflowRoot, _projectPath, _codeChoice, _notifyHook, _dialogsQuiet);
        var engine = Path.Combine(AppSettings.DataRoot, "remote-engine");
        Directory.CreateDirectory(Path.Combine(engine, "engine"));
        File.WriteAllText(LauncherLogic.EngineFile(engine, "orchestrator.py"), "import json, os, sys, time\n" +
            "def ev(**e): print('@@AO ' + json.dumps(e), flush=True)\n" +
            "def wait(name):\n    end = time.time() + 60\n" +
            "    while not os.path.exists(os.path.join(os.path.dirname(os.path.abspath(__file__)), name)):\n" +
            "        if time.time() > end: sys.exit(1)\n        time.sleep(0.05)\n" +
            "wait('go0')\nev(e='delta', role='planner', kind='text', text='One ')\nwait('go1')\nev(e='chat_reply', role='planner', text='One')\n");
        File.WriteAllText(LauncherLogic.EngineFile(engine, "config.json"), """{"roles": {}}""");
        void Go(string gate) => File.WriteAllText(LauncherLogic.EngineFile(engine, gate), "");
        var server = new WebServer(() => "smoke@example.com", () => [], WebApi) { KeepAlive = TimeSpan.FromMilliseconds(200) };
        if (!server.Start(Random.Shared.Next(20000, 60000)))
            return Fail("no free port");
        _webApp = server;
        var placeholder = !File.Exists(LauncherLogic.LlamaServerPath); // a turn needs the runtime there; the stand-in engine never runs it
        string? uploaded = null;
        try
        {
            (_workflowRoot, _projectPath, _codeChoice, _notifyHook, _dialogsQuiet) = (engine, "", null, (_, _) => { }, true);
            var client = new PrimaryClient(new Uri($"http://127.0.0.1:{server.Port}/"), http);
            if (placeholder)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LauncherLogic.LlamaServerPath)!);
                File.WriteAllBytes(LauncherLogic.LlamaServerPath, []);
            }
            var (sent, answer) = await client.SendAsync("", "Count to three");
            if (sent != 200 || answer["id"]?.ToString() is not { Length: > 0 } id || id != RunningId)
                return Fail($"send: {sent} {answer.ToJsonString()}, running {RunningId}");
            var listed = (await client.ConversationsAsync())["recents"]?.AsArray().Any(c => c?["id"]?.ToString() == id) == true;
            if (!listed)
                return Fail($"the new chat {id} is not in the conversations");
            if ((await client.ConversationAsync(id))["id"]?.ToString() != id)
                return Fail("the conversation");

            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var seen = new List<string>();
            await using (var events = client.EventsAsync(id, deadline.Token).GetAsyncEnumerator(deadline.Token))
            {
                if (!await events.MoveNextAsync() || events.Current["e"]?.ToString() != "hello" || events.Current["busy"]?.GetValue<bool>() != true)
                    return Fail($"the first event: {(events.Current?.ToJsonString() ?? "none")}");
                await Task.Delay(600); // idle: the server pings every 200 ms
                Go("go0");
                do
                {
                    if (!await events.MoveNextAsync())
                        return Fail($"the stream ended before a delta, got [{string.Join(" ", seen)}]");
                    seen.Add(events.Current["e"]?.ToString() ?? "");
                }
                while (seen[^1] != "delta");
                if (events.Current["text"]?.ToString() != "One " || seen.Contains("ping"))
                    return Fail($"the delta {events.Current.ToJsonString()}, events [{string.Join(" ", seen)}]");
            }
            await client.StopAsync(id);
            if (!await Until(() => !_chatBusy && RunningId is null))
                return Fail("stop did not end the turn");

            if ((await client.CommandsAsync())["commands"]?.AsArray().Any(c => c?["name"]?.ToString() == "ponytail") != true)
                return Fail("the commands have no ponytail");

            var local = Path.Combine(AppSettings.DataRoot, "remote-note.txt");
            File.WriteAllText(local, "a note");
            uploaded = await client.UploadAsync(local);
            if (!uploaded.StartsWith(Path.GetFullPath(WebPasted), StringComparison.OrdinalIgnoreCase) || !uploaded.EndsWith("-remote-note.txt") || File.ReadAllText(uploaded) != "a note")
                return Fail($"the upload: {uploaded}");
            return true;
        }
        catch (Exception x) when (x is RemoteUnavailableException or HttpRequestException or OperationCanceledException or IOException)
        {
            return Fail(x.Message);
        }
        finally
        {
            foreach (var popup in OwnedWindows.OfType<DialogShell>().ToList())
                popup.Close();
            Go("go0");
            Go("go1");
            await Until(() => !_chatBusy);
            if (placeholder)
                File.Delete(LauncherLogic.LlamaServerPath);
            if (uploaded is not null)
                File.Delete(uploaded);
            server.Stop();
            _webApp = null;
            (_workflowRoot, _projectPath, _codeChoice, _notifyHook, _dialogsQuiet) = (root, projectPath, choice, notify, quiet);
        }
    }

    // Part 2, Remote mode's sidebar and chat view against a loopback stub primary: in Remote the list holds only the stub's
    // chats (a group's, a recent, a project) under the "Running on" strip, and the 5 s refresh runs; a row opens its history in
    // the Chat view; a turn end's save while it shows writes nothing; New chat is a new chat there; this PC's store is unchanged
    // throughout; Synced shows this PC's own list again, and Remote the stub's. Then a turn there: a send shows its message and
    // streams its deltas here as to a second subscriber (the phone); events not shown (a notice, the final reply) act on nothing
    // here; a switch to Synced meanwhile is refused; Stop ends it for both and the saved reply shows; a refused send keeps its
    // text in the composer; a command's notice shows and is not in the history.
    private async Task<bool> RemoteListSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine($"remote-smoke: remote mode: {what}"); return false; }
        static async Task<bool> Until(Func<bool> done, int ms = 5000)
        {
            for (var waited = 0; waited < ms && !done(); waited += 50)
                await Task.Delay(50);
            return done();
        }
        static IEnumerable<object> All(object o) => (o is System.Windows.DependencyObject d ? System.Windows.LogicalTreeHelper.GetChildren(d).Cast<object>().SelectMany(All) : []).Prepend(o);
        List<string> Rows() => All(SidebarList).OfType<System.Windows.Controls.Primitives.ToggleButton>().Select(b => b.Tag as string ?? "").ToList();
        static string Snapshot() => string.Join("\n", Directory.GetFiles(AppSettings.DataRoot, "*", SearchOption.AllDirectories)
            .Where(f => f.Contains(Path.DirectorySeparatorChar + "conversations" + Path.DirectorySeparatorChar) || Path.GetFileName(f) == "sidebar.json")
            .Order().Select(f => f + " " + Convert.ToBase64String(File.ReadAllBytes(f))));

        var mine = _store.Create("", "chat")!;
        (mine.Title, mine.Messages) = ("Local only", [new("user", "Local question"), new("assistant", "Local answer")]);
        _store.Save(mine);
        RefreshSidebarList();
        var local = Rows();
        if (!local.Contains(mine.Id))
            return Fail($"this PC's chat is not listed in Synced: [{string.Join(" ", local)}]");
        var before = Snapshot();

        var list = JsonNode.Parse("""
            {"projects":[{"id":"g1","name":"Stub group","kind":"","items":[{"id":"p1","title":"In a group","kind":"chat"}]}],
             "recents":[{"id":"r1","title":"Primary recent","kind":"chat"}],
             "projectChats":[{"id":"j1","title":"A project","kind":"chat","project":true}],"archived":[]}
            """)!;
        var history = JsonNode.Parse("""
            {"id":"r1","title":"Primary recent","messages":[{"role":"user","text":"Stub question","time":"2026-12-09T10:00:00+00:00"},
             {"role":"assistant","text":"Stub answer","stats":"Lead · 9 tok/s"}]}
            """)!;
        // r1's turn: a send adds the message and turns busy (state), deltas are published by hand, stop saves the reply
        var stream = new WebEvents();
        var (busy, dialog, sent, opens, live, fetches) = (false, false, new List<string>(), 0, 0, 0); // opens: event streams opened; live: still subscribed; fetches: r1's history GETs
        var r1 = history["messages"]!.AsArray();
        (int, object) Send(JsonObject b)
        {
            if (dialog) // the primary's DesktopDialogOpen
                return (409, new { error = "The app is showing a dialog on the PC." });
            var text = b["text"]?.ToString() ?? "";
            sent.Add(text);
            if (text.StartsWith('/'))
                return (200, new { id = "r1", queued = false, notice = "Ponytail ultra: on from the next message" });
            r1.Add(new JsonObject { ["role"] = "user", ["text"] = text });
            busy = true;
            stream.Publish("r1", """{"e":"state","busy":true}""");
            return (200, new { id = "r1", queued = false });
        }
        (int, object) Stop()
        {
            busy = false;
            r1.Add(new JsonObject { ["role"] = "assistant", ["text"] = "Hi there" });
            stream.Publish("r1", """{"e":"state","busy":false}""");
            stream.Publish("r1", """{"e":"saved"}""");
            return (200, new { ok = true });
        }
        JsonObject? prompt = null;
        (int, object) Events()
        {
            var life = new CancellationTokenSource();
            Interlocked.Increment(ref opens);
            Interlocked.Increment(ref live);
            life.Token.Register(() => Interlocked.Decrement(ref live)); // the server ends it when a write (a ping) fails
            return (200, new WebServer.EventStream(new JsonObject { ["e"] = "hello", ["busy"] = busy, ["prompt"] = prompt?.DeepClone() }.ToJsonString(),
                stream.Subscribe("r1", life.Token), life));
        }
        // the primary's permission prompt (hello's and state's `prompt`) and the answers it was sent; `refuse`: as the primary
        // when the phone answered first
        var (answers, refuse) = (new List<string>(), false);
        (int, object) Answer(byte[] body)
        {
            lock (answers)
                answers.Add(System.Text.Encoding.UTF8.GetString(body));
            return refuse ? (409, new { error = "That request was already answered." }) : (200, new { ok = true });
        }
        var closes = 0; // c1's event streams opened: the stub closes each cleanly right after hello
        (int, object) ClosingEvents()
        {
            Interlocked.Increment(ref closes);
            var none = System.Threading.Channels.Channel.CreateUnbounded<string>();
            none.Writer.Complete();
            return (200, new WebServer.EventStream("""{"e":"hello","busy":false}""", none.Reader, new CancellationTokenSource()));
        }
        (int, object) History()
        {
            Interlocked.Increment(ref fetches);
            return (200, history);
        }
        // the primary's "/" list: a command and a skill this PC does not have, the command with its own args
        var commands = JsonNode.Parse("""
            {"commands":[{"name":"stubcmd","help":"A stub command","args":[{"name":"alpha","help":"First"},{"name":"beta","help":"Second"}]}],
             "skills":[{"name":"stub-skill","help":"A stub skill"}]}
            """)!;
        // the primary's composer (/api/composer): the chips' state, the bodies posted to it, and `refuseComposer` as the primary
        // refusing a change (a reply running). Search and Tools start as this PC's, so a change written here would differ.
        var (ownSearch, ownTools) = (_settings.UseSearch, _settings.UseTools);
        var composer = JsonNode.Parse($$"""
            {"search":{{(ownSearch ? "true" : "false")}},"research":false,"tools":{{(ownTools ? "true" : "false")}},"vision":true,"effort":"high","efforts":["off","low","high"],"worker":"planner",
             "workers":[{"role":"planner","name":"Stub Lead"},{"role":"coder","name":"Stub Coder"}],"granted":[{"tool":"browser","name":"the browser"}]}
            """)!.AsObject();
        var (composerPosts, refuseComposer) = (new List<string>(), false);
        (int, object) ComposerSet(byte[] body)
        {
            var change = JsonNode.Parse(body)!.AsObject();
            lock (composerPosts)
                composerPosts.Add(change.ToJsonString());
            if (refuseComposer)
                return (409, new { error = "Wait for the reply or run to finish" });
            foreach (var (key, value) in change)
                if (key == "ungrant")
                    composer["granted"] = new JsonArray([.. composer["granted"]!.AsArray().Where(g => g!["tool"]!.ToString() != value!.ToString()).Select(g => g!.DeepClone())]);
                else if (key != "id")
                    composer[key] = value?.DeepClone();
            return (200, composer);
        }
        WebServer.WebApi api = (method, path, _, body, _, _) => Task.FromResult<(int, object)>((method, path) switch
        {
            (_, "/api/conversations") => (200, list),
            (_, "/api/commands") => (200, commands),
            (_, "/api/conversation/r1") => History(),
            (_, "/api/conversation/r1/events") => Events(),
            (_, "/api/conversation/c1") => (200, new { id = "c1", title = "Closes", messages = Array.Empty<object>() }),
            (_, "/api/conversation/c1/events") => ClosingEvents(),
            ("POST", "/api/send") => Send(JsonNode.Parse(body) as JsonObject ?? []),
            ("POST", "/api/stop") => Stop(),
            ("POST", "/api/answer") => Answer(body),
            ("POST", "/api/composer") => ComposerSet(body),
            (_, "/api/composer") => (200, composer),
            _ => (404, (object)new { error = "No such conversation" }),
        });
        // a stub on `port` (a stopped WebServer cannot start again); its pings every 0.3 s, well inside the smoke's 1.5 s watchdog
        WebServer Stub(TimeSpan ping) => new(() => "smoke@example.com", () => [], api) { KeepAlive = ping };
        var server = Stub(TimeSpan.FromMilliseconds(300));
        if (!server.Start(Random.Shared.Next(20000, 60000)))
            return Fail("no free port");
        var port = server.Port!.Value;
        var (silence, retry) = (PrimaryClient.Silence, _remoteRetry);
        (PrimaryClient.Silence, _remoteRetry) = (TimeSpan.FromSeconds(1.5), TimeSpan.FromMilliseconds(250));
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Add("Tailscale-User-Login", "smoke@example.com");
        var stub = new PrimaryClient(new Uri($"http://127.0.0.1:{server.Port}/"), http);
        var (mode, find, completionTest) = (_settings.SyncMode, _remoteFind, _skillCompletionTest);
        try
        {
            _remoteFind = () => Task.FromResult<(string, PrimaryClient)?>(("STUB", stub));
            _settings.SyncMode = "synced";
            RefreshModeSwitch();
            string[] theirs = ["remote:p1", "remote:r1", "remote:j1"];
            async Task<string?> InRemoteList()
            {
                _settings.SyncMode = "remote"; // as SwitchMode's live Synced <-> Remote switch, which saves it and calls this
                RefreshModeSwitch();
                if (!await Until(() => Rows().Contains("remote:r1")) || !Rows().ToHashSet().SetEquals(theirs))
                    return $"the list in Remote is [{string.Join(" ", Rows())}], not the stub's [{string.Join(" ", theirs)}]";
                if (RemoteStrip.Visibility != System.Windows.Visibility.Visible || RemoteStrip.Text != "Running on STUB: files and tools are that PC's")
                    return $"the strip: {RemoteStrip.Visibility} \"{RemoteStrip.Text}\"";
                return _remoteTimer?.IsEnabled != true ? "the 5 s refresh is not running in Remote" : null;
            }
            if (await InRemoteList() is { } first)
                return Fail(first);
            if (_remote is not { Id: "", Name: "STUB" })
                return Fail($"the chat view in Remote is not a new chat on the primary: {_remote?.Name} {_remote?.Id}");

            var fetched = fetches;
            OpenRemoteChat("r1");
            List<string> Texts() => _chat.History.Select(m => $"{m.Role}:{m.Content}").ToList();
            await Until(() => Texts().Count == 2);
            await Task.Delay(500); // a second fetch (the hello's after the open's own) would come within this
            if (_remote is not { Id: "r1" } || !Texts().SequenceEqual(["user:Stub question", "assistant:Stub answer"]) || _chat.Panel.Children.Count < 2 || NavChat.IsChecked != true)
                return Fail($"the opened chat: {_remote?.Id}, [{string.Join(" | ", Texts())}], {_chat.Panel.Children.Count} shown");
            if (fetches != fetched + 1)
                return Fail($"opening a chat fetched its history {fetches - fetched} times, not once");
            if (All(SidebarList).OfType<System.Windows.Controls.Primitives.ToggleButton>().FirstOrDefault(b => Equals(b.Tag, "remote:r1"))?.IsChecked != true)
                return Fail("the opened chat's row is not highlighted");
            SaveChatConversation(); // a turn's end, while the primary's chat shows
            NewSidebarChat();
            if (_remote is not { Id: "" } || _chat.History.Count > 0)
                return Fail($"New chat in Remote: {_remote?.Id}, {_chat.History.Count} messages");
            if (!await Until(() => live == 0))
                return Fail($"the closed chat's event stream is still open on the primary ({live})");
            if (Snapshot() != before)
                return Fail("this PC's store changed in Remote");

            _settings.SyncMode = "synced";
            RefreshModeSwitch();
            if (!Rows().SequenceEqual(local) || RemoteStrip.Visibility == System.Windows.Visibility.Visible || _remote is not null || _remoteTimer?.IsEnabled == true)
                return Fail($"back in Synced: [{string.Join(" ", Rows())}] (was [{string.Join(" ", local)}]), strip {RemoteStrip.Visibility}, remote {_remote?.Id}");
            if (await InRemoteList() is { } again)
                return Fail("Remote again: " + again);

            // a turn on the primary, watched here and by a second subscriber (the phone)
            var opened = opens;
            OpenRemoteChat("r1");
            if (!await Until(() => opens == opened + 1))
                return Fail($"the open chat's events: {opens - opened} opened");
            using var phoneEnd = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var phone = new List<string>();
            var phoneRead = Task.Run(async () =>
            {
                try
                {
                    await foreach (var e in stub.EventsAsync("r1", phoneEnd.Token))
                        lock (phone)
                            phone.Add(e["e"] + ":" + (e["text"] ?? e["busy"]));
                }
                catch (OperationCanceledException) { }
            });
            string Phone() { lock (phone) return string.Join(" ", phone); }
            if (!await Until(() => opens == opened + 2))
                return Fail("the second subscriber");
            ChatInput.Text = "Hello primary";
            SendOrQueue(_chat);
            if (!await Until(() => _chatBusy && ChatInput.Text == "" && _chat.History.Any(m => m.Content == "Hello primary")))
                return Fail($"the send: busy {_chatBusy}, composer \"{ChatInput.Text}\", sent [{string.Join(" | ", sent)}], {_chat.History.Count} messages");
            stream.Publish("r1", """{"e":"delta","role":"planner","kind":"text","text":"Hi "}""");
            stream.Publish("r1", """{"e":"notice","text":"LEAK"}"""); // not shown events: they would act here (a toast, the final reply)
            stream.Publish("r1", """{"e":"chat_reply","role":"planner","text":"LEAK"}""");
            stream.Publish("r1", """{"e":"delta","role":"planner","kind":"text","text":"there"}""");
            if (!await Until(() => _reply?.AnswerText.ToString() == "Hi there" && Phone().Contains("delta:Hi ") && Phone().Contains("delta:there")))
                return Fail($"the deltas: shown \"{_reply?.AnswerText}\", the phone [{Phone()}]");
            if (Toasted("LEAK") || _reply?.Final == "LEAK")
                return Fail($"a not-shown event acted here: toast {Toasted("LEAK")}, final {_reply?.Final}");
            SwitchMode("synced"); // Synced and Remote swap during a turn (no restart): never refused for the turn, which carries on
            var away = _settings.SyncMode;
            SwitchMode("remote");
            if (Toasted(Profiles.WaitToSwitch) || _settings.SyncMode != "remote" || !_chatBusy)
                return Fail($"a switch to Synced and back during the primary's turn: {away}, then {_settings.SyncMode}, busy {_chatBusy}, refused for the turn {Toasted(Profiles.WaitToSwitch)}");
            Toggle(RemoteModeToggle); // Settings > Connections: Remote mode off during the primary's turn is refused, as a switch is
            if (_settings.SyncMode != "remote" || !_settings.RemoteMode || RemoteModeToggle.IsChecked != true || !_chatBusy)
                return Fail($"Remote mode off during the primary's turn: mode {_settings.SyncMode}, setting {_settings.RemoteMode}, toggle {RemoteModeToggle.IsChecked}, busy {_chatBusy}");
            StopWork_Click(this, new System.Windows.RoutedEventArgs());
            if (!await Until(() => !_chatBusy && Phone().Contains("state:false") && _chat.History.Select(m => m.Content).SequenceEqual(["Stub question", "Stub answer", "Hello primary", "Hi there"])))
                return Fail($"stop: busy {_chatBusy}, the phone [{Phone()}], [{string.Join(" | ", _chat.History.Select(m => m.Content))}]");

            dialog = true;
            ChatInput.Text = "Blocked";
            SendOrQueue(_chat);
            if (!await Until(() => Toasted("The app is showing a dialog on the PC.")) || ChatInput.Text != "Blocked")
                return Fail($"a refused send: composer \"{ChatInput.Text}\"");
            dialog = false;
            ChatInput.Text = "/ponytail ultra";
            SendOrQueue(_chat);
            const string notice = "Ponytail ultra: on from the next message";
            if (!await Until(() => ChatInput.Text == "" && _chat.Panel.Children.OfType<System.Windows.Controls.TextBlock>().Any(t => t.Text == notice)) ||
                _chat.History.Any(m => m.Content.Contains(notice)) || _chatBusy)
                return Fail($"a command's notice: composer \"{ChatInput.Text}\", busy {_chatBusy}");
            phoneEnd.Cancel();
            await phoneRead;

            // a stream the primary closes cleanly right after hello opens again on a growing wait (0.25, 0.5, 1 s, ...) rather
            // than every retry, and the primary still answers, so no banner
            OpenRemoteChat("c1");
            await Task.Delay(2000);
            var reopened = closes;
            if (reopened is < 2 or > 4 || PrimaryOfflineBanner.Visibility == System.Windows.Visibility.Visible)
                return Fail($"a stream closed right after hello: opened {reopened} times in 2 s (2 to 4 when backing off), banner {PrimaryOfflineBanner.Visibility}");
            // the "/" list in a remote chat is the primary's (its commands, skills and args), none of this PC's; a local chat's
            // is this PC's again
            _skillCompletionTest = () => true;
            List<string> Slash(string text)
            {
                ChatInput.Text = text;
                ChatInput.CaretIndex = text.Length;
                RefreshSkillCompletion(ChatInput);
                return _skillPopup is { IsOpen: true } ? SkillRowList().Select(r => r.Tag as string ?? "").ToList() : [];
            }
            await Until(() => Slash("/").Count > 0);
            if (Slash("/") is not ["stubcmd", "stub-skill"] and var remoteList)
                return Fail($"the '/' list in a remote chat: [{string.Join(" ", remoteList)}], not the primary's [stubcmd stub-skill]");
            if (Slash("/stubcmd ") is not ["alpha", "beta"] and var remoteArgs)
                return Fail($"a remote command's args: [{string.Join(" ", remoteArgs)}], not the primary's [alpha beta]");
            Slash("/stubcmd b");
            CompleteSkill(ChatInput, "beta");
            if (ChatInput.Text != "/stubcmd beta ")
                return Fail($"completing a remote command's arg: \"{ChatInput.Text}\"");
            if (PlusMenu(new System.Windows.Controls.Button(), _chat).Items.OfType<System.Windows.Controls.MenuItem>().Any(m => m.Header as string == "Add folder"))
                return Fail("the Plus menu offers Add folder in Remote (this PC's folder)");
            OpenChatConversation(mine.Id);
            if (Slash("/") is var localList && (!localList.Contains("clear") || localList.Contains("stubcmd") || localList.Contains("stub-skill")))
                return Fail($"the '/' list in a local chat: [{string.Join(" ", localList)}], not this PC's");
            ChatInput.Text = "";
            _skillCompletionTest = completionTest;

            opened = opens;
            OpenRemoteChat("r1");
            if (!await Until(() => opens == opened + 1))
                return Fail("r1 again after the closing chat");

            // the primary's permission prompt shows as a card in the chat (the raw `approval` event is not answerable: no nonce);
            // a click answers the primary with its nonce, never this PC's own approval path (Choose: a leak would open a modal,
            // so _codeChoice catches it, and a hard exit ends a hang). It goes when answered here or when a state drops it.
            var (ask, leaked) = (_codeChoice, (string?)null);
            _codeChoice = title => { leaked = title; return null; };
            using var hung = new System.Threading.Timer(_ => { Console.Error.WriteLine("remote-smoke: remote mode: approval hung (a modal?)"); Environment.Exit(1); },
                null, 30000, Timeout.Infinite);
            try
            {
                System.Windows.Controls.Border? Card() => _chat.Panel.Children.OfType<System.Windows.Controls.Border>().FirstOrDefault(b => Equals(b.Tag, "RemoteApproval"));
                List<System.Windows.Controls.Button> Choices() => Card() is { } c ? All(c).OfType<System.Windows.Controls.Button>().ToList() : [];
                static void Click(System.Windows.Controls.Button b) => b.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                void State(JsonObject? p, bool busyNow = true) => stream.Publish("r1", new JsonObject { ["e"] = "state", ["busy"] = busyNow, ["prompt"] = p?.DeepClone() }.ToJsonString());
                JsonObject Prompt(string nonce) => new()
                {
                    ["title"] = "Allow network access?", ["message"] = "npm install", ["nonce"] = nonce,
                    ["choices"] = new JsonArray(new JsonObject { ["label"] = "Allow", ["value"] = "allow" }, new JsonObject { ["label"] = "Deny", ["value"] = "deny" }),
                };
                prompt = Prompt("n1");
                stream.Publish("r1", """{"e":"approval","id":"a1","kind":"network","detail":"npm install"}""");
                State(prompt);
                if (!await Until(() => Choices().Count == 2) || string.Join("|", Choices().Select(b => b.Content)) != "Allow|Deny" ||
                    !All(Card()!).OfType<System.Windows.Controls.TextBlock>().Any(t => t.Text == "npm install"))
                    return Fail($"the primary's prompt: card {Card() is not null}, choices [{string.Join("|", Choices().Select(b => b.Content))}]");
                var primary = FindResource("PrimaryButton");
                if (Choices()[0].Style == primary || Choices()[1].Style != primary)
                    return Fail("the card's default (solid) button is not the last choice, as the phone's");
                refuse = true; // answered on the phone first: the refusal's text shows and the card stays
                Click(Choices()[0]);
                if (!await Until(() => Toasted("That request was already answered.") && Choices() is [{ IsEnabled: true }, { IsEnabled: true }]))
                    return Fail($"a refused answer: toast {Toasted("That request was already answered.")}, card {Card() is not null}, {answers.Count} posted");
                refuse = false;
                Click(Choices()[0]);
                if (!await Until(() => Card() is null))
                    return Fail("the card stays after its answer");
                string last;
                lock (answers)
                    last = answers.LastOrDefault() ?? "";
                if (!JsonNode.DeepEquals(JsonNode.Parse(last.Length > 0 ? last : "null"), JsonNode.Parse("""{"id":"r1","nonce":"n1","choice":"allow"}""")) || answers.Count != 2)
                    return Fail($"the answer the primary got: {last} ({answers.Count} posted)");
                State(prompt); // the primary has not dropped it yet: the answered card does not come back
                await Task.Delay(300);
                if (Card() is not null)
                    return Fail("an answered prompt came back");
                State(prompt = Prompt("n2")); // a new prompt, then answered elsewhere: a later state without it removes the card
                if (!await Until(() => Choices().Count == 2))
                    return Fail("a second prompt (a new nonce) shows no card");
                prompt = null;
                State(null, false);
                if (!await Until(() => Card() is null && !_chatBusy))
                    return Fail($"a prompt answered elsewhere: card {Card() is not null}, busy {_chatBusy}");
                if (leaked is not null)
                    return Fail($"this PC's own approval path ran: \"{leaked}\"");
            }
            finally
            {
                (_codeChoice, prompt) = (ask, null);
            }

            // the composer chips show the primary's /api/composer (Image Gen hidden: its dropdown is this PC's image settings); a
            // change posts the phone's body there and shows what the primary answers, a refusal toasts and reverts; this PC's
            // settings are never touched, and a local chat shows them again
            var settingsFile = Path.Combine(AppSettings.DataRoot, "settings.json");
            var (settingsBefore, ownBefore) = (File.ReadAllBytes(settingsFile), (_settings.UseSearch, _settings.UseResearch, _settings.UseTools, _settings.UseVision, _settings.ChatEffort, _settings.ChatWorker));
            string Chips() => $"search {ChatSearchToggle.IsChecked} research {ChatResearchToggle.IsChecked} tools {ChatToolsToggle.IsChecked} vision {ChatVisionToggle.IsChecked} " +
                $"\"{ChatEffortChip.Content}\" \"{ChatTargetChip.Content}\" image {ChatImageGenToggle.Visibility} granted [{string.Join("|", ChatChipRow.Children.OfType<System.Windows.FrameworkElement>().Where(x => x.Tag is "granted").Select(x => (x as System.Windows.Controls.ContentControl)?.Content))}]";
            string LastComposerPost() { lock (composerPosts) return composerPosts.LastOrDefault() ?? "null"; }
            bool Posted(string json) => JsonNode.DeepEquals(JsonNode.Parse(LastComposerPost()), JsonNode.Parse(json));
            static void Toggle(System.Windows.Controls.Primitives.ToggleButton t)
            {
                t.IsChecked = t.IsChecked != true; // as a click: the toggle flips, then Click
                t.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }
            void Pick(System.Windows.Controls.Button chip, string header)
            {
                chip.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                var item = chip.ContextMenu?.Items.OfType<System.Windows.Controls.MenuItem>().FirstOrDefault(i => (i.Tag ?? i.Header)?.ToString() == header);
                chip.ContextMenu!.IsOpen = false;
                item?.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            }
            var theirChips = $"search {ownSearch} research False tools {ownTools} vision True \"{EffortChip("high")}\" \"To: Stub Lead  ▾\" image Collapsed granted [the browser  ✕]";
            if (!await Until(() => Chips() == theirChips))
                return Fail($"the chips in a remote chat: {Chips()}, not the primary's: {theirChips}");
            Toggle(ChatSearchToggle);
            if (!await Until(() => Posted(new JsonObject { ["search"] = !ownSearch, ["id"] = "r1" }.ToJsonString()) && ChatSearchToggle.IsChecked == !ownSearch))
                return Fail($"Search off: posted {LastComposerPost()}, chips {Chips()}");
            Pick(ChatEffortChip, "Low");
            if (!await Until(() => Posted("""{"effort":"low","id":"r1"}""") && (string)ChatEffortChip.Content == EffortChip("low")))
                return Fail($"Effort Low: posted {LastComposerPost()}, chips {Chips()}");
            Pick(ChatTargetChip, "Stub Coder");
            if (!await Until(() => Posted("""{"worker":"coder","id":"r1"}""") && (string)ChatTargetChip.Content == "To: Stub Coder  ▾"))
                return Fail($"the worker: posted {LastComposerPost()}, chips {Chips()}");
            ChatChipRow.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().First(x => x.Tag is "granted")
                .RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if (!await Until(() => Posted("""{"ungrant":"browser","id":"r1"}""") && Chips().EndsWith("granted []")))
                return Fail($"the granted chip's ✕: posted {LastComposerPost()}, chips {Chips()}");
            refuseComposer = true;
            Toggle(ChatToolsToggle);
            if (!await Until(() => Posted(new JsonObject { ["tools"] = !ownTools, ["id"] = "r1" }.ToJsonString()) && Toasted("Wait for the reply or run to finish") && ChatToolsToggle.IsChecked == ownTools))
                return Fail($"a refused change: posted {LastComposerPost()}, toast {Toasted("Wait for the reply or run to finish")}, chips {Chips()}");
            refuseComposer = false;
            stream.Publish("r1", """{"e":"state","busy":false,"research":true}"""); // a state event with a composer field: the chip follows it
            if (!await Until(() => ChatResearchToggle.IsChecked == true))
                return Fail($"a state event's research: chips {Chips()}");
            OpenChatConversation(mine.Id);
            var ownChips = $"search {_settings.UseSearch} research {_settings.UseResearch} tools {_settings.UseTools} vision {_settings.UseVision}";
            if (!Chips().StartsWith(ownChips + " ") || ChatImageGenToggle.Visibility != System.Windows.Visibility.Visible || !Chips().EndsWith("granted []"))
                return Fail($"the chips in a local chat: {Chips()}, not this PC's {ownChips} with Image Gen");
            if (!File.ReadAllBytes(settingsFile).SequenceEqual(settingsBefore) ||
                (_settings.UseSearch, _settings.UseResearch, _settings.UseTools, _settings.UseVision, _settings.ChatEffort, _settings.ChatWorker) != ownBefore)
                return Fail("a remote chip changed this PC's settings");
            opened = opens;
            OpenRemoteChat("r1");
            if (!await Until(() => opens == opened + 1))
                return Fail("r1 again after the chips");

            // Settings > Connections: Remote mode off while in Remote is the user's switch to Synced (no restart): r1's pump stops,
            // this PC's list is back, Remote leaves the mode switch and a switch to it is refused; on again, Remote is back
            var pump = _remote?.Pump;
            Toggle(RemoteModeToggle);
            if (_settings.SyncMode != "synced" || InRemote || _settings.RemoteMode || RemoteModeToggle.IsChecked == true || _settings.Frozen
                || pump is not { IsCancellationRequested: true } || _remote is not null || _remoteTimer?.IsEnabled == true)
                return Fail($"Remote mode off in Remote: mode {_settings.SyncMode}, setting {_settings.RemoteMode}, pump cancelled {pump?.IsCancellationRequested}, remote {_remote?.Id}, timer {_remoteTimer?.IsEnabled}");
            if (!Rows().Contains(mine.Id) || Rows().Any(r => r.StartsWith("remote:")) || RemoteStrip.Visibility == System.Windows.Visibility.Visible)
                return Fail($"Remote mode off in Remote: the list is [{string.Join(" ", Rows())}], not this PC's");
            if (ModeRemote.Visibility == System.Windows.Visibility.Visible || ModeSynced.Visibility != System.Windows.Visibility.Visible)
                return Fail($"Remote mode off: the switch's Remote is {ModeRemote.Visibility}");
            if (!await Until(() => live == 0))
                return Fail($"Remote mode off: r1's event stream is still open on the primary ({live})");
            SwitchMode("remote");
            if (_settings.SyncMode != "synced" || !Toasted("Remote mode is off (Settings > Connections)"))
                return Fail($"a switch to Remote while Remote mode is off: mode {_settings.SyncMode}");
            Toggle(RemoteModeToggle);
            if (!_settings.RemoteMode || RemoteModeToggle.IsChecked != true || ModeRemote.Visibility != System.Windows.Visibility.Visible || _settings.SyncMode != "synced")
                return Fail($"Remote mode on again: setting {_settings.RemoteMode}, the switch's Remote {ModeRemote.Visibility}, mode {_settings.SyncMode}");
            // the row and its heading are for a PC that is not the primary
            bool RowShown() => RemoteModeRow.Visibility == System.Windows.Visibility.Visible && RemoteModeTitle.Visibility == System.Windows.Visibility.Visible && RemoteModeHint.Visibility == System.Windows.Visibility.Visible;
            var primaryBefore = _settings.ShareModels;
            _settings.ShareModels = true;
            RefreshModeSwitch();
            var hiddenOnPrimary = !RowShown();
            _settings.ShareModels = false;
            RefreshModeSwitch();
            if (!hiddenOnPrimary || !RowShown())
                return Fail($"Remote mode row: hidden on the primary {hiddenOnPrimary}, shown when not {RowShown()}");
            _settings.ShareModels = primaryBefore;
            // the failed-save rollback: Frozen makes TrySave fail; the toggle off in Remote leaves both values as they were
            _settings.SyncMode = "remote";
            RefreshModeSwitch();
            _settings.Frozen = true;
            Toggle(RemoteModeToggle);
            var rolledBack = _settings.RemoteMode && _settings.SyncMode == "remote" && RemoteModeToggle.IsChecked == true;
            _settings.Frozen = false;
            _settings.SyncMode = "synced";
            RefreshModeSwitch();
            if (!rolledBack)
                return Fail("Remote mode off with a failed save was not rolled back");
            if (await InRemoteList() is { } onAgain)
                return Fail("Remote after Remote mode on again: " + onAgain);
            opened = opens;
            OpenRemoteChat("r1");
            if (!await Until(() => opens == opened + 1))
                return Fail("r1 again after Remote mode on again");

            // the primary goes away mid-stream: the banner shows, the composer greys and keeps its text, nothing is sent and the
            // mode stays Remote
            ChatInput.Text = "Kept while offline";
            var sends = sent.Count;
            server.Stop();
            if (!await Until(() => PrimaryOfflineBanner.Visibility == System.Windows.Visibility.Visible && !ChatInput.IsEnabled && ChatInput.Text == "Kept while offline"))
                return Fail($"the primary gone: banner {PrimaryOfflineBanner.Visibility}, composer enabled {ChatInput.IsEnabled} \"{ChatInput.Text}\"");
            SendOrQueue(_chat);
            await Task.Delay(300);
            if (sent.Count != sends || ChatInput.Text != "Kept while offline" || _settings.SyncMode != "remote" || !InRemote)
                return Fail($"while offline: {sent.Count - sends} sent, composer \"{ChatInput.Text}\", mode {_settings.SyncMode}");
            // back (a new server on the same port): the history is fetched fresh (it changed meanwhile), the pump runs again
            r1.Add(new JsonObject { ["role"] = "user", ["text"] = "While away" });
            (opened, fetched) = (opens, fetches);
            server = Stub(TimeSpan.FromMilliseconds(300));
            if (!server.Start(port) || server.Port != port)
                return Fail($"the stub could not come back on port {port}");
            if (!await Until(() => PrimaryOfflineBanner.Visibility != System.Windows.Visibility.Visible && ChatInput.IsEnabled && opens > opened && fetches > fetched
                && _chat.History.LastOrDefault()?.Content == "While away", 10000))
                return Fail($"back: banner {PrimaryOfflineBanner.Visibility}, composer enabled {ChatInput.IsEnabled}, {opens - opened} opened, {fetches - fetched} fetched, last \"{_chat.History.LastOrDefault()?.Content}\"");
            if (ChatInput.Text != "Kept while offline")
                return Fail($"back: the composer lost its text: \"{ChatInput.Text}\"");

            // a stream held open with nothing on it (no event, no ping) ends as the primary gone within the watchdog's window
            server.Stop();
            server = Stub(TimeSpan.FromHours(1));
            if (!server.Start(port) || server.Port != port)
                return Fail($"the silent stub could not start on port {port}");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using var silentEnd = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Exception? silent = null;
            try { await foreach (var _ in stub.EventsAsync("r1", silentEnd.Token)) { } }
            catch (Exception x) { silent = x; }
            if (silent is not RemoteUnavailableException || watch.Elapsed > TimeSpan.FromSeconds(5))
                return Fail($"a silent stream: {silent?.GetType().Name ?? "it ended cleanly"} after {watch.Elapsed.TotalSeconds:0.0} s");
            return Snapshot() == before || Fail("this PC's store changed");
        }
        catch (Exception x) when (x is RemoteUnavailableException or HttpRequestException or IOException)
        {
            return Fail(x.Message);
        }
        finally
        {
            ChatInput.Text = "";
            (_settings.SyncMode, _remoteFind, PrimaryClient.Silence, _remoteRetry, _skillCompletionTest) = (mode, find, silence, retry, completionTest);
            _settings.RemoteMode = true;
            CloseSkillCompletion();
            RefreshModeSwitch();
            server.Stop();
        }
    }

    // Part 3, the fix round: against a stub primary, (1) its `tool` event (a fetch_page, with Browser follow on) is a line in the
    // chat and nothing more here: no browser opens; (2) leaving Remote from a chat whose composer read failed re-enables Search,
    // Research, Tools and the To chip; (3) a state whose busy is not a bool ends the pump (busy off, a switch allowed) rather than
    // faulting it; (4) a 500 on the events open is retried (only a 404 is permanent).
    private async Task<bool> RemoteRoundSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine($"remote-smoke: fix round: {what}"); return false; }
        static async Task<bool> Until(Func<bool> done, int ms = 5000)
        {
            for (var waited = 0; waited < ms && !done(); waited += 50)
                await Task.Delay(50);
            return done();
        }
        var list = JsonNode.Parse("""{"projects":[],"recents":[{"id":"r2","title":"Tool","kind":"chat"},{"id":"r3","title":"Bad","kind":"chat"},{"id":"r4","title":"Five hundred","kind":"chat"},{"id":"r5","title":"No composer","kind":"chat"}],"projectChats":[],"archived":[]}""")!;
        var stream = new WebEvents();
        var (opens4, fail500, failComposer) = (0, 1, false);
        (int, object) Events(string id)
        {
            if (id == "r4" && Interlocked.Decrement(ref fail500) >= 0)
                return (500, new { error = "boom" });
            if (id == "r4")
                Interlocked.Increment(ref opens4);
            var life = new CancellationTokenSource();
            return (200, new WebServer.EventStream("""{"e":"hello","busy":false}""", stream.Subscribe(id, life.Token), life));
        }
        WebServer.WebApi api = (method, path, _, _, _, _) => Task.FromResult<(int, object)>(path switch
        {
            "/api/conversations" => (200, list),
            "/api/commands" => (200, new { commands = Array.Empty<object>(), skills = Array.Empty<object>() }),
            "/api/composer" => failComposer ? (500, new { error = "no composer" }) : (200, new { search = true, research = true, tools = true, vision = false, effort = "off", efforts = new[] { "off" }, worker = "", workers = Array.Empty<object>(), granted = Array.Empty<object>() }),
            _ when path.StartsWith("/api/conversation/") && path.EndsWith("/events") => Events(path.Split('/')[3]),
            _ when path.StartsWith("/api/conversation/") => (200, new { id = path.Split('/')[3], title = "x", messages = Array.Empty<object>() }),
            _ => (404, (object)new { error = "No such conversation" }),
        });
        var server = new WebServer(() => "smoke@example.com", () => [], api) { KeepAlive = TimeSpan.FromMilliseconds(300) };
        if (!server.Start(Random.Shared.Next(20000, 60000)))
            return Fail("no free port");
        var (silence, retry) = (PrimaryClient.Silence, _remoteRetry);
        (PrimaryClient.Silence, _remoteRetry) = (TimeSpan.FromSeconds(1.5), TimeSpan.FromMilliseconds(250));
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Add("Tailscale-User-Login", "smoke@example.com");
        var stub = new PrimaryClient(new Uri($"http://127.0.0.1:{server.Port}/"), http);
        var (mode, find, follow) = (_settings.SyncMode, _remoteFind, _settings.BrowserFollow);
        try
        {
            _remoteFind = () => Task.FromResult<(string, PrimaryClient)?>(("STUB", stub));
            _settings.SyncMode = "remote";
            RefreshModeSwitch();
            if (!await Until(() => _remotePrimary is not null && _remoteList is not null))
                return Fail("the stub's list never arrived");

            // 1. the tool event
            _settings.BrowserFollow = true;
            var (tabs, followTabs, browser) = (_tabs.Count, _followTabs.Count, BrowserPanel.IsVisible);
            OpenRemoteChat("r2");
            await Task.Delay(500); // hello
            stream.Publish("r2", """{"e":"state","busy":true}""");
            if (!await Until(() => _remoteLive))
                return Fail("r2's turn did not start");
            stream.Publish("r2", $$"""{"e":"tool","name":"fetch_page","args":{"url":"http://127.0.0.1:{{server.Port}}/x"},"result":"page"}""");
            if (!await Until(() => _reply?.ToolCalls == 1))
                return Fail("the tool line is not in the chat");
            await Task.Delay(300);
            if (_tabs.Count != tabs || _followTabs.Count != followTabs || BrowserPanel.IsVisible != browser)
                return Fail($"the primary's fetch_page drove this PC's browser: tabs {_tabs.Count} (was {tabs}), follow {_followTabs.Count} (was {followTabs}), panel {BrowserPanel.IsVisible}");
            stream.Publish("r2", """{"e":"state","busy":false}""");
            if (!await Until(() => !_remoteLive))
                return Fail("r2's turn did not end");

            // 3. busy that is not a bool
            OpenRemoteChat("r3");
            await Task.Delay(500);
            stream.Publish("r3", """{"e":"state","busy":true}""");
            if (!await Until(() => _chatBusy))
                return Fail("r3's turn did not start");
            stream.Publish("r3", """{"e":"state","busy":"yes"}""");
            if (!await Until(() => !_chatBusy && !_remoteLive && !ModelsWorking))
                return Fail($"a state with busy \"yes\": busy {_chatBusy}, live {_remoteLive}, a switch is refused");

            // 4. a 500 on the events open, then normal
            OpenRemoteChat("r4");
            if (!await Until(() => opens4 == 1 && _remote?.Pump is not null, 8000))
                return Fail($"a 500 on the events open was not retried: {opens4} good opens");

            // 2. the composer read fails, then Synced
            failComposer = true;
            OpenRemoteChat("r5");
            System.Windows.Controls.Primitives.ToggleButton[] toggles = [ChatSearchToggle, ChatResearchToggle, ChatToolsToggle];
            if (!await Until(() => toggles.All(t => !t.IsEnabled) && !ChatTargetChip.IsEnabled))
                return Fail("with no composer read the chips are not disabled (the check's own setup)");
            _settings.SyncMode = "synced";
            RefreshModeSwitch();
            if (!await Until(() => toggles.All(t => t.IsEnabled) && ChatTargetChip.IsEnabled))
                return Fail($"after leaving Remote: search {ChatSearchToggle.IsEnabled} research {ChatResearchToggle.IsEnabled} tools {ChatToolsToggle.IsEnabled} to {ChatTargetChip.IsEnabled}");
            if (!await Until(() => ChatEffortChip.IsEnabled == EffortLevels(ChatTarget()).Length > 0))
                return Fail($"after leaving Remote the Effort chip is {ChatEffortChip.IsEnabled}, this PC's model has {EffortLevels(ChatTarget()).Length} levels");
            return true;
        }
        finally
        {
            (_settings.SyncMode, _remoteFind, PrimaryClient.Silence, _remoteRetry, _settings.BrowserFollow) = (mode, find, silence, retry, follow);
            RefreshModeSwitch();
            server.Stop();
        }
    }

    // Slice 5a: in Remote the Code view never runs or saves on this PC; a send there is refused with a toast and nothing local starts.
    private async Task<bool> RemoteCodeSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine($"remote-smoke: code: {what}"); return false; }
        static string Snapshot() => string.Join("\n", Directory.GetFiles(AppSettings.DataRoot, "*", SearchOption.AllDirectories)
            .Where(f => f.Contains(Path.DirectorySeparatorChar + "conversations" + Path.DirectorySeparatorChar) || Path.GetFileName(f) == "sidebar.json")
            .Order().Select(f => f + " " + Convert.ToBase64String(File.ReadAllBytes(f))));
        var stream = new WebEvents();
        var (sent, stops) = ((JsonObject?)null, 0);
        (int, object) Stop() { Interlocked.Increment(ref stops); return (200, new { }); }
        // 5a-3: the primary's folders (P:\ holds work and the workflow root Y-LAI) and /api/code/new, which refuses the workflow root
        var (news, created) = (new System.Collections.Concurrent.ConcurrentQueue<string>(), false);
        static (int, object) Dirs(string? at) => (at ?? "") switch
        {
            "" => (200, new { path = "", parent = "", dirs = new[] { new { name = "P:\\", path = "P:\\" } } }),
            "P:\\" => (200, new { path = "P:\\", parent = "", dirs = new[] { new { name = "work", path = "P:\\work" }, new { name = "Y-LAI", path = "P:\\Y-LAI" } } }),
            "P:\\Y-LAI" => (200, new { path = "P:\\Y-LAI", parent = "P:\\", dirs = Array.Empty<object>() }),
            "P:\\work" => (200, new { path = "P:\\work", parent = "P:\\", dirs = new[] { new { name = "app", path = "P:\\work\\app" } } }),
            _ => (404, new { error = "No such folder" }),
        };
        (int, object) CodeNew(byte[] body)
        {
            var text = System.Text.Encoding.UTF8.GetString(body);
            news.Enqueue(text);
            if (JsonNode.Parse(text)?["folder"]?.ToString() == "P:\\Y-LAI")
                return (409, new { error = "That folder is the workflow root" });
            created = true;
            return (200, new { id = "k2" });
        }
        // 5b: k1's folder on the primary (an empty folder here: nothing may be written into it) and its read-only panels' routes
        var there = Path.Combine(Path.GetTempPath(), $"AgentOrchestrator-remote-code-{Guid.NewGuid():N}");
        Directory.CreateDirectory(there);
        string appPy = Path.Combine(there, "app.py"), src = Path.Combine(there, "src");
        (int, object) Files(string? dir) => (dir ?? "") == "" || dir == there
            ? (200, new { dir = there, entries = new object[] { new { name = "src", path = src, dir = true, size = (long?)null }, new { name = "app.py", path = appPy, dir = false, size = (long?)16 } } })
            : dir == src ? (200, new { dir = src, entries = new object[] { new { name = "main.py", path = Path.Combine(src, "main.py"), dir = false, size = (long?)3 } } })
            : (404, new { error = "No such folder" });
        WebServer.WebApi api = (method, path, query, body, _, _) => Task.FromResult<(int, object)>((method, path) switch
        {
            ("GET", "/api/code/k1") => (200, new { id = "k1", title = "Code there", folder = there }),
            ("GET", "/api/code/k1/files") => Files(query.GetValueOrDefault("dir")),
            ("GET", "/api/code/k1/file") => query.GetValueOrDefault("path") == appPy ? (200, new { path = appPy, text = "print('primary')" }) : (415, new { error = "Not a text file" }),
            ("GET", "/api/code/k1/changes") => (200, new { files = new[] { new { path = appPy, added = 1, removed = 0, msg = (string?)null } } }),
            ("GET", "/api/code/k1/diff") => (200, new { path = appPy, lines = new[] { new { kind = "+", num = 1, text = "print('primary')" } } }),
            ("GET", "/api/code/k1/runlog") => (200, new { text = "RUN started on the primary" }),
            (_, "/api/conversations") => (200, JsonNode.Parse($$"""{"projects":[],"recents":[{{(created ? """{"id":"k2","title":"New code chat","kind":"code"},""" : "")}}{"id":"k1","title":"Code there","kind":"code"}],"projectChats":[],"archived":[]}""")!),
            ("GET", "/api/fs/dirs") => Dirs(query.GetValueOrDefault("path")),
            ("POST", "/api/code/new") => CodeNew(body),
            (_, "/api/conversation/k2") => (200, JsonNode.Parse("""{"id":"k2","title":"New code chat","messages":[]}""")!),
            (_, "/api/conversation/k2/events") => (200, new WebServer.EventStream("""{"e":"hello","busy":false}""", stream.Subscribe("k2", CancellationToken.None), new CancellationTokenSource())),
            (_, "/api/commands") => (200, new { commands = new[] { new { name = "stubcmd", help = "stub", args = Array.Empty<object>() } }, skills = Array.Empty<object>() }),
            (_, "/api/composer") => (200, new { search = false, research = false, tools = false, vision = false, effort = "", efforts = Array.Empty<object>(), worker = "", workers = Array.Empty<object>(), granted = Array.Empty<object>() }),
            (_, "/api/conversation/k1") => (200, JsonNode.Parse("""{"id":"k1","title":"Code there","messages":[{"role":"user","text":"edit it"},{"role":"assistant","text":"edited"}]}""")!),
            (_, "/api/conversation/k1/events") => (200, new WebServer.EventStream("""{"e":"hello","busy":false}""", stream.Subscribe("k1", CancellationToken.None), new CancellationTokenSource())),
            ("POST", "/api/send") => ((sent = JsonNode.Parse(body) as JsonObject) is not null ? 200 : 400, new { id = "k1" }),
            ("POST", "/api/stop") => Stop(),
            _ => (404, (object)new { error = "No such conversation" }),
        });
        var server = new WebServer(() => "smoke@example.com", () => [], api) { KeepAlive = TimeSpan.FromMilliseconds(300) };
        if (!server.Start(Random.Shared.Next(20000, 60000)))
            return Fail("no free port");
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Add("Tailscale-User-Login", "smoke@example.com");
        var stub = new PrimaryClient(new Uri($"http://127.0.0.1:{server.Port}/"), http);
        var (mode, find, before, folder, editorFile) = (_settings.SyncMode, _remoteFind, Snapshot(), ProjectPath, _editorFile);
        try
        {
            _remoteFind = () => Task.FromResult<(string, PrimaryClient)?>(("STUB", stub));
            _settings.SyncMode = "remote";
            RefreshModeSwitch();
            for (var waited = 0; waited < 5000 && _remotePrimary is null; waited += 50)
                await Task.Delay(50);
            if (_remotePrimary is null)
                return Fail("the stub was never found");
            ShowView();
            ProjectPath = ""; // folderless: this PC's own path would otherwise answer at once (a chat in no folder), not refuse the workflow root
            CodeInput.Text = "make a file";
            var (shown, toasts) = (_code.Panel.Children.Count, ToastStack.Children.Count);
            SendOrQueue(_code);
            await Task.Delay(500);
            if (_process is not null || _chatProcess is not null || _chatBusy || _codeConv is not null || _code.Panel.Children.Count != shown || CodeInput.Text != "make a file" || ToastStack.Children.Count == toasts)
                return Fail($"a Code-view send in Remote ran here: process {_process is not null}, chat process {_chatProcess is not null}, busy {_chatBusy}, conversation {_codeConv?.Id}, panel {shown}->{_code.Panel.Children.Count}, input \"{CodeInput.Text}\", no toast {ToastStack.Children.Count == toasts}");

            // 5a-2: Start project and the local-only chips are not offered in Remote
            if (CodeStartButton.IsVisible || CodeStartButton.IsEnabled || CodeProjectButton.IsEnabled || CodeAddFolder.IsVisible || CodeChipBar.IsVisible)
                return Fail($"this PC's project controls in Remote: start {CodeStartButton.IsVisible}/{CodeStartButton.IsEnabled}, project {CodeProjectButton.IsEnabled}, add folder {CodeAddFolder.IsVisible}, chips {CodeChipBar.IsVisible}");
            // 5a-3: New code chat browses the primary's folders (the Code view's button here, the sidebar's below), never this PC's dialog
            var localPicks = 0;
            _codeFolderPick = () => { localPicks++; return null; };
            var click = new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent);
            static string Rows(RemoteFolders b) => $"{b.Folder}:{string.Join("|", b.Rows)}";
            async Task Into(RemoteFolders b, string name)
            {
                b.List.Children.OfType<System.Windows.Controls.Button>().FirstOrDefault(r => Equals(r.Tag, name))?.RaiseEvent(click);
                await b.Pending;
            }
            string? listed = null; // the Code view's New code chat: the drives, then closed without a pick
            _remoteFoldersHook = b => { listed = Rows(b); return Task.CompletedTask; };
            CodeEmptyChoose.RaiseEvent(click);
            for (var waited = 0; waited < 5000 && listed is null; waited += 50)
                await Task.Delay(50);
            if (listed != ":P:\\" || !CodeEmptyChoose.IsVisible || localPicks != 0)
                return Fail($"the Code view's New code chat: listed \"{listed ?? "nothing"}\", shown {CodeEmptyChoose.IsVisible}, this PC's folder dialog {localPicks}");
            // a code chat of the primary's opens in the Code view, from its sidebar row
            for (var waited = 0; waited < 5000 && !SidebarList.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Any(b => Equals(b.Tag, "remote:k1")); waited += 50)
                await Task.Delay(50);
            ShowView(chat: true);
            if (SidebarList.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().FirstOrDefault(b => Equals(b.Tag, "remote:k1")) is not { } row)
                return Fail("the stub's code chat is not in the sidebar");
            row.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            for (var waited = 0; waited < 5000 && _code.History.Count < 2; waited += 50)
                await Task.Delay(50);
            if (_remote is not { Code: true, Id: "k1" } || NavCode.IsChecked != true || _code.History.Count != 2 || _chat.History.Count != 0 || _codeConv is not null)
                return Fail($"the code chat opened: remote {_remote?.Id} code {_remote?.Code}, Code view {NavCode.IsChecked}, code history {_code.History.Count}, chat history {_chat.History.Count}, local conversation {_codeConv?.Id}");
            // 5b: its panels read the primary (files, changes, a diff, a file, the run log, the header's folder), read-only
            static string Tags(System.Windows.Controls.Panel p) => string.Join("|", p.Children.OfType<System.Windows.Controls.Button>().Select(b => b.Tag));
            static IEnumerable<object> Under(object o) => o is System.Windows.DependencyObject d
                ? System.Windows.LogicalTreeHelper.GetChildren(d).Cast<object>().SelectMany(c => Under(c).Prepend(c)) : [];
            for (var waited = 0; waited < 5000 && (RemoteFilesList.Children.Count == 0 || RemoteChangesList.Children.Count == 0 || RemoteRunLog.Text.Length == 0); waited += 50)
                await Task.Delay(50);
            if (Tags(RemoteFilesList) != $"dir:{src}|file:{appPy}" || Tags(RemoteChangesList) != $"change:{appPy}" || RemoteCodePanel.Visibility != System.Windows.Visibility.Visible)
                return Fail($"the primary's files: [{Tags(RemoteFilesList)}], changes [{Tags(RemoteChangesList)}], panel {RemoteCodePanel.Visibility}");
            if (RemoteRunLog.Text != "RUN started on the primary")
                return Fail($"the primary's run log: \"{RemoteRunLog.Text}\"");
            if (CodeFolderText.Text != Path.GetFileName(there) || CodeFolderText.ToolTip as string != there)
                return Fail($"the Code header: \"{CodeFolderText.Text}\" ({CodeFolderText.ToolTip}), not the primary's folder");
            async Task<string> Viewed(System.Windows.Controls.Panel list, string tag)
            {
                RemoteViewText.Clear();
                list.Children.OfType<System.Windows.Controls.Button>().FirstOrDefault(b => Equals(b.Tag, tag))?.RaiseEvent(click);
                for (var waited = 0; waited < 5000 && RemoteViewText.Text.Length == 0; waited += 50)
                    await Task.Delay(50);
                return RemoteViewText.Text;
            }
            if (await Viewed(RemoteChangesList, $"change:{appPy}") is var diff && diff != "+ 1\tprint('primary')")
                return Fail($"the primary's diff: \"{diff}\"");
            if (await Viewed(RemoteFilesList, $"file:{appPy}") is var file && file != "print('primary')")
                return Fail($"the primary's file: \"{file}\"");
            RemoteFilesList.Children.OfType<System.Windows.Controls.Button>().FirstOrDefault(b => Equals(b.Tag, $"dir:{src}"))?.RaiseEvent(click);
            for (var waited = 0; waited < 5000 && !Tags(RemoteFilesList).Contains("main.py"); waited += 50)
                await Task.Delay(50);
            if (Tags(RemoteFilesList) != $"dir:{there}|file:{Path.Combine(src, "main.py")}")
                return Fail($"the primary's src folder: [{Tags(RemoteFilesList)}]");
            // the Code view's "/" list is the primary's too, and its Plus menu has no Add folder
            var slashTest = _skillCompletionTest;
            _skillCompletionTest = () => true;
            List<string> CodeSlash()
            {
                CodeInput.Text = "/";
                CodeInput.CaretIndex = 1;
                RefreshSkillCompletion(CodeInput);
                return _skillPopup is { IsOpen: true } ? SkillRowList().Select(r => r.Tag as string ?? "").ToList() : [];
            }
            var codeSlash = CodeSlash();
            for (var waited = 0; waited < 5000 && !codeSlash.Contains("stubcmd"); waited += 50)
            {
                await Task.Delay(50); // the primary's list is fetched on the first "/"
                codeSlash = CodeSlash();
            }
            CodeInput.Clear();
            CloseSkillCompletion();
            _skillCompletionTest = slashTest;
            if (!codeSlash.Contains("stubcmd") || codeSlash.Contains("clear"))
                return Fail($"the '/' list in a remote code chat: [{string.Join(" ", codeSlash)}], not the primary's");
            if (PlusMenu(new System.Windows.Controls.Button(), _code).Items.OfType<System.Windows.Controls.MenuItem>().Any(m => m.Header as string == "Add folder"))
                return Fail("the Code view's Plus menu offers Add folder in Remote");
            // read-only: no editable box, no button but the rows and Close; the title bar's Editor shows these panels, never this PC's editor
            EditorButton.RaiseEvent(click);
            var hid = WorkerRail.Visibility == System.Windows.Visibility.Visible;
            EditorButton.RaiseEvent(click);
            if (Under(RemoteCodePanel).OfType<System.Windows.Controls.TextBox>().Any(t => !t.IsReadOnly) ||
                Under(RemoteCodePanel).OfType<System.Windows.Controls.Primitives.ButtonBase>().Count(b => b.Tag is not string t || !t.StartsWith("dir:") && !t.StartsWith("file:") && !t.StartsWith("change:")) != 1 ||
                !hid || RemoteCodePanel.Visibility != System.Windows.Visibility.Visible || EditorPanel.Visibility == System.Windows.Visibility.Visible || EditorSaveButton.IsVisible || _editorFile != editorFile)
                return Fail($"the panels are not read-only: editable {Under(RemoteCodePanel).OfType<System.Windows.Controls.TextBox>().Count(t => !t.IsReadOnly)}, Editor toggles them {hid}/{RemoteCodePanel.Visibility}, this PC's editor {EditorPanel.Visibility} (save {EditorSaveButton.IsVisible}, file {_editorFile})");
            CodeInput.Text = "add a test";
            SendOrQueue(_code);
            for (var waited = 0; waited < 5000 && sent is null; waited += 50)
                await Task.Delay(50);
            if (sent?["id"]?.ToString() != "k1" || sent["text"]?.ToString() != "add a test" || CodeInput.Text.Length != 0)
                return Fail($"the Code-view send: posted {sent?.ToJsonString() ?? "nothing"}, input \"{CodeInput.Text}\"");
            stream.Publish("k1", """{"e":"state","busy":true}""");
            stream.Publish("k1", """{"e":"delta","role":"planner","kind":"text","text":"working"}""");
            for (var waited = 0; waited < 5000 && _reply?.AnswerText.ToString() != "working"; waited += 50)
                await Task.Delay(50);
            if (!_remoteLive || _turn != _code || _reply?.AnswerText.ToString() != "working" || CodeStartButton.IsVisible)
                return Fail($"the stream: live {_remoteLive}, into Code {_turn == _code}, shown \"{_reply?.AnswerText}\", start {CodeStartButton.IsVisible}");
            stream.Publish("k1", """{"e":"message","role":"planner","text":"step two done\nand more"}"""); // 5b: a run's event reaches the run log
            for (var waited = 0; waited < 5000 && !RemoteRunLog.Text.Contains("RESPONSE step two done"); waited += 50)
                await Task.Delay(50);
            if (RemoteRunLog.Text != "RUN started on the primary\nRESPONSE step two done" || _reply?.AnswerText.ToString() != "working")
                return Fail($"the streamed run event: run log \"{RemoteRunLog.Text}\", reply \"{_reply?.AnswerText}\"");
            StopWork_Click(CodeStop, new System.Windows.RoutedEventArgs());
            for (var waited = 0; waited < 5000 && stops == 0; waited += 50)
                await Task.Delay(50);
            if (stops != 1)
                return Fail($"Stop posted {stops} stops");
            stream.Publish("k1", """{"e":"saved"}""");
            for (var waited = 0; waited < 5000 && _remoteLive; waited += 50)
                await Task.Delay(50);
            if (_process is not null || _chatProcess is not null || _remoteLive || _codeConv is not null)
                return Fail($"after the turn: process {_process is not null}, chat process {_chatProcess is not null}, live {_remoteLive}, local conversation {_codeConv?.Id}");

            // 5a-3: New code chat from the sidebar: the folder browser, a refusal, then the new chat in the Code view
            var (steps, refused) = (new List<string>(), "");
            _remoteFoldersHook = async b =>
            {
                steps.Add(Rows(b));
                await Into(b, "P:\\");
                steps.Add(Rows(b));
                await Into(b, "work");
                steps.Add(Rows(b));
                await Into(b, "..");
                steps.Add(Rows(b));
                await Into(b, "Y-LAI");
                b.Use.RaiseEvent(click);
                await b.Pending;
                refused = $"{b.Error.Text}|{b.Error.Visibility}|opened {b.Opened}|{_remote?.Id}";
                await Into(b, "..");
                await Into(b, "work");
                b.Use.RaiseEvent(click);
                await b.Pending;
            };
            if (SidebarList.Children.OfType<System.Windows.Controls.Button>().FirstOrDefault(b => Equals(b.Tag, "+New code chat")) is not { } newCode)
                return Fail("no New code chat in the sidebar");
            newCode.RaiseEvent(click);
            for (var waited = 0; waited < 5000 && _remote?.Id != "k2"; waited += 50)
                await Task.Delay(50);
            const string browsed = ":P:\\ / P:\\:Drives|work|Y-LAI / P:\\work:..|app / P:\\:Drives|work|Y-LAI";
            if (string.Join(" / ", steps) != browsed)
                return Fail($"the folder browser showed [{string.Join(" / ", steps)}], not [{browsed}]");
            if (refused != "That folder is the workflow root|Visible|opened False|k1")
                return Fail($"the workflow root's refusal: {refused}");
            if (string.Join(" ", news) != """{"folder":"P:\\Y-LAI"} {"folder":"P:\\work"}""")
                return Fail($"posted to /api/code/new: {string.Join(" ", news)}");
            if (_remote is not { Code: true, Id: "k2" } || NavCode.IsChecked != true || _codeConv is not null || localPicks != 0 || _process is not null || _chatProcess is not null)
                return Fail($"the new code chat: remote {_remote?.Id} code {_remote?.Code}, Code view {NavCode.IsChecked}, local conversation {_codeConv?.Id}, this PC's folder dialog {localPicks}, process {_process is not null}/{_chatProcess is not null}");
            for (var waited = 0; waited < 5000 && !SidebarList.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Any(b => Equals(b.Tag, "remote:k2")); waited += 50)
                await Task.Delay(50);
            if (!SidebarList.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Any(b => Equals(b.Tag, "remote:k2") && b.IsChecked == true))
                return Fail("the new code chat is not in the sidebar, highlighted");
            if (Directory.EnumerateFileSystemEntries(there).Any() || _editorFile != editorFile)
                return Fail($"a file of the primary's was written or opened here: [{string.Join(", ", Directory.EnumerateFileSystemEntries(there))}], editor {_editorFile}");
            return Snapshot() == before || Fail("this PC's store changed");
        }
        finally
        {
            (_settings.SyncMode, _remoteFind, _codeFolderPick, _remoteFoldersHook) = (mode, find, null, null);
            try { Directory.Delete(there, true); } catch (IOException) { }
            CodeInput.Clear();
            RefreshModeSwitch();
            ProjectPath = folder;
            server.Stop();
        }
    }
}
