// The EXIF of a converted camera RAW picture: the fields taken from the RAW, and the EXIF block (a TIFF header and its
// directories) written from them. Only fields of the EXIF standard (Exif 3.0, with the TIFF 6.0 ones it uses and the
// title, comment and rating fields Windows documents) are taken, by the table below, so whatever else a RAW holds (maker
// notes, previews, the raw data's own description, unknown fields) can't get in. Left out on purpose:
// - what describes the RAW rather than the converted picture: its resolution and gamma, how its pixels or the camera's
//   JPEG are coded (ComponentsConfiguration, CompressedBitsPerPixel), the interoperability directory;
// - the maker note and the thumbnail directory (IFD1).
// Orientation is written as 1 (the picture is turned upright when it is read) and ColorSpace as sRGB (it is decoded to it).
// Values are copied, not reprinted: a rational keeps its two numbers.

using System.Buffers.Binary;

namespace Filee.Engines.Metadata;

/// <summary>The directories of an EXIF block.</summary>
internal enum ExifPlace
{
    /// <summary>The first directory (IFD0): the picture and the camera.</summary>
    Image,

    /// <summary>The EXIF directory: the exposure, the lens, the dates.</summary>
    Photo,

    /// <summary>The GPS directory.</summary>
    Gps,
}

/// <summary>Collects EXIF fields and writes them as an EXIF block.</summary>
internal sealed class ExifBlock
{
    /// <summary>The longest text or undefined value taken: a description can be long, a file's claim can be anything.</summary>
    internal const int MaxValue = 1024 * 1024;

    /// <summary>The most all values take together.</summary>
    internal const int MaxTotal = 4 * 1024 * 1024;

    private const ushort Byte = 1, Ascii = 2, Short = 3, Long = 4, Rational = 5, Undefined = 7, SignedRational = 10;

    private const ushort Orientation = 274, ExifPointer = 34665, GpsPointer = 34853, ExifVersion = 36864, ColorSpace = 40961;

    /// <summary>
    /// How a field is written: its type, the most values it has (0: as many as there are), and whether the bytes of an
    /// UNDEFINED value hold numbers in the file's byte order.
    /// </summary>
    private readonly record struct Form(ushort Type, int Max = 1, bool Ordered = false);

    private readonly record struct Field(ushort Type, uint Count, byte[] Data);

    private static readonly Form Text = new(Ascii, 0);

    /// <summary>TIFF 6.0's fields that describe the picture, and Windows' (WIC's "Photo Metadata Policies").</summary>
    private static readonly Dictionary<ushort, Form> ImageFields = new()
    {
        [269] = Text, // DocumentName
        [270] = Text, // ImageDescription
        [271] = Text, // Make
        [272] = Text, // Model
        [305] = Text, // Software
        [306] = Text, // DateTime
        [315] = Text, // Artist
        [316] = Text, // HostComputer
        [Copyright] = Text,
        [18246] = new(Short), // Rating
        [18249] = new(Short), // RatingPercent
        [40091] = new(Byte, 0), // Title, comment, author, keywords and subject, in UTF-16
        [40092] = new(Byte, 0),
        [40093] = new(Byte, 0),
        [40094] = new(Byte, 0),
        [40095] = new(Byte, 0),
    };

    /// <summary>The photographer's copyright and the editor's, each ending in a NUL.</summary>
    private const ushort Copyright = 33432;

