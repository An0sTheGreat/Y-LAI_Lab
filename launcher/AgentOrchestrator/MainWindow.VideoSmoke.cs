using System.Diagnostics;
using System.IO;
using System.Net.Http;

namespace AgentOrchestrator;

// --video-smoke: the video queue's GPU hand-off (MainWindow.VideoQueue.cs) in the off-screen window (App.xaml.cs), against FakeComfy and a
// fake engine folder: never the owner's Comfy Desktop, never a real ComfyUI. Runs on the dispatcher with awaits (no blocking waits).
public partial class MainWindow
{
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

        using var fake = new FakeComfy();
        using var http = new HttpClient();
        var clock = Stopwatch.StartNew();
        var (starts, stops, interruptedFirst) = (0, 0, false);
        var stoppedAt = TimeSpan.Zero;
        var restores = new List<(TimeSpan At, bool Chat, int Prompts)>();
        int Prompts() { lock (fake.Calls) return fake.Calls.Count(c => c == "/prompt"); }
        ComfyRunner Runner() => new(http)
        {
            StartOverride = (_, _, _, _) =>
            {
                starts++;
                return Task.FromResult(new ComfyServer($"http://127.0.0.1:{fake.Port}", true, () =>
                {
                    stops++;
                    stoppedAt = clock.Elapsed;
                    lock (fake.Calls)
                        interruptedFirst = fake.Calls.Contains("/interrupt");
                    return Task.CompletedTask;
                }));
            },
        };
        static VideoJob Job(string prompt, long seed) => new(prompt, "", null, 5, 24, seed, "16:9");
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
            _videoRunnerForSmoke = () => new ComfyRunner(http) { StartOverride = (_, _, _, _) => throw new ComfyException("bad flag\nline2") };
            var restored = restores.Count;
            var failed = await Thrown(EnqueueVideo(Job("bad", 4), true));
            if (failed != "bad flag\nline2" || !VideoState.Status.Contains("bad flag") || restores.Count != restored + 1 || !restores[^1].Chat)
                return Fail($"start failure: thrown \"{failed}\", status \"{VideoState.Status}\", restores {restores.Count - restored}, chat {restores.Count > 0 && restores[^1].Chat}");
            _videoRunnerForSmoke = Runner;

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
            Console.Error.WriteLine("video-smoke: OK");
            return true;
        }
        finally
        {
            (_videoRunnerForSmoke, _videoRestoreForSmoke, ComfyRunner.DelayOverride) = (null, null, null);
        }
    }
}
