using SteamRouteTool.Models;
using SteamRouteTool.Services;

namespace SteamRouteTool.Tests;

public class LatencyFilterTests
{
    static readonly Relay Fast = new("192.0.2.1", 27015, 27060);
    static readonly Relay Slow = new("192.0.2.2", 27015, 27060);
    static readonly Relay Unknown = new("192.0.2.3", 27015, 27060);
    static readonly Destination Target = new("Singapore", ["sgp"]);

    static SdrTopology Topology() => new(1,
        new Dictionary<string, Pop>
        {
            ["hkg"] = new("hkg", "Hong Kong", [Fast, Slow, Unknown]),
            ["sgp"] = new("sgp", "Singapore", [])
        }, new Dictionary<string, string>(), new Dictionary<(string, string), int> { [("hkg", "sgp")] = 30 });

    [Fact]
    public void BlocksOnlyAddressesAboveTheThresholdAndKeepsUnknownState()
    {
        Dictionary<string, int?> samples = new() { [Fast.Address] = 70, [Slow.Address] = 71, [Unknown.Address] = null };
        var result = LatencyFilter.Evaluate(Topology(), Target, samples,
            new HashSet<string> { Fast.Address, Unknown.Address }, 100);

        Assert.DoesNotContain(Fast.Address, result.BlockedAddresses);
        Assert.Contains(Slow.Address, result.BlockedAddresses);
        Assert.Contains(Unknown.Address, result.BlockedAddresses);
        Assert.Equal(2, result.MeasuredAddresses);
        Assert.Equal(1, result.ExceededAddresses);
        Assert.Equal(1, result.UnknownAddresses);
    }

    [Fact]
    public void AutomaticDecisionsPreserveManualRouteAndAddressBlocks()
    {
        GamePreset manual = new() { Name = "Manual", KnownRoutes = ["hkg"], BlockedRoutes = ["hkg"], BlockedRelays = [Fast.Address] };
        GamePreset combined = LatencyFilter.CombineWithManualBlocks(manual, [Fast.Address, Slow.Address]);

        Assert.Equal("Manual", combined.Name);
        Assert.Equal(["hkg"], combined.KnownRoutes);
        Assert.Equal(["hkg"], combined.BlockedRoutes);
        Assert.Equal([Fast.Address, Slow.Address], combined.BlockedRelays);
        Assert.Equal([Fast.Address], manual.BlockedRelays);
    }

    [Fact]
    public void MissingInterRelayDataPreservesPreviousAutomaticDecision()
    {
        SdrTopology topology = Topology() with { TypicalPings = new Dictionary<(string, string), int>() };
        var result = LatencyFilter.Evaluate(topology, Target,
            new Dictionary<string, int?> { [Fast.Address] = 120, [Slow.Address] = 120 },
            new HashSet<string> { Fast.Address }, 100);

        Assert.Contains(Fast.Address, result.BlockedAddresses);
        Assert.DoesNotContain(Slow.Address, result.BlockedAddresses);
        Assert.Equal(0, result.MeasuredAddresses);
    }

    [Fact]
    public void KeepsAnAddressWhenAnyDestinationHasAnEstimateWithinTheLimit()
    {
        SdrTopology topology = Topology();
        var pops = topology.Pops.ToDictionary(item => item.Key, item => item.Value);
        pops["tyo"] = new Pop("tyo", "Tokyo", []);
        topology = topology with { Pops = pops };
        Destination twoTargets = new("Asia", ["sgp", "tyo"]);
        var result = LatencyFilter.Evaluate(topology, twoTargets,
            new Dictionary<string, int?> { [Fast.Address] = 70, [Slow.Address] = 71 },
            new HashSet<string> { Fast.Address }, 100);

        Assert.DoesNotContain(Fast.Address, result.BlockedAddresses);
        Assert.DoesNotContain(Slow.Address, result.BlockedAddresses);
        Assert.Equal(1, result.MeasuredAddresses);
    }

    [Fact]
    public void SwitchingDestinationsReevaluatesEarlierAutomaticBlocks()
    {
        SdrTopology topology = Topology();
        var pops = topology.Pops.ToDictionary(item => item.Key, item => item.Value);
        pops["tyo"] = new Pop("tyo", "Tokyo", []);
        topology = topology with
        {
            Pops = pops,
            TypicalPings = new Dictionary<(string, string), int> { [("hkg", "sgp")] = 30, [("hkg", "tyo")] = 10 }
        };
        Dictionary<string, int?> samples = new() { [Fast.Address] = 40, [Slow.Address] = 80 };
        var first = LatencyFilter.Evaluate(topology, Target, samples, new HashSet<string>(), 100);
        Assert.Contains(Slow.Address, first.BlockedAddresses);

        var second = LatencyFilter.Evaluate(topology, new Destination("Tokyo", ["tyo"]), samples, first.BlockedAddresses, 100);
        Assert.DoesNotContain(Slow.Address, second.BlockedAddresses);
    }

    [Fact]
    public void SharedAddressesRemainAllowedWhenAnyKnownPathIsWithinTheLimit()
    {
        Dictionary<string, Pop> pops = new()
        {
            ["hkg"] = new("hkg", "Hong Kong", [Fast]),
            ["tyo"] = new("tyo", "Tokyo", [Fast]),
            ["sgp"] = new("sgp", "Singapore", [])
        };
        SdrTopology topology = new(1, pops, new Dictionary<string, string>(), new Dictionary<(string, string), int>
        {
            [("hkg", "sgp")] = 80,
            [("sgp", "tyo")] = 20
        });
        var result = LatencyFilter.Evaluate(topology, Target, new Dictionary<string, int?> { [Fast.Address] = 30 },
            new HashSet<string> { Fast.Address }, 100);
        Assert.DoesNotContain(Fast.Address, result.BlockedAddresses);
    }
}
