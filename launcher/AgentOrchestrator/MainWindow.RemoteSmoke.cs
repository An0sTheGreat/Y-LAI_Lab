using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json.Nodes;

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
}
