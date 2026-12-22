// The EXIF fields Filee shows and changes without ExifTool, by their numbers in the EXIF standard (Exif 3.0, with TIFF
// 6.0's and the title, comment and rating fields Windows documents). They have the names ExifTool gives them, as saved
// presets do, and each has the form its value is printed in. A field that isn't here isn't shown: the window says that a
// file can hold more.

using static Filee.Engines.Metadata.ExifForm;

namespace Filee.Engines.Metadata;

/// <summary>A field of an EXIF directory.</summary>
internal sealed record ExifName(ushort Number, string Name, ExifForm Form);

internal static class ExifNames
{
    public const ushort ExifPointer = 0x8769, GpsPointer = 0x8825, InteropPointer = 0xA005, MakerNote = 0x927C, ExifVersion = 0x9000,
        JpegOffset = 0x0201, JpegLength = 0x0202, Xmp = 0x02BC, Iptc = 0x83BB, Photoshop = 0x8649, Profile = 0x8773, SubDirectories = 0x014A;

    private static readonly ExifForm Short = Whole(ExifValue.Short), Long = Whole(ExifValue.Long), Rational = Ratio(), Signed = Ratio(signed: true),
        Metres = Ratio(unit: " m");

    private static readonly ExifForm NormalLowHigh = Choice("Normal", "Low", "High"), Unit = Choice(ExifValue.Short, (1, "None"), (2, "inches"), (3, "cm"));

    internal static readonly ExifForm Urgency = Choice("0 (reserved)", "1 (most urgent)", "2", "3", "4", "5 (normal urgency)", "6", "7", "8 (least urgent)", "9 (user-defined priority)");

    /// <summary>The first directory's, and a thumbnail's or another page's.</summary>
    public static IReadOnlyList<ExifName> Image { get; } =
    [
        new(0x000B, "ProcessingSoftware", Words),
        new(0x0100, "ImageWidth", Long),
        new(0x0101, "ImageHeight", Long),
        new(0x0102, "BitsPerSample", Listed),
        new(0x0103, "Compression", Choice(ExifValue.Short, (1, "Uncompressed"), (2, "CCITT 1D"), (3, "T4/Group 3 Fax"), (4, "T6/Group 4 Fax"), (5, "LZW"),
            (6, "JPEG (old-style)"), (7, "JPEG"), (8, "Adobe Deflate"), (32773, "PackBits"))),
        new(0x0106, "PhotometricInterpretation", Choice(ExifValue.Short, (0, "WhiteIsZero"), (1, "BlackIsZero"), (2, "RGB"), (3, "RGB Palette"),
            (4, "Transparency Mask"), (5, "CMYK"), (6, "YCbCr"), (8, "CIELab"))),
        new(0x010D, "DocumentName", Words),
        new(0x010E, "ImageDescription", Words),
        new(0x010F, "Make", Trimmed),
        new(0x0110, "Model", Trimmed),
        new(0x0112, "Orientation", Choice(ExifValue.Short, (1, "Horizontal (normal)"), (2, "Mirror horizontal"), (3, "Rotate 180"), (4, "Mirror vertical"),
            (5, "Mirror horizontal and rotate 270 CW"), (6, "Rotate 90 CW"), (7, "Mirror horizontal and rotate 90 CW"), (8, "Rotate 270 CW"))),
        new(0x0115, "SamplesPerPixel", Short),
        new(0x0116, "RowsPerStrip", Long),
        new(0x011A, "XResolution", Rational),
        new(0x011B, "YResolution", Rational),
        new(0x011C, "PlanarConfiguration", Choice(ExifValue.Short, (1, "Chunky"), (2, "Planar"))),
        new(0x011D, "PageName", Words),
        new(0x0128, "ResolutionUnit", Unit),
        new(0x0131, "Software", Trimmed),
        new(0x0132, "ModifyDate", Date),
        new(0x013B, "Artist", Words),
        new(0x013C, "HostComputer", Words),
        new(0x013D, "Predictor", Choice(ExifValue.Short, (1, "None"), (2, "Horizontal differencing"))),
        new(JpegLength, "ThumbnailLength", Long),
        new(0x0212, "YCbCrSubSampling", Subsampling),
        new(0x0213, "YCbCrPositioning", Choice(ExifValue.Short, (1, "Centered"), (2, "Co-sited"))),
        new(0x4746, "Rating", Short),
        new(0x4749, "RatingPercent", Short),
        new(0x8298, "Copyright", Copyright),
        new(0x9C9B, "XPTitle", Windows),
        new(0x9C9C, "XPComment", Windows),
        new(0x9C9D, "XPAuthor", Windows),
        new(0x9C9E, "XPKeywords", Windows),
        new(0x9C9F, "XPSubject", Windows),
    ];

