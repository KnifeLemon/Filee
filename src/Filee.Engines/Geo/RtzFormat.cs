// RTZ route exchange XML (IEC 61174) in and out. Reading accepts RTZ 1.0, 1.1 and 1.2 (matched on <route> in one of
// the three CIRM namespaces), turns the waypoints into one route LineString (with gpx_type="route", route name and
// per-point names, when there are at least two waypoints) plus one Point feature per waypoint carrying id, name,
// radius and leg geometryType. Schedules and extensions are ignored. Writing emits RTZ 1.0 (UTF-8) to a temp file
// beside the output and moves it into place only on success. Positions are WGS 84 decimal degrees.

using System.Globalization;
using System.Text;
using System.Xml;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Geo;

internal static class RtzFormat
{
    internal const string Rtz10Namespace = "http://www.cirm.org/RTZ/1/0";
    internal const string Rtz11Namespace = "http://www.cirm.org/RTZ/1/1";
    internal const string Rtz12Namespace = "http://www.cirm.org/RTZ/1/2";

    /// <summary>The largest .rtz file read: real voyage routes are kilobytes, even dense tracks stay well below this.</summary>
    internal const long MaxFileBytes = 64L << 20;

    /// <summary>Maximum waypoints read from or written to one RTZ route, keeping memory bounded.</summary>
    internal const int MaxWaypoints = 100_000;

    private const string SizeLimitSentinel = "__rtz_size_limit__";

    private static readonly HashSet<string> SupportedNamespaces = new(StringComparer.Ordinal)
    {
        Rtz10Namespace,
        Rtz11Namespace,
        Rtz12Namespace,
    };

    private sealed record Waypoint(
        Coord Position,
        object? Id,
        string? Name,
        double? Radius,
        string? GeometryType);

    /// <summary>
    /// Reads an IEC 61174 RTZ 1.0, 1.1 or 1.2 route into a <see cref="GeoDataset"/>.
    /// Produces one route <see cref="GeoLineString"/> feature (when there are at least two waypoints) followed by one
    /// <see cref="GeoPoint"/> feature per waypoint in file order. Duplicate waypoint ids are kept in file order;
    /// schedules and extensions are skipped.
    /// </summary>
    public static GeoDataset Read(
        string path,
        CancellationToken cancellationToken,
        long maxBytes = MaxFileBytes,
        int maxWaypoints = MaxWaypoints)
    {
        using var file = File.OpenRead(path);
        if (file.Length > maxBytes)
            throw TooLargeBytes();

        using var limited = new LimitedStream(file, maxBytes, SizeLimitSentinel);
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 0,
            MaxCharactersInDocument = Math.Max(1, maxBytes),
            CheckCharacters = false,
            IgnoreComments = true,
            IgnoreWhitespace = true,
            IgnoreProcessingInstructions = true,
        };

        string? routeName = null;
        var waypoints = new List<Waypoint>();
        try
        {
            using var xml = XmlReader.Create(limited, settings);
            xml.MoveToContent();
            if (xml.NodeType != XmlNodeType.Element
                || !xml.LocalName.Equals("route", StringComparison.Ordinal)
                || !SupportedNamespaces.Contains(xml.NamespaceURI))
            {
                throw new ConversionRefusedException("error.rtz_not_rtz");
            }

            var rootNamespace = xml.NamespaceURI;
            if (!xml.IsEmptyElement)
            {
                var sawWaypoints = false;
                xml.Read();
                while (!xml.EOF && !(xml.NodeType == XmlNodeType.EndElement && xml.Depth == 0))
                {
                    if (xml.NodeType != XmlNodeType.Element || xml.Depth != 1)
                    {
                        xml.Read();
                        continue;
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    if (xml.NamespaceURI != rootNamespace)
                    {
                        xml.Skip();
                        continue;
                    }
                    switch (xml.LocalName)
                    {
                        case "routeInfo":
                            var name = xml.GetAttribute("routeName")?.Trim();
                            if (!string.IsNullOrEmpty(name))
                                routeName = name;
                            xml.Skip();
                            break;
                        case "waypoints" when !sawWaypoints:
                            sawWaypoints = true;
                            ReadWaypoints(xml, rootNamespace, waypoints, maxWaypoints, cancellationToken);
                            break;
                        default:
                            xml.Skip();
                            break;
                    }
                }
            }
        }
        catch (InvalidDataException ex) when (ex.Message == SizeLimitSentinel)
        {
            throw TooLargeBytes();
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"The file is not valid XML ({ex.Message})", ex);
        }

