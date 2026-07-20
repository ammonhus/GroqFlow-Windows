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

    private readonly DispatcherTimer _hideTimer;

    public OverlayWindow()
    {
        InitializeComponent();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _hideTimer.Tick += (_, _) => { _hideTimer.Stop(); Hide(); };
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
        ShowPositioned();
    }

    public void ShowProcessing()
    {
        _hideTimer.Stop();
        Dot.Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0xB3, 0x40));
        Message.Text = "Transcribing…";
        ShowPositioned();
    }

    public void Flash(string message)
    {
        Dot.Fill = new SolidColorBrush(Color.FromRgb(0x90, 0x90, 0x90));
        Message.Text = message;
        ShowPositioned();
        _hideTimer.Stop();
        _hideTimer.Start();
    }

    public void HideNow()
    {
        _hideTimer.Stop();
        Hide();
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
