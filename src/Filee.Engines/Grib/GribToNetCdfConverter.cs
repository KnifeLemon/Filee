// GRIB2 → NetCDF (#244): reads gridded ERA5 and other GRIB2 fields and writes one CF-style NetCDF-3 classic file.

using System.Globalization;
using System.Text;
using Filee.Core.Conversion;

namespace Filee.Engines.Grib;

/// <summary>Pure built-in converter for GRIB2 weather and climate grids to NetCDF-3.</summary>
public sealed class GribToNetCdfConverter : IConverter
{
    public string Id => "grib-to-netcdf";
    public string DisplayName => "GRIB2 to NetCDF (built-in)";
    public int MaxParallelism => 2;

    public IReadOnlyList<ConversionEdge> Edges { get; } = [new("grib", "nc", DirectOnly: true)];

    public EngineStatus GetStatus() => EngineStatus.Available("GRIB2 → NetCDF", "built-in");

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress,
        CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fields = Grib2Reader.Read(File.ReadAllBytes(step.InputPath));
            progress?.Report(0.4);
            var first = fields[0];
            if (fields.Any(f => f.Ni != first.Ni || f.Nj != first.Nj ||
                                !f.Latitude.SequenceEqual(first.Latitude) ||
                                !f.Longitude.SequenceEqual(first.Longitude)))
                throw new InvalidDataException("GRIB: all messages in one file must use the same grid.");
            cancellationToken.ThrowIfCancellationRequested();

            var dimensions = new List<NetCdfDimension>
            {
                new("latitude", first.Nj),
                new("longitude", first.Ni),
            };
            var globals = new List<NetCdfAttribute>
            {
                new("Conventions", NetCdf3Writer.NcChar, Text: "CF-1.8"),
                new("title", NetCdf3Writer.NcChar, Text: Path.GetFileNameWithoutExtension(step.InputPath)),
                new("source", NetCdf3Writer.NcChar, Text: "Filee GRIB2 to NetCDF"),
            };
            var latDim = new NetCdfVariable("latitude", [0], NetCdf3Writer.NcDouble, doubles: first.Latitude);
            latDim.Attributes.Add(new NetCdfAttribute("units", NetCdf3Writer.NcChar, Text: "degrees_north"));
            latDim.Attributes.Add(new NetCdfAttribute("standard_name", NetCdf3Writer.NcChar, Text: "latitude"));
            latDim.Attributes.Add(new NetCdfAttribute("long_name", NetCdf3Writer.NcChar, Text: "latitude"));
            var lonDim = new NetCdfVariable("longitude", [1], NetCdf3Writer.NcDouble, doubles: first.Longitude);
            lonDim.Attributes.Add(new NetCdfAttribute("units", NetCdf3Writer.NcChar, Text: "degrees_east"));
            lonDim.Attributes.Add(new NetCdfAttribute("standard_name", NetCdf3Writer.NcChar, Text: "longitude"));
            lonDim.Attributes.Add(new NetCdfAttribute("long_name", NetCdf3Writer.NcChar, Text: "longitude"));

            var variables = new List<NetCdfVariable> { latDim, lonDim };
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "latitude", "longitude" };
            foreach (var field in fields)
            {
                var name = UniqueName(usedNames, field.Parameter, field.Level, field.LevelUnits);
                var variable = new NetCdfVariable(name, [0, 1], NetCdf3Writer.NcFloat, floats: field.Values);
                variable.Attributes.Add(new NetCdfAttribute("long_name", NetCdf3Writer.NcChar, Text: field.LongName));
                variable.Attributes.Add(new NetCdfAttribute("units", NetCdf3Writer.NcChar, Text: field.Units));
                variable.Attributes.Add(new NetCdfAttribute("coordinates", NetCdf3Writer.NcChar, Text: "latitude longitude"));
                variable.Attributes.Add(new NetCdfAttribute("_FillValue", NetCdf3Writer.NcFloat,
                    Number: 9.969209968386869e+36f));
                variable.Attributes.Add(new NetCdfAttribute("GRIB_discipline", NetCdf3Writer.NcInt, Number: field.Discipline));
                variable.Attributes.Add(new NetCdfAttribute("GRIB_centre", NetCdf3Writer.NcInt, Number: field.Centre));
                variable.Attributes.Add(new NetCdfAttribute("GRIB_parameter_category", NetCdf3Writer.NcInt, Number: field.ParameterCategory));
                variable.Attributes.Add(new NetCdfAttribute("GRIB_parameter_number", NetCdf3Writer.NcInt, Number: field.ParameterNumber));
                variable.Attributes.Add(new NetCdfAttribute("GRIB_level_type", NetCdf3Writer.NcInt, Number: field.LevelType));
                variable.Attributes.Add(new NetCdfAttribute("GRIB_level", NetCdf3Writer.NcFloat,
                    Number: (float)field.Level));
                variable.Attributes.Add(new NetCdfAttribute("GRIB_level_units", NetCdf3Writer.NcChar, Text: field.LevelUnits));
                variable.Attributes.Add(new NetCdfAttribute("GRIB_reference_time", NetCdf3Writer.NcChar,
                    Text: field.ReferenceTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
                variable.Attributes.Add(new NetCdfAttribute("GRIB_forecast_hours", NetCdf3Writer.NcInt, Number: field.ForecastHours));
                variable.Attributes.Add(new NetCdfAttribute("GRIB_forecast_minutes", NetCdf3Writer.NcInt, Number: field.ForecastMinutes));
                variables.Add(variable);
            }

            progress?.Report(0.8);
            if (step.Output.Allocate("nc") is not { } output)
                return [];
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            NetCdf3Writer.Write(output, dimensions, globals, variables);
            progress?.Report(1);
            return [output];
        }, cancellationToken);

    private static string UniqueName(HashSet<string> used, string parameter, double level, string levelUnits)
    {
        var clean = new string(parameter.Select(ch => char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_').ToArray());
        if (clean.Length == 0 || char.IsDigit(clean[0]))
            clean = "field_" + clean;
        var suffix = levelUnits.Length > 0 && level != 0
            ? "_" + level.ToString("0.###", CultureInfo.InvariantCulture).Replace('.', 'p') + levelUnits.Replace(' ', '_')
            : "";
        var candidate = clean + suffix;
        for (var i = 2; !used.Add(candidate); i++)
            candidate = clean + suffix + "_" + i.ToString(CultureInfo.InvariantCulture);
        return candidate;
    }
}
