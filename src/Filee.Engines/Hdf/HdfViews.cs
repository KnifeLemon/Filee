// Table, JSON and heatmap views of HDF5 datasets: CSV for a 2D numeric grid, JSON for structure and
// metadata with value samples, PNG for a colormapped picture of the first 2D numeric field.

using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Filee.Engines.Hdf;

internal static class HdfViews
{
    private const int MaxCsvRows = 65536;
    private const int MaxCsvColumns = 4096;

    public static void WriteCsv(HdfDocument document, string path, CancellationToken cancellationToken)
    {
        var dataset = document.Datasets
            .Where(d => d.Values is not null && d.Dimensions.Length is 1 or 2 && d.Dimensions.All(x => x > 0))
            .OrderByDescending(d => d.Dimensions.Length == 2 ? d.ElementCount : 0)
            .FirstOrDefault();
        using var writer = new StreamWriter(path, false, new UTF8Encoding(false));
        if (dataset?.Values is null)
        {
            writer.WriteLine("path,dimensions,type");
            foreach (var d in document.Datasets)
                writer.WriteLine($"{Csv(d.Path)},{Csv(string.Join("x", d.Dimensions))},{Csv(d.Type.Kind.ToString())}");
            return;
        }
        var rows = dataset.Dimensions.Length == 2 ? dataset.Dimensions[0] : 1;
        var cols = dataset.Dimensions.Length == 2 ? dataset.Dimensions[1] : dataset.Dimensions[0];
        if (rows > MaxCsvRows || cols > MaxCsvColumns)
            throw new InvalidDataException("HDF5: dataset too large for a CSV table.");
        var values = dataset.Values.AsDoubles();
        for (var r = 0; r < rows; r++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var c = 0; c < cols; c++)
            {
                if (c > 0)
                    writer.Write(',');
                var value = values[r * cols + c];
                if (!double.IsNaN(value) && !double.IsInfinity(value))
                    writer.Write(value.ToString("G17", CultureInfo.InvariantCulture));
            }
            writer.WriteLine();
        }
    }

    public static void WriteJson(HdfDocument document, string inputPath, string path,
        CancellationToken cancellationToken)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteString("file", Path.GetFileName(inputPath));
        writer.WritePropertyName("attributes");
        WriteAttributes(writer, document.RootAttributes);
        writer.WritePropertyName("groups");
        writer.WriteStartArray();
        foreach (var group in document.Groups)
            writer.WriteStringValue(group);
        writer.WriteEndArray();
        writer.WritePropertyName("datasets");
        writer.WriteStartArray();
        foreach (var dataset in document.Datasets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            writer.WriteStartObject();
            writer.WriteString("path", dataset.Path);
            writer.WriteString("type", dataset.Type.Kind.ToString());
            writer.WritePropertyName("dimensions");
            writer.WriteStartArray();
            foreach (var dim in dataset.Dimensions)
                writer.WriteNumberValue(dim);
            writer.WriteEndArray();
            writer.WriteString("fillValue", dataset.FillValue is { Length: > 0 }
                ? HdfValueDecoder.ElementToDouble(dataset.FillValue, 0, dataset.Type)
                    .ToString("G17", CultureInfo.InvariantCulture) : null);
            if (dataset.SkipReason is not null)
                writer.WriteString("skipped", dataset.SkipReason);
            writer.WritePropertyName("attributes");
            WriteAttributes(writer, dataset.Attributes);
            if (dataset.Values is not null)
            {
                var values = dataset.Values.AsDoubles();
                var samples = Math.Min(values.Length, 64);
                writer.WritePropertyName("sample");
                writer.WriteStartArray();
                for (var i = 0; i < samples; i++)
                    if (double.IsNaN(values[i]) || double.IsInfinity(values[i]))
                        writer.WriteNullValue();
                    else
                        writer.WriteNumberValue(values[i]);
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    public static void WritePng(HdfDocument document, string path, CancellationToken cancellationToken)
    {
        var dataset = document.Datasets
            .Where(d => d.Values is not null && d.Dimensions.Length == 2
                        && d.Dimensions[0] > 0 && d.Dimensions[1] > 0)
            .OrderByDescending(d => d.ElementCount)
            .FirstOrDefault() ?? throw new InvalidDataException("HDF5: no 2D numeric dataset to render.");
        var rows = checked((int)dataset.Dimensions[0]);
        var cols = checked((int)dataset.Dimensions[1]);
        if (rows > 4096 || cols > 4096)
            throw new InvalidDataException("HDF5: 2D dataset too large for a PNG preview.");
        var values = dataset.Values!.AsDoubles();
        var fill = dataset.FillDefined && dataset.FillValue is { Length: > 0 }
            ? HdfValueDecoder.ElementToDouble(dataset.FillValue, 0, dataset.Type)
            : double.NaN;
        var missing = double.NaN;
        foreach (var name in new[] { "_FillValue", "missing_value" })
            if (dataset.Attributes.FirstOrDefault(a => a.Name == name)?.Values is { } valuesAttr
                && valuesAttr.AsDoubles() is { Length: > 0 } numbers)
                missing = numbers[0];
        bool IsMissing(double v) =>
            double.IsNaN(v) || double.IsInfinity(v) || v == fill || v == missing || Math.Abs(v) > 1e15;
        var min = double.MaxValue;
        var max = double.MinValue;
        foreach (var v in values)
        {
            if (IsMissing(v))
                continue;
            if (v < min) min = v;
            if (v > max) max = v;
        }
        if (min > max)
        {
            min = 0;
            max = 1;
        }
        var rgb = new byte[rows * cols * 3];
        for (var i = 0; i < values.Length; i++)
        {
            var v = values[i];
            var (r, g, b) = IsMissing(v) || max == min
                ? ((byte)48, (byte)48, (byte)64)
                : Colormap((v - min) / (max - min));
            rgb[i * 3] = r;
            rgb[i * 3 + 1] = g;
            rgb[i * 3 + 2] = b;
        }
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        WritePngFile(stream, cols, rows, rgb, cancellationToken);
    }

    private static (byte, byte, byte) Colormap(double t)
    {
        t = Math.Clamp(t, 0, 1);
        // Viridis-like perceptual ramp.
        double r = 0.277 + t * (-0.330 + t * (1.260 - t * 1.120));
        double g = 0.005 + t * (1.560 + t * (-2.890 + t * 1.330));
        double b = 0.330 + t * (0.720 + t * (-4.190 + t * 3.140));
        return ((byte)(Math.Clamp(r, 0, 1) * 255), (byte)(Math.Clamp(g, 0, 1) * 255),
            (byte)(Math.Clamp(b, 0, 1) * 255));
    }

    private static void WritePngFile(Stream stream, int width, int height, byte[] rgb,
        CancellationToken cancellationToken)
    {
        stream.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        using var header = new MemoryStream();
        BigEndian(header, width);
        BigEndian(header, height);
        header.Write([8, 2, 0, 0, 0]);
        Chunk(stream, "IHDR", header.ToArray());
        using var raw = new MemoryStream();
        for (var y = 0; y < height; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            raw.WriteByte(0);
            raw.Write(rgb, y * width * 3, width * 3);
        }
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(raw.ToArray());
        Chunk(stream, "IDAT", compressed.ToArray());
        Chunk(stream, "IEND", []);
    }

    private static void Chunk(Stream stream, string type, byte[] data)
    {
        BigEndian(stream, data.Length);
        var bytes = Encoding.ASCII.GetBytes(type);
        stream.Write(bytes);
        stream.Write(data);
        BigEndian(stream, unchecked((int)Crc32(bytes.Concat(data).ToArray())));
    }

    private static void BigEndian(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }

    private static uint Crc32(byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
                crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xEDB88320u : 0);
        }
        return ~crc;
    }

    private static void WriteAttributes(Utf8JsonWriter writer, IEnumerable<HdfDecodedAttribute> attributes)
    {
        writer.WriteStartObject();
        foreach (var attribute in attributes)
            if (attribute.Type.IsString || attribute.Values is null)
                writer.WriteString(attribute.Name, attribute.Text);
            else
            {
                writer.WritePropertyName(attribute.Name);
                var values = attribute.Values.AsDoubles();
                if (values.Length == 1 && attribute.Dimensions.Length == 0)
                {
                    if (double.IsNaN(values[0]) || double.IsInfinity(values[0]))
                        writer.WriteNullValue();
                    else
                        writer.WriteNumberValue(values[0]);
                }
                else
                {
                    writer.WriteStartArray();
                    foreach (var v in values)
                        if (double.IsNaN(v) || double.IsInfinity(v))
                            writer.WriteNullValue();
                        else
                            writer.WriteNumberValue(v);
                    writer.WriteEndArray();
                }
            }
        writer.WriteEndObject();
    }

    private static string Csv(string value) =>
        value.Contains(',') || value.Contains('"') ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
}
