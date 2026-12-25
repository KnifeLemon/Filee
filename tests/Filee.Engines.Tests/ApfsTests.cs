// APFS containers unpacked in-process (DiskImageApfs), from images ApfsBuilder writes: block sizes, hashed and plain
// names, files in pieces and with holes, several volumes, hard links, links left out, files macOS compressed; then
// encrypted volumes, damaged and looping structures. 7-Zip, where present, unpacks the same images to the same files,
// names and times. DMGs from macOS' hdiutil are DiskImageTests'.

using System.Buffers.Binary;
using Filee.Engines.Archives;
using static Filee.Engines.Tests.ArchiveBuilders;

namespace Filee.Engines.Tests;

public class ApfsTests(EngineFixture fx) : VolumeTestBase(fx), IClassFixture<EngineFixture>
{
    public static TheoryData<string> Variants() => [.. OptionsByName.Keys];

    private static readonly Dictionary<string, ApfsOptions> OptionsByName = new()
    {
        ["case insensitive"] = new ApfsOptions(),
        ["case sensitive"] = new ApfsOptions(CaseSensitive: true),
        ["plain names"] = new ApfsOptions(PlainNames: true),
        ["16K blocks"] = new ApfsOptions(BlockSize: 16384),
        ["fragments"] = new ApfsOptions(Fragment: true),
        ["holes"] = new ApfsOptions(Sparse: true),
        ["cloned files"] = new ApfsOptions(Cloned: true),
        ["older objects"] = new ApfsOptions(Older: true),
        ["zlib"] = new ApfsOptions(Compression: MacCompression.Zlib),
        ["LZVN"] = new ApfsOptions(Compression: MacCompression.Lzvn, Fragment: true),
        ["LZFSE"] = new ApfsOptions(Compression: MacCompression.Lzfse),
        ["stored"] = new ApfsOptions(Compression: MacCompression.Stored),
    };

    /// <summary>
    /// What 7-Zip doesn't unpack: blocks larger than 4 KB, holes (it copies block 0 for them), object maps with older
    /// entries, data without an inode of its number, LZFSE, and stored chunks in a resource fork.
    /// </summary>
    private static readonly string[] NotForSevenZip = ["16K blocks", "holes", "older objects", "cloned files", "LZFSE", "stored"];

    public static TheoryData<string> SevenZipVariants() => [.. OptionsByName.Keys.Except(NotForSevenZip)];

    /// <summary><see cref="VolumeTestBase.Entries"/> and enough small files for a file tree of several levels.</summary>
    private static List<TestEntry> Files(bool ascii = false) =>
    [
        .. Entries(ascii),
        .. Enumerable.Range(0, 150).Select(i => new TestEntry($"many/file number {i:D3}.txt", Words(200 + i))),
    ];

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task Volumes_unpack_in_process(string variant)
    {
        var entries = Files();
        await AssertUnpacksAsync(ApfsBuilder.Build(entries, OptionsByName[variant]), entries);
    }

    [Theory]
    [MemberData(nameof(SevenZipVariants))]
    public async Task Sevenzip_unpacks_the_same_volumes_to_the_same_files(string variant)
    {
        Assert.SkipUnless(SevenZipExe is not null, "7-Zip is the independent reader of the builder's images; it is missing (pwsh build/fetch-engines.ps1 -Only 7zip)");
        var entries = Files();
        await AssertSevenZipAgreesAsync(ApfsBuilder.Build(entries, OptionsByName[variant]), entries, variant);
    }

    [Fact]
    public async Task Hard_links_unpack_as_files_and_links_are_left_out()
    {
        var entries = Files();
        (string, string)[] links = [("empty/again.bin", "NOISE.BIN"), ("second name.txt", "readme.txt")];
        entries.RemoveAll(e => e.Name == "empty/");
        List<TestEntry> all = [.. entries, .. links.Select(l => entries.Single(e => e.Name == l.Item2) with { Name = l.Item1 })];
        await AssertUnpacksAsync(ApfsBuilder.Build(entries, new ApfsOptions(HardLinks: links, Links: true)), all);
    }

