// Plans a PNG or an animated PNG (PNG, third edition) without its location or without its metadata.
//
// A PNG is a list of chunks, each with a checksum of its own, and nothing in it counts from a place, so a chunk is left
// out or written again without touching the others. EXIF is in the eXIf chunk; XMP in an international text chunk;
// ImageMagick and others also keep EXIF, IPTC and XMP as text in hexadecimal ("Raw profile type exif"). Remove
// everything keeps the chunks that say how the picture looks and none else; a chunk the picture can't be read without
// that Filee doesn't know refuses the file. Compressed text is unpacked only for the chunks that can hold a place, up to
// a limit.

using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Filee.Engines.Metadata;

internal static class PngClean
{
    internal const string XmpKeyword = "XML:com.adobe.xmp", RawProfile = "Raw profile type ";

    /// <summary>A keyword is at most 79 letters, and a nought ends it.</summary>
    private const int KeywordLength = 80;

    public static ReadOnlySpan<byte> Signature => [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10];

    /// <summary>The chunks that say how the picture looks, or are it.</summary>
    private static readonly HashSet<string> PictureChunks =
    [
        "IHDR", "PLTE", "IDAT", "IEND", "CgBI", "tRNS", "acTL", "fcTL", "fdAT", "cHRM", "gAMA", "sRGB", "cICP", "mDCV", "mDCv", "cLLI", "cLLi",
        "sBIT", "bKGD", "hIST", "sPLT",
    ];

    /// <summary>Chunks with nothing in them that could be a place.</summary>
    private static readonly HashSet<string> PlainChunks = ["iCCP", "pHYs", "tIME", "oFFs", "pCAL", "sCAL", "sTER", "iDOT", "gIFg", "vpAg"];

    internal static readonly HashSet<string> TextChunks = ["tEXt", "zTXt", "iTXt"];

    /// <summary>A chunk, or a run of <see cref="PictureChunks"/> one after another.</summary>
    internal readonly record struct Chunk(string Type, long Start, long End)
    {
        public bool IsPicture => Type.Length == 0;
        public long Data => Start + 8;
        public long Length => End - Start - 12;
    }

    public static bool Is(ReadOnlySpan<byte> start) => start.StartsWith(Signature);

    public static void Plan(CleanPlan plan)
    {
        var chunks = Chunks(plan, out var end);
        plan.Keep(0, Signature.Length, picture: true);
        if (plan.Everything)
            KeepPicture(plan, chunks);
        else
            RemovePlaces(plan, chunks);
        Trailer.Look(plan, end);
        plan.Keep(end, plan.File.Length - end);
    }

    /// <summary>The file's chunks up to IEND, the picture's own joined, a new run at the first IDAT.</summary>
    internal static List<Chunk> Chunks(CleanPlan plan, out long end)
    {
        var chunks = new List<Chunk>();
        Span<byte> header = stackalloc byte[8];
        var data = false;
        for (long at = Signature.Length; ;)
        {
            plan.Check();
            plan.Fill(at, header);
            var length = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = Encoding.Latin1.GetString(header[4..]);
            if (!type.All(char.IsAsciiLetter) || !plan.File.Holds(at, length + 12L) || chunks.Count == 0 && type is not ("IHDR" or "CgBI"))
                throw new MetadataRefusedException("The PNG's chunks can't be read.");
            var next = at + 12 + length;
            var firstData = !data && type == "IDAT";
            data |= firstData;
            if (!PictureChunks.Contains(type))
                chunks.Add(new Chunk(type, at, next));
            else if (!firstData && chunks.Count > 0 && chunks[^1].IsPicture)
                chunks[^1] = chunks[^1] with { End = next };
            else
                chunks.Add(new Chunk("", at, next));
            if (chunks.Count > CleanPlan.MaxPieces)
                throw new MetadataRefusedException("The file is in too many pieces.");
            at = next;
            if (type == "IEND")
            {
                end = at;
                return chunks;
            }
        }
    }

    // ───────── Remove location ─────────

