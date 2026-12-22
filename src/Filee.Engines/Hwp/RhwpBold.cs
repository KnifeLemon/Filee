// Makes the bold of a PDF from rhwp visible (issue #2346).
//
// A font without a bold style of its own (SimSun, SimHei, KaiTi, FangSong, ...) gets an imitated one: rhwp fills each
// letter and draws its outline on top, 2 % of the font size wide. An outline grows a stroke by half its width on each
// side, so that bold is all but invisible. Here that outline becomes as wide as other programs draw it.
//
// rhwp writes each letter as "<width> w 4 M 0 J 1 j [] 0 d 2 Tr q BT <matrix> Tm /<font> <size> Tf", and only an
// outline that is exactly 2 % of its letter's size is touched: an outline a document asks for keeps its width. That is
// the SVG backend's PDF; the direct one (spreadsheets) draws no imitated bold.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Filee.Engines.Pdf;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Hwp;

/// <summary>Widens the outline rhwp imitates a missing bold style with.</summary>
internal static partial class RhwpBold
{
    /// <summary>rhwp's outline, as a share of the font size.</summary>
    private const double Drawn = 0.02;

    /// <summary>The outline wanted: each side of a stroke grows by 2 % of the font size.</summary>
    private const double Wanted = 0.04;

    /// <summary>
    /// Widens the outlines in <paramref name="path"/>. The file stays as it is when it has none, or when PDFsharp can't
    /// read or write it, or the check of the file refuses it: a faint bold is better than no PDF.
    /// </summary>
    public static void Widen(string path, CancellationToken cancellationToken = default)
    {
        var temp = path + ".bold";
        try
        {
            // rhwp writes what the document holds (its pictures, its fonts): checked like any PDF Filee didn't write.
            using (var document = PdfObjectNesting.Open(path, PdfDocumentOpenMode.Modify, cancellationToken))
            {
                var changed = false;
                // rhwp draws a page's text in a form XObject, which the page's own content only places.
                foreach (var form in document.Internals.GetAllObjects().OfType<PdfDictionary>().ToList())
                {
                    if (form.Stream is null || form.Elements.GetName("/Subtype") != "/Form"
                        || WidenContent(form.Stream.UnfilteredValue) is not { } widened)
                        continue;
                    var packed = CmykPictures.Deflate(widened);
                    form.Stream.Value = packed;
                    form.Elements.SetName("/Filter", "/FlateDecode");
                    form.Elements.Remove("/DecodeParms");
                    form.Elements.SetInteger("/Length", packed.Length);
                    changed = true;
                }
                if (!changed)
                    return;
                PdfSharpConverter.SaveDated(document, temp);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Kept as rhwp wrote it.
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>The content stream with wider outlines, or null when it has none of rhwp's.</summary>
    internal static byte[]? WidenContent(byte[] content)
    {
        var changed = false;
        var text = Outline().Replace(Encoding.Latin1.GetString(content), match =>
        {
            var width = double.Parse(match.Groups["width"].ValueSpan, CultureInfo.InvariantCulture);
            var size = double.Parse(match.Groups["size"].ValueSpan, CultureInfo.InvariantCulture);
            if (size <= 0 || Math.Abs(width / size - Drawn) > 0.0005)
                return match.Value;
            changed = true;
            return (size * Wanted).ToString("0.####", CultureInfo.InvariantCulture) + match.Value[match.Groups["width"].Length..];
        });
        return changed ? Encoding.Latin1.GetBytes(text) : null;
    }

    [GeneratedRegex(@"(?<![\d.+-])(?<width>\d*\.?\d+) w\s+4 M\s+0 J\s+1 j\s+\[\] 0 d\s+2 Tr\s+q\s+BT\s+(?:[\d.+-]+ ){6}Tm\s+/\w+ (?<size>\d*\.?\d+) Tf\b")]
    private static partial Regex Outline();
}
