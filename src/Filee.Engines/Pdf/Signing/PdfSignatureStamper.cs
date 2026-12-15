// Writes placed signatures onto the pages of a copy of a PDF. Each signature is added to the page's content as
// vector curves or one picture, so the page's own text and drawings stay as they were: nothing is rasterised.

using System.Globalization;
using System.Text;
using Filee.Core.Platform;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Pdf.Signing;

/// <summary>What stands in the way of signing a PDF.</summary>
public enum SigningCheck
{
    /// <summary>Nothing: the PDF can be signed.</summary>
    Ready,
    /// <summary>It has a certificate signature, which the signed copy would invalidate.</summary>
    CertificateSigned,
    /// <summary>It needs a password to be opened.</summary>
    PasswordProtected,
}

/// <summary>Draws signatures onto a copy of a PDF.</summary>
public static class PdfSignatureStamper
{
    /// <summary>What stands in the way of signing the PDF, checked before its window opens.</summary>
    public static SigningCheck Check(string path)
    {
        try
        {
            return HasCertificateSignature(path) ? SigningCheck.CertificateSigned : SigningCheck.Ready;
        }
        catch (InvalidOperationException ex) when (ex.Message == PdfDocumentReader.PasswordProtected().Message)
        {
            return SigningCheck.PasswordProtected;
        }
    }

    /// <summary>
    /// Whether the PDF carries a signature made with a certificate. Saving any change rewrites the file, which
    /// invalidates such a signature, so the user is asked first.
    /// </summary>
    /// <exception cref="InvalidOperationException">The PDF needs a password to be opened.</exception>
    public static bool HasCertificateSignature(string path)
    {
        using var document = PdfSharpConverter.Open(path, PdfDocumentOpenMode.Import);
        // A signature dictionary is the one holding the /ByteRange its digest covers. It is usually an object of its
        // own, the /V of a signature field, but it may also be written straight into the field.
        foreach (var item in document.Internals.GetAllObjects())
        {
            if (item is not PdfDictionary dictionary)
                continue;
            if (IsSignature(dictionary) || dictionary.Elements.Values.OfType<PdfDictionary>().Any(IsSignature))
                return true;
        }
        return false;

        static bool IsSignature(PdfDictionary dictionary) =>
            dictionary.Elements.ContainsKey("/ByteRange") && dictionary.Elements.ContainsKey("/Contents");
    }

