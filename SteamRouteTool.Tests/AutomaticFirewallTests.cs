using System.Collections;
using System.Dynamic;
using Microsoft.Data.Sqlite;
using SteamRouteTool.Models;
using SteamRouteTool.Services;
using SteamRouteTool.ViewModels;

namespace SteamRouteTool.Tests;

public sealed class AutomaticFirewallTests : IDisposable
{
    public sealed class Rules : IEnumerable
    {
        readonly List<dynamic> rules = [];
        public Action? OnNextAdd { get; set; }
        public void Add(dynamic rule)
        {
            Action? callback = OnNextAdd;
            OnNextAdd = null;
            callback?.Invoke();
            rules.Add(rule);
        }
        public void Remove(string name) => rules.RemoveAt(rules.FindIndex(rule => (string)rule.Name == name));
        public IEnumerator GetEnumerator() => rules.GetEnumerator();
    }

    readonly string directory = Path.Combine(Path.GetTempPath(), $"dota-auto-{Guid.NewGuid():N}");
    readonly HttpClient http = new();
    readonly DotaFirewall firewall;
    readonly Rules rules = new();
    readonly SdrCatalog catalog;
    readonly DotaSettings settings;
    readonly string executable;
    readonly Relay manualRelay;
    readonly Relay automaticRelay;
    readonly Destination destination;

    public AutomaticFirewallTests()
    {
        Directory.CreateDirectory(directory);
        executable = Path.Combine(directory, "dota2.exe");
        File.WriteAllText(executable, "test executable");
        dynamic policy = new ExpandoObject();
        policy.Rules = rules;
        firewall = new DotaFirewall(() => policy, () => new ExpandoObject());
        catalog = new SdrCatalog(new SdrDatabase(Path.Combine(directory, "sdr.sqlite")), new SdrConfigClient(http));
        SdrSnapshot snapshot = catalog.Get(SdrRealm.Global, forFirewall: true);
        manualRelay = snapshot.Topology.Pops["sgp"].Relays[0];
        automaticRelay = snapshot.Topology.Pops["hkg"].Relays[0];
        destination = DestinationRoutes.List(snapshot).Single(item => item.Codes.Contains("sgp"));
        GamePreset baseline = new() { BlockedRelays = [manualRelay.Address] };
        settings = new DotaSettings { GamePath = executable, AppliedRealm = SdrRealm.Global, AppliedProfile = baseline };
        Pop[] pops = snapshot.Topology.Pops.Values.Where(pop => pop.Relays.Count > 0).ToArray();
        firewall.Apply(executable, pops, PresetLogic.Resolve(baseline, pops));
    }

    ManagementViewModel CreateManagement(string? settingsPath = null) => new(catalog,
        new DotaSettingsStore(settingsPath ?? Path.Combine(directory, "settings.json")), settings, firewall);

    [Fact]
    public async Task AutomaticUpdatesKeepManualBlocksAndRemoveOnlyPreviousAutomaticBlocks()
    {
        ManagementViewModel management = CreateManagement();
        string first = await management.ApplyLatencyFilterAsync(SdrRealm.Global, destination,
            new Dictionary<string, int?> { [automaticRelay.Address] = 120 }, management.RuleIntentVersion, () => true);

        Assert.Contains(automaticRelay.Address, settings.AutoBlockedAddresses);
        Assert.Contains(manualRelay.Address, settings.AutoBaselineProfile!.BlockedRelays);
        Assert.Contains(manualRelay.Address, settings.AppliedProfile!.BlockedRelays);
        Assert.True(management.Groups.Single(group => group.Code == "hkg").Relays.Single(row => row.Address == automaticRelay.Address).Blocked);
        Assert.Contains(automaticRelay.Address, new DotaSettingsStore(Path.Combine(directory, "settings.json")).Load().Drafts[SdrRealm.Global].BlockedRelays);
        Assert.NotEmpty(first);

        await management.ApplyLatencyFilterAsync(SdrRealm.Global, destination,
            new Dictionary<string, int?> { [automaticRelay.Address] = 1 }, management.RuleIntentVersion, () => true);
        Assert.DoesNotContain(automaticRelay.Address, settings.AutoBlockedAddresses);
        Assert.Contains(manualRelay.Address, settings.AppliedProfile!.BlockedRelays);
        Assert.DoesNotContain(firewall.Snapshot(), rule => rule.Addresses.Contains(automaticRelay.Address));
        Assert.Contains(firewall.Snapshot(), rule => rule.Addresses.Contains(manualRelay.Address));
    }

