// SquashFS images unpacked in-process (DiskImageSquashFs) and AppImages unpacked for the engine installer (AppImage), from
// images SquashFsBuilder writes after the kernel's description of the format: every packing Filee reads, both kinds of
// inode, fragments, blocks of zeros, large folders, links and devices, then damaged, looping and lying structures. 7-Zip
// reads the same images, so the builder follows the format, not just Filee's reader.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Filee.Engines.Archives;
using Xunit;
using static Filee.Engines.Tests.ArchiveBuilders;
using static Filee.Engines.Tests.DiskImageBuilders;

namespace Filee.Engines.Tests;

public sealed class SquashFsTests(EngineFixture fx) : VolumeTestBase(fx), IClassFixture<EngineFixture>
{
    private readonly EngineFixture _fx = fx;

    /// <summary>Also a folder of more names than one run or one table block holds, and many small files for the fragments.</summary>
    private static List<TestEntry> Many() =>
    [
        .. Entries(),
        .. Enumerable.Range(0, 700).Select(i => new TestEntry($"많은 파일/an entry with a long name, number {i:0000}.txt", Words(i % 90 * 7))),
        new("exact.bin", Noise(131_072, 8)),
    ];

    public static TheoryData<string, int, bool, bool> Images => new()
    {
        { "gzip", 131_072, true, false },
        { "gzip", 4096, false, true },
        { "xz", 131_072, true, true },
        { "lzma", 65_536, true, false },
        { "lz4", 131_072, true, false },
        { "zstd", 1 << 20, true, true },
        { "zstd", 8192, true, false },
        { "stored", 131_072, true, false },
    };

    [Theory]
    [MemberData(nameof(Images))]
    public async Task Images_unpack(string compressor, int blockSize, bool fragments, bool extended)
    {
        var entries = Many();
        var image = SquashFsBuilder.Build(entries, new SquashFsOptions(compressor, blockSize, fragments, extended));
        await AssertUnpacksAsync(image, entries, tolerance: 1);
        if (SevenZipProgram.Executable is not null && compressor != "lz4") // which it doesn't read
            await AssertSevenZipAgreesAsync(image, entries, "SquashFS packed with " + compressor, tolerance: 1);
    }

    [Fact]
    public async Task Links_and_devices_are_left_out()
    {
        var image = SquashFsBuilder.Build(Entries(), new SquashFsOptions(Links: [("link.txt", "readme.txt"), ("문서/up", "../../etc/passwd")], Devices: true));
        await AssertUnpacksAsync(image, [.. Entries(), new("dev/", null)], tolerance: 1);
    }

    /// <summary>The same text packed by the reference LZ4 library (its fast and its best compressor), as 7-Zip can't check these.</summary>
    [Theory]
    [InlineData("FF1F54686520717569636B2062726F776E20666F78206A756D7073206F76657220746865206C617A7920646F672E20610100FF7DFF19000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F2021222324252627E5011B2F62630300"
        + "44006800C0656E642C207477656C76652B")]
    [InlineData("FF1F54686520717569636B2062726F776E20666F78206A756D7073206F76657220746865206C617A7920646F672E20610100FF7DFF19000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F2021222324252627E5011B2F62630300"
        + "44F00174686520656E642C207477656C76652B")]
    public void Lz4_blocks_of_the_reference_library_unpack(string hex)
    {
        var packed = Convert.FromHexString(hex);
        const string Fox = "The quick brown fox jumps over the lazy dog. ";
        byte[] text = [.. Encoding.ASCII.GetBytes(Fox + new string('a', 400)), .. Enumerable.Range(0, 40).Select(i => (byte)i),
            .. Encoding.ASCII.GetBytes(Fox + string.Concat(Enumerable.Repeat("abc", 30)) + "the end, twelve+")];
        var unpacked = new byte[1000];
        Assert.Equal(text, unpacked[..DiskImageSquashFs.Lz4(packed, unpacked, "x")]);
        for (var length = 1; length < packed.Length; length++)
        {
            try
            {
                Assert.True(DiskImageSquashFs.Lz4(packed.AsSpan(0, length), unpacked, "x") < text.Length);
            }
            catch (InvalidDataException)
            {
            }
        }
        Assert.Throws<InvalidDataException>(() => DiskImageSquashFs.Lz4(packed, new byte[text.Length - 1], "x"));
    }

