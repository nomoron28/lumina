using System.IO;
using System.Text.Json;
using Lumina.Library;
using Lumina.Metadata;
using Xunit;

namespace Lumina.Tests;

/// <summary>The metadata language: which language TMDB is asked for, and what is done with the answer.</summary>
public class MetadataLanguageRuleTests
{
    static JsonElement J(string json) => JsonDocument.Parse(json).RootElement;

    [Theory]
    [InlineData("pt-BR", "pt-BR")]
    [InlineData(" zh-TW ", "zh-TW")]
    [InlineData("en-US", "en-US")]
    [InlineData("", "en-US")]
    [InlineData(null, "en-US")]
    [InlineData("pt", "en-US")]          // a language with no region is not a pair TMDB list offers
    [InlineData("PT-br", "en-US")]
    [InlineData("pt-BR&api_key=x", "en-US")]   // never put a hand-edited setting into a request as it is
    public void OnlyALanguageAndRegionPairIsUsed(string? value, string expected) => Assert.Equal(expected, MetadataLanguage.Normalize(value));

    [Fact]
    public void TheListIsValidUniqueAndHasTheDefault()
    {
        Assert.Contains(MetadataLanguage.Choices, c => c.Value == MetadataLanguage.Default);
        Assert.Equal(MetadataLanguage.Choices.Length, MetadataLanguage.Choices.Select(c => c.Value).Distinct().Count());
        Assert.All(MetadataLanguage.Choices, c =>
        {
            Assert.Equal(c.Value, MetadataLanguage.Normalize(c.Value));
            Assert.False(string.IsNullOrWhiteSpace(c.Label));
        });
        Assert.Contains(MetadataLanguage.Choices, c => c.Value == "pt-BR");
        Assert.Contains(MetadataLanguage.Choices, c => c.Value == "zh-TW");
    }

    [Theory]
    [InlineData("pt-BR", "pt", false, "pt,en,null")]
    [InlineData("en-GB", "en", true, "en,null")]
    [InlineData("zh-TW", "zh", false, "zh,en,null")]
    public void PicturesAreAskedForInTheLanguageThenEnglishThenWithoutText(string lang, string shortCode, bool english, string images)
    {
        Assert.Equal(shortCode, MetadataLanguage.Short(lang));
        Assert.Equal(english, MetadataLanguage.IsEnglish(lang));
        Assert.Equal(images, MetadataLanguage.ImageLanguages(lang));
    }

    [Fact]
    public void ADetailCarriesTheTitleSummaryAndPicturesInTheLanguage()
    {
        var d = Tmdb.ParseDetail(J("""{"title":"O Exterminador do Futuro","overview":"Um ciborgue.","poster_path":"/pt.jpg","backdrop_path":"/b.jpg","tagline":"Ele volta"}"""), tv: false, "pt-BR");
        Assert.Equal(new Localised("O Exterminador do Futuro", "Um ciborgue.", "/pt.jpg", "/b.jpg"), d.Text);
        Assert.Equal("Ele volta", d.Tagline);
        var show = Tmdb.ParseDetail(J("""{"name":"A Série","overview":"Sobre."}"""), tv: true, "pt-BR");
        Assert.Equal("A Série", show.Text!.Title);
        Assert.Null(Tmdb.ParseDetail(J("{}"), tv: false).Text);   // nothing to replace what is stored with
    }

    // issues #68 and #69: TMDB lists SVG logos, WPF cannot draw them, and the title's page never opened
    [Fact]
    public void AnSvgLogoIsNeverChosen()
    {
        const string json = """{"images":{"logos":[{"file_path":"/best.svg","iso_639_1":"en","vote_average":9},{"file_path":"/ok.png","iso_639_1":"en","vote_average":1}]}}""";
        Assert.Equal("/ok.png", Tmdb.ParseDetail(J(json), tv: true).Logo);
        Assert.Null(Tmdb.ParseDetail(J("""{"images":{"logos":[{"file_path":"/only.SVG","iso_639_1":null}]}}"""), tv: true).Logo);
    }

