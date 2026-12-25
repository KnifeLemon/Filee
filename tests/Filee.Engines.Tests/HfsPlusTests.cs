// HFS+ and HFSX volumes unpacked in-process (DiskImageHfsPlus), from images HfsPlusBuilder writes: block and node sizes,
// both case sensitivities, files and the catalog in more pieces than a fork's own extents, hard links and folder links,
// links left out, files macOS compressed (zlib, LZVN, LZFSE, stored; in the attribute and in the resource fork); then
// damaged and looping structures. 7-Zip, where present, unpacks the same images to the same files, names and times, and
// DiscUtils reads the plain ones. DMGs from macOS' hdiutil are DiskImageTests'.

using System.Buffers.Binary;
using Filee.Engines.Archives;
using static Filee.Engines.Tests.ArchiveBuilders;

namespace Filee.Engines.Tests;

public class HfsPlusTests(EngineFixture fx) : VolumeTestBase(fx), IClassFixture<EngineFixture>
{
    public static TheoryData<string> Variants() => [.. OptionsByName.Keys];

    private static readonly Dictionary<string, HfsPlusOptions> OptionsByName = new()
    {
        ["HFS+"] = new HfsPlusOptions(),
        ["HFSX"] = new HfsPlusOptions(CaseSensitive: true),
        ["512 byte blocks"] = new HfsPlusOptions(BlockSize: 512),
        ["8K nodes"] = new HfsPlusOptions(NodeSize: 8192, BlockSize: 8192),
        ["32K nodes, 1K blocks"] = new HfsPlusOptions(NodeSize: 32768, BlockSize: 1024),
        ["fragments"] = new HfsPlusOptions(BlockSize: 1024, Fragment: true),
        ["fragmented catalog"] = new HfsPlusOptions(BlockSize: 1024, FragmentTrees: true, CaseSensitive: true),
        ["overflow with index nodes"] = new HfsPlusOptions(BlockSize: 512, OverflowNodeSize: 512, Fragment: true, FragmentTrees: true),
        ["zlib"] = new HfsPlusOptions(Compression: MacCompression.Zlib),
        ["LZVN"] = new HfsPlusOptions(Compression: MacCompression.Lzvn),
        ["LZFSE"] = new HfsPlusOptions(Compression: MacCompression.Lzfse),
        ["stored"] = new HfsPlusOptions(Compression: MacCompression.Stored),
        ["zlib fragments"] = new HfsPlusOptions(BlockSize: 1024, Fragment: true, Compression: MacCompression.Zlib),
    };

    /// <summary>
    /// What 7-Zip doesn't unpack: a file whose further extents lie in several nodes of the overflow file (DiscUtils
    /// reads those, see below), LZFSE, and stored chunks in a resource fork.
    /// </summary>
    private static readonly string[] NotForSevenZip = ["overflow with index nodes", "LZFSE", "stored"];

    public static TheoryData<string> SevenZipVariants() => [.. OptionsByName.Keys.Except(NotForSevenZip)];

    /// <summary><see cref="VolumeTestBase.Entries"/> and enough small files for a catalog with index nodes.</summary>
    private static List<TestEntry> Files(bool ascii = false) =>
    [
        .. Entries(ascii),
        .. Enumerable.Range(0, 60).Select(i => new TestEntry($"many/file number {i:D3}.txt", Words(200 + i))),
    ];

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task Volumes_unpack_in_process(string variant)
    {
        var entries = Files();
        await AssertUnpacksAsync(HfsPlusBuilder.Build(entries, OptionsByName[variant]), entries);
    }

    [Theory]
    [MemberData(nameof(SevenZipVariants))]
    public async Task Sevenzip_unpacks_the_same_volumes_to_the_same_files(string variant)
    {
        Assert.SkipUnless(SevenZipExe is not null, "7-Zip is the independent reader of the builder's images; it is missing (pwsh build/fetch-engines.ps1 -Only 7zip)");
        // 7-Zip keeps names decomposed: ASCII ones here.
        var entries = Files(ascii: true);
        await AssertSevenZipAgreesAsync(HfsPlusBuilder.Build(entries, OptionsByName[variant]), entries, variant, label: "Filee HFS");
    }

