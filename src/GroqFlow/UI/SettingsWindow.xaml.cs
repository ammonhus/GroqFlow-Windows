using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GroqFlow.App.Storage;
using GroqFlow.Core;
using GroqFlow.Core.Groq;

namespace GroqFlow.App.UI;

public partial class SettingsWindow : Window
{
    private readonly SettingsStore _settings;
    private readonly VocabStore _vocab;
    private readonly ObservableCollection<DictionaryRow> _dictRows;
    private readonly ObservableCollection<SnippetRow> _snippetRows;
    private IReadOnlyList<(string Id, string Name)> _micDevices = Array.Empty<(string, string)>();
    private bool _loading = true;

    public SettingsWindow(SettingsStore settings, VocabStore vocab)
    {
        _settings = settings;
        _vocab = vocab;
        InitializeComponent();

        SmartFormattingBox.IsChecked = settings.Current.SmartFormatting;
        ContextAwarenessBox.IsChecked = settings.Current.ContextAwareness;
        TypeInsteadBox.IsChecked = settings.Current.TypeInsteadOfPaste;
        WhisperBoostBox.IsChecked = settings.Current.WhisperBoost;
        SoundsBox.IsChecked = settings.Current.SoundsEnabled;
        FlowBarBox.IsChecked = settings.Current.ShowFlowBar;
        LaunchAtLoginBox.IsChecked = settings.Current.LaunchAtLogin;
        HotkeyBox.ItemsSource = HotkeyOption.All.Select(o => o.Display);
        HotkeyBox.SelectedIndex = Array.IndexOf(HotkeyOption.All, settings.ResolvedHotkey());

        _micDevices = Audio.AudioRecorder.InputDevices();
        MicBox.ItemsSource = new[] { "System default" }.Concat(_micDevices.Select(d => d.Name));
        var micIndex = _micDevices.ToList().FindIndex(d => d.Id == settings.Current.MicDeviceId);
        MicBox.SelectedIndex = micIndex >= 0 ? micIndex + 1 : 0;

        _dictRows = new ObservableCollection<DictionaryRow>(
            vocab.Entries.Select(e => new DictionaryRow
            {
                Word = e.Text,
                Misspelling = e.Misspelling ?? "",
                Starred = e.Starred,
            }));
        DictionaryGrid.ItemsSource = _dictRows;

        _snippetRows = new ObservableCollection<SnippetRow>(
            vocab.Snippets.Select(s => new SnippetRow { Trigger = s.Trigger, Body = s.Body }));
        SnippetsGrid.ItemsSource = _snippetRows;

        RefreshKeyStatus();
        _loading = false;
    }

    // MARK: API key

    private void RefreshKeyStatus()
    {
        var hasKey = !string.IsNullOrEmpty(CredentialStore.ReadApiKey());
        KeyStatus.Text = hasKey
            ? "A key is saved in Windows Credential Manager. Enter a new one to replace it."
            : "No key saved. Paste your key from console.groq.com.";
    }

    private async void OnSaveKey(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Password.Trim();
        if (key.Length == 0)
        {
            SetValidation("Enter a key first.", ok: false);
            return;
        }

        SaveKeyButton.IsEnabled = false;
        SetValidation("Validating…", ok: true);
        try
        {
            var valid = await new GroqApi(key).ValidateKeyAsync();
            if (!valid)
            {
                SetValidation("That key was rejected by the Groq API.", ok: false);
                return;
            }
            CredentialStore.WriteApiKey(key);
            _settings.Current.OnboardingComplete = true;
            _settings.Save();
            KeyBox.Clear();
            RefreshKeyStatus();
            SetValidation("Key validated and saved.", ok: true);
        }
        catch (Exception ex)
        {
            SetValidation($"Could not save the key: {ex.Message}", ok: false);
        }
        finally
        {
            SaveKeyButton.IsEnabled = true;
        }
    }

    private void SetValidation(string message, bool ok)
    {
        ValidationStatus.Text = message;
        ValidationStatus.Foreground = new SolidColorBrush(ok ? Colors.DarkGreen : Colors.Firebrick);
    }

    // MARK: General toggles

    private void OnHotkeyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || HotkeyBox.SelectedIndex < 0) return;
        _settings.Current.Hotkey = HotkeyOption.All[HotkeyBox.SelectedIndex].Id;
        _settings.Save();
    }

    private void OnToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Current.SmartFormatting = SmartFormattingBox.IsChecked == true;
        _settings.Current.ContextAwareness = ContextAwarenessBox.IsChecked == true;
        _settings.Current.TypeInsteadOfPaste = TypeInsteadBox.IsChecked == true;
        _settings.Current.WhisperBoost = WhisperBoostBox.IsChecked == true;
        _settings.Current.SoundsEnabled = SoundsBox.IsChecked == true;
        _settings.Current.ShowFlowBar = FlowBarBox.IsChecked == true;
        _settings.Current.LaunchAtLogin = LaunchAtLoginBox.IsChecked == true;
        _settings.Save();
    }

    private void OnMicChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || MicBox.SelectedIndex < 0) return;
        _settings.Current.MicDeviceId =
            MicBox.SelectedIndex == 0 ? null : _micDevices[MicBox.SelectedIndex - 1].Id;
        _settings.Save();
    }

    // MARK: Dictionary & snippets

    // Grid edits commit after the event fires, so persist on the next dispatcher beat.
    private void OnVocabCellEdited(object? sender, DataGridCellEditEndingEventArgs e) => SaveVocabSoon();

    private void OnVocabRowEdited(object? sender, DataGridRowEditEndingEventArgs e) => SaveVocabSoon();

    private void SaveVocabSoon() =>
        Dispatcher.BeginInvoke(SaveVocab, System.Windows.Threading.DispatcherPriority.Background);

    private void SaveVocab()
    {
        if (_loading) return;
        _vocab.ReplaceDictionary(_dictRows
            .Where(r => !string.IsNullOrWhiteSpace(r.Word))
            .Select(r => new DictionaryEntry(r.Word, r.Starred,
                string.IsNullOrWhiteSpace(r.Misspelling) ? null : r.Misspelling)));
        _vocab.ReplaceSnippets(_snippetRows
            .Where(r => !string.IsNullOrWhiteSpace(r.Trigger) && !string.IsNullOrWhiteSpace(r.Body))
            .Select(r => new Snippet(r.Trigger, r.Body)));
    }

    private void OnRemoveDictionaryRow(object sender, RoutedEventArgs e)
    {
        if (DictionaryGrid.SelectedItem is DictionaryRow row)
        {
            _dictRows.Remove(row);
            SaveVocab();
        }
    }

    private void OnRemoveSnippetRow(object sender, RoutedEventArgs e)
    {
        if (SnippetsGrid.SelectedItem is SnippetRow row)
        {
            _snippetRows.Remove(row);
            SaveVocab();
        }
    }

    public sealed class DictionaryRow
    {
        public string Word { get; set; } = "";
        public string Misspelling { get; set; } = "";
        public bool Starred { get; set; }
    }

    public sealed class SnippetRow
    {
        public string Trigger { get; set; } = "";
        public string Body { get; set; } = "";
    }
}
