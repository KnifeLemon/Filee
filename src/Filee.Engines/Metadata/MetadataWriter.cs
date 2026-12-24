// Changes single fields of a JPEG, a PNG (animated too) or a WebP in Filee's own code, for people without ExifTool: the
// EXIF fields of ExifNames, IPTC's (JPEG), XMP's, a PNG's texts, a JPEG's comment. The picture is never decoded. Taking
// out the location or everything first is MetadataCleaner's work. A PDF is PdfFields', the location and everything too.
//
// Only what was asked changes, or there is no copy: a field Filee doesn't know, a value the field can't take, and a
// change that would touch something else are refused. The finished copy is read again: every field asked for reads as
// asked, every other one Filee reads is as it was, and every part of the file but the changed blocks holds the same
// bytes. What each block does to keep the fields Filee doesn't read is in ExifFields, XmpFields and IptcFields.

using System.Text;
using Filee.Core.Presets;

namespace Filee.Engines.Metadata;

public static class MetadataWriter
{
    /// <summary>The formats whose fields Filee changes itself.</summary>
    public static IReadOnlyList<string> Formats { get; } = ["jpg", "png", "apng", "webp", "pdf"];

    /// <summary>
    /// Writes <paramref name="edits"/> into a copy of <paramref name="source"/> at <paramref name="target"/>, in place of
    /// any file there. Throws <see cref="MetadataRefusedException"/> when the copy wouldn't carry them as asked, or would
    /// change anything else; then no copy is left behind.
    /// </summary>
    /// <returns>What the copy still holds beside its fields, when the location or everything was taken out too.</returns>
    public static Task<MetadataLook?> WriteAsync(string source, string target, MetadataEdits edits, CancellationToken cancellationToken = default,
        IProgress<double>? progress = null) =>
        Task.Run(() => MetadataCleaner.InWorkFolder(source, target, (from, copy, work) =>
        {
            MetadataLook? look = null;
            using (var pdf = File.OpenRead(from))
            {
                if (MetadataReader.IsPdf(pdf))
                {
                    using (var output = File.Create(copy))
                        PdfFields.Write(pdf, output, edits, cancellationToken, progress);
                    using var changed = File.OpenRead(copy);
                    PdfFields.Check(pdf, changed, edits, cancellationToken);
                    return look;
                }
            }
            if (edits.RemoveAll || edits.RemoveLocation)
            {
                var cleaned = Path.Combine(work, "cleaned");
                look = MetadataCleaner.Clean(from, cleaned, edits.RemoveAll, progress, cancellationToken);
                from = cleaned;
            }
            using var file = File.OpenRead(from);
            using (var output = File.Create(copy))
                Write(file, output, edits, cancellationToken);
            using var written = File.OpenRead(copy);
            Check(file, written, edits, cancellationToken);
            return look;
        }), cancellationToken);

    // ───────── What is asked ─────────

    /// <summary>The changes by the block they go in.</summary>
    private sealed class Asked
    {
        public List<ExifChange> Exif { get; } = [];
        public List<IptcChange> Iptc { get; } = [];
        public List<XmpChange> Xmp { get; } = [];

        /// <summary>A PNG's texts by the field's name; none for one taken out.</summary>
        public Dictionary<string, string?> Texts { get; } = [];

        public (bool Asked, string? Text) Comment { get; set; }

