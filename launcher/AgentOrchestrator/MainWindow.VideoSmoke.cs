using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;

namespace AgentOrchestrator;

// --video-smoke: the video queue's GPU hand-off (MainWindow.VideoQueue.cs) in the off-screen window (App.xaml.cs), against FakeComfy and a
// fake engine folder: never the owner's Comfy Desktop, never a real ComfyUI. Runs on the dispatcher with awaits (no blocking waits).
public partial class MainWindow
{
    // The Storyboard's guide: by itself the first time the page opens, never again after that, and from its button any time (one window).
    private bool StoryboardHelpSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine("video-smoke: the storyboard's guide: " + what); return false; }
        var quiet = _dialogsQuiet;
        _dialogsQuiet = true;
        try
        {
            OpenStoryboard();
            if (_sbHelp is null || !AppSettings.Load().StoryboardHelpShown || SmokeFind<StackPanel>(_sbHelp, p => p.Tag as string == "help:cuts") is null)
                return Fail($"first visit: open {_sbHelp is not null}, saved {AppSettings.Load().StoryboardHelpShown}");
            _sbHelp.Close();
            OpenStoryboard();
            if (_sbHelp is not null)
                return Fail("it opened by itself a second time");
            if (SmokeFind<Button>(StoryboardView, b => b.Tag as string == "StoryboardHelp") is not { } button)
                return Fail("no button");
            SmokeClick(button);
            var first = _sbHelp;
            SmokeClick(button);
            return first is not null && first == _sbHelp || Fail("the button opens it, once");
        }
        finally
        {
            _sbHelp?.Close();
            _dialogsQuiet = quiet;
        }
    }

    private Action<BoardShot>? _boardPaintingForSmoke; // as a shot's paint runs

    // Paint the stills: a shot rewritten while its picture is painted and checked keeps its new words and is painted from them; a fault left after
    // the last try can be sent to the shot's change box.
    private async Task<bool> BoardCheckSmoke(string folder)
    {
        static bool Fail(string what) { Console.Error.WriteLine("video-smoke: painting the stills: " + what); return false; }
        var still = Path.Combine(folder, "board.png");
        File.WriteAllBytes(still, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg=="));
        using var plan = System.Text.Json.JsonDocument.Parse("""{"look":"ink","plan":{},"shots":[{"seconds":5,"picture":"one"},{"seconds":5,"picture":"far too close"}],"ending":{"picture":"end"}}""");
        EnsureBoard();
        ShowBoard(plan.RootElement, "");
        var (shot, paints) = (_board[1], 0);
        _boardPaintForSmoke = () =>
        {
            var s = _sbQueue[0].Shot;
            _sbJob = _sbQueue[0];
            _sbQueue.RemoveAt(0);
            MarkBoard();
            _boardPaintingForSmoke?.Invoke(s);
            _sbJob = null;
            (s.Still, s.Painted) = (still, BoardKey(s));
            if (s == shot && ++paints == 1)
                s.Text!.Text = "small and far"; // what a Rewrite does
            return Task.CompletedTask;
        };
        try
        {
            _boardCheckForSmoke = s => s == shot && paints == 1 ? (["it is near"], "far away") : ([], "");
            await PaintAllAsync([.. _board]);
            if (shot.Picture != "small and far" || paints != 2 || BoardStale(shot) || shot.Note.Length > 0)
                return Fail($"rewritten meanwhile: \"{shot.Picture}\", painted {paints} times, stale {BoardStale(shot)}, note \"{shot.Note}\"");

            var fix = SmokeFind<Button>(shot.Card, b => b.Tag as string == "StoryboardFix");
            var hidden = fix?.Visibility != Visibility.Visible;
            _boardCheckForSmoke = s => s == shot ? (["the sphere is cut off", "he is too large"], "") : ([], "");
            await PaintAllAsync([shot]);
            if (fix is null || !hidden || fix.Visibility != Visibility.Visible)
                return Fail($"Fix this: there {fix is not null}, hidden without a fault {hidden}, shown with one {fix?.Visibility}");
            SmokeClick(fix);
            var ask = SmokeFind<TextBox>(shot.Card, t => t.Tag as string == "StoryboardAsk")!.Text;
            if (!ask.Contains("the sphere is cut off; he is too large") || ask.Contains("Look at this one"))
                return Fail($"Fix this wrote \"{ask}\"");

            // the shots stay on the page while their pictures are looked at, and the second try says so
            var (seen, said) = (true, "");
            paints = 0;
            _boardCheckForSmoke = s =>
            {
                ShowBoardPage(); // as paging or coming back to the tab does
                seen &= _sbShots.Visibility == Visibility.Visible;
                return s == shot && paints == 1 ? (["it is near"], "far away") : ([], "");
            };
            _boardPaintingForSmoke = s => said += $"{s.State.Text};";
            await PaintAllAsync([shot]);
            if (!seen || said != "Painting…;Painting again (try 2 of 3)…;")
                return Fail($"while checking: shots shown {seen}, states {said}");

            // Cancel during a second try: the picture already there stays with the words it was painted from
            shot.Text!.Text = "the orb";
            paints = 1; // past the first, which rewrites it
            _boardCheckForSmoke = s => (["it is near"], "far away");
            _boardPaintingForSmoke = _ => _sbStopped = paints == 2;
            await PaintAllAsync([shot]);
            if (shot.Picture != "the orb" || BoardStale(shot))
                return Fail($"cancelled: \"{shot.Picture}\", stale {BoardStale(shot)}");

            // the ending is a card, not a shot: four shots and their ending are "of 4"
            string Range(int cards, int page) => BoardRange(cards, page, true);
            if ($"{Range(5, 0)};{Range(5, 1)};{Range(6, 1)};{Range(7, 1)};{BoardRange(6, 1, false)}" is var ranges &&
                ranges != "Shots 1-4 of 4;Ending;Shot 5 of 5 and the ending;Shots 5-6 of 6 and the ending;Shots 5-6 of 6")
                return Fail("the pager: " + ranges);

            // a board whose start picture was deleted still opens: an error here left the page without its autosave
            using var gone = System.Text.Json.JsonDocument.Parse("""{"look":"ink","cast":[{"name":"the keeper"}],"plan":{"cast":[{"name":"the keeper","box":[0,0,1,1]}]},"shots":[{"seconds":5},{"seconds":5,"picture":"one"}]}""");
            try { ShowBoard(gone.RootElement, Path.Combine(folder, "deleted.png")); }
            catch (Exception x) { return Fail($"a deleted start picture: {x.Message}"); }
            return CastPicture(1) is null || Fail("a deleted start picture: somebody is cut out of it");
        }
        finally { (_boardPaintForSmoke, _boardCheckForSmoke, _boardPaintingForSmoke) = (null, null, null); }
    }

    internal async Task<bool> VideoSmoke()
    {
        await Task.Delay(300); // the window's first layout
        bool Fail(string why) { Console.Error.WriteLine("video-smoke: " + why); return false; }

        // the engine from the settings' folder, so neither an install nor Desktop is looked up
        var folder = Path.Combine(AppSettings.DataRoot, "fake-comfy");
        Directory.CreateDirectory(Path.Combine(folder, "python_embeded"));
        File.WriteAllText(Path.Combine(folder, "main.py"), "");
        File.WriteAllText(Path.Combine(folder, "python_embeded", "python.exe"), "");
        _settings.VideoGen.EngineFolder = folder;
        if (CurrentVideoEngine() is not { Source: "folder" })
            return Fail("the fake engine folder is not the current engine");

        var realVideos = Path.Combine(AppSettings.DataRoot, "videos");
        int RealCount() => Directory.Exists(realVideos) ? Directory.GetFiles(realVideos).Length : 0;
        var realBefore = RealCount();
        var smokeVideos = VideoGen.VideosFolderOverride = Path.Combine(AppSettings.DataRoot, "smoke-videos");
        using var fake = new FakeComfy();
        using var http = new HttpClient();
        var clock = Stopwatch.StartNew();
        var (starts, stops, interruptedFirst) = (0, 0, false);
        var stoppedAt = TimeSpan.Zero;
        var restores = new List<(TimeSpan At, bool Chat, int Prompts)>();
        int Prompts() { lock (fake.Calls) return fake.Calls.Count(c => c == "/prompt"); }
        ComfyRunner Runner() => new(http)
        {
            StartOverride = (_, _, _, _, _) =>
            {
                starts++;
                return Task.FromResult(new ComfyServer($"http://127.0.0.1:{fake.Port}", true, () =>
                {
                    stops++;
                    stoppedAt = clock.Elapsed;
                    lock (fake.Calls)
                        interruptedFirst = fake.Calls.Contains("/interrupt");
                    return Task.CompletedTask;
                }, Path.Combine(SmokeComfy, "input"), Path.Combine(SmokeComfy, "output")));
            },
        };
        static VideoJob Job(string prompt, long seed) => new(prompt, "", null, 5, 24, seed, "16:9", 1.0);
        async Task<bool> Rendering(int prompts) // the render has posted its prompt and is polling the history
        {
            for (var i = 0; i < 100 && Prompts() <= prompts; i++)
                await Task.Delay(50);
            return Prompts() > prompts;
        }
        async Task<string?> Thrown(Task<string> job)
        {
            try { await job; return null; }
            catch (ComfyException x) { return x.Message; }
        }

        ComfyRunner.DelayOverride = TimeSpan.FromMilliseconds(200);
        WarmFor = TimeSpan.Zero; // each run releases, but in 1b
        _videoRunnerForSmoke = Runner;
        _videoRestoreForSmoke = chat =>
        {
            restores.Add((clock.Elapsed, chat, Prompts()));
            return Task.CompletedTask;
        };
        try
        {
            // 1. Two jobs: both saved, in order, on one start and one release; the restore after the release's delay.
            var one = EnqueueVideo(Job("one", 1), false);
            var two = EnqueueVideo(Job("two", 2), false);
            if (!VideoBusy || VideoQueue.Count != 2)
                return Fail($"two queued: busy {VideoBusy}, queue {VideoQueue.Count}");
            var first = await one;
            var secondDoneFirst = two.IsCompleted;
            var second = await two;
            if (secondDoneFirst || !first.EndsWith("-1.mp4") || !second.EndsWith("-2.mp4") || !File.Exists(first) || !File.Exists(second))
                return Fail($"two jobs saved in order: {first}, {second} (second done first {secondDoneFirst})");
            for (var i = 0; i < 40 && VideoBusy; i++)
                await Task.Delay(50);
            if (starts != 1 || stops != 1 || restores.Count != 1 || VideoBusy)
                return Fail($"two jobs: starts {starts}, stops {stops}, restores {restores.Count}, busy {VideoBusy}");
            if (restores[0].Chat || restores[0].At - stoppedAt < TimeSpan.FromMilliseconds(180))
                return Fail($"the restore: chat {restores[0].Chat}, {(restores[0].At - stoppedAt).TotalMilliseconds:0} ms after the stop (the delay is 200)");

            // 1b. ComfyUI kept open: the next run reuses it (no start), Unload all's EndWarmVideoAsync stops it and then restores.
            WarmFor = TimeSpan.FromMinutes(5);
            var (startsAt1, stopsAt1, restoresAt1) = (starts, stops, restores.Count);
            await EnqueueVideo(Job("warm one", 31), false);
            for (var i = 0; i < 40 && VideoBusy; i++)
                await Task.Delay(50);
            var keptOpen = (stops == stopsAt1, restores.Count == restoresAt1, AnythingLoaded);
            await EnqueueVideo(Job("warm two", 32), false);
            for (var i = 0; i < 40 && VideoBusy; i++)
                await Task.Delay(50);
            var reused = starts == startsAt1 + 1 && stops == stopsAt1;
            WarmFor = TimeSpan.Zero;
            await EndWarmVideoAsync();
            if (keptOpen != (true, true, true) || !reused || stops != stopsAt1 + 1 || restores.Count != restoresAt1 + 1 || restores[^1].Chat)
                return Fail($"kept open: after one {keptOpen}, reused {reused} (starts {starts - startsAt1}), at the end stops {stops - stopsAt1}, restores {restores.Count - restoresAt1}");
            (starts, stops) = (startsAt1, stopsAt1); // the checks below count from case 1
            restores.RemoveAt(restores.Count - 1);

            // 2. A picture running: the video waits for it.
            var busy = _imgCts = new CancellationTokenSource();
            Task<string> waiting;
            try
            {
                waiting = EnqueueVideo(Job("after the picture", 3), false);
                await Task.Delay(700);
                if (starts != 1 || !VideoState.Status.Contains("picture"))
                    return Fail($"a picture running: starts {starts}, status \"{VideoState.Status}\"");
            }
            finally
            {
                _imgCts = null;
                busy.Dispose();
            }
            await waiting;
            if (starts != 2)
                return Fail($"the picture done: starts {starts}");
            for (var i = 0; i < 40 && VideoBusy; i++)
                await Task.Delay(50);

            // 3. Start failure: the job throws ComfyUI's lines, the status shows them, and a chat's model still comes back.
            _videoRunnerForSmoke = () => new ComfyRunner(http) { StartOverride = (_, _, _, _, _) => throw new ComfyException("bad flag\nline2") };
            var restored = restores.Count;
            var failed = await Thrown(EnqueueVideo(Job("bad", 4), true));
            if (failed != "bad flag\nline2" || !VideoState.Status.Contains("bad flag") || restores.Count != restored + 1 || !restores[^1].Chat)
                return Fail($"start failure: thrown \"{failed}\", status \"{VideoState.Status}\", restores {restores.Count - restored}, chat {restores.Count > 0 && restores[^1].Chat}");
            _videoRunnerForSmoke = Runner;

            // 3b. A chat's video while its turn runs: the model a film's writer left loaded leaves the GPU to the render; a page's
            //     video leaves a reply's model alone.
            var freed = new List<int>();
            foreach (var forChat in new[] { true, false })
            {
                var stopped = 0;
                (_chatBusy, _stopServerStub) = (true, () => stopped++);
                try { await EnqueueVideo(Job("in a turn", 41), forChat); }
                finally { (_chatBusy, _stopServerStub) = (false, null); }
                freed.Add(stopped);
                for (var i = 0; i < 40 && VideoBusy; i++)
                    await Task.Delay(50);
            }
            if (freed is not [> 0, 0])
                return Fail($"the chat model's server stopped for a chat's video and for a page's while a turn runs: {string.Join(", ", freed)} times");

            // 4. Mid-render: a picture waits for the video; a chat job goes to the front; the running one can't be unqueued; Cancel
            //    interrupts, then releases, and every job left throws.
            ScanImageFolder(); // the Images page, as a chat's picture builds it (its status line shows the wait)
            if (ImagesView.Children.Count == 0)
                BuildImagesPage();
            fake.Pending = true;
            var prompts = Prompts();
            var running = EnqueueVideo(Job("running", 5), false);
            if (!await Rendering(prompts))
                return Fail("mid-render: the render never posted its prompt");
            using (var picture = new CancellationTokenSource())
            {
                var load = StartImageServerAsync([], picture.Token);
                await Task.Delay(500);
                var (done, status) = (load.IsCompleted, _imgStatus.Text);
                picture.Cancel();
                try { await load; }
                catch (OperationCanceledException) { }
                catch (Exception x) when (done) { status += " / " + x.Message; }
                if (done || !status.Contains("video"))
                    return Fail($"a picture while the video renders: done {done}, status \"{status}\"");
            }
            var page = EnqueueVideo(Job("page", 6), false);
            var chat = EnqueueVideo(Job("chat", 7), true);
            if (string.Join(",", VideoQueue.Select(v => v.Job.Prompt)) is var order && order != "running,chat,page")
                return Fail($"a chat job goes to the front: [{order}]");
            if (UnqueueVideo(0) || !UnqueueVideo(2) || await Thrown(page) is null || VideoQueue.Count != 2)
                return Fail($"unqueue: the running one stays, a waiting one leaves (queue {VideoQueue.Count})");
            var (stopsBefore, restoresBefore) = (stops, restores.Count);
            CancelVideos();
            var (cancelled, chatCancelled) = (await Thrown(running), await Thrown(chat));
            if (cancelled is null || chatCancelled is null || stops != stopsBefore + 1 || !interruptedFirst || restores.Count != restoresBefore + 1 || !restores[^1].Chat)
                return Fail($"cancel: thrown \"{cancelled}\"/\"{chatCancelled}\", stops {stops - stopsBefore}, interrupted first {interruptedFirst}, restores {restores.Count - restoresBefore}");

            // 5. [page A running, chat C, page B]: the run ends after C (one release, one restore, then C's Done), and B runs after.
            fake.Pending = true;
            (prompts, stopsBefore, restoresBefore) = (Prompts(), stops, restores.Count);
            var startsBefore = starts;
            var pageA = EnqueueVideo(Job("page A", 9), false);
            if (!await Rendering(prompts))
                return Fail("chat next: page A never posted its prompt");
            var chatC = EnqueueVideo(Job("chat C", 10), true);
            var pageB = EnqueueVideo(Job("page B", 11), false);
            fake.Pending = false;
            await pageA;
            await chatC;
            if (stops != stopsBefore + 1 || restores.Count != restoresBefore + 1 || !restores[^1].Chat || restores[^1].Prompts != prompts + 2 || pageB.IsCompleted)
                return Fail($"chat next: at C's end stops {stops - stopsBefore}, restores {restores.Count - restoresBefore}, prompts at the restore {(restores.Count > restoresBefore ? restores[^1].Prompts - prompts : -1)} (2: A and C), B done {pageB.IsCompleted}");
            await pageB;
            if (starts != startsBefore + 2)
                return Fail($"chat next: B on a new run: starts {starts - startsBefore}");
            for (var i = 0; i < 40 && VideoBusy; i++)
                await Task.Delay(50);

            // 6. A turn on this PC's GPU waits while a page video holds it, until the run has restored; a remote one doesn't.
            fake.Pending = true;
            (prompts, restoresBefore) = (Prompts(), restores.Count);
            var held = EnqueueVideo(Job("held", 12), false);
            if (!await Rendering(prompts))
                return Fail("turn wait: the render never posted its prompt");
            var turnWait = WaitForVideoAsync(true);
            await Task.Delay(500);
            if (turnWait.IsCompleted || !WaitForVideoAsync(false).IsCompleted)
                return Fail($"turn wait: a local turn done {turnWait.IsCompleted} while the video renders, a remote one waited");
            fake.Pending = false;
            await held;
            await turnWait;
            if (restores.Count != restoresBefore + 1)
                return Fail($"turn wait: the turn went on before the restore (restores {restores.Count - restoresBefore})");
            for (var i = 0; i < 40 && VideoBusy; i++)
                await Task.Delay(50);

            // 7. The window closing stops our own server at once.
            fake.Pending = true;
            prompts = Prompts();
            var closing = EnqueueVideo(Job("closing", 8), false);
            if (!await Rendering(prompts))
                return Fail("closing: the render never posted its prompt");
            stopsBefore = stops;
            StopVideoServer();
            if (stops != stopsBefore + 1)
                return Fail($"closing: our server's StopAsync calls {stops - stopsBefore}");
            if (await Thrown(closing) is null)
                return Fail("closing: the job did not end");
            for (var i = 0; i < 40 && VideoBusy; i++)
                await Task.Delay(50);
            if (VideoBusy)
                return Fail("closing: still busy");

            // 7b. The window closing while our ComfyUI is still starting stops it too (its handle is published before it answers).
            var heldStops = 0;
            _videoRunnerForSmoke = () => new ComfyRunner(http)
            {
                StartOverride = async (_, _, _, started, ct) =>
                {
                    started?.Invoke(new ComfyServer($"http://127.0.0.1:{fake.Port}", true, () => { heldStops++; return Task.CompletedTask; }));
                    await Task.Delay(Timeout.Infinite, ct);
                    throw new ComfyException("unreachable");
                },
            };
            var starting = EnqueueVideo(Job("starting", 13), false);
            for (var i = 0; i < 100 && VideoState.Status != "Starting ComfyUI server…"; i++)
                await Task.Delay(50);
            await Task.Delay(100);
            StopVideoServer();
            if (heldStops != 1 || await Thrown(starting) is null)
                return Fail($"closing while starting: StopAsync calls {heldStops} (status \"{VideoState.Status}\")");
            _videoRunnerForSmoke = Runner;
            for (var i = 0; i < 40 && VideoBusy; i++)
                await Task.Delay(50);

            // 7c. A chat's video that finishes after the turn's reply stopped being the one shown (_reply moved on): the reply still
            //     gets its ChatResult line (saved with its message) and the video.
            var (chatProcessBefore, replyBefore) = (_chatProcess, _reply);
            var made = new List<ChatReply>();
            ChatReply Reply() { made.Add(_reply = AddReply("implementer")); return _reply; } // its status line takes the progress
            try
            {
                var asker = _chatProcess = Process.GetCurrentProcess(); // ToTurn's write to it fails quietly
                var turnReply = Reply();
                fake.Pending = true;
                prompts = Prompts();
                using var ev = System.Text.Json.JsonDocument.Parse("""{"id":"v1","prompt":"a parked cat","seconds":5}""");
                var answering = AnswerVideoAsync(ev.RootElement.Clone(), asker);
                if (!await Rendering(prompts))
                    return Fail($"parked reply: the render never posted its prompt (status \"{VideoState.Status}\", answered {answering.IsCompleted}, queue {VideoQueue.Count})");
                Reply();
                fake.Pending = false;
                await answering;
                var saved = LauncherLogic.ShownReply(turnReply.Earlier, "Here it is.") ?? "";
                if (!saved.Split("\n\n").Any(l => VideoGen.ResultVideo(l) is { } v && File.Exists(v)) || turnReply.Content.Children.Count != 1)
                    return Fail($"parked reply: saved text \"{saved}\", {turnReply.Content.Children.Count} elements in the reply");
                for (var i = 0; i < 40 && VideoBusy; i++)
                    await Task.Delay(50);

                // 7d. A chat video's steps and card: the status passes through the server's start, a node's title and its step; the reply
                //     holds a card in the video's shape (9:16) until the player takes its place; a failed video leaves no card.
                var statuses = new List<string>();
                void Record() { if (statuses.Count == 0 || statuses[^1] != VideoState.Status) statuses.Add(VideoState.Status); }
                FrameworkElement? Card(ChatReply r) => r.Content.Children.OfType<FrameworkElement>().FirstOrDefault(e => e.Tag is "PendingVideoCard");
                VideoChanged += Record;
                fake.Steps = true;
                try
                {
                    var stepReply = Reply();
                    fake.Pending = true;
                    using var tall = System.Text.Json.JsonDocument.Parse("""{"id":"v2","prompt":"a tall cat","seconds":5,"aspect":"9:16"}""");
                    var making = AnswerVideoAsync(tall.RootElement.Clone(), asker);
                    TextBlock? Line(string tag) => Card(stepReply) is { } c ? SmokeFind<TextBlock>(c, t => t.Tag as string == tag) : null;
                    for (var i = 0; i < 100 && Line("PendingVideoStep")?.Text.Contains("Step 1/2") != true; i++)
                        await Task.Delay(50);
                    var field = Card(stepReply) is { } shown ? SmokeFind<Border>(shown, b => b.Tag as string == "PendingVideo") : null;
                    if (field?.Height != PictureShape(1080, 1920).Height || Line("PendingVideoStep")?.Text.Contains("Step 1/2") != true ||
                        Line("PendingVideoStatus")?.Text.StartsWith("Making a video", StringComparison.Ordinal) != true || stepReply.Status.Visibility == Visibility.Visible)
                        return Fail($"the video's card: height {field?.Height}, step \"{Line("PendingVideoStep")?.Text}\", top \"{Line("PendingVideoStatus")?.Text}\", status line {stepReply.Status.Visibility}");
                    fake.Pending = false;
                    await making;
                    if (Card(stepReply) is not null || stepReply.Content.Children.Count != 1)
                        return Fail($"the player in the card's place: card left {Card(stepReply) is not null}, {stepReply.Content.Children.Count} elements");
                    if (!statuses.Contains("Starting ComfyUI server…") || !statuses.Contains("Load Diffusion Model") || !statuses.Contains("EmptyImage") || !statuses.Any(s => s.Contains("Step 1/2")))
                        return Fail("the steps: " + string.Join(" | ", statuses));
                    for (var i = 0; i < 40 && VideoBusy; i++)
                        await Task.Delay(50);

                    var failReply = Reply();
                    fake.ExecutionError = "out of memory";
                    using var bad = System.Text.Json.JsonDocument.Parse("""{"id":"v3","prompt":"a failing cat","seconds":5}""");
                    await AnswerVideoAsync(bad.RootElement.Clone(), asker);
                    if (Card(failReply) is not null || failReply.Content.Children.Count != 0)
                        return Fail($"a failed video's card: left {Card(failReply) is not null}, {failReply.Content.Children.Count} elements");
                }
                finally
                {
                    VideoChanged -= Record;
                    (fake.Steps, fake.Pending, fake.ExecutionError) = (false, false, null);
                }
            }
            finally
            {
                (_chatProcess, _reply) = (chatProcessBefore, replyBefore);
                foreach (var r in made)
                    if (r.Content.Parent is Panel root && root.Parent is Panel host)
                        host.Children.Remove(root);
            }
            for (var i = 0; i < 40 && VideoBusy; i++)
                await Task.Delay(50);
            if (!await VideoShotsSmoke(fake, Runner, () => restores.Count) || !await VideoPlanSmoke(fake, Runner, () => restores.Count))
                return false;
            if (!await VideoTabSmoke(folder, fake) || !await VideoPrimarySmoke(folder))
                return false;
            if (!await VolumeSmoke()) return false;
            if (RealCount() != realBefore)
                return Fail($"the run changed the real videos folder: {realBefore} -> {RealCount()} files");
            if (!StoryboardHelpSmoke() || !await BoardCheckSmoke(folder))
                return false;
            Console.Error.WriteLine("video-smoke: OK");
            return true;
        }
        finally
        {
            (_videoRunnerForSmoke, _videoRestoreForSmoke, ComfyRunner.DelayOverride) = (null, null, null);
            VideoGen.VideosFolderOverride = null;
            try { Directory.Delete(smokeVideos, true); } catch (DirectoryNotFoundException) { }
        }
    }

    // 7b. Shots (MainWindow.VideoShots.cs): a job's shots render chained on one server, each from the last one's last frame, and
    //     join into one video with a shots folder beside it; Cancel mid-way keeps the finished shots; a failed join keeps them all.
    private async Task<bool> VideoShotsSmoke(FakeComfy fake, Func<ComfyRunner> runner, Func<int> restores)
    {
        bool Fail(string why) { Console.Error.WriteLine("video-smoke: shots: " + why); return false; }
        static VideoJob Shots(string prompt, long seed, params int[] seconds) =>
            new(prompt, "", null, seconds.Sum(), 24, seed, "16:9", 1.0, Shots: [.. seconds.Select((s, i) => new VideoShot(s, $"shot {i + 1} of {prompt}"))]);
        async Task Idle()
        {
            for (var i = 0; i < 60 && VideoBusy; i++)
                await Task.Delay(50);
        }
        var joins = new List<(string Out, int Fps, IReadOnlyList<string> Shots, bool Twos)>();
        Exception? joinError = null;
        _videoJoinForSmoke = (output, fps, shots, twos, ct) =>
        {
            joins.Add((output, fps, shots, twos));
            if (joinError is not null)
                throw joinError;
            File.WriteAllBytes(output, [.. shots.SelectMany(File.ReadAllBytes)]);
            return Task.CompletedTask;
        };
        _videoRunnerForSmoke = runner;
        try
        {
            // shots chain: three prompts, one seed, the last frames carried, one joined video and its shots folder
            var before = fake.Prompts.Count;
            var uploadsBefore = fake.Uploads.Count;
            var statuses = new List<string>();
            void Seen() => statuses.Add(VideoState.Status);
            VideoChanged += Seen;
            string joined;
            try { joined = await EnqueueVideo(Shots("chain", 7, 4, 4, 4), false); }
            finally { VideoChanged -= Seen; }
            await Idle();
            var posted = fake.Prompts.Skip(before).ToList();
            if (posted.Count != 3 || posted.Select(p => (long?)p["398:339"]?["inputs"]?["noise_seed"]).Distinct().Single() != 7)
                return Fail($"three prompts, one seed: {posted.Count}, seeds {string.Join(",", posted.Select(p => p["398:339"]?["inputs"]?["noise_seed"]))}");
            if (posted.Select(p => (string?)p["398:376"]?["inputs"]?["value"]).SequenceEqual(["shot 1 of chain", "shot 2 of chain", "shot 3 of chain"]) is false ||
                !posted[0].ContainsKey("yl:lastsave") || !posted[1].ContainsKey("yl:lastsave") || posted[2].ContainsKey("yl:lastsave"))
                return Fail("each shot's prompt, a last frame for all but the last: " + string.Join(" | ", posted.Select(p => $"{p["398:376"]?["inputs"]?["value"]} {p.ContainsKey("yl:lastsave")}")));
            var ups = fake.Uploads.Skip(uploadsBefore).ToList();
            if (ups.Count != 2 || !ups.All(u => u.Contains("not really a png")))
                return Fail($"shots 2 and 3 start from the last frame before: {ups.Count} uploads");
            var name = Path.GetFileNameWithoutExtension(joined);
            var shotsDir = Path.Combine(Path.GetDirectoryName(joined)!, name + "-shots");
            var side = JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(joined, ".json")))!;
            if (joins.Count != 1 || joins[0].Fps != 24 || joins[0].Shots.Count != 3 || joins[0].Twos || !File.Exists(joined) || Path.GetDirectoryName(joined) != VideoGen.VideosFolder)
                return Fail($"one join of three shots into the videos folder: joins {joins.Count}, {joined}");
            if ((string?)side["shots"] != name + "-shots/shots.json" || (int?)side["seconds"] != 12 || (string?)side["prompt"] != "chain")
                return Fail("the joined video's sidecar: " + side.ToJsonString());
            if (Directory.GetFileSystemEntries(shotsDir).Length != 1 || JsonNode.Parse(File.ReadAllText(Path.Combine(shotsDir, "shots.json")))!.AsArray().Count != 3)
                return Fail("the shots folder: " + string.Join(", ", Directory.Exists(shotsDir) ? Directory.GetFiles(shotsDir).Select(Path.GetFileName) : ["missing"]));
            if (!statuses.Any(s => s.StartsWith("Shot 2 of 3")))
                return Fail("progress names the shot: " + string.Join(" | ", statuses.Distinct().Take(12)));
            if (Directory.GetDirectories(VideoGen.VideosFolder, "shots-*").Length != 0)
                return Fail("the working shots folder is renamed, not left");

            // a storyboard in two renders: each with its own pictures and prompt, one size and one seed, joined at the cut with nothing overlapped
            _settings.VideoGen.Model = VideoGen.MiniMaxH3;
            joins.Clear();
            before = fake.Prompts.Count;
            uploadsBefore = fake.Uploads.Count;
            var painted = Path.Combine(VideoGen.VideosFolder, "..", "part.png");
            using (var file = File.Create(painted))
            {
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder { Frames = { System.Windows.Media.Imaging.BitmapFrame.Create(new System.Windows.Media.Imaging.WriteableBitmap(1280, 720, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null)) } };
                png.Save(file);
            }
            VideoScene Part(string prompt, int seconds) => new(prompt, [new("first", painted, 0), new("shot2", painted, 4)], Seconds: seconds);
            var inParts = await EnqueueVideo(new VideoJob("parts", "", painted, 14, 24, 21, "16:9", 0.5, VideoGen.MiniMaxH3, Parts: [Part("part one", 8), Part("part two", 6)]), false);
            await Idle();
            posted = fake.Prompts.Skip(before).ToList();
            side = JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(inParts, ".json")))!;
            if (posted.Count != 2 || !posted[0].ToJsonString().Contains("part one") || !posted[1].ToJsonString().Contains("part two") || fake.Uploads.Count - uploadsBefore < 4
                || joins.Count != 1 || joins[0].Shots.Count != 2 || !File.Exists(inParts) || (int?)side["seconds"] != 14 || (long?)side["seed"] != 21
                || Directory.GetDirectories(VideoGen.VideosFolder, "shots-*").Length != 0)
                return Fail($"a storyboard in parts: {posted.Count} prompts, {fake.Uploads.Count - uploadsBefore} uploads, {joins.Count} joins, " + side.ToJsonString());
            // ComfyUI dies while it loads the second part: it is started again and that part rendered once more; twice in a row is a failure
            before = fake.Prompts.Count;
            var again = new VideoJob("crash", "", painted, 14, 24, 22, "16:9", 0.5, VideoGen.MiniMaxH3, Parts: [Part("part one", 8), Part("part two", 6)]);
            fake.Crashes = 1;
            var survived = await EnqueueVideo(again, false);
            await Idle();
            fake.Crashes = 2;
            string? died = null;
            try { await EnqueueVideo(again, false); }
            catch (ComfyException x) { died = x.Message; }
            await Idle();
            if (!File.Exists(survived) || fake.Prompts.Count != before + 2 || fake.Crashes != 0 || died?.StartsWith("ComfyUI stopped answering") != true)
                return Fail($"a crash of ComfyUI: {survived}, {fake.Prompts.Count - before} prompts, then \"{died}\"");
            foreach (var left in Directory.GetDirectories(VideoGen.VideosFolder, "shots-*"))
                Directory.Delete(left, recursive: true);
            _settings.VideoGen.Model = "";

            // shots cancel: Cancel while shot 2 renders: the job is cancelled, shot 1 stays, the GPU comes back
            var restored = restores();
            before = fake.Prompts.Count;
            fake.PendAfter = before + 1; // shot 2's history never arrives
            var cancelled = EnqueueVideo(Shots("cancel", 8, 4, 4), false);
            for (var i = 0; i < 100 && fake.Prompts.Count < before + 2; i++)
                await Task.Delay(50);
            CancelVideos();
            string? thrown = null;
            try { await cancelled; }
            catch (ComfyException x) { thrown = x.Message; }
            fake.PendAfter = int.MaxValue;
            await Idle();
            var kept = Directory.GetDirectories(VideoGen.VideosFolder, "shots-*").SelectMany(d => Directory.GetFiles(d, "*.mp4")).Count();
            if (thrown != "The video was cancelled." || kept != 1 || restores() != restored + 1)
                return Fail($"cancel mid-way: thrown \"{thrown}\", shots kept {kept}, restores {restores() - restored}");

            // join fails: the job fails with the join's error, every shot kept
            joinError = new InvalidOperationException("boom");
            thrown = null;
            var keptBefore = Directory.GetDirectories(VideoGen.VideosFolder, "shots-*").Length;
            try { await EnqueueVideo(Shots("nojoin", 9, 4, 4), false); }
            catch (ComfyException x) { thrown = x.Message; }
            await Idle();
            if (thrown is null || !thrown.StartsWith("Couldn't join the shots") || !thrown.Contains("boom") || Directory.GetDirectories(VideoGen.VideosFolder, "shots-*").Length != keptBefore + 1)
                return Fail($"a failed join: thrown \"{thrown}\", shot folders {keptBefore} -> {Directory.GetDirectories(VideoGen.VideosFolder, "shots-*").Length}");

            // on 2s: a one-shot video is retimed in place (a join of itself), a split one in its join; a failed retime keeps the video
            joinError = null;
            _settings.VideoGen.OnTwos = true;
            joins.Clear();
            var single = await EnqueueVideo(new VideoJob("twos", "", null, 5, 24, 15, "16:9", 1.0), false);
            await Idle();
            var twosShots = await EnqueueVideo(Shots("twos shots", 16, 4, 4), false);
            await Idle();
            joinError = new InvalidOperationException("no PyAV");
            var kept2 = await EnqueueVideo(new VideoJob("twos fails", "", null, 5, 24, 17, "16:9", 1.0), false);
            await Idle();
            if (joins.Count != 3 || !joins.All(j => j.Twos && j.Fps == 24) || joins[0].Shots.Count != 1 || joins[0].Shots[0] != single || joins[1].Shots.Count != 2 ||
                !File.Exists(single) || File.Exists(joins[0].Out) || !File.Exists(twosShots) || !File.Exists(kept2) || File.Exists(joins[2].Out))
                return Fail("on 2s: " + string.Join(" | ", joins.Select(j => $"{j.Shots.Count} shots twos {j.Twos} -> {Path.GetFileName(j.Out)} left {File.Exists(j.Out)}")) + $", kept {File.Exists(kept2)}");

            // Upscale to 1080p: this PC's finished video is upscaled in place; a failed upscale keeps the video as rendered
            _settings.VideoGen.OnTwos = false;
            _settings.VideoGen.Upscale = true;
            var upscales = new List<string>();
            _videoUpscaleForSmoke = (src, output, ct) => { upscales.Add(src); return File.WriteAllBytesAsync(output, [.. File.ReadAllBytes(src), 1, 0, 8, 0], ct); };
            var big = await EnqueueVideo(new VideoJob("upscale", "", null, 5, 24, 19, "16:9", 1.0), false);
            await Idle();
            _videoUpscaleForSmoke = (src, output, ct) => { upscales.Add(src); throw new InvalidOperationException("no Vulkan"); };
            var kept3 = await EnqueueVideo(new VideoJob("upscale fails", "", null, 5, 24, 21, "16:9", 1.0), false);
            await Idle();
            if (upscales.Count != 2 || upscales[0] != big || !File.Exists(big) || !File.ReadAllBytes(big).TakeLast(4).SequenceEqual(new byte[] { 1, 0, 8, 0 }) || !File.Exists(kept3)
                || File.Exists(Path.ChangeExtension(big, ".1080p.mp4")) || File.Exists(Path.ChangeExtension(kept3, ".1080p.mp4")))
                return Fail($"upscale: {upscales.Count} upscales, big {File.Exists(big)}, kept {File.Exists(kept3)}");
            return true;
        }
        finally { _videoJoinForSmoke = null; _videoUpscaleForSmoke = null; _settings.VideoGen.OnTwos = false; _settings.VideoGen.Upscale = false; }
    }

    // 7c. Planning (EnqueuePlannedVideoAsync): off, nothing is planned; on, the plan waits for a video holding the GPU, and a failed
    //     plan renders one shot of at most 20 s.
    private async Task<bool> VideoPlanSmoke(FakeComfy fake, Func<ComfyRunner> runner, Func<int> restores)
    {
        bool Fail(string why) { Console.Error.WriteLine("video-smoke: plan: " + why); return false; }
        static VideoJob Job(string prompt, int seconds, long seed) => new(prompt, "", null, seconds, 24, seed, "16:9", 1.0);
        async Task Idle()
        {
            for (var i = 0; i < 60 && VideoBusy; i++)
                await Task.Delay(50);
        }
        int? Seconds(JsonObject p) => (int?)p["398:362"]?["inputs"]?["value"];
        var calls = new List<int>(); // restores() when each plan started
        Exception? planError = null;
        var rewrite = false; // the planner's one-clip rewrite (LTX's paragraph)
        TaskCompletionSource? hold = null; // a plan that runs until released
        _videoSplitForSmoke = async (prompt, seconds, fps) =>
        {
            calls.Add(restores());
            if (hold is { } h)
                await h.Task;
            return planError is { } e ? throw e : rewrite ? [new(seconds, prompt + " rewritten")] : [new(seconds / 2, prompt + " a"), new(seconds - seconds / 2, prompt + " b")];
        };
        _videoRunnerForSmoke = runner;
        _videoJoinForSmoke = (output, fps, shots, twos, ct) => File.WriteAllBytesAsync(output, [.. shots.SelectMany(File.ReadAllBytes)], ct);
        var wasSplit = _settings.VideoGen.SplitShots;
        try
        {
            // the planner off: a 12 s job is one prompt of 12 s as typed, never planned
            (_settings.VideoGen.SplitShots, _settings.VideoGen.UsePlanner) = (true, false);
            var before = fake.Prompts.Count;
            await EnqueuePlannedVideoAsync(Job("off", 12, 11), false);
            await Idle();
            if (calls.Count != 0 || fake.Prompts.Count != before + 1 || Seconds(fake.Prompts[^1]) != 12 || fake.Prompts[^1].ContainsKey("yl:lastsave")
                || (string?)fake.Prompts[^1]["398:376"]?["inputs"]?["value"] != "off")
                return Fail($"planner off unchanged: plans {calls.Count}, prompts {fake.Prompts.Count - before}, seconds {Seconds(fake.Prompts[^1])}");
            // split off on LTX: one clip, its prompt the planner's rewrite
            (_settings.VideoGen.SplitShots, _settings.VideoGen.UsePlanner, rewrite) = (false, true, true);
            before = fake.Prompts.Count;
            await EnqueuePlannedVideoAsync(Job("ltx", 12, 11) with { Seed = 13 }, false);
            await Idle();
            rewrite = false;
            calls.Clear();
            if (fake.Prompts.Count != before + 1 || Seconds(fake.Prompts[^1]) != 12 || (string?)fake.Prompts[^1]["398:376"]?["inputs"]?["value"] != "ltx rewritten")
                return Fail($"LTX one clip: prompts {fake.Prompts.Count - before}, prompt {fake.Prompts[^1]["398:376"]?["inputs"]?["value"]}");

            // plan waits: a video holding the GPU; the planned job waits for its restore, then renders its two shots
            _settings.VideoGen.SplitShots = true;
            before = fake.Prompts.Count;
            fake.PendAfter = before;
            var holder = EnqueueVideo(Job("holder", 5, 12), false);
            for (var i = 0; i < 100 && fake.Prompts.Count <= before; i++) // the holder is rendering
                await Task.Delay(50);
            var restored = restores();
            var planned = EnqueuePlannedVideoAsync(Job("planned", 12, 13), false);
            await Task.Delay(400);
            var waitStatus = VideoState.Status;
            if (calls.Count != 0 || waitStatus != "Waiting to plan shots…")
                return Fail($"plan waits: plans {calls.Count} while the GPU is held, status \"{waitStatus}\"");
            fake.PendAfter = int.MaxValue; // the holder finishes
            await holder;
            await planned;
            await Idle();
            var shots = fake.Prompts.Skip(before + 1).ToList();
            if (calls.Count != 1 || calls[0] <= restored || shots.Count != 2 || shots.Sum(p => Seconds(p) ?? 0) != 12)
                return Fail($"plan waits: plans {calls.Count} (at restore {string.Join(",", calls)} vs {restored}), shot prompts {shots.Count}");

            // plan cancel: Cancel while a job waits to plan ends it, never planned; the queue shows it meanwhile
            before = fake.Prompts.Count;
            fake.PendAfter = before;
            var holder2 = EnqueueVideo(Job("holder 2", 5, 18), false);
            for (var i = 0; i < 100 && fake.Prompts.Count <= before; i++)
                await Task.Delay(50);
            var waiting = EnqueuePlannedVideoAsync(Job("cancelled plan", 12, 19), false);
            await Task.Delay(300);
            CancelVideos();
            string? thrown = null;
            try { await waiting; } catch (ComfyException x) { thrown = x.Message; }
            try { await holder2; } catch (ComfyException) { }
            fake.PendAfter = int.MaxValue;
            await Idle();
            if (thrown != "The video was cancelled." || calls.Count != 1 || fake.Prompts.Count != before + 1)
                return Fail($"plan cancel: thrown \"{thrown}\", plans {calls.Count}, prompts {fake.Prompts.Count - before}");

            // a run waits for a plan: a job enqueued while a plan runs renders nothing until the plan is done
            before = fake.Prompts.Count;
            hold = new TaskCompletionSource();
            var planning = EnqueuePlannedVideoAsync(Job("slow plan", 12, 20), false);
            for (var i = 0; i < 100 && calls.Count < 2; i++)
                await Task.Delay(50);
            var direct = EnqueueVideo(Job("direct", 5, 21), false);
            await Task.Delay(700);
            var during = (fake.Prompts.Count - before, _videoOnGpu, VideoBusy);
            hold.SetResult();
            hold = null;
            await planning;
            await direct;
            await Idle();
            if (during != (0, false, true) || fake.Prompts.Count != before + 3)
                return Fail($"a run waits for a plan: during the plan prompts {during.Item1}, on GPU {during.Item2}, busy {during.Item3}; after {fake.Prompts.Count - before}");

            // split fails: the video fails (never one long shot of the prompt: H3 crashed on it), and the web app's red card says why
            planError = new ComfyException("no model");
            before = fake.Prompts.Count;
            string? why = null;
            try { await EnqueuePlannedVideoAsync(Job("fails", 25, 14), false); }
            catch (ComfyException x) { why = x.Message; }
            await Idle();
            if (fake.Prompts.Count != before || why != "The shot plan failed: no model" || VideoError != why || (WebVideosStatus().Item2.GetType().GetProperty("error")?.GetValue(WebVideosStatus().Item2) as string) != why)
                return Fail($"split fails: prompts {fake.Prompts.Count - before}, error {why}, card {VideoError}");
            WebVideosDismiss();
            if (VideoError is not null)
                return Fail("split fails: the red card's ✕ leaves the error");
            return true;
        }
        finally
        {
            (_videoSplitForSmoke, _videoJoinForSmoke) = (null, null);
            (_settings.VideoGen.SplitShots, _settings.VideoGen.UsePlanner) = (wasSplit, true);
            fake.PendAfter = int.MaxValue;
        }
    }

    // 8. The Video Generation tab (MainWindow.VideoGen.cs): the page, Generate's gate, Duration's clamp, the token box and the gallery.
    private async Task<bool> VideoTabSmoke(string engineFolder, FakeComfy fake)
    {
        bool Fail(string why) { Console.Error.WriteLine("video-smoke: tab: " + why); return false; }
        T? Find<T>(string tag) where T : FrameworkElement => SmokeFind<T>(VideosView, e => e.Tag as string == tag);
        _videoEngineForSmoke = () => null; // no engine, whatever an install or Comfy Desktop on this PC has
        OpenVideos();
        await Task.Delay(300);
        if (Find<Grid>("VideosPage") is not { } page || page.Parent != VideosView)
            return Fail("no page tagged VideosPage");
        var generate = Find<Button>("VideosGenerate")!;
        if (CurrentVideoEngine() is not null)
            return Fail("the engine seam did not force no engine");
        if (generate.IsEnabled || Find<TextBlock>("VideosBand")?.Text.Contains("Install video engine") != true)
            return Fail($"no engine: Generate enabled {generate.IsEnabled}, band \"{Find<TextBlock>("VideosBand")?.Text}\"");
        // the Source section opens by itself while setup is missing, listing each file with its mark
        if (Find<StackPanel>("VideosSetup") is not { Visibility: Visibility.Visible } || Find<StackPanel>("VideosModels")?.Children.Count is not > 0)
            return Fail($"no engine: the Source section is not open with the model files ({Find<StackPanel>("VideosSetup")?.Visibility})");

        // a ready engine: the fake one, its models present (sparse files of the exact sizes) in a temp models folder
        var models = Path.Combine(AppSettings.DataRoot, "fake-video-models");
        foreach (var m in VideoGen.Models)
        {
            Directory.CreateDirectory(Path.Combine(models, m.Folder));
            using var f = new FileStream(Path.Combine(models, m.Folder, m.Name), FileMode.Create);
            DeviceIoControl(f.SafeFileHandle, 0x900C4 /* FSCTL_SET_SPARSE */, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
            f.SetLength(m.Size);
        }
        (_settings.VideoGen.EngineFolder, _settings.VideoGen.ModelsFolder, _settings.VideoGen.StartupArgsSet) = (engineFolder, models, true);
        _videoEngineForSmoke = null;
        try
        {
            // a setup step whose work throws InvalidDataException (a size mismatch) must not escape: the status shows it
            try { await RunVideoSetupAsync("Smoke step", _ => throw new InvalidDataException("size mismatch")); }
            catch (Exception x) { return Fail($"a setup error escaped: {x.GetType().Name}"); }
            if (Find<TextBlock>("VideosStatus")?.Text.Contains("size mismatch") != true || _vidSetupCts is not null)
                return Fail($"the setup error is not in the status: \"{Find<TextBlock>("VideosStatus")?.Text}\"");
            RefreshVideoSetup();
            if (!generate.IsEnabled)
                return Fail($"a ready engine: Generate disabled ({generate.ToolTip})");
            // the first-frame box: a picture shows its thumbnail, Replace and ✕, and turns Aspect off; ✕ brings the empty box back
            var picture = Path.Combine(AppSettings.DataRoot, "smoke-first.png");
            using (var png = File.Create(picture))
            {
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(4, 2, 96, 96, System.Windows.Media.PixelFormats.Gray8, null, new byte[8], 4)));
                encoder.Save(png);
            }
            SetFirstFrame(picture);
            var withPicture = (_vidFirstThumb.Visibility, _vidFirstActs.Visibility, _vidAspect.IsEnabled, _vidFirstHint.Text);
            SetFirstFrame("");
            File.Delete(picture);
            if (withPicture != (Visibility.Visible, Visibility.Visible, false, "4×2 · its own shape is kept") || _vidFirstActs.Visibility != Visibility.Collapsed || !_vidAspect.IsEnabled)
                return Fail($"first frame box: with a picture {withPicture}, cleared actions {_vidFirstActs.Visibility}, aspect {_vidAspect.IsEnabled}");
            if (!await VideoShareSmoke(fake))
                return false;

            // Duration: 0 -> 1, 30 -> 20
            var seconds = Find<TextBox>("VideosSeconds")!;
            seconds.Text = "0";
            var low = ReadVideoSettings().Seconds;
            seconds.Text = "30";
            var high = ReadVideoSettings().Seconds;
            if (low != 1 || high != 20 || seconds.Text != "20")
                return Fail($"duration clamp: 0 -> {low}, 30 -> {high} (box {seconds.Text})");

            // switch off clamps: shots on lets Duration reach 30; unticking brings 25 back to 20
            var split = Find<CheckBox>("VideosSplitShots")!;
            void Tick(bool on) { split.IsChecked = on; split.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); }
            Tick(true);
            seconds.Text = "40";
            var splitHigh = ReadVideoSettings().Seconds;
            seconds.Text = "25";
            ReadVideoSettings();
            Tick(false);
            if (splitHigh != 30 || seconds.Text != "20" || _settings.VideoGen.Seconds != 20 || _settings.VideoGen.SplitShots)
                return Fail($"switch off clamps: on 40 -> {splitHigh}, off: box {seconds.Text}, setting {_settings.VideoGen.Seconds}, split {_settings.VideoGen.SplitShots}");

            // text encoder: each model starts on its recommended one; another is kept as its file name until the model changes
            var modelBox = Find<ComboBox>("VideosModel")!;
            var encoderBox = Find<ComboBox>("VideosEncoder")!;
            var modelBefore = _settings.VideoGen.Model;
            modelBox.SelectedIndex = 1;
            var unLabels = encoderBox.Items.Cast<string>().ToList();
            var unPicked = (encoderBox.SelectedIndex, _settings.VideoGen.TextEncoder);
            encoderBox.SelectedIndex = 0;
            var chosenOther = _settings.VideoGen.TextEncoder;
            modelBox.SelectedIndex = 0;
            var backTo = (encoderBox.SelectedIndex, _settings.VideoGen.TextEncoder, encoderBox.Items.Cast<string>().First());
            _settings.VideoGen.Model = modelBefore;
            if (!unLabels[1].EndsWith("(recommended)") || unLabels[0].EndsWith("(recommended)") || unPicked != (1, "") || chosenOther != VideoGen.Models[1].Name ||
                backTo != (0, "", VideoGen.TextEncoderNames[0] + " (recommended)"))
                return Fail($"text encoder: merge labels {string.Join(" / ", unLabels)}, picked {unPicked}, other {chosenOther}, back {backTo}");

            // on 2s: the tab's checkbox is the setting, which the chat chip shows too
            var twos = Find<CheckBox>("VideosOnTwos")!;
            twos.IsChecked = true;
            twos.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var twosOn = _settings.VideoGen.OnTwos;
            twos.IsChecked = false;
            twos.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if (!twosOn || _settings.VideoGen.OnTwos)
                return Fail($"on 2s checkbox: on {twosOn}, off {_settings.VideoGen.OnTwos}");

            // Quality: the tab's slider and the chat chip's video column are one setting (AppSettings.VideoGen.Megapixels); on a fake
            // 16 GB card the VRAM line turns red at 2.0 MP and 20 s
            var oldGpu = _gpuMemory;
            _gpuMemory = Task.FromResult<long?>(16L << 30);
            try
            {
                if (Find<Slider>("VideosQuality") is not { } tabQuality || Find<TextBlock>("VideosQualityVram") is not { } vramLine || Find<TextBlock>("VideosQualitySize") is not { } sizeLine)
                    return Fail("no Quality slider, size or VRAM line on the tab");
                Find<TextBox>("VideosFps")!.Text = "24";
                ReadVideoSettings();
                tabQuality.Value = 1.0;
                tabQuality.Value = 2.0;
                var band = (vramLine.Parent as DockPanel)?.Children.OfType<System.Windows.Shapes.Ellipse>().FirstOrDefault()?.Tag as string;
                if (_settings.VideoGen.Megapixels != 2.0 || band != "red" || !vramLine.Text.Contains("of 16 GB VRAM") || !vramLine.Text.Contains("run out"))
                    return Fail($"2.0 MP, 20 s on 16 GB: setting {_settings.VideoGen.Megapixels}, band {band}, \"{vramLine.Text}\"");
                tabQuality.Value = 0.5;
                band = (vramLine.Parent as DockPanel)?.Children.OfType<System.Windows.Shapes.Ellipse>().FirstOrDefault()?.Tag as string;
                if (band != "green" || !sizeLine.Text.StartsWith("0.50 MP · about "))
                    return Fail($"0.5 MP: band {band}, size \"{sizeLine.Text}\"");
                _imageChipClosedAt = default;
                OpenImageChip(ChatImageGenToggle);
                if (_imageChipPopup is not { IsOpen: true, Child: { } chipCard } popup || SmokeFind<Slider>(chipCard, e => e.Tag as string == "ChatVideoQuality") is not { } chipQuality
                    || SmokeFind<Slider>(chipCard, e => e.Tag as string == "ChatVideoSeconds") is not { } chipSeconds || SmokeFind<System.Windows.Controls.Primitives.ToggleButton>(chipCard, e => e.Tag as string == "ChatVideoChats") is not { } chipChats)
                    return Fail("the chat chip has no video column (Quality, Duration, Chats can make videos)");
                if (chipQuality.Value != 0.5 || chipSeconds.Value != 20)
                    return Fail($"the chip's column opened at {chipQuality.Value} MP, {chipSeconds.Value} s, not the tab's 0.5 MP, 20 s");
                chipQuality.Value = 1.5;
                chipSeconds.Value = 7;
                if (_settings.VideoGen.Megapixels != 1.5 || tabQuality.Value != 1.5 || _settings.VideoGen.Seconds != 7 || seconds.Text != "7")
                    return Fail($"the chip's change didn't reach the tab: setting {_settings.VideoGen.Megapixels} MP {_settings.VideoGen.Seconds} s, tab {tabQuality.Value} MP {seconds.Text} s");
                tabQuality.Value = 1.25;
                Find<CheckBox>("VideosChats")!.IsChecked = false;
                Find<CheckBox>("VideosChats")!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                if (chipQuality.Value != 1.25 || chipChats.IsChecked != false || _settings.VideoGen.ChatsCanMakeVideos)
                    return Fail($"the tab's change didn't reach the chip: {chipQuality.Value} MP, chats {chipChats.IsChecked}");
                popup.IsOpen = false;
                (_settings.VideoGen.ChatsCanMakeVideos, _settings.VideoGen.Megapixels) = (true, 1.0);
            }
            finally { _gpuMemory = oldGpu; }

            // the token: saved, the box emptied; the previous key restored after
            var (label, before, hadHf) = (ApiKeys.Active("HF_TOKEN"), ApiKeys.Get("HF_TOKEN"), ApiKeys.Labels("HF_TOKEN").Contains("Hugging Face"));
            var box = Find<PasswordBox>("VideosToken")!;
            box.Password = "hf_test";
            await SaveVideoTokenAsync();
            var (saved, left) = (ApiKeys.Get("HF_TOKEN"), box.Password);
            if (before is not null && label is not null)
                ApiKeys.Save("HF_TOKEN", label, before);
            if (!hadHf || before is null)
                ApiKeys.Remove("HF_TOKEN", "Hugging Face");
            if (saved != "hf_test" || left.Length > 0)
                return Fail($"token: saved {(saved == "hf_test" ? "yes" : "no")}, box left {left.Length} chars");

            // a save that throws (DPAPI, the keys file) must not escape: the status shows its message
            box.Password = "hf_test";
            _videoSaveTokenForSmoke = _ => throw new IOException("keys file locked");
            try { await SaveVideoTokenAsync(); }
            catch (Exception x) { return Fail($"a token save error escaped: {x.GetType().Name}"); }
            finally { _videoSaveTokenForSmoke = null; box.Clear(); }
            if (Find<TextBlock>("VideosStatus")?.Text is not { } shown || !shown.Contains("keys file locked") || shown.Contains("hf_test"))
                return Fail($"the token save error is not in the status: \"{Find<TextBlock>("VideosStatus")?.Text}\"");

            // the gallery: a fake video and its sidecar
            Directory.CreateDirectory(VideoGen.VideosFolder);
            var mp4 = Path.Combine(VideoGen.VideosFolder, "smoke-tab.mp4");
            File.WriteAllBytes(mp4, []);
            File.WriteAllText(Path.ChangeExtension(mp4, ".json"), "{\"prompt\":\"a smoke tab cat\",\"seconds\":5}");
            RefreshVideoGallery();
            if (Find<StackPanel>("VideosGallery")?.Children.OfType<Border>().FirstOrDefault(b => b.Tag as string == mp4) is not { ToolTip: "a smoke tab cat" })
                return Fail("the gallery doesn't list the fake video with its sidecar's prompt");

            // a page's job, once saved, is on the stage and in the gallery (no click on its tile)
            var made = await EnqueueVideo(new VideoJob("a new tab cat", "", null, 5, 24, 77, "16:9", 1.0), false);
            if (_vidShown != made || _vidPlayer.Source != new Uri(made) || Find<StackPanel>("VideosGallery")?.Children.OfType<Border>().Any(b => b.Tag as string == made) != true)
                return Fail($"the new video isn't on the stage: shown \"{_vidShown}\", made \"{made}\"");
            for (var i = 0; i < 40 && VideoBusy; i++)
                await Task.Delay(50);
            if (Environment.GetEnvironmentVariable("AO_VIDEO_SCREENSHOTS") is { Length: > 0 } shots)
            {
                var (oldWidth, oldHeight) = (Width, Height);
                (Width, Height) = (1600, 1000);
                foreach (var (view, open, name) in new (FrameworkElement, Action, string)[] { (ImagesView, OpenImages, "images-tab.png"), (VideosView, OpenVideos, "videos-tab.png") })
                {
                    open();
                    view.SetResourceReference(Panel.BackgroundProperty, "AppBackground");
                    await Task.Delay(600);
                    SavePicture(view, Path.Combine(shots, name));
                }
                (Width, Height) = (oldWidth, oldHeight);
            }
            return true;
        }
        finally
        {
            _videoEngineForSmoke = null;
            Directory.Delete(models, true);
            (_settings.VideoGen.ModelsFolder, _settings.VideoGen.StartupArgsSet) = ("", false);
        }
    }

    // 9. Another PC's video (MainWindow.Share.cs) through a real loopback share server: /videos/info reports ready and the constants; the
    //    mp4's bytes come back after progress lines, and this PC keeps no copy (no new file, nothing in the gallery or on the stage, the
    //    temp folder gone); a not-ready PC answers 409 with its reason.
    private static string SmokeComfy => Path.Combine(AppSettings.DataRoot, "smoke-comfy"); // the fake ComfyUI's input and output folders

    private async Task<bool> VideoShareSmoke(FakeComfy fake)
    {
        bool Fail(string why) { Console.Error.WriteLine("video-smoke: share: " + why); return false; }
        int Files() => Directory.Exists(VideoGen.VideosFolder) ? Directory.GetFiles(VideoGen.VideosFolder).Length : 0;
        int Temps() => Directory.GetDirectories(Path.GetTempPath(), "AgentOrchestrator-share-video-*").Length;
        var (filesBefore, tempsBefore, shownBefore, tick) = (Files(), Temps(), _vidShown, ImageShare.ProgressTick);
        var gallery = SmokeFind<StackPanel>(VideosView, e => e.Tag as string == "VideosGallery")?.Children.Count;
        ImageShare.ProgressTick = TimeSpan.FromMilliseconds(20);
        using var share = new ImageShare.Server(System.Net.IPAddress.Loopback, 0, FakeComfy.FreePort(), () => "k", ServeImageShareAsync);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var at = $"http://127.0.0.1:{share.Port}";
        var (restoreSeam, restores) = (_videoRestoreForSmoke, 0);
        _videoRestoreForSmoke = chat => { restores++; return restoreSeam?.Invoke(chat) ?? Task.CompletedTask; };
        try
        {
            var info = await Task.Run(() => ImageShare.FetchVideoInfoAsync(http, at, "k", default));
            if (info is not { Ready: true, Reason: "" } || info.FixedGb != VideoGen.VramFixedGb || info.PerMpFrameGb != VideoGen.VramPerMpFrameGb || info.MaxSeconds != VideoGen.MaxSeconds)
                return Fail($"the info: {info}");
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); // a 4x2 first frame: the size comes from it
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(4, 2, 96, 96, System.Windows.Media.PixelFormats.Gray8, null, new byte[8], 4)));
            using var pngBytes = new MemoryStream();
            png.Save(pngBytes);
            // ComfyUI's own copies (FakeComfy's history and upload names): a shared render deletes both
            var comfyCopies = new[] { Path.Combine(SmokeComfy, "output", "video", "yl-video_00001_.mp4"), Path.Combine(SmokeComfy, "input", FakeComfy.UploadedName) };
            foreach (var c in comfyCopies)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(c)!);
                File.WriteAllBytes(c, [1]);
            }
            var lines = new List<ImageShare.ProgressLine>();
            fake.Pending = true;
            var making = Task.Run(() => ImageShare.GenerateVideoAsync(http, at, "k", new("a shared cat", "", 5, 24, 42, "16:9", 1.0, Convert.ToBase64String(pngBytes.ToArray()), "frame.png"), default,
                new Progress<ImageShare.ProgressLine>(l => { lock (lines) lines.Add(l); })));
            for (var i = 0; i < 100 && (VideoQueue.Count == 0 || lines.Count == 0); i++)
                await Task.Delay(50);
            var queued = VideoQueue.FirstOrDefault();
            fake.Pending = false;
            var made = await making;
            if (Convert.FromBase64String(made.Video) is var bytes && !bytes.SequenceEqual(FakeComfy.Video) || made.Seed != 42 || (made.Width, made.Height) != VideoGen.ScaledSize(4, 2, 1.0))
                return Fail($"the reply: {made.Video.Length} base64 chars, seed {made.Seed}, {made.Width}x{made.Height}");
            if (lines.Count == 0 || queued is not { OutFolder: not null })
                return Fail($"progress lines {lines.Count}, queued on this PC's queue with a temp folder {queued?.OutFolder}");
            for (var i = 0; i < 40 && VideoBusy; i++)
                await Task.Delay(50);
            var galleryAfter = SmokeFind<StackPanel>(VideosView, e => e.Tag as string == "VideosGallery")?.Children.Count;
            if (Files() != filesBefore || Temps() != tempsBefore || _vidShown != shownBefore || galleryAfter != gallery)
                return Fail($"a copy kept: files {filesBefore} -> {Files()}, temp folders {tempsBefore} -> {Temps()}, shown \"{_vidShown}\", gallery {gallery} -> {galleryAfter}");
            if (comfyCopies.Where(File.Exists).ToList() is { Count: > 0 } kept)
                return Fail("ComfyUI's copies kept: " + string.Join(", ", kept));

            // another PC's 12 s video with its split on: planned here into two shots, each rendered, and joined
            var (planned, splitWas) = (0, _settings.VideoGen.SplitShots);
            _settings.VideoGen.SplitShots = false; // the asking PC's split counts, not this PC's
            _videoSplitForSmoke = (prompt, seconds, fps) => { planned++; return Task.FromResult<IReadOnlyList<VideoShot>>([new(6, prompt + " a"), new(6, prompt + " b")]); };
            _videoJoinForSmoke = (output, fps, shots, twos, ct) => File.WriteAllBytesAsync(output, [.. shots.SelectMany(File.ReadAllBytes)], ct);
            try
            {
                var shotsBefore = fake.Prompts.Count;
                var splitMade = await Task.Run(() => ImageShare.GenerateVideoAsync(http, at, "k", new("a split cat", "", 12, 24, 3, "16:9", 1.0, Split: true, Replan: true), default));
                if (planned != 1 || fake.Prompts.Count != shotsBefore + 2 || splitMade.Video.Length == 0)
                    return Fail($"another PC's split video: plans {planned}, shot prompts {fake.Prompts.Count - shotsBefore}");
                for (var i = 0; i < 40 && VideoBusy; i++)
                    await Task.Delay(50);
                if (Files() != filesBefore || Temps() != tempsBefore)
                    return Fail($"another PC's split video kept a copy: files {filesBefore} -> {Files()}, temp folders {tempsBefore} -> {Temps()}");
            }
            finally
            {
                (_videoSplitForSmoke, _videoJoinForSmoke, _settings.VideoGen.SplitShots) = (null, null, splitWas);
            }

            int Prompts() { lock (fake.Calls) return fake.Calls.Count(c => c == "/prompt"); }
            async Task<bool> Until(Func<bool> done) { for (var i = 0; i < 100 && !done(); i++) await Task.Delay(50); return done(); }
            Task<ImageShare.VideoResult> Ask(string prompt, List<ImageShare.ProgressLine> seen, CancellationToken hangUp) => Task.Run(() => ImageShare.GenerateVideoAsync(http, at, "k",
                new(prompt, "", 5, 24, 1, "16:9", 1.0, Plan: false), hangUp, new Progress<ImageShare.ProgressLine>(l => { lock (seen) seen.Add(l); })));
            bool Saw(List<ImageShare.ProgressLine> seen, string status) { lock (seen) return seen.Any(l => l.Status == status); }
            const string Waiting = "Waiting for the video ahead…";

            // two shared videos at once (A renders, B waits): each sees its own progress
            fake.Pending = true;
            var prompts = Prompts();
            var (linesA, linesB) = (new List<ImageShare.ProgressLine>(), new List<ImageShare.ProgressLine>());
            var a = Ask("shared A", linesA, default);
            if (!await Until(() => Prompts() > prompts))
                return Fail("two at once: A never rendered");
            var b = Ask("shared B", linesB, default);
            if (!await Until(() => Saw(linesB, Waiting)) || !await Until(() => Saw(linesA, "Queued…")) || Saw(linesA, Waiting))
                return Fail($"two at once: A {string.Join(" | ", linesA.Select(l => l.Status))}; B {string.Join(" | ", linesB.Select(l => l.Status))}");
            fake.Pending = false;
            await a;
            await b;
            await Until(() => !VideoBusy);

            // a shared video restores as a chat's (Strata, Basalt or the shared model it pushed off come back) and its reply waits for
            // that restore; meanwhile the share's requests for this PC's GPU wait (ShareBeforeUpstreamAsync), and none waits once idle
            if (!ShareBeforeUpstreamAsync(Basalt.Prefix, default).IsCompleted)
                return Fail("idle: ShareBeforeUpstreamAsync waits for nothing");
            var (gate, counting) = (new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), _videoRestoreForSmoke);
            bool? restoredAsChat = null;
            _videoRestoreForSmoke = async chat => { restoredAsChat = chat; await gate.Task; await counting(chat); };
            try
            {
                var waits = Ask("waits for the restore", [], default);
                if (!await Until(() => restoredAsChat is not null))
                    return Fail("restore wait: the shared video never restored");
                await Task.Delay(300);
                var held = ShareBeforeUpstreamAsync(Basalt.Prefix, default);
                if (restoredAsChat != true || waits.IsCompleted || held.IsCompleted)
                    return Fail($"restore wait: chat {restoredAsChat}, reply before the restore {waits.IsCompleted}, share request not held {held.IsCompleted}");
                gate.SetResult();
                await waits;
                if (!await Until(() => held.IsCompleted))
                    return Fail("restore wait: the share request still held after the restore");
            }
            finally { gate.TrySetResult(); _videoRestoreForSmoke = counting; }
            await Until(() => !VideoBusy);

            // the other PC hangs up mid-render with a tab job behind it: only its job ends, the tab job renders, the restore runs, no temp folder
            var restoresBefore = restores;
            fake.Pending = true;
            prompts = Prompts();
            using (var hangUp = new CancellationTokenSource())
            {
                var gone = Ask("hung up", [], hangUp.Token);
                if (!await Until(() => Prompts() > prompts))
                    return Fail("hang-up mid-render: never rendered");
                var tab = EnqueueVideo(new VideoJob("behind the hang-up", "", null, 5, 24, 31, "16:9", 1.0), false);
                hangUp.Cancel();
                if (!await Until(() => VideoQueue.Count == 1 && VideoQueue[0].Done.Task == tab))
                    return Fail($"hang-up mid-render: queue [{string.Join(",", VideoQueue.Select(v => v.Job.Prompt))}]");
                fake.Pending = false;
                string? tabFailed = null;
                try { await tab; }
                catch (ComfyException x) { tabFailed = x.Message; }
                try { await gone; } catch (Exception) { } // the caller's own cancel
                await Until(() => !VideoBusy && Temps() == tempsBefore);
                if (tabFailed is not null || restores != restoresBefore + 1 || Temps() != tempsBefore || VideoBusy)
                    return Fail($"hang-up mid-render: tab job \"{tabFailed}\", restores {restores - restoresBefore}, temp folders {tempsBefore} -> {Temps()}, busy {VideoBusy}");
            }

            // the other PC hangs up while its job waits: it leaves the queue and nothing renders for it
            fake.Pending = true;
            prompts = Prompts();
            var ahead = EnqueueVideo(new VideoJob("ahead of the waiter", "", null, 5, 24, 32, "16:9", 1.0), false);
            if (!await Until(() => Prompts() > prompts))
                return Fail("hang-up while waiting: the job ahead never rendered");
            using (var hangUp = new CancellationTokenSource())
            {
                var waiter = Ask("hung up waiting", [], hangUp.Token);
                if (!await Until(() => VideoQueue.Count == 2))
                    return Fail("hang-up while waiting: never queued");
                hangUp.Cancel();
                var left = await Until(() => VideoQueue.Count == 1);
                fake.Pending = false;
                await ahead;
                try { await waiter; } catch (Exception) { }
                await Until(() => !VideoBusy);
                if (!left || Prompts() != prompts + 1)
                    return Fail($"hang-up while waiting: unqueued {left}, prompts {Prompts() - prompts} (1: the job ahead)");
            }

            _videoEngineForSmoke = () => null; // not ready: 409 with the reason, nothing queued
            try
            {
                var thrown = "";
                try { await Task.Run(() => ImageShare.GenerateVideoAsync(http, at, "k", new("a shared cat", "", 5, 24, 42, "16:9", 1.0), default)); }
                catch (InvalidOperationException x) { thrown = x.Message; }
                var notReady = await Task.Run(() => ImageShare.FetchVideoInfoAsync(http, at, "k", default));
                if (thrown != "The primary PC: ComfyUI isn't installed" || notReady is not { Ready: false, Reason: "ComfyUI isn't installed" } || VideoBusy)
                    return Fail($"not ready: \"{thrown}\", info {notReady}, busy {VideoBusy}");
            }
            finally { _videoEngineForSmoke = null; }
            return true;
        }
        finally
        {
            ImageShare.ProgressTick = tick;
            fake.Pending = false;
            _videoRestoreForSmoke = restoreSeam;
            if (Directory.Exists(SmokeComfy))
                Directory.Delete(SmokeComfy, true);
        }
    }

    // 10. A connected PC whose own engine isn't ready renders on the primary PC (a loopback fake): chats get generate_video only while the
    //     primary says ready, "this" keeps videos here; a chat and a page job each come back as an mp4 with its sidecar in this PC's
    //     folder, with "Primary PC: " progress, the frame sent (a JPEG at most 2048 px long), no ComfyUI start and no GPU restore; an older
