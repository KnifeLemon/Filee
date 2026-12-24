// The logo watermark (#2093): a logo of one's own on the picture as it is seen (upright, resized), its longer side a
// part of the picture's shorter side, at one of nine places with a margin, at an opacity. A white, grey or black logo
// becomes white or black, whichever stands out more against the part of the picture under it (Automatic); a logo in
// colour, or with both light and dark parts, stays as it is. Only layers of the logo's size are made, at most two at
// once: the picture is never copied whole.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Vector;
using ImageMagick;

namespace Filee.Engines.Magick;

public static class Watermarker
{
    /// <summary>
    /// The most pixels a logo may have on either side; a larger one is refused rather than decoded, and an SVG is drawn
    /// at this size on its longer side. Reading and sizing a 4096 × 4096 logo took 1.3–1.5 s of processor time on a
    /// busy Mac, which Cancel can't interrupt (judged against about a second); a 3000 × 3000 one took 0.6 s.
    /// </summary>
    public const int MaxLogoSide = 3000;

    /// <summary>
    /// The relative luminance under the logo above which black stands out more than white: where white and black have
    /// the same WCAG 2 contrast ratio against it, (L + 0.05) / 0.05 = 1.05 / (L + 0.05).
    /// </summary>
    private static readonly double BlackAbove = Math.Sqrt(1.05 * 0.05) - 0.05;

    /// <summary>Where the logo goes on a picture, in pixels.</summary>
    public readonly record struct Box(int X, int Y, int Width, int Height);

    /// <summary>
    /// Where a <paramref name="logoWidth"/> × <paramref name="logoHeight"/> logo goes on a <paramref name="width"/> ×
    /// <paramref name="height"/> picture: its longer side the watermark's size in parts of the shorter side, its margin
    /// from the edges at its place. Always inside the picture.
    /// </summary>
    public static Box Place(int width, int height, double logoWidth, double logoHeight, WatermarkOptions watermark)
    {
        var mark = watermark.Clamped();
        var shorter = Math.Min(width, height);
        var longest = mark.Size / 100.0 * shorter;
        var scale = longest / Math.Max(logoWidth, logoHeight);
        var w = Math.Clamp((int)Math.Round(logoWidth * scale), 1, width);
        var h = Math.Clamp((int)Math.Round(logoHeight * scale), 1, height);
        var margin = (int)Math.Round(mark.Margin / 100.0 * shorter);
        var column = (int)mark.Position % 3;
        var row = (int)mark.Position / 3;
        int At(int whole, int part, int place) =>
            Math.Clamp(place switch { 0 => margin, 1 => (whole - part) / 2, _ => whole - margin - part }, 0, whole - part);
        return new Box(At(width, w, column), At(height, h, row), w, h);
    }

