// A bounded reader of TIFF directories (TIFF 6.0), which EXIF and most camera RAW files are made of. It reads from a
// window of a file, never the whole file: an entry's value is read only when it is asked for, up to the size the caller
// allows. Every offset, count and size comes from the file and is checked against the window; what doesn't fit is
// treated as not there. Nothing here follows a chain of directories by itself, so a file can't make it loop.

using System.Buffers.Binary;

namespace Filee.Engines.Metadata;

/// <summary>A part of a file: reads outside it fail instead of reaching the rest of the file.</summary>
internal readonly record struct ByteWindow(Stream File, long Start, long Length)
{
    public static ByteWindow Whole(Stream file) => new(file, 0, file.Length);

    /// <summary>The part from <paramref name="offset"/>, cut to this window; empty when it starts outside it.</summary>
    public ByteWindow Slice(long offset, long length)
    {
        if (offset < 0 || offset >= Length || length <= 0)
            return new ByteWindow(File, Start, 0);
        return new ByteWindow(File, Start + offset, Math.Min(length, Length - offset));
    }

    public bool Holds(long offset, long length) => offset >= 0 && length >= 0 && offset <= Length && length <= Length - offset;

    /// <summary>Fills <paramref name="into"/> from <paramref name="offset"/>; false when the window ends before.</summary>
    public bool TryRead(long offset, Span<byte> into)
    {
        if (!Holds(offset, into.Length))
            return false;
        File.Position = Start + offset;
        return File.ReadAtLeast(into, into.Length, throwOnEndOfStream: false) == into.Length;
    }
}

/// <summary>One entry of a TIFF directory. <paramref name="Offset"/> is where its value is, in the reader's window.</summary>
internal readonly record struct TiffEntry(ushort Tag, ushort Type, uint Count, long Offset)
{
    /// <summary>The value's size in bytes: checked to lie inside the window when the entry was read.</summary>
    public long Size => TiffReader.SizeOf(Type) * (long)Count;
}

/// <summary>Reads the directories of the TIFF data in a window.</summary>
internal sealed class TiffReader
{
    /// <summary>The most entries read of one directory: a camera's has some dozens, a maker note a few hundred.</summary>
    private const int MaxEntries = 2048;

    private readonly ByteWindow _window;

    private TiffReader(ByteWindow window, bool bigEndian)
    {
        _window = window;
        BigEndian = bigEndian;
    }

    public bool BigEndian { get; }

    /// <summary>The number after the byte order: 42, or a camera maker's own.</summary>
    public ushort Magic { get; private init; }

    /// <summary>Where the first directory is.</summary>
    public uint First { get; private init; }

    public ByteWindow Window => _window;

    /// <summary>The same data read in the other byte order: a maker note can have its own.</summary>
    public TiffReader InOrder(bool bigEndian) => bigEndian == BigEndian ? this : new TiffReader(_window, bigEndian) { Magic = Magic, First = First };

    /// <summary>The TIFF data in <paramref name="window"/> when its number is one of <paramref name="magics"/>, or null.</summary>
    public static TiffReader? Open(ByteWindow window, params ReadOnlySpan<ushort> magics)
    {
        Span<byte> header = stackalloc byte[8];
        if (!window.TryRead(0, header))
            return null;
        bool big;
        if (header[..2].SequenceEqual("II"u8))
            big = false;
        else if (header[..2].SequenceEqual("MM"u8))
            big = true;
        else
            return null;
        var magic = big ? BinaryPrimitives.ReadUInt16BigEndian(header[2..]) : BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
        if (!magics.Contains(magic))
            return null;
        var first = big ? BinaryPrimitives.ReadUInt32BigEndian(header[4..]) : BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
        return new TiffReader(window, big) { Magic = magic, First = first };
    }

    /// <summary>The bytes one value of <paramref name="type"/> takes; 0 for a type that isn't one.</summary>
    public static int SizeOf(ushort type) => type switch
    {
        1 or 2 or 6 or 7 or 129 => 1, // BYTE, ASCII, SBYTE, UNDEFINED, UTF-8 (Exif 3.0)
        3 or 8 => 2, // SHORT, SSHORT
        4 or 9 or 11 or 13 => 4, // LONG, SLONG, FLOAT, IFD
        5 or 10 or 12 => 8, // RATIONAL, SRATIONAL, DOUBLE
        _ => 0,
    };

    /// <summary>
    /// The entries of the directory at <paramref name="offset"/> whose values lie inside the window, the first of each
    /// tag; empty when there is no directory there. Of a directory cut short, the entries that are there.
    /// </summary>
    /// <param name="next">Where the next directory of the chain is, or 0.</param>
    public Dictionary<ushort, TiffEntry> Directory(long offset, out uint next)
    {
        next = 0;
        var entries = new Dictionary<ushort, TiffEntry>();
        Span<byte> number = stackalloc byte[4];
        // A directory is never inside the 8-byte header.
        if (offset < 8 || !_window.TryRead(offset, number[..2]))
            return entries;
        var count = U16(number);
        var held = (int)Math.Min(Math.Min((int)count, MaxEntries), (_window.Length - offset - 2) / 12);
        var table = new byte[held * 12];
        if (!_window.TryRead(offset + 2, table))
            return entries;
        for (var i = 0; i < held; i++)
        {
            var entry = table.AsSpan(i * 12, 12);
            var type = U16(entry[2..]);
            var values = U32(entry[4..]);
            var size = SizeOf(type) * (long)values;
            if (size == 0)
                continue;
            var at = size <= 4 ? offset + 2 + i * 12 + 8 : U32(entry[8..]);
            if (_window.Holds(at, size))
                entries.TryAdd(U16(entry), new TiffEntry(U16(entry), type, values, at));
        }
        if (held == count && _window.TryRead(offset + 2 + held * 12L, number))
            next = U32(number);
        return entries;
    }

    public Dictionary<ushort, TiffEntry> Directory(long offset) => Directory(offset, out _);

    /// <summary>The value of <paramref name="entry"/> as it is in the file, or null when it is over <paramref name="limit"/> bytes.</summary>
    public byte[]? Value(TiffEntry entry, int limit)
    {
        if (entry.Size > limit)
            return null;
        var value = new byte[entry.Size];
        return _window.TryRead(entry.Offset, value) ? value : null;
    }

    /// <summary>The first <paramref name="limit"/> whole numbers of an entry (BYTE, SHORT, LONG, IFD); empty for another type.</summary>
    public List<uint> Numbers(TiffEntry entry, int limit)
    {
        var numbers = new List<uint>();
        if (entry.Type is not (1 or 3 or 4 or 13))
            return numbers;
        var size = SizeOf(entry.Type);
        Span<byte> value = stackalloc byte[4];
        for (var i = 0; i < Math.Min(entry.Count, limit) && _window.TryRead(entry.Offset + i * size, value[..size]); i++)
            numbers.Add(size switch { 1 => value[0], 2 => U16(value), _ => U32(value) });
        return numbers;
    }

    /// <summary>The first whole number of <paramref name="tag"/> in <paramref name="directory"/>, or null.</summary>
    public uint? Number(Dictionary<ushort, TiffEntry> directory, ushort tag) =>
        directory.TryGetValue(tag, out var entry) && Numbers(entry, 1) is [var number] ? number : null;

    private ushort U16(ReadOnlySpan<byte> bytes) =>
        BigEndian ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes);

    private uint U32(ReadOnlySpan<byte> bytes) =>
        BigEndian ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);
}
