using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace AgentOrchestrator;

// Speech out on the desktop: the speak button on each Chat/Code reply (it turns into Stop while that reply reads; one player, so a
// second reply's speak ends the first), Read replies aloud (a finished reply in the conversation shown, with its worker's voice),
// and the engine, voices and custom blends behind the web tab (AppSettings.Tts and CustomVoices). Speech stops on Stop, a new reply,
// switching view or conversation (ShowView), the window hiding to the tray or closing; the player releases the device then.
public partial class MainWindow
{
    private SpeechPlayer? _speechPlayer; // made on first use; --ui-smoke puts one with a stub engine and a fake output here
    private bool _speechTest;            // --ui-smoke: the stub needs no downloaded model
    private Button? _speakingButton;     // the reply reading now (its button shows Stop); null: idle or a settings preview
    private int _readGeneration;         // each Read's number: only the newest one puts its button back when it ends
    private const string SpeakGlyph = "", StopGlyph = "";

    private SpeechPlayer Player => _speechPlayer ??= new SpeechPlayer();

    // ---- the speak button and reading

    private Button SpeakButton(ChatReply reply)
    {
        var button = GlyphButton(SpeakGlyph, "Read aloud");
        button.Tag = "speak";
        button.Click += (_, _) =>
        {
            if (_speakingButton == button)
                StopSpeaking();
            else
                Read(button, reply.Final ?? reply.AnswerText.ToString(), VoiceFor(reply.Role));
        };
        return button;
    }

    private Button GlyphButton(string glyph, string tip)
    {
        var text = new TextBlock { Text = glyph, FontSize = 12 };
        text.SetResourceReference(StyleProperty, "RailGlyph");
        var button = new Button { Content = text, Width = 24, Height = 24, Padding = new Thickness(0), ToolTip = tip, Cursor = Cursors.Hand };
        button.SetResourceReference(StyleProperty, "GhostButton");
        AutomationProperties.SetName(button, tip);
        return button;
    }

    private static void ShowSpeaking(Button button, bool on)
    {
        ((TextBlock)button.Content).Text = on ? StopGlyph : SpeakGlyph;
        button.Tag = on ? "stop" : "speak";
        button.ToolTip = on ? "Stop reading" : "Read aloud";
    }

    // Read replies aloud: a reply that finished in the conversation shown (FinishChatTurn), with its worker's voice.
    private void ReadFinished(ChatReply reply)
    {
        if (_settings.Tts.AutoRead && !InCall) // a call speaks its replies itself
            Read(reply.Speak, reply.Final ?? reply.AnswerText.ToString(), VoiceFor(reply.Role));
    }

    // The worker's own voice when set, else the main one.
    // With Kokoro as the engine, a worker's Chatterbox voice reads with its Kokoro stand-in.
    private VoiceChoice VoiceFor(string role)
    {
        var voice = VoiceChoice.Find(_settings.Tts.WorkerVoices.TryGetValue(role, out var v) && v.Length > 0 ? v : _settings.Tts.Voice, _settings.CustomVoices);
        return _settings.Tts.Engine == "kokoro" ? voice.Kokoro : voice;
    }

    // Reads markdown aloud (the reading rules, then sentence by sentence); button, when a reply's, shows Stop meanwhile. Longer than
    // MaxChars asks first. A missing model, a missing speaker or an engine error is a toast and back to idle.
    private async void Read(Button? button, string markdown, VoiceChoice voice)
    {
        if (!_speechTest && !TtsModels.Ready)
        {
            Toast("Download the voice model in Text to Speech");
            return;
        }
        var s = _settings.Tts;
        string text;
        try { text = SpeechText.ForSpeech(markdown, s); }
        catch (Exception exception) // async void: an escape would be the app's error box
        {
            Log($"Reading aloud failed: {exception.Message}");
            Toast("Reading aloud failed: " + exception.Message, "#FF667A");
            return;
        }
        if (text.Length == 0)
        {
            Toast("Nothing to read");
            return;
        }
        if (text.Length > s.MaxChars && Choose("Read aloud", $"Read all {text.Length:N0} characters?", ("Read all", "all")) is null)
            return;
        if (Tts.Weights(voice).note is { } note)
            Toast(note, "#F7C873");
        StopSpeaking();
        StudioHalt(); // the Studio's take stays
        var generation = ++_readGeneration;
        _speakingButton = button;
        if (button is not null)
            ShowSpeaking(button, true);
        try { await Player.Speak(SpeechText.Sentences(text), voice, s, CancellationToken.None); }
        catch (Exception exception)
        {
            Log($"Reading aloud failed: {exception.Message}");
            Toast(exception is InvalidOperationException ? exception.Message : "Reading aloud failed: " + exception.Message, "#FF667A");
        }
        if (generation == _readGeneration) // not taken over by a newer read meanwhile (the same reply's again too)
        {
            _speakingButton = null;
            if (button is not null)
                ShowSpeaking(button, false);
        }
    }

