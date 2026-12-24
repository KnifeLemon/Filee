// GeoPackage (.gpkg, #1007) and built-in read-only SQLite 3 reader tests.
// Every test database is built in memory here by a minimal test-only SQLite writer so no binary sample files need to
// be committed; tests cover vector geometries, attributes, INTEGER PRIMARY KEY rowid aliases, multi-layer tables,
// overflow payloads, interior B-tree pages, CRS reprojection, attribute-only and tiles-only files, and hostile inputs.

using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Geo;
using Filee.Engines.Geo.GeoPackage;

namespace Filee.Engines.Tests;

public class GeoPackageTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Wgs84Wkt =
        """GEOGCS["WGS 84",DATUM["WGS_1984",SPHEROID["WGS 84",6378137,298.257223563]],PRIMEM["Greenwich",0],UNIT["degree",0.0174532925199433]]""";

    private const string LambertWkt =
        """PROJCS["Test LCC",GEOGCS["WGS 84",DATUM["WGS_1984",SPHEROID["WGS 84",6378137,298.257223563]],PRIMEM["Greenwich",0],UNIT["degree",0.0174532925199433]],PROJECTION["Lambert_Conformal_Conic_2SP"],PARAMETER["standard_parallel_1",33],PARAMETER["standard_parallel_2",45],PARAMETER["latitude_of_origin",39],PARAMETER["central_meridian",-96],PARAMETER["false_easting",0],PARAMETER["false_northing",0],UNIT["metre",1]]""";

    private const string TokyoDatumWkt =
        """GEOGCS["Tokyo",DATUM["Tokyo",SPHEROID["Bessel 1841",6377397.155,299.1528128]],PRIMEM["Greenwich",0],UNIT["degree",0.0174532925199433]]""";

    private const string StereographicWkt =
        """PROJCS["Polar Stereo",GEOGCS["WGS 84",DATUM["WGS_1984",SPHEROID["WGS 84",6378137,298.257223563]],PRIMEM["Greenwich",0],UNIT["degree",0.0174532925199433]],PROJECTION["Polar_Stereographic"],PARAMETER["latitude_of_origin",90],PARAMETER["central_meridian",0],PARAMETER["scale_factor",1],PARAMETER["false_easting",0],PARAMETER["false_northing",0],UNIT["metre",1]]""";

    private string WriteGpkg(string name, byte[] bytes)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private async Task<JsonDocument> ToGeoJsonAsync(string gpkgPath)
    {
        var output = (await fx.ConvertOkAsync(gpkgPath, "geojson")).Single();
        return GeoFixtures.ReadJson(output);
    }

    // ---- Core vector geometries & outputs ----

    [Fact]
    public async Task Points_lines_polygons_with_holes_and_multi_geometries_convert_to_geojson_csv_kml_and_shapefile()
    {
        var db = new TestSqliteBuilder();
        AddGpkgSystemTables(db,
            contents: [("places", "features", "Places", 4326)],
            geomCols: [("places", "geom", "GEOMETRY", 4326, 0, 0)]);

        var point = TestGpkgWkb.Wrap(TestGpkgWkb.Point(126.978, 37.5665), srsId: 4326, envelopeType: 1);
        var line = TestGpkgWkb.Wrap(TestGpkgWkb.LineString([(126.9, 37.5), (127.0, 37.6)]), srsId: 4326);
        var polygonWithHole = TestGpkgWkb.Wrap(TestGpkgWkb.Polygon([
            [(0, 0), (10, 0), (10, 10), (0, 10), (0, 0)],
            [(2, 2), (2, 4), (4, 4), (4, 2), (2, 2)],
        ]), srsId: 4326);
        var multiPoint = TestGpkgWkb.Wrap(TestGpkgWkb.MultiPoint([(1, 2), (3, 4)]), srsId: 4326);
        var multiLine = TestGpkgWkb.Wrap(TestGpkgWkb.MultiLineString([[(0, 0), (1, 1)], [(2, 2), (3, 3)]]), srsId: 4326);
        var multiPolygon = TestGpkgWkb.Wrap(TestGpkgWkb.MultiPolygon([
            [[(0, 0), (1, 0), (1, 1), (0, 1), (0, 0)]],
            [[(5, 5), (6, 5), (6, 6), (5, 6), (5, 5)]],
        ]), srsId: 4326);
        var collection = TestGpkgWkb.Wrap(TestGpkgWkb.GeometryCollection([
            TestGpkgWkb.Point(10, 20),
            TestGpkgWkb.LineString([(10, 20), (11, 21)]),
        ]), srsId: 4326);

        db.AddTable("places",
            "CREATE TABLE \"places\" (fid INTEGER PRIMARY KEY AUTOINCREMENT, geom BLOB, name TEXT, count INTEGER, score REAL, raw_blob BLOB)",
            [
                // Stored NULL in INTEGER PRIMARY KEY column must resolve to rowid.
                (101, [null, point, "서울 City Hall", 42L, 1.5, new byte[] { 0xDE, 0xAD }]),
                (102, [null, line, "Café Line", 0L, -3.25, null]),
                (103, [null, polygonWithHole, "Park with Pond", 1L, null, null]),
                (104, [null, multiPoint, "Stops", -900_000L, 0.0, null]),
                (105, [null, multiLine, "Trails", 1_000_000_000_000L, 2.5, null]),
                (106, [null, multiPolygon, "Islands", null, 3.75, null]),
                (107, [null, collection, "Mixed", 7L, 4.0, null]),
            ]);

        var gpkg = WriteGpkg("shapes.gpkg", db.Build());

        // GeoJSON
        using var doc = await ToGeoJsonAsync(gpkg);
        var features = doc.RootElement.GetProperty("features");
        Assert.Equal(7, features.GetArrayLength());

        var f0 = features[0];
        Assert.Equal("Point", f0.GetProperty("geometry").GetProperty("type").GetString());
        Assert.Equal([126.978, 37.5665], GeoFixtures.Position(f0.GetProperty("geometry")));
        var p0 = f0.GetProperty("properties");
        Assert.Equal(101, p0.GetProperty("fid").GetInt64());
        Assert.Equal("서울 City Hall", p0.GetProperty("name").GetString());
        Assert.Equal(42, p0.GetProperty("count").GetInt64());
        Assert.Equal(1.5, p0.GetProperty("score").GetDouble());
        Assert.False(p0.TryGetProperty("raw_blob", out _)); // non-geometry BLOB skipped

        Assert.Equal("LineString", features[1].GetProperty("geometry").GetProperty("type").GetString());
        Assert.Equal("Café Line", features[1].GetProperty("properties").GetProperty("name").GetString());
        Assert.Equal(0, features[1].GetProperty("properties").GetProperty("count").GetInt64());

        var polyGeom = features[2].GetProperty("geometry");
        Assert.Equal("Polygon", polyGeom.GetProperty("type").GetString());
        Assert.Equal(2, polyGeom.GetProperty("coordinates").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, features[2].GetProperty("properties").GetProperty("score").ValueKind);

        Assert.Equal("MultiPoint", features[3].GetProperty("geometry").GetProperty("type").GetString());
        Assert.Equal(-900_000L, features[3].GetProperty("properties").GetProperty("count").GetInt64());
        Assert.Equal("MultiLineString", features[4].GetProperty("geometry").GetProperty("type").GetString());
        Assert.Equal(1_000_000_000_000L, features[4].GetProperty("properties").GetProperty("count").GetInt64());
        Assert.Equal("MultiPolygon", features[5].GetProperty("geometry").GetProperty("type").GetString());
        Assert.Equal("GeometryCollection", features[6].GetProperty("geometry").GetProperty("type").GetString());

        // CSV
        var csvPath = (await fx.ConvertOkAsync(gpkg, "csv")).Single();
        var csvLines = File.ReadAllLines(csvPath, Encoding.UTF8);
        Assert.Equal(8, csvLines.Length);
        Assert.Contains("fid,name,count,score", csvLines[0]);
        Assert.Contains("서울 City Hall", csvLines[1]);

        // KML & Shapefile (mixed geometries split into points, lines, polygons)
        var kmlPath = (await fx.ConvertOkAsync(gpkg, "kml")).Single();
        Assert.Contains("서울 City Hall", File.ReadAllText(kmlPath));

        var shpJob = await fx.ConvertAsync([gpkg], new Preset { TargetFormat = "shp" });
        Assert.Equal(JobState.Completed, shpJob.State);
        Assert.Contains(shpJob.Outputs, o => o.EndsWith("_points.shp", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(shpJob.Outputs, o => o.EndsWith("_lines.shp", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(shpJob.Outputs, o => o.EndsWith("_polygons.shp", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("notice.geo_shapefile_split", shpJob.Files[0].NoticeKey);
    }

    // ---- Envelopes, endianness, ISO Z/M/ZM, EWKB, UTF-16 ----

    [Fact]
    public async Task Envelope_types_big_and_little_endian_iso_z_and_ewkb_are_decoded()
    {
        var db = new TestSqliteBuilder(textEncoding: 2); // UTF-16le
        AddGpkgSystemTables(db,
            contents: [("pts", "features", "Points", 4326)],
            geomCols: [("pts", "geom", "POINT", 4326, 1, 0)]);

        var env0Le = TestGpkgWkb.Wrap(TestGpkgWkb.Point(1.5, 2.5, littleEndian: true), 4326, envelopeType: 0, headerLittleEndian: true);
        var env1Be = TestGpkgWkb.Wrap(TestGpkgWkb.Point(3.5, 4.5, littleEndian: false), 4326, envelopeType: 1, headerLittleEndian: false);
        var env2IsoZ = TestGpkgWkb.Wrap(TestGpkgWkb.PointZ(5.5, 6.5, 123.5, iso: true, littleEndian: false), 4326, envelopeType: 2, headerLittleEndian: false);
        var env3IsoM = TestGpkgWkb.Wrap(TestGpkgWkb.PointM(7.5, 8.5, 99.0), 4326, envelopeType: 3, headerLittleEndian: true);
        var env4Zm = TestGpkgWkb.Wrap(TestGpkgWkb.PointZM(9.5, 10.5, 50.25, 12.0), 4326, envelopeType: 4, headerLittleEndian: true);
        var ewkbZ = TestGpkgWkb.Wrap(TestGpkgWkb.PointZ(11.5, 12.5, 77.0, iso: false, littleEndian: true), 4326, envelopeType: 0, headerLittleEndian: true);
        var emptyFlag = TestGpkgWkb.Wrap(TestGpkgWkb.Point(double.NaN, double.NaN), 4326, empty: true);

        db.AddTable("pts",
            "CREATE TABLE [pts] (`id` INTEGER, geom BLOB, label TEXT, PRIMARY KEY (`id`))",
            [
                (1, [null, env0Le, "env0-le"]),
                (2, [null, env1Be, "env1-be"]),
                (3, [null, env2IsoZ, "env2-isoZ-日本語"]),
                (4, [null, env3IsoM, "env3-isoM"]),
                (5, [null, env4Zm, "env4-zm"]),
                (6, [null, ewkbZ, "ewkb-z"]),
                (7, [null, emptyFlag, "empty"]),
            ]);

        var gpkg = WriteGpkg("variants.gpkg", db.Build());
        using var doc = await ToGeoJsonAsync(gpkg);
        var features = doc.RootElement.GetProperty("features");
        Assert.Equal(7, features.GetArrayLength());

        Assert.Equal(1, features[0].GetProperty("properties").GetProperty("id").GetInt64());
        Assert.Equal([1.5, 2.5], GeoFixtures.Position(features[0].GetProperty("geometry")));
        Assert.Equal([3.5, 4.5], GeoFixtures.Position(features[1].GetProperty("geometry")));
        Assert.Equal([5.5, 6.5, 123.5], GeoFixtures.Position(features[2].GetProperty("geometry")));
        Assert.Equal("env2-isoZ-日本語", features[2].GetProperty("properties").GetProperty("label").GetString());
        Assert.Equal([7.5, 8.5], GeoFixtures.Position(features[3].GetProperty("geometry")));
        Assert.Equal([9.5, 10.5, 50.25], GeoFixtures.Position(features[4].GetProperty("geometry")));
        Assert.Equal([11.5, 12.5, 77.0], GeoFixtures.Position(features[5].GetProperty("geometry")));
        Assert.Equal(JsonValueKind.Null, features[6].GetProperty("geometry").ValueKind);
    }

    // ---- Multi-layer, attributes-only, tiles-only ----

    [Fact]
    public async Task Multiple_feature_tables_are_combined_with_layer_attribute()
    {
        var db = new TestSqliteBuilder();
        AddGpkgSystemTables(db,
            contents:
            [
                ("cities", "features", "Cities", 4326),
                ("roads", "features", "Roads", 4326),
            ],
            geomCols:
            [
                ("cities", "geom", "POINT", 4326, 0, 0),
                ("roads", "shape", "LINESTRING", 4326, 0, 0),
            ]);

        db.AddTable("cities",
            "CREATE TABLE cities (fid INTEGER PRIMARY KEY, geom BLOB, name TEXT)",
            [(1, [null, TestGpkgWkb.Wrap(TestGpkgWkb.Point(2.35, 48.85), 4326), "Paris"])]);
        db.AddTable("roads",
            "CREATE TABLE roads (fid INTEGER PRIMARY KEY, shape BLOB, name TEXT)",
            [(1, [null, TestGpkgWkb.Wrap(TestGpkgWkb.LineString([(2.3, 48.8), (2.4, 48.9)]), 4326), "Rue A"])]);

        var gpkg = WriteGpkg("multi.gpkg", db.Build());
        using var doc = await ToGeoJsonAsync(gpkg);
        var features = doc.RootElement.GetProperty("features");
        Assert.Equal(2, features.GetArrayLength());

        Assert.Equal("cities", features[0].GetProperty("properties").GetProperty("layer").GetString());
        Assert.Equal("Paris", features[0].GetProperty("properties").GetProperty("name").GetString());
        Assert.Equal("roads", features[1].GetProperty("properties").GetProperty("layer").GetString());
        Assert.Equal("Rue A", features[1].GetProperty("properties").GetProperty("name").GetString());
    }

    [Fact]
    public async Task Attributes_only_table_converts_to_csv_and_geojson_with_null_geometry()
    {
        var db = new TestSqliteBuilder();
        AddGpkgSystemTables(db,
            contents: [("lookup", "attributes", "Lookup", null)],
            geomCols: []);

        db.AddTable("lookup",
            "CREATE TABLE lookup (id INTEGER PRIMARY KEY, code TEXT, factor REAL)",
            [
                (1, [null, "A1", 1.25]),
                (2, [null, "B2", 2.5]),
            ]);

        var gpkg = WriteGpkg("attrs.gpkg", db.Build());
        using var doc = await ToGeoJsonAsync(gpkg);
        var features = doc.RootElement.GetProperty("features");
        Assert.Equal(2, features.GetArrayLength());
        Assert.Equal(JsonValueKind.Null, features[0].GetProperty("geometry").ValueKind);
        Assert.Equal("A1", features[0].GetProperty("properties").GetProperty("code").GetString());
        Assert.Equal(1.25, features[0].GetProperty("properties").GetProperty("factor").GetDouble());

        var csvPath = (await fx.ConvertOkAsync(gpkg, "csv")).Single();
        var csv = File.ReadAllText(csvPath);
        Assert.Contains("id,code,factor", csv);
        Assert.Contains("1,A1,1.25", csv);
        Assert.Contains("2,B2,2.5", csv);
    }

    [Fact]
    public async Task Tiles_only_geopackage_is_refused_with_tiles_only_key()
    {
        var db = new TestSqliteBuilder();
        AddGpkgSystemTables(db,
            contents: [("basemap", "tiles", "Basemap", 3857)],
            geomCols: []);

        var gpkg = WriteGpkg("tiles.gpkg", db.Build());
        var (key, _) = await fx.ConvertFailsAsync(gpkg, "geojson");
        Assert.Equal("error.gpkg_tiles_only", key);
    }

    // ---- Overflow pages and interior B-tree pages ----

    [Fact]
    public async Task Overflow_pages_and_interior_btree_pages_are_read_in_rowid_order()
    {
        // Use 512-byte pages so rows spill into overflow pages and tables span an interior B-tree page.
        var db = new TestSqliteBuilder(pageSize: 512);
        AddGpkgSystemTables(db,
            contents: [("big", "features", "Big", 4326)],
            geomCols: [("big", "geom", "POINT", 4326, 0, 0)]);

        var longNote = string.Concat(Enumerable.Repeat("Hello-한글-0123456789-", 100)); // ~2000 bytes -> spans 4+ overflow pages
        var rows = new List<(long, object?[])>();
        for (var i = 1; i <= 25; i++)
        {
            var note = i == 12 ? longNote : $"row-{i}";
            rows.Add((i * 10L, [null, TestGpkgWkb.Wrap(TestGpkgWkb.Point(i * 0.5, i * 0.25), 4326), note]));
        }

        db.AddTable("big",
            "CREATE TABLE big (fid INTEGER PRIMARY KEY, geom BLOB, note TEXT)",
            rows,
            forceInterior: true);

        var gpkg = WriteGpkg("big.gpkg", db.Build());
        using var doc = await ToGeoJsonAsync(gpkg);
        var features = doc.RootElement.GetProperty("features");
        Assert.Equal(25, features.GetArrayLength());

        for (var i = 0; i < 25; i++)
            Assert.Equal((i + 1) * 10L, features[i].GetProperty("properties").GetProperty("fid").GetInt64());
        Assert.Equal(longNote, features[11].GetProperty("properties").GetProperty("note").GetString());
    }

    // ---- Non-4326 CRS handling ----

    [Fact]
    public async Task Projected_utm_and_wkt_crs_are_reprojected_to_wgs84()
    {
        var db = new TestSqliteBuilder();
        AddGpkgSystemTables(db,
            contents:
            [
                ("utm_pts", "features", "UTM", 32633),
                ("lcc_pts", "features", "LCC", 99001),
            ],
            geomCols:
            [
                ("utm_pts", "geom", "POINT", 32633, 0, 0),
                ("lcc_pts", "geom", "POINT", 99001, 0, 0),
            ],
            extraSrs:
            [
                (32633, "WGS 84 / UTM zone 33N", "EPSG", 32633, "undefined"),
                (99001, "Custom LCC", "NONE", 99001, LambertWkt),
            ]);

        // Vienna in UTM zone 33N: (602081.88, 5340229.07) -> ~(16.3738, 48.2082)
        db.AddTable("utm_pts",
            "CREATE TABLE utm_pts (fid INTEGER PRIMARY KEY, geom BLOB, name TEXT)",
            [(1, [null, TestGpkgWkb.Wrap(TestGpkgWkb.Point(602081.88, 5340229.07), 32633), "Vienna"])]);

        // Origin of Test LCC (-96, 39) is at (0, 0) metres.
        db.AddTable("lcc_pts",
            "CREATE TABLE lcc_pts (fid INTEGER PRIMARY KEY, geom BLOB, name TEXT)",
            [(1, [null, TestGpkgWkb.Wrap(TestGpkgWkb.Point(0, 0), 99001), "Kansas"])]);

        var gpkg = WriteGpkg("projected.gpkg", db.Build());
        using var doc = await ToGeoJsonAsync(gpkg);
        var features = doc.RootElement.GetProperty("features");
        Assert.Equal(2, features.GetArrayLength());

        var vienna = GeoFixtures.Position(features[0].GetProperty("geometry"));
        Assert.Equal(16.3738, vienna[0], 2);
        Assert.Equal(48.2082, vienna[1], 2);

        var kansas = GeoFixtures.Position(features[1].GetProperty("geometry"));
        Assert.Equal(-96.0, kansas[0], 5);
        Assert.Equal(39.0, kansas[1], 5);
    }

    [Fact]
    public async Task Non_wgs84_datum_emits_datum_assumed_notice()
    {
        var db = new TestSqliteBuilder();
        AddGpkgSystemTables(db,
            contents: [("old", "features", "Old", 4301)],
            geomCols: [("old", "geom", "POINT", 4301, 0, 0)],
            extraSrs: [(4301, "Tokyo", "EPSG", 4301, TokyoDatumWkt)]);

        db.AddTable("old",
            "CREATE TABLE old (fid INTEGER PRIMARY KEY, geom BLOB)",
            [(1, [null, TestGpkgWkb.Wrap(TestGpkgWkb.Point(139.7, 35.68), 4301)])]);

        var gpkg = WriteGpkg("tokyo.gpkg", db.Build());
        var job = await fx.ConvertAsync([gpkg], new Preset { TargetFormat = "geojson" });
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("notice.geo_datum_assumed", job.Files[0].NoticeKey);
    }

    [Fact]
    public async Task Unsupported_crs_is_refused_with_geo_unsupported_crs()
    {
        var db = new TestSqliteBuilder();
        AddGpkgSystemTables(db,
            contents: [("polar", "features", "Polar", 3413)],
            geomCols: [("polar", "geom", "POINT", 3413, 0, 0)],
            extraSrs: [(3413, "Polar Stereo", "EPSG", 3413, StereographicWkt)]);

        db.AddTable("polar",
            "CREATE TABLE polar (fid INTEGER PRIMARY KEY, geom BLOB)",
            [(1, [null, TestGpkgWkb.Wrap(TestGpkgWkb.Point(1000, 2000), 3413)])]);

        var gpkg = WriteGpkg("polar.gpkg", db.Build());
        var (key, _) = await fx.ConvertFailsAsync(gpkg, "geojson");
        Assert.Equal("error.geo_unsupported_crs", key);
    }

    // ---- Extended GP geometry flag and non-finite coordinates ----

    [Fact]
    public async Task Extended_geometry_flag_and_non_finite_coordinates_are_counted_and_noted()
    {
        var db = new TestSqliteBuilder();
        AddGpkgSystemTables(db,
            contents: [("mixed", "features", "Mixed", 4326)],
            geomCols: [("mixed", "geom", "GEOMETRY", 4326, 0, 0)]);

        var good = TestGpkgWkb.Wrap(TestGpkgWkb.Point(10, 20), 4326);
        var extended = TestGpkgWkb.Wrap([0x01, 0x08, 0x00, 0x00, 0x00], 4326, extended: true);
        var nanPoint = TestGpkgWkb.Wrap(TestGpkgWkb.Point(double.NaN, 20), 4326, empty: false);

        db.AddTable("mixed",
            "CREATE TABLE mixed (fid INTEGER PRIMARY KEY, geom BLOB, name TEXT)",
            [
                (1, [null, good, "ok"]),
                (2, [null, extended, "curve"]),
                (3, [null, nanPoint, "bad"]),
            ]);

        var gpkg = WriteGpkg("extended.gpkg", db.Build());
        var dataset = GeoPackageFormat.Read(gpkg, CancellationToken.None);
        Assert.Equal(3, dataset.Features.Count); // extended and nanPoint are kept without geometry
        Assert.Equal(1, dataset.SkippedExtendedGeometries);
        Assert.Equal(1, dataset.SkippedInvalidGeometries);
        Assert.NotNull(dataset.Features[0].Geometry);
        Assert.Null(dataset.Features[1].Geometry);
        Assert.Equal("curve", dataset.Features[1].FindText("name"));
        Assert.Null(dataset.Features[2].Geometry);
        Assert.Equal("bad", dataset.Features[2].FindText("name"));

        var job = await fx.ConvertAsync([gpkg], new Preset { TargetFormat = "geojson" });
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("notice.gpkg_geometries_skipped", job.Files[0].NoticeKey);
    }

    [Fact]
    public async Task A_view_among_the_layers_is_skipped_and_noted_and_the_tables_are_converted()
    {
        var db = new TestSqliteBuilder();
        AddGpkgSystemTables(db,
            contents: [("big_cities", "features", "Big cities", 4326), ("cities", "features", "Cities", 4326)],
            geomCols: [("big_cities", "geom", "POINT", 4326, 0, 0), ("cities", "geom", "POINT", 4326, 0, 0)]);
        db.AddTable("cities", "CREATE TABLE cities (fid INTEGER PRIMARY KEY, geom BLOB, name TEXT)",
            [(1, [null, TestGpkgWkb.Wrap(TestGpkgWkb.Point(2.35, 48.85), 4326), "Paris"])]);
        db.AddView("big_cities", "CREATE VIEW big_cities AS SELECT * FROM cities");

        var gpkg = WriteGpkg("view.gpkg", db.Build());
        var feature = Assert.Single(GeoPackageFormat.Read(gpkg, CancellationToken.None).Features);
        Assert.Equal("Paris", feature.FindText("name"));
        Assert.Null(feature.FindText("layer")); // one layer is left

        var job = await fx.ConvertAsync([gpkg], new Preset { TargetFormat = "geojson" });
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("notice.gpkg_geometries_skipped", job.Files[0].NoticeKey);
    }

    [Fact]
    public async Task Only_views_are_refused_as_without_features()
    {
        var db = new TestSqliteBuilder();
        AddGpkgSystemTables(db,
            contents: [("big_cities", "features", "Big cities", 4326)],
            geomCols: [("big_cities", "geom", "POINT", 4326, 0, 0)]);
        db.AddView("big_cities", "CREATE VIEW big_cities AS SELECT 1");

        var (key, _) = await fx.ConvertFailsAsync(WriteGpkg("views.gpkg", db.Build()), "geojson");
        Assert.Equal("error.geo_empty", key);
    }

    [Fact]
    public void Generated_columns_count_only_when_they_are_stored()
    {
        var (columns, _) = SqliteFile.ParseCreateTable(
            "CREATE TABLE t (id INTEGER PRIMARY KEY, a REAL, twice REAL GENERATED ALWAYS AS (a * 2) VIRTUAL, short AS (a), "
            + "kept REAL AS (a + 1) STORED, \"as\" TEXT DEFAULT ('x'), last TEXT)");
        Assert.Equal(["id", "a", "kept", "as", "last"], columns.Select(c => c.Name));
    }

    [Fact]
    public async Task Short_rows_written_before_alter_table_add_column_use_column_defaults_in_geojson_and_csv()
    {
        var db = new TestSqliteBuilder();
        AddGpkgSystemTables(db,
            contents: [("places", "features", "Places", 4326)],
            geomCols: [("places", "geom", "POINT", 4326, 0, 0)]);

        var p1 = TestGpkgWkb.Wrap(TestGpkgWkb.Point(10, 20), 4326);
        var p2 = TestGpkgWkb.Wrap(TestGpkgWkb.Point(11, 21), 4326);
        var p3 = TestGpkgWkb.Wrap(TestGpkgWkb.Point(12, 22), 4326);

        // Represents a table created with (fid, geom, name) and later extended via ALTER TABLE ... ADD COLUMN ... DEFAULT.
        const string sql =
            "CREATE TABLE places (fid INTEGER PRIMARY KEY, geom BLOB, name TEXT, "
            + "n INTEGER DEFAULT 7, s TEXT DEFAULT 'x', r REAL DEFAULT -1.5, u TEXT DEFAULT NULL, "
            + "e INTEGER DEFAULT (1+1), flag INTEGER DEFAULT TRUE, off INTEGER DEFAULT FALSE, "
            + "ts TEXT DEFAULT CURRENT_TIMESTAMP, raw BLOB DEFAULT X'01AB')";

        db.AddTable("places", sql,
            [
                // Short record written before ADD COLUMN: missing trailing columns get their parsed defaults.
                (1, [null, p1, "old"]),
                // Short record that explicitly stored NULL for n: stored NULL stays NULL, later missing columns get defaults.
                (2, [null, p2, "old-null-n", null]),
                // Full record written after ADD COLUMN: keeps all explicit values.
                (3, [null, p3, "new", 99L, "custom", 2.25, "present", 42L, 0L, 1L, "2026-01-01", new byte[] { 0xFF }]),
            ]);

        var gpkg = WriteGpkg("added_defaults.gpkg", db.Build());

        // Low-level SqliteFile check (also verifies X'01AB' blob default, which GeoPackageFormat omits as non-geometry BLOB).
        using (var reader = SqliteFile.Open(gpkg, CancellationToken.None))
        {
            var table = reader.FindTable("places")!;
            var rows = reader.ReadRows(table, CancellationToken.None).ToList();
            Assert.Equal(3, rows.Count);
            Assert.Equal(new byte[] { 0x01, 0xAB }, Assert.IsType<byte[]>(rows[0].Values[11]));
            Assert.Equal(new byte[] { 0xFF }, Assert.IsType<byte[]>(rows[2].Values[11]));
        }

        // GeoJSON
        using var doc = await ToGeoJsonAsync(gpkg);
        var features = doc.RootElement.GetProperty("features");
        Assert.Equal(3, features.GetArrayLength());

        var oldProps = features[0].GetProperty("properties");
        Assert.Equal(1, oldProps.GetProperty("fid").GetInt64());
        Assert.Equal("old", oldProps.GetProperty("name").GetString());
        Assert.Equal(7, oldProps.GetProperty("n").GetInt64());
        Assert.Equal("x", oldProps.GetProperty("s").GetString());
        Assert.Equal(-1.5, oldProps.GetProperty("r").GetDouble());
        Assert.Equal(JsonValueKind.Null, oldProps.GetProperty("u").ValueKind);
        Assert.Equal(JsonValueKind.Null, oldProps.GetProperty("e").ValueKind);
        Assert.Equal(1, oldProps.GetProperty("flag").GetInt64());
        Assert.Equal(0, oldProps.GetProperty("off").GetInt64());
        Assert.Equal(JsonValueKind.Null, oldProps.GetProperty("ts").ValueKind);
        Assert.False(oldProps.TryGetProperty("raw", out _));

        var explicitNullProps = features[1].GetProperty("properties");
        Assert.Equal(JsonValueKind.Null, explicitNullProps.GetProperty("n").ValueKind);
        Assert.Equal("x", explicitNullProps.GetProperty("s").GetString());
        Assert.Equal(-1.5, explicitNullProps.GetProperty("r").GetDouble());

        var newProps = features[2].GetProperty("properties");
        Assert.Equal(3, newProps.GetProperty("fid").GetInt64());
        Assert.Equal("new", newProps.GetProperty("name").GetString());
        Assert.Equal(99, newProps.GetProperty("n").GetInt64());
        Assert.Equal("custom", newProps.GetProperty("s").GetString());
        Assert.Equal(2.25, newProps.GetProperty("r").GetDouble());
        Assert.Equal("present", newProps.GetProperty("u").GetString());
        Assert.Equal(42, newProps.GetProperty("e").GetInt64());
        Assert.Equal(0, newProps.GetProperty("flag").GetInt64());
        Assert.Equal(1, newProps.GetProperty("off").GetInt64());
        Assert.Equal("2026-01-01", newProps.GetProperty("ts").GetString());
        Assert.False(newProps.TryGetProperty("raw", out _));

        // CSV
        var csvPath = (await fx.ConvertOkAsync(gpkg, "csv")).Single();
        var csvLines = File.ReadAllLines(csvPath, Encoding.UTF8);
        Assert.Equal(4, csvLines.Length);
        Assert.Equal("longitude,latitude,fid,name,n,s,r,u,e,flag,off,ts", csvLines[0]);
        Assert.Equal("10,20,1,old,7,x,-1.5,,,1,0,", csvLines[1]);
        Assert.Equal("11,21,2,old-null-n,,x,-1.5,,,1,0,", csvLines[2]);
        Assert.Equal("12,22,3,new,99,custom,2.25,present,42,0,1,2026-01-01", csvLines[3]);
    }

    [Fact]
    public void ParseCreateTable_reads_default_literals_and_treats_expressions_and_malformed_defaults_as_unknown()
    {
        var (columns, _) = SqliteFile.ParseCreateTable(
            "CREATE TABLE t ("
            + "id INTEGER PRIMARY KEY, "
            + "i_pos INTEGER DEFAULT 7, "
            + "i_plus INTEGER DEFAULT +7, "
            + "i_neg INTEGER DEFAULT -7, "
            + "i_zero INTEGER DEFAULT -0, "
            + "i_min INTEGER DEFAULT -9223372036854775808, "
            + "i_hex INTEGER DEFAULT -0x10, "
            + "i_big REAL DEFAULT 99999999999999999999, "
            + "r_neg REAL DEFAULT -1.5, "
            + "r_dot REAL DEFAULT -.5, "
            + "r_trail REAL DEFAULT 5., "
            + "r_exp REAL DEFAULT -2.5e-2, "
            + "r_spaced REAL DEFAULT - /*c*/ 1.5, "
            + "s_esc TEXT DEFAULT 'it''s ''ok''', "
            + "s_empty TEXT DEFAULT '', "
            + "b_true INTEGER DEFAULT TRUE, "
            + "b_false INTEGER DEFAULT false, "
            + "n_null TEXT DEFAULT NULL, "
            + "blob_v BLOB DEFAULT x'01aB', "
            + "blob_empty BLOB DEFAULT X'', "
            + "expr_p INTEGER DEFAULT (1+1), "
            + "expr_s TEXT DEFAULT ('x'), "
            + "now_t TEXT DEFAULT CURRENT_TIME, "
            + "now_d TEXT DEFAULT CURRENT_DATE, "
            + "now_ts TEXT DEFAULT CURRENT_TIMESTAMP, "
            + "c_not_null INTEGER CONSTRAINT d1 DEFAULT 42 NOT NULL CHECK (c_not_null > 0), "
            + "c_fk INTEGER DEFAULT 9 REFERENCES parent(id) ON DELETE SET DEFAULT, "
            + "c_fk_only INTEGER REFERENCES parent(id) ON UPDATE SET DEFAULT, "
            + "c_multi INTEGER DEFAULT 1 DEFAULT 2, "
            + "c_multi_unk INTEGER DEFAULT 1 DEFAULT (1+1), "
            + "\"default\" TEXT DEFAULT 'quoted-col', "
            + "bad_empty INT DEFAULT, "
            + "bad_sign INT DEFAULT -, "
            + "bad_dbl_sign INT DEFAULT - -1, "
            + "bad_expr INT DEFAULT 5 + 1, "
            + "bad_concat TEXT DEFAULT 'a' || 'b', "
            + "bad_num REAL DEFAULT 1.2.3, "
            + "bad_exp REAL DEFAULT 1e, "
            + "bad_inf REAL DEFAULT 1e999, "
            + "bad_word INT DEFAULT 123abc, "
            + "bad_hex INT DEFAULT 0xGG, "
            + "bad_blob_odd BLOB DEFAULT X'0', "
            + "bad_blob_hex BLOB DEFAULT X'ZZ', "
            + "bad_dquote TEXT DEFAULT \"not-single\", "
            + "bad_sign_bool INT DEFAULT -TRUE, "
            + "bad_kw INT DEFAULT NOT NULL)");

        var byName = columns.ToDictionary(c => c.Name, c => c.DefaultValue);
        Assert.Equal(7L, byName["i_pos"]);
        Assert.Equal(7L, byName["i_plus"]);
        Assert.Equal(-7L, byName["i_neg"]);
        Assert.Equal(0L, byName["i_zero"]);
        Assert.Equal(long.MinValue, byName["i_min"]);
        Assert.Equal(-16L, byName["i_hex"]);
        Assert.Equal(1e20, Assert.IsType<double>(byName["i_big"]));
        Assert.Equal(-1.5, byName["r_neg"]);
        Assert.Equal(-0.5, byName["r_dot"]);
        Assert.Equal(5.0, byName["r_trail"]);
        Assert.Equal(-0.025, Assert.IsType<double>(byName["r_exp"]), 10);
        Assert.Equal(-1.5, byName["r_spaced"]);
        Assert.Equal("it's 'ok'", byName["s_esc"]);
        Assert.Equal("", byName["s_empty"]);
        Assert.Equal(1L, byName["b_true"]);
        Assert.Equal(0L, byName["b_false"]);
        Assert.Null(byName["n_null"]);
        Assert.Equal(new byte[] { 0x01, 0xAB }, Assert.IsType<byte[]>(byName["blob_v"]));
        Assert.Empty(Assert.IsType<byte[]>(byName["blob_empty"]));
        Assert.Null(byName["expr_p"]);
        Assert.Null(byName["expr_s"]);
        Assert.Null(byName["now_t"]);
        Assert.Null(byName["now_d"]);
        Assert.Null(byName["now_ts"]);
        Assert.Equal(42L, byName["c_not_null"]);
        Assert.Equal(9L, byName["c_fk"]);
        Assert.Null(byName["c_fk_only"]);
        Assert.Equal(2L, byName["c_multi"]);
        Assert.Null(byName["c_multi_unk"]);
        Assert.Equal("quoted-col", byName["default"]);
        Assert.Null(byName["bad_empty"]);
        Assert.Null(byName["bad_sign"]);
        Assert.Null(byName["bad_dbl_sign"]);
        Assert.Null(byName["bad_expr"]);
        Assert.Null(byName["bad_concat"]);
        Assert.Null(byName["bad_num"]);
        Assert.Null(byName["bad_exp"]);
        Assert.Null(byName["bad_inf"]);
        Assert.Null(byName["bad_word"]);
        Assert.Null(byName["bad_hex"]);
        Assert.Null(byName["bad_blob_odd"]);
        Assert.Null(byName["bad_blob_hex"]);
        Assert.Null(byName["bad_dquote"]);
        Assert.Null(byName["bad_sign_bool"]);
        Assert.Null(byName["bad_kw"]);

        // Unterminated string / blob defaults must never throw.
        var (unclosedStr, _) = SqliteFile.ParseCreateTable("CREATE TABLE u1 (a TEXT DEFAULT 'unterminated)");
        Assert.Empty(unclosedStr);
        var (unclosedBlob, _) = SqliteFile.ParseCreateTable("CREATE TABLE u2 (a BLOB DEFAULT X'01)");
        Assert.Empty(unclosedBlob);
    }

    // ---- Refusals, safety limits, cycles, hostile inputs ----

    [Fact]
    public void Many_pointers_to_one_cell_are_refused()
    {
        const int pageSize = 1024;
        var file = new byte[pageSize * 2];
        TestSqliteBuilder.WriteDbHeader(file, pageSize, pageCount: 2, textEncoding: 1);
        TestSqliteBuilder.WriteLeafPage(file.AsSpan(0, pageSize), headerOffset: 100, [(1L, TestSqliteBuilder.EncodeRecord(
            ["table", "gpkg_contents", "gpkg_contents", 2L, "CREATE TABLE gpkg_contents (table_name TEXT, data_type TEXT)"], textEncoding: 1), 0u)]);
        var leaf = file.AsSpan(pageSize, pageSize);
        TestSqliteBuilder.WriteLeafPage(leaf, headerOffset: 0,
            [(1L, TestSqliteBuilder.EncodeRecord([new string('a', 400), "other"], textEncoding: 1), 0u)]);

        const int pointers = 100;
        BinaryPrimitives.WriteUInt16BigEndian(leaf[3..5], pointers);
        for (var i = 1; i < pointers; i++)
            leaf[8..10].CopyTo(leaf[(8 + i * 2)..]);

        var ex = Assert.Throws<ConversionRefusedException>(() => GeoPackageFormat.Read(WriteGpkg("shared_cell.gpkg", file), CancellationToken.None));
        Assert.Equal(("error.gpkg_damaged", "overlapping cells"), (ex.ErrorKey, ex.Detail));
    }

    [Fact]
    public void Missing_columns_of_short_rows_count_towards_the_value_cap()
    {
        var db = new TestSqliteBuilder();
        AddGpkgSystemTables(db, contents: [("wide", "attributes", "Wide", null)], geomCols: []);
        var columns = string.Join(", ", Enumerable.Range(0, 200).Select(i => $"c{i} TEXT"));
        db.AddTable("wide", $"CREATE TABLE wide (id INTEGER PRIMARY KEY, {columns})",
            [.. Enumerable.Range(1, 20).Select(i => ((long)i, new object?[] { null }))]);
        var gpkg = WriteGpkg("wide.gpkg", db.Build());

        Assert.Equal(20, GeoPackageFormat.Read(gpkg, CancellationToken.None).Features.Count);
        var ex = Assert.Throws<ConversionRefusedException>(() =>
            GeoPackageFormat.Read(gpkg, CancellationToken.None, new SqliteLimits(MaxValuesTotal: 2_000)));
        Assert.Equal(("error.gpkg_too_large", "2000 values"), (ex.ErrorKey, ex.Detail));
    }

    [Fact]
    public void A_long_default_repeated_by_many_short_rows_is_refused()
    {
        var db = new TestSqliteBuilder();
        AddGpkgSystemTables(db, contents: [("long", "attributes", "Long", null)], geomCols: []);
        db.AddTable("long", $"CREATE TABLE long (id INTEGER PRIMARY KEY, note TEXT DEFAULT '{new string('a', 1000)}')",
            [.. Enumerable.Range(1, 20).Select(i => ((long)i, new object?[] { null }))]);
        var gpkg = WriteGpkg("long_default.gpkg", db.Build());

        Assert.Equal(20, GeoPackageFormat.Read(gpkg, CancellationToken.None, new SqliteLimits(MaxDefaultsTotal: 20_000)).Features.Count);
        var ex = Assert.Throws<ConversionRefusedException>(() =>
            GeoPackageFormat.Read(gpkg, CancellationToken.None, new SqliteLimits(MaxDefaultsTotal: 19_999)));
        Assert.Equal("error.gpkg_too_large", ex.ErrorKey);
    }

    [Fact]
    public async Task Not_sqlite_and_sqlite_without_gpkg_contents_are_refused_as_not_gpkg()
    {
        var notSqlite = WriteGpkg("plain.gpkg", Encoding.UTF8.GetBytes("not a sqlite database at all"));
        var (k1, _) = await fx.ConvertFailsAsync(notSqlite, "geojson");
        Assert.Equal("error.gpkg_not_gpkg", k1);

        var plainDb = new TestSqliteBuilder();
        plainDb.AddTable("notes", "CREATE TABLE notes (id INTEGER PRIMARY KEY, body TEXT)", [(1, [null, "hi"])]);
        var notGpkg = WriteGpkg("plain_sqlite.gpkg", plainDb.Build());
        var (k2, _) = await fx.ConvertFailsAsync(notGpkg, "geojson");
        Assert.Equal("error.gpkg_not_gpkg", k2);
    }

    [Fact]
    public void Page_number_past_end_btree_cycle_overflow_cycle_too_deep_and_oversized_record_header_are_refused()
    {
        // 1. Interior child page number past EOF.
        var pastEnd = BuildRawInteriorDb(pageSize: 512, rootChildPage: 99);
        var exPast = Assert.Throws<ConversionRefusedException>(() =>
            GeoPackageFormat.Read(WriteGpkg("past.gpkg", pastEnd), CancellationToken.None));
        Assert.Equal("error.gpkg_damaged", exPast.ErrorKey);

        // 2. B-tree cycle: interior page 2 points back to page 2.
        var cycle = BuildRawInteriorDb(pageSize: 512, rootChildPage: 2);
        var exCycle = Assert.Throws<ConversionRefusedException>(() =>
            GeoPackageFormat.Read(WriteGpkg("cycle.gpkg", cycle), CancellationToken.None));
        Assert.Equal("error.gpkg_damaged", exCycle.ErrorKey);

        // 3. Overflow chain cycle: overflow page 3 points back to page 3.
        var overflowCycle = BuildOverflowCycleDb(pageSize: 512);
        var exOverflow = Assert.Throws<ConversionRefusedException>(() =>
            GeoPackageFormat.Read(WriteGpkg("ovf_cycle.gpkg", overflowCycle), CancellationToken.None));
        Assert.Equal("error.gpkg_damaged", exOverflow.ErrorKey);

        // 4. Too-deep interior chain (> 32 levels).
        var deep = BuildDeepInteriorDb(pageSize: 512, depth: 35);
        var exDeep = Assert.Throws<ConversionRefusedException>(() =>
            GeoPackageFormat.Read(WriteGpkg("deep.gpkg", deep), CancellationToken.None));
        Assert.Equal("error.gpkg_damaged", exDeep.ErrorKey);

        // 5. Oversized record header (> MaxRecordHeaderBytes, also tested via small limit).
        var db = new TestSqliteBuilder(pageSize: 512);
        AddGpkgSystemTables(db,
            contents: [("t", "features", "T", 4326)],
            geomCols: [("t", "geom", "POINT", 4326, 0, 0)]);
        db.AddTable("t", "CREATE TABLE t (fid INTEGER PRIMARY KEY, geom BLOB, a TEXT)",
            [(1, [null, TestGpkgWkb.Wrap(TestGpkgWkb.Point(1, 2), 4326), "ok"])]);
        var oversizedHeaderBytes = db.Build();
        var oversizedPath = WriteGpkg("hdr.gpkg", oversizedHeaderBytes);
        var exHdr = Assert.Throws<ConversionRefusedException>(() =>
            GeoPackageFormat.Read(oversizedPath, CancellationToken.None, new SqliteLimits(MaxRecordHeaderBytes: 2)));
        Assert.Equal("error.gpkg_damaged", exHdr.ErrorKey);

        // 6. Declared record header larger than payload itself.
        var badHeader = BuildBadRecordHeaderDb(pageSize: 512);
        var exBadHdr = Assert.Throws<ConversionRefusedException>(() =>
            GeoPackageFormat.Read(WriteGpkg("badhdr.gpkg", badHeader), CancellationToken.None));
        Assert.Equal("error.gpkg_damaged", exBadHdr.ErrorKey);
    }

    [Fact]
    public void Text_value_cap_cuts_cleanly_on_utf8_boundary_and_feature_cap_refuses()
    {
        var db = new TestSqliteBuilder();
        AddGpkgSystemTables(db,
            contents: [("pts", "features", "Pts", 4326)],
            geomCols: [("pts", "geom", "POINT", 4326, 0, 0)]);
        db.AddTable("pts", "CREATE TABLE pts (fid INTEGER PRIMARY KEY, geom BLOB, txt TEXT)",
            [
                (1, [null, TestGpkgWkb.Wrap(TestGpkgWkb.Point(1, 2), 4326), "가나다라마바사"]), // 21 UTF-8 bytes
                (2, [null, TestGpkgWkb.Wrap(TestGpkgWkb.Point(3, 4), 4326), "second"]),
            ]);
        var path = WriteGpkg("caps.gpkg", db.Build());

        // Cap text at 10 bytes -> 3 full 3-byte Korean chars ("가나다", 9 bytes), never a broken surrogate/replacement char.
        var ds = GeoPackageFormat.Read(path, CancellationToken.None, new SqliteLimits(MaxTextBytes: 10));
        Assert.Equal("가나다", ds.Features[0].FindText("txt"));

        // Feature cap refuses with error.gpkg_too_large.
        var ex = Assert.Throws<ConversionRefusedException>(() =>
            GeoPackageFormat.Read(path, CancellationToken.None, maxFeatures: 1));
        Assert.Equal("error.gpkg_too_large", ex.ErrorKey);
    }

    [Fact]
    public void Truncated_and_corrupted_geopackages_are_read_or_refused_never_a_crash()
    {
        var db = new TestSqliteBuilder(pageSize: 512);
        AddGpkgSystemTables(db,
            contents: [("pts", "features", "Pts", 4326)],
            geomCols: [("pts", "geom", "POINT", 4326, 0, 0)]);
        db.AddTable("pts", "CREATE TABLE pts (fid INTEGER PRIMARY KEY, geom BLOB, name TEXT)",
            [(1, [null, TestGpkgWkb.Wrap(TestGpkgWkb.Point(12.5, 45.5), 4326, envelopeType: 1), "Alpha"])]);
        var original = db.Build();
        var folder = fx.NewFolder();
        var path = Path.Combine(folder, "fuzz.gpkg");

        for (var len = 0; len <= original.Length; len += Math.Max(1, original.Length / 60))
        {
            File.WriteAllBytes(path, original[..len]);
            try { GeoPackageFormat.Read(path, CancellationToken.None); }
            catch (ConversionRefusedException) { }
        }

        var rng = new Random(1007);
        for (var i = 0; i < 40; i++)
        {
            var copy = (byte[])original.Clone();
            for (var n = rng.Next(1, 5); n > 0; n--)
                copy[rng.Next(copy.Length)] = (byte)rng.Next(256);
            File.WriteAllBytes(path, copy);
            try { GeoPackageFormat.Read(path, CancellationToken.None); }
            catch (ConversionRefusedException) { }
        }
    }

    // ---- Helpers to build standard GeoPackage system tables and hostile databases ----

    private static void AddGpkgSystemTables(
        TestSqliteBuilder db,
        IReadOnlyList<(string TableName, string DataType, string Identifier, int? SrsId)> contents,
        IReadOnlyList<(string TableName, string ColumnName, string GeomType, int SrsId, int Z, int M)> geomCols,
        IReadOnlyList<(int SrsId, string Name, string Org, int OrgId, string Definition)>? extraSrs = null)
    {
        var srsRows = new List<(long, object?[])>
        {
            (1, ["Undefined cartesian SRS", -1L, "NONE", -1L, "undefined", "undefined cartesian"]),
            (2, ["Undefined geographic SRS", 0L, "NONE", 0L, "undefined", "undefined geographic"]),
            (3, ["WGS 84 geodetic", 4326L, "EPSG", 4326L, Wgs84Wkt, "WGS 84"]),
        };
        if (extraSrs is not null)
        {
            var rowId = 4L;
            foreach (var s in extraSrs)
                srsRows.Add((rowId++, [s.Name, (long)s.SrsId, s.Org, (long)s.OrgId, s.Definition, ""]));
        }
        db.AddTable("gpkg_spatial_ref_sys",
            "CREATE TABLE gpkg_spatial_ref_sys (srs_name TEXT NOT NULL, srs_id INTEGER NOT NULL PRIMARY KEY, organization TEXT NOT NULL, organization_coordsys_id INTEGER NOT NULL, definition TEXT NOT NULL, description TEXT)",
            srsRows);

        var contentRows = new List<(long, object?[])>();
        for (var i = 0; i < contents.Count; i++)
        {
            var c = contents[i];
            contentRows.Add((i + 1L, [c.TableName, c.DataType, c.Identifier, "", "2026-01-01T00:00:00Z", null, null, null, null, c.SrsId is { } id ? (long)id : null]));
        }
        db.AddTable("gpkg_contents",
            "CREATE TABLE gpkg_contents (table_name TEXT NOT NULL PRIMARY KEY, data_type TEXT NOT NULL, identifier TEXT, description TEXT, last_change DATETIME NOT NULL, min_x DOUBLE, min_y DOUBLE, max_x DOUBLE, max_y DOUBLE, srs_id INTEGER)",
            contentRows);

        if (geomCols.Count > 0)
        {
            var gcRows = new List<(long, object?[])>();
            for (var i = 0; i < geomCols.Count; i++)
            {
                var g = geomCols[i];
                gcRows.Add((i + 1L, [g.TableName, g.ColumnName, g.GeomType, (long)g.SrsId, (long)g.Z, (long)g.M]));
            }
            db.AddTable("gpkg_geometry_columns",
                "CREATE TABLE gpkg_geometry_columns (table_name TEXT NOT NULL, column_name TEXT NOT NULL, geometry_type_name TEXT NOT NULL, srs_id INTEGER NOT NULL, z TINYINT NOT NULL, m TINYINT NOT NULL, CONSTRAINT pk_geom_cols PRIMARY KEY (table_name, column_name))",
                gcRows);
        }
    }

    private static byte[] BuildRawInteriorDb(int pageSize, uint rootChildPage)
    {
        // Page 1: sqlite_schema pointing gpkg_contents to rootpage 2.
        // Page 2: interior page (0x05) with right-most pointer = rootChildPage.
        var pages = new byte[pageSize * 2];
        TestSqliteBuilder.WriteDbHeader(pages, pageSize, pageCount: 2, textEncoding: 1);
        var schemaPayload = TestSqliteBuilder.EncodeRecord(
            ["table", "gpkg_contents", "gpkg_contents", 2L, "CREATE TABLE gpkg_contents (table_name TEXT, data_type TEXT)"],
            textEncoding: 1);
        TestSqliteBuilder.WriteLeafPage(pages.AsSpan(0, pageSize), headerOffset: 100, [(1L, schemaPayload, 0u)]);

        var p2 = pages.AsSpan(pageSize, pageSize);
        p2[0] = 0x05; // interior table page
        BinaryPrimitives.WriteUInt16BigEndian(p2[3..5], 0); // 0 cells
        BinaryPrimitives.WriteUInt16BigEndian(p2[5..7], (ushort)pageSize);
        BinaryPrimitives.WriteUInt32BigEndian(p2[8..12], rootChildPage);
        return pages;
    }

    private static byte[] BuildOverflowCycleDb(int pageSize)
    {
        // Page 1: sqlite_schema pointing gpkg_contents to page 2.
        // Page 2: leaf page with a payload > usableSize - 35 overflowing to page 3.
        // Page 3: overflow page pointing back to page 3 (cycle).
        var pages = new byte[pageSize * 3];
        TestSqliteBuilder.WriteDbHeader(pages, pageSize, pageCount: 3, textEncoding: 1);
        var schemaPayload = TestSqliteBuilder.EncodeRecord(
            ["table", "gpkg_contents", "gpkg_contents", 2L, "CREATE TABLE gpkg_contents (table_name TEXT, data_type TEXT)"],
            textEncoding: 1);
        TestSqliteBuilder.WriteLeafPage(pages.AsSpan(0, pageSize), headerOffset: 100, [(1L, schemaPayload, 0u)]);

        var bigPayload = new byte[pageSize * 3];
        var p2 = pages.AsSpan(pageSize, pageSize);
        var usable = pageSize;
        var m = ((usable - 12) * 32 / 255) - 23;
        var x = usable - 35;
        var k = m + ((bigPayload.Length - m) % (usable - 4));
        var local = k <= x ? k : m;

        var cell = new List<byte>();
        TestSqliteBuilder.WriteVarint(cell, bigPayload.Length);
        TestSqliteBuilder.WriteVarint(cell, 1);
        cell.AddRange(bigPayload.AsSpan(0, local));
        var nextBytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(nextBytes, 3);
        cell.AddRange(nextBytes);

        p2[0] = 0x0D;
        BinaryPrimitives.WriteUInt16BigEndian(p2[3..5], 1);
        var cellStart = pageSize - cell.Count;
        BinaryPrimitives.WriteUInt16BigEndian(p2[5..7], (ushort)cellStart);
        BinaryPrimitives.WriteUInt16BigEndian(p2[8..10], (ushort)cellStart);
        cell.CopyTo(p2[cellStart..]);

        // Page 3: overflow pointing to itself (page 3).
        var p3 = pages.AsSpan(pageSize * 2, pageSize);
        BinaryPrimitives.WriteUInt32BigEndian(p3[0..4], 3);
        return pages;
    }

    private static byte[] BuildDeepInteriorDb(int pageSize, int depth)
    {
        // Page 1: sqlite_schema pointing gpkg_contents to page 2.
        // Pages 2..(depth+1): interior chain, page k points to k+1; last page is an empty leaf.
        var pageCount = depth + 2;
        var pages = new byte[pageSize * pageCount];
        TestSqliteBuilder.WriteDbHeader(pages, pageSize, pageCount, textEncoding: 1);
        var schemaPayload = TestSqliteBuilder.EncodeRecord(
            ["table", "gpkg_contents", "gpkg_contents", 2L, "CREATE TABLE gpkg_contents (table_name TEXT, data_type TEXT)"],
            textEncoding: 1);
        TestSqliteBuilder.WriteLeafPage(pages.AsSpan(0, pageSize), headerOffset: 100, [(1L, schemaPayload, 0u)]);

        for (var p = 2; p <= depth + 1; p++)
        {
            var span = pages.AsSpan((p - 1) * pageSize, pageSize);
            span[0] = 0x05;
            BinaryPrimitives.WriteUInt16BigEndian(span[3..5], 0);
            BinaryPrimitives.WriteUInt16BigEndian(span[5..7], (ushort)pageSize);
            BinaryPrimitives.WriteUInt32BigEndian(span[8..12], (uint)(p + 1));
        }

        var leaf = pages.AsSpan((pageCount - 1) * pageSize, pageSize);
        leaf[0] = 0x0D;
        BinaryPrimitives.WriteUInt16BigEndian(leaf[3..5], 0);
        BinaryPrimitives.WriteUInt16BigEndian(leaf[5..7], (ushort)pageSize);
        return pages;
    }

    private static byte[] BuildBadRecordHeaderDb(int pageSize)
    {
        var pages = new byte[pageSize * 2];
        TestSqliteBuilder.WriteDbHeader(pages, pageSize, pageCount: 2, textEncoding: 1);
        var schemaPayload = TestSqliteBuilder.EncodeRecord(
            ["table", "gpkg_contents", "gpkg_contents", 2L, "CREATE TABLE gpkg_contents (table_name TEXT, data_type TEXT)"],
            textEncoding: 1);
        TestSqliteBuilder.WriteLeafPage(pages.AsSpan(0, pageSize), headerOffset: 100, [(1L, schemaPayload, 0u)]);

        // Payload claims record header size = 5000 bytes inside a 5-byte payload.
        var badPayload = new List<byte>();
        TestSqliteBuilder.WriteVarint(badPayload, 5000);
        badPayload.AddRange([0, 0, 0]);
        TestSqliteBuilder.WriteLeafPage(pages.AsSpan(pageSize, pageSize), headerOffset: 0, [(1L, badPayload.ToArray(), 0u)]);
        return pages;
    }

    // ---- Minimal test-only SQLite 3 writer ----

    internal sealed class TestSqliteBuilder(int pageSize = 4096, int textEncoding = 1)
    {
        private readonly List<byte[]> _pages = [new byte[pageSize]]; // page 1 reserved for sqlite_schema
        private readonly List<(string Type, string Name, uint RootPage, string Sql)> _schemaEntries = [];

        public void AddView(string name, string createSql) => _schemaEntries.Add(("view", name, 0, createSql));

        public void AddTable(string name, string createSql, IReadOnlyList<(long RowId, object?[] Values)> rows, bool forceInterior = false)
        {
            var leafPages = new List<(uint PageNumber, long MaxRowId)>();
            var currentCells = new List<(long RowId, byte[] Local, uint OverflowPage, int TotalPayloadLen)>();
            var maxCellPayloadSpace = pageSize - 8;
            var usedBytes = 0;

            void FlushLeaf()
            {
                var pageNum = (uint)(_pages.Count + 1);
                var page = new byte[pageSize];
                WriteLeafCells(page, headerOffset: 0, currentCells);
                _pages.Add(page);
                leafPages.Add((pageNum, currentCells.Count > 0 ? currentCells[^1].RowId : 0));
                currentCells.Clear();
                usedBytes = 0;
            }

            if (rows.Count == 0)
            {
                FlushLeaf();
            }
            else
            {
                // When forceInterior is set, limit each leaf page to at most 4 rows so an interior root is emitted.
                var maxRowsPerLeaf = forceInterior ? 4 : int.MaxValue;
                foreach (var (rowId, values) in rows)
                {
                    var payload = EncodeRecord(values, textEncoding);
                    var (local, overflowPage) = SplitPayload(payload);
                    var cellBytes = VarintLength(payload.Length) + VarintLength(rowId) + local.Length + (overflowPage != 0 ? 4 : 0);
                    if (currentCells.Count > 0 && (usedBytes + cellBytes + 2 > maxCellPayloadSpace || currentCells.Count >= maxRowsPerLeaf))
                        FlushLeaf();
                    currentCells.Add((rowId, local, overflowPage, payload.Length));
                    usedBytes += cellBytes + 2;
                }
                if (currentCells.Count > 0)
                    FlushLeaf();
            }

            uint rootPage;
            if (leafPages.Count == 1 && !forceInterior)
            {
                rootPage = leafPages[0].PageNumber;
            }
            else
            {
                rootPage = (uint)(_pages.Count + 1);
                var interior = new byte[pageSize];
                WriteInteriorPage(interior, leafPages);
                _pages.Add(interior);
            }

            _schemaEntries.Add(("table", name, rootPage, createSql));
        }

        public byte[] Build()
        {
            WriteDbHeader(_pages[0], pageSize, _pages.Count, textEncoding);
            var schemaCells = new List<(long RowId, byte[] Local, uint OverflowPage, int TotalPayloadLen)>();
            var totalSchemaBytes = 0;
            for (var i = 0; i < _schemaEntries.Count; i++)
            {
                var entry = _schemaEntries[i];
                var rowId = i + 1L;
                var payload = EncodeRecord([entry.Type, entry.Name, entry.Name, (long)entry.RootPage, entry.Sql], textEncoding);
                var (local, overflowPage) = SplitPayload(payload);
                schemaCells.Add((rowId, local, overflowPage, payload.Length));
                totalSchemaBytes += VarintLength(payload.Length) + VarintLength(rowId) + local.Length + (overflowPage != 0 ? 4 : 0) + 2;
            }

            if (totalSchemaBytes <= pageSize - 108)
            {
                WriteLeafCells(_pages[0], headerOffset: 100, schemaCells);
            }
            else
            {
                var leafPages = new List<(uint PageNumber, long MaxRowId)>();
                var current = new List<(long RowId, byte[] Local, uint OverflowPage, int TotalPayloadLen)>();
                var maxSpace = pageSize - 8;
                var used = 0;
                foreach (var cell in schemaCells)
                {
                    var cellBytes = VarintLength(cell.TotalPayloadLen) + VarintLength(cell.RowId) + cell.Local.Length + (cell.OverflowPage != 0 ? 4 : 0) + 2;
                    if (current.Count > 0 && used + cellBytes > maxSpace)
                    {
                        var pageNum = (uint)(_pages.Count + 1);
                        var leaf = new byte[pageSize];
                        WriteLeafCells(leaf, headerOffset: 0, current);
                        _pages.Add(leaf);
                        leafPages.Add((pageNum, current[^1].RowId));
                        current.Clear();
                        used = 0;
                    }
                    current.Add(cell);
                    used += cellBytes;
                }
                if (current.Count > 0)
                {
                    var pageNum = (uint)(_pages.Count + 1);
                    var leaf = new byte[pageSize];
                    WriteLeafCells(leaf, headerOffset: 0, current);
                    _pages.Add(leaf);
                    leafPages.Add((pageNum, current[^1].RowId));
                }
                WriteInteriorPage(_pages[0], leafPages, headerOffset: 100);
            }

            // Re-write header page count after any schema overflow/leaf pages were allocated.
            WriteDbHeader(_pages[0], pageSize, _pages.Count, textEncoding);

            var result = new byte[_pages.Count * pageSize];
            for (var i = 0; i < _pages.Count; i++)
                Buffer.BlockCopy(_pages[i], 0, result, i * pageSize, pageSize);
            return result;
        }

        private (byte[] Local, uint FirstOverflowPage) SplitPayload(byte[] payload)
        {
            var x = pageSize - 35;
            if (payload.Length <= x)
                return (payload, 0);

            var m = ((pageSize - 12) * 32 / 255) - 23;
            var k = m + ((payload.Length - m) % (pageSize - 4));
            var localSize = k <= x ? k : m;

            var local = new byte[localSize];
            Buffer.BlockCopy(payload, 0, local, 0, localSize);

            var chunk = pageSize - 4;
            var remaining = payload.Length - localSize;
            var overflowCount = (remaining + chunk - 1) / chunk;
            var firstOverflow = (uint)(_pages.Count + 1);
            var srcPos = localSize;
            for (var i = 0; i < overflowCount; i++)
            {
                var page = new byte[pageSize];
                var next = i + 1 < overflowCount ? firstOverflow + (uint)i + 1 : 0u;
                BinaryPrimitives.WriteUInt32BigEndian(page.AsSpan(0, 4), next);
                var take = Math.Min(payload.Length - srcPos, chunk);
                Buffer.BlockCopy(payload, srcPos, page, 4, take);
                srcPos += take;
                _pages.Add(page);
            }
            return (local, firstOverflow);
        }

        private static void WriteLeafCells(byte[] page, int headerOffset,
            List<(long RowId, byte[] Local, uint OverflowPage, int TotalPayloadLen)> cells)
        {
            page[headerOffset] = 0x0D;
            BinaryPrimitives.WriteUInt16BigEndian(page.AsSpan(headerOffset + 3, 2), (ushort)cells.Count);
            var contentTop = page.Length;
            var ptrOffset = headerOffset + 8;

            for (var i = 0; i < cells.Count; i++)
            {
                var c = cells[i];
                var raw = new List<byte>(c.Local.Length + 20);
                WriteVarint(raw, c.TotalPayloadLen);
                WriteVarint(raw, c.RowId);
                raw.AddRange(c.Local);
                if (c.OverflowPage != 0)
                {
                    var ovf = new byte[4];
                    BinaryPrimitives.WriteUInt32BigEndian(ovf, c.OverflowPage);
                    raw.AddRange(ovf);
                }

                contentTop -= raw.Count;
                raw.CopyTo(page, contentTop);
                BinaryPrimitives.WriteUInt16BigEndian(page.AsSpan(ptrOffset + i * 2, 2), (ushort)contentTop);
            }
            BinaryPrimitives.WriteUInt16BigEndian(page.AsSpan(headerOffset + 5, 2), (ushort)(contentTop == 65536 ? 0 : contentTop));
        }

        private static void WriteInteriorPage(byte[] page, List<(uint PageNumber, long MaxRowId)> children, int headerOffset = 0)
        {
            page[headerOffset] = 0x05;
            var cellCount = children.Count - 1;
            BinaryPrimitives.WriteUInt16BigEndian(page.AsSpan(headerOffset + 3, 2), (ushort)cellCount);
            BinaryPrimitives.WriteUInt32BigEndian(page.AsSpan(headerOffset + 8, 4), children[^1].PageNumber);
            var contentTop = page.Length;
            var ptrOffset = headerOffset + 12;

            for (var i = 0; i < cellCount; i++)
            {
                var raw = new List<byte>(14);
                var left = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(left, children[i].PageNumber);
                raw.AddRange(left);
                WriteVarint(raw, children[i].MaxRowId);

                contentTop -= raw.Count;
                raw.CopyTo(page, contentTop);
                BinaryPrimitives.WriteUInt16BigEndian(page.AsSpan(ptrOffset + i * 2, 2), (ushort)contentTop);
            }
            BinaryPrimitives.WriteUInt16BigEndian(page.AsSpan(headerOffset + 5, 2), (ushort)(contentTop == 65536 ? 0 : contentTop));
        }

        public static void WriteLeafPage(Span<byte> page, int headerOffset, IReadOnlyList<(long RowId, byte[] Payload, uint Overflow)> cells)
        {
            page[headerOffset] = 0x0D;
            BinaryPrimitives.WriteUInt16BigEndian(page[(headerOffset + 3)..(headerOffset + 5)], (ushort)cells.Count);
            var contentTop = page.Length;
            var ptrOffset = headerOffset + 8;
            for (var i = 0; i < cells.Count; i++)
            {
                var (rowId, payload, overflow) = cells[i];
                var raw = new List<byte>();
                WriteVarint(raw, payload.Length);
                WriteVarint(raw, rowId);
                raw.AddRange(payload);
                if (overflow != 0)
                {
                    var ovf = new byte[4];
                    BinaryPrimitives.WriteUInt32BigEndian(ovf, overflow);
                    raw.AddRange(ovf);
                }
                contentTop -= raw.Count;
                raw.CopyTo(page[contentTop..]);
                BinaryPrimitives.WriteUInt16BigEndian(page[(ptrOffset + i * 2)..(ptrOffset + i * 2 + 2)], (ushort)contentTop);
            }
            BinaryPrimitives.WriteUInt16BigEndian(page[(headerOffset + 5)..(headerOffset + 7)], (ushort)(contentTop == 65536 ? 0 : contentTop));
        }

        public static void WriteDbHeader(Span<byte> page, int pageSize, int pageCount, int textEncoding)
        {
            "SQLite format 3\0"u8.CopyTo(page);
            BinaryPrimitives.WriteUInt16BigEndian(page[16..18], (ushort)(pageSize == 65536 ? 1 : pageSize));
            page[18] = 1;
            page[19] = 1;
            page[20] = 0; // reserved
            page[21] = 64;
            page[22] = 32;
            page[23] = 32;
            BinaryPrimitives.WriteUInt32BigEndian(page[24..28], 1); // change counter
            BinaryPrimitives.WriteUInt32BigEndian(page[28..32], (uint)pageCount);
            BinaryPrimitives.WriteUInt32BigEndian(page[44..48], 4); // schema format 4
            BinaryPrimitives.WriteUInt32BigEndian(page[56..60], (uint)textEncoding);
            BinaryPrimitives.WriteUInt32BigEndian(page[68..72], 0x47504B47); // "GPKG" application_id
            BinaryPrimitives.WriteUInt32BigEndian(page[92..96], 1); // version-valid-for
            BinaryPrimitives.WriteUInt32BigEndian(page[96..100], 3045000);
        }

        public static byte[] EncodeRecord(object?[] values, int textEncoding)
        {
            var encoding = textEncoding switch
            {
                2 => Encoding.Unicode,
                3 => Encoding.BigEndianUnicode,
                _ => Encoding.UTF8,
            };
            var serialHeader = new List<byte>();
            var body = new List<byte>();

            foreach (var value in values)
            {
                switch (value)
                {
                    case null:
                        WriteVarint(serialHeader, 0);
                        break;
                    case long n when n == 0:
                        WriteVarint(serialHeader, 8);
                        break;
                    case long n when n == 1:
                        WriteVarint(serialHeader, 9);
                        break;
                    case long n when n is >= sbyte.MinValue and <= sbyte.MaxValue:
                        WriteVarint(serialHeader, 1);
                        body.Add(unchecked((byte)(sbyte)n));
                        break;
                    case long n when n is >= short.MinValue and <= short.MaxValue:
                        WriteVarint(serialHeader, 2);
                        body.Add((byte)(n >> 8));
                        body.Add((byte)n);
                        break;
                    case long n when n is >= -8_388_608 and <= 8_388_607:
                        WriteVarint(serialHeader, 3);
                        body.Add((byte)(n >> 16));
                        body.Add((byte)(n >> 8));
                        body.Add((byte)n);
                        break;
                    case long n when n is >= int.MinValue and <= int.MaxValue:
                        WriteVarint(serialHeader, 4);
                        var b4 = new byte[4];
                        BinaryPrimitives.WriteInt32BigEndian(b4, (int)n);
                        body.AddRange(b4);
                        break;
                    case long n when n is >= -140_737_488_355_328L and <= 140_737_488_355_327L:
                        WriteVarint(serialHeader, 5);
                        body.Add((byte)(n >> 40));
                        body.Add((byte)(n >> 32));
                        body.Add((byte)(n >> 24));
                        body.Add((byte)(n >> 16));
                        body.Add((byte)(n >> 8));
                        body.Add((byte)n);
                        break;
                    case long n:
                        WriteVarint(serialHeader, 6);
                        var b8 = new byte[8];
                        BinaryPrimitives.WriteInt64BigEndian(b8, n);
                        body.AddRange(b8);
                        break;
                    case double d:
                        WriteVarint(serialHeader, 7);
                        var bd = new byte[8];
                        BinaryPrimitives.WriteDoubleBigEndian(bd, d);
                        body.AddRange(bd);
                        break;
                    case string s:
                        var textBytes = encoding.GetBytes(s);
                        WriteVarint(serialHeader, textBytes.Length * 2L + 13);
                        body.AddRange(textBytes);
                        break;
                    case byte[] blob:
                        WriteVarint(serialHeader, blob.Length * 2L + 12);
                        body.AddRange(blob);
                        break;
                    default:
                        throw new NotSupportedException(value.GetType().Name);
                }
            }

            var headerSize = serialHeader.Count + VarintLength(serialHeader.Count + 1);
            if (VarintLength(headerSize) != headerSize - serialHeader.Count)
                headerSize = serialHeader.Count + VarintLength(headerSize);

            var record = new List<byte>(headerSize + body.Count);
            WriteVarint(record, headerSize);
            record.AddRange(serialHeader);
            record.AddRange(body);
            return record.ToArray();
        }

        public static void WriteVarint(List<byte> output, long value)
        {
            var u = unchecked((ulong)value);
            if (u <= 0x7F)
            {
                output.Add((byte)u);
                return;
            }
            if ((u & 0xFF00_0000_0000_0000UL) != 0)
            {
                Span<byte> buf = stackalloc byte[9];
                buf[8] = (byte)(u & 0xFF);
                u >>= 8;
                for (var i = 7; i >= 0; i--)
                {
                    buf[i] = (byte)((u & 0x7F) | 0x80);
                    u >>= 7;
                }
                output.AddRange(buf);
                return;
            }
            Span<byte> tmp = stackalloc byte[9];
            var count = 0;
            tmp[count++] = (byte)(u & 0x7F);
            u >>= 7;
            while (u > 0)
            {
                tmp[count++] = (byte)((u & 0x7F) | 0x80);
                u >>= 7;
            }
            for (var i = count - 1; i >= 0; i--)
                output.Add(tmp[i]);
        }

        private static int VarintLength(long value)
        {
            var tmp = new List<byte>(9);
            WriteVarint(tmp, value);
            return tmp.Count;
        }
    }

    // ---- Test-only GeoPackage Binary + WKB builder ----

    private static class TestGpkgWkb
    {
        public static byte[] Wrap(byte[] wkb, int srsId, int envelopeType = 0, bool headerLittleEndian = true, bool empty = false, bool extended = false)
        {
            var envBytes = envelopeType switch
            {
                0 => 0,
                1 => 32,
                2 or 3 => 48,
                4 => 64,
                _ => throw new ArgumentOutOfRangeException(nameof(envelopeType)),
            };
            var result = new byte[8 + envBytes + wkb.Length];
            result[0] = (byte)'G';
            result[1] = (byte)'P';
            result[2] = 0;
            byte flags = (byte)((headerLittleEndian ? 1 : 0) | ((envelopeType & 0x07) << 1) | (empty ? 0x10 : 0) | (extended ? 0x20 : 0));
            result[3] = flags;
            if (headerLittleEndian)
                BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4, 4), srsId);
            else
                BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(4, 4), srsId);
            Buffer.BlockCopy(wkb, 0, result, 8 + envBytes, wkb.Length);
            return result;
        }

        public static byte[] Point(double x, double y, bool littleEndian = true)
        {
            var buf = new byte[21];
            buf[0] = (byte)(littleEndian ? 1 : 0);
            WriteUInt32(buf.AsSpan(1, 4), 1, littleEndian);
            WriteDouble(buf.AsSpan(5, 8), x, littleEndian);
            WriteDouble(buf.AsSpan(13, 8), y, littleEndian);
            return buf;
        }

        public static byte[] PointZ(double x, double y, double z, bool iso = true, bool littleEndian = true)
        {
            var buf = new byte[29];
            buf[0] = (byte)(littleEndian ? 1 : 0);
            WriteUInt32(buf.AsSpan(1, 4), iso ? 1001u : 0x8000_0001u, littleEndian);
            WriteDouble(buf.AsSpan(5, 8), x, littleEndian);
            WriteDouble(buf.AsSpan(13, 8), y, littleEndian);
            WriteDouble(buf.AsSpan(21, 8), z, littleEndian);
            return buf;
        }

        public static byte[] PointM(double x, double y, double m, bool littleEndian = true)
        {
            var buf = new byte[29];
            buf[0] = (byte)(littleEndian ? 1 : 0);
            WriteUInt32(buf.AsSpan(1, 4), 2001u, littleEndian);
            WriteDouble(buf.AsSpan(5, 8), x, littleEndian);
            WriteDouble(buf.AsSpan(13, 8), y, littleEndian);
            WriteDouble(buf.AsSpan(21, 8), m, littleEndian);
            return buf;
        }

        public static byte[] PointZM(double x, double y, double z, double m, bool littleEndian = true)
        {
            var buf = new byte[37];
            buf[0] = (byte)(littleEndian ? 1 : 0);
            WriteUInt32(buf.AsSpan(1, 4), 3001u, littleEndian);
            WriteDouble(buf.AsSpan(5, 8), x, littleEndian);
            WriteDouble(buf.AsSpan(13, 8), y, littleEndian);
            WriteDouble(buf.AsSpan(21, 8), z, littleEndian);
            WriteDouble(buf.AsSpan(29, 8), m, littleEndian);
            return buf;
        }

        public static byte[] LineString((double X, double Y)[] points, bool littleEndian = true)
        {
            var buf = new byte[9 + points.Length * 16];
            buf[0] = (byte)(littleEndian ? 1 : 0);
            WriteUInt32(buf.AsSpan(1, 4), 2, littleEndian);
            WriteUInt32(buf.AsSpan(5, 4), (uint)points.Length, littleEndian);
            for (var i = 0; i < points.Length; i++)
            {
                WriteDouble(buf.AsSpan(9 + i * 16, 8), points[i].X, littleEndian);
                WriteDouble(buf.AsSpan(17 + i * 16, 8), points[i].Y, littleEndian);
            }
            return buf;
        }

        public static byte[] Polygon((double X, double Y)[][] rings, bool littleEndian = true)
        {
            var list = new List<byte> { (byte)(littleEndian ? 1 : 0) };
            AppendUInt32(list, 3, littleEndian);
            AppendUInt32(list, (uint)rings.Length, littleEndian);
            foreach (var ring in rings)
            {
                AppendUInt32(list, (uint)ring.Length, littleEndian);
                foreach (var (x, y) in ring)
                {
                    AppendDouble(list, x, littleEndian);
                    AppendDouble(list, y, littleEndian);
                }
            }
            return list.ToArray();
        }

        public static byte[] MultiPoint((double X, double Y)[] points, bool littleEndian = true) =>
            Multi(4, points.Select(p => Point(p.X, p.Y, littleEndian)).ToArray(), littleEndian);

        public static byte[] MultiLineString((double X, double Y)[][] lines, bool littleEndian = true) =>
            Multi(5, lines.Select(l => LineString(l, littleEndian)).ToArray(), littleEndian);

        public static byte[] MultiPolygon((double X, double Y)[][][] polygons, bool littleEndian = true) =>
            Multi(6, polygons.Select(p => Polygon(p, littleEndian)).ToArray(), littleEndian);

        public static byte[] GeometryCollection(byte[][] parts, bool littleEndian = true) =>
            Multi(7, parts, littleEndian);

        private static byte[] Multi(uint type, byte[][] children, bool littleEndian)
        {
            var list = new List<byte> { (byte)(littleEndian ? 1 : 0) };
            AppendUInt32(list, type, littleEndian);
            AppendUInt32(list, (uint)children.Length, littleEndian);
            foreach (var child in children)
                list.AddRange(child);
            return list.ToArray();
        }

        private static void WriteUInt32(Span<byte> dst, uint v, bool le)
        {
            if (le) BinaryPrimitives.WriteUInt32LittleEndian(dst, v);
            else BinaryPrimitives.WriteUInt32BigEndian(dst, v);
        }

        private static void WriteDouble(Span<byte> dst, double v, bool le)
        {
            if (le) BinaryPrimitives.WriteDoubleLittleEndian(dst, v);
            else BinaryPrimitives.WriteDoubleBigEndian(dst, v);
        }

        private static void AppendUInt32(List<byte> list, uint v, bool le)
        {
            Span<byte> b = stackalloc byte[4];
            WriteUInt32(b, v, le);
            list.AddRange(b);
        }

        private static void AppendDouble(List<byte> list, double v, bool le)
        {
            Span<byte> b = stackalloc byte[8];
            WriteDouble(b, v, le);
            list.AddRange(b);
        }
    }
}
