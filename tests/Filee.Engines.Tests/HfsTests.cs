// Classic HFS volumes unpacked in-process (DiskImageHfs), from images HfsBuilder writes after Inside Macintosh: Files:
// block sizes, Mac OS Roman names, files in more pieces than a record's three extents, an HFS+ volume in an HFS wrapper,
// then damaged and looping structures. 7-Zip reads the wrapped volume; it doesn't open classic HFS, so nothing but the
// builder checks that.

using System.Buffers.Binary;
using System.Text;
using Xunit;
using static Filee.Engines.Tests.ArchiveBuilders;
using static Filee.Engines.Tests.DiskImageBuilders;

namespace Filee.Engines.Tests;

public sealed class HfsTests(EngineFixture fx) : VolumeTestBase(fx), IClassFixture<EngineFixture>
{
    private static List<TestEntry> MacEntries() =>
    [
        .. Entries(ascii: true),
        new("Caf\u00e9 \u00fcber.txt", "accents"u8.ToArray()),
        .. Enumerable.Range(0, 60).Select(i => new TestEntry($"many/file {i:000}.txt", Words(i * 40))),
    ];

    [Theory]
    [InlineData(512, false)]
    [InlineData(4096, false)]
    [InlineData(1536, true)]
    public async Task Volumes_unpack(int blockSize, bool fragment) =>
        await AssertUnpacksAsync(HfsBuilder.Build(MacEntries(), blockSize, fragment), MacEntries(), tolerance: 1);

    [Fact]
    public async Task An_hfs_plus_volume_in_an_hfs_wrapper_unpacks()
    {
        var image = HfsBuilder.Wrap(HfsPlusBuilder.Build(Entries()));
        await AssertUnpacksAsync(image, Entries(), tolerance: 1);
        if (SevenZipExe is not null)
        {
            // 7-Zip keeps names decomposed: ASCII ones here.
            var entries = Entries(ascii: true);
            image = HfsBuilder.Wrap(HfsPlusBuilder.Build(entries));
            await AssertSevenZipAgreesAsync(image, entries, "HFS+ in a wrapper", tolerance: 1, label: new HfsPlusOptions().Label);
        }
    }

    [Fact]
    public async Task Beside_other_volumes_it_gets_a_folder()
    {
        var folder = await UnpackAsync(Write("disk.img", Gpt(("data", Fat(Entries(ascii: true), 12)), ("old mac", HfsBuilder.Build(Entries(ascii: true))))));
        var found = Snapshot(folder);
        foreach (var (path, hash) in Expected(Entries(ascii: true), "2 " + HfsBuilder.Label + "/"))
            Assert.Equal(hash, found[path]);
    }

    [Fact]
    public async Task Damaged_volumes_are_refused()
    {
        async Task<string> Refused(Action<byte[]> patch, bool fragment = false)
        {
            var image = HfsBuilder.Build(MacEntries(), 512, fragment);
            patch(image);
            return (await Assert.ThrowsAsync<InvalidDataException>(() => UnpackAsync(Write("bad.img", image)))).Message;
        }
        static Span<byte> Mdb(byte[] image) => image.AsSpan(1024);
        static int Catalog(byte[] image) => BinaryPrimitives.ReadUInt16BigEndian(Mdb(image)[28..]) * 512 + BinaryPrimitives.ReadUInt16BigEndian(Mdb(image)[150..]) * 512;

        Assert.Contains("volume header", await Refused(i => Mdb(i).Slice(18, 2).Clear()));
        Assert.Contains("volume header", await Refused(i => BinaryPrimitives.WriteUInt32BigEndian(Mdb(i)[20..], 700)));
        Assert.Contains("catalog header", await Refused(i => BinaryPrimitives.WriteUInt32BigEndian(Mdb(i)[146..], uint.MaxValue / 16)));
        Assert.Contains("outside the volume", await Refused(i => BinaryPrimitives.WriteUInt16BigEndian(Mdb(i)[150..], 0xFFF0)));
        Assert.Contains("end before its size", await Refused(i => Mdb(i).Slice(130, 4).Clear(), fragment: true));
        // The first leaf leads back to itself, then to nowhere.
        Assert.Contains("loop", await Refused(i => BinaryPrimitives.WriteUInt32BigEndian(i.AsSpan(Catalog(i) + 512), 1)));
        Assert.Contains("outside its file", await Refused(i => BinaryPrimitives.WriteUInt32BigEndian(i.AsSpan(Catalog(i) + 512), 1_000_000)));
        // A record that starts before its node's descriptor ends.
        Assert.Contains("out of bounds", await Refused(i => BinaryPrimitives.WriteUInt16BigEndian(i.AsSpan(Catalog(i) + 1024 - 2), 3)));
        // The volume cut in the middle of its files.
        var whole = HfsBuilder.Build(MacEntries());
        await Assert.ThrowsAsync<InvalidDataException>(() => UnpackAsync(Write("cut.img", whole[..(whole.Length / 2)])));
    }
}