    private static void RemovePlaces(CleanPlan plan, List<Chunk> chunks)
    {
        foreach (var chunk in chunks)
        {
            plan.Check();
            if (chunk.IsPicture)
            {
                plan.Keep(chunk.Start, chunk.End - chunk.Start, picture: true);
                continue;
            }
            if (chunk.Type == "eXIf")
            {
                var exif = plan.Read(chunk.Data, chunk.Length);
                if (ExifPlaces.Remove(exif, plan))
                {
                    plan.FoundPlace = true;
                    plan.Put(Made(chunk.Type, exif));
                    continue;
                }
            }
            else if (TextChunks.Contains(chunk.Type))
            {
                var keyword = KeywordOf(plan, chunk);
                if (NamesPlace(keyword))
                {
                    plan.FoundPlace = true;
                    continue;
                }
                if (HoldsBlock(keyword))
                {
                    var text = Text.Read(plan, chunk);
                    if (text.RemovePlaces(plan))
                    {
                        plan.FoundPlace = true;
                        plan.Put(Made(chunk.Type, text.Write()));
                        continue;
                    }
                }
            }
            else if (chunk.Type == "zxIf")
            {
                throw new MetadataRefusedException("The PNG's EXIF is packed in a way Filee can't read.");
            }
            else if (!PlainChunks.Contains(chunk.Type))
            {
                plan.HoldsUnseen = true;
            }
            plan.Keep(chunk.Start, chunk.End - chunk.Start);
        }
    }

    internal static string KeywordOf(CleanPlan plan, Chunk chunk)
    {
        var start = new byte[Math.Min(KeywordLength, chunk.Length)];
        plan.Fill(chunk.Data, start);
        var length = Array.IndexOf(start, (byte)0);
        return Encoding.Latin1.GetString(start, 0, length < 0 ? start.Length : length);
    }

    private static bool HoldsBlock(string keyword) =>
        keyword.Equals(XmpKeyword, StringComparison.OrdinalIgnoreCase) || keyword.StartsWith(RawProfile, StringComparison.OrdinalIgnoreCase);

    /// <summary>A text of its own that says a place: "Location", "exif:GPSLatitude".</summary>
    private static bool NamesPlace(string keyword)
    {
        var name = keyword[(keyword.LastIndexOf(':') + 1)..].Trim();
        return name.Length > 0 && !HoldsBlock(keyword) && PlaceNames.IsPlace(char.ToUpperInvariant(name[0]) + name[1..]);
    }

    // ───────── Remove everything ─────────

    private static void KeepPicture(CleanPlan plan, List<Chunk> chunks)
    {
        var profile = false;
        foreach (var chunk in chunks)
        {
            plan.Check();
            if (chunk.Type == "iCCP")
                profile = true;
            else if (chunk.Type == "eXIf" || TextChunks.Contains(chunk.Type) && HoldsBlock(KeywordOf(plan, chunk)))
                ReadOrientation(plan, chunk);
        }
        var placed = false;
        foreach (var chunk in chunks)
        {
            plan.Check();
            if (chunk.IsPicture)
            {
                plan.Keep(chunk.Start, chunk.End - chunk.Start, picture: true);
                // After the first run, which has the header and ends before the picture's data.
                if (!placed)
                    PutOrientation(plan);
                placed = true;
            }
            else if (chunk.Type switch
            {
                "iCCP" => IsProfile(plan, chunk),
                "pHYs" => IsStretched(plan, chunk),
                "tEXt" or "zTXt" or "iTXt" => !profile && IsProfileText(plan, chunk),
                _ => false,
            })
            {
                plan.Keep(chunk.Start, chunk.End - chunk.Start);
            }
            else if (char.IsAsciiLetterUpper(chunk.Type[0]))
            {
                throw new MetadataRefusedException($"The PNG needs its {chunk.Type} chunk, which Filee doesn't know.");
            }
        }
    }

    private static void ReadOrientation(CleanPlan plan, Chunk chunk)
    {
        try
        {
            if (chunk.Type == "eXIf")
                plan.Orientation ??= ExifPlaces.OrientationOf(plan.Read(chunk.Data, chunk.Length));
            else
                Text.Read(plan, chunk).ReadOrientation(plan);
        }
        catch (MetadataRefusedException)
        {
            // It goes, whatever it is, and turned no viewer's picture either.
        }
    }

    /// <summary>The chunk holds a colour profile as text, from before the iCCP chunk.</summary>
    private static bool IsProfileText(CleanPlan plan, Chunk chunk)
    {
        try
        {
            return KeywordOf(plan, chunk) is RawProfile + "icc" or RawProfile + "icm" && Text.Read(plan, chunk).IsProfile;
        }
        catch (MetadataRefusedException)
        {
            return false;
        }
    }

    private static void PutOrientation(CleanPlan plan)
    {
        if (plan.Orientation is { } orientation)
            plan.Put(Made("eXIf", ExifPlaces.OnlyOrientation(orientation)));
        if (plan.XmpOrientation is { } turned)
            plan.Put(Made("iTXt", [.. Encoding.ASCII.GetBytes(XmpKeyword), 0, 0, 0, 0, 0, .. XmpPlaces.OnlyOrientation(turned)]));
    }

