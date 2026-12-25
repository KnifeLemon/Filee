// Pictures placed in cells rather than over them (#2408), read from an XLSX or XLSB package:
//
// - Excel's "Place in Cell" and the IMAGE() function ([MS-XLSX] rich values): the cell holds #VALUE! for older readers and
//   a vm attribute, the 1-based index of a valueMetadata record in the metadata part. Its record of type XLRICHVALUE
//   names a rich value (xlrd:rvb i), whose structure says what it is: "_localImage" has the index of a relationship in
//   the rich value rels part, "_webimage" the index of a web image, with the copy of it Excel saved (blip) and how
//   IMAGE() sizes it. Other rich values (stocks, #SPILL! and the like) keep the text the cell holds.
//   XLSB has the metadata as records (XlsbReader.ValueMetadata) and the rich value parts as the same XML.
// - WPS: the cell's formula is DISPIMG("ID_…",1), which names a picture of the cellimages part; its a:srcRect is cut off.
//
// The cell then has a CellPicture and no text. A picture the package doesn't hold, or in a format that isn't drawn (EMF,
// WMF, TIFF, SVG), leaves the cell empty and is counted (Workbook.CellPicturesLeftOut).

using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Filee.Engines.Documents;
using Filee.Engines.Office.Ooxml;
using SkiaSharp;

namespace Filee.Engines.Office.Sheets;

/// <summary>How a picture in a cell is sized (the _webimage ImageSizing values).</summary>
internal enum CellPictureSizing
{
    /// <summary>As large as the cell allows with its proportions kept.</summary>
    Fit = 0,

    /// <summary>Stretched over the cell.</summary>
    Fill = 1,

    /// <summary>The picture's own size, cut off at the cell's edges.</summary>
    Original = 2,

    /// <summary>The size IMAGE() was given, cut off at the cell's edges.</summary>
    Custom = 3,
}

/// <summary>A picture that is a cell's value.</summary>
/// <param name="Data">The picture file (PNG, JPEG, GIF, BMP or WebP); cells with the same picture share it.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
internal sealed record CellPicture(byte[] Data, int Width, int Height)
{
    public CellPictureSizing Sizing { get; init; }

    /// <summary>The width and height IMAGE() was given in pixels (<see cref="CellPictureSizing.Custom"/>), or null.</summary>
    public (double Width, double Height)? Custom { get; init; }

    /// <summary>The file extension of <see cref="Data"/> without its dot.</summary>
    public string Extension => Data switch
    {
        [0xFF, 0xD8, ..] => "jpg",
        [(byte)'G', (byte)'I', (byte)'F', ..] => "gif",
        [(byte)'B', (byte)'M', ..] => "bmp",
        [(byte)'R', (byte)'I', (byte)'F', (byte)'F', ..] => "webp",
        _ => "png",
    };

    /// <summary>The picture file in a format every spreadsheet and document program reads: WebP as PNG, the rest as it is.</summary>
    public CellPicture Portable()
    {
        if (Extension != "webp")
            return this;
        using var encoded = SKData.CreateCopy(Data);
        using var image = SKImage.FromEncodedData(encoded);
        using var png = image?.Encode(SKEncodedImageFormat.Png, 100);
        return png is null ? this : this with { Data = png.ToArray() };
    }

    /// <summary>
    /// Where the picture goes in a cell of the given size (in points): placed by the cell's alignment, in the middle where
    /// the cell sets none. It may be larger than the cell, which then cuts it off.
    /// </summary>
    /// <param name="scale">Size on the page of what is a point on the sheet.</param>
    public SKRect Place(float width, float height, CellStyle style, float scale = 1)
    {
        const float PointsPerPixel = 0.75f;
        var (w, h) = Sizing switch
        {
            CellPictureSizing.Fill => (width, height),
            CellPictureSizing.Original => (Width * PointsPerPixel * scale, Height * PointsPerPixel * scale),
            CellPictureSizing.Custom when Custom is { } custom => ((float)custom.Width * PointsPerPixel * scale, (float)custom.Height * PointsPerPixel * scale),
            _ => Math.Min(width / Width, height / Height) is var fit ? (Width * fit, Height * fit) : default,
        };
        var x = style.Align switch
        {
            CellAlign.Left => 0,
            CellAlign.Right => width - w,
            _ => (width - w) / 2,
        };
        // Bottom is what a cell has that sets no vertical alignment.
        var y = style.VerticalAlign == CellVerticalAlign.Top ? 0 : (height - h) / 2;
        return SKRect.Create(x, y, w, h);
    }

