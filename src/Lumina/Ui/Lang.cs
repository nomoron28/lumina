using System.IO;
using System.Text.Json;
using Lumina.Settings;
using Lumina.Windows;

namespace Lumina;

/// <summary>
/// Lumina's own words (menus, buttons, settings) in the language chosen in Settings, Interface. A language is one JSON file in the
/// <c>lang</c> folder beside the program (or in <c>lang</c> in Lumina's data folder, which wins): <c>{"Add to collection": "Ajouter à une collection"}</c>,
/// the English text as the key. Anything a file does not translate stays in English, so a half-finished translation is still usable.
/// Two optional keys describe the file: <c>_name</c> (the language's own name) and <c>_dir</c> ("rtl" for right-to-left languages).
/// </summary>
public static class Lang
{
    public const string SettingKey = "interface.language";
    public const string Auto = "auto";

    public sealed record Info(string Tag, string Name);

    static Dictionary<string, string>? _words;
    static string _tag = "en";
    static bool _rtl;
    static readonly object Gate = new();

    /// <summary>The words of a language file; a file that is not a JSON object of strings gives nothing, never an error.</summary>
    public static Dictionary<string, string> Parse(string? json)
    {
        var words = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json)) return words;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return words;
            foreach (var p in doc.RootElement.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } v) words[p.Name] = v;
        }
        catch (JsonException) { }
        return words;
    }

    /// <summary>A language tag is letters, digits and dashes only, because it becomes a file name.</summary>
    public static bool IsTag(string? s) => s is { Length: >= 2 and <= 12 } && s.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    static IEnumerable<string> Dirs() => new[] { Path.Combine(AppPaths.ProgramDir, "lang"), Path.Combine(AppPaths.Data, "lang") };

    /// <summary>English plus every language file found, by tag, the user's folder overriding the program's.</summary>
    public static List<Info> Available()
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in Dirs())
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir, "*.json"))
            {
                var tag = Path.GetFileNameWithoutExtension(f);
                if (!IsTag(tag) || tag.Equals("en", StringComparison.OrdinalIgnoreCase)) continue;
                try { found[tag] = Parse(File.ReadAllText(f)).GetValueOrDefault("_name") ?? tag; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return new[] { new Info("en", "English") }.Concat(found.OrderBy(k => k.Value, StringComparer.CurrentCultureIgnoreCase).Select(k => new Info(k.Key, k.Value))).ToList();
    }

    /// <summary>
    /// The language to use: the one chosen, or with "auto" the Windows display language (full tag first, then its language part: pt-BR, then pt).
    /// Anything that is not an available language is English.
    /// </summary>
    public static string Pick(string? chosen, IEnumerable<string> available, string windowsTag)
    {
        var have = available.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Try(string? t, out string tag) { tag = have.FirstOrDefault(h => h.Equals(t, StringComparison.OrdinalIgnoreCase)) ?? ""; return tag.Length > 0; }
        if (string.IsNullOrWhiteSpace(chosen) || chosen == Auto)
        {
            if (Try(windowsTag, out var full)) return full;
            var dash = windowsTag.IndexOf('-');
            if (dash > 0 && Try(windowsTag[..dash], out var part)) return part;
            return "en";
        }
        return Try(chosen, out var c) ? c : "en";
    }

    /// <summary>Use these words (for tests, and for a language loaded from a file).</summary>
    public static void Use(string tag, IReadOnlyDictionary<string, string> words)
    {
        lock (Gate)
        {
            _tag = tag;
            _words = new Dictionary<string, string>(words, StringComparer.Ordinal);
            _rtl = string.Equals(_words.GetValueOrDefault("_dir"), "rtl", StringComparison.OrdinalIgnoreCase);
        }
    }

    static void EnsureLoaded()
    {
        if (_words != null) return;
        lock (Gate)
        {
            if (_words != null) return;
            var tag = Pick(AppSettings.Get(SettingKey), Available().Select(i => i.Tag), System.Globalization.CultureInfo.CurrentUICulture.Name);
            var words = new Dictionary<string, string>(StringComparer.Ordinal);
            if (tag != "en")
                foreach (var dir in Dirs())   // the program's file first, the user's over it
                {
                    var f = Path.Combine(dir, tag + ".json");
                    try { if (File.Exists(f)) foreach (var kv in Parse(File.ReadAllText(f))) words[kv.Key] = kv.Value; }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            _tag = tag; _words = words;
            _rtl = string.Equals(words.GetValueOrDefault("_dir"), "rtl", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>The tag of the language in use ("en" when nothing else is chosen or found).</summary>
    public static string Tag { get { EnsureLoaded(); return _tag; } }

    public static bool IsRightToLeft { get { EnsureLoaded(); return _rtl; } }

    /// <summary>The text in the chosen language, or the English text it is keyed by.</summary>
    public static string T(string english)
    {
        if (string.IsNullOrEmpty(english)) return english;
        EnsureLoaded();
        return _words!.TryGetValue(english, out var t) ? t : english;
    }

    /// <summary>A translated format string filled in. A translation with a broken placeholder falls back to the English one rather than throwing.</summary>
    public static string F(string english, params object?[] args)
    {
        try { return string.Format(System.Globalization.CultureInfo.CurrentCulture, T(english), args); }
        catch (FormatException) { return string.Format(System.Globalization.CultureInfo.CurrentCulture, english, args); }
    }
}
