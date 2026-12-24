// Content streams in gray, for PdfGrayscale: the colour operators (rg, k, cs, sc, scn and their stroking forms) become
// "g" / "G" with the colour's gray, in whatever space it was given (device, ICC-based, Lab, Indexed, Separation,
// DeviceN); a pattern keeps its operators, the colour of an uncoloured one becomes gray; inline pictures become gray.
// Everything between these operators is copied byte for byte: text, positions, marked content and layers stay as they
// were.
//
// An ICC profile's colours are taken with the rendering intent set before them ("ri", or a graphics state's /RI).
// shortcut: a form starts with the default intent, not with that of the content that draws it.
//
// A stream's damage is stepped over the way viewers do: what can't be read is copied and reading goes on behind it. A
// colour whose space can't be read is taken by the number of its values (1 gray, 3 RGB, 4 CMYK).

using System.Globalization;
using System.Text;
using Filee.Engines.Documents;
using Filee.Engines.Pdf.PostScript;
using PdfSharp.Pdf;

namespace Filee.Engines.Pdf;

internal sealed class PdfGrayContent(PdfDocument document, CancellationToken cancellationToken)
{
    private readonly HashSet<PdfDictionary> _done = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(PdfDictionary? Resources, string Name), PdfColorSpace?> _spaces = [];
    private long _bytes;

    /// <summary>The colour spaces set, saved by q and brought back by Q.</summary>
    private sealed class State
    {
        public PdfColorSpace? Fill = PdfColorSpace.Gray, Stroke = PdfColorSpace.Gray;
        public PdfIntent Intent;
        public readonly Stack<(PdfColorSpace?, PdfColorSpace?, PdfIntent)> Saved = [];
    }

    /// <summary>A page's resources, its own or its parents'.</summary>
    public static PdfDictionary? ResourcesOf(PdfDictionary page)
    {
        var node = page;
        for (var level = 0; node is not null && level < 64; level++)
        {
            if (PdfObjects.Dictionary(node, "/Resources") is { } resources)
                return resources;
            node = PdfObjects.Dictionary(node, "/Parent");
        }
        return null;
    }

