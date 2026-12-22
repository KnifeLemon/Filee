// Reads Final Cut Pro X XML (.fcpxml, versions 1.6–1.11) and writes Final Cut Pro 7 XML (<xmeml version="4">,
// the .xml format Adobe Premiere Pro and DaVinci Resolve import), without external tools or packages (#588).

using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Media;

/// <summary>Exact rational time in seconds, as FCPXML writes it (for example <c>1001/30000s</c> or <c>5s</c>).</summary>
internal readonly record struct RationalTime : IComparable<RationalTime>
{
    public static readonly RationalTime Zero = new(0, 1);

    public long Numerator { get; }
    public long Denominator { get; }

    public RationalTime(long numerator, long denominator)
    {
        if (denominator <= 0)
            throw new ArgumentOutOfRangeException(nameof(denominator), "Denominator must be positive.");
        if (numerator == 0)
        {
            Numerator = 0;
            Denominator = 1;
            return;
        }
        var gcd = Gcd(numerator < 0 ? -(Int128)numerator : (Int128)numerator, (Int128)denominator);
        Numerator = (long)((Int128)numerator / gcd);
        Denominator = (long)((Int128)denominator / gcd);
    }

    /// <summary>
    /// Parses an FCPXML rational time string such as <c>"1001/30000s"</c>, <c>"3600s"</c> or <c>"0s"</c>.
    /// Returns <see cref="Zero"/> when <paramref name="text"/> is null or empty and <paramref name="required"/> is false.
    /// </summary>
    public static RationalTime Parse(string? text, bool required = false)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            if (required)
                throw new ConversionRefusedException("error.fcpxml_malformed_time", text?.Trim());
            return Zero;
        }

        var trimmed = text.Trim();
        if (trimmed.Length < 2 || trimmed[^1] != 's')
            throw new ConversionRefusedException("error.fcpxml_malformed_time", trimmed);

        var body = trimmed[..^1];
        var slash = body.IndexOf('/');
        if (slash >= 0)
        {
            if (body.IndexOf('/', slash + 1) >= 0)
                throw new ConversionRefusedException("error.fcpxml_malformed_time", trimmed);
            if (!long.TryParse(body.AsSpan(0, slash), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var num)
                || !long.TryParse(body.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var den)
                || den <= 0)
                throw new ConversionRefusedException("error.fcpxml_malformed_time", trimmed);
            return new RationalTime(num, den);
        }

        if (body.Contains('.'))
        {
            if (!decimal.TryParse(body, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var dec))
                throw new ConversionRefusedException("error.fcpxml_malformed_time", trimmed);
            return FromDecimal(dec, trimmed);
        }

        if (!long.TryParse(body, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seconds))
            throw new ConversionRefusedException("error.fcpxml_malformed_time", trimmed);
        return new RationalTime(seconds, 1);
    }

    private static RationalTime FromDecimal(decimal value, string raw)
    {
        if (value == 0m)
            return Zero;
        try
        {
            var bits = decimal.GetBits(value);
            var scale = (bits[3] >> 16) & 0x7F;
            Int128 den = 1;
            for (var i = 0; i < scale; i++)
                den *= 10;
            var negative = value < 0m;
            var abs = Math.Abs(value);
            var scaled = decimal.Truncate(abs * (decimal)den);
            if (scaled > long.MaxValue)
                throw new ConversionRefusedException("error.fcpxml_malformed_time", raw);
            var num = (Int128)(long)scaled;
            var gcd = Gcd(num, den);
            num /= gcd;
            den /= gcd;
            if (num > long.MaxValue || den > long.MaxValue)
                throw new ConversionRefusedException("error.fcpxml_malformed_time", raw);
            return new RationalTime(negative ? -(long)num : (long)num, (long)den);
        }
        catch (OverflowException)
        {
            throw new ConversionRefusedException("error.fcpxml_malformed_time", raw);
        }
    }

    /// <summary>Rounds this time to the nearest whole frame of <paramref name="frameDuration"/> (half away from zero).</summary>
    public long ToFrames(RationalTime frameDuration)
    {
        if (frameDuration.Numerator <= 0 || frameDuration.Denominator <= 0)
            throw new ConversionRefusedException("error.fcpxml_malformed_time", "frameDuration");
        var num = (Int128)Numerator * frameDuration.Denominator;
        var den = (Int128)Denominator * frameDuration.Numerator;
        if (num >= 0)
            return (long)((num * 2 + den) / (den * 2));
        return -(long)(((-num) * 2 + den) / (den * 2));
    }

    public int CompareTo(RationalTime other) =>
        ((Int128)Numerator * other.Denominator).CompareTo((Int128)other.Numerator * Denominator);

    public static bool operator <(RationalTime a, RationalTime b) => a.CompareTo(b) < 0;
    public static bool operator >(RationalTime a, RationalTime b) => a.CompareTo(b) > 0;
    public static bool operator <=(RationalTime a, RationalTime b) => a.CompareTo(b) <= 0;
    public static bool operator >=(RationalTime a, RationalTime b) => a.CompareTo(b) >= 0;

    public static RationalTime operator +(RationalTime a, RationalTime b) =>
        Reduce((Int128)a.Numerator * b.Denominator + (Int128)b.Numerator * a.Denominator,
            (Int128)a.Denominator * b.Denominator);

    public static RationalTime operator -(RationalTime a, RationalTime b) =>
        Reduce((Int128)a.Numerator * b.Denominator - (Int128)b.Numerator * a.Denominator,
            (Int128)a.Denominator * b.Denominator);

    private static RationalTime Reduce(Int128 num, Int128 den)
    {
        if (num == 0)
            return Zero;
        var abs = num < 0 ? -num : num;
        var gcd = Gcd(abs, den);
        num /= gcd;
        den /= gcd;
        // If combining very different denominators still overflows long, approximate to nanosecond precision.
        if (num > long.MaxValue || num < long.MinValue || den > long.MaxValue)
        {
            const long nano = 1_000_000_000L;
            var scaled = num * nano / den;
            return new RationalTime((long)Math.Clamp((double)scaled, long.MinValue, long.MaxValue), nano);
        }
        return new RationalTime((long)num, (long)den);
    }

    private static Int128 Gcd(Int128 a, Int128 b)
    {
        while (b != 0)
        {
            var t = a % b;
            a = b;
            b = t;
        }
        return a == 0 ? 1 : a;
    }
}

/// <summary>Final Cut Pro 7 frame rate (<c>timebase</c> + <c>ntsc</c> flag).</summary>
internal readonly record struct FcpRate(int Timebase, bool Ntsc)
{
    /// <summary>Derives an FCP7 <c>timebase</c> and <c>ntsc</c> flag from an FCPXML <c>frameDuration</c>.</summary>
    public static FcpRate FromFrameDuration(RationalTime frameDuration)
    {
        if (frameDuration.Numerator <= 0 || frameDuration.Denominator <= 0)
            throw new ConversionRefusedException("error.fcpxml_malformed_time", "frameDuration");

        return (frameDuration.Numerator, frameDuration.Denominator) switch
        {
            (1001, 24000) => new(24, true),
            (1, 24) => new(24, false),
            (1, 25) => new(25, false),
            (1001, 30000) or (100, 2997) => new(30, true),
            (1, 30) => new(30, false),
            (1, 50) => new(50, false),
            (1001, 60000) or (100, 5994) => new(60, true),
            (1, 60) => new(60, false),
            _ => Approximate(frameDuration),
        };
    }

    private static FcpRate Approximate(RationalTime frameDuration)
    {
        var fps = (double)frameDuration.Denominator / frameDuration.Numerator;
        if (!double.IsFinite(fps) || fps <= 0)
            throw new ConversionRefusedException("error.fcpxml_malformed_time", "frameDuration");
        var scaled = fps * 1.001;
        var ntscBase = Math.Round(scaled);
        var plainBase = Math.Round(fps);
        if (ntscBase >= 1 && Math.Abs(scaled - ntscBase) < 0.01 && Math.Abs(fps - plainBase) > 0.01)
            return new((int)ntscBase, true);
        return new(Math.Max(1, (int)plainBase), false);
    }
}

