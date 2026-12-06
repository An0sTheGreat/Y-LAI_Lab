using System.Windows;
using System.Windows.Controls;

namespace AgentOrchestrator;

public partial class MainWindow
{
    // "Custom worker…": what the worker is for first; Cancel adds none.
    private void NewCustomWorker()
    {
        if (ChoosePurpose() is { } purpose)
            AddCustomWorker(purpose);
    }

    // The purposes as rows (the name, its description under it; a click answers), Cancel below; null: cancelled.
    // The phone app sees it as Choose's mirrored popup: values the purpose ids, labels the names.
    private string? ChoosePurpose()
    {
        string? picked = null;
        var rows = new StackPanel { MinWidth = 420, MaxWidth = 520 };
        foreach (var p in Purposes.All)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeights.SemiBold, Foreground = (System.Windows.Media.Brush)FindResource("TextPrimary") });
            if (p.Description.Length > 0)
                text.Children.Add(new TextBlock { Text = p.Description, TextWrapping = TextWrapping.Wrap, Foreground = (System.Windows.Media.Brush)FindResource("Muted"),
                    Margin = new Thickness(0, 2, 0, 0) });
            var row = new Button { Content = text, Style = (Style)FindResource("GhostButton"), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 2), Tag = p.Id };
            row.Click += (_, _) => { picked = p.Id; Window.GetWindow(row)?.Close(); };
            rows.Children.Add(row);
        }
        (_choiceBody, _choiceBodyAnswers) = (rows, true);
        return Choose("New worker — what will you use it for?", "Pick what the new worker is for.", Purposes.All.Select(p => (p.Name, p.Id)).ToArray()) ?? picked;
    }

    // --ui-smoke: "Custom worker…" asks the purpose first (answered through the Choose hook): "coding" adds one worker with that
    // purpose, a specialist, its tab shown; Cancel adds none; "review" makes a reviewer. The options are the purposes' names.
    private async Task<bool> PurposePickerSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine($"ui-smoke: purpose picker: {what}"); return false; }
        var ask = _codeChoice;
        var added = new List<RoleCard>();
        try
        {
            List<RoleCard> Pick(string? answer)
            {
                _codeChoice = title => title == "New worker — what will you use it for?" ? answer : "unexpected";
                var before = _cards.ToList();
                var item = BuildAddWorkerMenu(this).Items.OfType<MenuItem>().First(i => i.Tag as string == "custom");
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                var now = _cards.Except(before).ToList();
                added.AddRange(now);
                return now;
            }
            if (Pick("coding") is not [var coding] || coding.Config.Purpose != "coding" || coding.Config.Kind != "specialist" || !coding.IsSelected ||
                !coding.Title.StartsWith("WORKER "))
                return Fail($"coding: {string.Join(",", added.Select(c => $"{c.Title}/{c.Config.Purpose}/{c.Config.Kind}/{c.IsSelected}"))}");
            if (_codeChoiceSeen.Labels != string.Join("|", Purposes.All.Select(p => p.Name)))
                return Fail($"the options: {_codeChoiceSeen.Labels}");
            await Task.Yield();
            var count = _cards.Count;
            if (Pick(null) is not [] || _cards.Count != count)
                return Fail("Cancel added a worker");
            if (Pick("review") is not [var review] || review.Config.Purpose != "review" || review.Config.Kind != "reviewer")
                return Fail($"review: {string.Join(",", added.Select(c => $"{c.Config.Purpose}/{c.Config.Kind}"))}");
            return true;
        }
        finally
        {
            _codeChoice = ask;
            foreach (var card in added)
                RemoveWorkerNow(card);
        }
    }
}