    /// <summary>
    /// Copies the logo at <paramref name="path"/> into <paramref name="folder"/> and returns the copy's name
    /// (<see cref="WatermarkLogos.Import(string, byte[], string)"/>). An SVG is drawn into a PNG there, once, at
    /// <see cref="MaxLogoSide"/> pixels on its longer side: a complex drawing took seconds to read each time a picture
    /// was converted, and the files it refers to beside it are read from where they are.
    /// </summary>
    /// <exception cref="ArgumentException">Not a PNG, WebP or SVG by its extension.</exception>
    /// <exception cref="InvalidDataException">Larger than <see cref="WatermarkLogos.MaxBytes"/>.</exception>
    /// <exception cref="IOException">It can't be read, or the copy can't be written.</exception>
    /// <exception cref="ConversionRefusedException">An SVG that can't be drawn (error.watermark_logo).</exception>
    public static string ImportLogo(string path, string folder)
    {
        var content = WatermarkLogos.Read(path);
        var name = Path.GetFileName(path);
        if (!string.Equals(Path.GetExtension(path), ".svg", StringComparison.OrdinalIgnoreCase))
        {
            // Read before it is kept: a file that can't be drawn isn't copied.
            if (!CanBeLogo(content))
                throw new ConversionRefusedException("error.watermark_logo", name);
            return WatermarkLogos.Import(name, content, folder);
        }
        byte[] png;
        try
        {
            // Read from where it is, so the files it refers to beside it are found.
            using var drawing = SvgRenderer.LoadBytes(content, path);
            var longer = Math.Max(drawing.Bounds.Width, drawing.Bounds.Height);
            if (!(longer > 0) || float.IsInfinity(longer))
                throw new ConversionRefusedException("error.watermark_logo", name);
            // Drawn sizes are rounded up, and 3000 / longer times longer can come out a hair over 3000 in single
            // precision (39 px wide gave 3001): step the scale down until the longer side fits.
            var scale = MaxLogoSide / longer;
            while (MathF.Ceiling(longer * scale) > MaxLogoSide)
                scale = MathF.BitDecrement(scale);
            using var drawn = SvgRenderer.Rasterize(drawing, scale);
            png = drawn.ToByteArray(MagickFormat.Png);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                                       or System.Xml.XmlException or ArgumentException or InvalidOperationException or MagickException)
        {
            throw new ConversionRefusedException("error.watermark_logo", name);
        }
        return WatermarkLogos.Import(Path.ChangeExtension(name, ".png"), png, folder);
    }

    /// <summary>
    /// True for a PNG or WebP picture of at most <see cref="MaxLogoSide"/> pixels a side that isn't an animated WebP
    /// and can be decoded, whatever its name says.
    /// </summary>
    private static bool CanBeLogo(byte[] content)
    {
        foreach (var kind in new[] { MagickFormat.Png, MagickFormat.WebP })
        {
            try
            {
                var settings = new MagickReadSettings { Format = kind };
                var info = new MagickImageInfo(content, settings);
                if (!Fits(info) || kind == MagickFormat.WebP && Logo.IsAnimatedWebP(content))
                    return false;
                using var picture = new MagickImage(content, settings);
                return true;
            }
            catch (MagickException)
            {
            }
        }
        return false;
    }

    private static bool Fits(IMagickImageInfo info) =>
        info.Width is > 0 and <= MaxLogoSide && info.Height is > 0 and <= MaxLogoSide;

    /// <summary>Puts <paramref name="options"/>' watermark on <paramref name="image"/>; nothing without one.</summary>
    /// <exception cref="ConversionRefusedException">
    /// The logo is missing or can't be read (error.watermark_logo).
    /// </exception>
    public static void Apply(IMagickImage<byte> image, ImageOptions options)
    {
        if (options.Watermark is not { } watermark)
            return;
        using var logo = Logo.Open(watermark);
        logo.Apply(image, SeenThrough(options));
    }

    /// <summary>
    /// What a picture's see-through parts end up showing: Add background's colour, or the middle of its gradient, when
    /// the picture is set on one (after the logo is drawn); else the preset's background colour, which a format without
    /// transparency fills them with. A picture behind is not read for this: its parts are judged on that colour too.
    /// </summary>
    public static string SeenThrough(ImageOptions options) => options.Backdrop switch
    {
        { Kind: BackdropKind.Color } look => look.Color,
        { Kind: BackdropKind.Gradient } look => Middle(look.From, look.To),
        _ => options.Background,
    };

    private static string Middle(string from, string to)
    {
        var (a, b) = (ImageEncoder.ParseColor(from), ImageEncoder.ParseColor(to));
        static int Half(byte x, byte y) => (x + y + 1) / 2;
        return $"#{Half(a.R, b.R):X2}{Half(a.G, b.G):X2}{Half(a.B, b.B):X2}";
    }