/// <summary>Writes HFS volumes from Inside Macintosh: Files, independently of DiskImageHfs.</summary>
internal static class HfsBuilder
{
    public const string Label = "Old Mac";

    private static readonly Encoding MacRoman = CodePagesEncodingProvider.Instance.GetEncoding(10000)!;

    /// <param name="fragment">Every block of a file apart from the next: all but three extents are in the overflow file.</param>
    public static byte[] Build(IReadOnlyList<TestEntry> entries, int blockSize = 512, bool fragment = false)
    {
        var blocks = new List<byte[]>();
        var overflow = new List<(uint File, ushort First, byte[] Extents)>();

        // Writes a fork and returns its first three extents.
        byte[] Fork(byte[] data, uint file, bool pieces)
        {
            var extents = new List<(int Start, int Count)>();
            for (var at = 0; at < data.Length; at += blockSize)
            {
                if (pieces && at > 0)
                    blocks.Add(new byte[blockSize]);
                if (pieces || at == 0)
                    extents.Add((blocks.Count, 0));
                extents[^1] = (extents[^1].Start, extents[^1].Count + 1);
                var block = new byte[blockSize];
                data.AsSpan(at, Math.Min(blockSize, data.Length - at)).CopyTo(block);
                blocks.Add(block);
            }
            var first = new byte[12];
            var mapped = 0;
            foreach (var (n, three) in extents.Chunk(3).Index())
            {
                var record = n == 0 ? first : new byte[12];
                foreach (var (i, extent) in three.Index())
                {
                    BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(i * 4), (ushort)extent.Start);
                    BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(i * 4 + 2), (ushort)extent.Count);
                }
                if (n > 0)
                    overflow.Add((file, (ushort)mapped, record));
                mapped += three.Sum(e => e.Count);
            }
            return first;
        }

        static byte[] Key(uint parent, byte[] name)
        {
            var key = new byte[(7 + name.Length + 1) & ~1];
            key[0] = (byte)(6 + name.Length);
            BinaryPrimitives.WriteUInt32BigEndian(key.AsSpan(2), parent);
            key[6] = (byte)name.Length;
            name.CopyTo(key, 7);
            return key;
        }
        static uint Stamp(DateTime time) => (uint)(time.ToLocalTime() - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Local)).TotalSeconds;

        var catalog = new List<(uint Parent, byte[] Name, byte[] Data)>();
        void Folder(uint number, uint parent, string name, DateTime time)
        {
            var record = new byte[70];
            record[0] = 1;
            BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(6), number);
            BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(10), Stamp(time) - 86400);
            BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(14), Stamp(time));
            catalog.Add((parent, MacRoman.GetBytes(name), record));
            var thread = new byte[46];
            thread[0] = 3;
            BinaryPrimitives.WriteUInt32BigEndian(thread.AsSpan(10), parent);
            thread[14] = (byte)name.Length;
            MacRoman.GetBytes(name).CopyTo(thread, 15);
            catalog.Add((number, [], thread));
        }

        var next = 16u;
        var folders = new Dictionary<string, uint> { [""] = 2 };
        uint Parent(string path, DateTime time)
        {
            if (folders.TryGetValue(path, out var known))
                return known;
            var slash = path.LastIndexOf('/');
            var parent = Parent(slash < 0 ? "" : path[..slash], time);
            folders[path] = next;
            Folder(next, parent, path[(slash + 1)..], time);
            return next++;
        }
        Folder(2, 1, Label, KnownTime);
        foreach (var entry in entries.Where(e => e.IsFolder))
            Parent(entry.Name.TrimEnd('/'), entry.Time);
        foreach (var entry in entries.Where(e => !e.IsFolder))
        {
            var slash = entry.Name.LastIndexOf('/');
            var parent = Parent(slash < 0 ? "" : entry.Name[..slash], entry.Time);
            var number = next++;
            var record = new byte[102];
            record[0] = 2;
            "TEXTttxt"u8.CopyTo(record.AsSpan(4));
            BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(20), number);
            BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(26), entry.Data!.Length);
            BinaryPrimitives.WriteInt32BigEndian(record.AsSpan(30), (entry.Data.Length + blockSize - 1) / blockSize * blockSize);
            BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(44), Stamp(entry.Time) - 86400);
            BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(48), Stamp(entry.Time));
            Fork(entry.Data, number, fragment).CopyTo(record, 74);
            catalog.Add((parent, MacRoman.GetBytes(entry.Name[(slash + 1)..]), record));
        }

        // Index keys are of one length, 37 bytes and its byte.
        static byte[] IndexKey(byte[] key, int length)
        {
            var full = new byte[length];
            key.CopyTo(full, 0);
            full[0] = (byte)(length - 1);
            return full;
        }
        var tree = HfsPlusBuilder.Tree([.. catalog.OrderBy(c => c.Parent).ThenBy(c => MacRoman.GetString(c.Name), StringComparer.OrdinalIgnoreCase)
            .Select(c => (Key(c.Parent, c.Name), c.Data))], 512, 37, 0, 0, out _, k => IndexKey(k, 38));
        var catalogExtents = Fork(tree, 4, pieces: false);
        var extentsTree = overflow.Count == 0 ? [] : HfsPlusBuilder.Tree([.. overflow.OrderBy(o => o.File).ThenBy(o => o.First).Select(o =>
        {
            var key = new byte[8];
            key[0] = 7;
            BinaryPrimitives.WriteUInt32BigEndian(key.AsSpan(2), o.File);
            BinaryPrimitives.WriteUInt16BigEndian(key.AsSpan(6), o.First);
            return (key, o.Extents);
        })], 512, 7, 0, 0, out _, k => k);
        var overflowExtents = Fork(extentsTree, 3, pieces: false);
        Assert.True(blocks.Count < 65536, "test HFS volume with too many blocks");

        var start = 3 + (blocks.Count + 4095) / 4096;
        var image = new byte[start * 512 + blocks.Count * blockSize + 1024];
        var mdb = Header(blocks.Count, blockSize, start);
        BinaryPrimitives.WriteUInt32BigEndian(mdb.AsSpan(30), next);
        BinaryPrimitives.WriteInt32BigEndian(mdb.AsSpan(130), extentsTree.Length);
        overflowExtents.CopyTo(mdb, 134);
        BinaryPrimitives.WriteInt32BigEndian(mdb.AsSpan(146), tree.Length);
        catalogExtents.CopyTo(mdb, 150);
        mdb.CopyTo(image, 1024);
        mdb.CopyTo(image, image.Length - 1024);
        for (var i = 0; i < blocks.Count; i++)
        {
            image[1536 + i / 8] |= (byte)(0x80 >> i % 8);
            blocks[i].CopyTo(image, start * 512 + i * blockSize);
        }
        return image;
    }

    /// <summary>An HFS volume that only holds an HFS+ one, as Mac OS 8.1 made them.</summary>
    public static byte[] Wrap(byte[] hfsPlus)
    {
        const int blockSize = 4096, start = 4, first = 3;
        var count = (hfsPlus.Length + blockSize - 1) / blockSize;
        var image = new byte[start * 512 + (first + count) * blockSize + 1024];
        var mdb = Header(first + count, blockSize, start);
        "H+"u8.CopyTo(mdb.AsSpan(124));
        BinaryPrimitives.WriteUInt16BigEndian(mdb.AsSpan(126), first);
        BinaryPrimitives.WriteUInt16BigEndian(mdb.AsSpan(128), (ushort)count);
        mdb.CopyTo(image, 1024);
        mdb.CopyTo(image, image.Length - 1024);
        hfsPlus.CopyTo(image, start * 512 + first * blockSize);
        return image;
    }

    private static byte[] Header(int blocks, int blockSize, int start)
    {
        var mdb = new byte[512];
        "BD"u8.CopyTo(mdb);
        BinaryPrimitives.WriteUInt16BigEndian(mdb.AsSpan(10), 0x0100);
        BinaryPrimitives.WriteUInt16BigEndian(mdb.AsSpan(14), 3);
        BinaryPrimitives.WriteUInt16BigEndian(mdb.AsSpan(18), (ushort)blocks);
        BinaryPrimitives.WriteInt32BigEndian(mdb.AsSpan(20), blockSize);
        BinaryPrimitives.WriteInt32BigEndian(mdb.AsSpan(24), blockSize);
        BinaryPrimitives.WriteUInt16BigEndian(mdb.AsSpan(28), (ushort)start);
        mdb[36] = (byte)Label.Length;
        Encoding.ASCII.GetBytes(Label).CopyTo(mdb, 37);
        return mdb;
    }
}
