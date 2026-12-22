// Reads the fields of IPTC (IIM 4.2) and of the Photoshop resources it is kept in, and changes single ones, under the
// names ExifTool gives them. IPTC names its character set or doesn't: then it is read as Latin-1's superset of Windows,
// as most programs wrote it. Text that needs more letters turns the whole block into UTF-8, its other texts written
// again, so none is garbled. The other resources stay byte for byte, and the digest Photoshop keeps of the IPTC is made
// again where it was right.

using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Filee.Engines.Metadata;

/// <summary>An IPTC field ("Keywords") given a value (an entry each for a list), or, with none, taken out.</summary>
internal sealed record IptcChange(string Tag, IReadOnlyList<string>? Items);

internal static class IptcFields
{
    private const byte Marker = 0x1C, Envelope = 1, Application = 2, CharacterSet = 90;

    private const ushort Iptc = 0x0404, Exif = 0x0422, Xmp = 0x0424, Digest = 0x0425;

    /// <summary>The longest text a dataset holds in its usual form.</summary>
    private const int MaxText = 32767;

    private static ReadOnlySpan<byte> Utf8Mark => [0x1B, (byte)'%', (byte)'G'];

    /// <summary>How a dataset is printed and written: its text as it is, or a date, a time, words for a number.</summary>
    private sealed record Form(Func<string, string?> Shown, Func<string, string?> Raw);

    private static readonly Form Plain = new(text => text, text => text);

    /// <summary>"20260812", printed as "2026:08:12".</summary>
    private static readonly Form Day = new(raw => raw.Length == 8 && raw.All(char.IsAsciiDigit) ? $"{raw[..4]}:{raw[4..6]}:{raw[6..]}" : null,
        text => MetadataDates.Day(text)?.Replace(":", "", StringComparison.Ordinal));