    /// <summary>
    /// White or black, whichever has the higher contrast ratio against the mean relative luminance of the part of
    /// <paramref name="image"/> in <paramref name="box"/>, transparency seen on <paramref name="background"/> (what a
    /// format without it fills it with).
    /// </summary>
    private static WatermarkColour StandsOut(IMagickImage<byte> image, Box box, string background)
    {
        using var area = image.CloneArea(box.X, box.Y, (uint)box.Width, (uint)box.Height);
        BackdropComposer.ToSrgb(area);
        if (area.HasAlpha)
        {
            area.BackgroundColor = ImageEncoder.ParseColor(background);
            area.Alpha(AlphaAction.Remove);
        }
        double sum = 0;
        long count = 0;
        foreach (var rgb in Bands(area, PixelMapping.RGB))
        {
            for (var i = 0; i + 2 < rgb.Length; i += 3)
                sum += 0.2126 * Linear[rgb[i]] + 0.7152 * Linear[rgb[i + 1]] + 0.0722 * Linear[rgb[i + 2]];
            count += rgb.Length / 3;
        }
        return count > 0 && sum / count > BlackAbove ? WatermarkColour.Black : WatermarkColour.White;
    }

    /// <summary>
    /// <paramref name="image"/>'s pixels as bytes in <paramref name="mapping"/> order, a band of rows at a time: a
    /// logo at 60 % of a large picture's shorter side is tens of megabytes read whole.
    /// </summary>
    private static IEnumerable<byte[]> Bands(IMagickImage<byte> image, PixelMapping mapping)
    {
        const int Rows = 64;
        using var pixels = image.GetPixels();
        for (var y = 0; y < image.Height; y += Rows)
            if (pixels.ToByteArray(0, y, image.Width, (uint)Math.Min(Rows, (int)image.Height - y), mapping) is { } band)
                yield return band;
    }

    /// <summary>Each 8-bit sRGB value as linear light (the sRGB transfer curve, as WCAG 2 uses it).</summary>
    private static readonly double[] Linear = [.. Enumerable.Range(0, 256).Select(value =>
    {
        var c = value / 255.0;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    })];

