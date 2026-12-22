// Pictures with a place and other metadata in every block Filee cleans itself, built in code: EXIF (TIFF directories with
// a GPS directory, a maker note and a thumbnail), XMP, extended XMP, IPTC in Photoshop resources, a colour profile, in
// JPEG, PNG, WebP, GIF and HEIF. What says the place holds Secret (or the GPS numbers), what must stay holds Kept, so a
// test can look for them in the bytes, whatever reads the file.

using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ImageMagick;

namespace Filee.Engines.Tests;

internal static class PlacedPictures
{
    /// <summary>In every text that says the place.</summary>
    public const string Secret = "Nowhereville";

    /// <summary>In texts beside it that Remove location keeps.</summary>
    public const string Kept = "Keepsake";

    /// <summary>The latitude's degrees: a number found nowhere else in the files.</summary>
    public const uint Degrees = 0x5EC2E7A1;

    // ───────── EXIF ─────────

    /// <summary>One field of a directory: numbers are in the block's byte order.</summary>
    internal sealed record Field(ushort Tag, ushort Type, byte[] Data, uint Count)
    {
        /// <summary>A directory of its own the field points at.</summary>
        public Field[]? Directory { get; init; }
    }

    internal static Field Ascii(ushort tag, string text) => new(tag, 2, Encoding.ASCII.GetBytes(text + "\0"), (uint)text.Length + 1);

    internal static Field Bytes(ushort tag, byte[] data, ushort type = 7) => new(tag, type, data, (uint)data.Length);

    internal static Field Pointer(ushort tag, params Field[] directory) => new(tag, 4, [], 1) { Directory = directory };

    internal static Field Shorts(bool big, ushort tag, params ushort[] values) => new(tag, 3, [.. values.SelectMany(v => U16(v, big))], (uint)values.Length);

    internal static Field Longs(bool big, ushort tag, params uint[] values) => new(tag, 4, [.. values.SelectMany(v => U32(v, big))], (uint)values.Length);

    internal static Field Rationals(bool big, ushort tag, params uint[] values) => new(tag, 5, [.. values.SelectMany(v => U32(v, big))], (uint)values.Length / 2);

    internal static byte[] U16(ushort value, bool big) => big ? [(byte)(value >> 8), (byte)value] : [(byte)value, (byte)(value >> 8)];

