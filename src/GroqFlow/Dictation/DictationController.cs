using System.Runtime.InteropServices;
using System.Windows.Threading;
using GroqFlow.App.Audio;
using GroqFlow.App.Context;
using GroqFlow.App.Input;
using GroqFlow.Core.Context;
using GroqFlow.App.Storage;
using GroqFlow.App.UI;
using GroqFlow.Core;
using GroqFlow.Core.Audio;
using GroqFlow.Core.Groq;
using AppContext = GroqFlow.Core.AppContext;

namespace GroqFlow.App.Dictation;

// The dictation state machine, ported in structure from the macOS
// DictationController (context/history land in later phases). Runs on the WPF
// UI thread; network work is awaited off-thread.
//
// Gestures on the push-to-talk binding:
//   hold + release          -> push-to-talk dictation
//   tap (under 0.4 s)       -> hands-free session; tap again to finish
//   Shift + hold + release  -> command mode: spoken instruction rewrites the selection
public sealed class DictationController : IDisposable
{
    private const double TapThresholdSec = 0.4;   // also the min usable recording
    private const int HandsFreeCapSeconds = 600;  // spec: 10-minute hard cap

    private readonly SettingsStore _settings;
    private readonly VocabStore _vocab;
    private readonly HistoryStore _history;
    private readonly AudioRecorder _recorder;
    private readonly OverlayWindow _overlay;
    private readonly DispatcherTimer _handsFreeCap;

    public event Action<DictationState>? StateChanged;

    // Raised after history rows change so an open History window can refresh.
    public event Action? HistoryChanged;

    public DictationState State { get; private set; } = DictationState.Idle;

    private DictationMode _mode = DictationMode.PushToTalk;
    private string? _commandSelection;
    private Task<AppContext> _contextTask = Task.FromResult(AppContext.Empty);

    // Bumped on cancel so an in-flight pipeline abandons its remaining work.
    private int _pipelineGeneration;

    public DictationController(SettingsStore settings, VocabStore vocab, HistoryStore history,
                               AudioRecorder recorder, OverlayWindow overlay)
    {
        _settings = settings;
        _vocab = vocab;
        _history = history;
        _recorder = recorder;
        _overlay = overlay;
        _handsFreeCap = new DispatcherTimer { Interval = TimeSpan.FromSeconds(HandsFreeCapSeconds) };
        _handsFreeCap.Tick += (_, _) =>
        {
            _handsFreeCap.Stop();
            if (State == DictationState.Recording && _mode == DictationMode.HandsFree)
            {
                _overlay.Flash("10 minute limit reached");
                StopAndProcess();
            }
        };
    }

    // A stop request this soon after a hands-free start is the second half of a
    // double-tap/double-click, not a real stop — ignore it instead of producing
    // an instant "too short" failure.
    private const double HandsFreeStopGraceSec = 0.6;

    public void OnHotkeyDown()
    {
        // Second tap during a hands-free session stops it.
        if (State == DictationState.Recording && _mode == DictationMode.HandsFree)
        {
            if (_recorder.CurrentDuration >= HandsFreeStopGraceSec)
                StopAndProcess();
            return;
        }

        if (State != DictationState.Idle)
        {
            // A hotkey during processing used to be swallowed silently on the Mac
            // build, so the user spoke into dead air. Tell them instead.
            if (State is DictationState.Processing or DictationState.Inserting)
                _overlay.Flash("Still finishing the last one — try again in a moment");
            return;
        }

        if (string.IsNullOrEmpty(CredentialStore.ReadApiKey()))
        {
            _overlay.Flash("Add your Groq API key in Settings");
            return;
        }

        // Snapshot the destination first, before anything can disturb focus.
        // The caret read continues in the background; recording starts now.
        _contextTask = ContextService.SnapshotAsync(_settings.Current.ContextAwareness);

        var command = IsShiftDown();
        var refine = !command && IsAltDown();
        _commandSelection = null;
        if (command)
        {
            // Grab the selection before recording; the target app is still focused.
            _commandSelection = TextInserter.CopySelection();
        }
        else if (refine)
        {
            // Refine-last reworks the previous dictation without re-speaking it.
            _commandSelection = LastFormatted();
            if (_commandSelection == null)
            {
                _overlay.Flash("Nothing to refine yet — dictate something first");
                SoundCues.PlayError(_settings.Current.SoundsEnabled);
                return;
            }
        }

        try
        {
            _recorder.SetPreferredDevice(_settings.Current.MicDeviceId);
            _recorder.InputGain = _settings.Current.WhisperBoost ? 3f : 1f;
            _recorder.Start();
        }
        catch
        {
            _overlay.Flash("Microphone unavailable");
            SoundCues.PlayError(_settings.Current.SoundsEnabled);
            return;
        }

        _mode = command ? DictationMode.Command
              : refine ? DictationMode.Refine
              : DictationMode.PushToTalk;
        SetState(DictationState.Recording);
        SoundCues.PlayStart(_settings.Current.SoundsEnabled);
        _overlay.ShowRecording(commandAccent: _mode is DictationMode.Command or DictationMode.Refine);
    }

