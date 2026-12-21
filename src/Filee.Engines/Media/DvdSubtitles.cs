// The subtitles of a DVD title (.iso). They are pictures, so FFmpeg can't turn them into text: it copies each track
// chosen, as it lies on the disc, into an MPEG program stream (one read of the title for all of them). Juanvert has
// no OCR engine to read those pictures (Kelompok 6b); probing, choosing and extracting the tracks stay for the DVD
// window and for keeping them in MKV. ffprobe gives each track's language and the title's palette (the "palette:"
// extradata of the dvdvideo demuxer, already in RGB). The tracks: those ticked in the "Choose the DVD title" window;
// without the window (the command line, a watch folder) those in the preset's language, or the first one.

using System.Globalization;
using System.Text;
using System.Text.Json;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Media;

internal static class DvdSubtitles
{
    /// <summary>FFmpeg's name for DVD subtitles.</summary>
    internal const string Codec = "dvd_subtitle";

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMinutes(1);

    /// <summary>A subtitle track of the title: its stream index, language (as the disc says it) and palette (0xRRGGBB).</summary>
    internal sealed record Track(int Index, string? Language, IReadOnlyList<uint> Palette);

    /// <summary>The DVD subtitle tracks of <paramref name="input"/> (a title made by MediaInput) and the title's length.</summary>
    public static async Task<(IReadOnlyList<Track> Tracks, TimeSpan Length)> ProbeAsync(string ffprobe, string input, CancellationToken cancellationToken)
    {
        var result = await ProcessRunner.RunAsync(ffprobe,
            ["-hide_banner", "-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-show_data", "-select_streams", "s",
             .. MediaInput.Open(input)], ProbeTimeout, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            var reason = FfmpegRunner.Summarize(result.StandardError);
            throw new InvalidOperationException($"FFmpeg cannot read this DVD title{(reason.Length > 0 ? ": " + reason : ".")}");
        }
        return Parse(result.StandardOutput);
    }

