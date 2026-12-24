// The logo watermark (#2093) through the real image engine: the logo is sized from each picture's shorter side and
// placed at one of nine places with its margin, on the picture as it is seen (upright, resized), at its opacity; a
// white, grey or black logo becomes whichever of white and black stands out against the picture under it, a colour logo
// stays in colour (also on a black-and-white preset), and a logo that is missing or can't be read refuses the picture
// rather than writing it without the watermark.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using ImageMagick;

namespace Filee.Engines.Tests;

public sealed class WatermarkTests : IDisposable
{
    // The logo files the tests choose; Filee's copies go into the test run's logo folder (TestLogoFolder).
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "filee-watermark-tests", Guid.NewGuid().ToString("N")[..8]);

    public WatermarkTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    /// <summary>
    /// A logo of one colour, <paramref name="width"/> × <paramref name="height"/>, opaque, saved as Filee's copy.
    /// </summary>
    private string Logo(string colour, int width = 100, int height = 100, string extension = ".png")
    {
        using var logo = new MagickImage(new MagickColor(colour), (uint)width, (uint)height);
        logo.Alpha(AlphaAction.Set);
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N")[..6] + extension);
        logo.Write(path, extension == ".webp" ? MagickFormat.WebP : MagickFormat.Png);
        return WatermarkLogos.Import(path, WatermarkLogos.Folder);
    }

    private static WatermarkOptions Mark(string logo, WatermarkPosition position = WatermarkPosition.BottomRight, int size = 25,
        int margin = 4, int opacity = 100, WatermarkColour colour = WatermarkColour.Automatic) =>
        new() { Logo = logo, LogoName = "logo.png", Position = position, Size = size, Margin = margin, Opacity = opacity, Colour = colour };

    private static MagickImage Picture(string colour = "#808080", uint width = 400, uint height = 300) => new(new MagickColor(colour), width, height);

    private static (byte R, byte G, byte B) At(IMagickImage<byte> image, int x, int y)
    {
        var pixel = image.GetPixels().GetPixel(x, y).ToColor()!;
        return (pixel.R, pixel.G, pixel.B);
    }

    private static void Near((byte R, byte G, byte B) expected, (byte R, byte G, byte B) actual, int tolerance = 3) =>
        Assert.True(Math.Abs(expected.R - actual.R) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance && Math.Abs(expected.B - actual.B) <= tolerance,
            $"expected {expected}, got {actual}");

    [Fact]
    public void The_logo_s_longer_side_is_its_size_in_parts_of_the_shorter_side_and_it_sits_its_margin_from_the_corner()
    {
        using var image = Picture();
        // 300 is the shorter side: the logo is 75 px, 12 px from the right and bottom edges.
        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(Logo("#FF0000")) }, "png");

        Near((255, 0, 0), At(image, 400 - 12 - 1, 300 - 12 - 1));
        Near((255, 0, 0), At(image, 400 - 12 - 75, 300 - 12 - 75));
        Near((128, 128, 128), At(image, 400 - 12, 300 - 12));
        Near((128, 128, 128), At(image, 400 - 12 - 76, 300 - 12 - 76));
    }

    [Theory]
    [InlineData(400, 300)]
    [InlineData(300, 400)]
    [InlineData(1200, 300)]
    public void Tall_wide_and_panorama_pictures_get_a_logo_of_the_same_size(int width, int height)
    {
        var box = Watermarker.Place(width, height, 200, 100, Mark("x"));

        Assert.Equal((75, 38), (box.Width, box.Height));
    }

    [Theory]
    [InlineData(WatermarkPosition.TopLeft, 12, 12)]
    [InlineData(WatermarkPosition.Top, 162, 12)]
    [InlineData(WatermarkPosition.TopRight, 313, 12)]
    [InlineData(WatermarkPosition.Left, 12, 112)]
    [InlineData(WatermarkPosition.Centre, 162, 112)]
    [InlineData(WatermarkPosition.Right, 313, 112)]
    [InlineData(WatermarkPosition.BottomLeft, 12, 213)]
    [InlineData(WatermarkPosition.Bottom, 162, 213)]
    [InlineData(WatermarkPosition.BottomRight, 313, 213)]
    public void Each_of_the_nine_places_puts_the_logo_there(WatermarkPosition position, int x, int y)
    {
        var box = Watermarker.Place(400, 300, 100, 100, Mark("x", position));

        Assert.Equal((x, y, 75, 75), (box.X, box.Y, box.Width, box.Height));
    }

    [Fact]
    public void The_largest_logo_with_the_widest_margin_stays_inside_the_smallest_picture()
    {
        var box = Watermarker.Place(1, 1, 5000, 10, Mark("x", size: 1000, margin: 1000));

        Assert.True(box is { X: >= 0, Y: >= 0, Width: >= 1, Height: >= 1 } && box.X + box.Width <= 1 && box.Y + box.Height <= 1, box.ToString());
    }

    [Fact]
    public void The_opacity_lets_the_picture_show_through()
    {
        using var image = Picture("#000000");

        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(Logo("#FF0000"), opacity: 50) }, "png");

        Near((128, 0, 0), At(image, 400 - 12 - 30, 300 - 12 - 30), tolerance: 4);
    }

    [Theory]
    [InlineData("#FFFFFF", "#FFFFFF", 0)]     // white on white: black
    [InlineData("#000000", "#FFFFFF", 0)]     // black on white: stays black
    [InlineData("#FFFFFF", "#000000", 255)]   // white on black: stays white
    [InlineData("#000000", "#101010", 255)]   // black on very dark: white
    [InlineData("#9A9A9A", "#F0F0F0", 0)]     // grey on light: black
    [InlineData("#9A9A9A", "#303030", 255)]   // grey on dark: white
    // Either side of the switch point (relative luminance 0.179, where both have the same contrast ratio).
    [InlineData("#FFFFFF", "#757575", 255)]   // 0.178: white
    [InlineData("#FFFFFF", "#767676", 0)]     // 0.181: black
    [InlineData("#FFFFFF", "#808080", 0)]     // mid grey, 0.216: black (5.3 against 3.9), not the half-way white
    // Colours by their luminance, not their brightness: pure blue is dark (0.07), pure green light (0.72).
    [InlineData("#FFFFFF", "#0000FF", 255)]
    [InlineData("#000000", "#00FF00", 0)]
    public void Automatic_turns_a_white_grey_or_black_logo_into_whichever_stands_out(string logo, string picture, byte drawn)
    {
        using var image = Picture(picture);

        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(Logo(logo)) }, "png");

        Near((drawn, drawn, drawn), At(image, 400 - 12 - 30, 300 - 12 - 30));
    }

    [Theory]
    [InlineData(false)]   // a black mark on white, saved without transparency (a scan, a JPEG made PNG)
    [InlineData(true)]    // a black mark and a white one on transparency
    public void Automatic_keeps_a_logo_of_black_and_white_parts_as_it_is(bool transparent)
    {
        // Made one colour, it would be a solid block, or lose the parts that tell it apart.
        var file = Path.Combine(_dir, "two-tone.png");
        using (var two = new MagickImage(transparent ? MagickColors.Transparent : MagickColors.White, 100, 100))
        {
            if (transparent)
                two.Draw(new ImageMagick.Drawing.Drawables().FillColor(MagickColors.White).Rectangle(0, 0, 99, 24));
            two.Draw(new ImageMagick.Drawing.Drawables().FillColor(MagickColors.Black).Rectangle(25, 25, 74, 74));
            two.Write(file, MagickFormat.Png);
        }
        using var image = Picture();

        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(WatermarkLogos.Import(file, WatermarkLogos.Folder)) }, "png");

        // The logo is 75 px, 12 px from the corner: its middle black, its top band white.
        Near((0, 0, 0), At(image, 400 - 12 - 37, 300 - 12 - 37));
        Near((255, 255, 255), At(image, 400 - 12 - 37, 300 - 12 - 75 + 5));
    }

    [Fact]
    public void Automatic_decides_by_the_area_under_the_logo_not_the_whole_picture()
    {
        // A dark picture with a white sky in the top left corner: a white logo there turns black, one at the bottom
        // right stays white.
        using var picture = Picture("#101010");
        using (var sky = new MagickImage(MagickColors.White, 150, 150))
            picture.Composite(sky, 0, 0, CompositeOperator.Over);
        var logo = Logo("#FFFFFF");
        using var topLeft = picture.Clone();
        using var bottomRight = picture.Clone();

        ImageEncoder.ApplyOptions(topLeft, new ImageOptions { Watermark = Mark(logo, WatermarkPosition.TopLeft) }, "png");
        ImageEncoder.ApplyOptions(bottomRight, new ImageOptions { Watermark = Mark(logo) }, "png");

        Near((0, 0, 0), At(topLeft, 40, 40));
        Near((255, 255, 255), At(bottomRight, 400 - 12 - 30, 300 - 12 - 30));
    }

    [Fact]
    public void Automatic_judges_the_whole_area_under_the_logo_not_its_middle()
    {
        // The logo's area is black in its top fifth and white below: by its mean it is light (black logo), by its
        // middle or its top it would be read as something else.
        using var picture = Picture("#FFFFFF");
        using (var band = new MagickImage(MagickColors.Black, 400, 300 - 12 - 75 + 15))
            picture.Composite(band, 0, 0, CompositeOperator.Over);

        ImageEncoder.ApplyOptions(picture, new ImageOptions { Watermark = Mark(Logo("#FFFFFF")) }, "png");

        Near((0, 0, 0), At(picture, 400 - 12 - 30, 300 - 12 - 30));
    }

    [Fact]
    public void Automatic_judges_a_CMYK_picture_as_it_is_seen()
    {
        // A light CMYK print file: its numbers read as RGB would be dark, and the white logo would vanish into it.
        using var image = Picture("#F0F0F0");
        Assert.True(image.TransformColorSpace(ColorProfiles.SRGB, ColorProfiles.CoatedFOGRA39));

        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(Logo("#FFFFFF")) }, "jpg");

        using var seen = image.Clone();
        seen.TransformColorSpace(ColorProfiles.SRGB);
        var drawn = At(seen, 400 - 12 - 30, 300 - 12 - 30);
        Assert.True(drawn.R < 60 && drawn.G < 60 && drawn.B < 60, $"logo: {drawn}");
    }

    /// <summary>A white ring on transparency, 100 × 100, saved as Filee's copy: a PNG, or an SVG.</summary>
    private string Ring(string extension)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N")[..6] + extension);
        if (extension == ".svg")
            File.WriteAllText(path, "<svg xmlns='http://www.w3.org/2000/svg' width='100' height='100'>"
                + "<circle cx='50' cy='50' r='40' fill='none' stroke='#FFFFFF' stroke-width='16'/></svg>");
        else
        {
            using var ring = new MagickImage(MagickColors.Transparent, 100, 100);
            new ImageMagick.Drawing.Drawables().FillColor(MagickColors.Transparent).StrokeColor(MagickColors.White).StrokeWidth(16)
                .Circle(50, 50, 50, 10).Draw(ring);
            ring.Write(path, MagickFormat.Png);
        }
        return Watermarker.ImportLogo(path, WatermarkLogos.Folder);
    }

    [Theory]
    [InlineData(".png", WatermarkColour.Automatic)]
    [InlineData(".png", WatermarkColour.White)]
    [InlineData(".svg", WatermarkColour.Automatic)]
    [InlineData(".svg", WatermarkColour.Black)]
    public void A_logo_s_transparent_parts_leave_the_picture_as_it_was(string extension, WatermarkColour colour)
    {
        // The ring's middle and the logo box's corners are see-through: the picture shows there, not a box.
        using var image = Picture("#3070B0");

        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(Ring(extension), colour: colour) }, "png");

        int left = 400 - 12 - 75, top = 300 - 12 - 75;
        Near((48, 112, 176), At(image, left + 37, top + 37));   // the ring's middle
        Near((48, 112, 176), At(image, left + 2, top + 2));     // a corner of the box
        Assert.NotEqual((48, 112, 176), At(image, left + 37, top + 7));   // on the ring
    }

    [Theory]
    [InlineData(WatermarkColour.Automatic, "#FFFFFF", 30, 144, 255)]
    [InlineData(WatermarkColour.White, "#FFFFFF", 255, 255, 255)]
    [InlineData(WatermarkColour.Black, "#000000", 0, 0, 0)]
    public void A_colour_logo_stays_in_colour_unless_white_or_black_is_chosen(WatermarkColour colour, string picture, byte r, byte g, byte b)
    {
        using var image = Picture(picture);

        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(Logo("#1E90FF"), colour: colour) }, "png");

        Near((r, g, b), At(image, 400 - 12 - 30, 300 - 12 - 30));
    }

    [Fact]
    public void A_transparent_picture_is_judged_on_the_colour_a_format_without_transparency_fills_it_with()
    {
        // A see-through PNG saved as JPG gets the preset's background (white): a white logo on it would vanish.
        using var image = new MagickImage(MagickColors.Transparent, 400, 300);

        ImageEncoder.ApplyOptions(image, new ImageOptions { Background = "#FFFFFF", Watermark = Mark(Logo("#FFFFFF")) }, "jpg");

        Near((0, 0, 0), At(image, 400 - 12 - 30, 300 - 12 - 30));
    }

    [Theory]
    [InlineData(BackdropKind.Color, "#101010", "#101010", 255)]
    [InlineData(BackdropKind.Color, "#F0F0F0", "#F0F0F0", 0)]
    [InlineData(BackdropKind.Gradient, "#000000", "#202020", 255)]
    public void A_transparent_picture_set_on_a_background_is_judged_on_that_background(BackdropKind kind, string from, string to, byte drawn)
    {
        // Add background lays the picture on its look after the logo is drawn: see-through parts show the look, not
        // the preset's background colour (white here).
        using var image = new MagickImage(MagickColors.Transparent, 400, 300);
        var look = new BackdropOptions { Kind = kind, Color = from, From = from, To = to, Shadow = 0, Corners = 0 };

        ImageEncoder.ApplyOptions(image, new ImageOptions { Background = "#FFFFFF", Backdrop = look, Watermark = Mark(Logo("#FFFFFF")) }, "png");

        var at = BackdropComposer.LayoutOf(400, 300, look);
        Near((drawn, drawn, drawn), At(image, at.X + 400 - 12 - 30, at.Y + 300 - 12 - 30));
    }

    [Fact]
    public void The_small_previews_of_the_picture_without_its_logo_are_dropped()
    {
        // As with marks and hidden parts: viewers that show a file's small previews would show it without the logo.
        using var image = Picture();
        image.SetProfile(new ImageProfile("8bim", [0x38, 0x42, 0x49, 0x4D, 0x04, 0x0C, 0, 0, 0, 0, 0, 0]));
        var exif = new ExifProfile();
        exif.SetValue(ExifTag.Make, "Phone");
        image.SetProfile(exif);

        ImageEncoder.ApplyOptions(image, new ImageOptions { KeepMetadata = true, Watermark = Mark(Logo("#FFFFFF")) }, "png");

        Assert.False(image.HasProfile("8bim"));
        Assert.Equal("Phone", image.GetExifProfile()?.GetValue(ExifTag.Make)?.Value);
    }

    [Fact]
    public void A_colour_logo_stays_in_colour_on_a_black_and_white_preset()
    {
        using var image = Picture("#20A020");

        ImageEncoder.ApplyOptions(image, new ImageOptions { Grayscale = true, Watermark = Mark(Logo("#FF0000")) }, "png");

        Near((255, 0, 0), At(image, 400 - 12 - 30, 300 - 12 - 30));
        var grey = At(image, 20, 20);
        Assert.True(grey.R == grey.G && grey.G == grey.B, $"the picture is grey: {grey}");
    }

    [Fact]
    public void The_logo_goes_on_the_picture_as_it_is_seen_upright_and_at_its_final_size()
    {
        // Stored 300 × 400 with "turn right" in its EXIF: seen 400 × 300. Resized to a long edge of 200: 200 × 150, a
        // logo of 37 or 38 px, 6 px from the bottom right corner of the upright picture.
        using var image = Picture("#808080", 300, 400);
        image.Orientation = Orientation.RightTop;

        ImageEncoder.ApplyOptions(image, new ImageOptions { Resize = ResizeMode.LongEdge, LongEdge = 200, Watermark = Mark(Logo("#FF0000")) }, "png");

        Assert.Equal((200u, 150u), (image.Width, image.Height));
        Near((255, 0, 0), At(image, 200 - 6 - 2, 150 - 6 - 2));
        Near((255, 0, 0), At(image, 200 - 6 - 36, 150 - 6 - 36));
        Near((128, 128, 128), At(image, 200 - 6 - 40, 150 - 6 - 40));
    }

    [Fact]
    public void A_CMYK_picture_gets_the_logo_in_its_own_colours()
    {
        using var image = Picture("#808080");
        image.ColorSpace = ColorSpace.CMYK;

        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(Logo("#FF0000")) }, "jpg");

        using var seen = image.Clone();
        seen.ColorSpace = ColorSpace.sRGB;
        Near((255, 0, 0), At(seen, 400 - 12 - 30, 300 - 12 - 30), tolerance: 6);
        Near((128, 128, 128), At(seen, 20, 20), tolerance: 6);
    }

    [Fact]
    public void A_CMYK_picture_with_a_print_profile_gets_the_logo_through_it()
    {
        using var image = Picture("#808080");
        // As a print file is made: converted through the profile, which stays embedded (setting the colour space
        // alone would drop it).
        Assert.True(image.TransformColorSpace(ColorProfiles.SRGB, ColorProfiles.CoatedFOGRA39));
        Assert.Equal(ColorSpace.CMYK, image.GetColorProfile()?.ColorSpace);

        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(Logo("#FF0000")) }, "jpg");

        using var seen = image.Clone();
        seen.TransformColorSpace(ColorProfiles.SRGB);
        var red = At(seen, 400 - 12 - 30, 300 - 12 - 30);
        // FOGRA39 can't print sRGB's pure red: the nearest red it has.
        Assert.True(red.R > 200 && red.G < 70 && red.B < 70, $"red: {red}");
    }

    [Fact]
    public void A_picture_with_a_wide_gamut_profile_shows_the_logo_in_its_sRGB_colours()
    {
        // Laid on as numbers, sRGB's orange read through Adobe RGB comes out another orange: the brand's colour shifts.
        using var image = Picture("#808080");
        image.SetProfile(ColorProfiles.AdobeRGB1998);

        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(Logo("#E07020")) }, "png");

        using var seen = image.Clone();
        seen.TransformColorSpace(ColorProfiles.SRGB);
        Near((0xE0, 0x70, 0x20), At(seen, 400 - 12 - 30, 300 - 12 - 30), tolerance: 4);
    }

    [Fact]
    public void A_WebP_logo_is_drawn_too()
    {
        using var image = Picture();

        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(Logo("#FF0000", extension: ".webp")) }, "png");

        Near((255, 0, 0), At(image, 400 - 12 - 30, 300 - 12 - 30), tolerance: 6);
    }

    [Fact]
    public void An_SVG_logo_is_drawn_into_a_picture_once_when_it_is_chosen()
    {
        // Drawn at 3000 pixels on its longer side, then sized as a picture logo is: no conversion reads the drawing
        // again (a complex one took seconds each time), and it stays sharp up to that size.
        var svg = Path.Combine(_dir, "mark.svg");
        File.WriteAllText(svg, "<svg xmlns='http://www.w3.org/2000/svg' width='20' height='10'><rect width='20' height='10' fill='#FF0000'/>"
            + "<rect x='10' width='10' height='10' fill='#0000FF'/></svg>");

        var logo = Watermarker.ImportLogo(svg, WatermarkLogos.Folder);

        Assert.EndsWith(".png", logo);
        using (var copy = new MagickImage(WatermarkLogos.PathOf(logo)!))
            Assert.Equal((3000u, 1500u), (copy.Width, copy.Height));
        using var image = Picture();
        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(logo) }, "png");
        // 75 × 38, red then blue, each its own colour 3 pixels from where they meet (sized as any 3000-pixel logo).
        Near((255, 0, 0), At(image, 400 - 12 - 75 + 34, 300 - 12 - 20));
        Near((0, 0, 255), At(image, 400 - 12 - 75 + 41, 300 - 12 - 20));
        Near((128, 128, 128), At(image, 400 - 12 - 74, 300 - 12 - 40));
    }

    [Theory]
    [InlineData(39, 20)]      // 3000 / 39 times 39 is just over 3000 in single precision
    [InlineData(169, 20)]
    [InlineData(20, 309)]
    [InlineData(100, 20)]
    [InlineData(7, 3)]
    public void An_SVG_of_any_size_is_drawn_at_3000_pixels_on_its_longer_side_and_can_be_used(int width, int height)
    {
        var svg = Path.Combine(_dir, $"mark-{width}x{height}.svg");
        File.WriteAllText(svg, $"<svg xmlns='http://www.w3.org/2000/svg' width='{width}' height='{height}'>"
            + $"<rect width='{width}' height='{height}' fill='#FF0000'/></svg>");

        var logo = Watermarker.ImportLogo(svg, WatermarkLogos.Folder);

        using (var copy = new MagickImage(WatermarkLogos.PathOf(logo)!))
            Assert.Equal(3000u, Math.Max(copy.Width, copy.Height));
        using var image = Picture();
        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(logo) }, "png");
    }

    [Theory]
    [InlineData("notes.png", 0, 0)]        // not a picture
    [InlineData("wide.png", 3001, 10)]     // over the limit
    public void A_picture_that_can_t_be_a_logo_is_refused_when_it_is_chosen_and_not_kept(string name, int width, int height)
    {
        var file = Path.Combine(_dir, name);
        if (width == 0)
            File.WriteAllText(file, "not a picture " + Guid.NewGuid());   // a copy of its own, not another test's
        else
            using (var wide = new MagickImage(new MagickColor("#FE0102"), (uint)width, (uint)height))   // its own, too
                wide.Write(file, MagickFormat.Png);

        Assert.Throws<ConversionRefusedException>(() => Watermarker.ImportLogo(file, WatermarkLogos.Folder));
        Assert.False(File.Exists(WatermarkLogos.PathOf(WatermarkLogos.NameFor(name, File.ReadAllBytes(file)))));
    }

    [Fact]
    public void An_SVG_that_isn_t_a_drawing_is_refused_when_it_is_chosen()
    {
        var svg = Path.Combine(_dir, "notes.svg");
        File.WriteAllText(svg, "not a drawing");

        Assert.Throws<ConversionRefusedException>(() => Watermarker.ImportLogo(svg, WatermarkLogos.Folder));
        Assert.Empty(Directory.EnumerateFiles(WatermarkLogos.Folder, "*.svg"));
    }

    [Theory]
    // None chosen yet (a shared or imported preset): choosing one in the preset is the way on, not trying again.
    [InlineData(null, "error.watermark_no_logo")]
    [InlineData("0123456789abcdef0123456789abcdef.png", "error.watermark_logo")]   // a copy that isn't there (deleted)
    [InlineData("../settings.json", "error.watermark_logo")]
    public void A_logo_that_is_missing_refuses_the_picture_instead_of_writing_it_without(string? logo, string key)
    {
        using var image = Picture();

        var refused = Assert.Throws<ConversionRefusedException>(() =>
            ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(logo!) }, "png"));

        Assert.Equal(key, refused.ErrorKey);
    }

    [Fact]
    public void A_logo_file_that_isn_t_a_picture_refuses_the_picture()
    {
        var fake = Path.Combine(_dir, "fake.png");
        File.WriteAllText(fake, "not a picture");
        var logo = WatermarkLogos.Import(fake, WatermarkLogos.Folder);
        using var image = Picture();

        var refused = Assert.Throws<ConversionRefusedException>(() =>
            ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(logo) }, "png"));

        Assert.Equal("error.watermark_logo", refused.ErrorKey);
    }

    [Fact]
    public void Drawing_a_logo_marks_its_copy_as_used()
    {
        // A copy nothing names is kept while something still draws with it (a command-line watch on an old preset).
        var logo = Logo("#FF0000");
        var copy = WatermarkLogos.PathOf(logo)!;
        File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddDays(-31));
        using var image = Picture();

        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(logo) }, "png");

        Assert.True(File.GetLastWriteTimeUtc(copy) > DateTime.UtcNow.AddMinutes(-5));
    }

    [Theory]
    [InlineData(3001, 10)]
    [InlineData(10, 3001)]
    public void A_logo_over_3000_pixels_on_a_side_is_refused_rather_than_drawn(int width, int height)
    {
        // Reading and sizing a 4096 × 4096 logo took about 1.4 s of processor time that Cancel can't reach; 3000 × 3000
        // about half.
        var big = Path.Combine(_dir, "big.png");
        using (var logo = new MagickImage(MagickColors.Red, (uint)width, (uint)height))
            logo.Write(big, MagickFormat.Png);
        using var image = Picture();

        var refused = Assert.Throws<ConversionRefusedException>(() => ImageEncoder.ApplyOptions(image,
            new ImageOptions { Watermark = Mark(WatermarkLogos.Import(big, WatermarkLogos.Folder)) }, "png"));

        Assert.Equal("error.watermark_logo", refused.ErrorKey);
    }

    [Fact]
    public void A_logo_of_3000_by_3000_pixels_is_drawn()
    {
        var big = Path.Combine(_dir, "big.png");
        using (var logo = new MagickImage(MagickColors.Red, 3000, 3000))
            logo.Write(big, MagickFormat.Png);
        using var image = Picture();

        ImageEncoder.ApplyOptions(image,
            new ImageOptions { Watermark = Mark(WatermarkLogos.Import(big, WatermarkLogos.Folder)) }, "png");

        Near((255, 0, 0), At(image, 400 - 12 - 37, 300 - 12 - 37));
    }

    [Fact]
    public void An_animated_WebP_logo_is_refused()
    {
        // Its header gives the first frame's size, and the decoder reads every frame: 20 frames of 4096 × 4096 in a
        // 0.6 MB file took 1.5 GB.
        var animated = Path.Combine(_dir, "moving.webp");
        using (var frames = new MagickImageCollection())
        {
            frames.Add(new MagickImage(MagickColors.Red, 40, 40));
            frames.Add(new MagickImage(MagickColors.Blue, 40, 40));
            frames.Write(animated, MagickFormat.WebP);
        }
        using var image = Picture();

        var refused = Assert.Throws<ConversionRefusedException>(() => ImageEncoder.ApplyOptions(image,
            new ImageOptions { Watermark = Mark(WatermarkLogos.Import(animated, WatermarkLogos.Folder)) }, "png"));

        Assert.Equal("error.watermark_logo", refused.ErrorKey);
    }

    [Fact]
    public async Task Every_frame_of_an_animation_gets_the_logo_in_one_colour()
    {
        // The first frame is white, the second black: one colour for both, decided on the first, so the logo doesn't
        // flash between white and black as it plays.
        var gif = Path.Combine(_dir, "flash.gif");
        using (var frames = new MagickImageCollection())
        {
            foreach (var colour in new[] { MagickColors.White, new MagickColor("#202020") })
            {
                var frame = new MagickImage(colour, 200, 100) { AnimationDelay = 10 };
                frames.Add(frame);
            }
            await frames.WriteAsync(gif, MagickFormat.Gif, TestContext.Current.CancellationToken);
        }
        var preset = new Preset { TargetFormat = "gif", Image = { Watermark = Mark(Logo("#FFFFFF")) } };
        var output = Path.Combine(_dir, "out");
        Directory.CreateDirectory(output);

        var written = await new MagickImageConverter().ConvertAsync(new ConversionStep(gif, "gif", "gif", preset, new FixedOutput(Path.Combine(output, "flash.gif")), _dir),
            null, CancellationToken.None);

        using var result = new MagickImageCollection(Assert.Single(written));
        result.Coalesce();
        Assert.Equal(2, result.Count);
        // 100 is the shorter side: a 25 px logo, 4 px from the corner.
        Assert.All(result, frame => Near((0, 0, 0), At(frame, 200 - 4 - 12, 100 - 4 - 12), tolerance: 8));
    }

    [Fact]
    public async Task An_animation_s_logo_colour_is_judged_on_its_frames_as_they_are_seen()
    {
        // Each frame is dark with a white corner at the top left. Turned round, that corner is at the bottom right,
        // under the logo: a white logo there would vanish, so it is drawn black.
        var gif = Path.Combine(_dir, "turned.gif");
        using (var frames = new MagickImageCollection())
        {
            for (var i = 0; i < 2; i++)
            {
                var frame = new MagickImage(new MagickColor("#202020"), 200, 100) { AnimationDelay = 10 };
                frame.Draw(new ImageMagick.Drawing.Drawables().FillColor(MagickColors.White).Rectangle(0, 0, 59, 39));
                frames.Add(frame);
            }
            await frames.WriteAsync(gif, MagickFormat.Gif, TestContext.Current.CancellationToken);
        }
        var preset = new Preset { TargetFormat = "gif", Image = { Rotation = ImageRotation.Rotate180, Watermark = Mark(Logo("#FFFFFF")) } };
        var output = Path.Combine(_dir, "out");
        Directory.CreateDirectory(output);

        var written = await new MagickImageConverter().ConvertAsync(new ConversionStep(gif, "gif", "gif", preset, new FixedOutput(Path.Combine(output, "turned.gif")), _dir),
            null, CancellationToken.None);

        using var result = new MagickImageCollection(Assert.Single(written));
        result.Coalesce();
        Assert.All(result, frame => Near((0, 0, 0), At(frame, 200 - 4 - 12, 100 - 4 - 12), tolerance: 8));
    }

    [Fact]
    public void A_faint_colour_logo_stays_in_colour_on_a_black_and_white_preset()
    {
        using var image = Picture("#FFFFFF");

        ImageEncoder.ApplyOptions(image, new ImageOptions { Grayscale = true, Watermark = Mark(Logo("#FF0000"), opacity: 10) }, "png");

        // 10 % red over white: (255, 230, 230).
        Near((255, 230, 230), At(image, 400 - 12 - 30, 300 - 12 - 30), tolerance: 4);
    }

    [Fact]
    public void A_grey_picture_with_its_own_profile_keeps_its_greys_as_they_are_seen_under_a_colour_logo()
    {
        // A linear grey profile (gamma 1): its middle grey is seen as sRGB 187. Copied over as it is, it would be 128.
        using var image = Picture("#808080");
        image.ColorSpace = ColorSpace.Gray;
        image.ColorType = ColorType.Grayscale;
        image.SetProfile(new ColorProfile(AnnotationTests.GreyProfile(1.0)));

        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(Logo("#FF0000")) }, "png");

        if (image.GetColorProfile() is { } embedded)
            image.TransformColorSpace(embedded, ColorProfiles.SRGB);
        var grey = At(image, 20, 20);
        Assert.True(Math.Abs(grey.R - 187) <= 6 && grey.R == grey.G && grey.G == grey.B, $"grey {grey} instead of 187");
        Near((255, 0, 0), At(image, 400 - 12 - 30, 300 - 12 - 30), tolerance: 6);
    }

    [Theory]
    [InlineData("black")]
    [InlineData("#000000")]
    public void A_background_written_as_a_name_is_read_as_the_format_fills_it(string background)
    {
        using var image = new MagickImage(MagickColors.Transparent, 400, 300);

        ImageEncoder.ApplyOptions(image, new ImageOptions { Background = background, Watermark = Mark(Logo("#000000")) }, "jpg");

        Near((255, 255, 255), At(image, 400 - 12 - 30, 300 - 12 - 30));
    }

    [Fact]
    public void A_WebP_logo_saved_with_a_png_name_is_drawn()
    {
        // Downloaded logos are often named for another format than they are.
        var path = Path.Combine(_dir, "downloaded-logo.png");
        using (var webp = new MagickImage(new MagickColor("#FF0000"), 100, 100))
            webp.Write(path, MagickFormat.WebP);
        using var image = Picture();

        ImageEncoder.ApplyOptions(image, new ImageOptions { Watermark = Mark(WatermarkLogos.Import(path, WatermarkLogos.Folder)) }, "png");

        Near((255, 0, 0), At(image, 400 - 12 - 30, 300 - 12 - 30), tolerance: 8);
    }

    private sealed class FixedOutput(string path) : IOutputAllocator
    {
        public string? Allocate(string extension, string? suffix = null) => path;
    }
}
