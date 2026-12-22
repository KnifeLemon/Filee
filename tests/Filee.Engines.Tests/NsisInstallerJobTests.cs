// Setup programs made with NSIS (.exe, #1369) as Filee offers them: Extract and conversion to an archive, as for MSI
// packages, told apart from other programs by their content. Installers are built in code (NsisBuilder); the reader's own
// cases (every compression, hostile headers) are in NsisReaderTests.

using System.IO.Compression;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Archives;
using static Filee.Engines.Tests.ArchiveBuilders;
using static Filee.Engines.Tests.NsisBuilder;

namespace Filee.Engines.Tests;

public sealed class NsisInstallerJobTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly byte[] Profile = Noise(4_000, 5);

    /// <summary>An installer with a program folder, a subfolder, a plug-in and a colour profile for Windows' folder.</summary>
    private string Installer(string name = "Printer Setup.exe", params Op[] more)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, Build(
            [
                new ExtractFile("$PLUGINSDIR\\System.dll", 0),
                new SetOutPath("$INSTDIR"), new ExtractFile("tool.exe", 1),
                new SetOutPath("$INSTDIR\\profiles"), new ExtractFile("paper.icc", 2),
                new WriteUninstaller("$INSTDIR\\uninstall.exe", 3),
                .. more,
            ],
            [Noise(900, 1), Noise(5_000, 2), Profile, [.. "MZ"u8, .. Noise(700, 3)]]));
        return path;
    }

    private static string[] Files(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal)];

    private Task<ConversionJob> ConvertAsync(string source, string target) => fx.ConvertAsync([source], new Preset { TargetFormat = target });

    private static void AssertDone(ConversionJob job) =>
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));

    [Fact]
    public async Task A_setup_program_unpacks_to_a_folder()
    {
        var setup = Installer();
        var job = await ConvertAsync(setup, FormatRegistry.Folder);

        AssertDone(job);
        var folder = Assert.Single(job.Outputs);
        Assert.Equal(Path.Combine(Path.GetDirectoryName(setup)!, "Printer Setup"), folder);
        Assert.Equal(["$PLUGINSDIR/System.dll", "profiles/paper.icc", "tool.exe", "uninstall.exe"], Files(folder));
        Assert.Equal(Profile, File.ReadAllBytes(Path.Combine(folder, "profiles", "paper.icc")));
        Assert.True(File.Exists(setup));
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("7z")]
    [InlineData("tgz")]
    public async Task A_setup_program_becomes_an_archive(string target)
    {
        var job = await ConvertAsync(Installer(), target);

        AssertDone(job);
        var unpacked = await fx.ConvertAsync([job.Outputs.Single()], new Preset { TargetFormat = FormatRegistry.Folder });
        AssertDone(unpacked);
        Assert.Equal(["$PLUGINSDIR/System.dll", "profiles/paper.icc", "tool.exe", "uninstall.exe"], Files(unpacked.Outputs.Single()));
    }

    [Fact]
    public async Task A_program_that_is_no_installer_is_refused()
    {
        var folder = fx.NewFolder();
        var program = Path.Combine(folder, "game.exe");
        File.WriteAllBytes(program, [.. "MZ"u8, .. Noise(200_000, 8)]);
        // The signature in the wrong place is no installer either.
        var library = Path.Combine(folder, "library.dll");
        File.WriteAllBytes(library, [.. "MZ"u8, .. Noise(101, 8), 0xEF, 0xBE, 0xAD, 0xDE, .. "NullsoftInst"u8, .. Noise(600, 8)]);
        var empty = Path.Combine(folder, "settings-only.exe");
        File.WriteAllBytes(empty, Build([new SetOutPath("$INSTDIR")], []));

        foreach (var source in new[] { program, library, empty })
        {
            foreach (var target in new[] { FormatRegistry.Folder, "zip" })
            {
                var job = await ConvertAsync(source, target);
                Assert.Equal((JobState.Failed, ArchiveExtractor.NotAnInstaller), (job.State, job.Files.Single().ErrorKey));
                Assert.Empty(job.Outputs);
            }
        }
        // Nothing half-made is left beside them.
        Assert.Equal(3, Directory.GetFileSystemEntries(folder).Length);
    }

    [Fact]
    public async Task A_cut_or_changed_installer_is_damaged_not_another_kind_of_program()
    {
        var setup = Installer();
        var bytes = File.ReadAllBytes(setup);
        bytes[^40] ^= 0x55;
        File.WriteAllBytes(setup, bytes);

        var job = await ConvertAsync(setup, FormatRegistry.Folder);

        Assert.Equal(JobState.Failed, job.State);
        Assert.NotEqual(ArchiveExtractor.NotAnInstaller, job.Files.Single().ErrorKey);
        Assert.Contains("damaged", job.Files.Single().ErrorDetail, StringComparison.Ordinal);
        Assert.Single(Directory.GetFileSystemEntries(Path.GetDirectoryName(setup)!));
    }

    [Theory]
    [InlineData("..\\..\\outside.txt")]
    [InlineData("$INSTDIR\\..\\outside.txt")]
    [InlineData("C:\\outside.txt")]
    [InlineData("\\\\server\\share\\outside.txt")]
    public async Task Names_that_leave_the_folder_stop_it(string name)
    {
        var setup = Installer("hostile.exe", new ExtractFile(name, 0));
        var folder = Path.GetDirectoryName(setup)!;

        var job = await ConvertAsync(setup, FormatRegistry.Folder);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
        Assert.Equal([setup], Directory.GetFileSystemEntries(folder));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(folder)!, "outside*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Cancelling_leaves_nothing()
    {
        var setup = Installer();
        var work = fx.NewFolder();
        var output = Path.Combine(work, "out");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ArchiveConverter { LocateSevenZip = () => null }.ConvertAsync(
            new ConversionStep(setup, FormatRegistry.Program, FormatRegistry.Folder, new Preset { TargetFormat = FormatRegistry.Folder }, new HwpxAssert.FixedPath(output), work),
            null, cancel.Token));

        Assert.Empty(Directory.GetFileSystemEntries(work));
    }

    [Fact]
    public void Programs_keep_their_icon_routes_and_unpack_only_directly()
    {
        var planner = fx.Catalog.CreatePlanner([]);
        Assert.Equal("magick", Assert.Single(planner.Plan(FormatRegistry.Program, "ico")!.Steps).Converter.Id);
        Assert.Equal("magick", Assert.Single(planner.Plan(FormatRegistry.Program, "png")!.Steps).Converter.Id);
        Assert.Equal("archive", Assert.Single(planner.Plan(FormatRegistry.Program, FormatRegistry.Folder)!.Steps).Converter.Id);
        Assert.Equal("archive", Assert.Single(planner.Plan(FormatRegistry.Program, "zip")!.Steps).Converter.Id);
        Assert.Null(planner.Plan(FormatRegistry.Program, "mrpack"));
    }

    /// <summary>A real installer on this PC against 7-Zip's listing (FILEE_NSIS_INSTALLER, FILEE_7ZIP).</summary>
    [Fact]
    public async Task A_real_installer_unpacks_the_files_7zip_lists()
    {
        var (setup, tool) = (Environment.GetEnvironmentVariable("FILEE_NSIS_INSTALLER"), Environment.GetEnvironmentVariable("FILEE_7ZIP"));
        Assert.SkipUnless(File.Exists(setup) && File.Exists(tool), "set FILEE_NSIS_INSTALLER and FILEE_7ZIP");
        var output = Path.Combine(fx.NewFolder(), "out");
        await new ArchiveConverter { LocateSevenZip = () => null }.ConvertAsync(
            new ConversionStep(setup!, FormatRegistry.Program, FormatRegistry.Folder, new Preset { TargetFormat = FormatRegistry.Folder }, new HwpxAssert.FixedPath(output), fx.NewFolder()),
            null, Ct);
        var listed = (await new SevenZip(tool!).ListAsync(setup!, Ct)).Where(e => !e.IsFolder).Select(e => e.Path.Replace('\\', '/')).ToHashSet();
        Assert.Subset(Files(output).ToHashSet(), listed);
    }
}
