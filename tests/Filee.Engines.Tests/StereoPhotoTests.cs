// 3D camera photos (.mpo and .jps, #2057). An MPO is two JPEGs in one file, the left eye's first; a JPS is one JPEG
// with both eyes side by side. Both are built here.

using System.Buffers.Binary;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using ImageMagick;

namespace Filee.Engines.Tests;

public class StereoPhotoTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    [Theory]
    [InlineData("png")]
    [InlineData("jpg")]
    [InlineData("webp")]
    [InlineData("tiff")]
    [InlineData("gif")]
    [InlineData("pdf")]
    public async Task An_mpo_becomes_one_picture_of_the_left_eye(string target)
    {
        var source = Path.Combine(fx.NewFolder(), "DSCF0001.MPO");
        File.WriteAllBytes(source, Mpo(Jpeg(MagickColors.Red), Jpeg(MagickColors.Blue)));

        var job = await fx.ConvertAsync([source], new Preset { TargetFormat = target });

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey}: {f.ErrorDetail}")));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("." + target, Path.GetExtension(output));
        if (target == "pdf")
        {
            using var pdf = PdfSharp.Pdf.IO.PdfReader.Open(output, PdfSharp.Pdf.IO.PdfDocumentOpenMode.Import);
            Assert.Equal(1, pdf.PageCount);
            return;
        }
        using var pictures = new MagickImageCollection(output);
        var picture = Assert.Single(pictures);
        Assert.Equal((96u, 48u), (picture.Width, picture.Height));
        AssertRed(picture, 48);
    }

    [Fact]
    public async Task A_jps_keeps_both_eyes_side_by_side()
    {
        var source = Path.Combine(fx.NewFolder(), "photo.jps");
        using (var pair = new MagickImage(MagickColors.Blue, 96, 48))
        {
            pair.Draw(new ImageMagick.Drawing.Drawables().FillColor(MagickColors.Red).Rectangle(0, 0, 47, 47));
            pair.Write(source, MagickFormat.Jpeg);
        }

        var job = await fx.ConvertAsync([source], new Preset { TargetFormat = "png" });

        Assert.Equal(JobState.Completed, job.State);
        using var picture = new MagickImage(Assert.Single(job.Outputs));
        Assert.Equal((96u, 48u), (picture.Width, picture.Height));
        AssertRed(picture, 10);
        var right = picture.GetPixels().GetPixel(85, 24).ToColor()!;
        Assert.True(right.B > 200 && right.R < 60, right.ToString());
    }

    private static void AssertRed(IMagickImage<byte> picture, int x)
    {
        var color = picture.GetPixels().GetPixel(x, 24).ToColor()!;
        Assert.True(color.R > 200 && color.B < 60, color.ToString());
    }

    private static byte[] Jpeg(IMagickColor<byte> color)
    {
        using var image = new MagickImage(color, 96, 48);
        return image.ToByteArray(MagickFormat.Jpeg);
    }

    /// <summary>Both JPEGs one after the other, with the first one's index of the pictures (CIPA DC-007, APP2 "MPF").</summary>
    private static byte[] Mpo(byte[] left, byte[] right)
    {
        // Three tags (version, number of pictures, their list), then 16 bytes for each picture: kind, size, offset.
        var index = new byte[4 + 8 + 2 + 3 * 12 + 4 + 2 * 16];
        "MPF\0"u8.CopyTo(index);
        var tiff = index.AsSpan(4);
        "II*\0"u8.CopyTo(tiff);
        Write(tiff, 4, 8);
        BinaryPrimitives.WriteUInt16LittleEndian(tiff[8..], 3);
        Tag(tiff[10..], 0xB000, 7, 4, BinaryPrimitives.ReadInt32LittleEndian("0100"u8));
        Tag(tiff[22..], 0xB001, 4, 1, 2);
        Tag(tiff[34..], 0xB002, 7, 32, 50);
        var firstSize = left.Length + 4 + index.Length;
        Write(tiff, 50, 0x20020002);
        Write(tiff, 54, firstSize);
        Write(tiff, 66, 0x00020002);
        Write(tiff, 70, right.Length);
        Write(tiff, 74, firstSize - 10); // from the index's own TIFF header: SOI, marker, length and "MPF\0" come before
        return [.. left[..2], 0xFF, 0xE2, (byte)((index.Length + 2) >> 8), (byte)(index.Length + 2), .. index, .. left[2..], .. right];

        static void Write(Span<byte> data, int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(data[at..], value);

        static void Tag(Span<byte> entry, ushort id, ushort type, int count, int value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(entry, id);
            BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], type);
            Write(entry, 4, count);
            Write(entry, 8, value);
        }
    }
}
