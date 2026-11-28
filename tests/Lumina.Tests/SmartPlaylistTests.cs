using System.IO;
using Lumina.Library;
using Lumina.Metadata;
using Xunit;

namespace Lumina.Tests;

/// <summary>Smart playlists: rules that fill a playlist from the library each time it is opened.</summary>
public class SmartPlaylistRuleTests
{
    static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
    static long Ago(int days) => Now.AddDays(-days).ToUnixTimeSeconds();

    static MediaItem Item(long id, string kind, string title, int? year, double? rating, string[] genres, long added, bool watched = false, double pos = 0, long size = 100, int? season = null, int? ep = null, long? tmdb = null) => new()
    {
        Id = id, Kind = kind, Title = title, FileTitle = title, Year = year, MetaYear = year, Rating = rating, Genres = genres, AddedAt = added,
        Watched = watched, Position = pos, Size = size, Path = @$"D:\Media\{title}.mkv", Season = season, Episode = ep, TmdbId = tmdb ?? id,
    };

    static List<LibraryEntry> Library() => LibraryEntry.Build(new[]
    {
        Item(1, "movie", "Alien", 1979, 8.4, new[] { "Horror", "Sci-Fi" }, Ago(400), watched: true),
        Item(2, "movie", "Aliens", 1986, 8.0, new[] { "Action", "Sci-Fi" }, Ago(20)),
        Item(3, "movie", "Heat", 1995, 7.9, new[] { "Crime" }, Ago(3), pos: 600, size: 900),
        Item(4, "movie", "Cats", 2019, 2.8, new[] { "Comedy" }, Ago(1)),
        Item(5, "show", "Andor", 2022, 8.3, new[] { "Sci-Fi" }, Ago(5), season: 1, ep: 1),
        Item(6, "movie", "No Year", null, null, Array.Empty<string>(), Ago(2)),
    });

    static List<string> Titles(SmartRules r, params Collection[] cols) => SmartPlaylists.Match(Library(), r, cols, Now).Select(e => e.Title).ToList();

    [Fact]
    public void NoRulesMeansEveryTitleAToZ() => Assert.Equal(new[] { "Alien", "Aliens", "Andor", "Cats", "Heat", "No Year" }, Titles(new SmartRules()));

    [Fact]
    public void KindGenreAndWatchedStateFilter()
    {
        Assert.Equal(new[] { "Andor" }, Titles(new SmartRules { Kind = "show" }));
        Assert.Equal(new[] { "Alien", "Aliens" }, Titles(new SmartRules { Kind = "movie", Genre = " sci-fi " }));
        Assert.Equal(new[] { "Aliens", "Andor", "Cats", "Heat", "No Year" }, Titles(new SmartRules { Watched = "unwatched" }));
        Assert.Equal(new[] { "Alien" }, Titles(new SmartRules { Watched = "watched" }));
        Assert.Equal(new[] { "Heat" }, Titles(new SmartRules { Watched = "inprogress" }));
    }

    [Fact]
    public void StartedMeansWhatContinueWatchingMeans()
    {
        var lib = LibraryEntry.Build(new[]
        {
            Item(20, "show", "Between", 2020, 8, Array.Empty<string>(), Ago(1), watched: true, season: 1, ep: 1, tmdb: 600),   // episode 1 watched, episode 2 not started
            Item(21, "show", "Between", 2020, 8, Array.Empty<string>(), Ago(1), season: 1, ep: 2, tmdb: 600),
            Item(22, "show", "Fresh", 2020, 8, Array.Empty<string>(), Ago(1), season: 1, ep: 1, tmdb: 601),
            Item(23, "movie", "Half", 2020, 8, Array.Empty<string>(), Ago(1), pos: 600),
            Item(24, "movie", "Untouched", 2020, 8, Array.Empty<string>(), Ago(1)),
            Item(25, "show", "Done", 2020, 8, Array.Empty<string>(), Ago(1), watched: true, season: 1, ep: 1, tmdb: 602),
        });
        var got = SmartPlaylists.Match(lib, new SmartRules { Watched = "inprogress" }, Array.Empty<Collection>(), Now).Select(e => e.Title);
        Assert.Equal(new[] { "Between", "Half" }, got);
    }

    [Fact]
    public void YearScoreAndAgeFilterAndSkipTitlesWithoutTheValue()
    {
        Assert.Equal(new[] { "Aliens", "Heat" }, Titles(new SmartRules { YearFrom = 1980, YearTo = 1999 }));   // "No Year" has none, so no range holds
        Assert.Equal(new[] { "Alien", "Aliens", "Andor", "Heat" }, Titles(new SmartRules { MinRating = 7.5 }));
        Assert.Equal(new[] { "Andor", "Cats", "Heat", "No Year" }, Titles(new SmartRules { AddedWithinDays = 7 }));   // Aliens (20 days) and Alien (400) are older
        Assert.Equal(new[] { "Cats" }, Titles(new SmartRules { AddedWithinDays = 1 }));
    }

