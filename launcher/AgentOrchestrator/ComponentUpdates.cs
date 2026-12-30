using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentOrchestrator;

// One release between the installed version and the latest: its version ("0.2.28", "b6100"), its date (yyyy-MM-dd), its notes.
internal sealed record ReleaseNote(string Version, string Date, string Body);

// A component with something newer (docs/superpowers/specs/2026-12-07-updates-center-and-strata-popover-design.md, Part 1). Id:
// app|strata|basalt|llama|pi; Notes newest first; Action: "update" (a button runs it) or "steps" (Basalt: rebuild steps only).
internal sealed record ComponentUpdate(string Id, string Name, string Installed, string Latest, List<ReleaseNote> Notes, string Action);

// Where each component's installed version is read. App: the app's own check (MainWindow's, on Updater): the running version, the
// newer publishes and CHANGELOG.md, or null when it can't tell.
internal sealed record ComponentPaths(string StrataCommand, string StrataDataDir, string StrataControlDir, string BasaltDir, string LlamaDir, string PiDir,
    Func<Task<(string Installed, List<UpdateVersion> Newer, string Changelog)?>>? App = null)
{
    internal static ComponentPaths For(AppSettings settings, Func<Task<(string Installed, List<UpdateVersion> Newer, string Changelog)?>>? app)
    {
        var strata = Strata.Command(settings.StrataCommand);
        return new(strata, Strata.DataDir(settings.StrataDataDir, strata),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Strata", "components", "control"),
            Path.GetDirectoryName(Basalt.Exe(settings.BasaltExe)) ?? "", LauncherLogic.LlamaFolder, LauncherLogic.PiFolder, app);
    }
}

// One Update press (the updates window's buttons; the self-test passes fakes). Strata: `strata update --yes` in its terminal (a hidden
// run is never asked; with a model still loaded it changes nothing); llama.cpp and Pi: install(id, latest) (the window's download and npm
// install); Basalt: only opens its building guide. refuse(id): why it can't update now (llama.cpp: a reply or run uses the models), or
// null; checked before anything is asked or stopped. A running Strata or llama-server is stopped only after ask says yes; stop(id)
// returns its error, or null. True when the component was updated; a refusal, a failed stop or a failed Strata update throws with its
// reason. One at a time: a press while an update runs is ignored.
internal sealed class ComponentUpdater(ComponentPaths paths, Func<string, string?> refuse, Func<string, Task<bool>> running, Func<ComponentUpdate, bool> ask,
    Func<string, Task<string?>> stop, Func<string, string, Task<bool>> install, Action<string> open)
{
    internal bool Busy { get; private set; }

    internal static string BuildingGuide(string latest) => $"https://github.com/{ComponentUpdates.BasaltRepo}/blob/v{latest}/docs/building.md";

    internal async Task<bool> RunAsync(ComponentUpdate update)
    {
        if (update.Action == "steps")
        {
            open(BuildingGuide(update.Latest));
            return false;
        }
        if (Busy)
            return false;
        Busy = true;
        try
        {
            if (refuse(update.Id) is { } why)
                throw new InvalidOperationException(why);
            if (await running(update.Id))
            {
                if (!ask(update))
                    return false;
                if (await stop(update.Id) is { } error)
                    throw new InvalidOperationException($"could not stop it: {error}");
            }
            if (update.Id != "strata")
                return await install(update.Id, update.Latest);
            var (code, output) = await Strata.RunAsync(paths.StrataCommand, paths.StrataDataDir, "update", "--yes");
            return code == 0 ? true : throw new InvalidOperationException(Strata.Message(output) ?? $"strata update exited with code {code}");
        }
        finally { Busy = false; }
    }
}

// Which components the app runs on have a newer version, and the notes of every release in between. Only reads: nothing here
// installs anything. get fetches a URL's text (HttpGet; tests pass fixture JSON); a component whose check fails is left out.
internal static class ComponentUpdates
{
    internal const string StrataRepo = "Niko1221/Strata", BasaltRepo = "jesdga95/basalt", LlamaRepo = "ggml-org/llama.cpp", PiRepo = "earendil-works/pi",
        PiRegistryUrl = "https://registry.npmjs.org/@earendil-works%2fpi-coding-agent";
    internal static string ReleasesUrl(string repo) => $"https://api.github.com/repos/{repo}/releases?per_page=30";
    // Where a component's notes are read in full (a link beside them); null for the app (its CHANGELOG).
    internal static string? NotesPage(string id) => id switch
    {
        "strata" => $"https://github.com/{StrataRepo}/releases", "basalt" => $"https://github.com/{BasaltRepo}/releases",
        "llama" => $"https://github.com/{LlamaRepo}/releases", "pi" => $"https://github.com/{PiRepo}/releases", _ => null,
    };

