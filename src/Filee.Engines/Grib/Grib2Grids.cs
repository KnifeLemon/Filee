// Grid geometry for GRIB2 definition templates (WMO Code Table 3.1).
// Coordinates are produced in grid scan order; reduced grids use a padded (Ni x Nj) 2D array
// with NaN in unused slots, matching CF's auxiliary 2D latitude/longitude convention.

using System.Buffers.Binary;

namespace Filee.Engines.Grib;

internal sealed record GribGrid(
    int Ni, int Nj, double[] Latitudes, double[] Longitudes, int ScanMode,
    bool CoordinatesAre2D, string GridMappingName = "", List<NetCdfAttribute>? ProjectionAttributes = null,
    int[]? RowWidths = null);

internal static class Grib2Grids
{
    private const int MaxPoints = 10_000_000;

    public static GribGrid Parse(int template, ReadOnlySpan<byte> t, int optOctets, int optInterpretation,
        int numberOfDataPoints)
    {
        return template switch
        {
            0 => optOctets > 0 ? ReducedLatLon(t, optOctets, numberOfDataPoints) : RegularLatLon(t),
            1 => RotatedLatLon(t),
            40 => Gaussian(t, optOctets, numberOfDataPoints),
            30 => LambertConformal(t),
            20 => PolarStereographic(t),
            10 => Mercator(t),
            12 => TransverseMercator(t),
            140 => LambertAzimuthal(t),
            _ => throw new InvalidDataException(
                $"GRIB: grid template 3.{template} is not supported as a spatial grid."),
        };
    }