        if (waypoints.Count == 0)
            throw new ConversionRefusedException("error.geo_empty");

        var dataset = new GeoDataset
        {
            Name = !string.IsNullOrEmpty(routeName) ? routeName : Path.GetFileNameWithoutExtension(path),
        };

        var hasRouteLine = waypoints.Count >= 2;
        if (hasRouteLine)
        {
            var coords = new List<Coord>(waypoints.Count);
            List<string?>? pointNames = null;
            for (var i = 0; i < waypoints.Count; i++)
            {
                coords.Add(waypoints[i].Position);
                if (waypoints[i].Name is not null)
                {
                    pointNames ??= [.. new string?[waypoints.Count]];
                    pointNames[i] = waypoints[i].Name;
                }
            }
            var routeProps = new List<KeyValuePair<string, object?>> { new("gpx_type", "route") };
            if (!string.IsNullOrEmpty(routeName))
                routeProps.Add(new("name", routeName));
            dataset.Features.Add(new GeoFeature(
                new GeoLineString(coords, pointNames: pointNames), routeProps, GeoFeatureRole.RouteLine));
        }

        // Waypoints are tagged as RoutePoint only when a sibling RouteLine carries them too; a single-waypoint
        // route has no line and stays Standalone so GPX still writes it as a <wpt>.
        var pointRole = hasRouteLine ? GeoFeatureRole.RoutePoint : GeoFeatureRole.Standalone;
        foreach (var wp in waypoints)
        {
            var props = new List<KeyValuePair<string, object?>>(4);
            if (wp.Id is not null)
                props.Add(new("id", wp.Id));
            if (wp.Name is not null)
                props.Add(new("name", wp.Name));
            if (wp.Radius is { } radius)
                props.Add(new("radius", radius));
            if (wp.GeometryType is not null)
                props.Add(new("geometryType", wp.GeometryType));
            dataset.Features.Add(new GeoFeature(new GeoPoint(wp.Position), props, pointRole));
        }

