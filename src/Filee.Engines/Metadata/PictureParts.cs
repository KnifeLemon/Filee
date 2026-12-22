// A JPEG, PNG or WebP taken apart for changing single fields: every byte of the file is in one part, and the parts that
// hold metadata are told by what they hold. Changing a field writes one or two of them anew; the others are copied, and
// compared again in the finished copy. A file in which something counts from a place only its maker knows (a camera's
// maker notes with more pictures behind the first, data of someone's own after the picture) can't get longer without
// breaking it, so it isn't changed at all.

using System.Buffers.Binary;

namespace Filee.Engines.Metadata;

internal enum PartKind
{
    /// <summary>The picture, and all that isn't changed.</summary>
    Rest,

    Exif,
    Xmp,

    /// <summary>Photoshop's resources, with the IPTC in them.</summary>
    Resources,

    /// <summary>A JPEG's comment.</summary>
    Comment,

    /// <summary>A JPEG's list of its other pictures, which says where they are.</summary>
    Index,

    /// <summary>A PNG's text, by its field's name.</summary>
    Text,

    /// <summary>A PNG's date.</summary>
    Time,

    /// <summary>What says how long a WebP is and what it holds.</summary>
    Header,
}

/// <param name="Name">Of a text, its field's; otherwise "".</param>
/// <param name="Block">What it holds, without what is around it.</param>
/// <param name="Before">What comes before the block in its segment or chunk, kept as it is.</param>
internal sealed record FilePart(PartKind Kind, string Name, FileRange Range, FileRange Block, FileRange Before)
{
    /// <summary>What it holds, unpacked, where the file has it packed.</summary>
    public byte[]? Unpacked { get; init; }

    public byte[] Read(CleanPlan plan) => Unpacked ?? plan.Read(Block.Start, Block.Length);
}

internal sealed class PictureParts
{
    private readonly List<FilePart> _parts = [];

    public IReadOnlyList<FilePart> Parts => _parts;

    /// <summary>Why no field of the file can be changed, or null.</summary>
    public string? Refusal { get; private set; }

    /// <summary>Where a block of a kind the file doesn't have yet goes: before the part of that number.</summary>
    public Dictionary<PartKind, int> New { get; } = [];

    /// <summary>
    /// The file holds metadata of these kinds in another form as well, which isn't changed: a second one beside it would
    /// say something else.
    /// </summary>
    public HashSet<PartKind> Elsewhere { get; } = [];

    /// <summary>A block as a segment or a chunk of the file, after what came before it in the old one.</summary>
    public required Func<PartKind, string, byte[], byte[], byte[]> Made { get; init; }

    /// <summary>The longest XMP the file has room for.</summary>
    public int MostXmp { get; private init; } = XmpFields.MaxPacket;

    /// <summary>The file's parts, or null for a kind of file Filee doesn't change fields of.</summary>
    public static PictureParts? Of(CleanPlan plan, ReadOnlySpan<byte> start)
    {
        var parts = JpegClean.Is(start) ? Jpeg(plan) : PngClean.Is(start) ? Png(plan) : WebpClean.Is(start) ? Webp(plan) : null;
        parts?.Look(plan);
        return parts;
    }

    public FilePart? One(PartKind kind, string name = "") => _parts.Find(p => p.Kind == kind && p.Name == name);

    private void Add(PartKind kind, long start, long end, string name = "", FileRange block = default, FileRange before = default)
    {
        if (end <= start)
            return;
        if (kind == PartKind.Rest && _parts.Count > 0 && _parts[^1] is { Kind: PartKind.Rest } last && !New.ContainsValue(_parts.Count))
            _parts[^1] = last with { Range = new FileRange(last.Range.Start, end - last.Range.Start) };
        else
            _parts.Add(new FilePart(kind, name, new FileRange(start, end - start), block, before));
    }

    private void Refuse(string why) => Refusal ??= why;

