using System.IO;
using System.Text.Json;

namespace AgentOrchestrator;

// Tandem mode (docs/superpowers/specs/2026-12-08-tandem-mode-design.md): any agent hands hard spots to a partner agent.
// Settings per agent id (AppSettings.Tandem); the engine asks for swaps with "tandem_swap" and reports them with "tandem".
internal sealed class TandemSetting
{
    public bool On { get; set; }
    public string Deep { get; set; } = ""; // the partner agent's id
    public string DeepPack { get; set; } = ""; // the partner's Basalt pack, when the partner is the Basalt agent ("": whatever runs)
    public string FastPack { get; set; } = ""; // this agent's Basalt pack, when it is the Basalt agent
    public bool Auto { get; set; } = true; // off: the engine only suggests a hand-over
}

internal static class Tandem
{
    // The agent's setting when Tandem applies to it: on, with a partner that exists and is not itself.
    public static TandemSetting? Of(AppSettings s, string agent, Func<string, bool> exists) =>
        s.Tandem.TryGetValue(agent, out var t) && t.On && t.Deep.Length > 0 && t.Deep != agent && exists(t.Deep) ? t : null;

    // The request's "tandem": {"<agent id>": {"deep", "auto"}} for every agent it applies to; null (left out) when none.
    // suggestOnly: agents a swap may not ready (a connected PC's Basalt agent: its packs swap only on the primary); their pairs only suggest.
    public static Dictionary<string, object>? Request(AppSettings s, IReadOnlyCollection<string> agents, Func<string, bool>? suggestOnly = null)
    {
        var map = agents.Where(a => Of(s, a, agents.Contains) is not null)
            .ToDictionary(a => a, a => (object)new { deep = s.Tandem[a].Deep, auto = s.Tandem[a].Auto && suggestOnly?.Invoke(a) != true && suggestOnly?.Invoke(s.Tandem[a].Deep) != true });
        return map.Count > 0 ? map : null;
    }

    // A turn's start: the agent it runs as and the Basalt pack to load (null: as today). "Next message: <partner>" (TandemNextDeep,
    // used up by the caller once the turn really starts, so a refused send keeps it) runs it as the partner, with its deep pack when that is the Basalt agent; a Basalt agent with Tandem on and a
    // fast pack loads that pack.
    public static (string Agent, string? Pack) TurnStart(AppSettings s, string agent, Func<string, bool> exists, Func<string, bool> basalt)
    {
        if (s.TandemNextDeep && Of(s, agent, exists) is { } t)
            return (t.Deep, basalt(t.Deep) && t.DeepPack.Length > 0 ? t.DeepPack : null);
        return s.Tandem.TryGetValue(agent, out var own) && own.On && own.FastPack.Length > 0 && basalt(agent) ? (agent, own.FastPack) : (agent, null);
    }

    // A swap's side: to "deep" the partner with its deep pack, to "fast" the agent with its fast pack; null when it does not apply.
    public static (string Agent, string Pack)? SwapTarget(AppSettings s, string agent, string to, Func<string, bool> exists) =>
        Of(s, agent, exists) is not { } t ? null : to == "deep" ? (t.Deep, t.DeepPack) : to == "fast" ? (agent, t.FastPack) : null;

    // The engine's "tandem_swap": that side's agent made ready by kind ("basalt": that pack running, "strata", "local": the GPU
    // freed, "remote": nothing), then the answer line; model only when Basalt or Strata serves it.
    public static Task<string> SwapAnswer(string id, string agent, string to, AppSettings s, Func<string, bool> exists, Func<string, string> kind,
        Func<string, Task<string>> basalt, Func<Task<string>> strata, Func<string, Task> local)
        => SwapTarget(s, agent, to, exists) is not var (target, pack)
            ? Task.FromResult(JsonSerializer.Serialize(new { id, ok = false, error = $"{agent} has no Tandem partner" }))
            : Ready(id, target, pack, kind, basalt, strata, local);

