// Reads WMO GRIB2 messages (ERA5 and other gridded weather data) into plain float grids.
//
// Supports edition 2 with grid template 3.0 (regular lat/lon), product template 4.0, data representation templates
// 5.0 (simple packing) and 5.2 (complex packing), with or without a Section 6 bitmap. Packed values are read straight
// from the bit stream; no external library or native codec is used. Other templates are refused with a clear reason.

using System.Buffers.Binary;

namespace Filee.Engines.Grib;

/// <summary>One decoded GRIB2 field.</summary>
internal sealed class GribField
{
    public int Edition { get; init; } = 2;
    public int Discipline { get; init; }
    public int Centre { get; init; }
    public string Parameter { get; init; } = "";
    public string LongName { get; init; } = "";
    public string Units { get; init; } = "";
    public int ParameterCategory { get; init; }
    public int ParameterNumber { get; init; }
    public int LevelType { get; init; }
    public double Level { get; init; }
    public string LevelUnits { get; init; } = "";
    public DateTime ReferenceTime { get; init; }
    public int ForecastHours { get; init; }
    public int ForecastMinutes { get; init; }
    public int Ni { get; init; }
    public int Nj { get; init; }
    /// <summary>1D (length Nj) or flattened 2D (length Ni*Nj when CoordinatesAre2D) coordinate values.</summary>
    public double[] Latitude { get; init; } = [];
    public double[] Longitude { get; init; } = [];
    public bool CoordinatesAre2D { get; init; }
    public bool PointGrid { get; init; }
    public string GridMappingName { get; init; } = "";
    public List<NetCdfAttribute>? ProjectionAttributes { get; init; }
    public bool NorthToSouth { get; init; }
    public int ScanningMode { get; init; }
    public float[] Values { get; init; } = [];
    /// <summary>When non-zero, Values holds Ni·Nj·MatrixNr·MatrixNc cells (matrix-of-values packing).</summary>
    public int MatrixNr { get; init; }
    public int MatrixNc { get; init; }
}

/// <summary>Strict GRIB2 parser for the templates needed by ERA5 and similar regular grids.</summary>
internal static class Grib2Reader
{
    internal const int MaxPoints = 10_000_000;
    private const int MaxMessages = 512;

    public static List<GribField> Read(byte[] data, string? inputPath = null) =>
        data.Length >= 8 && data[7] == 1
            ? Grib1Reader.Read(data)
            : ReadEdition2(ExpandRepeatedFields(data), inputPath);

