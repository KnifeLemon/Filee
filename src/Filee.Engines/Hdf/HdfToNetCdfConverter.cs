// HDF5 / NetCDF-4 (.hdf) → CF-compatible NetCDF-3 classic (.nc), plus table, JSON and picture views.
// Reads NetCDF-4 dimension scales and DIMENSION_LIST references so CMIP6 climate grids keep their named
// dimensions, coordinate variables, units, fill values and CF attributes.

using System.Globalization;
using Filee.Core.Conversion;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Hdf;

/// <summary>Pure built-in converter for HDF5 scientific data to NetCDF-3 and derived views.</summary>
public sealed class HdfToNetCdfConverter : IConverter
{
    private static readonly HashSet<string> InternalAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "_NCProperties", "_nc3_strict", "CLASS", "NAME", "_Netcdf4Dimid", "_Netcdf4Coordinates",
        "REFERENCE_LIST", "DIMENSION_LIST", "DIMENSION_SCALE", "DIMENSION_SCALE_CLASS",
    };

    public string Id => "hdf-to-netcdf";
    public string DisplayName => "HDF to NetCDF (built-in)";
    public int MaxParallelism => 2;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("hdf", "nc", DirectOnly: true),
        new("hdf", "csv", DirectOnly: true),
        new("hdf", "json", DirectOnly: true),
        new("hdf", "png", DirectOnly: true),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available("HDF5 → NetCDF", EngineVersions.BuiltIn);

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress,
        CancellationToken cancellationToken) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var document = HdfReader.Read(step.InputPath, cancellationToken);
            progress?.Report(0.4);
            cancellationToken.ThrowIfCancellationRequested();
            if (step.Output.Allocate(step.To) is not { } output)
                return [];
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            switch (step.To)
            {
                case "nc":
                    WriteNetCdf(document, step.InputPath, output, cancellationToken);
                    break;
                case "csv":
                    HdfViews.WriteCsv(document, output, cancellationToken);
                    break;
                case "json":
                    HdfViews.WriteJson(document, step.InputPath, output, cancellationToken);
                    break;
                case "png":
                    HdfViews.WritePng(document, output, cancellationToken);
                    break;
                default:
                    throw new NotSupportedException($"HDF conversion to '{step.To}' is not supported.");
            }
            progress?.Report(1);
            return [output];
        }, cancellationToken);

    private static void WriteNetCdf(HdfDocument document, string inputPath, string output,
        CancellationToken cancellationToken)
    {
        var scales = BuildScales(document);
        var dimensions = new List<NcDimension>();
        var dimensionNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var scale in scales.Values)
        {
            if (scale.Length <= 0 || scale.Length > int.MaxValue)
                continue;
            var name = UniqueName(dimensionNames, scale.Name);
            scale.DimensionName = name;
            scale.DimensionId = dimensions.Count;
            dimensions.Add(new NcDimension(name, (int)scale.Length));
        }
        var variables = new List<NcVariable>();
        var variableNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dataset in document.Datasets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (dataset.Values is null || dataset.SkipReason is not null || dataset.Values.Kind == HdfElementKind.Unsupported)
                continue;
            var byScale = scales.GetValueOrDefault(dataset.Path);
            var dimIds = new int[dataset.Dimensions.Length];
            for (var d = 0; d < dimIds.Length; d++)
            {
                var refAddresses = byScale?.ReferenceAddresses is { Count: > 0 } refs && d < refs.Count
                    ? refs[d] : null;
                var referenced = refAddresses is { Length: > 0 }
                    ? scales.GetValueOrDefault(document.AddressToPath.GetValueOrDefault(refAddresses[0]) ?? "") : null;
                if (referenced?.DimensionName is not null)
                {
                    dimIds[d] = referenced.DimensionId;
                    continue;
                }
                var wanted = $"dim_{d}_{dataset.Dimensions[d]}";
                var found = dimensions.FindIndex(x => x.Length == dataset.Dimensions[d] && x.Name == wanted);
                if (found < 0)
                {
                    found = dimensions.Count;
                    dimensions.Add(new NcDimension(UniqueName(dimensionNames, wanted),
                        checked((int)dataset.Dimensions[d])));
                }
                dimIds[d] = found;
            }
            var isCoordinate = byScale?.HasName == true && byScale.IsCoordinate && dataset.Dimensions.Length == 1;
            // Phony dimension scales (netCDF-4 internal) back a dimension but are not user-facing variables.
            if (dataset.AttributeText("NAME").StartsWith("This is a netCDF dimension", StringComparison.OrdinalIgnoreCase))
                continue;
            var name = isCoordinate ? byScale!.DimensionName!
                : UniqueName(variableNames, MakeVariableName(dataset.Path));
            if (isCoordinate)
                variableNames.Add(name);
            var type = ChooseType(dataset.Values);
            var variable = new NcVariable(name, isCoordinate ? [byScale!.DimensionId] : dimIds,
                type, ConvertData(dataset.Values, type));
            AddAttributes(variable.Attributes, dataset, variableType: type);
            if (name != dataset.Path.TrimStart('/').Replace('/', '_'))
                variable.Attributes.Add(NcAttribute.String("hdf5_path", dataset.Path));
            variables.Add(variable);
        }
        var globals = new List<NcAttribute>();
        foreach (var attribute in document.RootAttributes)
            AddAttribute(globals, attribute, null);
        if (!globals.Any(a => a.Name == "Conventions"))
            globals.Add(NcAttribute.String("Conventions", "CF-1.8"));
        globals.Add(NcAttribute.String("Filee_converter", "Filee HDF to NetCDF"));
        if (document.Skipped.Count > 0)
            globals.Add(NcAttribute.String("Filee_skipped", string.Join("; ", document.Skipped)));
        if (document.Groups.Count > 0)
            globals.Add(NcAttribute.String("hdf5_groups", string.Join(" ", document.Groups)));
        _ = inputPath;
        NetCdf3Writer.Write(output, dimensions, globals, variables);
    }

    private static Dictionary<string, ScaleInfo> BuildScales(HdfDocument document)
    {
        var scales = new Dictionary<string, ScaleInfo>(StringComparer.Ordinal);
        foreach (var dataset in document.Datasets)
        {
            var cls = dataset.AttributeText("CLASS");
            var ncName = dataset.AttributeText("NAME");
            var isPhony = ncName.StartsWith("This is a netCDF dimension", StringComparison.OrdinalIgnoreCase);
            if (cls.Equals("DIMENSION_SCALE", StringComparison.OrdinalIgnoreCase))
            {
                var dimIdText = dataset.AttributeText("_Netcdf4Dimid");
                var fallback = int.TryParse(dimIdText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
                    ? $"dim_{id}" : $"dim_{dataset.Dimensions.FirstOrDefault()}";
                scales[dataset.Path] = new ScaleInfo(isPhony ? fallback : ncName,
                    dataset.Dimensions.Length > 0 ? dataset.Dimensions[0] : 1,
                    !isPhony, dataset.Dimensions.Length == 1);
            }
            else
                scales[dataset.Path] = new ScaleInfo("", 0, false, false);
        }
        foreach (var dataset in document.Datasets)
        {
            var scale = scales[dataset.Path];
            if (scale.HasName || dataset.DimensionScaleAddresses is not { } addresses)
                continue;
            scale.ReferenceAddresses = addresses;
        }
        return scales;
    }

    private static void AddAttributes(List<NcAttribute> target, HdfDataset dataset, int variableType)
    {
        foreach (var attribute in dataset.Attributes)
            AddAttribute(target, attribute, variableType);
    }

    private static void AddAttribute(List<NcAttribute> target, HdfDecodedAttribute attribute, int? variableType)
    {
        if (InternalAttributes.Contains(attribute.Name))
            return;
        if (attribute.Type.IsString || attribute.Values is null)
        {
            target.Add(NcAttribute.String(attribute.Name, attribute.Text));
            return;
        }
        var numbers = attribute.Values.AsDoubles();
        var attrType = variableType is not null && attribute.Name == "_FillValue"
            ? variableType.Value : NcAttributeType(attribute.Type, numbers);
        target.Add(new NcAttribute(attribute.Name, attrType, Numbers: numbers));
    }

    private static int NcAttributeType(HdfDataType type, double[] values)
    {
        if (type.IsFloat)
            return values.All(v => double.IsNaN(v) || v is >= float.MinValue and <= float.MaxValue)
                ? NetCdf3Writer.NcFloat : NetCdf3Writer.NcDouble;
        if (values.All(v => v == Math.Truncate(v) && v is >= int.MinValue and <= int.MaxValue))
            return NetCdf3Writer.NcInt;
        return NetCdf3Writer.NcDouble;
    }

    private static int ChooseType(HdfValues values)
    {
        if (values.Doubles is not null)
            return values.Kind == HdfElementKind.Float32
                && values.Doubles.All(v => double.IsNaN(v) || double.IsInfinity(v) ||
                                           v is >= float.MinValue and <= float.MaxValue)
                ? NetCdf3Writer.NcFloat : NetCdf3Writer.NcDouble;
        if (values.Unsigned is not null)
            return values.Unsigned.All(v => v <= int.MaxValue) ? NetCdf3Writer.NcInt : NetCdf3Writer.NcDouble;
        var signed = values.Signed ?? [];
        return values.Kind switch
        {
            HdfElementKind.Int8 => NetCdf3Writer.NcByte,
            HdfElementKind.UInt8 => signed.Length > 0 && signed.Max() > sbyte.MaxValue
                ? NetCdf3Writer.NcShort : NetCdf3Writer.NcByte,
            HdfElementKind.Int16 => NetCdf3Writer.NcShort,
            HdfElementKind.UInt16 => signed.Length > 0 && signed.Max() > short.MaxValue
                ? NetCdf3Writer.NcInt : NetCdf3Writer.NcShort,
            HdfElementKind.Int64 => NetCdf3Writer.NcDouble,
            _ => NetCdf3Writer.NcInt,
        };
    }

    private static Array ConvertData(HdfValues values, int ncType)
    {
        if (ncType == NetCdf3Writer.NcFloat)
            return Array.ConvertAll(values.AsDoubles(), v => (float)v);
        if (ncType == NetCdf3Writer.NcDouble)
            return values.AsDoubles();
        var source = values.Signed ?? Array.ConvertAll(values.Unsigned ?? [], v => (long)v);
        return ncType switch
        {
            NetCdf3Writer.NcByte => Array.ConvertAll(source, v => unchecked((sbyte)v)),
            NetCdf3Writer.NcShort => Array.ConvertAll(source, v => unchecked((short)v)),
            NetCdf3Writer.NcInt => Array.ConvertAll(source, v => unchecked((int)v)),
            _ => Array.ConvertAll(source, v => (double)v),
        };
    }

    private static string MakeVariableName(string path)
    {
        var name = path.TrimStart('/').Replace('/', '_');
        var clean = new string(name.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
        return clean.Length == 0 || char.IsDigit(clean[0]) ? "data_" + clean : clean;
    }

    private static string UniqueName(HashSet<string> used, string wanted)
    {
        var candidate = wanted;
        for (var i = 2; !used.Add(candidate); i++)
            candidate = wanted + "_" + i.ToString(CultureInfo.InvariantCulture);
        return candidate;
    }

    private sealed class ScaleInfo
    {
        public ScaleInfo(string name, long length, bool hasName, bool isCoordinate)
        {
            Name = name;
            Length = length;
            HasName = hasName;
            IsCoordinate = isCoordinate;
        }

        public string Name { get; }
        public long Length { get; }
        public bool HasName { get; }
        public bool IsCoordinate { get; }
        public string? DimensionName { get; set; }
        public int DimensionId { get; set; }
        public List<long[]>? ReferenceAddresses { get; set; }
    }
}
