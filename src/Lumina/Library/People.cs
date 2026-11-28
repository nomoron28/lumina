using Lumina.Metadata;

namespace Lumina.Library;

/// <summary>The page that opens from a cast row: the titles in your library a person is in, and what TMDB says about them.</summary>
public static class People
{
    /// <summary>The library entries whose cast row has the person, given the (kind, TMDB id) pairs <see cref="Db.PersonTitles"/> found.</summary>
    public static List<LibraryEntry> Titles(IEnumerable<LibraryEntry> entries, IEnumerable<(string Kind, long Id)> credits)
    {
        var held = new HashSet<(string, long)>(credits);
        return entries.Where(e => e.TmdbId > 0 && held.Contains((e.Kind, e.TmdbId))).ToList();
    }

    /// <summary>"Born 1956-05-12 in Pittsburgh" and the biography, as the page shows them; empty when TMDB has nothing.</summary>
    public static string About(Person? p)
    {
        if (p == null) return "";
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(p.Birthday))
            parts.Add("Born " + p.Birthday.Trim() + (string.IsNullOrWhiteSpace(p.Birthplace) ? "" : " in " + p.Birthplace.Trim()));
        else if (!string.IsNullOrWhiteSpace(p.Birthplace)) parts.Add("Born in " + p.Birthplace.Trim());
        if (!string.IsNullOrWhiteSpace(p.Biography)) parts.Add(p.Biography.Trim());
        return string.Join("\n\n", parts);
    }
}
