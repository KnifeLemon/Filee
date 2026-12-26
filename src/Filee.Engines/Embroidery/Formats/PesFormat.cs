// Brother PES/PEC reader and writer.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery.Formats;

/// <summary>Brother PES v1 container around the 512-byte PEC header and stitch stream.</summary>
internal static class PesFormat
{
    private static (string? Value, int Next) ReadPesString(byte[] data, int offset)
    {
        var length = ReadU8(data, offset);
        if (length == 0)
            return (null, offset + 1);
        return (ReadString(data, offset + 1, length), offset + 1 + length);
    }

    private static int ReadPesMetadata(byte[] data, int offset, Dictionary<string, string?> metadata)
    {
        var pos = offset;
        foreach (var field in new[] { "name", "category", "author", "keywords", "comments" })
        {
            var (value, next) = ReadPesString(data, pos);
            pos = next;
            if (!string.IsNullOrEmpty(value))
                metadata[field] = value;
        }
        return pos;
    }

    private static (EmbroideryThread Thread, int Next) ReadPesThread(byte[] data, int offset)
    {
        var (catalog, pos) = ReadPesString(data, offset);
        var colorInt = ReadU24BE(data, pos);
        pos += 3 + 5;
        var (desc, afterDesc) = ReadPesString(data, pos);
        var (brand, afterBrand) = ReadPesString(data, afterDesc);
        var (chart, afterChart) = ReadPesString(data, afterBrand);
        var hex = RgbToHex((colorInt >> 16) & 0xff, (colorInt >> 8) & 0xff, colorInt & 0xff);
        return (new EmbroideryThread(hex, desc, catalog, brand), afterChart);
    }

    private static (List<EmbroideryThread> Threads, int Next) ReadPesThreads(byte[] data, int offset)
    {
        var threads = new List<EmbroideryThread>();
        if (ReadU16LE(data, offset) != 0)
            return (threads, offset + 2);
        offset += 2;
        if (ReadU16LE(data, offset) != 0)
            return (threads, offset + 2);
        offset += 2;
        if (ReadU16LE(data, offset) != 0)
            return (threads, offset + 2);
        offset += 2;
        var countThreads = ReadU16LE(data, offset);
        offset += 2;
        for (var i = 0; i < countThreads; i++)
        {
            var (thread, next) = ReadPesThread(data, offset);
            threads.Add(thread);
            offset = next;
        }
        return (threads, offset);
    }

    private static List<EmbroideryThread> ReadHeader(string version, byte[] data, int offset,
        Dictionary<string, string?> metadata)
    {
        offset += 4;
        switch (version)
        {
            case "#PES0100":
                metadata["version"] = "10";
                offset = ReadPesMetadata(data, offset, metadata);
                offset += 14;
                var (hoop10, afterHoop10) = ReadPesString(data, offset);
                if (!string.IsNullOrEmpty(hoop10)) metadata["hoopName"] = hoop10;
                offset = afterHoop10 + 38;
                var (img10, afterImg10) = ReadPesString(data, offset);
                if (!string.IsNullOrEmpty(img10)) metadata["imageFile"] = img10;
                return ReadPesThreads(data, afterImg10 + 34).Threads;
            case "#PES0090":
                metadata["version"] = "9";
                offset = ReadPesMetadata(data, offset, metadata);
                offset += 14;
                var (hoop9, afterHoop9) = ReadPesString(data, offset);
                if (!string.IsNullOrEmpty(hoop9)) metadata["hoopName"] = hoop9;
                offset = afterHoop9 + 30;
                var (img9, afterImg9) = ReadPesString(data, offset);
                if (!string.IsNullOrEmpty(img9)) metadata["imageFile"] = img9;
                return ReadPesThreads(data, afterImg9 + 34).Threads;
            case "#PES0080":
                metadata["version"] = "8";
                offset = ReadPesMetadata(data, offset, metadata);
                offset += 38;
                var (img8, afterImg8) = ReadPesString(data, offset);
                if (!string.IsNullOrEmpty(img8)) metadata["imageFile"] = img8;
                return ReadPesThreads(data, afterImg8 + 26).Threads;
            case "#PES0070":
            case "#PES0060":
                metadata["version"] = version == "#PES0070" ? "7" : "6";
                offset = ReadPesMetadata(data, offset, metadata);
                offset += 36;
                var (img6, afterImg6) = ReadPesString(data, offset);
                if (!string.IsNullOrEmpty(img6)) metadata["imageFile"] = img6;
                return ReadPesThreads(data, afterImg6 + 24).Threads;
            case "#PES0050":
            case "#PES0055":
            case "#PES0056":
                metadata["version"] = "5";
                offset = ReadPesMetadata(data, offset, metadata);
                offset += 24;
                var (img5, afterImg5) = ReadPesString(data, offset);
                if (!string.IsNullOrEmpty(img5)) metadata["imageFile"] = img5;
                return ReadPesThreads(data, afterImg5 + 24).Threads;
            case "#PES0040":
                metadata["version"] = "4";
                ReadPesMetadata(data, offset, metadata);
                return [];
            default:
                return [];
        }
    }

