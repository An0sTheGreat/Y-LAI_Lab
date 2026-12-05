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

    // Host startup, before serving: every variable's active key into this process's environment, which the engine child inherits.
    internal static void Startup() => ApiKeys.ApplyAll();

    internal static bool IsKeyMode(string[] args) => args.Length > 0 && args[0] is "--keys" or "--set-key" or "--select-key" or "--remove-key";

    // readSecret: the key from stdin (null when none). Returns the exit code.
    internal static int Run(string[] args, Func<string?> readSecret, TextWriter output, TextWriter error)
    {
        var rest = args.Skip(1).ToArray();
        int Fail(string message)
        {
            error.WriteLine(message);
            return 2;
        }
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
                    var key = readSecret();
                    if (string.IsNullOrWhiteSpace(key))
                        return Fail("no key given on stdin.");
                    ApiKeys.Save(rest[0], label, key);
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
            Startup();
            Check(Environment.GetEnvironmentVariable(Name) == Secret, "startup did not put the active key into the environment");

            foreach (var bad in new[] { new[] { "--set-key", "PATH" }, ["--set-key"], ["--set-key", Name, "x", "y"], ["--select-key", Name], ["--select-key", Name, "nope"], ["--remove-key", Name, "nope"], ["--remove-key", "PATH", "x"], ["--keys", "x"] })
                Check(Do(Secret, bad) is (not 0, "", { Length: > 0 } msg) && !msg.Contains(Secret), "bad input was accepted: " + string.Join(' ', bad));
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
