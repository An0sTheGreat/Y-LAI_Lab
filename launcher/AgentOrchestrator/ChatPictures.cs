using System.IO;
using System.Text.RegularExpressions;

namespace AgentOrchestrator;

// A reply's pictures (chat or code): every picture file on this PC the reply names, linked (![alt](path)), in backticks or as a bare
// C:\...\x.png, shows in the conversation. One not already in the app's own folders is copied into <data>\chatpictures, so the
// phone can load it (/api/file serves only those folders) and it stays if the original moves; the reply points at the copy. A
// path named in text gets its picture on the lines after it; pictures on consecutive lines show side by side (Markdown.cs, markdown.js).
internal static class ChatPictures
{
    internal static string Folder => Path.Combine(AppSettings.DataRoot, "chatpictures");
    internal static readonly string[] OwnFolders = ["images", "pasted", "screenshots", "chatpictures", "videos"];

    private static readonly Regex Linked = new(@"!\[(?<alt>[^\]]*)\]\((?<src>[^)]+)\)");
    // in backticks (spaces allowed) or bare (up to whitespace or a quote/bracket; a sentence's closing punctuation is not the path's)
    private static readonly Regex Named = new(@"`(?<p>[A-Za-z]:[\\/][^`]+?)`|(?<![\w`(\\/])(?<p>[A-Za-z]:[\\/][^\s`""*<>|?()\[\]]+?)(?=[.,;:!']*(?:\s|$))", RegexOptions.IgnoreCase);

    // The reply with its named pictures shown and kept; unchanged when it names none. own: the folders whose pictures stay put.
    // already: pictures the turn showed itself (generate_image's): a link to one is dropped and a path named in text adds no copy.
    internal static string Keep(string reply, string folder, IEnumerable<string> own, IEnumerable<string>? already = null)
    {
        var done = new HashSet<string>((already ?? []).Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        bool Already(string src) => Markdown.LocalPicture(src) is { } p && done.Contains(Path.GetFullPath(p));
        var owned = own.Select(o => Path.GetFullPath(o).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar).ToArray();
        var copies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? Kept(string src)
        {
            if (Markdown.LocalPicture(src) is not { } path)
                return null;
            path = Path.GetFullPath(path);
            if (owned.Any(o => path.StartsWith(o, StringComparison.OrdinalIgnoreCase)) && path.IndexOfAny(['(', ')']) < 0)
                return path; // a bracket would end the ![..](..) link early: such a name is copied without them
            if (copies.TryGetValue(path, out var copy))
                return copy;
            try
            {
                Directory.CreateDirectory(folder);
                var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                var name = Path.GetFileName(path).Replace('(', '-').Replace(')', '-');
                copy = Path.Combine(folder, $"{stamp}-{name}");
                for (var n = 2; File.Exists(copy); n++)
                    copy = Path.Combine(folder, $"{stamp}-{n}-{name}");
                File.Copy(path, copy);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return path; } // shown here, not kept
            return copies[path] = copy;
        }

        var lines = reply.Split('\n');
        var output = new List<string>();
        var (fence, changed) = (false, false);
        var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new List<string>(); // the pictures named in the block so far: after the block, so a table, list or quote stays whole
        void Flush()
        {
            if (pending.Count == 0)
                return;
            output.Add("");
            output.AddRange(pending);
            pending.Clear();
        }
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (!fence && (line.Trim().Length == 0 || line.TrimStart().StartsWith("```")))
                Flush(); // a blank line or an opening fence ends the block
            if (line.TrimStart().StartsWith("```"))
                fence = !fence;
            if (fence || line.TrimStart().StartsWith("```") || line.StartsWith("Image generated and shown to the user.") || line.StartsWith("Video generated and shown to the user.")) // generate_image's and generate_video's lines: shown already
            {
                output.Add(line);
                continue;
            }
            var linked = Linked.Replace(line, m =>
            {
                if (Already(m.Groups["src"].Value))
                    return "";
                if (Kept(m.Groups["src"].Value) is not { } k)
                    return m.Value;
                shown.Add(k);
                return $"![{m.Groups["alt"].Value}]({k})";
            });
            changed |= linked != line;
            output.Add(linked);
            foreach (Match m in Named.Matches(Linked.Replace(line, "")))
                if (!Already(m.Groups["p"].Value) && Kept(m.Groups["p"].Value) is { } k && shown.Add(k))
                {
                    pending.Add($"![{Path.GetFileName(m.Groups["p"].Value).Replace(']', ')')}]({k})");
                    changed = true;
                }
        }
        Flush();
        return changed ? string.Join("\n", output) : reply;
    }

