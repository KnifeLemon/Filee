// NTFS volumes unpacked in-process (DiskImageNtfs), from images NtfsBuilder writes: cluster and record sizes, a file
// table in pieces, runs in every direction, holes, valid lengths, LZNT1 (also as Windows' own compressor writes it),
// attribute lists, hard links, links left out, lost files; then damaged and looping structures. 7-Zip, where present,
// unpacks the same images to the same files, names and times.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Filee.Engines.Archives;
using static Filee.Engines.Tests.ArchiveBuilders;

namespace Filee.Engines.Tests;

public class NtfsTests(EngineFixture fx) : VolumeTestBase(fx), IClassFixture<EngineFixture>
{
    public static TheoryData<string> Variants() => [.. OptionsByName.Keys];

    private static readonly Dictionary<string, NtfsOptions> OptionsByName = new()
    {
        ["4K clusters"] = new NtfsOptions(),
        ["512 byte clusters"] = new NtfsOptions(ClusterSize: 512),
        ["64K clusters"] = new NtfsOptions(ClusterSize: 65536),
        ["256K clusters"] = new NtfsOptions(ClusterSize: 262144),
        ["4K records"] = new NtfsOptions(RecordSize: 4096),
        ["fragments"] = new NtfsOptions(Fragment: true),
        ["table in pieces"] = new NtfsOptions(ClusterSize: 1024, FragmentTable: 1),
        ["table with a list"] = new NtfsOptions(ClusterSize: 1024, FragmentTable: 2),
        ["holes"] = new NtfsOptions(Sparse: true),
        ["holes in units"] = new NtfsOptions(ClusterSize: 1024, Sparse: true, Units: true),
        ["valid length"] = new NtfsOptions(Unwritten: true),
        ["compressed"] = new NtfsOptions(Compress: true),
        ["compressed fragments"] = new NtfsOptions(ClusterSize: 1024, Compress: true, Fragment: true),
        ["lists"] = new NtfsOptions(Fragment: true, Lists: 10),
        ["lists in clusters"] = new NtfsOptions(ClusterSize: 512, Fragment: true, Lists: 20, ListInClusters: true, FragmentTable: 2),
        ["compressed with lists"] = new NtfsOptions(ClusterSize: 512, Compress: true, Fragment: true, Lists: 30, ListInClusters: true),
    };

    /// <summary>
    /// What 7-Zip doesn't open: a file table with an attribute list, holes of single clusters without a compression
    /// unit, and compressed files whose runs lie in several records.
    /// </summary>
    private static readonly string[] NotForSevenZip = ["table with a list", "lists in clusters", "holes", "compressed with lists"];

    public static TheoryData<string> SevenZipVariants() => [.. OptionsByName.Keys.Except(NotForSevenZip)];

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task Volumes_unpack_in_process(string variant)
    {
        var entries = Entries();
        await AssertUnpacksAsync(NtfsBuilder.Build(entries, OptionsByName[variant]), entries);
    }

    [Theory]
    [MemberData(nameof(SevenZipVariants))]
    public async Task Sevenzip_unpacks_the_same_volumes_to_the_same_files(string variant)
    {
        Assert.SkipUnless(SevenZipExe is not null, "7-Zip is the independent reader of the builder's images (optional engine, not installed)");
        var entries = Entries();
        await AssertSevenZipAgreesAsync(NtfsBuilder.Build(entries, OptionsByName[variant]), entries, variant);
    }

    [Fact]
    public async Task Hard_links_unpack_as_files_and_links_and_streams_are_left_out()
    {
        var entries = Entries();
        var report = entries.Single(e => e.Name.EndsWith("보고서.txt", StringComparison.Ordinal));
        (string, string)[] links = [("empty/same report.txt", report.Name), ("SAME.TXT", report.Name)];
        entries.RemoveAll(e => e.Name == "empty/");
        List<TestEntry> all = [.. entries, .. links.Select(l => report with { Name = l.Item1 })];
        foreach (var lists in new[] { 0, 10 })
        {
            var image = NtfsBuilder.Build(entries, new NtfsOptions(Extras: true, HardLinks: links, Lists: lists, Fragment: lists > 0));
            await AssertUnpacksAsync(image, all);
            if (SevenZipExe is not null)
            {
                // 7-Zip writes an empty file for what isn't one, a folder for the junction, and a stream to NTFS only.
                var target = Fixture.NewFolder();
                await Run7zAsync("x", "-y", "-o" + target, "-x!link", "-x!junction", "-x!app.exe", "-x!socket", "-x!online only.bin", "-x!*:*", "-x![SYSTEM]", Write("volume.img", image));
                Assert.Equal(Expected(all), Snapshot(target));
            }
        }
    }

