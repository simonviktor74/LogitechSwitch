using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace LogiSwitch.Tray.Tray;

/// <summary>Draws the tray icon: a rounded tile with this computer's channel number.</summary>
public static class TrayIconRenderer
{
    static readonly Color Active = Color.FromArgb(0x1F, 0x6F, 0xEB);
    static readonly Color Idle = Color.FromArgb(0x6B, 0x72, 0x80);

    /// <param name="channel">Channel to show, or null for a dash.</param>
    /// <param name="active">Blue when following, grey when paused or the keyboard is elsewhere.</param>
    public static Icon Render(int? channel, bool active)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            using var path = RoundedRect(new Rectangle(1, 1, size - 3, size - 3), 7);
            using var fill = new SolidBrush(active ? Active : Idle);
            g.FillPath(fill, path);

            using var font = new Font("Segoe UI", 17, FontStyle.Bold, GraphicsUnit.Pixel);
            using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(channel?.ToString() ?? "–", font, Brushes.White, new RectangleF(0, 0, size - 1, size), format);
        }

        var handle = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }

    static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("user32.dll")]
    static extern bool DestroyIcon(IntPtr handle);
}
