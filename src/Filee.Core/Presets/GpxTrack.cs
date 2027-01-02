// "Geotag from a track" (#2094): a GPX 1.0 / 1.1 track read into timed segments, and the position of a moment on it.
// Filee does the matching itself and ExifTool only writes the values: ExifTool's own -geotag reads a photo's time in
// the computer's time zone and copies a photo unchanged without a position (exit code 0). Here a photo is placed on
// the line between two track points around its UTC moment, never across a gap between segments or a long pause in the
// logger, and never farther than the time limit (30 min by default, as in ExifTool) from the nearest track point.

using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Filee.Core.Presets;

/// <summary>One position of a GPS receiver at a UTC moment.</summary>
public readonly record struct TrackPoint(DateTime Utc, double Latitude, double Longitude);

/// <summary>A latitude and longitude in WGS 84 degrees, as EXIF GPS writes it.</summary>
public readonly record struct GpsPoint(double Latitude, double Longitude)
{
    /// <summary>The degrees as ExifTool takes GPSLatitude / GPSLongitude: positive, up to six decimals, ASCII digits.</summary>
    public string Coordinate(double value) => Math.Abs(value).ToString("0.######", CultureInfo.InvariantCulture);

    public string LatitudeText => Coordinate(Latitude);

    public string LongitudeText => Coordinate(Longitude);

    public string LatitudeRef => Latitude < 0 ? "S" : "N";

    public string LongitudeRef => Longitude < 0 ? "W" : "E";
}

/// <summary>
/// A GPX track: its timed segments in chronological order, and the extent for drawing it locally without a map.
/// </summary>
public sealed class GpxTrack
{
    /// <summary>Largest GPX Filee reads for geotagging (64 MB); larger or huge point counts are refused.</summary>
    public const int MaxBytes = 64 * 1024 * 1024;

    public const int MaxPoints = 200_000;

    private static readonly XNamespace[] Namespaces =
    [
        "http://www.topografix.com/GPX/1/1",
        "http://www.topografix.com/GPX/1/0",
    ];

    private GpxTrack(IReadOnlyList<IReadOnlyList<TrackPoint>> segments, int count)
    {
        Segments = segments;
        PointCount = count;
        var all = segments.SelectMany(s => s).ToList();
        if (all.Count > 0)
        {
            FirstUtc = all.Min(p => p.Utc);
            LastUtc = all.Max(p => p.Utc);
            Bounds = (all.Min(p => p.Longitude), all.Min(p => p.Latitude), all.Max(p => p.Longitude), all.Max(p => p.Latitude));
        }
    }

    /// <summary>Each continuous piece of the track, with strictly increasing times.</summary>
    public IReadOnlyList<IReadOnlyList<TrackPoint>> Segments { get; }

    public int PointCount { get; }

    public DateTime? FirstUtc { get; }

    public DateTime? LastUtc { get; }

    /// <summary>(west, south, east, north) for the preview, or null when there are no points.</summary>
    public (double West, double South, double East, double North)? Bounds { get; }