    [Fact]
    public void TheLogoInTheLanguageBeatsEnglishWhichBeatsOneWithoutALanguage()
    {
        const string json = """
        {"images":{"logos":[
          {"file_path":"/none.png","iso_639_1":null,"vote_average":9},
          {"file_path":"/en.png","iso_639_1":"en","vote_average":5},
          {"file_path":"/pt-low.png","iso_639_1":"pt","vote_average":1},
          {"file_path":"/pt-best.png","iso_639_1":"pt","vote_average":4},
          {"file_path":"/fr.png","iso_639_1":"fr","vote_average":10}]}}
        """;
        Assert.Equal("/pt-best.png", Tmdb.ParseDetail(J(json), tv: false, "pt-BR").Logo);
        Assert.Equal("/en.png", Tmdb.ParseDetail(J(json), tv: false, "en-US").Logo);
        Assert.Equal("/en.png", Tmdb.ParseDetail(J(json), tv: false, "ja-JP").Logo);   // no Japanese logo: English
    }

    [Fact]
    public void EnglishFillsOnlyWhatTheLanguageLacks()
    {
        var pt = new Detail(100, null, new[] { "Ação" }, null, null, null, Array.Empty<Credit>(), null, new Localised("Título", "", "/pt.jpg", null));
        var en = new Detail(100, null, new[] { "Action" }, "Be back", null, null, Array.Empty<Credit>(), null, new Localised("Title", "In English.", "/en.jpg", "/b.jpg"));
        var merged = Tmdb.FillGaps(pt, en);
        Assert.Equal("In English.", merged.Text!.Overview);
        Assert.Equal("Be back", merged.Tagline);
        Assert.Equal("Título", merged.Text.Title);        // not replaced
        Assert.Equal("/pt.jpg", merged.Text.Poster);      // not replaced
        Assert.Equal(new[] { "Ação" }, merged.Genres);

        var full = pt with { Tagline = "Tem", Text = new Localised("Título", "Resumo.", null, null) };
        Assert.Equal("Resumo.", Tmdb.FillGaps(full, en).Text!.Overview);
        Assert.Equal("Tem", Tmdb.FillGaps(full, en).Tagline);
    }

    [Fact]
    public void OriginalLanguageTitleIsKeptWhenThatLanguageIsSelected()
    {
        var arabic = Tmdb.ParseDetail(J("""{"title":"برشامة","original_title":"برشامة","original_language":"ar"}"""), false, "ar-SA");
        var english = Tmdb.ParseDetail(J("""{"title":"Brashama","original_title":"برشامة","original_language":"ar"}"""), false, "en-US");

        Assert.Equal("برشامة", Tmdb.FillGaps(arabic, english, "ar-SA").Text!.Title);
    }

    [Fact]
    public void EnglishTitleFillsWhenAnotherLanguageOnlyHasTheOriginalTitle()
    {
        var arabic = Tmdb.ParseDetail(J("""{"title":"برشامة","original_title":"برشامة","original_language":"ar"}"""), false, "pt-BR");
        var english = Tmdb.ParseDetail(J("""{"title":"Brashama","original_title":"برشامة","original_language":"ar"}"""), false, "en-US");

        Assert.Equal("Brashama", Tmdb.FillGaps(arabic, english, "pt-BR").Text!.Title);
    }

    [Fact]
    public void EpisodesGetEnglishNamesAndSummariesOnlyWhereTheyAreBlank()
    {
        var pt = new[] { new Ep(1, "Piloto", "", null), new Ep(2, "", "Resumo", null), new Ep(3, "Três", "Resumo 3", null) };
        var en = new[] { new Ep(1, "Pilot", "English one", null), new Ep(2, "Two", "English two", null), new Ep(4, "Four", "x", null) };
        var m = Tmdb.MergeEpisodes(pt, en);
        Assert.Equal(new[] { ("Piloto", "English one"), ("Two", "Resumo"), ("Três", "Resumo 3") }, m.Select(e => (e.Name, e.Overview!)));
        Assert.Equal(3, m.Count);   // an episode only English has is not added
    }
}

