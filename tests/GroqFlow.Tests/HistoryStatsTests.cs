using GroqFlow.Core;
using GroqFlow.Core.History;
using Xunit;

namespace GroqFlow.Tests;

public class HistoryStatsTests
{
    private static TranscriptRecord Rec(string formatted, int durationMs, string status = "ok",
                                        DateTime? date = null) =>
        new(0, date ?? new DateTime(2026, 7, 20, 12, 0, 0), "raw", formatted,
            null, null, durationMs, "pushToTalk", status);

    private static readonly DateTime Today = new(2026, 7, 20);

    [Fact]
    public void EmptyHistoryIsAllZero()
    {
        var stats = HistoryStats.Compute(Array.Empty<TranscriptRecord>(), Today);
        Assert.Equal(0, stats.TotalDictations);
        Assert.Equal(0, stats.TotalWords);
        Assert.Equal(0, stats.StreakDays);
        Assert.Equal(0, stats.AvgWpm);
        Assert.Equal(0, stats.MinutesSaved);
    }

    [Fact]
    public void CountsWordsAcrossRecords()
    {
        var stats = HistoryStats.Compute(new[]
        {
            Rec("one two three", 3000),
            Rec("four five", 2000),
        }, Today);
        Assert.Equal(5, stats.TotalWords);
        Assert.Equal(2, stats.TotalDictations);
    }

    [Fact]
    public void WpmIsPerDictationAverage()
    {
        // 10 words in 6 s = 100 WPM; 10 words in 12 s = 50 WPM; mean 75.
        var ten = string.Join(' ', Enumerable.Repeat("word", 10));
        var stats = HistoryStats.Compute(new[] { Rec(ten, 6000), Rec(ten, 12000) }, Today);
        Assert.Equal(75.0, stats.AvgWpm, 3);
    }

    [Fact]
    public void FailedAndZeroDurationRowsExcludedFromWpm()
    {
        var stats = HistoryStats.Compute(new[]
        {
            Rec("one two three four five six seven eight nine ten", 6000),
            Rec("ignored words here", 0),
            Rec("also ignored", 5000, status: "failed"),
        }, Today);
        Assert.Equal(100.0, stats.AvgWpm, 3);
    }

    [Fact]
    public void StreakCountsBackFromToday()
    {
        var stats = HistoryStats.Compute(new[]
        {
            Rec("a", 1000, date: Today.AddHours(9)),
            Rec("b", 1000, date: Today.AddDays(-1).AddHours(20)),
            Rec("c", 1000, date: Today.AddDays(-2)),
            Rec("d", 1000, date: Today.AddDays(-5)), // gap breaks the streak
        }, Today);
        Assert.Equal(3, stats.StreakDays);
    }

    [Fact]
    public void StreakIsZeroWithoutADictationToday()
    {
        var stats = HistoryStats.Compute(new[]
        {
            Rec("a", 1000, date: Today.AddDays(-1)),
        }, Today);
        Assert.Equal(0, stats.StreakDays);
    }

    [Fact]
    public void MinutesSavedComparesToTypingAt40Wpm()
    {
        // 40 words dictated in 30 s: typing would take 1 min, saving 0.5 min.
        var forty = string.Join(' ', Enumerable.Repeat("word", 40));
        var stats = HistoryStats.Compute(new[] { Rec(forty, 30000) }, Today);
        Assert.Equal(0.5, stats.MinutesSaved, 3);
    }

    [Fact]
    public void SlowDictationNeverCountsNegative()
    {
        // 2 words in 60 s: typing would take 3 s — slower than typing, clamps to 0.
        var stats = HistoryStats.Compute(new[] { Rec("two words", 60000) }, Today);
        Assert.Equal(0, stats.MinutesSaved);
    }
}
