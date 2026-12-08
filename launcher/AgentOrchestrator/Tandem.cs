using System.IO;
using System.Text.Json;

namespace AgentOrchestrator;

// Tandem (docs/superpowers/specs/2026-12-08-tandem-workflow-design.md): the Tandem workflow pairs the conversation's Lead with its
// Partner; the engine asks for swaps with "tandem_swap" and reports them with "tandem" (2026-12-08-tandem-mode-design.md).
// An agent's Start with Basalt / Start with Strata (AppSettings.StartWith): it runs on that server with a preset or custom settings.
internal sealed class StartWith
{
    public string Kind { get; set; } = ""; // "basalt" | "strata" ("": off)
    public string Preset { get; set; } = ""; // the preset's name ("": Custom); followed while it exists
    public BasaltPreset? Basalt { get; set; } // the settings when picked (Custom's, or the preset's copy, used once it is deleted)
    public StrataUserPreset? Strata { get; set; }
}

// An agent's start settings as they apply now: Label is the preset's name, else the pack or model; Deleted: the named preset is gone.
internal sealed record StartSetting(string Kind, BasaltPreset? Basalt, StrataUserPreset? Strata, string Label, bool Deleted);

internal static class Tandem
{
    public const string Partner = "partner";

    // The conversation's pair: Lead falls back to the planner when it is gone; Partner to PARTNER, or the planner when PARTNER leads.
    // Both sides the same agent is Solo: the Lead works alone (no partner, no swaps).
    public static (string Lead, string Partner) Pair(AppSettings s, string lead, string partner, Func<string, bool> exists)
    {
        lead = exists(lead) ? lead : "planner";
        partner = exists(partner) ? partner : lead == Partner ? "planner" : Partner;
        return (lead, partner);
    }

    public static bool Solo((string Lead, string Partner) pair) => pair.Lead == pair.Partner;

    // The request's "tandem": {"<lead>": {"deep": "<partner>", "auto"}} in the Tandem workflow; null (left out) otherwise.
    // suggestOnly: a swap may not ready a side here (a connected PC's Basalt or Strata side), so the pair only suggests.
    public static Dictionary<string, object>? Request(AppSettings s, (string Lead, string Partner)? pair, bool suggestOnly) =>
        s.WorkflowMode != "tandem" || pair is not var (lead, partner) ? null
            : new() { [lead] = new { deep = partner, auto = s.TandemAuto && !suggestOnly } };

    // A swap's side: the partner to "deep", the lead to "fast"; null when agent is not this pair's lead.
    public static string? SwapTarget((string Lead, string Partner)? pair, string agent, string to) =>
        pair is not var (lead, partner) || agent != lead ? null : to == "deep" ? partner : to == "fast" ? lead : null;

    // The engine's "tandem_swap": that side made ready (ready: the served model id, null when none is served; throws why not).
    public static Task<string> SwapAnswer(string id, string agent, string to, (string Lead, string Partner)? pair, Func<string, Task<string?>> ready) =>
        SwapTarget(pair, agent, to) is { } target ? Answer(id, () => ready(target))
            : Task.FromResult(JsonSerializer.Serialize(new { id, ok = false, error = $"{agent} has no Tandem partner" }));

    // The engine's "tandem_ready": a delegate's Tandem swapped models during the lead's tool batch, so the lead is made ready again.
    public static Task<string> ReadyAnswer(string id, string agent, Func<string, bool> exists, Func<string, Task<string?>> ready) =>
        exists(agent) ? Answer(id, () => ready(agent)) : Task.FromResult(JsonSerializer.Serialize(new { id, ok = false, error = $"{agent} is not an agent" }));

    private static async Task<string> Answer(string id, Func<Task<string?>> ready)
    {
        try
        {
            var model = await ready();
            return model is null ? JsonSerializer.Serialize(new { id, ok = true }) : JsonSerializer.Serialize(new { id, ok = true, model });
        }
        catch (Exception x) when (x is InvalidOperationException or IOException or OperationCanceledException) { return JsonSerializer.Serialize(new { id, ok = false, error = x.Message }); }
    }

    // The pack serving `model` (as Basalt's /health names it, or /v1/models with .basalt); null when none.
    public static string? PackFor(string model, IEnumerable<string> packs) =>
        packs.FirstOrDefault(p => model.Length > 0 && (Basalt.PackName(p).Equals(model, StringComparison.OrdinalIgnoreCase) ||
                                                       Path.GetFileName(p).Equals(model, StringComparison.OrdinalIgnoreCase)));