    /// <summary>
    /// Reads the timed points of a GPX file (<c>trkpt</c>, <c>rtept</c>, <c>wpt</c>), from any GPX namespace or none.
    /// Throws <see cref="InvalidDataException"/> for a file that isn't a valid GPX track, and <see cref="IOException"/>
    /// when it can't be opened.
    /// </summary>
    public static GpxTrack Load(string path, int maxBytes = MaxBytes, int maxPoints = MaxPoints)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new FileNotFoundException("The GPX file is not there.", path);
        if (info.Length > maxBytes)
            throw new InvalidDataException("The GPX file is too large to read.");
        XDocument document;
        using (var stream = File.OpenRead(path))
        using (var reader = XmlReader.Create(new LimitedReadStream(stream, maxBytes), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 1024,
            MaxCharactersInDocument = maxBytes,
        }))
        {
            try
            {
                document = XDocument.Load(reader);
            }
            catch (XmlException ex)
            {
                throw new InvalidDataException("The GPX file is not well-formed XML.", ex);
            }
        }
        var root = document.Root ?? throw new InvalidDataException("The GPX file is empty.");
        if (!root.Name.LocalName.Equals("gpx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The file is XML but not GPX: its root element is not <gpx>.");
        if (root.Name.Namespace != XNamespace.None && !Namespaces.Contains(root.Name.Namespace))
            throw new InvalidDataException("This is not a GPX 1.0 or 1.1 file.");

        var raw = new List<TrackPoint>();
        foreach (var element in root.Descendants())
        {
            var kind = element.Name.LocalName;
            if (kind is not ("trkpt" or "rtept" or "wpt") || element.Name.Namespace != root.Name.Namespace)
                continue;
            if (!TryNumber(element.Attribute("lat")?.Value, out var lat) || !TryNumber(element.Attribute("lon")?.Value, out var lon))
                throw new InvalidDataException($"A GPX <{kind}> has no valid latitude and longitude.");
            if (lat is < -90 or > 90 || lon is < -180 or > 180)
                throw new InvalidDataException($"A GPX <{kind}> is outside the Earth (lat {lat}, lon {lon}).");
            var timeText = element.Elements().FirstOrDefault(e => Local(e) == "time" && e.Name.Namespace == root.Name.Namespace)?.Value.Trim();
            if (string.IsNullOrEmpty(timeText))
                continue;
            var time = ParseTime(timeText) ?? throw new InvalidDataException($"A GPX <{kind}> has an invalid time: {timeText}");
            raw.Add(new TrackPoint(time.UtcDateTime, lat, lon));
            if (raw.Count > maxPoints)
                throw new InvalidDataException("The GPX file has too many track points to read.");
        }
        return new GpxTrack(Split(raw), raw.Count);
    }

    /// <summary>
    /// The position at <paramref name="utc"/>: on the line between the bracketing points of a segment, or at the
    /// nearest end of a segment within <paramref name="maxGap"/>; null when no point is that close.
    /// </summary>
    public GpsPoint? Match(DateTime utc, TimeSpan maxGap)
    {
        if (maxGap < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maxGap));
        GpsPoint? best = null;
        var closest = TimeSpan.MaxValue;
        // A position between two points of one segment beats a clamped end of another; on a tie of the same kind the
        // later segment wins (as in ExifTool's -geotag).
        var bestKind = 2;
        foreach (var segment in Segments)
        {
            if (segment.Count == 0)
                continue;
            var first = segment[0];
            var last = segment[^1];
            if (utc < first.Utc || utc > last.Utc)
            {
                var edge = utc < first.Utc ? first : last;
                var distance = (utc - edge.Utc).Duration();
                if (distance <= maxGap && (1 < bestKind || 1 == bestKind && distance <= closest))
                {
                    bestKind = 1;
                    closest = distance;
                    best = new GpsPoint(edge.Latitude, edge.Longitude);
                }
                continue;
            }
            // Inside the segment: find the pair whose times bracket the moment, without crossing a pause longer than
            // maxGap (segments are already split at such pauses).
            for (var i = 1; i < segment.Count; i++)
            {
                var a = segment[i - 1];
                var b = segment[i];
                if (utc > b.Utc)
                    continue;
                var span = b.Utc - a.Utc;
                var fraction = span <= TimeSpan.Zero ? 0 : (double)(utc - a.Utc).Ticks / span.Ticks;
                var distance = TimeSpan.FromTicks(Math.Min((utc - a.Utc).Duration().Ticks, (b.Utc - utc).Duration().Ticks));
                if (distance <= maxGap && (0 < bestKind || 0 == bestKind && distance <= closest))
                {
                    bestKind = 0;
                    closest = distance;
                    best = new GpsPoint(a.Latitude + fraction * (b.Latitude - a.Latitude),
                        a.Longitude + fraction * (b.Longitude - a.Longitude));
                }
                break;
            }
        }
        return best;
    }

    /// <summary>
    /// Splits the timed points at non-increasing times and at pauses longer than <see cref="MaxPhotoGap"/>; the latter
    /// is also the default photo-to-point limit, so no line is ever drawn across a gap a photo couldn't span.
    /// </summary>
    private static IReadOnlyList<IReadOnlyList<TrackPoint>> Split(List<TrackPoint> points)
    {
        points.Sort((a, b) => a.Utc.CompareTo(b.Utc));
        var segments = new List<IReadOnlyList<TrackPoint>>();
        var current = new List<TrackPoint>();
        foreach (var point in points)
        {
            if (current.Count > 0 && (point.Utc <= current[^1].Utc || point.Utc - current[^1].Utc > MaxPhotoGap))
            {
                segments.Add(current);
                current = [];
            }
            current.Add(point);
        }
        if (current.Count > 0)
            segments.Add(current);
        return segments;
    }

    /// <summary>ExifTool's default maximum time between a photo and a track point.</summary>
    public static readonly TimeSpan MaxPhotoGap = TimeSpan.FromMinutes(30);

    private static string Local(XElement element) => element.Name.LocalName;

    private static bool TryNumber(string? text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    /// <summary>An xsd:dateTime with a UTC designator or an offset, as GPX requires.</summary>
    private static DateTimeOffset? ParseTime(string text)
    {
        if (text.Length < 5 || (text[^1] != 'Z' && text[^1] != 'z' && !HasOffset(text)))
            return null;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time) ? time : null;
    }

    private static bool HasOffset(string text)
    {
        for (var i = text.Length - 6; i >= 0; i--)
            if (text[i] is '+' or '-' && i + 6 <= text.Length && text[i + 3] == ':'
                && char.IsAsciiDigit(text[i + 1]) && char.IsAsciiDigit(text[i + 2])
                && char.IsAsciiDigit(text[i + 4]) && char.IsAsciiDigit(text[i + 5]))
                return true;
        return false;
    }

    /// <summary>A stream that refuses more than <paramref name="limit"/> bytes, so a huge file stops at once.</summary>
    private sealed class LimitedReadStream(Stream inner, int limit) : Stream
    {
        private int _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => _read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var allowed = Math.Min(count, limit - _read);
            if (allowed <= 0)
                throw new InvalidDataException("The GPX file is too large to read.");
            var n = inner.Read(buffer, offset, allowed);
            _read += n;
            return n;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
