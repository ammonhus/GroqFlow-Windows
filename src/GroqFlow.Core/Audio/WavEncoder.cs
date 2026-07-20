using System.Text;

namespace GroqFlow.Core.Audio;

// Builds a canonical 44-byte-header PCM WAV in memory from 16-bit mono samples.
public static class WavEncoder
{
    public static byte[] FromPcm16(ReadOnlySpan<short> samples, int sampleRate)
    {
        const ushort numChannels = 1;
        const ushort bitsPerSample = 16;
        const ushort blockAlign = numChannels * (bitsPerSample / 8);
        var byteRate = (uint)sampleRate * blockAlign;
        var dataSize = (uint)samples.Length * (bitsPerSample / 8);
        var chunkSize = 36 + dataSize;

        using var stream = new MemoryStream(44 + samples.Length * 2);
        using var w = new BinaryWriter(stream, Encoding.ASCII, leaveOpen: true);

        // RIFF header
        w.Write("RIFF"u8);
        w.Write(chunkSize);
        w.Write("WAVE"u8);

        // fmt subchunk
        w.Write("fmt "u8);
        w.Write(16u);               // Subchunk1Size for PCM
        w.Write((ushort)1);         // AudioFormat = PCM
        w.Write(numChannels);
        w.Write((uint)sampleRate);
        w.Write(byteRate);
        w.Write(blockAlign);
        w.Write(bitsPerSample);

        // data subchunk
        w.Write("data"u8);
        w.Write(dataSize);

        // sample payload, little-endian (BinaryWriter is little-endian by contract)
        foreach (var s in samples)
            w.Write(s);

        w.Flush();
        return stream.ToArray();
    }
}
