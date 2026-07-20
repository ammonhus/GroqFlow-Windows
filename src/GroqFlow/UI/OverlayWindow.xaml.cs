using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Color = System.Windows.Media.Color;

namespace GroqFlow.App.UI;

// Minimal on-screen HUD: shows recording/processing state near the bottom of
// the primary screen and flashes transient error messages. Never takes focus —
// stealing focus would redirect the paste away from the user's app.
public partial class OverlayWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    private const int BarCount = 14;

    private readonly DispatcherTimer _hideTimer;
    private readonly DispatcherTimer _waveTimer;
    private readonly System.Windows.Shapes.Rectangle[] _bars = new System.Windows.Shapes.Rectangle[BarCount];
    private readonly float[] _levels = new float[BarCount];

    // Supplies the recorder's current 0..1 level while recording.
    public Func<float>? LevelProvider { get; set; }

    public OverlayWindow()
    {
        InitializeComponent();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); Hide(); };

        for (var i = 0; i < BarCount; i++)
        {
            _bars[i] = new System.Windows.Shapes.Rectangle
            {
                Width = 3,
                Height = 3,
                RadiusX = 1.5,
                RadiusY = 1.5,
                Margin = new Thickness(1, 0, 1, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8)),
            };
            Bars.Children.Add(_bars[i]);
        }
        _waveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _waveTimer.Tick += (_, _) => TickWaveform();
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            _ = SetWindowLong(handle, GWL_EXSTYLE,
                GetWindowLong(handle, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        };
        Loaded += (_, _) => PositionBottomCenter();
    }

    public void ShowRecording() => ShowRecording("Recording… release to finish");

    public void ShowRecording(string message)
    {
        _hideTimer.Stop();
        Dot.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x52, 0x52));
        Message.Text = message;
        StartWaveform();
        ShowPositioned();
    }

    public void ShowProcessing()
    {
        _hideTimer.Stop();
        StopWaveform();
        Dot.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0xB3, 0x40));
        Message.Text = "Transcribing…";
        ShowPositioned();
    }

    public void Flash(string message)
    {
        StopWaveform();
        Dot.Fill = new SolidColorBrush(Color.FromRgb(0x90, 0x90, 0x90));
        Message.Text = message;
        ShowPositioned();
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    public void HideNow()
    {
        _hideTimer.Stop();
        StopWaveform();
        Hide();
    }

    // MARK: waveform

    private void StartWaveform()
    {
        if (LevelProvider == null) return;
        Array.Clear(_levels);
        Bars.Visibility = Visibility.Visible;
        _waveTimer.Start();
    }

    private void StopWaveform()
    {
        _waveTimer.Stop();
        Bars.Visibility = Visibility.Collapsed;
    }

    // Scrolls the recent level history across the bars, newest on the right.
    private void TickWaveform()
    {
        Array.Copy(_levels, 1, _levels, 0, BarCount - 1);
        _levels[^1] = LevelProvider?.Invoke() ?? 0;
        for (var i = 0; i < BarCount; i++)
            _bars[i].Height = 3 + _levels[i] * 15;
    }

    private void ShowPositioned()
    {
        Show();
        PositionBottomCenter();
    }

    private void PositionBottomCenter()
    {
        var area = SystemParameters.WorkArea;
        UpdateLayout();
        Left = area.Left + (area.Width - ActualWidth) / 2;
        Top = area.Bottom - ActualHeight - 24;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
