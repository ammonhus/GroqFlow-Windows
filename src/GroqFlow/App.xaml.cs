using System.Windows;
using System.Windows.Forms;
using GroqFlow.App.Audio;
using GroqFlow.App.Dictation;
using GroqFlow.App.Input;
using GroqFlow.App.Storage;
using GroqFlow.App.Tray;
using GroqFlow.App.UI;
using GroqFlow.Core;
using Application = System.Windows.Application;

namespace GroqFlow.App;

// Tray-resident app: no main window. Owns the tray icon, the global hotkey
// hook, and the dictation controller; shows Settings on demand and on first run.
public partial class App : Application
{
    private Mutex? _singleInstance;
    private NotifyIcon? _tray;
    private KeyboardHook? _hook;
    private DictationController? _controller;
    private OverlayWindow? _overlay;
    private SettingsStore? _settings;
    private VocabStore? _vocab;
    private HistoryStore? _history;
    private SettingsWindow? _settingsWindow;
    private HistoryWindow? _historyWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstance = new Mutex(initiallyOwned: true, "GroqFlow-single-instance", out var isNew);
        if (!isNew)
        {
            Shutdown();
            return;
        }

        _settings = new SettingsStore();
        _settings.Load();
        _vocab = new VocabStore();
        _vocab.Load();
        _history = new HistoryStore();

        _overlay = new OverlayWindow();
        var recorder = new AudioRecorder();
        recorder.SetPreferredDevice(_settings.Current.MicDeviceId);
        _ = Task.Run(recorder.Prewarm); // WASAPI cold init off the startup path
        _overlay.LevelProvider = () => recorder.Level;
        _overlay.ShowIdlePill = _settings.Current.ShowFlowBar;
        _controller = new DictationController(_settings, _vocab, _history, recorder, _overlay);
        _overlay.IdleTapped += () => _controller.HandleIdlePillTap();
        _overlay.ShowIdle();
        _controller.StateChanged += OnDictationStateChanged;

        _tray = BuildTrayIcon();

        _hook = new KeyboardHook();
        _hook.HotkeyDown += () => _controller.OnHotkeyDown();
        _hook.HotkeyUp += () => _controller.OnHotkeyUp();
        ApplyHotkeyBinding();
        _settings.Changed += ApplyHotkeyBinding;
        try
        {
            _hook.Install();
        }
        catch
        {
            _tray.ShowBalloonTip(5000, "GroqFlow",
                "Could not install the keyboard hook — the hotkey will not work.", ToolTipIcon.Error);
        }

        // First run: no key yet means nothing can work — open Settings directly.
        if (string.IsNullOrEmpty(CredentialStore.ReadApiKey()))
            ShowSettings();
    }

    private void ApplyHotkeyBinding()
    {
        if (_hook == null || _settings == null) return;
        var option = _settings.ResolvedHotkey();
        if (option.IsChord) _hook.SetCtrlWinChord();
        else _hook.SetKey(option.Vk);
        if (_tray != null)
            _tray.Text = $"GroqFlow — hold {option.Display} to dictate";
        Support.LaunchAtLogin.Apply(_settings.Current.LaunchAtLogin);
        if (_overlay != null)
        {
            _overlay.ShowIdlePill = _settings.Current.ShowFlowBar;
            if (_controller is { State: DictationState.Idle })
                _overlay.ShowIdle();
        }
    }

    private NotifyIcon BuildTrayIcon()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("History && stats…", null, (_, _) => ShowHistory());
        menu.Items.Add("Settings…", null, (_, _) => ShowSettings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit GroqFlow", null, (_, _) => QuitApp());

        var tray = new NotifyIcon
        {
            Icon = TrayIcons.Idle,
            Text = $"GroqFlow — hold {_settings!.ResolvedHotkey().Display} to dictate",
            Visible = true,
            ContextMenuStrip = menu,
        };
        tray.DoubleClick += (_, _) => ShowSettings();
        return tray;
    }

    private void OnDictationStateChanged(DictationState state)
    {
        if (_tray == null) return;
        _tray.Icon = state switch
        {
            DictationState.Recording => TrayIcons.Recording,
            DictationState.Processing or DictationState.Inserting => TrayIcons.Processing,
            _ => TrayIcons.Idle,
        };
    }

    private void ShowSettings()
    {
        if (_settingsWindow is { IsLoaded: true })
        {
            _settingsWindow.Activate();
            return;
        }
        _settingsWindow = new SettingsWindow(_settings!, _vocab!);
        _settingsWindow.Show();
    }

    private void ShowHistory()
    {
        if (_historyWindow is { IsLoaded: true })
        {
            _historyWindow.Refresh();
            _historyWindow.Activate();
            return;
        }
        _historyWindow = new HistoryWindow(_history!, _vocab!, _controller!);
        _historyWindow.Show();
    }

    private void QuitApp()
    {
        _hook?.Dispose();
        _controller?.Dispose();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _hook?.Dispose();
        _tray?.Dispose();
        _history?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
