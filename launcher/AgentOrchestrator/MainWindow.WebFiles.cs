using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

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
            "list" => WebFilesList(query.GetValueOrDefault("dir") ?? "", query.GetValueOrDefault("hidden") == "1"),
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

    // No dir: the drives. hidden: also the Hidden and System items (never .git or api_key.txt), each marked hidden: true. Folders first, then files, by name; an entry whose details can't be read is left out.
    private static (int, object) WebFilesList(string dir, bool hidden)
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
                         .Where(i => hidden ? !WebHiddenName(i.Name) : WebShown(i)).OrderBy(i => i is not DirectoryInfo).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
                try { items.Add(new { name = i.Name, dir = i is DirectoryInfo, size = (i as FileInfo)?.Length, mtime = WebMs(i.LastWriteTimeUtc), type = WebFileType(i), hidden = (i.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0 ? true : (bool?)null }); }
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
                "save" => WebFilesSave(WebField(json, "path"), json.ValueKind == JsonValueKind.Object && json.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null,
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
    // (Windows drops them; this covers . and ..), no device name before the first dot (CON, nul.txt), and not a hidden name.
    private static (int, object)? WebBadName(string name) =>
        name.Length == 0 || name.EndsWith('.') || name.EndsWith(' ') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || Regex.IsMatch(name.Split('.')[0], "^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase) ? (400, new { error = "BadName" })
        : WebHiddenName(name) ? (400, new { error = "HiddenName" }) : null;

    // A target built from a checked folder and a name goes through WebPcPath too, so a short name (API_KE~1.TXT) or a link is checked
    // as what it stands for: "HiddenName" when that is a hidden name, else "BadPath"; null, with its long form, when it passes.
    private static string? WebTargetError(string built, out string full)
    {
        full = WebPcPath(built) ?? "";
        if (full.Length > 0)
            return null;
        var buffer = new char[32768];
        var length = GetLongPathNameW(built, buffer, (uint)buffer.Length);
        return WebHiddenName(Path.GetFileName(length is > 0 and < 32768 ? new string(buffer, 0, (int)length) : built)) ? "HiddenName" : "BadPath";
    }

    // A file or folder to rename, move, copy or delete: one that exists, and not a drive's root.
    private static (int, object)? WebItemRefusal(string path, out string full)
    {
        full = WebPcPath(path) ?? "";
        return full.Length == 0 || Path.GetDirectoryName(full) is null ? WebBadPath : Path.Exists(full) ? null : WebNotFound;
    }

    private static List<string> WebStrings(JsonElement json, string name) =>
        json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String ? e.GetString()! : "").ToList() : [];

    // The editor's save: 409 Stale (with the mtime on disk) when the file changed since it was read; UTF-8, a BOM kept. Written to a
    // file beside it that then replaces it, so a failed write leaves the old text whole.
    private static (int, object) WebFilesSave(string path, string? text, long mtime)
    {
        if (text is null)
            return (400, new { error = "NoText" });
        if (WebPcPath(path) is not { } full)
            return WebBadPath;
        if (!File.Exists(full))
            return WebNotFound;
        if (WebTargetError(full + ".save~", out var temp) is { } error)
            return (400, new { error });
        lock (WebFileLock(full))
        {
            var now = WebMs(File.GetLastWriteTimeUtc(full));
            if (now != mtime)
                return (409, new { error = "Stale", mtime = now });
            var head = new byte[3];
            int read;
            using (var file = File.OpenRead(full))
                read = file.ReadAtLeast(head, 3, throwOnEndOfStream: false);
            try
            {
                File.WriteAllText(temp, text, new UTF8Encoding(read == 3 && head.AsSpan().SequenceEqual(Encoding.UTF8.Preamble)));
                File.Replace(temp, full, null);
            }
            finally { File.Delete(temp); } // gone after a replace; a failed one's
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
        if (WebTargetError(target, out var resolved) is { } error)
            return (400, new { error });
        if (Path.Exists(target) && !resolved.Equals(full, StringComparison.OrdinalIgnoreCase)) // a change of case only is no clash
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
            if (WebTargetError(Path.Join(into, Path.GetFileName(from)), out var to) is { } error)
                return (400, new { error });
            items.Add((from, to));
        }
        if (items.Count == 0)
            return WebBadPath;
        if (move)
            items.RemoveAll(i => i.From.Equals(i.To, StringComparison.OrdinalIgnoreCase));
        // a name there, or one an earlier item of this request takes (p\a.txt and q\a.txt into one folder)
        var clashes = items.Where((i, n) => Path.Exists(i.To) || items.Take(n).Any(e => e.To.Equals(i.To, StringComparison.OrdinalIgnoreCase))).ToList();
        if (clash == "ask" && clashes.Count > 0)
            return (409, new { error = "Clash", names = clashes.Select(i => Path.GetFileName(i.To)).Distinct(StringComparer.OrdinalIgnoreCase).ToList() });
        if (clash == "replace" && clashes.Where(i => Path.Exists(i.To) && Directory.Exists(i.From) != Directory.Exists(i.To)).Select(i => Path.GetFileName(i.To)).ToList() is { Count: > 0 } kinds)
            return (409, new { error = "Exists", names = kinds }); // a file and a folder of one name: neither replaces the other
        var done = 0;
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (from, to) in items)
        {
            var target = to;
            if (Path.Exists(to))
            {
                if (clash == "skip" || from.Equals(to, StringComparison.OrdinalIgnoreCase) && clash == "replace") // a copy onto itself
                    continue;
                if (clash == "both" || placed.Contains(to)) // "replace" never over an earlier item of this request: that one is kept apart
                    target = WebFreeName(to, folder: Directory.Exists(from));
            }
            placed.Add(target);
            try
            {
                if (WebPlace(from, target, move) is { } error)
                    return (400, new { error, done });
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return (403, new { error = x.Message, done }); }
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
    // folder moved that way stays behind holding just them, and a link in the folder merged into is left as it is, not walked or
    // written through. Every target goes through WebPcPath (WebTargetError): its refusal stops the walk and is returned.
    private static string? WebPlace(string from, string target, bool move)
    {
        if (WebTargetError(target, out target) is { } error)
            return error;
        if (File.Exists(from))
        {
            if (move)
                File.Move(from, target, overwrite: true);
            else
                File.Copy(from, target, overwrite: true);
            return null;
        }
        if (move && !Path.Exists(target) && string.Equals(Path.GetPathRoot(from), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase))
        {
            Directory.Move(from, target);
            return null;
        }
        Directory.CreateDirectory(target);
        foreach (var child in new DirectoryInfo(from).EnumerateFileSystemInfos())
        {
            var into = Path.Join(target, child.Name);
            if (child.LinkTarget is not null || WebHiddenName(child.Name) || (Directory.Exists(into) ? new DirectoryInfo(into) : (FileSystemInfo)new FileInfo(into)).LinkTarget is not null)
                continue;
            if (WebPlace(child.FullName, into, move) is { } refused)
                return refused;
        }
        if (move && !Directory.EnumerateFileSystemEntries(from).Any())
            Directory.Delete(from);
        return null;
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
            else if (!WebRecycle(full))
                return (500, new { error = "RecycleFailed", done });
            done++;
        }
        return (200, new { done });
    }

    // An upload's file in dir: the name bare, the folder there, and the file and its .part~ through WebPcPath (WebTargetError).
    private static (int, object)? WebUploadRefusal(string dir, string name, out string final, out string part)
    {
        final = part = "";
        if (WebBadName(name) is { } bad)
            return bad;
        if (WebPcPath(dir) is not { } full)
            return WebBadPath;
        if (!Directory.Exists(full))
            return WebNotFound;
        var error = WebTargetError(Path.Join(full, name), out final) ?? WebTargetError(final + ".part~", out part);
        return error is null ? null : (400, new { error });
    }

    // An unfinished upload's .part~ and the time of its last chunk, so one a phone dropped (no cancel) is deleted once 10 minutes
    // idle: at each upload request and at Quit. One a crash left is deleted by the next offset-0 chunk into its folder, by its last write.
    private static readonly ConcurrentDictionary<string, DateTime> WebUploadParts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly TimeSpan WebPartIdle = TimeSpan.FromMinutes(10);

    internal static void WebSweepParts()
    {
        foreach (var (part, _) in WebUploadParts)
            lock (WebFileLock(part))
                if (WebUploadParts.TryGetValue(part, out var last) && DateTime.UtcNow - last > WebPartIdle)
                    try
                    {
                        File.Delete(part);
                        WebUploadParts.TryRemove(part, out _);
                    }
                    catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }

    private static void WebSweepFolderParts(string dir)
    {
        foreach (var stale in Directory.EnumerateFiles(dir, "*.part~"))
            lock (WebFileLock(stale))
                try
                {
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(stale) > WebPartIdle)
                    {
                        File.Delete(stale);
                        WebUploadParts.TryRemove(stale, out _);
                    }
                }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }

    // A chunk of an upload (the raw body) written at offset into <dir>\<name>.part~, which becomes name when the chunk ends at total.
    // One file's chunks take turns, and each must start where the .part~ ends (409 Offset with its size), so a chunk after a cancel
    // makes nothing. clash is asked at offset 0, before any bytes; a name taken by the end is kept apart ("both") unless "replace" or "skip".
    private static (int, object) WebFilesUpload(IReadOnlyDictionary<string, string> query, byte[] body)
    {
        WebSweepParts();
        if (WebUploadRefusal(query.GetValueOrDefault("dir") ?? "", query.GetValueOrDefault("name") ?? "", out var final, out var part) is { } refused)
            return refused;
        var clash = query.GetValueOrDefault("clash") is { Length: > 0 } c ? c : "ask";
        if (clash is not ("ask" or "replace" or "skip" or "both"))
            return (400, new { error = "BadClash" });
        if (!long.TryParse(query.GetValueOrDefault("offset"), out var offset) || !long.TryParse(query.GetValueOrDefault("total"), out var total) || offset < 0 || offset + body.Length > total)
            return (400, new { error = "BadRange" });
        if (offset == 0)
            WebSweepFolderParts(Path.GetDirectoryName(final)!); // before this file's lock, so two uploads' sweeps never wait on each other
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
                WebUploadParts.TryRemove(part, out _);
                File.Delete(part);
                throw;
            }
            if (offset + body.Length < total)
            {
                WebUploadParts[part] = DateTime.UtcNow;
                return (200, new { size = offset + body.Length });
            }
            WebUploadParts.TryRemove(part, out _);
            if (Path.Exists(final))
            {
                if (clash == "skip")
                {
                    File.Delete(part);
                    return (200, new { skipped = true });
                }
                if ((clash != "replace" || Directory.Exists(final)) && WebTargetError(WebFreeName(final, folder: false), out final) is { } error)
                {
                    File.Delete(part);
                    return (400, new { error });
                }
            }
            File.Move(part, final, overwrite: true);
            return (200, new { path = final });
        }
    }

    private static (int, object) WebFilesUploadCancel(string dir, string name)
    {
        if (WebUploadRefusal(dir, name, out _, out var part) is { } refused)
            return refused;
        lock (WebFileLock(part))
        {
            File.Delete(part);
            WebUploadParts.TryRemove(part, out _);
        }
        return (200, new { ok = true });
    }

    // The Recycle Bin through the shell's IFileOperation, on an STA thread of its own: never a dialog on the PC (no progress,
    // confirmation or error UI), and an item the bin can't take (a drive without one, one too big for it), which the shell would
    // delete for good, is refused in PreDeleteItem instead. True when the item went to the bin.
    private static bool WebRecycle(string full)
    {
        var recycled = false;
        var thread = new Thread(() =>
        {
            object? op = null;
            var item = IntPtr.Zero; // the IShellItem pointer itself: an object marshals its IUnknown, which DeleteItem can't use
            try
            {
                op = new FileOperationClass();
                var files = (IFileOperation)op;
                var sink = new WebRecycleSink();
                files.Advise(sink);
                files.SetOperationFlags(0x4 | 0x10 | 0x400 | 0x80000); // FOF_SILENT | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOFX_RECYCLEONDELETE
                var iid = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"); // IShellItem
                SHCreateItemFromParsingName(full, IntPtr.Zero, ref iid, out item);
                files.DeleteItem(item, IntPtr.Zero);
                files.PerformOperations();
                recycled = !sink.Refused && !files.GetAnyOperationsAborted() && !Path.Exists(full);
            }
            catch (Exception) { } // a COM failure, an abort among them: not recycled (and nothing may escape this thread)
            finally
            {
                if (item != IntPtr.Zero) Marshal.Release(item);
                if (op is not null) Marshal.ReleaseComObject(op);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true; // a hung shell extension neither holds the request forever nor keeps the app alive after --quit
        thread.Start();
        return thread.Join(TimeSpan.FromSeconds(60)) && recycled;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid iid, out IntPtr item);

    [ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
    private class FileOperationClass { }

    // The vtable in order; only Advise, SetOperationFlags, DeleteItem, PerformOperations and GetAnyOperationsAborted are called.
    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        uint Advise(IFileOperationProgressSink sink);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage(IntPtr message);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr properties);
        void SetOwnerWindow(IntPtr owner);
        void ApplyPropertiesToItem(IntPtr item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IntPtr item, IntPtr newName, IntPtr sink);
        void RenameItems(IntPtr items, IntPtr newName);
        void MoveItem(IntPtr item, IntPtr dest, IntPtr newName, IntPtr sink);
        void MoveItems(IntPtr items, IntPtr dest);
        void CopyItem(IntPtr item, IntPtr dest, IntPtr newName, IntPtr sink);
        void CopyItems(IntPtr items, IntPtr dest);
        void DeleteItem(IntPtr item, IntPtr sink);
        void DeleteItems(IntPtr items);
        void NewItem(IntPtr dest, uint attributes, IntPtr name, IntPtr template, IntPtr sink);
        void PerformOperations();
        [return: MarshalAs(UnmanagedType.Bool)] bool GetAnyOperationsAborted();
    }

    // Public, as a COM callback interface must be visible to COM.
    [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int result);
        [PreserveSig] int PreRenameItem(uint flags, IntPtr item, IntPtr newName);
        [PreserveSig] int PostRenameItem(uint flags, IntPtr item, IntPtr newName, int result, IntPtr newItem);
        [PreserveSig] int PreMoveItem(uint flags, IntPtr item, IntPtr dest, IntPtr newName);
        [PreserveSig] int PostMoveItem(uint flags, IntPtr item, IntPtr dest, IntPtr newName, int result, IntPtr newItem);
        [PreserveSig] int PreCopyItem(uint flags, IntPtr item, IntPtr dest, IntPtr newName);
        [PreserveSig] int PostCopyItem(uint flags, IntPtr item, IntPtr dest, IntPtr newName, int result, IntPtr newItem);
        [PreserveSig] int PreDeleteItem(uint flags, IntPtr item);
        [PreserveSig] int PostDeleteItem(uint flags, IntPtr item, int result, IntPtr newItem);
        [PreserveSig] int PreNewItem(uint flags, IntPtr dest, IntPtr newName);
        [PreserveSig] int PostNewItem(uint flags, IntPtr dest, IntPtr newName, IntPtr template, uint attributes, int result, IntPtr newItem);
        [PreserveSig] int UpdateProgress(uint total, uint done);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    // PreDeleteItem without TSF_DELETE_RECYCLE_IF_POSSIBLE (0x80) is a delete for good: E_ABORT stops it.
    public sealed class WebRecycleSink : IFileOperationProgressSink
    {
        public bool Refused;
        public int PreDeleteItem(uint flags, IntPtr item)
        {
            if ((flags & 0x80) != 0)
                return 0;
            Refused = true;
            return unchecked((int)0x80004004);
        }
        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint flags, IntPtr item, IntPtr newName) => 0;
        public int PostRenameItem(uint flags, IntPtr item, IntPtr newName, int result, IntPtr newItem) => 0;
        public int PreMoveItem(uint flags, IntPtr item, IntPtr dest, IntPtr newName) => 0;
        public int PostMoveItem(uint flags, IntPtr item, IntPtr dest, IntPtr newName, int result, IntPtr newItem) => 0;
        public int PreCopyItem(uint flags, IntPtr item, IntPtr dest, IntPtr newName) => 0;
        public int PostCopyItem(uint flags, IntPtr item, IntPtr dest, IntPtr newName, int result, IntPtr newItem) => 0;
        public int PostDeleteItem(uint flags, IntPtr item, int result, IntPtr newItem) => 0;
        public int PreNewItem(uint flags, IntPtr dest, IntPtr newName) => 0;
        public int PostNewItem(uint flags, IntPtr dest, IntPtr newName, IntPtr template, uint attributes, int result, IntPtr newItem) => 0;
        public int UpdateProgress(uint total, uint done) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
}
