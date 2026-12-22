// Shadings (gradients) in gray, for PdfGrayscale: the geometry stays, the colour space becomes DeviceGray. A shading's
// function is replaced by one that gives the gray of its colours: stitched functions keep their pieces, so a sharp step
// between two colours stays sharp, and each piece is sampled through the colour space. Meshes without a function get
// their vertices' colours rewritten in the data.

using System.Buffers.Binary;
using Filee.Engines.Documents;
using Filee.Engines.Pdf.PostScript;
using PdfSharp.Pdf;

namespace Filee.Engines.Pdf;

internal static class PdfGrayShadings
{
    /// <summary>Samples of a piece with one input; per input of a function-based shading, which has two.</summary>
    private const int Samples = 512, SamplesPerInput = 129;

    /// <summary>Makes <paramref name="shading"/> gray; one that can't be read stays as it is, as no viewer draws it.</summary>
    public static void Convert(PdfDocument document, PdfDictionary shading)
    {
        try
        {
            var space = PdfColorSpace.Read(PdfObjects.Get(shading, "/ColorSpace"), null);
            if (space.Device == DeviceKind.Gray || space is PdfColorSpace.PatternSpace)
                return;
            var type = (int)PdfObjects.Number(shading, "/ShadingType", 0);
            PdfItem? function = null;
            byte[]? mesh = null;
            var bits = 0;
            double[]? decode = null;
            if (shading.Elements["/Function"] is { } old)
            {
                var domain = type == 1 ? PdfObjects.Numbers(shading, "/Domain") ?? [0, 1, 0, 1]
                    : type <= 3 ? PdfObjects.Numbers(shading, "/Domain") ?? [0, 1]
                    : PdfObjects.Numbers(shading, "/Decode") is { Length: >= 6 } range ? range[4..6] : [0, 1];
                function = Function(document, old, space, domain, 0);
            }
            else if (type is >= 4 and <= 7 && shading.Stream is not null)
            {
                (mesh, bits, decode) = Mesh(shading, type, space);
            }
            else
            {
                return;
            }

            var background = PdfObjects.Numbers(shading, "/Background");
            if (function is not null)
                shading.Elements["/Function"] = function;
            if (mesh is not null)
            {
                PdfGrayscale.SetData(shading, mesh);
                shading.Elements["/BitsPerComponent"] = new PdfInteger(bits);
                shading.Elements["/Decode"] = Array(document, decode!);
            }
            if (background is not null)
                shading.Elements["/Background"] = Array(document, [space.ToGray(background)]);
            shading.Elements["/ColorSpace"] = new PdfName("/DeviceGray");
        }
        catch (InvalidDataException)
        {
            // Damaged: left as it is.
        }
    }

    private static PdfArray Array(PdfDocument document, double[] values) =>
        new(document, [.. values.Select(v => (PdfItem)new PdfReal(Math.Round(v, 6)))]);

    // ───────────────────────── Functions ─────────────────────────

