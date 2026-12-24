// The XMP properties Filee shows and changes without ExifTool (ISO 16684-1 and -2, Adobe's XMP specification part 2, the
// IPTC photo metadata standard, CIPA's Exif metadata for XMP), under the group and the name ExifTool gives them: the
// group is the namespace's usual prefix, whatever the file calls it, and the name is the property's with a capital, but
// for those listed with another. A property that isn't listed is shown by the same rule, but in the namespaces whose
// values are printed in words (Exif's and TIFF's), where its text would say something else than ExifTool's.

using System.Globalization;
using System.Text;

namespace Filee.Engines.Metadata;

/// <summary>How a property holds its value.</summary>
internal enum XmpKind
{
    Text,

    /// <summary>A text for each language.</summary>
    Alternatives,

    /// <summary>A list in no order.</summary>
    Bag,

    /// <summary>A list in an order.</summary>
    Sequence,
}

/// <summary>
/// How a value is printed (<paramref name="Shown"/>), and written from that; without <paramref name="Raw"/> it can't be
/// changed.
/// </summary>
internal sealed record XmpForm(Func<string, string?> Shown, Func<string, string?>? Raw)
{
    /// <summary>TIFF's number for signed whole numbers.</summary>
    private const ushort Signed = 9;

    public static XmpForm Plain { get; } = new(text => text, text => text);

    public static XmpForm Date { get; } = new(MetadataDates.FromIso, MetadataDates.ToIso);

    /// <summary>"True" and "False" in the file, shown as ExifTool shows them: "true" and "false".</summary>
    public static XmpForm Flag { get; } = new(text => text.Trim().ToUpperInvariant() switch { "TRUE" => "true", "FALSE" => "false", _ => text }, text => text.Trim().ToUpperInvariant() switch { "TRUE" => "True", "FALSE" => "False", _ => null });

    /// <summary>As the EXIF field of the same meaning is printed: "1/60", "6" and "28/10" in the XMP.</summary>
    public static XmpForm Like(ExifForm form) => new(raw => ValueOf(raw) is { } value ? form.Print(value)?.Text : null,
        form.CanParse ? text => form.Parse(text, true) is { } value ? RawOf(value) : null : null);

    /// <summary>"45,30.102N", printed as "45 deg 30' 6.12\" N".</summary>
    public static XmpForm Coordinate(char positive, char negative) => new(raw =>
    {
        if (raw.Length < 2 || raw[^1] != positive && raw[^1] != negative)
            return null;
        return ExifForm.DegreesOf(raw[..^1].Replace(',', ' ')) is { } degrees ? $"{ExifForm.DegreesText((double)degrees)} {raw[^1]}" : null;
    }, text =>
    {
        text = text.Trim();
        if (text.Length < 2)
            return null;
        var letter = positive;
        if (text[^1] == positive || text[^1] == negative)
            (letter, text) = (text[^1], text[..^1]);
        else if (text[0] == '-')
            (letter, text) = (negative, text[1..]);
        if (ExifForm.DegreesOf(text) is not { } degrees || degrees > 180)
            return null;
        var whole = decimal.Truncate(degrees);
        return string.Create(CultureInfo.InvariantCulture, $"{whole:0},{Math.Round((degrees - whole) * 60, 8):0.0#######}{letter}");
    });

