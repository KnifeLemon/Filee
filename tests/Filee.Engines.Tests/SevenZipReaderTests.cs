// Filee's own 7z reader (Archives/SevenZipReader, SevenZipCoders): archives from Filee's 7z writer and from the bundled
// 7-Zip (levels, solid on and off, LZMA, Copy, BCJ, BCJ2, the ARM64 / ARM / ARMT / PPC / SPARC / IA64 / RISCV branch
// filters, Delta, byte swaps, Deflate, Deflate64, BZip2, PPMd, plain headers; skipped when 7-Zip is missing) unpack
// byte for byte without 7-Zip, as do .xz files with those filters; empty files and folders, an archive of only empty
// files, Unicode names and times; encrypted archives are refused; damaged input and hostile headers (huge counts, sizes,
// dictionaries) are refused quickly; cancellation stops it. The mutation fuzz target is in ArchiveFuzzTests.

using System.Buffers.Binary;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Archives;
using Filee.Engines.Archives.Lzma;
using static Filee.Engines.Tests.ArchiveBuilders;
using static Filee.Engines.Tests.ArchiveFormatBuilders;

namespace Filee.Engines.Tests;

public class SevenZipReaderTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTime Older = new(2019, 12, 31, 23, 59, 58, 123, DateTimeKind.Utc);

    /// <summary>
    /// Nested folders with Korean, Chinese and emoji names, an empty file, an empty folder, text, a CSV, noise, x86-like
    /// code, and a known time on a file and a folder.
    /// </summary>
    private static string MakeSourceTree(string parent, int proseBytes = 150_000)
    {
        var root = MakeTree(parent, "자료 🚀");
        var deep = Directory.CreateDirectory(Path.Combine(root, "a", "b 深い", "c")).FullName;
        File.WriteAllBytes(Path.Combine(deep, "긴 글.txt"), LzmaTests.Prose(proseBytes));
        File.WriteAllBytes(Path.Combine(root, "a", "빈 파일.txt"), []);
        File.WriteAllBytes(Path.Combine(root, "a", "数据.csv"), Encoding.UTF8.GetBytes(string.Join('\n', Enumerable.Range(0, 4000).Select(i => $"{i},{i * i},값{i}"))));
        File.WriteAllBytes(Path.Combine(root, "a", "code.bin"), X86Like(120_000, 5));
        File.WriteAllBytes(Path.Combine(root, "a", "b 深い", "again.txt"), LzmaTests.Prose(proseBytes));
        Directory.CreateDirectory(Path.Combine(root, "a", "비어 있음"));
        File.SetLastWriteTimeUtc(Path.Combine(deep, "긴 글.txt"), Older);
        Directory.SetLastWriteTimeUtc(deep, Older);
        return root;
    }

    /// <summary>
    /// Bytes that look like x86 code to the branch converters: CALL / JMP / Jcc opcodes with near targets (top byte 0x00
    /// or 0xFF), some with far ones, between other instruction-like bytes.
    /// </summary>
    internal static byte[] X86Like(int length, int seed)
    {
        var random = new Random(seed);
        var bytes = new byte[length];
        var i = 0;
        while (i < length - 6)
        {
            switch (random.Next(8))
            {
                case 0:
                case 1:
                    bytes[i++] = 0xE8;
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i), random.Next(-200_000, 200_000) - i);
                    i += 4;
                    break;
                case 2:
                    bytes[i++] = 0xE9;
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i), random.Next(-5000, 5000));
                    i += 4;
                    break;
                case 3:
                    bytes[i++] = 0x0F;
                    bytes[i++] = (byte)(0x80 + random.Next(16));
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i), random.Next(-3000, 3000));
                    i += 4;
                    break;
                case 4:
                    bytes[i++] = 0xE8;
                    bytes[i++] = (byte)random.Next(256); // far: not converted
                    bytes[i++] = (byte)random.Next(256);
                    break;
                default:
                    bytes[i++] = (byte)"\x48\x89\x5C\x24\x8B\x45\x33\xC0\x90\xC3"[random.Next(10)];
                    break;
            }
        }
        return bytes;
    }

    /// <summary>Unpacks with the engine's in-process readers (no 7-Zip) and returns the unpacked folder.</summary>
    private async Task<string> UnpackAsync(string archive, string dir, string format = "7z")
    {
        var target = Directory.CreateDirectory(Path.Combine(dir, "u-" + Guid.NewGuid().ToString("N")[..6])).FullName;
        return await new ArchiveExtractor().ExtractAsync(archive, format, target, Ct);
    }

    /// <summary>Unpacks with Filee's reader alone (no SharpCompress fallback, no 7-Zip).</summary>
    private static string ReadOwn(string archive, string dir)
    {
        var target = Directory.CreateDirectory(Path.Combine(dir, "own-" + Guid.NewGuid().ToString("N")[..6])).FullName;
        using var file = File.OpenRead(archive);
        SevenZipReader.Extract(file, Path.GetFileName(archive), target, Ct);
        return target;
    }

    private static string Methods(string archive)
    {
        using var file = File.OpenRead(archive);
        var listing = SevenZipReader.Read(file, "x.7z", Ct);
        return string.Join("; ", listing.Folders.Select(f => string.Join(" ", f.Coders.Select(c => SevenZipCoders.NameOf(c.Method)))).Distinct());
    }

    // ───────── Filee's own writer ─────────

    [Theory]
    [InlineData(ArchiveLevel.Store)]
    [InlineData(ArchiveLevel.Fast)]
    [InlineData(ArchiveLevel.Normal)]
    [InlineData(ArchiveLevel.Maximum)]
    public async Task Archives_from_our_writer_unpack_byte_for_byte(ArchiveLevel level)
    {
        var dir = fx.NewFolder();
        var tree = MakeSourceTree(dir);
        var output = Path.Combine(dir, "out.7z");
        await new ArchivePacker().PackAsync([new PackItem(tree, "자료 🚀")], output, "7z", level, dir, null, Ct);
        Assert.Null(UnreadMethod(output));

        foreach (var unpacked in new[] { ReadOwn(output, dir), await UnpackAsync(output, dir) })
        {
            var root = Path.Combine(unpacked, "자료 🚀");
            Assert.Equal(Snapshot(tree), Snapshot(root));
            Assert.Equal(KnownTime, File.GetLastWriteTime(Path.Combine(root, "readme.txt")));
            Assert.Equal(Older, File.GetLastWriteTimeUtc(Path.Combine(root, "a", "b 深い", "c", "긴 글.txt")));
            Assert.Equal(Older, Directory.GetLastWriteTimeUtc(Path.Combine(root, "a", "b 深い", "c")));
            Assert.Equal(0, new FileInfo(Path.Combine(root, "a", "빈 파일.txt")).Length);
            Assert.True(Directory.Exists(Path.Combine(root, "a", "비어 있음")));
        }
    }

    [Fact]
    public async Task Several_solid_blocks_unpack_in_order()
    {
        var dir = fx.NewFolder();
        var tree = Directory.CreateDirectory(Path.Combine(dir, "many")).FullName;
        for (var i = 0; i < 40; i++)
            File.WriteAllBytes(Path.Combine(tree, $"f{i:00}.{(i % 3 == 0 ? "bin" : "txt")}"), i % 3 == 0 ? Noise(20_000 + i, i) : LzmaTests.Prose(60_000 + i * 100));
        var output = Path.Combine(dir, "blocks.7z");
        await using (var file = File.Create(output))
        {
            var writer = new SevenZipWriter(file, ArchiveLevel.Fast, cancellationToken: Ct, blockLimit: 300_000);
            foreach (var path in Directory.GetFiles(tree).Order(StringComparer.Ordinal))
            {
                await using var data = File.OpenRead(path);
                writer.AddFile("many/" + Path.GetFileName(path), data, data.Length, File.GetLastWriteTimeUtc(path), 0x20);
            }
            writer.Finish();
            Assert.True(writer.BlockCount >= 5);
        }
        await using (var file = File.OpenRead(output))
            Assert.True(SevenZipReader.Read(file, "blocks.7z", Ct).Folders.Length >= 5);
        Assert.Equal(Snapshot(tree), Snapshot(Path.Combine(ReadOwn(output, dir), "many")));
    }

    [Fact]
    public async Task An_archive_of_only_empty_files_and_folders_is_not_taken_for_an_encrypted_one()
    {
        var dir = fx.NewFolder();
        var tree = Directory.CreateDirectory(Path.Combine(dir, "top", "inner")).FullName;
        File.WriteAllBytes(Path.Combine(tree, "zero.txt"), []);
        File.WriteAllBytes(Path.Combine(dir, "top", "also-zero.bin"), []);
        Directory.CreateDirectory(Path.Combine(dir, "top", "empty"));

        var ours = Path.Combine(dir, "ours.7z");
        await new ArchivePacker().PackAsync([new PackItem(Path.Combine(dir, "top"), "top")], ours, "7z", ArchiveLevel.Normal, dir, null, Ct);
        List<string> archives = [ours, Write(dir, "built.7z", SevenZip([new("top/", null), new("top/inner/zero.txt", []), new("top/also-zero.bin", [])]))];
        if (SevenZipExe is not null)
        {
            var theirs = Path.Combine(dir, "theirs.7z");
            await Run7zAsync("a", "-t7z", theirs, Path.Combine(dir, "top"));
            archives.Add(theirs);
        }
        foreach (var archive in archives)
        {
            var root = Path.Combine(await UnpackAsync(archive, dir), "top");
            Assert.Equal(0, new FileInfo(Path.Combine(root, "inner", "zero.txt")).Length);
            Assert.Equal(0, new FileInfo(Path.Combine(root, "also-zero.bin")).Length);
            if (archive != archives[1])
                Assert.True(Directory.Exists(Path.Combine(root, "empty")), archive);
        }
    }

    [Fact]
    public async Task A_comic_7z_with_an_empty_file_is_not_taken_for_an_encrypted_one()
    {
        // CB7 still goes through SharpCompress (Ebooks/ComicBook), which marks empty 7z files as encrypted.
        var dir = fx.NewFolder();
        var comic = Path.Combine(dir, "comic.cb7");
        await using (var file = File.Create(comic))
        {
            var writer = new SevenZipWriter(file, ArchiveLevel.Normal, cancellationToken: Ct);
            writer.AddFile("page1.png", new MemoryStream(Noise(3000, 1)), 3000, null, 0x20);
            writer.AddFile("page2.png", new MemoryStream(Noise(3000, 2)), 3000, null, 0x20);
            writer.AddFile("notes.txt", new MemoryStream(), 0, null, 0x20);
            writer.Finish();
        }
        var pages = Ebooks.ComicBook.ExtractPages(comic, "cb7", Directory.CreateDirectory(Path.Combine(dir, "pages")).FullName, Ct);
        Assert.Equal(2, pages.Count);
    }

    [Fact]
    public async Task An_empty_archive_unpacks_to_nothing()
    {
        var dir = fx.NewFolder();
        var output = Path.Combine(dir, "nothing.7z");
        await using (var file = File.Create(output))
            new SevenZipWriter(file, ArchiveLevel.Normal, cancellationToken: Ct).Finish();
        Assert.Empty(Directory.EnumerateFileSystemEntries(ReadOwn(output, dir)));
    }

    // ───────── 7-Zip's archives ─────────

    [Theory]
    [InlineData("-mx1")]
    [InlineData("-mx5")]
    [InlineData("-mx9")]
    [InlineData("-mx5 -ms=off")]
    [InlineData("-mx9 -ms=off")]
    [InlineData("-mx0")]
    [InlineData("-m0=LZMA -mx5")]
    [InlineData("-mf=BCJ")]
    [InlineData("-mf=BCJ2")]
    [InlineData("-mf=ARM64")]
    [InlineData("-mf=ARM")]
    [InlineData("-mf=ARMT")]
    [InlineData("-mf=PPC")]
    [InlineData("-mf=SPARC")]
    [InlineData("-mf=IA64")]
    [InlineData("-mf=RISCV")]
    [InlineData("-mf=SWAP2")]
    [InlineData("-mf=SWAP4")]
    [InlineData("-mf=Delta:4")]
    [InlineData("-m0=Deflate")]
    [InlineData("-m0=Deflate64")]
    [InlineData("-m0=PPMd")]
    [InlineData("-m0=PPMd:o=32:mem=20 -ms=off")]
    [InlineData("-m0=PPMd:o=2:mem=64k -mf=BCJ")]
    [InlineData("-m0=BZip2")]
    [InlineData("-mhc=off")]
    [InlineData("-mx1 -mmt=4 -md=64k")]
    public async Task Archives_from_7zip_unpack_byte_for_byte_without_it(string switches)
    {
        Assert.SkipUnless(SevenZipExe is not null, "7-Zip makes the archives this test reads; it is missing (pwsh build/fetch-engines.ps1 -Only 7zip)");
        var dir = fx.NewFolder();
        var tree = MakeSourceTree(dir, switches.Contains("-mmt=4") ? 3_000_000 : 150_000);
        // A real program (7-Zip's own: 7z.dll on Windows, the 7zz binary elsewhere) for the exe filter 7-Zip picks by
        // its header: BCJ / BCJ2 for x86, ARM64 on ARM64 machines.
        var program = Path.Combine(Path.GetDirectoryName(SevenZipExe)!, "7z.dll");
        File.Copy(File.Exists(program) ? program : SevenZipExe!, Path.Combine(tree, "a", "tool.dll"));
        var output = Path.Combine(dir, "theirs.7z");
        await Run7zAsync(["a", "-t7z", .. switches.Split(' '), output, tree]);
        TestContext.Current.TestOutputHelper?.WriteLine($"{switches}: {Methods(output)}");
        Assert.Null(UnreadMethod(output));

        var root = Path.Combine(ReadOwn(output, dir), "자료 🚀");
        Assert.Equal(Snapshot(tree), Snapshot(root));
        Assert.Equal(KnownTime, File.GetLastWriteTime(Path.Combine(root, "readme.txt")));
        Assert.Equal(Older, File.GetLastWriteTimeUtc(Path.Combine(root, "a", "b 深い", "c", "긴 글.txt")));
        Assert.Equal(Snapshot(tree), Snapshot(Path.Combine(await UnpackAsync(output, dir), "자료 🚀")));
    }

    [Fact]
    public async Task The_x86_filters_change_the_data_and_are_undone()
    {
        Assert.SkipUnless(SevenZipExe is not null, "7-Zip makes the archives this test reads; it is missing (pwsh build/fetch-engines.ps1 -Only 7zip)");
        var dir = fx.NewFolder();
        var source = Directory.CreateDirectory(Path.Combine(dir, "code")).FullName;
        // Odd sizes and offsets, so opcodes fall on the converters' buffer edges.
        for (var i = 0; i < 6; i++)
            File.WriteAllBytes(Path.Combine(source, $"part{i}.bin"), X86Like(70_000 + i * 12_345, i));
        foreach (var filter in new[] { "BCJ", "BCJ2" })
        {
            var output = Path.Combine(dir, filter + ".7z");
            await Run7zAsync("a", "-t7z", "-mf=" + filter, "-mx1", output, source);
            Assert.Contains(filter, Methods(output));
            Assert.Equal(Snapshot(source), Snapshot(Path.Combine(ReadOwn(output, dir), "code")));
        }
    }

    [Fact]
    public void BCJ2_streams_decode_alike_in_reads_of_any_size()
    {
        // Lengths around the decoder's 64 KiB main buffer, and opcodes in the last bytes: a target cut by a read's end
        // waits for the next read, one cut by the end of the data is dropped, and the last byte never has a bit.
        foreach (var length in new[] { 1, 2, 5, 6, 9, 64, 65_535, 65_541, 200_003 })
        {
            var data = X86Like(Math.Max(length, 16), length).AsSpan(0, length).ToArray();
            foreach (var back in new[] { 1, 3, 5, 6 })
            {
                if (back <= length)
                    data[^back] = 0xE8;
            }
            var (main, call, jump, rc) = Bcj2Encode(data, length);
            foreach (var seed in new[] { 1, 2, 3 })
            {
                using var decoder = new Bcj2Stream(new MemoryStream(main), new MemoryStream(call), new MemoryStream(jump),
                    new MemoryStream(rc), data.Length);
                Assert.Equal(data, ReadInPieces(decoder, seed));
            }
        }

        // A main stream that ends early is damage.
        var code = X86Like(50_000, 9);
        var (m, c, j, r) = Bcj2Encode(code, 9);
        using var cut = new Bcj2Stream(new MemoryStream(m[..^10]), new MemoryStream(c), new MemoryStream(j), new MemoryStream(r),
            code.Length);
        Assert.Throws<InvalidDataException>(() => ReadInPieces(cut, 1));
    }

    /// <summary>
    /// A BCJ2 encoder as the format describes it (Filee only decodes BCJ2): three of four opcodes that have four bytes
    /// after them get their target taken out, made absolute and big-endian, to the call stream (E8) or the jump stream
    /// (E9, 0F 8x); a range-coded bit per opcode (none for the last byte) says which.
    /// </summary>
    private static (byte[] Main, byte[] Call, byte[] Jump, byte[] Rc) Bcj2Encode(byte[] data, int seed)
    {
        var random = new Random(seed);
        var probabilities = new ushort[256 + 2];
        RangeCoder.Reset(probabilities);
        var rc = new RangeEncoder(data.Length + 1024);
        using var main = new MemoryStream();
        using var call = new MemoryStream();
        using var jump = new MemoryStream();
        Span<byte> target = stackalloc byte[4];
        byte previous = 0;
        for (var i = 0; i < data.Length; i++)
        {
            var b = data[i];
            main.WriteByte(b);
            var opcode = (b & 0xFE) == 0xE8 || previous == 0x0F && (b & 0xF0) == 0x80;
            if (!opcode || i == data.Length - 1)
            {
                previous = b;
                continue;
            }
            var convert = i + 4 < data.Length && random.Next(4) != 0;
            rc.EncodeBit(ref probabilities[b == 0xE8 ? previous : b == 0xE9 ? 256 : 257], convert ? 1 : 0);
            if (!convert)
            {
                previous = b;
                continue;
            }
            var absolute = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(i + 1)) + (uint)(i + 5);
            BinaryPrimitives.WriteUInt32BigEndian(target, absolute);
            (b == 0xE8 ? call : jump).Write(target);
            previous = data[i + 4];
            i += 4;
        }
        rc.Flush();
        return (main.ToArray(), call.ToArray(), jump.ToArray(), rc.Output.ToArray());
    }

    /// <summary>Reads <paramref name="stream"/> to its end in pieces of random size (1 byte … 70 KB).</summary>
    private static byte[] ReadInPieces(Stream stream, int seed)
    {
        var random = new Random(seed);
        var buffer = new byte[70_000];
        using var output = new MemoryStream();
        while (true)
        {
            var want = random.Next(3) switch
            {
                0 => random.Next(1, 6),
                1 => random.Next(1, 300),
                _ => random.Next(1, buffer.Length),
            };
            var read = stream.Read(buffer, 0, want);
            if (read == 0)
                return output.ToArray();
            output.Write(buffer, 0, read);
        }
    }

    /// <summary>
    /// Bytes that look like code for <paramref name="filter"/> to its branch converter: many call (and ARM64 ADRP)
    /// instructions with near targets between other words.
    /// </summary>
    internal static byte[] BranchLike(string filter, int length, int seed)
    {
        var random = new Random(seed);
        var bytes = new byte[length];
        random.NextBytes(bytes);
        var span = bytes.AsSpan();
        switch (filter)
        {
            case "ARM":
                for (var i = 0; i + 4 <= length; i += 4)
                {
                    if (random.Next(3) == 0)
                        bytes[i + 3] = 0xEB;
                }
                break;
            case "ARMT":
                for (var i = 0; i + 4 <= length; i += 2)
                {
                    if (random.Next(3) != 0)
                        continue;
                    bytes[i + 1] = (byte)(0xF0 | (bytes[i + 1] & 7));
                    bytes[i + 3] = (byte)(0xF8 | (bytes[i + 3] & 7));
                    i += 2;
                }
                break;
            case "ARM64":
                for (var i = 0; i + 4 <= length; i += 4)
                {
                    var word = BinaryPrimitives.ReadUInt32LittleEndian(span[i..]);
                    switch (random.Next(6))
                    {
                        case 0:
                        case 1:
                            word = 0x94000000 | (word & 0x03FFFFFF); // BL
                            break;
                        case 2:
                            {
                                // ADRP within ±512 MiB (converted) …
                                var page = (uint)random.Next(-0x20000, 0x20000) & 0x1FFFFF;
                                word = 0x90000000 | ((page & 3) << 29) | ((page >> 2) << 5) | (word & 0x1F);
                                break;
                            }
                        case 3:
                            word = 0x90000000 | (word & 0x60FFFFFF) | 0x00800000; // … and beyond (left alone)
                            break;
                    }
                    BinaryPrimitives.WriteUInt32LittleEndian(span[i..], word);
                }
                break;
            case "PPC":
                for (var i = 0; i + 4 <= length; i += 4)
                {
                    if (random.Next(3) == 0)
                        BinaryPrimitives.WriteUInt32BigEndian(span[i..], 0x48000001 | ((uint)random.Next() & 0x03FFFFFC));
                }
                break;
            case "SPARC":
                for (var i = 0; i + 4 <= length; i += 4)
                {
                    var choice = random.Next(4);
                    if (choice < 2)
                        BinaryPrimitives.WriteUInt32BigEndian(span[i..], (choice == 0 ? 0x40000000u : 0x7FC00000u) | ((uint)random.Next() & 0x3FFFFF));
                }
                break;
            case "RISCV":
                for (var i = 0; i + 8 <= length; i += random.Next(1, 5) * 2)
                {
                    var register = (uint)random.Next(32);
                    var immediate = (uint)random.Next() & 0xFFFFF000;
                    switch (random.Next(5))
                    {
                        case 0:
                            // JAL to x1 or x5 (converted), and now and then to another register (left alone).
                            BinaryPrimitives.WriteUInt32LittleEndian(span[i..], immediate | random.Next(4) switch { 0 => register, 1 => 5u, _ => 1u } << 7 | 0x6F);
                            break;
                        case 1:
                            // AUIPC and an instruction that reads the register it writes (converted) …
                            BinaryPrimitives.WriteUInt32LittleEndian(span[i..], immediate | register << 7 | 0x17);
                            BinaryPrimitives.WriteUInt32LittleEndian(span[(i + 4)..], ((uint)random.Next() & 0xFFF07F80) | register << 15 | 0x67);
                            break;
                        case 2:
                            // … or doesn't.
                            BinaryPrimitives.WriteUInt32LittleEndian(span[i..], immediate | register << 7 | 0x17);
                            break;
                        case 3:
                            // What looks like a pair the filter has converted already.
                            BinaryPrimitives.WriteUInt32LittleEndian(span[i..], immediate | 0x3000 | (random.Next(2) == 0 ? 2u : 0u) << 7 | 0x17);
                            break;
                    }
                }
                break;
            case "IA64":
                byte[] templates = [0x10, 0x11, 0x12, 0x13, 0x16, 0x17, 0x18, 0x19, 0x1C, 0x1D];
                for (var i = 0; i + 16 <= length; i += 16)
                {
                    var bundle = BinaryPrimitives.ReadUInt128LittleEndian(span[i..]);
                    bundle = (bundle & ~(UInt128)0x1F) | templates[random.Next(templates.Length)];
                    for (var slot = 0; slot < 3; slot++)
                    {
                        if (random.Next(3) == 0)
                            continue;
                        var shift = 5 + 41 * slot;
                        var instruction = (ulong)(bundle >> shift) & ((1UL << 41) - 1);
                        instruction = (instruction & ~(0xFUL << 37) & ~(0x7UL << 9)) | (0x5UL << 37); // IP-relative branch
                        bundle = (bundle & ~((UInt128)((1UL << 41) - 1) << shift)) | (UInt128)instruction << shift;
                    }
                    BinaryPrimitives.WriteUInt128LittleEndian(span[i..], bundle);
                }
                break;
        }
        return bytes;
    }

    [Theory]
    [InlineData("ARM")]
    [InlineData("ARMT")]
    [InlineData("ARM64")]
    [InlineData("PPC")]
    [InlineData("SPARC")]
    [InlineData("IA64")]
    [InlineData("RISCV")]
    public async Task The_branch_filters_for_other_processors_change_the_data_and_are_undone(string filter)
    {
        Assert.SkipUnless(SevenZipExe is not null, "7-Zip makes the archives this test reads; it is missing (pwsh build/fetch-engines.ps1 -Only 7zip)");
        var dir = fx.NewFolder();
        var source = Directory.CreateDirectory(Path.Combine(dir, "code")).FullName;
        // Odd sizes, so instructions fall on the converter's buffer edges and a short tail is left at the end.
        for (var i = 0; i < 5; i++)
            File.WriteAllBytes(Path.Combine(source, $"part{i}.bin"), BranchLike(filter, 70_001 + i * 12_347, i));

        var packed = Path.Combine(dir, filter + ".7z");
        await Run7zAsync("a", "-t7z", "-mf=" + filter, "-mx1", packed, source);
        Assert.Contains(filter, Methods(packed));
        Assert.Null(UnreadMethod(packed));
        Assert.Equal(Snapshot(source), Snapshot(Path.Combine(ReadOwn(packed, dir), "code")));

        // Stored after the filter, the packed stream is the filtered data: it shows the filter did convert.
        var one = Path.Combine(source, "part0.bin");
        var stored = Path.Combine(dir, filter + "-stored.7z");
        await Run7zAsync("a", "-t7z", "-m0=Copy", "-mf=" + filter, stored, one);
        Assert.Contains(filter, Methods(stored));
        var original = await File.ReadAllBytesAsync(one, Ct);
        var filtered = (await File.ReadAllBytesAsync(stored, Ct)).AsSpan(32, original.Length);
        var changed = 0;
        for (var i = 0; i < original.Length; i++)
            changed += filtered[i] != original[i] ? 1 : 0;
        Assert.True(changed > original.Length / 50, $"{filter} changed only {changed} bytes");
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(ReadOwn(stored, dir), "part0.bin"), Ct));
    }

    /// <summary>A small Windows program header (PE, for <paramref name="machine"/>) followed by <paramref name="code"/>.</summary>
    private static byte[] Program(ushort machine, byte[] code)
    {
        var header = new byte[64 + 4 + 20 + 0xF0 + 40];
        header[0] = (byte)'M';
        header[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0x3C), 64);
        "PE\0\0"u8.CopyTo(header.AsSpan(64));
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(68), machine);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(70), 1);      // sections
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(84), 0xF0);   // optional header size
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(86), 0x2022); // DLL, executable
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(88), 0x20B);  // PE32+
        return [.. header, .. code];
    }

    [Fact]
    public async Task Programs_for_arm_machines_get_7zips_arm_filters_by_themselves_and_unpack_without_it()
    {
        Assert.SkipUnless(SevenZipExe is not null, "7-Zip makes the archives this test reads; it is missing (pwsh build/fetch-engines.ps1 -Only 7zip)");
        var dir = fx.NewFolder();
        var source = Directory.CreateDirectory(Path.Combine(dir, "apps")).FullName;
        File.WriteAllBytes(Path.Combine(source, "arm64.dll"), Program(0xAA64, BranchLike("ARM64", 300_000, 1)));
        File.WriteAllBytes(Path.Combine(source, "thumb.dll"), Program(0x01C4, BranchLike("ARMT", 200_002, 2)));
        File.WriteAllBytes(Path.Combine(source, "readme.txt"), LzmaTests.Prose(20_000));
        var output = Path.Combine(dir, "apps.7z");
        await Run7zAsync("a", "-t7z", output, source);
        var methods = Methods(output);
        Assert.Contains("ARM64", methods);
        Assert.Contains("ARMT", methods);
        Assert.Null(UnreadMethod(output));
        Assert.Equal(Snapshot(source), Snapshot(Path.Combine(ReadOwn(output, dir), "apps")));
        Assert.Equal(Snapshot(source), Snapshot(Path.Combine(await UnpackAsync(output, dir), "apps")));
    }

    [Theory]
    [InlineData("BCJ")]
    [InlineData("ARM64")]
    [InlineData("ARM")]
    [InlineData("ARMT")]
    [InlineData("PPC")]
    [InlineData("SPARC")]
    [InlineData("IA64")]
    [InlineData("RISCV")]
    [InlineData("Delta:3")]
    public async Task Xz_files_with_a_filter_before_lzma2_unpack(string filter)
    {
        Assert.SkipUnless(SevenZipExe is not null, "7-Zip makes the files this test reads; it is missing (pwsh build/fetch-engines.ps1 -Only 7zip)");
        var dir = fx.NewFolder();
        var source = Write(dir, "code.bin", filter == "BCJ" ? X86Like(300_001, 3) : BranchLike(filter, 300_001, 3));
        var output = Path.Combine(dir, "code.bin.xz");
        await Run7zAsync("a", "-txz", "-mf=" + filter, output, source);
        // The block header after the 12 bytes of the stream header: its size, then flags with the number of filters − 1.
        Assert.Equal(1, (await File.ReadAllBytesAsync(output, Ct))[13] & 3);
        Assert.Equal(await File.ReadAllBytesAsync(source, Ct), await File.ReadAllBytesAsync(Path.Combine(await UnpackAsync(output, dir, "xz"), "code.bin"), Ct));
    }

    [Theory]
    [InlineData(new byte[] { 1, 0, 0, 0, 1 }, "PPMd properties")]    // contexts of one byte
    [InlineData(new byte[] { 65, 0, 0, 0, 1 }, "PPMd properties")]   // longer than the model allows
    [InlineData(new byte[] { 6, 0xFF, 7, 0, 0 }, "PPMd properties")] // less than 2 KB of memory
    [InlineData(new byte[] { 6, 0, 0, 0, 0xF0 }, "of memory, more than")]
    [InlineData(new byte[] { 6, 0, 0 }, "PPMd properties")]
    public void Ppmd_properties_out_of_range_are_refused(byte[] properties, string message)
    {
        var error = Assert.Throws<InvalidDataException>(() => SevenZipCoders.Create(new SevenZipCoder(SevenZipCoders.Ppmd, 1, 1, properties),
            [new MemoryStream([0, 1, 2, 3, 4, 5])], 100, "x.7z", Ct));
        Assert.Contains(message, error.Message);
    }

    [Theory]
    [InlineData(SevenZipCoders.Ppmd)]
    [InlineData(SevenZipCoders.Deflate64)]
    [InlineData(SevenZipCoders.RiscV)]
    [InlineData(SevenZipCoders.Swap4)]
    public void Noise_through_the_other_coders_ends_or_is_refused(ulong method)
    {
        for (var seed = 0; seed < 40; seed++)
        {
            var noise = Noise(4_000, seed);
            noise[0] = (byte)(seed % 2 == 0 ? 0 : noise[0]);
            using var stream = SevenZipCoders.Create(new SevenZipCoder(method, 1, 1, method == SevenZipCoders.Ppmd ? [(byte)(2 + seed), 0, 0, 1, 0] : []),
                [new MemoryStream(noise)], 1_000_000, "x.7z", Ct);
            try
            {
                Assert.InRange(ReadInPieces(stream, seed).Length, 0, 1_000_000);
            }
            catch (Exception ex)
            {
                Assert.True(ArchiveSafety.IsDamage(ex), ex.ToString());
            }
        }
    }

    [Fact]
    public async Task Password_protected_7z_asks_for_it_with_or_without_encrypted_names()
    {
        Assert.SkipUnless(SevenZipExe is not null, "7-Zip makes the archives this test reads; it is missing (pwsh build/fetch-engines.ps1 -Only 7zip)");
        var dir = fx.NewFolder();
        var secret = Path.Combine(dir, "secret.txt");
        await File.WriteAllBytesAsync(secret, Words(5_000), Ct);
        foreach (var switches in new[] { "-mhe=off", "-mhe=on" })
        {
            var output = Path.Combine(dir, $"locked{switches}.7z");
            await Run7zAsync("a", "-t7z", "-pfilee", switches, output, secret);
            await using (var file = File.OpenRead(output))
                Assert.Contains("password-protected", Assert.Throws<ArchivePasswordException>(() => SevenZipReader.Extract(file, "locked.7z", dir, Ct)).Message);
            var error = await Assert.ThrowsAsync<ArchivePasswordException>(() => UnpackAsync(output, dir));
            Assert.Contains("password-protected", error.Message);
        }
    }

    [Fact]
    public async Task The_builders_encrypted_7z_asks_for_a_password()
    {
        var dir = fx.NewFolder();
        var locked = Write(dir, "locked.7z", SevenZip([new("secret.txt", Words(1000)), new("empty.txt", [])], encrypted: true));
        var error = await Assert.ThrowsAsync<ArchivePasswordException>(() => UnpackAsync(locked, dir));
        Assert.Contains("password-protected", error.Message);
    }

    /// <summary>The first method in an archive Filee's own reader has no decoder for (SharpCompress gets it then), or null.</summary>
    internal static string? UnreadMethod(string archive, string? password = null)
    {
        using var file = File.OpenRead(archive);
        return SevenZipReader.Read(file, Path.GetFileName(archive), Ct, new ArchiveLock(Path.GetFileName(archive), password, Ct)).Unsupported;
    }

    // ───────── Damage and hostile headers ─────────

    [Fact]
    public async Task Damaged_archives_are_refused()
    {
        var dir = fx.NewFolder();
        var tree = MakeSourceTree(dir);
        var output = Path.Combine(dir, "good.7z");
        await new ArchivePacker().PackAsync([new PackItem(tree, "t")], output, "7z", ArchiveLevel.Normal, dir, null, Ct);
        var good = await File.ReadAllBytesAsync(output, Ct);

        var packed = (byte[])good.Clone();
        packed[200] ^= 0x10; // in the LZMA2 data
        var cut = good[..(good.Length - 10)];
        var header = (byte[])good.Clone();
        header[^5] ^= 0x01; // in the (packed) header: its CRC no longer matches
        var start = (byte[])good.Clone();
        start[14] ^= 0x01; // the start header
        foreach (var (label, bytes) in new[] { ("packed", packed), ("cut", cut), ("header", header), ("start", start) })
        {
            var path = Write(dir, $"bad-{label}.7z", bytes);
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => UnpackAsync(path, dir));
            Assert.True(error.Message.Contains("damaged", StringComparison.Ordinal) || error.Message.Contains("not a valid archive", StringComparison.Ordinal), $"{label}: {error.Message}");
        }

        // A stored file with a wrong CRC.
        var stored = SevenZip([new("data.bin", Noise(5000, 2))], lzma: false);
        stored[40] ^= 0xFF;
        var crc = await Assert.ThrowsAsync<InvalidDataException>(() => UnpackAsync(Write(dir, "crc.7z", stored), dir));
        Assert.Contains("checksum error in data.bin", crc.Message);
    }

    /// <summary>A 7z with a plain header <paramref name="header"/> after <paramref name="packed"/>, every CRC right.</summary>
    private static byte[] Raw7z(byte[] header, byte[]? packed = null, ulong? headerSize = null)
    {
        packed ??= [];
        var start = new byte[20];
        BinaryPrimitives.WriteUInt64LittleEndian(start, (ulong)packed.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(start.AsSpan(8), headerSize ?? (ulong)header.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(start.AsSpan(16), Crc32.Compute(header));
        using var output = new MemoryStream();
        output.Write([(byte)'7', (byte)'z', 0xBC, 0xAF, 0x27, 0x1C, 0, 4]);
        output.Write(BitConverter.GetBytes(Crc32.Compute(start)));
        output.Write(start);
        output.Write(packed);
        output.Write(header);
        return output.ToArray();
    }

    /// <summary>A 7z number (the encoding the header uses).</summary>
    private static byte[] Num(ulong value)
    {
        var extra = 0;
        while (extra < 8 && value >= 1UL << (7 * (extra + 1)))
            extra++;
        if (extra == 8)
            return [0xFF, .. BitConverter.GetBytes(value)];
        var bytes = new byte[extra + 1];
        bytes[0] = (byte)(((0xFF00 >> extra) & 0xFF) | (int)(value >> (8 * extra)));
        for (var i = 0; i < extra; i++)
            bytes[i + 1] = (byte)(value >> (8 * i));
        return bytes;
    }

    /// <summary>Main streams info: one packed stream of <paramref name="packedSize"/> bytes, one folder of one coder.</summary>
    private static byte[] OneFolder(byte[] coder, ulong packedSize, ulong unpackSize, byte[]? subStreams = null) =>
    [
        0x04,
        0x06, 0x00, 0x01, 0x09, .. Num(packedSize), 0x00,
        0x07, 0x0B, 0x01, 0x00, 0x01, .. coder, 0x0C, .. Num(unpackSize), 0x00,
        .. subStreams ?? [],
        0x00,
    ];

    private static byte[] Names(params string[] names) =>
        [0x11, .. Num((ulong)names.Sum(n => (n.Length + 1) * 2) + 1), 0x00, .. names.SelectMany(n => Encoding.Unicode.GetBytes(n + "\0"))];

    [Fact]
    public async Task Hostile_headers_are_refused_quickly()
    {
        var dir = fx.NewFolder();
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        byte[] copy = [0x01, 0x00];
        byte[] lzma = [0x23, 0x03, 0x01, 0x01, 0x05, 0x5D, 0x00, 0x00, 0x10, 0x00];

        async Task<string> Refused(string label, byte[] bytes)
        {
            var path = Write(dir, label + ".7z", bytes);
            await using (var file = File.OpenRead(path))
            {
                var target = Directory.CreateDirectory(Path.Combine(dir, "t-" + label)).FullName;
                var own = Assert.Throws<InvalidDataException>(() => SevenZipReader.Extract(file, label + ".7z", target, Ct));
                Assert.Empty(Directory.EnumerateFileSystemEntries(target));
                return own.Message;
            }
        }

        // Ten million files in a header of a few bytes.
        Assert.Contains("more than 1,000,000 entries", await Refused("files", Raw7z([0x01, 0x05, .. Num(10_000_000), 0x00, 0x00])));
        // Counts far past what the header's bytes can hold.
        Assert.Contains("count in the header is out of range", await Refused("folders", Raw7z([0x01, 0x04, 0x07, 0x0B, .. Num(1UL << 40), 0x00])));
        Assert.Contains("count in the header is out of range", await Refused("packs", Raw7z([0x01, 0x04, 0x06, 0x00, .. Num(1UL << 31), 0x00])));
        Assert.Contains("count in the header is out of range", await Refused("coders", Raw7z([0x01, 0x04, 0x07, 0x0B, 0x01, 0x00, .. Num(1000)])));
        Assert.Contains("count in the header is out of range", await Refused("substreams", Raw7z(
            [0x01, .. OneFolder(copy, 4, 4, [0x08, 0x0D, .. Num(1UL << 32), 0x00]), 0x00], [1, 2, 3, 4])));
        // Files bigger than their folder.
        Assert.Contains("larger than their folder", await Refused("sizes", Raw7z(
            [0x01, .. OneFolder(copy, 4, 4, [0x08, 0x0D, 0x02, 0x09, .. Num(1000), 0x00]), 0x05, 0x02, .. Names("a", "b"), 0x00, 0x00], [1, 2, 3, 4])));
        // A folder that says it unpacks to a petabyte.
        Assert.Contains("decompression bomb", await Refused("bomb", Raw7z([0x01, .. OneFolder(lzma, 4, 1UL << 50), 0x05, 0x01, .. Names("a"), 0x00, 0x00], [0, 0, 0, 0])));
        // A header said to be a terabyte; a packed header said to unpack to 600 MiB.
        Assert.Contains("ends before its header", await Refused("header", Raw7z([0x01, 0x00], headerSize: 1UL << 40)));
        Assert.Contains("header is larger than", await Refused("encoded", Raw7z([0x17, .. OneFolder(lzma, 4, 600UL << 20)[1..]], [0, 0, 0, 0])));
        // A 4 GiB dictionary.
        byte[] hugeDictionary = [0x23, 0x03, 0x01, 0x01, 0x05, 0x5D, 0xFF, 0xFF, 0xFF, 0xFF];
        Assert.Contains("dictionary", await Refused("dictionary", Raw7z([0x01, .. OneFolder(hugeDictionary, 4, 100), 0x05, 0x01, .. Names("a"), 0x00, 0x00], [0, 0, 0, 0])));
        // Packed data past the end of the file.
        Assert.Contains("ends before its packed data", await Refused("pack", Raw7z([0x01, .. OneFolder(copy, 1UL << 40, 4), 0x05, 0x01, .. Names("a"), 0x00, 0x00])));
        // More files with data than the folders hold, and the other way round.
        Assert.Contains("more files with data", await Refused("more", Raw7z([0x01, .. OneFolder(copy, 4, 4), 0x05, 0x02, .. Names("a", "b"), 0x00, 0x00], [1, 2, 3, 4])));
        Assert.Contains("more data streams than files", await Refused("fewer", Raw7z([0x01, .. OneFolder(copy, 4, 4), 0x00], [1, 2, 3, 4])));
        // Names that stop short, an entry leaving the folder.
        Assert.Contains("names are cut short", await Refused("names", Raw7z([0x01, 0x05, 0x02, 0x0E, 0x01, 0xC0, 0x11, 0x05, 0x00, (byte)'a', 0, 0, 0, 0x00, 0x00])));
        Assert.Contains("outside the target folder", await Refused("slip", Raw7z([0x01, .. OneFolder(copy, 4, 4), 0x05, 0x01, .. Names("../evil.txt"), 0x00, 0x00], [1, 2, 3, 4])));
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"took {stopwatch.Elapsed}");

        // The empty-file bits before the empty-stream ones (sized for none): read as folders, not out of range.
        var early = Write(dir, "early.7z", Raw7z([0x01, 0x05, 0x02, 0x0F, 0x01, 0x80, 0x0E, 0x01, 0xC0, .. Names("a", "b"), 0x00, 0x00]));
        var unpacked = ReadOwn(early, dir);
        Assert.True(Directory.Exists(Path.Combine(unpacked, "a")) && Directory.Exists(Path.Combine(unpacked, "b")));
    }

    [Fact]
    public async Task Bombs_are_refused_from_the_folder_sizes()
    {
        var dir = fx.NewFolder();
        var tree = Directory.CreateDirectory(Path.Combine(dir, "zeros")).FullName;
        File.WriteAllBytes(Path.Combine(tree, "z.bin"), new byte[4 << 20]);
        var output = Path.Combine(dir, "zeros.7z");
        await new ArchivePacker().PackAsync([new PackItem(tree, "zeros")], output, "7z", ArchiveLevel.Normal, dir, null, Ct);
        ArchiveSafety.TestLimits.Value = (1 << 20, 10, ArchiveSafety.MaxEntries);
        try
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() => UnpackAsync(output, dir));
            Assert.Contains("decompression bomb", error.Message);
        }
        finally
        {
            ArchiveSafety.TestLimits.Value = null;
        }
    }

    [Fact]
    public async Task Cancelling_stops_in_the_middle_of_a_solid_block()
    {
        var dir = fx.NewFolder();
        var tree = Directory.CreateDirectory(Path.Combine(dir, "big")).FullName;
        for (var i = 0; i < 8; i++)
            File.WriteAllBytes(Path.Combine(tree, $"f{i}.txt"), LzmaTests.Prose(1_000_000 + i));
        var output = Path.Combine(dir, "big.7z");
        await new ArchivePacker().PackAsync([new PackItem(tree, "big")], output, "7z", ArchiveLevel.Fast, dir, null, Ct);

        using var cancel = new CancellationTokenSource();
        await using var file = new CancelAfterStream(File.OpenRead(output), 64 << 10, cancel);
        var target = Directory.CreateDirectory(Path.Combine(dir, "t")).FullName;
        Assert.ThrowsAny<OperationCanceledException>(() => SevenZipReader.Extract(file, "big.7z", target, cancel.Token));
        Assert.True(Directory.GetFiles(target, "*", SearchOption.AllDirectories).Length < 8);
    }

    /// <summary>Cancels <paramref name="cancel"/> once <paramref name="after"/> bytes past the header have been read.</summary>
    private sealed class CancelAfterStream(Stream inner, long after, CancellationTokenSource cancel) : Stream
    {
        private long _read;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = inner.Read(buffer, offset, count);
            if (Position < inner.Length - 4096 && (_read += n) > after)
                cancel.Cancel();
            return n;
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private static string Write(string dir, string name, byte[] bytes)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
