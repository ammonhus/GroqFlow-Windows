using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using GroqFlow.Core;

namespace GroqFlow.App.Storage;

// Settings persisted as JSON at %APPDATA%\GroqFlow\settings.json.
// The API key never lives here — see CredentialStore.
public sealed class Settings
{
    public string Hotkey { get; set; } = "rightCtrl";
    public List<string> Languages { get; set; } = new();
    public bool AutoDetectLanguage { get; set; } = true;
    public string? MicDeviceId { get; set; }
    public bool LaunchAtLogin { get; set; }
    public bool ShowFlowBar { get; set; } = true;
    public bool SoundsEnabled { get; set; } = true;
    public bool SmartFormatting { get; set; } = true;
    public bool ContextAwareness { get; set; } = true;
    public bool TypeInsteadOfPaste { get; set; }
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
    }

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
