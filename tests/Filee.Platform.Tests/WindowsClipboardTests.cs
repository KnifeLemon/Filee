// The Windows clipboard's bytes (CF_HDROP, CF_DIB) for the clipboard shortcut. The real clipboard is never touched.

using System.Buffers.Binary;
using System.Text;
using Filee.Core.Platform;
using Filee.Platform.Windows;

namespace Filee.Platform.Tests;

public class WindowsClipboardTests
{
    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 1];

    private static string Rooted(string name) => Path.Combine(Path.GetTempPath(), name);

    [Fact]
    public void Drop_files_go_round_in_utf16_with_any_name()
    {
        string[] paths = [Rooted("a.png"), Rooted("şğ ü 画像.jpg"), Rooted(new string('x', 300))];

        var bytes = ClipboardData.BuildDropFiles(paths);

        Assert.Equal(20, BinaryPrimitives.ReadInt32LittleEndian(bytes));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(16)));
        Assert.Equal([0, 0, 0, 0], bytes[^4..]);
        Assert.Equal(paths, ClipboardData.ParseDropFiles(bytes));
    }

    [Fact]
    public void Drop_files_in_ansi_are_read_too()
    {
        var bytes = new byte[20].Concat(Encoding.ASCII.GetBytes("C:\\a.png\0C:\\b.png\0\0")).ToArray();
        bytes[0] = 20;

        Assert.Equal(["C:\\a.png", "C:\\b.png"], ClipboardData.ParseDropFiles(bytes));
    }

    [Fact]
    public void A_cut_off_drop_list_keeps_only_whole_names()
    {
        var whole = ClipboardData.BuildDropFiles(["C:\\one", "C:\\two"]);

        Assert.Equal(["C:\\one", "C:\\two"], ClipboardData.ParseDropFiles(whole[..^2])); // no empty name at the end
        Assert.Equal(["C:\\one"], ClipboardData.ParseDropFiles(whole[..^4]));            // "two" without its terminator
        Assert.Equal(["C:\\one"], ClipboardData.ParseDropFiles(whole[..^5]));            // half a character
        Assert.Empty(ClipboardData.ParseDropFiles(whole[..12]));
        Assert.Empty(ClipboardData.ParseDropFiles(whole[..20]));
        whole[0] = 4; // names inside the header
        Assert.Empty(ClipboardData.ParseDropFiles(whole));
    }

    /// <summary>A bottom-up DIB of 2 x 1 pixels.</summary>
    private static byte[] Dib(int header, int bits, uint compression = 0, byte[]? extra = null, byte[]? pixels = null,
        uint colours = 0, uint alphaMask = 0)
    {
        var head = new byte[header];
        BinaryPrimitives.WriteInt32LittleEndian(head, header);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(head.AsSpan(14), (ushort)bits);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(16), compression);
        BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(32), colours);
        if (header >= 108)
        {
            Masks().CopyTo(head, 40);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(52), alphaMask);
        }
        return [.. head, .. extra ?? [], .. pixels ?? new byte[(2 * bits + 31) / 32 * 4]];
    }

    private static byte[] Masks()
    {
        var masks = new byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(masks, 0x00FF0000);
        BinaryPrimitives.WriteUInt32LittleEndian(masks.AsSpan(4), 0x0000FF00);
        BinaryPrimitives.WriteUInt32LittleEndian(masks.AsSpan(8), 0x000000FF);
        return masks;
    }

    private static int PixelsAt(byte[] dib)
    {
        var bmp = ClipboardData.ToBmp(dib);
        Assert.NotNull(bmp);
        Assert.Equal("BM"u8.ToArray(), bmp[..2]);
        Assert.Equal(bmp.Length, BinaryPrimitives.ReadInt32LittleEndian(bmp.AsSpan(2)));
        Assert.Equal(dib, bmp[14..]);
        return BinaryPrimitives.ReadInt32LittleEndian(bmp.AsSpan(10));
    }

    [Fact]
    public void A_dib_gets_the_file_header_with_its_pixel_offset()
    {
        Assert.Equal(54, PixelsAt(Dib(40, 24)));
        Assert.Equal(54, PixelsAt(Dib(40, 32)));
        Assert.Equal(66, PixelsAt(Dib(40, 32, compression: 3, extra: Masks())));
        Assert.Equal(138, PixelsAt(Dib(124, 32)));
        Assert.Equal(138, PixelsAt(Dib(124, 32, compression: 3)));
        Assert.Equal(150, PixelsAt(Dib(124, 32, compression: 3, extra: Masks()))); // masks repeated after V5
        Assert.Equal(54 + 1024, PixelsAt(Dib(40, 8, extra: new byte[1024])));
        Assert.Equal(54 + 8, PixelsAt(Dib(40, 8, extra: new byte[8], colours: 2)));
    }

    [Fact]
    public void A_broken_dib_is_refused()
    {
        var good = Dib(40, 32);
        Assert.Null(ClipboardData.ToBmp([]));
        Assert.Null(ClipboardData.ToBmp(good[..39]));
        Assert.Null(ClipboardData.ToBmp(good[..^1]));             // pixels cut off
        Assert.Null(ClipboardData.ToBmp(Dib(40, 8)));             // no room for the palette
        Assert.Null(ClipboardData.ToBmp(Dib(40, 8, colours: 257)));
        Assert.Null(ClipboardData.ToBmp(Dib(40, 32, colours: uint.MaxValue)));
        Assert.Null(ClipboardData.ToBmp(Dib(40, 32, compression: 1)));
        Assert.Null(ClipboardData.ToBmp(Dib(40, 24, compression: 3)));

        foreach (var (at, value) in new[]
        {
            (0, 12), (0, 1000), (4, 0), (4, -2), (4, int.MaxValue), (8, 0), (8, int.MinValue), (8, int.MaxValue),
        })
        {
            var bad = Dib(40, 32);
            BinaryPrimitives.WriteInt32LittleEndian(bad.AsSpan(at), value);
            Assert.Null(ClipboardData.ToBmp(bad));
        }
    }

    [Fact]
    public void A_bmp_gives_its_dib_back()
    {
        var dib = Dib(40, 24);
        Assert.Equal(dib, ClipboardData.FromBmp(ClipboardData.ToBmp(dib)!));

        var gap = ClipboardData.ToBmp(dib)!;
        gap[10]++; // pixels further on than CF_DIB has them
        Assert.Null(ClipboardData.FromBmp(gap));
        Assert.Null(ClipboardData.FromBmp(Png));
    }

    private static ClipboardContent? Read(Dictionary<ClipboardFormat, byte[]> clipboard, Func<string, bool>? exists = null) =>
        ClipboardData.Read(f => clipboard.GetValueOrDefault(f), exists ?? (_ => true));

    [Fact]
    public void Files_come_before_the_png_and_the_png_before_the_dib()
    {
        var clipboard = new Dictionary<ClipboardFormat, byte[]>
        {
            [ClipboardFormat.Files] = ClipboardData.BuildDropFiles([Rooted("a"), Rooted("a"), Rooted("gone"), "relative"]),
            [ClipboardFormat.Png] = Png,
            [ClipboardFormat.Dib] = Dib(40, 24),
        };

        var files = Read(clipboard, p => p != Rooted("gone"));
        Assert.Equal([Rooted("a")], files!.Files);
        Assert.Null(files.Picture);

        // Files that are gone give nothing, not the picture beside them.
        Assert.Null(Read(clipboard, _ => false));

        clipboard.Remove(ClipboardFormat.Files);
        Assert.Equal("png", Read(clipboard)!.PictureExtension);
        Assert.Equal(Png, Read(clipboard)!.Picture);

        clipboard[ClipboardFormat.Png] = [1, 2, 3]; // not a PNG
        Assert.Equal("bmp", Read(clipboard)!.PictureExtension);

        clipboard.Clear();
        Assert.Null(Read(clipboard));
    }

    [Fact]
    public void The_v5_dib_is_taken_only_for_its_transparency()
    {
        var dib = Dib(40, 32);
        var clear = Dib(124, 32, compression: 3, alphaMask: 0xFF000000);
        var alpha = Dib(124, 32, compression: 3, alphaMask: 0xFF000000, pixels: [1, 2, 3, 128, 0, 0, 0, 0]);
        int Length(byte[] v5, byte[]? plain)
        {
            var clipboard = new Dictionary<ClipboardFormat, byte[]> { [ClipboardFormat.DibV5] = v5 };
            if (plain is not null)
                clipboard[ClipboardFormat.Dib] = plain;
            return Read(clipboard)!.Picture!.Length - 14;
        }

        Assert.Equal(alpha.Length, Length(alpha, dib));
        Assert.Equal(dib.Length, Length(clear, dib));
        Assert.Equal(clear.Length, Length(clear, null));
        Assert.Equal(alpha.Length, Length(alpha, dib[..10]));
    }

    /// <summary>What a copy puts on the clipboard, and the memory it goes in; the clipboard itself is left alone.</summary>
    [Fact]
    public void A_copy_carries_the_files_and_a_single_picture()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var dir = Directory.CreateTempSubdirectory("filee-clipboard-").FullName;
        try
        {
            var png = Path.Combine(dir, "a.png");
            var bmp = Path.Combine(dir, "b.bmp");
            var dib = Dib(40, 24);
            File.WriteAllBytes(png, Png);
            File.WriteAllBytes(bmp, ClipboardData.ToBmp(dib)!);

            var one = WindowsClipboard.Formats([png]).ToList();
            Assert.Equal(3, one.Count);
            Assert.Equal(15u, one[0].Format); // CF_HDROP
            Assert.Equal([png], ClipboardData.ParseDropFiles(one[0].Data));
            Assert.Equal([1, 0, 0, 0], one[1].Data); // "Preferred DropEffect": copy
            Assert.Equal(Png, one[2].Data);

            var bitmap = WindowsClipboard.Formats([bmp]).Last();
            Assert.Equal(8u, bitmap.Format); // CF_DIB
            Assert.Equal(dib, bitmap.Data);

            Assert.Equal(2, WindowsClipboard.Formats([png, bmp]).Count());

            var memory = WindowsClipboard.ToGlobal(Png);
            Assert.NotEqual(0, memory);
            try
            {
                Assert.Equal(Png, WindowsClipboard.FromGlobal(memory, 1024)[..Png.Length]);
                Assert.Empty(WindowsClipboard.FromGlobal(memory, 4));
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeHGlobal(memory);
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
