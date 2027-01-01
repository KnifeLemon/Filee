// Writes Microsoft Paint projects (.paint, #2191): an ISOBMFF/HEIF (MIAF) container with the same boxes Paint emits:
// one uncompressed "unci" layer (DEFLATE-compressed BGRA, pixel-interleaved, 8 bits a channel), an "iovl" overlay in
// idat composing it, its iloc extents into mdat, and the iinf/iprp/iref tables. Any picture becomes one layer, which
// Microsoft Paint opens as a project with its pixels on the canvas.

using System.Buffers.Binary;
using System.IO.Compression;

namespace Filee.Engines.Magick;

internal static class PaintProjectWriter
{
    public const int MaxSide = PaintProject.MaxSide;

    /// <summary>Writes <paramref name="image"/> as a one-layer .paint file at <paramref name="path"/>.</summary>
    /// <exception cref="InvalidOperationException">The picture's sides exceed <see cref="MaxSide"/>.</exception>
    public static void Write(ImageMagick.IMagickImage<byte> image, string path)
    {
        var width = (int)image.Width;
        var height = (int)image.Height;
        if (width < 1 || height < 1 || width > MaxSide || height > MaxSide)
            throw new InvalidOperationException("This picture is too large to write as a Microsoft Paint project.");
        var bgra = PaintNetWriter.ToBgra(image);
        if (bgra.Length != width * height * 4)
            throw new InvalidOperationException("The picture's pixels could not be read for a Microsoft Paint project.");
        var transparent = HasTransparency(bgra);
        var compressed = Deflate(bgra);
        var overlay = OverlayPayload(width, height, transparent);

        // The meta box's size does not depend on the layer's offset, only its 4-byte value: build it once to measure.
        var metaSize = Meta(width, height, compressed.Length, overlay, 0).Length;
        var layerOffset = checked(32 + metaSize + 64 + 8);
        var meta = Meta(width, height, compressed.Length, overlay, layerOffset);
        if (meta.Length != metaSize)
            throw new InvalidOperationException("The Microsoft Paint project metadata changed size while writing.");
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(Ftyp());
        stream.Write(meta);
        var free = new byte[64];
        BinaryPrimitives.WriteUInt32BigEndian(free, 64);
        "free"u8.CopyTo(free.AsSpan(4));
        stream.Write(free);
        stream.Write(Box("mdat", compressed));
        stream.Flush();
    }

    private static bool HasTransparency(byte[] bgra)
    {
        for (var i = 3; i < bgra.Length; i += 4)
        {
            if (bgra[i] != 255)
                return true;
        }
        return false;
    }

