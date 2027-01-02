// Turns a parsed NetCDF-3 file into the common data tree: dimensions, global attributes, variable metadata and nested data.

using System.Globalization;
using Filee.Engines.Data;

namespace Filee.Engines.NetCdf;

internal static class NetCdfData
{
    public static object? Read(string path) => Build(NetCdf3Reader.Read(path));

    public static DataMap Build(NetCdf3File file)
    {
        var dimensions = new DataMap();
        foreach (var dimension in file.Dimensions)
            dimensions[dimension.Name] = dimension.Unlimited ? file.NumRecords : dimension.Length;

        var variables = new DataMap();
        foreach (var variable in file.Variables)
        {
            var map = new DataMap
            {
                ["type"] = TypeName(variable.Type),
                ["dimensions"] = variable.DimensionIds.Select(id => (object?)file.Dimensions[id].Name).ToList(),
                ["attributes"] = Attributes(variable.Attributes),
                ["data"] = Data(variable, 0, 0),
            };
            variables[variable.Name] = map;
        }
        return new DataMap
        {
            ["format"] = file.Version == 2 ? "NetCDF-3 64-bit offset (CDF-2)" : "NetCDF-3 classic (CDF-1)",
            ["numRecords"] = file.NumRecords,
            ["dimensions"] = dimensions,
            ["attributes"] = Attributes(file.GlobalAttributes),
            ["variables"] = variables,
        };
    }

    private static DataMap Attributes(IEnumerable<NetCdf3Attribute> attributes)
    {
        var map = new DataMap();
        foreach (var attribute in attributes)
        {
            if (attribute.Text is { } text)
            {
                map[attribute.Name] = text;
                continue;
            }
            var values = attribute.Numbers.Select(Number).ToList();
            map[attribute.Name] = values.Count switch
            {
                0 => null,
                1 => values[0],
                _ => values,
            };
        }
        return map;
    }

    private static object? Number(double value)
    {
        if (!double.IsFinite(value))
            return null;
        if (Math.Abs(value) < 9e15 && Math.Truncate(value) == value)
            return (long)value;
        return value;
    }

    private static string TypeName(NetCdfType type) => type switch
    {
        NetCdfType.Byte => "byte",
        NetCdfType.Char => "char",
        NetCdfType.Short => "short",
        NetCdfType.Int => "int",
        NetCdfType.Float => "float",
        NetCdfType.Double => "double",
        _ => "unknown",
    };

    private static object? Data(NetCdf3Variable variable, int dimension, long offset)
    {
        if (variable.Shape.Length == 0)
            return variable.GetValue(0);
        var length = variable.Shape[dimension];
        var stride = 1L;
        for (var d = dimension + 1; d < variable.Shape.Length; d++)
            stride = checked(stride * variable.Shape[d]);
        var list = new List<object?>(length);
        for (var i = 0; i < length; i++)
            list.Add(dimension == variable.Shape.Length - 1
                ? variable.GetValue(offset + i)
                : Data(variable, dimension + 1, offset + i * stride));
        return list;
    }
}
