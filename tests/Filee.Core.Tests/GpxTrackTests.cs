// The GPX track reader and the time-to-position match used by "Geotag from a track" (#2094): real shapes of GPX
// 1.0 / 1.1 tracks, interpolation, segment gaps, the adjustable time limit, and malformed, truncated, huge or
// out-of-the-Earth input refused with a clear reason.

using Filee.Core.Presets;

namespace Filee.Core.Tests;

public class GpxTrackTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("filee-gpx-tests-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private string Write(string body, string version = "1.1", string ns = "http://www.topografix.com/GPX/1/1") =>
        Save($"<?xml version=\"1.0\"?><gpx version=\"{version}\" creator=\"test\" {(ns.Length == 0 ? "" : $"xmlns=\"{ns}\"")}>{body}</gpx>");

    private string Save(string text)
    {
        var path = Path.Combine(_folder, Guid.NewGuid().ToString("N")[..8] + ".gpx");
        File.WriteAllText(path, text);
        return path;
    }

    private static string Pt(string lat, string lon, string time) =>
        $"""<trkpt lat="{lat}" lon="{lon}"><time>{time}</time></trkpt>""";

    private static string Seg(params string[] points) => $"<trkseg>{string.Concat(points)}</trkseg>";

    [Fact]
    public void Times_and_coordinates_of_a_gpx_11_track_are_read_with_their_bounds()
    {
        var path = Write($"<trk><name>Walk</name>{Seg(
            Pt("35.0", "135.0", "2026-06-14T00:00:00Z"),
            Pt("35.01", "135.02", "2026-06-14T00:10:00+00:00"),
            Pt("-33.8688", "151.2093", "2026-06-14T00:20:30Z"))}</trk>");

        var track = GpxTrack.Load(path);

        Assert.Equal(3, track.PointCount);
        Assert.Single(track.Segments);
        Assert.Equal(new DateTime(2026, 6, 14, 0, 0, 0, DateTimeKind.Utc), track.FirstUtc);
        Assert.Equal(new DateTime(2026, 6, 14, 0, 20, 30, DateTimeKind.Utc), track.LastUtc);
        Assert.Equal((135.0, -33.8688, 151.2093, 35.01), track.Bounds);
        Assert.Equal(35.0, track.Segments[0][0].Latitude);
        Assert.Equal(151.2093, track.Segments[0][2].Longitude);
    }

    [Theory]
    [InlineData("1.0", "http://www.topografix.com/GPX/1/0")]
    [InlineData("1.1", "")]
    public void Gpx_10_and_namespace_free_files_work_too(string version, string ns)
    {
        var path = Write(Seg(Pt("10.5", "-20.25", "2026-06-14T12:00:00Z"), Pt("10.6", "-20.3", "2026-06-14T12:05:00Z")),
            version, ns);

        var track = GpxTrack.Load(path);

        Assert.Equal(2, track.PointCount);
        Assert.Equal(10.5, track.Match(new DateTime(2026, 6, 14, 12, 0, 0, DateTimeKind.Utc), TimeSpan.FromMinutes(5))!.Value.Latitude);
    }

    [Fact]
    public void Routes_and_waypoints_with_times_are_track_points()
    {
        var path = Write("""
            <wpt lat="1" lon="2"><time>2026-06-14T10:00:00Z</time></wpt>
            <rte><rtept lat="3" lon="4"><time>2026-06-14T10:01:00Z</time></rtept>
            <rtept lat="5" lon="6"><time>2026-06-14T10:02:00Z</time></rtept></rte>
            """);

        var track = GpxTrack.Load(path);

        Assert.Equal(3, track.PointCount);
        Assert.Equal((2.0, 1.0, 6.0, 5.0), track.Bounds);
    }

    [Fact]
    public void A_photo_is_placed_on_the_line_between_the_points_around_its_moment()
    {
        var path = Write(Seg(
            Pt("35", "135", "2026-06-14T00:00:00Z"),
            Pt("35.01", "135", "2026-06-14T00:10:00Z")));
        var track = GpxTrack.Load(path);
        var moment = new DateTime(2026, 6, 14, 0, 5, 0, DateTimeKind.Utc);

        var point = track.Match(moment, GpxTrack.MaxPhotoGap);

        Assert.NotNull(point);
        Assert.Equal(35.005, point.Value.Latitude, 8);
        Assert.Equal(135.0, point.Value.Longitude, 8);
    }

    [Fact]
    public void A_photo_near_a_segment_end_uses_that_end_and_never_a_line_across_a_gap()
    {
        var path = Write("<trk>" + Seg(
            Pt("35", "135", "2026-06-14T00:00:00Z"),
            Pt("35.01", "135", "2026-06-14T00:10:00Z"))
        + Seg(
            Pt("36", "136", "2026-06-14T01:00:00Z"),
            Pt("36.01", "136", "2026-06-14T01:10:00Z"))
        + "</trk>");
        var track = GpxTrack.Load(path);
        Assert.Equal(2, track.Segments.Count);

        // 25 min before 01:00, 25 min after 00:10: nearest end of the second segment, not half of 35.01 + 36.
        var inGap = track.Match(new DateTime(2026, 6, 14, 0, 35, 0, DateTimeKind.Utc), GpxTrack.MaxPhotoGap);
        Assert.Equal(36.0, inGap!.Value.Latitude, 8);
        Assert.Equal(136.0, inGap.Value.Longitude, 8);

        // Past the last point but within the limit: clamped to the last point.
        var after = track.Match(new DateTime(2026, 6, 14, 1, 20, 0, DateTimeKind.Utc), GpxTrack.MaxPhotoGap);
        Assert.Equal(36.01, after!.Value.Latitude, 8);
    }

    [Fact]
    public void A_long_pause_inside_one_segment_also_breaks_the_line()
    {
        var path = Write(Seg(
            Pt("35", "135", "2026-06-14T00:00:00Z"),
            Pt("35.01", "135", "2026-06-14T00:10:00Z"),
            Pt("36", "136", "2026-06-14T02:00:00Z"),
            Pt("36.01", "136", "2026-06-14T02:10:00Z")));
        var track = GpxTrack.Load(path);

        Assert.Equal(2, track.Segments.Count);
        Assert.Equal(35.01, track.Match(new DateTime(2026, 6, 14, 0, 20, 0, DateTimeKind.Utc), GpxTrack.MaxPhotoGap)!.Value.Latitude, 8);
        Assert.Null(track.Match(new DateTime(2026, 6, 14, 1, 5, 0, DateTimeKind.Utc), GpxTrack.MaxPhotoGap));
    }

    [Fact]
    public void Photos_farther_than_the_limit_get_no_position_and_the_limit_is_adjustable()
    {
        var path = Write(Seg(
            Pt("35", "135", "2026-06-14T00:00:00Z"),
            Pt("35", "135", "2026-06-14T00:10:00Z")));
        var track = GpxTrack.Load(path);
        var moment = new DateTime(2026, 6, 14, 0, 45, 0, DateTimeKind.Utc);

        Assert.Null(track.Match(moment, GpxTrack.MaxPhotoGap));
        Assert.Equal(35.0, track.Match(moment, TimeSpan.FromHours(1))!.Value.Latitude, 8);
    }

    [Fact]
    public void Out_of_order_and_duplicate_times_do_not_make_a_backwards_line()
    {
        var path = Write(Seg(
            Pt("35.02", "135.02", "2026-06-14T00:20:00Z"),
            Pt("35.00", "135.00", "2026-06-14T00:00:00Z"),
            Pt("35.01", "135.01", "2026-06-14T00:10:00Z"),
            Pt("39.99", "139.99", "2026-06-14T00:10:00Z")));
        var track = GpxTrack.Load(path);

        Assert.Equal(2, track.Segments.Count);
        Assert.Equal(35.005, track.Match(new DateTime(2026, 6, 14, 0, 5, 0, DateTimeKind.Utc), GpxTrack.MaxPhotoGap)!.Value.Latitude, 8);
    }

    [Theory]
    [InlineData("<not-gpx></not-gpx>", "not GPX")]
    [InlineData("<gpx xmlns=\"http://www.topografix.com/GPX/1/1\"><trk><trkseg>", "well-formed")]
    [InlineData("<gpx xmlns=\"http://www.topografix.com/GPX/1/1\"><trk><trkseg><trkpt lat=\"35\" lon=\"135\"><time>2026-06-14T00:00:00Z</time></trkpt></trkseg>", "well-formed")]
    [InlineData("<gpx><trk><trkseg><trkpt lat=\"95\" lon=\"135\"><time>2026-06-14T00:00:00Z</time></trkpt></trkseg></trk></gpx>", "outside the Earth")]
    [InlineData("<gpx><trk><trkseg><trkpt lat=\"35\" lon=\"200\"><time>2026-06-14T00:00:00Z</time></trkpt></trkseg></trk></gpx>", "outside the Earth")]
    [InlineData("<gpx><trk><trkseg><trkpt lat=\"NaN\" lon=\"135\"><time>2026-06-14T00:00:00Z</time></trkpt></trkseg></trk></gpx>", "no valid latitude")]
    [InlineData("<gpx><trk><trkseg><trkpt lat=\"35\"><time>2026-06-14T00:00:00Z</time></trkpt></trkseg></trk></gpx>", "no valid latitude")]
    [InlineData("<gpx><trk><trkseg><trkpt lat=\"35\" lon=\"135\"><time>yesterday</time></trkpt></trkseg></trk></gpx>", "invalid time")]
    [InlineData("<gpx><trk><trkseg><trkpt lat=\"35\" lon=\"135\"><time>2026-06-14T00:00:00</time></trkpt></trkseg></trk></gpx>", "invalid time")]
    [InlineData("<!DOCTYPE gpx [<!ENTITY x \"boom\">]><gpx>&x;</gpx>", "well-formed")]
    public void Malformed_or_invalid_gpx_is_refused_with_a_reason(string xml, string reason)
    {
        var path = Save(xml);

        var ex = Assert.Throws<InvalidDataException>(() => GpxTrack.Load(path));

        Assert.Contains(reason, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_huge_or_missing_file_is_refused()
    {
        var path = Save("<gpx><trk><trkseg>" + Pt("35", "135", "2026-06-14T00:00:00Z") + "</trkseg></trk></gpx>");

        Assert.Throws<InvalidDataException>(() => GpxTrack.Load(path, maxBytes: 10));
        Assert.Throws<FileNotFoundException>(() => GpxTrack.Load(path + ".missing"));
    }

    [Fact]
    public void A_track_with_more_than_the_point_limit_is_refused()
    {
        var body = Seg(Enumerable.Range(0, 12).Select(i => Pt("35", "135", $"2026-06-14T00:{i:00}:00Z")).ToArray());
        var path = Write(body);

        Assert.Throws<InvalidDataException>(() => GpxTrack.Load(path, maxPoints: 10));
    }
}
