using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SteamRouteTool.Services;
using SteamRouteTool.Localization;

namespace SteamRouteTool.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject, IDisposable
{
    readonly DotaSettingsStore store;
    readonly DotaSettings settings;
    readonly HttpClient updateHttp = new() { Timeout = TimeSpan.FromSeconds(15) };
    readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromDays(1) };
    readonly CancellationTokenSource lifetime = new();
    bool loadingStartup;

    public SettingsViewModel(DotaSettingsStore store, DotaSettings settings, ManagementViewModel management)
    {
        this.store = store;
        this.settings = settings;
        updateHttp.DefaultRequestHeaders.UserAgent.ParseAdd("Dota2RouteTool/1.0");
        updateTimer.Tick += (_, _) => _ = CheckUpdatesAsync();
        Management = management;
        language = Loc.Languages.FirstOrDefault(option => option.Code == settings.Language) ?? Loc.Languages[0];
        autoMeasure = settings.AutoMeasure;
        autoBlockHighLatency = settings.AutoBlockHighLatency;
        latencyThresholdMs = Math.Clamp(settings.LatencyThresholdMs, 1, 60000);
        closeToTray = settings.CloseToTray;
        minimizeToTray = settings.MinimizeToTray;
        unblockOnExit = settings.UnblockOnExit;
        blockNewRoutes = settings.BlockNewRoutes;
        checkForUpdates = settings.CheckForUpdates;
    }

    public IReadOnlyList<LanguageInfo> Languages => Loc.Languages;
    public ManagementViewModel Management { get; }
    public event Action? DiagnosticsSettingsChanged;
    public string SettingsFolder => DotaSettingsStore.DirectoryPath;

    [ObservableProperty] LanguageInfo language;
    [ObservableProperty] bool autoMeasure;
    [ObservableProperty] bool autoBlockHighLatency;
    [ObservableProperty] int latencyThresholdMs;
    [ObservableProperty] bool closeToTray;
    [ObservableProperty] bool minimizeToTray;
    [ObservableProperty] bool unblockOnExit;
    [ObservableProperty] bool blockNewRoutes;
    [ObservableProperty] bool checkForUpdates;
    [ObservableProperty] bool startWithWindows;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeStartup))]
    bool startupBusy = true;
    public bool CanChangeStartup => !StartupBusy;
    [ObservableProperty] string status = "";
    [ObservableProperty] string updateStatus = Loc.T("尚未检查更新");
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCheckUpdates))]
    bool updateBusy;
    public bool CanCheckUpdates => !UpdateBusy;

    partial void OnLanguageChanged(LanguageInfo value)
    {
        if (value is null) { return; }
        settings.Language = value.Code;
        Loc.Instance.SetLanguage(value.Code);
        Status = "";
        UpdateStatus = Loc.T("尚未检查更新");
        Save();
    }

    partial void OnAutoMeasureChanged(bool value) { settings.AutoMeasure = value; Save(); DiagnosticsSettingsChanged?.Invoke(); }
    partial void OnAutoBlockHighLatencyChanged(bool value) { settings.AutoBlockHighLatency = value; Save(); DiagnosticsSettingsChanged?.Invoke(); }
    partial void OnCloseToTrayChanged(bool value) { settings.CloseToTray = value; Save(); }
    partial void OnMinimizeToTrayChanged(bool value) { settings.MinimizeToTray = value; Save(); }
    partial void OnUnblockOnExitChanged(bool value) { settings.UnblockOnExit = value; Save(); }
    partial void OnBlockNewRoutesChanged(bool value) { settings.BlockNewRoutes = value; Save(); _ = Management.ApplyNewRouteSettingAsync(); }
    partial void OnCheckForUpdatesChanged(bool value)
    {
        settings.CheckForUpdates = value;
        Save();
        if (value) { updateTimer.Start(); _ = CheckUpdatesAsync(); }
        else { updateTimer.Stop(); }
    }

    partial void OnLatencyThresholdMsChanged(int value)
    {
        if (value is < 1 or > 60000) { LatencyThresholdMs = Math.Clamp(value, 1, 60000); return; }
        settings.LatencyThresholdMs = value;
        Save();
        DiagnosticsSettingsChanged?.Invoke();
    }

    public async Task LoadStartupAsync()
    {
        try
        {
            string? registered = await Task.Run(StartupTask.GetRegisteredCommand);
            loadingStartup = true;
            StartWithWindows = registered != null;
            loadingStartup = false;
            if (registered != null && !string.Equals(registered, StartupTask.GetLaunchCommand().Command, StringComparison.OrdinalIgnoreCase))
                await Task.Run(StartupTask.Enable);
        }
        catch (Exception ex) when (StartupError(ex)) { Status = Loc.T("读取开机启动状态失败 · {0}", ex.Message); }
        finally { loadingStartup = false; StartupBusy = false; }
    }

    async partial void OnStartWithWindowsChanged(bool value)
    {
        if (loadingStartup) { return; }
        StartupBusy = true;
        try
        {
            await Task.Run(value ? StartupTask.Enable : StartupTask.Disable);
            Status = value ? Loc.T("已启用开机启动") : Loc.T("已关闭开机启动");
        }
        catch (Exception ex) when (StartupError(ex))
        {
            loadingStartup = true;
            StartWithWindows = !value;
            loadingStartup = false;
            Status = Loc.T("更新开机启动失败 · {0}", ex.Message);
        }
        finally { StartupBusy = false; }
    }

    public void StartUpdateChecks()
    {
        if (!settings.CheckForUpdates) { return; }
        updateTimer.Start();
        _ = CheckUpdatesAsync();
    }

    [RelayCommand]
    async Task CheckUpdatesAsync()
    {
        if (UpdateBusy) { return; }
        UpdateBusy = true;
        UpdateStatus = Loc.T("正在检查更新…");
        try
        {
            Version? latest = await new UpdateChecker(updateHttp).LatestAsync(lifetime.Token);
            Version current = Version.Parse(typeof(SettingsViewModel).Assembly.GetName().Version!.ToString(3));
            UpdateStatus = latest is null ? Loc.T("当前没有公开发布版本") : latest > current
                ? Loc.T("发现新版本 {0}，可打开发布页面下载", latest) : Loc.T("当前已是最新版本 · {0}", current);
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or
            System.Text.Json.JsonException or InvalidOperationException)
        {
            UpdateStatus = Loc.T("检查更新失败 · {0}", ex.Message);
        }
        finally { UpdateBusy = false; }
    }

    [RelayCommand]
    void OpenReleases() => Shell.Open(UpdateChecker.ReleasesUrl);

    public void Dispose()
    {
        updateTimer.Stop();
        lifetime.Cancel();
        updateHttp.Dispose();
        lifetime.Dispose();
    }

    public bool TakeTrayHint()
    {
        if (settings.TrayHintShown) { return false; }
        settings.TrayHintShown = true;
        Save();
        return true;
    }

    static bool StartupError(Exception ex) => ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception;

    [RelayCommand]
    void OpenSettingsFolder()
    {
        try { Directory.CreateDirectory(SettingsFolder); Shell.Open(SettingsFolder); }
        catch (Exception ex) when (DiagnosticsViewModel.StorageError(ex)) { Status = Loc.T("打开设置文件夹失败 · {0}", ex.Message); }
    }

    [RelayCommand]
    void OpenFirewall() => Shell.Open("wf.msc");

    void Save()
    {
        try { store.Save(settings); }
        catch (Exception ex) when (DiagnosticsViewModel.StorageError(ex)) { Status = Loc.T("保存设置失败 · {0}", ex.Message); }
    }
}
