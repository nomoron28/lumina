using System.IO;
namespace Lumina.Tests;

[Collection("lang")]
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

[Collection("lang")]
public class LangApplyTests : IDisposable
{
    public LangApplyTests() => Lang.Use("en", new Dictionary<string, string>());
    public void Dispose() => Lang.Use("en", new Dictionary<string, string>());

    static void OnSta(Action a)
    {
        Exception? failure = null;
        var t = new Thread(() => { try { a(); } catch (Exception e) { failure = e; } });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
        if (failure != null) throw new Exception("STA check failed", failure);
    }

    [Fact]
    public void FixedTextIsTranslatedAndBoundOrUnknownTextIsNot() => OnSta(() =>
    {
        Lang.Use("fr", new Dictionary<string, string> { ["Play"] = "Lire", ["Home"] = "Accueil", ["Add to collection"] = "Ajouter à une collection", ["Search"] = "Chercher", ["Close"] = "Fermer" });
        var bound = new System.Windows.Controls.TextBlock();
        System.Windows.Data.BindingOperations.SetBinding(bound, System.Windows.Controls.TextBlock.TextProperty, new System.Windows.Data.Binding("X") { Source = new { X = "Play" } });
        var button = new System.Windows.Controls.Button { Content = "Play", ToolTip = "Close" };
        var menu = new System.Windows.Controls.ContextMenu();
        var item = new System.Windows.Controls.MenuItem { Header = "Add to collection" };
        item.Items.Add(new System.Windows.Controls.MenuItem { Header = "Terminator" });   // a collection's name: not in the file, so untouched
        menu.Items.Add(item);
        var search = new System.Windows.Controls.TextBox { Tag = "Search" };
        var root = new System.Windows.Controls.StackPanel();
        foreach (var e in new System.Windows.UIElement[] { new System.Windows.Controls.TextBlock { Text = "Home" }, bound, button, search }) root.Children.Add(e);

        Lang.Apply(root); Lang.Apply(menu);

        Assert.Equal("Accueil", ((System.Windows.Controls.TextBlock)root.Children[0]).Text);
        Assert.Equal("Play", bound.Text);                       // came from the binding
        Assert.Equal("Lire", button.Content);
        Assert.Equal("Fermer", button.ToolTip);
        Assert.Equal("Chercher", search.Tag);
        Assert.Equal("Ajouter à une collection", item.Header);
        Assert.Equal("Terminator", ((System.Windows.Controls.MenuItem)item.Items[0]).Header);
    });

    [Fact]
    public void InEnglishNothingIsTouched() => OnSta(() =>
    {
        var b = new System.Windows.Controls.Button { Content = "Play" };
        Lang.Apply(b);
        Assert.Equal("Play", b.Content);
    });
}

public class LangTemplateTests
{
    static string Repo
    {
        get { var d = AppContext.BaseDirectory; while (d != null && !File.Exists(Path.Combine(d, "Lumina.sln")) && !File.Exists(Path.Combine(d, "Lumina.slnx"))) d = Path.GetDirectoryName(d); return d ?? ""; }
    }

    [Fact]
    public void TheTemplateListsEveryTranslatedTextAndNeverShowsUpAsALanguage()
    {
        var path = Path.Combine(Repo, "src", "Lumina", "lang", "_template.json");
        Assert.True(File.Exists(path), "run python scripts/extract-strings.py");
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        var keys = doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet();
        Assert.All(doc.RootElement.EnumerateObject(), p => Assert.Equal("", p.Value.GetString()));
        Assert.False(Lang.IsTag("_template"));
        var missing = new List<string>();
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Repo, "src", "Lumina"), "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains("\\obj\\") && !f.Contains("/obj/")))
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), "Lang\\.[TF]\\(\\s*\"((?:[^\"\\\\\\n]|\\\\.)*)\""))
            {
                var s = System.Text.Json.JsonSerializer.Deserialize<string>("\"" + m.Groups[1].Value + "\"")!;
                if (System.Text.RegularExpressions.Regex.IsMatch(s, "[A-Za-z]{3}") && !keys.Contains(s)) missing.Add(s);
            }
        Assert.True(missing.Count == 0, "Not in _template.json (run python scripts/extract-strings.py): " + string.Join(" | ", missing.Take(5)));
    }
}