    /// <summary>Reads each metadata block once: one that can't be read whole can't be changed.</summary>
    private void Look(CleanPlan plan)
    {
        foreach (var kind in new[] { PartKind.Exif, PartKind.Xmp, PartKind.Resources, PartKind.Time })
        {
            if (_parts.Count(p => p.Kind == kind) > 1)
                Refuse("The file holds the same kind of metadata twice.");
        }
        if (Refusal is not null)
            return;
        try
        {
            if (One(PartKind.Exif) is { } exif && !ExifFields.CanChange(exif.Read(plan)))
                Refuse("The file's EXIF can't be read.");
            if (One(PartKind.Xmp) is { } xmp)
                XmpFields.Read(xmp.Read(plan), new FieldList(), plan);
            if (One(PartKind.Resources) is { } resources)
                IptcFields.ReadResources(resources.Read(plan), new FieldList(), (_, _) => { });
        }
        catch (MetadataRefusedException ex)
        {
            Refuse(ex.Message);
        }
    }

    // ───────── JPEG ─────────

    /// <summary>The most a segment holds: its length counts itself, in two bytes.</summary>
    private const int MostInSegment = ushort.MaxValue - 2;

    private static PictureParts Jpeg(CleanPlan plan)
    {
        var file = plan.File;
        var segments = JpegClean.Segments(plan, 0, file.Length, out var end);
        var kinds = JpegClean.Kinds(plan, segments);
        var parts = new PictureParts
        {
            MostXmp = MostInSegment - JpegClean.XmpName.Length,
            Made = (kind, _, before, block) => before.Length + block.Length > MostInSegment
                ? throw new MetadataRefusedException("The metadata gets longer than a JPEG has room for.")
                : kind switch
                {
                    PartKind.Exif => JpegClean.AppSegment(JpegClean.App1, before.Length > 0 ? before : JpegClean.ExifName, block),
                    PartKind.Xmp => JpegClean.AppSegment(JpegClean.App1, before.Length > 0 ? before : JpegClean.XmpName, block),
                    PartKind.Resources => JpegClean.AppSegment(JpegClean.App13, JpegClean.PhotoshopName, block),
                    PartKind.Index => JpegClean.AppSegment(JpegClean.App2, JpegClean.MpfName, block),
                    _ => JpegClean.AppSegment(JpegClean.Comment, [], block),
                },
        };
        parts.Add(PartKind.Rest, 0, 2);
        var blocks = JpegClean.ExifBlocks(plan, segments, kinds);
        if (blocks.Exists(b => b.Ranges.Count > 1) || kinds.Contains(JpegClean.Kind.OddExif))
            parts.Refuse("The file's EXIF is in several pieces.");
        // The metadata's place is before the first segment that makes the picture: EXIF first, but for JFIF's.
        var leading = segments.TakeWhile(s => s.IsMetadata).Count();
        var exifAt = Enumerable.Range(0, leading).TakeWhile(i => segments[i].Marker == JpegClean.App0).Count();
        var xmpAt = Math.Max(exifAt, Enumerable.Range(0, leading).LastOrDefault(i => kinds[i] == JpegClean.Kind.Exif, -1) + 1);
        var resourcesAt = Math.Max(xmpAt, Enumerable.Range(0, leading).LastOrDefault(i => kinds[i] is JpegClean.Kind.Xmp or JpegClean.Kind.Extended, -1) + 1);
        for (var i = 0; i <= segments.Count; i++)
        {
            foreach (var (kind, at) in new[] { (PartKind.Exif, exifAt), (PartKind.Xmp, xmpAt), (PartKind.Resources, resourcesAt), (PartKind.Comment, leading) })
            {
                if (at == i)
                    parts.New[kind] = parts._parts.Count;
            }
            if (i == segments.Count)
                break;
            var segment = segments[i];
            FileRange Before(FileRange block) => new(segment.Payload, block.Start - segment.Payload);
            switch (kinds[i])
            {
                case JpegClean.Kind.Exif:
                    var exif = JpegClean.After(segment, JpegClean.ExifName.Length);
                    parts.Add(PartKind.Exif, segment.Start, segment.End, block: exif, before: Before(exif));
                    break;
                case JpegClean.Kind.Xmp:
                    var packet = JpegClean.Packet(plan, segment);
                    parts.Add(PartKind.Xmp, segment.Start, segment.End, block: packet, before: Before(packet));
                    break;
                case JpegClean.Kind.Photoshop:
                    parts.Add(PartKind.Resources, segment.Start, segment.End, block: JpegClean.After(segment, JpegClean.PhotoshopName.Length));
                    break;
                case JpegClean.Kind.Pictures:
                    parts.Add(PartKind.Index, segment.Start, segment.End, block: JpegClean.After(segment, JpegClean.MpfName.Length));
                    break;
                case JpegClean.Kind.Harmless when segment.Marker == JpegClean.Comment:
                    parts.Add(PartKind.Comment, segment.Start, segment.End, block: JpegClean.After(segment, 0));
                    break;
                default:
                    parts.Add(PartKind.Rest, segment.Start, segment.End);
                    break;
            }
        }
        var last = segments.Count > 0 ? segments[^1].End : 2;
        parts.Add(PartKind.Rest, last, end);
        if (parts._parts.Count(p => p.Kind == PartKind.Index) > 1)
            parts.Refuse("The file lists its pictures twice.");
        Behind(plan, parts, blocks, end);
        // A part of its own: it isn't the first picture's.
        parts._parts.Add(new FilePart(PartKind.Rest, "", new FileRange(end, file.Length - end), default, default));
        return parts;
    }

