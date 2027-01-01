// External unstructured-grid coordinates for GRIB2 template 3.101 (#244): ICON grids carry only a UUID
// in Section 3. When a NetCDF-3 reference grid with the matching uuidOfHGrid is available beside the
// input or in FILEE_GRIB_REFERENCE_GRIDS, its cell latitudes and longitudes are attached to the field.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Grib;

internal static class Grib2ReferenceGrid
{
    public const string DirectoryVariable = "FILEE_GRIB_REFERENCE_GRIDS";

    /// <summary>Try to find cell coordinates for <paramref name="uuid"/> and <paramref name="count"/> points.</summary>
    public static (double[] Latitudes, double[] Longitudes)? Load(string uuid, int count, string? inputPath)
    {
        var normalized = uuid.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
        foreach (var location in Locations(inputPath))
        {
            if (Directory.Exists(location))
            {
                foreach (var file in Directory.EnumerateFiles(location, "*.nc").Order(StringComparer.Ordinal))
                    if (TryLoad(file, uuid, count) is { } coords)
                        return coords;
            }
            else if (File.Exists(location) && TryLoad(location, uuid, count) is { } coords)
                return coords;
        }
        return null;
    }

    private static IEnumerable<string> Locations(string? inputPath)
    {
        var configured = Environment.GetEnvironmentVariable(DirectoryVariable);
        if (!string.IsNullOrWhiteSpace(configured))
            yield return configured;
        if (!string.IsNullOrEmpty(inputPath) && Path.GetDirectoryName(inputPath) is { } folder)
            yield return folder;
        yield return Path.Combine(AppContext.BaseDirectory, "grib-reference-grids");
    }

    private static (double[] Latitudes, double[] Longitudes)? TryLoad(string path, string uuid, int count)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < 8 || Encoding.ASCII.GetString(bytes, 0, 3) != "CDF" || bytes[3] != 1)
                return null;
            var pos = 4;
            var ints = new List<(int Begin, int Length)>();
            int Int32()
            {
                if (pos + 4 > bytes.Length)
                    throw new InvalidDataException("GRIB: truncated reference grid header.");
                var value = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(pos, 4));
                pos += 4;
                return value;
            }
            string Name()
            {
                var length = Int32();
                if (length <= 0 || pos + length > bytes.Length)
                    throw new InvalidDataException("GRIB: invalid reference grid name.");
                var text = Encoding.UTF8.GetString(bytes, pos, length);
                pos += (length + 3) & ~3;
                return text;
            }
            void SkipAttributes(Dictionary<string, string>? into = null)
            {
                if (Int32() != 12)
                    throw new InvalidDataException("GRIB: invalid reference grid attribute list.");
                var attributes = Int32();
                for (var i = 0; i < attributes; i++)
                {
                    var name = Name();
                    var type = Int32();
                    var length = Int32();
                    if (type == 2 && pos + length <= bytes.Length)
                    {
                        var text = Encoding.UTF8.GetString(bytes, pos, length).TrimEnd('\0');
                        if (into is not null)
                            into[name] = text;
                    }
                    pos += (type == 2 ? (length + 3) & ~3 : length * (type == 6 ? 8 : 4));
                }
            }

            pos += 4; // numrecs
            if (Int32() == 10)
            {
                var dimensions = Int32();
                for (var i = 0; i < dimensions; i++)
                {
                    Name();
                    Int32();
                }
            }
            var globals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            SkipAttributes(globals);
            if (!globals.TryGetValue("uuidOfHGrid", out var fileUuid) ||
                fileUuid.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant() != uuid)
                return null;
            if (Int32() != 11)
                return null;
            var variables = Int32();
            double[]? latitudes = null, longitudes = null;
            for (var i = 0; i < variables; i++)
            {
                var name = Name();
                var rank = Int32();
                pos += rank * 4;
                SkipAttributes();
                var type = Int32();
                var size = Int32();
                var begin = Int32();
                if (type is not (5 or 6) || name is not ("latitude" or "longitude" or "clat" or "clon"))
                    continue;
                var width = type == 5 ? 4 : 8;
                var values = new double[size / width];
                if (begin < 0 || begin + size > bytes.Length)
                    return null;
                for (var k = 0; k < values.Length; k++)
                    values[k] = type == 5
                        ? BinaryPrimitives.ReadSingleBigEndian(bytes.AsSpan(begin + k * 4, 4))
                        : BinaryPrimitives.ReadDoubleBigEndian(bytes.AsSpan(begin + k * 8, 8));
                if (values.Length != count)
                    return null;
                switch (name)
                {
                    case "latitude": latitudes = values; break;
                    case "longitude": longitudes = values; break;
                    case "clat": latitudes = RadiansToDegrees(values); break;
                    case "clon": longitudes = RadiansToDegrees(values); break;
                }
            }
            return latitudes is not null && longitudes is not null ? (latitudes, longitudes) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null; // A foreign or damaged .nc beside the input is not a reference grid.
        }
    }

    private static double[] RadiansToDegrees(double[] values)
    {
        // ICON's clat/clon are radians; degree-valued files are left alone.
        var radians = values.Length > 0 && values.Max(Math.Abs) <= Math.PI + 0.1;
        if (!radians)
            return values;
        var result = new double[values.Length];
        for (var i = 0; i < values.Length; i++)
            result[i] = values[i] * 180.0 / Math.PI;
        return result;
    }
}
