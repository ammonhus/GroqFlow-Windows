using System.Windows;
using System.Windows.Media;
using GroqFlow.App.Storage;
using GroqFlow.Core.Groq;

namespace GroqFlow.App.UI;

public partial class SettingsWindow : Window
{
    private readonly SettingsStore _settings;
    private bool _loading = true;

    public SettingsWindow(SettingsStore settings)
    {
        _settings = settings;
        InitializeComponent();
        SmartFormattingBox.IsChecked = settings.Current.SmartFormatting;
        ContextAwarenessBox.IsChecked = settings.Current.ContextAwareness;
        TypeInsteadBox.IsChecked = settings.Current.TypeInsteadOfPaste;
        HotkeyBox.ItemsSource = HotkeyOption.All.Select(o => o.Display);
        HotkeyBox.SelectedIndex = Array.IndexOf(HotkeyOption.All, settings.ResolvedHotkey());
        RefreshKeyStatus();
        _loading = false;
    }

    private void OnHotkeyChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_loading || HotkeyBox.SelectedIndex < 0) return;
        _settings.Current.Hotkey = HotkeyOption.All[HotkeyBox.SelectedIndex].Id;
        _settings.Save();
    }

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

    private void OnToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Current.SmartFormatting = SmartFormattingBox.IsChecked == true;
        _settings.Current.ContextAwareness = ContextAwarenessBox.IsChecked == true;
        _settings.Current.TypeInsteadOfPaste = TypeInsteadBox.IsChecked == true;
        _settings.Save();
    }
}