    // The engine's "tandem_ready": a delegate's Tandem swapped models during the lead's tool batch, so the lead (agent) is made ready
    // again as it was: a Basalt agent with the pack serving model (the served id is the pack's file name), else its fast pack, else
    // defaultPack; the rest as for a swap.
    public static Task<string> ReadyAnswer(string id, string agent, string model, AppSettings s, Func<string, bool> exists, Func<string, string> kind,
        IEnumerable<string> packs, string defaultPack, Func<string, Task<string>> basalt, Func<Task<string>> strata, Func<string, Task> local)
    {
        if (!exists(agent))
            return Task.FromResult(JsonSerializer.Serialize(new { id, ok = false, error = $"{agent} is not an agent" }));
        var pack = packs.FirstOrDefault(p => model.Length > 0 && (Basalt.PackName(p).Equals(model, StringComparison.OrdinalIgnoreCase) ||
                                                                  Path.GetFileName(p).Equals(model, StringComparison.OrdinalIgnoreCase)))
            ?? (s.Tandem.GetValueOrDefault(agent)?.FastPack is { Length: > 0 } fast ? fast : defaultPack);
        return Ready(id, agent, pack, kind, basalt, strata, local);
    }

    // The project run's engine calls (launcher_call: the engine waits on stdin for one answer line each): Tandem's swap and ready;
    // null when the event is not one. (Chat and Code answer the same events in their own switch.)
    public static Task<string>? RunCall(string type, Func<Task<string>> swap, Func<Task<string>> ready) => type switch
    {
        "tandem_swap" => swap(),
        "tandem_ready" => ready(),
        _ => null,
    };

