using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AgentOrchestrator;

// Video generation (LTX 2.5 through a headless ComfyUI): the pure logic. The workflow is prompts\ltx-2.5-video.json (the owner's
// image-to-video export with the prompt-enhance branch stripped); FillWorkflow puts a job into it. The ComfyUI client, setup and
// queue build on this (ComfyRunner.cs, VideoSetup.cs, MainWindow.VideoQueue.cs).

// The Video Generation tab's last-used settings (AppSettings.VideoGen). Seed -1 = random each time. StartupArgs: extra ComfyUI
// flags, used once StartupArgsSet (the box was filled, even with ""). EngineFolder: a ComfyUI the owner picked; ModelsFolder:
// where the models live ("" = the engine's own). ChatsCanMakeVideos: the chat model may call generate_video.
public sealed class VideoGenSettings
{
    public string Prompt { get; set; } = "";
    public string Negative { get; set; } = "";
    public string FirstFrame { get; set; } = "";
    public int Seconds { get; set; } = 10;
    public int Fps { get; set; } = 24;
    public string Aspect { get; set; } = "16:9";
    public long Seed { get; set; } = -1;
    public string StartupArgs { get; set; } = "";
    public bool StartupArgsSet { get; set; }
    public string EngineFolder { get; set; } = "";
    public string ModelsFolder { get; set; } = "";
    public bool ChatsCanMakeVideos { get; set; } = true;
    public double Megapixels { get; set; } = 1.0; // Quality: the video's size (node 413:409), 0.25-2.0
    public string RenderOn { get; set; } = "auto"; // a connected PC: "auto" (this PC when ready, else the primary PC), "this" or "primary"
    public string Model { get; set; } = ""; // "" = LTX 2.5, VideoGen.Uncensored = the community uncensored merge (this PC's renders use it)
    // Mode: "fast" or "quality", the toggle that last set the two below (this PC's renders use them). FrameStrength: how firmly the first
    // pass keeps the first frame (node 398:357), 0.5-1.0. Compression: the first frame's compression before it (node 398:350), 0-100 %.
    public string Mode { get; set; } = "fast";
    public double FrameStrength { get; set; } = VideoGen.FastStrength;
    public int Compression { get; set; } = VideoGen.FastCompression;
    // Split long videos into shots (MainWindow.VideoShots.cs): off, every video renders as one shot of at most VideoGen.MaxSeconds.
    public bool SplitShots { get; set; }
    // Anime timing on 2s: every other frame of the final video held for two (12 drawings a second at 24 fps), the sound unchanged.
    public bool OnTwos { get; set; }
    // The text encoder's file name (VideoGen.TextEncoders), "" = the model's recommended one; picking a model sets it back to "".
    public string TextEncoder { get; set; } = "";
}

internal sealed record VideoJob(string Prompt, string Negative, string? FirstFrame, int Seconds, int Fps, long Seed, string Aspect, double Megapixels, string Model = "",
    double FrameStrength = VideoGen.FastStrength, int Compression = VideoGen.FastCompression, IReadOnlyList<VideoShot>? Shots = null,
    string Encoder = ""); // Encoder: a text encoder's file name, "" = the model's recommended one
// One shot of a split video (MainWindow.VideoShots.cs): its length and its own prompt.
internal sealed record VideoShot(int Seconds, string Prompt);
// RepoDir: the folder in the repo that holds <Folder>/<Name> ("" = the repo's top).
internal sealed record VideoModelFile(string Name, string Folder, long Size, string Repo = VideoGen.ModelRepo, string Revision = VideoGen.ModelRevision, string RepoDir = "");
// Source: "desktop" (the owner's Comfy Desktop install), "folder" (a ComfyUI folder the owner picked) or "installed" (the portable package this app installed).
internal sealed record VideoEngine(string Python, string MainPy, string? ModelPathsYaml, string Source);