    internal static byte[] U32(uint value, bool big)
    {
        byte[] bytes = [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
        return big ? bytes : [.. bytes.Reverse()];
    }

    /// <summary>A TIFF header and its chain of directories, each followed by its values.</summary>
    internal static byte[] Tiff(bool big, params Field[][] chain)
    {
        using var file = new MemoryStream();
        file.Write(big ? "MM\0*"u8 : "II*\0"u8);
        file.Write(U32(8, big));
        for (var i = 0; i < chain.Length; i++)
        {
            var (link, _) = Write(chain[i]);
            if (i + 1 < chain.Length)
            {
                var next = (uint)file.Length;
                file.Position = link;
                file.Write(U32(next, big));
                file.Position = file.Length;
            }
        }
        return file.ToArray();

        (long Link, uint At) Write(Field[] fields)
        {
            var at = file.Length;
            file.Position = at;
            file.Write(U16((ushort)fields.Length, big));
            file.Write(new byte[fields.Length * 12 + 4]);
            for (var i = 0; i < fields.Length; i++)
            {
                var field = fields[i];
                var data = field.Data;
                if (field.Directory is { } directory)
                {
                    data = U32(Write(directory).At, big);
                }
                else if (data.Length > 4)
                {
                    if (file.Length % 2 != 0)
                        file.WriteByte(0);
                    var value = (uint)file.Length;
                    file.Position = value;
                    file.Write(data);
                    data = U32(value, big);
                }
                file.Position = at + 2 + i * 12;
                file.Write(U16(field.Tag, big));
                file.Write(U16(field.Type, big));
                file.Write(U32(field.Count, big));
                file.Write(data);
                file.Position = file.Length;
            }
            return (at + 2 + fields.Length * 12, (uint)at);
        }
    }

    internal static Field[] Gps(bool big) =>
    [
        Bytes(0, [2, 3, 0, 0], 1),
        Ascii(1, "N"),
        Rationals(big, 2, Degrees, 1, 30, 1, 612, 100),
        Ascii(3, "W"),
        Rationals(big, 4, Degrees, 1, 34, 1, 228, 100),
        Bytes(28, Encoding.ASCII.GetBytes("ASCII\0\0\0" + Secret)),
    ];

    /// <summary>A phone's EXIF: the camera, the orientation, the exposure, a maker note, the place, a thumbnail.</summary>
    internal static byte[] Exif(bool big = false, bool place = true, ushort orientation = 6)
    {
        List<Field> photo = [Ascii(0x9003, "2026:08:12 18:42:10"), Bytes(0x927C, Encoding.ASCII.GetBytes("MakerNote " + Kept)), Longs(big, 0xA002, 64)];
        if (place)
            photo.Add(Shorts(big, 0xA214, 12345, 23456));
        List<Field> image = [Ascii(0x010F, "Apple " + Kept), Ascii(0x0110, "Phone"), Shorts(big, 0x0112, orientation), Ascii(0x0131, "26.6"), Pointer(0x8769, [.. photo])];
        if (place)
            image.Add(Pointer(0x8825, Gps(big)));
        var thumbnail = Encoding.ASCII.GetBytes("thumbnail " + Kept);
        // The thumbnail right after its directory: its place is known once the block is built.
        var block = Tiff(big, [.. image], [Ascii(0x010E, "Small"), Longs(big, 0x0201, 0), Longs(big, 0x0202, (uint)thumbnail.Length)]);
        var entry = U32(0x02010004, true);
        var at = block.AsSpan().LastIndexOf(big ? entry : [1, 2, 4, 0]);
        U32((uint)block.Length, big).CopyTo(block, at + 8);
        return [.. block, .. thumbnail];
    }

    // ───────── XMP ─────────

    private const string Namespaces = """
        xmlns:exif="http://ns.adobe.com/exif/1.0/" xmlns:photoshop="http://ns.adobe.com/photoshop/1.0/" xmlns:dc="http://purl.org/dc/elements/1.1/"
        xmlns:Iptc4xmpCore="http://iptc.org/std/Iptc4xmpCore/1.0/xmlns/" xmlns:Iptc4xmpExt="http://iptc.org/std/Iptc4xmpExt/2008-02-29/"
        xmlns:drone-dji="http://www.dji.com/drone-dji/1.0/" xmlns:geo="http://www.w3.org/2003/01/geo/wgs84_pos#" xmlns:tiff="http://ns.adobe.com/tiff/1.0/"
        xmlns:xmpDM="http://ns.adobe.com/xmp/1.0/DynamicMedia/" xmlns:xmpNote="http://ns.adobe.com/xmp/note/"
        """;

    /// <summary>A packet that says the place as attributes, elements, lists and structures, and other things beside it.</summary>
    internal static string Xmp(bool place = true, string more = "", int padding = 100, int? orientation = null)
    {
        var attributes = place
            ? $"""exif:GPSLatitude="45,30.10N {Secret}" exif:GPSLatitudeRef="N" photoshop:City="{Secret}" photoshop:State='{Secret}' drone-dji:GpsLatitude="{Secret}" drone-dji:AbsoluteAltitude="+{Secret}" """
            : "";
        var elements = place
            ? $"""
              <photoshop:Country>{Secret}</photoshop:Country><Iptc4xmpCore:CountryCode>{Secret}</Iptc4xmpCore:CountryCode><Iptc4xmpCore:Location>{Secret}</Iptc4xmpCore:Location>
              <Iptc4xmpExt:LocationCreated rdf:parseType="Resource"><Iptc4xmpExt:City>{Secret}</Iptc4xmpExt:City></Iptc4xmpExt:LocationCreated>
              <Iptc4xmpExt:LocationShown><rdf:Bag><rdf:li rdf:parseType="Resource"><Iptc4xmpExt:Sublocation>{Secret}</Iptc4xmpExt:Sublocation></rdf:li></rdf:Bag></Iptc4xmpExt:LocationShown>
              <xmpDM:shotLocation>{Secret}</xmpDM:shotLocation><geo:lat>{Secret}</geo:lat><geo:long>{Secret}</geo:long>
              """
            : "";
        var turned = orientation is { } value ? string.Create(CultureInfo.InvariantCulture, $"tiff:Orientation=\"{value}\" ") : "";
        return $"""
            <?xpacket begin="{'\uFEFF'}" id="W5M0MpCehiHzreSzNTczkc9d"?><x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" {Namespaces} {turned}{attributes}exif:ExposureTime="1/60">{elements}
            <dc:title><rdf:Alt><rdf:li xml:lang="x-default">{Kept} &amp; é 한국어</rdf:li></rdf:Alt></dc:title>
            <Iptc4xmpCore:CreatorContactInfo rdf:parseType="Resource"><Iptc4xmpCore:CiAdrCity>{Kept} town</Iptc4xmpCore:CiAdrCity></Iptc4xmpCore:CreatorContactInfo>
            {more}</rdf:Description></rdf:RDF></x:xmpmeta>{new string(' ', padding)}<?xpacket end="w"?>
            """;
    }

    internal static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    // ───────── IPTC ─────────

    internal static byte[] Dataset(byte number, string text) => [0x1C, 2, number, (byte)(text.Length >> 8), (byte)text.Length, .. Encoding.Latin1.GetBytes(text)];

    internal static byte[] Iptc(bool place = true) =>
    [
        0x1C, 1, 90, 0, 3, 0x1B, (byte)'%', (byte)'G', // UTF-8
        .. Dataset(25, Kept),
        .. place ? [.. Dataset(26, Secret), .. Dataset(27, Secret), .. Dataset(90, Secret), .. Dataset(92, Secret), .. Dataset(95, Secret), .. Dataset(100, "NWH"), .. Dataset(101, Secret)] : Array.Empty<byte>(),
        .. Dataset(80, "Ann " + Kept),
    ];

    internal static byte[] Resource(ushort id, byte[] data) =>
        [.. "8BIM"u8, (byte)(id >> 8), (byte)id, 0, 0, .. U32((uint)data.Length, true), .. data, .. data.Length % 2 == 0 ? [] : new byte[1]];

    /// <summary>Photoshop's resources: the IPTC, its digest, another.</summary>
    internal static byte[] Resources(bool place = true) =>
        [.. Resource(0x0404, Iptc(place)), .. Resource(0x0425, MD5.HashData(Iptc(place))), .. Resource(0x03ED, Encoding.ASCII.GetBytes("resolution " + Kept))];

    // ───────── JPEG ─────────

    internal static byte[] Segment(byte marker, params byte[][] parts)
    {
        var length = 2 + parts.Sum(p => p.Length);
        return [0xFF, marker, (byte)(length >> 8), (byte)length, .. parts.SelectMany(p => p)];
    }

    internal static byte[] ExifSegment(byte[] exif) => Segment(0xE1, "Exif\0\0"u8.ToArray(), exif);

    internal static byte[] XmpSegment(byte[] packet) => Segment(0xE1, "http://ns.adobe.com/xap/1.0/\0"u8.ToArray(), packet);

    internal static byte[] PhotoshopSegment(byte[] resources) => Segment(0xED, "Photoshop 3.0\0"u8.ToArray(), resources);

    internal static string Guid(byte[] packet) => Convert.ToHexString(MD5.HashData(packet));

    /// <summary>Extended XMP in segments of <paramref name="size"/> bytes.</summary>
    internal static byte[] ExtendedSegments(byte[] packet, int size) =>
    [
        .. packet.Chunk(size).SelectMany((part, i) => Segment(0xE1, "http://ns.adobe.com/xmp/extension/\0"u8.ToArray(), Encoding.ASCII.GetBytes(Guid(packet)),
            U32((uint)packet.Length, true), U32((uint)(i * size), true), part)),
    ];

    /// <summary>A real, small JPEG with nothing but JFIF beside its picture.</summary>
    internal static byte[] PlainJpeg(uint width = 64, uint height = 48, bool profile = false)
    {
        using var image = Picture(width, height);
        image.Quality = 90;
        if (profile)
            image.SetProfile(ColorProfiles.AdobeRGB1998);
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    private static MagickImage Picture(uint width, uint height)
    {
        var image = new MagickImage($"gradient:#C87A3C-#204060", new MagickReadSettings { Width = width, Height = height });
        image.Strip();
        return image;
    }

    /// <summary>The JPEG with <paramref name="segments"/> right after its start.</summary>
    internal static byte[] With(byte[] jpeg, params byte[][] segments) => [0xFF, 0xD8, .. segments.SelectMany(s => s), .. jpeg.AsSpan(2)];

    /// <summary>A photo with everything: EXIF, XMP and its extension, IPTC, a comment, a colour profile.</summary>
    internal static byte[] Jpeg(bool big = false)
    {
        var extended = Utf8(Xmp(more: $"<dc:source>{Kept} extended</dc:source>"));
        return With(PlainJpeg(profile: true), ExifSegment(Exif(big)), XmpSegment(Utf8(Xmp(more: $"<xmpNote:HasExtendedXMP>{Guid(extended)}</xmpNote:HasExtendedXMP>"))),
            ExtendedSegments(extended, 700), PhotoshopSegment(Resources()), Segment(0xFE, Encoding.ASCII.GetBytes("Comment " + Kept)));
    }

    /// <summary>
    /// The index of the Multi-Picture Format (APP2) in front of <paramref name="first"/>, and <paramref name="second"/>
    /// after it.
    /// </summary>
    internal static byte[] TwoPictures(byte[] first, byte[] second)
    {
        const int entries = 32;
        byte[] Index(uint size, uint offset) => Tiff(true, [Bytes(0xB000, "0100"u8.ToArray()), Longs(true, 0xB001, 2),
            Bytes(0xB002, [.. U32(0x20030000, true), .. U32(size, true), .. new byte[8], .. new byte[4], .. U32((uint)second.Length, true), .. U32(offset, true), .. new byte[4]])]);
        var length = Segment(0xE2, "MPF\0"u8.ToArray(), Index(0, 0)).Length;
        Assert.Equal(entries, Index(0, 0).AsSpan()[^entries..].Length);
        var whole = (uint)(first.Length + length);
        // Counted from the index's TIFF header: after the start of the file, the marker, the length and the name.
        return [.. With(first, Segment(0xE2, "MPF\0"u8.ToArray(), Index(whole, whole - 10))), .. second];
    }

    // ───────── PNG ─────────

    internal static byte[] Chunk(string type, params byte[][] parts)
    {
        byte[] typed = [.. Encoding.Latin1.GetBytes(type), .. parts.SelectMany(p => p)];
        return [.. U32((uint)typed.Length - 4, true), .. typed, .. U32(Crc(typed), true)];
    }

    internal static uint Crc(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }

    internal static byte[] Packed(byte[] data)
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data);
        return packed.ToArray();
    }