    [Fact]
    public void EveryRuleMustHoldAtOnce() =>
        Assert.Equal(new[] { "Aliens" }, Titles(new SmartRules { Kind = "movie", Genre = "Sci-Fi", Watched = "unwatched", MinRating = 7, YearFrom = 1980 }));

    [Fact]
    public void ACollectionRuleUsesTheUsersCollectionsAndBoxSets()
    {
        var mine = new Collection(7, "Aliens", new List<string> { "movie:tmdb:1", "movie:tmdb:2" });
        var box = new Collection(-3, "Heat box", new List<string> { "movie:tmdb:3", "movie:tmdb:4" });
        Assert.Equal(new[] { "Alien", "Aliens" }, Titles(new SmartRules { CollectionId = 7 }, mine, box));
        Assert.Equal(new[] { "Cats", "Heat" }, Titles(new SmartRules { CollectionId = -3 }, mine, box));
        Assert.Empty(Titles(new SmartRules { CollectionId = 99 }, mine, box));   // a collection that is gone matches nothing
    }

    [Theory]
    [InlineData("title")]
    [InlineData("added")]
    [InlineData("watched")]
    [InlineData("year")]
    [InlineData("rating")]
    [InlineData("size")]
    public void SortsLikeTheLibraryDoes(string sort)
    {
        // the library's own sort is the reference; this checks the rule passes its name through
        var reference = LibrarySort.Apply(Library(), LibrarySort.Parse(sort)).Select(e => e.Title).ToList();
        Assert.Equal(reference, Titles(new SmartRules { Sort = sort }));
    }

    [Fact]
    public void SizeSortPutsTheBiggestFirst() => Assert.Equal("Heat", Titles(new SmartRules { Sort = "size" }).First());

    [Fact]
    public void LimitCutsTheListAndRandomKeepsEveryone()
    {
        Assert.Equal(new[] { "Cats", "No Year" }, Titles(new SmartRules { Sort = "added", Limit = 2 }));   // the two added most recently
        var random = SmartPlaylists.Match(Library(), new SmartRules { Sort = "random" }, Array.Empty<Collection>(), Now, new Random(1)).Select(e => e.Title).ToList();
        Assert.Equal(6, random.Count);
        Assert.Equal(new[] { "Alien", "Aliens", "Andor", "Cats", "Heat", "No Year" }, random.OrderBy(x => x));
        Assert.Equal(3, SmartPlaylists.Match(Library(), new SmartRules { Sort = "random", Limit = 3 }, Array.Empty<Collection>(), Now, new Random(1)).Count);
    }

    [Fact]
    public void QueueItemsAreAFilmsDefaultVersionAndAShowsNextEpisode()
    {
        var lib = LibraryEntry.Build(new[]
        {
            Item(10, "show", "Andor", 2022, 8, new[] { "Sci-Fi" }, Ago(1), watched: true, season: 1, ep: 1, tmdb: 500),
            Item(11, "show", "Andor", 2022, 8, new[] { "Sci-Fi" }, Ago(1), season: 1, ep: 2, tmdb: 500),
            Item(12, "movie", "Heat", 1995, 8, Array.Empty<string>(), Ago(1)),
        });
        var q = lib.Select(SmartPlaylists.ToQueueItem).ToList();
        Assert.Equal("Andor S01E02", q.Single(i => i.Title.StartsWith("Andor")).Title);
        Assert.Equal(11, q.Single(i => i.Title.StartsWith("Andor")).MediaId);
        Assert.Equal("Heat", q.Single(i => i.Title == "Heat").Title);
    }

    [Fact]
    public void RulesSurviveJsonAndBadJsonGivesTheDefaults()
    {
        var r = new SmartRules { Kind = "movie", Genre = "Drama", YearFrom = 1990, MinRating = 7.5, AddedWithinDays = 30, CollectionId = -4, Sort = "rating", Limit = 25, Watched = "unwatched" };
        Assert.Equal(r, SmartPlaylists.FromJson(SmartPlaylists.ToJson(r)));
        Assert.Equal(new SmartRules(), SmartPlaylists.FromJson("not json {"));
        Assert.Equal(new SmartRules(), SmartPlaylists.FromJson(null));
        Assert.Equal(new SmartRules { Kind = "show" }, SmartPlaylists.FromJson("""{"Kind":"show","aRuleFromTheFuture":1}"""));   // unknown and missing rules are tolerated
    }