    /// <summary>
    /// What follows the picture: other pictures and a Motion Photo's video are found from the file's end or by the list
    /// that is written anew, but a camera's maker notes may count to them from the EXIF's start.
    /// </summary>
    private static void Behind(CleanPlan plan, PictureParts parts, List<BlockInFile> exif, long end)
    {
        var look = new CleanPlan(plan.File, RemovalMode.Location, plan.Cancellation);
        Trailer.Look(look, end);
        if (look.HoldsUnseen)
            parts.Refuse("The file holds data after its picture that Filee doesn't know.");
        if (!look.HoldsMore && parts.One(PartKind.Index) is null)
            return;
        try
        {
            if (exif.Exists(b => ExifFields.HasMakerNote(b.Read(plan))))
                parts.Refuse("The camera's own notes may count to what is after the picture.");
        }
        catch (MetadataRefusedException ex)
        {
            parts.Refuse(ex.Message);
        }
    }

    /// <summary>
    /// The list of a JPEG's pictures (CIPA DC-007) for a first one that got longer by <paramref name="longer"/> bytes,
    /// <paramref name="behind"/> of them after the list: the others' places count from it.
    /// </summary>
    public static byte[] MovedIndex(byte[] index, long longer, long behind)
    {
        const ushort entries = 0xB002;
        const int entrySize = 16, sizeAt = 4, offsetAt = 8;
        if (TiffReader.Open(ByteWindow.Whole(new MemoryStream(index, writable: false)), 42) is not { } tiff
            || !tiff.Directory(tiff.First).TryGetValue(entries, out var list) || list.Size % entrySize != 0)
            throw new MetadataRefusedException("The file's list of its pictures can't be read.");
        var moved = index.ToArray();
        for (var at = (int)list.Offset; at < list.Offset + list.Size; at += entrySize)
        {
            if (at == list.Offset)
                Shift(at + sizeAt, longer);
            else if (Read(at + offsetAt) != 0)
                Shift(at + offsetAt, behind);
        }
        return moved;

        uint Read(int at) => tiff.BigEndian ? BinaryPrimitives.ReadUInt32BigEndian(moved.AsSpan(at)) : BinaryPrimitives.ReadUInt32LittleEndian(moved.AsSpan(at));

        void Shift(int at, long by)
        {
            var value = Read(at) + by;
            if (value is < 0 or > uint.MaxValue)
                throw new MetadataRefusedException("The file's list of its pictures can't be read.");
            if (tiff.BigEndian)
                BinaryPrimitives.WriteUInt32BigEndian(moved.AsSpan(at), (uint)value);
            else
                BinaryPrimitives.WriteUInt32LittleEndian(moved.AsSpan(at), (uint)value);
        }
    }

    // ───────── PNG ─────────

