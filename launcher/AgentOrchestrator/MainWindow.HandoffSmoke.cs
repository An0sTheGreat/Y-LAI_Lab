using System.IO;

namespace AgentOrchestrator;

// --handoff-smoke: super-handoff to a new chat through a stand-in engine (an orchestrator.py that prints events; it sends
// chat_handoff when the request's handoff is new_chat, unless the message says NOEVENT). The question is answered by title.
// H1: Cancel sends nothing, the message stays in the box. H2: Enter while a reply runs asks before it interrupts; Cancel sends
// nothing; New chat's answer rides on the interruption. H3: that message's turn opens one new chat in the origin's group, its
// first message the prompt; the origin stays shown with "Continued in a new chat: «title»". H4: a New chat turn with no
// chat_handoff gets "No handoff was sent to a new chat".
public partial class MainWindow
{
    internal async Task<bool> HandoffSmoke()
    {
        static bool Fail(string check, string why) { Console.Error.WriteLine($"handoff-smoke: {check}: {why}"); return false; }
        const string prompt = "# Smoke task\nDo the thing";
        var (root, project, choice) = (_workflowRoot, _projectPath, _codeChoice);
        var engine = Path.Combine(AppSettings.DataRoot, "handoff-engine");
        Directory.CreateDirectory(Path.Combine(engine, "engine"));
        File.WriteAllText(LauncherLogic.EngineFile(engine, "orchestrator.py"), "import json, sys\n" +
            "def ev(**e): print('@@AO ' + json.dumps(e), flush=True)\n" +
            "a = sys.argv\nreq = json.load(open(a[a.index('--chat') + 1], encoding='utf-8'))\nh = req.get('handoff') or {}\n" +
            "if h.get('target') == 'new_chat' and 'NOEVENT' not in json.dumps(req.get('messages')):\n" +
            $"    ev(e='chat_handoff', title='Smoke task', prompt={System.Text.Json.JsonSerializer.Serialize(prompt)}, agent=h.get('agent', ''))\n" +
            "ev(e='delta', role='planner', kind='text', text='Done')\nev(e='chat_reply', role='planner', text='Done')\n");
        File.WriteAllText(LauncherLogic.EngineFile(engine, "config.json"), """{"roles": {}}""");
        var placeholder = !File.Exists(LauncherLogic.LlamaServerPath); // a turn needs the runtime there; the stand-in engine never runs it
        var asked = 0;
        string? answer = null;
        async Task<bool> Until(Func<bool> done)
        {
            for (var i = 0; i < 300 && !done(); i++)
                await Task.Delay(50);
            return done();
        }
        IReadOnlyList<ConversationStore.Entry> InGroup(string group) => _store.View().Groups.First(g => g.Id == group).Items;
        bool Noted(string id, string text) => _store.Get(id)?.Messages.LastOrDefault(m => m.Role == "assistant")?.Notes?.Any(n => n.Text == text) == true;
        try
        {
            (_workflowRoot, _projectPath) = (engine, "");
            _codeChoice = title => { asked += title == "Start this in a new chat?" ? 1 : 100; return answer; };
            if (placeholder)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LauncherLogic.LlamaServerPath)!);
                File.WriteAllBytes(LauncherLogic.LlamaServerPath, []);
            }
            ShowView(chat: true);
            // the origin: a saved chat in a group, one reply in
            ChatInput.Text = "Hello";
            SendOrQueue(_chat);
            if (!await Until(() => !_chatBusy && _chatConv is not null && _store.Get(_chatConv.Id)?.Messages.Count == 2) || asked != 0)
                return Fail("H0", $"the first reply: busy {_chatBusy}, asked {asked}");
            var origin = _chatConv!.Id;
            var group = _store.CreateGroup("Handoff smoke", "chat")!;
            _store.MoveToGroup(origin, group);

            answer = "cancel"; // H1
            ChatInput.Text = "run super-handoff";
            SendOrQueue(_chat);
            await Task.Delay(300);
            if (asked != 1 || _chatBusy || ChatInput.Text != "run super-handoff" || _store.Get(origin)!.Messages.Count != 2)
                return Fail("H1", $"asked {asked}, busy {_chatBusy}, box «{ChatInput.Text}», {_store.Get(origin)!.Messages.Count} messages");

            _chatBusy = true; // H2: a reply runs, so Enter queues
            try
            {
                SendOrQueue(_chat, interrupts: true);
                if (asked != 2 || _chatQueue.Count != 0 || ChatInput.Text != "run super-handoff")
                    return Fail("H2", $"Cancel while a reply runs: asked {asked}, {_chatQueue.Count} queued, box «{ChatInput.Text}»");
                answer = "new";
                SendOrQueue(_chat, interrupts: true); // the running turn's view: it interrupts (the stop is a no-op here)
                if (asked != 3 || _interruption is not { Handoff: { } h } || h.GetValueOrDefault("target") as string != "new_chat" || ChatInput.Text.Length != 0)
                    return Fail("H2", $"New chat while a reply runs: asked {asked}, interruption {_interruption?.Handoff?.GetValueOrDefault("target")}");
            }
            finally { _chatBusy = false; }

            AfterTurn(completed: true); // H3: the stopped turn's end sends the interruption, which carries New chat
            if (!await Until(() => !_chatBusy && !_handoffStarting && _handoffQueue.Count == 0 && InGroup(group).Count == 2 && _handoffFirst.Count == 0))
                return Fail("H3", $"busy {_chatBusy}, {_handoffQueue.Count} handoffs queued, group [{string.Join(", ", InGroup(group).Select(e => e.Title))}]");
            var made = InGroup(group).Single(e => e.Id != origin);
            if (made.Kind != "chat" || _store.Get(made.Id)?.Messages is not [{ Role: "user" } first, ..] || first.Content != prompt)
                return Fail("H3", $"the new chat: {made.Kind}, {System.Text.Json.JsonSerializer.Serialize(_store.Get(made.Id)?.Messages)}");
            if (_chatConv?.Id != origin || !Noted(origin, "Continued in a new chat: «Smoke task»"))
                return Fail("H3", $"shown {_chatConv?.Id} (origin {origin}), notes: {System.Text.Json.JsonSerializer.Serialize(_store.Get(origin)?.Messages.LastOrDefault()?.Notes)}");

            ChatInput.Text = "run super-handoff NOEVENT"; // H4
            SendOrQueue(_chat);
            if (!await Until(() => !_chatBusy && Noted(origin, "No handoff was sent to a new chat")) || asked != 4 || InGroup(group).Count != 2)
                return Fail("H4", $"asked {asked}, group {InGroup(group).Count}, notes: {System.Text.Json.JsonSerializer.Serialize(_store.Get(origin)?.Messages.LastOrDefault()?.Notes)}");
            return true;
        }
        finally
        {
            (_workflowRoot, _projectPath, _codeChoice) = (root, project, choice);
            if (placeholder)
                File.Delete(LauncherLogic.LlamaServerPath);
        }
    }
}
