// Geospatial vector data in managed code: GeoJSON, KML, KMZ, GPX, RTZ, Shapefile and CSV (a WKT column, or longitude
// and latitude columns) into each other through one in-memory model (GeoModel); Garmin FIT activities, OpenStreetMap
// XML and GeoPackage vector tables are read into it too.
// FIT goes to CSV straight from its records (FitFormat.WriteCsv). Whatever the source's coordinate system
// (a .prj, a GeoJSON crs or a GeoPackage srs_id), every result is longitude / latitude in WGS 84. See docs/ENGINES.md,
// "Geospatial data", for what each format keeps and what it loses.

using Filee.Core.Conversion;
using Filee.Engines.Geo.GeoPackage;
using Filee.Engines.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.Engines.Geo;

/// <summary>Converts GeoJSON, KML, KMZ, GPX, RTZ, Shapefile and CSV points / WKT, and reads Garmin FIT activities, OpenStreetMap XML and GeoPackage vector tables.</summary>
public sealed class GeoConverter(ILogger? logger = null) : IConverter
{
    /// <summary>The geospatial formats, each readable and writable.</summary>
    public static readonly string[] Formats = ["geojson", "kml", "kmz", "gpx", "rtz", "shp"];
    /// <summary>The geospatial formats that are only read.</summary>
    public static readonly string[] ReadOnlyFormats = ["fit", "osm", "gpkg"];

    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    public string Id => "geo";
    public string DisplayName => "Geospatial vector data (built-in)";

