// Builds synthetic Microsoft Paint projects (.paint) for the tests: HEIF/MIAF boxes with DEFLATE-compressed unci
// layers, an iovl overlay in idat, iloc extents in mdat and, by default, the Exif item newer Paint writes.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Filee.Engines.Tests;

internal sealed record PaintTestLayer(int Width, int Height, int X, int Y, byte[] Rgba);

public sealed class PaintTestOptions
{
    public (byte R, byte G, byte B, byte A) Fill { get; init; } = (255, 255, 255, 255);
    public string Order { get; init; } = "BGRA";
    public int BitDepth { get; init; } = 8;
    public bool LittleEndian { get; init; }
    public bool Compress { get; init; } = true;
    public bool OmitCmpC { get; init; }
    public string Algorithm { get; init; } = "defl";
    public byte UnitType { get; init; }
    public byte Interleave { get; init; } = 1;
    public byte Sampling { get; init; }
    public bool Protected { get; init; }
    public bool IncludeExif { get; init; } = true;
    public bool Wide { get; init; }
    public byte OverlayVersion { get; init; }
    public byte OverlayFlags { get; init; }
    public bool NoDimg { get; init; }
    public bool OmitPixi { get; init; }
    public bool OmitColr { get; init; }
    public bool CorruptDeflate { get; init; }
    public string PrimaryItemType { get; init; } = "iovl";
}

internal static class PaintBuilder
{
    // Ordered channel letters map to cmpd's component types 4 (R), 5 (G), 6 (B), 7 (A).
    private static ushort TypeOf(char channel) => channel switch
    {
        'R' => 4,
        'G' => 5,
        'B' => 6,
        'A' => 7,
        _ => throw new ArgumentException("Bad channel " + channel),
    };

    private static byte[] PixelBytes(byte[] rgba, PaintTestOptions options)
    {
        if (rgba.Length % 4 != 0)
            throw new ArgumentException("RGBA pixels must be 4 bytes each.");
        var bytesPer = options.BitDepth / 8;
        var pixels = rgba.Length / 4;
        var output = new byte[pixels * options.Order.Length * bytesPer];
        for (var i = 0; i < pixels; i++)
        {
            for (var c = 0; c < options.Order.Length; c++)
            {
                var value = options.Order[c] switch
                {
                    'R' => rgba[i * 4],
                    'G' => rgba[i * 4 + 1],
                    'B' => rgba[i * 4 + 2],
                    'A' => rgba[i * 4 + 3],
                    _ => throw new ArgumentException("Bad channel"),
                };
                var at = (i * options.Order.Length + c) * bytesPer;
                if (bytesPer == 1)
                    output[at] = value;
                else
                {
                    var wide = (ushort)(value * 257);
                    if (options.LittleEndian)
                    {
                        output[at] = (byte)wide;
                        output[at + 1] = (byte)(wide >> 8);
                    }
                    else
                    {
                        output[at] = (byte)(wide >> 8);
                        output[at + 1] = (byte)wide;
                    }
                }
            }
        }
        return output;
    }

    private static byte[] Deflate(byte[] raw)
    {
        using var output = new MemoryStream();
        using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
            deflate.Write(raw);
        return output.ToArray();
    }

