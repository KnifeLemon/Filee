// "Shift dates" (#2094): the new dates of a photo, worked out by Filee from the values ExifTool read, for ExifTool to
// write as they are. Not ExifTool's own shift ("-time:all+="): it counts sub-seconds as a number (12 becomes 13), moves
// a date-only GPS date by a whole day for an hour, and a date and a time kept apart never carry over midnight. Here a
// whole date moves as one, a sub-second stays as it is, and GPS dates (UTC from the receiver), maker notes and video
// dates are never touched.

using System.Globalization;
using System.Text.RegularExpressions;

namespace Filee.Core.Presets;

/// <summary>How the dates are shifted.</summary>
public enum DateShiftMode
{
    /// <summary>Every date moves by <see cref="DateShiftSettings.Amount"/>.</summary>
    MoveBy,

    /// <summary>
    /// The first photo (the earliest date taken) gets <see cref="DateShiftSettings.FirstPhotoTime"/>, and every photo
    /// moves by as much as it did.
    /// </summary>
    FirstPhoto,

    /// <summary>
    /// Each date keeps its moment and is told in <see cref="DateShiftSettings.Zone"/>: converted from the zone it says
    /// it is in, or from <see cref="DateShiftSettings.FromZone"/> when it says none; the zone is written.
    /// </summary>
    ZoneOnly,
}

/// <summary>What the Shift dates window asks for.</summary>
public sealed record DateShiftSettings
{
    public DateShiftMode Mode { get; init; }

    /// <summary><see cref="DateShiftMode.MoveBy"/>: how much, forward or back.</summary>
    public TimeSpan Amount { get; init; }

    /// <summary><see cref="DateShiftMode.FirstPhoto"/>: the first photo's new time, as its clock reads.</summary>
    public DateTime FirstPhotoTime { get; init; }

    /// <summary><see cref="DateShiftMode.ZoneOnly"/>: the zone of a date that says none.</summary>
    public TimeSpan FromZone { get; init; }

    /// <summary>
    /// The zone written (<see cref="WriteZone"/>), and the one <see cref="DateShiftMode.ZoneOnly"/> converts to.
    /// </summary>
    public TimeSpan Zone { get; init; }

    /// <summary>Date taken, digitised and modified move (always in <see cref="DateShiftMode.ZoneOnly"/>).</summary>
    public bool ShiftDates { get; init; } = true;

    /// <summary>The time-zone fields are written (always in <see cref="DateShiftMode.ZoneOnly"/>).</summary>
    public bool WriteZone { get; init; }

    /// <summary>The file's dates on disk become the new date taken (<see cref="DateShiftPlan.FileDate"/>).</summary>
    public bool FileDates { get; init; }
}

/// <summary>Why a photo is left as it is.</summary>
public enum DateShiftSkip
{
    None,

    /// <summary>It has no date to change.</summary>
    NoDate,

    /// <summary>A date would leave the calendar (before the year 1 or after 9999).</summary>
    OutOfRange,
}

/// <summary>
/// What a photo gets: the values to write ("Group:Tag" → one value as ExifTool takes it), its date taken before and
/// after, and the date its file gets on disk (UTC), if asked for.
/// </summary>
public sealed record DateShiftPlan(Dictionary<string, List<string>> Set, DateValue? Before, DateValue? After, DateTime? FileDate, DateShiftSkip Skip)
{
    /// <summary>Something would be written.</summary>
    public bool Changes => Skip == DateShiftSkip.None && Set.Count > 0;
}

