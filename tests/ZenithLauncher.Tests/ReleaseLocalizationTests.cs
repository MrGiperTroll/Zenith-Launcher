using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;
using ZenithLauncher.Services.Localization.Locales;

namespace ZenithLauncher.Tests;

public class ReleaseLocalizationTests
{
    private static string SourceDirectory([CallerFilePath] string file = "") =>
        Path.Combine(Path.GetDirectoryName(file)!, "..", "..", "Services", "Localization", "Locales");

    private static string[] Arguments(string value) =>
        Regex.Matches(value, @"(?<!\{)\{\d+(?:,[^{}:]+)?(?::[^{}]*)?\}").Select(m => m.Value).Order().ToArray();

    [Fact]
    public void AllLocalesHaveUniqueKeysAndMatchingFormatArguments()
    {
        var dictionaries = new Dictionary<string, Dictionary<string, string>>
        {
            ["En"] = LocaleEn.Strings, ["Ru"] = LocaleRu.Strings, ["Uk"] = LocaleUk.Strings,
            ["De"] = LocaleDe.Strings, ["Fr"] = LocaleFr.Strings, ["Tr"] = LocaleTr.Strings,
            ["Es"] = LocaleEs.Strings, ["PtBr"] = LocalePtBr.Strings, ["Pl"] = LocalePl.Strings,
            ["Tlh"] = LocaleTlh.Strings
        };
        foreach (var (language, values) in dictionaries)
        {
            var source = File.ReadAllText(Path.Combine(SourceDirectory(), $"Locale{language}.cs"));
            var keys = Regex.Matches(source, "(?m)^\\s*\\[\"([^\"]+)\"\\]\\s*=").Select(m => m.Groups[1].Value).ToArray();
            Assert.Distinct(keys);
            Assert.Equal(LocaleEn.Strings.Keys.Order(), keys.Order());
            foreach (var (key, value) in values)
                Assert.True(Arguments(LocaleEn.Strings[key]).SequenceEqual(Arguments(value)), $"{language}: {key}");
        }
    }
}
