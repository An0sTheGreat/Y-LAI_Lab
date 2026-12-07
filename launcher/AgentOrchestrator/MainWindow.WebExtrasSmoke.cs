using System.IO;
using System.Text.Json;

namespace AgentOrchestrator;

// --webapp-smoke: the phone's skill stars (POST /api/skills/favorite), the / list's Show Favorites and the chat's Auto Aspect
// (POST /api/composer), each saved as the desktop saves it.
public partial class MainWindow
{
    internal async Task<string?> WebExtrasSmoke()
    {
        async Task<(int Status, string Json)> Call(string method, string path, object? body = null)
        {
            var (status, result) = await WebApi(method, path, new Dictionary<string, string>(), body is null ? [] : JsonSerializer.SerializeToUtf8Bytes(body), "application/json", null);
            return (status, JsonSerializer.Serialize(result));
        }
        var (favorites, favoritesOnly, auto, shortSide) = (_settings.FavoriteSkills.ToList(), _settings.SlashFavoritesOnly, _settings.ChatImage.AutoAspect, _settings.ChatImage.AutoShortSide);
        try
        {
            if (AllSkills().FirstOrDefault() is { } skill)
            {
                var key = Path.GetFileName(skill.Folder);
                if ((await Call("POST", "/api/skills/favorite", new { key, on = true })).Status != 200 || !IsFavoriteSkill(skill.Name)
                    || !(await Call("GET", "/api/skills")).Json.Contains("\"favorite\":true"))
                    return "starring a skill";
                if ((await Call("POST", "/api/skills/favorite", new { key, on = false })).Status != 200 || IsFavoriteSkill(skill.Name))
                    return "unstarring a skill";
                if ((await Call("POST", "/api/skills/favorite", new { key = "no-such-skill", on = true })).Status != 404)
                    return "starring an unknown skill";
            }
            var (status, json) = await Call("POST", "/api/composer", new { favoritesOnly = true });
            if (status != 200 || !_settings.SlashFavoritesOnly || !json.Contains("\"favoritesOnly\":true"))
                return "Show Favorites: " + status + " " + json;
            if (!json.Contains("\"id\":\"images\"") || !json.Contains("\"purpose\":")) // the options sheet's Purpose: the purposes and each worker's
                return "the composer's purposes: " + json;
            (status, json) = await Call("POST", "/api/composer", new { imageGen = new { autoAspect = true, autoShortSide = 720 } });
            if (status != 200 || !_settings.ChatImage.AutoAspect || _settings.ChatImage.AutoShortSide != 720 || !json.Contains("\"autoShortSide\":720") || !json.Contains("\"label\":\"4K\""))
                return "Auto Aspect: " + status + " " + json;
            if ((await Call("POST", "/api/composer", new { imageGen = new { autoShortSide = 999 } })).Status != 400 || _settings.ChatImage.AutoShortSide != 720)
                return "a resolution not in the list was taken";
            // the chat's smaller copy of a picture (/api/file?w=): a JPEG that wide when the picture is wider, else the file itself
            var big = Path.Combine(AppSettings.DataRoot, "images", "smoke-wide.png");
            Directory.CreateDirectory(Path.GetDirectoryName(big)!);
            var pixels = System.Windows.Media.Imaging.BitmapSource.Create(1600, 900, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, new byte[1600 * 900 * 4], 1600 * 4);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(pixels));
            using (var file = File.Create(big))
                png.Save(file);
            static (string Type, int Width) Served((int, object) r) => r.Item2 is WebServer.Response { } res
                ? (res.Type, System.Windows.Media.Imaging.BitmapDecoder.Create(new MemoryStream(res.Body), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0].PixelWidth) : ("", 0);
            if (Served(WebFile(big, 640)) is not ("image/jpeg", 640) || Served(WebFile(big)) is not ("image/png", 1600) || Served(WebFile(big, 2048)) is not ("image/png", 1600))
                return $"the chat's smaller picture: {Served(WebFile(big, 640))}, {Served(WebFile(big))}, {Served(WebFile(big, 2048))}";
            // a picture a reply named outside the app's folders: kept in chatpictures, which the phone loads; the original it can't
            var outside = Path.Combine(Path.GetTempPath(), $"ao-smoke-chart-{Guid.NewGuid():N}.png");
            File.Move(big, outside);
            var keptChart = System.Text.RegularExpressions.Regex.Match(ChatPictures.Keep($"Chart saved: `{outside}`", ChatPictures.Folder, ChatPictures.OwnFolders.Select(f => Path.Combine(AppSettings.DataRoot, f))), @"\]\((.+)\)$").Groups[1].Value;
            if (Served(WebFile(outside)).Width != 0 || !keptChart.StartsWith(ChatPictures.Folder) || Served(WebFile(keptChart)) is not ("image/png", 1600))
                return $"a reply's kept picture: [{keptChart}] served {Served(WebFile(keptChart))}";
            File.Delete(outside);
            File.Delete(keptChart);
            // Research: on turns Search on too, as the PC's chip
            var (research, search) = (_settings.UseResearch, _settings.UseSearch);
            await Call("POST", "/api/composer", new { search = false, research = false });
            (status, json) = await Call("POST", "/api/composer", new { research = true });
            var researchOk = status == 200 && _settings.UseResearch && _settings.UseSearch && json.Contains("\"research\":true");
            await Call("POST", "/api/composer", new { search, research });
            if (!researchOk)
                return "Research: " + status + " " + json;
            // the running turn's events are kept for a hello mid-turn, and dropped once the turn is saved
            KeepWebEvent("smoke-turn", """{"e":"delta","kind":"thinking","text":"hm"}""");
            if (!_webTurn.TryGetValue("smoke-turn", out var kept) || kept.All().Count != 1)
                return "the turn's events were not kept";
            // a long turn: its thousands of thinking deltas kept as one (a phone opened mid-turn gets all of it), a call's streaming
            // arguments not at all
            for (var i = 0; i < 25000; i++)
                KeepWebEvent("smoke-long", """{"e":"delta","role":"planner","kind":"thinking","text":"ab"}""");
            KeepWebEvent("smoke-long", """{"e":"delta","role":"planner","kind":"tool","text":"{\"pa"}""");
            KeepWebEvent("smoke-long", """{"e":"tool","name":"read_file","result":"x"}""");
            var longTurn = _webTurn.TryGetValue("smoke-long", out var lt) ? lt.All() : [];
            if (longTurn.Count != 2 || System.Text.Json.Nodes.JsonNode.Parse(longTurn[0])?["text"]?.ToString().Length != 50000 || System.Text.Json.Nodes.JsonNode.Parse(longTurn[1])?["e"]?.ToString() != "tool")
                return $"a long turn's kept events: {longTurn.Count}, the first {(longTurn.Count > 0 ? longTurn[0].Length : 0)} characters";
            PublishWebEvent("smoke-long", """{"e":"saved"}""");
            PublishWebEvent("smoke-turn", """{"e":"saved"}""");
            if (_webTurn.ContainsKey("smoke-turn"))
                return "the turn's events outlived its save";
            // Send now on a queued message: listed with the conversation; with no reply running it stays queued (409), a gone one is 404
            if (_chatConv is { } open && !_chatBusy)
            {
                var queued = new QueuedMessage("smoke queued", []);
                _chatQueue.Add(queued);
                try
                {
                    var steer = "/api/conversation/" + open.Id + "/steer";
                    json = JsonSerializer.Serialize(WebQueue(open.Id)); // what state, hello and the conversation carry
                    if (!json.StartsWith("[{\"text\":\"smoke queued\"") || !json.Contains("\"canSteer\":false"))
                        return "the queue the phone gets: " + json;
                    if ((await Call("POST", steer, new { index = 0 })).Status != 409 || !_chatQueue.Contains(queued))
                        return "Send now with no reply running";
                    if ((await Call("POST", steer, new { index = 99 })).Status != 404)
                        return "Send now on a message no longer queued";
                }
                finally { _chatQueue.Remove(queued); }
            }
            return null;
        }
        finally
        {
            (_settings.FavoriteSkills, _settings.SlashFavoritesOnly, _settings.ChatImage.AutoAspect, _settings.ChatImage.AutoShortSide) = (favorites, favoritesOnly, auto, shortSide);
            _settings.Save();
        }
    }
}
