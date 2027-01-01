// GRIB (edition 1 and 2) → NetCDF (#244): reads gridded ERA5 and other GRIB fields
// and writes one CF-style NetCDF-3 classic file.

using System.Globalization;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Grib;

/// <summary>Pure built-in converter for GRIB weather and climate grids to NetCDF-3.</summary>
public sealed class GribToNetCdfConverter : IConverter
{
    public string Id => "grib-to-netcdf";
    public string DisplayName => "GRIB to NetCDF (built-in)";
    public int MaxParallelism => 2;

    public IReadOnlyList<ConversionEdge> Edges { get; } = [new("grib", "nc", DirectOnly: true)];

    public EngineStatus GetStatus() => EngineStatus.Available("GRIB → NetCDF", EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress,
        CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fields = Grib2Reader.Read(File.ReadAllBytes(step.InputPath), step.InputPath);
            progress?.Report(0.4);
            cancellationToken.ThrowIfCancellationRequested();

            var dimensions = new List<NetCdfDimension>();
            var variables = new List<NetCdfVariable>();
            var grids = new List<(GribField Field, int LatDim, int LonDim, string LatName, string LonName, string CrsName)>();
            var matrixDims = new List<(int Nr, int Nc, int NrDim, int NcDim)>();
            var globals = new List<NetCdfAttribute>
            {
                new("Conventions", NetCdf3Writer.NcChar, Text: "CF-1.8"),
                new("title", NetCdf3Writer.NcChar, Text: Path.GetFileNameWithoutExtension(step.InputPath)),
                new("source", NetCdf3Writer.NcChar, Text: "Filee GRIB to NetCDF"),
            };
            var fill = 9.969209968386869e+36;
            var suffix = 0;
            foreach (var field in fields)
            {
                var existing = grids.FindIndex(g => SameGrid(g.Field, field));
                if (existing >= 0)
                    continue;
                var tag = suffix == 0 ? "" : "_" + suffix.ToString(CultureInfo.InvariantCulture);
                suffix++;
                var hasCoords = field.Latitude.Length > 0 && field.Longitude.Length > 0;
                var latName = (hasCoords ? "latitude" : "y") + tag;
                var lonName = (hasCoords ? "longitude" : "x") + tag;
                var latDim = dimensions.Count;
                dimensions.Add(new(field.PointGrid ? "point" + tag : latName, field.PointGrid ? field.Ni : field.Nj));
                var lonDim = dimensions.Count;
                if (!field.PointGrid)
                    dimensions.Add(new(lonName, field.Ni));
                var dims = field.CoordinatesAre2D ? new[] { latDim, lonDim } : new[] { latDim };
                var lonDims = field.CoordinatesAre2D ? new[] { latDim, lonDim } : new[] { field.PointGrid ? latDim : lonDim };
                if (hasCoords)
                {
                    var latVar = new NetCdfVariable(latName, dims, NetCdf3Writer.NcDouble, doubles: field.Latitude);
                    latVar.Attributes.Add(new("units", NetCdf3Writer.NcChar, Text: "degrees_north"));
                    latVar.Attributes.Add(new("standard_name", NetCdf3Writer.NcChar, Text: "latitude"));
                    latVar.Attributes.Add(new("long_name", NetCdf3Writer.NcChar, Text: "latitude"));
                    if (field.CoordinatesAre2D)
                        latVar.Attributes.Add(new("_FillValue", NetCdf3Writer.NcDouble, Number64: fill));
                    var lonVar = new NetCdfVariable(lonName, lonDims, NetCdf3Writer.NcDouble, doubles: field.Longitude);
                    lonVar.Attributes.Add(new("units", NetCdf3Writer.NcChar, Text: "degrees_east"));
                    lonVar.Attributes.Add(new("standard_name", NetCdf3Writer.NcChar, Text: "longitude"));
                    lonVar.Attributes.Add(new("long_name", NetCdf3Writer.NcChar, Text: "longitude"));
                    if (field.CoordinatesAre2D)
                        lonVar.Attributes.Add(new("_FillValue", NetCdf3Writer.NcDouble, Number64: fill));
                    variables.Add(latVar);
                    variables.Add(lonVar);
                }
                else if (!field.PointGrid)
                {
                    // Projected grids whose Dx/Dy are absent still need CF x/y coordinate variables for their dimensions.
                    var yVar = new NetCdfVariable(latName, [latDim], NetCdf3Writer.NcDouble,
                        doubles: Enumerable.Range(0, field.Nj).Select(i => (double)i).ToArray());
                    yVar.Attributes.Add(new("standard_name", NetCdf3Writer.NcChar, Text: "projection_y_coordinate"));
                    yVar.Attributes.Add(new("long_name", NetCdf3Writer.NcChar, Text: "y coordinate of projection"));
                    yVar.Attributes.Add(new("units", NetCdf3Writer.NcChar, Text: "1"));
                    var xVar = new NetCdfVariable(lonName, [lonDim], NetCdf3Writer.NcDouble,
                        doubles: Enumerable.Range(0, field.Ni).Select(i => (double)i).ToArray());
                    xVar.Attributes.Add(new("standard_name", NetCdf3Writer.NcChar, Text: "projection_x_coordinate"));
                    xVar.Attributes.Add(new("long_name", NetCdf3Writer.NcChar, Text: "x coordinate of projection"));
                    xVar.Attributes.Add(new("units", NetCdf3Writer.NcChar, Text: "1"));
                    variables.Add(yVar);
                    variables.Add(xVar);
                }
                var crsName = "";
                if (field.GridMappingName.Length > 0 && field.ProjectionAttributes is { } crsAttrs)
                {
                    crsName = "crs" + tag;
                    var crs = new NetCdfVariable(crsName, [], NetCdf3Writer.NcChar);
                    crs.Attributes.AddRange(crsAttrs);
                    variables.Add(crs);
                }
                grids.Add((field, latDim, lonDim, latName, lonName, crsName));
            }

            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in fields)
            {
                var grid = grids.First(g => SameGrid(g.Field, field));
                var name = UniqueName(usedNames, field.Parameter, field.Level, field.LevelUnits);
                int[] varDims;
                if (field.MatrixNr > 0)
                {
                    var tag = matrixDims.Count == 0 ? "" : "_" + matrixDims.Count.ToString(CultureInfo.InvariantCulture);
                    var pair = matrixDims.FindIndex(d => d.Nr == field.MatrixNr && d.Nc == field.MatrixNc);
                    if (pair < 0)
                    {
                        pair = matrixDims.Count;
                        matrixDims.Add((field.MatrixNr, field.MatrixNc, dimensions.Count, dimensions.Count + 1));
                        dimensions.Add(new("nr" + tag, field.MatrixNr));
                        dimensions.Add(new("nc" + tag, field.MatrixNc));
                    }
                    varDims = [grid.LatDim, grid.LonDim, matrixDims[pair].NrDim, matrixDims[pair].NcDim];
                }
                else
                    varDims = field.PointGrid ? [grid.LatDim] : [grid.LatDim, grid.LonDim];
                var variable = new NetCdfVariable(name, varDims, NetCdf3Writer.NcFloat, floats: field.Values);
                variable.Attributes.Add(new("long_name", NetCdf3Writer.NcChar, Text: field.LongName));
                variable.Attributes.Add(new("units", NetCdf3Writer.NcChar, Text: field.Units));
                if (field.Latitude.Length > 0)
                    variable.Attributes.Add(new("coordinates", NetCdf3Writer.NcChar,
                        Text: grid.LatName + " " + grid.LonName));
                if (grid.CrsName.Length > 0)
                    variable.Attributes.Add(new("grid_mapping", NetCdf3Writer.NcChar, Text: grid.CrsName));
                variable.Attributes.Add(new("_FillValue", NetCdf3Writer.NcFloat, Number: 9.969209968386869e+36f));
                variable.Attributes.Add(new("GRIB_edition", NetCdf3Writer.NcInt, Number: field.Edition));
                variable.Attributes.Add(new("GRIB_discipline", NetCdf3Writer.NcInt, Number: field.Discipline));
                variable.Attributes.Add(new("GRIB_centre", NetCdf3Writer.NcInt, Number: field.Centre));
                variable.Attributes.Add(new("GRIB_parameter_category", NetCdf3Writer.NcInt, Number: field.ParameterCategory));
                variable.Attributes.Add(new("GRIB_parameter_number", NetCdf3Writer.NcInt, Number: field.ParameterNumber));
                variable.Attributes.Add(new("GRIB_level_type", NetCdf3Writer.NcInt, Number: field.LevelType));
                variable.Attributes.Add(new("GRIB_level", NetCdf3Writer.NcFloat, Number: (float)field.Level));
                variable.Attributes.Add(new("GRIB_level_units", NetCdf3Writer.NcChar, Text: field.LevelUnits));
                variable.Attributes.Add(new("GRIB_reference_time", NetCdf3Writer.NcChar,
                    Text: field.ReferenceTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
                variable.Attributes.Add(new("GRIB_forecast_hours", NetCdf3Writer.NcInt, Number: field.ForecastHours));
                variable.Attributes.Add(new("GRIB_forecast_minutes", NetCdf3Writer.NcInt, Number: field.ForecastMinutes));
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

    private static bool SameGrid(GribField a, GribField b) =>
        a.Ni == b.Ni && a.Nj == b.Nj && a.CoordinatesAre2D == b.CoordinatesAre2D &&
        a.GridMappingName == b.GridMappingName &&
        a.Latitude.SequenceEqual(b.Latitude) && a.Longitude.SequenceEqual(b.Longitude);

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
