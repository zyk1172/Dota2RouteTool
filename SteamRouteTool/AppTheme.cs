using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace SteamRouteTool;

/// <summary>
/// Applies the upstream light/dark theme, window accent and per-theme latency colors.
/// </summary>
public static class AppTheme
{
    public static void Apply(string theme)
    {
        Application.Current.ThemeMode = theme switch
        {
            "Light" => ThemeMode.Light,
            "Dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
        // Glows (Themes/Gaming.xaml) use the accent colour as a fixed value, since effects in templates can't follow resources.
        Application.Current.Resources["AccentGlowColor"] = SystemColors.AccentColor;
        UpdateColors();
    }

    /// <summary>Keeps the colors right when Windows switches between light and dark mode while the theme is "System".</summary>
    public static void FollowSystemChanges()
    {
        SystemEvents.UserPreferenceChanged += (sender, e) =>
        {
            // WPF swaps the theme on the same notification; update after it has.
            if (e.Category == UserPreferenceCategory.General)
            {
                Application.Current.Dispatcher.BeginInvoke(UpdateColors, DispatcherPriority.Background);
            }
        };
    }

    static void UpdateColors()
    {
        ResourceDictionary resources = Application.Current.Resources;
        bool dark = Application.Current.TryFindResource("TextFillColorPrimaryBrush") is SolidColorBrush { Color.R: > 128 };

        resources["PingGoodBrush"] = CreateBrush(dark ? "#FF6CCB5F" : "#FF0F7B0F");
        resources["PingFairBrush"] = CreateBrush(dark ? "#FFF2C94C" : "#FF9D5D00");
        resources["PingPoorBrush"] = CreateBrush(dark ? "#FFFF7B66" : "#FFC42B1C");
    }

    static SolidColorBrush CreateBrush(string color)
    {
        SolidColorBrush brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }
}
