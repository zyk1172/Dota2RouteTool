using SteamRouteTool.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using SteamRouteTool.Models;
using SteamRouteTool.Services;

namespace SteamRouteTool.ViewModels;

public sealed partial class RelayOption : ObservableObject
{
    public RelayOption(Relay relay, bool blocked)
    {
        Relay = relay;
        this.blocked = blocked;
    }
    internal Relay Relay { get; }
    public string Address => Relay.Address;
    public string Ports => $"{Relay.MinPort}–{Relay.MaxPort}";
    [ObservableProperty] bool blocked;
}

public sealed partial class RelayGroup : ObservableObject
{
    public RelayGroup(Pop pop, IReadOnlySet<Relay> blocked)
    {
        Pop = pop;
        Relays = pop.Relays.Select(relay => new RelayOption(relay, blocked.Contains(relay))).ToArray();
        foreach (RelayOption relay in Relays)
        {
            relay.PropertyChanged += (_, _) => OnPropertyChanged(nameof(IsBlocked));
        }
    }
    internal Pop Pop { get; }
    public string Name => Pop.Description;
    public string Code => Pop.Code;
    public IReadOnlyList<RelayOption> Relays { get; }
    [ObservableProperty] bool isExpanded;

    public bool? IsBlocked
    {
        get
        {
            int count = Relays.Count(relay => relay.Blocked);
            return count == 0 ? false : count == Relays.Count ? true : null;
        }
        set
        {
            foreach (RelayOption relay in Relays) { relay.Blocked = value == true; }
        }
    }
}

public sealed class FilterChoice : ObservableObject
{
    readonly string name;
    public FilterChoice(string value, string name)
    {
        Value = value;
        this.name = name;
        Loc.Instance.Changed += () => OnPropertyChanged(nameof(Name));
    }
    public string Value { get; }
    public string Name => Loc.T(name);
}

public sealed partial class ManagementViewModel : ObservableObject
{
    readonly SdrCatalog catalog;
    readonly DotaSettingsStore store;
    readonly DotaSettings settings;
    readonly DotaFirewall firewall;
    readonly SemaphoreSlim firewallGate = new(1);
    readonly object firewallSync = new();
    volatile bool shuttingDown;
    bool exitPrepared;
    IReadOnlyList<DotaFirewall.Rule>? uncommittedAutomaticRules;
    bool? dotaWasRunning;
    bool watching;
    bool selectedDraftChanged;
    bool updatingBatch;
    GamePreset? draftBeforeBatch;
    bool verifySavedProfile;
    internal long RuleIntentVersion { get; private set; }

    public ManagementViewModel(SdrCatalog catalog, DotaSettingsStore store, DotaSettings settings)
        : this(catalog, store, settings, new DotaFirewall()) { }

    internal ManagementViewModel(SdrCatalog catalog, DotaSettingsStore store, DotaSettings settings, DotaFirewall firewall)
    {
        this.catalog = catalog;
        this.store = store;
        this.settings = settings;
        this.firewall = firewall;
        theme = settings.Theme is "Light" or "Dark" ? settings.Theme : "System";
        selectedRealm = Realms.FirstOrDefault(option => option.Value == settings.ManagementRealm) ?? Realms[0];
        gamePath = DotaInstall.Validate(settings.GamePath) ?? DotaInstall.Find() ?? "";
        selectedRegion = RegionOptions.FirstOrDefault(item => item.Value == settings.ManagementRegionFilter) ?? RegionOptions[0];
        selectedState = StateOptions.FirstOrDefault(item => item.Value == settings.ManagementStatusFilter) ?? StateOptions[0];
        selectedSort = SortOptions.FirstOrDefault(item => item.Value == settings.ManagementSort) ?? SortOptions[0];
        BuildGroups(settings.Drafts.GetValueOrDefault(selectedRealm.Value) ??
            (settings.AppliedRealm == selectedRealm.Value ? settings.AppliedProfile : null));
        UpdatePresets();
        verifySavedProfile = settings.AppliedRealm.HasValue && settings.AppliedProfile != null;
        UpdateAppliedStatus();
        foreach (RealmChoice realm in Realms) { RecordKnownRoutes(realm.Value); }
        UpdateNewRoutesMessage();
        Loc.Instance.Changed += () =>
        {
            UpdateAppliedStatus();
            UpdateStartupStatus();
            UpdateNewRoutesMessage();
            Message = "";
            _ = RefreshFirewallAsync();
        };
    }

