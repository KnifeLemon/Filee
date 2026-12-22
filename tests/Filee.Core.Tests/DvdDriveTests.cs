// A DVD in the drive (#1606): the root of a mounted disc that holds VIDEO_TS converts as its VIDEO_TS.IFO, whatever else
// lies beside it; the film is named after the disc's volume label and, the disc being read-only, saved in the folder
// the app or the command line gives. A folder on a hard disk keeps the rules of DVD folders.

using Filee.Core.Formats;
using Filee.Core.Presets;

namespace Filee.Core.Tests;

public class DvdDriveTests
{
    /// <summary>A disc's root with VIDEO_TS and what DVD authoring tools put beside it.</summary>
    private static (string Root, string Ifo) Disc(TempDir dir)
    {
        var root = Directory.CreateDirectory(Path.Combine(dir.Path, "drive")).FullName;
        var videoTs = Directory.CreateDirectory(Path.Combine(root, "VIDEO_TS")).FullName;
        Directory.CreateDirectory(Path.Combine(root, "AUDIO_TS"));
        Directory.CreateDirectory(Path.Combine(root, "PC Extras"));
        File.WriteAllText(Path.Combine(root, "autorun.inf"), "[autorun]");
        File.WriteAllBytes(Path.Combine(root, "disc.ico"), [0]);
        var ifo = Path.Combine(videoTs, "VIDEO_TS.IFO");
        File.WriteAllBytes(ifo, [0]);
        File.WriteAllBytes(Path.Combine(videoTs, "VTS_01_0.IFO"), [0]);
        File.WriteAllBytes(Path.Combine(videoTs, "VTS_01_1.VOB"), [0]);
        return (root, ifo);
    }

    [Fact]
    public void A_disc_in_the_drive_resolves_to_its_video_ts_ifo_beside_other_files()
    {
        using var dir = new TempDir();
        var (root, ifo) = Disc(dir);

        // On a hard disk, a folder with other files beside VIDEO_TS is not taken for a copied disc.
        Assert.False(DvdVideoFolders.TryFindIfo(root, out _));
        Assert.Null(DvdVideoFolders.DiscIfo(root));
        Assert.Null(DvdVideoFolders.DiscAt(root));

        using (DvdVideoFolders.UseDiscs(new DvdVideoFolders.Disc(root, "MY_FILM")))
        {
            Assert.True(DvdVideoFolders.TryFindIfo(root, out var found));
            Assert.Equal(ifo, found);
            Assert.Equal(ifo, DvdVideoFolders.DiscIfo(root));
            // Dropped with a trailing separator, as Explorer hands a drive over ("D:\").
            Assert.Equal(ifo, DvdVideoFolders.DiscIfo(root + Path.DirectorySeparatorChar));
            Assert.Equal("MY_FILM", DvdVideoFolders.DiscAt(root)?.Label);
            // Only the disc's root: VIDEO_TS itself is a DVD folder as before, another folder of the disc nothing.
            Assert.Null(DvdVideoFolders.DiscIfo(Path.Combine(root, "VIDEO_TS")));
            Assert.Null(DvdVideoFolders.DiscIfo(Path.Combine(root, "PC Extras")));
        }
    }

    [Fact]
    public void A_disc_without_a_dvd_video_title_is_not_a_dvd()
    {
        using var dir = new TempDir();
        var root = Directory.CreateDirectory(Path.Combine(dir.Path, "photos-cd")).FullName;
        File.WriteAllText(Path.Combine(root, "autorun.inf"), "[autorun]");
        var empty = Directory.CreateDirectory(Path.Combine(dir.Path, "empty-video-ts")).FullName;
        Directory.CreateDirectory(Path.Combine(empty, "VIDEO_TS"));

        using var discs = DvdVideoFolders.UseDiscs(new DvdVideoFolders.Disc(root, "PHOTOS"), new DvdVideoFolders.Disc(empty, "EMPTY"));
        Assert.Null(DvdVideoFolders.DiscIfo(root));
        Assert.False(DvdVideoFolders.TryFindIfo(root, out _));
        Assert.Null(DvdVideoFolders.DiscIfo(empty));
        Assert.False(DvdVideoFolders.TryFindIfo(empty, out _));
    }

