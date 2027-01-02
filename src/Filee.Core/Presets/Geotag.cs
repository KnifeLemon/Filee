// "Geotag from a track" (#2094): what each photo gets, worked out by Filee from the dates ExifTool read and the GPX
// track, for ExifTool to write as they are. A photo that stores its own time zone (OffsetTimeOriginal, which phones
// write) is placed by that moment without any clock correction; otherwise the camera's zone and clock error give the
// moment. Optionally the photo's dates are corrected to the local zone in the same step (DateShift.Plan).

using System.Globalization;

namespace Filee.Core.Presets;

/// <summary>The per-camera settings of one geotag run.</summary>
public sealed record GeotagSettings
{
    /// <summary>The zone the camera was set to, for dates that don't store their own.</summary>
    public TimeSpan CameraZone { get; init; }

    /// <summary>The zone of the place (and the zone written when dates are corrected).</summary>
    public TimeSpan TargetZone { get; init; }

    /// <summary>How far the camera's clock was off: camera time + this = the clock it should have shown.</summary>
    public TimeSpan ClockOffset { get; init; }

    /// <summary>How close a track point must be in time (<see cref="GpxTrack.MaxPhotoGap"/> by default).</summary>
    public TimeSpan MaxGap { get; init; } = GpxTrack.MaxPhotoGap;

    /// <summary>Photos that already have a position get a new one too.</summary>
    public bool ReplacePositions { get; init; }

    /// <summary>Also correct the photos' dates to <see cref="TargetZone"/> and their time-zone fields.</summary>
    public bool CorrectDates { get; init; }

    /// <summary>The replaced original's dates on disk become the new date taken.</summary>
    public bool FileDates { get; init; }
}

/// <summary>Why a photo gets no position (or no changes at all).</summary>
public enum GeotagSkip
{
    None,
    NoDate,
    NoTrack,
    OutsideTrack,
    HasPosition,
    OutOfRange,
}

/// <summary>
/// What one photo gets: the position matched on the track (or why none), the camera's date taken and its local time,
/// and the fields to write (GPS, and dates when asked for).
/// </summary>
public sealed record GeotagPlan(
    GpsPoint? Position,
    Dictionary<string, List<string>> Set,
    DateValue? CameraTime,
    DateValue? LocalTime,
    GeotagSkip PositionSkip,
    GeotagSkip Skip,
    DateTime? FileDate = null)
{
    /// <summary>Something would be written into the copy.</summary>
    public bool Changes => Skip == GeotagSkip.None && Set.Count > 0;
}

public static class Geotag
{
    /// <summary>Every field the window reads from ExifTool (<see cref="DateShift.Fields"/> and the GPS tags).</summary>
    public static IReadOnlyList<string> Fields { get; } =
    [
        .. DateShift.Fields,
        "GPS:GPSLatitude", "GPS:GPSLatitudeRef", "GPS:GPSLongitude", "GPS:GPSLongitudeRef",
        "GPS:GPSDateStamp", "GPS:GPSTimeStamp", "XMP-exif:GPSLatitude", "XMP-exif:GPSLongitude",
        "IFD0:Make", "IFD0:Model",
    ];

    /// <summary>True when a photo already carries a position that <see cref="GeotagSettings.ReplacePositions"/> would protect.</summary>
    public static bool HasPosition(IReadOnlyDictionary<string, string> fields) =>
        fields.ContainsKey("GPS:GPSLatitude") || fields.ContainsKey("GPS:GPSPosition")
        || fields.ContainsKey("XMP-exif:GPSLatitude") || fields.ContainsKey("XMP-exif:GPSPosition");

    /// <summary>
    /// The camera and make/model of one photo, for grouping the drop by camera; null when it says none.
    /// </summary>
    public static (string? Make, string? Model) CameraOf(IReadOnlyDictionary<string, string> fields)
    {
        var make = fields.TryGetValue("IFD0:Make", out var m) ? m.Trim() : "";
        var model = fields.TryGetValue("IFD0:Model", out var o) ? o.Trim() : "";
        if (model.StartsWith(make, StringComparison.OrdinalIgnoreCase) && model.Length > make.Length)
            model = model[make.Length..].TrimStart();
        var name = string.Join(' ', new[] { make, model }.Where(s => s.Length > 0));
        return name.Length == 0 ? (null, null) : (make, model);
    }

