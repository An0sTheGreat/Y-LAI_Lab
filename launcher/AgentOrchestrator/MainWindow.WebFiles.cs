using System.IO;

namespace AgentOrchestrator;

// The web app's file explorer, its reading routes (GET /api/files/...): every one behind FilesGate (MainWindow.FileAccess.cs), every
// path through WebPcPath, and the hidden names (WebShown) left out of listings and zips. Times are milliseconds since 1970 (UTC).
public partial class MainWindow
{
    private static readonly (int, object) WebBadPath = (400, new { error = "BadPath" });
    private static readonly string[] WebThumbTypes = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp"];

    private static (int, object) WebFilesGet(string route, IReadOnlyDictionary<string, string> query)
    {
        var path = query.GetValueOrDefault("path") ?? "";
        return route switch
        {
            "list" => WebFilesList(query.GetValueOrDefault("dir") ?? ""),
            "places" => (200, WebFilesPlaces()),
            "text" => WebFilesText(path),
            "download" => WebPcPath(path) is not { } full ? WebBadPath
                : File.Exists(full) ? (200, new WebServer.FileBody(full, WebServer.ContentType(full), Path.GetFileName(full))) : WebNotFound,
            "zip" => WebFilesZip(query.GetValueOrDefault("paths") ?? "", query.GetValueOrDefault("name") ?? ""),
            _ => WebNotFound,
        };
    }

    private static long WebMs(DateTime utc) => new DateTimeOffset(utc).ToUnixTimeMilliseconds();

    private static IEnumerable<DriveInfo> WebDrives() => DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType != DriveType.Network);

    // No dir: the drives. Folders first, then files, by name; an entry whose details can't be read is left out.
    private static (int, object) WebFilesList(string dir)
    {
        if (dir.Length == 0)
            return (200, new { dir, items = WebDrives().Select(d => new { name = d.Name, dir = true, size = (long?)null, mtime = (long?)null, type = "Drive" }).ToList() });
        if (WebPcPath(dir) is not { } full)
            return WebBadPath;
        if (!Directory.Exists(full))
            return WebNotFound;
        try
        {
            var items = new List<object>();
            foreach (var i in new DirectoryInfo(full).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 })
                         .Where(WebShown).OrderBy(i => i is not DirectoryInfo).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
                try { items.Add(new { name = i.Name, dir = i is DirectoryInfo, size = (i as FileInfo)?.Length, mtime = WebMs(i.LastWriteTimeUtc), type = WebFileType(i) }); }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            return (200, new { dir = full, items });
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return (403, new { error = x.Message }); }
    }

    // Explorer's Type column: "Folder", "PNG image", "MD file", "File".
    private static string WebFileType(FileSystemInfo i)
    {
        var ext = i.Extension.ToLowerInvariant();
        return i is DirectoryInfo ? "Folder" : ext.Length < 2 ? "File" : ext[1..].ToUpperInvariant() + (WebThumbTypes.Contains(ext) ? " image" : " file");
    }

    private static object WebFilesPlaces() => new
    {
        home = Home,
        desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        downloads = Path.Combine(Home, "Downloads"), // ponytail: the default place; SHGetKnownFolderPath(FOLDERID_Downloads) if a moved one matters
        pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        drives = WebDrives().Select(d => new { name = d.Name, free = d.AvailableFreeSpace, total = d.TotalSize }).ToList(),
    };

    // A JPEG at most `width` (64-512) wide, made by the chat pictures' downscale; 404 for anything but a picture it can decode
    // (over WebSmaller's pixel limit included). Two at a time, so a folder of photos can't fill the memory.
    private static readonly SemaphoreSlim WebThumbGate = new(2);
    private static async Task<(int, object)> WebFilesThumb(string path, int width)
    {
        if (WebPcPath(path) is not { } full)
            return WebBadPath;
        if (!WebThumbTypes.Contains(Path.GetExtension(full).ToLowerInvariant()) || !File.Exists(full))
            return WebNotFound;
        await WebThumbGate.WaitAsync();
        try { return WebSmaller(full, Math.Clamp(width, 64, 512), always: true) is { } jpeg ? (200, new WebServer.Response(200, "image/jpeg", jpeg)) : WebNotFound; }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return WebNotFound; }
        finally { WebThumbGate.Release(); }
    }

    // The editor's rules (WebTextFile): over WebCodeMaxBytes or a NUL is not text. mtime is read first, for a save's precondition.
    private static (int, object) WebFilesText(string path)
    {
        if (WebPcPath(path) is not { } full)
            return WebBadPath;
        if (!File.Exists(full))
            return WebNotFound;
        try
        {
            var mtime = WebMs(File.GetLastWriteTimeUtc(full));
            if (new FileInfo(full).Length > WebCodeMaxBytes)
                return (415, new { error = "NotText" });
            var text = File.ReadAllText(full);
            return WebNotText(text) ? (415, new { error = "NotText" }) : (200, new { text, mtime });
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return (403, new { error = x.Message }); }
    }

    // paths: full paths split by '|'. name: the download's, ".zip" added; by default the one path's name, or "files".
    private static (int, object) WebFilesZip(string paths, string name)
    {
        var full = paths.Split('|', StringSplitOptions.RemoveEmptyEntries).Select(WebPcPath).ToList();
        if (full.Count == 0 || full.Any(p => p is null))
            return WebBadPath;
        if (full.Any(p => !File.Exists(p) && !Directory.Exists(p)))
            return WebNotFound;
        if (name.Length == 0)
            name = full.Count == 1 && Path.GetFileName(Path.TrimEndingDirectorySeparator(full[0]!)) is { Length: > 0 } one ? one : "files";
        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            name += ".zip";
        return (200, new WebServer.ZipBody(full!, name));
    }
}
