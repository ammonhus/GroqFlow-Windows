using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Brushes = System.Windows.Media.Brushes;
using Point = System.Windows.Point;
using Color = System.Windows.Media.Color;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace GroqFlow.App.UI;

// The flow bar, ported from the Mac FlowBarView/WaveformView: a floating
// bottom-center HUD that never takes focus. Idle shows a tiny translucent
// pill (tap toggles hands-free); recording shows only the live waveform in a
// dark capsule (purple accent in command/refine); processing shows a shimmer
// sweep; transient errors flash as text and auto-clear back to the state view.
public partial class OverlayWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_NOACTIVATE = 0x08000000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    private const int BarCount = 24;
    private const double WaveWidth = 92, WaveHeight = 15;
    private const double BarWidth = 2.0, BarSpacing = 1.9;
    private const double BottomMargin = 28; // matches the Mac FlowBarController

    private static readonly Color RecordAccent = Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF); // white 95%
    private static readonly Color CommandAccent = Color.FromRgb(0xA3, 0x75, 0xFC);       // Mac purple

    private enum Visual { Hidden, Idle, Recording, Processing }

    private readonly DispatcherTimer _flashTimer;
    private readonly DispatcherTimer _waveTimer;
    private readonly Rectangle[] _bars = new Rectangle[BarCount];
    private readonly double[] _levels = new double[BarCount];
    private readonly Random _random = new();
    private Visual _state = Visual.Hidden;

    // Supplies the recorder's current 0..1 level while recording.
    public Func<float>? LevelProvider { get; set; }

    // Mirrors the showFlowBar setting: whether the idle pill stays on screen.
    public bool ShowIdlePill { get; set; } = true;

    // Raised when the idle pill is clicked (hands-free toggle).
    public event Action? IdleTapped;

    public OverlayWindow()
    {
        InitializeComponent();

        _flashTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _flashTimer.Tick += (_, _) => { _flashTimer.Stop(); ApplyState(); };

        _waveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _waveTimer.Tick += (_, _) => TickWaveform();

        for (var i = 0; i < BarCount; i++)
        {
            _bars[i] = new Rectangle
            {
                Width = BarWidth,
                Height = 2,
                RadiusX = BarWidth / 2,
                RadiusY = BarWidth / 2,
                Fill = new SolidColorBrush(RecordAccent),
            };
            System.Windows.Controls.Canvas.SetLeft(_bars[i], i * (BarWidth + BarSpacing));
            System.Windows.Controls.Canvas.SetTop(_bars[i], (WaveHeight - 2) / 2);
            WaveCanvas.Children.Add(_bars[i]);
        }

        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            _ = SetWindowLong(handle, GWL_EXSTYLE,
                GetWindowLong(handle, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        };
        Loaded += (_, _) => PositionBottomCenter();
    }

    // MARK: state entry points

    public void ShowIdle()
    {
        _state = Visual.Idle;
        if (!_flashTimer.IsEnabled) ApplyState();
    }

    public void ShowRecording(bool commandAccent)
    {
        _state = Visual.Recording;
        _flashTimer.Stop();

        var accent = commandAccent ? CommandAccent : RecordAccent;
        var brush = new SolidColorBrush(accent);
        foreach (var bar in _bars) bar.Fill = brush;
        RecordingCapsule.BorderBrush = commandAccent
            ? new SolidColorBrush(CommandAccent)
            : Brushes.Transparent;

        ApplyState();
    }

    public void ShowProcessing()
    {
        _state = Visual.Processing;
        if (!_flashTimer.IsEnabled) ApplyState();
    }

    // Brief transient message (errors/hints); reverts to the state view after 2.5 s.
    public void Flash(string message)
    {
        FlashText.Text = message;
        SetVisible(FlashCapsule);
        StopWaveform();
        StopShimmer();
        _flashTimer.Stop();
        _flashTimer.Start();
        ShowPositioned();
    }

    public void HideNow()
    {
        _flashTimer.Stop();
        _state = Visual.Hidden;
        ApplyState();
    }

    // MARK: state rendering

    private void ApplyState()
    {
        switch (_state)
        {
            case Visual.Idle when ShowIdlePill:
                SetVisible(IdlePill);
                StopWaveform();
                StopShimmer();
                ShowPositioned();
                break;
            case Visual.Idle:
            case Visual.Hidden:
                StopWaveform();
                StopShimmer();
                Hide();
                break;
            case Visual.Recording:
                SetVisible(RecordingCapsule);
                StopShimmer();
                StartWaveform();
                ShowPositioned();
                break;
            case Visual.Processing:
                SetVisible(ProcessingCapsule);
                StopWaveform();
                StartShimmer();
                ShowPositioned();
                break;
        }
    }

    private FrameworkElement? _visible;

    private void SetVisible(FrameworkElement element)
    {
        if (ReferenceEquals(element, _visible) && element.Visibility == Visibility.Visible)
            return;
        _visible = element;

        IdlePill.Visibility = ReferenceEquals(element, IdlePill) ? Visibility.Visible : Visibility.Collapsed;
        RecordingCapsule.Visibility = ReferenceEquals(element, RecordingCapsule) ? Visibility.Visible : Visibility.Collapsed;
        ProcessingCapsule.Visibility = ReferenceEquals(element, ProcessingCapsule) ? Visibility.Visible : Visibility.Collapsed;
        FlashCapsule.Visibility = ReferenceEquals(element, FlashCapsule) ? Visibility.Visible : Visibility.Collapsed;

        // Entrance transitions, matching the Mac bar: recording scales in from
        // 0.85, flash from 0.9, pill/shimmer just fade. BackEase overshoots a
        // touch like the Mac spring (response 0.32, damping 0.82).
        var fromScale = ReferenceEquals(element, RecordingCapsule) ? 0.85
                      : ReferenceEquals(element, FlashCapsule) ? 0.9
                      : 1.0;
        AnimateIn(element, fromScale);
    }

    private static void AnimateIn(FrameworkElement element, double fromScale)
    {
        element.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });

        if (fromScale >= 1.0) return;
        var scale = new ScaleTransform(fromScale, fromScale);
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = scale;
        var grow = new DoubleAnimation(fromScale, 1, TimeSpan.FromMilliseconds(320))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 },
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    private void OnIdlePillClick(object sender, System.Windows.Input.MouseButtonEventArgs e) =>
        IdleTapped?.Invoke();

    // MARK: waveform (port of WaveformView.advance)

    private readonly double[] _displayed = new double[BarCount];

    private void StartWaveform()
    {
        for (var i = 0; i < BarCount; i++) _levels[i] = _displayed[i] = 0.04;
        _waveTimer.Start();
    }

    private void StopWaveform() => _waveTimer.Stop();

    // New samples enter from the right and scroll left; silence reads as a
    // near-flat jittering line, speech scales with the smoothed level.
    private void TickWaveform()
    {
        var level = Math.Clamp(LevelProvider?.Invoke() ?? 0, 0f, 1f);
        var value = level <= 0.03
            ? _random.NextDouble() * 0.04 + 0.02
            : Math.Min(1.0, level * (0.65 + _random.NextDouble() * 0.35));

        Array.Copy(_levels, 1, _levels, 0, BarCount - 1);
        _levels[^1] = value;

        // Ease each bar toward its target (~80 ms settle at 30 fps), the WPF
        // stand-in for the Mac WaveformView's easeOut(0.08) per update.
        for (var i = 0; i < BarCount; i++)
        {
            _displayed[i] += (_levels[i] - _displayed[i]) * 0.55;
            var h = Math.Max(2, _displayed[i] * WaveHeight);
            _bars[i].Height = h;
            System.Windows.Controls.Canvas.SetTop(_bars[i], (WaveHeight - h) / 2);
        }
    }

    // MARK: processing shimmer

    private void StartShimmer()
    {
        var sweep = new DoubleAnimation(-30, 96, TimeSpan.FromSeconds(1.0))
        {
            RepeatBehavior = RepeatBehavior.Forever,
        };
        ShimmerShift.BeginAnimation(TranslateTransform.XProperty, sweep);
    }

    private void StopShimmer() =>
        ShimmerShift.BeginAnimation(TranslateTransform.XProperty, null);

    // MARK: placement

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
        Top = area.Bottom - ActualHeight - BottomMargin;
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