    /// <summary>
    /// The box of the picture in the cell at <paramref name="row"/> and <paramref name="column"/> (its merged area) in points
    /// from the cell's corner, for the writers: within the cell, whose size is taken from the sheet's widths and heights.
    /// </summary>
    public SKRect PlaceIn(Worksheet sheet, int row, int column, CellStyle style)
    {
        const double DefaultRowHeight = 15;
        var area = sheet.Merges.FirstOrDefault(m => m.Top == row && m.Left == column, new CellRange(row, column, row, column));
        double width = 0, height = 0;
        for (var c = area.Left; c <= Math.Min(area.Right, SheetPagination.MaxColumn); c++)
        {
            // Excel's characters of the default font: 7 px each and 5 px of padding.
            if (!sheet.HiddenColumns.Contains(c))
                width += (Math.Clamp(sheet.ColumnWidth(c), 0, 255) * 7 + 5) * 0.75;
        }
        for (var r = area.Top; r <= Math.Min(area.Bottom, SheetPagination.MaxRow); r++)
        {
            if (!sheet.HiddenRows.Contains(r))
                height += sheet.RowHeights.TryGetValue(r, out var set) ? set
                    : sheet.AutoRowHeights.TryGetValue(r, out var fitted) ? fitted : sheet.DefaultRowHeight ?? DefaultRowHeight;
        }
        var (cellWidth, cellHeight) = ((float)Math.Max(1, width), (float)Math.Max(1, height));
        var box = Place(cellWidth, cellHeight, style);
        if (box.Width <= cellWidth + 0.01f && box.Height <= cellHeight + 0.01f)
            return box;
        return (this with { Sizing = CellPictureSizing.Fit }).Place(cellWidth, cellHeight, style);
    }
}

/// <summary>The pictures in cells of one XLSX or XLSB package, read when a cell first asks for one.</summary>
/// <param name="valueMetadata">The rich value each value metadata record of a metadata part names (-1 for none), where the part isn't XML.</param>
internal sealed partial class CellPictures(OpcPackage package, string workbookPath, Func<string, List<int>>? valueMetadata = null)
{
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace Xdr = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";

    /// <summary>Bytes of one picture read at most.</summary>
    private const long MaxPictureBytes = 64L * 1024 * 1024;

    /// <summary>What a rich value is when it is a picture: the part it is in (null when the package doesn't hold it) and its sizing.</summary>
    private sealed record RichPicture(string? Part, CellPictureSizing Sizing, (double, double)? Custom);

    private readonly Dictionary<string, CellPicture?> _pictures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, CellPicture?> _byMetadata = [];
    private List<RichPicture?>? _rich;
    private Dictionary<string, (string? Part, (double Left, double Top, double Right, double Bottom) Crop)>? _wps;
    private readonly Dictionary<string, CellPicture?> _byName = new(StringComparer.Ordinal);

    /// <summary>Cells whose picture isn't there or can't be drawn.</summary>
    public int LeftOut { get; private set; }

    /// <summary>
    /// <paramref name="cell"/> with its picture instead of its text when the XLSX cell <paramref name="xml"/> holds one; else as it is.
    /// </summary>
    public SheetCell Apply(XElement xml, SheetCell cell) => Apply(
        int.TryParse((string?)xml.Attribute("vm"), NumberStyles.None, CultureInfo.InvariantCulture, out var metadata) ? metadata : 0,
        Named(xml, "f").FirstOrDefault()?.Value, cell);