    private static ExifValue? ValueOf(string raw)
    {
        const int most = 8;
        var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0 or > most || ExifForm.Fraction(parts[0]) is null && !parts[0].Contains('/'))
            return raw.Contains('\0') ? null : ExifValue.Text(Encoding.UTF8.GetBytes(raw));
        if (parts.All(p => int.TryParse(p, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)))
            return ExifValue.Numbers(Signed, true, [.. parts.Select(p => long.Parse(p, CultureInfo.InvariantCulture))]);
        var numbers = new List<long>();
        foreach (var part in parts)
        {
            if (ExifForm.Fraction(part) is not { } two || Int128.Abs(two.Above) > int.MaxValue || two.Below > int.MaxValue)
                return null;
            numbers.AddRange([(long)two.Above, two.Below]);
        }
        return ExifValue.Numbers(ExifValue.SignedRational, true, [.. numbers]);
    }

    private static string? RawOf(ExifValue value)
    {
        if (value.Type == ExifValue.Ascii)
            return Encoding.UTF8.GetString(value.Data).TrimEnd('\0');
        if (value.Type is not (ExifValue.Rational or ExifValue.SignedRational))
            return value.Whole() is { } whole ? string.Join(' ', whole.Select(n => n.ToString(CultureInfo.InvariantCulture))) : null;
        // The same bytes as whole numbers, two and two.
        var numbers = (value with { Type = value.Type == ExifValue.Rational ? ExifValue.Long : Signed }).Whole()!;
        return string.Join(' ', numbers.Chunk(2).Select(two => string.Create(CultureInfo.InvariantCulture, $"{two[0]}/{two[1]}")));
    }
}

/// <summary>A property Filee knows.</summary>
/// <param name="Local">Its name in the file.</param>
/// <param name="Name">Its name in the window and in presets.</param>
internal sealed record XmpName(string Local, string Name, XmpKind Kind, XmpForm Form);

internal static class XmpNames
{
    /// <summary>The namespaces' usual prefixes.</summary>
    private static readonly Dictionary<string, string> Prefixes = new()
    {
        ["http://purl.org/dc/elements/1.1/"] = "dc",
        ["http://ns.adobe.com/xap/1.0/"] = "xmp",
        ["http://ns.adobe.com/xap/1.0/mm/"] = "xmpMM",
        ["http://ns.adobe.com/xap/1.0/rights/"] = "xmpRights",
        ["http://ns.adobe.com/xmp/1.0/DynamicMedia/"] = "xmpDM",
        ["http://ns.adobe.com/xmp/note/"] = "xmpNote",
        ["http://ns.adobe.com/photoshop/1.0/"] = "photoshop",
        ["http://ns.adobe.com/tiff/1.0/"] = "tiff",
        ["http://ns.adobe.com/exif/1.0/"] = "exif",
        ["http://cipa.jp/exif/1.0/"] = "exifEX",
        ["http://ns.adobe.com/exif/1.0/aux/"] = "aux",
        ["http://ns.adobe.com/camera-raw-settings/1.0/"] = "crs",
        ["http://ns.adobe.com/lightroom/1.0/"] = "lr",
        ["http://iptc.org/std/Iptc4xmpCore/1.0/xmlns/"] = "iptcCore",
        ["http://iptc.org/std/Iptc4xmpExt/2008-02-29/"] = "iptcExt",
        ["http://ns.useplus.org/ldf/xmp/1.0/"] = "plus",
        ["http://ns.adobe.com/pdf/1.3/"] = "pdf",
        ["http://ns.adobe.com/pdfx/1.3/"] = "pdfx",
        ["http://www.aiim.org/pdfa/ns/id/"] = "pdfaid",
        ["http://www.aiim.org/pdfa/ns/extension/"] = "pdfaExtension",
        ["http://www.aiim.org/pdfua/ns/id/"] = "pdfuaid",
        ["http://www.npes.org/pdfx/ns/id/"] = "pdfxid",
        ["http://ns.microsoft.com/photo/1.0/"] = "microsoft",
        ["http://ns.google.com/photos/1.0/camera/"] = "GCamera",
        ["http://ns.google.com/photos/1.0/panorama/"] = "GPano",
        ["http://ns.adobe.com/hdr-gain-map/1.0/"] = "hdrgm",
        ["http://www.digikam.org/ns/1.0/"] = "digiKam",
        ["http://creativecommons.org/ns#"] = "cc",
        ["http://www.dji.com/drone-dji/1.0/"] = "drone-dji",
        ["http://ns.acdsee.com/iptc/1.0/"] = "acdsee",
    };

