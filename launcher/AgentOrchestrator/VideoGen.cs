using System.IO;
using System.Text;
using System.Text.Json;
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
    // Mode: "fast", "balanced", "quality" or "ultra", the toggle that last set the two below (this PC's renders use them). FrameStrength: how firmly the first
    // pass keeps the first frame (node 398:357), 0.5-1.0. Compression: the first frame's compression before it (node 398:350), 0-100 %.
    public string Mode { get; set; } = "fast";
    public double FrameStrength { get; set; } = VideoGen.FastStrength;
    public int Compression { get; set; } = VideoGen.FastCompression;
    // Direct longer videos (MainWindow.VideoShots.cs): off, every video renders as one shot of at most VideoGen.MaxSeconds.
    public bool SplitShots { get; set; }
    // Anime timing on 2s: every other frame of the final video held for two (12 drawings a second at 24 fps), the sound unchanged.
    public bool OnTwos { get; set; }
    // Plan the shots again: off, a split video with the prompt and duration of an earlier one reuses its shots (VideoGen.SavedPlan),
    // so a regenerate changes only the seed.
    public bool ReplanShots { get; set; }
    // Use the shot planner: off, the prompt goes to the video model as typed (no shots, no rewrite into the model's format), and no split.
    public bool UsePlanner { get; set; } = true;
    // Upscale to 1080p: each finished video of this PC's goes through Real-ESRGAN's anime video model (engine\video_upscale.py).
    public bool Upscale { get; set; }
    public int UpscaleHeight { get; set; } = 1080; // the upscale's shorter side: 1080, 1440 (2K) or 2160 (4K) (VideoGen.UpscaleSizes)
    // The text encoder's file name (VideoGen.TextEncoders), "" = the model's recommended one; picking a model sets it back to "".
    public string TextEncoder { get; set; } = "";
    // The worker that plans shots (a role, as the chat's worker picker lists them), "" = the Lead ("planner").
    public string ShotPlanner { get; set; } = "";
    // A Claude writer's effort (ClaudeCode.Efforts), for the Video tab's Shot planner and the Storyboard's Writer.
    public string ClaudeEffort { get; set; } = "medium";
}

internal sealed record VideoJob(string Prompt, string Negative, string? FirstFrame, int Seconds, int Fps, long Seed, string Aspect, double Megapixels, string Model = "",
    double FrameStrength = VideoGen.FastStrength, int Compression = VideoGen.FastCompression, IReadOnlyList<VideoShot>? Shots = null,
    string Encoder = "", string Mode = "", string Sent = "", VideoScene? Scene = null, IReadOnlyList<VideoScene>? Parts = null); // Parts: a storyboard in more than one render, joined at its cuts; Encoder: a text encoder's file name, "" = the model's recommended one; Mode: MiniMax H3's LoRA and steps
