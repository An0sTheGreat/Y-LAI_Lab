namespace AgentOrchestrator;

// A Chatterbox voice (the engine is Chatterbox.cs, in the Windows app).
internal sealed class ChatterboxVoice
{
    internal const string DefaultClipName = "default.wav"; // the built-in voice's clip, in chatterbox\voices\
    public string Name { get; set; } = "";
    public string Clip { get; set; } = ""; // a 24 kHz mono WAV, a file name under chatterbox\voices\ (or a full path)
    public double Exaggeration { get; set; } = 0.5;
    public double Cfg { get; set; } = 0.5;
    public double Temperature { get; set; } = 0.8;
    public string Fallback { get; set; } = Tts.Default; // the Kokoro voice that reads when Chatterbox cannot

    public static ChatterboxVoice Default => new() { Name = "Chatterbox default", Clip = DefaultClipName };
}
