// Reads Microsoft Paint's layered .paint projects (#2191) into one flattened picture as Paint shows it: the canvas
// starts with the overlay's fill colour, then each layer (bottom to top, at its offset, clipped to the canvas) is
// composited over it with normal alpha blending. Read by Filee itself so the picture reaches PNG, JPG, WebP, PDF and
// every other picture target through the normal image pipeline; ImageMagick's bundled build has no Paint reader.

using System.Buffers.Binary;
using System.IO.Compression;
using ImageMagick;

namespace Filee.Engines.Magick;

internal static class PaintProject
{
    /// <summary>The longest canvas side Filee reads, as for Paint.NET and GIMP pictures.</summary>
    internal const int MaxSide = 65_535;

    /// <summary>The most pixels all layers of one project may have together, as for Paint.NET (1 GB of BGRA).</summary>
    internal const long MaxPixels = PaintFile.MaxPixels;

    private const int MaxLayers = 4_096;
    private const int MaxOverlayBytes = 18 + MaxLayers * 8;

    private sealed record Layer(uint ItemId, PaintLayerSpec Spec, long OffsetX, long OffsetY);

    /// <summary>Reads the picture as Paint shows it: every layer over the canvas fill colour.</summary>
    /// <exception cref="InvalidDataException">The file is damaged, protected or not a Paint project Filee can read.</exception>
    public static MagickImage ReadFlattened(string path, CancellationToken cancellationToken = default)
    {
        using var file = PaintFile.Open(path);
        var primary = file.Items[file.PrimaryItem];
        if (primary.Type != "iovl")
        {
            if (primary.Type is "hvc1" or "av01" or "grid" or "iden")
            {
                throw new InvalidDataException(
                    "This .paint file is a HEIF picture, not a Microsoft Paint layered project; rename it with its picture extension or convert it as HEIC/AVIF.");
            }
            throw new InvalidDataException(
                $"This .paint file's primary picture has an unsupported type ({primary.Type}); it is not a Microsoft Paint layer composition Filee can read.");
        }
        var layerIds = LayerIds(file, primary.Id);
        var payload = file.ReadItem(primary.Id, MaxOverlayBytes);
        var (width, height, fill, offsets) = ParseOverlay(payload, layerIds.Count);
        if ((long)width * height > MaxPixels)
            throw new InvalidDataException("This Microsoft Paint project is too large to convert.");

        var layers = new List<Layer>(layerIds.Count);
        long totalPixels = 0;
        for (var i = 0; i < layerIds.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = layerIds[i];
            if (!file.Items.TryGetValue(id, out var item))
                throw new InvalidDataException("This Microsoft Paint project is missing one of its layers.");
            if (item.Protection != 0)
                throw PaintFile.Protected;
            if (item.Type != "unci")
                throw new InvalidDataException($"A layer of this Microsoft Paint project has an unsupported item type ({item.Type}).");
            var spec = PaintLayerFormat.Read(file, id);
            totalPixels += (long)spec.Width * spec.Height;
            if (totalPixels > MaxPixels)
                throw new InvalidDataException("This Microsoft Paint project is too large to convert.");
            layers.Add(new Layer(id, spec, offsets[i].X, offsets[i].Y));
        }

        var canvas = new byte[checked(width * height * 4)];
        FillCanvas(canvas, fill.B, fill.G, fill.R, fill.A);
        foreach (var layer in layers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var raw = DecodeLayer(file, layer.ItemId, layer.Spec, cancellationToken);
            BlendLayer(canvas, width, height, raw, layer.Spec, layer.OffsetX, layer.OffsetY, cancellationToken);
        }
        var image = new MagickImage();
        try
        {
            image.ReadPixels(canvas, new PixelReadSettings((uint)width, (uint)height, StorageType.Char, PixelMapping.BGRA));
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    private static List<uint> LayerIds(PaintFile file, uint primaryId)
    {
        var ids = new List<uint>();
        foreach (var reference in file.References)
        {
            if (reference.Type != "dimg" || reference.From != primaryId)
                continue;
            foreach (var id in reference.To)
            {
                if (ids.Count == MaxLayers)
                    throw new InvalidDataException($"This Microsoft Paint project has more than {MaxLayers} layers.");
                ids.Add(id);
            }
        }
        return ids;
    }

    private static (int Width, int Height, (byte R, byte G, byte B, byte A) Fill, List<(long X, long Y)> Offsets)
        ParseOverlay(byte[] payload, int layerCount)
    {
        if (payload.Length < 14)
            throw new InvalidDataException("This Microsoft Paint project's overlay is cut off.");
        var version = payload[0];
        if (version != 0)
            throw new InvalidDataException($"This Microsoft Paint project's overlay uses version {version}, which Filee can't read.");
        var flags = payload[1];
        if ((flags & ~1) != 0)
            throw new InvalidDataException("This Microsoft Paint project's overlay sets reserved flags Filee can't read.");
        var wide = (flags & 1) != 0;
        var header = wide ? 18 : 14;
        var stride = wide ? 8 : 4;
        var expected = header + (long)layerCount * stride;
        if (payload.Length != expected)
            throw new InvalidDataException("This Microsoft Paint project's overlay does not match its layer count.");
        var fillR = (byte)(BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(2)) >> 8);
        var fillG = (byte)(BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(4)) >> 8);
        var fillB = (byte)(BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(6)) >> 8);
        var fillA = (byte)(BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(8)) >> 8);
        uint width;
        uint height;
        if (wide)
        {
            width = BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(10));
            height = BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(14));
        }
        else
        {
            width = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(10));
            height = BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(12));
        }
        if (width is 0 or > MaxSide || height is 0 or > MaxSide)
            throw new InvalidDataException("This Microsoft Paint project's canvas is too large or empty.");
        var offsets = new List<(long, long)>(layerCount);
        var pos = header;
        for (var i = 0; i < layerCount; i++)
        {
            long x, y;
            if (wide)
            {
                x = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(pos));
                y = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(pos + 4));
                pos += 8;
            }
            else
            {
                x = BinaryPrimitives.ReadInt16BigEndian(payload.AsSpan(pos));
                y = BinaryPrimitives.ReadInt16BigEndian(payload.AsSpan(pos + 2));
                pos += 4;
            }
            offsets.Add((x, y));
        }
        return ((int)width, (int)height, (fillR, fillG, fillB, fillA), offsets);
    }

    private static void FillCanvas(byte[] canvas, byte b, byte g, byte r, byte a)
    {
        // BGRA bytes, matching ImageMagick's byte order for canvas.
        if (b == g && g == r && r == a)
        {
            canvas.AsSpan().Fill(a);
            return;
        }
        for (var i = 0; i < canvas.Length; i += 4)
        {
            canvas[i] = b;
            canvas[i + 1] = g;
            canvas[i + 2] = r;
            canvas[i + 3] = a;
        }
    }

    private static byte[] DecodeLayer(PaintFile file, uint itemId, PaintLayerSpec spec, CancellationToken cancellationToken)
    {
        var format = spec.Format;
        var expected = (long)spec.Width * spec.Height * format.PixelStride;
        if (expected > int.MaxValue)
            throw new InvalidDataException("This Microsoft Paint project is too large to convert.");
        var length = file.ItemLength(itemId);
        if (!format.Compressed)
        {
            if (length != expected)
                throw new InvalidDataException("A layer of this Microsoft Paint project does not match the size of its pixels.");
            var raw = new byte[expected];
            using var input = file.OpenItem(itemId);
            input.ReadExactly(raw);
            return raw;
        }
        if (length <= 0)
            throw new InvalidDataException("A layer of this Microsoft Paint project has no compressed pixels.");
        if (length < long.MaxValue / PaintFile.MaxPackingRatio - 1024
            && expected > (length + 1024) * PaintFile.MaxPackingRatio)
        {
            throw new InvalidDataException("A layer of this Microsoft Paint project is too small to hold its pixels.");
        }
        var buffer = new byte[expected];
        using var source = file.OpenItem(itemId);
        using var deflate = new DeflateStream(source, CompressionMode.Decompress);
        var read = 0;
        while (read < buffer.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int got;
            try
            {
                got = deflate.Read(buffer, read, Math.Min(buffer.Length - read, 128 * 1024));
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException("A layer of this Microsoft Paint project has damaged compressed pixels.", ex);
            }
            if (got == 0)
                break;
            read += got;
        }
        if (read != buffer.Length)
            throw new InvalidDataException($"A layer of this Microsoft Paint project is cut off inside its compressed pixels (read {read} of {buffer.Length} from {length} bytes).");
        int extra;
        try
        {
            extra = deflate.ReadByte();
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("A layer of this Microsoft Paint project has damaged compressed pixels.", ex);
        }
        if (extra != -1)
            throw new InvalidDataException("A layer of this Microsoft Paint project unpacks to more pixels than its size.");
        return buffer;
    }

    private static void BlendLayer(byte[] canvas, int canvasWidth, int canvasHeight, byte[] raw,
        PaintLayerSpec spec, long offsetX, long offsetY, CancellationToken cancellationToken)
    {
        var format = spec.Format;
        var stride = format.PixelStride;
        var startX = Math.Max(0L, -offsetX);
        var endX = Math.Min((long)spec.Width, canvasWidth - offsetX);
        var startY = Math.Max(0L, -offsetY);
        var endY = Math.Min((long)spec.Height, canvasHeight - offsetY);
        if (startX >= endX || startY >= endY)
            return;
        for (var y = (int)startY; y < endY; y++)
        {
            if ((y & 63) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var sourceRow = y * spec.Width;
            var targetRow = (int)(offsetY + y) * canvasWidth;
            for (var x = (int)startX; x < endX; x++)
            {
                var pixel = (sourceRow + x) * stride;
                int r, g, b;
                if (format.RedSlot == format.GreenSlot && format.GreenSlot == format.BlueSlot)
                {
                    r = g = b = Channel(raw, pixel, format.RedSlot, format);
                }
                else
                {
                    r = Channel(raw, pixel, format.RedSlot, format);
                    g = Channel(raw, pixel, format.GreenSlot, format);
                    b = Channel(raw, pixel, format.BlueSlot, format);
                }
                var a = format.AlphaSlot >= 0 ? Channel(raw, pixel, format.AlphaSlot, format) : 255;
                if (a == 0)
                    continue;
                var target = (targetRow + (int)(offsetX + x)) * 4;
                if (a == 255)
                {
                    canvas[target] = (byte)b;
                    canvas[target + 1] = (byte)g;
                    canvas[target + 2] = (byte)r;
                    canvas[target + 3] = 255;
                    continue;
                }
                var bottom = canvas[target + 3];
                if (bottom == 0)
                {
                    canvas[target] = (byte)b;
                    canvas[target + 1] = (byte)g;
                    canvas[target + 2] = (byte)r;
                    canvas[target + 3] = (byte)a;
                    continue;
                }
                var both = Scale(bottom, a);
                var onlyBottom = bottom - both;
                var total = onlyBottom + a;
                canvas[target] = (byte)((canvas[target] * onlyBottom + b * a + total / 2) / total);
                canvas[target + 1] = (byte)((canvas[target + 1] * onlyBottom + g * a + total / 2) / total);
                canvas[target + 2] = (byte)((canvas[target + 2] * onlyBottom + r * a + total / 2) / total);
                canvas[target + 3] = (byte)total;
            }
        }
    }

    private static int Channel(byte[] raw, int pixel, int slot, PaintLayerFormat format)
    {
        if (format.BytesPerComponent == 1)
            return raw[pixel + slot];
        var index = pixel + slot * 2;
        int value = format.LittleEndian
            ? raw[index] | (raw[index + 1] << 8)
            : (raw[index] << 8) | raw[index + 1];
        return value >> 8;
    }

    /// <summary>a × b / 255, rounded, as <see cref="PaintNet.Blend"/> blends its layers.</summary>
    private static int Scale(int a, int b)
    {
        var product = a * b + 128;
        return (product + (product >> 8)) >> 8;
    }
}
