using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using NAudio.Wave;

namespace AgentOrchestrator;

// A Chatterbox voice's reference clip: 24 kHz mono, the chosen 5–20 s with the silence at its ends trimmed, loudness-normalised;
// and the name rules (unique case-insensitively across Kokoro built-ins, blends and Chatterbox voices, "Default" built in).
internal static class ClipTools
{
    public const int Rate = Chatterbox.Rate;
    public const double MinSeconds = 5, MaxSeconds = 20;
    private const int Window = Rate / 20;  // 50 ms
    private const double Sound = 0.01;     // a window with an RMS of -40 dBFS or more has sound in it
    private const double Target = 0.1;     // -20 dBFS RMS after normalising

    // Any audio file NAudio reads (WAV, MP3, M4A, FLAC: Media Foundation) as 24 kHz mono, the channels averaged. Throws when unreadable.
    public static float[] Load(string path)
    {
        using var reader = new AudioFileReader(path);
        var (rate, channels) = (reader.WaveFormat.SampleRate, reader.WaveFormat.Channels);
        var mono = new List<float>();
        var buffer = new float[rate * channels];
        for (int read; (read = reader.Read(buffer, 0, buffer.Length)) > 0 && mono.Count < rate * 600;) // ponytail: the first 10 minutes; trim a longer file first
            for (var i = 0; i + channels <= read; i += channels)
            {
                float sum = 0;
                for (var c = 0; c < channels; c++)
                    sum += buffer[i + c];
                mono.Add(sum / channels);
            }
        return Speech.Resample(CollectionsMarshal.AsSpan(mono), rate, Rate);
    }

    public static string? TooShort(int samples, string what) =>
        samples < MinSeconds * Rate ? $"{what} is {samples / (double)Rate:0.0} s: a voice needs at least {MinSeconds:0} s" : null;

    // The selection [start, start + length) of 24 kHz audio (at most 20 s) as a voice clip, or why it can't be one.
    public static (float[] clip, string? problem) Prepare(float[] audio, double start, double length)
    {
        var from = Math.Clamp((int)(start * Rate), 0, audio.Length);
        var selection = audio.AsSpan(from, Math.Clamp((int)(Math.Min(length, MaxSeconds) * Rate), 0, audio.Length - from));
        if (TooShort(selection.Length, "The selection") is { } shortSelection)
            return ([], shortSelection);
        if (SoundShare(selection) < 0.25)
            return ([], "The selection is nearly silent: choose a stretch where someone speaks");
        var clip = TrimSilence(selection);
        if (TooShort(clip.Length, "The selection without the silence at its ends") is { } shortClip)
            return ([], shortClip);
        return (Normalize(clip), null);
    }

    // Without the silent windows at either end (0.1 s kept on each side); empty when nothing has sound.
    public static float[] TrimSilence(ReadOnlySpan<float> s)
    {
        int first = -1, last = -1;
        for (var w = 0; w * Window < s.Length; w++)
            if (Rms(s.Slice(w * Window, Math.Min(Window, s.Length - w * Window))) >= Sound)
                (first, last) = (first < 0 ? w : first, w);
        if (first < 0)
            return [];
        return s[Math.Max(0, first * Window - Rate / 10)..Math.Min(s.Length, (last + 1) * Window + Rate / 10)].ToArray();
    }

    // The share of 50 ms windows with sound.
    public static double SoundShare(ReadOnlySpan<float> s)
    {
        int windows = 0, loud = 0;
        for (var at = 0; at < s.Length; at += Window, windows++)
            if (Rms(s.Slice(at, Math.Min(Window, s.Length - at))) >= Sound)
                loud++;
        return windows == 0 ? 0 : loud / (double)windows;
    }

    // To -20 dBFS RMS, the peak held under 0.95.
    public static float[] Normalize(float[] s)
    {
        var (rms, peak) = (Rms(s), s.Length == 0 ? 0 : s.Max(Math.Abs));
        if (rms <= 0)
            return s;
        var gain = (float)Math.Min(Target / rms, 0.95 / peak);
        return s.Select(x => x * gain).ToArray();
    }

