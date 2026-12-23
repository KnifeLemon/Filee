// "Shift dates" (#2094): Filee works out every new date itself, from the values ExifTool read, and ExifTool only writes
// them. A shift carries over midnight, month ends, years and leap days; sub-seconds and GPS dates are never touched; a
// zone is kept unless one is written; "time zone only" converts each date from the zone it says it is in; a date
// without a time follows the date taken when it is that day; what is no date is left alone.

using Filee.Core.Presets;

namespace Filee.Core.Tests;

public class DateShiftTests
{
    private static Dictionary<string, string> Fields(params (string Key, string Value)[] fields) =>
        fields.ToDictionary(f => f.Key, f => f.Value);

    private static DateShiftSettings MoveBy(TimeSpan amount, bool writeZone = false, string zone = "+00:00", bool dates = true, bool fileDates = false) => new()
    {
        Mode = DateShiftMode.MoveBy,
        Amount = amount,
        ShiftDates = dates,
        WriteZone = writeZone,
        Zone = DateShift.ParseZone(zone)!.Value,
        FileDates = fileDates,
    };

    private static string? Written(DateShiftPlan plan, string key) => plan.Set.TryGetValue(key, out var items) ? Assert.Single(items) : null;

    private static readonly TimeSpan Camera = new(7, 2, 13);

    [Fact]
    public void Move_by_moves_every_date_and_its_copies()
    {
        var fields = Fields(
            ("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05"),
            ("ExifIFD:CreateDate", "2026:06:14 02:31:05"),
            ("IFD0:ModifyDate", "2026:06:14 02:31:05"),
            ("XMP-exif:DateTimeOriginal", "2026:06:14 02:31:05"),
            ("XMP-exif:DateTimeDigitized", "2026:06:14 02:31:05"),
            ("XMP-xmp:CreateDate", "2026:06:14 02:31:05"),
            ("XMP-xmp:ModifyDate", "2026:06:14 02:31:05"),
            ("XMP-photoshop:DateCreated", "2026:06:14 02:31:05"),
            ("XMP-tiff:DateTime", "2026:06:14 02:31:05"),
            ("IFD0:Make", "NIKON CORPORATION"));

        var plan = DateShift.Plan(fields, MoveBy(Camera), Camera);

        Assert.Equal(DateShiftSkip.None, plan.Skip);
        Assert.Equal(9, plan.Set.Count);
        Assert.All(plan.Set.Values, items => Assert.Equal(["2026:06:14 09:33:18"], items));
        Assert.Equal(new DateTime(2026, 6, 14, 2, 31, 5), plan.Before!.Value.Clock);
        Assert.Equal(new DateTime(2026, 6, 14, 9, 33, 18), plan.After!.Value.Clock);
    }

    [Theory]
    [InlineData("2026:12:31 23:30:00", 1, "2027:01:01 00:30:00")]
    [InlineData("2028:02:28 23:30:00", 1, "2028:02:29 00:30:00")]
    [InlineData("2027:02:28 23:30:00", 1, "2027:03:01 00:30:00")]
    [InlineData("2026:03:01 00:30:00", -1, "2026:02:28 23:30:00")]
    [InlineData("2026:01:01 00:00:00", -1, "2025:12:31 23:00:00")]
    public void Shifts_carry_over_midnight_month_year_and_leap_day(string before, int hours, string after)
    {
        var plan = DateShift.Plan(Fields(("ExifIFD:DateTimeOriginal", before)), MoveBy(TimeSpan.FromHours(hours)), TimeSpan.FromHours(hours));

        Assert.Equal(after, Written(plan, "ExifIFD:DateTimeOriginal"));
    }