    private static byte[] Box(string type, params byte[][] parts)
    {
        var length = 8 + parts.Sum(p => p.Length);
        var box = new byte[length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)length);
        Encoding.ASCII.GetBytes(type, box.AsSpan(4, 4));
        var pos = 8;
        foreach (var part in parts)
        {
            part.CopyTo(box, pos);
            pos += part.Length;
        }
        return box;
    }

    private static byte[] U16(params int[] values)
    {
        var bytes = new byte[values.Length * 2];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2), (ushort)values[i]);
        return bytes;
    }

    private static byte[] U32(params int[] values)
    {
        var bytes = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * 4), (uint)values[i]);
        return bytes;
    }

    private static byte[] Tag(string value) => Encoding.ASCII.GetBytes(value);

    public static byte[] Build(int width, int height, IReadOnlyList<PaintTestLayer> layers, PaintTestOptions? options = null)
    {
        options ??= new PaintTestOptions();
        var count = layers.Count;
        var iovlId = count + 1;
        var exifId = count + 2;
        var itemCount = count + 1 + (options.IncludeExif ? 1 : 0);

        var compressed = new byte[count][];
        for (var i = 0; i < count; i++)
        {
            var raw = PixelBytes(layers[i].Rgba, options);
            compressed[i] = !options.Compress ? raw : Deflate(raw);
            if (options.Compress && options.CorruptDeflate)
                compressed[i][^1] ^= 0xFF;
        }
        var exifBytes = Encoding.ASCII.GetBytes("Exif\0\0");
        var overlay = Overlay(width, height, layers, options);

        static byte[] Meta(PaintTestOptions options, int width, int height, IReadOnlyList<PaintTestLayer> layers,
            byte[][] compressed, byte[] exifBytes, byte[] overlay, int itemCount, int iovlId, int exifId,
            long mdatStart)
        {
            var count = layers.Count;
            using var body = new MemoryStream();
            body.Write(new byte[4]);
            body.Write(Box("hdlr", new byte[4], new byte[4], Tag("pict"), new byte[13]));
            body.Write(Box("pitm", new byte[4], U16(iovlId)));
            using (var iinf = new MemoryStream())
            {
                iinf.Write(new byte[] { 0, 0, 0, 0 });
                iinf.Write(U16(itemCount));
                for (var i = 1; i <= count; i++)
                    iinf.Write(Infe(i, "unci", options.Protected && i == 1));
                iinf.Write(Infe(iovlId, options.PrimaryItemType, false));
                if (options.IncludeExif)
                    iinf.Write(Infe(exifId, "Exif", false));
                body.Write(Box("iinf", iinf.ToArray()));
            }
            using (var iloc = new MemoryStream())
            {
                iloc.Write(new byte[] { 1, 0, 0, 0, 0x44, 0 });
                iloc.Write(U16(itemCount));
                long next = mdatStart;
                for (var i = 0; i < count; i++)
                {
                    iloc.Write(U16(i + 1, 0, 0, 1));
                    iloc.Write(U32((int)next, compressed[i].Length));
                    next += compressed[i].Length;
                }
                iloc.Write(U16(iovlId, 1, 0, 1));
                iloc.Write(U32(0, overlay.Length));
                if (options.IncludeExif)
                {
                    iloc.Write(U16(exifId, 0, 0, 1));
                    iloc.Write(U32((int)next, exifBytes.Length));
                }
                body.Write(Box("iloc", iloc.ToArray()));
            }
            body.Write(Iprp(width, height, layers, options));
            if (!options.NoDimg)
            {
                var ids = new byte[count * 2];
                for (var i = 0; i < count; i++)
                    BinaryPrimitives.WriteUInt16BigEndian(ids.AsSpan(i * 2), (ushort)(i + 1));
                using var iref = new MemoryStream();
                iref.Write(new byte[4]);
                iref.Write(Box("dimg", U16(iovlId, count), ids));
                if (options.IncludeExif)
                    iref.Write(Box("cdsc", U16(exifId, 1, iovlId)));
                body.Write(Box("iref", iref.ToArray()));
            }
            body.Write(Box("idat", overlay));
            return Box("meta", body.ToArray());
        }

        var ftyp = Box("ftyp", Tag("mif1"), new byte[4], Tag("mif1"), Tag("gcmi"), Tag("isoa"), Tag("miaf"));
        var placeholderMeta = Meta(options, width, height, layers, compressed, exifBytes, overlay, itemCount, iovlId, exifId, 0);
        var mdatStart = ftyp.Length + placeholderMeta.Length + 64 + 8;
        var meta = Meta(options, width, height, layers, compressed, exifBytes, overlay, itemCount, iovlId, exifId, mdatStart);
        using var file = new MemoryStream();
        file.Write(ftyp);
        file.Write(meta);
        var free = new byte[64];
        BinaryPrimitives.WriteUInt32BigEndian(free, 64);
        Tag("free").CopyTo(free, 4);
        file.Write(free);
        using (var mdat = new MemoryStream())
        {
            foreach (var layer in compressed)
                mdat.Write(layer);
            if (options.IncludeExif)
                mdat.Write(exifBytes);
            file.Write(Box("mdat", mdat.ToArray()));
        }
        return file.ToArray();
    }

    private static byte[] Infe(int id, string type, bool isProtected)
    {
        var data = new byte[13];
        data[0] = 2; // version 2
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), (ushort)id);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), isProtected ? (ushort)1 : (ushort)0);
        Encoding.ASCII.GetBytes(type, data.AsSpan(8, 4));
        return Box("infe", data);
    }

    private static byte[] Overlay(int width, int height, IReadOnlyList<PaintTestLayer> layers, PaintTestOptions options)
    {
        var wide = options.Wide || layers.Any(l => l.X is < short.MinValue or > short.MaxValue || l.Y is < short.MinValue or > short.MaxValue);
        var header = wide ? 18 : 14;
        var payload = new byte[header + layers.Count * (wide ? 8 : 4)];
        payload[0] = options.OverlayVersion;
        payload[1] = options.OverlayFlags != 0 ? options.OverlayFlags : (byte)(wide ? 1 : 0);
        void Fill(int offset, byte value)
        {
            var word = (ushort)(value * 257);
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(offset), word);
        }
        Fill(2, options.Fill.R);
        Fill(4, options.Fill.G);
        Fill(6, options.Fill.B);
        Fill(8, options.Fill.A);
        if (wide)
        {
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(10), (uint)width);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(14), (uint)height);
        }
        else
        {
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(10), (ushort)width);
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(12), (ushort)height);
        }
        var pos = header;
        foreach (var layer in layers)
        {
            if (wide)
            {
                BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(pos), layer.X);
                BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(pos + 4), layer.Y);
                pos += 8;
            }
            else
            {
                BinaryPrimitives.WriteInt16BigEndian(payload.AsSpan(pos), (short)layer.X);
                BinaryPrimitives.WriteInt16BigEndian(payload.AsSpan(pos + 2), (short)layer.Y);
                pos += 4;
            }
        }
        return payload;
    }

    private static byte[] Iprp(int width, int height, IReadOnlyList<PaintTestLayer> layers, PaintTestOptions options)
    {
        var boxes = new List<byte[]>();
        int Add(byte[] box)
        {
            boxes.Add(box);
            return boxes.Count;
        }
        int? cmpC = null, colr = null, pixi = null;
        if (!options.OmitCmpC)
        {
            var data = new byte[9];
            Tag(options.Algorithm).CopyTo(data, 4);
            data[8] = options.UnitType;
            cmpC = Add(Box("cmpC", data));
        }
        if (!options.OmitColr)
        {
            var data = new byte[11];
            Tag("nclx").CopyTo(data, 0);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), 13);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(8), 0);
            data[10] = 0x80;
            colr = Add(Box("colr", data));
        }
        using (var cmpd = new MemoryStream())
        {
            cmpd.Write(U32(4));
            foreach (var channel in "RGBA")
                cmpd.Write(U16(TypeOf(channel)));
            Add(Box("cmpd", cmpd.ToArray()));
        }
        var cmpdIndex = boxes.Count;
        using (var uncC = new MemoryStream())
        {
            uncC.Write(new byte[4]);
            uncC.Write(Tag("gene"));
            uncC.Write(U32(options.Order.Length));
            var channelIndex = new Dictionary<char, ushort> { ['R'] = 0, ['G'] = 1, ['B'] = 2, ['A'] = 3 };
            foreach (var channel in options.Order)
            {
                uncC.Write(U16(channelIndex[channel]));
                uncC.WriteByte((byte)(options.BitDepth - 1));
                uncC.WriteByte(0);
                uncC.WriteByte(0);
            }
            uncC.WriteByte(options.Sampling);
            uncC.WriteByte(options.Interleave);
            uncC.WriteByte(0);
            uncC.WriteByte(options.LittleEndian ? (byte)0x80 : (byte)0);
            uncC.Write(U32(0, 0, 0, 0, 0));
            Add(Box("uncC", uncC.ToArray()));
        }
        var uncCIndex = boxes.Count;
        if (!options.OmitPixi)
        {
            var data = new byte[5 + options.Order.Length];
            data[4] = (byte)options.Order.Length;
            for (var i = 0; i < options.Order.Length; i++)
                data[5 + i] = (byte)options.BitDepth;
            pixi = Add(Box("pixi", data));
        }
        var layerIspe = new int[layers.Count];
        for (var i = 0; i < layers.Count; i++)
            layerIspe[i] = Add(Box("ispe", new byte[4], U32(layers[i].Width, layers[i].Height)));
        var overlayIspe = Add(Box("ispe", new byte[4], U32(width, height)));

        using var ipco = new MemoryStream();
        foreach (var box in boxes)
            ipco.Write(box);
        using var iprp = new MemoryStream();
        iprp.Write(Box("ipco", ipco.ToArray()));
        using (var ipma = new MemoryStream())
        {
            ipma.Write(new byte[4]);
            ipma.Write(U32(layers.Count + 1));
            for (var layer = 0; layer < layers.Count; layer++)
            {
                var list = new List<byte>();
                if (cmpC is { } c)
                    list.Add((byte)(0x80 | c));
                list.Add((byte)layerIspe[layer]);
                if (colr is { } k)
                    list.Add((byte)k);
                list.Add((byte)(0x80 | cmpdIndex));
                list.Add((byte)(0x80 | uncCIndex));
                if (pixi is { } p)
                    list.Add((byte)p);
                ipma.Write(U16(layer + 1));
                ipma.WriteByte((byte)list.Count);
                ipma.Write(list.ToArray());
            }
            ipma.Write(U16(layers.Count + 1));
            ipma.WriteByte((byte)(pixi is null ? 1 : 2));
            ipma.WriteByte((byte)overlayIspe);
            if (pixi is { } px)
                ipma.WriteByte((byte)px);
            iprp.Write(Box("ipma", ipma.ToArray()));
        }
        return Box("iprp", iprp.ToArray());
    }
}
