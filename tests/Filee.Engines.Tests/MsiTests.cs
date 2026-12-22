// Windows Installer (.msi, #1960): reads the package's database tables and extracts embedded or neighbouring CABs
// under their real file names and folder layout without invoking Windows Installer. The cabinets are read by Filee's
// own CabReader: 7-Zip is hidden.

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

    private async Task<string> ConvertOkAsync(string source, string presetId)
    {
        using var hidden = SevenZip.Hide();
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

    [Fact]
    public async Task Strings_after_an_extended_length_string_keep_their_ids()
    {
        var dir = fx.NewFolder();
        var appBytes = "app payload after 70 KB string"u8.ToArray();
        var notesBytes = "release notes payload"u8.ToArray();
        var cab = MsiBuilder.BuildCab(
            ("F_App", appBytes),
            ("F_Notes", notesBytes));

        var msi = Path.Combine(dir, "long-string.msi");
        MsiBuilder.WriteMsi(
            msi,
            directories:
            [
                // Interned first so its 70 KB DefaultDir takes two _StringPool slots ahead of all later strings.
                new("UnusedLong", "TARGETDIR", new string('A', 70_000)),
                new("TARGETDIR", null, "SourceDir"),
                new("AppDir", "TARGETDIR", "CONTOSO|Contoso Suite"),
                new("DocsDir", "TARGETDIR", "DOCS|User Guide"),
            ],
            components:
            [
                new("C_App", "AppDir"),
                new("C_Docs", "DocsDir"),
            ],
            files:
            [
                new("F_App", "C_App", "APP~1.EXE|Contoso Tool.exe", appBytes.Length, 1),
                new("F_Notes", "C_Docs", "NOTES~1.TXT|Release Notes.txt", notesBytes.Length, 2),
            ],
            media: [new(1, 2, "#payload.cab")],
            embeddedCabs: [("payload.cab", cab)]);

        var folder = await ConvertOkAsync(msi, "extract");
        Assert.Equal(appBytes, File.ReadAllBytes(Path.Combine(folder, "Contoso Suite", "Contoso Tool.exe")));
        Assert.Equal(notesBytes, File.ReadAllBytes(Path.Combine(folder, "User Guide", "Release Notes.txt")));
    }

    [Theory]
    [InlineData(false, 65_536)]
    [InlineData(true, ArchiveSafety.MaxEntries + 1)]
    public void String_pool_declaring_more_slots_than_allowed_is_refused(bool longStringRefs, int declaredSlots)
    {
        var dir = fx.NewFolder();
        var path = Path.Combine(dir, $"oversized-pool-{(longStringRefs ? 3 : 2)}.msi");
        // Every slot is a one-byte string, so each takes an ID: the last one is past what a reference can hold.
        var pool = new byte[(declaredSlots + 1) * 4];
        var header = 65001u | (longStringRefs ? 0x8000_0000u : 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(pool, header);
        for (var slot = 1; slot <= declaredSlots; slot++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(pool.AsSpan(slot * 4), 1);
            BinaryPrimitives.WriteUInt16LittleEndian(pool.AsSpan(slot * 4 + 2), 1);
        }
        var stringData = new byte[declaredSlots];
        Array.Fill(stringData, (byte)'a');

        MsiBuilder.WriteCompoundFile(
            path,
            [
                (MsiBuilder.EncodeStreamName("_StringPool", isTable: true), pool),
                (MsiBuilder.EncodeStreamName("_StringData", isTable: true), stringData),
                (MsiBuilder.EncodeStreamName("_Columns", isTable: true), []),
            ]);

        using var cfb = Filee.Engines.Archives.CompoundFile.Open(path);
        Assert.Throws<ConversionRefusedException>(() => MsiDatabase.Read(cfb, Path.GetFileName(path), Ct));
    }

    [Fact]
    public async Task Deep_dot_directory_chain_exceeding_max_depth_is_refused()
    {
        var dir = fx.NewFolder();
        var directories = new List<MsiDirectoryRow> { new("TARGETDIR", null, "SourceDir") };
        var parent = "TARGETDIR";
        for (var i = 0; i < ArchiveSafety.MaxPathDepth + 2; i++)
        {
            var id = $"Dot{i}";
            directories.Add(new(id, parent, "."));
            parent = id;
        }

        var msi = Path.Combine(dir, "deep-dots.msi");
        MsiBuilder.WriteMsi(
            msi,
            directories: directories,
            components: [new("C1", parent)],
            files: [new("F1", "C1", "file.txt", 4, 1)],
            media: [new(1, 1, null)]);

        var target = Directory.CreateDirectory(Path.Combine(dir, "out")).FullName;
        var scratch = Directory.CreateDirectory(Path.Combine(dir, "scratch")).FullName;
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            MsiPackage.ExtractAsync(msi, target, sevenZip: null, scratch, streamLimit: null, logger: null, Ct));
    }

    [Fact]
    public async Task Multiple_media_rows_referencing_the_same_cabinet_extract_all_files()
    {
        var dir = fx.NewFolder();
        var firstData = "first slice"u8.ToArray();
        var secondData = "second slice"u8.ToArray();
        var sharedCab = MsiBuilder.BuildCab(
            ("F_First", firstData),
            ("F_Second", secondData));

        var msi = Path.Combine(dir, "shared-cab.msi");
        MsiBuilder.WriteMsi(
            msi,
            directories: [new("TARGETDIR", null, "SourceDir")],
            components: [new("C1", "TARGETDIR")],
            files:
            [
                new("F_Second", "C1", "second.txt", secondData.Length, 2),
                new("F_First", "C1", "first.txt", firstData.Length, 1),
            ],
            media:
            [
                new(1, 1, "#shared.cab"),
                new(2, 2, "#SHARED.CAB"),
            ],
            embeddedCabs: [("shared.cab", sharedCab)]);

        var folder = await ConvertOkAsync(msi, "extract");
        Assert.Equal(firstData, File.ReadAllBytes(Path.Combine(folder, "first.txt")));
        Assert.Equal(secondData, File.ReadAllBytes(Path.Combine(folder, "second.txt")));
    }

    [Fact]
    public void CompoundFile_refuses_excessive_fat_sector_count_and_oversized_stream_declaration()
    {
        var dir = fx.NewFolder();
        var payload = Noise(6000, seed: 7);

        // Claim far more FAT sectors than maxSectors / (sectorSize / 4) + 1.
        var badFatBytes = MsiBuilder.BuildCompoundFileBytes([("Big", payload)]);
        var maxSectors = (uint)((badFatBytes.Length - 1) / 512);
        Assert.True(maxSectors > 2);
        BinaryPrimitives.WriteUInt32LittleEndian(badFatBytes.AsSpan(44), maxSectors);
        var badFatPath = Path.Combine(dir, "bad-fat-count.cfb");
        File.WriteAllBytes(badFatPath, badFatBytes);
        Assert.Throws<ConversionRefusedException>(() => Filee.Engines.Archives.CompoundFile.Open(badFatPath));

        // Claim a stream size larger than the compound file itself (under DefaultMaxMemoryBytes).
        var badSizeBytes = MsiBuilder.BuildCompoundFileBytes([("Big", payload)]);
        var firstDirSector = BinaryPrimitives.ReadUInt32LittleEndian(badSizeBytes.AsSpan(48));
        var entry1SizeOffset = (int)(firstDirSector + 1) * 512 + 128 + 120;
        BinaryPrimitives.WriteUInt32LittleEndian(badSizeBytes.AsSpan(entry1SizeOffset), 200_000_000u);
        var badSizePath = Path.Combine(dir, "oversized-stream.cfb");
        File.WriteAllBytes(badSizePath, badSizeBytes);

        using var cfb = Filee.Engines.Archives.CompoundFile.Open(badSizePath);
        var entry = cfb.FindStream("Big")!;
        Assert.Throws<ConversionRefusedException>(() => cfb.ReadBytes(entry, cancellationToken: Ct));
    }

    [Fact]
    public async Task Loose_file_behind_linked_folder_beside_msi_is_skipped()
    {
        var root = fx.NewFolder();
        var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        File.WriteAllBytes(Path.Combine(outside, "secret.txt"), "do not copy"u8.ToArray());

        var pkgDir = Directory.CreateDirectory(Path.Combine(root, "pkg")).FullName;
        var okData = "safe loose file"u8.ToArray();
        File.WriteAllBytes(Path.Combine(pkgDir, "ok.txt"), okData);
        var linkedDir = Path.Combine(pkgDir, "LinkedDir");
        LinkFolder(linkedDir, outside);
        try
        {
            var msi = Path.Combine(pkgDir, "admin-link.msi");
            MsiBuilder.WriteMsi(
                msi,
                directories:
                [
                    new("TARGETDIR", null, "SourceDir"),
                    new("LinkDir", "TARGETDIR", "LinkedDir"),
                ],
                components:
                [
                    new("C_Ok", "TARGETDIR"),
                    new("C_Link", "LinkDir"),
                ],
                files:
                [
                    new("F_Ok", "C_Ok", "ok.txt", okData.Length, 1),
                    new("F_Secret", "C_Link", "secret.txt", 11, 2),
                ],
                media: [new(1, 2, null)]);

            var folder = await ConvertOkAsync(msi, "extract");
            Assert.Equal(okData, File.ReadAllBytes(Path.Combine(folder, "ok.txt")));
            Assert.False(File.Exists(Path.Combine(folder, "LinkedDir", "secret.txt")));
        }
        finally
        {
            if (Directory.Exists(linkedDir))
                Directory.Delete(linkedDir, recursive: false);
        }
    }

    // ───────── Cabinets by CabReader ─────────

    private static readonly List<TestEntry> SetFiles =
    [
        new("F_First", Words(40_000)),
        new("F_Large", [.. Words(60_000), .. Noise(90_000, 5)]),
        new("F_Last", Words(3_000)),
    ];

    /// <summary>An MSI of <see cref="SetFiles"/> whose three media rows name the cabinets of one set, "#…" for embedded ones.</summary>
    private static void WriteSetMsi(string path, string prefix, IReadOnlyList<(string, byte[])> embedded) =>
        MsiBuilder.WriteMsi(
            path,
            directories: [new("TARGETDIR", null, "SourceDir"), new("App", "TARGETDIR", "APP|My App")],
            components: [new("C1", "App")],
            files: [.. SetFiles.Select((f, i) => new MsiFileRow(f.Name, "C1", $"F{i}~1.BIN|{f.Name} long name.bin", f.Data!.Length, i + 1))],
            media: [new(1, 1, prefix + "set1.cab"), new(2, 2, prefix + "set2.cab"), new(3, 3, prefix + "set3.cab")],
            embeddedCabs: embedded);

    [Theory]
    [InlineData(CabCompression.Mszip, false)]
    [InlineData(CabCompression.Mszip, true)]
    [InlineData(CabCompression.LzxStored, false)]
    [InlineData(CabCompression.LzxStored, true)]
    public async Task Files_that_go_on_in_the_next_cabinet_are_joined(CabCompression compression, bool embedded)
    {
        var dir = fx.NewFolder();
        var set = ArchiveFormatBuilders.CabSet(SetFiles, compression, (1, 700), (3, 100)).Select((bytes, i) => ($"set{i + 1}.cab", bytes)).ToList();
        if (!embedded)
            foreach (var (name, bytes) in set)
                File.WriteAllBytes(Path.Combine(dir, name), bytes);
        var msi = Path.Combine(dir, "set.msi");
        WriteSetMsi(msi, embedded ? "#" : "", embedded ? set : []);

        var folder = await ConvertOkAsync(msi, "extract");
        foreach (var file in SetFiles)
            Assert.True(File.ReadAllBytes(Directory.GetFiles(folder, file.Name + " long name.bin", SearchOption.AllDirectories).Single()).AsSpan().SequenceEqual(file.Data), file.Name);
    }

    [Fact]
    public async Task A_missing_cabinet_of_a_set_fails_the_file_that_needs_it()
    {
        var dir = fx.NewFolder();
        var set = ArchiveFormatBuilders.CabSet(SetFiles, CabCompression.Mszip, (1, 700), (3, 100));
        File.WriteAllBytes(Path.Combine(dir, "set1.cab"), set[0]);
        var msi = Path.Combine(dir, "set.msi");
        WriteSetMsi(msi, "", []);

        using var hidden = SevenZip.Hide();
        var scratch = Directory.CreateDirectory(Path.Combine(dir, "scratch")).FullName;
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new ArchiveExtractor(null).ExtractAsync(msi, "msi", scratch, Ct));
        Assert.Contains("set2.cab of its set is missing", error.Message);
    }

    [Fact]
    public async Task File_keys_that_differ_only_in_case_are_different_files()
    {
        var dir = fx.NewFolder();
        var cab = MsiBuilder.BuildCab(("readme", "lower"u8.ToArray()), ("README", "upper"u8.ToArray()), ("con.", "device"u8.ToArray()));
        var msi = Path.Combine(dir, "case.msi");
        MsiBuilder.WriteMsi(
            msi,
            directories: [new("TARGETDIR", null, "SourceDir")],
            components: [new("C1", "TARGETDIR")],
            files: [new("README", "C1", "one.txt", 5, 1), new("readme", "C1", "two.txt", 5, 2), new("con.", "C1", "three.txt", 6, 3)],
            media: [new(1, 3, "#data.cab")],
            embeddedCabs: [("data.cab", cab)]);

        var folder = await ConvertOkAsync(msi, "extract");
        Assert.Equal(["upper", "lower", "device"], new[] { "one.txt", "two.txt", "three.txt" }.Select(name => File.ReadAllText(Path.Combine(folder, name))));
    }

    [Fact]
    public async Task Only_a_quantum_cabinet_asks_for_7zip()
    {
        var dir = fx.NewFolder();
        var cab = ArchiveFormatBuilders.Cab([new("F_App", Words(1_000))], CabCompression.Quantum);
        var msi = Path.Combine(dir, "quantum.msi");
        MsiBuilder.WriteMsi(
            msi,
            directories: [new("TARGETDIR", null, "SourceDir")],
            components: [new("C1", "TARGETDIR")],
            files: [new("F_App", "C1", "app.exe", 1_000, 1)],
            media: [new(1, 1, "#data.cab")],
            embeddedCabs: [("data.cab", cab)]);

        var scratch = Directory.CreateDirectory(Path.Combine(dir, "scratch")).FullName;
        var error = await Assert.ThrowsAsync<ConversionRefusedException>(() => new ArchiveExtractor(null).ExtractAsync(msi, "msi", scratch, Ct));
        Assert.Equal(ArchiveExtractor.NeedsSevenZip, error.ErrorKey);
        Assert.Contains("Quantum", error.Detail);
    }

    private static void LinkFolder(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                Directory.CreateSymbolicLink(link, target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Assert.Skip("This machine doesn't let the test make a symbolic link.");
            }
            return;
        }
        using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        mklink.WaitForExit();
        Assert.SkipUnless(mklink.ExitCode == 0, "This drive can't hold a junction.");
    }
}
