using System.Text.Json;

namespace Lumina.Library;

/// <summary>
/// What a smart playlist asks for. Every rule that is set must hold (there is no "or"); a rule left empty does not filter.
/// Stored as JSON, so a rule added later is simply missing from older playlists and means "no filter".
/// </summary>
public sealed record SmartRules
{
    /// <summary>"any", "movie" or "show".</summary>
    public string Kind { get; init; } = "any";
    public string? Genre { get; init; }
    public int? YearFrom { get; init; }
    public int? YearTo { get; init; }
    /// <summary>"any", "unwatched", "watched" or "inprogress".</summary>
    public string Watched { get; init; } = "any";
    /// <summary>TMDB score, 0 to 10.</summary>
    public double? MinRating { get; init; }
    public int? AddedWithinDays { get; init; }
    /// <summary>A collection of the user's (positive id) or a TMDB box set (negative id); see <see cref="Collection.BoxSet"/>.</summary>
    public long? CollectionId { get; init; }
    /// <summary>A <see cref="LibrarySort"/> name (title, added, watched, year, rating, size) or "random".</summary>
    public string Sort { get; init; } = "title";
    public int? Limit { get; init; }
}

public static class SmartPlaylists
{
    public const int MaxLimit = 500;

    public static readonly (string Value, string Label)[] SortChoices =
    {
        ("title", "A to Z"), ("added", "Recently added"), ("watched", "Recently watched"), ("year", "Year, newest first"),
        ("rating", "Rating, highest first"), ("size", "File size, largest first"), ("random", "Random"),
    };

    public static string ToJson(SmartRules r) => JsonSerializer.Serialize(r);

    /// <summary>Rules from stored JSON. Anything unreadable gives the default rules (everything), never an exception.</summary>
    public static SmartRules FromJson(string? json)
    {
        try { return (string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<SmartRules>(json)) ?? new SmartRules(); }
        catch (JsonException) { return new SmartRules(); }
    }

    /// <summary>Why the rules cannot be saved ("The first year is after the last."), or null.</summary>
    public static string? Problem(SmartRules r)
    {
        if (r.YearFrom is { } f && r.YearTo is { } t && f > t) return "The first year is after the last one.";
        if (r.MinRating is < 0 or > 10) return "The lowest score should be between 0 and 10.";
        if (r.AddedWithinDays is < 1) return "The number of days should be 1 or more.";
        if (r.Limit is < 1 or > MaxLimit) return $"The number of titles should be between 1 and {MaxLimit}.";
        return null;
    }

    /// <summary>
    /// The titles in the library that match, in the playlist's order, cut to its limit. <paramref name="collections"/> are the user's collections
    /// and box sets, to look up a collection rule; a collection that no longer exists matches nothing.
    /// </summary>
    public static List<LibraryEntry> Match(IEnumerable<LibraryEntry> entries, SmartRules r, IEnumerable<Collection> collections, DateTimeOffset now, Random? rng = null)
    {
        var src = entries.Where(e => r.Kind switch { "movie" => !e.IsShow, "show" => e.IsShow, _ => true });
        if (!string.IsNullOrWhiteSpace(r.Genre)) src = src.Where(e => e.Genres.Any(g => string.Equals(g, r.Genre.Trim(), StringComparison.CurrentCultureIgnoreCase)));
        if (r.YearFrom is { } from) src = src.Where(e => e.Year >= from);
        if (r.YearTo is { } to) src = src.Where(e => e.Year <= to);
        src = r.Watched switch
        {
            "unwatched" => src.Where(e => e.AnyUnwatched),
            "watched" => src.Where(e => e.AllWatched),
            "inprogress" => src.Where(e => e.ContinueItem != null),   // a film part-way through, or a show you have started and not finished
            _ => src,
        };
        if (r.MinRating is { } min) src = src.Where(e => e.Rating >= min);
        if (r.AddedWithinDays is { } days) { var since = now.AddDays(-days).ToUnixTimeSeconds(); src = src.Where(e => e.AddedAt >= since); }
        if (r.CollectionId is { } cid)
        {
            var col = collections.FirstOrDefault(c => c.Id == cid);
            src = col == null ? Enumerable.Empty<LibraryEntry>() : src.Where(e => Collections.Contains(col, e));
        }

        var ordered = r.Sort == "random"
            ? src.OrderBy(_ => (rng ?? Random.Shared).Next()).ToList()
            : LibrarySort.Apply(src, LibrarySort.Parse(r.Sort));
        return r.Limit is { } n and > 0 ? ordered.Take(n).ToList() : ordered;
    }

    /// <summary>What Play queues for a title: a film's default version, a show's next episode to watch.</summary>
    public static QueueItem ToQueueItem(LibraryEntry e)
    {
        var next = e.Next;
        return new QueueItem(next.Path, e.IsShow ? $"{e.Title} {next.Sub}" : e.Title, next.Id);
    }

    /// <summary>The rules in words for the playlist's row: "Unwatched films, rated 7 or more, from 1990 to 1999, newest first, up to 25".</summary>
    public static string Describe(SmartRules r, string? collectionName = null)
    {
        var parts = new List<string>();
        var kind = r.Kind switch { "movie" => "films", "show" => "TV shows", _ => "films and shows" };
        var watched = r.Watched switch { "unwatched" => "Unwatched ", "watched" => "Watched ", "inprogress" => "Started ", _ => "" };
        var head = watched + (watched.Length == 0 ? char.ToUpper(kind[0]) + kind[1..] : kind);
        if (!string.IsNullOrWhiteSpace(r.Genre)) head += " in " + r.Genre.Trim();
        parts.Add(head);
        if (r.CollectionId != null) parts.Add(collectionName != null ? "in " + collectionName : "in a collection that no longer exists");
        if (r.MinRating is { } m) parts.Add($"rated {m:0.#} or more");
        if (r.YearFrom is { } f && r.YearTo is { } t) parts.Add(f == t ? $"from {f}" : $"from {f} to {t}");
        else if (r.YearFrom is { } f2) parts.Add($"from {f2} on");
        else if (r.YearTo is { } t2) parts.Add($"up to {t2}");
        if (r.AddedWithinDays is { } d) parts.Add(d == 1 ? "added in the last day" : $"added in the last {d} days");
        var sort = SortChoices.FirstOrDefault(s => s.Value == r.Sort).Label;
        parts.Add(r.Sort switch { "random" => "in random order", "title" or null => "A to Z", _ => sort?.ToLowerInvariant() ?? "A to Z" });
        if (r.Limit is { } n) parts.Add("up to " + n);
        return string.Join(", ", parts);
    }
}
