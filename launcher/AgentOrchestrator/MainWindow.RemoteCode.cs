using System.IO;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AgentOrchestrator;

// A remote code chat's panels (Remote mode): its files, changes, a file or diff, and the run log, read from the primary's
// /api/code/{id} routes as the phone's Files pane reads them (web/js/code.js), shown in the right column in place of the
// worker rail. Read-only like the phone's: no edit, save, revert, run or "open here" control, and never this PC's editor or
// a file of this PC's at the primary's paths. Read on opening (hello) and at a turn's or a run task's end; live run events
// add lines to the run log. Nothing is written to this PC's store.
public partial class MainWindow
{
    // A project run's events on the primary that only the run log shows (the phone's runLine). They never go to _lines, where
    // DrainLines would take them for a run of this PC's (its run view and .run.txt), so they stay out of RemoteShown.
    private static readonly HashSet<string> RemoteRunEvents = ["model", "task_start", "resume", "message", "verdict", "task", "task_end", "complete"];

    // A code chat of the primary's opened (OpenRemoteChat): the panels start empty and show; its hello reads them.
    private void RemoteCodeOpened()
    {
        RemoteCodeClear();
        ShowColumnPage(RemoteCodePanel);
    }

    // It closed (the _remote setter): the panels empty, the column goes back to the rail, the header follows this PC's folder.
    private void RemoteCodeClosed()
    {
        RemoteCodeClear();
        if (RemoteCodePanel.IsVisible && _remote is not { Code: true }) // another code chat opening keeps the column
            ShowWorkerRail();
        RefreshCodeFolder();
    }

    private void RemoteCodeClear()
    {
        RemoteFilesList.Children.Clear();
        RemoteChangesList.Children.Clear();
        RemoteFilesDir.Text = RemoteRunLog.Text = RemoteViewText.Text = "";
        RemoteViewTitle.Visibility = RemoteViewText.Visibility = RemoteCodeNote.Visibility = Visibility.Collapsed;
    }

    private void RemoteCodeClose_Click(object sender, RoutedEventArgs e) => ShowWorkerRail();

    // The title bar's Editor while a code chat of the primary's is open: these panels, never this PC's editor.
    private void ToggleRemoteCodePanel()
    {
        if (RemoteCodePanel.IsVisible && WorkerRail.Visibility != Visibility.Visible) // (a closing slide still shows it over the rail)
            ShowWorkerRail();
        else
            ShowColumnPage(RemoteCodePanel);
    }

    // An event of the open code chat (RemoteEvent, or the pump for RemoteRunEvents).
    private void RemoteCodeEvent(RemoteChat r, JsonObject e)
    {
        if (_remote != r || !r.Code)
            return;
        if (RemoteRunLine(e) is { } line)
            RemoteRunLog.Text += (RemoteRunLog.Text.Length > 0 ? "\n" : "") + line;
        if (e["e"]?.ToString() is "hello" or "done" or "saved" or "task_end" or "complete")
            Forget(RefreshRemoteCode(r));
    }

    // ponytail: overlapping reads (a hello then a done) both apply, the last to answer wins; a read counter if that ever shows.
    private async Task RefreshRemoteCode(RemoteChat r)
    {
        try
        {
            var snap = await r.Client.CodeAsync(r.Id);
            if (_remote != r)
                return;
            r.Folder = snap["folder"]?.ToString() ?? "";
            RemoteCodeTitle.Text = $"ON {r.Name.ToUpperInvariant()}";
            ShowCodeFolderName(r.Folder);
            await ShowRemoteFiles(r, r.Dir);
            var changes = await r.Client.CodeAsync(r.Id, "changes");
            var log = await r.Client.CodeAsync(r.Id, "runlog");
            if (_remote != r)
                return;
            RemoteChangesList.Children.Clear();
            foreach (var c in changes["files"]?.AsArray().OfType<JsonObject>() ?? [])
            {
                var (path, msg) = (c["path"]?.ToString() ?? "", c["msg"]?.ToString() ?? "");
                RemoteChangesList.Children.Add(RemoteFileRow("change:" + path, Leaf(path), $"+{c["added"]} −{c["removed"]}", () => ShowRemoteView(r, Leaf(path), "diff", [("path", path), ("msg", msg)],
                    d => string.Join("\n", (d["lines"]?.AsArray().OfType<JsonObject>() ?? []).Select(l => $"{l["kind"]} {l["num"]}\t{l["text"]}")))));
            }
            if (RemoteChangesList.Children.Count == 0)
                RemoteChangesList.Children.Add(new TextBlock { Text = "No changes from the model yet.", Foreground = (Brush)FindResource("Muted") });
            RemoteRunLog.Text = log["text"]?.ToString() ?? "";
            RemoteCodeNote.Visibility = Visibility.Collapsed;
        }
        catch (Exception x) when (x is HttpRequestException or RemoteUnavailableException) { RemoteCodeFailed(r, x); }
    }