    public event Action? AppliedChanged;
    public IReadOnlySet<Relay> AppliedRelays { get; private set; } = new HashSet<Relay>();
    internal IReadOnlySet<Relay> AppliedFor(SdrRealm realm) => settings.AppliedRealm == realm ? AppliedRelays : new HashSet<Relay>();
    public IReadOnlyList<RealmChoice> Realms => RealmChoice.All;
    public IReadOnlyList<FilterChoice> RegionOptions { get; } =
    [new("All", "全部地区"), new(RegionClassifier.Asia, "亚洲"), new(RegionClassifier.Europe, "欧洲"),
     new(RegionClassifier.NorthAmerica, "北美洲"), new(RegionClassifier.SouthAmerica, "南美洲"),
     new(RegionClassifier.MiddleEast, "中东"), new(RegionClassifier.Africa, "非洲"),
     new(RegionClassifier.Oceania, "大洋洲"), new(RegionClassifier.Other, "其他")];
    public IReadOnlyList<FilterChoice> StateOptions { get; } =
    [new("All", "全部状态"), new("Allowed", "允许"), new("Partial", "部分屏蔽"), new("Blocked", "已屏蔽")];
    public IReadOnlyList<FilterChoice> SortOptions { get; } =
    [new("Name", "按名称"), new("Code", "按代码"), new("State", "按屏蔽状态")];
    [ObservableProperty] RealmChoice selectedRealm;
    [ObservableProperty] string gamePath;
    [ObservableProperty] IReadOnlyList<RelayGroup> groups = [];
    [ObservableProperty] IReadOnlyList<RelayGroup> visibleGroups = [];
    [ObservableProperty] string searchText = "";
    [ObservableProperty] FilterChoice selectedRegion;
    [ObservableProperty] FilterChoice selectedState;
    [ObservableProperty] FilterChoice selectedSort;
    [ObservableProperty] bool canUndoBatch;
    [ObservableProperty] string theme;
    [ObservableProperty] IReadOnlyList<GamePreset> presets = [];
    [ObservableProperty] GamePreset? selectedPreset;
    [ObservableProperty] string presetName = "";
    [ObservableProperty] string message = "";
    [ObservableProperty] string appliedStatus = "";
    [ObservableProperty] string startupStatus = "";
    [ObservableProperty] bool isApplying;
    [ObservableProperty] string firewallWarning = "";
    [ObservableProperty] string newRoutesMessage = "";

    partial void OnSelectedRealmChanging(RealmChoice value)
    {
        if (value is not null && SelectedRealm is not null) { RememberDraft(SelectedRealm.Value); }
    }

    partial void OnSelectedRealmChanged(RealmChoice value)
    {
        if (value is null) { return; }
        settings.ManagementRealm = value.Value;
        draftBeforeBatch = null;
        CanUndoBatch = false;
        BuildGroups(settings.Drafts.GetValueOrDefault(value.Value) ??
            (settings.AppliedRealm == value.Value ? settings.AppliedProfile : null));
        UpdatePresets();
        UpdateNewRoutesMessage();
        selectedDraftChanged = false;
        Save();
    }

    partial void OnSelectedPresetChanged(GamePreset? value)
    {
        if (value != null) { PresetName = value.Name; }
    }

    partial void OnThemeChanged(string value)
    {
        if (value is not ("Light" or "Dark" or "System")) { return; }
        settings.Theme = value;
        Save();
        AppTheme.Apply(value);
    }

    IEnumerable<Pop> GetPops(SdrRealm realm) => catalog.Get(realm, forFirewall: true).Topology.Pops.Values.Where(p => p.Relays.Count > 0);

    void BuildGroups(GamePreset? preset)
    {
        draftBeforeBatch = null;
        CanUndoBatch = false;
        HashSet<string> expanded = Groups.Where(group => group.IsExpanded).Select(group => group.Code).ToHashSet();
        Pop[] pops = GetPops(SelectedRealm.Value).OrderBy(pop => pop.Description, StringComparer.CurrentCulture).ToArray();
        HashSet<Relay> blocked = preset is null ? [] : PresetLogic.Resolve(preset, pops, settings.BlockNewRoutes);
        Groups = pops.Select(pop => new RelayGroup(pop, blocked) { IsExpanded = expanded.Contains(pop.Code) }).ToArray();
        foreach (RelayOption row in Groups.SelectMany(group => group.Relays))
            row.PropertyChanged += (_, _) =>
            {
                selectedDraftChanged = true;
                if (!updatingBatch) { draftBeforeBatch = null; CanUndoBatch = false; }
                UpdateVisibleGroups();
            };
        UpdateVisibleGroups();
    }

    partial void OnSearchTextChanged(string value) => UpdateVisibleGroups();
    partial void OnSelectedRegionChanged(FilterChoice value)
    {
        if (value is null) { return; }
        settings.ManagementRegionFilter = value.Value;
        UpdateVisibleGroups();
        Save();
    }
    partial void OnSelectedStateChanged(FilterChoice value)
    {
        if (value is null) { return; }
        settings.ManagementStatusFilter = value.Value;
        UpdateVisibleGroups();
        Save();
    }
    partial void OnSelectedSortChanged(FilterChoice value)
    {
        if (value is null) { return; }
        settings.ManagementSort = value.Value;
        UpdateVisibleGroups();
        Save();
    }

