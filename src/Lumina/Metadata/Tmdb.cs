using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using Lumina.Library;

namespace Lumina.Metadata;

/// <summary>TMDB lookups: match titles, fetch episode names, cache posters under %LOCALAPPDATA%\Lumina\art.</summary>
public static class Tmdb
{
    // A network that silently drops a host never refuses the connection, so give up connecting after 10 s and let GetJson try the other host.
    static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10) }) { Timeout = TimeSpan.FromSeconds(30) };
    // LUMINA_TMDB_API and LUMINA_TMDB_IMG point tests at a local fake server.
    // Some networks block api.themoviedb.org (the connection is reset) but let TMDB's own alias api.tmdb.org through: try the other one when a host cannot be reached.
    // LUMINA_TMDB_HOSTS (comma separated) and LUMINA_TMDB_TIMEOUT_MS let tests exercise the switching without waiting 30 s.
    static string[] Hosts => Environment.GetEnvironmentVariable("LUMINA_TMDB_HOSTS")?.Split(',') ?? new[] { "https://api.themoviedb.org/3/", "https://api.tmdb.org/3/" };
    static int _host;
    static string Api => Environment.GetEnvironmentVariable("LUMINA_TMDB_API") ?? Hosts[_host];
    static string ImgBase => Environment.GetEnvironmentVariable("LUMINA_TMDB_IMG") ?? "https://image.tmdb.org/t/p/";
    const long ArtLimitBytes = 600L * 1024 * 1024;

    // ---- parsing (pure, unit tested) ----

    /// <summary>First search result. ponytail: no fuzzy re-ranking, wrong picks possible for ambiguous titles; add a Fix match action if it bites.</summary>
    public static Meta? ParseFirstHit(JsonElement root, bool tv)
    {
        if (!root.TryGetProperty("results", out var results) || results.GetArrayLength() == 0) return null;
        var r = results[0];
        var date = Str(r, tv ? "first_air_date" : "release_date");
        return new Meta(
            tv ? "show" : "movie", r.GetProperty("id").GetInt64(),
            Str(r, tv ? "name" : "title") ?? "", Str(r, "overview"), Str(r, "poster_path"), Str(r, "backdrop_path"),
            r.TryGetProperty("vote_average", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0,
            date is { Length: >= 4 } && int.TryParse(date[..4], out var y) ? y : null);
    }

    public static List<Ep> ParseSeason(JsonElement root)
    {
        var l = new List<Ep>();
        if (!root.TryGetProperty("episodes", out var eps)) return l;
        foreach (var e in eps.EnumerateArray())
            l.Add(new Ep(e.GetProperty("episode_number").GetInt32(), Str(e, "name") ?? "", Str(e, "overview"), Str(e, "still_path"),
                Str(e, "air_date"), Int(e, "runtime"), e.TryGetProperty("vote_average", out var va) && va.ValueKind == JsonValueKind.Number && va.GetDouble() > 0 ? va.GetDouble() : null));
        return l;
    }

    /// <summary>The named child, only when it is a JSON object (a null or odd value from the server is treated as missing).</summary>
    static bool Obj(JsonElement e, string name, out JsonElement v)
    {
        v = default;
        return e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out v) && v.ValueKind == JsonValueKind.Object;
    }

    /// <summary>TMDB's id of a person or title object, when it has a sensible one.</summary>
    static long? Id(JsonElement e) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty("id", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) && n > 0 ? n : null;

    static int? Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n > 0 ? n : null;

    /// <summary>
    /// Details of one title from movie/{id} or tv/{id} fetched with append_to_response (credits, images, release_dates or content_ratings, external_ids).
    /// Anything missing just stays empty. The cast row is the director (or creator) first, then up to 12 actors.
    /// </summary>
    public static Detail ParseDetail(JsonElement root, bool tv, string lang = MetadataLanguage.Default)
    {
        var genres = new List<string>();
        if (root.TryGetProperty("genres", out var gs) && gs.ValueKind == JsonValueKind.Array)
            foreach (var g in gs.EnumerateArray()) if (g.ValueKind == JsonValueKind.Object && Str(g, "name") is { } n) genres.Add(n);

        int? runtime = tv
            ? (root.TryGetProperty("episode_run_time", out var ert) && ert.ValueKind == JsonValueKind.Array && ert.GetArrayLength() > 0 && ert[0].TryGetInt32(out var er) && er > 0 ? er : null)
            : Int(root, "runtime");

        string? cert = null;
        if (tv && Obj(root, "content_ratings", out var cr) && cr.TryGetProperty("results", out var crs))
            cert = PickCertification(crs, e => Str(e, "rating"));
        else if (!tv && Obj(root, "release_dates", out var rd) && rd.TryGetProperty("results", out var rds))
            cert = PickCertification(rds, e =>
                e.TryGetProperty("release_dates", out var arr) && arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Select(x => Str(x, "certification")).FirstOrDefault(c => c != null) : null);

        string? imdb = Str(root, "imdb_id");
        if (imdb == null && Obj(root, "external_ids", out var ex)) imdb = Str(ex, "imdb_id");

        string? logo = null;
        if (Obj(root, "images", out var im) && im.TryGetProperty("logos", out var logos) && logos.ValueKind == JsonValueKind.Array)
        {
            // the chosen language's logo first, then English, then one with no language
            var chosen = MetadataLanguage.Short(lang);
            var best = logos.EnumerateArray()
                .Where(l => Str(l, "file_path") is { } fp && !fp.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)   // Windows cannot draw an SVG: the title's page would not open
                    && (Str(l, "iso_639_1") is null || Str(l, "iso_639_1") == "en" || Str(l, "iso_639_1") == chosen))
                .OrderByDescending(l => Str(l, "iso_639_1") == chosen ? 2 : Str(l, "iso_639_1") == "en" ? 1 : 0)
                .ThenByDescending(l => l.TryGetProperty("vote_average", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0)
                .FirstOrDefault();
            if (best.ValueKind == JsonValueKind.Object) logo = Str(best, "file_path");
        }

        var cast = new List<Credit>();
        if (tv && root.TryGetProperty("created_by", out var cb) && cb.ValueKind == JsonValueKind.Array)
        {
            var c1 = cb.EnumerateArray().FirstOrDefault();
            if (c1.ValueKind == JsonValueKind.Object && Str(c1, "name") is { } cn) cast.Add(new Credit(cn, "Creator", Str(c1, "profile_path"), Id(c1)));
        }
        if (Obj(root, "credits", out var cs))
        {
            if (!tv && cs.TryGetProperty("crew", out var crew) && crew.ValueKind == JsonValueKind.Array)
            {
                var dir = crew.EnumerateArray().FirstOrDefault(x => Str(x, "job") == "Director");
                if (dir.ValueKind == JsonValueKind.Object && Str(dir, "name") is { } dn) cast.Add(new Credit(dn, "Director", Str(dir, "profile_path"), Id(dir)));
            }
            if (cs.TryGetProperty("cast", out var actors) && actors.ValueKind == JsonValueKind.Array)
                foreach (var a in actors.EnumerateArray().Take(12))
                    if (Str(a, "name") is { } an) cast.Add(new Credit(an, Str(a, "character") ?? "", Str(a, "profile_path"), Id(a)));
        }

        BoxSet? box = null;
        if (!tv && Obj(root, "belongs_to_collection", out var bc) && bc.TryGetProperty("id", out var bid) && bid.ValueKind == JsonValueKind.Number && Str(bc, "name") is { } bname)
            box = new BoxSet(bid.GetInt64(), bname, Str(bc, "backdrop_path"));

        var text = new Localised(Str(root, tv ? "name" : "title"), Str(root, "overview"), Str(root, "poster_path"), Str(root, "backdrop_path"),
            Str(root, tv ? "original_name" : "original_title"), Str(root, "original_language"));
        // TMDB's own genre id for Animation is 16 whatever the metadata language, and the film or show is originally Japanese
        var animation = root.TryGetProperty("genres", out var gl) && gl.ValueKind == JsonValueKind.Array && gl.EnumerateArray().Any(g => g.ValueKind == JsonValueKind.Object && g.TryGetProperty("id", out var gid) && gid.ValueKind == JsonValueKind.Number && gid.GetInt32() == 16);
        var anime = tv && animation && Str(root, "original_language") == "ja";
        return new Detail(runtime, cert, genres, Str(root, "tagline"), logo, imdb, cast, box, text is { Title: null, Overview: null, Poster: null, Backdrop: null, OriginalTitle: null, OriginalLanguage: null } ? null : text, anime);
    }

    /// <summary>
    /// English fills missing summaries and taglines, and titles that remain in their original language when another language was requested.
    /// </summary>
    public static Detail FillGaps(Detail chosen, Detail english, string lang = MetadataLanguage.Default)
    {
        static bool Blank(string? s) => string.IsNullOrWhiteSpace(s);
        var text = chosen.Text;
        if (Blank(text?.Overview) && !Blank(english.Text?.Overview)) text = (text ?? new Localised(null, null, null, null)) with { Overview = english.Text!.Overview };
        var language = MetadataLanguage.Short(lang);
        if (!MetadataLanguage.IsEnglish(lang) && !Blank(english.Text?.Title) &&
            !Blank(text?.Title) && !Blank(text?.OriginalTitle) &&
            string.Equals(text.Title, text.OriginalTitle, StringComparison.Ordinal) &&
            !string.Equals(text.OriginalLanguage, language, StringComparison.OrdinalIgnoreCase))
            text = text with { Title = english.Text!.Title };
        return chosen with { Tagline = Blank(chosen.Tagline) ? english.Tagline : chosen.Tagline, Text = text };
    }

    /// <summary>Episodes in the chosen language, with English names and summaries where TMDB has none.</summary>
    public static List<Ep> MergeEpisodes(IReadOnlyList<Ep> chosen, IReadOnlyList<Ep> english)
    {
        static bool Blank(string? s) => string.IsNullOrWhiteSpace(s);
        var en = english.ToDictionary(e => e.Number);
        return chosen.Select(e => en.TryGetValue(e.Number, out var fb)
            ? e with { Name = Blank(e.Name) ? fb.Name : e.Name, Overview = Blank(e.Overview) ? fb.Overview : e.Overview }
            : e).ToList();
    }

    /// <summary>A person from person/{id}. Null when the answer has no id or name.</summary>
    public static Person? ParsePerson(JsonElement root) =>
        Id(root) is { } id && Str(root, "name") is { } name
            ? new Person(id, name, Str(root, "biography"), Str(root, "birthday"), Str(root, "place_of_birth"))
            : null;

    /// <summary>Biography, birthday and birthplace of one person. Throws like any other request.</summary>
    public static async Task<Person?> PersonAsync(long id)
    {
        var lang = MetadataLanguage.Current;
        using var doc = await GetJson($"person/{id}", "", lang);
        var person = ParsePerson(doc.RootElement);
        if (person != null && string.IsNullOrWhiteSpace(person.Biography) && !MetadataLanguage.IsEnglish(lang))
        {
            // most people have no biography in most languages: English fills it in
            try { using var en = await GetJson($"person/{id}", "", MetadataLanguage.Default); person = person with { Biography = ParsePerson(en.RootElement)?.Biography }; }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
        }
        return person;
    }

    /// <summary>The US certificate if there is one, otherwise the first the list offers.</summary>
    static string? PickCertification(JsonElement results, Func<JsonElement, string?> read)
    {
        if (results.ValueKind != JsonValueKind.Array) return null;
        string? first = null;
        foreach (var e in results.EnumerateArray())
        {
            var c = read(e);
            if (c == null) continue;
            if (Str(e, "iso_3166_1") == "US") return c;
            first ??= c;
        }
        return first;
    }

    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    // ---- network ----

    /// <summary>The cheapest request that needs a valid key: the Welcome tour's Test button. Throws like any other request.</summary>
    public static async Task PingAsync() { using var _ = await GetJson("configuration", ""); }

    static async Task<JsonDocument> GetJson(string path, string query, string? lang = null)
    {
        var key = Config.TmdbKey ?? throw new InvalidOperationException("no TMDB key");
        var bearer = key.Length > 40; // v4 tokens are long JWTs, v3 keys are 32 chars
        var tail = path + "?language=" + (lang ?? MetadataLanguage.Current) + "&" + query + (bearer ? "" : "&api_key=" + key);
        for (int attempt = 0, switched = 0; ; attempt++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, Api + tail);
            if (bearer) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            HttpResponseMessage res;
            using var cts = new CancellationTokenSource(int.TryParse(Environment.GetEnvironmentVariable("LUMINA_TMDB_TIMEOUT_MS"), out var ms) ? ms : 30000);
            try { res = await Http.SendAsync(req, cts.Token); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && Environment.GetEnvironmentVariable("LUMINA_TMDB_API") == null && switched < Hosts.Length - 1)
            {
                _host = (_host + 1) % Hosts.Length; switched++; attempt--; continue;   // could not connect, or no answer in time: use the other host from now on
            }
            using var _ = res;
            if (res.StatusCode == HttpStatusCode.TooManyRequests && attempt == 0)
            {
                await Task.Delay(res.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(2));
                continue;
            }
            res.EnsureSuccessStatusCode(); // message holds the status only, never the url or key
            return await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync());
        }
    }

    /// <summary>One search result as the "Edit metadata" list shows it: the match to store, and the full release date for display.</summary>
    public record Candidate(Meta Meta, string? Date);

    public static List<Candidate> ParseMany(JsonElement root, bool tv, int max = 15)
    {
        var l = new List<Candidate>();
        if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return l;
        foreach (var r in results.EnumerateArray())
        {
            if (l.Count >= max) break;
            if (!r.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number) continue;
            var date = Str(r, tv ? "first_air_date" : "release_date");
            var meta = new Meta(
                tv ? "show" : "movie", id.GetInt64(), Str(r, tv ? "name" : "title") ?? "", Str(r, "overview"), Str(r, "poster_path"), Str(r, "backdrop_path"),
                r.TryGetProperty("vote_average", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0,
                date is { Length: >= 4 } && int.TryParse(date[..4], out var y) ? y : null);
            l.Add(new Candidate(meta, date));
        }
        return l;
    }

    /// <summary>Every match TMDB offers for a typed search, for the "Edit metadata" window.</summary>
    public static async Task<List<Candidate>> SearchMany(string kind, string query, int? year = null)
    {
        var tv = kind == "show";
        var q = "query=" + Uri.EscapeDataString(query);
        if (year is { } y) q += (tv ? "&first_air_date_year=" : "&year=") + y;
        using var doc = await GetJson(tv ? "search/tv" : "search/movie", q);
        return ParseMany(doc.RootElement, tv);
    }

    /// <summary>A small poster for the result list, kept in the art cache. Null when there is none or it cannot be fetched.</summary>
    public static async Task<string?> SmallPosterAsync(string? posterPath)
    {
        if (string.IsNullOrEmpty(posterPath)) return null;
        var dest = Db.ArtPath("/w92" + posterPath);
        try
        {
            if (!File.Exists(dest))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var bytes = await Http.GetByteArrayAsync(ImgBase + "w92" + posterPath);
                await File.WriteAllBytesAsync(dest + ".part", bytes);
                File.Move(dest + ".part", dest, true);
            }
            return dest;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException) { return null; }
    }

    public static async Task<Meta?> Search(string kind, string title, int? year, string? lang = null)
    {
        var tv = kind == "show";
        var q = "query=" + Uri.EscapeDataString(title);
        if (year is { } y) q += (tv ? "&first_air_date_year=" : "&year=") + y;
        using var doc = await GetJson(tv ? "search/tv" : "search/movie", q, lang);
        var hit = ParseFirstHit(doc.RootElement, tv);
        if (hit == null && year != null) return await Search(kind, title, null, lang); // wrong year in the filename
        return hit;
    }

    static async Task Download(string posterPath, string size)
    {
        var dest = Db.ArtPath(posterPath);
        if (File.Exists(dest)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        var bytes = await Http.GetByteArrayAsync(ImgBase + size + posterPath);
        await File.WriteAllBytesAsync(dest + ".part", bytes);
        File.Move(dest + ".part", dest, true);
    }

    /// <summary>
    /// Match every unmatched title, fetch season episode names, download missing posters.
    /// Returns an error message, or empty on success. Unmatched work stays queued for the next run.
    /// </summary>
    public static async Task<string> FillAsync(Action<string> report)
    {
        if (string.IsNullOrEmpty(Config.TmdbKey)) return "Add a TMDB key in Settings to get posters";
        var lang = MetadataLanguage.Current;
        try
        {
            // The language was changed since the details were fetched: ask for them again (matches, favourites, progress and what the user typed stay).
            if ((Db.KvGet("meta_language") ?? MetadataLanguage.Default) != lang) { Db.RequeueForLanguage(); Db.KvSet("meta_language", lang); }

            var pending = Db.PendingTitles();
            for (int i = 0; i < pending.Count; i++)
            {
                var (kind, title, year) = pending[i];
                report($"Matching {i + 1}/{pending.Count}: {title}");
                var (qt, qy) = Db.SearchTerms(kind, title, year);   // "Fix match" can point a title at a different TMDB search
                Db.SetMatch(kind, title, year, await Search(kind, qt, qy, lang));
            }

            // After a language change every season is fetched again, and the old rows stay until the new ones replace them (a failed fetch loses nothing).
            var episodesStale = Db.KvGet("episodes_stale") == "1";
            var seasons = episodesStale ? Db.AllSeasons() : Db.SeasonsNeedingEpisodes();
            var today = DateTime.UtcNow.ToString("yyyy-MM-dd");
            for (int i = 0; i < seasons.Count; i++)
            {
                report($"Episode names {i + 1}/{seasons.Count}");
                // A season TMDB does not list (its numbering differs from the files', common for anime) answers 404.
                // It used to end the whole pass, so posters and backdrops were never downloaded.
                // ponytail: such a season is asked for again on each scan; remember the 404 if that ever costs too much.
                try
                {
                    var path = $"tv/{seasons[i].Id}/season/{seasons[i].Season}";
                    using var doc = await GetJson(path, "", lang);
                    var eps = ParseSeason(doc.RootElement);
                    // episodes that have not aired have no summary in any language, so they do not call for the English request
                    if (!MetadataLanguage.IsEnglish(lang) && eps.Any(e => (string.IsNullOrWhiteSpace(e.Name) || string.IsNullOrWhiteSpace(e.Overview)) && (e.AirDate == null || string.CompareOrdinal(e.AirDate, today) <= 0)))
                    {
                        try { using var en = await GetJson(path, "", MetadataLanguage.Default); eps = MergeEpisodes(eps, ParseSeason(en.RootElement)); }
                        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }   // the chosen language alone is fine
                    }
                    Db.SetSeason(seasons[i].Id, seasons[i].Season, eps);
                }
                catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { }
            }
            if (episodesStale) Db.KvDelete("episodes_stale");

            var need = Db.NeedingDetail();
            for (int i = 0; i < need.Count; i++)
            {
                report($"Details {i + 1}/{need.Count}");
                var tv = need[i].Kind == "show";
                try
                {
                    var path = $"{(tv ? "tv" : "movie")}/{need[i].Id}";
                    using var doc = await GetJson(path,
                        "append_to_response=" + (tv ? "credits,images,content_ratings,external_ids" : "credits,images,release_dates") + "&include_image_language=" + MetadataLanguage.ImageLanguages(lang), lang);
                    var detail = ParseDetail(doc.RootElement, tv, lang);
                    var titleNeedsEnglish = !MetadataLanguage.IsEnglish(lang) && !string.IsNullOrWhiteSpace(detail.Text?.Title) &&
                        string.Equals(detail.Text.Title, detail.Text.OriginalTitle, StringComparison.Ordinal) &&
                        !string.Equals(detail.Text.OriginalLanguage, MetadataLanguage.Short(lang), StringComparison.OrdinalIgnoreCase);
                    // A title in its original language is correct when that is the selected language.
                    if (!MetadataLanguage.IsEnglish(lang) && (string.IsNullOrWhiteSpace(detail.Text?.Overview) || titleNeedsEnglish))
                    {
                        try { using var en = await GetJson(path, "", MetadataLanguage.Default); detail = FillGaps(detail, ParseDetail(en.RootElement, tv), lang); }
                        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }   // the chosen language alone is fine
                    }
                    Db.SetDetail(need[i].Kind, need[i].Id, detail);
                }
                catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { Db.SetDetail(need[i].Kind, need[i].Id, Detail.Empty); }   // nothing more to learn: stop asking
                catch (HttpRequestException) { }                                                                                                       // try again next scan
            }

            if (Omdb.Key != null)
            {
                var rate = Db.NeedingRatings();
                for (int i = 0; i < rate.Count; i++)
                {
                    report($"Scores {i + 1}/{rate.Count}");
                    try { Db.SetRatings(rate[i].Kind, rate[i].Id, await Omdb.FetchAsync(rate[i].ImdbId)); }
                    catch (HttpRequestException) { }
                    catch (System.Text.Json.JsonException) { }
                }
            }

            var posters = Db.PosterPaths().Where(p => !File.Exists(Db.ArtPath(p))).ToList();
            for (int i = 0; i < posters.Count; i++)
            {
                report($"Posters {i + 1}/{posters.Count}");
                try { await Download(posters[i], "w342"); }
                catch (HttpRequestException) { } // one dead poster must not stop the rest
            }
            var backdrops = Db.BackdropPaths().Where(p => !File.Exists(Db.ArtPath(p))).ToList();
            for (int i = 0; i < backdrops.Count; i++)
            {
                report($"Backdrops {i + 1}/{backdrops.Count}");
                try { await Download(backdrops[i], "w780"); }
                catch (HttpRequestException) { }
            }
            foreach (var (paths, size, what) in new[] { (Db.LogoPaths(), "w500", "Logos"), (Db.StillPaths(), "w300", "Episode pictures"), (Db.CastPhotoPaths(), "w185", "Cast photos") })
            {
                var missing = paths.Where(p => !File.Exists(Db.ArtPath(p))).ToList();
                for (int i = 0; i < missing.Count; i++)
                {
                    report($"{what} {i + 1}/{missing.Count}");
                    try { await Download(missing[i], size); }
                    catch (HttpRequestException) { }
                }
            }
            Db.TrimArt(ArtLimitBytes);
            return "";
        }
        catch (HttpRequestException e) { return Problem(e); }
        catch (TaskCanceledException) { return "TMDB timed out"; }
    }

    /// <summary>
    /// What went wrong, in words a person can act on. .NET's own text ("Response status code does not indicate success:
    /// 401 (Unauthorized)") reached the status bar before, and people could not tell their key was the problem.
    /// </summary>
    public static string Problem(HttpRequestException e) => e.StatusCode switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "TMDB did not accept your key. Check it in Settings, Accounts",
        HttpStatusCode.TooManyRequests => "TMDB is busy right now. Try again in a minute",
        { } code => $"TMDB answered with error {(int)code}. Try again later",
        null => "Could not reach TMDB. Check your connection",
    };
}