    /// <summary>The Exif directory's fields (Exif 3.0), without those the header above leaves out.</summary>
    private static readonly Dictionary<ushort, Form> PhotoFields = new()
    {
        [33434] = new(Rational), // ExposureTime
        [33437] = new(Rational), // FNumber
        [34850] = new(Short), // ExposureProgram
        [34852] = Text, // SpectralSensitivity
        [34855] = new(Short, 4), // PhotographicSensitivity
        [34856] = new(Undefined, 0, Ordered: true), // OECF
        [34864] = new(Short), // SensitivityType
        [34865] = new(Long), // StandardOutputSensitivity
        [34866] = new(Long), // RecommendedExposureIndex
        [34867] = new(Long), // ISOSpeed
        [34868] = new(Long), // ISOSpeedLatitudeyyy
        [34869] = new(Long), // ISOSpeedLatitudezzz
        [ExifVersion] = new(Undefined, 4),
        [36867] = Text, // DateTimeOriginal
        [36868] = Text, // DateTimeDigitized
        [36880] = Text, // OffsetTime
        [36881] = Text, // OffsetTimeOriginal
        [36882] = Text, // OffsetTimeDigitized
        [37377] = new(SignedRational), // ShutterSpeedValue
        [37378] = new(Rational), // ApertureValue
        [37379] = new(SignedRational), // BrightnessValue
        [37380] = new(SignedRational), // ExposureBiasValue
        [37381] = new(Rational), // MaxApertureValue
        [37382] = new(Rational), // SubjectDistance
        [37383] = new(Short), // MeteringMode
        [37384] = new(Short), // LightSource
        [37385] = new(Short), // Flash
        [37386] = new(Rational), // FocalLength
        [37396] = new(Short, 4), // SubjectArea
        [37510] = new(Undefined, 0, Ordered: true), // UserComment (its UTF-16 is in the file's byte order)
        [37520] = Text, // SubSecTime
        [37521] = Text, // SubSecTimeOriginal
        [37522] = Text, // SubSecTimeDigitized
        [37888] = new(SignedRational), // Temperature
        [37889] = new(Rational), // Humidity
        [37890] = new(Rational), // Pressure
        [37891] = new(SignedRational), // WaterDepth
        [37892] = new(Rational), // Acceleration
        [37893] = new(SignedRational), // CameraElevationAngle
        [40960] = new(Undefined, 4), // FlashpixVersion
        [40962] = new(Long), // PixelXDimension: whoever writes the picture sets both to its own size
        [40963] = new(Long), // PixelYDimension
        [40964] = Text, // RelatedSoundFile
        [41483] = new(Rational), // FlashEnergy
        [41484] = new(Undefined, 0, Ordered: true), // SpatialFrequencyResponse
        [41486] = new(Rational), // FocalPlaneXResolution
        [41487] = new(Rational), // FocalPlaneYResolution
        [41488] = new(Short), // FocalPlaneResolutionUnit
        [41492] = new(Short, 2), // SubjectLocation
        [41493] = new(Rational), // ExposureIndex
        [41495] = new(Short), // SensingMethod
        [41728] = new(Undefined, 1), // FileSource
        [41729] = new(Undefined, 1), // SceneType
        [41730] = new(Undefined, 0, Ordered: true), // CFAPattern
        [41985] = new(Short), // CustomRendered
        [41986] = new(Short), // ExposureMode
        [41987] = new(Short), // WhiteBalance
        [41988] = new(Rational), // DigitalZoomRatio
        [41989] = new(Short), // FocalLengthIn35mmFilm
        [41990] = new(Short), // SceneCaptureType
        [41991] = new(Short), // GainControl
        [41992] = new(Short), // Contrast
        [41993] = new(Short), // Saturation
        [41994] = new(Short), // Sharpness
        [41995] = new(Undefined, 0, Ordered: true), // DeviceSettingDescription
        [41996] = new(Short), // SubjectDistanceRange
        [42016] = Text, // ImageUniqueID
        [42032] = Text, // CameraOwnerName
        [42033] = Text, // BodySerialNumber
        [42034] = new(Rational, 4), // LensSpecification
        [42035] = Text, // LensMake
        [42036] = Text, // LensModel
        [42037] = Text, // LensSerialNumber
        [42038] = Text, // ImageTitle
        [42039] = Text, // Photographer
        [42040] = Text, // ImageEditor
        [42041] = Text, // CameraFirmware
        [42042] = Text, // RAWDevelopingSoftware
        [42043] = Text, // ImageEditingSoftware
        [42044] = Text, // MetadataEditingSoftware
        [42080] = new(Short), // CompositeImage
        [42081] = new(Short, 2), // SourceImageNumberOfCompositeImage
        [42082] = new(Undefined, 0, Ordered: true), // SourceExposureTimesOfCompositeImage
    };