    private static List<EmbroideryThread> MapPecColors(byte[] data, int offset, int count, List<EmbroideryThread> chart)
    {
        var palette = EmbroideryPalettes.Pec;
        var start = CheckedOffset((uint)offset, data.Length);
        var colorBytes = new byte[CheckedCount((uint)count, data.Length - start)];
        Array.Copy(data, start, colorBytes, 0, colorBytes.Length);
        if (chart.Count == 0)
            return colorBytes.Select(b => palette[b % palette.Length] ?? new EmbroideryThread("#000000", "Unknown")).ToList();
        if (chart.Count >= colorBytes.Length)
            return chart.Take(colorBytes.Length).ToList();

        var threads = new List<EmbroideryThread>();
        var map = new Dictionary<int, EmbroideryThread>();
        var chartCopy = new List<EmbroideryThread>(chart);
        var chartIndex = 0;
        foreach (var b in colorBytes)
        {
            var colorIndex = b % palette.Length;
            if (!map.TryGetValue(colorIndex, out var thread))
            {
                thread = chartIndex < chartCopy.Count ? chartCopy[chartIndex++]
                    : palette[colorIndex] ?? new EmbroideryThread("#000000", "Unknown");
                map[colorIndex] = thread;
            }
            threads.Add(thread);
        }
        return threads;
    }

    private static (float[] Data, int Count, List<EmbroideryThread> Threads) ReadPecBlock(byte[] data, int offset,
        Dictionary<string, string?> metadata, List<EmbroideryThread> loadedThreads)
    {
        offset += 3; // "LA:"
        var label = ReadString(data, offset, 16).Trim();
        if (label.Length > 0)
            metadata["name"] = label;
        offset += 16 + 0xf + 2 + 0xc;
        var colorChanges = ReadU8(data, offset);
        offset += 1;
        var countColors = colorChanges + 1;
        var threads = MapPecColors(data, offset, countColors, loadedThreads);
        offset += countColors + 0x1d0 - colorChanges + 3 + 0x0b;

        var buf = new EmbroideryStitchBuffer();
        EmbroideryPecCore.ParseStitches(data, CheckedOffset((uint)offset, data.Length), buf);
        EmbroideryPecCore.InterpolateDuplicateColorAsStop(buf, threads);
        return (buf.ToArray(), buf.Count, threads);
    }

    public static EmbroideryPattern Read(byte[] data)
    {
        var metadata = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var version = ReadString(data, 0, 8);
        if (version != "#PEC0001" && !version.StartsWith("#PES", StringComparison.Ordinal))
            throw new InvalidDataException("The file isn't a Brother PES embroidery design (its \"#PES\" header is missing).");
        if (version == "#PEC0001")
        {
            var (pecData, pecCount, pecThreads) = ReadPecBlock(data, 8, metadata, []);
            return new EmbroideryPattern(pecData, pecCount, pecThreads, metadata);
        }
        var pecBlockPosition = CheckedOffset(ReadU32LE(data, 8), data.Length - 1);
        var loaded = ReadHeader(version, data, 12, metadata);
        var (stitches, count, threads) = ReadPecBlock(data, pecBlockPosition, metadata, loaded);
        return new EmbroideryPattern(stitches, count, threads, metadata);
    }

    public static byte[] Write(EmbroideryPattern pattern, string? variant = null)
    {
        var buf = new EmbroideryByteWriter(131072);
        buf.WriteString("#PES0001");
        buf.WriteU32LE(0x16);
        buf.WritePadding(10, 0x00);
        EmbroideryPecCore.WriteHeader(buf, pattern.Name[..Math.Min(8, pattern.Name.Length)], pattern.Threads);
        EmbroideryPecCore.WriteBlock(buf, pattern);
        EmbroideryPecCore.WriteGraphics(buf, pattern.Threads.Count);
        return buf.ToArray();
    }
}
