// Small camera RAW containers for the EXIF tests, built in code: TIFF data with any directories, byte order and number,
// and around it a JPEG, a RAF, an X3F, an MRW and a CR3. They hold the structure a reader of the EXIF walks through and
// no picture, so LibRaw can't decode them; the layouts are those of the formats' public descriptions.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Tests;

/// <summary>A TIFF directory being built.</summary>
internal sealed class RawDirectory
{
    public List<(ushort Tag, ushort Type, uint Count, Func<bool, byte[]> Data)> Values { get; } = [];

    public List<(ushort Tag, RawDirectory[] To)> Pointers { get; } = [];

    /// <summary>The next directory of the chain.</summary>
    public RawDirectory? Next { get; set; }

    public RawDirectory Text(ushort tag, string text, ushort type = 2) => Bytes(tag, type, Encoding.UTF8.GetBytes(text + "\0"));

    public RawDirectory Bytes(ushort tag, ushort type, byte[] bytes) => Ordered(tag, type, _ => bytes);

    /// <summary>Bytes whose content depends on the file's byte order (true: big-endian).</summary>
    public RawDirectory Ordered(ushort tag, ushort type, Func<bool, byte[]> bytes)
    {
        Values.Add((tag, type, (uint)bytes(false).Length, bytes));
        return this;
    }

    public RawDirectory Short(ushort tag, params ushort[] values)
    {
        Values.Add((tag, 3, (uint)values.Length, big => [.. values.SelectMany(v => RawContainers.U16(v, big))]));
        return this;
    }

    public RawDirectory Long(ushort tag, params uint[] values) => Longs(tag, 4, (uint)values.Length, values);

    public RawDirectory Rational(ushort tag, params uint[] overUnder) => Longs(tag, 5, (uint)overUnder.Length / 2, overUnder);

    public RawDirectory SignedRational(ushort tag, params int[] overUnder) =>
        Longs(tag, 10, (uint)overUnder.Length / 2, [.. overUnder.Select(v => (uint)v)]);

    private RawDirectory Longs(ushort tag, ushort type, uint count, uint[] values)
    {
        Values.Add((tag, type, count, big => [.. values.SelectMany(v => RawContainers.U32(v, big))]));
        return this;
    }

    public RawDirectory To(ushort tag, params RawDirectory[] directories)
    {
        Pointers.Add((tag, directories));
        return this;
    }
}

internal static class RawContainers
{
    public const string BodySerial = "BODY-0815";

    /// <summary>What must never reach a converted picture: written where only the RAW keeps it.</summary>
    public const string Secret = "SECRET-4711";

    public static byte[] U16(ushort value, bool big)
    {
        var bytes = new byte[2];
        if (big)
            BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
        else
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
        return bytes;
    }

    public static byte[] U32(uint value, bool big)
    {
        var bytes = new byte[4];
        if (big)
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        else
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
    }

    // ───────────────────────── TIFF ─────────────────────────

    /// <summary>
    /// TIFF data with <paramref name="first"/> and what it points to. A directory is written once however often it is
    /// pointed to, so chains can loop.
    /// </summary>
    public static byte[] Tiff(RawDirectory first, bool big = false, ushort magic = 42)
    {
        var order = new List<RawDirectory>();
        var places = new Dictionary<RawDirectory, uint>();
        var end = 8u;
        var waiting = new Queue<RawDirectory>([first]);
        while (waiting.TryDequeue(out var directory))
        {
            if (!places.TryAdd(directory, end))
                continue;
            order.Add(directory);
            end += Size(directory);
            foreach (var to in directory.Pointers.SelectMany(p => p.To))
                waiting.Enqueue(to);
            if (directory.Next is { } next)
                waiting.Enqueue(next);
        }

        using var stream = new MemoryStream();
        stream.Write(big ? "MM"u8 : "II"u8);
        stream.Write(U16(magic, big));
        stream.Write(U32(8, big));
        foreach (var directory in order)
        {
            var entries = directory.Values.Select(v => (v.Tag, v.Type, v.Count, Data: v.Data(big)))
                .Concat(directory.Pointers.Select(p => (p.Tag, Type: (ushort)4, Count: (uint)p.To.Length,
                    Data: (byte[])[.. p.To.SelectMany(to => U32(places[to], big))])))
                .OrderBy(e => e.Tag).ToList();
            stream.Write(U16((ushort)entries.Count, big));
            var at = (uint)stream.Position + (uint)entries.Count * 12 + 4;
            using var values = new MemoryStream();
            foreach (var (tag, type, count, data) in entries)
            {
                stream.Write(U16(tag, big));
                stream.Write(U16(type, big));
                stream.Write(U32(count, big));
                if (data.Length <= 4)
                {
                    stream.Write([.. data, .. new byte[4 - data.Length]]);
                    continue;
                }
                stream.Write(U32(at + (uint)values.Position, big));
                values.Write(data);
                if (data.Length % 2 == 1)
                    values.WriteByte(0);
            }
            stream.Write(U32(directory.Next is { } next ? places[next] : 0, big));
            stream.Write(values.ToArray());
        }
        return stream.ToArray();
    }

