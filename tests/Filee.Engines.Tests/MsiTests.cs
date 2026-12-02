// Windows Installer (.msi, #1960): reads the package's database tables and extracts embedded or neighbouring CABs
// under their real file names and folder layout without invoking Windows Installer.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Archives;
using static Filee.Engines.Tests.ArchiveBuilders;

namespace Filee.Engines.Tests;

public class MsiTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void SkipWithout7Zip()
    {
        var engine = fx.Converters.Single(c => c.Id == "archive");
        Assert.SkipUnless(fx.Catalog.StatusOf(engine).IsAvailable, "7-Zip not found (pwsh build/fetch-engines.ps1 -Only 7zip)");
    }

    private async Task<string> ConvertOkAsync(string source, string presetId)
    {
        var job = await fx.ConvertAsync([source], BuiltInData.CreatePresets().Single(p => p.Id == presetId));
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    [Fact]
    public void CompoundFile_reads_both_mini_and_regular_streams()
    {
        var dir = fx.NewFolder();
        var path = Path.Combine(dir, "sample.cfb");
        var small = "hello mini stream"u8.ToArray();
        var large = Noise(12_345, seed: 11);

        MsiBuilder.WriteCompoundFile(path, [("SmallStream", small), ("LargeStream", large)]);

        using var cfb = Filee.Engines.Archives.CompoundFile.Open(path);
        var smallEntry = cfb.FindStream("SmallStream");
        var largeEntry = cfb.FindStream("LargeStream");
        Assert.NotNull(smallEntry);
        Assert.NotNull(largeEntry);
        Assert.True(smallEntry.IsMini);
        Assert.False(largeEntry.IsMini);
        Assert.Equal(small, cfb.ReadBytes(smallEntry, cancellationToken: Ct));
        Assert.Equal(large, cfb.ReadBytes(largeEntry, cancellationToken: Ct));
    }

    [Fact]
    public void CompoundFile_refuses_fat_loop_and_out_of_range_sector()
    {
        var dir = fx.NewFolder();
        var large = Noise(6000, seed: 3);

        // Corrupt the FAT entry of the first regular data sector (sector 0) into a self-loop.
        var loopBytes = MsiBuilder.BuildCompoundFileBytes([("Big", large)]);
        var fatSector = BinaryPrimitives.ReadUInt32LittleEndian(loopBytes.AsSpan(76));
        var fatOffset = (int)(fatSector + 1) * 512;
        BinaryPrimitives.WriteUInt32LittleEndian(loopBytes.AsSpan(fatOffset), 0u); // sector 0 → sector 0
        var loopPath = Path.Combine(dir, "loop.msi");
        File.WriteAllBytes(loopPath, loopBytes);

        using (var cfb = Filee.Engines.Archives.CompoundFile.Open(loopPath))
        {
            var entry = cfb.FindStream("Big")!;
            Assert.Throws<ConversionRefusedException>(() => cfb.ReadBytes(entry, cancellationToken: Ct));
        }

        // Corrupt the FAT entry of sector 0 to point far beyond the end of the file.
        var oobBytes = MsiBuilder.BuildCompoundFileBytes([("Big", large)]);
        var oobFatSector = BinaryPrimitives.ReadUInt32LittleEndian(oobBytes.AsSpan(76));
        var oobFatOffset = (int)(oobFatSector + 1) * 512;
        BinaryPrimitives.WriteUInt32LittleEndian(oobBytes.AsSpan(oobFatOffset), 999_999u);
        var oobPath = Path.Combine(dir, "oob.msi");
        File.WriteAllBytes(oobPath, oobBytes);

        using (var cfb = Filee.Engines.Archives.CompoundFile.Open(oobPath))
        {
            var entry = cfb.FindStream("Big")!;
            Assert.Throws<ConversionRefusedException>(() => cfb.ReadBytes(entry, cancellationToken: Ct));
        }
    }

    [Fact]
    public async Task Embedded_cab_extracts_nested_real_names_and_converts_to_zip()
    {
        SkipWithout7Zip();
        var dir = fx.NewFolder();
        var appBytes = "Contoso executable payload\n"u8.ToArray();
        var readmeBytes = "Root readme text\n"u8.ToArray();
        var cab = MsiBuilder.BuildCab(
            ("F_AppExe", appBytes),
            ("F_Readme", readmeBytes),
            ("F_UnusedInCab", "ignored"u8.ToArray()));

        var msi = Path.Combine(dir, "ContosoSetup.msi");
        MsiBuilder.WriteMsi(
            msi,
            directories:
            [
                new("TARGETDIR", null, "SourceDir"),
                new("ProgramFilesFolder", "TARGETDIR", "TARGETPF|TargetPF:PFiles"),
                new("DotDir", "ProgramFilesFolder", "."),
                new("AppDir", "DotDir", "Contoso|Contoso App"),
            ],
            components:
            [
                new("CompApp", "AppDir"),
                new("CompRoot", "TARGETDIR"),
            ],
            files:
            [
                new("F_AppExe", "CompApp", "CONTOS~1.EXE|Contoso Main.exe", appBytes.Length, 1),
                new("F_Readme", "CompRoot", "README~1.TXT|Read Me First.txt", readmeBytes.Length, 2),
            ],
            media: [new(1, 2, "#data1.cab")],
            embeddedCabs: [("data1.cab", cab)]);

        var folder = await ConvertOkAsync(msi, "extract");
        Assert.Equal(appBytes, File.ReadAllBytes(Path.Combine(folder, "PFiles", "Contoso App", "Contoso Main.exe")));
        Assert.Equal(readmeBytes, File.ReadAllBytes(Path.Combine(folder, "Read Me First.txt")));
        Assert.DoesNotContain("F_UnusedInCab", Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(Path.GetFileName));

        var zip = await ConvertOkAsync(msi, "to-zip");
        using var archive = ZipFile.OpenRead(zip);
        Assert.Equal(
            ["PFiles/Contoso App/Contoso Main.exe", "Read Me First.txt"],
            archive.Entries.Where(e => e.Length > 0).Select(e => e.FullName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task External_cab_beside_msi_is_used_and_traversal_cab_is_ignored()
    {
        SkipWithout7Zip();
        var root = fx.NewFolder();
        var sub = Directory.CreateDirectory(Path.Combine(root, "pkg")).FullName;

        // Place a CAB one level up that an unsafe "..\secret.cab" reference tries to reach.
        File.WriteAllBytes(Path.Combine(root, "secret.cab"), MsiBuilder.BuildCab(("F_Secret", "nope"u8.ToArray())));

        var data = "from neighbouring cab"u8.ToArray();
        File.WriteAllBytes(Path.Combine(sub, "disk1.cab"), MsiBuilder.BuildCab(("F_Ok", data)));

        var msi = Path.Combine(sub, "external.msi");
        MsiBuilder.WriteMsi(
            msi,
            directories: [new("TARGETDIR", null, "SourceDir")],
            components: [new("C1", "TARGETDIR")],
            files:
            [
                new("F_Secret", "C1", "secret.txt", 4, 1),
                new("F_Ok", "C1", "ok.txt", data.Length, 2),
            ],
            media:
            [
                new(1, 1, @"..\secret.cab"),
                new(2, 2, "disk1.cab"),
            ]);

        var folder = await ConvertOkAsync(msi, "extract");
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(folder, "ok.txt")));
        Assert.False(File.Exists(Path.Combine(folder, "secret.txt")));
    }

    [Fact]
    public async Task Two_media_rows_map_files_by_sequence()
    {
        SkipWithout7Zip();
        var dir = fx.NewFolder();
        var firstData = "disk one content"u8.ToArray();
        var secondData = "disk two content"u8.ToArray();
        var cab1 = MsiBuilder.BuildCab(("F_One", firstData));
        var cab2 = MsiBuilder.BuildCab(("F_Two", secondData));

        var msi = Path.Combine(dir, "multi.msi");
        MsiBuilder.WriteMsi(
            msi,
            directories:
            [
                new("TARGETDIR", null, "SourceDir"),
                new("SubA", "TARGETDIR", "Alpha"),
                new("SubB", "TARGETDIR", "Beta"),
            ],
            components:
            [
                new("CA", "SubA"),
                new("CB", "SubB"),
            ],
            files:
            [
                new("F_One", "CA", "one.txt", firstData.Length, 1),
                new("F_Two", "CB", "two.txt", secondData.Length, 2),
            ],
            media:
            [
                new(1, 1, "#cab1.cab"),
                new(2, 2, "#cab2.cab"),
            ],
            embeddedCabs:
            [
                ("cab1.cab", cab1),
                ("cab2.cab", cab2),
            ]);

        var folder = await ConvertOkAsync(msi, "extract");
        Assert.Equal(firstData, File.ReadAllBytes(Path.Combine(folder, "Alpha", "one.txt")));
        Assert.Equal(secondData, File.ReadAllBytes(Path.Combine(folder, "Beta", "two.txt")));
    }

    [Fact]
    public async Task Three_byte_string_references_are_read()
    {
        SkipWithout7Zip();
        var dir = fx.NewFolder();
        var payload = "three byte refs work"u8.ToArray();
        var cab = MsiBuilder.BuildCab(("F_LongPool", payload));

        var msi = Path.Combine(dir, "longrefs.msi");
        MsiBuilder.WriteMsi(
            msi,
            directories:
            [
                new("TARGETDIR", null, "SourceDir"),
                new("Docs", "TARGETDIR", "DOCS|Documents"),
            ],
            components: [new("C_Docs", "Docs")],
            files: [new("F_LongPool", "C_Docs", "NOTES~1.TXT|Release Notes.txt", payload.Length, 1)],
            media: [new(1, 1, "#pool3.cab")],
            embeddedCabs: [("pool3.cab", cab)],
            longStringRefs: true);

        var zip = await ConvertOkAsync(msi, "to-zip");
        using var archive = ZipFile.OpenRead(zip);
        var entry = Assert.Single(archive.Entries, e => !e.FullName.EndsWith('/'));
        Assert.Equal("Documents/Release Notes.txt", entry.FullName);
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        Assert.Equal("three byte refs work", reader.ReadToEnd());
    }

    [Theory]
    [InlineData("TARGETDIR", @"..\..\escape.txt", "SourceDir")]
    [InlineData("BadDir", "normal.txt", "..")]
    public async Task Unsafe_file_or_directory_names_cannot_escape_output(string componentDir, string fileName, string badDirDefault)
    {
        SkipWithout7Zip();
        var dir = fx.NewFolder();
        var inner = Directory.CreateDirectory(Path.Combine(dir, "in")).FullName;
        var cab = MsiBuilder.BuildCab(("F_Evil", "owned"u8.ToArray()));

        var msi = Path.Combine(inner, "evil.msi");
        MsiBuilder.WriteMsi(
            msi,
            directories:
            [
                new("TARGETDIR", null, "SourceDir"),
                new("BadDir", "TARGETDIR", badDirDefault),
            ],
            components: [new("C1", componentDir)],
            files: [new("F_Evil", "C1", fileName, 5, 1)],
            media: [new(1, 1, "#evil.cab")],
            embeddedCabs: [("evil.cab", cab)]);

        var job = await fx.ConvertAsync([msi], BuiltInData.CreatePresets().Single(p => p.Id == "extract"));
        Assert.Equal(JobState.Failed, job.State);
        Assert.False(File.Exists(Path.Combine(dir, "escape.txt")));
        Assert.False(File.Exists(Path.Combine(dir, "normal.txt")));
    }

    [Fact]
    public async Task Msi_without_file_table_fails_with_error_msi_no_files()
    {
        SkipWithout7Zip();
        var dir = fx.NewFolder();
        var msi = Path.Combine(dir, "settings-only.msi");
        MsiBuilder.WriteMsi(
            msi,
            directories: [new("TARGETDIR", null, "SourceDir")],
            components: [],
            files: null,
            media: []);

        var job = await fx.ConvertAsync([msi], BuiltInData.CreatePresets().Single(p => p.Id == "extract"));
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.msi_no_files", Assert.Single(job.Files).ErrorKey);
    }

    [Fact]
    public async Task Uncompressed_files_beside_msi_are_copied()
    {
        SkipWithout7Zip();
        var dir = fx.NewFolder();
        var expected = "loose uncompressed file"u8.ToArray();
        Directory.CreateDirectory(Path.Combine(dir, "LooseDir"));
        File.WriteAllBytes(Path.Combine(dir, "LooseDir", "guide.txt"), expected);

        var msi = Path.Combine(dir, "admin.msi");
        MsiBuilder.WriteMsi(
            msi,
            directories:
            [
                new("TARGETDIR", null, "SourceDir"),
                new("Loose", "TARGETDIR", "LooseDir"),
            ],
            components: [new("C_Loose", "Loose")],
            files: [new("F_Guide", "C_Loose", "GUIDE~1.TXT|guide.txt", expected.Length, 1)],
            media: [new(1, 1, null)]);

        var zip = await ConvertOkAsync(msi, "to-zip");
        using var archive = ZipFile.OpenRead(zip);
        var entry = Assert.Single(archive.Entries, e => !e.FullName.EndsWith('/'));
        Assert.Equal("LooseDir/guide.txt", entry.FullName);
        using var ms = new MemoryStream();
        entry.Open().CopyTo(ms);
        Assert.Equal(expected, ms.ToArray());
    }

    [Fact]
    public async Task A_file_meant_to_come_from_a_cabinet_is_never_taken_from_beside_the_msi()
    {
        SkipWithout7Zip();
        var dir = fx.NewFolder();
        var packed = "packed in the cabinet"u8.ToArray();
        File.WriteAllBytes(Path.Combine(dir, "notes.txt"), "an unrelated file of the user's"u8.ToArray());

        var msi = Path.Combine(dir, "partial.msi");
        MsiBuilder.WriteMsi(
            msi,
            directories: [new("TARGETDIR", null, "SourceDir")],
            components: [new("C1", "TARGETDIR")],
            files:
            [
                new("F_Packed", "C1", "packed.txt", packed.Length, 1),
                new("F_Notes", "C1", "notes.txt", 31, 2),
            ],
            media: [new(1, 2, "#data.cab")],
            embeddedCabs: [("data.cab", MsiBuilder.BuildCab(("F_Packed", packed)))]);

        var zip = await ConvertOkAsync(msi, "to-zip");
        using var archive = ZipFile.OpenRead(zip);
        var entry = Assert.Single(archive.Entries, e => !e.FullName.EndsWith('/'));
        Assert.Equal("packed.txt", entry.FullName);
    }
}