    // Idle-pill tap: toggle a hands-free session (port of the Mac bar's onIdle).
    public void HandleIdlePillTap()
    {
        if (State == DictationState.Recording && _mode == DictationMode.HandsFree)
        {
            if (_recorder.CurrentDuration >= HandsFreeStopGraceSec)
                StopAndProcess();
            return;
        }
        if (State != DictationState.Idle) return;
        OnHotkeyDown();
        if (State == DictationState.Recording)
        {
            _mode = DictationMode.HandsFree;
            _handsFreeCap.Start();
        }
    }

    private string? LastFormatted()
    {
        try
        {
            return _history.All()
                .FirstOrDefault(r => r.Status == "ok" && r.Formatted.Length > 0)?.Formatted;
        }
        catch
        {
            return null;
        }
    }

    public void OnHotkeyUp()
    {
        if (State != DictationState.Recording) return;

        // A tap converts a would-be too-short push-to-talk into a hands-free
        // session instead of wasting the gesture on an error.
        if (_mode == DictationMode.PushToTalk && _recorder.CurrentDuration < TapThresholdSec)
        {
            _mode = DictationMode.HandsFree;
            _handsFreeCap.Start();
            return;
        }

        if (_mode == DictationMode.HandsFree) return; // ignore the release of the stopping tap

        StopAndProcess();
    }

    private void StopAndProcess()
    {
        _handsFreeCap.Stop();
        var mode = _mode;
        var durationMs = (int)(_recorder.CurrentDuration * 1000);
        var wav = _recorder.Stop();
        SetState(DictationState.Processing);

        if (wav == null)
        {
            // Under the 0.4 s minimum: nothing usable was captured.
            _overlay.Flash("Too short — hold the key while you speak");
            FinishToIdle();
            return;
        }

        // No speech energy at all: don't burn an API call on an empty room —
        // Whisper would likely hallucinate a "Thank you." for it anyway.
        var peakRms = _recorder.PeakRms;
        if (SilenceGate.IsSilence(peakRms))
        {
            _overlay.Flash("Didn't hear anything — check your mic");
            SoundCues.PlayError(_settings.Current.SoundsEnabled);
            FinishToIdle();
            return;
        }

        _overlay.ShowProcessing();
        var gen = _pipelineGeneration;
        _ = ProcessAsync(wav, mode, _commandSelection, _contextTask, peakRms, durationMs, gen);
    }

    public void CancelActive()
    {
        _handsFreeCap.Stop();
        switch (State)
        {
            case DictationState.Recording:
                _recorder.Cancel();
                _pipelineGeneration++;
                FinishToIdle();
                break;
            case DictationState.Processing or DictationState.Inserting:
                _pipelineGeneration++;
                FinishToIdle();
                break;
        }
    }

    private async Task ProcessAsync(byte[] wav, DictationMode mode, string? selection,
                                    Task<AppContext> contextTask, float peakRms, int durationMs, int gen)
    {
        var key = CredentialStore.ReadApiKey();
        if (string.IsNullOrEmpty(key))
        {
            Fail(gen, "Add your Groq API key in Settings");
            return;
        }

        AppContext context;
        try { context = await contextTask; }
        catch { context = AppContext.Empty; }

        var api = new GroqApi(key);

        // 1. Transcribe — auto-retries once bare on an empty transcript or error (the
        // empty-200 Whisper glitch was the Mac build's top failure mode). The prompt
        // biases Whisper toward the user's vocabulary and the text before the cursor.
        var sttPrompt = FormattingPrompt.SttPrompt(_vocab.Entries, context);
        string transcript;
        try
        {
            transcript = await api.TranscribeRetryingAsync(
                wav, _settings.ResolvedLanguage(),
                prompt: sttPrompt.Length > 0 ? sttPrompt : null);
        }
        catch
        {
            FailKeepingAudio(gen, wav, "", mode, context, durationMs,
                             "Transcription failed — saved for retry");
            return;
        }
        if (gen != _pipelineGeneration) return;

        if (transcript.Length == 0)
        {
            // Keep the audio: an empty transcript on real speech is recoverable
            // via Retry in History, which re-transcribes the saved WAV.
            FailKeepingAudio(gen, wav, "", mode, context, durationMs,
                             "Didn't catch that — saved for retry");
            return;
        }

        // Quiet audio that came back as a stock phrase is a Whisper
        // hallucination, not the user's words — drop it.
        if (SilenceGate.IsLikelyHallucination(transcript, peakRms))
        {
            Fail(gen, "Didn't catch that");
            return;
        }

        // 2. Format. Command mode rewrites the selection per the instruction and
        // aborts rather than paste garbage; dictation modes never hard-fail —
        // guardrail rejections and formatter errors fall back to the raw transcript.
        var service = new FormattingService(api);
        string formatted;
        if (mode is DictationMode.Command or DictationMode.Refine)
        {
            var result = await service.CommandAsync(selection, transcript);
            if (gen != _pipelineGeneration) return;
            if (result == null)
            {
                FailKeepingAudio(gen, wav, transcript, mode, context, durationMs, "Command failed");
                return;
            }
            formatted = result;
        }
        else
        {
            formatted = await service.FormatAsync(
                transcript,
                context,
                _settings.PresetFor(context.Category),
                _vocab.Entries,
                _vocab.Snippets,
                _settings.Current.SmartFormatting);
            if (gen != _pipelineGeneration) return;
        }

        // 3. Paste at the cursor — replaces the still-active selection in command
        // mode. Already on the UI thread (awaits resume on the dispatcher).
        SetState(DictationState.Inserting);
        TextInserter.Paste(formatted, _settings.Current.TypeInsteadOfPaste);
        RecordHistory(transcript, formatted, mode, context, durationMs, "ok");
        SoundCues.PlayStop(_settings.Current.SoundsEnabled);
        FinishToIdle();
    }

