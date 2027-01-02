// Generates graphics test inputs that ImageMagick can't write: GIMP XCF files, linear DNG camera RAW files, ICNS
// entries in Apple's legacy RLE format, Windows metafiles (through GDI), TIFFs with copies and masks beside their pages
// and SVG / EPS documents.

using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace Filee.Engines.Tests;

internal static class GraphicsBuilders
{
    // ───────────────────────── SVG and EPS ─────────────────────────

    /// <summary>A 400×200 drawing with a gradient, a Bézier path, a circle and text; transparent background.</summary>
    public const string Svg = """
        <?xml version="1.0" encoding="UTF-8"?>
        <svg xmlns="http://www.w3.org/2000/svg" width="400" height="200" viewBox="0 0 400 200">
          <defs>
            <linearGradient id="g" x1="0" y1="0" x2="1" y2="0">
              <stop offset="0" stop-color="#7F77DD"/>
              <stop offset="1" stop-color="#1D9E75"/>
            </linearGradient>
          </defs>
          <rect x="20" y="20" width="160" height="80" rx="12" fill="url(#g)"/>
          <path d="M 220 150 C 260 40, 320 40, 360 150 Z" fill="#E4572E" stroke="#222" stroke-width="3"/>
          <circle cx="200" cy="100" r="30" fill="#FF0000"/>
          <text x="20" y="170" font-family="Arial, sans-serif" font-size="28" fill="#222">Filee SVG 한글</text>
        </svg>
        """;

    /// <summary>A 200×100 EPS: a filled triangle and a line of text.</summary>
    public const string Eps = """
        %!PS-Adobe-3.0 EPSF-3.0
        %%BoundingBox: 0 0 200 100
        %%EndComments
        newpath 10 10 moveto 190 90 lineto 190 10 lineto closepath 0.2 0.5 0.8 setrgbcolor fill
        /Helvetica findfont 18 scalefont setfont 0 0 0 setrgbcolor 20 70 moveto (Filee EPS) show
        showpage
        %%EOF
        """;

    // ───────────────────────── TIFF ─────────────────────────

    /// <summary>
    /// A TIFF of plain grey pictures, each with its NewSubfileType (tag 254): 0 or 2 for a page, bit 0 for a smaller copy,
    /// bit 2 for a mask, which is stored with 1 bit a pixel. <paramref name="big"/> makes it a BigTIFF.
    /// </summary>
    public static byte[] Tiff(IReadOnlyList<(int Width, int Height, uint Type)> pictures, bool bigEndian = false, bool big = false)
    {
        var file = new List<byte>(bigEndian ? "MM"u8.ToArray() : "II"u8.ToArray());
        Number(big ? 43 : 42, 2);
        if (big)
        {
            Number(8, 2); // the size of an offset
            Number(0, 2);
        }
        foreach (var (width, height, type) in pictures)
        {
            var mask = (type & 4) != 0;
            var size = (mask ? (width + 7) / 8 : width) * height;
            // The offset of this directory, which comes after the picture's pixels; then the directory.
            var pixels = file.Count + (big ? 8 : 4);
            Number(pixels + size, big ? 8 : 4);
            file.AddRange(Enumerable.Repeat((byte)150, size));
            (int Tag, long Value)[] tags =
            [
                (254, type), (256, width), (257, height), (258, mask ? 1 : 8), (259, 1), (262, mask ? 4 : 1),
                (273, pixels), (277, 1), (278, height), (279, size),
            ];
            Number(tags.Length, big ? 8 : 2);
            foreach (var (tag, value) in tags)
            {
                Number(tag, 2);
                Number(4, 2); // LONG
                Number(1, big ? 8 : 4);
                Number(value, 4);
                if (big)
                    Number(0, 4);
            }
        }
        Number(0, big ? 8 : 4); // no further directory
        return [.. file];

        void Number(long value, int bytes)
        {
            for (var i = 0; i < bytes; i++)
                file.Add((byte)(value >> 8 * (bigEndian ? bytes - 1 - i : i)));
        }
    }

