// Comic book archives: CBZ (ZIP), CBR (RAR), CB7 (7-Zip), CBT (TAR) and CBC (a ZIP of CBZ files) are pictures in
// an archive, read with SharpCompress (MIT). Pages are sorted by name the way people number them ("page2" before
// "page10"). Comics become PDF (one page per picture, sized like the picture, JPEGs embedded as they are), EPUB
// (fixed layout) or CBZ; PDF becomes CBZ by rendering its pages with PDFium. A ZIP or RAR with pictures in it is
// already a CBZ or CBR: it is copied as it is, only its name changes (#1482).

using System.IO.Compression;
using Filee.Core.Conversion;
using Filee.Core.Platform;
using Filee.Engines.Pdf;
using ImageMagick;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PDFtoImage;
using SharpCompress.Archives;
using SkiaSharp;

// PDFtoImage marks its API for the platforms PDFium ships for (Windows, macOS, Linux, mobile); Filee only targets
// desktop platforms that are all covered.
#pragma warning disable CA1416

namespace Filee.Engines.Ebooks;

internal static class ComicBook
{
    private static readonly HashSet<string> PictureExtensions =
        [".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".gif", ".webp", ".bmp", ".avif", ".jxl", ".tif", ".tiff", ".heic", ".heif"];

    /// <summary>Extracts the pages of a comic archive into <paramref name="folder"/>, in reading order.</summary>
    public static List<string> ExtractPages(string path, string format, string folder, CancellationToken cancellationToken)
    {
        if (format == "cbc")
        {
            // A collection: the CBZ files inside, in the order of comics.txt ("file.cbz:Title" per line) or by name.
            var comics = ExtractArchive(path, EbookFiles.NewFolder(folder, "cbc"), f => Path.GetExtension(f).Equals(".cbz", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f).Equals("comics.txt", StringComparison.OrdinalIgnoreCase), cancellationToken);
            var list = comics.FirstOrDefault(c => Path.GetFileName(c).Equals("comics.txt", StringComparison.OrdinalIgnoreCase));
            var books = comics.Where(c => c != list).ToList();
            if (list is not null)
            {
                var order = File.ReadAllLines(list).Select(l => l.Split(':')[0].Trim()).Where(l => l.Length > 0).ToList();
                books = [.. books.OrderBy(b => order.FindIndex(o => b.EndsWith(o.Replace('/', Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) is var i and >= 0 ? i : int.MaxValue)];
            }
            return [.. books.SelectMany(book => ExtractPages(book, "cbz", EbookFiles.NewFolder(folder, "cbz"), cancellationToken))];
        }
        var pages = ExtractArchive(path, folder, f => PictureExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()), cancellationToken);
        if (pages.Count == 0)
            throw new InvalidDataException("The comic contains no pictures.");
        return pages;
    }

    /// <summary>
    /// Copies a ZIP or RAR byte for byte to a CBZ or CBR (<see cref="ConversionStep.To"/>). Its entries are only listed:
    /// an archive with no pictures is no comic, and comic readers can't open a password-protected one. Other files next
    /// to the pictures (ComicInfo.xml, a readme) are copied with them, as readers skip what isn't a page.
    /// </summary>
    public static IReadOnlyList<string> CopyAsComic(ConversionStep step, IProgress<double>? progress)
    {
        using (var archive = Open(step.InputPath))
        {
            var entries = archive.Entries.Where(e => !e.IsDirectory).ToList();
            if (entries.Any(e => e.IsEncrypted))
                throw new ConversionRefusedException("error.comic_password");
            if (!entries.Any(e => IsPage(e.Key)))
                throw new ConversionRefusedException("error.comic_no_pictures");
        }
        var output = step.Output.Allocate(step.To);
        if (output is null)
            return [];
        File.Copy(step.InputPath, output, overwrite: true);
        progress?.Report(1);
        return [output];
    }

    /// <summary>Whether an archive entry is a picture page, not a folder's macOS metadata or a hidden file.</summary>
    private static bool IsPage(string? key)
    {
        var name = Path.GetFileName((key ?? "").Replace('\\', '/'));
        return !Skipped(key, name) && PictureExtensions.Contains(Path.GetExtension(name).ToLowerInvariant());
    }

    private static bool Skipped(string? key, string name) =>
        (key ?? "").Contains("__MACOSX", StringComparison.OrdinalIgnoreCase) || name.StartsWith('.');

    private static IArchive Open(string path)
    {
        try
        {
            return ArchiveFactory.Open(path, null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or ArgumentException or NotSupportedException or SharpCompress.Common.ArchiveException)
        {
            throw new InvalidDataException("The comic archive cannot be opened (damaged, or not the format its extension says).", ex);
        }
    }

    /// <summary>Extracts the matching entries (skipping macOS metadata) and returns them sorted naturally by path.</summary>
    private static List<string> ExtractArchive(string path, string folder, Func<string, bool> wanted, CancellationToken cancellationToken)
    {
        var files = new List<(string Key, string File)>();
        using (var archive = Open(path))
        {
            if (archive.Entries.Any(e => IsEncrypted(archive, e)))
                throw new InvalidOperationException("The comic archive is password-protected.");
            if (archive.IsSolid || archive.Type == SharpCompress.Common.ArchiveType.SevenZip)
            {
                // Sequential extraction: random access would decompress a solid block again for every entry.
                using var reader = archive.ExtractAllEntries();
                while (reader.MoveToNextEntry())
                {
                    if (Wanted(reader.Entry) is { } target)
                    {
                        using var output = File.Create(target);
                        reader.WriteEntryTo(output);
                    }
                }
            }
            else
            {
                foreach (var entry in archive.Entries)
                {
                    if (Wanted(entry) is not { } target)
                        continue;
                    using var input = entry.OpenEntryStream();
                    using var output = File.Create(target);
                    input.CopyTo(output);
                }
            }
        }
        return [.. files.OrderBy(f => f.Key, NaturalComparer.Instance).Select(f => f.File)];

        // The file to extract an entry to, or null for folders, macOS metadata and unwanted files (encrypted entries were
        // refused above, before anything was written).
        string? Wanted(SharpCompress.Common.IEntry entry)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = entry.Key ?? "";
            var name = Path.GetFileName(key.Replace('\\', '/'));
            if (entry.IsDirectory || Skipped(key, name) || !wanted(name))
                return null;
            var target = Path.Combine(folder, $"{files.Count:00000}{Path.GetExtension(name).ToLowerInvariant()}");
            files.Add((key, target));
            return target;
        }
    }

    /// <summary>
    /// An encrypted entry. SharpCompress marks every empty 7z file (one without data) as encrypted, so for CB7 only
    /// entries with data count.
    /// </summary>
    private static bool IsEncrypted(IArchive archive, SharpCompress.Common.IEntry entry) =>
        entry.IsEncrypted && (archive.Type != SharpCompress.Common.ArchiveType.SevenZip || entry.Size > 0);

    /// <summary>One PDF page per picture, each as large as its picture (at its DPI, else 96 dpi).</summary>
    public static void ToPdf(IReadOnlyList<string> pages, string output, string workFolder, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var converted = EbookFiles.NewFolder(workFolder, "pdf-pages");
        using var document = new PdfDocument();
        for (var i = 0; i < pages.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // JPEG and PNG go in as they are (PDFsharp embeds JPEG data without re-encoding); others become one of them.
            if (EbookFiles.CommonImage(pages[i], converted, gifAndSvg: false) is not ({ } common, _))
                continue;
            var file = PdfPictures.Readable(common, converted);
            var info = new MagickImageInfo(file);
            var dpi = info.Density is { X: >= 36 } density ? density.Units == DensityUnit.PixelsPerCentimeter ? density.X * 2.54 : density.X : 96;
            using var image = XImage.FromFile(file);
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(info.Width / dpi * 72);
            page.Height = XUnit.FromPoint(info.Height / dpi * 72);
            using (var graphics = XGraphics.FromPdfPage(page))
                graphics.DrawImage(image, 0, 0, page.Width.Point, page.Height.Point);
            progress?.Report((i + 1.0) / pages.Count);
        }
        if (document.PageCount == 0)
            throw new InvalidDataException("The comic contains no readable pictures.");
        PdfSharpConverter.SaveDated(document, output);
    }

    /// <summary>Writes pages into a CBZ (stored: pictures do not compress further), numbered in order.</summary>
    public static void ToCbz(IReadOnlyList<string> pages, string output, CancellationToken cancellationToken)
    {
        var temp = output + ".tmp";
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            var digits = Math.Max(3, pages.Count.ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
            for (var i = 0; i < pages.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(digits, '0') + Path.GetExtension(pages[i]).ToLowerInvariant();
                zip.CreateEntryFromFile(pages[i], name, CompressionLevel.NoCompression);
            }
        }
        File.Move(temp, output, overwrite: true);
    }

    /// <summary>
    /// Renders the PDF's pages (the preset's page range) as JPEG files at the preset's DPI and quality. PDFtoImage
    /// serializes its calls into PDFium (not thread-safe), so this may run next to PdfiumConverter.
    /// </summary>
    public static List<string> RenderPdf(string pdf, ConversionStep step, string folder, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var bytes = PdfPreflight.Checked(File.ReadAllBytes(pdf), cancellationToken);
        var pageNumbers = PageRange.Parse(step.Preset.Pdf.PageRange, Conversion.GetPageCount(bytes, null));
        var dpi = Math.Clamp(step.Preset.Pdf.RenderDpi, 36, 600);
        var quality = Math.Clamp(step.Preset.Image.Quality, 1, 100);
        var options = new RenderOptions(Dpi: dpi, WithAnnotations: true, WithFormFill: true, BackgroundColor: SKColors.White);
        var pages = new List<string>();
        foreach (var bitmap in Conversion.ToImages(bytes, pageNumbers, null, options))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using (bitmap)
            using (var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, quality))
            {
                var file = Path.Combine(folder, $"{pages.Count + 1:00000}.jpg");
                File.WriteAllBytes(file, data.ToArray());
                pages.Add(file);
            }
            progress?.Report(0.9 * pages.Count / Math.Max(1, pageNumbers.Count));
        }
        return pages;
    }
}
