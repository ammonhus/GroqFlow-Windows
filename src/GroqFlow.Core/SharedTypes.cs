namespace GroqFlow.Core;

// Foundation contracts, ported from the macOS build's SharedTypes.swift.

public enum DictationMode
{
    PushToTalk,
    HandsFree,
    Command,
    // Rework the previous dictation with a spoken instruction, no re-dictating.
    Refine,
}

public enum DictationState
{
    Idle,
    Recording,
    Processing,
    Inserting,
}

public enum StyleCategory
{
    PersonalMessaging,
    WorkMessaging,
    Email,
    Code,
    Other,
}

public static class StyleCategoryExtensions
{
    public static string DisplayName(this StyleCategory category) => category switch
    {
        StyleCategory.PersonalMessaging => "Personal Messaging",
        StyleCategory.WorkMessaging => "Work Messaging",
        StyleCategory.Email => "Email",
        StyleCategory.Code => "Coding",
        _ => "Everything Else",
    };
}

public enum StylePreset
{
    VeryCasual,
    Casual,
    Excited,
    Formal,
}

// Snapshot of the destination taken before recording starts.
public sealed record AppContext(
    string? ProcessName,
    string? AppName,
    string? PrecedingText,
    StyleCategory Category)
{
    public static readonly AppContext Empty = new(null, null, null, StyleCategory.Other);
}

public sealed record DictionaryEntry(string Text, bool Starred = false, string? Misspelling = null);

public sealed record Snippet(string Trigger, string Body);

// One dictation in history. Status is "ok" or "failed"; failed rows may have a
// recovery WAV on disk keyed by Id for manual retry.
public sealed record TranscriptRecord(
    long Id,
    DateTime Date,
    string Raw,
    string Formatted,
    string? ProcessName,
    string? AppName,
    int DurationMs,
    string Mode,
    string Status);
