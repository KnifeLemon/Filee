// The document information of a PDF and its XMP packet as fields, for people without ExifTool: read with the names and
// printed values ExifTool gives them, and changed by an incremental update (Pdf/PdfRevision), so every byte of the file
// stays and what was there before can still be found in it, as with ExifTool (the window says so; "Remove metadata"
// writes the PDF anew).
//
// The information and the packet say the same thing twice (ISO 32000-2 14.3, ISO 19005 table 1: Title and dc:title,
// Author and dc:creator, Subject and dc:description …). What is asked of one is written into the other too: into a
// packet the file has, and into the information always. A packet is only made when a field of XMP is asked for, and then
// holds what the information says. Keywords kept as dc:subject too are changed there when they were the same.
//
// Read-only here, and refused when a preset asks for a change, which then goes to ExifTool when it is installed:
// - a signed PDF (a /ByteRange anywhere, the form's or the catalog's word for it): any change shows as one made after
//   signing, or breaks a certification;
// - an encrypted PDF: read by PdfPig when it opens without a password, as is one whose cross-reference table is damaged;
// - PDF/A-4, which has no document information.
// A PDF/A-1, -2 or -3 stays one: its two copies stay equal, its identification is locked, the packet is written plain.
// Remove everything leaves only the identification, and values that differ between the two are refused. So is taking the
// title out of a PDF/UA or PDF/X, which must have one.

using System.Globalization;
using System.Text;
using Filee.Core.Presets;
using Filee.Engines.Pdf;

namespace Filee.Engines.Metadata;

internal static class PdfFields
{
    private const string PdfA = "http://www.aiim.org/pdfa/ns/id/", PdfUa = "http://www.aiim.org/pdfua/ns/id/", PdfX = "http://www.npes.org/pdfx/ns/id/";

    /// <summary>The longest string a PDF/A holds, in bytes (ISO 19005-2 6.1.13).</summary>
    private const int MaxString = 32_767;

    /// <summary>How an entry holds its value.</summary>
    private enum Form
    {
        Text,

        /// <summary>A text read as a list.</summary>
        Keywords,
        Date,
        Name,
    }

    /// <param name="Entry">Its key in the information.</param>
    /// <param name="Tag">Its name in the window and in presets.</param>
    /// <param name="Twin">The XMP property that says the same.</param>
    private sealed record Known(string Entry, string Tag, Form Form, string Twin)
    {
        public string Key => "PDF:" + Tag;
    }

    private static readonly Known[] Entries =
    [
        new("Title", "Title", Form.Text, "XMP-dc:Title"),
        new("Author", "Author", Form.Text, "XMP-dc:Creator"),
        new("Subject", "Subject", Form.Text, "XMP-dc:Description"),
        new("Keywords", "Keywords", Form.Keywords, "XMP-pdf:Keywords"),
        new("Creator", "Creator", Form.Text, "XMP-xmp:CreatorTool"),
        new("Producer", "Producer", Form.Text, "XMP-pdf:Producer"),
        new("CreationDate", "CreateDate", Form.Date, "XMP-xmp:CreateDate"),
        new("ModDate", "ModifyDate", Form.Date, "XMP-xmp:ModifyDate"),
        new("Trapped", "Trapped", Form.Name, "XMP-pdf:Trapped"),
    ];

    private const string Subjects = "XMP-dc:Subject", Author = "Author", Title = "Title";

    // ───────── Reading ─────────

    /// <summary>What the file holds, as far as a change needs it.</summary>
    private sealed record Document(PdfRevision Pdf, RawDictionary Catalog, RawDictionary Info, PdfRef? InfoAt, PdfRef? PacketAt, byte[]? Packet)
    {
        /// <summary>Why Filee doesn't change it, or null.</summary>
        public string? Refusal { get; init; }

        public bool IsPdfA { get; init; }

        /// <summary>A kind of PDF that must have a title.</summary>
        public bool NeedsTitle { get; init; }
    }

