// Disk images unpacked in-process (DiskImageReader): FAT12/16/32 volumes with long names, exFAT and ext2/3/4 volumes
// (extent trees, block maps, holes, inline data, hashed folders), MBR / GPT / Apple partition maps with a folder per
// volume, UDF discs (plain and behind an ISO 9660 bridge) and DMG files with every run type UdifDisk decodes (raw,
// zero, ADC, zlib, bzip2, LZFSE, LZMA). Images are built in code (DiskImageBuilders, and DiscUtils.Fat as an
// independent FAT writer); 7-Zip, where present, reads the same images (not exFAT, which it doesn't open), and the
// tools of the PC write real ones where there are any: Windows' IMAPI2 (UDF 1.02 / 2.01 / 2.50 with an ISO 9660
// bridge) and macOS' hdiutil (HFS+ and APFS DMGs, on the CI's macOS jobs). NTFS, HFS+ and APFS volumes built in code are
// NtfsTests', HfsPlusTests' and ApfsTests'. Then the hostile and damaged inputs, and what is
// refused by name.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Filee.Core.Conversion;
using Filee.Engines.Archives;
using static Filee.Engines.Tests.ArchiveBuilders;
using static Filee.Engines.Tests.DiskImageBuilders;

namespace Filee.Engines.Tests;