    [Theory]
    [InlineData("tools.snap", 0, true)]
    [InlineData("Tool-x86_64.AppImage", 5000, true)]
    [InlineData("Tool-arm.AppImage", 5000, false)]
    public async Task Snaps_and_app_images_unpack(string name, int program, bool wide)
    {
        var image = SquashFsBuilder.Build(Entries(), new SquashFsOptions("zstd"));
        // Something that looks like an image inside the program isn't taken for it.
        var file = program == 0 ? image : [.. SquashFsBuilder.Elf(program, wide, decoy: "hsqs"u8), .. image];
        Assert.Equal("img", Core.Formats.FormatRegistry.Detect(name)?.Id);
        Assert.Equal(Expected(Entries()), Snapshot(await UnpackAsync(Write(name, file))));
    }

    [Fact]
    public async Task In_a_partition_it_gets_a_folder_beside_the_others()
    {
        var disk = Gpt(("boot", Fat(Entries(ascii: true), 12)), ("rootfs", SquashFsBuilder.Build(Entries(ascii: true))));
        var found = Snapshot(await UnpackAsync(Write("router.img", disk)));
        foreach (var (path, hash) in Expected(Entries(ascii: true), "2 rootfs/"))
            Assert.Equal(hash, found[path]);
    }

    [Fact]
    public async Task What_filee_does_not_read_is_named()
    {
        async Task<string> Unsupported(Action<byte[]> patch)
        {
            var image = SquashFsBuilder.Build(Entries());
            patch(image);
            return await UnsupportedAsync(image);
        }
        Assert.Contains("LZO", await Unsupported(i => i[20] = 3));
        Assert.Contains("method 9", await Unsupported(i => i[20] = 9));
        Assert.Contains("older", await Unsupported(i => i[28] = 3));
        Assert.Contains("older", await Unsupported(i => "sqsh"u8.CopyTo(i)));
        Assert.Contains("4.1", await Unsupported(i => i[30] = 1));
    }

    [Fact]
    public async Task Damaged_images_are_refused()
    {
        async Task<string> Refused(Action<byte[]> patch, SquashFsOptions? options = null)
        {
            var image = SquashFsBuilder.Build(Entries(), options ?? new SquashFsOptions());
            patch(image);
            return await RefusedAsync(image);
        }
        static long Table(byte[] image, int field) => BinaryPrimitives.ReadInt64LittleEndian(image.AsSpan(field));

        Assert.Contains("superblock", await Refused(i => BinaryPrimitives.WriteInt32LittleEndian(i.AsSpan(12), 100_000)));
        Assert.Contains("superblock", await Refused(i => BinaryPrimitives.WriteInt64LittleEndian(i.AsSpan(64), long.MaxValue)));
        Assert.Contains("cut short", await Refused(i => BinaryPrimitives.WriteInt64LittleEndian(i.AsSpan(40), i.Length + 1)));
        Assert.Contains("table", await Refused(i => BinaryPrimitives.WriteInt64LittleEndian(i.AsSpan(32), long.MaxValue)));
        Assert.Contains("table", await Refused(i => BinaryPrimitives.WriteInt64LittleEndian(i.AsSpan(32), 0xFFFF)));
        Assert.Contains("table block's size", await Refused(i => BinaryPrimitives.WriteUInt16LittleEndian(i.AsSpan((int)Table(i, 72)), 0x7FFF)));
        Assert.Contains("fragment", await Refused(i => BinaryPrimitives.WriteInt32LittleEndian(i.AsSpan(16), 0)));
        // The data of the first file, in every packing.
        foreach (var compressor in new[] { "gzip", "xz", "lzma", "lz4", "zstd" })
            Assert.Contains("damaged", await Refused(i => i.AsSpan(96, 400).Fill(0xA5), new SquashFsOptions(compressor)));

        var whole = SquashFsBuilder.Build(Entries());
        Assert.Contains("cut short", await RefusedAsync(whole[..(whole.Length / 2)]));
        Assert.Contains("loop", await RefusedAsync(SquashFsBuilder.Build(Entries(), new SquashFsOptions(Loop: true))));
        Assert.Contains("no file name", await RefusedAsync(SquashFsBuilder.Build([new("..", "x"u8.ToArray())])));
        // A file of blocks of zeros costs nothing in the image, however large it says it is.
        var error = await Assert.ThrowsAnyAsync<Exception>(() => UnpackAsync(Write("huge.img",
            SquashFsBuilder.Build([new("a.txt", Words(100))], new SquashFsOptions(Extended: true, HugeFile: true)))));
        Assert.True(ArchiveSafety.IsRefusal(error) || error is InvalidDataException or IOException, error.ToString());
    }

