// Filee's own reader of a camera RAW's EXIF (CameraExif) and its EXIF writer (ExifBlock), without ExifTool: every
// container built in code (RawContainers), what is copied and what never is, damaged and looping files, and whether the
// camera's JPEG is Adobe RGB. None of these files came from a camera. The class name ends in MetadataTests so CI's Linux
// job, which has ExifTool, runs the comparison with it.

using System.Text;
using Filee.Core.Presets;
using Filee.Engines.Magick;
using Filee.Engines.Metadata;
using ImageMagick;

namespace Filee.Engines.Tests;

public class CameraExifMetadataTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public static TheoryData<string> Containers => [.. RawContainers.Names];

    private static CameraExif Read(byte[] file) => CameraExif.Read(new MemoryStream(file), Token);

    /// <summary>The fields of a block by directory ("0", "Exif", "GPS") and tag.</summary>
    private static Dictionary<(string Directory, ushort Tag), (ushort Type, uint Count, byte[] Data)> Fields(byte[] block)
    {
        var tiff = TiffReader.Open(ByteWindow.Whole(new MemoryStream(block)), 42)!;
        var fields = new Dictionary<(string, ushort), (ushort, uint, byte[])>();
        void Add(string name, long at)
        {
            var directory = tiff.Directory(at, out var next);
            Assert.Equal(0u, next); // no thumbnail directory
            Assert.Equal(directory.Keys.Order(), directory.Keys); // in tag order, as TIFF asks
            foreach (var (tag, entry) in directory)
            {
                Assert.True(entry.Size <= 4 || entry.Offset % 2 == 0, "values start at even places");
                fields.Add((name, tag), (entry.Type, entry.Count, tiff.Value(entry, int.MaxValue)!));
                if (name == "0" && tag is 34665 or 34853)
                    Add(tag == 34665 ? "Exif" : "GPS", tiff.Number(directory, tag)!.Value);
            }
        }
        Add("0", tiff.First);
        return fields;
    }

    private static string TextAt(byte[] block, string directory, ushort tag) => Encoding.UTF8.GetString(Fields(block)[(directory, tag)].Data);

    private static void AssertNoSecret(byte[] block) =>
        Assert.Equal(-1, block.AsSpan().IndexOf(Encoding.ASCII.GetBytes(RawContainers.Secret)));

    // ───────────────────────── What is copied ─────────────────────────

    [Theory]
    [MemberData(nameof(Containers))]
    public void The_exif_of_every_container_is_copied(string container)
    {
        var exif = Read(RawContainers.Named(container));

        Assert.True(exif.IsComplete);
        var block = exif.Block()!;
        Assert.Equal(["0", "Exif", "GPS"], Fields(block).Keys.Select(k => k.Directory).Distinct().Order(StringComparer.Ordinal));
        // Read back by Magick.NET, which had no part in writing it.
        var profile = new ExifProfile([.. "Exif\0\0"u8, .. block]);
        Assert.Equal(container == "cr3" ? "Canon" : "Filee", profile.GetValue(ExifTag.Make)!.Value);
        Assert.Equal("Test Camera", profile.GetValue(ExifTag.Model)!.Value);
        Assert.Equal("Kim Test", profile.GetValue(ExifTag.Artist)!.Value);
        Assert.Equal("2026:05:06 07:08:10", profile.GetValue(ExifTag.DateTime)!.Value);
        Assert.Equal("2026:05:06 07:08:09", profile.GetValue(ExifTag.DateTimeOriginal)!.Value);
        // The two numbers of a fraction, not a rounded value.
        Assert.Equal(new Rational(10, 13, false), profile.GetValue(ExifTag.ExposureTime)!.Value);
        Assert.Equal(new Rational(63, 10, false), profile.GetValue(ExifTag.FNumber)!.Value);
        Assert.Equal([(ushort)100], profile.GetValue(ExifTag.ISOSpeedRatings)!.Value);
        Assert.Equal(new SignedRational(-1, 3, false), profile.GetValue(ExifTag.ExposureBiasValue)!.Value);
        Assert.Equal("Filee 85mm F1.8", profile.GetValue(ExifTag.LensModel)!.Value);
        Assert.Equal("N", profile.GetValue(ExifTag.GPSLatitudeRef)!.Value);
        Assert.Equal([new Rational(45, 1, false), new Rational(30, 1, false), new Rational(0, 1, false)], profile.GetValue(ExifTag.GPSLatitude)!.Value);
        Assert.Equal("W", profile.GetValue(ExifTag.GPSLongitudeRef)!.Value);
        // The picture's own.
        Assert.Equal((ushort)1, profile.GetValue(ExifTag.Orientation)!.Value);
        Assert.Equal((ushort)1, profile.GetValue(ExifTag.ColorSpace)!.Value);
        // Both parts of a copyright, and a comment in the file's own byte order.
        Assert.Equal("Kim\0Editor\0", TextAt(block, "0", 33432));
        var comment = Fields(block)[("Exif", 37510)].Data;
        Assert.Equal("안녕", (block[0] == 'M' ? Encoding.BigEndianUnicode : Encoding.Unicode).GetString(comment.AsSpan(8)));
    }

    /// <summary>
    /// What describes the RAW, the maker note, the thumbnail directory, unknown tags, the memory behind a text's end: none
    /// of it gets in. The body's serial number does, as in a JPEG from the camera: it is an EXIF field like the lens.
    /// </summary>
    [Theory]
    [MemberData(nameof(Containers))]
    public void Only_the_picture_s_exif_is_copied(string container)
    {
        var block = Read(RawContainers.Named(container)).Block()!;

        AssertNoSecret(block);
        var tags = Fields(block).Keys.ToHashSet();
        foreach (var tag in new ushort[] { 9, 46, 256, 257, 258, 259, 282, 283, 296, 330, 513, 514, 700, 42240, 50735 })
            Assert.DoesNotContain(("0", tag), tags);
        foreach (var tag in new ushort[] { 37121, 37122, 37500, 40965, 42240, 65000 })
            Assert.DoesNotContain(("Exif", tag), tags);
        Assert.DoesNotContain(("GPS", (ushort)999), tags);
        Assert.Equal(RawContainers.BodySerial + "\0", TextAt(block, "Exif", 42033));
    }

    [Fact]
    public void A_file_without_a_place_gets_none()
    {
        var block = Read(RawContainers.Tiff(RawContainers.Camera(gps: false))).Block()!;

        Assert.DoesNotContain(Fields(block).Keys, k => k.Directory == "GPS" || k.Tag == 34853);
    }

    [Fact]
    public void Exposure_in_the_first_directory_goes_into_the_exif_one()
    {
        // TIFF/EP, which older cameras write.
        var exif = Read(RawContainers.Tiff(new RawDirectory().Text(271, "Old").Rational(33434, 1, 60).Text(36867, "2003:01:02 03:04:05"), big: true));

        Assert.True(exif.IsComplete);
        var fields = Fields(exif.Block()!);
        Assert.Equal([0, 0, 0, 1, 0, 0, 0, 60], fields[("Exif", 33434)].Data);
        Assert.DoesNotContain(("0", (ushort)33434), fields.Keys);
        Assert.Equal("0232"u8.ToArray(), fields[("Exif", 36864)].Data); // asked for by the standard, and not in the file
    }

    [Fact]
    public void Values_of_another_type_become_the_field_s_own_or_are_left_out()
    {
        var photo = new RawDirectory()
            .Long(34855, 6400) // SHORT in EXIF
            .Long(37383, 70000) // too large for one
            .Short(37386, 85) // RATIONAL
            .SignedRational(33434, 1, 60)
            .SignedRational(33437, -28, 10) // never negative
            .Rational(37380, 1, 3) // SRATIONAL
            .Text(42036, "Objektiv Ü", type: 129) // UTF-8, Exif 3.0
            .Bytes(42035, 7, "Filee"u8.ToArray()) // no NUL
            .Text(42033, "    ") // nothing but filler
            .Rational(37382, 0, 0) // unknown
            .Bytes(41728, 7, [3, 0, 0, 0]) // more values than the field has
            .Rational(41995, 1, 1); // no number can be one of these
        var fields = Fields(Read(RawContainers.Tiff(new RawDirectory().Text(271, "Filee").To(34665, photo))).Block()!);

        Is(34855, 3, 1, "0019");
        Is(37386, 5, 1, "5500000001000000");
        Is(33434, 5, 1, "010000003C000000");
        Is(37380, 10, 1, "0100000003000000");
        Is(42036, 2, 12, Convert.ToHexString("Objektiv Ü\0"u8));
        Is(42035, 2, 6, Convert.ToHexString("Filee\0"u8));
        Is(37382, 5, 1, "0000000000000000");
        Is(41728, 7, 1, "03");
        foreach (var tag in new ushort[] { 37383, 33437, 42033, 41995 })
            Assert.DoesNotContain(("Exif", tag), fields.Keys);

        void Is(ushort tag, ushort type, uint count, string data)
        {
            var field = fields[("Exif", tag)];
            Assert.Equal((tag, type, count, data), (tag, field.Type, field.Count, Convert.ToHexString(field.Data)));
        }
    }

    /// <summary>
    /// A Panasonic's own directory wins over its JPEG's, which fills in the rest; a comment written in the other byte order
    /// would read as other letters, so it is left out.
    /// </summary>
    [Fact]
    public void A_Panasonic_s_JPEG_fills_in_what_the_file_lacks()
    {
        var jpeg = RawContainers.Jpeg(RawContainers.Tiff(RawContainers.Camera(), big: true));
        var file = RawContainers.Tiff(new RawDirectory().Text(271, "Panasonic").Bytes(0x2E, 7, jpeg)
            .To(34665, new RawDirectory().Rational(33434, 1, 250)), magic: 0x55);

        var block = Read(file).Block()!;

        var profile = new ExifProfile([.. "Exif\0\0"u8, .. block]);
        Assert.Equal("Panasonic", profile.GetValue(ExifTag.Make)!.Value);
        Assert.Equal(new Rational(1, 250, false), profile.GetValue(ExifTag.ExposureTime)!.Value);
        Assert.Equal(new Rational(63, 10, false), profile.GetValue(ExifTag.FNumber)!.Value);
        Assert.Equal("N", profile.GetValue(ExifTag.GPSLatitudeRef)!.Value);
        Assert.DoesNotContain(("Exif", (ushort)37510), Fields(block).Keys);
        AssertNoSecret(block);
    }

    [Theory]
    [InlineData(70_000, true)]
    [InlineData(ExifBlock.MaxValue + 10, false)]
    public void A_long_description_is_kept_up_to_a_limit(int length, bool kept)
    {
        var file = RawContainers.Tiff(RawContainers.Camera().Text(270, new string('x', length)));

        var fields = Fields(Read(file).Block()!);

        Assert.Equal(kept, fields.ContainsKey(("0", 270)));
        Assert.Contains(("Exif", (ushort)33434), fields.Keys);
    }

    // ───────────────────────── Damaged files ─────────────────────────

    /// <summary>However short a file is cut, what is left is read or nothing is.</summary>
    [Theory]
    [MemberData(nameof(Containers))]
    public void A_file_cut_short_is_read_as_far_as_it_goes(string container)
    {
        var file = RawContainers.Named(container);
        for (var length = 0; length < file.Length; length++)
        {
            if (Read(file[..length]).Block() is not { } block)
                continue;
            Fields(block);
            AssertNoSecret(block);
        }
    }

    [Fact]
    public void Directories_that_point_at_each_other_end()
    {
        var image = RawContainers.Image();
        var sub = new RawDirectory();
        image.To(34665, image).To(34853, image).To(330, image, sub);
        image.Next = image;
        sub.To(330, sub, image).To(34665, sub);
        sub.Next = image;

        var exif = Read(RawContainers.Tiff(image));

        Assert.False(exif.IsComplete);
        Assert.Null(exif.IsAdobeRgb);
        Assert.Equal("Test Camera\0", TextAt(exif.Block()!, "0", 272));
    }

    [Fact]
    public void A_long_chain_of_directories_is_followed_only_so_far()
    {
        static bool? Chain(int length)
        {
            var first = new RawDirectory().Long(50970, 3);
            for (var i = 1; i < length; i++)
                first = new RawDirectory { Next = first }.Short(259, 1);
            return Read(RawContainers.Tiff(first)).IsAdobeRgb;
        }

        Assert.True(Chain(10));
        Assert.Null(Chain(200));
    }

    /// <summary>Counts, sizes and places at the ends of what their fields hold.</summary>
    [Fact]
    public void Impossible_numbers_are_taken_for_nothing()
    {
        static byte[] Little(uint value) => RawContainers.U32(value, false);
        static byte[] Big(uint value) => RawContainers.U32(value, true);

        uint[] numbers = [0, 1, 7, 8, 0x7FFFFFFF, 0x80000000, 0xFFFFFFF0, 0xFFFFFFFF];
        foreach (var one in numbers)
        {
            // Where the first directory is.
            Read([.. "II*\0"u8, .. Little(one), .. new byte[32]]).Block();
            foreach (var two in numbers)
            {
                // An entry's count and place: a text, a Panasonic's JPEG, a pointer in a directory of 65,535 entries.
                Read([.. "II*\0"u8, 8, 0, 0, 0, 1, 0, 0x0F, 1, 2, 0, .. Little(one), .. Little(two), 0, 0, 0, 0]).Block();
                Read([.. "IIU\0"u8, 8, 0, 0, 0, 1, 0, 0x2E, 0, 7, 0, .. Little(one), .. Little(two), 0, 0, 0, 0]).Block();
                Read([.. "II*\0"u8, 8, 0, 0, 0, 0xFF, 0xFF, 0x69, 0x87, 4, 0, .. Little(one), .. Little(two), 0, 0, 0, 0]).Block();
                // The place and length of a RAF's JPEG, an MRW's blocks, a CR3's boxes, an X3F's sections.
                Read([.. "FUJIFILMCCD-RAW "u8, .. new byte[68], .. Big(one), .. Big(two), .. new byte[8]]).Block();
                Read([.. "\0MRM"u8, .. Big(one), .. "\0PRD"u8, .. Big(two), .. new byte[16]]).Block();
                Read([.. Big(16), .. "ftypcrx \0\0\0\0"u8, .. Big(1), .. "moov"u8, .. Big(one), .. Big(two), .. new byte[16]]).Block();
                Read([.. "FOVb"u8, .. new byte[36], .. "SECd"u8, 0, 0, 2, 0, .. Little(one), .. Little(two), .. Little(one), .. "IMA2"u8, .. Little(40)]).Block();
            }
        }
    }

    /// <summary>A file of <paramref name="length"/> bytes, zeros behind its start, that counts what is read of it.</summary>
    private sealed class LargeFile(byte[] start, long length) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position { get; set; }

        public override int Read(Span<byte> buffer)
        {
            var count = (int)Math.Min(buffer.Length, length - Position);
            for (var i = 0; i < count; i++)
                buffer[i] = Position + i < start.Length ? start[Position + i] : (byte)0;
            Position += count;
            BytesRead += count;
            return count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// A RAW is never read whole: of 3 GB only the directories and the values taken. (Not the X3F, whose directory is at
    /// the file's end.)
    /// </summary>
    [Theory]
    [MemberData(nameof(Containers))]
    public void Only_a_little_of_a_large_file_is_read(string container)
    {
        if (container == "x3f")
            return;
        var file = new LargeFile(RawContainers.Named(container), 3L * 1024 * 1024 * 1024);

        Assert.True(CameraExif.Read(file, Token).IsComplete);

        Assert.InRange(file.BytesRead, 1, 16 * 1024);
    }

    // ───────────────────────── When ExifTool is asked ─────────────────────────

    private string Save(byte[] file, string name)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, file);
        return path;
    }

    [Fact]
    public async Task ExifTool_is_not_asked_for_what_Filee_reads()
    {
        var asked = 0;
        foreach (var container in RawContainers.Names)
            Assert.NotNull(await RawExif.ReadAsync(Save(RawContainers.Named(container), "shot." + container.Split('-')[0]), "raw", "jpg", new ImageOptions(),
                () => { asked++; return null; }, null, _ => Assert.Fail("no notice"), Token));
        Assert.Equal(0, asked);
    }

    /// <summary>Without ExifTool a file whose EXIF Filee can't find converts without it and without a notice, as before.</summary>
    [Fact]
    public async Task A_file_without_exif_asks_for_ExifTool_and_goes_on_without_one()
    {
        byte[][] files =
        [
            [.. "II\u001a\0\0\0HEAPCCDR"u8, .. new byte[64]], // a Canon CRW, whose fields aren't EXIF
            RawContainers.X3f([0xFF, 0xD8, 0xFF, 0xDA, 0, 2, 0xFF, 0xD9]), // an old Sigma
            new byte[4096],
            [],
        ];
        foreach (var file in files)
        {
            var asked = 0;
            Assert.Null(await RawExif.ReadAsync(Save(file, "shot.raw"), "raw", "jpg", new ImageOptions(), () => { asked++; return null; },
                null, _ => Assert.Fail("no notice"), Token));
            Assert.Equal(1, asked);
        }
    }

    /// <summary>The maker alone isn't the camera's EXIF: ExifTool is asked, and without one the maker is kept.</summary>
    [Fact]
    public async Task A_file_with_only_its_maker_asks_for_ExifTool_and_keeps_the_maker()
    {
        var asked = 0;
        var path = Save(RawContainers.Tiff(RawContainers.Image()), "shot.dng");

        var profile = await RawExif.ReadAsync(path, "raw", "jpg", new ImageOptions(), () => { asked++; return null; }, null, null, Token);

        Assert.Equal(1, asked);
        Assert.Equal("Filee", new ExifProfile(profile!.ToByteArray()!).GetValue(ExifTag.Make)!.Value);
    }

    [Theory]
    [InlineData("raw", "jpg", false)] // Keep metadata off
    [InlineData("raw", "tiff", true)] // a target that carries none
    [InlineData("raw", null, true)] // a step on the way
    [InlineData("jpg", "jpg", true)] // not a RAW
    public async Task Nothing_is_read_when_nothing_is_kept(string format, string? to, bool keep)
    {
        var profile = await RawExif.ReadAsync(Save(RawContainers.Named("dng"), "shot.dng"), format, to, new ImageOptions { KeepMetadata = keep },
            () => throw new InvalidOperationException("asked"), null, null, Token);

        Assert.Null(profile);
    }

    // ───────────────────────── Conversions without ExifTool ─────────────────────────

    /// <summary>A DNG LibRaw decodes, with its camera's JPEG and EXIF (<see cref="GraphicsBuilders.CameraDng"/>).</summary>
    private string CameraDng(MagickColor camera, ushort orientation = 1, ushort? colorSpace = null)
    {
        using var jpeg = new MagickImage(camera, 60, 40);
        var dng = GraphicsBuilders.CameraDng(60, 40, orientation, jpeg.ToByteArray(MagickFormat.Jpeg));
        if (colorSpace is { } value)
        {
            // PixelXDimension's entry (40962, one LONG) becomes ColorSpace's (40961, one SHORT).
            var at = dng.AsSpan().IndexOf((ReadOnlySpan<byte>)[0x02, 0xA0, 4, 0, 1, 0, 0, 0]);
            Assert.True(at > 0);
            new byte[] { 0x01, 0xA0, 3, 0, 1, 0, 0, 0, (byte)value, (byte)(value >> 8), 0, 0 }.CopyTo(dng, at);
        }
        return Save(dng, "camera.dng");
    }

    private Core.Conversion.ConverterCatalog WithoutExifTool() => new(fx.Converters.Select(c => c switch
    {
        MagickImageConverter => new MagickImageConverter { LocateExifTool = () => null },
        Media.FfmpegConverter => new Media.FfmpegConverter { LocateExifTool = () => null },
        _ => c,
    }).ToList());

    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("webp")]
    [InlineData("avif")]
    [InlineData("heic")]
    public async Task A_converted_RAW_has_its_exif_without_ExifTool(string target)
    {
        if (target == "heic" && Media.FfmpegConverter.Locate() is null)
            Assert.Skip("No FFmpeg on this computer.");
        var job = await fx.ConvertAsync([CameraDng(MagickColors.Lime, orientation: 6)], new Preset { TargetFormat = target }, WithoutExifTool());

        Assert.True(job.State == Core.Conversion.JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Assert.Null(job.Files.Single().NoticeKey);
        using var output = new MagickImage(job.Outputs.Single());
        var profile = output.GetExifProfile()!;
        Assert.Equal("Filee", profile.GetValue(ExifTag.Make)!.Value);
        Assert.Equal(10.0 / 13, profile.GetValue(ExifTag.ExposureTime)!.Value.ToDouble(), 6);
        Assert.Equal("Filee 85mm F1.8", profile.GetValue(ExifTag.LensModel)!.Value);
        Assert.NotNull(profile.GetValue(ExifTag.GPSLatitude));
        Assert.Null(profile.GetValue(ExifTag.MakerNote));
        Assert.Equal((ushort)1, profile.GetValue(ExifTag.Orientation)?.Value ?? 1);
        // The picture's own size, turned upright, not the 9999 of the RAW.
        Assert.Equal(40u, (uint)profile.GetValue(ExifTag.PixelXDimension)!.Value);
        Assert.Equal(60u, (uint)profile.GetValue(ExifTag.PixelYDimension)!.Value);
    }

    [Fact]
    public async Task A_converted_RAW_has_no_exif_when_metadata_is_not_kept()
    {
        var preset = new Preset { TargetFormat = "jpg", Image = { KeepMetadata = false } };

        var job = await fx.ConvertAsync([CameraDng(MagickColors.Lime)], preset, WithoutExifTool());

        using var output = new MagickImage(job.Outputs.Single());
        Assert.Null(output.GetExifProfile());
        Assert.Equal(-1, File.ReadAllBytes(job.Outputs.Single()).AsSpan().IndexOf("Filee 85mm"u8));
    }

    // ───────────────────────── Adobe RGB ─────────────────────────

    [Theory]
    [InlineData((ushort)1, null, false)]
    [InlineData((ushort)1, "R03", false)]
    [InlineData((ushort)2, null, true)]
    [InlineData((ushort)65535, "R03", true)]
    [InlineData((ushort)65535, "R98", null)]
    [InlineData((ushort)65535, null, null)]
    public void The_exif_says_whether_the_camera_JPEG_is_Adobe_RGB(ushort colorSpace, string? interop, bool? expected)
    {
        var photo = RawContainers.Photo(colorSpace, interop);
        Assert.Equal(expected, Read(RawContainers.Tiff(RawContainers.Camera(photo))).IsAdobeRgb);
        Assert.Equal(expected, Read(RawContainers.Tiff(RawContainers.Camera(photo), big: true)).IsAdobeRgb);
        Assert.Equal(expected, Read(RawContainers.Raf(RawContainers.Jpeg(RawContainers.Tiff(RawContainers.Camera(photo))))).IsAdobeRgb);
        Assert.Equal(expected, Read(RawContainers.Cr3(RawContainers.Image("Canon"), photo, null, null)).IsAdobeRgb);
    }

    /// <summary>
    /// What a DNG says of its preview, in the first directory, a sub-directory or the next one, decides, unless it is 0
    /// ("unknown").
    /// </summary>
    [Theory]
    [InlineData(3u, (ushort)1, true)]
    [InlineData(2u, (ushort)2, false)]
    [InlineData(4u, (ushort)2, false)]
    [InlineData(0u, (ushort)2, true)]
    [InlineData(0u, (ushort)1, false)]
    public void A_DNG_says_what_its_preview_holds(uint preview, ushort colorSpace, bool expected)
    {
        var first = RawContainers.Camera(RawContainers.Photo(colorSpace)).Long(50970, preview);
        Assert.Equal(expected, Read(RawContainers.Tiff(first)).IsAdobeRgb);

        var inSub = RawContainers.Camera(RawContainers.Photo(colorSpace)).To(330, new RawDirectory().Short(259, 7), new RawDirectory().Long(50970, preview));
        Assert.Equal(expected, Read(RawContainers.Tiff(inSub, big: true)).IsAdobeRgb);

        var next = RawContainers.Camera(RawContainers.Photo(colorSpace));
        next.Next!.Long(50970, preview);
        Assert.Equal(expected, Read(RawContainers.Tiff(next)).IsAdobeRgb);
    }

    [Fact]
    public void Maker_notes_say_whether_the_camera_JPEG_is_Adobe_RGB()
    {
        foreach (var big in new[] { false, true })
        {
            // Beside "Uncalibrated" and the sRGB index, as an EOS 6D writes them.
            Assert.True(Note(RawContainers.CanonNote(2), "Canon", big, "R98"));
            Assert.False(Note(RawContainers.CanonNote(1), "Canon", big));
            Assert.Null(Note(RawContainers.CanonNote(65535), "Canon", big));
            Assert.Null(Note(RawContainers.CanonNote(2), "Filee", big)); // nothing in the note says whose it is
            foreach (var own in new[] { false, true })
            {
                Assert.True(Note(RawContainers.NikonNote(2, own), "NIKON CORPORATION", big));
                Assert.False(Note(RawContainers.NikonNote(1, own), "NIKON CORPORATION", big));
                Assert.True(Note(RawContainers.PentaxNote(1, own), "RICOH IMAGING COMPANY, LTD.", big));
                Assert.False(Note(RawContainers.PentaxNote(0, own), "PENTAX", big));
            }
            Assert.True(Note(RawContainers.PentaxNote(1), "PENTAX Corporation", big));
            Assert.False(Note(RawContainers.PentaxNote(0), "PENTAX Corporation", big));
        }
        // An EXIF that says sRGB wins over the note.
        Assert.False(Read(RawContainers.Tiff(RawContainers.Camera(RawContainers.Photo(1, null, RawContainers.CanonNote(2)), make: "Canon"))).IsAdobeRgb);

        static bool? Note(Func<bool, byte[]> note, string make, bool big, string? interop = null) =>
            Read(RawContainers.Tiff(RawContainers.Camera(RawContainers.Photo(65535, interop, note), make: make), big)).IsAdobeRgb;
    }

    [Theory]
    [InlineData((ushort)2, true)]
    [InlineData((ushort)1, false)]
    [InlineData((ushort)7, null)]
    public void A_CR3_s_maker_note_says_whether_the_camera_JPEG_is_Adobe_RGB(ushort value, bool? expected) =>
        Assert.Equal(expected, Read(RawContainers.Cr3(RawContainers.Image("Canon"), RawContainers.Photo(65535, "R98"),
            new RawDirectory().Short(0xB4, value), null)).IsAdobeRgb);

    /// <summary>The camera's JPEG of an Adobe RGB shot comes out in sRGB without ExifTool, and an sRGB one as it is.</summary>
    [Theory]
    [InlineData((ushort)2)]
    [InlineData((ushort)1)]
    public void The_camera_JPEG_is_turned_into_sRGB_without_ExifTool(ushort colorSpace)
    {
        var green = MagickColor.FromRgb(60, 160, 60);
        var raw = CameraDng(green, colorSpace: colorSpace);

        using var images = ImageReader.ReadRaw(raw, new RawDevelopOptions { Picture = RawPicture.CameraJpeg }, Token,
            () => throw new InvalidOperationException("ExifTool was asked"));

        Assert.True(images[0].Format is MagickFormat.Jpeg or MagickFormat.Jpg, "the camera's JPEG was read");
        Assert.Null(images[0].GetColorProfile());
        var pixel = images[0].GetPixels().GetPixel(30, 20).ToColor()!;
        if (colorSpace == 1)
            Assert.InRange(pixel.R, green.R - 3, green.R + 3);
        else
            Assert.True(pixel.R < green.R - 10, $"red {pixel.R} for {green.R}: Adobe RGB's greener primaries");
    }

    [Fact]
    public void A_camera_JPEG_Filee_cannot_tell_asks_for_ExifTool()
    {
        var asked = 0;
        var raw = CameraDng(MagickColors.Lime, colorSpace: 65535);

        using var images = ImageReader.ReadRaw(raw, new RawDevelopOptions { Picture = RawPicture.CameraJpeg }, Token, () => { asked++; return null; });

        Assert.Equal(1, asked);
    }

    // ───────────────────────── Against ExifTool ─────────────────────────

    /// <summary>
    /// The block Filee makes against the one ExifTool makes of the same file, field by field as ExifTool reads both. Beside
    /// Filee's fields ExifTool's EXIF and GPS directories may only hold two it writes into every new EXIF, at the values
    /// they have when absent. (Its first directory can also have a DNG field that isn't EXIF.)
    /// </summary>
    [Fact]
    public async Task The_block_has_the_fields_ExifTool_copies()
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var raw = CameraDng(MagickColors.Lime, orientation: 6);

        var own = await FieldsOf(CameraExif.Read(raw, Token).Block()!);
        var copied = await FieldsOf((await ExifTool.ExifBlockAsync(exifTool, raw, Token))!);

        Assert.Contains("ExifIFD:ExposureTime", own.Keys);
        Assert.Contains("GPS:GPSLatitude", own.Keys);
        Assert.Empty(own.Where(f => copied.GetValueOrDefault(f.Key) != f.Value).Select(f => $"{f.Key}: {f.Value} / {copied.GetValueOrDefault(f.Key)}"));
        Assert.Empty(copied.Keys.Where(k => !k.StartsWith("IFD0:", StringComparison.Ordinal)).Except(own.Keys)
            .Except(["ExifIFD:ComponentsConfiguration", "ExifIFD:FlashpixVersion"]));

        async Task<Dictionary<string, string>> FieldsOf(byte[] block) =>
            (await ExifTool.ReadAsync(exifTool, Save(block, "block.exif"), Token)).Where(f => f.Family == "EXIF").ToDictionary(f => f.Key, f => f.Value);
    }
}
