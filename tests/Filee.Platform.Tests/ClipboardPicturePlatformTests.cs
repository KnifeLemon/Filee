// Platform side of "Copy image" (#1597): Windows DIB ↔ BMP compatibility and clipboard formats, Linux wl-copy /
// xclip command choice and fallback, and the default no-op on other platforms.

using System.Buffers.Binary;
using Filee.Core.Platform;
using Filee.Platform.Linux;
using Filee.Platform.Windows;

namespace Filee.Platform.Tests;

public sealed class ClipboardPicturePlatformTests
{
    private static byte[] Rgba(int r, int g, int b, int a) => [(byte)r, (byte)g, (byte)b, (byte)a];

    [Fact]
    public void The_plain_dib_round_trips_through_a_bmp_file_and_back()
    {
        byte[] rgba = [.. Rgba(200, 100, 50, 255), .. Rgba(0, 0, 0, 0)];
        var dib = ClipboardDib.FromRgba(rgba, 2, 1);
        var bmp = ClipboardData.ToBmp(dib);

        Assert.NotNull(bmp);
        Assert.Equal("BM"u8.ToArray(), bmp[..2]);
        Assert.Equal(dib, ClipboardData.FromBmp(bmp));
    }

    [Fact]
    public void Filee_reads_the_v5_dib_with_alpha_and_its_embedded_profile()
    {
        var dib = ClipboardDib.FromRgbaV5(Rgba(200, 100, 50, 128), 1, 1, iccProfile: [1, 2, 3, 4]);
        var bmp = ClipboardData.ToBmp(dib);

        Assert.NotNull(bmp);
        Assert.Equal(bmp, ClipboardData.ToBmp(ClipboardData.FromBmp(bmp)!));
        Assert.Equal(0xFF000000u, BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(52)));
        Assert.Equal(128, dib[124 + 3]); // alpha byte of the BGRA pixel
        Assert.Equal(0x4D424544u, BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(56)));
    }

    [Fact]
    public void Windows_offers_png_dibv5_and_dib_without_any_file_format()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var picture = new ClipboardPicture([0x89, 0x50, 0x4E, 0x47], ClipboardDib.FromRgbaV5(Rgba(1, 2, 3, 4), 1, 1),
            ClipboardDib.FromRgba(Rgba(1, 2, 3, 4), 1, 1), [1, 2], 1, 1, true);

        var formats = WindowsClipboard.PictureFormats(picture).ToList();
        Assert.Equal(3, formats.Count);
        Assert.Equal(NativeMethods.RegisterClipboardFormat("PNG"), formats[0].Format);
        Assert.Equal(picture.Png, formats[0].Data);
        Assert.Equal(NativeMethods.CF_DIBV5, formats[1].Format);
        Assert.Equal(picture.DibV5, formats[1].Data);
        Assert.Equal(NativeMethods.CF_DIB, formats[2].Format);
        Assert.Equal(picture.Dib, formats[2].Data);
    }

    [Fact]
    public void Linux_tries_wl_copy_or_xclip_with_the_png_bytes_and_falls_back()
    {
        byte[] png = [0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3];
        var picture = new ClipboardPicture(png, null, null, null, 1, 1, false);
        var expected = LinuxClipboard.Commands().ToList();
        Assert.NotEmpty(expected);
        Assert.Contains(expected, c => c.Program is "wl-copy" or "xclip" && c.Args.Contains("image/png"));

        var tried = new List<string>();
        var wrote = LinuxClipboard.WritePicture(picture, (program, args, bytes) =>
        {
            tried.Add(program);
            Assert.Contains("image/png", args);
            Assert.Equal(png, bytes);
            return tried.Count == 2; // first clipboard owner unavailable, second succeeds
        });
        Assert.True(wrote);
        Assert.Equal(expected.Select(c => c.Program).Take(2), tried);

        Assert.False(LinuxClipboard.WritePicture(picture, (_, _, _) => false));
        Assert.False(LinuxClipboard.WritePicture(picture with { Png = [] }, (_, _, _) => true));
    }

    [Fact]
    public void Platforms_without_picture_clipboard_support_refuse_cleanly()
    {
        Assert.False(((IPlatformServices)new NullPlatformServices()).CopyPictureToClipboard(
            new ClipboardPicture([1], null, null, null, 1, 1, false)));
    }
}