    /// <summary>The chunk holds a colour profile: a name, a nought, the way it is packed (0) and the profile.</summary>
    private static bool IsProfile(CleanPlan plan, Chunk chunk)
    {
        var name = KeywordOf(plan, chunk);
        if (name.Length >= KeywordLength || chunk.Length < name.Length + 2)
            return false;
        // The profile's start is at the start of the packed data, however long that is.
        var packed = new byte[Math.Min(64 * 1024, chunk.Length - name.Length - 2)];
        plan.Fill(chunk.Data + name.Length + 2, packed);
        var start = new byte[ColourProfile.Looked];
        try
        {
            using var unpacked = new ZLibStream(new MemoryStream(packed), CompressionMode.Decompress);
            return unpacked.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && ColourProfile.Is(start);
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>The pixels aren't square: without the chunk the picture would look wider or taller.</summary>
    private static bool IsStretched(CleanPlan plan, Chunk chunk)
    {
        if (chunk.Length != 9)
            return false;
        var size = plan.Read(chunk.Data, 8);
        return !size.AsSpan(0, 4).SequenceEqual(size.AsSpan(4));
    }

    // ───────── Chunks ─────────

    internal static byte[] Made(string type, byte[] data)
    {
        var chunk = new byte[data.Length + 12];
        BinaryPrimitives.WriteInt32BigEndian(chunk, data.Length);
        Encoding.Latin1.GetBytes(type, chunk.AsSpan(4));
        data.CopyTo(chunk.AsSpan(8));
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + data.Length), Checksum(chunk.AsSpan(4, data.Length + 4)));
        return chunk;
    }

