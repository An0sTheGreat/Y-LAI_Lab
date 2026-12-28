using System.IO;
using System.Net.Http;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace AgentOrchestrator;

// One publish on origin/master newer than the running exe: its publish commit, the commit it was built from (the version), its date.
internal sealed record UpdateVersion(string PublishSha, string BuiltFrom, string Date);

// The in-app updater's logic (docs/superpowers/specs/2026-12-04-in-app-updater-design.md): which publishes are newer than the
// running exe's stamp, their CHANGELOG.md notes, and the helper that pulls and restarts once the app has exited.
internal static class Updater
{
    internal const string PublishSubject = "Publish the launcher built from ";
    internal const string NoNotes = "No notes for this version.";

    // "1.1.0+<sha>" (publish.ps1's SourceRevisionId): the 40-hex sha, lowercased; null when there is none.
    internal static string? Stamp(string informationalVersion) =>
        Regex.Match(informationalVersion, @"\+([0-9a-fA-F]{40})(?![0-9a-fA-F])") is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant() : null;

    internal const string AssetName = "Y-LAI-Lab.exe";

    // "owner/repo" from a GitHub origin URL (https, scp-style or ssh, with or without .git); null for anything else.
    internal static string? ReleaseRepo(string originUrl) =>
        Regex.Match(originUrl.Trim(), @"^(?:https://github\.com/|git@github\.com:|ssh://git@github\.com/)([^/\s]+/[^/\s]+?)(?:\.git)?/?$") is { Success: true } m ? m.Groups[1].Value : null;

    internal static string AssetUrl(string repo, string sha7) => $"https://github.com/{repo}/releases/download/app-{sha7}/{AssetName}";

    // Does the exe's ProductVersion carry a stamp starting with sha7 (at least 7 characters)?
    internal static bool StampMatches(string? productVersion, string sha7) =>
        sha7.Length >= 7 && productVersion is not null && Stamp(productVersion) is { } s && s.StartsWith(sha7, StringComparison.OrdinalIgnoreCase);