    // ───────── AppImages of engines ─────────

    private static readonly List<TestEntry> Tool =
    [
        new("AppRun", "start"u8.ToArray()),
        new("usr/", null),
        new("usr/bin/", null),
        new("usr/bin/mayo-conv", Noise(300_000, 1)),
        new("usr/lib/", null),
        new("usr/lib/libTK.so.8.0", Words(9_000)),
        new("usr/share/", null),
        new("usr/share/empty.txt", []),
    ];

    private static SquashFsOptions ToolOptions(string compressor) => new(compressor,
        Modes: new() { ["usr/bin/mayo-conv"] = 0x9ED, ["usr/lib/libTK.so.8.0"] = 0x124 }, // 4755 and 0444
        Links: [("usr/lib/libTK.so", "libTK.so.8"), ("usr/lib/libTK.so.8", "libTK.so.8.0"), ("usr/bin/lib.so", "../lib/libTK.so"),
            ("usr/share/licence", "/usr/share/common-licenses/GPL"), ("usr/up", "../AppRun"), ("usr/round", "lib/../../AppRun"), ("usr/self", "self")]);

    [Theory]
    [InlineData("gzip")]
    [InlineData("zstd")]
    public void The_program_folder_of_an_app_image_keeps_its_permissions_and_links(string compressor)
    {
        var file = Write("Mayo.AppImage", [.. SquashFsBuilder.Elf(4000, wide: true), .. SquashFsBuilder.Build(Tool, ToolOptions(compressor))]);
        var folder = Path.Combine(_fx.NewFolder(), "mayo");
        var left = AppImage.Extract(file, "usr", folder, Ct);

        Assert.Equal(["round", "share/licence", "up"], left.Order(StringComparer.Ordinal));
        Assert.Equal(["bin", "lib", "share"], Directory.GetDirectories(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.False(File.Exists(Path.Combine(folder, "AppRun")));
        Assert.Equal(Noise(300_000, 1), File.ReadAllBytes(Path.Combine(folder, "bin", "mayo-conv")));
        foreach (var library in new[] { "lib/libTK.so.8.0", "lib/libTK.so.8", "lib/libTK.so", "bin/lib.so" })
            Assert.Equal(Words(9_000), File.ReadAllBytes(Path.Combine(folder, library)));
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal("libTK.so.8", new FileInfo(Path.Combine(folder, "lib", "libTK.so")).LinkTarget);
            // Never set-user-ID, and Filee can always replace the file.
            Assert.Equal((UnixFileMode)0x1ED, File.GetUnixFileMode(Path.Combine(folder, "bin", "mayo-conv")));
            Assert.Equal((UnixFileMode)0x1A4, File.GetUnixFileMode(Path.Combine(folder, "lib", "libTK.so.8.0")));
        }
    }

    [Theory]
    [InlineData("lib/a.so", "b.so", "lib/b.so")]
    [InlineData("lib/a.so", "../bin/./b", "bin/b")]
    [InlineData("a", "../b", null)]
    [InlineData("lib/a", "../../b", null)]
    [InlineData("lib/a", "/etc/passwd", null)]
    [InlineData("lib/a", "sub/../b", null)] // "sub" may itself be a link: only the file system knows where that ends
    public void Links_that_may_lead_outside_are_found_by_their_names(string path, string target, string? resolved) =>
        Assert.Equal(resolved, AppImage.Resolve(path, target));

    [Fact]
    public void An_app_image_that_is_none_or_is_damaged_is_an_error()
    {
        var elf = SquashFsBuilder.Elf(4000, wide: true);
        var image = SquashFsBuilder.Build(Tool);
        void Fails(byte[] file) => Assert.Throws<InvalidDataException>(() => AppImage.Extract(Write("x.AppImage", file), "usr", Path.Combine(_fx.NewFolder(), "x"), Ct));
        Fails(elf);
        Fails("not a program"u8.ToArray());
        Fails([.. elf, 0, .. image]); // not where the program ends
        Fails([.. elf, .. image[..(image.Length / 2)]]);
        Fails([.. elf, .. SquashFsBuilder.Build(Entries())]); // no usr folder
    }

    [Fact]
    public async Task The_builders_app_images_are_read_by_7zip()
    {
        Assert.SkipUnless(SevenZipProgram.Executable is not null, SevenZipProgram.Missing);
        var file = Write("Mayo.AppImage", [.. SquashFsBuilder.Elf(4000, wide: true), .. SquashFsBuilder.Build(Tool, new SquashFsOptions("xz"))]);
        var target = _fx.NewFolder();
        await Run7zAsync("x", "-y", "-tsquashfs", "-o" + target, Write("inner.squashfs", File.ReadAllBytes(file)[4000..]));
        Assert.Equal(Expected(Tool), Snapshot(target));
    }
}

/// <param name="Compressor">gzip, lzma, lz4, xz, zstd, or stored: gzip in name, with nothing packed.</param>
/// <param name="Extended">The longer inodes for folders and files.</param>
/// <param name="Loop">A folder whose list names the root folder.</param>
/// <param name="HugeFile">The first file says it is 1 TB of zeros.</param>
internal sealed record SquashFsOptions(string Compressor = "gzip", int BlockSize = 131_072, bool Fragments = true, bool Extended = false,
    (string Path, string Target)[]? Links = null, Dictionary<string, int>? Modes = null, bool Devices = false, bool Loop = false, bool HugeFile = false);

/// <summary>Writes SquashFS 4.0 images from the kernel's description of the format, independently of DiskImageSquashFs.</summary>
internal static class SquashFsBuilder
{
    private sealed class Node
    {
        public string Name = "";
        public byte[]? Data;
        public string? Target;
        public bool Device, Root;
        public int Mode;
        public DateTime Time = KnownTime;
        public SortedDictionary<string, Node>? Children;
        public uint Number, Parent;
        public long Reference;
        public int Type => Children is not null ? 1 : Target is not null ? 3 : Device ? 5 : 2;
    }

