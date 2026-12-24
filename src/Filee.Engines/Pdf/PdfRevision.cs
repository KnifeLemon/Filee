// A PDF's own cross-reference sections, read strictly, and an incremental update after them (ISO 32000-1 7.5.6): a few
// objects get a new version at the end of the file and every byte before it stays. PdfAMetadata does the same after
// PDFsharp's own output; this is for files of others, so nothing is assumed of them. Only the objects asked for are
// read, in windows, so a large PDF costs no more than a small one.
//
// Read: classic tables, cross-reference streams (PDF 1.5) and files with both (/XRefStm), along /Prev, newest first;
// objects of their own and in object streams. A file whose sections, offsets or object numbers don't add up is refused,
// not mended: an update that points back at them would be as broken, and a viewer that rebuilds the table on its own
// could pick another version. Encrypted files are refused by the caller (IsEncrypted): their strings can't be read here.
//
// The update has the form the file's newest section has, a table after a table and a stream after a stream, and its
// trailer keeps every entry of that one but the ones an update must give anew (/Size, /Prev, the second half of /ID).
//
// The file is hostile until read: what is held goes through CleanPlan's limits, values are split without recursion, and
// the sections, the levels and the object streams are counted.

using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Filee.Engines.Metadata;
using Filee.Engines.Pdf.PostScript;

namespace Filee.Engines.Pdf;

/// <summary>A reference to an object ("12 0 R").</summary>
internal readonly record struct PdfRef(int Number, int Generation)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Number} {Generation} R");
}

