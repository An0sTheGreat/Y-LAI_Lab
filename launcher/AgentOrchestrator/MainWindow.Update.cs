using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AgentOrchestrator;

// The in-app updater (Updater.cs has the logic): the published app (dist\ in a git checkout) looks for newer publishes on
// origin/master 30 s after start and every 4 hours; when there are some, the accent icon left of the call button opens their
// notes, and Update closes the app (OnClosing asks first when a task or reply is running) and a hidden helper pulls and restarts.
public partial class MainWindow
{
    internal string? UpdateFailedFile; // --update-failed <file>: the helper's pull failed; shown once the window is up
    private List<UpdateVersion> _updates = [];
    private string? _updateRepo; // the checkout the updater pulls, once found
    private string? _updatePending; // Update was clicked: the helper starts when the close is certain (Relaunch)
    private DispatcherTimer? _updateTimer;

    internal void InitUpdates()
    {
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = TimeSpan.FromHours(4);
            var newer = await Task.Run(CheckForUpdateAsync);
            if (newer is not null)
                _updates = newer;
            UpdateButton.Visibility = _updates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        };
        _updateTimer.Start();
        if (UpdateFailedFile is { } file)
            Dispatcher.BeginInvoke(() => ShowUpdateFailed(file), DispatcherPriority.ApplicationIdle);
    }

    // The publishes newer than this exe; null when this isn't the published app in a checkout, git fails, or the exe has no stamp.
    private async Task<List<UpdateVersion>?> CheckForUpdateAsync()
    {
        if (Path.GetDirectoryName(Environment.ProcessPath) is not { } dist || !Path.GetFileName(dist).Equals("dist", StringComparison.OrdinalIgnoreCase) ||
            Path.GetDirectoryName(dist) is not { } repo)
            return null;
        var top = await Updater.Git(repo, "rev-parse --show-toplevel");
        if (top.Code != 0 || !Path.GetFullPath(top.Output.Trim()).TrimEnd('\\').Equals(repo.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return null;
        if (Updater.Stamp(Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "") is not { } stamp)
            return null;
        if ((await Updater.Git(repo, "fetch --quiet origin master", 120000)).Code != 0)
            return null;
        var log = await Updater.Git(repo, $"log {stamp}..origin/master --format=%H%x1f%s%x1f%cs");
        if (log.Code != 0)
            return null; // the stamp isn't in this checkout (an unpushed build)
        _updateRepo = repo;
        return Updater.NewerVersions(log.Output, stamp);
    }

    private async void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_updateRepo is not { } repo || _updates.Count == 0)
            return;
        var changelog = await Updater.Git(repo, "show origin/master:CHANGELOG.md");
        var sections = Updater.Sections(changelog.Code == 0 ? changelog.Output : "", _updates);
        var list = new StackPanel();
        foreach (var (version, notes) in sections)
        {
            list.Children.Add(new TextBlock { Text = $"{version.BuiltFrom[..Math.Min(7, version.BuiltFrom.Length)]} · {version.Date}", FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, list.Children.Count == 0 ? 0 : 12, 0, 4) });
            list.Children.Add(new TextBlock { Text = notes, TextWrapping = TextWrapping.Wrap });
        }
        _choiceBody = new ScrollViewer { Content = list, MaxHeight = 420, MinWidth = 460, MaxWidth = 560, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var summary = string.Join("\n\n", sections.Select(s => $"{s.Version.BuiltFrom[..Math.Min(7, s.Version.BuiltFrom.Length)]} · {s.Version.Date}\n{s.Notes}"));
        if (Choose("Update available", summary, ("Update", "update")) != "update")
            return;
        _updatePending = repo;
        Quit(); // OnClosing asks when a task or reply is running; the helper starts only once the close is certain
    }

    // From Relaunch (the end of OnClosing): the close is certain, so start the helper that waits for this process, pulls and restarts.
    private void StartPendingUpdate()
    {
        if (_updatePending is not { } repo)
            return;
        _updatePending = null;
        var failFile = Path.Combine(Path.GetTempPath(), "AgentOrchestrator-update-failed.txt");
        if (!Updater.StartHelper(Updater.HelperScript(Environment.ProcessId, repo, Environment.ProcessPath!, failFile), out var error))
            App.LogCrash(new InvalidOperationException($"Couldn't start the update: {error}"));
    }

    private void ShowUpdateFailed(string file)
    {
        string text;
        try { text = File.ReadAllText(file).Trim(); File.Delete(file); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return; }
        DialogShell? dialog = null;
        var ok = new Button { Content = "OK", Style = (Style)FindResource("PrimaryButton"), Padding = new Thickness(14, 5, 14, 5), IsDefault = true, IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        ok.Click += (_, _) => dialog!.Close();
        var panel = new StackPanel { MaxWidth = 560 };
        panel.Children.Add(new TextBlock { Text = "The app restarted on the version it had. Git said:", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        panel.Children.Add(new TextBox { Text = text, IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), TextWrapping = TextWrapping.Wrap,
            MaxLines = 12, MinWidth = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(ok);
        dialog = new DialogShell(this, "Update didn't finish", panel);
        dialog.ShowDialog();
    }

    // --updater-check: the helper script end to end against throwaway local repos (no network, nothing of the user's): a pull
    // that works restarts with --tray, one blocked by local changes restarts with --update-failed and the git output.
    internal static int UpdaterCheck()
    {
        var root = Path.Combine(Path.GetTempPath(), $"AgentOrchestrator-updater-{Guid.NewGuid():N}");
        try { return Task.Run(() => UpdaterCheckAsync(root)).GetAwaiter().GetResult(); }
        finally
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                    File.SetAttributes(f, FileAttributes.Normal); // git's read-only objects
                Directory.Delete(root, recursive: true);
            }
            catch (Exception) { }
        }
    }

    private static async Task<int> UpdaterCheckAsync(string root)
    {
        int Fail(string step, string detail = "")
        {
            Console.Error.WriteLine($"updater-check: {step} failed {detail}".TrimEnd());
            return 1;
        }
        const string Id = "-c user.name=updater-check -c user.email=updater-check@localhost";
        Directory.CreateDirectory(root);
        string origin = Path.Combine(root, "origin"), work = Path.Combine(root, "work"), behind = Path.Combine(root, "behind");
        string ran = Path.Combine(root, "ran.txt"), failFile = Path.Combine(root, "fail.txt"), fake = Path.Combine(root, "fake.cmd");
        foreach (var (repo, args) in new[]
                 {
                     (root, "-c init.defaultBranch=master init --bare origin"), (root, "clone origin work"),
                 })
            if ((await Updater.Git(repo, args)).Code is not 0 and var code)
                return Fail(args, code.ToString());
        async Task<bool> Commit(string text)
        {
            File.WriteAllText(Path.Combine(work, "a.txt"), text);
            return (await Updater.Git(work, "add a.txt")).Code == 0 && (await Updater.Git(work, $"{Id} commit -q -m \"{text}\"")).Code == 0 &&
                   (await Updater.Git(work, "push -q origin HEAD:master")).Code == 0;
        }
        if (!await Commit("one") || (await Updater.Git(root, "clone -q origin behind")).Code != 0 || !await Commit("two"))
            return Fail("setup");
        File.WriteAllText(fake, "@echo %* > \"%~dp0ran.txt\"\r\n");
        int ExitedPid()
        {
            using var done = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { UseShellExecute = false, CreateNoWindow = true })!;
            done.WaitForExit();
            return done.Id;
        }
        async Task<string?> RunHelper()
        {
            File.Delete(ran);
            if (!Updater.StartHelper(Updater.HelperScript(ExitedPid(), behind, fake, failFile), out var error))
                return null;
            for (var i = 0; i < 120 && !File.Exists(ran); i++)
                await Task.Delay(500);
            await Task.Delay(300);
            try { return File.ReadAllText(ran); } catch (IOException) { return null; }
        }
        // 1: behind is one commit back; the helper pulls it and restarts with --tray
        if (await RunHelper() is not { } first || !first.Contains("--tray"))
            return Fail("restart after a pull");
        if (File.ReadAllText(Path.Combine(behind, "a.txt")).Trim() != "two")
            return Fail("pull");
        // 2: an uncommitted change to the file the next commit changes blocks the pull: --update-failed with git's words
        File.WriteAllText(Path.Combine(behind, "a.txt"), "local edit");
        if (!await Commit("three"))
            return Fail("setup 2");
        if (await RunHelper() is not { } second || !second.Contains("--update-failed") || !second.Contains(failFile))
            return Fail("restart after a failed pull");
        if (!File.Exists(failFile) || File.ReadAllText(failFile).Trim().Length == 0)
            return Fail("failure text");
        // 3: an app that never exits: no pull, no second copy, the reason in the failure file
        File.Delete(failFile);
        File.Delete(ran);
        File.WriteAllText(Path.Combine(behind, "a.txt"), "two"); // the local edit is gone, so only the wait can stop the pull
        using (var stuck = Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!)
        {
            if (!Updater.StartHelper(Updater.HelperScript(stuck.Id, behind, fake, failFile, waitSeconds: 2), out _))
                return Fail("start helper 3");
            for (var i = 0; i < 40 && !File.Exists(failFile); i++)
                await Task.Delay(500);
            await Task.Delay(1500);
            try { stuck.Kill(); } catch (Exception) { }
        }
        if (!File.Exists(failFile) || !File.ReadAllText(failFile).Contains("didn't close") || File.Exists(ran))
            return Fail("app that didn't close");
        if (File.ReadAllText(Path.Combine(behind, "a.txt")).Trim() != "two" || (await Updater.Git(behind, "log -1 --format=%s")).Output.Trim() != "two")
            return Fail("no pull while the app runs");
        Console.Error.WriteLine("updater-check: ok");
        return 0;
    }
}
