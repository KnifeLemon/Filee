// OGC GeoPackage (.gpkg, #1007) vector feature reader, in managed code with no SQLite or GDAL dependency.
// Reads gpkg_contents, gpkg_geometry_columns and gpkg_spatial_ref_sys via SqliteFile, decodes GeoPackage binary
// geometries (GP header + standard / ISO / EWKB well-known binary) and table attributes into Filee's GeoDataset.
// Multiple feature or attribute tables are combined into one dataset with a "layer" attribute naming each source table;
// attribute-only tables become features without geometry; raster tile tables are skipped when vector tables exist and
// refused with error.gpkg_tiles_only when the file contains only tiles. Non-geometry BLOB columns are omitted.

using System.Buffers.Binary;
using Filee.Core.Conversion;

namespace Filee.Engines.Geo.GeoPackage;

internal static class GeoPackageFormat
{
    /// <summary>Maximum features read from one GeoPackage across all tables.</summary>
    internal const int DefaultMaxFeatures = 1_000_000;

    /// <summary>Maximum total coordinate positions read across one GeoPackage.</summary>
    internal const long DefaultMaxTotalCoordinates = 20_000_000;

    /// <summary>Maximum readable tables in gpkg_contents.</summary>
    internal const int DefaultMaxTables = 1_000;

    /// <summary>Maximum nesting depth of WKB GeometryCollection / Multi* geometries.</summary>
    internal const int MaxWkbDepth = 32;

    private sealed record ContentEntry(string TableName, bool IsFeatures, int? SrsId);

    private sealed record GeometryColumnEntry(string TableName, string ColumnName, int? SrsId);

    private sealed record SrsEntry(int SrsId, string? Name, string? Organization, int? OrgCoordsysId, string? Definition)
    {
        public string Label => !string.IsNullOrWhiteSpace(Name) ? Name
            : !string.IsNullOrWhiteSpace(Organization) && OrgCoordsysId is { } code ? $"{Organization}:{code}"
            : $"SRID {SrsId}";
    }

    private enum GeometryStatus { Valid, Extended, NonFinite }

    private readonly record struct ParsedGeometry(GeometryStatus Status, GeoGeometry? Geometry, int SrsId);

    /// <summary>Reads all vector feature and attribute tables from a GeoPackage file into a WGS 84 <see cref="GeoDataset"/>.</summary>
    public static GeoDataset Read(string path, CancellationToken cancellationToken,
        SqliteLimits? sqliteLimits = null,
        int maxFeatures = DefaultMaxFeatures,
        long maxTotalCoordinates = DefaultMaxTotalCoordinates)
    {
        using var db = SqliteFile.Open(path, cancellationToken, sqliteLimits);
        return Read(db, Path.GetFileNameWithoutExtension(path), cancellationToken, maxFeatures, maxTotalCoordinates);
    }

