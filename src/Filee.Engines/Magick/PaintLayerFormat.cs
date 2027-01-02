// Reads the pixel format of one Microsoft Paint layer item (#2191): its ispe size and the uncC, cmpd, pixi, colr and
// cmpC properties of ISO/IEC 23001-17 uncompressed images. Layer pixels are pixel-interleaved components whose byte
// order is given by uncC's component_index pointing into cmpd; Paint writes BGRA components on disk even though cmpd
// lists red, green, blue and alpha.

using System.Buffers.Binary;

namespace Filee.Engines.Magick;

/// <summary>A layer's size and how to read its raw pixels.</summary>
internal sealed record PaintLayerSpec(int Width, int Height, PaintLayerFormat Format);

/// <summary>How a layer's raw bytes map to red, green, blue and alpha.</summary>
internal sealed record PaintLayerFormat(int RedSlot, int GreenSlot, int BlueSlot, int AlphaSlot,
    int Components, int BytesPerComponent, bool LittleEndian, bool Compressed)
{
    public int PixelStride => Components * BytesPerComponent;

    /// <summary>Reads and validates a layer's properties.</summary>
    /// <exception cref="InvalidDataException">A property is missing, damaged or uses a pixel format Filee can't read.</exception>
    public static PaintLayerSpec Read(PaintFile file, uint itemId)
    {
        var props = Index(file.PropertiesOf(itemId));
        if (!props.TryGetValue("ispe", out var ispe))
            throw new InvalidDataException("A layer of this Microsoft Paint project has no size.");
        var (width, height) = ReadIspe(ispe);

        if (!props.TryGetValue("uncC", out var uncC))
            throw new InvalidDataException("A layer of this Microsoft Paint project has no uncompressed pixel format.");
        var (roles, bitDepth, littleEndian) = ReadUncC(uncC, props);
        ValidatePixi(props, roles.Length, bitDepth);
        ValidateColr(props);
        var compressed = ReadCmpC(props);

        int red = -1, green = -1, blue = -1, alpha = -1;
        var mono = -1;
        for (var slot = 0; slot < roles.Length; slot++)
        {
            switch (roles[slot])
            {
                case Channel.Red:
                    Duplicate(red, Channel.Red);
                    red = slot;
                    break;
                case Channel.Green:
                    Duplicate(green, Channel.Green);
                    green = slot;
                    break;
                case Channel.Blue:
                    Duplicate(blue, Channel.Blue);
                    blue = slot;
                    break;
                case Channel.Alpha:
                    Duplicate(alpha, Channel.Alpha);
                    alpha = slot;
                    break;
                case Channel.Mono:
                    Duplicate(mono, Channel.Mono);
                    mono = slot;
                    break;
            }
        }
        if (mono >= 0)
        {
            if (red >= 0 || green >= 0 || blue >= 0)
                throw new InvalidDataException("A layer of this Microsoft Paint project mixes monochrome and colour channels.");
            if (roles.Any(role => role is not (Channel.Mono or Channel.Alpha)))
                throw new InvalidDataException("A layer of this Microsoft Paint project has an unknown channel type.");
            red = green = blue = mono;
        }
        else if (red < 0 || green < 0 || blue < 0)
        {
            throw new InvalidDataException("A layer of this Microsoft Paint project is missing a red, green or blue channel.");
        }
        return new PaintLayerSpec(width, height, new PaintLayerFormat(red, green, blue, alpha,
            roles.Length, bitDepth / 8, littleEndian, compressed));
    }

    private enum Channel
    {
        Mono,
        Red,
        Green,
        Blue,
        Alpha,
    }

    private static Dictionary<string, byte[]> Index(IReadOnlyList<PaintFile.Property> properties)
    {
        var map = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var property in properties)
        {
            if (property.Type is not ("ispe" or "uncC" or "cmpd" or "pixi" or "colr" or "cmpC"))
                throw new InvalidDataException("A layer of this Microsoft Paint project uses an item property Filee can't read.");
            if (!map.TryAdd(property.Type, property.Data))
                throw new InvalidDataException("A layer of this Microsoft Paint project repeats a pixel format property.");
        }
        return map;
    }

    private static (int Width, int Height) ReadIspe(byte[] data)
    {
        if (data.Length < 12 || data[0] != 0 || data[1] != 0 || data[2] != 0 || data[3] != 0)
            throw new InvalidDataException("A layer of this Microsoft Paint project has a damaged size property.");
        var width = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4));
        var height = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8));
        if (width is 0 or > PaintFile.MaxSide || height is 0 or > PaintFile.MaxSide)
            throw new InvalidDataException("A layer of this Microsoft Paint project has an unsupported size.");
        if ((long)width * height > PaintFile.MaxPixels)
            throw new InvalidDataException("This Microsoft Paint project is too large to convert.");
        return ((int)width, (int)height);
    }

    private static (Channel[] Roles, int BitDepth, bool LittleEndian) ReadUncC(byte[] data,
        Dictionary<string, byte[]> props)
    {
        if (data.Length < 8)
            throw new InvalidDataException("A layer of this Microsoft Paint project has a damaged pixel format.");
        var version = data[0];
        var profile = PaintFile.Tag(data.AsSpan(4, 4));
        if (version == 1)
        {
            var v1Roles = profile switch
            {
                "rgb3" => new[] { Channel.Red, Channel.Green, Channel.Blue },
                "rgba" => new[] { Channel.Red, Channel.Green, Channel.Blue, Channel.Alpha },
                "abgr" => new[] { Channel.Alpha, Channel.Blue, Channel.Green, Channel.Red },
                _ => throw new InvalidDataException($"This .paint file uses an uncompressed profile ({profile}) Filee can't read."),
            };
            return (v1Roles, 8, false);
        }
        if (version != 0)
            throw new InvalidDataException($"This .paint file uses a pixel format version ({version}) Filee can't read.");
        if (data.Length < 12)
            throw new InvalidDataException("A layer of this Microsoft Paint project has a damaged pixel format.");
        var count = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8));
        if (count is 0 or > 16)
            throw new InvalidDataException("A layer of this Microsoft Paint project has an unsupported channel count.");
        var needed = 12L + count * 5 + 24;
        if (data.Length < needed)
            throw new InvalidDataException("A layer of this Microsoft Paint project has a damaged pixel format.");
        var componentIndexes = new int[count];
        var bits = 0;
        var pos = 12;
        for (var i = 0; i < count; i++)
        {
            var index = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos));
            var bitDepth = data[pos + 2] + 1;
            var format = data[pos + 3];
            var align = data[pos + 4];
            pos += 5;
            if (format != 0)
                throw new InvalidDataException("A layer of this Microsoft Paint project uses a non-integer pixel format Filee can't read.");
            if (bitDepth != 8 && bitDepth != 16)
                throw new InvalidDataException($"A layer of this Microsoft Paint project uses {bitDepth}-bit channels; Filee reads 8 and 16 bits.");
            if (align != 0)
                throw new InvalidDataException("A layer of this Microsoft Paint project pads its channels, which Filee can't read.");
            if (i == 0)
                bits = bitDepth;
            else if (bitDepth != bits)
                throw new InvalidDataException("A layer of this Microsoft Paint project mixes channel bit depths, which Filee can't read.");
            componentIndexes[i] = index;
        }
        var sampling = data[pos++];
        var interleave = data[pos++];
        var blockSize = data[pos++];
        var flags = data[pos++];
        var pixelSize = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos));
        pos += 4;
        var rowAlign = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos));
        pos += 4;
        var tileAlign = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos));
        pos += 4;
        var tileCols = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos));
        pos += 4;
        var tileRows = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos));
        if (sampling != 0 || interleave != 1)
            throw new InvalidDataException("A layer of this Microsoft Paint project uses planar or subsampled pixels Filee can't read.");
        if (blockSize != 0 || rowAlign != 0 || tileAlign != 0 || tileCols != 0 || tileRows != 0)
            throw new InvalidDataException("A layer of this Microsoft Paint project pads or tiles its pixels, which Filee can't read.");
        if ((flags & 0x78) != 0)
            throw new InvalidDataException("A layer of this Microsoft Paint project uses padded pixel blocks Filee can't read.");
        var littleEndian = (flags & 0x80) != 0;
        var stride = count * (bits / 8);
        if (pixelSize != 0 && pixelSize != stride)
            throw new InvalidDataException("A layer of this Microsoft Paint project declares the wrong pixel size.");
        if (!props.TryGetValue("cmpd", out var cmpd))
            throw new InvalidDataException("A layer of this Microsoft Paint project has no channel list.");
        var types = ReadCmpd(cmpd);
        var roles = new Channel[count];
        for (var i = 0; i < count; i++)
        {
            if (componentIndexes[i] < 0 || componentIndexes[i] >= types.Count)
                throw new InvalidDataException("A layer of this Microsoft Paint project refers to a missing channel.");
            roles[i] = types[componentIndexes[i]] switch
            {
                0 => Channel.Mono,
                4 => Channel.Red,
                5 => Channel.Green,
                6 => Channel.Blue,
                7 => Channel.Alpha,
                var type => throw new InvalidDataException($"A layer of this Microsoft Paint project uses a channel type ({type}) Filee can't read."),
            };
        }
        return (roles, bits, littleEndian);
    }

    private static List<ushort> ReadCmpd(byte[] data)
    {
        if (data.Length < 4)
            throw new InvalidDataException("A layer of this Microsoft Paint project has a damaged channel list.");
        var count = BinaryPrimitives.ReadUInt32BigEndian(data);
        if (count is 0 or > 64)
            throw new InvalidDataException("A layer of this Microsoft Paint project has too many channels.");
        var types = new List<ushort>((int)count);
        var pos = 4;
        for (var i = 0; i < count; i++)
        {
            if (pos + 2 > data.Length)
                throw new InvalidDataException("A layer of this Microsoft Paint project has a damaged channel list.");
            var type = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos));
            pos += 2;
            if (type >= 0x8000)
            {
                var nul = Array.IndexOf(data, (byte)0, pos);
                if (nul < 0)
                    throw new InvalidDataException("A layer of this Microsoft Paint project has a damaged channel list.");
                pos = nul + 1;
            }
            types.Add(type);
        }
        if (pos != data.Length)
            throw new InvalidDataException("A layer of this Microsoft Paint project has extra bytes in its channel list.");
        return types;
    }

    private static void ValidatePixi(Dictionary<string, byte[]> props, int channels, int bitDepth)
    {
        if (!props.TryGetValue("pixi", out var pixi))
        {
            throw new InvalidDataException("A layer of this Microsoft Paint project has no channel bit depths.");
        }
        if (pixi.Length < 5 || pixi[0] != 0 || pixi[1] != 0 || pixi[2] != 0 || pixi[3] != 0)
            throw new InvalidDataException("A layer of this Microsoft Paint project has a damaged bit-depth property.");
        if (pixi[4] != channels || pixi.Length != 5 + channels)
            throw new InvalidDataException("A layer of this Microsoft Paint project's channel bit depths do not match its pixel format.");
        for (var i = 0; i < channels; i++)
        {
            if (pixi[5 + i] != bitDepth)
                throw new InvalidDataException("A layer of this Microsoft Paint project's channel bit depths do not match its pixel format.");
        }
    }

    private static void ValidateColr(Dictionary<string, byte[]> props)
    {
        if (!props.TryGetValue("colr", out var colr))
            return;
        if (colr.Length < 11)
            throw new InvalidDataException("A layer of this Microsoft Paint project has a damaged colour property.");
        if (PaintFile.Tag(colr.AsSpan(0, 4)) != "nclx")
            throw new InvalidDataException("A layer of this Microsoft Paint project uses a colour profile Filee can't apply.");
        var primaries = BinaryPrimitives.ReadUInt16BigEndian(colr.AsSpan(4));
        var transfer = BinaryPrimitives.ReadUInt16BigEndian(colr.AsSpan(6));
        var matrix = BinaryPrimitives.ReadUInt16BigEndian(colr.AsSpan(8));
        var fullRange = (colr[10] & 0x80) != 0;
        if (primaries != 1 || transfer != 13 || matrix != 0 || !fullRange)
            throw new InvalidDataException("A layer of this Microsoft Paint project is not sRGB, which Filee can't convert yet.");
    }

    private static bool ReadCmpC(Dictionary<string, byte[]> props)
    {
        if (!props.TryGetValue("cmpC", out var cmpC))
            return false;
        if (cmpC.Length < 9 || cmpC[0] != 0)
            throw new InvalidDataException("A layer of this Microsoft Paint project has a damaged compression property.");
        var algorithm = PaintFile.Tag(cmpC.AsSpan(4, 4));
        if (algorithm != "defl")
            throw new InvalidDataException($"A layer of this Microsoft Paint project is compressed with '{algorithm}', which Filee can't read.");
        if (cmpC[8] != 0)
            throw new InvalidDataException("A layer of this Microsoft Paint project compresses its pixels in units Filee can't read.");
        return true;
    }

    private static void Duplicate(int slot, Channel channel)
    {
        if (slot >= 0)
            throw new InvalidDataException($"A layer of this Microsoft Paint project has more than one {channel} channel.");
    }
}
