using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentOrchestrator;

// A film from one prompt: Generate on a MiniMax H3 video with "Direct longer videos" on works the Storyboard tab by itself. The shot
// planner writes the scene from the prompt and the first frame, the Images page's model paints each shot's picture, the planner looks
// at each one and a faulty one is painted again, and the scene goes to the queue (VideoGen.FilmsFolder). The board stays on the
// Storyboard tab, to change and send; the one that was there comes back with a button.
public partial class MainWindow
{
    private Func<BoardShot, (IReadOnlyList<string> Faults, string Fix)>? _boardCheckForSmoke; // --video-smoke: a look at the pictures without a model
    private const string LookAtThis = "Look at this one: "; // a note with the faults a picture still has
    private const int StillRepaints = 2; // times a picture with a serious fault is painted again
    private readonly SemaphoreSlim _filmGate = new(1, 1);
    private bool _filmForChat; // for the chat turn that waits on it: its own model is off the GPU already, so the writer needn't wait for the turn's end
    private bool _filming; // the board is being made by itself: its buttons wait
    private string BoardBefore => _sbFile + ".before"; // the storyboard a film took the place of

    // Why a video can't be directed on this PC, null when it can.
    private string? FilmRefusal() => _videoSplitForSmoke is not null ? "a smoke test"
        : !H3ReferenceInstalled() ? "MiniMax H3's reference build isn't installed"
        : ImageGen.ChatModel(_settings.ImageGen) is null ? "no image model is chosen on the Images page" : null;

    // A chat's video is directed too: on this PC, by the same switches as the tab's.
    private bool ChatsFilm => _settings.VideoGen is { Model: VideoGen.MiniMaxH3, UsePlanner: true, SplitShots: true } && !VideoOnPrimary && FilmRefusal() is null;

    // job's storyboard, written, painted, checked and kept in FilmsFolder for its prompt; the job with its first frame.
    private async Task<VideoJob> FilmAsync(VideoJob job, bool forChat, CancellationToken ct)
    {
        void Show() => SetVideoState(0, "Storyboard: " + _sbStatus.Text);
        _plans++; // busy from here to the queue
        var (gated, made) = (false, false);
        try
        {
            SetVideoState(0, "Waiting for the film ahead…");
            await _filmGate.WaitAsync(ct);
            gated = true;
            EnsureBoard();
            while (_sbWriting || _sbPumping)
                await Task.Delay(250, ct);
            (_filming, _filmForChat, _sbStopped) = (true, forChat, false);
            StoryboardChanged += Show;
            using var stop = ct.Register(() => Dispatcher.BeginInvoke(CancelBoard));
            KeepBoardBefore();
            (_sbIdea.Text, _sbOriginal.Text) = (job.Prompt, "");
            SetBoardPicture(job.FirstFrame ?? "");
            if (_sbPictureShape.Length == 0 && BoardAspects.Contains(job.Aspect))
                _sbAspect.SelectedItem = job.Aspect;
            FillBoardWriters();
            _sbWriter.SelectedItem = _sbWriter.Items.Cast<System.Windows.Controls.ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == ShotPlannerRole()) ?? _sbWriter.SelectedItem;
            SetBoardLength(job.Seconds);
            _filmBoard = true;
            if (await WriteBoardAsync() is { } unwritten)
                throw _sbStopped ? new OperationCanceledException() : new ComfyException(unwritten);
            await PaintCheckedAsync([.. _board.Where(s => !s.Own)], ct);
            if (_board.FirstOrDefault(s => !File.Exists(s.Still)) is { } bare)
                throw new ComfyException($"{BoardName(bare)}: {(bare.Failed.Length > 0 ? bare.Failed : "its picture wasn't painted")}");
            SaveBoard(VideoGen.FilmsFolder, job.Prompt, job.FirstFrame is { Length: > 0 } own ? own : job.Aspect);
            _sbStatus.Text = "Filmed from the Video tab. Change a shot here and send it to film it again.";
            made = true;
            return job with { FirstFrame = _board[0].Still };
        }
        catch (OperationCanceledException)
        {
            SetVideoState(0, "Cancelled");
            throw new ComfyException("The video was cancelled.");
        }
        catch (ComfyException x)
        {
            VideoError = "The storyboard failed: " + x.Message;
            SetVideoState(0, VideoError);
            throw new ComfyException(VideoError);
        }
        finally
        {
            StoryboardChanged -= Show;
            _filming = _filmForChat = false;
            _plans--;
            if (gated)
                _filmGate.Release();
            MarkBoard();
            VideoChanged?.Invoke();
            if (forChat && !made) // no video follows to give the chat its model back
                Forget(RestoreAfterImageAsync(chat: true));
        }
    }

