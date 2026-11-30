using System.IO;
using System.Text.Json.Nodes;
using System.Windows;

namespace AgentOrchestrator;

// --run-smoke: starting a project run from Code, in the off-screen window (App.xaml.cs). No engine starts: _startProjectHook
// stands in for StartCodeProject, and the run's request is only built.
public partial class MainWindow
{
    internal async Task<bool> RunSmoke()
    {
        await Task.Delay(300); // the window's first layout
        bool Fail(string why) { Console.Error.WriteLine("run-smoke: " + why); return false; }
        var folder = Path.Combine(Path.GetTempPath(), $"AgentOrchestrator-smoke-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var (choice, pick) = (_codeChoice, _codeFolderPick);
        var (asked, started, answer) = (new List<string>(), 0, (string?)null);
        var card = new RoleCard("cw-smoke-deepseek", "Smoke DeepSeek", custom: true)
            { Config = new WorkerSetting { Id = "cw-smoke-deepseek", Title = "Smoke DeepSeek", Custom = true, Remote = new LauncherLogic.RemoteRole("https://openrouter.ai/api/v1", "deepseek/deepseek-chat", "OPENROUTER_API_KEY", "600") } };
        try
        {
            (_codeFolderPick, _codeChoice, _startProjectHook) = (() => folder, title => { asked.Add(title); return answer; }, () => started++);
            NewCodeConversation(folder, preset: false);
            if (_codeConv is null || !SameFolder(SelectedProjectPath(), _codeConv.Folder))
                return Fail("no Code conversation in the smoke folder");

            // The model's start_project asks first: Not now starts nothing, Start starts the run.
            foreach (var (reply, runs) in new[] { ("later", 0), ("start", 1) })
            {
                (asked, answer) = ([], reply);
                _codeStartRequested = true;
                CodeTurnFinished();
                if (string.Join("|", asked) != "Start the project run?" || _codeChoiceSeen.Labels != "Start|Not now" ||
                    !_codeChoiceSeen.Message.Contains(Path.GetFileName(folder)) || started != runs || _codeStartRequested)
                    return Fail($"answering {reply}: asked [{string.Join("|", asked)}] \"{_codeChoiceSeen.Message}\" [{_codeChoiceSeen.Labels}], runs {started}, expected {runs}");
            }
            // The Start project button is the user's own: it starts at once, nothing asked.
            asked = [];
            CodeStart_Click(this, new RoutedEventArgs());
            if (asked.Count != 0 || started != 2)
                return Fail($"Start project asked [{string.Join("|", asked)}], runs {started}, expected none asked and a run");

            // The conversation's worker (a custom Remote API one) leads the run; the saved Lead is unchanged.
            _cards.Add(card);
            var settingsFile = Path.Combine(AppSettings.DataRoot, "settings.json");
            _settings.Save();
            var (savedBefore, leadBefore) = (File.ReadAllText(settingsFile), CardFor("planner")!.Config.Clone());
            _codeConv.Worker = card.Role;
            var request = JsonNode.Parse(RunRequest(folder))!;
            if ((string?)request["worker"] != card.Role || (string?)request["effort"] != EffortFor(card))
                return Fail($"the run's request has worker {request["worker"]} and effort {request["effort"]}; expected {card.Role} and {EffortFor(card)}");
            if (File.ReadAllText(settingsFile) != savedBefore || System.Text.Json.JsonSerializer.Serialize(CardFor("planner")!.Config) != System.Text.Json.JsonSerializer.Serialize(leadBefore))
                return Fail("building the run's request changed the saved Lead");
            _codeConv.Worker = "planner";
            if ((string?)JsonNode.Parse(RunRequest(folder))!["worker"] != "planner")
                return Fail("a conversation with the Lead: the run's worker is not the planner");
            return true;
        }
        finally
        {
            _cards.Remove(card);
            (_codeChoice, _codeFolderPick, _startProjectHook) = (choice, pick, null);
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }
}