/// <summary>
/// A date as ExifTool prints it ("2026:06:14 02:31:05", "2026:06:14 02:31:05.12+02:00", "2026:06:14"): its clock, the
/// sub-second written after the seconds (kept as text, never counted), its zone if it says one.
/// </summary>
public readonly partial record struct DateValue(DateTime Clock, string Fraction, TimeSpan? Zone, bool HasTime)
{
    public static bool TryParse(string? text, out DateValue value)
    {
        value = default;
        if (text is null || DatePattern().Match(text) is not { Success: true } m)
            return false;
        int Part(string name) => m.Groups[name].Success ? int.Parse(m.Groups[name].Value, CultureInfo.InvariantCulture) : 0;
        TimeSpan? zone = null;
        if (m.Groups["zone"].Success)
        {
            zone = DateShift.ParseZone(m.Groups["zone"].Value);
            if (zone is null)
                return false;
        }
        var (year, month, day, hour, minute, second) = (Part("y"), Part("mo"), Part("d"), Part("h"), Part("mi"), Part("s"));
        if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 59)
            return false;
        value = new DateValue(new DateTime(year, month, day, hour, minute, second), m.Groups["f"].Value, zone, m.Groups["h"].Success);
        return true;
    }

    /// <summary>
    /// Two texts that are the same date: clock, sub-second as a fraction (".10" is ".1", ".00" none) and zone (a date
    /// with none only with one with none).
    /// </summary>
    public static bool SameAs(string a, string b) =>
        TryParse(a, out var x) && TryParse(b, out var y) && x.Clock == y.Clock && x.HasTime == y.HasTime && x.Zone == y.Zone
        && x.Fraction.TrimEnd('0').TrimEnd('.') == y.Fraction.TrimEnd('0').TrimEnd('.');

    /// <summary>
    /// "2026:06:14 09:33:18": as an EXIF date is written. No zone (EXIF keeps it in a field of its own) and no
    /// sub-second (in a SubSec field of its own: ExifTool drops one written here, measured with 13.60).
    /// </summary>
    internal string ExifText => Clock.ToString("yyyy':'MM':'dd HH':'mm':'ss", CultureInfo.InvariantCulture);

    /// <summary>
    /// "2026:06:14 09:33:18.12+09:00": as an XMP date is written, with its sub-second and its zone if it has them.
    /// </summary>
    internal string ZonedText => ExifText + Fraction + (Zone is { } zone ? DateShift.ZoneText(zone) : "");

    /// <summary>The moment, from its zone, or from the computer's when it says none.</summary>
    internal DateTime Utc => new DateTimeOffset(Clock, Zone ?? TimeZoneInfo.Local.GetUtcOffset(Clock)).UtcDateTime;

    // ASCII digits only: \d would take other scripts' digits too, which a photo could carry and int.Parse won't read.
    [GeneratedRegex(@"\A(?<y>[0-9]{4}):(?<mo>[0-9]{2}):(?<d>[0-9]{2})(?: (?<h>[0-9]{2}):(?<mi>[0-9]{2})(?::(?<s>[0-9]{2})(?<f>\.[0-9]+)?)?(?<zone>Z|[+-][0-9]{2}:[0-9]{2})?)?\z")]
    private static partial Regex DatePattern();
}

public static partial class DateShift
{
    private const string IptcDate = "IPTC:DateCreated";
    private const string IfdDateTimeOriginal = "IFD0:DateTimeOriginal";
    private const string OffsetTimeOriginal = "ExifIFD:OffsetTimeOriginal";

    /// <summary>
    /// A photo's dates by the moment they tell, taken, digitised and modified: EXIF's date first, then its XMP and IPTC
    /// copies (as the Metadata Working Group pairs them). The copies of one moment are in one zone. RAW files, such as
    /// Nikon's NEF, can hold the date taken a second time, in IFD0.
    /// </summary>
    private static readonly string[][] Moments =
    [
        ["ExifIFD:DateTimeOriginal", IfdDateTimeOriginal, "XMP-exif:DateTimeOriginal", IptcDate, "XMP-photoshop:DateCreated"],
        ["ExifIFD:CreateDate", "XMP-exif:DateTimeDigitized", "XMP-xmp:CreateDate", "IPTC:DigitalCreationDate"],
        ["IFD0:ModifyDate", "XMP-xmp:ModifyDate", "XMP-tiff:DateTime"],
    ];

