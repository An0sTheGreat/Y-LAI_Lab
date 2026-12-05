using System.Text;

namespace AgentOrchestrator;

// Terminal key management for the host (the phone only reads key status; keys are added on the PC):
//   y-lai-lab-host --keys
//   y-lai-lab-host --set-key ENV_NAME [label]     (the key is read from stdin: hidden prompt on a terminal, or a pipe; never argv)
//   y-lai-lab-host --select-key ENV_NAME label
//   y-lai-lab-host --remove-key ENV_NAME label
// The host applies the saved keys to its environment once, at startup (Startup), so a key changed here reaches the engine
// after the host is restarted. Values are never printed.
internal static class KeyCli
{
    internal const string DefaultLabel = "Default";

    private static readonly string[] Options = ["--keys", "--set-key", "--select-key", "--remove-key"];

    // A key option anywhere (also GNU style, --set-key=NAME) makes it key mode: the host never starts serving with one present
    // (Run refuses one that is not first or not a bare option).
    internal static bool IsKeyMode(string[] args) => args.Any(a => Options.Any(o => a == o || a.StartsWith(o + "=", StringComparison.Ordinal)));

    // What Main calls first: key mode runs the command (Exit is its code, nothing is served); otherwise the saved keys are applied to
    // the environment and serving goes on (Exit is null) with ServeArgs, the arguments Main parses.
    internal static (int? Exit, string[] ServeArgs) Startup(string[] args, Func<string?> readSecret, TextWriter output, TextWriter error)
    {
        if (IsKeyMode(args))
            return (Run(args, readSecret, output, error), args);
        ApiKeys.ApplyAll();
        return (null, args);
    }

    // The argument as shown in a message: never one that looks like a key.
    private static string Shown(string arg) => LooksLikeKey(arg.Trim()) ? "that argument (it looks like a key)" : $"\"{arg}\"";

    // Text that looks like a key pasted in its place: 24+ letters and digits with no separator, or sk-/tvly- followed by 16+ characters.
    internal static bool LooksLikeKey(string text) =>
        text.Length >= 24 && text.All(char.IsAsciiLetterOrDigit) ||
        text.StartsWith("sk-", StringComparison.OrdinalIgnoreCase) && text.Length >= 3 + 16 ||
        text.StartsWith("tvly-", StringComparison.OrdinalIgnoreCase) && text.Length >= 5 + 16;

    // readSecret: the key from stdin (null when none). Returns the exit code.
    internal static int Run(string[] args, Func<string?> readSecret, TextWriter output, TextWriter error)
    {
        var rest = args.Skip(1).ToArray();
        int Fail(string message)
        {
            error.WriteLine(message);
            return 2;
        }
        if (!Options.Contains(args[0]))
            return Fail("a key option must come first, as its own argument (no =): y-lai-lab-host --keys | --set-key ENV_NAME [label] | --select-key ENV_NAME label | --remove-key ENV_NAME label");
        try
        {
            switch (args[0])
            {
                case "--keys":
                    if (rest.Length != 0)
                        return Fail("usage: y-lai-lab-host --keys");
                    return List(output);
                case "--set-key":
                    if (rest.Length is < 1 or > 2)
                        return Fail("usage: echo KEY | y-lai-lab-host --set-key ENV_NAME [label]  (the key is read from stdin, never from the command line)");
                    if (!ApiKeys.ValidName(rest[0]))
                        return Fail($"{Shown(rest[0])} is not a valid variable name: letters, digits and _, containing KEY, TOKEN, SECRET or PASSWORD, e.g. OPENROUTER_API_KEY.");
                    var label = rest.Length == 2 ? rest[1] : DefaultLabel;
                    if (!ApiKeys.ValidLabel(label))
                        return Fail("the label must be 1 to 40 characters, without control characters.");
                    if (LooksLikeKey(label.Trim()))
                        return Fail("that label looks like a key. The key goes on stdin, not on the command line: echo KEY | y-lai-lab-host --set-key ENV_NAME [label]");
                    var key = readSecret();
                    if (string.IsNullOrWhiteSpace(key))
                        return Fail("no key given on stdin.");
                    key = key.EndsWith("\r\n", StringComparison.Ordinal) ? key[..^2] : key.EndsWith('\n') || key.EndsWith('\r') ? key[..^1] : key;
                    if (key.Contains('\n') || key.Contains('\r'))
                        return Fail("the key must be one line.");
                    ApiKeys.Save(rest[0], label, key.Trim());
                    if (ApiKeys.StoredRef(rest[0], label) is { } stored && SecretStore.FileOf(stored) is { } file)
                        error.WriteLine($"Warning: the keyring (secret-tool) was unavailable, so the key is stored in a file only this user can read: {file}");
                    output.WriteLine($"Saved {rest[0]} as \"{label.Trim()}\" and made it active. Restart the host to use it.");
                    return 0;
                case "--select-key":
                case "--remove-key":
                    if (rest.Length != 2)
                        return Fail($"usage: y-lai-lab-host {args[0]} ENV_NAME label");
                    if (!ApiKeys.ValidName(rest[0]))
                        return Fail($"{Shown(rest[0])} is not a valid variable name.");
                    var name = rest[1].Trim();
                    if (!ApiKeys.Labels(rest[0]).Contains(name))
                        return Fail($"No key named {Shown(name)} is saved for {rest[0]}.");
                    if (args[0] == "--select-key")
                        ApiKeys.Select(rest[0], name);
                    else
                        ApiKeys.Remove(rest[0], name);
                    output.WriteLine(args[0] == "--select-key" ? $"{rest[0]}: \"{name}\" is now active. Restart the host to use it." : $"Removed \"{name}\" from {rest[0]}. Restart the host to apply it.");
                    return 0;
            }
        }
        catch (ArgumentException x)
        {
            return Fail(x.Message);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            return Fail("could not read or write the saved keys: " + x.Message);
        }
        return Fail("unknown key option " + args[0]);
    }