    // ───────────────────────── GIMP XCF ─────────────────────────

    /// <summary>A solid-colour XCF layer.</summary>
    public sealed record XcfLayer(string Name, int Width, int Height, int X, int Y, byte R, byte G, byte B, byte A = 255, bool Visible = true);

    /// <summary>
    /// Writes an 8-bit RGB XCF (format version 0, RLE tiles) with the layers given top-most first, as GIMP stores them.
    /// </summary>
    public static byte[] Xcf(int width, int height, params XcfLayer[] layers)
    {
        var w = new BigEndianWriter();
        w.Bytes("gimp xcf file\0"u8);
        w.U32(width);
        w.U32(height);
        w.U32(0); // RGB
        w.U32(17); w.U32(1); w.Byte(1); // PROP_COMPRESSION = RLE
        w.U32(0); w.U32(0);             // PROP_END

        var layerTable = w.Position;
        foreach (var _ in layers)
            w.U32(0);
        w.U32(0); // end of layers
        w.U32(0); // no channels

        for (var i = 0; i < layers.Length; i++)
        {
            var layer = layers[i];
            w.Patch(layerTable + 4 * i, w.Position);
            w.U32(layer.Width);
            w.U32(layer.Height);
            w.U32(1); // RGBA
            var name = Encoding.UTF8.GetBytes(layer.Name + "\0");
            w.U32(name.Length);
            w.Bytes(name);
            w.U32(6); w.U32(4); w.U32(255);                   // PROP_OPACITY
            w.U32(8); w.U32(4); w.U32(layer.Visible ? 1 : 0); // PROP_VISIBLE
            w.U32(15); w.U32(8); w.U32(layer.X); w.U32(layer.Y); // PROP_OFFSETS
            w.U32(7); w.U32(4); w.U32(0);                     // PROP_MODE normal
            w.U32(0); w.U32(0);                               // PROP_END
            var hierarchyPointer = w.Position;
            w.U32(0);
            w.U32(0); // no layer mask

            w.Patch(hierarchyPointer, w.Position);
            w.U32(layer.Width);
            w.U32(layer.Height);
            w.U32(4); // bytes per pixel
            var levelPointer = w.Position;
            w.U32(0);
            w.U32(0); // no smaller levels

            w.Patch(levelPointer, w.Position);
            w.U32(layer.Width);
            w.U32(layer.Height);
            var columns = (layer.Width + 63) / 64;
            var rows = (layer.Height + 63) / 64;
            var tileTable = w.Position;
            for (var t = 0; t < columns * rows; t++)
                w.U32(0);
            w.U32(0);
            for (var t = 0; t < columns * rows; t++)
            {
                w.Patch(tileTable + 4 * t, w.Position);
                var tileWidth = Math.Min(64, layer.Width - t % columns * 64);
                var tileHeight = Math.Min(64, layer.Height - t / columns * 64);
                foreach (var value in new[] { layer.R, layer.G, layer.B, layer.A })
                {
                    // One long run per channel: 127, 16-bit count, value.
                    w.Byte(127);
                    w.Byte((byte)(tileWidth * tileHeight >> 8));
                    w.Byte((byte)(tileWidth * tileHeight));
                    w.Byte(value);
                }
            }
        }
        return w.ToArray();
    }

    // ───────────────────────── DNG ─────────────────────────

    /// <summary>
    /// A minimal "linear" DNG (demosaiced RGB, 16 bit, uncompressed) as written by raw converters: enough for LibRaw.
    /// The left half is red, the right half blue.
    /// </summary>
    public static byte[] LinearDng(int width, int height, ushort orientation) => Dng(width, height, orientation, camera: null);

    /// <summary>
    /// A minimal linear DNG of a nearly black frame (#1890): every channel is low sensor noise (at most 160 of 65,535),
    /// red highest and green lowest as a camera's white balance leaves it. LibRaw's automatic brightness stretches its
    /// noise across the whole range; Filee's leaves it dark.
    /// </summary>
    public static byte[] DarkDng(int width, int height) =>
        Dng(width, height, 1, camera: null, rawPixels: DarkPixels(width, height));

