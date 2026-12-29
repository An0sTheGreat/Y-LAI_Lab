using System.IO;
using System.Windows;

namespace AgentOrchestrator;

// --multi-reply-smoke: replies through a stand-in engine (an orchestrator.py that prints events), checked per chat.
// M0: one chat, one reply in Single mode: the view and the saved history hold it, and nothing is left busy afterwards.
public partial class MainWindow
{
    internal async Task<bool> MultiReplySmoke()
    {
        static bool Fail(string check, string why) { Console.Error.WriteLine($"multi-reply-smoke: {check}: {why}"); return false; }
        var (root, project) = (_workflowRoot, _projectPath);
        var engine = Path.Combine(AppSettings.DataRoot, "multi-reply-engine");
        Directory.CreateDirectory(Path.Combine(engine, "engine"));
        File.WriteAllText(LauncherLogic.EngineFile(engine, "orchestrator.py"), "import json\n" +
            "def ev(**e): print('@@AO ' + json.dumps(e), flush=True)\n" +
            "ev(e='delta', role='planner', kind='text', text='Reply A1')\nev(e='chat_reply', role='planner', text='Reply A1')\n");
        File.WriteAllText(LauncherLogic.EngineFile(engine, "config.json"), """{"roles": {}}""");
        var placeholder = !File.Exists(LauncherLogic.LlamaServerPath); // a turn needs the runtime there; the stand-in engine never runs it
        try
        {
            (_workflowRoot, _projectPath) = (engine, "");
            if (placeholder)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LauncherLogic.LlamaServerPath)!);
                File.WriteAllBytes(LauncherLogic.LlamaServerPath, []);
            }
            if (!await RunTurn(_chat, "Hello A", ChatTarget()!.Role, role => ChatRequest(role, "Hello A"), LauncherLogic.BuildChatStartInfo, "Chat"))
                return Fail("M0", "the turn did not complete");
            var shown = _chat.Panel.Children.OfType<FrameworkElement>().Select(e => e.Tag).OfType<ChatReply>().Select(r => r.Final).ToList();
            if (shown is not ["Reply A1"])
                return Fail("M0", $"the view shows [{string.Join(", ", shown)}]");
            if (_chatConv is null || _store.Get(_chatConv.Id)?.Messages is not [{ Role: "user" } user, { Role: "assistant", Content: "Reply A1" }] || !user.Content.StartsWith("Hello A"))
                return Fail("M0", $"the saved history: {System.Text.Json.JsonSerializer.Serialize(_chatConv is null ? null : _store.Get(_chatConv.Id)?.Messages)}");
            if (_chatBusy || _turns.Count != 0)
                return Fail("M0", $"busy {_chatBusy}, {_turns.Count} turns running afterwards");
            return true;
        }
        finally
        {
            (_workflowRoot, _projectPath) = (root, project);
            if (placeholder)
                File.Delete(LauncherLogic.LlamaServerPath);
        }
    }
}
