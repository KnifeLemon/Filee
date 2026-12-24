// OpenRaster layered art (.ora, #2057): read as the merged picture it keeps at its top, built here as Krita, MyPaint
// and GIMP lay the file out.

using System.IO.Compression;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using ImageMagick;

namespace Filee.Engines.Tests;

public class OpenRasterTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>
    /// A .ora as its editors write it: the mimetype first and stored, the stack's XML, a layer, a small thumbnail and the
    /// merged picture (left red, right transparent). <paramref name="merged"/> false leaves the merged picture out, and
    /// <paramref name="mergedEntry"/> puts it elsewhere under another entry name.
    /// </summary>
    private string Ora(bool merged = true, string name = "poster.ora", string mergedEntry = "mergedimage.png")
    {
        var path = Path.Combine(fx.NewFolder(), name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        Add(zip, "mimetype", "image/openraster"u8.ToArray(), CompressionLevel.NoCompression);
        Add(zip, "stack.xml", "<image w=\"64\" h=\"32\" version=\"0.0.3\"><stack><layer name=\"Background\" src=\"data/layer0.png\" x=\"0\" y=\"0\" opacity=\"1.0\" visibility=\"visible\" composite-op=\"svg:src-over\"/></stack></image>"u8.ToArray());
        // A layer and the thumbnail are other pictures: only the merged one is read.
        Add(zip, "data/layer0.png", Png(MagickColors.Blue, 64, 32));
        Add(zip, "Thumbnails/thumbnail.png", Png(MagickColors.Green, 16, 8));
        if (merged)
        {
            using var picture = new MagickImage(MagickColors.Transparent, 64, 32);
            picture.Draw(new ImageMagick.Drawing.Drawables().FillColor(MagickColors.Red).Rectangle(0, 0, 31, 31));
            Add(zip, mergedEntry, picture.ToByteArray(MagickFormat.Png));
        }
        return path;
    }

    private static byte[] Png(IMagickColor<byte> colour, uint width, uint height)
    {
        using var image = new MagickImage(colour, width, height);
        return image.ToByteArray(MagickFormat.Png);
    }

    private static void Add(ZipArchive zip, string name, byte[] data, CompressionLevel level = CompressionLevel.Optimal)
    {
        using var entry = zip.CreateEntry(name, level).Open();
        entry.Write(data);
    }

    [Fact]
    public async Task An_ora_converts_from_its_merged_picture()
    {
        var ora = Ora();
        Assert.Equal("ora", FormatRegistry.Detect(ora)!.Id);

        var job = await fx.ConvertAsync([ora], new Preset { TargetFormat = "png" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey}: {f.ErrorDetail}")));
        using var png = new MagickImage(Assert.Single(job.Outputs));
        Assert.Equal((64u, 32u), (png.Width, png.Height));
        using var pixels = png.GetPixels();
        Assert.Equal(MagickColors.Red, pixels.GetPixel(8, 16)!.ToColor());
        Assert.Equal(0, pixels.GetPixel(48, 16)!.ToColor()!.A); // transparent where the editor's canvas is
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("pdf")]
    public async Task An_ora_reaches_the_image_targets(string target)
    {
        var job = await fx.ConvertAsync([Ora()], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey}: {f.ErrorDetail}")));
        Assert.EndsWith("." + target, Assert.Single(job.Outputs));
    }

    [Fact]
    public async Task An_ora_without_its_merged_picture_says_so()
    {
        var job = await fx.ConvertAsync([Ora(merged: false)], new Preset { TargetFormat = "png" });
        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Contains("OpenRaster", file.ErrorDetail);
        Assert.Contains("mergedimage.png", file.ErrorDetail);
    }

    [Fact]
    public async Task A_merged_picture_under_another_entry_does_not_count()
    {
        var job = await fx.ConvertAsync([Ora(mergedEntry: "nested/mergedimage.png")], new Preset { TargetFormat = "png" });
        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Contains("mergedimage.png", file.ErrorDetail);
    }
}