    private static Document Open(CleanPlan plan)
    {
        var pdf = PdfRevision.Open(plan);
        if (pdf.IsEncrypted)
            throw new MetadataRefusedException("The PDF is encrypted.");
        var catalog = pdf.Get(pdf.Root)?.Value is { IsDictionary: true } root ? root.AsDictionary() : throw new MetadataRefusedException("The PDF's catalog can't be read.");
        var refusal = catalog.HasDoubles ? "The PDF's catalog says something twice." : null;

        // An information that isn't there, as some programs point at, is an empty one, in a new place.
        var infoAt = pdf.Trailer["Info"]?.AsReference();
        var info = pdf.Resolved(pdf.Trailer["Info"]) is { IsDictionary: true } there ? there.AsDictionary() : null;
        if (info is null)
            infoAt = null;
        if (info is { HasDoubles: true })
            refusal ??= "The PDF's document information says something twice.";
        if (infoAt == pdf.Root)
            refusal ??= "The PDF's document information is its catalog.";

        var packetAt = catalog["Metadata"]?.AsReference();
        byte[]? packet = null;
        if (packetAt is { } at && pdf.Get(at) is { Data: { } data } stream)
        {
            try
            {
                packet = pdf.Decoded(stream.Value.AsDictionary(), data);
            }
            catch (MetadataRefusedException ex)
            {
                refusal ??= ex.Message;
            }
        }
        if (packetAt is not null && (packetAt == pdf.Root || packetAt == infoAt))
            refusal ??= "The PDF's metadata is another part of it.";

        int? partOfA = null;
        var needsTitle = info?["GTS_PDFXVersion"] is not null;
        try
        {
            if (packet is not null && XmpPlaces.Load(packet, plan) is { Root: { } top })
            {
                foreach (var (name, value) in top.DescendantsAndSelf().SelectMany(e => e.Attributes().Select(a => (a.Name, a.Value)).Prepend((e.Name, e.Value))))
                {
                    if (name.NamespaceName == PdfA && name.LocalName == "part")
                        partOfA = int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var part) ? part : 0;
                    needsTitle |= name.NamespaceName is PdfUa or PdfX;
                }
            }
        }
        catch (MetadataRefusedException ex)
        {
            refusal ??= ex.Message;
        }
        if (partOfA is not null and not (1 or 2 or 3))
            refusal ??= "A PDF/A-4 has no document information.";
        if (IsSigned(pdf, catalog, plan))
            refusal ??= "The PDF is signed: a change would show as one made after signing.";
        return new Document(pdf, catalog, info ?? new RawDictionary([]), infoAt, packet is null ? null : packetAt, packet) { Refusal = refusal, IsPdfA = partOfA is not null, NeedsTitle = needsTitle };
    }

    private static bool IsSigned(PdfRevision pdf, RawDictionary catalog, CleanPlan plan)
    {
        if (catalog["Perms"] is not null || pdf.Resolved(catalog["AcroForm"]) is { IsDictionary: true } form && pdf.Resolved(form.AsDictionary()["SigFlags"])?.AsInteger() is { } flags && (flags & 1) != 0)
            return true;
        // A signature is never in an object stream: what it signs is the file but for its own bytes. An attached PDF
        // that is signed counts too, as nobody can tell them apart here.
        const int step = 1024 * 1024;
        var range = "/ByteRange"u8;
        var buffer = new byte[step + range.Length];
        for (long at = 0; at < plan.File.Length; at += step)
        {
            plan.Check();
            var block = buffer.AsSpan(0, (int)Math.Min(buffer.Length, plan.File.Length - at));
            plan.Fill(at, block);
            if (block.IndexOf(range) >= 0)
                return true;
        }
        return false;
    }

    public static OwnFields Read(CleanPlan plan) => Read(plan, Open(plan));

    private static OwnFields Read(CleanPlan plan, Document document)
    {
        var fields = new FieldList { Editable = document.Refusal is null };
        Kind(fields);
        var start = plan.Read(0, Math.Min(1024, plan.File.Length));
        void Fact(string tag, string? value) => fields.Add("PDF", "PDF", tag, value);
        if (start is [_, _, _, _, _, >= (byte)'0' and <= (byte)'9' and var major, (byte)'.', >= (byte)'0' and <= (byte)'9' and var minor, ..])
            Fact("PDFVersion", $"{(char)major}.{(char)minor}");
        Fact("Linearized", start.AsSpan().IndexOf("/Linearized"u8) >= 0 ? "Yes" : "No");
        if (document.Pdf.Resolved(document.Catalog["Pages"]) is { IsDictionary: true } pages)
            Fact("PageCount", document.Pdf.Resolved(pages.AsDictionary()["Count"])?.AsInteger()?.ToString(CultureInfo.InvariantCulture));
        foreach (var entry in document.Info.Entries)
        {
            plan.Check();
            Add(fields, entry.Name, document.Pdf.Resolved(entry.Value));
        }
        if (document.Packet is { } packet)
        {
            try
            {
                XmpFields.Read(packet, fields, plan);
            }
            catch (MetadataRefusedException)
            {
                plan.Check();
            }
        }
        return new OwnFields(fields.Fields, document.Refusal is null);
    }

    private static void Kind(FieldList fields)
    {
        fields.Add("File", "File", "FileType", "PDF");
        fields.Add("File", "File", "FileTypeExtension", "pdf");
        fields.Add("File", "File", "MIMEType", "application/pdf");
    }

    private static void Add(FieldList fields, string name, RawValue? value)
    {
        var known = Array.Find(Entries, e => e.Entry == name);
        var text = TextOf(known, value);
        if (string.IsNullOrEmpty(text))
            return;
        if (known is not null)
            fields.Add("PDF", "PDF", known.Tag, Shown(known, text), canWrite: true);
        // An entry of a program's own, by its key; a date or a key in other letters ExifTool would print another way.
        else if (name.Length > 1 && char.IsAsciiLetter(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') && !text.StartsWith("D:", StringComparison.Ordinal))
            fields.Add("PDF", "PDF", XmpNames.Capital(name), text);
    }

    /// <summary>
    /// The fields of a PDF only PdfPig opens (encrypted, without a password to open it, or with a damaged table), to be
    /// shown. Throws <see cref="IOException"/> when it can't either.
    /// </summary>
    public static OwnFields ReadLocked(string path, CancellationToken cancellationToken)
    {
        try
        {
            PdfPreflight.Check(path, cancellationToken, forPdfPig: true);
            using var pdf = PdfDocumentReader.Open(path);
            var fields = new FieldList();
            Kind(fields);
            void Entry(string name, string? text) => Add(fields, name, string.IsNullOrEmpty(text) ? null : new RawValue(Encoded(text)));
            fields.Add("PDF", "PDF", "PDFVersion", pdf.Version.ToString("0.0", CultureInfo.InvariantCulture));
            fields.Add("PDF", "PDF", "PageCount", pdf.NumberOfPages.ToString(CultureInfo.InvariantCulture));
            var info = pdf.Information;
            Entry("Title", info.Title);
            Entry("Author", info.Author);
            Entry("Subject", info.Subject);
            Entry("Keywords", info.Keywords);
            Entry("Creator", info.Creator);
            Entry("Producer", info.Producer);
            Entry("CreationDate", info.CreationDate);
            Entry("ModDate", info.ModifiedDate);
            if (pdf.TryGetXmpMetadata(out var packet))
            {
                try
                {
                    XmpFields.Read(packet.GetXmlBytes().ToArray(), fields, new CleanPlan(default, RemovalMode.Location, cancellationToken));
                }
                catch (MetadataRefusedException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
            return new OwnFields(fields.Fields, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException and not IOException)
        {
            throw new MetadataRefusedException(ex.Message);
        }
    }

    // ───────── Values ─────────

    private static string? TextOf(Known? entry, RawValue? value) => entry?.Form == Form.Name ? value?.AsName() : value?.AsString() is { } bytes ? TextOf(bytes) : null;

    /// <summary>A text string (ISO 32000-2 7.9.2.2) without what only says its language.</summary>
    private static string TextOf(byte[] bytes)
    {
        var text = bytes is [0xFE, 0xFF, ..] ? Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2)
            : bytes is [0xFF, 0xFE, ..] ? Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2)
            : bytes is [0xEF, 0xBB, 0xBF, ..] ? Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3)
            : PdfMergeStructure.DocText(Encoding.Latin1.GetString(bytes));
        for (var from = text.IndexOf('\u001B'); from >= 0 && text.IndexOf('\u001B', from + 1) is > 0 and var to; from = text.IndexOf('\u001B'))
            text = text.Remove(from, to - from + 1);
        return text;
    }

    /// <summary>The string for the file: plain letters as they are, anything else in UTF-16.</summary>
    private static byte[] Encoded(string text)
    {
        if (!text.All(c => c is >= ' ' and <= '~'))
            return Encoding.ASCII.GetBytes($"<FEFF{Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text))}>");
        var literal = new StringBuilder("(");
        foreach (var c in text)
            literal.Append(c is '(' or ')' or '\\' ? "\\" : "").Append(c);
        return Encoding.ASCII.GetBytes(literal.Append(')').ToString());
    }

    /// <summary>The text of an entry as the window shows it.</summary>
    private static IReadOnlyList<string> Shown(Known entry, string text) => entry.Form switch
    {
        Form.Date => [DateOf(text)],
        Form.Keywords => Words(text),
        _ => [text],
    };

    /// <summary>
    /// The keywords in the one text a PDF has for them, as ExifTool tells them apart: by commas or semicolons, whichever
    /// are more, otherwise by blanks.
    /// </summary>
    private static List<string> Words(string text)
    {
        var (commas, semicolons) = (text.Count(c => c == ','), text.Count(c => c == ';'));
        if (commas + semicolons == 0)
            return [.. text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];
        return [.. text.Split(commas > semicolons ? ',' : ';').Select((word, i) => i == 0 ? word : word.TrimStart()).Where(word => word.Length > 0)];
    }

    /// <summary>"2026:08:12 18:42:10+09:00" of "D:20260812184210+09'00'"; the text itself when it is no date.</summary>
    private static string DateOf(string text)
    {
        const string rest = "00000101000000";
        var date = text.StartsWith("D:", StringComparison.Ordinal) ? text[2..] : text;
        if (date.Length < rest.Length)
            date += rest[date.Length..];
        if (!date.Take(rest.Length).All(char.IsAsciiDigit))
            return text;
        var zone = date[rest.Length..].Trim();
        var offset = zone.StartsWith('Z') || zone.StartsWith('z') ? "Z"
            : zone is [('+' or '-') and var sign, >= '0' and <= '9' and var h, >= '0' and <= '9' and var l, ..]
                ? $"{sign}{h}{l}:{(zone.Length >= 6 && zone[4..6].All(char.IsAsciiDigit) ? zone[4..6] : "00")}" : "";
        return $"{date[..4]}:{date[4..6]}:{date[6..8]} {date[8..10]}:{date[10..12]}:{date[12..14]}{offset}";
    }

    /// <summary>The text for the file of what the window or a preset gives, or null when the entry can't hold it.</summary>
    private static string? Raw(Known entry, IReadOnlyList<string> items)
    {
        switch (entry.Form)
        {
            case Form.Keywords:
                return items.Count == 0 || items.Any(i => i.Length == 0) ? null : string.Join(", ", items);
            case Form.Name:
                return items is ["True" or "False" or "Unknown"] ? items[0] : null;
            case Form.Date:
                // To the second, or it would read back as another.
                if (items is not [var date] || MetadataDates.ToIso(date) is not { Length: >= 19 } iso || iso.Contains('.'))
                    return null;
                var zone = iso[19..];
                return $"D:{iso[..4]}{iso[5..7]}{iso[8..10]}{iso[11..13]}{iso[14..16]}{iso[17..19]}{(zone.Length == 6 ? $"{zone[..3]}'{zone[4..]}'" : zone)}";
            default:
                return items is [var text] ? text : null;
        }
    }

    // ───────── Changing ─────────

    /// <summary>What a save does to the file.</summary>
    private sealed class Asked
    {
        /// <summary>Entries of the information by their key, as text; none for one taken out.</summary>
        public Dictionary<Known, string?> Info { get; } = [];

        public Dictionary<string, IReadOnlyList<string>?> Xmp { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>What each field reads as in the copy; none for one taken out.</summary>
        public Dictionary<string, IReadOnlyList<string>?> Expected { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static Asked Sort(Document document, OwnFields fields, MetadataEdits edits)
    {
        var there = fields.Fields.ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase);
        // Set after Remove, as with ExifTool: a field in both is set.
        var changes = new Dictionary<string, IReadOnlyList<string>?>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in edits.Remove)
            changes[key] = null;
        foreach (var (key, items) in edits.Set)
            changes[key] = items.Count > 0 ? items : null;

        var asked = new Asked();
        foreach (var (key, items) in changes)
        {
            var entry = Array.Find(Entries, e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
            // Taken out with everything, a field is written as one that wasn't there.
            if (there.TryGetValue(key, out var field) ? !field.Editable : entry is null && XmpFields.Known(key) is not { Form.Raw: not null })
                throw new MetadataRefusedException($"Filee can't change {key} in this file. ExifTool may.");
            if (entry is not null)
                asked.Info[entry] = items is null ? null : Raw(entry, items) ?? throw Unfit(key, items);
            else
                asked.Xmp[field?.Key ?? key] = items;
        }

        var hasPacket = document.Packet is not null && (!edits.RemoveAll || document.IsPdfA);
        // The packet to be made says all the information does.
        if (!hasPacket && asked.Xmp.Values.Any(items => items is not null))
        {
            foreach (var entry in Entries.Where(e => !edits.RemoveAll && !asked.Info.ContainsKey(e) && !asked.Xmp.ContainsKey(e.Twin)))
            {
                if (TextOf(entry, document.Pdf.Resolved(document.Info[entry.Entry])) is { Length: > 0 } kept && XmpFields.Shown(entry.Twin, Twin(entry, kept)) is not null)
                    asked.Xmp[entry.Twin] = Twin(entry, kept);
            }
            hasPacket = true;
        }
        foreach (var entry in Entries)
        {
            var (inInfo, inXmp) = (asked.Info.TryGetValue(entry, out var text), asked.Xmp.TryGetValue(entry.Twin, out var items));
            if (inInfo && inXmp)
            {
                if (document.IsPdfA && (text is null || items is null ? text is not null || items is not null : !Twin(entry, text).SequenceEqual(items)))
                    throw new MetadataRefusedException($"{entry.Key} and {entry.Twin} must be the same in a PDF/A.");
            }
            else if (inInfo && hasPacket)
            {
                asked.Xmp[entry.Twin] = text is null ? null : Twin(entry, text);
            }
            else if (inXmp && !(items is not null && TextOf(entry, document.Pdf.Resolved(document.Info[entry.Entry])) is { } now && Twin(entry, now).SequenceEqual(items)))
            {
                asked.Info[entry] = items is null ? null : FromTwin(entry, items, document.IsPdfA) ?? throw Unfit(entry.Twin, items);
            }
        }
        // The same words a third time, as many programs keep them.
        if (hasPacket && Array.Find(Entries, e => e.Form == Form.Keywords)! is var keywords && asked.Info.TryGetValue(keywords, out var words) && !asked.Xmp.ContainsKey(Subjects)
            && there.TryGetValue(Subjects, out var subjects) && there.TryGetValue(keywords.Key, out var before) && subjects.Items.Order().SequenceEqual(before.Items.Order()))
            asked.Xmp[Subjects] = words is null ? null : Words(words);
        if (document.NeedsTitle && (edits.RemoveAll && asked.Info.All(e => e.Key.Entry != Title || e.Value is null) || asked.Info.Any(e => e.Key.Entry == Title && e.Value is null)))
            throw new MetadataRefusedException("This kind of PDF must have a title.");

        foreach (var (entry, text) in asked.Info)
        {
            if (text is not null && Encoded(text).Length > MaxString)
                throw new MetadataRefusedException($"{entry.Key} is longer than a PDF holds.");
            asked.Expected[entry.Key] = string.IsNullOrEmpty(text) ? null : Shown(entry, text);
        }
        foreach (var (key, items) in asked.Xmp)
        {
            // What only follows can be locked too: then the two can't be kept the same.
            if (there.TryGetValue(key, out var field) && !field.Editable && !edits.RemoveAll)
                throw new MetadataRefusedException($"Filee can't change {key} in this file. ExifTool may.");
            asked.Expected[key] = items is null ? null : XmpFields.Shown(key, items) ?? throw Unfit(key, items);
        }
        return asked;

        static MetadataRefusedException Unfit(string key, IReadOnlyList<string> items) => new($"{key} can't be “{string.Join(", ", items)}”.");
    }

    /// <summary>What the XMP property shows for an entry of that text.</summary>
    private static string[] Twin(Known entry, string text) => [entry.Form == Form.Date ? DateOf(text) : text];

    /// <summary>The entry's text for a property given <paramref name="items"/>, or null when it can't say that.</summary>
    private static string? FromTwin(Known entry, IReadOnlyList<string> items, bool isPdfA)
    {
        // Several authors are one text in the information; in a PDF/A the two must be the same.
        if (entry.Entry == Author && items.Count > 1)
            return isPdfA ? null : string.Join("; ", items);
        return entry.Form == Form.Keywords ? items is [var words] ? words : null : Raw(entry, items);
    }

    /// <summary>Writes the file with <paramref name="edits"/> to <paramref name="output"/>.</summary>
    public static void Write(Stream file, Stream output, MetadataEdits edits, CancellationToken cancellationToken, IProgress<double>? progress = null)
    {
        var plan = Planned(file, cancellationToken);
        var document = Changeable(plan);
        var asked = Sort(document, Read(plan, document), edits);
        var objects = new List<(PdfRef Id, byte[] Body)>();
        var pdf = document.Pdf;

        var info = new RawDictionary(edits.RemoveAll ? [] : document.Info.Entries.Where(e => !edits.RemoveLocation || !PlaceNames.IsPlace(XmpNames.Capital(e.Name))));
        foreach (var (entry, text) in asked.Info)
            info.Set(entry.Entry, string.IsNullOrEmpty(text) ? null : entry.Form == Form.Name ? RawValue.Of("/" + text) : new RawValue(Encoded(text)));
        var infoAt = document.InfoAt;
        if (!info.Entries.SequenceEqual(document.Info.Entries))
        {
            infoAt ??= pdf.NewObject();
            objects.Add((infoAt.Value, info.ToBytes()));
        }

        var packet = document.Packet;
        if (edits.RemoveAll)
            packet = document.IsPdfA ? XmpFields.KeepOnly(packet!, PdfA, plan) : null;
        else if (edits.RemoveLocation && packet is not null)
            XmpPlaces.Remove(packet = [.. packet], plan);
        if (asked.Xmp.Count > 0)
            packet = XmpFields.Change(packet, [.. asked.Xmp.Select(e => new XmpChange(e.Key, e.Value))], plan, XmpFields.MaxPacket);
        var catalog = new RawDictionary(document.Catalog.Entries);
        if (packet is null)
        {
            catalog.Set("Metadata", null);
        }
        else if (document.Packet is null || !packet.AsSpan().SequenceEqual(document.Packet))
        {
            var packetAt = document.PacketAt ?? pdf.NewObject([.. objects.Select(o => o.Id)]);
            objects.Add((packetAt, [.. Encoding.ASCII.GetBytes($"<</Type/Metadata/Subtype/XML/Length {packet.Length}>>\nstream\n"), .. packet, .. "\nendstream"u8]));
            if (document.PacketAt is null)
                catalog.Set("Metadata", RawValue.Of(packetAt.ToString()));
        }
        if (!catalog.Entries.SequenceEqual(document.Catalog.Entries))
            objects.Add((pdf.Root, catalog.ToBytes()));

        plan.Keep(0, plan.File.Length);
        if (objects.Count > 0)
            plan.Put(pdf.Update(objects, infoAt));
        plan.WriteTo(output, progress);
    }

    /// <summary>Reads the copy again and refuses it when it isn't the file with the changes asked for, and nothing else.</summary>
    public static void Check(Stream file, Stream copy, MetadataEdits edits, CancellationToken cancellationToken)
    {
        var (plan, copyPlan) = (Planned(file, cancellationToken), Planned(copy, cancellationToken));
        var document = Changeable(plan);
        var fields = Read(plan, document);
        var before = fields.Fields;
        var asked = Sort(document, fields, edits);
        var after = Read(copyPlan).Fields.ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, items) in asked.Expected)
        {
            if (items is null ? after.ContainsKey(key) : !after.TryGetValue(key, out var field) || !field.Items.SequenceEqual(items))
                throw new MetadataRefusedException($"{key} wouldn't be as asked.");
        }
        // Without its own text a property is gone in every language.
        bool IsAsked(string key) => asked.Expected.ContainsKey(key)
            || key.StartsWith("XMP-", StringComparison.Ordinal) && asked.Expected.Any(e => e.Value is null && key.StartsWith(e.Key + "-", StringComparison.OrdinalIgnoreCase));
        bool IsGone(MetadataField field) => field.Family is "XMP" or "PDF"
            && (edits.RemoveLocation && (PlaceNames.IsPlace(field.Tag) || field.Group == "XMP-geo" || field.Tag.Contains("geolocation", StringComparison.OrdinalIgnoreCase))
            || edits.RemoveAll && field.Group != "XMP-pdfaid" && field.Key is not ("PDF:PDFVersion" or "PDF:Linearized" or "PDF:PageCount"));
        var was = before.Where(f => !IsAsked(f.Key) && !IsGone(f)).ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase);
        var other = was.Values.Where(f => !after.TryGetValue(f.Key, out var now) || !now.Items.SequenceEqual(f.Items)).Select(f => f.Key)
            .Concat(after.Keys.Where(key => !was.ContainsKey(key) && !IsAsked(key))).FirstOrDefault();
        if (other is not null)
            throw new MetadataRefusedException($"{other} would change too.");

        // All there was is there, byte for byte: a file written over meanwhile too shows here.
        plan.Picture(0, plan.File.Length);
        copyPlan.Picture(0, Math.Min(plan.File.Length, copyPlan.File.Length));
        if (!plan.SamePictureAs(copyPlan))
            throw new MetadataRefusedException("Something else in the file would change.");
    }

    public static CleanPlan Planned(Stream file, CancellationToken cancellationToken) => new(ByteWindow.Whole(file), RemovalMode.Location, cancellationToken);

    private static Document Changeable(CleanPlan plan)
    {
        var document = Open(plan);
        return document.Refusal is { } refusal ? throw new MetadataRefusedException(refusal) : document;
    }
}