    /// <summary>Reads all vector feature and attribute tables from an already opened <see cref="SqliteFile"/>.</summary>
    internal static GeoDataset Read(SqliteFile db, string datasetName, CancellationToken cancellationToken,
        int maxFeatures = DefaultMaxFeatures,
        long maxTotalCoordinates = DefaultMaxTotalCoordinates)
    {
        var contentsTable = db.FindTable("gpkg_contents")
            ?? throw new ConversionRefusedException("error.gpkg_not_gpkg");

        var (entries, tileTableCount) = ReadContents(db, contentsTable, cancellationToken);
        if (entries.Count == 0)
        {
            if (tileTableCount > 0)
                throw new ConversionRefusedException("error.gpkg_tiles_only");
            throw new ConversionRefusedException("error.geo_empty");
        }

        // gpkg_contents may name a view, which has no rows of its own in the file: leave such a layer out, keep the others.
        var skippedLayers = entries.RemoveAll(e => db.FindTable(e.TableName) is null);
        if (entries.Count == 0)
            throw new ConversionRefusedException("error.geo_empty", "views");

        var srsMap = ReadSpatialRefSys(db, cancellationToken);
        var hasFeatureTables = entries.Any(e => e.IsFeatures);
        var geomColumns = hasFeatureTables
            ? ReadGeometryColumns(db, cancellationToken)
            : new Dictionary<string, GeometryColumnEntry>(StringComparer.OrdinalIgnoreCase);

        var dataset = new GeoDataset { Name = datasetName, Crs = GeoCrs.Wgs84, CrsDeclared = true, SkippedLayers = skippedLayers };
        var crsCache = new Dictionary<int, (GeoCrs Crs, bool Declared)>();
        var multiLayer = entries.Count > 1;
        long totalCoordinates = 0;

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var schema = db.FindTable(entry.TableName)
                ?? throw Damaged($"missing table {entry.TableName}");
            var addLayer = multiLayer && schema.IndexOf("layer") < 0;

            if (entry.IsFeatures)
            {
                if (!geomColumns.TryGetValue(entry.TableName, out var geomInfo))
                    throw Damaged($"gpkg_geometry_columns entry for {entry.TableName}");
                var geomColIndex = schema.IndexOf(geomInfo.ColumnName);
                if (geomColIndex < 0)
                    throw Damaged($"geometry column {geomInfo.ColumnName}");

                var tableSrsId = geomInfo.SrsId ?? entry.SrsId ?? 0;
                var tableCrs = ResolveCrs(tableSrsId, srsMap, crsCache);

                foreach (var row in db.ReadRows(schema, cancellationToken))
                {
                    if (dataset.Features.Count >= maxFeatures)
                        throw new ConversionRefusedException("error.gpkg_too_large", $"{maxFeatures} features");

                    GeoGeometry? geometry = null;
                    var rawGeom = geomColIndex < row.Values.Length ? row.Values[geomColIndex] : null;
                    if (rawGeom is byte[] blob)
                    {
                        var parsed = ParseGeoPackageGeometry(blob, ref totalCoordinates, maxTotalCoordinates);
                        if (parsed.Status == GeometryStatus.NonFinite)
                        {
                            dataset.SkippedInvalidGeometries++;
                        }
                        else if (parsed.Status == GeometryStatus.Extended)
                        {
                            dataset.SkippedExtendedGeometries++;
                        }
                        else if (parsed.Geometry is { } geom)
                        {
                            var (crs, declared) = parsed.SrsId == tableSrsId || parsed.SrsId <= 0
                                ? tableCrs
                                : ResolveCrs(parsed.SrsId, srsMap, crsCache);
                            if (crs.IsApproximate)
                                dataset.DatumAssumed = true;
                            var converted = crs.IsIdentity ? geom : geom.Map(crs.ToLonLat);
                            if (!GeoConverter.InRange(converted))
                            {
                                throw declared && !crs.IsGeographic
                                    ? new ConversionRefusedException("error.geo_bad_coordinates", crs.Name)
                                    : new ConversionRefusedException("error.geo_unknown_crs", declared ? crs.Name : null);
                            }
                            geometry = converted;
                        }
                    }
                    else if (rawGeom is not null)
                    {
                        throw Damaged($"non-binary geometry in {entry.TableName}");
                    }

                    var properties = BuildProperties(schema, row, geomColIndex, addLayer ? entry.TableName : null);
                    dataset.Features.Add(new GeoFeature(geometry, properties));
                }
            }
            else
            {
                foreach (var row in db.ReadRows(schema, cancellationToken))
                {
                    if (dataset.Features.Count >= maxFeatures)
                        throw new ConversionRefusedException("error.gpkg_too_large", $"{maxFeatures} features");
                    var properties = BuildProperties(schema, row, geometryColumnIndex: -1, addLayer ? entry.TableName : null);
                    dataset.Features.Add(new GeoFeature(null, properties));
                }
            }
        }

