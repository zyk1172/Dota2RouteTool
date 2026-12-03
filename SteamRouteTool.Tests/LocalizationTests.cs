using System.Text.RegularExpressions;
using SteamRouteTool.Localization;

namespace SteamRouteTool.Tests;

public class LocalizationTests
{
    [Fact]
    public void EnglishIncludesEveryInterfaceTextAndKeepsPlaceholders()
    {
        IReadOnlyDictionary<string, string> chinese = Loc.Load("zh-Hans");
        IReadOnlyDictionary<string, string> english = Loc.Load("en");
        Assert.NotEmpty(chinese);
        foreach ((string key, string text) in chinese)
        {
            Assert.True(english.TryGetValue(key, out string? translated), $"Missing English translation for {key}");
            string[] expected = Regex.Matches(text, @"\{\d+\}").Select(match => match.Value).Distinct().Order().ToArray();
            string[] actual = Regex.Matches(translated!, @"\{\d+\}").Select(match => match.Value).Distinct().Order().ToArray();
            Assert.Equal(expected, actual);
        }
    }
}