internal static class VideoGen
{
    public const string ModelRepo = "Lightricks/LTX-2.5";
    public const string ModelRevision = "69ecadd4932572caf956135d41cbcdbd697aa442";
    // Name, ComfyUI model folder (= the folder in the repo) and exact size: a file of another size counts as missing.
    public static readonly IReadOnlyList<VideoModelFile> Models =
    [
        new("ltx-2.5-22b-distilled-transformer-nvfp4.safetensors", "diffusion_models", 18721548408),
        new("gemma4-12b-with-proj-ltx-2.5-comfy-int8-convrot.safetensors", "text_encoders", 15372969374),
        new("ltx-2.5-video-vae-bf16.safetensors", "vae", 1472223346),
        new("ltx-2.5-audio-vae-bf16.safetensors", "vae", 364866540),
        new("ltx-2.5-latent-spatial-upscaler-x2-bf16-1.0.safetensors", "latent_upscale_models", 995778752),
    ];
    // The uncensored merge (community, NSFW LoRA and an 8-step distill baked in): its own model and text encoder (Models' first two), the VAEs
    // shared; it renders in one stage (FillWorkflow), so it needs no latent upscaler.
    public const string Uncensored = "uncensored";
    public static readonly IReadOnlyList<VideoModelFile> UncensoredModels =
    [
        new("ltx25_uncensored_v1.1-fp8_scaled.safetensors", "diffusion_models", 21473651432, "ChrisColeTech/LTX-2.5-uncensored-v1.1-FP8", "592aaa11f13a7e480169455aa885f58c42d89766", "split/"),
        new("gemma4_12b_ltx25_uncensored-int8.safetensors", "text_encoders", 13157517698, "ChrisColeTech/LTX-2.5-uncensored-v1.1-FP8", "592aaa11f13a7e480169455aa885f58c42d89766", "split/"),
        .. Models.Skip(2).Take(2),
    ];
    public static readonly string[] ModelNames = ["LTX 2.5", "LTX 2.5 Uncensored (community merge, NSFW)"]; // the pickers' items: index 1 = Uncensored
    // The text encoders either model can use (the tab's Text encoder picker), each model's own first.
    public static readonly IReadOnlyList<VideoModelFile> TextEncoders = [Models[1], UncensoredModels[1]];
    public static readonly string[] TextEncoderNames = ["Gemma 4 12B (LTX 2.5)", "Gemma 4 12B uncensored (community merge)"];
    public static VideoModelFile RecommendedEncoder(string model) => (model == Uncensored ? UncensoredModels : Models)[1];
    public static string[] EncoderLabels(string model) =>
        [.. TextEncoders.Select((e, k) => TextEncoderNames[k] + (e == RecommendedEncoder(model) ? " (recommended)" : ""))];

    // A model's files, with the chosen text encoder ("" or an unknown name: the model's own) in its encoder's place.
    public static IReadOnlyList<VideoModelFile> ModelsFor(string model, string encoder = "")
    {
        var files = model == Uncensored ? UncensoredModels : Models;
        return TextEncoders.FirstOrDefault(e => e.Name == encoder) is { } chosen && chosen != files[1] ? [files[0], chosen, .. files.Skip(2)] : files;
    }
    public const int MinSeconds = 1;
    public const int MaxSeconds = 20;
    public const double MinMegapixels = 0.25, MaxMegapixels = 2.0;
    // The Mode toggle's defaults: Fast is the owner's exported workflow as it was; Quality holds the first frame fully and compresses it less.
    public const double FastStrength = 0.7, QualityStrength = 1.0, MinStrength = 0.5, MaxStrength = 1.0;
    public const int FastCompression = 18, QualityCompression = 8;
    // Shots (SplitShots on): a video up to MaxSplitSeconds as shots of ShotMin..ShotMax s; one under SplitNeverUnder s is never split.
    public const int MaxSplitSeconds = 30, ShotMin = 3, ShotMax = 6, SplitNeverUnder = 6;
    // GPU memory a video needs = VramFixedGb + VramPerMpFrameGb * megapixels * frames. ComfyUI streams the weights, so the card always
    // looks full; what runs out is room for the frames. Measured on a 16 GB card (15.92 GiB) at 24 fps: megapixels x frames of 626
    // (2.0 MP, 13 s) rendered and 722 (2.0 MP 15 s, 1.5 MP 20 s) ran out, so the estimate reaches the total at about 660.
    public const double VramFixedGb = 9.0, VramPerMpFrameGb = 0.0105;
    public static readonly TimeSpan ShutdownDelay = TimeSpan.FromSeconds(3);
    public static readonly string[] Aspects = ["16:9", "9:16", "1:1"];
    internal static string? VideosFolderOverride; // --video-smoke: a temp folder of its own
    public static string VideosFolder => VideosFolderOverride ?? Path.Combine(AppSettings.DataRoot, "videos");
    public static string EngineRoot => Path.Combine(AppSettings.DataRoot, "video-engine");