    /// <summary>The EXIF directory's: the exposure, the lens, the dates.</summary>
    public static IReadOnlyList<ExifName> Photo { get; } =
    [
        new(0x829A, "ExposureTime", Exposure),
        new(0x829D, "FNumber", FNumber),
        new(0x8822, "ExposureProgram", Choice("Not Defined", "Manual", "Program AE", "Aperture-priority AE", "Shutter speed priority AE", "Creative (Slow speed)",
            "Action (High speed)", "Portrait", "Landscape", "Bulb")),
        new(0x8824, "SpectralSensitivity", Words),
        new(0x8827, "ISO", Whole(ExifValue.Short, 4, ", ")),
        new(0x8830, "SensitivityType", Choice("Unknown", "Standard Output Sensitivity", "Recommended Exposure Index", "ISO Speed",
            "Standard Output Sensitivity and Recommended Exposure Index", "Standard Output Sensitivity and ISO Speed",
            "Recommended Exposure Index and ISO Speed", "Standard Output Sensitivity, Recommended Exposure Index and ISO Speed")),
        new(0x8831, "StandardOutputSensitivity", Long),
        new(0x8832, "RecommendedExposureIndex", Long),
        new(0x8833, "ISOSpeed", Long),
        new(ExifVersion, "ExifVersion", Digits),
        new(0x9003, "DateTimeOriginal", Date),
        new(0x9004, "CreateDate", Date),
        new(0x9010, "OffsetTime", Offset),
        new(0x9011, "OffsetTimeOriginal", Offset),
        new(0x9012, "OffsetTimeDigitized", Offset),
        new(0x9101, "ComponentsConfiguration", Components),
        new(0x9102, "CompressedBitsPerPixel", Rational),
        new(0x9201, "ShutterSpeedValue", Shutter),
        new(0x9202, "ApertureValue", Aperture),
        new(0x9203, "BrightnessValue", Signed),
        new(0x9204, "ExposureCompensation", Bias),
        new(0x9205, "MaxApertureValue", Aperture),
        new(0x9206, "SubjectDistance", Metres),
        new(0x9207, "MeteringMode", Choice(ExifValue.Short, (0, "Unknown"), (1, "Average"), (2, "Center-weighted average"), (3, "Spot"), (4, "Multi-spot"),
            (5, "Multi-segment"), (6, "Partial"), (255, "Other"))),
        new(0x9208, "LightSource", Choice(ExifValue.Short, (0, "Unknown"), (1, "Daylight"), (2, "Fluorescent"), (3, "Tungsten (Incandescent)"), (4, "Flash"),
            (9, "Fine Weather"), (10, "Cloudy"), (11, "Shade"), (12, "Daylight Fluorescent"), (13, "Day White Fluorescent"), (14, "Cool White Fluorescent"),
            (15, "White Fluorescent"), (16, "Warm White Fluorescent"), (17, "Standard Light A"), (18, "Standard Light B"), (19, "Standard Light C"),
            (20, "D55"), (21, "D65"), (22, "D75"), (23, "D50"), (24, "ISO Studio Tungsten"), (255, "Other"))),
        new(0x9209, "Flash", Choice(ExifValue.Short, (0x00, "No Flash"), (0x01, "Fired"), (0x05, "Fired, Return not detected"), (0x07, "Fired, Return detected"),
            (0x08, "On, Did not fire"), (0x09, "On, Fired"), (0x0D, "On, Return not detected"), (0x0F, "On, Return detected"), (0x10, "Off, Did not fire"),
            (0x14, "Off, Did not fire, Return not detected"), (0x18, "Auto, Did not fire"), (0x19, "Auto, Fired"), (0x1D, "Auto, Fired, Return not detected"),
            (0x1F, "Auto, Fired, Return detected"), (0x20, "No flash function"), (0x30, "Off, No flash function"), (0x41, "Fired, Red-eye reduction"),
            (0x45, "Fired, Red-eye reduction, Return not detected"), (0x47, "Fired, Red-eye reduction, Return detected"), (0x49, "On, Red-eye reduction"),
            (0x4D, "On, Red-eye reduction, Return not detected"), (0x4F, "On, Red-eye reduction, Return detected"), (0x50, "Off, Red-eye reduction"),
            (0x58, "Auto, Did not fire, Red-eye reduction"), (0x59, "Auto, Fired, Red-eye reduction"),
            (0x5D, "Auto, Fired, Red-eye reduction, Return not detected"), (0x5F, "Auto, Fired, Red-eye reduction, Return detected"))),
        new(0x920A, "FocalLength", Ratio(unit: " mm", format: "F1")),
        new(0x9214, "SubjectArea", Whole(ExifValue.Short, 4)),
        new(0x9286, "UserComment", Comment),
        new(0x9290, "SubSecTime", Words),
        new(0x9291, "SubSecTimeOriginal", Words),
        new(0x9292, "SubSecTimeDigitized", Words),
        new(0x9400, "AmbientTemperature", Ratio(signed: true, unit: " C")),
        new(0x9401, "Humidity", Rational),
        new(0x9402, "Pressure", Rational),
        new(0x9403, "WaterDepth", Signed),
        new(0x9404, "Acceleration", Rational),
        new(0x9405, "CameraElevationAngle", Signed),
        new(0xA000, "FlashpixVersion", Digits),
        new(0xA001, "ColorSpace", Choice(ExifValue.Short, (1, "sRGB"), (2, "Adobe RGB"), (0xFFFF, "Uncalibrated"))),
        new(0xA002, "ExifImageWidth", Long),
        new(0xA003, "ExifImageHeight", Long),
        new(0xA004, "RelatedSoundFile", Words),
        new(0xA20B, "FlashEnergy", Rational),
        new(0xA20E, "FocalPlaneXResolution", Rational),
        new(0xA20F, "FocalPlaneYResolution", Rational),
        new(0xA210, "FocalPlaneResolutionUnit", Choice(ExifValue.Short, (1, "None"), (2, "inches"), (3, "cm"), (4, "mm"), (5, "um"))),
        new(0xA214, "SubjectLocation", Whole(ExifValue.Short, 2)),
        new(0xA215, "ExposureIndex", Rational),
        new(0xA217, "SensingMethod", Choice(ExifValue.Short, (1, "Not defined"), (2, "One-chip color area"), (3, "Two-chip color area"), (4, "Three-chip color area"),
            (5, "Color sequential area"), (7, "Trilinear"), (8, "Color sequential linear"))),
        new(0xA300, "FileSource", Choice(ExifValue.Undefined, (1, "Film Scanner"), (2, "Reflection Print Scanner"), (3, "Digital Camera"))),
        new(0xA301, "SceneType", Choice(ExifValue.Undefined, (1, "Directly photographed"))),
        new(0xA302, "CFAPattern", Filter),
        new(0xA401, "CustomRendered", Choice("Normal", "Custom")),
        new(0xA402, "ExposureMode", Choice("Auto", "Manual", "Auto bracket")),
        new(0xA403, "WhiteBalance", Choice("Auto", "Manual")),
        new(0xA404, "DigitalZoomRatio", Rational),
        new(0xA405, "FocalLengthIn35mmFormat", new ExifForm(v => Short.Print(v) is { } number ? number with { Text = number.Text + " mm" } : null,
            (text, big) => Short.Parse(text.EndsWith("mm", StringComparison.Ordinal) ? text[..^2] : text, big))),
        new(0xA406, "SceneCaptureType", Choice("Standard", "Landscape", "Portrait", "Night")),
        new(0xA407, "GainControl", Choice("None", "Low gain up", "High gain up", "Low gain down", "High gain down")),
        new(0xA408, "Contrast", NormalLowHigh),
        new(0xA409, "Saturation", NormalLowHigh),
        new(0xA40A, "Sharpness", Choice("Normal", "Soft", "Hard")),
        new(0xA40C, "SubjectDistanceRange", Choice("Unknown", "Macro", "Close", "Distant")),
        new(0xA420, "ImageUniqueID", Words),
        new(0xA430, "OwnerName", Words),
        new(0xA431, "SerialNumber", Words),
        new(0xA432, "LensInfo", Lens),
        new(0xA433, "LensMake", Words),
        new(0xA434, "LensModel", Words),
        new(0xA435, "LensSerialNumber", Words),
        new(0xA436, "ImageTitle", Words),
        new(0xA437, "Photographer", Words),
        new(0xA438, "ImageEditor", Words),
        new(0xA439, "CameraFirmware", Words),
        new(0xA43A, "RAWDevelopingSoftware", Words),
        new(0xA43B, "ImageEditingSoftware", Words),
        new(0xA43C, "MetadataEditingSoftware", Words),
        new(0xA460, "CompositeImage", Choice("Unknown", "Not a Composite Image", "General Composite Image", "Composite Image Captured While Shooting")),
        new(0xA500, "Gamma", Rational),
    ];

