// OpenZIM archive reader (major versions 5 and 6): header, MIME list, directory entries, redirects, metadata and
// compressed clusters (store, XZ/LZMA2 and Zstd). Every offset and length is checked against the file before reading,
// and decompression is bounded so a damaged or malicious ZIM cannot make Filee allocate unbounded memory.

using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using SharpCompress.Compressors.Xz;
using SharpCompress.Compressors.ZStandard;

namespace Filee.Engines.Ebooks.Zim;

/// <summary>One directory entry of a ZIM file (a "dirent").</summary>
/// <param name="Index">Index into the path pointer list; also used as a redirect target.</param>
/// <param name="Namespace">Single-character ZIM namespace, e.g. <c>A</c>, <c>I</c>, <c>M</c> or <c>-</c>.</param>
/// <param name="Path">Path within the namespace (UTF-8).</param>
/// <param name="Title">Display title (UTF-8; empty for most non-article entries).</param>
/// <param name="MimeIndex">Index into the MIME list, or <c>0xFFFF</c> for a redirect.</param>
/// <param name="ClusterNumber">Cluster index for normal entries.</param>
/// <param name="BlobNumber">Blob index inside the cluster for normal entries.</param>
/// <param name="RedirectIndex">Entry index for redirects.</param>
internal sealed record ZimEntry(
    int Index, char Namespace, string Path, string Title, int MimeIndex,
    uint ClusterNumber, uint BlobNumber, int RedirectIndex)
{
    /// <summary>Archive-wide key: namespace, slash and path.</summary>
    public string Key => $"{Namespace}/{Path}";

    /// <summary>Whether this entry points at another entry instead of holding content.</summary>
    public bool IsRedirect => MimeIndex == RedirectMime;

    /// <summary>Linktarget (0xFFFE) and deleted (0xFFFD) entries carry no blob.</summary>
    public bool HasBlob => MimeIndex < RedirectMime - 2;

    private const int RedirectMime = 0xFFFF;
}

/// <summary>Reads one ZIM file without modifying it. Not thread-safe; create one instance per conversion.</summary>
internal sealed class ZimArchive : IDisposable
{
    /// <summary>Above this, a ZIM needs hundreds of megabytes just for its directory, so Filee refuses it.</summary>
    internal const int MaxArticles = 500_000;

    /// <summary>Generous ceiling for one decompressed cluster (real Kiwix clusters are a few megabytes).</summary>
    internal const int MaxClusterBytes = 128 * 1024 * 1024;

    /// <summary>Generous ceiling for one blob, e.g. a large article or picture.</summary>
    internal const int MaxBlobBytes = 32 * 1024 * 1024;