    /// <summary>A page's content: one stream, or several that read as one.</summary>
    public void Page(PdfPage page)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var resources = ResourcesOf(page);
        switch (PdfObjects.Get(page, "/Contents"))
        {
            case PdfDictionary { Stream: not null } stream:
                Stream(stream, resources);
                break;
            case PdfArray parts:
                var streams = parts.Elements.Select(PdfObjects.Resolve).OfType<PdfDictionary>().Where(p => p.Stream is not null).ToList();
                var data = streams.Select(Read).ToList();
                var state = new State();
                var written = new List<byte[]>();
                foreach (var part in data)
                {
                    var (gray, open) = Rewrite(part, resources, state);
                    if (open)
                    {
                        // An operator's values end one stream and the operator starts the next: as one stream then.
                        var whole = new MemoryStream();
                        foreach (var piece in data)
                        {
                            whole.Write(piece);
                            whole.WriteByte((byte)'\n');
                        }
                        var joined = new PdfDictionary(document);
                        joined.CreateStream([]);
                        PdfGrayscale.SetData(joined, Rewrite(whole.ToArray(), resources, new State()).Data);
                        document.Internals.AddObject(joined);
                        page.Elements["/Contents"] = joined.Reference;
                        return;
                    }
                    written.Add(gray);
                }
                for (var i = 0; i < streams.Count; i++)
                {
                    // One that several pages show is gray already.
                    if (_done.Add(streams[i]) && !ReferenceEquals(written[i], data[i]))
                        PdfGrayscale.SetData(streams[i], written[i]);
                }
                break;
        }
    }

    /// <summary>A form's, pattern's, glyph's or appearance's content, once.</summary>
    public void Stream(PdfDictionary stream, PdfDictionary? resources)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_done.Add(stream))
            return;
        var data = Read(stream);
        var (gray, _) = Rewrite(data, resources, new State());
        if (!ReferenceEquals(gray, data))
            PdfGrayscale.SetData(stream, gray);
    }

    /// <summary>Content kept in a string (a field's default appearance).</summary>
    public byte[] Text(byte[] content, PdfDictionary? resources) => Rewrite(content, resources, new State()).Data;

    private byte[] Read(PdfDictionary stream)
    {
        byte[] data;
        try
        {
            data = PdfStreams.Decode(stream, DocumentLimits.Default.MaxPdfStreamBytes);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"A content stream of the PDF can't be read: {ex.Message}", ex);
        }
        _bytes += data.Length;
        if (_bytes > DocumentLimits.Default.MaxPackageBytes)
            throw DocumentLimits.TooLarge($"The PDF's content streams unpack to more than {DocumentLimits.Megabytes(DocumentLimits.Default.MaxPackageBytes)}.");
        return data;
    }

    /// <summary>
    /// The content in gray (<paramref name="data"/> itself when nothing changed), and whether it ends with values whose
    /// operator hasn't come.
    /// </summary>
    private (byte[] Data, bool Open) Rewrite(byte[] data, PdfDictionary? resources, State state)
    {
        var lexer = new PdfContentLexer(data);
        MemoryStream? output = null;
        var copied = 0;
        var operands = new List<(object? Value, int Start)>();
        var count = 0;

        // Puts the text in the place of what was read since the last operator.
        void Replace(int from, string text) => ReplaceBytes(from, Encoding.Latin1.GetBytes(text));
        void ReplaceBytes(int from, byte[] text)
        {
            output ??= new MemoryStream(data.Length);
            output.Write(data, copied, from - copied);
            output.Write(text);
            copied = lexer.End;
        }

        while (true)
        {
            if (++count % 65_536 == 0)
                cancellationToken.ThrowIfCancellationRequested();
            object? token;
            try
            {
                token = lexer.Next();
            }
            catch (InvalidDataException)
            {
                lexer.SkipDamage();
                operands.Clear();
                continue;
            }
            if (token is null)
                break;
            if (token is not PdfContentLexer.Operator { Name: not ("true" or "false" or "null") } operation)
            {
                operands.Add((token, lexer.Start));
                continue;
            }
            var from = operands.Count > 0 ? operands[0].Start : lexer.Start;
            var stroking = char.IsAsciiLetterUpper(operation.Name[0]);
            switch (operation.Name)
            {
                case "q":
                    if (state.Saved.Count < 100_000)
                        state.Saved.Push((state.Fill, state.Stroke, state.Intent));
                    break;
                case "Q":
                    if (state.Saved.TryPop(out var saved))
                        (state.Fill, state.Stroke, state.Intent) = saved;
                    break;
                case "ri" when operands is [.., { Value: PdfContentLexer.Name intent }]:
                    state.Intent = PdfIccGray.Intent(intent.Value);
                    break;
                case "gs" when operands is [.., { Value: PdfContentLexer.Name named }]:
                    if (PdfObjects.Name(PdfObjects.Dictionary(PdfObjects.Dictionary(resources, "/ExtGState"), "/" + named.Value), "/RI") is { } asked)
                        state.Intent = PdfIccGray.Intent(asked);
                    break;
                case "g" or "G":
                    Set(state, stroking, PdfColorSpace.Gray);
                    break;
                case "rg" or "RG" when Values(operands, 3) is { } rgb:
                    Set(state, stroking, PdfColorSpace.Gray);
                    Replace(from, Code(PdfColorSpace.Rgb.ToGray(rgb), stroking));
                    break;
                case "k" or "K" when Values(operands, 4) is { } cmyk:
                    Set(state, stroking, PdfColorSpace.Gray);
                    Replace(from, Code(PdfColorSpace.Cmyk.ToGray(cmyk), stroking));
                    break;
                case "cs" or "CS" when operands is [.., { Value: PdfContentLexer.Name name }]:
                    var space = Space(name.Value, resources);
                    Set(state, stroking, space);
                    // A pattern space stays (PdfGrayscale makes an uncoloured one's colours gray); any other space is
                    // its first colour, which it sets.
                    if (space is not (null or PdfColorSpace.PatternSpace))
                        Replace(from, Code(space.ToGray(space.Initial, state.Intent), stroking));
                    break;
                case "sc" or "scn" or "SC" or "SCN" when operands.Count > 0:
                    var current = stroking ? state.Stroke : state.Fill;
                    if (operands[^1] is { Value: PdfContentLexer.Name } pattern)
                    {
                        // An uncoloured pattern's colour goes before its name.
                        if (Values(operands[..^1], operands.Count - 1) is { Length: > 0 } tint)
                        {
                            var gray = Gray((current as PdfColorSpace.PatternSpace)?.Underlying, tint, state.Intent);
                            var kept = Encoding.Latin1.GetString(data, pattern.Start, lexer.End - pattern.Start);
                            Replace(from, $"{Number(gray)} {kept}");
                        }
                        break;
                    }
                    if (Values(operands, operands.Count) is { } values)
                        Replace(from, Code(Gray(current, values, state.Intent), stroking));
                    break;
                case "BI":
                    try
                    {
                        var (parameters, picture) = lexer.ReadInlineImage(ImageSource.InlineLength);
                        if (PdfGrayPictures.Inline(parameters, picture, resources, state.Intent) is { } inline)
                            ReplaceBytes(from, inline);
                    }
                    catch (InvalidDataException)
                    {
                        // Copied as it is; reading goes on where the damage was met.
                    }
                    break;
            }
            operands.Clear();
        }
        if (output is null)
            return (data, operands.Count > 0);
        output.Write(data, copied, data.Length - copied);
        return (output.ToArray(), operands.Count > 0);
    }

    private static void Set(State state, bool stroking, PdfColorSpace? space)
    {
        if (stroking)
            state.Stroke = space;
        else
            state.Fill = space;
    }

    /// <summary>The gray of a colour in <paramref name="space"/>, or in the space its number of values suggests.</summary>
    private static double Gray(PdfColorSpace? space, double[] values, PdfIntent intent)
    {
        if (space is null or PdfColorSpace.PatternSpace || space.Components != values.Length)
        {
            space = values.Length switch
            {
                1 => PdfColorSpace.Gray,
                3 => PdfColorSpace.Rgb,
                4 => PdfColorSpace.Cmyk,
                _ => space is null or PdfColorSpace.PatternSpace ? PdfColorSpace.Gray : space,
            };
        }
        return space.ToGray(values, intent);
    }

    private PdfColorSpace? Space(string name, PdfDictionary? resources)
    {
        if (_spaces.TryGetValue((resources, name), out var known))
            return known;
        try
        {
            known = PdfColorSpace.Read(name, resources);
        }
        catch (InvalidDataException)
        {
            known = null;
        }
        return _spaces[(resources, name)] = known;
    }

    /// <summary>The last <paramref name="count"/> operands as numbers; null when there are fewer or one is no number.</summary>
    private static double[]? Values(List<(object? Value, int Start)> operands, int count)
    {
        if (operands.Count < count)
            return null;
        var values = new double[count];
        for (var i = 0; i < count; i++)
        {
            if (operands[operands.Count - count + i].Value is not double value)
                return null;
            values[i] = value;
        }
        return values;
    }

    private static string Code(double gray, bool stroking) => $"{Number(gray)} {(stroking ? 'G' : 'g')}";

    internal static string Number(double value) => Math.Round(Math.Clamp(value, 0, 1), 4).ToString("0.####", CultureInfo.InvariantCulture);
}
