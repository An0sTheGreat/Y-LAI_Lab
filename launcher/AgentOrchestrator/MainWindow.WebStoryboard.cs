using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace AgentOrchestrator;

// The phone app's Storyboard page: the desktop's board itself (MainWindow.Storyboard.cs), so the phone and the PC show one board.
// The routes set the page's own boxes and lists and press its own buttons or queue its own jobs; the snapshot is read from them.
// Everything runs on the UI thread. The page is built here when the phone opens it first (never shown on the PC by that).
public partial class MainWindow
{
    // The page built and its Writer list filled, as OpenStoryboard does, without showing it.
    private void WebBoardReady()
    {
        if (StoryboardView.Children.Count == 0)
            BuildStoryboardPage();
        if (_sbWriter.Items.Count > 0)
            return;
        _sbWriter.ItemsSource = ShotPlanners().Select(k => new ComboBoxItem { Tag = k.Role, Content = ChatName(k, k.Role) }).ToList();
        _sbWriter.SelectedItem = _sbWriter.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == ShotPlannerRole()) ?? _sbWriter.Items.Cast<ComboBoxItem>().FirstOrDefault();
    }

    private static string WebBoardKind(BoardJob job) => job.Change is null ? "paint" : job.Change.StartsWith(BoardShootAs, StringComparison.Ordinal) ? "camera" : "rewrite";

    private static string WebBoardFileUrl(string route, string path) => $"/api/storyboard/{route}&v={File.GetLastWriteTimeUtc(path).Ticks}";

    // GET /api/storyboard: the board as the desktop page shows it. canWrite/canPaint/canSend/cancel: its buttons.
    private (int, object) WebBoard()
    {
        WebBoardReady();
        var writer = (_sbWriter.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        return (200, new
        {
            idea = _sbIdea.Text, original = _sbOriginal.Text, look = _sbLook.Text, status = _sbStatus.Text,
            writer, writerName = BoardWriterName, writers = _sbWriter.Items.Cast<ComboBoxItem>().Select(i => new { id = (string)i.Tag, name = i.Content as string ?? "" }).ToList(),
            seconds = _sbLength.SelectedItem as int? ?? 20, lengths = BoardLengths, aspect = BoardAspect, aspects = BoardAspects,
            resolution = BoardResolution, resolutions = _sbRes.Items.Cast<string>().ToList(), cameras = BoardCameras,
            picture = File.Exists(_sbPicture) ? new { url = WebBoardFileUrl("picture?n=0", _sbPicture), name = Path.GetFileName(_sbPicture) } : null,
            pictureShape = _sbPictureShape,
            writing = _sbWriting, busy = _sbWriting || _sbJob is not null || _sbQueue.Count > 0,
            canWrite = _sbWrite.IsEnabled, canPaint = _sbPaint.IsEnabled, canSend = _sbSend.IsEnabled, cancel = _sbCancel.Visibility == System.Windows.Visibility.Visible,
            queue = new
            {
                running = _sbJob is { } j ? new { shot = j.Shot.Index, kind = WebBoardKind(j) } : null,
                waiting = _sbQueue.Select(q => new { shot = q.Shot.Index, kind = WebBoardKind(q) }).ToList(),
            },
            shots = _board.Select(s => new
            {
                index = s.Index, seconds = s.Seconds, camera = s.Camera, picture = s.Picture, action = s.Action, summary = s.Summary, own = s.Own,
                stale = BoardStale(s), failed = s.Failed, still = File.Exists(s.Still) ? WebBoardFileUrl($"still?i={s.Index}", s.Still) : null,
            }).ToList(),
        });
    }

    private (int, object) WebBoardAnswer(string? note = null) => WebBoard() is (_, var board) ? (200, new { ok = true, note, board }) : WebNotFound;

    private static (int, object) WebBoardImage(string path) => File.Exists(path)
        ? (200, new WebServer.FileBody(path, Path.GetExtension(path).ToLowerInvariant() switch { ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", ".bmp" => "image/bmp", _ => "image/png" }, null))
        : WebNotFound;

    private (int, object) WebBoardStill(string? index)
    {
        WebBoardReady();
        return int.TryParse(index, out var i) && i >= 0 && i < _board.Count ? WebBoardImage(_board[i].Still) : WebNotFound;
    }

    private (int, object) WebBoardPicture() { WebBoardReady(); return WebBoardImage(_sbPicture); }

    // POST /api/storyboard/{action}.
    private (int, object) WebBoardPost(string action, JsonElement body)
    {
        WebBoardReady();
        BoardShot? Shot() => body.ValueKind == JsonValueKind.Object && body.TryGetProperty("index", out var i) && i.TryGetInt32(out var n) && n >= 0 && n < _board.Count ? _board[n] : null;
        switch (action)
        {
            case "inputs": // the idea's boxes and lists, each only when sent
                if (body.ValueKind != JsonValueKind.Object)
                    return (400, new { error = "Not a board" });
                if (body.TryGetProperty("idea", out _))
                    _sbIdea.Text = WebField(body, "idea");
                if (body.TryGetProperty("original", out _))
                    _sbOriginal.Text = WebField(body, "original");
                if (_sbWriter.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == WebField(body, "writer")) is { } writer)
                    _sbWriter.SelectedItem = writer;
                if (body.TryGetProperty("seconds", out var sec) && sec.TryGetInt32(out var seconds) && BoardLengths.Contains(seconds))
                    _sbLength.SelectedItem = seconds;
                if (BoardAspects.Contains(WebField(body, "aspect")))
                    _sbAspect.SelectedItem = WebField(body, "aspect");
                if (_sbRes.Items.Cast<string>().Contains(WebField(body, "resolution")))
                    _sbRes.SelectedItem = WebField(body, "resolution");
                MarkBoard();
                return WebBoardAnswer();
            case "look":
                _sbLook.Text = WebField(body, "text");
                return WebBoardAnswer();
            case "edit": // a shot's picture prompt typed: the still goes stale (its TextChanged)
                if (Shot() is not { Text: { } text })
                    return WebNotFound;
                text.Text = WebField(body, "prompt");
                return WebBoardAnswer();
            case "picture": // the picture the video starts on, sent as a data: URL ("" clears it); Aspect follows its shape
                if (WebField(body, "data") is not { Length: > 0 } data)
                {
                    SetBoardPicture("");
                    return WebBoardAnswer();
                }
                string path;
                try
                {
                    var bytes = Convert.FromBase64String(data.Contains(',') ? data[(data.IndexOf(',') + 1)..] : data);
                    var ext = bytes is [0xFF, 0xD8, ..] ? ".jpg" : bytes is [(byte)'R', (byte)'I', (byte)'F', (byte)'F', ..] ? ".webp" : ".png";
                    path = Path.Combine(AppSettings.DataRoot, "storyboard", $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24] + ext);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(path, bytes);
                }
                catch (Exception x) when (x is FormatException or IOException or UnauthorizedAccessException) { return (400, new { error = "That isn't a picture" }); }
                SetBoardPicture(path);
                if (_sbPictureShape.Length == 0)
                {
                    SetBoardPicture("");
                    return (400, new { error = "That isn't a picture" });
                }
                return WebBoardAnswer(_sbStatus.Text);
            case "write":
                if (_sbIdea.Text.Trim().Length == 0)
                    return (400, new { error = "Say what should happen first" });
                if (!_sbWrite.IsEnabled)
                    return (409, new { error = "Writing again replaces every shot: wait for the queue or cancel it" });
                Forget(WriteBoardAsync());
                return WebBoardAnswer();
            case "paint":
                if (!_sbPaint.IsEnabled)
                    return (409, new { error = "Write the shots first" });
                _sbPaint.RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent)); // the page's own Paint the stills
                return WebBoardAnswer();
            case "enqueue": // a shot's Repaint (a new seed, as the desktop's), a picked camera or a typed change
                if (Shot() is not { } s || s.Own)
                    return WebNotFound;
                if (_sbWriting)
                    return (409, new { error = "Wait for the writer to finish" });
                var change = WebField(body, "text").Trim();
                switch (WebField(body, "kind"))
                {
                    case "paint": QueueBoard(new BoardJob(s, null, Random.Shared.Next())); break;
                    case "camera" when s.CameraBox!.Items.Cast<string>().Contains(change):
                        s.CameraBox.SelectedItem = change; // its SelectionChanged queues the rewrite
                        if (!_sbQueue.Any(j => j.Shot == s && j.Change == BoardShootAs + change) && _sbJob?.Change != BoardShootAs + change)
                            QueueBoard(new BoardJob(s, BoardShootAs + change, _sbSeed)); // the list already showed it
                        break;
                    case "rewrite" when change.Length > 0: QueueBoard(new BoardJob(s, change, _sbSeed)); break;
                    default: return (400, new { error = "Unknown change" });
                }
                return WebBoardAnswer();
            case "cancel":
                CancelBoard();
                return WebBoardAnswer();
            case "send":
                if (!_sbSend.IsEnabled)
                    return (409, new { error = "Paint every still first" });
                SendBoard();
                return WebBoardAnswer(_settings.VideoGen.Model == VideoGen.MiniMaxH3 ? "Storyboard sent: press Generate"
                    : "Sent. The stills need MiniMax H3: choose it on Video Generation before Generate");
            default:
                return WebNotFound;
        }
    }

    // --webapp-smoke: the routes on a board shown from a plan (no writer, no GPU): the snapshot, the inputs, a picture picking its
    // Aspect, a shot's prompt going stale, the refusals (empty idea, Send unpainted, unknown shot), Cancel, and a still's bytes.
    private async Task<bool> WebStoryboardSmoke(int port)
    {
        static bool Fail(string what) { Console.Error.WriteLine($"webapp-smoke: storyboard: {what}"); return false; }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        async Task<(int Status, System.Text.Json.Nodes.JsonNode? Body)> Send(string path, string? json = null)
        {
            using var request = new HttpRequestMessage(json is null ? HttpMethod.Get : HttpMethod.Post, $"http://127.0.0.1:{port}{path}")
                { Content = json is null ? null : new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
            request.Headers.Add("Tailscale-User-Login", "smoke@example.com");
            using var response = await http.SendAsync(request);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            return ((int)response.StatusCode, response.Content.Headers.ContentType?.MediaType == "application/json" && bytes.Length > 0 ? System.Text.Json.Nodes.JsonNode.Parse(bytes) : null);
        }
        var b = await Send("/api/storyboard");
        if (b.Status != 200 || b.Body?["shots"]?.AsArray().Count != 0 || b.Body["aspects"]?.AsArray().Count != 8 || b.Body["canWrite"] is null || b.Body["writers"] is not System.Text.Json.Nodes.JsonArray)
            return Fail($"empty board: {b.Status} {b.Body}");
        if ((await Send("/api/storyboard/write", "{}")).Status != 400)
            return Fail("write with no idea was not refused");
        var i = await Send("/api/storyboard/inputs", """{"idea":"a duel in the rain","seconds":10,"aspect":"4:3","resolution":"720p"}""");
        if (i.Status != 200 || _sbIdea.Text != "a duel in the rain" || BoardAspect != "4:3" || BoardResolution != "720p" || i.Body?["board"]?["seconds"]?.GetValue<int>() != 10)
            return Fail($"inputs: {i.Status} {i.Body}");
        // a 7x3 PNG: the picture picks 21:9, and is served back
        const string wide = "iVBORw0KGgoAAAANSUhEUgAAAAcAAAADCAIAAADQoYKSAAAAEUlEQVR4nGNocFDARAwkiAIAZqASYVoVAr8AAAAASUVORK5CYII=";
        var p = await Send("/api/storyboard/picture", $$"""{"name":"mine.png","data":"data:image/png;base64,{{wide}}"}""");
        if (p.Status != 200 || p.Body?["board"]?["pictureShape"]?.ToString() != "21:9" || p.Body["board"]?["picture"]?["url"]?.ToString() is not { } picUrl ||
            (await Send(picUrl)).Status != 200)
            return Fail($"picture: {p.Status} {p.Body}");
        if ((await Send("/api/storyboard/picture", """{"data":"not base64!"}""")).Status != 400 || (await Send("/api/storyboard/picture", "{}")).Body?["board"]?["picture"] is not null)
            return Fail("a bad picture, or clearing it");
        // a written board (the live test's plan path): its shots, a typed prompt going stale, the refusals
        var still = Path.Combine(AppSettings.DataRoot, "storyboard-smoke.png");
        File.WriteAllBytes(still, Convert.FromBase64String(wide));
        using (var plan = JsonDocument.Parse("""{"look":"rain","video_prompt":"v","shots":[{"seconds":5,"picture":"a","camera":"Side view","action":"x"},{"seconds":5,"picture":"b","camera":"Close-up","action":"y"}]}"""))
            ShowBoard(plan.RootElement, "");
        (_board[0].Still, _board[0].Painted) = (still, BoardKey(_board[0]));
        ShowBoardPage();
        MarkBoard();
        var w = await Send("/api/storyboard");
        if (w.Body?["shots"]?.AsArray() is not [{ } s0, { } s1] || s0["still"]?.ToString() is not { } stillUrl || s1["still"] is not null || s0["stale"]?.GetValue<bool>() != false ||
            w.Body["canSend"]?.GetValue<bool>() != false || w.Body["look"]?.ToString() != "rain" || (await Send(stillUrl)).Status != 200)
            return Fail($"a written board: {w.Body}");
        var e = await Send("/api/storyboard/edit", """{"index":0,"prompt":"a, wider"}""");
        if (e.Body?["board"]?["shots"]?[0]?["stale"]?.GetValue<bool>() != true || _board[0].Picture != "a, wider")
            return Fail($"edit: {e.Body}");
        if ((await Send("/api/storyboard/send", "{}")).Status != 409 || (await Send("/api/storyboard/enqueue", """{"index":7,"kind":"paint"}""")).Status != 404 ||
            (await Send("/api/storyboard/enqueue", """{"index":1,"kind":"nope"}""")).Status != 400 || (await Send("/api/storyboard/still?i=1")).Status != 404)
            return Fail("send unpainted, an unknown shot or change, an unpainted still");
        if ((await Send("/api/storyboard/cancel", "{}")).Status != 200 || (await Send("/api/storyboard/look", """{"text":"dusk"}""")).Body?["board"]?["look"]?.ToString() != "dusk")
            return Fail("cancel or look");
        _board.Clear();
        _sbShots.Children.Clear();
        MarkBoard();
        return true;
    }
}