    [Theory]
    [InlineData(1990, 1980, null, null, null, "The first year is after the last one.")]
    [InlineData(null, null, 11.0, null, null, "The lowest score should be between 0 and 10.")]
    [InlineData(null, null, null, 0, null, "The number of days should be 1 or more.")]
    [InlineData(null, null, null, null, 0, "The number of titles should be between 1 and 500.")]
    [InlineData(null, null, null, null, 501, "The number of titles should be between 1 and 500.")]
    [InlineData(1980, 1990, 7.5, 30, 500, null)]
    public void NonsenseRulesAreRefused(int? from, int? to, double? min, int? days, int? limit, string? problem) =>
        Assert.Equal(problem, SmartPlaylists.Problem(new SmartRules { YearFrom = from, YearTo = to, MinRating = min, AddedWithinDays = days, Limit = limit }));

    [Fact]
    public void RulesAreDescribedInWords()
    {
        Assert.Equal("Films and shows, A to Z", SmartPlaylists.Describe(new SmartRules()));
        Assert.Equal("Unwatched films in Comedy, rated 7 or more, from 1990 to 1999, added in the last 30 days, recently added, up to 25",
            SmartPlaylists.Describe(new SmartRules { Kind = "movie", Watched = "unwatched", Genre = "Comedy", MinRating = 7, YearFrom = 1990, YearTo = 1999, AddedWithinDays = 30, Sort = "added", Limit = 25 }));
        Assert.Equal("TV shows, in Mine, from 2000 on, in random order", SmartPlaylists.Describe(new SmartRules { Kind = "show", YearFrom = 2000, Sort = "random", CollectionId = 7 }, "Mine"));
        Assert.Equal("Films and shows, in a collection that no longer exists, A to Z", SmartPlaylists.Describe(new SmartRules { CollectionId = 7 }));
        Assert.Equal("Started films and shows, up to 1999, A to Z", SmartPlaylists.Describe(new SmartRules { Watched = "inprogress", YearTo = 1999 }));
    }
}

[Collection("db")]
public class SmartPlaylistDbTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "lumina-smart-" + Guid.NewGuid().ToString("N"));

    public SmartPlaylistDbTests()
    {
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable("LUMINA_DB", Path.Combine(_dir, "t.db"));
        Environment.SetEnvironmentVariable("LUMINA_ART", Path.Combine(_dir, "art"));
        Db.Init();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    [Fact]
    public void MigrationThirteenCreatesTheTable() => Assert.Contains("CREATE TABLE smart_playlists", Db.Migrations[11]);

    [Fact]
    public void SavedPlaylistsComeBackByNameWithTheirRules()
    {
        var a = Db.SaveSmartPlaylist(0, "  Weekend ", new SmartRules { Kind = "movie", Watched = "unwatched", MinRating = 7 });
        Db.SaveSmartPlaylist(0, "Anime night", new SmartRules { Genre = "Animation", Sort = "random", Limit = 5 });

        var rows = Db.SmartPlaylistRows();
        Assert.Equal(new[] { "Anime night", "Weekend" }, rows.Select(r => r.Name));
        Assert.Equal(new SmartRules { Kind = "movie", Watched = "unwatched", MinRating = 7 }, rows.Single(r => r.Id == a).Rules);
    }

    [Fact]
    public void EditingKeepsTheIdAndNamesStayUnique()
    {
        var id = Db.SaveSmartPlaylist(0, "Weekend", new SmartRules());
        var other = Db.SaveSmartPlaylist(0, "Other", new SmartRules());
        Assert.Equal(id, Db.SaveSmartPlaylist(id, "Weekend films", new SmartRules { Kind = "movie" }));
        Assert.Equal("Weekend films", Db.SmartPlaylistRows().Single(r => r.Id == id).Name);
        Assert.Equal("movie", Db.SmartPlaylistRows().Single(r => r.Id == id).Rules.Kind);

        Assert.Throws<ArgumentException>(() => Db.SaveSmartPlaylist(0, "weekend FILMS", new SmartRules()));   // any case
        Assert.Throws<ArgumentException>(() => Db.SaveSmartPlaylist(other, "Weekend films", new SmartRules()));
        Assert.Throws<ArgumentException>(() => Db.SaveSmartPlaylist(0, "   ", new SmartRules()));
        Assert.Throws<ArgumentException>(() => Db.SaveSmartPlaylist(0, "Bad", new SmartRules { YearFrom = 2000, YearTo = 1990 }));
        Assert.Equal(2, Db.SmartPlaylistRows().Count);
    }

    [Fact]
    public void DeletingOneLeavesTheOthersAndOrdinaryPlaylists()
    {
        var a = Db.SaveSmartPlaylist(0, "A", new SmartRules());
        Db.SaveSmartPlaylist(0, "B", new SmartRules());
        Db.SavePlaylist("Plain", new[] { new QueueItem(@"D:\x.mkv", "x") });
        Db.DeleteSmartPlaylist(a);
        Assert.Equal(new[] { "B" }, Db.SmartPlaylistRows().Select(r => r.Name));
        Assert.Equal(new[] { "Plain" }, Db.Playlists().Select(p => p.Name));
    }
}
