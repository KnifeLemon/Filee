// The copy "Remove location" and "Remove everything" write, planned before anything is written: which parts of the file
// it keeps, in order, and what goes between or over them. The parts are read from the file only while the copy is
// written, so a large file is streamed; only metadata blocks are held, each up to a limit. What the plan learns on the
// way (a place found, a second picture, data Filee can't look into) is what the Metadata window says about the file, and
// planning the finished copy again is how it is checked.

namespace Filee.Engines.Metadata;

internal enum RemovalMode
{
    /// <summary>Every field that says where the file was made.</summary>
    Location,

    /// <summary>All metadata but the orientation and the colour profile.</summary>
    Everything,
}

/// <summary>A run of bytes in the file.</summary>
internal readonly record struct FileRange(long Start, long Length)
{
    public long End => Start + Length;

    public bool Overlaps(FileRange other) => Length > 0 && other.Length > 0 && Start < other.End && other.Start < End;
}

internal sealed class CleanPlan(ByteWindow file, RemovalMode mode, CancellationToken cancellationToken)
{
    /// <summary>The largest metadata block held in memory, packed or unpacked: cameras write some hundred KB.</summary>
    internal const int MaxBlock = 16 * 1024 * 1024;

    /// <summary>The most metadata read altogether: a file can have any number of blocks.</summary>
    internal const long MaxRead = 128L * 1024 * 1024;

    /// <summary>The most segments, chunks or parts of a file: past it, it is no picture anyone made.</summary>
    internal const int MaxPieces = 1_000_000;

    private const int CopyBuffer = 256 * 1024;

    /// <summary>A part of the copy: a range of the file, or bytes of its own.</summary>
    private readonly record struct Part(FileRange Range, byte[]? Bytes)
    {
        public long Length => Bytes?.Length ?? Range.Length;
    }

    /// <summary>What <see cref="Undo"/> goes back to.</summary>
    public readonly record struct Marked(int Overlays, bool FoundPlace);

    private readonly List<Part> _parts = [];
    private readonly List<(long Start, byte[] Bytes)> _overlays = [];
    private readonly List<FileRange> _picture = [];
    private long _read;

    public ByteWindow File => file;
    public bool Everything => mode == RemovalMode.Everything;

    /// <summary>A place was found; the plan takes it out.</summary>
    public bool FoundPlace { get; set; }

    /// <summary>
    /// The file holds a video or another picture beside its own, with metadata of its own (a Motion Photo, MPF, a gain
    /// map, a Samsung trailer).
    /// </summary>
    public bool HoldsMore { get; set; }

    /// <summary>
    /// The file holds data that can say a place and that Filee can't look into: a camera's maker notes, a C2PA
    /// manifest, segments and chunks of a maker's own, unknown data after the picture.
    /// </summary>
    public bool HoldsUnseen { get; set; }

    /// <summary>How the picture is to be turned (EXIF's Orientation, 1 to 8), kept by Remove everything.</summary>
    public int? Orientation { get; set; }

    /// <summary>The same in XMP, kept there.</summary>
    public int? XmpOrientation { get; set; }

    public CancellationToken Cancellation => cancellationToken;

    public void Check() => cancellationToken.ThrowIfCancellationRequested();

    /// <summary>
    /// <paramref name="length"/> bytes of the file, held in memory. Refuses the file when they aren't all there or are
    /// more than a metadata block takes.
    /// </summary>
    public byte[] Read(long offset, long length)
    {
        Take(length, length);
        // Before the memory for it: a length is only a claim.
        if (!file.Holds(offset, length))
            throw EndsTooSoon();
        var bytes = new byte[length];
        Fill(offset, bytes);
        return bytes;
    }

    /// <summary>
    /// Counts <paramref name="length"/> more bytes of metadata, of a block of <paramref name="block"/> so far; refuses
    /// the file past the limits.
    /// </summary>
    public void Take(long length, long block)
    {
        if (length < 0 || block > MaxBlock || (_read += length) > MaxRead)
            throw new MetadataRefusedException("The file holds more metadata than Filee takes in.");
    }