    [Fact]
    public async Task Volumes_of_a_container_get_their_folders()
    {
        var entries = Files();
        List<TestEntry> other = [new("a.txt", [1]), new("sub/b.txt", [2, 3])];
        var folder = await UnpackAsync(Write("two.img", ApfsBuilder.Build([("시스템", entries), ("Data", other)])));
        Assert.Equal(new SortedDictionary<string, string>(Expected(entries, "1 시스템/").Concat(Expected(other, "2 Data/")).ToDictionary(), StringComparer.Ordinal), Snapshot(folder));

        // The container in a DMG's partition, next to another volume.
        var disk = DiskImageBuilders.Gpt([("EFI", DiskImageBuilders.Fat([new("boot.txt", [1])], 16, "EFI")), ("disk image", ApfsBuilder.Build(other))], 2048);
        var both = await UnpackAsync(Write("disk.dmg", DiskImageBuilders.Dmg(disk, [DmgRun.Zlib, DmgRun.Lzma])), "dmg");
        Assert.Equal(["1 EFI/boot.txt", "2 Filee APFS/a.txt", "2 Filee APFS/sub/b.txt"], Snapshot(both).Keys);
    }

    // ───────── Refused ─────────

    [Fact]
    public async Task Encrypted_volumes_are_refused_and_other_kinds_refused_by_name()
    {
        Assert.Contains("password", await RefusedAsync(ApfsBuilder.Build(Files(), new ApfsOptions(Encrypted: true))));
        foreach (var (block, offset, value, reason) in new[] { ("superblock", 64, 1, "10.12"), ("superblock", 65, 1, "Fusion"), ("volume", 56, 0x21, "sealed") })
        {
            var image = ApfsBuilder.Build(Files(), new ApfsOptions(Older: true), (i, l) => l.Change(i, l.Blocks[block], b => b[l.Blocks[block] + offset] = (byte)value));
            Assert.Contains(reason, await UnsupportedAsync(image));
        }
    }

    /// <summary>One field changed at a time (its object's checksum made right again), and what the refusal must say.</summary>
    [Fact]
    public async Task Damaged_volumes_are_refused()
    {
        async Task Case(string message, Func<ApfsLayout, int> at, Action<byte[], int> change) =>
            Assert.Contains(message, await RefusedAsync(ApfsBuilder.Build(Files(ascii: true), new ApfsOptions(Older: true),
                (i, l) => l.Change(i, at(l), b => change(b, at(l))))));
        static void Set(byte[] image, int at, long value) => BinaryPrimitives.WriteInt64LittleEndian(image.AsSpan(at), value);

        // A bit wrong anywhere in an object; no superblock left at all.
        var flipped = ApfsBuilder.Build(Files(), patch: (i, l) => i[l.Blocks["files"] + 2000] ^= 1);
        Assert.Contains("checksum", await RefusedAsync(flipped));
        var none = ApfsBuilder.Build(Files(), patch: (i, _) => { i[1000] ^= 1; i[2 * 4096 + 1000] ^= 1; i[4 * 4096 + 1000] ^= 1; });
        Assert.Contains("superblock", await RefusedAsync(none));
        await Case("invalid container superblock", _ => 0, (i, _) => i[37] = 1);

        // Addresses outside the container; an object of another kind; one that the map doesn't have.
        await Case("outside the volume", l => l.Blocks["superblock"] + 160, (i, at) => Set(i, at, 1L << 40));
        await Case("not of the kind", l => l.Blocks["superblock"] + 160, (i, at) => Set(i, at, 1));
        await Case("object is missing", l => l.Blocks["superblock"] + 184, (i, at) => Set(i, at, 999_999));
        await Case("object is missing", l => l.Blocks["volume"] + 136, (i, at) => Set(i, at, 1));

        // The file tree: too many records, a table past the node, a level that isn't one less, a child that is the root.
        await Case("out of bounds", l => l.Blocks["files"] + 36, (i, at) => i[at + 1] = 0xFF);
        await Case("out of bounds", l => l.Blocks["files"] + 40, (i, at) => i[at + 1] = 0xFF);
        await Case("out of bounds", l => l.Blocks["files"] + 56, (i, at) => i[at + 1] = 0xFF);
        await Case("not at its level", l => l.Blocks["files"] + 34, (i, at) => i[at] = 9);
        await Case("form a loop", l => l.Blocks["files"], (i, at) =>
        {
            var value = BinaryPrimitives.ReadUInt16LittleEndian(i.AsSpan(at + 56 + 4));
            i.AsSpan(at + 8, 8).CopyTo(i.AsSpan(at + 4096 - 40 - value));
        });
        await Case("form a loop", l => l.Blocks["files"], (i, at) =>
        {
            // The first child twice.
            var (first, second) = (BinaryPrimitives.ReadUInt16LittleEndian(i.AsSpan(at + 56 + 4)), BinaryPrimitives.ReadUInt16LittleEndian(i.AsSpan(at + 56 + 8 + 4)));
            i.AsSpan(at + 4096 - 40 - first, 8).CopyTo(i.AsSpan(at + 4096 - 40 - second));
        });

        // Files: extended fields past the inode, a negative size, more data than its extents hold.
        await Case("inode is out of bounds", l => l.Records["NOISE.BIN"] + 92, (i, at) => i[at + 1] = 0x7F);
        await Case("size is out of bounds", l => l.Records["NOISE.BIN"], (i, at) => i[Size(i, at) + 7] = 0x80);
        await Case("extents end before", l => l.Records["NOISE.BIN"], (i, at) => i[Size(i, at) + 2] = 1);
        await Case("header is missing", l => l.Records["zero.txt"], (i, at) => i[at + 68] = 0x20);
        await Case("root folder is missing", l => l.Records["/"] + 80, (i, at) => i[at + 1] = 0x81);

        // An image cut off in the middle.
        var whole = ApfsBuilder.Build(Files());
        Assert.Contains("beyond the end", await RefusedAsync(whole[..(whole.Length / 4096 / 2 * 4096)]));
    }