    /// <summary>"184210+0900", printed as "18:42:10+09:00".</summary>
    private static readonly Form Time = new(
        raw => raw.Length == 11 && raw[6] is '+' or '-' && raw.Where((_, i) => i != 6).All(char.IsAsciiDigit)
            ? $"{raw[..2]}:{raw[2..4]}:{raw[4..6]}{raw[6..9]}:{raw[9..]}" : null,
        text => text.Length == 14 && DateTime.TryParseExact(text[..8], "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) && MetadataDates.IsOffset(text[8..])
            ? text.Replace(":", "", StringComparison.Ordinal) : null);

    private static readonly Form Urgency = new(raw => raw is [var digit] && char.IsAsciiDigit(digit) ? ExifNames.Urgency.Print(ExifValue.Numbers(ExifValue.Long, true, digit - '0'))?.Text : null,
        text => ExifNames.Urgency.Parse(text, true)?.Whole() is [var number] ? number.ToString(CultureInfo.InvariantCulture) : null);

    private sealed record Name(byte Dataset, string Tag, Form Form, bool IsList = false);

    /// <summary>The application record's datasets that hold text.</summary>
    private static readonly Name[] Names =
    [
        new(3, "ObjectTypeReference", Plain),
        new(4, "ObjectAttributeReference", Plain, IsList: true),
        new(5, "ObjectName", Plain),
        new(7, "EditStatus", Plain),
        new(10, "Urgency", Urgency),
        new(12, "SubjectReference", Plain, IsList: true),
        new(15, "Category", Plain),
        new(20, "SupplementalCategories", Plain, IsList: true),
        new(22, "FixtureIdentifier", Plain),
        new(25, "Keywords", Plain, IsList: true),
        new(26, "ContentLocationCode", Plain, IsList: true),
        new(27, "ContentLocationName", Plain, IsList: true),
        new(30, "ReleaseDate", Day),
        new(35, "ReleaseTime", Time),
        new(37, "ExpirationDate", Day),
        new(38, "ExpirationTime", Time),
        new(40, "SpecialInstructions", Plain),
        new(55, "DateCreated", Day),
        new(60, "TimeCreated", Time),
        new(62, "DigitalCreationDate", Day),
        new(63, "DigitalCreationTime", Time),
        new(65, "OriginatingProgram", Plain),
        new(70, "ProgramVersion", Plain),
        new(80, "By-line", Plain, IsList: true),
        new(85, "By-lineTitle", Plain, IsList: true),
        new(90, "City", Plain),
        new(92, "Sub-location", Plain),
        new(95, "Province-State", Plain),
        new(100, "Country-PrimaryLocationCode", Plain),
        new(101, "Country-PrimaryLocationName", Plain),
        new(103, "OriginalTransmissionReference", Plain),
        new(105, "Headline", Plain),
        new(110, "Credit", Plain),
        new(115, "Source", Plain),
        new(116, "CopyrightNotice", Plain),
        new(118, "Contact", Plain, IsList: true),
        new(120, "Caption-Abstract", Plain),
        new(121, "LocalCaption", Plain),
        new(122, "Writer-Editor", Plain, IsList: true),
        new(135, "LanguageIdentifier", Plain),
    ];

    private readonly record struct Dataset(byte Record, byte Number, byte[] Data);

    private sealed class SameData : IEqualityComparer<Dataset>
    {
        public bool Equals(Dataset x, Dataset y) => (x.Record, x.Number) == (y.Record, y.Number) && x.Data.AsSpan().SequenceEqual(y.Data);

        public int GetHashCode(Dataset dataset) => HashCode.Combine(dataset.Record, dataset.Number, dataset.Data.Length);
    }

    // ───────── Reading ─────────

    /// <summary>Adds the fields of the IPTC in <paramref name="block"/>. Refuses a block it can't read to its end.</summary>
    public static void Read(byte[] block, FieldList fields)
    {
        var datasets = Datasets(block);
        var isUtf8 = IsUtf8(datasets);
        if (datasets.Find(d => d is { Record: Envelope, Number: CharacterSet }) is { Data: { } set })
            fields.Add("IPTC", "IPTC", "CodedCharacterSet", set.AsSpan().SequenceEqual(Utf8Mark) ? "UTF8" : null);
        if (datasets.Find(d => d is { Record: Application, Number: 0 }) is { Data: { Length: 2 } version })
            fields.Add("IPTC", "IPTC", "ApplicationRecordVersion", BinaryPrimitives.ReadUInt16BigEndian(version).ToString(CultureInfo.InvariantCulture));
        foreach (var group in datasets.Where(d => d.Record == Application).GroupBy(d => d.Number))
        {
            if (Array.Find(Names, n => n.Dataset == group.Key) is not { } name)
                continue;
            var items = group.Select(d => TextOf(d.Data, isUtf8) is { } text ? name.Form.Shown(text) : null).OfType<string>().ToList();
            // One that can't be read: the field would show less than there is.
            if (items.Count == group.Count())
                fields.Add("IPTC", "IPTC", name.Tag, items, canWrite: name.IsList || items.Count == 1);
        }
    }

    /// <summary>Adds what the Photoshop resources in <paramref name="block"/> hold.</summary>
    /// <param name="inside">Reads a block of XMP or EXIF in them, by its number in a TIFF.</param>
    public static void ReadResources(byte[] block, FieldList fields, Action<ushort, byte[]> inside)
    {
        foreach (var resource in Resources(block))
        {
            switch (resource.Id)
            {
                case Iptc:
                    fields.Add("File", "File", "CurrentIPTCDigest", Convert.ToHexStringLower(MD5.HashData(resource.Data)));
                    Read(resource.Data, fields);
                    break;
                case Digest when resource.Data.Length == MD5.HashSizeInBytes:
                    fields.Add("Photoshop", "Photoshop", "IPTCDigest", Convert.ToHexStringLower(resource.Data));
                    break;
                case Xmp:
                    inside(ExifNames.Xmp, resource.Data);
                    break;
                case Exif:
                    inside(ExifNames.ExifPointer, resource.Data);
                    break;
            }
        }
    }

    private static bool IsUtf8(List<Dataset> datasets) => datasets.Exists(d => d is { Record: Envelope, Number: CharacterSet } && d.Data.AsSpan().SequenceEqual(Utf8Mark));

    private static string? TextOf(byte[] data, bool isUtf8)
    {
        try
        {
            var text = (isUtf8 ? new UTF8Encoding(false, throwOnInvalidBytes: true) : CodePagesEncodingProvider.Instance.GetEncoding(1252)!).GetString(data).TrimEnd('\0');
            return text.Contains('\0') ? null : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static List<Dataset> Datasets(byte[] block)
    {
        const int most = 100_000;
        var datasets = new List<Dataset>();
        var at = 0;
        while (at < block.Length && block[at] == Marker)
        {
            if (block.Length - at < 5 || datasets.Count >= most)
                throw Unreadable();
            long length = BinaryPrimitives.ReadUInt16BigEndian(block.AsSpan(at + 3));
            var header = 5;
            if (length > MaxText)
            {
                // An extended dataset: the length of the length, then the length.
                var digits = (int)(length & MaxText);
                if (digits is 0 or > 4 || block.Length - at < 5 + digits)
                    throw Unreadable();
                length = 0;
                foreach (var digit in block.AsSpan(at + 5, digits))
                    length = length << 8 | digit;
                header += digits;
            }
            if (length > block.Length - at - header)
                throw Unreadable();
            datasets.Add(new Dataset(block[at + 1], block[at + 2], block.AsSpan(at + header, (int)length).ToArray()));
            at += header + (int)length;
        }
        // Only padding may follow.
        if (block.AsSpan(at).ContainsAnyExcept((byte)0))
            throw Unreadable();
        return datasets;
    }

    private readonly record struct Resource(ushort Id, FileRange Whole, byte[] Data);

    private static List<Resource> Resources(byte[] block)
    {
        var resources = new List<Resource>();
        for (var at = 0; at < block.Length;)
        {
            var rest = block.AsSpan(at);
            if (rest.Length < 12 || !IptcPlaces.IsResource(rest))
            {
                if (rest.ContainsAnyExcept((byte)0))
                    throw Unreadable();
                break;
            }
            // A name with its length in front, the two together padded to an even size.
            var start = 6 + ((1 + rest[6] + 1) & ~1) + 4;
            if (start > rest.Length)
                throw Unreadable();
            long size = BinaryPrimitives.ReadUInt32BigEndian(rest[(start - 4)..]);
            if (size > rest.Length - start)
                throw Unreadable();
            var whole = Math.Min(rest.Length, start + size + (size & 1));
            resources.Add(new Resource(BinaryPrimitives.ReadUInt16BigEndian(rest[4..]), new FileRange(at, whole), rest.Slice(start, (int)size).ToArray()));
            at += (int)whole;
        }
        return resources;
    }

    // ───────── Changing ─────────

    private static Name? Find(string tag) => Array.Find(Names, n => n.Tag.Equals(tag, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// What the field shows once <paramref name="items"/> are written, or null when it can't hold them or Filee doesn't
    /// know it.
    /// </summary>
    public static IReadOnlyList<string>? Shown(string tag, IReadOnlyList<string> items)
    {
        if (Find(tag) is not { } name || items.Count > 1 && !name.IsList)
            return null;
        var shown = items.Where(i => !i.Contains('\0')).Select(name.Form.Raw).OfType<string>().Select(name.Form.Shown).OfType<string>().ToList();
        return shown.Count == items.Count ? shown : null;
    }

    public static bool Knows(string tag) => Find(tag) is not null;

    /// <summary>
    /// The Photoshop resources with <paramref name="changes"/> in their IPTC; empty when nothing is left. An empty
    /// <paramref name="block"/> starts new ones.
    /// </summary>
    public static byte[] ChangeResources(byte[] block, IReadOnlyList<IptcChange> changes)
    {
        var resources = Resources(block);
        if (resources.Count(r => r.Id == Iptc) > 1)
            throw new MetadataRefusedException("The file has IPTC twice.");
        var before = resources.Find(r => r.Id == Iptc).Data;
        var after = Change(before ?? [], changes);
        if (before is null && after.Length == 0 || before is not null && Datasets(before).SequenceEqual(Datasets(after), new SameData()))
            return block;
        using var output = new MemoryStream();
        foreach (var resource in resources)
        {
            if (resource.Id == Iptc)
                Put(output, Iptc, after);
            else if (resource.Id == Digest && before is not null && resource.Data.AsSpan().SequenceEqual(MD5.HashData(before)))
                Put(output, Digest, after.Length == 0 ? [] : MD5.HashData(after));
            else
                output.Write(block, (int)resource.Whole.Start, (int)resource.Whole.Length);
            // The next one starts at an even place, also after one whose padding was missing.
            if (output.Length % 2 != 0)
                output.WriteByte(0);
        }
        if (before is null)
            Put(output, Iptc, after);
        var changed = output.ToArray();
        Compare(resources, Resources(changed));
        return changed;

        static void Put(MemoryStream output, ushort id, byte[] data)
        {
            if (data.Length == 0)
                return;
            Span<byte> header = stackalloc byte[12];
            "8BIM"u8.CopyTo(header);
            BinaryPrimitives.WriteUInt16BigEndian(header[4..], id);
            header[6..8].Clear();
            BinaryPrimitives.WriteInt32BigEndian(header[8..], data.Length);
            output.Write(header);
            output.Write(data);
            if (data.Length % 2 != 0)
                output.WriteByte(0);
        }
    }

    private static void Compare(List<Resource> before, List<Resource> after)
    {
        static IEnumerable<string> Others(List<Resource> resources) =>
            resources.Where(r => r.Id is not (Iptc or Digest)).Select(r => $"{r.Id}:{Convert.ToHexString(r.Data)}");
        if (!Others(before).SequenceEqual(Others(after)))
            throw new MetadataRefusedException("Another of Photoshop's resources would change.");
    }

    private static byte[] Change(byte[] block, IReadOnlyList<IptcChange> changes)
    {
        var datasets = Datasets(block);
        var isUtf8 = IsUtf8(datasets);
        var texts = changes.Where(c => c.Items is not null).SelectMany(c => c.Items!.Select(i => (Change: c, Raw: Find(c.Tag)?.Form.Raw(i)))).ToList();
        if (texts.Find(t => t.Raw is null) is { Change: { } unknown })
            throw new MetadataRefusedException($"IPTC:{unknown.Tag} can't be “{string.Join(", ", unknown.Items!)}”.");
        // Latin-1's own letters are the same in Windows' superset of it; anything else needs UTF-8.
        if (!isUtf8 && texts.Exists(t => t.Raw!.Any(c => c is > 'ÿ' or >= '\u0080' and < '\u00A0')))
        {
            for (var i = 0; i < datasets.Count; i++)
            {
                if (datasets[i] is { Record: Application } dataset && Array.Exists(Names, n => n.Dataset == dataset.Number))
                    datasets[i] = dataset with { Data = Encoding.UTF8.GetBytes(TextOf(dataset.Data, false) ?? throw Unreadable()) };
            }
            datasets.RemoveAll(d => d is { Record: Envelope, Number: CharacterSet });
            Insert(new Dataset(Envelope, CharacterSet, Utf8Mark.ToArray()));
            isUtf8 = true;
        }
        foreach (var change in changes)
        {
            var name = Find(change.Tag) ?? throw new MetadataRefusedException($"Filee doesn't know IPTC:{change.Tag}.");
            var at = datasets.FindIndex(d => d.Record == Application && d.Number == name.Dataset);
            datasets.RemoveAll(d => d.Record == Application && d.Number == name.Dataset);
            foreach (var (_, raw) in texts.Where(t => t.Change == change))
            {
                var data = isUtf8 ? Encoding.UTF8.GetBytes(raw!) : Encoding.Latin1.GetBytes(raw!);
                if (data.Length > MaxText)
                    throw new MetadataRefusedException($"IPTC:{name.Tag} can't be that long.");
                var dataset = new Dataset(Application, name.Dataset, data);
                // Where the old ones were, otherwise by its number.
                if (at >= 0)
                    datasets.Insert(at++, dataset);
                else
                    Insert(dataset);
            }
        }
        if (datasets.TrueForAll(d => d.Number == 0 || d is { Record: Envelope, Number: CharacterSet }))
            return [];
        // What the standard asks of each record.
        foreach (var record in new[] { Envelope, Application })
        {
            if (datasets.Exists(d => d.Record == record) && !datasets.Exists(d => d.Record == record && d.Number == 0))
                datasets.Insert(datasets.FindIndex(d => d.Record == record), new Dataset(record, 0, [0, 4]));
        }
        return Written(datasets);

        void Insert(Dataset dataset)
        {
            var after = datasets.FindIndex(d => (d.Record, d.Number).CompareTo((dataset.Record, dataset.Number)) > 0);
            datasets.Insert(after < 0 ? datasets.Count : after, dataset);
        }
    }

    private static byte[] Written(List<Dataset> datasets)
    {
        using var output = new MemoryStream();
        Span<byte> length = stackalloc byte[4];
        foreach (var (record, number, data) in datasets)
        {
            output.Write([Marker, record, number]);
            if (data.Length > MaxText)
            {
                output.Write([0x80, 4]);
                BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
                output.Write(length);
            }
            else
            {
                BinaryPrimitives.WriteUInt16BigEndian(length, (ushort)data.Length);
                output.Write(length[..2]);
            }
            output.Write(data);
        }
        return output.ToArray();
    }

    private static MetadataRefusedException Unreadable() => new("The file's IPTC can't be read.");
}