    public static JsonObject LoadTemplate() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(LauncherLogic.FindWorkflowRoot() ?? throw new InvalidOperationException("Workflow root discovery failed."), "prompts", "ltx-2.5-video.json")))!.AsObject();

    // A copy of the template for one job. uploadedImage: the first frame's name in ComfyUI's input folder (image to video); null:
    // text to video, where the LoadImage node becomes a blank picture of the aspect's size (the workflow scales it to one megapixel).
    // lastFrame: also save the video's last frame as a picture (a shot the next one starts from).
    public static JsonObject FillWorkflow(JsonObject template, VideoJob job, string? uploadedImage, string prefix, bool lastFrame = false)
    {
        var w = (JsonObject)template.DeepClone();
        var (width, height) = AspectSize(job.Aspect);
        var seed = job.Seed >= 0 ? job.Seed : Random.Shared.NextInt64(1L << 48);
        w["398:376"]!["inputs"]!["value"] = job.Prompt;
        w["398:373"]!["inputs"]!["text"] = job.Negative;
        w["398:362"]!["inputs"]!["value"] = Math.Clamp(job.Seconds, MinSeconds, MaxSeconds);
        w["398:361"]!["inputs"]!["value"] = job.Fps;
        w["398:339"]!["inputs"]!["noise_seed"] = seed;
        w["398:338"]!["inputs"]!["noise_seed"] = seed;
        w["75"]!["inputs"]!["filename_prefix"] = prefix;
        w["398:363"]!["inputs"]!["value"] = uploadedImage is null;
        w["413:409"]!["inputs"]!["megapixels"] = ClampMegapixels(job.Megapixels);
        w["398:357"]!["inputs"]!["strength"] = ClampStrength(job.FrameStrength);
        w["398:350"]!["inputs"]!["img_compression"] = Math.Clamp(job.Compression, 0, 100);
        var files = ModelsFor(job.Model, job.Encoder);
        w["398:384"]!["inputs"]!["unet_name"] = files[0].Name;
        w["398:387"]!["inputs"]!["clip_name"] = files[1].Name;
        if (job.Model == Uncensored) // the merge's own schedule (its model card's example): one full-size stage, euler on the simple scheduler, 8 steps
        {
            w["398:352"]!["inputs"]!["sampler_name"] = "euler";
            w["398:397"] = new JsonObject { ["inputs"] = new JsonObject { ["scheduler"] = "simple", ["steps"] = 8, ["denoise"] = 1.0, ["model"] = new JsonArray("398:384", 0) }, ["class_type"] = "BasicScheduler" };
            w["398:353"]!["inputs"]!["expression"] = "a"; // the first pass at full size, not half
            w["398:355"]!["inputs"]!["expression"] = "a";
            w["398:369"]!["inputs"]!["av_latent"] = new JsonArray("398:344", 0); // decode the first stage: no x2 upscale and refine
            foreach (var stage2 in new[] { "398:338", "398:340", "398:341", "398:348", "398:349", "398:368", "398:371", "398:391", "398:396" })
                w.Remove(stage2);
        }
        if (lastFrame) // ImageFromBatch clamps the index to the last frame the decode made
        {
            w["yl:last"] = new JsonObject { ["inputs"] = new JsonObject { ["image"] = new JsonArray("398:374", 0), ["batch_index"] = Math.Clamp(job.Seconds, MinSeconds, MaxSeconds) * job.Fps, ["length"] = 1 }, ["class_type"] = "ImageFromBatch" };
            w["yl:lastsave"] = new JsonObject { ["inputs"] = new JsonObject { ["images"] = new JsonArray("yl:last", 0), ["filename_prefix"] = prefix + "-last" }, ["class_type"] = "SaveImage" };
        }
        if (uploadedImage is null)
            w["395"] = new JsonObject { ["inputs"] = new JsonObject { ["width"] = width, ["height"] = height, ["batch_size"] = 1, ["color"] = 0 }, ["class_type"] = "EmptyImage" };
        else
            w["395"]!["inputs"]!["image"] = uploadedImage;
        return w;
    }

    // A job as one shot: its shots dropped, its length at most MaxSeconds (the GPU's limit for one render).
    public static int MaxSecondsFor(bool split) => split ? MaxSplitSeconds : MaxSeconds;

    public static VideoJob Unsplit(VideoJob job) => job.Shots is { Count: > 1 } ? job with { Shots = null, Seconds = Math.Min(job.Seconds, MaxSeconds) } : job with { Shots = null };

    public static double ClampStrength(double s) => Math.Round(Math.Clamp(double.IsFinite(s) ? s : FastStrength, MinStrength, MaxStrength), 2);

    public static double ClampMegapixels(double mp) => Math.Round(Math.Clamp(double.IsFinite(mp) ? mp : 1.0, MinMegapixels, MaxMegapixels), 2);

    // The size node 413:409 (ComfyUI's ImageScaleToTotalPixels) makes of a w x h picture: scaled to mp * 2^20 pixels, each side rounded to 64.
    public static (int W, int H) ScaledSize(int w, int h, double mp)
    {
        var scale = Math.Sqrt(ClampMegapixels(mp) * 1024 * 1024 / ((double)w * h));
        return (Math.Max(1, (int)Math.Round(w * scale / 64)) * 64, Math.Max(1, (int)Math.Round(h * scale / 64)) * 64);
    }

    public static double EstimateVramGb(double megapixels, int seconds, int fps) =>
        VramFixedGb + VramPerMpFrameGb * ClampMegapixels(megapixels) * (Math.Clamp(seconds, MinSeconds, MaxSeconds) * Math.Clamp(fps, 1, 60) + 1);

    // The estimate against the card's total: green up to 85%, amber to 100%, red over; "" with no total known.
    public static string VramBand(double estimateGb, double totalGb) =>
        totalGb <= 0 ? "" : estimateGb > totalGb ? "red" : estimateGb > totalGb * 0.85 ? "amber" : "green";

    public static (int W, int H) AspectSize(string aspect) => aspect switch { "9:16" => (1080, 1920), "1:1" => (1080, 1080), _ => (1920, 1080) };

    // The model files no root has at their exact size.
    public static IReadOnlyList<VideoModelFile> MissingModels(IEnumerable<string> modelRoots, string model = "", string encoder = "")
    {
        var roots = modelRoots.ToList();
        return ModelsFor(model, encoder).Where(m => !roots.Any(r => Real(new FileInfo(Path.Combine(r, m.Folder, m.Name))) is { Exists: true } f && f.Length == m.Size)).ToList();
    }

    // A link (a model moved to another drive) reports its own size, 0: look at what it points to.
    private static FileInfo Real(FileInfo f) => f.LinkTarget is null ? f : f.ResolveLinkTarget(true) as FileInfo ?? f;

    // Where to look for the model files: the picked models folder, then the engine's own (a Desktop install's YAML base paths, or <ComfyUI>\models).
    public static IReadOnlyList<string> ModelRoots(VideoEngine e, string modelsFolder)
    {
        var roots = new List<string>();
        if (modelsFolder.Length > 0)
            roots.Add(modelsFolder);
        if (e.ModelPathsYaml is { } yaml && File.Exists(yaml))
            roots.AddRange(Regex.Matches(File.ReadAllText(yaml), @"^\s*base_path:\s*'?([^'\r\n]+?)'?\s*$", RegexOptions.Multiline).Select(m => m.Groups[1].Value));
        else if (Path.GetDirectoryName(e.MainPy) is { } dir)
            roots.Add(Path.Combine(dir, "models"));
        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // Comfy Desktop: <appData>\Comfy Desktop\installations.json lists its installs; the local one ("standalone") has installPath (main.py
    // is <installPath>\ComfyUI\main.py), adoptedPythonPath and launchArgs; instance-model-paths\<id>.yaml is the models it uses.
    // Only the layout of an adopted install is confirmed; a fresh Desktop install's Python is looked for in its .venv.
    public static VideoEngine? FindDesktop(string appData)
    {
        var desktop = DesktopInstall(appData);
        if (desktop is null)
            return null;
        var install = desktop["installPath"]?.GetValue<string>() ?? "";
        var main = Path.Combine(install, "ComfyUI", "main.py");
        var python = new[] { desktop["adoptedPythonPath"]?.GetValue<string>(), Path.Combine(install, ".venv", "Scripts", "python.exe") }
            .FirstOrDefault(p => p is { Length: > 0 } && File.Exists(p));
        if (python is null || !File.Exists(main))
            return null;
        var yaml = Path.Combine(appData, "Comfy Desktop", "instance-model-paths", (desktop["id"]?.GetValue<string>() ?? "") + ".yaml");
        return new(python, main, File.Exists(yaml) ? yaml : null, "desktop");
    }

    // A ComfyUI folder the owner picked: the portable package's folder (ComfyUI\main.py, python_embeded beside it) or the ComfyUI folder itself
    // (main.py there, python_embeded or .venv in it or beside it). null without a main.py and a Python.
    public static VideoEngine? FromFolder(string folder) => Locate(folder, "folder");

    public static VideoEngine? Installed(string engineRoot) => Locate(Path.Combine(engineRoot, "ComfyUI_windows_portable"), "installed");

    private static VideoEngine? Locate(string folder, string source)
    {
        var main = new[] { Path.Combine(folder, "main.py"), Path.Combine(folder, "ComfyUI", "main.py") }.FirstOrDefault(File.Exists);
        if (main is null)
            return null;
        var python = new[] { folder, Path.GetDirectoryName(Path.GetDirectoryName(main)) ?? folder }
            .SelectMany(r => new[] { Path.Combine(r, "python_embeded", "python.exe"), Path.Combine(r, ".venv", "Scripts", "python.exe") })
            .FirstOrDefault(File.Exists);
        return python is null ? null : new(python, main, null, source);
    }

    // ComfyUI's extra_model_paths.yaml pointing the five model folders at <modelsFolder>.
    public static string ModelPathsYaml(string modelsFolder) =>
        "yl_video:\n  base_path: " + modelsFolder + "\n" + string.Concat(Models.Select(m => m.Folder).Distinct().Select(f => $"  {f}: {f}\n"));

    // main.py, the owner's flags, then the app's own (later flags win in argparse, so the app's port and folders can't be overridden).
    public static List<string> ServerArgs(VideoEngine e, string userArgs, int port, string inputDir, string outputDir, string modelPathsYaml)
    {
        var args = new List<string> { e.MainPy };
        args.AddRange(SplitArgs(userArgs));
        args.AddRange(["--listen", "127.0.0.1", "--port", port.ToString(), "--disable-auto-launch",
            "--input-directory", inputDir, "--output-directory", outputDir, "--extra-model-paths-config", modelPathsYaml]);
        return args;
    }

    // Splits like a command line: spaces separate, double quotes keep a value together (and are dropped).
    private static List<string> SplitArgs(string text)
    {
        var parts = new List<string>();
        var word = new StringBuilder();
        var quoted = false;
        var any = false;
        foreach (var c in text)
        {
            if (c == '"') { quoted = !quoted; any = true; }
            else if (char.IsWhiteSpace(c) && !quoted)
            {
                if (any) parts.Add(word.ToString());
                word.Clear();
                any = false;
            }
            else { word.Append(c); any = true; }
        }
        if (any) parts.Add(word.ToString());
        return parts;
    }

    // The port Comfy Desktop serves on: its running process's port, else the --port in its launch arguments, else 8000.
    public static int DesktopPort(string appData)
    {
        var desktop = DesktopInstall(appData);
        var running = Path.Combine(appData, "Comfy Desktop", "comfy-procs", (desktop?["id"]?.GetValue<string>() ?? "") + ".json");
        try
        {
            if (File.Exists(running) && JsonNode.Parse(File.ReadAllText(running))?["port"]?.GetValue<int>() is > 0 and var live)
                return live;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidOperationException or FormatException) { }
        return Regex.Match(desktop?["launchArgs"]?.GetValue<string>() ?? "", @"--port\s+(\d+)") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 8000;
    }

    // Comfy Desktop's input and output folders (installations.json's inputDir and outputDir; null: not listed).
    public static (string? Input, string? Output) DesktopFolders(string appData) =>
        DesktopInstall(appData) is { } d ? ((string?)d["inputDir"], (string?)d["outputDir"]) : (null, null);

    private static JsonObject? DesktopInstall(string appData)
    {
        try
        {
            var file = Path.Combine(appData, "Comfy Desktop", "installations.json");
            return File.Exists(file) && JsonNode.Parse(File.ReadAllText(file)) is JsonArray all
                ? all.OfType<JsonObject>().FirstOrDefault(i => i["sourceId"]?.GetValue<string>() == "standalone" && i["installPath"] is not null) : null;
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    private static string OneLine(string t) => string.Join(' ', t.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Trim();

    // The chat model's one line about the video it made (file: where it was saved).
    public static string ChatResult(VideoJob job, int w, int h, string file) =>
        $"Video generated and shown to the user. Size: {w}x{h}. Length: {job.Seconds} s at {job.Fps} fps." + (job.Seed >= 0 ? $" Seed: {job.Seed}." : "") +
        (job.Shots is { Count: > 1 } shots ? $" Made from {shots.Count} shots." : "") +
        $" Saved: {file}. Prompt: {OneLine(job.Prompt)}" + (job.Negative.Trim().Length > 0 ? $" Negative: {OneLine(job.Negative)}" : "");

    // The video file of a ChatResult line (its "Saved:" field); null for any other text.
    public static string? ResultVideo(string text) =>
        Regex.Match(text, @"\AVideo generated and shown to the user\. .*? Saved: ([^\r\n]+?)\. Prompt: ") is { Success: true } m ? m.Groups[1].Value : null;

    internal static void SelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException($"Video generation self-test: {what}");
        }
        var t = LoadTemplate();
        Check(!t.ToJsonString().Contains("gemma4_e2b") && t["398:364"]!["inputs"]!["text"]!.ToJsonString() == """["398:376",0]""", "template: enhance branch gone");
        Check((string)t["398:376"]!["inputs"]!["value"]! == "" && (string)t["395"]!["inputs"]!["image"]! == "first-frame.png", "template: cleaned");
        var w = FillWorkflow(t, new("a fox runs", "blur", @"C:\x\f.png", 7, 30, 123, "16:9", 1.0), "up.png", "y-lai/v1");
        Check((string)w["398:376"]!["inputs"]!["value"]! == "a fox runs" && (string)w["398:373"]!["inputs"]!["text"]! == "blur" && (string)w["395"]!["inputs"]!["image"]! == "up.png", "fill: prompt, negative, image");
        Check((int)w["398:362"]!["inputs"]!["value"]! == 7 && (int)w["398:361"]!["inputs"]!["value"]! == 30 && (long)w["398:339"]!["inputs"]!["noise_seed"]! == 123 && (long)w["398:338"]!["inputs"]!["noise_seed"]! == 123, "fill: seconds, fps, seed");
        Check((string)w["75"]!["inputs"]!["filename_prefix"]! == "y-lai/v1" && (bool)w["398:363"]!["inputs"]!["value"]! == false, "fill: prefix, image to video");
        var tv = FillWorkflow(t, new("sky", "", null, 5, 24, 1, "9:16", 1.0), null, "p");
        Check((bool)tv["398:363"]!["inputs"]!["value"]! && (string)tv["395"]!["class_type"]! == "EmptyImage" && (int)tv["395"]!["inputs"]!["width"]! == 1080 && (int)tv["395"]!["inputs"]!["height"]! == 1920, "fill: text to video");
        Check(FillWorkflow(t, new("p", "", null, 99, 24, 1, "16:9", 1.0), null, "p")["398:362"]!["inputs"]!["value"]!.GetValue<int>() == MaxSeconds, "fill: seconds capped");
        Check((long)FillWorkflow(t, new("p", "", null, 5, 24, -1, "16:9", 1.0), null, "p")["398:339"]!["inputs"]!["noise_seed"]! >= 0, "fill: random seed");
        Check(!t.ToJsonString().Contains("a fox runs"), "fill: template untouched");
        double Mp(double mp) => FillWorkflow(t, new("p", "", null, 5, 24, 1, "16:9", mp), null, "p")["413:409"]!["inputs"]!["megapixels"]!.GetValue<double>();
        Check(FillWorkflow(t, new("p", "", null, 5, 24, 1, "16:9", 1.0), null, "p")["413:409"]!["inputs"]!["megapixels"]!.GetValue<double>() == 1.0 && Mp(1.5) == 1.5 && Mp(3) == 2.0 && Mp(0.1) == 0.25, "fill: megapixels, clamped");
        Check(System.Text.Json.JsonSerializer.Deserialize<VideoGenSettings>("""{"Seconds":5}""")!.Megapixels == 1.0, "settings: an old file's Quality is 1.0 MP");
        Check((double)t["398:357"]!["inputs"]!["strength"]! == FastStrength && (int)t["398:350"]!["inputs"]!["img_compression"]! == FastCompression, "template: Fast is the export's own values");
        var hq = FillWorkflow(t, new("p", "", null, 5, 24, 1, "16:9", 1.0, "", 1.0, 8), "up.png", "p");
        Check((double)hq["398:357"]!["inputs"]!["strength"]! == 1.0 && (int)hq["398:350"]!["inputs"]!["img_compression"]! == 8 && (double)hq["398:349"]!["inputs"]!["strength"]! == 1.0, "fill: frame strength, compression");
        var odd = FillWorkflow(t, new("p", "", null, 5, 24, 1, "16:9", 1.0, "", 0.1, 150), "up.png", "p");
        Check((double)odd["398:357"]!["inputs"]!["strength"]! == MinStrength && (int)odd["398:350"]!["inputs"]!["img_compression"]! == 100, "fill: strength and compression clamped");
        var last = FillWorkflow(t, new("p", "", null, 5, 24, 1, "16:9", 1.0), "up.png", "p", lastFrame: true);
        Check(last["yl:last"]!["class_type"]!.GetValue<string>() == "ImageFromBatch" && last["yl:last"]!["inputs"]!["image"]!.ToJsonString() == """["398:374",0]""" &&
            (int)last["yl:last"]!["inputs"]!["batch_index"]! == 120 && (int)last["yl:last"]!["inputs"]!["length"]! == 1, "fill: the last frame picked from the decoded video");
        Check(last["yl:lastsave"]!["class_type"]!.GetValue<string>() == "SaveImage" && last["yl:lastsave"]!["inputs"]!["images"]!.ToJsonString() == """["yl:last",0]""" &&
            (string)last["yl:lastsave"]!["inputs"]!["filename_prefix"]! == "p-last", "fill: the last frame saved");
        Check(!hq.ContainsKey("yl:last") && !hq.ContainsKey("yl:lastsave"), "fill: no last frame unless asked");
        var split = new VideoJob("p", "", null, 25, 24, 1, "16:9", 1.0, Shots: [new(6, "a"), new(6, "b"), new(6, "c"), new(7, "d")]);
        Check(Unsplit(split) is { Shots: null, Seconds: MaxSeconds, Prompt: "p" } && Unsplit(split with { Seconds = 12 }).Seconds == 12, "unsplit: one shot of the original prompt, at most MaxSeconds");
        Check(ChatResult(split, 0, 0, "x.mp4").Contains(" Made from 4 shots.") && !ChatResult(split with { Shots = null }, 0, 0, "x.mp4").Contains("shots") &&
            ResultVideo(ChatResult(split, 0, 0, @"C:\v\x.mp4")) == @"C:\v\x.mp4", "chat result: the shot count");
        var old = System.Text.Json.JsonSerializer.Deserialize<VideoGenSettings>("""{"Seconds":5}""")!;
        Check(old.Mode == "fast" && old.FrameStrength == FastStrength && old.Compression == FastCompression, "settings: an old file renders as before (Fast)");
        Check(ScaledSize(1920, 1080, 1.0) == (1344, 768) && ScaledSize(1080, 1920, 1.0) == (768, 1344), "scaled size: 1 MP of 16:9 is 1344x768");
        Check(EstimateVramGb(2.0, 10, 24) > EstimateVramGb(1.0, 10, 24) && EstimateVramGb(1.0, 20, 24) > EstimateVramGb(1.0, 10, 24), "vram estimate grows with quality and duration");
        // Measured on a 16 GB RTX 5080 (15.92 GiB), 24 fps: 2.0 MP 10/12/13 s rendered; 2.0 MP 15 s and 1.5 MP 20 s ran out of memory.
        string Band(double mp, int s) => VramBand(EstimateVramGb(mp, s, 24), 15.92);
        Check(Band(1.0, 10) == "green" && Band(2.0, 10) != "red" && Band(2.0, 13) != "red" && Band(2.0, 15) == "red" && Band(1.5, 20) == "red", "vram estimate: the measured edge");
        Check(VramBand(10, 16) == "green" && VramBand(14.5, 16) == "amber" && VramBand(17, 16) == "red" && VramBand(10, 0) == "", "vram bands");
        Check(AspectSize("16:9") == (1920, 1080) && AspectSize("1:1") == (1080, 1080) && AspectSize("bad") == (1920, 1080), "aspects");
        Check(Models.Count == 5 && Models.Sum(m => m.Size) == 36927386420, "model list");
        var un = FillWorkflow(t, new("p", "", null, 5, 24, 1, "16:9", 1.0, Uncensored), null, "p");
        Check((string)un["398:384"]!["inputs"]!["unet_name"]! == UncensoredModels[0].Name && (string)un["398:387"]!["inputs"]!["clip_name"]! == UncensoredModels[1].Name &&
            (string)w["398:384"]!["inputs"]!["unet_name"]! == Models[0].Name && (string)w["398:387"]!["inputs"]!["clip_name"]! == Models[1].Name, "fill: the uncensored model and text encoder");
        // the merge needs no latent upscaler: it renders in one stage (its own example workflow)
        Check(UncensoredModels.Count == 4 && UncensoredModels.Skip(2).SequenceEqual(Models.Skip(2).Take(2)) && ModelsFor("") == Models && MissingModels([], Uncensored).SequenceEqual(UncensoredModels), "uncensored model list");
        // each model's own schedule: the official distill in two stages (euler_ancestral, its sigmas, the x2 upscale and refine); the merge in one
        // full-size stage, euler on the simple scheduler at 8 steps, as its model card's example
        static bool Linked(JsonObject g) => g.All(n => n.Value!["inputs"]!.AsObject().All(i => i.Value is not JsonArray { Count: 2 } l || l[0] is not JsonValue v || v.TryGetValue<string>(out var id) is false || g.ContainsKey(id)));
        Check((string)w["398:352"]!["inputs"]!["sampler_name"]! == "euler_ancestral" && w["398:397"]!["class_type"]!.GetValue<string>() == "ManualSigmas" && w.ContainsKey("398:368") &&
            w["398:369"]!["inputs"]!["av_latent"]!.ToJsonString() == """["398:368",0]""" && (string)w["398:353"]!["inputs"]!["expression"]! == "a/2" && Linked(w), "fill: the official schedule, two stages");
        Check((string)un["398:352"]!["inputs"]!["sampler_name"]! == "euler" && un["398:397"]!["class_type"]!.GetValue<string>() == "BasicScheduler" &&
            (string)un["398:397"]!["inputs"]!["scheduler"]! == "simple" && (int)un["398:397"]!["inputs"]!["steps"]! == 8 && (double)un["398:397"]!["inputs"]!["denoise"]! == 1 &&
            un["398:397"]!["inputs"]!["model"]!.ToJsonString() == """["398:384",0]""" && un["398:369"]!["inputs"]!["av_latent"]!.ToJsonString() == """["398:344",0]""" &&
            (string)un["398:353"]!["inputs"]!["expression"]! == "a" && (string)un["398:355"]!["inputs"]!["expression"]! == "a" &&
            new[] { "398:338", "398:340", "398:341", "398:348", "398:349", "398:368", "398:371", "398:391", "398:396" }.All(n => !un.ContainsKey(n)) && Linked(un), "fill: the merge's schedule, one stage");
        Check(Linked(FillWorkflow(t, new("p", "", null, 5, 24, 1, "16:9", 1.0, Uncensored), null, "p", lastFrame: true)), "fill: the merge with a last frame");
        // the text encoder: "" is the model's recommended one; another is used and checked for in its place
        var swapped = FillWorkflow(t, new("p", "", null, 5, 24, 1, "16:9", 1.0, Encoder: UncensoredModels[1].Name), null, "p");
        var swappedUn = FillWorkflow(t, new("p", "", null, 5, 24, 1, "16:9", 1.0, Uncensored, Encoder: Models[1].Name), null, "p");
        Check((string)swapped["398:387"]!["inputs"]!["clip_name"]! == UncensoredModels[1].Name && (string)swappedUn["398:387"]!["inputs"]!["clip_name"]! == Models[1].Name &&
            (string)FillWorkflow(t, new("p", "", null, 5, 24, 1, "16:9", 1.0, Encoder: "not a file"), null, "p")["398:387"]!["inputs"]!["clip_name"]! == Models[1].Name, "fill: the chosen text encoder");
        Check(ModelsFor("", UncensoredModels[1].Name).Select(m => m.Name).SequenceEqual([Models[0].Name, UncensoredModels[1].Name, .. Models.Skip(2).Select(m => m.Name)]) &&
            MissingModels([], Uncensored, Models[1].Name)[1] == Models[1] && TextEncoders.Count == 2 && RecommendedEncoder(Uncensored) == UncensoredModels[1] && RecommendedEncoder("") == Models[1] &&
            EncoderLabels("").SequenceEqual([TextEncoderNames[0] + " (recommended)", TextEncoderNames[1]]) && EncoderLabels(Uncensored)[1].EndsWith("(recommended)"), "text encoders");

        var dir = Directory.CreateTempSubdirectory("ao-video-").FullName;
        try
        {
            var audio = Models.First(m => m.Name.Contains("audio-vae"));
            var root = Path.Combine(dir, "models");
            Directory.CreateDirectory(Path.Combine(root, "vae"));
            var file = Path.Combine(root, "vae", audio.Name);
            using (var fs = File.Create(file)) fs.SetLength(audio.Size);
            Check(MissingModels([root]).Count == 4 && MissingModels([root]).All(m => m.Name != audio.Name), "missing models: an exact size counts");
            var moved = Path.Combine(dir, audio.Name); // a model moved to another drive, a link left in its place
            File.Move(file, moved);
            try { File.CreateSymbolicLink(file, moved); } catch (IOException) { File.Move(moved, file); } catch (UnauthorizedAccessException) { File.Move(moved, file); } // no link rights: skip
            Check(MissingModels([root]).Count == 4, "missing models: a link counts its target's size");
            if (File.Exists(moved)) { File.Delete(file); File.Move(moved, file); }
            using (var fs = File.OpenWrite(file)) fs.SetLength(audio.Size - 1);
            Check(MissingModels([root]).Count == 5 && MissingModels([]).Count == 5, "missing models: a wrong size does not");

            // Comfy Desktop's layout, faked: <appData>\Comfy Desktop\installations.json, <install>\ComfyUI\main.py, a Python, a model YAML.
            var appData = Path.Combine(dir, "appdata");
            var install = Path.Combine(dir, "comfy-install");
            var py = Path.Combine(dir, "venv", "Scripts", "python.exe");
            Check(FindDesktop(appData) is null && DesktopPort(appData) == 8000, "desktop: an empty tree has none, port 8000");
            Directory.CreateDirectory(Path.Combine(appData, "Comfy Desktop", "instance-model-paths"));
            Directory.CreateDirectory(Path.Combine(install, "ComfyUI"));
            Directory.CreateDirectory(Path.GetDirectoryName(py)!);
            File.WriteAllText(Path.Combine(install, "ComfyUI", "main.py"), "");
            File.WriteAllText(py, "");
            File.WriteAllText(Path.Combine(appData, "Comfy Desktop", "instance-model-paths", "inst-1.yaml"), $"a:\n  base_path: '{root}'\n  vae: 'vae/'\n");
            var cloud = new JsonObject { ["id"] = "inst-0", ["sourceId"] = "cloud" };
            var local = new JsonObject { ["id"] = "inst-1", ["sourceId"] = "standalone", ["installPath"] = install, ["adoptedPythonPath"] = py, ["launchArgs"] = "--port 8123 --use-sage-attention" };
            File.WriteAllText(Path.Combine(appData, "Comfy Desktop", "installations.json"), new JsonArray(cloud, local).ToJsonString());
            var desktop = FindDesktop(appData);
            Check(desktop is { Source: "desktop" } && desktop.Python == py && desktop.MainPy == Path.Combine(install, "ComfyUI", "main.py") &&
                desktop.ModelPathsYaml == Path.Combine(appData, "Comfy Desktop", "instance-model-paths", "inst-1.yaml"), "desktop: python, main.py and YAML found");
            Check(DesktopPort(appData) == 8123 && ModelRoots(desktop!, "").SequenceEqual([root]) && ModelRoots(desktop!, @"D:\m").Count == 2, "desktop: port from its arguments, roots from its YAML");
            Directory.CreateDirectory(Path.Combine(appData, "Comfy Desktop", "comfy-procs"));
            File.WriteAllText(Path.Combine(appData, "Comfy Desktop", "comfy-procs", "inst-1.json"), """{"port":8001}""");
            Check(DesktopPort(appData) == 8001, "desktop: a running server's port wins");
            File.Delete(py);
            Check(FindDesktop(appData) is null, "desktop: no Python, no engine");

            var comfy = Path.Combine(dir, "portable");
            Directory.CreateDirectory(Path.Combine(comfy, "python_embeded"));
            File.WriteAllText(Path.Combine(comfy, "main.py"), "");
            Check(FromFolder(comfy) is null, "folder: no Python, no engine");
            File.WriteAllText(Path.Combine(comfy, "python_embeded", "python.exe"), "");
            Check(FromFolder(comfy) is { Source: "folder" } f && f.MainPy == Path.Combine(comfy, "main.py") && f.Python == Path.Combine(comfy, "python_embeded", "python.exe") && FromFolder(Path.Combine(dir, "none")) is null, "folder: main.py and python_embeded");
            var pkg = Path.Combine(dir, "engine", "ComfyUI_windows_portable");
            Directory.CreateDirectory(Path.Combine(pkg, "ComfyUI"));
            Directory.CreateDirectory(Path.Combine(pkg, "python_embeded"));
            File.WriteAllText(Path.Combine(pkg, "ComfyUI", "main.py"), "");
            File.WriteAllText(Path.Combine(pkg, "python_embeded", "python.exe"), "");
            Check(Installed(Path.Combine(dir, "engine")) is { Source: "installed" } i && i.MainPy == Path.Combine(pkg, "ComfyUI", "main.py") && Installed(dir) is null, "installed: the portable package");
        }
        finally { Directory.Delete(dir, true); }

        var args = ServerArgs(new("py.exe", @"C:\c\main.py", null, "folder"), "--use-sage-attention --port 1", 8199, @"C:\i", @"C:\o", @"C:\m.yaml");
        Check(args[0] == @"C:\c\main.py" && args.IndexOf("--use-sage-attention") < args.LastIndexOf("--port") && args[args.LastIndexOf("--port") + 1] == "8199" && args.Contains("--disable-auto-launch") && args.Contains("127.0.0.1"), "server args: user first, app last");
        Check(ServerArgs(new("py.exe", "m.py", null, "folder"), "--x \"a b\"", 1, "i", "o", "y").Contains("a b"), "server args: quoted user value");
        Check(ModelPathsYaml(@"D:\models").Contains(@"base_path: D:\models") && ModelPathsYaml(@"D:\models").Contains("latent_upscale_models: latent_upscale_models"), "model paths yaml");
        var line = ChatResult(new("a fox", "", null, 10, 24, 5, "16:9", 1.0), 1344, 768, @"C:\v\a.mp4");
        Check(line.StartsWith("Video generated and shown to the user.") && ResultVideo(line) == @"C:\v\a.mp4" && ResultVideo("hello") is null, "chat result line");
    }
}