    void UpdateVisibleGroups()
    {
        string text = SearchText.Trim();
        IEnumerable<RelayGroup> shown = Groups.Where(group =>
            (text.Length == 0 || group.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || group.Code.Contains(text, StringComparison.OrdinalIgnoreCase)) &&
            (SelectedRegion.Value == "All" || group.Pop.Region == SelectedRegion.Value) &&
            (SelectedState.Value == "All" || SelectedState.Value switch
            {
                "Allowed" => group.IsBlocked == false,
                "Partial" => group.IsBlocked is null,
                "Blocked" => group.IsBlocked == true,
                _ => true
            }));
        VisibleGroups = (SelectedSort.Value switch
        {
            "Code" => shown.OrderBy(group => group.Code, StringComparer.CurrentCultureIgnoreCase),
            "State" => shown.OrderByDescending(group => group.IsBlocked == true).ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => shown.OrderBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase)
        }).ToArray();
    }

    void ChangeVisibleGroups(bool block, bool exceptShown = false)
    {
        HashSet<RelayGroup> shown = VisibleGroups.ToHashSet();
        if (shown.Count == 0) { Message = Loc.T("当前没有符合筛选条件的节点"); return; }
        draftBeforeBatch = Capture("");
        updatingBatch = true;
        try
        {
            foreach (RelayGroup group in Groups.Where(group => exceptShown || shown.Contains(group)))
                group.IsBlocked = exceptShown ? !shown.Contains(group) : block;
        }
        finally { updatingBatch = false; }
        CanUndoBatch = true;
        Message = Loc.T("选择已更新，点击「应用屏蔽」写入防火墙");
        SaveDraft();
    }

    [RelayCommand] void BlockShown() => ChangeVisibleGroups(true);
    [RelayCommand] void AllowShown() => ChangeVisibleGroups(false);
    [RelayCommand] void BlockExceptShown() => ChangeVisibleGroups(false, exceptShown: true);
    [RelayCommand]
    void UndoBatch()
    {
        if (draftBeforeBatch is not { } previous) { return; }
        BuildGroups(previous);
        selectedDraftChanged = true;
        draftBeforeBatch = null;
        CanUndoBatch = false;
        Message = Loc.T("已撤销上次批量修改");
        SaveDraft();
    }

    bool DraftMatchesApplied(SdrRealm realm, IReadOnlyList<Pop> pops)
    {
        if (SelectedRealm.Value != realm) { return false; }
        HashSet<Relay> draft = PresetLogic.Resolve(Capture(""), pops, settings.BlockNewRoutes);
        HashSet<Relay> applied = settings.AppliedRealm == realm && settings.AppliedProfile is { } profile
            ? PresetLogic.Resolve(profile, pops, settings.BlockNewRoutes) : [];
        return draft.SetEquals(applied);
    }

    void SyncDraft(SdrRealm realm, GamePreset applied)
    {
        settings.Drafts[realm] = applied;
        BuildGroups(applied);
        selectedDraftChanged = false;
    }

    void UpdatePresets(string? active = null)
    {
        Presets = settings.Presets.GetValueOrDefault(SelectedRealm.Value)?.ToArray() ?? [];
        SelectedPreset = active == null ? null : PresetLogic.Find(Presets, active);
        UpdateStartupStatus();
    }

    void UpdateStartupStatus()
    {
        StartupStatus = settings.StartupRealm is SdrRealm realm &&
            settings.StartupPresets.TryGetValue(realm, out string? name)
            ? Loc.T("Dota 2 启动时应用 {0} · {1}", realm.DisplayName(), name) : Loc.T("游戏启动时保持当前规则");
    }

    void UpdateAppliedStatus()
    {
        AppliedStatus = verifySavedProfile ? Loc.T("已保存的屏蔽规则待核对") : settings.AppliedRealm is SdrRealm realm
            ? Loc.T("当前屏蔽 · {0} · {1} 个中继地址", realm.DisplayName(), AppliedRelays.Count)
            : Loc.T("当前未应用此工具的屏蔽规则");
    }

    GamePreset Capture(string name) => PresetLogic.Capture(name, Groups.Select(group => group.Pop),
        Groups.SelectMany(group => group.Relays).Where(row => row.Blocked).Select(row => row.Relay).ToHashSet());

    void RememberDraft(SdrRealm realm)
    {
        if (selectedDraftChanged)
        {
            settings.Drafts[realm] = Capture("");
            selectedDraftChanged = false;
        }
    }

    public void SaveDraft()
    {
        RememberDraft(SelectedRealm.Value);
        Save();
    }

    [RelayCommand]
    public async Task RefreshFirewallAsync()
    {
        try
        {
            int disabled = await Task.Run(firewall.GetDisabledActiveProfiles);
            List<string> profiles = [];
            if ((disabled & 1) != 0) { profiles.Add(Loc.T("域网络")); }
            if ((disabled & 2) != 0) { profiles.Add(Loc.T("专用网络")); }
            if ((disabled & 4) != 0) { profiles.Add(Loc.T("公用网络")); }
            FirewallWarning = profiles.Count == 0 ? "" : Loc.T("Windows 防火墙在 {0} 中已关闭，屏蔽规则可能不生效", string.Join(", ", profiles));
        }
        catch (Exception ex) when (IsFirewallError(ex) || ex is InvalidCastException or
            Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or System.Reflection.TargetInvocationException)
        {
            FirewallWarning = Loc.T("无法读取 Windows 防火墙状态，请检查防火墙服务");
        }
    }

    [RelayCommand]
    void OpenFirewallSettings() => Shell.Open("firewall.cpl");

    [RelayCommand]
    void ChooseGame()
    {
        if (IsApplying) { return; }
        OpenFileDialog picker = new() { Filter = "Dota 2 (dota2.exe)|dota2.exe", CheckFileExists = true };
        if (picker.ShowDialog() != true) { return; }
        if (DotaInstall.Validate(picker.FileName) is not string exe) { Message = Loc.T("请选择有效的 dota2.exe"); return; }
        ChangePath(exe);
    }

    [RelayCommand]
    void DetectGame()
    {
        if (IsApplying) { return; }
        string? detected = DotaInstall.Find();
        if (detected is null) { Message = Loc.T("Steam 中未找到 Dota 2，请手动选择 dota2.exe"); return; }
        ChangePath(detected);
    }

    void ChangePath(string path)
    {
        if (string.Equals(path, GamePath, StringComparison.OrdinalIgnoreCase)) { return; }
        GamePath = path;
        settings.GamePath = path;
        dotaWasRunning = null;
        Save();
        Message = settings.AppliedRealm.HasValue ? Loc.T("路径已保存。请重新应用屏蔽以更新已存在的规则") : Loc.T("Dota 2 路径已保存");
    }

    public Task ApplyRecommendationAsync(SdrRealm realm, IReadOnlySet<string> keptCodes)
    {
        RuleIntentVersion++;
        Pop[] pops = GetPops(realm).ToArray();
        GamePreset recommended = new()
        {
            KnownRoutes = pops.Select(pop => pop.Code).ToList(),
            BlockedRoutes = pops.Where(pop => !keptCodes.Contains(pop.Code)).Select(pop => pop.Code).ToList()
        };
        return ApplyProfileAsync(realm, recommended);
    }

    public IReadOnlyList<GamePreset> TrayPresets(SdrRealm realm) => settings.Presets.GetValueOrDefault(realm) ?? [];

    public Task ApplyTrayPresetAsync(SdrRealm realm, GamePreset preset)
    {
        RuleIntentVersion++;
        return ApplyProfileAsync(realm, preset, addedRoutes: UnhandledNewRoutes(realm));
    }

    [RelayCommand]
    void SavePreset()
    {
        if (PresetLogic.CleanName(PresetName) is not string name) { Message = Loc.T("请输入预设名称"); return; }
        SdrRealm realm = SelectedRealm.Value;
        if (!settings.Presets.TryGetValue(realm, out List<GamePreset>? items)) { settings.Presets[realm] = items = []; }
        GamePreset next = Capture(name);
        int index = items.FindIndex(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (index < 0) { items.Add(next); }
        else { items[index] = next; }
        UpdatePresets(name);
        Message = Loc.T("预设已保存 · {0}", name);
        SaveDraft();
    }

    [RelayCommand]
    void LoadPreset()
    {
        if (SelectedPreset is not { } preset) { return; }
        settings.Drafts[SelectedRealm.Value] = preset;
        BuildGroups(preset);
        selectedDraftChanged = false;
        Message = Loc.T("已载入 {0}。点击「应用屏蔽」写入防火墙", preset.Name);
        Save();
    }

    [RelayCommand]
    void DeletePreset()
    {
        if (SelectedPreset is not { } preset) { return; }
        SdrRealm realm = SelectedRealm.Value;
        settings.Presets[realm].Remove(preset);
        if (string.Equals(settings.StartupPresets.GetValueOrDefault(realm), preset.Name, StringComparison.OrdinalIgnoreCase))
        {
            settings.StartupPresets.Remove(realm);
            if (settings.StartupRealm == realm) { settings.StartupRealm = null; }
        }
        UpdatePresets();
        Save();
    }

    [RelayCommand]
    void EnableStartupPreset()
    {
        if (SelectedPreset is not { } preset) { Message = Loc.T("请先选择一个已保存的预设"); return; }
        SdrRealm realm = SelectedRealm.Value;
        settings.StartupPresets[realm] = preset.Name;
        settings.StartupRealm = realm;
        UpdateStartupStatus();
        Save();
    }

    [RelayCommand]
    void DisableStartupPreset()
    {
        settings.StartupRealm = null;
        UpdateStartupStatus();
        Save();
    }

    [RelayCommand]
    void ImportLegacyPresets()
    {
        try
        {
            if (!File.Exists(DotaSettingsStore.LegacyPath)) { Message = Loc.T("没有找到旧版 Steam Route Tool 的设置文件"); return; }
            if (!settings.Presets.TryGetValue(SdrRealm.Global, out List<GamePreset>? global))
                settings.Presets[SdrRealm.Global] = global = [];
            int previous = global.Count;
            foreach (GamePreset preset in DotaSettingsStore.LoadLegacyPresets())
            {
                if (PresetLogic.Find(global, preset.Name) == null) { global.Add(preset); }
            }
            if (SelectedRealm.Value == SdrRealm.Global) { UpdatePresets(); }
            Message = Loc.T("已导入 {0} 个国际服 Dota 2 预设", global.Count - previous);
            Save();
        }
        catch (Exception ex) when (DiagnosticsViewModel.StorageError(ex)) { Message = Loc.T("导入预设失败 · {0}", ex.Message); }
    }

    [RelayCommand]
    Task ApplyAsync()
    {
        RuleIntentVersion++;
        SdrRealm realm = SelectedRealm.Value;
        GamePreset draft = selectedDraftChanged || !settings.Drafts.TryGetValue(realm, out GamePreset? saved) ? Capture("") : saved;
        settings.Drafts[realm] = draft;
        selectedDraftChanged = false;
        return ApplyProfileAsync(realm, draft);
    }

    [RelayCommand]
    async Task ClearAsync()
    {
        RuleIntentVersion++;
        await firewallGate.WaitAsync();
        IsApplying = true;
        try
        {
            if (!await Task.Run(() => ExecuteFirewall(firewall.Clear))) { return; }
            settings.AppliedRealm = null;
            settings.AppliedProfile = null;
            ClearAutomaticBaseline();
            verifySavedProfile = false;
            AppliedRelays = new HashSet<Relay>();
            UpdateAppliedStatus();
            AppliedChanged?.Invoke();
            Message = Loc.T("已清除 Dota 2 网络助手的屏蔽规则");
            Save();
        }
        catch (Exception ex) when (IsFirewallError(ex)) { Message = Loc.T("清除规则失败 · {0}", ex.Message); }
        finally { IsApplying = false; firewallGate.Release(); }
    }

    // Re-read the active intent inside the gate. A queued refresh must not restore a preset
    // that the user replaced or cleared while a previous COM operation was in progress.
    async Task ApplyProfileAsync(SdrRealm realm, GamePreset preset, bool reconcile = false, bool onGameStart = false,
        IReadOnlyCollection<string>? addedRoutes = null, long? expectedRuleVersion = null, bool onlyWhenNoRules = false)
    {
        await firewallGate.WaitAsync();
        IsApplying = true;
        try
        {
            if (expectedRuleVersion.HasValue && expectedRuleVersion.Value != RuleIntentVersion) { return; }
            if (onlyWhenNoRules && settings.AppliedRealm.HasValue) { return; }
            if (reconcile)
            {
                if (settings.AppliedRealm != realm || settings.AppliedProfile is not { } active) { return; }
                preset = active;
            }
            if (onGameStart && (settings.StartupRealm != realm ||
                !string.Equals(settings.StartupPresets.GetValueOrDefault(realm), preset.Name, StringComparison.OrdinalIgnoreCase)))
                return;
            if (DotaInstall.Validate(GamePath) is not string exe) { Message = Loc.T("请先选择有效的 dota2.exe"); return; }
            Pop[] pops = GetPops(realm).ToArray();
            if (settings.BlockNewRoutes && addedRoutes is { Count: > 0 }) { preset = WithBlockedRoutes(preset, addedRoutes); }
            HashSet<Relay> blocked = PresetLogic.Resolve(preset, pops, settings.BlockNewRoutes);
            if (!await Task.Run(() => ExecuteFirewall(() => firewall.Apply(exe, pops, blocked)))) { return; }
            bool syncDraft = DraftMatchesApplied(realm, pops);
            if (settings.BlockNewRoutes && addedRoutes is { Count: > 0 })
            {
                if (settings.AutoBaselineRealm == realm && settings.AutoBaselineProfile is { } baseline)
                    settings.AutoBaselineProfile = WithBlockedRoutes(baseline, addedRoutes);
                if (!settings.HandledNewRoutes.TryGetValue(realm, out List<string>? handled))
                    settings.HandledNewRoutes[realm] = handled = [];
                handled.AddRange(addedRoutes.Except(handled, StringComparer.Ordinal));
            }
            verifySavedProfile = false;
            settings.GamePath = exe;
            settings.AppliedRealm = realm;
            settings.AppliedProfile = preset;
            if (!reconcile) { ClearAutomaticBaseline(); }
            if (syncDraft) { SyncDraft(realm, preset); }
            AppliedRelays = blocked;
            UpdateAppliedStatus();
            AppliedChanged?.Invoke();
            if (SelectedRealm.Value == realm) { UpdateNewRoutesMessage(); }
            Message = Loc.T("已应用 {0} 的 Dota 2 屏蔽规则", realm.DisplayName());
            Save();
        }
        catch (Exception ex) when (IsFirewallError(ex)) { Message = Loc.T("应用规则失败 · {0}", ex.Message); }
        finally { IsApplying = false; firewallGate.Release(); }
    }

    static GamePreset WithBlockedRoutes(GamePreset preset, IEnumerable<string> codes) => new()
    {
        Name = preset.Name,
        KnownRoutes = preset.KnownRoutes.ToList(),
        BlockedRoutes = preset.BlockedRoutes.Concat(codes).Distinct(StringComparer.Ordinal).ToList(),
        BlockedRelays = preset.BlockedRelays.ToList()
    };

    void RecordKnownRoutes(SdrRealm realm)
    {
        Pop[] pops = GetPops(realm).ToArray();
        HashSet<string> current = pops.Select(pop => pop.Code).ToHashSet(StringComparer.Ordinal);
        List<string>? known = settings.KnownRoutes.GetValueOrDefault(realm);
        bool changed = known is null || !current.SetEquals(known);
        List<string> added = PresetLogic.FindNewRoutes(known, pops).Select(pop => pop.Code).ToList();
        if (settings.PendingNewRoutes.TryGetValue(realm, out List<string>? pending))
            changed |= pending.RemoveAll(code => !current.Contains(code)) > 0;
        if (settings.HandledNewRoutes.TryGetValue(realm, out List<string>? handled))
            changed |= handled.RemoveAll(code => !current.Contains(code)) > 0;
        if (added.Count > 0)
        {
            if (pending is null) { settings.PendingNewRoutes[realm] = pending = []; }
            pending.AddRange(added.Except(pending, StringComparer.Ordinal));
        }
        settings.KnownRoutes[realm] = current.ToList();
        if (changed) { Save(); }
    }

    List<string> UnhandledNewRoutes(SdrRealm realm)
    {
        var pending = settings.PendingNewRoutes.GetValueOrDefault(realm) ?? [];
        var handled = settings.HandledNewRoutes.GetValueOrDefault(realm) ?? [];
        return pending.Except(handled, StringComparer.Ordinal).ToList();
    }

    void UpdateNewRoutesMessage()
    {
        var pending = settings.PendingNewRoutes.GetValueOrDefault(SelectedRealm.Value) ?? [];
        NewRoutesMessage = pending.Count == 0 ? "" : Loc.T("发现 {0} 个新中继节点 · {1}", pending.Count, string.Join(", ", pending));
        if (pending.Count > 0 && settings.BlockNewRoutes && UnhandledNewRoutes(SelectedRealm.Value).Count == 0)
            NewRoutesMessage += " · " + Loc.T("已自动屏蔽");
    }

    [RelayCommand]
    void StageNewRoutes()
    {
        var pending = settings.PendingNewRoutes.GetValueOrDefault(SelectedRealm.Value) ?? [];
        foreach (RelayGroup group in Groups.Where(group => pending.Contains(group.Code))) { group.IsBlocked = true; }
        settings.PendingNewRoutes.Remove(SelectedRealm.Value);
        settings.HandledNewRoutes.Remove(SelectedRealm.Value);
        UpdateNewRoutesMessage();
        Message = Loc.T("新增节点已设为屏蔽，点击「应用屏蔽」写入防火墙");
        SaveDraft();
    }

    bool ExecuteFirewall(Action action)
    {
        lock (firewallSync)
        {
            if (shuttingDown) { return false; }
            action();
            return true;
        }
    }

    public void PrepareExit()
    {
        if (exitPrepared) { return; }
        exitPrepared = true;
        shuttingDown = true;
        try
        {
            lock (firewallSync)
            {
                if (uncommittedAutomaticRules is { } previous)
                {
                    firewall.Restore(previous);
                    uncommittedAutomaticRules = null;
                }
                if (settings.UnblockOnExit) { firewall.Clear(); }
            }
        }
        catch (Exception ex) when (IsFirewallError(ex))
        {
            System.Windows.MessageBox.Show(Loc.T("退出时无法清除防火墙规则 · {0}", ex.Message), Loc.T("AppTitle"));
        }
    }

    void ClearAutomaticBaseline()
    {
        settings.AutoBaselineRealm = null;
        settings.AutoBaselineProfile = null;
        settings.AutoBlockedAddresses.Clear();
    }

    internal async Task<string> ApplyLatencyFilterAsync(SdrRealm realm, Destination destination,
        IReadOnlyDictionary<string, int?> samples, long ruleVersion, Func<bool> isCurrent)
    {
        await firewallGate.WaitAsync();
        IsApplying = true;
        try
        {
            if (ruleVersion != RuleIntentVersion || !isCurrent()) { return ""; }
            if (DotaInstall.Validate(GamePath) is not string exe) { return Loc.T("请选择有效的 dota2.exe 后再应用自动屏蔽"); }

            SdrSnapshot official = catalog.Get(realm, forFirewall: true);
            Destination? officialDestination = DestinationRoutes.List(official).FirstOrDefault(item => item.Name == destination.Name);
            if (officialDestination is null) { return Loc.T("官方配置中没有此目的地，未更改防火墙规则"); }
            Pop[] pops = official.Topology.Pops.Values.Where(pop => pop.Relays.Count > 0).ToArray();
            bool continuing = settings.AutoBaselineRealm == realm && settings.AutoBaselineProfile != null && settings.AppliedRealm == realm;
            GamePreset baseline = continuing ? settings.AutoBaselineProfile! :
                settings.AppliedRealm == realm && settings.AppliedProfile is { } active ? active : new GamePreset();
            HashSet<string> previous = continuing ? settings.AutoBlockedAddresses.ToHashSet(StringComparer.Ordinal) : [];
            int threshold = Math.Clamp(settings.LatencyThresholdMs, 1, 60000);
            LatencyFilter.Result result = LatencyFilter.Evaluate(official.Topology, officialDestination, samples, previous, threshold);
            if (result.MeasuredAddresses == 0) { return Loc.T("没有足够的延迟数据，未更改防火墙规则"); }
            GamePreset effective = LatencyFilter.CombineWithManualBlocks(baseline, result.BlockedAddresses);
            HashSet<Relay> blocked = PresetLogic.Resolve(effective, pops, settings.BlockNewRoutes);
            IReadOnlyList<DotaFirewall.Rule>? previousRules = null;
            if (!await Task.Run(() => ExecuteFirewall(() =>
                {
                    previousRules = firewall.Snapshot();
                    firewall.Apply(exe, pops, blocked);
                    uncommittedAutomaticRules = previousRules;
                }))) { return ""; }
            if (shuttingDown || ruleVersion != RuleIntentVersion || !isCurrent())
            {
                if (previousRules is not null) { await RestoreAutomaticRulesAsync(previousRules); }
                return "";
            }

            bool syncDraft = DraftMatchesApplied(realm, pops);
            var previousState = (settings.GamePath, settings.AutoBaselineRealm, settings.AutoBaselineProfile,
                settings.AutoBlockedAddresses, settings.AppliedRealm, settings.AppliedProfile);
            bool hadDraft = settings.Drafts.TryGetValue(realm, out GamePreset? previousDraft);
            settings.GamePath = exe;
            settings.AutoBaselineRealm = realm;
            settings.AutoBaselineProfile = baseline;
            settings.AutoBlockedAddresses = result.BlockedAddresses.ToList();
            settings.AppliedRealm = realm;
            settings.AppliedProfile = effective;
            if (syncDraft) { settings.Drafts[realm] = effective; }
            if (!Save())
            {
                string saveError = Message;
                (settings.GamePath, settings.AutoBaselineRealm, settings.AutoBaselineProfile,
                    settings.AutoBlockedAddresses, settings.AppliedRealm, settings.AppliedProfile) = previousState;
                if (syncDraft)
                {
                    if (hadDraft) { settings.Drafts[realm] = previousDraft!; }
                    else { settings.Drafts.Remove(realm); }
                }
                if (previousRules is not null) { await RestoreAutomaticRulesAsync(previousRules); }
                return saveError;
            }
            lock (firewallSync) { uncommittedAutomaticRules = null; }
            if (syncDraft) { SyncDraft(realm, effective); }
            verifySavedProfile = false;
            AppliedRelays = blocked;
            UpdateAppliedStatus();
            AppliedChanged?.Invoke();
            Message = Loc.T("已按 {0} 的 {1} ms 阈值更新屏蔽规则", destination.DisplayName, threshold);
            return Loc.T("本次 {0} 个地址超限 · 自动屏蔽合计 {1} 个 · {2} 个地址缺数据，保持原状", result.ExceededAddresses, result.BlockedAddresses.Count, result.UnknownAddresses);
        }
        catch (Exception ex) when (IsFirewallError(ex)) { return Loc.T("自动屏蔽失败 · {0}", ex.Message); }
        finally { IsApplying = false; firewallGate.Release(); }
    }

    async Task RestoreAutomaticRulesAsync(IReadOnlyList<DotaFirewall.Rule> previous)
    {
        await Task.Run(() => ExecuteFirewall(() =>
        {
            firewall.Restore(previous);
            uncommittedAutomaticRules = null;
        }));
    }

    internal async Task OnRefreshAsync(SdrRealm realm)
    {
        _ = RefreshFirewallAsync();
        long ruleVersion = RuleIntentVersion;
        RecordKnownRoutes(realm);
        if (settings.BlockNewRoutes && settings.AppliedRealm is null && SelectedRealm.Value == realm && UnhandledNewRoutes(realm) is { Count: > 0 } newRoutes)
            await ApplyProfileAsync(realm, new GamePreset(), addedRoutes: newRoutes,
                expectedRuleVersion: ruleVersion, onlyWhenNoRules: true);
        if (SelectedRealm.Value == realm)
        {
            RememberDraft(realm);
            BuildGroups(settings.Drafts.GetValueOrDefault(realm) ??
                (settings.AppliedRealm == realm ? settings.AppliedProfile : null));
            UpdateNewRoutesMessage();
        }
        if (settings.AppliedRealm == realm && settings.AppliedProfile is { } profile)
            await ApplyProfileAsync(realm, profile, reconcile: true,
                addedRoutes: UnhandledNewRoutes(realm), expectedRuleVersion: ruleVersion);
    }

    internal async Task ApplyNewRouteSettingAsync()
    {
        long ruleVersion = RuleIntentVersion;
        if (settings.BlockNewRoutes && settings.AppliedRealm is { } realm && settings.AppliedProfile is { } profile)
            await ApplyProfileAsync(realm, profile, reconcile: true,
                addedRoutes: UnhandledNewRoutes(realm), expectedRuleVersion: ruleVersion);
        if (SelectedRealm != null)
        {
            RememberDraft(SelectedRealm.Value);
            BuildGroups(settings.Drafts.GetValueOrDefault(SelectedRealm.Value) ??
                (settings.AppliedRealm == SelectedRealm.Value ? settings.AppliedProfile : null));
        }
    }

    public async Task CheckGameAsync()
    {
        if (watching) { return; }
        string? exe = DotaInstall.Validate(GamePath);
        if (exe is null) { dotaWasRunning = null; return; }
        watching = true;
        try
        {
            if (verifySavedProfile && settings.AppliedRealm is { } previousRealm && settings.AppliedProfile is { } previous)
            {
                // Retry failures on the next config refresh, not on every four-second process poll.
                if (dotaWasRunning is null)
                    await ApplyProfileAsync(previousRealm, previous, reconcile: true,
                        addedRoutes: UnhandledNewRoutes(previousRealm));
            }
            if (dotaWasRunning is null && settings.BlockNewRoutes && settings.AppliedRealm is null &&
                UnhandledNewRoutes(SelectedRealm.Value) is { Count: > 0 } newRoutes)
                await ApplyProfileAsync(SelectedRealm.Value, new GamePreset(), addedRoutes: newRoutes,
                    expectedRuleVersion: RuleIntentVersion, onlyWhenNoRules: true);
            bool running = await Task.Run(() => DotaInstall.IsRunning(exe));
            if (!string.Equals(exe, GamePath, StringComparison.OrdinalIgnoreCase)) { return; }
            bool started = dotaWasRunning == false && running;
            dotaWasRunning = running;
            if (started && settings.StartupRealm is SdrRealm realm &&
                settings.StartupPresets.TryGetValue(realm, out string? name) &&
                PresetLogic.Find(settings.Presets.GetValueOrDefault(realm) ?? [], name) is { } preset)
            {
                RuleIntentVersion++;
                await ApplyProfileAsync(realm, preset, onGameStart: true, addedRoutes: UnhandledNewRoutes(realm));
            }
        }
        finally { watching = false; }
    }

    bool Save()
    {
        try { store.Save(settings); return true; }
        catch (Exception ex) when (DiagnosticsViewModel.StorageError(ex))
        {
            Message = Loc.T("保存设置失败 · {0}", ex.Message);
            return false;
        }
    }

    static bool IsFirewallError(Exception ex) => DiagnosticsViewModel.StorageError(ex) ||
        ex is System.Runtime.InteropServices.COMException or System.Security.SecurityException;
}
