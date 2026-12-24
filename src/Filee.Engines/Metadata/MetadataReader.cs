// The common fields of a picture for people without ExifTool: EXIF, GPS, XMP, IPTC, a PNG's texts, comments, and what the
// file says of itself, in JPEG, PNG and animated PNG, WebP, GIF, HEIC, AVIF and TIFF. They have the names and the printed
// values ExifTool gives them, so what is changed here is the same change with ExifTool, and a saved preset works with
// either. Far fewer than ExifTool's: a field Filee doesn't know, or can't print the same way, is left out, and the window
// says that a file can hold more. When ExifTool is there, it reads. A PDF's document information and XMP are PdfFields'.
//
// The file is hostile until read: nothing here decodes a picture, every block is read within CleanPlan's limits, and one
// that can't be read is left out while the rest shows.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Filee.Engines.Pdf;

namespace Filee.Engines.Metadata;

/// <summary>What Filee's own reader found in a file.</summary>
/// <param name="CanWrite">
/// Filee can also change fields of this file (<see cref="MetadataWriter"/>): those that are <see cref="MetadataField.Editable"/>,
/// and new ones.
/// </param>
public sealed record OwnFields(IReadOnlyList<MetadataField> Fields, bool CanWrite);

public static class MetadataReader
{
    /// <summary>The formats whose common fields Filee reads itself.</summary>
    public static IReadOnlyList<string> Formats { get; } = [.. MetadataCleaner.Formats, "tiff", "pdf"];

    public static bool Handles(string? formatId) => formatId is not null && Formats.Contains(formatId);

