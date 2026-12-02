// Blu-ray Presentation Graphic Stream (PGS, .sup) reader: streams display sets, BT.709 palettes and RLE bitmaps into timed captions.

using System.Buffers.Binary;
using Filee.Core.Conversion;

namespace Filee.Engines.Subtitles;

/// <summary>One decoded picture object positioned on the video frame.</summary>
internal sealed record PgsBitmap(int X, int Y, int Width, int Height, byte[] Rgba);

/// <summary>One timed subtitle display containing one or more bitmap objects.</summary>
internal sealed record PgsCaption(TimeSpan Start, TimeSpan End, IReadOnlyList<PgsBitmap> Objects);

/// <summary>Streams Blu-ray PGS (<c>.sup</c>) picture subtitle segments into timed RGBA captions.</summary>
internal static class PgsReader
{
    private const byte SegmentPds = 0x14;
    private const byte SegmentOds = 0x15;
    private const byte SegmentPcs = 0x16;
    private const byte SegmentWds = 0x17;
    private const byte SegmentEnd = 0x80;

    private const byte StateEpochStart = 0x80;
    private const byte PaletteUpdateOnlyFlag = 0x80;
    private const byte CroppedFlag = 0x40;
    private const byte SequenceFirst = 0x80;
    private const byte SequenceLast = 0x40;

    /// <summary>Duration given to a final caption that is never cleared before end of file.</summary>
    internal static readonly TimeSpan DefaultLastDuration = TimeSpan.FromSeconds(5);

    /// <summary>Largest single PGS bitmap accepted (4096 × 4096 pixels) to reject corrupt headers.</summary>
    internal const long MaxObjectPixels = 4096L * 4096;

    /// <summary>Cap on assembled RLE payload per object (16 MB).</summary>
    internal const int MaxObjectDataBytes = 16 * 1024 * 1024;

    /// <summary>Cap on RGBA bytes decoded for a single caption so live memory stays bounded.</summary>
    internal const long MaxCaptionBytes = 64L * 1024 * 1024;

    /// <summary>Cap on total captions yielded from one file to bound hostile or malformed streams.</summary>
    internal const int MaxCaptions = 100_000;

    /// <summary>
    /// Streams captions from a <c>.sup</c> stream, yielding each caption as soon as the next display set ends or
    /// replaces it so callers can process and discard its RGBA bitmaps immediately.
    /// </summary>
    /// <exception cref="ConversionRefusedException">The stream does not start with PGS magic or yields no captions.</exception>
    public static IEnumerable<PgsCaption> Read(Stream stream, CancellationToken cancellationToken = default)
    {
        var header = new byte[13];
        if (!ReadExact(stream, header) || header[0] != (byte)'P' || header[1] != (byte)'G')
            throw new ConversionRefusedException("error.sup_no_captions");

        var payloadBuffer = new byte[ushort.MaxValue];
        var palettes = new Dictionary<byte, byte[]>();
        var objects = new Dictionary<ushort, DecodedObject>();
        var pendingObjects = new Dictionary<ushort, PendingObject>();

        ParsedPcs? currentPcs = null;
        ActiveCaption? active = null;
        var yielded = 0;

        while (yielded < MaxCaptions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var pts = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(2, 4));
            var type = header[10];
            var size = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(11, 2));
            if (size > 0 && !ReadExact(stream, payloadBuffer.AsSpan(0, size)))
                break; // truncated trailing segment

            var payload = payloadBuffer.AsSpan(0, size);

            switch (type)
            {
                case SegmentPcs:
                    currentPcs = ParsePcs(payload, pts);
                    if (currentPcs is { State: StateEpochStart })
                    {
                        palettes.Clear();
                        objects.Clear();
                        pendingObjects.Clear();
                    }
                    break;

                case SegmentPds:
                    ParsePds(payload, palettes);
                    break;

                case SegmentOds:
                    ParseOds(payload, pendingObjects, objects);
                    break;

                case SegmentWds:
                    // Window definitions are not needed for OCR; objects carry their own frame coordinates.
                    break;

                case SegmentEnd:
                    if (currentPcs is not null)
                    {
                        var finished = ApplyDisplaySet(currentPcs, palettes, objects, ref active);
                        currentPcs = null;
                        if (finished is not null)
                        {
                            yielded++;
                            yield return finished;
                            if (yielded >= MaxCaptions)
                                yield break;
                        }
                    }
                    break;
            }

