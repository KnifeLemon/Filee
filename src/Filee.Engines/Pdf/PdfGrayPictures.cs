// Pictures in gray, for PdfGrayscale. A palette picture keeps its data and gets a gray palette; so does a spot colour
// picture of few bits, whose tints become a palette (a JBIG2 or fax page among them). Every other colour picture is
// decoded (Flate, LZW, RunLength, JPEG, JPEG 2000), each pixel taken through its colour space (Decode array included)
// and written with 8 bits of gray: as JPEG again when it was one or JPEG 2000, else deflated. Its soft or explicit mask
// stays; a mask made of a range of colours becomes an explicit mask, as those colours are gone, and the opacity
// inside a JPEG 2000 picture a soft mask. Gray and black-and-white pictures and stencils aren't touched.

using System.Globalization;
using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Documents;
using Filee.Engines.Pdf.PostScript;
using ImageMagick;
using PdfSharp.Pdf;

namespace Filee.Engines.Pdf;

internal sealed class PdfGrayPictures(PdfDocument document, CancellationToken cancellationToken)
{
    /// <summary>JPEG quality of a picture that was JPEG 2000; a JPEG keeps its own, within these bounds.</summary>
    private const int Jpeg2000Quality = 90, LowestQuality = 75, HighestQuality = 95;

    /// <summary>Colours of an unusual space looked up at most; past that they are worked out one by one.</summary>
    private const int MaxCached = 1 << 20;

    /// <summary>Pictures that couldn't be decoded and kept their colours.</summary>
    public int Kept { get; private set; }

    /// <summary>Samples of 8 bits per component, rows without padding.</summary>
    private sealed record Decoded(int Width, int Height, int Components, byte[] Samples, int? Quality)
    {
        /// <summary>Bits per component before they became 8.</summary>
        public int Bits { get; init; } = 8;
    }

