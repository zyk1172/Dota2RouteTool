using System.Windows;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using SteamRouteTool.Services;
using SteamRouteTool.ViewModels;
using SteamRouteTool.Views;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace SteamRouteTool.Tests;

public class WindowNavigationTests
{
    [Fact]
    public async Task FluentWindowLoadsTheDiagnosticsAndSettingsPages()
    {
        TaskCompletionSource result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Thread thread = new(() =>
        {
            try
            {
                CheckFluentWindow();
                result.TrySetResult();
            }
            catch (Exception error) { result.TrySetException(error); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    static void CheckFluentWindow()
    {
        string directory = Directory.CreateTempSubdirectory("dota-ui-test-").FullName;
        try
        {
            TestApplication app = new();
            app.InitializeComponent();
            using HttpClient http = new();
            string executable = Path.Combine(directory, "dota2.exe");
            File.WriteAllText(executable, "");
            DotaSettings settings = new() { GamePath = executable };
            DotaSettingsStore store = new(Path.Combine(directory, "settings.json"));
            SdrCatalog catalog = new(new SdrDatabase(Path.Combine(directory, "sdr.sqlite")), new SdrConfigClient(http));
            ManagementViewModel management = new(catalog, store, settings);
            using DiagnosticsViewModel diagnostics = new(catalog, management, settings, new PingService(),
                new PingCache(Path.Combine(directory, "pings.json")));
            using SettingsViewModel preferences = new(store, settings, management);

            AppTheme.Apply("Dark");
            MainWindow window = new(new AppPages(diagnostics, management, preferences)) { ShowActivated = false };
            app.MainWindow = window;
            try
            {
                if (!SystemParameters.HighContrast) { Assert.Equal(ApplicationTheme.Dark, ApplicationThemeManager.GetAppTheme()); }

                window.Show();
                NavigationView navigation = Assert.IsType<NavigationView>(window.FindName("Navigation"));
                DrainDispatcher(window);
                Assert.Equal(typeof(DiagnosticsView), navigation.SelectedItem?.TargetPageType);
                NavigationViewContentPresenter frame = Assert.IsType<NavigationViewContentPresenter>(
                    navigation.Template.FindName("PART_NavigationViewContentPresenter", navigation));
                DiagnosticsView firstView = Assert.IsType<DiagnosticsView>(frame.Content);
                DataGrid routes = Assert.IsType<DataGrid>(firstView.FindName("CandidateRoutes"));
                Assert.Same(diagnostics.Rows, routes.ItemsSource);

                window.ShowSettings();
                DrainDispatcher(window);
                SettingsView settingsView = Assert.IsType<SettingsView>(frame.Content);
                Assert.Same(preferences, settingsView.DataContext);
                AppTheme.Apply("Light");
                if (!SystemParameters.HighContrast) { Assert.Equal(ApplicationTheme.Light, ApplicationThemeManager.GetAppTheme()); }

                Assert.True(navigation.Navigate(typeof(ManagementView)));
                DrainDispatcher(window);
                ManagementView managementView = Assert.IsType<ManagementView>(frame.Content);
                Assert.Same(management, managementView.DataContext);

                Assert.True(navigation.Navigate(typeof(DiagnosticsView)));
                DrainDispatcher(window);
                Assert.Same(firstView, frame.Content);
            }
            finally
            {
                window.Close();
                app.Shutdown();
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    static void DrainDispatcher(Window window) => window.Dispatcher.Invoke(window.UpdateLayout, DispatcherPriority.ApplicationIdle);

    sealed class TestApplication : App
    {
        // Construct view models with temporary settings and snapshots instead of starting the background services.
        protected override void OnStartup(StartupEventArgs e) { }
    }
}
