// An Excel file of the BIFF kind (.xls, .xlt) opened for reading: finds the record stream, works out its version and
// takes off the encryption Excel opens without asking (XlsDecryption). The stream is "Workbook" (Excel 97–2003) or
// "Book" (Excel 5 and 95) in a compound file, or the whole file: Excel 2 to 4 had no compound file, and many programs
// write the records of Excel 5 or 97 without one.
//
// Damaged and hand-made compound files must keep opening: where CompoundFile, which checks everything, refuses one,
// Salvage reads the stream as long as its own sectors are there.
//
// A sheet is read from the offset its BOUNDSHEET record gives, so many entries can point at the same records: what is
// walked altogether is counted (Walk), and a file that asks for much more than it holds is refused.

using System.Buffers.Binary;
using System.Collections;
using System.Text;
using Filee.Engines.Documents;

namespace Filee.Engines.Office.Sheets;

/// <summary>A record of the stream: its identifier and where its data is.</summary>
internal readonly record struct XlsRecord(byte[] Stream, int Id, int Start, int Length)
{
    public ReadOnlySpan<byte> Data => Stream.AsSpan(Start, Length);

    /// <summary>Where the record starts (its identifier).</summary>
    public int Offset => Start - 4;
}

internal sealed class XlsFile
{
    public const int Continue = 0x003C;
    private const int FilePass = 0x002F;
    private const int Eof = 0x000A;

    // What a BOF record starts.
    private const int Globals = 0x0005;
    private const int Worksheet = 0x0010;
    private const int MacroSheet = 0x0040;

    /// <summary>The bytes may be walked this many times over: decrypted, read, once more for charts, and some for overlaps.</summary>
    private const int MaxWalks = 6;

    public const string NotExcel = "The file is not an Excel 97–2003 workbook.";
    public const string Protected = "The workbook is protected with a password (encrypted). Remove the password in Excel and convert it again.";

    /// <summary>A workbook's stream may be as large as a package: it holds all sheets, and no more than the file does.</summary>
    private static readonly DocumentLimits Limits = DocumentLimits.Default with { MaxPartBytes = DocumentLimits.Default.MaxPackageBytes };

    private readonly CancellationToken _cancellationToken;
    private readonly int _bof;
    private long _left;
    private int _steps;

    private XlsFile(byte[] stream, CancellationToken cancellationToken)
    {
        Stream = stream;
        _cancellationToken = cancellationToken;
        _bof = U16(0);
        _left = (long)stream.Length * MaxWalks + 1024 * 1024; // some for tiny files with odd offsets
        var version = U16(4);
        Version = _bof switch
        {
            0x0009 => 2,
            0x0209 => 3,
            0x0409 => 4,
            _ => version == 0x0600 ? 8 : 5,
        };
        IsSheet = U16(6) is Worksheet or MacroSheet;
        Decrypt();
    }

    /// <summary>The record stream, decrypted.</summary>
    public byte[] Stream { get; }

    /// <summary>The BIFF version: 2, 3, 4, 5 (Excel 5 and 95) or 8 (Excel 97–2003).</summary>
    public int Version { get; }

    /// <summary>The whole file is one sheet, as before Excel 5; else it starts with the globals of a workbook.</summary>
    public bool IsSheet { get; }

    /// <summary>Opens the workbook at <paramref name="path"/>.</summary>
    /// <exception cref="InvalidDataException">The file isn't one, is damaged, or needs a password.</exception>
    public static XlsFile Open(string path, CancellationToken cancellationToken = default)
    {
        if (new FileInfo(path).Length > Limits.MaxPartBytes)
            throw DocumentLimits.TooLarge($"The workbook is larger than {DocumentLimits.Megabytes(Limits.MaxPartBytes)}.");
        byte[] stream;
        var (revisions, properties) = (false, false);
        if (CompoundFile.HasSignature(path))
        {
            stream = WorkbookStream(path, out revisions, out properties);
        }
        else
        {
            if (!StartsWithBof(path))
                throw new InvalidDataException(NotExcel);
            stream = File.ReadAllBytes(path);
        }
        if (!IsBof(stream))
            throw new InvalidDataException("The Excel 97–2003 workbook could not be read: its stream starts neither a workbook nor a worksheet.");
        cancellationToken.ThrowIfCancellationRequested();
        return new XlsFile(stream, cancellationToken) { HasRevisions = revisions, HasProperties = properties };
    }