    // The agent's Start with, as it applies now: the named preset while it exists, else the stored copy; null when off.
    public static StartSetting? StartSettings(AppSettings s, string agent, IReadOnlyList<BasaltPreset>? basaltPresets = null)
    {
        if (!s.StartWith.TryGetValue(agent, out var w))
            return null;
        if (w.Kind == "basalt")
        {
            var live = w.Preset.Length > 0 ? (basaltPresets ?? s.BasaltPresets).FirstOrDefault(p => p.Name == w.Preset) : null;
            return (live ?? w.Basalt) is { } b ? new("basalt", b, null, w.Preset.Length > 0 ? w.Preset : AgentOrchestrator.Basalt.PackName(b.Pack), w.Preset.Length > 0 && live is null) : null;
        }
        if (w.Kind == "strata")
        {
            var live = w.Preset.Length > 0 ? s.StrataPresets.FirstOrDefault(p => p.Name == w.Preset) : null;
            return (live ?? w.Strata) is { } t ? new("strata", null, t, w.Preset.Length > 0 ? w.Preset : t.Model.Length > 0 ? t.Model : "Strata", w.Preset.Length > 0 && live is null) : null;
        }
        return null;
    }

    // Two starts that run the same (the name aside): no restart between them.
    public static bool SameStart<T>(T a, T b) where T : class
    {
        static string Key(T x) => JsonSerializer.Serialize(JsonSerializer.SerializeToNode(x)!.AsObject().Where(k => k.Key != "Name").ToDictionary(k => k.Key, k => k.Value?.ToJsonString()));
        return Key(a) == Key(b);
    }

    // The project run's engine calls (launcher_call: the engine waits on stdin for one answer line each): Tandem's swap and ready;
    // null when the event is not one. (Chat and Code answer the same events in their own switch.)
    public static Task<string>? RunCall(string type, Func<Task<string>> swap, Func<Task<string>> ready) => type switch
    {
        "tandem_swap" => swap(),
        "tandem_ready" => ready(),
        _ => null,
    };

