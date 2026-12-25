// Mutation fuzzing of Filee's own archive readers (ar / DEB, cpio, RPM, TAR, ISO 9660, Unix compress, lzip, ALZ, EGG, 7z,
// CAB, LHA, ARJ, encrypted ZIP, 7z and RAR, disk images with FAT, exFAT, NTFS, HFS, HFS+, APFS, ext2/3/4, SquashFS, UDF and DMG,
// the LZFSE decoder, and the LZMA / LZMA2 / .xz decoder): seeds are built in code, bytes are flipped,
// overwritten, cut and repeated, and every input must unpack or be refused with InvalidDataException, in time. The loop
// is FuzzHarness's: a short fixed run normally, FILEE_FUZZ_SECONDS for a longer random one, FILEE_FUZZ_SEED to repeat,
// FILEE_FUZZ_OUT to keep failing inputs.

using System.Buffers.Binary;
using System.Formats.Tar;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Archives;
using Filee.Engines.Archives.Lzma;
using static Filee.Engines.Tests.ArchiveBuilders;
using static Filee.Engines.Tests.ArchiveFormatBuilders;

namespace Filee.Engines.Tests;

[Trait("Category", "Fuzz")]
public class ArchiveFuzzTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const int QuickIterations = 60;

    private static List<TestEntry> Seed() =>
    [
        new("폴더/", null),
        new("폴더/a.txt", Words(3_000)),
        new("b.bin", Noise(2_000, 4)),
        new("c.txt", "small"u8.ToArray()),
    ];

    [Fact]
    public void Ar_reader_unpacks_or_refuses_every_mutated_archive() =>
        Fuzz("deb", [Deb(Gzip(Tar(Seed())), Words(1000)), Ar([("a-member-with-a-long-name.txt", Words(500)), ("x", [1])])]);

    [Fact]
    public void Cpio_reader_unpacks_or_refuses_every_mutated_archive() =>
        Fuzz("cpio", [Cpio(Seed()), Cpio(Seed(), CpioLayout.Odc), Cpio(Seed(), CpioLayout.Binary), Cpio(Seed(), CpioLayout.Crc), CpioWithHardLinks(Words(100))]);

    [Fact]
    public void Tar_reader_unpacks_or_refuses_every_mutated_archive() =>
        Fuzz("tar", [Tar(Seed()), GnuTar()]);

    /// <summary>TARs with a sparse file in each of its four forms; the maps are most of the archive.</summary>
    [Fact]
    public void Tar_reader_unpacks_or_refuses_every_mutated_sparse_file()
    {
        var (whole, pieces) = TarArchiveReaderTests.Holes(60_000, 3);
        Fuzz("tar", [.. new[] { "old", "0.0", "0.1", "1.0" }
            .Select(form => (byte[])[.. TarArchiveReaderTests.Sparse(form, "a.img", whole, pieces), .. new byte[1024]])]);
    }

    /// <summary>A GNU TAR: a long name and a long hard link target (GNU 'L' and 'K' headers) and a symbolic link.</summary>
    private static byte[] GnuTar()
    {
        using var output = new MemoryStream();
        using (var writer = new TarWriter(output, TarEntryFormat.Gnu, leaveOpen: true))
        {
            var name = "폴더/" + new string('n', 120) + ".txt";
            writer.WriteEntry(new GnuTarEntry(TarEntryType.Directory, "폴더/"));
            writer.WriteEntry(new GnuTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Words(1_500)) });
            writer.WriteEntry(new GnuTarEntry(TarEntryType.HardLink, "hard.txt") { LinkName = name });
            writer.WriteEntry(new GnuTarEntry(TarEntryType.SymbolicLink, "soft") { LinkName = "../outside" });
        }
        return output.ToArray();
    }

    [Fact]
    public void Rpm_reader_unpacks_or_refuses_every_mutated_package() =>
        Fuzz("rpm", [Rpm(Gzip(Cpio(Seed()))), Rpm(Cpio(Seed()))]);

    [Fact]
    public void Iso_reader_unpacks_or_refuses_every_mutated_image() =>
        Fuzz("iso", [Iso(Seed(), IsoNames.Joliet), Iso(Seed(), IsoNames.RockRidge, symlink: "a"), Iso(Seed(), IsoNames.Plain),
            Iso(Seed(), IsoNames.Joliet, interleave: (1, 2))], mutateFrom: 16 * 2048);

    /// <summary>
    /// Disk images (DiskImageReader): FAT12 volumes alone and behind MBR and GPT tables, UDF discs (one behind an ISO
    /// 9660 bridge) and DMGs with every run type, all packed small so the mutations hit the structures.
    /// </summary>
    [Fact]
    public void Disk_image_readers_unpack_or_refuse_every_mutated_image()
    {
        var fat = DiskImageBuilders.Fat(Seed(), 12, floppySectors: 160);
        var other = DiskImageBuilders.Fat([new("x.txt", Words(700))], 12, "OTHER", floppySectors: 64);
        Fuzz("img", [fat, DiskImageBuilders.Mbr([(0x01, fat), (0x01, other)], 1), DiskImageBuilders.Gpt([("a", fat), ("b", other)], 1)]);
        Fuzz("iso", [DiskImageBuilders.Udf(Seed()), DiskImageBuilders.Udf(Seed(), 0x0201, bridge: true)], mutateFrom: 16 * 2048);
        Fuzz("dmg", [DiskImageBuilders.Dmg(fat, [DmgRun.Zlib, DmgRun.Raw], chunkSectors: 16),
            DiskImageBuilders.Dmg(DiskImageBuilders.Gpt([("a", fat)], 1), [DmgRun.Bzip2, DmgRun.Adc], chunkSectors: 64),
            DiskImageBuilders.Dmg(fat, [DmgRun.Lzfse, DmgRun.Lzma], chunkSectors: 32)]);
    }

    /// <summary>
    /// The rarer images: classic HFS, NTFS files Windows packed in place (XPRESS, LZX), Android sparse images, ISO 9660
    /// inside a partition and El Torito boot images.
    /// </summary>
    [Fact]
    public void Rare_disk_image_readers_unpack_or_refuse_every_mutated_image()
    {
        List<TestEntry> entries = [.. Seed(), new("large.txt", Words(20_000))];
        List<TestEntry> ascii = [new("folder/", null), new("folder/a.txt", Words(9_000)), new("b.bin", Noise(2_000, 4))];
        Fuzz("img", [HfsBuilder.Build(ascii), HfsBuilder.Build(ascii, fragment: true)], mutateFrom: 1024);
        Fuzz("img", [NtfsBuilder.Build(entries, new NtfsOptions(SystemMethod: 0)), NtfsBuilder.Build(entries, new NtfsOptions(SystemMethod: 1, Fragment: true))]);
        var fat = DiskImageBuilders.Fat(Seed(), 12, floppySectors: 160);
        Fuzz("img", [DiskImageTests.Sparse(fat, 512), DiskImageTests.Sparse(DiskImageBuilders.Gpt([("a", fat)], 1), 512)]);
        var disc = Iso(Seed(), IsoNames.Joliet, boot: [(true, 2, (ushort)1, Noise(1_474_560, 3)[..4096], null), (false, 0, (ushort)4, Words(2048), null)]);
        Fuzz("img", [DiskImageBuilders.Gpt([("disc", disc)], 1)]);
        Fuzz("iso", [disc], mutateFrom: 16 * 2048);
    }

    /// <summary>
    /// ext2/3/4 volumes (DiskImageExt): extent trees (fragmented, so they have index levels), ext2 block maps with
    /// holes, inline data and a hashed folder, in 128 KB groups so the mutations hit the superblock, descriptors,
    /// inode tables and maps.
    /// </summary>
    [Fact]
    public void Ext_reader_unpacks_or_refuses_every_mutated_volume()
    {
        List<TestEntry> entries = [.. Seed(), new("gaps.bin", [.. Words(1_500), .. new byte[3_000], .. Noise(1_000, 2)])];
        DiskImageBuilders.ExtOptions Small(DiskImageBuilders.ExtOptions o) => o with { BlocksPerGroup = 128, InodesPerGroup = 16 };
        Fuzz("img", [
            DiskImageBuilders.Ext(entries, Small(new DiskImageBuilders.ExtOptions(Fragment: true))),
            DiskImageBuilders.Ext(entries, Small(new DiskImageBuilders.ExtOptions(Extents: false, Sparse: true))),
            DiskImageBuilders.Ext(entries, Small(new DiskImageBuilders.ExtOptions(Inline: true, Htree: true, SymbolicLink: true))),
        ], mutateFrom: 1024);
    }

    /// <summary>
    /// SquashFS images (DiskImageSquashFs): nothing packed, so the mutations hit inodes, folders and tables, then every
    /// packing; behind a program, and unpacked as the engine installer does.
    /// </summary>
    [Fact]
    public void SquashFs_reader_unpacks_or_refuses_every_mutated_image()
    {
        List<TestEntry> entries = [.. Seed(), new("gaps.bin", [.. Words(4_096), .. new byte[8_192], .. Noise(1_000, 2)])];
        (string, string)[] links = [("link", "a.txt"), ("folder/up", "../link")];
        byte[] Image(string compressor, bool extended = false) => SquashFsBuilder.Build(entries, new SquashFsOptions(compressor, 4096, Extended: extended, Links: links));
        Fuzz("img", [Image("stored"), Image("stored", extended: true)]);
        Fuzz("img", [Image("gzip"), Image("lzma"), Image("lz4"), Image("xz"), Image("zstd")]);
        Fuzz("img", [[.. SquashFsBuilder.Elf(300, wide: true), .. Image("stored")]]);
        var program = entries.Select(e => e with { Name = "usr/" + e.Name }).ToList();
        Fuzz("img", [SquashFsBuilder.Build(program, new SquashFsOptions("stored", 4096, Links: [("usr/a.so", "b.so"), ("usr/b.so", "gaps.bin"), ("usr/up", "../x")]))],
            read: (input, scratch) => AppImage.Extract(input, "usr", Path.Combine(scratch, "out"), CancellationToken.None));
    }

    /// <summary>exFAT volumes (DiskImageExFat): clusters in a row and along FAT chains, a second FAT, written lengths.</summary>
    [Fact]
    public void ExFat_reader_unpacks_or_refuses_every_mutated_volume()
    {
        List<TestEntry> entries = [.. Seed(), new("tail.bin", [.. Words(1_500), .. new byte[2_000]])];
        Fuzz("img", [
            DiskImageBuilders.ExFat(entries, new DiskImageBuilders.ExFatOptions(ClusterSize: 512, Small: true)),
            DiskImageBuilders.ExFat(entries, new DiskImageBuilders.ExFatOptions(ClusterSize: 512, Contiguous: false, Fragment: true, Unwritten: true, Small: true)),
            DiskImageBuilders.ExFat(entries, new DiskImageBuilders.ExFatOptions(ClusterSize: 1024, Contiguous: false, SecondFat: true, Small: true)),
        ]);
    }

    /// <summary>NTFS volumes (DiskImageNtfs): files in records and in runs, holes, LZNT1 units, a file table in pieces, attribute lists, links.</summary>
    [Fact]
    public void Ntfs_reader_unpacks_or_refuses_every_mutated_volume()
    {
        List<TestEntry> entries = [.. Seed(), new("gaps.bin", [.. Words(1_500), .. new byte[12_000], .. Noise(1_000, 2)])];
        Fuzz("img", [
            NtfsBuilder.Build(entries, new NtfsOptions(ClusterSize: 512, Fragment: true, FragmentTable: 2, Sparse: true, Extras: true)),
            NtfsBuilder.Build(entries, new NtfsOptions(ClusterSize: 512, Compress: true, HardLinks: [("폴더/link.bin", "b.bin")])),
            NtfsBuilder.Build(entries, new NtfsOptions(ClusterSize: 512, Fragment: true, Lists: 2, ListInClusters: true, Unwritten: true)),
        ]);
    }

    /// <summary>HFS+ and HFSX volumes (DiskImageHfsPlus): extents in the overflow file, hard and folder links, compressed files.</summary>
    [Fact]
    public void Hfs_plus_reader_unpacks_or_refuses_every_mutated_volume()
    {
        List<TestEntry> entries = [.. Seed(), new("large.txt", Words(20_000)), new("noise.bin", Noise(9_000, 2))];
        Fuzz("img", [
            HfsPlusBuilder.Build(entries, new HfsPlusOptions(BlockSize: 512, OverflowNodeSize: 512, Fragment: true, Links: true, Shared: [("폴더/link.bin", "b.bin"), ("again/", "폴더/")])),
            HfsPlusBuilder.Build(entries, new HfsPlusOptions(BlockSize: 512, CaseSensitive: true, Compression: MacCompression.Zlib)),
            HfsPlusBuilder.Build(entries, new HfsPlusOptions(BlockSize: 512, Compression: MacCompression.Lzvn)),
            HfsPlusBuilder.Build(entries, new HfsPlusOptions(BlockSize: 512, Compression: MacCompression.Lzfse)),
        ], mutateFrom: 1024);
    }

    /// <summary>
    /// APFS containers (DiskImageApfs): files in pieces, holes, links, compressed files. The checksums are made right
    /// again after the changes, or none would get past them (damaged ones are ApfsTests').
    /// </summary>
    [Fact]
    public void Apfs_reader_unpacks_or_refuses_every_mutated_volume()
    {
        List<TestEntry> entries = [.. Seed(), new("large.txt", Words(20_000)), new("gaps.bin", [.. Words(1_500), .. new byte[12_000], .. Noise(1_000, 2)])];
        Fuzz("img", [
            ApfsBuilder.Build(entries, new ApfsOptions(Fragment: true, Sparse: true, Links: true, HardLinks: [("폴더/link.bin", "b.bin")])),
            ApfsBuilder.Build(entries, new ApfsOptions(PlainNames: true, Older: true, Compression: MacCompression.Zlib)),
        ], repair: input =>
        {
            var bytes = File.ReadAllBytes(input);
            for (var at = 0; at + 4096 <= bytes.Length; at += 4096)
            {
                // Objects by their type; not the superblock in block 6, which was never written whole.
                if (bytes[at + 24] is > 0 and < 32 && bytes[at + 25] == 0 && bytes[at + 26] == 0 && at != 6 * 4096)
                    ApfsBuilder.Seal(bytes.AsSpan(at, 4096));
            }
            File.WriteAllBytes(input, bytes);
        });
    }

    /// <summary>LZNT1 data (Lznt1, the units of compressed NTFS files), decoded into a fixed buffer.</summary>
    [Fact]
    public void Lznt1_decoder_decodes_or_refuses_every_mutated_stream() =>
        Fuzz("lznt1", [NtfsBuilder.Lznt1([.. Words(9_000), .. Noise(3_000, 6)])],
            read: (input, _) => Lznt1.Decode(File.ReadAllBytes(input), new byte[1 << 14]));

    /// <summary>LZFSE streams (LzfseDecoder, a DMG's LZFSE chunks) with every block kind, decoded into a fixed buffer.</summary>
    [Fact]
    public void Lzfse_decoder_decodes_or_refuses_every_mutated_stream() =>
        Fuzz("lzfse", [LzfseBuilders.Encode([.. Words(9_000), .. Noise(3_000, 6), .. Words(4_000)], [LzfseBlock.FseV2, LzfseBlock.Lzvn, LzfseBlock.Raw, LzfseBlock.FseV1], 4096),
                LzfseBuilders.Encode(Words(2_000), [LzfseBlock.FseV2])],
            read: (input, _) => new LzfseDecoder().Decode(File.ReadAllBytes(input), new byte[1 << 16]));

    [Fact]
    public void Unix_compress_reader_unpacks_or_refuses_every_mutated_file() =>
        Fuzz("z", [UnixCompress(Words(20_000)), UnixCompress(Noise(5_000, 1), maxBits: 9)]);

    [Fact]
    public void Lzip_zstd_alz_and_egg_readers_unpack_or_refuse_every_mutated_file()
    {
        Fuzz("lz", [Lzip(Words(20_000))]);
        Fuzz("zst", [Zstd(Words(20_000)), [.. Zstd(Words(3_000), level: 1), .. Zstd(Noise(2_000, 2))]]);
        var folder = fx.NewFolder();
        var alz = Path.Combine(folder, "seed.alz");
        WriteAlz(alz, [new("폴더\\", null), new("폴더\\a.txt", Words(2000), Method: 2), new("b.txt", Words(1000), Method: 1, Packed: ToAlzBzip2(Bzip2(Words(1000))))]);
        Fuzz("alz", [File.ReadAllBytes(alz)]);
        var egg = Path.Combine(folder, "seed.egg");
        WriteEgg(egg, [new("a.txt", false, new EggBlock(Words(2000), 1)), new("b.txt", false, new EggBlock(Words(2000), 4, EggLzma(RawLzma(Words(2000), endMarker: false))))]);
        Fuzz("egg", [File.ReadAllBytes(egg)]);
    }

    /// <summary>
    /// CAB: stored, MSZIP (.NET's deflate, and fixed codes reaching into earlier blocks), LZX uncompressed blocks; with
    /// and without reserved areas and checksums (without, damage reaches the decoders instead of the checksum check).
    /// </summary>
    [Fact]
    public void Cab_reader_unpacks_or_refuses_every_mutated_cabinet()
    {
        var files = Seed().Where(e => !e.IsFolder).ToList();
        Fuzz("cab", [Cab(files, CabCompression.None, 2, reserve: true), Cab(files, CabCompression.Mszip, checksums: false),
            Cab(files, CabCompression.MszipHistory, 2, checksums: false), Cab(files, CabCompression.LzxStored, checksums: false)]);
        Fuzz("cab", [Cab(files, CabCompression.Quantum, checksums: false), Cab(files, CabCompression.Quantum, 2, checksums: false, window: 10)]);
    }

    /// <summary>A set of two cabinets with a block cut between them, one mutated and the other whole.</summary>
    [Fact]
    public void Cab_reader_unpacks_or_refuses_every_mutated_cabinet_set()
    {
        List<TestEntry> files = [new("a.txt", Words(30_000)), new("b.bin", Noise(9_000, 4)), new("c.txt", Words(500))];
        foreach (var compression in new[] { CabCompression.Mszip, CabCompression.LzxStored })
        {
            var set = CabSet(files, compression, (0, 900));
            for (var mutated = 0; mutated < 2; mutated++)
            {
                var other = 1 - mutated;
                Fuzz("cabset", [set[mutated]], read: (input, scratch) =>
                {
                    var set1 = Path.Combine(scratch, "set1.cab");
                    File.Copy(input, other == 0 ? Path.Combine(scratch, "set2.cab") : set1);
                    File.WriteAllBytes(other == 0 ? set1 : Path.Combine(scratch, "set2.cab"), set[other]);
                    try
                    {
                        CabReader.Extract(set1, Directory.CreateDirectory(Path.Combine(scratch, "out")).FullName, CancellationToken.None);
                    }
                    catch (NotSupportedException ex)
                    {
                        throw new InvalidDataException(ex.Message, ex);
                    }
                });
            }
        }
    }

    /// <summary>
    /// Password-protected ZIP, 7z (its header checksums put right again) and RAR archives, read with their password: what
    /// a change makes of them must unpack, be damaged, or count as a wrong password.
    /// </summary>
    [Fact]
    public void Encrypted_archives_unpack_or_are_refused_however_they_are_mutated()
    {
        const string password = "fuzz";
        var entries = Seed();
        List<ZipLockedEntry> Locked(params ZipLock[] kinds) => [.. entries.Select((e, i) => new ZipLockedEntry(e, e.IsFolder ? ZipLock.None : kinds[i % kinds.Length]))];
        Read("zip", [EncryptedArchiveBuilders.Zip(Locked(ZipLock.ZipCrypto), password), EncryptedArchiveBuilders.Zip(Locked(ZipLock.Aes256, ZipLock.Aes128), password)]);
        Read("7z", [SevenZip(entries, password: password, cycles: 4), SevenZip(entries, lzma: false, password: password, cycles: 4, lockNames: true)], mutateFrom: 32, fixCrcs: true);
        Read("rar", [EncryptedArchiveBuilders.Rar5(entries, password, kdf: 1), EncryptedArchiveBuilders.Rar5(entries, password, names: true, kdf: 1),
            EncryptedArchiveBuilders.Rar4(entries, password)]);

        void Read(string format, List<byte[]> seeds, int mutateFrom = 0, bool fixCrcs = false) =>
            Fuzz(format, seeds, mutateFrom, (input, scratch) =>
            {
                if (fixCrcs)
                    Fix7zCrcs(input);
                try
                {
                    new ArchiveExtractor(password: password).ExtractAsync(input, format, scratch, CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (Exception ex) when (ex is ArchivePasswordException or ConversionRefusedException)
                {
                    throw new InvalidDataException(ex.Message, ex);
                }
            });
    }

    /// <summary>LHA: every header level, stored and the static Huffman methods; ARJ: stored, methods 1 and 4.</summary>
    [Fact]
    public void Lha_and_arj_readers_unpack_or_refuse_every_mutated_archive()
    {
        Fuzz("lha", [Lzh(Seed(), "-lh5-", 0), Lzh(Seed(), "-lh6-", 1), Lzh(Seed(), "-lh7-", 2), Lzh(Seed(), "-lh0-", 3)]);
        Fuzz("arj", [Arj(Seed(), 0), Arj(Seed(), 1), Arj(Seed(), 4)]);
        Fuzz("lha", [Lzh(Seed(), "-lh1-", 0), Lzh(Seed(), "-lzs-", 1), Lzh(Seed(), "-lz5-", 1), Lzh(Seed(), "-pm0-", 2)]);
    }

    /// <summary>An ARJ archive in volumes, one of them mutated and the others whole.</summary>
    [Fact]
    public void Arj_reader_unpacks_or_refuses_every_mutated_volume()
    {
        var volumes = ArjVolumes([new("a.txt", Words(9_000)), new("b.bin", Noise(6_000, 4)), new("c.txt", Words(500))], 1, 5_000);
        for (var mutated = 0; mutated < volumes.Count; mutated++)
        {
            var which = mutated;
            Fuzz("arjset", [volumes[which]], read: (input, scratch) =>
            {
                string Name(int i) => Path.Combine(scratch, i == 0 ? "set.arj" : $"set.a{i:00}");
                for (var i = 0; i < volumes.Count; i++)
                    File.WriteAllBytes(Name(i), i == which ? File.ReadAllBytes(input) : volumes[i]);
                try
                {
                    ArjReader.Extract(Name(0), Directory.CreateDirectory(Path.Combine(scratch, "out")).FullName, CancellationToken.None);
                }
                catch (NotSupportedException ex)
                {
                    throw new InvalidDataException(ex.Message, ex);
                }
            });
        }
    }

    /// <summary>
    /// Filee's own .xz decoder (XzReader → Lzma2Reader → LzmaDecoder): seeds from Filee's writer at every level, with
    /// text, noise and a long run, and the test builder's xz (another LZMA encoder inside LZMA2 chunks). Half the
    /// mutations go past the headers, into the LZMA2 data. Output goes through the usual UnpackBudget.
    /// </summary>
    [Fact]
    public void Xz_decoder_unpacks_or_refuses_every_mutated_file()
    {
        static byte[] Ours(byte[] data, ArchiveLevel level)
        {
            using var output = new MemoryStream();
            using (var xz = new XzWriter(output, level, data.Length, CancellationToken.None, leaveOpen: true))
            {
                xz.Write(data);
                xz.Finish();
            }
            return output.ToArray();
        }

        byte[] mixed = [.. Words(30_000), .. Noise(3_000, 2), .. new byte[20_000], .. Words(5_000)];
        List<byte[]> seeds = [Ours(mixed, ArchiveLevel.Normal), Ours(Words(40_000), ArchiveLevel.Fast), Ours(mixed, ArchiveLevel.Store),
            Ours(mixed, ArchiveLevel.Maximum), Xz(Words(20_000))];
        Fuzz("xz", seeds, read: DecodeXz);
        Fuzz("xz", seeds, mutateFrom: 24, read: DecodeXz);
    }

    /// <summary>Raw LZMA with an end marker (as in lzip and .lzma), decoded by Filee's LzmaRawReader.</summary>
    [Fact]
    public void Raw_lzma_decoder_decodes_or_refuses_every_mutated_stream() =>
        Fuzz("lzma-raw", [RawLzma(Words(30_000), endMarker: true), RawLzma([.. Noise(2_000, 3), .. Words(4_000)], endMarker: true)],
            read: (input, scratch) =>
            {
                using var file = File.OpenRead(input);
                using var reader = new LzmaRawReader(file, LzmaProperties.Default, 1 << 20, -1);
                ArchiveFiles.CopyLimited(reader, Stream.Null, long.MaxValue, CancellationToken.None,
                    budget: new UnpackBudget("fuzz.lzma", file.Length, scratch));
            });

    /// <summary>
    /// Filee's own 7z reader (SevenZipReader → SevenZipCoders): seeds from Filee's writer (LZMA2 blocks and the Copy
    /// coder, packed header), the test builder's (LZMA and Copy, plain header) and one of only empty entries. The
    /// second round goes past the signature header and puts the header CRCs right after each change, so changed headers
    /// reach the parser instead of stopping at the checksum.
    /// </summary>
    [Fact]
    public void Seven_zip_reader_unpacks_or_refuses_every_mutated_archive()
    {
        static byte[] Ours(ArchiveLevel level, long? blockLimit = null)
        {
            using var output = new MemoryStream();
            var writer = new SevenZipWriter(output, level, cancellationToken: CancellationToken.None, blockLimit: blockLimit);
            writer.AddFolder("폴더", KnownTime.ToUniversalTime(), 0x10);
            writer.AddFile("폴더/a.txt", new MemoryStream(Words(6_000)), 6_000, KnownTime.ToUniversalTime(), 0x20);
            writer.AddFile("b.bin", new MemoryStream(Noise(2_000, 4)), 2_000, null, 0x20);
            writer.AddFile("빈.txt", new MemoryStream(), 0, null, 0x20);
            writer.AddFile("c.txt", new MemoryStream(Words(3_000)), 3_000, null, 0x20);
            writer.Finish();
            return output.ToArray();
        }

        List<byte[]> seeds = [Ours(ArchiveLevel.Normal), Ours(ArchiveLevel.Fast, blockLimit: 4_000), Ours(ArchiveLevel.Store),
            SevenZip(Seed()), SevenZip(Seed(), lzma: false), SevenZip([new("a/", null), new("a/b.txt", [])])];
        Fuzz("7z", seeds, read: (input, scratch) => Read7z(input, scratch, fixCrcs: false));
        Fuzz("7z", seeds, mutateFrom: 32, read: (input, scratch) => Read7z(input, scratch, fixCrcs: true));
    }

    /// <summary>7z archives of 7-Zip with the methods the test's builder doesn't write: PPMd, Deflate64, the byte swaps and RISC-V.</summary>
    [Fact]
    public async Task Seven_zip_reader_unpacks_or_refuses_every_mutated_archive_of_7zip()
    {
        Assert.SkipUnless(SevenZipExe is not null, "7-Zip makes the archives (pwsh build/fetch-engines.ps1 -Only 7zip)");
        var folder = fx.NewFolder();
        await File.WriteAllBytesAsync(Path.Combine(folder, "a.txt"), Words(9_000), TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(folder, "b.bin"), Noise(2_000, 4), TestContext.Current.CancellationToken);
        var seeds = new List<byte[]>();
        foreach (var method in new[] { "-m0=PPMd:o=6:mem=64k", "-m0=PPMd:o=32:mem=1m", "-m0=Deflate64", "-mf=SWAP4", "-mf=RISCV" })
        {
            var archive = Path.Combine(folder, $"{seeds.Count}.7z");
            await Run7zAsync("a", "-mhc=off", method, archive, Path.Combine(folder, "a.txt"), Path.Combine(folder, "b.bin"));
            seeds.Add(await File.ReadAllBytesAsync(archive, TestContext.Current.CancellationToken));
        }
        Fuzz("7z", seeds, mutateFrom: 32, read: (input, scratch) => Read7z(input, scratch, fixCrcs: true));
    }

    /// <summary>Unpacks with SevenZipReader alone; a method it does not decode counts as refused.</summary>
    private static void Read7z(string input, string scratch, bool fixCrcs)
    {
        if (fixCrcs)
            Fix7zCrcs(input);
        using var file = File.OpenRead(input);
        try
        {
            SevenZipReader.Extract(file, "fuzz.7z", scratch, CancellationToken.None);
        }
        catch (SevenZipUnsupportedException ex)
        {
            throw new InvalidDataException(ex.Message, ex);
        }
    }

    /// <summary>Makes the checksums of a 7z's header and start header fit what is there now.</summary>
    private static void Fix7zCrcs(string input)
    {
        var bytes = File.ReadAllBytes(input);
        if (bytes.Length < 32)
            return;
        var offset = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(12));
        var size = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(20));
        if (offset <= (ulong)bytes.Length - 32 && size <= (ulong)bytes.Length - 32 - offset)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(28), Crc32.Compute(bytes.AsSpan(32 + (int)offset, (int)size)));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), Crc32.Compute(bytes.AsSpan(12, 20)));
        File.WriteAllBytes(input, bytes);
    }

    private static void DecodeXz(string input, string scratch)
    {
        using var file = File.OpenRead(input);
        using var reader = new XzReader(file, "fuzz.xz");
        ArchiveFiles.CopyLimited(reader, Stream.Null, long.MaxValue, CancellationToken.None,
            budget: new UnpackBudget("fuzz.xz", file.Length, scratch));
    }

    /// <param name="read">Reads the input file (path, scratch folder); the archive extractor for <paramref name="format"/> when null.</param>
    /// <param name="repair">Changes the input file before it is read (checksums).</param>
    private void Fuzz(string format, List<byte[]> seeds, int mutateFrom = 0, Action<string, string>? read = null, Action<string>? repair = null)
    {
        var folder = fx.NewFolder();
        new FuzzHarness(fx, QuickIterations, 20261101).Files("archive-" + format, format, seeds,
            (seed, random) => () => Mutate(seed, random, mutateFrom), (input, _) =>
            {
                var scratch = Path.Combine(folder, "scratch-" + Guid.NewGuid().ToString("N")[..6]);
                Directory.CreateDirectory(scratch);
                try
                {
                    repair?.Invoke(input);
                    if (read is not null)
                        read(input, scratch);
                    else
                        new ArchiveExtractor().ExtractAsync(input, format, scratch, CancellationToken.None).GetAwaiter().GetResult();
                }
                finally
                {
                    ArchiveFiles.TryDeleteFolder(scratch);
                }
            });
    }

    /// <summary>One to four changes: flipped bits, overwritten runs (zeros, 0xFF, random), a cut end, a repeated slice.</summary>
    private static byte[] Mutate(byte[] seed, Random random, int from)
    {
        var bytes = (byte[])seed.Clone();
        for (var n = random.Next(1, 5); n > 0; n--)
        {
            var at = from + random.Next(Math.Max(1, bytes.Length - from));
            at = Math.Min(at, bytes.Length - 1);
            switch (random.Next(5))
            {
                case 0:
                    bytes[at] ^= (byte)(1 << random.Next(8));
                    break;
                case 1:
                    {
                        var value = random.Next(3) switch { 0 => (byte)0, 1 => (byte)0xFF, _ => (byte)random.Next(256) };
                        for (var i = at; i < Math.Min(bytes.Length, at + random.Next(1, 9)); i++)
                            bytes[i] = value;
                        break;
                    }
                case 2:
                    bytes = bytes[..Math.Max(1, at)];
                    break;
                case 3:
                    {
                        var length = Math.Min(bytes.Length - at, random.Next(1, 64));
                        bytes = [.. bytes[..at], .. bytes.AsSpan(at, length), .. bytes[at..]];
                        break;
                    }
                default:
                    for (var i = at; i < Math.Min(bytes.Length, at + 4); i++)
                        bytes[i] = (byte)random.Next(256);
                    break;
            }
        }
        return bytes;
    }
}
