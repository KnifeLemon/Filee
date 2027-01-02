// Works out the language and display title of an external subtitle file for its track metadata: from the file's own
// declaration (WebVTT "Language:"), or else from the name it shares with the video ("movie.en.srt", "movie.ko-KR.srt",
// "english.srt"). FFmpeg writes the ISO 639-2 code players expect into the track's language tag.

using System.Globalization;

namespace Filee.Engines.Subtitles;

/// <summary>Resolved track metadata of one external subtitle file.</summary>
/// <param name="Language">ISO 639-2 code (e.g. <c>eng</c>, <c>kor</c>), or null when unknown.</param>
/// <param name="Title">Human-readable English title (e.g. <c>English</c>), or null.</param>
internal sealed record SubtitleTrackMetadata(string? Language, string? Title);

/// <summary>Finds a subtitle's track language and title from its declaration and its file name.</summary>
internal static class SubtitleLanguage
{
    // ISO 639-2 bibliographic codes that differ from the terminologic codes .NET returns.
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["alb"] = "sqi",
        ["arm"] = "hye",
        ["baq"] = "eus",
        ["bur"] = "mya",
        ["chi"] = "zho",
        ["cze"] = "ces",
        ["dut"] = "nld",
        ["fre"] = "fra",
        ["geo"] = "kat",
        ["ger"] = "deu",
        ["gre"] = "ell",
        ["ice"] = "isl",
        ["mac"] = "mkd",
        ["mao"] = "mri",
        ["may"] = "msa",
        ["per"] = "fas",
        ["rum"] = "ron",
        ["slo"] = "slk",
        ["tib"] = "bod",
        ["wel"] = "cym",
    };

    // File-name markers that are not languages ("movie.en.forced.srt", "movie.sdh.srt").
    private static readonly HashSet<string> Markers = new(StringComparer.OrdinalIgnoreCase)
    {
        "forced", "default", "full", "sdh", "cc", "sub", "subs", "subtitle", "subtitles", "caption", "captions", "dub", "dubbed",
    };

    private static readonly Lazy<(Dictionary<string, string> Iso3, Dictionary<string, (string Iso3, string Title)> Names)> Lookup =
        new(BuildLookup, LazyThreadSafetyMode.ExecutionAndPublication);

    private static (Dictionary<string, string> Iso3, Dictionary<string, (string Iso3, string Title)> Names) BuildLookup()
    {
        var iso3 = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var names = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        foreach (var language in Filee.Core.Presets.WhisperLanguages.All)
        {
            var culture = TryCulture(language.Code);
            var code = culture is not null && IsThreeLetters(culture.ThreeLetterISOLanguageName) ? culture.ThreeLetterISOLanguageName : language.Code;
            code = Aliases.GetValueOrDefault(code, code).ToLowerInvariant();
            iso3[language.Code] = code;
            names[language.Name] = (code, language.DisplayName);
            names[language.DisplayName] = (code, language.DisplayName);
        }
        foreach (var culture in TryAllCultures())
        {
            if (culture.Name.Length == 0)
                continue;
            var code = Aliases.GetValueOrDefault(culture.ThreeLetterISOLanguageName, culture.ThreeLetterISOLanguageName);
            if (!IsThreeLetters(code))
                continue;
            code = code.ToLowerInvariant();
            if (!iso3.ContainsKey(culture.Name))
                iso3[culture.Name] = code;
            if (!iso3.ContainsKey(code))
                iso3[code] = code;
            // A neutral culture's English name ("Korean") is the title players show for a track tagged kor.
            if (culture.IsNeutralCulture && !names.ContainsKey(culture.EnglishName))
                names[culture.EnglishName] = (code, culture.EnglishName);
        }
        return (iso3, names);
    }

    private static IEnumerable<CultureInfo> TryAllCultures()
    {
        try
        {
            return CultureInfo.GetCultures(CultureTypes.AllCultures);
        }
        catch (Exception ex) when (ex is CultureNotFoundException or ArgumentException)
        {
            return [];
        }
    }

    private static CultureInfo? TryCulture(string name)
    {
        try
        {
            return CultureInfo.GetCultureInfo(name);
        }
        catch (Exception ex) when (ex is CultureNotFoundException or ArgumentException)
        {
            return null;
        }
    }

    private static string RegionTitle(CultureInfo culture)
    {
        // Culture data for the region's English name differs between Windows (NLS) and Linux/macOS (ICU): ko-KR is
        // "Korean (Korea)" on one and "Korean (South Korea)" on the other, and RegionInfo.EnglishName follows the same
        // split ("Korea" vs "South Korea"). Normalise the one known difference so the title is the same on every OS.
        var language = culture.EnglishName;
        var paren = language.IndexOf(" (", StringComparison.Ordinal);
        if (paren >= 0)
            language = language[..paren];
        try
        {
            var region = new RegionInfo(culture.Name).EnglishName;
            if (string.Equals(region, "South Korea", StringComparison.Ordinal))
                region = "Korea";
            if (!string.IsNullOrWhiteSpace(region))
                return $"{language} ({region})";
        }
        catch (ArgumentException)
        {
            // Cultures without a region have no title beyond the language itself.
        }
        return culture.EnglishName;
    }

    private static bool IsThreeLetters(string? value) =>
        value is { Length: 3 } && value.All(char.IsAsciiLetter);

    /// <summary>
    /// Resolves the track metadata of <paramref name="subtitlePath"/> for <paramref name="videoPath"/>. A language
    /// declared in the file (<paramref name="declaredLanguage"/>) wins; otherwise a suffix or token of the file name
    /// (<c>movie.en.srt</c>, <c>movie.en-US.srt</c>, <c>english.srt</c>) is used. When no language is known,
    /// <paramref name="fallbackTitle"/> names the track if it has one.
    /// </summary>
    public static SubtitleTrackMetadata Resolve(string subtitlePath, string videoPath, string? declaredLanguage, string? fallbackTitle = null)
    {
        var (iso3, names) = Lookup.Value;
        if (ResolveToken(declaredLanguage, iso3, names) is { } fromContent)
            return new(fromContent.Code, fromContent.Title);

        var videoBase = Path.GetFileNameWithoutExtension(videoPath);
        var subtitleBase = Path.GetFileNameWithoutExtension(subtitlePath);
        var prefixed = subtitleBase.Length > videoBase.Length
            && subtitleBase.StartsWith(videoBase, StringComparison.OrdinalIgnoreCase)
            && subtitleBase[videoBase.Length] is '.' or '_' or '-' or ' ';
        var tail = prefixed ? subtitleBase[(videoBase.Length + 1)..] : "";
        foreach (var candidate in Candidates(prefixed ? tail : subtitleBase))
        {
            if (ResolveToken(candidate, iso3, names) is { } fromName)
                return new(fromName.Code, fromName.Title);
        }

        // No language: a descriptive suffix or a different file name still makes a useful track title.
        var title = !string.IsNullOrWhiteSpace(tail) && !Markers.Contains(tail) ? tail
            : !prefixed && subtitleBase.Length > 0 && !string.Equals(subtitleBase, videoBase, StringComparison.OrdinalIgnoreCase) ? subtitleBase
            : fallbackTitle;
        return new(null, string.IsNullOrWhiteSpace(title) ? null : title);
    }

    private static IEnumerable<string> Candidates(string text)
    {
        var trimmed = text.Trim(' ', '.', '_', '-');
        if (trimmed.Length == 0)
            yield break;
        yield return trimmed;
        // Chunks split at dots, underscores and spaces keep region codes ("en-US", "pt-BR", "zh-Hans") whole; a '-' on
        // its own can still separate a marker ("en-forced").
        foreach (var chunk in trimmed.Split(['.', '_', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (chunk.Length == 0)
                continue;
            if (!chunk.Contains('-'))
            {
                yield return chunk;
                continue;
            }
            yield return chunk;
            foreach (var part in chunk.Split('-', StringSplitOptions.RemoveEmptyEntries))
                yield return part;
        }
    }

    private static (string Code, string Title)? ResolveToken(string? token, Dictionary<string, string> iso3,
        Dictionary<string, (string Iso3, string Title)> names)
    {
        if (string.IsNullOrWhiteSpace(token))
            return null;
        var key = token.Trim(' ', '.', '_', '-', '[', ']', '(', ')');
        if (key.Length == 0 || Markers.Contains(key) || key.Equals("und", StringComparison.OrdinalIgnoreCase))
            return null;
        // "en-US", "ko-KR", "zh-Hans": case-normalise to the culture name the lookup uses.
        if (CultureName(key) is { } name && iso3.TryGetValue(name, out var iso))
        {
            var culture = TryCulture(name);
            var title = culture is { } c && name.Contains('-', StringComparison.Ordinal) ? RegionTitle(c) : null;
            title ??= names.Values.FirstOrDefault(n => n.Iso3 == iso).Title ?? iso;
            return (iso, title);
        }
        var alias = Aliases.GetValueOrDefault(key, key);
        if (iso3.TryGetValue(alias, out iso))
        {
            // A two-letter code names the language itself; a three-letter code or its bibliographic alias too.
            var title = names.Values.FirstOrDefault(n => n.Iso3 == iso).Title ?? iso;
            return (iso, title);
        }
        if (names.TryGetValue(key, out var named))
            return named;
        return null;
    }

    private static string? CultureName(string key)
    {
        if (key.Length == 2 && key.All(char.IsAsciiLetter))
            return key.ToLowerInvariant();
        if (key.Length >= 4 && key.Contains('-', StringComparison.Ordinal))
        {
            var parts = key.Split('-');
            if (parts.All(part => part.Length is >= 2 and <= 8 && part.All(char.IsAsciiLetterOrDigit)))
            {
                var normalized = parts[0].ToLowerInvariant() + "-" + string.Join('-', parts.Skip(1).Select(part =>
                    part.Length == 4 ? char.ToUpperInvariant(part[0]) + part[1..].ToLowerInvariant() : part.ToUpperInvariant()));
                return normalized;
            }
        }
        return null;
    }
}