    [Fact]
    public async Task Folders_that_loop_are_refused()
    {
        // The entry of "deep folder" in "Documents" leads to "Documents" itself.
        var image = ApfsBuilder.Build(Files(ascii: true), patch: (i, l) =>
        {
            var name = i.AsSpan().IndexOf("deep folder\0"u8);
            Assert.True(name > 0);
            ulong Number(string path) => InodeNumber(i, l, path);
            var (from, to) = (Number("Documents/deep folder/"), Number("Documents/"));
            // Every folder entry (18 byte value) that names it.
            for (var block = 0; block < i.Length; block += 4096)
            {
                for (var at = block; at < block + 4096 - 18; at += 8)
                {
                    if (BinaryPrimitives.ReadUInt64LittleEndian(i.AsSpan(at)) == from && i[at + 16] == 4 && i[at + 17] == 0)
                        l.Change(i, at, b => BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(at), to));
                }
            }
        });
        Assert.Contains("loop", await RefusedAsync(image));
    }

    [Fact]
    public async Task Bombs_and_deep_folders_are_refused()
    {
        var huge = ApfsBuilder.Build(Files(ascii: true), new ApfsOptions(), (i, l) =>
            l.Change(i, l.Records["NOISE.BIN"], b => b[Size(b, l.Records["NOISE.BIN"]) + 6] = 4)); // a petabyte
        Assert.Contains("decompression bomb", await RefusedAsync(huge));

        List<TestEntry> deep = [new(string.Concat(Enumerable.Repeat("d/", 140)) + "x.txt", [1])];
        Assert.Contains("nested too deeply", await RefusedAsync(ApfsBuilder.Build(deep)));

        ArchiveSafety.TestLimits.Value = (ArchiveSafety.RatioFloor, ArchiveSafety.MaxRatio, 20);
        try
        {
            Assert.Contains("entries", await RefusedAsync(ApfsBuilder.Build(Files())));
        }
        finally
        {
            ArchiveSafety.TestLimits.Value = null;
        }
    }

    /// <summary>Where the size of a file's data lies: the stream is the last of its inode's extended fields, after the name.</summary>
    private static int Size(byte[] image, int inode) =>
        inode + 96 + 8 + ((BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(inode + 98)) + 7) & ~7);

    /// <summary>The number of an inode without data of its own: its value holds it as the number of its stream.</summary>
    private static ulong InodeNumber(byte[] image, ApfsLayout layout, string path) =>
        BinaryPrimitives.ReadUInt64LittleEndian(image.AsSpan(layout.Records[path] + 8));
}
