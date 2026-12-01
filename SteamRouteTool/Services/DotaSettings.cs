using System.Text.Json;
using SteamRouteTool.Models;

namespace SteamRouteTool.Services;

public sealed class DotaSettings
{
    public string Theme { get; set; } = "System";
    public string Language { get; set; } = "zh-Hans";
    public bool AutoMeasure { get; set; } = true;
    public bool AutoBlockHighLatency { get; set; } = true;
    public int LatencyThresholdMs { get; set; } = 100;
    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool TrayHintShown { get; set; }
    public bool UnblockOnExit { get; set; }
    public bool BlockNewRoutes { get; set; }
    public bool CheckForUpdates { get; set; }
    public Dictionary<SdrRealm, List<string>> KnownRoutes { get; set; } = [];
    public Dictionary<SdrRealm, List<string>> PendingNewRoutes { get; set; } = [];
    public Dictionary<SdrRealm, List<string>> HandledNewRoutes { get; set; } = [];
    public SdrRealm? AutoBaselineRealm { get; set; }
    public GamePreset? AutoBaselineProfile { get; set; }
    public List<string> AutoBlockedAddresses { get; set; } = [];
    public string? GamePath { get; set; }
    public SdrRealm ManagementRealm { get; set; }
    public string ManagementRegionFilter { get; set; } = "All";
    public string ManagementStatusFilter { get; set; } = "All";
    public string ManagementSort { get; set; } = "Name";
    public SdrRealm? AppliedRealm { get; set; }
    public GamePreset? AppliedProfile { get; set; }
    public SdrRealm? StartupRealm { get; set; }
    public Dictionary<SdrRealm, string> StartupPresets { get; set; } = [];
    public Dictionary<SdrRealm, List<GamePreset>> Presets { get; set; } = [];
    public Dictionary<SdrRealm, GamePreset> Drafts { get; set; } = [];
}

public sealed class DotaSettingsStore
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dota2RouteTool");
    readonly string settingsPath;
    public DotaSettingsStore() : this(Path.Combine(DirectoryPath, "settings.json")) { }
    internal DotaSettingsStore(string settingsPath) => this.settingsPath = settingsPath;
    public static string LegacyPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SteamRouteTool", "settings.json");

    public DotaSettings Load()
    {
        try
        {
            return File.Exists(settingsPath) ? JsonSerializer.Deserialize<DotaSettings>(File.ReadAllText(settingsPath)) ?? new() : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(DotaSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        string temp = settingsPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, Options));
        File.Move(temp, settingsPath, overwrite: true);
    }

    public static IReadOnlyList<GamePreset> LoadLegacyPresets()
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(LegacyPath));
        return doc.RootElement.TryGetProperty("Presets", out JsonElement games) && games.TryGetProperty("570", out JsonElement value)
            ? value.Deserialize<List<GamePreset>>() ?? [] : [];
    }
}

public sealed class GamePreset
{
    public string Name { get; set; } = "";
    public List<string> BlockedRoutes { get; set; } = [];
    public List<string> BlockedRelays { get; set; } = [];
    public List<string> KnownRoutes { get; set; } = [];
}
