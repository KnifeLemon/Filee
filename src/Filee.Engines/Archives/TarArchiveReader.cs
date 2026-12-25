// Unpacks TAR archives with Filee's own reader: old V7, ustar, GNU and PAX headers (POSIX.1-2001 "pax Interchange
// Format" and the GNU tar manual's "Tar Internals"). One walk over the 512-byte headers of a seekable stream lists the
// entries, ArchiveSafety checks the listing, then the files are written. Symbolic links, devices and FIFOs are left out;
// a hard link becomes a copy of the file it names and counts at its size.
//
// Sparse files, whose holes were left out by "tar -S" and the like, get their holes back as zeros, in all four forms GNU
// tar has written: its old header type 'S' (a map in the header and in blocks after it), and the PAX forms 0.0 (a pair
// of records for each piece), 0.1 (one record with the map) and 1.0 (the map as decimal lines before the data).
//
// PAX headers, GNU long names and sparse maps have limits, checked before anything of that size is read. A part of a
// multi-volume archive that starts in the middle of a file ('M') is refused.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Archives;

/// <summary>TAR archives.</summary>
internal static class TarArchiveReader
{
    private const int BlockSize = 512;

    /// <summary>The largest PAX extended header ('x', 'g') read; real ones hold a few attributes.</summary>
    private const int MaxExtendedHeader = 8 * 1024 * 1024;

    /// <summary>The largest GNU long name or link ('L', 'K'): a path of the longest length allowed, in UTF-8, and its NUL.</summary>
    private const int MaxLongName = ArchiveSafety.MaxPathLength * 4 + 1;

    /// <summary>Pieces of data between holes, of all sparse files of one archive (16 bytes of memory each).</summary>
    internal const int MaxSparsePieces = 4_000_000;

    private enum Kind
    {
        File,
        Folder,
        HardLink,
        Skipped,
    }

    /// <summary>A piece of a sparse file that is stored: where it belongs in the file and its length.</summary>
    private readonly record struct Piece(long Offset, long Length);

    /// <param name="Size">The bytes of the file, holes included.</param>
    /// <param name="Stored">The bytes of it in the archive, from <paramref name="Position"/>.</param>
    /// <param name="Pieces">For a sparse file, the pieces stored, one after another.</param>
    private sealed record Entry(string Name, Kind Kind, long Size, string? Link, DateTime? Modified, long Position, long Stored, List<Piece>? Pieces);

    public static void Extract(string archive, string folder, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        Extract(stream, Path.GetFileName(archive), folder, cancellationToken);
    }

