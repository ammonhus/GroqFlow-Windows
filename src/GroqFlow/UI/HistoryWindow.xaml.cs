using System.Windows;
using System.Windows.Controls;
using GroqFlow.App.Dictation;
using GroqFlow.App.Storage;
using GroqFlow.Core;
using GroqFlow.Core.History;
using Clipboard = System.Windows.Clipboard;

namespace GroqFlow.App.UI;

// History list with usage stats, search, retry of failed dictations, and the
// auto-learn entry point (add a heard-as -> correct-spelling pair from a row).
public partial class HistoryWindow : Window
{
    private readonly HistoryStore _history;
    private readonly VocabStore _vocab;
    private readonly DictationController _controller;

    public HistoryWindow(HistoryStore history, VocabStore vocab, DictationController controller)
    {
        _history = history;
        _vocab = vocab;
        _controller = controller;
        InitializeComponent();
        _controller.HistoryChanged += Refresh;
        Closed += (_, _) => _controller.HistoryChanged -= Refresh;
        Refresh();
    }

    public void Refresh()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(Refresh);
            return;
        }

        var all = _history.All();
        var stats = HistoryStats.Compute(all, DateTime.Now);
        StatDictations.Text = stats.TotalDictations.ToString("N0");
        StatWords.Text = stats.TotalWords.ToString("N0");
        StatWpm.Text = stats.AvgWpm.ToString("F0");
        StatStreak.Text = stats.StreakDays.ToString("N0");
        StatSaved.Text = stats.MinutesSaved >= 90
            ? $"{stats.MinutesSaved / 60:F1} h"
            : $"{stats.MinutesSaved:F0} min";

        var query = SearchBox.Text;
        var rows = (string.IsNullOrWhiteSpace(query) ? all : _history.All(query))
            .Select(r => new Row(r))
            .ToList();
        Grid.ItemsSource = rows;
    }

    private Row? Selected => Grid.SelectedItem as Row;

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => Refresh();

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) =>
        RetryButton.IsEnabled = Selected?.Record.Status == "failed" || Selected != null;

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        var text = Selected?.Record.Formatted;
        if (string.IsNullOrEmpty(text)) text = Selected?.Record.Raw;
        if (!string.IsNullOrEmpty(text))
            Clipboard.SetDataObject(text, copy: true);
    }

    private async void OnRetry(object sender, RoutedEventArgs e)
    {
        if (Selected == null) return;
        RetryButton.IsEnabled = false;
        try
        {
            await _controller.RetryAsync(Selected.Record.Id);
        }
        finally
        {
            RetryButton.IsEnabled = true;
            Refresh();
        }
    }

    private void OnAddCorrection(object sender, RoutedEventArgs e)
    {
        var dialog = new CorrectionDialog { Owner = this };
        if (dialog.ShowDialog() == true && dialog.CorrectSpelling.Length > 0)
        {
            _vocab.ReplaceDictionary(_vocab.Entries.Append(new DictionaryEntry(
                dialog.CorrectSpelling,
                Starred: false,
                Misspelling: dialog.HeardAs.Length > 0 ? dialog.HeardAs : null)));
        }
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (Selected == null) return;
        _history.Delete(Selected.Record.Id);
        var wavPath = System.IO.Path.Combine(HistoryStore.RecoveryDir, $"{Selected.Record.Id}.wav");
        try { System.IO.File.Delete(wavPath); } catch { }
        Refresh();
    }

    public sealed class Row
    {
        public TranscriptRecord Record { get; }
        public Row(TranscriptRecord record) => Record = record;

        public string When => Record.Date.ToString("MMM d, h:mm tt");
        public string App => Record.ProcessName ?? "";
        public string Text => Record.Status == "failed" && Record.Formatted.Length == 0
            ? (Record.Raw.Length > 0 ? Record.Raw : "(no transcript — retry available)")
            : Record.Formatted;
        public string Mode => Record.Mode switch
        {
            "handsFree" => "hands-free",
            "command" => "command",
            "refine" => "refine",
            _ => "push-to-talk",
        };
        public string Status => Record.Status;
    }
}
