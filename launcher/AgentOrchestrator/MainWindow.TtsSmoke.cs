using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AgentOrchestrator;

// --tts-smoke: the Text to Speech tab's narrow checks, run in the off-screen window (App.xaml.cs). Later tasks add their checks here.
public partial class MainWindow
{
    internal async Task<bool> TtsSmoke()
    {
        await Task.Delay(300); // the window's first layout
        bool Fail(string why) { Console.Error.WriteLine("tts-smoke: " + why); return false; }

        // The sidebar: the three groups, in order, with the tags the smokes find rows by.
        const string expected = "+New,+Search,GROUP:MODEL CONTROL,+Model Hub,+Model Settings,+Remote API,GROUP:CREATOR SUITE,+Images,+Text to Speech,GROUP:INTELLIGENCE LAB,+Skills,+Learning,+Memory & Knowledge,SECTION:CHAT,?,SECTION:CODE";
        // a section header is a Grid whose first child carries the tag; a row with none (the empty chat line) is "?", as in --ui-smoke
        var tags = string.Join(",", SidebarList.Children.Cast<UIElement>().Select(r => (r is System.Windows.Controls.Grid { Children: [FrameworkElement first, ..] } ? first : (FrameworkElement)r).Tag as string ?? "?"));
        if (tags != expected && !tags.StartsWith(expected + ",")) // what follows SECTION:CODE (its lists) is not this check's
            return Fail($"sidebar tags [{tags}], expected [{expected}]");

        // Memory & Knowledge: one page, Memory on top; a change redraws only its own section (same Knowledge row objects, same scroll offset).
        SmokeClick((Button)SidebarList.Children.OfType<FrameworkElement>().First(r => r.Tag as string == "+Memory & Knowledge"));
        bool Has(string s) => SmokeFind<TextBlock>(LearningView, t => t.Text.Contains(s)) is not null;
        ScrollViewer? Page() => SmokeFind<ScrollViewer>(LearningView, v => v.Tag as string == "MemoryKnowledgePage");
        T Control<T>(string tag) where T : FrameworkElement => SmokeFind<T>(LearningView, e => e.Tag as string == tag)!;
        for (var i = 0; i < 300 && !(Page() is not null && MemoryKnowledgeDrawn && (Has("BBC") || Has("feeds.bbci.co.uk"))); i++) // the CLIs run off the UI thread; both parts must be drawn
            await Task.Delay(200);
        if (Page() is not { } scroll || !MemoryKnowledgeDrawn || !Has("Never sent to hosted models") || !(Has("BBC") || Has("feeds.bbci.co.uk")))
            return Fail("Memory & Knowledge: one page with the Memory text and the BBC feed" + (Page() is null ? " (no page)" : $" memory text {Has("Never sent to hosted models")}; sections {_memorySection?.Children.Count}/{_knowledgeSection?.Children.Count}; texts: " + string.Join(" | ", SmokeVisuals(LearningView).OfType<TextBlock>().Select(t => t.Text).Take(30))));
        var memoryTop = SmokeFind<TextBlock>(LearningView, t => t.Text == "Memory" && t.FontSize == 20);
        var knowledgeTop = SmokeFind<TextBlock>(LearningView, t => t.Text == "Knowledge" && t.FontSize == 20);
        if (memoryTop is null || knowledgeTop is null || memoryTop.TranslatePoint(new Point(), scroll).Y >= knowledgeTop.TranslatePoint(new Point(), scroll).Y)
            return Fail("Memory & Knowledge: both sections, Memory first");
        async Task<bool> AddMemory(string text)
        {
            Control<TextBox>("MemoryText").Text = text;
            SmokeClick(Control<Button>("MemoryAdd"));
            for (var i = 0; i < 100 && !Has(text); i++)
                await Task.Delay(200);
            return Has(text);
        }
        for (var n = 1; n <= 8; n++) // enough rows that the page scrolls
            if (!await AddMemory("smoke memory " + n))
                return Fail("Memory & Knowledge: add memory " + n);
        await Task.Delay(300);
        LearningView.UpdateLayout();
        if (scroll.ScrollableHeight <= 0)
            return Fail("Memory & Knowledge: the page should scroll with 8 memories");
        scroll.ScrollToVerticalOffset(scroll.ScrollableHeight / 2);
        LearningView.UpdateLayout();
        var offset = scroll.VerticalOffset;
        var feedRemove = SmokeFind<Button>(LearningView, b => (b.Tag as string)?.StartsWith("FeedRemove:") == true);
        if (offset <= 0 || feedRemove is null)
            return Fail("Memory & Knowledge: scrolled, with a feed row");
        if (!await AddMemory("smoke memory 9"))
            return Fail("Memory & Knowledge: add memory 9");
        LearningView.UpdateLayout();
        if (Page() != scroll || scroll.VerticalOffset != offset)
            return Fail($"Memory & Knowledge: a memory change moved the scroll ({offset} to {scroll.VerticalOffset})");
        if (!ReferenceEquals(SmokeFind<Button>(LearningView, b => b.Tag as string == feedRemove.Tag as string), feedRemove))
            return Fail("Memory & Knowledge: a memory change redrew the Knowledge feed rows");
        var studio = await TtsStudioSmoke(Fail);
        return await TtsWebSmoke(Fail) && studio;
    }

