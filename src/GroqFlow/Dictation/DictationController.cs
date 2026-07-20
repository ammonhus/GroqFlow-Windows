using System.Windows;
using GroqFlow.App.Audio;
using GroqFlow.App.Input;
using GroqFlow.App.Storage;
using GroqFlow.App.UI;
using GroqFlow.Core;
using GroqFlow.Core.Groq;
using AppContext = GroqFlow.Core.AppContext;
using Application = System.Windows.Application;

namespace GroqFlow.App.Dictation;

// The dictation state machine: hotkey down -> record, hotkey up -> transcribe
// -> format -> paste. MVP is push-to-talk only. Runs on the WPF UI thread;
// network work is awaited off-thread. Ported in structure from the macOS
// DictationController, minus context/history (later phases).
public sealed class DictationController : IDisposable
{
    private readonly SettingsStore _settings;
    private readonly AudioRecorder _recorder;
    private readonly OverlayWindow _overlay;

    public event Action<DictationState>? StateChanged;

    public DictationState State { get; private set; } = DictationState.Idle;

    // Bumped on cancel so an in-flight pipeline abandons its remaining work.
    private int _pipelineGeneration;

    public DictationController(SettingsStore settings, AudioRecorder recorder, OverlayWindow overlay)
    {
        _settings = settings;
        _recorder = recorder;
        _overlay = overlay;
    }

    public void OnHotkeyDown()
    {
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

        try
        {
            _recorder.Start();
        }
        catch
        {
            _overlay.Flash("Microphone unavailable");
            return;
        }

        SetState(DictationState.Recording);
        _overlay.ShowRecording();
    }

    public void OnHotkeyUp()
    {
        if (State != DictationState.Recording) return;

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
        _ = ProcessAsync(wav, gen);
    }

    public void CancelActive()
    {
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

    private async Task ProcessAsync(byte[] wav, int gen)
    {
        var key = CredentialStore.ReadApiKey();
        if (string.IsNullOrEmpty(key))
        {
            Fail(gen, "Add your Groq API key in Settings");
            return;
        }

        var api = new GroqApi(key);

        // 1. Transcribe — auto-retries once bare on an empty transcript or error (the
        // empty-200 Whisper glitch was the Mac build's top failure mode).
        string transcript;
        try
        {
            transcript = await api.TranscribeRetryingAsync(
                wav, _settings.ResolvedLanguage(), prompt: null);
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

        // 2. Format. Never hard-fails: guardrail rejections and formatter errors
        // fall back to the raw transcript inside FormattingService.
        var service = new FormattingService(api);
        var formatted = await service.FormatAsync(
            transcript,
            AppContext.Empty,
            _settings.PresetFor(StyleCategory.Other),
            Array.Empty<DictionaryEntry>(),
            Array.Empty<Snippet>(),
            _settings.Current.SmartFormatting);
        if (gen != _pipelineGeneration) return;

        // 3. Paste at the cursor (UI thread: clipboard is STA-only).
        SetState(DictationState.Inserting);
        Application.Current.Dispatcher.Invoke(() =>
            TextInserter.Paste(formatted, _settings.Current.TypeInsteadOfPaste));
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

    public void Dispose() => _recorder.Dispose();
}
