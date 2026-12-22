// Seals for OfdReader: an e-invoice's or a contract's seal is not drawn on the page but stored in its signature
// (Signs/Sign_n/SignedValue.dat, GM/T 0031 SES_Signature, DER). The seal picture inside it — PNG, JPEG, GIF, BMP or a
// small OFD package of its own (the red oval of 全国统一发票监制章 drawn with paths and rotated characters) — is shown
// where the signature's StampAnnot puts it, floating over the text like the stamp on paper. The signature itself is
// not checked: what is shown is the picture the file carries, not a verified seal.
//
// The DER is walked with bounds and a budget (lengths are checked against what is left, nesting and the number of
// elements are capped); a seal OFD is opened from memory with its own small limit and drawn as OFD pages are
// (OfdDocument), on a transparent picture.

using System.Xml.Linq;
using Filee.Engines.Xps;
using SkiaSharp;

namespace Filee.Engines.Ofd;

internal sealed partial class OfdReader
{
    /// <summary>Signatures read per document; stamps per signature.</summary>
    private const int MaxSignatures = 64, MaxStamps = 16;

    /// <summary>Largest SignedValue read (a signature with its certificates is a few KB).</summary>
    private const long MaxSignedValueBytes = 4L * 1024 * 1024;

    /// <summary>Seal drawing resolution (pixels per millimetre, about 300 dpi) and largest seal side (mm).</summary>
    private const float SealScale = 12, MaxSealSize = 200;

    /// <summary>
    /// Adds the seal of each signature (OFD.xml → Signatures.xml → Signature.xml) as a picture at its StampAnnot's
    /// boundary on the page it names. A damaged signature part leaves its seal out; the document still converts.
    /// </summary>
    private void AddSeals(XElement ofd, List<PageContent> pages)
    {
        var listPath = OfdPackage.Resolve("", Child(Child(ofd, "DocBody"), "Signatures")?.Value);
        if (Optional(listPath) is not { } list)
            return;
        var byId = pages.Where(p => p.Id is not null).GroupBy(p => p.Id!).ToDictionary(g => g.Key, g => g.First());
        foreach (var signature in Children(list, "Signature").Take(MaxSignatures))
        {
            var path = OfdPackage.Resolve(OfdPackage.DirName(listPath!), Attr(signature, "BaseLoc"));
            if (Optional(path) is not { } root)
                continue;
            var info = Child(root, "SignedInfo");
            var stamps = Children(info, "StampAnnot").Take(MaxStamps)
                .Select(s => (Page: Attr(s, "PageRef") is { } id ? byId.GetValueOrDefault(id) : null, Box: Box(Attr(s, "Boundary"))))
                .Where(s => s.Page is not null && s.Box is { Width: >= 1 and <= MaxSealSize, Height: >= 1 and <= MaxSealSize })
                .ToList();
            if (stamps.Count == 0)
                continue;
            var valuePath = OfdPackage.Resolve(OfdPackage.DirName(path!), Child(root, "SignedValue")?.Value);
            if (valuePath is null || _package.Read(valuePath, MaxSignedValueBytes) is not { } signed || SealFile(signed) is not { } file)
                continue;
            foreach (var (page, box) in stamps)
            {
                var (x, y, width, height) = box!.Value;
                if (x < page!.Width && y < page.Height && x + width > 0 && y + height > 0)
                    page.Pictures.Add(new Picture(null, file, x, y, width, height));
            }
        }
    }

