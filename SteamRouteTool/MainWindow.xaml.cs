using System.Windows;
using System.Windows.Input;
using SteamRouteTool.ViewModels;
using SteamRouteTool.Views;
using Wpf.Ui.Abstractions;
using Wpf.Ui.Animations;
using Wpf.Ui.Controls;

namespace SteamRouteTool;

public partial class MainWindow : FluentWindow, INavigationViewPageProvider
{
    readonly AppPages pages;
    DiagnosticsView? diagnosticsView;
    ManagementView? managementView;
    SettingsView? settingsView;
    AboutView? aboutView;
    Type openingPage = typeof(DiagnosticsView);

    public MainWindow(AppPages pages)
    {
        this.pages = pages;
        InitializeComponent();
        Navigation.SetPageProviderService(this);
        Navigation.Navigating += (_, _) => Navigation.Transition =
            SystemParameters.ClientAreaAnimation ? Transition.FadeInWithSlide : Transition.None;
        Loaded += OnFirstLoad;
        PreviewKeyDown += OnShortcut;
    }

    void OnFirstLoad(object sender, RoutedEventArgs e)
    {
        Loaded -= OnFirstLoad;
        Navigation.Navigate(openingPage);
    }

    object? INavigationViewPageProvider.GetPage(Type pageType)
    {
        if (pageType == typeof(DiagnosticsView))
            return diagnosticsView ??= new DiagnosticsView { DataContext = pages.Diagnostics };
        if (pageType == typeof(ManagementView))
            return managementView ??= new ManagementView { DataContext = pages.Management };
        if (pageType == typeof(SettingsView))
            return settingsView ??= new SettingsView { DataContext = pages.Settings };
        if (pageType == typeof(AboutView))
            return aboutView ??= new AboutView();
        return null;
    }

    void OnShortcut(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Navigation.Navigate(typeof(ManagementView));
            managementView?.FocusSearch();
            args.Handled = true;
        }
        else if (args.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
        {
            Navigation.Navigate(typeof(DiagnosticsView));
            if (pages.Diagnostics.MeasureCommand.CanExecute(null))
                pages.Diagnostics.MeasureCommand.Execute(null);
            args.Handled = true;
        }
    }

    public void ShowSettings()
    {
        if (IsLoaded) { Navigation.Navigate(typeof(SettingsView)); }
        else { openingPage = typeof(SettingsView); }
    }
}
