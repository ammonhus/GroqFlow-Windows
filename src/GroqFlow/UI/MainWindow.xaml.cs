using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using GroqFlow.App.Dictation;
using GroqFlow.App.Storage;
using GroqFlow.Core;
using GroqFlow.Core.History;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Clipboard = System.Windows.Clipboard;
using ComboBox = System.Windows.Controls.ComboBox;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;

namespace GroqFlow.App.UI;

// The main app window, ported from the Mac MainRootView: sidebar navigation
// over Home (stats + history), Dictionary, Snippets, Style, and Settings.
// Closing hides the window; the app lives in the tray.
public partial class MainWindow : Window
{
    private readonly SettingsStore _settings;
    private readonly VocabStore _vocab;
    private readonly HistoryStore _history;
    private readonly DictationController _controller;

    private List<Snippet> _snippets = new();
    private IReadOnlyList<(string Id, string Name)> _micDevices = Array.Empty<(string, string)>();
    private bool _loading = true;

    // Set by App right before Shutdown so Closing stops hiding and lets go.
    public static bool AllowClose;

    public MainWindow(SettingsStore settings, VocabStore vocab, HistoryStore history,
                      DictationController controller)
    {
        _settings = settings;
        _vocab = vocab;
        _history = history;
        _controller = controller;
        InitializeComponent();

        LoadSettingsControls();
        BuildLanguageGrid();
        BuildStyleCards();
        RebuildDictionary();
        RebuildSnippetList(selectIndex: -1);
        RefreshHome();

        _controller.HistoryChanged += OnHistoryChangedExternally;
        Closed += (_, _) => _controller.HistoryChanged -= OnHistoryChangedExternally;
        Closing += (_, e) =>
        {
            if (AllowClose) return;
            e.Cancel = true;
            Hide();
        };
        _loading = false;
    }

    private void OnHistoryChangedExternally()
    {
        if (Dispatcher.CheckAccess()) { if (IsVisible) RefreshHome(); }
        else Dispatcher.BeginInvoke(() => { if (IsVisible) RefreshHome(); });
    }

    // MARK: navigation

    public void ShowPage(string page)
    {
        var button = page switch
        {
            "settings" => NavSettings,
            "dictionary" => NavDictionary,
            "snippets" => NavSnippets,
            "style" => NavStyle,
            _ => NavHome,
        };
        button.IsChecked = true;
    }

    private void OnNavChanged(object sender, RoutedEventArgs e)
    {
        if (PageHome == null) return; // during InitializeComponent
        PageHome.Visibility = NavHome.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageDictionary.Visibility = NavDictionary.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSnippets.Visibility = NavSnippets.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageStyle.Visibility = NavStyle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (NavHome.IsChecked == true && !_loading) RefreshHome();
    }

    // MARK: Home

    public void RefreshHome()
    {
        var all = _history.All();
        var stats = HistoryStats.Compute(all, DateTime.Now);
        StatWords.Text = stats.TotalWords.ToString("N0");
        StatStreak.Text = stats.StreakDays.ToString("N0");
        StatWpm.Text = stats.AvgWpm.ToString("F0");
        StatSaved.Text = stats.MinutesSaved >= 90 ? $"{stats.MinutesSaved / 60:F1} h" : $"{stats.MinutesSaved:F0} min";
        StatShortcut.Text = ShortDisplay(_settings.ResolvedHotkey().Display);
        EmptySubtitle.Text = $"Hold {ShortDisplay(_settings.ResolvedHotkey().Display)} and speak to get started.";

        var query = SearchBox.Text;
        var rows = string.IsNullOrWhiteSpace(query) ? all : _history.All(query);

        HistoryGroups.Items.Clear();
        if (rows.Count == 0)
        {
            HistoryEmpty.Visibility = Visibility.Visible;
            HistoryScroll.Visibility = Visibility.Collapsed;
            EmptyTitle.Text = string.IsNullOrWhiteSpace(query) ? "No dictations yet" : "No matches";
            return;
        }
        HistoryEmpty.Visibility = Visibility.Collapsed;
        HistoryScroll.Visibility = Visibility.Visible;

        foreach (var group in rows.GroupBy(r => r.Date.Date).OrderByDescending(g => g.Key))
        {
            HistoryGroups.Items.Add(new TextBlock
            {
                Text = GroupTitle(group.Key),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextSecondary"),
                Margin = new Thickness(2, 8, 0, 6),
            });
            foreach (var record in group)
                HistoryGroups.Items.Add(BuildHistoryRow(record));
        }
    }