        /// <summary>What each field reads as in the copy; none for one taken out.</summary>
        public Dictionary<string, IReadOnlyList<string>?> Expected { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static Asked Sort(MetadataEdits edits, OwnFields fields, bool isPng)
    {
        var there = fields.Fields.ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase);
        var asked = new Asked();
        // Set after Remove, as with ExifTool: a field in both is set.
        foreach (var key in edits.Remove.Concat(edits.Set.Where(e => e.Value.Count == 0).Select(e => e.Key)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (edits.Set.Any(e => e.Value.Count > 0 && e.Key.Equals(key, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (there.TryGetValue(key, out var field) ? !field.Editable : !Knows(key, isPng))
                throw Unknown(key);
            asked.Expected[key] = null;
            Put(asked, field?.Key ?? key, null, isPng);
        }
        foreach (var (key, items) in edits.Set.Where(e => e.Value.Count > 0))
        {
            if (there.TryGetValue(key, out var field) ? !field.Editable : !Knows(key, isPng))
                throw Unknown(key);
            var name = field?.Key ?? key;
            asked.Expected[key] = Shown(name, items) ?? throw new MetadataRefusedException($"{key} can't be “{string.Join(", ", items)}”.");
            Put(asked, name, items, isPng);
        }
        return asked;

        static MetadataRefusedException Unknown(string key) => new($"Filee can't change {key} in this file. ExifTool may.");
    }

    private static (string Group, string Tag) Split(string key) => key.IndexOf(':') is var colon and > 0 ? (key[..colon], key[(colon + 1)..]) : ("", key);

    /// <summary>A field Filee can add to a file that doesn't have it.</summary>
    private static bool Knows(string key, bool isPng)
    {
        var (group, tag) = Split(key);
        return ExifNames.Find(group, tag) is { Form.CanParse: true } name ? ExifTool.IsEditable("EXIF", group, name.Name, [])
            : group switch
            {
                "IPTC" => !isPng && IptcFields.Knows(tag),
                "PNG" => isPng && (PngText.KeywordOf(tag) is not null || tag == "ModifyDate"),
                "File" => !isPng && tag == "Comment",
                _ => XmpFields.Known(key) is { Form.Raw: not null } property && ExifTool.IsEditable("XMP", group, property.Name, []),
            };
    }

    private static IReadOnlyList<string>? Shown(string key, IReadOnlyList<string> items)
    {
        var (group, tag) = Split(key);
        if (group == "IPTC")
            return IptcFields.Shown(tag, items);
        if (group.StartsWith("XMP-", StringComparison.Ordinal))
            return XmpFields.Shown(key, items);
        if (items is not [var text] || text.Contains('\0'))
            return null;
        var shown = ExifNames.Find(group, tag) is { } exif ? ExifFields.Shown(exif, text)
            : (group, tag) == ("PNG", "ModifyDate") ? MetadataDates.DateTime(text)
            : group == "PNG" ? PngText.Shown(tag, text) : text;
        return shown is null ? null : [shown];
    }

    private static void Put(Asked asked, string key, IReadOnlyList<string>? items, bool isPng)
    {
        var (group, tag) = Split(key);
        if (ExifNames.Find(group, tag) is { } exif)
            asked.Exif.Add(new ExifChange(group, exif, items?[0]));
        else if (group == "IPTC")
            asked.Iptc.Add(new IptcChange(tag, items));
        else if (group == "PNG" && isPng)
            asked.Texts[tag] = items?[0];
        else if (key == "File:Comment")
            asked.Comment = (true, items?[0]);
        else
            asked.Xmp.Add(new XmpChange(key, items));
    }

    // ───────── Writing ─────────

    private static (CleanPlan Plan, PictureParts Parts) TakenApart(Stream file, CancellationToken cancellationToken)
    {
        var plan = new CleanPlan(ByteWindow.Whole(file), RemovalMode.Location, cancellationToken);
        var start = new byte[(int)Math.Min(256, file.Length)];
        plan.Fill(0, start);
        var parts = PictureParts.Of(plan, start) ?? throw new MetadataRefusedException("Filee can't change fields of this kind of file.");
        return parts.Refusal is { } refusal ? throw new MetadataRefusedException(refusal) : (plan, parts);
    }

    internal static void Write(Stream file, Stream output, MetadataEdits edits, CancellationToken cancellationToken)
    {
        var (plan, parts) = TakenApart(file, cancellationToken);
        var isPng = plan.Read(0, 1)[0] == PngClean.Signature[0];
        var changed = Changed(plan, parts, Sort(edits, MetadataReader.Read(file, cancellationToken), isPng), isPng);
        if (parts.One(PartKind.Header) is not null)
            WebpHeader(plan, parts, changed);
        if (parts.One(PartKind.Index) is { } index)
            MoveIndex(plan, parts, changed, index);
        for (var i = 0; i <= parts.Parts.Count; i++)
        {
            foreach (var here in changed.Where(c => c.At == i))
                plan.Put(here.Bytes);
            if (i < parts.Parts.Count && !changed.Exists(c => c.Old == parts.Parts[i]))
                plan.Keep(parts.Parts[i].Range.Start, parts.Parts[i].Range.Length);
        }
        plan.WriteTo(output);
    }

    /// <summary>Bytes in the place of a part, or, with none, before the part of the number <paramref name="At"/>.</summary>
    private sealed record Replaced(int At, FilePart? Old, byte[] Bytes);

    private static List<Replaced> Changed(CleanPlan plan, PictureParts parts, Asked asked, bool isPng)
    {
        var changed = new List<Replaced>();
        // In the order they go in when none is there yet.
        if (asked.Exif.Count > 0)
            Replace(PartKind.Exif, "", old => ExifFields.Change(old ?? [], asked.Exif));
        if (asked.Xmp.Count > 0)
            Replace(PartKind.Xmp, "", old => XmpFields.Change(old, asked.Xmp, plan, parts.MostXmp) ?? []);
        if (asked.Iptc.Count > 0)
        {
            if (!parts.New.ContainsKey(PartKind.Resources))
                throw new MetadataRefusedException("Filee writes IPTC only into a JPEG.");
            Replace(PartKind.Resources, "", old => IptcFields.ChangeResources(old ?? [], asked.Iptc));
        }
        if (asked.Comment is (true, var comment))
        {
            if (!parts.New.ContainsKey(PartKind.Comment))
                throw new MetadataRefusedException("Filee writes a comment only into a JPEG.");
            Replace(PartKind.Comment, "", _ => comment is null ? [] : Encoding.UTF8.GetBytes(comment));
        }
        foreach (var (name, text) in asked.Texts)
        {
            if (name == "ModifyDate")
                Replace(PartKind.Time, "", _ => text is null ? [] : TimeOf(MetadataDates.DateTime(text)!));
            else
                Replace(PartKind.Text, name, _ => text is null ? [] : TextChunk(name, text));
        }
        return changed;

        void Replace(PartKind kind, string name, Func<byte[]?, byte[]> change)
        {
            var old = parts.One(kind, name);
            if (old is null && parts.Elsewhere.Contains(kind))
                throw new MetadataRefusedException("The file keeps its metadata in a form Filee doesn't change.");
            var block = change(old is null || kind is PartKind.Text or PartKind.Time or PartKind.Comment ? null : old.Read(plan));
            if (old is null && block.Length == 0)
                return;
            var before = old is { Before.Length: > 0 } ? plan.Read(old.Before.Start, old.Before.Length) : [];
            changed.Add(new Replaced(old is null ? parts.New[kind] : IndexOf(parts, old), old, block.Length == 0 ? [] : parts.Made(kind, name, before, block)));
        }

        // The file's own spelling of the keyword stays.
        byte[] TextChunk(string name, string text)
        {
            var keyword = parts.One(PartKind.Text, name) is { } old
                ? PngClean.KeywordOf(plan, new PngClean.Chunk("", old.Range.Start, old.Range.End)) : PngText.KeywordOf(name)!;
            byte[] start = [.. Encoding.Latin1.GetBytes(keyword), 0];
            // Latin-1 but for its unused letters, otherwise UTF-8.
            return text.All(c => c is '\n' or >= ' ' and <= '~' or >= '\u00A0' and <= 'ÿ')
                ? [.. "tEXt"u8, .. start, .. Encoding.Latin1.GetBytes(text)]
                : [.. "iTXt"u8, .. start, 0, 0, 0, 0, .. Encoding.UTF8.GetBytes(text)];
        }

        static byte[] TimeOf(string date)
        {
            var parts = date.Split(':', ' ').Select(p => int.Parse(p, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            return [(byte)(parts[0] >> 8), (byte)parts[0], .. parts[1..].Select(p => (byte)p)];
        }
    }

    private static int IndexOf(PictureParts parts, FilePart part)
    {
        for (var i = 0; i < parts.Parts.Count; i++)
        {
            if (ReferenceEquals(parts.Parts[i], part))
                return i;
        }
        throw new ArgumentException("Not a part of the file.", nameof(part));
    }

    private static void WebpHeader(CleanPlan plan, PictureParts parts, List<Replaced> changed)
    {
        bool Has(PartKind kind) => changed.Find(c => c.Bytes.Length == 0 && c.Old?.Kind == kind) is null
            && (parts.One(kind) is not null || changed.Exists(c => c.Old is null && c.Bytes.AsSpan().StartsWith(kind == PartKind.Exif ? "EXIF"u8 : "XMP "u8)));
        var features = parts.One(PartKind.Header, "VP8X");
        var old = features is null ? null : plan.Read(features.Range.Start + 8, features.Range.Length - 8);
        if (old is not null || Has(PartKind.Exif) || Has(PartKind.Xmp))
        {
            var size = WebpParts.SizeOf(plan, WebpClean.Chunks(plan, WebpClean.HeaderLength, parts.Parts[^1].Range.Start)) ?? throw new MetadataRefusedException("The WebP's header can't be read.");
            changed.Insert(0, new Replaced(features is null ? 1 : IndexOf(parts, features), features, WebpParts.Features(old, size, Has(PartKind.Exif), Has(PartKind.Xmp))));
        }
        var header = parts.One(PartKind.Header)!;
        var length = parts.Parts.SkipLast(1).Sum(p => p.Range.Length) + Longer(changed) - 8;
        if (length > uint.MaxValue - 1)
            throw new MetadataRefusedException("The WebP gets too long.");
        var bytes = plan.Read(0, WebpClean.HeaderLength);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)length);
        changed.Insert(0, new Replaced(0, header, bytes));
    }

    private static long Longer(IEnumerable<Replaced> changed) => changed.Sum(c => c.Bytes.Length - (c.Old?.Range.Length ?? 0));

    private static void MoveIndex(CleanPlan plan, PictureParts parts, List<Replaced> changed, FilePart index)
    {
        var at = IndexOf(parts, index);
        var longer = Longer(changed);
        var behind = Longer(changed.Where(c => c.At > at));
        if (longer == 0 && behind == 0)
            return;
        var moved = PictureParts.MovedIndex(index.Read(plan), longer, behind);
        changed.Add(new Replaced(at, index, parts.Made(PartKind.Index, "", [], moved)));
    }

    // ───────── Checking ─────────

    /// <summary>
    /// What changes beside what was asked, as it says something of the file's form: digests, the character set, the
    /// numbers a new directory or record must have, a WebP that now holds more than its picture.
    /// </summary>
    private static readonly HashSet<string> Follows =
    [
        "File:CurrentIPTCDigest", "Photoshop:IPTCDigest", "IPTC:CodedCharacterSet", "IPTC:ApplicationRecordVersion", "ExifIFD:ExifVersion", "GPS:GPSVersionID",
        "File:ExifByteOrder", "File:FileType",
    ];

    /// <summary>Reads the copy again and refuses it when it isn't the file with the changes asked for, and nothing else.</summary>
    internal static void Check(Stream file, Stream copy, MetadataEdits edits, CancellationToken cancellationToken)
    {
        var (plan, parts) = TakenApart(file, cancellationToken);
        var isPng = plan.Read(0, 1)[0] == PngClean.Signature[0];
        var before = MetadataReader.Read(file, cancellationToken);
        var asked = Sort(edits, before, isPng);
        var after = MetadataReader.Read(copy, cancellationToken).Fields.ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, items) in asked.Expected)
        {
            if (items is null ? after.ContainsKey(key) : !after.TryGetValue(key, out var field) || !field.Items.SequenceEqual(items))
                throw new MetadataRefusedException($"{key} wouldn't be as asked.");
        }
        // Without its own text a property is gone in every language.
        bool IsAsked(string key) => asked.Expected.ContainsKey(key)
            || key.StartsWith("XMP-", StringComparison.Ordinal) && asked.Expected.Any(e => e.Value is null && key.StartsWith(e.Key + "-", StringComparison.OrdinalIgnoreCase));
        var was = before.Fields.Where(f => !IsAsked(f.Key) && !Follows.Contains(f.Key)).ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase);
        var other = was.Values.Where(f => !after.TryGetValue(f.Key, out var now) || !now.Items.SequenceEqual(f.Items)).Select(f => f.Key)
            .Concat(after.Keys.Where(key => !was.ContainsKey(key) && !IsAsked(key) && !Follows.Contains(key))).FirstOrDefault();
        if (other is not null)
            throw new MetadataRefusedException($"{other} would change too.");

        // Everything that isn't a changed block, byte for byte.
        var kinds = new HashSet<(PartKind, string)> { (PartKind.Header, ""), (PartKind.Header, "VP8X"), (PartKind.Index, "") };
        if (asked.Exif.Count > 0)
            kinds.Add((PartKind.Exif, ""));
        if (asked.Xmp.Count > 0)
            kinds.Add((PartKind.Xmp, ""));
        if (asked.Iptc.Count > 0)
            kinds.Add((PartKind.Resources, ""));
        if (asked.Comment.Asked)
            kinds.Add((PartKind.Comment, ""));
        kinds.UnionWith(asked.Texts.Keys.Select(name => name == "ModifyDate" ? (PartKind.Time, "") : (PartKind.Text, name)));
        var (copyPlan, copyParts) = TakenApart(copy, cancellationToken);
        Mark(plan, parts);
        Mark(copyPlan, copyParts);
        if (!plan.SamePictureAs(copyPlan))
            throw new MetadataRefusedException("Something else in the file would change.");

        void Mark(CleanPlan of, PictureParts its)
        {
            foreach (var part in its.Parts.Where(p => !kinds.Contains((p.Kind, p.Name))))
                of.Picture(part.Range.Start, part.Range.Length);
        }
    }
}