    // A folder of the chat's (dir "": its own folder): ".." while below the chat's folder, then its folders and files.
    private async Task ShowRemoteFiles(RemoteChat r, string dir)
    {
        var listing = await r.Client.CodeAsync(r.Id, "files", [("dir", dir)]);
        if (_remote != r)
            return;
        r.Dir = listing["dir"]?.ToString() ?? "";
        RemoteFilesDir.Text = r.Dir;
        RemoteFilesList.Children.Clear();
        if (r.Folder.Length > 0 && r.Dir.TrimEnd('\\', '/').Length > r.Folder.TrimEnd('\\', '/').Length && Path.GetDirectoryName(r.Dir.TrimEnd('\\', '/')) is { } up)
            RemoteFilesList.Children.Add(RemoteFileRow("dir:" + up, "..", "", () => Browse(up)));
        foreach (var f in listing["entries"]?.AsArray().OfType<JsonObject>() ?? [])
        {
            var path = f["path"]?.ToString() ?? "";
            RemoteFilesList.Children.Add(f["dir"]?.GetValue<bool>() == true
                ? RemoteFileRow("dir:" + path, f["name"] + "\\", "", () => Browse(path))
                : RemoteFileRow("file:" + path, f["name"]?.ToString() ?? "", $"{f["size"]} B", () => ShowRemoteView(r, Leaf(path), "file", [("path", path)], t => t["text"]?.ToString() ?? "")));
        }
        async Task Browse(string to)
        {
            try { await ShowRemoteFiles(r, to); }
            catch (Exception x) when (x is HttpRequestException or RemoteUnavailableException) { RemoteCodeFailed(r, x); }
        }
    }

    // A file's text or a change's diff, read from the primary, in the read-only box under the lists.
    private async Task ShowRemoteView(RemoteChat r, string title, string part, (string, string?)[] query, Func<JsonObject, string> text)
    {
        try
        {
            var answer = await r.Client.CodeAsync(r.Id, part, query);
            if (_remote != r)
                return;
            RemoteViewTitle.Text = title.ToUpperInvariant();
            RemoteViewText.Text = text(answer);
            RemoteViewTitle.Visibility = RemoteViewText.Visibility = Visibility.Visible;
        }
        catch (HttpRequestException x) when (x.StatusCode == System.Net.HttpStatusCode.UnsupportedMediaType) { Toast("Not a text file"); }
        catch (Exception x) when (x is HttpRequestException or RemoteUnavailableException) { RemoteCodeFailed(r, x); }
    }

    private void RemoteCodeFailed(RemoteChat r, Exception x)
    {
        if (_remote != r)
            return;
        RemoteCodeNote.Text = $"Could not read this chat's files on {r.Name}: {x.Message}";
        RemoteCodeNote.Visibility = Visibility.Visible;
    }

    // A row: the name, a muted note at the right; a click reads it from the primary (Tag "dir:", "file:" or "change:" + its path).
    private Button RemoteFileRow(string tag, string name, string note, Func<Task> open)
    {
        var right = new TextBlock { Text = note, FontSize = 11, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(right, Dock.Right);
        var row = new Button { Style = (Style)FindResource("GhostButton"), Tag = tag, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6, 3, 6, 3),
            ToolTip = tag[(tag.IndexOf(':') + 1)..], Content = new DockPanel { Children = { right, new TextBlock { Text = name, FontFamily = AppFonts.Mono, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis } } } };
        row.Click += (_, _) => Forget(open());
        return row;
    }

    private static string Leaf(string path) => Path.GetFileName(path.TrimEnd('\\', '/')) is { Length: > 0 } name ? name : path;

    // The phone's runLine (web/js/code.js): an engine event as a run-log line; null: not shown there.
    internal static string? RemoteRunLine(JsonObject ev)
    {
        static string Cap(string s) => s.Length > 200 ? s[..200] : s;
        static string First(JsonNode? t) => Cap((t?.ToString() ?? "").Trim().Split('\n')[0]);
        switch (ev["e"]?.ToString())
        {
            case "model": return string.Join(" · ", new[] { ev["role"]?.ToString(), ev["id"]?.ToString() }.Where(s => !string.IsNullOrEmpty(s)));
            case "task_start": return "TASK";
            case "resume": return $"RESUME {ev["id"]}{(ev["round"] is { } round ? " · round " + round : "")}";
            case "tool": return "TOOL " + Cap($"{ev["name"]} {(ev["args"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : ev["args"]?.ToJsonString() ?? "{}")}");
            case "message": return First(ev["text"]) is { Length: > 0 } m ? "RESPONSE " + m : null;
            case "verdict": return First(ev["verdict"]) is { Length: > 0 } v2 ? v2 : "VERDICT";
            case "task": return $"Item {ev["id"]} {ev["outcome"]?.ToString() ?? "recorded"}";
            case "complete": return First(ev["summary"]) is { Length: > 0 } c ? c : "Project complete";
            default: return null;
        }
    }
}
