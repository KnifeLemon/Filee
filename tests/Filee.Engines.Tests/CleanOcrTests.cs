// "Clean": the recognizers give words with boxes in the picture's pixels, and the detectors find what is in them.

using System.Runtime.Versioning;
using Filee.Core.Redaction;
using Filee.Engines.Ocr;
using ImageMagick;
using ImageMagick.Drawing;

namespace Filee.Engines.Tests;

public class CleanOcrTests
{
    /// <summary>A white picture with <paramref name="lines"/> in black, one under another.</summary>
    internal static string MakeTextPicture(string folder, IReadOnlyList<string> lines, uint width = 1400, double size = 36, bool dark = false)
    {
        var height = (uint)(40 + lines.Count * size * 1.8);
        using var image = new MagickImage(dark ? MagickColors.Black : MagickColors.White, width, height);
        var draw = new Drawables().Font(OperatingSystem.IsWindows() ? "Arial" : "DejaVu-Sans").FontPointSize(size)
            .FillColor(dark ? MagickColors.White : MagickColors.Black);
        for (var i = 0; i < lines.Count; i++)
            draw.Text(20, 20 + size + i * size * 1.8, lines[i]);
        draw.Draw(image);
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N")[..6] + ".png");
        image.Write(path, MagickFormat.Png);
        return path;
    }

    private static string NewFolder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "filee-clean-tests", Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    [SupportedOSPlatform("windows10.0.10240")]
    public async Task Windows_ocr_reads_words_with_boxes_and_the_detectors_find_them()
    {
        Assert.SkipUnless(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240) && new WindowsOcr().IsAvailable,
            "Windows text recognition is only on Windows 10 and 11 with a recognizer language");
        var picture = MakeTextPicture(NewFolder(), ["Contact: jane.doe@example.com", "Server 192.168.10.42 is down"]);
        var page = await new WindowsOcr().RecognizeAsync(picture, TestContext.Current.CancellationToken);

        Assert.Equal(1400, page.Width);
        Assert.True(page.Lines.Count >= 2, $"lines: {string.Join(" | ", page.Lines.Select(l => l.Text))}");
        var hits = BoxMapper.Map(page, PiiDetectors.All);
        var email = Assert.Single(hits, h => h.Kind == PiiKind.Email);
        var ip = Assert.Single(hits, h => h.Kind == PiiKind.IpAddress);
        // The boxes are in the picture's own pixels (it was read at twice its size), on their own lines.
        Assert.InRange(email.Box.Y, 0, 90);
        Assert.InRange(ip.Box.Y, 50, 150);
        Assert.True(email.Box.X > 100, "the word before the address isn't covered");
        Assert.True(email.Box.Right < 1400);
    }

    [Fact]
    [SupportedOSPlatform("windows10.0.10240")]
    public async Task Windows_ocr_reads_light_text_on_dark()
    {
        Assert.SkipUnless(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240) && new WindowsOcr().IsAvailable,
            "Windows text recognition is only on Windows 10 and 11 with a recognizer language");
        var picture = MakeTextPicture(NewFolder(), [@"C:\Users\alice\Documents"], size: 18, dark: true);
        var page = await new WindowsOcr().RecognizeAsync(picture, TestContext.Current.CancellationToken);
        Assert.Contains(BoxMapper.Map(page, PiiDetectors.All), h => h.Kind == PiiKind.UserPath);
    }

    [Fact]
    public void A_turned_photo_is_read_upright_and_the_copy_goes_away()
    {
        // A phone photo stored 400 × 200 with EXIF orientation 6: shown (and covered by Pixelate / blur) 200 × 400.
        var path = Path.Combine(NewFolder(), "phone.jpg");
        using (var image = new MagickImage(MagickColors.White, 400, 200))
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)6); // RightTop: turn a quarter clockwise to show
            image.SetProfile(exif);
            image.Orientation = Orientation.RightTop;
            image.Write(path, MagickFormat.Jpeg);
        }
        string copy;
        using (var upright = OrientedPicture.Of(path))
        {
            copy = upright.Path;
            Assert.NotEqual(path, copy);
            Assert.Equal(200, upright.Width);
            Assert.Equal(400, upright.Height);
            Assert.True(File.Exists(copy));
        }
        Assert.False(File.Exists(copy));

        // An upright picture is read as it is.
        var plain = MakeTextPicture(NewFolder(), ["x"]);
        using var same = OrientedPicture.Of(plain);
        Assert.Equal(plain, same.Path);
    }

    [Fact]
    public void Tesseract_tsv_becomes_lines_of_words()
    {
        const string tsv = "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n" +
                           "1\t1\t0\t0\t0\t0\t0\t0\t800\t600\t-1\t\n" +
                           "5\t1\t1\t1\t1\t1\t10\t20\t50\t15\t96\tmail\n" +
                           "5\t1\t1\t1\t1\t2\t70\t20\t120\t15\t95\tx@y.io\n" +
                           "5\t1\t1\t1\t2\t1\t10\t50\t60\t15\t90\tsecond\n" +
                           "5\t1\t1\t1\t2\t2\t80\t50\t60\t15\t90\t \n";
        var page = TesseractOcrProvider.ParseTsv(tsv, 800, 600);
        Assert.Equal(["mail x@y.io", "second"], page.Lines.Select(l => l.Text));
        Assert.Equal(new TextBox(70, 20, 120, 15), page.Lines[0].Words[1].Box);
    }

    [Fact]
    public void Vision_lines_turn_into_pixel_boxes_from_the_top()
    {
        // Vision: parts of the picture from the bottom-left; a line at the top of a 1000 × 500 picture.
        var lines = new[] { new OcrLine(0.1, 0.9, 0.5, 0.05, [new OcrWord("hi", 0.1, 0.2)]) };
        var page = OcrLineConversion.ToPage(lines, 1000, 500);
        var box = page.Lines.Single().Words.Single().Box;
        Assert.Equal(100, box.X, 6);
        Assert.Equal(25, box.Y, 6);
        Assert.Equal(200, box.Width, 6);
        Assert.Equal(25, box.Height, 6);
    }
}