    // Idempotent: the player stops (the device is released when its Speak ends) and the button goes back to speak.
    // A call's reply is not stopped here (switching views, a new reply...): only the call's own interrupt or end stops it.
    private void StopSpeaking()
    {
        if (_callSentences is null)
            _speechPlayer?.Stop();
        _cbPlayer?.Stop(); // a Chatterbox voice's preview
        if (_speakingButton is { } button)
            ShowSpeaking(button, false);
        _speakingButton = null;
    }

    // ---- the engine (TtsSettings.Engine)

    // The main voice becomes the engine's: the one it had before (OtherVoice) while it still exists, else for Chatterbox the
    // voice whose stand-in is the Kokoro voice in use (or Default), for Kokoro the Chatterbox voice's stand-in.
    private void SetEngine(string engine)
    {
        var t = _settings.Tts;
        if (t.Engine != engine)
        {
            var kokoroNames = _settings.CustomVoices.Select(c => c.Name).Concat(Tts.Voices.Select(v => v.Name));
            var names = engine == "chatterbox" ? ChatterboxNames().Select(n => VoiceChoice.ChatterboxPrefix + n) : kokoroNames;
            var voice = names.FirstOrDefault(n => n == t.OtherVoice)
                ?? (engine == "chatterbox"
                    ? VoiceChoice.ChatterboxPrefix + (_settings.ChatterboxVoices.FirstOrDefault(c => c.Fallback == t.Voice)?.Name ?? "Default")
                    : VoiceChoice.Find(t.Voice, _settings.CustomVoices).Chatterbox?.Fallback ?? Tts.Default);
            StopSpeaking();
            (t.OtherVoice, t.Voice, t.Engine) = (t.Voice, voice, engine);
            _settings.Save();
            FillVoicePickers();
        }
    }


    // "af_heart" → "Heart (af_heart)"; a custom voice keeps its name.
    private static string VoiceLabel(string name) =>
        Tts.Voices.Any(v => v.Name == name) ? $"{char.ToUpper(name[3])}{name[4..]} ({name})" : name;

    // A voice was added, renamed or removed, or the engine changed: the web tab's voice lists follow.
    private void FillVoicePickers() => PushReading();

    // A picker's choices (Tag, Content): a worker's start with "Same as the main voice" and list both engines; the main one
    // lists the engine's only. The web tab's reading.get lists the same.
    private List<(string Id, string Name)> VoiceItems(bool worker)
    {
        var items = new List<(string, string)>();
        if (worker)
            items.Add(("", "Same as the main voice"));
        var (kokoro, chatterbox) = (worker || _settings.Tts.Engine == "kokoro", worker || _settings.Tts.Engine == "chatterbox");
        foreach (var c in _settings.CustomVoices.Where(_ => kokoro))
            items.Add((c.Name, c.Name + " (custom)"));
        foreach (var name in ChatterboxNames().Where(_ => chatterbox))
            items.Add(("cb:" + name, name + " (Chatterbox)"));
        foreach (var v in Tts.Voices.Where(_ => kokoro))
            items.Add((v.Name, $"{VoiceLabel(v.Name)} · {v.Language}"));
        return items;
    }

    // Saves a blend (replacing: the saved voice it was edited from). Null when saved, else the reason: no name, a
    // built-in's name (it would read as that voice), another custom's name, or fewer than two voices with weight.
    private string? SaveBlend(string name, Dictionary<string, double> mix, string? replacing)
    {
        string? problem = name.Length == 0 ? "Name the custom voice"
            : Tts.Voices.Any(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ? $"\"{name}\" is a built-in voice's name: choose another"
            : _settings.CustomVoices.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && c.Name != replacing) ? $"A custom voice is already called \"{name}\""
            : ChatterboxNames().Any(c => c.Equals(name, StringComparison.OrdinalIgnoreCase)) ? $"A Chatterbox voice is already called \"{name}\""
            : mix.Count(kv => kv.Value > 0) is < 2 or > 4 ? "Blend two to four voices, each with some weight"
            : null;
        if (problem is not null)
            return problem;
        var voice = new CustomVoice { Name = name, Mix = mix.Where(kv => kv.Value > 0).ToDictionary() };
        var at = _settings.CustomVoices.FindIndex(c => c.Name == replacing);
        if (at >= 0)
        {
            _settings.CustomVoices[at] = voice;
            Repoint(replacing!, name);
        }
        else
            _settings.CustomVoices.Add(voice);
        _settings.Save();
        FillVoicePickers();
        return null;
    }