public class DiskImageTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTime OtherTime = new(2019, 12, 24, 18, 30, 0, DateTimeKind.Local);

    /// <summary>
    /// Long and Korean names, a lowercase 8.3 name, nested and empty folders, an empty file, files over several
    /// clusters and one exactly a cluster long.
    /// </summary>
    private static List<TestEntry> Entries(bool ascii = false) =>
    [
        new(ascii ? "Documents/" : "문서/", null),
        new(ascii ? "Documents/Quarterly report.txt" : "문서/분기 보고서.txt", Words(90_000)),
        new(ascii ? "Documents/deep folder/data.csv" : "문서/깊은 폴더/data.csv", "a,b\n1,2\n"u8.ToArray(), OtherTime),
        new("readme.txt", "lowercase 8.3 name"u8.ToArray()),
        new("NOISE.BIN", Noise(45_000, 5)),
        new("zero.txt", []),
        new("cluster.bin", Noise(2048, 3)),
        new("empty/", null),
    ];

    /// <summary>Path → content hash of the files, and "dir/" for the empty folders, as <see cref="Snapshot"/> lists them.</summary>
    private static SortedDictionary<string, string> Expected(IEnumerable<TestEntry> entries, string prefix = "")
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var list = entries.ToList();
        foreach (var e in list.Where(e => !e.IsFolder))
            result[prefix + e.Name] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(e.Data!));
        foreach (var e in list.Where(e => e.IsFolder))
        {
            var name = e.Name.TrimEnd('/');
            if (!list.Any(o => o != e && o.Name.TrimEnd('/').StartsWith(name + "/", StringComparison.Ordinal)))
                result[prefix + name + "/"] = "";
        }
        return result;
    }

    private static SortedDictionary<string, string> Merge(params SortedDictionary<string, string>[] parts) =>
        new(parts.SelectMany(p => p).ToDictionary(), StringComparer.Ordinal);

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>Unpacks and returns the folder.</summary>
    private async Task<string> UnpackAsync(string image, string format)
    {
        var scratch = Directory.CreateDirectory(Path.Combine(fx.NewFolder(), "scratch")).FullName;
        return await new ArchiveExtractor().ExtractAsync(image, format, scratch, Ct);
    }

    private async Task AssertUnpacksAsync(string image, string format, IReadOnlyList<TestEntry> entries, string prefix = "")
    {
        var folder = await UnpackAsync(image, format);
        Assert.Equal(Expected(entries, prefix), Snapshot(folder));
        foreach (var entry in entries.Where(e => !e.IsFolder))
        {
            var time = File.GetLastWriteTime(Path.Combine(folder, prefix + entry.Name));
            Assert.True(Math.Abs((time - entry.Time).TotalSeconds) <= 2, $"{entry.Name}: time {time} instead of {entry.Time}");
        }
    }

    private async Task<string> RefusedAsync(string image, string format)
    {
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => UnpackAsync(image, format));
        return error.Message;
    }

    /// <summary>What Filee doesn't read: the key that says so, with the feature as the detail.</summary>
    private async Task<string> UnsupportedAsync(string image, string format)
    {
        var error = await Assert.ThrowsAsync<ConversionRefusedException>(() => UnpackAsync(image, format));
        Assert.Equal(ArchiveExtractor.Unsupported, error.ErrorKey);
        return error.Detail ?? "";
    }

    // ───────── FAT ─────────

    [Theory]
    [InlineData(12)]
    [InlineData(16)]
    [InlineData(32)]
    public async Task Fat_volumes_unpack_with_their_long_names(int bits)
    {
        var entries = Entries();
        await AssertUnpacksAsync(Write("card.img", Fat(entries, bits)), "img", entries);
    }

    [Fact]
    public async Task Fat_written_by_discutils_unpacks()
    {
        List<TestEntry> entries =
        [
            new("DOCS/", null),
            new("DOCS/REPORT.TXT", Words(30_000)),
            new("DOCS/SUB/DATA.CSV", "a,b\n"u8.ToArray(), OtherTime),
            new("NOISE.BIN", Noise(10_000, 2)),
            new("EMPTY/", null),
        ];
        await AssertUnpacksAsync(Write("floppy.img", DiscUtilsFat(entries)), "img", entries);
    }

    // ───────── ext2/3/4 ─────────

    /// <summary>The ext variants the tests write: block sizes, ext4 extents (64-bit, fragmented into trees), ext2 block maps, inline data, hashed folders, many groups.</summary>
    public static TheoryData<string> ExtVariants() => [.. ExtOptionsByName.Keys];

    private static readonly Dictionary<string, ExtOptions> ExtOptionsByName = new()
    {
        ["ext4 1K"] = new ExtOptions(),
        ["ext4 4K 64-bit"] = new ExtOptions(BlockSize: 4096, SixtyFourBit: true),
        ["ext4 2K trees"] = new ExtOptions(BlockSize: 2048, Fragment: true),
        ["ext4 1K deep trees"] = new ExtOptions(Fragment: true),
        ["ext2 1K"] = new ExtOptions(Extents: false),
        ["ext2 4K"] = new ExtOptions(BlockSize: 4096, Extents: false),
        ["ext4 inline"] = new ExtOptions(Inline: true),
        ["ext4 htree"] = new ExtOptions(BlockSize: 4096, Htree: true),
        ["ext4 many groups"] = new ExtOptions(BlocksPerGroup: 512, InodesPerGroup: 8),
    };

    /// <summary><see cref="Entries"/> and a file large enough for two levels of indirect blocks (1 KB blocks) or a tree.</summary>
    private static List<TestEntry> ExtEntries(bool ascii = false) =>
    [
        .. Entries(ascii),
        new("large.bin", [.. Words(260_000), .. Noise(140_000, 9)]),
        new("tiny.txt", "small enough for its inode"u8.ToArray(), OtherTime),
    ];

    [Theory]
    [MemberData(nameof(ExtVariants))]
    public async Task Ext_volumes_unpack_in_process(string variant)
    {
        var entries = ExtEntries();
        await AssertUnpacksAsync(Write("linux.img", Ext(entries, ExtOptionsByName[variant])), "img", entries);
    }

    [Fact]
    public async Task Ext_holes_and_unwritten_blocks_read_as_zeros()
    {
        byte[] gappy = [.. Noise(3_000, 4), .. new byte[20_000], .. Noise(2_500, 5), .. new byte[9_000]];
        List<TestEntry> entries = [new("gappy.bin", gappy), new("zeros.bin", new byte[50_000]), new("dir/after.txt", Words(4_000))];
        foreach (var options in new[]
                 {
                     new ExtOptions(Sparse: true),
                     new ExtOptions(Sparse: true, Extents: false),
                     new ExtOptions(Unwritten: true),
                     new ExtOptions(Sparse: true, Fragment: true, BlockSize: 2048),
                 })
            await AssertUnpacksAsync(Write("sparse.img", Ext(entries, options)), "img", entries);
    }

    [Fact]
    public async Task Ext_symbolic_links_are_left_out_and_partitions_get_their_folders()
    {
        var entries = ExtEntries();
        var folder = await UnpackAsync(Write("link.img", Ext(entries, new ExtOptions(SymbolicLink: true))), "img");
        Assert.Equal(Expected(entries), Snapshot(folder));
        Assert.False(File.Exists(Path.Combine(folder, "link")));

        // A card as a Raspberry Pi writes it: a FAT boot partition and an ext4 root.
        List<TestEntry> boot = [new("config.txt", "arm_64bit=1\n"u8.ToArray()), new("overlays/README", Words(2_000))];
        var card = await UnpackAsync(Write("card.img", Mbr((0x0C, Fat(boot, 32, "BOOT")), (0x83, Ext(entries, new ExtOptions(BlockSize: 4096, Label: "rootfs"))))), "img");
        Assert.Equal(Merge(Expected(boot, "1 BOOT/"), Expected(entries, "2 rootfs/")), Snapshot(card));
    }

    [Fact]
    public async Task Hostile_ext_volumes_are_refused()
    {
        var entries = ExtEntries(ascii: true);

        // A folder that is the root again (its inode a copy of the root's): the same folder met twice.
        var loop = Ext(entries, patch: (image, layout) =>
            image.AsSpan((int)layout.Inodes["/"], 256).CopyTo(image.AsSpan((int)layout.Inodes["empty/"])));
        Assert.Contains("loop", await RefusedAsync(Write("loop.img", loop), "img"));

        // An extent tree whose leaf claims to be an index of the same depth again (it would point back at itself).
        var tree = Ext(entries, new ExtOptions(Fragment: true), (image, layout) =>
        {
            var map = (int)layout.Inodes["large.bin"] + 0x28;
            Assert.True(BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(map + 6)) > 0, "large.bin has an extent tree");
            var child = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(map + 12 + 4));
            var depth = BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(map + 6));
            BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan((int)child * layout.BlockSize + 6), depth);
        });
        Assert.Contains("extent tree", await RefusedAsync(Write("tree.img", tree), "img"));

        // An extent beyond the end of the volume; a block map pointer beyond it.
        var far = Ext(entries, patch: (image, layout) =>
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan((int)layout.Inodes["NOISE.BIN"] + 0x28 + 12 + 8), 0x7FFFFFFF));
        Assert.Contains("outside the volume", await RefusedAsync(Write("far.img", far), "img"));
        var pointer = Ext(entries, new ExtOptions(Extents: false), (image, layout) =>
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan((int)layout.Inodes["NOISE.BIN"] + 0x28 + 4), 0x7FFFFFFF));
        Assert.Contains("outside the volume", await RefusedAsync(Write("pointer.img", pointer), "img"));

        // Folder entries naming an inode the volume doesn't have, or with a record length of 0.
        var root = RootFolderBlock(Ext(entries), out var bs);
        var inode = Ext(entries, patch: (image, _) => BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(root * bs + 24), 0x7FFFFFF0));
        Assert.Contains("inode number", await RefusedAsync(Write("inode.img", inode), "img"));
        var record = Ext(entries, patch: (image, _) => BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(root * bs + 24 + 4), 0));
        Assert.Contains("folder entry", await RefusedAsync(Write("record.img", record), "img"));

        // A file whose size says a terabyte (its map has no more blocks: the rest would be holes): a bomb.
        var huge = Ext(entries, patch: (image, layout) =>
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan((int)layout.Inodes["NOISE.BIN"] + 0x6C), 256));
        Assert.Contains("decompression bomb", await RefusedAsync(Write("huge.img", huge), "img"));

        // An encrypted file (fscrypt): names and data are ciphertext.
        var locked = Ext(entries, patch: (image, layout) => image[(int)layout.Inodes["readme.txt"] + 0x20 + 1] |= 0x08);
        Assert.Contains("password", await RefusedAsync(Write("locked.img", locked), "img"));

        // A volume whose superblock makes no sense.
        var superblock = Ext(entries, patch: (image, _) => BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(1024 + 0x18), 30));
        Assert.Contains("superblock", await RefusedAsync(Write("superblock.img", superblock), "img"));
    }

    [Fact]
    public async Task Ext_features_filee_does_not_read_are_refused_by_name()
    {
        // ext2's compression, which the kernel never shipped but the feature bit exists for.
        var compressed = Ext(ExtEntries(), patch: (image, _) => image[1024 + 0x60] |= 0x01);
        Assert.Contains("ext", await UnsupportedAsync(Write("compressed.img", compressed), "img"));
    }

    /// <summary>The first block of the root folder of an <see cref="Ext"/> image with extents (its first extent's start).</summary>
    private static int RootFolderBlock(byte[] image, out int blockSize)
    {
        blockSize = 1024 << (int)BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(1024 + 0x18));
        var firstData = (int)BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(1024 + 0x14));
        var table = (int)BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan((firstData + 1) * blockSize + 8));
        var rootInode = table * blockSize + 256; // inode 2
        return (int)BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(rootInode + 0x28 + 12 + 8));
    }

    // ───────── exFAT ─────────

    public static TheoryData<string> ExFatVariants() => [.. ExFatOptionsByName.Keys];

    private static readonly Dictionary<string, ExFatOptions> ExFatOptionsByName = new()
    {
        ["contiguous 4K"] = new ExFatOptions(),
        ["chains 512"] = new ExFatOptions(ClusterSize: 512, Contiguous: false),
        ["fragmented chains"] = new ExFatOptions(ClusterSize: 1024, Contiguous: false, Fragment: true),
        ["second FAT"] = new ExFatOptions(Contiguous: false, SecondFat: true),
        ["32K clusters"] = new ExFatOptions(ClusterSize: 32768),
    };

    [Theory]
    [MemberData(nameof(ExFatVariants))]
    public async Task ExFat_volumes_unpack_in_process(string variant)
    {
        List<TestEntry> entries = [.. ExtEntries(), new("a name longer than fifteen characters, in parts.txt", Words(3_000))];
        await AssertUnpacksAsync(Write("card.img", ExFat(entries, ExFatOptionsByName[variant])), "img", entries);
    }

    [Fact]
    public async Task ExFat_data_past_the_valid_length_reads_as_zeros_and_partitions_get_their_folders()
    {
        List<TestEntry> entries = [new("tail.bin", [.. Noise(5_000, 3), .. new byte[12_000]]), new("dir/zeros.bin", new byte[9_000]), new("x.txt", Words(500))];
        await AssertUnpacksAsync(Write("vdl.img", ExFat(entries, new ExFatOptions(Unwritten: true))), "img", entries);
        await AssertUnpacksAsync(Write("vdl-chains.img", ExFat(entries, new ExFatOptions(Unwritten: true, Contiguous: false, Fragment: true))), "img", entries);

        // A camera card: one exFAT partition (MBR type 7) behind a GPT disk's FAT partition.
        var card = await UnpackAsync(Write("sd.img", Gpt(("boot", Fat(entries, 16, "BOOT")), ("data", ExFat(ExtEntries(), new ExFatOptions(Label: "SDXC"))))), "img");
        Assert.Equal(Merge(Expected(entries, "1 BOOT/"), Expected(ExtEntries(), "2 SDXC/")), Snapshot(card));
    }

    [Fact]
    public async Task Hostile_exfat_volumes_are_refused()
    {
        var entries = ExtEntries(ascii: true);

        // A folder that is the root again.
        var loop = ExFat(entries, patch: (image, sets) =>
        {
            var root = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(96));
            var set = sets["empty/"];
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(set + 32 + 20), root);
            Resum(image, set);
        });
        Assert.Contains("loop", await RefusedAsync(Write("loop.img", loop), "img"));

        // A set whose checksum doesn't match; a file whose clusters lie beyond the volume; a chain that breaks.
        var sum = ExFat(entries, patch: (image, sets) => image[sets["readme.txt"] + 64 + 2] ^= 0x20);
        Assert.Contains("checksum", await RefusedAsync(Write("sum.img", sum), "img"));
        var far = ExFat(entries, patch: (image, sets) =>
        {
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(sets["NOISE.BIN"] + 32 + 20), 0x0FFFFFF0);
            Resum(image, sets["NOISE.BIN"]);
        });
        Assert.Contains("outside the volume", await RefusedAsync(Write("far.img", far), "img"));
        var chain = ExFat(entries, new ExFatOptions(Contiguous: false), (image, sets) =>
        {
            var first = BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(sets["NOISE.BIN"] + 32 + 20));
            var fat = (int)BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(80)) * 512;
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(fat + (int)first * 4), 1);
        });
        Assert.Contains("chain", await RefusedAsync(Write("chain.img", chain), "img"));

        // A file that says a terabyte: in a row of clusters that runs past the volume (damage), or along a chain
        // (only read as far as it goes): a bomb.
        var row = ExFat(entries, patch: (image, sets) =>
        {
            BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(sets["NOISE.BIN"] + 32 + 24), 1UL << 40);
            Resum(image, sets["NOISE.BIN"]);
        });
        Assert.Contains("outside the volume", await RefusedAsync(Write("row.img", row), "img"));
        var huge = ExFat(entries, new ExFatOptions(Contiguous: false), (image, sets) =>
        {
            BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan(sets["NOISE.BIN"] + 32 + 24), 1UL << 40);
            Resum(image, sets["NOISE.BIN"]);
        });
        Assert.Contains("decompression bomb", await RefusedAsync(Write("huge.img", huge), "img"));

        // A boot sector whose sizes make no sense.
        var boot = ExFat(entries, patch: (image, _) => image[109] = 30);
        Assert.Contains("boot sector", await RefusedAsync(Write("boot.img", boot), "img"));
    }

    /// <summary>Sets the checksum of the exFAT entry set at <paramref name="at"/> again after a change.</summary>
    private static void Resum(byte[] image, int at)
    {
        var length = (image[at + 1] + 1) * 32;
        ushort sum = 0;
        for (var i = 0; i < length; i++)
        {
            if (i is not (2 or 3))
                sum = (ushort)(((sum & 1) != 0 ? 0x8000 : 0) + (sum >> 1) + image[at + i]);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(at + 2), sum);
    }

    // ───────── Partitions ─────────

    [Fact]
    public async Task Each_volume_of_a_partitioned_disk_gets_its_own_folder()
    {
        var first = Entries(ascii: true);
        List<TestEntry> second = [new("other.txt", Words(5_000)), new("sub/inner.bin", Noise(3_000, 1))];
        var a = Fat(first, 16, "FIRST");
        var b = Fat(second, 12, "SECOND");

        var mbr = await UnpackAsync(Write("mbr.img", Mbr((0x06, a), (0x01, b))), "img");
        Assert.Equal(Merge(Expected(first, "1 FIRST/"), Expected(second, "2 SECOND/")), Snapshot(mbr));

        var gpt = await UnpackAsync(Write("gpt.img", Gpt(("one", a), ("two", b))), "img");
        Assert.Equal(Merge(Expected(first, "1 FIRST/"), Expected(second, "2 SECOND/")), Snapshot(gpt));

        var apm = await UnpackAsync(Write("apm.img", Apm(("one", a), ("two", b))), "img");
        Assert.Equal(Merge(Expected(first, "2 FIRST/"), Expected(second, "3 SECOND/")), Snapshot(apm));

        var logical = await UnpackAsync(Write("logical.img", Extended([a, b])), "img");
        Assert.Equal(Merge(Expected(first, "5 FIRST/"), Expected(second, "6 SECOND/")), Snapshot(logical));
    }

    [Fact]
    public async Task A_disk_with_one_volume_unpacks_its_files_at_the_top()
    {
        var entries = Entries();
        await AssertUnpacksAsync(Write("one.img", Gpt(("data", Fat(entries, 32)))), "img", entries);
        // Unknown partitions (here: zeros) are skipped.
        await AssertUnpacksAsync(Write("two.img", Mbr((0x06, Fat(entries, 16)), (0x82, new byte[1 << 20]))), "img", entries);
    }

    // ───────── UDF ─────────

    [Theory]
    [InlineData(0x0102, false)]
    [InlineData(0x0102, true)]
    [InlineData(0x0201, false)]
    [InlineData(0x0201, true)]
    public async Task Udf_discs_unpack_in_process(int revision, bool bridge)
    {
        var entries = Entries();
        var image = Udf(entries, revision, bridge);
        await AssertUnpacksAsync(Write("disc.iso", image), "iso", entries);
        // The same disc named .img.
        await AssertUnpacksAsync(Write("disc.img", image), "img", entries);
    }

    // ───────── DMG ─────────

    [Theory]
    [InlineData(new[] { DmgRun.Raw })]
    [InlineData(new[] { DmgRun.Zlib })]
    [InlineData(new[] { DmgRun.Bzip2 })]
    [InlineData(new[] { DmgRun.Adc })]
    [InlineData(new[] { DmgRun.Lzfse })]
    [InlineData(new[] { DmgRun.Lzma })]
    [InlineData(new[] { DmgRun.Zlib, DmgRun.Raw, DmgRun.Bzip2, DmgRun.Adc, DmgRun.Lzfse, DmgRun.Lzma })]
    public async Task Dmg_files_unpack_in_process(DmgRun[] runs)
    {
        // A file with zeros over whole chunks: those are stored as zero-fill (type 0) and ignore (type 2) runs.
        List<TestEntry> entries = [.. Entries(), new("sparse.bin", [.. Noise(1_000, 7), .. new byte[700_000], .. Noise(1_000, 8)])];
        // A GPT disk (as hdiutil makes by default) and a bare volume (hdiutil -layout NONE).
        await AssertUnpacksAsync(Write("disk.dmg", Dmg(Gpt(("disk image", Fat(entries, 16))), runs)), "dmg", entries);
        await AssertUnpacksAsync(Write("volume.dmg", Dmg(Fat(entries, 12), runs)), "dmg", entries);
    }

    [Theory]
    [InlineData(DmgRun.Raw)]
    [InlineData(DmgRun.Zlib)]
    [InlineData(DmgRun.Bzip2)]
    [InlineData(DmgRun.Adc)]
    [InlineData(DmgRun.Lzfse)]
    [InlineData(DmgRun.Lzma)]
    public void Dmg_disks_read_back_byte_for_byte(DmgRun kind)
    {
        var disk = Fat(Entries(), 16);
        using var file = new MemoryStream(Dmg(disk, [kind], chunkSectors: 100));
        using var read = UdifCheck.Open(file, "disk.dmg", Ct)!;
        Assert.Equal(disk.Length, read.Length);
        var back = new byte[disk.Length];
        // Out of order and across chunks, as a file system reads.
        foreach (var at in new[] { disk.Length / 2, 0, disk.Length - 700, 51_000 })
        {
            read.Position = at;
            read.ReadExactly(back.AsSpan(at, Math.Min(70_000, disk.Length - at)));
        }
        read.Position = 0;
        read.ReadExactly(back);
        Assert.True(disk.AsSpan().SequenceEqual(back), "the disk read back differs");
    }

    [Fact]
    public async Task Dmg_block_tables_for_each_partition_read_as_one_disk()
    {
        // hdiutil writes one block table per partition; here each holds part of the disk, and the runs of the second
        // count from its own first sector.
        var entries = Entries();
        var whole = Dmg(Fat(entries, 12), [DmgRun.Lzfse, DmgRun.Zlib]);
        var mish = Mish(whole);
        var runs = BinaryPrimitives.ReadInt32BigEndian(mish.AsSpan(200));
        var sectors = BinaryPrimitives.ReadInt64BigEndian(mish.AsSpan(16));
        var split = (int)BinaryPrimitives.ReadInt64BigEndian(mish.AsSpan(204 + 2 * 40 + 8)); // the third run's start
        var (head, tail) = ((byte[])mish.Clone(), (byte[])mish.Clone());
        BinaryPrimitives.WriteInt64BigEndian(head.AsSpan(16), split);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(200), 2);
        BinaryPrimitives.WriteInt64BigEndian(tail.AsSpan(8), split);
        BinaryPrimitives.WriteInt64BigEndian(tail.AsSpan(16), sectors - split);
        BinaryPrimitives.WriteInt32BigEndian(tail.AsSpan(200), runs - 2);
        Array.Copy(mish, 204 + 2 * 40, tail, 204, (runs - 2) * 40);
        for (var i = 0; i < runs - 2; i++)
        {
            var at = tail.AsSpan(204 + i * 40 + 8);
            BinaryPrimitives.WriteInt64BigEndian(at, BinaryPrimitives.ReadInt64BigEndian(at) - split);
        }
        var xml = Xml(whole);
        var entry = xml[xml.IndexOf("<dict>", xml.IndexOf("<array>", StringComparison.Ordinal), StringComparison.Ordinal)..(xml.IndexOf("</array>", StringComparison.Ordinal))];
        string Table(byte[] table) => entry[..(entry.IndexOf("<data>", StringComparison.Ordinal) + 6)] + Convert.ToBase64String(table)
            + entry[entry.IndexOf("</data>", StringComparison.Ordinal)..];
        var two = xml.Replace(entry, Table(head) + Table(tail), StringComparison.Ordinal);
        await AssertUnpacksAsync(Write("partitions.dmg", WithXml(whole, two)), "dmg", entries);
    }

    /// <summary>DMGs from before Mac OS X 10.2 have their block tables only in a resource fork at the end of the file.</summary>
    [Fact]
    public async Task A_dmg_with_only_a_resource_fork_unpacks()
    {
        var entries = Entries(ascii: true);
        var dmg = Dmg(Fat(entries, 12), [DmgRun.Zlib, DmgRun.Adc]);
        var mish = Mish(dmg);
        byte[] Forked(Action<byte[]>? damage = null)
        {
            // Header, data (another type's resource, then the table), map: a copy of the header, types, references.
            byte[] data = [0, 0, 0, 3, 1, 2, 3, .. new byte[4], .. mish];
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(7), mish.Length);
            var map = new byte[28 + 2 + 2 * 8 + 2 * 12];
            map[25] = 28;
            map[27] = (byte)map.Length;
            map[29] = 1; // two types
            "STR "u8.CopyTo(map.AsSpan(30));
            map[37] = 18;
            "blkx"u8.CopyTo(map.AsSpan(38));
            map[45] = 30;
            map[46 + 12 + 7] = 7; // where the table's resource starts in the data
            map.AsSpan(46 + 2, 2).Fill(0xFF); // neither resource has a name
            map.AsSpan(46 + 12 + 2, 2).Fill(0xFF);
            var fork = new byte[256 + data.Length + map.Length];
            BinaryPrimitives.WriteInt32BigEndian(fork, 256);
            BinaryPrimitives.WriteInt32BigEndian(fork.AsSpan(4), 256 + data.Length);
            BinaryPrimitives.WriteInt32BigEndian(fork.AsSpan(8), data.Length);
            BinaryPrimitives.WriteInt32BigEndian(fork.AsSpan(12), map.Length);
            fork.AsSpan(0, 16).CopyTo(map);
            data.CopyTo(fork, 256);
            map.CopyTo(fork, 256 + data.Length);
            damage?.Invoke(fork);
            var koly = dmg.AsSpan(dmg.Length - 512).ToArray();
            var body = dmg.AsSpan(0, (int)BinaryPrimitives.ReadUInt64BigEndian(koly.AsSpan(216)));
            BinaryPrimitives.WriteUInt64BigEndian(koly.AsSpan(40), (ulong)body.Length);
            BinaryPrimitives.WriteUInt64BigEndian(koly.AsSpan(48), (ulong)fork.Length);
            koly.AsSpan(216, 16).Clear();
            return [.. body, .. fork, .. koly];
        }

        var path = Write("old.dmg", Forked());
        await AssertUnpacksAsync(path, "dmg", entries);
        if (SevenZipExe is not null)
        {
            var target = fx.NewFolder();
            await Run7zAsync("x", "-y", "-o" + target, path);
            Assert.Equal(Expected(entries), Snapshot(target));
        }
        var end = 256 + 11 + mish.Length;
        foreach (var (at, value) in new[] { (4, 0x7F), (end + 24, 0x7F), (end + 45, 0xF0), (end + 46 + 12 + 5, 0x7F), (256 + 7, 0x7F), (end + 38, 0) })
            Assert.Contains("damaged", await RefusedAsync(Write("bad.dmg", Forked(f => f[at] = (byte)value)), "dmg"));
        // More resources of the one table than the fork has room for.
        Assert.Contains("damaged", await RefusedAsync(Write("many.dmg", Forked(f => f[end + 42] = 1)), "dmg"));
    }

    [Fact]
    public async Task Dmg_data_after_other_bytes_is_found_from_the_data_fork_and_data_start()
    {
        // 3,000 bytes before the data fork (a DMG behind a header of some other file) and 700 between it and the
        // block table's data start: the runs' offsets count from there.
        var entries = Entries();
        var dmg = Dmg(Fat(entries, 12), [DmgRun.Lzfse, DmgRun.Raw, DmgRun.Zlib]);
        var (fork, start) = (3000, 700);
        var mish = Mish(dmg);
        BinaryPrimitives.WriteUInt64BigEndian(mish.AsSpan(24), (ulong)start);
        var moved = WithMish(dmg, mish);
        var koly = moved.AsSpan(moved.Length - 512).ToArray();
        BinaryPrimitives.WriteUInt64BigEndian(koly.AsSpan(24), (ulong)fork);
        BinaryPrimitives.WriteUInt64BigEndian(koly.AsSpan(216), BinaryPrimitives.ReadUInt64BigEndian(koly.AsSpan(216)) + (ulong)(fork + start));
        byte[] shifted = [.. Noise(fork, 9), .. Noise(start, 10), .. moved.AsSpan(0, moved.Length - 512), .. koly];
        await AssertUnpacksAsync(Write("shifted.dmg", shifted), "dmg", entries);
    }

    [Fact]
    public async Task A_dmg_without_a_trailer_is_read_as_a_disk()
    {
        var entries = Entries();
        await AssertUnpacksAsync(Write("raw.dmg", Fat(entries, 12)), "dmg", entries);
    }

    // ───────── 7-Zip and other tools ─────────

    /// <summary>7-Zip reads what the builders write: they follow the formats, not just Filee's readers.</summary>
    [Fact]
    public async Task The_builders_images_are_read_by_7zip()
    {
        Assert.SkipUnless(SevenZipExe is not null, "7-Zip is the independent reader of the builders' images; it is missing (pwsh build/fetch-engines.ps1 -Only 7zip)");
        var entries = Entries(ascii: true);
        foreach (var (name, bytes) in new[]
                 {
                     ("fat12.img", Fat(entries, 12)),
                     ("fat16.img", Fat(entries, 16)),
                     ("fat32.img", Fat(entries, 32)),
                     ("udf102.iso", Udf(entries, 0x0102)),
                     ("udf201.iso", Udf(entries, 0x0201, bridge: true)),
                     ("ext4-1k.img", Ext(entries)),
                     ("ext4-4k-64.img", Ext(entries, new ExtOptions(BlockSize: 4096, SixtyFourBit: true))),
                     ("ext4-trees.img", Ext(entries, new ExtOptions(BlockSize: 2048, Fragment: true))),
                     ("ext2.img", Ext(entries, new ExtOptions(Extents: false))),
                     ("ext4-htree.img", Ext(entries, new ExtOptions(BlockSize: 4096, Htree: true))),
                     ("ext4-groups.img", Ext(entries, new ExtOptions(BlocksPerGroup: 512, InodesPerGroup: 8))),
                 })
        {
            var image = Write(name, bytes);
            var target = fx.NewFolder();
            await Run7zAsync("x", "-y", "-o" + target, image);
            Assert.True(Expected(entries).SequenceEqual(Snapshot(target)), $"7-Zip unpacks {name} differently: {string.Join(", ", Snapshot(target).Keys)}");
            Assert.Equal(Expected(entries), Snapshot(await UnpackAsync(image, Path.GetExtension(name)[1..])));
        }
        // ext holes and unwritten extents read as zeros (7-Zip doesn't open volumes with inline data).
        byte[] gappy = [.. Noise(3_000, 4), .. new byte[20_000], .. Noise(2_500, 5), .. new byte[9_000]];
        List<TestEntry> sparse = [new("gappy.bin", gappy), new("dir/after.txt", Words(4_000))];
        foreach (var (name, options) in new[]
                 {
                     ("sparse.img", new ExtOptions(Sparse: true)),
                     ("sparse-ext2.img", new ExtOptions(Sparse: true, Extents: false)),
                     ("unwritten.img", new ExtOptions(Unwritten: true)),
                 })
        {
            var image = Write(name, Ext(sparse, options));
            var target = fx.NewFolder();
            await Run7zAsync("x", "-y", "-o" + target, image);
            Assert.True(Expected(sparse).SequenceEqual(Snapshot(target)), $"7-Zip unpacks {name} differently: {string.Join(", ", Snapshot(target).Keys)}");
            Assert.Equal(Expected(sparse), Snapshot(await UnpackAsync(image, "img")));
        }
        // DMGs around the FAT12 volume, a run type at a time (raw runs between): 7-Zip decodes the chunks and reads
        // the volume inside.
        foreach (var kind in new[] { DmgRun.Adc, DmgRun.Lzfse, DmgRun.Lzma, DmgRun.Bzip2, DmgRun.Zlib })
        {
            var image = Write(kind + ".dmg", Dmg(Fat(entries, 12), [kind, DmgRun.Raw], chunkSectors: 64));
            var target = fx.NewFolder();
            await Run7zAsync("x", "-y", "-o" + target, image);
            Assert.True(Expected(entries).SequenceEqual(Snapshot(target)), $"7-Zip unpacks the {kind} DMG differently: {string.Join(", ", Snapshot(target).Keys)}");
            Assert.Equal(Expected(entries), Snapshot(await UnpackAsync(image, "dmg")));
        }
    }

    /// <summary>UDF discs written by Windows (IMAPI2, as Windows Explorer burns them), with and without ISO 9660.</summary>
    [Theory]
    [InlineData(0x102, false)]
    [InlineData(0x201, true)]
    [InlineData(0x250, false)]
    [InlineData(0x250, true)]
    public async Task Udf_discs_made_by_windows_read_back_byte_for_byte(int revision, bool iso9660)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() && Type.GetTypeFromProgID("IMAPI2FS.MsftFileSystemImage") is not null,
            "IMAPI2 is a Windows component");
        var source = fx.NewFolder();
        var entries = Entries();
        entries.Add(new TestEntry("large.bin", [.. Words(700_000), .. Noise(300_000, 8)]));
        foreach (var entry in entries)
        {
            var path = Path.Combine(source, entry.Name);
            if (entry.IsFolder)
            {
                Directory.CreateDirectory(path);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, entry.Data!);
            File.SetLastWriteTime(path, entry.Time);
        }
        var image = Path.Combine(fx.NewFolder(), "windows.iso");
        if (OperatingSystem.IsWindows())
            ImapiImage(source, image, revision, iso9660);
        await AssertUnpacksAsync(image, "iso", entries);
        if (SevenZipExe is not null)
        {
            var target = fx.NewFolder();
            await Run7zAsync("x", "-y", "-o" + target, image);
            Assert.Equal(Expected(entries), Snapshot(target));
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void ImapiImage(string source, string image, int revision, bool iso9660)
    {
        dynamic fsi = Activator.CreateInstance(Type.GetTypeFromProgID("IMAPI2FS.MsftFileSystemImage")!)!;
        fsi.FileSystemsToCreate = 4 | (iso9660 ? 1 | 2 : 0); // UDF, and ISO 9660 + Joliet
        fsi.UDFRevision = revision;
        fsi.FreeMediaBlocks = 0; // no size limit
        fsi.VolumeName = "FILEE";
        fsi.Root.AddTree(source, false);
        dynamic result = fsi.CreateResultImage();
        var stream = (System.Runtime.InteropServices.ComTypes.IStream)result.ImageStream;
        using var output = File.Create(image);
        var buffer = new byte[1 << 16];
        var read = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            while (true)
            {
                stream.Read(buffer, buffer.Length, read);
                var n = Marshal.ReadInt32(read);
                if (n == 0)
                    break;
                output.Write(buffer, 0, n);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(read);
            Marshal.ReleaseComObject(stream);
        }
    }

    /// <summary>
    /// HFS+ and APFS DMGs made by macOS' hdiutil: zlib, bzip2, LZFSE (ULFO, macOS 10.11 on), LZMA (ULMO, macOS 10.15 on)
    /// and uncompressed, with a symbolic link left out. Only on macOS (the CI's macOS jobs); skipped elsewhere.
    /// </summary>
    private async Task AssertHdiutilImageUnpacksAsync(string fileSystem, string format)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS() && File.Exists("/usr/bin/hdiutil"), "hdiutil is a macOS tool");
        var source = fx.NewFolder();
        var entries = Entries();
        foreach (var entry in entries)
        {
            var path = Path.Combine(source, entry.Name);
            if (entry.IsFolder)
            {
                Directory.CreateDirectory(path);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, entry.Data!);
            File.SetLastWriteTime(path, entry.Time);
        }
        File.CreateSymbolicLink(Path.Combine(source, "link"), "/etc/hosts");
        var image = Path.Combine(fx.NewFolder(), "mac.dmg");
        await CreateWithHdiutilAsync("create", "-ov", "-srcfolder", source, "-fs", fileSystem, "-format", format, "-volname", "Filee", image);
        // hdiutil adds its own folders (.fseventsd and the like) at the top: compare what the test wrote.
        var folder = await UnpackAsync(image, "dmg");
        var snapshot = Snapshot(folder);
        foreach (var (path, hash) in Expected(entries))
            Assert.True(snapshot.TryGetValue(path, out var got) && got == hash, $"{path} differs");
        Assert.False(File.Exists(Path.Combine(folder, "link")));
    }

    [Theory]
    [InlineData("UDZO")]
    [InlineData("UDBZ")]
    [InlineData("ULFO")]
    [InlineData("ULMO")]
    [InlineData("UDRO")]
    public Task Hfs_plus_dmgs_made_by_hdiutil_read_back_byte_for_byte(string format) => AssertHdiutilImageUnpacksAsync("HFS+", format);

    [Theory]
    [InlineData("UDZO")]
    [InlineData("ULFO")]
    public Task Apfs_dmgs_made_by_hdiutil_read_back_byte_for_byte(string format) => AssertHdiutilImageUnpacksAsync("APFS", format);

    /// <summary>hdiutil now and then fails on a busy computer ("Resource busy"): it gets three tries.</summary>
    private static async Task CreateWithHdiutilAsync(params string[] args)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await RunAsync("/usr/bin/hdiutil", args);
                return;
            }
            catch (Xunit.Sdk.XunitException) when (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromSeconds(5 * attempt), Ct);
            }
        }
    }

    private static async Task RunAsync(string tool, params string[] args)
    {
        var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync(Ct);
        await process.StandardOutput.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        Assert.True(process.ExitCode == 0, $"{tool} failed: {await error}");
    }

    // ───────── ISO 9660 in a partition ─────────

    [Fact]
    public async Task An_iso9660_volume_in_a_partition_unpacks()
    {
        List<TestEntry> files = [new("docs/readme.txt", Words(9_000)), new("한글.bin", Noise(5_000, 3))];
        var disc = ArchiveFormatBuilders.Iso(files, ArchiveFormatBuilders.IsoNames.Joliet);
        var disk = Gpt(("data", Fat(Entries(), 12)), ("disc", disc));
        var both = Snapshot(await UnpackAsync(Write("both.img", disk), "img"));
        Assert.Equal(Expected(files, "2 FILEE_TEST/"), new SortedDictionary<string, string>(both.Where(p => p.Key.StartsWith("2 ", StringComparison.Ordinal)).ToDictionary(), StringComparer.Ordinal));
        Assert.Equal(Expected(Entries()).Count + files.Count, both.Count);
        // The only volume of a disk, which may also be named .iso.
        var alone = Gpt(("disc", disc));
        await AssertUnpacksAsync(Write("alone.img", alone), "img", files);
        await AssertUnpacksAsync(Write("alone.iso", alone), "iso", files);
        // Cut before its files.
        Assert.Contains("damaged", await RefusedAsync(Write("bad.img", Gpt(("disc", ArchiveFormatBuilders.Iso(files, ArchiveFormatBuilders.IsoNames.Plain)[..(20 * 2048)]))), "img"));
    }

    // ───────── Android sparse images ─────────

    /// <summary>
    /// An Android sparse image of <paramref name="disk"/>: blocks of zeros left out, blocks of one repeated value as that
    /// value, the others raw, and a checksum chunk at the end.
    /// </summary>
    internal static byte[] Sparse(byte[] disk, int block = 4096)
    {
        Assert.Equal(0, disk.Length % block);
        var output = new MemoryStream();
        var writer = new BinaryWriter(output);
        writer.Write(0xED26FF3A);
        writer.Write([1, 0, 0, 0, 28, 0, 12, 0]);
        writer.Write(block);
        writer.Write(disk.Length / block);
        writer.Write(0L);
        var chunks = 0;
        void Chunk(ushort type, int blocks, ReadOnlySpan<byte> data)
        {
            chunks++;
            writer.Write(type);
            writer.Write((ushort)0);
            writer.Write(blocks);
            writer.Write(12 + data.Length);
            writer.Write(data);
        }
        (int Type, int Value) KindOf(int at)
        {
            var value = BitConverter.ToInt32(disk, at);
            for (var i = 4; i < block; i += 4)
            {
                if (BitConverter.ToInt32(disk, at + i) != value)
                    return (0xCAC1, 0);
            }
            return value == 0 ? (0xCAC3, 0) : (0xCAC2, value);
        }
        for (var at = 0; at < disk.Length;)
        {
            var kind = KindOf(at);
            var end = at + block;
            while (end < disk.Length && KindOf(end) == kind)
                end += block;
            Chunk((ushort)kind.Type, (end - at) / block, kind.Type switch
            {
                0xCAC1 => disk.AsSpan(at, end - at),
                0xCAC2 => BitConverter.GetBytes(kind.Value),
                _ => [],
            });
            at = end;
        }
        Chunk(0xCAC4, 0, BitConverter.GetBytes(Crc32.Compute(disk)));
        var image = output.ToArray();
        BitConverter.TryWriteBytes(image.AsSpan(20), chunks);
        return image;
    }

    [Fact]
    public async Task Android_sparse_images_unpack()
    {
        // A file of one value repeated, one of zeros, and the usual ones.
        List<TestEntry> entries = [.. Entries(), new("fill.bin", [.. Enumerable.Range(0, 40_000).Select(i => (byte)(0x31 + i % 4))]), new("zeros.bin", new byte[50_000])];
        var volume = Fat(entries, 16);
        foreach (var disk in new[] { volume, Gpt(("system", volume)) })
        {
            var rounded = disk.Concat(new byte[(4096 - disk.Length % 4096) % 4096]).ToArray();
            var sparse = Sparse(rounded);
            Assert.True(sparse.Length < rounded.Length / 2);
            var path = Write("system.img", sparse);
            await AssertUnpacksAsync(path, "img", entries);
            if (SevenZipExe is null)
                continue;
            // 7-Zip unpacks the disk itself.
            var target = fx.NewFolder();
            await Run7zAsync("x", "-y", "-tsparse", "-o" + target, path);
            Assert.Equal(rounded, await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(target)), Ct));
        }
    }

    [Fact]
    public async Task Damaged_sparse_images_are_refused()
    {
        var volume = Fat(Entries(), 16);
        var sparse = Sparse(volume.Concat(new byte[(4096 - volume.Length % 4096) % 4096]).ToArray());
        async Task<string> Refused(Action<byte[]> damage)
        {
            var bad = (byte[])sparse.Clone();
            damage(bad);
            return await RefusedAsync(Write("bad.img", bad), "img");
        }
        Assert.Contains("header is out of range", await Refused(b => b.AsSpan(12, 4).Clear()));
        Assert.Contains("header is out of range", await Refused(b => b[12] = 2));
        Assert.Contains("header is out of range", await Refused(b => b.AsSpan(12, 4).Fill(0xF0)));
        Assert.Contains("header is out of range", await Refused(b => b.AsSpan(20, 4).Fill(0xFF)));
        Assert.Contains("header is out of range", await Refused(b => b[8] = 4));
        Assert.Contains("unknown type", await Refused(b => b[28] = 0xCF));
        Assert.Contains("chunk of the sparse image is out of range", await Refused(b => b.AsSpan(32, 4).Fill(0x7F)));
        Assert.Contains("chunk of the sparse image is out of range", await Refused(b => b.AsSpan(36, 4).Clear()));
        Assert.Contains("chunk of the sparse image is out of range", await Refused(b => b.AsSpan(16, 4).Clear()));
        Assert.Contains("cut short", await RefusedAsync(Write("short.img", sparse[..20]), "img"));
        Assert.Contains("damaged", await RefusedAsync(Write("cut.img", sparse[..(sparse.Length / 2)]), "img"));
        // 2^58 bytes of nothing: no file system, no memory asked for.
        var huge = new byte[28 + 12];
        sparse.AsSpan(0, 28).CopyTo(huge);
        BitConverter.TryWriteBytes(huge.AsSpan(12), 1 << 26);
        huge.AsSpan(16, 4).Fill(0xFF);
        BitConverter.TryWriteBytes(huge.AsSpan(20), 1);
        BitConverter.TryWriteBytes(huge.AsSpan(28), 0xCAC3);
        huge.AsSpan(32, 4).Fill(0xFF);
        huge[36] = 12;
        await UnsupportedAsync(Write("huge.img", huge), "img");
    }

    // ───────── Refused ─────────

    [Fact]
    public async Task File_systems_filee_does_not_know_are_refused()
    {
        await UnsupportedAsync(Write("blank.img", new byte[1 << 20]), "img");
        // LZMA runs that aren't .xz streams (the only kind Apple's tools write), and block tables that overlap.
        var dmg = Dmg(Fat(Entries(), 12), [DmgRun.Raw], chunkSectors: 64);
        var lzma = Mish(dmg);
        for (var i = 0; i < BinaryPrimitives.ReadInt32BigEndian(lzma.AsSpan(200)); i++)
        {
            if (BinaryPrimitives.ReadUInt32BigEndian(lzma.AsSpan(204 + i * 40)) == 1)
                BinaryPrimitives.WriteUInt32BigEndian(lzma.AsSpan(204 + i * 40), 0x80000008);
        }
        Assert.Contains("LZMA", await RefusedAsync(Write("lzma.dmg", WithMish(dmg, lzma)), "dmg"));
        var overlap = Mish(dmg);
        var raw = Enumerable.Range(0, BinaryPrimitives.ReadInt32BigEndian(overlap.AsSpan(200)))
            .Where(i => BinaryPrimitives.ReadUInt32BigEndian(overlap.AsSpan(204 + i * 40)) == 1).Take(2).ToArray();
        overlap.AsSpan(204 + raw[0] * 40 + 8, 8).CopyTo(overlap.AsSpan(204 + raw[1] * 40 + 8));
        Assert.Contains("overlap", await RefusedAsync(Write("overlap.dmg", WithMish(dmg, overlap)), "dmg"));
    }

    [Fact]
    public async Task A_bridge_disc_with_a_broken_udf_part_is_read_by_its_iso9660_part()
    {
        var image = Udf(Entries(), bridge: true);
        image.AsSpan(256 * 2048, 2048).Clear();
        var folder = await UnpackAsync(Write("bridge.iso", image), "iso");
        Assert.Equal(["README.TXT"], Directory.GetFiles(folder).Select(Path.GetFileName));
    }

    // ───────── Hostile and damaged images ─────────

    [Fact]
    public async Task Encrypted_images_are_refused()
    {
        var dmg = Dmg(Fat(Entries(), 12), [DmgRun.Zlib]);
        "encrcdsa"u8.CopyTo(dmg);
        Assert.Contains("password", await RefusedAsync(Write("locked.dmg", dmg), "dmg"));
        var bitlocker = new byte[1 << 20];
        bitlocker[0] = 0xEB;
        "-FVE-FS-"u8.CopyTo(bitlocker.AsSpan(3));
        Assert.Contains("password", await RefusedAsync(Write("bitlocker.img", Gpt(("bitlocker", bitlocker))), "img"));
        var luks = new byte[1 << 20];
        ((ReadOnlySpan<byte>)[0x4C, 0x55, 0x4B, 0x53, 0xBA, 0xBE]).CopyTo(luks);
        Assert.Contains("password", await RefusedAsync(Write("luks.img", Mbr((0x83, luks))), "img"));
    }

    [Fact]
    public async Task Loops_in_folders_and_chains_are_damage()
    {
        // FAT: a folder chain that comes back to its first cluster; a folder whose entry names the root's cluster.
        Assert.Contains("damaged", await RefusedAsync(Write("chain.img", Fat(Entries(), 16, loop: true)), "img"));
        var fat32 = Fat([new("a/", null), new("a/b.txt", [1])], 32);
        PointFolderAt(fat32, "A          ", RootCluster(fat32));
        Assert.Contains("damaged", await RefusedAsync(Write("folders.img", fat32), "img"));
        // UDF: a folder that is the root again.
        Assert.Contains("damaged", await RefusedAsync(Write("loop.iso", Udf(Entries(), loop: true)), "iso"));
        // MBR: extended partitions that come back to the first one.
        Assert.Contains("loop", await RefusedAsync(Write("ebr.img", Extended([Fat(Entries(), 12), Fat(Entries(), 12)], loop: true)), "img"));
    }

    private static uint RootCluster(byte[] fat32) => BinaryPrimitives.ReadUInt32LittleEndian(fat32.AsSpan(44));

    /// <summary>Points the folder entry <paramref name="shortName"/> (in the root) at <paramref name="cluster"/>.</summary>
    private static void PointFolderAt(byte[] image, string shortName, uint cluster)
    {
        var name = System.Text.Encoding.ASCII.GetBytes(shortName);
        var at = image.AsSpan().IndexOf(name);
        Assert.True(at > 0);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(at + 26), (ushort)cluster);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(at + 20), (ushort)(cluster >> 16));
    }

    [Fact]
    public async Task Bombs_and_entry_floods_are_refused()
    {
        // A file whose size says 4 GB on a 1.44 MB floppy: the listing is a bomb.
        var floppy = Fat([new("big.bin", Noise(4096, 1))], 12);
        var entry = floppy.AsSpan().IndexOf("BIG     BIN"u8);
        BinaryPrimitives.WriteUInt32LittleEndian(floppy.AsSpan(entry + 28), uint.MaxValue);
        ArchiveSafety.TestLimits.Value = (1 << 20, 100, ArchiveSafety.MaxEntries);
        try
        {
            Assert.Contains("decompression bomb", await RefusedAsync(Write("bomb.img", floppy), "img"));
        }
        finally
        {
            ArchiveSafety.TestLimits.Value = null;
        }

        ArchiveSafety.TestLimits.Value = (ArchiveSafety.RatioFloor, ArchiveSafety.MaxRatio, 20);
        try
        {
            List<TestEntry> many = [.. Enumerable.Range(0, 40).Select(i => new TestEntry($"f{i}.txt", [(byte)i]))];
            Assert.Contains("entries", await RefusedAsync(Write("many.img", Fat(many, 16)), "img"));
            Assert.Contains("entries", await RefusedAsync(Write("many.iso", Udf(many)), "iso"));
        }
        finally
        {
            ArchiveSafety.TestLimits.Value = null;
        }
    }

    [Fact]
    public async Task Damaged_tables_and_block_lists_are_refused()
    {
        var entries = Entries();
        // GPT: a partition beyond the end of the disk.
        var gpt = Gpt(("data", Fat(entries, 12)));
        BinaryPrimitives.WriteUInt64LittleEndian(gpt.AsSpan(1024 + 32), 1UL << 40);
        BinaryPrimitives.WriteUInt64LittleEndian(gpt.AsSpan(1024 + 40), (1UL << 40) + 100);
        Assert.Contains("beyond the end", await RefusedAsync(Write("gpt.img", gpt), "img"));

        var dmg = Dmg(Fat(entries, 12), [DmgRun.Zlib]);
        var koly = dmg.Length - 512;
        // The block list beyond the end of the file.
        var list = (byte[])dmg.Clone();
        BinaryPrimitives.WriteUInt64BigEndian(list.AsSpan(koly + 224), (ulong)dmg.Length);
        Assert.Contains("damaged", await RefusedAsync(Write("list.dmg", list), "dmg"));
        // A run beyond the end of the file, and a buffer larger than any real DMG asks for.
        var mish = Mish(dmg);
        var run = (byte[])mish.Clone();
        BinaryPrimitives.WriteInt64BigEndian(run.AsSpan(204 + 24), dmg.Length * 4L);
        Assert.Contains("damaged", await RefusedAsync(Write("run.dmg", WithMish(dmg, run)), "dmg"));
        var buffer = (byte[])mish.Clone();
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(32), uint.MaxValue);
        Assert.Contains("buffer", await RefusedAsync(Write("buffer.dmg", WithMish(dmg, buffer)), "dmg"));
        // XML nested deeper than any property list.
        var deep = WithXml(dmg, "<?xml version=\"1.0\"?><plist>" + string.Concat(Enumerable.Repeat("<array>", 5000)) + "</plist>");
        Assert.Contains("damaged", await RefusedAsync(Write("deep.dmg", deep), "dmg"));
    }

    [Theory]
    [InlineData(DmgRun.Lzfse)]
    [InlineData(DmgRun.Lzma)]
    public async Task Damaged_compressed_runs_are_refused(DmgRun kind)
    {
        var dmg = Dmg(Fat(Entries(), 12), [kind], chunkSectors: 8);
        var mish = Mish(dmg);
        var packed = BinaryPrimitives.ReadInt64BigEndian(mish.AsSpan(204 + 32));
        // Cut short: the chunk's data ends before its stream does.
        var cut = (byte[])mish.Clone();
        BinaryPrimitives.WriteInt64BigEndian(cut.AsSpan(204 + 32), packed / 2);
        Assert.Contains("damaged", await RefusedAsync(Write("cut.dmg", WithMish(dmg, cut)), "dmg"));
        // A run of one sector whose LZFSE data unpacks to eight: more than the run holds.
        if (kind == DmgRun.Lzfse)
        {
            var small = (byte[])mish.Clone();
            BinaryPrimitives.WriteInt64BigEndian(small.AsSpan(204 + 16), 1);
            Assert.Contains("damaged", await RefusedAsync(Write("small.dmg", WithMish(dmg, small)), "dmg"));
        }
    }

    [Fact]
    public async Task Lzfse_runs_larger_than_their_data_can_be_are_refused_before_they_are_read()
    {
        var dmg = Dmg(Fat(Entries(), 12), [DmgRun.Lzfse], chunkSectors: 8);
        var mish = Mish(dmg);
        BinaryPrimitives.WriteInt64BigEndian(mish.AsSpan(204 + 24), 0);
        BinaryPrimitives.WriteInt64BigEndian(mish.AsSpan(204 + 32), 8 * 512 * 3);
        Assert.Contains("larger than the data", await RefusedAsync(Write("large.dmg", WithMish(dmg, mish)), "dmg"));
    }

    /// <summary>The block table of a DMG made by <see cref="Dmg"/>.</summary>
    private static byte[] Mish(byte[] dmg)
    {
        var xml = Xml(dmg);
        var start = xml.IndexOf("<data>", StringComparison.Ordinal) + 6;
        return Convert.FromBase64String(xml[start..xml.IndexOf("</data>", StringComparison.Ordinal)]);
    }

    private static string Xml(byte[] dmg)
    {
        var koly = dmg.AsSpan(dmg.Length - 512);
        var offset = (int)BinaryPrimitives.ReadUInt64BigEndian(koly[216..]);
        var length = (int)BinaryPrimitives.ReadUInt64BigEndian(koly[224..]);
        return System.Text.Encoding.UTF8.GetString(dmg, offset, length);
    }

    private static byte[] WithMish(byte[] dmg, byte[] mish)
    {
        var xml = Xml(dmg);
        var start = xml.IndexOf("<data>", StringComparison.Ordinal) + 6;
        return WithXml(dmg, xml[..start] + Convert.ToBase64String(mish) + xml[xml.IndexOf("</data>", StringComparison.Ordinal)..]);
    }

    /// <summary>The DMG with another XML block list (appended before the trailer, which then points at it).</summary>
    private static byte[] WithXml(byte[] dmg, string xml)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(xml);
        var body = dmg.AsSpan(0, dmg.Length - 512);
        var koly = dmg.AsSpan(dmg.Length - 512).ToArray();
        BinaryPrimitives.WriteUInt64BigEndian(koly.AsSpan(216), (ulong)body.Length);
        BinaryPrimitives.WriteUInt64BigEndian(koly.AsSpan(224), (ulong)bytes.Length);
        return [.. body, .. bytes, .. koly];
    }

    [Fact]
    public async Task Disk_images_keep_their_mark_of_the_web()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Mark of the Web is a Windows (NTFS) stream.");
        var image = Write("download.img", Fat(Entries(), 12));
        var mark = Filee.Core.Platform.MarkOfTheWeb.Internet(new Uri("https://example.com/download.img"));
        Assert.SkipUnless(Filee.Core.Platform.MarkOfTheWeb.TryWrite(image, mark), "The temp drive holds no NTFS streams.");
        var folder = await UnpackAsync(image, "img");
        Assert.All(Directory.GetFiles(folder, "*", SearchOption.AllDirectories), f => Assert.Equal(mark, Filee.Core.Platform.MarkOfTheWeb.Read(f)));
    }
}
