using System.Windows;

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
        return true;
    }
}
