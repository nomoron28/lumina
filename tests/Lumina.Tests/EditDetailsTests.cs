using System.IO;
using Lumina.Library;
using Lumina.Metadata;
using Xunit;

namespace Lumina.Tests;

/// <summary>"Edit details": the user's own title, year, summary, genres and pictures over TMDB's, kept across refreshes.</summary>
public class OverrideRulesTests
{
    static MetaOverride Shown => new("Dune", 2021, "Spice.", new[] { "Sci-Fi" }, null, null);

    [Fact]
    public void AFieldLeftAloneKeepsItsStateAndATypedOneIsSet()
    {
        var typed = Shown with { Title = "Dune: Part One", Genres = new[] { "Sci-Fi" } };
        var r = Overrides.Merge(null, Shown, typed);
        Assert.Equal("Dune: Part One", r.Title);
        Assert.Null(r.Year);        // untouched: still TMDB's
        Assert.Null(r.Overview);
        Assert.Null(r.Genres);
    }

    [Fact]
    public void AnEmptiedFieldGoesBackToTmdbAndOtherEditsStay()
    {
        var current = new MetaOverride("Dune: Part One", 2020, "Mine.", new[] { "Epic" }, "a.png", null);
        var shown = new MetaOverride("Dune: Part One", 2020, "Mine.", new[] { "Epic" }, "a.png", null);
        var typed = shown with { Overview = null, Poster = null };   // summary box emptied, "Use TMDB's" for the poster
        var r = Overrides.Merge(current, shown, typed);
        Assert.Equal("Dune: Part One", r.Title);
        Assert.Equal(2020, r.Year);
        Assert.Equal(new[] { "Epic" }, r.Genres);
        Assert.Null(r.Overview);
        Assert.Null(r.Poster);
    }

    [Fact]
    public void ChangingNothingChangesNothing()
    {
        var current = new MetaOverride(Year: 1999);
        var r = Overrides.Merge(current, Shown with { Year = 1999 }, Shown with { Year = 1999 });
        Assert.Equal(1999, r.Year);
        Assert.Null(r.Title);
        Assert.False(r.IsEmpty);
        Assert.True(Overrides.Merge(null, Shown, Shown).IsEmpty);
    }

    [Theory]
    [InlineData("Drama, Crime; Thriller|drama", "Drama,Crime,Thriller")]
    [InlineData("  ", "")]
    [InlineData(null, "")]
    [InlineData("Sci-Fi", "Sci-Fi")]
    public void GenresAreSplitTrimmedAndUnique(string? text, string expected) =>
        Assert.Equal(expected, string.Join(",", Overrides.ParseGenres(text) ?? Array.Empty<string>()));

    [Theory]
    [InlineData("1984", true, 1984)]
    [InlineData(" 2021 ", true, 2021)]
    [InlineData("", true, null)]
    [InlineData("84", false, null)]
    [InlineData("1700", false, null)]
    [InlineData("abc", false, null)]
    public void YearsMustBeRealYears(string text, bool ok, int? year)
    {
        Assert.Equal(ok, Overrides.TryParseYear(text, out var y));
        Assert.Equal(year, y);
    }

    [Fact]
    public void AnOverrideIsFoundByTmdbIdThenByFileOrShowName()
    {
        Assert.Equal(new[] { "movie:tmdb:5", @"movie:path:D:\Films\A.mkv" }, Overrides.LookupKeys("movie", 5, @"D:\Films\A.mkv", "A"));
        Assert.Equal(new[] { "show:tmdb:7", "show:title:my show" }, Overrides.LookupKeys("show", 7, @"D:\TV\x.mkv", "My Show"));
        Assert.Equal(new[] { "show:title:my show" }, Overrides.LookupKeys("show", 0, @"D:\TV\x.mkv", "My Show"));
    }
}

