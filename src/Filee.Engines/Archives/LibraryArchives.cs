// Unpacks ZIP (and JAR, WBPZ …), 7z and RAR 4 / 5 in-process. 7z goes to Filee's own SevenZipReader, ZIPs with only
// stored and Deflate entries to .NET's faster reader (ZipReader); the rest, and 7z archives with a method Filee has no
// decoder for (PPMd, RISC-V …), to SharpCompress (MIT; its RAR decoder only unpacks, under the same unRAR terms as
// 7-Zip's). When SharpCompress can't read such a 7z either, the method Filee's reader named is the error (only 7-Zip
// unpacks it, see ArchiveExtractor.NeedsSevenZip). The archive is listed first and checked by ArchiveSafety; links are
// left out, sizes and (for ZIP and 7z) CRC-32s are checked as each file is written. A ZIP whose directory isn't at its
// end (cut off) is refused as damaged before SharpCompress sees it.
//
// Encrypted archives (#1791): ZIPs go to ZipEncrypted (as do ZIPs in volumes, .z01 …, and with something in front, encrypted or not), 7z to SevenZipReader, and an encrypted RAR reaches SharpCompress
// already decrypted (RarLocks). SharpCompress gets the password only for a 7z whose method Filee has no decoder for.

using System.Globalization;
using System.Text;
using SharpCompress.Archives;
using SharpCompress.Archives.Rar;
using SharpCompress.Common;
using SharpCompress.Common.Rar;
using SharpCompress.Readers;

namespace Filee.Engines.Archives;

/// <summary>ZIP, 7z and RAR through SharpCompress.</summary>
internal static class LibraryArchives
{
    /// <summary>Unpacks the archive file <paramref name="archive"/> (with its other volumes, for RAR and ZIP).</summary>
    /// <param name="password">The password of an encrypted archive (#1791); null when none was given.</param>
    public static void Extract(string archive, string folder, CancellationToken cancellationToken, string? password = null)
    {
        var name = Path.GetFileName(archive);
        var parts = Volumes(archive);
        var length = parts.Sum(p => p.Length);
        var type = TypeOf(archive);
        SevenZipUnsupportedException? unsupported = null;
        if (parts.Count == 1)
        {
            using var file = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            if (type == ArchiveType.Zip && ZipReader.TryExtract(file, name, folder, cancellationToken, password)
                || TryExtractSevenZip(file, name, folder, cancellationToken, password, out unsupported))
                return;
            if (type == ArchiveType.Zip && !ZipReader.EndsWithDirectory(file))
                throw CutOff(name);
            if (type == ArchiveType.Zip && !ZipReader.StartsAsZip(file))
            {
                ZipEncrypted.Extract(file, name, folder, password, cancellationToken);
                return;
            }
        }
        if (type == ArchiveType.Rar)
        {
            var volumes = new List<Stream>();
            try
            {
                foreach (var part in parts)
                    volumes.Add(new FileStream(part.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16));
                if (TryExtractLockedRar(volumes, name, length, folder, password, cancellationToken))
                    return;
            }
            finally
            {
                volumes.ForEach(v => v.Dispose());
            }
        }
        if (parts.Any(p => ZipVolume(p) is not null))
        {
            // ZIP's own volumes: SharpCompress doesn't find the directory of every such set.
            using var joined = SplitVolumes.Join(parts.OrderBy(p => ZipVolume(p) ?? int.MaxValue).Select(p => p.FullName));
            ZipEncrypted.Extract(joined, name, folder, password, cancellationToken, joined.Starts);
            return;
        }
        // A file Filee opens itself: SharpCompress leaves the one it opens by path open when the archive can't be
        // read (a 7z with encrypted names), and the folder could not be cleared afterwards.
        using var single = parts.Count > 1 ? null : new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        try
        {
            using var opened = Open(name, () => single is null
                ? ArchiveFactory.Open(parts, Options(type, password))
                : ArchiveFactory.Open(single, Options(type, password)));
            if (!HasLockedZipEntries(opened))
            {
                Extract(opened, name, length, folder, password, null, cancellationToken);
                return;
            }
        }
        catch (Exception ex) when (unsupported is not null && ArchiveSafety.IsDamage(ex))
        {
            throw unsupported;
        }
        // An encrypted ZIP .NET's reader couldn't open.
        using var zip = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        ZipEncrypted.Extract(zip, name, folder, password, cancellationToken);
    }

