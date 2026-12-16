// RTZ route exchange XML (IEC 61174, #1998) through the geospatial engine: reading RTZ 1.0 / 1.1 / 1.2 into GeoJSON,
// GPX, KML and CSV, writing RTZ 1.0 from GPX routes, tracks, points and GeoJSON (including round-trips and comma-decimal
// cultures), and refusing wrong roots/namespaces, empty routes, invalid coordinates, DTDs, excess size/waypoints and
// unsupported shapes without harming existing outputs. All route files are built inside the tests.

using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Geo;

namespace Filee.Engines.Tests;

public class RtzFormatTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly XNamespace Rtz10 = RtzFormat.Rtz10Namespace;
    private static readonly XNamespace Gpx11 = "http://www.topografix.com/GPX/1/1";

    private string Rtz(string body, string ns = RtzFormat.Rtz10Namespace, string version = "1.0", string name = "voyage.rtz") =>
        GeoFixtures.WriteText(fx, name,
            $"""<?xml version="1.0" encoding="UTF-8"?><route version="{version}" xmlns="{ns}">{body}</route>""");

    private async Task<JsonElement[]> FeaturesAsync(string input)
    {
        using var doc = GeoFixtures.ReadJson((await fx.ConvertOkAsync(input, "geojson")).Single());
        return [.. doc.RootElement.GetProperty("features").EnumerateArray().Select(f => f.Clone())];
    }

    private static string GeometryType(JsonElement feature) =>
        feature.GetProperty("geometry").GetProperty("type").GetString()!;

    private static string? Text(JsonElement feature, string name) =>
        feature.GetProperty("properties").TryGetProperty(name, out var value) ? value.ToString() : null;

    private const string SampleBody = """
        <routeInfo routeName="Mariel to Veracruz" vesselName="MV Sample" />
        <waypoints>
          <defaultWaypoint radius="0.5"><leg portsideXTD="0.1" starboardXTD="0.1" geometryType="Loxodrome" /></defaultWaypoint>
          <waypoint id="1" name="MARIEL" radius="0.8">
            <position lat="23.02" lon="-82.75" />
          </waypoint>
          <waypoint id="2" name="YUCATAN">
            <position lat="21.55" lon="-86.125" />
            <leg portsideXTD="0.2" starboardXTD="0.2" geometryType="Orthodrome" />
          </waypoint>
          <waypoint id="3" name="VERACRUZ">
            <position lat="19.2" lon="-96.13" />
          </waypoint>
        </waypoints>
        <schedules>
          <schedule id="1" name="Plan"><calculated><sheduleElement waypointId="1" etd="2026-01-01T00:00:00Z" /></calculated></schedule>
        </schedules>
        <extensions>
          <extension manufacturer="eGlobe" name="RouteCheck" version="1.0"><status ok="true" /></extension>
        </extensions>
        """;

    [Theory]
    [InlineData(RtzFormat.Rtz10Namespace, "1.0")]
    [InlineData(RtzFormat.Rtz11Namespace, "1.1")]
    [InlineData(RtzFormat.Rtz12Namespace, "1.2")]
    public async Task Rtz_reads_route_line_and_named_waypoints_with_radius_and_geometry_type(string ns, string version)
    {
        var input = Rtz(SampleBody, ns, version);

        var features = await FeaturesAsync(input);

        Assert.Equal(4, features.Length);

        var line = features[0];
        Assert.Equal("LineString", GeometryType(line));
        Assert.Equal("route", Text(line, "gpx_type"));
        Assert.Equal("Mariel to Veracruz", Text(line, "name"));
        var coords = line.GetProperty("geometry").GetProperty("coordinates");
        Assert.Equal(3, coords.GetArrayLength());
        Assert.Equal([-82.75, 23.02], [coords[0][0].GetDouble(), coords[0][1].GetDouble()]);
        Assert.Equal([-86.125, 21.55], [coords[1][0].GetDouble(), coords[1][1].GetDouble()]);
        Assert.Equal([-96.13, 19.2], [coords[2][0].GetDouble(), coords[2][1].GetDouble()]);

        var wp1 = features[1];
        Assert.Equal("Point", GeometryType(wp1));
        Assert.Equal([-82.75, 23.02], GeoFixtures.Position(wp1.GetProperty("geometry")));
        Assert.Equal(1, wp1.GetProperty("properties").GetProperty("id").GetInt64());
        Assert.Equal("MARIEL", Text(wp1, "name"));
        Assert.Equal(0.8, wp1.GetProperty("properties").GetProperty("radius").GetDouble());
        Assert.Null(Text(wp1, "geometryType"));

        var wp2 = features[2];
        Assert.Equal("Point", GeometryType(wp2));
        Assert.Equal(2, wp2.GetProperty("properties").GetProperty("id").GetInt64());
        Assert.Equal("YUCATAN", Text(wp2, "name"));
        Assert.Equal(0.5, wp2.GetProperty("properties").GetProperty("radius").GetDouble()); // inherited from defaultWaypoint
        Assert.Equal("Orthodrome", Text(wp2, "geometryType"));

        var wp3 = features[3];
        Assert.Equal("Point", GeometryType(wp3));
        Assert.Equal(3, wp3.GetProperty("properties").GetProperty("id").GetInt64());
        Assert.Equal("VERACRUZ", Text(wp3, "name"));
        Assert.Equal(0.5, wp3.GetProperty("properties").GetProperty("radius").GetDouble());
        Assert.Equal("Loxodrome", Text(wp3, "geometryType")); // inherited from defaultWaypoint/leg
    }

    [Fact]
    public async Task Duplicate_waypoint_ids_are_tolerated_and_keep_file_order()
    {
        var input = Rtz("""
            <routeInfo routeName="Dupes" />
            <waypoints>
              <waypoint id="1" name="FIRST"><position lat="10" lon="20" /></waypoint>
              <waypoint id="1" name="SECOND"><position lat="11" lon="21" /></waypoint>
              <waypoint id="1" name="THIRD"><position lat="12" lon="22" /></waypoint>
            </waypoints>
            """);

        var features = await FeaturesAsync(input);

        Assert.Equal(4, features.Length);
        Assert.Equal<string?>(["FIRST", "SECOND", "THIRD"], features.Skip(1).Select(f => Text(f, "name")));
    }

    [Fact]
    public async Task Rtz_converts_to_gpx_route_with_points_and_names_in_order()
    {
        var gpxPath = (await fx.ConvertOkAsync(Rtz(SampleBody), "gpx")).Single();
        var doc = XDocument.Load(gpxPath);

        var rte = Assert.Single(doc.Root!.Elements(Gpx11 + "rte"));
        Assert.Equal("Mariel to Veracruz", rte.Element(Gpx11 + "name")!.Value);
        var rtepts = rte.Elements(Gpx11 + "rtept").ToList();
        Assert.Equal(3, rtepts.Count);
        Assert.Equal(["23.02", "21.55", "19.2"], rtepts.Select(p => (string)p.Attribute("lat")!).ToArray());
        Assert.Equal(["-82.75", "-86.125", "-96.13"], rtepts.Select(p => (string)p.Attribute("lon")!).ToArray());
        Assert.Equal(["MARIEL", "YUCATAN", "VERACRUZ"], rtepts.Select(p => p.Element(Gpx11 + "name")!.Value).ToArray());
        // Route points stay inside <rte> and are not repeated as loose <wpt> entries.
        Assert.Empty(doc.Root.Elements(Gpx11 + "wpt"));
    }

    [Fact]
    public async Task Rtz_converts_to_kml_and_csv_keeping_waypoint_attributes()
    {
        var input = Rtz(SampleBody);

        var kml = XDocument.Load((await fx.ConvertOkAsync(input, "kml")).Single());
        var placemarks = kml.Descendants().Where(e => e.Name.LocalName == "Placemark").ToList();
        Assert.Equal(4, placemarks.Count);
        var wp2Data = placemarks[2].Descendants().Where(e => e.Name.LocalName == "Data")
            .ToDictionary(e => (string)e.Attribute("name")!, e => e.Elements().First(c => c.Name.LocalName == "value").Value);
        Assert.Equal("0.5", wp2Data["radius"]);
        Assert.Equal("Orthodrome", wp2Data["geometryType"]);

        var csv = File.ReadAllLines((await fx.ConvertOkAsync(input, "csv")).Single());
        Assert.Equal(4, csv.Length);
        Assert.Equal("longitude,latitude,id,name,radius,geometryType", csv[0].TrimStart('\uFEFF'));
        Assert.Equal("-82.75,23.02,1,MARIEL,0.8,", csv[1]);
        Assert.Equal("-86.125,21.55,2,YUCATAN,0.5,Orthodrome", csv[2]);
        Assert.Equal("-96.13,19.2,3,VERACRUZ,0.5,Loxodrome", csv[3]);
    }

    [Fact]
    public async Task Single_waypoint_rtz_writes_gpx_waypoint_and_csv_lon_lat()
    {
        var input = Rtz("""
            <routeInfo routeName="Single" />
            <waypoints>
              <waypoint id="1" name="ANCHORAGE" radius="0.3"><position lat="51.5" lon="-0.1" /></waypoint>
            </waypoints>
            """, name: "single.rtz");

        var gpx = XDocument.Load((await fx.ConvertOkAsync(input, "gpx")).Single());
        Assert.Empty(gpx.Root!.Elements(Gpx11 + "rte"));
        var wpt = Assert.Single(gpx.Root.Elements(Gpx11 + "wpt"));
        Assert.Equal(("51.5", "-0.1", "ANCHORAGE"),
            ((string)wpt.Attribute("lat")!, (string)wpt.Attribute("lon")!, wpt.Element(Gpx11 + "name")!.Value));

        var csv = File.ReadAllLines((await fx.ConvertOkAsync(input, "csv")).Single());
        Assert.Equal(2, csv.Length);
        Assert.Equal("longitude,latitude,id,name,radius", csv[0].TrimStart('\uFEFF'));
        Assert.Equal("-0.1,51.5,1,ANCHORAGE,0.3", csv[1]);
    }

    [Fact]
    public void Gpx_keeps_loose_waypoints_alongside_an_rtz_route_without_repeating_route_points()
    {
        var dataset = RtzFormat.Read(Rtz(SampleBody), CancellationToken.None);
        dataset.Features.Add(new GeoFeature(
            new GeoPoint(new Coord(-84.0, 22.0)),
            [new("name", "BUOY")]));

        var gpxPath = Path.Combine(fx.NewFolder(), "route-plus-buoy.gpx");
        GpxFormat.Write(dataset, gpxPath, CancellationToken.None);

        var doc = XDocument.Load(gpxPath);
        var rte = Assert.Single(doc.Root!.Elements(Gpx11 + "rte"));
        Assert.Equal(3, rte.Elements(Gpx11 + "rtept").Count());
        var wpt = Assert.Single(doc.Root.Elements(Gpx11 + "wpt"));
        Assert.Equal(("22", "-84", "BUOY"),
            ((string)wpt.Attribute("lat")!, (string)wpt.Attribute("lon")!, wpt.Element(Gpx11 + "name")!.Value));
    }

    [Fact]
    public async Task Rtz_to_csv_to_rtz_round_trip_keeps_waypoints_radius_and_geometry_type()
    {
        var csvPath = (await fx.ConvertOkAsync(Rtz(SampleBody), "csv")).Single();
        var rtzPath = (await fx.ConvertOkAsync(csvPath, "rtz")).Single();

        var doc = XDocument.Load(rtzPath);
        var waypoints = doc.Root!.Element(Rtz10 + "waypoints")!.Elements(Rtz10 + "waypoint").ToList();
        Assert.Equal(3, waypoints.Count);
        Assert.Equal(["23.02", "21.55", "19.2"], waypoints.Select(w => (string)w.Element(Rtz10 + "position")!.Attribute("lat")!).ToArray());
        Assert.Equal(["-82.75", "-86.125", "-96.13"], waypoints.Select(w => (string)w.Element(Rtz10 + "position")!.Attribute("lon")!).ToArray());
        Assert.Equal(["MARIEL", "YUCATAN", "VERACRUZ"], waypoints.Select(w => (string)w.Attribute("name")!).ToArray());
        Assert.Equal(["0.8", "0.5", "0.5"], waypoints.Select(w => (string)w.Attribute("radius")!).ToArray());
        Assert.Null(waypoints[0].Element(Rtz10 + "leg"));
        Assert.Equal("Orthodrome", (string)waypoints[1].Element(Rtz10 + "leg")!.Attribute("geometryType")!);
        Assert.Equal("Loxodrome", (string)waypoints[2].Element(Rtz10 + "leg")!.Attribute("geometryType")!);
    }

    [Fact]
    public async Task Non_rtz_point_and_mixed_geojson_keep_existing_csv_and_gpx_output()
    {
        var pointsGeoJson = GeoFixtures.Points(fx, "geojson");

        var pointsCsv = File.ReadAllText((await fx.ConvertOkAsync(pointsGeoJson, "csv")).Single()).TrimStart('\uFEFF');
        Assert.StartsWith("longitude,latitude,name,n\r\n10.5,20.25,A,1\r\n-5,40,B,2\r\n", pointsCsv);

        var pointsGpx = XDocument.Load((await fx.ConvertOkAsync(pointsGeoJson, "gpx")).Single());
        Assert.Empty(pointsGpx.Root!.Elements(Gpx11 + "rte"));
        var wpts = pointsGpx.Root.Elements(Gpx11 + "wpt").ToList();
        Assert.Equal(2, wpts.Count);
        Assert.Equal(["A", "B"], wpts.Select(w => w.Element(Gpx11 + "name")!.Value).ToArray());

        // A non-RTZ source with a route line and an explicit point still keeps WKT in CSV and both <rte> and <wpt> in GPX.
        const string mixed = """
            {"type":"FeatureCollection","features":[
              {"type":"Feature","properties":{"gpx_type":"route","name":"Track"},"geometry":{"type":"LineString","coordinates":[[1,2],[3,4]]}},
              {"type":"Feature","properties":{"name":"Mark"},"geometry":{"type":"Point","coordinates":[1,2]}}
            ]}
            """;
        var mixedPath = GeoFixtures.WriteText(fx, "mixed-non-rtz.geojson", mixed);

        var mixedCsv = File.ReadAllLines((await fx.ConvertOkAsync(mixedPath, "csv")).Single());
        Assert.Equal(3, mixedCsv.Length);
        Assert.StartsWith("wkt,", mixedCsv[0].TrimStart('\uFEFF'));

        var mixedGpx = XDocument.Load((await fx.ConvertOkAsync(mixedPath, "gpx")).Single());
        Assert.Single(mixedGpx.Root!.Elements(Gpx11 + "rte"));
        var mark = Assert.Single(mixedGpx.Root.Elements(Gpx11 + "wpt"));
        Assert.Equal("Mark", mark.Element(Gpx11 + "name")!.Value);
    }

    [Fact]
    public async Task Gpx_route_to_rtz_and_back_keeps_coordinates_route_name_and_waypoint_names()
    {
        const string gpx = """
            <?xml version="1.0" encoding="UTF-8"?>
            <gpx version="1.1" creator="OpenCPN" xmlns="http://www.topografix.com/GPX/1/1">
              <rte>
                <name>VERACRUZ TO ST PETERSBURG</name>
                <rtept lat="19.2001234" lon="-96.1309876"><name>DEPART</name></rtept>
                <rtept lat="25.75" lon="-80.19"><name>STRAITS</name></rtept>
                <rtept lat="59.93428" lon="30.335099"><name>ARRIVAL</name></rtept>
              </rte>
            </gpx>
            """;
        var gpxPath = GeoFixtures.WriteText(fx, "opencpn.gpx", gpx);

        var rtzPath = (await fx.ConvertOkAsync(gpxPath, "rtz")).Single();
        var doc = XDocument.Load(rtzPath);

        Assert.Equal(Rtz10 + "route", doc.Root!.Name);
        Assert.Equal("1.0", (string)doc.Root.Attribute("version")!);
        Assert.Equal("VERACRUZ TO ST PETERSBURG", (string)doc.Root.Element(Rtz10 + "routeInfo")!.Attribute("routeName")!);

        var waypoints = doc.Root.Element(Rtz10 + "waypoints")!.Elements(Rtz10 + "waypoint").ToList();
        Assert.Equal(3, waypoints.Count);
        Assert.Equal(["1", "2", "3"], waypoints.Select(w => (string)w.Attribute("id")!).ToArray());
        Assert.Equal(["DEPART", "STRAITS", "ARRIVAL"], waypoints.Select(w => (string)w.Attribute("name")!).ToArray());
        // Up to 6 decimals invariant.
        Assert.Equal("19.200123", (string)waypoints[0].Element(Rtz10 + "position")!.Attribute("lat")!);
        Assert.Equal("-96.130988", (string)waypoints[0].Element(Rtz10 + "position")!.Attribute("lon")!);

        // Read back through the engine.
        var roundTripped = await FeaturesAsync(rtzPath);
        Assert.Equal(4, roundTripped.Length);
        Assert.Equal("VERACRUZ TO ST PETERSBURG", Text(roundTripped[0], "name"));
        Assert.Equal<string?>(["DEPART", "STRAITS", "ARRIVAL"], roundTripped.Skip(1).Select(f => Text(f, "name")));
        Assert.Equal([-96.130988, 19.200123], GeoFixtures.Position(roundTripped[1].GetProperty("geometry")));
    }

    [Fact]
    public async Task Rtz_to_geojson_to_rtz_round_trip_keeps_radius_and_geometry_type()
    {
        var geojsonPath = (await fx.ConvertOkAsync(Rtz(SampleBody), "geojson")).Single();
        var rtzPath = (await fx.ConvertOkAsync(geojsonPath, "rtz")).Single();

        var doc = XDocument.Load(rtzPath);
        Assert.Equal("Mariel to Veracruz", (string)doc.Root!.Element(Rtz10 + "routeInfo")!.Attribute("routeName")!);
        var waypoints = doc.Root.Element(Rtz10 + "waypoints")!.Elements(Rtz10 + "waypoint").ToList();
        Assert.Equal(3, waypoints.Count);
        Assert.Equal(["MARIEL", "YUCATAN", "VERACRUZ"], waypoints.Select(w => (string)w.Attribute("name")!).ToArray());
        Assert.Equal(["0.8", "0.5", "0.5"], waypoints.Select(w => (string)w.Attribute("radius")!).ToArray());
        Assert.Null(waypoints[0].Element(Rtz10 + "leg"));
        Assert.Equal("Orthodrome", (string)waypoints[1].Element(Rtz10 + "leg")!.Attribute("geometryType")!);
        Assert.Equal("Loxodrome", (string)waypoints[2].Element(Rtz10 + "leg")!.Attribute("geometryType")!);
    }

    [Fact]
    public async Task Track_only_and_points_only_gpx_convert_to_rtz_and_route_wins_over_track()
    {
        const string trackOnly = """
            <gpx version="1.1" xmlns="http://www.topografix.com/GPX/1/1">
              <trk><name>Sea Trial</name><trkseg><trkpt lat="51.1" lon="1.2"/><trkpt lat="51.3" lon="1.5"/></trkseg></trk>
              <trk><name>Second Track</name><trkseg><trkpt lat="1" lon="2"/><trkpt lat="3" lon="4"/></trkseg></trk>
            </gpx>
            """;
        var trackRtz = XDocument.Load((await fx.ConvertOkAsync(GeoFixtures.WriteText(fx, "track.gpx", trackOnly), "rtz")).Single());
        Assert.Equal("Sea Trial", (string)trackRtz.Root!.Element(Rtz10 + "routeInfo")!.Attribute("routeName")!);
        var trackWpts = trackRtz.Root.Element(Rtz10 + "waypoints")!.Elements(Rtz10 + "waypoint").ToList();
        Assert.Equal(["51.1", "51.3"], trackWpts.Select(w => (string)w.Element(Rtz10 + "position")!.Attribute("lat")!).ToArray());

        const string pointsOnly = """
            <gpx version="1.1" xmlns="http://www.topografix.com/GPX/1/1">
              <wpt lat="40.5" lon="-3.7"><name>P1</name></wpt>
              <wpt lat="41.4" lon="2.17"><name>P2</name></wpt>
            </gpx>
            """;
        var pointsRtz = XDocument.Load((await fx.ConvertOkAsync(GeoFixtures.WriteText(fx, "ports.gpx", pointsOnly), "rtz")).Single());
        Assert.Equal("ports", (string)pointsRtz.Root!.Element(Rtz10 + "routeInfo")!.Attribute("routeName")!);
        var pointWpts = pointsRtz.Root.Element(Rtz10 + "waypoints")!.Elements(Rtz10 + "waypoint").ToList();
        Assert.Equal(["P1", "P2"], pointWpts.Select(w => (string)w.Attribute("name")!).ToArray());
        Assert.Equal(["40.5", "41.4"], pointWpts.Select(w => (string)w.Element(Rtz10 + "position")!.Attribute("lat")!).ToArray());

        // When both a track and a route exist, the first route wins even if the track appears earlier in the file.
        const string trackThenRoute = """
            <gpx version="1.1" xmlns="http://www.topografix.com/GPX/1/1">
              <trk><name>Ignored Track</name><trkseg><trkpt lat="1" lon="1"/><trkpt lat="2" lon="2"/></trkseg></trk>
              <rte><name>Winning Route</name><rtept lat="35.1" lon="129.0"><name>BUSAN</name></rtept><rtept lat="34.7" lon="135.5"><name>OSAKA</name></rtept></rte>
            </gpx>
            """;
        var mixedRtz = XDocument.Load((await fx.ConvertOkAsync(GeoFixtures.WriteText(fx, "mixed.gpx", trackThenRoute), "rtz")).Single());
        Assert.Equal("Winning Route", (string)mixedRtz.Root!.Element(Rtz10 + "routeInfo")!.Attribute("routeName")!);
        Assert.Equal(["BUSAN", "OSAKA"], mixedRtz.Root.Element(Rtz10 + "waypoints")!.Elements(Rtz10 + "waypoint").Select(w => (string)w.Attribute("name")!).ToArray());
    }

    [Theory]
    [InlineData("<rte><name>A</name><rtept lat='1' lon='2'><name>P</name></rtept><rtept lat='3' lon='4'/></rte>", false)]
    [InlineData("<wpt lat='1' lon='2'><name>P</name></wpt><wpt lat='3' lon='4'/>", false)]
    [InlineData("<rte><rtept lat='1' lon='2'/><rtept lat='3' lon='4'/></rte><rte><rtept lat='5' lon='6'/><rtept lat='7' lon='8'/></rte>", true)]
    [InlineData("<wpt lat='9' lon='9'><name>Buoy</name></wpt><rte><rtept lat='1' lon='2'/><rtept lat='3' lon='4'/></rte>", true)]
    [InlineData("<rte><rtept lat='1' lon='2'><ele>5</ele></rtept><rtept lat='3' lon='4'/></rte>", true)]
    [InlineData("<rte><desc>Coastal</desc><rtept lat='1' lon='2'/><rtept lat='3' lon='4'/></rte>", true)]
    [InlineData("<trk><trkseg><trkpt lat='1' lon='2'/><trkpt lat='3' lon='4'/></trkseg><trkseg><trkpt lat='5' lon='6'/><trkpt lat='7' lon='8'/></trkseg></trk>", true)]
    [InlineData("<wpt lat='1' lon='2'><desc>Pilot station</desc></wpt>", true)]
    public async Task Rtz_output_says_when_one_route_could_not_hold_everything(string body, bool noted)
    {
        var gpx = GeoFixtures.WriteText(fx, "plan.gpx", $"<gpx version='1.1' xmlns='http://www.topografix.com/GPX/1/1'>{body}</gpx>");
        var job = await fx.ConvertAsync(gpx, "rtz");
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(noted ? "notice.geo_rtz_one_route" : null, job.Files.Single().NoticeKey);
    }

    [Theory]
    [InlineData("geojson")]
    [InlineData("gpx")]
    [InlineData("csv")]
    public async Task A_route_that_comes_back_whole_has_no_notice(string through)
    {
        var between = (await fx.ConvertOkAsync(Rtz(SampleBody), through)).Single();
        var job = await fx.ConvertAsync(between, "rtz");
        Assert.Equal(JobState.Completed, job.State);
        Assert.Null(job.Files.Single().NoticeKey);
    }

    [Fact]
    public void Read_and_write_use_invariant_culture_under_comma_decimal_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var input = Rtz(SampleBody, name: "turkish.rtz");
            var dataset = RtzFormat.Read(input, CancellationToken.None);

            var output = Path.Combine(fx.NewFolder(), "out.rtz");
            RtzFormat.Write(dataset, output, CancellationToken.None);

            var text = File.ReadAllText(output);
            Assert.Contains("""lat="23.02" lon="-82.75""", text);
            Assert.Contains("""radius="0.8""", text);
            Assert.DoesNotContain("""lat="23,02""", text);
            Assert.DoesNotContain("""radius="0,8""", text);

            var reread = RtzFormat.Read(output, CancellationToken.None);
            Assert.Equal(4, reread.Features.Count);
            var firstPoint = Assert.IsType<GeoPoint>(reread.Features[1].Geometry);
            Assert.Equal((-82.75, 23.02), (firstPoint.Position.X, firstPoint.Position.Y));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    // ---- Refusals ----

    [Theory]
    [InlineData("""<gpx xmlns="http://www.topografix.com/GPX/1/1"/>""")]
    [InlineData("""<route version="1.0"><waypoints><waypoint id="1"><position lat="1" lon="2"/></waypoint></waypoints></route>""")]
    [InlineData("""<route version="1.0" xmlns="http://example.com/RTZ/1/0"><waypoints><waypoint id="1"><position lat="1" lon="2"/></waypoint></waypoints></route>""")]
    [InlineData("""<route version="2.0" xmlns="http://www.cirm.org/RTZ/2/0"><waypoints><waypoint id="1"><position lat="1" lon="2"/></waypoint></waypoints></route>""")]
    public async Task Wrong_root_or_namespace_is_refused(string xml)
    {
        var (key, _) = await fx.ConvertFailsAsync(GeoFixtures.WriteText(fx, "wrong.rtz", xml), "geojson");
        Assert.Equal("error.rtz_not_rtz", key);
    }

    [Theory]
    [InlineData("""<routeInfo routeName="Empty" /><waypoints />""")]
    [InlineData("""<routeInfo routeName="NoWaypoints" />""")]
    public async Task A_route_with_no_waypoints_is_refused(string body)
    {
        var (key, _) = await fx.ConvertFailsAsync(Rtz(body, name: "empty.rtz"), "geojson");
        Assert.Equal("error.geo_empty", key);
    }

    [Theory]
    [InlineData("""<waypoint id="1"><position lat="91" lon="0"/></waypoint>""")]
    [InlineData("""<waypoint id="1"><position lat="-91" lon="0"/></waypoint>""")]
    [InlineData("""<waypoint id="1"><position lat="0" lon="181"/></waypoint>""")]
    [InlineData("""<waypoint id="1"><position lat="NaN" lon="0"/></waypoint>""")]
    [InlineData("""<waypoint id="1"><position lat="Infinity" lon="0"/></waypoint>""")]
    [InlineData("""<waypoint id="1"><position lat="23,02" lon="-82,75"/></waypoint>""")]
    [InlineData("""<waypoint id="1" name="NoPos"/>""")]
    public async Task Invalid_or_out_of_range_coordinates_are_refused(string waypoint)
    {
        var input = Rtz($"<waypoints>{waypoint}</waypoints>", name: "bad.rtz");
        var (key, detail) = await fx.ConvertFailsAsync(input, "geojson");
        Assert.Equal("error.conversion_failed", key);
        Assert.NotEmpty(detail);
    }

    [Fact]
    public async Task A_dtd_with_an_external_entity_is_refused_without_reading_it()
    {
        var secret = GeoFixtures.WriteText(fx, "secret.txt", "TOP-SECRET");
        var xml = $"""<?xml version="1.0"?><!DOCTYPE route [<!ENTITY x SYSTEM "{new Uri(secret).AbsoluteUri}">]><route version="1.0" xmlns="{RtzFormat.Rtz10Namespace}"><routeInfo routeName="&x;"/><waypoints><waypoint id="1"><position lat="1" lon="2"/></waypoint></waypoints></route>""";

        var (key, detail) = await fx.ConvertFailsAsync(GeoFixtures.WriteText(fx, "dtd.rtz", xml), "geojson");

        Assert.Equal("error.conversion_failed", key);
        Assert.Contains("DTD", detail);
        Assert.DoesNotContain("TOP-SECRET", detail);
    }

    [Fact]
    public void Waypoint_and_byte_caps_refuse_excess_on_read_and_write()
    {
        var input = Rtz(SampleBody, name: "caps.rtz");
        var length = new FileInfo(input).Length;

        var dataset = RtzFormat.Read(input, CancellationToken.None, maxBytes: length, maxWaypoints: 3);
        Assert.Equal(4, dataset.Features.Count);

        var bytesRefused = Assert.Throws<ConversionRefusedException>(() => RtzFormat.Read(input, CancellationToken.None, maxBytes: length - 1));
        Assert.Equal(("error.rtz_too_large", "64 MB"), (bytesRefused.ErrorKey, bytesRefused.Detail));

        var readCap = Assert.Throws<ConversionRefusedException>(() => RtzFormat.Read(input, CancellationToken.None, maxWaypoints: 2));
        Assert.Equal(("error.rtz_too_large", "2"), (readCap.ErrorKey, readCap.Detail));

        // Track with more points than the waypoint cap is refused on write rather than silently thinned.
        var output = Path.Combine(fx.NewFolder(), "capped.rtz");
        var writeCap = Assert.Throws<ConversionRefusedException>(() => RtzFormat.Write(dataset, output, CancellationToken.None, maxWaypoints: 2));
        Assert.Equal(("error.rtz_too_large", "2"), (writeCap.ErrorKey, writeCap.Detail));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task Failed_or_refused_write_over_an_existing_file_leaves_it_intact()
    {
        var folder = fx.NewFolder();
        var existing = Path.Combine(folder, "keep.rtz");
        const string original = "existing route content";
        File.WriteAllText(existing, original);

        // 1. Direct writer refusal (exceeding waypoint cap) must not touch existing file or leave temp files.
        var dataset = RtzFormat.Read(Rtz(SampleBody), CancellationToken.None);
        Assert.Throws<ConversionRefusedException>(() => RtzFormat.Write(dataset, existing, CancellationToken.None, maxWaypoints: 2));
        Assert.Equal(original, File.ReadAllText(existing));
        Assert.Equal<string?>(["keep.rtz"], Directory.GetFiles(folder).Select(Path.GetFileName));

        // 2. End-to-end GeoConverter overwrite refusal (polygons-only GeoJSON -> RTZ) must also keep existing file intact.
        var polyPath = Path.Combine(folder, "keep.geojson");
        File.WriteAllText(polyPath, """{"type":"Polygon","coordinates":[[[0,0],[1,0],[1,1],[0,0]]]}""");
        var preset = new Preset { TargetFormat = "rtz", Output = { Conflict = ConflictPolicy.Overwrite } };
        var job = await fx.ConvertAsync([polyPath], preset);
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.geo_unsupported_shape", job.Files.Single().ErrorKey);
        Assert.Equal(original, File.ReadAllText(existing));
        Assert.Equal<string?>(["keep.geojson", "keep.rtz"], Directory.GetFiles(folder).Select(Path.GetFileName).Order());
    }
}