/// <summary>A PDF value as its bytes in the file: only what is asked of it is read.</summary>
internal readonly record struct RawValue(byte[] Bytes)
{
    private const int MaxDepth = 256;

    private static MetadataRefusedException Damaged() => new("An object of the PDF can't be read.");

    // ───────── Tokens ─────────

    public static bool IsSpace(byte b) => b is 0 or 9 or 10 or 12 or 13 or 32;

    private static bool IsRegular(byte b) => !IsSpace(b) && b is not ((byte)'(' or (byte)')' or (byte)'<' or (byte)'>' or (byte)'[' or (byte)']' or (byte)'{' or (byte)'}' or (byte)'/' or (byte)'%');

    /// <summary>After the white space and comments at <paramref name="at"/>.</summary>
    public static int Skip(ReadOnlySpan<byte> data, int at)
    {
        for (; at < data.Length; at++)
        {
            if (data[at] == '%')
            {
                while (at < data.Length && data[at] is not ((byte)'\n' or (byte)'\r'))
                    at++;
                at--;
            }
            else if (!IsSpace(data[at]))
            {
                break;
            }
        }
        return at;
    }

    /// <summary>After the token at <paramref name="at"/>; -1 when it goes on past the data.</summary>
    private static int AfterToken(ReadOnlySpan<byte> data, int at)
    {
        switch (data[at])
        {
            case (byte)'(':
                var open = 0;
                for (; at < data.Length; at++)
                {
                    if (data[at] == '\\')
                        at++;
                    else if (data[at] == '(')
                        open++;
                    else if (data[at] == ')' && --open == 0)
                        return at + 1;
                }
                return -1;
            case (byte)'<' or (byte)'>':
                if (at + 1 >= data.Length)
                    return -1;
                if (data[at + 1] == data[at])
                    return at + 2;
                if (data[at] == '>')
                    throw Damaged();
                var end = data[at..].IndexOf((byte)'>');
                return end < 0 ? -1 : at + end + 1;
            case (byte)'[' or (byte)']':
                return at + 1;
            case (byte)')' or (byte)'{' or (byte)'}':
                throw Damaged();
            default:
                for (at++; at < data.Length; at++)
                {
                    if (!IsRegular(data[at]))
                        return at;
                }
                return -1;
        }
    }

    /// <summary>
    /// Where the value at <paramref name="start"/> ends, a reference as one value; -1 when the data ends before that is
    /// sure.
    /// </summary>
    public static int EndOf(ReadOnlySpan<byte> data, int start)
    {
        // What each open bracket is closed with.
        var open = new Stack<byte>();
        var at = start;
        do
        {
            at = Skip(data, at);
            if (at >= data.Length)
                return -1;
            var first = data[at];
            var end = AfterToken(data, at);
            if (end < 0)
                return -1;
            if (first == '[' || first == '<' && end == at + 2 && data[at + 1] == '<')
            {
                open.Push(first == '[' ? (byte)']' : (byte)'>');
                if (open.Count > MaxDepth)
                    throw new MetadataRefusedException("The PDF nests its values too deep.");
            }
            else if (first is (byte)']' or (byte)'>')
            {
                if (open.Count == 0 || open.Pop() != first)
                    throw Damaged();
            }
            else if (open.Count == 0 && char.IsAsciiDigit((char)first) && Reference(data[at..]) is { } reference)
            {
                if (reference.Length < 0)
                    return -1;
                end = reference.Length > 0 ? at + reference.Length : end;
            }
            at = end;
        }
        while (open.Count > 0);
        return at;
    }

    /// <summary>
    /// The reference at the start of <paramref name="data"/>: its length, 0 for a mere number, -1 when the data ends too
    /// soon to tell.
    /// </summary>
    private static (int Length, PdfRef To)? Reference(ReadOnlySpan<byte> data)
    {
        if (!Utf8Parser.TryParse(data, out int number, out var at) || at == data.Length)
            return at == data.Length ? (-1, default) : null;
        var next = Skip(data, at);
        if (next == at || next >= data.Length)
            return next >= data.Length ? (-1, default) : (0, default);
        if (!char.IsAsciiDigit((char)data[next]))
            return (0, default);
        if (!Utf8Parser.TryParse(data[next..], out int generation, out var length))
            return (0, default);
        at = next + length;
        next = Skip(data, at);
        // One byte more, to know the R is a word of its own.
        if (next + 1 >= data.Length)
            return next < data.Length && data[next] != 'R' ? (0, default) : (-1, default);
        return next > at && data[next] == 'R' && !IsRegular(data[next + 1]) ? (next + 1, new PdfRef(number, generation)) : (0, default);
    }

    // ───────── What it is ─────────

    private bool Starts(string with) => Bytes.AsSpan().StartsWith(Encoding.ASCII.GetBytes(with));

    public bool IsDictionary => Starts("<<");
    public bool IsArray => Starts("[");
    public bool IsString => Starts("(") || Starts("<") && !IsDictionary;

    public PdfRef? AsReference() => Bytes.Length > 0 && char.IsAsciiDigit((char)Bytes[0]) && Reference([.. Bytes, (byte)' ']) is { Length: > 0, To: var to } ? to : null;

    public long? AsInteger() => long.TryParse(Encoding.ASCII.GetString(Bytes), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : null;

    public string? AsName() => Starts("/") ? NameOf(Bytes.AsSpan(1)) : null;

    /// <summary>A name's text, its #xx read.</summary>
    private static string NameOf(ReadOnlySpan<byte> raw)
    {
        var text = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '#' && i + 2 < raw.Length && byte.TryParse(raw.Slice(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
            {
                text.Append((char)code);
                i += 2;
            }
            else
            {
                text.Append((char)raw[i]);
            }
        }
        return text.ToString();
    }

    /// <summary>The bytes of a string, its escapes read; null for another value.</summary>
    public byte[]? AsString()
    {
        if (!IsString || Bytes.Length < 2)
            return null;
        var raw = Bytes.AsSpan(1, Bytes.Length - 2);
        var bytes = new List<byte>(raw.Length);
        if (Bytes[0] == '<')
        {
            var digits = Encoding.ASCII.GetString(raw).Where(c => !IsSpace((byte)c)).ToArray();
            if (!Array.TrueForAll(digits, char.IsAsciiHexDigit))
                throw Damaged();
            return Convert.FromHexString(digits.Length % 2 == 0 ? digits : [.. digits, '0']);
        }
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\r')
            {
                // A line's end is a line feed, however it is written.
                bytes.Add((byte)'\n');
                if (i + 1 < raw.Length && raw[i + 1] == '\n')
                    i++;
                continue;
            }
            if (raw[i] != '\\' || ++i >= raw.Length)
            {
                if (i < raw.Length)
                    bytes.Add(raw[i]);
                continue;
            }
            switch (raw[i])
            {
                case (byte)'n':
                    bytes.Add((byte)'\n');
                    break;
                case (byte)'r':
                    bytes.Add((byte)'\r');
                    break;
                case (byte)'t':
                    bytes.Add((byte)'\t');
                    break;
                case (byte)'b':
                    bytes.Add(8);
                    break;
                case (byte)'f':
                    bytes.Add(12);
                    break;
                case (byte)'\n':
                    break;
                case (byte)'\r':
                    if (i + 1 < raw.Length && raw[i + 1] == '\n')
                        i++;
                    break;
                case >= (byte)'0' and <= (byte)'7':
                    var code = 0;
                    for (var digits = 0; digits < 3 && i < raw.Length && raw[i] is >= (byte)'0' and <= (byte)'7'; digits++, i++)
                        code = code * 8 + raw[i] - '0';
                    i--;
                    bytes.Add((byte)code);
                    break;
                default:
                    bytes.Add(raw[i]);
                    break;
            }
        }
        return [.. bytes];
    }

    public List<RawValue> AsArray()
    {
        if (!IsArray)
            throw Damaged();
        var items = new List<RawValue>();
        for (var at = Skip(Bytes, 1); Bytes[at] != ']'; at = Skip(Bytes, at))
        {
            var end = EndOf(Bytes, at);
            if (end < 0)
                throw Damaged();
            items.Add(new RawValue(Bytes[at..end]));
            at = end;
        }
        return items;
    }

    public RawDictionary AsDictionary()
    {
        if (!IsDictionary)
            throw Damaged();
        var entries = new List<RawEntry>();
        for (var at = Skip(Bytes, 2); Bytes[at] != '>'; at = Skip(Bytes, at))
        {
            if (Bytes[at] != '/')
                throw Damaged();
            var name = AfterToken(Bytes, at);
            var start = Skip(Bytes, name);
            var end = EndOf(Bytes, start);
            if (end < 0)
                throw Damaged();
            entries.Add(new RawEntry(NameOf(Bytes.AsSpan(at + 1, name - at - 1)), Bytes[at..name], new RawValue(Bytes[start..end])));
            at = end;
        }
        return new RawDictionary(entries);
    }

    public static RawValue Of(string text) => new(Encoding.Latin1.GetBytes(text));
}

/// <param name="Name">The key's text, without its slash.</param>
/// <param name="Key">The key as the file writes it.</param>
internal sealed record RawEntry(string Name, byte[] Key, RawValue Value);

/// <summary>A dictionary's entries in their order, each as its bytes in the file.</summary>
internal sealed class RawDictionary(IEnumerable<RawEntry> entries)
{
    public List<RawEntry> Entries { get; } = [.. entries];

    public RawValue? this[string name] => Entries.Find(e => e.Name == name)?.Value;

    /// <summary>A key is there twice: readers don't agree which one counts.</summary>
    public bool HasDoubles => Entries.DistinctBy(e => e.Name).Count() != Entries.Count;

    /// <summary>Gives the entry a value, in its place or at the end; with none, takes it out.</summary>
    public void Set(string name, RawValue? value)
    {
        var at = Entries.FindIndex(e => e.Name == name);
        if (value is { } given)
        {
            var entry = new RawEntry(name, Encoding.ASCII.GetBytes("/" + name), given);
            if (at >= 0)
                Entries[at] = entry with { Key = Entries[at].Key };
            else
                Entries.Add(entry);
        }
        else if (at >= 0)
        {
            Entries.RemoveAt(at);
        }
    }

    public byte[] ToBytes()
    {
        using var bytes = new MemoryStream();
        bytes.Write("<<"u8);
        foreach (var entry in Entries)
        {
            bytes.Write(entry.Key);
            bytes.Write(" "u8);
            bytes.Write(entry.Value.Bytes);
            bytes.Write("\n"u8);
        }
        bytes.Write(">>"u8);
        return bytes.ToArray();
    }
}

/// <summary>An object: its value, and where its stream's data is.</summary>
internal sealed record RawObject(RawValue Value, FileRange? Data);

/// <summary>The newest state of a PDF, by its cross-reference sections.</summary>
internal sealed class PdfRevision
{
    /// <summary>Updates in one file at most; each is walked through for every object looked up.</summary>
    private const int MaxSections = 4096;

    private const int MaxSubsections = 1_000_000;

    /// <summary>One entry of a classic table.</summary>
    private const int EntryLength = 20;

    /// <summary>The highest object number (ISO 32000-1 annex C).</summary>
    private const int MaxNumber = 8_388_607;

    /// <summary>Where "startxref" is looked for: the end of the file, as viewers do.</summary>
    private const int Tail = 2048;

    /// <summary>A run of object numbers and where their entries are: in the file, or in the section's own rows.</summary>
    private readonly record struct Run(long First, long Count, long At);

    private sealed record Section(long At, RawDictionary Trailer, List<Run> Runs, byte[]? Rows, int[] Widths)
    {
        /// <summary>The stream a table of a file for old and new readers names, with what the old ones don't see.</summary>
        public Section? Beside { get; init; }
    }

    private enum EntryKind { Free, Placed, Packed }

    /// <param name="Where">Its place in the file, or the object stream it is in.</param>
    /// <param name="Which">Its generation, or its number in the object stream.</param>
    private readonly record struct Entry(EntryKind Kind, long Where, int Which);

    private readonly CleanPlan _plan;
    private readonly List<Section> _sections = [];
    private readonly Dictionary<long, (byte[] Data, List<(long Number, long At)> Objects)> _packed = [];

    private bool _unpacking;

    private PdfRevision(CleanPlan plan) => _plan = plan;

    /// <summary>The newest section's trailer.</summary>
    public RawDictionary Trailer => _sections[0].Trailer;

    public bool IsEncrypted => _sections.Exists(s => s.Trailer["Encrypt"] is not null);

    public PdfRef Root { get; private set; }

    private static MetadataRefusedException Refused(string why) => new(why);

    private static MetadataRefusedException BadTable() => Refused("The PDF's cross-reference table can't be read.");

    public static bool Is(ReadOnlySpan<byte> start) => start.StartsWith("%PDF-"u8);

    public static PdfRevision Open(CleanPlan plan)
    {
        var revision = new PdfRevision(plan);
        revision.ReadSections();
        revision.Root = revision.Trailer["Root"]?.AsReference() ?? throw BadTable();
        return revision;
    }

    // ───────── Sections ─────────

    private void ReadSections()
    {
        var length = _plan.File.Length;
        var tail = _plan.Read(Math.Max(0, length - Tail), Math.Min(Tail, length));
        var word = tail.AsSpan().LastIndexOf("startxref"u8);
        if (word < 0)
            throw BadTable();
        var at = RawValue.Skip(tail, word + 9);
        if (!Utf8Parser.TryParse(tail.AsSpan(at), out long start, out _))
            throw BadTable();
        var seen = new HashSet<long>();
        for (long? next = start; next is { } offset;)
        {
            _plan.Check();
            if (!seen.Add(offset) || _sections.Count >= MaxSections)
                throw BadTable();
            var section = ReadSection(offset);
            if (section.Trailer["XRefStm"] is { } beside)
                section = section with { Beside = beside.AsInteger() is { } there && seen.Add(there) && ReadSection(there) is { Rows: not null } stream ? stream : throw BadTable() };
            _sections.Add(section);
            next = section.Trailer["Prev"] is { } prev ? prev.AsInteger() ?? throw BadTable() : null;
        }
    }

    private Section ReadSection(long offset)
    {
        var start = Window(offset, 32);
        var at = RawValue.Skip(start, 0);
        return start.AsSpan(at).StartsWith("xref"u8) ? ReadTable(offset, offset + at + 4) : ReadStream(offset);
    }

    private Section ReadTable(long offset, long at)
    {
        var runs = new List<Run>();
        while (true)
        {
            _plan.Check();
            var line = Window(at, 64);
            var start = RawValue.Skip(line, 0);
            if (line.AsSpan(start).StartsWith("trailer"u8))
                return new Section(offset, ReadObjectValue(at + start + 7).Value.AsDictionary(), runs, null, []);
            if (!Utf8Parser.TryParse(line.AsSpan(start), out long first, out var length) || first < 0)
                throw BadTable();
            var second = RawValue.Skip(line, start + length);
            if (second == start + length || !Utf8Parser.TryParse(line.AsSpan(second), out long count, out length) || count is < 0 or > MaxNumber + 1 || runs.Count >= MaxSubsections)
                throw BadTable();
            // Each entry has 20 bytes, so they are not read here: where they don't, the next line isn't one.
            var entries = at + RawValue.Skip(line, second + length);
            if (count > 0)
                runs.Add(new Run(first, count, entries));
            at = entries + count * EntryLength;
        }
    }

    private Section ReadStream(long offset)
    {
        var (_, value, data) = ReadPlaced(offset, null);
        var dictionary = value.IsDictionary ? value.AsDictionary() : throw BadTable();
        if (data is not { } range || dictionary["Type"]?.AsName() != "XRef")
            throw BadTable();
        int[] widths = [.. (dictionary["W"] ?? throw BadTable()).AsArray().Select(w => w.AsInteger() is >= 0 and <= 8 and var width ? (int)width : throw BadTable())];
        if (widths.Length != 3 || widths.Sum() == 0 || dictionary["Size"]?.AsInteger() is not (>= 0 and <= MaxNumber + 1 and var size))
            throw BadTable();
        var rows = Decoded(dictionary, range);
        var runs = new List<Run>();
        long at = 0;
        var index = dictionary["Index"]?.AsArray().Select(i => i.AsInteger() is >= 0 and <= MaxNumber + 1 and var number ? number : throw BadTable()).ToList() ?? [0, size];
        for (var i = 0; i + 1 < index.Count; i += 2)
        {
            runs.Add(new Run(index[i], index[i + 1], at));
            at += index[i + 1] * widths.Sum();
        }
        return at <= rows.Length ? new Section(offset, dictionary, runs, rows, widths) : throw BadTable();
    }

    private Entry? Find(int number)
    {
        foreach (var section in _sections)
        {
            var entry = Find(section, number);
            // Hidden from old readers: free in the table, there in the stream beside it.
            if (section.Beside is { } beside && entry is null or { Kind: EntryKind.Free } && Find(beside, number) is { } shown)
                entry = shown;
            if (entry is not null)
                return entry;
        }
        return null;
    }

    private Entry? Find(Section section, int number)
    {
        var run = section.Runs.Find(r => number >= r.First && number < r.First + r.Count);
        if (run.Count == 0)
            return null;
        if (section.Rows is not { } rows)
        {
            // "0000000016 00000 n" and two bytes that end the line.
            var entry = _plan.Read(run.At + (number - run.First) * EntryLength, EntryLength);
            if (!Utf8Parser.TryParse(entry, out long offset, out var length) || length != 10 || entry[10] != ' '
                || !Utf8Parser.TryParse(entry.AsSpan(11), out int generation, out length) || length != 5 || entry[16] != ' ' || entry[17] is not ((byte)'n' or (byte)'f'))
                throw BadTable();
            return new Entry(entry[17] == 'n' ? EntryKind.Placed : EntryKind.Free, offset, generation);
        }
        var at = (int)(run.At + (number - run.First) * section.Widths.Sum());
        Span<long> fields = stackalloc long[3];
        for (var i = 0; i < 3; i++)
        {
            for (var b = 0; b < section.Widths[i]; b++)
                fields[i] = fields[i] << 8 | rows[at++];
        }
        // Without a width of its own the kind is 1.
        return (section.Widths[0] == 0 ? 1 : fields[0]) switch
        {
            0 => new Entry(EntryKind.Free, 0, 0),
            1 when fields[2] is >= 0 and <= ushort.MaxValue => new Entry(EntryKind.Placed, fields[1], (int)fields[2]),
            2 when fields[2] is >= 0 and <= MaxNumber => new Entry(EntryKind.Packed, fields[1], (int)fields[2]),
            _ => throw BadTable(),
        };
    }

    // ───────── Objects ─────────

    /// <summary>At most <paramref name="length"/> bytes from <paramref name="offset"/>, fewer at the file's end.</summary>
    private byte[] Window(long offset, long length)
    {
        if (offset < 0 || offset >= _plan.File.Length)
            throw Refused("The PDF points past its end.");
        return _plan.Read(offset, Math.Min(length, _plan.File.Length - offset));
    }

    /// <summary>The value at <paramref name="offset"/> and where it ends.</summary>
    private (RawValue Value, long End) ReadObjectValue(long offset)
    {
        for (var length = 4096L; ; length *= 8)
        {
            var bytes = Window(offset, Math.Min(length, CleanPlan.MaxBlock));
            var start = RawValue.Skip(bytes, 0);
            var end = start < bytes.Length ? RawValue.EndOf(bytes, start) : -1;
            if (end > 0)
                return (new RawValue(bytes[start..end]), offset + end);
            if (bytes.Length < length)
                throw Refused("An object of the PDF doesn't end.");
        }
    }

    /// <summary>The object of its own at <paramref name="offset"/>, which must be <paramref name="expected"/>.</summary>
    private (PdfRef Id, RawValue Value, FileRange? Data) ReadPlaced(long offset, PdfRef? expected)
    {
        var head = Window(offset, 64);
        var at = RawValue.Skip(head, 0);
        if (!Utf8Parser.TryParse(head.AsSpan(at), out int number, out var length))
            throw BadTable();
        at = RawValue.Skip(head, at + length);
        if (!Utf8Parser.TryParse(head.AsSpan(at), out int generation, out length))
            throw BadTable();
        at = RawValue.Skip(head, at + length);
        var id = new PdfRef(number, generation);
        if (!head.AsSpan(at).StartsWith("obj"u8) || expected is { } asked && asked != id)
            throw BadTable();
        var (value, end) = ReadObjectValue(offset + at + 3);
        var after = Window(end, 64);
        at = RawValue.Skip(after, 0);
        if (after.AsSpan(at).StartsWith("endobj"u8))
            return (id, value, null);
        if (!after.AsSpan(at).StartsWith("stream"u8) || !value.IsDictionary)
            throw Refused("An object of the PDF doesn't end.");
        at += 6;
        if (at < after.Length && after[at] == '\r')
            at++;
        if (at < after.Length && after[at] == '\n')
            at++;
        var claimed = value.AsDictionary()["Length"];
        // A length of its own object can't be one with a stream, so this goes one step down at most.
        var size = claimed?.AsReference() is { } elsewhere ? expected == elsewhere ? null : Plain(elsewhere)?.AsInteger() : claimed?.AsInteger();
        if (size is not >= 0 || !_plan.File.Holds(end + at, size.Value))
            throw Refused("A stream of the PDF has no length.");
        var behind = Window(end + at + size.Value, 32);
        if (!behind.AsSpan(RawValue.Skip(behind, 0)).StartsWith("endstream"u8))
            throw Refused("A stream of the PDF doesn't end where it says.");
        return (id, value, new FileRange(end + at, size.Value));
    }

    /// <summary>A value of its own object that isn't in an object stream and has no stream, as a length must be.</summary>
    private RawValue? Plain(PdfRef id)
    {
        if (Find(id.Number) is not { Kind: EntryKind.Placed } entry || entry.Which != id.Generation)
            return null;
        var head = Window(entry.Where, 64);
        var at = head.AsSpan().IndexOf("obj"u8);
        return at < 0 ? null : ReadObjectValue(entry.Where + at + 3).Value;
    }

    /// <summary>The object, or null when the file has none of that number and generation.</summary>
    public RawObject? Get(PdfRef id)
    {
        _plan.Check();
        switch (Find(id.Number))
        {
            case { Kind: EntryKind.Placed } placed when placed.Which == id.Generation:
                var (_, value, data) = ReadPlaced(placed.Where, id);
                return new RawObject(value, data);
            case { Kind: EntryKind.Packed } packed when id.Generation == 0:
                return new RawObject(Unpacked(packed, id.Number), null);
            default:
                return null;
        }
    }

    private RawValue Unpacked(Entry entry, int number)
    {
        if (!_packed.TryGetValue(entry.Where, out var stream))
        {
            if (entry.Where > MaxNumber || Find((int)entry.Where) is not { Kind: EntryKind.Placed } holder)
                throw BadTable();
            var (_, value, data) = ReadPlaced(holder.Where, new PdfRef((int)entry.Where, holder.Which));
            if (data is not { } range || !value.IsDictionary)
                throw BadTable();
            var dictionary = value.AsDictionary();
            // What it needs to be unpacked can't be packed itself, least of all in it.
            if (_unpacking)
                throw BadTable();
            _unpacking = true;
            var unpacked = Decoded(dictionary, range);
            _unpacking = false;
            if (dictionary["N"]?.AsInteger() is not (>= 0 and var count) || dictionary["First"]?.AsInteger() is not (>= 0 and var first) || first > unpacked.Length || count > first)
                throw BadTable();
            var objects = new List<(long, long)>();
            for (int i = 0, at = 0; i < count; i++)
            {
                at = RawValue.Skip(unpacked, at);
                if (!Utf8Parser.TryParse(unpacked.AsSpan(at), out long its, out var length))
                    throw BadTable();
                at = RawValue.Skip(unpacked, at + length);
                if (!Utf8Parser.TryParse(unpacked.AsSpan(at), out long place, out length) || place < 0 || place > unpacked.Length - first)
                    throw BadTable();
                at += length;
                objects.Add((its, first + place));
            }
            stream = _packed[entry.Where] = (unpacked, objects);
        }
        if (entry.Which >= stream.Objects.Count || stream.Objects[entry.Which] is var (own, start) && own != number)
            throw BadTable();
        // Closed off with a blank: the last object can end with the data.
        byte[] rest = [.. stream.Data.AsSpan((int)stream.Objects[entry.Which].At), (byte)' ', (byte)' '];
        var from = RawValue.Skip(rest, 0);
        var end = from < rest.Length ? RawValue.EndOf(rest, from) : -1;
        return end > 0 ? new RawValue(rest[from..end]) : throw BadTable();
    }

    /// <summary>The value itself, or the one of the object it refers to; null when there is none.</summary>
    public RawValue? Resolved(RawValue? value) => value?.AsReference() is not { } reference ? value
        : Get(reference)?.Value is { } there && there.AsReference() is null ? there : null;

    /// <summary>The data of a stream, unpacked.</summary>
    public byte[] Decoded(RawDictionary dictionary, FileRange data)
    {
        var filters = Several(dictionary["Filter"]).Select(f => f.AsName() ?? throw Refused("A stream of the PDF has a filter Filee doesn't know.")).ToList();
        var parameters = Several(dictionary["DecodeParms"]);
        var raw = _plan.Read(data.Start, data.Length);
        try
        {
            var (bytes, left) = PdfStreams.DecodeGeneral(raw, [.. filters.Select((name, i) => new PdfFilter(name, i < parameters.Count ? Numbers(parameters[i]) : new Dictionary<string, double>()))], CleanPlan.MaxBlock);
            _plan.Take(bytes.Length, bytes.Length);
            // A stream may be encrypted by itself in a file that isn't.
            return left.Count == 0 && !filters.Contains("Crypt") ? bytes : throw Refused("A stream of the PDF has a filter Filee doesn't read here.");
        }
        catch (InvalidDataException ex)
        {
            throw Refused(ex.Message);
        }

        List<RawValue> Several(RawValue? value) => Resolved(value) is not { } there ? [] : there.IsArray ? [.. there.AsArray().Select(i => Resolved(i) ?? RawValue.Of("null"))] : [there];

        Dictionary<string, double> Numbers(RawValue value) => value.IsDictionary
            ? value.AsDictionary().Entries.DistinctBy(e => e.Name).Select(e => (e.Name, Number: Resolved(e.Value)?.AsInteger())).Where(e => e.Number is not null).ToDictionary(e => e.Name, e => (double)e.Number!.Value)
            : [];
    }

    // ───────── The update ─────────

    /// <summary>A number no object of the file has, not one of <paramref name="taken"/>.</summary>
    public PdfRef NewObject(params ReadOnlySpan<PdfRef> taken)
    {
        var number = Math.Max(1, Size);
        foreach (var other in taken)
            number = Math.Max(number, other.Number + 1);
        // The trailer's size is only a claim.
        while (number <= MaxNumber && Find(number) is not null)
            number++;
        return number <= MaxNumber ? new PdfRef(number, 0) : throw Refused("The PDF has no number left for another object.");
    }

    private int Size => Trailer["Size"]?.AsInteger() is >= 1 and <= MaxNumber + 1 and var size ? (int)size : throw BadTable();

    /// <summary>
    /// What to put after the file so that <paramref name="objects"/> are the newest versions of theirs and its document
    /// information is <paramref name="info"/> (none: what the trailer says stays).
    /// </summary>
    public byte[] Update(IReadOnlyList<(PdfRef Id, byte[] Body)> objects, PdfRef? info)
    {
        using var update = new MemoryStream();
        void Text(string text) => update.Write(Encoding.Latin1.GetBytes(text));
        var from = _plan.File.Length;
        if (_plan.Read(from - 1, 1)[0] is not ((byte)'\n' or (byte)'\r'))
            Text("\n");
        var places = new SortedDictionary<int, (long At, int Generation)>();
        foreach (var (id, body) in objects)
        {
            places.Add(id.Number, (from + update.Length, id.Generation));
            Text(string.Create(CultureInfo.InvariantCulture, $"{id.Number} {id.Generation} obj\n"));
            update.Write(body);
            Text("\nendobj\n");
        }
        var stream = _sections[0].Rows is not null;
        var at = from + update.Length;
        if (stream)
        {
            var own = NewObject([.. objects.Select(o => o.Id)]);
            places.Add(own.Number, (at, own.Generation));
        }
        var numbers = places.Keys.ToList();
        var trailer = new RawDictionary(Trailer.Entries.Where(e => e.Name is not ("Prev" or "XRefStm" or "Type" or "W" or "Index" or "Length" or "Filter" or "DecodeParms" or "F" or "FFilter" or "FDecodeParms" or "DL")));
        trailer.Set("Size", RawValue.Of(Math.Max(Size, numbers[^1] + 1).ToString(CultureInfo.InvariantCulture)));
        trailer.Set("Prev", RawValue.Of(_sections[0].At.ToString(CultureInfo.InvariantCulture)));
        if (info is { } there)
            trailer.Set("Info", RawValue.Of(there.ToString()));
        // The first half says which document it is, the second which version of it.
        if (Resolved(Trailer["ID"]) is { IsArray: true } ids && ids.AsArray() is [{ IsString: true } document, _])
            trailer.Set("ID", new RawValue([(byte)'[', .. document.Bytes, .. Encoding.ASCII.GetBytes($"<{Convert.ToHexString(SHA256.HashData(update.ToArray()).AsSpan(0, 16))}>]")]));

        var runs = new List<(int First, int Count)>();
        foreach (var number in numbers)
        {
            if (runs.Count > 0 && runs[^1] is var (start, count) && start + count == number)
                runs[^1] = (start, count + 1);
            else
                runs.Add((number, 1));
        }
        if (stream)
        {
            const int offsetWidth = 6;
            var rows = new List<byte>();
            foreach (var (place, generation) in places.Values)
            {
                rows.Add(1);
                for (var b = offsetWidth - 1; b >= 0; b--)
                    rows.Add((byte)(place >> 8 * b));
                rows.AddRange([(byte)(generation >> 8), (byte)generation]);
            }
            trailer.Set("Type", RawValue.Of("/XRef"));
            trailer.Set("W", RawValue.Of($"[1 {offsetWidth} 2]"));
            trailer.Set("Index", RawValue.Of($"[{string.Join(' ', runs.Select(r => $"{r.First} {r.Count}"))}]"));
            trailer.Set("Length", RawValue.Of(rows.Count.ToString(CultureInfo.InvariantCulture)));
            Text($"{places.First(p => p.Value.At == at).Key} 0 obj\n");
            update.Write(trailer.ToBytes());
            Text("\nstream\n");
            update.Write([.. rows]);
            Text("\nendstream\nendobj\n");
        }
        else
        {
            if (at > 9_999_999_999)
                throw Refused("The PDF is too long for its kind of table.");
            Text("xref\n");
            foreach (var (first, count) in runs)
            {
                Text(string.Create(CultureInfo.InvariantCulture, $"{first} {count}\n"));
                for (var number = first; number < first + count; number++)
                    Text(string.Create(CultureInfo.InvariantCulture, $"{places[number].At:D10} {places[number].Generation:D5} n\r\n"));
            }
            Text("trailer\n");
            update.Write(trailer.ToBytes());
            Text("\n");
        }
        Text(string.Create(CultureInfo.InvariantCulture, $"startxref\n{at}\n%%EOF\n"));
        return update.ToArray();
    }
}
