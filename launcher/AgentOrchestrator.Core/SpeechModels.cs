namespace AgentOrchestrator;

// The speech models in <DataRoot>\speech, downloaded only from the Text to Speech tab, Dictation (nothing downloads on its own). Checked 2026-11-26:
//  - Parakeet TDT 0.6B v2 int8 (English), Hugging Face csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8 at revision
//    84b478d541cdbf0c296a7ab5f1e20a6f8f998114: encoder.int8.onnx 652,282,309 B, decoder.int8.onnx 7,257,753 B,
//    joiner.int8.onnx 1,739,080 B, tokens.txt 9,384 B (https://huggingface.co/<repo>/resolve/<revision>/<file>), fetched by
//    HubDownloader (resumable .incomplete files, renamed when the size matches) into speech\<repo name>\.
//  - Silero VAD, the sherpa-onnx release https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx,
//    643,854 B, into speech\silero_vad.onnx (through .incomplete, renamed when the size matches).
internal static class SpeechModels
{
    private const string Repo = "csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8", Revision = "84b478d541cdbf0c296a7ab5f1e20a6f8f998114";
    private const string VadUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx";
    internal const long VadSize = 643_854;
    private static readonly HubDownloadFile[] Parakeet =
        [new("encoder.int8.onnx", 652_282_309), new("decoder.int8.onnx", 7_257_753), new("joiner.int8.onnx", 1_739_080), new("tokens.txt", 9_384)];

    public static string Folder => Path.Combine(AppSettings.DataRoot, "speech");
    public static string ModelFile(string name) => Path.Combine(Folder, Repo.Split('/')[1], name);
    public static string VadFile => Path.Combine(Folder, "silero_vad.onnx");

    private static IEnumerable<(string Path, long Size)> Files => Parakeet.Select(f => (ModelFile(f.Name), f.Size)).Append((VadFile, VadSize));

    // Every file present with its expected size: a half-finished download (.incomplete, or a short file) never counts.
    public static bool Ready => Files.All(f => new FileInfo(f.Path) is { Exists: true } info && info.Length == f.Size);
    public static long DownloadBytes => Files.Sum(f => f.Size);

    // ponytail: silero (0.6 MB) is one plain GET without resume or retry; the 650 MB Parakeet files get HubDownloader's.
    public static async Task DownloadAsync(IProgress<(long done, long total)> progress, CancellationToken ct)
    {
        var total = DownloadBytes;
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan }; // HubDownloader follows the hub's redirects itself
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AgentOrchestrator");
        Directory.CreateDirectory(Folder);
        if (new FileInfo(VadFile) is not { Exists: true, Length: VadSize })
        {
            using var github = new HttpClient { Timeout = TimeSpan.FromMinutes(2) }; // GitHub's release asset redirects to its CDN
            github.DefaultRequestHeaders.UserAgent.ParseAdd("AgentOrchestrator");
            var bytes = await github.GetByteArrayAsync(VadUrl, ct);
            if (bytes.Length != VadSize)
                throw new InvalidDataException($"silero_vad.onnx is {bytes.Length} bytes, expected {VadSize}");
            await File.WriteAllBytesAsync(VadFile + ".incomplete", bytes, ct);
            File.Move(VadFile + ".incomplete", VadFile, overwrite: true);
        }
        progress.Report((VadSize, total));
        await new HubDownloader(http, Folder, HubLayout.Flat).DownloadAsync(Repo, Revision, Parakeet, new Relay<HubProgress>(p => progress.Report((VadSize + p.DoneBytes, total))), ct);
        if (!Ready)
            throw new InvalidDataException("The speech model files are incomplete after the download");
    }

}
