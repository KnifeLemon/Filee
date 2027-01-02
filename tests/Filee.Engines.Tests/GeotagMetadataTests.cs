// "Geotag from a track" (#2094) with a real ExifTool: each photo's GPS position and optional local dates worked out
// by Filee, written into a copy of the same format without re-encoding the picture, read back and compared with
// ExifTool's own -geotag on the same GPX track. Named "…MetadataTests" so CI's Linux job takes it too.

using System.Globalization;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Metadata;
using ImageMagick;

namespace Filee.Engines.Tests;

public class GeotagMetadataTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly string Gpx = """
        <?xml version="1.0"?><gpx version="1.1" creator="test" xmlns="http://www.topografix.com/GPX/1/1"><trk><trkseg>
        <trkpt lat="35.0000" lon="135.0000"><time>2026-06-14T00:00:00Z</time></trkpt>
        <trkpt lat="35.0100" lon="135.0000"><time>2026-06-14T00:10:00Z</time></trkpt>
        </trkseg><trkseg>
        <trkpt lat="36.0000" lon="136.0000"><time>2026-06-14T01:00:00Z</time></trkpt>
        <trkpt lat="36.0100" lon="136.0000"><time>2026-06-14T01:10:00Z</time></trkpt>
        </trkseg></trk></gpx>
        """;

    private static GeotagSettings Kyoto(bool correctDates = false) => new()
    {
        CameraZone = TimeSpan.FromHours(2),
        TargetZone = TimeSpan.FromHours(9),
        ClockOffset = TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(13),
        CorrectDates = correctDates,
    };

    private static MetadataEdits Dated(string taken) => new()
    {
        Set =
        {
            ["ExifIFD:DateTimeOriginal"] = [taken],
            ["ExifIFD:CreateDate"] = [taken],
            ["IFD0:ModifyDate"] = [taken],
        },
    };

    /// <summary>A small picture of <paramref name="format"/> with a camera date, written with real ExifTool.</summary>
    private async Task<string> PhotoAsync(string exifTool, string format, string taken, string name = "photo")
    {
        var folder = fx.NewFolder();
        var plain = Path.Combine(folder, $"plain.{format}");
        using (var image = new MagickImage(new MagickColor("#3C7AC8"), 64, 48))
            image.Write(plain, format switch { "png" => MagickFormat.Png, "tiff" => MagickFormat.Tiff, "webp" => MagickFormat.WebP, _ => MagickFormat.Jpeg });
        var path = Path.Combine(folder, $"{name}.{format}");
        await ExifTool.WriteAsync(exifTool, plain, path, Dated(taken), Token);
        File.Delete(plain);
        return path;
    }

    private string GpxPath()
    {
        var path = Path.Combine(fx.NewFolder(), "track.gpx");
        File.WriteAllText(path, Gpx);
        return path;
    }

    private static async Task<IReadOnlyDictionary<string, string>> GpsOf(string exifTool, string path)
    {
        string[] keys = ["GPS:GPSLatitude", "GPS:GPSLatitudeRef", "GPS:GPSLongitude", "GPS:GPSLongitudeRef",
            "GPS:GPSDateStamp", "GPS:GPSTimeStamp", "ExifIFD:DateTimeOriginal", "ExifIFD:OffsetTimeOriginal"];
        var read = await ExifTool.ReadFieldsAsync(exifTool, [path], keys, cancellationToken: Token);
        Assert.Null(read[path].Error);
        return read[path].Fields!;
    }

    private static byte[] Pixels(string path)
    {
        using var image = new MagickImage(path);
        return image.GetPixels().ToByteArray(PixelMapping.RGB)!;
    }

    /// <summary>ExifTool's reference position for the same photo and GPX, in decimal degrees.</summary>
    private static async Task<(double Lat, double Lon)> ReferenceAsync(string exifTool, string gpx, string photo, DateTime utc)
    {
        var args = ExifTool.ArgumentFile(["-j", "-G1", "-s", "-geotag=" + gpx.Replace('\\', '/'), "-overwrite_original", photo.Replace('\\', '/')]);
        var work = Path.Combine(Path.GetDirectoryName(photo)!, "ref-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(work);
        try
        {
            await ExifTool.WriteAsync(exifTool, photo, photo + ".ref", new MetadataEdits
            {
                Set = { ["ExifIFD:DateTimeOriginal"] = [utc.Add(TimeZoneInfo.Local.GetUtcOffset(utc)).ToString("yyyy':'MM':'dd HH':'mm':'ss", CultureInfo.InvariantCulture)] },
            }, Token);
            File.Move(photo + ".ref", photo, overwrite: true);
            var argFile = Path.Combine(work, "args");
            await File.WriteAllTextAsync(argFile, args, new System.Text.UTF8Encoding(false), Token);
            var process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo(exifTool)
                {
                    WorkingDirectory = work,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
            };
            process.StartInfo.ArgumentList.Add("-@");
            process.StartInfo.ArgumentList.Add(argFile);
            process.Start();
            var stdout = process.StandardOutput.ReadToEndAsync(Token);
            var stderr = process.StandardError.ReadToEndAsync(Token);
            await process.WaitForExitAsync(Token);
            await Task.WhenAll(stdout, stderr);
            var read = await GpsOf(exifTool, photo);
            if (!read.TryGetValue("GPS:GPSLatitude", out var dms) || !read.TryGetValue("GPS:GPSLongitude", out var lonDms))
                return (double.NaN, double.NaN);
            static double Dms(string text)
            {
                var m = System.Text.RegularExpressions.Regex.Match(text, @"([0-9]+) deg ([0-9]+)' ([0-9.]+)""");
                return double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
                       + double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) / 60
                       + double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture) / 3600;
            }
            return (read["GPS:GPSLatitudeRef"].StartsWith('S') ? -Dms(dms) : Dms(dms),
                read["GPS:GPSLongitudeRef"].StartsWith('W') ? -Dms(lonDms) : Dms(lonDms));
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("tiff")]
    [InlineData("webp")]
    public async Task Gps_values_are_written_into_each_photo_format_and_match_exiftool_geotag(string format)
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        // 02:02:13 on a camera set to UTC+02:00 and 2 min 13 s slow = 00:05:00 UTC (midway on the first segment).
        var path = await PhotoAsync(exifTool, format, "2026:06:14 02:02:47");
        var gpx = GpxPath();
        var fields = (await ExifTool.ReadFieldsAsync(exifTool, [path], Geotag.Fields, cancellationToken: Token))[path].Fields!;
        var plan = Geotag.Plan(fields, GpxTrack.Load(gpx), Kyoto());
        Assert.Equal(35.005, plan.Position!.Value.Latitude, 6);
        var pixels = Pixels(path);
        var edits = new MetadataEdits();
        edits.PerFile[path] = new FileEdits { Set = plan.Set };
        var refCopy = Path.Combine(Path.GetDirectoryName(path)!, "reference." + format);
        File.Copy(path, refCopy);

        var copy = Path.Combine(fx.NewFolder(), "geotagged." + format);
        await ExifTool.WriteAsync(exifTool, path, copy, edits.ForFile(path)!, Token);
        var reference = await ReferenceAsync(exifTool, gpx, refCopy, Geotag.UtcOf((DateValue)DateShift.TakenOf(fields)!, Kyoto())!.Value);

        var gps = await GpsOf(exifTool, copy);
        Assert.Equal(35.005, plan.Position.Value.Latitude, 6);
        Assert.Equal(35.005, reference.Lat, 4);
        Assert.Equal(135.0, reference.Lon, 4);
        Assert.Equal(35.005, ParseDegrees(gps["GPS:GPSLatitude"]), 4);
        Assert.Equal(135.0, ParseDegrees(gps["GPS:GPSLongitude"]), 4);
        Assert.StartsWith("N", gps["GPS:GPSLatitudeRef"], StringComparison.Ordinal);
        Assert.Equal(pixels, Pixels(copy));
        Assert.Equal("2026:06:14 02:02:47", gps["ExifIFD:DateTimeOriginal"]);
    }

    [Fact]
    public async Task Each_photo_gets_its_own_position_through_the_queue_and_keeps_its_format()
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var converter = fx.Converters.OfType<ExifToolConverter>().Single();
        Assert.SkipUnless(fx.Catalog.StatusOf(converter).IsAvailable, "Filee doesn't find this ExifTool.");
        // Three camera times (UTC 00:05, 00:31:05 and 01:05) across two segments, plus one far outside the track.
        string[] taken = ["2026:06:14 02:02:47", "2026:06:14 02:06:47", "2026:06:14 03:02:47", "2026:06:14 12:00:00"];
        var photos = new List<string>();
        for (var i = 0; i < taken.Length; i++)
            photos.Add(await PhotoAsync(exifTool, "jpg", taken[i], $"DSC_{i}"));
        var gpx = GpxPath();
        var track = GpxTrack.Load(gpx);
        var read = await ExifTool.ReadFieldsAsync(exifTool, photos, Geotag.Fields, cancellationToken: Token);
        var edits = new MetadataEdits();
        var expected = new List<double?>();
        foreach (var path in photos)
        {
            var plan = Geotag.Plan(read[path].Fields!, track, Kyoto());
            expected.Add(plan.Position?.Latitude);
            if (plan.Changes)
                edits.PerFile[path] = new FileEdits
                {
                    Set = plan.Set,
                    ReadAs = FileVersion.Of(path),
                    ReadFields = new FieldsRead(Geotag.Fields, read[path].Fields!)
                };
        }
        var tool = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.ShiftDatesId);
        var pixels = photos.Select(Pixels).ToList();

        var job = await fx.ConvertAsync(photos, MetadataTool.ConversionOf(tool, edits, replaceOriginal: false));

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(3, job.Outputs.Count());
        for (var i = 0; i < 3; i++)
        {
            var copy = job.Files.Single(f => Path.GetFileName(f.SourcePath) == $"DSC_{i}.jpg").Outputs.Single();
            Assert.Equal($"DSC_{i}_shifted.jpg", Path.GetFileName(copy));
            var gps = await GpsOf(exifTool, copy);
            Assert.NotNull(expected[i]);
            var deg = ParseDegrees(gps["GPS:GPSLatitude"]);
            Assert.Equal(expected[i]!.Value, deg, 4);
            Assert.Equal(pixels[i], Pixels(copy));
        }
        Assert.DoesNotContain(job.Outputs, o => o.Contains("DSC_3"));
    }

    [Fact]
    public async Task Dates_are_corrected_into_the_local_zone_in_the_same_step()
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var path = await PhotoAsync(exifTool, "jpg", "2026:06:14 02:31:05");
        var fields = (await ExifTool.ReadFieldsAsync(exifTool, [path], Geotag.Fields, cancellationToken: Token))[path].Fields!;
        var plan = Geotag.Plan(fields, GpxTrack.Load(GpxPath()), Kyoto(correctDates: true));
        Assert.Equal("2026:06:14 09:33:18", plan.Set["ExifIFD:DateTimeOriginal"][0]);
        Assert.Equal("+09:00", plan.Set["ExifIFD:OffsetTimeOriginal"][0]);
        var pixels = Pixels(path);
        var copy = Path.Combine(fx.NewFolder(), "corrected.jpg");
        var edits = new MetadataEdits();
        edits.PerFile[path] = new FileEdits { Set = plan.Set };

        await ExifTool.WriteAsync(exifTool, path, copy, edits.ForFile(path)!, Token);

        var written = await GpsOf(exifTool, copy);
        Assert.Equal("2026:06:14 09:33:18", written["ExifIFD:DateTimeOriginal"]);
        Assert.Equal("+09:00", written["ExifIFD:OffsetTimeOriginal"]);
        Assert.Equal(35.01, ParseDegrees(written["GPS:GPSLatitude"]), 4);
        Assert.Equal("00:33:18", written["GPS:GPSTimeStamp"]);
        Assert.Equal(pixels, Pixels(copy));
    }

    [Fact]
    public async Task A_phone_photo_with_its_own_offset_is_placed_by_that_moment()
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var path = await PhotoAsync(exifTool, "jpg", "2026:06:14 09:05:00");
        await ExifTool.WriteAsync(exifTool, path, path + ".new", new MetadataEdits
        {
            Set = { ["ExifIFD:OffsetTimeOriginal"] = ["+09:00"] },
        }, Token);
        File.Move(path + ".new", path, overwrite: true);
        var fields = (await ExifTool.ReadFieldsAsync(exifTool, [path], Geotag.Fields, cancellationToken: Token))[path].Fields!;
        var plan = Geotag.Plan(fields, GpxTrack.Load(GpxPath()), Kyoto() with { CameraZone = TimeSpan.FromHours(-5), ClockOffset = TimeSpan.FromHours(3) });
        var copy = Path.Combine(fx.NewFolder(), "phone.jpg");
        var edits = new MetadataEdits();
        edits.PerFile[path] = new FileEdits { Set = plan.Set };

        await ExifTool.WriteAsync(exifTool, path, copy, edits.ForFile(path)!, Token);

        var written = await GpsOf(exifTool, copy);
        Assert.Equal(35.005, ParseDegrees(written["GPS:GPSLatitude"]), 4);
        Assert.Equal("00:05:00", written["GPS:GPSTimeStamp"]);
        Assert.Equal("09:05:00", written["ExifIFD:DateTimeOriginal"]);
    }

    [Fact]
    public async Task An_existing_position_is_kept_unless_replace_positions_is_ticked()
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var path = await PhotoAsync(exifTool, "jpg", "2026:06:14 02:02:47");
        await ExifTool.WriteAsync(exifTool, path, path + ".new", new MetadataEdits
        {
            Set = { ["GPS:GPSLatitude"] = ["10"], ["GPS:GPSLatitudeRef"] = ["S"], ["GPS:GPSLongitude"] = ["20"], ["GPS:GPSLongitudeRef"] = ["W"] },
        }, Token);
        File.Move(path + ".new", path, overwrite: true);
        var track = GpxTrack.Load(GpxPath());
        var fields = (await ExifTool.ReadFieldsAsync(exifTool, [path], Geotag.Fields, cancellationToken: Token))[path].Fields!;
        var edits = new MetadataEdits();
        edits.PerFile[path] = new FileEdits { Set = Geotag.Plan(fields, track, Kyoto()).Set };
        Assert.Empty(edits.PerFile[path].Set);

        var replaced = Geotag.Plan(fields, track, Kyoto() with { ReplacePositions = true });
        var copy = Path.Combine(fx.NewFolder(), "replaced.jpg");
        edits.PerFile[path] = new FileEdits { Set = replaced.Set };
        await ExifTool.WriteAsync(exifTool, path, copy, edits.ForFile(path)!, Token);

        var gps = await GpsOf(exifTool, copy);
        Assert.Equal(35.005, ParseDegrees(gps["GPS:GPSLatitude"]), 4);
        Assert.StartsWith("N", gps["GPS:GPSLatitudeRef"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_large_batch_of_photos_and_a_large_track_are_matched_quickly()
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var path = await PhotoAsync(exifTool, "jpg", "2026:06:14 02:02:47");
        var folder = fx.NewFolder();
        var photos = new List<string>();
        for (var i = 0; i < 120; i++)
        {
            var copy = Path.Combine(folder, $"p{i:000}.jpg");
            File.Copy(path, copy);
            photos.Add(copy);
        }
        var bigGpx = Path.Combine(folder, "big.gpx");
        using (var writer = new StreamWriter(bigGpx))
        {
            writer.WriteLine("<gpx><trk><trkseg>");
            for (var i = 0; i < 20_000; i++)
                writer.WriteLine($"""<trkpt lat="{35 + i * 0.00001:0.#####}" lon="135"><time>{new DateTime(2026, 6, 13, 20, 0, 0, DateTimeKind.Utc).AddSeconds(i):yyyy-MM-ddTHH:mm:ssZ}</time></trkpt>""");
            writer.WriteLine("</trkseg></trk></gpx>");
        }
        var track = GpxTrack.Load(bigGpx);
        var fields = (await ExifTool.ReadFieldsAsync(exifTool, [path], Geotag.Fields, cancellationToken: Token))[path].Fields!;
        Assert.Equal(20_000, track.PointCount);
        foreach (var photo in photos)
        {
            var plan = Geotag.Plan(fields, track, Kyoto());
            Assert.Equal(GeotagSkip.None, plan.Skip);
            Assert.NotNull(plan.Position);
        }
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), $"120 photos & 20,000 track points took {clock.Elapsed}");
    }

    private static double ParseDegrees(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, @"([0-9]+) deg ([0-9]+)' ([0-9.]+)""");
        return double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
               + double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) / 60
               + double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture) / 3600;
    }
}