    [Fact]
    public async Task Hard_links_and_folder_links_unpack_as_what_they_lead_to()
    {
        var entries = Files(ascii: true);
        (string, string)[] shared = [("same report.txt", "Documents/Quarterly report.txt"), ("empty/noise again.bin", "NOISE.BIN"), ("many again/", "many/")];
        entries.RemoveAll(e => e.Name == "empty/");
        List<TestEntry> all =
        [
            .. entries,
            entries.Single(e => e.Name.EndsWith("report.txt", StringComparison.Ordinal)) with { Name = "same report.txt" },
            entries.Single(e => e.Name == "NOISE.BIN") with { Name = "empty/noise again.bin" },
            .. entries.Where(e => e.Name.StartsWith("many/", StringComparison.Ordinal)).Select(e => e with { Name = e.Name.Replace("many/", "many again/", StringComparison.Ordinal) }),
        ];
        await AssertUnpacksAsync(HfsPlusBuilder.Build(entries, new HfsPlusOptions(Shared: shared)), all);
    }

    [Fact]
    public async Task Links_devices_and_the_journal_are_left_out()
    {
        var entries = Files();
        await AssertUnpacksAsync(HfsPlusBuilder.Build(entries, new HfsPlusOptions(Links: true)), entries);
    }

    [Fact]
    public async Task Names_that_differ_by_case_are_both_kept()
    {
        List<TestEntry> entries = [new("Read Me.txt", "one"u8.ToArray()), new("read me.txt", "two"u8.ToArray())];
        var folder = await UnpackAsync(Write("volume.img", HfsPlusBuilder.Build(entries, new HfsPlusOptions(CaseSensitive: true))));
        Assert.Equal(["one", "two"], Directory.GetFiles(folder).Select(File.ReadAllText).Order());
    }

