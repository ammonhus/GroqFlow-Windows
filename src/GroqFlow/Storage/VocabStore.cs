using System.IO;
using System.Text.Json;
using GroqFlow.Core;

namespace GroqFlow.App.Storage;

// Personal dictionary + snippet library persisted as JSON next to settings.json.
// Loads on construction, saves on every mutation (port of the Mac stores).
public sealed class VocabStore
{
    private const int MaxWordLength = 60;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static string DictionaryPath => Path.Combine(SettingsStore.AppDataDir, "dictionary.json");
    private static string SnippetsPath => Path.Combine(SettingsStore.AppDataDir, "snippets.json");

    public IReadOnlyList<DictionaryEntry> Entries { get; private set; } = Array.Empty<DictionaryEntry>();
    public IReadOnlyList<Snippet> Snippets { get; private set; } = Array.Empty<Snippet>();

    public void Load()
    {
        Entries = LoadFile<DictionaryEntry>(DictionaryPath);
        Snippets = LoadFile<Snippet>(SnippetsPath);
    }

    public void ReplaceDictionary(IEnumerable<DictionaryEntry> entries)
    {
        Entries = entries
            .Select(e => e with { Text = Cap(e.Text), Misspelling = NullIfEmpty(e.Misspelling) })
            .Where(e => e.Text.Length > 0)
            .ToArray();
        SaveFile(DictionaryPath, Entries);
    }

    public void ReplaceSnippets(IEnumerable<Snippet> snippets)
    {
        Snippets = snippets
            .Select(s => new Snippet(s.Trigger.Trim(), s.Body))
            .Where(s => s.Trigger.Length > 0 && s.Body.Length > 0)
            .ToArray();
        SaveFile(SnippetsPath, Snippets);
    }

    private static string Cap(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= MaxWordLength ? trimmed : trimmed[..MaxWordLength];
    }

    private static string? NullIfEmpty(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static IReadOnlyList<T> LoadFile<T>(string path)
    {
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize<T[]>(File.ReadAllText(path), JsonOptions) ?? Array.Empty<T>();
        }
        catch
        {
            // corrupt vocab files should never block startup
        }
        return Array.Empty<T>();
    }

    private static void SaveFile<T>(string path, IReadOnlyList<T> items)
    {
        try
        {
            Directory.CreateDirectory(SettingsStore.AppDataDir);
            File.WriteAllText(path, JsonSerializer.Serialize(items, JsonOptions));
        }
        catch
        {
            // best-effort persistence; the in-memory copy still applies
        }
    }
}
