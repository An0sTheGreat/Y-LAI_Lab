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
    public static Dictionary<string, object>? Request(AppSettings s, IReadOnlyCollection<string> agents)
    {
        var map = agents.Where(a => Of(s, a, agents.Contains) is not null)
            .ToDictionary(a => a, a => (object)new { deep = s.Tandem[a].Deep, auto = s.Tandem[a].Auto });
        return map.Count > 0 ? map : null;
    }

    // A turn's start: the agent it runs as and the Basalt pack to load (null: as today). "Next message: <partner>" (TandemNextDeep,
    // used up here) runs it as the partner, with its deep pack when that is the Basalt agent; a Basalt agent with Tandem on and a
    // fast pack loads that pack.
    public static (string Agent, string? Pack) TurnStart(AppSettings s, string agent, Func<string, bool> exists, Func<string, bool> basalt)
    {
        var manual = s.TandemNextDeep;
        s.TandemNextDeep = false;
        if (manual && Of(s, agent, exists) is { } t)
            return (t.Deep, basalt(t.Deep) && t.DeepPack.Length > 0 ? t.DeepPack : null);
        return s.Tandem.TryGetValue(agent, out var own) && own.On && own.FastPack.Length > 0 && basalt(agent) ? (agent, own.FastPack) : (agent, null);
    }

    // A swap's side: to "deep" the partner with its deep pack, to "fast" the agent with its fast pack; null when it does not apply.
    public static (string Agent, string Pack)? SwapTarget(AppSettings s, string agent, string to, Func<string, bool> exists) =>
        Of(s, agent, exists) is not { } t ? null : to == "deep" ? (t.Deep, t.DeepPack) : to == "fast" ? (agent, t.FastPack) : null;

    // The engine's "tandem_swap": that side's agent made ready by kind ("basalt": that pack running, "strata", "local": the GPU
    // freed, "remote": nothing), then the answer line; model only when Basalt or Strata serves it.
    public static async Task<string> SwapAnswer(string id, string agent, string to, AppSettings s, Func<string, bool> exists, Func<string, string> kind,
        Func<string, Task<string>> basalt, Func<Task<string>> strata, Func<string, Task> local)
    {
        if (SwapTarget(s, agent, to, exists) is not var (target, pack))
            return JsonSerializer.Serialize(new { id, ok = false, error = $"{agent} has no Tandem partner" });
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

        Assert(TurnStart(s, "cw-basalt", Exists, IsBasalt) == ("cw-basalt", @"W:\m\Qwen4.basalt"), "a Basalt agent's turn loads its fast pack");
        Assert(TurnStart(s, "reviewer", Exists, IsBasalt) == ("reviewer", null), "no Tandem: as today");
        s.TandemNextDeep = true;
        Assert(TurnStart(s, "planner", Exists, IsBasalt) == ("cw-basalt", @"W:\m\Flash Next.basalt") && !s.TandemNextDeep
            && TurnStart(s, "planner", Exists, IsBasalt) == ("planner", null), "a manual hand-over runs as the partner once");
        s.TandemNextDeep = true;
        Assert(TurnStart(s, "reviewer", Exists, IsBasalt) == ("reviewer", null) && !s.TandemNextDeep, "a manual hand-over without a partner: as today, used up");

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

        Assert(JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(s)) is { } back && back.Tandem["planner"] is { On: true, Auto: false, Deep: "cw-basalt", DeepPack: @"W:\m\Flash Next.basalt" }
            && JsonSerializer.Deserialize<AppSettings>("""{"TandemMode":true,"TandemFastPack":"x"}""") is { Tandem.Count: 0, TandemNextDeep: false }
            && JsonSerializer.Deserialize<AppSettings>("""{"Tandem":{"a":{"On":true}}}""")!.Tandem["a"] is { Auto: true, Deep: "" }
            && !JsonSerializer.Serialize(new AppSettings { TandemNextDeep = true }).Contains("TandemNextDeep"), "the Tandem settings round trip");
        Assert(Line("deep", "`npm test` failed twice after edits", "Flash Next") == "Switching to Flash Next: `npm test` failed twice after edits"
            && Line("suggest", "no progress", "Qwen4", "Flash Next") == "Qwen4 looks stuck: no progress. Use Next message: Flash Next in the chat options to hand it over.", "the status line");
    }
}
