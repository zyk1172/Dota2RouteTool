using SteamRouteTool.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using SteamRouteTool.Models;
using SteamRouteTool.Services;

namespace SteamRouteTool.ViewModels;

public sealed class RealmChoice : ObservableObject
{
    public RealmChoice(SdrRealm value)
    {
        Value = value;
        Loc.Instance.Changed += () => OnPropertyChanged(nameof(Name));
    }
    public SdrRealm Value { get; }
    public string Name => Value.DisplayName();
    public static IReadOnlyList<RealmChoice> All { get; } = [new(SdrRealm.Global), new(SdrRealm.China)];
}

public sealed partial class DiagnosticsViewModel : ObservableObject, IDisposable
{
    readonly SdrCatalog catalog;
    readonly ManagementViewModel management;
    readonly DotaSettings settings;
    readonly PingService ping;
    readonly PingCache pingCache;
    readonly HashSet<SdrRealm> cachedMeasurements = [];
    readonly SemaphoreSlim selectionGate = new(1);
    readonly CancellationTokenSource lifetime = new();
    readonly Dictionary<SdrRealm, (IReadOnlyDictionary<string, int?> Samples, DateTimeOffset Time)> measurements = [];
    readonly Dictionary<SdrRealm, int> failures = [];
    readonly Dictionary<SdrRealm, DateTimeOffset> due = [];
    readonly HashSet<SdrRealm> refreshing = [];
    CancellationTokenSource? currentPing;
    SdrRealm? measuringRealm;
    IReadOnlyDictionary<string, int?>? partialSamples;
    int addressCount;
    int measureRequest;
    HashSet<string> recommendedEntries = [];
    int selectionRequest;
    int appliedSelectionRequest;
    long selectionRuleVersion;
    DateTimeOffset appliedMeasurementTime;
    SdrSnapshot? snapshot;
    bool loading;
    bool hasExplicitSelection;

    public DiagnosticsViewModel(SdrCatalog catalog, ManagementViewModel management, DotaSettings settings)
        : this(catalog, management, settings, new PingService(),
            new PingCache(Path.Combine(DotaSettingsStore.DirectoryPath, "pings.json"))) { }

    internal DiagnosticsViewModel(SdrCatalog catalog, ManagementViewModel management, DotaSettings settings,
        PingService ping, PingCache pingCache)
    {
        this.catalog = catalog;
        this.management = management;
        this.settings = settings;
        this.ping = ping;
        this.pingCache = pingCache;
        foreach (var (realm, cached) in pingCache.Load())
        {
            if (realm is not (SdrRealm.Global or SdrRealm.China) || cached?.Samples is null || cached.Time > DateTimeOffset.UtcNow.AddMinutes(5)) { continue; }
            measurements[realm] = (cached.Samples, cached.Time);
            cachedMeasurements.Add(realm);
        }
        management.AppliedChanged += UpdateRows;
        Loc.Instance.Changed += OnLanguageChanged;
        foreach (RealmChoice option in Realms)
        {
            if (catalog.LastCheck(option.Value) is { Error: null } check) { due[option.Value] = check.At.AddHours(1); }
        }
        LoadSnapshot();
    }

    public IReadOnlyList<RealmChoice> Realms => RealmChoice.All;
    public bool AutoBlockHighLatency => settings.AutoBlockHighLatency;
    public string LatencyRuleDescription => Loc.T("选择目的地后，测速完成时自动屏蔽总估算超过 {0} ms 的地址", Math.Clamp(settings.LatencyThresholdMs, 1, 60000));

    void OnLanguageChanged()
    {
        LoadSnapshot();
        OnPropertyChanged(nameof(LatencyRuleDescription));
        Message = "";
    }