    /// <summary>
    /// A minimal camera-style DNG: one 16-bit sample a pixel behind an RGGB colour filter, as a sensor records it, so
    /// LibRaw demosaics it and works out its white balance. The scene is warm (red over green over blue, as under
    /// tungsten light) in vertical stripes of 3 px that alternate light and dark, which each demosaicing fills in its
    /// own way.
    /// </summary>
    public static byte[] BayerDng(int width, int height) => Dng(width, height, 1, camera: null, bayer: true);

    /// <summary>
    /// <see cref="LinearDng"/> as a camera writes it: with an EXIF directory (exposure 10/13 s, f/6.3, ISO 100, 85 mm,
    /// lens, date, a maker note and a wrong picture size), GPS (45° 30' N, 73° 34' W), artist and copyright, XMP
    /// (rating 3), and a JPEG <paramref name="thumbnail"/> in IFD1 and again in a sub-directory of IFD1 (as Samsung's
    /// SRW has it). <paramref name="description"/> fills the image description (a long one makes the EXIF large).
    /// </summary>
    public static byte[] CameraDng(int width, int height, ushort orientation, byte[] thumbnail, string? description = null) =>
        Dng(width, height, orientation, (thumbnail, description));

    private static byte[] Dng(int width, int height, ushort orientation, (byte[] Thumbnail, string? Description)? camera,
        bool bayer = false, byte[]? rawPixels = null)
    {
        var pixels = rawPixels ?? (bayer ? WarmBayerPixels(width, height) : RedBluePixels(width, height));
        // XYZ → camera: the camera is linear sRGB, so this is the XYZ → linear sRGB matrix.
        int[] colorMatrix = [32406, -15372, -4986, -9689, 18758, 415, 557, -2040, 10570];
        var ifd0 = new List<(ushort Tag, ushort Type, uint Count, byte[] Value)>
        {
            (254, 4, 1, U32(0)),
            (256, 4, 1, U32((uint)width)),
            (257, 4, 1, U32((uint)height)),
            (258, 3, 3, [.. U16(16), .. U16(16), .. U16(16)]),
            (259, 3, 1, U16(1)),
            (262, 3, 1, U16(34892)), // LinearRaw
            (271, 2, 6, "Filee\0"u8.ToArray()),
            (272, 2, 5, "Test\0"u8.ToArray()),
            (273, 4, 1, U32(0)), // strip offset, set below
            (274, 3, 1, U16(orientation)),
            (277, 3, 1, U16(3)),
            (278, 4, 1, U32((uint)height)),
            (279, 4, 1, U32((uint)pixels.Length)),
            (284, 3, 1, U16(1)),
            (50706, 1, 4, [1, 4, 0, 0]),
            (50707, 1, 4, [1, 1, 0, 0]),
            (50708, 2, 11, "Filee Test\0"u8.ToArray()),
            (50717, 4, 1, U32(65535)),
            (50721, 10, 9, colorMatrix.SelectMany(v => (byte[])[.. U32((uint)v), .. U32(10000)]).ToArray()),
            (50728, 5, 3, [.. U32(1), .. U32(1), .. U32(1), .. U32(1), .. U32(1), .. U32(1)]),
            (50778, 3, 1, U16(21)), // D65
        };
        if (bayer)
        {
            Set16(ifd0, 258, [16]); // BitsPerSample: one sample
            Set16(ifd0, 262, [32803]); // CFA
            Set16(ifd0, 277, [1]); // SamplesPerPixel
            ifd0.AddRange(
            [
                (33421, 3, 2, [.. U16(2), .. U16(2)]), // CFARepeatPatternDim
                (33422, 1, 4, [0, 1, 1, 2]), // CFAPattern: R G / G B
                (50710, 1, 3, [0, 1, 2]), // CFAPlaneColor
                (50711, 3, 1, U16(1)), // CFALayout: rectangular
            ]);
            ifd0.Sort((a, b) => a.Tag.CompareTo(b.Tag));
        }
        if (camera is not { } extras)
        {
            using var linear = new MemoryStream();
            linear.Write("II*\0"u8);
            linear.Write(U32(8));
            Set(ifd0, 273, 8 + Size(ifd0));
            Write(linear, ifd0, 8, next: 0);
            linear.Write(pixels);
            return linear.ToArray();
        }

        var (thumbnail, description) = extras;
        var xmp = Encoding.UTF8.GetBytes("""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:xmp="http://ns.adobe.com/xap/1.0/" xmp:Rating="3"/></rdf:RDF></x:xmpmeta>
            """);
        if (description is not null)
        {
            var text = Encoding.ASCII.GetBytes(description + "\0");
            ifd0.Add((270, 2, (uint)text.Length, text));
        }
        ifd0.AddRange(
        [
            (282, 5, 1, [.. U32(300), .. U32(1)]), // XResolution: 300 dpi, which the decoded picture doesn't keep
            (283, 5, 1, [.. U32(300), .. U32(1)]), // YResolution
            (296, 3, 1, U16(2)), // ResolutionUnit: inches
            (315, 2, 9, "Kim Test\0"u8.ToArray()),
            (700, 1, (uint)xmp.Length, xmp),
            (33432, 2, 4, "CC0\0"u8.ToArray()),
            // Gamma 2.2, which the decoded sRGB picture isn't: in IFD0, where a Panasonic RW2 keeps it (ExifTool copies
            // it into the EXIF directory), and in the EXIF directory below.
            (42240, 5, 1, [.. U32(22), .. U32(10)]),
            (34665, 4, 1, U32(0)), // EXIF directory, set below
            (34853, 4, 1, U32(0)), // GPS directory, set below
        ]);
        // A TIFF directory's entries are in tag order.
        ifd0.Sort((a, b) => a.Tag.CompareTo(b.Tag));
        var makerNote = "Filee test maker note\0"u8.ToArray();
        var exif = new List<(ushort Tag, ushort Type, uint Count, byte[] Value)>
        {
            (33434, 5, 1, [.. U32(10), .. U32(13)]), // ExposureTime: 1/1.3 s, which ExifTool prints as 0.8
            (33437, 5, 1, [.. U32(63), .. U32(10)]), // FNumber
            (34855, 3, 1, U16(100)), // ISO
            (36864, 7, 4, "0232"u8.ToArray()), // ExifVersion
            (36867, 2, 20, "2024:05:06 07:08:09\0"u8.ToArray()), // DateTimeOriginal
            (37386, 5, 1, [.. U32(85), .. U32(1)]), // FocalLength
            (37500, 7, (uint)makerNote.Length, makerNote), // MakerNote
            (40962, 4, 1, U32(9999)), // PixelXDimension, not the picture's
            (40963, 4, 1, U32(9999)), // PixelYDimension
            (42036, 2, 16, "Filee 85mm F1.8\0"u8.ToArray()), // LensModel
            (42240, 5, 1, [.. U32(22), .. U32(10)]), // Gamma, here too (where cameras usually keep it)
        };
        var gps = new List<(ushort Tag, ushort Type, uint Count, byte[] Value)>
        {
            (0, 1, 4, [2, 3, 0, 0]),
            (1, 2, 2, "N\0"u8.ToArray()),
            (2, 5, 3, [.. U32(45), .. U32(1), .. U32(30), .. U32(1), .. U32(0), .. U32(1)]),
            (3, 2, 2, "W\0"u8.ToArray()),
            (4, 5, 3, [.. U32(73), .. U32(1), .. U32(34), .. U32(1), .. U32(0), .. U32(1)]),
        };
        var ifd1 = new List<(ushort Tag, ushort Type, uint Count, byte[] Value)>
        {
            (254, 4, 1, U32(1)),
            (259, 3, 1, U16(6)),
            (513, 4, 1, U32(0)), // thumbnail offset, set below
            (514, 4, 1, U32((uint)thumbnail.Length)),
        };
        var sub = new List<(ushort Tag, ushort Type, uint Count, byte[] Value)>(ifd1);
        ifd1.Add((330, 4, 1, U32(0))); // sub-directory, set below

        // Layout: header, IFD0, the EXIF directory, GPS, IFD1, the sub-directory, the thumbnail, the pixels.
        var at0 = 8u;
        var atExif = at0 + Size(ifd0);
        var atGps = atExif + Size(exif);
        var at1 = atGps + Size(gps);
        var atSub = at1 + Size(ifd1);
        var atThumbnail = atSub + Size(sub);
        var atPixels = atThumbnail + (uint)((thumbnail.Length + 1) & ~1);
        Set(ifd0, 273, atPixels);
        Set(ifd0, 34665, atExif);
        Set(ifd0, 34853, atGps);
        Set(ifd1, 330, atSub);
        Set(ifd1, 513, atThumbnail);
        Set(sub, 513, atThumbnail);

        using var stream = new MemoryStream();
        stream.Write("II*\0"u8);
        stream.Write(U32(at0));
        Write(stream, ifd0, at0, next: at1);
        Write(stream, exif, atExif, next: 0);
        Write(stream, gps, atGps, next: 0);
        Write(stream, ifd1, at1, next: 0);
        Write(stream, sub, atSub, next: 0);
        stream.Write(thumbnail);
        if (thumbnail.Length % 2 == 1)
            stream.WriteByte(0);
        stream.Write(pixels);
        return stream.ToArray();

        static uint Size(List<(ushort Tag, ushort Type, uint Count, byte[] Value)> entries) =>
            (uint)(2 + entries.Count * 12 + 4 + entries.Where(e => e.Value.Length > 4).Sum(e => (e.Value.Length + 1) & ~1));

        static void Set16(List<(ushort Tag, ushort Type, uint Count, byte[] Value)> entries, ushort tag, ushort[] values)
        {
            var i = entries.FindIndex(e => e.Tag == tag);
            entries[i] = entries[i] with { Count = (uint)values.Length, Value = values.SelectMany(U16).ToArray() };
        }

        static void Set(List<(ushort Tag, ushort Type, uint Count, byte[] Value)> entries, ushort tag, uint value)
        {
            var i = entries.FindIndex(e => e.Tag == tag);
            entries[i] = entries[i] with { Value = U32(value) };
        }

        static void Write(Stream stream, List<(ushort Tag, ushort Type, uint Count, byte[] Value)> entries, uint at, uint next)
        {
            var extraAt = at + 2 + (uint)entries.Count * 12 + 4;
            var extra = new MemoryStream();
            stream.Write(U16((ushort)entries.Count));
            foreach (var (tag, type, count, value) in entries)
            {
                stream.Write(U16(tag));
                stream.Write(U16(type));
                stream.Write(U32(count));
                if (value.Length <= 4)
                {
                    var field = new byte[4];
                    value.CopyTo(field, 0);
                    stream.Write(field);
                }
                else
                {
                    stream.Write(U32(extraAt + (uint)extra.Length));
                    extra.Write(value);
                    if (extra.Length % 2 == 1)
                        extra.WriteByte(0);
                }
            }
            stream.Write(U32(next));
            extra.Position = 0;
            extra.CopyTo(stream);
        }

        static byte[] U16(ushort v) => BitConverter.GetBytes(v);
        static byte[] U32(uint v) => BitConverter.GetBytes(v);
    }