    private string? RenameVoice(string from, string to)
    {
        var custom = _settings.CustomVoices.First(c => c.Name == from);
        return SaveBlend(to, custom.Mix, from);
    }

    private void DeleteVoice(string name)
    {
        if (Choose("Delete custom voice", $"Delete \"{name}\"?", ("Delete", "delete")) is not null)
            DeleteVoiceNow(name);
    }

    // The delete once confirmed (here or in the web tab's Voices).
    private void DeleteVoiceNow(string name)
    {
        _settings.CustomVoices.RemoveAll(c => c.Name == name);
        Repoint(name, null);
        _settings.Save();
        FillVoicePickers();
    }

    // A renamed voice stays chosen where it was; a deleted one goes back to its engine's default (main) or to the main voice (a worker).
    private void Repoint(string from, string? to)
    {
        var t = _settings.Tts;
        if (t.Voice == from)
            t.Voice = to ?? (TtsSettings.EngineOf(from) == "chatterbox" ? VoiceChoice.ChatterboxDefault : Tts.Default);
        foreach (var role in t.WorkerVoices.Where(kv => kv.Value == from).Select(kv => kv.Key).ToList())
            if (to is null)
                t.WorkerVoices.Remove(role);
            else
                t.WorkerVoices[role] = to;
    }

}