    [Fact]
    public async Task Partitions_get_their_folders_and_labels()
    {
        var entries = Entries();
        var image = DiskImageBuilders.Gpt(("EFI", DiskImageBuilders.Fat([new("boot.txt", [1])], 16, "SYSTEM")), ("Basic data partition", NtfsBuilder.Build(entries, new NtfsOptions(Label: "윈도우"))));
        var folder = await UnpackAsync(Write("disk.img", image));
        Assert.Equal(new SortedDictionary<string, string>(Expected([new("boot.txt", [1])], "1 SYSTEM/").Concat(Expected(entries, "2 윈도우/")).ToDictionary(), StringComparer.Ordinal), Snapshot(folder));
    }

    /// <summary>Windows' own LZNT1 compressor (the one NTFS uses) and decompressor against the test's and Filee's.</summary>
    [Fact]
    public async Task Units_compressed_by_windows_unpack()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "RtlCompressBuffer is a Windows function");
        var entries = Entries();
        await AssertUnpacksAsync(NtfsBuilder.Build(entries, new NtfsOptions(Compress: true, Compressor: Windows)), entries);
        foreach (var data in entries.Where(e => e.Data is { Length: > 0 }).Select(e => e.Data!))
        {
            var packed = NtfsBuilder.Lznt1(data);
            var back = new byte[data.Length];
            Assert.Equal(0, RtlDecompressBuffer(2, back, back.Length, packed, packed.Length, out var length));
            Assert.Equal(data, back[..length]);
            var own = new byte[data.Length];
            Lznt1.Decode(packed, own);
            Assert.Equal(data, own);
        }

        static byte[]? Windows(byte[] unit)
        {
            Assert.Equal(0, RtlGetCompressionWorkSpaceSize(2, out var size, out _));
            var packed = new byte[unit.Length];
            return RtlCompressBuffer(2, unit, unit.Length, packed, packed.Length, 4096, out var length, new byte[size]) == 0 ? packed[..length] : null;
        }
    }

    [DllImport("ntdll.dll")]
    private static extern int RtlGetCompressionWorkSpaceSize(ushort format, out int workSpace, out int fragmentWorkSpace);

    [DllImport("ntdll.dll")]
    private static extern int RtlCompressBuffer(ushort format, byte[] data, int length, byte[] packed, int room, int chunk, out int packedLength, byte[] workSpace);

    [DllImport("ntdll.dll")]
    private static extern int RtlDecompressBuffer(ushort format, byte[] data, int room, byte[] packed, int length, out int unpackedLength);

    /// <summary>A file whose folder's record was given to another one goes to "found.000", with what lies below it.</summary>
    [Fact]
    public async Task Files_whose_folder_is_gone_are_found()
    {
        var entries = Entries(ascii: true);
        var image = NtfsBuilder.Build(entries, patch: layout =>
        {
            foreach (var path in new[] { "readme.txt", "Documents/deep folder/" })
            {
                var record = layout[path];
                foreach (var nth in new[] { 0, 1 })
                    record[NtfsLayout.Find(record, 0x30, nth) + 24 + 6]++; // the sequence number of its parent
            }
        });
        var moved = entries.Select(e => e with
        {
            Name = e.Name.Replace("readme.txt", "found.000/readme.txt", StringComparison.Ordinal)
                .Replace("Documents/deep folder/", "found.000/deep folder/", StringComparison.Ordinal),
        }).ToList();
        await AssertUnpacksAsync(image, moved);
    }

    // ───────── Left to 7-Zip or refused ─────────

    [Fact]
    public async Task Encrypted_files_refuse_the_volume()
    {
        var image = NtfsBuilder.Build(Entries(ascii: true), patch: layout =>
        {
            var record = layout["NOISE.BIN"];
            record[NtfsLayout.Find(record, 0x80) + 13] |= 0x40;
        });
        Assert.Contains("password", await RefusedAsync(image));
    }

    [Fact]
    public async Task Files_packed_by_windows_itself_are_left_to_7zip()
    {
        foreach (var (tag, reason) in new[] { (0x80000017u, "system compression"), (0x80000013u, "deduplication"), (0x8000ABCDu, "0x8000ABCD") })
        {
            var image = NtfsBuilder.Build(Entries(ascii: true), new NtfsOptions(Extras: true), layout =>
            {
                var record = layout["link"];
                BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(NtfsLayout.Find(record, 0xC0) + 24), tag);
            });
            Assert.Contains(reason, await NeedsSevenZipAsync(image));
        }
    }

    [Fact]
    public async Task Folders_that_loop_are_refused()
    {
        // "Documents" in its own subfolder: no path from the root reaches either.
        var image = NtfsBuilder.Build(Entries(ascii: true), patch: layout =>
        {
            var record = layout["Documents/"];
            var inside = layout.Numbers["Documents/deep folder/"];
            foreach (var nth in new[] { 0, 1 })
            {
                var parent = record.AsSpan(NtfsLayout.Find(record, 0x30, nth) + 24);
                BinaryPrimitives.WriteUInt64LittleEndian(parent, (ulong)inside | (ulong)BinaryPrimitives.ReadUInt16LittleEndian(layout.Records[inside].AsSpan(0x10)) << 48);
            }
        });
        Assert.Contains("loop", await RefusedAsync(image));

        // A folder with two names, one inside itself.
        var twice = NtfsBuilder.Build(Entries(ascii: true), patch: layout =>
        {
            var record = layout["Documents/"];
            var name = record.AsSpan(NtfsLayout.Find(record, 0x30, 1) + 24);
            BinaryPrimitives.WriteUInt64LittleEndian(name, (ulong)layout.Numbers["Documents/"] | (ulong)BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(0x10)) << 48);
            name[65] = 1;
        });
        Assert.Contains("loop", await RefusedAsync(twice));
    }

    /// <summary>One field changed at a time, and what the refusal must say.</summary>
    [Fact]
    public async Task Damaged_volumes_are_refused()
    {
        async Task Case(string message, Action<NtfsLayout> patch, NtfsOptions? options = null) =>
            Assert.Contains(message, await RefusedAsync(NtfsBuilder.Build(Entries(ascii: true), options, patch)));

        // Attributes: a length of 0 (it would never end), one past the record, a value past its attribute.
        await Case("attributes are out of bounds", l => l["readme.txt"].AsSpan(NtfsLayout.Find(l["readme.txt"], 0x30) + 4, 4).Clear());
        await Case("attributes are out of bounds", l => l["readme.txt"][NtfsLayout.Find(l["readme.txt"], 0x80) + 5] = 0x7F);
        await Case("value is out of bounds", l => l["readme.txt"][NtfsLayout.Find(l["readme.txt"], 0x80) + 17] = 0x7F);
        await Case("name is out of bounds", l => l["readme.txt"][NtfsLayout.Find(l["readme.txt"], 0x30) + 24 + 64] = 0xFF);

        // Run lists: outside the volume, without an end, and shorter than the file; a file larger than its clusters.
        await Case("outside the volume", l => Runs(l["NOISE.BIN"], [0x31, 0x0B, 0xFF, 0xFF, 0x7F, 0]));
        await Case("outside the volume", l => Runs(l["NOISE.BIN"], [0x11, 0x0B, 0x80, 0]));
        await Case("run list is out of bounds", l => Runs(l["NOISE.BIN"], [0x9F, 1, 1, 1, 1, 1, 1, 1]));
        await Case("run is out of bounds", l => Runs(l["NOISE.BIN"], [0x01, 0xFF, 0]));
        await Case("doesn't end where it says", l => Runs(l["NOISE.BIN"], [0x11, 1, 4, 0]));
        await Case("end before its size", l => BinaryPrimitives.WriteInt64LittleEndian(l["NOISE.BIN"].AsSpan(NtfsLayout.Find(l["NOISE.BIN"], 0x80) + 48), 1 << 20));
        await Case("size is out of bounds", l => l["NOISE.BIN"][NtfsLayout.Find(l["NOISE.BIN"], 0x80) + 55] = 0x80);

        // Attribute lists: a record of another file, one outside the table, one that names itself in circles.
        var lists = new NtfsOptions(Fragment: true, Lists: 10);
        await Case("record of another file", l => Reference(l["large.bin"], l.Numbers["zero.txt"]), lists);
        await Case("outside the file table", l => Reference(l["large.bin"], 1_000_000), lists);
        await Case("record of another file", l => l.Records[l.Records.Keys.First(n => IsPieceOf(l, n, "large.bin"))][0x20]++, lists);

        // The file table: a list whose further record lies in what only it would map; a first record that is no table.
        await Case("outside the file table", l => Reference(l.Records[0], l.Numbers["zero.txt"]), new NtfsOptions(ClusterSize: 1024, FragmentTable: 2));
        await Case("first record is broken", l => l.Records[0][NtfsLayout.Find(l.Records[0], 0x80) + 12] = 1);
        await Case("size is out of bounds", l => BinaryPrimitives.WriteInt64LittleEndian(l.Records[0].AsSpan(NtfsLayout.Find(l.Records[0], 0x80) + 48), 100));
        await Case("root is not a folder", l => l["/"][0x16] = 1);

        // Compressed data: a unit that doesn't unpack.
        await Case("compression is invalid", l => l["NOISE.BIN"][NtfsLayout.Find(l["NOISE.BIN"], 0x80) + 34] = 40, new NtfsOptions(Compress: true));
        var broken = NtfsBuilder.Build(Entries(ascii: true), new NtfsOptions(Compress: true, Compressor: unit =>
        {
            var packed = NtfsBuilder.Lznt1(unit);
            packed[1] = 0x10;
            return packed;
        }));
        Assert.Contains("compressed data", await RefusedAsync(broken));

        // A record whose sectors don't belong together (cut off while it was written).
        var torn = NtfsBuilder.Build(Entries(ascii: true));
        var at = torn.AsSpan().IndexOf(System.Text.Encoding.Unicode.GetBytes("readme.txt"));
        torn[at / 1024 * 1024 + 510] ^= 0xFF;
        Assert.Contains("record is broken", await RefusedAsync(torn));

        // Boot sectors that make no sense, and an image cut off in the middle.
        foreach (var (offset, value) in new[] { (13, 3), (13, 0), (0x40, 3), (0x37, 0x7F), (0x2F, 0x80), (12, 0) })
        {
            var boot = NtfsBuilder.Build(Entries(ascii: true));
            boot[offset] = (byte)value;
            Assert.Contains("boot sector", await RefusedAsync(boot));
        }
        var whole = NtfsBuilder.Build(Entries(ascii: true));
        Assert.Contains("beyond the end", await RefusedAsync(whole[..(whole.Length / 2)]));
    }

    [Fact]
    public async Task Bombs_and_deep_folders_are_refused()
    {
        // A hole of a petabyte: a few bytes of runs.
        var huge = NtfsBuilder.Build(Entries(ascii: true), patch: l =>
        {
            var record = l["NOISE.BIN"];
            Runs(record, [0x06, 0, 0, 0, 0, 0x40, 0, 0]);
            var data = record.AsSpan(NtfsLayout.Find(record, 0x80));
            BinaryPrimitives.WriteInt64LittleEndian(data[24..], (0x40L << 32) - 1);
            BinaryPrimitives.WriteInt64LittleEndian(data[48..], 1L << 50);
            BinaryPrimitives.WriteInt64LittleEndian(data[56..], 1L << 50);
        });
        Assert.Contains("decompression bomb", await RefusedAsync(huge));

        List<TestEntry> deep = [new(string.Concat(Enumerable.Repeat("d/", 140)) + "x.txt", [1])];
        Assert.Contains("nested too deeply", await RefusedAsync(NtfsBuilder.Build(deep)));

        ArchiveSafety.TestLimits.Value = (ArchiveSafety.RatioFloor, ArchiveSafety.MaxRatio, 20);
        try
        {
            List<TestEntry> many = [.. Enumerable.Range(0, 40).Select(i => new TestEntry($"f{i}.txt", [(byte)i]))];
            Assert.Contains("entries", await RefusedAsync(NtfsBuilder.Build(many)));
        }
        finally
        {
            ArchiveSafety.TestLimits.Value = null;
        }
    }

    /// <summary>Puts other runs into a record's data attribute (which has room for them).</summary>
    private static void Runs(byte[] record, byte[] runs)
    {
        var at = NtfsLayout.Find(record, 0x80);
        var length = BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(at + 4));
        var start = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(at + 32));
        Assert.True(runs.Length <= length - start, "the runs fit the attribute");
        runs.CopyTo(record, at + start);
    }

    /// <summary>Points the last data entry of a record's (resident) attribute list at another record.</summary>
    private static void Reference(byte[] record, int number)
    {
        var at = NtfsLayout.Find(record, 0x20);
        var length = BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(at + 16));
        for (var entry = at + 24 + length - 32; ; entry -= 32)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(entry)) != 0x80)
                continue;
            BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(entry + 16), number);
            return;
        }
    }

    private static bool IsPieceOf(NtfsLayout layout, int number, string path) =>
        BinaryPrimitives.ReadUInt32LittleEndian(layout.Records[number].AsSpan(0x20)) == layout.Numbers[path];
}
