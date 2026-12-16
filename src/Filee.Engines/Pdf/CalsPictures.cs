// CALS Type 1 raster drawings → PDF (#2175): embeds the raw CCITT T.6 (Group 4) bitstream directly as a 1-bit
// /DeviceGray Image XObject with /Filter /CCITTFaxDecode (/K -1, /Columns, /Rows, /EndOfBlock false), avoiding any
// pixel decoding or recompression. Page size comes from rpelcnt, rdensty and rorient (or the preset's A4 / Letter
// setting), and the drawing is turned (and mirrored) into place via the PDF content stream's transformation matrix.

using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Filee.Engines.Pdf;

/// <summary>Writes a CALS Type 1 drawing to a single-page PDF with its CCITT Group 4 stream embedded unchanged.</summary>
internal static class CalsPictures
{
    private const double PointsPerInch = 72.0;
    private const double MillimetresPerInch = 25.4;

    /// <summary>
    /// Reads the CALS file at <see cref="ConversionStep.InputPath"/> and writes a one-page PDF via temp-then-move.
    /// </summary>
    public static IReadOnlyList<string> WritePdf(ConversionStep step, IProgress<double>? progress, CancellationToken ct)
    {
        var cals = Cals.Read(step.InputPath, ct);
        progress?.Report(0.4);

        var pdfOptions = step.Preset.Pdf;
        var dpi = step.Preset.Image.Dpi is > 0 ? step.Preset.Image.Dpi.Value : cals.Header.Dpi;
        // Orientations 5 to 8 lay the scan lines on their side, so width and height swap.
        var rotated = cals.Header.TiffOrientation >= 5;
        var displayWidthPx = rotated ? cals.Header.Height : cals.Header.Width;
        var displayHeightPx = rotated ? cals.Header.Width : cals.Header.Height;
        var imageWidthPt = displayWidthPx / (double)dpi * PointsPerInch;
        var imageHeightPt = displayHeightPx / (double)dpi * PointsPerInch;

        using var document = new PdfDocument();
        var page = document.AddPage();
        var (pageWidth, pageHeight) = pdfOptions.PageSize == PdfPageSize.FitImage
            ? (imageWidthPt, imageHeightPt)
            : StandardPageSize(pdfOptions.PageSize, imageWidthPt > imageHeightPt);
        page.Width = XUnit.FromPoint(pageWidth);
        page.Height = XUnit.FromPoint(pageHeight);

        var margin = pdfOptions.PageSize == PdfPageSize.FitImage ? 0 : pdfOptions.MarginMm / MillimetresPerInch * PointsPerInch;
        var boxWidth = Math.Max(1.0, pageWidth - 2 * margin);
        var boxHeight = Math.Max(1.0, pageHeight - 2 * margin);
        var scale = Math.Min(boxWidth / imageWidthPt, boxHeight / imageHeightPt);
        var drawWidth = imageWidthPt * scale;
        var drawHeight = imageHeightPt * scale;
        var boxX = margin + (boxWidth - drawWidth) / 2.0;
        var boxY = margin + (boxHeight - drawHeight) / 2.0;

        Place(document, page, cals, new XRect(boxX, boxY, drawWidth, drawHeight));
        ct.ThrowIfCancellationRequested();

        var output = step.Output.Allocate("pdf");
        if (output is null)
            return [];

        var directory = Path.GetDirectoryName(Path.GetFullPath(output))!;
        var temp = Path.Combine(directory, $".{Path.GetFileName(output)}.{Guid.NewGuid():N}.tmp");
        try
        {
            PdfSharpConverter.SaveDated(document, temp);
            ct.ThrowIfCancellationRequested();
            File.Move(temp, output, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }

        progress?.Report(1);
        return [output];
    }

    /// <summary>
    /// Embeds <paramref name="cals"/>'s raw CCITT Group 4 stream into <paramref name="page"/> inside
    /// <paramref name="box"/> (points from the top-left), turning and mirroring it as the header says via the CTM.
    /// </summary>
    private static void Place(PdfDocument document, PdfPage page, CalsImage cals, XRect box)
    {
        var decodeParms = new PdfDictionary(document);
        decodeParms.Elements.SetInteger("/K", -1);
        decodeParms.Elements.SetInteger("/Columns", cals.Header.Width);
        decodeParms.Elements.SetInteger("/Rows", cals.Header.Height);
        // CALS Type 1 streams may omit the trailing Group 4 EOFB code, so stop after Rows scan lines.
        decodeParms.Elements.SetBoolean("/EndOfBlock", false);
        // With /BlackIs1 false (ISO 32000-1 Table 11 default), CCITTFaxDecode outputs 0 for black runs and 1 for white
        // runs, matching /DeviceGray's default /Decode [0 1] so black drawing lines render black on white paper.
        decodeParms.Elements.SetBoolean("/BlackIs1", false);

        var image = new PdfDictionary(document);
        image.Elements.SetName("/Type", "/XObject");
        image.Elements.SetName("/Subtype", "/Image");
        image.Elements.SetInteger("/Width", cals.Header.Width);
        image.Elements.SetInteger("/Height", cals.Header.Height);
        image.Elements.SetName("/ColorSpace", "/DeviceGray");
        image.Elements.SetInteger("/BitsPerComponent", 1);
        image.Elements.SetName("/Filter", "/CCITTFaxDecode");
        image.Elements["/DecodeParms"] = decodeParms;
        image.CreateStream(cals.Data);
        document.Internals.AddObject(image);

        var resources = page.Resources;
        if (resources.Elements.GetDictionary("/XObject") is not { } xobjects)
        {
            xobjects = new PdfDictionary(document);
            resources.Elements["/XObject"] = xobjects;
        }
        var name = $"/FileeCals{xobjects.Elements.Count + 1}";
        xobjects.Elements[name] = image.Reference;

        // PDF coordinates measure from the bottom-left; turn the unit square [0,1]×[0,1] into the target box. The image's
        // first scan line is the square's top edge, so each matrix puts that edge where the TIFF orientation says.
        var bx = box.X;
        var by = page.Height.Point - box.Y - box.Height;
        var bw = box.Width;
        var bh = box.Height;

        var (a, b, c, d, e, f) = cals.Header.TiffOrientation switch
        {
            2 => (-bw, 0.0, 0.0, bh, bx + bw, by),
            3 => (-bw, 0.0, 0.0, -bh, bx + bw, by + bh),
            4 => (bw, 0.0, 0.0, -bh, bx, by + bh),
            5 => (0.0, -bh, -bw, 0.0, bx + bw, by + bh),
            6 => (0.0, -bh, bw, 0.0, bx, by + bh),
            7 => (0.0, bh, bw, 0.0, bx, by),
            8 => (0.0, bh, -bw, 0.0, bx + bw, by),
            _ => (bw, 0.0, 0.0, bh, bx, by),
        };
        var draw = string.Create(CultureInfo.InvariantCulture,
            $"q {a:0.###} {b:0.###} {c:0.###} {d:0.###} {e:0.###} {f:0.###} cm {name} Do Q\n");
        page.Contents.AppendContent().CreateStream(Encoding.ASCII.GetBytes(draw));
    }

    private static (double Width, double Height) StandardPageSize(PdfPageSize size, bool landscape)
    {
        var (w, h) = size switch
        {
            PdfPageSize.Letter => (612.0, 792.0),
            _ => (595.28, 841.89), // A4
        };
        return landscape ? (h, w) : (w, h);
    }
}