/// <summary>Parses FCPXML timelines and renders Final Cut Pro 7 XML (<c>&lt;xmeml version="4"&gt;</c>).</summary>
internal static class FcpXml
{
    private const int DefaultWidth = 1920;
    private const int DefaultHeight = 1080;
    private const int DefaultAudioRate = 48000;
    private const int MaxAudioChannels = 8;

    /// <summary>
    /// How deep clips connected to connected clips are followed. Real timelines nest a few levels; the recursion must end
    /// well before the stack does, which can't be caught.
    /// </summary>
    private const int MaxNesting = 64;

    private static readonly RationalTime DefaultFrameDuration = new(1, 30);

    internal sealed record FormatResource(string Id, RationalTime FrameDuration, int Width, int Height, string? Name);

    internal sealed record AssetResource(
        string Id,
        string Name,
        string Src,
        RationalTime Start,
        RationalTime Duration,
        string? FormatId,
        bool HasVideo,
        bool HasAudio,
        int AudioChannels,
        int AudioRate);

    internal sealed record MediaResource(string Id, string Name, RationalTime Duration, string? FormatId);

    internal sealed record TimelineClip(
        string Name,
        int Lane,
        long StartFrame,
        long EndFrame,
        long InFrame,
        long OutFrame,
        bool Enabled,
        AssetResource? VideoAsset,
        AssetResource? AudioAsset,
        long AudioInFrame,
        long AudioOutFrame,
        int AudioChannels);

    internal sealed record Timeline(
        string Name,
        FormatResource Format,
        IReadOnlyDictionary<string, FormatResource> Formats,
        RationalTime TcStart,
        bool DropFrame,
        long DurationFrames,
        int AudioRate,
        int AudioChannels,
        IReadOnlyList<TimelineClip> Clips,
        bool ClipsLeftOut = false);

    /// <summary>Half-open sequence timeline window <c>[Start, End)</c> that clips inside a container are trimmed to.</summary>
    private readonly record struct TimeWindow(RationalTime Start, RationalTime End)
    {
        public TimeWindow Intersect(TimeWindow other) =>
            new(Start > other.Start ? Start : other.Start, End < other.End ? End : other.End);
    }

    /// <summary>What the walk through a timeline keeps track of.</summary>
    private sealed class Walk
    {
        public int Depth { get; set; }

        /// <summary>A clip was met that Final Cut Pro 7 XML gets nothing for: the user is told.</summary>
        public bool LeftOut { get; set; }
    }

    /// <summary>
    /// Reads an FCPXML file (1.6–1.11) and converts its first project sequence into Final Cut Pro 7 XML.
    /// <paramref name="notice"/> hears, as a localization key, that some clips were left out.
    /// </summary>
    public static string ConvertFile(string path, CancellationToken cancellationToken = default, Action<string>? notice = null)
    {
        var timeline = ReadFile(path, cancellationToken);
        if (timeline.ClipsLeftOut)
            notice?.Invoke("notice.fcpxml_clips_left_out");
        return WriteFcp7Xml(timeline, cancellationToken);
    }

