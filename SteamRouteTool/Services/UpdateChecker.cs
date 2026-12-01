using System.Net;
using System.Text.Json;

namespace SteamRouteTool.Services;

public sealed class UpdateChecker(HttpClient client)
{
    public const string ReleasesUrl = "https://github.com/zyk1172/Dota2RouteTool/releases";
    const string LatestUrl = "https://api.github.com/repos/zyk1172/Dota2RouteTool/releases/latest";

    public async Task<Version?> LatestAsync(CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.GetAsync(LatestUrl, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) { return null; }
        response.EnsureSuccessStatusCode();
        await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
        using JsonDocument document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
        string? tag = document.RootElement.TryGetProperty("tag_name", out JsonElement value) ? value.GetString() : null;
        if (tag is null || !Version.TryParse(tag.TrimStart('v', 'V'), out Version? version))
            throw new InvalidDataException("发布版本号无效");
        return version;
    }
}
