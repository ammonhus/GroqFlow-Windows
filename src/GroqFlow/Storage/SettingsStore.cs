using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using GroqFlow.Core;

namespace GroqFlow.App.Storage;

// Settings persisted as JSON at %APPDATA%\GroqFlow\settings.json.
// The API key never lives here — see CredentialStore.
// The push-to-talk key choices offered in Settings. Ids persist in settings.json.
public sealed record HotkeyOption(string Id, string Display, uint Vk, bool IsChord = false)
{
    public static readonly HotkeyOption[] All =
    {
        new("ctrlWin", "Ctrl + Win (hold both)", 0, IsChord: true),
        new("rightAlt", "Right Alt", 0xA5),
        new("rightCtrl", "Right Ctrl", 0xA3),
        new("rightShift", "Right Shift", 0xA1),
        new("capsLock", "Caps Lock", 0x14),
        new("f8", "F8", 0x77),
        new("scrollLock", "Scroll Lock", 0x91),
        new("pause", "Pause", 0x13),
    };

    public static HotkeyOption Resolve(string id) =>
        All.FirstOrDefault(o => o.Id == id) ?? All[0];
}

public sealed class Settings
{
    public string Hotkey { get; set; } = "ctrlWin";
    public List<string> Languages { get; set; } = new();
    public bool AutoDetectLanguage { get; set; } = true;
    public string? MicDeviceId { get; set; }
    public bool LaunchAtLogin { get; set; }
    public bool ShowFlowBar { get; set; } = true;
    public bool SoundsEnabled { get; set; } = true;
    public bool SmartFormatting { get; set; } = true;
    public bool ContextAwareness { get; set; } = true;
    public bool TypeInsteadOfPaste { get; set; }
    public bool WhisperBoost { get; set; }
    public Dictionary<string, string> StylePresets { get; set; } = new()
    {
        ["personalMessaging"] = "casual",
        ["workMessaging"] = "casual",
        ["email"] = "formal",
        ["code"] = "casual",
        ["other"] = "formal",
    };
    public bool OnboardingComplete { get; set; }
}

public sealed class SettingsStore
{
    // Raised after every Save so the app can react to changes (e.g. rebind the hotkey).
    public event Action? Changed;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string AppDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GroqFlow");

    private static string SettingsPath => Path.Combine(AppDataDir, "settings.json");

    public Settings Current { get; private set; } = new();

    public void Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
                Current = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath), JsonOptions) ?? new Settings();
        }
        catch
        {
            Current = new Settings(); // corrupt settings should never block startup
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(AppDataDir);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(Current, JsonOptions));
        Changed?.Invoke();
    }

    public HotkeyOption ResolvedHotkey() => HotkeyOption.Resolve(Current.Hotkey);

    // Only send a language to Whisper when the user locked exactly one and auto-detect is off.
    public string? ResolvedLanguage()
    {
        if (Current.AutoDetectLanguage || Current.Languages.Count != 1) return null;
        return Current.Languages[0];
    }

    public StylePreset PresetFor(StyleCategory category)
    {
        var key = category switch
        {
            StyleCategory.PersonalMessaging => "personalMessaging",
            StyleCategory.WorkMessaging => "workMessaging",
            StyleCategory.Email => "email",
            StyleCategory.Code => "code",
            _ => "other",
        };
        return Current.StylePresets.TryGetValue(key, out var value)
            ? value switch
            {
                "veryCasual" => StylePreset.VeryCasual,
                "casual" => StylePreset.Casual,
                "excited" => StylePreset.Excited,
                _ => StylePreset.Formal,
            }
            : StylePreset.Formal;
    }
}
