// "Geotag from a track" (#2094): what Filee works out per photo from the dates ExifTool read and a GPX track:
// camera zone and clock error, photos that carry their own zone, replacing or keeping an existing position, and
// optionally correcting the dates into the local zone in the same step.

using Filee.Core.Presets;

namespace Filee.Core.Tests;

public class GeotagTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("filee-geotag-tests-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_folder, true); } catch (IOException) { }
    }

    private string Gpx(string xml)
    {
        var path = Path.Combine(_folder, Guid.NewGuid().ToString("N")[..8] + ".gpx");
        File.WriteAllText(path, xml);
        return path;
    }

    private static Dictionary<string, string> Fields(params (string Key, string Value)[] items) =>
        items.ToDictionary(i => i.Key, i => i.Value);

    private GpxTrack Track() => GpxTrack.Load(Gpx("""
        <?xml version="1.0"?><gpx version="1.1" xmlns="http://www.topografix.com/GPX/1/1"><trk><trkseg>
        <trkpt lat="35.0000" lon="135.0000"><time>2026-06-14T00:00:00Z</time></trkpt>
        <trkpt lat="35.0100" lon="135.0000"><time>2026-06-14T00:10:00Z</time></trkpt>
        </trkseg></trk></gpx>
        """));

    private static GeotagSettings Kyoto(double offsetMinutes = 0) => new()
    {
        CameraZone = TimeSpan.FromHours(2),
        TargetZone = TimeSpan.FromHours(9),
        ClockOffset = TimeSpan.FromSeconds(offsetMinutes * 60),
    };

    [Fact]
    public void A_camera_clock_in_another_zone_and_slightly_off_gets_the_matched_position()
    {
        // Camera still on Berlin time (+02:00), 2 min 5 s slow: 02:03:00 on the clock is 00:05:05 UTC, halfway
        // between the two track points at 35.0000 and 35.0100 (35.005083 N).
        var fields = Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 02:03:00"));
        var settings = Kyoto() with { ClockOffset = TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(5) };

        var plan = Geotag.Plan(fields, Track(), settings);

        Assert.Equal(GeotagSkip.None, plan.Skip);
        Assert.Equal(GeotagSkip.None, plan.PositionSkip);
        Assert.Equal(35.005083, plan.Position!.Value.Latitude, 6);
        Assert.Equal("35.005083", plan.Set["GPS:GPSLatitude"][0]);
        Assert.Equal("N", plan.Set["GPS:GPSLatitudeRef"][0]);
        Assert.Equal("135", plan.Set["GPS:GPSLongitude"][0]);
        Assert.Equal("E", plan.Set["GPS:GPSLongitudeRef"][0]);
        Assert.Equal("2026:06:14", plan.Set["GPS:GPSDateStamp"][0]);
        Assert.Equal("00:05:05", plan.Set["GPS:GPSTimeStamp"][0]);
        Assert.Equal("2026:06:14 02:03:00", plan.CameraTime!.Value.ExifText);
        Assert.Equal(TimeSpan.FromHours(9), plan.LocalTime!.Value.Zone);
        Assert.Equal("2026:06:14 09:05:05", plan.LocalTime.Value.ExifText);
    }

    [Fact]
    public void A_phone_photo_with_its_own_offset_ignores_the_camera_zone_and_clock_error()
    {
        // 09:05:00+09:00 = 00:05:00 UTC, on the track at 35.005 N even with a wild camera setting and clock error.
        var fields = Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 09:05:00"), ("ExifIFD:OffsetTimeOriginal", "+09:00"));
        var settings = new GeotagSettings
        {
            CameraZone = TimeSpan.FromHours(-5),
            TargetZone = TimeSpan.FromHours(9),
            ClockOffset = TimeSpan.FromHours(3),
        };

        var plan = Geotag.Plan(fields, Track(), settings);

        Assert.Equal(35.005, plan.Position!.Value.Latitude, 6);
        Assert.Equal("00:05:00", plan.Set["GPS:GPSTimeStamp"][0]);
    }

    [Fact]
    public void Correct_dates_uses_the_zone_difference_and_clock_error_and_writes_the_zone()
    {
        // Camera +02:00, 2 min 13 s slow, Kyoto +09:00: dates move by +7 h 2 min 13 s (G2 in #2094).
        var fields = Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05"),
            ("XMP-xmp:CreateDate", "2026:06:14 02:31:05+02:00"));
        var settings = Kyoto() with
        {
            ClockOffset = TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(13),
            CorrectDates = true,
            FileDates = true,
        };

        var plan = Geotag.Plan(fields, Track(), settings);

        Assert.Equal("2026:06:14 09:33:18", plan.Set["ExifIFD:DateTimeOriginal"][0]);
        Assert.Equal("2026:06:14 09:33:18+09:00", plan.Set["XMP-xmp:CreateDate"][0]);
        Assert.Equal("+09:00", plan.Set["ExifIFD:OffsetTimeOriginal"][0]);
        Assert.Equal(new DateTimeOffset(2026, 6, 14, 9, 33, 18, TimeSpan.FromHours(9)).UtcDateTime, plan.FileDate);
    }

    [Fact]
    public void Correct_dates_for_a_phone_photo_only_changes_its_zone()
    {
        var fields = Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 09:05:00"), ("ExifIFD:OffsetTimeOriginal", "+09:00"));
        var settings = Kyoto() with { TargetZone = TimeSpan.FromHours(10), CorrectDates = true };

        var plan = Geotag.Plan(fields, Track(), settings);

        Assert.Equal("35.005", plan.Set["GPS:GPSLatitude"][0]);
        Assert.Equal("2026:06:14 10:05:00", plan.Set["ExifIFD:DateTimeOriginal"][0]);
        Assert.Equal("+10:00", plan.Set["ExifIFD:OffsetTimeOriginal"][0]);
    }

    [Fact]
    public void A_photo_outside_the_track_gets_no_position_but_can_still_have_corrected_dates()
    {
        var fields = Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 11:00:00"));
        var settings = Kyoto() with { CorrectDates = true };

        var plan = Geotag.Plan(fields, Track(), settings);

        Assert.Equal(GeotagSkip.OutsideTrack, plan.PositionSkip);
        Assert.Null(plan.Position);
        Assert.False(plan.Set.ContainsKey("GPS:GPSLatitude"));
        Assert.True(plan.Changes);
        Assert.Equal("2026:06:14 18:00:00", plan.Set["ExifIFD:DateTimeOriginal"][0]);
    }

    [Fact]
    public void A_photo_with_a_position_keeps_it_unless_replace_positions_is_ticked()
    {
        var fields = Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 02:00:00"),
            ("GPS:GPSLatitude", "3.5"), ("GPS:GPSLatitudeRef", "N"));
        var settings = Kyoto() with { ClockOffset = TimeSpan.FromMinutes(5) };

        var keep = Geotag.Plan(fields, Track(), settings);
        Assert.Equal(GeotagSkip.HasPosition, keep.PositionSkip);
        Assert.False(keep.Changes);

        var replace = Geotag.Plan(fields, Track(), settings with { ReplacePositions = true });
        Assert.Equal(GeotagSkip.None, replace.PositionSkip);
        Assert.Equal("35.005", replace.Set["GPS:GPSLatitude"][0]);
    }

    [Fact]
    public void A_photo_without_a_date_or_with_an_out_of_range_date_is_left_alone()
    {
        var settings = Kyoto();
        Assert.Equal(GeotagSkip.NoDate, Geotag.Plan(Fields(), Track(), settings).Skip);
        Assert.Equal(GeotagSkip.NoTrack, Geotag.Plan(Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 02:35:05")), null, settings).PositionSkip);

        var far = Geotag.Plan(Fields(("ExifIFD:DateTimeOriginal", "0001:01:01 00:00:00")), Track(),
            settings with { CameraZone = TimeSpan.FromHours(9), ClockOffset = -TimeSpan.FromHours(1) });
        Assert.Equal(GeotagSkip.OutOfRange, far.Skip);
    }

    [Fact]
    public void Southern_and_western_coordinates_get_the_right_refs()
    {
        var track = GpxTrack.Load(Gpx("""
            <gpx><trk><trkseg>
            <trkpt lat="-33.8688" lon="-151.2093"><time>2026-06-14T00:00:00Z</time></trkpt>
            <trkpt lat="-33.8788" lon="-151.2193"><time>2026-06-14T00:10:00Z</time></trkpt>
            </trkseg></trk></gpx>
            """));
        var fields = Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 02:05:00"), ("ExifIFD:OffsetTimeOriginal", "+02:00"));

        var plan = Geotag.Plan(fields, track, Kyoto());

        Assert.Equal("33.8738", plan.Set["GPS:GPSLatitude"][0]);
        Assert.Equal("S", plan.Set["GPS:GPSLatitudeRef"][0]);
        Assert.Equal("151.2143", plan.Set["GPS:GPSLongitude"][0]);
        Assert.Equal("W", plan.Set["GPS:GPSLongitudeRef"][0]);
    }

    [Fact]
    public void Clock_offset_from_a_photo_compares_the_phone_time_with_the_camera_time()
    {
        var fields = Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 02:33:17"));

        var offset = Geotag.OffsetFromPhoto(fields, new DateTime(2026, 6, 14, 9, 35, 30));

        Assert.Equal(new TimeSpan(7, 2, 13), offset);
        Assert.Null(Geotag.OffsetFromPhoto(Fields(), new DateTime(2026, 6, 14, 9, 35, 30)));
    }

    [Fact]
    public void Camera_grouping_uses_make_and_model_without_repeating_the_make()
    {
        Assert.Equal(("NIKON CORPORATION", "NIKON Z 6"), Geotag.CameraOf(Fields(
            ("IFD0:Make", "NIKON CORPORATION"), ("IFD0:Model", "NIKON CORPORATION NIKON Z 6"))));
        Assert.Equal((null, null), Geotag.CameraOf(Fields()));
    }
}