// --ui-smoke: a stub engine and a fake output (never real audio). The speak button is on each reply and turns into Stop; a second
// reply's speak stops the first; Stop (the button, ShowView) stops; Read replies aloud reads a finished reply only when on, with
// its worker's voice; over MaxChars asks first; a blend saves, renames and deletes and shows in the voice pickers; a built-in's
// name is refused; the settings persist (AppSettings.Load); the voice model choice (Full quality / Compact) is Ready per build and switches.
public partial class MainWindow
{
    private async Task<bool> SpeakOutSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine($"ui-smoke: speak out: {what}"); return false; }
        var (player, test, choice) = (_speechPlayer, _speechTest, _codeChoice);
        var saved = System.Text.Json.JsonSerializer.Serialize(_settings.Tts);
        var savedVoices = _settings.CustomVoices.ToList();
        var spoken = new List<string>();
        float[] Stub(string text, VoiceChoice voice, float speed, CancellationToken ct)
        {
            lock (spoken)
                spoken.Add($"{voice.Name}|{text}");
            return new float[Tts.Rate / 2]; // half a second: the fake output plays it in about 25 ms
        }
        int Count() { lock (spoken) return spoken.Count; }
        async Task<bool> Until(Func<bool> done)
        {
            for (var i = 0; i < 50 && !done(); i++)
                await Task.Delay(40);
            return done();
        }
        _speechPlayer = new SpeechPlayer(Stub, () => new Tts.FakeOutput());
        _speechTest = true;
        try
        {
            NewChat_Click(this, new RoutedEventArgs());
            ShowView(chat: true);
            var longText = string.Join(" ", Enumerable.Range(0, 300).Select(i => $"Sentence {i} here."));
            var (turn, current, replies) = (_turn, _reply, new List<ChatReply>());
            _turn = _chat;
            foreach (var final in new[] { longText, "Reply two. It is short." })
            {
                var made = AddReply("planner");
                (made.Final, made.Footer.Visibility) = (final, Visibility.Visible);
                replies.Add(made);
            }
            (_turn, _reply) = (turn, current);
            if (replies.Count != 2 || replies.Any(r => r.Speak.Parent != r.Footer || (string)r.Speak.Tag != "speak"))
                return Fail($"no speak button on each reply's footer: {replies.Count} replies, tags {string.Join(",", replies.Select(r => r.Speak?.Tag))}, in footer {string.Join(",", replies.Select(r => r.Speak?.Parent == r.Footer))}");
            var (a, b) = (replies[0].Speak, replies[1].Speak);
            _settings.Tts.MaxChars = 100_000;
            a.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            if ((string)a.Tag != "stop" || !await Until(() => Count() > 2))
                return Fail("speak did not turn into Stop, or nothing was read");
            b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            if ((string)a.Tag != "speak" || (string)b.Tag != "stop")
                return Fail("a second reply's speak did not take over the button");
            if (!await Until(() => (string)b.Tag == "speak") || Count() >= 300 || !spoken[^1].EndsWith("It is short."))
                return Fail($"the second reply did not stop the first ({Count()} read, last {spoken[^1]})");
            spoken.Clear();
            a.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Until(() => Count() > 1);
            a.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); // Stop
            var stoppedAt = Count();
            await Task.Delay(300);
            if ((string)a.Tag != "speak" || _speechPlayer.Speaking || Count() > stoppedAt + 1)
                return Fail("Stop did not stop");
            a.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            ShowView(chat: false);
            await Task.Delay(200);
            if ((string)a.Tag != "speak" || _speechPlayer.Speaking)
                return Fail("switching view did not stop");
            ShowView(chat: true);
            // Read replies aloud: off reads nothing; on reads with the worker's voice
            spoken.Clear();
            _settings.Tts.AutoRead = false;
            ReadFinished(replies[1]);
            await Task.Delay(200);
            if (Count() != 0)
                return Fail("auto-read spoke while off");
            (_settings.Tts.AutoRead, _settings.Tts.WorkerVoices["planner"]) = (true, "bm_george");
            ReadFinished(replies[1]);
            if (!await Until(() => (string)b.Tag == "speak" && Count() == 2) || !spoken.All(s => s.StartsWith("bm_george|")))
                return Fail($"auto-read on: [{string.Join(" / ", spoken)}]");
            // over MaxChars asks once; Cancel reads nothing
            spoken.Clear();
            var asked = 0;
            _codeChoice = title => { asked++; return null; };
            _settings.Tts.MaxChars = 10;
            a.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(200);
            if (asked != 1 || Count() != 0 || (string)a.Tag != "speak")
                return Fail($"over MaxChars: asked {asked}, read {Count()}");
            // custom voices: a built-in's name refused; save, rename (the choice follows), delete (back to the default)
            _codeChoice = _ => "delete";
            var mix = new Dictionary<string, double> { ["af_bella"] = 0.5, ["af_sky"] = 0.5 };
            if (SaveBlend("AF_Heart", mix, null) is null || _settings.CustomVoices.Any(c => c.Name == "AF_Heart"))
                return Fail("a built-in voice's name was accepted");
            // the lists the page gets: a worker row is there, and both the main voice's choices and the workers' list it (the last
            // reading.changed pushed, so a writer that skips FillVoicePickers fails)
            var posted = new List<string>();
            var wasBridge = _readingBridge;
            _readingBridge = new TtsBridge(posted.Add);
            async Task<bool> Listed(string name)
            {
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
                var last = posted.Where(p => p.Contains("\"reading.changed\"")).Select(p => System.Text.Json.JsonDocument.Parse(p).RootElement.GetProperty("data")).LastOrDefault();
                return last.ValueKind == System.Text.Json.JsonValueKind.Object && last.GetProperty("workers").GetArrayLength() > 0
                    && new[] { "voices", "workerChoices" }.All(k => last.GetProperty(k).EnumerateArray().Any(v => v.GetProperty("id").GetString() == name));
            }
            try
            {
            await Listed(""); // pushes queued so far go out before the save, or one would carry the blend itself
            if (SaveBlend("Smoke calm", mix, null) is not null || !await Listed("Smoke calm"))
                return Fail("a blend did not save into the pickers");
            _settings.Tts.Voice = "Smoke calm";
            if (RenameVoice("Smoke calm", "Smoke soft") is not null || await Listed("Smoke calm") || !await Listed("Smoke soft") || _settings.Tts.Voice != "Smoke soft")
                return Fail("rename");
            if (AppSettings.Load() is not { } loaded || loaded.CustomVoices.All(c => c.Name != "Smoke soft") || loaded.Tts.Voice != "Smoke soft" || !loaded.Tts.AutoRead)
                return Fail("the settings did not persist");
            DeleteVoice("Smoke soft");
            var stillListed = await Listed("Smoke soft");
            if (stillListed || _settings.CustomVoices.Any(c => c.Name == "Smoke soft") || _settings.Tts.Voice != Tts.Default
                || AppSettings.Load().CustomVoices.Any(c => c.Name == "Smoke soft"))
                return Fail("delete");
            }
            finally { _readingBridge = wasBridge; }

            return Fail("rewritten in 7d2: the Kokoro builds start at Full, an int8-only install reads on Compact, each build Ready on its own, "
                + "switching the build persists, stops a reading and reads nothing on its own, Delete offered only for a downloaded build not chosen");
        }
        finally
        {
            StopSpeaking();
            _speechPlayer.Dispose();
            (_speechPlayer, _speechTest, _codeChoice) = (player, test, choice);
            _settings.Tts = System.Text.Json.JsonSerializer.Deserialize<TtsSettings>(saved)!;
            _settings.CustomVoices = savedVoices;
            _settings.Save();
            foreach (var model in TtsModels.All)
                if (Directory.Exists(model.Folder))
                    Directory.Delete(model.Folder, recursive: true);
            TtsModels.Chosen = _settings.Tts.Model;
            RefreshVoiceStatus();
            FillVoicePickers();
            NewChat_Click(this, new RoutedEventArgs());
        }
    }
}