    /// <summary>A function to one gray value, for one (or an array of them) to the components of <paramref name="space"/>.</summary>
    private static PdfItem Function(PdfDocument document, PdfItem function, PdfColorSpace space, double[] domain, int depth)
    {
        if (depth <= 8 && PdfObjects.Resolve(function) is PdfDictionary stitched && PdfObjects.Number(stitched, "/FunctionType", -1) == 3
            && PdfObjects.Array(stitched, "/Functions") is { Elements.Count: > 0 } parts)
        {
            var copy = new PdfDictionary(document);
            foreach (var key in new[] { "/FunctionType", "/Domain", "/Bounds", "/Encode" })
            {
                if (stitched.Elements[key] is { } value)
                    copy.Elements[key] = value.Clone() is PdfItem own ? own : value;
            }
            var encode = PdfObjects.Numbers(stitched, "/Encode") ?? [];
            copy.Elements["/Functions"] = new PdfArray(document, [.. parts.Elements.Select((part, i) =>
                Function(document, part, space, 2 * i + 1 < encode.Length ? [Math.Min(encode[2 * i], encode[2 * i + 1]), Math.Max(encode[2 * i], encode[2 * i + 1])] : [0, 1], depth + 1))]);
            // Read once more, so a damaged one is found before the shading changes.
            _ = PdfFunction.Parse(copy);
            return copy;
        }

        var read = PdfFunction.Parse(function);
        if (read.Inputs is not (1 or 2) || domain.Length < 2 * read.Inputs)
            throw new InvalidDataException("A shading's function has an unusual number of inputs.");
        for (var i = 0; i < read.Inputs; i++)
        {
            if (domain[2 * i + 1] <= domain[2 * i])
                domain = [.. domain[..(2 * i)], domain[2 * i], domain[2 * i] + 1, .. domain[(2 * i + 2)..]];
        }
        int columns = read.Inputs == 1 ? Samples : SamplesPerInput, rows = read.Inputs == 1 ? 1 : SamplesPerInput;
        var data = new byte[columns * rows * 2];
        Span<double> x = stackalloc double[2];
        var components = new double[Math.Max(read.Outputs, space.Components)];
        for (var row = 0; row < rows; row++)
        {
            if (rows > 1)
                x[1] = domain[2] + (domain[3] - domain[2]) * row / (rows - 1);
            for (var column = 0; column < columns; column++)
            {
                x[0] = domain[0] + (domain[1] - domain[0]) * column / (columns - 1);
                read.Evaluate(x[..read.Inputs], components);
                var gray = space.ToGray(components.AsSpan(0, space.Components));
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan((row * columns + column) * 2), (ushort)Math.Round(Math.Clamp(double.IsFinite(gray) ? gray : 0, 0, 1) * 65_535));
            }
        }
        var sampled = new PdfDictionary(document);
        sampled.CreateStream([]);
        sampled.Elements["/FunctionType"] = new PdfInteger(0);
        sampled.Elements["/Domain"] = Array(document, domain[..(2 * read.Inputs)]);
        sampled.Elements["/Range"] = Array(document, [0, 1]);
        sampled.Elements["/Size"] = read.Inputs == 1 ? new PdfArray(document, new PdfInteger(columns)) : new PdfArray(document, new PdfInteger(columns), new PdfInteger(rows));
        sampled.Elements["/BitsPerSample"] = new PdfInteger(16);
        PdfGrayscale.SetData(sampled, data);
        document.Internals.AddObject(sampled);
        return sampled.Reference!;
    }

    // ───────────────────────── Meshes ─────────────────────────

    /// <summary>A mesh's data with one gray component a vertex, that component's bits and the new Decode array.</summary>
    private static (byte[] Data, int Bits, double[] Decode) Mesh(PdfDictionary shading, int type, PdfColorSpace space)
    {
        var coordinate = (int)PdfObjects.Number(shading, "/BitsPerCoordinate", 0);
        var component = (int)PdfObjects.Number(shading, "/BitsPerComponent", 0);
        var flag = type == 5 ? 0 : (int)PdfObjects.Number(shading, "/BitsPerFlag", 0);
        var decode = PdfObjects.Numbers(shading, "/Decode") ?? [];
        var n = space.Components;
        if (coordinate is < 1 or > 32 || component is < 1 or > 16 || flag is < 0 or > 8 || (type != 5 && flag == 0) || decode.Length < 4 + 2 * n)
            throw new InvalidDataException("A mesh shading's data is laid out unusually.");
        // Vertices without padding stay so: writers and readers differ on padding a lattice's.
        var bits = new[] { 8, 12, 16 }.FirstOrDefault(b => (flag + 2 * coordinate + b) % 8 == 0, 8);
        var data = PdfStreams.Decode(shading, DocumentLimits.Default.MaxPdfStreamBytes);
        var input = new BitReader(data);
        var output = new BitWriter(data.Length);
        var values = new double[n];
        while (input.Left >= flag + 2 * coordinate + n * component)
        {
            // A triangle's vertex; or a patch with all its points and corners, or with those the last patch doesn't share.
            var (points, colors) = (1, 1);
            if (flag > 0)
            {
                var edge = input.Read(flag);
                output.Write(edge, flag);
                if (type >= 6)
                    (points, colors) = ((edge & 3) == 0 ? type == 6 ? 12 : 16 : type == 6 ? 8 : 12, (edge & 3) == 0 ? 4 : 2);
            }
            if (input.Left < 2L * points * coordinate + (long)colors * n * component)
                break;
            for (var i = 0; i < 2 * points; i++)
                output.Write(input.Read(coordinate), coordinate);
            for (var i = 0; i < colors; i++)
            {
                for (var c = 0; c < n; c++)
                    values[c] = decode[4 + 2 * c] + input.Read(component) / (double)((1L << component) - 1) * (decode[5 + 2 * c] - decode[4 + 2 * c]);
                output.Write((uint)Math.Round(Math.Clamp(space.ToGray(values), 0, 1) * ((1 << bits) - 1)), bits);
            }
            input.Align();
            output.Align();
        }
        return (output.ToArray(), bits, [.. decode[..4], 0, 1]);
    }

    private sealed class BitReader(byte[] data)
    {
        private long _at;

        public long Left => data.LongLength * 8 - _at;

        public uint Read(int bits)
        {
            uint value = 0;
            for (var i = 0; i < bits; i++, _at++)
                value = value << 1 | (uint)(data[_at >> 3] >> (7 - (int)(_at & 7)) & 1);
            return value;
        }

        public void Align() => _at = (_at + 7) & ~7L;
    }

    private sealed class BitWriter(int capacity)
    {
        private readonly MemoryStream _output = new(capacity);
        private int _byte, _count;

        public void Write(uint value, int bits)
        {
            for (var i = bits - 1; i >= 0; i--)
            {
                _byte = _byte << 1 | (int)(value >> i & 1);
                if (++_count == 8)
                    Flush();
            }
        }

        public void Align()
        {
            while (_count > 0)
                Write(0, 1);
        }

        private void Flush()
        {
            _output.WriteByte((byte)_byte);
            (_byte, _count) = (0, 0);
        }

        public byte[] ToArray() => _output.ToArray();
    }
}
