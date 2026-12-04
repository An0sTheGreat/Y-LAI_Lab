namespace AgentOrchestrator;

// What to read with: a built-in voice by name (Mix null), a custom blend (built-in name -> weight; Name is the blend's), or a
// Chatterbox voice (Name "cb:" + its name; Mix then holds its Kokoro stand-in's blend weights, when the stand-in is a blend).
internal sealed record VoiceChoice(string Name, IReadOnlyDictionary<string, double>? Mix = null, ChatterboxVoice? Chatterbox = null)
{
    public const string ChatterboxPrefix = "cb:", ChatterboxDefault = "cb:Default"; // the built-in voice: default.wav

    // The Chatterbox voice library (AppSettings.ChatterboxVoices) for callers that do not pass one; the window sets it.
    public static Func<IEnumerable<ChatterboxVoice>> Library { get; set; } = () => [];

    // What Kokoro reads with: this voice, or a Chatterbox voice's stand-in.
    public VoiceChoice Kokoro => Chatterbox is null ? this : new(Chatterbox.Fallback, Mix);

    // A saved voice name (TtsSettings.Voice, WorkerVoices) to a choice: a Chatterbox voice ("cb:" + its name, case-insensitive,
    // "cb:Default" built in), a built-in, then a saved blend; an unknown name stays as it is, and TtsEngine.Weights turns it into
    // the default voice with a note.
    public static VoiceChoice Find(string name, IEnumerable<CustomVoice> customs, IEnumerable<ChatterboxVoice>? chatterboxes = null)
    {
        if (name.StartsWith(ChatterboxPrefix, StringComparison.OrdinalIgnoreCase) &&
            (name.Equals(ChatterboxDefault, StringComparison.OrdinalIgnoreCase) ? ChatterboxVoice.Default
                : (chatterboxes ?? Library()).FirstOrDefault(v => v.Name.Equals(name[ChatterboxPrefix.Length..], StringComparison.OrdinalIgnoreCase))) is { } cb)
            return new(name, Find(cb.Fallback, customs, []).Mix, cb);
        return Tts.Voices.Any(v => v.Name == name) || customs.FirstOrDefault(c => c.Name == name) is not { } custom
            ? new(name)
            : new(name, custom.Mix);
    }
}