    /// <summary>Every date, first the one that says when the photo was taken.</summary>
    private static readonly string[] Dates = [.. Moments.SelectMany(moment => moment)];

    /// <summary>IPTC keeps a date and its time apart: each date's time, worked on with it as one date.</summary>
    private static readonly Dictionary<string, string> IptcTimes = new()
    {
        [IptcDate] = "IPTC:TimeCreated",
        ["IPTC:DigitalCreationDate"] = "IPTC:DigitalCreationTime",
    };

    /// <summary>The field that holds the zone of an EXIF date (which has none of its own).</summary>
    private static readonly Dictionary<string, string> ExifOffsets = new()
    {
        ["ExifIFD:DateTimeOriginal"] = OffsetTimeOriginal,
        [IfdDateTimeOriginal] = OffsetTimeOriginal,
        ["ExifIFD:CreateDate"] = "ExifIFD:OffsetTimeDigitized",
        ["IFD0:ModifyDate"] = "ExifIFD:OffsetTime",
    };

    /// <summary>Every field the window reads: the dates and the zones of the EXIF ones.</summary>
    public static IReadOnlyList<string> Fields { get; } = [.. Dates, .. IptcTimes.Values, .. ExifOffsets.Values.Distinct()];

    /// <summary>
    /// The zones offered, every offset a place used from 2016 to 2026 (the system's time-zone data, checked weekly):
    /// UTC−12:00 to UTC+14:00, the half hours (India, Iran, Newfoundland and its summer's −02:30, Venezuela's −04:30 and
    /// North Korea's +08:30 until 2016 and 2018 …) and Nepal's, Eucla's and the Chathams' quarter hours.
    /// </summary>
    public static IReadOnlyList<TimeSpan> Zones { get; } =
    [
        .. new[]
        {
            "-12:00", "-11:00", "-10:00", "-09:30", "-09:00", "-08:00", "-07:00", "-06:00", "-05:00", "-04:30", "-04:00", "-03:30",
            "-03:00", "-02:30", "-02:00", "-01:00", "+00:00", "+01:00", "+02:00", "+03:00", "+03:30", "+04:00", "+04:30", "+05:00",
            "+05:30", "+05:45", "+06:00", "+06:30", "+07:00", "+08:00", "+08:30", "+08:45", "+09:00", "+09:30", "+10:00", "+10:30",
            "+11:00", "+12:00", "+12:45", "+13:00", "+13:45", "+14:00",
        }.Select(z => ParseZone(z)!.Value),
    ];

    /// <summary>"+09:00", "-03:30", "Z": a zone between UTC−12:00 and UTC+14:00, or null.</summary>
    public static TimeSpan? ParseZone(string text)
    {
        if (text == "Z")
            return TimeSpan.Zero;
        if (ZonePattern().Match(text) is not { Success: true } m)
            return null;
        var minutes = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * 60 + int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        var zone = TimeSpan.FromMinutes(m.Groups[1].Value == "-" ? -minutes : minutes);
        return m.Groups[3].Value is not ("00" or "15" or "30" or "45") || zone < TimeSpan.FromHours(-12) || zone > TimeSpan.FromHours(14) ? null : zone;
    }

    [GeneratedRegex(@"\A([+-])([0-9]{2}):([0-9]{2})\z")]
    private static partial Regex ZonePattern();

    /// <summary>"+09:00", as EXIF's offset fields and XMP dates write it.</summary>
    public static string ZoneText(TimeSpan zone) =>
        (zone < TimeSpan.Zero ? "-" : "+") + zone.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// The photo's date taken, from the first of its dates that is one, with the zone it says it is in; null when none
    /// is (<see cref="PhotoDates.Taken"/>).
    /// </summary>
    public static DateValue? TakenOf(IReadOnlyDictionary<string, string> fields) => PhotoDates.Of(fields).Taken;

