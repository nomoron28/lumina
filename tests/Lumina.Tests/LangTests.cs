namespace Lumina.Tests;

public class LangTests : IDisposable
{
    public LangTests() => Lang.Use("en", new Dictionary<string, string>());
    public void Dispose() => Lang.Use("en", new Dictionary<string, string>());

    [Fact]
    public void ParseReadsOnlyStringPairsAndNeverThrows()
    {
        var w = Lang.Parse("""{"_name":"Français","Play":"Lire","n":3,"x":null,"Empty":"", /* c */ "Add":"Ajouter",}""");
        Assert.Equal(new[] { "Add", "Play", "_name" }.OrderBy(k => k, StringComparer.Ordinal).ToArray(), w.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.Empty(Lang.Parse("{broken"));
        Assert.Empty(Lang.Parse("[1,2]"));
        Assert.Empty(Lang.Parse(null));
    }

    [Fact]
    public void TextIsTranslatedWhereAvailableAndEnglishWhereNot()
    {
        Lang.Use("fr", new Dictionary<string, string> { ["Play"] = "Lire" });
        Assert.Equal("Lire", Lang.T("Play"));
        Assert.Equal("Pause", Lang.T("Pause"));
        Assert.Equal("", Lang.T(""));
    }

    [Fact]
    public void AFormatWithABrokenPlaceholderFallsBackToEnglish()
    {
        Lang.Use("fr", new Dictionary<string, string> { ["Added {0} to {1}."] = "Ajouté {0} à {5}.", ["Hello {0}"] = "Bonjour {0}" });
        Assert.Equal("Added A to B.", Lang.F("Added {0} to {1}.", "A", "B"));
        Assert.Equal("Bonjour Zoé", Lang.F("Hello {0}", "Zoé"));
    }

    [Theory]
    [InlineData("auto", "pt-BR", "pt-BR")]
    [InlineData("auto", "pt-PT", "pt")]
    [InlineData("auto", "de-DE", "en")]
    [InlineData("fr", "de-DE", "fr")]
    [InlineData("FR", "en-US", "fr")]
    [InlineData("xx", "fr-FR", "en")]
    [InlineData("", "fr-FR", "fr")]
    [InlineData(null, "ja-JP", "en")]
    public void TheLanguageIsPickedFromTheChoiceThenWindows(string? chosen, string windows, string expected) =>
        Assert.Equal(expected, Lang.Pick(chosen, new[] { "en", "fr", "pt-BR", "pt" }, windows));

    [Theory]
    [InlineData("fr", true)]
    [InlineData("pt-BR", true)]
    [InlineData("../x", false)]
    [InlineData("a", false)]
    [InlineData("fr.json", false)]
    [InlineData("", false)]
    public void OnlyASafeTagBecomesAFileName(string tag, bool ok) => Assert.Equal(ok, Lang.IsTag(tag));

    [Fact]
    public void ARightToLeftFileIsFlagged()
    {
        Lang.Use("ar", new Dictionary<string, string> { ["_dir"] = "rtl" });
        Assert.True(Lang.IsRightToLeft);
        Lang.Use("fr", new Dictionary<string, string>());
        Assert.False(Lang.IsRightToLeft);
    }

    [Fact]
    public void ADropdownItemShowsItsTranslatedLabel()
    {
        Lang.Use("fr", new Dictionary<string, string> { ["Small"] = "Petit" });
        Assert.Equal("Petit", new Lumina.Settings.Choice("small", "Small").ToString());
    }
}
