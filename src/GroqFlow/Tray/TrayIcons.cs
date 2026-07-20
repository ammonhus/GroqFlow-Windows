using System.Drawing;
using System.Drawing.Drawing2D;

namespace GroqFlow.App.Tray;

// Tray icons drawn at runtime (no binary assets): a filled microphone-ish dot
// whose color tracks state. Icons are created once and cached for the app's life.
public static class TrayIcons
{
    public static readonly Icon Idle = Draw(Color.FromArgb(0xE0, 0xE0, 0xE0));
    public static readonly Icon Recording = Draw(Color.FromArgb(0xFF, 0x52, 0x52));
    public static readonly Icon Processing = Draw(Color.FromArgb(0xFF, 0xB3, 0x40));

    private static Icon Draw(Color color)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var fill = new SolidBrush(color);
            using var outline = new Pen(Color.FromArgb(0x40, 0x40, 0x40), 2);
            // Mic capsule
            g.FillEllipse(fill, 10, 4, 12, 16);
            g.DrawEllipse(outline, 10, 4, 12, 16);
            // Stand
            g.DrawArc(outline, 7, 8, 18, 16, 20, 140);
            g.DrawLine(outline, 16, 24, 16, 28);
            g.DrawLine(outline, 11, 28, 21, 28);
        }
        // GetHicon leaks an unmanaged handle unless destroyed, but these three
        // icons live for the entire process — an intentional one-time cost.
        return Icon.FromHandle(bmp.GetHicon());
    }
}
