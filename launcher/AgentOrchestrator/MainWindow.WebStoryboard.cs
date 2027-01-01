using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace AgentOrchestrator;

// The phone app's Storyboard page: the desktop's board itself, through its web methods (MainWindow.Storyboard.cs BoardState,
// BoardSetInputs, BoardEnqueue...), so the phone and the PC show one board. A method's problem is the route's error (409 while
// something runs, 404 for no such shot, else 400). Stills and the picture are served by index, never by a path the phone sends.
// Everything runs on the UI thread.
public partial class MainWindow
{
    private static string WebBoardFileUrl(string route, string path) => $"/api/storyboard/{route}v={File.GetLastWriteTimeUtc(path).Ticks}";

    // GET /api/storyboard.
    private (int, object) WebBoard()
    {
        var b = BoardState();
        return (200, new
        {
            idea = b.Idea, original = b.Original, look = b.Look, status = b.Status, note = b.Note,
            writer = b.Writer, writers = b.Writers.Select(w => new { id = w.Role, name = w.Name }), seconds = b.Seconds, lengths = b.Lengths,
            aspect = b.Aspect, aspects = b.Aspects, resolution = b.Resolution, resolutions = b.Resolutions,
            picture = File.Exists(b.Picture) ? new { url = WebBoardFileUrl("picture?", b.Picture), name = Path.GetFileName(b.Picture) } : null,
            writing = b.Writing, busy = b.Writing || b.Running is not null || b.Waiting.Length > 0,
            canWrite = b.CanWrite, canPaint = b.CanPaint, canSend = b.CanSend, cancel = b.Writing || b.Running is not null || b.Waiting.Length > 0,
            queue = new { running = b.Running is { } r ? new { shot = r.Shot, kind = r.Kind } : null, waiting = b.Waiting.Select(j => new { shot = j.Shot, kind = j.Kind }) },
            faces = _sbCast.Select((c, i) => new { name = c.Name, still = CastPicture(i + 1) is { } own ? WebBoardFileUrl($"face?i={i}&", own) : null, again = c.Prompt.Length > 0 && Face(i + 1) is not null }),
            shots = b.Shots.Select(x => new
            {
                index = x.Index, seconds = x.Seconds, camera = x.Camera, cameras = x.Cameras, picture = x.Prompt, action = x.Action, summary = x.Summary,
                own = x.Own, stale = x.Stale, state = x.State, at = x.At, end = x.End, still = File.Exists(x.Still) ? WebBoardFileUrl($"still?i={x.Index}&", x.Still) : null,
            }),
        });
    }

    // A board method's answer: the board read again, or its problem as the route's error.
    private (int, object) WebBoardDid(string? problem, string? note = null) => problem switch
    {
        null => (200, new { ok = true, note, board = WebBoard().Item2 }),
        "No such shot" or "No such character" => (404, new { error = problem }),
        _ when problem.Contains("locked") || problem.Contains("being written") || problem.StartsWith("Paint every still") => (409, new { error = problem }),
        _ => (400, new { error = problem }),
    };

    private static (int, object) WebBoardImage(string path) => File.Exists(path)
        ? (200, new WebServer.FileBody(path, Path.GetExtension(path).ToLowerInvariant() switch { ".jpg" or ".jpeg" => "image/jpeg", ".webp" => "image/webp", ".bmp" => "image/bmp", _ => "image/png" }, null))
        : WebNotFound;

    private (int, object) WebBoardStill(string? index) => BoardState().Shots is var shots && int.TryParse(index, out var i) && i >= 0 && i < shots.Length ? WebBoardImage(shots[i].Still) : WebNotFound;

    private (int, object) WebBoardFace(string? index) => int.TryParse(index, out var i) && CastPicture(i + 1) is { } own ? WebBoardImage(own) : WebNotFound;

    private (int, object) WebBoardPicture() => WebBoardImage(BoardState().Picture);

    private static string? WebOptional(JsonElement body, string name) => body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // A picture the phone sent as a data: URL, saved under <data>\storyboard\ and handed to use; the file goes again when use refuses it.
    private (int, object) WebBoardFromPhone(JsonElement body, Func<string, string?> use, Func<string?>? note = null)
    {
        string path;
        try
        {
            var data = WebField(body, "data");
            var bytes = Convert.FromBase64String(data.Contains(',') ? data[(data.IndexOf(',') + 1)..] : data);
            if (bytes.Length == 0)
                return (400, new { error = "That isn't a picture" });
            var ext = bytes is [0xFF, 0xD8, ..] ? ".jpg" : bytes is [(byte)'R', (byte)'I', (byte)'F', (byte)'F', ..] ? ".webp" : ".png";
            path = Path.Combine(ImageGen.ImagesFolder, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24] + ext);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }
        catch (Exception x) when (x is FormatException or IOException or UnauthorizedAccessException) { return (400, new { error = "That isn't a picture" }); }
        if (use(path) is { } problem)
        {
            try { File.Delete(path); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return WebBoardDid(problem);
        }
        return WebBoardDid(null, note?.Invoke());
    }