    // A start for a turn or a swap (want), then the served model id. When it does not start, the start that ran before (null: none)
    // runs again and the swap fails saying so, not leaving the server off.
    public static async Task<string> SwapStart<T>(T want, T? before, Func<T, Task<string?>> ready, Func<string> served, Func<T, string> label) where T : class
    {
        if (await ready(want) is not { } error)
            return served();
        if (before is null || SameStart(want, before))
            throw new InvalidOperationException(error);
        var back = await ready(before);
        throw new InvalidOperationException(back is null ? $"{label(want)} did not start; {label(before)} is back"
            : $"{label(want)} did not start, nor did {label(before)} again: {back}");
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
        string[] agents = ["planner", "partner", "reviewer", "cw-basalt", "x"];
        bool Exists(string a) => agents.Contains(a);
        var s = new AppSettings();

        // PairFallsBackWhenSame / PairFallsBackWhenMissing
        Assert(Pair(s, "x", "x", Exists) == ("x", "x") && Solo(Pair(s, "partner", "partner", Exists)) && !Solo(Pair(s, "partner", "gone", Exists))
            && Pair(s, "cw-basalt", "x", Exists) == ("cw-basalt", "x"), "a pair whose sides are the same is Solo");
        Assert(Pair(s, "gone", "gone2", a => a is "planner" or "partner") == ("planner", "partner"), "a pair with gone agents falls back");

        // RequestOnlyInTandem
        s.WorkflowMode = "dual";
        Assert(Request(s, ("planner", "partner"), false) is null, "no tandem request outside the workflow");
        s.WorkflowMode = "tandem";
        s.TandemAuto = false;
        Assert(JsonSerializer.Serialize(Request(s, ("planner", "partner"), false)) == """{"planner":{"deep":"partner","auto":false}}"""
            && Request(s, null, false) is null, "the tandem request: " + JsonSerializer.Serialize(Request(s, ("planner", "partner"), false)));
        s.TandemAuto = true;
        Assert(JsonSerializer.Serialize(Request(s, ("cw-basalt", "x"), true)) == """{"cw-basalt":{"deep":"x","auto":false}}"""
            && JsonSerializer.Serialize(Request(s, ("cw-basalt", "x"), false)) == """{"cw-basalt":{"deep":"x","auto":true}}""", "suggest only");

        // swaps: the pair's sides, by the lead only
        var asked = new List<string>();
        Task<string?> Ready(string a) { asked.Add(a); return a == "x" ? throw new InvalidOperationException("x did not start") : Task.FromResult<string?>(a == "cw-basalt" ? "Qwen4" : null); }
        Assert(SwapAnswer("1", "cw-basalt", "deep", ("cw-basalt", "partner"), Ready).Result == """{"id":"1","ok":true}"""
            && SwapAnswer("2", "cw-basalt", "fast", ("cw-basalt", "partner"), Ready).Result == """{"id":"2","ok":true,"model":"Qwen4"}"""
            && SwapAnswer("3", "planner", "deep", ("cw-basalt", "partner"), Ready).Result == """{"id":"3","ok":false,"error":"planner has no Tandem partner"}"""
            && SwapAnswer("4", "planner", "deep", null, Ready).Result == """{"id":"4","ok":false,"error":"planner has no Tandem partner"}"""
            && SwapAnswer("5", "planner", "deep", ("planner", "x"), Ready).Result == """{"id":"5","ok":false,"error":"x did not start"}"""
            && asked.SequenceEqual(["partner", "cw-basalt", "x"]), "swap answers: " + string.Join("|", asked));
        Assert(ReadyAnswer("r", "cw-basalt", Exists, Ready).Result == """{"id":"r","ok":true,"model":"Qwen4"}"""
            && ReadyAnswer("r", "nobody", Exists, Ready).Result == """{"id":"r","ok":false,"error":"nobody is not an agent"}""", "tandem_ready");
        string[] packs = [@"W:\m\Qwen4.basalt", @"W:\m\Flash Next.basalt"];
        Assert(PackFor("Flash Next", packs) == packs[1] && PackFor("Flash Next.basalt", packs) == packs[1] && PackFor("gone", packs) is null && PackFor("", packs) is null, "the pack serving a model");

        // StartWithLiveFollowsEdits / StartWithDeletedPresetUsesCopy
        s.BasaltPresets = [new BasaltPreset { Name = "Qwen4", Pack = packs[0], Context = 65536 }];
        s.StartWith["planner"] = new StartWith { Kind = "basalt", Preset = "Qwen4", Basalt = new BasaltPreset { Name = "Qwen4", Pack = packs[0], Context = 65536 } };
        s.BasaltPresets[0].Context = 131072;
        Assert(StartSettings(s, "planner") is { Kind: "basalt", Label: "Qwen4", Deleted: false, Basalt.Context: 131072 }, "a Start-with preset follows its edits");
        s.BasaltPresets.Clear();
        Assert(StartSettings(s, "planner") is { Kind: "basalt", Label: "Qwen4", Deleted: true, Basalt.Context: 65536 }, "a deleted preset: the copy");
        s.StartWith["partner"] = new StartWith { Kind = "strata", Strata = new StrataUserPreset { Model = "qwen-fn" } };
        Assert(StartSettings(s, "partner") is { Kind: "strata", Label: "qwen-fn", Deleted: false } && StartSettings(s, "reviewer") is null
            && StartSettings(new AppSettings { StartWith = { ["a"] = new StartWith { Kind = "" } } }, "a") is null, "Strata and off");
        Assert(SameStart(new BasaltPreset { Name = "a", Pack = "p" }, new BasaltPreset { Name = "b", Pack = "p" })
            && !SameStart(new BasaltPreset { Pack = "p" }, new BasaltPreset { Pack = "p", Uncensored = true }), "same start: the name aside");

        // a failed start: the one before runs again
        var tried = new List<string>();
        Task<string?> Start(BasaltPreset p) { tried.Add(p.Pack); return Task.FromResult<string?>(p.Pack == "bad" ? "did not start" : null); }
        string Label(BasaltPreset p) => p.Pack;
        Assert(SwapStart(new BasaltPreset { Pack = "good" }, null, Start, () => "served", Label).Result == "served"
            && SwapStart(new BasaltPreset { Pack = "bad" }, new BasaltPreset { Pack = "good" }, Start, () => "", Label).Exception?.InnerException?.Message == "bad did not start; good is back"
            && SwapStart(new BasaltPreset { Pack = "bad" }, null, Start, () => "", Label).Exception?.InnerException?.Message == "did not start"
            && tried.SequenceEqual(["good", "bad", "good", "bad"]), "a failed start: " + string.Join("|", tried));

        // the project run's switch answers both Tandem calls, one line each, and nothing else
        var lines = new List<string>();
        Task<string> Said(string line) { lines.Add(line); return Task.FromResult(line); }
        Assert(RunCall("tandem_swap", () => Said("swap"), () => Said("ready")) is not null && RunCall("tandem_ready", () => Said("swap"), () => Said("ready")) is not null
            && RunCall("verdict", () => Said("swap"), () => Said("ready")) is null && lines.SequenceEqual(["swap", "ready"]), "the run's Tandem calls: " + string.Join("|", lines));

        // OldTandemMapDropped, and the settings round trip
        Assert(JsonSerializer.Deserialize<AppSettings>("""{"Tandem":{"a":{"On":true}},"WorkflowMode":"tandem"}""") is { WorkflowMode: "tandem", TandemAuto: true, ChatPartner: "partner" }
            && !JsonSerializer.Serialize(new AppSettings()).Contains("\"Tandem\"") && !JsonSerializer.Serialize(new AppSettings { TandemNextDeep = true }).Contains("TandemNextDeep")
            && JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(s)) is { } back && back.StartWith["planner"] is { Kind: "basalt", Preset: "Qwen4", Basalt.Context: 65536 }
            && new AppSettings { WorkflowMode = "tandem" }.AddedRoles.SequenceEqual(["partner"]), "the Tandem settings round trip");
        Assert(Line("deep", "`npm test` failed twice after edits", "Flash Next") == "Switching to Flash Next: `npm test` failed twice after edits"
            && Line("suggest", "no progress", "Qwen4", "Flash Next") == "Qwen4 looks stuck: no progress. Use Next message: Flash Next in the chat options to hand it over.", "the status line");
    }
}