    /// <summary>Splits multi-field GRIB2 messages (repeated Sections 4-7, or an all-ones total length)
    /// into self-contained single-field messages that share Sections 1 and 3.</summary>
    private static byte[] ExpandRepeatedFields(byte[] data)
    {
        var output = new List<byte>();
        var pos = 0;
        while (pos + 16 <= data.Length)
        {
            if (System.Text.Encoding.ASCII.GetString(data, pos, 4) != "GRIB" || data[pos + 7] != 2)
                throw new InvalidDataException("GRIB: message marker is missing.");
            var total = BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(pos + 8, 8));
            var messageEnd = total == ulong.MaxValue ? data.Length : pos + (int)total;
            if (total != ulong.MaxValue && (total < 16 || total > (ulong)(data.Length - pos)))
                throw new InvalidDataException("GRIB: invalid message length.");
            var sectionEnd = messageEnd - pos >= 4 &&
                             System.Text.Encoding.ASCII.GetString(data, messageEnd - 4, 4) == "7777"
                ? messageEnd - 4 : messageEnd;
            var sections = new List<(int Offset, int Length, byte Number)>();
            var cursor = pos + 16;
            while (cursor + 5 <= sectionEnd)
            {
                var length = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(cursor, 4));
                if (length < 5 || cursor + length > sectionEnd)
                    throw new InvalidDataException("GRIB: invalid section length.");
                sections.Add((cursor, length, data[cursor + 4]));
                cursor += length;
            }
            (int Offset, int Length) s1 = default, s3 = default;
            var fields = new List<List<(int Offset, int Length)>>();
            void Flush()
            {
                if (s1.Length == 0 || s3.Length == 0 || fields.Count == 0)
                    return;
                foreach (var field in fields)
                {
                    var body = new List<byte>();
                    body.AddRange(data.AsSpan(s1.Offset, s1.Length));
                    body.AddRange(data.AsSpan(s3.Offset, s3.Length));
                    foreach (var (offset, length) in field)
                        body.AddRange(data.AsSpan(offset, length));
                    var header = new byte[16];
                    System.Text.Encoding.ASCII.GetBytes("GRIB").CopyTo(header, 0);
                    header[7] = 2;
                    BinaryPrimitives.WriteUInt64BigEndian(header.AsSpan(8, 8), (ulong)(16 + body.Count + 9));
                    output.AddRange(header);
                    output.AddRange(body);
                    output.AddRange([0, 0, 0, 5, 8, (byte)'7', (byte)'7', (byte)'7', (byte)'7']);
                }
                fields.Clear();
            }
            foreach (var (offset, length, number) in sections)
            {
                switch (number)
                {
                    case 1:
                        Flush();
                        s1 = (offset, length);
                        s3 = default;
                        break;
                    case 2:
                        break; // local use
                    case 3:
                        Flush();
                        s3 = (offset, length);
                        break;
                    case 4:
                        fields.Add([(offset, length)]);
                        break;
                    case 5 or 6 or 7:
                        if (fields.Count == 0)
                            throw new InvalidDataException("GRIB: section out of order.");
                        fields[^1].Add((offset, length));
                        break;
                }
            }
            Flush();
            if (output.Count == 0)
                throw new InvalidDataException("GRIB: incomplete message (sections 1, 3 or 4 missing).");
            pos = messageEnd;
        }
        return output.ToArray();
    }

    private static List<GribField> ReadEdition2(byte[] data, string? inputPath)
    {
        if (data.Length < 16)
            throw new InvalidDataException("GRIB: file too short.");
        var fields = new List<GribField>();
        byte[]? previousBitmap = null;
        var pos = 0;
        while (pos + 16 <= data.Length)
        {
            if (data.Length - pos < 16 || System.Text.Encoding.ASCII.GetString(data, pos, 4) != "GRIB")
                throw new InvalidDataException("GRIB: message marker is missing.");
            var edition = data[pos + 7];
            if (edition != 2)
                throw new InvalidDataException($"GRIB: edition {edition} is not supported (need GRIB2).");
            var totalLength = BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(pos + 8, 8));
            if (totalLength > (ulong)(data.Length - pos) || totalLength < 16)
                throw new InvalidDataException("GRIB: invalid message length.");
            var end = pos + (int)totalLength;
            if (pos + 5 >= end || data[pos + 4] == 0x04 && BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos + 6, 2)) > 1)
                throw new InvalidDataException("GRIB: unsupported section layout.");

            var discipline = data[pos + 6];
            var centre = 0;
            int? gridTemplate = null, productTemplate = null, repTemplate = null;
            int ni = 0, nj = 0, scanMode = 0, bitmapIndicator = 255, numPresent = 0;
            double[]? latitudes = null, longitudes = null;
            GribGrid? grid = null;
            Dictionary<string, string>? product = null;
            DateTime referenceTime = default;
            int spectralJ = 0, spectralK = 0, spectralM = 0;
            int bifI = 0, bifJ = 0;
            byte bifTrunc = 0;
            int refBits = 0, refGroupWidthBits = 0, refGroupWidthBase = 0;
            int refGroupLengthBase = 0, lengthIncrement = 0, lastGroupLength = 0, scaledLengthBits = 0;
            int groups = 0, missingMode = 0, spatialOrder = 0, extraOctets = 0, ieeePrecision = 0;
            double refValue = 0, step = 0;
            byte[]? bitmap = null, packed = null, section5 = null, trailing = [];

            var cursor = pos + 16;
            while (cursor + 5 <= end)
            {
                var length = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(cursor, 4));
                if (length < 5 || cursor + length > end)
                    throw new InvalidDataException("GRIB: invalid section length.");
                var number = data[cursor + 4];
                var s = data.AsSpan(cursor, length);
                if (number == 5)
                    section5 = s.ToArray();
                switch (number)
                {
                    case 1:
                        centre = BinaryPrimitives.ReadUInt16BigEndian(s.Slice(5, 2));
                        var year = BinaryPrimitives.ReadUInt16BigEndian(s.Slice(12, 2));
                        if (s.Length < 19 || year < 1900 || year > 2200 || s[14] is < 1 or > 12 || s[15] is < 1 or > 31 ||
                            s[16] > 23 || s[17] > 59 || s[18] > 59)
                            throw new InvalidDataException("GRIB: invalid reference time.");
                        referenceTime = new DateTime(year, s[14], s[15], s[16], s[17], s[18], DateTimeKind.Utc);
                        break;
                    case 2:
                        break; // local use
                    case 3:
                        if (s.Length < 16)
                            throw new InvalidDataException("GRIB: truncated grid section.");
                        gridTemplate = BinaryPrimitives.ReadUInt16BigEndian(s.Slice(12, 2));
                        var dataPoints = checked((int)BinaryPrimitives.ReadUInt32BigEndian(s.Slice(6, 4)));
                        if (gridTemplate == 50 && s.Length >= 26)
                        {
                            spectralJ = (int)BinaryPrimitives.ReadUInt32BigEndian(s.Slice(14, 4));
                            spectralK = (int)BinaryPrimitives.ReadUInt32BigEndian(s.Slice(18, 4));
                            spectralM = (int)BinaryPrimitives.ReadUInt32BigEndian(s.Slice(22, 4));
                        }
                        if (gridTemplate == 63 && s.Length >= 24)
                        {
                            bifI = (int)BinaryPrimitives.ReadUInt32BigEndian(s.Slice(15, 4));
                            bifJ = (int)BinaryPrimitives.ReadUInt32BigEndian(s.Slice(19, 4));
                            bifTrunc = s[23];
                        }
                        grid = Grib2Grids.Parse(gridTemplate.Value, s.Slice(14), s[10], s[11], dataPoints, inputPath);
                        ni = grid.Ni;
                        nj = grid.Nj;
                        latitudes = grid.Latitudes;
                        longitudes = grid.Longitudes;
                        scanMode = grid.ScanMode;
                        break;
                    case 4:
                        if (s.Length < 9)
                            throw new InvalidDataException("GRIB: truncated product section.");
                        productTemplate = BinaryPrimitives.ReadUInt16BigEndian(s.Slice(7, 2));
                        if (s.Length >= 34)
                            product = Product0(s.Slice(9), discipline);
                        break;
                    case 5:
                        if (s.Length < 11)
                            throw new InvalidDataException("GRIB: truncated data representation section.");
                        numPresent = checked((int)BinaryPrimitives.ReadUInt32BigEndian(s.Slice(5, 4)));
                        repTemplate = BinaryPrimitives.ReadUInt16BigEndian(s.Slice(9, 2));
                        if (repTemplate == 4)
                        {
                            if (s.Length < 12)
                                throw new InvalidDataException("GRIB: truncated IEEE data representation section.");
                            ieeePrecision = s[11];
                        }
                        else
                        {
                            if (s.Length < 20)
                                throw new InvalidDataException("GRIB: truncated data representation section.");
                            var r = BinaryPrimitives.ReadSingleBigEndian(s.Slice(11, 4));
                            // WMO Regulation 92.1.5: binary and decimal scale factors are sign-magnitude integers.
                            var e = SignMagnitude16(BinaryPrimitives.ReadUInt16BigEndian(s.Slice(15, 2)));
                            var d = SignMagnitude16(BinaryPrimitives.ReadUInt16BigEndian(s.Slice(17, 2)));
                            refBits = s[19];
                            (refValue, step) = Scale(r, e, d);
                        }
                        if (repTemplate is 2 or 3 && s.Length >= 47)
                        {
                            missingMode = s[22];
                            groups = checked((int)BinaryPrimitives.ReadUInt32BigEndian(s.Slice(31, 4)));
                            refGroupWidthBase = s[35];
                            refGroupWidthBits = s[36];
                            refGroupLengthBase = checked((int)BinaryPrimitives.ReadUInt32BigEndian(s.Slice(37, 4)));
                            lengthIncrement = s[41];
                            lastGroupLength = checked((int)BinaryPrimitives.ReadUInt32BigEndian(s.Slice(42, 4)));
                            scaledLengthBits = s[46];
                            if (repTemplate == 3 && s.Length >= 49)
                            {
                                spatialOrder = s[47];
                                extraOctets = s[48];
                            }
                        }
                        break;
                    case 6:
                        if (s.Length < 6)
                            throw new InvalidDataException("GRIB: truncated bitmap section.");
                        bitmapIndicator = s[5];
                        if (bitmapIndicator is 0 or 254)
                        {
                            if (s.Length > 6)
                                bitmap = previousBitmap = s.Slice(6).ToArray();
                            else
                                bitmap = previousBitmap;
                        }
                        break;
                    case 7:
                        packed = s.Slice(5).ToArray();
                        trailing = end - cursor - length >= 4
                            ? data.AsSpan(end - 4, 4).ToArray() // the "7777" end marker
                            : [];
                        break;
                    case 8:
                        if (length != 5 || cursor + 5 > data.Length ||
                            System.Text.Encoding.ASCII.GetString(data, cursor + 5, Math.Min(4, data.Length - cursor - 5)) != "7777")
                            throw new InvalidDataException("GRIB: end marker is missing.");
                        break;
                    default:
                        throw new InvalidDataException($"GRIB: unknown section {number}.");
                }
                cursor += length;
            }

            if (gridTemplate is null || productTemplate is null || repTemplate is null || latitudes is null || longitudes is null ||
                product is null || packed is null)
                throw new InvalidDataException("GRIB: incomplete message (sections 3, 4, 5, 6 or 7 missing).");
            // Templates 4.0..4.48 and most centre-local templates share the 25-byte parameter/level/time core.
            if (productTemplate > 48 && productTemplate < 256)
                throw new InvalidDataException($"GRIB: product template {productTemplate} is not supported.");
            if (repTemplate is not (0 or 2 or 3 or 4 or 40 or 41 or 42 or 50 or 51 or 61 or 200 or 50001 or 50002 or 53 or 40000 or 40010 or 1))
                throw new InvalidDataException($"GRIB: packing template 5.{repTemplate} is not supported.");
            if (repTemplate == 1 && (section5 is null || section5.Length < 21 || section5[20] != 0))
                throw new InvalidDataException("GRIB: matrix-of-values packing is not supported as a scalar grid.");
            if (repTemplate == 3 && groups > 0 && (spatialOrder is not (1 or 2) || extraOctets is < 1 or > 4))
                throw new InvalidDataException("GRIB: unsupported spatial differencing descriptor.");
            if (repTemplate == 4 && ieeePrecision is not (1 or 2))
                throw new InvalidDataException("GRIB: unsupported IEEE precision.");
            if (bitmapIndicator is not (0 or 254 or 255))
                throw new InvalidDataException("GRIB: unsupported bitmap indicator.");
            if (bitmapIndicator == 255)
                bitmap = previousBitmap is not null &&
                         CountBitmapBits(previousBitmap, checked(ni * nj)) == numPresent
                    ? previousBitmap : null;

            Grib2MatrixField? matrix = null;
            if (repTemplate == 1 && section5 is not null &&
                (section5[20] == 1 || section5.Length > 21 && section5[21] == 1))
                matrix = Grib2Matrix.TryDecode(section5, packed,
                    bitmapIndicator is 0 or 254 ? bitmap : null, ni, nj, numPresent);

            float[] values;
            switch (repTemplate.Value)
            {
                case 0 or 1:
                    values = SimplePacking(packed, numPresent, refBits, refValue, step);
                    break;
                case 4:
                    values = IeeePacking(packed, numPresent, ieeePrecision);
                    break;
                case 2 or 3 when groups == 0:
                    values = ConstantField(numPresent, refValue);
                    break;
                case 2 or 3:
                    values = ComplexPacking(packed, numPresent, refBits, refValue, step, groups, refGroupWidthBase,
                        refGroupWidthBits, refGroupLengthBase, lengthIncrement, lastGroupLength, scaledLengthBits,
                        missingMode, spatialOrder, extraOctets);
                    break;
                case 41 or 40010:
                    values = Grib2Png.Decode(section5!, packed, numPresent);
                    break;
                case 42:
                    values = Grib2Ccsds.Decode(section5!, packed, numPresent);
                    break;
                case 50:
                    values = Grib2Packings.SpectralSimple(section5!, packed, grid!.Ni);
                    break;
                case 51:
                    values = Grib2Spectral.DecodeSpectralComplex(section5!,
                        trailing.Length > 0 ? Concat(packed, trailing) : packed,
                        spectralJ, spectralK, spectralM, grid!.Ni);
                    break;
                case 53:
                    values = Grib2Spectral.DecodeBifourier(section5!, packed,
                        bifI, bifJ, bifTrunc, numPresent);
                    break;
                case 40 or 40000:
                    values = Grib2Jpeg2000.Decode(section5!, packed, numPresent);
                    break;
                default:
                    if (section5 is null ||
                        !Grib2Packings.TryDecode(repTemplate.Value, section5, packed, numPresent, grid!, out values))
                        throw new InvalidDataException($"GRIB: packing template 5.{repTemplate} is not supported.");
                    break;
            }
            if (matrix is not null)
                values = matrix.Values;
            var mapped = matrix is not null
                ? values
                : ExpandGrid(values, grid!, bitmapIndicator is 0 or 254 ? bitmap : null);
            fields.Add(new GribField
            {
                MatrixNr = matrix?.Nr ?? 0,
                MatrixNc = matrix?.Nc ?? 0,
                Discipline = discipline,
                Centre = centre,
                Parameter = product["parameter"],
                LongName = product["longName"],
                Units = product["units"],
                ParameterCategory = int.Parse(product["category"], System.Globalization.CultureInfo.InvariantCulture),
                ParameterNumber = int.Parse(product["number"], System.Globalization.CultureInfo.InvariantCulture),
                LevelType = byte.Parse(product["levelType"], System.Globalization.CultureInfo.InvariantCulture),
                Level = double.Parse(product["level"], System.Globalization.CultureInfo.InvariantCulture),
                LevelUnits = product["levelUnits"],
                ReferenceTime = referenceTime,
                ForecastHours = int.Parse(product["hours"], System.Globalization.CultureInfo.InvariantCulture),
                ForecastMinutes = int.Parse(product["minutes"], System.Globalization.CultureInfo.InvariantCulture),
                Ni = ni,
                Nj = nj,
                Latitude = latitudes,
                Longitude = longitudes,
                CoordinatesAre2D = grid!.CoordinatesAre2D,
                PointGrid = grid.PointGrid,
                GridMappingName = grid.GridMappingName,
                ProjectionAttributes = grid.ProjectionAttributes,
                NorthToSouth = (scanMode & 0x40) == 0,
                ScanningMode = scanMode,
                Values = mapped,
            });
            if (fields.Count > MaxMessages)
                throw new InvalidDataException("GRIB: too many messages.");
            pos = end;
        }
        if (fields.Count == 0)
            throw new InvalidDataException("GRIB: no messages found.");
        return fields;
    }

    internal static (double Reference, double Step) Scale(float reference, int binary, int decimalScale)
    {
        var divisor = Math.Pow(10, decimalScale);
        return (reference / divisor, Math.Pow(2, binary) / divisor);
    }

    private static (int Ni, int Nj, double[] Lat, double[] Lon, int ScanMode) RegularLatLon(ReadOnlySpan<byte> t)
    {
        if (t.Length < 58)
            throw new InvalidDataException("GRIB: truncated lat/lon grid template.");
        var ni = checked((int)BinaryPrimitives.ReadUInt32BigEndian(t.Slice(16, 4)));
        var nj = checked((int)BinaryPrimitives.ReadUInt32BigEndian(t.Slice(20, 4)));
        if (ni is < 1 or > 10000 || nj is < 1 or > 10000 || (long)ni * nj > MaxPoints)
            throw new InvalidDataException("GRIB: grid too large.");
        var la1 = SignMagnitude32(BinaryPrimitives.ReadUInt32BigEndian(t.Slice(32, 4))) / 1e6;
        var lo1 = SignMagnitude32(BinaryPrimitives.ReadUInt32BigEndian(t.Slice(36, 4))) / 1e6;
        var di = BinaryPrimitives.ReadUInt32BigEndian(t.Slice(49, 4)) / 1e6;
        var dj = BinaryPrimitives.ReadUInt32BigEndian(t.Slice(53, 4)) / 1e6;
        var scan = t[57];
        if (di <= 0 || dj <= 0)
            throw new InvalidDataException("GRIB: invalid grid increments.");
        var dLon = (scan & 0x80) != 0 ? -di : di;
        var dLat = (scan & 0x40) != 0 ? dj : -dj;
        var lat = new double[nj];
        var lon = new double[ni];
        for (var j = 0; j < nj; j++)
            lat[j] = la1 + j * dLat;
        for (var i = 0; i < ni; i++)
            lon[i] = lo1 + i * dLon;
        return (ni, nj, lat, lon, scan);
    }

    private static Dictionary<string, string> Product0(ReadOnlySpan<byte> t, int discipline)
    {
        if (t.Length < 25)
            throw new InvalidDataException("GRIB: truncated product template.");
        var category = t[0];
        var number = t[1];
        var (name, longName, units) = ParameterName(discipline, category, number);
        var unit = t[8];
        var rawForecast = BinaryPrimitives.ReadUInt32BigEndian(t.Slice(9, 4));
        var forecast = (int)(rawForecast & 0x7fffffff) * ((rawForecast & 0x80000000) != 0 ? -1 : 1);
        var levelType = t[13];
        var scale = unchecked((sbyte)t[14]);
        var level = BinaryPrimitives.ReadUInt32BigEndian(t.Slice(15, 4)) / Math.Pow(10, scale);
        return new Dictionary<string, string>
        {
            ["category"] = category.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["number"] = number.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["parameter"] = name,
            ["longName"] = longName,
            ["units"] = units,
            ["levelType"] = levelType.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["level"] = level.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["levelUnits"] = LevelUnits(levelType),
            ["hours"] = (unit == 1 ? forecast : 0).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["minutes"] = (unit == 0 ? forecast : 0).ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    /// <summary>WMO Code Table 4.2 names for common ERA5 parameters; the rest get a stable generic id.</summary>
    private static (string Name, string LongName, string Units) ParameterName(int discipline, int category, int number) =>
        (discipline, category, number) switch
        {
            (0, 0, 0) => ("t", "Temperature", "K"),
            (0, 0, 6) => ("d2m", "Dewpoint temperature", "K"),
            (0, 1, 1) => ("r", "Relative humidity", "%"),
            (0, 1, 8) => ("tp", "Total precipitation", "m"),
            (0, 1, 22) => ("ciwc", "Specific cloud ice water content", "kg kg-1"),
            (0, 1, 23) => ("clwc", "Specific cloud liquid water content", "kg kg-1"),
            (0, 2, 2) => ("u", "U component of wind", "m s-1"),
            (0, 2, 3) => ("v", "V component of wind", "m s-1"),
            (0, 2, 8) => ("w", "Vertical velocity", "Pa s-1"),
            (0, 3, 0) => ("sp", "Surface pressure", "Pa"),
            (0, 3, 5) => ("z", "Geopotential", "m2 s-2"),
            (0, 3, 6) => ("gh", "Geopotential height", "gpm"),
            (0, 4, 5) => ("msl", "Mean sea level pressure", "Pa"),
            (0, 6, 1) => ("ssrd", "Surface solar radiation downwards", "J m-2"),
            (0, 6, 2) => ("strd", "Surface thermal radiation downwards", "J m-2"),
            (2, 0, 0) => ("sst", "Sea surface temperature", "K"),
            _ => ($"d{discipline}_c{category}_n{number}",
                $"GRIB discipline {discipline}, category {category}, parameter {number}", "unknown"),
        };

    internal static (double[] Lat, double[] Lon) RegularCoordinates(int ni, int nj,
        double la1, double lo1, double la2, double lo2, double di, double dj, int scan)
    {
        if (ni is < 1 or > 10000 || nj is < 1 or > 10000 || (long)ni * nj > MaxPoints ||
            di <= 0 || dj <= 0)
            throw new InvalidDataException("GRIB: invalid regular lat/lon grid.");
        var dLon = (scan & 0x80) != 0 ? -di : di;
        var dLat = (scan & 0x40) != 0 ? dj : -dj;
        var lat = new double[nj];
        var lon = new double[ni];
        for (var j = 0; j < nj; j++)
            lat[j] = la1 + j * dLat;
        for (var i = 0; i < ni; i++)
            lon[i] = Grib1Reader.NormalizeLongitude(lo1 + i * dLon);
        return (lat, lon);
    }

    internal static string LevelUnits(int type) => type switch
    {
        100 => "Pa", // isobaric surface
        101 or 103 or 200 => "m",
        255 => "",
        _ => "",
    };

    private static byte[] Concat(byte[] first, byte[] second)
    {
        var result = new byte[first.Length + second.Length];
        first.CopyTo(result, 0);
        second.CopyTo(result, first.Length);
        return result;
    }

    /// <summary>Bit reader over the Section 7 payload (bits numbered from the MSB of each octet).</summary>
    private static uint ReadDescriptor(ReadOnlySpan<byte> bytes)
    {
        uint value = 0;
        foreach (var b in bytes)
            value = (value << 8) | b;
        return value;
    }

    internal sealed class BitReader(byte[] data, long startBit = 0, bool zeroPad = false)
    {
        private readonly bool _zeroPad = zeroPad;

        public uint Read(int bits)
        {
            if (bits is < 0 or > 32)
                throw new InvalidDataException("GRIB: invalid bit width.");
            if (bits == 0)
                return 0;
            uint value = 0;
            for (var i = 0; i < bits; i++)
            {
                var bitIndex = Position;
                if (bitIndex >= (long)data.Length * 8)
                {
                    // Legacy spectral-complex sections can end a few octets early; their missing
                    // trailing bits decode as zero once the message's end marker is consumed.
                    if (_zeroPad)
                        return value;
                    throw new InvalidDataException("GRIB: packed data ended early.");
                }
                value = (value << 1) | (uint)((data[bitIndex >> 3] >> (7 - (int)(bitIndex & 7))) & 1);
                Position++;
            }
            return value;
        }

        public long Position { get; private set; } = startBit;

        public void AlignToOctet() => Position = (Position + 7) & ~7L;
    }

    private static float[] SimplePacking(byte[] data, int count, int bits, double reference, double step)
    {
        if (count < 0 || (long)count * bits > (long)data.Length * 8)
            throw new InvalidDataException("GRIB: simple packing data too short.");
        var reader = new BitReader(data);
        var values = new float[count];
        for (var i = 0; i < count; i++)
            values[i] = (float)(reference + reader.Read(bits) * step);
        return values;
    }

    private static float[] ConstantField(int count, double value)
    {
        if (count < 0)
            throw new InvalidDataException("GRIB: invalid value count.");
        var values = new float[count];
        Array.Fill(values, (float)value);
        return values;
    }

    private static float[] IeeePacking(byte[] data, int count, int precision)
    {
        var width = precision == 2 ? 8 : 4;
        if (count < 0 || (long)count * width > data.Length)
            throw new InvalidDataException("GRIB: IEEE packing data too short.");
        var values = new float[count];
        for (var i = 0; i < count; i++)
            values[i] = precision == 2
                ? (float)BinaryPrimitives.ReadDoubleBigEndian(data.AsSpan(i * 8, 8))
                : BinaryPrimitives.ReadSingleBigEndian(data.AsSpan(i * 4, 4));
        return values;
    }

    /// <summary>Data representation template 5.2/5.3 / data template 7.2/7.3 (complex packing, optional spatial differencing).</summary>
    private static float[] ComplexPacking(byte[] data, int count, int refBits, double reference, double step,
        int groups, int widthBase, int widthBits, int lengthBase, int lengthIncrement, int lastLength,
        int scaledLengthBits, int missingMode, int spatialOrder, int extraOctets)
    {
        if (count < 0 || groups < 1 || groups > count || refBits > 32 || widthBits > 32 || scaledLengthBits > 32)
            throw new InvalidDataException("GRIB: invalid complex packing descriptor.");
        // Template 5.3 opens Section 7 with (order + 1) descriptors: the first one or two original scaled values,
        // then the overall minimum difference as a sign-magnitude integer (the differencing bias).
        var header = spatialOrder == 0 ? 0 : (spatialOrder + 1) * extraOctets;
        if (header > data.Length)
            throw new InvalidDataException("GRIB: truncated complex packing data.");
        uint first = 0, second = 0;
        double bias = 0;
        if (spatialOrder > 0)
        {
            first = ReadDescriptor(data.AsSpan(0, extraOctets));
            if (spatialOrder == 2)
                second = ReadDescriptor(data.AsSpan(extraOctets, extraOctets));
            bias = ReadSignedDescriptor(data.AsSpan(spatialOrder * extraOctets, extraOctets));
        }
        var reader = new BitReader(data, header * 8);
        var groupRefs = new uint[groups];
        for (var g = 0; g < groups; g++)
            groupRefs[g] = reader.Read(refBits);
        reader.AlignToOctet();

        var widths = new int[groups];
        for (var g = 0; g < groups; g++)
            widths[g] = widthBase + (int)reader.Read(widthBits);
        reader.AlignToOctet();

        var lengths = new int[groups];
        var total = 0L;
        for (var g = 0; g < groups; g++)
        {
            var scaled = (int)reader.Read(scaledLengthBits);
            lengths[g] = g == groups - 1 ? lastLength : lengthBase + scaled * lengthIncrement;
            total += lengths[g];
            if (lengths[g] < 0 || total > count)
                throw new InvalidDataException("GRIB: invalid group length.");
        }
        reader.AlignToOctet();
        if (lastLength < 0 || total != count)
            throw new InvalidDataException("GRIB: group lengths do not cover the field.");

        // First decode the reduced integers (or reduced spatial differences) from the groups.
        var reduced = new double[count];
        var allOnes = refBits == 32 ? uint.MaxValue : (1u << refBits) - 1;
        var allOnesButLast = allOnes - 1;
        var index = 0;
        for (var g = 0; g < groups; g++)
        {
            var width = widths[g];
            if (width > 32)
                throw new InvalidDataException("GRIB: group width out of range.");
            if (width == 0)
            {
                var missing = missingMode is 1 or 2 && groupRefs[g] >= allOnes ||
                              missingMode == 2 && groupRefs[g] == allOnesButLast;
                for (var k = 0; k < lengths[g]; k++)
                    reduced[index++] = missing ? double.NaN : groupRefs[g];
                continue;
            }
            var max = width == 32 ? uint.MaxValue : (1u << width) - 1;
            var secondary = max - 1;
            for (var k = 0; k < lengths[g]; k++)
            {
                var bits = reader.Read(width);
                reduced[index++] = missingMode is 1 or 2 && bits == max ||
                                   missingMode == 2 && bits == secondary
                    ? double.NaN : groupRefs[g] + bits;
            }
        }

        var values = new float[count];
        if (spatialOrder == 0)
        {
            for (var i = 0; i < count; i++)
                values[i] = double.IsNaN(reduced[i]) ? float.NaN : (float)(reference + reduced[i] * step);
        }
        else
        {
            // Missing points take no part in the recurrence: the seeds fill the first `order` non-missing
            // slots and each later non-missing point uses the nearest previous non-missing values.
            var seeds = new[] { (double)first, (double)second };
            var seedIndex = 0;
            var prev2 = 0.0;
            var prev1 = 0.0;
            var present = 0;
            for (var i = 0; i < count; i++)
            {
                if (double.IsNaN(reduced[i]))
                {
                    values[i] = float.NaN;
                    continue;
                }
                double current;
                if (seedIndex < spatialOrder)
                    current = seeds[seedIndex++];
                else if (spatialOrder == 1)
                    current = reduced[i] + prev1 + bias;
                else
                    current = reduced[i] + 2 * prev1 - prev2 + bias;
                prev2 = prev1;
                prev1 = current;
                present++;
                values[i] = (float)(reference + current * step);
            }
            if (present < spatialOrder)
                throw new InvalidDataException("GRIB: too few present points for spatial differencing.");
        }
        return values;
    }

    internal static int SignMagnitude16(ushort value) =>
        (value & 0x7fff) * ((value & 0x8000) != 0 ? -1 : 1);

    internal static double SignMagnitude32(uint value) =>
        (value & 0x7fff_ffff) * ((value & 0x8000_0000) != 0 ? -1.0 : 1.0);

    private static double ReadSignedDescriptor(ReadOnlySpan<byte> bytes)
    {
        var raw = ReadDescriptor(bytes);
        var signBit = 1ul << (bytes.Length * 8 - 1);
        return (raw & signBit) != 0 ? -(double)(raw & ~signBit) : raw;
    }

    private static int CountBitmapBits(byte[] bitmap, int total)
    {
        var count = 0;
        for (var i = 0; i < total; i++)
            if ((bitmap[i >> 3] & (0x80 >> (i & 7))) != 0)
                count++;
        return count;
    }

    /// <summary>Expands packed values (optionally bitmapped) onto the grid scan layout, including reduced rows.</summary>
    internal static float[] ExpandGrid(float[] values, GribGrid grid, byte[]? bitmap)
    {
        if (grid.RowWidths is null)
            return ApplyBitmap(values, grid.Ni, grid.Nj, bitmap);
        var rows = grid.RowWidths;
        var totalData = rows.Sum();
        var bitmapBits = bitmap is null ? totalData : bitmap.Length * 8;
        if (bitmapBits < totalData)
            throw new InvalidDataException("GRIB: bitmap too short for reduced grid.");
        var gridValues = new float[grid.Ni * grid.Nj];
        Array.Fill(gridValues, float.NaN);
        var source = 0;
        var offset = 0;
        for (var j = 0; j < rows.Length; j++)
        {
            for (var i = 0; i < rows[j]; i++)
            {
                var index = offset + i;
                var bit = bitmap is null || (bitmap[index >> 3] & (0x80 >> (index & 7))) != 0;
                if (!bit)
                    continue;
                if (source >= values.Length)
                    throw new InvalidDataException("GRIB: bitmap has more present points than values.");
                gridValues[j * grid.Ni + i] = values[source++];
            }
            offset += rows[j];
        }
        if (source != values.Length)
            throw new InvalidDataException("GRIB: bitmap has fewer present points than values.");
        return gridValues;
    }

    /// <summary>Expands the bitmap-present values onto the full grid, putting NaN where the bitmap is 0.</summary>
    internal static float[] ApplyBitmap(float[] values, int ni, int nj, byte[]? bitmap)
    {
        var total = checked(ni * nj);
        if (bitmap is null)
        {
            if (values.Length != total)
                throw new InvalidDataException($"GRIB: value count does not match the grid ({values.Length} vs {total}).");
            return values;
        }
        var bits = bitmap.Length * 8;
        if (bits < total)
            throw new InvalidDataException("GRIB: bitmap too short.");
        var grid = new float[total];
        var source = 0;
        for (var i = 0; i < total; i++)
        {
            if ((bitmap[i >> 3] & (0x80 >> (i & 7))) != 0)
            {
                if (source >= values.Length)
                    throw new InvalidDataException("GRIB: bitmap has more present points than values.");
                grid[i] = values[source++];
            }
            else
                grid[i] = float.NaN;
        }
        if (source != values.Length)
            throw new InvalidDataException("GRIB: bitmap has fewer present points than values.");
        return grid;
    }
}
