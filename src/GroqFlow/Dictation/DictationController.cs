using System.Runtime.InteropServices;
using System.Windows.Threading;
using GroqFlow.App.Audio;
using GroqFlow.App.Context;
using GroqFlow.App.Input;
using GroqFlow.App.Storage;
using GroqFlow.App.UI;
using GroqFlow.Core;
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
    private readonly AudioRecorder _recorder;
    private readonly OverlayWindow _overlay;
    private readonly DispatcherTimer _handsFreeCap;

    public event Action<DictationState>? StateChanged;

    public DictationState State { get; private set; } = DictationState.Idle;

    private DictationMode _mode = DictationMode.PushToTalk;
    private string? _commandSelection;
    private AppContext _capturedContext = AppContext.Empty;

    // Bumped on cancel so an in-flight pipeline abandons its remaining work.
    private int _pipelineGeneration;

    public DictationController(SettingsStore settings, VocabStore vocab,
                               AudioRecorder recorder, OverlayWindow overlay)
    {
        _settings = settings;
        _vocab = vocab;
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

    public void OnHotkeyDown()
    {
        // Second tap during a hands-free session stops it.
        if (State == DictationState.Recording && _mode == DictationMode.HandsFree)
        {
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
        _capturedContext = ContextService.Snapshot(_settings.Current.ContextAwareness);

        var command = IsShiftDown();
        _commandSelection = null;
        if (command)
        {
            // Grab the selection before recording; the target app is still focused.
            _commandSelection = TextInserter.CopySelection();
        }

        try
        {
            _recorder.Start();
        }
        catch
        {
            _overlay.Flash("Microphone unavailable");
            return;
        }

        _mode = command ? DictationMode.Command : DictationMode.PushToTalk;
        SetState(DictationState.Recording);
        _overlay.ShowRecording(command
            ? "Recording instruction… release to apply to selection"
            : "Recording… release to finish");
    }

    public void OnHotkeyUp()
    {
        if (State != DictationState.Recording) return;

        // A tap converts a would-be too-short push-to-talk into a hands-free
        // session instead of wasting the gesture on an error.
        if (_mode == DictationMode.PushToTalk && _recorder.CurrentDuration < TapThresholdSec)
        {
            _mode = DictationMode.HandsFree;
            _overlay.ShowRecording("Recording hands-free — tap the hotkey to finish");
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
        var wav = _recorder.Stop();
        SetState(DictationState.Processing);

        if (wav == null)
        {
            // Under the 0.4 s minimum: nothing usable was captured.
            _overlay.Flash("Too short — hold the key while you speak");
            FinishToIdle();
            return;
        }

        _overlay.ShowProcessing();
        var gen = _pipelineGeneration;
        _ = ProcessAsync(wav, mode, _commandSelection, _capturedContext, gen);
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
                                    AppContext context, int gen)
    {
        var key = CredentialStore.ReadApiKey();
        if (string.IsNullOrEmpty(key))
        {
            Fail(gen, "Add your Groq API key in Settings");
            return;
        }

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
            Fail(gen, "Transcription failed — check your connection");
            return;
        }
        if (gen != _pipelineGeneration) return;

        if (transcript.Length == 0)
        {
            Fail(gen, "Didn't catch that");
            return;
        }

        // 2. Format. Command mode rewrites the selection per the instruction and
        // aborts rather than paste garbage; dictation modes never hard-fail —
        // guardrail rejections and formatter errors fall back to the raw transcript.
        var service = new FormattingService(api);
        string formatted;
        if (mode == DictationMode.Command)
        {
            var result = await service.CommandAsync(selection, transcript);
            if (gen != _pipelineGeneration) return;
            if (result == null)
            {
                Fail(gen, "Command failed");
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
        FinishToIdle();
    }

    private void Fail(int gen, string message)
    {
        if (gen != _pipelineGeneration) return;
        _overlay.Flash(message);
        FinishToIdle();
    }

    private void FinishToIdle()
    {
        _commandSelection = null;
        _handsFreeCap.Stop();
        SetState(DictationState.Idle);
        // Hide the persistent recording/processing HUD; transient flashes hide themselves.
        if (_overlay.IsVisible &&
            (_overlay.Message.Text.StartsWith("Recording") || _overlay.Message.Text.StartsWith("Transcribing")))
            _overlay.HideNow();
    }

    private void SetState(DictationState state)
    {
        State = state;
        StateChanged?.Invoke(state);
    }

    private static bool IsShiftDown() => (GetAsyncKeyState(0x10) & 0x8000) != 0; // VK_SHIFT

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    public void Dispose() => _recorder.Dispose();
}