    /// <summary>A block as ImageMagick writes it into a PNG's text.</summary>
    internal static byte[] RawProfile(string name, byte[] block) => Encoding.ASCII.GetBytes(
        string.Create(CultureInfo.InvariantCulture, $"\n{name}\n{block.Length,8}\n") + string.Concat(block.Chunk(36).Select(line => Convert.ToHexStringLower(line) + "\n")));

    internal static byte[] PlainPng()
    {
        using var image = Picture(40, 30);
        return image.ToByteArray(MagickFormat.Png24);
    }

    /// <summary>The PNG with <paramref name="chunks"/> after its header.</summary>
    internal static byte[] WithChunks(byte[] png, params byte[][] chunks) => [.. png.AsSpan(0, 33), .. chunks.SelectMany(c => c), .. png.AsSpan(33)];

    internal static byte[] XmpChunk(byte[] packet, bool packed = false) =>
        Chunk("iTXt", [.. "XML:com.adobe.xmp\0"u8, packed ? (byte)1 : (byte)0, 0, 0, 0], packed ? Packed(packet) : packet);

    /// <summary>A PNG with its blocks once each, where today's programs put them.</summary>
    internal static byte[] OrdinaryPng() => WithChunks(PlainPng(), Chunk("gAMA", U32(45455, true)), Chunk("eXIf", Exif(big: true)), XmpChunk(Utf8(Xmp())),
        Chunk("tEXt", Encoding.Latin1.GetBytes("Comment\0" + Kept)), Chunk("tIME", [7, 234, 8, 12, 18, 42, 10]));

