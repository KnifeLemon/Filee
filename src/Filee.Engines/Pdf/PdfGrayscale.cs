// Turns a PDF gray in place (#1930) without an external engine: every colour the pages, forms, patterns, Type 3 glyphs
// and annotation appearances set (PdfGrayContent), shadings (PdfGrayShadings), pictures (PdfGrayPictures), the colours
// annotations, form fields and bookmarks carry themselves, and the colour spaces of transparency groups. Text stays
// text and drawings stay vectors; links, bookmarks, form fields, tags, layers, attachments and page boxes aren't
// touched, and no page becomes a picture.
//
// The gray of a colour is the one as light as the colour is (PdfGray): its luminance from the sRGB primaries, written
// through sRGB's own curve. That is what a colour-managed conversion to a gray profile with sRGB's curve gives, which
// is how Ghostscript's documentation describes its default (default_rgb.icc → default_gray.icc, relative
// colorimetric), so files look as they did when the preset ran Ghostscript. ISO 32000's plain formula (0.3 R + 0.59 G
// + 0.11 B) would turn blue almost black and red much darker. CMYK is as light as inks on paper are (cyan is no bright
// turquoise): the lightness of the solid inks and their overprints, as SWOP presses print them, mixed by coverage. Black
// ink alone keeps its value, so 100 % black text is black, not the dark gray a press profile makes of it. Colours with
// an ICC profile that has lookup tables are as light as the profile says (PdfIccGray).
//
// Left as they are: soft masks (they are transparency, not colour), so the groups a graphics state's /SMask draws are
// not walked into; gray pictures, JBIG2 and fax ones among them. A signature is taken out of its field, because the
// changed file would only show it as broken, as is an XFA copy of the form, whose colours would come back. Pictures
// that can't be decoded keep their colours and are counted.

using Filee.Core.Conversion;
using Filee.Engines.Documents;
using Filee.Engines.Pdf.PostScript;
using PdfSharp.Pdf;

namespace Filee.Engines.Pdf;

/// <summary>The gray of a colour.</summary>
internal static class PdfGray
{
    /// <summary>Luminance of sRGB's red, green and blue (the Y column of its D50 primaries, summing to 1).</summary>
    private static readonly double[] Weights = MakeWeights();

    private static readonly double[] Linear = [.. Enumerable.Range(0, 256).Select(i => SrgbProfile.ToLinear(i / 255.0))];

    /// <summary>The encoded gray (0–255) of a luminance in steps of 1/65535.</summary>
    private static readonly byte[] Encoded = [.. Enumerable.Range(0, 65_536).Select(i => (byte)Math.Round(Encode(i / 65_535.0) * 255))];

    private static double[] MakeWeights()
    {
        var columns = SrgbProfile.AdaptedPrimaries();
        var sum = columns.Sum(c => c[1]);
        return [.. columns.Select(c => c[1] / sum)];
    }

    /// <summary>A luminance (0–1) through sRGB's curve.</summary>
    public static double Encode(double luminance) =>
        luminance <= 0 ? 0 : luminance >= 1 ? 1 : luminance <= 0.0031308 ? 12.92 * luminance : 1.055 * Math.Pow(luminance, 1 / 2.4) - 0.055;

    public static double Of(double r, double g, double b)
    {
        // A gray stays what it is, to the last digit.
        if (r == g && g == b)
            return Math.Clamp(r, 0, 1);
        return Encode(Weights[0] * SrgbProfile.ToLinear(Math.Clamp(r, 0, 1)) + Weights[1] * SrgbProfile.ToLinear(Math.Clamp(g, 0, 1))
                      + Weights[2] * SrgbProfile.ToLinear(Math.Clamp(b, 0, 1)));
    }

    public static byte Of(byte r, byte g, byte b) =>
        r == g && g == b ? r : Encoded[(int)Math.Round((Weights[0] * Linear[r] + Weights[1] * Linear[g] + Weights[2] * Linear[b]) * 65_535)];

    /// <summary>
    /// The gray (0–255) of the solid inks in sRGB as SWOP prints them, by which are printed: bit 0 cyan, 1 magenta, 2 yellow.
    /// </summary>
    private static readonly double[] Solids =
    [
        255,
        Of(0, 174, 239), Of(236, 0, 140), Of(46, 49, 146),
        Of(255, 242, 0), Of(0, 166, 81), Of(237, 28, 36), Of(55, 52, 53),
    ];

    /// <summary>What an ink of 0–255 covers.</summary>
    private static readonly double[] Covered = [.. Enumerable.Range(0, 256).Select(i => Cover(i / 255.0))];

