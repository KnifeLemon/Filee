// "Shift dates" (#2094) with a real ExifTool: the dates of many photos read in one run whatever their names, each
// photo's own new dates written into a copy of every kind of photo ExifTool writes (JPEG, PNG, TIFF, WebP, HEIC and
// camera RAW), read back and checked as dates, and a photo the job has no values for, or a value ExifTool would store
// otherwise, failing instead of being written as something else. Named "…MetadataTests" so CI's Linux job, which runs
// the Perl ExifTool Filee pins, takes it. HEIC and RAW come from ExifTool's own sample files, beside the ExifTool the
// tests use (the Perl distribution has them; the Windows one doesn't, and skips those).

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Metadata;
using ImageMagick;

namespace Filee.Engines.Tests;

public class ShiftDatesMetadataTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly TimeSpan Camera = new(7, 2, 13);

    private static readonly DateShiftSettings ToKyoto = new()
    {
        Mode = DateShiftMode.MoveBy,
        Amount = Camera,
        WriteZone = true,
        Zone = TimeSpan.FromHours(9),
    };

    /// <summary>A small <paramref name="format"/> picture with a camera's dates, as ExifTool writes them.</summary>
    private async Task<string> PhotoAsync(string exifTool, string format, string name = "photo")
    {
        var folder = fx.NewFolder();
        var plain = Path.Combine(folder, $"plain.{format}");
        using (var image = new MagickImage(new MagickColor("#3C7AC8"), 64, 48))
            image.Write(plain, format switch { "png" => MagickFormat.Png, "tiff" => MagickFormat.Tiff, "webp" => MagickFormat.WebP, _ => MagickFormat.Jpeg });
        var path = Path.Combine(folder, $"{name}.{format}");
        await ExifTool.WriteAsync(exifTool, plain, path, Dated(), Token);
        File.Delete(plain);
        return path;
    }

    private static MetadataEdits Dated(string taken = "2026:06:14 02:31:05")
    {
        var edits = new MetadataEdits();
        edits.Set["ExifIFD:DateTimeOriginal"] = [taken];
        edits.Set["ExifIFD:CreateDate"] = [taken];
        edits.Set["IFD0:ModifyDate"] = [taken];
        edits.Set["XMP-xmp:CreateDate"] = [taken + "+02:00"];
        return edits;
    }

    /// <summary>A copy of one of ExifTool's sample files: skipped where the ExifTool in use has none.</summary>
    private string SampleOrSkip(string exifTool, string name)
    {
        var sample = Path.Combine(Path.GetDirectoryName(exifTool)!, "t", "images", name);
        if (!File.Exists(sample))
            Assert.Skip($"No {name} beside this ExifTool (the Perl distribution has ExifTool's sample files).");
        var copy = Path.Combine(fx.NewFolder(), name);
        File.Copy(sample, copy);
        return copy;
    }

    private static async Task<IReadOnlyDictionary<string, string>> DatesOf(string exifTool, string path)
    {
        var read = await ExifTool.ReadFieldsAsync(exifTool, [path], DateShift.Fields, cancellationToken: Token);
        var (fields, error) = read[path];
        Assert.Null(error);
        return fields!;
    }

    [Fact]
    public async Task Dates_of_many_photos_are_read_in_one_go_whatever_their_names()
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var first = await PhotoAsync(exifTool, "jpg");
        var folder = Path.GetDirectoryName(first)!;
        // More than one run takes (100), and names a command line or ExifTool could take otherwise.
        List<string> names = [.. Enumerable.Range(0, 150).Select(i => $"p{i:000}.jpg"), "日本 é.jpg", "50% off.jpg", "-o x.jpg", "a,b;c'd.jpg"];
        // Windows takes neither in a name.
        if (!OperatingSystem.IsWindows())
            names.AddRange(["two\nlines.jpg", "say \"cheese\".jpg"]);
        var paths = names.Select(n => Path.Combine(folder, n)).ToList();
        foreach (var path in paths)
            File.Copy(first, path);
        var broken = Path.Combine(folder, "broken.jpg");
        // Bytes ExifTool can't make out: its own "File format error" (text it would read as a text file, with no
        // dates).
        await File.WriteAllBytesAsync(broken, new byte[64], Token);
        var gone = Path.Combine(folder, "gone.jpg");
        var progress = new List<int>();

        var read = await ExifTool.ReadFieldsAsync(exifTool, [.. paths, broken, gone], DateShift.Fields, new SyncProgress(progress.Add), Token);

        Assert.Equal(paths.Count + 2, read.Count);
        Assert.All(paths, path =>
        {
            var (fields, error) = read[path];
            Assert.Null(error);
            Assert.Equal("2026:06:14 02:31:05", fields!["ExifIFD:DateTimeOriginal"]);
            Assert.Equal("2026:06:14 02:31:05+02:00", fields["XMP-xmp:CreateDate"]);
        });
        Assert.NotNull(read[broken].Error);
        Assert.Null(read[broken].Fields);
        Assert.NotNull(read[gone].Error);
        Assert.Equal(paths.Count + 2, progress[^1]);
        Assert.True(progress.Count >= 2, "one report per run");
    }

    [Fact]
    public async Task A_file_that_fails_its_run_leaves_the_others_read()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("A stand-in ExifTool here is a shell script.");
            return;
        }
        // A stand-in ExifTool that stops part way through its output whenever p013 is among its files, and gives every
        // other file a date. It takes its files from the argument file (-@) too, as ExifTool does: a test of file names
        // in MetadataTests puts them there for a while, and the setting is the whole process's.
        var folder = fx.NewFolder();
        var exifTool = Path.Combine(folder, "exiftool");
        await File.WriteAllTextAsync(exifTool, """
            #!/bin/sh
            out='['; sep=''
            add() {
              case "$1" in
                *p013.jpg) echo '[{'; exit 0;;
                *.jpg) out="$out$sep{\"SourceFile\":\"$1\",\"ExifIFD:DateTimeOriginal\":\"2026:06:14 10:00:00\"}"; sep=',';;
              esac
            }
            file=''
            for a in "$@"; do
              if [ -n "$file" ]; then
                while IFS= read -r line; do add "$line"; done < "$a"
              fi
              file=''; [ "$a" = '-@' ] && file=yes
              add "$a"
            done
            echo "$out]"

            """, Token);
        File.SetUnixFileMode(exifTool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var paths = Enumerable.Range(0, 101).Select(i => Path.Combine(folder, $"p{i:000}.jpg")).ToList();
        foreach (var path in paths)
            await File.WriteAllBytesAsync(path, [], Token);

        var counts = new List<int>();

        var read = await ExifTool.ReadFieldsAsync(exifTool, paths, DateShift.Fields, new SyncProgress(counts.Add), Token);

        Assert.Equal(101, read.Count);
        // The count moves on while the failed run is read again a file to a run.
        Assert.Equal([.. Enumerable.Range(1, 101)], counts);
        Assert.Equal("ExifTool stopped part way through the files' fields.", read[paths[13]].Error);
        Assert.All(paths.Where(path => path != paths[13]), path => Assert.Equal("2026:06:14 10:00:00", read[path].Fields?["ExifIFD:DateTimeOriginal"]));
    }

    [Fact]
    public async Task Reading_stops_when_cancelled()
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var path = await PhotoAsync(exifTool, "jpg");
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExifTool.ReadFieldsAsync(exifTool, [path], DateShift.Fields, cancellationToken: cancel.Token));
    }

    [Fact]
    public async Task Cancel_stops_a_read_that_is_running()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("A stand-in ExifTool here is a shell script.");
            return;
        }
        // A stand-in ExifTool that takes a minute over its files.
        var folder = fx.NewFolder();
        var exifTool = Path.Combine(folder, "exiftool");
        await File.WriteAllTextAsync(exifTool, "#!/bin/sh\nsleep 60\necho '[]'\n", Token);
        File.SetUnixFileMode(exifTool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var path = Path.Combine(folder, "photo.jpg");
        await File.WriteAllBytesAsync(path, [], Token);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var clock = System.Diagnostics.Stopwatch.StartNew();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExifTool.ReadFieldsAsync(exifTool, [path, path + "2"], DateShift.Fields, cancellationToken: cancel.Token));

        // The half second before the cancel and the stop: 0.6 s measured; three allow for a loaded machine.
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"stopped after {clock.Elapsed}");
    }

    [Fact]
    public async Task Each_photo_gets_its_own_dates()
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var converter = fx.Converters.OfType<ExifToolConverter>().Single();
        Assert.SkipUnless(fx.Catalog.StatusOf(converter).IsAvailable, "Filee doesn't find this ExifTool (Settings → Engines).");
        var folder = fx.NewFolder();
        var times = new[] { "2026:06:14 02:31:05", "2026:06:14 05:40:51", "2026:06:15 23:20:00" };
        var photos = new List<string>();
        for (var i = 0; i < times.Length; i++)
        {
            var source = await PhotoAsync(exifTool, "jpg", $"DSC_{i}");
            var path = Path.Combine(folder, Path.GetFileName(source));
            await ExifTool.WriteAsync(exifTool, source, path, Dated(times[i]), Token);
            photos.Add(path);
        }
        var before = await ExifTool.ReadFieldsAsync(exifTool, photos, DateShift.Fields, cancellationToken: Token);
        var edits = new MetadataEdits();
        foreach (var path in photos)
            edits.PerFile[path] = new FileEdits { Set = DateShift.Plan(before[path].Fields!, ToKyoto, Camera).Set };
        var tool = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.ShiftDatesId);
        var pixels = photos.Select(Pixels).ToList();

        var job = await fx.ConvertAsync(photos, MetadataTool.ConversionOf(tool, edits, replaceOriginal: false));

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var copies = job.Files.Select(f => Assert.Single(f.Outputs)).ToList();
        Assert.Equal(["DSC_0_shifted.jpg", "DSC_1_shifted.jpg", "DSC_2_shifted.jpg"], copies.Select(Path.GetFileName));
        string[] expected = ["2026:06:14 09:33:18", "2026:06:14 12:43:04", "2026:06:16 06:22:13"];
        for (var i = 0; i < copies.Count; i++)
        {
            var dates = await DatesOf(exifTool, copies[i]);
            Assert.Equal(expected[i], dates["ExifIFD:DateTimeOriginal"]);
            Assert.Equal(expected[i], dates["ExifIFD:CreateDate"]);
            Assert.Equal(expected[i], dates["IFD0:ModifyDate"]);
            Assert.Equal("+09:00", dates["ExifIFD:OffsetTimeOriginal"]);
            Assert.Equal(expected[i] + "+09:00", dates["XMP-xmp:CreateDate"]);
            Assert.Equal(pixels[i], Pixels(copies[i]));
            // The original as it was.
            Assert.Equal(times[i], (await DatesOf(exifTool, photos[i]))["ExifIFD:DateTimeOriginal"]);
        }
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("tiff")]
    [InlineData("webp")]
    [InlineData("QuickTime.heic")]
    [InlineData("DNG.dng")]
    [InlineData("Nikon.nef")]
    [InlineData("CanonRaw.cr2")]
    [InlineData("CanonRaw.cr3")]
    public async Task Dates_are_written_into_each_kind_of_photo_as_planned(string kind)
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var source = kind.Contains('.') ? SampleOrSkip(exifTool, kind) : await PhotoAsync(exifTool, kind);
        // ExifTool's HEIC sample has no dates of its own: it gets the camera's first.
        if ((await DatesOf(exifTool, source)).Count == 0)
        {
            var dated = Path.Combine(fx.NewFolder(), Path.GetFileName(source));
            await ExifTool.WriteAsync(exifTool, source, dated, Dated(), Token);
            source = dated;
        }
        var fields = await DatesOf(exifTool, source);
        var plan = DateShift.Plan(fields, ToKyoto, Camera);
        Assert.True(plan.Changes);
        var edits = new MetadataEdits();
        edits.PerFile[source] = new FileEdits { Set = plan.Set };
        var copy = Path.Combine(fx.NewFolder(), Path.GetFileName(source));

        await ExifTool.WriteAsync(exifTool, source, copy, edits.ForFile(source)!, Token);

        var written = await DatesOf(exifTool, copy);
        Assert.All(plan.Set, e => Assert.True(DateValue.SameAs(e.Value[0], written[e.Key]) || e.Value[0] == written[e.Key],
            $"{e.Key}: asked {e.Value[0]}, read {written[e.Key]}"));
        // What the plan left alone is as it was.
        Assert.All(fields.Where(f => !plan.Set.ContainsKey(f.Key)), f => Assert.Equal(f.Value, written[f.Key]));
        Assert.Equal(plan.After!.Value.Clock, DateShift.TakenOf(written)!.Value.Clock);
    }

    [Theory]
    // Into Kyoto's zone, written: every copy says +09:00.
    [InlineData(false, "2026:06:14 09:33:18", "09:33:18+09:00", "2026:06:14", "+09:00")]
    // Back over midnight, zones as they are: the IPTC dates and the day without a time move to the 13th.
    [InlineData(true, "2026:06:13 23:31:05", "23:31:05+02:00", "2026:06:13", "+02:00")]
    public async Task Every_copy_of_a_date_moves_together_and_the_rest_is_left_alone(bool back, string clock, string iptcTime, string day, string zone)
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var source = await PhotoAsync(exifTool, "jpg");
        var path = Path.Combine(fx.NewFolder(), "every copy.jpg");
        // A photo with every copy a date can have (as Lightroom and a phone write them), sub-seconds, and the GPS's own
        // date and place, which say UTC and are never moved.
        var every = new MetadataEdits
        {
            Set =
            {
                ["ExifIFD:OffsetTimeOriginal"] = ["+02:00"], ["ExifIFD:OffsetTimeDigitized"] = ["+02:00"], ["ExifIFD:OffsetTime"] = ["+02:00"],
                ["ExifIFD:SubSecTimeOriginal"] = ["25"], ["XMP-exif:DateTimeOriginal"] = ["2026:06:14 02:31:05.25+02:00"],
                ["IPTC:DateCreated"] = ["2026:06:14"], ["IPTC:TimeCreated"] = ["02:31:05+02:00"],
                ["IPTC:DigitalCreationDate"] = ["2026:06:14"], ["IPTC:DigitalCreationTime"] = ["02:31:05+02:00"],
                ["XMP-photoshop:DateCreated"] = ["2026:06:14"], ["XMP-xmp:ModifyDate"] = ["2026:06:14 02:31:05+02:00"],
                ["GPS:GPSDateStamp"] = ["2026:06:14"], ["GPS:GPSTimeStamp"] = ["00:31:05"], ["GPS:GPSLatitude"] = ["35.0116"],
                ["GPS:GPSLatitudeRef"] = ["N"],
            },
        };
        await ExifTool.WriteAsync(exifTool, source, path, every, Token);
        string[] untouched = ["ExifIFD:SubSecTimeOriginal", "GPS:GPSDateStamp", "GPS:GPSTimeStamp", "GPS:GPSLatitude"];
        var kept = (await ExifTool.ReadFieldsAsync(exifTool, [path], untouched, cancellationToken: Token))[path].Fields!;
        var settings = back ? new DateShiftSettings { Mode = DateShiftMode.MoveBy, Amount = -TimeSpan.FromHours(3) } : ToKyoto;
        var plan = DateShift.Plan(await DatesOf(exifTool, path), settings, settings.Amount);
        var edits = new MetadataEdits();
        edits.PerFile[path] = new FileEdits { Set = plan.Set };
        var copy = Path.Combine(fx.NewFolder(), "every copy.jpg");

        await ExifTool.WriteAsync(exifTool, path, copy, edits.ForFile(path)!, Token);

        var dates = await DatesOf(exifTool, copy);
        foreach (var key in new[] { "ExifIFD:DateTimeOriginal", "ExifIFD:CreateDate", "IFD0:ModifyDate" })
            Assert.Equal(clock, dates[key]);
        Assert.Equal(clock + ".25" + zone, dates["XMP-exif:DateTimeOriginal"]);
        Assert.Equal(clock + zone, dates["XMP-xmp:ModifyDate"]);
        Assert.Equal(clock + zone, dates["XMP-xmp:CreateDate"]);
        Assert.Equal(day, dates["IPTC:DateCreated"]);
        Assert.Equal(iptcTime, dates["IPTC:TimeCreated"]);
        Assert.Equal(day, dates["IPTC:DigitalCreationDate"]);
        Assert.Equal(iptcTime, dates["IPTC:DigitalCreationTime"]);
        Assert.Equal(day, dates["XMP-photoshop:DateCreated"]);
        Assert.Equal(zone, dates["ExifIFD:OffsetTimeOriginal"]);
        Assert.Equal(zone, dates["ExifIFD:OffsetTime"]);
        Assert.Equal(kept, (await ExifTool.ReadFieldsAsync(exifTool, [copy], untouched, cancellationToken: Token))[copy].Fields!);
    }

    [Fact]
    public async Task A_photo_the_job_has_no_values_for_fails_and_nothing_is_written()
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var converter = fx.Converters.OfType<ExifToolConverter>().Single();
        Assert.SkipUnless(fx.Catalog.StatusOf(converter).IsAvailable, "Filee doesn't find this ExifTool (Settings → Engines).");
        var path = await PhotoAsync(exifTool, "jpg");
        var edits = new MetadataEdits();
        edits.PerFile[Path.Combine(Path.GetDirectoryName(path)!, "other.jpg")] = new FileEdits { Set = { ["ExifIFD:DateTimeOriginal"] = ["2026:06:14 09:33:18"] } };
        var tool = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.ShiftDatesId);

        var job = await fx.ConvertAsync([path], MetadataTool.ConversionOf(tool, edits, replaceOriginal: false));

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Contains("No metadata changes to write for this file", file.ErrorDetail, StringComparison.Ordinal);
        Assert.Empty(job.Outputs);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_photo_changed_since_its_dates_were_read_fails_and_is_left_as_it_is(bool replaceOriginal)
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var converter = fx.Converters.OfType<ExifToolConverter>().Single();
        Assert.SkipUnless(fx.Catalog.StatusOf(converter).IsAvailable, "Filee doesn't find this ExifTool (Settings → Engines).");
        var path = await PhotoAsync(exifTool, "jpg");
        var edits = new MetadataEdits();
        edits.PerFile[path] = new FileEdits { Set = { ["ExifIFD:DateTimeOriginal"] = ["2026:06:14 09:33:18"] }, ReadAs = FileVersion.Of(path) };
        // Another job (or app) writes the photo after its dates were read.
        await ExifTool.WriteAsync(exifTool, path, path + ".new", new MetadataEdits { Set = { ["XMP-dc:Title"] = ["Kyoto"] } }, Token);
        File.Move(path + ".new", path, overwrite: true);
        var changed = await File.ReadAllBytesAsync(path, Token);
        var tool = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.ShiftDatesId);

        var job = await fx.ConvertAsync([path], MetadataTool.ConversionOf(tool, edits, replaceOriginal));

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Equal("error.file_changed", file.ErrorKey);
        Assert.Empty(job.Outputs);
        Assert.Equal(changed, await File.ReadAllBytesAsync(path, Token));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_photo_whose_dates_changed_with_its_size_and_time_put_back_fails_and_is_left_as_it_is(bool replaceOriginal)
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var converter = fx.Converters.OfType<ExifToolConverter>().Single();
        Assert.SkipUnless(fx.Catalog.StatusOf(converter).IsAvailable, "Filee doesn't find this ExifTool (Settings → Engines).");
        var path = await PhotoAsync(exifTool, "jpg");
        var read = FileVersion.Of(path)!.Value;
        var edits = new MetadataEdits();
        edits.PerFile[path] = new FileEdits
        {
            Set = { ["ExifIFD:DateTimeOriginal"] = ["2026:06:14 09:33:18"] },
            ReadAs = read,
            ReadFields = new FieldsRead(DateShift.Fields, await DatesOf(exifTool, path)),
        };
        // Another job shifts the same photo and keeps its dates on disk: a date over a date keeps the size.
        await ExifTool.WriteAsync(exifTool, path, path + ".new", Dated("2026:06:14 04:31:05"), Token);
        File.Move(path + ".new", path, overwrite: true);
        File.SetLastWriteTimeUtc(path, read.LastWriteUtc);
        Assert.Equal(read, FileVersion.Of(path));
        var changed = await File.ReadAllBytesAsync(path, Token);
        var tool = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.ShiftDatesId);

        var job = await fx.ConvertAsync([path], MetadataTool.ConversionOf(tool, edits, replaceOriginal));

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Equal("error.file_changed", file.ErrorKey);
        Assert.Empty(job.Outputs);
        Assert.Equal(changed, await File.ReadAllBytesAsync(path, Token));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
        // The same photo, its dates as read, is shifted.
        edits.PerFile[path] = new FileEdits
        {
            Set = { ["ExifIFD:DateTimeOriginal"] = ["2026:06:14 09:33:18"] },
            ReadAs = FileVersion.Of(path),
            ReadFields = new FieldsRead(DateShift.Fields, await DatesOf(exifTool, path)),
        };
        var again = await fx.ConvertAsync([path], MetadataTool.ConversionOf(tool, edits, replaceOriginal));
        Assert.Equal(FileState.Done, Assert.Single(again.Files).State);
    }

    [Fact]
    public async Task A_date_read_back_otherwise_fails_the_copy()
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var path = await PhotoAsync(exifTool, "jpg");
        // EXIF has no room for a sub-second: ExifTool stores the date without it, and says nothing.
        var edits = new MetadataEdits();
        edits.PerFile[path] = new FileEdits { Set = { ["ExifIFD:DateTimeOriginal"] = ["2026:06:14 09:33:18.12"] } };
        var copy = Path.Combine(fx.NewFolder(), "copy.jpg");

        var refused = await Assert.ThrowsAsync<MetadataRefusedException>(() => ExifTool.WriteAsync(exifTool, path, copy, edits.ForFile(path)!, Token));

        Assert.Contains("ExifIFD:DateTimeOriginal", refused.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(copy));
        // The Metadata window's own edits are checked as before: there, only that the field is there.
        await ExifTool.WriteAsync(exifTool, path, copy, new MetadataEdits { Set = { ["ExifIFD:DateTimeOriginal"] = ["2026:06:14 09:33:18.12"] } }, Token);
        Assert.True(File.Exists(copy));
    }

    private static byte[] Pixels(string path)
    {
        using var image = new MagickImage(path);
        return image.GetPixels().ToByteArray(PixelMapping.RGB)!;
    }

    /// <summary>Reports on the thread that reports, so the test sees each as it comes.</summary>
    private sealed class SyncProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}
