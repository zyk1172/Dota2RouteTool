using System.Net;
using System.Text.Json;
using SteamRouteTool.Models;
using SteamRouteTool.Services;

namespace SteamRouteTool.Tests;

public class AdditionalSettingsTests
{
    [Fact]
    public void OlderSettingsKeepTrayBehaviorAndReceiveTheNewDefaults()
    {
        DotaSettings settings = JsonSerializer.Deserialize<DotaSettings>("""
            {"Theme":"Dark","ManagementRealm":1,"Presets":{}}
            """)!;

        Assert.Equal("Dark", settings.Theme);
        Assert.Equal(SdrRealm.China, settings.ManagementRealm);
        Assert.True(settings.CloseToTray);
        Assert.True(settings.MinimizeToTray);
        Assert.True(settings.AutoMeasure);
        Assert.True(settings.AutoBlockHighLatency);
        Assert.Equal(100, settings.LatencyThresholdMs);
        Assert.False(settings.BlockNewRoutes);
        Assert.False(settings.UnblockOnExit);
        Assert.Empty(settings.KnownRoutes);
    }

    [Fact]
    public void FirewallStatusOnlyExaminesActiveProfiles()
    {
        List<int> checkedProfiles = [];
        int disabled = DotaFirewall.GetDisabledActiveProfiles(1 | 4, profile =>
        {
            checkedProfiles.Add(profile);
            return profile != 4;
        });

        Assert.Equal([1, 4], checkedProfiles);
        Assert.Equal(4, disabled);
    }

    [Fact]
    public void StartupTaskEscapesPathsAndUsesAnIndependentTaskName()
    {
        string xml = StartupTask.BuildTaskXml(@"C:\Games & Apps\Dota2RouteTool.exe", "--minimized", @"DESKTOP\Player");
        Assert.Contains("C:\\Games &amp; Apps\\Dota2RouteTool.exe", xml);
        Assert.Contains("<Arguments>--minimized</Arguments>", xml);
        Assert.Contains("<RunLevel>HighestAvailable</RunLevel>", xml);
        Assert.Equal("Dota2RouteTool", StartupTask.TaskName);
    }

    [Fact]
    public void PingCacheRoundTripsMeasurementsAndIgnoresMalformedFiles()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"dota-pings-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "pings.json");
        try
        {
            PingCache cache = new(path);
            DateTimeOffset time = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            cache.Save(new Dictionary<SdrRealm, PingCache.Measurement>
            {
                [SdrRealm.Global] = new(time, new Dictionary<string, int?> { ["192.0.2.1"] = 42, ["192.0.2.2"] = null })
            });
            var loaded = cache.Load()[SdrRealm.Global];
            Assert.Equal(time, loaded.Time);
            Assert.Equal(42, loaded.Samples["192.0.2.1"]);
            Assert.Null(loaded.Samples["192.0.2.2"]);
            File.WriteAllText(path, "not json");
            Assert.Empty(cache.Load());
        }
        finally { if (Directory.Exists(directory)) { Directory.Delete(directory, recursive: true); } }
    }

    [Fact]
    public async Task UpdateCheckUsesThisProjectsReleaseAndHandlesNoRelease()
    {
        Uri? requested = null;
        using HttpClient http = new(new Handler(request =>
        {
            requested = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));
        Assert.Null(await new UpdateChecker(http).LatestAsync(TestContext.Current.CancellationToken));
        Assert.Equal("/repos/zyk1172/Dota2RouteTool/releases/latest", requested!.AbsolutePath);
    }

    [Fact]
    public async Task UpdateCheckParsesPublishedVersion()
    {
        using HttpClient http = new(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{\"tag_name\":\"v1.2.3\"}")
        }));
        Assert.Equal(new Version(1, 2, 3), await new UpdateChecker(http).LatestAsync(TestContext.Current.CancellationToken));
    }

    sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(reply(request));
    }
}