    private static readonly ExifForm North = Letter(('N', "North"), ('S', "South")), East = Letter(('E', "East"), ('W', "West")),
        Bearing = Letter(('M', "Magnetic North"), ('T', "True North"));

    /// <summary>The GPS directory's.</summary>
    public static IReadOnlyList<ExifName> Gps { get; } =
    [
        new(0x0000, "GPSVersionID", Dotted),
        new(0x0001, "GPSLatitudeRef", North),
        new(0x0002, "GPSLatitude", Degrees),
        new(0x0003, "GPSLongitudeRef", East),
        new(0x0004, "GPSLongitude", Degrees),
        new(0x0005, "GPSAltitudeRef", Choice(ExifValue.Byte, (0, "Above Sea Level"), (1, "Below Sea Level"))),
        new(0x0006, "GPSAltitude", Metres),
        new(0x0007, "GPSTimeStamp", Clock),
        new(0x0008, "GPSSatellites", Words),
        new(0x0009, "GPSStatus", Letter(('A', "Measurement Active"), ('V', "Measurement Void"))),
        new(0x000A, "GPSMeasureMode", Letter(('2', "2-Dimensional Measurement"), ('3', "3-Dimensional Measurement"))),
        new(0x000B, "GPSDOP", Rational),
        new(0x000C, "GPSSpeedRef", Letter(('K', "km/h"), ('M', "mph"), ('N', "knots"))),
        new(0x000D, "GPSSpeed", Rational),
        new(0x000E, "GPSTrackRef", Bearing),
        new(0x000F, "GPSTrack", Rational),
        new(0x0010, "GPSImgDirectionRef", Bearing),
        new(0x0011, "GPSImgDirection", Rational),
        new(0x0012, "GPSMapDatum", Words),
        new(0x0013, "GPSDestLatitudeRef", North),
        new(0x0014, "GPSDestLatitude", Degrees),
        new(0x0015, "GPSDestLongitudeRef", East),
        new(0x0016, "GPSDestLongitude", Degrees),
        new(0x0017, "GPSDestBearingRef", Bearing),
        new(0x0018, "GPSDestBearing", Rational),
        new(0x0019, "GPSDestDistanceRef", Letter(('K', "Kilometers"), ('M', "Miles"), ('N', "Nautical Miles"))),
        new(0x001A, "GPSDestDistance", Rational),
        new(0x001B, "GPSProcessingMethod", Comment),
        new(0x001C, "GPSAreaInformation", Comment),
        new(0x001D, "GPSDateStamp", Day),
        new(0x001E, "GPSDifferential", Choice("No Correction", "Differential Corrected")),
        new(0x001F, "GPSHPositioningError", Metres),
    ];

    /// <summary>The interoperability directory's.</summary>
    public static IReadOnlyList<ExifName> Interop { get; } =
    [
        new(0x0001, "InteropIndex", new ExifForm(v => Words.Print(v) is not { } index ? null : index.Text switch
        {
            "R98" => new Printed("R98 - DCF basic file (sRGB)"),
            "R03" => new Printed("R03 - DCF option file (Adobe RGB)"),
            "THM" => new Printed("THM - DCF thumbnail file"),
            _ => (Printed?)null,
        })),
        new(0x0002, "InteropVersion", Digits),
    ];

    /// <summary>The fields of a group, by the name ExifTool gives it; null for another.</summary>
    public static IReadOnlyList<ExifName>? Of(string group) => group switch { "IFD0" => Image, "ExifIFD" => Photo, "GPS" => Gps, _ => null };

    public static ExifName? Find(string group, string name) => Of(group)?.FirstOrDefault(n => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