    private static PictureParts Png(CleanPlan plan)
    {
        var chunks = PngClean.Chunks(plan, out var end);
        var parts = new PictureParts
        {
            Made = (kind, name, before, block) => kind switch
            {
                PartKind.Exif => PngClean.Made("eXIf", [.. before, .. block]),
                PartKind.Xmp => PngClean.Made("iTXt", [.. System.Text.Encoding.ASCII.GetBytes(PngClean.XmpKeyword), 0, 0, 0, 0, 0, .. block]),
                PartKind.Time => PngClean.Made("tIME", block),
                // The block of a text says itself which chunk it is.
                _ => PngClean.Made(System.Text.Encoding.ASCII.GetString(block, 0, 4), block[4..]),
            },
        };
        parts.Add(PartKind.Rest, 0, PngClean.Signature.Length);
        foreach (var chunk in chunks)
        {
            plan.Check();
            var keyword = PngClean.TextChunks.Contains(chunk.Type) ? PngClean.KeywordOf(plan, chunk) : "";
            var data = new FileRange(chunk.Data, chunk.Length);
            if (chunk.Type == "eXIf")
            {
                var start = ExifPlaces.TiffStart(plan.Read(chunk.Data, chunk.Length));
                parts.Add(PartKind.Exif, chunk.Start, chunk.End, block: new FileRange(chunk.Data + start, chunk.Length - start), before: data with { Length = start });
            }
            else if (keyword.Equals(PngClean.XmpKeyword, StringComparison.OrdinalIgnoreCase))
            {
                parts._parts.Add(new FilePart(PartKind.Xmp, "", new FileRange(chunk.Start, chunk.End - chunk.Start), data, default) { Unpacked = PngClean.Text.Read(plan, chunk).Bytes });
            }
            else if (keyword.StartsWith(PngClean.RawProfile, StringComparison.OrdinalIgnoreCase))
            {
                var kept = keyword[PngClean.RawProfile.Length..].ToUpperInvariant();
                if (kept is "EXIF" or "APP1")
                    parts.Elsewhere.Add(PartKind.Exif);
                if (kept is "XMP" or "APP1")
                    parts.Elsewhere.Add(PartKind.Xmp);
                parts.Add(PartKind.Rest, chunk.Start, chunk.End);
            }
            else if (keyword.Length > 0 && PngText.NameOf(keyword) is { } name)
            {
                parts.Add(PartKind.Text, chunk.Start, chunk.End, name, data);
            }
            else if (chunk.Type == "tIME")
            {
                parts.Add(PartKind.Time, chunk.Start, chunk.End, block: data);
            }
            else
            {
                parts.Add(PartKind.Rest, chunk.Start, chunk.End);
            }
            // After the first of the picture's runs, which has the header and ends before the picture's data.
            if (chunk.IsPicture && parts.New.Count == 0)
            {
                foreach (var kind in new[] { PartKind.Exif, PartKind.Xmp, PartKind.Text, PartKind.Time })
                    parts.New[kind] = parts._parts.Count;
            }
        }
        Ends(plan, parts, end);
        return parts;
    }

    /// <summary>What follows a PNG or a WebP is no part of it: nobody can say what it counts from.</summary>
    private static void Ends(CleanPlan plan, PictureParts parts, long end)
    {
        var look = new CleanPlan(plan.File, RemovalMode.Location, plan.Cancellation);
        Trailer.Look(look, end);
        if (look.HoldsMore || look.HoldsUnseen)
            parts.Refuse("The file holds data after its picture that Filee doesn't know.");
        parts._parts.Add(new FilePart(PartKind.Rest, "", new FileRange(end, plan.File.Length - end), default, default));
    }

    // ───────── WebP ─────────

