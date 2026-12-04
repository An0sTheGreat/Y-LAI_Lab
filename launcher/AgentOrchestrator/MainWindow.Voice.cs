using System.IO;

namespace AgentOrchestrator;

// The speech and voice models' downloads (SpeechModels, TtsModels, the Chatterbox runtime: only when the web tab asks) and their
// statuses, pushed to the Text to Speech tab.
public partial class MainWindow
{
    private CancellationTokenSource? _speechDownload; // the downloads in progress; Cancel, or the app closing, stops them
    private readonly Dictionary<TtsModel, CancellationTokenSource?> _ttsDownloads = new();

    private void InitVoice()
    {
        TtsModels.Chosen = _settings.Tts.Model;
        RefreshVoiceStatus();
    }

    private void RefreshVoiceStatus()
    {
        PushReading(); // enabled follows the voice model
        PushDictation();
        PushKokoro("kokoro.changed");
        PushChatterbox("cb.changed");
    }

    // A Kokoro build's status (the web tab's kokoro.builds) when it is not downloading.
    private static string KokoroStatus(TtsModel model, TtsModel active, TtsModel chosen) =>
        model.Ready ? (model == active ? "Ready · reading" : "Downloaded")
        : model != chosen || !active.Ready ? "Not downloaded"
        : model == TtsModels.Full ? "Full quality not downloaded — Download for clearer voices"
        : $"{model.Label} not downloaded — {active.Label} reads meanwhile";

    private CancellationTokenSource? _chatterboxInstall;
    // The uninstall once confirmed in the web tab's Voices.
    internal Action? _cbUninstall;   // --tts-smoke: stands in for ChatterboxRuntime.Uninstall
    private bool _cbUninstalling;    // cb.install and cb.uninstall are refused meanwhile

    private async Task UninstallChatterboxNow()
    {
        StopSpeaking();
        StudioStop();
        _cbUninstalling = true;
        PushChatterbox("cb.changed");
        try { await Task.Run(_cbUninstall ?? ChatterboxRuntime.Uninstall); } // unloads first; deleting gigabytes stays off the UI thread
        finally { _cbUninstalling = false; }
        Log("Chatterbox removed");
        RefreshVoiceStatus();
    }

    // Chatterbox's status (the web tab's cb.state) when it is not installing.
    private static string ChatterboxStatus()
    {
        var failure = ChatterboxRuntime.Ready ? Chatterbox.Failure : null;
        return failure is not null ? $"Couldn't start: {failure.TrimEnd('.')} — Kokoro reads meanwhile"
            : ChatterboxRuntime.Ready ? "Installed · " + (Chatterbox.Provider is { } where ? $"runs on {where}" : "loads when a voice reads")
            : $"Not installed · {ChatterboxRuntime.DownloadBytes / (double)(1L << 30):0.0} GB download";
    }

    // Reading stops first; the engines reload for the new build on the next sentence (TtsEngine.Synthesize). Nothing is read on its own.
    private void ChooseTtsModel(TtsModel model)
    {
        if (_settings.Tts.Model == model.Key)
            return;
        StopSpeaking();
        _settings.Tts.Model = TtsModels.Chosen = model.Key;
        _settings.Save();
        RefreshVoiceStatus();
    }

    private string DeleteNote(TtsModel model) =>
        model == TtsModels.Active ? $" Nothing reads aloud until {TtsModels.Find(_settings.Tts.Model).Label} is downloaded." : "";

    // The delete once confirmed in the web tab's Voices: null, or why it failed (also logged).
    private string? DeleteTtsModelNow(TtsModel model)
    {
        string? failed = null;
        StopSpeaking();
        StudioStop();
        TtsEngine.Release();
        try
        {
            Directory.Delete(model.Folder, recursive: true);
            Log($"The {model.Label} voice model deleted from {model.Folder}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log($"Deleting the {model.Label} voice model failed: {exception.Message}");
            failed = "Could not delete the voice model: " + exception.Message;
        }
        RefreshVoiceStatus();
        return failed;
    }

    // Download, or Cancel while downloading; the caller pushes the progress to the web tab. Ready and a failure are toasts too (the
    // only signal with the tab closed); the files already fetched stay (the next Download resumes), and a half-finished one never counts as ready.
    private async void ModelDownload(string what, Func<CancellationToken, Task> download, string folder, Func<CancellationTokenSource?> running,
        Action<CancellationTokenSource?> setRunning)
    {
        if (running() is { } current)
        {
            current.Cancel();
            return;
        }
        using var cancel = new CancellationTokenSource();
        setRunning(cancel);
        try
        {
            await download(cancel.Token);
            Log($"The {what} downloaded into {folder}");
            Toast(char.ToUpper(what[0]) + what[1..] + " ready");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { } // Cancel, or the app is closing
        catch (Exception exception)
        {
            Log($"The {what} download failed: {exception.Message}");
            Toast(char.ToUpper(what[0]) + what[1..] + " download failed", "#FF667A");
        }
        finally
        {
            setRunning(null);
            RefreshVoiceStatus();
        }
    }

}
