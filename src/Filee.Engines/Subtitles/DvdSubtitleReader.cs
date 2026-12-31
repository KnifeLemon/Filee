// DVD subtitles (subpictures, "VobSub") reader: the subtitle track of a DVD title as FFmpeg copies it into an MPEG
// program stream (DvdSubtitles), decoded into timed RGBA captions like Blu-ray PGS ones (PgsReader), so SubtitleOcr
// reads both the same way. A subpicture unit (SPU) is spread over one or more PES packets of private stream 1
// (sub-stream 0x20–0x3F): its size, the offset of its control sequences, then the picture in two interlaced fields of
// 2-bit run-length codes. The control sequences say when it shows and hides, its place on the frame, and which 4 of
// the title's 16 palette colours and which transparencies its 4 pixel values take. The palette is the title's
// (FFmpeg's "palette:" extradata, in RGB). Layout: https://dvd.sourceforge.net/dvdinfo/spu.html.
// VobSubReader has it read the pictures of a DVD rip's .sub.

using System.Buffers.Binary;

namespace Filee.Engines.Subtitles;

internal static class DvdSubtitleReader
{
    /// <summary>Shown this long when the subpicture says no stop time and no caption follows.</summary>
    internal static readonly TimeSpan DefaultDuration = TimeSpan.FromSeconds(5);

    /// <summary>Largest width or height accepted (DVD frames are 720 × 576 at most): rejects a damaged header.</summary>
    internal const int MaxDimension = 2048;

    /// <summary>MPEG presentation time stamps count 90 000 ticks a second.</summary>
    private const long TicksPerSecond = 90_000;

    /// <summary>A control sequence's delay counts in units of 1024 ticks of 90 kHz.</summary>
    private const int DelayUnit = 1024;

    private const byte PrivateStream1 = 0xBD;
    internal const byte FirstSubpicture = 0x20;
    private const byte LastSubpicture = 0x3F;

    /// <summary>
    /// The captions of the first subtitle sub-stream in <paramref name="programStream"/>, in order. A caption that says
    /// no stop time ends where the next one starts (at most <see cref="DefaultDuration"/> later); one that overlaps the
    /// next is cut there. Subpictures that show nothing (a clear) are left out.
    /// </summary>
    /// <param name="palette">The title's 16 colours, as 0xRRGGBB (missing entries read as grey); empty when unknown.</param>
    public static IEnumerable<PgsCaption> Read(byte[] programStream, IReadOnlyList<uint> palette, CancellationToken cancellationToken = default) =>
        Read(Units(programStream).Select(u => (u.Pts, u.Data)), palette, cancellationToken);

