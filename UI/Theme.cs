using Microsoft.Win32;

namespace BatteryTracker.UI;

/// <summary>Windows açık/koyu temasına uyan renkler.</summary>
public sealed record Theme(Color Back, Color Card, Color Text, Color Muted, Color Track, Color Border)
{
    public static Color Good => Color.FromArgb(46, 160, 67);
    public static Color Warn => Color.FromArgb(214, 145, 20);
    public static Color Bad => Color.FromArgb(218, 54, 51);
    public static Color Charge => Color.FromArgb(56, 132, 255);

    public static Color ForPercent(int? p, bool charging) =>
        charging ? Charge : p is null ? Color.Gray : p <= 20 ? Bad : p <= 50 ? Warn : Good;

    public static bool IsDark()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    public static Theme Current() => IsDark()
        ? new Theme(Color.FromArgb(32, 32, 32), Color.FromArgb(43, 43, 43), Color.FromArgb(240, 240, 240),
                    Color.FromArgb(160, 160, 160), Color.FromArgb(70, 70, 70), Color.FromArgb(60, 60, 60))
        : new Theme(Color.FromArgb(243, 243, 243), Color.White, Color.FromArgb(25, 25, 25),
                    Color.FromArgb(105, 105, 105), Color.FromArgb(222, 222, 222), Color.FromArgb(225, 225, 225));
}
