// Reads Inno Setup installers (.exe) without running them: the loader's offset table, the compressed setup-0 header
// block and file table, the file-location table, and the setup-1 chunks (stored, zlib, bzip2, LZMA, LZMA2 or zstd).
// Every file keeps its destination folders; hashes are checked before a file is kept. The format layouts follow
// Inno Setup's published setup data (5.5.7 through 7.1.1 tested). Encrypted installers and split-disk data are refused.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Microsoft.Extensions.Logging;
using SharpCompress.Compressors.LZMA;
using SharpCompress.Compressors.ZStandard;

namespace Filee.Engines.Archives;

/// <summary>Reads files from Inno Setup installers without executing their setup program.</summary>
internal static class InnoPackage
{
    private const int MaxMetadataBlock = 256 * 1024 * 1024;
    private static readonly byte[] ChunkMark = [0x7A, 0x6C, 0x62, 0x1A];
    private static readonly InnoVersion Minimum = new(5, 5, 7, 0);
    private static readonly InnoVersion Maximum = new(7, 2, 0, 0);

    private sealed record FileEntry(string SourceFilename, string DestName, int LocationEntry, int FileType);

    private sealed record LocationEntry(
        int FirstSlice,
        int LastSlice,
        long StartOffset,
        long ChunkSuboffset,
        long OriginalSize,
        long ChunkCompressedSize,
        byte[] Checksum,
        bool Compressed,
        bool Encrypted,
        bool CallOptimized);

    private sealed record PlannedFile(LocationEntry Location, string Destination);

    private readonly record struct ChunkKey(int FirstSlice, long StartOffset, long CompressedSize, bool Compressed);

    private readonly record struct InnoVersion(int Major, int Minor, int Revision, int Build)
    {
        public static bool operator >=(InnoVersion left, InnoVersion right) => left.CompareTo(right) >= 0;
        public static bool operator <=(InnoVersion left, InnoVersion right) => left.CompareTo(right) <= 0;
        public static bool operator <(InnoVersion left, InnoVersion right) => left.CompareTo(right) < 0;
        public static bool operator >(InnoVersion left, InnoVersion right) => left.CompareTo(right) > 0;
        public int CompareTo(InnoVersion other) =>
            (Major, Minor, Revision, Build).CompareTo((other.Major, other.Minor, other.Revision, other.Build));
    }