    // Streams the release asset to target and checks its stamp. (uppercase SHA-256, null) on success; (null, reason) otherwise, target deleted.
    internal static async Task<(string? Hash, string? Error)> DownloadExeAsync(HttpClient http, string url, string target, string sha7, CancellationToken token)
    {
        string? error;
        string? hash = null;
        try
        {
            File.Delete(target);
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                error = "This version's download isn't on GitHub yet. Try again in a few minutes.";
            else if (!response.IsSuccessStatusCode)
                error = $"GitHub answered {(int)response.StatusCode}.";
            else
            {
                await using (var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
                    await (await response.Content.ReadAsStreamAsync(token)).CopyToAsync(file, token);
                error = StampMatches(FileVersionInfo.GetVersionInfo(target).ProductVersion, sha7) ? null : $"The downloaded file isn't version {sha7}.";
                if (error is null)
                    hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(target, token)));
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            error = e.Message;
        }
        if (error is not null)
            try { File.Delete(target); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (hash, error);
    }

    private sealed class StubHandler(System.Net.HttpStatusCode status, string file) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StreamContent(File.OpenRead(file)) });
    }

    // git log lines (%H \x1f %s \x1f %cs, newest first): the publish commits not built from the running stamp, in log order.
    internal static List<UpdateVersion> NewerVersions(string logOutput, string stamp) =>
        logOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split('\x1f'))
            .Where(f => f.Length == 3 && f[1].StartsWith(PublishSubject, StringComparison.Ordinal))
            .Select(f => new UpdateVersion(f[0], f[1][PublishSubject.Length..].Trim().Split(' ', 2)[0].ToLowerInvariant(), f[2])) // the sha, not "(what changed)" after it
            .Where(v => !(v.BuiltFrom.Length >= 7 && stamp.StartsWith(v.BuiltFrom, StringComparison.OrdinalIgnoreCase))) // subjects name the short sha
            .ToList();

    // Each version's notes: the text under the "## <sha7>" heading, up to the next "## "; NoNotes when there is none.
    internal static List<(UpdateVersion Version, string Notes)> Sections(string changelog, IReadOnlyList<UpdateVersion> versions)
    {
        var notes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? key = null;
        var text = new StringBuilder();
        void Flush()
        {
            if (key is not null)
                notes.TryAdd(key, text.ToString().Trim());
        }
        foreach (var line in changelog.Replace("\r", "").Split('\n'))
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                Flush();
                key = line[3..].Trim().Split(' ', 2)[0];
                text.Clear();
            }
            else if (key is not null)
                text.AppendLine(line);
        Flush();
        return versions.Select(v => (v, notes.TryGetValue(v.BuiltFrom.Length >= 7 ? v.BuiltFrom[..7] : v.BuiltFrom, out var n) && n.Length > 0 ? n : NoNotes)).ToList();
    }

    // A section's notes as labelled parts: the text under each "### Desktop App" / "### Web App" heading, in order; a section
    // without them (the older ones) is one part with no label.
    internal static List<(string Label, string Text)> Parts(string notes)
    {
        var parts = Regex.Split(notes.Replace("\r", ""), @"^###\s+(Desktop App|Web App)\s*$", RegexOptions.Multiline);
        if (parts.Length == 1)
            return [("", notes.Trim())];
        var list = parts[0].Trim() is { Length: > 0 } before ? new List<(string, string)> { ("", before) } : [];
        for (var i = 1; i + 1 < parts.Length; i += 2)
            list.Add((parts[i], parts[i + 1].Trim()));
        return list;
    }

    // Windows PowerShell run hidden once the app is closing. It waits for the app to exit, checks exe + ".new" (the download the
    // app stamp-checked) still has the SHA-256 newHash, moves the checkout to publishSha (fetch, then a fast-forward merge unless
    // HEAD already contains it), swaps the new exe in (retried while antivirus holds the old one), copies it over the legacy
    // Agent Orchestrator.exe when that exists, and restarts with its window open (so the user sees it is updated and ready). Any failure deletes the download, writes the reason to
    // failFile and restarts the old exe with --update-failed to show it.
    // An app that hasn't exited after waitSeconds is left alone: no git, no swap (its exe is locked) and no second copy, only the
    // reason in failFile. git never prompts for a sign-in and is stopped after 15 minutes in all, so the app always comes back.
    internal static string HelperScript(int pid, string repo, string exe, string failFile, string publishSha, string newHash, int waitSeconds = 60)
    {
        static string Q(string text) => "'" + text.Replace("'", "''") + "'";
        var legacy = Path.Combine(Path.GetDirectoryName(exe) ?? "", "Agent Orchestrator.exe");
        return $$"""
            $ErrorActionPreference = 'Continue'
            $new = {{Q(exe + ".new")}}
            Wait-Process -Id {{pid}} -Timeout {{waitSeconds}} -ErrorAction SilentlyContinue
            if (Get-Process -Id {{pid}} -ErrorAction SilentlyContinue) {
                Remove-Item -LiteralPath $new -Force -ErrorAction SilentlyContinue
                [IO.File]::WriteAllText({{Q(failFile)}}, "The app didn't close within {{waitSeconds}} s, so nothing was updated.", [Text.Encoding]::UTF8)
                exit 1
            }
            function Fail($why) {
                # the download is the only copy left when the old exe couldn't be put back
                if (Test-Path -LiteralPath {{Q(exe)}}) { Remove-Item -LiteralPath $new -Force -ErrorAction SilentlyContinue }
                [IO.File]::WriteAllText({{Q(failFile)}}, "$why", [Text.Encoding]::UTF8)
                if (Test-Path -LiteralPath {{Q(exe)}}) { Start-Process -FilePath {{Q(exe)}} -ArgumentList '--update-failed', {{Q("\"" + failFile + "\"")}} }
                else {
                    # the old exe couldn't be put back: run it from .old (CreateProcess, as Start-Process won't open a .old file)
                    $psi = New-Object Diagnostics.ProcessStartInfo({{Q(exe + ".old")}}, {{Q("--update-failed \"" + failFile + "\"")}})
                    $psi.UseShellExecute = $false
                    [Diagnostics.Process]::Start($psi) | Out-Null
                }
                exit 1
            }
            if (-not (Test-Path -LiteralPath $new) -or (Get-FileHash -LiteralPath $new -Algorithm SHA256).Hash -ne {{Q(newHash)}}) {
                Fail 'The downloaded update was missing or changed, so nothing was updated.'
            }
            $env:GIT_TERMINAL_PROMPT = '0'; $env:GCM_INTERACTIVE = 'never'
            $deadline = [DateTime]::Now.AddMinutes(15)
            function Invoke-Git($a) {
                $o = [IO.Path]::GetTempFileName(); $e = [IO.Path]::GetTempFileName()
                $p = Start-Process -FilePath git -ArgumentList ('-C ' + {{Q("\"" + repo.TrimEnd('\\') + "\"")}} + ' ' + $a) -NoNewWindow -PassThru -RedirectStandardOutput $o -RedirectStandardError $e
                $h = $p.Handle
                if ($p.WaitForExit([int][Math]::Max(0, ($deadline - [DateTime]::Now).TotalMilliseconds))) { $script:code = $p.ExitCode; $script:out = (Get-Content $o -Raw) + (Get-Content $e -Raw) }
                else { & taskkill.exe /T /F /PID $p.Id | Out-Null; $script:code = -1; $script:out = 'git took longer than 15 minutes and was stopped.' }
                Remove-Item $o, $e -ErrorAction SilentlyContinue
            }
            Invoke-Git 'fetch origin master'
            if ($code -ne 0) { Fail $out }
            Invoke-Git {{Q("merge-base --is-ancestor " + publishSha + " HEAD")}}
            if ($code -ne 0) {
                Invoke-Git {{Q("merge --ff-only " + publishSha)}}
                if ($code -ne 0) { Fail $out }
            }
            # The old exe goes aside first: Move-Item -Force deletes its destination before moving, so a move that then fails would
            # leave no exe at all. On a final failure it comes back before the old exe restarts.
            $old = {{Q(exe + ".old")}}
            $moved = $false
            for ($i = 0; $i -lt 20 -and -not $moved; $i++) {
                try {
                    if (Test-Path -LiteralPath {{Q(exe)}}) { Move-Item -LiteralPath {{Q(exe)}} -Destination $old -Force -ErrorAction Stop }
                    Move-Item -LiteralPath $new -Destination {{Q(exe)}} -ErrorAction Stop; $moved = $true
                }
                catch { $err = $_.Exception.Message; Start-Sleep -Milliseconds 500 }
            }
            if (-not $moved) {
                if (-not (Test-Path -LiteralPath {{Q(exe)}})) { Move-Item -LiteralPath $old -Destination {{Q(exe)}} -ErrorAction SilentlyContinue }
                Fail "The new version was downloaded but couldn't replace the app: $err"
            }
            Remove-Item -LiteralPath $old -Force -ErrorAction SilentlyContinue
            if (Test-Path -LiteralPath {{Q(legacy)}}) { Copy-Item -LiteralPath {{Q(exe)}} -Destination {{Q(legacy)}} -Force -ErrorAction SilentlyContinue }
            & git -C {{Q(repo.TrimEnd('\\'))}} update-index --skip-worktree '--' {{Q("dist/" + Path.GetFileName(exe))}} 2>&1 | Out-Null
            Start-Process -FilePath {{Q(exe)}}
            """;
    }

    // Starts the helper hidden (EncodedCommand: no quoting of the script). False when PowerShell can't be started.
    internal static bool StartHelper(string script, out string error)
    {
        error = "";
        try
        {
            var start = new ProcessStartInfo("powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
            { UseShellExecute = false, CreateNoWindow = true };
            Process.Start(start)?.Dispose();
            return true;
        }
        catch (Exception x) when (x is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            error = x.Message;
            return false;
        }
    }

    // git -C <repo> <args>, no window, no GIT_* variables passed on. (-1, why) when git can't start or runs past the timeout.
    internal static async Task<(int Code, string Output)> Git(string repo, string args, int timeoutMs = 60000)
    {
        var start = new ProcessStartInfo("git", $"-C \"{repo}\" {args}")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToList())
            start.Environment.Remove(name);
        (start.Environment["GIT_TERMINAL_PROMPT"], start.Environment["GCM_INTERACTIVE"]) = ("0", "never"); // a background check never opens a sign-in
        Process process;
        try { process = Process.Start(start) ?? throw new InvalidOperationException("git did not start"); }
        catch (Exception x) when (x is System.ComponentModel.Win32Exception or InvalidOperationException) { return (-1, x.Message); }
        using (process)
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(timeoutMs);
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception) { }
                return (-1, $"git {args} took longer than {timeoutMs / 1000} s");
            }
            return (process.ExitCode, (await output) + (await errors));
        }
    }

    internal static void SelfTest()
    {
        static void Check(bool ok, string label)
        {
            if (!ok)
                throw new InvalidOperationException($"Updater self-test failed: {label}");
        }
        var a = new string('a', 40); var b = new string('b', 40); var c = new string('c', 40);
        Check(Stamp("1.1.0+" + a.ToUpperInvariant()) == a, "stamp");
        Check(Stamp("1.1.0") is null && Stamp("1.1.0+abc") is null, "no stamp");
        var log = string.Join("\n",
            $"p3\u001fPublish the launcher built from {c}\u001f2026-12-06",
            $"x1\u001fSynced build 4: something\u001f2026-12-06",
            $"p2\u001fPublish the launcher built from {b}\u001f2026-12-05",
            $"p1\u001fPublish the launcher built from {a}\u001f2026-12-04");
        var newer = NewerVersions(log, a);
        Check(newer.Select(v => v.BuiltFrom).SequenceEqual([c, b]) && newer[0].PublishSha == "p3" && newer[0].Date == "2026-12-06", "newer");
        Check(NewerVersions("", a).Count == 0, "empty log");
        // real publish subjects name the 7-character sha: the running one is still recognised
        var real = NewerVersions($"p2\u001fPublish the launcher built from {b[..7]}\u001f2026-12-05\np1\u001fPublish the launcher built from {a[..7]}\u001f2026-12-04", a);
        Check(real.Count == 1 && real[0].BuiltFrom == b[..7], "short sha");
        // subjects end with what changed in brackets: the running build is still recognised by its sha alone
        var noted = NewerVersions($"p1Publish the launcher built from {a[..7]} (Vision follows the Lead)2026-12-08", a);
        Check(noted.Count == 0, "subject with a note");
        var md = $"# Changelog\n\n## {c[..7]} — 2026-12-06\n- Third\n\n## {a[..7]} — 2026-12-04\n- First\n";
        var s = Sections(md, newer);
        Check(s.Count == 2 && s[0].Notes == "- Third" && s[1].Notes == NoNotes, "sections");
        // a section with Desktop App / Web App headings splits into the two labelled parts; one without them stays whole
        Check(Parts("### Desktop App\n- A\n\n### Web App\n- B").SequenceEqual([("Desktop App", "- A"), ("Web App", "- B")]), "desktop and web parts");
        Check(Parts("- Third").SequenceEqual([("", "- Third")]), "no parts");
        var script = HelperScript(42, @"C:\Users\O'Neil\Agent Setup", @"C:\Users\O'Neil\Agent Setup\dist\Y-LAI Lab.exe", @"C:\T\fail.txt", b, "ABC123DEF");
        Check(script.Contains(@"'""C:\Users\O''Neil\Agent Setup""'") && !script.Contains("'--tray'") && script.Contains("42"), "helper script");
        Check(script.Contains("merge --ff-only " + b) && script.Contains("merge-base") && script.Contains("--is-ancestor") && !script.Contains("'pull'"), "helper merges the publish");
        Check(script.Contains("ABC123DEF") && script.Contains("Get-FileHash") && script.Contains("--skip-worktree"), "helper verifies the download");
        Check(script.IndexOf("for (", StringComparison.Ordinal) is >= 0 and var loop && script.IndexOf("Move-Item", loop, StringComparison.Ordinal) > loop, "helper retries the swap");
        Check(ReleaseRepo("https://github.com/o/r\n") == "o/r" &&ReleaseRepo("https://github.com/o/r.git") == "o/r" &&
              ReleaseRepo("git@github.com:o/r.git") == "o/r" && ReleaseRepo("ssh://git@github.com/o/r.git") == "o/r", "release repo");
        Check(ReleaseRepo("https://gitlab.com/o/r.git") is null && ReleaseRepo("") is null, "not a GitHub remote");
        Check(AssetUrl("o/r", "abc1234") == "https://github.com/o/r/releases/download/app-abc1234/Y-LAI-Lab.exe", "asset url");
        Check(StampMatches("1.0.0+" + a, a[..7]) && StampMatches("1.0.0+" + a.ToUpperInvariant(), a[..7]), "stamp matches");
        Check(!StampMatches("1.0.0+" + b, a[..7]) && !StampMatches("1.0.0", a[..7]) && !StampMatches(null, a[..7]) && !StampMatches("1.0.0+" + a, "aaa"), "stamp rejects");
        var exe = Environment.ProcessPath!;
        var target = Path.Combine(Path.GetTempPath(), "ylai-selftest-download.exe");
        using var http404 = new HttpClient(new StubHandler(System.Net.HttpStatusCode.NotFound, exe));
        var (h404, e404) = Task.Run(() => DownloadExeAsync(http404, "http://stub/x.exe", target, "abc1234", CancellationToken.None)).GetAwaiter().GetResult(); // off the UI thread: its dispatcher would deadlock the wait
        Check(h404 is null && e404 is not null && e404.Contains("isn't on GitHub yet") && !File.Exists(target), "download 404");
        if (Stamp(FileVersionInfo.GetVersionInfo(exe).ProductVersion ?? "") is { } own) // a build without git has no stamp: skip
        {
            using var http200 = new HttpClient(new StubHandler(System.Net.HttpStatusCode.OK, exe));
            var (hash, err) = Task.Run(() => DownloadExeAsync(http200, "http://stub/x.exe", target, own[..7], CancellationToken.None)).GetAwaiter().GetResult(); // off the UI thread: its dispatcher would deadlock the wait
            Check(err is null && hash == Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(exe))) && File.Exists(target), "download ok");
            File.Delete(target);
            var (hBad, eBad) = Task.Run(() => DownloadExeAsync(http200, "http://stub/x.exe", target, "0000000", CancellationToken.None)).GetAwaiter().GetResult(); // off the UI thread: its dispatcher would deadlock the wait
            Check(hBad is null && eBad is not null && eBad.Contains("isn't version 0000000") && !File.Exists(target), "download wrong stamp");
        }
    }
}
