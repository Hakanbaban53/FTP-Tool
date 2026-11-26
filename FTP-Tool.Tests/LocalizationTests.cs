using System.Text.RegularExpressions;
using FTP_Tool.Localization;

namespace FTP_Tool.Tests;

public class LocalizationTests
{
    [Theory]
    [InlineData("tr", "tr")]
    [InlineData("en", "en")]
    [InlineData("TR", "tr")]
    [InlineData("EN", "en")]
    public void Saved_choice_wins(string saved, string expected) =>
        Assert.Equal(expected, Loc.Resolve(saved));

    [Fact]
    public void Missing_choice_resolves_to_a_supported_language() =>
        Assert.Contains(Loc.Resolve(null), new[] { Loc.Turkish, Loc.English });

    [Fact]
    public void Unknown_choice_is_treated_as_missing() =>
        Assert.Contains(Loc.Resolve("de"), new[] { Loc.Turkish, Loc.English });

    [Fact]
    public void Every_key_is_unique_and_has_both_languages()
    {
        var keys = Strings.Table.Select(e => e.Key).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());

        foreach (var (key, en, tr) in Strings.Table)
        {
            Assert.False(string.IsNullOrWhiteSpace(en), $"English empty: {key}");
            Assert.False(string.IsNullOrWhiteSpace(tr), $"Turkish empty: {key}");
        }
    }

    [Fact]
    public void Placeholders_match_between_languages()
    {
        // Covers {0} style format slots and named tokens such as {threshold}.
        foreach (var (key, en, tr) in Strings.Table)
        {
            Assert.True(
                Placeholders(en).SequenceEqual(Placeholders(tr)),
                $"Placeholder mismatch for {key}: en=[{string.Join(",", Placeholders(en))}] tr=[{string.Join(",", Placeholders(tr))}]");
        }
    }

    [Fact]
    public void Apply_switches_the_active_language()
    {
        Loc.Apply(Loc.English);
        Assert.Equal("Monitor", Loc.T("nav.monitor"));

        Loc.Apply(Loc.Turkish);
        Assert.Equal("İzleme", Loc.T("nav.monitor"));
    }

    [Fact]
    public void Format_fills_placeholders_in_the_active_language()
    {
        Loc.Apply(Loc.English);
        Assert.Equal("Downloaded: a.txt -> C:\\in", Loc.F("c.downloaded", "a.txt", "C:\\in"));

        Loc.Apply(Loc.Turkish);
        Assert.Equal("İndirildi: a.txt -> C:\\in", Loc.F("c.downloaded", "a.txt", "C:\\in"));
    }

    [Fact]
    public void Unknown_key_is_returned_unchanged() =>
        Assert.Equal("no.such.key", Loc.T("no.such.key"));

    [Fact]
    public void ReadSavedLanguage_reads_the_value_and_tolerates_bad_files()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ftptool-lang-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "settings.json");

            File.WriteAllText(file, "{\"Language\":\"en\",\"Host\":\"x\"}");
            Assert.Equal("en", Loc.ReadSavedLanguage(file));

            Assert.Null(Loc.ReadSavedLanguage(Path.Combine(dir, "missing.json")));

            File.WriteAllText(file, "{ broken");
            Assert.Null(Loc.ReadSavedLanguage(file));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static string[] Placeholders(string text) =>
        Regex.Matches(text, @"\{[^{}]+\}").Select(m => m.Value).Distinct().OrderBy(v => v, StringComparer.Ordinal).ToArray();
}