    /// <summary>The part of the paper an ink covers: dots grow in print, 50 % covers about 58 %.</summary>
    private static double Cover(double ink)
    {
        ink = Math.Clamp(ink, 0, 1);
        return ink + 0.32 * ink * (1 - ink);
    }

    /// <summary>The gray of an ink mix (0–1 each).</summary>
    public static double Of(double c, double m, double y, double k) =>
        Mix(Cover(c), Cover(m), Cover(y)) / 255 * (1 - Math.Clamp(k, 0, 1));

    public static byte Of(byte c, byte m, byte y, byte k) => (byte)Math.Round(Mix(Covered[c], Covered[m], Covered[y]) * (255 - k) / 255);

    /// <summary>The solids and bare paper, each by the area that has them.</summary>
    private static double Mix(double cyan, double magenta, double yellow)
    {
        double Between(int without, int with, double part) => Solids[without] + (Solids[with] - Solids[without]) * part;
        var plain = Between(0, 1, cyan) * (1 - magenta) + Between(2, 3, cyan) * magenta;
        var yellowed = Between(4, 5, cyan) * (1 - magenta) + Between(6, 7, cyan) * magenta;
        return plain * (1 - yellow) + yellowed * yellow;
    }

    public static double Of(DeviceColor color) => color.Kind switch
    {
        DeviceKind.Gray => Math.Clamp(color.C0, 0, 1),
        DeviceKind.Rgb => Of(color.C0, color.C1, color.C2),
        _ => Of(color.C0, color.C1, color.C2, color.C3),
    };
}

internal static class PdfGrayscale
{
    /// <summary>Arrays that give an annotation, its button or a bookmark a colour.</summary>
    private static readonly string[] AnnotationColors = ["/C", "/IC"], ButtonColors = ["/BG", "/BC"];

    /// <summary>What the document holds that may have a colour.</summary>
    private sealed class Reached
    {
        public List<PdfDictionary> Dictionaries { get; } = [];

        /// <summary>The resources a form, glyph or pattern without its own draws with: those of what draws it.</summary>
        public Dictionary<PdfDictionary, PdfDictionary> Inherited { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>A graphics state has a soft mask, whose content keeps its colour spaces.</summary>
        public bool SoftMasks { get; set; }
    }

    /// <summary>Makes <paramref name="document"/> gray; save it afterwards. Returns how many pictures kept their colours.</summary>
    /// <exception cref="ConversionRefusedException">It has more objects or content than Filee takes.</exception>
    public static int Convert(PdfDocument document, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var catalog = document.Internals.Catalog;
        var form = PdfObjects.Dictionary(catalog, "/AcroForm");
        DropSignatures(catalog, form);
        var reached = Walk(catalog, cancellationToken);
        FindInherited(document, reached, form);

        // The content first: it is read with the resources as they were.
        var content = new PdfGrayContent(document, cancellationToken);
        foreach (var page in document.Pages)
            content.Page(page);
        foreach (var dictionary in reached.Dictionaries)
        {
            PdfDictionary? Resources(PdfDictionary drawn) =>
                PdfObjects.Dictionary(drawn, "/Resources") ?? reached.Inherited.GetValueOrDefault(drawn);
            if (dictionary.Stream is not null && (PdfObjects.Name(dictionary, "/Subtype") == "Form" || PdfObjects.Number(dictionary, "/PatternType", 0) == 1))
                content.Stream(dictionary, Resources(dictionary));
            if (PdfObjects.Name(dictionary, "/Subtype") == "Type3" && PdfObjects.Dictionary(dictionary, "/CharProcs") is { } glyphs)
            {
                foreach (var key in glyphs.Elements.Keys)
                {
                    if (PdfObjects.Get(glyphs, key) is PdfDictionary { Stream: not null } glyph)
                        content.Stream(glyph, Resources(dictionary));
                }
            }
            if (PdfObjects.Get(dictionary, "/DA") is PdfString appearance)
                dictionary.Elements["/DA"] = Text(content.Text(PdfObjects.Bytes(appearance), PdfObjects.Dictionary(form, "/DR")));
        }
        progress?.Report(0.2);

        var pictures = new PdfGrayPictures(document, cancellationToken);
        var done = 0;
        foreach (var dictionary in reached.Dictionaries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (dictionary.Stream is not null && PdfObjects.Name(dictionary, "/Subtype") == "Image")
                pictures.Convert(dictionary);
            if (dictionary.Elements.ContainsKey("/ShadingType"))
                PdfGrayShadings.Convert(document, dictionary);
            if (++done % 256 == 0)
                progress?.Report(0.2 + 0.75 * done / reached.Dictionaries.Count);
        }
        foreach (var dictionary in reached.Dictionaries)
        {
            ColorSpaces(document, dictionary, reached.SoftMasks);
            Colors(document, dictionary);
        }
        foreach (var page in document.Pages)
        {
            // PDFsharp would give a page without a group one that blends in RGB when it saves.
            if (page.Elements.ContainsKey("/Group"))
                continue;
            var group = new PdfDictionary(document);
            group.Elements["/S"] = new PdfName("/Transparency");
            group.Elements["/CS"] = new PdfName("/DeviceGray");
            page.Elements["/Group"] = group;
        }
        progress?.Report(1);
        return pictures.Kept;
    }

