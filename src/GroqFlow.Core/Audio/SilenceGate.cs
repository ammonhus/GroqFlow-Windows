using GroqFlow.Core.Groq;

namespace GroqFlow.Core.Audio;

// Defends against Whisper's silence hallucinations ("Thank you.", "Thanks for
// watching!") — artifacts of its training data that appear when the audio has
// no speech. Two layers: recordings whose peak RMS never reaches speech level
// skip the API entirely, and low-energy recordings whose transcript is a known
// hallucination phrase are discarded.
public static class SilenceGate
{
    // Raw RMS scale (0..1): quiet-room ambient ~0.003, normal speech ~0.05.
    public const float MinSpeechRms = 0.008f;
    public const float HallucinationRms = 0.02f;

    private static readonly HashSet<string> Phrases = new()
    {
        "thank you",
        "thanks",
        "thank you very much",
        "thank you for watching",
        "thanks for watching",
        "thank you bye",
        "you",
        "bye",
        "bye bye",
        "subscribe",
        "please subscribe",
    };

    // Peak never reached speech level: nothing to transcribe.
    public static bool IsSilence(float peakRms) => peakRms < MinSpeechRms;

    // Quiet audio + a known hallucination phrase = Whisper made it up.
    public static bool IsLikelyHallucination(string transcript, float peakRms)
    {
        if (peakRms >= HallucinationRms) return false;
        return Phrases.Contains(FormattingService.Normalize(transcript));
    }
}