    private static uint Size(RawDirectory directory)
    {
        var sizes = directory.Values.Select(v => v.Data(false).Length).Concat(directory.Pointers.Select(p => p.To.Length * 4)).ToList();
        return (uint)(2 + sizes.Count * 12 + 4 + sizes.Sum(s => s > 4 ? (s + 1) & ~1 : 0));
    }

    // ───────────────────────── The camera's fields ─────────────────────────

    /// <summary>
    /// The first directory: the camera, and what is the RAW's own (its size, resolution, XMP, a serial number of the DNG
    /// kind), which stays out of the picture.
    /// </summary>
    public static RawDirectory Image(string make = "Filee") => new RawDirectory()
        .Long(256, 6000).Long(257, 4000).Short(258, 14)
        .Text(271, make).Text(272, "Test Camera")
        .Short(274, 6) // the camera was turned
        .Rational(282, 300, 1).Rational(283, 300, 1).Short(296, 2)
        .Text(306, "2026:05:06 07:08:10")
        // A camera fills a name up with spaces and leaves old memory behind the NUL.
        .Bytes(315, 2, Encoding.ASCII.GetBytes($"Kim Test   \0{Secret}\0"))
        .Bytes(33432, 2, "Kim\0Editor\0"u8.ToArray())
        .Text(700, $"<x>{Secret}</x>", type: 1)
        .Rational(42240, 22, 10)
        .Text(50735, Secret); // the DNG's camera serial number

    /// <summary>The EXIF directory, with the maker note <paramref name="note"/>.</summary>
    public static RawDirectory Photo(ushort colorSpace = 1, string? interop = null, Func<bool, byte[]>? note = null)
    {
        var photo = new RawDirectory()
            .Rational(33434, 10, 13).Rational(33437, 63, 10).Short(34855, 100)
            .Bytes(36864, 7, "0232"u8.ToArray())
            .Text(36867, "2026:05:06 07:08:09")
            .Bytes(37121, 7, [1, 2, 3, 0]) // ComponentsConfiguration
            .Rational(37122, 4, 1) // CompressedBitsPerPixel
            .SignedRational(37380, -1, 3)
            .Rational(37386, 85, 1)
            .Ordered(37500, 7, note ?? (_ => Encoding.ASCII.GetBytes($"Maker {Secret} place and serial number\0")))
            .Ordered(37510, 7, big => [.. "UNICODE\0"u8, .. (big ? Encoding.BigEndianUnicode : Encoding.Unicode).GetBytes("안녕")])
            .Short(40961, colorSpace)
            .Long(40962, 6000).Long(40963, 4000)
            .Text(42033, BodySerial)
            .Rational(42034, 85, 1, 85, 1, 18, 10, 0, 0)
            .Text(42036, "Filee 85mm F1.8")
            .Rational(42240, 22, 10)
            .Text(65000, Secret); // a tag no standard knows
        if (interop is not null)
            photo.To(40965, new RawDirectory().Text(1, interop));
        return photo;
    }

