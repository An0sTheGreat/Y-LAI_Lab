using System.IO;

namespace AgentOrchestrator;

// The app's own media deletes (videos, pictures, their folders): General settings' "Deleted files go to" picks the Recycle Bin
// (AppSettings.DeletePermanently false) or a permanent delete, where a picture is shredded (ImageGen.Shred) and the rest deleted.
internal static class MediaFiles
{
    internal static Func<bool> Permanent = () => false; // MainWindow: its settings' DeletePermanently
    internal static Action<string> Recycle = LauncherLogic.Recycle; // self-test: a stand-in, so the real Recycle Bin is never touched
    internal static Action<string> Shred = ImageGen.Shred; // self-test: to see it chosen

    // A file or folder, gone (or never there): true; in use or refused: false, and it stays.
    public static bool Delete(string path, bool picture = false)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
                return true;
            if (!Permanent())
                Recycle(path);
            else if (Directory.Exists(path))
                Directory.Delete(path, true);
            else if (picture)
                Shred(path);
            else
                File.Delete(path);
            return true;
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or OperationCanceledException) { return false; }
    }

    // A gallery video (the desktop's and the phone's Delete, a deleted chat's): its mp4, sidecar and "<name>-shots" folder, and its
    // first frame when that is the gallery's own copy (in <VideosFolder>\frames) that neither keep (Kept: the saved first-frame
    // setting, the queued and rendering jobs') nor another video's sidecar still uses. False: something in use stayed.
    public static bool DeleteVideo(string mp4, IEnumerable<string?> keep)
    {
        var sidecar = Path.ChangeExtension(mp4, ".json");
        var frame = FirstFrame(sidecar);
        var ok = Delete(mp4) & Delete(sidecar) & Delete(Path.Combine(Path.GetDirectoryName(mp4)!, Path.GetFileNameWithoutExtension(mp4) + "-shots"));
        if (frame is null || !File.Exists(frame) || !Same(Path.GetDirectoryName(frame), Path.Combine(VideoGen.VideosFolder, "frames")) || FrameInUse(frame, keep))
            return ok;
        return Delete(frame, picture: true) && ok;
    }

    // The first frames a delete keeps: the saved first-frame setting and every job's in the video queue ([0]: the one rendering).
    public static List<string?> Kept(string? saved, IEnumerable<QueuedVideo> queue) => [saved, .. queue.Select(v => v.Job.FirstFrame)];

    // A first frame keep (Kept) or a gallery video's sidecar still uses.
    private static bool FrameInUse(string frame, IEnumerable<string?> keep) =>
        keep.Any(k => Same(frame, k)) || Directory.Exists(VideoGen.VideosFolder) && Directory.EnumerateFiles(VideoGen.VideosFolder, "*.json").Any(other => Same(FirstFrame(other), frame));

    private static string? FirstFrame(string sidecar)
    {
        try { return System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(sidecar))?["firstFrame"]?.GetValue<string>(); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    private static bool Same(string? a, string? b) =>
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    // A joined video's "<name>-shots" folder: everything but shots.json (the plan the same prompt reuses) goes.
    public static void KeepOnlyPlan(string shotsDir)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(shotsDir).ToList())
            if (!string.Equals(Path.GetFileName(entry), "shots.json", StringComparison.OrdinalIgnoreCase))
                Delete(entry, entry.EndsWith(".png", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsPicture(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".gif" or ".bmp";

    // A chat's own media (MainWindow.Sidebar.cs DeleteChatNow): what its messages show in the data root's own folders
    // (ChatPictures.OwnFolders: the gallery's images, its videos, screenshots...) that no other chat shows.
    public static List<string> ChatMedia(ConversationStore store, string id, string dataRoot) =>
        ChatPictures.OwnFolders.SelectMany(f => store.FilesOnlyIn(id, Path.Combine(dataRoot, f))).ToList();

    // A deleted chat's media: a video as the gallery's Delete (DeleteVideo), a picture with its .json sidecar, anything else as it is.
    public static void DeleteChatMedia(IEnumerable<string> files, IEnumerable<string?> keep)
    {
        foreach (var file in files)
            if (file.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                DeleteVideo(file, keep);
            else if (IsPicture(file))
            {
                if (FrameInUse(file, keep)) // a video's first frame stays while a video uses it
                    continue;
                Delete(file, picture: true);
                Delete(Path.ChangeExtension(file, ".json"));
            }
            else
                Delete(file);
    }

    // Once per app start, in the background (MainWindow): the gallery's leftovers. A "<name>-shots" folder whose video is gone goes,
    // the others keep only their plan, and a file in frames that no video's sidecar nor keep (Kept) uses goes;
    // one written since the sweep began (a phone's first frame for a video just queued) stays.
    public static void Sweep(string videosFolder, IEnumerable<string?> keep)
    {
        var began = DateTime.UtcNow;
        try
        {
            if (!Directory.Exists(videosFolder))
                return;
            foreach (var shots in Directory.EnumerateDirectories(videosFolder, "*-shots").ToList())
                if (!File.Exists(shots[..^"-shots".Length] + ".mp4"))
                    Delete(shots);
                else
                    KeepOnlyPlan(shots);
            var frames = Path.Combine(videosFolder, "frames");
            if (!Directory.Exists(frames))
                return;
            var used = Directory.EnumerateFiles(videosFolder, "*.json").Select(FirstFrame).Concat(keep).ToList();
            foreach (var frame in Directory.EnumerateFiles(frames).ToList())
                if (!used.Any(u => Same(u, frame)) && File.GetLastWriteTimeUtc(frame) < began)
                    Delete(frame, IsPicture(frame));
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { } // a folder that can't be read: next start
    }

    internal static void SelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("Media files: " + what);
        }
        Check(!AppSettings.Parse("{}").DeletePermanently, "an old settings.json loads as Recycle Bin");
        Check(AppSettings.Parse(System.Text.Json.JsonSerializer.Serialize(new AppSettings { DeletePermanently = true })).DeletePermanently, "Delete permanently round-trips");
        var (permanentWas, recycleWas, shredWas, videosWas) = (Permanent, Recycle, Shred, VideoGen.VideosFolderOverride);
        var dir = Directory.CreateTempSubdirectory("ao-media-").FullName;
        try
        {
            var used = new List<string>();
            (Recycle, Shred) = (p => { used.Add("recycle"); if (Directory.Exists(p)) Directory.Delete(p, true); else File.Delete(p); }, p => { used.Add("shred"); File.Delete(p); });
            string Make(string name) { var p = Path.Combine(dir, name); File.WriteAllText(p, "x"); return p; }
            Permanent = () => false;
            Check(Delete(Make("a.png"), picture: true) && used is ["recycle"], "Recycle Bin: a picture is recycled");
            Permanent = () => true;
            used.Clear();
            Check(Delete(Make("b.png"), picture: true) && used is ["shred"], "Delete permanently: a picture is shredded");
            Check(Delete(Make("c.mp4")) && used is ["shred"] && !File.Exists(Path.Combine(dir, "c.mp4")), "Delete permanently: a video is deleted plainly");
            var sub = Directory.CreateDirectory(Path.Combine(dir, "sub")).FullName;
            Check(Delete(sub) && !Directory.Exists(sub) && used is ["shred"], "Delete permanently: a folder is deleted plainly");
            using (new FileStream(Make("busy.mp4"), FileMode.Open, FileAccess.Read, FileShare.None))
                Check(!Delete(Path.Combine(dir, "busy.mp4")) && File.Exists(Path.Combine(dir, "busy.mp4")), "a file in use is left");
            // a joined video's shots folder keeps only its plan
            var shots = Directory.CreateDirectory(Path.Combine(dir, "v-shots")).FullName;
            foreach (var name in new[] { "shots.json", "shot1.mp4", "shot1.json", "shot1-last.png", "shot2.mp4", "shot2.json" })
                File.WriteAllText(Path.Combine(shots, name), "x");
            KeepOnlyPlan(shots);
            Check(Directory.GetFileSystemEntries(shots).Select(Path.GetFileName).SequenceEqual(["shots.json"]), "a joined video's shots folder keeps only shots.json");
            // a deleted video takes its shots folder and its unshared frame; a frame another video or the saved setting uses stays
            var videos = VideoGen.VideosFolderOverride = Directory.CreateDirectory(Path.Combine(dir, "videos")).FullName;
            var frames = Directory.CreateDirectory(Path.Combine(videos, "frames")).FullName;
            string Video(string name, string frame)
            {
                File.WriteAllText(Path.Combine(videos, name + ".json"), System.Text.Json.JsonSerializer.Serialize(new { firstFrame = frame }));
                File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(videos, name + "-shots")).FullName, "shots.json"), "[]");
                return Make(Path.Combine("videos", name + ".mp4"));
            }
            string Frame(string name) => Make(Path.Combine("videos", "frames", name));
            var (own, shared, saved, outside) = (Frame("own.png"), Frame("shared.png"), Frame("saved.png"), Make("outside.png"));
            Video("keep", shared);
            Check(DeleteVideo(Video("a", own), []) && Directory.GetFileSystemEntries(videos, "a*").Length == 0 && !File.Exists(own),
                "a deleted video takes its sidecar, shots folder and unshared first frame");
            Check(DeleteVideo(Video("b", shared), []) && !File.Exists(Path.Combine(videos, "b.mp4")) && !Directory.Exists(Path.Combine(videos, "b-shots")) && File.Exists(shared),
                "a deleted video keeps a first frame another video uses");
            Check(DeleteVideo(Video("c", saved), [saved]) && File.Exists(saved), "a deleted video keeps the saved first frame");
            Check(DeleteVideo(Video("d", outside), []) && File.Exists(outside), "a deleted video keeps a first frame outside the gallery's frames");
            var queued = Frame("queued.png");
            Check(DeleteVideo(Video("e", queued), Kept(null, [new(new VideoJob("p", "", queued, 5, 24, -1, "16:9", 1.0), false, new())])) && File.Exists(queued),
                "a deleted video keeps a first frame a queued video uses");
            // a deleted chat takes the media only it shows (a picture with its sidecar, a video its reply's line names with its shots
            // folder); what another chat shows, in its pictures or named in its text, stays
            var store = new ConversationStore(Path.Combine(dir, "store"));
            store.Load();
            Directory.CreateDirectory(Path.Combine(dir, "images"));
            var (pic, sharedPic, linkedPic, picSide) = (Make(@"images\pic.png"), Make(@"images\shared.png"), Make(@"images\linked.png"), Make(@"images\pic.json"));
            var (chatVideo, sharedVideo) = (Video("chat", outside), Video("both", outside));
            string Line(string mp4) => VideoGen.ChatResult(new("a fox", "", null, 5, 24, -1, "16:9", 1.0), 0, 0, mp4);
            var (mine, other) = (store.Create(dir, "chat")!, store.Create(dir, "chat")!);
            mine.Messages.Add(new("assistant", $"x\n\n{Line(chatVideo)}\n\n{Line(sharedVideo)}", null, [pic, sharedPic, linkedPic, shared])); // shared: video "keep"'s first frame
            other.Messages.Add(new("assistant", $"y ![l]({linkedPic})\n\n{Line(sharedVideo)}", null, [sharedPic]));
            var media = ChatMedia(store, mine.Id, dir);
            store.Delete(mine.Id);
            DeleteChatMedia(media, []);
            Check(!File.Exists(pic) && !File.Exists(picSide) && File.Exists(sharedPic), "a deleted chat takes only its own pictures");
            Check(!File.Exists(chatVideo) && !Directory.Exists(Path.Combine(videos, "chat-shots")) && File.Exists(sharedVideo), "a deleted chat takes only its own videos");
            Check(File.Exists(linkedPic), "a deleted chat keeps a picture another chat's text shows");
            Check(File.Exists(shared), "a deleted chat keeps a picture that a gallery video uses as its first frame");
            // the startup sweep: an orphan shots folder goes, a kept one keeps only its plan, an unused frame goes, a used or saved one stays
            var sweep = Directory.CreateDirectory(Path.Combine(dir, "sweep", "frames")).Parent!.FullName;
            string In(string name) { var p = Path.Combine(sweep, name); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, "x"); return p; }
            var (usedFrame, savedFrame, unused) = (In(@"frames\used.png"), In(@"frames\saved.png"), In(@"frames\unused.png"));
            foreach (var f in new[] { usedFrame, savedFrame, unused })
                File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddHours(-1));
            In("kept.mp4");
            File.WriteAllText(Path.Combine(sweep, "kept.json"), System.Text.Json.JsonSerializer.Serialize(new { firstFrame = usedFrame }));
            foreach (var f in new[] { @"kept-shots\shots.json", @"kept-shots\shot1.mp4", @"orphan-shots\shots.json" })
                In(f);
            Sweep(sweep, [savedFrame]);
            Check(!Directory.Exists(Path.Combine(sweep, "orphan-shots")), "the sweep removes a shots folder whose video is gone");
            Check(Directory.GetFileSystemEntries(Path.Combine(sweep, "kept-shots")).Select(Path.GetFileName).SequenceEqual(["shots.json"]), "the sweep keeps only a video's plan");
            Check(!File.Exists(unused) && File.Exists(usedFrame) && File.Exists(savedFrame), "the sweep removes only unused first frames");
        }
        finally
        {
            (Permanent, Recycle, Shred, VideoGen.VideosFolderOverride) = (permanentWas, recycleWas, shredWas, videosWas);
            Directory.Delete(dir, true);
        }
    }
}