    /// <summary>Saves a copy of <paramref name="inputPath"/> with the signatures drawn on top of their pages.</summary>
    /// <exception cref="InvalidOperationException">The PDF needs a password to be opened.</exception>
    /// <exception cref="ArgumentException">The copy would replace the original.</exception>
    public static void Stamp(string inputPath, string outputPath, IReadOnlyCollection<PlacedSignature> signatures,
        CancellationToken cancellationToken = default)
    {
        if (FileSystemPaths.Comparer.Equals(Path.GetFullPath(inputPath), Path.GetFullPath(outputPath)))
            throw new ArgumentException("The signed copy must not replace the original.", nameof(outputPath));

        using var document = PdfSharpConverter.OpenForChanges(inputPath, cancellationToken);
        var images = new Dictionary<RasterSignature, PdfImage>(ReferenceEqualityComparer.Instance);
        foreach (var group in signatures.GroupBy(signature => signature.PageIndex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (group.Key < 0 || group.Key >= document.PageCount)
                throw new ArgumentOutOfRangeException(nameof(signatures), $"The PDF has no page {group.Key + 1}.");
            var page = document.Pages[group.Key];
            var (toPage, width, height) = PageMatrix(page);
            // Undoes whatever graphics state the page's own content leaves behind, so it can't move or hide the ink.
            var content = new StringBuilder("\nQ\n");
            foreach (var signature in group)
            {
                var bounds = new RectD(signature.Bounds.X * width, signature.Bounds.Y * height,
                    signature.Bounds.Width * width, signature.Bounds.Height * height);
                if (signature.Art is VectorSignature vector)
                    DrawVector(content, vector, bounds, toPage);
                else if (signature.Art is RasterSignature raster)
                    DrawRaster(content, raster, bounds, toPage, page, document, images);
            }
            page.Contents.PrependContent().CreateStream("q\n"u8.ToArray());
            page.Contents.AppendContent().CreateStream(Encoding.ASCII.GetBytes(content.ToString()));
        }
        PdfSharpConverter.SaveDated(document, outputPath);
    }

    /// <summary>
    /// Maps points of the page as it is shown (from the top left of the visible area, Y down) to the page's own
    /// coordinates (Y up, before /Rotate), and gives the size it is shown at. The visible area is the crop box
    /// within the media box, which need not start at 0, 0.
    /// </summary>
    internal static (Func<PointD, PointD> ToPage, double Width, double Height) PageMatrix(PdfPage page)
    {
        var box = Box(page.MediaBox);
        if (page.Elements.ContainsKey("/CropBox"))
        {
            var crop = Box(page.CropBox);
            var left = Math.Max(box.Left, crop.Left);
            var bottom = Math.Max(box.Bottom, crop.Bottom);
            var right = Math.Min(box.Right, crop.Right);
            var top = Math.Min(box.Top, crop.Top);
            if (right > left && top > bottom)
                box = (left, bottom, right, top);
        }
        double boxWidth = box.Right - box.Left, boxHeight = box.Top - box.Bottom;
        return (((page.Rotate % 360) + 360) % 360) switch
        {
            90 => (p => new(box.Left + p.Y, box.Bottom + p.X), boxHeight, boxWidth),
            180 => (p => new(box.Right - p.X, box.Bottom + p.Y), boxWidth, boxHeight),
            270 => (p => new(box.Right - p.Y, box.Top - p.X), boxHeight, boxWidth),
            _ => (p => new(box.Left + p.X, box.Top - p.Y), boxWidth, boxHeight),
        };
    }

    private static (double Left, double Bottom, double Right, double Top) Box(PdfRectangle r) =>
        (Math.Min(r.X1, r.X2), Math.Min(r.Y1, r.Y2), Math.Max(r.X1, r.X2), Math.Max(r.Y1, r.Y2));

    private static void DrawVector(StringBuilder content, VectorSignature art, RectD bounds, Func<PointD, PointD> toPage)
    {
        double scaleX = bounds.Width / art.Width, scaleY = bounds.Height / art.Height;
        var path = SignaturePath.Parse(art.PathData)
            .Map(p => toPage(new(bounds.X + p.X * scaleX, bounds.Y + p.Y * scaleY)));
        var ink = InkColor.FromHex(art.Ink);

        content.Append("q\n").Append(CultureInfo.InvariantCulture,
            $"{ink.R / 255.0:0.####} {ink.G / 255.0:0.####} {ink.B / 255.0:0.####} rg\n");
        foreach (var command in path.Commands)
        {
            switch (command.Verb)
            {
                case PathVerb.Move:
                    Write(content, command.End).Append("m\n");
                    break;
                case PathVerb.Line:
                    Write(content, command.End).Append("l\n");
                    break;
                case PathVerb.Cubic:
                    Write(Write(Write(content, command.Control1), command.Control2), command.End).Append("c\n");
                    break;
                case PathVerb.Close:
                    content.Append("h\n");
                    break;
            }
        }
        // Non-zero winding: the overlapping circles and segments of a stroke add up instead of cancelling out.
        content.Append("f\nQ\n");
    }

    private static void DrawRaster(StringBuilder content, RasterSignature art, RectD bounds, Func<PointD, PointD> toPage,
        PdfPage page, PdfDocument document, Dictionary<RasterSignature, PdfImage> images)
    {
        if (!images.TryGetValue(art, out var image))
        {
            image = new PdfImage(document, XImage.FromStream(new MemoryStream(art.Png)));
            document.Internals.AddObject(image);
            images[art] = image;
        }

        var resources = page.Resources;
        var xObjects = resources.Elements.GetDictionary("/XObject");
        if (xObjects is null)
        {
            xObjects = new PdfDictionary(document);
            resources.Elements["/XObject"] = xObjects;
        }
        var name = $"/FileeSignature{Guid.NewGuid():N}";
        xObjects.Elements[name] = image.Reference!;

        // The unit square of a PDF image has its origin at the bottom left of the picture.
        var origin = toPage(new(bounds.X, bounds.Bottom));
        var right = toPage(new(bounds.Right, bounds.Bottom));
        var up = toPage(new(bounds.X, bounds.Y));
        content.Append("q\n");
        Write(content, new(right.X - origin.X, right.Y - origin.Y));
        Write(content, new(up.X - origin.X, up.Y - origin.Y));
        Write(content, origin).Append("cm\n").Append(name).Append(" Do\nQ\n");
    }

    private static StringBuilder Write(StringBuilder content, PointD p) =>
        content.Append(CultureInfo.InvariantCulture, $"{p.X:0.####} {p.Y:0.####} ");
}
