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

    // Windows PowerShell run hidden once the app is closing: waits for it to exit, pulls, and restarts it in the tray; when the pull
    // fails, the git output goes to failFile and the app restarts with --update-failed to show it.
    // An app that hasn't exited after waitSeconds is left alone: no pull (its exe is locked) and no second copy, only the reason
    // in failFile. The pull never prompts for a sign-in and is stopped after 15 minutes, so the app always comes back.
    internal static string HelperScript(int pid, string repo, string exe, string failFile, int waitSeconds = 60)
    {
        static string Q(string text) => "'" + text.Replace("'", "''") + "'";
        return $$"""
            $ErrorActionPreference = 'Continue'
            Wait-Process -Id {{pid}} -Timeout {{waitSeconds}} -ErrorAction SilentlyContinue
            if (Get-Process -Id {{pid}} -ErrorAction SilentlyContinue) {
                [IO.File]::WriteAllText({{Q(failFile)}}, "The app didn't close within {{waitSeconds}} s, so nothing was updated.", [Text.Encoding]::UTF8)
                exit 1
            }
            $env:GIT_TERMINAL_PROMPT = '0'; $env:GCM_INTERACTIVE = 'never'
            $o = [IO.Path]::GetTempFileName(); $e = [IO.Path]::GetTempFileName()
            $p = Start-Process -FilePath git -ArgumentList '-C', {{Q("\"" + repo.TrimEnd('\\') + "\"")}}, 'pull', '--ff-only', 'origin', 'master' -NoNewWindow -PassThru -RedirectStandardOutput $o -RedirectStandardError $e
            $h = $p.Handle
            if ($p.WaitForExit(900000)) { $code = $p.ExitCode; $out = (Get-Content $o -Raw) + (Get-Content $e -Raw) }
            else { & taskkill.exe /T /F /PID $p.Id | Out-Null; $code = -1; $out = 'git pull took longer than 15 minutes and was stopped.' }
            Remove-Item $o, $e -ErrorAction SilentlyContinue
            if ($code -eq 0) { Start-Process -FilePath {{Q(exe)}} -ArgumentList '--tray' }
            else {
                [IO.File]::WriteAllText({{Q(failFile)}}, "$out", [Text.Encoding]::UTF8)
                Start-Process -FilePath {{Q(exe)}} -ArgumentList '--update-failed', {{Q("\"" + failFile + "\"")}}
            }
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
        var script = HelperScript(42, @"C:\Users\O'Neil\Agent Setup", @"C:\Users\O'Neil\Agent Setup\dist\Agent Orchestrator.exe", @"C:\T\fail.txt");
        Check(script.Contains(@"'""C:\Users\O''Neil\Agent Setup""'") && script.Contains("--ff-only") && script.Contains("'--tray'") && script.Contains("42"), "helper script");
    }
}
