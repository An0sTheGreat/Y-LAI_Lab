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
            (status, json) = await Call("POST", "/api/composer", new { imageGen = new { autoAspect = true, autoShortSide = 720 } });
            if (status != 200 || !_settings.ChatImage.AutoAspect || _settings.ChatImage.AutoShortSide != 720 || !json.Contains("\"autoShortSide\":720") || !json.Contains("\"label\":\"4K\""))
                return "Auto Aspect: " + status + " " + json;
            if ((await Call("POST", "/api/composer", new { imageGen = new { autoShortSide = 999 } })).Status != 400 || _settings.ChatImage.AutoShortSide != 720)
                return "a resolution not in the list was taken";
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
            if (!_webTurn.TryGetValue("smoke-turn", out var kept) || kept.Count != 1)
                return "the turn's events were not kept";
            PublishWebEvent("smoke-turn", """{"e":"saved"}""");
            if (_webTurn.ContainsKey("smoke-turn"))
                return "the turn's events outlived its save";
            return null;
        }
        finally
        {
            (_settings.FavoriteSkills, _settings.SlashFavoritesOnly, _settings.ChatImage.AutoAspect, _settings.ChatImage.AutoShortSide) = (favorites, favoritesOnly, auto, shortSide);
            _settings.Save();
        }
    }
}
