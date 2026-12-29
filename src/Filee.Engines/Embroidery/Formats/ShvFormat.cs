// Reads and writes Husqvarna Viking SHV embroidery files.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>SHV stores per-colour record counts in the header and a signed delta stream.</summary>
internal static class ShvFormat
{
    private const int MaxDelta = 127;

    public static EmbroideryPattern Read(byte[] data)
    {
        if (data.Length < 0x60)
            throw new InvalidDataException("SHV file too short.");
        var pos = 0x56;
        var nameLen = ReadU8(data, pos++);
        if (pos + nameLen + 2 > data.Length)
            throw new InvalidDataException("SHV: header too large.");
        var name = ReadString(data, pos, nameLen);
        pos += nameLen;
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (name.Length > 0)
            metadata["name"] = name.Trim();
        var designWidth = ReadU8(data, pos++);
        var designHeight = ReadU8(data, pos++);
        var previewSkip = (long)(designHeight + 1) / 2 * designWidth + 4;
        if (previewSkip > data.Length - pos - 1)
            throw new InvalidDataException("SHV: header too large.");
        pos += (int)previewSkip;
        var colorCount = ReadU8(data, pos++);
        if (colorCount == 0 || data.Length - pos < 18 + colorCount * 14 - 2)
            throw new InvalidDataException("SHV: invalid colour table.");
        pos += 18;
        var threads = new List<EmbroideryThread>();
        var stitchesPerColor = new int[colorCount];
        long totalRecords = 0;
        for (var i = 0; i < colorCount; i++)
        {
            if (pos + 14 > data.Length)
                throw new InvalidDataException("SHV: truncated colour table.");
            var count = CheckedCount(ReadU32BE(data, pos), 2_000_000);
            stitchesPerColor[i] = count;
            totalRecords += count;
            pos += 4;
            var code = ReadU8(data, pos++);
            threads.Add(EmbroideryPalettes.Shv[code % EmbroideryPalettes.Shv.Length]);
            pos += 9;
        }
        pos -= 2;
        if (pos < 0 || pos >= data.Length || totalRecords == 0 || totalRecords * 2 > data.Length - pos)
            throw new InvalidDataException("SHV: stitch counts do not fit in file.");
        var stitches = new EmbroideryStitchBuffer(Math.Max(1000, (int)Math.Ceiling((data.Length - pos) / 2.0 * 1.1)));
        int x = 0, y = 0;
        var inJump = false;
        var stitchesSinceStop = 0;
        var colorIndex = 0;
        var maxStitches = stitchesPerColor[0];
        while (pos + 1 < data.Length)
        {
            if (colorIndex + 1 < colorCount && stitchesSinceStop >= maxStitches)
            {
                stitches.Push(x, y, EmbroideryCommand.ColorChange);
                stitchesSinceStop = 0;
                colorIndex++;
                maxStitches = colorIndex < stitchesPerColor.Length ? stitchesPerColor[colorIndex] : int.MaxValue;
            }
            var b0 = data[pos];
            var b1 = data[pos + 1];
            pos += 2;
            if (b0 == 0x80)
            {
                stitchesSinceStop++;
                if (b1 == 2)
                {
                    inJump = false;
                    continue;
                }
                if (b1 == 1)
                {
                    stitchesSinceStop += 2;
                    if (pos + 3 >= data.Length)
                        throw new InvalidDataException("SHV: truncated jump record.");
                    x += ReadS16BE(data, pos);
                    pos += 2;
                    y += ReadS16BE(data, pos);
                    pos += 2;
                    inJump = true;
                    stitches.Push(x, y, EmbroideryCommand.Jump);
                    continue;
                }
                throw new InvalidDataException("SHV: unknown control record.");
            }
            x += (sbyte)b0;
            y += (sbyte)b1;
            stitchesSinceStop++;
            stitches.Push(x, y, inJump ? EmbroideryCommand.Jump : EmbroideryCommand.Stitch);
        }

        // Short deltas and 0x80 escape codes make up the SHV stitch stream.
        stitches.Push(x, y, EmbroideryCommand.End);
        return new EmbroideryPattern(stitches.ToArray(), stitches.Count, threads, metadata);
    }