    /// <summary>Fills <paramref name="into"/> from the file, or refuses it.</summary>
    public void Fill(long offset, Span<byte> into)
    {
        if (!file.TryRead(offset, into))
            throw EndsTooSoon();
    }

    /// <summary>The next part of the copy: this range of the file, with what was written over it.</summary>
    /// <param name="picture">It is the picture itself (<see cref="Picture"/>).</param>
    public void Keep(long start, long length, bool picture = false)
    {
        if (length <= 0)
            return;
        if (!file.Holds(start, length))
            throw EndsTooSoon();
        if (picture)
            Picture(start, length);
        if (_parts.Count > 0 && _parts[^1] is { Bytes: null } last && last.Range.End == start)
            _parts[^1] = new Part(last.Range with { Length = last.Range.Length + length }, null);
        else
            Add(new Part(new FileRange(start, length), null));
    }

    /// <summary>The next part of the copy: these bytes.</summary>
    public void Put(byte[] bytes)
    {
        if (bytes.Length > 0)
            Add(new Part(default, bytes));
    }

    private void Add(Part part)
    {
        if (_parts.Count >= MaxPieces)
            throw InTooManyPieces();
        _parts.Add(part);
    }

    /// <summary>Marks a range as the picture itself: the copy must hold the same bytes for it.</summary>
    public void Picture(long start, long length)
    {
        if (_picture.Count > 0 && _picture[^1].End == start)
            _picture[^1] = _picture[^1] with { Length = _picture[^1].Length + length };
        else if (_picture.Count >= MaxPieces)
            throw InTooManyPieces();
        else if (length > 0)
            _picture.Add(new FileRange(start, length));
    }

    /// <summary>
    /// Writes <paramref name="bytes"/> over the file's at <paramref name="start"/> wherever that range is kept: nothing
    /// moves, so whatever counts from there (MPF, a Motion Photo, HEIF items) stays right.
    /// </summary>
    public void Overwrite(long start, byte[] bytes)
    {
        if (bytes.Length > 0)
            _overlays.Add((start, bytes));
    }

    public Marked Mark() => new(_overlays.Count, FoundPlace);

    /// <summary>Drops what was written over the file, and the place found, since <paramref name="mark"/>.</summary>
    public void Undo(Marked mark)
    {
        _overlays.RemoveRange(mark.Overlays, _overlays.Count - mark.Overlays);
        FoundPlace = mark.FoundPlace;
    }

    /// <summary>
    /// Puts what was written over the file into its parts. Refuses two writes to one place, or one across the edge of a
    /// part. The parts are in the file's order.
    /// </summary>
    public void Finish()
    {
        if (_overlays.Count == 0)
            return;
        _overlays.Sort((a, b) => a.Start.CompareTo(b.Start));
        for (var i = 1; i < _overlays.Count; i++)
        {
            if (_overlays[i - 1].Start + _overlays[i - 1].Bytes.Length > _overlays[i].Start)
                throw new MetadataRefusedException("Two of the file's metadata blocks share their place.");
        }
        var parts = _parts.ToArray();
        _parts.Clear();
        var next = 0;
        foreach (var part in parts)
        {
            if (part.Bytes is not null)
            {
                Add(part);
                continue;
            }
            var at = part.Range.Start;
            while (next < _overlays.Count && _overlays[next].Start < at)
                next++;
            for (; next < _overlays.Count && _overlays[next].Start < part.Range.End; next++)
            {
                var (start, bytes) = _overlays[next];
                if (start + bytes.Length > part.Range.End)
                    throw new MetadataRefusedException("A metadata block runs past its place.");
                if (start > at)
                    Add(new Part(new FileRange(at, start - at), null));
                Add(new Part(default, bytes));
                at = start + bytes.Length;
            }
            if (at < part.Range.End)
                Add(new Part(new FileRange(at, part.Range.End - at), null));
        }
        _overlays.Clear();
    }

