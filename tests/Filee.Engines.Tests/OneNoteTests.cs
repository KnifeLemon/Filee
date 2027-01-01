// OneNote ink PNG rendering, transparency, builder placement and multi-byte path decoding tests.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.OneNote;

namespace Filee.Engines.Tests;

public sealed class OneNoteTests
{
    [Fact]
    public void Ink_strokes_render_to_a_transparent_png()
    {
        var ink = MakeInk(alpha: 255);

        var png = OneNoteInkRenderer.Render(ink);

        Assert.NotNull(png);
        var (width, height, pixels) = DecodePng(png!);
        Assert.True(width >= 10 && height >= 10);
        Assert.Equal(0, AlphaAt(pixels, width, 0, 0));
        var red = 0;
        for (var index = 0; index + 3 < pixels.Length; index += 4)
        {
            if (pixels[index] < 220 || pixels[index + 1] > 40 || pixels[index + 2] > 40 || pixels[index + 3] < 200)
                continue;
            red++;
        }
        Assert.True(red > 5, $"Expected red stroke pixels, found {red}.");
    }

    [Fact]
    public void Ink_strokes_keep_their_transparency()
    {
        var png = OneNoteInkRenderer.Render(MakeInk(alpha: 128));

        Assert.NotNull(png);
        var (width, _, pixels) = DecodePng(png!);
        var strongest = 0;
        for (var index = 3; index < pixels.Length; index += 4)
            strongest = Math.Max(strongest, pixels[index]);
        Assert.InRange(strongest, 80, 190);
        Assert.True(width > 0);
    }

    [Fact]
    public void Builder_writes_ink_as_an_image_paragraph()
    {
        var folder = Directory.CreateTempSubdirectory("filee-onenote-").FullName;
        try
        {
            var section = new OneNoteSection { DisplayName = "Ink notes" };
            var page = new OneNotePage { Width = 17, Height = 22 };
            page.Blocks.Add(new OneNoteParagraph
            {
                IsTitle = true,
                Runs = { new OneNoteRun { Text = "Ink" } },
            });
            page.Blocks.Add(MakeInk(alpha: 255));
            section.Pages.Add(page);

            var document = OneNoteDocumentBuilder.Build(section, folder);

            Assert.Equal("Ink notes", document.Title);
            var blocks = Assert.Single(document.Sections).Blocks;
            var imageParagraph = blocks.OfType<HParagraph>()
                .Single(paragraph => paragraph.Inlines.OfType<HImage>().Any());
            var image = imageParagraph.Inlines.OfType<HImage>().Single();
            Assert.EndsWith(".png", image.Path, StringComparison.Ordinal);
            Assert.True(File.Exists(image.Path));
            Assert.NotNull(image.Width);
            Assert.NotNull(image.Height);
            Assert.Equal(0x89, File.ReadAllBytes(image.Path)[0]);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Ink_paths_are_signed_multi_byte_values()
    {
        Assert.True(OneNoteSectionReader.TryDecodeMultiByteSigned([0x04, 0x06, 0x05], out var values));
        Assert.Equal([3L, -2L], values);

        Assert.True(OneNoteSectionReader.TryDecodeMultiByteSigned([0x04, 0x81, 0x01, 0x00], out values));
        Assert.Equal([-64L, 0L], values);

        Assert.False(OneNoteSectionReader.TryDecodeMultiByteSigned([0x04, 0x01], out _));
    }

    private static OneNoteInk MakeInk(byte alpha)
    {
        var ink = new OneNoteInk { Left = 0, Top = 0, Width = 200, Height = 200 };
        var stroke = new OneNoteInkStroke { Diameter = 60, Color = "#FF0000", Alpha = alpha };
        stroke.Points.Add(new OneNoteInkPoint(30, 100));
        stroke.Points.Add(new OneNoteInkPoint(170, 100));
        ink.Strokes.Add(stroke);
        return ink;
    }

    private static byte AlphaAt(byte[] pixels, int width, int x, int y) => pixels[(y * width + x) * 4 + 3];

    private static (int Width, int Height, byte[] Pixels) DecodePng(byte[] png)
    {
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
        var width = 0;
        var height = 0;
        using var compressed = new MemoryStream();
        for (var offset = 8; offset + 12 <= png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset, 4));
            var type = Encoding.ASCII.GetString(png, offset + 4, 4);
            if (type == "IHDR")
            {
                width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset + 8, 4));
                height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset + 12, 4));
                Assert.Equal(8, png[offset + 16]);
                Assert.Equal(6, png[offset + 17]);
            }
            else if (type == "IDAT")
            {
                compressed.Write(png, offset + 8, length);
            }
            else if (type == "IEND")
            {
                break;
            }
            offset += 12 + length;
        }
        Assert.True(width > 0 && height > 0);
        compressed.Position = 0;
        using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
        using var rows = new MemoryStream();
        zlib.CopyTo(rows);
        var raw = rows.ToArray();
        var stride = width * 4;
        var pixels = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            Assert.Equal(0, raw[y * (stride + 1)]);
            Buffer.BlockCopy(raw, y * (stride + 1) + 1, pixels, y * stride, stride);
        }
        return (width, height, pixels);
    }
}
