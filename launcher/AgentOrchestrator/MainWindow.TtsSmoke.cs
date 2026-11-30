using System.Windows;
using System.Windows.Controls;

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
        return true;
    }
}
