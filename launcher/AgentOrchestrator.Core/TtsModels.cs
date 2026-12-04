namespace AgentOrchestrator;

// Kokoro-82M v1.0 (multi-language) for sherpa-onnx in <DataRoot>\speech, downloaded only from the Text to Speech tab (Voices), in two builds:
// Full quality (fp32, the default) and Compact (int8, a third of the size; it sounds tinnier, with a high-pitched edge). Each
// from Hugging Face at a pinned revision (https://huggingface.co/<repo>/resolve/<revision>/<file>), by HubDownloader into
// speech\<repo name>\. Checked 2026-11-26: csukuangfj/kokoro-multi-lang-v1_0 at f7b96bb6bef5c5da4d3aa4f4e0498fbbf62dc78b and
// csukuangfj/kokoro-int8-multi-lang-v1_0 at 57adb37fc0e8d4bd430cfc1b8f8c2294945b9af2 (the same voices.bin, tokens and
// lexicons). Only the files sherpa-onnx 2.0.3 reads: it no longer uses espeak-ng (espeak-ng-data and dict\ are ignored), the
// language comes from the lexicons, and words missing from them are skipped (SpeechText turns digits into words). The zh rule
// FSTs are left out: they would rewrite every number and date into Chinese, under English voices too.
internal sealed class TtsModel(string key, string label, string repo, string revision, string modelName, HubDownloadFile[] files)
{
    public string Key => key;     // TtsSettings.Model
    public string Label => label;
    public string ModelName => modelName;
    public string Folder => Path.Combine(SpeechModels.Folder, repo.Split('/')[1]);
    public string File(string name) => Path.Combine(Folder, name);

    // Every file present with its expected size: a half-finished download (.incomplete, or a short file) never counts.
    public bool Ready => files.All(f => new FileInfo(File(f.Name)) is { Exists: true } info && info.Length == f.Size);
    public long DownloadBytes => files.Sum(f => f.Size);
    internal IEnumerable<HubDownloadFile> Files => files;

    public async Task DownloadAsync(IProgress<(long done, long total)> progress, CancellationToken ct)
    {
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan }; // HubDownloader follows the hub's redirects itself
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AgentOrchestrator");
        Directory.CreateDirectory(SpeechModels.Folder);
        await new HubDownloader(http, SpeechModels.Folder, HubLayout.Flat).DownloadAsync(repo, revision, files,
            new Relay<HubProgress>(p => progress.Report((p.DoneBytes, DownloadBytes))), ct);
        if (!Ready)
            throw new InvalidDataException("The voice model files are incomplete after the download");
    }
}

internal static class TtsModels
{
    private static HubDownloadFile[] Common => [new("voices.bin", 28_200_960), new("tokens.txt", 687), new("lexicon-us-en.txt", 5_956_885), new("lexicon-zh.txt", 2_365_182)];
    public static readonly TtsModel Full = new("full", "Full quality", "csukuangfj/kokoro-multi-lang-v1_0", "f7b96bb6bef5c5da4d3aa4f4e0498fbbf62dc78b",
        "model.onnx", [new("model.onnx", 325_560_556), .. Common]);
    public static readonly TtsModel Compact = new("compact", "Compact", "csukuangfj/kokoro-int8-multi-lang-v1_0", "57adb37fc0e8d4bd430cfc1b8f8c2294945b9af2",
        "model.int8.onnx", [new("model.int8.onnx", 114_202_993), .. Common]);
    public static readonly TtsModel[] All = [Full, Compact];

    // TtsSettings.Model, set by the window (and --speech-say); an unknown key is Full.
    public static string Chosen { get; set; } = Full.Key;
    public static TtsModel Find(string key) => All.FirstOrDefault(m => m.Key == key) ?? Full;

    // The model that reads: the chosen one when downloaded, else another that is (an int8-only install keeps reading on Compact
    // until Full is downloaded), else the chosen one (not Ready).
    public static TtsModel Active => Find(Chosen) is { Ready: false } && All.FirstOrDefault(m => m.Ready) is { } other ? other : Find(Chosen);
    public static bool Ready => Active.Ready;
    public static string ModelFile(string name) => Active.File(name);
}
