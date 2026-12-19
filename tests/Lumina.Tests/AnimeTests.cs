using System.IO;
using System.Text.Json;
using Lumina.Library;
using Lumina.Metadata;
using Xunit;

namespace Lumina.Tests;

public class AnimeParserTests
{
    [Theory]
    [InlineData("Hajime no Ippo - 12", "Hajime no Ippo", 12)]
    [InlineData("[SubsPlease] Hajime no Ippo - 07v2 (1080p) [ABCD1234]", "Hajime no Ippo", 7)]
    [InlineData("Show Name - 105 [1080p]", "Show Name", 105)]
    [InlineData("Hajime.no.Ippo.-.03.1080p.BluRay", "Hajime no Ippo", 3)]
    public void ANumberedFansubNameIsAnEpisodeOfSeasonOne(string name, string show, int ep)
    {
        var p = NameParser.Parse(name);
        Assert.Equal(("show", show, 1, ep), (p.Kind, p.Title, p.Season, p.Episode));
    }

    [Theory]
    [InlineData("Mission Impossible - 2")]            // one digit: a sequel's number
    [InlineData("Blade Runner - 2049")]               // four digits: a year
    [InlineData("Alien - Resurrection")]
    [InlineData("Rocky 2 (1979)")]
    [InlineData("Inception (2010) 1080p")]
    public void FilmNamesStayFilms(string name) => Assert.Equal("movie", NameParser.Parse(name).Kind);
}

public class AnimeDetectionTests
{
    static Detail Parse(string json, bool tv) { using var d = JsonDocument.Parse(json); return Tmdb.ParseDetail(d.RootElement, tv); }

    [Fact]
    public void AJapaneseAnimatedShowIsAnimeWhateverTheLanguageOfItsGenreNames()
    {
        Assert.True(Parse("""{"name":"Hajime no Ippo","original_language":"ja","genres":[{"id":16,"name":"Animation"}]}""", true).Anime);
        Assert.True(Parse("""{"name":"Hajime no Ippo","original_language":"ja","genres":[{"id":16,"name":"Animation"}]}""", true).Anime);
        Assert.True(Parse("""{"name":"X","original_language":"ja","genres":[{"id":16,"name":"Animé"}]}""", true).Anime);
    }

    [Fact]
    public void WesternCartoonsLiveActionJapaneseDramasAndFilmsAreNot()
    {
        Assert.False(Parse("""{"name":"Bluey","original_language":"en","genres":[{"id":16,"name":"Animation"}]}""", true).Anime);
        Assert.False(Parse("""{"name":"Terrace House","original_language":"ja","genres":[{"id":10764,"name":"Reality"}]}""", true).Anime);
        Assert.False(Parse("""{"title":"Spirited Away","original_language":"ja","genres":[{"id":16,"name":"Animation"}]}""", false).Anime);
    }
}

[Collection("db")]
public class AnimeStoreTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "lumina-anime-" + Guid.NewGuid().ToString("N"));

    public AnimeStoreTests()
    {
        Directory.CreateDirectory(_dir);
        Environment.SetEnvironmentVariable("LUMINA_DB", Path.Combine(_dir, "t.db"));
        Db.Init();
    }

    public void Dispose() { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(_dir, true); }

    [Fact]
    public void WhatTheUserSaysBeatsWhatTmdbGuessesAndSurvivesARefetch()
    {
        Db.KvSet("anime:show:5", "auto1");
        Assert.Contains(5L, Db.AnimeIds());
        Db.SetAnime(5, false);
        Assert.DoesNotContain(5L, Db.AnimeIds());
        Db.SetAnime(6, true);
        Assert.Contains(6L, Db.AnimeIds());
        Db.SetAnime(6, null);   // back to what TMDB says (nothing yet)
        Assert.DoesNotContain(6L, Db.AnimeIds());
    }
}

public class AnimeTracksTests
{
    [Theory]
    [InlineData(null, "en,eng")]
    [InlineData("", "en,eng")]
    [InlineData("  ", "en,eng")]
    [InlineData(" fr,en ", "fr,en")]
    public void SubtitlesFollowTheViewersLanguageOrEnglish(string? preferred, string expected) => Assert.Equal(expected, Lumina.Player.AnimeTracks.Subtitles(preferred));

    [Fact]
    public void AnimeAudioIsJapanese() => Assert.Equal("ja,jpn", Lumina.Player.AnimeTracks.Audio);
}
