// The common fields Filee reads and changes itself, without ExifTool (MetadataReader, MetadataWriter): their names and
// printed values, the changes asked for and nothing else, maker notes and other pictures that stay where they are, and
// what is refused. The pictures are built in code (PlacedPictures). With an ExifTool on this computer (CI's metadata job
// has one) both are compared: what Filee shows is what ExifTool shows, and ExifTool reads what Filee wrote.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Metadata;
using ImageMagick;
using static Filee.Engines.Tests.PlacedPictures;

namespace Filee.Engines.Tests;

public class OwnFieldsMetadataTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ───────── Pictures ─────────

    private static Field Rational(bool big, ushort tag, params uint[] values) => Rationals(big, tag, values);

    private static Field Signed(bool big, ushort tag, int above, int below) => Longs(big, tag, (uint)above, (uint)below) with { Type = 10, Count = 1 };

    /// <summary>An EXIF with most of the fields cameras and phones write.</summary>
    private static byte[] RichExif(bool big) => Tiff(big,
    [
        Ascii(0x010E, "Boats in the harbour"), Ascii(0x010F, "Apple"), Ascii(0x0110, "iPhone 15 Pro"), Shorts(big, 0x0112, 6), Rational(big, 0x011A, 72, 1), Rational(big, 0x011B, 72, 1),
        Shorts(big, 0x0128, 2), Ascii(0x0131, "26.6"), Ascii(0x0132, "2026:08:12 18:42:10"), Ascii(0x013B, "Alex Kim"), Shorts(big, 0x0213, 1), Shorts(big, 0x4746, 4),
        Bytes(0x8298, Encoding.UTF8.GetBytes("© 2026 Alex Kim\0"), 2),
        Pointer(0x8769,
            Rational(big, 0x829A, 1, 120), Rational(big, 0x829D, 178, 100), Shorts(big, 0x8822, 2), Shorts(big, 0x8827, 64), Bytes(0x9000, "0232"u8.ToArray()),
            Ascii(0x9003, "2026:08:12 18:42:10"), Ascii(0x9004, "2026:08:12 18:42:10"), Ascii(0x9010, "+09:00"), Bytes(0x9101, [1, 2, 3, 0]), Signed(big, 0x9201, 6907, 1000), Rational(big, 0x9202, 1663, 1000),
            Signed(big, 0x9203, 45, 10), Signed(big, 0x9204, -2, 3), Shorts(big, 0x9207, 5), Shorts(big, 0x9209, 16), Rational(big, 0x920A, 6765, 1000), Shorts(big, 0x9214, 2015, 1511, 2217, 1330),
            Bytes(0x9286, [.. "ASCII\0\0\0"u8, .. "A walk"u8]), Ascii(0x9291, "512"), Bytes(0xA000, "0100"u8.ToArray()), Shorts(big, 0xA001, 0xFFFF), Longs(big, 0xA002, 4032), Longs(big, 0xA003, 3024),
            Shorts(big, 0xA217, 2), Bytes(0xA300, [3]), Bytes(0xA301, [1]), Shorts(big, 0xA402, 0), Shorts(big, 0xA403, 0), Rational(big, 0xA404, 15, 10), Shorts(big, 0xA405, 24), Shorts(big, 0xA406, 0),
            Shorts(big, 0xA408, 0), Shorts(big, 0xA40A, 0), Rational(big, 0xA432, 24, 1, 70, 1, 28, 10, 28, 10), Ascii(0xA433, "Apple"), Ascii(0xA434, "iPhone 15 Pro back camera")),
        Pointer(0x8825, Bytes(0, [2, 3, 0, 0], 1), Ascii(1, "N"), Rational(big, 2, 45, 1, 30, 1, 612, 100), Ascii(3, "W"), Rational(big, 4, 73, 1, 34, 1, 228, 100), Bytes(5, [0], 1), Rational(big, 6, 352, 10),
            Rational(big, 7, 9, 1, 42, 1, 10, 1), Ascii(12, "K"), Rational(big, 13, 0, 1), Ascii(16, "T"), Rational(big, 17, 2715, 10), Ascii(29, "2026:08:12"), Rational(big, 31, 47, 10)),
    ],
    [Shorts(big, 0x0103, 6), Rational(big, 0x011A, 72, 1), Rational(big, 0x011B, 72, 1), Shorts(big, 0x0128, 2)]);

    private static string RichXmp(string more = "") => $$"""
        <?xpacket begin="{{'\uFEFF'}}" id="W5M0MpCehiHzreSzNTczkc9d"?><x:xmpmeta xmlns:x="adobe:ns:meta/" x:xmptk="Test toolkit"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:photoshop="http://ns.adobe.com/photoshop/1.0/"
          xmlns:xmpMM="http://ns.adobe.com/xap/1.0/mm/" xmlns:stEvt="http://ns.adobe.com/xap/1.0/sType/ResourceEvent#" xmlns:exif="http://ns.adobe.com/exif/1.0/" xmlns:tiff="http://ns.adobe.com/tiff/1.0/"
          xmlns:Iptc4xmpCore="http://iptc.org/std/Iptc4xmpCore/1.0/xmlns/" xmlns:xmpRights="http://ns.adobe.com/xap/1.0/rights/" xmlns:lr="http://ns.adobe.com/lightroom/1.0/"
          xmp:CreatorTool="Camera app 1.0" xmp:CreateDate="2026-08-12T18:42:10+09:00" xmp:Rating="4" photoshop:City="Montréal" photoshop:DateCreated="2026-08-12" tiff:Orientation="6"
          exif:ExposureTime="1/120" exif:FNumber="28/10" exif:GPSLatitude="45,30.102N" xmpRights:Marked="True">
        <dc:title><rdf:Alt><rdf:li xml:lang="x-default">Old Port</rdf:li><rdf:li xml:lang="fr">Vieux-Port</rdf:li></rdf:Alt></dc:title>
        <dc:creator><rdf:Seq><rdf:li>Smith, John</rdf:li><rdf:li>Kim</rdf:li></rdf:Seq></dc:creator>
        <dc:subject><rdf:Bag><rdf:li>harbour</rdf:li></rdf:Bag></dc:subject>
        <lr:hierarchicalSubject><rdf:Bag><rdf:li>Places|Port</rdf:li></rdf:Bag></lr:hierarchicalSubject>
        <xmpMM:History><rdf:Seq><rdf:li stEvt:action="saved" stEvt:when="2026-08-13T10:00:00Z"/><rdf:li stEvt:action="cropped" stEvt:when="2026-08-14T10:00:00Z"/></rdf:Seq></xmpMM:History>
        <Iptc4xmpCore:CreatorContactInfo rdf:parseType="Resource"><Iptc4xmpCore:CiAdrCity>Busan</Iptc4xmpCore:CiAdrCity><Iptc4xmpCore:CiEmailWork>a@example.com</Iptc4xmpCore:CiEmailWork></Iptc4xmpCore:CreatorContactInfo>
        {{more}}</rdf:Description></rdf:RDF></x:xmpmeta>{{new string(' ', 200)}}<?xpacket end="w"?>
        """;

    private static byte[] RichIptc(bool utf8 = false) =>
    [
        .. utf8 ? [0x1C, 1, 90, 0, 3, 0x1B, (byte)'%', (byte)'G'] : Array.Empty<byte>(), 0x1C, 2, 0, 0, 2, 0, 4,
        .. Dataset(5, "Port"), .. Dataset(25, "summer"), .. Dataset(25, "boats, small"), .. Dataset(55, "20260812"), .. Dataset(60, "184210+0900"), .. utf8 ? [0x1C, 2, 80, 0, 4, .. "Zoë"u8] : Dataset(80, "Zoë"),
        .. Dataset(10, "5"),
    ];

    private static byte[] RichResources(bool utf8 = false) =>
        [.. Resource(0x0404, RichIptc(utf8)), .. Resource(0x0425, System.Security.Cryptography.MD5.HashData(RichIptc(utf8))), .. Resource(0x03ED, "resolution"u8.ToArray())];

    private static byte[] RichJpeg(bool big = false) => With(PlainJpeg(profile: true), ExifSegment(RichExif(big)), XmpSegment(Utf8(RichXmp())), PhotoshopSegment(RichResources()),
        Segment(0xFE, "A comment"u8.ToArray()));

    private static byte[] RichPng() => WithChunks(PlainPng(), Chunk("eXIf", RichExif(true)), XmpChunk(Utf8(RichXmp())), Chunk("pHYs", U32(2835, true), U32(2835, true), [1]),
        Chunk("tEXt", Encoding.Latin1.GetBytes("Title\0Bär")), Chunk("tEXt", "Creation Time\0Wed, 12 Aug 2026 18:42:10 +0900"u8.ToArray()),
        Chunk("iTXt", [.. "Description\0\0\0\0\0"u8, .. "한국어"u8]), Chunk("zTXt", [.. "parameters\0\0"u8], Packed("a boat, steps: 20"u8.ToArray())),
        Chunk("tIME", [7, 234, 8, 12, 18, 42, 10]));

    /// <summary>A WebP with nothing but its picture: one chunk, no header of what it holds.</summary>
    private static byte[] PlainWebP()
    {
        var full = WebP();
        var picture = full.AsSpan(12 + 18);
        var length = 8 + (int)BinaryPrimitives.ReadUInt32LittleEndian(picture[4..]);
        length += length & 1;
        return [.. "RIFF"u8, .. U32((uint)length + 4, false), .. "WEBP"u8, .. picture[..length]];
    }

    private static byte[] RichWebP() => MadeWebP(RichExif(false), Utf8(RichXmp()));

    private static byte[] MadeWebP(byte[] exif, byte[] xmp)
    {
        var picture = PlainWebP().AsSpan(12);
        byte[] body = [.. "WEBP"u8, .. RiffChunk("VP8X", [0x0C, 0, 0, 0, 39, 0, 0, 29, 0, 0]), .. picture, .. RiffChunk("EXIF", exif), .. RiffChunk("XMP ", xmp)];
        return [.. "RIFF"u8, .. U32((uint)body.Length, false), .. body];
    }

    private static byte[] Rich(string kind) => kind switch
    {
        "jpg" => RichJpeg(),
        "jpg, big-endian" => RichJpeg(big: true),
        "png" => RichPng(),
        "webp" => RichWebP(),
        "heic" => Heif(exif: RichExif(false), xmp: Utf8(RichXmp())),
        "avif" => Heif("avif", RichExif(true), Utf8(RichXmp())),
        "gif" => Gif(Utf8(RichXmp())),
        "tif" => RichTiff(),
        _ => throw new ArgumentException(kind),
    };

    /// <summary>A TIFF of one grey pixel with the fields above.</summary>
    private static byte[] RichTiff() => Tiff(false,
    [
        Longs(false, 0x0100, 1), Longs(false, 0x0101, 1), Shorts(false, 0x0102, 8), Shorts(false, 0x0103, 1), Shorts(false, 0x0106, 1), Ascii(0x010F, "Scanner"), Longs(false, 0x0111, 0),
        Shorts(false, 0x0115, 1), Longs(false, 0x0116, 1), Longs(false, 0x0117, 1), Bytes(0x02BC, Utf8(RichXmp()), 1), Bytes(0x83BB, RichIptc()),
        Pointer(0x8769, Rational(false, 0x829A, 1, 60)),
    ]);

    // ───────── Reading ─────────

    private static OwnFields Read(byte[] file) => MetadataReader.Read(new MemoryStream(file), Token);

    private static string? Value(OwnFields fields, string key) => fields.Fields.FirstOrDefault(f => f.Key == key)?.Value;

    private static void Has(OwnFields fields, params (string Key, string Value)[] expected) =>
        Assert.Equal(expected.Select(e => $"{e.Key} = {e.Value}"), expected.Select(e => $"{e.Key} = {Value(fields, e.Key)}"));

    [Theory]
    [InlineData("jpg")]
    [InlineData("jpg, big-endian")]
    [InlineData("png")]
    [InlineData("webp")]
    [InlineData("heic")]
    [InlineData("avif")]
    public void Exif_fields_have_the_names_and_the_words_ExifTool_gives_them(string kind)
    {
        var fields = Read(Rich(kind));

        Has(fields, ("IFD0:ImageDescription", "Boats in the harbour"), ("IFD0:Make", "Apple"), ("IFD0:Orientation", "Rotate 90 CW"), ("IFD0:XResolution", "72"), ("IFD0:ResolutionUnit", "inches"),
            ("IFD0:ModifyDate", "2026:08:12 18:42:10"), ("IFD0:Copyright", "© 2026 Alex Kim"), ("IFD0:Rating", "4"), ("IFD0:YCbCrPositioning", "Centered"),
            ("ExifIFD:ExposureTime", "1/120"), ("ExifIFD:FNumber", "1.8"), ("ExifIFD:ExposureProgram", "Program AE"), ("ExifIFD:ISO", "64"), ("ExifIFD:ExifVersion", "0232"),
            ("ExifIFD:DateTimeOriginal", "2026:08:12 18:42:10"), ("ExifIFD:OffsetTime", "+09:00"), ("ExifIFD:ComponentsConfiguration", "Y, Cb, Cr, -"), ("ExifIFD:ShutterSpeedValue", "1/120"),
            ("ExifIFD:ApertureValue", "1.8"), ("ExifIFD:BrightnessValue", "4.5"), ("ExifIFD:ExposureCompensation", "-2/3"), ("ExifIFD:MeteringMode", "Multi-segment"), ("ExifIFD:Flash", "Off, Did not fire"),
            ("ExifIFD:FocalLength", "6.8 mm"), ("ExifIFD:SubjectArea", "2015 1511 2217 1330"), ("ExifIFD:UserComment", "A walk"), ("ExifIFD:ColorSpace", "Uncalibrated"), ("ExifIFD:ExifImageWidth", "4032"),
            ("ExifIFD:SensingMethod", "One-chip color area"), ("ExifIFD:FileSource", "Digital Camera"), ("ExifIFD:SceneType", "Directly photographed"), ("ExifIFD:DigitalZoomRatio", "1.5"),
            ("ExifIFD:FocalLengthIn35mmFormat", "24 mm"), ("ExifIFD:LensInfo", "24-70mm f/2.8"), ("ExifIFD:LensModel", "iPhone 15 Pro back camera"),
            ("GPS:GPSVersionID", "2.3.0.0"), ("GPS:GPSLatitudeRef", "North"), ("GPS:GPSLatitude", "45 deg 30' 6.12\""), ("GPS:GPSLongitudeRef", "West"), ("GPS:GPSLongitude", "73 deg 34' 2.28\""),
            ("GPS:GPSAltitudeRef", "Above Sea Level"), ("GPS:GPSAltitude", "35.2 m"), ("GPS:GPSTimeStamp", "09:42:10"), ("GPS:GPSSpeedRef", "km/h"), ("GPS:GPSSpeed", "0"),
            ("GPS:GPSImgDirectionRef", "True North"), ("GPS:GPSImgDirection", "271.5"), ("GPS:GPSDateStamp", "2026:08:12"), ("GPS:GPSHPositioningError", "4.7 m"), ("IFD1:Compression", "JPEG (old-style)"));
        Assert.Equal(kind is not ("heic" or "avif"), fields.CanWrite);
        Assert.Equal(fields.CanWrite, fields.Fields.Single(f => f.Key == "IFD0:Make").Editable);
        // What the file's structure decides, and another directory's fields, are shown only.
        Assert.All(["ExifIFD:ExifVersion", "ExifIFD:ExifImageWidth", "IFD0:XResolution", "IFD1:Compression", "ExifIFD:LensInfo"], key => Assert.False(fields.Fields.Single(f => f.Key == key).Editable, key));
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("webp")]
    [InlineData("heic")]
    [InlineData("gif")]
    [InlineData("tif")]
    public void Xmp_fields_are_named_by_their_namespace_and_printed_as_ExifTool_does(string kind)
    {
        var fields = Read(Rich(kind));

        Has(fields, ("XMP-x:XMPToolkit", "Test toolkit"), ("XMP-xmp:CreatorTool", "Camera app 1.0"), ("XMP-xmp:CreateDate", "2026:08:12 18:42:10+09:00"), ("XMP-xmp:Rating", "4"),
            ("XMP-photoshop:City", "Montréal"), ("XMP-photoshop:DateCreated", "2026:08:12"), ("XMP-tiff:Orientation", "Rotate 90 CW"), ("XMP-exif:ExposureTime", "1/120"), ("XMP-exif:FNumber", "2.8"),
            ("XMP-exif:GPSLatitude", "45 deg 30' 6.12\" N"), ("XMP-xmpRights:Marked", "true"), ("XMP-dc:Title", "Old Port"), ("XMP-dc:Title-fr", "Vieux-Port"), ("XMP-dc:Creator", "Smith, John\nKim"),
            ("XMP-dc:Subject", "harbour"), ("XMP-lr:HierarchicalSubject", "Places|Port"), ("XMP-xmpMM:HistoryAction", "saved\ncropped"),
            ("XMP-xmpMM:HistoryWhen", "2026:08:13 10:00:00Z\n2026:08:14 10:00:00Z"), ("XMP-iptcCore:CreatorCity", "Busan"), ("XMP-iptcCore:CreatorWorkEmail", "a@example.com"));
        Assert.True(fields.Fields.Single(f => f.Key == "XMP-dc:Subject").IsList);
        Assert.Equal(["Smith, John", "Kim"], fields.Fields.Single(f => f.Key == "XMP-dc:Creator").Items);
        Assert.False(fields.Fields.Single(f => f.Key == "XMP-xmpMM:HistoryAction").Editable);
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("tif")]
    public void Iptc_is_read_in_its_character_set(string kind) =>
        Has(Read(Rich(kind)), ("IPTC:ObjectName", "Port"), ("IPTC:Keywords", "summer\nboats, small"), ("IPTC:DateCreated", "2026:08:12"), ("IPTC:TimeCreated", "18:42:10+09:00"),
            ("IPTC:By-line", "Zoë"), ("IPTC:Urgency", "5 (normal urgency)"), ("IPTC:ApplicationRecordVersion", "4"));

    [Fact]
    public void The_files_own_facts_a_comment_a_profile_and_a_PNGs_texts_are_shown()
    {
        Has(Read(RichJpeg()), ("File:FileType", "JPEG"), ("File:MIMEType", "image/jpeg"), ("File:ImageWidth", "64"), ("File:ImageHeight", "48"), ("File:Comment", "A comment"),
            ("File:ExifByteOrder", "Little-endian (Intel, II)"), ("JFIF:JFIFVersion", "1.01"), ("ICC_Profile:ProfileDescription", "Adobe RGB (1998)"), ("ICC-header:ColorSpaceData", "RGB "),
            ("ICC-header:ProfileClass", "Display Device Profile"));
        var png = Read(RichPng());
        Has(png, ("PNG:ImageWidth", "40"), ("PNG:ColorType", "RGB"), ("PNG:Title", "Bär"), ("PNG:Description", "한국어"), ("PNG:Parameters", "a boat, steps: 20"),
            ("PNG:CreationTime", "2026:08:12 18:42:10+09:00"), ("PNG:ModifyDate", "2026:08:12 18:42:10"), ("PNG-pHYs:PixelsPerUnitX", "2835"), ("PNG-pHYs:PixelUnits", "meters"));
        // As with ExifTool: only the standard's texts can be changed.
        Assert.Equal((true, false), (png.Fields.Single(f => f.Key == "PNG:Title").Editable, png.Fields.Single(f => f.Key == "PNG:Parameters").Editable));
        Has(Read(Gif()), ("File:FileType", "GIF"), ("GIF:GIFVersion", "89a"), ("GIF:ImageWidth", "20"), ("File:Comment", Kept));
        Has(Read(RichWebP()), ("File:FileType", "Extended WEBP"), ("RIFF:ImageWidth", "40"), ("RIFF:ImageHeight", "30"));
        Has(Read(PlainWebP()), ("File:FileType", "WEBP"), ("RIFF:ImageWidth", "40"), ("RIFF:ImageHeight", "30"));
    }

    [Fact]
    public void What_Filee_doesnt_know_is_left_out_not_given_a_name()
    {
        var exif = Tiff(true, [Ascii(0x010F, "Apple"), Bytes(0xEEEE, "secret"u8.ToArray()), Pointer(0x8769, Bytes(0x927C, "MakerNote"u8.ToArray()), Shorts(true, 0x9207, 77))]);
        var fields = Read(With(PlainJpeg(), ExifSegment(exif), XmpSegment(Utf8(RichXmp("<exif:Unheard>1</exif:Unheard><a:Own xmlns:a=\"a:\">mine</a:Own>")))));

        Assert.Equal(["IFD0:Make", "ExifIFD:MeteringMode"], fields.Fields.Where(f => f.Family == "EXIF").Select(f => f.Key));
        Has(fields, ("ExifIFD:MeteringMode", "Unknown (77)"), ("XMP-a:Own", "mine"));
        Assert.DoesNotContain(fields.Fields, f => f.Tag == "Unheard");
    }

    [Fact]
    public void A_block_that_cant_be_read_is_left_out_while_the_rest_shows_and_nothing_can_be_changed()
    {
        var fields = Read(With(PlainJpeg(), ExifSegment(RichExif(false)), XmpSegment(Utf8("<x:xmpmeta xmlns:x='adobe:ns:meta/'><broken"))));

        Assert.Equal("Apple", Value(fields, "IFD0:Make"));
        Assert.DoesNotContain(fields.Fields, f => f.Family == "XMP");
        Assert.False(fields.CanWrite);
        Assert.DoesNotContain(fields.Fields, f => f.Editable);
        Assert.Throws<MetadataRefusedException>(() => Read(Encoding.ASCII.GetBytes("no picture")));
    }

    [Fact]
    public void Text_that_isnt_UTF_8_is_shown_and_cant_be_changed()
    {
        var fields = Read(With(PlainJpeg(), ExifSegment(Tiff(true, [Bytes(0x013B, [.. Encoding.Latin1.GetBytes("Zoë"), 0], 2)]))));

        var artist = fields.Fields.Single(f => f.Key == "IFD0:Artist");
        Assert.Equal(("Zoë", false), (artist.Value, artist.Editable));
    }

    /// <summary>Every field of the table goes both ways: the text it prints is taken back as the same value.</summary>
    [Theory]
    [InlineData("IFD0:Orientation", "Mirror horizontal and rotate 270 CW", null)]
    [InlineData("IFD0:Copyright", "Photographer\nEditor", null)]
    [InlineData("IFD0:XPTitle", "제목", null)]
    [InlineData("IFD0:ModifyDate", "2026-08-12T18:42:10", "2026:08:12 18:42:10")]
    [InlineData("ExifIFD:ExposureTime", "1/8000", null)]
    [InlineData("ExifIFD:ExposureTime", "0.5", null)]
    [InlineData("ExifIFD:ExposureTime", "30", null)]
    [InlineData("ExifIFD:FNumber", "0.95", null)]
    [InlineData("ExifIFD:FNumber", "4", "4.0")]
    [InlineData("ExifIFD:ShutterSpeedValue", "1/250", null)]
    [InlineData("ExifIFD:ApertureValue", "2.8", null)]
    [InlineData("ExifIFD:ExposureCompensation", "+1/3", null)]
    [InlineData("ExifIFD:ExposureCompensation", "-1.5", "-3/2")]
    [InlineData("ExifIFD:ExposureCompensation", "+0.7", null)]
    [InlineData("ExifIFD:ExposureCompensation", "0", null)]
    [InlineData("ExifIFD:ISO", "100, 200", null)]
    [InlineData("ExifIFD:FocalLength", "50.0 mm", null)]
    [InlineData("ExifIFD:FocalLength", "50", "50.0 mm")]
    [InlineData("ExifIFD:FocalLengthIn35mmFormat", "75 mm", null)]
    [InlineData("ExifIFD:SubjectDistance", "1.25 m", null)]
    [InlineData("ExifIFD:UserComment", "한국어 comment", null)]
    [InlineData("ExifIFD:Flash", "auto, fired", "Auto, Fired")]
    [InlineData("ExifIFD:FileSource", "Film Scanner", null)]
    [InlineData("GPS:GPSLatitude", "45.5017", "45 deg 30' 6.12\"")]
    [InlineData("GPS:GPSLatitude", "59 deg 59' 59.99\"", null)]
    [InlineData("GPS:GPSLatitudeRef", "S", "South")]
    [InlineData("GPS:GPSTimeStamp", "18:42:10.25", null)]
    [InlineData("GPS:GPSAltitude", "35.2 m", null)]
    public void A_printed_value_is_taken_back(string key, string text, string? shown)
    {
        foreach (var big in new[] { false, true })
        {
            var name = ExifNames.Find(key.Split(':')[0], key.Split(':')[1])!;
            Assert.Equal(shown ?? text, name.Form.Print(name.Form.Parse(text, big)!.Value)!.Value.Text);
        }
    }

    // ───────── Changing ─────────

    private static MetadataEdits Setting(params (string Key, string[] Items)[] fields)
    {
        var edits = new MetadataEdits();
        foreach (var (key, items) in fields)
            edits.Set[key] = [.. items];
        return edits;
    }

    private static MetadataEdits Removing(params string[] keys) => new() { Remove = [.. keys] };

    private static byte[] Write(byte[] file, MetadataEdits edits)
    {
        using var copy = new MemoryStream();
        MetadataWriter.Write(new MemoryStream(file), copy, edits, Token);
        MetadataWriter.Check(new MemoryStream(file), copy, edits, Token);
        return copy.ToArray();
    }

    private static byte[] Pixels(byte[] file)
    {
        using var image = new MagickImage(file);
        return image.GetPixels().ToByteArray(PixelMapping.RGB)!;
    }

    /// <summary>The fields that differ between two files, but for digests and the like.</summary>
    private static string[] Different(byte[] before, byte[] after)
    {
        static Dictionary<string, string> All(byte[] file) => Read(file).Fields.Where(f => f.Tag is not ("CurrentIPTCDigest" or "IPTCDigest" or "CodedCharacterSet" or "FileType" or "ExifByteOrder"))
            .ToDictionary(f => f.Key, f => f.Value);
        var (was, now) = (All(before), All(after));
        return [.. was.Keys.Union(now.Keys).Where(key => was.GetValueOrDefault(key) != now.GetValueOrDefault(key)).Order(StringComparer.Ordinal)];
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("jpg, big-endian")]
    [InlineData("png")]
    [InlineData("webp")]
    public void Fields_changed_added_and_removed_are_all_that_differs_and_the_picture_is_the_same(string kind)
    {
        var file = Rich(kind);
        var edits = Setting(("IFD0:Model", ["A camera with a much longer name than before"]), ("IFD0:Make", ["Me"]), ("IFD0:Orientation", ["Horizontal (normal)"]), ("ExifIFD:ExposureTime", ["1/60"]),
            ("ExifIFD:LensSerialNumber", ["12345"]), ("GPS:GPSMapDatum", ["WGS-84"]), ("XMP-dc:Title", ["Old Port at sunset <&> 한국어"]), ("XMP-dc:Subject", ["harbour, evening", "boats"]),
            ("XMP-dc:Rights", ["© Alex"]), ("XMP-photoshop:Headline", ["Boats"]), ("XMP-xmp:CreateDate", ["2026:08:13 09:00:00+09:00"]));
        edits.Remove.AddRange(["IFD0:Software", "GPS:GPSSpeed", "XMP-dc:Creator", "XMP-photoshop:City"]);

        var copy = Write(file, edits);

        Has(Read(copy), [.. edits.Set.Select(e => (e.Key, string.Join('\n', e.Value)))]);
        Assert.Equal(edits.Set.Keys.Concat(edits.Remove).Order(StringComparer.Ordinal), Different(file, copy));
        Assert.Equal(Pixels(Write(file, Setting(("XMP-dc:Title", ["x"])))), Pixels(file));
        // What was there isn't left behind in the file.
        Assert.False(copy.AsSpan().IndexOf("iPhone 15 Pro\0"u8) >= 0);
        Assert.False(copy.AsSpan().IndexOf("Montréal"u8) >= 0);
        // And changed back, the file reads as it did.
        var back = Setting(("IFD0:Model", ["iPhone 15 Pro"]), ("IFD0:Make", ["Apple"]), ("IFD0:Orientation", ["Rotate 90 CW"]), ("ExifIFD:ExposureTime", ["1/120"]), ("IFD0:Software", ["26.6"]),
            ("GPS:GPSSpeed", ["0"]), ("XMP-dc:Title", ["Old Port"]), ("XMP-dc:Subject", ["harbour"]), ("XMP-dc:Creator", ["Smith, John", "Kim"]), ("XMP-photoshop:City", ["Montréal"]),
            ("XMP-xmp:CreateDate", ["2026:08:12 18:42:10+09:00"]));
        back.Remove.AddRange(["ExifIFD:LensSerialNumber", "GPS:GPSMapDatum", "XMP-dc:Rights", "XMP-photoshop:Headline"]);
        Assert.Equal([], Different(file, Write(copy, back)));
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("webp")]
    public void A_picture_without_metadata_gets_its_first_fields(string kind)
    {
        var plain = kind switch { "jpg" => PlainJpeg(), "png" => PlainPng(), _ => PlainWebP() };
        var edits = Setting(("XMP-dc:Title", ["Old Port"]), ("XMP-dc:Subject", ["harbour"]), ("IFD0:Artist", ["Zoë"]), ("ExifIFD:DateTimeOriginal", ["2026:08:12 18:42:10"]), ("GPS:GPSLatitude", ["45.5"]),
            ("GPS:GPSLatitudeRef", ["N"]));
        if (kind == "jpg")
        {
            edits.Set["IPTC:Keywords"] = ["harbour", "boats"];
            edits.Set["File:Comment"] = ["Hello"];
        }
        if (kind == "png")
            edits.Set["PNG:Title"] = ["제목"];

        var copy = Write(plain, edits);

        var fields = Read(copy);
        Has(fields, ("XMP-dc:Title", "Old Port"), ("IFD0:Artist", "Zoë"), ("ExifIFD:DateTimeOriginal", "2026:08:12 18:42:10"), ("GPS:GPSLatitude", "45 deg 30' 0.00\""), ("ExifIFD:ExifVersion", "0232"));
        Assert.Equal(kind == "jpg" ? "harbour\nboats" : null, Value(fields, "IPTC:Keywords"));
        Assert.Equal(Pixels(plain), Pixels(copy));
        using var image = new MagickImage(copy);
        Assert.Equal("Zoë", image.GetExifProfile()!.GetValue(ExifTag.Artist)!.Value);
        Assert.NotNull(image.GetXmpProfile());
        // Taken out again, the file is as it was, but for a header a WebP may keep.
        var emptied = Write(copy, Removing([.. edits.Set.Keys, "GPS:GPSVersionID", "ExifIFD:DateTimeOriginal"]));
        Assert.DoesNotContain(Read(emptied).Fields, f => f.Tag is "Title" or "Artist" or "GPSLatitude" or "Keywords");
    }

    [Fact]
    public void A_maker_note_stays_where_it_is_byte_for_byte()
    {
        foreach (var big in new[] { false, true })
        {
            var exif = Exif(big);
            var file = With(PlainJpeg(), ExifSegment(exif));

            var copy = Write(file, Setting(("IFD0:Model", ["A phone with a long name"]), ("IFD0:Artist", ["Alex"]), ("ExifIFD:LensModel", ["A lens"])));

            var note = "MakerNote "u8;
            Assert.Equal(file.AsSpan().IndexOf(note), copy.AsSpan().IndexOf(note));
            // The thumbnail too: its place is a number in the block.
            Assert.Equal(file.AsSpan().IndexOf("thumbnail "u8), copy.AsSpan().IndexOf("thumbnail "u8));
            Assert.Equal(["ExifIFD:LensModel", "IFD0:Artist", "IFD0:Model"], Different(file, copy));
        }
    }

    [Fact]
    public void A_value_that_shares_its_bytes_with_another_field_is_refused()
    {
        // Artist and Copyright point at the same text.
        var exif = Tiff(true, [Ascii(0x013B, "Alex Kim"), Ascii(0x8298, "Alex Kim")]);
        exif.AsSpan(10 + 8, 4).CopyTo(exif.AsSpan(10 + 12 + 8));
        var file = With(PlainJpeg(), ExifSegment(exif));

        Assert.Equal("Alex Kim", Value(Read(file), "IFD0:Copyright"));
        Assert.Throws<MetadataRefusedException>(() => Write(file, Setting(("IFD0:Artist", ["x y z w"]))));
        Assert.Equal("Apple", Value(Read(Write(file, Setting(("IFD0:Make", ["Apple"])))), "IFD0:Make"));
    }

    [Fact]
    public void Another_picture_behind_the_first_is_found_after_the_first_got_longer()
    {
        var second = With(PlainJpeg(32, 24), ExifSegment(Exif()));
        var file = TwoPictures(With(PlainJpeg(), XmpSegment(Utf8(Xmp(place: false)))), second);

        var copy = Write(file, Setting(("XMP-dc:Description", [new string('x', 3000)]), ("IFD0:Artist", ["Alex"])));

        Assert.True(copy.Length > file.Length);
        Assert.Equal(second, copy[^second.Length..]);
        // By the list: the place of the second counts from the list's own header, the first's length from its start.
        var index = copy.AsSpan().IndexOf("MPF\0"u8) + 4;
        var entries = copy.AsSpan(index).IndexOf(U32(0x20030000, true)) + index;
        Assert.Equal(copy.Length - second.Length, (int)BinaryPrimitives.ReadUInt32BigEndian(copy.AsSpan(entries + 4)));
        Assert.Equal(copy.Length - second.Length, index + (int)BinaryPrimitives.ReadUInt32BigEndian(copy.AsSpan(entries + 16 + 8)));
    }

    [Fact]
    public void A_file_in_which_only_its_maker_knows_what_counts_from_where_isnt_changed()
    {
        // Maker notes, and another picture behind the first.
        var noted = TwoPictures(With(PlainJpeg(), ExifSegment(Exif())), PlainJpeg());
        // Data of someone's own after the picture.
        byte[][] files = [noted, [.. RichJpeg(), .. "PK\u0003\u0004 an archive"u8], [.. RichPng(), .. "more"u8], [.. RichWebP(), .. "more"u8], With(RichJpeg(), ExifSegment(RichExif(true)))];
        foreach (var file in files)
        {
            var fields = Read(file);
            Assert.False(fields.CanWrite);
            Assert.NotEmpty(fields.Fields);
            Assert.DoesNotContain(fields.Fields, f => f.Editable);
            Assert.Throws<MetadataRefusedException>(() => Write(file, Setting(("XMP-dc:Title", ["x"]))));
        }
    }

    [Fact]
    public void Iptc_turns_to_UTF_8_when_it_must_and_its_digest_and_other_texts_stay_right()
    {
        var file = RichJpeg();
        var latin = Write(file, Setting(("IPTC:By-line", ["Zoë Ü"])));
        Assert.Null(Value(Read(latin), "IPTC:CodedCharacterSet"));
        Assert.Equal(["IPTC:By-line"], Different(file, latin));

        var copy = Write(file, Setting(("IPTC:Keywords", ["한국어", "summer"]), ("IPTC:Headline", ["Порт"]), ("IPTC:DateCreated", ["2026-08-13"])));

        var fields = Read(copy);
        Has(fields, ("IPTC:CodedCharacterSet", "UTF8"), ("IPTC:Keywords", "한국어\nsummer"), ("IPTC:Headline", "Порт"), ("IPTC:By-line", "Zoë"), ("IPTC:DateCreated", "2026:08:13"));
        Assert.Equal(Value(fields, "File:CurrentIPTCDigest"), Value(fields, "Photoshop:IPTCDigest"));
        Assert.True(copy.AsSpan().IndexOf("resolution"u8) >= 0);
        Assert.Equal(["IPTC:DateCreated", "IPTC:Headline", "IPTC:Keywords"], Different(file, copy));
        // All of it out again: no IPTC, no digest of it, the other resource still there.
        var emptied = Write(copy, Removing([.. fields.Fields.Where(f => f is { Family: "IPTC", Editable: true }).Select(f => f.Key)]));
        Assert.DoesNotContain(Read(emptied).Fields, f => f.Family is "IPTC" or "Photoshop");
        Assert.True(emptied.AsSpan().IndexOf("resolution"u8) >= 0);
    }

    [Fact]
    public void A_PNGs_texts_are_written_in_the_letters_they_need()
    {
        var file = RichPng();

        var copy = Write(file, Setting(("PNG:Title", ["Übung\nzwei"]), ("PNG:Author", ["李"]), ("PNG:Description", ["Plain"]), ("PNG:ModifyDate", ["2026:08:13 09:00:01"])));

        Assert.True(copy.AsSpan().IndexOf([.. "tEXtTitle\0"u8, .. Encoding.Latin1.GetBytes("Übung\nzwei")]) >= 0);
        Assert.True(copy.AsSpan().IndexOf([.. "iTXtAuthor\0\0\0\0\0"u8, .. "李"u8]) >= 0);
        Assert.Equal(["PNG:Author", "PNG:Description", "PNG:ModifyDate", "PNG:Title"], Different(file, copy));
        Assert.Equal(Pixels(file), Pixels(copy));
        Assert.Null(Value(Read(Write(copy, Removing("PNG:Title"))), "PNG:Title"));
    }

    [Fact]
    public void A_title_keeps_its_other_languages_and_taken_out_goes_in_all()
    {
        var copy = Write(RichJpeg(), Setting(("XMP-dc:Title", ["New"])));
        Has(Read(copy), ("XMP-dc:Title", "New"), ("XMP-dc:Title-fr", "Vieux-Port"));

        var gone = Read(Write(copy, Removing("XMP-dc:Title")));
        Assert.DoesNotContain(gone.Fields, f => f.Tag.StartsWith("Title", StringComparison.Ordinal));
    }

    [Fact]
    public void A_packet_under_other_prefixes_gets_a_new_field_in_the_right_namespace()
    {
        const string packet = """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description rdf:about="" xmlns:dc="urn:another" dc:Title="not Dublin Core"
            xmlns:core="http://ns.adobe.com/photoshop/1.0/" core:City="Busan"/></rdf:RDF></x:xmpmeta>
            """;
        var file = With(PlainJpeg(), XmpSegment(Utf8(packet)));
        Assert.Equal(["XMP-photoshop:City"], Read(file).Fields.Where(f => f.Family == "XMP").Select(f => f.Key));

        var copy = Write(file, Setting(("XMP-dc:Title", ["Real"]), ("XMP-photoshop:City", ["Seoul"])));

        Has(Read(copy), ("XMP-dc:Title", "Real"), ("XMP-photoshop:City", "Seoul"));
        Assert.True(copy.AsSpan().IndexOf("not Dublin Core"u8) >= 0);
    }

    [Fact]
    public void A_video_behind_the_picture_stays_as_it_is_at_the_files_end()
    {
        byte[] video = [0, 0, 0, 24, .. "ftypmp42"u8, .. new byte[4], .. "mp42isom"u8, .. "the video"u8];
        byte[] file = [.. With(PlainJpeg(), ExifSegment(RichExif(false))), .. video];

        var copy = Write(file, Setting(("XMP-dc:Title", ["New"]), ("IFD0:Artist", ["A long name for the photographer"])));

        Assert.True(copy.Length > file.Length);
        Assert.Equal(video, copy[^video.Length..]);
    }

    [Fact]
    public void Packed_XMP_in_a_PNG_is_changed_and_a_block_kept_as_text_is_shown_and_not_changed()
    {
        var packed = WithChunks(PlainPng(), XmpChunk(Utf8(RichXmp()), packed: true));
        Assert.Equal(["XMP-dc:Title"], Different(packed, Write(packed, Setting(("XMP-dc:Title", ["New"])))));

        var kept = WithChunks(PlainPng(), Chunk("zTXt", [.. "Raw profile type exif\0\0"u8], Packed(RawProfile("exif", [.. "Exif\0\0"u8, .. RichExif(false)]))),
            Chunk("tEXt", [.. "Raw profile type iptc\0"u8], RawProfile("iptc", RichResources())));
        var fields = Read(kept);
        Has(fields, ("IFD0:Make", "Apple"), ("IPTC:ObjectName", "Port"));
        Assert.DoesNotContain(fields.Fields, f => f is { Editable: true, Family: "EXIF" or "IPTC" });
        Assert.Throws<MetadataRefusedException>(() => Write(kept, Setting(("IFD0:HostComputer", ["x"]))));
        Assert.Equal(["XMP-dc:Title"], Different(kept, Write(kept, Setting(("XMP-dc:Title", ["New"])))));
    }

    [Fact]
    public void A_field_that_is_there_twice_is_shown_once_and_locked()
    {
        const string twice = "<a:Own xmlns:a=\"a:\">1</a:Own><A:own xmlns:A=\"A:\">2</A:own>";
        var fields = Read(With(PlainJpeg(), XmpSegment(Utf8(RichXmp(twice))), PhotoshopSegment(Resource(0x0424, Utf8(RichXmp())))));

        var own = fields.Fields.Single(f => f.Key.Equals("XMP-a:Own", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(("1", false), (own.Value, own.Editable));
        Assert.False(fields.Fields.Single(f => f.Key == "XMP-dc:Title").Editable);
        Assert.True(fields.CanWrite);
    }

    public static TheoryData<string, string, string> Refused => new()
    {
        { "jpg", "IFD0:NoSuchTag", "x" },
        { "jpg", "IFD0:XResolution", "300" }, // the file's structure
        { "jpg", "IFD1:Make", "x" }, // another directory's
        { "jpg", "ExifIFD:DateTimeOriginal", "last summer" },
        { "jpg", "IFD0:Orientation", "sideways" },
        { "jpg", "ExifIFD:ISO", "70000" },
        { "jpg", "ExifIFD:ExposureTime", "-1" },
        { "jpg", "GPS:GPSLatitude", "45 deg 30' 6.12\" S" }, // the letter is a field of its own
        { "jpg", "PDF:Title", "x" },
        { "jpg", "PNG:Title", "x" },
        { "jpg", "XMP-dc:Title", "a\u0001b" },
        { "jpg", "XMP-nobody:Knows", "x" },
        { "jpg", "XMP-xmpMM:HistoryAction", "x" }, // a part of a structure
        { "jpg", "XMP-iptcCore:CreatorCity", "x" },
        { "jpg", "XMP-xmp:CreateDate", "yesterday" },
        { "jpg", "IPTC:DateCreated", "2026" },
        { "jpg", "IFD0:Copyright", "a\0b" },
        { "png", "IPTC:Keywords", "x" },
        { "png", "File:Comment", "x" },
        { "webp", "IPTC:Keywords", "x" },
        { "heic", "IFD0:Make", "x" },
        { "gif", "XMP-dc:Title", "x" },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task What_Filee_cant_write_as_asked_is_refused_and_leaves_no_copy(string kind, string key, string value)
    {
        var folder = fx.NewFolder();
        var source = Path.Combine(folder, "photo." + kind);
        await File.WriteAllBytesAsync(source, Rich(kind), Token);

        var error = await Assert.ThrowsAsync<MetadataRefusedException>(() => MetadataWriter.WriteAsync(source, Path.Combine(folder, "copy." + kind), Setting((key, [value])), Token));

        Assert.NotEqual("", error.Message);
        Assert.Single(Directory.GetFileSystemEntries(folder));
    }

    [Fact]
    public void Removing_a_field_that_isnt_there_changes_nothing_and_one_Filee_doesnt_see_is_refused()
    {
        var file = RichJpeg();
        Assert.Equal(file, Write(file, Removing("IFD0:HostComputer", "XMP-dc:Coverage", "IPTC:City")));
        Assert.Throws<MetadataRefusedException>(() => Write(file, Removing("Apple:RunTimeValue")));
        Assert.Throws<MetadataRefusedException>(() => Write(file, Removing("ExifIFD:MakerNoteApple")));
    }

    [Fact]
    public void A_field_too_long_for_a_JPEG_is_refused()
    {
        Assert.Throws<MetadataRefusedException>(() => Write(RichJpeg(), Setting(("XMP-dc:Description", [new string('x', 70_000)]))));
        Assert.Throws<MetadataRefusedException>(() => Write(RichJpeg(), Setting(("IFD0:Artist", [new string('x', 70_000)]))));
        Assert.Equal(70_000, Value(Read(Write(RichPng(), Setting(("XMP-dc:Description", [new string('x', 70_000)])))), "XMP-dc:Description")!.Length);
    }

    // ───────── The conversion ─────────

    private static Preset Conversion(MetadataEdits edits) =>
        MetadataTool.ConversionOf(BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.MetadataId), edits, replaceOriginal: false);

    private ConverterCatalog WithoutExifTool(MetadataCleanerConverter? own = null) =>
        new([.. fx.Converters.Where(c => c is not ExifToolConverter).Select(c => c is MetadataCleanerConverter ? own ?? new MetadataCleanerConverter { LocateExifTool = () => null } : c)]);

    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("webp")]
    public async Task Without_ExifTool_a_conversion_changes_fields_and_takes_the_location_out_with_them(string kind)
    {
        var folder = fx.NewFolder();
        var source = Path.Combine(folder, "photo." + kind);
        await File.WriteAllBytesAsync(source, Rich(kind), Token);
        var edits = Setting(("XMP-dc:Title", ["New"]), ("IFD0:Artist", ["Zoë"]));
        edits.RemoveLocation = true;

        var job = await fx.ConvertAsync([source], Conversion(edits), WithoutExifTool());

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var fields = await MetadataReader.ReadAsync(Assert.Single(job.Outputs), Token);
        Has(fields, ("XMP-dc:Title", "New"), ("IFD0:Artist", "Zoë"), ("IFD0:Make", "Apple"));
        Assert.DoesNotContain(fields.Fields, ExifTool.IsLocation);

        edits.RemoveLocation = false;
        edits.RemoveAll = true;
        job = await fx.ConvertAsync([source], Conversion(edits), WithoutExifTool());
        fields = await MetadataReader.ReadAsync(Assert.Single(job.Outputs), Token);
        Has(fields, ("XMP-dc:Title", "New"), ("IFD0:Artist", "Zoë"), ("IFD0:Orientation", "Rotate 90 CW"));
        Assert.Equal([], fields.Fields.Where(f => MetadataReader.IsTaken(f, everything: true) && f.Key is not ("XMP-dc:Title" or "IFD0:Artist")).Select(f => f.Key));
        Assert.Equal(3, Directory.GetFiles(folder).Length);
    }

    [Fact]
    public async Task Each_photo_gets_its_own_values_and_one_changed_since_is_left()
    {
        var folder = fx.NewFolder();
        string[] photos = [Path.Combine(folder, "a.jpg"), Path.Combine(folder, "b.jpg"), Path.Combine(folder, "c.jpg")];
        foreach (var photo in photos)
            File.WriteAllBytes(photo, RichJpeg());
        FileEdits Own(string artist, string photo) => new() { Set = { ["IFD0:Artist"] = [artist] }, ReadAs = FileVersion.Of(photo) };
        var edits = new MetadataEdits { PerFile = { [photos[0]] = Own("First", photos[0]), [photos[1]] = Own("Second", photos[1]), [photos[2]] = Own("Third", photos[2]) } };
        Assert.False(edits.RemovesOnly);
        File.AppendAllText(photos[2], "more");

        var files = (await fx.ConvertAsync(photos, Conversion(edits), WithoutExifTool())).Files;

        Assert.Contains("First", Encoding.Latin1.GetString(File.ReadAllBytes(Assert.Single(files[0].Outputs))));
        Assert.Contains("Second", Encoding.Latin1.GetString(File.ReadAllBytes(Assert.Single(files[1].Outputs))));
        Assert.Equal("error.file_changed", files[2].ErrorKey);
    }

    [Fact]
    public async Task A_refused_field_fails_the_conversion_and_a_HEIC_has_no_engine_for_one()
    {
        var folder = fx.NewFolder();
        var source = Path.Combine(folder, "photo.jpg");
        await File.WriteAllBytesAsync(source, RichJpeg(), Token);
        var refused = Assert.Single((await fx.ConvertAsync([source], Conversion(Setting(("IFD0:Orientation", ["sideways"]))), WithoutExifTool())).Files);
        Assert.Equal((FileState.Failed, "error.metadata_refused"), (refused.State, refused.ErrorKey));

        var heic = Path.Combine(folder, "photo.heic");
        await File.WriteAllBytesAsync(heic, Rich("heic"), Token);
        Assert.Equal("error.no_route", Assert.Single((await fx.ConvertAsync([heic], Conversion(Setting(("IFD0:Make", ["x"]))), WithoutExifTool())).Files).ErrorKey);
        Assert.Equal(2, Directory.GetFileSystemEntries(folder).Length);
    }

    // ───────── Beside ExifTool ─────────

    private async Task<(string Path, IReadOnlyList<MetadataField> Fields)> WithExifTool(byte[] file, string extension)
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var path = Path.Combine(fx.NewFolder(), "photo." + extension);
        await File.WriteAllBytesAsync(path, file, Token);
        return (path, await ExifTool.ReadAsync(exifTool, path, Token));
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("jpg, big-endian")]
    [InlineData("png")]
    [InlineData("webp")]
    [InlineData("gif")]
    [InlineData("tif")]
    [InlineData("heic")]
    [InlineData("avif")]
    public async Task Every_field_Filee_shows_ExifTool_shows_the_same(string kind)
    {
        var (_, theirs) = await WithExifTool(Rich(kind), kind.Split(',')[0]);
        var all = theirs.GroupBy(f => f.Key).ToDictionary(g => g.Key, g => g.First());

        var own = Read(Rich(kind)).Fields;

        Assert.True(own.Count > 20, $"{own.Count} fields");
        // Every difference at once, not only the first.
        var differ = own.Select(f => (Own: $"{f.Family} {f.Key} = {f.Value}", Theirs: all.TryGetValue(f.Key, out var other) ? $"{other.Family} {f.Key} = {other.Value}" : $"no {f.Key}"))
            .Where(pair => pair.Own != pair.Theirs).Select(pair => $"Filee: {pair.Own}\nExifTool: {pair.Theirs}").ToList();
        Assert.True(differ.Count == 0, string.Join("\n", differ));
        Assert.All(own, f => Assert.Equal((f.Key, f.IsList), (f.Key, all[f.Key].IsList)));
        // What Filee lets people change, they can with ExifTool.
        Assert.All(own.Where(f => f.Editable), f => Assert.True(all[f.Key].Editable, f.Key));
    }

    /// <summary>Every printed form of the EXIF table, one value after another, in one file each.</summary>
    [Fact]
    public async Task Every_word_and_number_form_of_an_EXIF_field_prints_as_ExifTools()
    {
        MetadataTests.ExifToolOrSkip();
        const bool big = true;
        Field[][] photos =
        [
            [Rational(big, 0x829A, 1, 2), Rational(big, 0x829D, 95, 100), Shorts(big, 0x8827, 100, 200), Signed(big, 0x9204, 1, 1), Rational(big, 0x9206, 125, 100), Shorts(big, 0x9208, 21), Shorts(big, 0x9209, 0x59)],
            [Rational(big, 0x829A, 30, 1), Rational(big, 0x829D, 8, 1), Signed(big, 0x9204, 1, 2), Rational(big, 0x9206, 0, 0), Shorts(big, 0x9207, 255), Rational(big, 0x920A, 50, 1)],
            [Rational(big, 0x829A, 10, 1250), Signed(big, 0x9201, -4906, 1000), Signed(big, 0x9204, 7, 10), Rational(big, 0x9205, 497, 100), Rational(big, 0x9206, 1, 0)],
            [Rational(big, 0x829A, 1, 3), Signed(big, 0x9204, 0, 1), Signed(big, 0x9203, -123456, 100000), Bytes(0x9286, [.. "UNICODE\0"u8, .. Encoding.BigEndianUnicode.GetBytes("한국어")]), Shorts(big, 0xA210, 3),
                Bytes(0xA302, [0, 2, 0, 2, 0, 1, 1, 2]), Rational(big, 0xA432, 50, 1, 50, 1, 14, 10, 14, 10)],
        ];
        foreach (var photo in photos)
        {
            var file = With(PlainJpeg(), ExifSegment(Tiff(big, [Bytes(0x8298, "Ann\0Bob\0"u8.ToArray(), 2), Bytes(0x9C9B, [.. Encoding.Unicode.GetBytes("제목"), 0, 0], 1), Pointer(0x8769, photo)])));
            var (_, theirs) = await WithExifTool(file, "jpg");

            var own = Read(file).Fields.Where(f => f.Family == "EXIF").ToList();

            Assert.Equal(photo.Length + 2, own.Count);
            Assert.Equal(own.Select(f => $"{f.Key} = {f.Value}"), own.Select(f => $"{f.Key} = {MetadataTests.ValueOf(theirs, f.Key)}"));
        }
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("jpg, big-endian")]
    [InlineData("png")]
    [InlineData("webp")]
    public async Task ExifTool_reads_what_Filee_wrote_and_warns_of_nothing_new(string kind)
    {
        var (_, before) = await WithExifTool(Rich(kind), kind.Split(',')[0]);
        var edits = Setting(("IFD0:Model", ["A camera with a much longer name"]), ("IFD0:Orientation", ["Rotate 180"]), ("ExifIFD:ExposureTime", ["1/60"]), ("ExifIFD:UserComment", ["한국어"]),
            ("GPS:GPSLatitude", ["45 deg 30' 0.50\""]), ("XMP-dc:Title", ["Old Port at sunset"]), ("XMP-dc:Subject", ["harbour, evening", "boats"]), ("XMP-exif:GPSLatitude", ["45 deg 30' 0.00\" S"]));
        if (kind.StartsWith("jpg", StringComparison.Ordinal))
            edits.Set["IPTC:Keywords"] = ["한국어", "summer"];
        if (kind == "png")
            edits.Set["PNG:Author"] = ["李"];
        edits.Remove.Add("IFD0:Software");

        var (_, after) = await WithExifTool(Write(Rich(kind), edits), kind.Split(',')[0]);

        foreach (var (key, items) in edits.Set)
            Assert.Equal((key, string.Join('\n', items)), (key, MetadataTests.ValueOf(after, key)));
        Assert.Null(MetadataTests.ValueOf(after, "IFD0:Software"));
        static List<string> Others(IReadOnlyList<MetadataField> fields, MetadataEdits edits) =>
        [
            .. fields.Where(f => !ExifTool.NotInTheFile.Contains(f.Group) && f.Family != "File" && f.Tag is not ("IPTCDigest" or "CodedCharacterSet" or "EnvelopeRecordVersion" or "WebP_Flags")
                                 && !edits.Set.ContainsKey(f.Key) && !edits.Remove.Contains(f.Key)).Select(f => $"{f.Key} = {f.Value}"),
        ];
        Assert.Equal(Others(before, edits), Others(after, edits));
        static string? Warning(IReadOnlyList<MetadataField> fields) => fields.FirstOrDefault(f => f is { Group: "ExifTool", Tag: "Warning" })?.Value;
        Assert.Equal(Warning(before), Warning(after));
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("webp")]
    public async Task Both_write_the_same_fields(string kind)
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var (path, _) = await WithExifTool(Rich(kind), kind);
        var edits = Setting(("IFD0:Artist", ["Zoë"]), ("ExifIFD:FNumber", ["2.8"]), ("ExifIFD:ExposureCompensation", ["+1/3"]), ("ExifIFD:DateTimeOriginal", ["2026:08:13 09:00:00"]), ("GPS:GPSLatitude", ["45.5"]),
            ("XMP-dc:Description", ["Boats"]), ("XMP-xmp:CreateDate", ["2026:08:13 09:00:00+09:00"]), ("XMP-photoshop:City", ["Busan"]));
        var (theirs, own) = (Path.Combine(Path.GetDirectoryName(path)!, "theirs." + kind), Path.Combine(Path.GetDirectoryName(path)!, "own." + kind));
        await ExifTool.WriteAsync(exifTool, path, theirs, edits, Token);
        await MetadataWriter.WriteAsync(path, own, edits, Token);

        var (written, ours) = (await ExifTool.ReadAsync(exifTool, theirs, Token), await ExifTool.ReadAsync(exifTool, own, Token));

        foreach (var key in edits.Set.Keys)
            Assert.Equal((key, MetadataTests.ValueOf(written, key)), (key, MetadataTests.ValueOf(ours, key)));
    }

    /// <summary>The numbers of the culture in use have no say.</summary>
    [Fact]
    public void Another_language_changes_no_value()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            Has(Read(Write(RichJpeg(), Setting(("ExifIFD:FNumber", ["2.8"]), ("GPS:GPSAltitude", ["35.5 m"])))), ("ExifIFD:FNumber", "2.8"), ("GPS:GPSAltitude", "35.5 m"), ("ExifIFD:ExposureTime", "1/120"));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