    /// <summary>Unpacks the TAR in <paramref name="stream"/>, which must be seekable.</summary>
    public static void Extract(Stream stream, string name, string folder, CancellationToken cancellationToken)
    {
        var entries = new Walk(stream, name, cancellationToken).Entries();
        ArchiveSafety.CheckListing([.. entries.Select(e => new ArchiveItem(e.Name, e.Kind == Kind.Folder, e.Kind == Kind.File ? e.Size : 0,
            IsLink: e.Kind == Kind.Skipped, HardLink: e.Kind == Kind.HardLink ? e.Link : null))], name, stream.Length, folder);

        using var writer = new EntryWriter(folder, new UnpackBudget(name, stream.Length, folder), cancellationToken);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (entry.Kind)
            {
                case Kind.Folder:
                    writer.AddFolder(entry.Name, entry.Modified);
                    break;
                case Kind.File:
                    using (var data = new SharedWindowStream(stream, entry.Position, entry.Stored))
                    using (var whole = entry.Pieces is null ? null : new SparseStream(data, entry.Pieces, entry.Size))
                        writer.AddFile(entry.Name, whole ?? (Stream)data, entry.Size, null, entry.Modified);
                    break;
                case Kind.HardLink:
                    writer.AddHardLink(entry.Name, entry.Link!, entry.Modified);
                    break;
            }
        }
        writer.Finish();
    }

    /// <summary>What a PAX extended header says about the entry after it; what it leaves out is null.</summary>
    private sealed class Extended
    {
        public string? Path, Link;
        public long? Size;
        public DateTime? Modified;

        // GNU.sparse.*: the version (1.0), the file's real name and size, and the map of the older forms.
        public bool MapInData;
        public string? SparseName;
        public long? SparseSize;
        public List<long>? SparseMap; // offset, length, offset, length …
    }

    /// <summary>One pass over the headers.</summary>
    private sealed class Walk(Stream stream, string name, CancellationToken cancellationToken)
    {
        private readonly byte[] _header = new byte[BlockSize];
        private long _position;
        private int _pieces;

        public List<Entry> Entries()
        {
            var entries = new List<Entry>();
            var names = new NameTally(name);
            string? longName = null, longLink = null;
            Extended? extended = null;
            for (var count = 0; ; count++)
            {
                if ((count & 0xFFF) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                stream.Position = _position;
                var read = stream.ReadAtLeast(_header, BlockSize, throwOnEndOfStream: false);
                // The end is two blocks of zeros; some writers leave one, or both, away.
                if (read == 0 && count > 0 || read == BlockSize && !_header.AsSpan().ContainsAnyExcept((byte)0))
                {
                    if (longName is not null || longLink is not null || extended is not null)
                        throw Damaged("the entry an extended header describes is missing");
                    break;
                }
                if (read < BlockSize || !ChecksumMatches(_header))
                    throw count == 0 ? ArchiveSafety.NotAnArchive(name) : Damaged(read < BlockSize ? "the data ends too early" : "a header's checksum does not match");
                var stored = Number(_header.AsSpan(124, 12)) ?? throw Damaged("an entry's size is not a number");
                _position += BlockSize;

                var type = (char)_header[156];
                switch (type)
                {
                    case 'x' or 'X':
                        extended = ReadExtended(ReadData(stored, MaxExtendedHeader, () => ArchiveSafety.Oversized(name,
                            $"a TAR extended header is larger than {MaxExtendedHeader / (1024 * 1024)} MB")));
                        continue;
                    case 'g':
                        // Attributes for all entries after it: writers put comments there, nothing that changes the files.
                        if (stored > MaxExtendedHeader)
                            throw ArchiveSafety.Oversized(name, $"a TAR extended header is larger than {MaxExtendedHeader / (1024 * 1024)} MB");
                        Skip(stored);
                        continue;
                    case 'L':
                        longName = Text(ReadData(stored, MaxLongName, () => ArchiveSafety.NameTooLong(name)));
                        continue;
                    case 'K':
                        longLink = Text(ReadData(stored, MaxLongName, () => ArchiveSafety.NameTooLong(name)));
                        continue;
                }

                if (entries.Count >= ArchiveSafety.EntryLimit)
                    throw ArchiveSafety.TooManyEntries(name);
                var entry = ReadEntry(type, extended, longName, longLink, stored);
                names.Add(entry.Name);
                if (entry.Kind == Kind.HardLink)
                    names.Add(entry.Link!);
                entries.Add(entry);
                (longName, longLink, extended) = (null, null, null);
            }
            return entries;
        }

        private Entry ReadEntry(char type, Extended? extended, string? longName, string? longLink, long stored)
        {
            stored = extended?.Size ?? stored;
            var path = extended?.Path ?? longName ?? HeaderName();
            var kind = type switch
            {
                '\0' or '0' => path.EndsWith('/') ? Kind.Folder : Kind.File, // V7 had no type for folders
                'S' or '7' => Kind.File,
                '5' or 'D' => Kind.Folder, // D: a folder of an incremental backup, with the names in it as its data
                '1' => Kind.HardLink,
                'M' => throw new NotSupportedException("a later part of a multi-volume TAR"),
                // Symbolic links, devices, FIFOs and volume labels; the letters are for makers' own use, and POSIX says to
                // take any other type for a file.
                '2' or '3' or '4' or '6' or (>= 'A' and <= 'Z') => Kind.Skipped,
                _ => Kind.File,
            };
            // A hard link states the size of the file it names, whose data is not there again.
            if (kind == Kind.HardLink)
                stored = 0;
            var modified = extended?.Modified ?? (Number(_header.AsSpan(136, 12)) is { } seconds ? Time(seconds, 0) : null);
            var link = kind == Kind.HardLink ? extended?.Link ?? longLink ?? Text(_header.AsSpan(157, 100)) : null;

            long size = stored;
            List<Piece>? pieces = null;
            if (kind == Kind.File && type == 'S')
            {
                (size, pieces) = OldSparseMap();
            }
            else if (kind == Kind.File && extended is { SparseSize: { } sparseSize } && (extended.MapInData || extended.SparseMap is not null))
            {
                size = sparseSize;
                path = extended.SparseName ?? path;
                pieces = extended.MapInData ? MapBeforeData(ref stored) : Pieces(extended.SparseMap!);
            }
            var position = _position;
            if (pieces is not null)
                CheckPieces(pieces, size, stored);
            Skip(stored);
            return new Entry(path, kind, size, link, modified, position, stored, pieces);
        }

        /// <summary>The name in the header; ustar has a second field for the folders before it.</summary>
        private string HeaderName()
        {
            var own = Text(_header.AsSpan(0, 100));
            if (!_header.AsSpan(257, 6).SequenceEqual("ustar\0"u8) || _header[345] == 0)
                return own;
            return Text(_header.AsSpan(345, 155)) + "/" + own;
        }

        /// <summary>Passes the data of an entry and the padding to a whole block.</summary>
        private void Skip(long length)
        {
            if (length < 0 || length > stream.Length - _position)
                throw Damaged("the data ends too early");
            _position += length + (BlockSize - 1) & ~(BlockSize - 1L);
        }

        private byte[] ReadData(long length, int limit, Func<Exception> tooLarge)
        {
            if (length > limit)
                throw tooLarge();
            var start = _position;
            Skip(length);
            var data = new byte[length];
            stream.Position = start;
            stream.ReadExactly(data);
            return data;
        }

        // ───────── Sparse files ─────────

        /// <summary>
        /// GNU's own form: four pieces in the header, more in the blocks that follow it (21 in each) while a flag says
        /// so, and the real size.
        /// </summary>
        private (long Size, List<Piece> Pieces) OldSparseMap()
        {
            var size = Number(_header.AsSpan(483, 12)) ?? throw BadMap();
            var pieces = new List<Piece>();
            var ended = !AddOld(_header.AsSpan(386, 4 * 24), pieces);
            var more = _header[482] != 0;
            var block = new byte[BlockSize];
            while (more)
            {
                cancellationToken.ThrowIfCancellationRequested();
                stream.Position = _position;
                if (stream.ReadAtLeast(block, BlockSize, throwOnEndOfStream: false) < BlockSize)
                    throw Damaged("the data ends too early");
                _position += BlockSize;
                if (!ended)
                    ended = !AddOld(block.AsSpan(0, 21 * 24), pieces);
                more = block[504] != 0;
            }
            return (size, pieces);
        }

        /// <summary>Adds the pieces of one table (12 characters each for offset and length); false when it ended.</summary>
        private bool AddOld(ReadOnlySpan<byte> table, List<Piece> pieces)
        {
            for (; table.Length > 0; table = table[24..])
            {
                if (table[12] == 0)
                    return false;
                Add(pieces, Number(table[..12]) ?? throw BadMap(), Number(table.Slice(12, 12)) ?? throw BadMap());
            }
            return true;
        }

        private List<Piece> Pieces(List<long> map)
        {
            if (map.Count % 2 != 0)
                throw BadMap();
            var pieces = new List<Piece>(map.Count / 2);
            for (var i = 0; i < map.Count; i += 2)
                Add(pieces, map[i], map[i + 1]);
            return pieces;
        }

        /// <summary>
        /// Form 1.0: the data starts with the map, as decimal numbers on a line each (how many pieces, then an offset and
        /// a length for every one), filled up to a whole block.
        /// </summary>
        private List<Piece> MapBeforeData(ref long stored)
        {
            var pieces = new List<Piece>();
            var block = new byte[BlockSize];
            var at = BlockSize;
            var left = stored;
            var start = _position;

            long Next()
            {
                long value = 0;
                for (var digits = 0; ; digits++)
                {
                    if (at == BlockSize)
                    {
                        if (left < BlockSize)
                            throw BadMap();
                        stream.Position = _position;
                        if (stream.ReadAtLeast(block, BlockSize, throwOnEndOfStream: false) < BlockSize)
                            throw Damaged("the data ends too early");
                        _position += BlockSize;
                        left -= BlockSize;
                        at = 0;
                    }
                    var b = block[at++];
                    if (b == '\n' && digits > 0)
                        return value;
                    if (b is < (byte)'0' or > (byte)'9' || digits > 18)
                        throw BadMap();
                    value = value * 10 + (b - '0');
                }
            }

            for (var count = Next(); count > 0; count--)
            {
                if ((count & 0xFFFF) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                Add(pieces, Next(), Next());
            }
            stored -= _position - start;
            return pieces;
        }

        private void Add(List<Piece> pieces, long offset, long length)
        {
            // Writers end the map with an empty piece at the end of the file.
            if (length == 0)
                return;
            if (++_pieces > MaxSparsePieces)
                throw ArchiveSafety.Oversized(name, $"its sparse files have more than {MaxSparsePieces:N0} pieces");
            pieces.Add(new Piece(offset, length));
        }

        /// <summary>The pieces have to be in order, inside the file, and together as long as the data stored.</summary>
        private void CheckPieces(List<Piece> pieces, long size, long stored)
        {
            long end = 0, total = 0;
            foreach (var (offset, length) in pieces)
            {
                if (offset < end || length < 0 || offset > size - length)
                    throw BadMap();
                end = offset + length;
                total += length;
            }
            if (size < 0 || total != stored)
                throw BadMap();
        }

        private Exception BadMap() => Damaged("the map of a sparse file makes no sense");

        // ───────── PAX headers ─────────

        /// <summary>The records of an extended header: "27 size=1234567\n", the length counting itself and the line end.</summary>
        private Extended ReadExtended(ReadOnlySpan<byte> data)
        {
            var result = new Extended();
            int major = 0, minor = 0;
            // A NUL ends it early: some writers count the padding in.
            while (data.Length > 0 && data[0] != 0)
            {
                var space = data.IndexOf((byte)' ');
                if (space <= 0 || !int.TryParse(data[..space], NumberStyles.None, CultureInfo.InvariantCulture, out var length)
                    || length <= space + 1 || length > data.Length || data[length - 1] != '\n')
                    throw Damaged("an extended header can't be read");
                var record = data[(space + 1)..(length - 1)];
                data = data[length..];
                var equals = record.IndexOf((byte)'=');
                if (equals <= 0)
                    throw Damaged("an extended header can't be read");
                var value = record[(equals + 1)..];
                switch (Encoding.ASCII.GetString(record[..equals]))
                {
                    case "path":
                        result.Path = Encoding.UTF8.GetString(value);
                        break;
                    case "linkpath":
                        result.Link = Encoding.UTF8.GetString(value);
                        break;
                    case "size":
                        result.Size = Decimal(value);
                        break;
                    case "mtime":
                        result.Modified = Time(value);
                        break;
                    case "GNU.sparse.major":
                        major = (int)Math.Min(Decimal(value), 1000);
                        break;
                    case "GNU.sparse.minor":
                        minor = (int)Math.Min(Decimal(value), 1000);
                        break;
                    case "GNU.sparse.name":
                        result.SparseName = Encoding.UTF8.GetString(value);
                        break;
                    case "GNU.sparse.size" or "GNU.sparse.realsize":
                        result.SparseSize = Decimal(value);
                        break;
                    case "GNU.sparse.numblocks":
                        result.SparseMap ??= [];
                        break;
                    case "GNU.sparse.offset" or "GNU.sparse.numbytes":
                        // Offset and length take turns.
                        (result.SparseMap ??= []).Add(Decimal(value));
                        break;
                    case "GNU.sparse.map":
                        result.SparseMap = [];
                        while (value.Length > 0)
                        {
                            var comma = value.IndexOf((byte)',');
                            result.SparseMap.Add(Decimal(comma < 0 ? value : value[..comma]));
                            value = comma < 0 ? [] : value[(comma + 1)..];
                        }
                        break;
                }
            }
            if ((major, minor) is not ((0, _) or (1, 0)))
                throw new NotSupportedException($"a sparse file of the PAX form {major}.{minor}");
            result.MapInData = major == 1;
            return result;
        }

        private long Decimal(ReadOnlySpan<byte> value) =>
            long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? number
                : throw Damaged("a number in an extended header can't be read");

        /// <summary>Seconds since 1970 with an optional fraction and sign; null for a time Windows and .NET don't have.</summary>
        private static DateTime? Time(ReadOnlySpan<byte> value) =>
            decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds)
            && Math.Abs(seconds) < 1e12m
                ? Time((long)Math.Floor(seconds), (long)((seconds - Math.Floor(seconds)) * TimeSpan.TicksPerSecond))
                : null;

        private static DateTime? Time(long seconds, long ticks) =>
            seconds is > -62_135_596_800 and < 253_402_300_800 - 86_400
                ? DateTime.UnixEpoch.AddTicks(seconds * TimeSpan.TicksPerSecond + ticks).ToLocalTime()
                : null;

        private Exception Damaged(string detail) => ArchiveSafety.Damaged(name, detail);
    }

    /// <summary>A name: up to the first NUL, in UTF-8.</summary>
    private static string Text(ReadOnlySpan<byte> field)
    {
        var end = field.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? field : field[..end]);
    }

    /// <summary>True when the header's checksum field matches its bytes (as unsigned or, as old tars wrote it, signed bytes).</summary>
    private static bool ChecksumMatches(ReadOnlySpan<byte> header)
    {
        if (Number(header.Slice(148, 8)) is not { } stored)
            return false;
        long unsigned = 0, signed = 0;
        for (var i = 0; i < header.Length; i++)
        {
            var b = i is >= 148 and < 156 ? (byte)' ' : header[i];
            unsigned += b;
            signed += (sbyte)b;
        }
        return stored == unsigned || stored == signed;
    }

    /// <summary>A numeric header field: octal digits (spaces and NULs around them), or big-endian binary after 0x80 or 0xFF (negative).</summary>
    private static long? Number(ReadOnlySpan<byte> field)
    {
        if (field[0] is 0x80 or 0xFF)
        {
            // Two's complement; the first byte only holds the flag and the sign.
            Int128 binary = field[0] == 0xFF ? -1 : 0;
            foreach (var b in field[1..])
                binary = binary << 8 | b;
            return binary < long.MinValue || binary > long.MaxValue ? null : (long)binary;
        }
        long value = 0;
        var digits = 0;
        foreach (var b in field)
        {
            if (b is >= (byte)'0' and <= (byte)'7')
            {
                if (value > long.MaxValue >> 3)
                    return null;
                value = value << 3 | (long)(b - '0');
                digits++;
            }
            else if (b is (byte)' ' or 0)
            {
                if (digits > 0)
                    break;
            }
            else
            {
                return null;
            }
        }
        return value;
    }

    /// <summary>A sparse file as a whole: the stored pieces at their places, zeros between and after them.</summary>
    private sealed class SparseStream(Stream stored, List<Piece> pieces, long size) : ReadOnlyDecoderStream
    {
        private long _position;
        private int _next;

        public override int Read(Span<byte> buffer)
        {
            while (_next < pieces.Count && _position == pieces[_next].Offset + pieces[_next].Length)
                _next++;
            var hole = (_next < pieces.Count ? pieces[_next].Offset : size) - _position;
            int count;
            if (hole > 0)
            {
                count = (int)Math.Min(buffer.Length, hole);
                buffer[..count].Clear();
            }
            else
            {
                if (_next == pieces.Count)
                    return 0;
                var left = pieces[_next].Offset + pieces[_next].Length - _position;
                count = stored.Read(buffer[..(int)Math.Min(buffer.Length, left)]);
            }
            _position += count;
            return count;
        }
    }
}