    /// <summary>A shared workbook: the changes made to it are in a stream of their own, which isn't read.</summary>
    public bool HasRevisions { get; private init; }

    /// <summary>The file has a title, a subject, keywords, comments or a category.</summary>
    public bool HasProperties { get; private init; }

    // ───────────────────────── Records ─────────────────────────

    /// <summary>
    /// The records of the substream at <paramref name="offset"/>: its BOF first, up to its EOF. A substream inside it (an
    /// embedded chart's, after its OBJ record) gives its BOF only, and the records up to its own EOF are skipped.
    /// </summary>
    public IEnumerable<XlsRecord> Records(int offset)
    {
        var depth = 0;
        foreach (var record in Walk(offset))
        {
            if (record.Id == _bof && record.Offset != offset)
            {
                if (depth == 0)
                    yield return record;
                depth++;
            }
            else if (record.Id == Eof)
            {
                if (depth == 0)
                    yield break;
                depth--;
            }
            else if (depth == 0)
            {
                yield return record;
            }
        }
    }

    /// <summary>All records of the substream at <paramref name="offset"/>, through its EOF (substreams inside it included).</summary>
    public List<(int Id, byte[] Data)> Substream(int offset)
    {
        var records = new List<(int, byte[])>();
        var depth = 0;
        foreach (var record in Walk(offset))
        {
            records.Add((record.Id, record.Data.ToArray()));
            if (record.Id == _bof)
                depth++;
            else if (record.Id == Eof && --depth == 0)
                break;
        }
        return records;
    }

    /// <summary>
    /// The records from the BOF at <paramref name="offset"/> on; none when there is no BOF. The last one ends with the stream
    /// at the latest.
    /// </summary>
    private IEnumerable<XlsRecord> Walk(int offset)
    {
        if (offset < 0 || offset > Stream.Length - 4)
            yield break;
        DecryptFrom(offset);
        if (U16(offset) != _bof)
            yield break;
        for (var position = offset; position <= Stream.Length - 4;)
        {
            var length = Math.Min(U16(position + 2), Stream.Length - position - 4);
            Charge(length);
            yield return new XlsRecord(Stream, U16(position), position + 4, length);
            position += 4 + length;
        }
    }

    /// <summary>Counts a record's bytes against what may be walked.</summary>
    private void Charge(int length)
    {
        _left -= 4 + length;
        if (_left < 0)
            throw new InvalidDataException("The Excel 97–2003 workbook could not be read: its sheets share the same records over and over.");
        if ((++_steps & 0xFFF) == 0)
            _cancellationToken.ThrowIfCancellationRequested();
    }

    private int U16(int at) => at <= Stream.Length - 2 ? BinaryPrimitives.ReadUInt16LittleEndian(Stream.AsSpan(at)) : 0;

