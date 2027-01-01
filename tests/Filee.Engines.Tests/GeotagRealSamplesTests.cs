// Real-world verification of "Geotag from a track" (#2094), run with FILEE_REAL_SAMPLES pointing at a folder with
// public GPX tracks (*.gpx) and real camera photos (samples/*) downloaded outside the repository. Nothing is committed
// here: the test skips without that folder, and uses real public files plus independent ExifTool -geotag as reference.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Filee.Core.Presets;
using Filee.Engines.Metadata;
using ImageMagick;

namespace Filee.Engines.Tests;

public class GeotagRealSamplesTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Folder()
    {
        var dir = Environment.GetEnvironmentVariable("FILEE_REAL_SAMPLES");
        if (dir is null || !Directory.Exists(dir))
            Assert.Skip("Set FILEE_REAL_SAMPLES to a folder with real public GPX tracks and photos.");
        return dir;
    }

    private static List<string> GpxFiles(string dir) =>
        [.. Directory.GetFiles(dir, "*.gpx").OrderBy(Path.GetFileName, StringComparer.Ordinal)];

    [Fact]
    public void Every_real_public_gpx_track_is_parsed_into_timed_segments()
    {
        var dir = Folder();
        var tracks = GpxFiles(dir);
        Assert.True(tracks.Count >= 2);
        foreach (var path in tracks)
        {
            var track = GpxTrack.Load(path);
            Assert.True(track.PointCount > 100, Path.GetFileName(path));
            Assert.NotNull(track.Bounds);
            Assert.NotNull(track.FirstUtc);
            Assert.NotNull(track.LastUtc);
            Assert.True(track.Bounds.Value.West >= -180 && track.Bounds.Value.East <= 180, Path.GetFileName(path));
            Assert.True(track.Bounds.Value.South >= -90 && track.Bounds.Value.North <= 90, Path.GetFileName(path));
        }
    }

    [Theory]
    [InlineData(64)]
    [InlineData(512)]
    [InlineData(4096)]
    public void Truncated_real_gpx_files_are_refused_not_silently_accepted(int takeBytes)
    {
        var dir = Folder();
        var real = GpxFiles(dir).First(p => new FileInfo(p).Length > 4096);
        var truncated = Path.Combine(fx.NewFolder(), "truncated.gpx");
        File.WriteAllBytes(truncated, File.ReadAllBytes(real).AsSpan(0, takeBytes).ToArray());

        Assert.Throws<InvalidDataException>(() => GpxTrack.Load(truncated));
    }

    [Fact]
    public void A_gpx_larger_than_the_limit_is_refused()
    {
        var dir = Folder();
        var real = GpxFiles(dir)[0];
        var huge = Path.Combine(fx.NewFolder(), "huge.gpx");
        using (var output = new FileStream(huge, FileMode.Create))
        {
            output.Write(File.ReadAllBytes(real));
            var padding = Encoding.UTF8.GetBytes(new string(' ', 1024 * 1024));
            for (var i = 0; i < 65; i++)
                output.Write(padding);
        }

        Assert.Throws<InvalidDataException>(() => GpxTrack.Load(huge));
    }

    [Fact]
    public async Task Real_camera_photos_get_gps_from_a_real_track_matching_exiftool_geotag()
    {
        var dir = Folder();
        var exifTool = MetadataTests.ExifToolOrSkip();
        var wanted = new[] { "Apple.jpg", "Canon.jpg", "NikonD70.jpg", "Sony.jpg", "CanonRaw.cr2" };
        var all = Directory.GetFiles(Path.Combine(dir, "samples"));
        var samples = wanted.Select(name => all.FirstOrDefault(p => Path.GetFileName(p) == name))
            .Where(p => p is not null).Select(p => p!).ToList();
        if (samples.Count < 3)
            samples = all.Where(p => Path.GetExtension(p).ToLowerInvariant() is ".jpg" or ".jpeg" or ".cr2" or ".dng").ToList();
        var gpxSource = GpxFiles(dir).First(p => Path.GetFileName(p) == "lyon.gpx" || Path.GetFileName(p) == "run.gpx");
        var realTrack = GpxTrack.Load(gpxSource);
        var realXml = File.ReadAllText(gpxSource);
        var checkedPhotos = 0;
        foreach (var sample in samples)
        {
            var read = (await ExifTool.ReadFieldsAsync(exifTool, [sample], Geotag.Fields, cancellationToken: Token))[sample];
            if (read.Fields is null || DateShift.TakenOf(read.Fields) is not { } taken
                || taken.Zone is not null || read.Fields.Keys.Any(k => k.Contains("OffsetTime", StringComparison.OrdinalIgnoreCase)))
                continue;
            var copy = Path.Combine(fx.NewFolder(), Path.GetFileName(sample));
            File.Copy(sample, copy);
            var zone = TimeSpan.FromHours(Math.Clamp((int)Math.Round((realTrack.Bounds!.Value.West + realTrack.Bounds.Value.East) / 2 / 15.0), -12, 14));
            // ExifTool's -geotag reads DateTimeOriginal in the computer's zone; shift the real track so its points
            // surround that moment, leaving the photo itself and the track's real coordinates untouched.
            var localZone = TimeZoneInfo.Local.GetUtcOffset(taken.Clock);
            var photoUtc = new DateTimeOffset(taken.Clock, localZone).UtcDateTime;
            var shift = photoUtc - (realTrack.FirstUtc!.Value + TimeSpan.FromMinutes(5));
            var trackPath = Path.Combine(Path.GetDirectoryName(copy)!, "shifted.gpx");
            await File.WriteAllTextAsync(trackPath, ShiftTrack(realXml, shift), Token);
            var track = GpxTrack.Load(trackPath);
            var settings = new GeotagSettings { CameraZone = localZone, TargetZone = zone, ClockOffset = TimeSpan.Zero };
            var fields = (await ExifTool.ReadFieldsAsync(exifTool, [copy], Geotag.Fields, cancellationToken: Token))[copy].Fields!;
            var plan = Geotag.Plan(fields, track, settings);
            var reference = Reference(exifTool, trackPath, copy);
            if (plan.Position is null || reference is null)
                continue;
            Assert.True(Math.Abs(plan.Position.Value.Latitude - reference.Value.Lat) < 1e-4,
                $"{Path.GetFileName(sample)}: Filee {plan.Position.Value.Latitude} vs ExifTool {reference.Value.Lat}");
            Assert.True(Math.Abs(plan.Position.Value.Longitude - reference.Value.Lon) < 1e-4,
                $"{Path.GetFileName(sample)}: Filee {plan.Position.Value.Longitude} vs ExifTool {reference.Value.Lon}");
            checkedPhotos++;
        }
        Assert.True(checkedPhotos >= 5, $"Only {checkedPhotos} real photos fell within the track's time.");
    }

    [Fact]
    public void Daylight_saving_transitions_do_not_shift_the_utc_moment()
    {
        var dir = Folder();
        var source = GpxFiles(dir).First(p => Path.GetFileName(p) == "lyon.gpx");
        var realTrack = GpxTrack.Load(source);
        // 2026-03-29 01:30 UTC, just before Europe/Berlin jumps from +01:00 to +02:00.
        var shift = new DateTime(2026, 3, 29, 1, 30, 0, DateTimeKind.Utc) - realTrack.FirstUtc!.Value;
        var trackPath = Path.Combine(fx.NewFolder(), "dst.gpx");
        File.WriteAllText(trackPath, ShiftTrack(File.ReadAllText(source), shift));
        var track = GpxTrack.Load(trackPath);
        var before = new Dictionary<string, string> { ["ExifIFD:DateTimeOriginal"] = "2026:03:29 02:30:00", ["ExifIFD:OffsetTimeOriginal"] = "+01:00" };
        var after = new Dictionary<string, string> { ["ExifIFD:DateTimeOriginal"] = "2026:03:29 04:30:00", ["ExifIFD:OffsetTimeOriginal"] = "+02:00" };
        var settings = new GeotagSettings { CameraZone = TimeSpan.FromHours(1), TargetZone = TimeSpan.FromHours(2) };

        var one = Geotag.Plan(before, track, settings);
        var two = Geotag.Plan(after, track, settings);

        Assert.Equal("01:30:00", one.Set["GPS:GPSTimeStamp"][0]);
        Assert.Equal("01:30:00", two.Set["GPS:GPSTimeStamp"][0]);
        Assert.Equal(one.Position, two.Position);
    }

    private static string ShiftTrack(string xml, TimeSpan shift) =>
        Regex.Replace(xml, @"<time>([0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]+)?(?:Z|[+-][0-9]{2}:[0-9]{2}))</time>",
            m => "<time>" + DateTimeOffset.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture).ToUniversalTime().Add(shift)
                .UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) + "</time>");

    private static (double Lat, double Lon)? Reference(string exifTool, string gpx, string photo)
    {
        var work = Path.Combine(Path.GetDirectoryName(photo)!, "reference");
        Directory.CreateDirectory(work);
        var args = Path.Combine(work, "args.txt");
        File.WriteAllText(args, ExifTool.ArgumentFile(["-overwrite_original", "-geotag=" + gpx, photo]), new UTF8Encoding(false));
        using var process = Process.Start(new ProcessStartInfo(exifTool)
        {
            WorkingDirectory = work,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "-@", args },
        })!;
        process.WaitForExit();
        var read = ExifTool.ReadFieldsAsync(exifTool, [photo], ["GPS:GPSLatitude", "GPS:GPSLatitudeRef", "GPS:GPSLongitude", "GPS:GPSLongitudeRef"],
            cancellationToken: Token).GetAwaiter().GetResult()[photo].Fields;
        if (read is null || !read.TryGetValue("GPS:GPSLatitude", out var lat) || !read.TryGetValue("GPS:GPSLongitude", out var lon))
            return null;
        static double Dms(string text)
        {
            var m = Regex.Match(text, @"([0-9]+) deg ([0-9]+)' ([0-9.]+)""");
            return double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)
                   + double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) / 60
                   + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) / 3600;
        }
        return (read["GPS:GPSLatitudeRef"].StartsWith('S') ? -Dms(lat) : Dms(lat),
            read["GPS:GPSLongitudeRef"].StartsWith('W') ? -Dms(lon) : Dms(lon));
    }
}