    // Paints these shots' pictures and has the writer's model look at each: one with a serious fault is painted again from its
    // description as reworded to mend it, at most StillRepaints times, and the try with the fewest faults stays. A shot whose words changed meanwhile (a Rewrite, or
    // typed) starts over from them. Throws OperationCanceledException once Cancel was pressed.
    private async Task PaintCheckedAsync(IReadOnlyList<BoardShot> shots, CancellationToken ct)
    {
        var todo = shots.ToList();
        var words = todo.ToDictionary(s => s, s => s.Picture);
        var given = new Dictionary<BoardShot, string>(words); // as last asked for here
        var best = new Dictionary<BoardShot, (string Still, string Words, IReadOnlyList<string> Faults)>();
        try
        {
            for (var round = 0; todo.Count > 0; round++)
            {
                foreach (var s in todo)
                {
                    s.Try = round;
                    QueueBoard(new BoardJob(s, null, _sbSeed + round));
                }
                while (_sbPumping)
                    await Task.Delay(250, ct);
                if (_sbStopped)
                    throw new OperationCanceledException();
                var painted = todo.Where(s => s.Failed.Length == 0 && File.Exists(s.Still)).ToList();
                var asked = painted.Where(s => s.Picture == given[s]).ToList();
                var said = await CheckStillsAsync(asked);
                if (said.Count == 0 && best.Count > 0 && !_sbStopped) // it could look at the round before: once more
                    said = await CheckStillsAsync(asked);
                if (_sbStopped)
                    throw new OperationCanceledException();
                todo = [];
                foreach (var s in painted)
                {
                    if (s.Picture != given[s])
                    {
                        words[s] = given[s] = s.Picture;
                        best.Remove(s);
                        if (round < StillRepaints)
                            todo.Add(s);
                        continue;
                    }
                    var (faults, fix) = said.GetValueOrDefault(s, ([], ""));
                    if (!best.TryGetValue(s, out var b) || said.ContainsKey(s) && faults.Count < b.Faults.Count) // one nobody looked at doesn't take the place of one with known faults
                        best[s] = (s.Still, s.Picture, faults);
                    if (faults.Count == 0 || round == StillRepaints)
                        continue;
                    Log($"Storyboard: {BoardName(s)} is painted again: {string.Join("; ", faults)}");
                    s.Text!.Text = given[s] = fix.Length > 0 ? fix : words[s];
                    todo.Add(s);
                }
            }
        }
        finally // cancelled too: each keeps its best picture, with the words that one was painted from
        {
            foreach (var (s, b) in best)
            {
                if (s.Picture != given[s])
                    continue; // its words were changed meanwhile
                s.Text!.Text = b.Words;
                (s.Still, s.Painted) = (b.Still, BoardKey(s));
                s.Note = b.Faults.Count > 0 ? LookAtThis + string.Join("; ", b.Faults) : s.Note;
                LoadStill(s);
            }
            foreach (var s in shots)
                s.Try = 0;
            MarkBoard();
        }
    }

    // What is seriously wrong with these shots' pictures, and their description reworded to mend it, as the writer's model sees them; nothing for a writer that
    // can't see, or whose look failed: the pictures stand.
    private async Task<Dictionary<BoardShot, (IReadOnlyList<string> Faults, string Fix)>> CheckStillsAsync(IReadOnlyList<BoardShot> shots)
    {
        var found = new Dictionary<BoardShot, (IReadOnlyList<string>, string)>();
        if (shots.Count == 0 || _sbPlan is null)
            return found;
        using var cts = new CancellationTokenSource();
        (_sbCts, _sbWriting) = (cts, true);
        MarkBoard();
        try
        {
            if (_boardCheckForSmoke is { } seam)
                return shots.ToDictionary(s => s, seam);
            var (still, cast) = (_board[0].Still, new JsonArray());
            for (var k = 1; k <= _sbCast.Count; k++)
                cast.Add(CastPicture(k) is { } face ? ChatCopy(face).DataUrl : "");
            var made = await AskBoardAsync(new JsonObject { ["check"] = new JsonObject
            {
                ["plan"] = _sbPlan.DeepClone(), ["cast"] = cast, ["first"] = File.Exists(still) ? ChatCopy(still).DataUrl : null,
                ["pictures"] = new JsonArray([.. shots.Select(s => new JsonObject { ["index"] = s.Index, ["words"] = s.Picture, ["picture"] = ChatCopy(s.Still).DataUrl })]),
            } }, cts.Token);
            if (Str(made, "blind") is { Length: > 0 } blind)
                Log($"Storyboard: the pictures weren't checked: {blind}");
            foreach (var check in made.GetProperty("checks").EnumerateArray())
                if (shots.FirstOrDefault(s => s.Index == check.GetProperty("index").GetInt32()) is { } s)
                    found[s] = ([.. check.GetProperty("faults").EnumerateArray().Select(f => f.GetString()!)], Str(check, "fix"));
        }
        catch (OperationCanceledException) { _sbStopped = true; }
        catch (Exception x) when (x is ComfyException or IOException or JsonException or InvalidOperationException or KeyNotFoundException or System.ComponentModel.Win32Exception)
        {
            Log($"Storyboard: the pictures weren't checked: {x.Message}");
        }
        finally
        {
            (_sbCts, _sbWriting) = (null, false);
            MarkBoard();
        }
        return found;
    }

    private bool _filmBoard; // the board was made by a film: the next film takes its place without keeping it

    // The user's own storyboard, kept aside before a film takes the tab.
    private void KeepBoardBefore()
    {
        if (_filmBoard || _board.Count == 0)
            return;
        SaveBoardState();
        try { File.Copy(_sbFile, BoardBefore, overwrite: true); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { throw new ComfyException("the storyboard you had couldn't be kept: " + x.Message); }
        _sbBack.Visibility = System.Windows.Visibility.Visible;
    }

    // "Back to my storyboard": the board kept above, in place of the film's.
    private void BringBoardBack()
    {
        if (_filming || _sbWriting || _sbPumping)
        {
            BoardToast("The film is still being made");
            return;
        }
        try { File.Move(BoardBefore, _sbFile, overwrite: true); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            BoardToast("It couldn't be brought back: " + x.Message);
            return;
        }
        _board.Clear();
        _sbShots.Children.Clear();
        LoadBoardState();
    }
}