    /// <summary>Every dictionary reachable from the catalog, but for tags and what a soft mask draws.</summary>
    private static Reached Walk(PdfDictionary catalog, CancellationToken cancellationToken)
    {
        var reached = new Reached();
        var seen = new HashSet<PdfItem>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfItem?>([catalog]);
        while (pending.TryPop(out var item))
        {
            switch (PdfObjects.Resolve(item))
            {
                case PdfDictionary dictionary when seen.Add(dictionary):
                    reached.Dictionaries.Add(dictionary);
                    foreach (var (key, value) in dictionary.Elements)
                    {
                        if (key == "/StructTreeRoot")
                            continue;
                        if (key == "/SMask" && PdfObjects.Resolve(value) is PdfDictionary { Stream: null })
                        {
                            reached.SoftMasks = true;
                            continue;
                        }
                        pending.Push(value);
                    }
                    break;
                case PdfArray array when seen.Add(array):
                    foreach (var value in array.Elements)
                        pending.Push(value);
                    break;
                default:
                    continue;
            }
            if (seen.Count > PdfAConformance.MaxObjects)
                throw DocumentLimits.Exceeded($"The PDF has more than {DocumentLimits.Count(PdfAConformance.MaxObjects)} objects.");
            if (seen.Count % 4096 == 0)
                cancellationToken.ThrowIfCancellationRequested();
        }
        return reached;
    }

    private static void FindInherited(PdfDocument document, Reached reached, PdfDictionary? form)
    {
        void From(PdfDictionary? resources)
        {
            if (resources is null)
                return;
            foreach (var kind in new[] { "/XObject", "/Pattern", "/Font" })
            {
                if (PdfObjects.Dictionary(resources, kind) is not { } entries)
                    continue;
                foreach (var key in entries.Elements.Keys)
                {
                    if (PdfObjects.Get(entries, key) is PdfDictionary entry && !entry.Elements.ContainsKey("/Resources"))
                        reached.Inherited.TryAdd(entry, resources);
                }
            }
        }
        foreach (var page in document.Pages)
            From(PdfGrayContent.ResourcesOf(page));
        foreach (var dictionary in reached.Dictionaries)
            From(PdfObjects.Dictionary(dictionary, "/Resources"));
        // An appearance without resources of its own draws with the form's.
        if (PdfObjects.Dictionary(form, "/DR") is not { } defaults)
            return;
        foreach (var dictionary in reached.Dictionaries)
        {
            if (PdfObjects.Name(dictionary, "/Subtype") == "Form" && !dictionary.Elements.ContainsKey("/Resources"))
                reached.Inherited.TryAdd(dictionary, defaults);
        }
    }

    /// <summary>
    /// The colour spaces of transparency groups and resources: uncoloured patterns get their colour in gray, the
    /// replacements of device RGB and CMYK go, and the others, which nothing uses any more, become DeviceGray.
    /// </summary>
    private static void ColorSpaces(PdfDocument document, PdfDictionary dictionary, bool softMasks)
    {
        if (PdfObjects.Name(dictionary, "/S") == "Transparency" && PdfObjects.Get(dictionary, "/CS") is { } blending && !IsGray(blending))
            dictionary.Elements["/CS"] = new PdfName("/DeviceGray");
        if (PdfObjects.Dictionary(dictionary, "/Resources") is not { } resources || PdfObjects.Dictionary(resources, "/ColorSpace") is not { } spaces)
            return;
        spaces.Elements.Remove("/DefaultRGB");
        spaces.Elements.Remove("/DefaultCMYK");
        foreach (var key in spaces.Elements.Keys.ToList())
        {
            var space = PdfObjects.Get(spaces, key);
            if (space is null || IsGray(space) || key == "/DefaultGray")
                continue;
            if (space is PdfArray { Elements.Count: > 1 } array && PdfObjects.Name(array.Elements[0]) == "Pattern")
                spaces.Elements[key] = new PdfArray(document, new PdfName("/Pattern"), new PdfName("/DeviceGray"));
            else if (!softMasks && PdfObjects.Name(space) != "Pattern" && !(space is PdfArray { Elements.Count: 1 } single && PdfObjects.Name(single.Elements[0]) == "Pattern"))
                spaces.Elements[key] = new PdfName("/DeviceGray");
        }
    }