    private const int HeaderSize = 80;
    private const uint Magic = 0x044D495A; // "ZIM\x04"
    private const int MaxMimeListBytes = 64 * 1024;
    private const int MaxDirentBytes = 8192;
    private const int MaxRedirects = 16;
    private const int ClusterCacheLimit = 4;
    private const long ClusterCacheBytesLimit = 64L * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, throwOnInvalidBytes: true);
    private static readonly UTF8Encoding LenientUtf8 = new(false);

    private readonly FileStream _file;
    private readonly long _length;
    private readonly ulong[] _clusterOffsets;
    private readonly long[] _clusterEnds;
    private readonly byte[] _clusterInfo;
    private readonly bool[] _extendedClusters;
    private readonly Dictionary<int, byte[]> _clusterCache = [];
    private long _clusterCacheBytes;
    private bool _disposed;

    private ZimArchive(FileStream file, ZimHeader header, IReadOnlyList<string> mimeTypes, ZimEntry[] entries,
        ulong[] clusterOffsets, long[] clusterEnds, byte[] clusterInfo, bool[] extendedClusters)
    {
        _file = file;
        _length = file.Length;
        _clusterOffsets = clusterOffsets;
        _clusterEnds = clusterEnds;
        _clusterInfo = clusterInfo;
        _extendedClusters = extendedClusters;
        Header = header;
        MimeTypes = mimeTypes;
        Entries = entries;
        ByKey = BuildKeyIndex(entries);
        Metadata = ReadMetadata(entries);
        Articles = SelectArticles(entries, header.MainPage, mimeTypes);
    }

    /// <summary>The parsed ZIM header (the last two fields are zero on very old archives).</summary>
    internal ZimHeader Header { get; }

    /// <summary>MIME strings indexed by a dirent's MIME number.</summary>
    internal IReadOnlyList<string> MimeTypes { get; }

    /// <summary>All directory entries, in path pointer order.</summary>
    internal ZimEntry[] Entries { get; }

    /// <summary>Directory entries by <see cref="ZimEntry.Key"/>. Duplicate keys keep the first entry.</summary>
    internal IReadOnlyDictionary<string, ZimEntry> ByKey { get; }

    /// <summary>Metadata from the <c>M</c> namespace (Title, Description, Language, …).</summary>
    internal IReadOnlyDictionary<string, string> Metadata { get; }

    /// <summary>HTML articles in reading order: the main page first, then titles alphabetically.</summary>
    internal IReadOnlyList<ZimEntry> Articles { get; }

    /// <summary>Number of HTML articles that carry their own content (not redirects).</summary>
    internal int HtmlArticleCount => Articles.Count;

    /// <summary>Opens and validates a ZIM file, refusing non-ZIM and unsupported files.</summary>
    /// <exception cref="ConversionRefusedException">Not a ZIM, unsupported version, or too many entries.</exception>
    /// <exception cref="InvalidDataException">The header, MIME list or directory is damaged or cut short.</exception>
    public static ZimArchive Open(string path, CancellationToken ct = default)
    {
        var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        try
        {
            return OpenCore(file, ct);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>Returns the MIME type without parameters such as <c>; charset=utf-8</c>.</summary>
    internal static string BaseMime(string mime)
    {
        var semi = mime.IndexOf(';');
        return (semi < 0 ? mime : mime[..semi]).Trim().ToLowerInvariant();
    }

    /// <summary>Resolves a redirect chain to its final entry, guarding against loops and invalid indices.</summary>
    internal bool TryResolve(ZimEntry entry, out ZimEntry target)
    {
        var current = entry;
        for (var depth = 0; depth < MaxRedirects; depth++)
        {
            if (!current.IsRedirect)
            {
                target = current;
                return true;
            }
            if (current.RedirectIndex < 0 || current.RedirectIndex >= Entries.Length)
                break;
            current = Entries[current.RedirectIndex];
        }
        target = entry;
        return false;
    }

    /// <summary>Finds an entry by its exact archive key (<c>namespace/path</c>), following redirects.</summary>
    internal bool TryResolveKey(string key, out ZimEntry target)
    {
        if (ByKey.TryGetValue(key, out var entry) && TryResolve(entry, out target))
            return true;
        target = null!;
        return false;
    }

    /// <summary>Reads the blob of an entry from its cluster, or null when the entry has no readable blob.</summary>
    /// <exception cref="InvalidDataException">The cluster is damaged or exceeds the decompression bounds.</exception>
    /// <exception cref="ConversionRefusedException">The cluster uses a compression Filee cannot read.</exception>
    internal byte[]? GetBlob(ZimEntry entry, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!entry.HasBlob || entry.ClusterNumber >= _clusterOffsets.Length)
            return null;
        var cluster = GetCluster((int)entry.ClusterNumber, ct);
        var width = _extendedClusters[entry.ClusterNumber] ? 8 : 4;
        var first = ReadOffset(cluster, 0, width);
        if (first < (ulong)(2 * width) || first > (ulong)cluster.Length || first % (ulong)width != 0)
            throw Damaged("cluster offset table is invalid");
        var count = (int)(first / (ulong)width);
        if (entry.BlobNumber + 1 >= count)
            throw Damaged("blob index is out of range");
        var start = ReadOffset(cluster, (int)entry.BlobNumber, width);
        var end = ReadOffset(cluster, (int)entry.BlobNumber + 1, width);
        if (start < first || end < start || end > (ulong)cluster.Length)
            throw Damaged("blob offsets are out of order or past the end of the cluster");
        var size = (int)(end - start);
        if (size > MaxBlobBytes)
            throw new ConversionRefusedException("error.zim_too_large", $"{size:N0} bytes in one blob");
        var blob = new byte[size];
        Buffer.BlockCopy(cluster, (int)start, blob, 0, size);
        return blob;
    }

    /// <summary>Reads a metadata text value, or null when absent.</summary>
    internal string? MetadataText(string name) => Metadata.GetValueOrDefault(name);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _clusterCache.Clear();
        _file.Dispose();
    }

    private static ZimArchive OpenCore(FileStream file, CancellationToken ct)
    {
        var length = file.Length;
        if (length < 72)
            throw new ConversionRefusedException("error.zim_not_zim");
        var head = new byte[HeaderSize];
        file.ReadExactly(head, 0, (int)Math.Min(HeaderSize, length));
        if (BinaryPrimitives.ReadUInt32LittleEndian(head) != Magic)
            throw new ConversionRefusedException("error.zim_not_zim");
        var major = BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(4));
        if (major is not (5 or 6))
            throw new ConversionRefusedException("error.zim_unsupported_version",
                $"{major}.{BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(6))}");
        var header = new ZimHeader(
            major,
            BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(6)),
            BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(24)),
            BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(28)),
            BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(32)),
            BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(40)),
            BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(48)),
            BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(56)),
            BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(64)),
            length >= HeaderSize ? BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(68)) : uint.MaxValue,
            length >= HeaderSize ? BinaryPrimitives.ReadUInt64LittleEndian(head.AsSpan(72)) : 0);
        ValidateHeader(header, length);

        var mimeListEnd = FindMimeListEnd(file, header, length);
        var mimes = ReadMimeTypes(file, header.MimeListPos, mimeListEnd, ct);
        var entries = ReadEntries(file, header, length, mimes.Count, ct);
        var (offsets, ends, info, extended) = ReadClusterOffsets(file, header, length, ct);
        ValidateClusterOffsetTables(file, offsets, ends, info, extended, ct);
        return new ZimArchive(file, header, mimes, entries, offsets, ends, info, extended);
    }

    /// <summary>
    /// Checks every cluster's offset table without decompressing the blob bodies: a corrupt cluster Filee never
    /// needs to read is still an invalid ZIM. Only the table itself (a few kilobytes) is decoded.
    /// </summary>
    private static void ValidateClusterOffsetTables(FileStream file, ulong[] offsets, long[] ends, byte[] info,
        bool[] extended, CancellationToken ct)
    {
        for (var i = 0; i < offsets.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var width = extended[i] ? 8 : 4;
            var start = (long)offsets[i] + 1;
            var length = ends[i] - start;
            if (length < width)
                throw Damaged($"cluster {i} is cut short");
            using Stream stream = (info[i] & 0x0F) switch
            {
                0 or 1 => new SubStream(file, start, length),
                4 => new XZStream(new SubStream(file, start, length)),
                5 => new DecompressionStream(new SubStream(file, start, length), leaveOpen: false),
                _ => throw new ConversionRefusedException("error.zim_unsupported_compression", $"cluster compression {info[i] & 0x0F}"),
            };
            try
            {
                var first = ReadStreamOffset(stream, width);
                if (first < (ulong)(2 * width) || first % (ulong)width != 0 || first > MaxClusterBytes)
                    throw Damaged($"cluster {i} has an invalid offset table size");
                var count = (int)(first / (ulong)width);
                var previous = first;
                for (var j = 1; j < count; j++)
                {
                    var at = ReadStreamOffset(stream, width);
                    if (at < previous || at > MaxClusterBytes)
                        throw Damaged($"cluster {i} has out-of-order blob offsets");
                    previous = at;
                }
                if ((info[i] & 0x0F) is 0 or 1 && previous > (ulong)length)
                    throw Damaged($"cluster {i} ends past the stored cluster data");
            }
            catch (EndOfStreamException)
            {
                throw Damaged($"cluster {i} offset table is cut short");
            }
            catch (InvalidDataException)
            {
                throw Damaged($"cluster {i} could not be decompressed");
            }
        }
    }

    /// <summary>Compares two UTF-8 paths by Unicode scalar value, which matches ZIM's byte sort order.</summary>
    private static int CompareUtf8Order(string a, string b)
    {
        var ia = 0;
        var ib = 0;
        while (ia < a.Length && ib < b.Length)
        {
            Rune.DecodeFromUtf16(a.AsSpan(ia), out var ra, out var ca);
            Rune.DecodeFromUtf16(b.AsSpan(ib), out var rb, out var cb);
            if (ra.Value != rb.Value)
                return ra.Value.CompareTo(rb.Value);
            ia += ca;
            ib += cb;
        }
        return (a.Length - ia).CompareTo(b.Length - ib);
    }

    private static ulong ReadStreamOffset(Stream stream, int width)
    {
        Span<byte> bytes = stackalloc byte[8];
        stream.ReadExactly(bytes[..width]);
        return width == 8 ? BinaryPrimitives.ReadUInt64LittleEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    }

    /// <summary>A read-only window of a file, so stream decompressors never read past one cluster.</summary>
    private sealed class SubStream(FileStream file, long start, long length) : Stream
    {
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var left = length - _position;
            if (left <= 0)
                return 0;
            file.Position = start + _position;
            var read = file.Read(buffer, offset, (int)Math.Min(count, left));
            _position += read;
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static void ValidateHeader(ZimHeader h, long length)
    {
        if (h.MimeListPos is not (72 or 80))
            throw Damaged("mime list position must be 72 or 80");
        if (h.ArticleCount == 0 || h.ClusterCount == 0)
            throw Damaged("the ZIM has no articles or clusters");
        if (h.ClusterCount > h.ArticleCount)
            throw Damaged("cluster count exceeds article count");
        if (h.ArticleCount > MaxArticles)
            throw new ConversionRefusedException("error.zim_too_many_entries", $"{h.ArticleCount:N0} articles");
        if (h.PathPtrPos < h.MimeListPos || h.ClusterPtrPos < h.MimeListPos)
            throw Damaged("pointer list overlaps the header");
        if (h.TitleIdxPos != ulong.MaxValue && h.TitleIdxPos < h.MimeListPos)
            throw Damaged("title index overlaps the header");
        if (h.ChecksumPos != 0 && (h.ChecksumPos < h.MimeListPos || h.ChecksumPos + 16 > (ulong)length))
            throw Damaged("checksum position is out of bounds");
        if (h.PathPtrPos + (ulong)h.ArticleCount * 8 > (ulong)length
            || h.ClusterPtrPos + (ulong)h.ClusterCount * 8 > (ulong)length)
            throw Damaged("pointer lists are cut short");
    }

    private static long FindMimeListEnd(FileStream file, ZimHeader h, long length)
    {
        var end = Math.Min(h.PathPtrPos, h.ClusterPtrPos);
        if (h.TitleIdxPos != ulong.MaxValue)
            end = Math.Min(end, h.TitleIdxPos);
        if (h.ArticleCount > 0)
            end = Math.Min(end, ReadU64(file, h.PathPtrPos));
        if (h.ClusterCount > 0)
            end = Math.Min(end, ReadU64(file, h.ClusterPtrPos));
        end = Math.Min(end, h.MimeListPos + MaxMimeListBytes);
        if (end <= h.MimeListPos || end > (ulong)length)
            throw Damaged("mime list end is out of bounds");
        return (long)end;
    }

    private static IReadOnlyList<string> ReadMimeTypes(FileStream file, ulong pos, long end, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var bytes = new byte[end - (long)pos];
        file.Position = (long)pos;
        file.ReadExactly(bytes);
        var mimes = new List<string>();
        var start = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] != 0)
                continue;
            if (i == start)
                return mimes.AsReadOnly();
            try
            {
                mimes.Add(Utf8.GetString(bytes, start, i - start));
            }
            catch (DecoderFallbackException)
            {
                throw Damaged("mime list is not valid UTF-8");
            }
            start = i + 1;
        }
        throw Damaged("mime list is not terminated");
    }

    private static ZimEntry[] ReadEntries(FileStream file, ZimHeader h, long length, int mimeCount, CancellationToken ct)
    {
        var ptrs = new byte[(long)h.ArticleCount * 8];
        file.Position = (long)h.PathPtrPos;
        file.ReadExactly(ptrs);
        var entries = new ZimEntry[h.ArticleCount];
        for (var i = 0; i < entries.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var offset = BinaryPrimitives.ReadUInt64LittleEndian(ptrs.AsSpan(i * 8));
            entries[i] = ReadEntry(file, offset, i, h, length, mimeCount);
            if (i > 0)
            {
                var ns = entries[i].Namespace.CompareTo(entries[i - 1].Namespace);
                if (ns < 0 || ns == 0 && CompareUtf8Order(entries[i].Path, entries[i - 1].Path) <= 0)
                    throw Damaged("directory entries are not sorted by namespace and path");
            }
        }
        return entries;
    }

    private static ZimEntry ReadEntry(FileStream file, ulong offsetU64, int index, ZimHeader h, long length, int mimeCount)
    {
        if (offsetU64 >= (ulong)length)
            throw Damaged("dirent offset is past the end of the file");
        var offset = (long)offsetU64;
        var window = (int)Math.Min(MaxDirentBytes, length - offset);
        if (window < 8)
            throw Damaged("dirent is cut short");
        var buffer = new byte[window];
        file.Position = offset;
        file.ReadExactly(buffer);
        var mime = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(0));
        var extraLen = buffer[2];
        var ns = (char)buffer[3];
        var q = 8;
        uint cluster = 0;
        uint blob = 0;
        var redirect = -1;
        if (mime == 0xFFFF)
        {
            if (q + 4 > window)
                throw Damaged("redirect dirent is cut short");
            redirect = (int)BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(q));
            q += 4;
        }
        else if (mime < 0xFFFD)
        {
            if (mime >= mimeCount)
                throw Damaged($"dirent references unknown MIME type {mime}");
            if (q + 8 > window)
                throw Damaged("article dirent is cut short");
            cluster = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(q));
            blob = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(q + 4));
            q += 8;
            if (cluster >= h.ClusterCount)
                throw Damaged("dirent references a cluster outside the cluster list");
        }
        if (extraLen > window - q)
            throw Damaged("dirent extra fields are cut short");
        var stringsEnd = window - extraLen;
        var pathEnd = Array.IndexOf(buffer, (byte)0, q, stringsEnd - q);
        if (pathEnd < 0)
            throw Damaged("dirent path is not terminated");
        var titleStart = pathEnd + 1;
        var titleEnd = Array.IndexOf(buffer, (byte)0, titleStart, stringsEnd - titleStart);
        if (titleEnd < 0)
            throw Damaged("dirent title is not terminated");
        try
        {
            return new ZimEntry(index, ns, Utf8.GetString(buffer, q, pathEnd - q),
                Utf8.GetString(buffer, titleStart, titleEnd - titleStart), mime, cluster, blob, redirect);
        }
        catch (DecoderFallbackException)
        {
            throw Damaged("dirent is not valid UTF-8");
        }
    }

    private static (ulong[] Offsets, long[] Ends, byte[] Info, bool[] Extended) ReadClusterOffsets(
        FileStream file, ZimHeader h, long length, CancellationToken ct)
    {
        var bytes = new byte[(long)h.ClusterCount * 8];
        file.Position = (long)h.ClusterPtrPos;
        file.ReadExactly(bytes);
        var offsets = new ulong[h.ClusterCount];
        var limit = h.ChecksumPos != 0 ? h.ChecksumPos : (ulong)length;
        for (var i = 0; i < offsets.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var at = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(i * 8));
            if (at < h.MimeListPos || at + 1 >= limit || at >= (ulong)length)
                throw Damaged("cluster offset is out of bounds");
            offsets[i] = at;
        }
        var info = new byte[h.ClusterCount];
        for (var i = 0; i < offsets.Length; i++)
        {
            file.Position = (long)offsets[i];
            var flag = file.ReadByte();
            if (flag < 0)
                throw Damaged("cluster info byte is missing");
            if ((flag & 0x0F) is not (0 or 1 or 4 or 5))
                throw new ConversionRefusedException("error.zim_unsupported_compression", $"cluster compression {flag & 0x0F}");
            info[i] = (byte)flag;
        }
        var sorted = offsets.Distinct().Order().ToArray();
        var ends = new long[sorted.Length];
        for (var i = 0; i < sorted.Length - 1; i++)
            ends[i] = (long)sorted[i + 1];
        ends[^1] = (long)limit;
        var map = new Dictionary<ulong, long>(sorted.Length);
        for (var i = 0; i < sorted.Length; i++)
            map[sorted[i]] = ends[i];
        return (offsets, offsets.Select(o => map[o]).ToArray(), info, info.Select(b => (b & 0x10) != 0).ToArray());
    }

    private byte[] GetCluster(int index, CancellationToken ct)
    {
        if (_clusterCache.TryGetValue(index, out var cached))
            return cached;
        var offset = (long)_clusterOffsets[index];
        var end = _clusterEnds[index];
        if (end <= offset + 1 || end > _length)
            throw Damaged("cluster range is invalid");
        var compressed = new byte[end - offset - 1];
        _file.Position = offset + 1;
        _file.ReadExactly(compressed);
        var compression = _clusterInfo[index] & 0x0F;
        // Compression 0 and 1 both mean stored; 4 is XZ (LZMA2), 5 is Zstd; 2 (zlib) and 3 (bzip2) are obsolete.
        if (compression is not (0 or 1 or 4 or 5))
            throw new ConversionRefusedException("error.zim_unsupported_compression", $"cluster compression {compression}");
        var cluster = DecompressCluster(compressed, compression, _extendedClusters[index], ct);
        if (_clusterCache.Count >= ClusterCacheLimit || _clusterCacheBytes + cluster.Length > ClusterCacheBytesLimit)
        {
            _clusterCache.Clear();
            _clusterCacheBytes = 0;
        }
        _clusterCache[index] = cluster;
        _clusterCacheBytes += cluster.Length;
        return cluster;
    }

    private static byte[] DecompressCluster(byte[] compressed, int compression, bool extended, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (compression is 0 or 1)
        {
            if (compressed.Length > MaxClusterBytes)
                throw new ConversionRefusedException("error.zim_too_large", "stored cluster exceeds the size limit");
            return compressed;
        }
        using var input = new MemoryStream(compressed, writable: false);
        using Stream decoder = compression == 4 ? new XZStream(input) : new DecompressionStream(input, leaveOpen: false);
        using var output = new MemoryStream();
        var buffer = new byte[1 << 16];
        int read;
        while ((read = decoder.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (output.Length + read > MaxClusterBytes)
                throw new ConversionRefusedException("error.zim_too_large", "decompressed cluster exceeds the size limit");
            output.Write(buffer, 0, read);
        }
        var cluster = output.ToArray();
        var width = extended ? 8 : 4;
        if (cluster.Length < width)
            throw Damaged("decompressed cluster is cut short");
        var first = ReadOffset(cluster, 0, width);
        if (first < (ulong)(2L * width) || first > (ulong)cluster.Length || first % (ulong)width != 0)
            throw Damaged("cluster offset table is invalid");
        return cluster;
    }

    private static ulong ReadOffset(byte[] data, int blobIndex, int width) =>
        width == 8 ? BinaryPrimitives.ReadUInt64LittleEndian(data.AsSpan(blobIndex * 8))
                   : BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(blobIndex * 4));

    private static ulong ReadU64(FileStream file, ulong pos)
    {
        var bytes = new byte[8];
        file.Position = (long)pos;
        file.ReadExactly(bytes);
        return BinaryPrimitives.ReadUInt64LittleEndian(bytes);
    }

    private static IReadOnlyDictionary<string, ZimEntry> BuildKeyIndex(ZimEntry[] entries)
    {
        var map = new Dictionary<string, ZimEntry>(entries.Length, StringComparer.Ordinal);
        foreach (var entry in entries)
            map.TryAdd(entry.Key, entry);
        return new ReadOnlyDictionary<string, ZimEntry>(map);
    }

    private IReadOnlyDictionary<string, string> ReadMetadata(ZimEntry[] entries)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry.Namespace != 'M' || entry.Path.StartsWith("Illustration_", StringComparison.Ordinal))
                continue;
            var blob = GetBlob(entry, CancellationToken.None);
            if (blob is null || blob.Length == 0 || blob.Length > 8192)
                continue;
            // A metadata blob is "<name>=<value>"; older writers leave the name empty ("=<value>").
            var text = LenientUtf8.GetString(blob).Trim();
            var equals = text.IndexOf('=');
            if (equals >= 0)
                text = text[(equals + 1)..].Trim();
            if (text.Length > 0)
                map.TryAdd(entry.Path, text);
        }
        return new ReadOnlyDictionary<string, string>(map);
    }

    private static IReadOnlyList<ZimEntry> SelectArticles(ZimEntry[] entries, uint mainPage, IReadOnlyList<string> mimeTypes)
    {
        var articles = new List<ZimEntry>();
        foreach (var entry in entries)
        {
            if (!entry.HasBlob || entry.Namespace is 'M' or 'X' or 'S' or 'I')
                continue;
            var mime = entry.MimeIndex < mimeTypes.Count ? BaseMime(mimeTypes[entry.MimeIndex]) : "";
            if (mime is "text/html" or "application/xhtml+xml")
                articles.Add(entry);
        }
        articles.Sort((a, b) =>
        {
            var byTitle = StringComparer.OrdinalIgnoreCase.Compare(a.Title, b.Title);
            return byTitle != 0 ? byTitle : StringComparer.Ordinal.Compare(a.Key, b.Key);
        });
        if (mainPage < entries.Length)
        {
            var main = entries[mainPage];
            if (main.IsRedirect && main.RedirectIndex >= 0 && main.RedirectIndex < entries.Length)
                main = entries[main.RedirectIndex];
            if (main.HasBlob && main.Namespace is not ('M' or 'X' or 'S' or 'I') && articles.Remove(main))
                articles.Insert(0, main);
        }
        return articles.AsReadOnly();
    }

    internal static InvalidDataException Damaged(string detail) => new("The ZIM file is damaged: " + detail);

    /// <summary>The fields of a ZIM header, shared by all versions Filee reads.</summary>
    internal sealed record ZimHeader(
        ushort MajorVersion, ushort MinorVersion, uint ArticleCount, uint ClusterCount,
        ulong PathPtrPos, ulong TitleIdxPos, ulong ClusterPtrPos, ulong MimeListPos,
        uint MainPage, uint LayoutPage, ulong ChecksumPos);
}
