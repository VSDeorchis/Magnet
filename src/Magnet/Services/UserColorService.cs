using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;

namespace Magnet.Services;

public static class UserColorService
{
    public static Brush BrushFor(string identityKey)
    {
        return FrozenBrush(ColorFor(identityKey, ThemeManager.IsDarkTheme));
    }

    public static Brush BubbleBrushFor(string identityKey)
    {
        return FrozenBrush(BubbleColorFor(identityKey, ThemeManager.IsDarkTheme));
    }

    public static Brush BubbleBorderBrushFor(string identityKey)
    {
        return FrozenBrush(BubbleBorderColorFor(identityKey, ThemeManager.IsDarkTheme));
    }

    public static Color ColorFor(string identityKey, bool useDarkTheme)
    {
        var (hue, saturation, lightnessVariation) = ColorComponentsFor(identityKey);
        var lightness = useDarkTheme
            ? Math.Clamp(0.64 + lightnessVariation, 0.60, 0.70)
            : Math.Clamp(0.38 + lightnessVariation, 0.34, 0.43);
        var background = useDarkTheme ? Color.FromRgb(30, 41, 59) : Colors.White;

        for (var step = 0; step < 48; step++)
        {
            var color = HslToColor(hue, saturation, lightness);
            if (ContrastRatio(color, background) >= 4.0)
            {
                return color;
            }

            lightness += useDarkTheme ? 0.01 : -0.01;
            lightness = useDarkTheme
                ? Math.Min(lightness, 0.82)
                : Math.Max(lightness, 0.16);
        }

        return HslToColor(hue, saturation, lightness);
    }

    public static Color BubbleColorFor(string identityKey, bool useDarkTheme)
    {
        var (hue, saturation, lightnessVariation) = ColorComponentsFor(identityKey);
        var lightness = useDarkTheme
            ? Math.Clamp(0.22 + lightnessVariation / 2.0, 0.19, 0.26)
            : Math.Clamp(0.88 + lightnessVariation / 2.0, 0.85, 0.91);
        var bubbleSaturation = useDarkTheme
            ? Math.Clamp(saturation - 0.18, 0.48, 0.68)
            : Math.Clamp(saturation - 0.10, 0.56, 0.74);
        var foreground = useDarkTheme ? Color.FromRgb(248, 250, 252) : Color.FromRgb(17, 24, 39);

        for (var step = 0; step < 48; step++)
        {
            var color = HslToColor(hue, bubbleSaturation, lightness);
            if (ContrastRatio(color, foreground) >= 4.5)
            {
                return color;
            }

            lightness = useDarkTheme
                ? Math.Max(0.08, lightness - 0.01)
                : Math.Min(0.97, lightness + 0.01);
        }

        return HslToColor(hue, bubbleSaturation, lightness);
    }

    public static Color BubbleBorderColorFor(string identityKey, bool useDarkTheme)
    {
        var (hue, saturation, lightnessVariation) = ColorComponentsFor(identityKey);
        var lightness = useDarkTheme
            ? Math.Clamp(0.43 + lightnessVariation, 0.39, 0.49)
            : Math.Clamp(0.66 + lightnessVariation, 0.61, 0.71);
        return HslToColor(hue, saturation, lightness);
    }

    private static Brush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static (double Hue, double Saturation, double LightnessVariation) ColorComponentsFor(string identityKey)
    {
        var normalizedKey = string.IsNullOrWhiteSpace(identityKey)
            ? "unknown"
            : identityKey.Trim().ToUpperInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedKey));
        var hue = ((hash[0] << 8) | hash[1]) * 360.0 / 65536.0;
        var saturation = 0.72 + (hash[2] % 15) / 100.0;
        var lightnessVariation = ((hash[3] % 11) - 5) / 200.0;
        return (hue, saturation, lightnessVariation);
    }

    private static double ContrastRatio(Color foreground, Color background)
    {
        var foregroundLuminance = RelativeLuminance(foreground);
        var backgroundLuminance = RelativeLuminance(background);
        var lighter = Math.Max(foregroundLuminance, backgroundLuminance);
        var darker = Math.Min(foregroundLuminance, backgroundLuminance);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(Color color)
    {
        return 0.2126 * LinearChannel(color.R) +
               0.7152 * LinearChannel(color.G) +
               0.0722 * LinearChannel(color.B);
    }

    private static double LinearChannel(byte channel)
    {
        var value = channel / 255.0;
        return value <= 0.04045
            ? value / 12.92
            : Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    private static Color HslToColor(double hue, double saturation, double lightness)
    {
        hue = (hue % 360.0 + 360.0) % 360.0;
        var chroma = (1.0 - Math.Abs(2.0 * lightness - 1.0)) * saturation;
        var hueSector = hue / 60.0;
        var secondComponent = chroma * (1.0 - Math.Abs(hueSector % 2.0 - 1.0));

        var (red, green, blue) = hueSector switch
        {
            < 1.0 => (chroma, secondComponent, 0.0),
            < 2.0 => (secondComponent, chroma, 0.0),
            < 3.0 => (0.0, chroma, secondComponent),
            < 4.0 => (0.0, secondComponent, chroma),
            < 5.0 => (secondComponent, 0.0, chroma),
            _ => (chroma, 0.0, secondComponent)
        };

        var adjustment = lightness - chroma / 2.0;
        return Color.FromRgb(
            ToByte(red + adjustment),
            ToByte(green + adjustment),
            ToByte(blue + adjustment));
    }

    private static byte ToByte(double value)
    {
        return (byte)Math.Round(Math.Clamp(value, 0.0, 1.0) * 255.0);
    }
}