    /// <param name="metadata">The cell's value metadata record, from 1; 0 for none.</param>
    /// <param name="formula">The cell's formula, where it is known.</param>
    public SheetCell Apply(int metadata, string? formula, SheetCell cell)
    {
        CellPicture? picture;
        if (metadata > 0 && metadata <= (_rich ??= Guarded(RichPictures, [])).Count && _rich[metadata - 1] is { } rich)
        {
            if (!_byMetadata.TryGetValue(metadata, out picture))
                _byMetadata[metadata] = picture = rich.Part is null || Picture(rich.Part) is not { } data ? null : data with { Sizing = rich.Sizing, Custom = rich.Custom };
        }
        else if (WpsId(formula, cell.Text) is { } id)
        {
            _wps ??= Guarded(WpsPictures, new(StringComparer.Ordinal));
            if (!_byName.TryGetValue(id, out picture))
                _byName[id] = picture = _wps.TryGetValue(id, out var named) && named.Part is not null && Picture(named.Part) is { } whole ? Cropped(whole, named.Crop) : null;
        }
        else
        {
            return cell;
        }
        if (picture is null)
            LeftOut++;
        return new SheetCell("", cell.Style) { Picture = picture };
    }

    /// <summary>A damaged part leaves the pictures out, not the sheet.</summary>
    private static T Guarded<T>(Func<T> read, T none)
    {
        try
        {
            return read();
        }
        catch (InvalidDataException)
        {
            return none;
        }
    }

    /// <summary>A picture part Skia can draw; null for the rest.</summary>
    private CellPicture? Picture(string part)
    {
        if (_pictures.TryGetValue(part, out var known))
            return known;
        CellPicture? picture = null;
        if (package.Bytes(part, MaxPictureBytes) is { Length: > 0 } data)
        {
            // Skia reads the header only; a size it can't hold is left out before anything decodes it.
            using var encoded = SKData.CreateCopy(data);
            using var codec = SKCodec.Create(encoded);
            if (codec?.Info is { Width: > 0, Height: > 0 } info && (long)info.Width * info.Height <= DocumentLimits.Default.MaxPicturePixels)
            {
                // A photo taken with the camera on its side is drawn upright.
                var turned = codec.EncodedOrigin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
                picture = turned ? new CellPicture(data, info.Height, info.Width) : new CellPicture(data, info.Width, info.Height);
            }
        }
        return _pictures[part] = picture;
    }