    /// <summary>Unpacks an archive read from <paramref name="stream"/> (a split archive's joined volumes).</summary>
    public static void Extract(Stream stream, string name, string folder, CancellationToken cancellationToken, string? password = null)
    {
        stream.Position = 0;
        if (TryExtractSevenZip(stream, name, folder, cancellationToken, password, out var unsupported))
            return;
        if (TypeOf(stream) is not { } type)
            throw unsupported ?? ArchiveSafety.NotAnArchive(name);
        if (type == ArchiveType.Zip && ZipReader.TryExtract(stream, name, folder, cancellationToken, password)
            || type == ArchiveType.Rar && TryExtractLockedRar([stream], name, stream.Length, folder, password, cancellationToken))
            return;
        if (type == ArchiveType.Zip && !ZipReader.EndsWithDirectory(stream))
            throw CutOff(name);
        if (type == ArchiveType.Zip && !ZipReader.StartsAsZip(stream))
        {
            ZipEncrypted.Extract(stream, name, folder, password, cancellationToken);
            return;
        }
        stream.Position = 0;
        var options = Options(type, password);
        options.LeaveStreamOpen = true;
        try
        {
            using var opened = Open(name, () => ArchiveFactory.Open(stream, options));
            if (!HasLockedZipEntries(opened))
            {
                Extract(opened, name, stream.Length, folder, password, null, cancellationToken);
                return;
            }
        }
        catch (Exception ex) when (unsupported is not null && ArchiveSafety.IsDamage(ex))
        {
            throw unsupported;
        }
        ZipEncrypted.Extract(stream, name, folder, password, cancellationToken);
    }