    /// <summary>The GPS directory's fields (Exif 3.0).</summary>
    private static readonly Dictionary<ushort, Form> GpsFields = new()
    {
        [0] = new(Byte, 4), // GPSVersionID
        [1] = Text, // GPSLatitudeRef
        [2] = new(Rational, 3), // GPSLatitude
        [3] = Text, // GPSLongitudeRef
        [4] = new(Rational, 3), // GPSLongitude
        [5] = new(Byte), // GPSAltitudeRef
        [6] = new(Rational), // GPSAltitude
        [7] = new(Rational, 3), // GPSTimeStamp
        [8] = Text, // GPSSatellites
        [9] = Text, // GPSStatus
        [10] = Text, // GPSMeasureMode
        [11] = new(Rational), // GPSDOP
        [12] = Text, // GPSSpeedRef
        [13] = new(Rational), // GPSSpeed
        [14] = Text, // GPSTrackRef
        [15] = new(Rational), // GPSTrack
        [16] = Text, // GPSImgDirectionRef
        [17] = new(Rational), // GPSImgDirection
        [18] = Text, // GPSMapDatum
        [19] = Text, // GPSDestLatitudeRef
        [20] = new(Rational, 3), // GPSDestLatitude
        [21] = Text, // GPSDestLongitudeRef
        [22] = new(Rational, 3), // GPSDestLongitude
        [23] = Text, // GPSDestBearingRef
        [24] = new(Rational), // GPSDestBearing
        [25] = Text, // GPSDestDistanceRef
        [26] = new(Rational), // GPSDestDistance
        [27] = new(Undefined, 0, Ordered: true), // GPSProcessingMethod
        [28] = new(Undefined, 0, Ordered: true), // GPSAreaInformation
        [29] = Text, // GPSDateStamp
        [30] = new(Short), // GPSDifferential
        [31] = new(Rational), // GPSHPositioningError
    };

    private static Dictionary<ushort, Form> FieldsOf(ExifPlace place) => place switch
    {
        ExifPlace.Image => ImageFields,
        ExifPlace.Photo => PhotoFields,
        _ => GpsFields,
    };

    private readonly SortedDictionary<ushort, Field>[] _fields = [new(), new(), new()];
    private readonly bool _bigEndian;
    private int _total;

    /// <param name="bigEndian">The byte order the block is written in: its main source's.</param>
    public ExifBlock(bool bigEndian) => _bigEndian = bigEndian;

    /// <summary>No field was taken.</summary>
    public bool IsEmpty => Array.TrueForAll(_fields, f => f.Count == 0);

    /// <summary>
    /// The camera's own fields are there (an exposure, a date …), not only what the first directory says about the file.
    /// </summary>
    public bool HasPhotoFields => _fields[(int)ExifPlace.Photo].Count > 0;

    /// <summary>
    /// Takes the fields of <paramref name="place"/> from <paramref name="directory"/> that aren't there yet, whichever
    /// directory of the file it is: TIFF/EP files keep the exposure in the first directory.
    /// </summary>
    public void Take(TiffReader tiff, Dictionary<ushort, TiffEntry> directory, ExifPlace place)
    {
        var fields = _fields[(int)place];
        foreach (var (tag, form) in FieldsOf(place))
        {
            if (fields.ContainsKey(tag) || !directory.TryGetValue(tag, out var entry))
                continue;
            // Numbers past the field's own are cut, texts and undefined values taken whole or not at all.
            if (form.Max > 0 && entry.Count > form.Max)
                entry = entry with { Count = (uint)form.Max };
            if (tiff.Value(entry, Math.Min(MaxValue, MaxTotal - _total)) is { } value
                && Convert(tag, form, entry, value, tiff.BigEndian) is { } field)
            {
                fields.Add(tag, field);
                _total += field.Data.Length;
            }
        }
    }