    // A release's notes as the dialog renders them: inline HTML turned into Markdown (HubLogic.CleanReadme), then images (logos,
    // linked badges) dropped, since nothing in the dialog should fetch from the web.
    internal static string NotesMarkdown(string body) =>
        Regex.Replace(Regex.Replace(HubLogic.CleanReadme(body), @"\[!\[[^\]]*\]\([^)]*\)\]\([^)]*\)|!\[[^\]]*\]\([^)]*\)", ""),
            @"\n(?:[ \t]*\n){2,}", "\n\n").Trim();

    // Unauthenticated, with the app's generic name as the User-Agent (GitHub requires one): no keys, nothing about the user.
    private static readonly HttpClient Http = CreateHttp();
    private static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AgentOrchestrator");
        return http;
    }
    internal static Task<string> HttpGet(string url) => Http.GetStringAsync(url);

    // The list without a component (after its update): by id, since a later check's entry is a new instance.
    internal static List<ComponentUpdate> Without(List<ComponentUpdate> list, string id) => list.Where(u => u.Id != id).ToList();

    // The components with something newer, in the order app, Strata, Basalt, llama.cpp, Pi.
    // previous: the last check's list; a component whose check fails keeps its entry there (the icon stays as it was).
    internal static async Task<List<ComponentUpdate>> CheckAsync(Func<string, Task<string>> get, ComponentPaths paths, IReadOnlyList<ComponentUpdate>? previous = null)
    {
        var found = new List<ComponentUpdate>();
        foreach (var (id, check) in new (string, Func<Task<ComponentUpdate?>>)[]
                 {
                     ("app", () => App(paths)), ("strata", () => StrataUpdate(get, paths)), ("basalt", () => BasaltUpdate(get, paths)),
                     ("llama", () => LlamaUpdate(get, paths)), ("pi", () => PiUpdate(get, paths)),
                 })
            try
            {
                if (await check() is { Notes.Count: > 0 } update)
                    found.Add(update);
            }
            catch (Exception) // offline, a changed API, an unreadable file: keep what the last check found; the next check tries again
            {
                if (previous?.FirstOrDefault(u => u.Id == id) is { } kept)
                    found.Add(kept);
            }
        return found;
    }

    private static async Task<ComponentUpdate?> App(ComponentPaths paths)
    {
        if (paths.App is null)
            return null;
        if (await paths.App() is not { } app)
            throw new InvalidOperationException("the app's check could not tell"); // git fetch failed: keep the last result
        if (app.Newer.Count == 0)
            return null;
        var notes = Updater.Sections(app.Changelog, app.Newer)
            .Select(s => new ReleaseNote(s.Version.BuiltFrom[..Math.Min(7, s.Version.BuiltFrom.Length)], s.Version.Date, s.Notes)).ToList();
        return new("app", AppRename.NewName, app.Installed, notes[0].Version, notes, "update");
    }

    private static async Task<ComponentUpdate?> StrataUpdate(Func<string, Task<string>> get, ComponentPaths paths)
    {
        if (!File.Exists(paths.StrataCommand)) // no terminal to run: leftover Control folders alone are no install
            return null;
        var releases = await get(ReleasesUrl(StrataRepo));
        return await InstalledStrata(paths.StrataCommand, paths.StrataDataDir, paths.StrataControlDir, releases) is { } installed
            ? Entry("strata", "Strata", installed, NotesBetween(installed, releases), "update") : null;
    }

    private static async Task<ComponentUpdate?> BasaltUpdate(Func<string, Task<string>> get, ComponentPaths paths) =>
        await InstalledBasalt(paths.BasaltDir) is { } installed
            ? Entry("basalt", "Basalt", LauncherLogic.EngineVersion(installed), NotesBetween(installed, await get(ReleasesUrl(BasaltRepo))), "steps") : null;

    private static async Task<ComponentUpdate?> LlamaUpdate(Func<string, Task<string>> get, ComponentPaths paths) =>
        InstalledLlama(paths.LlamaDir) is { } installed
            ? Entry("llama", "llama.cpp", installed, NotesBetween(installed, await get(LauncherLogic.LlamaReleaseUrl), firstLineOnly: true, prereleases: true), "update") : null;

    // The versions come from npm (what an update installs), their notes from the GitHub releases; notes left blank when GitHub fails.
    private static async Task<ComponentUpdate?> PiUpdate(Func<string, Task<string>> get, ComponentPaths paths)
    {
        if (InstalledPi(paths.PiDir) is not { } installed)
            return null;
        var registry = await get(PiRegistryUrl);
        string releases;
        try { releases = await get(ReleasesUrl(PiRepo)); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { releases = "[]"; }
        return Entry("pi", "Pi", installed, PiNotesBetween(installed, registry, releases), "update");
    }

    private static ComponentUpdate? Entry(string id, string name, string installed, List<ReleaseNote> notes, string action) =>
        notes.Count > 0 ? new(id, name, installed, notes[0].Version, notes, action) : null;

    // The installed Strata release ("0.2.28"): what `strata --version` prints ("strata 0.2.28 (build 0.1.76; ...)"); else the active
    // Control build under %LOCALAPPDATA%\Strata\components\control (active.json, else the newest folder) mapped to its release; else null.
    internal static async Task<string?> InstalledStrata(string command, string dataDir, string controlDir, string releasesJson)
    {
        if (File.Exists(command) && await Strata.RunAsync(command, dataDir, "--version") is { Code: 0 } run &&
            Regex.Match(run.Output, @"^\s*strata\s+v?(\d+(?:\.\d+)+)\s+\(build", RegexOptions.Multiline) is { Success: true } m)
            return m.Groups[1].Value;
        if (!Directory.Exists(controlDir))
            return null;
        string? build = null;
        try { build = JsonNode.Parse(File.ReadAllText(Path.Combine(controlDir, "active.json")))?["version"]?.GetValue<string>(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        build ??= Directory.EnumerateDirectories(controlDir).Select(Path.GetFileName).Where(n => ParseVersion(n!) is not null)
            .MaxBy(n => ParseVersion(n!));
        return build is null ? null : StrataRelease(build, releasesJson);
    }

    // The newest Strata release whose notes name this Control build ("0.1.70", not "0.1.70.1"); null when none does.
    // ponytail: a release that names an older build in passing (an engine that shares its number) wins; then no update shows.
    internal static string? StrataRelease(string build, string releasesJson)
    {
        var named = new Regex($@"(?<![\d.]){Regex.Escape(build)}(?!\.?\d)");
        return Releases(releasesJson).FirstOrDefault(r => named.IsMatch(r.Body)).Version;
    }

    // A Basalt build's version: BUILD.json's (a release archive) or `git describe --tags` of its source ("v0.6.2-516-g60e7b913"); null
    // when the folder is missing or neither says.
    internal static async Task<string?> InstalledBasalt(string sourceDir)
    {
        if (!Directory.Exists(sourceDir))
            return null;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(Path.Combine(sourceDir, "BUILD.json")))?["version"]?.ToString() is { Length: > 0 } version)
                return version;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return await Updater.Git(sourceDir, "describe --tags", 10000) is { Code: 0 } git && git.Output.Trim() is { Length: > 0 } tag ? tag : null;
    }

    // The installed llama-server's build tag ("b6100"): version.txt's first line, written by its download; null when not installed.
    internal static string? InstalledLlama(string llamaDir)
    {
        if (!File.Exists(Path.Combine(llamaDir, "llama-server.exe")))
            return null;
        try { return File.ReadLines(Path.Combine(llamaDir, "version.txt")).FirstOrDefault()?.Trim() is { Length: > 0 } tag ? tag : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // The installed Pi's version (its package.json under node_modules), or null.
    internal static string? InstalledPi(string piDir)
    {
        try { return JsonNode.Parse(File.ReadAllText(Path.Combine(piDir, "node_modules", "@earendil-works", "pi-coding-agent", "package.json")))?["version"]?.ToString(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    // "v0.2.3.1", "b6100", "v0.6.2-516-g60e7b913", "1.4.0" as a four-part version (missing parts 0, so 0.2.28 equals 0.2.28.0); null
    // when it doesn't start with a number.
    internal static Version? ParseVersion(string text)
    {
        var m = Regex.Match(text.Trim(), @"^[vb]?(\d{1,9})(?:\.(\d{1,9}))?(?:\.(\d{1,9}))?(?:\.(\d{1,9}))?");
        int Part(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value) : 0;
        return m.Success ? new Version(Part(1), Part(2), Part(3), Part(4)) : null;
    }

    // A GitHub release list's published releases (drafts left out, and prereleases unless asked: llama.cpp's builds are all
    // prereleases), newest version first.
    private static List<(string Version, Version Parsed, string Date, string Body)> Releases(string releasesJson, bool prereleases = false) =>
        (JsonNode.Parse(releasesJson)?.AsArray() ?? new JsonArray())
            .Where(r => r?["draft"]?.GetValue<bool>() != true && (prereleases || r?["prerelease"]?.GetValue<bool>() != true))
            .Select(r => (Tag: r?["tag_name"]?.ToString() ?? "", Date: r?["published_at"]?.ToString() ?? "", Body: r?["body"]?.ToString() ?? ""))
            .Select(r => (Version: r.Tag.TrimStart('v'), Parsed: ParseVersion(r.Tag), Date: r.Date.Length >= 10 ? r.Date[..10] : r.Date, Body: r.Body.Replace("\r", "").Trim()))
            .Where(r => r.Parsed is not null)
            .OrderByDescending(r => r.Parsed)
            .Select(r => (r.Version, r.Parsed!, r.Date, r.Body))
            .ToList();

    // Every release newer than the installed version, newest first; firstLineOnly (llama.cpp, a build per commit): each body's first
    // line of text. None when the installed version can't be read: nothing is offered as an update then.
    internal static List<ReleaseNote> NotesBetween(string installed, string releasesJson, bool firstLineOnly = false, bool prereleases = false)
    {
        if (ParseVersion(installed) is not { } from)
            return [];
        static string FirstLine(string body) => body.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !l.StartsWith('<')) ?? "";
        return Releases(releasesJson, prereleases).Where(r => r.Parsed > from)
            .Select(r => new ReleaseNote(r.Version, r.Date, firstLineOnly ? FirstLine(r.Body) : r.Body)).ToList();
    }

    // Pi's versions after the installed one up to the registry's latest (no prereleases), newest first, each with its GitHub
    // release's notes ("v1.8.0"); "" for a version with no release.
    internal static List<ReleaseNote> PiNotesBetween(string installed, string registryJson, string releasesJson = "[]")
    {
        var notes = Releases(releasesJson).GroupBy(r => r.Version).ToDictionary(g => g.Key, g => g.First().Body);
        var doc = JsonNode.Parse(registryJson);
        if (ParseVersion(installed) is not { } from || doc?["dist-tags"]?["latest"]?.ToString() is not { } latest || ParseVersion(latest) is not { } to)
            return [];
        var time = doc["time"]?.AsObject();
        return (doc["versions"]?.AsObject().Select(v => v.Key) ?? [])
            .Where(v => !v.Contains('-') && ParseVersion(v) is { } p && p > from && p <= to)
            .OrderByDescending(v => ParseVersion(v))
            .Select(v => new ReleaseNote(v, time?[v]?.ToString() is { Length: >= 10 } t ? t[..10] : "", notes.GetValueOrDefault(v, ""))).ToList();
    }

    internal static void SelfTest()
    {
        static void Check(bool ok, string label)
        {
            if (!ok)
                throw new InvalidOperationException($"ComponentUpdates self-test failed: {label}");
        }
        var notes = NotesMarkdown("# Strata 0.2.45\n\n<p align=\"center\">\n  <picture>\n    <source media=\"(prefers-color-scheme: dark)\" srcset=\"d.svg\">\n    <img src=\"l.svg\" alt=\"Strata\" width=\"340\">\n  </picture>\n</p>\n\n" +
            "<h3 align=\"center\">Run AI locally.</h3>\n\n<p align=\"center\">\n  <a href=\"https://r\"><img src=\"https://b.svg\" alt=\"v0.2.45\"></a>\n</p>\n\n## Highlights\n\n- **Fast** start");
        Check(!notes.Contains('<') && !notes.Contains("svg") && notes.Contains("# Strata 0.2.45") && notes.Contains("Run AI locally.") && notes.Contains("- **Fast** start"),
            $"release notes render without HTML or images: {notes}");
        static string Release(string tag, string date, string body, bool draft = false, bool prerelease = false) =>
            JsonSerializer.Serialize(new { tag_name = tag, published_at = date + "T09:00:00Z", draft, prerelease, body });
        var strata = "[" + string.Join(",",
            Release("v0.2.29", "2026-12-06", "Control 0.1.77", draft: true),
            Release("v0.2.30", "2026-12-07", "Control 0.1.78", prerelease: true),
            Release("v0.2.28", "2026-12-05", "# Strata 0.2.28\r\nControl is 0.1.75.0, the Hy4 engine 0.1.67.\n## Control 0.1.76\nFixes."),
            Release("v0.2.27", "2026-12-04", "# Strata 0.2.27\nControl 0.1.74.4"),
            Release("v0.2.26", "2026-12-04", "Control and the Qwen4 engine are 0.1.74."),
            Release("v0.2.25", "2026-12-03", "Control and every engine are 0.1.73."),
            Release("v0.2.24", "2026-12-02", "Control is 0.1.72; an engine 0.1.70.1 for Linux."),
            Release("v0.2.23", "2026-11-27", "Control and the Inkling engines are 0.1.70. Inkling goes from 0.1.70 to 0.1.71."),
            Release("v0.2.22", "2026-11-25", "Control is 0.1.69."),
            Release("v0.2.0-beta", "2026-10-01", "Control 0.1.40")) + "]";
        // Strata: a terminal build maps to the newest release that names it; the notes of every later release, newest first
        Check(StrataRelease("0.1.70", strata) == "0.2.23" && StrataRelease("0.1.76", strata) == "0.2.28" && StrataRelease("0.1.99", strata) is null, "strata mapping");
        var strataNotes = NotesBetween("0.2.23", strata);
        Check(strataNotes.Select(n => n.Version).SequenceEqual(["0.2.28", "0.2.27", "0.2.26", "0.2.25", "0.2.24"]) &&
              strataNotes[0].Date == "2026-12-05" && strataNotes[0].Body.StartsWith("# Strata 0.2.28\nControl is"), "strata notes");
        Check(NotesBetween("0.2.28", strata).Count == 0 && NotesBetween("0.2.28.0", strata).Count == 0, "strata up to date");
        // Basalt: a source build past v0.6.2 gets the notes of every later release
        var basalt = "[" + string.Join(",", Release("v0.8.0", "2026-12-07", "# 0.8.0 beta", prerelease: true), Release("v0.7.1", "2026-12-06", "# 0.7.1\nA patch release."), Release("v0.7.0", "2026-12-06", "# 0.7.0\nNew."),
            Release("v0.6.2", "2026-12-02", "# 0.6.2")) + "]";
        Check(NotesBetween("v0.6.2-516-g60e7b913", basalt).Select(n => n.Body).SequenceEqual(["# 0.7.1\nA patch release.", "# 0.7.0\nNew."]), "basalt notes");
        // llama.cpp: each newer build's first line (its body starts with "<details open>"); a binary-less v-tag and an older build left out
        var llama = "[" + string.Join(",", Release("b6102", "2026-12-07", "<details open>\n\nCUDA: faster cumsum (#33576)\n\nMore text.\n</details>"),
            Release("v0.8.0", "2026-12-07", "tag"), Release("b6101", "2026-12-06", "vulkan: IQ4_NL matmul (#31764)"), Release("b6100", "2026-12-05", "this build"),
            Release("b6099", "2026-12-04", "older")) + "]";
        Check(NotesBetween("b6100", llama, firstLineOnly: true, prereleases: true).SequenceEqual([new ReleaseNote("b6102", "2026-12-07", "CUDA: faster cumsum (#33576)"),
            new ReleaseNote("b6101", "2026-12-06", "vulkan: IQ4_NL matmul (#31764)")]), "llama notes");
        Check(NotesBetween("unknown", llama).Count == 0, "unreadable installed version");
        // Pi: the registry's versions after 1.4.0 up to dist-tags.latest, no prereleases
        var pi = """
            {"dist-tags":{"latest":"1.6.0"},"versions":{"1.3.0":{},"1.4.0":{},"1.5.0":{},"1.6.0-beta.1":{},"1.6.0":{},"1.7.0":{}},
             "time":{"created":"2026-01-01T00:00:00Z","1.5.0":"2026-11-20T10:00:00Z","1.6.0":"2026-12-01T10:00:00Z"}}
            """;
        Check(PiNotesBetween("1.4.0", pi).SequenceEqual([new ReleaseNote("1.6.0", "2026-12-01", ""), new ReleaseNote("1.5.0", "2026-11-20", "")]), "pi notes");
        Check(PiNotesBetween("1.6.0", pi).Count == 0, "pi up to date");
        var piReleases = "[" + Release("v1.6.0", "2026-12-01", "## Fixes\r\n- Faster.") + "]";
        Check(PiNotesBetween("1.4.0", pi, piReleases).SequenceEqual([new ReleaseNote("1.6.0", "2026-12-01", "## Fixes\n- Faster."), new ReleaseNote("1.5.0", "2026-11-20", "")]), "pi notes from GitHub releases");

        // CheckAsync over a fake install and fake network: the strata --version line, BUILD.json, version.txt, package.json
        var root = Path.Combine(Path.GetTempPath(), "ao-component-updates-" + Guid.NewGuid().ToString("N"));
        var runner = Strata.Runner;
        try
        {
            string Put(string relative, string text)
            {
                var file = Path.Combine(root, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, text);
                return file;
            }
            var command = Put(@"strata\terminal\current\bin\strata.cmd", "");
            var control = Path.Combine(root, "control");
            Put(@"basalt\BUILD.json", """{"version":"v0.6.2-516-g60e7b913"}""");
            Put(@"llama.cpp\llama-server.exe", "");
            Put(@"llama.cpp\version.txt", "b6100\nCUDA 13.1");
            Put(@"pi\node_modules\@earendil-works\pi-coding-agent\package.json", """{"name":"@earendil-works/pi-coding-agent","version":"1.4.0"}""");
            var paths = new ComponentPaths(command, "", control, Path.Combine(root, "basalt"), Path.Combine(root, "llama.cpp"), Path.Combine(root, "pi"));
            var web = new Dictionary<string, string>
            {
                [ReleasesUrl(StrataRepo)] = strata, [ReleasesUrl(BasaltRepo)] = basalt, [LauncherLogic.LlamaReleaseUrl] = llama, [PiRegistryUrl] = pi, [ReleasesUrl(PiRepo)] = piReleases,
            };
            var asked = new List<string>();
            Task<string> Get(string url)
            {
                asked.Add(url);
                return web.TryGetValue(url, out var text) ? Task.FromResult(text) : throw new HttpRequestException("not in the fixture: " + url);
            }
            string[]? versionArgs = null;
            var printed = "strata 0.2.26 (build 0.1.74; python 3.12.15 at C:\\S\\components\\control\\0.1.74\\python\\python.exe)\n";
            Strata.Runner = (_, _, args, _) => { versionArgs = args; return Task.FromResult((0, printed)); };
            // off the UI thread: --self-test runs on the dispatcher, and a continuation posted to it would wait on this very call
            List<ComponentUpdate> Run(ComponentPaths p) => Task.Run(() => CheckAsync(Get, p)).GetAwaiter().GetResult();

            var all = Run(paths);
            Check(all.Select(u => u.Id).SequenceEqual(["strata", "basalt", "llama", "pi"]) && versionArgs is ["--version"], "all components");
            Check(all[0] is { Installed: "0.2.26", Latest: "0.2.28", Action: "update", Notes.Count: 2 }, "strata from --version");
            Check(all[1] is { Installed: "0.6.2 (60e7b91)", Latest: "0.7.1", Action: "steps", Notes.Count: 2 }, "basalt entry");
            Check(all[2] is { Installed: "b6100", Latest: "b6102", Notes.Count: 2 } && all[3] is { Installed: "1.4.0", Latest: "1.6.0", Notes: [{ Body: "## Fixes\n- Faster." }, _] }, "llama and pi entries");

            // --version unreadable (an older terminal): the active Control build mapped through the release notes
            printed = "strata 0.1.70\n";
            Put(@"control\0.1.70\x.txt", "");
            Put(@"control\0.1.69\x.txt", "");
            var mapped = Run(paths)[0];
            Check(mapped is { Id: "strata", Installed: "0.2.23", Latest: "0.2.28" } && mapped.Notes.Select(n => n.Version).SequenceEqual(["0.2.28", "0.2.27", "0.2.26", "0.2.25", "0.2.24"]),
                "strata from the newest Control folder");
            Put(@"control\active.json", """{"version": "0.1.69", "folder": "0.1.69"}""");
            Check(Run(paths)[0] is { Id: "strata", Installed: "0.2.22" }, "strata from active.json");
            Put(@"control\active.json", """{"version": "0.1.99"}""");
            Check(Run(paths)[0].Id == "basalt", "unknown Strata build: no entry");
            Put(@"control\active.json", """{"version": "0.1.69"}""");
            Check(Run(paths with { StrataCommand = Path.Combine(root, "no-terminal.cmd") })[0].Id == "basalt", "no Strata terminal: no entry");

            // up to date: no entry; the app's own check comes first, with its CHANGELOG notes
            printed = "strata 0.2.28 (build 0.1.76; python)\n";
            var a = new string('a', 40); var b = new string('b', 40);
            var withApp = paths with
            {
                App = () => Task.FromResult<(string, List<UpdateVersion>, string)?>(("1.1.0 (" + a[..7] + ")", [new UpdateVersion("p2", b[..7], "2026-12-06")],
                    $"## {b[..7]} - 2026-12-06\n- Newer\n")),
            };
            var app = Run(withApp);
            Check(app.Select(u => u.Id).SequenceEqual(["app", "basalt", "llama", "pi"]) && app[0] is { Latest: "bbbbbbb", Action: "update" } &&
                  app[0].Notes.SequenceEqual([new ReleaseNote("bbbbbbb", "2026-12-06", "- Newer")]), "app entry");

            // offline: nothing at all; not installed: no entry and no request
            Check(Task.Run(() => CheckAsync(_ => throw new HttpRequestException("offline"), withApp with { App = null })).GetAwaiter().GetResult().Count == 0, "offline");
            var earlier = new List<ComponentUpdate> { new("strata", "Strata", "0.2.0", "0.2.28", [new("0.2.28", "", "notes")], "update") };
            Check(Task.Run(() => CheckAsync(_ => throw new HttpRequestException("offline"), withApp with { App = null }, earlier)).GetAwaiter().GetResult() is [{ Id: "strata" }],
                "offline keeps the last check's Strata entry");
            asked.Clear();
            var nowhere = Path.Combine(root, "missing");
            Check(Run(new ComponentPaths(Path.Combine(nowhere, "strata.cmd"), "", nowhere, nowhere, nowhere, nowhere)).Count == 0 && asked.Count == 0, "not installed");

            // Update presses: a running server asks first and No changes nothing; Strata runs `update --yes` through Strata.RunAsync;
            // Pi installs the registry's latest; Basalt opens its building guide; a press while one runs is ignored
            var log = new List<string>();
            var (isRunning, answer) = (true, false);
            var (refusal, stopError) = ((string?)null, (string?)null);
            var pending = new TaskCompletionSource<bool>();
            var updater = new ComponentUpdater(paths, id => refusal, id => Task.FromResult(isRunning), u => { log.Add("ask " + u.Id); return answer; },
                id => { log.Add("stop " + id); return Task.FromResult(stopError); },
                (id, version) => { log.Add($"install {id} {version}"); return id == "llama" ? pending.Task : Task.FromResult(true); }, url => log.Add("open " + url));
            Strata.Runner = (_, _, args, _) => { log.Add("strata " + string.Join(' ', args)); return Task.FromResult((0, "")); };
            bool Press(ComponentUpdate u) => Task.Run(() => updater.RunAsync(u)).GetAwaiter().GetResult();
            Check(!Press(all[0]) && log.SequenceEqual(["ask strata"]), "running Strata: No leaves it running");
            (answer, log) = (true, []);
            Check(Press(all[0]) && log.SequenceEqual(["ask strata", "stop strata", "strata update --yes"]), "Strata: stop after yes, then strata update");
            (isRunning, log) = (false, []);
            Check(Press(all[3]) && log.SequenceEqual(["install pi 1.6.0"]), "Pi installs the registry's latest");
            log = [];
            Check(!Press(all[1]) && log.SequenceEqual(["open https://github.com/jesdga95/basalt/blob/v0.7.1/docs/building.md"]), "Basalt opens its building guide");
            log = [];
            var first = Task.Run(() => updater.RunAsync(all[2]));
            Check(SpinWait.SpinUntil(() => updater.Busy, 5000) && !Press(all[3]) && log.SequenceEqual(["install llama b6102"]), "a second press while one runs is ignored");
            pending.SetResult(true);
            Check(first.GetAwaiter().GetResult() && !updater.Busy, "llama.cpp update finishes");
            Strata.Runner = (_, _, _, _) => Task.FromResult((7, "strata: a model is loaded; nothing was changed"));
            try { Press(all[0]); Check(false, "a failed Strata update throws"); }
            catch (InvalidOperationException x) when (x.Message.Contains("a model is loaded")) { }

            // a llama.cpp update refused (a reply or run uses the models): nothing asked, nothing stopped
            (isRunning, answer, refusal, log) = (true, true, "Wait for the reply or run to finish", []);
            try { Press(all[2]); Check(false, "a refused llama.cpp update throws"); }
            catch (InvalidOperationException x) when (x.Message == refusal) { }
            Check(log.Count == 0 && !updater.Busy, "a refused llama.cpp update: no ask, no stop");
            refusal = null;

            // a failed Strata stop: no update runs, and the stop's error is the reason
            (stopError, log) = ("strata exited with code 1", []);
            Strata.Runner = (_, _, args, _) => { log.Add("strata " + string.Join(' ', args)); return Task.FromResult((0, "")); };
            try { Press(all[0]); Check(false, "a failed Strata stop throws"); }
            catch (InvalidOperationException x) when (x.Message.Contains("strata exited with code 1")) { }
            Check(log.SequenceEqual(["ask strata", "stop strata"]), "a failed Strata stop: no update");
            stopError = null;

            // while `strata update` runs: a status runs (it holds no gate) and a start is refused with plain words; afterwards a start runs
            (isRunning, log) = (false, []);
            var updating = new TaskCompletionSource<(int, string)>();
            Strata.Runner = (_, _, args, _) =>
            {
                lock (log) log.Add("strata " + string.Join(' ', args));
                return args[0] == "update" ? updating.Task : Task.FromResult((0, ""));
            };
            var strataUpdate = Task.Run(() => updater.RunAsync(all[0]));
            Check(SpinWait.SpinUntil(() => Strata.Updating, 5000), "Strata.Updating while strata update runs");
            var start = Task.Run(() => Strata.RunAsync("strata.cmd", "", "launch", "--preset", "Best Speed")).GetAwaiter().GetResult();
            Check(start.Code != 0 && Strata.Message(start.Output) == Strata.UpdatingMessage && !log.Any(l => l.StartsWith("strata launch --preset")),
                "a Strata start is refused while an update runs");
            Check(Task.Run(() => Strata.RunAsync("strata.cmd", "", "launch", "--status")).Wait(5000), "a Strata status runs while an update runs");
            updating.SetResult((0, ""));
            Check(strataUpdate.GetAwaiter().GetResult() && !Strata.Updating, "the update ends: Strata.Updating clears");
            Check(Task.Run(() => Strata.RunAsync("strata.cmd", "", "launch", "--preset", "Best Speed")).GetAwaiter().GetResult().Code == 0, "a start after the update runs");

            // the finished entry leaves the list by id (a later check's entry is a new instance, not equal to the button's)
            var fresh = all.Select(u => u with { Notes = [.. u.Notes] }).ToList();
            Check(Without(fresh, all[0].Id) is var left && left.Count == all.Count - 1 && left.All(u => u.Id != all[0].Id), "removal by id");
        }
        finally
        {
            Strata.Runner = runner;
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
