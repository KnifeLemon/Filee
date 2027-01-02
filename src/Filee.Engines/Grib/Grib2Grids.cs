// Grid geometry for GRIB2 definition templates (WMO Code Table 3.1).
// Coordinates are produced in grid scan order; reduced grids use a padded (Ni x Nj) 2D array
// with NaN in unused slots, matching CF's auxiliary 2D latitude/longitude convention.

using System.Buffers.Binary;
using System.Numerics;

namespace Filee.Engines.Grib;

internal sealed record GribGrid(
    int Ni, int Nj, double[] Latitudes, double[] Longitudes, int ScanMode,
    bool CoordinatesAre2D, string GridMappingName = "", List<NetCdfAttribute>? ProjectionAttributes = null,
    int[]? RowWidths = null, bool PointGrid = false);

internal static class Grib2Grids
{
    private const int MaxPoints = 10_000_000;

    public static GribGrid Parse(int template, ReadOnlySpan<byte> t, int optOctets, int optInterpretation,
        int numberOfDataPoints, string? inputPath = null)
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
            150 => Healpix(t, numberOfDataPoints),
            101 => IconUnstructured(t, numberOfDataPoints, inputPath),
            50 => Spectral(t, numberOfDataPoints),
            63 => Bifourier(t, numberOfDataPoints),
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