    /// <summary>
    /// True for a logo of one tone: no real colour, and not both light and dark parts. A pixel counts as coloured when
    /// its channels differ by more than about a tenth, as light or dark in the outer thirds of brightness; a logo is in
    /// colour, or of light and dark parts, when more than one in twenty of its visible pixels are each. One made one
    /// colour would be a solid block (a mark on white without transparency) or lose what tells its parts apart.
    /// </summary>
    private static bool IsOneTone(IMagickImage<byte> layer)
    {
        long seen = 0, coloured = 0, light = 0, dark = 0;
        foreach (var rgba in Bands(layer, PixelMapping.RGBA))
        {
            for (var i = 0; i + 3 < rgba.Length; i += 4)
            {
                if (rgba[i + 3] < 32)
                    continue;
                seen++;
                int r = rgba[i], g = rgba[i + 1], b = rgba[i + 2];
                if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > 24)
                    coloured++;
                var brightness = (r + g + b) / 3;
                if (brightness > 170)
                    light++;
                else if (brightness < 85)
                    dark++;
            }
        }
        return coloured * 20 <= seen && (light * 20 <= seen || dark * 20 <= seen);
    }

    /// <summary>The logo's shape in one grey level, its transparency as it was.</summary>
    private static void Fill(IMagickImage<byte> layer, byte level) =>
        layer.Evaluate(Channels.RGB, EvaluateOperator.Set, level);

    /// <summary>
    /// A watermark's logo, read once from Filee's copy (a PNG or WebP picture; an SVG was drawn into one when chosen)
    /// and put on as many pictures as it is given: the frames of an animation, the pages of a document.
    /// </summary>
    public sealed class Logo : IDisposable
    {
        private readonly WatermarkOptions _mark;
        private readonly string _path;
        private readonly bool _settle;
        private MagickImage? _picture;
        private bool _shared;   // _picture is the caller's (Over): drawn from copies, never let go
        // The logo drawn at the last size it took, and whether it is kept as it is (not of one tone): frames of one
        // size draw it once.
        private MagickImage? _layer;
        private bool _asItIs;
        private WatermarkColour? _settled;
        private double _width, _height;

        private Logo(WatermarkOptions mark, string path, bool settle) => (_mark, _path, _settle) = (mark, path, settle);

        /// <summary>
        /// The logo <paramref name="watermark"/> names. With <paramref name="settle"/> (an animation's frames), an
        /// Automatic colour is decided on the first picture it goes on and kept for the rest, so the logo doesn't flash
        /// between white and black as it plays.
        /// </summary>
        /// <exception cref="ConversionRefusedException">
        /// None is chosen (error.watermark_no_logo), or it is missing or can't be read (error.watermark_logo).
        /// </exception>
        public static Logo Open(WatermarkOptions watermark, bool settle = false)
        {
            var mark = watermark.Clamped();
            // None chosen yet: a shared or imported preset, which leaves the logo out.
            if (mark.Logo is null)
                throw new ConversionRefusedException("error.watermark_no_logo", "");
            if (WatermarkLogos.PathOf(mark.Logo) is not { } path || !File.Exists(path))
                throw Refused(mark);
            WatermarkLogos.MarkUsed(path);
            var logo = new Logo(mark, path, settle);
            logo._picture = logo.Read();
            (logo._width, logo._height) = (logo._picture.Width, logo._picture.Height);
            return logo;
        }

        /// <summary>
        /// The logo <paramref name="watermark"/> describes, drawn from <paramref name="picture"/>, which stays the
        /// caller's: a picture read once with <see cref="Preview"/> serves every drawing of a preview.
        /// </summary>
        public static Logo Over(WatermarkOptions watermark, MagickImage picture) =>
            new(watermark.Clamped(), "", settle: false) { _picture = picture, _shared = true, _width = picture.Width, _height = picture.Height };

        /// <summary>
        /// The logo <paramref name="logo"/> names, at most <paramref name="maxSide"/> pixels on its longer side, for
        /// previews (<see cref="Over"/>); null when its copy is gone.
        /// </summary>
        /// <exception cref="ConversionRefusedException">The copy can't be read (error.watermark_logo).</exception>
        public static MagickImage? Preview(string? logo, int maxSide)
        {
            if (WatermarkLogos.PathOf(logo) is not { } path || !File.Exists(path))
                return null;
            var picture = new Logo(new WatermarkOptions { Logo = logo }, path, settle: false).Read();
            if (picture.Width > maxSide || picture.Height > maxSide)
            {
                picture.FilterType = FilterType.Lanczos;
                picture.Resize((uint)maxSide, (uint)maxSide);
            }
            return picture;
        }

        private static ConversionRefusedException Refused(WatermarkOptions mark) =>
            new("error.watermark_logo", mark.LogoName ?? mark.Logo ?? "");

        /// <summary>
        /// The logo picture, upright and in sRGB with its transparency: read as what its name says (PNG or WebP), else
        /// as what its first bytes say it is of the two (a WebP downloaded as ".png"). Never decoded past
        /// <see cref="MaxLogoSide"/>, nor when it is an animated WebP, whose header gives only its first frame's size
        /// though every frame is decoded (20 frames of 4096 × 4096 in 0.6 MB took 1.5 GB).
        /// </summary>
        private MagickImage Read()
        {
            var named = Path.GetExtension(_path) == ".webp" ? MagickFormat.WebP : MagickFormat.Png;
            foreach (var kind in new[] { named, BackdropComposer.Sniff(_path) }.Distinct())
            {
                if (kind is not (MagickFormat.Png or MagickFormat.WebP))
                    continue;
                try
                {
                    var settings = new MagickReadSettings { Format = kind };
                    var info = new MagickImageInfo(_path, settings);
                    if (!Fits(info) || kind == MagickFormat.WebP && IsAnimatedWebP(_path))
                        break;
                    var picture = new MagickImage(_path, settings);
                    picture.AutoOrient();
                    BackdropComposer.ToSrgb(picture);
                    picture.Alpha(AlphaAction.Set);
                    picture.ResetPage();
                    return picture;
                }
                catch (Exception ex) when (ex is MagickException or IOException or UnauthorizedAccessException)
                {
                }
            }
            throw Refused(_mark);
        }

        /// <summary>True for a WebP whose extended header (VP8X) has its animation flag.</summary>
        private static bool IsAnimatedWebP(string path)
        {
            Span<byte> header = stackalloc byte[21];
            using var file = File.OpenRead(path);
            return file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length && IsAnimatedWebP(header);
        }

        /// <inheritdoc cref="IsAnimatedWebP(string)"/>
        internal static bool IsAnimatedWebP(ReadOnlySpan<byte> content) =>
            content.Length >= 21 && content[12..16].SequenceEqual("VP8X"u8) && (content[20] & 0x02) != 0;

        /// <summary>
        /// Puts the logo on <paramref name="image"/>, transparency judged on <paramref name="background"/>.
        /// </summary>
        /// <exception cref="ConversionRefusedException">
        /// The logo's copy went away or changed since it was opened.
        /// </exception>
        public void Apply(IMagickImage<byte> image, string background)
        {
            var box = Place((int)image.Width, (int)image.Height, _width, _height, _mark);
            if (_layer is null || _layer.Width != box.Width || _layer.Height != box.Height)
            {
                _layer?.Dispose();
                _layer = null;
                _layer = Render(box.Width, box.Height);
                _asItIs = !IsOneTone(_layer);
            }
            // A logo in colour or of light and dark parts stays as it is (Automatic); a white, grey or black one takes
            // whichever stands out.
            var colour = _mark.Colour != WatermarkColour.Automatic || _asItIs ? _mark.Colour
                : _settled ?? StandsOut(image, box, background);
            if (_settle && colour != _mark.Colour)
                _settled = colour;
            using var layer = (MagickImage)_layer.Clone();
            if (colour != WatermarkColour.Automatic)
                Fill(layer, colour == WatermarkColour.White ? (byte)255 : (byte)0);
            if (_mark.Opacity < 100)
                layer.Evaluate(Channels.Alpha, EvaluateOperator.Multiply, _mark.Opacity / 100.0);

            // A grey picture (a black-and-white preset) takes a logo in colour in colour: KnifeLemon on #2093.
            if (colour == WatermarkColour.Automatic)
                SrgbLayers.MakeColour(image);
            // The logo's colours are sRGB: brought into the picture's own, as they are seen. Laid on as they were, red
            // on a CMYK picture came out teal.
            SrgbLayers.ToPictureColours(layer, image.ColorSpace, SrgbLayers.Through(image));
            image.Composite(layer, box.X, box.Y, CompositeOperator.Over, Channels.All);
            // Viewers that show a file's small previews would show the picture without the logo.
            AreaHider.DropPreviews(image);
        }

        /// <summary>
        /// The logo at <paramref name="width"/> × <paramref name="height"/>, with its transparency. A picture is
        /// resized as it is, not copied first; a second size reads it again. One given to <see cref="Over"/> is copied.
        /// </summary>
        private MagickImage Render(int width, int height)
        {
            if (_shared)
                return Resized((MagickImage)_picture!.Clone(), width, height);
            var picture = _picture ?? Read();
            _picture = null;
            return Resized(picture, width, height);
        }

        private static MagickImage Resized(MagickImage picture, int width, int height)
        {
            picture.FilterType = width < picture.Width ? FilterType.Lanczos : FilterType.Mitchell;
            picture.Resize(new MagickGeometry((uint)width, (uint)height) { IgnoreAspectRatio = true });
            return picture;
        }

        public void Dispose()
        {
            if (!_shared)
                _picture?.Dispose();
            _layer?.Dispose();
        }
    }
}
