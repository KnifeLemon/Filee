// Rasterizes OneNote ink strokes into a transparent PNG picture.

using System.Buffers.Binary;
using System.IO.Compression;

namespace Filee.Engines.OneNote;

/// <summary>Rasterizes OneNote ink strokes into a transparent PNG overlay.</summary>
internal static class OneNoteInkRenderer
{
    private const double Dpi = 144.0;
    private const int MaxDimension = 2400;
    private const double InkUnitsPerMm = 100.0;

    private static readonly uint[] CrcTable = BuildCrcTable();

    public static byte[]? Render(OneNoteInk ink)
    {
        if (ink.Strokes.Count == 0)
            return null;
        var widthMm = Math.Max(0.5, ink.Width / InkUnitsPerMm);
        var heightMm = Math.Max(0.5, ink.Height / InkUnitsPerMm);
        var pixelsPerMm = Dpi / 25.4;
        var longest = Math.Max(widthMm, heightMm);
        if (longest * pixelsPerMm > MaxDimension)
            pixelsPerMm = MaxDimension / longest;
        var width = Math.Clamp((int)Math.Ceiling(widthMm * pixelsPerMm) + 2, 1, MaxDimension + 2);
        var height = Math.Clamp((int)Math.Ceiling(heightMm * pixelsPerMm) + 2, 1, MaxDimension + 2);
        var stride = width * 4;
        var canvas = new byte[stride * height];
        var coverage = new float[width * height];
        var touched = new List<int>();
        var unitToPixel = pixelsPerMm / InkUnitsPerMm;

        foreach (var stroke in ink.Strokes)
        {
            if (stroke.Points.Count == 0)
                continue;
            var (red, green, blue) = ParseColor(stroke.Color);
            var alphaScale = stroke.Alpha / 255f;
            var radius = Math.Max(0.5, stroke.Diameter * unitToPixel / 2.0);
            touched.Clear();
            if (stroke.Points.Count == 1)
            {
                var point = ToPixel(stroke.Points[0], ink, unitToPixel);
                Accumulate(point.X, point.Y, point.X, point.Y, radius, width, height, coverage, touched);
            }
            else
            {
                for (var index = 1; index < stroke.Points.Count; index++)
                {
                    var from = ToPixel(stroke.Points[index - 1], ink, unitToPixel);
                    var to = ToPixel(stroke.Points[index], ink, unitToPixel);
                    Accumulate(from.X, from.Y, to.X, to.Y, radius, width, height, coverage, touched);
                }
            }
            foreach (var index in touched)
            {
                var alpha = coverage[index] * alphaScale;
                coverage[index] = 0;
                if (alpha <= 0)
                    continue;
                Blend(canvas, index * 4, red, green, blue, alpha);
            }
        }
        return EncodePng(canvas, width, height);
    }

    private static (float X, float Y) ToPixel(OneNoteInkPoint point, OneNoteInk ink, double unitToPixel) =>
        ((float)((point.X - ink.Left) * unitToPixel) + 1f, (float)((point.Y - ink.Top) * unitToPixel) + 1f);

    private static void Accumulate(float ax, float ay, float bx, float by, double radius,
        int width, int height, float[] coverage, List<int> touched)
    {
        var minX = Math.Max(0, (int)Math.Floor(Math.Min(ax, bx) - radius - 0.5));
        var maxX = Math.Min(width - 1, (int)Math.Ceiling(Math.Max(ax, bx) + radius + 0.5));
        var minY = Math.Max(0, (int)Math.Floor(Math.Min(ay, by) - radius - 0.5));
        var maxY = Math.Min(height - 1, (int)Math.Ceiling(Math.Max(ay, by) + radius + 0.5));
        if (minX > maxX || minY > maxY)
            return;
        var dx = bx - ax;
        var dy = by - ay;
        var lengthSquared = dx * dx + dy * dy;
        for (var y = minY; y <= maxY; y++)
        {
            var py = y + 0.5f;
            for (var x = minX; x <= maxX; x++)
            {
                var px = x + 0.5f;
                double distanceSquared;
                if (lengthSquared <= 1e-6)
                {
                    var ex = px - ax;
                    var ey = py - ay;
                    distanceSquared = ex * ex + ey * ey;
                }
                else
                {
                    var t = ((px - ax) * dx + (py - ay) * dy) / lengthSquared;
                    t = Math.Clamp(t, 0f, 1f);
                    var cx = ax + t * dx;
                    var cy = ay + t * dy;
                    var ex = px - cx;
                    var ey = py - cy;
                    distanceSquared = ex * ex + ey * ey;
                }
                var distance = Math.Sqrt(distanceSquared);
                var value = (float)Math.Clamp(radius + 0.5 - distance, 0.0, 1.0);
                if (value <= 0)
                    continue;
                var index = y * width + x;
                if (coverage[index] == 0)
                    touched.Add(index);
                if (value > coverage[index])
                    coverage[index] = value;
            }
        }
    }

    private static void Blend(byte[] canvas, int offset, float red, float green, float blue, float alpha)
    {
        var dstA = canvas[offset + 3] / 255f;
        var outA = alpha + dstA * (1f - alpha);
        if (outA <= 0)
            return;
        for (var channel = 0; channel < 3; channel++)
        {
            var source = channel == 0 ? red : channel == 1 ? green : blue;
            var destination = canvas[offset + channel] / 255f;
            var value = (source * alpha + destination * dstA * (1f - alpha)) / outA;
            canvas[offset + channel] = (byte)Math.Clamp((int)Math.Round(value * 255f), 0, 255);
        }
        canvas[offset + 3] = (byte)Math.Clamp((int)Math.Round(outA * 255f), 0, 255);
    }

    private static (float Red, float Green, float Blue) ParseColor(string color)
    {
        if (color.Length == 7 && color[0] == '#' &&
            uint.TryParse(color.AsSpan(1), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var rgb))
        {
            return (((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f);
        }
        return (0f, 0f, 0f);
    }

    private static byte[] EncodePng(byte[] pixels, int width, int height)
    {
        using var output = new MemoryStream();
        output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)height);
        header[8] = 8;
        header[9] = 6;
        WriteChunk(output, "IHDR", header);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[1 + width * 4];
            row[0] = 0;
            for (var y = 0; y < height; y++)
            {
                Buffer.BlockCopy(pixels, y * width * 4, row, 1, width * 4);
                zlib.Write(row, 0, row.Length);
            }
        }
        WriteChunk(output, "IDAT", compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static void WriteChunk(Stream stream, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        stream.Write(length);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);
        var crc = UpdateCrc(UpdateCrc(0xFFFFFFFF, typeBytes), data) ^ 0xFFFFFFFF;
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }

    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var value in data)
            crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < 256; index++)
        {
            var value = index;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320 ^ (value >> 1) : value >> 1;
            table[index] = value;
        }
        return table;
    }
}