    /// <summary>A PNG with its blocks in every place and form there is.</summary>
    internal static byte[] Png() => WithChunks(PlainPng(),
        Chunk("gAMA", U32(45455, true)),
        Chunk("pHYs", U32(2835, true), U32(2835, true), [1]),
        Chunk("eXIf", Exif(big: true)),
        XmpChunk(Utf8(Xmp())),
        XmpChunk(Utf8(Xmp()), packed: true),
        Chunk("zTXt", [.. "Raw profile type exif\0\0"u8], Packed(RawProfile("exif", [.. "Exif\0\0"u8, .. Exif()]))),
        Chunk("tEXt", [.. "Raw profile type iptc\0"u8], RawProfile("iptc", Resources())),
        Chunk("tEXt", [.. "Raw profile type xmp\0"u8], RawProfile("xmp", Utf8(Xmp()))),
        Chunk("tEXt", Encoding.Latin1.GetBytes("Location\0" + Secret)),
        Chunk("tEXt", Encoding.Latin1.GetBytes("Comment\0" + Kept)),
        Chunk("tIME", [7, 234, 8, 12, 18, 42, 10]));

    // ───────── WebP, GIF ─────────

    internal static byte[] RiffChunk(string type, byte[] data) =>
        [.. Encoding.Latin1.GetBytes(type), .. U32((uint)data.Length, false), .. data, .. data.Length % 2 == 0 ? [] : new byte[1]];