        return dataset;
    }

    private static void ReadWaypoints(
        XmlReader xml,
        string rootNamespace,
        List<Waypoint> waypoints,
        int maxWaypoints,
        CancellationToken cancellationToken)
    {
        if (xml.IsEmptyElement)
        {
            xml.Read();
            return;
        }

        double? defaultRadius = null;
        string? defaultGeometryType = null;
        var depth = xml.Depth;
        xml.Read();
        while (!xml.EOF && !(xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth))
        {
            if (xml.NodeType != XmlNodeType.Element || xml.Depth != depth + 1)
            {
                xml.Read();
                continue;
            }
            if (xml.NamespaceURI != rootNamespace)
            {
                xml.Skip();
                continue;
            }
            switch (xml.LocalName)
            {
                case "defaultWaypoint":
                    ReadDefaultWaypoint(xml, rootNamespace, ref defaultRadius, ref defaultGeometryType);
                    break;
                case "waypoint":
                    if (waypoints.Count % 1024 == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    if (waypoints.Count >= maxWaypoints)
                        throw TooManyWaypoints(maxWaypoints);
                    waypoints.Add(ReadWaypoint(xml, rootNamespace, defaultRadius, waypoints.Count > 0 ? defaultGeometryType : null));
                    break;
                default:
                    xml.Skip();
                    break;
            }
        }
        if (xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth)
            xml.Read();
    }

    private static void ReadDefaultWaypoint(
        XmlReader xml,
        string rootNamespace,
        ref double? defaultRadius,
        ref string? defaultGeometryType)
    {
        if (TryRadius(xml.GetAttribute("radius"), out var radius))
            defaultRadius = radius;
        if (xml.IsEmptyElement)
        {
            xml.Read();
            return;
        }
        var depth = xml.Depth;
        xml.Read();
        while (!xml.EOF && !(xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth))
        {
            if (xml.NodeType == XmlNodeType.Element && xml.Depth == depth + 1
                && xml.NamespaceURI == rootNamespace && xml.LocalName == "leg")
            {
                var geometryType = xml.GetAttribute("geometryType")?.Trim();
                if (!string.IsNullOrEmpty(geometryType))
                    defaultGeometryType = geometryType;
                xml.Skip();
            }
            else if (xml.NodeType == XmlNodeType.Element)
            {
                xml.Skip();
            }
            else
            {
                xml.Read();
            }
        }
        if (xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth)
            xml.Read();
    }

    private static Waypoint ReadWaypoint(
        XmlReader xml,
        string rootNamespace,
        double? defaultRadius,
        string? defaultGeometryType)
    {
        var rawId = xml.GetAttribute("id")?.Trim();
        object? id = string.IsNullOrEmpty(rawId) ? null
            : long.TryParse(rawId, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var numericId)
                ? numericId : rawId;
        var name = xml.GetAttribute("name")?.Trim();
        if (string.IsNullOrEmpty(name))
            name = null;
        double? radius = TryRadius(xml.GetAttribute("radius"), out var parsedRadius) ? parsedRadius : defaultRadius;

        Coord? position = null;
        string? geometryType = null;

        if (xml.IsEmptyElement)
        {
            xml.Read();
        }
        else
        {
            var depth = xml.Depth;
            xml.Read();
            while (!xml.EOF && !(xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth))
            {
                if (xml.NodeType != XmlNodeType.Element || xml.Depth != depth + 1)
                {
                    xml.Read();
                    continue;
                }
                if (xml.NamespaceURI != rootNamespace)
                {
                    xml.Skip();
                    continue;
                }
                switch (xml.LocalName)
                {
                    case "position":
                        position = ParsePosition(xml.GetAttribute("lat"), xml.GetAttribute("lon"));
                        xml.Skip();
                        break;
                    case "leg":
                        var legGeometry = xml.GetAttribute("geometryType")?.Trim();
                        if (!string.IsNullOrEmpty(legGeometry))
                            geometryType = legGeometry;
                        xml.Skip();
                        break;
                    default:
                        xml.Skip();
                        break;
                }
            }
            if (xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth)
                xml.Read();
        }

        if (position is not { } coord)
            throw new InvalidDataException("An RTZ <waypoint> has no <position>.");

        return new Waypoint(coord, id, name, radius, geometryType ?? defaultGeometryType);
    }

    private static Coord ParsePosition(string? latText, string? lonText)
    {
        if (!GeoXml.TryNumber(latText?.Trim() ?? "", out var lat) || !GeoXml.TryNumber(lonText?.Trim() ?? "", out var lon))
            throw new InvalidDataException("An RTZ <waypoint> has no valid lat and lon.");
        if (lat is < -90 or > 90 || lon is < -180 or > 180)
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"An RTZ <waypoint> is outside the Earth (lat {lat}, lon {lon})."));
        return new Coord(lon, lat);
    }

    private static bool TryRadius(string? text, out double radius)
    {
        if (text is not null && GeoXml.TryNumber(text.Trim(), out radius) && radius >= 0)
            return true;
        radius = 0;
        return false;
    }

    // ---- Writing ----

    /// <summary>
    /// Writes an RTZ 1.0 route (<c>http://www.cirm.org/RTZ/1/0</c>, UTF-8) to <paramref name="path"/> via a temporary
    /// file in the same folder moved into place on completion, so a failed or refused write never touches an existing
    /// output. Source selection: the first route (<c>gpx_type</c> = <c>route</c>) wins; if none, the first track or
    /// line feature (<see cref="GeoLineString"/> / <see cref="GeoMultiLineString"/>); if none, all point features
    /// (<see cref="GeoPoint"/> / <see cref="GeoMultiPoint"/>) in file order. Tracks or point lists exceeding
    /// <paramref name="maxWaypoints"/> are refused rather than silently thinned. Returns true if something had no place in
    /// the route: other features, heights, attributes RTZ doesn't know, or the gaps between a track's parts.
    /// </summary>
    public static bool Write(
        GeoDataset dataset,
        string path,
        CancellationToken cancellationToken,
        int maxWaypoints = MaxWaypoints)
    {
        if (dataset.Features.Count == 0)
            throw new ConversionRefusedException("error.geo_empty");

        var (routeName, waypoints, lossy) = SelectRoute(dataset, maxWaypoints);
        foreach (var wp in waypoints)
            ValidateWritable(wp.Position);

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)!;
        var temp = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var settings = new XmlWriterSettings
            {
                Indent = true,
                IndentChars = "  ",
                Encoding = new UTF8Encoding(false),
                CheckCharacters = false,
            };
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            using (var writer = XmlWriter.Create(stream, settings))
            {
                writer.WriteStartDocument();
                writer.WriteStartElement("route", Rtz10Namespace);
                writer.WriteAttributeString("version", "1.0");

                writer.WriteStartElement("routeInfo");
                writer.WriteAttributeString("routeName", GeoXml.Clean(routeName));
                writer.WriteEndElement();

                writer.WriteStartElement("waypoints");
                for (var i = 0; i < waypoints.Count; i++)
                {
                    if (i % 1024 == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    var wp = waypoints[i];
                    var lon = NormalizeLongitude(wp.Position.X);

                    writer.WriteStartElement("waypoint");
                    writer.WriteAttributeString("id", (i + 1).ToString(CultureInfo.InvariantCulture));
                    if (!string.IsNullOrEmpty(wp.Name))
                        writer.WriteAttributeString("name", GeoXml.Clean(wp.Name));
                    if (wp.Radius is { } radius)
                        writer.WriteAttributeString("radius", FormatNumber(radius));

                    writer.WriteStartElement("position");
                    writer.WriteAttributeString("lat", FormatCoord(wp.Position.Y));
                    writer.WriteAttributeString("lon", FormatCoord(lon));
                    writer.WriteEndElement();

                    if (!string.IsNullOrEmpty(wp.GeometryType))
                    {
                        writer.WriteStartElement("leg");
                        writer.WriteAttributeString("geometryType", wp.GeometryType);
                        writer.WriteEndElement();
                    }

                    writer.WriteEndElement();
                }
                writer.WriteEndElement();
                writer.WriteEndElement();
                writer.WriteEndDocument();
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, fullPath, overwrite: true);
            return lossy;
        }
        catch
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static (string RouteName, List<Waypoint> Waypoints, bool Lossy) SelectRoute(GeoDataset dataset, int maxWaypoints)
    {
        var pointFeatures = dataset.Features
            .Where(f => f.Geometry is GeoPoint)
            .Select(f => (Feature: f, Point: ((GeoPoint)f.Geometry!).Position))
            .ToList();

        // 1. First route (gpx_type = "route").
        foreach (var feature in dataset.Features)
        {
            if (!string.Equals(feature.FindText("gpx_type"), "route", StringComparison.OrdinalIgnoreCase))
                continue;
            if (ExtractLine(feature.Geometry, maxWaypoints) is { } route)
            {
                var name = feature.FindText("name", "title", "label") ?? dataset.Name;
                return Line(feature, name, route);
            }
        }

        // 2. First track / line feature.
        foreach (var feature in dataset.Features)
        {
            if (ExtractLine(feature.Geometry, maxWaypoints) is { } track)
            {
                var name = feature.FindText("name", "title", "label") ?? dataset.Name;
                return Line(feature, name, track);
            }
        }

        // 3. Points only, in file order.
        var points = new List<Waypoint>();
        var lossy = false;
        foreach (var feature in dataset.Features)
        {
            lossy |= feature.Geometry is not (GeoPoint or GeoMultiPoint) || LosesDetails(feature, WaypointFields);
            if (feature.Geometry is null)
                continue;
            var name = feature.FindText("name", "title", "label");
            var radius = ReadRadius(feature);
            var geometryType = ReadGeometryType(feature);
            var single = feature.Geometry is GeoPoint;
            foreach (var part in feature.Geometry.Parts())
            {
                if (part is not GeoPoint pt)
                    continue;
                if (points.Count >= maxWaypoints)
                    throw TooManyWaypoints(maxWaypoints);
                points.Add(new Waypoint(pt.Position, null, single ? name : null, single ? radius : null, single ? geometryType : null));
            }
        }

        if (points.Count == 0)
            throw new ConversionRefusedException("error.geo_unsupported_shape");

        return (dataset.Name, points, lossy);

        (string RouteName, List<Waypoint> Waypoints, bool Lossy) Line(
            GeoFeature chosen, string name, (List<Coord> Coords, IReadOnlyList<string?>? PointNames) line)
        {
            var waypoints = BuildLineWaypoints(line.Coords, line.PointNames, pointFeatures, out var companions);
            var used = 1 + (companions ? pointFeatures.Count : 0);
            var lossy = used < dataset.Features.Count
                || chosen.Geometry is not GeoLineString && chosen.Geometry!.Parts().Take(2).Count() > 1
                || LosesDetails(chosen, RouteFields)
                || companions && pointFeatures.Any(p => LosesDetails(p.Feature, WaypointFields));
            return (name, waypoints, lossy);
        }
    }

    // What SelectRoute reads from a feature's attributes; waypoint ids are numbered anew.
    private static readonly HashSet<string> RouteFields = new(StringComparer.OrdinalIgnoreCase) { "gpx_type", "name", "title", "label" };

    private static readonly HashSet<string> WaypointFields = new(RouteFields, StringComparer.OrdinalIgnoreCase)
    {
        "id", "radius", "geometryType", "geometry_type",
    };

    private static bool LosesDetails(GeoFeature feature, HashSet<string> kept) =>
        feature.Geometry is { HasZ: true } or GeoLineString { Times: not null }
        || feature.Properties.Any(p => !kept.Contains(p.Key) && GeoText.ToText(p.Value).Length > 0);

    private static (List<Coord> Coords, IReadOnlyList<string?>? PointNames)? ExtractLine(GeoGeometry? geometry, int maxWaypoints)
    {
        if (geometry is null)
            return null;
        if (geometry is GeoLineString single)
        {
            if (single.Points.Count == 0)
                return null;
            if (single.Points.Count > maxWaypoints)
                throw TooManyWaypoints(maxWaypoints);
            return ([.. single.Points], single.PointNames);
        }

        var coords = new List<Coord>();
        foreach (var part in geometry.Parts())
        {
            if (part is not GeoLineString line)
                continue;
            if (coords.Count + line.Points.Count > maxWaypoints)
                throw TooManyWaypoints(maxWaypoints);
            coords.AddRange(line.Points);
        }
        return coords.Count > 0 ? (coords, null) : null;
    }

    /// <summary>
    /// Pairs a selected route or track line with companion point features when they align 1-to-1 by position (as after
    /// an RTZ → GeoJSON / KML round trip), so waypoint names, radii and leg geometry types survive.
    /// </summary>
    private static List<Waypoint> BuildLineWaypoints(
        List<Coord> coords,
        IReadOnlyList<string?>? pointNames,
        List<(GeoFeature Feature, Coord Point)> pointFeatures,
        out bool aligned)
    {
        aligned = pointFeatures.Count == coords.Count;
        if (aligned)
        {
            for (var i = 0; i < coords.Count; i++)
            {
                if (Math.Abs(pointFeatures[i].Point.X - coords[i].X) > 1e-7
                    || Math.Abs(pointFeatures[i].Point.Y - coords[i].Y) > 1e-7)
                {
                    aligned = false;
                    break;
                }
            }
        }

        var waypoints = new List<Waypoint>(coords.Count);
        for (var i = 0; i < coords.Count; i++)
        {
            var name = pointNames is not null && i < pointNames.Count ? pointNames[i] : null;
            double? radius = null;
            string? geometryType = null;
            if (aligned)
            {
                var companion = pointFeatures[i].Feature;
                name ??= companion.FindText("name", "title", "label");
                radius = ReadRadius(companion);
                geometryType = ReadGeometryType(companion);
            }
            waypoints.Add(new Waypoint(coords[i], null, name, radius, geometryType));
        }
        return waypoints;
    }

    private static double? ReadRadius(GeoFeature feature) => feature.Find("radius") switch
    {
        double value when double.IsFinite(value) && value >= 0 => value,
        long whole when whole >= 0 => whole,
        string text when TryRadius(text, out var parsed) => parsed,
        _ => null,
    };

    private static string? ReadGeometryType(GeoFeature feature)
    {
        var text = feature.FindText("geometryType", "geometry_type");
        if (text is null)
            return null;
        if (text.Equals("Loxodrome", StringComparison.OrdinalIgnoreCase))
            return "Loxodrome";
        if (text.Equals("Orthodrome", StringComparison.OrdinalIgnoreCase))
            return "Orthodrome";
        return null;
    }

    private static void ValidateWritable(Coord position)
    {
        var lon = NormalizeLongitude(position.X);
        if (!position.IsFinite || position.Y is < -90 or > 90 || lon is < -180 or > 180)
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"A waypoint is outside the Earth (lat {position.Y}, lon {position.X})."));
    }

    private static double NormalizeLongitude(double lon)
    {
        if (lon is > 180 and <= 360)
            return lon - 360;
        if (lon is < -180 and >= -360)
            return lon + 360;
        return lon;
    }

    private static string FormatCoord(double value)
    {
        var text = value.ToString("0.######", CultureInfo.InvariantCulture);
        return text == "-0" ? "0" : text;
    }

    private static string FormatNumber(double value) => GeoText.Number(value);

    private static ConversionRefusedException TooLargeBytes() =>
        new("error.rtz_too_large", $"{MaxFileBytes / (1 << 20)} MB");

    private static ConversionRefusedException TooManyWaypoints(int limit) =>
        new("error.rtz_too_large", limit.ToString(CultureInfo.InvariantCulture));
}
