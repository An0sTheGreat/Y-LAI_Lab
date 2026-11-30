using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace AgentOrchestrator;

// --mem-report <file>: the off-screen window opens each sidebar page, the browser and the terminal in turn, back to Chat, then
// waits 70 s (past the web panes' idle release); one line per step: this process's working set and private bytes, and the summed
// working set of its msedgewebview2 descendants, after a full collect. Then a check: an opened and closed browser leaves no WebView2
// alive once its idle passes (the idle shortened). Exit 1 when that check fails.
public partial class MainWindow
{
    internal async Task<bool> MemReport(string file)
    {
        using var output = new StreamWriter(file) { AutoFlush = true };
        output.WriteLine($"{"step",-22}{"working MB",12}{"private MB",12}{"webview2 MB",13}{"webview2 n",11}");
        async Task Line(string step)
        {
            await Task.Delay(1500); // the page's own loads settle
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            await Task.Delay(500);
            using var self = Process.GetCurrentProcess();
            var web = WebViewProcesses();
            long webSet = 0;
            foreach (var p in web)
                using (p)
                    try { webSet += p.WorkingSet64; } catch (InvalidOperationException) { }
            output.WriteLine($"{step,-22}{self.WorkingSet64 / 1048576.0,12:F1}{self.PrivateMemorySize64 / 1048576.0,12:F1}{webSet / 1048576.0,13:F1}{web.Count,11}");
        }
        await Task.Delay(300);
        await Line("start");
        foreach (var page in new[] { "Model Hub", "Model Settings", "Remote API", "Images", "Text to Speech", "Skills", "Learning", "Memory & Knowledge" })
        {
            var row = SidebarList.Children.OfType<Button>().First(r => r.Tag as string == "+" + page);
            row.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Line(page);
        }
        OpenBrowser("about:blank", trusted: true);
        await Line("Browser");
        OpenTerminal();
        await Line("Terminal");
        ShowWorkerRail();
        ShowView(chat: true);
        await Line("back to Chat");
        await Task.Delay(TimeSpan.FromSeconds(70));
        await Line("70 s later");

        // The check: the browser opened and closed, its idle shortened: no WebView2 alive after it.
        var idle = WebIdle;
        WebIdle = TimeSpan.FromSeconds(1);
        OpenBrowser("about:blank", trusted: true);
        var made = _tabs.Select(t => new WeakReference(t.Web)).ToList();
        for (var i = 0; i < 100 && _tab?.Web.CoreWebView2 is null; i++)
            await Task.Delay(100);
        var started = _tab?.Web.CoreWebView2 is not null;
        ShowWorkerRail();
        await Task.Delay(3000);
        WebIdle = idle;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var alive = made.Count(w => w.IsAlive) + BrowserHost.Children.Count;
        output.WriteLine($"browser idle check: started {started}, WebView2 alive {alive}");

        // The release check: each page that rebuilds on every visit, once left (the next page opened), has no children in its host.
        var hosts = new[] { ("Model Hub", ModelHubView), ("Remote API", RemoteApiView), ("Skills", SkillsView), ("Learning", LearningView), ("Model Settings", (Grid?)null) };
        var kept = new List<string>();
        OpenPage(hosts[0].Item1);
        for (var i = 1; i < hosts.Length; i++)
        {
            OpenPage(hosts[i].Item1);
            await Task.Delay(1000); // the fade-out, then the release
            if (hosts[i - 1].Item2 is { Children.Count: > 0 } left)
                kept.Add($"{hosts[i - 1].Item1} ({left.Children.Count})");
        }
        output.WriteLine("released pages: " + (kept.Count == 0 ? "all four empty after leaving" : "still built: " + string.Join(", ", kept)));
        return started && made.Count > 0 && alive == 0 && kept.Count == 0;

        void OpenPage(string name) =>
            SidebarList.Children.OfType<Button>().First(r => r.Tag as string == "+" + name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    // msedgewebview2 processes below this one (the browser process and its renderers).
    private static List<Process> WebViewProcesses()
    {
        var parents = new Dictionary<int, int>();
        var snap = CreateToolhelp32Snapshot(2, 0); // TH32CS_SNAPPROCESS
        try
        {
            var entry = new ProcessEntry { Size = Marshal.SizeOf<ProcessEntry>() };
            for (var ok = Process32First(snap, ref entry); ok; ok = Process32Next(snap, ref entry))
                parents[entry.Pid] = entry.ParentPid;
        }
        finally { CloseHandle(snap); }
        var mine = new HashSet<int> { Environment.ProcessId };
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var (pid, parent) in parents)
                if (mine.Contains(parent) && mine.Add(pid))
                    grew = true;
        }
        mine.Remove(Environment.ProcessId);
        return Process.GetProcessesByName("msedgewebview2").Where(p => { var keep = mine.Contains(p.Id); if (!keep) p.Dispose(); return keep; }).ToList();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public int Size, Usage, Pid;
        public IntPtr HeapId;
        public int ModuleId, Threads, ParentPid, BasePriority, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }
    [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] private static extern bool Process32First(IntPtr snap, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] private static extern bool Process32Next(IntPtr snap, ref ProcessEntry entry);
}