    /// <summary>A table in blocks of 8 KB, packed as they fill, so that a place in it is known when it is written.</summary>
    private sealed class Table(Func<byte[], byte[]?> pack)
    {
        private readonly List<byte> _pending = [];
        private readonly MemoryStream _written = new();
        public readonly List<long> Starts = [];

        public long Reference => _written.Length << 16 | (uint)_pending.Count;

        public void Write(params ReadOnlySpan<byte> data)
        {
            foreach (var b in data)
            {
                _pending.Add(b);
                if (_pending.Count == 8192)
                    Flush();
            }
        }

        private void Flush()
        {
            Starts.Add(_written.Length);
            var data = _pending.ToArray();
            var packed = pack(data) is { } p && p.Length < data.Length ? p : null;
            _written.Write(BitConverter.GetBytes((ushort)(packed?.Length ?? data.Length | 0x8000)));
            _written.Write(packed ?? data);
            _pending.Clear();
        }

        public byte[] Finish()
        {
            if (_pending.Count > 0)
                Flush();
            return _written.ToArray();
        }
    }

    public static byte[] Build(IReadOnlyList<TestEntry> entries, SquashFsOptions? options = null)
    {
        var o = options ?? new SquashFsOptions();
        Func<byte[], byte[]?> pack = o.Compressor switch
        {
            "gzip" => ZLib,
            "lzma" => LzmaAlone,
            "lz4" => Lz4,
            "xz" => ArchiveFormatBuilders.Xz,
            "zstd" => data => ArchiveFormatBuilders.Zstd(data),
            _ => _ => null,
        };

        var root = new Node { Children = new(StringComparer.Ordinal), Mode = 0x1ED, Root = true };
        Node Folder(string path)
        {
            var at = root;
            foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!at.Children!.TryGetValue(part, out var next))
                    at.Children[part] = next = new Node { Name = part, Children = new(StringComparer.Ordinal), Mode = 0x1ED };
                at = next;
            }
            return at;
        }
        void Add(string path, Node node)
        {
            var slash = path.LastIndexOf('/');
            node.Name = path[(slash + 1)..];
            node.Mode = o.Modes?.GetValueOrDefault(path, 0x1A4) ?? 0x1A4;
            Folder(slash < 0 ? "" : path[..slash]).Children![node.Name] = node;
        }
        foreach (var entry in entries.Where(e => e.IsFolder))
            Folder(entry.Name).Time = entry.Time;
        foreach (var entry in entries.Where(e => !e.IsFolder))
            Add(entry.Name, new Node { Data = entry.Data, Time = entry.Time });
        foreach (var (path, target) in o.Links ?? [])
            Add(path, new Node { Target = target });
        if (o.Devices)
            Add("dev/null", new Node { Device = true });

