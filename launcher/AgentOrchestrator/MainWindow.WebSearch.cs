using System.Windows;

namespace AgentOrchestrator;

// Settings > Connections > Web search: the Tavily key, kept by ApiKeys (DPAPI) as TAVILY_API_KEY, which the engine's
// web_search reads from the environment. The key is never shown after it is saved.
public partial class MainWindow
{
    private const string TavilyKeyName = "TAVILY_API_KEY";

    private void ShowWebSearchState() =>
        WebSearchStateText.Text = ApiKeys.Has(TavilyKeyName) ? "Tavily: key saved" : "No key: searches use DuckDuckGo and Bing";

    private void WebSearchState_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (WebSearchStateText.IsVisible)
            ShowWebSearchState(); // the Remote API page may have saved or removed it meanwhile
    }

    // the failures of a saved-keys change (as the Remote API page's KeyChange): shown by message, which never holds the key
    private static bool KeyError(Exception x) =>
        x is ArgumentException or System.IO.IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException;

    private void WebSearchSave_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            ApiKeys.Save(TavilyKeyName, "Tavily", WebSearchKeyBox.Password);
            Toast("Tavily key saved");
        }
        catch (Exception x) when (KeyError(x))
        {
            Toast(x.Message, "#FF667A");
        }
        WebSearchKeyBox.Clear();
        ShowWebSearchState();
    }

    private void WebSearchRemove_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ApiKeys.Active(TavilyKeyName) is { } label)
                ApiKeys.Remove(TavilyKeyName, label);
        }
        catch (Exception x) when (KeyError(x))
        {
            Toast(x.Message, "#FF667A");
        }
        WebSearchKeyBox.Clear();
        ShowWebSearchState();
    }
}
