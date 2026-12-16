// Generic backup files (.bak, #1085): programs rename or copy files by adding or swapping the extension to .bak
// (report.pdf.bak, photo.bak), which hides the real format from extension-based routing. This engine sniffs the first
// bytes (and, for ZIP and OLE containers, a bounded look inside) to identify the underlying format (IEnvelopeOpener),
// using a compatible inner extension (photo.cr2.bak, photo.cr3.bak) to distinguish camera RAW from plain TIFF and to
// recognise Canon CR3, and passes an unchanged copy on under that format so every existing route applies.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Archives;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Formats;

/// <summary>Generic backup files (.bak) → the format recognised from their first bytes.</summary>
public sealed class BackupConverter : IConverter, IEnvelopeOpener
{
    private const int HeaderBytes = 4096;
    private const int MaxZipEntries = 10_000;
    private const int MaxMimeBytes = 256;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] TiffLittle = [0x49, 0x49, 0x2A, 0x00];
    private static readonly byte[] TiffBig = [0x4D, 0x4D, 0x00, 0x2A];
    private static readonly byte[] EbmlSignature = [0x1A, 0x45, 0xDF, 0xA3];
    private static readonly byte[] SevenZipSignature = [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];
    private static readonly byte[] Rar4Signature = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00];
    private static readonly byte[] Rar5Signature = [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00];
    private static readonly byte[] OleSignature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    internal static readonly string[] SupportedFormats =
    [
        "pdf",
        "png", "jpg", "gif", "bmp", "tiff", "webp", "avif", "heic", "raw",
        "rtf",
        "mp3", "wav", "flac", "ogg", "m4a",
        "mp4", "mov", "mkv", "webm", "avi",
        "7z", "rar", "gz",
        "docx", "xlsx", "xlsb", "pptx", "odt", "ods", "odp", "epub", "zip",
        "doc", "xls", "ppt",
        "dwg",
    ];

    public string Id => "backup";
    public string DisplayName => "Backup files (built-in)";
    public int MaxParallelism => 0;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
        [.. SupportedFormats.Select(to => new ConversionEdge("bak", to))];

    public EngineStatus GetStatus() => EngineStatus.Available("BAK → detected format", EngineVersions.BuiltIn);

    public bool Opens(string format) => format.Equals("bak", StringComparison.OrdinalIgnoreCase);

    public string InnerFormat(string path, string format) =>
        DetectKind(path) ?? throw new ConversionRefusedException("error.bak_unknown_format");

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(DetectKind(step.InputPath), step.To, StringComparison.OrdinalIgnoreCase))
            throw new ConversionRefusedException("error.bak_unknown_format");
        progress?.Report(0.1);

        var extension = string.Equals(step.To, "raw", StringComparison.OrdinalIgnoreCase)
            && InnerExtension(step.InputPath) is { } inner
            ? inner.ToLowerInvariant()
            : step.To;
        var output = step.Output.Allocate(extension);
        if (output is null)
            return [];

        var temp = $"{output}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var source = new FileStream(step.InputPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true))
            await using (var destination = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                await source.CopyToAsync(destination, cancellationToken);
            File.Move(temp, output, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }

        progress?.Report(1);
        return [output];
    }

    /// <summary>
    /// The registered format id recognised from the first bytes of <paramref name="path"/> (and, for ZIP and OLE
    /// containers, a bounded look inside), using a compatible inner extension (such as <c>photo.cr2.bak</c> or
    /// <c>photo.cr3.bak</c>) as a hint for camera RAW, or null when the file is empty, too short or not a recognised
    /// format.
    /// </summary>
    internal static string? DetectKind(string path)
    {
        var buffer = new byte[HeaderBytes];
        int read;
        using (var stream = File.OpenRead(path))
            read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (read == 0)
            return null;

        ReadOnlySpan<byte> head = buffer.AsSpan(0, read);
        var innerExtension = InnerExtension(path);

        if (head.StartsWith("%PDF-"u8))
            return "pdf";
        if (head.StartsWith(PngSignature))
            return "png";
        if (head.StartsWith(JpegSignature))
            return "jpg";
        if (head.StartsWith("GIF87a"u8) || head.StartsWith("GIF89a"u8))
            return "gif";
        if (head.Length >= 12 && head[..4].SequenceEqual("RIFF"u8))
            return DetectRiff(head);
        if (head.StartsWith(TiffLittle) || head.StartsWith(TiffBig))
            return IsTiffRawHint(innerExtension) ? "raw" : "tiff";
        if (IsBmp(head))
            return "bmp";
        if (head.StartsWith(@"{\rtf"u8))
            return "rtf";
        if (head.StartsWith("fLaC"u8))
            return "flac";
        if (head.StartsWith("OggS"u8))
            return "ogg";
        if (DetectIsoBmff(head, innerExtension) is { } isoFormat)
            return isoFormat;
        if (head.StartsWith(EbmlSignature))
            return DetectEbml(head);
        if (head.StartsWith(SevenZipSignature))
            return "7z";
        if (head.StartsWith(Rar5Signature) || head.StartsWith(Rar4Signature))
            return "rar";
        if (IsGzip(head))
            return "gz";
        if (head.StartsWith("PK\x03\x04"u8))
            return DetectZip(path);
        if (head.StartsWith(OleSignature))
            return DetectOle(path);
        if (IsMp3(head))
            return "mp3";
        if (IsDwg(head))
            return "dwg";

        return null;
    }

    private static string? DetectRiff(ReadOnlySpan<byte> head)
    {
        var form = head[8..12];
        if (form.SequenceEqual("WEBP"u8))
            return "webp";
        if (form.SequenceEqual("WAVE"u8))
            return "wav";
        if (form.SequenceEqual("AVI "u8))
            return "avi";
        return null;
    }

    private static bool IsBmp(ReadOnlySpan<byte> head)
    {
        // BITMAPFILEHEADER: "BM", total size, two zero reserved words, pixel data offset.
        if (head.Length < 14 || head[0] != (byte)'B' || head[1] != (byte)'M')
            return false;
        if (head[6] != 0 || head[7] != 0 || head[8] != 0 || head[9] != 0)
            return false;
        var fileSize = BinaryPrimitives.ReadUInt32LittleEndian(head[2..6]);
        var pixelOffset = BinaryPrimitives.ReadUInt32LittleEndian(head[10..14]);
        if (fileSize < 14 || pixelOffset < 14)
            return false;
        if (head.Length >= 18)
        {
            var dibSize = BinaryPrimitives.ReadUInt32LittleEndian(head[14..18]);
            if (dibSize is not (12 or 16 or 40 or 52 or 56 or 64 or 108 or 124))
                return false;
        }
        return true;
    }

    /// <summary>AutoCAD's .bak is a plain copy of the previous DWG, which starts with its version: AC1012 (R13) to AC1032 (2018).</summary>
    private static bool IsDwg(ReadOnlySpan<byte> head) =>
        head.Length >= 6 && head.StartsWith("AC10"u8) && char.IsAsciiDigit((char)head[4]) && char.IsAsciiDigit((char)head[5]);

    /// <summary>
    /// The extension immediately before trailing <c>.bak</c> suffixes (<c>photo.cr2.bak</c> → <c>"cr2"</c>), or null
    /// when <paramref name="path"/> is not a <c>.bak</c> or has no inner extension.
    /// </summary>
    private static string? InnerExtension(string path)
    {
        var name = Path.GetFileName(path);
        if (!name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
            return null;
        while (name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        var extension = FormatRegistry.ExtensionOf(name);
        return extension.Length > 0 ? extension : null;
    }

    private static bool IsTiffRawHint(string? innerExtension) =>
        innerExtension is not null
        && !innerExtension.Equals("cr3", StringComparison.OrdinalIgnoreCase)
        && FormatRegistry.FindByExtension(innerExtension)?.Id == "raw";

    private static bool IsCr3Hint(string? innerExtension) =>
        innerExtension is not null
        && innerExtension.Equals("cr3", StringComparison.OrdinalIgnoreCase)
        && FormatRegistry.FindByExtension(innerExtension)?.Id == "raw";

    private static string? DetectIsoBmff(ReadOnlySpan<byte> head, string? innerExtension)
    {
        if (head.Length < 12 || !head[4..8].SequenceEqual("ftyp"u8))
            return null;
        var boxSize = BinaryPrimitives.ReadUInt32BigEndian(head[..4]);
        if (boxSize is > 0 and < 12)
            return null;

        var major = head[8..12];
        foreach (var b in major)
        {
            if (b is < 0x20 or > 0x7E)
                return null;
        }

        if (major.SequenceEqual("qt  "u8))
            return "mov";
        if (major.SequenceEqual("M4A "u8))
            return "m4a";
        // Canon CR3 photos use the same container as MP4 but hold no video; recognise them as camera RAW when the
        // inner extension says CR3, and refuse otherwise so a bare .bak is never mistaken for MP4.
        if (major.SequenceEqual("crx "u8))
            return IsCr3Hint(innerExtension) ? "raw" : null;
        if (major.SequenceEqual("avif"u8) || major.SequenceEqual("avis"u8))
            return "avif";

        // Compatible brands begin at offset 16 (after the 4-byte minor version); an AVIF may list "mif1" first.
        var scanEnd = boxSize == 0
            ? Math.Min(head.Length, 64)
            : (int)Math.Min((long)Math.Min(head.Length, 64), boxSize);
        for (var offset = 16; offset + 4 <= scanEnd; offset += 4)
        {
            var brand = head.Slice(offset, 4);
            if (brand.SequenceEqual("avif"u8) || brand.SequenceEqual("avis"u8))
                return "avif";
        }

        if (major.SequenceEqual("heic"u8) || major.SequenceEqual("heix"u8)
            || major.SequenceEqual("heim"u8) || major.SequenceEqual("heis"u8)
            || major.SequenceEqual("hevc"u8) || major.SequenceEqual("hevx"u8)
            || major.SequenceEqual("mif1"u8) || major.SequenceEqual("msf1"u8))
            return "heic";

        return "mp4";
    }

    private static string DetectEbml(ReadOnlySpan<byte> head)
    {
        // Look for the EBML DocType element (ID 0x42 0x82) inside the opening header bytes.
        var limit = Math.Min(head.Length, 128);
        for (var i = 4; i + 3 < limit; i++)
        {
            if (head[i] != 0x42 || head[i + 1] != 0x82)
                continue;

            int length;
            int valueStart;
            if ((head[i + 2] & 0x80) != 0)
            {
                length = head[i + 2] & 0x7F;
                valueStart = i + 3;
            }
            else if (i + 4 <= limit && (head[i + 2] & 0x40) != 0)
            {
                length = ((head[i + 2] & 0x3F) << 8) | head[i + 3];
                valueStart = i + 4;
            }
            else
            {
                continue;
            }

            if (length == 4 && valueStart + 4 <= limit && head.Slice(valueStart, 4).SequenceEqual("webm"u8))
                return "webm";
            break;
        }
        return "mkv";
    }

    private static bool IsGzip(ReadOnlySpan<byte> head) =>
        head.Length >= 10
        && head[0] == 0x1F && head[1] == 0x8B && head[2] == 0x08
        && (head[3] & 0xE0) == 0;

    private static bool IsMp3(ReadOnlySpan<byte> head)
    {
        // ID3v2 tag header (10 bytes: "ID3", version < 0xFF, flags, 4 synchsafe size bytes).
        if (head.Length >= 10 && head[0] == (byte)'I' && head[1] == (byte)'D' && head[2] == (byte)'3'
            && head[3] < 0xFF && head[4] < 0xFF
            && (head[6] & 0x80) == 0 && (head[7] & 0x80) == 0 && (head[8] & 0x80) == 0 && (head[9] & 0x80) == 0)
            return true;

        // Raw MPEG-1/2/2.5 Layer III audio frame sync at offset 0 (layer == 1 excludes AAC ADTS, which uses layer == 0).
        if (head.Length >= 4 && head[0] == 0xFF && (head[1] & 0xE0) == 0xE0)
        {
            var version = (head[1] >> 3) & 0x03;
            var layer = (head[1] >> 1) & 0x03;
            var bitrate = (head[2] >> 4) & 0x0F;
            var sampleRate = (head[2] >> 2) & 0x03;
            if (version != 1 && layer == 1 && bitrate != 0x0F && sampleRate != 0x03)
                return true;
        }

        return false;
    }

    private static string? DetectZip(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            if (zip.Entries.Count > MaxZipEntries)
                return "zip";

            var hasWord = false;
            var hasExcel = false;
            var hasBinaryExcel = false;
            var hasPowerPoint = false;
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName == "mimetype" && entry.Length is > 0 and <= MaxMimeBytes)
                {
                    if (ReadZipMimeType(entry) is { } mimeFormat)
                        return mimeFormat;
                }
                else if (entry.FullName == "word/document.xml")
                    hasWord = true;
                else if (entry.FullName == "xl/workbook.xml")
                    hasExcel = true;
                else if (entry.FullName == "xl/workbook.bin")
                    hasBinaryExcel = true;
                else if (entry.FullName == "ppt/presentation.xml")
                    hasPowerPoint = true;
            }

            if (hasWord)
                return "docx";
            if (hasExcel)
                return "xlsx";
            if (hasBinaryExcel)
                return "xlsb";
            if (hasPowerPoint)
                return "pptx";
            return "zip";
        }
        catch (InvalidDataException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static string? ReadZipMimeType(ZipArchiveEntry entry)
    {
        var buffer = new byte[MaxMimeBytes];
        using var stream = entry.Open();
        var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        var mime = Encoding.ASCII.GetString(buffer, 0, read).Trim();
        return mime switch
        {
            "application/vnd.oasis.opendocument.text" => "odt",
            "application/vnd.oasis.opendocument.spreadsheet" => "ods",
            "application/vnd.oasis.opendocument.presentation" => "odp",
            "application/epub+zip" => "epub",
            _ => null,
        };
    }

    private static string? DetectOle(string path)
    {
        try
        {
            using var compound = CompoundFile.Open(path);
            if (compound.FindStream("WordDocument") is not null)
                return "doc";
            if (compound.FindStream("Workbook") is not null || compound.FindStream("Book") is not null)
                return "xls";
            if (compound.FindStream("PowerPoint Document") is not null)
                return "ppt";
            return null;
        }
        catch (ConversionRefusedException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }
}