    public void Convert(PdfDictionary image)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (PdfObjects.Boolean(image, "/ImageMask", false))
            return;
        try
        {
            if (!TryConvert(image))
                Kept++;
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or PsUntranslatableException or MagickException or OverflowException
                                       || ex is ConversionRefusedException)
        {
            Kept++; // damaged, or of a kind Filee doesn't decode
        }
    }

    private bool TryConvert(PdfDictionary image)
    {
        var filters = PdfStreams.Filters(image);
        var jpeg2000 = filters is [.., { Name: "JPXDecode" }];
        var item = PdfObjects.Get(image, "/ColorSpace");
        if (item is null && !jpeg2000)
            return true; // no picture without a colour space: nothing shows it
        var space = item is null ? null : PdfColorSpace.Read(item, null);
        if (space?.Device == DeviceKind.Gray)
            return true;
        image.Elements.Remove("/Alternates");
        var intent = PdfIccGray.Intent(PdfObjects.Name(image, "/Intent"));

        if (space is PdfColorSpace.Indexed palette)
        {
            Palette(image, [.. Enumerable.Range(0, palette.High + 1).Select(i => palette.Base.ToGray(palette.Entry(i), intent))]);
            return true;
        }
        var bits = (int)PdfObjects.Number(image, "/BitsPerComponent", filters is [.., { Name: "JBIG2Decode" or "CCITTFaxDecode" }] ? 1 : 8);
        var decode = PdfObjects.Numbers(image, "/Decode");
        if (space is { Components: 1 } && !jpeg2000 && (bits < 8 || filters is [.., { Name: "JBIG2Decode" or "CCITTFaxDecode" }]))
        {
            if (bits is not (1 or 2 or 4))
                return false;
            var high = (1 << bits) - 1;
            var (low, top) = decode is { Length: >= 2 } ? (decode[0], decode[1]) : (0, 1);
            Palette(image, [.. Enumerable.Range(0, high + 1).Select(i => space.ToGray([low + i * (top - low) / high], intent))]);
            image.Elements.Remove("/Decode");
            return true;
        }

        Decoded picture;
        byte[]? alpha = null;
        if (jpeg2000)
        {
            // Gray by its own word: nothing to do.
            if (space is null && PdfJpxPictures.Decode(PdfStreams.DecodeGeneral(image.Stream.Value, filters, DocumentLimits.Default.MaxPdfStreamBytes).Data) is { ColorCount: 1, Palette: null })
                return true;
            var source = ImageSource.FromXObject(image, null);
            space = source.Space!;
            picture = new Decoded(source.Width, source.Height, space.Components, source.Data, Jpeg2000Quality);
            if (PdfObjects.Number(image, "/SMaskInData", 0) != 0)
                alpha = source.SoftMask?.Data;
            decode = null; // not used for JPEG 2000 (ISO 32000-2, 7.4.9)
        }
        else
        {
            var width = (int)PdfObjects.Number(image, "/Width", 0);
            var height = (int)PdfObjects.Number(image, "/Height", 0);
            picture = Samples(image.Stream.Value, filters, width, height, bits, space!.Components);
        }

        var key = PdfObjects.Get(image, "/Mask") is PdfArray range ? PdfObjects.Numbers(range) : null;
        var stencil = key is not null && key.Length >= 2 * picture.Components ? Stencil(picture, key) : null;
        var gray = Gray(picture, space!, decode, intent);

        if (PdfObjects.Dictionary(image, "/SMask") is { } soft && PdfObjects.Numbers(soft, "/Matte") is { } matte && matte.Length == space!.Components)
            soft.Elements["/Matte"] = new PdfArray(document, new PdfReal(Math.Round(space.ToGray(matte, intent), 4)));
        Write(image, picture.Width, picture.Height, gray, picture.Quality);
        image.Elements.Remove("/Decode");
        if (stencil is not null)
        {
            var mask = Picture(picture.Width, picture.Height, stencil, 1);
            mask.Elements["/ImageMask"] = new PdfBoolean(true);
            image.Elements["/Mask"] = mask.Reference;
        }
        else if (key is not null)
        {
            image.Elements.Remove("/Mask");
        }
        if (jpeg2000)
        {
            image.Elements.Remove("/SMaskInData");
            if (alpha is not null)
            {
                var mask = Picture(picture.Width, picture.Height, alpha, 8);
                mask.Elements["/ColorSpace"] = new PdfName("/DeviceGray");
                image.Elements["/SMask"] = mask.Reference;
            }
        }
        return true;
    }

    /// <summary>Gives the picture a palette of these grays (its samples are the indices).</summary>
    private void Palette(PdfDictionary image, double[] grays)
    {
        byte[] table = [.. grays.Select(g => (byte)Math.Round(Math.Clamp(g, 0, 1) * 255))];
        image.Elements["/ColorSpace"] = new PdfArray(document, new PdfName("/Indexed"), new PdfName("/DeviceGray"), new PdfInteger(table.Length - 1), PdfGrayscale.Text(table));
    }

    /// <summary>A new image XObject with deflated samples.</summary>
    private PdfDictionary Picture(int width, int height, byte[] samples, int bits)
    {
        var picture = new PdfDictionary(document);
        picture.CreateStream([]);
        picture.Elements["/Type"] = new PdfName("/XObject");
        picture.Elements["/Subtype"] = new PdfName("/Image");
        picture.Elements["/Width"] = new PdfInteger(width);
        picture.Elements["/Height"] = new PdfInteger(height);
        picture.Elements["/BitsPerComponent"] = new PdfInteger(bits);
        PdfGrayscale.SetData(picture, samples);
        document.Internals.AddObject(picture);
        return picture;
    }

    private void Write(PdfDictionary image, int width, int height, byte[] gray, int? quality)
    {
        byte[]? jpeg = null;
        if (quality is { } level)
        {
            using var pixels = new MagickImage(gray, new MagickReadSettings { Width = (uint)width, Height = (uint)height, Depth = 8, Format = MagickFormat.Gray });
            pixels.Strip();
            pixels.Quality = (uint)level;
            pixels.ColorType = ColorType.Grayscale;
            jpeg = pixels.ToByteArray(MagickFormat.Jpeg);
            // Exactly one component, or the picture would come out wrong.
            if (PdfCompressor.JpegFrame(jpeg) is not (var w, var h, 1) || w != width || h != height)
                jpeg = null;
        }
        if (jpeg is not null)
        {
            image.Stream.Value = jpeg;
            image.Elements["/Filter"] = new PdfName("/DCTDecode");
            image.Elements.Remove("/DecodeParms");
        }
        else
        {
            PdfGrayscale.SetData(image, PdfCompressor.PngPredict(gray, width, height, 1));
            var parameters = new PdfDictionary(document);
            parameters.Elements["/Predictor"] = new PdfInteger(15);
            parameters.Elements["/Columns"] = new PdfInteger(width);
            image.Elements["/DecodeParms"] = parameters;
        }
        image.Elements["/Width"] = new PdfInteger(width);
        image.Elements["/Height"] = new PdfInteger(height);
        image.Elements["/ColorSpace"] = new PdfName("/DeviceGray");
        image.Elements["/BitsPerComponent"] = new PdfInteger(8);
    }

    // ───────────────────────── Samples ─────────────────────────

    /// <summary>A picture's samples as 8 bits per component.</summary>
    private static Decoded Samples(byte[] raw, List<PdfFilter> filters, int width, int height, int bits, int components)
    {
        if (width < 1 || height < 1 || (long)width * height > DocumentLimits.Default.MaxPicturePixels || (long)width * height * components > int.MaxValue - 1024)
            throw new InvalidDataException("A picture has an unusual size.");
        if (bits is not (1 or 2 or 4 or 8 or 16) || components is < 1 or > 32)
            throw new InvalidDataException("A picture's samples are laid out unusually.");
        var stride = ((long)width * components * bits + 7) / 8;
        var (data, rest) = PdfStreams.DecodeGeneral(raw, filters, Math.Max(stride * height + 1024, raw.LongLength));
        if (rest is [{ Name: "DCTDecode" }])
            return Jpeg(data, components);
        if (rest.Count > 0)
            throw new NotSupportedException($"Pictures compressed with {rest[0].Name} aren't read here.");
        if (data.LongLength < stride * height)
            System.Array.Resize(ref data, checked((int)(stride * height))); // short data is black or empty, as viewers pad it
        if (bits == 8)
            return new Decoded(width, height, components, data, null);

        var samples = new byte[width * height * components];
        var row = width * components;
        for (var y = 0; y < height; y++)
        {
            var line = data.AsSpan((int)(y * stride), (int)stride);
            var target = samples.AsSpan(y * row, row);
            for (var i = 0; i < row; i++)
            {
                target[i] = bits == 16 ? line[2 * i]
                    : (byte)((line[i * bits / 8] >> (8 - bits - i * bits % 8) & ((1 << bits) - 1)) * 255 / ((1 << bits) - 1));
            }
        }
        return new Decoded(width, height, components, samples, null) { Bits = bits };
    }

    /// <summary>A JPEG's components as it stores them: gray, RGB or CMYK (Adobe's inverted ones as they are, for the Decode array to turn).</summary>
    private static Decoded Jpeg(byte[] data, int components)
    {
        if (PdfCompressor.JpegFrame(data) is not var (width, height, stored) || (long)width * height > DocumentLimits.Default.MaxPicturePixels)
            throw new InvalidDataException("A JPEG picture is damaged or too large.");
        if (stored != components || stored is not (1 or 3 or 4))
            throw new InvalidDataException("A JPEG picture doesn't have its colour space's components.");
        using var image = new MagickImage(data, MagickFormat.Jpeg);
        if (image.Width != width || image.Height != height)
            throw new InvalidDataException("A JPEG picture is damaged.");
        var quality = (int)Math.Clamp(image.Quality, LowestQuality, HighestQuality);
        image.Depth = 8;
        var samples = image.ToByteArray(stored switch { 1 => MagickFormat.Gray, 3 => MagickFormat.Rgb, _ => MagickFormat.Cmyk });
        if (samples.Length != width * height * stored)
            throw new InvalidDataException("A JPEG picture has an unusual colour layout.");
        if (stored == 4)
        {
            // ImageMagick turns every CMYK JPEG's inks round; the file's own values are wanted.
            for (var i = 0; i < samples.Length; i++)
                samples[i] = (byte)(255 - samples[i]);
        }
        return new Decoded(width, height, stored, samples, quality);
    }

    private byte[] Gray(Decoded picture, PdfColorSpace space, double[]? decode, PdfIntent intent)
    {
        var n = picture.Components;
        var samples = picture.Samples;
        var gray = new byte[picture.Width * picture.Height];
        // The Decode array maps a component's 0 and 1 anywhere; most have none, or [1 0 …] for inverted CMYK.
        var low = new double[n];
        var span = new double[n];
        var plain = true;
        for (var c = 0; c < n; c++)
        {
            var (standardLow, standardHigh) = space.DecodeRange(c, 8);
            var (from, to) = decode is not null && decode.Length >= 2 * n ? (decode[2 * c], decode[2 * c + 1]) : (standardLow, standardHigh);
            (low[c], span[c]) = (from, to - from);
            plain &= from == 0 && to == 1;
        }
        var inverted = !plain && low.All(l => l == 1) && span.All(s => s == -1);
        var byDevice = space.GrayByDevice(intent);
        if (byDevice && space.Device == DeviceKind.Rgb && (plain || inverted))
        {
            var flip = (byte)(inverted ? 255 : 0);
            for (int i = 0, at = 0; i < gray.Length; i++, at += 3)
                gray[i] = PdfGray.Of((byte)(samples[at] ^ flip), (byte)(samples[at + 1] ^ flip), (byte)(samples[at + 2] ^ flip));
            return gray;
        }
        if (byDevice && space.Device == DeviceKind.Cmyk && (plain || inverted))
        {
            var flip = (byte)(inverted ? 255 : 0);
            for (int i = 0, at = 0; i < gray.Length; i++, at += 4)
                gray[i] = PdfGray.Of((byte)(samples[at] ^ flip), (byte)(samples[at + 1] ^ flip), (byte)(samples[at + 2] ^ flip), (byte)(samples[at + 3] ^ flip));
            return gray;
        }

        var known = new Dictionary<ulong, byte>();
        var values = new double[n];
        for (int i = 0, at = 0; i < gray.Length; i++, at += n)
        {
            if (i % 1_000_000 == 0)
                cancellationToken.ThrowIfCancellationRequested();
            ulong key = 0;
            for (var c = 0; c < n && n <= 8; c++)
                key = key << 8 | samples[at + c];
            if (n <= 8 && known.TryGetValue(key, out var value))
            {
                gray[i] = value;
                continue;
            }
            for (var c = 0; c < n; c++)
                values[c] = low[c] + samples[at + c] / 255.0 * span[c];
            gray[i] = value = (byte)Math.Round(Math.Clamp(space.ToGray(values, intent), 0, 1) * 255);
            if (n <= 8 && known.Count < MaxCached)
                known[key] = value;
        }
        return gray;
    }

    /// <summary>A stencil of the pixels whose components all lie in the ranges of a colour key (1 = not drawn).</summary>
    private static byte[] Stencil(Decoded picture, double[] key)
    {
        var n = picture.Components;
        var stride = (picture.Width + 7) / 8;
        var mask = new byte[stride * picture.Height];
        // The ranges count in the picture's own bits.
        var scale = ((1 << picture.Bits) - 1) / 255.0;
        for (int i = 0, at = 0; i < picture.Width * picture.Height; i++, at += n)
        {
            var inside = true;
            for (var c = 0; c < n && inside; c++)
            {
                var value = picture.Bits == 16 ? picture.Samples[at + c] * 257 : Math.Round(picture.Samples[at + c] * scale);
                inside = value >= key[2 * c] && value <= key[2 * c + 1];
            }
            if (inside)
                mask[i / picture.Width * stride + i % picture.Width / 8] |= (byte)(0x80 >> (i % picture.Width % 8));
        }
        return mask;
    }

    // ───────────────────────── Inline pictures ─────────────────────────

    /// <summary>
    /// An inline picture ("BI … EI") in gray; null when it is gray already, a stencil, or can't be read. Its data is
    /// written deflated and in ASCII 85, so nothing in it can be taken for the end of the picture. Its colours are
    /// rendered with the graphics state's <paramref name="intent"/>, unless it names one.
    /// </summary>
    public static byte[]? Inline(Dictionary<string, object?> parameters, byte[] data, PdfDictionary? resources, PdfIntent intent)
    {
        try
        {
            var image = ImageSource.FromInline(parameters, data, resources);
            if (parameters.GetValueOrDefault("Intent") is PdfContentLexer.Name named)
                intent = PdfIccGray.Intent(named.Value);
            if (image.IsMask || image.Space is not { } space || space.Device == DeviceKind.Gray)
                return null;
            byte[] gray;
            int width = image.Width, height = image.Height;
            if (space is PdfColorSpace.Indexed palette)
            {
                // Indices as they are (not spread over 0–255 as Samples has them).
                var picture = Samples(data, image.Filters, width, height, image.Bits, 1);
                var high = (1 << Math.Min(image.Bits, 8)) - 1;
                var turned = image.Decode is [var first, var last] && first > last;
                gray = [.. picture.Samples.Select(s => (int)Math.Round(s * high / 255.0)).Select(i => turned ? high - i : i)
                    .Select(i => (byte)Math.Round(palette.ToGray([i], intent) * 255))];
                (width, height) = (picture.Width, picture.Height);
            }
            else
            {
                var picture = Samples(data, image.Filters, width, height, image.Bits, space.Components);
                gray = new PdfGrayPictures(null!, CancellationToken.None).Gray(picture, space, image.Decode, intent);
                (width, height) = (picture.Width, picture.Height);
            }
            var interpolate = image.Interpolate ? " /I true" : "";
            return Encoding.Latin1.GetBytes(string.Create(CultureInfo.InvariantCulture,
                $"BI /W {width} /H {height} /BPC 8 /CS /G /F [/A85 /Fl]{interpolate} ID {Ascii85(PdfGrayscale.Deflate(gray))}~>\nEI"));
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or MagickException or PsUntranslatableException)
        {
            return null;
        }
    }

    private static string Ascii85(byte[] data)
    {
        var text = new StringBuilder(data.Length * 5 / 4 + 8);
        Span<char> group = stackalloc char[5];
        for (var i = 0; i < data.Length; i += 4)
        {
            var n = Math.Min(4, data.Length - i);
            uint value = 0;
            for (var k = 0; k < 4; k++)
                value = value << 8 | (k < n ? data[i + k] : 0u);
            for (var k = 4; k >= 0; k--)
            {
                group[k] = (char)('!' + value % 85);
                value /= 85;
            }
            text.Append(group[..(n + 1)]);
        }
        return text.ToString();
    }
}