    public void OnSettingsChanged()
    {
        OnPropertyChanged(nameof(AutoBlockHighLatency));
        OnPropertyChanged(nameof(LatencyRuleDescription));
        if (hasExplicitSelection) { ConfirmDestinationSelection(); }
    }
    [ObservableProperty] RealmChoice selectedRealm = RealmChoice.All[0];
    [ObservableProperty] Destination? selectedDestination;
    [ObservableProperty] IReadOnlyList<Destination> destinations = [];
    [ObservableProperty] IReadOnlyList<RouteEstimate> rows = [];
    [ObservableProperty] int candidateCount;
    [ObservableProperty] int estimatedCount;
    [ObservableProperty] string snapshotStatus = "";
    [ObservableProperty] string refreshStatus = "";
    [ObservableProperty] string resultStatus = "";
    [ObservableProperty] string message = "";
    [ObservableProperty] bool isMeasuring;
    [ObservableProperty] int recommendationCount = 5;
    [ObservableProperty] string recommendation = "";
    [ObservableProperty] bool canApplyRecommendation;

    partial void OnSelectedRealmChanged(RealmChoice value)
    {
        if (value is null) { return; }
        currentPing?.Cancel();
        ClearRecommendation();
        selectionRequest++;
        hasExplicitSelection = false;
        LoadSnapshot();
        if (settings.AutoMeasure) { _ = MeasureIfStaleAsync(); }
    }

    partial void OnSelectedDestinationChanged(Destination? value)
    {
        if (!loading && value != null)
        {
            UpdateRows();
            ClearRecommendation();
        }
    }

    public void ConfirmDestinationSelection()
    {
        if (SelectedDestination is null) { return; }
        int request = ++selectionRequest;
        hasExplicitSelection = true;
        selectionRuleVersion = management.RuleIntentVersion;
        if (settings.AutoBlockHighLatency) { _ = HandleSelectionAsync(request); }
        else if (settings.AutoMeasure) { _ = MeasureIfStaleAsync(); }
    }

    async Task HandleSelectionAsync(int request)
    {
        if (settings.AutoMeasure) { await MeasureIfStaleAsync(); }
        if (request != selectionRequest || lifetime.IsCancellationRequested) { return; }
        await ApplySelectionAsync(request);
    }

    async Task ApplySelectionAsync(int request)
    {
        await selectionGate.WaitAsync();
        try
        {
            if (request != selectionRequest || !hasExplicitSelection || lifetime.IsCancellationRequested ||
                !settings.AutoBlockHighLatency || SelectedDestination is not { } target) { return; }
            SdrRealm realm = SelectedRealm.Value;
            if (cachedMeasurements.Contains(realm) || !measurements.TryGetValue(realm, out var result) || DateTimeOffset.UtcNow - result.Time > TimeSpan.FromMinutes(5))
            {
                Message = Loc.T("选择目的地后等待测速，完成后自动更新屏蔽");
                return;
            }
            if (appliedSelectionRequest == request && appliedMeasurementTime == result.Time) { return; }
            SdrSnapshot official = catalog.Get(realm, forFirewall: true);
            if (snapshot is null || snapshot.Payload != official.Payload)
            {
                Message = Loc.T("当前诊断快照与防火墙使用的官方配置不同，未自动更改屏蔽");
                return;
            }
            string status = await management.ApplyLatencyFilterAsync(realm, target, result.Samples, selectionRuleVersion,
                () => request == selectionRequest && settings.AutoBlockHighLatency && SelectedRealm.Value == realm &&
                    SelectedDestination?.Name == target.Name && !lifetime.IsCancellationRequested);
            if (request == selectionRequest && status.Length > 0)
            {
                Message = status;
                appliedSelectionRequest = request;
                appliedMeasurementTime = result.Time;
            }
        }
        catch (Exception ex) when (StorageError(ex)) { Message = Loc.T("自动屏蔽失败 · {0}", ex.Message); }
        finally { selectionGate.Release(); }
    }