        using var output = new MemoryStream();
        output.Write(new byte[96]);
        var (inodes, folders, fragmentTable) = (new Table(pack), new Table(pack), new Table(pack));
        var (pendingFragment, fragments, number, loops) = (new List<byte>(), 0u, 0u, 0);

        static uint Stamp(DateTime time) => (uint)new DateTimeOffset(time.ToUniversalTime()).ToUnixTimeSeconds();
        static byte[] U16(int value) => BitConverter.GetBytes((ushort)value);
        static byte[] U32(long value) => BitConverter.GetBytes((uint)value);

        uint Block(byte[] data)
        {
            var packed = pack(data) is { } p && p.Length < data.Length ? p : null;
            output.Write(packed ?? data);
            return (uint)(packed?.Length ?? data.Length | 1 << 24);
        }
        void FlushFragment()
        {
            if (pendingFragment.Count == 0)
                return;
            var at = output.Position;
            var size = Block([.. pendingFragment]);
            fragmentTable.Write([.. BitConverter.GetBytes(at), .. U32(size), .. U32(0)]);
            pendingFragment.Clear();
            fragments++;
        }

        void Number(Node node, uint parent)
        {
            node.Number = ++number;
            node.Parent = parent;
            foreach (var child in node.Children?.Values ?? Enumerable.Empty<Node>())
                Number(child, node.Number);
        }
        Number(root, 1);