    /// <summary>
    /// The picture with these parts of its width and height cut off, as a file of its own (a JPEG stays one, the rest are
    /// PNG): whatever shows it then needs to know nothing of the crop. As it is when nothing would be left of it.
    /// </summary>
    private static CellPicture Cropped(CellPicture picture, (double Left, double Top, double Right, double Bottom) crop)
    {
        // A negative edge would add space around the picture: not done.
        var (left, top, right, bottom) = (Math.Max(0, crop.Left), Math.Max(0, crop.Top), Math.Max(0, crop.Right), Math.Max(0, crop.Bottom));
        if (left + top + right + bottom == 0 || left + right >= 1 || top + bottom >= 1)
            return picture;
        using var encoded = SKData.CreateCopy(picture.Data);
        using var image = SKImage.FromEncodedData(encoded);
        if (image is null)
            return picture;
        var (x, y) = ((int)Math.Round(image.Width * left), (int)Math.Round(image.Height * top));
        var width = Math.Clamp((int)Math.Round(image.Width * (1 - left - right)), 1, Math.Max(1, image.Width - x));
        var height = Math.Clamp((int)Math.Round(image.Height * (1 - top - bottom)), 1, Math.Max(1, image.Height - y));
        using var rest = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(rest))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawImage(image, -x, -y);
        }
        using var file = picture.Extension == "jpg" ? rest.Encode(SKEncodedImageFormat.Jpeg, 95) : rest.Encode(SKEncodedImageFormat.Png, 100);
        return file is null ? picture : new CellPicture(file.ToArray(), width, height);
    }

    // ───────────────────────── Excel ─────────────────────────

    /// <summary>What each valueMetadata record is as a picture, null for the records that aren't one.</summary>
    private List<RichPicture?> RichPictures()
    {
        if (package.TargetOfType(workbookPath, "/sheetMetadata") is not { } metadataPath
            || package.TargetOfType(workbookPath, "/rdRichValue") is not { } dataPath || package.Part(dataPath)?.Root is not { } data
            || package.TargetOfType(workbookPath, "/rdRichValueStructure") is not { } structurePath || package.Part(structurePath)?.Root is not { } structures)
            return [];
        var kinds = Named(structures, "s").Select(s => (Type: (string?)s.Attribute("t"), Keys: Named(s, "k").Select(k => (string?)k.Attribute("n") ?? "").ToList())).ToList();
        var relsPath = package.TargetOfType(workbookPath, "/richValueRel");
        var rels = relsPath is null ? [] : Named(package.Part(relsPath)?.Root, "rel").Select(r => package.Target(relsPath, (string?)r.Attribute(R + "id"))).ToList();
        var webPath = package.TargetOfType(workbookPath, "/rdRichValueWebImage");
        var web = webPath is null ? [] : Named(package.Part(webPath)?.Root, "webImageSrd")
            .Select(w => package.Target(webPath, (string?)Named(w, "blip").FirstOrDefault()?.Attribute(R + "id"))).ToList();
        var values = Named(data, "rv").Select(Value).ToList();

        return [.. (valueMetadata?.Invoke(metadataPath) ?? ValueMetadata(package.Part(metadataPath)?.Root)).Select(value => At(values, value))];

        RichPicture? Value(XElement value)
        {
            var (kind, keys) = At(kinds, Index(value.Attribute("s")));
            if (kind is not ("_localImage" or "_webimage"))
                return null;
            var fields = keys.Zip(Named(value, "v"), (key, v) => (key, v.Value)).ToList();
            string? Field(string key) => fields.Where(f => f.key == key).Select(f => f.Value).FirstOrDefault();
            double Size(string key) => double.TryParse(Field(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var size) && size is > 0 and < 10_000 ? size : 0;
            if (kind == "_localImage")
                return new RichPicture(At(rels, Index(Field("_rvRel:LocalImageIdentifier"))), CellPictureSizing.Fit, null);
            var sizing = Index(Field("ImageSizing")) is >= 0 and <= 3 and var mode ? (CellPictureSizing)mode : CellPictureSizing.Fit;
            (double, double)? custom = Size("ImageWidth") is > 0 and var width && Size("ImageHeight") is > 0 and var height ? (width, height) : null;
            return new RichPicture(At(web, Index(Field("WebImageIdentifier"))),
                sizing == CellPictureSizing.Custom && custom is null ? CellPictureSizing.Fit : sizing, custom);
        }
    }

    /// <summary>The rich value each valueMetadata record of an XML metadata part names, -1 for the records that name none.</summary>
    private static List<int> ValueMetadata(XElement? metadata)
    {
        // The records of type XLRICHVALUE point into the future metadata of that name, which points to the rich value.
        var type = Named(Named(metadata, "metadataTypes").FirstOrDefault(), "metadataType").Select(t => (string?)t.Attribute("name")).ToList().IndexOf("XLRICHVALUE") + 1;
        var blocks = Named(Named(metadata, "futureMetadata").FirstOrDefault(f => (string?)f.Attribute("name") == "XLRICHVALUE"), "bk")
            .Select(b => Index(b.Descendants().FirstOrDefault(e => e.Name.LocalName == "rvb")?.Attribute("i"))).ToList();
        return [.. Named(Named(metadata, "valueMetadata").FirstOrDefault(), "bk")
            .Select(b => Named(b, "rc").FirstOrDefault(rc => Index(rc.Attribute("t")) == type) is { } record
                && Index(record.Attribute("v")) is >= 0 and var block && block < blocks.Count ? blocks[block] : -1)];
    }

    /// <summary>Child elements by local name: the parts' namespaces carry the year they were added in.</summary>
    private static IEnumerable<XElement> Named(XElement? parent, string name) => parent?.Elements().Where(e => e.Name.LocalName == name) ?? [];

    private static int Index(XAttribute? attribute) => Index(attribute?.Value);

    private static int Index(string? value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : -1;

    private static T? At<T>(List<T> list, int index) => index >= 0 && index < list.Count ? list[index] : default;

    // ───────────────────────── WPS ─────────────────────────

    /// <summary>The picture a cell's DISPIMG names, from its formula or the text WPS saved for it; null for other cells.</summary>
    private static string? WpsId(string? formula, string text)
    {
        if (formula?.Contains("DISPIMG", StringComparison.OrdinalIgnoreCase) == true && DispImg().Match(formula) is { Success: true } inFormula)
            return inFormula.Groups[1].Value;
        return text.StartsWith("=DISPIMG(", StringComparison.OrdinalIgnoreCase) && DispImg().Match(text) is { Success: true } inText ? inText.Groups[1].Value : null;
    }

    [GeneratedRegex("""^\s*=?\s*(?:_xlfn\.)?DISPIMG\(\s*"([^"]{1,255})"\s*(?:,[^()"]{0,20})?\)\s*$""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DispImg();

    /// <summary>The pictures of the cellimages part by name, with what is cut off their edges; the part is null for one whose file isn't in the package.</summary>
    private Dictionary<string, (string? Part, (double, double, double, double) Crop)> WpsPictures()
    {
        var pictures = new Dictionary<string, (string?, (double, double, double, double))>(StringComparer.Ordinal);
        var path = package.TargetOfType(workbookPath, "/cellImage") ?? "xl/cellimages.xml";
        foreach (var picture in Named(package.Part(path)?.Root, "cellImage").Select(c => c.Element(Xdr + "pic")))
        {
            if ((string?)picture?.Element(Xdr + "nvPicPr")?.Element(Xdr + "cNvPr")?.Attribute("name") is not { } name)
                continue;
            var fill = picture.Element(Xdr + "blipFill");
            double Edge(string edge) => XlsxDrawing.Fraction(fill?.Element(A + "srcRect")?.Attribute(edge));
            pictures.TryAdd(name, (package.Target(path, (string?)fill?.Element(A + "blip")?.Attribute(R + "embed")), (Edge("l"), Edge("t"), Edge("r"), Edge("b"))));
        }
        return pictures;
    }
}

/// <summary>The picture files a writer puts into a package, each once however many cells show it.</summary>
internal sealed class CellPictureFiles
{
    private readonly Dictionary<byte[], string> _names = new(ReferenceEqualityComparer.Instance);

    /// <summary>The files in the order they were added: name ("image1.png") and content.</summary>
    public List<(string Name, byte[] Data)> Files { get; } = [];

    /// <summary>The name of the file with <paramref name="picture"/>, added when it is new.</summary>
    public string Name(CellPicture picture)
    {
        if (_names.TryGetValue(picture.Data, out var name))
            return name;
        var file = picture.Portable();
        return Add(picture.Data, file.Data, file.Extension);
    }

    /// <summary>The name of the file with a picture as a workbook had it, or null when it isn't one every spreadsheet program shows.</summary>
    public string? Name(byte[] data)
    {
        if (_names.TryGetValue(data, out var name))
            return name;
        string? extension = data switch
        {
            [0x89, (byte)'P', (byte)'N', (byte)'G', ..] => "png",
            [0xFF, 0xD8, 0xFF, ..] => "jpg",
            [(byte)'G', (byte)'I', (byte)'F', (byte)'8', ..] => "gif",
            [(byte)'B', (byte)'M', ..] => "bmp",
            [0x01, 0, 0, 0, ..] when data.Length > 44 && data.AsSpan(40, 4).SequenceEqual(" EMF"u8) => "emf",
            [0xD7, 0xCD, 0xC6, 0x9A, ..] => "wmf",
            _ => null,
        };
        return extension is null ? null : Add(data, data, extension);
    }

    private string Add(byte[] key, byte[] data, string extension)
    {
        var name = string.Create(CultureInfo.InvariantCulture, $"image{Files.Count + 1}.{extension}");
        Files.Add((name, data));
        return _names[key] = name;
    }

    /// <summary>The MIME type of a file by its extension.</summary>
    public static string MediaType(string name) => Path.GetExtension(name) switch
    {
        ".jpg" => "image/jpeg",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".webp" => "image/webp",
        ".emf" => "image/x-emf",
        ".wmf" => "image/x-wmf",
        _ => "image/png",
    };
}
