// The clipboard's bytes for the clipboard shortcut (TriggerGesture.Clipboard): the file list of CF_HDROP and the DIB of a
// copied picture. Pure parsing over bytes, so it can be tested anywhere and without the real clipboard, which
// WindowsClipboard reads and writes.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Filee.Core.Platform;

namespace Filee.Platform.Windows;

/// <summary>The clipboard formats Filee reads.</summary>
public enum ClipboardFormat
{
    /// <summary>CF_HDROP: files and folders copied in a file manager.</summary>
    Files,

    /// <summary>The registered "PNG" format.</summary>
    Png,

    /// <summary>CF_DIBV5.</summary>
    DibV5,

    /// <summary>CF_DIB.</summary>
    Dib,
}

public static class ClipboardData
{
    /// <summary>The size of DROPFILES, in front of its file names.</summary>
    private const int DropFilesHeader = 20;

    /// <summary>The size of BITMAPFILEHEADER, which a .bmp file has in front of its DIB.</summary>
    private const int FileHeader = 14;

    private const uint BiRgb = 0, BiBitFields = 3;

    private static ReadOnlySpan<byte> PngSignature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// The existing files and folders copied to the clipboard, else its picture ("PNG" first, then the DIB as a .bmp);
    /// null for neither. Copied files that are gone give null, not a picture. <paramref name="data"/> gives the bytes of
    /// a format, null when the clipboard doesn't have it.
    /// </summary>
    public static ClipboardContent? Read(Func<ClipboardFormat, byte[]?> data, Func<string, bool> exists)
    {
        if (data(ClipboardFormat.Files) is { } drop)
        {
            var files = ParseDropFiles(drop).Where(p => Path.IsPathFullyQualified(p) && exists(p))
                .Distinct(FileSystemPaths.Comparer).ToList();
            return files.Count > 0 ? ClipboardContent.OfFiles(files) : null;
        }

        if (data(ClipboardFormat.Png) is { } png && png.AsSpan().StartsWith(PngSignature))
            return ClipboardContent.OfPicture(png, "png");

        // CF_DIBV5 only when it carries transparency: Windows also makes it up from a CF_DIB, whose fourth byte is
        // zero, and read with an alpha mask such a picture would be invisible.
        var v5 = data(ClipboardFormat.DibV5);
        var bmp = v5 is not null && HasAlpha(v5) ? ToBmp(v5) : null;
        if (bmp is null && data(ClipboardFormat.Dib) is { } dib)
            bmp = ToBmp(dib);
        bmp ??= v5 is null ? null : ToBmp(v5);
        return bmp is null ? null : ClipboardContent.OfPicture(bmp, "bmp");
    }