    /// <summary>
    /// The UTC moment of a camera date, from its own offset when it has one, or from <paramref name="settings"/>.
    /// </summary>
    public static DateTime? UtcOf(DateValue taken, GeotagSettings settings)
    {
        try
        {
            return taken.Zone is { } own ? new DateTimeOffset(taken.Clock, own).UtcDateTime
                : new DateTimeOffset(taken.Clock, settings.CameraZone).UtcDateTime + settings.ClockOffset;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// What <paramref name="fields"/> (as ExifTool printed them) become with <paramref name="track"/> and
    /// <paramref name="settings"/>.
    /// </summary>
    public static GeotagPlan Plan(IReadOnlyDictionary<string, string> fields, GpxTrack? track, GeotagSettings settings)
    {
        var taken = DateShift.TakenOf(fields);
        if (taken is null)
            return new(null, [], null, null, GeotagSkip.NoDate, GeotagSkip.NoDate);
        try
        {
            if (UtcOf(taken.Value, settings) is not { } utc)
                return new(null, [], taken.Value, null, GeotagSkip.OutOfRange, GeotagSkip.OutOfRange);
            var local = utc + settings.TargetZone;
            var set = new Dictionary<string, List<string>>();
            DateTime? fileDate = null;
            GpsPoint? position = null;
            var positionSkip = GeotagSkip.None;
            var already = HasPosition(fields);
            if (track is null)
            {
                positionSkip = GeotagSkip.NoTrack;
            }
            else if (already && !settings.ReplacePositions)
            {
                positionSkip = GeotagSkip.HasPosition;
            }
            else if (track.Match(utc, settings.MaxGap) is { } found)
            {
                position = found;
                set["GPS:GPSLatitude"] = [found.LatitudeText];
                set["GPS:GPSLatitudeRef"] = [found.LatitudeRef];
                set["GPS:GPSLongitude"] = [found.LongitudeText];
                set["GPS:GPSLongitudeRef"] = [found.LongitudeRef];
                set["GPS:GPSDateStamp"] = [utc.ToString("yyyy':'MM':'dd", CultureInfo.InvariantCulture)];
                set["GPS:GPSTimeStamp"] = [utc.ToString("HH':'mm':'ss", CultureInfo.InvariantCulture)];
            }
            else
            {
                positionSkip = GeotagSkip.OutsideTrack;
            }
            if (settings.CorrectDates)
            {
                // Photos with their own zone need only the zone change; others move by the zone difference plus their
                // clock error. DateShift.Plan moves every copy of every date together and writes the zone fields.
                var own = taken.Value.Zone;
                var amount = settings.TargetZone - (own ?? settings.CameraZone);
                if (own is null)
                    amount += settings.ClockOffset;
                var dates = DateShift.Plan(fields, new DateShiftSettings
                {
                    Mode = DateShiftMode.MoveBy,
                    Amount = amount,
                    Zone = settings.TargetZone,
                    ShiftDates = true,
                    WriteZone = true,
                    FileDates = settings.FileDates,
                }, amount);
                if (dates.Skip == DateShiftSkip.OutOfRange)
                    return new(position, [], taken.Value, null, positionSkip, GeotagSkip.OutOfRange);
                foreach (var (key, items) in dates.Set)
                    set[key] = items;
                fileDate = dates.FileDate;
            }
            var skip = set.Count == 0 ? positionSkip == GeotagSkip.None ? GeotagSkip.OutsideTrack : positionSkip : GeotagSkip.None;
            return new(position, set, taken.Value, new DateValue(local, taken.Value.Fraction, settings.TargetZone, true),
                positionSkip, skip, fileDate);
        }
        catch (ArgumentOutOfRangeException)
        {
            return new(null, [], taken.Value, null, GeotagSkip.OutOfRange, GeotagSkip.OutOfRange);
        }
    }

    /// <summary>The clock error shown by photographing a phone's clock: phone time − camera's date taken.</summary>
    public static TimeSpan? OffsetFromPhoto(IReadOnlyDictionary<string, string> fields, DateTime phoneTime)
    {
        var taken = DateShift.TakenOf(fields);
        return taken is null ? null : phoneTime - taken.Value.Clock;
    }
}