    internal static double Rms(ReadOnlySpan<float> s)
    {
        double sum = 0;
        foreach (var x in s)
            sum += x * x;
        return s.IsEmpty ? 0 : Math.Sqrt(sum / s.Length);
    }

    // Why name can't be a new Chatterbox voice's, or null. taken: the names in use (Kokoro built-ins, blends, the other Chatterbox voices).
    public static string? NameProblem(string name, IEnumerable<string> taken) =>
        name.Length == 0 ? "Name the voice"
        : name.Length > 40 ? "Keep the name to 40 characters"
        : name.Equals("Default", StringComparison.OrdinalIgnoreCase) || taken.Any(t => t.Equals(name, StringComparison.OrdinalIgnoreCase)) ? $"A voice is already called \"{name}\""
        : null;

    // The loudest sample in each of columns slices: the waveform.
    public static float[] Peaks(float[] s, int columns) =>
        Enumerable.Range(0, columns).Select(c =>
        {
            int from = (int)((long)s.Length * c / columns), to = Math.Max(from + 1, (int)((long)s.Length * (c + 1) / columns));
            return from >= s.Length ? 0 : s.AsSpan(from, Math.Min(to, s.Length) - from).ToArray().Max(Math.Abs);
        }).ToArray();

    // --self-test
    public static void SelfTest()
    {
        static void Check(bool ok, string what)
        {
            if (!ok)
                throw new InvalidOperationException("Clip self-test failed: " + what);
        }
        static float[] Tone(double seconds, float amp) => Enumerable.Range(0, (int)(seconds * Rate)).Select(i => amp * MathF.Sin(i * 0.05f)).ToArray();
        static float[] Quiet(double seconds) => new float[(int)(seconds * Rate)];
        var (clip, problem) = Prepare([.. Quiet(2), .. Tone(8, 0.3f), .. Quiet(2)], 0, 20);
        Check(problem is null, "a clip with sound: " + problem);
        Check(Math.Abs(clip.Length - 8.2 * Rate) <= 2 * Window, $"the silence at the ends trimmed: {clip.Length / (double)Rate:0.00} s");
        Check(Math.Abs(Rms(clip) - Target) < 0.005, $"normalised to -20 dBFS: {Rms(clip):0.000}");
        var long20 = Prepare(Tone(30, 0.3f), 3, 25);
        Check(long20.problem is null && long20.clip.Length <= MaxSeconds * Rate, "at most 20 s");
        Check(Prepare(Tone(4.9, 0.3f), 0, 20).problem?.Contains("at least 5 s") == true, "shorter than 5 s refused");
        Check(Prepare([.. Quiet(1), .. Tone(4, 0.3f), .. Quiet(1)], 0, 20).problem?.Contains("without the silence") == true, "5 s only with its silence refused");
        Check(Prepare(Tone(8, 0.001f), 0, 20).problem?.Contains("silent") == true, "near-silent refused");
        Check(Prepare([.. Tone(8, 0.3f), .. Quiet(10)], 10, 8).problem?.Contains("silent") == true, "the selection, not the whole audio");
        var spiky = Tone(6, 0.05f);
        spiky[100] = 1;
        Check(Normalize(spiky).Max(Math.Abs) <= 0.951f, "the peak held under 0.95");
        Check(Speech.Resample(new float[48000], 48000, Rate).Length == Rate && Speech.Resample(new float[44100], 44100, Rate).Length == Rate, "to 24 kHz");
        Check(Peaks([0, 0.5f, -1, 0.2f], 2) is [0.5f, 1], "peaks");
        string[] taken = ["af_heart", "Calm blend", "Narrator"];
        Check(NameProblem("", taken) is not null && NameProblem("narrator", taken) is not null && NameProblem("AF_HEART", taken) is not null
            && NameProblem("default", taken) is not null && NameProblem(new string('x', 41), taken) is not null, "names refused");
        Check(NameProblem("Narrator two", taken) is null, "a new name");
    }
}

