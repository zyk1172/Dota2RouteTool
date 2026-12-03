using System.Text.Json;
using SteamRouteTool.Models;

namespace SteamRouteTool.Services;

/// <summary>Stores the previous measurement for display until a fresh measurement is available.</summary>
public sealed class PingCache
{
    public sealed record Measurement(DateTimeOffset Time, Dictionary<string, int?> Samples);
    readonly string path;

    public PingCache(string path) => this.path = path;

    public Dictionary<SdrRealm, Measurement> Load()
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<SdrRealm, Measurement>>(File.ReadAllText(path)) ?? []
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    public void Save(IReadOnlyDictionary<SdrRealm, Measurement> measurements)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(measurements));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