    void LoadSnapshot()
    {
        SdrRealm realm = SelectedRealm.Value;
        SdrSnapshot next = catalog.Get(realm);
        ClearRecommendation();
        string? selectedName = SelectedDestination?.Name;
        snapshot = next;
        loading = true;
        Destinations = DestinationRoutes.List(next);
        Destination? retained = Destinations.FirstOrDefault(item => item.Name == selectedName);
        if (selectedName is not null && retained is null)
        {
            selectionRequest++;
            hasExplicitSelection = false;
        }
        SelectedDestination = retained ?? Destinations.FirstOrDefault();
        loading = false;
        SnapshotStatus = Loc.T("{0} · 版本 {1} · {2} · {3}", realm.DisplayName(), next.Topology.Revision, Loc.T(next.Source), Stamp(next.Fetched));
        var check = catalog.LastCheck(realm);
        RefreshStatus = refreshing.Contains(realm) ? Loc.T("正在检查 Steam 配置…")
            : check is { } last ? Loc.T("最近检查 {0} · {1}", Stamp(last.At), last.Error ?? Loc.T("成功")) : Loc.T("尚未在线检查");
        UpdateRows();
    }

    void UpdateRows()
    {
        if (snapshot is not { } current || SelectedDestination is not { } target)
        {
            Rows = [];
            CandidateCount = EstimatedCount = 0;
            ResultStatus = Loc.T("没有可用的目的地");
            return;
        }
        var result = measurements.GetValueOrDefault(current.Realm);
        var samples = measuringRealm == current.Realm ? partialSamples : result.Samples;
        Rows = DestinationRoutes.Estimate(current.Topology, target, samples ?? new Dictionary<string, int?>(), management.AppliedFor(current.Realm));
        CandidateCount = Rows.Count;
        EstimatedCount = Rows.Count(row => !row.Blocked && row.TotalMs.HasValue);
        int blocked = Rows.Count(row => row.Blocked);
        string time = result.Samples is null ? Loc.T("尚未测速") : cachedMeasurements.Contains(current.Realm)
            ? Loc.T("上次缓存于 {0}", Stamp(result.Time)) : Loc.T("实测于 {0}", Stamp(result.Time));
        if (measuringRealm == current.Realm) { time = Loc.T("已测 {0}/{1} 个地址", partialSamples?.Count ?? 0, addressCount); }
        ResultStatus = Loc.T("{0} 条缺数据 · {1} 条已屏蔽 · {2}", CandidateCount - EstimatedCount - blocked, blocked, time);
    }