    /// <summary>The DVD subtitle tracks and the length in ffprobe's JSON (streams with their extradata, and the format).</summary>
    internal static (IReadOnlyList<Track> Tracks, TimeSpan Length) Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var tracks = new List<Track>();
        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var stream in streams.EnumerateArray())
            {
                if (!stream.TryGetProperty("codec_name", out var codec) || codec.GetString() != Codec
                    || !stream.TryGetProperty("index", out var index))
                    continue;
                string? language = null;
                if (stream.TryGetProperty("tags", out var tags) && tags.TryGetProperty("language", out var tag))
                    language = tag.GetString();
                var extradata = stream.TryGetProperty("extradata", out var data) ? Unhex(data.GetString()) : "";
                tracks.Add(new Track(index.GetInt32(), language, Palette(extradata)));
            }
        }
        var length = TimeSpan.Zero;
        if (root.TryGetProperty("format", out var format) && format.TryGetProperty("duration", out var duration)
            && double.TryParse(duration.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            length = TimeSpan.FromSeconds(seconds);
        return (tracks, length);
    }

    /// <summary>
    /// The text of ffprobe's hex dump of extradata (<c>00000000: 7061 6c65 …  palette…</c>): the hex columns of each
    /// line, read as ASCII.
    /// </summary>
    internal static string Unhex(string? dump)
    {
        if (string.IsNullOrEmpty(dump))
            return "";
        var bytes = new List<byte>();
        foreach (var line in dump.Split('\n'))
        {
            var colon = line.IndexOf(": ", StringComparison.Ordinal);
            if (colon < 0)
                continue;
            // The hex columns end where the ASCII column starts, after two spaces.
            var hex = line[(colon + 2)..];
            var gap = hex.IndexOf("  ", StringComparison.Ordinal);
            if (gap >= 0)
                hex = hex[..gap];
            hex = hex.Replace(" ", "", StringComparison.Ordinal);
            for (var i = 0; i + 1 < hex.Length; i += 2)
            {
                if (byte.TryParse(hex.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
                    bytes.Add(b);
            }
        }
        return Encoding.ASCII.GetString([.. bytes]);
    }

    /// <summary>The 16 colours of a <c>palette: rrggbb, rrggbb, …</c> line (VobSub .idx style), empty without one.</summary>
    internal static IReadOnlyList<uint> Palette(string extradata)
    {
        foreach (var line in extradata.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("palette:", StringComparison.OrdinalIgnoreCase))
                continue;
            var colors = new List<uint>();
            foreach (var entry in trimmed["palette:".Length..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (uint.TryParse(entry, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var color))
                    colors.Add(color & 0xFFFFFF);
            }
            return colors;
        }
        return [];
    }

    /// <summary>
    /// The tracks to read: those ticked in the "Choose the DVD title" window (<paramref name="choice"/>), else
    /// <see cref="Preselected"/>.
    /// </summary>
    public static IReadOnlyList<Track> Chosen(IReadOnlyList<Track> tracks, DvdChoice? choice, IEnumerable<string> ocrLanguages) =>
        choice is null
            ? [.. Preselected(tracks.Select(t => t.Language).ToList(), ocrLanguages).Select(i => tracks[i])]
            : [.. tracks.Where(t => choice.SubtitleTracks.Contains(t.Index))];

    /// <summary>
    /// Which of the tracks (by their languages, as the disc gives them) are read when nobody chose: those in one of the
    /// preset's languages (terminology codes, <c>fra</c>), else the first. None when there is no track.
    /// </summary>
    public static IReadOnlyList<int> Preselected(IReadOnlyList<string?> languages, IEnumerable<string> ocrLanguages)
    {
        var wanted = ocrLanguages.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var matching = Enumerable.Range(0, languages.Count).Where(i => OcrLanguageOf(languages[i]) is { } code && wanted.Contains(code)).ToList();
        return matching.Count > 0 ? matching : languages.Count > 0 ? [0] : [];
    }

    /// <summary>
    /// The terminology code (<c>fra</c>) of a DVD track's language (ISO 639-2, the bibliographic <c>fre</c> or
    /// terminology <c>fra</c> form, or ISO 639-1 <c>fr</c>); null for none or an unknown two-letter code. No longer
    /// checked against Tesseract's language list (the OCR engine is gone, Kelompok 6b): callers compare the code
    /// with the languages they want, so an unlisted code simply matches nothing.
    /// </summary>
    public static string? OcrLanguageOf(string? language)
    {
        if (TerminologyCode(language) is not { } code)
            return null;
        if (code.Length == 2)
        {
            var culture = CultureInfo.GetCultures(CultureTypes.NeutralCultures)
                .FirstOrDefault(c => c.TwoLetterISOLanguageName.Equals(code, StringComparison.OrdinalIgnoreCase));
            if (culture is null || culture.Equals(CultureInfo.InvariantCulture))
                return null;
            code = culture.ThreeLetterISOLanguageName;
        }
        return code;
    }

    /// <summary>
    /// A DVD's language code in lower case, its ISO 639-2 bibliographic form (<c>fre</c>, what DVDs and FFmpeg use)
    /// turned into the terminology one (<c>fra</c>, what .NET and Tesseract use); null for none or an unknown language.
    /// </summary>
    public static string? TerminologyCode(string? code)
    {
        if (string.IsNullOrEmpty(code) || code is "und" or "unk")
            return null;
        code = code.ToLowerInvariant();
        return Bibliographic.TryGetValue(code, out var terminology) ? terminology : code;
    }

    /// <summary>ISO 639-2 codes whose bibliographic form differs from the terminology one.</summary>
    private static readonly Dictionary<string, string> Bibliographic = new()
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

    /// <summary>
    /// The end of each output's name when several tracks are read: <c>.eng</c>, <c>.fre</c>, as players find a film's
    /// subtitles by language (<c>Film.fre.srt</c>). Nulls for one track: its file is named like the disc.
    /// </summary>
    public static IReadOnlyList<string?> Suffixes(IReadOnlyList<Track> tracks)
    {
        if (tracks.Count < 2)
            return [.. tracks.Select(_ => (string?)null)];
        // A language read twice is numbered every time (.fre1, .fre2), so neither looks like the only one; so is a
        // track without a language (.track1).
        var names = tracks.Select(t => TerminologyCode(t.Language) is null ? "track" : t.Language!.ToLowerInvariant()).ToList();
        var total = names.CountBy(n => n).ToDictionary();
        var seen = new Dictionary<string, int>();
        var suffixes = new List<string?>(tracks.Count);
        foreach (var name in names)
        {
            var count = seen[name] = seen.GetValueOrDefault(name) + 1;
            suffixes.Add(total[name] == 1 && name != "track" ? "." + name : $".{name}{count}");
        }
        return suffixes;
    }

    /// <summary>
    /// FFmpeg's arguments that copy <paramref name="tracks"/> of <paramref name="input"/> each into its MPEG program
    /// stream in <paramref name="outputs"/>, with the time stamps of the title (no mux delay or preload added).
    /// </summary>
    internal static List<string> ExtractArguments(string input, IReadOnlyList<Track> tracks, IReadOnlyList<string> outputs)
    {
        List<string> arguments = [.. MediaEncoding.Common, "-progress", "pipe:1", "-i", input];
        for (var i = 0; i < tracks.Count; i++)
            arguments.AddRange(["-map", $"0:{tracks[i].Index}", "-c", "copy", "-f", "vob", "-muxpreload", "0", "-muxdelay", "0", outputs[i]]);
        return arguments;
    }

    /// <summary>
    /// Copies <paramref name="tracks"/> of the title <paramref name="input"/> into <paramref name="folder"/> in one read
    /// of the title, and returns the files in the same order. FFmpeg reads the whole title, so this takes about as long
    /// as reading the disc; <paramref name="progress"/> follows it from 0 to 1.
    /// </summary>
    public static async Task<IReadOnlyList<string>> ExtractAsync(string ffmpeg, string input, IReadOnlyList<Track> tracks, string folder,
        TimeSpan length, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(folder);
        var outputs = tracks.Select(t => Path.Combine(folder, $"track-{t.Index}.vob")).ToList();
        var result = await FfmpegRunner.RunAsync(ffmpeg, ExtractArguments(input, tracks, outputs),
            seconds => progress?.Report(length > TimeSpan.Zero ? Math.Clamp(seconds / length.TotalSeconds, 0, 1) : 0),
            cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            var reason = FfmpegRunner.Summarize(result.StandardError);
            throw new InvalidOperationException($"FFmpeg couldn't copy the DVD subtitles{(reason.Length > 0 ? ": " + reason : ".")}");
        }
        progress?.Report(1);
        return outputs;
    }
}