        void WriteNode(Node node)
        {
            foreach (var child in node.Children?.Values ?? Enumerable.Empty<Node>())
                WriteNode(child);
            byte[] Head(int type) => [.. U16(type), .. U16(node.Mode), .. U16(0), .. U16(0), .. U32(Stamp(node.Time)), .. U32(node.Number)];
            if (node.Children is not null)
            {
                var start = folders.Reference;
                var size = 0;
                var children = node.Children.Values.OrderBy(c => Encoding.UTF8.GetBytes(c.Name), Comparer<byte[]>.Create((a, b) => a.AsSpan().SequenceCompareTo(b))).ToList();
                for (var i = 0; i < children.Count;)
                {
                    var run = children.Skip(i).Take(256).TakeWhile(c => c.Reference >> 16 == children[i].Reference >> 16).ToList();
                    folders.Write([.. U32(run.Count - 1), .. U32(children[i].Reference >> 16), .. U32(children[i].Number)]);
                    size += 12;
                    foreach (var child in run)
                    {
                        var name = Encoding.UTF8.GetBytes(child.Name);
                        folders.Write([.. U16((int)(child.Reference & 0xFFFF)), .. U16((int)(child.Number - children[i].Number)), .. U16(child.Type), .. U16(name.Length - 1), .. name]);
                        size += 8 + name.Length;
                    }
                    i += run.Count;
                }
                if (o.Loop && !node.Root && loops++ == 0)
                {
                    // An entry whose inode is this folder's own: where it will be, right after this.
                    start = folders.Reference;
                    var own = inodes.Reference;
                    folders.Write([.. U32(0), .. U32(own >> 16), .. U32(node.Number), .. U16((int)(own & 0xFFFF)), .. U16(0), .. U16(1), .. U16(0), (byte)'x']);
                    size = 21;
                }
                node.Reference = inodes.Reference;
                if (o.Extended || size + 3 > ushort.MaxValue)
                    inodes.Write([.. Head(8), .. U32(2), .. U32(size + 3), .. U32(start >> 16), .. U32(node.Parent), .. U16(0), .. U16((int)(start & 0xFFFF)), .. U32(uint.MaxValue)]);
                else
                    inodes.Write([.. Head(1), .. U32(start >> 16), .. U32(2), .. U16(size + 3), .. U16((int)(start & 0xFFFF)), .. U32(node.Parent)]);
            }
            else if (node.Target is not null)
            {
                node.Reference = inodes.Reference;
                var target = Encoding.UTF8.GetBytes(node.Target);
                inodes.Write([.. Head(3), .. U32(1), .. U32(target.Length), .. target]);
            }
            else if (node.Device)
            {
                node.Reference = inodes.Reference;
                inodes.Write([.. Head(5), .. U32(1), .. U32(0x103)]);
            }
            else
            {
                var data = node.Data!;
                var start = output.Position;
                var sizes = new List<uint>();
                var (fragment, offset) = (uint.MaxValue, 0);
                for (var at = 0; at < data.Length; at += o.BlockSize)
                {
                    var part = data.AsSpan(at, Math.Min(o.BlockSize, data.Length - at)).ToArray();
                    if (o.Fragments && part.Length < o.BlockSize)
                    {
                        if (pendingFragment.Count + part.Length > o.BlockSize)
                        {
                            // Its block lies after this file's blocks.
                            FlushFragment();
                        }
                        (fragment, offset) = (fragments, pendingFragment.Count);
                        pendingFragment.AddRange(part);
                    }
                    else
                    {
                        sizes.Add(part.AsSpan().ContainsAnyExcept((byte)0) ? Block(part) : 0);
                    }
                }
                long size = data.Length;
                if (o.HugeFile)
                    (size, fragment) = (1L << 40, uint.MaxValue);
                node.Reference = inodes.Reference;
                if (o.Extended)
                    inodes.Write([.. Head(9), .. BitConverter.GetBytes(start), .. BitConverter.GetBytes(size), .. BitConverter.GetBytes(0L), .. U32(1), .. U32(fragment), .. U32(offset), .. U32(uint.MaxValue)]);
                else
                    inodes.Write([.. Head(2), .. U32(start), .. U32(fragment), .. U32(offset), .. U32(size)]);
                foreach (var word in sizes)
                    inodes.Write(U32(word));
            }
        }
        WriteNode(root);
        FlushFragment();

        var super = new byte[96];
        void Field(int at, ReadOnlySpan<byte> value) => value.CopyTo(super.AsSpan(at));
        // The two-level tables: the blocks, then where each lies.
        long Indexed(Table table)
        {
            var at = output.Position;
            output.Write(table.Finish());
            var index = output.Position;
            foreach (var start in table.Starts)
                output.Write(BitConverter.GetBytes(at + start));
            return index;
        }
        Field(64, BitConverter.GetBytes(output.Position));
        output.Write(inodes.Finish());
        Field(72, BitConverter.GetBytes(output.Position));
        output.Write(folders.Finish());
        Field(80, BitConverter.GetBytes(Indexed(fragmentTable)));
        var ids = new Table(pack);
        ids.Write(U32(0));
        Field(48, BitConverter.GetBytes(Indexed(ids)));
        Field(56, BitConverter.GetBytes(-1L));
        Field(88, BitConverter.GetBytes(-1L));

