using System.IO;
using System.Windows;

namespace AgentOrchestrator;

// --multi-reply-smoke: replies through a stand-in engine (an orchestrator.py that prints events), checked per chat.
// M0: one chat, one reply in Single mode: the view and the saved history hold it, and nothing is left busy afterwards.
// M1: two replies' interleaved output, drained by one pump tick: each reply holds only its own (ReplyQueuesCheck).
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
            return ReplyQueuesCheck() is not { } why || Fail("M1", why);
        }
        finally
        {
            (_workflowRoot, _projectPath) = (root, project);
            if (placeholder)
                File.Delete(LauncherLogic.LlamaServerPath);
        }
    }

    // M1: two replies at once, B's chat parked and A's shown, their output interleaved: one pump tick puts each one's text, and
    // the code its tool call writes, into its own reply only. Returns why not.
    private string? ReplyQueuesCheck()
    {
        var prev = _cur;
        var (a, b) = (new ChatTurn { Busy = true }, new ChatTurn { Busy = true });
        static string Delta(string kind, string text) => LauncherLogic.EventPrefix +
            System.Text.Json.JsonSerializer.Serialize(new { e = "delta", role = "planner", kind, text, name = kind == "tool" ? "write" : "" });
        try
        {
            Use(b);
            _turn = _chat;
            _reply = AddReply("planner");
            ParkChatTurn();
            Use(a);
            _turn = _chat;
            _reply = AddReply("planner");
            _turns.AddRange([a, b]);
            foreach (var (t, text) in new[] { (a, "Reply A1"), (b, "Reply B1"), (a, " Reply A2"), (b, " Reply B2") })
                t.Lines.Enqueue(Delta("text", text));
            EachTurn(DrainLines);
            var said = (A: a.Reply!.AnswerText.ToString(), B: b.Reply!.AnswerText.ToString());
            if (said != ("Reply A1 Reply A2", "Reply B1 Reply B2"))
                return $"the replies say \"{said.A}\" and \"{said.B}\"";
            a.Lines.Enqueue(Delta("tool", "{\"path\": \"a.py\", \"content\": \"A code"));
            b.Lines.Enqueue(Delta("tool", "{\"path\": \"b.py\", \"content\": \"B code"));
            EachTurn(DrainLines);
            var code = (A: a.ToolBlock?.Text.ToString(), B: b.ToolBlock?.Text.ToString());
            if (code != ("A code", "B code") || !a.Reply.Content.Children.Contains(a.ToolBlock!.Expander!) || !b.Reply.Content.Children.Contains(b.ToolBlock!.Expander!))
                return $"the tool calls write \"{code.A}\" and \"{code.B}\"";
            if (_cur != a)
                return "the drain left another turn current";
            return null;
        }
        finally
        {
            _turns.Remove(a);
            _turns.Remove(b);
            Use(b);
            if (_parked is not null)
                UnparkChatTurn();
            Use(prev);
        }
    }
}