    /// <summary>
    /// The common fields of the file at <paramref name="path"/>, in its order. Throws <see cref="IOException"/> when it
    /// is no picture or PDF Filee can read.
    /// </summary>
    public static Task<OwnFields> ReadAsync(string path, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using (var file = File.OpenRead(path))
        {
            try
            {
                return Read(file, cancellationToken);
            }
            catch (MetadataRefusedException) when (IsPdf(file)) { }
        }
        return PdfFields.ReadLocked(path, cancellationToken);
    }, cancellationToken);

    internal static bool IsPdf(Stream file)
    {
        Span<byte> start = stackalloc byte[5];
        return ByteWindow.Whole(file).TryRead(0, start) && PdfRevision.Is(start);
    }

    /// <summary>
    /// Remove location (or, with <paramref name="everything"/>, Remove everything) of Filee's own takes the field, whether
    /// it can be changed by itself or not: what the window strikes through.
    /// </summary>
    public static bool IsTaken(MetadataField field, bool everything) =>
        everything ? ExifTool.IsEditable(field.Family, field.Group, field.Tag, field.Items) && !ExifTool.KeptByRemoveAll(field)
        : field.Family is "EXIF" or "XMP" or "IPTC" or "PNG" && ExifTool.IsLocation(field);

    internal static OwnFields Read(Stream file, CancellationToken cancellationToken)
    {
        var plan = new CleanPlan(ByteWindow.Whole(file), RemovalMode.Location, cancellationToken);
        var start = new byte[(int)Math.Min(256, file.Length)];
        plan.Fill(0, start);
        if (PdfRevision.Is(start))
            return PdfFields.Read(plan);
        var canWrite = CanWrite(plan, start);
        var reader = new Reader(plan, new FieldList { Editable = canWrite });
        if (JpegClean.Is(start))
            reader.Jpeg();
        else if (PngClean.Is(start))
            reader.Png();
        else if (WebpClean.Is(start))
            reader.WebP();
        else if (GifClean.Is(start))
            reader.Gif();
        else if (HeifClean.Is(start))
            reader.Heif(Encoding.Latin1.GetString(start, 8, 4));
        else if (TiffReader.Open(plan.File, 42) is { } tiff)
            reader.Tiff(tiff);
        else
            throw new MetadataRefusedException("The file isn't a kind of picture Filee can read.");
        return new OwnFields(reader.Fields, canWrite);
    }

    private static bool CanWrite(CleanPlan plan, ReadOnlySpan<byte> start)
    {
        try
        {
            return PictureParts.Of(plan, start) is { Refusal: null };
        }
        catch (MetadataRefusedException)
        {
            return false;
        }
    }

    private sealed class Reader(CleanPlan plan, FieldList fields)
    {
        public IReadOnlyList<MetadataField> Fields => fields.Fields;

        /// <summary>Reads one block; what can't be read is left out.</summary>
        private void Try(Action read)
        {
            try
            {
                read();
            }
            catch (MetadataRefusedException)
            {
                plan.Check();
            }
        }

        private void Fact(string tag, string? value) => fields.Add("File", "File", tag, value);

        private void Fact(string tag, long value) => Fact(tag, value.ToString(CultureInfo.InvariantCulture));

        private void Type(string type, string extension, string mime)
        {
            Fact("FileType", type);
            Fact("FileTypeExtension", extension);
            Fact("MIMEType", mime);
        }

        // ───────── Blocks ─────────

        private void Exif(byte[] block, bool inside = false)
        {
            var start = ExifPlaces.TiffStart(block);
            if (TiffReader.Open(ByteWindow.Whole(new MemoryStream(block, start, block.Length - start, writable: false)), 42) is not { } tiff)
                return;
            if (!inside)
                ByteOrder(tiff);
            ExifFields.Read(tiff, fields, Inside, plan.Cancellation);
        }

        private void ByteOrder(TiffReader tiff) => Fact("ExifByteOrder", tiff.BigEndian ? "Big-endian (Motorola, MM)" : "Little-endian (Intel, II)");

        /// <summary>
        /// A block kept inside another, by its number in a TIFF: shown, but not changed there.
        /// </summary>
        private void Inside(ushort tag, byte[] block)
        {
            var editable = fields.Editable;
            fields.Editable = false;
            Try(() =>
            {
                switch (tag)
                {
                    case ExifNames.Xmp:
                        XmpFields.Read(block, fields, plan);
                        break;
                    case ExifNames.Iptc:
                        IptcFields.Read(block, fields);
                        break;
                    // Not one inside the other inside the other.
                    case ExifNames.Photoshop:
                        IptcFields.ReadResources(block, fields, (inner, data) =>
                        {
                            if (inner == ExifNames.Xmp)
                                Try(() => XmpFields.Read(data, fields, plan));
                        });
                        break;
                    case ExifNames.ExifPointer:
                        Exif(block, inside: true);
                        break;
                    case ExifNames.Profile:
                        Profile(block);
                        break;
                }
            });
            fields.Editable = editable;
        }

        /// <summary>A colour profile (ICC.1): what its header says, its name and its copyright.</summary>
        private void Profile(byte[] profile)
        {
            const int header = 128, entry = 12, mostTags = 100;
            if (!ColourProfile.Is(profile) || profile.Length < header + 4)
                return;
            void Add(string group, string tag, string? value) => fields.Add("ICC_Profile", group, tag, value);
            string Letters(int at) => Encoding.Latin1.GetString(profile, at, 4);
            Add("ICC-header", "ProfileVersion", string.Create(CultureInfo.InvariantCulture, $"{profile[8]}.{profile[9] >> 4}.{profile[9] & 15}"));
            Add("ICC-header", "ProfileClass", Letters(12) switch
            {
                "scnr" => "Input Device Profile",
                "mntr" => "Display Device Profile",
                "prtr" => "Output Device Profile",
                "spac" => "ColorSpace Conversion Profile",
                _ => null,
            });
            Add("ICC-header", "ColorSpaceData", Letters(16) is "RGB " or "GRAY" or "CMYK" or "Lab " or "XYZ " ? Letters(16) : null);
            var date = Enumerable.Range(0, 6).Select(i => (int)BinaryPrimitives.ReadUInt16BigEndian(profile.AsSpan(24 + i * 2))).ToArray();
            Add("ICC-header", "ProfileDateTime", string.Create(CultureInfo.InvariantCulture, $"{date[0]:0000}:{date[1]:00}:{date[2]:00} {date[3]:00}:{date[4]:00}:{date[5]:00}"));
            var count = Math.Min(mostTags, BinaryPrimitives.ReadUInt32BigEndian(profile.AsSpan(header)));
            for (var at = header + 4; count > 0 && at + entry <= profile.Length; at += entry, count--)
            {
                var (offset, length) = (BinaryPrimitives.ReadUInt32BigEndian(profile.AsSpan(at + 4)), BinaryPrimitives.ReadUInt32BigEndian(profile.AsSpan(at + 8)));
                var tag = Letters(at) switch { "desc" => "ProfileDescription", "cprt" => "ProfileCopyright", _ => null };
                if (tag is not null && offset <= profile.Length && length <= profile.Length - offset)
                    Add("ICC_Profile", tag, ProfileText(profile.AsSpan((int)offset, (int)length)));
            }
        }

        private static string? ProfileText(ReadOnlySpan<byte> text)
        {
            if (text.Length < 12)
                return null;
            var length = BinaryPrimitives.ReadUInt32BigEndian(text[8..]);
            if (text.StartsWith("text"u8))
                return Encoding.Latin1.GetString(text[8..]).TrimEnd('\0');
            if (text.StartsWith("desc"u8))
                return length <= text.Length - 12 ? Encoding.Latin1.GetString(text.Slice(12, (int)length)).TrimEnd('\0') : null;
            if (!text.StartsWith("mluc"u8))
                return null;
            // A text for each language: the English one, or the only one.
            for (var at = 16; length > 0 && at + 12 <= text.Length; at += 12, length--)
            {
                var (size, from) = (BinaryPrimitives.ReadUInt32BigEndian(text[(at + 4)..]), BinaryPrimitives.ReadUInt32BigEndian(text[(at + 8)..]));
                if (text[at..].StartsWith("enUS"u8) && from <= text.Length && size <= text.Length - from)
                    return Encoding.BigEndianUnicode.GetString(text.Slice((int)from, (int)size)).TrimEnd('\0');
            }
            return null;
        }

        // ───────── Files ─────────

        public void Jpeg()
        {
            Type("JPEG", "jpg", "image/jpeg");
            var segments = JpegClean.Segments(plan, 0, plan.File.Length, out _);
            var kinds = JpegClean.Kinds(plan, segments);
            foreach (var block in JpegClean.ExifBlocks(plan, segments, kinds))
                Try(() => Exif(block.Read(plan)));
            var comments = segments.Count(s => s.Marker == JpegClean.Comment);
            for (var i = 0; i < segments.Count; i++)
            {
                plan.Check();
                var segment = segments[i];
                switch (kinds[i])
                {
                    case JpegClean.Kind.Xmp:
                        var packet = JpegClean.Packet(plan, segment);
                        Try(() => XmpFields.Read(plan.Read(packet.Start, packet.Length), fields, plan));
                        break;
                    case JpegClean.Kind.Photoshop when i == 0 || kinds[i - 1] != JpegClean.Kind.Photoshop:
                        // Resources longer than a segment go on in the next.
                        var ranges = Enumerable.Range(i, segments.Count - i).TakeWhile(j => kinds[j] == JpegClean.Kind.Photoshop)
                            .Select(j => JpegClean.After(segments[j], JpegClean.PhotoshopName.Length)).ToList();
                        Try(() => IptcFields.ReadResources(new BlockInFile(ranges).Read(plan), fields, Inside));
                        break;
                    case JpegClean.Kind.Harmless when segment.Marker == JpegClean.App0 && segment.Length >= 12:
                        Jfif(plan.Read(segment.Payload, 12));
                        break;
                    case JpegClean.Kind.Harmless when segment.Marker == JpegClean.Comment:
                        var comment = ExifForm.Decoded(plan.Read(segment.Payload, segment.Length).AsSpan().TrimEnd((byte)0));
                        fields.Add("File", "File", "Comment", [comment.Text], canWrite: comments == 1 && comment.Sure);
                        break;
                    case JpegClean.Kind.Harmless when segment.Marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xCC && segment.Length >= 6:
                        Frame(segment.Marker, plan.Read(segment.Payload, segment.Length));
                        break;
                }
            }
            // After the packet they go on from: its fields come first, and these aren't changed.
            fields.Editable = false;
            Try(() =>
            {
                foreach (var (_, parts) in JpegClean.Extended(plan, segments, kinds))
                {
                    var block = new BlockInFile([.. parts.Select(p => p.Range)]);
                    if (block.Length <= XmpFields.MaxPacket)
                        Try(() => XmpFields.Read(block.Read(plan), fields, plan));
                }
            });
            if (JpegClean.WholeProfile(plan, segments, kinds))
            {
                using var profile = new MemoryStream();
                foreach (var segment in segments.Where((_, i) => kinds[i] == JpegClean.Kind.Profile).OrderBy(s => plan.Read(s.Payload + 12, 1)[0]))
                    profile.Write(plan.Read(segment.Payload + 14, segment.Length - 14));
                Profile(profile.ToArray());
            }
        }

        private void Jfif(byte[] start)
        {
            if (!start.AsSpan().StartsWith("JFIF\0"u8))
                return;
            void Add(string tag, string? value) => fields.Add("JFIF", "JFIF", tag, value);
            Add("JFIFVersion", string.Create(CultureInfo.InvariantCulture, $"{start[5]}.{start[6]:00}"));
            Add("ResolutionUnit", start[7] switch { 0 => "None", 1 => "inches", 2 => "cm", _ => null });
            Add("XResolution", BinaryPrimitives.ReadUInt16BigEndian(start.AsSpan(8)).ToString(CultureInfo.InvariantCulture));
            Add("YResolution", BinaryPrimitives.ReadUInt16BigEndian(start.AsSpan(10)).ToString(CultureInfo.InvariantCulture));
        }

        private void Frame(byte marker, byte[] frame)
        {
            Fact("ImageWidth", BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(3)));
            Fact("ImageHeight", BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(1)));
            Fact("EncodingProcess", marker switch
            {
                0xC0 => "Baseline DCT, Huffman coding",
                0xC1 => "Extended sequential DCT, Huffman coding",
                0xC2 => "Progressive DCT, Huffman coding",
                0xC3 => "Lossless, Huffman coding",
                _ => null,
            });
            Fact("BitsPerSample", frame[0]);
            Fact("ColorComponents", frame[5]);
            // Three components, the colours sampled once: the first one's numbers say how it is.
            if (frame.Length >= 15 && frame[5] == 3 && frame[10] == 0x11 && frame[13] == 0x11)
                Fact("YCbCrSubSampling", ExifForm.SubsamplingText(frame[7] >> 4, frame[7] & 15));
        }

        public void Png()
        {
            var chunks = PngClean.Chunks(plan, out _);
            var header = plan.Read(PngClean.Signature.Length + 8, 13);
            var animated = chunks.Exists(c => c.IsPicture && Holds(c, "acTL"u8));
            Type(animated ? "APNG" : "PNG", animated ? "apng" : "png", animated ? "image/apng" : "image/png");
            void Add(string tag, string? value, bool canWrite = false) => fields.Add("PNG", "PNG", tag, value, canWrite);
            Add("ImageWidth", BinaryPrimitives.ReadUInt32BigEndian(header).ToString(CultureInfo.InvariantCulture));
            Add("ImageHeight", BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4)).ToString(CultureInfo.InvariantCulture));
            Add("BitDepth", header[8].ToString(CultureInfo.InvariantCulture));
            Add("ColorType", header[9] switch { 0 => "Grayscale", 2 => "RGB", 3 => "Palette", 4 => "Grayscale with Alpha", 6 => "RGB with Alpha", _ => null });
            Add("Compression", header[10] == 0 ? "Deflate/Inflate" : null);
            Add("Filter", header[11] == 0 ? "Adaptive" : null);
            Add("Interlace", header[12] switch { 0 => "Noninterlaced", 1 => "Adam7 Interlace", _ => null });

            var names = chunks.Where(c => PngClean.TextChunks.Contains(c.Type)).CountBy(c => PngText.NameOf(PngClean.KeywordOf(plan, c)) ?? "").ToDictionary();
            var editable = fields.Editable;
            // The blocks of their own before those kept as text.
            foreach (var chunk in chunks.OrderBy(c => c.Type is "zTXt" or "tEXt" ? 1 : 0))
            {
                plan.Check();
                fields.Editable = editable;
                Try(() =>
                {
                    switch (chunk.Type)
                    {
                        case "eXIf":
                            Exif(plan.Read(chunk.Data, chunk.Length));
                            break;
                        case "tIME" when chunk.Length == 7:
                            var time = plan.Read(chunk.Data, 7);
                            Add("ModifyDate", string.Create(CultureInfo.InvariantCulture,
                                $"{time[0] << 8 | time[1]:0000}:{time[2]:00}:{time[3]:00} {time[4]:00}:{time[5]:00}:{time[6]:00}"), canWrite: true);
                            break;
                        case "pHYs" when chunk.Length == 9:
                            var size = plan.Read(chunk.Data, 9);
                            fields.Add("PNG", "PNG-pHYs", "PixelsPerUnitX", BinaryPrimitives.ReadUInt32BigEndian(size).ToString(CultureInfo.InvariantCulture));
                            fields.Add("PNG", "PNG-pHYs", "PixelsPerUnitY", BinaryPrimitives.ReadUInt32BigEndian(size.AsSpan(4)).ToString(CultureInfo.InvariantCulture));
                            fields.Add("PNG", "PNG-pHYs", "PixelUnits", size[8] switch { 0 => "Unknown", 1 => "meters", _ => null });
                            break;
                        case "iCCP":
                            var name = PngClean.KeywordOf(plan, chunk);
                            var packed = plan.Read(chunk.Data, chunk.Length);
                            Add("ProfileName", name.Length > 0 ? name : null);
                            if (packed.Length > name.Length + 2)
                                Profile(PngClean.Text.Unpacked(packed[(name.Length + 2)..], plan));
                            break;
                        case var type when PngClean.TextChunks.Contains(type):
                            Text(chunk, names);
                            break;
                    }
                });
            }
        }

        /// <summary>A run of the picture's chunks before its data holds one of that name.</summary>
        private bool Holds(PngClean.Chunk run, ReadOnlySpan<byte> type)
        {
            Span<byte> header = stackalloc byte[8];
            for (var at = run.Start; at < run.End;)
            {
                plan.Check();
                plan.Fill(at, header);
                if (header[4..].SequenceEqual(type))
                    return true;
                if (header[4..].SequenceEqual("IDAT"u8))
                    return false;
                at += 12 + BinaryPrimitives.ReadUInt32BigEndian(header);
            }
            return false;
        }

        private void Text(PngClean.Chunk chunk, Dictionary<string, int> names)
        {
            var keyword = PngClean.KeywordOf(plan, chunk);
            var text = PngClean.Text.Read(plan, chunk);
            if (keyword.Equals(PngClean.XmpKeyword, StringComparison.OrdinalIgnoreCase))
            {
                XmpFields.Read(text.Bytes, fields, plan);
                return;
            }
            if (keyword.StartsWith(PngClean.RawProfile, StringComparison.OrdinalIgnoreCase))
            {
                var block = text.Block;
                fields.Editable = false;
                if (block.AsSpan().StartsWith(JpegClean.XmpName))
                    XmpFields.Read(block[JpegClean.XmpName.Length..], fields, plan);
                else if (block is [(byte)'<', ..])
                    XmpFields.Read(block, fields, plan);
                else if (block.AsSpan().StartsWith("8BIM"u8))
                    IptcFields.ReadResources(block, fields, Inside);
                else if (block is [0x1C, ..])
                    IptcFields.Read(block, fields);
                else if (ColourProfile.Is(block))
                    Profile(block);
                else
                    Exif(block);
                return;
            }
            if (PngText.NameOf(keyword) is not { } name)
                return;
            var value = PngText.Shown(name, (chunk.Type == "iTXt" ? Encoding.UTF8 : Encoding.Latin1).GetString(text.Bytes).TrimEnd('\0'));
            var tag = text.Language.Length > 0 && !text.Language.Equals("x-default", StringComparison.OrdinalIgnoreCase) ? $"{name}-{text.Language}" : name;
            fields.Add("PNG", "PNG", tag, value, canWrite: names[name] == 1 && tag == name);
        }

        public void WebP()
        {
            var header = plan.Read(0, WebpClean.HeaderLength);
            var chunks = WebpClean.Chunks(plan, WebpClean.HeaderLength, Math.Min(plan.File.Length, 8L + BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4))));
            Type(chunks.Exists(c => c.Type == "VP8X") ? "Extended WEBP" : "WEBP", "webp", "image/webp");
            if (WebpParts.SizeOf(plan, chunks) is var (width, height, _))
            {
                fields.Add("RIFF", "RIFF", "ImageWidth", width.ToString(CultureInfo.InvariantCulture));
                fields.Add("RIFF", "RIFF", "ImageHeight", height.ToString(CultureInfo.InvariantCulture));
            }
            foreach (var chunk in chunks)
            {
                plan.Check();
                Try(() =>
                {
                    if (WebpClean.IsExif(chunk))
                        Exif(plan.Read(chunk.Data, chunk.Length));
                    else if (WebpClean.IsXmp(chunk))
                        XmpFields.Read(plan.Read(chunk.Data, chunk.Length), fields, plan);
                    else if (chunk.Type == "ICCP")
                        Profile(plan.Read(chunk.Data, chunk.Length));
                });
            }
        }

        public void Gif()
        {
            Type("GIF", "gif", "image/gif");
            var header = plan.Read(0, GifClean.HeaderLength);
            void Add(string tag, string value) => fields.Add("GIF", "GIF", tag, value);
            Add("GIFVersion", Encoding.ASCII.GetString(header, 3, 3));
            Add("ImageWidth", BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(6)).ToString(CultureInfo.InvariantCulture));
            Add("ImageHeight", BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8)).ToString(CultureInfo.InvariantCulture));
            Add("HasColorMap", (header[10] & 0x80) != 0 ? "Yes" : "No");
            Add("ColorResolutionDepth", ((header[10] >> 4 & 7) + 1).ToString(CultureInfo.InvariantCulture));
            Add("BitsPerPixel", ((header[10] & 7) + 1).ToString(CultureInfo.InvariantCulture));
            Add("BackgroundColor", header[11].ToString(CultureInfo.InvariantCulture));
            foreach (var block in GifClean.Blocks(plan, GifClean.HeaderLength + GifClean.ColourTable(header[10]), out _))
            {
                plan.Check();
                Try(() =>
                {
                    if (block.Kind == GifClean.Kind.Xmp && GifClean.Packet(plan, block) is { } packet)
                        XmpFields.Read(packet, fields, plan);
                    else if (block.Kind == GifClean.Kind.Comment)
                        Fact("Comment", ExifForm.Decoded(Joined(plan.Read(block.Start + 2, block.End - block.Start - 2))).Text);
                });
            }
        }

        /// <summary>The bytes in a GIF's blocks: each a length and as many bytes.</summary>
        private static byte[] Joined(byte[] blocks)
        {
            using var all = new MemoryStream();
            for (var at = 0; at < blocks.Length && blocks[at] > 0; at += 1 + blocks[at])
                all.Write(blocks, at + 1, Math.Min(blocks[at], blocks.Length - at - 1));
            return all.ToArray();
        }

        public void Heif(string brand)
        {
            if (brand.StartsWith("avi", StringComparison.Ordinal))
                Type("AVIF", "avif", "image/avif");
            else if (brand is "heic" or "heix")
                Type("HEIC", "heic", "image/heic");
            foreach (var (isExif, block) in HeifClean.Metadata(plan))
            {
                Try(() =>
                {
                    var bytes = block.Read(plan);
                    if (!isExif)
                    {
                        XmpFields.Read(bytes, fields, plan);
                        return;
                    }
                    // Where the TIFF header is, counted from after these four bytes.
                    if (bytes.Length >= 4 && BinaryPrimitives.ReadUInt32BigEndian(bytes) is var start && start <= bytes.Length - 4)
                        Exif(bytes[(4 + (int)start)..]);
                });
            }
        }

        public void Tiff(TiffReader tiff)
        {
            Type("TIFF", "tif", "image/tiff");
            ByteOrder(tiff);
            ExifFields.Read(tiff, fields, Inside, plan.Cancellation);
        }
    }
}

