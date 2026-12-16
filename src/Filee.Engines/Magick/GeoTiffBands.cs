// Lossless GeoTIFF band splitting and stacking (#155): splits a multi-band GeoTIFF into one single-band GeoTIFF per
// band (keeping exact sample bits, sample type, georeferencing tags and GDAL_NODATA while dropping per-band
// GDAL_METADATA) and stacks two or more matching GeoTIFFs, in order, into one multi-band GeoTIFF.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;

namespace Filee.Engines.Magick;

/// <summary>Splits multi-band GeoTIFFs into single-band files and stacks matching GeoTIFFs into one multi-band file.</summary>
internal static class GeoTiffBands
{
    /// <summary>Largest accepted band count in one stacked GeoTIFF.</summary>
    internal const int MaxBands = 64;

    /// <summary>Largest accepted band count when splitting one GeoTIFF (covers hyperspectral rasters).</summary>
    internal const int MaxSplitBands = 512;

    // Resolution tags (DPI) mean nothing for a georeferenced raster whose ground scale comes from GeoTIFF tags.
    private const int DefaultDpi = 72;

    private const ushort GtCitationGeoKey = 1026;
    private const ushort GeogCitationGeoKey = 2049;
    private const ushort PcsCitationGeoKey = 3073;

    private enum GeoKeyValueKind { Short, Double, Ascii }

    private readonly record struct GeoKeyValue(GeoKeyValueKind Kind, ushort[]? Shorts, double[]? Doubles, string? Ascii)
    {
        public static GeoKeyValue FromShorts(ushort[] values) => new(GeoKeyValueKind.Short, values, null, null);
        public static GeoKeyValue FromDoubles(double[] values) => new(GeoKeyValueKind.Double, null, values, null);
        public static GeoKeyValue FromAscii(string value) => new(GeoKeyValueKind.Ascii, null, null, value);

        public bool Matches(GeoKeyValue other)
        {
            if (Kind != other.Kind)
                return false;
            return Kind switch
            {
                GeoKeyValueKind.Short => Shorts.AsSpan().SequenceEqual(other.Shorts),
                GeoKeyValueKind.Double => DoublesMatchAll(Doubles!, other.Doubles!),
                GeoKeyValueKind.Ascii => string.Equals(Ascii, other.Ascii, StringComparison.Ordinal),
                _ => false,
            };
        }
    }

    /// <summary>
    /// Splits one multi-band GeoTIFF into one single-band GeoTIFF per band (<c>_b1.tiff</c>, <c>_b2.tiff</c>, …),
    /// writing every band to a sibling temp file first and moving them into place only once all bands succeed.
    /// </summary>
    /// <exception cref="ConversionRefusedException">
    /// The input is not a supported classic GeoTIFF or has only one band.
    /// </exception>
    public static IReadOnlyList<string> Split(
        ConversionStep step,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        if (step.From != "tiff")
            throw new ConversionRefusedException("error.raster_bands_not_geotiff");

        var raster = GeoTiff.TryReadRaw(step.InputPath, cancellationToken, maxBands: MaxSplitBands);
        if (raster is null)
            throw new ConversionRefusedException("error.raster_bands_not_geotiff");
        if (raster.Bands.Length < 2)
            throw new ConversionRefusedException("error.raster_needs_several_bands", raster.Bands.Length.ToString(CultureInfo.InvariantCulture));

        progress?.Report(0.3);

        var planned = new List<(int Band, string Output, string Temp)>(raster.Bands.Length);
        for (var i = 0; i < raster.Bands.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var output = step.Output.Allocate("tiff", $"_b{i + 1}");
            if (output is null)
                continue;
            var directory = Path.GetDirectoryName(Path.GetFullPath(output))!;
            var temp = Path.Combine(directory, $".{Path.GetFileName(output)}.{Guid.NewGuid():N}.tmp");
            planned.Add((i, output, temp));
        }
        if (planned.Count == 0)
            return [];

        try
        {
            for (var k = 0; k < planned.Count; k++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (band, _, temp) = planned[k];
                TiffWriter.Write(temp, [raster.Bands[band]], raster.Width, raster.Height, raster.Kind,
                    step.Preset.Image.TiffCompression, DefaultDpi, raster.GeoTags, cancellationToken);
                progress?.Report(0.3 + 0.65 * (k + 1) / planned.Count);
            }

            cancellationToken.ThrowIfCancellationRequested();
            foreach (var (_, output, temp) in planned)
                File.Move(temp, output, overwrite: true);
        }
        finally
        {
            foreach (var (_, _, temp) in planned)
                TryDelete(temp);
        }

        progress?.Report(1);
        return [.. planned.Select(p => p.Output)];
    }