//     primary's 404 reads VideoUpdate, a 413 FrameTooLarge; a failed render drops chats' generate_video until an older answer is asked again;
//     "this" counts only while both can render, and THIS PC clicked alone changes nothing.
    private async Task<bool> VideoPrimarySmoke(string engineFolder)
    {
        bool Fail(string why) { Console.Error.WriteLine("video-smoke: primary: " + why); return false; }
        var (host, key, settings, tick) = (_settings.ShareHost, Environment.GetEnvironmentVariable(ModelShare.KeyEnv), System.Text.Json.JsonSerializer.Serialize(_settings.VideoGen), ImageShare.ProgressTick);
        var (engineSeam, runnerSeam, restoreSeam) = (_videoEngineForSmoke, _videoRunnerForSmoke, _videoRestoreForSmoke);
        var (starts, restores, primaryReady, primaryDown, jobFails) = (0, 0, true, false, false);
        var models = Path.Combine(AppSettings.DataRoot, "fake-video-models");
        var asked = new List<ImageShare.VideoAsk>();
        var statuses = new List<string>();
        void Record() => statuses.Add(VideoState.Status);
        ImageShare.ProgressTick = TimeSpan.FromMilliseconds(20);
        using var primary = new ImageShare.Server(System.Net.IPAddress.Loopback, 0, FakeComfy.FreePort(), () => "k", async (r, ct) =>
        {
            if (primaryDown)
                return ImageShare.Error(500, "down for the smoke");
            if (jobFails && r.Path != ImageShare.VideoInfoPath)
                return ImageShare.Error(500, "The shot plan failed: a smoke plan");
            if (r.Path == ImageShare.VideoInfoPath)
                return new ImageShare.Response(200, ImageShare.VideoJson(new ImageShare.VideoInfo(primaryReady, primaryReady ? "" : "ComfyUI isn't installed", 24, VideoGen.VramFixedGb, VideoGen.VramPerMpFrameGb, VideoGen.MaxSeconds)));
            var ask = System.Text.Json.JsonSerializer.Deserialize<ImageShare.VideoAsk>(r.Body, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
            lock (asked)
                asked.Add(ask);
            if (ask.Prompt == "old")
                return ImageShare.Error(404, "No such path: " + ImageShare.VideoGeneratePath);
            if (ask.Prompt == "huge")
                return ImageShare.Error(413, "The body is over the cap");
            r.Progress!.Value = ImageShare.ProgressJson(0.5, "Load Diffusion Model");
            await Task.Delay(200, ct);
            return new ImageShare.Response(200, ImageShare.VideoJson(new ImageShare.VideoResult(Convert.ToBase64String(FakeComfy.Video), ask.Seed >= 0 ? ask.Seed : 77, 1344, 768)));
        });
        System.Text.Json.Nodes.JsonNode? Sidecar(string mp4) => File.Exists(Path.ChangeExtension(mp4, ".json")) ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(mp4, ".json"))) : null;
        try
        {
            (_settings.ShareHost, _primaryUrlForSmoke, _primaryVideo) = ("primary-smoke.invalid", $"http://127.0.0.1:{primary.Port}", null);
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, "k");
            (_settings.VideoGen.RenderOn, _settings.VideoGen.ChatsCanMakeVideos) = ("auto", true);
            _videoEngineForSmoke = () => null; // this PC can't render
            _videoRunnerForSmoke = () => new ComfyRunner(new HttpClient()) { StartOverride = (_, _, _, _, _) => { starts++; throw new ComfyException("ComfyUI started on this PC"); } };
            _videoRestoreForSmoke = _ => { restores++; return Task.CompletedTask; };
            await RefreshPrimaryVideoAsync();
            if (CurrentExtras().VideoGen is null || !VideoOnPrimary || VideoTotalGb() != 24)
                return Fail($"only the primary ready: chats' video {CurrentExtras().VideoGen}, on the primary {VideoOnPrimary}, card {VideoTotalGb()} GB");
            _settings.VideoGen.RenderOn = "this"; // saved, but only the primary can render: it still does
            if (!VideoSourceReady(out _) || CurrentExtras().VideoGen is null || !VideoOnPrimary)
                return Fail("\"this\" with only the primary ready: not on the primary");
            _settings.VideoGen.RenderOn = "auto";

            Directory.CreateDirectory(VideoGen.VideosFolder);
            var frame = Path.Combine(VideoGen.VideosFolder, "frame-smoke.png");
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); // 3000x2000: goes as a 2048-long JPEG
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(3000, 2000, 96, 96,
                System.Windows.Media.PixelFormats.Bgr24, null, new byte[3000 * 2000 * 3], 3000 * 3)));
            using (var file = File.Create(frame))
                png.Save(file);
            string chatMp4, pageMp4;
            VideoChanged += Record;
            try
            {
                var chat = EnqueueVideo(new VideoJob("a primary chat cat", "", null, 5, 24, -1, "16:9", 1.0), true);
                var page = EnqueueVideo(new VideoJob("a primary page cat", "blur", frame, 5, 24, 9, "16:9", 1.0), false);
                (chatMp4, pageMp4) = (await chat, await page);
            }
            catch (ComfyException x) { return Fail("a job failed: " + x.Message); }
            finally { VideoChanged -= Record; }
            if (!File.Exists(chatMp4) || !File.ReadAllBytes(chatMp4).SequenceEqual(FakeComfy.Video) || !chatMp4.EndsWith("-77.mp4") || Path.GetDirectoryName(chatMp4) != VideoGen.VideosFolder
                || Sidecar(chatMp4) is not { } cs || cs["prompt"]?.ToString() != "a primary chat cat" || cs["seed"]?.GetValue<long>() != 77 || cs["seconds"]?.GetValue<int>() != 5 || cs["fps"]?.GetValue<int>() != 24
                || VideoGen.ResultVideo(VideoGen.ChatResult(new("a primary chat cat", "", null, 5, 24, -1, "16:9", 1.0), 0, 0, chatMp4)) != chatMp4)
                return Fail($"the chat's video: {chatMp4}, sidecar {Sidecar(chatMp4)?.ToJsonString()}");
            if (!File.Exists(pageMp4) || Sidecar(pageMp4) is not { } ps || ps["negative"]?.ToString() != "blur" || ps["firstFrame"]?.ToString() != frame || ps["seed"]?.GetValue<long>() != 9 || _vidShown != pageMp4)
                return Fail($"the page's video: {pageMp4}, sidecar {Sidecar(pageMp4)?.ToJsonString()}, shown \"{_vidShown}\"");
            lock (asked)
            {
                var sent = asked.Count == 2 && asked[1].FirstFrame is { } b64 ? Convert.FromBase64String(b64) : [];
                var got = sent.Length > 2 && sent[0] == 0xFF && sent[1] == 0xD8 // a JPEG
                    ? System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(sent), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad) : null;
                if (asked.Count != 2 || asked[0].FirstFrame is not null || got is not { PixelWidth: 2048, PixelHeight: 1365 } || asked[1].FirstFrameName != "first-frame.jpg")
                    return Fail($"what the primary was sent: {asked.Count} asks, frame {got?.PixelWidth}x{got?.PixelHeight} of {sent.Length} bytes named {(asked.Count == 2 ? asked[1].FirstFrameName : "")}");
            }
            if (starts != 0 || restores != 0 || !statuses.Any(s => s.StartsWith("Primary PC: Load Diffusion Model", StringComparison.Ordinal)))
                return Fail($"ComfyUI starts {starts}, restores {restores}, statuses {string.Join(" | ", statuses.Distinct())}");

            var old = "";
            try { await EnqueueVideo(new VideoJob("old", "", null, 5, 24, 1, "16:9", 1.0), true); }
            catch (ComfyException x) { old = x.Message; }
            if (old != ImageShare.VideoUpdate)
                return Fail($"an older primary: \"{old}\"");
            await RefreshPrimaryVideoAsync(); // the failure marked the primary failed
            var huge = "";
            try { await EnqueueVideo(new VideoJob("huge", "", null, 5, 24, 1, "16:9", 1.0), true); }
            catch (ComfyException x) { huge = x.Message; }
            if (huge != ImageShare.FrameTooLarge)
                return Fail($"a 413: \"{huge}\"");

            // a video the primary fails while it is up (its shot plan): videos still render there, never on this PC
            await RefreshPrimaryVideoAsync();
            jobFails = true;
            var planFailed = "";
            try { await EnqueueVideo(new VideoJob("plan fails", "", null, 5, 24, 1, "16:9", 1.0), true); }
            catch (ComfyException x) { planFailed = x.Message; }
            jobFails = false;
            if (!planFailed.Contains("a smoke plan") || !VideoOnPrimary || !VideoSourceReady(out _))
                return Fail($"a video the primary failed: \"{planFailed}\", on the primary {VideoOnPrimary}");

            // a failed render asks the primary again; down, it is marked failed: chats lose generate_video until an answer older than
            // PrimaryVideoMaxAge is asked again
            await RefreshPrimaryVideoAsync();
            primaryDown = true;
            var down = "";
            try { await EnqueueVideo(new VideoJob("down", "", null, 5, 24, 1, "16:9", 1.0), true); }
            catch (ComfyException x) { down = x.Message; }
            if (VideoSourceReady(out _) || CurrentExtras().VideoGen is not null || _primaryVideo?.Error != down || down.Length == 0)
                return Fail($"after a failed render: ready {VideoSourceReady(out _)}, chats' video {CurrentExtras().VideoGen}, cached \"{_primaryVideo?.Error}\" vs \"{down}\"");
            primaryDown = false;
            PrimaryVideoMaxAge = TimeSpan.Zero;
            VideoSourceReady(out _); // asks again (the failure is old now)
            if (_primaryVideoFetch is { } asking)
                await asking;
            PrimaryVideoMaxAge = TimeSpan.FromSeconds(60);
            if (!VideoSourceReady(out var upWhy) || CurrentExtras().VideoGen is null)
                return Fail($"the primary back: not ready \"{upWhy}\"");

            // Render on: both PCs ready offers PRIMARY PC (this PC's engine and models are the tab smoke's fake ones); clicking sets where it renders
            foreach (var m in VideoGen.Models) // this PC's models: sparse files of the exact sizes
            {
                Directory.CreateDirectory(Path.Combine(models, m.Folder));
                using var f = new FileStream(Path.Combine(models, m.Folder, m.Name), FileMode.Create);
                DeviceIoControl(f.SafeFileHandle, 0x900C4 /* FSCTL_SET_SPARSE */, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
                f.SetLength(m.Size);
            }
            (_settings.VideoGen.EngineFolder, _settings.VideoGen.ModelsFolder, _videoEngineForSmoke) = (engineFolder, models, null);
            _settings.VideoGen.RenderOn = "auto";
            await RefreshPrimaryVideoAsync();
            RefreshVideoSetup();
            static void Click(RadioButton b) => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            if (!VideoBothReady || _vidPrimaryPc.Visibility != Visibility.Visible)
                return Fail($"both ready: PRIMARY PC radio {_vidPrimaryPc.Visibility}, both ready {VideoBothReady}, this PC \"{(VideoReady(out var why) ? "ready" : why)}\", primary {PrimaryVideoInfo?.Ready}");
            Click(_vidPrimaryPc);
            if (_settings.VideoGen.RenderOn != "primary" || !VideoOnPrimary || _vidPrimaryPc.IsChecked != true)
                return Fail($"PRIMARY PC clicked: RenderOn {_settings.VideoGen.RenderOn}, on the primary {VideoOnPrimary}, checked {_vidPrimaryPc.IsChecked}");
            Click(_vidThisPc);
            if (_settings.VideoGen.RenderOn != "this" || VideoOnPrimary || _vidThisPc.IsChecked != true)
                return Fail($"THIS PC clicked: RenderOn {_settings.VideoGen.RenderOn}, on the primary {VideoOnPrimary}, checked {_vidThisPc.IsChecked}");
            _videoEngineForSmoke = () => null; // only the primary ready: no choice offered
            _settings.VideoGen.RenderOn = "auto";
            RefreshVideoSetup();
            if (_vidPrimaryPc.Visibility == Visibility.Visible)
                return Fail("only the primary ready: the PRIMARY PC radio shows");
            Click(_vidThisPc); // the lone THIS PC pill: no choice to make
            if (_settings.VideoGen.RenderOn != "auto" || !VideoOnPrimary)
                return Fail($"only the primary ready, THIS PC clicked: RenderOn {_settings.VideoGen.RenderOn}, on the primary {VideoOnPrimary}");
            _settings.ShareHost = ""; // disconnected: the primary's card is dropped and its ready no longer counts
            PrimaryVideoDisconnected();
            if (_primaryVideo is not null || VideoSourceReady(out _) || VideoOnPrimary)
                return Fail("disconnected: the primary still counts");
            _settings.ShareHost = "primary-smoke.invalid";

            (primaryReady, _primaryVideo) = (false, null); // neither can render
            await RefreshPrimaryVideoAsync();
            if (CurrentExtras().VideoGen is not null || VideoOnPrimary || VideoSourceReady(out _))
                return Fail("neither ready: chats still get generate_video");
            return true;
        }
        finally
        {
            for (var i = 0; i < 40 && VideoBusy; i++)
                await Task.Delay(50);
            (_settings.ShareHost, _primaryUrlForSmoke, _primaryVideo, ImageShare.ProgressTick, PrimaryVideoMaxAge) = (host, null, null, tick, TimeSpan.FromSeconds(60));
            if (Directory.Exists(models))
                Directory.Delete(models, true);
            Environment.SetEnvironmentVariable(ModelShare.KeyEnv, key);
            _settings.VideoGen = System.Text.Json.JsonSerializer.Deserialize<VideoGenSettings>(settings)!;
            (_videoEngineForSmoke, _videoRunnerForSmoke, _videoRestoreForSmoke) = (engineSeam, runnerSeam, restoreSeam);
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, IntPtr inBuf, int inSize, IntPtr outBuf, int outSize, out int returned, IntPtr overlapped);
}
