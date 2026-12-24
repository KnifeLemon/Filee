// "Shift dates" (#2094) in the library and the job: a palette tool after Upscale (settings schema 149) on no donut, its
// conversion carries each photo's own values (MetadataEdits.PerFile), which are never saved or shared since they hold
// paths, and the file's dates on disk are set last, on the file in the original's place, over "Keep dates".

using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class ShiftDatesToolTests
{
    private static Preset Tool() => BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.ShiftDatesId);

    private static MetadataEdits PerFile(params (string Path, string Value, DateTime? FileDate)[] files)
    {
        var edits = new MetadataEdits();
        foreach (var (path, value, fileDate) in files)
            edits.PerFile[Path.GetFullPath(path)] = new FileEdits
            {
                Set = { ["ExifIFD:DateTimeOriginal"] = [value] },
                FileDate = fileDate,
                ReadAs = new FileVersion(1, new DateTime(2026, 6, 14, 0, 0, 0, DateTimeKind.Utc)),
            };
        return edits;
    }

    [Fact]
    public void A_new_library_has_the_tool_after_upscale_in_the_palette_only()
    {
        var presets = BuiltInData.CreatePresets();
        var tool = Tool();

        Assert.Equal(BuiltInData.ShiftDatesId, presets[presets.FindIndex(p => p.Id == BuiltInData.UpscaleId) + 1].Id);
        Assert.True(tool.IsShiftDatesTool);
        Assert.False(tool.IsMetadataTool);
        Assert.Equal((PresetKind.Tool, BuiltInData.SameAsSource, "{name}_shifted"), (tool.Kind, tool.TargetFormat, tool.Output.FileNamePattern));
        Assert.All(BuiltInData.CreateProfiles(), p => Assert.DoesNotContain(BuiltInData.ShiftDatesId, p.PresetIds.Concat(p.BackPresetIds ?? [])));
    }

    [Fact]
    public void An_older_library_gets_the_tool_after_upscale_once()
    {
        var presets = BuiltInData.CreatePresets().Where(p => p.Id != BuiltInData.ShiftDatesId).ToList();
        var profiles = BuiltInData.CreateProfiles();

        Assert.True(SettingsMigrations.ApplyToLibrary(148, presets, profiles));
        Assert.Equal(BuiltInData.CreatePresets().Select(p => p.Id), presets.Select(p => p.Id));
        Assert.False(SettingsMigrations.ApplyToLibrary(148, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, presets, profiles));
        Assert.True(AppSettings.CurrentSchemaVersion >= 150);
    }

    [Fact]
    public void A_file_written_or_resized_since_it_was_read_has_changed()
    {
        var folder = Directory.CreateTempSubdirectory("filee-stamp-").FullName;
        try
        {
            var path = Path.Combine(folder, "a.jpg");
            File.WriteAllText(path, "photo");
            var edits = new MetadataEdits();
            edits.PerFile[path] = new FileEdits { ReadAs = FileVersion.Of(path) };

            Assert.NotNull(edits.PerFile[path].ReadAs);
            Assert.False(edits.ChangedSinceRead(path));
            File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(2));
            Assert.True(edits.ChangedSinceRead(path));
            edits.PerFile[path] = new FileEdits { ReadAs = FileVersion.Of(path) };
            var written = File.GetLastWriteTimeUtc(path);
            File.WriteAllText(path, "photo!");
            File.SetLastWriteTimeUtc(path, written);
            Assert.True(edits.ChangedSinceRead(path));
            File.Delete(path);
            Assert.True(edits.ChangedSinceRead(path));
            // A file with no stamp, or none of its own, is not checked.
            Assert.False(new MetadataEdits().ChangedSinceRead(path));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Per_file_values_count_as_edits_survive_a_copy_and_are_never_saved()
    {
        var edits = PerFile(("a.jpg", "2026:06:14 09:33:18", new DateTime(2026, 6, 14, 0, 33, 18, DateTimeKind.Utc)));
        var preset = MetadataTool.ConversionOf(Tool(), edits, replaceOriginal: false);

        Assert.False(edits.IsEmpty);
        Assert.True(preset.EditsMetadata);
        var clone = preset.Clone();
        Assert.Equal(edits.PerFile[Path.GetFullPath("a.jpg")].ReadAs, clone.Metadata!.PerFile[Path.GetFullPath("a.jpg")].ReadAs);
        clone.Metadata!.PerFile[Path.GetFullPath("a.jpg")].Set["ExifIFD:DateTimeOriginal"] = ["changed"];
        Assert.Equal(["2026:06:14 09:33:18"], preset.Metadata!.PerFile[Path.GetFullPath("a.jpg")].Set["ExifIFD:DateTimeOriginal"]);

        var json = JsonSerializer.Serialize(new List<Preset> { preset }, FileeJsonContext.Default.ListPreset);
        Assert.DoesNotContain("perFile", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("a.jpg", json, StringComparison.Ordinal);
        Assert.DoesNotContain("2026:06:14", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Each_file_gets_its_own_values_with_the_jobs_and_another_file_none()
    {
        var edits = PerFile(("a.jpg", "2026:06:14 09:33:18", null), ("b.jpg", "2026:06:15 10:00:00", null));
        edits.Set["XMP-dc:Title"] = ["Kyoto"];

        var a = edits.ForFile("a.jpg")!;
        var b = edits.ForFile(Path.Combine(Path.GetFullPath("."), "b.jpg"))!;

        Assert.Equal(["2026:06:14 09:33:18"], a.Set["ExifIFD:DateTimeOriginal"]);
        Assert.Equal(["2026:06:15 10:00:00"], b.Set["ExifIFD:DateTimeOriginal"]);
        Assert.Equal(["Kyoto"], a.Set["XMP-dc:Title"]);
        Assert.True(a.ExactValues);
        Assert.Empty(a.PerFile);
        Assert.Null(edits.ForFile("c.jpg"));
        // A job without values per file is the same for every file.
        var plain = new MetadataEdits { Set = { ["XMP-dc:Title"] = ["Kyoto"] } };
        Assert.Same(plain, plain.ForFile("c.jpg"));
        Assert.False(plain.ExactValues);
    }

    [Fact]
    public async Task The_file_date_is_set_last_on_the_file_in_the_originals_place()
    {
        using var dir = new TempDir();
        using var bin = new TempDir();
        var source = dir.File("photo.jpg");
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetCreationTimeUtc(source, old);
        File.SetLastWriteTimeUtc(source, old);
        var taken = new DateTime(2026, 6, 14, 0, 33, 18, DateTimeKind.Utc);
        var preset = MetadataTool.ConversionOf(Tool(), PerFile((source, "2026:06:14 09:33:18", taken)), replaceOriginal: true);
        // "Keep dates" would give it the original's: the date asked for wins.
        preset.Output.KeepDates = true;
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("exiftool", new ConversionEdge("jpg", "jpg", Metadata: true))]),
            moveToTrash: path =>
            {
                File.Move(path, Path.Combine(bin.Path, Path.GetFileName(path)));
                return null;
            });
        var job = new ConversionJob([source], preset, "Shift dates");

        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal([source], job.Outputs);
        Assert.Equal(taken, File.GetLastWriteTimeUtc(source));
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            Assert.Equal(taken, File.GetCreationTimeUtc(source));
    }

    [Fact]
    public async Task A_photo_from_the_internet_keeps_its_mark_and_gets_its_date_taken_on_disk()
    {
        // Writing the mark's stream sets the file's modified time on NTFS (measured), so the dates go on after it.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Mark of the Web is a Windows (NTFS) stream.");
        using var dir = new TempDir();
        using var bin = new TempDir();
        var source = dir.File("photo.jpg");
        var mark = MarkOfTheWeb.Internet(new Uri("https://example.com/photo.jpg"));
        Assert.SkipUnless(MarkOfTheWeb.TryWrite(source, mark), "The temp drive holds no NTFS streams.");
        var taken = new DateTime(2026, 6, 14, 0, 33, 18, DateTimeKind.Utc);
        var preset = MetadataTool.ConversionOf(Tool(), PerFile((source, "2026:06:14 09:33:18", taken)), replaceOriginal: true);
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("exiftool", new ConversionEdge("jpg", "jpg", Metadata: true))]),
            moveToTrash: path =>
            {
                File.Move(path, Path.Combine(bin.Path, Path.GetFileName(path)));
                return null;
            });
        var job = new ConversionJob([source], preset, "Shift dates");

        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(mark, MarkOfTheWeb.Read(source));
        Assert.Equal(taken, File.GetLastWriteTimeUtc(source));
        Assert.Equal(taken, File.GetCreationTimeUtc(source));
    }

    [Fact]
    public async Task Without_a_file_date_the_dates_are_left_to_the_output_rule()
    {
        using var dir = new TempDir();
        var source = dir.File("photo.jpg");
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(source, old);
        var preset = MetadataTool.ConversionOf(Tool(), PerFile((source, "2026:06:14 09:33:18", null)), replaceOriginal: false);
        preset.Output.KeepDates = true;
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("exiftool", new ConversionEdge("jpg", "jpg", Metadata: true))]));
        var job = new ConversionJob([source], preset, "Shift dates");

        await queue.RunAsync(job);

        Assert.Equal(old, File.GetLastWriteTimeUtc(Assert.Single(job.Outputs)));
    }
}