    [Fact]
    public void Sub_seconds_are_kept()
    {
        var fields = Fields(
            ("ExifIFD:DateTimeOriginal", "2026:06:14 23:59:59"),
            ("ExifIFD:SubSecTimeOriginal", "12"),
            ("XMP-exif:DateTimeOriginal", "2026:06:14 23:59:59.12+02:00"));

        var plan = DateShift.Plan(fields, MoveBy(TimeSpan.FromSeconds(1)), TimeSpan.FromSeconds(1));

        Assert.Equal("2026:06:15 00:00:00", Written(plan, "ExifIFD:DateTimeOriginal"));
        Assert.Equal("2026:06:15 00:00:00.12+02:00", Written(plan, "XMP-exif:DateTimeOriginal"));
        Assert.False(plan.Set.ContainsKey("ExifIFD:SubSecTimeOriginal"));

        // An EXIF date has no room for one (ExifTool drops it, and the copy would fail its check): its SubSec field
        // keeps it.
        var odd = DateShift.Plan(Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05.5"), ("IPTC:DateCreated", "2026:06:14"),
            ("IPTC:TimeCreated", "02:31:05.5+02:00")), MoveBy(TimeSpan.FromHours(1)), TimeSpan.FromHours(1));
        Assert.Equal("2026:06:14 03:31:05", Written(odd, "ExifIFD:DateTimeOriginal"));
        Assert.Equal("03:31:05+02:00", Written(odd, "IPTC:TimeCreated"));
    }

    [Fact]
    public void A_raw_files_second_date_taken_moves_with_the_first()
    {
        // A NEF holds the date taken in IFD0 too; its zone is in the one offset field both share.
        var fields = Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05"), ("IFD0:DateTimeOriginal", "2026:06:14 02:31:05"));
        var hour = TimeSpan.FromHours(1);

        var plan = DateShift.Plan(fields, MoveBy(hour) with { WriteZone = true, Zone = TimeSpan.FromHours(9) }, hour);

        Assert.Equal(["2026:06:14 03:31:05"], plan.Set["ExifIFD:DateTimeOriginal"]);
        Assert.Equal(["2026:06:14 03:31:05"], plan.Set["IFD0:DateTimeOriginal"]);
        Assert.Equal(["+09:00"], plan.Set["ExifIFD:OffsetTimeOriginal"]);
        Assert.Equal(DateShift.Fields.Distinct(), DateShift.Fields);
    }

    [Fact]
    public void Gps_dates_are_never_changed()
    {
        var fields = Fields(
            ("ExifIFD:DateTimeOriginal", "2026:06:14 23:30:00"),
            ("GPS:GPSDateStamp", "2026:06:14"),
            ("GPS:GPSTimeStamp", "21:30:00"));

        var plan = DateShift.Plan(fields, MoveBy(TimeSpan.FromHours(1), writeZone: true, zone: "+09:00"), TimeSpan.FromHours(1));

        Assert.DoesNotContain(plan.Set.Keys, key => key.StartsWith("GPS:", StringComparison.Ordinal));
    }

    [Fact]
    public void Move_by_keeps_the_zone_unless_one_is_written()
    {
        var fields = Fields(
            ("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05"),
            ("ExifIFD:OffsetTimeOriginal", "+02:00"),
            ("XMP-exif:DateTimeOriginal", "2026:06:14 02:31:05+02:00"),
            ("XMP-xmp:CreateDate", "2026:06:14 02:31:05"));

        var plan = DateShift.Plan(fields, MoveBy(Camera), Camera);

        Assert.Equal("2026:06:14 09:33:18+02:00", Written(plan, "XMP-exif:DateTimeOriginal"));
        Assert.Equal("2026:06:14 09:33:18", Written(plan, "XMP-xmp:CreateDate"));
        Assert.False(plan.Set.ContainsKey("ExifIFD:OffsetTimeOriginal"));
        Assert.Equal(TimeSpan.FromHours(2), plan.After!.Value.Zone);
    }

    [Fact]
    public void The_zone_is_written_beside_each_date()
    {
        var fields = Fields(
            ("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05"),
            ("ExifIFD:CreateDate", "2026:06:14 02:31:05"),
            ("XMP-exif:DateTimeOriginal", "2026:06:14 02:31:05+02:00"),
            ("XMP-xmp:CreateDate", "2026:06:14 02:31:05"),
            ("IPTC:DateCreated", "2026:06:14"),
            ("IPTC:TimeCreated", "02:31:05+02:00"));

        var plan = DateShift.Plan(fields, MoveBy(Camera, writeZone: true, zone: "+09:00"), Camera);

        Assert.Equal("+09:00", Written(plan, "ExifIFD:OffsetTimeOriginal"));
        Assert.Equal("+09:00", Written(plan, "ExifIFD:OffsetTimeDigitized"));
        // No ModifyDate, so no zone of its own.
        Assert.False(plan.Set.ContainsKey("ExifIFD:OffsetTime"));
        Assert.Equal("2026:06:14 09:33:18+09:00", Written(plan, "XMP-exif:DateTimeOriginal"));
        Assert.Equal("2026:06:14 09:33:18+09:00", Written(plan, "XMP-xmp:CreateDate"));
        Assert.Equal("09:33:18+09:00", Written(plan, "IPTC:TimeCreated"));
        Assert.Equal(TimeSpan.FromHours(9), plan.After!.Value.Zone);
    }

    [Fact]
    public void Time_zone_only_converts_each_date_from_its_own_zone()
    {
        var settings = new DateShiftSettings
        {
            Mode = DateShiftMode.ZoneOnly,
            FromZone = TimeSpan.FromHours(2),
            Zone = TimeSpan.FromHours(9),
        };
        var labelled = DateShift.Plan(Fields(
            ("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05"),
            ("ExifIFD:OffsetTimeOriginal", "+02:00")), settings, TimeSpan.Zero);
        var bare = DateShift.Plan(Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05")), settings, TimeSpan.Zero);
        var phone = DateShift.Plan(Fields(
            ("ExifIFD:DateTimeOriginal", "2026:06:14 09:31:05"),
            ("ExifIFD:OffsetTimeOriginal", "+09:00"),
            ("XMP-xmp:CreateDate", "2026:06:14 09:31:05+09:00")), settings, TimeSpan.Zero);
        // A date in UTC: two hours less would be wrong, it is seven earlier than Japan's nine.
        var utc = DateShift.Plan(Fields(("XMP-xmp:CreateDate", "2026:06:14 00:31:05Z")), settings, TimeSpan.Zero);

        Assert.Equal("2026:06:14 09:31:05", Written(labelled, "ExifIFD:DateTimeOriginal"));
        Assert.Equal("+09:00", Written(labelled, "ExifIFD:OffsetTimeOriginal"));
        Assert.Equal("2026:06:14 09:31:05", Written(bare, "ExifIFD:DateTimeOriginal"));
        Assert.Equal("+09:00", Written(bare, "ExifIFD:OffsetTimeOriginal"));
        Assert.Empty(phone.Set);
        Assert.Equal("2026:06:14 09:31:05+09:00", Written(utc, "XMP-xmp:CreateDate"));
    }

    [Fact]
    public void Time_zone_only_keeps_a_photos_copies_of_one_date_together()
    {
        // A copy without a zone of its own is in its EXIF date's zone, and an EXIF date without an offset in its copy's:
        // the Nikon RAW sample's XMP CreateDate has none, an older camera's EXIF dates with Lightroom's XMP the reverse.
        var settings = new DateShiftSettings { Mode = DateShiftMode.ZoneOnly, FromZone = TimeSpan.FromHours(1), Zone = TimeSpan.FromHours(9) };
        var nikon = DateShift.Plan(Fields(
            ("ExifIFD:DateTimeOriginal", "2020:11:14 09:34:23"), ("ExifIFD:OffsetTimeOriginal", "-06:00"),
            ("ExifIFD:CreateDate", "2020:11:14 09:34:23"), ("ExifIFD:OffsetTimeDigitized", "-06:00"),
            ("XMP-xmp:CreateDate", "2020:11:14 09:34:23.53"), ("XMP-exif:DateTimeOriginal", "2020:11:14 09:34:23")), settings, TimeSpan.Zero);
        var lightroom = DateShift.Plan(Fields(
            ("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05"), ("XMP-exif:DateTimeOriginal", "2026:06:14 02:31:05+02:00"),
            ("IFD0:ModifyDate", "2026:06:14 02:31:05"), ("XMP-xmp:ModifyDate", "2026:06:14 02:31:05+02:00")), settings, TimeSpan.Zero);

        Assert.Equal("2020:11:15 00:34:23", Written(nikon, "ExifIFD:CreateDate"));
        Assert.Equal("2020:11:15 00:34:23.53+09:00", Written(nikon, "XMP-xmp:CreateDate"));
        Assert.Equal("2020:11:15 00:34:23+09:00", Written(nikon, "XMP-exif:DateTimeOriginal"));
        Assert.Equal("2026:06:14 09:31:05", Written(lightroom, "ExifIFD:DateTimeOriginal"));
        Assert.Equal("2026:06:14 09:31:05+09:00", Written(lightroom, "XMP-exif:DateTimeOriginal"));
        Assert.Equal("2026:06:14 09:31:05", Written(lightroom, "IFD0:ModifyDate"));
        Assert.Equal("2026:06:14 09:31:05+09:00", Written(lightroom, "XMP-xmp:ModifyDate"));
    }

    [Theory]
    [InlineData("+00:00", "+05:45", "2026:06:14 08:16:05")]
    [InlineData("+00:00", "-03:30", "2026:06:13 23:01:05")]
    [InlineData("-12:00", "+14:00", "2026:06:15 04:31:05")]
    public void Zones_with_minutes_and_the_extremes(string from, string to, string after)
    {
        var settings = new DateShiftSettings
        {
            Mode = DateShiftMode.ZoneOnly,
            FromZone = DateShift.ParseZone(from)!.Value,
            Zone = DateShift.ParseZone(to)!.Value,
        };

        var plan = DateShift.Plan(Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05")), settings, TimeSpan.Zero);

        Assert.Equal(after, Written(plan, "ExifIFD:DateTimeOriginal"));
        Assert.Equal(to, Written(plan, "ExifIFD:OffsetTimeOriginal"));
    }

    [Fact]
    public void Every_zone_offered_is_one_in_use_and_reads_back()
    {
        Assert.Contains(TimeSpan.FromHours(-12), DateShift.Zones);
        Assert.Contains(TimeSpan.FromHours(14), DateShift.Zones);
        Assert.Contains(new TimeSpan(5, 45, 0), DateShift.Zones);
        Assert.Contains(-new TimeSpan(3, 30, 0), DateShift.Zones);
        // Newfoundland's and the Chathams' summer time, Venezuela's until 2016 and North Korea's until 2018.
        Assert.Contains(-new TimeSpan(2, 30, 0), DateShift.Zones);
        Assert.Contains(new TimeSpan(13, 45, 0), DateShift.Zones);
        Assert.Contains(-new TimeSpan(4, 30, 0), DateShift.Zones);
        Assert.Contains(new TimeSpan(8, 30, 0), DateShift.Zones);
        Assert.All(DateShift.Zones, zone => Assert.Equal(zone, DateShift.ParseZone(DateShift.ZoneText(zone))));
        Assert.Equal("-03:30", DateShift.ZoneText(-new TimeSpan(3, 30, 0)));
        Assert.Null(DateShift.ParseZone("+15:00"));
        Assert.Null(DateShift.ParseZone("Berlin"));
    }

    [Fact]
    public void First_photo_time_moves_the_others_by_the_same_amount()
    {
        var photos = new[]
        {
            Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 05:40:51")),
            Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05")),
            Fields(("ExifIFD:DateTimeOriginal", "2026:06:15 23:20:00")),
        };
        var settings = new DateShiftSettings { Mode = DateShiftMode.FirstPhoto, FirstPhotoTime = new DateTime(2026, 6, 14, 9, 33, 18) };

        var amount = DateShift.AmountFor(settings, [.. photos.Select(DateShift.TakenOf)]);
        var after = photos.Select(p => Written(DateShift.Plan(p, settings, amount), "ExifIFD:DateTimeOriginal")).ToList();

        Assert.Equal(Camera, amount);
        Assert.Equal(["2026:06:14 12:43:04", "2026:06:14 09:33:18", "2026:06:16 06:22:13"], after);
    }

    [Fact]
    public void First_photo_is_the_earliest_with_a_date()
    {
        var takens = new[]
        {
            DateShift.TakenOf(Fields(("IFD0:Make", "Canon"))),
            DateShift.TakenOf(Fields(("ExifIFD:DateTimeOriginal", "0000:00:00 00:00:00"))),
            DateShift.TakenOf(Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 10:00:00"))),
            DateShift.TakenOf(Fields(("XMP-xmp:CreateDate", "2026:06:14 08:00:00+02:00"))),
        };

        Assert.Equal(3, DateShift.FirstOf(takens));
        Assert.Null(DateShift.FirstOf(takens[..2]));
    }

    [Fact]
    public void The_date_taken_says_the_zone_the_photo_gives_it()
    {
        // An EXIF date's zone is in its offset field; an XMP date's is in itself. A date that says none is in its moment's
        // zone (the first copy that says one), else in the date taken's.
        Assert.Equal(TimeSpan.FromHours(9), DateShift.TakenOf(Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 10:00:00"),
            ("ExifIFD:OffsetTimeOriginal", "+09:00")))!.Value.Zone);
        Assert.Equal(TimeSpan.FromMinutes(-210), DateShift.TakenOf(Fields(("ExifIFD:CreateDate", "2026:06:14 10:00:00"),
            ("ExifIFD:OffsetTimeDigitized", "-03:30"), ("ExifIFD:OffsetTimeOriginal", "+09:00")))!.Value.Zone);
        Assert.Equal(TimeSpan.FromHours(2), DateShift.TakenOf(Fields(("XMP-xmp:CreateDate", "2026:06:14 08:00:00+02:00"),
            ("ExifIFD:OffsetTimeOriginal", "+09:00")))!.Value.Zone);
        Assert.Null(DateShift.TakenOf(Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 10:00:00")))!.Value.Zone);
        Assert.Equal(TimeSpan.FromHours(9), DateShift.TakenOf(Fields(("XMP-xmp:CreateDate", "2026:06:14 08:00:00"),
            ("ExifIFD:OffsetTimeOriginal", "+09:00")))!.Value.Zone);
        Assert.Null(DateShift.TakenOf(Fields(("XMP-xmp:CreateDate", "2026:06:14 08:00:00")))!.Value.Zone);
    }

    [Fact]
    public void A_date_without_a_time_follows_the_date_taken_when_it_is_that_day()
    {
        var fields = Fields(
            ("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05"),
            ("XMP-photoshop:DateCreated", "2026:06:14"),
            ("IPTC:DateCreated", "2026:06:14"));
        var elsewhere = Fields(
            ("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05"),
            ("XMP-photoshop:DateCreated", "2026:05:01"));

        var plan = DateShift.Plan(fields, MoveBy(TimeSpan.FromHours(22)), TimeSpan.FromHours(22));
        var other = DateShift.Plan(elsewhere, MoveBy(TimeSpan.FromHours(22)), TimeSpan.FromHours(22));

        Assert.Equal("2026:06:15", Written(plan, "XMP-photoshop:DateCreated"));
        Assert.Equal("2026:06:15", Written(plan, "IPTC:DateCreated"));
        Assert.False(other.Set.ContainsKey("XMP-photoshop:DateCreated"));
    }

    [Fact]
    public void Iptc_date_and_time_move_as_one()
    {
        var fields = Fields(("IPTC:DateCreated", "2026:06:15"), ("IPTC:TimeCreated", "23:20:00+02:00"));

        var plan = DateShift.Plan(fields, MoveBy(TimeSpan.FromHours(7)), TimeSpan.FromHours(7));

        Assert.Equal("2026:06:16", Written(plan, "IPTC:DateCreated"));
        Assert.Equal("06:20:00+02:00", Written(plan, "IPTC:TimeCreated"));
        Assert.Equal(new DateTime(2026, 6, 16, 6, 20, 0), plan.After!.Value.Clock);
    }

    [Fact]
    public void Iptc_digital_creation_date_and_time_move_as_one()
    {
        // ExifTool's MWG.jpg sample has them: the IPTC copy of "Digitised".
        var fields = Fields(("IPTC:DigitalCreationDate", "2002:02:02"), ("IPTC:DigitalCreationTime", "22:22:22+02:00"));

        var plan = DateShift.Plan(fields, MoveBy(TimeSpan.FromHours(7)), TimeSpan.FromHours(7));

        Assert.Equal("2002:02:03", Written(plan, "IPTC:DigitalCreationDate"));
        Assert.Equal("05:22:22+02:00", Written(plan, "IPTC:DigitalCreationTime"));
    }

    [Fact]
    public void An_iptc_time_without_a_zone_keeps_the_one_it_is_in()
    {
        // IPTC keeps a zone with every time, and ExifTool fills one left out with the computer's: the time takes its
        // photo's (its EXIF date's offset), else the computer's, never UTC it never said.
        var taken = DateShift.Plan(Fields(("ExifIFD:DateTimeOriginal", "2026:06:15 23:20:00"), ("ExifIFD:OffsetTimeOriginal", "+09:00"),
            ("IPTC:DateCreated", "2026:06:15"), ("IPTC:TimeCreated", "23:20:00")), MoveBy(TimeSpan.FromHours(1)), TimeSpan.FromHours(1));
        var alone = DateShift.Plan(Fields(("IPTC:DateCreated", "2026:06:15"), ("IPTC:TimeCreated", "23:20:00")),
            MoveBy(TimeSpan.FromHours(1)), TimeSpan.FromHours(1));

        Assert.Equal("00:20:00+09:00", Written(taken, "IPTC:TimeCreated"));
        var local = new DateTime(2026, 6, 16, 0, 20, 0);
        Assert.Equal("00:20:00" + DateShift.ZoneText(TimeZoneInfo.Local.GetUtcOffset(local)), Written(alone, "IPTC:TimeCreated"));
    }

    [Fact]
    public void Values_that_are_not_dates_are_left_alone()
    {
        var fields = Fields(
            ("ExifIFD:DateTimeOriginal", "0000:00:00 00:00:00"),
            ("ExifIFD:CreateDate", "    :  :     :  :  "),
            ("IFD0:ModifyDate", "soon"),
            ("XMP-xmp:CreateDate", "2026:06:14 02:31:05"));

        var plan = DateShift.Plan(fields, MoveBy(TimeSpan.FromHours(1)), TimeSpan.FromHours(1));

        Assert.Equal(["XMP-xmp:CreateDate"], plan.Set.Keys);
    }

    [Fact]
    public void A_photo_without_dates_is_skipped()
    {
        var plan = DateShift.Plan(Fields(("IFD0:Make", "Canon"), ("ExifIFD:DateTimeOriginal", "0000:00:00 00:00:00")),
            MoveBy(TimeSpan.FromHours(1)), TimeSpan.FromHours(1));

        Assert.Equal(DateShiftSkip.NoDate, plan.Skip);
        Assert.Empty(plan.Set);
        Assert.Null(plan.Before);
    }

    [Theory]
    [InlineData("9999:12:31 23:00:00", 2)]
    [InlineData("0001:01:01 01:00:00", -2)]
    public void A_shift_past_the_calendar_is_refused(string before, int hours)
    {
        var plan = DateShift.Plan(Fields(("ExifIFD:DateTimeOriginal", before), ("XMP-xmp:CreateDate", "2026:06:14 02:31:05")),
            MoveBy(TimeSpan.FromHours(hours)), TimeSpan.FromHours(hours));

        Assert.Equal(DateShiftSkip.OutOfRange, plan.Skip);
        Assert.Empty(plan.Set);
    }

    [Fact]
    public void With_dates_off_only_the_zone_is_written()
    {
        var fields = Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 09:31:05"), ("XMP-xmp:CreateDate", "2026:06:14 09:31:05"));

        var plan = DateShift.Plan(fields, MoveBy(TimeSpan.FromHours(1), writeZone: true, zone: "+09:00", dates: false), TimeSpan.FromHours(1));

        Assert.False(plan.Set.ContainsKey("ExifIFD:DateTimeOriginal"));
        Assert.Equal("+09:00", Written(plan, "ExifIFD:OffsetTimeOriginal"));
        Assert.Equal("2026:06:14 09:31:05+09:00", Written(plan, "XMP-xmp:CreateDate"));
    }

    [Fact]
    public void Nothing_changes_with_no_amount_and_no_zone()
    {
        var plan = DateShift.Plan(Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 09:31:05")), MoveBy(TimeSpan.Zero), TimeSpan.Zero);

        Assert.Equal(DateShiftSkip.None, plan.Skip);
        Assert.Empty(plan.Set);
        Assert.False(plan.Changes);
    }

    [Fact]
    public void The_disk_date_is_the_new_date_taken()
    {
        var zoned = DateShift.Plan(Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05")),
            MoveBy(Camera, writeZone: true, zone: "+09:00", fileDates: true), Camera);
        var own = DateShift.Plan(Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05"), ("ExifIFD:OffsetTimeOriginal", "+02:00")),
            MoveBy(Camera, fileDates: true), Camera);
        var bare = DateShift.Plan(Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05")), MoveBy(Camera, fileDates: true), Camera);
        var off = DateShift.Plan(Fields(("ExifIFD:DateTimeOriginal", "2026:06:14 02:31:05")), MoveBy(Camera), Camera);

        Assert.Equal(new DateTime(2026, 6, 14, 0, 33, 18, DateTimeKind.Utc), zoned.FileDate);
        Assert.Equal(new DateTime(2026, 6, 14, 7, 33, 18, DateTimeKind.Utc), own.FileDate);
        var local = new DateTime(2026, 6, 14, 9, 33, 18);
        Assert.Equal(new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).UtcDateTime, bare.FileDate);
        Assert.Equal(DateTimeKind.Utc, bare.FileDate!.Value.Kind);
        Assert.Null(off.FileDate);
    }

    [Fact]
    public void A_disk_date_at_the_calendars_ends_is_not_set_and_the_photo_still_shifts()
    {
        var settings = new DateShiftSettings { Mode = DateShiftMode.MoveBy, Amount = TimeSpan.FromMinutes(10), FileDates = true };
        foreach (var (date, zone) in new[] { ("0001:01:01 00:30:00", "+02:00"), ("9999:12:31 23:40:00", "-05:00") })
        {
            var plan = DateShift.Plan(Fields(("ExifIFD:DateTimeOriginal", date), ("ExifIFD:OffsetTimeOriginal", zone)), settings, settings.Amount);

            Assert.Equal(DateShiftSkip.None, plan.Skip);
            Assert.True(plan.Changes);
            Assert.Null(plan.FileDate);
        }
    }

    [Fact]
    public void A_disk_date_before_1601_is_not_set()
    {
        // Windows keeps no file date before 1601 (macOS would turn it into 1677): the photo's dates are still written.
        var plan = DateShift.Plan(Fields(("ExifIFD:DateTimeOriginal", "1500:06:14 02:31:05")), MoveBy(TimeSpan.FromHours(1), fileDates: true),
            TimeSpan.FromHours(1));

        Assert.True(plan.Changes);
        Assert.Null(plan.FileDate);
    }

    [Theory]
    [InlineData("2026:06:14 02:31:05", true)]
    [InlineData("2026:06:14 02:31:05.12+02:00", true)]
    [InlineData("2026:06:14 02:31:05Z", true)]
    [InlineData("2026:06:14 02:31+02:00", true)]
    [InlineData("2026:06:14", true)]
    [InlineData("2026:02:30 02:31:05", false)]
    [InlineData("2026:06:14 24:00:00", false)]
    [InlineData("2026:06:14 23:59:60", false)]
    [InlineData("2026-06-14T02:31:05", false)]
    [InlineData("", false)]
    // Other digits, as a photo could carry them: no date, never an error.
    [InlineData("٢٠٢٦:٠٦:١٤ ٠٢:٣١:٠٥", false)]
    [InlineData("2026:06:14 02:31:05.١٢", false)]
    public void Only_dates_as_ExifTool_prints_them_are_read(string text, bool isDate)
    {
        Assert.Equal(isDate, DateValue.TryParse(text, out _));
    }

    [Fact]
    public void Dates_compare_as_dates()
    {
        Assert.True(DateValue.SameAs("2026:06:14 00:31:05Z", "2026:06:14 00:31:05+00:00"));
        Assert.True(DateValue.SameAs("2026:06:14 09:33", "2026:06:14 09:33:00"));
        Assert.False(DateValue.SameAs("2026:06:14 09:33:18", "2026:06:14 09:33:19"));
        Assert.False(DateValue.SameAs("2026:06:14 09:33:18.12", "2026:06:14 09:33:18.13"));
        Assert.False(DateValue.SameAs("2026:06:14 09:33:18+09:00", "2026:06:14 09:33:18+02:00"));
    }
}
