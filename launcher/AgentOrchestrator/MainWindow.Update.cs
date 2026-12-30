using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AgentOrchestrator;

// Updates (docs/superpowers/specs/2026-12-07-updates-center-and-strata-popover-design.md, Part 1): at start and every 6 hours
// ComponentUpdates checks the app (the published app, dist\ in a git checkout, against origin/master), Strata, Basalt, llama.cpp and
// Pi; when any has something newer, the accent icon left of the call button shows their count and opens their notes and Update
// buttons (ComponentUpdater; the PC only). The app's Update closes it (OnClosing asks first when a task or reply is running) and a hidden helper pulls and restarts (Updater.cs).
public partial class MainWindow
{
    internal string? UpdateFailedFile; // --update-failed <file>: the helper's pull failed; shown once the window is up
    private List<ComponentUpdate> _componentUpdates = []; // the last check's: each component with something newer (a failed check keeps its entry)
    private string? _updateRepo; // the checkout the updater pulls, once found
    private sealed record PendingUpdate(string Repo, string PublishSha, string Hash);
    private PendingUpdate? _updatePending; // the new exe is downloaded and checked: the helper starts when the close is certain (Relaunch)
    private static readonly HttpClient UpdateHttp = NewUpdateHttp();
    private static HttpClient NewUpdateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Y-LAI-Lab-updater"); // GitHub may reject requests without one
        return http;
    }
    private DispatcherTimer? _updateTimer;

    internal void InitUpdates()
    {
        async Task Check()
        {
            var paths = ComponentPaths.For(_settings, AppUpdateAsync);
            ShowUpdates(await Task.Run(() => ComponentUpdates.CheckAsync(ComponentUpdates.HttpGet, paths, _componentUpdates)));
        }
        _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        _updateTimer.Tick += async (_, _) => await Check();
        _updateTimer.Start();
        try // a download left by a close that didn't happen or an update that failed
        {
            if (Path.GetDirectoryName(Environment.ProcessPath) is { } dist && Path.GetFileName(dist).Equals("dist", StringComparison.OrdinalIgnoreCase))
                File.Delete(Path.Combine(dist, "Y-LAI Lab.exe.new"));
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
        Dispatcher.BeginInvoke(async () => await Check(), DispatcherPriority.ApplicationIdle); // at startup, once the window is up
        if (UpdateFailedFile is { } file)
            Dispatcher.BeginInvoke(() => ShowUpdateFailed(file), DispatcherPriority.ApplicationIdle);
    }

    // The publishes newer than this exe; null when this isn't the published app in a checkout, git fails, or the exe has no stamp.
    private bool _updateFetchFailed; // the last check's git fetch failed (the Update press says so instead of "nothing newer")
    private async Task<List<UpdateVersion>?> CheckForUpdateAsync()
    {
        _updateFetchFailed = false;
        if (Path.GetDirectoryName(Environment.ProcessPath) is not { } dist || !Path.GetFileName(dist).Equals("dist", StringComparison.OrdinalIgnoreCase) ||
            Path.GetDirectoryName(dist) is not { } repo)
            return null;
        var top = await Updater.Git(repo, "rev-parse --show-toplevel");
        if (top.Code != 0 || !Path.GetFullPath(top.Output.Trim()).TrimEnd('\\').Equals(repo.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return null;
        if (Updater.Stamp(Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "") is not { } stamp)
            return null;
        if ((await Updater.Git(repo, "fetch --quiet origin master", 120000)).Code != 0)
        {
            _updateFetchFailed = true;
            return null;
        }
        var log = await Updater.Git(repo, $"log {stamp}..origin/master --format=%H%x1f%s%x1f%cs");
        if (log.Code != 0)
            return null; // the stamp isn't in this checkout (an unpushed build)
        _updateRepo = repo;
        return Updater.NewerVersions(log.Output, stamp);
    }

    // ComponentPaths.App: the running version, the newer publishes and origin/master's CHANGELOG.md; null when it can't tell.
    private async Task<(string Installed, List<UpdateVersion> Newer, string Changelog)?> AppUpdateAsync()
    {
        if (await CheckForUpdateAsync() is not { } newer)
            return null;
        var changelog = newer.Count > 0 && _updateRepo is { } repo ? await Updater.Git(repo, "show origin/master:CHANGELOG.md") : (Code: 1, Output: "");
        return (LauncherLogic.VersionText().Replace("Version ", ""), newer, changelog.Code == 0 ? changelog.Output : "");
    }

    // The icon: shown with the count when anything is newer; its tooltip names them.
    private void ShowUpdates(List<ComponentUpdate> found)
    {
        _componentUpdates = found;
        UpdateButton.Visibility = found.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateCount.Text = found.Count.ToString();
        var names = "Updates: " + string.Join(", ", found.Select(u => u.Name));
        UpdateButton.ToolTip = names;
        System.Windows.Automation.AutomationProperties.SetName(UpdateButton, names);
    }

    // One section per component: installed → latest, its Update button (Basalt: its building guide) and every release's notes in
    // between, newest first, each collapsible (the newest open); llama.cpp's one-line build notes as plain lines. Its own dialog, not
    // Choose: Choose mirrors to the phone, and the phone's list is read-only.
    private void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_componentUpdates.Count == 0)
            return;
        DialogShell? dialog = null;
        using var closed = new CancellationTokenSource(); // closing the dialog is "never mind": it cancels the download
        var list = new StackPanel();
        foreach (var update in _componentUpdates)
            list.Children.Add(UpdateSection(update, async () =>
            {
                var (reason, pending) = await DownloadAppUpdateAsync(closed.Token);
                if (closed.IsCancellationRequested)
                    return null; // the dialog is gone: nothing to show, nothing to start
                if (pending is not null)
                {
                    _updatePending = pending;
                    dialog!.Close();
                    Dispatcher.BeginInvoke(Quit); // after the dialog has gone; OnClosing asks when a task or reply is running, and the helper starts only once the close is certain
                }
                return reason;
            }, () =>
            {
                if (list.Children.Count == 0)
                    dialog!.Close();
            }));
        var close = new Button { Content = "Close", Style = (Style)FindResource("GhostButton"), Padding = new Thickness(14, 5, 14, 5), IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        close.Click += (_, _) => dialog!.Close();
        var panel = new StackPanel();
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 520, MinWidth = 480, MaxWidth = 600, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(close);
        dialog = new DialogShell(this, "Updates", panel) { ShowActivated = !_dialogsQuiet };
        dialog.Closed += (_, _) => closed.Cancel();
        var outer = _remotePrompt;
        _remotePrompt = null; // as Choose's PC-only popups: an open phone prompt stays hidden while this is on top
        try { dialog.ShowDialog(); }
        finally { _remotePrompt = outer; }
    }

    // The app's Update press: downloads the newest publish's exe to dist\Y-LAI Lab.exe.new and checks it. The pending update when it is
    // ready (the caller sets it and closes); otherwise the reason it isn't, also logged.
    private async Task<(string? Reason, PendingUpdate? Pending)> DownloadAppUpdateAsync(CancellationToken token)
    {
        async Task<(string? Reason, PendingUpdate? Pending)> Run()
        {
            if (await CheckForUpdateAsync() is not { Count: > 0 } newer || _updateRepo is not { } repo)
                return (_updateFetchFailed ? "Couldn't reach GitHub to check for the update." : "Nothing newer to install.", null);
            var origin = await Updater.Git(repo, "remote get-url origin");
            if (origin.Code != 0 || Updater.ReleaseRepo(origin.Output.Trim()) is not { } github)
                return ("This copy isn't from GitHub, so updates can't be downloaded.", null);
            var sha7 = newer[0].BuiltFrom[..Math.Min(7, newer[0].BuiltFrom.Length)];
            var (hash, error) = await Updater.DownloadExeAsync(UpdateHttp, Updater.AssetUrl(github, sha7), Path.Combine(repo, "dist", "Y-LAI Lab.exe.new"), sha7, token);
            if (hash is null)
                return (error ?? "The download failed.", null);
            return (null, new PendingUpdate(repo, newer[0].PublishSha, hash));
        }
        var result = await Run();
        if (result.Reason is not null)
            Log("App update: " + (token.IsCancellationRequested ? "cancelled" : result.Reason));
        return result;
    }

    // The window's Update presses (ComponentUpdater: asks before stopping a running Strata or llama-server, one at a time).
    private ComponentUpdater? _componentUpdater;
    private ComponentUpdater UpdatePresses => _componentUpdater ??= new ComponentUpdater(ComponentPaths.For(_settings, null),
        id => id == "llama" ? LlamaRefusal() : null,
        async id => id switch
        {
            // a Strata started here, or elsewhere (dist/Strata.bat, Strata's app, the command line): its status says so
            "strata" => _settings.ShareHost.Length == 0 && (_strataState != "off" || await StrataStatusAsync() is { Down: false }),
            "llama" => LauncherLogic.RecordedLlamaServer(_llamaStateFile) is { } server && Disposed(server),
            _ => false,
        },
        update =>
        {
            var server = update.Id == "llama" ? "llama-server" : update.Name;
            return SidebarAsk($"Stop {server}?", $"{server} is running. Stop it to update {update.Name}?", "Stop and update") is not null;
        },
        async id =>
        {
            if (id == "strata")
                return await StrataStopHereAsync();
            if (id == "llama")
                StopLocalServer();
            return null;
        },
        (id, version) => id == "pi" ? PiInstallAsync(version) : LlamaDownloadAsync(),
        url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }));

    private static bool Disposed(IDisposable item)
    {
        item.Dispose();
        return true;
    }

    // updateApp: the app's Update (downloads; returns why it couldn't, or null when the window is closing for the updater); cleared: after this section left the list (it updated).
    private StackPanel UpdateSection(ComponentUpdate update, Func<Task<string?>> updateApp, Action cleared)
    {
        var muted = (Brush)FindResource("Muted");
        var section = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
        var head = new DockPanel { LastChildFill = true };
        TextBlock? failure = null; // the app's last download failure, under the header
        var caption = update.Action == "steps" ? "Open the rebuild steps" : "Update";
        if (update.Id != "app" || _updateRepo is not null)
        {
            var button = new Button { Content = caption, Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            button.SetResourceReference(StyleProperty, update.Action == "steps" ? "GhostButton" : "PrimaryButton");
            DockPanel.SetDock(button, Dock.Right);
            button.Click += async (_, _) =>
            {
                if (update.Id == "app")
                {
                    (button.IsEnabled, button.Content) = (false, "Downloading…");
                    var reason = await updateApp();
                    if (reason is null)
                        return; // the dialog is closing; the button stays disabled
                    (button.IsEnabled, button.Content) = (true, caption);
                    if (failure is not null)
                        section.Children.Remove(failure);
                    failure = new TextBlock { Text = reason, Foreground = muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
                    section.Children.Insert(1, failure); // under the header
                    return;
                }
                if (update.Action == "update" && UpdatePresses.Busy)
                    return; // one at a time
                (button.IsEnabled, button.Content) = (false, update.Action == "update" ? "Updating…" : caption);
                var done = false;
                try { done = await UpdatePresses.RunAsync(update); }
                catch (InvalidOperationException x)
                {
                    Log($"{update.Name} update failed: {x.Message}");
                    Toast($"{update.Name} not updated: {x.Message}", "#FF667A");
                }
                (button.IsEnabled, button.Content) = (true, caption);
                if (!done)
                    return;
                if (update.Id != "pi" && update.Id != "llama") // they toast their own
                    Toast($"{update.Name} updated");
                ((Panel)section.Parent).Children.Remove(section);
                ShowUpdates(ComponentUpdates.Without(_componentUpdates, update.Id));
                cleared();
            };
            head.Children.Add(button);
        }
        head.Children.Add(new TextBlock { Text = update.Name, FontWeight = FontWeights.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(new TextBlock { Text = $"{update.Installed} → {update.Latest}", Foreground = muted, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        section.Children.Add(head);
        var aside = update.Id switch
        {
            "basalt" => "Basalt is built from source, so the app doesn't update it: rebuild it with the steps in its building guide.",
            "pi" => $"The app was tested with Pi {LauncherLogic.PiVersion}.",
            "strata" => "Strata is stopped first; the app asks if it is running.",
            "llama" => "llama-server is stopped first; the app asks if it is running.",
            _ => null,
        };
        if (aside is not null)
            section.Children.Add(new TextBlock { Text = aside, Foreground = muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        foreach (var note in update.Notes)
        {
            var title = $"{note.Version} · {note.Date}".TrimEnd(' ', '·');
            if (update.Id == "llama")
            {
                section.Children.Add(new TextBlock { Text = $"{title}  {note.Body}", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
                continue;
            }
            var body = new StackPanel { Margin = new Thickness(0, 4, 0, 4) };
            if (note.Body.Length == 0) // npm carries no notes (Pi)
            {
                var none = new TextBlock { Foreground = muted, TextWrapping = TextWrapping.Wrap };
                none.Inlines.Add("No release notes published. ");
                if (ComponentUpdates.NotesPage(update.Id) is { } page)
                {
                    var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("Open the package page")) { NavigateUri = new Uri(page) };
                    link.RequestNavigate += (_, _) => Process.Start(new ProcessStartInfo(page) { UseShellExecute = true });
                    none.Inlines.Add(link);
                }
                body.Children.Add(none);
            }
            else if (update.Id != "app") // an engine's GitHub release notes: Markdown with inline HTML, rendered (badges and logos dropped)
                body.Children.Add(NotesView(ComponentUpdates.NotesMarkdown(note.Body)));
            else
                foreach (var (label, text) in Updater.Parts(note.Body))
                {
                    if (label.Length > 0)
                        body.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, body.Children.Count == 0 ? 0 : 8, 0, 2) });
                    body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
                }
            var header = new TextBlock { Text = title };
            header.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary"); // the header's ToggleButton otherwise takes the system's black
            var expander = new Expander { Header = header, Content = body, IsExpanded = note == update.Notes[0], Margin = new Thickness(0, 6, 0, 0) };
            expander.SetResourceReference(StyleProperty, "BlockExpander");
            expander.Foreground = (Brush)FindResource("TextPrimary"); // the notes in the theme's text colour (an Expander's own default is the system's black)
            section.Children.Add(expander);
        }
        return section;
    }

    // Release notes as the chat renders Markdown; the wheel scrolls the dialog, not the notes.
    private RichTextBox NotesView(string markdown)
    {
        var view = new RichTextBox
        {
            IsReadOnly = true, IsDocumentEnabled = true, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
            FontFamily = FontFamily, Document = Markdown.ToDocument(markdown, 13),
        };
        Markdown.NoTopMargin(view.Document.Blocks.FirstBlock);
        view.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.SelectionBrushProperty, "AccentLight");
        view.PreviewMouseWheel += (_, e) =>
        {
            e.Handled = true;
            (System.Windows.Media.VisualTreeHelper.GetParent(view) as UIElement)?.RaiseEvent(
                new System.Windows.Input.MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
        };
        return view;
    }

    // GET /api/updates: the last check's list for the phone, read-only (its Update buttons stay on the PC).
    private (int, object) WebUpdates() => (200, new
    {
        items = _componentUpdates.Select(u => new
        {
            id = u.Id, name = u.Name, installed = u.Installed, latest = u.Latest, page = ComponentUpdates.NotesPage(u.Id),
            notes = u.Notes.Select(n => new { version = n.Version, date = n.Date, body = n.Body }),
        }),
    });

    // --webapp-smoke: GET /api/updates answers with the faked check's list, notes newest first.
    internal async Task<string?> WebUpdatesSmoke()
    {
        var kept = _componentUpdates;
        try
        {
            _componentUpdates = [new("pi", "Pi", "1.4.0", "1.6.0", [new("1.6.0", "2026-12-01", ""), new("1.5.0", "2026-11-20", "")], "update")];
            var (status, body) = await WebApi("GET", "/api/updates", new Dictionary<string, string>(), [], "", null);
            var json = System.Text.Json.JsonSerializer.Serialize(body);
            return status == 200 && json == """{"items":[{"id":"pi","name":"Pi","installed":"1.4.0","latest":"1.6.0","page":"https://github.com/earendil-works/pi/releases","notes":[{"version":"1.6.0","date":"2026-12-01","body":""},{"version":"1.5.0","date":"2026-11-20","body":""}]}]}"""
                ? null : $"GET /api/updates: {status} {json}";
        }
        finally { _componentUpdates = kept; }
    }

    // From Relaunch (the end of OnClosing): the close is certain, so start the helper that waits for this process, pulls and restarts.
    private void StartPendingUpdate()
    {
        if (_updatePending is not { } p)
            return;
        _updatePending = null;
        var failFile = Path.Combine(Path.GetTempPath(), "AgentOrchestrator-update-failed.txt");
        if (!Updater.StartHelper(Updater.HelperScript(Environment.ProcessId, p.Repo, Path.Combine(p.Repo, "dist", "Y-LAI Lab.exe"), failFile, p.PublishSha, p.Hash), out var error))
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
        panel.Children.Add(new TextBlock { Text = "The app restarted on the version it had:", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        panel.Children.Add(new TextBox { Text = text, IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas"), TextWrapping = TextWrapping.Wrap,
            MaxLines = 12, MinWidth = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        panel.Children.Add(ok);
        dialog = new DialogShell(this, "Update didn't finish", panel);
        dialog.ShowDialog();
    }

    // --updater-check: the helper script end to end against throwaway local repos (no network, nothing of the user's): a verified
    // download is swapped in once the checkout is at its publish commit and restarts with its window open (no --tray); a changed download or a merge
    // blocked by local changes restarts the old exe with --update-failed and the reason.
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
        async Task<string?> Commit(string text)
        {
            File.WriteAllText(Path.Combine(work, "a.txt"), text);
            var ok = (await Updater.Git(work, "add a.txt")).Code == 0 && (await Updater.Git(work, $"{Id} commit -q -m \"{text}\"")).Code == 0 &&
                     (await Updater.Git(work, "push -q origin HEAD:master")).Code == 0;
            return ok ? (await Updater.Git(work, "rev-parse HEAD")).Output.Trim() : null;
        }
        if (await Commit("one") is not { } one || (await Updater.Git(root, "clone -q origin behind")).Code != 0 ||
            await Commit("two") is not { } two || await Commit("three") is not { } three)
            return Fail("setup");
        string fakeNew = fake + ".new", aTxt = Path.Combine(behind, "a.txt");
        string A() => File.ReadAllText(aTxt).Trim();
        // Each case starts from the old fake (a successful case replaces it) and a fresh download that records NEW when run.
        string Arm()
        {
            File.WriteAllText(fake, "@echo %* > \"%~dp0ran.txt\"\r\n");
            File.WriteAllText(fakeNew, "@echo NEW %* > \"%~dp0ran.txt\"\r\n");
            File.Delete(ran);
            File.Delete(failFile);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(fakeNew)));
        }
        int ExitedPid()
        {
            using var done = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit") { UseShellExecute = false, CreateNoWindow = true })!;
            done.WaitForExit();
            return done.Id;
        }
        async Task<string?> RunHelper(string publishSha, string? wrongHash = null, bool holdNew = false)
        {
            var hash = Arm();
            // held open the way antivirus does: readable (the hash check passes) but it can't be moved or deleted
            using var held = holdNew ? new FileStream(fakeNew, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
            if (!Updater.StartHelper(Updater.HelperScript(ExitedPid(), behind, fake, failFile, publishSha, wrongHash ?? hash), out var error))
                return null;
            for (var i = 0; i < 120 && !File.Exists(ran); i++)
                await Task.Delay(500);
            await Task.Delay(300);
            try { return File.ReadAllText(ran); } catch (IOException) { return null; }
        }
        // 1: behind is at one, origin at three; the publish is two: the checkout moves to two (not the tip), the new exe opens its window (no --tray)
        if (await RunHelper(two) is not { } first || !first.Contains("NEW") || first.Contains("--tray"))
            return Fail("restart after an update");
        if (A() != "two" || File.Exists(fakeNew) || File.Exists(fake + ".old"))
            return Fail("move to the publish", A());
        // 2: a checkout already containing the publish (one) counts as success
        if (await RunHelper(one) is not { } second || !second.Contains("NEW") || second.Contains("--tray") || A() != "two")
            return Fail("publish already contained");
        // 2b: the download can't be moved in (held open): the old exe is still there and restarts with --update-failed
        if (await RunHelper(two, holdNew: true) is not { } swapFailed || swapFailed.Contains("NEW") || !swapFailed.Contains("--update-failed"))
            return Fail("restart after a failed swap");
        if (!File.Exists(fake) || File.ReadAllText(fake).Contains("NEW") || File.Exists(fake + ".old") ||
            !File.Exists(failFile) || !File.ReadAllText(failFile).Contains("couldn't replace the app"))
            return Fail("old exe kept after a failed swap");
        // 3: a download whose hash doesn't match: no git, the old exe restarts with --update-failed
        if (await RunHelper(three, "00") is not { } third || third.Contains("NEW") || !third.Contains("--update-failed") || !third.Contains(failFile))
            return Fail("restart after a changed download");
        if (!File.Exists(failFile) || !File.ReadAllText(failFile).Contains("missing or changed") || A() != "two" || File.Exists(fakeNew))
            return Fail("changed download");
        // 4: an uncommitted change to the file the publish changes blocks the merge: --update-failed with git's words, old exe kept
        File.WriteAllText(aTxt, "local edit");
        if (await RunHelper(three) is not { } fourth || fourth.Contains("NEW") || !fourth.Contains("--update-failed") || !fourth.Contains(failFile))
            return Fail("restart after a failed merge");
        if (!File.Exists(failFile) || !File.ReadAllText(failFile).Contains("a.txt") || File.Exists(fakeNew))
            return Fail("failure text");
        // 5: an app that never exits: no merge, no second copy, the download deleted, the reason in the failure file
        File.WriteAllText(aTxt, "two"); // the local edit is gone, so only the wait can stop the merge
        var stuckHash = Arm();
        using (var stuck = Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!)
        {
            if (!Updater.StartHelper(Updater.HelperScript(stuck.Id, behind, fake, failFile, three, stuckHash, waitSeconds: 2), out _))
                return Fail("start helper 5");
            for (var i = 0; i < 40 && !File.Exists(failFile); i++)
                await Task.Delay(500);
            await Task.Delay(1500);
            try { stuck.Kill(); } catch (Exception) { }
        }
        if (!File.Exists(failFile) || !File.ReadAllText(failFile).Contains("didn't close") || File.Exists(ran) || File.Exists(fakeNew))
            return Fail("app that didn't close");
        if (A() != "two" || (await Updater.Git(behind, "log -1 --format=%s")).Output.Trim() != "two")
            return Fail("no merge while the app runs");
        Console.Error.WriteLine("updater-check: ok");
        return 0;
    }
}
