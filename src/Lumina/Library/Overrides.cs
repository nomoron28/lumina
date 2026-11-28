namespace Lumina.Library;

/// <summary>
/// What the user typed over TMDB's answer for one title: only the fields they changed, the rest stay null and keep coming from TMDB.
/// The layer is applied when the library is read, so refreshing a title from TMDB never undoes it. Poster and Backdrop are file names in the
/// user's artwork folder (<see cref="Db.UserArtPath"/>).
/// </summary>
public sealed record MetaOverride(string? Title = null, int? Year = null, string? Overview = null, IReadOnlyList<string>? Genres = null, string? Poster = null, string? Backdrop = null)
{
    public bool IsEmpty => Title == null && Year == null && Overview == null && Genres == null && Poster == null && Backdrop == null;
}

public static class Overrides
{
    /// <summary>
    /// The keys an override can be found under for one library row: its TMDB id first (so it follows the title across files), then the
    /// file itself (a film) or the show's name, which still work before TMDB has matched it. See <see cref="Collections.Refs"/>.
    /// </summary>
    public static IEnumerable<string> LookupKeys(string kind, long tmdbId, string path, string fileTitle)
    {
        if (tmdbId > 0) yield return $"{kind}:tmdb:{tmdbId}";
        yield return kind == "show" ? "show:title:" + fileTitle.ToLowerInvariant() : "movie:path:" + path;
    }

    /// <summary>
    /// The new override after the user edited the form. A field left as it was keeps its current state; one typed over is set; one emptied goes
    /// back to TMDB's. <paramref name="shown"/> is what the form showed, <paramref name="typed"/> what it holds now.
    /// </summary>
    public static MetaOverride Merge(MetaOverride? current, MetaOverride shown, MetaOverride typed)
    {
        current ??= new MetaOverride();
        static T? Pick<T>(T? now, T? was, T? typed, Func<T?, T?, bool> same) where T : class =>
            same(typed, was) ? now : typed;   // "empty" arrives as null, which clears
        return new MetaOverride(
            Pick(current.Title, shown.Title, typed.Title, (a, b) => a == b),
            PickYear(current.Year, shown.Year, typed.Year),
            Pick(current.Overview, shown.Overview, typed.Overview, (a, b) => a == b),
            Pick(current.Genres, shown.Genres, typed.Genres, (a, b) => (a ?? Array.Empty<string>()).SequenceEqual(b ?? Array.Empty<string>())),
            typed.Poster == shown.Poster ? current.Poster : typed.Poster,
            typed.Backdrop == shown.Backdrop ? current.Backdrop : typed.Backdrop);
    }

    static int? PickYear(int? now, int? was, int? typed) => typed == was ? now : typed;

    /// <summary>"Drama, Crime; Thriller" as a genre list: split on comma, semicolon or bar, trimmed, no blanks, no repeats. Null for nothing.</summary>
    public static IReadOnlyList<string>? ParseGenres(string? text)
    {
        var l = (text ?? "").Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).ToList();
        return l.Count == 0 ? null : l;
    }

    /// <summary>A year the form accepts: four digits between 1880 and 2200. Null for blank; false for anything else.</summary>
    public static bool TryParseYear(string? text, out int? year)
    {
        year = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!int.TryParse(text.Trim(), out var y) || y is < 1880 or > 2200) return false;
        year = y;
        return true;
    }

    /// <summary>Stands in for a picture the form has chosen but not yet copied; the caller swaps in the saved file's name.</summary>
    public const string NewPicture = "(new picture)";

    public static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".bmp" };
    public const long MaxImageBytes = 25L * 1024 * 1024;
}
