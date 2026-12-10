using System.IO;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace AgentOrchestrator;

// The system tray (the app run normally, not a test mode): the window's × and Windows' own Close (Alt+F4, the taskbar)
// hide it to the tray, where its icon opens it again (click) or quits (its menu). The app keeps running meanwhile: its
// models, sharing and the phone app stay up. A close sent by another program (WM_CLOSE alone, as publish.ps1 sends) still
// quits, as does Windows signing out. Start with Windows (Settings > General) starts it hidden in the tray (--tray).
public partial class MainWindow
{
    internal System.Windows.Forms.NotifyIcon? _tray; // null in test modes: closing then closes
    // One per exe location: a smoke or a worktree build never takes the published app's --quit (an auto-reset event wakes one waiter).
    internal static readonly string QuitEvent = QuitEventFor(Environment.ProcessPath ?? "");
    internal const string LegacyQuitEvent = "AgentOrchestrator-Quit-"; // + user name: builds before this one listen here
    // A second launch from the same location (a taskbar or Start menu click while the app sits in the tray) sets this and exits;
    // the running copy shows its window (App.xaml.cs).
    internal static readonly string ShowEvent = QuitEvent.Replace("-Quit-", "-Show-");
    internal static string QuitEventFor(string exe) => $"AgentOrchestrator-Quit-{Environment.UserName}-" +
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(exe.ToLowerInvariant())))[..16];
    private bool _trayTold; // the first hide this session says where the app went
    private WindowState _trayRestore = WindowState.Normal;

    // Called by App for a normal start; hidden: --tray (Start with Windows).
    internal void InitTray(bool hidden)
    {
        var tray = _tray = _notifier = new System.Windows.Forms.NotifyIcon { Icon = AppIcon(), Text = "Y-LAI Lab", Visible = true };
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open Y-LAI Lab", null, (_, _) => ShowFromTray());
        menu.Items.Add("Quit", null, (_, _) => Quit());
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left)
                ShowFromTray();
        };
        tray.BalloonTipClicked += (_, _) => ShowFromTray();
        Closed += (_, _) => tray.Dispose(); // the tray icon goes with the app
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(TrayCloseHook);
        // "Y-LAI Lab.exe --quit" sets this event: the real close, as Quit (a hidden window has no main window to close)
        var quit = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEvent);
        ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => Dispatcher.BeginInvoke(Quit), null, Timeout.Infinite, executeOnlyOnce: false);
        Closed += (_, _) => quit.Dispose();
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEvent);
        ThreadPool.RegisterWaitForSingleObject(show, (_, _) => Dispatcher.BeginInvoke(ShowFromTray), null, Timeout.Infinite, executeOnlyOnce: false);
        Closed += (_, _) => show.Dispose();
        if (hidden) // shown minimized and unfocused (so it loads), then hidden; the tray restores the saved size
        {
            (_trayRestore, ShowActivated, WindowState) = (WindowState, false, WindowState.Minimized);
            Loaded += (_, _) => Dispatcher.BeginInvoke(() => HideToTray(quiet: true));
        }
    }

    // Windows' own Close (Alt+F4, the taskbar's or the system menu's): WM_SYSCOMMAND SC_CLOSE goes to the tray. A bare WM_CLOSE
    // (another program closing the app) is left alone, so it quits.
    private IntPtr TrayCloseHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int SysCommand = 0x0112, ScClose = 0xF060;
        if (msg == SysCommand && (wParam.ToInt64() & 0xFFF0) == ScClose && _tray is not null)
        {
            handled = true;
            HideToTray();
        }
        return IntPtr.Zero;
    }

    internal void HideToTray(bool quiet = false)
    {
        EndCall(); // the microphone is never left open in the tray
        StopDictation();
        StopSpeaking();
        if (_tray is null)
        {
            Close();
            return;
        }
        if (WindowState != WindowState.Minimized)
            _trayRestore = WindowState;
        _systemMonitor?.Stop(); // no polling from the tray; ShowFromTray starts it again if the page is open
        Hide();
        if (!quiet && !_trayTold)
            _tray.ShowBalloonTip(4000, "Y-LAI Lab is still running", "It keeps working in the tray. Click its icon to open it, or right-click it to quit.",
                System.Windows.Forms.ToolTipIcon.None);
        _trayTold = true;
    }

    internal void ShowFromTray()
    {
        ShowActivated = true; // a --tray start set it false; WPF refuses to show a maximized window that does not activate
        Show();
        if (_systemMonitorOpen)
            SystemMonitor.Start();
        if (WindowState == WindowState.Minimized)
            WindowState = _trayRestore;
        Activate();
    }

    // Quit from the tray: the real close (OnClosing still asks about a running task; a No keeps the app, in the tray).
    private void Quit()
    {
        ShowFromTray(); // its questions need the window
        Close();
    }

    // ---- Start with Windows: the current user's Run key holds "<exe>" --tray while it is on (the key is the truth, not a setting)

    internal string _runKey = @"Software\Microsoft\Windows\CurrentVersion\Run"; // --ui-smoke points it elsewhere
    private const string RunValue = AppRename.NewName;

    // The rename: a Run value under the old name moves to the new name, pointing at the Y-LAI Lab.exe beside the old command's exe
    // (the published one) when it exists, else at this exe (nothing is written when there is no old value).
    internal void MigrateRunValue()
    {
        using var key = Registry.CurrentUser.CreateSubKey(_runKey);
        if (key.GetValue(AppRename.OldName) is not object old)
            return;
        key.DeleteValue(AppRename.OldName, throwOnMissingValue: false);
        var exe = Environment.ProcessPath;
        var quoted = old.ToString() is { Length: > 1 } text && text[0] == '"' ? text[1..].Split('"')[0] : "";
        if (Path.GetDirectoryName(quoted) is { Length: > 0 } dir && File.Exists(Path.Combine(dir, AppRename.NewName + ".exe")))
            exe = Path.Combine(dir, AppRename.NewName + ".exe");
        key.SetValue(RunValue, $"\"{exe}\" --tray");
        StartupToggle.IsChecked = StartsWithWindows();
    }

    private bool StartsWithWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_runKey);
        return key?.GetValue(RunValue) is string command && command.Contains(Environment.ProcessPath ?? "\u0000", StringComparison.OrdinalIgnoreCase);
    }

    private void SetStartWithWindows(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_runKey);
        if (on)
            key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" --tray");
        else
            key.DeleteValue(RunValue, throwOnMissingValue: false);
    }

    private void InitStartup() => StartupToggle.IsChecked = StartsWithWindows();

    private void Startup_Click(object sender, RoutedEventArgs e)
    {
        try { SetStartWithWindows(StartupToggle.IsChecked == true); }
        catch (Exception x) when (x is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            Toast("Could not change Start with Windows: " + x.Message, "#FF667A");
        }
        StartupToggle.IsChecked = StartsWithWindows(); // what Windows will do
    }

    // --ui-smoke: × and Alt+F4 hide to the tray (the window stays, hidden) and the tray brings it back; Start with Windows writes
    // and removes the Run value ("<exe>" --tray) in a test key.
    internal async Task<bool> TraySmoke(Func<Task> settle)
    {
        static bool Fail(string what) { Console.Error.WriteLine($"ui-smoke: tray: {what}"); return false; }
        var (runKey, notifier) = (_runKey, _notifier);
        _runKey = @"Software\AgentOrchestratorSmoke\Run";
        InitTray(hidden: false);
        _trayTold = true; // no balloon from a test
        try
        {
            Close_Click(this, new RoutedEventArgs());
            await settle();
            if (IsVisible || !_tray!.Visible)
                return Fail($"× left the window visible {IsVisible}, tray {_tray!.Visible}");
            ShowFromTray();
            await settle();
            if (!IsVisible)
                return Fail("the tray did not bring the window back");
            var handled = false;
            TrayCloseHook(IntPtr.Zero, 0x0112, new IntPtr(0xF060), IntPtr.Zero, ref handled); // Alt+F4
            await settle();
            if (!handled || IsVisible)
                return Fail("Alt+F4 did not go to the tray");
            ShowFromTray();
            await settle();
            // a --tray start (ShowActivated false) whose saved size is maximized: the tray (and --quit) bring it back without a crash
            (ShowActivated, WindowState) = (false, WindowState.Maximized); // a --tray start, then opened maximized and sent back to the tray
            HideToTray(quiet: true);
            await settle();
            try { ShowFromTray(); }
            catch (InvalidOperationException x) { return Fail("showing a maximized --tray window threw: " + x.Message); }
            await settle();
            if (!IsVisible || WindowState != WindowState.Maximized)
                return Fail($"a maximized --tray window came back {(IsVisible ? WindowState.ToString() : "hidden")}");
            WindowState = WindowState.Normal;
            await settle();
            StartupToggle.IsChecked = true;
            Startup_Click(StartupToggle, new RoutedEventArgs());
            using (var key = Registry.CurrentUser.OpenSubKey(_runKey))
                if (key?.GetValue(RunValue) is not string command || command != $"\"{Environment.ProcessPath}\" --tray" || StartupToggle.IsChecked != true)
                    return Fail("Start with Windows did not write the Run value");
            StartupToggle.IsChecked = false;
            Startup_Click(StartupToggle, new RoutedEventArgs());
            using (var key = Registry.CurrentUser.OpenSubKey(_runKey))
                if (key?.GetValue(RunValue) is not null || StartupToggle.IsChecked != false)
                    return Fail("Start with Windows off left the Run value");
            // the rename: the old command's folder holds the published Y-LAI Lab.exe: the new value points at it, keeping --tray
            var published = Path.Combine(Path.GetTempPath(), $"RunValue-smoke-{Guid.NewGuid():N}");
            try
            {
                Directory.CreateDirectory(published);
                File.WriteAllText(Path.Combine(published, AppRename.NewName + ".exe"), "");
                using (var key = Registry.CurrentUser.CreateSubKey(_runKey))
                    key.SetValue(AppRename.OldName, $"\"{Path.Combine(published, AppRename.OldName + ".exe")}\" --tray");
                MigrateRunValue();
                using (var key = Registry.CurrentUser.OpenSubKey(_runKey))
                    if (key?.GetValue(AppRename.OldName) is not null || key?.GetValue(AppRename.NewName) is not string kept || kept != $"\"{Path.Combine(published, AppRename.NewName + ".exe")}\" --tray")
                        return Fail("the Run value did not follow the published Y-LAI Lab.exe");
                Console.Error.WriteLine("ui-smoke: Run value follows the published exe ok");
            }
            finally { Directory.Delete(published, recursive: true); }
            using (var key = Registry.CurrentUser.CreateSubKey(_runKey))
                key.DeleteValue(AppRename.NewName, throwOnMissingValue: false);
            // no Y-LAI Lab.exe beside the old command: the old name's Run value moves to the new name, pointing at this exe; with none, nothing is written
            using (var key = Registry.CurrentUser.CreateSubKey(_runKey))
                key.SetValue(AppRename.OldName, "\"C:\\old\\Agent Orchestrator.exe\" --tray");
            MigrateRunValue();
            using (var key = Registry.CurrentUser.OpenSubKey(_runKey))
                if (key?.GetValue(AppRename.OldName) is not null || key?.GetValue(AppRename.NewName) is not string moved || moved != $"\"{Environment.ProcessPath}\" --tray")
                    return Fail("the old Run value did not move to the new name");
            StartupToggle.IsChecked = false;
            Startup_Click(StartupToggle, new RoutedEventArgs());
            MigrateRunValue();
            using (var key = Registry.CurrentUser.OpenSubKey(_runKey))
                if (key?.GetValue(AppRename.NewName) is not null || key?.GetValue(AppRename.OldName) is not null)
                    return Fail("migrating with no old Run value wrote one");
            Console.Error.WriteLine("ui-smoke: Start with Windows rename ok");
            return true;
        }
        finally
        {
            Show();
            _tray?.Dispose();
            (_tray, _notifier, _runKey) = (null, notifier, runKey);
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\AgentOrchestratorSmoke", throwOnMissingSubKey: false);
        }
    }
}
