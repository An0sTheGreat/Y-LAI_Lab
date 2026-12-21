global using PendingCard = (System.Windows.FrameworkElement Root, System.Windows.Controls.TextBlock Percent, System.Windows.Controls.TextBlock Status,
    System.Windows.Controls.TextBlock Step, System.Windows.Threading.DispatcherTimer Timer); // a "Making a picture/video" card (below)
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AgentOrchestrator;

// The chat's picture while it is made (generate_image, /image): a field of dots in the picture's shape that light in slow drifting
// glows, "Making a picture" in its upper left (its dots counting . .. ... until the picture comes), the current step in its lower
// left (Loading model…, Step 5/8…) and the percentage in its lower right; once the generation sends step previews, the latest takes the dots' place. The reply's status line stays hidden meanwhile (SetChatStatus): the card says it. The picture replaces it.
// A chat's video gets the same card ("Making a video", ShowPendingVideo), held by its generate_video call (AnswerVideoAsync).
public partial class MainWindow
{
    private PendingCard? _pendingPicture;

    // The card as the phone app sees it (the `picture` events on its conversation's stream, the hello's `picture`, GET .../picture):
    // set when the card opens in a turn, cleared when it closes. Video: a chat video's card (StartWebVideo), which has no previews.
    private sealed class WebPicture(string id, int width, int height, bool video = false)
    {
        public readonly string Id = id;
        public readonly int Width = width, Height = height;
        public readonly bool Video = video;
        public string Text = "";
        public double? Progress;
        public int Frame; // previews so far
        public byte[]? Png; // the latest preview
        public string? Sent = "|-1"; // the last progress event's text and whole percentage (none yet: nothing to send)
        public long SentAt; // and when (Environment.TickCount64)
    }
    private WebPicture? _webPicture;

    private void PublishPicture(object e) => PublishWebEvent(_webPicture?.Id, JsonSerializer.Serialize(e));

    private void ShowPendingPicture(int width, int height)
    {
        RemovePendingPicture();
        if (_reply is null)
            return;
        var card = PendingCardFor(width, height, "picture", "PendingPicture");
        _pendingPicture = card;
        _reply.Content.Children.Add(card.Root);
        _reply.Status.Visibility = Visibility.Collapsed; // the card says the step
        if (RunningId is not { } id)
            return;
        _webPicture = new WebPicture(id, width, height);
        PublishPicture(new { e = "picture", state = "start", width, height });
    }

