namespace AgentOrchestrator;

// A built-in Kokoro voice: its name (the key saved in settings, e.g. "af_heart"), sherpa-onnx speaker id, and how it sounds.
internal sealed record VoiceInfo(string Name, int Id, string Language, string Accent, string Gender);

// Kokoro's built-in voices (the engine that reads them is TtsEngine, in the Windows app).
internal static class Tts
{
    public const int Rate = 24000;
    public const string Default = "af_heart";

    // sherpa-onnx's speaker ids (scripts/kokoro/v1.0/generate_voices_bin.py id2speaker): the index is the id.
    private static readonly string[] Names =
    [
        "af_alloy", "af_aoede", "af_bella", "af_heart", "af_jessica", "af_kore", "af_nicole", "af_nova", "af_river", "af_sarah",
        "af_sky", "am_adam", "am_echo", "am_eric", "am_fenrir", "am_liam", "am_michael", "am_onyx", "am_puck", "am_santa",
        "bf_alice", "bf_emma", "bf_isabella", "bf_lily", "bm_daniel", "bm_fable", "bm_george", "bm_lewis", "ef_dora", "em_alex",
        "ff_siwis", "hf_alpha", "hf_beta", "hm_omega", "hm_psi", "if_sara", "im_nicola", "jf_alpha", "jf_gongitsune", "jf_nezumi",
        "jf_tebukuro", "jm_kumo", "pf_dora", "pm_alex", "pm_santa", "zf_xiaobei", "zf_xiaoni", "zf_xiaoxiao", "zf_xiaoyi",
        "zm_yunjian", "zm_yunxi", "zm_yunxia", "zm_yunyang", "em_santa",
    ];

    // The voice's language and accent from its first letter, its gender from the second. sherpa-onnx 2.x reads only the
    // English and Chinese lexicons, so the other languages' voices read English text with their accent.
    public static readonly IReadOnlyList<VoiceInfo> Voices = Names.Select((name, id) =>
    {
        var (language, accent) = name[0] switch
        {
            'a' => ("English", "American"), 'b' => ("English", "British"), 'e' => ("Spanish", ""), 'f' => ("French", ""),
            'h' => ("Hindi", ""), 'i' => ("Italian", ""), 'j' => ("Japanese", ""), 'p' => ("Portuguese", "Brazilian"),
            _ => ("Chinese", "Mandarin"),
        };
        return new VoiceInfo(name, id, language, accent, name[1] == 'f' ? "Female" : "Male");
    }).ToList();
}