[Collection("db")]
public class MetadataLanguageFillTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "lumina-lang-" + Guid.NewGuid().ToString("N"));
    readonly FakeWeb _web = new();
    readonly string? _oldCfg = Environment.GetEnvironmentVariable("LUMINA_CONFIG");
    string Cfg => Path.Combine(_dir, "cfg.json");

    public MetadataLanguageFillTests()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "lib"));
        Choose("en-US");
        Environment.SetEnvironmentVariable("LUMINA_CONFIG", Cfg);
        Environment.SetEnvironmentVariable("LUMINA_DB", Path.Combine(_dir, "t.db"));
        Environment.SetEnvironmentVariable("LUMINA_ART", Path.Combine(_dir, "art"));
        Environment.SetEnvironmentVariable("LUMINA_USERART", Path.Combine(_dir, "user-art"));
        Environment.SetEnvironmentVariable("LUMINA_TMDB_API", _web.Base + "3/");
        Environment.SetEnvironmentVariable("LUMINA_TMDB_IMG", _web.Base + "img/");
        Db.Init();
        Db.AddRoot(Path.Combine(_dir, "lib"));
    }

    public void Dispose()
    {
        _web.Dispose();
        foreach (var v in new[] { "LUMINA_TMDB_API", "LUMINA_TMDB_IMG", "LUMINA_USERART" }) Environment.SetEnvironmentVariable(v, null);
        Environment.SetEnvironmentVariable("LUMINA_CONFIG", _oldCfg);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    /// <summary>The setting as the Settings page stores it: a value equal to the default is simply absent, so the file's size changes either way.</summary>
    void Choose(string lang) => File.WriteAllText(Cfg, $$"""{"tmdbKey":"good","library.metadataLanguage":"{{lang}}"}""");

    List<string> Asked(string contains = "") { lock (_web.Requests) return _web.Requests.Select(r => r.Url).Where(u => u.Contains(contains)).ToList(); }

    void Film()
    {
        File.WriteAllText(Path.Combine(_dir, "lib", "Dune (2021).mkv"), "x");
        Scanner.ScanAll();
        Db.SetMatch("movie", "Dune", 2021, new Meta("movie", 438631, "Dune", "English summary.", "/en.jpg", "/en-back.jpg", 8, 2021));
    }

    void Serve()
    {
        _web.Handler = r =>
        {
            var lang = System.Web.HttpUtility.ParseQueryString(r.Url!.Query)["language"];
            var pt = lang == "pt-BR";
            return r.Url.AbsolutePath switch
            {
                "/3/movie/438631" => (200, pt
                    ? """{"title":"Duna","overview":"","poster_path":"/pt.jpg","backdrop_path":"/pt-back.jpg","tagline":"","genres":[{"name":"Ficção científica"}]}"""
                    : """{"title":"Dune","overview":"English summary 2.","poster_path":"/en.jpg","backdrop_path":"/en-back.jpg","tagline":"Beyond fear","genres":[{"name":"Science Fiction"}]}""", 0),
                var p when p.StartsWith("/img/") => (200, "image-bytes", 0),
                _ => (404, "{}", 0),
            };
        };
    }

    [Fact]
    public async Task ARequestCarriesTheChosenLanguageAndStoresWhatComesBack()
    {
        Film(); Serve();
        Choose("pt-BR");

        Assert.Equal("", await Tmdb.FillAsync(_ => { }));
        var detail = Asked("/3/movie/438631").First();
        Assert.Contains("language=pt-BR", detail);
        Assert.Contains("include_image_language=pt,en,null", detail);

        var item = Db.List().Single();
        Assert.Equal("Duna", item.Title);
        Assert.Equal(new[] { "Ficção científica" }, item.Genres);
        Assert.True(File.Exists(Db.ArtPath("/pt.jpg")), "the poster in the language was downloaded");
        Assert.Equal("Duna", Db.List().Single().Title);

        // TMDB had no summary or tagline in Portuguese: English fills them in
        Assert.Contains(Asked("/3/movie/438631"), u => u.Contains("language=en-US"));
        Assert.Equal("English summary 2.", Db.List().Single().Overview);
        Assert.Equal("Beyond fear", Db.GetDetail("movie", 438631)!.Tagline);
    }

    [Fact]
    public async Task EnglishNeedsNoSecondRequest()
    {
        Film(); Serve();
        Assert.Equal("", await Tmdb.FillAsync(_ => { }));
        Assert.Single(Asked("/3/movie/438631"));
        Assert.Contains("language=en-US", Asked("/3/movie/438631").Single());
    }

    [Fact]
    public async Task ChangingTheLanguageFetchesTheLibraryAgainAndKeepsEverythingYouDid()
    {
        Film(); Serve();
        Assert.Equal("", await Tmdb.FillAsync(_ => { }));
        Assert.Equal("Dune", Db.List().Single().Title);
        Db.SetFavourite("movie", 438631, true);
        Db.SetWatch(Db.List().Single().Id, 600, watched: false, playedAt: 1_700_000_000);
        var mine = Collections.Refs(LibraryEntry.Build(Db.List()).Single());
        Db.SetOverride(mine, new MetaOverride(Overview: "My own summary."));

        // nothing changed: a scan asks for nothing again
        var before = Asked("/3/movie/438631").Count;
        Assert.Equal("", await Tmdb.FillAsync(_ => { }));
        Assert.Equal(before, Asked("/3/movie/438631").Count);

        Choose("pt-BR");
        Assert.Equal("", await Tmdb.FillAsync(_ => { }));
        Assert.Equal("Duna", Db.List().Single().Title);
        Assert.True(Db.IsFavourite("movie", 438631));
        Assert.Equal(600, Db.List().Single().Position);
        Assert.Equal("My own summary.", Db.List().Single().Overview);   // typed over TMDB's, in any language

        // and back again
        Choose("en-US");
        Assert.Equal("", await Tmdb.FillAsync(_ => { }));
        Assert.Equal("Dune", Db.List().Single().Title);
    }

    [Fact]
    public async Task EpisodeNamesAreFetchedAgainInTheNewLanguageWithEnglishWhereMissing()
    {
        File.WriteAllText(Path.Combine(_dir, "lib", "Show S01E01.mkv"), "x");
        File.WriteAllText(Path.Combine(_dir, "lib", "Show S01E02.mkv"), "x");
        Scanner.ScanAll();
        Db.SetMatch("show", "Show", null, new Meta("show", 7, "Show", "About", "/p.jpg", "/b.jpg", 8, 2010));
        _web.Handler = r =>
        {
            var pt = System.Web.HttpUtility.ParseQueryString(r.Url!.Query)["language"] == "pt-BR";
            return r.Url.AbsolutePath switch
            {
                "/3/tv/7/season/1" => (200, pt
                    ? """{"episodes":[{"episode_number":1,"name":"Piloto","overview":"Primeiro."},{"episode_number":2,"name":"","overview":""}]}"""
                    : """{"episodes":[{"episode_number":1,"name":"Pilot","overview":"First."},{"episode_number":2,"name":"Two","overview":"Second."}]}""", 0),
                "/3/tv/7" => (200, "{}", 0),
                var p when p.StartsWith("/img/") => (200, "image-bytes", 0),
                _ => (404, "{}", 0),
            };
        };

        Assert.Equal("", await Tmdb.FillAsync(_ => { }));
        Assert.Equal(new[] { "Pilot", "Two" }, Db.List().OrderBy(i => i.Episode).Select(i => i.EpisodeName));

        Choose("pt-BR");
        Assert.Equal("", await Tmdb.FillAsync(_ => { }));
        Assert.Equal(new[] { "Piloto", "Two" }, Db.List().OrderBy(i => i.Episode).Select(i => i.EpisodeName));   // Portuguese where there is one, English for episode 2
        Assert.Equal(new[] { "Primeiro.", "Second." }, Db.List().OrderBy(i => i.Episode).Select(i => i.EpisodeOverview));
    }

    [Fact]
    public async Task AnUnreadableSettingIsEnglishSoNoRequestIsBroken()
    {
        Film(); Serve();
        File.WriteAllText(Cfg, """{"tmdbKey":"good","library.metadataLanguage":"pt-BR&api_key=evil"}""");
        Assert.Equal("", await Tmdb.FillAsync(_ => { }));
        Assert.All(Asked("/3/"), u => Assert.DoesNotContain("evil", u));
        Assert.Contains("language=en-US", Asked("/3/movie/438631").Single());
    }

    [Fact]
    public async Task ABiographyComesInTheLanguageOrInEnglishAndIsAskedForAgainAfterAChange()
    {
        Choose("pt-BR");
        _web.Handler = r =>
        {
            var pt = System.Web.HttpUtility.ParseQueryString(r.Url!.Query)["language"] == "pt-BR";
            return r.Url.AbsolutePath switch
            {
                "/3/person/3" => (200, pt ? """{"id":3,"name":"Linda H.","biography":""}""" : """{"id":3,"name":"Linda H.","biography":"English biography."}""", 0),
                "/3/person/4" => (200, pt ? """{"id":4,"name":"Arnold","biography":"Biografia."}""" : """{"id":4,"name":"Arnold","biography":"English."}""", 0),
                _ => (404, "{}", 0),
            };
        };
        Assert.Equal("English biography.", (await Tmdb.PersonAsync(3))!.Biography);   // nothing in Portuguese: English fills it in
        Assert.Equal("Biografia.", (await Tmdb.PersonAsync(4))!.Biography);
        Assert.Single(Asked("/3/person/4"));                                          // no second request when the language had one

        Db.SetPerson(new Person(3, "Linda H.", "Old text.", null, null));
        Db.RequeueForLanguage();
        Assert.Null(Db.GetPerson(3));   // biographies are fetched again, in the new language, when a page is opened
    }

    [Fact]
    public async Task AFailedFetchAfterALanguageChangeLosesNoEpisodeData()
    {
        File.WriteAllText(Path.Combine(_dir, "lib", "Show S01E01.mkv"), "x");
        Scanner.ScanAll();
        Db.SetMatch("show", "Show", null, new Meta("show", 7, "Show", "About", "/p.jpg", "/b.jpg", 8, 2010));
        var down = false;
        _web.Handler = r =>
        {
            if (down) return (503, "{}", 0);
            var pt = System.Web.HttpUtility.ParseQueryString(r.Url!.Query)["language"] == "pt-BR";
            return r.Url.AbsolutePath switch
            {
                "/3/tv/7/season/1" => (200, pt
                    ? """{"episodes":[{"episode_number":1,"name":"Piloto","overview":"Primeiro.","still_path":"/s.jpg","air_date":"2010-01-01","vote_average":8}]}"""
                    : """{"episodes":[{"episode_number":1,"name":"Pilot","overview":"First.","still_path":"/s.jpg","air_date":"2010-01-01","vote_average":8}]}""", 0),
                "/3/tv/7" => (200, "{}", 0),
                var p when p.StartsWith("/img/") => (200, "image-bytes", 0),
                _ => (404, "{}", 0),
            };
        };
        Assert.Equal("", await Tmdb.FillAsync(_ => { }));
        Assert.Equal("Pilot", Db.List().Single().EpisodeName);

        Choose("pt-BR");
        down = true;   // TMDB is unreachable when the new language is applied
        Assert.NotEqual("", await Tmdb.FillAsync(_ => { }));
        var kept = Db.List().Single();
        Assert.Equal("Pilot", kept.EpisodeName);          // still there, in the old language
        Assert.Equal("2010-01-01", kept.AirDate);
        Assert.Equal(8, kept.EpRating);

        down = false;
        Assert.Equal("", await Tmdb.FillAsync(_ => { }));
        Assert.Equal("Piloto", Db.List().Single().EpisodeName);
        Assert.Null(Db.KvGet("episodes_stale"));          // done: the next scan does not fetch every season again
        var again = Asked("/3/tv/7/season/1").Count;
        Assert.Equal("", await Tmdb.FillAsync(_ => { }));
        Assert.Equal(again, Asked("/3/tv/7/season/1").Count);
    }

    [Fact]
    public async Task ATimeoutOfTheEnglishFallbackKeepsWhatTheLanguageGave()
    {
        Film();
        Environment.SetEnvironmentVariable("LUMINA_TMDB_TIMEOUT_MS", "300");
        try
        {
            Choose("pt-BR");
            _web.Handler = r =>
            {
                var pt = System.Web.HttpUtility.ParseQueryString(r.Url!.Query)["language"] == "pt-BR";
                return r.Url.AbsolutePath switch
                {
                    "/3/movie/438631" => pt
                        ? (200, """{"title":"Duna","overview":"","poster_path":"/pt.jpg","genres":[{"name":"Ficção"}]}""", 0)
                        : (200, """{"title":"Dune","overview":"English."}""", 3000),   // the fallback answers too late
                    var p when p.StartsWith("/img/") => (200, "image-bytes", 0),
                    _ => (404, "{}", 0),
                };
            };
            Assert.Equal("", await Tmdb.FillAsync(_ => { }));   // not "TMDB timed out"
            Assert.Equal("Duna", Db.List().Single().Title);
        }
        finally { Environment.SetEnvironmentVariable("LUMINA_TMDB_TIMEOUT_MS", null); }
    }

    [Fact]
    public async Task EnglishIsNotAskedForJustBecauseThereIsNoTaglineOrAnEpisodeHasNotAired()
    {
        Choose("pt-BR");
        File.WriteAllText(Path.Combine(_dir, "lib", "Dune (2021).mkv"), "x");
        File.WriteAllText(Path.Combine(_dir, "lib", "Show S01E01.mkv"), "x");
        Scanner.ScanAll();
        Db.SetMatch("movie", "Dune", 2021, new Meta("movie", 438631, "Dune", "x", null, null, 8, 2021));
        Db.SetMatch("show", "Show", null, new Meta("show", 7, "Show", "About", null, null, 8, 2010));
        var future = DateTime.UtcNow.AddDays(30).ToString("yyyy-MM-dd");
        _web.Handler = r => r.Url!.AbsolutePath switch
        {
            "/3/movie/438631" => (200, """{"title":"Duna","overview":"Resumo.","tagline":""}""", 0),   // a summary, no tagline
            "/3/tv/7" => (200, """{"name":"Série","overview":"Resumo."}""", 0),
            "/3/tv/7/season/1" => (200, $$"""{"episodes":[{"episode_number":1,"name":"Piloto","overview":"Primeiro.","air_date":"2010-01-01"},{"episode_number":2,"name":"Em breve","overview":"","air_date":"{{future}}"}]}""", 0),
            _ => (404, "{}", 0),
        };
        Assert.Equal("", await Tmdb.FillAsync(_ => { }));
        Assert.DoesNotContain(Asked(), u => u.Contains("language=en-US"));
    }

    [Fact]
    public async Task ASearchUsesTheLanguageItIsGivenNotTheOneOfTheMoment()
    {
        _web.Handler = _ => (200, """{"results":[{"id":1,"title":"Duna","overview":"x","release_date":"2021-10-01"}]}""", 0);
        Choose("en-US");
        await Tmdb.Search("movie", "Dune", 2021, "pt-BR");
        Assert.Contains("language=pt-BR", Asked("/3/search/movie").Single());
    }
}
