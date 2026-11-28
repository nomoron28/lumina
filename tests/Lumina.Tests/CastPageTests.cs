using System.IO;
using System.Text.Json;
using Lumina.Library;
using Lumina.Metadata;
using Xunit;

namespace Lumina.Tests;

/// <summary>The cast page: pressing a person on a title's cast row lists their titles in your library.</summary>
public class CastParsingTests
{
    static JsonElement J(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void EveryoneOnTheRowKeepsTmdbsId()
    {
        var d = Tmdb.ParseDetail(J("""
        {"created_by":[{"id":11,"name":"Maker","profile_path":"/m.jpg"}],
         "credits":{"crew":[{"id":22,"name":"Dir","job":"Director"}],
                    "cast":[{"id":33,"name":"Anne","character":"Denise"},{"name":"No id","character":"x"},{"id":0,"name":"Zero"}]}}
        """), tv: false);
        Assert.Equal(new long?[] { 22, 33, null, null }, d.Cast.Select(c => c.PersonId));
        var show = Tmdb.ParseDetail(J("""{"created_by":[{"id":11,"name":"Maker"}]}"""), tv: true);
        Assert.Equal(11, show.Cast.Single().PersonId);
    }

    [Fact]
    public void APersonHasANameAndWhatTmdbKnows()
    {
        var p = Tmdb.ParsePerson(J("""{"id":3,"name":"Linda H.","biography":"Actor.","birthday":"1956-09-26","place_of_birth":"Maryland, USA"}"""));
        Assert.Equal(new Person(3, "Linda H.", "Actor.", "1956-09-26", "Maryland, USA"), p);
        Assert.Equal(new Person(3, "X", null, null, null), Tmdb.ParsePerson(J("""{"id":3,"name":"X","biography":"","birthday":null}""")));   // empty or null means nothing known
        Assert.Null(Tmdb.ParsePerson(J("""{"name":"No id"}""")));
        Assert.Null(Tmdb.ParsePerson(J("""{"id":4}""")));
    }

    [Fact]
    public void TheAboutTextHasTheBirthAndTheBiography()
    {
        Assert.Equal("", People.About(null));
        Assert.Equal("", People.About(new Person(1, "X", null, null, null)));
        Assert.Equal("Born 1956-09-26 in Maryland\n\nActor.", People.About(new Person(1, "X", " Actor. ", "1956-09-26", "Maryland")));
        Assert.Equal("Born in Maryland", People.About(new Person(1, "X", "", null, "Maryland")));
        Assert.Equal("Born 1956-09-26", People.About(new Person(1, "X", null, "1956-09-26", " ")));
    }
}

[Collection("db")]
public class CastPageTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "lumina-cast-" + Guid.NewGuid().ToString("N"));
    readonly string _lib;

    public CastPageTests()
    {
        _lib = Path.Combine(_dir, "lib");
        Directory.CreateDirectory(_lib);
        Environment.SetEnvironmentVariable("LUMINA_DB", Path.Combine(_dir, "t.db"));
        Environment.SetEnvironmentVariable("LUMINA_ART", Path.Combine(_dir, "art"));
        Db.Init();
        Db.AddRoot(_lib);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    static List<LibraryEntry> Entries() => LibraryEntry.Build(Db.List());

    void Film(string title, int year, long tmdb, params Credit[] cast)
    {
        File.WriteAllText(Path.Combine(_lib, $"{title} ({year}).mkv"), "x");
        Scanner.ScanAll();
        Db.SetMatch("movie", title, year, new Meta("movie", tmdb, title, "", null, null, 7, year));
        Db.SetDetail("movie", tmdb, Detail.Empty with { Cast = cast });
    }

    [Fact]
    public void ThePageListsTheTitlesInTheLibraryThatHaveThePerson()
    {
        Film("The Terminator", 1984, 218, new Credit("Linda Hamilton", "Sarah", null, 3), new Credit("Arnold", "T-800", null, 4));
        Film("Terminator 2", 1991, 280, new Credit("Linda Hamilton", "Sarah", null, 3));
        Film("Alien", 1979, 348, new Credit("Sigourney", "Ripley", null, 5));

        var mine = People.Titles(Entries(), Db.PersonTitles(3));
        Assert.Equal(new[] { "Terminator 2", "The Terminator" }, mine.Select(e => e.Title).OrderBy(t => t));
        Assert.Equal(new[] { "The Terminator" }, People.Titles(Entries(), Db.PersonTitles(4)).Select(e => e.Title));
        Assert.Empty(People.Titles(Entries(), Db.PersonTitles(999)));
        Assert.Equal("Linda Hamilton", Db.PersonName(3));
        Assert.Null(Db.PersonName(999));
    }

    [Fact]
    public void AShowAndAFilmWithTheSameTmdbIdAreNotMixedUp()
    {
        Film("Same Id Film", 2000, 700, new Credit("Pat", "", null, 8));
        Db.SetDetail("show", 700, Detail.Empty with { Cast = new[] { new Credit("Pat", "", null, 8) } });   // a show with the same number, not in the library
        Assert.Equal(new[] { "Same Id Film" }, People.Titles(Entries(), Db.PersonTitles(8)).Select(e => e.Title));
    }

    [Fact]
    public void PeopleWithoutAnIdAreStillOnTheCastRowButHaveNoPage()
    {
        Film("The Terminator", 1984, 218, new Credit("Old Row", "x", null, null));
        var cast = Db.GetDetail("movie", 218)!.Cast;
        Assert.Equal(new long?[] { null }, cast.Select(c => c.PersonId));
        Assert.Empty(People.Titles(Entries(), Db.PersonTitles(0)));
    }

    [Fact]
    public void AFetchedPersonIsKeptAndReplacedOnTheNextFetch()
    {
        Assert.Null(Db.GetPerson(3));
        Db.SetPerson(new Person(3, "Linda Hamilton", "Actor.", "1956-09-26", "Maryland"));
        Assert.Equal("Actor.", Db.GetPerson(3)!.Biography);
        Db.SetPerson(new Person(3, "Linda Hamilton", null, null, null));
        Assert.Null(Db.GetPerson(3)!.Biography);
    }

    [Fact]
    public void Migration11AsksEveryTitleForItsDetailsAgain()
    {
        Film("The Terminator", 1984, 218, new Credit("Linda Hamilton", "Sarah", null, 3));
        Assert.Empty(Db.NeedingDetail());
        // v11 is entry 9 (entry i takes the database to version i+2); it nulls detail_at for every title so person ids are learned on the next scan
        var v11 = Db.Migrations[9];
        Assert.Contains("ALTER TABLE credits ADD COLUMN person_id", v11);
        Assert.Contains("UPDATE meta SET detail_at=NULL;", v11);
    }
}