    [Fact]
    public async Task AutomaticUpdatesDoNotReplaceAnUnappliedManualDraft()
    {
        ManagementViewModel management = CreateManagement();
        RelayGroup draft = management.Groups.First(group => group.Code != "hkg" && group.Code != "sgp");
        draft.IsBlocked = true;

        await management.ApplyLatencyFilterAsync(SdrRealm.Global, destination,
            new Dictionary<string, int?> { [automaticRelay.Address] = 120 }, management.RuleIntentVersion, () => true);

        Assert.True(draft.IsBlocked);
        Assert.Contains(draft, management.Groups);
    }

    [Fact]
    public void ExitCleanupRemovesOnlyRulesAndKeepsTheSavedProfile()
    {
        settings.UnblockOnExit = true;
        ManagementViewModel management = CreateManagement();
        Assert.NotEmpty(firewall.Snapshot());

        management.PrepareExit();

        Assert.Empty(firewall.Snapshot());
        Assert.Equal(SdrRealm.Global, settings.AppliedRealm);
        Assert.Contains(manualRelay.Address, settings.AppliedProfile!.BlockedRelays);
    }

    [Fact]
    public async Task NewNodesAreBlockedOnceAndCanBeManuallyAllowedAfterward()
    {
        settings.BlockNewRoutes = true;
        settings.KnownRoutes[SdrRealm.Global] = catalog.Get(SdrRealm.Global, forFirewall: true).Topology.Pops.Values
            .Where(pop => pop.Relays.Count > 0 && pop.Code != "hkg").Select(pop => pop.Code).ToList();
        ManagementViewModel management = CreateManagement();

        await management.OnRefreshAsync(SdrRealm.Global);
        Assert.True(management.Groups.Single(group => group.Code == "hkg").IsBlocked);
        Assert.Contains("hkg", settings.HandledNewRoutes[SdrRealm.Global]);

        management.Groups.Single(group => group.Code == "hkg").IsBlocked = false;
        await management.ApplyCommand.ExecuteAsync(null);
        await management.OnRefreshAsync(SdrRealm.Global);
        Assert.False(management.Groups.Single(group => group.Code == "hkg").IsBlocked);
        Assert.DoesNotContain(firewall.Snapshot(), rule => rule.Addresses.Contains(automaticRelay.Address));
    }

    [Fact]
    public async Task AStaleSelectionRestoresThePreviousFirewallRules()
    {
        ManagementViewModel management = CreateManagement();
        IReadOnlyList<DotaFirewall.Rule> before = firewall.Snapshot();
        using ManualResetEventSlim entered = new();
        using ManualResetEventSlim resume = new();
        using CancellationTokenSource selection = new();
        rules.OnNextAdd = () => { entered.Set(); Assert.True(resume.Wait(TimeSpan.FromSeconds(10))); };

        Task<string> apply = management.ApplyLatencyFilterAsync(SdrRealm.Global, destination,
            new Dictionary<string, int?> { [automaticRelay.Address] = 120 }, management.RuleIntentVersion,
            () => !selection.IsCancellationRequested);
        Assert.True(await Task.Run(() => entered.Wait(TimeSpan.FromSeconds(10))));
        selection.Cancel();
        resume.Set();

        Assert.Equal("", await apply);
        Assert.Equal(before.OrderBy(rule => rule.Name), firewall.Snapshot().OrderBy(rule => rule.Name));
        Assert.Null(settings.AutoBaselineProfile);
        Assert.Equal([manualRelay.Address], settings.AppliedProfile!.BlockedRelays);
    }

    [Fact]
    public async Task FailureToSaveAutomaticStateRestoresThePreviousFirewallRules()
    {
        string parentFile = Path.Combine(directory, "not-a-directory");
        File.WriteAllText(parentFile, "file");
        ManagementViewModel management = CreateManagement(Path.Combine(parentFile, "settings.json"));
        IReadOnlyList<DotaFirewall.Rule> before = firewall.Snapshot();

        string result = await management.ApplyLatencyFilterAsync(SdrRealm.Global, destination,
            new Dictionary<string, int?> { [automaticRelay.Address] = 120 }, management.RuleIntentVersion, () => true);

        Assert.NotEmpty(result);
        Assert.Equal(before.OrderBy(rule => rule.Name), firewall.Snapshot().OrderBy(rule => rule.Name));
        Assert.Null(settings.AutoBaselineProfile);
        Assert.Equal([manualRelay.Address], settings.AppliedProfile!.BlockedRelays);
    }

