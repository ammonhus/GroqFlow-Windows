namespace GroqFlow.Core.Audio;

// Pure sample math, isolated for testability.
public static class AudioMath
{
    public const double MinDuration = 0.4;
    public const int TargetSampleRate = 16000;

    // 10-minute hard cap on accumulated audio.
    public const int MaxSamples = TargetSampleRate * 600;

    public static double Duration(int sampleCount, int sampleRate)
    {
        if (sampleRate <= 0) return 0;
        return (double)sampleCount / sampleRate;
    }

    // Maps raw normalized RMS (which sits near the bottom of 0...1 for real
    // audio: ambient ~0.003, speech ~0.05, loud ~0.15) onto a perceptual
    // 0...1 display range via dB, so meters and waveforms actually fill.
    public static float DisplayLevel(float rms)
    {
        if (rms <= 1e-5f) return 0;
        var db = 20f * MathF.Log10(rms);
        const float minDb = -50f, maxDb = -12f;
        var norm = (db - minDb) / (maxDb - minDb);
        return Math.Clamp(norm, 0f, 1f);
    }
}