        return dataset;
    }

    private static List<KeyValuePair<string, object?>> BuildProperties(
        SqliteTableSchema schema, SqliteRow row, int geometryColumnIndex, string? layerName)
    {
        var properties = new List<KeyValuePair<string, object?>>(schema.Columns.Count + (layerName is null ? 0 : 1));
        if (layerName is not null)
            properties.Add(new("layer", layerName));

        for (var i = 0; i < schema.Columns.Count; i++)
        {
            if (i == geometryColumnIndex)
                continue;
            var value = i < row.Values.Length ? row.Values[i] : null;
            // Non-geometry BLOB columns are omitted rather than dumped as raw binary into vector/CSV outputs.
            if (value is byte[])
                continue;
            if (value is double real && !double.IsFinite(real))
                value = null;
            properties.Add(new(schema.Columns[i].Name, value));
        }
        return properties;
    }

    private static (List<ContentEntry> Entries, int TileTableCount) ReadContents(
        SqliteFile db, SqliteTableSchema contentsTable, CancellationToken cancellationToken)
    {
        var tableNameIdx = contentsTable.IndexOf("table_name");
        var dataTypeIdx = contentsTable.IndexOf("data_type");
        var srsIdIdx = contentsTable.IndexOf("srs_id");
        if (tableNameIdx < 0 || dataTypeIdx < 0)
            throw Damaged("gpkg_contents columns");

        var entries = new List<ContentEntry>();
        var tileCount = 0;
        foreach (var row in db.ReadRows(contentsTable, cancellationToken, capText: false))
        {
            var tableName = AsString(row.Values, tableNameIdx);
            var dataType = AsString(row.Values, dataTypeIdx)?.Trim();
            if (string.IsNullOrWhiteSpace(tableName) || string.IsNullOrWhiteSpace(dataType))
                continue;

            if (dataType.Equals("features", StringComparison.OrdinalIgnoreCase))
            {
                if (entries.Count >= DefaultMaxTables)
                    throw new ConversionRefusedException("error.gpkg_too_large", $"{DefaultMaxTables} tables");
                entries.Add(new ContentEntry(tableName, IsFeatures: true, AsInt(row.Values, srsIdIdx)));
            }
            else if (dataType.Equals("attributes", StringComparison.OrdinalIgnoreCase))
            {
                if (entries.Count >= DefaultMaxTables)
                    throw new ConversionRefusedException("error.gpkg_too_large", $"{DefaultMaxTables} tables");
                entries.Add(new ContentEntry(tableName, IsFeatures: false, AsInt(row.Values, srsIdIdx)));
            }
            else if (dataType.Equals("tiles", StringComparison.OrdinalIgnoreCase)
                || dataType.Equals("2d-gridded-coverage", StringComparison.OrdinalIgnoreCase))
            {
                tileCount++;
            }
        }
        return (entries, tileCount);
    }

    private static Dictionary<string, GeometryColumnEntry> ReadGeometryColumns(SqliteFile db, CancellationToken cancellationToken)
    {
        var table = db.FindTable("gpkg_geometry_columns")
            ?? throw Damaged("gpkg_geometry_columns");
        var tableNameIdx = table.IndexOf("table_name");
        var colNameIdx = table.IndexOf("column_name");
        var srsIdIdx = table.IndexOf("srs_id");
        if (tableNameIdx < 0 || colNameIdx < 0)
            throw Damaged("gpkg_geometry_columns columns");

        var map = new Dictionary<string, GeometryColumnEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in db.ReadRows(table, cancellationToken, capText: false))
        {
            var tableName = AsString(row.Values, tableNameIdx);
            var colName = AsString(row.Values, colNameIdx);
            if (!string.IsNullOrWhiteSpace(tableName) && !string.IsNullOrWhiteSpace(colName))
                map.TryAdd(tableName, new GeometryColumnEntry(tableName, colName, AsInt(row.Values, srsIdIdx)));
        }
        return map;
    }

    private static Dictionary<int, SrsEntry> ReadSpatialRefSys(SqliteFile db, CancellationToken cancellationToken)
    {
        var map = new Dictionary<int, SrsEntry>();
        if (db.FindTable("gpkg_spatial_ref_sys") is not { } table)
            return map;

        var srsIdIdx = table.IndexOf("srs_id");
        var nameIdx = table.IndexOf("srs_name");
        var orgIdx = table.IndexOf("organization");
        var orgIdIdx = table.IndexOf("organization_coordsys_id");
        var defIdx = table.IndexOf("definition");
        if (srsIdIdx < 0)
            return map;

        foreach (var row in db.ReadRows(table, cancellationToken, capText: false))
        {
            if (AsInt(row.Values, srsIdIdx) is not { } srsId)
                continue;
            map[srsId] = new SrsEntry(
                srsId,
                AsString(row.Values, nameIdx),
                AsString(row.Values, orgIdx),
                AsInt(row.Values, orgIdIdx),
                AsString(row.Values, defIdx));
        }
        return map;
    }

    private static (GeoCrs Crs, bool Declared) ResolveCrs(
        int srsId,
        Dictionary<int, SrsEntry> srsMap,
        Dictionary<int, (GeoCrs Crs, bool Declared)> cache)
    {
        if (cache.TryGetValue(srsId, out var cached))
            return cached;

        (GeoCrs Crs, bool Declared) resolved;
        if (srsMap.TryGetValue(srsId, out var srs))
        {
            if (srsId == 4326
                || (string.Equals(srs.Organization, "EPSG", StringComparison.OrdinalIgnoreCase) && srs.OrgCoordsysId == 4326)
                || (string.Equals(srs.Organization, "OGC", StringComparison.OrdinalIgnoreCase) && srs.OrgCoordsysId == 84))
            {
                resolved = (GeoCrs.Wgs84, true);
            }
            else if (srsId is 0 or -1 && IsUndefinedDefinition(srs.Definition))
            {
                resolved = (GeoCrs.Wgs84, false);
            }
            else if (string.Equals(srs.Organization, "EPSG", StringComparison.OrdinalIgnoreCase)
                && srs.OrgCoordsysId is > 0 and var epsg
                && GeoCrs.FromEpsg(epsg) is { } fromEpsg)
            {
                resolved = (fromEpsg, true);
            }
            else if (!IsUndefinedDefinition(srs.Definition))
            {
                resolved = (GeoCrs.FromWkt(srs.Definition!), true);
            }
            else if (srsId > 0 && GeoCrs.FromEpsg(srsId) is { } fromId)
            {
                resolved = (fromId, true);
            }
            else
            {
                throw GeoCrs.Unsupported(srs.Label);
            }
        }
        else if (srsId == 4326)
        {
            resolved = (GeoCrs.Wgs84, true);
        }
        else if (srsId is 0 or -1)
        {
            resolved = (GeoCrs.Wgs84, false);
        }
        else if (srsId > 0 && GeoCrs.FromEpsg(srsId) is { } fromId)
        {
            resolved = (fromId, true);
        }
        else
        {
            throw GeoCrs.Unsupported($"SRID {srsId}");
        }

        cache[srsId] = resolved;
        return resolved;
    }

    private static bool IsUndefinedDefinition(string? definition)
    {
        if (string.IsNullOrWhiteSpace(definition))
            return true;
        var trimmed = definition.Trim();
        return trimmed.Equals("undefined", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("none", StringComparison.OrdinalIgnoreCase);
    }

    // ---- GeoPackage Binary + WKB decoder ----

    private static ParsedGeometry ParseGeoPackageGeometry(ReadOnlySpan<byte> blob, ref long totalCoordinates, long maxTotalCoordinates)
    {
        if (blob.Length < 8 || blob[0] != (byte)'G' || blob[1] != (byte)'P')
            throw Damaged("GeoPackage geometry header");
        var version = blob[2];
        if (version != 0)
            throw Damaged($"GeoPackage geometry version {version}");

        var flags = blob[3];
        if ((flags & 0xC0) != 0)
            throw Damaged("GeoPackage geometry reserved flags");

        var isExtended = (flags & 0x20) != 0;
        var isEmpty = (flags & 0x10) != 0;
        var envelopeIndicator = (flags >> 1) & 0x07;
        var headerLittleEndian = (flags & 0x01) == 1;

        var envelopeBytes = envelopeIndicator switch
        {
            0 => 0,
            1 => 32,
            2 => 48,
            3 => 48,
            4 => 64,
            _ => throw Damaged($"GeoPackage envelope indicator {envelopeIndicator}"),
        };

        var wkbStart = 8 + envelopeBytes;
        if (wkbStart > blob.Length)
            throw Damaged("GeoPackage geometry envelope truncated");

        var srsId = headerLittleEndian
            ? BinaryPrimitives.ReadInt32LittleEndian(blob[4..8])
            : BinaryPrimitives.ReadInt32BigEndian(blob[4..8]);

        if (isExtended)
            return new ParsedGeometry(GeometryStatus.Extended, null, srsId);
        if (isEmpty)
            return new ParsedGeometry(GeometryStatus.Valid, null, srsId);

        var pos = wkbStart;
        var hasNonFinite = false;
        var geometry = ReadWkb(blob, ref pos, depth: 0, ref totalCoordinates, maxTotalCoordinates, ref hasNonFinite);
        return hasNonFinite
            ? new ParsedGeometry(GeometryStatus.NonFinite, null, srsId)
            : new ParsedGeometry(GeometryStatus.Valid, geometry, srsId);
    }

    private static GeoGeometry? ReadWkb(
        ReadOnlySpan<byte> blob, ref int pos, int depth,
        ref long totalCoordinates, long maxTotalCoordinates, ref bool hasNonFinite,
        uint? expectedBaseType = null)
    {
        if (depth > MaxWkbDepth)
            throw Damaged($"WKB nesting > {MaxWkbDepth}");
        if (pos + 5 > blob.Length)
            throw Damaged("WKB header truncated");

        var byteOrder = blob[pos++];
        if (byteOrder is not (0 or 1))
            throw Damaged($"WKB byte order {byteOrder}");
        var littleEndian = byteOrder == 1;

        var rawType = ReadUInt32(blob, ref pos, littleEndian);
        var hasZ = (rawType & 0x8000_0000u) != 0;
        var hasM = (rawType & 0x4000_0000u) != 0;
        var hasSrid = (rawType & 0x2000_0000u) != 0;
        var masked = rawType & 0x1FFF_FFFFu;

        if (hasSrid)
        {
            if (pos + 4 > blob.Length)
                throw Damaged("EWKB SRID truncated");
            pos += 4;
        }

        var isoDim = masked / 1000;
        var baseType = masked % 1000;
        switch (isoDim)
        {
            case 0: break;
            case 1: hasZ = true; break;
            case 2: hasM = true; break;
            case 3: hasZ = true; hasM = true; break;
            default: throw Damaged($"WKB geometry type {rawType}");
        }

        if (expectedBaseType is { } expected && baseType != expected)
            throw Damaged($"WKB child type {baseType}");

        var stride = 16 + (hasZ ? 8 : 0) + (hasM ? 8 : 0);

        switch (baseType)
        {
            case 1: // Point
                {
                    ReserveCoords(blob.Length, pos, 1, stride, ref totalCoordinates, maxTotalCoordinates);
                    var point = ReadCoord(blob, ref pos, littleEndian, hasZ, hasM, ref hasNonFinite);
                    return hasNonFinite ? null : new GeoPoint(point);
                }
            case 2: // LineString
                {
                    var count = ReadCount(blob, ref pos, littleEndian);
                    ReserveCoords(blob.Length, pos, count, stride, ref totalCoordinates, maxTotalCoordinates);
                    if (count == 0)
                        return null;
                    var points = new List<Coord>(count);
                    for (var i = 0; i < count; i++)
                        points.Add(ReadCoord(blob, ref pos, littleEndian, hasZ, hasM, ref hasNonFinite));
                    return hasNonFinite || points.Count < 2 ? null : new GeoLineString(points);
                }
            case 3: // Polygon
                {
                    var ringCount = ReadCount(blob, ref pos, littleEndian);
                    if ((long)ringCount * 4 > blob.Length - pos)
                        throw Damaged("WKB polygon ring count");
                    var rings = new List<IReadOnlyList<Coord>>(ringCount);
                    for (var r = 0; r < ringCount; r++)
                    {
                        var pointCount = ReadCount(blob, ref pos, littleEndian);
                        ReserveCoords(blob.Length, pos, pointCount, stride, ref totalCoordinates, maxTotalCoordinates);
                        var ring = new List<Coord>(pointCount);
                        for (var i = 0; i < pointCount; i++)
                            ring.Add(ReadCoord(blob, ref pos, littleEndian, hasZ, hasM, ref hasNonFinite));
                        if (!hasNonFinite && GeoRings.Close(ring) is { } closed)
                            rings.Add(closed);
                    }
                    return hasNonFinite || rings.Count == 0 ? null : new GeoPolygon(rings);
                }
            case 4: // MultiPoint
                {
                    var geomCount = ReadCount(blob, ref pos, littleEndian);
                    if ((long)geomCount * 5 > blob.Length - pos)
                        throw Damaged("WKB multipoint count");
                    var points = new List<Coord>(geomCount);
                    for (var i = 0; i < geomCount; i++)
                    {
                        var child = ReadWkb(blob, ref pos, depth + 1, ref totalCoordinates, maxTotalCoordinates, ref hasNonFinite, expectedBaseType: 1);
                        if (child is GeoPoint pt)
                            points.Add(pt.Position);
                    }
                    return hasNonFinite || points.Count == 0 ? null : new GeoMultiPoint(points);
                }
            case 5: // MultiLineString
                {
                    var geomCount = ReadCount(blob, ref pos, littleEndian);
                    if ((long)geomCount * 5 > blob.Length - pos)
                        throw Damaged("WKB multilinestring count");
                    var lines = new List<IReadOnlyList<Coord>>(geomCount);
                    for (var i = 0; i < geomCount; i++)
                    {
                        var child = ReadWkb(blob, ref pos, depth + 1, ref totalCoordinates, maxTotalCoordinates, ref hasNonFinite, expectedBaseType: 2);
                        if (child is GeoLineString line)
                            lines.Add(line.Points);
                    }
                    return hasNonFinite || lines.Count == 0 ? null : new GeoMultiLineString(lines);
                }
            case 6: // MultiPolygon
                {
                    var geomCount = ReadCount(blob, ref pos, littleEndian);
                    if ((long)geomCount * 5 > blob.Length - pos)
                        throw Damaged("WKB multipolygon count");
                    var polygons = new List<GeoPolygon>(geomCount);
                    for (var i = 0; i < geomCount; i++)
                    {
                        var child = ReadWkb(blob, ref pos, depth + 1, ref totalCoordinates, maxTotalCoordinates, ref hasNonFinite, expectedBaseType: 3);
                        if (child is GeoPolygon polygon)
                            polygons.Add(polygon);
                    }
                    return hasNonFinite || polygons.Count == 0 ? null : new GeoMultiPolygon(polygons);
                }
            case 7: // GeometryCollection
                {
                    var geomCount = ReadCount(blob, ref pos, littleEndian);
                    if ((long)geomCount * 5 > blob.Length - pos)
                        throw Damaged("WKB geometrycollection count");
                    var parts = new List<GeoGeometry>(geomCount);
                    for (var i = 0; i < geomCount; i++)
                    {
                        var child = ReadWkb(blob, ref pos, depth + 1, ref totalCoordinates, maxTotalCoordinates, ref hasNonFinite);
                        if (child is not null)
                            parts.Add(child);
                    }
                    return hasNonFinite || parts.Count == 0 ? null : new GeoCollection(parts);
                }
            default:
                throw Damaged($"WKB geometry type {rawType}");
        }
    }

    private static void ReserveCoords(int blobLength, int pos, int count, int stride,
        ref long totalCoordinates, long maxTotalCoordinates)
    {
        if (count < 0 || (long)count * stride > blobLength - pos)
            throw Damaged("WKB coordinates truncated");
        totalCoordinates += count;
        if (totalCoordinates > maxTotalCoordinates)
            throw new ConversionRefusedException("error.gpkg_too_large", $"{maxTotalCoordinates} coordinates");
    }

    private static Coord ReadCoord(ReadOnlySpan<byte> blob, ref int pos, bool littleEndian, bool hasZ, bool hasM, ref bool hasNonFinite)
    {
        var x = ReadDouble(blob, ref pos, littleEndian);
        var y = ReadDouble(blob, ref pos, littleEndian);
        var z = hasZ ? ReadDouble(blob, ref pos, littleEndian) : double.NaN;
        if (hasM)
            _ = ReadDouble(blob, ref pos, littleEndian);
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            hasNonFinite = true;
            return default;
        }
        return new Coord(x, y, double.IsFinite(z) ? z : double.NaN);
    }

    private static int ReadCount(ReadOnlySpan<byte> blob, ref int pos, bool littleEndian)
    {
        var raw = ReadUInt32(blob, ref pos, littleEndian);
        if (raw > int.MaxValue)
            throw Damaged("WKB count overflow");
        return (int)raw;
    }

    private static uint ReadUInt32(ReadOnlySpan<byte> blob, ref int pos, bool littleEndian)
    {
        if (pos + 4 > blob.Length)
            throw Damaged("WKB uint32 truncated");
        var value = littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(blob.Slice(pos, 4))
            : BinaryPrimitives.ReadUInt32BigEndian(blob.Slice(pos, 4));
        pos += 4;
        return value;
    }

    private static double ReadDouble(ReadOnlySpan<byte> blob, ref int pos, bool littleEndian)
    {
        var value = littleEndian
            ? BinaryPrimitives.ReadDoubleLittleEndian(blob.Slice(pos, 8))
            : BinaryPrimitives.ReadDoubleBigEndian(blob.Slice(pos, 8));
        pos += 8;
        return value;
    }

    private static string? AsString(object?[] values, int index) =>
        index >= 0 && index < values.Length ? values[index] as string : null;

    private static int? AsInt(object?[] values, int index) =>
        index >= 0 && index < values.Length && values[index] is long value and >= int.MinValue and <= int.MaxValue
            ? (int)value
            : null;

    private static ConversionRefusedException Damaged(string detail) => new("error.gpkg_damaged", detail);
}
