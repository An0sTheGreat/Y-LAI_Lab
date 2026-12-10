using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using VbFiles = Microsoft.VisualBasic.FileIO;

namespace AgentOrchestrator;

// The web app's file explorer, its reading routes (GET /api/files/...) and writing ones (POST): every one behind FilesGate
// (MainWindow.FileAccess.cs), every path through WebPcPath, and the hidden names (WebShown) left out of listings and zips and never
// written to by name. Times are milliseconds since 1970 (UTC).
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

    // The writing routes: JSON bodies, but upload's body is the chunk itself. A file system refusal partway answers 403 with its message.
    private static (int, object) WebFilesPost(string route, IReadOnlyDictionary<string, string> query, byte[] body)
    {
        var json = route == "upload" ? default : WebBody(body);
        try
        {
            return route switch
            {
                "save" => WebFilesSave(WebField(json, "path"), WebField(json, "text"),
                    json.ValueKind == JsonValueKind.Object && json.TryGetProperty("mtime", out var m) && m.ValueKind == JsonValueKind.Number && m.TryGetInt64(out var ms) ? ms : 0),
                "mkdir" => WebFilesMkdir(WebField(json, "path")),
                "rename" => WebFilesRename(WebField(json, "path"), WebField(json, "name")),
                "move" or "copy" => WebFilesPlace(json, move: route == "move"),
                "delete" => WebFilesDelete(json),
                "upload" => WebFilesUpload(query, body),
                "upload/cancel" => WebFilesUploadCancel(WebField(json, "dir"), WebField(json, "name")),
                _ => WebNotFound,
            };
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return (403, new { error = x.Message }); }
    }

    // ponytail: one lock object per file written, kept for the app's life; prune them if that ever counts
    private static readonly ConcurrentDictionary<string, object> WebFileLocks = new(StringComparer.OrdinalIgnoreCase);
    private static object WebFileLock(string full) => WebFileLocks.GetOrAdd(full, _ => new object());

    // A name for rename and upload, and a new folder's: no separator, wildcard, ':' or control character, no trailing dot or space
    // (Windows drops them; this covers . and ..), and not a hidden name.
    private static (int, object)? WebBadName(string name) =>
        name.Length == 0 || name.EndsWith('.') || name.EndsWith(' ') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ? (400, new { error = "BadName" })
        : WebHiddenName(name) ? (400, new { error = "HiddenName" }) : null;

    // A file or folder to rename, move, copy or delete: one that exists, and not a drive's root.
    private static (int, object)? WebItemRefusal(string path, out string full)
    {
        full = WebPcPath(path) ?? "";
        return full.Length == 0 || Path.GetDirectoryName(full) is null ? WebBadPath : Path.Exists(full) ? null : WebNotFound;
    }

    private static List<string> WebStrings(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : "").ToList() : [];

    // The editor's save: 409 Stale (with the mtime on disk) when the file changed since it was read; UTF-8, a BOM kept.
    private static (int, object) WebFilesSave(string path, string text, long mtime)
    {
        if (WebPcPath(path) is not { } full)
            return WebBadPath;
        if (!File.Exists(full))
            return WebNotFound;
        lock (WebFileLock(full))
        {
            var now = WebMs(File.GetLastWriteTimeUtc(full));
            if (now != mtime)
                return (409, new { error = "Stale", mtime = now });
            var head = new byte[3];
            int read;
            using (var file = File.OpenRead(full))
                read = file.ReadAtLeast(head, 3, throwOnEndOfStream: false);
            File.WriteAllText(full, text, new UTF8Encoding(read == 3 && head.AsSpan().SequenceEqual(Encoding.UTF8.Preamble)));
            return (200, new { mtime = WebMs(File.GetLastWriteTimeUtc(full)) });
        }
    }

    private static (int, object) WebFilesMkdir(string path)
    {
        if (WebBadName(Path.GetFileName(path)) is { } bad)
            return bad;
        if (WebPcPath(path) is not { } full)
            return WebBadPath;
        if (Path.Exists(full))
            return (409, new { error = "Exists" });
        if (!Directory.Exists(Path.GetDirectoryName(full)))
            return WebNotFound;
        Directory.CreateDirectory(full);
        return (200, new { path = full });
    }

    private static (int, object) WebFilesRename(string path, string name)
    {
        if (WebBadName(name) is { } bad)
            return bad;
        if (WebItemRefusal(path, out var full) is { } refused)
            return refused;
        var target = Path.Join(Path.GetDirectoryName(full), name);
        if (Path.Exists(target) && !target.Equals(full, StringComparison.OrdinalIgnoreCase)) // a change of case only is no clash
            return (409, new { error = "Exists" });
        if (Directory.Exists(full))
            Directory.Move(full, target);
        else
            File.Move(full, target);
        return (200, new { path = target });
    }

    // Move or copy paths into dest. clash: "ask" (409 Clash with the names there, nothing changed), "replace" (a file overwritten, a
    // folder merged), "skip", or "both" ("name (2).ext"). A move into the folder an item is already in leaves it be.
    private static (int, object) WebFilesPlace(JsonElement json, bool move)
    {
        var clash = WebField(json, "clash") is { Length: > 0 } c ? c : "ask";
        if (clash is not ("ask" or "replace" or "skip" or "both"))
            return (400, new { error = "BadClash" });
        var dest = WebField(json, "dest");
        if (WebHiddenName(Path.GetFileName(Path.TrimEndingDirectorySeparator(dest))))
            return (400, new { error = "HiddenName" });
        if (WebPcPath(dest) is not { } into)
            return WebBadPath;
        if (!Directory.Exists(into))
            return WebNotFound;
        var items = new List<(string From, string To)>();
        foreach (var path in WebStrings(json, "paths"))
        {
            if (WebItemRefusal(path, out var from) is { } refused)
                return refused;
            if (Directory.Exists(from) && WebWithin(into, from))
                return (400, new { error = "IntoItself" });
            items.Add((from, Path.Join(into, Path.GetFileName(from))));
        }
        if (items.Count == 0)
            return WebBadPath;
        if (move)
            items.RemoveAll(i => i.From.Equals(i.To, StringComparison.OrdinalIgnoreCase));
        var clashes = items.Where(i => Path.Exists(i.To)).ToList();
        if (clash == "ask" && clashes.Count > 0)
            return (409, new { error = "Clash", names = clashes.Select(i => Path.GetFileName(i.To)).ToList() });
        if (clash == "replace" && clashes.Where(i => Directory.Exists(i.From) != Directory.Exists(i.To)).Select(i => Path.GetFileName(i.To)).ToList() is { Count: > 0 } kinds)
            return (409, new { error = "Exists", names = kinds }); // a file and a folder of one name: neither replaces the other
        var done = 0;
        foreach (var (from, to) in items)
        {
            var target = to;
            if (Path.Exists(to))
            {
                if (clash == "skip" || from.Equals(to, StringComparison.OrdinalIgnoreCase) && clash == "replace") // a copy onto itself
                    continue;
                if (clash == "both")
                    target = WebFreeName(to, folder: Directory.Exists(from));
            }
            WebPlace(from, target, move);
            done++;
        }
        return (200, new { done });
    }

    // "name (2).ext", then (3) and on: the first that is free. A folder keeps its whole name: "a.b (2)".
    private static string WebFreeName(string target, bool folder)
    {
        var dir = Path.GetDirectoryName(target);
        var (stem, ext) = folder ? (Path.GetFileName(target), "") : (Path.GetFileNameWithoutExtension(target), Path.GetExtension(target));
        for (var n = 2; ; n++)
            if (Path.Join(dir, $"{stem} ({n}){ext}") is var free && !Path.Exists(free))
                return free;
    }

    // A file onto target (one there replaced), or a folder: renamed there whole when target is free on the same drive, else merged
    // into it, files inside replaced. In that walk links and the hidden names are left where they are, as zips leave them out, so a
    // folder moved that way stays behind holding just them.
    private static void WebPlace(string from, string target, bool move)
    {
        if (File.Exists(from))
        {
            if (move)
                File.Move(from, target, overwrite: true);
            else
                File.Copy(from, target, overwrite: true);
            return;
        }
        if (move && !Path.Exists(target) && string.Equals(Path.GetPathRoot(from), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase))
        {
            Directory.Move(from, target);
            return;
        }
        Directory.CreateDirectory(target);
        foreach (var child in new DirectoryInfo(from).EnumerateFileSystemInfos())
            if (child.LinkTarget is null && !WebHiddenName(child.Name))
                WebPlace(child.FullName, Path.Join(target, child.Name), move);
        if (move && !Directory.EnumerateFileSystemEntries(from).Any())
            Directory.Delete(from);
    }

    // permanent false: the Recycle Bin, and if that fails 500 RecycleFailed (the page then offers a permanent delete).
    private static (int, object) WebFilesDelete(JsonElement json)
    {
        var permanent = json.ValueKind == JsonValueKind.Object && json.TryGetProperty("permanent", out var p) && p.ValueKind == JsonValueKind.True;
        var items = new List<string>();
        foreach (var path in WebStrings(json, "paths"))
        {
            if (WebItemRefusal(path, out var full) is { } refused)
                return refused;
            items.Add(full);
        }
        if (items.Count == 0)
            return WebBadPath;
        var done = 0;
        foreach (var full in items)
        {
            var folder = Directory.Exists(full);
            if (permanent && folder)
                Directory.Delete(full, recursive: true);
            else if (permanent)
                File.Delete(full);
            else
                try
                {
                    if (folder)
                        VbFiles.FileSystem.DeleteDirectory(full, VbFiles.UIOption.OnlyErrorDialogs, VbFiles.RecycleOption.SendToRecycleBin);
                    else
                        VbFiles.FileSystem.DeleteFile(full, VbFiles.UIOption.OnlyErrorDialogs, VbFiles.RecycleOption.SendToRecycleBin);
                }
                catch (Exception) { return (500, new { error = "RecycleFailed", done }); }
            done++;
        }
        return (200, new { done });
    }

    // An upload's file in dir: the name bare, the folder there.
    private static (int, object)? WebUploadRefusal(string dir, string name, out string final)
    {
        final = "";
        if (WebBadName(name) is { } bad)
            return bad;
        if (WebPcPath(dir) is not { } full)
            return WebBadPath;
        if (!Directory.Exists(full))
            return WebNotFound;
        final = Path.Join(full, name);
        return null;
    }

    // A chunk of an upload (the raw body) written at offset into <dir>\<name>.part~, which becomes name when the chunk ends at total.
    // One file's chunks take turns, and each must start where the .part~ ends (409 Offset with its size), so a chunk after a cancel
    // makes nothing. clash is asked at offset 0, before any bytes; a name taken by the end is kept apart ("both") unless "replace" or "skip".
    private static (int, object) WebFilesUpload(IReadOnlyDictionary<string, string> query, byte[] body)
    {
        if (WebUploadRefusal(query.GetValueOrDefault("dir") ?? "", query.GetValueOrDefault("name") ?? "", out var final) is { } refused)
            return refused;
        var clash = query.GetValueOrDefault("clash") is { Length: > 0 } c ? c : "ask";
        if (clash is not ("ask" or "replace" or "skip" or "both"))
            return (400, new { error = "BadClash" });
        if (!long.TryParse(query.GetValueOrDefault("offset"), out var offset) || !long.TryParse(query.GetValueOrDefault("total"), out var total) || offset < 0 || offset + body.Length > total)
            return (400, new { error = "BadRange" });
        var part = final + ".part~";
        lock (WebFileLock(part))
        {
            if (offset == 0 && Path.Exists(final) && clash is "ask" or "skip")
                return clash == "ask" ? (409, new { error = "Clash", names = new[] { Path.GetFileName(final) } }) : (200, new { skipped = true });
            var size = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (offset > 0 && size != offset)
                return (409, new { error = "Offset", size });
            try
            {
                using var file = new FileStream(part, offset == 0 ? FileMode.Create : FileMode.Open, FileAccess.Write, FileShare.None);
                file.Position = offset;
                file.Write(body);
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException)
            {
                File.Delete(part);
                throw;
            }
            if (offset + body.Length < total)
                return (200, new { size = offset + body.Length });
            if (Path.Exists(final))
            {
                if (clash == "skip")
                {
                    File.Delete(part);
                    return (200, new { skipped = true });
                }
                if (clash != "replace" || Directory.Exists(final))
                    final = WebFreeName(final, folder: false);
            }
            File.Move(part, final, overwrite: true);
            return (200, new { path = final });
        }
    }

    private static (int, object) WebFilesUploadCancel(string dir, string name)
    {
        if (WebUploadRefusal(dir, name, out var final) is { } refused)
            return refused;
        var part = final + ".part~";
        lock (WebFileLock(part))
            File.Delete(part);
        return (200, new { ok = true });
    }
}
