using GroqFlow.Core.Audio;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace GroqFlow.App.Audio;

// Captures the default microphone via WASAPI, downmixes to mono, resamples to
// 16 kHz Int16 in memory, and exposes a smoothed RMS level. Samples accumulate
// under a lock (DataAvailable arrives on the capture thread).
public sealed class AudioRecorder : IDisposable
{
    private readonly object _lock = new();
    private readonly List<short> _samples = new();

    private WasapiCapture? _capture;
    private LinearResampler? _resampler;
    private ManualResetEventSlim? _stopped;
    private float _smoothedRms;
    private float _peakRms;
    private string? _preferredDeviceId;

    // Loudest pre-gain chunk RMS of the last session (survives Stop) — the
    // silence gate reads this to tell speech from an empty room.
    public float PeakRms
    {
        get { lock (_lock) return _peakRms; }
    }

    public bool IsRecording { get; private set; }

    // Applied to incoming samples before resampling; >1 is the whisper-mode
    // boost for quiet speech (clipped at full scale).
    public float InputGain { get; set; } = 1f;

    public void SetPreferredDevice(string? deviceId) => _preferredDeviceId = deviceId;

    // Active capture devices as (id, friendly name) for the settings picker.
    public static IReadOnlyList<(string Id, string Name)> InputDevices()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            return enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
                .Select(d => (d.ID, d.FriendlyName))
                .ToList();
        }
        catch
        {
            return Array.Empty<(string, string)>();
        }
    }

    // 0..1 perceptual level for a meter/waveform.
    public float Level
    {
        get { lock (_lock) return AudioMath.DisplayLevel(_smoothedRms); }
    }

    public double CurrentDuration
    {
        get { lock (_lock) return AudioMath.Duration(_samples.Count, AudioMath.TargetSampleRate); }
    }

    private string _activeDeviceId = "\0uninitialized";

    public void Start()
    {
        if (IsRecording) return;

        lock (_lock)
        {
            _samples.Clear();
            _smoothedRms = 0;
            _peakRms = 0;
        }

        EnsureCapture();
        var capture = _capture!;
        _resampler = new LinearResampler(capture.WaveFormat.SampleRate, AudioMath.TargetSampleRate);
        _stopped = new ManualResetEventSlim(false);

        IsRecording = true;
        try
        {
            capture.StartRecording();
        }
        catch
        {
            // A stale audio client (device sleep, service restart) can refuse to
            // restart; rebuild it once before giving up.
            try
            {
                DisposeCapture();
                EnsureCapture();
                _capture!.StartRecording();
            }
            catch
            {
                IsRecording = false;
                throw;
            }
        }
    }

    // Spins the capture stack up once so the first real dictation starts as
    // fast as the rest (WASAPI init costs 100-200 ms cold).
    public void Prewarm()
    {
        try
        {
            EnsureCapture();
            _capture!.StartRecording();
            Thread.Sleep(150);
            _capture.StopRecording();
        }
        catch
        {
            // no mic yet — Start will surface the real error when it matters
        }
    }

    // The capture client is created once per device and kept warm across
    // sessions — tearing it down each time added noticeable latency on every
    // hotkey press (the Mac build kept its engine warm for the same reason).
    private void EnsureCapture()
    {
        var wanted = _preferredDeviceId ?? "";
        if (_capture != null && _activeDeviceId == wanted) return;

        DisposeCapture();
        var capture = CreateCapture();
        if (capture.WaveFormat.SampleRate <= 0 || capture.WaveFormat.Channels <= 0)
        {
            capture.Dispose();
            throw new InvalidOperationException("No usable input device.");
        }
        capture.DataAvailable += OnDataAvailable;
        capture.RecordingStopped += (_, _) => _stopped?.Set();
        _capture = capture;
        _activeDeviceId = wanted;
    }

    private void DisposeCapture()
    {
        var capture = _capture;
        _capture = null;
        if (capture == null) return;
        try { capture.StopRecording(); } catch { }
        capture.DataAvailable -= OnDataAvailable;
        capture.Dispose();
    }

    // Returns 16 kHz mono 16-bit WAV, or null if under the 0.4 s minimum.
    public byte[]? Stop()
    {
        if (!IsRecording) return null;
        StopSession();

        lock (_lock)
        {
            var duration = AudioMath.Duration(_samples.Count, AudioMath.TargetSampleRate);
            if (duration < AudioMath.MinDuration) return null;
            return WavEncoder.FromPcm16(_samples.ToArray(), AudioMath.TargetSampleRate);
        }
    }

    public void Cancel()
    {
        if (!IsRecording) return;
        StopSession();
        lock (_lock) _samples.Clear();
    }

    // Ends the session but keeps the capture client alive for the next one.
    private void StopSession()
    {
        IsRecording = false;
        try { _capture?.StopRecording(); } catch { }
        // Wait for the capture thread to flush its final buffers.
        _stopped?.Wait(TimeSpan.FromMilliseconds(500));
        _stopped?.Dispose();
        _stopped = null;
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        // Ignore buffers outside an active session (prewarm, stop tail).
        if (!IsRecording) return;
        var capture = _capture;
        var resampler = _resampler;
        if (capture == null || resampler == null || e.BytesRecorded == 0) return;

        var mono = ToMonoFloat(e.Buffer, e.BytesRecorded, capture.WaveFormat);
        if (mono.Length == 0) return;

        // Peak tracking uses the pre-gain signal so the silence gate threshold
        // means the same thing with and without the whisper-mode boost.
        double sumSquares = 0;
        foreach (var v in mono) sumSquares += v * v;
        var rawRms = (float)Math.Sqrt(sumSquares / mono.Length);

        var gain = InputGain;
        if (gain != 1f)
        {
            for (var i = 0; i < mono.Length; i++)
                mono[i] = Math.Clamp(mono[i] * gain, -1f, 1f);
        }
        var rms = Math.Clamp(rawRms * gain, 0f, 1f);

        lock (_lock)
        {
            if (_samples.Count < AudioMath.MaxSamples)
            {
                resampler.Process(mono, _samples);
                if (_samples.Count > AudioMath.MaxSamples)
                    _samples.RemoveRange(AudioMath.MaxSamples, _samples.Count - AudioMath.MaxSamples);
            }
            _smoothedRms = _smoothedRms * 0.8f + Math.Clamp(rms, 0f, 1f) * 0.2f;
            if (rawRms > _peakRms) _peakRms = rawRms;
        }
    }

    // Shared-mode WASAPI delivers IEEE float; handle 16-bit PCM too for exotic drivers.
    private static float[] ToMonoFloat(byte[] buffer, int bytes, WaveFormat format)
    {
        var channels = format.Channels;
        if (format.Encoding == WaveFormatEncoding.IeeeFloat ||
            (format is WaveFormatExtensible ext && ext.SubFormat == AudioSubtypes.MEDIASUBTYPE_IEEE_FLOAT))
        {
            var frameCount = bytes / (4 * channels);
            var mono = new float[frameCount];
            for (var f = 0; f < frameCount; f++)
            {
                float sum = 0;
                for (var c = 0; c < channels; c++)
                    sum += BitConverter.ToSingle(buffer, (f * channels + c) * 4);
                mono[f] = sum / channels;
            }
            return mono;
        }

        if (format.BitsPerSample == 16)
        {
            var frameCount = bytes / (2 * channels);
            var mono = new float[frameCount];
            for (var f = 0; f < frameCount; f++)
            {
                float sum = 0;
                for (var c = 0; c < channels; c++)
                    sum += BitConverter.ToInt16(buffer, (f * channels + c) * 2) / 32768f;
                mono[f] = sum / channels;
            }
            return mono;
        }

        return Array.Empty<float>();
    }

    private WasapiCapture CreateCapture()
    {
        if (!string.IsNullOrEmpty(_preferredDeviceId))
        {
            try
            {
                using var enumerator = new MMDeviceEnumerator();
                var device = enumerator.GetDevice(_preferredDeviceId);
                if (device is { State: DeviceState.Active })
                    return new WasapiCapture(device);
            }
            catch
            {
                // unplugged or stale id — fall through to the default device
            }
        }
        return new WasapiCapture();
    }

    public void Dispose()
    {
        StopSession();
        DisposeCapture();
    }
}

file static class AudioSubtypes
{
    public static readonly Guid MEDIASUBTYPE_IEEE_FLOAT = new("00000003-0000-0010-8000-00aa00389b71");
}