    private static int List(TextWriter output)
    {
        var names = ApiKeys.Names();
        foreach (var name in names)
        {
            var active = ApiKeys.Active(name);
            output.WriteLine(name + ": " + string.Join(", ", ApiKeys.Labels(name).Select(l => l == active ? l + " (active)" : l)));
        }
        if (names.Count == 0)
            output.WriteLine("No API keys saved. Add one: echo KEY | y-lai-lab-host --set-key OPENROUTER_API_KEY [label]");
        return 0;
    }

    // The real stdin: a hidden prompt on a terminal, else all of the pipe.
    internal static string? ReadStdin()
    {
        if (Console.IsInputRedirected)
            return Console.In.ReadToEnd();
        Console.Error.Write("API key (hidden): ");
        var sb = new StringBuilder();
        while (Console.ReadKey(intercept: true) is var k && k.Key != ConsoleKey.Enter)
            if (k.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
            else if (!char.IsControl(k.KeyChar)) sb.Append(k.KeyChar);
        Console.Error.WriteLine();
        return sb.ToString().Trim();
    }

    internal static void SelfTest()
    {
        const string Name = "AO_HOSTCLI_API_KEY", Secret = "sk-hostcli-secret-789";
        var (dataBefore, envBefore, runBefore) = (Environment.GetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA"), Environment.GetEnvironmentVariable(Name), SecretStore.RunTool);
        var area = Path.Combine(Path.GetTempPath(), $"host-keys-{Guid.NewGuid():N}");
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("Host self-test: key CLI: " + what);
        }
        (int Code, string Out, string Err) Do(string? secret, params string[] a)
        {
            StringWriter o = new(), e = new();
            return (Run(a, () => secret, o, e), o.ToString(), e.ToString());
        }
        try
        {
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", area);
            SecretStore.RunTool = (_, _) => (1, ""); // no keyring: the user's real one is never touched
            Environment.SetEnvironmentVariable(Name, null);

            Check(Do(null, "--keys") is (0, var empty, "") && empty.Contains("No API keys"), "an empty list failed");
            Check(Do(Secret, "--set-key", Name, "work").Code == 0, "set failed");
            var list = Do(null, "--keys").Out;
            Check(list.Contains(Name) && list.Contains("work (active)") && !list.Contains(Secret), "list shows the variable, the active label and no value");
            Check(Do(Secret + "2", "--set-key", Name, "home").Code == 0 && Do(null, "--keys").Out.Contains("home (active)"), "a second key was not made active");
            Check(Do(null, "--select-key", Name, "work").Code == 0 && ApiKeys.Active(Name) == "work", "select failed");

            Environment.SetEnvironmentVariable(Name, null); // Save and Select set it too: a fresh process starts without it
            StringWriter so = new(), se = new();
            Check(Startup(["--port", "8080"], () => null, so, se) is (null, ["--port", "8080"]) && Environment.GetEnvironmentVariable(Name) == Secret, "startup did not put the active key into the environment and carry on serving");
            Environment.SetEnvironmentVariable(Name, null);
            Check(Startup(["--keys"], () => null, so, se) is (0, _) && Environment.GetEnvironmentVariable(Name) is null, "key mode did not return its exit code without applying keys");
            Check(Startup(["--set-key=" + Name], () => Secret, so, se) is (2, _) && se.ToString().Contains("must come first") && !so.ToString().Contains(Secret), "--set-key=NAME was not refused");

            foreach (var bad in new[] { new[] { "--set-key", "PATH" }, ["--set-key"], ["--set-key", Name, "x", "y"], ["--select-key", Name], ["--select-key", Name, "nope"], ["--remove-key", Name, "nope"], ["--remove-key", "PATH", "x"], ["--keys", "x"] })
                Check(Do(Secret, bad) is (not 0, "", { Length: > 0 } msg) && !msg.Contains(Secret), "bad input was accepted: " + string.Join(' ', bad));
            // no keyring: the CLI says where the key went (a mode-600 file), without the key
            var (fbCode, _, fbErr) = Do(Secret, "--set-key", Name, "fb");
            var fbFile = Path.Combine(area, "secrets", Uri.EscapeDataString(Name + "/fb"));
            Check(fbCode == 0 && fbErr.Contains("keyring") && fbErr.Contains(fbFile) && !fbErr.Contains(Secret), "no warning when the key went to the file fallback");
            if (!OperatingSystem.IsWindows())
                Check(File.GetUnixFileMode(fbFile) == (UnixFileMode.UserRead | UnixFileMode.UserWrite), "the fallback file is not mode 600");
            Check(Do(null, "--remove-key", Name, "fb").Code == 0 && !File.Exists(fbFile), "remove of the fallback key failed");
            // a label is checked before the secret is read; one that looks like a key is refused
            var read = false;
            foreach (var badLabel in new[] { "sk-proj-FAKEabc123def4567890", "tvly-abcdefghijklmnop", "abcdef123456ghijkl789012mn", new string('a', 41), "" })
            {
                read = false;
                var code = Run(["--set-key", Name, badLabel], () => { read = true; return Secret; }, new StringWriter(), new StringWriter());
                Check(code == 2 && !read, "a bad label was accepted or the secret was read first: " + badLabel);
            }
            Check(Do(Secret, "--set-key", Name, "sk-proj-FAKEabc123def4567890").Err.Contains("stdin"), "the key-looking label hint");
            foreach (var okLabel in new[] { "OpenRouter-Personal-2024", "work-laptop-2025-backup", "team_account_number_2", "sk-team" })
            {
                Check(!LooksLikeKey(okLabel) && Do(Secret, "--set-key", Name, okLabel).Code == 0, "a reasonable label was refused: " + okLabel);
                Check(Do(null, "--remove-key", Name, okLabel).Code == 0, "remove of the label failed: " + okLabel);
            }
            // an argument that looks like a key is never echoed back
            const string FakeKey = "sk-proj-FAKEabc123def4567890";
            foreach (var echo in new[] { new[] { "--set-key", FakeKey }, ["--select-key", FakeKey, "x"], ["--remove-key", FakeKey, "x"], ["--select-key", Name, FakeKey], ["--remove-key", Name, FakeKey] })
            {
                var (code, eo, ee) = Do(Secret, echo);
                Check(code == 2 && !(eo + ee).Contains("FAKEabc") && ee.Contains("looks like a key"), "a key-looking argument was echoed or not flagged: " + echo[0]);
            }
            // GNU style --option=value is key mode and refused with usage
            foreach (var gnu in new[] { new[] { "--set-key=" + Name }, ["--port", "8080", "--select-key=" + Name], ["--keys=x"], ["--remove-key=" + Name, "x"] })
                Check(IsKeyMode(gnu) && Do(Secret, gnu) is (2, "", { Length: > 0 } gm) && gm.Contains("must come first") && !gm.Contains(Secret), "an --option=value was not refused: " + gnu[^1]);
            // the key must be one line (one trailing newline is fine)
            Check(Do(Secret + "\r\n", "--set-key", Name, "nl").Code == 0 && Do(null, "--remove-key", Name, "nl").Code == 0, "a trailing newline was refused");
            Check(Do(Secret + "\nmore", "--set-key", Name, "ml") is (2, "", var mlErr) && mlErr.Contains("one line") && !mlErr.Contains(Secret) && !ApiKeys.Labels(Name).Contains("ml"), "a multi-line key was accepted");
            // a key option that is not first never reaches serving
            foreach (var late in new[] { new[] { "--port", "8080", "--keys" }, ["x", "--set-key", Name] })
                Check(IsKeyMode(late) && Do(Secret, late) is (2, "", { Length: > 0 }), "a key option that is not first was not refused: " + string.Join(' ', late));
            Check(!IsKeyMode(["--port", "8080"]), "serving args are not key mode");
            SecretStore.RunTool = (_, _) => (0, ""); // a keyring that takes the key: no warning
            Check(Do(Secret, "--set-key", Name, "kr") is (0, _, ""), "a warning although the keyring took the key");
            SecretStore.RunTool = (_, _) => (1, "");
            Check(Do(null, "--remove-key", Name, "kr").Code == 0, "remove of the keyring key failed");
            Check(Do("  ", "--set-key", Name).Code != 0 && Do(null, "--set-key", Name).Code != 0, "an empty key was accepted");

            Check(Do(null, "--remove-key", Name, "work").Code == 0 && Do(null, "--remove-key", Name, "home").Code == 0 && ApiKeys.Labels(Name).Count == 0, "remove failed");
            Check(Do(null, "--keys").Out.Contains("No API keys"), "list after remove");
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENT_ORCHESTRATOR_DATA", dataBefore);
            Environment.SetEnvironmentVariable(Name, envBefore);
            SecretStore.RunTool = runBefore;
            try { Directory.Delete(area, true); } catch (IOException) { }
        }
    }
}
