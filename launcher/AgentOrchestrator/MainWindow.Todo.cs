using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace AgentOrchestrator;

// The model's to-do list over each view's message box, as Claude shows it: the shown conversation's last `todo` call
// (_webTodos, the phone's TODO card too). Rebuilt when a todo arrives (KeepWebTodo) and when the shown chat changes
// (RefreshSidebarList); collapsed while the conversation has none.
public partial class MainWindow
{
    private void RefreshTodoCards()
    {
        foreach (var (card, list, conv) in new[] { (ChatTodo, ChatTodoList, _chatConv), (CodeTodo, CodeTodoList, _codeConv) })
        {
            list.Children.Clear();
            var items = conv is null ? null : _webTodos.GetValueOrDefault(conv.Id);
            card.Visibility = items is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
            foreach (var (text, state) in items ?? [])
                list.Children.Add(TodoRow(text, state));
        }
    }

    // One item: a filled check (done), a spinning arc (doing) or a dashed ring (pending), then its text. Tag is the state.
    private static FrameworkElement TodoRow(string text, string state)
    {
        var icon = new Grid { Width = 16, Height = 16, Margin = new Thickness(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        Shape Add(Shape s, string brushKey, DependencyProperty property)
        {
            s.SetResourceReference(property, brushKey);
            icon.Children.Add(s);
            return s;
        }
        if (state == "done")
        {
            Add(new Ellipse(), "Muted", Shape.FillProperty);
            Add(new Path { Data = Geometry.Parse("M4.6,8.3 L7,10.6 L11.4,5.7"), StrokeThickness = 1.8, StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round }, "Panel", Shape.StrokeProperty);
        }
        else if (state == "doing")
        {
            Add(new Ellipse { StrokeThickness = 2, Margin = new Thickness(1), Opacity = 0.3 }, "Muted", Shape.StrokeProperty);
            var spin = new RotateTransform();
            var arc = Add(new Ellipse { StrokeThickness = 2, Margin = new Thickness(1), StrokeDashArray = [4.5, 100], StrokeDashCap = PenLineCap.Round,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = spin }, "TextPrimary", Shape.StrokeProperty);
            spin.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever });
            arc.Unloaded += (_, _) => spin.BeginAnimation(RotateTransform.AngleProperty, null); // the row rebuilt: its clock stops with it
        }
        else
            Add(new Ellipse { StrokeThickness = 1.4, Margin = new Thickness(1), StrokeDashArray = [2, 2] }, "Muted", Shape.StrokeProperty);
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, state == "doing" ? "TextPrimary" : "Muted");
        DockPanel.SetDock(icon, Dock.Left);
        var row = new DockPanel { Margin = new Thickness(0, 10, 0, 10), Tag = state, Children = { icon, label } };
        AutomationProperties.SetName(row, text);
        return row;
    }
}
