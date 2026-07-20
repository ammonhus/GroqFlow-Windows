namespace GroqFlow.Core.Audio;

// Streaming linear-interpolation resampler: mono float in at the source rate,
// Int16 out at the target rate. Linear interpolation is ample for 16 kHz speech
// fed to Whisper. Carries one sample of state so chunk boundaries are seamless.
public sealed class LinearResampler
{
    private readonly double _step;   // source samples advanced per output sample
    private double _pos;             // fractional read position relative to _prev
    private float _prev;
    private bool _primed;

    public LinearResampler(int sourceRate, int targetRate)
    {
        if (sourceRate <= 0 || targetRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(sourceRate), "Sample rates must be positive.");
        _step = (double)sourceRate / targetRate;
    }

    // Processes a chunk of mono float samples (-1..1), appending Int16 output to sink.
    public void Process(ReadOnlySpan<float> input, IList<short> sink)
    {
        var i = 0;
        if (!_primed)
        {
            if (input.Length == 0) return;
            _prev = input[0];
            _primed = true;
            i = 1;
            // The first output sample is the first input sample; _pos then tracks
            // the next output's source position relative to _prev.
            EmitAt(sink, _prev, _prev, 0.0);
            _pos += _step;
        }

        // _prev sits at relative position 0 and the current sample at 1; output
        // positions in (0, 1] interpolate between them (frac 1 = current itself),
        // so every input sample is emitted as soon as it arrives, keeping chunk
        // boundaries seamless.
        for (; i < input.Length; i++)
        {
            var current = input[i];
            while (_pos <= 1.0)
            {
                EmitAt(sink, _prev, current, _pos);
                _pos += _step;
            }
            _pos -= 1.0;
            _prev = current;
        }
    }

    private static void EmitAt(IList<short> sink, float a, float b, double frac)
    {
        var v = a + (b - a) * (float)frac;
        var scaled = (int)MathF.Round(Math.Clamp(v, -1f, 1f) * 32767f);
        sink.Add((short)Math.Clamp(scaled, short.MinValue, short.MaxValue));
    }
}