    /// <summary>CRC-32 as PNG's annex D defines it.</summary>
    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        foreach (var value in data)
            crc = Checksums[(byte)(crc ^ value)] ^ crc >> 8;
        return ~crc;
    }

    private static readonly uint[] Checksums = [.. Enumerable.Range(0, 256).Select(i =>
    {
        var crc = (uint)i;
        for (var bit = 0; bit < 8; bit++)
            crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        return crc;
    })];

    /// <summary>A text chunk that holds XMP, or another block in hexadecimal.</summary>
    /// <param name="head">What is before the text: the keyword, and in iTXt the language.</param>
    internal sealed class Text(byte[] head, bool packed, byte[] text, bool isXmp)
    {
        private byte[] _text = text;

        /// <summary>The text, unpacked.</summary>
        public byte[] Bytes => _text;

        /// <summary>The block kept in it in hexadecimal.</summary>
        public byte[] Block => Unhexed(out _, out _);

        /// <summary>The language an international text is in, or none.</summary>
        public string Language { get; private init; } = "";

        public static Text Read(CleanPlan plan, Chunk chunk)
        {
            var data = plan.Read(chunk.Data, chunk.Length);
            var keyword = Array.IndexOf(data, (byte)0);
            if (keyword < 0)
                throw Unreadable();
            var at = keyword + 1;
            var packed = false;
            var language = "";
            if (chunk.Type == "zTXt")
            {
                packed = true;
                at++;
            }
            else if (chunk.Type == "iTXt")
            {
                if (data.Length < at + 2)
                    throw Unreadable();
                packed = data[at] switch { 0 => false, 1 => true, _ => throw Unreadable() };
                at += 2;
                // The language, and the keyword in it.
                for (var i = 0; i < 2; i++)
                {
                    var end = Array.IndexOf(data, (byte)0, at);
                    if (end < 0)
                        throw Unreadable();
                    if (i == 0)
                        language = Encoding.Latin1.GetString(data, at, end - at);
                    at = end + 1;
                }
            }
            if (at > data.Length || packed && data[chunk.Type == "zTXt" ? at - 1 : keyword + 2] != 0)
                throw Unreadable();
            return new Text(data[..at], packed, packed ? Unpacked(data.AsSpan(at).ToArray(), plan) : data[at..],
                Encoding.Latin1.GetString(data, 0, keyword).Equals(XmpKeyword, StringComparison.OrdinalIgnoreCase))
            {
                Language = language,
            };
        }

        public byte[] Write()
        {
            if (!packed)
                return [.. head, .. _text];
            using var data = new MemoryStream();
            data.Write(head);
            using (var zlib = new ZLibStream(data, CompressionLevel.Optimal, leaveOpen: true))
                zlib.Write(_text);
            return data.ToArray();
        }

        public bool RemovePlaces(CleanPlan plan)
        {
            if (isXmp)
                return XmpPlaces.Remove(_text, plan);
            var block = Unhexed(out var from, out var to);
            // By what it is, as its name isn't always right.
            var xmp = XmpAt(block);
            var found = false;
            if (xmp >= 0)
            {
                var packet = block[xmp..];
                found = XmpPlaces.Remove(packet, plan);
                packet.CopyTo(block, xmp);
            }
            else if (ExifPlaces.TiffStart(block) > 0 || ExifPlaces.IsTiff(block))
            {
                found = ExifPlaces.Remove(block, plan);
            }
            else if (block.AsSpan().StartsWith("8BIM"u8))
            {
                found = IptcPlaces.RemoveFromResources(block, plan);
            }
            else if (block is [0x1C, ..])
            {
                found = IptcPlaces.Remove(block);
            }
            else if (!ColourProfile.Is(block))
            {
                plan.HoldsUnseen = true;
            }
            if (found)
                Hex(block, from, to);
            return found;
        }

        public void ReadOrientation(CleanPlan plan)
        {
            if (isXmp)
            {
                plan.XmpOrientation ??= XmpPlaces.OrientationOf(_text, plan);
                return;
            }
            var block = Unhexed(out _, out _);
            if (XmpAt(block) is >= 0 and var at)
                plan.XmpOrientation ??= XmpPlaces.OrientationOf(block[at..], plan);
            else
                plan.Orientation ??= ExifPlaces.OrientationOf(block);
        }

        public bool IsProfile => ColourProfile.Is(Unhexed(out _, out _));

        private static int XmpAt(byte[] block)
        {
            var name = "http://ns.adobe.com/xap/1.0/\0"u8;
            return block.AsSpan().StartsWith(name) ? name.Length : block is [(byte)'<', ..] ? 0 : -1;
        }

        /// <summary>
        /// The block in the text: a line with its name, one with its length, then its bytes in hexadecimal, from
        /// <paramref name="from"/> to <paramref name="to"/>.
        /// </summary>
        private byte[] Unhexed(out int from, out int to)
        {
            var at = 0;
            while (at < _text.Length && _text[at] is (byte)'\n' or (byte)'\r')
                at++;
            var line = Array.IndexOf(_text, (byte)'\n', at);
            var end = line < 0 ? -1 : Array.IndexOf(_text, (byte)'\n', line + 1);
            if (end < 0 || !int.TryParse(Encoding.Latin1.GetString(_text, line + 1, end - line - 1), NumberStyles.AllowLeadingWhite | NumberStyles.AllowTrailingWhite,
                    CultureInfo.InvariantCulture, out var length) || length > _text.Length)
                throw Unreadable();
            var digits = _text[(end + 1)..].Where(c => c is not ((byte)'\n' or (byte)'\r' or (byte)' ' or 0)).ToArray();
            (from, to) = (end + 1, _text.Length);
            if (digits.Length != length * 2 || !digits.All(c => char.IsAsciiHexDigit((char)c)))
                throw Unreadable();
            return Convert.FromHexString(Encoding.Latin1.GetString(digits));
        }

        private void Hex(byte[] block, int from, int to)
        {
            const int perLine = 36;
            var hex = new StringBuilder(block.Length * 2 + block.Length / perLine + 2);
            for (var at = 0; at < block.Length; at += perLine)
                hex.Append(Convert.ToHexStringLower(block.AsSpan(at, Math.Min(perLine, block.Length - at)))).Append('\n');
            _text = [.. _text.AsSpan(0, from), .. Encoding.Latin1.GetBytes(hex.ToString()), .. _text.AsSpan(to)];
        }

        /// <summary>Unpacks <paramref name="data"/>, up to the limits of a block.</summary>
        public static byte[] Unpacked(byte[] data, CleanPlan plan)
        {
            using var text = new MemoryStream();
            var buffer = new byte[64 * 1024];
            try
            {
                using var zlib = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
                for (int read; (read = zlib.Read(buffer)) > 0;)
                {
                    plan.Check();
                    plan.Take(read, text.Length + read);
                    text.Write(buffer, 0, read);
                }
            }
            catch (InvalidDataException)
            {
                throw Unreadable();
            }
            return text.ToArray();
        }

        private static MetadataRefusedException Unreadable() => new("One of the PNG's texts can't be read.");
    }
}
