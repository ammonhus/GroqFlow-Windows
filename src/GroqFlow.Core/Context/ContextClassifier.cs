namespace GroqFlow.Core.Context;

// Classifies the destination app into a style category from its process name,
// the Windows analog of the Mac build's bundle-ID prefix lists. Names are
// compared lowercase without ".exe"; prefix match, first list wins.
public static class ContextClassifier
{
    private static readonly string[] PersonalMessaging =
    {
        "whatsapp",
        "telegram",
        "signal",
        "messenger",
    };

    private static readonly string[] WorkMessaging =
    {
        "slack",
        "teams",       // classic Teams
        "ms-teams",    // new Teams
        "msteams",
        "discord",
    };

    private static readonly string[] Email =
    {
        "outlook",
        "olk",         // new Outlook
        "hxoutlook",   // Windows Mail
        "thunderbird",
        "mailbird",
    };

    private static readonly string[] Code =
    {
        "code",        // VS Code + Insiders
        "vscodium",
        "cursor",
        "windsurf",
        "devenv",      // Visual Studio
        "windowsterminal",
        "cmd",
        "powershell",
        "pwsh",
        "wezterm",
        "alacritty",
        "rider64",
        "idea64",
        "pycharm64",
        "webstorm64",
        "clion64",
        "goland64",
        "sublime_text",
        "notepad++",
    };

    public static StyleCategory CategoryForProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return StyleCategory.Other;
        var name = processName.ToLowerInvariant();
        if (name.EndsWith(".exe")) name = name[..^4];

        if (HasAnyPrefix(name, PersonalMessaging)) return StyleCategory.PersonalMessaging;
        if (HasAnyPrefix(name, WorkMessaging)) return StyleCategory.WorkMessaging;
        if (HasAnyPrefix(name, Email)) return StyleCategory.Email;
        if (HasAnyPrefix(name, Code)) return StyleCategory.Code;
        return StyleCategory.Other;
    }

    private static bool HasAnyPrefix(string name, string[] prefixes) =>
        prefixes.Any(name.StartsWith);

    // Keeps the last 300 characters; null for empty/missing text.
    public static string? TruncatePreceding(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        return text.Length <= 300 ? text : text[^300..];
    }
}
