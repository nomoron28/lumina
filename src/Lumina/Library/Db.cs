using System.IO;
using Lumina.Metadata;
using Microsoft.Data.Sqlite;

namespace Lumina.Library;

public record Found(string Path, long Size, long Mtime, Parsed P);

/// <summary>A TMDB match for a movie or show. Kind is movie or show.</summary>
public record Meta(string Kind, long TmdbId, string Title, string? Overview, string? PosterPath, string? BackdropPath, double Rating, int? Year);

public record Ep(int Number, string Name, string? Overview, string? StillPath, string? AirDate = null, int? Runtime = null, double? Rating = null);

/// <summary>One library file that has a TMDB id, with its local watch state, for Trakt sync.</summary>
public record LocalRow(long Id, string Kind, long TmdbId, int? Season, int? Episode, double Position, bool Watched, long PlayedAt, double? Duration, long? UnwatchedAt = null);

public class MediaItem
{
    public long Id { get; init; }
    public string Path { get; init; } = "";
    public string Kind { get; init; } = "movie";
    public string Title { get; init; } = "";
    public int? Year { get; init; }
    public int? Season { get; init; }
    public int? Episode { get; init; }
    public double Position { get; init; }
    public double? Duration { get; init; }
    public bool Watched { get; init; }
    public string? Poster { get; init; }
    public string? Overview { get; init; }
    public double? Rating { get; init; }
    public string? EpisodeName { get; init; }
    public long TmdbId { get; init; }
    public string? Backdrop { get; init; }
    public string? EpisodeOverview { get; init; }
    /// <summary>TMDB episode picture on disk, air date (yyyy-MM-dd), runtime in minutes and score, when known.</summary>
    public string? Still { get; init; }
    public string? AirDate { get; init; }
    public int? EpRuntime { get; init; }
    public double? EpRating { get; init; }
    /// <summary>Genre names of the title from TMDB (separated by | in the database).</summary>
    public IReadOnlyList<string> Genres { get; init; } = Array.Empty<string>();
    /// <summary>File size in bytes.</summary>
    public long Size { get; init; }
    public int? MetaYear { get; init; }
    public long AddedAt { get; init; }
    public long PlayedAt { get; init; }
    /// <summary>The title and year as parsed from the file name, before TMDB renamed it. Rematching works from these.</summary>
    public string FileTitle { get; init; } = "";
    /// <summary>The user typed this title over TMDB's, so TMDB's logo (an image of the old title) must not stand in for it.</summary>
    public bool TitleEdited { get; init; }

    public override string ToString() => RowTitle;   // screen readers announce an episode row by this
    public int? FileYear { get; init; }
    public string EpisodeNumber => Episode?.ToString() ?? "";
    public string EpisodeTitle => EpisodeName ?? System.IO.Path.GetFileNameWithoutExtension(Path);

    /// <summary>The episode that follows this one in the same show, or null at the end of the list or for movies.</summary>
    public static MediaItem? NextEpisode(IEnumerable<MediaItem> all, MediaItem cur) => Neighbour(all, cur, 1);

    /// <summary>The episode before this one, or null at the start of the list or for movies.</summary>
    public static MediaItem? PreviousEpisode(IEnumerable<MediaItem> all, MediaItem cur) => Neighbour(all, cur, -1);

    static MediaItem? Neighbour(IEnumerable<MediaItem> all, MediaItem cur, int dir)
    {
        if (cur.Kind != "show") return null;
        bool Same(MediaItem m) => m.Kind == "show" && (cur.TmdbId > 0 ? m.TmdbId == cur.TmdbId : string.Equals(m.Title, cur.Title, StringComparison.OrdinalIgnoreCase));
        var later = all.Where(m => m.Id != cur.Id && Same(m))
            .Where(m => (m.Season ?? 0, m.Episode ?? 0).CompareTo((cur.Season ?? 0, cur.Episode ?? 0)) * dir > 0);
        return dir > 0
            ? later.OrderBy(m => m.Season ?? 0).ThenBy(m => m.Episode ?? 0).FirstOrDefault()
            : later.OrderByDescending(m => m.Season ?? 0).ThenByDescending(m => m.Episode ?? 0).FirstOrDefault();
    }

    public string SeasonLabel => Season is { } s ? (s == 0 ? "Specials" : $"Season {s}") : "Episodes";
    public string RowTitle => $"{Episode}. {EpisodeName ?? System.IO.Path.GetFileNameWithoutExtension(Path)}";
    public string WatchedMark => Watched ? "Watched" : "";
    public bool CanResume => !Watched && Position > 5;
    /// <summary>Never started and not watched: the card gets the accent corner.</summary>
    public bool IsFresh => !Watched && Position <= 5;
    public string PlayText => CanResume ? "Resume " + Clock(Position) : "Play";

    public static string Clock(double sec)
    {
        var t = TimeSpan.FromSeconds(sec);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    public string Sub => Kind == "show"
        ? $"S{Season:00}E{Episode:00}" + (EpisodeName is { Length: > 0 } n ? " · " + n : "")
        : Year?.ToString() ?? "";
    public double Percent => !Watched && Duration > 0 ? Math.Min(100, Position / Duration.Value * 100) : 0;
}

/// <summary>All SQLite access. One short-lived connection per call keeps it thread-safe.</summary>
public static class Db
{
    // LUMINA_DB lets tests point at a throwaway file.
    static string DbFile => Environment.GetEnvironmentVariable("LUMINA_DB") ?? System.IO.Path.Combine(
        Lumina.Windows.AppPaths.Data, "lumina.db");

    static SqliteConnection Open()
    {
        var c = new SqliteConnection("Data Source=" + DbFile);
        c.Open();
        return c;
    }

