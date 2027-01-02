using System.Windows;

namespace AgentOrchestrator;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // The old Agent Orchestrator.exe (a shortcut, Start with Windows) starts the renamed Y-LAI Lab.exe beside it with the same arguments
        if (AppRename.ForwardTarget(Environment.ProcessPath ?? "", System.IO.File.Exists) is { } forward)
        {
            var start = new System.Diagnostics.ProcessStartInfo(forward) { UseShellExecute = false };
            foreach (var arg in e.Args)
                start.ArgumentList.Add(arg);
            try
            {
                using var child = System.Diagnostics.Process.Start(start);
                // a plain start (--tray, --update-failed <file>, --after <pid>) is a launch; anything else (--quit, --self-test, --*-smoke) is a command whose exit code matters
                var command = false;
                for (var i = 0; i < e.Args.Length; i++)
                    if (e.Args[i].Equals("--update-failed", StringComparison.OrdinalIgnoreCase) || e.Args[i].Equals("--after", StringComparison.OrdinalIgnoreCase))
                        i++;
                    else if (!e.Args[i].Equals("--tray", StringComparison.OrdinalIgnoreCase))
                        command = true;
                if (command && child is not null)
                {
                    child.WaitForExit();
                    Shutdown(child.ExitCode);
                }
                else
                    Shutdown();
                return;
            }
            catch (Exception x) when (x is System.ComponentModel.Win32Exception or InvalidOperationException) { LogCrash(x); } // could not start it: carry on as this exe
        }
        // --quit: the running app (in the tray or not) closes as its tray's Quit does; exit 1 when none is running
        if (e.Args.Contains("--quit", StringComparer.OrdinalIgnoreCase))
        {
            // every copy running from this exe's location (an auto-reset event wakes one per Set), and a build from before per-location events
            var exe = Environment.ProcessPath ?? "";
            var copies = System.Diagnostics.Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(exe)).Count(p =>
            {
                try { return p.Id != Environment.ProcessId && string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase); }
                catch (Exception x) when (x is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
            });
            var found = false;
            foreach (var name in new[] { AgentOrchestrator.MainWindow.QuitEvent, AgentOrchestrator.MainWindow.LegacyQuitEvent + Environment.UserName })
                if (EventWaitHandle.TryOpenExisting(name, out var quit))
                    using (quit)
                        for (var i = 0; i < Math.Max(1, copies); i++, found = true)
                        {
                            quit.Set();
                            Thread.Sleep(150); // the woken copy takes it before the next Set
                        }
            Environment.Exit(found ? 0 : 1);
        }
        // --after <pid>: a mode switch's restart (MainWindow.Modes.cs) waits for the old app to end (up to 30 s), so its share port is free
        if (Array.FindIndex(e.Args, a => a.Equals("--after", StringComparison.OrdinalIgnoreCase)) is var after and >= 0 && after + 1 < e.Args.Length &&
            int.TryParse(e.Args[after + 1], out var oldPid))
        {
            try
            {
                using var old = System.Diagnostics.Process.GetProcessById(oldPid);
                old.WaitForExit(TimeSpan.FromSeconds(30));
            }
            catch (Exception x) when (x is ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException) { } // it has ended already, or cannot be waited on: start anyway
        }
        if (e.Args.Contains("--updater-check", StringComparer.OrdinalIgnoreCase)) // the updater's helper against throwaway repos (MainWindow.Update.cs)
            Environment.Exit(AgentOrchestrator.MainWindow.UpdaterCheck());
        if (e.Args.Contains("--self-test", StringComparer.OrdinalIgnoreCase))
        {
            LauncherLogic.SelfTest();
            ConversationStore.SelfTest();
            Markdown.SelfTest();
            VideoGen.SelfTest();
            VideoSetup.SelfTest();
            ComfyRunner.SelfTest();
            UsageStats.SelfTest();
            VramEstimate.SelfTest();
            AgentOrchestrator.MainWindow.BrowserSelfTest();
            ComputerLogic.SelfTest();
            AgentOrchestrator.MainWindow.ToolCallSelfTest();
            AgentOrchestrator.MainWindow.RemoteApiSelfTest();
            AgentOrchestrator.MainWindow.EffortSelfTest();
            AgentOrchestrator.MainWindow.WordEndSelfTest();
            AgentOrchestrator.MainWindow.FeedScheduleSelfTest();
            AgentOrchestrator.MainWindow.SearchSelfTest();
            AgentOrchestrator.MainWindow.SkillCompleteSelfTest();
            AgentOrchestrator.MainWindow.RunLogSelfTest();
            AgentOrchestrator.MainWindow.InterruptSelfTest();
            AgentOrchestrator.MainWindow.ApprovalSelfTest();
            AgentOrchestrator.HubLogic.HubLogicSelfTest();
            AgentOrchestrator.HubDownloader.HubDownloadSelfTest();
            ApiKeys.SelfTest();
            Updater.SelfTest();
            ComponentUpdates.SelfTest();
            AgentOrchestrator.MainWindow.NotifySelfTest();
            AgentOrchestrator.MainWindow.TableMarkdownSelfTest();
            AgentOrchestrator.MainWindow.SaidSoFarSelfTest();
            AgentOrchestrator.MainWindow.SidebarCollapseSelfTest();
            ImageGen.ImageGenSelfTest();
            ImageMetadata.SelfTest();
            ModelShare.SelfTest();
            WorkerSetting.SelfTest();
            MediaFiles.SelfTest();
            Purposes.SelfTest();
            Tailscale.SelfTest();
            AgentOrchestrator.MainWindow.TerminalSelfTest();
            ImageShare.SelfTest();
            SyncStore.SelfTest();
            SettingsRecords.SelfTest();
            StoreRecords.SelfTest();
            AgentOrchestrator.MainWindow.SyncLineSelfTest();
            Profiles.SelfTest();
            Strata.SelfTest();
            Basalt.SelfTest();
            Tandem.SelfTest();
            SystemStats.SelfTest();
            WebServer.SelfTest();
            LocalApi.SelfTest();
            WebEvents.SelfTest();
            AgentOrchestrator.MainWindow.WebSpeakSelfTest();
            Speech.SelfTest();
            Tts.TtsSelfTest();
            TtsStudio.SelfTest();
            AgentOrchestrator.MainWindow.CallSelfTest();
            AgentOrchestrator.MainWindow.CallStepSelfTest();
            AgentOrchestrator.CallVisualizer.SelfTest();
            Chatterbox.ChatterboxSelfTest();
            ClipTools.SelfTest();
            AgentOrchestrator.MainWindow.LearningPagesSelfTest();
            AgentOrchestrator.MainWindow.LearningPageSelfTest();
            AppRename.SelfTest();
            FileAccessLock.SelfTest();
            Shutdown(0);
            return;
        }

        // --speech-transcribe <wav>: the speech path end to end in a test data folder (Speech.TranscribeFile), no window.
        if (Array.FindIndex(e.Args, a => a.Equals("--speech-transcribe", StringComparison.OrdinalIgnoreCase)) is var wav and >= 0 && wav + 1 < e.Args.Length)
        {
            var code = 1;
            try { code = Speech.TranscribeFile(e.Args[wav + 1]); }
            catch (Exception exception) { Console.Error.WriteLine(exception); }
            Environment.Exit(code);
        }

        // --speech-say "<text>" <out.wav> [voice | name:weight,...]: Kokoro end to end in a test data folder (Tts.SayFile), no window.
        if (Array.FindIndex(e.Args, a => a.Equals("--speech-say", StringComparison.OrdinalIgnoreCase)) is var say and >= 0 && say + 2 < e.Args.Length)
        {
            var code = 1;
            try { code = Tts.SayFile(e.Args[say + 1], e.Args[say + 2], say + 3 < e.Args.Length ? e.Args[say + 3] : Tts.Default, say + 4 < e.Args.Length ? e.Args[say + 4] : TtsModels.Full.Key); }
            catch (Exception exception) { Console.Error.WriteLine(exception); }
            Environment.Exit(code);
        }

        // --chatterbox-say "<text>" <out.wav> [clip.wav]: Chatterbox end to end in a test data folder (Chatterbox.SayFile), no window.
        if (Array.FindIndex(e.Args, a => a.Equals("--chatterbox-say", StringComparison.OrdinalIgnoreCase)) is var cb and >= 0 && cb + 2 < e.Args.Length)
        {
            var code = 1;
            try { code = Chatterbox.SayFile(e.Args[cb + 1], e.Args[cb + 2], cb + 3 < e.Args.Length ? e.Args[cb + 3] : null); }
            catch (Exception exception) { Console.Error.WriteLine(exception); }
            Environment.Exit(code);
        }

        // --speech-order-check <out.wav> cb|kokoro: Chatterbox, Kokoro and Parakeet in one process (Chatterbox.SpeechOrderCheck).
        if (Array.FindIndex(e.Args, a => a.Equals("--speech-order-check", StringComparison.OrdinalIgnoreCase)) is var order and >= 0 && order + 2 < e.Args.Length)
        {
            var code = 1;
            try { code = Chatterbox.SpeechOrderCheck(e.Args[order + 1], e.Args[order + 2]); }
            catch (Exception exception) { Console.Error.WriteLine(exception); }
            Environment.Exit(code);
        }

        // --ui-smoke: run the real window off-screen through its templates and animations; exit 1 on any exception.
        // --webapp-smoke: the same window, the phone app's checks only (MainWindow.WebApp.cs WebAppSmoke).
        var webAppSmoke = e.Args.Contains("--webapp-smoke", StringComparer.OrdinalIgnoreCase);
        var ttsSmoke = e.Args.Contains("--tts-smoke", StringComparer.OrdinalIgnoreCase); // the Text to Speech tab (MainWindow.TtsSmoke.cs)
        var runSmoke = e.Args.Contains("--run-smoke", StringComparer.OrdinalIgnoreCase); // starting a project run from Code (MainWindow.RunSmoke.cs), then the dim behind popups (MainWindow.Dim.cs)
        var multiReplySmoke = e.Args.Contains("--multi-reply-smoke", StringComparer.OrdinalIgnoreCase); // replies through a stand-in engine (MainWindow.MultiReplySmoke.cs)
        var handoffSmoke = e.Args.Contains("--handoff-smoke", StringComparer.OrdinalIgnoreCase); // super-handoff to a new chat through a stand-in engine (MainWindow.HandoffSmoke.cs)
        var strataSmoke = e.Args.Contains("--strata-smoke", StringComparer.OrdinalIgnoreCase); // Start Strata with a fake CLI (MainWindow.Strata.cs)
        var basaltSmoke = e.Args.Contains("--basalt-smoke", StringComparer.OrdinalIgnoreCase); // Start Basalt with fake seams (MainWindow.Basalt.cs)
        var videoSmoke = e.Args.Contains("--video-smoke", StringComparer.OrdinalIgnoreCase); // the video queue against FakeComfy (MainWindow.VideoSmoke.cs)
        var scriptSmoke = e.Args.Contains("--browser-script-smoke", StringComparer.OrdinalIgnoreCase); // the browser tool's 'script' (MainWindow.BrowserScriptSmoke.cs)
        var remoteSmoke = e.Args.Contains("--remote-smoke", StringComparer.OrdinalIgnoreCase); // PrimaryClient and FindPrimaryAsync (MainWindow.RemoteSmoke.cs)
        // --mem-report <file>: the memory after each page opens, written to <file> (MainWindow.MemReport.cs)
        var memReport = Array.FindIndex(e.Args, a => a.Equals("--mem-report", StringComparison.OrdinalIgnoreCase)) is var mem and >= 0 && mem + 1 < e.Args.Length
            ? System.IO.Path.GetFullPath(e.Args[mem + 1]) : null;
        if (webAppSmoke || remoteSmoke || ttsSmoke || runSmoke || multiReplySmoke || handoffSmoke || strataSmoke || basaltSmoke || videoSmoke || scriptSmoke || memReport is not null || e.Args.Contains("--ui-smoke", StringComparer.OrdinalIgnoreCase))
        {
            SweepOldSmokeFolders();
            MediaFiles.Recycle = p => { if (System.IO.Directory.Exists(p)) System.IO.Directory.Delete(p, true); else System.IO.File.Delete(p); }; // smokes never fill the real Recycle Bin
            var data =System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"AgentOrchestrator-smoke-{Guid.NewGuid():N}");
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", data);
            new AppSettings { RolesMigrated = true }.Save(); // the smokes start in "dual" (a new install's settings would be Lead only)
            Strata.Runner = (_, _, _, _) => Task.FromResult((1, "")); // never the real Strata: the user may be using it
            (Strata.Leftovers, Strata.Kill) = (() => [], _ => { }); // nor its processes (Unload all ends any it finds)
            AgentOrchestrator.MainWindow.NoFeedSchedule = true; // no feed fetches from a smoke
            AgentOrchestrator.MainWindow.NoMediaSweep = true; // nor the startup sweep of the videos folder
            AgentOrchestrator.MainWindow.NoStrataWatch = true; // nor background Strata looks
            NoRealBasalt(); // nor the real Basalt
            var failed = false;
            DispatcherUnhandledException += (_, args) =>
            {
                Console.Error.WriteLine(args.Exception);
                failed = true;
                args.Handled = true;
            };
            var window = new MainWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000,
                ShowActivated = false, ShowInTaskbar = false,
            };
            window.Show();
            KeepBehind();
            if (webAppSmoke || remoteSmoke || ttsSmoke || runSmoke || multiReplySmoke || handoffSmoke || strataSmoke || basaltSmoke || videoSmoke || scriptSmoke) // a check that never ends fails the run instead of hanging it
                _ = Task.Delay(TimeSpan.FromMinutes(3)).ContinueWith(_ => { Console.Error.WriteLine((ttsSmoke ? "tts" : runSmoke ? "run" : multiReplySmoke ? "multi-reply" : handoffSmoke ? "handoff" : strataSmoke ? "strata" : basaltSmoke ? "basalt" : videoSmoke ? "video" : scriptSmoke ? "browser-script" : remoteSmoke ? "remote" : "webapp") + "-smoke: still running after 3 minutes"); DeleteSmokeData(data); Environment.Exit(1); });
            if (memReport is not null) // about 2 minutes of waits and checks
                _ = Task.Delay(TimeSpan.FromMinutes(3)).ContinueWith(_ => { Console.Error.WriteLine("mem-report: still running after 3 minutes"); DeleteSmokeData(data); Environment.Exit(1); });
            window.Dispatcher.InvokeAsync(async () =>
            {
                var ok = false;
                // An exception here would stay inside InvokeAsync's Task and hang the run, so report it.
                try { ok = memReport is not null ? await window.MemReport(memReport) : ttsSmoke ? await window.TtsSmoke() : runSmoke ? await window.RunSmoke() && await window.ProjectSmoke() && await window.CodeParkSmoke() && await window.DimSmoke() : multiReplySmoke ? await window.MultiReplySmoke() : handoffSmoke ? await window.HandoffSmoke() : strataSmoke ? await window.StrataSmoke() && await window.WebStrataSmoke() && await window.WebUnloadSmoke() : basaltSmoke ? await window.ServerStatsSmoke() && await window.BasaltSmoke() && await window.WebBasaltSmoke() : videoSmoke ? await window.VideoSmoke() : webAppSmoke ? await window.WebAppSmoke() : remoteSmoke ? await window.RemoteSmoke() : scriptSmoke ? await window.BrowserScriptSmoke() : await window.RunUiSmokeAsync(); }
                catch (Exception exception) { Console.Error.WriteLine(exception); }
                window.Close();
                DeleteSmokeData(data);
                Environment.Exit(ok && !failed ? 0 : 1); // the generated Main ignores Shutdown's exit code
            });
            return;
        }

        // --screenshots <folder>: the README's pictures (MainWindow.Screenshots.cs), off-screen and behind the user's windows.
        if (Array.FindIndex(e.Args, a => a.Equals("--screenshots", StringComparison.OrdinalIgnoreCase)) is var at and >= 0 && at + 1 < e.Args.Length)
        {
            Strata.Runner = (_, _, _, _) => Task.FromResult((1, "")); // never the real Strata: the pictures set the pill's states themselves
            (Strata.Leftovers, Strata.Kill) = (() => [], _ => { });
            AgentOrchestrator.MainWindow.NoStrataWatch = true;
            NoRealBasalt();
            AgentOrchestrator.MainWindow.NoFeedSchedule = true;
            AgentOrchestrator.MainWindow.NoMediaSweep = true;
            AgentOrchestrator.MainWindow.NoTailnet = true; // the pictures never reach this PC's tailnet
            var window = new MainWindow
            {
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, Width = 1920, Height = 1080, // a 1080p screen: the pictures render at 96 DPI, 1920x1080 px
                ShowActivated = false, ShowInTaskbar = false,
            };
            window.Show();
            KeepBehind();
            window.Dispatcher.InvokeAsync(async () =>
            {
                var ok = false;
                try { await window.RunScreenshotsAsync(e.Args[at + 1]); ok = true; }
                catch (Exception exception) { Console.Error.WriteLine(exception); }
                window.Close();
                Environment.Exit(ok ? 0 : 1);
            });
            return;
        }

        // --image-share-loopback <port> [ip]: the window off-screen and behind, with the image share server on 127.0.0.1:<port>, or
        // on <ip> (a Tailscale address) (a live test of MainWindow.Share.cs; the key is AO_SHARE_OWN_KEY). It runs until its process is stopped.
        if (Array.FindIndex(e.Args, a => a.Equals("--image-share-loopback", StringComparison.OrdinalIgnoreCase)) is var share and >= 0 && share + 1 < e.Args.Length &&
            int.TryParse(e.Args[share + 1], out var port))
        {
            AgentOrchestrator.MainWindow.NoMediaSweep = true;
            var window = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false,
                WindowState = WindowState.Normal }; // a saved maximized window can't be shown without activating
            window.Show();
            KeepBehind();
            window.StartImageShare(share + 2 < e.Args.Length ? System.Net.IPAddress.Parse(e.Args[share + 2]) : System.Net.IPAddress.Loopback, port);
            return;
        }

        // --webapp-dev <port>: DEV ONLY, a look at the phone app in a browser on this PC: http://127.0.0.1:<port>/ with the owner's
        // login added to loopback requests, against a fresh temp data folder of sample conversations (never the user's profile), the
        // window off-screen and behind, no tray, never `tailscale serve` nor a setting (MainWindow.WebApp.cs StartWebAppDev). Exit 1
        // when the port is taken; otherwise it runs until its process is stopped (the temp folder stays behind).
        if (Array.FindIndex(e.Args, a => a.Equals("--webapp-dev", StringComparison.OrdinalIgnoreCase)) is var dev and >= 0 && dev + 1 < e.Args.Length &&
            int.TryParse(e.Args[dev + 1], out var devPort))
        {
            if (Environment.GetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA") is not { Length: > 0 }) // a folder already named there: a live test with settings of its own
                Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"AgentOrchestrator-dev-{Guid.NewGuid():N}"));
            AgentOrchestrator.MainWindow.NoTailnet = true; // no pairing or sync with this PC's real tailnet
            AgentOrchestrator.MainWindow.NoMediaSweep = true;
            var window = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false,
                WindowState = WindowState.Normal };
            window.Show();
            KeepBehind();
            if (!window.StartWebAppDev(devPort))
                Environment.Exit(1);
            return;
        }

        // --image-chat-live <recipe id> <prompt> [main model file]: one real picture through the chat's paint path (a live test of
        // Image Gen's PaintForChatAsync; uses the GPU), the window off-screen. The result line goes to stderr; exit 0 when a
        // picture was saved and the image server was stopped after it.
        if (Array.FindIndex(e.Args, a => a.Equals("--image-chat-live", StringComparison.OrdinalIgnoreCase)) is var live and >= 0 && live + 2 < e.Args.Length)
        {
            AgentOrchestrator.MainWindow.NoMediaSweep = true;
            var window = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false,
                WindowState = WindowState.Normal };
            window.Show();
            KeepBehind();
            _ = window.Dispatcher.InvokeAsync(async () =>
                Shutdown(await window.ImageChatLiveAsync(e.Args[live + 1], e.Args[live + 2], live + 3 < e.Args.Length ? e.Args[live + 3] : "") ? 0 : 1));
            return;
        }

        // --storyboard-live <folder> <idea> [picture]: a real Storyboard write and paint (a live test of MainWindow.Storyboard.cs; uses
        // the GPU), the window off-screen. storyboard.png and report.txt go to <folder>; exit 0 when every still was painted.
        if (Array.FindIndex(e.Args, a => a.Equals("--storyboard-live", StringComparison.OrdinalIgnoreCase)) is var board and >= 0 && board + 2 < e.Args.Length)
        {
            AgentOrchestrator.MainWindow.NoMediaSweep = true;
            var window = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false,
                WindowState = WindowState.Normal };
            window.Show();
            KeepBehind();
            _ = window.Dispatcher.InvokeAsync(async () =>
                Shutdown(await window.StoryboardLiveAsync(e.Args[board + 1], e.Args[board + 2], board + 3 < e.Args.Length ? e.Args[board + 3] : "") ? 0 : 1));
            return;
        }

        // The normal start only (never a test mode above: their %APPDATA% may be a sandbox's copy): the data folder moves to its new name once
        AppRename.Migrate(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Environment.GetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA"));
        base.OnStartup(e);
        // A UI exception is logged and shown, and the app keeps running; one that ends the process is logged first.
        var showing = false;
        DispatcherUnhandledException += (_, args) =>
        {
            var path = LogCrash(args.Exception);
            args.Handled = true;
            // WPF's text layout re-entered (a window message arrived mid-layout); the next layout pass recovers. A dialog would
            // pump messages inside that layout and repeat the error dozens of times, so it is only logged. One dialog at a time.
            if (showing || args.Exception.Message.Contains("reenter Text formatting engine"))
                return;
            showing = true;
            try
            {
                MessageBox.Show($"Something went wrong: {args.Exception.Message}\n\nDetails were saved to {path}", "Y-LAI Lab",
                MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally { showing = false; }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogCrash(args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => { LogCrash(args.Exception); args.SetObserved(); };
        // already running from this location (in the tray or not): show that copy instead of starting a second one; a --tray start
        // (Start with Windows) just leaves. The running copy may take the foreground: this launch holds it, so it hands it over.
        if (EventWaitHandle.TryOpenExisting(AgentOrchestrator.MainWindow.ShowEvent, out var running))
        {
            using (running)
                if (!e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase))
                {
                    AllowSetForegroundWindow(-1); // ASFW_ANY
                    running.Set();
                }
            Environment.Exit(0);
        }
        var main = new MainWindow { LaunchStartsWebApp = true };
        // --update-failed <file>: the updater's pull failed (MainWindow.Update.cs): start visible and show why
        if (Array.FindIndex(e.Args, a => a.Equals("--update-failed", StringComparison.OrdinalIgnoreCase)) is var updateFailed and >= 0 && updateFailed + 1 < e.Args.Length)
            main.UpdateFailedFile = e.Args[updateFailed + 1];
        main.StartWebAppAtLaunch();
        main.InitTray(hidden: main.UpdateFailedFile is null && e.Args.Contains("--tray", StringComparer.OrdinalIgnoreCase)); // --tray: Start with Windows
        main.InitUpdates();
        try { main.MigrateRunValue(); } catch (Exception x) when (x is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException) { }
        MainWindow = main;
        main.Show();
    }

    // The smoke's data folder: a process may still hold a file for a moment after the window closes, so retry (about 5 s);
    // never let cleanup hang or fail the run.
    internal static void DeleteSmokeData(string data)
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try { System.IO.Directory.Delete(data, recursive: true); return; }
            catch (System.IO.DirectoryNotFoundException) { return; }
            catch (Exception) { Thread.Sleep(250); }
        }
    }

    // Every smoke and the screenshots: never the real Basalt (the user may be using it), its processes or background looks.
    private static void NoRealBasalt()
    {
        Basalt.Spawn = (_, _, _) => Task.FromResult(-1);
        Basalt.Probe = _ => Task.FromResult((0, ""));
        Basalt.Metrics = _ => Task.FromResult((0, ""));
        (Basalt.Leftovers, Basalt.Kill) = (() => [], _ => { });
        AgentOrchestrator.MainWindow.NoBasaltWatch = true;
    }

    // Earlier runs that were killed left their folders behind: remove this app's own smoke folders older than a day (best effort).
    private static void SweepOldSmokeFolders()
    {
        try
        {
            foreach (var folder in System.IO.Directory.EnumerateDirectories(System.IO.Path.GetTempPath(), "AgentOrchestrator-smoke-*"))
                try { if (DateTime.UtcNow - System.IO.Directory.GetLastWriteTimeUtc(folder) > TimeSpan.FromDays(1)) System.IO.Directory.Delete(folder, recursive: true); } catch (Exception) { }
        }
        catch (Exception) { }
    }

    // --ui-smoke runs behind the user's windows: every 100 ms each of this app's windows goes to the bottom of the z-order
    // (not activated), and the foreground goes back to the window the user had when a check (maximize, a dialog) took it.
    private static void KeepBehind()
    {
        var user = GetForegroundWindow();
        var pid = (uint)Environment.ProcessId;
        // Popups (menus, tooltips, pickers) are their own windows, which WPF keeps on a monitor: they go off-screen too,
        // menus and tooltips as they open, any other popup on the next tick.
        const uint NoSize = 0x0001, NoZOrder = 0x0004, NoActivate = 0x0010;
        static void OffScreen(IntPtr hwnd) => SetWindowPos(hwnd, IntPtr.Zero, -20000, -20000, 0, 0, NoSize | NoZOrder | NoActivate);
        RoutedEventHandler opened = (sender, _) =>
        {
            if (PresentationSource.FromVisual((System.Windows.Media.Visual)sender) is System.Windows.Interop.HwndSource source)
                OffScreen(source.Handle);
        };
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ContextMenu), System.Windows.Controls.ContextMenu.OpenedEvent, opened);
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.ToolTip), System.Windows.Controls.ToolTip.OpenedEvent, opened);
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            var windows = Current.Windows.Cast<Window>().Select(w => new System.Windows.Interop.WindowInteropHelper(w).Handle).ToHashSet();
            EnumThreadWindows(GetCurrentThreadId(), (hwnd, _) =>
            {
                if (!windows.Contains(hwnd) && IsWindowVisible(hwnd) && GetWindowRect(hwnd, out var rect) && rect.Left > -10000)
                    OffScreen(hwnd);
                return true;
            }, IntPtr.Zero);
            foreach (Window w in Current.Windows)
                if (new System.Windows.Interop.WindowInteropHelper(w).Handle is var hwnd && hwnd != IntPtr.Zero)
                    SetWindowPos(hwnd, new IntPtr(1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // HWND_BOTTOM; NOSIZE, NOMOVE, NOACTIVATE
            var front = GetForegroundWindow();
            if (user != IntPtr.Zero && front != user && GetWindowThreadProcessId(front, out var owner) != 0 && owner == pid)
                SetForegroundWindow(user);
        };
        timer.Start();
    }

    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr param);
    private struct Rect { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumWindowsProc callback, IntPtr param);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    // Appends to crash.log in the data folder; returns its path. Never throws: it runs while the app is failing.
    internal static string LogCrash(Exception? exception)
    {
        var path = System.IO.Path.Combine(AppSettings.DataRoot, "crash.log");
        try
        {
            System.IO.Directory.CreateDirectory(AppSettings.DataRoot);
            System.IO.File.AppendAllText(path, $"==== {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}\n{exception}\n\n");
        }
        catch (Exception) { }
        return path;
    }
}
