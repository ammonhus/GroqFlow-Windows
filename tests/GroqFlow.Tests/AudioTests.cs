using GroqFlow.Core.Audio;
using Xunit;

namespace GroqFlow.Tests;

// Port of the macOS build's AudioTests.swift (WAV header/payload, duration math)
// plus tests for the Windows-specific streaming resampler.
public class AudioTests
{
    // MARK: little-endian readers

    private static int U16(byte[] b, int o) => b[o] | (b[o + 1] << 8);

    private static uint U32(byte[] b, int o) =>
        (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));

    private static string Tag(byte[] b, int o) =>
        System.Text.Encoding.ASCII.GetString(b, o, 4);

    // MARK: WAV header

    [Fact]
    public void WavHeaderKnownSamples()
    {
        var samples = new short[] { 0, 1, -1, 32767, -32768, 100, -100 };
        var bytes = WavEncoder.FromPcm16(samples, 16000);

        Assert.Equal(44 + samples.Length * 2, bytes.Length);

        Assert.Equal("RIFF", Tag(bytes, 0));
        Assert.Equal((uint)(36 + samples.Length * 2), U32(bytes, 4));   // ChunkSize
        Assert.Equal("WAVE", Tag(bytes, 8));

        Assert.Equal("fmt ", Tag(bytes, 12));
        Assert.Equal(16u, U32(bytes, 16));      // Subchunk1Size (PCM)
        Assert.Equal(1, U16(bytes, 20));        // AudioFormat (PCM)
        Assert.Equal(1, U16(bytes, 22));        // NumChannels
        Assert.Equal(16000u, U32(bytes, 24));   // SampleRate
        Assert.Equal(32000u, U32(bytes, 28));   // ByteRate = 16000 * 1 * 2
        Assert.Equal(2, U16(bytes, 32));        // BlockAlign
        Assert.Equal(16, U16(bytes, 34));       // BitsPerSample

        Assert.Equal("data", Tag(bytes, 36));
        Assert.Equal((uint)(samples.Length * 2), U32(bytes, 40));   // Subchunk2Size
    }

    [Fact]
    public void WavSamplePayloadLittleEndian()
    {
        var samples = new short[] { 0, 1, -1, 32767, -32768, 12345, -12345 };
        var bytes = WavEncoder.FromPcm16(samples, 16000);

        for (var i = 0; i < samples.Length; i++)
            Assert.Equal(samples[i], unchecked((short)U16(bytes, 44 + i * 2)));
    }

    [Fact]
    public void EmptySamplesHeader()
    {
        var bytes = WavEncoder.FromPcm16(ReadOnlySpan<short>.Empty, 16000);

        Assert.Equal(44, bytes.Length);          // header only
        Assert.Equal("RIFF", Tag(bytes, 0));
        Assert.Equal(36u, U32(bytes, 4));        // ChunkSize = 36 + 0
        Assert.Equal("WAVE", Tag(bytes, 8));
        Assert.Equal("data", Tag(bytes, 36));
        Assert.Equal(0u, U32(bytes, 40));        // no sample bytes
    }

    [Fact]
    public void SampleRateFieldsHonorArgument()
    {
        var bytes = WavEncoder.FromPcm16(new short[] { 1, 2, 3 }, 8000);
        Assert.Equal(8000u, U32(bytes, 24));     // SampleRate
        Assert.Equal(16000u, U32(bytes, 28));    // ByteRate = 8000 * 2
        Assert.Equal(2, U16(bytes, 32));         // BlockAlign unchanged
    }

    // MARK: duration math

    [Fact]
    public void DurationMath()
    {
        Assert.Equal(1.0, AudioMath.Duration(16000, 16000), 9);
        Assert.Equal(0.5, AudioMath.Duration(8000, 16000), 9);
        Assert.Equal(0.4, AudioMath.Duration(6400, 16000), 9);
        Assert.Equal(0.0, AudioMath.Duration(0, 16000), 9);
        Assert.Equal(0.0, AudioMath.Duration(1000, 0));      // guarded divide
    }

    [Fact]
    public void MinDurationThreshold()
    {
        // 0.4 s at 16 kHz is exactly 6400 samples; the boundary keeps, one under discards.
        Assert.True(AudioMath.Duration(6400, 16000) >= AudioMath.MinDuration);
        Assert.True(AudioMath.Duration(6399, 16000) < AudioMath.MinDuration);
    }

    // MARK: display level (port of LevelDisplayTests.swift)

    [Fact]
    public void AmbientIsNearZero() =>
        Assert.True(AudioMath.DisplayLevel(0.0026f) < 0.05f);

    [Fact]
    public void DigitalSilenceIsZero() =>
        Assert.Equal(0f, AudioMath.DisplayLevel(0f), 4);

    [Fact]
    public void NormalSpeechFillsAboutHalf()
    {
        var v = AudioMath.DisplayLevel(0.05f);
        Assert.True(v > 0.45f);
        Assert.True(v < 0.8f);
    }

    [Fact]
    public void LoudSpeechNearFull() =>
        Assert.True(AudioMath.DisplayLevel(0.15f) > 0.8f);

    [Fact]
    public void ClampedToOne() =>
        Assert.True(AudioMath.DisplayLevel(0.9f) <= 1.0f);

    // MARK: resampler

    [Fact]
    public void ResamplerIdentityAtSameRate()
    {
        var resampler = new LinearResampler(16000, 16000);
        var input = new[] { 0f, 0.25f, 0.5f, -0.5f, -1f, 1f };
        var output = new List<short>();
        resampler.Process(input, output);

        Assert.Equal(input.Length, output.Count);
        Assert.Equal(0, output[0]);
        Assert.Equal(8192, output[1]);           // 0.25 * 32767 rounded
        Assert.Equal(-32767, output[4]);
        Assert.Equal(32767, output[5]);
    }

    [Fact]
    public void ResamplerDecimatesThreeToOne()
    {
        var resampler = new LinearResampler(48000, 16000);
        var input = Enumerable.Range(0, 300).Select(i => i / 1000f).ToArray();
        var output = new List<short>();
        resampler.Process(input, output);

        // 300 input samples at 48k → 100 output samples at 16k.
        Assert.Equal(100, output.Count);
        // First sample passes through; the rest advance by 3 source samples each.
        Assert.Equal(0, output[0]);
        Assert.Equal((short)MathF.Round(0.003f * 32767f), output[1]);
    }

    [Fact]
    public void ResamplerSeamlessAcrossChunkBoundaries()
    {
        var wholeInput = Enumerable.Range(0, 480).Select(i => MathF.Sin(i * 0.05f)).ToArray();

        var oneShot = new List<short>();
        new LinearResampler(48000, 16000).Process(wholeInput, oneShot);

        var chunked = new List<short>();
        var chunkedResampler = new LinearResampler(48000, 16000);
        foreach (var chunk in wholeInput.Chunk(37)) // awkward chunk size on purpose
            chunkedResampler.Process(chunk, chunked);

        Assert.Equal(oneShot, chunked);
    }

    [Fact]
    public void ResamplerRejectsBadRates()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LinearResampler(0, 16000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LinearResampler(48000, 0));
    }
}
