using System.Windows;
using System.Windows.Input;
using SteamRouteTool.Services;
using SteamRouteTool.ViewModels;

namespace SteamRouteTool;

public partial class MainWindow : Window
{
    public string VersionText { get; } = $"v{typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";

    public MainWindow()
    {
        InitializeComponent();
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                ManagementPage.IsSelected = true;
                ManagementContent.FocusSearch();
                args.Handled = true;
            }
            else if (args.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None && DataContext is AppPages pages)
            {
                DiagnosticsPage.IsSelected = true;
                if (pages.Diagnostics.MeasureCommand.CanExecute(null)) { pages.Diagnostics.MeasureCommand.Execute(null); }
                args.Handled = true;
            }
        };
    }

    public void ShowSettings() => SettingsPage.IsSelected = true;

    void OpenProject(object sender, RoutedEventArgs args) => Shell.Open("https://github.com/zyk1172/Dota2RouteTool");
}