    // POST /api/storyboard/{action}.
    private (int, object) WebBoardPost(string action, JsonElement body)
    {
        var index = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("index", out var i) && i.TryGetInt32(out var n) ? n : -1;
        switch (action)
        {
            case "inputs": // each only when sent
                int? seconds = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("seconds", out var sec) && sec.TryGetInt32(out var sv) ? sv : null;
                return WebBoardDid(BoardSetInputs(WebOptional(body, "idea"), WebOptional(body, "original"), WebOptional(body, "writer"), seconds,
                    WebOptional(body, "aspect"), WebOptional(body, "resolution")));
            case "look": return WebBoardDid(BoardSetLook(WebField(body, "text")));
            case "edit": return WebBoardDid(BoardEditShot(index, WebField(body, "prompt")));
            case "at": return WebBoardDid(BoardSetAt(index, body.ValueKind == JsonValueKind.Object && body.TryGetProperty("at", out var at) && at.ValueKind == JsonValueKind.Number ? at.GetDouble() : -1));
            case "enqueue": return WebBoardDid(BoardEnqueue(index, WebField(body, "kind"), WebField(body, "text")));
            case "write": return WebBoardDid(BoardWrite());
            case "paint": return WebBoardDid(BoardPaintAll());
            case "cancel": return WebBoardDid(BoardCancel());
            case "send":
                var sent = BoardSend();
                return WebBoardDid(sent, sent is null ? _settings.VideoGen.Model == VideoGen.MiniMaxH3 ? "Storyboard sent: press Generate"
                    : "Sent. The stills need MiniMax H3: choose it on Video Generation before Generate" : null);
            case "picture": // the picture the video starts on ("" clears it); Aspect follows its shape
                return WebField(body, "data").Length == 0 ? WebBoardDid(BoardSetPicture("")) : WebBoardFromPhone(body, BoardSetPicture, () => BoardState().Status);
            case "face": // the user's own picture of one of the cast, or "again": theirs is painted again
                return body.ValueKind == JsonValueKind.Object && body.TryGetProperty("again", out _) ? WebBoardDid(BoardSetFace(index + 1, null)) : WebBoardFromPhone(body, path => BoardSetFace(index + 1, path));
            case "still": // the user's own picture as a shot's still
                return WebBoardFromPhone(body, path => BoardSetStill(index, path));
            default:
                return WebNotFound;
        }
    }

    // Video Generation's sent storyboard (SentStoryboard), for the phone's Videos screen: its stills by shot, the note, and the
    // settings it locks with their values (the phone sends these; WebVideoBoardRefusal refuses others). null without one.
    private object? WebVideoBoard()
    {
        if (SentStoryboard() is not { } shots)
            return null;
        var v = _settings.VideoGen;
        var locked = new Dictionary<string, object> { ["prompt"] = v.Prompt, ["seconds"] = v.Seconds, ["replan"] = v.ReplanShots, ["planner"] = ShotPlannerRole() };
        if (v.Model == VideoGen.MiniMaxH3)
            locked["model"] = v.Model;
        if (v.UsePlanner)
            locked["plan"] = true;
        if (v.UsePlanner && v.SplitShots)
            locked["split"] = true;
        return new
        {
            shots = shots.Select((s, i) => new
            {
                index = i, seconds = s.Seconds,
                still = (i == 0 ? v.FirstFrame : s.Picture) is { } p && File.Exists(p) ? $"/api/videos/boardstill?i={i}&v={File.GetLastWriteTimeUtc(p).Ticks}" : null,
            }),
            locked,
            note = v.Model != VideoGen.MiniMaxH3 ? "Choose MiniMax H3 to use these stills."
                : !v.UsePlanner || !v.SplitShots ? "Turn on the shot planner and Direct longer videos to use these stills."
                : BoardUse(),
        };
    }

    private (int, object) WebVideoBoardStill(string? index) => SentStoryboard() is { } shots && int.TryParse(index, out var i) && i >= 0 && i < shots.Count
        ? WebBoardImage(i == 0 ? _settings.VideoGen.FirstFrame : shots[i].Picture ?? "") : WebNotFound;