    /// <summary>Reads an FCPXML file safely (DTDs ignored, no external entities, bounded size and depth).</summary>
    internal static Timeline ReadFile(string path, CancellationToken cancellationToken = default)
    {
        XDocument doc;
        try
        {
            doc = BoundedXml.File(path, LoadOptions.None, DtdProcessing.Ignore);
        }
        catch (ConversionRefusedException)
        {
            throw;
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException)
        {
            throw new ConversionRefusedException("error.fcpxml_not_fcpxml");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var defaultName = Path.GetFileNameWithoutExtension(path);
        return ParseDocument(doc, string.IsNullOrWhiteSpace(defaultName) ? "Sequence 1" : defaultName, cancellationToken);
    }

    /// <summary>Parses a loaded FCPXML <see cref="XDocument"/> into a normalized timeline.</summary>
    internal static Timeline ParseDocument(XDocument doc, string fallbackName, CancellationToken cancellationToken = default)
    {
        var root = doc.Root;
        if (root is null || !root.Name.LocalName.Equals("fcpxml", StringComparison.Ordinal))
            throw new ConversionRefusedException("error.fcpxml_not_fcpxml");

        ValidateVersion(root.Attribute("version")?.Value);

        var (formats, assets, mediaResources) = ParseResources(root.Element("resources"));
        var (projectName, sequence) = FindFirstSequence(root);
        if (sequence is null)
            throw new ConversionRefusedException("error.fcpxml_no_sequence");

        cancellationToken.ThrowIfCancellationRequested();

        var seqFormat = ResolveFormat(sequence.Attribute("format")?.Value, formats);
        var frameDuration = seqFormat.FrameDuration;
        var tcStart = RationalTime.Parse(sequence.Attribute("tcStart")?.Value);
        var dropFrame = string.Equals(sequence.Attribute("tcFormat")?.Value, "DF", StringComparison.OrdinalIgnoreCase);
        var seqAudioRate = ParseAudioRate(sequence.Attribute("audioRate")?.Value, DefaultAudioRate);
        var seqAudioChannels = string.Equals(sequence.Attribute("audioLayout")?.Value, "mono", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
        var declaredDuration = RationalTime.Parse(sequence.Attribute("duration")?.Value);

        var clips = new List<TimelineClip>();
        var walk = new Walk();
        var syntheticAssets = new Dictionary<string, AssetResource>(StringComparer.Ordinal);
        var spine = sequence.Element("spine");
        if (spine is not null)
        {
            var cursor = tcStart;
            foreach (var element in spine.Elements())
            {
                cancellationToken.ThrowIfCancellationRequested();
                cursor = ParseSpineItem(element, cursor, tcStart, frameDuration, assets, mediaResources, syntheticAssets, seqFormat, clips, walk, lane: 0);
            }
        }

        var maxEnd = clips.Count > 0 ? clips.Max(c => c.EndFrame) : 0;
        var declaredFrames = declaredDuration.Numerator > 0 ? declaredDuration.ToFrames(frameDuration) : 0;
        var durationFrames = Math.Max(declaredFrames, maxEnd);

        var name = !string.IsNullOrWhiteSpace(projectName) ? projectName : fallbackName;
        return new Timeline(name, seqFormat, formats, tcStart, dropFrame, durationFrames, seqAudioRate, seqAudioChannels, clips, walk.LeftOut);
    }

    private static void ValidateVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
            return;
        var trimmed = version.Trim();
        var parts = trimmed.Split('.');
        if (parts.Length < 2
            || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || major != 1 || minor < 6)
            throw new ConversionRefusedException("error.fcpxml_unsupported_version", trimmed);
    }

    private static (Dictionary<string, FormatResource> Formats, Dictionary<string, AssetResource> Assets, Dictionary<string, MediaResource> Media)
        ParseResources(XElement? resources)
    {
        var formats = new Dictionary<string, FormatResource>(StringComparer.Ordinal);
        var assets = new Dictionary<string, AssetResource>(StringComparer.Ordinal);
        var media = new Dictionary<string, MediaResource>(StringComparer.Ordinal);
        if (resources is null)
            return (formats, assets, media);

        foreach (var element in resources.Elements())
        {
            switch (element.Name.LocalName)
            {
                case "format":
                    {
                        var id = element.Attribute("id")?.Value;
                        if (string.IsNullOrWhiteSpace(id))
                            continue;
                        var fdText = element.Attribute("frameDuration")?.Value;
                        var frameDuration = string.IsNullOrWhiteSpace(fdText) ? FrameDurationFromName(element.Attribute("name")?.Value) : RationalTime.Parse(fdText, required: true);
                        if (frameDuration.Numerator <= 0)
                            throw new ConversionRefusedException("error.fcpxml_malformed_time", fdText);
                        var width = ParsePositiveInt(element.Attribute("width")?.Value, DefaultWidth);
                        var height = ParsePositiveInt(element.Attribute("height")?.Value, DefaultHeight);
                        formats[id] = new FormatResource(id, frameDuration, width, height, element.Attribute("name")?.Value);
                        break;
                    }
                case "asset":
                    {
                        var id = element.Attribute("id")?.Value;
                        if (string.IsNullOrWhiteSpace(id))
                            continue;
                        var src = ResolveAssetSrc(element);
                        var start = RationalTime.Parse(element.Attribute("start")?.Value);
                        var duration = RationalTime.Parse(element.Attribute("duration")?.Value);
                        var formatId = element.Attribute("format")?.Value;
                        var hasVideoAttr = element.Attribute("hasVideo")?.Value;
                        var hasAudioAttr = element.Attribute("hasAudio")?.Value;
                        var audioChannelsAttr = element.Attribute("audioChannels")?.Value;
                        var audioRateAttr = element.Attribute("audioRate")?.Value;

                        bool hasVideo;
                        bool hasAudio;
                        if (hasVideoAttr is null && hasAudioAttr is null)
                        {
                            hasAudio = !string.IsNullOrWhiteSpace(audioChannelsAttr) || !string.IsNullOrWhiteSpace(audioRateAttr);
                            hasVideo = !string.IsNullOrWhiteSpace(formatId) || !hasAudio;
                        }
                        else
                        {
                            hasVideo = IsTruthy(hasVideoAttr);
                            hasAudio = IsTruthy(hasAudioAttr);
                        }

                        var audioChannels = hasAudio
                            ? Math.Clamp(ParsePositiveInt(audioChannelsAttr, 2), 1, MaxAudioChannels)
                            : 0;
                        var audioRate = ParseAudioRate(audioRateAttr, DefaultAudioRate);
                        var name = element.Attribute("name")?.Value;
                        if (string.IsNullOrWhiteSpace(name))
                            name = FileNameFromSrc(src) ?? id;

                        assets[id] = new AssetResource(id, name, src, start, duration, formatId, hasVideo, hasAudio, audioChannels, audioRate);
                        break;
                    }
                case "media":
                    {
                        var id = element.Attribute("id")?.Value;
                        if (string.IsNullOrWhiteSpace(id))
                            continue;
                        var seq = element.Element("sequence");
                        var duration = RationalTime.Parse(seq?.Attribute("duration")?.Value);
                        var name = element.Attribute("name")?.Value;
                        media[id] = new MediaResource(id, string.IsNullOrWhiteSpace(name) ? id : name, duration, seq?.Attribute("format")?.Value);
                        break;
                    }
            }
        }

        return (formats, assets, media);
    }

    /// <summary>
    /// The frame duration in the name of one of Final Cut Pro's own formats ("FFVideoFormat1080p25", "…1080i5994", counted
    /// in fields), for a format that gives nothing else; 30 fps when the name has none.
    /// </summary>
    private static RationalTime FrameDurationFromName(string? name)
    {
        var format = name?.Split('_')[0] ?? ""; // "FFVideoFormatDV720x480i5994_16x9"
        return format.LastIndexOfAny(['p', 'i']) is >= 0 and var rate ? format[rate..] switch
        {
            "p2398" => new(1001, 24000),
            "p24" => new(1, 24),
            "p25" or "i50" => new(1, 25),
            "p2997" or "i5994" => new(1001, 30000),
            "p50" => new(1, 50),
            "p5994" => new(1001, 60000),
            "p60" => new(1, 60),
            _ => DefaultFrameDuration,
        } : DefaultFrameDuration;
    }

    private static string ResolveAssetSrc(XElement asset)
    {
        var direct = asset.Attribute("src")?.Value;
        if (!string.IsNullOrWhiteSpace(direct))
            return direct.Trim();

        string? fallback = null;
        foreach (var rep in asset.Elements("media-rep"))
        {
            var src = rep.Attribute("src")?.Value;
            if (string.IsNullOrWhiteSpace(src))
                continue;
            if (string.Equals(rep.Attribute("kind")?.Value, "original-media", StringComparison.OrdinalIgnoreCase))
                return src.Trim();
            fallback ??= src.Trim();
        }
        return fallback ?? "";
    }

    private static (string? ProjectName, XElement? Sequence) FindFirstSequence(XElement root)
    {
        // Standard FCPXML layout: <library>/<event>/<project>/<sequence>.
        foreach (var library in root.Elements("library"))
            foreach (var ev in library.Elements("event"))
                if (FirstProjectSequence(ev) is { Sequence: not null } found)
                    return found;

        // Simplified FCPXML layout: <event>/<project>/<sequence>.
        foreach (var ev in root.Elements("event"))
            if (FirstProjectSequence(ev) is { Sequence: not null } found)
                return found;

        // Direct <project>/<sequence> under <fcpxml>.
        if (FirstProjectSequence(root) is { Sequence: not null } direct)
            return direct;

        // Direct <sequence> under <fcpxml>.
        if (root.Element("sequence") is { } bare)
            return (bare.Attribute("name")?.Value, bare);

        return (null, null);
    }

    private static (string? ProjectName, XElement? Sequence) FirstProjectSequence(XElement container)
    {
        foreach (var project in container.Elements("project"))
        {
            if (project.Element("sequence") is { } seq)
                return (project.Attribute("name")?.Value, seq);
        }
        return (null, null);
    }

    private static FormatResource ResolveFormat(string? id, Dictionary<string, FormatResource> formats)
    {
        if (!string.IsNullOrWhiteSpace(id) && formats.TryGetValue(id, out var found))
            return found;
        if (formats.Count > 0)
            return formats.Values.First();
        return new FormatResource("default", DefaultFrameDuration, DefaultWidth, DefaultHeight, null);
    }

    private static RationalTime ParseSpineItem(
        XElement element,
        RationalTime cursor,
        RationalTime tcStart,
        RationalTime frameDuration,
        Dictionary<string, AssetResource> assets,
        Dictionary<string, MediaResource> mediaResources,
        Dictionary<string, AssetResource> syntheticAssets,
        FormatResource seqFormat,
        List<TimelineClip> clips,
        Walk walk,
        int lane)
    {
        // An audition stands in its clip's place: where it is says the audition, the rest the clip picked in it.
        var offsetAttr = element.Attribute("offset")?.Value;
        element = PickedClip(element);
        var kind = element.Name.LocalName;
        // Transitions overlap adjacent spine clips and do not advance the timeline; keep them as cuts.
        if (kind == "transition")
            return cursor;

        var offset = string.IsNullOrWhiteSpace(offsetAttr) ? cursor : RationalTime.Parse(offsetAttr, required: true);
        var durationAttr = element.Attribute("duration")?.Value;
        var duration = RationalTime.Parse(durationAttr, required: kind is "asset-clip" or "clip" or "gap" or "video" or "audio" or "ref-clip" or "sync-clip");
        var timelineStart = offset - tcStart;

        ParseItemAt(element, timelineStart, duration, lane, frameDuration, assets, mediaResources, syntheticAssets, seqFormat, clips, walk);
        return offset + duration;
    }

    /// <summary>An audition holds alternative clips, the picked one first; anything else is the clip itself.</summary>
    private static XElement PickedClip(XElement element) =>
        element.Name.LocalName == "audition" ? element.Elements().FirstOrDefault() ?? element : element;

    private static void ParseItemAt(
        XElement element,
        RationalTime timelineStart,
        RationalTime duration,
        int lane,
        RationalTime frameDuration,
        Dictionary<string, AssetResource> assets,
        Dictionary<string, MediaResource> mediaResources,
        Dictionary<string, AssetResource> syntheticAssets,
        FormatResource seqFormat,
        List<TimelineClip> clips,
        Walk walk,
        TimeWindow? window = null,
        bool parentEnabled = true)
    {
        var kind = element.Name.LocalName;
        var enabled = parentEnabled && !string.Equals(element.Attribute("enabled")?.Value, "0", StringComparison.Ordinal);

        switch (kind)
        {
            case "gap":
                {
                    var start = RationalTime.Parse(element.Attribute("start")?.Value);
                    ProcessConnectedChildren(element, timelineStart, start, frameDuration, assets, mediaResources, syntheticAssets, seqFormat, clips, walk,
                        window: window, parentEnabled: parentEnabled);
                    break;
                }
            case "asset-clip":
                {
                    var refId = element.Attribute("ref")?.Value;
                    var asset = refId is not null && assets.TryGetValue(refId, out var a) ? a : null;
                    var startAttr = element.Attribute("start")?.Value;
                    var start = string.IsNullOrWhiteSpace(startAttr) ? (asset?.Start ?? RationalTime.Zero) : RationalTime.Parse(startAttr, required: true);

                    if (asset is not null)
                    {
                        var clipName = NonEmpty(element.Attribute("name")?.Value, asset.Name);
                        // srcEnable: the whole clip, or only its picture (B-roll without its sound) or only its sound.
                        var enable = element.Attribute("srcEnable")?.Value;
                        var includeVideo = asset.HasVideo && enable != "audio";
                        var includeAudio = asset.HasAudio && enable != "video";
                        var sourceIn = start - asset.Start;
                        AddClip(clips, clipName, lane, timelineStart, duration, sourceIn, sourceIn, enabled,
                            includeVideo ? asset : null, includeAudio ? asset : null,
                            includeAudio ? asset.AudioChannels : 0, frameDuration, window);
                    }
                    else
                    {
                        walk.LeftOut = true;
                    }

                    ProcessConnectedChildren(element, timelineStart, start, frameDuration, assets, mediaResources, syntheticAssets, seqFormat, clips, walk,
                        window: window, parentEnabled: parentEnabled);
                    break;
                }
            case "video":
            case "audio":
                {
                    var refId = element.Attribute("ref")?.Value;
                    var asset = refId is not null && assets.TryGetValue(refId, out var a) ? a : null;
                    var startAttr = element.Attribute("start")?.Value;
                    var start = string.IsNullOrWhiteSpace(startAttr) ? (asset?.Start ?? RationalTime.Zero) : RationalTime.Parse(startAttr, required: true);

                    if (asset is not null)
                    {
                        var clipName = NonEmpty(element.Attribute("name")?.Value, asset.Name);
                        var sourceIn = start - asset.Start;
                        var isVideo = kind == "video";
                        var audioChannels = isVideo ? 0 : Math.Max(1, asset.AudioChannels);
                        AddClip(clips, clipName, lane, timelineStart, duration, sourceIn, sourceIn, enabled,
                            isVideo ? asset : null, isVideo ? null : asset, audioChannels, frameDuration, window);
                    }
                    else
                    {
                        walk.LeftOut = true; // a generator: its ref is an effect, not a media file
                    }

                    ProcessConnectedChildren(element, timelineStart, start, frameDuration, assets, mediaResources, syntheticAssets, seqFormat, clips, walk,
                        window: window, parentEnabled: parentEnabled);
                    break;
                }
            case "clip":
                {
                    var start = RationalTime.Parse(element.Attribute("start")?.Value);
                    var consumed = new HashSet<XElement>();

                    // Find the clip's own video and audio components (direct children, plus an <audio> nested inside <video>).
                    XElement? videoEl = null;
                    XElement? audioEl = null;
                    foreach (var child in element.Elements())
                    {
                        var childLane = ParseLane(child.Attribute("lane")?.Value);
                        if (videoEl is null && child.Name.LocalName == "video" && childLane == 0)
                        {
                            videoEl = child;
                            consumed.Add(child);
                        }
                        else if (audioEl is null && child.Name.LocalName == "audio" && childLane == 0)
                        {
                            audioEl = child;
                            consumed.Add(child);
                        }
                    }

                    // Some FCPXML writers nest synchronized <audio> inside <video> or give it lane="-1" with the same ref.
                    if (audioEl is null && videoEl is not null)
                    {
                        var videoRef = videoEl.Attribute("ref")?.Value;
                        var nestedAudio = videoEl.Elements("audio").FirstOrDefault(a =>
                            string.Equals(a.Attribute("ref")?.Value, videoRef, StringComparison.Ordinal));
                        if (nestedAudio is not null)
                        {
                            audioEl = nestedAudio;
                            consumed.Add(nestedAudio);
                        }
                        else
                        {
                            var siblingAudio = element.Elements("audio").FirstOrDefault(a =>
                                !consumed.Contains(a) && string.Equals(a.Attribute("ref")?.Value, videoRef, StringComparison.Ordinal));
                            if (siblingAudio is not null)
                            {
                                audioEl = siblingAudio;
                                consumed.Add(siblingAudio);
                            }
                        }
                    }

                    AssetResource? videoAsset = null;
                    var videoIn = RationalTime.Zero;
                    if (videoEl?.Attribute("ref")?.Value is { } vRef && assets.TryGetValue(vRef, out var va))
                    {
                        videoAsset = va;
                        var vOffset = RationalTime.Parse(videoEl.Attribute("offset")?.Value);
                        var vStartAttr = videoEl.Attribute("start")?.Value;
                        var vStart = string.IsNullOrWhiteSpace(vStartAttr) ? va.Start : RationalTime.Parse(vStartAttr, required: true);
                        videoIn = vStart + (start - vOffset) - va.Start;
                    }

                    AssetResource? audioAsset = null;
                    var audioIn = RationalTime.Zero;
                    if (audioEl?.Attribute("ref")?.Value is { } aRef && assets.TryGetValue(aRef, out var aa))
                    {
                        audioAsset = aa;
                        var aOffset = RationalTime.Parse(audioEl.Attribute("offset")?.Value);
                        var aStartAttr = audioEl.Attribute("start")?.Value;
                        var aStart = string.IsNullOrWhiteSpace(aStartAttr) ? aa.Start : RationalTime.Parse(aStartAttr, required: true);
                        audioIn = aStart + (start - aOffset) - aa.Start;
                    }

                    if (videoAsset is not null || audioAsset is not null)
                    {
                        var clipName = NonEmpty(element.Attribute("name")?.Value, videoAsset?.Name ?? audioAsset!.Name);
                        var audioChannels = audioAsset is not null ? Math.Max(1, audioAsset.AudioChannels) : 0;
                        AddClip(clips, clipName, lane, timelineStart, duration, videoIn, audioIn, enabled,
                            videoAsset, audioAsset, audioChannels, frameDuration, window);
                    }
                    else
                    {
                        walk.LeftOut = true;
                    }

                    // Connected clips can sit directly on <clip> or on its <video> component.
                    ProcessConnectedChildren(element, timelineStart, start, frameDuration, assets, mediaResources, syntheticAssets, seqFormat, clips, walk,
                        consumed, window: window, parentEnabled: parentEnabled);
                    if (videoEl is not null)
                    {
                        var vOffset = RationalTime.Parse(videoEl.Attribute("offset")?.Value);
                        var vStart = RationalTime.Parse(videoEl.Attribute("start")?.Value);
                        var videoTimelineStart = timelineStart + (vOffset - start);
                        ProcessConnectedChildren(videoEl, videoTimelineStart, vStart, frameDuration, assets, mediaResources, syntheticAssets, seqFormat, clips, walk,
                            consumed, window: window, parentEnabled: parentEnabled);
                    }
                    break;
                }
            case "ref-clip":
                {
                    var refId = element.Attribute("ref")?.Value;
                    var start = RationalTime.Parse(element.Attribute("start")?.Value);
                    if (!string.IsNullOrWhiteSpace(refId))
                    {
                        var asset = ResolveRefClipAsset(refId, element.Attribute("name")?.Value, duration, assets, mediaResources, syntheticAssets, seqFormat);
                        var clipName = NonEmpty(element.Attribute("name")?.Value, asset.Name);
                        var sourceIn = start - asset.Start;
                        AddClip(clips, clipName, lane, timelineStart, duration, sourceIn, sourceIn, enabled,
                            asset.HasVideo ? asset : null, asset.HasAudio ? asset : null,
                            asset.HasAudio ? asset.AudioChannels : 0, frameDuration, window);
                    }

                    ProcessConnectedChildren(element, timelineStart, start, frameDuration, assets, mediaResources, syntheticAssets, seqFormat, clips, walk,
                        window: window, parentEnabled: parentEnabled);
                    break;
                }
            case "sync-clip":
                {
                    // Synchronized clips hold their own picture and separate sound (plus connected clips) in local
                    // time; map each child into the parent timeline and trim it to [start, start + duration).
                    var start = RationalTime.Parse(element.Attribute("start")?.Value);
                    var syncWindow = new TimeWindow(timelineStart, timelineStart + duration);
                    var effectiveWindow = window is { } outer ? outer.Intersect(syncWindow) : syncWindow;
                    if (!ProcessConnectedChildren(element, timelineStart, start, frameDuration, assets, mediaResources, syntheticAssets, seqFormat, clips, walk,
                        primaryLane: lane, window: effectiveWindow, parentEnabled: enabled))
                        walk.LeftOut = true;
                    break;
                }
            default:
                {
                    // Titles and multicam clips have no counterpart here. What is connected to one still goes onto the timeline.
                    walk.LeftOut = true;
                    if (kind is "title" or "mc-clip")
                    {
                        var start = RationalTime.Parse(element.Attribute("start")?.Value);
                        ProcessConnectedChildren(element, timelineStart, start, frameDuration, assets, mediaResources, syntheticAssets, seqFormat, clips, walk,
                            window: window, parentEnabled: parentEnabled);
                    }
                    break;
                }
        }
    }

    private static AssetResource ResolveRefClipAsset(
        string refId,
        string? clipName,
        RationalTime clipDuration,
        Dictionary<string, AssetResource> assets,
        Dictionary<string, MediaResource> mediaResources,
        Dictionary<string, AssetResource> syntheticAssets,
        FormatResource seqFormat)
    {
        if (assets.TryGetValue(refId, out var existing))
            return existing;
        if (syntheticAssets.TryGetValue(refId, out var cached))
            return cached;

        var media = mediaResources.GetValueOrDefault(refId);
        var name = NonEmpty(media?.Name, NonEmpty(clipName, refId));
        var dur = media is { Duration.Numerator: > 0 } ? media.Duration : clipDuration;
        var synthetic = new AssetResource(
            refId,
            name,
            "",
            RationalTime.Zero,
            dur,
            media?.FormatId ?? seqFormat.Id,
            HasVideo: true,
            HasAudio: false,
            AudioChannels: 0,
            AudioRate: DefaultAudioRate);
        syntheticAssets[refId] = synthetic;
        return synthetic;
    }

    private static bool ProcessConnectedChildren(
        XElement parent,
        RationalTime parentTimelineStart,
        RationalTime parentStart,
        RationalTime frameDuration,
        Dictionary<string, AssetResource> assets,
        Dictionary<string, MediaResource> mediaResources,
        Dictionary<string, AssetResource> syntheticAssets,
        FormatResource seqFormat,
        List<TimelineClip> clips,
        Walk walk,
        HashSet<XElement>? consumed = null,
        int? primaryLane = null,
        TimeWindow? window = null,
        bool parentEnabled = true)
    {
        var processed = false;
        walk.Depth++;
        foreach (var element in parent.Elements())
        {
            if (consumed is not null && consumed.Contains(element))
                continue;

            var child = PickedClip(element);
            var childKind = child.Name.LocalName;
            if (childKind is not ("asset-clip" or "clip" or "video" or "audio" or "ref-clip" or "gap" or "spine"
                or "title" or "mc-clip" or "sync-clip" or "audition"))
                continue;

            var laneAttr = element.Attribute("lane")?.Value;
            var lane = string.IsNullOrWhiteSpace(laneAttr) ? 0 : ParseLane(laneAttr);
            if (lane == 0)
            {
                if (primaryLane is null)
                    continue;
                lane = primaryLane.Value;
            }

            processed = true;
            if (walk.Depth > MaxNesting)
            {
                walk.LeftOut = true;
                break;
            }

            var childOffset = RationalTime.Parse(element.Attribute("offset")?.Value);
            var childTimelineStart = parentTimelineStart + (childOffset - parentStart);

            if (childKind == "spine")
            {
                // Secondary storyline (or a storyline inside a sync-clip): items inside are laid out back to back.
                var cursor = RationalTime.Zero;
                foreach (var entry in child.Elements())
                {
                    var item = PickedClip(entry);
                    var itemKind = item.Name.LocalName;
                    if (itemKind == "transition")
                        continue;
                    var itemOffsetAttr = entry.Attribute("offset")?.Value;
                    var itemOffset = string.IsNullOrWhiteSpace(itemOffsetAttr) ? cursor : RationalTime.Parse(itemOffsetAttr, required: true);
                    var itemDuration = RationalTime.Parse(item.Attribute("duration")?.Value,
                        required: itemKind is not ("title" or "mc-clip" or "audition"));
                    ParseItemAt(item, childTimelineStart + itemOffset, itemDuration, lane, frameDuration,
                        assets, mediaResources, syntheticAssets, seqFormat, clips, walk, window, parentEnabled);
                    cursor = itemOffset + itemDuration;
                }
                continue;
            }

            // A clip that is left out doesn't need one.
            var childDuration = RationalTime.Parse(child.Attribute("duration")?.Value,
                required: childKind is not ("title" or "mc-clip" or "audition"));
            ParseItemAt(child, childTimelineStart, childDuration, lane, frameDuration,
                assets, mediaResources, syntheticAssets, seqFormat, clips, walk, window, parentEnabled);
        }
        walk.Depth--;
        return processed;
    }

    private static void AddClip(
        List<TimelineClip> clips,
        string name,
        int lane,
        RationalTime timelineStart,
        RationalTime duration,
        RationalTime videoIn,
        RationalTime audioIn,
        bool enabled,
        AssetResource? videoAsset,
        AssetResource? audioAsset,
        int audioChannels,
        RationalTime frameDuration,
        TimeWindow? window = null)
    {
        if (videoAsset is null && audioAsset is null)
            return;

        var timelineEnd = timelineStart + duration;
        if (window is { } w)
        {
            if (timelineStart < w.Start)
            {
                var trim = w.Start - timelineStart;
                timelineStart = w.Start;
                videoIn += trim;
                audioIn += trim;
            }
            if (timelineEnd > w.End)
                timelineEnd = w.End;
            if (timelineEnd <= timelineStart)
                return;
        }

        var startFrame = timelineStart.ToFrames(frameDuration);
        var endFrame = timelineEnd.ToFrames(frameDuration);
        var inFrame = Math.Max(0, videoIn.ToFrames(frameDuration));
        var audioInFrame = Math.Max(0, audioIn.ToFrames(frameDuration));

        // Trim any connected clip whose anchor starts before frame 0 of the sequence.
        if (startFrame < 0)
        {
            var trim = -startFrame;
            startFrame = 0;
            inFrame += trim;
            audioInFrame += trim;
        }

        if (endFrame <= startFrame)
            return;

        var length = endFrame - startFrame;
        clips.Add(new TimelineClip(
            name,
            lane,
            startFrame,
            endFrame,
            inFrame,
            inFrame + length,
            enabled,
            videoAsset,
            audioAsset,
            audioInFrame,
            audioInFrame + length,
            audioChannels));
    }

    // ───────────────────────── FCP7 XML writer ─────────────────────────

    private sealed class TrackClipItem(
        string id,
        TimelineClip clip,
        AssetResource asset,
        bool isVideo,
        long inFrame,
        long outFrame,
        int sourceAudioChannel)
    {
        public string Id { get; } = id;
        public TimelineClip Clip { get; } = clip;
        public AssetResource Asset { get; } = asset;
        public bool IsVideo { get; } = isVideo;
        public long InFrame { get; } = inFrame;
        public long OutFrame { get; } = outFrame;
        public int SourceAudioChannel { get; } = sourceAudioChannel;
        public int TrackIndex { get; set; }
        public int ClipIndex { get; set; }
        public List<TrackClipItem> Links { get; } = [];
    }

    /// <summary>Renders a normalized <see cref="Timeline"/> as Final Cut Pro 7 XML (<c>&lt;xmeml version="4"&gt;</c>).</summary>
    internal static string WriteFcp7Xml(Timeline timeline, CancellationToken cancellationToken = default)
    {
        var rate = FcpRate.FromFrameDuration(timeline.Format.FrameDuration);
        var (videoTracks, audioTracks) = BuildTracks(timeline.Clips, cancellationToken);

        // Stable file IDs assigned by first appearance across video then audio tracks.
        var fileIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in videoTracks.SelectMany(t => t).Concat(audioTracks.SelectMany(t => t)))
        {
            if (!fileIds.ContainsKey(item.Asset.Id))
                fileIds[item.Asset.Id] = string.Create(CultureInfo.InvariantCulture, $"file-{fileIds.Count + 1}");
        }

        var writtenFiles = new HashSet<string>(StringComparer.Ordinal);
        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            OmitXmlDeclaration = true,
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };

