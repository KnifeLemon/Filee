// VobSub (.idx / .sub) reader: the pair of files DVD rips keep their subtitles in. The .sub holds the pictures of every
// language as an MPEG program stream (DvdSubtitleReader); the .idx is text that says which languages there are, the
// palette, and for each caption its time and where its picture starts in the .sub. The times come from the .idx: the
// .sub keeps the clock of the disc, which can be an hour off from the rip. People edit the .idx, as its own comments
// invite them to: lines are deleted, times changed and gaps inserted ("delay:").

using System.Globalization;
using System.Text.RegularExpressions;
using Filee.Engines.Media;

namespace Filee.Engines.Subtitles;

/// <summary>Reads VobSub subtitles: the index (<c>.idx</c>) and, by it, the pictures (<c>.sub</c>).</summary>
internal static partial class VobSubReader
{
    /// <summary>Largest .idx read, several times what 32 full languages take. Other programs' .idx files can be any size.</summary>
    internal const long MaxIndexBytes = 16L * 1024 * 1024;

    /// <summary>Largest .sub read, far above a film's pictures in every language a DVD can hold.</summary>
    internal const long MaxPictureBytes = 512L * 1024 * 1024;

    /// <summary>A DVD has at most 32 subtitle sub-streams.</summary>
    private const int MaxTracks = 32;

    /// <summary>MPEG time stamps count 90 ticks a millisecond.</summary>
    private const int TicksPerMillisecond = 90;

    /// <summary>The latest time a caption gets (1000 hours), whatever the file adds up to.</summary>
    private const long MaxMilliseconds = 1000L * 60 * 60 * 1000;

    /// <summary>A caption of the index: its time, and where its picture starts in the .sub.</summary>
    internal readonly record struct Entry(long Milliseconds, long Position);

    /// <summary>A language of the index; the track's index is its number in the .sub.</summary>
    internal sealed record Language(DvdSubtitles.Track Track, IReadOnlyList<Entry> Entries);

    /// <summary>The languages in the .idx <paramref name="text"/> that have captions; none when it isn't a VobSub index.</summary>
    public static IReadOnlyList<Language> ReadIndex(string text)
    {
        if (!text.StartsWith("# VobSub index file", StringComparison.OrdinalIgnoreCase))
            return [];
        var palette = DvdSubtitles.Palette(text);
        var languages = new List<(Language Language, List<Entry> Entries)>();
        List<Entry>? entries = null;
        long delay = 0;
        var count = 0;
        foreach (var line in text.Split('\n'))
        {
            if (IdLine().Match(line) is { Success: true } id)
            {
                // The delays before belong to the language before.
                delay = 0;
                var index = int.Parse(id.Groups["index"].Value, CultureInfo.InvariantCulture);
                entries = languages.Find(l => l.Language.Track.Index == index).Entries;
                if (entries is null && index < MaxTracks)
                {
                    entries = [];
                    var code = id.Groups["code"] is { Success: true } known ? known.Value : null;
                    languages.Add((new Language(new DvdSubtitles.Track(index, code, palette), entries), entries));
                }
            }
            else if (DelayLine().Match(line) is { Success: true } gap)
            {
                delay += gap.Groups["sign"].Value == "-" ? -Milliseconds(gap) : Milliseconds(gap);
            }
            else if (entries is not null && TimestampLine().Match(line) is { Success: true } entry)
            {
                if (++count > PgsReader.MaxCaptions)
                    break;
                entries.Add(new Entry(Math.Clamp(Milliseconds(entry) + delay, 0, MaxMilliseconds),
                    long.Parse(entry.Groups["position"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
            }
        }
        return [.. languages.Where(l => l.Entries.Count > 0).Select(l => l.Language)];
    }

    /// <summary>The captions of <paramref name="language"/>, its pictures taken from <paramref name="pictures"/> (the .sub).</summary>
    public static IEnumerable<PgsCaption> Read(byte[] pictures, Language language, CancellationToken cancellationToken = default) =>
        DvdSubtitleReader.Read(Units(pictures, language), language.Track.Palette, cancellationToken);

    /// <summary>
    /// The subpictures <paramref name="language"/> lists, with the times it gives them. An entry means the picture that
    /// starts in the first packet of the language at or after its position. One that points into a picture (MPlayer
    /// writes an entry for every packet with a time stamp) or past the end means none, and a picture without an entry
    /// was deleted from the index.
    /// </summary>
    private static IEnumerable<(long Pts, byte[] Unit)> Units(byte[] pictures, Language language)
    {
        var entries = language.Entries.OrderBy(e => e.Position).ToList();
        var next = 0;
        foreach (var unit in DvdSubtitleReader.Units(pictures, DvdSubtitleReader.FirstSubpicture + language.Track.Index))
        {
            while (next < entries.Count && entries[next].Position <= unit.Previous)
                next++;
            if (next == entries.Count)
                yield break;
            if (entries[next].Position <= unit.Start)
                yield return (entries[next].Milliseconds * TicksPerMillisecond, unit.Data);
        }
    }

    private static long Milliseconds(Match time) =>
        ((Number(time, "h") * 60 + Number(time, "m")) * 60 + Number(time, "s")) * 1000 + Number(time, "ms");

    private static long Number(Match match, string group) => long.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    /// <summary><c>id: en, index: 0</c>: the language of the entries that follow, and its number in the .sub. "--" is no language.</summary>
    [GeneratedRegex(@"^\s*id:(?>\s*)(?<code>[a-z]{2,3})?[^,]*,\s*index:\s*(?<index>[0-9]{1,4})", RegexOptions.IgnoreCase)]
    private static partial Regex IdLine();

    /// <summary><c>delay: -00:01:02:500</c>: added to the times that follow in this language, on top of earlier ones.</summary>
    [GeneratedRegex(@"^\s*delay:(?>\s*)(?<sign>[+-]?)(?>\s*)(?<h>[0-9]{1,4}):(?<m>[0-9]{1,2}):(?<s>[0-9]{1,2}):(?<ms>[0-9]{1,3})", RegexOptions.IgnoreCase)]
    private static partial Regex DelayLine();

    /// <summary><c>timestamp: 00:00:05:171, filepos: 000001800</c>: the time, and the position in hexadecimal.</summary>
    [GeneratedRegex(@"^\s*timestamp:\s*(?<h>[0-9]{1,4}):(?<m>[0-9]{1,2}):(?<s>[0-9]{1,2}):(?<ms>[0-9]{1,3})\s*,\s*filepos:\s*(?<position>[0-9a-f]{1,15})", RegexOptions.IgnoreCase)]
    private static partial Regex TimestampLine();
}
