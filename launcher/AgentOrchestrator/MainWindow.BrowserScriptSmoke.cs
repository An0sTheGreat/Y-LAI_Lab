using System.IO;

namespace AgentOrchestrator;

// --browser-script-smoke: the model's browser 'script' action on a local page (MainWindow.Browser.cs ScriptAsync): a field's
// value, an awaited promise, a thrown error, and the once-per-site approval under command permissions other than Allow All.
public partial class MainWindow
{
    internal async Task<bool> BrowserScriptSmoke()
    {
        var page = Path.Combine(AppSettings.DataRoot, "smoke-script.html");
        File.WriteAllText(page, "<input id=d value=\"10/21/2026\">");
        var (permissions, choice) = (_settings.CommandPermissions, _codeChoice);
        try
        {
            await BrowserAnswerAsync("open", new Uri(page).AbsoluteUri, true, 0, "");
            async Task<string> Run(string code) => (await BrowserAnswerAsync("script", "", false, 0, "", null, code)).Result;
            _settings.CommandPermissions = "all";
            var value = await Run("document.getElementById('d').value");
            var promised = await Run("await new Promise(r => setTimeout(() => r(42), 50))");
            var thrown = await Run("throw new Error('boom')");
            if (!value.EndsWith("SCRIPT RESULT:\n\"10/21/2026\"") || !promised.EndsWith("SCRIPT RESULT:\n42") || !thrown.StartsWith("ERROR: Error: boom"))
                return Fail($"script results: {value} | {promised} | {thrown}");
            _settings.CommandPermissions = "ask";
            var (asked, answer) = (0, "deny");
            _codeChoice = title => { asked += title == "Allow scripts on this site?" ? 1 : 100; return answer; };
            var denied = await Run("1 + 1");
            answer = "allow";
            var allowed = await Run("1 + 1");
            var again = await Run("2 + 2");
            if (!denied.StartsWith("ERROR: the user declined scripts on file") || !allowed.EndsWith("SCRIPT RESULT:\n2") || !again.EndsWith("SCRIPT RESULT:\n4") || asked != 2)
                return Fail($"script approval: asked {asked}: {denied} | {allowed} | {again}");
            return true;
        }
        finally
        {
            (_settings.CommandPermissions, _codeChoice) = (permissions, choice);
            File.Delete(page);
        }

        static bool Fail(string why)
        {
            Console.Error.WriteLine("browser-script-smoke: " + why);
            return false;
        }
    }
}