    private static string GroupTitle(DateTime day)
    {
        if (day == DateTime.Today) return "Today";
        if (day == DateTime.Today.AddDays(-1)) return "Yesterday";
        return day.ToString("MMMM d");
    }

    private static string ShortDisplay(string display) =>
        display.Replace(" (hold both)", "");

    private FrameworkElement BuildHistoryRow(TranscriptRecord record)
    {
        var card = new Border
        {
            Background = (Brush)FindResource("CardBg"),
            BorderBrush = (Brush)FindResource("BorderColor"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 6),
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var textStack = new StackPanel();
        textStack.Children.Add(new TextBlock
        {
            Text = record.Formatted.Length > 0 ? record.Formatted
                 : record.Raw.Length > 0 ? record.Raw : "(no transcript — retry available)",
            FontSize = 13,
            Foreground = (Brush)FindResource("TextPrimary"),
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 56,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var meta = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 0) };
        if (record.Status == "failed")
            meta.Children.Add(MetaText("  Failed", (Brush)FindResource("Warning"), mdl2Prefix: true));
        if (!string.IsNullOrEmpty(record.AppName))
            meta.Children.Add(MetaText(record.AppName!, (Brush)FindResource("TextSecondary")));
        meta.Children.Add(MetaText(record.Date.ToString("h:mm tt"), (Brush)FindResource("TextSecondary")));
        var modeLabel = record.Mode switch
        {
            "command" => "Command",
            "refine" => "Refine",
            "handsFree" => "Hands-free",
            _ => null,
        };
        if (modeLabel != null)
            meta.Children.Add(MetaText(modeLabel, (Brush)FindResource("Accent")));
        textStack.Children.Add(meta);
        grid.Children.Add(textStack);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Top,
            Visibility = Visibility.Hidden,
        };
        Grid.SetColumn(actions, 1);
        actions.Children.Add(RowButton("", "Copy", () => CopyText(
            record.Formatted.Length > 0 ? record.Formatted : record.Raw)));
        actions.Children.Add(RowButton("", "Copy original transcript", () => CopyText(record.Raw)));
        if (record.Status == "failed")
            actions.Children.Add(RowButton("", "Retry", async () => await _controller.RetryAsync(record.Id)));
        actions.Children.Add(RowButton("", "Add correction to dictionary", () => AddCorrection()));
        actions.Children.Add(RowButton("", "Delete", () =>
        {
            _history.Delete(record.Id);
            try { System.IO.File.Delete(System.IO.Path.Combine(HistoryStore.RecoveryDir, $"{record.Id}.wav")); }
            catch { }
            RefreshHome();
        }));
        grid.Children.Add(actions);

        card.Child = grid;
        card.MouseEnter += (_, _) =>
        {
            actions.Visibility = Visibility.Visible;
            card.Background = (Brush)FindResource("InnerCardBg");
        };
        card.MouseLeave += (_, _) =>
        {
            actions.Visibility = Visibility.Hidden;
            card.Background = (Brush)FindResource("CardBg");
        };
        return card;
    }