    /// <summary>The index of the first photo, the one taken earliest by its clock; null when none has a date.</summary>
    public static int? FirstOf(IReadOnlyList<DateValue?> takens)
    {
        int? first = null;
        for (var i = 0; i < takens.Count; i++)
            if (takens[i] is { } taken && (first is null || taken.Clock < takens[first.Value]!.Value.Clock))
                first = i;
        return first;
    }

    /// <summary>
    /// How far every date moves: the amount, or how far the first photo moves to its new time. Nothing for
    /// <see cref="DateShiftMode.ZoneOnly"/>, where each date moves by its own zone's difference.
    /// </summary>
    public static TimeSpan AmountFor(DateShiftSettings settings, IReadOnlyList<DateValue?> takens) => settings.Mode switch
    {
        DateShiftMode.MoveBy => settings.Amount,
        DateShiftMode.FirstPhoto when FirstOf(takens) is { } first => settings.FirstPhotoTime - takens[first]!.Value.Clock,
        _ => TimeSpan.Zero,
    };

    /// <summary>
    /// What <paramref name="fields"/> (a photo's dates as ExifTool printed them, "Group:Tag" → value) become, moved by
    /// <paramref name="amount"/> (<see cref="AmountFor"/>). A value that is no date is left alone.
    /// </summary>
    public static DateShiftPlan Plan(IReadOnlyDictionary<string, string> fields, DateShiftSettings settings, TimeSpan amount) =>
        Plan(PhotoDates.Of(fields), settings, amount);

