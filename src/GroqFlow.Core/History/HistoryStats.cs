namespace GroqFlow.Core.History;

// Usage stats derived from history, ported from the Mac store's stats() with a
// Windows addition: estimated minutes saved versus typing at 40 WPM.
public sealed record HistoryStats(
    int TotalDictations,
    int TotalWords,
    int StreakDays,
    double AvgWpm,
    double MinutesSaved)
{
    private const double TypingWpm = 40.0;

    public static HistoryStats Compute(IReadOnlyList<TranscriptRecord> records, DateTime today)
    {
        var totalWords = records.Sum(r => WordCount(r.Formatted));

        var days = records.Select(r => r.Date.Date).ToHashSet();
        var streak = 0;
        for (var day = today.Date; days.Contains(day); day = day.AddDays(-1))
            streak++;

        var successful = records.Where(r => r.Status == "ok" && r.DurationMs > 0).ToList();
        var avgWpm = 0.0;
        var minutesSaved = 0.0;
        if (successful.Count > 0)
        {
            avgWpm = successful.Average(r => WordCount(r.Formatted) / (r.DurationMs / 60000.0));
            // Per-dictation saving vs typing, never counted below zero — a slow
            // dictation shouldn't eat the savings of a fast one.
            minutesSaved = successful.Sum(r =>
                Math.Max(0, WordCount(r.Formatted) / TypingWpm - r.DurationMs / 60000.0));
        }

        return new HistoryStats(records.Count, totalWords, streak, avgWpm, minutesSaved);
    }

    public static int WordCount(string s) =>
        s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
}