    // What a generate from the phone would change that the sent storyboard locks, or null: a new first frame, or a locked value sent
    // different (a value left out keeps the page's own).
    private string? WebVideoBoardRefusal(JsonElement settings, bool newFrame)
    {
        if (WebVideoBoard() is null)
            return null;
        var v = _settings.VideoGen;
        bool Differs(string name, Func<JsonElement, bool> same) => settings.TryGetProperty(name, out var x) && !same(x);
        if (newFrame || Differs("prompt", x => x.ValueKind == JsonValueKind.String && x.GetString()!.Trim() == v.Prompt.Trim())
            || Differs("seconds", x => x.ValueKind == JsonValueKind.Number && (int)x.GetDouble() == v.Seconds)
            || v.Model == VideoGen.MiniMaxH3 && Differs("model", x => x.ValueKind == JsonValueKind.String && x.GetString() == v.Model)
            || v.UsePlanner && Differs("plan", x => x.ValueKind == JsonValueKind.True)
            || v.UsePlanner && v.SplitShots && Differs("split", x => x.ValueKind == JsonValueKind.True))
            return "A storyboard is set: Reset it to change the prompt, length, first frame or model";
        return null;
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
        if (i.Status != 200 || _sbIdea.Text != "a duel in the rain" || BoardAspect != "4:3" || BoardResolution != "720p" || i.Body?["board"]?["seconds"]?.GetValue<int>() != 10 ||
            (await Send("/api/storyboard/inputs", """{"aspect":"5:4"}""")).Status != 400)
            return Fail($"inputs: {i.Status} {i.Body}");
        // a 7x3 PNG: the picture picks 21:9, and is served back
        const string wide = "iVBORw0KGgoAAAANSUhEUgAAAAcAAAADCAIAAADQoYKSAAAAEUlEQVR4nGNocFDARAwkiAIAZqASYVoVAr8AAAAASUVORK5CYII=";
        var p = await Send("/api/storyboard/picture", $$"""{"name":"mine.png","data":"data:image/png;base64,{{wide}}"}""");
        if (p.Status != 200 || p.Body?["board"]?["aspect"]?.ToString() != "21:9" || p.Body["board"]?["picture"]?["url"]?.ToString() is not { } picUrl ||
            (await Send(picUrl)).Status != 200)
            return Fail($"picture: {p.Status} {p.Body}");
        if ((await Send("/api/storyboard/picture", """{"data":"not base64!"}""")).Status != 400 || (await Send("/api/storyboard/picture", "{}")).Body?["board"]?["picture"] is not null)
            return Fail("a bad picture, or clearing it");
        // a written board (the live test's plan path): its shots, a typed prompt going stale, the refusals
        var still = Path.Combine(AppSettings.DataRoot, "storyboard-smoke.png");
        File.WriteAllBytes(still, Convert.FromBase64String(wide));
        using (var plan = JsonDocument.Parse("""{"look":"rain","video_prompt":"v","cast":[{"name":"the keeper","picture":"a keeper"},{"name":"the sailor","picture":""}],"shots":[{"seconds":5,"picture":"a","camera":"Side view","action":"x"},{"seconds":5,"picture":"b","camera":"Close-up","action":"y","people":[1]}]}"""))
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
            (await Send("/api/storyboard/enqueue", """{"index":1,"kind":"nope"}""")).Status != 400 ||
            (await Send("/api/storyboard/enqueue", """{"index":1,"kind":"camera","text":"Underwater"}""")).Status != 400 || (await Send("/api/storyboard/still?i=1")).Status != 404)
            return Fail("send unpainted, an unknown shot or change, an unpainted still");
        var when = await Send("/api/storyboard/at", """{"index":1,"at":1.5}""");
        if (when.Body?["board"]?["shots"]?[1]?["at"]?.GetValue<double>() != 1.5 || _board[1].At != 1.5 || (await Send("/api/storyboard/at", """{"index":1,"at":9}""")).Status != 400 ||
            (await Send("/api/storyboard/at", """{"index":0,"at":1}""")).Status != 400 || (await Send("/api/storyboard/at", """{"index":7,"at":1}""")).Status != 404)
            return Fail($"picture at: {when.Status} {when.Body}");
        var own = await Send("/api/storyboard/still", $$"""{"index":1,"data":"data:image/png;base64,{{wide}}"}""");
        if (own.Status != 200 || own.Body?["board"]?["shots"]?[1]?["still"] is null || (await Send("/api/storyboard/still", """{"index":1,"data":"bad!"}""")).Status != 400 ||
            (await Send("/api/storyboard/still", $$"""{"index":9,"data":"data:image/png;base64,{{wide}}"}""")).Status != 404)
            return Fail($"own still: {own.Status} {own.Body}");
        _board[1].Painted = BoardKey(_board[1]);
        _board[1].Dropped = false; // as painted: another picture of the keeper makes it stale
        var face = await Send("/api/storyboard/face", $$"""{"index":0,"data":"data:image/png;base64,{{wide}}"}""");
        if (face.Status != 200 || face.Body?["board"]?["faces"]?.AsArray() is not [{ } f0, { } f1] || f0["name"]?.ToString() != "the keeper" || f0["still"]?.ToString() is not { } faceUrl || f1["still"] is not null
            || f0["again"]?.GetValue<bool>() != true || face.Body["board"]!["shots"]?[1]?["stale"]?.GetValue<bool>() != true || (await Send(faceUrl)).Status != 200
            || (await Send("/api/storyboard/face?i=1")).Status != 404 || (await Send("/api/storyboard/face", """{"index":5,"again":true}""")).Status != 404)
            return Fail($"a character's own picture: {face.Status} {face.Body}");
        _sbCast.Clear();
        if ((await Send("/api/storyboard/cancel", "{}")).Status != 200 || (await Send("/api/storyboard/look", """{"text":"dusk"}""")).Body?["board"]?["look"]?.ToString() != "dusk")
            return Fail("cancel or look");
        _board.Clear();
        _sbShots.Children.Clear();
        MarkBoard();
        return true;
    }
}