    private static TextBlock MetaText(string text, Brush brush, bool mdl2Prefix = false)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = 11,
            Foreground = brush,
            Margin = new Thickness(0, 0, 10, 0),
        };
        if (mdl2Prefix) block.FontFamily = new FontFamily("Segoe MDL2 Assets, Segoe UI");
        return block;
    }

    private Button RowButton(string glyph, string tooltip, Action action)
    {
        var button = new Button
        {
            Style = (Style)FindResource("IconButton"),
            Content = glyph,
            ToolTip = tooltip,
        };
        button.Click += (_, _) => action();
        return button;
    }

    private static void CopyText(string text)
    {
        if (!string.IsNullOrEmpty(text))
            Clipboard.SetDataObject(text, copy: true);
    }

    private void AddCorrection()
    {
        var dialog = new CorrectionDialog { Owner = this };
        if (dialog.ShowDialog() == true && dialog.CorrectSpelling.Length > 0)
        {
            _vocab.ReplaceDictionary(_vocab.Entries.Append(new DictionaryEntry(
                dialog.CorrectSpelling, false,
                dialog.HeardAs.Length > 0 ? dialog.HeardAs : null)));
            RebuildDictionary();
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        ClearSearchButton.Visibility = SearchBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshHome();
    }

    private void OnClearSearch(object sender, RoutedEventArgs e) => SearchBox.Text = "";

    private void OnRefreshHistory(object sender, RoutedEventArgs e) => RefreshHome();

    // MARK: Dictionary

    private void RebuildDictionary()
    {
        DictionaryList.Items.Clear();
        var entries = _vocab.Entries;
        DictionaryEmpty.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        for (var i = 0; i < entries.Count; i++)
        {
            var index = i;
            var entry = entries[i];
            var card = new Border
            {
                Background = (Brush)FindResource("CardBg"),
                BorderBrush = (Brush)FindResource("BorderColor"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 6),
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var star = RowButton(entry.Starred ? "" : "",
                entry.Starred ? "Starred (wins conflicts)" : "Star this word", () =>
                {
                    var updated = _vocab.Entries.ToList();
                    updated[index] = updated[index] with { Starred = !updated[index].Starred };
                    _vocab.ReplaceDictionary(updated);
                    RebuildDictionary();
                });
            if (entry.Starred) star.Foreground = (Brush)FindResource("StarYellow");
            star.Margin = new Thickness(0, 0, 8, 0);
            grid.Children.Add(star);

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(textStack, 1);
            textStack.Children.Add(new TextBlock
            {
                Text = entry.Text,
                FontSize = 13,
                Foreground = (Brush)FindResource("TextPrimary"),
            });
            if (!string.IsNullOrEmpty(entry.Misspelling))
                textStack.Children.Add(new TextBlock
                {
                    Text = $"fixes \"{entry.Misspelling}\"",
                    FontSize = 11,
                    Foreground = (Brush)FindResource("TextSecondary"),
                });
            grid.Children.Add(textStack);

            var delete = RowButton("", "Delete", () =>
            {
                var updated = _vocab.Entries.ToList();
                updated.RemoveAt(index);
                _vocab.ReplaceDictionary(updated);
                RebuildDictionary();
            });
            Grid.SetColumn(delete, 2);
            grid.Children.Add(delete);

            card.Child = grid;
            DictionaryList.Items.Add(card);
        }
    }

    private void OnAddWord(object sender, RoutedEventArgs e)
    {
        var word = NewWordBox.Text.Trim();
        if (word.Length == 0) return;
        var misspelling = NewMisspellingBox.Text.Trim();
        _vocab.ReplaceDictionary(_vocab.Entries.Append(new DictionaryEntry(
            word, false, misspelling.Length > 0 ? misspelling : null)));
        NewWordBox.Text = "";
        NewMisspellingBox.Text = "";
        NewWordBox.Focus();
        RebuildDictionary();
    }

    private void OnDictionaryAddKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnAddWord(sender, e);
    }

    // MARK: Snippets

    private void RebuildSnippetList(int selectIndex)
    {
        _snippets = _vocab.Snippets.ToList();
        SnippetList.Items.Clear();
        foreach (var snippet in _snippets)
        {
            var stack = new StackPanel { Margin = new Thickness(2) };
            stack.Children.Add(new TextBlock
            {
                Text = snippet.Trigger.Length > 0 ? snippet.Trigger : "Untitled",
                FontSize = 13,
                Foreground = (Brush)FindResource("TextPrimary"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            stack.Children.Add(new TextBlock
            {
                Text = snippet.Body.Replace('\n', ' '),
                FontSize = 11,
                Foreground = (Brush)FindResource("TextSecondary"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            SnippetList.Items.Add(new ListBoxItem { Content = stack });
        }
        if (selectIndex >= 0 && selectIndex < SnippetList.Items.Count)
            SnippetList.SelectedIndex = selectIndex;
    }

    private void OnSnippetSelected(object sender, SelectionChangedEventArgs e)
    {
        var index = SnippetList.SelectedIndex;
        RemoveSnippetButton.IsEnabled = index >= 0;
        if (index < 0 || index >= _snippets.Count)
        {
            SnippetEditor.Visibility = Visibility.Collapsed;
            SnippetPlaceholder.Visibility = Visibility.Visible;
            return;
        }
        SnippetEditor.Visibility = Visibility.Visible;
        SnippetPlaceholder.Visibility = Visibility.Collapsed;
        SnippetTriggerBox.Text = _snippets[index].Trigger;
        SnippetBodyBox.Text = _snippets[index].Body;
    }

    private void OnAddSnippet(object sender, RoutedEventArgs e)
    {
        _snippets.Add(new Snippet("New snippet", ""));
        PersistSnippets(_snippets.Count - 1);
    }

    private void OnRemoveSnippet(object sender, RoutedEventArgs e)
    {
        var index = SnippetList.SelectedIndex;
        if (index < 0 || index >= _snippets.Count) return;
        _snippets.RemoveAt(index);
        PersistSnippets(-1);
    }

    private void OnSaveSnippet(object sender, RoutedEventArgs e)
    {
        var index = SnippetList.SelectedIndex;
        if (index < 0 || index >= _snippets.Count) return;
        _snippets[index] = new Snippet(SnippetTriggerBox.Text.Trim(), SnippetBodyBox.Text);
        PersistSnippets(index);
    }

    // The store drops rows with an empty trigger or body, so freshly added
    // placeholder snippets live only in the working list until saved complete.
    private void PersistSnippets(int selectIndex)
    {
        _vocab.ReplaceSnippets(_snippets);
        var working = _snippets;
        _snippets = _vocab.Snippets.ToList();
        // Keep unsaved placeholders visible in the session list.
        foreach (var s in working.Where(s => s.Body.Length == 0 && !_snippets.Contains(s)))
            _snippets.Add(s);
        RebuildFromWorking(selectIndex);
    }

    private void RebuildFromWorking(int selectIndex)
    {
        var keep = _snippets;
        SnippetList.Items.Clear();
        foreach (var snippet in keep)
        {
            var stack = new StackPanel { Margin = new Thickness(2) };
            stack.Children.Add(new TextBlock
            {
                Text = snippet.Trigger.Length > 0 ? snippet.Trigger : "Untitled",
                FontSize = 13,
                Foreground = (Brush)FindResource("TextPrimary"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            stack.Children.Add(new TextBlock
            {
                Text = snippet.Body.Replace('\n', ' '),
                FontSize = 11,
                Foreground = (Brush)FindResource("TextSecondary"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            SnippetList.Items.Add(new ListBoxItem { Content = stack });
        }
        if (selectIndex >= 0 && selectIndex < SnippetList.Items.Count)
            SnippetList.SelectedIndex = selectIndex;
    }

    // MARK: Style

    private static readonly (StyleCategory Category, string Key)[] StyleKeys =
    {
        (StyleCategory.PersonalMessaging, "personalMessaging"),
        (StyleCategory.WorkMessaging, "workMessaging"),
        (StyleCategory.Email, "email"),
        (StyleCategory.Code, "code"),
        (StyleCategory.Other, "other"),
    };

    private static readonly (string Id, string Display, string Preview)[] Presets =
    {
        ("veryCasual", "Very Casual", "hey i just finished the report and i think it looks great can you take a look"),
        ("casual", "Casual", "Hey I just finished the report and I think it looks great, can you take a look"),
        ("excited", "Excited", "Hey! I just finished the report and I think it looks great! Can you take a look!"),
        ("formal", "Formal", "Hey, I just finished the report, and I think it looks great. Can you take a look?"),
    };

    private void BuildStyleCards()
    {
        foreach (var (category, key) in StyleKeys)
        {
            var card = new Border { Style = (Style)FindResource("Card"), Margin = new Thickness(0, 0, 0, 10) };
            var stack = new StackPanel();

            var header = new DockPanel();
            var combo = new ComboBox { Width = 150, HorizontalAlignment = HorizontalAlignment.Right };
            foreach (var preset in Presets) combo.Items.Add(preset.Display);
            var currentId = _settings.Current.StylePresets.TryGetValue(key, out var v) ? v : "formal";
            combo.SelectedIndex = Math.Max(0, Array.FindIndex(Presets, p => p.Id == currentId));
            DockPanel.SetDock(combo, Dock.Right);
            header.Children.Add(combo);
            header.Children.Add(new TextBlock
            {
                Text = category.DisplayName(),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimary"),
                VerticalAlignment = VerticalAlignment.Center,
            });
            stack.Children.Add(header);

            var preview = new TextBlock
            {
                Text = Presets[combo.SelectedIndex].Preview,
                FontSize = 12,
                Foreground = (Brush)FindResource("TextSecondary"),
                TextWrapping = TextWrapping.Wrap,
            };
            var previewCard = new Border
            {
                Style = (Style)FindResource("InnerCard"),
                Margin = new Thickness(0, 10, 0, 0),
                Child = preview,
            };
            stack.Children.Add(previewCard);

            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedIndex < 0) return;
                preview.Text = Presets[combo.SelectedIndex].Preview;
                if (_loading) return;
                _settings.Current.StylePresets[key] = Presets[combo.SelectedIndex].Id;
                _settings.Save();
            };

            card.Child = stack;
            StyleCards.Children.Add(card);
        }
    }

    // MARK: Settings

    private void LoadSettingsControls()
    {
        SmartFormattingBox.IsChecked = _settings.Current.SmartFormatting;
        ContextAwarenessBox.IsChecked = _settings.Current.ContextAwareness;
        TypeInsteadBox.IsChecked = _settings.Current.TypeInsteadOfPaste;
        WhisperBoostBox.IsChecked = _settings.Current.WhisperBoost;
        SoundsBox.IsChecked = _settings.Current.SoundsEnabled;
        FlowBarBox.IsChecked = _settings.Current.ShowFlowBar;
        LaunchAtLoginBox.IsChecked = _settings.Current.LaunchAtLogin;
        AutoDetectBox.IsChecked = _settings.Current.AutoDetectLanguage;

        HotkeyBox.ItemsSource = HotkeyOption.All.Select(o => o.Display);
        HotkeyBox.SelectedIndex = Array.IndexOf(HotkeyOption.All, _settings.ResolvedHotkey());

        _micDevices = Audio.AudioRecorder.InputDevices();
        MicBox.ItemsSource = new[] { "System Default" }.Concat(_micDevices.Select(d => d.Name));
        var micIndex = _micDevices.ToList().FindIndex(d => d.Id == _settings.Current.MicDeviceId);
        MicBox.SelectedIndex = micIndex >= 0 ? micIndex + 1 : 0;

        KeyValidation.Text = string.IsNullOrEmpty(CredentialStore.ReadApiKey())
            ? "No key saved. Paste your key from console.groq.com."
            : "A key is saved in Windows Credential Manager. Enter a new one to replace it.";
        VersionRun.Text = "1.0";
    }

    private static readonly (string Code, string Name)[] Languages =
    {
        ("en", "English"), ("es", "Spanish"), ("fr", "French"), ("de", "German"),
        ("it", "Italian"), ("pt", "Portuguese"), ("nl", "Dutch"), ("ru", "Russian"),
        ("zh", "Chinese"), ("ja", "Japanese"), ("ko", "Korean"), ("ar", "Arabic"),
        ("hi", "Hindi"), ("tr", "Turkish"), ("pl", "Polish"), ("sv", "Swedish"),
        ("da", "Danish"), ("no", "Norwegian"), ("fi", "Finnish"), ("cs", "Czech"),
        ("el", "Greek"), ("he", "Hebrew"), ("th", "Thai"), ("vi", "Vietnamese"),
        ("id", "Indonesian"), ("ms", "Malay"), ("uk", "Ukrainian"), ("ro", "Romanian"),
        ("hu", "Hungarian"), ("bg", "Bulgarian"), ("hr", "Croatian"), ("sk", "Slovak"),
        ("ca", "Catalan"), ("tl", "Tagalog"), ("fa", "Persian"), ("ta", "Tamil"),
        ("ur", "Urdu"), ("bn", "Bengali"), ("mr", "Marathi"), ("sw", "Swahili"),
    };

    private void BuildLanguageGrid()
    {
        foreach (var (code, name) in Languages)
        {
            var box = new CheckBox
            {
                Content = name,
                FontSize = 12,
                Margin = new Thickness(0, 2, 8, 2),
                IsChecked = _settings.Current.Languages.Contains(code),
            };
            box.Checked += (_, _) => SetLanguage(code, true);
            box.Unchecked += (_, _) => SetLanguage(code, false);
            LanguageGrid.Children.Add(box);
        }
        LanguageScroll.Visibility = _settings.Current.AutoDetectLanguage
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetLanguage(string code, bool on)
    {
        if (_loading) return;
        if (on && !_settings.Current.Languages.Contains(code))
            _settings.Current.Languages.Add(code);
        if (!on)
            _settings.Current.Languages.Remove(code);
        _settings.Save();
    }

    private async void OnSaveKey(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Password.Trim();
        if (key.Length == 0)
        {
            SetKeyStatus("Enter a key first.", ok: false);
            return;
        }
        ValidateKeyButton.IsEnabled = false;
        SetKeyStatus("Checking…", ok: true);
        try
        {
            var valid = await new Core.Groq.GroqApi(key).ValidateKeyAsync();
            if (!valid)
            {
                SetKeyStatus("That key was rejected by the Groq API.", ok: false);
                return;
            }
            CredentialStore.WriteApiKey(key);
            _settings.Current.OnboardingComplete = true;
            _settings.Save();
            KeyBox.Clear();
            SetKeyStatus("Key validated and saved.", ok: true);
        }
        catch (Exception ex)
        {
            SetKeyStatus($"Could not save the key: {ex.Message}", ok: false);
        }
        finally
        {
            ValidateKeyButton.IsEnabled = true;
        }
    }

    private void SetKeyStatus(string message, bool ok)
    {
        KeyValidation.Text = message;
        KeyValidation.Foreground = ok ? (Brush)FindResource("Ok") : (Brush)FindResource("Danger");
    }

    private void OnHotkeyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || HotkeyBox.SelectedIndex < 0) return;
        _settings.Current.Hotkey = HotkeyOption.All[HotkeyBox.SelectedIndex].Id;
        _settings.Save();
        StatShortcut.Text = ShortDisplay(_settings.ResolvedHotkey().Display);
    }

    private void OnMicChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || MicBox.SelectedIndex < 0) return;
        _settings.Current.MicDeviceId =
            MicBox.SelectedIndex == 0 ? null : _micDevices[MicBox.SelectedIndex - 1].Id;
        _settings.Save();
    }

    private void OnToggleChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.Current.SmartFormatting = SmartFormattingBox.IsChecked == true;
        _settings.Current.ContextAwareness = ContextAwarenessBox.IsChecked == true;
        _settings.Current.TypeInsteadOfPaste = TypeInsteadBox.IsChecked == true;
        _settings.Current.WhisperBoost = WhisperBoostBox.IsChecked == true;
        _settings.Current.SoundsEnabled = SoundsBox.IsChecked == true;
        _settings.Current.ShowFlowBar = FlowBarBox.IsChecked == true;
        _settings.Current.LaunchAtLogin = LaunchAtLoginBox.IsChecked == true;
        _settings.Current.AutoDetectLanguage = AutoDetectBox.IsChecked == true;
        LanguageScroll.Visibility = _settings.Current.AutoDetectLanguage
            ? Visibility.Collapsed : Visibility.Visible;
        _settings.Save();
    }
}
