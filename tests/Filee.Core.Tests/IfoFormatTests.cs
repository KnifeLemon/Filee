// DVD-Video folder index (.ifo, #2173): read-only video format in the legacy field, learned by existing libraries on
// schema 122 without taking custom claims, plus VIDEO_TS folder resolution and multi-IFO collapsing.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class IfoFormatTests
{
    [Theory]
    [InlineData("VIDEO_TS.IFO")]
    [InlineData("vts_01_0.ifo")]
    public void Ifo_files_are_read_only_video_formats_in_legacy(string name)
    {
        var format = FormatRegistry.Detect(name);
        Assert.NotNull(format);
        Assert.Equal(("ifo", "DVD-Video folder (IFO)", FormatCategory.Video, false), (format.Id, format.DisplayName, format.Category, format.Writable));
        Assert.Equal(FormatGrade.Legacy, FormatFields.GradeOf(format));
        Assert.Equal(["legacy"], FormatFields.Of(format).Select(f => f.Id));
        Assert.Equal("video", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Existing_libraries_learn_ifo_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var video = profiles.Single(p => p.Id == "video");
        video.Extensions.Remove("ifo");

        Assert.True(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.Contains("ifo", video.Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(122, presets, profiles));

        video.Extensions.Remove("ifo");
        profiles.Insert(0, new ToolbarProfile { Id = "my-dvd", Name = "DVD", Extensions = ["IFO"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.DoesNotContain("ifo", video.Extensions, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("my-dvd", ProfileSelector.Select(profiles, ["VIDEO_TS.IFO"])?.Id);
    }

    [Fact]
    public void Saved_libraries_learn_ifo_once()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        store.Settings.SchemaVersion = 121;
        foreach (var profile in store.Profiles)
            profile.Extensions.Remove("ifo");
        store.SaveLibrary();
        store.SaveSettings();

        var upgraded = new UserDataStore(dir.Path);
        upgraded.Load();
        var video = upgraded.Profiles.Single(p => p.Id == "video").Extensions;
        Assert.Contains("ifo", video);
        Assert.Equal(AppSettings.CurrentSchemaVersion, upgraded.Settings.SchemaVersion);

        video.Remove("ifo");
        upgraded.SaveLibrary();
        upgraded.SaveSettings();
        var reloaded = new UserDataStore(dir.Path);
        reloaded.Load();
        Assert.DoesNotContain("ifo", reloaded.Profiles.Single(p => p.Id == "video").Extensions);
    }

    [Fact]
    public void Dvd_video_folders_resolve_to_video_ts_ifo()
    {
        using var dir = new TempDir();
        var disc = Directory.CreateDirectory(Path.Combine(dir.Path, "MyMovie")).FullName;
        var videoTs = Directory.CreateDirectory(Path.Combine(disc, "video_ts")).FullName;
        Directory.CreateDirectory(Path.Combine(disc, "AUDIO_TS"));
        File.WriteAllBytes(Path.Combine(disc, ".DS_Store"), [1]);
        var ifo = Path.Combine(videoTs, "Video_Ts.Ifo");
        File.WriteAllBytes(ifo, [1, 2, 3]);

        // Both VIDEO_TS itself and the copied disc folder resolve to the exact on-disk VIDEO_TS.IFO.
        Assert.True(DvdVideoFolders.TryFindIfo(videoTs, out var fromVideoTs));
        Assert.Equal(ifo, fromVideoTs);
        Assert.True(DvdVideoFolders.TryFindIfo(disc, out var fromDisc));
        Assert.Equal(ifo, fromDisc);

        // A folder holding other files beside VIDEO_TS is not treated as a copied disc.
        File.WriteAllText(Path.Combine(disc, "notes.txt"), "extra");
        Assert.False(DvdVideoFolders.TryFindIfo(disc, out _));

        // A VIDEO_TS folder without VIDEO_TS.IFO does not resolve.
        var emptyVideoTs = Directory.CreateDirectory(Path.Combine(dir.Path, "Empty", "VIDEO_TS")).FullName;
        Assert.False(DvdVideoFolders.TryFindIfo(emptyVideoTs, out _));

        // An ordinary folder stays a folder.
        var plain = Directory.CreateDirectory(Path.Combine(dir.Path, "Docs")).FullName;
        File.WriteAllText(Path.Combine(plain, "a.txt"), "hello");
        Assert.False(DvdVideoFolders.TryFindIfo(plain, out _));
    }

    [Fact]
    public void Multiple_files_from_one_video_ts_folder_collapse_to_one_ifo()
    {
        using var dir = new TempDir();
        var disc1 = Directory.CreateDirectory(Path.Combine(dir.Path, "Disc1", "VIDEO_TS")).FullName;
        var disc2 = Directory.CreateDirectory(Path.Combine(dir.Path, "Disc2", "VIDEO_TS")).FullName;
        string Touch(string folder, string name)
        {
            var path = Path.Combine(folder, name);
            File.WriteAllBytes(path, [0]);
            return path;
        }
        var vmg1 = Touch(disc1, "VIDEO_TS.IFO");
        var vts1 = Touch(disc1, "VTS_01_0.IFO");
        var vts2 = Touch(disc1, "VTS_02_0.IFO");
        var bup1 = Touch(disc1, "VIDEO_TS.BUP");
        var vob0 = Touch(disc1, "VIDEO_TS.VOB");
        var vob1 = Touch(disc1, "VTS_01_1.VOB");
        var vob2 = Touch(disc1, "VTS_01_2.VOB");
        var readme = Touch(disc1, "readme.txt");
        var vmg2 = Touch(disc2, "VIDEO_TS.IFO");

        // Selecting all files in VIDEO_TS collapses to VIDEO_TS.IFO (preferring it regardless of order).
        Assert.Equal([vmg1], DvdVideoFolders.Collapse([vts1, bup1, vob0, vmg1, vts2, vob1, vob2]));
        // Multiple VTS IFOs without VIDEO_TS.IFO selected collapse to the first one.
        Assert.Equal([vts1], DvdVideoFolders.Collapse([vts1, vts2, vob1]));
        // Standalone VOBs without any IFO stay untouched.
        Assert.Equal([vob1, vob2], DvdVideoFolders.Collapse([vob1, vob2]));
        // Unrelated files in the same folder and IFOs from another disc stay.
        Assert.Equal([vmg1, readme, vmg2], DvdVideoFolders.Collapse([vmg1, vts1, vob1, readme, vmg2]));

        // ConversionJob collapses DVD files for video conversion, but keeps every selected file for zip-all and Copy to folder.
        var mp4 = new ConversionJob([vts1, vmg1, vob1, bup1], new Preset { TargetFormat = "mp4" }, "MP4");
        Assert.Equal([vmg1], mp4.Sources);
        var zipAll = new ConversionJob([vts1, vmg1, vob1], new Preset { TargetFormat = "zip", Archive = { CombineIntoOne = true } }, "One ZIP");
        Assert.Equal([vts1, vmg1, vob1], zipAll.Sources);
        // One ZIP per file packs each of them too, not just the index.
        var zipEach = new ConversionJob([vts1, vmg1, vob1], new Preset { TargetFormat = "zip", Archive = { CombineIntoOne = false } }, "ZIP");
        Assert.Equal([vts1, vmg1, vob1], zipEach.Sources);
        var copy = new ConversionJob([vts1, vmg1, vob1], BuiltInData.CreatePresets().Single(p => p.IsCopyToFolder), "Copy");
        Assert.Equal([vts1, vmg1, vob1], copy.Sources);
    }

    [Fact]
    public async Task Converting_a_dvd_folder_never_moves_only_its_index_to_the_trash()
    {
        using var dir = new TempDir();
        var ifo = dir.File("VIDEO_TS.IFO");
        var film = dir.File("VTS_01_1.VOB");
        var moved = new List<string>();
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("fake", new ConversionEdge("ifo", "mp4"))]),
            moveToTrash: path => { moved.Add(path); return null; });
        var job = new ConversionJob([ifo, film], new Preset { TargetFormat = "mp4", Output = { TrashOriginalAfterConvert = true } }, "MP4");

        await queue.RunAsync(job);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Empty(moved);
        Assert.False(Assert.Single(job.Files).OriginalInTrash);
        Assert.True(File.Exists(ifo));
    }

    [Fact]
    public void A_percentage_limit_counts_the_film_beside_the_index()
    {
        using var dir = new TempDir();
        var ifo = dir.File("VIDEO_TS.IFO", new string('i', 1_000));
        dir.File("VTS_01_1.VOB", new string('v', 60_000));
        dir.File("vts_01_2.vob", new string('v', 39_000));
        dir.File("VIDEO_TS.BUP", new string('b', 1_000)); // a copy of the index: not part of the film

        Assert.Equal(50_000, SizeLimit.ForVideo(new MediaOptions { MaxSizePercent = 50 }, ifo));
        Assert.Equal(50_000, SizeLimit.ForVideo(new MediaOptions { MaxSizePercent = 50 }, [ifo]));
    }
}