    // Per-colour record counts in the header precede the stitch stream.
    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var colorRecords = new List<int>();
        var colorIndices = new List<int>();
        var stream = new EmbroideryByteWriter();
        var currentRecords = 0;
        var inJump = false;
        var threadIdx = 0;
        int xx = 0, yy = 0;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var idx = i * StitchStride;
            var x = RoundInt(pattern.Stitches[idx]);
            var y = RoundInt(pattern.Stitches[idx + 1]);
            var command = (EmbroideryCommand)pattern.Stitches[idx + 2];
            if (command == EmbroideryCommand.End)
                break;
            if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
            {
                colorRecords.Add(currentRecords);
                var thread = threadIdx < pattern.Threads.Count ? pattern.Threads[threadIdx] : new EmbroideryThread("#000000", "Black");
                colorIndices.Add(EmbroideryWriterHelpers.NearestPaletteIndex(thread, EmbroideryPalettes.Shv));
                threadIdx++;
                currentRecords = 0;
            }

            // Jumps emit 0x80 0x01 with 16-bit deltas; stitches use signed bytes.
            var dx = x - xx;
            var dy = y - yy;
            switch (command)
            {
                case EmbroideryCommand.Trim:
                case EmbroideryCommand.Stop:
                case EmbroideryCommand.ColorChange:
                case EmbroideryCommand.SequinMode:
                case EmbroideryCommand.SequinEject:
                    break;
                case EmbroideryCommand.Stitch:
                    if (inJump)
                    {
                        stream.WriteBytes([0x80, 0x02]);
                        currentRecords++;
                        inJump = false;
                    }
                    while (Math.Abs(dx) > MaxDelta || Math.Abs(dy) > MaxDelta)
                    {
                        var px = Math.Clamp(dx, -MaxDelta, MaxDelta);
                        var py = Math.Clamp(dy, -MaxDelta, MaxDelta);
                        stream.WriteS8(px);
                        stream.WriteS8(py);
                        currentRecords++;
                        dx -= px;
                        dy -= py;
                    }
                    stream.WriteS8(dx);
                    stream.WriteS8(dy);
                    currentRecords++;
                    xx = x;
                    yy = y;
                    break;
                case EmbroideryCommand.Jump:
                    if (!inJump)
                    {
                        stream.WriteBytes([0x80, 0x01]);
                        stream.WriteU16BE(dx & 0xffff);
                        stream.WriteU16BE(dy & 0xffff);
                        currentRecords += 3;
                        inJump = true;
                    }
                    else if (Math.Abs(dx) <= MaxDelta && Math.Abs(dy) <= MaxDelta)
                    {
                        stream.WriteS8(dx);
                        stream.WriteS8(dy);
                        currentRecords++;
                    }
                    else
                    {
                        stream.WriteBytes([0x80, 0x01]);
                        stream.WriteU16BE(dx & 0xffff);
                        stream.WriteU16BE(dy & 0xffff);
                        currentRecords += 3;
                    }
                    xx = x;
                    yy = y;
                    break;
            }
        }
        colorRecords.Add(currentRecords);
        var finalThread = threadIdx < pattern.Threads.Count ? pattern.Threads[threadIdx] : new EmbroideryThread("#000000", "Black");
        colorIndices.Add(EmbroideryWriterHelpers.NearestPaletteIndex(finalThread, EmbroideryPalettes.Shv));

        var buf = new EmbroideryByteWriter();
        buf.WriteStringPadded("Husqvarna Viking SHV design", 0x56, 0x20);
        var designName = pattern.Name.Length > 20 ? pattern.Name[..20] : pattern.Name;
        buf.WriteU8(designName.Length);
        buf.WriteString(designName);
        buf.WriteBytes([0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        buf.WriteU8(colorRecords.Count);
        buf.WritePadding(18);
        for (var i = 0; i < colorRecords.Count; i++)
        {
            buf.WriteU32BE(colorRecords[i]);
            buf.WriteU8(colorIndices[i]);
            buf.WritePadding(9);
        }

        // Header and stitch stream overlap by two bytes.
        var header = buf.ToArray();
        var body = stream.ToArray();
        var output = new byte[header.Length - 2 + body.Length];
        Array.Copy(header, output, header.Length - 2);

        // The stitch stream overwrites the header's final two bytes.
        Array.Copy(body, 0, output, header.Length - 2, body.Length);
        return output;
    }
}