            if (!ReadExact(stream, header) || header[0] != (byte)'P' || header[1] != (byte)'G')
                break;
        }

        if (active is not null && yielded < MaxCaptions)
        {
            yielded++;
            yield return new PgsCaption(active.Start, active.Start + DefaultLastDuration, active.Bitmaps);
        }

        if (yielded == 0)
            throw new ConversionRefusedException("error.sup_no_captions");
    }

    /// <summary>Converts 90 kHz PGS presentation timestamps to a <see cref="TimeSpan"/>.</summary>
    internal static TimeSpan PtsToTimeSpan(uint pts) =>
        TimeSpan.FromTicks((long)pts * 1000 / 9);

    /// <summary>Converts limited-range BT.709 YCbCr (Y 16–235, Cb/Cr 16–240) to clamped sRGB bytes.</summary>
    internal static (byte R, byte G, byte B) YCbCrToRgb(byte y, byte cb, byte cr)
    {
        var yd = 1.1643835616438356 * (y - 16);
        var cbd = cb - 128;
        var crd = cr - 128;
        var r = ClampByte(yd + 1.7927410714285714 * crd);
        var g = ClampByte(yd - 0.21324861427372963 * cbd - 0.532909328559444 * crd);
        var b = ClampByte(yd + 2.1124017857142854 * cbd);
        return (r, g, b);
    }

    /// <summary>Decodes PGS run-length encoded palette indices into a <paramref name="width"/> × <paramref name="height"/> buffer.</summary>
    internal static byte[] DecodeRle(ReadOnlySpan<byte> rle, int width, int height)
    {
        var pixels = new byte[width * height];
        var x = 0;
        var y = 0;
        var i = 0;
        while (i < rle.Length && y < height)
        {
            var b = rle[i++];
            if (b != 0)
            {
                if (x < width)
                    pixels[y * width + x] = b;
                x++;
                continue;
            }
            if (i >= rle.Length)
                break;

            var flag = rle[i++];
            if (flag == 0)
            {
                x = 0;
                y++;
                continue;
            }

            int count;
            byte color;
            switch (flag & 0xC0)
            {
                case 0x00:
                    count = flag & 0x3F;
                    color = 0;
                    break;
                case 0x40:
                    if (i >= rle.Length)
                        return pixels;
                    count = ((flag & 0x3F) << 8) | rle[i++];
                    color = 0;
                    break;
                case 0x80:
                    if (i >= rle.Length)
                        return pixels;
                    count = flag & 0x3F;
                    color = rle[i++];
                    break;
                default:
                    if (i + 1 >= rle.Length)
                        return pixels;
                    count = ((flag & 0x3F) << 8) | rle[i++];
                    color = rle[i++];
                    break;
            }

            if (x < width && count > 0)
            {
                var writable = Math.Min(count, width - x);
                if (color != 0)
                    pixels.AsSpan(y * width + x, writable).Fill(color);
                x += writable;
            }
        }
        return pixels;
    }

    private static bool ReadExact(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read <= 0)
                return false;
            total += read;
        }
        return true;
    }

    private static ParsedPcs? ParsePcs(ReadOnlySpan<byte> payload, uint pts)
    {
        if (payload.Length < 11)
            return null;
        var state = payload[7];
        var paletteUpdateOnly = (payload[8] & PaletteUpdateOnlyFlag) != 0;
        var paletteId = payload[9];
        var objectCount = payload[10];
        var objects = new List<CompositionObject>(objectCount);

        var pos = 11;
        for (var i = 0; i < objectCount; i++)
        {
            if (pos + 8 > payload.Length)
                break;
            var objectId = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos, 2));
            var cropped = (payload[pos + 3] & CroppedFlag) != 0;
            var x = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos + 4, 2));
            var y = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos + 6, 2));
            pos += 8;

            int cropX = 0, cropY = 0, cropW = 0, cropH = 0;
            if (cropped)
            {
                if (pos + 8 > payload.Length)
                    break;
                cropX = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos, 2));
                cropY = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos + 2, 2));
                cropW = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos + 4, 2));
                cropH = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(pos + 6, 2));
                pos += 8;
            }
            objects.Add(new CompositionObject(objectId, x, y, cropped, cropX, cropY, cropW, cropH));
        }

        return new ParsedPcs(pts, state, paletteUpdateOnly, paletteId, objects);
    }

    private static void ParsePds(ReadOnlySpan<byte> payload, Dictionary<byte, byte[]> palettes)
    {
        if (payload.Length < 2)
            return;
        var paletteId = payload[0];
        var rgba = new byte[256 * 4];
        for (var pos = 2; pos + 5 <= payload.Length; pos += 5)
        {
            var entry = payload[pos];
            var (r, g, b) = YCbCrToRgb(payload[pos + 1], payload[pos + 3], payload[pos + 2]);
            var alpha = payload[pos + 4];
            var idx = entry * 4;
            rgba[idx] = r;
            rgba[idx + 1] = g;
            rgba[idx + 2] = b;
            rgba[idx + 3] = alpha;
        }
        palettes[paletteId] = rgba;
    }

    private static void ParseOds(ReadOnlySpan<byte> payload, Dictionary<ushort, PendingObject> pending, Dictionary<ushort, DecodedObject> objects)
    {
        if (payload.Length < 4)
            return;
        var objectId = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(0, 2));
        var sequence = payload[3];
        var isFirst = (sequence & SequenceFirst) != 0;
        var isLast = (sequence & SequenceLast) != 0;

        PendingObject? state;
        ReadOnlySpan<byte> fragment;
        if (isFirst)
        {
            if (payload.Length < 11)
                return;
            var width = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(7, 2));
            var height = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(9, 2));
            if (width == 0 || height == 0 || (long)width * height > MaxObjectPixels)
            {
                pending.Remove(objectId);
                return;
            }
            state = new PendingObject(width, height, new MemoryStream());
            pending[objectId] = state;
            fragment = payload[11..];
        }
        else
        {
            if (!pending.TryGetValue(objectId, out state))
                return;
            fragment = payload[4..];
        }

        if (state.Data.Length + fragment.Length > MaxObjectDataBytes)
        {
            pending.Remove(objectId);
            return;
        }
        state.Data.Write(fragment);

        if (isLast)
        {
            pending.Remove(objectId);
            var indices = DecodeRle(state.Data.GetBuffer().AsSpan(0, (int)state.Data.Length), state.Width, state.Height);
            objects[objectId] = new DecodedObject(state.Width, state.Height, indices);
        }
    }

    private static PgsCaption? ApplyDisplaySet(
        ParsedPcs pcs,
        Dictionary<byte, byte[]> palettes,
        Dictionary<ushort, DecodedObject> objects,
        ref ActiveCaption? active)
    {
        var pts = PtsToTimeSpan(pcs.Pts);

        // Palette-only updates animate fades or highlights on the current caption without splitting it.
        if (pcs.PaletteUpdateOnly)
        {
            if (active is not null && palettes.TryGetValue(pcs.PaletteId, out var updatedPalette))
            {
                var updated = RenderObjects(active.Specs, updatedPalette, objects);
                if (TotalAlpha(updated) > TotalAlpha(active.Bitmaps))
                    active = active with { Bitmaps = updated };
            }
            return null;
        }

        if (pcs.Objects.Count == 0)
            return Flush(ref active, pts);

        var finished = Flush(ref active, pts);

        if (palettes.TryGetValue(pcs.PaletteId, out var palette))
        {
            var rendered = RenderObjects(pcs.Objects, palette, objects);
            if (rendered.Count > 0)
                active = new ActiveCaption(pts, pcs.Objects, rendered);
        }

        return finished;
    }

    private static PgsCaption? Flush(ref ActiveCaption? active, TimeSpan end)
    {
        if (active is null)
            return null;
        var completed = end > active.Start ? new PgsCaption(active.Start, end, active.Bitmaps) : null;
        active = null;
        return completed;
    }

    private static List<PgsBitmap> RenderObjects(
        IReadOnlyList<CompositionObject> specs,
        byte[] palette,
        Dictionary<ushort, DecodedObject> objects)
    {
        var rendered = new List<PgsBitmap>(specs.Count);
        long captionBytes = 0;
        foreach (var spec in specs)
        {
            if (!objects.TryGetValue(spec.ObjectId, out var obj))
                continue;

            int srcX = 0, srcY = 0, width = obj.Width, height = obj.Height;
            if (spec.Cropped)
            {
                srcX = Math.Clamp(spec.CropX, 0, obj.Width);
                srcY = Math.Clamp(spec.CropY, 0, obj.Height);
                width = Math.Clamp(spec.CropWidth, 0, obj.Width - srcX);
                height = Math.Clamp(spec.CropHeight, 0, obj.Height - srcY);
            }
            if (width <= 0 || height <= 0)
                continue;

            var byteCount = (long)width * height * 4;
            if (captionBytes + byteCount > MaxCaptionBytes)
                break;

            var rgba = new byte[byteCount];
            for (var row = 0; row < height; row++)
            {
                var srcRow = (srcY + row) * obj.Width + srcX;
                var dstRow = row * width * 4;
                for (var col = 0; col < width; col++)
                {
                    var p = obj.Indices[srcRow + col] * 4;
                    var d = dstRow + col * 4;
                    rgba[d] = palette[p];
                    rgba[d + 1] = palette[p + 1];
                    rgba[d + 2] = palette[p + 2];
                    rgba[d + 3] = palette[p + 3];
                }
            }

            captionBytes += byteCount;
            rendered.Add(new PgsBitmap(spec.X, spec.Y, width, height, rgba));
        }
        return rendered;
    }

    private static long TotalAlpha(IReadOnlyList<PgsBitmap> bitmaps)
    {
        long sum = 0;
        foreach (var bitmap in bitmaps)
        {
            var rgba = bitmap.Rgba;
            for (var i = 3; i < rgba.Length; i += 4)
                sum += rgba[i];
        }
        return sum;
    }

    private static byte ClampByte(double value) => (byte)Math.Clamp((int)Math.Round(value), 0, 255);

    private sealed record CompositionObject(ushort ObjectId, int X, int Y, bool Cropped, int CropX, int CropY, int CropWidth, int CropHeight);
    private sealed record ParsedPcs(uint Pts, byte State, bool PaletteUpdateOnly, byte PaletteId, IReadOnlyList<CompositionObject> Objects);
    private sealed record PendingObject(int Width, int Height, MemoryStream Data);
    private sealed record DecodedObject(int Width, int Height, byte[] Indices);
    private sealed record ActiveCaption(TimeSpan Start, IReadOnlyList<CompositionObject> Specs, IReadOnlyList<PgsBitmap> Bitmaps);
}