    /// <summary>
    /// Namespaces of which only what is listed is shown: values printed in words, or structures with names of their own.
    /// </summary>
    private static readonly HashSet<string> Closed = ["exif", "exifEX", "tiff", "crs", "plus", "microsoft"];

    /// <summary>
    /// Namespaces that say how the rest of the file is read, or which standard it keeps: shown, never changed one by one.
    /// </summary>
    private static readonly HashSet<string> Fixed = ["xmpNote", "hdrgm", "GPano", "crs", "pdfaid", "pdfaExtension", "pdfuaid", "pdfxid"];

    private static readonly Dictionary<string, XmpName[]> Known = new()
    {
        ["dc"] =
        [
            .. Of(XmpKind.Alternatives, "title", "description", "rights"),
            .. Of(XmpKind.Sequence, "creator"),
            .. Of(XmpKind.Bag, "subject", "contributor", "publisher", "relation", "type", "language", "identifier"),
            .. Of(XmpKind.Text, "format", "source", "coverage"),
            .. Of(XmpKind.Sequence, XmpForm.Date, "date"),
        ],
        ["xmp"] =
        [
            .. Of(XmpKind.Text, XmpForm.Date, "CreateDate", "ModifyDate", "MetadataDate"),
            .. Of(XmpKind.Text, "CreatorTool", "Label", "Nickname", "BaseURL", "Rating"),
            .. Of(XmpKind.Bag, "Identifier"),
        ],
        ["xmpMM"] = [.. Of(XmpKind.Text, "DocumentID", "InstanceID", "OriginalDocumentID", "RenditionClass", "VersionID", "PreservedFileName")],
        ["xmpRights"] =
        [
            .. Of(XmpKind.Text, XmpForm.Flag, "Marked"),
            .. Of(XmpKind.Text, "WebStatement", "Certificate"),
            .. Of(XmpKind.Alternatives, "UsageTerms"),
            .. Of(XmpKind.Bag, "Owner"),
        ],
        ["photoshop"] =
        [
            .. Of(XmpKind.Text, XmpForm.Date, "DateCreated"),
            .. Of(XmpKind.Text, "Headline", "City", "State", "Country", "Credit", "Source", "Instructions", "AuthorsPosition", "CaptionWriter",
                "TransmissionReference", "Category", "ICCProfile=ICCProfileName", "LegacyIPTCDigest", "History", "SidecarForExtension"),
            .. Of(XmpKind.Text, XmpForm.Like(ExifNames.Urgency), "Urgency"),
            .. Of(XmpKind.Text, new XmpForm(Colours, null), "ColorMode"),
            .. Of(XmpKind.Bag, "SupplementalCategories", "DocumentAncestors"),
        ],
        ["iptcCore"] =
        [
            .. Of(XmpKind.Text, "Location", "CountryCode", "IntellectualGenre"),
            .. Of(XmpKind.Bag, "Scene", "SubjectCode"),
            .. Of(XmpKind.Alternatives, "AltTextAccessibility", "ExtDescrAccessibility"),
        ],
        ["iptcExt"] =
        [
            .. Of(XmpKind.Bag, "PersonInImage", "OrganisationInImageName", "OrganisationInImageCode", "ModelAge"),
            .. Of(XmpKind.Alternatives, "Event"),
            .. Of(XmpKind.Text, "AddlModelInfo=AdditionalModelInformation", "DigitalSourceType", "DigImageGUID=DigitalImageGUID", "MaxAvailWidth", "MaxAvailHeight"),
        ],
        ["lr"] = [.. Of(XmpKind.Bag, "hierarchicalSubject", "weightedFlatSubject")],
        ["pdf"] = [.. Of(XmpKind.Text, "Keywords", "Producer", "PDFVersion", "Trapped")],
        ["aux"] =
        [
            .. Of(XmpKind.Text, "Lens", "SerialNumber", "OwnerName", "Firmware", "LensID", "LensSerialNumber", "ImageNumber"),
            .. Of(XmpKind.Text, XmpForm.Like(ExifForm.Lens), "LensInfo"),
        ],
        ["exifEX"] = [.. Of(XmpKind.Text, "LensModel", "LensMake", "LensSerialNumber", "BodySerialNumber=SerialNumber", "CameraOwnerName=OwnerName")],
        ["microsoft"] =
        [
            .. Of(XmpKind.Text, "CameraSerialNumber", "LensManufacturer", "LensModel", "Rating=RatingPercent"),
            .. Of(XmpKind.Bag, "LastKeywordXMP", "LastKeywordIPTC"),
        ],
        ["tiff"] =
        [
            .. Of(XmpKind.Text, "Make", "Model", "Software", "Artist"),
            .. Of(XmpKind.Alternatives, "ImageDescription", "Copyright"),
            .. Of(XmpKind.Text, XmpForm.Date, "DateTime"),
            .. Exif(ExifNames.Image, "Orientation", "XResolution", "YResolution", "ResolutionUnit", "ImageWidth", "ImageLength=ImageHeight", "Compression",
                "PhotometricInterpretation", "SamplesPerPixel", "PlanarConfiguration", "YCbCrPositioning"),
        ],
        ["exif"] =
        [
            .. Of(XmpKind.Text, XmpForm.Date, "DateTimeOriginal", "DateTimeDigitized", "GPSTimeStamp=GPSDateTime"),
            .. Of(XmpKind.Alternatives, "UserComment"),
            .. Of(XmpKind.Text, "ExifVersion", "FlashpixVersion", "ImageUniqueID", "SpectralSensitivity", "RelatedSoundFile", "GPSVersionID", "GPSMapDatum",
                "GPSSatellites", "GPSProcessingMethod", "GPSAreaInformation", "GPSLatitudeRef", "GPSLongitudeRef"),
            .. Of(XmpKind.Sequence, XmpForm.Like(ExifForm.Whole(ExifValue.Long)), "ISOSpeedRatings=ISO"),
            .. Exif(ExifNames.Photo, "ExposureTime", "FNumber", "ExposureProgram", "ShutterSpeedValue", "ApertureValue", "BrightnessValue",
                "ExposureBiasValue=ExposureCompensation", "MaxApertureValue", "SubjectDistance", "MeteringMode", "LightSource", "FocalLength",
                "FocalPlaneXResolution", "FocalPlaneYResolution", "FocalPlaneResolutionUnit", "ExposureIndex", "SensingMethod", "FileSource", "SceneType",
                "CustomRendered", "ExposureMode", "WhiteBalance", "DigitalZoomRatio", "FocalLengthIn35mmFilm=FocalLengthIn35mmFormat", "SceneCaptureType",
                "GainControl", "Contrast", "Saturation", "Sharpness", "SubjectDistanceRange", "ColorSpace", "PixelXDimension=ExifImageWidth",
                "PixelYDimension=ExifImageHeight"),
            .. Of(XmpKind.Text, XmpForm.Coordinate('N', 'S'), "GPSLatitude", "GPSDestLatitude"),
            .. Of(XmpKind.Text, XmpForm.Coordinate('E', 'W'), "GPSLongitude", "GPSDestLongitude"),
            .. Exif(ExifNames.Gps, "GPSAltitude", "GPSAltitudeRef", "GPSStatus", "GPSMeasureMode", "GPSDOP", "GPSSpeedRef", "GPSSpeed", "GPSTrackRef", "GPSTrack",
                "GPSImgDirectionRef", "GPSImgDirection", "GPSDestBearingRef", "GPSDestBearing", "GPSDestDistanceRef", "GPSDestDistance", "GPSDifferential",
                "GPSHPositioningError"),
        ],
    };