    /// <summary>
    /// Stacks two or more GeoTIFFs, in order, into one multi-band GeoTIFF carrying the first file's GeoTIFF tags.
    /// Reads and validates every input before writing anything, then writes atomically via a sibling temp file.
    /// </summary>
    /// <exception cref="ConversionRefusedException">
    /// Fewer than two inputs, a non-GeoTIFF input, mismatched dimensions, sample type, georeferencing grid, or
    /// <c>GDAL_NODATA</c>, or more than <see cref="MaxBands"/> bands / <see cref="GeoTiff.MaxSamples"/> total samples.
    /// </exception>
    public static void Stack(
        IReadOnlyList<string> inputPaths,
        string outputPath,
        ImageOptions options,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        if (inputPaths.Count < 2)
            throw new ConversionRefusedException("error.raster_stack_needs_two");

        GeoRawRaster? first = null;
        string? firstNoData = null;
        long bytesAlreadyRead = 0;
        var stackedBands = new List<byte[]>();

        for (var i = 0; i < inputPaths.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remainingBands = MaxBands - stackedBands.Count;
            var remainingBytes = GeoTiff.MaxRawBytes - bytesAlreadyRead;
            if (remainingBands <= 0)
                throw new ConversionRefusedException("error.raster_too_many_bands", (stackedBands.Count + 1).ToString(CultureInfo.InvariantCulture));
            if (remainingBytes <= 0)
                throw new ConversionRefusedException("error.raster_too_many_bands", $"{first!.Width}×{first.Height}×{stackedBands.Count + 1}");

            var path = inputPaths[i];
            GeoRawRaster? raster;
            try
            {
                raster = GeoTiff.TryReadRaw(path, cancellationToken, maxBytes: remainingBytes, maxBands: remainingBands);
            }
            catch (ConversionRefusedException ex) when (ex.ErrorKey == "error.raster_too_many_bands" && stackedBands.Count > 0)
            {
                throw WithCumulativeBandCount(ex, stackedBands.Count);
            }

            if (raster is null)
                throw new ConversionRefusedException("error.raster_bands_not_geotiff", Path.GetFileName(path));

            if (first is null)
            {
                first = raster;
                firstNoData = ReadNoDataText(first.GeoTags);
            }
            else
            {
                if (raster.Width != first.Width || raster.Height != first.Height)
                    throw new ConversionRefusedException("error.raster_size_mismatch", $"{first.Width}×{first.Height} vs {raster.Width}×{raster.Height}");
                if (raster.Kind != first.Kind)
                    throw new ConversionRefusedException("error.raster_type_mismatch", $"{first.Kind} vs {raster.Kind}");
                if (!GridsMatch(first.GeoTags, raster.GeoTags))
                    throw new ConversionRefusedException("error.raster_grid_mismatch", Path.GetFileName(path));
                if (!CrsMatch(first.GeoTags, raster.GeoTags))
                    throw new ConversionRefusedException("error.raster_crs_mismatch", Path.GetFileName(path));

                var otherNoData = ReadNoDataText(raster.GeoTags);
                if (!NoDataMatches(firstNoData, otherNoData))
                {
                    var detail = firstNoData is not null && otherNoData is not null
                        ? $"{firstNoData} vs {otherNoData}"
                        : Path.GetFileName(path);
                    throw new ConversionRefusedException("error.raster_nodata_mismatch", detail);
                }
            }

            foreach (var band in raster.Bands)
                bytesAlreadyRead += band.LongLength;
            stackedBands.AddRange(raster.Bands);
            progress?.Report(0.6 * (i + 1) / inputPaths.Count);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        var temp = Path.Combine(directory, $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            TiffWriter.Write(temp, stackedBands, first!.Width, first.Height, first.Kind,
                options.TiffCompression, DefaultDpi, first.GeoTags, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, outputPath, overwrite: true);
        }
        finally
        {
            TryDelete(temp);
        }

        progress?.Report(1);
    }

    private static ConversionRefusedException WithCumulativeBandCount(ConversionRefusedException ex, int bandsSoFar)
    {
        if (ex.Detail is null)
            return ex;
        if (int.TryParse(ex.Detail, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fileBands))
            return new ConversionRefusedException("error.raster_too_many_bands", (bandsSoFar + fileBands).ToString(CultureInfo.InvariantCulture));
        var lastTimes = ex.Detail.LastIndexOf('×');
        if (lastTimes >= 0 && int.TryParse(ex.Detail[(lastTimes + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var budgetBands))
            return new ConversionRefusedException("error.raster_too_many_bands", $"{ex.Detail[..(lastTimes + 1)]}{bandsSoFar + budgetBands}");
        return ex;
    }

    private static bool CrsMatch(IReadOnlyList<TiffTag> a, IReadOnlyList<TiffTag> b)
    {
        if (!TryParseGeoKeys(a, out var keysA) || !TryParseGeoKeys(b, out var keysB))
            return false;
        if (keysA.Count != keysB.Count)
            return false;
        foreach (var (keyId, valueA) in keysA)
        {
            if (!keysB.TryGetValue(keyId, out var valueB) || !valueA.Matches(valueB))
                return false;
        }
        return true;
    }

    private static bool TryParseGeoKeys(IReadOnlyList<TiffTag> tags, out Dictionary<ushort, GeoKeyValue> keys)
    {
        keys = [];
        if (!TryFindTag(tags, GeoTiff.GeoKeyDirectoryTag, out var dirTag))
            return true;
        if ((dirTag.Value.Length & 1) != 0 || dirTag.Value.Length < 8)
            return false;

        var shortCount = dirTag.Value.Length / 2;
        var shorts = new ushort[shortCount];
        for (var i = 0; i < shortCount; i++)
            shorts[i] = BinaryPrimitives.ReadUInt16LittleEndian(dirTag.Value.AsSpan(i * 2, 2));

        // GeoTIFF 1.x header: KeyDirectoryVersion = 1, KeyRevision = 1, MinorRevision = x, NumberOfKeys.
        if (shorts[0] != 1 || shorts[1] != 1)
            return false;

        var keyCount = shorts[3];
        if (4L + (long)keyCount * 4 > shortCount)
            return false;

        var hasDoubleParams = TryFindTag(tags, GeoTiff.GeoDoubleParamsTag, out var doubleTag);
        var hasAsciiParams = TryFindTag(tags, GeoTiff.GeoAsciiParamsTag, out var asciiTag);

        keys = new Dictionary<ushort, GeoKeyValue>(keyCount);
        for (var k = 0; k < keyCount; k++)
        {
            var entry = 4 + k * 4;
            var keyId = shorts[entry];
            var location = shorts[entry + 1];
            var count = shorts[entry + 2];
            var valueOffset = shorts[entry + 3];

            GeoKeyValue resolved;
            if (location == 0)
            {
                if (count > 1)
                    return false;
                resolved = GeoKeyValue.FromShorts([valueOffset]);
            }
            else if (location == GeoTiff.GeoKeyDirectoryTag)
            {
                if ((long)valueOffset + count > shortCount)
                    return false;
                var values = new ushort[count];
                Array.Copy(shorts, valueOffset, values, 0, count);
                resolved = GeoKeyValue.FromShorts(values);
            }
            else if (location == GeoTiff.GeoDoubleParamsTag)
            {
                if (count == 0)
                {
                    resolved = GeoKeyValue.FromDoubles([]);
                }
                else
                {
                    if (!hasDoubleParams || (doubleTag.Value.Length & 7) != 0 || (long)valueOffset + count > doubleTag.Value.Length / 8)
                        return false;
                    var values = new double[count];
                    for (var j = 0; j < count; j++)
                        values[j] = BinaryPrimitives.ReadDoubleLittleEndian(doubleTag.Value.AsSpan((valueOffset + j) * 8, 8));
                    resolved = GeoKeyValue.FromDoubles(values);
                }
            }
            else if (location == GeoTiff.GeoAsciiParamsTag)
            {
                if (count == 0)
                {
                    resolved = GeoKeyValue.FromAscii("");
                }
                else
                {
                    if (!hasAsciiParams || (long)valueOffset + count > asciiTag.Value.Length)
                        return false;
                    var text = Encoding.ASCII.GetString(asciiTag.Value, valueOffset, count).TrimEnd('\0');
                    if (text.EndsWith('|'))
                        text = text[..^1];
                    resolved = GeoKeyValue.FromAscii(text);
                }
            }
            else
            {
                return false;
            }

            // Free-text citation keys differ across tools for the same CRS and do not affect georeferencing.
            if (keyId is GtCitationGeoKey or GeogCitationGeoKey or PcsCitationGeoKey)
                continue;
            if (!keys.TryAdd(keyId, resolved))
                return false;
        }

        return true;
    }

    private static bool DoublesMatchAll(double[] a, double[] b)
    {
        if (a.Length != b.Length)
            return false;
        for (var i = 0; i < a.Length; i++)
        {
            if (!DoublesMatch(a[i], b[i]))
                return false;
        }
        return true;
    }

    private static bool GridsMatch(IReadOnlyList<TiffTag> a, IReadOnlyList<TiffTag> b)
    {
        ReadOnlySpan<ushort> gridTags =
        [
            GeoTiff.ModelPixelScaleTag,
            GeoTiff.ModelTiepointTag,
            GeoTiff.ModelTransformationTag,
        ];

        foreach (var tag in gridTags)
        {
            var hasA = TryFindTag(a, tag, out var tagA);
            var hasB = TryFindTag(b, tag, out var tagB);
            if (!hasA && !hasB)
                continue;
            if (hasA != hasB)
                return false;
            if (tagA.Count != tagB.Count || tagA.Value.Length != tagB.Value.Length || (tagA.Value.Length & 7) != 0)
                return false;

            for (var i = 0; i < tagA.Value.Length; i += 8)
            {
                var va = BinaryPrimitives.ReadDoubleLittleEndian(tagA.Value.AsSpan(i, 8));
                var vb = BinaryPrimitives.ReadDoubleLittleEndian(tagB.Value.AsSpan(i, 8));
                if (!DoublesMatch(va, vb))
                    return false;
            }
        }
        return true;
    }

    private static bool DoublesMatch(double a, double b)
    {
        if (double.IsNaN(a) || double.IsNaN(b))
            return false;
        if (a == b)
            return true;
        var scale = Math.Max(Math.Abs(a), Math.Abs(b));
        return Math.Abs(a - b) <= Math.Max(1e-12, 1e-9 * scale);
    }

    private static string? ReadNoDataText(IReadOnlyList<TiffTag> tags)
    {
        if (!TryFindTag(tags, GeoTiff.GdalNoDataTag, out var tag))
            return null;
        var text = Encoding.ASCII.GetString(tag.Value).TrimEnd('\0').Trim();
        return text.Length == 0 ? null : text;
    }

    private static bool NoDataMatches(string? a, string? b)
    {
        if (a is null && b is null)
            return true;
        if (a is null || b is null)
            return false;
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            return true;
        if (double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var da)
            && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var db)
            && double.IsFinite(da) && double.IsFinite(db))
            return da == db;
        return false;
    }

    private static bool TryFindTag(IReadOnlyList<TiffTag> tags, ushort tagId, out TiffTag found)
    {
        for (var i = 0; i < tags.Count; i++)
        {
            if (tags[i].Tag == tagId)
            {
                found = tags[i];
                return true;
            }
        }
        found = default;
        return false;
    }

    private static void TryDelete(string path)
    {
        if (!File.Exists(path))
            return;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