// Chatterbox voices (AppSettings.ChatterboxVoices, clips in chatterbox\voices\): the sources, playing, saving, renaming and deleting
// behind the web tab's Voices (MainWindow.TtsChatterboxBridge.cs). Chosen as "cb:" + Name.
public partial class MainWindow
{
    private Func<string, ChatterboxVoice, CancellationToken, float[]> _cbSynth = Chatterbox.Synthesize; // --ui-smoke: stubs
    private Func<string, VoiceChoice, float, CancellationToken, float[]> _cbKokoro = Tts.Synthesize;
    private Func<Action<float[]>, IDisposable>? _cbMic;  // null: the dictation microphone (16 kHz)
    private Func<IWavePlayer>? _cbOutput;                // null: the chosen speaker
    private bool _cbTest;                                // --ui-smoke: shown without the install
    private SpeechPlayer? _cbPlayer;                     // the preview playing

    private IEnumerable<string> ChatterboxNames() => _settings.ChatterboxVoices.Select(v => v.Name).Prepend("Default");

    // ---- the sources: each makes a draft (24 kHz) or says why not

    // An audio file as 24 kHz audio (decoded off the UI thread), or why it can't be read.
    private static async Task<(float[]? audio, string? why)> ReadChatterboxFile(string path)
    {
        try { return (await Task.Run(() => ClipTools.Load(path)), null); }
        catch (Exception e) when (e is not OutOfMemoryException) // NAudio/Media Foundation throw many kinds for a file they can't read
        {
            return (null, $"Couldn't read {System.IO.Path.GetFileName(path)}: {e.Message}");
        }
    }

    // The microphone (or _cbMic) recording into recorded (16 kHz); onLevel gets each buffer's level, and whether 20 s is
    // reached, on the UI thread. Throws NAudio.MmException when it doesn't open.
    private IDisposable OpenChatterboxMic(List<float> recorded, Action<float, bool> onLevel)
    {
        void Feed(float[] samples) // on the capture thread
        {
            bool full;
            lock (recorded)
            {
                recorded.AddRange(samples);
                full = recorded.Count >= Speech.Rate * ClipTools.MaxSeconds;
            }
            var level = Speech.LevelOf(samples);
            Dispatcher.BeginInvoke(() => onLevel(level, full));
        }
        return _cbMic is { } mic ? mic(Feed) : OpenMicrophone(Feed);
    }

    // A recording's first 20 s at 24 kHz.
    private static float[] RecordedClip(List<float> recorded)
    {
        float[] samples;
        lock (recorded)
            samples = recorded.Take((int)(Speech.Rate * ClipTools.MaxSeconds)).ToArray();
        return Speech.Resample(samples, Speech.Rate, ClipTools.Rate);
    }

    // The reference paragraph read by a Kokoro voice or blend (_cbKokoro), off the UI thread: 24 kHz like a clip.
    private Task<float[]> KokoroReference(string name)
    {
        var choice = VoiceChoice.Find(name, _settings.CustomVoices);
        var make = _cbKokoro;
        return Task.Run(() => SpeechText.Sentences(ChatterboxRuntime.DefaultReference).SelectMany(s => make(s, choice, 1f, CancellationToken.None)).ToArray());
    }

    private static string DraftStatus(double seconds) => $"{seconds:0.0} s of audio: choose up to 20 s where only this voice speaks";

    // ---- playing: one preview at a time, through SpeechPlayer (the chosen speaker and volume)

    private async Task PlayChatterbox(Func<string, CancellationToken, float[]> make, IEnumerable<string> sentences)
    {
        StopSpeaking();
        var device = _settings.Tts.Device;
        var player = _cbPlayer = new SpeechPlayer((sentence, _, _, ct) => make(sentence, ct),
            _cbOutput ?? (() => new WaveOutEvent { DeviceNumber = SpeechPlayer.Speakers().IndexOf(device), DesiredLatency = 200 })); // -1: the Windows default
        try { await player.Speak(sentences, new VoiceChoice("chatterbox"), _settings.Tts, CancellationToken.None); }
        catch (Exception e) // engine or device errors: a toast, never the app's error box
        {
            Log($"Chatterbox preview failed: {e.Message}");
            Toast("Playing failed: " + e.Message, "#FF667A");
        }
        finally
        {
            player.Dispose();
            if (_cbPlayer == player)
                _cbPlayer = null;
        }
    }