    // A swap's Basalt pack ("": whatever runs): ready makes it run and gives why not (null: running), then the served model id. When
    // it does not start, the pack that ran before (null: none) runs again and the swap fails saying so, not leaving Basalt off.
    public static async Task<string> BasaltSwap(string pack, string? before, Func<string, Task<string?>> ready, Func<string> served)
    {
        if (await ready(pack) is not { } error)
            return served();
        if (before is null || pack.Length == 0 || before.Equals(pack, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(error);
        var back = await ready(before); // the pack that ran before runs again
        throw new InvalidOperationException(back is null ? $"{Basalt.PackName(pack)} did not start; {Basalt.PackName(before)} is back"
            : $"{Basalt.PackName(pack)} did not start, nor did {Basalt.PackName(before)} again: {back}");
    }

    // An agent made ready by kind, then the answer line.
    private static async Task<string> Ready(string id, string target, string pack, Func<string, string> kind,
        Func<string, Task<string>> basalt, Func<Task<string>> strata, Func<string, Task> local)
    {
        try
        {
            string? model = null;
            switch (kind(target))
            {
                case "basalt": model = await basalt(pack); break;
                case "strata": model = await strata(); break;
                case "local": await local(target); break;
            }
            return model is null ? JsonSerializer.Serialize(new { id, ok = true }) : JsonSerializer.Serialize(new { id, ok = true, model });
        }
        catch (Exception x) when (x is InvalidOperationException or IOException or OperationCanceledException) { return JsonSerializer.Serialize(new { id, ok = false, error = x.Message }); }
    }

    // The status line of the engine's "tandem" event, in the turn (the phone's chat.js tandemLine says the same).
    public static string Line(string phase, string reason, string model, string partner = "") => phase switch
    {
        "deep" => $"Switching to {model}: {reason}",
        "fast" => $"Back to {model}: {reason}",
        "suggest" => $"{model} looks stuck: {reason}. Use Next message: {partner} in the chat options to hand it over.",
        _ => $"Both models got stuck on {reason}",
    };

    public static void SelfTest()
    {
        static void Assert(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("Tandem self-test failed: " + what);
        }
        string[] agents = ["planner", "reviewer", "cw-basalt", "cw-strata", "cw-api"];
        bool Exists(string a) => agents.Contains(a);
        bool IsBasalt(string a) => a == "cw-basalt";
        var s = new AppSettings
        {
            Tandem = new()
            {
                ["planner"] = new() { On = true, Deep = "cw-basalt", DeepPack = @"W:\m\Flash Next.basalt", Auto = false },
                ["cw-basalt"] = new() { On = true, Deep = "cw-strata", FastPack = @"W:\m\Qwen4.basalt" },
                ["reviewer"] = new() { On = true, Deep = "reviewer" }, // itself
                ["cw-api"] = new() { On = true, Deep = "gone" }, // a partner that does not exist
                ["cw-strata"] = new() { Deep = "planner" }, // off
            },
        };
        Assert(JsonSerializer.Serialize(Request(s, agents)) == """{"planner":{"deep":"cw-basalt","auto":false},"cw-basalt":{"deep":"cw-strata","auto":true}}""",
            "the request map: " + JsonSerializer.Serialize(Request(s, agents)));
        Assert(Request(new AppSettings(), agents) is null, "no Tandem: no request map");
        Assert(JsonSerializer.Serialize(Request(s, agents, IsBasalt)) == """{"planner":{"deep":"cw-basalt","auto":false},"cw-basalt":{"deep":"cw-strata","auto":false}}"""
            && JsonSerializer.Serialize(Request(s, agents, a => a == "nobody")) == JsonSerializer.Serialize(Request(s, agents)), "a connected PC: Basalt pairs only suggest");

        Assert(TurnStart(s, "cw-basalt", Exists, IsBasalt) == ("cw-basalt", @"W:\m\Qwen4.basalt"), "a Basalt agent's turn loads its fast pack");
        Assert(TurnStart(s, "reviewer", Exists, IsBasalt) == ("reviewer", null), "no Tandem: as today");
        s.TandemNextDeep = true;
        Assert(TurnStart(s, "planner", Exists, IsBasalt) == ("cw-basalt", @"W:\m\Flash Next.basalt") && s.TandemNextDeep
            && TurnStart(s, "reviewer", Exists, IsBasalt) == ("reviewer", null), "a manual hand-over runs as the partner, still set until the turn starts");
        s.TandemNextDeep = false; // (RunTurn uses it up once the turn starts)
        Assert(TurnStart(s, "planner", Exists, IsBasalt) == ("planner", null), "after the hand-over: as today");

        Assert(SwapTarget(s, "planner", "deep", Exists) == ("cw-basalt", @"W:\m\Flash Next.basalt") && SwapTarget(s, "planner", "fast", Exists) == ("planner", "")
            && SwapTarget(s, "cw-basalt", "fast", Exists) == ("cw-basalt", @"W:\m\Qwen4.basalt") && SwapTarget(s, "cw-basalt", "deep", Exists) == ("cw-strata", "")
            && SwapTarget(s, "reviewer", "deep", Exists) is null && SwapTarget(s, "nobody", "deep", Exists) is null, "the swap's side");
        var asked = new List<string>();
        string Kind(string a) => a switch { "cw-basalt" => "basalt", "cw-strata" => "strata", "cw-api" => "remote", _ => "local" };
        Task<string> Answer(string id, string agent, string to) => SwapAnswer(id, agent, to, s, Exists, Kind,
            pack => { asked.Add("basalt " + pack); return Task.FromResult("served-basalt"); },
            () => { asked.Add("strata"); return Task.FromResult("served-strata"); },
            a => { asked.Add("local " + a); return Task.CompletedTask; });
        Assert(Answer("1", "planner", "deep").Result == """{"id":"1","ok":true,"model":"served-basalt"}"""
            && Answer("2", "planner", "fast").Result == """{"id":"2","ok":true}"""
            && Answer("3", "cw-basalt", "deep").Result == """{"id":"3","ok":true,"model":"served-strata"}"""
            && asked.SequenceEqual([@"basalt W:\m\Flash Next.basalt", "local planner", "strata"]), "a swap readies the side's agent by kind: " + string.Join("|", asked));
        s.Tandem["cw-strata"] = new() { On = true, Deep = "cw-api" };
        Assert(Answer("4", "cw-strata", "deep").Result == """{"id":"4","ok":true}""" && asked.Count == 3, "a remote API partner: nothing to load");
        Assert(Answer("5", "nobody", "deep").Result == """{"id":"5","ok":false,"error":"nobody has no Tandem partner"}""", "an unknown agent: ok false");
        Assert(SwapAnswer("6", "planner", "deep", s, Exists, Kind, _ => throw new InvalidOperationException("out of memory"), () => Task.FromResult(""), _ => Task.CompletedTask).Result
            == """{"id":"6","ok":false,"error":"out of memory"}""", "a failed swap answers ok false");

        // a pack that does not start: the one that ran before runs again and the swap fails saying so
        var readied = new List<string>();
        Task<string?> FailFlash(string pack) { readied.Add(Basalt.PackName(pack)); return Task.FromResult(pack.Contains("Flash") ? "Basalt did not start" : null); }
        Assert(SwapAnswer("7", "planner", "deep", s, Exists, Kind, pack => BasaltSwap(pack, @"W:\m\Qwen4.basalt", FailFlash, () => "served"), () => Task.FromResult(""), _ => Task.CompletedTask).Result
            == """{"id":"7","ok":false,"error":"Flash Next did not start; Qwen4 is back"}""" && readied.SequenceEqual(["Flash Next", "Qwen4"]), "a failed pack: the one before is back: " + string.Join("|", readied));
        Assert(BasaltSwap(@"W:\m\Qwen4.basalt", @"W:\m\Flash Next.basalt", FailFlash, () => "served").Result == "served"
            && BasaltSwap(@"W:\m\Flash Next.basalt", null, FailFlash, () => "").Exception?.InnerException?.Message == "Basalt did not start", "a pack that starts; none before: the error");

        // tandem_ready: the lead as it was, a Basalt one with the pack serving its model, else its fast pack, else the default
        string[] packs = [@"W:\m\Qwen4.basalt", @"W:\m\Flash Next.basalt"];
        Task<string> ReadyAs(string agent, string model) => ReadyAnswer("r", agent, model, s, Exists, Kind, packs, @"W:\m\Default.basalt",
            pack => { asked.Add("basalt " + pack); return Task.FromResult(Basalt.PackName(pack)); }, () => Task.FromResult("served-strata"), a => { asked.Add("local " + a); return Task.CompletedTask; });
        asked.Clear();
        Assert(ReadyAs("cw-basalt", "Flash Next").Result == """{"id":"r","ok":true,"model":"Flash Next"}"""  // as Basalt's /health names it
            && ReadyAs("cw-basalt", "Flash Next.basalt").Result == """{"id":"r","ok":true,"model":"Flash Next"}"""  // as /v1/models names it
            && ReadyAs("cw-basalt", "gone.basalt").Result == """{"id":"r","ok":true,"model":"Qwen4"}"""
            && ReadyAs("planner", "x").Result == """{"id":"r","ok":true}""" && ReadyAs("cw-strata", "x").Result == """{"id":"r","ok":true,"model":"served-strata"}"""
            && ReadyAs("nobody", "x").Result == """{"id":"r","ok":false,"error":"nobody is not an agent"}"""
            && asked.SequenceEqual([@"basalt W:\m\Flash Next.basalt", @"basalt W:\m\Flash Next.basalt", @"basalt W:\m\Qwen4.basalt", "local planner"]), "tandem_ready: " + string.Join("|", asked));
        s.Tandem.Remove("cw-basalt");
        asked.Clear();
        Assert(ReadyAs("cw-basalt", "").Result == """{"id":"r","ok":true,"model":"Default"}""" && asked.SequenceEqual([@"basalt W:\m\Default.basalt"]), "tandem_ready: no fast pack: the default");

        // the project run's switch answers both Tandem calls, one line each, and nothing else
        var lines = new List<string>();
        Task<string> Said(string line) { lines.Add(line); return Task.FromResult(line); }
        Assert(RunCall("tandem_swap", () => Said("swap"), () => Said("ready")) is not null && RunCall("tandem_ready", () => Said("swap"), () => Said("ready")) is not null
            && RunCall("verdict", () => Said("swap"), () => Said("ready")) is null && lines.SequenceEqual(["swap", "ready"]), "the run's Tandem calls: " + string.Join("|", lines));

        Assert(JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(s)) is { } back && back.Tandem["planner"] is { On: true, Auto: false, Deep: "cw-basalt", DeepPack: @"W:\m\Flash Next.basalt" }
            && JsonSerializer.Deserialize<AppSettings>("""{"TandemMode":true,"TandemFastPack":"x"}""") is { Tandem.Count: 0, TandemNextDeep: false }
            && JsonSerializer.Deserialize<AppSettings>("""{"Tandem":{"a":{"On":true}}}""")!.Tandem["a"] is { Auto: true, Deep: "" }
            && !JsonSerializer.Serialize(new AppSettings { TandemNextDeep = true }).Contains("TandemNextDeep"), "the Tandem settings round trip");
        Assert(Line("deep", "`npm test` failed twice after edits", "Flash Next") == "Switching to Flash Next: `npm test` failed twice after edits"
            && Line("suggest", "no progress", "Qwen4", "Flash Next") == "Qwen4 looks stuck: no progress. Use Next message: Flash Next in the chat options to hand it over.", "the status line");
    }
}