    /// <summary>The value in the field's own type and this block's byte order, or null when it isn't one the field can have.</summary>
    private Field? Convert(ushort tag, Form form, TiffEntry entry, byte[] value, bool bigEndian)
    {
        switch (form.Type)
        {
            case Ascii:
                return entry.Type is Byte or Ascii or Undefined or 129 && TextOf(tag, value) is { } text
                    ? new Field(Ascii, (uint)text.Length, text) : null;
            case Byte or Undefined:
                if (entry.Type is not (Byte or Ascii or Undefined) || form.Ordered && bigEndian != _bigEndian)
                    return null;
                return new Field(form.Type, (uint)value.Length, value);
        }

        var written = TiffReader.SizeOf(form.Type);
        var read = TiffReader.SizeOf(entry.Type);
        var data = new byte[entry.Count * written];
        for (var i = 0; i < entry.Count; i++)
        {
            if (NumberOf(entry.Type, value.AsSpan(i * read, read), bigEndian) is not var (over, under))
                return null;
            var into = data.AsSpan(i * written, written);
            switch (form.Type)
            {
                case Short when under == 1 && over is >= 0 and <= ushort.MaxValue:
                    Put16(into, (ushort)over);
                    break;
                case Long when under == 1 && over is >= 0 and <= uint.MaxValue:
                    Put32(into, (uint)over);
                    break;
                case Rational:
                    if (over < 0 && under < 0)
                        (over, under) = (-over, -under);
                    if (over < 0 || under < 0)
                        return null;
                    Put32(into, (uint)over);
                    Put32(into[4..], (uint)under);
                    break;
                case SignedRational when over is >= int.MinValue and <= int.MaxValue && under is >= int.MinValue and <= int.MaxValue:
                    Put32(into, (uint)(int)over);
                    Put32(into[4..], (uint)(int)under);
                    break;
                default:
                    return null;
            }
        }
        return new Field(form.Type, entry.Count, data);
    }

    /// <summary>One number as a fraction (a whole number over 1), or null for a type that isn't one of EXIF's.</summary>
    private static (long Over, long Under)? NumberOf(ushort type, ReadOnlySpan<byte> bytes, bool big)
    {
        return type switch
        {
            1 => (bytes[0], 1),
            3 => (big ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes), 1),
            8 => (big ? BinaryPrimitives.ReadInt16BigEndian(bytes) : BinaryPrimitives.ReadInt16LittleEndian(bytes), 1),
            4 => (U32(bytes, big), 1),
            9 => ((int)U32(bytes, big), 1),
            5 => (U32(bytes, big), U32(bytes[4..], big)),
            10 => ((int)U32(bytes, big), (int)U32(bytes[4..], big)),
            _ => null,
        };

