using System.Globalization;
using System.IO;
using System.Text.Json;

namespace AgentOrchestrator;

// A worker's purpose (prompts/purposes.json, shared with the engine): role text, tool profile and a sampling layer
// that sits under the values the user typed. Id "" is Default, which changes nothing.
internal sealed record Purpose(string Id, string Name, string Description, string Sampling, string? Kind, string RoleText, double ToolStepsFactor);

internal static class Purposes
{
    private static readonly Lazy<IReadOnlyList<Purpose>> Loaded = new(() =>
        JsonSerializer.Deserialize<List<Purpose>>(
            File.ReadAllText(Path.Combine(LauncherLogic.FindWorkflowRoot()!, "prompts", "purposes.json")),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })!);

    public static IReadOnlyList<Purpose> All => Loaded.Value;

    // Unknown or null: Default.
    public static Purpose Of(string? id) => All.FirstOrDefault(p => p.Id == (id ?? "")) ?? All.First(p => p.Id == "");

    // The values the purpose changes on top of baseDefaults (what the fields would show without it); only keys whose
    // value differs. Precise: temperature and top_p capped at 0.6 / 0.95 (no usable base value: those). A tool steps
    // factor above 1 scales a numeric max_tool_steps.
    public static Dictionary<string, string> Layer(string? id, IReadOnlyDictionary<string, string> baseDefaults)
    {
        var purpose = Of(id);
        var layer = new Dictionary<string, string>();
        double? Number(string key) => double.TryParse(baseDefaults.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) &&
            double.IsFinite(v) ? v : null;
        void Set(string key, double value)
        {
            if (Number(key) != value)
                layer[key] = value.ToString(CultureInfo.InvariantCulture);
        }
        if (purpose.Sampling == "precise")
        {
            Set("temperature", Math.Min(Number("temperature") ?? 0.6, 0.6));
            Set("top_p", Math.Min(Number("top_p") ?? 0.95, 0.95));
        }
        if (purpose.ToolStepsFactor > 1 && Number("max_tool_steps") is { } steps)
            Set("max_tool_steps", Math.Ceiling(steps * purpose.ToolStepsFactor));
        return layer;
    }

    public static void SelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("Purposes: " + what);
        }
        static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) =>
            a.Count == b.Count && a.All(p => b.GetValueOrDefault(p.Key) == p.Value);
        Check(All.Select(p => p.Name).SequenceEqual(["Default", "General Communications", "Research", "Coding", "Web Development", "Program Development", "Code Review"]),
            "the purposes and their order");
        Check(Of(null).Id == "" && Of("nope").Id == "" && Of("review").Kind == "reviewer" && Of("program").ToolStepsFactor == 1.5, "Of: unknown is Default");
        Check(Same(Layer("coding", new Dictionary<string, string> { ["temperature"] = "0.8", ["top_p"] = "1" }), new() { ["temperature"] = "0.6", ["top_p"] = "0.95" }),
            "precise caps a higher base");
        Check(Layer("coding", new Dictionary<string, string> { ["temperature"] = "0.3", ["top_p"] = "0.8" }).Count == 0, "precise keeps a lower base");
        Check(Same(Layer("coding", new Dictionary<string, string>()), new() { ["temperature"] = "0.6", ["top_p"] = "0.95" }), "precise with no base");
        Check(Layer("", new Dictionary<string, string> { ["temperature"] = "1.5", ["max_tool_steps"] = "30" }).Count == 0 &&
            Layer(null, new Dictionary<string, string>()).Count == 0, "Default changes nothing");
        Check(Layer("program", new Dictionary<string, string> { ["max_tool_steps"] = "30" }).GetValueOrDefault("max_tool_steps") == "45", "the tool steps factor");
        Check(ModelOptions.Defaults(null, false, null, "coding")["temperature"] == "0.6" && ModelOptions.Defaults(null, false)["temperature"] == "0.8",
            "Defaults with a purpose");
    }
}
