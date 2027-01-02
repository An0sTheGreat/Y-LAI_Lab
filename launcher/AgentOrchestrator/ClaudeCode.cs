using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace AgentOrchestrator;

// Claude as a writer (the Storyboard's Writer, the Video tab's Shot planner): Claude Code on this PC, signed in with the user's own
// account. The engine runs it (ClaudeWriter in orchestrator.py); here is what the pickers list.
internal static class ClaudeCode
{
    public sealed record Model(string Id, string Name, IReadOnlyList<string> Efforts);

    public static readonly IReadOnlyList<(string Level, string Name)> Efforts =
        [("low", "Low"), ("medium", "Medium"), ("high", "High"), ("xhigh", "Extra high"), ("max", "Max")];

    // the .exe only, as the engine's claude_exe
    public static readonly string Exe = Find();

    // Newer models by their full id (claude --model takes one), listed after the account's own when it doesn't name them
    private static readonly Model[] Newer = [.. new[] { ("claude-opus-5-6", "Opus 5.6"), ("claude-sonnet-5-6", "Sonnet 5.6") }
        .Select(m => new Model(m.Item1, m.Item2, [.. Efforts.Select(e => e.Level)]))];

    // the CLI's own names until Claude Code has said which models this account has (Refresh); none without Claude Code
    public static IReadOnlyList<Model> Models { get; private set; } = Exe.Length == 0 ? []
        : WithNewer([.. new[] { "Opus", "Sonnet", "Haiku", "Fable" }.Select(n => new Model(n.ToLowerInvariant(), n, [.. Efforts.Select(e => e.Level)]))]);

    public static IReadOnlyList<Model> WithNewer(IReadOnlyList<Model> models) =>
        [.. models, .. Newer.Where(n => !models.Any(m => m.Id == n.Id || m.Name == n.Name))];

    private static Task? _asked;

    // Once a run, when a writer list is first filled.
    public static void Refresh() => _asked ??= Exe.Length == 0 ? Task.CompletedTask : Task.Run(AskAsync);

    private static string Find()
    {
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin"));
        return folders.Select(f => Path.Combine(f.Trim('"'), "claude.exe")).FirstOrDefault(File.Exists) ?? "";
    }

    // The SDK's "initialize" request lists the account's models; no model is called.
    private static async Task AskAsync()
    {
        try
        {
            var start = new ProcessStartInfo(Exe) { RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() };
            foreach (var arg in new[] { "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--safe-mode", "--strict-mcp-config", "--no-session-persistence" })
                start.ArgumentList.Add(arg);
            using var claude = Process.Start(start)!;
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            try
            {
                await claude.StandardInput.WriteLineAsync("""{"type":"control_request","request_id":"models","request":{"subtype":"initialize"}}""");
                claude.StandardInput.Close();
                while (await claude.StandardOutput.ReadLineAsync(limit.Token) is { } line)
                    if (ReadModels(line) is { Count: > 0 } models)
                    {
                        Models = WithNewer(models);
                        break;
                    }
            }
            finally
            {
                try { claude.Kill(entireProcessTree: true); }
                catch (Exception x) when (x is InvalidOperationException or System.ComponentModel.Win32Exception) { } // it has gone
            }
        }
        catch (Exception x) when (x is IOException or OperationCanceledException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception) { } // the built-in names stay
    }

    // {"type":"control_response","response":{"response":{"models":[{"value","displayName","description":"Opus 5.5 · …","supportedEffortLevels":[…]}]}}}
    public static IReadOnlyList<Model> ReadModels(string line)
    {
        using var doc = JsonDocument.Parse(line);
        if (!(doc.RootElement.TryGetProperty("type", out var type) && type.GetString() == "control_response"
            && doc.RootElement.TryGetProperty("response", out var outer) && outer.TryGetProperty("response", out var inner)
            && inner.TryGetProperty("models", out var models)))
            return [];
        static string Text(JsonElement m, string name) => m.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";
        return [.. models.EnumerateArray().Where(m => Text(m, "value") is not ("" or "default")).Select(m => new Model(Text(m, "value"),
            Text(m, "description").Split('·')[0].Trim() is { Length: > 0 and < 30 } version ? version : Text(m, "displayName"),
            m.TryGetProperty("supportedEffortLevels", out var levels) ? [.. levels.EnumerateArray().Select(l => l.GetString() ?? "")] : []))];
    }
}

public partial class MainWindow
{
    private ComboBox _sbEffort = null!, _vidEffort = null!;
    private FrameworkElement _sbEffortLabel = null!, _vidEffortRow = null!;

    // The Storyboard's Writer and the Video tab's Shot planner lists, here and on the phone: the workers (the Lead first), then
    // Claude's models.
    private List<(string Id, string Name)> WriterChoices()
    {
        ClaudeCode.Refresh();
        return [.. ShotPlanners().Select(k => (k.Role, ChatName(k, k.Role))), .. ClaudeCode.Models.Select(m => ("claude:" + m.Id, "Claude " + m.Name))];
    }

    private static bool IsClaude(string writer) => writer.StartsWith("claude:", StringComparison.Ordinal);

    // What the engine is asked for: a Claude writer carries the effort.
    private string WriterWire(string writer) => IsClaude(writer) ? $"{writer}:{_settings.VideoGen.ClaudeEffort}" : writer;

    // The effort box beside a writer list. One setting for both tabs.
    private ComboBox EffortBox(ComboBox box)
    {
        System.Windows.Automation.AutomationProperties.SetName(box, "Claude effort");
        box.ToolTip = "How hard Claude thinks before it writes: higher is slower and uses more of your plan.";
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedItem is not ComboBoxItem { Tag: string level } || level == _settings.VideoGen.ClaudeEffort)
                return;
            _settings.VideoGen.ClaudeEffort = level;
            VideoSettingsEdited();
            ShowEfforts();
        };
        return box;
    }

    // Each effort box, shown only while its list has a Claude model that takes one.
    private void ShowEfforts()
    {
        void Show(ComboBox box, string writer, params FrameworkElement[] parts)
        {
            var levels = ClaudeCode.Models.FirstOrDefault(m => "claude:" + m.Id == writer)?.Efforts ?? [];
            foreach (var part in parts)
                part.Visibility = levels.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            var items = ClaudeCode.Efforts.Where(e => levels.Contains(e.Level)).Select(e => new ComboBoxItem { Tag = e.Level, Content = e.Name }).ToList();
            box.ItemsSource = items;
            box.SelectedItem = items.FirstOrDefault(i => (string)i.Tag == _settings.VideoGen.ClaudeEffort);
        }
        if (_sbEffort is not null)
            Show(_sbEffort, (_sbWriter.SelectedItem as ComboBoxItem)?.Tag as string ?? "", _sbEffortLabel, _sbEffort);
        if (_vidEffort is not null)
            Show(_vidEffort, ShotPlannerRole(), _vidEffortRow);
    }
}