    internal static byte[] WebP(bool named = false)
    {
        using var image = Picture(40, 30);
        image.Quality = 80;
        var plain = image.ToByteArray(MagickFormat.WebP);
        var picture = plain.AsSpan(12).ToArray();
        // The picture alone, whatever the encoder put around it.
        if (picture.AsSpan().StartsWith("VP8X"u8))
            picture = picture[18..];
        byte[] body =
        [
            .. "WEBP"u8, .. RiffChunk("VP8X", [0x0C, 0, 0, 0, 39, 0, 0, 29, 0, 0]), .. picture,
            .. RiffChunk("EXIF", named ? [.. "Exif\0\0"u8, .. Exif()] : Exif()), .. RiffChunk("XMP ", Utf8(Xmp())),
        ];
        return [.. "RIFF"u8, .. U32((uint)body.Length, false), .. body];
    }

    internal static byte[] Gif(byte[]? packet = null)
    {
        using var image = Picture(20, 15);
        var plain = image.ToByteArray(MagickFormat.Gif);
        var table = (plain[10] & 0x80) == 0 ? 0 : 3 << ((plain[10] & 7) + 1);
        byte[] magic = [1, .. Enumerable.Range(0, 256).Select(i => (byte)(255 - i)), 0];
        return
        [
            .. "GIF89a"u8, .. plain.AsSpan(6, 7 + table),
            0x21, 0xFF, 11, .. "NETSCAPE2.0"u8, 3, 1, 0, 0, 0,
            0x21, 0xFF, 11, .. "XMP DataXMP"u8, .. packet ?? Utf8(Xmp(orientation: 6)), .. magic,
            0x21, 0xFE, 8, .. Encoding.ASCII.GetBytes(Kept), 0,
            .. plain.AsSpan(13 + table),
        ];
    }