[Collection("db")]
public class EditDetailsTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "lumina-ovr-" + Guid.NewGuid().ToString("N"));
    readonly string _lib;

    public EditDetailsTests()
    {
        _lib = Path.Combine(_dir, "lib");
        Directory.CreateDirectory(_lib);
        Environment.SetEnvironmentVariable("LUMINA_DB", Path.Combine(_dir, "t.db"));
        Environment.SetEnvironmentVariable("LUMINA_ART", Path.Combine(_dir, "art"));
        Environment.SetEnvironmentVariable("LUMINA_USERART", Path.Combine(_dir, "user-art"));
        Db.Init();
        Db.AddRoot(_lib);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("LUMINA_USERART", null);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    static List<LibraryEntry> Entries() => LibraryEntry.Build(Db.List());
    static LibraryEntry Dune() => Entries().Single();
    static LibraryEntry Dune_() => Entries().Single();   // the only entry, whatever it is called

    void Scan() { File.WriteAllText(Path.Combine(_lib, "Dune (2021).mkv"), "x"); Scanner.ScanAll(); }
    static void Match(string title = "Dune", long id = 438631, string overview = "TMDB summary.", int year = 2021) =>
        Db.SetMatch("movie", "Dune", 2021, new Meta("movie", id, title, overview, null, null, 8, year));

    string Picture(string name, int bytes = 10) { var p = Path.Combine(_dir, name); File.WriteAllText(p, new string('p', bytes)); return p; }

    [Fact]
    public void MigrationTwelveCreatesTheTable() => Assert.Contains("CREATE TABLE meta_override", Db.Migrations[10]);

    [Fact]
    public void YourDetailsReplaceTmdbsAndSurviveARefreshFromTmdb()
    {
        Scan(); Match();
        Db.SetDetail("movie", 438631, Detail.Empty with { Genres = new[] { "Science Fiction" } });
        Assert.Equal(new[] { "Science Fiction" }, Dune().Genres);

        Db.SetOverride(Collections.Refs(Dune()), new MetaOverride("My Dune", 2020, "My summary.", new[] { "Epic", "Desert" }));
        var e = Dune();
        Assert.Equal(("My Dune", 2020, "My summary."), (e.Title, e.Year, e.Overview));
        Assert.Equal(new[] { "Epic", "Desert" }, e.Genres);
        Assert.True(e.TitleEdited);

        // "Refresh info" and a new answer from TMDB replace TMDB's side only
        Db.Rematch("movie", "Dune", 2021);
        Match("Dune (TMDB's new title)", overview: "TMDB changed its summary.", year: 2019);
        Db.SetDetail("movie", 438631, Detail.Empty with { Genres = new[] { "Adventure" } });
        e = Dune();
        Assert.Equal(("My Dune", 2020, "My summary."), (e.Title, e.Year, e.Overview));
        Assert.Equal(new[] { "Epic", "Desert" }, e.Genres);
    }

    [Fact]
    public void DetailsTypedBeforeTmdbKnowsTheFilmStillApplyAfterItIsMatched()
    {
        Scan();   // not matched yet
        Db.SetOverride(Collections.Refs(Dune()), new MetaOverride(Title: "Dune, my way"));
        Assert.Equal("Dune, my way", Dune().Title);

        Match();   // TMDB finds it later
        Assert.Equal("Dune, my way", Dune().Title);
        Assert.Equal(2021, Dune().Year);   // everything not typed over comes from TMDB
    }

    [Fact]
    public void ResetGivesBackWhatTmdbSays()
    {
        Scan(); Match();
        var names = Collections.Refs(Dune());
        Db.SetOverride(names, new MetaOverride("Mine", 1999, "Mine."));
        Assert.Equal("Mine", Dune().Title);

        Db.SetOverride(names, null);
        var e = Dune();
        Assert.Equal(("Dune", 2021, "TMDB summary."), (e.Title, e.Year, e.Overview));
        Assert.False(e.TitleEdited);
        Assert.Null(Db.GetOverride(names));

        Db.SetOverride(names, new MetaOverride());   // nothing left to keep is the same as reset
        Assert.Null(Db.GetOverride(names));
    }

    [Fact]
    public void AChosenPictureIsCopiedUsedAndDeletedWhenNothingNeedsIt()
    {
        Scan(); Match();
        var first = Db.SaveUserArt(Picture("poster1.png"));
        Assert.True(File.Exists(Db.UserArtPath(first)));
        var names = Collections.Refs(Dune());
        Db.SetOverride(names, new MetaOverride(Poster: first));
        Assert.Equal(Db.UserArtPath(first), Dune().Poster);
        Assert.Equal(Db.UserArtPath(first), Db.GetOverride(names)!.Poster is { } p ? Db.UserArtPath(p) : null);

        var second = Db.SaveUserArt(Picture("poster2.jpg"));
        Db.SetOverride(names, new MetaOverride(Poster: second));
        Assert.False(File.Exists(Db.UserArtPath(first)));   // replaced: the old copy goes
        Assert.True(File.Exists(Db.UserArtPath(second)));

        Db.SetOverride(names, null);
        Assert.Empty(Directory.GetFiles(Db.UserArtDir));   // reset: no picture is left behind
        Assert.Null(Dune().Poster);
    }

    [Fact]
    public void OnlyPicturesLuminaCanShowAreAccepted()
    {
        Assert.Equal("Choose a JPG, PNG or BMP picture.", Db.CheckUserArt(Picture("notes.txt")));
        Assert.Equal("Choose a JPG, PNG or BMP picture.", Db.CheckUserArt(Picture("movie.mkv")));
        Assert.Equal("That file is not there any more.", Db.CheckUserArt(Path.Combine(_dir, "gone.png")));
        Assert.Null(Db.CheckUserArt(Picture("ok.PNG")));
        Assert.Throws<ArgumentException>(() => Db.SaveUserArt(Picture("bad.gif")));
        Assert.Throws<ArgumentException>(() => Db.SaveUserArt(Path.Combine(_dir, "gone.png")));
    }

    [Fact]
    public void ShowsAreEditedAsAWhole()
    {
        File.WriteAllText(Path.Combine(_lib, "Andor S01E01.mkv"), "x");
        File.WriteAllText(Path.Combine(_lib, "Andor S01E02.mkv"), "x");
        Scanner.ScanAll();
        var show = Entries().Single();
        Db.SetOverride(Collections.Refs(show), new MetaOverride("Andor (2022)", Overview: "Rebels."));
        show = Entries().Single();
        Assert.Equal(("Andor (2022)", "Rebels.", 2), (show.Title, show.Overview, show.Items.Count));
    }

    [Fact]
    public void TheEditedDetailsReachEveryVersionOfAFilm()
    {
        File.WriteAllText(Path.Combine(_lib, "Dune (2021) 1080p.mkv"), "x");
        File.WriteAllText(Path.Combine(_lib, "Dune (2021) 2160p.mkv"), new string('x', 50));
        Scanner.ScanAll();
        Match();
        Db.SetOverride(Collections.Refs(Dune()), new MetaOverride(Title: "Dune!"));
        var film = Dune();
        Assert.True(film.HasVersions);
        Assert.All(film.Items, i => Assert.Equal("Dune!", i.Title));
    }

    [Fact]
    public void FixingAWrongMatchDoesNotLeaveYourDetailsOnTheOldTmdbId()
    {
        File.WriteAllText(Path.Combine(_lib, "home.mkv"), "x");
        Scanner.ScanAll();
        Db.SetMatch("movie", "home", null, new Meta("movie", 348, "Alien", "x", null, null, 8, 1979));   // wrongly matched
        var wedding = Db.SaveUserArt(Picture("wedding.png"));
        Db.SetOverride(Collections.Refs(Dune_()), new MetaOverride("Our wedding", Poster: wedding));
        Assert.Equal("Our wedding", Entries().Single().Title);

        Db.Rematch("movie", "home", null);   // Fix match: the file is no longer Alien
        Assert.Equal("Our wedding", Entries().Single().Title);   // its own details follow the file name

        // the real Alien arrives and TMDB matches it to 348: it must not inherit the wedding's title and poster
        File.WriteAllText(Path.Combine(_lib, "Alien (1979).mkv"), "x");
        Scanner.ScanAll();
        Db.SetMatch("movie", "Alien", 1979, new Meta("movie", 348, "Alien", "x", null, null, 8, 1979));
        var alien = Entries().Single(e => e.TmdbId == 348);
        Assert.Equal("Alien", alien.Title);
        Assert.Null(alien.Poster);
        Assert.Null(Db.GetOverride(new[] { "movie:tmdb:348" }));
    }

    [Fact]
    public void PointingAFileAtAnotherTitleInEditMetadataDropsTheOldIdsDetailsToo()
    {
        Scan(); Match();
        Db.SetOverride(Collections.Refs(Dune()), new MetaOverride(Title: "Mine"));
        Assert.NotNull(Db.GetOverride(new[] { "movie:tmdb:438631" }));

        Db.AssignMatch(Entries().Single().Items.Select(i => i.Id), new Meta("movie", 1, "Something else", "", null, null, 5, 2000));
        Assert.Null(Db.GetOverride(new[] { "movie:tmdb:438631" }));
        Assert.NotNull(Db.GetOverride(Collections.Refs(Dune()).Where(r => r.Contains(":path:"))));   // the file's own row stays
    }

    [Fact]
    public void AnotherFileStillMatchedToTheIdKeepsTheDetails()
    {
        File.WriteAllText(Path.Combine(_lib, "Dune (2021) 1080p.mkv"), "x");
        File.WriteAllText(Path.Combine(_lib, "Dune (2021) 2160p.mkv"), new string('x', 50));
        Scanner.ScanAll();
        Match();
        Db.SetOverride(Collections.Refs(Dune()), new MetaOverride(Title: "Dune!"));
        var one = Entries().Single().Items[1];

        Db.AssignMatch(new[] { one.Id }, null);   // one version is told it matches nothing
        Assert.NotNull(Db.GetOverride(new[] { "movie:tmdb:438631" }));   // the other still is Dune
    }

    [Fact]
    public void RenamingAnUnmatchedShowKeepsItsKeyAndItsEpisodesTogether()
    {
        File.WriteAllText(Path.Combine(_lib, "Andor S01E01.mkv"), "x");
        File.WriteAllText(Path.Combine(_lib, "Andor S01E02.mkv"), "x");
        File.WriteAllText(Path.Combine(_lib, "Other S01E01.mkv"), "x");
        Scanner.ScanAll();
        var key = Entries().Single(e => e.Title == "Andor").Key;

        Db.SetOverride(Collections.Refs(Entries().Single(e => e.Title == "Andor")), new MetaOverride(Title: "Other"));   // typed the name of the other show
        var all = Entries();
        Assert.Equal(2, all.Count);   // not merged into one card
        Assert.Equal(2, all.Single(e => e.Key == key).Items.Count);
    }
}
