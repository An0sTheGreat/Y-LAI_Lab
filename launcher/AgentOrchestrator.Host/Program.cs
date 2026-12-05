using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace AgentOrchestrator;

// y-lai-lab-host [--keys | --set-key ENV [label] | --select-key ENV label | --remove-key ENV label] (KeyCli) [--self-test] [--port N] [--dev-login LOGIN]: the phone app served from this PC (WebServer + WebApi on HeadlessHost),
// published on the tailnet by `tailscale serve` as the desktop app does (MainWindow.WebApp.cs). Ctrl+C / SIGTERM turns Serve off.
// --dev-login (testing only, as the desktop's --webapp-dev): no Tailscale; a local request without the header counts as LOGIN.
// It needs its own --port (never WebAppPort), and a proxied request (X-Forwarded-*, Tailscale-*) is refused (WebServer.Refused).
internal static class Program
{
    [SupportedOSPlatform("windows")]
    private static byte[] Protect(byte[] b) => ProtectedData.Protect(b, null, DataProtectionScope.CurrentUser);
    [SupportedOSPlatform("windows")]
    private static byte[] Unprotect(byte[] b) => ProtectedData.Unprotect(b, null, DataProtectionScope.CurrentUser);

    private static async Task<int> Main(string[] args)
    {
        if (OperatingSystem.IsWindows()) // API keys in keys.json are DPAPI blobs for this Windows user, as the desktop app's (App.xaml.cs)
        {
            SecretStore.WindowsProtect = Protect;
            SecretStore.WindowsUnprotect = Unprotect;
        }
        string? Arg(string name) => Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        if (args.Contains("--self-test"))
        {
            try
            {
                CoreSelfTest.Run();
                HeadlessHost.SelfTest();
                SelfTest();
                KeyCli.SelfTest();
                Console.WriteLine("self-test passed");
                return 0;
            }
            catch (Exception x)
            {
                Console.Error.WriteLine("self-test failed: " + x);
                return 1;
            }
        }
        if (KeyCli.IsKeyMode(args))
            return KeyCli.Run(args, KeyCli.ReadStdin, Console.Out, Console.Error);
        var webAppPort = new AppSettings().WebAppPort;
        var port = int.TryParse(Arg("--port"), out var p) ? p : webAppPort;
        var dev = Arg("--dev-login");
        if (DevPortProblem(dev, Arg("--port"), webAppPort) is { } refused)
        {
            Console.Error.WriteLine(refused);
            return 1;
        }

        BeforeServe();
        Tailscale.State? tailnet = null;
        if (dev is null)
        {
            tailnet = await Tailscale.StatusAsync();
            if (Tailscale.WebAppProblem(tailnet, Tailscale.Exe is not null) is { } why)
            {
                Console.Error.WriteLine("Tailscale: " + why);
                return 1;
            }
        }
        using var ui = new UiLoop();
        var host = new HeadlessHost(ui, () => tailnet);
        var api = new WebApi(host, ui);
        var server = new WebServer(() => dev ?? tailnet?.Login, () => tailnet?.OwnerOrigins, api.Handle) { DevLogin = dev };
        if (!server.Start(port) || dev is not null && server.Port != port)
        {
            server.Stop();
            Console.Error.WriteLine($"no free port from {port}");
            return 1;
        }
        if (dev is null)
        {
            var (served, output) = await Tailscale.ServeAsync(server.Port!.Value, CancellationToken.None);
            if (!served)
            {
                server.Stop();
                Console.Error.WriteLine(Tailscale.ServeFailure(output) is { Length: > 0 } line ? $"tailscale serve: {line}" : "tailscale serve did not publish it");
                return 1;
            }
            Console.WriteLine($"Phone app: https://{tailnet!.DnsName}/ serves http://127.0.0.1:{server.Port}/ (data {AppSettings.DataRoot})");
        }
        else
            Console.WriteLine($"Phone app (dev, no Tailscale): http://127.0.0.1:{server.Port}/ as {dev} (data {AppSettings.DataRoot})");

        if (dev is null) // a crash still takes the phone app off the tailnet
            AppDomain.CurrentDomain.UnhandledException += (_, _) =>
            {
                try { Tailscale.ServeOffAsync(CancellationToken.None).Wait(TimeSpan.FromSeconds(10)); } catch (Exception) { }
            };
        var quit = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; quit.TrySetResult(); };
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; quit.TrySetResult(); });
        using var hup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, c => { c.Cancel = true; quit.TrySetResult(); });
        using var sigquit = PosixSignalRegistration.Create(PosixSignal.SIGQUIT, c => { c.Cancel = true; quit.TrySetResult(); });
        await quit.Task;
        try
        {
            server.Stop();
            try { await ui.InvokeAsync(host.StopRun).WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (TimeoutException)
            {
                // the UI loop is stuck: best effort, kill the engine from here so it is less likely to record a llama-server after StopLlama
                // has read the file. The one call of StopRun off the loop thread: it reads _run once, which only the (stuck) loop clears and
                // disposes, and a Kill on a disposed Process throws InvalidOperationException, which StopRun catches. Keep StopRun that small.
                host.StopRun();
            }
        }
        catch (Exception x) { Console.Error.WriteLine("stopping the run: " + x.Message); }
        finally
        {
            if (dev is null)
                await Tailscale.ServeOffAsync(CancellationToken.None);
        }
        StopLlama(LauncherLogic.LlamaStateFile);
        return 0;
    }

    // Before serving (Main, and the self-test through this same method): saved API keys into the environment the engine inherits;
    // a key changed with the key options needs a host restart.
    internal static void BeforeServe() => ApiKeys.ApplyAll();

    // --dev-login answers any local request as the owner, so it needs its own --port: never the phone app's WebAppPort, which a
    // persisted `tailscale serve --bg` may still forward the tailnet (or Funnel) to. The refusal, or null to go on.
    internal static string? DevPortProblem(string? dev, string? portArg, int webAppPort) =>
        dev is null ? null
        : !int.TryParse(portArg, out var port) ? "--dev-login needs its own --port (not the phone app's port)"
        : port == webAppPort ? $"--dev-login cannot use the phone app's port {webAppPort}: Tailscale Serve may forward to it" : null;

    // As the desktop does on close: stops the llama-servers the engine recorded in its state file (only pids still named
    // llama-server, never an unrelated one) and deletes the file. The engine leaves them loaded between turns.
    internal static void StopLlama(string stateFile)
    {
        try
        {
            if (LauncherLogic.StopLlamaServer(stateFile))
                Console.WriteLine("Stopped the local llama-server.");
        }
        catch (Exception x) { Console.Error.WriteLine("stopping llama-server: " + x.Message); }
    }

    internal static void SelfTest()
    {
        if (OperatingSystem.IsLinux())
        {
            // Covered: a process named llama-server that is recorded in the state file is stopped and the file deleted; a recorded
            // process named sleep is left alone (name check); a second process named llama-server that is NOT recorded is left alone
            // (state-file check). Only pids this test started are ever killed, never a real llama-server.
            var dir = Directory.CreateTempSubdirectory("host-llama-test").FullName;
            Process? recorded = null, other = null, unrecorded = null;
            try
            {
                var fake = Path.Combine(dir, "llama-server");
                File.Copy("/bin/sleep", fake);
                File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                recorded = Process.Start(fake, "60") ?? throw new InvalidOperationException("Host self-test: could not start the stand-in");
                other = Process.Start("/bin/sleep", "60") ?? throw new InvalidOperationException("Host self-test: could not start the bystander");
                unrecorded = Process.Start(fake, "60") ?? throw new InvalidOperationException("Host self-test: could not start the unrecorded stand-in");
                var state = Path.Combine(dir, "state.json");
                File.WriteAllText(state, $$"""{"servers": [{"pid": {{recorded.Id}}, "port": 8899}, {"pid": {{other.Id}}, "port": 8900}]}""");
                StopLlama(state);
                if (!recorded.WaitForExit(5000) || other.HasExited || unrecorded.HasExited || File.Exists(state))
                    throw new InvalidOperationException("Host self-test: shutdown must stop the recorded llama-server and nothing else");
            }
            finally
            {
                try { other?.Kill(); } catch (Exception) { }
                try { unrecorded?.Kill(); } catch (Exception) { }
                try { recorded?.Kill(); } catch (Exception) { }
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
        }
        if (DevPortProblem(null, null, 8790) is not null || DevPortProblem("a@b", "18765", 8790) is not null ||
            DevPortProblem("a@b", null, 8790) is null || DevPortProblem("a@b", "x", 8790) is null || DevPortProblem("a@b", "8790", 8790) is null)
            throw new InvalidOperationException("Host self-test: --dev-login takes only its own --port, never the phone app's");
    }
}

// The host's "UI thread": one worker thread runs every IAppHost call in order, as WPF's Dispatcher does for the desktop.
internal sealed class UiLoop : IUiDispatcher, IDisposable
{
    private readonly BlockingCollection<Action> _work = [];

    public UiLoop() => new Thread(() => { foreach (var a in _work.GetConsumingEnumerable()) a(); }) { IsBackground = true, Name = "ui" }.Start();

    public Task<T> InvokeAsync<T>(Func<T> f)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() => { try { done.SetResult(f()); } catch (Exception x) { done.SetException(x); } });
        return done.Task;
    }

    public Task InvokeAsync(Action a) => InvokeAsync(() => { a(); return true; });
    public void Post(Action a) => _work.Add(a);
    public void Dispose() => _work.CompleteAdding();
}