    /// <summary>The copy would be the file, byte for byte: there is nothing left to take out.</summary>
    public bool ChangesNothing()
    {
        long at = 0;
        foreach (var part in _parts)
        {
            Check();
            if (part.Bytes is { } bytes)
            {
                var there = new byte[bytes.Length];
                if (!file.TryRead(at, there) || !there.AsSpan().SequenceEqual(bytes))
                    return false;
            }
            else if (part.Range.Start != at)
            {
                return false;
            }
            at += part.Length;
        }
        return at == file.Length;
    }

    /// <summary>Writes the copy; <paramref name="progress"/> from 0 to 1.</summary>
    public void WriteTo(Stream output, IProgress<double>? progress = null)
    {
        var total = Math.Max(1, _parts.Sum(p => p.Length));
        long written = 0;
        var buffer = new byte[CopyBuffer];
        foreach (var part in _parts)
        {
            Check();
            if (part.Bytes is { } bytes)
            {
                output.Write(bytes);
                written += bytes.Length;
                continue;
            }
            for (var at = part.Range.Start; at < part.Range.End;)
            {
                Check();
                var block = buffer.AsSpan(0, (int)Math.Min(buffer.Length, part.Range.End - at));
                Fill(at, block);
                output.Write(block);
                at += block.Length;
                written += block.Length;
                if (block.Length == buffer.Length)
                    progress?.Report((double)written / total);
            }
        }
    }

    /// <summary>The picture's own bytes are the same in both files.</summary>
    public bool SamePictureAs(CleanPlan other)
    {
        if (_picture.Sum(r => r.Length) != other._picture.Sum(r => r.Length))
            return false;
        byte[] mine = new byte[CopyBuffer], theirs = new byte[CopyBuffer];
        int i = 0, j = 0;
        long a = 0, b = 0;
        while (i < _picture.Count && j < other._picture.Count)
        {
            Check();
            var length = (int)Math.Min(CopyBuffer, Math.Min(_picture[i].Length - a, other._picture[j].Length - b));
            Fill(_picture[i].Start + a, mine.AsSpan(0, length));
            other.Fill(other._picture[j].Start + b, theirs.AsSpan(0, length));
            if (!mine.AsSpan(0, length).SequenceEqual(theirs.AsSpan(0, length)))
                return false;
            if ((a += length) == _picture[i].Length)
                (i, a) = (i + 1, 0);
            if ((b += length) == other._picture[j].Length)
                (j, b) = (j + 1, 0);
        }
        return true;
    }

    private static MetadataRefusedException EndsTooSoon() => new("The file ends too soon.");

    private static MetadataRefusedException InTooManyPieces() => new("The file is in too many pieces.");
}

/// <summary>A metadata block that lies in one or more ranges of the file (JPEG segments, HEIF extents).</summary>
internal sealed class BlockInFile(IReadOnlyList<FileRange> ranges)
{
    public IReadOnlyList<FileRange> Ranges => ranges;

    public long Length { get; } = ranges.Sum(r => r.Length);

    public byte[] Read(CleanPlan plan)
    {
        if (ranges.Count == 1)
            return plan.Read(ranges[0].Start, ranges[0].Length);
        plan.Take(0, Length);
        using var all = new MemoryStream();
        foreach (var range in ranges)
            all.Write(plan.Read(range.Start, range.Length));
        return all.ToArray();
    }

    /// <summary>Writes <paramref name="block"/>, of the same length, over the ranges it came from.</summary>
    public void Overwrite(CleanPlan plan, byte[] block)
    {
        var at = 0;
        foreach (var range in ranges)
        {
            plan.Overwrite(range.Start, block.AsSpan(at, (int)range.Length).ToArray());
            at += (int)range.Length;
        }
    }
}