    private static byte[] Deflate(byte[] pixels)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(pixels);
        return output.ToArray();
    }

    /// <summary>
    /// The overlay payload: version 0, 16-bit fields, a transparent (or opaque white) fill, the canvas size and one
    /// (0, 0) offset for the single layer.
    /// </summary>
    private static byte[] OverlayPayload(int width, int height, bool transparent)
    {
        var payload = new byte[18];
        payload[0] = 0; // version
        payload[1] = 0; // flags: 16-bit dimensions and offsets
        // Paint keeps the fill white, with alpha 0 when the picture has transparent pixels and opaque when it doesn't.
        var alpha = transparent ? (ushort)0 : (ushort)0xFFFF;
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(2), 0xFFFF);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(4), 0xFFFF);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(6), 0xFFFF);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(8), alpha);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(10), (ushort)width);
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(12), (ushort)height);
        // Bytes 14..17: the layer's horizontal and vertical offsets, both 0.
        return payload;
    }

    private static byte[] Ftyp() => Box("ftyp",
    [
        .. "mif1"u8,
        0, 0, 0, 0,
        .. "mif1"u8,
        .. "gcmi"u8,
        .. "isoa"u8,
        .. "miaf"u8,
    ]);

    private static byte[] Meta(int width, int height, int compressedLength, byte[] overlay, int layerOffset)
    {
        using var body = new MemoryStream();
        body.Write(new byte[4]); // meta full box: version 0, flags 0
        body.Write(Handler());
        body.Write(Pitm());
        body.Write(Iinf());
        body.Write(Iloc(compressedLength, overlay.Length, layerOffset));
        body.Write(Iprp(width, height));
        body.Write(Iref());
        body.Write(Box("idat", overlay));
        return Box("meta", body.ToArray());
    }

    private static byte[] Handler() => Box("hdlr",
    [
        0, 0, 0, 0, // full box: version 0, flags 0
        0, 0, 0, 0, // pre_defined
        .. "pict"u8,
        .. new byte[13], // reserved, pre_defined and a null-terminated empty name
    ]);

    private static byte[] Pitm() => Box("pitm", [0, 0, 0, 0, 0, 2]);

    private static byte[] Iinf()
    {
        using var body = new MemoryStream();
        body.Write([0, 0, 0, 0, 0, 2]); // full box, entry_count = 2
        body.Write(Infe(1, "unci"));
        body.Write(Infe(2, "iovl"));
        return Box("iinf", body.ToArray());
    }

    private static byte[] Infe(uint id, string type)
    {
        var data = new byte[13];
        data[0] = 2; // version 2
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), (ushort)id);
        System.Text.Encoding.ASCII.GetBytes(type, data.AsSpan(8, 4));
        // Bytes 6-7: item_protection_index = 0; byte 12: empty null-terminated item_name.
        return Box("infe", data);
    }

    private static byte[] Iloc(int compressedLength, int overlayLength, int layerOffset)
    {
        using var body = new MemoryStream();
        // version 1, flags 0; offset_size 4, length_size 4, base_offset_size 0, index_size 0.
        body.Write([0x01, 0, 0, 0, 0x44, 0x00, 0, 2]);
        // Layer item 1: construction_method 0 (file offset), data_reference_index 0, one extent.
        WriteU16(body, 1);
        WriteU16(body, 0);
        WriteU16(body, 0);
        WriteU16(body, 1);
        WriteU32(body, (uint)layerOffset);
        WriteU32(body, (uint)compressedLength);
        // Overlay item 2: construction_method 1 (idat), data_reference_index 0, one extent at offset 0.
        WriteU16(body, 2);
        WriteU16(body, 1);
        WriteU16(body, 0);
        WriteU16(body, 1);
        WriteU32(body, 0);
        WriteU32(body, (uint)overlayLength);
        return Box("iloc", body.ToArray());
    }

    private static byte[] Iprp(int width, int height)
    {
        using var ipco = new MemoryStream();
        ipco.Write(Cmpc());
        ipco.Write(Ispe(width, height));
        ipco.Write(Colr());
        ipco.Write(Cmpd());
        ipco.Write(UncC());
        ipco.Write(Pixi());
        using var iprp = new MemoryStream();
        iprp.Write(Box("ipco", ipco.ToArray()));
        iprp.Write(Ipma());
        return Box("iprp", iprp.ToArray());
    }

    private static byte[] Cmpc() => Box("cmpC", [0, 0, 0, 0, .. "defl"u8, 0]);

    private static byte[] Ispe(int width, int height)
    {
        var data = new byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), (uint)height);
        return Box("ispe", data);
    }

    private static byte[] Colr()
    {
        var data = new byte[11];
        "nclx"u8.CopyTo(data);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), 1); // sRGB primaries
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), 13); // sRGB transfer
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(8), 0); // RGB matrix
        data[10] = 0x80; // full range
        return Box("colr", data);
    }

    private static byte[] Cmpd()
    {
        var data = new byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(data, 4);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), 4); // red
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), 5); // green
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(8), 6); // blue
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(10), 7); // alpha
        return Box("cmpd", data);
    }

    private static byte[] UncC()
    {
        var data = new byte[56];
        "gene"u8.CopyTo(data.AsSpan(4));
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), 4);
        // Pixel slots BGRA on disk: component_index 2, 1, 0, 3 into cmpd's R, G, B, A.
        byte[] slots = [2, 1, 0, 3];
        for (var i = 0; i < 4; i++)
        {
            var pos = 12 + i * 5;
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(pos), slots[i]);
            data[pos + 2] = 7; // 8 bits per channel (bit_depth_minus_one)
            data[pos + 3] = 0; // unsigned integer
            data[pos + 4] = 0; // no alignment padding
        }
        var tail = 12 + 4 * 5;
        data[tail] = 0; // sampling: no sub-sampling
        data[tail + 1] = 1; // interleave: pixel-interleaved
        data[tail + 2] = 0; // block_size
        data[tail + 3] = 0; // flags: big-endian components, no padding
        // tail + 4..23: pixel_size, row_align_size, tile_align_size, columns-1, rows-1 all zero.
        return Box("uncC", data);
    }

    private static byte[] Pixi() => Box("pixi", [0, 0, 0, 0, 4, 8, 8, 8, 8]);

    private static byte[] Ipma()
    {
        using var body = new MemoryStream();
        body.Write([0, 0, 0, 0]); // full box: version 0, flags 0
        WriteU32(body, 2); // entry_count
        // Item 1 (the unci layer): cmpC*, ispe, colr, cmpd*, uncC*, pixi (* essential).
        body.Write([0, 1, 6, 0x81, 0x02, 0x03, 0x84, 0x85, 0x06]);
        // Item 2 (the iovl overlay): ispe, pixi.
        body.Write([0, 2, 2, 0x02, 0x06]);
        return Box("ipma", body.ToArray());
    }

    private static byte[] Iref() => Box("iref",
    [
        0, 0, 0, 0, // full box: version 0, flags 0
        .. Box("dimg", [0, 2, 0, 1, 0, 1]), // from item 2, one reference: item 1
    ]);

    private static byte[] Box(string type, byte[] payload)
    {
        var box = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        System.Text.Encoding.ASCII.GetBytes(type, box.AsSpan(4, 4));
        payload.CopyTo(box, 8);
        return box;
    }

    private static void WriteU16(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, (ushort)value);
        stream.Write(bytes);
    }

    private static void WriteU32(Stream stream, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }
}