    // ───────── HEIF ─────────

    internal static byte[] Box(string type, params byte[][] parts) =>
        [.. U32((uint)(8 + parts.Sum(p => p.Length)), true), .. Encoding.Latin1.GetBytes(type), .. parts.SelectMany(p => p)];

    /// <summary>
    /// The boxes of a HEIC with a picture item (its data are no real picture), EXIF and XMP beside it, and XMP of a
    /// second picture. The XMP lies in two extents, the second picture's XMP in the item data box.
    /// </summary>
    internal static byte[] Heif(string brand = "heic", byte[]? exif = null, byte[]? xmp = null, byte[]? after = null, string more = "")
    {
        byte[] picture = [.. Enumerable.Range(0, 500).Select(i => (byte)(i * 7))];
        byte[] exifItem = [0, 0, 0, 6, .. "Exif\0\0"u8, .. exif ?? Exif()];
        var packet = xmp ?? Utf8(Xmp());
        var auxiliary = Utf8(Xmp(more: $"<dc:source>{Kept} auxiliary</dc:source>"));
        var half = packet.Length / 2;
        var file = Build(0);
        return Build(file.AsSpan().IndexOf("mdat"u8) + 4);

        byte[] Build(int data)
        {
            byte[] Name(ushort id, string type, params byte[][] rest) => Box("infe", [2, 0, 0, 0], U16(id, true), [0, 0], Encoding.ASCII.GetBytes(type), [0], [.. rest.SelectMany(r => r)]);
            byte[] Place(ushort id, ushort method, params (int At, int Length)[] extents) =>
                [.. U16(id, true), .. U16(method, true), 0, 0, .. U16((ushort)extents.Length, true), .. extents.SelectMany(e => (byte[])[.. U32((uint)e.At, true), .. U32((uint)e.Length, true)])];
            var exifAt = data + picture.Length;
            var xmpAt = exifAt + exifItem.Length;
            var codec = brand.StartsWith("avi", StringComparison.Ordinal) ? "av01" : "hvc1";
            var meta = Box("meta", new byte[4],
                Box("hdlr", new byte[8], "pict"u8.ToArray(), new byte[13]),
                Box("pitm", new byte[4], U16(1, true)),
                Box("iinf", new byte[4], U16(5, true), Name(1, codec), Name(2, "Exif"), Name(3, "mime", "application/rdf+xml\0"u8.ToArray()),
                    Name(4, codec), Name(5, "mime", "application/rdf+xml\0"u8.ToArray())),
                Box("iref", new byte[4], Box("cdsc", U16(2, true), U16(1, true), U16(1, true)), Box("cdsc", U16(3, true), U16(1, true), U16(1, true)),
                    Box("cdsc", U16(5, true), U16(1, true), U16(4, true))),
                Box("iprp", Box("ipco", Box("ispe", new byte[12]), Box("udes", new byte[4], Encoding.ASCII.GetBytes("en\0Name\0A walk in the park\0tag\0")))),
                Box("idat", auxiliary),
                Box("iloc", [1, 0, 0, 0, 0x44, 0], U16(5, true), Place(1, 0, (data, picture.Length)), Place(2, 0, (exifAt, exifItem.Length)),
                    Place(3, 0, (xmpAt + 4, half), (xmpAt + 8 + half, packet.Length - half)), Place(4, 0, (data, 100)), Place(5, 1, (0, auxiliary.Length))));
            return
            [
                .. Box("ftyp", Encoding.ASCII.GetBytes(brand), new byte[4], "mif1"u8.ToArray(), Encoding.ASCII.GetBytes(brand)), .. meta,
                .. more.Length > 0 ? Box(more, Encoding.ASCII.GetBytes(Kept)) : [],
                .. Box("mdat", picture, exifItem, new byte[4], packet[..half], new byte[4], packet[half..]), .. after ?? [],
            ];
        }
    }
}