// (H3Steps); Sent: a one-shot H3 video's prompt as the planner rewrote it into H3's own format (sent in Prompt's place; the sidecar keeps both)
// One shot of a split video (MainWindow.VideoShots.cs): its length and its own prompt.
// Cut: H3's reference build draws the shot fresh, the last shot's end frame only a reference (<Picture 2>), instead of overlapping it.
// Picture: a storyboard's still of the cut shot's opening framing (the chat's storyboard tool), <Picture 2> in place of that frame.
// At: seconds into the shot where its storyboard still lands (PlaceStill), 0 its first frame; Before: how the shot opens then.
internal sealed record VideoShot(int Seconds, string Prompt, bool Cut = false, string? Picture = null, double At = 0, string Before = "");
// A storyboard, or the part of it that fits one H3 render (VideoJob.Scene, Parts): the engine's prompt for it (orchestrator.h3_scene), its pictures
// named "<Picture shot2>", and those pictures. Width, Height: the render's size, set when it starts.
internal sealed record VideoScene(string Prompt, IReadOnlyList<ScenePicture> Pictures, int Width = 0, int Height = 0, int Seconds = 0, int Most = 0);
// Most: this cut is for a card that holds renders of that many seconds (orchestrator.storyboard_scenes). Name: "first", "cast1", "shot2", "end"; At: seconds into the render where it is pinned (null: a reference only, a character's crop);
// Into: how far into its shot that is, 0 on the cut.
internal sealed record ScenePicture(string Name, string Path, double? At = null, double Into = 0);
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
    ];
    // The uncensored merge (community, NSFW LoRA and an 8-step distill baked in): its own model and text encoder (Models' first two), the VAEs
    // shared. Both render in one full-size stage (FillWorkflow), so neither needs the latent upscaler.
    public const string Uncensored = "uncensored";
    public static readonly IReadOnlyList<VideoModelFile> UncensoredModels =
    [
        new("ltx25_uncensored_v1.1-fp8_scaled.safetensors", "diffusion_models", 21473651432, "ChrisColeTech/LTX-2.5-uncensored-v1.1-FP8", "592aaa11f13a7e480169455aa885f58c42d89766", "split/"),
        new("gemma4_12b_ltx25_uncensored-int8.safetensors", "text_encoders", 13157517698, "ChrisColeTech/LTX-2.5-uncensored-v1.1-FP8", "592aaa11f13a7e480169455aa885f58c42d89766", "split/"),
        .. Models.Skip(2),
    ];
    // MiniMax H3 (Comfy-Org's ComfyUI build, native nodes, ComfyUI 0.30+): a 33B text/first-frame to video model with sound, at 24 fps. Its
    // template's default files: the int8 model, the smallest (NVFP4) Qwen3-VL encoder, its two VAEs, the 8-step turbo LoRA (Balanced, Quality) and the 4-step one (Fast).
    public const string MiniMaxH3 = "minimax-h3";
    private const string H3Repo = "Comfy-Org/MiniMax-H3";
    public static readonly IReadOnlyList<VideoModelFile> H3Models =
    [
        new("minimax_h3_fl2va_pruned_int8_convrot.safetensors", "diffusion_models", 20970379616, H3Repo, "main"),
        new("qwen3vl_32b_minimax_h3_nvfp4_awq.safetensors", "text_encoders", 15687142551, H3Repo, "main"),
        new("minimax_h3_video_vae_int8_convrot.safetensors", "vae", 2811065184, H3Repo, "main"),
        new("minimax_h3_audio_vae_fp32.safetensors", "vae", 605254808, H3Repo, "main"),
        new("minimax_h3_fl2v_turbo_8step_v1.0_comfyui_bf16.safetensors", "loras", 1956193000, H3Repo, "main"),
        new("minimax_h3_fl2v_turbo_4step_v1.0_768p_comfyui_bf16.safetensors", "loras", 1956192992, H3Repo, "main"), // Fast's
    ];
    // H3's split shots with a first frame: the reference build (one model in the fl2va build's place, not beside it) and its 4-step turbo
    // LoRA. Every shot shows it the first frame as <Picture 1>, so the character keeps his face; without them shots chain on the fl2va build.
    public static readonly IReadOnlyList<VideoModelFile> H3RefModels =
    [
        new("minimax_h3_ref2va_pruned_int8_convrot.safetensors", "diffusion_models", 20970379616, H3Repo, "main"),
        new("minimax_h3_ref2v_turbo_4step_v0.1_comfyui_bf16.safetensors", "loras", 1956193000, H3Repo, "main"),
    ];
    public static readonly string[] ModelNames = ["LTX 2.5", "LTX 2.5 Uncensored (community merge, NSFW)", "MiniMax H3"]; // the pickers' items, ModelIds' order
    public static readonly string[] ModelIds = ["", Uncensored, MiniMaxH3];
    public static int ModelIndex(string model) => Math.Max(0, Array.IndexOf(ModelIds, model));
    public static string ModelId(int index) => index >= 0 && index < ModelIds.Length ? ModelIds[index] : "";
    public static string ShortName(string model) => model switch { Uncensored => "LTX 2.5 Uncensored", MiniMaxH3 => "MiniMax H3", _ => "LTX 2.5" };
    // The note a picker shows under a model ("" none): H3's licence excludes some territories.
    public static string ModelNote(string model) => model == MiniMaxH3
        ? "MiniMax H3 Community License: not for use in the US, EU, UK or South Korea; commercial products must show \"MiniMax H3\"." : "";
    // The text encoders the LTX models can use (each other's Gemma); H3 reads prompts with its own Qwen3-VL only.
    public static readonly IReadOnlyList<VideoModelFile> TextEncoders = [Models[1], UncensoredModels[1]];
    public static readonly string[] TextEncoderNames = ["Gemma 4 12B (LTX 2.5)", "Gemma 4 12B uncensored (community merge)"];
    public static IReadOnlyList<VideoModelFile> EncodersFor(string model) => model == MiniMaxH3 ? [H3Models[1]] : TextEncoders;
    public static IReadOnlyList<string> EncoderNamesFor(string model) => model == MiniMaxH3 ? ["Qwen3-VL 32B (MiniMax H3)"] : TextEncoderNames;
    public static VideoModelFile RecommendedEncoder(string model) => FilesOf(model)[1];
    public static string[] EncoderLabels(string model) =>
        [.. EncodersFor(model).Select((e, k) => EncoderNamesFor(model)[k] + (e == RecommendedEncoder(model) ? " (recommended)" : ""))];
    private static IReadOnlyList<VideoModelFile> FilesOf(string model) => model switch { Uncensored => UncensoredModels, MiniMaxH3 => H3Models, _ => Models };

    // A model's files, with the chosen text encoder ("" or one the model can't use: the model's own) in its encoder's place.
    // shots: H3's reference files too (split shots on), listed and downloaded but never needed to render.
    public static IReadOnlyList<VideoModelFile> ModelsFor(string model, string encoder = "", bool shots = false)
    {
        var files = FilesOf(model);
        files = EncodersFor(model).FirstOrDefault(e => e.Name == encoder) is { } chosen && chosen != files[1] ? [files[0], chosen, .. files.Skip(2)] : files;
        return shots && model == MiniMaxH3 ? [.. files, .. H3RefModels] : files;
    }
    public const int MinSeconds = 1;
    public const int MaxSeconds = 20;
    public const double MinMegapixels = 0.25, MaxMegapixels = 2.0;
    // The Mode toggle's defaults: Fast is the owner's exported workflow as it was; Quality holds the first frame fully and compresses it less.
    public const double FastStrength = 0.7, BalancedStrength = 0.85, QualityStrength = 1.0, MinStrength = 0.5, MaxStrength = 1.0;
    public const int FastCompression = 18, BalancedCompression = 13, QualityCompression = 8;
    public static readonly string[] Modes = ["fast", "balanced", "quality", "ultra"];
    public static string ModeOf(string? mode) => Modes.Contains(mode) ? mode! : "fast";
    // A mode's LTX first-frame knobs (Balanced halfway between Fast and Quality; Ultra, an H3 step count, is Quality's for LTX)
    public static (double Strength, int Compression) ModeKnobs(string mode) => ModeOf(mode) switch
    {
        "quality" or "ultra" => (QualityStrength, QualityCompression), "balanced" => (BalancedStrength, BalancedCompression), _ => (FastStrength, FastCompression),
    };
    // MiniMax H3's LoRA and steps for a mode, on both builds (refs: a split shot on the reference build): Fast a 4-step turbo LoRA at 4
    // (the reference build's own, else the fl2v 768p one), Balanced and Quality the 8-step turbo LoRA at 8 and 12, Ultra no LoRA at 20.
    // The 8-step LoRA is the fl2v build's: on the reference build (a split video's later shots) it blurred them, so Balanced and
    // Quality there run that build's own 4-step LoRA at 8 and 12 steps.
    public static (string? Lora, int Steps) H3Steps(string mode, bool refs) => ModeOf(mode) switch
    {
        "ultra" => (null, 20),
        "quality" => (refs ? H3RefModels[1].Name : H3Models[4].Name, 12),
        "balanced" => (refs ? H3RefModels[1].Name : H3Models[4].Name, 8),
        _ => (refs ? H3RefModels[1].Name : H3Models[5].Name, 4),
    };
    public static string H3StepsText(string mode) => H3Steps(mode, false) is var (lora, steps) && lora is null ? $"{steps} steps" : $"Turbo LoRA · {steps} steps";
    // Shots (SplitShots on): a video up to MaxSplitSeconds as shots of ShotMin..ShotMax s; one under SplitNeverUnder s is never split.
    public const int MaxSplitSeconds = 30, ShotMin = 3, ShotMax = 6, SplitNeverUnder = 6;
    public const int BoardShotMin = 2; // a storyboard's shots (orchestrator.SCENE_SHOT_MIN): a cut inside one render can come sooner
    public const int H3ShotMin = 5; // MiniMax H3's planned shots (orchestrator.H3_SHOT_MIN): a camera move and a beat need 5 s
    // GPU memory a video needs = VramFixedGb + VramPerMpFrameGb * megapixels * frames. ComfyUI streams the weights, so the card always
    // looks full; what runs out is room for the frames. Measured on a 16 GB card (15.92 GiB) at 24 fps: megapixels x frames of 626
    // (2.0 MP, 13 s) rendered and 722 (2.0 MP 15 s, 1.5 MP 20 s) ran out, so the estimate reaches the total at about 660.
    public const double VramFixedGb = 9.0, VramPerMpFrameGb = 0.0105;
    // MiniMax H3 (Fast, 24 fps, same card): 1.0 MP x 243 frames (10 s) rendered, 1.0 MP x 362 (15 s) ran out; the estimate reaches the
    // total at about 300. ponytail: two points and LTX's fixed part assumed; more renders near the edge would firm it up.
    public const double H3VramFixedGb = 9.0, H3VramPerMpFrameGb = 0.023;
    public static readonly TimeSpan ShutdownDelay = TimeSpan.FromSeconds(3);
    public static readonly string[] Aspects = ["16:9", "9:16", "1:1"];
    internal static string? VideosFolderOverride; // --video-smoke: a temp folder of its own
    public static string VideosFolder => VideosFolderOverride ?? Path.Combine(AppSettings.DataRoot, "videos");
    public static string FilmsFolder => Path.Combine(StoryboardsFolder, "films"); // the storyboards Generate made by itself (MainWindow.Film.cs)
    public static string StoryboardsFolder => Path.Combine(VideosFolder, "storyboards"); // the chat's storyboards (SaveStoryboard)

    // A shot list as saved beside a video (shots.json): seconds, prompt, cut, and a storyboard still's path when it has one.
    public static JsonArray ShotsJson(IEnumerable<VideoShot> shots) =>
        [.. shots.Select(x => new JsonObject { ["seconds"] = x.Seconds, ["prompt"] = x.Prompt, ["cut"] = x.Cut, ["picture"] = x.Picture, ["at"] = x.At, ["before"] = x.Before })];

    // The Storyboard tab's Send: its shots and stills in `folder` as a video's sidecar and shots file, so SavedPlan finds them by prompt.
    public static string SaveStoryboard(string folder, string prompt, int seconds, IReadOnlyList<VideoShot> shots, IReadOnlyList<VideoScene>? scenes = null, string from = "") // from: what a film was made from, the user's first frame or an aspect
    {
        Directory.CreateDirectory(folder);
        var name = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];
        var indented = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(Path.Combine(folder, name + "-shots.json"), ShotsJson(shots).ToJsonString(indented));
        var side = new JsonObject { ["prompt"] = prompt, ["seconds"] = seconds, ["shots"] = name + "-shots.json", ["from"] = from };
        if (scenes is { Count: > 0 })
            side["scenes"] = new JsonArray([.. scenes.Select(scene => new JsonObject
            {
                ["prompt"] = scene.Prompt, ["seconds"] = scene.Seconds, ["most"] = scene.Most,
                ["pictures"] = new JsonArray([.. scene.Pictures.Select(p => new JsonObject { ["name"] = p.Name, ["path"] = p.Path, ["at"] = p.At, ["into"] = p.Into })]),
            })]);
        File.WriteAllText(Path.Combine(folder, name + ".json"), side.ToJsonString(indented));
        return Path.Combine(folder, name + ".json");
    }

    // The newest storyboard's renders for this prompt and length, cut for a card that holds `most` seconds at once (ScenePartSeconds): one unless it is
    // too long or too fine. null without one, or once one of its pictures is gone. film: one made from this job's first frame (the board keeps its own copy of it), or painted in its shape.
    internal static List<VideoScene>? SavedScenes(string folder, string prompt, int seconds, int most, VideoJob? film = null)
    {
        if (!Directory.Exists(folder))
            return null;
        foreach (var side in new DirectoryInfo(folder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc))
            try
            {
                if (JsonNode.Parse(File.ReadAllText(side.FullName)) is not JsonObject o || (string?)o["prompt"] != prompt || (int?)o["seconds"] != seconds)
                    continue;
                if (o["scenes"] is not JsonArray { Count: > 0 } all)
                    return null; // the newest one for it is rendered shot by shot
                var scenes = all.Select(s => new VideoScene((string)s!["prompt"]!, [.. s["pictures"]!.AsArray().Select(p => new ScenePicture((string)p!["name"]!, (string)p["path"]!, (double?)p["at"], (double?)p["into"] ?? 0))],
                    Seconds: (int)s["seconds"]!, Most: (int)s["most"]!)).ToList();
                if (film is not null && (string?)o["from"] != (film.FirstFrame is { Length: > 0 } own ? own : film.Aspect) && scenes[0].Pictures[0].Path != film.FirstFrame)
                    continue;
                var cut = scenes.Select(s => s.Most).Where(m => m <= most).DefaultIfEmpty(scenes.Min(s => s.Most)).Max();
                scenes = scenes.Where(s => s.Most == cut).ToList();
                return scenes.SelectMany(s => s.Pictures).All(p => File.Exists(p.Path)) ? scenes : null;
            }
            catch (Exception x) when (x is IOException or JsonException or InvalidOperationException or FormatException or NullReferenceException) { } // a shots file
        return null;
    }

    public const int MaxReferences = 9; // H3's reference pictures in one render

    // The scene's prompt as it is sent: each picture by its number, a character without a crop from the first frame. One past MaxReferences is
    // only pinned, so its lines go; one moved into its shot says when it happens. (The three phrases are orchestrator.h3_scene's.)
    public static string ScenePrompt(VideoScene scene)
    {
        var prompt = scene.Prompt;
        foreach (var (p, i) in scene.Pictures.Select((p, i) => (p, i)))
        {
            var (token, named) = ($"<Picture {p.Name}>", Regex.Escape($"<Picture {p.Name}>"));
            if (i >= MaxReferences)
                prompt = Regex.Replace(Regex.Replace(prompt, $@"^{named}.*\n", "", RegexOptions.Multiline), $@" The shot (?:begins from|ends on) {named}\.", "");
            else if (p is { Into: > 0, At: { } at })
            {
                var t = at.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                prompt = Regex.Replace(prompt.Replace($"{token} is the first frame of ", $"{token} is the frame at {t} seconds, in "), $@"({named} \(\[Shot \d+\]) first frame\)", $"$1 at {t} seconds)")
                    .Replace($"The shot begins from {token}.", $"The shot opens a moment before {token}, runs into it, is exactly there at {t} seconds, and carries on.");
            }
            prompt = prompt.Replace(token, $"<Picture {i + 1}>");
        }
        return Regex.Replace(prompt, @"<Picture cast\d+>", "<Picture 1>");
    }

    // A scene's size: a w x h picture at no more than mp * 2^20 pixels, the sides in steps of 32 (ScaledSize's 64 would make 960x544 960x576).
    public static (int W, int H) SceneSize(int w, int h, double mp)
    {
        var scale = Math.Sqrt(mp * 1024 * 1024 / ((double)w * h)) + 1e-9;
        return (Math.Max(1, (int)(w * scale / 32)) * 32, Math.Max(1, (int)(h * scale / 32)) * 32);
    }

    // The Quality picked, lowered to what an H3 render of this length leaves room for on the card (92 %: 0.5 MP for 20 s and 1.0 for 10 s both
    // ran on 16 GB); as picked when the card isn't known.
    public static double FitMegapixels(double mp, int seconds, double totalGb) => totalGb <= 0 ? ClampMegapixels(mp)
        : ClampMegapixels(Math.Min(mp, Math.Floor((totalGb * 0.92 - H3VramFixedGb) / (H3VramPerMpFrameGb * H3Frames(seconds)) * 100) / 100));

    // The picture a shot starts from: a cut shot's storyboard still on H3's reference build (as <Picture 2>), else the last shot's end frame.
    public static string? ShotStart(VideoShot shot, bool reference, string? lastFrame) =>
        reference && shot.Cut && shot.Picture is { } p && Path.IsPathRooted(p) && File.Exists(p) ? p : lastFrame;

    // A storyboard still that lands `at` seconds into its shot (MiniMaxH3AddGuide's frame_idx): the planned prompt, written for a
    // first frame (orchestrator.h3_shots' three lines), says when it happens and how the shot opens, so the video runs into it.
    public static string PlaceStill(string prompt, double at, string before)
    {
        if (at <= 0)
            return prompt;
        var t = at.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var opens = before.Length > 0 ? $"As the shot opens: {before.TrimEnd('.', ' ')}." : "The shot opens a moment before <Picture 2>.";
        return prompt
            .Replace("<Picture 2> is the first frame of [Shot 1].", $"<Picture 2> is the frame of [Shot 1] at {t} seconds.")
            .Replace("<Picture 2> ([Shot 1] first frame): fully_preserved - the shot begins from <Picture 2>.",
                $"<Picture 2> ([Shot 1] at {t} seconds): fully_preserved - at {t} seconds the shot matches <Picture 2>.")
            .Replace("The shot begins from <Picture 2>; <Picture 1> only shows how <Subject 1> looks.",
                $"<Picture 1> only shows how <Subject 1> looks. {opens} The action runs into <Picture 2>, is exactly there at {t} seconds, and carries on.");
    }
    public static string EngineRoot => Path.Combine(AppSettings.DataRoot, "video-engine");
    public static readonly (int Height, string Name)[] UpscaleSizes = [(1080, "1080p"), (1440, "2K"), (2160, "4K")];
    public static int UpscaleSize(int height) => UpscaleSizes.Any(s => s.Height == height) ? height : 1080;
    public static string UpscaleName(int height) => UpscaleSizes.First(s => s.Height == UpscaleSize(height)).Name;
    public static string UpscalerRoot => Path.Combine(AppSettings.DataRoot, "video-upscaler"); // realesrgan-ncnn-vulkan and its models

    public static JsonObject LoadTemplate() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(LauncherLogic.FindWorkflowRoot() ?? throw new InvalidOperationException("Workflow root discovery failed."), "prompts", "ltx-2.5-video.json")))!.AsObject();

    // A copy of the template for one job. uploadedImage: the first frame's name in ComfyUI's input folder (image to video); null:
    // text to video, where the LoadImage node becomes a blank picture of the aspect's size (the workflow scales it to one megapixel).
    // lastFrame: also save the video's last frame as a picture (a shot the next one starts from).
    private static readonly string[] Stage2Nodes = ["398:338", "398:340", "398:341", "398:348", "398:349", "398:368", "398:371", "398:391", "398:396"];

    // uploadedReference: H3's split shots, the first frame uploaded for the reference build (H3Workflow); null: none.
    // uploadedOverlap, overlapFrom: H3's overlapping shots, the previous shot's video uploaded and its frame count (H3Workflow).
    public static JsonObject FillWorkflow(JsonObject template, VideoJob job, string? uploadedImage, string prefix, bool lastFrame = false, string? uploadedReference = null,
        string? uploadedOverlap = null, int overlapFrom = 0, bool openOnImage = false, double stillAt = 0)
    {
        if (job.Model == MiniMaxH3)
            return H3Workflow(job, uploadedImage, prefix, lastFrame, uploadedReference, uploadedOverlap, overlapFrom, openOnImage, stillAt);
        var w = (JsonObject)template.DeepClone();
        var (width, height) = AspectSize(job.Aspect);
        var seed = job.Seed >= 0 ? job.Seed : Random.Shared.NextInt64(1L << 48);
        w["398:376"]!["inputs"]!["value"] = job.Sent is { Length: > 0 } sent ? sent : job.Prompt; // the planner's LTX rewrite, else as typed
        w["398:373"]!["inputs"]!["text"] = job.Negative;
        w["398:362"]!["inputs"]!["value"] = Math.Clamp(job.Seconds, MinSeconds, MaxSeconds);
        w["398:361"]!["inputs"]!["value"] = job.Fps;
        w["398:339"]!["inputs"]!["noise_seed"] = seed;
        w["75"]!["inputs"]!["filename_prefix"] = prefix;
        w["398:363"]!["inputs"]!["value"] = uploadedImage is null;
        w["413:409"]!["inputs"]!["megapixels"] = ClampMegapixels(job.Megapixels);
        w["398:357"]!["inputs"]!["strength"] = ClampStrength(job.FrameStrength);
        w["398:350"]!["inputs"]!["img_compression"] = Math.Clamp(job.Compression, 0, 100);
        var files = ModelsFor(job.Model, job.Encoder);
        w["398:384"]!["inputs"]!["unet_name"] = files[0].Name;
        w["398:387"]!["inputs"]!["clip_name"] = files[1].Name;
        // One full-size stage for both models: the template's half-size pass, x2 latent upscale and refine smeared thin lines (hair) in motion.
        w["398:353"]!["inputs"]!["expression"] = "a"; // the first pass at full size, not half
        w["398:355"]!["inputs"]!["expression"] = "a";
        w["398:369"]!["inputs"]!["av_latent"] = new JsonArray("398:344", 0); // decode the first stage: no x2 upscale and refine
        foreach (var stage2 in Stage2Nodes)
            w.Remove(stage2);
        if (job.Model == Uncensored) // the merge's own schedule (its model card's example): euler on the simple scheduler, 8 steps; the official keeps its distilled sigmas
        {
            w["398:352"]!["inputs"]!["sampler_name"] = "euler";
            w["398:397"] = new JsonObject { ["inputs"] = new JsonObject { ["scheduler"] = "simple", ["steps"] = 8, ["denoise"] = 1.0, ["model"] = new JsonArray("398:384", 0) }, ["class_type"] = "BasicScheduler" };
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

    // The reference build's prompt opening (as ComfyUI's H3 reference templates write it): who <Picture 1> shows.
    public const string RefPrompt = "subject_definitions:\n<Subject 1> is the main character in <Picture 1>; keep the face, hair, build and clothes exactly as in <Picture 1> whenever <Subject 1> is in view.\n\n";

    // A later shot's: <Picture 1> (the first frame) gives only the look; without it the shot cut back to the first frame's pose.
    public const string PoseLine = "Only how <Subject 1> looks comes from <Picture 1>: the pose, place and framing carry on from where the previous shot ended.\n\n";

    public const string ContinuePrompt = "<Picture 2> is the last frame of the previous shot: this shot continues from it, in the same place and light, "
        + "with everything where <Picture 2> shows it.\n\n";

    // H3's overlapping shots: the previous shot's last 22 frames (0.9 s, a clip length H3 takes: 17k + 5) open the next, which renders 17
    // frames longer to stay on the grid (so each later shot ends up 5 frames, 0.2 s, shorter than its seconds).
    public const int H3OverlapFrames = 22, H3OverlapExtra = 17;
    // The frames the joiner drops at each join: 1 (a chained shot starts on the last frame), H3's overlap, or 0 at a cut (nothing repeated).
    public static int[] JoinOverlaps(IReadOnlyList<VideoShot> shots, bool h3Refs) => [.. shots.Skip(1).Select(s => !h3Refs ? 1 : s.Cut ? 0 : H3OverlapFrames)];
    public static int H3ShotFrames(int seconds, bool overlap) => H3Frames(Math.Clamp(seconds, MinSeconds, MaxSeconds)) + (overlap ? H3OverlapExtra : 0);

    // H3's frame count for a length: 24 fps, snapped up to the model's 17k + 5 grid (its template's expression).
    public static int H3Frames(int seconds)
    {
        var n = Math.Max(5, Math.Clamp(seconds, MinSeconds, MaxSeconds) * 24);
        return n + ((5 - n % 17) % 17 + 17) % 17;
    }

    // MiniMax H3's graph, as ComfyUI's "Image to Video (MiniMax H3)" template (API form): the prompt, size and length into MiniMaxH3ImageToVideo
    // (a first frame scaled to Quality's megapixels, or none: text to video at the aspect's size), res_multistep on the simple scheduler,
    // the video and audio VAEs decoded into one 24 fps video. the mode's turbo LoRA and steps (H3Steps); Ultra is the template's 20. No negative
    // prompt: its guider has none. Nodes the app reads (the sidecar, the last frame, progress) keep the LTX template's ids.
    // With uploadedReference (a split shot), the reference build instead: MiniMaxH3ReferenceToVideo with the first frame as <Picture 1>
    // (the prompt opens by naming him), Fast its 4-step turbo LoRA. The first shot (its start frame the reference itself) is anchored at
    // frame 0 by MiniMaxH3AddGuide; a later one gets the last shot's end frame as <Picture 2>, the scene it continues, not pixels to copy,
    // so a soft or broken end frame isn't carried into every shot after it. With uploadedOverlap (the previous shot's video, overlapFrom
    // frames long) the later shot overlaps it instead: its last H3OverlapFrames frames and their sound anchored at frame 0, so the motion
    // and the music carry on; the shot renders H3OverlapExtra frames longer and the joiner (video_join.py --overlap) drops the overlap.
    // ponytail: "first shot" is the two uploads having one name; pass it explicitly if a caller ever names them differently.
    // The longest part of a storyboard to render at once at the Quality picked: what the card holds at that size, up to a fifth over it (the
    // size is then lowered a little) and never under 8 s, so a scene isn't cut up for a few pixels.
    public static int ScenePartSeconds(double mp, double totalGb)
    {
        var fits = Enumerable.Range(1, MaxSeconds).Where(s => FitMegapixels(mp, s, totalGb) >= ClampMegapixels(mp) - 0.011).DefaultIfEmpty(0).Max();
        return Math.Clamp((int)Math.Ceiling(fits * 1.2), 8, MaxSeconds);
    }

    // With job.Scene, a whole storyboard on the reference build: its pictures (nodes h3:pic<i>, uploaded by ComfyRunner) as references, nine
    // at most, and each pinned where it happens by its own MiniMaxH3AddGuide, one feeding the next.
    private static JsonObject H3Workflow(VideoJob job, string? uploadedImage, string prefix, bool lastFrame, string? uploadedReference = null,
        string? uploadedOverlap = null, int overlapFrom = 0, bool openOnImage = false, double stillAt = 0)
    {
        static JsonObject Node(string type, JsonObject inputs) => new() { ["inputs"] = inputs, ["class_type"] = type };
        static JsonArray Out(string node, int slot = 0) => new(node, slot);
        var files = ModelsFor(MiniMaxH3, job.Encoder);
        var seconds = Math.Clamp(job.Seconds, MinSeconds, MaxSeconds);
        var scene = job.Scene;
        var split = uploadedReference is not null && uploadedImage is not null && scene is null;
        var refs = split || scene is not null;
        var pinned = split && uploadedReference == uploadedImage;
        var opens = pinned || (split && openOnImage); // the start picture is frame 0: the first shot, or a storyboard cut's own still
        var overlap = split && !pinned && uploadedOverlap is not null && overlapFrom >= H3OverlapFrames;
        var frames = H3ShotFrames(seconds, overlap);
        var unet = refs ? H3RefModels[0].Name : files[0].Name;
        var (lora, steps) = H3Steps(job.Mode, refs);
        var w = new JsonObject
        {
            ["398:376"] = Node("PrimitiveStringMultiline", new() { ["value"] = job.Sent is { Length: > 0 } sent ? sent
                : refs && !job.Prompt.StartsWith("subject_definitions:") ? RefPrompt + (opens ? "" : PoseLine + (overlap ? "" : ContinuePrompt)) + job.Prompt : job.Prompt }), // a planned shot is in H3's format already
            ["398:362"] = Node("PrimitiveInt", new() { ["value"] = seconds }),
            ["398:361"] = Node("PrimitiveInt", new() { ["value"] = 24 }),
            ["398:384"] = Node("UNETLoader", new() { ["unet_name"] = unet, ["weight_dtype"] = "default" }),
            ["398:387"] = Node("CLIPLoader", new() { ["clip_name"] = files[1].Name, ["type"] = "minimax", ["device"] = "default" }),
            ["h3:vae"] = Node("VAELoader", new() { ["vae_name"] = files[2].Name }),
            ["h3:audiovae"] = Node("VAELoader", new() { ["vae_name"] = files[3].Name }),
            ["h3:sampler"] = Node("KSamplerSelect", new() { ["sampler_name"] = "res_multistep" }),
            ["398:339"] = Node("RandomNoise", new() { ["noise_seed"] = job.Seed >= 0 ? job.Seed : Random.Shared.NextInt64(1L << 48) }),
            ["398:374"] = Node("VAEDecode", new() { ["samples"] = Out("398:344"), ["vae"] = Out("h3:vae") }),
            ["h3:audio"] = Node("VAEDecodeAudio", new() { ["samples"] = Out("398:344"), ["vae"] = Out("h3:audiovae") }),
            ["h3:video"] = Node("CreateVideo", new() { ["images"] = Out("398:374"), ["audio"] = Out("h3:audio"), ["fps"] = 24 }),
            ["75"] = Node("SaveVideo", new() { ["video"] = Out("h3:video"), ["filename_prefix"] = prefix, ["format"] = "auto", ["codec"] = "auto" }),
        };
        var model = "398:384";
        if (lora is not null)
        {
            w["h3:lora"] = Node("LoraLoaderModelOnly", new() { ["model"] = Out("398:384"), ["lora_name"] = lora, ["strength_model"] = 1.0 });
            model = "h3:lora";
        }
        w["h3:sigmas"] = Node("BasicScheduler", new() { ["model"] = Out(model), ["scheduler"] = "simple", ["steps"] = steps, ["denoise"] = 1.0 });
        w["h3:guider"] = Node("BasicGuider", new() { ["model"] = Out(model), ["conditioning"] = Out(scene is not null ? $"h3:pin{scene.Pictures.Count(p => p.At is not null) - 1}" : opens || overlap ? "h3:guide" : "h3:i2v") });
        w["398:344"] = Node("SamplerCustomAdvanced", new() { ["noise"] = Out("398:339"), ["guider"] = Out("h3:guider"), ["sampler"] = Out("h3:sampler"), ["sigmas"] = Out("h3:sigmas"), ["latent_image"] = Out("h3:i2v", 1) });
        var video = new JsonObject { ["clip"] = Out("398:387"), ["vae"] = Out("h3:vae"), ["prompt"] = Out("398:376"), ["length"] = frames };
        if (scene is not null)
            (video["width"], video["height"]) = (scene.Width, scene.Height);
        else if (uploadedImage is null)
            (video["width"], video["height"]) = ScaledSize(AspectSize(job.Aspect).W, AspectSize(job.Aspect).H, job.Megapixels) is var (tw, th) ? (tw, th) : default;
        else
        {
            w["395"] = Node("LoadImage", new() { ["image"] = uploadedImage });
            w["413:409"] = Node("ImageScaleToTotalPixels", new() { ["image"] = Out("395"), ["upscale_method"] = "lanczos", ["megapixels"] = ClampMegapixels(job.Megapixels), ["resolution_steps"] = 64 });
            w["h3:size"] = Node("GetImageSize", new() { ["image"] = Out("413:409") });
            (video["width"], video["height"], video["first_frame"]) = (Out("h3:size"), Out("h3:size", 1), Out("413:409"));
        }
        if (scene is not null)
        {
            (video["audio_vae"], video["ref_image_size"]) = (Out("h3:audiovae"), "match");
            w["h3:i2v"] = Node("MiniMaxH3ReferenceToVideo", video);
            var (from, pin) = ("h3:i2v", 0);
            foreach (var (p, i) in scene.Pictures.Select((p, i) => (p, i)))
            {
                w[$"h3:pic{i}"] = Node("LoadImage", new() { ["image"] = Path.GetFileName(p.Path) });
                if (i < MaxReferences)
                    video[$"ref_images.ref_image_{i}"] = Out($"h3:pic{i}");
                if (p.At is not { } at)
                    continue;
                w[$"h3:pin{pin}"] = Node("MiniMaxH3AddGuide", new() { ["positive"] = Out(from), ["latent"] = Out("h3:i2v", 1), ["vae"] = Out("h3:vae"), ["audio_vae"] = Out("h3:audiovae"),
                    ["image"] = Out($"h3:pic{i}"), ["frame_idx"] = p.Name == "end" ? frames - 1 : Math.Clamp((int)Math.Round(at * 24), 0, frames - 1) });
                from = $"h3:pin{pin++}";
            }
        }
        else if (refs) // the reference build: the first frame as <Picture 1>, the start frame anchored at frame 0
        {
            w["h3:ref"] = Node("LoadImage", new() { ["image"] = uploadedReference });
            var start = video["first_frame"]!.DeepClone();
            video.Remove("first_frame");
            (video["audio_vae"], video["ref_image_size"], video["ref_images.ref_image_0"]) = (Out("h3:audiovae"), "match", Out("h3:ref"));
            if (!pinned && !overlap)
                video["ref_images.ref_image_1"] = start;
            w["h3:i2v"] = Node("MiniMaxH3ReferenceToVideo", video);
            if (opens)
                w["h3:guide"] = Node("MiniMaxH3AddGuide", new() { ["positive"] = Out("h3:i2v"), ["latent"] = Out("h3:i2v", 1), ["vae"] = Out("h3:vae"),
                    ["audio_vae"] = Out("h3:audiovae"), ["image"] = start.DeepClone(),
                    ["frame_idx"] = pinned ? 0 : Math.Clamp((int)Math.Round(stillAt * 24), 0, frames - 1) }); // a cut's still is <Picture 2> too, stillAt seconds in
            if (overlap) // the previous shot's tail: its last frames at this shot's size, and their sound
            {
                w["h3:prev"] = Node("LoadVideo", new() { ["file"] = uploadedOverlap });
                w["h3:prevparts"] = Node("GetVideoComponents", new() { ["video"] = Out("h3:prev") });
                w["h3:tail"] = Node("ImageFromBatch", new() { ["image"] = Out("h3:prevparts"), ["batch_index"] = overlapFrom - H3OverlapFrames, ["length"] = H3OverlapFrames });
                w["h3:tailsized"] = Node("ImageScale", new() { ["image"] = Out("h3:tail"), ["upscale_method"] = "lanczos", ["width"] = Out("h3:size"), ["height"] = Out("h3:size", 1), ["crop"] = "disabled" });
                w["h3:tailaudio"] = Node("TrimAudioDuration", new() { ["audio"] = Out("h3:prevparts", 1), ["start_index"] = -H3OverlapFrames / 24.0, ["duration"] = H3OverlapFrames / 24.0 });
                w["h3:guide"] = Node("MiniMaxH3AddGuide", new() { ["positive"] = Out("h3:i2v"), ["latent"] = Out("h3:i2v", 1), ["vae"] = Out("h3:vae"),
                    ["audio_vae"] = Out("h3:audiovae"), ["image"] = Out("h3:tailsized"), ["audio"] = Out("h3:tailaudio"), ["frame_idx"] = 0 });
            }
        }
        else
            w["h3:i2v"] = Node("MiniMaxH3ImageToVideo", video);
        if (lastFrame)
        {
            w["yl:last"] = Node("ImageFromBatch", new() { ["image"] = Out("398:374"), ["batch_index"] = frames - 1, ["length"] = 1 });
            w["yl:lastsave"] = Node("SaveImage", new() { ["images"] = Out("yl:last"), ["filename_prefix"] = prefix + "-last" });
        }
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

    public static double EstimateVramGb(double megapixels, int seconds, int fps, string model = "") => model == MiniMaxH3
        ? H3VramFixedGb + H3VramPerMpFrameGb * ClampMegapixels(megapixels) * H3Frames(seconds)
        : VramFixedGb + VramPerMpFrameGb * ClampMegapixels(megapixels) * (Math.Clamp(seconds, MinSeconds, MaxSeconds) * Math.Clamp(fps, 1, 60) + 1);

    // What the Quality line and the chat sheet show: how much of the video one render makes, its size and its VRAM. A film (MiniMax H3 with a
    // planner and SplitShots on) is rendered whole or in even parts, at the most the card holds (RenderPartsAsync); any other split video of
    // 10 s or more a shot at a time. (web/js/videos.js qualityLine is the same.)
    public static (double Megapixels, double Gb, string Note) VramPlan(VideoGenSettings v, int seconds, int fps, double totalGb)
    {
        var mp = ClampMegapixels(v.Megapixels);
        if (v is { Model: MiniMaxH3, UsePlanner: true, SplitShots: true } && seconds >= SplitNeverUnder)
        {
            var parts = (int)Math.Ceiling(seconds / (double)ScenePartSeconds(mp, totalGb));
            var part = (int)Math.Ceiling(seconds / (double)parts);
            var fits = FitMegapixels(mp, part, totalGb);
            return (fits, EstimateVramGb(fits, part, fps, v.Model), parts > 1 ? $" · in {parts} parts" : "");
        }
        var shot = v.SplitShots && seconds >= 10;
        return (mp, EstimateVramGb(mp, shot ? ShotMax : seconds, fps, v.Model), shot ? " · per shot" : "");
    }

    // The estimate against the card's total: green up to 85%, amber to 100%, red over; "" with no total known.
    public static string VramBand(double estimateGb, double totalGb) =>
        totalGb <= 0 ? "" : estimateGb > totalGb ? "red" : estimateGb > totalGb * 0.85 ? "amber" : "green";

    public static (int W, int H) AspectSize(string aspect) => aspect switch { "9:16" => (1080, 1920), "1:1" => (1080, 1080), _ => (1920, 1080) };

    // The model files no root has at their exact size.
    public static IReadOnlyList<VideoModelFile> MissingModels(IEnumerable<string> modelRoots, string model = "", string encoder = "", bool shots = false)
    {
        var roots = modelRoots.ToList();
        return ModelsFor(model, encoder, shots).Where(m => !roots.Any(r => Real(new FileInfo(Path.Combine(r, m.Folder, m.Name))) is { Exists: true } f && f.Length == m.Size)).ToList();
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

    // ComfyUI's extra_model_paths.yaml pointing the model folders at <modelsFolder>.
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

    // The shots of the newest split video in `folder` made from this prompt (its sidecar's "prompt", its "shots" file), when they
    // add up to `seconds`, none is shorter than shotMin (an LTX plan's 3 s shots don't fit H3) and there are at least `least`; null without one.
    internal static List<VideoShot>? SavedPlan(string folder, string prompt, int seconds, int shotMin, int least = 2)
    {
        if (!Directory.Exists(folder))
            return null;
        foreach (var side in new DirectoryInfo(folder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc))
            try
            {
                if (JsonNode.Parse(File.ReadAllText(side.FullName)) is not JsonObject o || (string?)o["prompt"] != prompt || (string?)o["shots"] is not { } rel)
                    continue;
                var shots = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, rel)))!.AsArray()
                    .Select(s => new VideoShot((int)s!["seconds"]!, (string)s["prompt"]!, s["cut"]?.GetValue<bool>() == true, (string?)s["picture"], s["at"]?.GetValue<double>() ?? 0, (string?)s["before"] ?? "")).ToList();
                if (shots.Count >= least && shots.Sum(s => s.Seconds) == seconds && shots.All(s => s.Seconds >= shotMin))
                    return shots;
            }
            catch (Exception x) when (x is IOException or JsonException or InvalidOperationException or FormatException or NullReferenceException) { } // not a video's sidecar
        return null;
    }

    // A one-shot H3 video's rewritten prompt (VideoJob.Sent) from the newest sidecar of a video with this prompt and length, null without one.
    internal static string? SavedSent(string folder, string prompt, int seconds)
    {
        if (!Directory.Exists(folder))
            return null;
        foreach (var side in new DirectoryInfo(folder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc))
            try
            {
                if (JsonNode.Parse(File.ReadAllText(side.FullName)) is JsonObject o && (string?)o["prompt"] == prompt && (int?)o["seconds"] == seconds && o["shots"] is null
                    && (string?)o["sent"] is { Length: > 0 } sent)
                    return sent;
            }
            catch (Exception x) when (x is IOException or JsonException or InvalidOperationException or FormatException) { } // not a video's sidecar
        return null;
    }

    internal static void SelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException($"Video generation self-test: {what}");
        }
        var plans = Path.Combine(Path.GetTempPath(), "yl-saved-plan-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(plans, "a-shots"));
            File.WriteAllText(Path.Combine(plans, "a-shots", "shots.json"), """[{"seconds":5,"prompt":"one"},{"seconds":5,"prompt":"two"}]""");
            File.WriteAllText(Path.Combine(plans, "a.json"), """{"prompt":"a fox","seconds":10,"shots":"a-shots/shots.json"}""");
            File.WriteAllText(Path.Combine(plans, "b.json"), """{"prompt":"a fox","seconds":10}"""); // a one-shot video of it, newer
            Check(SavedPlan(plans, "a fox", 10, ShotMin) is [{ Prompt: "one" }, { Prompt: "two" }], "saved plan: the same prompt reuses its shots");
            Check(SavedPlan(plans, "a cat", 10, ShotMin) is null && SavedPlan(plans, "a fox", 12, ShotMin) is null && SavedPlan(plans, "a fox", 10, 6) is null,
                "saved plan: another prompt, duration or a longer shot minimum plans anew");
            File.WriteAllText(Path.Combine(plans, "c.json"), """{"prompt":"a hen","seconds":8,"sent":"integrated_multimodal_description: [Shot 1] a hen"}""");
            Check(SavedSent(plans, "a hen", 8) == "integrated_multimodal_description: [Shot 1] a hen" && SavedSent(plans, "a hen", 9) is null && SavedSent(plans, "a fox", 10) is null,
                "saved H3 prompt: a one-shot video of this prompt and length reuses its rewrite");
            // the chat's storyboard: its shots and stills, used first for that prompt and length; a cut shot's still feeds <Picture 2>
            var still = Path.Combine(plans, "boot.png");
            File.WriteAllBytes(still, [1]);
            SaveStoryboard(Path.Combine(plans, "storyboards"), "a duel", 10, [new(5, "one"), new(5, "two", Cut: true, Picture: still)]);
            Check(SavedPlan(Path.Combine(plans, "storyboards"), "a duel", 10, H3ShotMin) is [{ Cut: false, Picture: null }, { Prompt: "two", Cut: true } two] && two.Picture == still,
                "storyboard: saved and read back with its cut and still");
            Check(ShotStart(new(5, "two", true, still), true, "last.png") == still && ShotStart(new(5, "two", true, still), false, "last.png") == "last.png"
                && ShotStart(new(5, "two", false, still), true, "last.png") == "last.png" && ShotStart(new(5, "two", true, still + ".gone"), true, "last.png") == "last.png",
                "storyboard: a cut shot's still replaces the last frame only on H3's reference build, and only while it exists");
            SaveStoryboard(Path.Combine(plans, "storyboards"), "a joust", 10, [new(5, "one"), new(5, "two", true, still, 1.5, "far apart")]);
            Check(SavedPlan(Path.Combine(plans, "storyboards"), "a joust", 10, H3ShotMin) is [_, { At: 1.5, Before: "far apart" }], "storyboard: a still's place in its shot is kept");
            // a scene is kept with its storyboard, for the one-pass render; gone once one of its pictures is
            var end = Path.Combine(plans, "end.png");
            File.WriteAllBytes(end, [1]);
            SaveStoryboard(Path.Combine(plans, "one-pass"), "a hill", 10, [new(10, "one")], [new("the scene", [new("first", still, 0), new("cast1", still)], Seconds: 4, Most: 8), new("its end", [new("end", end, 10), new("shot2", still, 6.5, 0.5)], Seconds: 6, Most: 8),
                new("whole", [new("first", still, 0)], Seconds: 10, Most: 10)], "9:16");
            List<VideoScene>? Saved(int seconds, int most, string? first = null, string aspect = "9:16") => SavedScenes(Path.Combine(plans, "one-pass"), "a hill", seconds, most, new("a hill", "", first, seconds, 24, 1, aspect, 1.0));
            Check(Saved(10, 20) is [{ Prompt: "whole" }] && Saved(10, 10) is [{ Prompt: "whole" }] && Saved(10, 9)?.Count == 2 && Saved(10, 5)?.Count == 2, "scenes: the cut the card needs at the Quality picked now");
            SaveStoryboard(Path.Combine(plans, "own"), "a hill", 10, [new(10, "one")], [new("whole", [new("first", still, 0)], Seconds: 10, Most: 8)], @"C:\mine\first.png");
            Check(SavedScenes(Path.Combine(plans, "own"), "a hill", 10, 20, new("a hill", "", @"C:\mine\first.png", 10, 24, 1, "16:9", 1.0)) is not null, "a film from the user's own first frame is found by that frame, though the board keeps a copy of it");
            Check(Saved(10, 20, still) is not null && Saved(10, 20, end) is null && Saved(10, 20, null, "16:9") is null, "a film is used again only for its own first frame, or its shape");
            Check(SavedScenes(Path.Combine(plans, "one-pass"), "a hill", 10, 8) is [{ Prompt: "the scene", Seconds: 4, Pictures: [{ Name: "first", At: 0.0 }, { Name: "cast1", At: null }] },
                    { Seconds: 6, Pictures: [{ Name: "end", At: 10.0 }, { At: 6.5, Into: 0.5 }] } kept] && kept.Pictures[0].Path == end
                && SavedScenes(Path.Combine(plans, "one-pass"), "a hill", 12, 20) is null && SavedScenes(Path.Combine(plans, "storyboards"), "a joust", 10, 20) is null, "scene: saved and read back with its storyboard");
            Check(SavedPlan(Path.Combine(plans, "one-pass"), "a hill", 10, BoardShotMin, least: 1) is [{ Seconds: 10 }] && SavedPlan(Path.Combine(plans, "one-pass"), "a hill", 10, BoardShotMin) is null, "storyboard: one shot is a storyboard too");
            File.Delete(end);
            Check(SavedScenes(Path.Combine(plans, "one-pass"), "a hill", 10, 8) is null, "scene: none when one of its pictures is gone");
            var cutPrompt = "<Picture 2> is the first frame of [Shot 1].\n<Picture 2> ([Shot 1] first frame): fully_preserved - the shot begins from <Picture 2>.\n"
                + "The shot begins from <Picture 2>; <Picture 1> only shows how <Subject 1> looks. He lunges.";
            var placed = PlaceStill(cutPrompt, 1.5, "He stands far back.");
            var atFrame = FillWorkflow(LoadTemplate(), new("a fox", "", "still.png", 5, 24, 7, "16:9", 1.0, MiniMaxH3), "still.png", "p", uploadedReference: "first.png", openOnImage: true, stillAt: 1.5);
            Check(PlaceStill(cutPrompt, 0, "x") == cutPrompt && !placed.Contains("begins from") && placed.Contains("at 1.50 seconds") && placed.Contains("As the shot opens: He stands far back. The action")
                && (int)atFrame["h3:guide"]!["inputs"]!["frame_idx"]! == 36, "storyboard: a still placed in its shot moves its frame and says so in the prompt");
        }
        finally { Directory.Delete(plans, true); }
        Check(GenTime.Text(42.4) == "42s" && GenTime.Text(185) == "3m 05s" && GenTime.Text(3720) == "1h 02m", "took: 42s, 3m 05s, 1h 02m");
        var tookDir = Path.Combine(Path.GetTempPath(), "yl-took-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tookDir);
            var clip = Path.Combine(tookDir, "v.mp4");
            File.WriteAllText(Path.ChangeExtension(clip, ".json"), """{"prompt":"a fox"}""");
            GenTime.Stamp(clip, TimeSpan.FromSeconds(83.26));
            Check(GenTime.Read(clip) == 83.3 && (string?)JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(clip, ".json")))!["prompt"] == "a fox", "took: stamped beside the sidecar's own keys");
            Check(GenTime.Read(Path.Combine(tookDir, "none.mp4")) is null, "took: none without a sidecar");
        }
        finally { Directory.Delete(tookDir, true); }
        var t = LoadTemplate();
        Check(!t.ToJsonString().Contains("gemma4_e2b") && t["398:364"]!["inputs"]!["text"]!.ToJsonString() == """["398:376",0]""", "template: enhance branch gone");
        Check((string)t["398:376"]!["inputs"]!["value"]! == "" && (string)t["395"]!["inputs"]!["image"]! == "first-frame.png", "template: cleaned");
        var w = FillWorkflow(t, new("a fox runs", "blur", @"C:\x\f.png", 7, 30, 123, "16:9", 1.0), "up.png", "y-lai/v1");
        Check((string)w["398:376"]!["inputs"]!["value"]! == "a fox runs" && (string)w["398:373"]!["inputs"]!["text"]! == "blur" && (string)w["395"]!["inputs"]!["image"]! == "up.png", "fill: prompt, negative, image");
        Check((int)w["398:362"]!["inputs"]!["value"]! == 7 && (int)w["398:361"]!["inputs"]!["value"]! == 30 && (long)w["398:339"]!["inputs"]!["noise_seed"]! == 123, "fill: seconds, fps, seed");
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
        Check((double)hq["398:357"]!["inputs"]!["strength"]! == 1.0 && (int)hq["398:350"]!["inputs"]!["img_compression"]! == 8, "fill: frame strength, compression");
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
        string H3Band(double mp, int s) => VramBand(EstimateVramGb(mp, s, 60, MiniMaxH3), 15.92); // its fps is always 24
        Check(H3Band(1.0, 5) == "green" && H3Band(1.0, 10) == "amber" && H3Band(1.0, 15) == "red", "H3's vram estimate: 5 s fits, 10 s near the edge, 15 s runs out (measured at 1.0 MP)");
        Check(Band(1.0, 10) == "green" && Band(2.0, 10) != "red" && Band(2.0, 13) != "red" && Band(2.0, 15) == "red" && Band(1.5, 20) == "red", "vram estimate: the measured edge");
        Check(VramBand(10, 16) == "green" && VramBand(14.5, 16) == "amber" && VramBand(17, 16) == "red" && VramBand(10, 0) == "", "vram bands");
        Check(AspectSize("16:9") == (1920, 1080) && AspectSize("1:1") == (1080, 1080) && AspectSize("bad") == (1920, 1080), "aspects");
        Check(Models.Count == 4 && Models.Sum(m => m.Size) == 35931607668, "model list");
        var un = FillWorkflow(t, new("p", "", null, 5, 24, 1, "16:9", 1.0, Uncensored), null, "p");
        Check((string)un["398:384"]!["inputs"]!["unet_name"]! == UncensoredModels[0].Name && (string)un["398:387"]!["inputs"]!["clip_name"]! == UncensoredModels[1].Name &&
            (string)w["398:384"]!["inputs"]!["unet_name"]! == Models[0].Name && (string)w["398:387"]!["inputs"]!["clip_name"]! == Models[1].Name, "fill: the uncensored model and text encoder");
        // neither model needs the latent upscaler: both render in one stage
        Check(UncensoredModels.Count == 4 && UncensoredModels.Skip(2).SequenceEqual(Models.Skip(2)) && ModelsFor("") == Models && MissingModels([], Uncensored).SequenceEqual(UncensoredModels), "uncensored model list");
        // each model's own schedule, both in one full-size stage: the official distill with euler_ancestral and its sigmas; the merge with
        // euler on the simple scheduler at 8 steps, as its model card's example
        static bool Linked(JsonObject g) => g.All(n => n.Value!["inputs"]!.AsObject().All(i => i.Value is not JsonArray { Count: 2 } l || l[0] is not JsonValue v || v.TryGetValue<string>(out var id) is false || g.ContainsKey(id)));
        Check((string)w["398:352"]!["inputs"]!["sampler_name"]! == "euler_ancestral" && w["398:397"]!["class_type"]!.GetValue<string>() == "ManualSigmas" && Stage2Nodes.All(n => !w.ContainsKey(n)) &&
            w["398:369"]!["inputs"]!["av_latent"]!.ToJsonString() == """["398:344",0]""" && (string)w["398:353"]!["inputs"]!["expression"]! == "a" && (string)w["398:355"]!["inputs"]!["expression"]! == "a" && Linked(w), "fill: the official schedule, one full-size stage");
        Check((string)un["398:352"]!["inputs"]!["sampler_name"]! == "euler" && un["398:397"]!["class_type"]!.GetValue<string>() == "BasicScheduler" &&
            (string)un["398:397"]!["inputs"]!["scheduler"]! == "simple" && (int)un["398:397"]!["inputs"]!["steps"]! == 8 && (double)un["398:397"]!["inputs"]!["denoise"]! == 1 &&
            un["398:397"]!["inputs"]!["model"]!.ToJsonString() == """["398:384",0]""" && un["398:369"]!["inputs"]!["av_latent"]!.ToJsonString() == """["398:344",0]""" &&
            (string)un["398:353"]!["inputs"]!["expression"]! == "a" && (string)un["398:355"]!["inputs"]!["expression"]! == "a" &&
            Stage2Nodes.All(n => !un.ContainsKey(n)) && Linked(un), "fill: the merge's schedule, one stage");
        Check(Linked(FillWorkflow(t, new("p", "", null, 5, 24, 1, "16:9", 1.0, Uncensored), null, "p", lastFrame: true)), "fill: the merge with a last frame");
        // MiniMax H3: its own graph (24 fps, frames on the 17k + 5 grid), Fast with a 4-step turbo LoRA, Ultra 20 steps without; its only encoder Qwen3-VL
        var h3 = FillWorkflow(t, new("a fox", "blur", null, 5, 30, 7, "16:9", 1.0, MiniMaxH3), null, "p", lastFrame: true);
        var h3i = h3["h3:i2v"]!["inputs"]!;
        Check(Linked(h3) && (string)h3["398:376"]!["inputs"]!["value"]! == "a fox" && (int)h3i["length"]! == 124 && (int)h3["398:361"]!["inputs"]!["value"]! == 24
            && (int)h3i["width"]! == 1344 && (int)h3i["height"]! == 768 && h3i["first_frame"] is null && (string)h3["h3:lora"]!["inputs"]!["lora_name"]! == H3Models[5].Name && (int)h3["h3:sigmas"]!["inputs"]!["steps"]! == 4
            && (long)h3["398:339"]!["inputs"]!["noise_seed"]! == 7 && (int)h3["yl:last"]!["inputs"]!["batch_index"]! == 123 && !h3.ContainsKey("398:373"), "fill: MiniMax H3, text to video, Fast");
        var h3q = FillWorkflow(t, new("a fox", "", "f.png", 10, 24, 7, "16:9", 1.0, MiniMaxH3, Mode: "ultra"), "f.png", "p");
        Check(Linked(h3q) && !h3q.ContainsKey("h3:lora") && (int)h3q["h3:sigmas"]!["inputs"]!["steps"]! == 20 && h3q["h3:i2v"]!["inputs"]!["first_frame"]!.ToJsonString() == """["413:409",0]"""
            && (int)h3q["h3:i2v"]!["inputs"]!["length"]! == 243 && H3Frames(1) == 39 && H3Frames(15) == 362, "fill: MiniMax H3, image to video, Ultra");
        var h3r = FillWorkflow(t, new("a fox", "", "r.png", 5, 24, 7, "16:9", 1.0, MiniMaxH3), "r.png", "p", lastFrame: true, uploadedReference: "r.png"); // the first shot: pinned
        var h3ri = h3r["h3:i2v"]!["inputs"]!;
        Check(Linked(h3r) && (string)h3r["h3:i2v"]!["class_type"]! == "MiniMaxH3ReferenceToVideo" && h3ri["first_frame"] is null
            && h3ri["ref_images.ref_image_0"]!.ToJsonString() == """["h3:ref",0]""" && (string)h3r["h3:ref"]!["inputs"]!["image"]! == "r.png"
            && h3r["h3:guide"]!["inputs"]!["image"]!.ToJsonString() == """["413:409",0]""" && (int)h3r["h3:guide"]!["inputs"]!["frame_idx"]! == 0
            && h3r["h3:guider"]!["inputs"]!["conditioning"]!.ToJsonString() == """["h3:guide",0]""" && h3r["398:344"]!["inputs"]!["latent_image"]!.ToJsonString() == """["h3:i2v",1]"""
            && (string)h3r["398:384"]!["inputs"]!["unet_name"]! == H3RefModels[0].Name && (string)h3r["h3:lora"]!["inputs"]!["lora_name"]! == H3RefModels[1].Name
            && (int)h3r["h3:sigmas"]!["inputs"]!["steps"]! == 4 && ((string)h3r["398:376"]!["inputs"]!["value"]!).StartsWith(RefPrompt) && !((string)h3r["398:376"]!["inputs"]!["value"]!).Contains(PoseLine) && ((string)h3r["398:376"]!["inputs"]!["value"]!).EndsWith("a fox")
            && !FillWorkflow(t, new("a fox", "", null, 5, 24, 7, "16:9", 1.0, MiniMaxH3), null, "p", uploadedReference: "r.png").ContainsKey("h3:ref"), "fill: MiniMax H3, a shot with the reference build");
        var h3o = FillWorkflow(t, new("a fox", "", "last.png", 5, 24, 7, "16:9", 1.0, MiniMaxH3), "last.png", "p", lastFrame: true, uploadedReference: "first.png",
            uploadedOverlap: "shot1.mp4", overlapFrom: 124);
        var h3og = h3o["h3:guide"]!["inputs"]!;
        Check(Linked(h3o) && (string)h3o["h3:prev"]!["inputs"]!["file"]! == "shot1.mp4" && (int)h3o["h3:tail"]!["inputs"]!["batch_index"]! == 102
            && (int)h3o["h3:tail"]!["inputs"]!["length"]! == 22 && h3og["image"]!.ToJsonString() == """["h3:tailsized",0]""" && h3og["audio"]!.ToJsonString() == """["h3:tailaudio",0]"""
            && h3o["h3:tailaudio"]!["inputs"]!["audio"]!.ToJsonString() == """["h3:prevparts",1]""" && (int)h3o["h3:i2v"]!["inputs"]!["length"]! == 141
            && (int)h3o["yl:last"]!["inputs"]!["batch_index"]! == 140 && h3o["h3:i2v"]!["inputs"]!["ref_images.ref_image_1"] is null
            && h3o["h3:guider"]!["inputs"]!["conditioning"]!.ToJsonString() == """["h3:guide",0]""" && (string)h3o["398:376"]!["inputs"]!["value"]! == RefPrompt + PoseLine + "a fox",
            "fill: MiniMax H3, an overlapping shot: the last shot's last 22 frames and their sound at frame 0, 17 frames longer");
        var h3c = FillWorkflow(t, new("a fox", "", "last.png", 5, 24, 7, "16:9", 1.0, MiniMaxH3), "last.png", "p", uploadedReference: "first.png");
        var h3ci = h3c["h3:i2v"]!["inputs"]!;
        Check(Linked(h3c) && !h3c.ContainsKey("h3:guide") && h3ci["ref_images.ref_image_1"]!.ToJsonString() == """["413:409",0]""" && h3ci["first_frame"] is null
            && h3c["h3:guider"]!["inputs"]!["conditioning"]!.ToJsonString() == """["h3:i2v",0]""" && (string)h3c["398:376"]!["inputs"]!["value"]! == RefPrompt + PoseLine + ContinuePrompt + "a fox",
            "fill: MiniMax H3, a later shot: the last frame as <Picture 2>, not pinned");
        var h3still = FillWorkflow(t, new("a fox", "", "still.png", 5, 24, 7, "16:9", 1.0, MiniMaxH3), "still.png", "p", uploadedReference: "first.png", openOnImage: true);
        Check(Linked(h3still) && h3still["h3:i2v"]!["inputs"]!["ref_images.ref_image_1"]!.ToJsonString() == """["413:409",0]"""
            && h3still["h3:guide"]?["inputs"]!["image"]!.ToJsonString() == """["413:409",0]""" && (int)h3still["h3:guide"]!["inputs"]!["frame_idx"]! == 0
            && h3still["h3:guider"]!["inputs"]!["conditioning"]!.ToJsonString() == """["h3:guide",0]""" && (string)h3still["398:376"]!["inputs"]!["value"]! == RefPrompt + "a fox",
            "fill: MiniMax H3, a storyboard cut opens on its still");
        // a storyboard in one pass: every picture a reference (nine at most) and pinned on its cut, the ending on the last frame
        VideoScene Scene(int shots) => new("", [new("first", "f.png", 0), new("cast1", "c.png"), .. Enumerable.Range(2, shots - 1).Select(k => new ScenePicture($"shot{k}", $"s{k}.png", (k - 1) * 2)), new("end", "e.png", 20)], 960, 544);
        var h3p = FillWorkflow(t, new("idea", "", "f.png", 20, 24, 7, "16:9", 1.0, MiniMaxH3, Mode: "quality", Sent: "the scene", Scene: Scene(9)), null, "p");
        var h3pi = h3p["h3:i2v"]!["inputs"]!.AsObject();
        var guides = h3p.Where(n => (string)n.Value!["class_type"]! == "MiniMaxH3AddGuide").Select(n => n.Value!["inputs"]!).ToList();
        Check(Linked(h3p) && h3p.Count(n => (string)n.Value!["class_type"]! == "LoadImage") == 11 && h3pi.ContainsKey("ref_images.ref_image_8") && !h3pi.ContainsKey("ref_images.ref_image_9") && !h3pi.ContainsKey("first_frame")
            && (int)h3pi["width"]! == 960 && (int)h3pi["height"]! == 544 && (int)h3pi["length"]! == 481 && (string)h3p["398:376"]!["inputs"]!["value"]! == "the scene"
            && (string)h3p["398:384"]!["inputs"]!["unet_name"]! == H3RefModels[0].Name && (string)h3p["h3:lora"]!["inputs"]!["lora_name"]! == H3RefModels[1].Name && (int)h3p["h3:sigmas"]!["inputs"]!["steps"]! == 12,
            "scene: eleven pictures loaded, nine of them references, the reference build at the picked size");
        Check(guides.Select(g => (int)g["frame_idx"]!).SequenceEqual([0, 48, 96, 144, 192, 240, 288, 336, 384, 480]) && guides[0]["positive"]!.ToJsonString() == """["h3:i2v",0]"""
            && guides.Skip(1).Select((g, i) => g["positive"]!.ToJsonString() == $"[\"h3:pin{i}\",0]").All(x => x) && h3p["h3:guider"]!["inputs"]!["conditioning"]!.ToJsonString() == """["h3:pin9",0]"""
            && guides[1]["image"]!.ToJsonString() == """["h3:pic2",0]""", "scene: each picture but the crop pinned in a chain inside the clip, the ending on the last frame");
        const string scenePrompt = "<Subject 1> is a fox in <Picture cast1>: red.\n<Subject 2> is a hen in <Picture cast2>: white.\n<Picture shot2> is the first frame of [Shot 2].\n\n"
            + "<Picture shot2> ([Shot 2] first frame): fully_preserved - the composition, poses and light of <Picture shot2> are kept at that moment.\n\n"
            + "[Shot 2] At 00:06.000, the shot cuts to a hill. The shot begins from <Picture shot2>. He runs. The shot ends on <Picture end>.";
        var numbered = ScenePrompt(new(scenePrompt, [new("first", "f", 0), new("cast1", "c"), new("shot2", "s", 6), new("end", "e", 10)]));
        Check(numbered == scenePrompt.Replace("<Picture cast1>", "<Picture 2>").Replace("<Picture cast2>", "<Picture 1>").Replace("<Picture shot2>", "<Picture 3>").Replace("<Picture end>", "<Picture 4>"),
            "scene prompt: pictures numbered as they are sent, a character without a crop from the first frame: " + numbered);
        var later = ScenePrompt(new(scenePrompt, [new("first", "f", 0), new("cast1", "c"), new("shot2", "s", 7.5, 1.5), new("end", "e", 10)]));
        Check(later.Contains("<Picture 3> is the frame at 7.50 seconds, in [Shot 2].") && later.Contains("<Picture 3> ([Shot 2] at 7.50 seconds): fully_preserved") && !later.Contains("begins from")
            && later.Contains("The shot opens a moment before <Picture 3>, runs into it, is exactly there at 7.50 seconds, and carries on. He runs."), "scene prompt: a picture moved into its shot: " + later);
        var ten = ScenePrompt(new(scenePrompt, [.. Enumerable.Range(0, 9).Select(i => new ScenePicture("x" + i, "x")), new("shot2", "s", 6), new("end", "e", 10)]));
        Check(!Regex.IsMatch(ten, "<Picture (?!1>)") && ten.EndsWith("the shot cuts to a hill. He runs.") && ten.Split('\n').Count(l => l.Length > 0) == 3, "scene prompt: a tenth picture is pinned, not named: " + ten);
        Check(SceneSize(1280, 720, 0.51) == (960, 544) && SceneSize(1280, 720, 1.0) == (1344, 768) && SceneSize(720, 1280, 1.0) == (768, 1344), "scene size: sides of 32, never over the megapixels");
        Check(ScenePartSeconds(0.5, 15.92) == 20 && ScenePartSeconds(1.0, 15.92) is 12 or 13 && ScenePartSeconds(2.0, 15.92) == 8 && ScenePartSeconds(1.0, 0) == 20,
            "scene parts: a finer picture is filmed in shorter parts: " + ScenePartSeconds(1.0, 15.92));
        var film = new VideoGenSettings { Model = MiniMaxH3, UsePlanner = true, SplitShots = true, Megapixels = 1.0 };
        Check(VramPlan(film, 20, 24, 15.92) is { Megapixels: 1.0, Note: " · in 2 parts" } whole && VramBand(whole.Gb, 15.92) != "red", "a film's estimate: its parts " + VramPlan(film, 20, 24, 15.92));
        film.UsePlanner = false;
        Check(VramPlan(film, 20, 24, 15.92).Note == " · per shot", "without a planner: a shot at a time");
        Check(FitMegapixels(1.0, 20, 15.92) is >= 0.5 and <= 0.52 && FitMegapixels(1.0, 10, 15.92) == 1.0 && FitMegapixels(1.0, 20, 0) == 1.0 && FitMegapixels(0.4, 20, 15.92) == 0.4 && FitMegapixels(2, 20, 8) == MinMegapixels,
            "scene size: the picked quality, lowered to what the card holds (measured: 0.5 MP for 20 s and 1.0 for 10 s on 16 GB)");
        var claude = ClaudeCode.ReadModels("""{"type":"control_response","response":{"response":{"models":[{"value":"default","description":"Use the default"},{"value":"opus","displayName":"Opus","description":"Opus 5.5 · Best","supportedEffortLevels":["low","max"]},{"value":"haiku","displayName":"Haiku","description":""}]}}}""");
        Check(claude.Select(m => $"{m.Id}|{m.Name}|{string.Join(",", m.Efforts)}").SequenceEqual(["opus|Opus 5.5|low,max", "haiku|Haiku|"])
            && ClaudeCode.ReadModels("""{"type":"system"}""").Count == 0, "claude: the writer lists' models come from Claude Code's initialize answer");
        var newer = ClaudeCode.WithNewer(claude);
        Check(newer.Select(m => m.Id).SequenceEqual(["opus", "haiku", "claude-opus-5-6", "claude-sonnet-5-6"]) && newer[2].Name == "Opus 5.6"
            && ClaudeCode.WithNewer(newer).Count == 4, "claude: Opus 5.6 and Sonnet 5.6 follow the account's models, once");
        Check(JoinOverlaps([new(5, "a"), new(5, "b", Cut: true), new(5, "c")], true).SequenceEqual([0, H3OverlapFrames]) && JoinOverlaps([new(5, "a"), new(5, "b", Cut: true)], false).SequenceEqual([1]),
            "join: a cut drops nothing, an overlapping shot its overlap, a chained shot its first frame");
        var h3f = FillWorkflow(t, new("subject_definitions:\n<Subject 1> is a fox", "", "f.png", 5, 24, 7, "16:9", 1.0, MiniMaxH3), "f.png", "p", uploadedReference: "r.png");
        var h3s = FillWorkflow(t, new("a fox", "", "f.png", 5, 24, 7, "16:9", 1.0, MiniMaxH3, Sent: "For the target video, a fox"), "f.png", "p");
        Check((string)h3f["398:376"]!["inputs"]!["value"]! == "subject_definitions:\n<Subject 1> is a fox" && (string)h3s["398:376"]!["inputs"]!["value"]! == "For the target video, a fox",
            "fill: MiniMax H3, a planned shot in H3's format goes as it is; a one-shot video sends its rewrite");
        var h3b = FillWorkflow(t, new("a fox", "", null, 5, 24, 7, "16:9", 1.0, MiniMaxH3, Mode: "balanced"), null, "p");
        var h3rb = FillWorkflow(t, new("a fox", "", "r.png", 5, 24, 7, "16:9", 1.0, MiniMaxH3, Mode: "balanced"), "r.png", "p", uploadedReference: "r.png");
        var h3q12 = FillWorkflow(t, new("a fox", "", null, 5, 24, 7, "16:9", 1.0, MiniMaxH3, Mode: "quality"), null, "p");
        Check((int)h3q12["h3:sigmas"]!["inputs"]!["steps"]! == 12 && (string)h3q12["h3:lora"]!["inputs"]!["lora_name"]! == H3Models[4].Name
            && H3Steps("ultra", true) == (null, 20) && H3Steps("quality", true) == (H3RefModels[1].Name, 12) && ModeKnobs("ultra") == (QualityStrength, QualityCompression),
            "fill: MiniMax H3, Quality: the 8-step LoRA at 12 steps (the reference build its own 4-step one); Ultra 20 without it, on both builds");
        Check((int)h3b["h3:sigmas"]!["inputs"]!["steps"]! == 8 && (string)h3b["h3:lora"]!["inputs"]!["lora_name"]! == H3Models[4].Name
            && (int)h3rb["h3:sigmas"]!["inputs"]!["steps"]! == 8 && (string)h3rb["h3:lora"]!["inputs"]!["lora_name"]! == H3RefModels[1].Name
            && ModeKnobs("balanced") == (BalancedStrength, BalancedCompression) && ModeOf("nope") == "fast" && ModeKnobs("quality") == (QualityStrength, QualityCompression)
            && H3StepsText("balanced") == "Turbo LoRA · 8 steps" && H3StepsText("ultra") == "20 steps" && H3StepsText("fast") == "Turbo LoRA · 4 steps", "fill: MiniMax H3, Balanced: 8 steps, the 8-step LoRA (the reference build its own 4-step one)");
        Check(ModelsFor(MiniMaxH3, "", shots: true).Count == 8 && ModelsFor(MiniMaxH3, "", shots: true).Skip(6).SequenceEqual(H3RefModels) && ModelsFor("", "", shots: true) == Models
            && MissingModels([], MiniMaxH3, "", shots: true).Count == 8, "MiniMax H3: split shots list its reference build; LTX's lists are unchanged");
        Check(ModelsFor(MiniMaxH3, Models[1].Name)[1] == H3Models[1] && EncoderLabels(MiniMaxH3).SequenceEqual(["Qwen3-VL 32B (MiniMax H3) (recommended)"])
            && ModelsFor(MiniMaxH3).Count == 6 && ModelIndex(MiniMaxH3) == 2 && ModelId(2) == MiniMaxH3 && ModelIndex("nope") == 0, "MiniMax H3: its files, its own encoder only, its picker index");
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
            Check(MissingModels([root]).Count == 3 && MissingModels([root]).All(m => m.Name != audio.Name), "missing models: an exact size counts");
            var moved = Path.Combine(dir, audio.Name); // a model moved to another drive, a link left in its place
            File.Move(file, moved);
            try { File.CreateSymbolicLink(file, moved); } catch (IOException) { File.Move(moved, file); } catch (UnauthorizedAccessException) { File.Move(moved, file); } // no link rights: skip
            Check(MissingModels([root]).Count == 3, "missing models: a link counts its target's size");
            if (File.Exists(moved)) { File.Delete(file); File.Move(moved, file); }
            using (var fs = File.OpenWrite(file)) fs.SetLength(audio.Size - 1);
            Check(MissingModels([root]).Count == 4 && MissingModels([]).Count == 4, "missing models: a wrong size does not");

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
        Check(ModelPathsYaml(@"D:\models").Contains(@"base_path: D:\models") && ModelPathsYaml(@"D:\models").Contains("diffusion_models: diffusion_models"), "model paths yaml");
        var line = ChatResult(new("a fox", "", null, 10, 24, 5, "16:9", 1.0), 1344, 768, @"C:\v\a.mp4");
        Check(line.StartsWith("Video generated and shown to the user.") && ResultVideo(line) == @"C:\v\a.mp4" && ResultVideo("hello") is null, "chat result line");
    }
}

// How long a picture or a video took to make, from its server starting (or, on a server already up, its job starting) to its
// file saved: "took" in its <name>.json, in seconds, shown at the lower left of its gallery thumbnail.
internal static class GenTime
{
    internal static void Stamp(string media, TimeSpan took)
    {
        var side = Path.ChangeExtension(media, ".json");
        try
        {
            var o = File.Exists(side) ? JsonNode.Parse(File.ReadAllText(side)) as JsonObject ?? [] : [];
            o["took"] = Math.Round(took.TotalSeconds, 1);
            File.WriteAllText(side, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException) { } // the time is extra: the file stands without it
    }

    internal static double? Read(string media)
    {
        try { return JsonNode.Parse(File.ReadAllText(Path.ChangeExtension(media, ".json")))?["took"]?.GetValue<double>(); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException) { return null; }
    }

    // 42s, 3m 05s, 1h 02m
    internal static string Text(double seconds)
    {
        var s = (int)Math.Round(seconds);
        return s < 60 ? $"{s}s" : s < 3600 ? $"{s / 60}m {s % 60:00}s" : $"{s / 3600}h {s % 3600 / 60:00}m";
    }
}