    /// <summary>CF_HDROP's bytes for <paramref name="paths"/>: DROPFILES and the names in UTF-16, ended by an empty one.</summary>
    public static byte[] BuildDropFiles(IReadOnlyList<string> paths)
    {
        var names = Encoding.Unicode.GetBytes(string.Concat(paths.Select(p => p + "\0")) + "\0");
        var bytes = new byte[DropFilesHeader + names.Length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, DropFilesHeader); // pFiles
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 1);    // fWide
        names.CopyTo(bytes, DropFilesHeader);
        return bytes;
    }

    /// <summary>
    /// The names in CF_HDROP's bytes, in UTF-16 or the system's ANSI code page. A name cut off before its terminator is
    /// left out, since what is left of it could name another file or folder.
    /// </summary>
    public static IReadOnlyList<string> ParseDropFiles(byte[] bytes)
    {
        if (bytes.Length < DropFilesHeader)
            return [];
        var start = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        if (start < DropFilesHeader || start >= bytes.Length)
            return [];
        var wide = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(16)) != 0;
        var unit = wide ? 2 : 1;
        var names = new List<string>();
        var from = (int)start;
        for (var i = from; i <= bytes.Length - unit; i += unit)
        {
            if (bytes[i] != 0 || wide && bytes[i + 1] != 0)
                continue;
            if (i == from)
                break; // the empty name that ends the list
            names.Add(wide ? Encoding.Unicode.GetString(bytes, from, i - from) : Ansi(bytes.AsSpan(from, i - from)));
            from = i + unit;
        }
        return names;
    }

    private static string Ansi(ReadOnlySpan<byte> name)
    {
        var copy = new byte[name.Length + 1];
        name.CopyTo(copy);
        var pinned = GCHandle.Alloc(copy, GCHandleType.Pinned);
        try
        {
            return Marshal.PtrToStringAnsi(pinned.AddrOfPinnedObject()) ?? "";
        }
        finally
        {
            pinned.Free();
        }
    }

    /// <summary>
    /// A DIB (CF_DIB, CF_DIBV5) as a .bmp file; null when its header is unknown or broken, or its pixels are cut off.
    /// Uncompressed pictures only.
    /// </summary>
    public static byte[]? ToBmp(byte[] dib)
    {
        if (PixelOffset(dib) is not { } offset || dib.Length > Array.MaxLength - FileHeader)
            return null;
        var bmp = new byte[FileHeader + dib.Length];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), FileHeader + offset);
        dib.CopyTo(bmp, FileHeader);
        return bmp;
    }

    /// <summary>
    /// The DIB in a .bmp file, for CF_DIB; null when it isn't one or its pixels don't follow its header and colours
    /// directly, as CF_DIB has them.
    /// </summary>
    public static byte[]? FromBmp(byte[] bmp)
    {
        if (bmp.Length <= FileHeader || bmp[0] != 'B' || bmp[1] != 'M')
            return null;
        var dib = bmp[FileHeader..];
        return PixelOffset(dib) is { } offset && BinaryPrimitives.ReadUInt32LittleEndian(bmp.AsSpan(10)) == FileHeader + offset
            ? dib : null;
    }

    /// <summary>Where the pixels start in <paramref name="dib"/>, once all of it has been checked; null for a broken one.</summary>
    private static int? PixelOffset(ReadOnlySpan<byte> dib)
    {
        if (dib.Length < 40)
            return null;
        var header = BinaryPrimitives.ReadUInt32LittleEndian(dib);
        if (header is not (40 or 52 or 56 or 108 or 124) || header > dib.Length)
            return null;
        var width = BinaryPrimitives.ReadInt32LittleEndian(dib[4..]);
        var height = BinaryPrimitives.ReadInt32LittleEndian(dib[8..]);
        var planes = BinaryPrimitives.ReadUInt16LittleEndian(dib[12..]);
        var bits = BinaryPrimitives.ReadUInt16LittleEndian(dib[14..]);
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(dib[16..]);
        var colours = BinaryPrimitives.ReadUInt32LittleEndian(dib[32..]);
        if (width <= 0 || height is 0 or int.MinValue || planes != 1 || bits is not (1 or 4 or 8 or 16 or 24 or 32)
            || compression is not (BiRgb or BiBitFields) || compression == BiBitFields && bits is not (16 or 32))
            return null;
        if (bits <= 8)
        {
            if (colours > 1u << bits)
                return null;
            if (colours == 0)
                colours = 1u << bits;
        }
        else if (colours > 256)
            return null;

        // A 40-byte header has the three colour masks after it; the longer ones hold them.
        var offset = (long)header + (header == 40 && compression == BiBitFields ? 12 : 0) + colours * 4;
        var stride = ((long)width * bits + 31) / 32 * 4;
        var rows = Math.Abs((long)height);
        if (offset > dib.Length || stride > dib.Length || rows > (dib.Length - offset) / stride)
            return null;

        // Some clipboards repeat the masks after a V4 or V5 header: the pixels start after them.
        if (header >= 108 && compression == BiBitFields && dib.Length - offset - stride * rows >= 12
            && dib.Slice((int)offset, 12).SequenceEqual(dib.Slice(40, 12)))
            offset += 12;
        return (int)offset;
    }

    /// <summary>A 32-bit DIB with an alpha mask in its header and at least one pixel that isn't fully transparent.</summary>
    private static bool HasAlpha(byte[] dib)
    {
        if (PixelOffset(dib) is not { } offset || BinaryPrimitives.ReadUInt32LittleEndian(dib) < 108
            || BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14)) != 32)
            return false;
        var mask = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(52));
        if (mask == 0)
            return false;
        var pixels = (long)BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(4))
            * Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(8)));
        for (var i = 0L; i < pixels; i++)
            if ((BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan((int)(offset + i * 4))) & mask) != 0)
                return true;
        return false;
    }
}