    /// <summary>Whether a BOF record starts the bytes: its identifier, a version Excel wrote and what it starts.</summary>
    private static bool IsBof(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 8)
            return false;
        var type = BinaryPrimitives.ReadUInt16LittleEndian(bytes[6..]);
        return BinaryPrimitives.ReadUInt16LittleEndian(bytes) switch
        {
            // Of BIFF2 to 4 only the identifier says the version, and there is no workbook around a sheet.
            0x0009 or 0x0209 or 0x0409 => type is Worksheet or MacroSheet,
            // Other programs write any version here (a zero too): all but 0x0600 mean the byte strings of Excel 5.
            0x0809 => type is Globals or Worksheet or MacroSheet && BinaryPrimitives.ReadUInt16LittleEndian(bytes[4..]) is 0 or 0x0200 or 0x0300 or 0x0400 or 0x0500 or 0x0600,
            _ => false,
        };
    }

    private static bool StartsWithBof(string path)
    {
        Span<byte> head = stackalloc byte[8];
        using var file = File.OpenRead(path);
        return IsBof(head[..file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false)]);
    }

    // ───────────────────────── Encryption ─────────────────────────

    private XlsDecryption? _cipher;
    private byte[] _encrypted = [];
    private BitArray? _decrypted; // where the records start that are decrypted

    /// <summary>Decrypts what follows a FILEPASS record among the first substream's records.</summary>
    private void Decrypt()
    {
        foreach (var record in Records(0))
        {
            if (record.Id != FilePass)
                continue;
            _cipher = XlsDecryption.For(record.Data, Version) ?? throw new InvalidDataException(Protected);
            _encrypted = (byte[])Stream.Clone();
            _decrypted = new BitArray(Stream.Length);
            DecryptFrom(record.Start + record.Length);
            return;
        }
    }

    /// <summary>
    /// Decrypts the records from <paramref name="position"/> on, up to one that is decrypted already. Their identifiers and
    /// lengths are readable, so one walk from the FILEPASS record does it all; a sheet behind a record with a wrong length
    /// starts off that walk's track and is decrypted from its own start.
    /// </summary>
    private void DecryptFrom(int position)
    {
        while (_cipher is not null && position <= Stream.Length - 4 && !_decrypted![position])
        {
            _decrypted[position] = true;
            var header = _encrypted.AsSpan(position, 4);
            header.CopyTo(Stream.AsSpan(position)); // it may have been taken for the data of a record that is too long
            var length = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(header[2..]), Stream.Length - position - 4);
            Charge(length);
            _cipher.Decrypt(_encrypted, Stream, BinaryPrimitives.ReadUInt16LittleEndian(header), position + 4, length);
            position += 4 + length;
        }
    }

    // ───────────────────────── Compound file ─────────────────────────

    /// <summary>The workbook's stream: Excel 97's before Excel 5's, which files for both hold side by side.</summary>
    private static byte[] WorkbookStream(string path, out bool revisions, out bool properties)
    {
        (revisions, properties) = (false, false);
        try
        {
            using var file = CompoundFile.Open(path, Limits);
            revisions = file.Streams.Contains("Revision Log", StringComparer.OrdinalIgnoreCase);
            var (summary, more) = (Summary(file, "\u0005SummaryInformation"), Summary(file, "\u0005DocumentSummaryInformation"));
            properties = new uint[] { 2, 3, 5, 6 }.Any(id => PropertySet.Text(summary, id) is not null) || PropertySet.Text(more, 2) is not null;
            if ((file.Read("Workbook") ?? file.Read("Book")) is { } stream)
                return stream;
            // One inside a storage, where no document is around it.
            var inside = file.Streams.FirstOrDefault(s => s.EndsWith("/Workbook", StringComparison.OrdinalIgnoreCase) || s.EndsWith("/Book", StringComparison.OrdinalIgnoreCase));
            return inside is not null && file.Read(inside) is { } nested
                ? nested
                : throw new InvalidDataException("the compound file holds no workbook.");
        }
        catch (InvalidDataException ex)
        {
            return Salvage(File.ReadAllBytes(path))
                ?? throw new InvalidDataException("The Excel 97–2003 workbook could not be read: " + ex.Message, ex);
        }
    }

    /// <summary>A property set's stream; null when it is missing or damaged, which doesn't matter to the workbook.</summary>
    private static byte[]? Summary(CompoundFile file, string name)
    {
        try
        {
            return file.Read(name);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private const uint LastSector = 0xFFFFFFFA; // sector numbers at and above are markers (end of chain, free, ...)

    /// <summary>
    /// The workbook's stream of a compound file with faults elsewhere (its directory tree, tables longer or shorter than
    /// said): only the sectors on the way to the stream matter. Null when one of those is missing.
    /// </summary>
    internal static byte[]? Salvage(byte[] file)
    {
        if (file.Length < 512)
            return null;
        uint U32(int at) => BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at));
        var (shift, miniShift) = (BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(30)), BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(32)));
        if (shift is not (9 or 12) || miniShift < 2 || miniShift > shift)
            return null;
        var (sectorSize, miniSize) = (1 << shift, 1 << miniShift);
        var sectors = (file.Length - 1) / sectorSize;

        // The allocation table's sectors: 109 in the header, then a chain of lists; no more than the file's sectors need. One
        // that isn't there keeps its place, as the table is read by position.
        var needed = sectors / (sectorSize / 4) + 1;
        var tableSectors = new List<uint>();
        void AddTable(int at)
        {
            if (U32(at) is var sector && sector < LastSector && tableSectors.Count < needed)
                tableSectors.Add(sector);
        }
        for (var i = 0; i < 109; i++)
            AddTable(76 + i * 4);
        var lists = new HashSet<uint>();
        for (var list = U32(68); list < sectors && lists.Add(list) && Whole(list);)
        {
            var at = (int)(list + 1) * sectorSize;
            for (var i = 0; i < sectorSize - 4; i += 4)
                AddTable(at + i);
            list = U32(at + sectorSize - 4);
        }
        var table = new uint[tableSectors.Count * (sectorSize / 4)];
        Array.Fill(table, LastSector);
        for (var i = 0; i < tableSectors.Count; i++)
        {
            if (!Whole(tableSectors[i]))
                continue;
            for (var j = 0; j < sectorSize / 4; j++)
                table[i * (sectorSize / 4) + j] = U32((int)(tableSectors[i] + 1) * sectorSize + j * 4);
        }

        bool Whole(uint sector) => (sector + 2L) * sectorSize <= file.Length;

        // A chain of sectors of the file, or of mini sectors in the mini stream; it ends where it leaves them or loops.
        static byte[] Chain(uint start, uint[] next, byte[] source, int size, int offset, long wanted)
        {
            var bytes = new MemoryStream();
            var visited = new HashSet<uint>();
            for (var s = start; s < next.Length && bytes.Length < wanted && (s * (long)size + offset) < source.Length && visited.Add(s); s = next[s])
            {
                var at = (int)(s * (long)size + offset);
                bytes.Write(source, at, Math.Min(size, source.Length - at));
            }
            return bytes.ToArray();
        }
        byte[] Regular(uint start, long wanted = long.MaxValue) => Chain(start, table, file, sectorSize, sectorSize, wanted);

        var directory = Regular(U32(48));
        (string Name, uint Start, long Size)? workbook = null;
        for (var i = 0; i + 128 <= directory.Length; i += 128)
        {
            var entry = directory.AsSpan(i, 128);
            var nameLength = Math.Clamp(BinaryPrimitives.ReadUInt16LittleEndian(entry[64..]) - 2, 0, 62);
            var name = Encoding.Unicode.GetString(entry[..nameLength]);
            if (entry[66] == 2 && (name.Equals("Workbook", StringComparison.OrdinalIgnoreCase)
                || workbook is null && name.Equals("Book", StringComparison.OrdinalIgnoreCase)))
            {
                workbook = (name, BinaryPrimitives.ReadUInt32LittleEndian(entry[116..]), BinaryPrimitives.ReadUInt32LittleEndian(entry[120..]));
                if (name.Length == "Workbook".Length)
                    break;
            }
        }
        if (workbook is not { Size: > 0 } stream)
            return null;

        byte[] found;
        if (stream.Size < U32(56))
        {
            var miniStream = Regular(BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(116)));
            var miniBytes = Regular(U32(60));
            var miniTable = new uint[miniBytes.Length / 4];
            for (var i = 0; i < miniTable.Length; i++)
                miniTable[i] = BinaryPrimitives.ReadUInt32LittleEndian(miniBytes.AsSpan(i * 4));
            found = Chain(stream.Start, miniTable, miniStream, miniSize, 0, stream.Size);
        }
        else
        {
            found = Regular(stream.Start, stream.Size);
        }
        return found.Length >= stream.Size ? found[..(int)stream.Size] : null;
    }
}