    public static RawDirectory Gps() => new RawDirectory()
        .Bytes(0, 1, [2, 3, 0, 0])
        .Text(1, "N").Rational(2, 45, 1, 30, 1, 0, 1)
        .Text(3, "W").Rational(4, 73, 1, 34, 1, 0, 1)
        .Text(999, Secret);

    /// <summary>The whole camera: the first directory with the EXIF and GPS ones, and a thumbnail directory behind it.</summary>
    public static RawDirectory Camera(RawDirectory? photo = null, bool gps = true, string make = "Filee")
    {
        var image = Image(make).To(34665, photo ?? Photo());
        if (gps)
            image.To(34853, Gps());
        image.Next = new RawDirectory().Text(270, Secret).Short(259, 6).Long(513, 8).Long(514, 4);
        return image;
    }

    // ───────────────────────── Maker notes ─────────────────────────

    /// <summary>A directory of one SHORT, as a maker note keeps its colour space, and a secret behind it.</summary>
    private static byte[] NoteDirectory(ushort tag, ushort value, bool big) =>
        [.. U16(1, big), .. U16(tag, big), .. U16(3, big), .. U32(1, big), .. U16(value, big), 0, 0, .. U32(0, big), .. Encoding.ASCII.GetBytes(Secret)];

    public static Func<bool, byte[]> CanonNote(ushort value) => big => NoteDirectory(0xB4, value, big);

    /// <summary>TIFF data of its own, in its own byte order.</summary>
    public static Func<bool, byte[]> NikonNote(ushort value, bool big) =>
        _ => [.. "Nikon\0"u8, 2, 0x10, 0, 0, .. big ? "MM"u8 : "II"u8, .. U16(42, big), .. U32(8, big), .. NoteDirectory(0x1E, value, big)];

    /// <summary>"AOC" and spaces (the file's order), or "PENTAX " and an order of its own.</summary>
    public static Func<bool, byte[]> PentaxNote(ushort value, bool? own = null) => big => own is { } order
        ? [.. "PENTAX \0"u8, .. order ? "MM"u8 : "II"u8, .. NoteDirectory(0x37, value, order)]
        : [.. "AOC\0  "u8, .. NoteDirectory(0x37, value, big)];

    // ───────────────────────── Containers ─────────────────────────

    /// <summary>A JPEG's head: JFIF, a comment, the EXIF, then a start of scan.</summary>
    public static byte[] Jpeg(byte[] exif) =>
    [
        0xFF, 0xD8,
        0xFF, 0xE0, 0, 16, .. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0,
        0xFF, 0xFE, 0, 6, .. "note"u8,
        0xFF, 0xFF, 0xE1, .. U16((ushort)(exif.Length + 8), true), .. "Exif\0\0"u8, .. exif,
        0xFF, 0xDA, 0, 2, 1, 2, 3, 4, 0xFF, 0xD9,
    ];

    /// <summary>A Fujifilm RAF: the JPEG's place at 84.</summary>
    public static byte[] Raf(byte[] jpeg) =>
    [
        .. "FUJIFILMCCD-RAW "u8, .. "0201"u8, .. "FF389501"u8, .. new byte[32], .. "0100"u8, .. new byte[20],
        .. U32(148, true), .. U32((uint)jpeg.Length, true), .. new byte[56], .. jpeg, .. new byte[64],
    ];

    /// <summary>A Minolta MRW: two blocks, the second the TIFF data.</summary>
    public static byte[] Mrw(byte[] tiff)
    {
        byte[] blocks = [.. "\0PRD"u8, .. U32(24, true), .. new byte[24], .. "\0TTW"u8, .. U32((uint)tiff.Length, true), .. tiff];
        return [.. "\0MRM"u8, .. U32((uint)blocks.Length, true), .. blocks, .. new byte[64]];
    }