    // A chat video's card in the reply that asked for it, in the video's shape; the phone gets it as a picture card marked video.
    // The video's shape: the first frame's (the workflow keeps it), else the aspect's.
    private PendingCard ShowPendingVideo(ChatReply reply, string aspect, string? firstFrame)
    {
        var (width, height) = VideoGen.AspectSize(aspect);
        try
        {
            if (firstFrame is not null)
            {
                using var file = File.OpenRead(firstFrame);
                var frame = BitmapFrame.Create(file, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                (width, height) = (frame.PixelWidth, frame.PixelHeight);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException) { } // the aspect's shape
        var card = PendingCardFor(width, height, "video", "PendingVideo");
        reply.Content.Children.Add(card.Root);
        reply.Status.Visibility = Visibility.Collapsed;
        StartWebVideo(width, height);
        return card;
    }

    // The phone's side of a chat video's card (the running chat's `picture` events with video: true, the hello's `picture`): start,
    // its step (WebCardProgress), done with the mp4's path, end. Nothing while a picture's card is open or no chat runs.
    private void StartWebVideo(int width, int height)
    {
        if (_webPicture is not null || RunningId is not { } id)
            return;
        _webPicture = new WebPicture(id, width, height, video: true);
        PublishPicture(new { e = "picture", state = "start", width, height, video = true });
    }

    private void EndWebVideo(string? path)
    {
        if (_webPicture is not { Video: true })
            return;
        if (path is not null)
            PublishPicture(new { e = "picture", state = "done", path });
        PublishPicture(new { e = "picture", state = "end" });
        _webPicture = null;
    }

    // The card, its dots already drifting: "Making a <what>", tagged <tag> (its root <tag>Card, its lines <tag>Status and <tag>Step).
    private static PendingCard PendingCardFor(int width, int height, string what, string tag)
    {
        const double w = 256, step = 11;
        var h = PictureShape(width, height).Height; // a tall picture's field stops at 320: still upright, not a tower; the finished picture keeps this size (ThumbRow)
        var canvas = new Canvas { Width = w, Height = h };
        var dots = new List<(Ellipse Dot, double X, double Y)>();
        for (var y = step / 2; y < h; y += step)
            for (var x = step / 2; x < w; x += step)
            {
                var dot = new Ellipse { Width = 2.6, Height = 2.6, Opacity = 0.1 };
                dot.SetResourceReference(Shape.FillProperty, "Accent");
                Canvas.SetLeft(dot, x - 1.3);
                Canvas.SetTop(dot, y - 1.3);
                canvas.Children.Add(dot);
                dots.Add((dot, x / w, y / h));
            }
        var percent = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(8, 2, 8, 2) };
        percent.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        var pill = new Border { Child = percent, CornerRadius = new CornerRadius(10), HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8), Visibility = Visibility.Collapsed };
        pill.SetResourceReference(Border.BackgroundProperty, "Hover");
        var making = "Making a " + what;
        var status = new TextBlock { Text = making + ".", FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(12, 10, 0, 0), Tag = tag + "Status" };
        status.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var stepText = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, MaxWidth = w - 84,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 0, 0, 11), Tag = tag + "Step" }; // clear of the percentage
        stepText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var field = new Border { Width = w, Height = h, CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(1), ClipToBounds = true,
            Child = new Grid { Children = { canvas, status, stepText, pill } }, Tag = tag };
        field.SetResourceReference(Border.BackgroundProperty, "Card");
        field.SetResourceReference(Border.BorderBrushProperty, "Border");
        var root = new StackPanel { Margin = new Thickness(0, 2, 0, 6), HorizontalAlignment = HorizontalAlignment.Left, Children = { field }, Tag = tag + "Card" };
        static double Glow(double x, double y, double cx, double cy) => Math.Exp(-((x - cx) * (x - cx) + (y - cy) * (y - cy)) / 0.035);
        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            var t = clock.Elapsed.TotalSeconds; // two soft glows drifting on slow loops, a faint shimmer across the field
            var (ax, ay) = (0.5 + 0.32 * Math.Sin(t * 0.7), 0.5 + 0.3 * Math.Sin(t * 0.9 + 1));
            var (bx, by) = (0.5 + 0.32 * Math.Cos(t * 0.55 + 2), 0.5 + 0.3 * Math.Cos(t * 0.8));
            foreach (var (dot, x, y) in dots)
                dot.Opacity = 0.08 + 0.8 * Math.Min(1, Glow(x, y, ax, ay) + Glow(x, y, bx, by)) * (0.65 + 0.35 * Math.Sin(t * 3 + (x + y) * 9));
            status.Text = making + new string('.', 1 + (int)(t * 2.5) % 3); // . .. ... and again, 0.4 s each
        };
        timer.Start();
        return (root, percent, status, stepText, timer);
    }

    // The card's step text, and the percentage once there is one.
    private static void PendingCardStep(PendingCard card, string text, double? progress)
    {
        card.Step.Text = text.TrimEnd('…', '.', ' ');
        if (progress is { } p && card.Percent.Parent is Border pill)
        {
            card.Percent.Text = $"{Math.Clamp(p, 0, 1) * 100:0}%";
            pill.Visibility = Visibility.Visible;
        }
    }

    private static void RemovePendingCard(PendingCard card)
    {
        card.Timer.Stop();
        (card.Root.Parent as Panel)?.Children.Remove(card.Root);
    }

    // The generation's progress (ImageStatus): its step text, and the percentage once there is one.
    private void PendingPictureProgress(string text, double? progress)
    {
        if (_pendingPicture is not { } card)
            return;
        PendingCardStep(card, text, progress);
        WebCardProgress(card.Step.Text, progress, video: false);
    }

    // The phone's card (a picture's, or a video's when `video`): its step and percentage, sent by SendPictureProgress.
    private void WebCardProgress(string text, double? progress, bool video)
    {
        if (_webPicture is not { } web || web.Video != video)
            return;
        (web.Text, web.Progress) = (text, progress is { } f ? Math.Round(Math.Clamp(f, 0, 1), 2) : null);
        SendPictureProgress();
    }

    // The card's step to the phone when its text or whole percentage changed, at most one per 250 ms; the web app's 250 ms state
    // poll calls it too, so a step held back by the limit goes within about half a second and the last step is never stuck.
    private void SendPictureProgress()
    {
        if (_webPicture is not { } web)
            return;
        var sent = $"{web.Text}|{(web.Progress is { } q ? Math.Round(q * 100) : -1)}";
        if (sent == web.Sent || Environment.TickCount64 - web.SentAt < 250)
            return;
        (web.Sent, web.SentAt) = (sent, Environment.TickCount64);
        PublishPicture(new { e = "picture", state = "progress", text = web.Text, progress = web.Progress });
    }

    // A step preview on the card: it takes the dots' place (the text stays over it). False when no picture is being made here.
    // `png`: the frame's bytes, which the phone gets by GET /api/conversation/{id}/picture.
    private bool PendingPicturePreview(BitmapSource frame, byte[] png)
    {
        if (_pendingPicture is not var (root, _, _, _, _) || root is not Panel { Children: [Border { Child: Grid grid }, ..] })
            return false;
        if (grid.Children.OfType<Image>().FirstOrDefault() is not { } shown)
        {
            shown = new Image { Stretch = Stretch.UniformToFill, Tag = "PendingPicturePreview" };
            grid.Children.Insert(1, shown); // over the dots, under the text
            grid.Children[0].Visibility = Visibility.Collapsed;
        }
        shown.Source = frame;
        if (_webPicture is { } web)
        {
            (web.Png, web.Frame) = (png, web.Frame + 1);
            PublishPicture(new { e = "picture", state = "preview", frame = web.Frame });
        }
        return true;
    }

    // The picture was saved: the phone shows it from /api/file before the tool result arrives.
    private void PendingPictureDone(string path)
    {
        if (_webPicture is not null)
            PublishPicture(new { e = "picture", state = "done", path });
    }

    // GET /api/conversation/{id}/picture: the card's latest preview.
    private (int, object) WebPicturePreview(string id) =>
        _webPicture is { Png: { } png } web && web.Id == id ? (200, new WebServer.Response(200, "image/png", png)) : WebNotFound;

    private void RemovePendingPicture()
    {
        if (_webPicture is not null)
        {
            PublishPicture(new { e = "picture", state = "end" });
            _webPicture = null;
        }
        if (_pendingPicture is not { } card)
            return;
        _pendingPicture = null;
        RemovePendingCard(card);
    }
}