    // MARK: Retry from History

    // Re-transcribes the saved recovery WAV when present (else re-formats the
    // stored raw transcript) and updates the row in place.
    public async Task RetryAsync(long id)
    {
        var record = _history.Record(id);
        if (record == null) return;
        var key = CredentialStore.ReadApiKey();
        if (string.IsNullOrEmpty(key))
        {
            _overlay.Flash("Add your Groq API key in Settings");
            return;
        }

        var api = new GroqApi(key);
        var service = new FormattingService(api);
        var category = ContextClassifier.CategoryForProcess(record.ProcessName);
        var context = new AppContext(record.ProcessName, record.AppName, null, category);

        var raw = record.Raw.Trim();
        var wavPath = System.IO.Path.Combine(HistoryStore.RecoveryDir, $"{id}.wav");
        if (System.IO.File.Exists(wavPath))
        {
            try
            {
                var wav = await System.IO.File.ReadAllBytesAsync(wavPath);
                var prompt = FormattingPrompt.SttPrompt(_vocab.Entries, context);
                var newRaw = (await api.TranscribeRetryingAsync(
                    wav, _settings.ResolvedLanguage(),
                    prompt: prompt.Length > 0 ? prompt : null)).Trim();
                if (newRaw.Length > 0) raw = newRaw;
            }
            catch
            {
                // fall back to the stored raw transcript
            }
        }

        if (raw.Length == 0)
        {
            _overlay.Flash("Retry failed — still couldn't hear anything");
            return;
        }

        string formatted;
        if (record.Mode == "command")
        {
            formatted = await service.CommandAsync(null, raw) ?? raw;
        }
        else
        {
            formatted = await service.FormatAsync(raw, context, _settings.PresetFor(category),
                _vocab.Entries, _vocab.Snippets, _settings.Current.SmartFormatting);
        }

        _history.MarkRetried(id, formatted);
        try { System.IO.File.Delete(wavPath); } catch { }
        HistoryChanged?.Invoke();
    }

    // MARK: Failure handling

    private void Fail(int gen, string message)
    {
        if (gen != _pipelineGeneration) return;
        _overlay.Flash(message);
        SoundCues.PlayError(_settings.Current.SoundsEnabled);
        FinishToIdle();
    }

    private void FailKeepingAudio(int gen, byte[] wav, string raw, DictationMode mode,
                                  AppContext context, int durationMs, string message)
    {
        if (gen != _pipelineGeneration) return;
        _overlay.Flash(message);
        SoundCues.PlayError(_settings.Current.SoundsEnabled);
        var id = RecordHistory(raw, "", mode, context, durationMs, "failed");
        if (id.HasValue)
        {
            try
            {
                System.IO.Directory.CreateDirectory(HistoryStore.RecoveryDir);
                System.IO.File.WriteAllBytes(
                    System.IO.Path.Combine(HistoryStore.RecoveryDir, $"{id.Value}.wav"), wav);
            }
            catch { }
        }
        FinishToIdle();
    }

    private long? RecordHistory(string raw, string formatted, DictationMode mode,
                                AppContext context, int durationMs, string status)
    {
        try
        {
            var id = _history.Insert(new TranscriptRecord(
                0, DateTime.Now, raw, formatted,
                context.ProcessName, context.AppName, durationMs, ModeString(mode), status));
            HistoryChanged?.Invoke();
            return id;
        }
        catch
        {
            return null;
        }
    }

    private static string ModeString(DictationMode mode) => mode switch
    {
        DictationMode.HandsFree => "handsFree",
        DictationMode.Command => "command",
        DictationMode.Refine => "refine",
        _ => "pushToTalk",
    };

    private void FinishToIdle()
    {
        _commandSelection = null;
        _handsFreeCap.Stop();
        SetState(DictationState.Idle);
        // Back to the idle pill (or hidden, per showFlowBar); flashes ride on top.
        _overlay.ShowIdle();
    }

    private void SetState(DictationState state)
    {
        State = state;
        StateChanged?.Invoke(state);
    }

    private static bool IsShiftDown() => (GetAsyncKeyState(0x10) & 0x8000) != 0; // VK_SHIFT

    private static bool IsAltDown() => (GetAsyncKeyState(0x12) & 0x8000) != 0;   // VK_MENU

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    public void Dispose() => _recorder.Dispose();
}