    /// <summary>
    /// The structures whose parts are fields of their own, by what comes before a part's name.
    /// </summary>
    private static readonly Dictionary<string, string> Structures = new()
    {
        ["xmpMM:History"] = "History",
        ["xmpMM:DerivedFrom"] = "DerivedFrom",
        ["xmpMM:Ingredients"] = "Ingredients",
        ["xmpMM:ManagedFrom"] = "ManagedFrom",
        ["iptcExt:LocationCreated"] = "LocationCreated",
        ["iptcExt:LocationShown"] = "LocationShown",
        ["iptcCore:CreatorContactInfo"] = "Creator",
    };

    /// <summary>The parts of a structure with a name of their own (IPTC's contact info).</summary>
    private static readonly Dictionary<string, string> Parts = new()
    {
        ["CiAdrExtadr"] = "Address",
        ["CiAdrCity"] = "City",
        ["CiAdrRegion"] = "Region",
        ["CiAdrPcode"] = "PostalCode",
        ["CiAdrCtry"] = "Country",
        ["CiTelWork"] = "WorkTelephone",
        ["CiEmailWork"] = "WorkEmail",
        ["CiUrlWork"] = "WorkURL",
    };

    private static IEnumerable<XmpName> Of(XmpKind kind, params string[] names) => Of(kind, XmpForm.Plain, names);

