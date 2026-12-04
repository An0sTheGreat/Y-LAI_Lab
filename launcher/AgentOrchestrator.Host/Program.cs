using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace AgentOrchestrator;

// y-lai-lab-host [--self-test] [--port N] [--dev-login LOGIN]: the phone app served from this PC (WebServer + WebApi on HeadlessHost),
// published on the tailnet by `tailscale serve` as the desktop app does (MainWindow.WebApp.cs). Ctrl+C / SIGTERM turns Serve off.
// --dev-login (testing only, as the desktop's --webapp-dev): no Tailscale; a local request without the header counts as LOGIN.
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
                Console.WriteLine("self-test passed");
                return 0;
            }
            catch (Exception x)
            {
                Console.Error.WriteLine("self-test failed: " + x);
                return 1;
            }
        }
        var port = int.TryParse(Arg("--port"), out var p) ? p : new AppSettings().WebAppPort;
        var dev = Arg("--dev-login");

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

        var quit = new TaskCompletionSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; quit.TrySetResult(); };
        using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, c => { c.Cancel = true; quit.TrySetResult(); });
        await quit.Task;
        server.Stop();
        host.StopRun();
        if (dev is null)
            await Tailscale.ServeOffAsync(CancellationToken.None);
        return 0;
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
