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
        return await TtsWebSmoke(Fail);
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
        var collapsed = _settings.SidebarCollapsed;
        if (!TtsForward(Key.B, ModifierKeys.Control) || _settings.SidebarCollapsed == collapsed)
            ok &= Fail("Text to Speech: Ctrl+B in the page should toggle the sidebar");
        if (_settings.SidebarCollapsed != collapsed)
            SetSidebar(collapsed);
        foreach (var (key, mods) in new[] { (Key.Enter, ModifierKeys.Control), (Key.C, ModifierKeys.Control), (Key.Z, ModifierKeys.Control | ModifierKeys.Shift), (Key.Left, ModifierKeys.Control), (Key.Home, ModifierKeys.Control | ModifierKeys.Shift), (Key.B, ModifierKeys.None) })
            if (TtsForward(key, mods))
                ok &= Fail($"Text to Speech: {mods}+{key} should stay in the page");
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