    static SqliteCommand Cmd(SqliteConnection c, string sql, params (string, object?)[] p)
    {
        var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (k, v) in p) cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);
        return cmd;
    }

    public static void Init()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(DbFile)!);
        using var c = Open();
        Cmd(c, """
            CREATE TABLE IF NOT EXISTS roots(id INTEGER PRIMARY KEY, path TEXT UNIQUE NOT NULL);
            CREATE TABLE IF NOT EXISTS media(
              id INTEGER PRIMARY KEY, path TEXT UNIQUE NOT NULL, kind TEXT NOT NULL, title TEXT NOT NULL,
              year INTEGER, season INTEGER, episode INTEGER, tmdb_id INTEGER, duration_sec REAL,
              size INTEGER NOT NULL, mtime INTEGER NOT NULL, added_at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS watch(
              media_id INTEGER PRIMARY KEY REFERENCES media(id) ON DELETE CASCADE,
              position_sec REAL NOT NULL, watched INTEGER NOT NULL, played_at INTEGER NOT NULL, trakt_synced_at INTEGER);
            CREATE TABLE IF NOT EXISTS kv(key TEXT PRIMARY KEY, value TEXT);
            CREATE TABLE IF NOT EXISTS meta(
              kind TEXT NOT NULL, tmdb_id INTEGER NOT NULL, title TEXT NOT NULL, overview TEXT,
              poster_path TEXT, backdrop_path TEXT, rating REAL, year INTEGER, PRIMARY KEY(kind, tmdb_id));
            CREATE TABLE IF NOT EXISTS ep(
              tmdb_id INTEGER NOT NULL, season INTEGER NOT NULL, episode INTEGER NOT NULL,
              name TEXT, overview TEXT, still_path TEXT, PRIMARY KEY(tmdb_id, season, episode));
            """).ExecuteNonQuery();
        Migrate(Migrations);
    }

    /// <summary>
    /// Schema changes after the v1 tables above. Each entry is one SQL script; entry i takes the database to version i+2.
    /// Only ever append. Never edit or reorder a released entry.
    /// </summary>
    public static readonly IReadOnlyList<string> Migrations = new List<string>
    {
        // v2: saved playlists
        """
        CREATE TABLE playlists(id INTEGER PRIMARY KEY, name TEXT UNIQUE NOT NULL COLLATE NOCASE, created_at INTEGER NOT NULL);
        CREATE TABLE playlist_items(
          playlist_id INTEGER NOT NULL REFERENCES playlists(id) ON DELETE CASCADE, pos INTEGER NOT NULL,
          path TEXT NOT NULL, title TEXT NOT NULL, PRIMARY KEY(playlist_id, pos));
        """,
        // v3: files the user hid from the library, and when something was marked unwatched (so a Trakt pull cannot undo it)
        """
        CREATE TABLE hidden(path TEXT PRIMARY KEY);
        ALTER TABLE watch ADD COLUMN unwatched_at INTEGER;
        """,
        // v4: runtime, certificate, genres, logo, IMDb id and scores on a title; air date, runtime and score on an episode; the cast and crew row; favourites
        """
        ALTER TABLE meta ADD COLUMN runtime INTEGER;
        ALTER TABLE meta ADD COLUMN certification TEXT;
        ALTER TABLE meta ADD COLUMN genres TEXT;
        ALTER TABLE meta ADD COLUMN tagline TEXT;
        ALTER TABLE meta ADD COLUMN logo_path TEXT;
        ALTER TABLE meta ADD COLUMN imdb_id TEXT;
        ALTER TABLE meta ADD COLUMN ratings TEXT;
        ALTER TABLE meta ADD COLUMN detail_at INTEGER;
        ALTER TABLE ep ADD COLUMN air_date TEXT;
        ALTER TABLE ep ADD COLUMN runtime INTEGER;
        ALTER TABLE ep ADD COLUMN rating REAL;
        CREATE TABLE credits(
          kind TEXT NOT NULL, tmdb_id INTEGER NOT NULL, pos INTEGER NOT NULL, person TEXT NOT NULL, role TEXT, photo_path TEXT,
          PRIMARY KEY(kind, tmdb_id, pos));
        CREATE TABLE favourite(kind TEXT NOT NULL, tmdb_id INTEGER NOT NULL, added_at INTEGER NOT NULL, PRIMARY KEY(kind, tmdb_id));
        """,
        // v5: bookmarks, named places in a file the user marked while watching
        """
        CREATE TABLE bookmarks(id INTEGER PRIMARY KEY, path TEXT NOT NULL, position_sec REAL NOT NULL, label TEXT NOT NULL, created_at INTEGER NOT NULL);
        CREATE INDEX bookmarks_path ON bookmarks(path);
        """,
        // v6: the user's own "this is a TV show / a movie" for a folder or a file, kept across rescans
        """
        CREATE TABLE kind_override(path TEXT PRIMARY KEY COLLATE NOCASE, kind TEXT NOT NULL);
        """,
        // v7: episodes the user moved into another show and season (specials filed as a show of their own, issue #16)
        """
        CREATE TABLE show_override(path TEXT PRIMARY KEY COLLATE NOCASE, title TEXT NOT NULL, year INTEGER, season INTEGER NOT NULL);
        """,
        // v8: the user's own collections of films and shows (issue #16); a title is held by Collections.Ref
        """
        CREATE TABLE collections(id INTEGER PRIMARY KEY, name TEXT UNIQUE NOT NULL COLLATE NOCASE, created_at INTEGER NOT NULL);
        CREATE TABLE collection_items(
          collection_id INTEGER NOT NULL REFERENCES collections(id) ON DELETE CASCADE, ref TEXT NOT NULL COLLATE NOCASE, added_at INTEGER NOT NULL,
          PRIMARY KEY(collection_id, ref));
        """,
        // v9: where the intro, recap and credits are, marked by the user for a file and for its season (see SkipMarks)
        """
        CREATE TABLE skip_marks(scope TEXT NOT NULL COLLATE NOCASE, kind TEXT NOT NULL, start REAL, end_at REAL, PRIMARY KEY(scope, kind));
        """,
        // v10: the TMDB box set a film belongs to, and the box sets the user hid. Films already matched ask TMDB for their details once more to learn their box set.
        """
        ALTER TABLE meta ADD COLUMN collection_id INTEGER;
        CREATE TABLE tmdb_collections(id INTEGER PRIMARY KEY, name TEXT NOT NULL, backdrop_path TEXT, hidden INTEGER NOT NULL DEFAULT 0);
        UPDATE meta SET detail_at=NULL WHERE kind='movie';
        """,
        // v11: TMDB's id for each person on a cast row (the cast page lists their titles in your library) and what TMDB says about a person.
        // Every title asks TMDB for its details once more to learn its people's ids.
        """
        ALTER TABLE credits ADD COLUMN person_id INTEGER;
        CREATE TABLE person(id INTEGER PRIMARY KEY, name TEXT NOT NULL, biography TEXT, birthday TEXT, birthplace TEXT, fetched_at INTEGER);
        UPDATE meta SET detail_at=NULL;
        """,
        // v12: what the user typed over TMDB's answer for a title (see MetaOverride), found by the same names a collection uses for a title
        """
        CREATE TABLE meta_override(ref TEXT PRIMARY KEY COLLATE NOCASE, title TEXT, year INTEGER, overview TEXT, genres TEXT, poster TEXT, backdrop TEXT);
        """,
        // v13: smart playlists, worked out again from their rules (JSON, see SmartRules) each time they are opened
        """
        CREATE TABLE smart_playlists(id INTEGER PRIMARY KEY, name TEXT UNIQUE NOT NULL COLLATE NOCASE, rules TEXT NOT NULL, created_at INTEGER NOT NULL);
        """,
        // v14: shows already in the library ask TMDB for their details once more, to learn which of them are anime (see SetAnime)
        """
        UPDATE meta SET detail_at=NULL WHERE kind='show';
        """,
        // v15: Jellyfin and Emby servers. Their titles are media rows too (server_id set, path like jellyfin://<server>/<item>), so everything that lists the library sees them
        """
        CREATE TABLE servers(id TEXT PRIMARY KEY, kind TEXT NOT NULL, name TEXT NOT NULL, address TEXT NOT NULL, user_id TEXT NOT NULL, user_name TEXT NOT NULL, added_at INTEGER NOT NULL);
        ALTER TABLE media ADD COLUMN server_id TEXT;
        """,
    };

    // ---- media servers (Jellyfin, Emby) ----

    public sealed record ServerRow(string Id, string Kind, string Name, string Address, string UserId, string UserName);

    public static void SaveServer(ServerRow s)
    {
        using var c = Open();
        Cmd(c, "INSERT INTO servers(id,kind,name,address,user_id,user_name,added_at) VALUES(@i,@k,@n,@a,@u,@un,@t) ON CONFLICT(id) DO UPDATE SET kind=@k,name=@n,address=@a,user_id=@u,user_name=@un",
            ("@i", s.Id), ("@k", s.Kind), ("@n", s.Name), ("@a", s.Address), ("@u", s.UserId), ("@un", s.UserName), ("@t", DateTimeOffset.UtcNow.ToUnixTimeSeconds())).ExecuteNonQuery();
    }

    public static List<ServerRow> Servers()
    {
        var list = new List<ServerRow>();
        using var c = Open();
        using var r = Cmd(c, "SELECT id,kind,name,address,user_id,user_name FROM servers ORDER BY name COLLATE NOCASE").ExecuteReader();
        while (r.Read()) list.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)));
        return list;
    }

    /// <summary>Forget a server and every title it brought, with its watch state here. Nothing changes on the server.</summary>
    public static void RemoveServer(string id)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Cmd(c, "DELETE FROM watch WHERE media_id IN (SELECT id FROM media WHERE server_id=@i)", ("@i", id)).ExecuteNonQuery();
        Cmd(c, "DELETE FROM media WHERE server_id=@i", ("@i", id)).ExecuteNonQuery();
        Cmd(c, "DELETE FROM servers WHERE id=@i", ("@i", id)).ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>
    /// Make a server's rows match what it holds now: new titles added, changed ones updated, the ones it no longer has removed.
    /// Watch state comes across when the server's is newer than ours (or we have none). The path is the stable name (see ServerItemPath), never a stream address or a token.
    /// </summary>
    public static void SyncServerItems(string serverId, IReadOnlyList<Lumina.Network.ServerItem> items)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var stale = new Dictionary<string, long>();
        using (var r = Cmd(c, "SELECT path,id FROM media WHERE server_id=@i", ("@i", serverId)).ExecuteReader())
            while (r.Read()) stale[r.GetString(0)] = r.GetInt64(1);
        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var r = Cmd(c, "SELECT path FROM hidden").ExecuteReader())
            while (r.Read()) hidden.Add(r.GetString(0));
        foreach (var it in items)
        {
            if (hidden.Contains(it.Path)) continue;   // stays in "stale", so a row for it is removed below
            stale.Remove(it.Path);
            Cmd(c, """
                INSERT INTO media(path,kind,title,year,season,episode,duration_sec,size,mtime,added_at,server_id) VALUES(@p,@k,@t,@y,@s,@e,@d,@size,0,@now,@sv)
                ON CONFLICT(path) DO UPDATE SET tmdb_id=CASE WHEN title<>@t OR kind<>@k THEN NULL ELSE tmdb_id END,kind=@k,title=@t,year=@y,season=@s,episode=@e,duration_sec=@d,size=@size,server_id=@sv
                """, ("@p", it.Path), ("@k", it.Kind), ("@t", it.Title), ("@y", it.Year), ("@s", it.Season), ("@e", it.Episode), ("@d", it.Duration), ("@size", it.Size), ("@now", now), ("@sv", serverId)).ExecuteNonQuery();
            if (it.Position <= 0 && !it.Watched) continue;
            var id = Convert.ToInt64(Cmd(c, "SELECT id FROM media WHERE path=@p", ("@p", it.Path)).ExecuteScalar());
            var ours = Cmd(c, "SELECT played_at FROM watch WHERE media_id=@i", ("@i", id)).ExecuteScalar();
            if (ours != null && Convert.ToInt64(ours) >= it.PlayedAt) continue;
            Cmd(c, "INSERT INTO watch(media_id,position_sec,watched,played_at) VALUES(@i,@pos,@w,@at) ON CONFLICT(media_id) DO UPDATE SET position_sec=@pos,watched=@w,played_at=@at",
                ("@i", id), ("@pos", it.Position), ("@w", it.Watched ? 1 : 0), ("@at", it.PlayedAt)).ExecuteNonQuery();
        }
        foreach (var id in stale.Values)
        {
            Cmd(c, "DELETE FROM watch WHERE media_id=@i", ("@i", id)).ExecuteNonQuery();
            Cmd(c, "DELETE FROM media WHERE id=@i", ("@i", id)).ExecuteNonQuery();
        }
        tx.Commit();
    }

    public static int ServerItemCount(string serverId)
    {
        using var c = Open();
        return Convert.ToInt32(Cmd(c, "SELECT COUNT(*) FROM media WHERE server_id=@i", ("@i", serverId)).ExecuteScalar());
    }

    public static List<SkipMark> Marks(string scope)
    {
        var list = new List<SkipMark>();
        using var c = Open();
        using var r = Cmd(c, "SELECT kind, start, end_at FROM skip_marks WHERE scope=@s", ("@s", scope)).ExecuteReader();
        while (r.Read()) list.Add(new SkipMark(r.GetString(0), r.IsDBNull(1) ? null : r.GetDouble(1), r.IsDBNull(2) ? null : r.GetDouble(2)));
        return list;
    }

    /// <summary>Sets one edge ("start" or "end") of a kind's mark. A start after the saved end (or an end before the start) clears the other edge.</summary>
    public static void SetMark(string scope, string kind, string edge, double t)
    {
        if (!SkipMarks.Kinds.Contains(kind) || edge is not ("start" or "end")) throw new ArgumentException("unknown mark " + kind + " " + edge);
        using var c = Open();
        Cmd(c, edge == "start"
            ? "INSERT INTO skip_marks(scope,kind,start) VALUES(@s,@k,@t) ON CONFLICT(scope,kind) DO UPDATE SET start=@t, end_at=CASE WHEN end_at>@t THEN end_at END"
            : "INSERT INTO skip_marks(scope,kind,end_at) VALUES(@s,@k,@t) ON CONFLICT(scope,kind) DO UPDATE SET end_at=@t, start=CASE WHEN start<@t THEN start END",
            ("@s", scope), ("@k", kind), ("@t", t)).ExecuteNonQuery();
    }

    public static void ClearMarks(IEnumerable<string> scopes)
    {
        using var c = Open();
        foreach (var s in scopes) Cmd(c, "DELETE FROM skip_marks WHERE scope=@s", ("@s", s)).ExecuteNonQuery();
    }

    public static List<Collection> Collections()
    {
        var list = new List<Collection>();
        using var c = Open();
        using (var r = Cmd(c, "SELECT id, name FROM collections ORDER BY name COLLATE NOCASE").ExecuteReader())
            while (r.Read()) list.Add(new Collection(r.GetInt64(0), r.GetString(1), new List<string>()));
        using (var r = Cmd(c, "SELECT collection_id, ref FROM collection_items ORDER BY added_at").ExecuteReader())
            while (r.Read()) list.FirstOrDefault(x => x.Id == r.GetInt64(0))?.Refs.Add(r.GetString(1));
        return list;
    }

    /// <summary>
    /// The box sets TMDB says the matched films belong to, as collections with a negative id (minus the TMDB id) so they never clash with the user's own.
    /// A film is held by its TMDB id, the same way <see cref="Collections.Ref"/> names it. Hidden box sets are left out unless asked for.
    /// </summary>
    public static List<Collection> BoxSets(bool includeHidden = false)
    {
        var list = new List<Collection>();
        using var c = Open();
        using (var r = Cmd(c, "SELECT id, name FROM tmdb_collections WHERE hidden=0 OR @all=1 ORDER BY name COLLATE NOCASE", ("@all", includeHidden ? 1 : 0)).ExecuteReader())
            while (r.Read()) list.Add(new Collection(-r.GetInt64(0), r.GetString(1), new List<string>()));
        using (var r = Cmd(c, "SELECT collection_id, tmdb_id FROM meta WHERE kind='movie' AND collection_id IS NOT NULL ORDER BY tmdb_id").ExecuteReader())
            while (r.Read()) list.FirstOrDefault(x => x.Id == -r.GetInt64(0))?.Refs.Add($"movie:tmdb:{r.GetInt64(1)}");
        return list;
    }

    /// <summary>Hide a box set from Home and the lists (it can be brought back from Settings).</summary>
    public static void HideBoxSet(long id)
    {
        using var c = Open();
        Cmd(c, "UPDATE tmdb_collections SET hidden=1 WHERE id=@i", ("@i", Math.Abs(id))).ExecuteNonQuery();
    }

    /// <summary>Bring every hidden box set back. Returns how many there were.</summary>
    public static int UnhideBoxSets()
    {
        using var c = Open();
        return Cmd(c, "UPDATE tmdb_collections SET hidden=0 WHERE hidden=1").ExecuteNonQuery();
    }

    /// <summary>A new collection, or the existing one of that name (names are unique, ignoring case).</summary>
    public static long CreateCollection(string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("A collection needs a name.");
        using var c = Open();
        Cmd(c, "INSERT OR IGNORE INTO collections(name, created_at) VALUES(@n, @t)", ("@n", name), ("@t", DateTimeOffset.UtcNow.ToUnixTimeSeconds())).ExecuteNonQuery();
        return (long)Cmd(c, "SELECT id FROM collections WHERE name=@n", ("@n", name)).ExecuteScalar()!;
    }

    public static void RenameCollection(long id, string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("A collection needs a name.");
        using var c = Open();
        try { Cmd(c, "UPDATE collections SET name=@n WHERE id=@i", ("@n", name), ("@i", id)).ExecuteNonQuery(); }
        catch (Microsoft.Data.Sqlite.SqliteException e) when (e.SqliteErrorCode == 19) { throw new ArgumentException($"There is already a collection called {name}."); }
    }

    public static void DeleteCollection(long id)
    {
        using var c = Open();
        Cmd(c, "DELETE FROM collection_items WHERE collection_id=@i", ("@i", id)).ExecuteNonQuery();
        Cmd(c, "DELETE FROM collections WHERE id=@i", ("@i", id)).ExecuteNonQuery();
    }

    public static void AddToCollection(long id, string reference)
    {
        using var c = Open();
        Cmd(c, "INSERT OR IGNORE INTO collection_items(collection_id, ref, added_at) VALUES(@i, @r, @t)", ("@i", id), ("@r", reference), ("@t", DateTimeOffset.UtcNow.ToUnixTimeSeconds())).ExecuteNonQuery();
    }

    public static void RemoveFromCollection(long id, IEnumerable<string> references)
    {
        using var c = Open();
        foreach (var r in references) Cmd(c, "DELETE FROM collection_items WHERE collection_id=@i AND ref=@r", ("@i", id), ("@r", r)).ExecuteNonQuery();
    }

    public const string VersionKey = "schema_version";

    /// <summary>Current schema version (1 for a database made before versioning existed).</summary>
    public static int SchemaVersion() => int.TryParse(KvGet(VersionKey), out var v) ? v : 1;

    /// <summary>
    /// Apply pending steps, each in its own transaction, so a failing step leaves the previous version intact.
    /// A copy of the file is kept as lumina.db.bak-v{from} before the first step runs.
    /// </summary>
    public static void Migrate(IReadOnlyList<string> steps)
    {
        var from = SchemaVersion();
        if (from >= steps.Count + 1) return;
        var backup = DbFile + ".bak-v" + from;
        if (!File.Exists(backup))
        {
            SqliteConnection.ClearAllPools(); // release the file so the copy is complete
            File.Copy(DbFile, backup);
        }
        for (var v = from; v < steps.Count + 1; v++)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            var cmd = Cmd(c, steps[v - 1]);
            cmd.Transaction = tx;
            cmd.ExecuteNonQuery();
            var set = Cmd(c, "INSERT OR REPLACE INTO kv(key,value) VALUES(@k,@v)", ("@k", VersionKey), ("@v", (v + 1).ToString()));
            set.Transaction = tx;
            set.ExecuteNonQuery();
            tx.Commit();
        }
    }

    public static List<string> Roots()
    {
        using var c = Open();
        using var r = Cmd(c, "SELECT path FROM roots ORDER BY path").ExecuteReader();
        var l = new List<string>();
        while (r.Read()) l.Add(r.GetString(0));
        return l;
    }

    public static void AddRoot(string path)
    {
        using var c = Open();
        Cmd(c, "INSERT OR IGNORE INTO roots(path) VALUES(@p)", ("@p", path)).ExecuteNonQuery();
    }

    /// <summary>Folder prefix with a trailing separator, so a root named Movies does not also match Movies2.</summary>
    public static string Prefix(string root) =>
        root.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;

    /// <summary>Remove a library folder and the entries (and watch state) found only under it. Returns entries removed.</summary>
    public static int RemoveRoot(string root)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Cmd(c, "DELETE FROM roots WHERE path=@p", ("@p", root)).ExecuteNonQuery();
        var others = new List<string>();
        using (var r = Cmd(c, "SELECT path FROM roots").ExecuteReader())
            while (r.Read()) others.Add(Prefix(r.GetString(0)));

        var doomed = new List<long>();
        using (var r = Cmd(c, "SELECT id,path FROM media WHERE substr(path,1,length(@r))=@r", ("@r", Prefix(root))).ExecuteReader())
            while (r.Read())
                // A file that also sits under another remaining folder stays in the library.
                if (!others.Any(o => r.GetString(1).StartsWith(o, StringComparison.OrdinalIgnoreCase))) doomed.Add(r.GetInt64(0));

        foreach (var id in doomed)
        {
            Cmd(c, "DELETE FROM watch WHERE media_id=@i", ("@i", id)).ExecuteNonQuery();
            Cmd(c, "DELETE FROM media WHERE id=@i", ("@i", id)).ExecuteNonQuery();
        }
        tx.Commit();
        return doomed.Count;
    }

    /// <summary>Make media rows under root match found; rows with unchanged size and mtime are untouched. Returns rows added or changed.</summary>
    public static int SyncRoot(string root, List<Found> found, bool reparse = false)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var have = new Dictionary<string, (long id, long size, long mtime)>();
        using (var r = Cmd(c, "SELECT id,path,size,mtime FROM media WHERE substr(path,1,length(@r))=@r", ("@r", Prefix(root))).ExecuteReader())
            while (r.Read()) have[r.GetString(1)] = (r.GetInt64(0), r.GetInt64(2), r.GetInt64(3));

        int touched = 0;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var r = Cmd(c, "SELECT path FROM hidden").ExecuteReader())
            while (r.Read()) hidden.Add(r.GetString(0));
        foreach (var f in found)
        {
            if (hidden.Contains(f.Path)) continue;   // "have" keeps it, so a stale row for it is cleaned up below
            if (have.Remove(f.Path, out var old) && !reparse && old.size == f.Size && old.mtime == f.Mtime) continue;
            touched++;
            Cmd(c, """
                INSERT INTO media(path,kind,title,year,season,episode,size,mtime,added_at)
                VALUES(@path,@k,@t,@y,@s,@e,@size,@m,@now)
                ON CONFLICT(path) DO UPDATE SET tmdb_id=CASE WHEN title<>@t OR kind<>@k THEN NULL ELSE tmdb_id END,kind=@k,title=@t,year=@y,season=@s,episode=@e,size=@size,mtime=@m
                """,
                ("@path", f.Path), ("@k", f.P.Kind), ("@t", f.P.Title), ("@y", f.P.Year), ("@s", f.P.Season),
                ("@e", f.P.Episode), ("@size", f.Size), ("@m", f.Mtime), ("@now", now)).ExecuteNonQuery();
        }
        // Whatever is left was not found on disk any more.
        foreach (var gone in have.Values)
        {
            Cmd(c, "DELETE FROM watch WHERE media_id=@i", ("@i", gone.id)).ExecuteNonQuery();
            Cmd(c, "DELETE FROM media WHERE id=@i", ("@i", gone.id)).ExecuteNonQuery();
        }
        tx.Commit();
        return touched;
    }

    public static List<MediaItem> List()
    {
        using var c = Open();
        var overrides = LoadOverrides(c);   // before the reader below: one command at a time on the connection
        using var r = Cmd(c, """
            SELECT m.id,m.path,m.kind,COALESCE(t.title,m.title),m.year,m.season,m.episode,m.duration_sec,
                   COALESCE(w.position_sec,0),COALESCE(w.watched,0),t.poster_path,t.overview,t.rating,e.name,COALESCE(m.tmdb_id,0),t.backdrop_path,e.overview,t.year,m.added_at,COALESCE(w.played_at,0),m.title,m.year,e.still_path,e.air_date,e.runtime,e.rating,t.genres,m.size
            FROM media m
            LEFT JOIN watch w ON w.media_id=m.id
            LEFT JOIN meta t ON t.kind=m.kind AND t.tmdb_id=m.tmdb_id
            LEFT JOIN ep e ON e.tmdb_id=m.tmdb_id AND e.season=m.season AND e.episode=m.episode
            ORDER BY m.kind, lower(m.title), m.season, m.episode
            """).ExecuteReader();
        var l = new List<MediaItem>();
        while (r.Read())
        {
            var ov = overrides.Count == 0 ? null : Overrides.LookupKeys(r.GetString(2), r.GetInt64(14), r.GetString(1), r.GetString(20)).Select(k => overrides.GetValueOrDefault(k)).FirstOrDefault(o => o != null);
            l.Add(new MediaItem
            {
                Id = r.GetInt64(0), Path = r.GetString(1), Kind = r.GetString(2), Title = ov?.Title ?? r.GetString(3),
                TitleEdited = ov?.Title != null,
                Year = ov?.Year ?? (r.IsDBNull(4) ? null : r.GetInt32(4)), Season = r.IsDBNull(5) ? null : r.GetInt32(5),
                Episode = r.IsDBNull(6) ? null : r.GetInt32(6), Duration = r.IsDBNull(7) ? null : r.GetDouble(7),
                Position = r.GetDouble(8), Watched = r.GetInt32(9) != 0,
                Poster = UserArtFile(ov?.Poster) ?? (r.IsDBNull(10) ? null : PosterFile(r.GetString(10))),
                Overview = ov?.Overview ?? (r.IsDBNull(11) ? null : r.GetString(11)),
                Rating = r.IsDBNull(12) ? null : r.GetDouble(12),
                EpisodeName = r.IsDBNull(13) ? null : r.GetString(13),
                TmdbId = r.GetInt64(14),
                Backdrop = UserArtFile(ov?.Backdrop) ?? (r.IsDBNull(15) ? null : PosterFile(r.GetString(15))),
                EpisodeOverview = r.IsDBNull(16) ? null : r.GetString(16),
                MetaYear = ov?.Year ?? (r.IsDBNull(17) ? null : r.GetInt32(17)),
                AddedAt = r.GetInt64(18),
                PlayedAt = r.GetInt64(19),
                FileTitle = r.GetString(20),
                FileYear = r.IsDBNull(21) ? null : r.GetInt32(21),
                Still = r.IsDBNull(22) ? null : PosterFile(r.GetString(22)),
                AirDate = r.IsDBNull(23) ? null : r.GetString(23),
                EpRuntime = r.IsDBNull(24) ? null : r.GetInt32(24),
                EpRating = r.IsDBNull(25) ? null : r.GetDouble(25),
                Genres = ov?.Genres ?? (r.IsDBNull(26) ? Array.Empty<string>() : r.GetString(26).Split('|', StringSplitOptions.RemoveEmptyEntries)),
                Size = r.GetInt64(27),
            });
        }
        return l;
    }

    // ---- the user's own details for a title (migration v12)

    static Dictionary<string, MetaOverride> LoadOverrides(SqliteConnection c)
    {
        var d = new Dictionary<string, MetaOverride>(StringComparer.OrdinalIgnoreCase);
        using var r = Cmd(c, "SELECT ref,title,year,overview,genres,poster,backdrop FROM meta_override").ExecuteReader();
        string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        while (r.Read())
            d[r.GetString(0)] = new MetaOverride(S(1), r.IsDBNull(2) ? null : r.GetInt32(2), S(3), S(4)?.Split('|', StringSplitOptions.RemoveEmptyEntries), S(5), S(6));
        return d;
    }

    /// <summary>The user's details for a title, found under any of the names it can go by (<see cref="Collections.Refs"/>), or null.</summary>
    public static MetaOverride? GetOverride(IEnumerable<string> refs)
    {
        using var c = Open();
        var all = LoadOverrides(c);
        return refs.Select(k => all.GetValueOrDefault(k)).FirstOrDefault(o => o != null);
    }

    /// <summary>
    /// Saves the user's details under every name the title goes by, so they survive a later match to TMDB or a rematch. An empty or null
    /// override removes them all. Pictures nothing refers to any more are deleted from the user's artwork folder.
    /// </summary>
    public static void SetOverride(IEnumerable<string> refs, MetaOverride? ov)
    {
        var names = refs.ToList();
        using (var c = Open())
        using (var tx = c.BeginTransaction())
        {
            foreach (var k in names)
            {
                var del = Cmd(c, "DELETE FROM meta_override WHERE ref=@r", ("@r", k)); del.Transaction = tx; del.ExecuteNonQuery();
                if (ov == null || ov.IsEmpty) continue;
                var ins = Cmd(c, "INSERT INTO meta_override(ref,title,year,overview,genres,poster,backdrop) VALUES(@r,@t,@y,@o,@g,@p,@b)",
                    ("@r", k), ("@t", ov.Title), ("@y", ov.Year), ("@o", ov.Overview),
                    ("@g", ov.Genres is { Count: > 0 } g ? string.Join("|", g) : null), ("@p", ov.Poster), ("@b", ov.Backdrop));
                ins.Transaction = tx; ins.ExecuteNonQuery();
            }
            tx.Commit();
        }
        CleanUserArtQuietly();
    }

    /// <summary>Where the pictures the user chose live: with their data, not in the cache that gets trimmed.</summary>
    public static string UserArtDir => Environment.GetEnvironmentVariable("LUMINA_USERART") ?? System.IO.Path.Combine(Lumina.Windows.AppPaths.Data, "user-art");

    public static string UserArtPath(string name) => System.IO.Path.Combine(UserArtDir, System.IO.Path.GetFileName(name));

    static string? UserArtFile(string? name) => name != null && File.Exists(UserArtPath(name)) ? UserArtPath(name) : null;

    /// <summary>Why this file cannot be used as a picture ("Choose a JPG, PNG or BMP picture."), or null when it can.</summary>
    public static string? CheckUserArt(string path)
    {
        if (!Overrides.ImageExtensions.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant())) return "Choose a JPG, PNG or BMP picture.";
        var info = new FileInfo(path);
        if (!info.Exists) return "That file is not there any more.";
        return info.Length > Overrides.MaxImageBytes ? "That picture is bigger than 25 MB." : null;
    }

    /// <summary>
    /// Copies a picture the user chose into their artwork folder under a new name and returns that name. Throws ArgumentException for a file that is
    /// not a picture Lumina can show or is too big, and IOException when it cannot be read.
    /// </summary>
    public static string SaveUserArt(string sourcePath)
    {
        if (CheckUserArt(sourcePath) is { } problem) throw new ArgumentException(problem);
        var ext = System.IO.Path.GetExtension(sourcePath).ToLowerInvariant();
        Directory.CreateDirectory(UserArtDir);
        var name = Guid.NewGuid().ToString("N") + ext;
        File.Copy(sourcePath, UserArtPath(name));
        return name;
    }

    /// <summary>Tidying up is never a reason to tell the user a save failed: it runs after the change is committed.</summary>
    static void CleanUserArtQuietly()
    {
        try { CleanUserArt(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Lumina.Diagnostics.Log.Info("Could not tidy the pictures folder: " + e.Message); }
    }

    /// <summary>Deletes pictures in the user's artwork folder that no saved override names.</summary>
    static void CleanUserArt()
    {
        if (!Directory.Exists(UserArtDir)) return;
        HashSet<string> used;
        using (var c = Open())
            used = LoadOverrides(c).Values.SelectMany(o => new[] { o.Poster, o.Backdrop }).Where(n => n != null).Select(n => n!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(UserArtDir))
            if (!used.Contains(System.IO.Path.GetFileName(f)))
                try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Local cache path of a TMDB poster, or null if not downloaded yet.</summary>
    public static string ArtDir => Environment.GetEnvironmentVariable("LUMINA_ART") ?? System.IO.Path.Combine(
        Lumina.Windows.AppPaths.Cache, "art");

    public static string ArtPath(string posterPath) => System.IO.Path.Combine(ArtDir, posterPath.TrimStart('/'));

    static string? PosterFile(string posterPath) => File.Exists(ArtPath(posterPath)) ? ArtPath(posterPath) : null;

    /// <summary>Distinct titles never searched on TMDB (tmdb_id NULL). 0 means searched with no match.</summary>
    public static List<(string Kind, string Title, int? Year)> PendingTitles()
    {
        using var c = Open();
        using var r = Cmd(c, "SELECT DISTINCT kind,title,year FROM media WHERE tmdb_id IS NULL ORDER BY kind,title").ExecuteReader();
        var l = new List<(string, string, int?)>();
        while (r.Read()) l.Add((r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetInt32(2)));
        return l;
    }

    public static void SetMatch(string kind, string title, int? year, Meta? hit)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        if (hit != null)
            Cmd(c, """
                INSERT OR REPLACE INTO meta(kind,tmdb_id,title,overview,poster_path,backdrop_path,rating,year)
                VALUES(@k,@id,@t,@o,@p,@b,@r,@y)
                """, ("@k", hit.Kind), ("@id", hit.TmdbId), ("@t", hit.Title), ("@o", hit.Overview),
                ("@p", hit.PosterPath), ("@b", hit.BackdropPath), ("@r", hit.Rating), ("@y", hit.Year)).ExecuteNonQuery();
        Cmd(c, "UPDATE media SET tmdb_id=@id WHERE kind=@k AND title=@t AND year IS @y AND tmdb_id IS NULL",
            ("@id", hit?.TmdbId ?? 0), ("@k", kind), ("@t", title), ("@y", year)).ExecuteNonQuery();
        tx.Commit();
    }

    /// <summary>(show tmdb id, season) pairs with at least one local episode lacking an ep row.</summary>
    public static List<(long Id, int Season)> SeasonsNeedingEpisodes()
    {
        using var c = Open();
        using var r = Cmd(c, """
            SELECT DISTINCT m.tmdb_id, m.season FROM media m
            WHERE m.kind='show' AND m.tmdb_id>0 AND m.season IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM ep e WHERE e.tmdb_id=m.tmdb_id AND e.season=m.season AND e.episode=m.episode)
            """).ExecuteReader();
        var l = new List<(long, int)>();
        while (r.Read()) l.Add((r.GetInt64(0), r.GetInt32(1)));
        return l;
    }

    public static void SetSeason(long tmdbId, int season, List<Ep> eps)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var e in eps)
            Cmd(c, "INSERT OR REPLACE INTO ep(tmdb_id,season,episode,name,overview,still_path,air_date,runtime,rating) VALUES(@i,@s,@n,@name,@o,@st,@ad,@rt,@r)",
                ("@i", tmdbId), ("@s", season), ("@n", e.Number), ("@name", e.Name), ("@o", e.Overview), ("@st", e.StillPath),
                ("@ad", e.AirDate), ("@rt", e.Runtime), ("@r", e.Rating)).ExecuteNonQuery();
        // Local episodes TMDB does not know get a blank row so this season is not refetched every run.
        Cmd(c, "INSERT OR IGNORE INTO ep(tmdb_id,season,episode) SELECT tmdb_id,season,episode FROM media WHERE kind='show' AND tmdb_id=@i AND season=@s",
            ("@i", tmdbId), ("@s", season)).ExecuteNonQuery();
        tx.Commit();
    }

    // ---------- title details, scores, favourites (schema v4) ----------

    /// <summary>
    /// Asks for details, scores and episode pictures again on the next scan. Matches, favourites and watch progress are not touched,
    /// and what is already stored stays until the new answer replaces it.
    /// </summary>
    public static void RequeueMetadata()
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Cmd(c, "UPDATE meta SET detail_at=NULL, ratings=NULL").ExecuteNonQuery();
        Cmd(c, "DELETE FROM ep WHERE name IS NULL AND overview IS NULL AND still_path IS NULL").ExecuteNonQuery();   // blank rows only mean "TMDB did not know it last time"
        tx.Commit();
    }

    /// <summary>
    /// The metadata language changed: every title's details (titles, summaries, genres, posters) and every episode's name and summary are asked for
    /// again on the next scan, and nothing is removed until its replacement arrives. Matches, favourites, watch progress, collections and what the user typed in Edit details are not touched.
    /// </summary>
    public static void RequeueForLanguage()
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Cmd(c, "UPDATE meta SET detail_at=NULL").ExecuteNonQuery();
        Cmd(c, "DELETE FROM person").ExecuteNonQuery();   // biographies are asked for again, in the new language, when a person's page is opened
        Cmd(c, "INSERT OR REPLACE INTO kv(key,value) VALUES('episodes_stale','1')").ExecuteNonQuery();   // every season is fetched again, replacing its rows one by one
        tx.Commit();
    }

    /// <summary>Every season of every matched show in the library, for fetching them all again.</summary>
    public static List<(long Id, int Season)> AllSeasons()
    {
        using var c = Open();
        using var r = Cmd(c, "SELECT DISTINCT tmdb_id, season FROM media WHERE kind='show' AND tmdb_id>0 AND season IS NOT NULL").ExecuteReader();
        var l = new List<(long, int)>();
        while (r.Read()) l.Add((r.GetInt64(0), r.GetInt32(1)));
        return l;
    }

    public static List<(string Kind, long Id)> NeedingDetail()
    {
        using var c = Open();
        using var r = Cmd(c, "SELECT kind,tmdb_id FROM meta WHERE detail_at IS NULL AND tmdb_id>0").ExecuteReader();
        var l = new List<(string, long)>();
        while (r.Read()) l.Add((r.GetString(0), r.GetInt64(1)));
        return l;
    }

    /// <summary>Stores the detail and replaces the title's cast row. An empty Detail marks a title TMDB has nothing more for, so it is not asked again.</summary>
    public static void SetDetail(string kind, long id, Detail d)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        Cmd(c, "UPDATE meta SET runtime=@rt,certification=@cert,genres=@g,tagline=@t,logo_path=@l,imdb_id=@i,detail_at=@now WHERE kind=@k AND tmdb_id=@id",
            ("@rt", d.Runtime), ("@cert", d.Certification), ("@g", d.Genres.Count == 0 ? null : string.Join("|", d.Genres)), ("@t", d.Tagline),
            ("@l", d.Logo), ("@i", d.ImdbId), ("@now", DateTimeOffset.UtcNow.ToUnixTimeSeconds()), ("@k", kind), ("@id", id)).ExecuteNonQuery();
        if (d.Text is { } text)   // in the metadata language; what TMDB has no value for keeps the old one
            Cmd(c, "UPDATE meta SET title=COALESCE(NULLIF(@t,''),title), overview=COALESCE(NULLIF(@o,''),overview), poster_path=COALESCE(@p,poster_path), backdrop_path=COALESCE(@bd,backdrop_path) WHERE kind=@k AND tmdb_id=@id",
                ("@t", text.Title), ("@o", text.Overview), ("@p", text.Poster), ("@bd", text.Backdrop), ("@k", kind), ("@id", id)).ExecuteNonQuery();
        Cmd(c, "UPDATE meta SET collection_id=@b WHERE kind=@k AND tmdb_id=@id", ("@b", d.Box?.Id), ("@k", kind), ("@id", id)).ExecuteNonQuery();
        if (d.Box is { } box)
            Cmd(c, "INSERT INTO tmdb_collections(id,name,backdrop_path) VALUES(@i,@n,@b) ON CONFLICT(id) DO UPDATE SET name=@n, backdrop_path=COALESCE(@b,backdrop_path)",
                ("@i", box.Id), ("@n", box.Name), ("@b", box.Backdrop)).ExecuteNonQuery();
        Cmd(c, "DELETE FROM credits WHERE kind=@k AND tmdb_id=@id", ("@k", kind), ("@id", id)).ExecuteNonQuery();
        for (int i = 0; i < d.Cast.Count; i++)
            Cmd(c, "INSERT INTO credits(kind,tmdb_id,pos,person,role,photo_path,person_id) VALUES(@k,@id,@p,@n,@r,@ph,@pid)",
                ("@k", kind), ("@id", id), ("@p", i), ("@n", d.Cast[i].Person), ("@r", d.Cast[i].Role), ("@ph", d.Cast[i].Photo), ("@pid", d.Cast[i].PersonId)).ExecuteNonQuery();
        tx.Commit();
        if (kind == "show") SetAnimeAuto(id, d.Anime);
    }

    // ---- anime: TMDB's guess ("auto1"/"auto0") is kept apart from what the user said ("1"/"0"), which always wins ----
    static string AnimeKey(long tmdbId) => "anime:show:" + tmdbId;

    static void SetAnimeAuto(long id, bool anime)
    {
        if (KvGet(AnimeKey(id)) is "1" or "0") return;
        KvSet(AnimeKey(id), anime ? "auto1" : "auto0");
    }

    /// <summary>The user's word that a show is (or is not) anime. Null puts it back to what TMDB says.</summary>
    public static void SetAnime(long tmdbId, bool? anime)
    {
        if (anime is null) { KvSet(AnimeKey(tmdbId), "auto0"); RequeueMetadata(); return; }
        KvSet(AnimeKey(tmdbId), anime.Value ? "1" : "0");
    }

    /// <summary>TMDB ids of the shows that count as anime.</summary>
    public static HashSet<long> AnimeIds()
    {
        var set = new HashSet<long>();
        using var c = Open();
        using var r = Cmd(c, "SELECT key FROM kv WHERE key LIKE 'anime:show:%' AND value IN ('1','auto1')").ExecuteReader();
        while (r.Read()) if (long.TryParse(r.GetString(0)["anime:show:".Length..], out var id)) set.Add(id);
        return set;
    }

    /// <summary>Null until details were fetched for the title.</summary>
    public static Detail? GetDetail(string kind, long id)
    {
        using var c = Open();
        using var r = Cmd(c, "SELECT runtime,certification,genres,tagline,logo_path,imdb_id,detail_at FROM meta WHERE kind=@k AND tmdb_id=@id", ("@k", kind), ("@id", id)).ExecuteReader();
        if (!r.Read()) return null;
        // detail_at is empty both for "never fetched" and for "fetch again" (RequeueMetadata); data that is already stored must stay visible in the second case
        if (r.IsDBNull(6) && Enumerable.Range(0, 6).All(r.IsDBNull)) return null;
        int? runtime = r.IsDBNull(0) ? null : r.GetInt32(0);
        string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        var genres = S(2)?.Split('|', StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>();
        var d = new Detail(runtime, S(1), genres, S(3), S(4), S(5), Array.Empty<Credit>());
        r.Close();
        var cast = new List<Credit>();
        using var cr = Cmd(c, "SELECT person,role,photo_path,person_id FROM credits WHERE kind=@k AND tmdb_id=@id ORDER BY pos", ("@k", kind), ("@id", id)).ExecuteReader();
        while (cr.Read()) cast.Add(new Credit(cr.GetString(0), cr.IsDBNull(1) ? "" : cr.GetString(1), cr.IsDBNull(2) ? null : cr.GetString(2), cr.IsDBNull(3) ? null : cr.GetInt64(3)));
        return d with { Cast = cast };
    }

    /// <summary>The films and shows (kind, TMDB id) whose cast row has this person, from the details already stored.</summary>
    public static List<(string Kind, long Id)> PersonTitles(long personId)
    {
        using var c = Open();
        using var r = Cmd(c, "SELECT DISTINCT kind,tmdb_id FROM credits WHERE person_id=@p", ("@p", personId)).ExecuteReader();
        var l = new List<(string, long)>();
        while (r.Read()) l.Add((r.GetString(0), r.GetInt64(1)));
        return l;
    }

    /// <summary>The name a cast row gives this person, for a page opened before TMDB has been asked about them.</summary>
    public static string? PersonName(long personId)
    {
        using var c = Open();
        return Cmd(c, "SELECT person FROM credits WHERE person_id=@p LIMIT 1", ("@p", personId)).ExecuteScalar() as string;
    }

    public static Person? GetPerson(long id)
    {
        using var c = Open();
        using var r = Cmd(c, "SELECT id,name,biography,birthday,birthplace FROM person WHERE id=@i", ("@i", id)).ExecuteReader();
        if (!r.Read()) return null;
        string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        return new Person(r.GetInt64(0), r.GetString(1), S(2), S(3), S(4));
    }

    public static void SetPerson(Person p)
    {
        using var c = Open();
        Cmd(c, "INSERT OR REPLACE INTO person(id,name,biography,birthday,birthplace,fetched_at) VALUES(@i,@n,@b,@d,@p,@t)",
            ("@i", p.Id), ("@n", p.Name), ("@b", p.Biography), ("@d", p.Birthday), ("@p", p.Birthplace), ("@t", DateTimeOffset.UtcNow.ToUnixTimeSeconds())).ExecuteNonQuery();
    }

    public static List<(string Kind, long Id, string ImdbId)> NeedingRatings()
    {
        using var c = Open();
        using var r = Cmd(c, "SELECT kind,tmdb_id,imdb_id FROM meta WHERE imdb_id IS NOT NULL AND ratings IS NULL").ExecuteReader();
        var l = new List<(string, long, string)>();
        while (r.Read()) l.Add((r.GetString(0), r.GetInt64(1), r.GetString(2)));
        return l;
    }

    /// <summary>Stored as {} when OMDb has no scores, so the title is not asked about again.</summary>
    public static void SetRatings(string kind, long id, Ratings ratings)
    {
        using var c = Open();
        var json = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string?> { ["imdb"] = ratings.Imdb, ["rt"] = ratings.RottenTomatoes }.Where(p => p.Value != null).ToDictionary(p => p.Key, p => p.Value));
        Cmd(c, "UPDATE meta SET ratings=@r WHERE kind=@k AND tmdb_id=@id", ("@r", json), ("@k", kind), ("@id", id)).ExecuteNonQuery();
    }

    public static Ratings GetRatings(string kind, long id)
    {
        using var c = Open();
        var json = Cmd(c, "SELECT ratings FROM meta WHERE kind=@k AND tmdb_id=@id", ("@k", kind), ("@id", id)).ExecuteScalar() as string;
        if (string.IsNullOrEmpty(json)) return new Ratings(null, null);
        try
        {
            var d = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new();
            return new Ratings(d.GetValueOrDefault("imdb"), d.GetValueOrDefault("rt"));
        }
        catch (System.Text.Json.JsonException) { return new Ratings(null, null); }
    }

    static List<string> Paths(string sql)
    {
        using var c = Open();
        using var r = Cmd(c, sql).ExecuteReader();
        var l = new List<string>();
        while (r.Read()) l.Add(r.GetString(0));
        return l;
    }

    public static List<string> LogoPaths() => Paths("SELECT DISTINCT logo_path FROM meta WHERE logo_path IS NOT NULL");
    public static List<string> CastPhotoPaths() => Paths("SELECT DISTINCT photo_path FROM credits WHERE photo_path IS NOT NULL");
    public static List<string> StillPaths() => Paths("SELECT DISTINCT still_path FROM ep WHERE still_path IS NOT NULL");

    // ---------- bookmarks (schema v5) ----------

    public record Bookmark(long Id, double Position, string Label);

    /// <summary>The bookmarks of a file, in the order they come in the video.</summary>
    public static List<Bookmark> Bookmarks(string path)
    {
        using var c = Open();
        using var r = Cmd(c, "SELECT id,position_sec,label FROM bookmarks WHERE path=@p ORDER BY position_sec, id", ("@p", path)).ExecuteReader();
        var l = new List<Bookmark>();
        while (r.Read()) l.Add(new Bookmark(r.GetInt64(0), r.GetDouble(1), r.GetString(2)));
        return l;
    }

    /// <summary>
    /// The same key adds a bookmark here and, pressed again at about the same spot, takes it away.
    /// Returns what happened and the bookmark list afterwards. A new one is labelled Bookmark N.
    /// </summary>
    public static (bool Added, List<Bookmark> All) ToggleBookmark(string path, double positionSec, double nearSec = 2.0)
    {
        positionSec = Math.Max(0, positionSec);
        using var c = Open();
        var near = Cmd(c, "SELECT id FROM bookmarks WHERE path=@p AND abs(position_sec-@t)<=@w ORDER BY abs(position_sec-@t) LIMIT 1", ("@p", path), ("@t", positionSec), ("@w", nearSec)).ExecuteScalar();
        bool added;
        if (near is long id) { Cmd(c, "DELETE FROM bookmarks WHERE id=@i", ("@i", id)).ExecuteNonQuery(); added = false; }
        else
        {
            var n = Convert.ToInt32(Cmd(c, "SELECT COUNT(*) FROM bookmarks WHERE path=@p", ("@p", path)).ExecuteScalar()) + 1;
            Cmd(c, "INSERT INTO bookmarks(path,position_sec,label,created_at) VALUES(@p,@t,@l,@c)",
                ("@p", path), ("@t", positionSec), ("@l", "Bookmark " + n), ("@c", DateTimeOffset.UtcNow.ToUnixTimeSeconds())).ExecuteNonQuery();
            added = true;
        }
        return (added, Bookmarks(path));
    }

    public static void ClearBookmarks(string path)
    {
        using var c = Open();
        Cmd(c, "DELETE FROM bookmarks WHERE path=@p", ("@p", path)).ExecuteNonQuery();
    }

    public static bool IsFavourite(string kind, long id)
    {
        using var c = Open();
        return Cmd(c, "SELECT 1 FROM favourite WHERE kind=@k AND tmdb_id=@id", ("@k", kind), ("@id", id)).ExecuteScalar() != null;
    }

    public static void SetFavourite(string kind, long id, bool on)
    {
        using var c = Open();
        if (on) Cmd(c, "INSERT OR IGNORE INTO favourite(kind,tmdb_id,added_at) VALUES(@k,@id,@t)", ("@k", kind), ("@id", id), ("@t", DateTimeOffset.UtcNow.ToUnixTimeSeconds())).ExecuteNonQuery();
        else Cmd(c, "DELETE FROM favourite WHERE kind=@k AND tmdb_id=@id", ("@k", kind), ("@id", id)).ExecuteNonQuery();
    }

    /// <summary>Newest first.</summary>
    public static List<(string Kind, long Id)> Favourites()
    {
        using var c = Open();
        using var r = Cmd(c, "SELECT kind,tmdb_id FROM favourite ORDER BY added_at DESC, rowid DESC").ExecuteReader();
        var l = new List<(string, long)>();
        while (r.Read()) l.Add((r.GetString(0), r.GetInt64(1)));
        return l;
    }

    /// <summary>
    /// Keeps the artwork folder under a size. Oldest files go first. Anything deleted that is still wanted is downloaded again by the next scan.
    /// </summary>
    public static int TrimArt(long maxBytes)
    {
        if (!Directory.Exists(ArtDir)) return 0;
        var files = new DirectoryInfo(ArtDir).EnumerateFiles("*", SearchOption.AllDirectories).OrderBy(f => f.LastWriteTimeUtc).ToList();
        var total = files.Sum(f => f.Length);
        var removed = 0;
        foreach (var f in files)
        {
            if (total <= maxBytes) break;
            try { total -= f.Length; f.Delete(); removed++; } catch (IOException) { }
        }
        return removed;
    }

    public static List<string> BackdropPaths()
    {
        using var c = Open();
        using var r = Cmd(c, "SELECT DISTINCT backdrop_path FROM meta WHERE backdrop_path IS NOT NULL").ExecuteReader();
        var l = new List<string>();
        while (r.Read()) l.Add(r.GetString(0));
        return l;
    }

    public static List<string> PosterPaths()
    {
        using var c = Open();
        using var r = Cmd(c, "SELECT DISTINCT poster_path FROM meta WHERE poster_path IS NOT NULL").ExecuteReader();
        var l = new List<string>();
        while (r.Read()) l.Add(r.GetString(0));
        return l;
    }

    public static List<LocalRow> LocalWatchRows()
    {
        using var c = Open();
        using var r = Cmd(c, """
            SELECT m.id,m.kind,m.tmdb_id,m.season,m.episode,COALESCE(w.position_sec,0),COALESCE(w.watched,0),
                   COALESCE(w.played_at,0),m.duration_sec,w.unwatched_at
            FROM media m LEFT JOIN watch w ON w.media_id=m.id
            WHERE m.tmdb_id>0 AND (m.kind='movie' OR (m.season IS NOT NULL AND m.episode IS NOT NULL))
            """).ExecuteReader();
        var l = new List<LocalRow>();
        while (r.Read())
            l.Add(new LocalRow(r.GetInt64(0), r.GetString(1), r.GetInt64(2), r.IsDBNull(3) ? null : r.GetInt32(3),
                r.IsDBNull(4) ? null : r.GetInt32(4), r.GetDouble(5), r.GetInt32(6) != 0, r.GetInt64(7),
                r.IsDBNull(8) ? null : r.GetDouble(8), r.IsDBNull(9) ? null : r.GetInt64(9)));
        return l;
    }

    /// <summary>Write watch state with an explicit played_at (used by Trakt pull). watched stays sticky.</summary>
    public static void SetWatch(long mediaId, double pos, bool watched, long playedAt)
    {
        using var c = Open();
        Cmd(c, """
            INSERT INTO watch(media_id,position_sec,watched,played_at) VALUES(@i,@p,@w,@n)
            ON CONFLICT(media_id) DO UPDATE SET position_sec=@p, watched=MAX(watched,@w), played_at=@n
            """, ("@i", mediaId), ("@p", pos), ("@w", watched ? 1 : 0), ("@n", playedAt)).ExecuteNonQuery();
    }

    /// <summary>
    /// The user's own call on one or more items. Watched clears the resume point; unwatched also clears it and remembers
    /// when, so a later Trakt pull does not bring the watched mark back.
    /// </summary>
    public static void MarkWatched(IEnumerable<long> ids, bool watched)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var id in ids)
        {
            var cmd = Cmd(c, """
                INSERT INTO watch(media_id,position_sec,watched,played_at,unwatched_at) VALUES(@i,0,@w,@p,@u)
                ON CONFLICT(media_id) DO UPDATE SET position_sec=0, watched=@w, played_at=@p, unwatched_at=@u
                """, ("@i", id), ("@w", watched ? 1 : 0), ("@p", watched ? now : 0), ("@u", watched ? null : now));
            cmd.Transaction = tx;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Take files out of the library without touching them on disk. They stay out across rescans until shown again.</summary>
    public static int Hide(IEnumerable<string> paths)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var n = 0;
        foreach (var p in paths)
        {
            foreach (var sql in new[] { "INSERT OR IGNORE INTO hidden(path) VALUES(@p)", "DELETE FROM watch WHERE media_id IN (SELECT id FROM media WHERE path=@p COLLATE NOCASE)", "DELETE FROM media WHERE path=@p COLLATE NOCASE" })
            {
                var cmd = Cmd(c, sql, ("@p", p)); cmd.Transaction = tx; n += cmd.ExecuteNonQuery() > 0 && sql.StartsWith("DELETE FROM media") ? 1 : 0;
            }
        }
        tx.Commit();
        return n;
    }

    /// <summary>
    /// The user says these files or folders are TV episodes ("show") or films ("movie"). The scanner honours it from now on;
    /// the next scan reads every file again so the change shows at once.
    /// </summary>
    public static void SetKind(IEnumerable<string> paths, string kind)
    {
        if (kind is not ("show" or "movie")) throw new ArgumentException("kind must be show or movie", nameof(kind));
        using (var c = Open())
        using (var tx = c.BeginTransaction())
        {
            foreach (var p in paths)
            {
                var cmd = Cmd(c, "INSERT INTO kind_override(path,kind) VALUES(@p,@k) ON CONFLICT(path) DO UPDATE SET kind=@k", ("@p", p.TrimEnd('\\', '/')), ("@k", kind));
                cmd.Transaction = tx; cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        KvSet("parse_v", "");
    }

    /// <summary>Every "this is a show / movie" the user has set, by file or folder path.</summary>
    public static Dictionary<string, string> KindOverrides()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var c = Open();
        using var r = Cmd(c, "SELECT path, kind FROM kind_override").ExecuteReader();
        while (r.Read()) d[r.GetString(0)] = r.GetString(1);
        return d;
    }

    /// <summary>Right-click, Move into show: these files become episodes of that show's season, kept across rescans. A null title undoes it.</summary>
    public static void SetShowOverride(IEnumerable<string> paths, string? title, int? year, int season)
    {
        using (var c = Open())
        using (var tx = c.BeginTransaction())
        {
            foreach (var p in paths)
            {
                var cmd = title == null
                    ? Cmd(c, "DELETE FROM show_override WHERE path=@p", ("@p", p))
                    : Cmd(c, "INSERT INTO show_override(path,title,year,season) VALUES(@p,@t,@y,@s) ON CONFLICT(path) DO UPDATE SET title=@t,year=@y,season=@s",
                        ("@p", p), ("@t", title), ("@y", year), ("@s", season));
                cmd.Transaction = tx; cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
        KvSet("parse_v", "");
    }

    public static Dictionary<string, (string Title, int? Year, int Season)> ShowOverrides()
    {
        var d = new Dictionary<string, (string, int?, int)>(StringComparer.OrdinalIgnoreCase);
        using var c = Open();
        using var r = Cmd(c, "SELECT path, title, year, season FROM show_override").ExecuteReader();
        while (r.Read()) d[r.GetString(0)] = (r.GetString(1), r.IsDBNull(2) ? null : r.GetInt32(2), r.GetInt32(3));
        return d;
    }

    /// <summary>Unmatched files with the same name and year as matched ones take their match, without asking TMDB again.</summary>
    public static void ShareMatches()
    {
        using var c = Open();
        Cmd(c, """
            UPDATE media SET tmdb_id=(SELECT m2.tmdb_id FROM media m2 WHERE m2.kind=media.kind AND m2.title=media.title AND m2.year IS media.year AND m2.tmdb_id>0 LIMIT 1)
            WHERE tmdb_id IS NULL AND EXISTS(SELECT 1 FROM media m2 WHERE m2.kind=media.kind AND m2.title=media.title AND m2.year IS media.year AND m2.tmdb_id>0)
            """).ExecuteNonQuery();
    }

    public static int HiddenCount()
    {
        using var c = Open();
        return Convert.ToInt32(Cmd(c, "SELECT COUNT(*) FROM hidden").ExecuteScalar());
    }

    /// <summary>Forget every hidden file so the next scan brings them back.</summary>
    public static int UnhideAll()
    {
        using var c = Open();
        return Cmd(c, "DELETE FROM hidden").ExecuteNonQuery();
    }

    /// <summary>
    /// "Edit metadata": point these files at the TMDB title the user picked (its details are fetched on the next refresh),
    /// or at nothing (<paramref name="hit"/> null: the file name is the only information, and TMDB is not asked again).
    /// </summary>
    public static void AssignMatch(IEnumerable<long> mediaIds, Meta? hit)
    {
        var ids = mediaIds.ToList();
        if (ids.Count == 0) return;
        using var c = Open();
        using var tx = c.BeginTransaction();
        var before = new List<(string Kind, long Id)>();
        foreach (var id in ids) before.AddRange(MatchedAs(c, tx, "id=@i", ("@i", id)));
        if (hit != null)
        {
            // keep what is already known about a title that is picked again; only fill in what the search result carries
            var up = Cmd(c, """
                INSERT INTO meta(kind,tmdb_id,title,overview,poster_path,backdrop_path,rating,year)
                VALUES(@k,@id,@t,@o,@p,@b,@r,@y)
                ON CONFLICT(kind,tmdb_id) DO UPDATE SET title=@t, overview=COALESCE(@o,overview), poster_path=COALESCE(@p,poster_path), backdrop_path=COALESCE(@b,backdrop_path), rating=@r, year=COALESCE(@y,year)
                """, ("@k", hit.Kind), ("@id", hit.TmdbId), ("@t", hit.Title), ("@o", hit.Overview), ("@p", hit.PosterPath), ("@b", hit.BackdropPath), ("@r", hit.Rating), ("@y", hit.Year));
            up.Transaction = tx; up.ExecuteNonQuery();
        }
        foreach (var id in ids)
        {
            var u = Cmd(c, "UPDATE media SET tmdb_id=@t WHERE id=@i", ("@t", hit?.TmdbId ?? 0), ("@i", id));
            u.Transaction = tx; u.ExecuteNonQuery();
        }
        DropStaleOverrides(c, tx, before);
        tx.Commit();
        CleanUserArtQuietly();
    }

    /// <summary>The (kind, TMDB id) the files matching <paramref name="where"/> are matched to now.</summary>
    static List<(string Kind, long Id)> MatchedAs(SqliteConnection c, SqliteTransaction tx, string where, params (string, object?)[] p)
    {
        var cmd = Cmd(c, "SELECT DISTINCT kind,tmdb_id FROM media WHERE tmdb_id>0 AND " + where, p);
        cmd.Transaction = tx;
        using var r = cmd.ExecuteReader();
        var l = new List<(string, long)>();
        while (r.Read()) l.Add((r.GetString(0), r.GetInt64(1)));
        return l;
    }

    /// <summary>
    /// What the user typed for a TMDB id is for that title. When no file is matched to the id any more (a wrong match was fixed), the rows saved
    /// under it go, or the next file TMDB matches to that id would show up with someone else's title and poster. The details stay with the
    /// file name's own rows.
    /// </summary>
    static void DropStaleOverrides(SqliteConnection c, SqliteTransaction tx, IEnumerable<(string Kind, long Id)> was)
    {
        foreach (var (kind, id) in was.Distinct())
        {
            var del = Cmd(c, "DELETE FROM meta_override WHERE ref=@r AND NOT EXISTS(SELECT 1 FROM media WHERE kind=@k AND tmdb_id=@i)", ("@r", $"{kind}:tmdb:{id}"), ("@k", kind), ("@i", id));
            del.Transaction = tx; del.ExecuteNonQuery();
        }
    }

    /// <summary>Make TMDB look this title up again, optionally under a different name and year ("Fix match").</summary>
    public static void Rematch(string kind, string title, int? year, string? queryTitle = null, int? queryYear = null)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var alias = $"alias:{kind}|{title.ToLowerInvariant()}|{year}";
        if (queryTitle != null)
        {
            var set = Cmd(c, "INSERT OR REPLACE INTO kv(key,value) VALUES(@k,@v)", ("@k", alias), ("@v", System.Text.Json.JsonSerializer.Serialize(new[] { queryTitle, queryYear?.ToString() ?? "" })));
            set.Transaction = tx; set.ExecuteNonQuery();
        }
        else { var del = Cmd(c, "DELETE FROM kv WHERE key=@k", ("@k", alias)); del.Transaction = tx; del.ExecuteNonQuery(); }
        var before = MatchedAs(c, tx, "kind=@k AND title=@t AND year IS @y", ("@k", kind), ("@t", title), ("@y", year));
        var clr = Cmd(c, "UPDATE media SET tmdb_id=NULL WHERE kind=@k AND title=@t AND year IS @y", ("@k", kind), ("@t", title), ("@y", year));
        clr.Transaction = tx; clr.ExecuteNonQuery();
        DropStaleOverrides(c, tx, before);
        tx.Commit();
        CleanUserArtQuietly();
    }

    /// <summary>The name and year TMDB should be asked about for this library title.</summary>
    public static (string Title, int? Year) SearchTerms(string kind, string title, int? year)
    {
        try
        {
            if (KvGet($"alias:{kind}|{title.ToLowerInvariant()}|{year}") is { } json
                && System.Text.Json.JsonSerializer.Deserialize<string[]>(json) is { Length: 2 } a && a[0].Length > 0)
                return (a[0], int.TryParse(a[1], out var y) ? y : null);
        }
        catch (System.Text.Json.JsonException) { }
        return (title, year);
    }

    /// <summary>Forget every position and watched flag. Files, artwork and Trakt tokens stay.</summary>
    public static void ClearWatch()
    {
        using var c = Open();
        Cmd(c, "DELETE FROM watch").ExecuteNonQuery();
    }

    // ---- playlists ----

    public record PlaylistInfo(long Id, string Name, int Count, long CreatedAt);

    /// <summary>Save the items under a name, replacing a playlist that already has that name (case-insensitive). Returns its id.</summary>
    public static long SavePlaylist(string name, IEnumerable<QueueItem> items)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("A playlist needs a name.", nameof(name));
        using var c = Open();
        using var tx = c.BeginTransaction();
        long id;
        using (var find = Cmd(c, "SELECT id FROM playlists WHERE name=@n", ("@n", name))) { find.Transaction = tx; id = find.ExecuteScalar() is long l ? l : 0; }
        if (id == 0)
        {
            var ins = Cmd(c, "INSERT INTO playlists(name,created_at) VALUES(@n,@t); SELECT last_insert_rowid();", ("@n", name), ("@t", DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
            ins.Transaction = tx;
            id = (long)ins.ExecuteScalar()!;
        }
        else { var del = Cmd(c, "DELETE FROM playlist_items WHERE playlist_id=@i", ("@i", id)); del.Transaction = tx; del.ExecuteNonQuery(); }
        var pos = 0;
        foreach (var it in items)
        {
            var row = Cmd(c, "INSERT INTO playlist_items(playlist_id,pos,path,title) VALUES(@i,@p,@a,@t)", ("@i", id), ("@p", pos++), ("@a", it.Path), ("@t", it.Title));
            row.Transaction = tx;
            row.ExecuteNonQuery();
        }
        tx.Commit();
        return id;
    }

    /// <summary>Adds items to the end of an existing playlist. Returns how many were added.</summary>
    public static int AppendToPlaylist(long id, IEnumerable<QueueItem> items)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        var max = Cmd(c, "SELECT COALESCE(MAX(pos),-1) FROM playlist_items WHERE playlist_id=@i", ("@i", id));
        max.Transaction = tx;
        var pos = Convert.ToInt32(max.ExecuteScalar()) + 1;
        var n = 0;
        foreach (var it in items)
        {
            var row = Cmd(c, "INSERT INTO playlist_items(playlist_id,pos,path,title) VALUES(@i,@p,@a,@t)", ("@i", id), ("@p", pos++), ("@a", it.Path), ("@t", it.Title));
            row.Transaction = tx;
            row.ExecuteNonQuery();
            n++;
        }
        tx.Commit();
        return n;
    }

    public static List<PlaylistInfo> Playlists()
    {
        using var c = Open();
        using var r = Cmd(c, """
            SELECT p.id, p.name, (SELECT COUNT(*) FROM playlist_items i WHERE i.playlist_id=p.id), p.created_at
            FROM playlists p ORDER BY p.name COLLATE NOCASE
            """).ExecuteReader();
        var l = new List<PlaylistInfo>();
        while (r.Read()) l.Add(new PlaylistInfo(r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.GetInt64(3)));
        return l;
    }

    public static List<QueueItem> PlaylistItems(long id)
    {
        using var c = Open();
        using var r = Cmd(c, "SELECT path, title FROM playlist_items WHERE playlist_id=@i ORDER BY pos", ("@i", id)).ExecuteReader();
        var l = new List<QueueItem>();
        while (r.Read()) l.Add(new QueueItem(r.GetString(0), r.GetString(1)));
        return l;
    }

    public sealed record SmartPlaylistInfo(long Id, string Name, SmartRules Rules);

    /// <summary>The smart playlists, by name. Their titles are not stored: see <see cref="Lumina.Library.SmartPlaylists.Match"/>.</summary>
    public static List<SmartPlaylistInfo> SmartPlaylistRows()
    {
        using var c = Open();
        using var r = Cmd(c, "SELECT id,name,rules FROM smart_playlists ORDER BY name COLLATE NOCASE").ExecuteReader();
        var l = new List<SmartPlaylistInfo>();
        while (r.Read()) l.Add(new SmartPlaylistInfo(r.GetInt64(0), r.GetString(1), SmartPlaylists.FromJson(r.GetString(2))));
        return l;
    }

    /// <summary>A new smart playlist (<paramref name="id"/> 0) or changes to one. Throws ArgumentException for a blank name, a name already taken or rules that make no sense.</summary>
    public static long SaveSmartPlaylist(long id, string name, SmartRules rules)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("A playlist needs a name.");
        if (SmartPlaylists.Problem(rules) is { } problem) throw new ArgumentException(problem);
        using var c = Open();
        try
        {
            if (id == 0)
            {
                Cmd(c, "INSERT INTO smart_playlists(name,rules,created_at) VALUES(@n,@r,@t)", ("@n", name), ("@r", SmartPlaylists.ToJson(rules)), ("@t", DateTimeOffset.UtcNow.ToUnixTimeSeconds())).ExecuteNonQuery();
                return (long)Cmd(c, "SELECT id FROM smart_playlists WHERE name=@n", ("@n", name)).ExecuteScalar()!;
            }
            if (Cmd(c, "UPDATE smart_playlists SET name=@n, rules=@r WHERE id=@i", ("@n", name), ("@r", SmartPlaylists.ToJson(rules)), ("@i", id)).ExecuteNonQuery() == 0)
                throw new ArgumentException("That playlist is not there any more.");
            return id;
        }
        catch (Microsoft.Data.Sqlite.SqliteException e) when (e.SqliteErrorCode == 19) { throw new ArgumentException($"There is already a smart playlist called {name}."); }
    }

    public static void DeleteSmartPlaylist(long id)
    {
        using var c = Open();
        Cmd(c, "DELETE FROM smart_playlists WHERE id=@i", ("@i", id)).ExecuteNonQuery();
    }

    /// <summary>False when another playlist already uses the name.</summary>
    public static bool RenamePlaylist(long id, string name)
    {
        name = name.Trim();
        if (name.Length == 0) return false;
        using var c = Open();
        try { return Cmd(c, "UPDATE playlists SET name=@n WHERE id=@i", ("@n", name), ("@i", id)).ExecuteNonQuery() == 1; }
        catch (SqliteException e) when (e.SqliteErrorCode == 19) { return false; } // UNIQUE
    }

    public static void DeletePlaylist(long id)
    {
        using var c = Open();
        using var tx = c.BeginTransaction();
        foreach (var sql in new[] { "DELETE FROM playlist_items WHERE playlist_id=@i", "DELETE FROM playlists WHERE id=@i" })
        {
            var cmd = Cmd(c, sql, ("@i", id)); cmd.Transaction = tx; cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public static void KvDelete(string key)
    {
        using var c = Open();
        Cmd(c, "DELETE FROM kv WHERE key=@k", ("@k", key)).ExecuteNonQuery();
    }

    public static string? KvGet(string key)
    {
        using var c = Open();
        return Cmd(c, "SELECT value FROM kv WHERE key=@k", ("@k", key)).ExecuteScalar() as string;
    }

    public static void KvSet(string key, string value)
    {
        using var c = Open();
        Cmd(c, "INSERT OR REPLACE INTO kv(key,value) VALUES(@k,@v)", ("@k", key), ("@v", value)).ExecuteNonQuery();
    }

    public static void SaveWatch(long mediaId, double pos, double? dur, bool watched)
    {
        using var c = Open();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (dur > 0) Cmd(c, "UPDATE media SET duration_sec=@d WHERE id=@i", ("@d", dur), ("@i", mediaId)).ExecuteNonQuery();
        // watched is sticky: a later partial replay never clears it.
        Cmd(c, """
            INSERT INTO watch(media_id,position_sec,watched,played_at) VALUES(@i,@p,@w,@n)
            ON CONFLICT(media_id) DO UPDATE SET position_sec=@p, watched=MAX(watched,@w), played_at=@n
            """, ("@i", mediaId), ("@p", pos), ("@w", watched ? 1 : 0), ("@n", now)).ExecuteNonQuery();
    }
}
