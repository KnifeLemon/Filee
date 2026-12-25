// Filee's own TAR reader (Archives/TarArchiveReader): the header kinds (V7, ustar with its prefix, GNU long names and
// binary numbers, PAX records), sparse files in GNU tar's four forms, built here and written by a real GNU tar where the
// PC has one, and damaged or hostile headers and maps.

using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Archives;
using static Filee.Engines.Tests.ArchiveBuilders;

namespace Filee.Engines.Tests;

public class TarArchiveReaderTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTime Written = new(2020, 2, 29, 12, 34, 56, DateTimeKind.Utc);

    /// <summary>A header block; <paramref name="more"/> writes the fields of its kind before the checksum.</summary>
    private static byte[] Header(string name, long size, char type = '0', string magic = "ustar\000", string link = "", Action<byte[]>? more = null)
    {
        var header = new byte[512];
        Encoding.UTF8.GetBytes(name).CopyTo(header, 0);
        Octal(header, 100, 8, 0x1A4);
        Octal(header, 124, 12, size);
        Octal(header, 136, 12, new DateTimeOffset(Written).ToUnixTimeSeconds());
        header[156] = type == '\0' ? (byte)0 : (byte)type;
        Encoding.UTF8.GetBytes(link).CopyTo(header, 157);
        Encoding.ASCII.GetBytes(magic).CopyTo(header, 257);
        more?.Invoke(header);
        header.AsSpan(148, 8).Fill((byte)' ');
        var sum = header.Sum(b => (int)b);
        Encoding.ASCII.GetBytes(Convert.ToString(sum, 8).PadLeft(6, '0') + "\0 ").CopyTo(header, 148);
        return header;
    }

    private static void Octal(byte[] header, int at, int width, long value) =>
        Encoding.ASCII.GetBytes(Convert.ToString(value, 8).PadLeft(width - 1, '0')).CopyTo(header, at);

    private static byte[] Padded(byte[] data) => [.. data, .. new byte[(512 - data.Length % 512) % 512]];

    private static byte[] Entry(string name, byte[] data, char type = '0', string magic = "ustar\000", Action<byte[]>? more = null) =>
        [.. Header(name, data.Length, type, magic, more: more), .. Padded(data)];

    /// <summary>A PAX extended header with <paramref name="records"/>, each "key=value".</summary>
    private static byte[] Pax(params string[] records)
    {
        var data = new StringBuilder();
        foreach (var record in records)
        {
            var length = Encoding.UTF8.GetByteCount(record) + 2;
            var digits = length.ToString(CultureInfo.InvariantCulture).Length;
            if ((length + digits).ToString(CultureInfo.InvariantCulture).Length > digits)
                digits++;
            data.Append(CultureInfo.InvariantCulture, $"{length + digits} {record}\n");
        }
        return Entry("./PaxHeaders/x", Encoding.UTF8.GetBytes(data.ToString()), 'x');
    }

    private static byte[] Tar(params byte[][] parts) => [.. parts.SelectMany(p => p), .. new byte[1024]];

    private string Write(byte[] tar)
    {
        var path = Path.Combine(fx.NewFolder(), "test.tar");
        File.WriteAllBytes(path, tar);
        return path;
    }

    private string Unpack(byte[] tar)
    {
        var folder = Path.Combine(fx.NewFolder(), "out");
        Directory.CreateDirectory(folder);
        TarArchiveReader.Extract(Write(tar), folder, Ct);
        return folder;
    }

    private string Refused(byte[] tar) => Assert.Throws<InvalidDataException>(() => Unpack(tar)).Message;

    // ───────── Header kinds ─────────

    [Fact]
    public void Every_kind_of_header_gives_its_name_and_time()
    {
        var text = Words(700);
        var folder = Unpack(Tar(
            Header("v7/", 0, '\0', magic: ""),
            Entry("v7/old.txt", text, '\0', magic: ""),
            Entry("name.txt", text, more: h => "ustar/prefix"u8.CopyTo(h.AsSpan(345))),
            Entry("././@LongLink", [.. Encoding.UTF8.GetBytes(new string('긴', 60) + "/long.txt"), 0], 'L', "ustar  "),
            Entry("cut", text, magic: "ustar  "),
            Pax("path=pax/이름.txt", "mtime=1577836799.5", "comment=nothing"),
            Entry("short", text),
            Entry("binary.txt", text, magic: "ustar  ", more: h =>
            {
                h.AsSpan(124, 12).Clear();
                h[124] = 0x80;
                BinaryPrimitives.WriteInt64BigEndian(h.AsSpan(128), text.Length);
                h.AsSpan(136, 12).Fill(0xFF); // one second before 1970
            }),
            // A hard link that states the size of its file, as old tars wrote it: no data follows.
            Header("copy.txt", 700, '1', link: "binary.txt"),
            Header("link", 0, '2', link: "/etc/passwd"),
            Entry("contiguous.bin", text, '7'),
            Entry("volume", [], 'V', "ustar  ")));

        string[] names = ["v7/old.txt", "ustar/prefix/name.txt", new string('긴', 60) + "/long.txt", "pax/이름.txt", "binary.txt", "copy.txt", "contiguous.bin"];
        Assert.Equal(names.Order(StringComparer.Ordinal), Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
        foreach (var name in names)
            Assert.Equal(text, File.ReadAllBytes(Path.Combine(folder, name)));
        Assert.Equal(Written, File.GetLastWriteTimeUtc(Path.Combine(folder, "v7/old.txt")));
        Assert.Equal(new DateTime(2019, 12, 31, 23, 59, 59, 500, DateTimeKind.Utc), File.GetLastWriteTimeUtc(Path.Combine(folder, "pax/이름.txt")));
        Assert.Equal(DateTime.UnixEpoch.AddSeconds(-1), File.GetLastWriteTimeUtc(Path.Combine(folder, "binary.txt")));
    }

    [Fact]
    public void The_end_may_be_missing_but_not_the_data()
    {
        var text = Words(700);
        var entry = Entry("a.txt", text);
        Assert.Equal(text, File.ReadAllBytes(Path.Combine(Unpack(entry), "a.txt")));                       // no blocks of zeros
        Assert.Equal(text, File.ReadAllBytes(Path.Combine(Unpack(entry[..(512 + 700)]), "a.txt")));        // nor padding
        Assert.Contains("ends too early", Refused(entry[..(512 + 699)]));
        Assert.Contains("ends too early", Refused([.. entry, .. entry[..300]]));
        Assert.Contains("checksum", Refused([.. entry, .. Words(512)]));
        Assert.Contains("not a valid archive", Refused(Words(2_000)));
        Assert.Contains("not a valid archive", Refused([]));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Unpack(new byte[10_240]))); // what tar writes for no files
    }

    [Fact]
    public void Damaged_and_hostile_headers_are_refused()
    {
        Assert.Contains("extended header can't be read", Refused(Tar(Entry("x", "99 path=a\n"u8.ToArray(), 'x'), Entry("a", []))));
        Assert.Contains("extended header can't be read", Refused(Tar(Entry("x", "10 path=ab"u8.ToArray(), 'x'), Entry("a", []))));
        Assert.Contains("number in an extended header", Refused(Tar(Pax("size=-5"), Entry("a", []))));
        Assert.Contains("ends too early", Refused(Tar(Pax("size=9223372036854775807"), Entry("a", []))));
        Assert.Contains("larger than 8 MB", Refused(Tar(Header("x", 1L << 32, 'x'))));
        Assert.Contains("larger than 8 MB", Refused(Tar(Header("g", 1L << 32, 'g'))));
        Assert.Contains("name", Refused(Tar(Header("L", 1L << 32, 'L', "ustar  "))));
        Assert.Contains("ends too early", Refused(Tar(Header("a", 1L << 32))));
        Assert.Contains("ends too early", Refused(Tar(Header("a", 0, more: h => h.AsSpan(124, 12).Fill(0xFF))))); // -1
        Assert.Contains("entry an extended header describes is missing", Refused(Tar(Pax("path=a"))));
        Assert.Contains("multi-volume", Assert.Throws<NotSupportedException>(() => Unpack(Tar(Header("a", 0, 'M', "ustar  ")))).Message);
        // A time out of range is left out, not an error.
        Unpack(Tar(Pax("mtime=99999999999999999999999"), Entry("a", []), Pax("mtime=253402300799"), Entry("b", []), Pax("mtime=soon"), Entry("c", [])));
    }

    // ───────── Sparse files ─────────

    /// <summary>A file of <paramref name="size"/> bytes with a piece of data every 20,000 bytes, and its pieces.</summary>
    internal static (byte[] Whole, List<(int Offset, int Length)> Pieces) Holes(int size, int seed)
    {
        var whole = new byte[size];
        var pieces = new List<(int, int)>();
        for (var at = seed % 2 * 512; at < size; at += 20_000)
        {
            var piece = Noise(Math.Min(700 + at % 1000, size - at), seed + at);
            piece.CopyTo(whole, at);
            pieces.Add((at, piece.Length));
        }
        return (whole, pieces);
    }

    internal static byte[] Sparse(string form, string name, byte[] whole, List<(int Offset, int Length)> pieces, long? realSize = null)
    {
        var data = pieces.SelectMany(p => whole.AsSpan(p.Offset, p.Length).ToArray()).ToArray();
        var size = realSize ?? whole.Length;
        // The empty piece at the end that GNU tar writes for a file that ends with a hole.
        var map = pieces.Select(p => ((long)p.Offset, (long)p.Length)).Append((size, 0L)).ToList();
        switch (form)
        {
            case "old":
                {
                    var blocks = new List<byte[]>();
                    for (var at = 4; at < map.Count; at += 21)
                    {
                        var block = new byte[512];
                        Table(block, 0, map.Skip(at).Take(21));
                        block[504] = at + 21 < map.Count ? (byte)1 : (byte)0;
                        blocks.Add(block);
                    }
                    return
                    [
                        .. Header(name, data.Length, 'S', "ustar  ", more: h =>
                        {
                            Table(h, 386, map.Take(4));
                            h[482] = map.Count > 4 ? (byte)1 : (byte)0;
                            Octal(h, 483, 12, size);
                        }),
                        .. blocks.SelectMany(b => b),
                        .. Padded(data),
                    ];
                }
            case "0.0":
                return
                [
                    .. Pax([$"GNU.sparse.size={size}", $"GNU.sparse.numblocks={map.Count}",
                        .. map.SelectMany(p => new[] { $"GNU.sparse.offset={p.Item1}", $"GNU.sparse.numbytes={p.Item2}" })]),
                    .. Entry(name, data),
                ];
            case "0.1":
                return
                [
                    .. Pax($"GNU.sparse.size={size}", $"GNU.sparse.numblocks={map.Count}", $"GNU.sparse.name={name}",
                        "GNU.sparse.map=" + string.Join(',', map.Select(p => $"{p.Item1},{p.Item2}"))),
                    .. Entry("GNUSparseFile.0/" + name, data),
                ];
            default:
                return
                [
                    .. Pax("GNU.sparse.major=1", "GNU.sparse.minor=0", $"GNU.sparse.name={name}", $"GNU.sparse.realsize={size}"),
                    .. Entry("GNUSparseFile.0/" + name,
                        [.. Padded(Encoding.ASCII.GetBytes($"{map.Count}\n" + string.Concat(map.Select(p => $"{p.Item1}\n{p.Item2}\n")))), .. data]),
                ];
        }

        static void Table(byte[] block, int at, IEnumerable<(long Offset, long Length)> pieces)
        {
            foreach (var (offset, length) in pieces)
            {
                Octal(block, at, 12, offset);
                Octal(block, at + 12, 12, length);
                at += 24;
            }
        }
    }

    [Theory]
    [InlineData("old")]
    [InlineData("0.0")]
    [InlineData("0.1")]
    [InlineData("1.0")]
    public void Sparse_files_get_their_holes_back(string form)
    {
        // 1, 4 (all in GNU's own header), 26 (past the first block after it) and many pieces, small files and large.
        var files = new[] { 15_000, 65_000, 512_001, 4_000_000 }.Select((size, i) => (Name: $"{size}.img", Data: Holes(size, i))).ToList();
        var parts = new List<byte[]>();
        foreach (var (name, data) in files)
        {
            parts.Add(Sparse(form, name, data.Whole, data.Pieces));
            parts.Add(Entry("after-" + name, Words(100)));
        }
        parts.Add(Sparse(form, "hole.img", new byte[300_000], []));
        parts.Add(Sparse(form, "empty.img", [], []));

        var folder = Unpack(Tar([.. parts]));
        foreach (var (name, data) in files)
        {
            Assert.Equal(data.Whole, File.ReadAllBytes(Path.Combine(folder, name)));
            Assert.Equal(Words(100), File.ReadAllBytes(Path.Combine(folder, "after-" + name)));
        }
        Assert.Equal(new byte[300_000], File.ReadAllBytes(Path.Combine(folder, "hole.img")));
        Assert.Empty(File.ReadAllBytes(Path.Combine(folder, "empty.img")));
        Assert.Equal(10, Directory.EnumerateFileSystemEntries(folder).Count());
    }

    [Theory]
    [InlineData("old")]
    [InlineData("0.0")]
    [InlineData("0.1")]
    [InlineData("1.0")]
    public void Maps_that_make_no_sense_are_refused(string form)
    {
        var whole = Noise(10_000, 1);
        Assert.Contains("map of a sparse file", Refused(Tar(Sparse(form, "a", whole, [(0, 600), (500, 600)]))));   // overlapping
        Assert.Contains("map of a sparse file", Refused(Tar(Sparse(form, "a", whole, [(2_000, 600), (0, 600)])))); // backwards
        Assert.Contains("map of a sparse file", Refused(Tar(Sparse(form, "a", whole, [(0, 600)], realSize: 500)))); // past the end
        // A few bytes that claim a file of 8 EB.
        Assert.NotEmpty(Refused(Tar(Sparse(form, "a", whole, [(0, 600)], realSize: form == "old" ? (1L << 33) - 1 : long.MaxValue))));
        // Cut in the map or the data.
        var tar = Sparse(form, "a", whole, [.. Enumerable.Range(0, 60).Select(i => (i * 100, 50))]);
        for (var length = 512; length < tar.Length - 512; length += 512)
            Assert.NotEmpty(Refused(tar[..(length + 100)]));
    }

    [Fact]
    public void Maps_with_odd_numbers_are_refused()
    {
        Assert.Contains("map of a sparse file", Refused(Tar(Pax("GNU.sparse.size=100", "GNU.sparse.map=0,5,10"), Entry("a", new byte[5]))));
        Assert.Contains("number in an extended header", Refused(Tar(Pax("GNU.sparse.size=100", "GNU.sparse.map=0,-5"), Entry("a", new byte[5]))));
        Assert.Contains("map of a sparse file", Refused(Tar(Pax("GNU.sparse.major=1", "GNU.sparse.minor=0", "GNU.sparse.realsize=100"), Entry("a", Padded("x\n"u8.ToArray())))));
        Assert.Contains("map of a sparse file", Refused(Tar(Pax("GNU.sparse.major=1", "GNU.sparse.minor=0", "GNU.sparse.realsize=100"), Entry("a", Padded("999999999999999999\n"u8.ToArray())))));
        Assert.Contains("PAX form 2.0", Assert.Throws<NotSupportedException>(() => Unpack(Tar(Pax("GNU.sparse.major=2"), Entry("a", [])))).Message);
    }

    /// <summary>A GNU tar on this PC (Linux has one, Git for Windows brings one), or null.</summary>
    private static string? GnuTar()
    {
        string[] candidates = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Git", "usr", "bin", "tar.exe")]
            : ["/usr/bin/tar", "/bin/tar", "/usr/local/bin/gtar", "/opt/homebrew/bin/gtar"];
        foreach (var candidate in candidates.Where(File.Exists))
        {
            using var process = Process.Start(new ProcessStartInfo(candidate, "--version") { RedirectStandardOutput = true })!;
            var version = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (version.Contains("GNU tar", StringComparison.Ordinal))
                return candidate;
        }
        return null;
    }

    [Theory]
    [InlineData("--format=oldgnu")]
    [InlineData("--format=pax --sparse-version=0.0")]
    [InlineData("--format=pax --sparse-version=0.1")]
    [InlineData("--format=pax --sparse-version=1.0")]
    [InlineData("--format=v7")]
    [InlineData("--format=ustar")]
    public async Task Archives_from_gnu_tar_unpack(string switches)
    {
        var tar = GnuTar();
        Assert.SkipUnless(tar is not null, "a GNU tar makes the archives this test reads");
        var dir = fx.NewFolder();
        var source = Directory.CreateDirectory(Path.Combine(dir, "tree", "sub")).FullName;
        File.WriteAllBytes(Path.Combine(source, "disk.img"), Holes(3_000_000, 4).Whole);
        // Holes tar leaves out are blocks of zeros; these are longer.
        var gaps = new byte[2_000_000];
        for (var i = 0; i < 12; i++)
            Noise(5_000, i).CopyTo(gaps, i * 150_000);
        File.WriteAllBytes(Path.Combine(source, "gaps.img"), gaps);
        File.WriteAllBytes(Path.Combine(source, "zeros.img"), new byte[1_000_000]);
        File.WriteAllBytes(Path.Combine(source, "text.txt"), Words(5_000));
        File.WriteAllBytes(Path.Combine(source, "empty.txt"), []);

        var start = new ProcessStartInfo(tar!) { WorkingDirectory = dir, RedirectStandardError = true };
        var holes = !switches.EndsWith("v7") && !switches.EndsWith("ustar"); // those have no way to leave them out
        foreach (var argument in (string[])[.. holes ? ["-S"] : Array.Empty<string>(), .. switches.Split(' '), "-cf", "test.tar", "tree"])
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var errors = await process.StandardError.ReadToEndAsync(Ct);
        await process.WaitForExitAsync(Ct);
        Assert.True(process.ExitCode == 0, errors);
        if (holes)
            Assert.SkipWhen(new FileInfo(Path.Combine(dir, "test.tar")).Length > 4_000_000, "this file system keeps no holes");

        var target = Directory.CreateDirectory(Path.Combine(dir, "out")).FullName;
        await new ArchiveExtractor().ExtractAsync(Path.Combine(dir, "test.tar"), "tar", target, Ct);
        var unpacked = Directory.EnumerateDirectories(target, "tree", SearchOption.AllDirectories).Single();
        Assert.Equal(Snapshot(Path.Combine(dir, "tree")), Snapshot(unpacked));
    }
}