    // The Studio's studio.* commands (MainWindow.TtsStudio.cs), driven through a TtsBridge of its own (JSON in, the posted
    // JSON out), with a stand-in Kokoro (0.2 s of tone per sentence) and an output that is not an audio device.
    private async Task<bool> TtsStudioSmoke(Func<string, bool> Fail)
    {
        var ok = true;
        var posted = new List<string>();
        var bridge = new TtsBridge(posted.Add);
        RegisterStudio(bridge);
        var calls = 0;
        var tone = Enumerable.Range(0, Tts.Rate / 5).Select(i => (float)(0.3 * Math.Sin(i * 2 * Math.PI * 440 / Tts.Rate))).ToArray();
        Func<string, VoiceChoice, float, CancellationToken, float[]> toneKokoro = (_, _, _, _) => { Interlocked.Increment(ref calls); return tone; };
        _studioKokoro = toneKokoro;
        _studioOutput = () => new Tts.FakeOutput();
        var id = 0;
        async Task<JsonElement> Cmd(string cmd, object? args = null)
        {
            var mine = ++id;
            await bridge.Receive(JsonSerializer.Serialize(new { id = mine, cmd, args }));
            return posted.Select(p => JsonDocument.Parse(p).RootElement)
                .LastOrDefault(r => r.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == mine);
        }
        IEnumerable<JsonElement> Events(string name) => posted.Select(p => JsonDocument.Parse(p).RootElement)
            .Where(r => r.TryGetProperty("event", out var e) && e.GetString() == name).Select(r => r.GetProperty("data"));
        static bool Ok(JsonElement r) => r.ValueKind == JsonValueKind.Object && r.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;
        static string Error(JsonElement r) => r.ValueKind == JsonValueKind.Object && r.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString()! : "";
        static double? Seconds(JsonElement r) => Ok(r) && r.GetProperty("result") is { ValueKind: JsonValueKind.Object } x && x.TryGetProperty("seconds", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetDouble() : null;
        var pauses = 2 * _settings.Tts.SentencePauseMs / 1000.0;
        var output = Path.Combine(AppSettings.DataRoot, "TTS_Output");
        int Mp3s() => Directory.Exists(output) ? Directory.GetFiles(output, "*.mp3").Length : 0;
        try
        {
            // 3 sentences: 3 x 0.2 s and the 2 pauses between them; progress reaches 3 of 3
            const string text = "One. Two. Three.";
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background); // the pushes queued meanwhile
            var spoke = await Cmd("studio.speak", new { text, voice = Tts.Default, engine = "kokoro" });
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            if (Seconds(spoke) is not { } secs || Math.Abs(secs - (0.6 + pauses)) > 0.01 || !Events("studio.progress").Any(p => p.GetProperty("i").GetInt32() == 3 && p.GetProperty("n").GetInt32() == 3))
                ok &= Fail($"Studio: speak 3 sentences answered {spoke}, expected seconds {0.6 + pauses} and progress 3 of 3; events {string.Join(" | ", posted.Where(p => p.Contains("\"event\"")).Take(8))}");

            // export twice with the default name: the second is " (2).mp3", both in <data>\TTS_Output, and recent lists both
            var callsBefore = calls;
            var first = await Cmd("studio.export", new { text, name = "", folder = "", kbps = 128, openAfter = false });
            var firstPath = Ok(first) ? first.GetProperty("result").GetProperty("path").GetString()! : "";
            var second = Ok(first) ? await Cmd("studio.export", new { text, name = Path.GetFileNameWithoutExtension(firstPath), folder = "", kbps = 128, openAfter = false }) : default;
            var secondPath = Ok(second) ? second.GetProperty("result").GetProperty("path").GetString()! : "";
            if (!Ok(first) || !Path.GetFileName(firstPath).EndsWith("_One-Two-Three.mp3") || !secondPath.EndsWith(Path.GetFileNameWithoutExtension(firstPath) + " (2).mp3")
                || Path.GetDirectoryName(firstPath) != output || Path.GetDirectoryName(secondPath) != output || !File.Exists(firstPath) || !File.Exists(secondPath))
                ok &= Fail($"Studio: two exports with the default name answered {first} and {second}, expected <name>.mp3 and <name> (2).mp3 in {output}");
            if (calls != callsBefore)
                ok &= Fail($"Studio: exporting the spoken text made it again ({calls - callsBefore} sentences)");
            var recent = await Cmd("studio.recent");
            if (!Ok(recent) || recent.GetProperty("result") is not { ValueKind: JsonValueKind.Array } list || list.GetArrayLength() != 2)
                ok &= Fail("Studio: studio.recent after two exports answered " + recent);

            // two exports fired together (same take, same name): two different files, both valid MP3s
            var race = new[] { Cmd("studio.export", new { text, name = "race", folder = "", kbps = 128, openAfter = false }), Cmd("studio.export", new { text, name = "race", folder = "", kbps = 128, openAfter = false }) };
            var raced = await Task.WhenAll(race);
            var racePaths = raced.Select(r => Ok(r) ? r.GetProperty("result").GetProperty("path").GetString()! : "").ToArray();
            if (!raced.All(Ok) || racePaths[0] == racePaths[1] || racePaths.Any(q => { try { using var m = new NAudio.Wave.Mp3FileReader(q); return m.TotalTime.TotalSeconds < 0.5; } catch (Exception) { return true; } }))
                ok &= Fail($"Studio: two exports fired together answered {raced[0]} and {raced[1]}, expected two different valid MP3s");

            // a call in progress: speak and play are refused
            _callNow = CallState.Listening;
            try
            {
                foreach (var cmd in new[] { "studio.speak", "studio.play" })
                    if (await Cmd(cmd, new { text = "Nope.", voice = Tts.Default, engine = "kokoro" }) is var r && (Ok(r) || Error(r) != "End the call first"))
                        ok &= Fail($"Studio: {cmd} during a call answered {r}, expected ok:false \"End the call first\"");
            }
            finally { _callNow = CallState.Idle; }

            // a name with a slash: refused with NameError's text, and no file
            var files = Mp3s();
            var slashed = await Cmd("studio.export", new { text, name = "a/b", folder = "", kbps = 192, openAfter = false });
            if (Ok(slashed) || Error(slashed) != TtsStudio.NameError("a/b") || Mp3s() != files)
                ok &= Fail($"Studio: the name a/b answered {slashed}, expected ok:false with \"{TtsStudio.NameError("a/b")}\" and no file");

            // an edited text: export makes it again
            callsBefore = calls;
            var edited = await Cmd("studio.export", new { text = "One. Two. Four.", name = "edited", folder = "", kbps = 192, openAfter = false });
            if (!Ok(edited) || calls != callsBefore + 3)
                ok &= Fail($"Studio: exporting an edited text answered {edited} after {calls - callsBefore} sentences made, expected 3");

            // a folder under a file: refused with ExportError's text
            var under = Path.Combine(firstPath, "sub");
            var refused = await Cmd("studio.export", new { text, name = "x", folder = under, kbps = 192, openAfter = false });
            if (Ok(refused) || Error(refused) != TtsStudio.ExportError(under))
                ok &= Fail($"Studio: a folder under a file answered {refused}, expected ok:false with \"{TtsStudio.ExportError(under)}\"");

            // studio.stop while a sentence is being made: the speak settles within 1 s, and the next speak works
            var entered = new ManualResetEventSlim();
            _studioKokoro = (_, _, _, ct) => { entered.Set(); ct.WaitHandle.WaitOne(); ct.ThrowIfCancellationRequested(); return tone; };
            var blocked = Cmd("studio.speak", new { text = "Blocked here. And here.", voice = Tts.Default, engine = "kokoro" });
            for (var i = 0; i < 50 && !entered.IsSet; i++)
                await Task.Delay(100);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var stopped = await Cmd("studio.stop");
            var settled = await Task.WhenAny(blocked, Task.Delay(1000)) == blocked;
            if (!entered.IsSet || !Ok(stopped) || !settled || clock.ElapsedMilliseconds > 1000)
                ok &= Fail($"Studio: stop mid-generation (stub entered {entered.IsSet}, stop {stopped}) did not settle the speak within 1 s ({clock.ElapsedMilliseconds} ms)");
            _studioKokoro = toneKokoro;
            if (Seconds(await Cmd("studio.speak", new { text = "After the stop.", voice = Tts.Default, engine = "kokoro" })) is not { } after || Math.Abs(after - 0.2) > 0.01)
                ok &= Fail("Studio: the speak after a stop did not make its take");

            // A call or chat read-aloud (StudioHalt) mid-making: Play plays what exists to its end and stops; a second Play rewinds;
            // an export of that take (and a speak) makes it again, and a call refuses an export that would have to
            Tts.FakeOutput? lastOut = null;
            _studioOutput = () => lastOut = new Tts.FakeOutput();
            var half = new ManualResetEventSlim();
            var made = 0;
            _studioKokoro = (_, _, _, ct) => { if (Interlocked.Increment(ref made) == 1) return tone; half.Set(); ct.WaitHandle.WaitOne(); ct.ThrowIfCancellationRequested(); return tone; };
            var halfSpeak = Cmd("studio.speak", new { text = "Half. Never made.", voice = Tts.Default, engine = "kokoro" });
            for (var i = 0; i < 50 && !half.IsSet; i++)
                await Task.Delay(100);
            StudioHalt();
            await halfSpeak;
            int Stopped() => Events("studio.playing").Count(p => !p.GetProperty("playing").GetBoolean());
            for (var round = 1; round <= 2; round++)
            {
                var stoppedBefore = Stopped();
                await Cmd("studio.play");
                var playClock = System.Diagnostics.Stopwatch.StartNew();
                while (Stopped() == stoppedBefore && playClock.ElapsedMilliseconds < 2500)
                    await Task.Delay(50);
                if (Stopped() == stoppedBefore || lastOut is not { Loud: > 0 })
                    ok &= Fail($"Studio: play #{round} of a half-made take did not reach its end with sound within 2.5 s (stopped events {Stopped() - stoppedBefore}, loud {lastOut?.Loud})");
            }
            _callNow = CallState.Listening;
            try
            {
                var inCall = await Cmd("studio.export", new { text = "Half. Never made.", name = "incall", folder = "", kbps = 128, openAfter = false });
                if (Ok(inCall) || Error(inCall) != "End the call first")
                    ok &= Fail($"Studio: exporting an incomplete take during a call answered {inCall}, expected ok:false \"End the call first\"");
            }
            finally { _callNow = CallState.Idle; }
            _studioKokoro = toneKokoro;
            callsBefore = calls;
            var regen = await Cmd("studio.export", new { text = "Half. Never made.", name = "regen", folder = "", kbps = 128, openAfter = false });
            if (!Ok(regen) || calls != callsBefore + 2)
                ok &= Fail($"Studio: exporting a halted take answered {regen} after {calls - callsBefore} sentences made, expected it made again (2)");

            // the page's WebView2 going away (DisposeTts) mid-export: the export still finishes
            var inFlight = new ManualResetEventSlim();
            var release = new ManualResetEventSlim();
            _studioKokoro = (_, _, _, _) => { inFlight.Set(); release.Wait(5000); return tone; };
            var disposing = Cmd("studio.export", new { text = "Disposed mid export.", name = "disposed", folder = "", kbps = 128, openAfter = false });
            for (var i = 0; i < 50 && !inFlight.IsSet; i++)
                await Task.Delay(100);
            DisposeTts();
            release.Set();
            var disposed = await disposing;
            if (!Ok(disposed) || !File.Exists(disposed.GetProperty("result").GetProperty("path").GetString()))
                ok &= Fail($"Studio: an export in flight when the page was disposed answered {disposed}, expected its file");
            _studioKokoro = toneKokoro;
            _studioOutput = () => new Tts.FakeOutput();

            // Chatterbox failing: the stand-in reads it, and a studio.note says so
            _studioChatterbox = new(() => null, (_, _, _) => throw new InvalidOperationException("out of GPU memory"), () => { });
            callsBefore = calls;
            var cb = await Cmd("studio.speak", new { text = "Hello there.", voice = VoiceChoice.ChatterboxDefault, engine = "chatterbox" });
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Background);
            var note = VoiceReader.FallbackNote("out of GPU memory", Tts.Default);
            if (Seconds(cb) is null || calls != callsBefore + 1 || !Events("studio.note").Any(n => n.GetProperty("text").GetString() == note))
                ok &= Fail($"Studio: a failing Chatterbox answered {cb} with {calls - callsBefore} stand-in sentences, expected the stand-in and a studio.note \"{note}\"");
        }
        finally
        {
            await Cmd("studio.stop");
            _studioKokoro = null;
            _studioChatterbox = null;
            _studioOutput = null;
        }
        return ok;
    }

    // The Text to Speech web tab (MainWindow.TtsPage.cs): it opens and answers over the bridge, follows the theme, loads nothing
    // from any other origin, takes over Settings > Voice (dictation's mic opens it at #dictation), and is disposed once closed.
    private async Task<bool> TtsWebSmoke(Func<string, bool> Fail)
    {
        TtsRequests = new();
        var ok = true; // the checks that carry on after a failure, so one run shows them all
        SmokeClick((Button)SidebarList.Children.OfType<FrameworkElement>().First(r => r.Tag as string == "+Text to Speech"));
        if (TtsView.Visibility != Visibility.Visible)
            return Fail("Text to Speech: TtsView is not shown");
        async Task<string?> Js(string script) => _ttsWeb?.CoreWebView2 is { } core ? await core.ExecuteScriptAsync(script) : null;
        async Task<string?> Until(string script, Func<string?, bool> done)
        {
            string? r = null;
            for (var i = 0; i < 100 && !done(r = await Js(script)); i++) // 10 s
                await Task.Delay(100);
            return r;
        }
        async Task<string?> Call(string cmd)
        {
            await Js($"window.__smoke = null; call({JsonSerializer.Serialize(cmd)}).then(r => window.__smoke = {{ ok: true, result: r }}, e => window.__smoke = {{ ok: false, error: e }})");
            return await Until("window.__smoke ?? null", r => r is not null and not "null");
        }
        if (await Until("typeof call", r => r == "\"function\"") != "\"function\"")
            return Fail("Text to Speech: the page did not load in 10 s");
        static bool Is(string? reply, bool ok, string text) => reply is not null and not "null" && JsonDocument.Parse(reply).RootElement is var r
            && r.TryGetProperty("ok", out var o) && o.ValueKind == (ok ? JsonValueKind.True : JsonValueKind.False)
            && r.TryGetProperty(ok ? "result" : "error", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() == text;
        if (await Call("ping") is var pong && !Is(pong, true, "pong"))
            return Fail("Text to Speech: ping answered " + pong);
        if (await Call("no-such") is var unknown && !Is(unknown, false, "unknown command no-such"))
            return Fail("Text to Speech: an unknown command answered " + unknown);

        var theme = _settings.Theme;
        _settings.Theme = theme == "Parchment" ? "Graphite" : "Parchment";
        ApplyTheme();
        var c = ((SolidColorBrush)Resources["AppBackground"]).Color;
        var main = JsonSerializer.Serialize($"#{c.R:x2}{c.G:x2}{c.B:x2}");
        var seen = await Until("getComputedStyle(document.documentElement).getPropertyValue('--main').trim()", r => r == main);
        _settings.Theme = theme;
        ApplyTheme();
        if (seen != main)
            return Fail($"Text to Speech: after a theme switch the page's --main is {seen}, expected {main}");

        if (SettingsTabs.Children.OfType<RadioButton>().Any(b => b.Tag as string == "Voice"))
            return Fail("the Settings window still has a Voice tab");
        var web = _ttsWeb;
        ShowView(chat: true); // closes the tab; reopened within TtsIdle, the same WebView2 comes back
        if (!SpeechModels.Ready) // the smoke's own data folder: nothing downloaded
        {
            Mic_Click(ChatMic, new RoutedEventArgs());
            if (Dictating || ToastsOf("Download the speech model in Text to Speech").Count == 0 || TtsView.Visibility != Visibility.Visible)
                return Fail("dictation without the model: no toast, or Text to Speech not shown");
            if (!ReferenceEquals(_ttsWeb, web))
                return Fail("Text to Speech: reopened within TtsIdle, it made a new WebView2");
            if (await Until("location.hash + ' ' + document.querySelector('.tabs button.on')?.dataset.t", r => r == "\"#dictation dictation\"") is var at && at != "\"#dictation dictation\"")
                return Fail("Text to Speech: the mic opened " + at + ", not #dictation");
        }

        if (TtsView.Children[0] is not Microsoft.Web.WebView2.Wpf.WebView2CompositionControl)
            ok &= Fail("Text to Speech: the host is not a WebView2CompositionControl"); // (toasts and Search draw over it)
        // The bridge answers a malformed message and one without an id with ok:false, and never throws.
        var posted = new List<string>();
        var bridge = new TtsBridge(posted.Add);
        try { await bridge.Receive("\"x\""); await bridge.Receive("{}"); }
        catch (Exception e) { ok &= Fail("Text to Speech: the bridge threw on a bad message: " + e.Message); }
        if (posted.Count != 2 || posted.Any(p => JsonDocument.Parse(p).RootElement is not { ValueKind: JsonValueKind.Object } r || r.GetProperty("ok").GetBoolean() || r.GetProperty("id").ValueKind != JsonValueKind.Null))
            ok &= Fail("Text to Speech: bad messages should each get one ok:false reply with a null id; posted " + string.Join(" | ", posted));
        // +Images closes the tab (and starts its idle clock)
        var tabWeb = _ttsWeb;
        SmokeClick((Button)SidebarList.Children.OfType<FrameworkElement>().First(r => r.Tag as string == "+Images"));
        await Task.Delay(300); // Reveal's fade
        if (TtsView.Visibility != Visibility.Collapsed || _ttsIdleTimer?.IsEnabled != true || !ReferenceEquals(_ttsWeb, tabWeb))
            ok &= Fail($"Text to Speech: +Images should close the tab and start the idle timer (TtsView {TtsView.Visibility}, timer {_ttsIdleTimer?.IsEnabled})");
        OpenTts();

        // The page's keys: a window shortcut (Ctrl+B, the sidebar) goes to the window; Ctrl+Enter (Speak) and editing keys stay in the page.
        foreach (var (key, mods) in new[] { (Key.Enter, ModifierKeys.Control), (Key.A, ModifierKeys.Control), (Key.C, ModifierKeys.Control), (Key.V, ModifierKeys.Control), (Key.X, ModifierKeys.Control),
            (Key.Z, ModifierKeys.Control), (Key.Y, ModifierKeys.Control), (Key.Z, ModifierKeys.Control | ModifierKeys.Shift), (Key.Left, ModifierKeys.Control), (Key.Home, ModifierKeys.Control | ModifierKeys.Shift) })
            if (!TtsPageKeeps(key, mods))
                ok &= Fail($"Text to Speech: {mods}+{key} should stay in the page");
        foreach (var (key, mods) in new[] { (Key.B, ModifierKeys.Control), (Key.D1, ModifierKeys.Control), (Key.B, ModifierKeys.None) })
            if (TtsPageKeeps(key, mods) == (mods != ModifierKeys.None)) // a window shortcut is forwarded; a plain key is the page's
                ok &= Fail($"Text to Speech: {mods}+{key} should be {(mods == ModifierKeys.None ? "the page's" : "forwarded to the window")}");
        if (!TtsRequests.Any(u => u.EndsWith("/desktop/tts.js")) || TtsRequests.FirstOrDefault(u => !u.StartsWith("https://ao-tts.local/")) is { } foreign)
            return Fail("Text to Speech: the page asked for something not on https://ao-tts.local: " + string.Join(", ", TtsRequests));

        TtsIdle = TimeSpan.Zero;
        CloseTts();
        for (var i = 0; i < 50 && _ttsWeb is not null; i++)
            await Task.Delay(100);
        TtsIdle = TimeSpan.FromSeconds(60);
        var disposed = false;
        try { _ = web!.CoreWebView2; } catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException) { disposed = true; }
        if (_ttsWeb is not null || TtsView.Children.Count != 0 || !disposed)
            return Fail("Text to Speech: closed with TtsIdle 0, its WebView2 was not disposed");
        return ok;
    }
}
