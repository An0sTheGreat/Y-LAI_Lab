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
    // first frame when that is the gallery's own copy (in <VideosFolder>\frames) that neither keepFrame (the saved first-frame
    // setting) nor another video's sidecar still uses. False: something in use stayed.
    public static bool DeleteVideo(string mp4, string? keepFrame)
    {
        var sidecar = Path.ChangeExtension(mp4, ".json");
        var frame = FirstFrame(sidecar);
        var ok = Delete(mp4) & Delete(sidecar) & Delete(Path.Combine(Path.GetDirectoryName(mp4)!, Path.GetFileNameWithoutExtension(mp4) + "-shots"));
        if (frame is null || !File.Exists(frame) || !Same(Path.GetDirectoryName(frame), Path.Combine(VideoGen.VideosFolder, "frames")) || Same(frame, keepFrame) ||
            Directory.EnumerateFiles(VideoGen.VideosFolder, "*.json").Any(other => Same(FirstFrame(other), frame)))
            return ok;
        return Delete(frame, picture: true) && ok;
    }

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
            Check(DeleteVideo(Video("a", own), null) && Directory.GetFileSystemEntries(videos, "a*").Length == 0 && !File.Exists(own),
                "a deleted video takes its sidecar, shots folder and unshared first frame");
            Check(DeleteVideo(Video("b", shared), null) && !File.Exists(Path.Combine(videos, "b.mp4")) && !Directory.Exists(Path.Combine(videos, "b-shots")) && File.Exists(shared),
                "a deleted video keeps a first frame another video uses");
            Check(DeleteVideo(Video("c", saved), saved) && File.Exists(saved), "a deleted video keeps the saved first frame");
            Check(DeleteVideo(Video("d", outside), null) && File.Exists(outside), "a deleted video keeps a first frame outside the gallery's frames");
        }
        finally
        {
            (Permanent, Recycle, Shred, VideoGen.VideosFolderOverride) = (permanentWas, recycleWas, shredWas, videosWas);
            Directory.Delete(dir, true);
        }
    }
}