    public async Task MeasureIfStaleAsync()
    {
        int request = ++measureRequest;
        SdrRealm realm = SelectedRealm.Value;
        if (MeasureCommand.ExecutionTask is { IsCompleted: false } previous) { await previous; }
        if (request != measureRequest || lifetime.IsCancellationRequested || SelectedRealm.Value != realm) { return; }
        if (cachedMeasurements.Contains(realm) || !measurements.TryGetValue(realm, out var result) || DateTimeOffset.UtcNow - result.Time > TimeSpan.FromMinutes(5))
            await MeasureCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    async Task MeasureAsync()
    {
        if (snapshot is not { } current || currentPing != null || SelectedDestination is null) { return; }
        ClearRecommendation();
        string[] addresses = current.Topology.Pops.Values.SelectMany(pop => pop.Relays).Select(relay => relay.Address).Distinct().ToArray();
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        currentPing = cts;
        measuringRealm = current.Realm;
        addressCount = addresses.Length;
        System.Collections.Concurrent.ConcurrentDictionary<string, int?> samples = new();
        partialSamples = samples;
        IProgress<int> progress = new Progress<int>(_ =>
        {
            if (ReferenceEquals(currentPing, cts) && !cts.IsCancellationRequested) { UpdateRows(); }
        });
        IsMeasuring = true;
        Message = "";
        bool completed = false;
        UpdateRows();
        try
        {
            await Parallel.ForEachAsync(addresses, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cts.Token },
                async (address, token) =>
                {
                    List<int> observed = [];
                    for (int i = 0; i < 3; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        if (await ping.PingQuicklyAsync(address) is int ms) { observed.Add(ms); }
                    }
                    observed.Sort();
                    samples[address] = observed.Count == 0 ? null : (observed[(observed.Count - 1) / 2] + observed[observed.Count / 2]) / 2;
                    if (samples.Count % 4 == 0) { progress.Report(samples.Count); }
                });
            if (samples.Values.Any(value => value is null)) { Message = Loc.T("正在逐个复测未响应的地址…"); }
            foreach (string address in addresses.Where(address => samples[address] is null))
            {
                cts.Token.ThrowIfCancellationRequested();
                samples[address] = await ping.PingCarefullyAsync(address);
                progress.Report(samples.Count);
            }
            measurements[current.Realm] = (samples, DateTimeOffset.UtcNow);
            cachedMeasurements.Remove(current.Realm);
            pingCache.Save(measurements.ToDictionary(item => item.Key,
                item => new PingCache.Measurement(item.Value.Time, item.Value.Samples.ToDictionary(sample => sample.Key, sample => sample.Value))));
            Message = "";
            completed = true;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        catch (Exception ex) when (ex is System.Net.NetworkInformation.PingException or System.Net.Sockets.SocketException or UnauthorizedAccessException)
        {
            Message = Loc.T("本机测速失败 · {0}", ex.Message);
        }
        finally
        {
            currentPing = null;
            measuringRealm = null;
            partialSamples = null;
            IsMeasuring = false;
            UpdateRows();
        }
        if (completed && SelectedRealm.Value == current.Realm) { await ApplySelectionAsync(selectionRequest); }
    }

    partial void OnRecommendationCountChanged(int value)
    {
        if (value is < 1 or > 100) { RecommendationCount = Math.Clamp(value, 1, 100); return; }
        ClearRecommendation();
    }

    void ClearRecommendation()
    {
        recommendedEntries = [];
        Recommendation = "";
        CanApplyRecommendation = false;
    }

    [RelayCommand]
    void PreviewRecommendation()
    {
        ClearRecommendation();
        if (IsMeasuring) { Recommendation = Loc.T("请等待当前测速完成"); return; }
        if (snapshot is not { } current || SelectedDestination is not { } target ||
            cachedMeasurements.Contains(current.Realm) || !measurements.TryGetValue(current.Realm, out var result) ||
            DateTimeOffset.UtcNow - result.Time > TimeSpan.FromMinutes(5))
        {
            Recommendation = Loc.T("请先完成当前服务器类型的测速");
            return;
        }
        SdrSnapshot official = catalog.Get(current.Realm, forFirewall: true);
        if (current.Payload != official.Payload)
        {
            Recommendation = Loc.T("当前诊断快照与防火墙使用的官方配置不同，不能应用推荐");
            return;
        }
        var candidates = DestinationRoutes.Estimate(official.Topology, target, result.Samples, new HashSet<Relay>())
            .GroupBy(row => row.Entry.Code)
            .Select(group => new { Entry = group.First().Entry, Total = group.Where(row => row.TotalMs.HasValue).Select(row => row.TotalMs).Min() })
            .Where(item => item.Total.HasValue)
            .OrderBy(item => item.Total).ThenBy(item => item.Entry.Code, StringComparer.Ordinal)
            .Take(RecommendationCount).ToArray();
        if (candidates.Length == 0) { Recommendation = Loc.T("没有可估算的线路"); return; }
        recommendedEntries = candidates.Select(item => item.Entry.Code).ToHashSet(StringComparer.Ordinal);
        int total = official.Topology.Pops.Values.Count(pop => pop.Relays.Count > 0);
        Recommendation = Loc.T("推荐保留 {0}，将屏蔽其他 {1} 个入口（包括缺数据的入口）",
            string.Join(", ", candidates.Select(item => $"{item.Entry.Code} {item.Total} ms")), total - candidates.Length);
        CanApplyRecommendation = true;
    }

    [RelayCommand]
    async Task ApplyRecommendationAsync()
    {
        if (!CanApplyRecommendation || recommendedEntries.Count == 0) { return; }
        SdrRealm realm = SelectedRealm.Value;
        HashSet<string> kept = recommendedEntries.ToHashSet(StringComparer.Ordinal);
        ClearRecommendation();
        await management.ApplyRecommendationAsync(realm, kept);
        Message = management.Message;
    }

    [RelayCommand]
    void CancelMeasurement()
    {
        measureRequest++;
        currentPing?.Cancel();
    }

    [RelayCommand]
    Task RefreshAsync() => RefreshRealmAsync(SelectedRealm.Value, force: true);

    public Task RefreshDueAsync() => Task.WhenAll(Realms.Select(option => RefreshRealmAsync(option.Value)));

    async Task RefreshRealmAsync(SdrRealm realm, bool force = false)
    {
        if (lifetime.IsCancellationRequested || (!force && DateTimeOffset.UtcNow < due.GetValueOrDefault(realm)) || !refreshing.Add(realm))
            return;
        if (SelectedRealm.Value == realm) { RefreshStatus = Loc.T("正在检查 Steam 配置…"); }
        try
        {
            SdrSnapshot? updated = await catalog.RefreshAsync(realm, lifetime.Token);
            if (updated is not null)
            {
                failures.Remove(realm);
                due[realm] = DateTimeOffset.UtcNow.AddHours(1);
                await management.OnRefreshAsync(realm);
            }
            else { SetRetry(realm); }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (StorageError(ex))
        {
            SetRetry(realm);
            if (SelectedRealm.Value == realm) { Message = Loc.T("配置检查失败 · {0}", ex.Message); }
        }
        finally
        {
            refreshing.Remove(realm);
            if (!lifetime.IsCancellationRequested && SelectedRealm.Value == realm)
            {
                try { LoadSnapshot(); }
                catch (Exception ex) when (StorageError(ex)) { RefreshStatus = Loc.T("读取数据库失败 · {0}", ex.Message); }
            }
        }
    }

    void SetRetry(SdrRealm realm)
    {
        int attempt = failures[realm] = Math.Min(failures.GetValueOrDefault(realm) + 1, 4);
        int[] minutes = [5, 15, 30, 60];
        due[realm] = DateTimeOffset.UtcNow.AddMinutes(minutes[attempt - 1]);
    }

    [RelayCommand]
    async Task ImportSnapshotAsync()
    {
        SdrRealm realm = SelectedRealm.Value;
        OpenFileDialog picker = new() { Filter = Loc.T("SDR 快照 (*.json)|*.json"), CheckFileExists = true };
        if (picker.ShowDialog() != true) { return; }
        try
        {
            await catalog.ImportAsync(realm, picker.FileName);
            if (SelectedRealm.Value == realm) { LoadSnapshot(); }
            Message = Loc.T("快照已保存，可用于线路诊断");
        }
        catch (Exception ex) when (StorageError(ex)) { Message = Loc.T("导入失败 · {0}", ex.Message); }
    }

    [RelayCommand]
    async Task ExportSnapshotAsync()
    {
        SdrRealm realm = SelectedRealm.Value;
        SaveFileDialog picker = new() { Filter = Loc.T("SDR 快照 (*.json)|*.json"), FileName = $"dota2-{realm.WireName()}.json" };
        if (picker.ShowDialog() != true) { return; }
        try
        {
            await catalog.ExportAsync(realm, picker.FileName);
            Message = Loc.T("快照已导出");
        }
        catch (Exception ex) when (StorageError(ex)) { Message = Loc.T("导出失败 · {0}", ex.Message); }
    }

    internal static bool StorageError(Exception ex) =>
        SdrConfigClient.IsConfigError(ex) || ex is SqliteException or UnauthorizedAccessException;

    static string Stamp(DateTimeOffset value) => value.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public void Dispose()
    {
        Loc.Instance.Changed -= OnLanguageChanged;
        lifetime.Cancel();
    }
}