    /// <summary>The number of a ZIP volume, 1 for ".z01"; null for anything else, the ".zip" that comes last too.</summary>
    private static int? ZipVolume(FileInfo part) =>
        part.Extension.StartsWith(".z", StringComparison.OrdinalIgnoreCase)
        && int.TryParse(part.Extension.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static bool HasLockedZipEntries(IArchive archive) => archive.Type == ArchiveType.Zip && archive.Entries.Any(e => e.IsEncrypted);

    /// <summary>A ZIP without its directory at the end (<see cref="ZipReader.EndsWithDirectory"/>), as when cut off.</summary>
    private static Exception CutOff(string name) => ArchiveSafety.Damaged(name, "its directory at the end is missing");

    /// <summary>
    /// Unpacks a RAR with encrypted headers or files through its decrypted view; false (nothing written) when nothing in
    /// it is encrypted.
    /// </summary>
    private static bool TryExtractLockedRar(IReadOnlyList<Stream> volumes, string name, long length, string folder, string? password,
        CancellationToken cancellationToken)
    {
        var locked = new ArchiveLock(name, password, cancellationToken);
        using var rar = RarLocks.Open(volumes, locked, cancellationToken);
        if (rar is null)
            return false;
        using var opened = Open(name, () => rar.Volumes is [var only]
            ? RarArchive.Open(only, new ReaderOptions { LeaveStreamOpen = true })
            : RarArchive.Open(rar.Volumes, new ReaderOptions { LeaveStreamOpen = true }));
        Extract(opened, name, length, folder, password, (rar, locked), cancellationToken);
        return true;
    }

    /// <summary>
    /// Unpacks a 7z with Filee's own reader; false (nothing written) when it is no 7z or uses a method Filee has no
    /// decoder for (<paramref name="unsupported"/>), which SharpCompress may have.
    /// </summary>
    private static bool TryExtractSevenZip(Stream stream, string name, string folder, CancellationToken cancellationToken, string? password,
        out SevenZipUnsupportedException? unsupported)
    {
        unsupported = null;
        stream.Position = 0;
        if (!SevenZipReader.HasSignature(stream))
            return false;
        try
        {
            SevenZipReader.Extract(stream, name, folder, cancellationToken, password);
            return true;
        }
        catch (SevenZipUnsupportedException ex)
        {
            unsupported = ex;
            return false;
        }
    }

    /// <param name="rar">For an encrypted RAR: the view <paramref name="archive"/> reads, with the files' checksums, and its lock.</param>
    private static void Extract(IArchive archive, string name, long length, string folder, string? password, (RarLocks View, ArchiveLock Lock)? rar,
        CancellationToken cancellationToken)
    {
        var locked = rar?.Lock ?? new ArchiveLock(name, password, cancellationToken);
        List<IArchiveEntry> entries;
        try
        {
            entries = [.. archive.Entries];
        }
        catch (CryptographicException)
        {
            throw ArchiveSafety.PasswordNeeded(name, wrongPassword: password is not null);
        }
        // Not SevenZipArchive.IsEncrypted: SharpCompress sets it for any 7z with empty files.
        if (entries.Any(e => Encrypted(archive, e)))
            _ = locked.Password;
        if (!archive.IsComplete)
            throw ArchiveSafety.Damaged(name, "a volume is missing");
        if (rar is { } view && view.View.Files.Count != entries.Count)
            throw ArchiveSafety.Damaged(name, "the volumes don't fit together");
        ArchiveSafety.CheckListing([.. entries.Select(e => new ArchiveItem(e.Key ?? "", e.IsDirectory, e.IsDirectory ? 0 : e.Size, IsLink: IsLink(e)))],
            name, length, folder);

        using var writer = new EntryWriter(folder, new UnpackBudget(name, length, folder), cancellationToken);
        var checksCrc = archive.Type is ArchiveType.Zip or ArchiveType.SevenZip;
        if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
        {
            // One pass from the front: a solid block is decoded once, not again for every entry in it.
            using var reader = archive.ExtractAllEntries();
            for (var index = 0; reader.MoveToNextEntry(); index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Wanted(reader.Entry, writer))
                    WriteEntry(reader.Entry, index, reader.OpenEntryStream);
            }
        }
        else
        {
            for (var index = 0; index < entries.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Wanted(entries[index], writer))
                    WriteEntry(entries[index], index, entries[index].OpenEntryStream);
            }
        }
        writer.Finish();