    [Fact]
    public void Only_an_ifo_in_the_video_ts_folder_of_a_disc_is_read_from_the_drive()
    {
        using var dir = new TempDir();
        var (root, ifo) = Disc(dir);
        var copy = Directory.CreateDirectory(Path.Combine(dir.Path, "copy", "VIDEO_TS")).FullName;
        var copied = Path.Combine(copy, "VIDEO_TS.IFO");
        File.WriteAllBytes(copied, [0]);

        using var discs = DvdVideoFolders.UseDiscs(new DvdVideoFolders.Disc(root, "MY_FILM"));
        Assert.Equal("MY_FILM", DvdVideoFolders.DiscOf(ifo)?.Label);
        Assert.Equal("MY_FILM", DvdVideoFolders.DiscOf(Path.Combine(root, "VIDEO_TS", "VTS_01_0.IFO"))?.Label);
        Assert.Null(DvdVideoFolders.DiscOf(Path.Combine(root, "VIDEO_TS", "VTS_01_1.VOB")));
        Assert.Null(DvdVideoFolders.DiscOf(copied));
        Assert.Null(DvdVideoFolders.DiscOf("film.ifo"));
    }

    [Fact]
    public void The_film_of_a_disc_is_named_after_its_label_and_saved_in_the_folder_given()
    {
        using var dir = new TempDir();
        var (root, ifo) = Disc(dir);
        var downloads = Directory.CreateDirectory(Path.Combine(dir.Path, "Downloads")).FullName;
        var copied = Directory.CreateDirectory(Path.Combine(dir.Path, "copy", "VIDEO_TS")).FullName;
        var other = Path.Combine(copied, "VIDEO_TS.IFO");
        var preset = new Preset { TargetFormat = "mkv" };

        using var discs = DvdVideoFolders.UseDiscs(new DvdVideoFolders.Disc(root, "MY FILM: Part 1"));
        // Nothing on a disc: the same preset.
        Assert.Same(preset, DvdVideoFolders.ForDiscs(preset, [other], downloads));

        var applied = DvdVideoFolders.ForDiscs(preset, [ifo, other], downloads);
        Assert.Null(preset.Output.SourceNames);
        Assert.Equal(downloads, Assert.Single(applied.Output.SourceFolders!).Value);
        var tokens = new OutputPathResolver.Tokens(ifo, "MKV", 1, DateTime.Now);
        // The label goes through the file name rules like any name (":" isn't allowed on Windows).
        Assert.Equal(Path.Combine(downloads, "MY FILM_ Part 1.mkv"), OutputPathResolver.Resolve(applied.Output, tokens, "mkv", _ => false));
        // A copied DVD folder keeps its place and name.
        Assert.Equal(Path.Combine(copied, "VIDEO_TS.mkv"),
            OutputPathResolver.Resolve(applied.Output, tokens with { SourcePath = other }, "mkv", _ => false));

        // A name pattern and a subfolder use the label too; the save dialog suggests it.
        applied.Output.FileNamePattern = "{name} ({preset})";
        applied.Output.Location = OutputLocation.Subfolder;
        applied.Output.SubfolderName = "{name}";
        Assert.Equal(Path.Combine(downloads, "MY FILM_ Part 1", "MY FILM_ Part 1 (MKV).mkv"),
            OutputPathResolver.Resolve(applied.Output, tokens, "mkv", _ => false));
        Assert.Equal("MY FILM_ Part 1 (MKV).mkv", AskedLocation.SuggestedName(applied, "MKV", ifo));

        // Set per job: never saved with the preset.
        var json = System.Text.Json.JsonSerializer.Serialize(applied.Output);
        Assert.DoesNotContain("SourceNames", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("MY FILM", json, StringComparison.Ordinal);
    }

    [Fact]
    public void A_disc_keeps_a_folder_a_shortcut_gave_to_other_files()
    {
        using var dir = new TempDir();
        var (root, ifo) = Disc(dir);
        var desktop = Path.Combine(dir.Path, "Desktop");
        var picture = Path.Combine(dir.Path, "photo.jpg");
        var preset = new Preset { TargetFormat = "mp4", Output = { SourceFolders = new Dictionary<string, string> { [picture] = desktop } } };

        using var discs = DvdVideoFolders.UseDiscs(new DvdVideoFolders.Disc(root, DvdVideoFolders.UnlabeledDisc));
        var applied = DvdVideoFolders.ForDiscs(preset, [ifo, picture], "out");
        Assert.Equal(desktop, applied.Output.SourceFolders![picture]);
        Assert.Equal(Path.GetFullPath("out"), Path.GetFullPath(applied.Output.SourceFolders![ifo]));
        Assert.Equal("DVD", applied.Output.SourceNames![ifo]);
    }
}