    public static void Extract(string installerPath, string targetDirectory, string scratchRoot,
        Func<string, long>? streamLimit, ILogger? logger, CancellationToken cancellationToken)
    {
        var archiveName = Path.GetFileName(installerPath);
        var offsets = InstallerFormat.ReadInnoOffsetTable(installerPath)
                      ?? throw new ConversionRefusedException("error.installer_unreadable");
        if (offsets.Offset1 <= 0)
            throw new ConversionRefusedException("error.installer_unreadable", "split installer data is not supported");
        using var file = new FileStream(installerPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        var length = file.Length;
        if (offsets.Offset0 < 0 || offsets.Offset0 > length - 64 || offsets.Offset1 >= length)
            throw Unreadable(archiveName);

        var versionText = ReadAt(file, offsets.Offset0, 64);
        var (version, unicode) = ParseVersion(versionText, archiveName);
        if (!unicode || version < Minimum || version > Maximum)
            throw new ConversionRefusedException("error.installer_unreadable",
                Encoding.ASCII.GetString(versionText).TrimEnd('\0'));

        var position = offsets.Offset0 + 64;
        if (version >= new InnoVersion(6, 5, 0, 0))
        {
            var encryption = ReadAt(file, position, 53);
            if (Crc32.Compute(encryption.AsSpan(4, 49)) != BinaryPrimitives.ReadUInt32LittleEndian(encryption))
                throw Unreadable(archiveName);
            if (encryption[4] != 0)
                throw new ConversionRefusedException("error.installer_encrypted");
            position += 53;
        }

        var bigBlocks = version >= new InnoVersion(6, 7, 0, 0);
        var headerBlock = ReadMetadataBlock(file, ref position, bigBlocks, archiveName, cancellationToken);
        var header = new InnoReader(headerBlock, archiveName);
        var compressMethod = ParseHeader(header, version, out var counts, out var fileCount, out var locationCount);
        if (compressMethod > 5)
            throw new ConversionRefusedException("error.installer_unreadable", $"compression method {compressMethod}");
        var files = ParseFileEntries(header, version, counts, fileCount);
        var locationBlock = ReadMetadataBlock(file, ref position, bigBlocks, archiveName, cancellationToken);
        var locations = ParseLocations(locationBlock, version, locationCount, archiveName);

        var setup1End = offsets.Offset0 > offsets.Offset1 ? offsets.Offset0 : length;
        var planned = new List<PlannedFile>();
        var skipped = 0;
        long totalBytes = 0;
        foreach (var entry in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.FileType != 0)
                continue;
            if (entry.LocationEntry < 0 || entry.LocationEntry >= locations.Count)
            {
                skipped++;
                continue;
            }
            var location = locations[entry.LocationEntry];
            if (location.FirstSlice != location.LastSlice)
            {
                skipped++;
                continue;
            }
            if (location.Encrypted)
                throw new ConversionRefusedException("error.installer_encrypted");
            var relative = RelativeFromDestName(entry.DestName);
            if (relative.Length == 0)
            {
                skipped++;
                continue;
            }
            var destination = ArchiveSafety.ResolveEntryPath(targetDirectory, relative, archiveName);
            if (!FitsInSetup1(location, offsets.Offset1, setup1End))
                throw Unreadable(archiveName);
            try
            {
                totalBytes = checked(totalBytes + location.OriginalSize);
            }
            catch (OverflowException)
            {
                throw Unreadable(archiveName);
            }
            planned.Add(new PlannedFile(location, destination));
        }
        if (planned.Count == 0)
            throw new ConversionRefusedException("error.installer_no_files");
        if (planned.Count > ArchiveSafety.MaxEntries)
            throw ArchiveSafety.Damaged(archiveName, "too many files");
        ArchiveSafety.EnsureRoom(totalBytes, targetDirectory, archiveName);

        Directory.CreateDirectory(scratchRoot);
        var limit = (streamLimit ?? ArchiveSafety.StreamLimit)(scratchRoot);
        var extracted = 0;
        var groups = planned.GroupBy(p => new ChunkKey(p.Location.FirstSlice, p.Location.StartOffset,
            p.Location.ChunkCompressedSize, p.Location.Compressed));
        foreach (var group in groups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = group.Key;
            var chunkPath = Path.Combine(scratchRoot, $"inno-{Guid.NewGuid():N}.chunk");
            try
            {
                DecodeChunk(file, offsets.Offset1, key, compressMethod, chunkPath, limit, archiveName, cancellationToken);
                var chunkLength = new FileInfo(chunkPath).Length;
                foreach (var item in group)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ExtractFile(chunkPath, chunkLength, item, version, archiveName, cancellationToken);
                    extracted++;
                }
            }
            finally
            {
                ArchiveFiles.TryDeleteFile(chunkPath);
            }
        }
        if (extracted == 0)
            throw new ConversionRefusedException("error.installer_no_files");
        if (skipped > 0)
            logger?.LogWarning("{File}: {Missing} file(s) in the installer were external or split and left out",
                archiveName, skipped);
    }

    private static bool FitsInSetup1(LocationEntry location, long start, long end)
    {
        if (location.StartOffset < 0 || location.ChunkCompressedSize < 0 || location.OriginalSize < 0
            || location.ChunkSuboffset < 0 || location.StartOffset > end - start - 4)
            return false;
        var chunkStart = start + location.StartOffset;
        return location.ChunkCompressedSize <= end - chunkStart - 4;
    }

    private static void DecodeChunk(FileStream installer, long dataStart, ChunkKey key, int method,
        string chunkPath, long maxBytes, string archiveName, CancellationToken cancellationToken)
    {
        var offset = dataStart + key.StartOffset;
        installer.Position = offset;
        Span<byte> mark = stackalloc byte[4];
        if (installer.ReadAtLeast(mark, 4, throwOnEndOfStream: false) != 4 || !mark.SequenceEqual(ChunkMark))
            throw Unreadable(archiveName);
        using var bounded = new BoundedStream(installer, key.CompressedSize);
        using var output = new FileStream(chunkPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
        try
        {
            if (!key.Compressed)
            {
                ArchiveFiles.CopyLimited(bounded, output, maxBytes, cancellationToken);
                return;
            }
            switch (method)
            {
                case 0:
                    ArchiveFiles.CopyLimited(bounded, output, maxBytes, cancellationToken);
                    break;
                case 1:
                    using (var zlib = new ZLibStream(bounded, CompressionMode.Decompress, leaveOpen: true))
                        ArchiveFiles.CopyLimited(zlib, output, maxBytes, cancellationToken);
                    break;
                case 2:
                    Bzip2Decoder.Decompress(bounded, output, alzFraming: false, maxBytes, cancellationToken);
                    break;
                case 3:
                    {
                        var properties = new byte[5];
                        ReadExactly(bounded, properties, archiveName);
                        using var lzma = new LzmaStream(properties, bounded, key.CompressedSize - 5);
                        ArchiveFiles.CopyLimited(lzma, output, maxBytes, cancellationToken);
                        break;
                    }
                case 4:
                    {
                        var properties = new byte[1];
                        ReadExactly(bounded, properties, archiveName);
                        using var lzma = new LzmaStream(properties, bounded, key.CompressedSize - 1, -1, null!, true);
                        ArchiveFiles.CopyLimited(lzma, output, maxBytes, cancellationToken);
                        break;
                    }
                case 5:
                    using (var zstd = new DecompressionStream(bounded, leaveOpen: false))
                        ArchiveFiles.CopyLimited(zstd, output, maxBytes, cancellationToken);
                    break;
                default:
                    throw Unreadable(archiveName);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IOException or ArgumentException)
        {
            throw Unreadable(archiveName);
        }
    }

    private static void ExtractFile(string chunkPath, long chunkLength, PlannedFile item, InnoVersion version,
        string archiveName, CancellationToken cancellationToken)
    {
        var location = item.Location;
        if (location.ChunkSuboffset > chunkLength || location.OriginalSize > chunkLength - location.ChunkSuboffset)
            throw Unreadable(archiveName);
        Directory.CreateDirectory(Path.GetDirectoryName(item.Destination)!);
        var destination = ArchiveFiles.UniquePath(item.Destination);
        var sha256 = version >= new InnoVersion(6, 4, 0, 1);
        using var hash = IncrementalHash.CreateHash(sha256 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1);
        try
        {
            using (var input = new FileStream(chunkPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                input.Position = location.ChunkSuboffset;
                var buffer = new byte[64 * 1024];
                long remaining = location.OriginalSize;
                uint addressOffset = 0;
                while (remaining > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var wanted = (int)Math.Min(buffer.Length, remaining);
                    var read = input.ReadAtLeast(buffer.AsSpan(0, wanted), wanted, throwOnEndOfStream: false);
                    if (read != wanted)
                        throw Unreadable(archiveName);
                    if (location.CallOptimized)
                        DecodeCallInstructions(buffer.AsSpan(0, read), addressOffset);
                    addressOffset = unchecked(addressOffset + (uint)read);
                    hash.AppendData(buffer, 0, read);
                    output.Write(buffer, 0, read);
                    remaining -= read;
                }
            }
            if (!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), location.Checksum))
                throw Unreadable(archiveName);
        }
        catch
        {
            ArchiveFiles.TryDeleteFile(destination);
            throw;
        }
    }

    /// <summary>Undoes Inno Setup's transform of x86/x64 relative CALL and JMP instructions (64 KiB blocks).</summary>
    private static void DecodeCallInstructions(Span<byte> buffer, uint addressOffset)
    {
        if (buffer.Length < 5)
            return;
        var limit = buffer.Length - 4;
        var i = 0;
        while (i < limit)
        {
            if (buffer[i] is 0xE8 or 0xE9)
            {
                i++;
                if (buffer[i + 3] is 0 or 0xFF)
                {
                    var address = unchecked(addressOffset + (uint)i + 4u) & 0xFFFFFFu;
                    var relative = (uint)buffer[i] | ((uint)buffer[i + 1] << 8) | ((uint)buffer[i + 2] << 16);
                    relative = unchecked(relative - address);
                    if ((relative & 0x800000u) != 0)
                        buffer[i + 3] ^= 0xFF;
                    buffer[i] = (byte)relative;
                    buffer[i + 1] = (byte)(relative >> 8);
                    buffer[i + 2] = (byte)(relative >> 16);
                }
                i += 4;
            }
            else
            {
                i++;
            }
        }
    }

    private static byte[] ReadMetadataBlock(FileStream file, ref long position, bool bigBlock, string archiveName,
        CancellationToken cancellationToken)
    {
        var headerSize = bigBlock ? 13 : 9;
        if (position < 0 || position > file.Length - headerSize)
            throw Unreadable(archiveName);
        var header = new byte[headerSize];
        file.Position = position;
        ReadExactly(file, header, archiveName);
        if (Crc32.Compute(header.AsSpan(4)) != BinaryPrimitives.ReadUInt32LittleEndian(header))
            throw Unreadable(archiveName);
        long storedSize = bigBlock
            ? (long)BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(4))
            : BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        var compressed = header[^1] != 0;
        position += headerSize;
        if (storedSize < 0 || storedSize > MaxMetadataBlock || storedSize > file.Length - position)
            throw Unreadable(archiveName);
        if (storedSize == 0)
        {
            if (compressed)
                throw Unreadable(archiveName);
            return [];
        }
        var raw = new byte[(int)storedSize];
        var remaining = storedSize;
        var at = 0;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (remaining < 5)
                throw Unreadable(archiveName);
            var chunkHeader = new byte[4];
            file.Position = position;
            ReadExactly(file, chunkHeader, archiveName);
            position += 4;
            var chunkSize = (int)Math.Min(4096, remaining - 4);
            var chunk = new byte[chunkSize];
            ReadExactly(file, chunk, archiveName);
            position += chunkSize;
            if (Crc32.Compute(chunk) != BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader))
                throw Unreadable(archiveName);
            chunk.CopyTo(raw, at);
            at += chunkSize;
            remaining -= 4 + chunkSize;
        }
        if (at != raw.Length)
            Array.Resize(ref raw, at);
        if (raw.Length < 2)
            throw Unreadable(archiveName);
        // Header and file-location blocks are compressed with LZMA1 since Inno Setup 4.1.6.
        if (!compressed)
            return raw;
        if (raw.Length < 5)
            throw Unreadable(archiveName);
        var properties = raw.AsSpan(0, 5).ToArray();
        using var input = new MemoryStream(raw, 5, raw.Length - 5, writable: false);
        using var lzma = new LzmaStream(properties, input, raw.Length - 5);
        using var output = new MemoryStream();
        try
        {
            ArchiveFiles.CopyLimited(lzma, output, MaxMetadataBlock, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IOException or ArgumentException)
        {
            throw Unreadable(archiveName);
        }
        return output.ToArray();
    }

    private static (InnoVersion Version, bool Unicode) ParseVersion(byte[] bytes, string archiveName)
    {
        var end = Array.IndexOf(bytes, (byte)0);
        var text = Encoding.ASCII.GetString(end >= 0 ? bytes.AsSpan(0, end) : bytes);
        var open = text.IndexOf('(');
        var close = open >= 0 ? text.IndexOf(')', open + 1) : -1;
        if (open < 0 || close < 0)
            throw Unreadable(archiveName);
        var parts = text[(open + 1)..close].Split('.');
        if (parts.Length is < 3 or > 4 || parts.Any(p => !int.TryParse(p, out _)))
            throw Unreadable(archiveName);
        var numbers = parts.Select(int.Parse).ToArray();
        var version = new InnoVersion(numbers[0], numbers[1], numbers[2], numbers.Length > 3 ? numbers[3] : 0);
        var unicode = version >= new InnoVersion(6, 0, 0, 0)
                      || text.Contains("(u)", StringComparison.OrdinalIgnoreCase);
        return (version, unicode);
    }

    private static int ParseHeader(InnoReader reader, InnoVersion version, out int[] counts, out int fileCount,
        out int locationCount)
    {
        var stringCount = version < new InnoVersion(5, 6, 1, 0) ? 28
            : version < new InnoVersion(6, 3, 0, 0) ? 30
            : version < new InnoVersion(6, 4, 2, 0) ? 32
            : version < new InnoVersion(6, 5, 0, 0) ? 33
            : version < new InnoVersion(6, 7, 0, 0) ? 34
            : version < new InnoVersion(7, 1, 1, 0) ? 39
            : 38;
        for (var i = 0; i < stringCount; i++)
            reader.SkipString();
        for (var i = 0; i < 4; i++)
            reader.SkipAnsiString();

        var hasIssig = version >= new InnoVersion(6, 5, 0, 0);
        counts =
        [
            reader.ReadCount("language"), reader.ReadCount("custom message"), reader.ReadCount("permission"),
            reader.ReadCount("type"), reader.ReadCount("component"), reader.ReadCount("task"),
            reader.ReadCount("directory"), hasIssig ? reader.ReadCount("signing key") : 0,
            reader.ReadCount("file"), reader.ReadCount("file location"), reader.ReadCount("icon"),
            reader.ReadCount("ini"), reader.ReadCount("registry"), reader.ReadCount("install delete"),
            reader.ReadCount("uninstall delete"), reader.ReadCount("run"), reader.ReadCount("uninstall run"),
        ];
        fileCount = counts[8];
        locationCount = counts[9];

        if (version >= new InnoVersion(7, 0, 0, 3))
            reader.Skip(4);
        reader.Skip(20);
        if (version < new InnoVersion(6, 4, 0, 1))
            reader.Skip(8);
        if (version >= new InnoVersion(6, 0, 0, 0) && version < new InnoVersion(6, 6, 0, 0))
            reader.Skip(1);
        if (version >= new InnoVersion(6, 0, 0, 0))
            reader.Skip(8);
        if (version >= new InnoVersion(6, 6, 0, 0))
            reader.Skip(1);
        reader.Skip(1);
        if (version < new InnoVersion(6, 4, 0, 1))
            reader.Skip(28);
        else if (version < new InnoVersion(6, 5, 0, 0))
            reader.Skip(48);
        if (version >= new InnoVersion(6, 6, 0, 0))
            reader.Skip(version >= new InnoVersion(6, 7, 0, 0) ? 24 : 16);
        if (version >= new InnoVersion(6, 6, 1, 0) && version < new InnoVersion(6, 7, 0, 0))
            reader.Skip(1);
        if (version >= new InnoVersion(6, 7, 0, 0))
            reader.Skip(3);
        reader.Skip(8 + 4 + 1 + 1 + 1);
        if (version >= new InnoVersion(5, 7, 0, 0))
            reader.Skip(1);
        reader.Skip(1);
        reader.Skip(1);
        var method = reader.ReadByte();
        if (version < new InnoVersion(6, 3, 0, 0))
            reader.Skip(2);
        reader.Skip(2 + 8);
        reader.Skip(version >= new InnoVersion(6, 3, 0, 0) && version < new InnoVersion(6, 4, 0, 1) ? 7
            : version >= new InnoVersion(6, 7, 0, 0) ? 8 : 6);
        return method;
    }

    private static List<FileEntry> ParseFileEntries(InnoReader reader, InnoVersion version, int[] counts, int fileCount)
    {
        var languageStrings = version >= new InnoVersion(6, 6, 0, 0) ? 4 : 6;
        for (var i = 0; i < counts[0]; i++)
        {
            for (var s = 0; s < languageStrings; s++)
                reader.SkipString();
            for (var s = 0; s < 4; s++)
                reader.SkipAnsiString();
            reader.Skip(version >= new InnoVersion(6, 6, 0, 0) ? 2 : 4);
            reader.Skip(16 + 1);
        }
        for (var i = 0; i < counts[1]; i++)
        {
            reader.SkipString();
            reader.SkipString();
            reader.Skip(4);
        }
        for (var i = 0; i < counts[2]; i++)
            reader.SkipAnsiString();
        for (var i = 0; i < counts[3]; i++)
        {
            for (var s = 0; s < 4; s++)
                reader.SkipString();
            reader.Skip(20 + 1 + 1 + 8);
        }
        for (var i = 0; i < counts[4]; i++)
        {
            for (var s = 0; s < 5; s++)
                reader.SkipString();
            reader.Skip(8);
            reader.Skip(version >= new InnoVersion(6, 7, 0, 0) ? 1 : 4);
            reader.Skip(1 + 20 + 1 + 8);
        }
        for (var i = 0; i < counts[5]; i++)
        {
            for (var s = 0; s < 6; s++)
                reader.SkipString();
            reader.Skip(version >= new InnoVersion(6, 7, 0, 0) ? 1 : 4);
            reader.Skip(1 + 20 + 1);
        }
        for (var i = 0; i < counts[6]; i++)
        {
            for (var s = 0; s < 7; s++)
                reader.SkipString();
            reader.Skip(4 + 20 + 2 + 1);
        }
        if (version >= new InnoVersion(6, 5, 0, 0))
        {
            for (var i = 0; i < counts[7]; i++)
                for (var s = 0; s < 3; s++)
                    reader.SkipString();
        }

        var entries = new List<FileEntry>(fileCount);
        var strings = version >= new InnoVersion(6, 5, 0, 0) ? 15 : 10;
        var optionsLength = version < new InnoVersion(6, 5, 0, 0) ? 4
            : version < new InnoVersion(6, 7, 0, 0) ? 5
            : 8;
        for (var i = 0; i < fileCount; i++)
        {
            var source = reader.ReadString();
            var destination = reader.ReadString();
            for (var s = 2; s < strings; s++)
                reader.SkipString();
            if (version >= new InnoVersion(6, 5, 0, 0))
            {
                reader.SkipAnsiString();
                reader.Skip(32 + 1);
            }
            reader.Skip(20);
            var location = reader.ReadInt32();
            reader.Skip(4 + 8 + 2);
            if (version >= new InnoVersion(7, 0, 0, 3))
                reader.Skip(1);
            reader.Skip(optionsLength);
            var type = reader.ReadByte();
            entries.Add(new FileEntry(source, destination, location, type));
        }
        return entries;
    }

    private static List<LocationEntry> ParseLocations(byte[] data, InnoVersion version, int count, string archiveName)
    {
        var recordSize = version < new InnoVersion(6, 3, 0, 0) ? 74
            : version < new InnoVersion(6, 4, 0, 1) ? 75
            : version < new InnoVersion(6, 4, 2, 0) ? 87
            : version < new InnoVersion(6, 6, 0, 0) ? 85
            : 89;
        if ((long)count * recordSize != data.Length)
            throw Unreadable(archiveName);
        var checksumLength = version >= new InnoVersion(6, 4, 0, 1) ? 32 : 20;
        var locations = new List<LocationEntry>(count);
        var reader = new InnoReader(data, archiveName);
        for (var i = 0; i < count; i++)
        {
            var first = reader.ReadInt32();
            var last = reader.ReadInt32();
            var start = version >= new InnoVersion(6, 6, 0, 0) ? reader.ReadInt64() : reader.ReadUInt32();
            var suboffset = reader.ReadInt64();
            var originalSize = reader.ReadInt64();
            var compressedSize = reader.ReadInt64();
            var checksum = reader.ReadBytes(checksumLength);
            reader.Skip(8 + 8);
            int flags;
            if (version >= new InnoVersion(6, 4, 2, 0))
            {
                flags = reader.ReadByte();
            }
            else
            {
                flags = reader.ReadUInt16();
                if (version >= new InnoVersion(6, 3, 0, 0))
                    reader.Skip(1);
            }
            var compressed = version >= new InnoVersion(6, 4, 2, 0) ? (flags & 0x10) != 0 : (flags & 0x80) != 0;
            var encrypted = version >= new InnoVersion(6, 4, 2, 0) ? (flags & 0x08) != 0 : (flags & 0x40) != 0;
            var callOptimized = version >= new InnoVersion(6, 4, 2, 0) ? (flags & 0x04) != 0 : (flags & 0x10) != 0;
            locations.Add(new LocationEntry(first, last, start, suboffset, originalSize, compressedSize,
                checksum, compressed, encrypted, callOptimized));
        }
        return locations;
    }

    private static string RelativeFromDestName(string destName)
    {
        var path = destName.Replace('/', '\\').Trim();
        while (path.StartsWith(@".\", StringComparison.Ordinal))
            path = path[2..];
        if (path.Length > 0 && path[0] == '{')
        {
            var close = path.IndexOf('}');
            if (close > 1)
            {
                var constant = path[1..close];
                var rest = path[(close + 1)..].TrimStart('\\');
                if (constant.Equals("app", StringComparison.OrdinalIgnoreCase))
                    return rest.Replace('\\', '/');
                var folder = constant.Replace(':', '_');
                return (rest.Length == 0 ? folder : folder + "/" + rest.Replace('\\', '/'));
            }
        }
        return path.Replace('\\', '/');
    }

    private static byte[] ReadAt(FileStream file, long offset, int count)
    {
        var bytes = new byte[count];
        file.Position = offset;
        ReadExactly(file, bytes, Path.GetFileName(file.Name));
        return bytes;
    }

    private static void ReadExactly(Stream stream, byte[] buffer, string archiveName)
    {
        if (stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) != buffer.Length)
            throw Unreadable(archiveName);
    }

    private static ConversionRefusedException Unreadable(string archiveName) =>
        new("error.installer_unreadable", archiveName);

    private sealed class InnoReader(byte[] data, string archiveName)
    {
        private int _position;

        public int Remaining => data.Length - _position;

        public byte ReadByte()
        {
            Require(1);
            return data[_position++];
        }

        public int ReadUInt16()
        {
            Require(2);
            var value = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(_position));
            _position += 2;
            return value;
        }

        public uint ReadUInt32()
        {
            Require(4);
            var value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(_position));
            _position += 4;
            return value;
        }

        public int ReadInt32() => unchecked((int)ReadUInt32());

        public long ReadInt64()
        {
            Require(8);
            var value = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(_position));
            _position += 8;
            return value;
        }

        public int ReadCount(string name)
        {
            var value = ReadUInt32();
            if (value > ArchiveSafety.MaxEntries)
                throw new ConversionRefusedException("error.installer_unreadable", name);
            return (int)value;
        }

        public byte[] ReadBytes(int count)
        {
            Require(count);
            var bytes = data.AsSpan(_position, count).ToArray();
            _position += count;
            return bytes;
        }

        public void Skip(int count)
        {
            Require(count);
            _position += count;
        }

        public void SkipString() => SkipString(true);

        public void SkipAnsiString() => SkipString(false);

        public string ReadString() => ReadString(unicode: true);

        private string ReadString(bool unicode)
        {
            var length = ReadUInt32();
            if (length > Remaining || (!unicode && length > int.MaxValue))
                throw Unreadable(archiveName);
            var count = (int)length;
            if (unicode && (count & 1) != 0)
                throw Unreadable(archiveName);
            Require(count);
            var text = unicode
                ? Encoding.Unicode.GetString(data, _position, count)
                : Encoding.Latin1.GetString(data, _position, count);
            _position += count;
            return text;
        }

        private void SkipString(bool unicode)
        {
            var length = ReadUInt32();
            if (length > Remaining || (unicode && (length & 1) != 0))
                throw Unreadable(archiveName);
            _position += (int)length;
        }

        private void Require(int count)
        {
            if (count < 0 || count > Remaining)
                throw Unreadable(archiveName);
        }
    }
}
