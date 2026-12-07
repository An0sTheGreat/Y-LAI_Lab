using System.Windows.Media;

namespace AgentOrchestrator;

// The app's bundled fonts (Fonts\, inside the exe): Inter for the interface, text, titles and the
// headings in replies, JetBrains Mono for code. Each falls back to a Windows font. MainWindow.xaml names the same ones.
internal static class AppFonts
{
    public static readonly FontFamily Serif = new("pack://application:,,,/Fonts/#Inter, Segoe UI"); // headings and titles in the sans too (the name stays: its callers)
    public static readonly FontFamily Mono = new("pack://application:,,,/Fonts/#JetBrains Mono, Consolas");
}
