using System.IO;
using System.Media;
using GroqFlow.Core.Audio;

namespace GroqFlow.App.Audio;

// Start/stop/error cues synthesized in memory (no audio assets): short sine
// sweeps rendered through the same WAV encoder the recorder uses.
public static class SoundCues
{
    private static readonly SoundPlayer Start = Build(660, 990, 90);
    private static readonly SoundPlayer Stop = Build(990, 660, 90);
    private static readonly SoundPlayer Error = Build(240, 200, 160);

    public static void PlayStart(bool enabled) { if (enabled) TryPlay(Start); }
    public static void PlayStop(bool enabled) { if (enabled) TryPlay(Stop); }
    public static void PlayError(bool enabled) { if (enabled) TryPlay(Error); }

    private static void TryPlay(SoundPlayer player)
    {
        try { player.Play(); } catch { }
    }

    private static SoundPlayer Build(double fromHz, double toHz, int ms)
    {
        const int rate = 16000;
        const double amplitude = 0.22;
        var count = rate * ms / 1000;
        var fade = rate * 10 / 1000; // 10 ms attack/release
        var samples = new short[count];
        var phase = 0.0;
        for (var i = 0; i < count; i++)
        {
            var t = (double)i / count;
            var freq = fromHz + (toHz - fromHz) * t;
            phase += 2 * Math.PI * freq / rate;
            var envelope = Math.Min(1.0, Math.Min(i / (double)fade, (count - i) / (double)fade));
            samples[i] = (short)(Math.Sin(phase) * amplitude * envelope * short.MaxValue);
        }
        var player = new SoundPlayer(new MemoryStream(WavEncoder.FromPcm16(samples, rate)));
        player.Load();
        return player;
    }
}