    private static bool IsGray(PdfItem space)
    {
        try
        {
            return PdfColorSpace.Read(space, null).Device == DeviceKind.Gray;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    /// <summary>The colours annotations (border, inside, note), buttons and bookmarks carry themselves.</summary>
    private static void Colors(PdfDocument document, PdfDictionary dictionary)
    {
        var annotation = dictionary.Elements.ContainsKey("/Rect") && dictionary.Elements.ContainsKey("/Subtype");
        if (annotation)
        {
            foreach (var key in AnnotationColors)
                Gray(document, dictionary, key, equal: false);
            if (PdfObjects.Dictionary(dictionary, "/MK") is { } button)
            {
                foreach (var key in ButtonColors)
                    Gray(document, button, key, equal: false);
            }
            foreach (var key in new[] { "/DS", "/RC" })
            {
                if (PdfObjects.Get(dictionary, key) is PdfString rich && StyleColor(rich.Value) is var gray && gray != rich.Value)
                    dictionary.Elements[key] = new PdfString(gray, rich.Encoding);
            }
        }
        else if (dictionary.Elements.ContainsKey("/Title") && dictionary.Elements.ContainsKey("/Parent"))
        {
            // A bookmark's colour is always RGB.
            Gray(document, dictionary, "/C", equal: true);
        }
    }

    /// <summary>A colour array (its length tells the space) as gray: one value, or three <paramref name="equal"/> ones.</summary>
    private static void Gray(PdfDocument document, PdfDictionary dictionary, string key, bool equal)
    {
        if (PdfObjects.Numbers(dictionary, key) is not { Length: 3 or 4 } values)
            return;
        var gray = new PdfReal(Math.Round(PdfGray.Of(values.Length == 3
            ? new DeviceColor(DeviceKind.Rgb, values[0], values[1], values[2])
            : new DeviceColor(DeviceKind.Cmyk, values[0], values[1], values[2], values[3])), 4));
        dictionary.Elements[key] = equal ? new PdfArray(document, gray, gray, gray) : new PdfArray(document, gray);
    }

    /// <summary>The "#rrggbb" colours of an annotation's rich text (CSS), in gray.</summary>
    private static string StyleColor(string css) => System.Text.RegularExpressions.Regex.Replace(css, @"(?<=color\s*:\s*)#([0-9A-Fa-f]{6})\b", match =>
    {
        var rgb = System.Convert.FromHexString(match.Groups[1].Value);
        var gray = PdfGray.Of(rgb[0], rgb[1], rgb[2]);
        return $"#{gray:X2}{gray:X2}{gray:X2}";
    }, System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(5));

    /// <summary>
    /// Takes signatures out of their fields (what they draw stays) and an XFA copy of the form out of the document. A form
    /// that is XFA only keeps it: there is nothing else to show.
    /// </summary>
    private static void DropSignatures(PdfDictionary catalog, PdfDictionary? form)
    {
        catalog.Elements.Remove("/Perms");
        if (form is null)
            return;
        form.Elements.Remove("/SigFlags");
        if (!PdfObjects.Boolean(catalog, "/NeedsRendering", false))
            form.Elements.Remove("/XFA");
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(PdfItem? Item, bool Signature)>([(form.Elements["/Fields"], false)]);
        while (pending.TryPop(out var next) && seen.Count < 100_000)
        {
            switch (PdfObjects.Resolve(next.Item))
            {
                case PdfArray fields:
                    foreach (var field in fields.Elements)
                        pending.Push((field, next.Signature));
                    break;
                case PdfDictionary field when seen.Add(field):
                    var signature = PdfObjects.Name(field, "/FT") is { } type ? type == "Sig" : next.Signature;
                    if (signature)
                        field.Elements.Remove("/V");
                    pending.Push((field.Elements["/Kids"], signature));
                    break;
            }
        }
    }

    /// <summary>A PDF string of these bytes.</summary>
    internal static PdfString Text(byte[] bytes) => new(string.Create(bytes.Length, bytes, static (span, source) =>
    {
        for (var i = 0; i < span.Length; i++)
            span[i] = (char)source[i];
    }), PdfStringEncoding.RawEncoding);

    /// <summary>Gives <paramref name="stream"/> new data, deflated.</summary>
    internal static void SetData(PdfDictionary stream, byte[] data)
    {
        stream.Stream.Value = Deflate(data);
        stream.Elements["/Filter"] = new PdfName("/FlateDecode");
        stream.Elements.Remove("/DecodeParms");
    }

    internal static byte[] Deflate(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(output, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(data);
        return output.ToArray();
    }
}