    private static uint U32(ReadOnlySpan<byte> t, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(t.Slice(offset, 4));

    private static double SignedMicro(ReadOnlySpan<byte> t, int offset)
    {
        var raw = BinaryPrimitives.ReadUInt32BigEndian(t.Slice(offset, 4));
        return (raw & 0x8000_0000) != 0 ? -(raw & 0x7fff_ffff) / 1e6 : raw / 1e6;
    }

    private static double UnsignedMicro(ReadOnlySpan<byte> t, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(t.Slice(offset, 4)) / 1e6;

    private static double MilliToMetres(ReadOnlySpan<byte> t, int offset) =>
        BinaryPrimitives.ReadUInt32BigEndian(t.Slice(offset, 4)) / 1000.0;

    private static double EarthRadius(int shape, ReadOnlySpan<byte> t, out double inverseFlattening)
    {
        inverseFlattening = 0;
        if (shape == 0 && t.Length >= 7)
        {
            var major = Math.Pow(10, unchecked((sbyte)t[1])) * BinaryPrimitives.ReadUInt32BigEndian(t.Slice(2, 4));
            var minor = Math.Pow(10, unchecked((sbyte)t[5])) * BinaryPrimitives.ReadUInt32BigEndian(t.Slice(6, 4));
            if (major > 0 && minor > 0)
            {
                inverseFlattening = major / (major - minor);
                return major;
            }
        }
        return 6_367_470.0; // IAU 1965 mean radius (spherical Earth)
    }

    private static int[]? OptionalRowWidths(ReadOnlySpan<byte> t, int fixedLength, int octets, int rows)
    {
        if (octets is < 1 or > 4)
            throw new InvalidDataException("GRIB: invalid optional point-list octet count.");
        var list = t.Slice(fixedLength);
        if (list.Length != rows * octets)
            throw new InvalidDataException("GRIB: invalid optional point list length.");
        var result = new int[rows];
        for (var j = 0; j < rows; j++)
        {
            var value = 0;
            for (var k = 0; k < octets; k++)
                value = (value << 8) | list[j * octets + k];
            result[j] = value;
        }
        return result;
    }

    private static (double[] Lat, double[] Lon, int MaxNi) BuildReduced(double[] lat, double[] lonStart,
        double dLon, int[] rows, int scan)
    {
        var maxNi = rows.Max();
        if (maxNi < 1 || (long)lat.Length * maxNi > MaxPoints)
            throw new InvalidDataException("GRIB: reduced grid too large.");
        var lat2D = new double[lat.Length * maxNi];
        var lon2D = new double[lat.Length * maxNi];
        for (var j = 0; j < lat.Length; j++)
        {
            var start = lonStart[j];
            for (var i = 0; i < maxNi; i++)
            {
                lon2D[j * maxNi + i] = i < rows[j] ? Grib1Reader.NormalizeLongitude(start + i * dLon) : double.NaN;
                lat2D[j * maxNi + i] = i < rows[j] ? lat[j] : double.NaN;
            }
        }
        return (lat2D, lon2D, maxNi);
    }

    private static GribGrid RegularLatLon(ReadOnlySpan<byte> t)
    {
        if (t.Length < 58)
            throw new InvalidDataException("GRIB: truncated lat/lon grid template.");
        if (U32(t, 16) is < 1 or > 10000 || U32(t, 20) is < 1 or > 10000)
            throw new InvalidDataException("GRIB: invalid lat/lon grid dimensions.");
        var ni = (int)U32(t, 16);
        var nj = (int)U32(t, 20);
        var la1 = SignedMicro(t, 32);
        var lo1 = SignedMicro(t, 36);
        var di = UnsignedMicro(t, 49);
        var dj = UnsignedMicro(t, 53);
        var scan = t[57];
        var (lat, lon) = Grib2Reader.RegularCoordinates(ni, nj, la1, lo1, 0, 0, di, dj, scan);
        return new GribGrid(ni, nj, lat, lon, scan, false);
    }

    private static GribGrid ReducedLatLon(ReadOnlySpan<byte> t, int optOctets, int numberOfDataPoints)
    {
        if (t.Length < 58)
            throw new InvalidDataException("GRIB: truncated lat/lon grid template.");
        if (U32(t, 20) is < 1 or > 10000)
            throw new InvalidDataException("GRIB: invalid reduced lat/lon row count.");
        var nj = (int)U32(t, 20);
        var rows = OptionalRowWidths(t, 58, optOctets, nj)!;
        if (rows.Sum() != numberOfDataPoints)
            throw new InvalidDataException("GRIB: reduced lat/lon row lengths do not sum to the data point count.");
        var la1 = SignedMicro(t, 32);
        var lo1 = SignedMicro(t, 36);
        var la2 = SignedMicro(t, 41);
        var lo2 = SignedMicro(t, 45);
        var di = UnsignedMicro(t, 49);
        var scan = t[57];
        if (di <= 0)
            throw new InvalidDataException("GRIB: invalid reduced lat/lon increment.");
        var dLon = (scan & 0x80) != 0 ? -di : di;
        var dLat = (scan & 0x40) != 0 ? Math.Abs(la2 - la1) / Math.Max(1, nj - 1) :
            -Math.Abs(la2 - la1) / Math.Max(1, nj - 1);
        var lat = new double[nj];
        var lonStart = new double[nj];
        for (var j = 0; j < nj; j++)
        {
            lat[j] = la1 + j * dLat;
            lonStart[j] = lo1; // each row starts at Lo1 on a reduced grid
        }
        var (lat2D, lon2D, ni) = BuildReduced(lat, lonStart, dLon, rows, scan);
        return new GribGrid(ni, nj, lat2D, lon2D, scan, true, RowWidths: rows);
    }

    private static GribGrid Gaussian(ReadOnlySpan<byte> t, int optOctets, int numberOfDataPoints)
    {
        if (t.Length < 58)
            throw new InvalidDataException("GRIB: truncated Gaussian grid template.");
        var rawNi = U32(t, 16);
        if (U32(t, 20) is < 1 or > 10000 || U32(t, 53) is < 1 or > 4000)
            throw new InvalidDataException("GRIB: invalid Gaussian grid dimensions.");
        var nj = (int)U32(t, 20);
        var n = (int)U32(t, 53);
        var lo1 = UnsignedMicro(t, 36) / 1e6;
        var scan = t[57];
        if (n is < 1 or > 4000 || nj is < 1 || nj > 2 * n)
            throw new InvalidDataException("GRIB: invalid Gaussian grid.");
        var lat = new double[nj];
        for (var j = 0; j < nj; j++)
            lat[j] = Grib1Reader.GaussianLatitude(n, j);
        var la1 = SignedMicro(t, 32) / 1e6;
        if ((scan & 0x40) == 0)
        {
            // scan -j: La1 is northernmost; otherwise southernmost.
            if (Math.Abs(lat[0] - la1) > 0.01)
                Array.Reverse(lat);
        }
        else if (Math.Abs(lat[^1] - la1) > 0.01)
            Array.Reverse(lat);

        if (optOctets > 0)
        {
            var rows = OptionalRowWidths(t, 58, optOctets, nj)!;
            if (rows.Sum() != numberOfDataPoints)
                throw new InvalidDataException("GRIB: reduced Gaussian PL list does not match the point count.");
            var dLon = (scan & 0x80) != 0 ? -1.0 : 1.0;
            var lonStart = new double[nj];
            for (var j = 0; j < nj; j++)
                lonStart[j] = lo1;
            var (lat2D, lon2D, ni) = BuildReduced(lat, lonStart, dLon, rows, scan);
            return new GribGrid(ni, nj, lat2D, lon2D, scan, true, RowWidths: rows);
        }
        var niRegular = rawNi is >= 1 and <= 10000 ? (int)rawNi :
            throw new InvalidDataException("GRIB: invalid regular Gaussian Ni.");
        var di = UnsignedMicro(t, 49);
        if (di <= 0)
            throw new InvalidDataException("GRIB: invalid Gaussian longitude increment.");
        var (_, lon) = Grib2Reader.RegularCoordinates(niRegular, 1, lat[0], lo1, lat[0], lo1, di, di, scan);
        return new GribGrid(niRegular, nj, lat, lon, scan, false);
    }

    private static GribGrid RotatedLatLon(ReadOnlySpan<byte> t)
    {
        if (t.Length < 70)
            throw new InvalidDataException("GRIB: truncated rotated lat/lon grid template.");
        // Template 3.1's corners are already expressed in the rotated frame.
        var baseGrid = RegularLatLon(t);
        var southPoleLat = SignedMicro(t, 58) / 1e6;
        var southPoleLon = SignedMicro(t, 62) / 1e6;
        var angle = BinaryPrimitives.ReadSingleBigEndian(t.Slice(66, 4));
        return baseGrid with
        {
            GridMappingName = "rotated_latitude_longitude",
            ProjectionAttributes =
            [
                new("grid_mapping_name", NetCdf3Writer.NcChar, Text: "rotated_latitude_longitude"),
                new("grid_north_pole_latitude", NetCdf3Writer.NcDouble, Number64: -southPoleLat),
                new("grid_north_pole_longitude", NetCdf3Writer.NcDouble,
                    Number64: Grib1Reader.NormalizeLongitude(southPoleLon + 180.0)),
                new("north_pole_grid_longitude", NetCdf3Writer.NcDouble, Number64: angle),
            ],
        };
    }

    private static GribGrid LambertConformal(ReadOnlySpan<byte> t) =>
        throw new InvalidDataException("GRIB: Lambert conformal grid is not implemented yet.");

    private static GribGrid PolarStereographic(ReadOnlySpan<byte> t) =>
        throw new InvalidDataException("GRIB: polar stereographic grid is not implemented yet.");

    private static GribGrid Mercator(ReadOnlySpan<byte> t) =>
        throw new InvalidDataException("GRIB: Mercator grid is not implemented yet.");

    private static GribGrid TransverseMercator(ReadOnlySpan<byte> t) =>
        throw new InvalidDataException("GRIB: transverse Mercator grid is not implemented yet.");

    private static GribGrid LambertAzimuthal(ReadOnlySpan<byte> t) =>
        throw new InvalidDataException("GRIB: Lambert azimuthal grid is not implemented yet.");
}