    [Fact]
    public async Task Partitions_and_dmgs_get_their_folders_and_labels()
    {
        var entries = Files();
        var disk = DiskImageBuilders.Apm(("disk image", HfsPlusBuilder.Build(entries, new HfsPlusOptions(Label: "설치"))), ("second", HfsPlusBuilder.Build([new("a.txt", [1])], new HfsPlusOptions(CaseSensitive: true, Label: "X"))));
        var folder = await UnpackAsync(Write("two.dmg", DiskImageBuilders.Dmg(disk, [DmgRun.Zlib, DmgRun.Lzfse])), "dmg");
        var tops = Directory.GetDirectories(folder).Select(d => Path.GetFileName(d)!).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["설치", "X"], tops.Select(t => t[(t.IndexOf(' ') + 1)..]));
        Assert.Equal(Expected(entries), Snapshot(Path.Combine(folder, tops[0])));
    }

    /// <summary>
    /// The library Filee read HFS+ with before reads the builder's plain volumes to the same files (compressed files and links aside).
    /// </summary>
    [Fact]
    public void Discutils_reads_the_same_volumes()
    {
        foreach (var options in new[] { new HfsPlusOptions(), new HfsPlusOptions(BlockSize: 1024, Fragment: true), new HfsPlusOptions(BlockSize: 512, OverflowNodeSize: 512, NodeSize: 8192, Fragment: true) })
        {
            var entries = Files(ascii: true);
            using var fs = new DiscUtils.HfsPlus.HfsPlusFileSystem(new MemoryStream(HfsPlusBuilder.Build(entries, options)));
            Assert.Equal("Filee HFS", fs.VolumeLabel);
            foreach (var entry in entries.Where(e => !e.IsFolder))
            {
                using var file = fs.OpenFile(entry.Name.Replace('/', '\\'), FileMode.Open, FileAccess.Read);
                var bytes = new byte[file.Length];
                file.ReadExactly(bytes);
                Assert.True(bytes.AsSpan().SequenceEqual(entry.Data), entry.Name);
            }
        }
    }

    // ───────── Refused ─────────

    [Fact]
    public async Task Compressed_files_of_other_kinds_are_refused_by_name()
    {
        var image = HfsPlusBuilder.Build(Files(ascii: true), new HfsPlusOptions(Compression: MacCompression.Zlib));
        image[image.AsSpan().IndexOf("fpmc"u8) + 4] = 13;
        Assert.Contains("method 13", await UnsupportedAsync(image));
    }

    /// <summary>One field changed at a time, and what the refusal must say.</summary>
    [Fact]
    public async Task Damaged_volumes_are_refused()
    {
        async Task Case(string message, Action<byte[], HfsPlusLayout> patch, HfsPlusOptions? options = null) =>
            Assert.Contains(message, await RefusedAsync(HfsPlusBuilder.Build(Files(ascii: true), options, patch)));
        static void Set(byte[] image, int at, uint value) => BinaryPrimitives.WriteUInt32BigEndian(image.AsSpan(at), value);

        // The volume header: a block size of 0 and one that is no power of two; a catalog outside the volume.
        await Case("volume header", (i, _) => Set(i, 1024 + 40, 0));
        await Case("volume header", (i, _) => Set(i, 1024 + 40, 4097));
        await Case("outside the volume", (i, _) => Set(i, 1024 + 272 + 16, 0x7FFFFFFF));
        await Case("size is out of bounds", (i, _) => Set(i, 1024 + 272, 1));
        await Case("catalog is missing", (i, _) => i.AsSpan(1024 + 272, 80).Clear());

        // The catalog: a header with a node size of 3, leaves that come back to the first, one that isn't a leaf,
        // records outside their node, more records than fit, a chain that ends too early.
        await Case("header is invalid", (i, l) => i[l.Catalog + 14 + 19] = 3);
        await Case("forms a loop", (i, l) => Set(i, l.Catalog + 2 * l.NodeSize, 1));
        await Case("leaves are broken", (i, l) => i[l.Catalog + 2 * l.NodeSize + 8] = 0);
        await Case("leaves are broken", (i, l) => Set(i, l.Catalog + l.NodeSize, 0));
        await Case("record is out of bounds", (i, l) => i[l.Catalog + 2 * l.NodeSize - 2] = 0x7F);
        await Case("record is out of bounds", (i, l) => i[l.Catalog + l.NodeSize + 14] = 0x7F);
        await Case("node is out of bounds", (i, l) => i[l.Catalog + l.NodeSize + 10] = 0x7F);
        await Case("node lies outside", (i, l) => Set(i, l.Catalog + 14 + 10, 0x00FFFFFF));

        // Folders that lie in each other; a folder nobody holds; a root that isn't there.
        await Case("form a loop", (i, l) => Set(i, l.Records["Documents/"] - KeyLength("Documents") + 2, BinaryPrimitives.ReadUInt32BigEndian(i.AsSpan(l.Records["Documents/deep folder/"] + 8))));
        await Case("lie in no folder", (i, l) => Set(i, l.Records["Documents/"] + 8, 0x1234567));
        await Case("root folder is missing", (i, l) => Set(i, l.Records["/"] + 8, 77));

        // Files: a size larger than their blocks, an extent outside the volume.
        await Case("size is out of bounds", (i, l) => Set(i, l.Records["NOISE.BIN"] + 88, 0x100));
        await Case("outside the volume", (i, l) => Set(i, l.Records["NOISE.BIN"] + 88 + 16, 0x7FFFFFF0));
        await Case("end before its size", (i, l) => Set(i, l.Records["NOISE.BIN"] + 88 + 16 + 4, 2));

        // Hard links that lead nowhere; an overflow tree whose root is an index of the same height again.
        var links = new HfsPlusOptions(Shared: [("again.bin", "NOISE.BIN")]);
        await Case("leads to nothing", (i, l) => Set(i, l.Records["again.bin"] + 44, 9999), links);
        var fragments = new HfsPlusOptions(BlockSize: 512, OverflowNodeSize: 512, Fragment: true);
        await Case("index is broken", (i, l) =>
        {
            var tree = (int)BinaryPrimitives.ReadUInt32BigEndian(i.AsSpan(1024 + 192 + 16)) * 512;
            var root = (int)BinaryPrimitives.ReadUInt32BigEndian(i.AsSpan(tree + 14 + 2));
            Set(i, tree + root * 512 + 14 + 12, (uint)root);
        }, fragments);

        // Compressed files: a header without its magic, a size its data can't have, a chunk outside the fork, broken data.
        var zlib = new HfsPlusOptions(Compression: MacCompression.Zlib);
        await Case("header is missing", (i, _) => i.AsSpan(1024 + 352, 80).Clear(), zlib);
        await Case("header is invalid", (i, _) => i[i.AsSpan().IndexOf("fpmc"u8)] = 0, zlib);
        await Case("size is out of bounds", (i, _) => i[i.AsSpan().IndexOf("fpmc\u0003"u8) + 8 + 5] = 1, zlib);
        await Case("chunk", (i, l) => Set(i, ResourceFork(i, l, "large.bin") + 256 + 8, 0xFFFFFFFF), zlib);
        await Case("too few chunks", (i, l) => Set(i, ResourceFork(i, l, "large.bin") + 256 + 4, 0), zlib);
        await Case("data is broken", (i, l) => i.AsSpan(ResourceFork(i, l, "large.bin") + 256 + 4 + 200, 500).Fill(0xEE), zlib);
        await Case("too few chunks", (i, l) => Set(i, ResourceFork(i, l, "large.bin"), 0), new HfsPlusOptions(Compression: MacCompression.Lzvn));

        // An image cut off in the middle.
        var whole = HfsPlusBuilder.Build(Files(ascii: true));
        Assert.Contains("beyond the end", await RefusedAsync(whole[..(whole.Length / 2)]));
    }

    /// <summary>A folder link to a folder that holds the link: refused, not unpacked until the disk is full.</summary>
    [Fact]
    public async Task Folder_links_in_circles_are_refused()
    {
        var image = HfsPlusBuilder.Build(Files(ascii: true), new HfsPlusOptions(Shared: [("many/inside itself/", "many/")]));
        Assert.Contains("loop", await RefusedAsync(image));
    }

    [Fact]
    public async Task Bombs_and_deep_folders_are_refused()
    {
        // A compressed file that says it unpacks to a petabyte.
        var image = HfsPlusBuilder.Build(Files(ascii: true), new HfsPlusOptions(Compression: MacCompression.Lzvn));
        BinaryPrimitives.WriteInt64LittleEndian(image.AsSpan(image.AsSpan().IndexOf("fpmc\u0008"u8) + 8), 1L << 50);
        Assert.Contains("decompression bomb", await RefusedAsync(image));

        List<TestEntry> deep = [new(string.Concat(Enumerable.Repeat("d/", 140)) + "x.txt", [1])];
        Assert.Contains("nested too deeply", await RefusedAsync(HfsPlusBuilder.Build(deep)));

        ArchiveSafety.TestLimits.Value = (ArchiveSafety.RatioFloor, ArchiveSafety.MaxRatio, 20);
        try
        {
            Assert.Contains("entries", await RefusedAsync(HfsPlusBuilder.Build(Files())));
        }
        finally
        {
            ArchiveSafety.TestLimits.Value = null;
        }
    }

    /// <summary>The length of a catalog key for <paramref name="name"/>.</summary>
    private static int KeyLength(string name) => 8 + name.Length * 2;

    /// <summary>Where the (unfragmented) resource fork of a file starts.</summary>
    private static int ResourceFork(byte[] image, HfsPlusLayout layout, string path) =>
        (int)BinaryPrimitives.ReadUInt32BigEndian(image.AsSpan(layout.Records[path] + 168 + 16)) * 4096;
}
