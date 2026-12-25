// The Windows side of the clipboard shortcut as the app sees it: the .bmp made from a copied DIB is read by
// ImageMagick as the picture that was copied, and Settings > Shortcuts names Windows' own screenshot keys.

using System.Buffers.Binary;
using Filee.App.ViewModels.Pages;
using Filee.Core.Settings;
using Filee.Platform.Windows;
using ImageMagick;

namespace Filee.App.Tests;

public class WindowsClipboardPictureTests
{
    /// <summary>A 1 x 1 DIB; the masks are red, green, blue, and in a long header the alpha mask.</summary>
    private static byte[] Dib(int header, int bits, byte[] pixels, uint compression = 0, bool repeatMasks = false,
        byte[]? palette = null)
    {
        var head = new byte[header];
        BinaryPrimitives.WriteInt32LittleEndian(head, header);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(14), (ushort)bits);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(16), compression);
        var masks = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(masks, 0x00FF0000);
        BinaryPrimitives.WriteUInt32LittleEndian(masks.AsSpan(4), 0x0000FF00);
        BinaryPrimitives.WriteUInt32LittleEndian(masks.AsSpan(8), 0x000000FF);
        if (header >= 108)
        {
            masks.CopyTo(head, 40);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(52), 0xFF000000);
            "BGRs"u8.CopyTo(head.AsSpan(56)); // LCS_sRGB
        }
        var after = compression == 3 && (header == 40 || repeatMasks) ? masks : [];
        return [.. head, .. after, .. palette ?? [], .. pixels];
    }

    private static byte[] FirstPixel(byte[] dib)
    {
        using var image = new MagickImage(ClipboardData.ToBmp(dib)!);
        using var pixels = image.GetPixels();
        var colour = pixels.GetPixel(0, 0).ToColor()!;
        return [colour.R, colour.G, colour.B, colour.A];
    }

    [Fact]
    public void ImageMagick_reads_the_bmp_of_every_kind_of_dib()
    {
        // Pixels are stored blue, green, red.
        Assert.Equal([200, 100, 50, 255], FirstPixel(Dib(40, 24, [50, 100, 200, 0])));
        // The fourth byte of a plain 32-bit DIB is unused, usually zero: not transparency.
        Assert.Equal([200, 100, 50, 255], FirstPixel(Dib(40, 32, [50, 100, 200, 0])));
        Assert.Equal([200, 100, 50, 255], FirstPixel(Dib(40, 32, [50, 100, 200, 0], compression: 3)));
        Assert.Equal([200, 100, 50, 128], FirstPixel(Dib(124, 32, [50, 100, 200, 128], compression: 3)));
        Assert.Equal([200, 100, 50, 128], FirstPixel(Dib(124, 32, [50, 100, 200, 128], compression: 3, repeatMasks: true)));
        var palette = new byte[1024];
        (palette[4], palette[5], palette[6]) = (50, 100, 200);
        Assert.Equal([200, 100, 50, 255], FirstPixel(Dib(40, 8, [1, 0, 0, 0], palette: palette)));
    }

    [Fact]
    public void The_shortcuts_page_names_the_systems_screenshot_keys()
    {
        var shortcut = new TriggerGestureViewModel(new TriggerGesture { Kind = TriggerKind.KeyChord }, new KeyLocalizer(), () => { },
            clipboardAvailable: true);

        Assert.Equal(OperatingSystem.IsWindows() ? "triggers.clipboard_note_windows" : "triggers.clipboard_note", shortcut.ClipboardNote);
        Assert.Equal("triggers.clipboard_note", TriggerGestureViewModel.ClipboardNoteKey(windows: false));
        Assert.Equal("triggers.clipboard_note_windows", TriggerGestureViewModel.ClipboardNoteKey(windows: true));
    }
}
