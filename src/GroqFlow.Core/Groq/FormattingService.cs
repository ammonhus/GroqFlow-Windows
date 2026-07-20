using System.Text.Json;

namespace GroqFlow.Core.Groq;

// Turns a raw transcript into finished text. Order of operations:
// 1. snippet short-circuit (no LLM call), 2. light sentence-case when smart formatting is off,
// 3. LLM formatting with the full rule set, parsing {"text": ...} with one retry, raw fallback.
// Ported from the macOS build's FormattingService.swift; the guardrail thresholds are tuned
// against real incidents — keep them in sync with the reference and its tests.
public sealed class FormattingService
{
    private readonly IGroqApi _api;

    public FormattingService(IGroqApi api)
    {
        _api = api;
    }

    public async Task<string> FormatAsync(string raw,
                                          AppContext context,
                                          StylePreset preset,
                                          IReadOnlyList<DictionaryEntry> dictionary,
                                          IReadOnlyList<Snippet> snippets,
                                          bool smartFormatting,
                                          CancellationToken ct = default)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length == 0) return "";

        // 1. Whole-utterance snippet match returns the body verbatim.
        if (MatchSnippet(trimmed, snippets) is { } body)
            return body;

        // 2. Smart formatting off: minimal local cleanup, no network call.
        if (!smartFormatting)
            return BasicSentenceCase(trimmed);

        // 3. LLM formatting. On malformed JSON retry once, then fall back to the raw transcript.
        // Output that fails the guardrail (model answered instead of formatting) also falls back to raw.
        var system = FormattingPrompt.System(context, preset, dictionary, smartFormatting);
        var user = FormattingPrompt.UserMessage(trimmed);
        try
        {
            var response = await _api.ChatAsync(system, user, GroqModels.Formatter, 0.2, jsonMode: true, ct);
            if (ExtractText(response) is { } text)
                return Accept(trimmed, text);

            var retry = await _api.ChatAsync(system, user, GroqModels.Formatter, 0.2, jsonMode: true, ct);
            if (ExtractText(retry) is { } retryText)
                return Accept(trimmed, retryText);

            return trimmed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return trimmed;
        }
    }

    // Command mode: returns null on failure so the caller can abort the paste.
    public async Task<string?> CommandAsync(string? selected, string instruction, CancellationToken ct = default)
    {
        var system = FormattingPrompt.CommandSystem();
        var user = !string.IsNullOrWhiteSpace(selected)
            ? $"Selected text:\n{selected}\n\nInstruction:\n{instruction}"
            : $"Instruction:\n{instruction}";
        try
        {
            var response = await _api.ChatAsync(system, user, GroqModels.Formatter, 0.2, jsonMode: true, ct);
            if (ExtractText(response) is { } text)
                return text;

            var retry = await _api.ChatAsync(system, user, GroqModels.Formatter, 0.2, jsonMode: true, ct);
            return ExtractText(retry);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    // MARK: Guardrail

    private static string Accept(string raw, string formatted) =>
        PlausibleFormatting(raw, formatted) ? formatted : raw;

    // Formatting rewrites the transcript; it should never grow much or swap out its vocabulary.
    // Rejects output that is far longer than the raw text or shares too few words with it,
    // which is the signature of the model answering the dictation instead of formatting it.
    public static bool PlausibleFormatting(string raw, string formatted)
    {
        if (formatted.Length > raw.Length * 1.3 + 40)
            return false;

        var formattedWords = Normalize(formatted).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var rawWords = Normalize(raw).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();

        if (formattedWords.Length >= 12)
        {
            var hits = formattedWords.Count(rawWords.Contains);
            if (hits < 0.5 * formattedWords.Length)
                return false;
        }
        else if (formattedWords.Length >= 3)
        {
            // Short outputs: formatting never invents words, so more than one new
            // non-numeric word means the model replied ("Here are a few ideas").
            // Digits stay exempt: spoken numbers legitimately become 500, 1., 2.
            var novel = formattedWords.Count(w => !rawWords.Contains(w) && !w.Any(char.IsDigit));
            if (novel >= 2 && novel >= 0.3 * formattedWords.Length)
                return false;
        }
        return true;
    }

    // MARK: Snippet matching

    // Exact normalized match wins; otherwise a near match (edit distance <= 1) on longer triggers.
    public static string? MatchSnippet(string utterance, IReadOnlyList<Snippet> snippets)
    {
        var normUtter = Normalize(utterance);
        if (normUtter.Length == 0) return null;

        foreach (var snippet in snippets)
        {
            var normTrigger = Normalize(snippet.Trigger);
            if (normTrigger.Length > 0 && normTrigger == normUtter)
                return snippet.Body;
        }
        foreach (var snippet in snippets)
        {
            var normTrigger = Normalize(snippet.Trigger);
            if (normTrigger.Length >= 5 && Levenshtein(normUtter, normTrigger) <= 1)
                return snippet.Body;
        }
        return null;
    }

    // Lowercase, drop punctuation, collapse whitespace.
    public static string Normalize(string s)
    {
        var chars = s.ToLowerInvariant()
                     .Select(c => char.IsLetterOrDigit(c) ? c : ' ');
        return string.Join(" ", new string(chars.ToArray())
                                    .Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static int Levenshtein(string a, string b)
    {
        int n = a.Length, m = b.Length;
        if (n == 0) return m;
        if (m == 0) return n;
        var prev = Enumerable.Range(0, m + 1).ToArray();
        var curr = new int[m + 1];
        for (var i = 1; i <= n; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= m; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(prev[j] + 1, curr[j - 1] + 1), prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }
        return prev[m];
    }

    // MARK: JSON extraction

    // Pulls the "text" value out of an LLM response: plain JSON, fenced JSON, or JSON embedded in prose.
    public static string? ExtractText(string response)
    {
        var trimmed = response.Trim();
        if (trimmed.Length == 0) return null;

        if (ParseTextJson(trimmed) is { } text)
            return text;

        var unfenced = StripCodeFence(trimmed);
        if (unfenced != trimmed && ParseTextJson(unfenced) is { } fencedText)
            return fencedText;

        var start = trimmed.IndexOf('{');
        var end = trimmed.LastIndexOf('}');
        if (start >= 0 && end > start && ParseTextJson(trimmed[start..(end + 1)]) is { } embedded)
            return embedded;

        return null;
    }

    public static string? ParseTextJson(string s)
    {
        try
        {
            using var doc = JsonDocument.Parse(s);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("text", out var text) &&
                text.ValueKind == JsonValueKind.String)
                return text.GetString();
        }
        catch (JsonException) { }
        return null;
    }

    public static string StripCodeFence(string s)
    {
        var result = s;
        if (result.StartsWith("```"))
        {
            var firstNewline = result.IndexOf('\n');
            if (firstNewline >= 0)
                result = result[(firstNewline + 1)..];
            var fence = result.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0)
                result = result[..fence];
        }
        return result.Trim();
    }

    // MARK: Local fallback

    public static string BasicSentenceCase(string s)
    {
        var trimmed = s.Trim();
        if (trimmed.Length == 0) return trimmed;
        return char.ToUpperInvariant(trimmed[0]) + trimmed[1..];
    }
}