    [Fact]
    public async Task SelectingAnotherDestinationDuringMeasurementUsesTheLatestSelection()
    {
        ManagementViewModel management = CreateManagement();
        ControlledPing ping = new(automaticRelay.Address, 65, pauseFirst: true);
        using DiagnosticsViewModel diagnostics = new(catalog, management, settings, ping,
            new PingCache(Path.Combine(directory, "ping-cache.json")));
        TaskCompletionSource applied = new(TaskCreationOptions.RunContinuationsAsynchronously);
        management.AppliedChanged += () => applied.TrySetResult();

        diagnostics.ConfirmDestinationSelection();
        await ping.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        diagnostics.SelectedDestination = diagnostics.Destinations.Single(item => item.Codes.Contains("tyo"));
        diagnostics.ConfirmDestinationSelection();
        ping.Resume.TrySetResult();
        await applied.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        // Hong Kong is 30 ms from Singapore and 49 ms from Tokyo in the bundled configuration.
        // At 65 ms measured locally the same address passes the former and exceeds the latter.
        Assert.Contains(automaticRelay.Address, settings.AutoBlockedAddresses);
        Assert.Equal("日本", diagnostics.SelectedDestination.Name);
    }

    [Fact]
    public async Task CachedMeasurementsWaitForAFreshManualMeasurementBeforeBlocking()
    {
        settings.AutoMeasure = false;
        ManagementViewModel management = CreateManagement();
        PingCache cache = new(Path.Combine(directory, "ping-cache.json"));
        cache.Save(new Dictionary<SdrRealm, PingCache.Measurement>
        {
            [SdrRealm.Global] = new(DateTimeOffset.UtcNow, new Dictionary<string, int?> { [automaticRelay.Address] = 120 })
        });
        using DiagnosticsViewModel diagnostics = new(catalog, management, settings, new ControlledPing(automaticRelay.Address, 120), cache);

        diagnostics.ConfirmDestinationSelection();
        Assert.Empty(settings.AutoBlockedAddresses);
        await diagnostics.MeasureCommand.ExecuteAsync(null);
        Assert.Contains(automaticRelay.Address, settings.AutoBlockedAddresses);
    }

    [Fact]
    public async Task RecommendationsPreviewTheDestinationEstimateBeforeApplyingRules()
    {
        settings.AutoBlockHighLatency = false;
        ManagementViewModel management = CreateManagement();
        using DiagnosticsViewModel diagnostics = new(catalog, management, settings, new ControlledPing(automaticRelay.Address, 65),
            new PingCache(Path.Combine(directory, "ping-cache.json")));
        await diagnostics.MeasureCommand.ExecuteAsync(null);
        diagnostics.PreviewRecommendationCommand.Execute(null);

        Assert.True(diagnostics.CanApplyRecommendation);
        Assert.Contains("hkg 95 ms", diagnostics.Recommendation);
        Assert.Contains(manualRelay.Address, settings.AppliedProfile!.BlockedRelays);

        await diagnostics.ApplyRecommendationCommand.ExecuteAsync(null);
        Assert.DoesNotContain(firewall.Snapshot(), rule => rule.Addresses.Contains(automaticRelay.Address));
        Assert.Contains(firewall.Snapshot(), rule => rule.Addresses.Contains(manualRelay.Address));
    }

    [Fact]
    public void FilteredBatchChangesCanBeUndoneBeforeApplying()
    {
        ManagementViewModel management = CreateManagement();
        IReadOnlyList<DotaFirewall.Rule> before = firewall.Snapshot();
        management.SearchText = "hkg";
        management.BlockShownCommand.Execute(null);
        Assert.True(management.Groups.Single(group => group.Code == "hkg").IsBlocked);
        Assert.True(management.CanUndoBatch);

        management.UndoBatchCommand.Execute(null);
        Assert.False(management.Groups.Single(group => group.Code == "hkg").IsBlocked);
        Assert.False(management.CanUndoBatch);
        Assert.Equal(before.OrderBy(rule => rule.Name), firewall.Snapshot().OrderBy(rule => rule.Name));
    }

    sealed class ControlledPing(string address, int latency, bool pauseFirst = false) : PingService
    {
        int paused;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task<int?> PingQuicklyAsync(string candidate)
        {
            if (candidate == address && pauseFirst && Interlocked.Exchange(ref paused, 1) == 0)
            {
                Started.TrySetResult();
                await Resume.Task;
            }
            return candidate == address ? latency : null;
        }

        public override Task<int?> PingCarefullyAsync(string candidate) => Task.FromResult<int?>(candidate == address ? latency : null);
    }

    public void Dispose()
    {
        http.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); }
    }
}