    private static PictureParts Webp(CleanPlan plan)
    {
        var parts = new PictureParts { Made = (kind, _, before, block) => WebpClean.Made(kind == PartKind.Exif ? "EXIF" : "XMP ", [.. before, .. block]) };
        var header = plan.Read(0, WebpClean.HeaderLength);
        var end = 8L + BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        if (end > plan.File.Length)
            throw new MetadataRefusedException("The WebP's chunks can't be read.");
        parts.Add(PartKind.Header, 0, WebpClean.HeaderLength);
        var chunks = WebpClean.Chunks(plan, WebpClean.HeaderLength, end);
        if (chunks.Exists(c => c.Type == "VP8X") && (chunks[0].Type != "VP8X" || chunks[0].Length < 10 || chunks.Count(c => c.Type == "VP8X") > 1) || WebpParts.SizeOf(plan, chunks) is null)
            parts.Refuse("The WebP's header can't be read.");
        foreach (var chunk in chunks)
        {
            var data = new FileRange(chunk.Data, chunk.Length);
            if (WebpClean.IsExif(chunk))
            {
                var start = ExifPlaces.TiffStart(plan.Read(chunk.Data, chunk.Length));
                parts.Add(PartKind.Exif, chunk.Start, chunk.End, block: new FileRange(chunk.Data + start, chunk.Length - start), before: data with { Length = start });
            }
            else if (WebpClean.IsXmp(chunk))
            {
                // The EXIF goes before it.
                parts.New.TryAdd(PartKind.Exif, parts._parts.Count);
                parts.Add(PartKind.Xmp, chunk.Start, chunk.End, block: data);
            }
            else
            {
                parts.Add(chunk.Type == "VP8X" ? PartKind.Header : PartKind.Rest, chunk.Start, chunk.End, chunk.Type == "VP8X" ? chunk.Type : "");
            }
        }
        // A last chunk without the byte that makes its size even has nothing after it.
        if (chunks.Count > 0 && (chunks[^1].Length & 1) != 0 && chunks[^1].End == chunks[^1].Data + chunks[^1].Length)
            parts.Refuse("The WebP's last chunk isn't whole.");
        parts.New.TryAdd(PartKind.Exif, parts._parts.Count);
        parts.New[PartKind.Xmp] = parts._parts.Count;
        Ends(plan, parts, end);
        return parts;
    }
}

/// <summary>The parts of a WebP (RFC 9649) that say what it holds.</summary>
internal static class WebpParts
{
    /// <summary>The picture's size, and whether it can be seen through; null when the file doesn't say.</summary>
    public static (int Width, int Height, bool Alpha)? SizeOf(CleanPlan plan, List<WebpClean.Chunk> chunks)
    {
        foreach (var chunk in chunks)
        {
            if (chunk.Type is not ("VP8X" or "VP8 " or "VP8L") || chunk.Length < 10)
                continue;
            var start = plan.Read(chunk.Data, 10);
            return chunk.Type switch
            {
                "VP8X" => (1 + (start[4] | start[5] << 8 | start[6] << 16), 1 + (start[7] | start[8] << 8 | start[9] << 16), (start[0] & WebpClean.AlphaFlag) != 0),
                // A frame's tag, three bytes that start a key frame, then 14 bits for each side.
                "VP8 " when start[3] == 0x9D && start[4] == 0x01 && start[5] == 0x2A => ((start[6] | start[7] << 8) & 0x3FFF, (start[8] | start[9] << 8) & 0x3FFF, false),
                "VP8L" when start[0] == 0x2F && BinaryPrimitives.ReadUInt32LittleEndian(start.AsSpan(1)) is var bits =>
                    (1 + (int)(bits & 0x3FFF), 1 + (int)(bits >> 14 & 0x3FFF), (bits >> 28 & 1) != 0),
                _ => null,
            };
        }
        return null;
    }

    /// <summary>The chunk that says what a WebP holds: the old one's flags, or a new one's for a file without it.</summary>
    public static byte[] Features(byte[]? old, (int Width, int Height, bool Alpha) size, bool exif, bool xmp)
    {
        var data = old ?? [
            (byte)(size.Alpha ? WebpClean.AlphaFlag : 0), 0, 0, 0,
            (byte)(size.Width - 1), (byte)(size.Width - 1 >> 8), (byte)(size.Width - 1 >> 16),
            (byte)(size.Height - 1), (byte)(size.Height - 1 >> 8), (byte)(size.Height - 1 >> 16),
        ];
        data[0] = (byte)(data[0] & ~(WebpClean.ExifFlag | WebpClean.XmpFlag) | (exif ? WebpClean.ExifFlag : 0) | (xmp ? WebpClean.XmpFlag : 0));
        return WebpClean.Made("VP8X", data);
    }
}