    private Task PlayChatterboxVoice(ChatterboxVoice voice, string text)
    {
        if (!_cbTest && !Chatterbox.CanRunNow(out var reason))
        {
            Toast(reason, "#F7C873");
            return Task.CompletedTask;
        }
        var synth = _cbSynth;
        return PlayChatterbox((sentence, ct) => synth(sentence, voice, ct), SpeechText.Sentences(text));
    }

    // ---- saving, renaming, deleting: null when done, else the reason

    private IEnumerable<string> TakenNames(string? except) =>
        Tts.Voices.Select(v => v.Name).Concat(_settings.CustomVoices.Select(c => c.Name)).Concat(_settings.ChatterboxVoices.Where(c => c.Name != except).Select(c => c.Name));

    // The save (here or in the web tab's Voices): the selection of audio as name's clip with settings' sliders and stand-in,
    // replacing editing when given. Checked in this order: a recording, the name, the selection. Null when saved, else the problem.
    private string? SaveChatterboxVoiceNow(float[]? audio, double start, double length, string name, string? editing, ChatterboxVoice settings)
    {
        var problem = audio is null ? "Choose a recording first" : ClipTools.NameProblem(name, TakenNames(editing));
        float[] clip = [];
        if (problem is null)
            (clip, problem) = ClipTools.Prepare(audio!, start, length);
        if (problem is not null)
            return problem;
        Directory.CreateDirectory(ChatterboxRuntime.VoicesFolder);
        var file = $"{Guid.NewGuid():N}.wav";
        Chatterbox.WriteWav(System.IO.Path.Combine(ChatterboxRuntime.VoicesFolder, file), clip);
        var voice = new ChatterboxVoice { Name = name, Clip = file, Temperature = settings.Temperature, Exaggeration = settings.Exaggeration, Cfg = settings.Cfg,
            Fallback = settings.Fallback };
        var at = _settings.ChatterboxVoices.FindIndex(c => c.Name == editing);
        if (at >= 0)
        {
            DeleteClip(_settings.ChatterboxVoices[at]);
            _settings.ChatterboxVoices[at] = voice;
            Repoint("cb:" + editing, "cb:" + name);
        }
        else
            _settings.ChatterboxVoices.Add(voice);
        _settings.Save();
        FillVoicePickers();
        return null;
    }

    private string? RenameChatterboxVoice(string from, string to)
    {
        if (ClipTools.NameProblem(to, TakenNames(from)) is { } problem)
            return problem;
        _settings.ChatterboxVoices.First(c => c.Name == from).Name = to;
        Repoint("cb:" + from, "cb:" + to);
        _settings.Save();
        FillVoicePickers();
        return null;
    }

    // The delete once confirmed (here or in the web tab's Voices).
    private void DeleteChatterboxVoiceNow(string name)
    {
        foreach (var voice in _settings.ChatterboxVoices.Where(c => c.Name == name).ToList())
        {
            DeleteClip(voice);
            _settings.ChatterboxVoices.Remove(voice);
        }
        Repoint("cb:" + name, null);
        _settings.Save();
        FillVoicePickers();
    }

    private static void DeleteClip(ChatterboxVoice voice)
    {
        if (System.IO.Path.IsPathRooted(voice.Clip) || voice.Clip == ChatterboxRuntime.DefaultClipName)
            return; // only clips this library wrote
        try { File.Delete(ChatterboxRuntime.ClipPath(voice)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // in use: left behind, unused
    }
}

// --ui-smoke: the old Settings > Voice section's Chatterbox voices; --tts-smoke covers most of it on the web tab (TtsChatterboxSmoke).
public partial class MainWindow
{
    private Task<bool> ChatterboxVoicesSmoke()
    {
        static bool Fail(string what) { Console.Error.WriteLine($"ui-smoke: chatterbox voices: {what}"); return false; }
        return Task.FromResult(Fail("rewritten in 7d2: a near-silent selection refused, a blend refused a Chatterbox name, ▶ reads with the voice, "
            + "the pickers list cb: voices marked (Chatterbox), the engine toggle's main-voice list, Engine from Voice on deserialize, the worker voice follows a rename and delete"));
    }
}
