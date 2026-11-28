using System.Text.RegularExpressions;
using Lumina.Settings;

namespace Lumina.Metadata;

/// <summary>
/// The language TMDB is asked for: titles, summaries, taglines, genres, episode names and the language of posters and logos.
/// A language and region pair such as pt-BR or zh-TW, as TMDB uses them; English is the default and the fallback for anything TMDB has not translated.
/// </summary>
public static partial class MetadataLanguage
{
    public const string Default = "en-US";
    public const string SettingKey = "library.metadataLanguage";

    /// <summary>The languages the Settings list offers, with the name in English and in the language itself.</summary>
    public static readonly Choice[] Choices = new[]
    {
        "en-US|English (United States)", "en-GB|English (United Kingdom)", "en-AU|English (Australia)", "en-CA|English (Canada)",
        "ar-SA|Arabic (العربية)", "bg-BG|Bulgarian (Български)", "ca-ES|Catalan (Català)", "cs-CZ|Czech (Čeština)", "da-DK|Danish (Dansk)",
        "de-DE|German (Deutsch)", "de-AT|German, Austria (Deutsch)", "de-CH|German, Switzerland (Deutsch)", "el-GR|Greek (Ελληνικά)",
        "es-ES|Spanish, Spain (Español)", "es-MX|Spanish, Mexico (Español)", "et-EE|Estonian (Eesti)", "fa-IR|Persian (فارسی)",
        "fi-FI|Finnish (Suomi)", "fr-FR|French, France (Français)", "fr-CA|French, Canada (Français)", "he-IL|Hebrew (עברית)",
        "hi-IN|Hindi (हिन्दी)", "hr-HR|Croatian (Hrvatski)", "hu-HU|Hungarian (Magyar)", "id-ID|Indonesian (Bahasa Indonesia)",
        "it-IT|Italian (Italiano)", "ja-JP|Japanese (日本語)", "ko-KR|Korean (한국어)", "lt-LT|Lithuanian (Lietuvių)", "lv-LV|Latvian (Latviešu)",
        "ms-MY|Malay (Bahasa Melayu)", "nb-NO|Norwegian (Norsk bokmål)", "nl-NL|Dutch (Nederlands)", "pl-PL|Polish (Polski)",
        "pt-BR|Portuguese, Brazil (Português)", "pt-PT|Portuguese, Portugal (Português)", "ro-RO|Romanian (Română)", "ru-RU|Russian (Русский)",
        "sk-SK|Slovak (Slovenčina)", "sl-SI|Slovenian (Slovenščina)", "sr-RS|Serbian (Српски)", "sv-SE|Swedish (Svenska)", "ta-IN|Tamil (தமிழ்)",
        "te-IN|Telugu (తెలుగు)", "th-TH|Thai (ไทย)", "tr-TR|Turkish (Türkçe)", "uk-UA|Ukrainian (Українська)", "vi-VN|Vietnamese (Tiếng Việt)",
        "zh-CN|Chinese, simplified (简体中文)", "zh-TW|Chinese, traditional (繁體中文)", "zh-HK|Chinese, Hong Kong (繁體中文)",
    }.Select(p => { var i = p.IndexOf('|'); return new Choice(p[..i], p[(i + 1)..]); }).ToArray();

    [GeneratedRegex(@"^[a-z]{2,3}-[A-Z]{2}$")]
    private static partial Regex Pair();

    /// <summary>A language and region pair TMDB takes ("pt-BR"), or the default for anything else, so a hand-edited setting can never break a request.</summary>
    public static string Normalize(string? value) => value is { } v && Pair().IsMatch(v.Trim()) ? v.Trim() : Default;

    /// <summary>The language chosen in Settings.</summary>
    public static string Current => Normalize(AppSettings.Get(SettingKey));

    /// <summary>The language part ("pt" of pt-BR), which is how TMDB names the language of a poster or logo.</summary>
    public static string Short(string lang) => Normalize(lang)[..Normalize(lang).IndexOf('-')];

    public static bool IsEnglish(string lang) => Short(lang) == "en";

    /// <summary>
    /// Languages for include_image_language: the chosen language first, then English, then pictures without a language (a logo or poster with no text).
    /// </summary>
    public static string ImageLanguages(string lang) => IsEnglish(lang) ? "en,null" : $"{Short(lang)},en,null";
}