    /// <summary>
    /// 16-bit samples behind an RGGB filter (<see cref="BayerDng"/>): a warm scene in light and dark stripes of 3 px.
    /// </summary>
    private static byte[] WarmBayerPixels(int width, int height)
    {
        var pixels = new byte[width * height * 2];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var light = x / 3 % 2 == 0 ? 1.0 : 0.35;
                var level = (y % 2, x % 2) switch { (0, 0) => 36000, (1, 1) => 9000, _ => 20000 };
                BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan((y * width + x) * 2), (ushort)(level * light));
            }
        }
        return pixels;
    }

    /// <summary>16-bit RGB pixels, the left half red and the right half blue.</summary>
    private static byte[] RedBluePixels(int width, int height)
    {
        var pixels = new byte[width * height * 6];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var (r, g, b) = x < width / 2 ? (50000, 3000, 3000) : (3000, 3000, 50000);
                var i = (y * width + x) * 6;
                BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(i), (ushort)r);
                BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(i + 2), (ushort)g);
                BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(i + 4), (ushort)b);
            }
        }
        return pixels;
    }

    /// <summary>16-bit RGB pixels near black: noise of 0..60 DN over a low black floor, red highest and green lowest.</summary>
    private static byte[] DarkPixels(int width, int height)
    {
        var pixels = new byte[width * height * 6];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var noise = (x * 37 + y * 53 + x * y * 7) % 61;
                var i = (y * width + x) * 6;
                BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(i), (ushort)(40 + noise * 2));
                BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(i + 2), (ushort)(30 + noise));
                BinaryPrimitives.WriteUInt16LittleEndian(pixels.AsSpan(i + 4), (ushort)(34 + noise));
            }
        }
        return pixels;
    }

    // ───────────────────────── ICNS ─────────────────────────

    /// <summary>An .icns file from raw entries (no table of contents, as old files have).</summary>
    public static byte[] Icns(params (string Type, byte[] Data)[] entries)
    {
        var w = new BigEndianWriter();
        w.Bytes("icns"u8);
        w.U32(8 + entries.Sum(e => 8 + e.Data.Length));
        foreach (var (type, data) in entries)
        {
            w.Bytes(Encoding.Latin1.GetBytes(type));
            w.U32(8 + data.Length);
            w.Bytes(data);
        }
        return w.ToArray();
    }

    /// <summary>Legacy RGB entry data (is32, il32, ih32, it32): R, G and B planes of one colour, RLE encoded.</summary>
    public static byte[] LegacyRgb(int size, byte r, byte g, byte b, bool it32 = false)
    {
        var planes = new byte[size * size * 3];
        planes.AsSpan(0, size * size).Fill(r);
        planes.AsSpan(size * size, size * size).Fill(g);
        planes.AsSpan(2 * size * size, size * size).Fill(b);
        // Vary the first row so the encoder emits literal runs too.
        for (var x = 0; x < size; x += 2)
            planes[x] = (byte)(r ^ 1);
        var packed = PackBits(planes);
        return it32 ? [0, 0, 0, 0, .. packed] : packed;
    }

    /// <summary>Apple's icon RLE (see IcnsFile.UnpackBits): literal runs of 1..128 bytes, repeats of 3..130.</summary>
    public static byte[] PackBits(ReadOnlySpan<byte> source)
    {
        var output = new List<byte>();
        var i = 0;
        while (i < source.Length)
        {
            var run = 1;
            while (i + run < source.Length && run < 130 && source[i + run] == source[i])
                run++;
            if (run >= 3)
            {
                output.Add((byte)(run + 125));
                output.Add(source[i]);
                i += run;
                continue;
            }
            var start = i;
            while (i < source.Length && i - start < 128
                   && !(i + 2 < source.Length && source[i] == source[i + 1] && source[i] == source[i + 2]))
                i++;
            output.Add((byte)(i - start - 1));
            for (var j = start; j < i; j++)
                output.Add(source[j]);
        }
        return [.. output];
    }

    // ───────────────────────── Windows metafiles ─────────────────────────

    /// <summary>
    /// Records an EMF of <paramref name="widthMm"/> × <paramref name="heightMm"/> with GDI: a white frame filled
    /// with a teal rectangle whose left third is orange.
    /// </summary>
    public static void Emf(string path, int widthMm, int heightMm)
    {
        var frame = new Rect { Right = widthMm * 100, Bottom = heightMm * 100 }; // .01 mm units
        var dc = CreateEnhMetaFileW(IntPtr.Zero, path, ref frame, "Filee test\0\0");
        Assert.NotEqual(IntPtr.Zero, dc);
        DrawSample(dc, widthMm, heightMm);
        DeleteEnhMetaFile(CloseEnhMetaFile(dc));
    }

    /// <summary>
    /// Writes a placeable WMF (Aldus header + Windows metafile), converted from an EMF by GDI, 1440 units per inch.
    /// </summary>
    public static void Wmf(string path, int widthMm, int heightMm)
    {
        var emf = Path.ChangeExtension(path, ".tmp.emf");
        Emf(emf, widthMm, heightMm);
        var handle = GetEnhMetaFileW(emf);
        var screen = GetDC(IntPtr.Zero);
        try
        {
            var size = GetWinMetaFileBits(handle, 0, null, 8 /* MM_ANISOTROPIC */, screen);
            var bits = new byte[size];
            GetWinMetaFileBits(handle, size, bits, 8, screen);

            const int unitsPerInch = 1440;
            var right = (short)(widthMm * unitsPerInch / 25.4);
            var bottom = (short)(heightMm * unitsPerInch / 25.4);
            var header = new byte[22];
            BinaryPrimitives.WriteUInt32LittleEndian(header, 0x9AC6CDD7);
            BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(10), right);
            BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(12), bottom);
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), unitsPerInch);
            ushort checksum = 0;
            for (var i = 0; i < 20; i += 2)
                checksum ^= BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(i));
            BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(20), checksum);
            File.WriteAllBytes(path, [.. header, .. bits]);
        }
        finally
        {
            _ = ReleaseDC(IntPtr.Zero, screen);
            DeleteEnhMetaFile(handle);
            File.Delete(emf);
        }
    }

    private static void DrawSample(IntPtr dc, int widthMm, int heightMm)
    {
        // Draw in 0.01 mm (MM_HIMETRIC, y grows upwards) so the picture fills the frame whatever screen the metafile is
        // recorded against: device units would follow the display's resolution and scaling at the time of the test.
        _ = SetMapMode(dc, 3 /* MM_HIMETRIC */);
        var w = widthMm * 100;
        var h = heightMm * 100;
        Fill(dc, 0, 0, w, -h, 0x7F9E1D); // teal (COLORREF is 0x00BBGGRR)
        Fill(dc, 0, 0, w / 3, -h, 0x1E7FFF); // orange

        static void Fill(IntPtr dc, int left, int top, int right, int bottom, uint color)
        {
            var brush = CreateSolidBrush(color);
            var rect = new Rect { Left = left, Top = top, Right = right, Bottom = bottom };
            _ = FillRect(dc, ref rect, brush);
            DeleteObject(brush);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateEnhMetaFileW(IntPtr reference, string path, ref Rect frame, string description);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CloseEnhMetaFile(IntPtr dc);

    [DllImport("gdi32.dll")]
    private static extern int SetMapMode(IntPtr dc, int mode);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteEnhMetaFile(IntPtr metafile);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetEnhMetaFileW(string path);

    [DllImport("gdi32.dll")]
    private static extern int GetWinMetaFileBits(IntPtr metafile, int size, byte[]? buffer, int mapMode, IntPtr reference);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(IntPtr dc, int index);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint color);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr dc, ref Rect rect, IntPtr brush);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr window, IntPtr dc);

    /// <summary>Big-endian writer with back-patching of 32-bit offsets.</summary>
    private sealed class BigEndianWriter
    {
        private readonly MemoryStream _stream = new();

        public int Position => (int)_stream.Position;

        public void Byte(byte value) => _stream.WriteByte(value);

        public void Bytes(ReadOnlySpan<byte> value) => _stream.Write(value);

        public void U32(int value)
        {
            Span<byte> buffer = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(buffer, value);
            _stream.Write(buffer);
        }

        public void Patch(int position, int value)
        {
            var end = _stream.Position;
            _stream.Position = position;
            U32(value);
            _stream.Position = end;
        }

        public byte[] ToArray() => _stream.ToArray();
    }
}
