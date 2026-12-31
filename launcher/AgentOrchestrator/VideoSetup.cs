using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace AgentOrchestrator;

internal sealed class VideoSetupException(string message) : Exception(message);

// Video generation setup: the portable ComfyUI package (download, check, extract), the model files, Sage Attention and the Hugging Face
// token. InstallAsync needs an HttpClient that follows redirects (GitHub releases redirect to a CDN); DownloadModelsAsync needs one that
// does not (HubDownloader reads the hub's redirect itself).
internal static class VideoSetup
{
    public const string PackageUrl = "https://github.com/Comfy-Org/ComfyUI/releases/download/v0.49.0/ComfyUI_windows_portable_nvidia.7z";
    public const long PackageSize = 2061674932;
    public const string PackageSha256 = "e9b0c0ca2cb171082f814489e106e377aaa20034aa3a9acb3ffd32667e95405d";

    // The size and sha256 are the pinned ones; the overload parameters let the self-test point at a tiny fake package.
    public static async Task<VideoEngine> InstallAsync(HttpClient http, IProgress<(long Done, long Total)> progress, CancellationToken ct,
        string? url = null, long size = PackageSize, string sha256 = PackageSha256, string? engineRoot = null)
    {
        engineRoot ??= VideoGen.EngineRoot;
        var part = engineRoot + ".7z.part";
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (have != size)
        {
            if (have > size)
                File.Delete(part);
            await DownloadAsync(http, url ?? PackageUrl, part, size, progress, ct).ConfigureAwait(false);
        }
        if (!VerifyPackage(part, size, sha256))
        {
            File.Delete(part);
            throw new VideoSetupException("The download didn't match the expected package (wrong size or checksum). Try again.");
        }
        Directory.CreateDirectory(engineRoot);
        var (code, tail) = await RunAsync(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "tar.exe"),
            ["-xf", part, "-C", engineRoot], null, ct).ConfigureAwait(false);
        if (code != 0)
            throw new VideoSetupException("Couldn't unpack ComfyUI: " + tail);
        File.Delete(part);
        return VideoGen.Installed(engineRoot) ?? throw new VideoSetupException("The package unpacked but holds no ComfyUI and Python.");
    }

    // Appends to the .part file, resuming from its length with a Range request when it has bytes.
    private static async Task DownloadAsync(HttpClient http, string url, string part, long size, IProgress<(long Done, long Total)> progress, CancellationToken ct)
    {
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (have > 0)
            request.Headers.Range = new RangeHeaderValue(have, null);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            return; // the part is already whole (or wrong: the check catches that)
        response.EnsureSuccessStatusCode();
        var resumed = response.StatusCode == HttpStatusCode.PartialContent;
        using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var file = new FileStream(part, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read);
        var done = resumed ? have : 0;
        var buffer = new byte[1 << 20];
        int n;
        while ((n = await body.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await file.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            done += n;
            progress.Report((done, size));
        }
    }

    public static bool VerifyPackage(string path, long size, string sha256)
    {
        if (!File.Exists(path) || new FileInfo(path).Length != size)
            return false;
        if (sha256.Length == 0)
            return true; // no published checksum: the size alone
        using var f = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(f)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }

    // The hub files of the models: "<ComfyUI folder>/<name>" (the repo's folders are ComfyUI's).
    internal static IReadOnlyList<HubDownloadFile> DownloadList(IEnumerable<VideoModelFile> models) =>
        models.Select(m => new HubDownloadFile(m.RepoDir + m.Folder + "/" + m.Name, m.Size)).ToList();

    // Each ComfyUI folder is one downloader call (folder: puts a call's files flat in one folder), the progress spanning all of them.
    // only: that one file (the setup window's row), else every missing one.
    public static async Task DownloadModelsAsync(HttpClient http, string modelsFolder, IProgress<HubProgress> progress, CancellationToken ct, string model = "", string encoder = "", bool shots = false,
        string? only = null)
    {
        var missing = VideoGen.MissingModels([modelsFolder], model, encoder, shots).Where(m => only is null || m.Name == only).ToList();
        var total = missing.Sum(m => m.Size);
        long before = 0;
        foreach (var group in missing.GroupBy(m => (m.Folder, m.Repo, m.Revision)))
        {
            var offset = before;
            var files = DownloadList(group);
            var target = Path.Combine(modelsFolder, group.Key.Folder);
            Directory.CreateDirectory(target);
            await new HubDownloader(http, modelsFolder, HubLayout.Flat, HubDownloader.EnvToken(), folder: target)
                .DownloadAsync(group.Key.Repo, group.Key.Revision, files, new Relay(p => progress.Report(p with { DoneBytes = p.DoneBytes + offset, TotalBytes = total })), ct)
                .ConfigureAwait(false);
            before += files.Sum(f => f.Size);
        }
    }

    private sealed class Relay(Action<HubProgress> report) : IProgress<HubProgress>
    {
        public void Report(HubProgress value) => report(value);
    }

    // Real-ESRGAN's portable Vulkan build with its anime video models (the Upscale to 1080p option), pinned.
    public const string UpscalerUrl = "https://github.com/xinntao/Real-ESRGAN/releases/download/v0.2.5.0/realesrgan-ncnn-vulkan-20220424-windows.zip";
    public const long UpscalerSize = 45474481;
    public const string UpscalerSha256 = ""; // ponytail: GitHub publishes no digest for this 2022 asset; size + pinned HTTPS URL only, pin the hash once it's been downloaded

    public static string? UpscalerExe(string? root = null) =>
        Directory.Exists(root ??= VideoGen.UpscalerRoot) ? Directory.EnumerateFiles(root, "realesrgan-ncnn-vulkan.exe", SearchOption.AllDirectories).FirstOrDefault() : null;

    // The zip (resumed and checked as ComfyUI's package is), unpacked into UpscalerRoot.
    public static async Task<string> InstallUpscalerAsync(HttpClient http, IProgress<(long Done, long Total)> progress, CancellationToken ct,
        string? url = null, long size = UpscalerSize, string sha256 = UpscalerSha256, string? root = null)
    {
        root ??= VideoGen.UpscalerRoot;
        var part = root + ".zip.part";
        Directory.CreateDirectory(Path.GetDirectoryName(part)!);
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (have > size)
            File.Delete(part);
        if (have != size)
            await DownloadAsync(http, url ?? UpscalerUrl, part, size, progress, ct).ConfigureAwait(false);
        if (!VerifyPackage(part, size, sha256))
        {
            File.Delete(part);
            throw new VideoSetupException("The upscaler download didn't match the expected file (wrong size or checksum). Try again.");
        }
        ZipFile.ExtractToDirectory(part, root, overwriteFiles: true);
        File.Delete(part);
        return UpscalerExe(root) ?? throw new VideoSetupException("The upscaler unpacked but holds no realesrgan-ncnn-vulkan.exe.");
    }

    // A step of the setup window: Kind "engine" (ComfyUI), "file" (a model file, Id its name), "upscaler" (Upscale to 1080p's) or "sage" (optional).
    internal sealed record SetupItem(string Kind, string Id, string Name, long Size, bool Optional = false);

    // What the setup window lists: only what is still needed. ComfyUI while none is installed, the missing model files, Sage Attention
    // while ComfyUI lacks it (unknown before ComfyUI is there: listed). Sage's size is its wheels' (about 0.3 GB).
    // upscaler: Upscale to 1080p is on and its upscaler isn't installed.
    internal static IReadOnlyList<SetupItem> Needed(bool engine, bool sage, IEnumerable<VideoModelFile> missing, bool upscaler = false) =>
        [.. engine ? [] : new[] { new SetupItem("engine", "engine", "ComfyUI (portable, NVIDIA)", PackageSize) },
         .. missing.Select(m => new SetupItem("file", m.Name, m.Name, m.Size)),
         .. upscaler ? new[] { new SetupItem("upscaler", "upscaler", "Real-ESRGAN upscaler (Upscale to 1080p)", UpscalerSize) } : [],
         .. sage ? [] : new[] { new SetupItem("sage", "sage", "Sage Attention (faster renders)", 300_000_000, Optional: true) }];

    public static bool HasSageAttention(VideoEngine e) =>
        RunAsync(e.Python, ["-c", "import sageattention"], null, CancellationToken.None).GetAwaiter().GetResult().Code == 0;

    public static async Task AddSageAttentionAsync(VideoEngine e, IProgress<string> log, CancellationToken ct)
    {
        var (code, tail) = await RunAsync(e.Python, ["-m", "pip", "install", "triton-windows>=3.6,<3.7", "sageattention==1.0.6"], log, ct).ConfigureAwait(false);
        if (code != 0 || !HasSageAttention(e))
            throw new VideoSetupException("Sage Attention didn't install: " + tail);
    }

    public static void SaveToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new ArgumentException("The token is empty.");
        ApiKeys.Save("HF_TOKEN", "Hugging Face", token.Trim());
    }

    // Runs a hidden child; returns its exit code and its last output lines (stdout and stderr), each line also going to log.
    private static async Task<(int Code, string Tail)> RunAsync(string exe, IEnumerable<string> args, IProgress<string>? log, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        var lines = new Queue<string>();
        void Line(string? s)
        {
            if (string.IsNullOrWhiteSpace(s))
                return;
            lock (lines)
            {
                lines.Enqueue(s);
                if (lines.Count > 8)
                    lines.Dequeue();
            }
            log?.Report(s);
        }
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, a) => Line(a.Data);
        p.ErrorDataReceived += (_, a) => Line(a.Data);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try { await p.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch (InvalidOperationException) { }
            throw;
        }
        p.WaitForExit(); // flush the output handlers
        lock (lines)
            return (p.ExitCode, string.Join(" | ", lines));
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond(request));
    }

    private sealed class Null<T> : IProgress<T>
    {
        public void Report(T value) { }
    }

    internal static void SelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException($"Video setup self-test: {what}");
        }
        var dir = Directory.CreateTempSubdirectory("ao-vsetup-").FullName;
        try
        {
            var file = Path.Combine(dir, "pkg.bin");
            File.WriteAllBytes(file, [1, 2, 3, 4]);
            var sha = Convert.ToHexString(SHA256.HashData([1, 2, 3, 4]));
            Check(VerifyPackage(file, 4, sha) && VerifyPackage(file, 4, sha.ToLowerInvariant()), "VerifyPackage matches");
            Check(!VerifyPackage(file, 5, sha) && !VerifyPackage(file, 4, new string('0', 64)) && !VerifyPackage(Path.Combine(dir, "none"), 4, sha), "VerifyPackage size or hash differs");
            var some = VideoGen.Models.Take(2).ToList();
            Check(Needed(false, false, some).Select(i => i.Kind).SequenceEqual(["engine", "file", "file", "sage"]) && Needed(false, false, some)[^1].Optional
                && Needed(true, true, some).Select(i => i.Id).SequenceEqual(some.Select(m => m.Name)) && Needed(true, true, []).Count == 0
                && Needed(true, true, [], upscaler: true).Single().Kind == "upscaler",
                "setup window: ComfyUI, the files, then optional Sage; what is installed isn't listed");
            File.WriteAllBytes(file, [1, 2, 3, 5]);
            Check(!VerifyPackage(file, 4, sha), "VerifyPackage one byte changed");

            // the real pinned size against 3 bytes: refused, no .part left
            var root = Path.Combine(dir, "engine");
            using var tiny = new HttpClient(new FakeHandler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }));
            try
            {
                Task.Run(() => InstallAsync(tiny, new Null<(long, long)>(), CancellationToken.None, engineRoot: root)).GetAwaiter().GetResult(); // Task.Run: no UI-thread deadlock
                Check(false, "a wrong download must throw");
            }
            catch (VideoSetupException e) { Check(e.Message.Contains("didn't match"), "mismatch message"); }
            Check(!File.Exists(root + ".7z.part"), "mismatch leaves no .part");

            // a fake package (a zip: tar.exe reads it like the 7z) goes through download, check, extract and detection
            var zip = Path.Combine(dir, "fake.zip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                z.CreateEntry("ComfyUI_windows_portable/ComfyUI/main.py").Open().Dispose();
                z.CreateEntry("ComfyUI_windows_portable/python_embeded/python.exe").Open().Dispose();
            }
            var bytes = File.ReadAllBytes(zip);
            using var fake = new HttpClient(new FakeHandler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }));
            var engine = Task.Run(() => InstallAsync(fake, new Null<(long, long)>(), CancellationToken.None, "https://pkg.test/x.7z", bytes.Length,
                Convert.ToHexString(SHA256.HashData(bytes)), Path.Combine(dir, "ok"))).GetAwaiter().GetResult();
            Check(engine.Source == "installed" && File.Exists(engine.MainPy) && File.Exists(engine.Python) && !File.Exists(Path.Combine(dir, "ok") + ".7z.part"), "install extracts and detects");

            var blank = false;
            try { SaveToken("  "); }
            catch (ArgumentException) { blank = true; }
            Check(blank, "SaveToken refuses a blank token");

            var names = DownloadList(VideoGen.Models.Where(m => m.Name.Contains("audio-vae"))).Select(f => f.Name);
            Check(names.SequenceEqual(["vae/ltx-2.5-audio-vae-bf16.safetensors"]), "download names carry the folder");
            Check(DownloadList(VideoGen.Models).Count == 4 && DownloadList(VideoGen.Models).All(f => f.Name.Contains('/')), "download list");
            Check(DownloadList(VideoGen.UncensoredModels.Take(1)).Single().Name == "split/diffusion_models/ltx25_uncensored_v1.1-fp8_scaled.safetensors", "download list: the uncensored repo's folder");
        }
        finally { Directory.Delete(dir, true); }
    }
}
