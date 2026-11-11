using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace BatteryTracker.UI;

/// <summary>Tepsi ikonunu en düşük pil yüzdesini gösteren küçük bir rozet olarak çizer.</summary>
public static class TrayIconRenderer
{
    public static Icon Render(int? percent, bool charging)
    {
        int size = Math.Max(16, SystemInformation.SmallIconSize.Width) * 2; // keskin olsun diye büyük çiz
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);

            var color = Theme.ForPercent(percent, charging);
            float r = size * 0.22f;
            var rect = new RectangleF(0, size * 0.08f, size - 1, size * 0.84f);
            using (var path = RoundRect(rect, r))
            using (var b = new SolidBrush(color))
                g.FillPath(b, path);

            string text = percent is null ? "?" : percent >= 100 ? "F" : percent.Value.ToString();
            float fontSize = size * (text.Length >= 2 ? 0.56f : 0.66f);
            using var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(text, font, Brushes.White, new RectangleF(0, size * 0.04f, size, size), sf);
        }
        IntPtr h = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(h).Clone(); }
        finally { DestroyIcon(h); }
    }

    static GraphicsPath RoundRect(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
}
