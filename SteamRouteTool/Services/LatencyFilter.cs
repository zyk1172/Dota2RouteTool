using SteamRouteTool.Models;

namespace SteamRouteTool.Services;

/// <summary>Updates automatic blocks using measured entry latency and Valve's inter-relay estimates.</summary>
public static class LatencyFilter
{
    public sealed record Result(HashSet<string> BlockedAddresses, int MeasuredAddresses, int ExceededAddresses, int UnknownAddresses);

    public static GamePreset CombineWithManualBlocks(GamePreset baseline, IEnumerable<string> automaticAddresses) => new()
    {
        Name = baseline.Name,
        KnownRoutes = baseline.KnownRoutes.ToList(),
        BlockedRoutes = baseline.BlockedRoutes.ToList(),
        BlockedRelays = baseline.BlockedRelays.Concat(automaticAddresses).Distinct(StringComparer.Ordinal).ToList()
    };

    public static Result Evaluate(SdrTopology topology, Destination destination,
        IReadOnlyDictionary<string, int?> samples, IReadOnlySet<string> previouslyBlocked, int thresholdMs)
    {
        string[] targets = destination.Codes.Select(topology.Resolve).Distinct().ToArray();
        var addresses = topology.Pops.Values
            .SelectMany(pop => pop.Relays.Select(relay => (pop.Code, relay.Address)))
            .GroupBy(item => item.Address);
        HashSet<string> blocked = [];
        int measured = 0;
        int exceeded = 0;
        int unknown = 0;

        foreach (var address in addresses)
        {
            if (previouslyBlocked.Contains(address.Key)) { blocked.Add(address.Key); }
            if (targets.Length == 0 || !samples.TryGetValue(address.Key, out int? entryMs) || entryMs is null)
            {
                unknown++;
                continue;
            }

            int?[] segments = address.SelectMany(entry => targets.Select(target => topology.TypicalPing(entry.Code, target))).ToArray();
            if (segments.Any(segment => segment.HasValue && (long)entryMs.Value + segment.Value <= thresholdMs))
            {
                blocked.Remove(address.Key);
                measured++;
            }
            else if (segments.All(segment => segment.HasValue))
            {
                blocked.Add(address.Key);
                measured++;
                exceeded++;
            }
            else { unknown++; }
        }

        return new Result(blocked, measured, exceeded, unknown);
    }
}