    /// <summary>Whole files are read into memory, so only a few run at once.</summary>
    public int MaxParallelism => Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        .. from source in Formats from target in Formats where source != target select new ConversionEdge(source, target),
        // The same format again rewrites the file in WGS 84: a projected Shapefile or a GeoJSON with an old "crs" member
        // becomes longitude / latitude, and a Shapefile with mixed geometries is split by kind.
        new("shp", "shp"),
        new("geojson", "geojson"),
        .. Formats.Select(format => new ConversionEdge(format, "csv")),
        .. Formats.Select(format => new ConversionEdge("csv", format)),
        .. ReadOnlyFormats.SelectMany(source => Formats.Select(target => new ConversionEdge(source, target))),
        .. ReadOnlyFormats.Select(source => new ConversionEdge(source, "csv")),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available("GeoJSON, KML, KMZ, GPX, RTZ, Shapefile ↔ each other and CSV; Garmin FIT activities, OpenStreetMap XML, GeoPackage → geospatial formats and CSV",
        EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            var notices = new Notices(step.Notice);
            var activity = step.From == "fit" ? FitFormat.Read(step.InputPath, cancellationToken) : null;
            var dataset = activity is null ? Read(step, cancellationToken)
                : step.To == "csv" ? null : FitFormat.ToDataset(activity, step.InputPath);
            progress?.Report(0.4);
            if (dataset is not null)
            {
                ToWgs84(dataset, notices);
                if (dataset.Features.Count == 0)
                    throw new ConversionRefusedException("error.geo_empty");
                _logger.LogDebug("{File}: {Features} features read as {Format}, {Crs}", step.InputPath, dataset.Features.Count, step.From, dataset.Crs.Name);
                if (dataset.RowsWithoutLocation)
                    notices.Add("notice.geo_rows_without_location");
                if (dataset.PartsMissing)
                    notices.Add("notice.osm_incomplete");
                if (dataset.SkippedExtendedGeometries > 0 || dataset.SkippedInvalidGeometries > 0 || dataset.SkippedLayers > 0)
                {
                    _logger.LogDebug("{File}: skipped {Layers} layers, {Extended} extended and {Invalid} non-finite geometries",
                        step.InputPath, dataset.SkippedLayers, dataset.SkippedExtendedGeometries, dataset.SkippedInvalidGeometries);
                    notices.Add("notice.gpkg_geometries_skipped");
                }
                // A GPX track has no start time, but its points keep theirs: the start is lost only when none has one.
                if (activity is not null && step.To == "gpx" && dataset.Features[0].Geometry is GeoLineString { Times: null }
                    && dataset.Features[0].FindText("time") is not null)
                    notices.Add("notice.geo_gpx_lossy");
            }
            progress?.Report(0.6);

            var outputs = new List<string>();
            try
            {
                if (dataset is not null)
                    Write(dataset, step, outputs, notices, cancellationToken);
                else if (activity is not null && step.Output.Allocate("csv") is { } csv)
                {
                    outputs.Add(csv);
                    FitFormat.WriteCsv(activity, csv);
                }
            }
            catch
            {
                foreach (var output in outputs)
                    TryDelete(output);
                throw;
            }
            notices.Report();
            progress?.Report(1);
            return outputs;
        }, cancellationToken);

    private static GeoDataset Read(ConversionStep step, CancellationToken cancellationToken) => step.From switch
    {
        "geojson" => GeoJsonFormat.Read(step.InputPath, cancellationToken),
        "kml" => KmlFormat.Read(step.InputPath, zipped: false, cancellationToken),
        "kmz" => KmlFormat.Read(step.InputPath, zipped: true, cancellationToken),
        "gpx" => GpxFormat.Read(step.InputPath, cancellationToken),
        "rtz" => RtzFormat.Read(step.InputPath, cancellationToken),
        "shp" => ShapefileFormat.Read(step.InputPath, cancellationToken),
        "csv" => GeoCsvFormat.Read(step.InputPath, cancellationToken),
        "osm" => OsmFormat.Read(step.InputPath, cancellationToken),
        "gpkg" => GeoPackageFormat.Read(step.InputPath, cancellationToken),
        _ => throw new NotSupportedException($"{step.From} is not a geospatial format."),
    };

    /// <summary>
    /// Puts every position into longitude / latitude, and refuses data whose positions can't be: coordinates outside the
    /// Earth with no coordinate system to explain them are most likely a projected system the file doesn't name.
    /// </summary>
    internal static void ToWgs84(GeoDataset dataset, Notices notices)
    {
        var crs = dataset.Crs;
        if (crs.IsApproximate || dataset.DatumAssumed)
            notices.Add("notice.geo_datum_assumed");
        var features = dataset.Features;
        for (var i = 0; i < features.Count; i++)
        {
            if (features[i].Geometry is not { } geometry)
                continue;
            var converted = crs.IsIdentity ? geometry : geometry.Map(crs.ToLonLat);
            if (!InRange(converted))
            {
                throw dataset.CrsDeclared && !crs.IsGeographic
                    ? new ConversionRefusedException("error.geo_bad_coordinates", crs.Name)
                    : new ConversionRefusedException("error.geo_unknown_crs", dataset.CrsDeclared ? crs.Name : null);
            }
            if (!ReferenceEquals(converted, geometry))
                features[i] = new GeoFeature(converted, features[i].Properties, features[i].Role);
        }
        dataset.Crs = GeoCrs.Wgs84;
    }

    internal static bool InRange(GeoGeometry geometry)
    {
        foreach (var c in geometry.Coordinates())
        {
            if (!c.IsFinite || c.Y is < -90.000001 or > 90.000001 || c.X is < -360 or > 360)
                return false;
        }
        return true;
    }

    private static void Write(GeoDataset dataset, ConversionStep step, List<string> outputs, Notices notices, CancellationToken cancellationToken)
    {
        switch (step.To)
        {
            case "geojson" or "kml" or "kmz" or "gpx" or "csv":
                {
                    if (step.Output.Allocate(step.To) is not { } path)
                        return;
                    outputs.Add(path);
                    switch (step.To)
                    {
                        case "geojson":
                            GeoJsonFormat.Write(dataset, path, cancellationToken);
                            break;
                        case "kml" or "kmz":
                            KmlFormat.Write(dataset, path, zipped: step.To == "kmz", cancellationToken);
                            break;
                        case "gpx":
                            if (GpxFormat.Write(dataset, path, cancellationToken))
                                notices.Add("notice.geo_gpx_lossy");
                            break;
                        default:
                            GeoCsvFormat.Write(dataset, path, cancellationToken);
                            break;
                    }
                    break;
                }
            case "rtz":
                {
                    if (step.Output.Allocate("rtz") is not { } path)
                        return;
                    // RtzFormat writes to a temp file beside the output and moves it into place only on success, so an
                    // existing output is never deleted if writing fails or is refused.
                    if (RtzFormat.Write(dataset, path, cancellationToken))
                        notices.Add("notice.geo_rtz_one_route");
                    outputs.Add(path);
                    break;
                }
            case "shp":
                WriteShapefiles(dataset, step, outputs, notices, cancellationToken);
                break;
            default:
                throw new NotSupportedException($"{step.To} is not a geospatial format.");
        }
    }

    /// <summary>One shapefile per kind of geometry; each is the .shp with its .shx, .dbf, .prj and .cpg.</summary>
    private static void WriteShapefiles(GeoDataset dataset, ConversionStep step, List<string> outputs, Notices notices, CancellationToken cancellationToken)
    {
        var groups = ShapefileFormat.Plan(dataset);
        if (groups.Count > 1)
            notices.Add("notice.geo_shapefile_split");
        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var suffix = groups.Count == 1 ? null : group.Kind switch
            {
                ShapeKind.Point => "_points",
                ShapeKind.Line => "_lines",
                _ => "_polygons",
            };
            if (AllocateShapefile(step.Output, suffix) is not { } shp)
                continue;
            string[] files = [shp, .. Siblings(shp)];
            outputs.AddRange(files);
            var positions = group.Records.SelectMany(record => record.Geometry?.Coordinates() ?? []);
            var dropHeights = dataset.SparseHeights && positions.Any(point => point.HasZ)
                && positions.Any(point => !point.HasZ);
            var losses = ShapefileFormat.Write(group, shp, cancellationToken, dropHeights);
            if (dropHeights)
                notices.Add("notice.geo_heights_dropped");
            if (losses.TextCut)
                notices.Add("notice.geo_text_cut");
            if (losses.ColumnsDropped)
                notices.Add("notice.geo_columns_dropped");
            if (losses.NamesChanged)
                notices.Add("notice.geo_field_names");
        }
    }

    private static readonly string[] SiblingExtensions = ["shx", "dbf", "prj", "cpg"];

    private static string[] Siblings(string shp) => [.. SiblingExtensions.Select(e => Path.ChangeExtension(shp, e))];

    /// <summary>
    /// The path for a .shp whose sibling files (same name, other extensions) are all free. The allocator only knows the
    /// .shp, so when an old .dbf or .prj of the same name is lying around the next name is tried, rather than
    /// writing over files that don't belong to this shapefile. When the .shp itself is being overwritten (the user's
    /// choice), its siblings are overwritten with it.
    /// </summary>
    private static string? AllocateShapefile(IOutputAllocator output, string? suffix)
    {
        for (var attempt = 1; attempt <= 100; attempt++)
        {
            var path = output.Allocate("shp", attempt == 1 ? suffix : $"{suffix}_{attempt}");
            if (path is null)
                return null;
            if (File.Exists(path) || Siblings(path).All(sibling => !File.Exists(sibling)))
                return path;
        }
        throw new IOException("No free name for the shapefile.");
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// The notes a conversion collects. A file carries one note, so the most important one is reported:
    /// the assumed datum can move data by hundreds of metres and features left out of an OpenStreetMap extract are
    /// missing from the map, the rest only say what a format could not hold.
    /// </summary>
    internal sealed class Notices(Action<string>? sink)
    {
        private static readonly string[] Priority =
        [
            "notice.geo_datum_assumed", "notice.osm_incomplete", "notice.gpkg_geometries_skipped", "notice.geo_gpx_lossy", "notice.geo_rtz_one_route", "notice.geo_heights_dropped", "notice.geo_text_cut", "notice.geo_columns_dropped",
            "notice.geo_rows_without_location", "notice.geo_field_names", "notice.geo_shapefile_split",
        ];

        private readonly HashSet<string> _keys = [];

        public void Add(string key) => _keys.Add(key);

        public IReadOnlyCollection<string> Keys => _keys;

        public void Report()
        {
            if (sink is null)
                return;
            var key = Priority.FirstOrDefault(_keys.Contains);
            if (key is not null)
                sink(key);
        }
    }
}