        static uint U32(ReadOnlySpan<byte> bytes, bool big) =>
            big ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    }

    /// <summary>
    /// A text up to its NUL (cameras leave old memory behind it) without the spaces they fill it up with, and one NUL;
    /// null when nothing is left. A copyright has two parts, the photographer's and the editor's. UTF-8 (Exif 3.0's own
    /// type) is written as ASCII, as every reader takes it.
    /// </summary>
    private static byte[]? TextOf(ushort tag, byte[] value)
    {
        var text = new List<byte>(value.Length + 1);
        var rest = value.AsSpan();
        var blank = true;
        for (var part = 0; part < (tag == Copyright ? 2 : 1) && rest.Length > 0; part++)
        {
            var end = rest.IndexOf((byte)0);
            var one = (end < 0 ? rest : rest[..end]).TrimEnd((byte)' ');
            rest = end < 0 ? [] : rest[(end + 1)..];
            blank &= one.IsEmpty;
            if (part > 0 && one.IsEmpty)
                break;
            // An empty photographer's part before an editor's is a space (Exif 3.0, Copyright).
            text.AddRange(one.IsEmpty ? " "u8 : one);
            text.Add(0);
        }
        return blank ? null : [.. text];
    }

    /// <summary>The block: a TIFF header, the first directory, then the EXIF and GPS ones and their values.</summary>
    public byte[] Write()
    {
        var image = new SortedDictionary<ushort, Field>(_fields[(int)ExifPlace.Image]) { [Orientation] = ShortField(1) };
        var photo = new SortedDictionary<ushort, Field>(_fields[(int)ExifPlace.Photo]) { [ColorSpace] = ShortField(1) };
        // The one field without which the data isn't Exif; the files that lack it (TIFF/EP) hold nothing newer than 2.32.
        photo.TryAdd(ExifVersion, new Field(Undefined, 4, "0232"u8.ToArray()));
        var gps = _fields[(int)ExifPlace.Gps];

        // The pointers are set once the directories' places are known; their size doesn't depend on them.
        image[ExifPointer] = LongField(0);
        if (gps.Count > 0)
            image[GpsPointer] = LongField(0);
        var photoAt = 8 + SizeOf(image);
        var gpsAt = photoAt + SizeOf(photo);
        image[ExifPointer] = LongField((uint)photoAt);
        if (gps.Count > 0)
            image[GpsPointer] = LongField((uint)gpsAt);

        var block = new byte[gps.Count > 0 ? gpsAt + SizeOf(gps) : gpsAt];
        (_bigEndian ? "MM"u8 : "II"u8).CopyTo(block);
        Put16(block.AsSpan(2), 42);
        Put32(block.AsSpan(4), 8);
        WriteDirectory(block, 8, image);
        WriteDirectory(block, photoAt, photo);
        if (gps.Count > 0)
            WriteDirectory(block, gpsAt, gps);
        return block;
    }

    private Field ShortField(ushort value)
    {
        var data = new byte[2];
        Put16(data, value);
        return new Field(Short, 1, data);
    }

    private Field LongField(uint value)
    {
        var data = new byte[4];
        Put32(data, value);
        return new Field(Long, 1, data);
    }

    /// <summary>The bytes a directory takes with its values, which start at even places.</summary>
    private static int SizeOf(SortedDictionary<ushort, Field> fields) =>
        2 + fields.Count * 12 + 4 + fields.Values.Sum(f => f.Data.Length > 4 ? (f.Data.Length + 1) & ~1 : 0);

    private void WriteDirectory(byte[] block, int at, SortedDictionary<ushort, Field> fields)
    {
        Put16(block.AsSpan(at), (ushort)fields.Count);
        var entry = at + 2;
        var values = entry + fields.Count * 12 + 4; // and no next directory: 0
        foreach (var (tag, field) in fields)
        {
            Put16(block.AsSpan(entry), tag);
            Put16(block.AsSpan(entry + 2), field.Type);
            Put32(block.AsSpan(entry + 4), field.Count);
            if (field.Data.Length <= 4)
            {
                field.Data.CopyTo(block, entry + 8);
            }
            else
            {
                Put32(block.AsSpan(entry + 8), (uint)values);
                field.Data.CopyTo(block, values);
                values += (field.Data.Length + 1) & ~1;
            }
            entry += 12;
        }
    }

    private void Put16(Span<byte> into, ushort value)
    {
        if (_bigEndian)
            BinaryPrimitives.WriteUInt16BigEndian(into, value);
        else
            BinaryPrimitives.WriteUInt16LittleEndian(into, value);
    }

    private void Put32(Span<byte> into, uint value)
    {
        if (_bigEndian)
            BinaryPrimitives.WriteUInt32BigEndian(into, value);
        else
            BinaryPrimitives.WriteUInt32LittleEndian(into, value);
    }
}
