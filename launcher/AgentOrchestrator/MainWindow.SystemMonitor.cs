namespace AgentOrchestrator;

// System Monitoring's app side (SystemStats.cs): this PC's snapshot with the app's state, GET /system/stats on the share server
// (StartImageShare wires ServeSystemStatsAsync), and the monitor the page starts on open and stops on close.
public partial class MainWindow
{
    private SystemMonitor? _systemMonitor;
    internal SystemMonitor SystemMonitor => _systemMonitor ??= new(MonitoredPcs, LocalStatsAsync, SystemStats.FetchPeerStats);

    // This PC, then the account's online Windows PCs (the last Tailscale status read, MainWindow.Tailnet.cs).
    internal IReadOnlyList<SystemStats.Peer> MonitoredPcs() => SystemStats.MonitoredPcs(_tailnet);

    // Model: the cards' models with a llama-server running (their ports from the engine's events); Busy: a chat/code turn, a run or a picture.
    private (string? Model, bool Busy) AppStats() =>
        (string.Join(", ", _cards.Where(c => _llamaPorts.ContainsKey(c.Role)).Select(c => c.ModelName).Distinct()) is { Length: > 0 } m ? m : null,
         _chatBusy || _process is not null || ImageBusy);

    // From any thread: the app's state is read on the UI thread, the machine sample off it.
    private async Task<SystemStats.Snapshot> LocalStatsAsync()
    {
        var (model, busy) = await Dispatcher.InvokeAsync(AppStats);
        return await Task.Run(() => SystemStats.Collect(model, busy));
    }

    // On the server's thread; the own account from the last status read (every minute), as the profile card shows it.
    private Task<ImageShare.Response> ServeSystemStatsAsync(ImageShare.Request request) =>
        SystemStats.ServeAsync(request, Tailscale.WhoIsAsync, () => _tailnet is { SignedIn: true } t ? t.Self!.UserId : null, LocalStatsAsync);
}
