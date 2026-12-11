using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;

namespace Magnet.Services;

public static class ThemeManager
{
    private static readonly IReadOnlyDictionary<string, (string Light, string Dark)> ThemeColors =
        new Dictionary<string, (string Light, string Dark)>
        {
            ["AccentBrush"] = ("#2563EB", "#3B82F6"),
            ["AccentHoverBrush"] = ("#1D4ED8", "#60A5FA"),
            ["TextPrimaryBrush"] = ("#111827", "#F8FAFC"),
            ["TextSecondaryBrush"] = ("#6B7280", "#CBD5E1"),
            ["TextMutedBrush"] = ("#94A3B8", "#94A3B8"),
            ["BorderSoftBrush"] = ("#E5E7EB", "#334155"),
            ["WindowBackgroundBrush"] = ("#F8FAFC", "#0F172A"),
            ["WindowBorderBrush"] = ("#D8DEE8", "#334155"),
            ["SurfaceBrush"] = ("#FFFFFF", "#1E293B"),
            ["SurfaceAltBrush"] = ("#F1F5F9", "#263449"),
            ["InputBackgroundBrush"] = ("#FFFFFF", "#0F172A"),
            ["InputBorderBrush"] = ("#CBD5E1", "#475569"),
            ["HoverBrush"] = ("#E5E7EB", "#334155"),
            ["PressedBrush"] = ("#D1D5DB", "#475569"),
            ["IconForegroundBrush"] = ("#4B5563", "#CBD5E1"),
            ["SecondaryButtonBackgroundBrush"] = ("#FFFFFF", "#1E293B"),
            ["SecondaryButtonForegroundBrush"] = ("#1F2937", "#F8FAFC"),
            ["SecondaryButtonHoverBrush"] = ("#F1F5F9", "#334155"),
            ["AccentSoftBrush"] = ("#EFF6FF", "#172554"),
            ["AccentSoftBorderBrush"] = ("#BFDBFE", "#1D4ED8"),
            ["AccentTextBrush"] = ("#1D4ED8", "#93C5FD"),
            ["AccentInfoTextBrush"] = ("#1E3A8A", "#BFDBFE"),
            ["AccentInfoBodyBrush"] = ("#475569", "#CBD5E1"),
            ["RosterPillBrush"] = ("#F1F5F9", "#263449"),
            ["RosterPillBorderBrush"] = ("#E2E8F0", "#475569"),
            ["RosterSelectedBrush"] = ("#DBEAFE", "#1E3A8A"),
            ["RosterHoverBorderBrush"] = ("#93C5FD", "#60A5FA"),
            ["SenderNameBrush"] = ("#334155", "#E2E8F0"),
            ["TimestampBrush"] = ("#64748B", "#94A3B8"),
            ["MineBubbleBrush"] = ("#DBEAFE", "#1E3A8A"),
            ["MineBubbleBorderBrush"] = ("#BFDBFE", "#3B82F6"),
            ["QuickBubbleBrush"] = ("#FEF3C7", "#453412"),
            ["QuickBorderBrush"] = ("#F59E0B", "#D97706"),
            ["QuickTextBrush"] = ("#92400E", "#FCD34D"),
            ["SystemBubbleBrush"] = ("#F1F5F9", "#263449"),
            ["EmptyStateTextBrush"] = ("#64748B", "#CBD5E1"),
            ["DividerBrush"] = ("#CBD5E1", "#475569")
        };

    private static bool _initialized;

    public static bool IsDarkTheme { get; private set; }

    public static event EventHandler? ThemeChanged;

    public static void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        ApplyTheme(UseDarkTheme());
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
    }

    public static void ApplyTheme(bool useDarkTheme)
    {
        IsDarkTheme = useDarkTheme;
        ThemeChanged?.Invoke(null, EventArgs.Empty);

        if (Application.Current is null)
        {
            return;
        }

        foreach (var (key, colors) in ThemeColors)
        {
            var brush = new SolidColorBrush(ParseColor(useDarkTheme ? colors.Dark : colors.Light));
            brush.Freeze();
            Application.Current.Resources[key] = brush;
        }
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General &&
            e.Category != UserPreferenceCategory.Color)
        {
            return;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        dispatcher.BeginInvoke(() =>
        {
            var useDarkTheme = UseDarkTheme();
            if (useDarkTheme != IsDarkTheme)
            {
                ApplyTheme(useDarkTheme);
            }
        });
    }

    private static bool UseDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int appsUseLightTheme && appsUseLightTheme == 0;
        }
        catch
        {
            return false;
        }
    }

    private static Color ParseColor(string value)
    {
        return (Color)ColorConverter.ConvertFromString(value);
    }
}
