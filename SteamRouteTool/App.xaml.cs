using System.Windows;
using System.Windows.Threading;
using SteamRouteTool.Services;
using SteamRouteTool.Models;
using SteamRouteTool.Localization;
using SteamRouteTool.ViewModels;

namespace SteamRouteTool;

public sealed record AppPages(DiagnosticsViewModel Diagnostics, ManagementViewModel Management, SettingsViewModel Settings);

public partial class App : Application
{
    Mutex? mutex;
    EventWaitHandle? showEvent;
    RegisteredWaitHandle? showRegistration;
    NotifyIcon? tray;
    DiagnosticsViewModel? diagnostics;
    ManagementViewModel? management;
    DotaSettings? settings;
    SettingsViewModel? preferences;
    DispatcherTimer? refreshTimer;
    DispatcherTimer? processTimer;
    HttpClient? http;
    bool exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        mutex = new Mutex(false, @"Local\Dota2RouteTool", out bool created);
        showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Dota2RouteTool.Show");
        if (!created) { showEvent.Set(); Shutdown(); return; }

        try
        {
            DotaSettingsStore settingsStore = new();
            SdrDatabase db = new(Path.Combine(DotaSettingsStore.DirectoryPath, "sdr.sqlite"));
            http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Dota2RouteTool/1.0");
            SdrCatalog catalog = new(db, new SdrConfigClient(http));
            settings = settingsStore.Load();
            Loc.Instance.SetLanguage(settings.Language);
            AppTheme.Apply(settings.Theme);
            AppTheme.FollowSystemChanges();
            management = new ManagementViewModel(catalog, settingsStore, settings);
            diagnostics = new DiagnosticsViewModel(catalog, management, settings);
            preferences = new SettingsViewModel(settingsStore, settings, management);
            preferences.DiagnosticsSettingsChanged += diagnostics.OnSettingsChanged;
        }
        catch (Exception ex) when (DiagnosticsViewModel.StorageError(ex))
        {
            MessageBox.Show(Loc.T("无法打开本地配置 · {0}", ex.Message), Loc.T("AppTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        MainWindow window = new(new AppPages(diagnostics, management, preferences));
        MainWindow = window;
        tray = new NotifyIcon { Text = Loc.T("AppTitle"), Visible = true };
        void ShowWindow()
        {
            window.Show();
            window.WindowState = WindowState.Normal;
            window.Activate();
        }
        tray.Click += ShowWindow;
        tray.BalloonClick += ShowWindow;
        IReadOnlyList<NotifyIcon.MenuItem?> PresetItems(SdrRealm realm)
        {
            var presets = management.TrayPresets(realm);
            return presets.Count == 0 ? [new NotifyIcon.MenuItem(Loc.T("没有已保存的预设"), IsEnabled: false)] :
                presets.Select(preset => (NotifyIcon.MenuItem?)new NotifyIcon.MenuItem(preset.Name,
                    () => _ = management.ApplyTrayPresetAsync(realm, preset), IsEnabled: !management.IsApplying)).ToArray();
        }
        void HideWindow()
        {
            window.Hide();
            if (preferences.TakeTrayHint()) { tray.ShowBalloon(Loc.T("AppTitle"), Loc.T("程序仍在托盘运行。右键托盘图标可退出。")); }
        }
        void UpdateTrayText() => tray.Text = $"{Loc.T("AppTitle")}\n{management.AppliedStatus}";
        management.AppliedChanged += UpdateTrayText;
        Loc.Instance.Changed += UpdateTrayText;
        UpdateTrayText();
        tray.ContextMenuRequested += () => tray.ShowMenu(
        [
            new NotifyIcon.MenuItem(Loc.T("打开 Dota 2 网络助手"), ShowWindow, IsDefault: true),
            null,
            new NotifyIcon.MenuItem(Loc.T("国际服预设"), Submenu: PresetItems(SdrRealm.Global)),
            new NotifyIcon.MenuItem(Loc.T("蒸汽平台预设"), Submenu: PresetItems(SdrRealm.China)),
            new NotifyIcon.MenuItem(Loc.T("清除当前规则"), () => _ = management.ClearCommand.ExecuteAsync(null), IsEnabled: !management.IsApplying),
            new NotifyIcon.MenuItem(management.AppliedStatus, IsEnabled: false),
            null,
            new NotifyIcon.MenuItem(Loc.T("设置"), () => { window.ShowSettings(); ShowWindow(); }),
            new NotifyIcon.MenuItem(Loc.T("退出"), () => { exiting = true; Shutdown(); })
        ]);
        window.Closing += (_, args) =>
        {
            if (exiting) { return; }
            args.Cancel = true;
            if (settings.CloseToTray)
            {
                HideWindow();
                management.SaveDraft();
            }
            else { exiting = true; Dispatcher.BeginInvoke(Shutdown); }
        };
        window.Activated += (_, _) => _ = management.RefreshFirewallAsync();
        window.StateChanged += (_, _) =>
        {
            if (window.WindowState == WindowState.Minimized && !exiting && settings.MinimizeToTray) { HideWindow(); }
        };
        SessionEnding += (_, _) => { exiting = true; management.PrepareExit(); Shutdown(); };
        showRegistration = ThreadPool.RegisterWaitForSingleObject(showEvent, (_, _) => Dispatcher.BeginInvoke(ShowWindow),
            null, Timeout.Infinite, executeOnlyOnce: false);

        if (!e.Args.Contains("--minimized")) { ShowWindow(); }
        else if (!settings.MinimizeToTray) { window.WindowState = WindowState.Minimized; window.Show(); }
        refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        refreshTimer.Tick += async (_, _) => await diagnostics.RefreshDueAsync();
        refreshTimer.Start();
        processTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        processTimer.Tick += async (_, _) => await management.CheckGameAsync();
        processTimer.Start();
        _ = diagnostics.RefreshDueAsync();
        if (window.IsVisible && settings.AutoMeasure) { _ = diagnostics.MeasureIfStaleAsync(); }
        _ = management.CheckGameAsync();
        _ = management.RefreshFirewallAsync();
        _ = preferences.LoadStartupAsync();
        preferences.StartUpdateChecks();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        exiting = true;
        refreshTimer?.Stop();
        processTimer?.Stop();
        AppTheme.StopFollowingSystemChanges();
        diagnostics?.Dispose();
        preferences?.Dispose();
        management?.SaveDraft();
        management?.PrepareExit();
        showRegistration?.Unregister(null);
        showEvent?.Dispose();
        tray?.Dispose();
        http?.Dispose();
        mutex?.Dispose();
        base.OnExit(e);
    }
}