    /// <summary>An XML part that may be missing or damaged (null then) without failing the conversion.</summary>
    private XElement? Optional(string? name)
    {
        try
        {
            return _package.LoadXml(name)?.Root;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>The seal picture of a signature as a file in the media folder; null when there is none Filee can show.</summary>
    private string? SealFile(byte[] signed)
    {
        if (SealPicture(signed) is not { } data)
            return null;
        try
        {
            return data is [0x50, 0x4B, ..] ? DrawSeal(data) : Save(data);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or System.Xml.XmlException)
        {
            return null; // a damaged seal is left out; the page still converts
        }
    }

    // ───────────────────────── DER ─────────────────────────

    /// <summary>
    /// The picture data of a seal (SES_ESPictrueInfo: SEQUENCE { type IA5String, data OCTET STRING, width, height }),
    /// the first such sequence in the signature whose type is a picture format; null when there is none.
    /// </summary>
    internal static byte[]? SealPicture(byte[] der)
    {
        var budget = 20_000;
        return Find(0, der.Length, 0);

        byte[]? Find(int start, int end, int depth)
        {
            for (var pos = start; pos < end && budget-- > 0;)
            {
                if (!Header(pos, end, out var tag, out var body, out var length))
                    return null;
                // Sequences, sets, tagged fields, and an octet string that holds DER again (a signed message around the seal).
                if (tag is 0x30 or 0x31 or 0xA0 or 0xA1 or 0xA2 or 0xA3 || (tag == 0x04 && length > 2 && der[body] == 0x30))
                {
                    if (tag == 0x30 && PictureInfo(body, body + length) is { } found)
                        return found;
                    if (depth < 12 && Find(body, body + length, depth + 1) is { } inner)
                        return inner;
                }
                pos = body + length;
            }
            return null;
        }

        byte[]? PictureInfo(int start, int end)
        {
            if (!Header(start, end, out var typeTag, out var typeBody, out var typeLength) || typeTag is not (0x16 or 0x0C or 0x13) || typeLength is < 2 or > 8)
                return null;
            var type = System.Text.Encoding.ASCII.GetString(der, typeBody, typeLength).Trim().ToLowerInvariant();
            if (type is not ("ofd" or "png" or "jpg" or "jpeg" or "gif" or "bmp" or "tif" or "tiff")
                || !Header(typeBody + typeLength, end, out var dataTag, out var dataBody, out var dataLength) || dataTag != 0x04 || dataLength == 0)
                return null;
            return der[dataBody..(dataBody + dataLength)];
        }

        // Tag, start and length of the element at pos; false when it is not well formed or runs past end.
        bool Header(int pos, int end, out int tag, out int body, out int length)
        {
            (tag, body, length) = (0, 0, 0);
            if (pos + 2 > end)
                return false;
            tag = der[pos];
            if ((tag & 0x1F) == 0x1F)
                return false; // multi-byte tags do not occur in a signature
            int first = der[pos + 1];
            body = pos + 2;
            if (first < 0x80)
            {
                length = first;
            }
            else
            {
                var count = first & 0x7F;
                if (count is 0 or > 4 || body + count > end)
                    return false;
                long value = 0;
                for (var i = 0; i < count; i++)
                    value = value << 8 | der[body + i];
                body += count;
                if (value > int.MaxValue)
                    return false;
                length = (int)value;
            }
            return length <= end - body;
        }
    }

    // ───────────────────────── Drawing a seal OFD ─────────────────────────

    /// <summary>The first page of a seal OFD drawn on a transparent PNG at its own size; null when it has none.</summary>
    private string? DrawSeal(byte[] zip)
    {
        using var seal = OfdDocument.OpenSeal(zip, new OfdSession(XpsLimits.Default));
        var page = seal.Page(0);
        var (width, height) = (page.Width / OfdDocument.PointsPerUnit, page.Height / OfdDocument.PointsPerUnit);
        if (width is < 1 or > MaxSealSize || height is < 1 or > MaxSealSize)
            return null;
        using var surface = SKSurface.Create(new SKImageInfo((int)Math.Ceiling(Math.Round(width * SealScale, 2)), (int)Math.Ceiling(Math.Round(height * SealScale, 2)), SKColorType.Rgba8888, SKAlphaType.Premul));
        if (surface is null)
            return null;
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.Scale(SealScale / OfdDocument.PointsPerUnit);
        page.Draw(surface.Canvas);

        using var image = surface.Snapshot();
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        Directory.CreateDirectory(_mediaFolder);
        var file = Path.Combine(_mediaFolder, $"ofd-{Guid.NewGuid():N}.png");
        using (var stream = File.Create(file))
            png.SaveTo(stream);
        return file;
    }
}