        void WriteEntry(IEntry entry, int index, Func<Stream> open)
        {
            var check = rar is { } r && index < r.View.Files.Count && r.View.Files[index].IsEncrypted ? r.View.Files[index] : null;
            if (check is null && !Encrypted(archive, entry))
            {
                using var data = open();
                Write(entry, data, writer, checksCrc);
                return;
            }
            try
            {
                using var data = open();
                if (check is null)
                {
                    Write(entry, data, writer, checksCrc);
                }
                else
                {
                    var counted = new CrcReadStream(new BoundedStream(data, entry.Size));
                    Write(entry, counted, writer, checksCrc: false);
                    if (!check.Matches(counted.Crc.Value))
                        throw ArchiveSafety.Damaged(name, $"checksum error in {entry.Key}");
                }
            }
            catch (Exception ex) when (locked.MeansWrong(ex))
            {
                throw locked.Wrong();
            }
            if (entry.Size > 0 && (check is null || check.Crc is not null))
                locked.Proven = true;
        }
    }

    /// <summary>
    /// An encrypted entry. SharpCompress marks every empty 7z file (one without data stream) as encrypted, so for 7z
    /// only entries with data count.
    /// </summary>
    private static bool Encrypted(IArchive archive, IEntry entry) =>
        entry.IsEncrypted && (archive.Type != ArchiveType.SevenZip || entry.Size > 0);

    /// <summary>True for a file to write; folders are made here, links and devices left out.</summary>
    private static bool Wanted(IEntry entry, EntryWriter writer)
    {
        if (entry.IsDirectory)
        {
            writer.AddFolder(entry.Key ?? "", entry.LastModifiedTime);
            return false;
        }
        return !IsLink(entry);
    }

    private static void Write(IEntry entry, Stream data, EntryWriter writer, bool checksCrc)
    {
        var crc = checksCrc && entry.Size > 0 && entry.Crc is > 0 and <= uint.MaxValue ? (uint)entry.Crc : (uint?)null;
        writer.AddFile(entry.Key ?? "", data, entry.Size, crc, entry.LastModifiedTime);
    }

    /// <summary>
    /// Symbolic links, junctions and RAR redirections: a link target, a Windows reparse point attribute, or a Unix
    /// mode of type link (ZIP and 7z keep it in the upper 16 bits of the attributes, RAR from Unix in the lower).
    /// </summary>
    internal static bool IsLink(IEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.LinkTarget) || entry is RarEntry { IsRedir: true })
            return true;
        int attributes;
        try
        {
            if (entry.Attrib is not { } value)
                return false;
            attributes = value;
        }
        catch (NotImplementedException)
        {
            return false;
        }
        const int linkType = 0xA000;
        if (entry is RarEntry)
            return (attributes & 0xF000) == linkType;
        return (attributes & 0x400) != 0 || ((attributes >> 16) & 0xF000) == linkType;
    }

    /// <summary>
    /// The archive's volumes: "name.part1.rar", "name.part2.rar" … or "name.rar", "name.r00" …, ZIP's "name.z01" …
    /// "name.zip"; just the file when it has none.
    /// </summary>
    private static List<FileInfo> Volumes(string archive)
    {
        var file = new FileInfo(archive);
        try
        {
            var parts = ArchiveFactory.GetFileParts(file).Where(p => p.Exists).ToList();
            return parts.Count > 1 ? parts : [file];
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or NotSupportedException)
        {
            return [file];
        }
    }

    private static ArchiveType? TypeOf(string archive)
    {
        try
        {
            using var file = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
            return TypeOf(file);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// What the archive is: ZIP and RAR by their first bytes (SharpCompress doesn't take a ZIP that starts with an
    /// encrypted entry whose sizes follow its data for one), the rest by SharpCompress, and at last a ZIP with something
    /// in front of it by its end. Leaves the stream at its start.
    /// </summary>
    private static ArchiveType? TypeOf(Stream stream)
    {
        Span<byte> head = stackalloc byte[6];
        stream.Position = 0;
        var read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        stream.Position = 0;
        if (ZipReader.StartsAsZip(stream))
            return ArchiveType.Zip;
        if (read == head.Length && head.SequenceEqual("Rar!\x1A\x07"u8))
            return ArchiveType.Rar;
        var isArchive = ArchiveFactory.IsArchive(stream, out var type, ReaderOptions.DefaultBufferSize);
        stream.Position = 0;
        return isArchive ? type : ZipReader.EndsWithDirectory(stream) ? ArchiveType.Zip : null;
    }

    /// <summary>
    /// ZIP names without the UTF-8 flag are decoded as UTF-8 when they are valid UTF-8, else with the system's OEM
    /// code page (as 7-Zip and Windows do: CP949 on Korean Windows). Other formats store Unicode names themselves.
    /// </summary>
    private static ReaderOptions Options(ArchiveType? type, string? password) => new()
    {
        Password = password,
        LookForHeader = false,
        ArchiveEncoding = type == ArchiveType.Zip ? new ArchiveEncoding { CustomDecoder = (bytes, index, count, _) => DecodeName(bytes.AsSpan(index, count)) } : new ArchiveEncoding(),
    };

    internal static string DecodeName(ReadOnlySpan<byte> bytes)
    {
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var codePage = CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
            try
            {
                return Encoding.GetEncoding(codePage is > 0 and not 65001 ? codePage : 437).GetString(bytes);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                return Encoding.Latin1.GetString(bytes);
            }
        }
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

    /// <summary>Opens the archive; failures to recognise it become "not a valid archive" or "password-protected".</summary>
    private static IArchive Open(string name, Func<IArchive> open)
    {
        try
        {
            return open();
        }
        catch (CryptographicException)
        {
            throw ArchiveSafety.PasswordNeeded(name, wrongPassword: false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidFormatException or ArchiveException or ArgumentException)
        {
            throw new InvalidDataException(ArchiveSafety.NotAnArchive(name).Message, ex);
        }
    }
}