    /// <summary>A Sigma X3F: properties, an uncompressed preview and a JPEG one, the directory, its place.</summary>
    public static byte[] X3f(byte[] jpeg)
    {
        (string Name, byte[] Data)[] parts =
        [
            ("PROP", [.. "SECp"u8, .. new byte[20]]),
            ("IMAG", Section(3, new byte[12])),
            ("IMA2", Section(18, jpeg)),
        ];
        using var file = new MemoryStream();
        file.Write([.. "FOVb"u8, .. U32(0x00020002, false), .. new byte[224]]);
        var entries = new List<byte>();
        foreach (var (name, data) in parts)
        {
            entries.AddRange([.. U32((uint)file.Position, false), .. U32((uint)data.Length, false), .. Encoding.ASCII.GetBytes(name)]);
            file.Write([.. data, .. new byte[(4 - data.Length % 4) % 4]]);
        }
        var directory = (uint)file.Position;
        file.Write([.. "SECd"u8, .. U32(0x00020000, false), .. U32((uint)parts.Length, false), .. entries, .. U32(directory, false)]);
        return file.ToArray();

        static byte[] Section(uint format, byte[] data) =>
            [.. "SECi"u8, .. U32(0x00020000, false), .. U32(2, false), .. U32(format, false), .. U32(60, false), .. U32(40, false), .. U32(0, false), .. data];
    }

    private static readonly byte[] CanonId = Convert.FromHexString("85C0B687820F11E08111F4CE462B6A48");

    public static byte[] Box(string name, params byte[][] content)
    {
        var data = content.SelectMany(c => c).ToArray();
        return [.. U32((uint)data.Length + 8, true), .. Encoding.ASCII.GetBytes(name), .. data];
    }

    /// <summary>A Canon CR3: each directory TIFF data of its own, in Canon's box, behind another uuid box.</summary>
    public static byte[] Cr3(RawDirectory image, RawDirectory photo, RawDirectory? note, RawDirectory? gps)
    {
        var canon = new List<byte[]> { CanonId, Box("CNCV", "CanonCR3"u8.ToArray()), Box("CMT1", Tiff(image)), Box("CMT2", Tiff(photo)) };
        if (note is not null)
            canon.Add(Box("CMT3", Tiff(note)));
        if (gps is not null)
            canon.Add(Box("CMT4", Tiff(gps)));
        // The picture data has a 64-bit size, as in a large file.
        byte[] data = [.. U32(1, true), .. "mdat"u8, .. U32(0, true), .. U32(16 + 32, true), .. new byte[32]];
        return [.. Box("ftyp", "crx \0\0\0\u0001crx isom"u8.ToArray()),
            .. Box("moov", Box("uuid", new byte[16], Encoding.ASCII.GetBytes(Secret)), Box("uuid", [.. canon]), Box("mvhd", new byte[8])), .. data];
    }

    /// <summary>The containers with the same camera in each, by name.</summary>
    public static readonly string[] Names = ["dng", "nef", "orf", "orf-s", "orf-mm", "rw2", "rw2-jpeg", "raf", "x3f", "mrw", "cr3"];

    public static byte[] Named(string name) => name switch
    {
        "dng" => Tiff(Camera()),
        "nef" => Tiff(Camera(), big: true),
        "orf" => Tiff(Camera(), magic: 0x4F52), // "IIRO"
        "orf-s" => Tiff(Camera(), magic: 0x5352), // "IIRS"
        "orf-mm" => Tiff(Camera(), big: true, magic: 0x4F52), // "MMOR"
        "rw2" => Tiff(Camera().Short(9, 4), magic: 0x55), // 9: the sensor's pattern, a number
        // The first directory has the camera and its JPEG only; the EXIF is the JPEG's.
        "rw2-jpeg" => Tiff(Image().Short(9, 4).Bytes(0x2E, 7, Jpeg(Tiff(Camera()))), magic: 0x55),
        "raf" => Raf(Jpeg(Tiff(Camera()))),
        "x3f" => X3f(Jpeg(Tiff(Camera()))),
        "mrw" => Mrw(Tiff(Camera(), big: true)),
        "cr3" => Cr3(Image("Canon"), Photo(), new RawDirectory().Short(0xB4, 1).Text(0x95, Secret), Gps()),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };
}
