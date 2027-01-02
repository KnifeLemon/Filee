// GPX 1.0 / 1.1 in and out. Reading turns every waypoint into a Point, every route into a LineString and every track
// into a LineString (one segment) or MultiLineString (several), with name, comment, description, source, symbol, type,
// time and the point's elevation (as the height). "gpx_type" says which of the three a feature was. Per-point times of
// tracks and routes are kept on the line (GeoLineString.Times), so a GPX track can be used to geotag photos by their
// capture time. Writing puts Points into waypoints (skipping companion points already carried by a sibling route line,
// as in RTZ), lines into tracks (or routes when gpx_type says "route"), and the outlines of polygons into tracks, since
// GPX has no areas; only the fields above survive. Writing keeps point times when a line has them. GPX is WGS 84.

using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Filee.Engines.Geo;

internal static class GpxFormat
{
    private static readonly XNamespace Gpx = "http://www.topografix.com/GPX/1/1";

    /// <summary>The attributes GPX can hold, in the order of its schema; "elevation" and "time" are written per point.</summary>
    private static readonly string[] Fields = ["name", "cmt", "desc", "src", "sym", "number", "type"];

    public static GeoDataset Read(string path, CancellationToken cancellationToken)
    {
        XDocument document;
        using (var stream = File.OpenRead(path))
            document = GeoXml.Load(stream);
        var root = document.Root;
        if (root is null || !root.Name.LocalName.Equals("gpx", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The file is XML but not GPX: the root element is not <gpx>.");

        var dataset = new GeoDataset { Name = Path.GetFileNameWithoutExtension(path) };
        foreach (var element in root.Elements())
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (element.Name.LocalName)
            {
                case "wpt":
                    {
                        var properties = Properties(element, "waypoint");
                        var point = Position(element);
                        dataset.Features.Add(new GeoFeature(new GeoPoint(point), properties));
                        break;
                    }
                case "rte":
                    {
                        var routePoints = element.Elements().Where(e => e.Name.LocalName == "rtept").ToList();
                        var line = Line(routePoints);
                        var names = routePoints
                            .Select(p => Child(p, "name"))
                            .Select(n => string.IsNullOrEmpty(n) ? null : n)
                            .ToList();
                        var pointNames = names.Any(n => n is not null) ? names : null;
                        dataset.Features.Add(new GeoFeature(line.Points.Count < 2 ? null : new GeoLineString(line.Points, line.Times, pointNames), Properties(element, "route")));
                        break;
                    }
                case "trk":
                    {
                        var segments = element.Elements().Where(e => e.Name.LocalName == "trkseg")
                            .Select(s => Line(s.Elements().Where(e => e.Name.LocalName == "trkpt").ToList()))
                            .Where(l => l.Points.Count >= 2).ToList();
                        GeoGeometry? geometry = segments.Count switch
                        {
                            0 => null,
                            1 => new GeoLineString(segments[0].Points, segments[0].Times),
                            _ => new GeoMultiLineString(segments.Select(l => new GeoLineString(l.Points, l.Times)).ToList()),
                        };
                        dataset.Features.Add(new GeoFeature(geometry, Properties(element, "track")));
                        break;
                    }
            }
        }
        return dataset;
    }

    private static List<KeyValuePair<string, object?>> Properties(XElement element, string kind)
    {
        var properties = new List<KeyValuePair<string, object?>> { new("gpx_type", kind) };
        foreach (var name in new[] { "name", "cmt", "desc", "src", "sym", "number", "type", "time" })
        {
            var value = Child(element, name);
            if (!string.IsNullOrEmpty(value))
                properties.Add(new(name, name == "number" ? GeoText.Typed(value) : value));
        }
        return properties;
    }

    /// <summary>The points of one segment or route, with their UTC times (null where a point says none).</summary>
    private static (List<Coord> Points, List<DateTime?>? Times) Line(List<XElement> points)
    {
        var coords = new List<Coord>(points.Count);
        var times = new List<DateTime?>(points.Count);
        var anyTime = false;
        foreach (var point in points)
        {
            coords.Add(Position(point));
            var time = PointTime(Child(point, "time"));
            anyTime |= time is not null;
            times.Add(time);
        }
        return (coords, anyTime ? times : null);
    }

    private static string? Child(XElement parent, string name) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();

    private static Coord Position(XElement point)
    {
        if (!GeoXml.TryNumber((string?)point.Attribute("lon") ?? "", out var lon) || !GeoXml.TryNumber((string?)point.Attribute("lat") ?? "", out var lat))
            throw new InvalidDataException($"A GPX <{point.Name.LocalName}> has no valid lat and lon.");
        if (lat is < -90 or > 90 || lon is < -180 or > 360)
            throw new InvalidDataException($"A GPX <{point.Name.LocalName}> is outside the Earth (lat {lat}, lon {lon}).");
        var elevation = Child(point, "ele");
        return new Coord(lon, lat, elevation is not null && GeoXml.TryNumber(elevation, out var z) ? z : double.NaN);
    }

    // ---- Writing ----

    /// <summary>Writes a GPX 1.1 file; returns true if some attributes or polygon areas could not be kept.</summary>
    public static bool Write(GeoDataset dataset, string path, CancellationToken cancellationToken)
    {
        var lossy = false;
        var settings = new XmlWriterSettings { Indent = true, IndentChars = "  ", Encoding = new System.Text.UTF8Encoding(false), CheckCharacters = false };
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        using var writer = XmlWriter.Create(stream, settings);
        writer.WriteStartDocument();
        writer.WriteStartElement("gpx", Gpx.NamespaceName);
        writer.WriteAttributeString("version", "1.1");
        writer.WriteAttributeString("creator", "Filee");
        var hasRouteLine = dataset.Features.Any(f => f.Role == GeoFeatureRole.RouteLine && f.Geometry is not null);
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "gpx_type", "time" };
        foreach (var field in Fields)
            kept.Add(field);
        foreach (var feature in dataset.Features)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (feature.Geometry is not { } geometry)
                continue;
            lossy |= feature.Properties.Any(p => !kept.Contains(p.Key) && GeoText.ToText(p.Value).Length > 0);
            // Companion waypoints already emitted as <rtept> inside a sibling <rte> are not repeated as loose <wpt>.
            if (hasRouteLine && feature.Role == GeoFeatureRole.RoutePoint)
                continue;
            var asRoute = string.Equals(feature.FindText("gpx_type"), "route", StringComparison.OrdinalIgnoreCase);
            // Points become waypoints; every line, and the outline of every polygon, is a segment of the feature's track
            // (or a route of its own), so one feature stays one track.
            var lines = new List<GeoLineString>();
            var outlines = false;
            foreach (var part in geometry.Parts())
            {
                switch (part)
                {
                    case GeoPoint point:
                        WritePoint(writer, "wpt", point.Position, feature, withFields: true);
                        break;
                    case GeoLineString line:
                        lines.Add(line);
                        break;
                    case GeoPolygon polygon:
                        lossy = outlines = true;
                        lines.AddRange(polygon.Rings.Select(ring => new GeoLineString(ring)));
                        break;
                }
            }
            if (lines.Count > 0)
                WriteLines(writer, lines, feature, asRoute && !outlines);
        }
        writer.WriteEndElement();
        writer.WriteEndDocument();
        return lossy;
    }

    private static void WriteLines(XmlWriter writer, IReadOnlyList<GeoLineString> lines, GeoFeature feature, bool route)
    {
        if (route)
        {
            // A route is one line; extra parts become routes of their own.
            foreach (var line in lines)
            {
                writer.WriteStartElement("rte");
                WriteFields(writer, feature, trackFields: true);
                for (var i = 0; i < line.Points.Count; i++)
                    WritePoint(writer, "rtept", line.Points[i], feature, withFields: false, pointName: line.PointNames?[i]);
                writer.WriteEndElement();
            }
            return;
        }
        writer.WriteStartElement("trk");
        WriteFields(writer, feature, trackFields: true);
        foreach (var line in lines)
        {
            writer.WriteStartElement("trkseg");
            for (var i = 0; i < line.Points.Count; i++)
                WritePoint(writer, "trkpt", line.Points[i], feature, withFields: false, pointTime: line.Times?[i]);
            writer.WriteEndElement();
        }
        writer.WriteEndElement();
    }

    private static void WritePoint(XmlWriter writer, string element, Coord point, GeoFeature feature, bool withFields, DateTime? pointTime = null, string? pointName = null)
    {
        writer.WriteStartElement(element);
        writer.WriteAttributeString("lat", GeoText.Degrees(point.Y));
        writer.WriteAttributeString("lon", GeoText.Degrees(point.X));
        if (point.HasZ)
            writer.WriteElementString("ele", GeoText.Height(point.Z));
        if (pointTime is { } timestamp)
            writer.WriteElementString("time", timestamp.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        if (withFields)
        {
            if (Time(feature.FindText("time")) is { } time)
                writer.WriteElementString("time", time);
            WriteFields(writer, feature, trackFields: false);
        }
        else if (!string.IsNullOrEmpty(pointName))
        {
            writer.WriteElementString("name", GeoXml.Clean(pointName));
        }
        writer.WriteEndElement();
    }

    /// <summary>The GPX fields in schema order; "number" belongs to routes and tracks only.</summary>
    private static void WriteFields(XmlWriter writer, GeoFeature feature, bool trackFields)
    {
        foreach (var field in Fields)
        {
            if (field == "number" && !trackFields)
                continue;
            if (field is "sym" && trackFields)
                continue;
            var text = feature.FindText(field);
            if (text is null)
                continue;
            if (field == "number" && !uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                continue;
            writer.WriteElementString(field, GeoXml.Clean(text));
        }
    }

    /// <summary>An xsd:dateTime from a time attribute in any common ISO form, or null if it isn't one.</summary>
    private static string? Time(string? text) =>
        text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
            : null;

    private static DateTime? PointTime(string? text) =>
        text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time) ? time.UtcDateTime : null;
}
