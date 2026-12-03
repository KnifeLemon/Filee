// Blu-ray Presentation Graphic Stream (PGS, .sup) reader: streams display sets, BT.709 palettes and RLE bitmaps into timed captions.

using System.Buffers;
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

    /// <summary>Largest width or height (in pixels) accepted for a single PGS bitmap to reject corrupt headers.</summary>
    internal const int MaxObjectDimension = 4096;

    /// <summary>Largest single PGS bitmap accepted (4096 × 4096 pixels) to reject corrupt headers.</summary>
    internal const long MaxObjectPixels = (long)MaxObjectDimension * MaxObjectDimension;

    /// <summary>Maximum distinct object IDs retained within a single PGS epoch (per the Blu-ray PGS object buffer limit).</summary>
    internal const int MaxObjectsPerEpoch = 64;

    /// <summary>Cap on assembled RLE payload per object (16 MB).</summary>
    internal const int MaxObjectDataBytes = 16 * 1024 * 1024;

    /// <summary>Cap on total RLE payload bytes retained across all objects in a single epoch (32 MB).</summary>
    internal const long MaxEpochRleBytes = 32L * 1024 * 1024;

    /// <summary>Cap on fragment slices stored per object so hostile streams cannot inflate slice lists.</summary>
    private const int MaxSlicesPerObject = 4096;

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

        var canSeek = stream.CanSeek;
        var epochRleLimit = canSeek ? Math.Min(MaxEpochRleBytes, stream.Length) : MaxEpochRleBytes;

        var payloadBuffer = new byte[ushort.MaxValue];
        var palettes = new Dictionary<byte, byte[]>();
        var objects = new Dictionary<ushort, StoredObject>();
        var pendingObjects = new Dictionary<ushort, PendingObject>();
        long epochRleBytes = 0;

        ParsedPcs? currentPcs = null;
        ActiveCaption? active = null;
        var yielded = 0;

        while (yielded < MaxCaptions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var pts = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(2, 4));
            var type = header[10];
            var size = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(11, 2));
            var payloadOffset = canSeek ? stream.Position : 0;
            if (size > 0 && !ReadExact(stream, payloadBuffer.AsSpan(0, size)))
                break; // truncated trailing segment

            var payload = payloadBuffer.AsSpan(0, size);

            switch (type)
            {
                case SegmentPcs:
                    currentPcs = ParsePcs(payload, pts);
                    if (currentPcs is { State: StateEpochStart })
                    {
                        if (active is { NeedsRerender: true })
                            MaterializeActive(stream, active, objects);
                        palettes.Clear();
                        objects.Clear();
                        pendingObjects.Clear();
                        epochRleBytes = 0;
                    }
                    break;

                case SegmentPds:
                    if (currentPcs is not null)
                        ParsePds(payload, palettes);
                    break;

                case SegmentOds:
                    if (currentPcs is not null)
                        ParseOds(payload, payloadOffset, canSeek, epochRleLimit, pendingObjects, objects, ref epochRleBytes, active, stream);
                    break;

                case SegmentWds:
                    // Window definitions are not needed for OCR; objects carry their own frame coordinates.
                    break;

                case SegmentEnd:
                    if (currentPcs is not null)
                    {
                        var finished = ApplyDisplaySet(stream, currentPcs, palettes, objects, ref active);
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
            if (active.NeedsRerender)
                MaterializeActive(stream, active, objects);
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
        if (rle.IsEmpty || width <= 0 || height <= 0)
            return [];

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

    private static void ParseOds(
        ReadOnlySpan<byte> payload,
        long payloadOffset,
        bool canSeek,
        long epochRleLimit,
        Dictionary<ushort, PendingObject> pending,
        Dictionary<ushort, StoredObject> objects,
        ref long epochRleBytes,
        ActiveCaption? active,
        Stream stream)
    {
        if (payload.Length < 4)
            return;
        var objectId = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(0, 2));
        var sequence = payload[3];
        var isFirst = (sequence & SequenceFirst) != 0;
        var isLast = (sequence & SequenceLast) != 0;

        PendingObject? state;
        int fragmentOffsetInPayload;
        if (isFirst)
        {
            if (payload.Length < 11)
                return;
            var width = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(7, 2));
            var height = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(9, 2));
            if (width == 0 || height == 0 || width > MaxObjectDimension || height > MaxObjectDimension || (long)width * height > MaxObjectPixels)
            {
                RemovePending(pending, objectId, ref epochRleBytes);
                return;
            }
            if (!objects.ContainsKey(objectId) && !pending.ContainsKey(objectId)
                && CountDistinctObjects(objects, pending) >= MaxObjectsPerEpoch)
                return;

            RemovePending(pending, objectId, ref epochRleBytes);
            state = new PendingObject(width, height, canSeek);
            pending[objectId] = state;
            fragmentOffsetInPayload = 11;
        }
        else
        {
            if (!pending.TryGetValue(objectId, out state))
                return;
            fragmentOffsetInPayload = 4;
        }

        var fragmentLength = payload.Length - fragmentOffsetInPayload;
        if (fragmentLength > 0)
        {
            if (state.TotalBytes + fragmentLength > MaxObjectDataBytes
                || epochRleBytes + fragmentLength > epochRleLimit
                || (state.Slices is not null && state.Slices.Count >= MaxSlicesPerObject))
            {
                RemovePending(pending, objectId, ref epochRleBytes);
                return;
            }

            if (state.CanSeek)
            {
                state.Slices ??= [];
                state.Slices.Add((payloadOffset + fragmentOffsetInPayload, fragmentLength));
            }
            else
            {
                state.Buffer ??= new MemoryStream();
                state.Buffer.Write(payload[fragmentOffsetInPayload..]);
            }
            state.TotalBytes += fragmentLength;
            epochRleBytes += fragmentLength;
        }

        if (isLast)
        {
            pending.Remove(objectId);
            if (active is { NeedsRerender: true } && active.UsesObject(objectId))
                MaterializeActive(stream, active, objects);

            if (objects.TryGetValue(objectId, out var existing))
                epochRleBytes -= existing.TotalRleBytes;

            var inlineRle = state.Buffer is { Length: > 0 } ? state.Buffer.ToArray() : null;
            var slices = state.Slices is { Count: > 0 } ? state.Slices : null;
            objects[objectId] = new StoredObject(state.Width, state.Height, state.TotalBytes, slices, inlineRle);
        }
    }

    private static void RemovePending(Dictionary<ushort, PendingObject> pending, ushort objectId, ref long epochRleBytes)
    {
        if (pending.Remove(objectId, out var old))
            epochRleBytes -= old.TotalBytes;
    }

    private static int CountDistinctObjects(Dictionary<ushort, StoredObject> objects, Dictionary<ushort, PendingObject> pending)
    {
        var count = objects.Count;
        foreach (var id in pending.Keys)
        {
            if (!objects.ContainsKey(id))
                count++;
        }
        return count;
    }

    private static PgsCaption? ApplyDisplaySet(
        Stream stream,
        ParsedPcs pcs,
        Dictionary<byte, byte[]> palettes,
        Dictionary<ushort, StoredObject> objects,
        ref ActiveCaption? active)
    {
        var pts = PtsToTimeSpan(pcs.Pts);

        // Palette-only updates animate fades or highlights on the current caption without splitting it.
        // Compare alpha via the active caption's 256-entry palette-index histogram so fade frames do not re-render.
        if (pcs.PaletteUpdateOnly)
        {
            if (active is not null && palettes.TryGetValue(pcs.PaletteId, out var updatedPalette))
            {
                var updatedAlpha = PaletteAlphaSum(active.UsedIndexCounts, updatedPalette);
                if (updatedAlpha > active.BestAlphaSum)
                {
                    active.BestAlphaSum = updatedAlpha;
                    active.BestPalette = updatedPalette;
                    active.NeedsRerender = true;
                }
            }
            return null;
        }

        if (pcs.Objects.Count == 0)
            return Flush(stream, objects, ref active, pts);

        var finished = Flush(stream, objects, ref active, pts);

        if (palettes.TryGetValue(pcs.PaletteId, out var palette))
        {
            var indexCounts = new long[256];
            var rendered = RenderObjects(stream, pcs.Objects, palette, objects, indexCounts);
            if (rendered.Count > 0)
            {
                var alphaSum = PaletteAlphaSum(indexCounts, palette);
                active = new ActiveCaption(pts, pcs.Objects, rendered, indexCounts, palette, alphaSum);
            }
        }

        return finished;
    }

    private static PgsCaption? Flush(
        Stream stream,
        Dictionary<ushort, StoredObject> objects,
        ref ActiveCaption? active,
        TimeSpan end)
    {
        if (active is null)
            return null;
        PgsCaption? completed = null;
        if (end > active.Start)
        {
            if (active.NeedsRerender)
                MaterializeActive(stream, active, objects);
            completed = new PgsCaption(active.Start, end, active.Bitmaps);
        }
        active = null;
        return completed;
    }

    private static void MaterializeActive(
        Stream stream,
        ActiveCaption active,
        Dictionary<ushort, StoredObject> objects)
    {
        active.Bitmaps = RenderObjects(stream, active.Specs, active.BestPalette, objects, indexCounts: null);
        active.NeedsRerender = false;
    }

    private static List<PgsBitmap> RenderObjects(
        Stream stream,
        IReadOnlyList<CompositionObject> specs,
        byte[] palette,
        Dictionary<ushort, StoredObject> objects,
        long[]? indexCounts)
    {
        var rendered = new List<PgsBitmap>(specs.Count);
        Dictionary<ushort, byte[]>? decodedCache = specs.Count > 1 ? [] : null;
        long captionBytes = 0;
        foreach (var spec in specs)
        {
            if (!objects.TryGetValue(spec.ObjectId, out var obj) || obj.TotalRleBytes == 0)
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

            byte[] indices;
            if (decodedCache is not null)
            {
                if (!decodedCache.TryGetValue(spec.ObjectId, out indices!))
                {
                    indices = DecodeObject(stream, obj);
                    decodedCache[spec.ObjectId] = indices;
                }
            }
            else
            {
                indices = DecodeObject(stream, obj);
            }

            if (indices.Length < obj.Width * obj.Height)
                continue;

            var rgba = new byte[byteCount];
            for (var row = 0; row < height; row++)
            {
                var srcRow = (srcY + row) * obj.Width + srcX;
                var dstRow = row * width * 4;
                for (var col = 0; col < width; col++)
                {
                    var index = indices[srcRow + col];
                    if (indexCounts is not null)
                        indexCounts[index]++;
                    var p = index * 4;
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

    private static byte[] DecodeObject(Stream stream, StoredObject obj)
    {
        if (obj.TotalRleBytes == 0)
            return [];
        if (obj.InlineRle is not null)
            return DecodeRle(obj.InlineRle, obj.Width, obj.Height);
        if (obj.Slices is null)
            return [];

        var rented = ArrayPool<byte>.Shared.Rent(obj.TotalRleBytes);
        var savedPosition = stream.Position;
        try
        {
            var written = 0;
            foreach (var (offset, length) in obj.Slices)
            {
                stream.Position = offset;
                if (!ReadExact(stream, rented.AsSpan(written, length)))
                    return [];
                written += length;
            }
            return DecodeRle(rented.AsSpan(0, written), obj.Width, obj.Height);
        }
        finally
        {
            stream.Position = savedPosition;
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static long PaletteAlphaSum(long[] indexCounts, byte[] palette)
    {
        long sum = 0;
        for (var i = 0; i < 256; i++)
            sum += indexCounts[i] * palette[i * 4 + 3];
        return sum;
    }

    private static byte ClampByte(double value) => (byte)Math.Clamp((int)Math.Round(value), 0, 255);

    private sealed record CompositionObject(ushort ObjectId, int X, int Y, bool Cropped, int CropX, int CropY, int CropWidth, int CropHeight);
    private sealed record ParsedPcs(uint Pts, byte State, bool PaletteUpdateOnly, byte PaletteId, IReadOnlyList<CompositionObject> Objects);

    private sealed class PendingObject(int width, int height, bool canSeek)
    {
        public int Width { get; } = width;
        public int Height { get; } = height;
        public bool CanSeek { get; } = canSeek;
        public int TotalBytes { get; set; }
        public List<(long Offset, int Length)>? Slices { get; set; }
        public MemoryStream? Buffer { get; set; }
    }

    private sealed record StoredObject(
        int Width,
        int Height,
        int TotalRleBytes,
        IReadOnlyList<(long Offset, int Length)>? Slices,
        byte[]? InlineRle);

    private sealed class ActiveCaption(
        TimeSpan start,
        IReadOnlyList<CompositionObject> specs,
        IReadOnlyList<PgsBitmap> bitmaps,
        long[] usedIndexCounts,
        byte[] bestPalette,
        long bestAlphaSum)
    {
        public TimeSpan Start { get; } = start;
        public IReadOnlyList<CompositionObject> Specs { get; } = specs;
        public IReadOnlyList<PgsBitmap> Bitmaps { get; set; } = bitmaps;
        public long[] UsedIndexCounts { get; } = usedIndexCounts;
        public byte[] BestPalette { get; set; } = bestPalette;
        public long BestAlphaSum { get; set; } = bestAlphaSum;
        public bool NeedsRerender { get; set; }

        public bool UsesObject(ushort objectId)
        {
            foreach (var spec in Specs)
            {
                if (spec.ObjectId == objectId)
                    return true;
            }
            return false;
        }
    }
}