    /// <summary>What a photo's dates, read once (<see cref="PhotoDates.Of"/>), become.</summary>
    public static DateShiftPlan Plan(PhotoDates photo, DateShiftSettings settings, TimeSpan amount)
    {
        var zoneOnly = settings.Mode == DateShiftMode.ZoneOnly;
        var shift = zoneOnly || settings.ShiftDates;
        var writeZone = zoneOnly || settings.WriteZone;
        var set = new Dictionary<string, List<string>>();
        var before = photo.Taken;
        if (before is null)
            return new(set, null, null, null, DateShiftSkip.NoDate);
        DateValue? after = null;
        try
        {
            foreach (var (key, date, own) in photo.Times)
            {
                var moved = zoneOnly ? date.Clock + (settings.Zone - (own ?? settings.FromZone)) : shift ? date.Clock + amount : date.Clock;
                // The zone it is in afterwards; a copy that says none still says none unless the zone is written.
                var zone = writeZone ? settings.Zone : own;
                var now = date with { Clock = moved, Zone = zone };
                after ??= now;
                if (ExifOffsets.TryGetValue(key, out var offset))
                {
                    if (moved != date.Clock)
                        set[key] = [now.ExifText];
                    if (writeZone && photo.OffsetZones[offset] != zone)
                        set[offset] = [ZoneText(settings.Zone)];
                }
                else if (IptcTimes.TryGetValue(key, out var timeKey))
                {
                    if (moved.Date != date.Clock.Date)
                        set[key] = [moved.ToString("yyyy':'MM':'dd", CultureInfo.InvariantCulture)];
                    // IPTC keeps a zone with every time, and ExifTool fills one left out with the computer's: a time
                    // that says none gets the one it is in.
                    if (moved.TimeOfDay != date.Clock.TimeOfDay || writeZone && settings.Zone != date.Zone)
                        set[timeKey] = [moved.ToString("HH':'mm':'ss", CultureInfo.InvariantCulture)
                                        + ZoneText(zone ?? TimeZoneInfo.Local.GetUtcOffset(moved))];
                }
                else if (moved != date.Clock || writeZone && settings.Zone != date.Zone)
                    set[key] = [(date with { Clock = moved, Zone = writeZone ? settings.Zone : date.Zone }).ZonedText];
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            return new([], before, null, null, DateShiftSkip.OutOfRange);
        }
        // A day without a time (XMP-photoshop's DateCreated, IPTC's without its time) moves with the date taken when it
        // is that day.
        foreach (var (key, day) in photo.Days)
        {
            if (day.Clock == before.Value.Clock.Date && after!.Value.Clock.Date != day.Clock)
                set[key] = [after.Value.Clock.ToString("yyyy':'MM':'dd", CultureInfo.InvariantCulture)];
        }
        return new(set, before, after, settings.FileDates ? FileDateOf(after!.Value) : null, DateShiftSkip.None);
    }

    /// <summary>
    /// The new date taken as a date on disk (UTC), or null where none can be kept: before 1601, which Windows can't
    /// keep (macOS would set 1677), or at the calendar's ends.
    /// </summary>
    private static DateTime? FileDateOf(DateValue after)
    {
        try
        {
            return after.Utc is { Year: >= 1601 } utc ? utc : null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// A photo's dates as values, read from what ExifTool printed: in the order of <see cref="Dates"/>.
    /// </summary>
    internal static PhotoDates DatesOf(IReadOnlyDictionary<string, string> fields)
    {
        // The zone each moment says it is in: its EXIF offset field, else the first of its copies that says one; a moment
        // that says none is in the date taken's.
        var zones = Moments.Select(moment => moment.Select(key => ExifOffsets.TryGetValue(key, out var offset) ? Zone(fields, offset) : Read(fields, key)?.Zone)
            .FirstOrDefault(zone => zone is not null)).ToList();
        var times = new List<(string, DateValue, TimeSpan?)>();
        var days = new List<(string, DateValue)>();
        for (var m = 0; m < Moments.Length; m++)
        {
            foreach (var key in Moments[m])
            {
                if (Read(fields, key) is not { } date)
                    continue;
                if (date.HasTime)
                    times.Add((key, date, date.Zone ?? zones[m] ?? zones[0]));
                else
                    days.Add((key, date));
            }
        }
        return new PhotoDates(times, days, ExifOffsets.Values.Distinct().ToDictionary(offset => offset, offset => Zone(fields, offset)));
    }

    /// <summary>The date of <paramref name="key"/>, IPTC's date and time as one, or null.</summary>
    private static DateValue? Read(IReadOnlyDictionary<string, string> fields, string key)
    {
        if (!fields.TryGetValue(key, out var text))
            return null;
        if (IptcTimes.TryGetValue(key, out var timeKey) && fields.TryGetValue(timeKey, out var time))
            text = $"{text} {time}";
        return DateValue.TryParse(text, out var date) ? date : null;
    }

    private static TimeSpan? Zone(IReadOnlyDictionary<string, string> fields, string key) =>
        fields.TryGetValue(key, out var text) ? ParseZone(text.Trim()) : null;
}

/// <summary>
/// A photo's dates, read once from what ExifTool printed (<see cref="Of"/>), so that every setting is worked out from
/// them without reading the text again.
/// </summary>
public sealed class PhotoDates
{
    internal PhotoDates(IReadOnlyList<(string Key, DateValue Date, TimeSpan? Own)> times, IReadOnlyList<(string Key, DateValue Day)> days,
        IReadOnlyDictionary<string, TimeSpan?> offsetZones)
    {
        Times = times;
        Days = days;
        OffsetZones = offsetZones;
        Taken = times.Count == 0 ? null : times[0].Date with { Zone = times[0].Own };
    }

    public static PhotoDates Of(IReadOnlyDictionary<string, string> fields) => DateShift.DatesOf(fields);

    /// <summary>
    /// The dates with a time, each with the zone it says it is in (its own or its EXIF offset field's).
    /// </summary>
    internal IReadOnlyList<(string Key, DateValue Date, TimeSpan? Own)> Times { get; }

    /// <summary>The dates without a time (XMP-photoshop's DateCreated, IPTC's date without its time).</summary>
    internal IReadOnlyList<(string Key, DateValue Day)> Days { get; }

    /// <summary>The zone each EXIF offset field holds, or null.</summary>
    internal IReadOnlyDictionary<string, TimeSpan?> OffsetZones { get; }

    /// <summary>
    /// The date taken: the first date with a time, with the zone it says it is in; null when none has one.
    /// </summary>
    public DateValue? Taken { get; }
}
