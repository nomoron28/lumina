namespace Lumina.Player;

/// <summary>Anime plays with its Japanese voices and subtitles in the viewer's language, whatever the general language preferences say.</summary>
public static class AnimeTracks
{
    public const string Audio = "ja,jpn";

    /// <summary>The subtitle languages to prefer: the viewer's own list (Settings, Playback), or English when there is none.</summary>
    public static string Subtitles(string? preferred) => string.IsNullOrWhiteSpace(preferred) ? "en,eng" : preferred.Trim();
}