    // --webapp-smoke: the cases a reply's pictures meet, in a temp folder; null when all hold.
    internal static string? Smoke()
    {
        var root = Path.Combine(Path.GetTempPath(), "ao-chatpictures-" + Guid.NewGuid().ToString("N"));
        var (src, kept) = (Path.Combine(root, "My Charts"), Path.Combine(root, "chatpictures"));
        Directory.CreateDirectory(src);
        Directory.CreateDirectory(kept);
        string Png(string dir, string name) { var p = Path.Combine(dir, name); File.WriteAllBytes(p, [0x89, 0x50, 0x4E, 0x47]); return p; }
        string Run(string text) => Keep(text, kept, [kept]);
        string[] Copies() => Directory.GetFiles(kept);
        try
        {
            var ab = Png(src, "a b.png");
            var said = $"Chart saved: `{ab}` (daily)\nNext line.";
            var got = Run(said);
            if (Copies() is not [var abCopy] || Path.GetFileName(abCopy) is var n && !n.EndsWith("-a b.png")
                || got != $"Chart saved: `{ab}` (daily)\nNext line.\n\n![a b.png]({abCopy})") // after its paragraph
                return $"a path in backticks: [{got}], copies [{string.Join(", ", Copies())}]";
            File.Delete(ab);
            if (!File.Exists(abCopy))
                return "the copy went with the original";

            var c = Png(src, "c.png");
            got = Run($"Here:\n\n![Chart]({c})");
            if (Copies().Length != 2 || Copies().FirstOrDefault(f => f.EndsWith("-c.png")) is not { } cCopy || got != $"Here:\n\n![Chart]({cCopy})")
                return $"a linked picture: [{got}]";

            var csv = Path.Combine(src, "d.csv");
            File.WriteAllText(csv, "x");
            foreach (var plain in new[] { $"Data in `{csv}`.", $"Saved to `{Path.Combine(src, "gone.png")}`.", "No pictures here.\n\n```\ncode\n```", "" })
                if (Run(plain) != plain || Copies().Length != 2)
                    return $"text without a picture changed: [{plain}] → [{Run(plain)}]";

            var e = Png(src, "e.png");
            got = Run($"See {e} and again `{e}`.");
            if (Copies().Count(f => f.EndsWith("-e.png")) != 1 || Regex.Matches(got, @"!\[").Count != 1 || !got.StartsWith($"See {e} and again `{e}`.\n\n![e.png]("))
                return $"a picture named twice: [{got}]";

            var ownPic = Png(kept, "mine.png");
            var before = Copies().Length;
            got = Run($"Made `{ownPic}`");
            if (Copies().Length != before || got != $"Made `{ownPic}`\n\n![mine.png]({ownPic})")
                return $"a picture already the app's: [{got}]";

            var (f1, f2) = (Png(src, "f1.png"), Png(src, "f2.png"));
            got = Run($"Two: `{f1}` and `{f2}`");
            if (!Regex.IsMatch(got, @"\n\n!\[f1\.png\]\([^)]+-f1\.png\)\n!\[f2\.png\]\([^)]+-f2\.png\)$"))
                return $"two pictures on one line: [{got}]";

            var inFence = Png(src, "g.png");
            var fenced = $"```\n{inFence}\n```";
            if (Run(fenced) != fenced)
                return "a path inside a code block was shown";
            var generated = $"Image generated and shown to the user. Model: m. Size: 1x1. Seed: 1. Saved: {inFence}. Prompt: `{inFence}`";
            if (Run(generated) != generated)
                return "generate_image's line changed";
            var made = Png(kept, "made.png");
            if (Keep($"Here it is:\n\n![Dragon]({made.Replace('\\', '/')})", kept, [kept], [made]) is var once && once.Contains("!["))
                return $"a link to the picture generate_image showed: [{once}]";
            if (Keep($"Saved to `{made}`.", kept, [kept], [made]) is var named && named != $"Saved to `{made}`.")
                return $"a path to the picture generate_image showed: [{named}]";
            if (!Keep($"Also ![Other]({ownPic})", kept, [kept], [made]).Contains($"![Other]({ownPic})"))
                return "a different picture was dropped with the one generate_image showed";

            var plainDir = Path.Combine(root, "plain");
            Directory.CreateDirectory(plainDir);
            var h = Png(plainDir, "h.png");
            if (Run($"I saved the chart to {h}.") is var ended && !Regex.IsMatch(ended, @"\n\n!\[h\.png\]\([^)]+-h\.png\)$"))
                return $"a bare path ending a sentence: [{ended}]";
            var paren = Png(src, "Screenshot (2).png");
            if (Run($"See `{paren}`") is var parened && (Regex.Match(parened, @"!\[[^\]]*\]\((?<p>[^)]+)\)$") is not { Success: true } pm || !File.Exists(pm.Groups["p"].Value)))
                return $"a name with brackets did not link to its copy: [{parened}]";
            var t = Png(src, "t.png");
            got = Run($"| a | b |\n|---|---|\n| d | `{t}` |\n| e | f |\n\nAfter.");
            if (!got.StartsWith($"| a | b |\n|---|---|\n| d | `{t}` |\n| e | f |\n\n![t.png](") || !got.EndsWith(")\n\nAfter."))
                return $"a picture named in a table split it: [{got}]";
            if (Markdown.LocalPicture(@"\\localhost\share\x.png") is not null || Markdown.LocalPicture("file://localhost/share/x.png") is not null)
                return "a network path counts as a picture on this PC";

            // the layout (Markdown.cs): two pictures on consecutive lines side by side with captions; one stays in its paragraph
            string Real(string name)
            {
                var p = Path.Combine(src, name);
                var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(System.Windows.Media.Imaging.BitmapSource.Create(4, 4, 96, 96,
                    System.Windows.Media.PixelFormats.Bgr32, null, new byte[64], 16)));
                using (var file = File.Create(p))
                    png.Save(file);
                return p;
            }
            var (r1, r2) = (Real("r1.png"), Real("r2.png"));
            if (Markdown.ToDocument($"![One]({r1})\n![Two]({r2})", 14).Blocks.FirstBlock is not System.Windows.Documents.BlockUIContainer
                { Child: System.Windows.Controls.WrapPanel { Children.Count: 2 } row } || row.Children[0] is not System.Windows.Controls.StackPanel { Children: [_, System.Windows.Controls.TextBlock { Text: "One" }] })
                return "two pictures were not side by side with captions";
            if (Markdown.ToDocument($"![One]({r1})", 14).Blocks.FirstBlock is not System.Windows.Documents.Paragraph)
                return "one picture left its paragraph";
            // the same picture through this PC's admin share (a network path that exists): never a picture to show or keep
            var unc = $@"\\localhost\{r1[0]}$\{r1[3..]}";
            if (File.Exists(unc) && (Markdown.LocalPicture(unc) is not null || Run($"![x]({unc})") != $"![x]({unc})"))
                return "a picture on a network path was shown";
            return null;
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }
}
