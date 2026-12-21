// Package and picture helpers shared by the document readers and writers: safe unpacking of a ZIP package
// (HWPX captions and line breaks, Markdown pictures) and converting a picture to a format every reader shows.
// Moved out of Ebooks/Book.cs before the e-book engines were removed (Fase 1, Kelompok 3).

using System.IO.Compression;
using Filee.Core.Conversion;
using Filee.Engines.Magick;

namespace Filee.Engines.Infrastructure;

/// <summary>Helpers for unpacking document packages and converting their pictures to a common format.</summary>
internal static class EbookFiles
{
    /// <summary>Message for books with DRM: Filee never removes copy protection.</summary>
    public const string DrmMessage =
        "This book is protected with DRM (copy protection), so it cannot be converted. Filee does not remove DRM; " +
        "open it in the reading app it was bought for.";

    /// <summary>More entries than this are refused: a book has a few per chapter and picture.</summary>
    private const int MaxEntries = 100_000;

    /// <summary>Largest entry unpacked: far more than a picture or chapter, enough for a video clip of an EPUB 3 book.</summary>
    private const long MaxEntryBytes = 1024L * 1024 * 1024;

    /// <summary>Everything unpacked from one book: comics and fixed-layout books of high resolution scans reach about 1 GB.</summary>
    private const long MaxTotalBytes = 2048L * 1024 * 1024;

    /// <summary>
    /// Unpacks a ZIP into <paramref name="folder"/>. Entries that would land outside it ("../", absolute paths)
    /// are skipped, so a crafted archive cannot write anywhere else. Sizes are checked while unpacking (a lying
    /// header does not help a zip bomb): past the limits above the book is refused.
    /// </summary>
    public static void Extract(ZipArchive zip, string folder) => Extract(zip, folder, MaxEntryBytes, MaxTotalBytes);

    /// <summary><see cref="Extract(ZipArchive, string)"/> with smaller limits (for tests).</summary>
    internal static void Extract(ZipArchive zip, string folder, long maxEntryBytes, long maxTotalBytes)
    {
        if (zip.Entries.Count > MaxEntries)
            throw new ConversionRefusedException("error.document_too_large", $"over {MaxEntries} entries");
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(root);
        var buffer = new byte[81920];
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                continue;
            if (SafePath(root, entry.FullName) is not { } target)
                continue;
            if (entry.Length > maxEntryBytes)
                throw TooLarge(entry, "over " + BoundedXml.Size(maxEntryBytes));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var source = entry.Open();
            using var output = File.Create(target);
            long written = 0;
            int count;
            while ((count = source.Read(buffer)) > 0)
            {
                written += count;
                total += count;
                if (written > maxEntryBytes)
                    throw TooLarge(entry, "over " + BoundedXml.Size(maxEntryBytes));
                if (total > maxTotalBytes)
                    throw TooLarge(entry, "the book unpacks to over " + BoundedXml.Size(maxTotalBytes));
                output.Write(buffer, 0, count);
            }
        }
    }

    private static ConversionRefusedException TooLarge(ZipArchiveEntry entry, string reason) =>
        new("error.document_too_large", $"{entry.FullName}: {reason}");

    /// <summary>A path inside <paramref name="root"/> for an archive entry name, or null if it would escape.</summary>
    public static string? SafePath(string root, string entryName)
    {
        var relative = entryName.Replace('\\', '/').TrimStart('/');
        if (relative.Length == 0 || relative.Contains(':'))
            return null;
        try
        {
            var full = Path.GetFullPath(Path.Combine(root, relative));
            var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>A fresh folder inside the job's work directory.</summary>
    public static string NewFolder(string workDirectory, string prefix)
    {
        var folder = Path.Combine(workDirectory, $"{prefix}-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>
    /// A picture in a format every reading system shows: JPEG and PNG (plus GIF and SVG when
    /// <paramref name="gifAndSvg"/>) are kept, others are converted into <paramref name="folder"/> — to JPEG for
    /// opaque photos (WEBP, AVIF, ... would grow a lot as PNG), else PNG. Null when the file cannot be read.
    /// </summary>
    public static (string File, string MediaType)? CommonImage(string path, string folder, bool gifAndSvg)
    {
        var mediaType = ImageMediaType(path);
        if (mediaType is "image/jpeg" or "image/png" || gifAndSvg && mediaType is "image/gif" or "image/svg+xml")
            return (path, mediaType);
        try
        {
            using var image = new ImageMagick.MagickImage(path);
            DdsChannelOrder.Correct(path, image);
            var jpeg = !image.HasAlpha && mediaType is "image/webp" or "image/avif" or "image/jxl" or "image/tiff";
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, $"{Guid.NewGuid():N}.{(jpeg ? "jpg" : "png")}");
            image.Quality = 90;
            image.Write(file, jpeg ? ImageMagick.MagickFormat.Jpeg : ImageMagick.MagickFormat.Png);
            return (file, jpeg ? "image/jpeg" : "image/png");
        }
        catch (ImageMagick.MagickException)
        {
            return null;
        }
    }

    /// <summary>The media type of a picture file by extension, or null for files that are not pictures.</summary>
    public static string? ImageMediaType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".jpe" or ".jfif" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".svg" => "image/svg+xml",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".tif" or ".tiff" => "image/tiff",
        ".avif" => "image/avif",
        ".jxl" => "image/jxl",
        _ => null,
    };
}