    private static (double Major, double Minor, bool Oblate) EarthAxes(ReadOnlySpan<byte> t)
    {
        var shape = t[0];
        if (shape == 0)
            return (6_367_470.0, 6_367_470.0, false);
        if (shape == 6)
            return (6_371_229.0, 6_371_229.0, false);
        if (shape == 8)
            return (6_371_200.0, 6_371_200.0, false);
        if (shape == 1 && t.Length >= 7)
        {
            var r = Math.Pow(10, unchecked((sbyte)t[1])) * BinaryPrimitives.ReadUInt32BigEndian(t.Slice(2, 4));
            if (r > 0)
                return (r, r, false);
        }
        if (shape == 2)
            return (6_378_160.0, 6_356_775.0, true); // IAU 1965
        if (shape is 4 or 5)
            return (6_378_137.0, 6_356_752.314, true); // GRS80 / WGS84
        if (shape == 9)
            return (6_377_563.396, 6_356_256.909, true); // Airy 1830
        if ((shape == 3 || shape == 7) && t.Length >= 15)
        {
            var major = Math.Pow(10, unchecked((sbyte)t[5])) * BinaryPrimitives.ReadUInt32BigEndian(t.Slice(6, 4));
            var minor = Math.Pow(10, unchecked((sbyte)t[9])) * BinaryPrimitives.ReadUInt32BigEndian(t.Slice(10, 4));
            if (major > 0 && minor > 0)
                return (major, minor, true);
        }
        return (6_367_470.0, 6_367_470.0, false);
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

    private const double DegToRad = Math.PI / 180.0;
    private const double RadToDeg = 180.0 / Math.PI;
    private const double QuarterPi = Math.PI / 4.0;
    private const double HalfPi = Math.PI / 2.0;

    private static GribGrid LambertConformal(ReadOnlySpan<byte> t)
    {
        if (t.Length < 67)
            throw new InvalidDataException("GRIB: truncated Lambert conformal grid template.");
        if (U32(t, 16) is < 1 or > 10000 || U32(t, 20) is < 1 or > 10000)
            throw new InvalidDataException("GRIB: invalid Lambert conformal dimensions.");
        var ni = (int)U32(t, 16);
        var nj = (int)U32(t, 20);
        if ((long)ni * nj > MaxPoints)
            throw new InvalidDataException("GRIB: Lambert conformal grid too large.");
        var la1 = SignedMicro(t, 24) / 1e6;
        var lo1 = UnsignedMicro(t, 28) / 1e6;
        var laD = SignedMicro(t, 33) / 1e6;
        var loV = UnsignedMicro(t, 37) / 1e6;
        var dx = MilliToMetres(t, 41);
        var dy = MilliToMetres(t, 45);
        var scan = t[50];
        var latin1 = SignedMicro(t, 51) / 1e6;
        var latin2 = SignedMicro(t, 55) / 1e6;
        if (dx <= 0 || dy <= 0)
            throw new InvalidDataException("GRIB: invalid Lambert conformal grid lengths.");
        var (major, minor, oblate) = EarthAxes(t);
        var phi1 = latin1 * DegToRad;
        var phi2 = latin2 * DegToRad;
        var phi0 = laD * DegToRad;
        var lambda0 = loV * DegToRad;
        var eccentricity = oblate ? Math.Sqrt(1 - (minor / major) * (minor / major)) : 0;

        double n, f, rho0;
        if (!oblate)
        {
            n = Math.Abs(phi1 - phi2) < 1e-9 ? Math.Sin(phi1)
                : Math.Log(Math.Cos(phi1) / Math.Cos(phi2)) /
                  Math.Log(Math.Tan(QuarterPi + phi2 / 2) / Math.Tan(QuarterPi + phi1 / 2));
            f = Math.Cos(phi1) * Math.Pow(Math.Tan(QuarterPi + phi1 / 2), n) / n;
            rho0 = f * Math.Pow(Math.Tan(QuarterPi + phi0 / 2), -n);
        }
        else
        {
            var ms1 = ComputeM(eccentricity, Math.Sin(phi1), Math.Cos(phi1));
            var ts1 = ComputeT(eccentricity, phi1, Math.Sin(phi1));
            var ms2 = ComputeM(eccentricity, Math.Sin(phi2), Math.Cos(phi2));
            var ts2 = ComputeT(eccentricity, phi2, Math.Sin(phi2));
            n = Math.Abs(phi1 - phi2) > 1e-10 ? Math.Log(ms1 / ms2) / Math.Log(ts1 / ts2) : Math.Sin(phi1);
            f = ms1 / (n * Math.Pow(ts1, n));
            rho0 = major * f * Math.Pow(ComputeT(eccentricity, phi0, Math.Sin(phi0)), n);
        }
        if (Math.Abs(n) < 1e-12)
            throw new InvalidDataException("GRIB: invalid Lambert conformal cone constant.");

        // Project the first grid point into the (x, y) projection plane (in metres).
        var phiFirst = la1 * DegToRad;
        var lonDiff = AdjustLonRadians(lo1 * DegToRad - lambda0);
        double rhoFirst, x0, y0;
        if (!oblate)
        {
            rhoFirst = f * Math.Pow(Math.Tan(QuarterPi + phiFirst / 2), -n);
            var thetaFirst = n * lonDiff;
            x0 = rhoFirst * Math.Sin(thetaFirst);
            y0 = rho0 - rhoFirst * Math.Cos(thetaFirst);
        }
        else
        {
            var rhFirst = major * f * Math.Pow(ComputeT(eccentricity, phiFirst, Math.Sin(phiFirst)), n);
            var thetaFirst = n * lonDiff;
            x0 = -rhFirst * Math.Sin(thetaFirst);
            y0 = -(rho0 - rhFirst * Math.Cos(thetaFirst));
        }
        // Scan direction in the projection plane: +i is eastward (+x), +j is northward (+y).
        var stepX = (scan & 0x80) != 0 ? -dx : dx;
        var stepY = (scan & 0x40) != 0 ? dy : -dy;
        var lat = new double[ni * nj];
        var lon = new double[ni * nj];
        for (var j = 0; j < nj; j++)
        {
            var y = y0 + j * stepY;
            for (var i = 0; i < ni; i++)
            {
                var x = x0 + i * stepX;
                double latRad, lonRad;
                if (!oblate)
                {
                    var yy = rho0 - y / major;
                    var rho = Math.Sqrt(x * x + yy * yy) * (n < 0 ? -1 : 1);
                    if (rho == 0)
                    {
                        latRad = n > 0 ? HalfPi : -HalfPi;
                        lonRad = lambda0;
                    }
                    else
                    {
                        latRad = 2 * Math.Atan(Math.Pow(f / rho, 1 / n)) - HalfPi;
                        lonRad = Math.Atan2(n < 0 ? -x : x, n < 0 ? -yy : yy) / n + lambda0;
                    }
                }
                else
                {
                    var xx = x - x0;
                    var yy = rho0 - (y - y0) + (y0 - rho0); // = rho0 - y
                    var rh = Math.Sqrt(xx * xx + yy * yy);
                    var sign = n <= 0 ? -1.0 : 1.0;
                    if (rh != 0 || n > 0)
                    {
                        rh *= sign;
                        var ts = Math.Pow(rh / (major * f), 1 / n);
                        latRad = ComputePhi(eccentricity, ts);
                    }
                    else
                        latRad = -HalfPi;
                    var theta = rh == 0 ? 0 : Math.Atan2(sign * xx, sign * yy);
                    lonRad = AdjustLonRadians(theta / n + lambda0);
                }
                lat[j * ni + i] = latRad * RadToDeg;
                lon[j * ni + i] = Grib1Reader.NormalizeLongitude(lonRad * RadToDeg);
            }
        }
        var attributes = new List<NetCdfAttribute>
        {
            new("grid_mapping_name", NetCdf3Writer.NcChar, Text: "lambert_conformal_conic"),
            new("standard_parallel", NetCdf3Writer.NcDouble, Number64: latin1),
            new("latitude_of_projection_origin", NetCdf3Writer.NcDouble, Number64: laD),
            new("longitude_of_central_meridian", NetCdf3Writer.NcDouble, Number64: loV),
            new("semi_major_axis", NetCdf3Writer.NcDouble, Number64: major),
        };
        if (oblate)
            attributes.Add(new("inverse_flattening", NetCdf3Writer.NcDouble,
                Number64: major / (major - minor)));
        return new GribGrid(ni, nj, lat, lon, scan, true, "lambert_conformal_conic", attributes);
    }

    private static double AdjustLonRadians(double lon)
    {
        while (lon > Math.PI) lon -= 2 * Math.PI;
        while (lon < -Math.PI) lon += 2 * Math.PI;
        return lon;
    }

    private static double ComputeM(double e, double sinPhi, double cosPhi)
    {
        var con = e * sinPhi;
        return cosPhi / Math.Sqrt(1 - con * con);
    }

    private static double ComputeT(double e, double phi, double sinPhi)
    {
        var con = e * sinPhi;
        return Math.Tan(0.5 * (HalfPi - phi)) / Math.Pow((1 - con) / (1 + con), 0.5 * e);
    }

    private static double ComputePhi(double e, double ts)
    {
        var phi = HalfPi - 2 * Math.Atan(ts);
        for (var iter = 0; iter < 20; iter++)
        {
            var sinPhi = Math.Sin(phi);
            var con = e * sinPhi;
            var dPhi = HalfPi - 2 * Math.Atan(ts * Math.Pow((1 - con) / (1 + con), 0.5 * e)) - phi;
            phi += dPhi;
            if (Math.Abs(dPhi) < 1e-11)
                break;
        }
        return phi;
    }

    private static GribGrid PolarStereographic(ReadOnlySpan<byte> t)
    {
        if (t.Length < 51)
            throw new InvalidDataException("GRIB: truncated polar stereographic grid template.");
        if (U32(t, 16) is < 1 or > 10000 || U32(t, 20) is < 1 or > 10000)
            throw new InvalidDataException("GRIB: invalid polar stereographic dimensions.");
        var ni = (int)U32(t, 16);
        var nj = (int)U32(t, 20);
        if ((long)ni * nj > MaxPoints)
            throw new InvalidDataException("GRIB: polar stereographic grid too large.");
        var (radius, _, oblate) = EarthAxes(t);
        if (oblate)
            throw new InvalidDataException("GRIB: oblate polar stereographic grid is not supported.");
        var la1 = SignedMicro(t, 24) / 1e6;
        var lo1 = UnsignedMicro(t, 28) / 1e6;
        var laD = SignedMicro(t, 33) / 1e6;
        var loV = UnsignedMicro(t, 37) / 1e6;
        var dx = MilliToMetres(t, 41);
        var dy = MilliToMetres(t, 45);
        var southPole = (t[49] & 0x80) != 0;
        var scan = t[50];
        if (dx == 0 && dy == 0)
        {
            // Grid lengths are missing in the template: expose a CRS with y/x dimensions only.
            return new GribGrid(ni, nj, [], [], scan, true, "polar_stereographic",
            [
                new("grid_mapping_name", NetCdf3Writer.NcChar, Text: "polar_stereographic"),
                new("straight_vertical_longitude_from_pole", NetCdf3Writer.NcDouble, Number64: Grib1Reader.NormalizeLongitude(loV)),
                new("latitude_of_projection_origin", NetCdf3Writer.NcDouble, Number64: southPole ? -90.0 : 90.0),
                new("standard_parallel", NetCdf3Writer.NcDouble, Number64: laD),
                new("semi_major_axis", NetCdf3Writer.NcDouble, Number64: radius),
            ]);
        }
        if (dx <= 0 || dy <= 0)
            throw new InvalidDataException("GRIB: invalid polar stereographic grid lengths.");

        var sign = southPole ? -1.0 : 1.0;
        var centralLat = laD * DegToRad;
        var centralLon = loV * DegToRad;
        var firstLat = la1 * DegToRad;
        var firstLon = lo1 * DegToRad;
        var ind = Math.Abs(Math.Abs(centralLat) - HalfPi) > 1e-10;
        var mcs = ind ? Math.Cos(sign * centralLat) : 0;
        var tcs = ind ? Math.Tan(0.5 * (HalfPi - sign * centralLat)) : 0;
        var con1 = sign * (firstLon - centralLon);
        var tsFirst = Math.Tan(0.5 * (HalfPi - sign * firstLat));
        var height = ind ? radius * mcs * tsFirst / tcs : 2 * radius * tsFirst;
        var x0 = sign * height * Math.Sin(con1);
        var y0 = -sign * height * Math.Cos(con1);
        var stepX = (scan & 0x80) != 0 ? -dx : dx;
        var stepY = (scan & 0x40) != 0 ? dy : -dy;

        var lat = new double[ni * nj];
        var lon = new double[ni * nj];
        for (var j = 0; j < nj; j++)
        {
            var y = y0 + j * stepY;
            for (var i = 0; i < ni; i++)
            {
                var x = x0 + i * stepX;
                var xx = (x - x0) * sign;
                var yy = (y - y0) * sign;
                var rh = Math.Sqrt(xx * xx + yy * yy);
                var ts = ind ? rh * tcs / (radius * mcs) : rh / (2 * radius);
                var latRad = sign * (HalfPi - 2 * Math.Atan(ts));
                var lonRad = rh == 0 ? sign * centralLon : sign * Math.Atan2(xx, -yy) + centralLon;
                lat[j * ni + i] = latRad * RadToDeg;
                lon[j * ni + i] = Grib1Reader.NormalizeLongitude(lonRad * RadToDeg);
            }
        }
        return new GribGrid(ni, nj, lat, lon, scan, true, "polar_stereographic",
        [
            new("grid_mapping_name", NetCdf3Writer.NcChar, Text: "polar_stereographic"),
            new("straight_vertical_longitude_from_pole", NetCdf3Writer.NcDouble, Number64: Grib1Reader.NormalizeLongitude(loV)),
            new("latitude_of_projection_origin", NetCdf3Writer.NcDouble, Number64: southPole ? -90.0 : 90.0),
            new("standard_parallel", NetCdf3Writer.NcDouble, Number64: laD),
            new("semi_major_axis", NetCdf3Writer.NcDouble, Number64: radius),
        ]);
    }

    private static GribGrid Mercator(ReadOnlySpan<byte> t) =>
        throw new InvalidDataException("GRIB: Mercator grid is not implemented yet.");

    private static GribGrid TransverseMercator(ReadOnlySpan<byte> t)
    {
        if (t.Length < 55)
            throw new InvalidDataException("GRIB: truncated transverse Mercator grid template.");
        if (U32(t, 16) is < 1 or > 10000 || U32(t, 20) is < 1 or > 10000)
            throw new InvalidDataException("GRIB: invalid transverse Mercator dimensions.");
        var ni = (int)U32(t, 16);
        var nj = (int)U32(t, 20);
        var (major, minor, _) = EarthAxes(t);
        return new GribGrid(ni, nj, [], [], t[45], true, "transverse_mercator",
        [
            new("grid_mapping_name", NetCdf3Writer.NcChar, Text: "transverse_mercator"),
            new("latitude_of_projection_origin", NetCdf3Writer.NcDouble, Number64: SignedMicro(t, 24) / 1e6),
            new("longitude_of_central_meridian", NetCdf3Writer.NcDouble, Number64: UnsignedMicro(t, 28) / 1e6),
            new("scale_factor_at_central_meridian", NetCdf3Writer.NcDouble,
                Number64: BinaryPrimitives.ReadSingleBigEndian(t.Slice(33, 4))),
            new("false_easting", NetCdf3Writer.NcDouble, Number64: SignedMicro(t, 37) / 100.0),
            new("false_northing", NetCdf3Writer.NcDouble, Number64: SignedMicro(t, 41) / 100.0),
            new("semi_major_axis", NetCdf3Writer.NcDouble, Number64: major),
            new("inverse_flattening", NetCdf3Writer.NcDouble, Number64: major / (major - minor)),
        ]);
    }

    /// <summary>HEALPix equal-area spherical pixelization (template 3.150, ring or nested order).</summary>
    private static GribGrid Healpix(ReadOnlySpan<byte> t, int numberOfDataPoints)
    {
        if (t.Length < 28)
            throw new InvalidDataException("GRIB: truncated HEALPix grid template.");
        var nside = U32(t, 17);
        if (nside is < 1 or > 65536 || 12L * nside * nside != numberOfDataPoints)
            throw new InvalidDataException("GRIB: invalid HEALPix Nside.");
        var n = (int)nside;
        var npix = 12 * n * n;
        var lo = UnsignedMicro(t, 21) / 1e6;
        var nested = t[26] == 1;
        if (nested && (n & (n - 1)) != 0)
            throw new InvalidDataException("GRIB: nested HEALPix requires a power-of-two Nside.");

        var ny = 4 * n - 1;
        var latByRing = new double[ny];
        for (var r = 1; r < n; r++)
        {
            latByRing[r - 1] = 90 - RadToDeg * Math.Acos(1 - r * r / (3.0 * n * n));
            latByRing[4 * n - 1 - r] = -latByRing[r - 1];
        }
        for (var r = n; r < 2 * n; r++)
        {
            latByRing[r - 1] = 90 - RadToDeg * Math.Acos((4.0 * n - 2 * r) / (3.0 * n));
            latByRing[4 * n - 1 - r] = -latByRing[r - 1];
        }
        latByRing[2 * n - 1] = 0;

        int[]? ringToNest = null;
        if (nested)
        {
            ringToNest = new int[npix];
            var k = BitOperations.TrailingZeroCount(n);
            var ncap = n * (n - 1) * 2;
            for (var r = 0; r < npix; r++)
            {
                int f, ring, nring, phiInRing, shift;
                if (r < ncap)
                {
                    nring = (1 + IntSqrt(2 * r + 1)) >> 1;
                    var phi = 1 + r - 2 * nring * (nring - 1);
                    f = Div03(phi - 1, nring);
                    ring = nring;
                    phiInRing = phi;
                    shift = 0;
                }
                else if (npix - ncap <= r)
                {
                    nring = (1 + IntSqrt(2 * npix - 2 * r - 1)) >> 1;
                    var phi = 1 + r + 2 * nring * (nring - 1) + 4 * nring - npix;
                    f = Div03(phi - 1, nring) + 8;
                    ring = 4 * n - nring;
                    phiInRing = phi;
                    shift = 0;
                }
                else
                {
                    var ip = r - ncap;
                    var tmp = ip >> (k + 2);
                    nring = n;
                    var phi = ip - tmp * 4 * n + 1;
                    var ifm = 1 + ((phi - 1 - ((1 + tmp) >> 1)) >> k);
                    var ifp = 1 + ((phi - 1 - ((1 - tmp + 2 * n) >> 1)) >> k);
                    f = ifp == ifm ? (ifp | 4) : ifp < ifm ? ifp : ifm + 8;
                    ring = tmp + n;
                    phiInRing = phi;
                    shift = ring & 1;
                }
                ringToNest[r] = NestIndex(f, ring, nring, phiInRing, shift, k, n);
            }
        }

        var lat = new double[npix];
        var lon = new double[npix];
        var j = 0;
        for (var i = 0; i < ny; i++)
        {
            var nj = HealpixRingLength(n, i);
            var step = 360.0 / nj;
            var start = i < n || 3 * n - 1 < i || ((i + n) & 1) != 0 ? step / 2 : 0;
            for (var p = 0; p < nj; p++)
            {
                var index = ringToNest is null ? j : ringToNest[j];
                lat[index] = latByRing[i];
                lon[index] = Grib1Reader.NormalizeLongitude(lo + start + p * step);
                j++;
            }
        }
        return new GribGrid(npix, 1, lat, lon, 0, false, "latitude_longitude",
            [new("grid_mapping_name", NetCdf3Writer.NcChar, Text: "healpix")], PointGrid: true);
    }

    private static int HealpixRingLength(int n, int i)
    {
        if (i < n) return 4 * (i + 1);
        if (i < 3 * n) return 4 * n;
        return HealpixRingLength(n, 4 * n - 2 - i);
    }

    private static int IntSqrt(int n) => (int)Math.Sqrt(n + 0.5);

    private static int Div03(int a, int b)
    {
        var t = a >= b << 1 ? 1 : 0;
        a -= t * (b << 1);
        return (t << 1) + (a >= b ? 1 : 0);
    }

    private static int NestEncodeBits(int n)
    {
        ulong b = (uint)n;
        b = (b ^ (b << 16)) & 0x0000_ffff_0000_ffffUL;
        b = (b ^ (b << 8)) & 0x00ff_00ff_00ff_00ffUL;
        b = (b ^ (b << 4)) & 0x0f0f_0f0f_0f0f_0f0fUL;
        b = (b ^ (b << 2)) & 0x3333_3333_3333_3333UL;
        b = (b ^ (b << 1)) & 0x5555_5555_5555_5555UL;
        return (int)b;
    }

    private static int NestIndex(int f, int ring, int nring, int phi, int shift, int k, int nside)
    {
        var r = ((2 + (f >> 2)) << k) - ring - 1;
        var p = 2 * phi - Pll(f) * nring - shift - 1;
        if (p >= 2 * nside)
            p -= 8 * nside;
        var i = Math.Max(0, r + p) >> 1;
        var jj = Math.Max(0, r - p) >> 1;
        return (f << (2 * k)) + NestEncodeBits(i) + (NestEncodeBits(jj) << 1);
    }

    private static int Pll(int f) => new[] { 1, 3, 5, 7, 0, 2, 4, 6, 1, 3, 5, 7 }[f];

    /// <summary>ICON unstructured grid (template 3.101); coordinates live in an external UUID reference grid.</summary>
    private static GribGrid IconUnstructured(ReadOnlySpan<byte> t, int numberOfDataPoints, string? inputPath)
    {
        if (t.Length < 21 || numberOfDataPoints < 1)
            throw new InvalidDataException("GRIB: truncated ICON unstructured grid template.");
        var uuid = Convert.ToHexString(t.Slice(5, 16)).ToLowerInvariant();
        var coords = Grib2ReferenceGrid.Load(uuid, numberOfDataPoints, inputPath);
        return new GribGrid(numberOfDataPoints, 1, coords?.Latitudes ?? [], coords?.Longitudes ?? [],
            0, false, "unstructured_grid",
        [
            new("grid_mapping_name", NetCdf3Writer.NcChar, Text: "unstructured_grid"),
            new("grid_uuid", NetCdf3Writer.NcChar, Text: uuid),
        ], PointGrid: true);
    }

    /// <summary>Spectral spherical-harmonic coefficient grid (template 3.50).</summary>
    private static GribGrid Spectral(ReadOnlySpan<byte> t, int numberOfDataPoints)
    {
        if (t.Length < 14 || numberOfDataPoints < 1)
            throw new InvalidDataException("GRIB: truncated spectral grid template.");
        var j = U32(t, 0);
        var k = U32(t, 4);
        var m = U32(t, 8);
        var coefficients = checked((int)((long)(j + 1) * (j + 2)));
        return new GribGrid(coefficients, 1, [], [], 0, false, "spherical_harmonics",
        [
            new("grid_mapping_name", NetCdf3Writer.NcChar, Text: "spherical_harmonics"),
            new("pentagonal_resolution_parameter_j", NetCdf3Writer.NcInt, Number: (float)j),
            new("zonal_resolution_parameter_k", NetCdf3Writer.NcInt, Number: (float)k),
            new("meridional_resolution_parameter_m", NetCdf3Writer.NcInt, Number: (float)m),
        ], PointGrid: true);
    }

    /// <summary>Bi-Fourier coefficient grid (template 3.63).</summary>
    private static GribGrid Bifourier(ReadOnlySpan<byte> t, int numberOfDataPoints)
    {
        if (t.Length < 10 || numberOfDataPoints < 1)
            throw new InvalidDataException("GRIB: truncated bi-Fourier grid template.");
        var n = U32(t, 1);
        var m = U32(t, 5);
        return new GribGrid(numberOfDataPoints, 1, [], [], 0, false, "bi_fourier",
        [
            new("grid_mapping_name", NetCdf3Writer.NcChar, Text: "bi_fourier"),
            new("bi_fourier_resolution_parameter_n", NetCdf3Writer.NcInt, Number: (float)n),
            new("bi_fourier_resolution_parameter_m", NetCdf3Writer.NcInt, Number: (float)m),
            new("bi_fourier_truncation_type", NetCdf3Writer.NcInt, Number: t[9]),
        ], PointGrid: true);
    }

    private static GribGrid LambertAzimuthal(ReadOnlySpan<byte> t)
    {
        if (t.Length < 50)
            throw new InvalidDataException("GRIB: truncated Lambert azimuthal grid template.");
        if (U32(t, 16) is < 1 or > 10000 || U32(t, 20) is < 1 or > 10000)
            throw new InvalidDataException("GRIB: invalid Lambert azimuthal dimensions.");
        var ni = (int)U32(t, 16);
        var nj = (int)U32(t, 20);
        var (major, minor, _) = EarthAxes(t);
        var attrs = new List<NetCdfAttribute>
        {
            new("grid_mapping_name", NetCdf3Writer.NcChar, Text: "lambert_azimuthal_equal_area"),
            new("latitude_of_projection_origin", NetCdf3Writer.NcDouble, Number64: SignedMicro(t, 32) / 1e6),
            new("longitude_of_projection_origin", NetCdf3Writer.NcDouble, Number64: SignedMicro(t, 36) / 1e6),
            new("semi_major_axis", NetCdf3Writer.NcDouble, Number64: major),
        };
        if (major > minor)
            attrs.Add(new("inverse_flattening", NetCdf3Writer.NcDouble, Number64: major / (major - minor)));
        return new GribGrid(ni, nj, [], [], t[49], true, "lambert_azimuthal_equal_area", attrs);
    }
}
