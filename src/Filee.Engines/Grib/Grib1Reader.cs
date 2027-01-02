// Reads WMO GRIB edition 1 messages (the classic ERA5 CDS download format) into plain float grids.
//
// Handles Section 1 (product definition), Section 2 (regular or Gaussian lat/lon grid),
// Section 3 (bit-map), Section 4 (simple binary packing with IBM float reference value) and
// Section 5 (7777). Spectral, complex and second-order packings are refused with a clear reason.

using System.Buffers.Binary;

namespace Filee.Engines.Grib;

internal static class Grib1Reader
{
    private const int MaxPoints = 10_000_000;
    private const int MaxMessages = 512;

    public static List<GribField> Read(byte[] data)
    {
        if (data.Length < 16)
            throw new InvalidDataException("GRIB1: file too short.");
        var fields = new List<GribField>();
        var pos = 0;
        while (pos + 12 <= data.Length)
        {
            // Some producers pad between GRIB1 messages with zero octets.
            while (pos < data.Length && data[pos] == 0)
                pos++;
            if (pos + 12 > data.Length)
                break;
            if (System.Text.Encoding.ASCII.GetString(data, pos, 4) != "GRIB" || data[pos + 7] != 1)
                throw new InvalidDataException("GRIB1: message marker is missing.");
            var totalLength = (data[pos + 4] << 16) | (data[pos + 5] << 8) | data[pos + 6];
            if (totalLength < 16 || totalLength > data.Length - pos)
                throw new InvalidDataException("GRIB1: invalid message length.");
            var end = pos + totalLength;
            if (end - pos < 12 || System.Text.Encoding.ASCII.GetString(data, end - 4, 4) != "7777")
                throw new InvalidDataException("GRIB1: end marker is missing.");

            var cursor = pos + 8;
            ReadOnlySpan<byte> pds = default;
            ReadOnlySpan<byte> gds = default;
            ReadOnlySpan<byte> bms = default;
            ReadOnlySpan<byte> bds = default;
            var section = 0;
            while (cursor + 4 <= end - 4)
            {
                var length = (data[cursor] << 16) | (data[cursor + 1] << 8) | data[cursor + 2];
                if (length < 4 || cursor + length > end - 4)
                    throw new InvalidDataException("GRIB1: invalid section length.");
                var s = data.AsSpan(cursor, length);
                switch (section++)
                {
                    case 0:
                        if (s[3] != 0x80 || s.Length < 28)
                            throw new InvalidDataException("GRIB1: invalid product definition section.");
                        pds = s;
                        break;
                    case 1 when (pds[7] & 0x80) != 0:
                        gds = s;
                        break;
                    case 1:
                    case 2 when (pds[7] & 0x40) != 0:
                        bms = s;
                        break;
                    default:
                        bds = s;
                        break;
                }
                cursor += length;
            }
            if (pds.Length == 0 || bds.Length < 11)
                throw new InvalidDataException("GRIB1: incomplete message (product or binary data section missing).");
            if ((pds[7] & 0x80) != 0 && gds.Length < 28)
                throw new InvalidDataException("GRIB1: truncated grid description section.");
            if ((pds[7] & 0x40) != 0 && (bms.Length < 7 || U16(bms, 5) != 0))
                throw new InvalidDataException("GRIB1: unsupported or truncated bit-map section.");

            var centre = pds[4];
            var table = pds[6];
            var flags = pds[7];
            var parameterCode = pds[8];
            var levelType = pds[9];
            var level = U16(pds, 11);
            var yearOfCentury = pds[12];
            var month = pds[13];
            var day = pds[14];
            var hour = pds[15];
            var minute = pds[16];
            var unitOfTime = pds[17];
            var p1 = pds[18];
            var timeRange = pds[20];
            var century = pds[24];
            var decimalScale = Grib2Reader.SignMagnitude16(U16(pds, 27));
            // WMO: century 21 is 2001-2100, so year = (century - 1) * 100 + yearOfCentury.
            var year = (century - 1) * 100 + yearOfCentury;
            if (year is < 1900 or > 2200 || month is < 1 or > 12 || day is < 1 or > 31 || hour > 23 || minute > 59)
                throw new InvalidDataException("GRIB1: invalid reference time.");
            var referenceTime = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Utc);
            var (hours, minutes) = ForecastOffset(unitOfTime, p1, timeRange);
            var (name, longName, units, discipline, category, number) = Parameter(table, parameterCode, levelType, level);

            if (gds.Length == 0)
                throw new InvalidDataException("GRIB1: a grid description section is required.");
            var rep = gds[5];
            var rawNi = U16(gds, 7);
            var rawNj = U16(gds, 9);
            var resolutionFlags = gds[16];
            var scan = gds[27];
            var la1 = Signed24(gds.Slice(10, 3)) / 1000.0;
            var lo1 = Signed24(gds.Slice(13, 3)) / 1000.0;
            var la2 = Signed24(gds.Slice(17, 3)) / 1000.0;
            var lo2 = Signed24(gds.Slice(20, 3)) / 1000.0;
            if ((resolutionFlags & 0x80) == 0)
                throw new InvalidDataException("GRIB1: direction increments are not given.");
            double[] latitudes, longitudes;
            int ni, nj;
            var coordinatesAre2D = false;
            if (rep == 0)
            {
                var di = U16(gds, 24) / 1000.0;
                var dj = U16(gds, 26) / 1000.0;
                ni = rawNi;
                nj = rawNj;
                (latitudes, longitudes) = Grib2Reader.RegularCoordinates(ni, nj, la1, lo1, la2, lo2, di, dj, scan);
            }
            else if (rep == 4)
            {
                var n = U16(gds, 26);
                var pointsPerRow = RowLengths(gds, rawNi, rawNj);
                (latitudes, longitudes, ni) = GaussianCoordinates(n, rawNi, rawNj, la1, la2, lo1, pointsPerRow);
                nj = rawNj;
                coordinatesAre2D = pointsPerRow is not null;
            }
            else
                throw new InvalidDataException($"GRIB1: grid representation {rep} is not supported (need 0 or 4).");

            var dataFlag = bds[3];
            if ((dataFlag & 0x80) != 0)
                throw new InvalidDataException("GRIB1: spectral coefficients are not supported.");
            if ((dataFlag & 0x40) != 0)
                throw new InvalidDataException("GRIB1: complex and second-order packing are not supported.");
            var binaryScale = Grib2Reader.SignMagnitude16(U16(bds, 5));
            var reference = IbmFloat(BinaryPrimitives.ReadUInt32BigEndian(bds.Slice(6, 4)));
            var bitsPerValue = bds[10];
            if (bitsPerValue > 32)
                throw new InvalidDataException("GRIB1: invalid bits-per-value.");
            var divisor = Math.Pow(10, decimalScale);
            var step = Math.Pow(2, binaryScale) / divisor;
            reference /= divisor;

            var bitmap = bms.Length > 0 ? bms.Slice(6).ToArray() : null;
            var total = checked(ni * nj);
            if (total is < 1 or > MaxPoints)
                throw new InvalidDataException("GRIB1: grid too large.");
            var present = bitmap is null ? total : CountBits(bitmap, total);
            var packed = bds.Slice(11);
            if ((long)present * bitsPerValue > (long)packed.Length * 8)
                throw new InvalidDataException("GRIB1: binary data section too short.");
            var reader = new Grib2Reader.BitReader(packed.ToArray());
            var values = new float[present];
            for (var i = 0; i < present; i++)
                values[i] = (float)(reference + reader.Read(bitsPerValue) * step);
            var grid = Grib2Reader.ApplyBitmap(values, ni, nj, bitmap);

            fields.Add(new GribField
            {
                Edition = 1,
                Discipline = discipline,
                Centre = centre,
                Parameter = name,
                LongName = longName,
                Units = units,
                ParameterCategory = category,
                ParameterNumber = number,
                LevelType = levelType,
                Level = level,
                LevelUnits = Grib2Reader.LevelUnits(levelType),
                ReferenceTime = referenceTime,
                ForecastHours = hours,
                ForecastMinutes = minutes,
                Ni = ni,
                Nj = nj,
                Latitude = latitudes,
                Longitude = longitudes,
                CoordinatesAre2D = coordinatesAre2D,
                NorthToSouth = (scan & 0x40) == 0,
                ScanningMode = scan,
                Values = grid,
            });
            if (fields.Count > MaxMessages)
                throw new InvalidDataException("GRIB1: too many messages.");
            pos = end;
        }
        if (fields.Count == 0)
            throw new InvalidDataException("GRIB1: no messages found.");
        return fields;
    }

    private static ushort U16(ReadOnlySpan<byte> s, int octet) =>
        BinaryPrimitives.ReadUInt16BigEndian(s.Slice(octet - 1, 2));

    /// <summary>IBM System/360 hexadecimal float: sign, 7-bit excess-64 base-16 exponent, 24-bit fraction.</summary>
    internal static double IbmFloat(uint bits)
    {
        if (bits == 0)
            return 0;
        var exponent = (int)((bits >> 24) & 0x7f) - 64;
        var fraction = (bits & 0x00ff_ffff) / (double)0x0100_0000;
        var value = fraction * Math.Pow(16, exponent);
        return (bits & 0x8000_0000) != 0 ? -value : value;
    }

    private static double Signed24(ReadOnlySpan<byte> bytes)
    {
        var value = (bytes[0] & 0x7f) << 16 | bytes[1] << 8 | bytes[2];
        return (bytes[0] & 0x80) != 0 ? -value : value;
    }

    private static (int Hours, int Minutes) ForecastOffset(int unit, int p1, int timeRange) => unit switch
    {
        0 => (p1 / 60, p1 % 60),
        1 => (p1, 0),
        2 => (p1 * 24, 0),
        10 => (p1 * 3, 0),
        11 => (p1 * 6, 0),
        12 => (p1 * 12, 0),
        13 => (0, p1 / 60),
        _ => throw new InvalidDataException($"GRIB1: unsupported unit of time range {unit}."),
    };

    private static (string Name, string LongName, string Units, int Discipline, int Category, int Number)
        Parameter(int table, int code, int levelType, int level)
    {
        if (table >= 128)
            return Centre98Parameter(code);
        return (code, levelType) switch
        {
            (1, _) => ("sp", "Surface pressure", "Pa", 0, 3, 0),
            (2, _) => ("msl", "Mean sea level pressure", "Pa", 0, 4, 5),
            (6, _) => ("z", "Geopotential", "m2 s-2", 0, 3, 5),
            (7, _) => ("gh", "Geopotential height", "gpm", 0, 3, 6),
            (11, 105) => ("2t", "2 metre temperature", "K", 0, 0, 0),
            (11, _) => ("t", "Temperature", "K", 0, 0, 0),
            (33, 105) => ("10u", "10 metre U component of wind", "m s-1", 0, 2, 2),
            (33, _) => ("u", "U component of wind", "m s-1", 0, 2, 2),
            (34, 105) => ("10v", "10 metre V component of wind", "m s-1", 0, 2, 3),
            (34, _) => ("v", "V component of wind", "m s-1", 0, 2, 3),
            (51, _) => ("q", "Specific humidity", "kg kg-1", 0, 1, 3),
            (52, _) => ("r", "Relative humidity", "%", 0, 1, 1),
            _ => ($"p{code}", $"GRIB1 parameter {code}", "unknown", 0, 255, code),
        };
    }

    private static (string Name, string LongName, string Units, int Discipline, int Category, int Number)
        Centre98Parameter(int code) => code switch
        {
            129 => ("z", "Geopotential", "m2 s-2", 0, 3, 5),
            130 => ("t", "Temperature", "K", 0, 0, 0),
            131 => ("u", "U component of wind", "m s-1", 0, 2, 2),
            132 => ("v", "V component of wind", "m s-1", 0, 2, 3),
            133 => ("q", "Specific humidity", "kg kg-1", 0, 1, 3),
            134 => ("sp", "Surface pressure", "Pa", 0, 3, 0),
            135 => ("w", "Vertical velocity", "Pa s-1", 0, 2, 8),
            136 => ("tcw", "Total column water", "kg m-2", 0, 1, 3),
            137 => ("tcwv", "Total column vertically-integrated water vapour", "kg m-2", 0, 1, 3),
            138 => ("vo", "Vorticity (relative)", "s-1", 0, 2, 8),
            139 => ("stl1", "Soil temperature level 1", "K", 0, 2, 0),
            141 => ("sd", "Snow depth", "m of water equivalent", 0, 1, 11),
            142 => ("lsp", "Large-scale precipitation", "m", 0, 1, 8),
            143 => ("cp", "Convective precipitation", "m", 0, 1, 8),
            146 => ("sshf", "Surface sensible heat net flux", "J m-2", 0, 6, 0),
            147 => ("slhf", "Surface latent heat net flux", "J m-2", 0, 6, 0),
            151 => ("msl", "Mean sea level pressure", "Pa", 0, 4, 5),
            152 => ("lnsp", "Logarithm of surface pressure", "1", 0, 3, 0),
            155 => ("d", "Divergence", "s-1", 0, 2, 8),
            156 => ("gh", "Geopotential height", "gpm", 0, 3, 6),
            157 => ("r", "Relative humidity", "%", 0, 1, 1),
            164 => ("tcc", "Total cloud cover", "%", 0, 1, 0),
            165 => ("10u", "10 metre U component of wind", "m s-1", 0, 2, 2),
            166 => ("10v", "10 metre V component of wind", "m s-1", 0, 2, 3),
            167 => ("2t", "2 metre temperature", "K", 0, 0, 0),
            168 => ("2d", "2 metre dewpoint temperature", "K", 0, 0, 6),
            172 => ("lsm", "Land-sea mask", "0-1", 2, 0, 0),
            _ => ($"p{code}", $"GRIB1 parameter {code}", "unknown", 0, 255, code),
        };

    private static int CountBits(byte[] bitmap, int total)
    {
        var count = 0;
        for (var i = 0; i < total; i++)
            if ((bitmap[i >> 3] & (0x80 >> (i & 7))) != 0)
                count++;
        return count;
    }

    /// <summary>Gaussian latitudes (roots of Legendre polynomial P_2N) and longitudes for each row.</summary>
    private static (double[] Latitudes, double[] Longitudes, int MaxNi)
        GaussianCoordinates(int n, int ni, int nj, double la1, double la2, double lo1, int[]? pointsPerRow)
    {
        if (n is < 1 or > 4000 || nj is < 1 || nj > 2 * n)
            throw new InvalidDataException("GRIB1: invalid Gaussian grid.");
        if (pointsPerRow is not null && pointsPerRow.Length != nj)
            throw new InvalidDataException("GRIB1: invalid points-per-row list.");
        var rows = pointsPerRow ?? Enumerable.Repeat(ni, nj).ToArray();
        var maxNi = rows.Max();
        if (maxNi < 1 || (long)nj * maxNi > MaxPoints)
            throw new InvalidDataException("GRIB1: Gaussian grid too large.");
        var lat = new double[nj];
        for (var j = 0; j < nj; j++)
            lat[j] = GaussianLatitude(n, j); // northernmost row first
        if (Math.Abs(lat[0] - la1) > 0.01 || Math.Abs(lat[^1] - la2) > 0.01)
            throw new InvalidDataException("GRIB1: Gaussian latitudes do not match the grid description.");

        var lat2D = new double[nj * maxNi];
        var lon2D = new double[nj * maxNi];
        for (var j = 0; j < nj; j++)
        {
            var rowCount = rows[j];
            var step = 360.0 / rowCount;
            for (var i = 0; i < maxNi; i++)
            {
                lon2D[j * maxNi + i] = i < rowCount ? NormalizeLongitude(lo1 + i * step) : double.NaN;
                lat2D[j * maxNi + i] = i < rowCount ? lat[j] : double.NaN;
            }
        }
        return (lat2D, lon2D, maxNi);
    }

    /// <summary>Latitude in degrees of Gaussian parallel `index` (0 = northernmost) for N half-parallels.</summary>
    internal static double GaussianLatitude(int n, int index) =>
        Math.Asin(GaussianRoot(2 * n, index)) * 180.0 / Math.PI;

    /// <summary>Find the `index`-th positive root of P_degree by Newton iteration.</summary>
    internal static double GaussianRoot(int degree, int index)
    {
        var z = Math.Cos(Math.PI * (index + 0.75) / (degree + 0.5));
        for (var iter = 0; iter < 100; iter++)
        {
            var p0 = 1.0;
            var p1 = z;
            for (var k = 2; k <= degree; k++)
            {
                var p2 = ((2 * k - 1) * z * p1 - (k - 1) * p0) / k;
                p0 = p1;
                p1 = p2;
            }
            var derivative = degree * (z * p1 - p0) / (z * z - 1);
            var delta = p1 / derivative;
            z -= delta;
            if (Math.Abs(delta) < 1e-14)
                break;
        }
        return z;
    }

    internal static double NormalizeLongitude(double lon)
    {
        lon %= 360.0;
        return lon < 0 ? lon + 360.0 : lon;
    }

    private static int[]? RowLengths(ReadOnlySpan<byte> gds, int rawNi, int rawNj)
    {
        // GRIB1 quasi-regular Gaussian: PV (octet 5) points to the PL list at that 1-based octet in Section 2.
        var pv = gds[4];
        if (pv == 255)
            return null;
        if (pv < 6 || pv + 2 * rawNj > gds.Length || rawNi != 0xffff)
            throw new InvalidDataException("GRIB1: invalid points-per-row location.");
        var rows = new int[rawNj];
        for (var j = 0; j < rawNj; j++)
            rows[j] = BinaryPrimitives.ReadUInt16BigEndian(gds.Slice(pv - 1 + 2 * j, 2));
        return rows;
    }
}