        Field(0, "hsqs"u8);
        Field(4, U32(number));
        Field(8, U32(Stamp(KnownTime)));
        Field(12, U32(o.BlockSize));
        Field(16, U32(fragments));
        Field(20, U16(o.Compressor switch { "lzma" => 2, "xz" => 4, "lz4" => 5, "zstd" => 6, _ => 1 }));
        Field(22, U16(System.Numerics.BitOperations.Log2((uint)o.BlockSize)));
        Field(24, U16(o.Fragments ? 0 : 0x10));
        Field(26, U16(1));
        Field(28, U16(4));
        Field(32, BitConverter.GetBytes(root.Reference));
        Field(40, BitConverter.GetBytes(output.Length));
        var image = output.ToArray();
        super.CopyTo(image, 0);
        // As mksquashfs does, to a multiple of 4 KB.
        return [.. image, .. new byte[-image.Length & 4095]];
    }

    /// <summary>A program of <paramref name="size"/> bytes as far as its ELF header goes: the section table is at its end.</summary>
    public static byte[] Elf(int size, bool wide, ReadOnlySpan<byte> decoy = default)
    {
        var elf = new byte[size];
        ((ReadOnlySpan<byte>)[0x7F, (byte)'E', (byte)'L', (byte)'F', (byte)(wide ? 2 : 1), 1, 1, 0, (byte)'A', (byte)'I', 2]).CopyTo(elf);
        if (!decoy.IsEmpty)
            decoy.CopyTo(elf.AsSpan(1024));
        var entry = wide ? 64 : 40;
        var table = size - 3 * entry;
        if (wide)
            BinaryPrimitives.WriteInt64LittleEndian(elf.AsSpan(0x28), table);
        else
            BinaryPrimitives.WriteInt32LittleEndian(elf.AsSpan(0x20), table);
        BinaryPrimitives.WriteUInt16LittleEndian(elf.AsSpan(wide ? 0x3A : 0x2E), (ushort)entry);
        BinaryPrimitives.WriteUInt16LittleEndian(elf.AsSpan(wide ? 0x3C : 0x30), 3);
        return elf;
    }

    private static byte[] ZLib(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data);
        return output.ToArray();
    }

    private static byte[] LzmaAlone(byte[] data) =>
        [0x5D, .. BitConverter.GetBytes(1 << 20), .. BitConverter.GetBytes((long)data.Length), .. ArchiveBuilders.RawLzma(data, endMarker: false)];

    /// <summary>An LZ4 block: the last match of the same four bytes, up to the last twelve bytes, which are literals.</summary>
    private static byte[] Lz4(byte[] data)
    {
        var output = new List<byte>();
        var last = new Dictionary<uint, int>();
        var literal = 0;
        void Sequence(int end, int back, int match)
        {
            var literals = end - literal;
            output.Add((byte)(Math.Min(literals, 15) << 4 | Math.Min(Math.Max(match - 4, 0), 15)));
            void More(int length)
            {
                for (length -= 15; length >= 0; length -= 255)
                    output.Add((byte)Math.Min(length, 255));
            }
            More(literals);
            output.AddRange(data[literal..end]);
            if (match == 0)
                return;
            output.Add((byte)back);
            output.Add((byte)(back >> 8));
            More(match - 4);
        }
        for (var i = 0; i + 12 < data.Length;)
        {
            var key = BitConverter.ToUInt32(data, i);
            var at = last.GetValueOrDefault(key, -1);
            last[key] = i;
            if (at < 0 || i - at > 65535)
            {
                i++;
                continue;
            }
            var match = 4;
            while (i + match < data.Length - 5 && data[at + match] == data[i + match])
                match++;
            Sequence(i, i - at, match);
            i += match;
            literal = i;
        }
        Sequence(data.Length, 0, 0);
        return [.. output];
    }
}