/// <summary>A PNG's texts as fields: what their keywords are called, and the one that is a date.</summary>
internal static class PngText
{
    /// <summary>The keywords of the PNG standard, and one of its programs', by the field's name.</summary>
    private static readonly string[] Keywords = ["Title", "Author", "Description", "Copyright", "Creation Time", "Software", "Disclaimer", "Warning", "Source", "Comment"];

    /// <summary>The keyword of a field Filee can add, or null.</summary>
    public static string? KeywordOf(string name) => Array.Find(Keywords, k => k.Replace(" ", "", StringComparison.Ordinal) == name);

    /// <summary>
    /// "Creation Time" is CreationTime, "date:create" Datecreate, "parameters" Parameters: a capital for each word, and
    /// letters and digits only. Null when nothing is left.
    /// </summary>
    public static string? NameOf(string keyword)
    {
        var name = new StringBuilder();
        var capital = true;
        foreach (var letter in keyword)
        {
            if (char.IsAsciiLetterOrDigit(letter) || letter is '_' or '-')
                name.Append(capital ? char.ToUpperInvariant(letter) : letter);
            capital = letter == ' ' || capital && !char.IsAsciiLetterOrDigit(letter);
        }
        return name.Length > 1 ? name.ToString() : null;
    }

    /// <summary>The standard writes the creation time as an e-mail does: "Wed, 12 Aug 2026 18:42:10 +0900".</summary>
    public static string Shown(string name, string text) =>
        name == "CreationTime" && text.Length < 64 && DateTimeOffset.TryParseExact(text.Trim(), ["ddd, d MMM yyyy HH:mm:ss zzz", "d MMM yyyy HH:mm:ss zzz"], CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var time) ? time.ToString("yyyy':'MM':'dd HH':'mm':'sszzz", CultureInfo.InvariantCulture) : text;
}