        using var buffer = new MemoryStream();
        using (var w = XmlWriter.Create(buffer, settings))
        {
            w.WriteRaw("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE xmeml>\n");
            w.WriteStartElement("xmeml");
            w.WriteAttributeString("version", "4");

            w.WriteStartElement("sequence");
            w.WriteAttributeString("id", "sequence-1");
            w.WriteElementString("name", CleanXml(timeline.Name));
            WriteLong(w, "duration", timeline.DurationFrames);
            WriteRate(w, rate);
            WriteTimecode(w, timeline.TcStart.ToFrames(timeline.Format.FrameDuration), rate, timeline.DropFrame);

            w.WriteStartElement("media");

            // Video section
            w.WriteStartElement("video");
            w.WriteStartElement("format");
            w.WriteStartElement("samplecharacteristics");
            WriteRate(w, rate);
            WriteInt(w, "width", timeline.Format.Width);
            WriteInt(w, "height", timeline.Format.Height);
            w.WriteElementString("anamorphic", "FALSE");
            w.WriteElementString("pixelaspectratio", "square");
            w.WriteElementString("fielddominance", "none");
            w.WriteEndElement(); // samplecharacteristics
            w.WriteEndElement(); // format

            foreach (var track in videoTracks)
            {
                cancellationToken.ThrowIfCancellationRequested();
                w.WriteStartElement("track");
                foreach (var item in track)
                    WriteClipItem(w, item, timeline.Format, timeline.Formats, rate, fileIds, writtenFiles);
                w.WriteElementString("enabled", "TRUE");
                w.WriteElementString("locked", "FALSE");
                w.WriteEndElement(); // track
            }
            w.WriteEndElement(); // video

            // Audio section: stereo clips are split into paired mono channel tracks (A1/A2, A3/A4, ...), matching
            // Premiere Pro and DaVinci Resolve FCP7 XML exports.
            w.WriteStartElement("audio");
            WriteInt(w, "numOutputChannels", 2);
            w.WriteStartElement("format");
            w.WriteStartElement("samplecharacteristics");
            WriteInt(w, "depth", 16);
            WriteInt(w, "samplerate", timeline.AudioRate);
            w.WriteEndElement(); // samplecharacteristics
            w.WriteEndElement(); // format

            w.WriteStartElement("outputs");
            for (var ch = 1; ch <= 2; ch++)
            {
                w.WriteStartElement("group");
                WriteInt(w, "index", ch);
                WriteInt(w, "numchannels", 1);
                WriteInt(w, "downmix", 0);
                w.WriteStartElement("channel");
                WriteInt(w, "index", ch);
                w.WriteEndElement(); // channel
                w.WriteEndElement(); // group
            }
            w.WriteEndElement(); // outputs

            for (var t = 0; t < audioTracks.Count; t++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                w.WriteStartElement("track");
                foreach (var item in audioTracks[t])
                    WriteClipItem(w, item, timeline.Format, timeline.Formats, rate, fileIds, writtenFiles);
                w.WriteElementString("enabled", "TRUE");
                w.WriteElementString("locked", "FALSE");
                WriteInt(w, "outputchannelindex", (t % 2) + 1);
                w.WriteEndElement(); // track
            }
            w.WriteEndElement(); // audio

            w.WriteEndElement(); // media
            w.WriteEndElement(); // sequence
            w.WriteEndElement(); // xmeml
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    private static (List<List<TrackClipItem>> VideoTracks, List<List<TrackClipItem>> AudioTracks) BuildTracks(IReadOnlyList<TimelineClip> clips,
        CancellationToken cancellationToken)
    {
        var videoTracks = new List<List<TrackClipItem>>();
        var audioTracks = new List<List<TrackClipItem>>();
        var nextId = 1;

        // Map distinct positive video lanes in ascending order to V2, V3, ... so lane 1 always lands on V2.
        var positiveVideoLanes = clips
            .Where(c => c.VideoAsset is not null && c.Lane > 0)
            .Select(c => c.Lane)
            .Distinct()
            .OrderBy(l => l)
            .Select((lane, index) => (lane, track: index + 1))
            .ToDictionary(x => x.lane, x => x.track);

        var hasPrimaryAudio = clips.Any(c => c.AudioAsset is not null && c.Lane == 0);

        foreach (var clip in clips)
        {
            cancellationToken.ThrowIfCancellationRequested(); // each clip is compared with those already on the tracks
            var group = new List<TrackClipItem>();

            if (clip.VideoAsset is not null)
            {
                var preferred = clip.Lane == 0
                    ? 0
                    : positiveVideoLanes.TryGetValue(clip.Lane, out var mapped) ? mapped : 1;
                var trackIndex = FindFreeTrack(videoTracks, preferred, clip.StartFrame, clip.EndFrame);
                var item = new TrackClipItem(
                    string.Create(CultureInfo.InvariantCulture, $"clipitem-{nextId++}"),
                    clip, clip.VideoAsset, isVideo: true, clip.InFrame, clip.OutFrame, sourceAudioChannel: 0);
                videoTracks[trackIndex].Add(item);
                group.Add(item);
            }

            if (clip.AudioAsset is not null && clip.AudioChannels > 0)
            {
                var channels = clip.AudioChannels;
                var startTrack = clip.Lane == 0 || !hasPrimaryAudio ? 0 : 2;
                var baseTrack = FindFreeAudioTrackBlock(audioTracks, startTrack, channels, clip.StartFrame, clip.EndFrame);
                for (var ch = 0; ch < channels; ch++)
                {
                    var item = new TrackClipItem(
                        string.Create(CultureInfo.InvariantCulture, $"clipitem-{nextId++}"),
                        clip, clip.AudioAsset, isVideo: false, clip.AudioInFrame, clip.AudioOutFrame, sourceAudioChannel: ch + 1);
                    audioTracks[baseTrack + ch].Add(item);
                    group.Add(item);
                }
            }

            if (group.Count > 1)
            {
                foreach (var item in group)
                    item.Links.AddRange(group);
            }
        }

        // Premiere expects at least one video track in <media><video>.
        if (videoTracks.Count == 0)
            videoTracks.Add([]);

        // Sort each track chronologically and assign 1-based track and clip indices for <link> entries.
        for (var t = 0; t < videoTracks.Count; t++)
        {
            videoTracks[t].Sort((a, b) => a.Clip.StartFrame.CompareTo(b.Clip.StartFrame));
            for (var c = 0; c < videoTracks[t].Count; c++)
            {
                videoTracks[t][c].TrackIndex = t + 1;
                videoTracks[t][c].ClipIndex = c + 1;
            }
        }

        for (var t = 0; t < audioTracks.Count; t++)
        {
            audioTracks[t].Sort((a, b) => a.Clip.StartFrame.CompareTo(b.Clip.StartFrame));
            for (var c = 0; c < audioTracks[t].Count; c++)
            {
                audioTracks[t][c].TrackIndex = t + 1;
                audioTracks[t][c].ClipIndex = c + 1;
            }
        }

        return (videoTracks, audioTracks);
    }

    private static int FindFreeTrack(List<List<TrackClipItem>> tracks, int preferred, long start, long end)
    {
        for (var index = preferred; ; index++)
        {
            EnsureTrackCount(tracks, index + 1);
            if (!Overlaps(tracks[index], start, end))
                return index;
        }
    }

    private static int FindFreeAudioTrackBlock(List<List<TrackClipItem>> tracks, int preferredStart, int channels, long start, long end)
    {
        var step = channels >= 2 ? 2 : 1;
        var first = channels >= 2 && (preferredStart % 2) != 0 ? preferredStart + 1 : preferredStart;
        for (var index = first; ; index += step)
        {
            EnsureTrackCount(tracks, index + channels);
            var free = true;
            for (var offset = 0; offset < channels; offset++)
            {
                if (Overlaps(tracks[index + offset], start, end))
                {
                    free = false;
                    break;
                }
            }
            if (free)
                return index;
        }
    }

    private static void EnsureTrackCount(List<List<TrackClipItem>> tracks, int count)
    {
        while (tracks.Count < count)
            tracks.Add([]);
    }

    private static bool Overlaps(List<TrackClipItem> track, long start, long end)
    {
        foreach (var existing in track)
        {
            if (existing.Clip.StartFrame < end && start < existing.Clip.EndFrame)
                return true;
        }
        return false;
    }

    private static void WriteClipItem(
        XmlWriter w,
        TrackClipItem item,
        FormatResource seqFormat,
        IReadOnlyDictionary<string, FormatResource> formats,
        FcpRate rate,
        Dictionary<string, string> fileIds,
        HashSet<string> writtenFiles)
    {
        var asset = item.Asset;
        var assetFrames = asset.Duration.Numerator > 0
            ? asset.Duration.ToFrames(seqFormat.FrameDuration)
            : Math.Max(item.OutFrame, item.Clip.EndFrame - item.Clip.StartFrame);
        if (assetFrames < item.OutFrame)
            assetFrames = item.OutFrame;

        w.WriteStartElement("clipitem");
        w.WriteAttributeString("id", item.Id);
        w.WriteElementString("name", CleanXml(item.Clip.Name));
        w.WriteElementString("enabled", item.Clip.Enabled ? "TRUE" : "FALSE");
        WriteLong(w, "duration", assetFrames);
        WriteRate(w, rate);
        WriteLong(w, "start", item.Clip.StartFrame);
        WriteLong(w, "end", item.Clip.EndFrame);
        WriteLong(w, "in", item.InFrame);
        WriteLong(w, "out", item.OutFrame);

        var fileId = fileIds[asset.Id];
        if (writtenFiles.Add(fileId))
        {
            var assetFormat = asset.FormatId is not null && formats.TryGetValue(asset.FormatId, out var af) ? af : seqFormat;
            WriteFullFileElement(w, fileId, asset, assetFrames, seqFormat, assetFormat, rate);
        }
        else
        {
            w.WriteStartElement("file");
            w.WriteAttributeString("id", fileId);
            w.WriteEndElement();
        }

        if (!item.IsVideo)
        {
            w.WriteStartElement("sourcetrack");
            w.WriteElementString("mediatype", "audio");
            WriteInt(w, "trackindex", item.SourceAudioChannel);
            w.WriteEndElement();
        }

        foreach (var link in item.Links)
        {
            w.WriteStartElement("link");
            w.WriteElementString("linkclipref", link.Id);
            w.WriteElementString("mediatype", link.IsVideo ? "video" : "audio");
            WriteInt(w, "trackindex", link.TrackIndex);
            WriteInt(w, "clipindex", link.ClipIndex);
            if (!link.IsVideo)
                WriteInt(w, "groupindex", 1);
            w.WriteEndElement();
        }

        w.WriteEndElement(); // clipitem
    }

    private static void WriteFullFileElement(
        XmlWriter w,
        string fileId,
        AssetResource asset,
        long assetFrames,
        FormatResource seqFormat,
        FormatResource assetFormat,
        FcpRate rate)
    {
        w.WriteStartElement("file");
        w.WriteAttributeString("id", fileId);
        w.WriteElementString("name", CleanXml(FileNameFromSrc(asset.Src) ?? asset.Name));
        if (!string.IsNullOrWhiteSpace(asset.Src))
            w.WriteElementString("pathurl", EncodePathUrl(asset.Src));
        WriteRate(w, rate);
        WriteLong(w, "duration", assetFrames);
        WriteTimecode(w, Math.Max(0, asset.Start.ToFrames(seqFormat.FrameDuration)), rate, dropFrame: false);

        w.WriteStartElement("media");
        if (asset.HasVideo)
        {
            w.WriteStartElement("video");
            w.WriteStartElement("samplecharacteristics");
            WriteRate(w, rate);
            WriteInt(w, "width", assetFormat.Width);
            WriteInt(w, "height", assetFormat.Height);
            w.WriteEndElement(); // samplecharacteristics
            w.WriteEndElement(); // video
        }
        if (asset.HasAudio)
        {
            w.WriteStartElement("audio");
            w.WriteStartElement("samplecharacteristics");
            WriteInt(w, "depth", 16);
            WriteInt(w, "samplerate", asset.AudioRate);
            w.WriteEndElement(); // samplecharacteristics
            WriteInt(w, "channelcount", Math.Max(1, asset.AudioChannels));
            w.WriteEndElement(); // audio
        }
        w.WriteEndElement(); // media
        w.WriteEndElement(); // file
    }

    /// <summary>
    /// Converts an FCPXML <c>src</c> path or URL to an FCP7 <c>&lt;pathurl&gt;</c> value.
    /// Existing <c>file://</c> URLs are preserved (percent-encoding any raw spaces or non-ASCII characters without
    /// double-encoding existing <c>%XX</c> escapes); filesystem paths are converted to <c>file://localhost/…</c>.
    /// </summary>
    internal static string EncodePathUrl(string src)
    {
        var trimmed = src.Trim();
        if (trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            return PercentEncodeRawUriChars(trimmed);

        var normalized = trimmed.Replace('\\', '/');
        if (normalized.StartsWith("//", StringComparison.Ordinal))
        {
            // UNC path: \\server\share\file → file://server/share/file
            var uncParts = normalized[2..].Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (uncParts.Length == 0)
                return "file://localhost/";
            var host = uncParts[0];
            var rest = uncParts.Skip(1).Select(Uri.EscapeDataString);
            return "file://" + host + "/" + string.Join("/", rest);
        }

        var segments = normalized.TrimStart('/').Split('/');
        var encoded = new string[segments.Length];
        for (var i = 0; i < segments.Length; i++)
        {
            // Keep a Windows drive letter ("C:") intact so Premiere reads file://localhost/C:/… directly.
            var segment = segments[i];
            encoded[i] = i == 0 && segment.Length == 2 && char.IsAsciiLetter(segment[0]) && segment[1] == ':'
                ? segment
                : Uri.EscapeDataString(segment);
        }
        return "file://localhost/" + string.Join("/", encoded);
    }

    private static string PercentEncodeRawUriChars(string url)
    {
        var sb = new StringBuilder(url.Length);
        var bytes = Encoding.UTF8.GetBytes(url);
        for (var i = 0; i < bytes.Length; i++)
        {
            var b = bytes[i];
            if (b == '%' && i + 2 < bytes.Length && IsHexByte(bytes[i + 1]) && IsHexByte(bytes[i + 2]))
            {
                sb.Append((char)b).Append((char)bytes[i + 1]).Append((char)bytes[i + 2]);
                i += 2;
            }
            else if (IsSafeUriByte(b))
            {
                sb.Append((char)b);
            }
            else
            {
                sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }
        return sb.ToString();
    }

    private static bool IsHexByte(byte b) =>
        b is (>= (byte)'0' and <= (byte)'9') or (>= (byte)'a' and <= (byte)'f') or (>= (byte)'A' and <= (byte)'F');

    private static bool IsSafeUriByte(byte b) =>
        b is (>= (byte)'A' and <= (byte)'Z') or (>= (byte)'a' and <= (byte)'z') or (>= (byte)'0' and <= (byte)'9')
            or (byte)'-' or (byte)'.' or (byte)'_' or (byte)'~' or (byte)'/' or (byte)':' or (byte)'@'
            or (byte)'!' or (byte)'$' or (byte)'&' or (byte)'\'' or (byte)'(' or (byte)')' or (byte)'*'
            or (byte)'+' or (byte)',' or (byte)';' or (byte)'=';

    /// <summary>Formats a non-negative frame count as SMPTE timecode (<c>HH:MM:SS:FF</c> or drop-frame <c>HH:MM:SS;FF</c>).</summary>
    internal static string FormatTimecode(long frames, FcpRate rate, bool dropFrame)
    {
        var f = Math.Max(0, frames);
        var tb = Math.Max(1, rate.Timebase);
        var useDrop = dropFrame && rate.Ntsc && tb is 30 or 60;
        if (useDrop)
        {
            long drop = tb == 60 ? 4 : 2;
            long per10Min = tb * 600L - drop * 9;
            long perMin = tb * 60L - drop;
            long d = f / per10Min;
            long m = f % per10Min;
            f += drop * 9 * d + (m > drop ? drop * ((m - drop) / perMin) : 0);
        }

        var ff = f % tb;
        var totalSeconds = f / tb;
        var ss = totalSeconds % 60;
        var mm = (totalSeconds / 60) % 60;
        var hh = totalSeconds / 3600;
        var sep = useDrop ? ';' : ':';
        return string.Create(CultureInfo.InvariantCulture, $"{hh:D2}:{mm:D2}:{ss:D2}{sep}{ff:D2}");
    }

    private static void WriteRate(XmlWriter w, FcpRate rate)
    {
        w.WriteStartElement("rate");
        WriteInt(w, "timebase", rate.Timebase);
        w.WriteElementString("ntsc", rate.Ntsc ? "TRUE" : "FALSE");
        w.WriteEndElement();
    }

    private static void WriteTimecode(XmlWriter w, long frames, FcpRate rate, bool dropFrame)
    {
        var clamped = Math.Max(0, frames);
        var useDrop = dropFrame && rate.Ntsc && rate.Timebase is 30 or 60;
        w.WriteStartElement("timecode");
        WriteRate(w, rate);
        w.WriteElementString("string", FormatTimecode(clamped, rate, useDrop));
        WriteLong(w, "frame", clamped);
        w.WriteElementString("displayformat", useDrop ? "DF" : "NDF");
        w.WriteEndElement();
    }

    private static void WriteInt(XmlWriter w, string name, int value) =>
        w.WriteElementString(name, value.ToString(CultureInfo.InvariantCulture));

    private static void WriteLong(XmlWriter w, string name, long value) =>
        w.WriteElementString(name, value.ToString(CultureInfo.InvariantCulture));

    private static int ParsePositiveInt(string? value, int fallback) =>
        int.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : fallback;

    private static int ParseLane(string? value) =>
        int.TryParse(value?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0;

    private static int ParseAudioRate(string? value, int fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        var trimmed = value.Trim();
        if (trimmed.EndsWith('k') || trimmed.EndsWith('K'))
        {
            if (double.TryParse(trimmed[..^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var khz) && khz > 0)
                return (int)Math.Round(khz * 1000);
            return fallback;
        }
        return ParsePositiveInt(trimmed, fallback);
    }

    private static bool IsTruthy(string? value) =>
        string.Equals(value?.Trim(), "1", StringComparison.Ordinal)
        || string.Equals(value?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    private static string NonEmpty(string? preferred, string fallback) =>
        string.IsNullOrWhiteSpace(preferred) ? fallback : preferred.Trim();

    private static string? FileNameFromSrc(string? src)
    {
        if (string.IsNullOrWhiteSpace(src))
            return null;
        var normalized = src.Trim().Replace('\\', '/');
        var slash = normalized.LastIndexOf('/');
        var tail = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        if (tail.Length == 0)
            return null;
        try
        {
            return Uri.UnescapeDataString(tail);
        }
        catch (UriFormatException)
        {
            return tail;
        }
    }

    /// <summary>Strips characters XML 1.0 cannot hold (control characters other than tab/CR/LF).</summary>
    private static string CleanXml(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                sb.Append(text[i]).Append(text[++i]);
            else if (XmlConvert.IsXmlChar(text[i]))
                sb.Append(text[i]);
        }
        return sb.ToString();
    }
}
