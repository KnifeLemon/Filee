// Shortens the numbers of the paths in page and form content streams (#2405). Drawings exported from design programs
// write their curves with 4 to 6 decimals, which can be 80% of a PDF that holds hardly a picture. Only the coordinates
// of path operators (m l c v y re) are rounded, to a fraction of a point that can't be seen where the path is drawn:
// the decimals grow with the scale of the transformation in force (cm, a form's /Matrix, the scale the form is drawn
// at), so a path drawn enlarged keeps more. Everything else (text, colours, matrices, strings, inline images) is copied
// byte for byte; only comments and the white space between tokens shrink. Forms drawn from nowhere a page reaches by
// "Do" (only from annotations or patterns) stay as they are.

using System.Globalization;
using PdfSharp.Pdf;

namespace Filee.Engines.Pdf;

internal static class PdfContentRounding
{
    private const int MaxDepth = 16;

    /// <summary>More decimals than this are never needed (a path drawn 10,000 times enlarged).</summary>
    private const int MaxDecimals = 6;

    /// <summary>
    /// Rounds the path coordinates of every page and of the forms they draw to <paramref name="decimals"/> decimals of a
    /// point where they are drawn at their actual size. A stream is replaced only when it gets shorter.
    /// </summary>
    public static void Round(PdfDocument document, int decimals, CancellationToken cancellationToken)
    {
        // First the largest scale each form is drawn at, then each stream rounded once for it.
        var scales = new Dictionary<PdfDictionary, double>(ReferenceEqualityComparer.Instance);
        foreach (var page in document.Pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Content(page) is { } content)
                Walk(content, Resources(page), 1, null, scales, 0);
        }
        foreach (var page in document.Pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RoundPage(document, page, decimals);
        }
        foreach (var (form, scale) in scales)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (form.Stream is null)
                continue;
            var data = form.Stream.UnfilteredValue;
            var rounded = Round(data, decimals, scale);
            if (rounded.Length >= data.Length)
                continue;
            form.Stream.Value = rounded;
            form.Elements.Remove("/Filter");
            form.Elements.Remove("/DecodeParms");
            form.Elements.SetInteger("/Length", rounded.Length);
        }
    }

    private static void RoundPage(PdfDocument document, PdfPage page, int decimals)
    {
        if (Content(page) is not { } content)
            return;
        var rounded = Round(content, decimals, 1);
        if (rounded.Length >= content.Length)
            return;
        if (PdfCompressor.Resolve(page.Elements["/Contents"]) is PdfDictionary { Stream: not null } single)
        {
            // In place, so pages sharing the stream keep sharing it (rounding it again changes nothing).
            single.Stream.Value = rounded;
            single.Elements.Remove("/Filter");
            single.Elements.Remove("/DecodeParms");
            single.Elements.SetInteger("/Length", rounded.Length);
            return;
        }
        var stream = new PdfDictionary(document);
        stream.CreateStream(rounded);
        document.Internals.AddObject(stream);
        page.Elements["/Contents"] = stream.Reference;
    }

    /// <summary>Notes the largest scale each form drawn by <paramref name="data"/> is drawn at, then walks those forms.</summary>
    private static void Walk(byte[] data, PdfDictionary? resources, double scale, PdfDictionary? self,
        Dictionary<PdfDictionary, double> scales, int depth)
    {
        if (depth > MaxDepth)
            return;
        var drawn = new List<(PdfDictionary Form, double Scale)>();
        var matrix = new Matrix();
        var stack = new Stack<Matrix>();
        PdfContentTokens.Walk(data, op =>
        {
            matrix = matrix.After(op, stack);
            if (op.Name != "Do" || XObject(resources, op.LastName ?? "") is not { Stream: not null } form
                || PdfCompressor.Resolve(form.Elements["/Subtype"]) is not PdfName { Value: "/Form" } || ReferenceEquals(form, self))
                return;
            var formScale = scale * matrix.Scale * Matrix.Of(PdfCompressor.Resolve(form.Elements["/Matrix"]) as PdfArray).Scale;
            if (scales.TryGetValue(form, out var known) && known >= formScale)
                return;
            scales[form] = formScale;
            drawn.Add((form, formScale));
        });
        foreach (var (form, formScale) in drawn)
        {
            var formResources = PdfCompressor.Resolve(form.Elements["/Resources"]) as PdfDictionary ?? resources;
            Walk(form.Stream.UnfilteredValue, formResources, formScale, form, scales, depth + 1);
        }
    }

    /// <summary>
    /// <paramref name="data"/> with its path coordinates rounded to <paramref name="decimals"/> decimals of a point at
    /// <paramref name="scale"/> (the scale the stream is drawn at), its other tokens copied, one space or line break
    /// between them. A rectangle's width and height never become 0: a hairline drawn as a very thin filled rectangle
    /// would vanish in some viewers.
    /// </summary>
    internal static byte[] Round(byte[] data, int decimals, double scale)
    {
        var output = new MemoryStream(data.Length);
        var matrix = new Matrix();
        var stack = new Stack<Matrix>();
        PdfContentTokens.Walk(data, op =>
        {
            if (op.Name == "BI")
            {
                // The inline image's dictionary and binary data as they are.
                output.Write(data, op.From, op.End - op.From);
                output.WriteByte((byte)'\n');
                return;
            }
            var path = op.Name is "m" or "l" or "c" or "v" or "y" or "re";
            var places = path ? Places(decimals, scale * matrix.Scale) : 0;
            for (var i = 0; i < op.Operands.Count; i++)
            {
                var operand = op.Operands[i];
                if (path && operand.Number is { } number && Shorter(number, places, operand.End - operand.Start) is { } text
                    && !(op.Name == "re" && i >= 2 && number != 0 && text is [(byte)'0']))
                    output.Write(text);
                else
                    output.Write(data, operand.Start, operand.End - operand.Start);
                output.WriteByte((byte)' ');
            }
            output.Write(data, op.Start, op.End - op.Start);
            output.WriteByte((byte)'\n');
            matrix = matrix.After(op, stack);
        });
        return output.ToArray();
    }

    /// <summary>Decimals that keep a rounding error under the target where the path is drawn <paramref name="scale"/> times as large.</summary>
    private static int Places(int decimals, double scale) =>
        scale > 0 && double.IsFinite(scale)
            ? Math.Clamp(decimals + (int)Math.Ceiling(Math.Log10(scale) - 1e-9), 0, MaxDecimals)
            : MaxDecimals;

    /// <summary><paramref name="number"/> written with at most <paramref name="places"/> decimals, when shorter than <paramref name="length"/> bytes.</summary>
    internal static byte[]? Shorter(double number, int places, int length)
    {
        var text = Math.Round(number, places, MidpointRounding.AwayFromZero).ToString("0." + new string('#', places), CultureInfo.InvariantCulture);
        if (text == "-0")
            text = "0";
        else if (text.StartsWith("0.", StringComparison.Ordinal))
            text = text[1..];
        else if (text.StartsWith("-0.", StringComparison.Ordinal))
            text = "-" + text[2..];
        return text.Length < length ? System.Text.Encoding.ASCII.GetBytes(text) : null;
    }

    /// <summary>The page's content stream, or null when it draws nothing.</summary>
    private static byte[]? Content(PdfPage page)
    {
        switch (PdfCompressor.Resolve(page.Elements["/Contents"]))
        {
            case PdfDictionary { Stream: not null } single:
                return single.Stream.UnfilteredValue;
            case PdfArray parts:
                // A page's streams are one content stream cut anywhere between tokens: joined with a line break between.
                using (var content = new MemoryStream())
                {
                    foreach (var part in parts.Elements.Select(PdfCompressor.Resolve).OfType<PdfDictionary>())
                    {
                        if (part.Stream is null)
                            continue;
                        content.Write(part.Stream.UnfilteredValue);
                        content.WriteByte((byte)'\n');
                    }
                    return content.ToArray();
                }
            default:
                return null;
        }
    }

    /// <summary>The page's resources, also when it inherits them from the page tree.</summary>
    private static PdfDictionary? Resources(PdfPage page)
    {
        PdfDictionary? node = page;
        for (var depth = 0; node is not null && depth < 64; depth++)
        {
            if (PdfCompressor.Resolve(node.Elements["/Resources"]) is PdfDictionary resources)
                return resources;
            node = PdfCompressor.Resolve(node.Elements["/Parent"]) as PdfDictionary;
        }
        return null;
    }

    /// <summary>The XObject <paramref name="name"/> ("/Im1") of <paramref name="resources"/>.</summary>
    private static PdfDictionary? XObject(PdfDictionary? resources, string name) =>
        resources is not null && PdfCompressor.Resolve(resources.Elements["/XObject"]) is PdfDictionary xObjects
            ? PdfCompressor.Resolve(xObjects.Elements[name]) as PdfDictionary
            : null;

    /// <summary>The linear part of a transformation (translation plays no part in scale).</summary>
    private readonly record struct Matrix(double A = 1, double B = 0, double C = 0, double D = 1)
    {
        public Matrix() : this(1, 0, 0, 1) { }

        /// <summary>How much larger the transformation draws, at most (the Frobenius norm over √2: 1 for a rotation).</summary>
        public double Scale => Math.Sqrt((A * A + B * B + C * C + D * D) / 2);

        /// <summary>The matrix after <paramref name="op"/>: "cm" applies its matrix first, "q" and "Q" save and restore.</summary>
        public Matrix After(PdfContentTokens.Operator op, Stack<Matrix> saved)
        {
            switch (op.Name)
            {
                case "q":
                    saved.Push(this);
                    return this;
                case "Q":
                    return saved.Count > 0 ? saved.Pop() : this;
                case "cm" when op.Numbers(6) is { } m:
                    return new Matrix(m[0] * A + m[1] * C, m[0] * B + m[1] * D, m[2] * A + m[3] * C, m[2] * B + m[3] * D);
                default:
                    return this;
            }
        }

        public static Matrix Of(PdfArray? array)
        {
            if (array is not { Elements.Count: 6 })
                return new Matrix();
            var m = new double[4];
            for (var k = 0; k < 4; k++)
            {
                m[k] = PdfCompressor.Resolve(array.Elements[k]) switch
                {
                    PdfInteger i => i.Value,
                    PdfReal r => r.Value,
                    _ => double.NaN,
                };
            }
            return double.IsNaN(m.Sum()) ? new Matrix() : new Matrix(m[0], m[1], m[2], m[3]);
        }
    }
}