    /// <param name="names">Each a property's name, with "=" and the field's where that is another.</param>
    private static IEnumerable<XmpName> Of(XmpKind kind, XmpForm form, params string[] names) => names.Select(name =>
    {
        var parts = name.Split('=');
        return new XmpName(parts[0], parts.Length > 1 ? parts[1] : Capital(name), kind, form);
    });

    /// <summary>Properties with the meaning of an EXIF field, by its name.</summary>
    private static IEnumerable<XmpName> Exif(IReadOnlyList<ExifName> fields, params string[] names) => names.Select(name =>
    {
        var parts = name.Split('=');
        return new XmpName(parts[0], parts[^1], XmpKind.Text, XmpForm.Like(fields.Single(f => f.Name == parts[^1]).Form));
    });

    private static string? Colours(string raw) => raw switch
    {
        "0" => "Bitmap",
        "1" => "Grayscale",
        "2" => "Indexed",
        "3" => "RGB",
        "4" => "CMYK",
        "7" => "Multichannel",
        "8" => "Duotone",
        "9" => "Lab",
        _ => null,
    };

    public static string Capital(string name) => char.ToUpperInvariant(name[0]) + name[1..];

    /// <summary>A namespace's usual prefix, or null for one Filee doesn't know.</summary>
    public static string? PrefixOf(string address) => Prefixes.GetValueOrDefault(address);

    public static string? NamespaceOf(string prefix) => Prefixes.FirstOrDefault(p => p.Value == prefix).Key;

    /// <summary>
    /// The property <paramref name="local"/> of the namespace with that prefix, listed or by the rule; null for one that
    /// isn't shown.
    /// </summary>
    public static XmpName? Find(string prefix, string local) =>
        Known.GetValueOrDefault(prefix)?.FirstOrDefault(n => n.Local == local)
        ?? (Closed.Contains(prefix) ? null : new XmpName(local, Capital(local), XmpKind.Text, XmpForm.Plain));

    /// <summary>The listed property that is called <paramref name="name"/> in the window, or null.</summary>
    public static XmpName? Named(string prefix, string name) =>
        Known.GetValueOrDefault(prefix)?.FirstOrDefault(n => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public static bool IsFixed(string prefix) => Fixed.Contains(prefix);

    /// <summary>What a part of the structure <paramref name="local"/> is called; null for a structure that isn't shown.</summary>
    public static string? PartOf(string prefix, string local, string part) =>
        Structures.GetValueOrDefault($"{prefix}:{local}") is { } start ? start + (Parts.GetValueOrDefault(part) ?? Capital(part)) : null;
}