    /// <summary>The captions of <paramref name="units"/>, each with its time stamp, as above.</summary>
    internal static IEnumerable<PgsCaption> Read(IEnumerable<(long Pts, byte[] Unit)> units, IReadOnlyList<uint> palette, CancellationToken cancellationToken)
    {
        PgsCaption? pending = null;
        foreach (var (pts, unit) in units)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Decode(unit, pts, palette) is not { } caption)
                continue;
            if (pending is not null)
                yield return Ended(pending, caption.Start);
            pending = caption;
        }
        if (pending is not null)
            yield return Ended(pending, null);
    }

    /// <summary><paramref name="caption"/> ending no later than <paramref name="next"/>, and at its default length when it says none.</summary>
    private static PgsCaption Ended(PgsCaption caption, TimeSpan? next)
    {
        var end = caption.End > caption.Start ? caption.End : caption.Start + DefaultDuration;
        if (next is { } following && following > caption.Start && following < end)
            end = following;
        return caption with { End = end };
    }

    /// <summary>A subpicture unit and the time stamp of its first packet.</summary>
    /// <param name="Start">Where its first packet starts.</param>
    /// <param name="Previous">Where the packet of its sub-stream before that one starts; -1 for none.</param>
    internal readonly record struct Subpicture(long Pts, byte[] Data, int Start, int Previous);

    /// <summary>
    /// The subpicture units of a subtitle sub-stream, put back together from the PES packets they were cut into.
    /// </summary>
    /// <param name="subStream">Which one (<see cref="FirstSubpicture"/> and up); the first one found when null.</param>
    internal static IEnumerable<Subpicture> Units(byte[] data, int? subStream = null)
    {
        byte[]? unit = null;
        var filled = 0;
        long unitPts = 0;
        int unitStart = 0, unitPrevious = -1, last = -1;
        var at = 0;
        while (NextStartCode(data, at) is { } start)
        {
            var id = data[start + 3];
            at = start + 4;
            if (id == 0xB9)
                yield break;
            if (id == 0xBA)
            {
                // Pack header: MPEG-2 (marker bits 01) is 14 bytes plus stuffing, MPEG-1 12 bytes.
                if (at >= data.Length)
                    yield break;
                at = (data[at] & 0xC0) == 0x40
                    ? start + 14 + (start + 13 < data.Length ? data[start + 13] & 7 : 0)
                    : start + 12;
                continue;
            }
            if (at + 2 > data.Length)
                yield break;
            var length = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at));
            var end = Math.Min(data.Length, at + 2 + length);
            var body = data.AsSpan(at + 2, end - at - 2);
            at = end;
            if (id != PrivateStream1 || Payload(body, out var pts) is not { Length: > 1 } payload)
                continue;
            var stream = payload[0];
            if (stream is < FirstSubpicture or > LastSubpicture || (subStream is { } first && first != stream))
                continue;
            subStream = stream;
            var previous = last;
            last = start;
            var bytes = payload[1..];
            if (unit is null)
            {
                // A unit starts with its size; its first packet carries its time stamp.
                if (bytes.Length < 2 || pts is null)
                    continue;
                var size = BinaryPrimitives.ReadUInt16BigEndian(bytes);
                if (size < 4)
                    continue;
                unit = new byte[size];
                filled = 0;
                unitPts = pts.Value;
                (unitStart, unitPrevious) = (start, previous);
            }
            var take = Math.Min(bytes.Length, unit.Length - filled);
            bytes[..take].CopyTo(unit.AsSpan(filled));
            filled += take;
            if (filled == unit.Length)
            {
                yield return new Subpicture(unitPts, unit, unitStart, unitPrevious);
                unit = null;
            }
        }
    }

    /// <summary>Where the next <c>00 00 01</c> start code begins at or after <paramref name="from"/>, or null.</summary>
    private static int? NextStartCode(byte[] data, int from)
    {
        if (from + 3 >= data.Length)
            return null;
        var found = data.AsSpan(from).IndexOf((ReadOnlySpan<byte>)[0, 0, 1]);
        return found < 0 || from + found + 3 >= data.Length ? null : from + found;
    }

    /// <summary>The payload of a PES packet's body (after its length) and its time stamp, MPEG-2 or MPEG-1 header.</summary>
    private static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> body, out long? pts)
    {
        pts = null;
        if (body.Length >= 3 && (body[0] & 0xC0) == 0x80)
        {
            var headerLength = body[2];
            if (3 + headerLength > body.Length)
                return [];
            if ((body[1] & 0x80) != 0 && headerLength >= 5)
                pts = TimeStamp(body[3..]);
            return body[(3 + headerLength)..];
        }
        // MPEG-1: stuffing bytes, an optional buffer size, then the time stamps.
        var at = 0;
        while (at < body.Length && body[at] == 0xFF)
            at++;
        if (at < body.Length && (body[at] & 0xC0) == 0x40)
            at += 2;
        if (at >= body.Length)
            return [];
        switch (body[at] & 0xF0)
        {
            case 0x20 when at + 5 <= body.Length:
                pts = TimeStamp(body[at..]);
                return body[(at + 5)..];
            case 0x30 when at + 10 <= body.Length:
                pts = TimeStamp(body[at..]);
                return body[(at + 10)..];
            default:
                return body[(at + 1)..];
        }
    }

    /// <summary>A 33-bit time stamp spread over 5 bytes with marker bits.</summary>
    private static long TimeStamp(ReadOnlySpan<byte> b) =>
        ((long)(b[0] >> 1) & 7) << 30 | (long)(b[1] << 7 | b[2] >> 1) << 15 | (long)(b[3] << 7 | b[4] >> 1);

    private static TimeSpan Time(long ticks90k) => TimeSpan.FromTicks(ticks90k * TimeSpan.TicksPerSecond / TicksPerSecond);

    /// <summary>
    /// One subpicture unit as a caption: shown from its start command to its stop command (<see cref="TimeSpan.Zero"/>
    /// length when it has none), its picture cut to what isn't transparent. Null when it shows nothing or is damaged.
    /// </summary>
    internal static PgsCaption? Decode(byte[] unit, long pts, IReadOnlyList<uint> palette)
    {
        if (unit.Length < 4)
            return null;
        var size = Math.Min(unit.Length, BinaryPrimitives.ReadUInt16BigEndian(unit));
        int control = BinaryPrimitives.ReadUInt16BigEndian(unit.AsSpan(2));
        if (control + 4 > size)
            return null;

        long? start = null, stop = null;
        Span<byte> colors = stackalloc byte[4];
        Span<byte> alphas = stackalloc byte[4];
        int x1 = 0, x2 = -1, y1 = 0, y2 = -1, top = -1, bottom = -1;
        var visited = new HashSet<int>();
        var at = control;
        while (at + 4 <= size && visited.Add(at))
        {
            var delay = (long)BinaryPrimitives.ReadUInt16BigEndian(unit.AsSpan(at)) * DelayUnit;
            int next = BinaryPrimitives.ReadUInt16BigEndian(unit.AsSpan(at + 2));
            var i = at + 4;
            var done = false;
            while (!done && i < size)
            {
                switch (unit[i++])
                {
                    case 0x00: // forced start
                    case 0x01: // start
                        start ??= delay;
                        break;
                    case 0x02: // stop
                        stop = delay;
                        break;
                    case 0x03 when i + 2 <= size: // palette entries of the 4 pixel values (3, 2, 1, 0)
                        Nibbles(unit[i], unit[i + 1], colors);
                        i += 2;
                        break;
                    case 0x04 when i + 2 <= size: // their contrast (transparency), 0 = transparent, 15 = opaque
                        Nibbles(unit[i], unit[i + 1], alphas);
                        i += 2;
                        break;
                    case 0x05 when i + 6 <= size: // display area: x1, x2, y1, y2, 12 bits each
                        x1 = unit[i] << 4 | unit[i + 1] >> 4;
                        x2 = (unit[i + 1] & 0x0F) << 8 | unit[i + 2];
                        y1 = unit[i + 3] << 4 | unit[i + 4] >> 4;
                        y2 = (unit[i + 4] & 0x0F) << 8 | unit[i + 5];
                        i += 6;
                        break;
                    case 0x06 when i + 4 <= size: // where the top and bottom fields' lines start
                        top = BinaryPrimitives.ReadUInt16BigEndian(unit.AsSpan(i));
                        bottom = BinaryPrimitives.ReadUInt16BigEndian(unit.AsSpan(i + 2));
                        i += 4;
                        break;
                    case 0x07 when i + 2 <= size: // colour and contrast changes along lines: skipped
                        i += Math.Max(2, (int)BinaryPrimitives.ReadUInt16BigEndian(unit.AsSpan(i)));
                        break;
                    default: // 0xFF ends the sequence; anything else can't be read past
                        done = true;
                        break;
                }
            }
            if (next <= at)
                break;
            at = next;
        }

        int width = x2 - x1 + 1, height = y2 - y1 + 1;
        if (width <= 0 || height <= 0 || width > MaxDimension || height > MaxDimension || top < 4 || bottom < 4
            || top >= control || bottom >= control)
            return null;

        var rgba = Picture(unit, control, top, bottom, width, height, colors, alphas, palette);
        if (Crop(rgba, width, height) is not { } box)
            return null;
        var cropped = new byte[box.Width * box.Height * 4];
        for (var y = 0; y < box.Height; y++)
            rgba.AsSpan(((box.Y + y) * width + box.X) * 4, box.Width * 4).CopyTo(cropped.AsSpan(y * box.Width * 4));
        var shown = Time(pts + (start ?? 0));
        var hidden = stop is { } s && s > (start ?? 0) ? Time(pts + s) : shown;
        return new PgsCaption(shown, hidden, [new PgsBitmap(x1 + box.X, y1 + box.Y, box.Width, box.Height, cropped)]);
    }

    /// <summary>The 4 nibbles of two bytes, for pixel values 3, 2, 1, 0 in that order, into <paramref name="values"/>[0..3].</summary>
    private static void Nibbles(byte high, byte low, Span<byte> values)
    {
        values[3] = (byte)(high >> 4);
        values[2] = (byte)(high & 0x0F);
        values[1] = (byte)(low >> 4);
        values[0] = (byte)(low & 0x0F);
    }

    /// <summary>
    /// The picture as RGBA: even lines from the top field, odd lines from the bottom one, each line run-length coded in
    /// nibbles (a run of 0 fills the line) and padded to a whole byte.
    /// </summary>
    private static byte[] Picture(byte[] unit, int control, int top, int bottom, int width, int height,
        ReadOnlySpan<byte> colors, ReadOnlySpan<byte> alphas, IReadOnlyList<uint> palette)
    {
        Span<uint> rgb = stackalloc uint[4];
        Span<byte> alpha = stackalloc byte[4];
        for (var v = 0; v < 4; v++)
        {
            // Without the title's palette: the usual layout, text (pixel value 1) white on its dark outline.
            rgb[v] = palette.Count == 0 ? (v == 1 ? 0xFFFFFFu : 0) : colors[v] < palette.Count ? palette[colors[v]] : 0x808080;
            alpha[v] = (byte)(alphas[v] * 17);
        }
        var rgba = new byte[width * height * 4];
        // Positions in nibbles; a field's lines never read past the control sequences.
        Span<int> field = [top * 2, bottom * 2];
        var limit = control * 2;
        for (var y = 0; y < height; y++)
        {
            ref var position = ref field[y & 1];
            var x = 0;
            while (x < width && position < limit)
            {
                var code = Nibble(unit, ref position, limit);
                if (code < 0x4)
                {
                    code = code << 4 | Nibble(unit, ref position, limit);
                    if (code < 0x10)
                    {
                        code = code << 4 | Nibble(unit, ref position, limit);
                        if (code < 0x40)
                            code = code << 4 | Nibble(unit, ref position, limit);
                    }
                }
                var value = code & 3;
                var run = code >> 2;
                var count = run == 0 ? width - x : Math.Min(run, width - x);
                if (alpha[value] != 0)
                {
                    var color = rgb[value];
                    for (var k = 0; k < count; k++)
                    {
                        var d = (y * width + x + k) * 4;
                        rgba[d] = (byte)(color >> 16);
                        rgba[d + 1] = (byte)(color >> 8);
                        rgba[d + 2] = (byte)color;
                        rgba[d + 3] = alpha[value];
                    }
                }
                x += count;
            }
            // Each line starts on a byte.
            position = (position + 1) & ~1;
        }
        return rgba;
    }

    private static int Nibble(byte[] unit, ref int position, int limit)
    {
        if (position >= limit)
            return 0;
        var b = unit[position >> 1];
        var value = (position & 1) == 0 ? b >> 4 : b & 0x0F;
        position++;
        return value;
    }

    /// <summary>The smallest box holding every pixel that isn't fully transparent, or null when there is none.</summary>
    internal static (int X, int Y, int Width, int Height)? Crop(byte[] rgba, int width, int height)
    {
        int left = width, right = -1, upper = height, lower = -1;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (rgba[(y * width + x) * 4 + 3] == 0)
                    continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                upper = Math.Min(upper, y);
                lower = Math.Max(lower, y);
            }
        }
        return right < 0 ? null : (left, upper, right - left + 1, lower - upper + 1);
    }
}
