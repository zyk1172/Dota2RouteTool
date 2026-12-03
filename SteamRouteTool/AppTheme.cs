using System.Windows;
using Microsoft.Win32;
using Wpf.Ui.Appearance;

namespace SteamRouteTool;

public static class AppTheme
{
    static string preference = "System";

    public static void Apply(string theme)
    {
        preference = theme;
        if (SystemParameters.HighContrast || theme == "System")
        {
            ApplicationThemeManager.ApplySystemTheme();
            return;
        }

        ApplicationThemeManager.Apply(theme == "Dark" ? ApplicationTheme.Dark : ApplicationTheme.Light);
    }

    public static void FollowSystemChanges() => SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;

    public static void StopFollowingSystemChanges() => SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;

    static void OnSystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs args)
    {
        if (args.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or
            UserPreferenceCategory.Accessibility or UserPreferenceCategory.VisualStyle)
            Application.Current.Dispatcher.BeginInvoke(() => Apply(preference));
    }
}
