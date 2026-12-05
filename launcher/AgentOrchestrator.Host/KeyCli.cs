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

    // A key option anywhere makes it key mode: the host never starts serving with one present (Run refuses one that is not first).
    internal static bool IsKeyMode(string[] args) => args.Any(a => Options.Contains(a));

    // A label that looks like a key pasted in its place (a known key prefix, or 20+ characters with no spaces mixing letters and digits).
    internal static bool LooksLikeKey(string label) =>
        label.StartsWith("sk-", StringComparison.OrdinalIgnoreCase) || label.StartsWith("tvly-", StringComparison.OrdinalIgnoreCase) ||
        label.Length >= 20 && !label.Any(char.IsWhiteSpace) && label.Any(char.IsLetter) && label.Any(char.IsDigit);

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
            return Fail("a key option must come first: y-lai-lab-host --keys | --set-key ENV_NAME [label] | --select-key ENV_NAME label | --remove-key ENV_NAME label");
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
                        return Fail($"\"{rest[0]}\" is not a valid variable name: letters, digits and _, containing KEY, TOKEN, SECRET or PASSWORD, e.g. OPENROUTER_API_KEY.");
                    var label = rest.Length == 2 ? rest[1] : DefaultLabel;
                    if (!ApiKeys.ValidLabel(label))
                        return Fail("the label must be 1 to 40 characters, without control characters.");
                    if (LooksLikeKey(label.Trim()))
                        return Fail("that label looks like a key. The key goes on stdin, not on the command line: echo KEY | y-lai-lab-host --set-key ENV_NAME [label]");
                    var key = readSecret();
                    if (string.IsNullOrWhiteSpace(key))
                        return Fail("no key given on stdin.");
                    ApiKeys.Save(rest[0], label, key);
                    if (ApiKeys.StoredRef(rest[0], label) is { } stored && SecretStore.FileOf(stored) is { } file)
                        error.WriteLine($"Warning: the keyring (secret-tool) was unavailable, so the key is stored in a file only this user can read: {file}");
                    output.WriteLine($"Saved {rest[0]} as \"{label.Trim()}\" and made it active. Restart the host to use it.");
                    return 0;
                case "--select-key":
                case "--remove-key":
                    if (rest.Length != 2)
                        return Fail($"usage: y-lai-lab-host {args[0]} ENV_NAME label");
                    if (!ApiKeys.ValidName(rest[0]))
                        return Fail($"\"{rest[0]}\" is not a valid variable name.");
                    var name = rest[1].Trim();
                    if (!ApiKeys.Labels(rest[0]).Contains(name))
                        return Fail($"No key named \"{name}\" is saved for {rest[0]}.");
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
            return Console.In.ReadToEnd().Trim();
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
            Program.BeforeServe();
            Check(Environment.GetEnvironmentVariable(Name) == Secret, "startup did not put the active key into the environment");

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
            foreach (var badLabel in new[] { "sk-abcdef", "tvly-x", "abc123def456ghi789jkl", new string('a', 41), "" })
            {
                read = false;
                var code = Run(["--set-key", Name, badLabel], () => { read = true; return Secret; }, new StringWriter(), new StringWriter());
                Check(code == 2 && !read, "a bad label was accepted or the secret was read first: " + badLabel);
            }
            Check(Do(Secret, "--set-key", Name, "sk-abcdef").Err.Contains("stdin"), "the key-looking label hint");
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
