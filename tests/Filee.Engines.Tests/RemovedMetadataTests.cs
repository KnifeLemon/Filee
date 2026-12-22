// Remove location and Remove everything in Filee's own code (MetadataCleaner): every place in every block goes, what is
// beside it stays, the picture is the same byte for byte, nothing in the file moves that something else counts from, and
// a file that can't be read to its end is refused with no copy left. The tests that compare with ExifTool need one on
// this computer (PATH or FILEE_TEST_EXIFTOOL); all others need nothing.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Metadata;
using ImageMagick;
using static Filee.Engines.Tests.PlacedPictures;

namespace Filee.Engines.Tests;

public class RemovedMetadataTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The place's bytes: the text in both cases of hexadecimal too, and the degrees in both byte orders.</summary>
    private static readonly byte[][] SecretBytes =
    [
        Encoding.ASCII.GetBytes(Secret), Encoding.ASCII.GetBytes(Convert.ToHexStringLower(Encoding.ASCII.GetBytes(Secret))),
        U32(Degrees, true), U32(Degrees, false), Encoding.ASCII.GetBytes("45,30.10N"),
    ];

    private static byte[] Example(string name) => name switch
    {
        "jpg" => Jpeg(),
        "jpg, big-endian" => Jpeg(big: true),
        "png" => Png(),
        "webp" => WebP(),
        "webp, named EXIF" => WebP(named: true),
        "gif" => Gif(),
        "heic" => Heif(),
        "avif" => Heif("avif"),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    public static TheoryData<string> Examples => ["jpg", "jpg, big-endian", "png", "webp", "webp, named EXIF", "gif", "heic", "avif"];

    private static string ExtensionOf(string name) => name.Split(',')[0];

    private async Task<byte[]> CleanAsync(byte[] file, bool everything = false, string extension = "jpg")
    {
        var (_, copy, _) = await CleanFileAsync(file, everything, extension);
        return copy;
    }

    private async Task<(string Path, byte[] Copy, MetadataLook Left)> CleanFileAsync(byte[] file, bool everything = false, string extension = "jpg")
    {
        var folder = fx.NewFolder();
        var source = Path.Combine(folder, "photo." + extension);
        var target = Path.Combine(folder, "copy." + extension);
        await File.WriteAllBytesAsync(source, file, Token);
        var left = await MetadataCleaner.CleanAsync(source, target, everything, Token);
        // Nothing is left beside the copy, and the original is as it was.
        Assert.Equal(2, Directory.GetFileSystemEntries(folder).Length);
        Assert.Equal(file, await File.ReadAllBytesAsync(source, Token));
        return (target, await File.ReadAllBytesAsync(target, Token), left);
    }

    private static MetadataLook Look(byte[] file)
    {
        var plan = MetadataCleaner.Planned(new MemoryStream(file), RemovalMode.Location, Token);
        return new MetadataLook(plan.FoundPlace, plan.HoldsMore, plan.HoldsUnseen);
    }

    private async Task RefusedAsync(byte[] file, bool everything = false, string extension = "jpg")
    {
        var folder = fx.NewFolder();
        var source = Path.Combine(folder, "photo." + extension);
        await File.WriteAllBytesAsync(source, file, Token);
        await Assert.ThrowsAsync<MetadataRefusedException>(() => MetadataCleaner.CleanAsync(source, Path.Combine(folder, "copy." + extension), everything, Token));
        Assert.Equal(source, Assert.Single(Directory.GetFileSystemEntries(folder)));
    }

    private static int Count(ReadOnlySpan<byte> file, ReadOnlySpan<byte> text)
    {
        var count = 0;
        for (int at; (at = file.IndexOf(text)) >= 0; file = file[(at + text.Length)..])
            count++;
        return count;
    }

    private static int Count(byte[] file, string text) => Count(file, Encoding.UTF8.GetBytes(text));

    /// <summary>Compressed text unpacked, so what is in it is found.</summary>
    private static byte[] Opened(byte[] file)
    {
        if (!file.AsSpan(1).StartsWith("PNG"u8))
            return file;
        using var all = new MemoryStream();
        for (var at = 8; at + 12 <= file.Length;)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
            var type = Encoding.Latin1.GetString(file, at + 4, 4);
            var data = file.AsSpan(at + 8, length).ToArray();
            all.Write(data);
            var packed = type == "zTXt" ? Array.IndexOf(data, (byte)0) + 2 : type == "iTXt" && data[Array.IndexOf(data, (byte)0) + 1] == 1 ? Array.IndexOf(data, (byte)0) + 5 : -1;
            if (packed >= 0)
            {
                using var zlib = new System.IO.Compression.ZLibStream(new MemoryStream(data[packed..]), System.IO.Compression.CompressionMode.Decompress);
                zlib.CopyTo(all);
            }
            // The checksum is right.
            Assert.Equal(Crc(file.AsSpan(at + 4, length + 4)), BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at + 8 + length)));
            at += 12 + length;
        }
        return all.ToArray();
    }

    private static byte[] Pixels(byte[] file)
    {
        using var image = new MagickImage(file);
        return image.GetPixels().ToByteArray(PixelMapping.RGB)!;
    }

    // ───────── Remove location ─────────

    [Theory]
    [MemberData(nameof(Examples))]
    public async Task Remove_location_takes_every_place_and_nothing_else(string name)
    {
        var file = Example(name);
        Assert.True(Look(file).HasPlace);
        Assert.All(SecretBytes[..1], secret => Assert.True(Count(Opened(file), secret) > 0));

        var copy = await CleanAsync(file, extension: ExtensionOf(name));

        Assert.All(SecretBytes, secret => Assert.Equal(0, Count(Opened(copy), secret)));
        Assert.Equal(Count(Opened(file), Kept), Count(Opened(copy), Kept));
        Assert.Equal(Count(Opened(file), "é 한국어"), Count(Opened(copy), "é 한국어"));
        Assert.False(Look(copy).HasPlace);
        if (ExtensionOf(name) is not ("heic" or "avif"))
            Assert.Equal(Pixels(file), Pixels(copy));
        // Only a PNG's compressed text changes its size; in the others nothing moves.
        if (name != "png")
            Assert.Equal(file.Length, copy.Length);
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public async Task Remove_location_of_a_file_without_one_is_the_same_file(string name)
    {
        var file = await CleanAsync(Example(name), extension: ExtensionOf(name));

        Assert.Equal(file, await CleanAsync(file, extension: ExtensionOf(name)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_EXIF_without_its_place_keeps_every_other_field_where_it_was(bool big)
    {
        var exif = Exif(big);
        var plan = new CleanPlan(default, RemovalMode.Location, Token);

        Assert.True(ExifPlaces.Remove(exif, plan));

        Assert.True(plan.HoldsUnseen); // the maker note
        var tiff = TiffReader.Open(ByteWindow.Whole(new MemoryStream(exif)), 42)!;
        var first = tiff.Directory(tiff.First, out var next);
        Assert.Equal([0x010F, 0x0110, 0x0112, 0x0131, 0x8769], first.Keys.Select(k => (int)k).Order());
        Assert.Equal("Apple " + Kept + "\0", Encoding.ASCII.GetString(tiff.Value(first[0x010F], 100)!));
        Assert.Equal(6u, tiff.Number(first, 0x0112));
        var photo = tiff.Directory(tiff.Number(first, 0x8769)!.Value);
        Assert.Equal([0x9003, 0x927C, 0xA002], photo.Keys.Select(k => (int)k).Order());
        // The thumbnail's directory still follows, and its picture is where it says.
        var small = tiff.Directory(next);
        var at = (int)tiff.Number(small, 0x0201)!.Value;
        Assert.Equal("thumbnail " + Kept, Encoding.ASCII.GetString(exif, at, (int)tiff.Number(small, 0x0202)!.Value));
        // The maker note hasn't moved.
        Assert.Equal(Exif(big).AsSpan().IndexOf("MakerNote"u8), exif.AsSpan().IndexOf("MakerNote"u8));
    }

    [Fact]
    public void An_EXIF_longer_than_a_segment_is_cleaned_over_the_segments_it_is_in()
    {
        var exif = Tiff(false, [Bytes(0x010E, new byte[70_000], 2), Pointer(0x8825, Gps(false))]);
        var file = With(PlainJpeg(), ExifSegment(exif[..60_000]), ExifSegment(exif[60_000..]));

        var plan = MetadataCleaner.Planned(new MemoryStream(file), RemovalMode.Location, Token);
        using var copy = new MemoryStream();
        plan.WriteTo(copy);

        Assert.True(plan.FoundPlace);
        Assert.All(SecretBytes, secret => Assert.Equal(0, Count(copy.ToArray(), secret)));
        Assert.Equal(file.Length, copy.Length);
    }

    [Fact]
    public void Blocks_inside_an_EXIF_and_inside_Photoshops_resources_are_cleaned_too()
    {
        var inside = Tiff(false, [Bytes(0x02BC, Utf8(Xmp()), 1), Bytes(0x83BB, Iptc()), Bytes(0x8649, Resources())]);
        var resources = (byte[])[.. Resource(0x0424, Utf8(Xmp())), .. Resource(0x0422, Exif())];

        foreach (var segment in new[] { ExifSegment(inside), PhotoshopSegment(resources) })
        {
            var plan = MetadataCleaner.Planned(new MemoryStream(With(PlainJpeg(), segment)), RemovalMode.Location, Token);
            using var copy = new MemoryStream();
            plan.WriteTo(copy);

            Assert.All(SecretBytes, secret => Assert.Equal(0, Count(copy.ToArray(), secret)));
            Assert.Equal(Count(segment, Kept), Count(copy.ToArray(), Kept));
        }
    }

    [Fact]
    public async Task The_extended_XMP_gets_a_new_digest_and_the_packet_names_it()
    {
        var copy = await CleanAsync(Jpeg());

        var name = "http://ns.adobe.com/xmp/extension/\0"u8;
        var packet = new MemoryStream();
        var digests = new HashSet<string>();
        for (var at = 0; copy.AsSpan(at).IndexOf(name) is >= 0 and var found;)
        {
            at += found;
            var length = BinaryPrimitives.ReadUInt16BigEndian(copy.AsSpan(at - 2)) - 2;
            digests.Add(Encoding.ASCII.GetString(copy, at + name.Length, 32));
            packet.Write(copy, at + name.Length + 40, length - name.Length - 40);
            at += length;
        }
        var digest = Assert.Single(digests);
        Assert.Equal(Guid(packet.ToArray()), digest);
        Assert.Equal(1, Count(copy, $"<xmpNote:HasExtendedXMP>{digest}</xmpNote:HasExtendedXMP>"));
        Assert.Equal(1, Count(packet.ToArray(), Kept + " extended"));
    }

    [Fact]
    public async Task The_digest_of_the_IPTC_is_right_again_and_one_that_was_wrong_is_left()
    {
        var copy = await CleanAsync(With(PlainJpeg(), PhotoshopSegment(Resources())));

        // The digest's resource follows the IPTC's.
        var iptc = copy.AsSpan().IndexOf("8BIM\u0004\u0004"u8) + 8;
        var size = (int)BinaryPrimitives.ReadUInt32BigEndian(copy.AsSpan(iptc));
        Assert.Equal(Iptc().Length, size);
        var data = copy.AsSpan(iptc + 4, size).ToArray();
        Assert.True(data.AsSpan().StartsWith(Iptc(place: false)));
        Assert.Equal(1, Count(copy, MD5.HashData(data)));

        byte[] stale = [.. Resource(0x0404, Iptc()), .. Resource(0x0425, new byte[16])];
        copy = await CleanAsync(With(PlainJpeg(), PhotoshopSegment(stale)));
        Assert.Equal(Resource(0x0425, new byte[16]), copy.AsSpan(copy.AsSpan().IndexOf("8BIM\u0004%"u8), 28).ToArray());
    }

    [Theory]
    [InlineData("GPS:GPSLatitude", true)]
    [InlineData("camera:GPSXYAccuracy", true)]
    [InlineData("camera:gpsLatitude", true)]
    [InlineData("camera:RelativeAltitude", true)]
    [InlineData("camera:Geolocation", true)]
    [InlineData("camera:City", true)]
    [InlineData("camera:Province-State", true)]
    [InlineData("camera:CreatorCity", false)]
    [InlineData("camera:Allocation", false)]
    [InlineData("camera:Title", false)]
    public void A_property_that_names_a_place_goes_whatever_its_namespace(string property, bool place)
    {
        var packet = Utf8($"""<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description xmlns:camera="urn:camera" xmlns:GPS="urn:gps"><{property}>value</{property}></rdf:Description></rdf:RDF></x:xmpmeta>""");
        var length = packet.Length;

        Assert.Equal(place, XmpPlaces.Remove(packet, new CleanPlan(default, RemovalMode.Location, Token)));

        Assert.Equal(place ? 0 : 1, Count(packet, "value"));
        Assert.Equal(length, packet.Length);
    }

    [Fact]
    public void A_packet_with_no_room_to_spare_and_one_in_UTF_16_are_cleaned_in_their_place()
    {
        // Every empty element is a letter longer when written again: more than the place taken out gives back.
        var tight = Utf8("""<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description xmlns:a="urn:a" a:City="N">"""
                         + string.Concat(Enumerable.Repeat("<a:b/>", 60)) + "</rdf:Description></rdf:RDF></x:xmpmeta>");
        var wide = Encoding.Unicode.GetBytes(Xmp()[Xmp().IndexOf("<x:", StringComparison.Ordinal)..Xmp().IndexOf("   ", StringComparison.Ordinal)]);

        foreach (var (packet, kept) in new[] { (tight, "<a:b"), (wide, Kept) })
        {
            Assert.True(XmpPlaces.Remove(packet, new CleanPlan(default, RemovalMode.Location, Token)));
            Assert.Equal(0, Count(packet, Secret));
            Assert.Equal(0, Count(packet, "a:City") + Count(packet, "photoshop:City"));
            Assert.True(Count(packet, kept) > 0);
        }
    }

    // ───────── More than one picture ─────────

    [Fact]
    public async Task A_second_picture_loses_its_place_too_and_is_found_where_it_was()
    {
        var second = With(PlainJpeg(32, 24), ExifSegment(Exif(big: true)), XmpSegment(Utf8(Xmp())));
        var file = TwoPictures(Jpeg(), second);

        var (_, copy, left) = await CleanFileAsync(file);

        Assert.True(left.HoldsMore);
        Assert.Equal(file.Length, copy.Length);
        Assert.All(SecretBytes, secret => Assert.Equal(0, Count(copy, secret)));
        Assert.Equal(Pixels(second), Pixels(copy[^second.Length..]));
        // The list of the pictures is as it was.
        var index = file.AsSpan().IndexOf("MPF\0"u8);
        var length = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(index - 2)) - 2;
        Assert.Equal(file.AsSpan(index, length).ToArray(), copy.AsSpan(index, length).ToArray());
    }

    [Fact]
    public async Task A_second_picture_that_cant_be_read_and_what_isnt_a_picture_stay_as_they_are_and_are_said()
    {
        byte[] broken = [0xFF, 0xD8, 0xFF, 0xE1, 0xFF, 0xFF, .. Encoding.ASCII.GetBytes("broken")];
        var (_, copy, left) = await CleanFileAsync(TwoPictures(Jpeg(), broken));
        Assert.Equal(broken, copy[^broken.Length..]);
        Assert.Equal((true, true), (left.HoldsMore, left.HoldsUnseen));

        byte[] video = [.. Box("ftyp", "isom"u8.ToArray()), .. Box("mdat", new byte[500])];
        byte[] samsung = [0, 0, 0x30, 0x0A, .. "MotionPhoto_Data"u8, .. "SEFT"u8];
        byte[] unknown = [.. "whatever this is"u8];
        foreach (var (after, more, unseen) in new[] { (video, true, false), (samsung, true, false), (unknown, false, true), (new byte[100], false, false) })
        {
            foreach (var everything in new[] { false, true })
            {
                (_, copy, left) = await CleanFileAsync([.. With(PlainJpeg(), Segment(0xFE, "a comment"u8.ToArray())), .. after], everything);
                Assert.Equal(after, copy[^after.Length..]);
                Assert.Equal((more, unseen), (left.HoldsMore, left.HoldsUnseen));
            }
        }
    }

    [Theory]
    [InlineData("""<GCamera:MotionPhoto xmlns:GCamera="http://ns.google.com/photos/1.0/camera/">1</GCamera:MotionPhoto>""", true)]
    [InlineData("""<GCamera:MotionPhoto xmlns:GCamera="http://ns.google.com/photos/1.0/camera/">0</GCamera:MotionPhoto>""", false)]
    [InlineData("""<GCamera:BurstID xmlns:GCamera="http://ns.google.com/photos/1.0/camera/">1</GCamera:BurstID>""", false)]
    [InlineData("""<hdrgm:Version xmlns:hdrgm="http://ns.adobe.com/hdr-gain-map/1.0/">1.0</hdrgm:Version>""", true)]
    [InlineData("""<Container:Directory xmlns:Container="http://ns.google.com/photos/1.0/container/"/>""", true)]
    public void A_file_whose_XMP_says_it_holds_more_is_known_by_it(string xmp, bool more) =>
        Assert.Equal(more, Look(With(PlainJpeg(), XmpSegment(Utf8(Xmp(more: xmp))))).HoldsMore);

    [Fact]
    public void Data_only_its_maker_can_read_is_said_and_a_plain_picture_has_none()
    {
        var plain = new MetadataLook(false, false, false);
        Assert.Equal(plain, Look(PlainJpeg(profile: true)));
        Assert.Equal(plain, Look(PlainPng()));
        Assert.Equal(plain, Look(Gif(Utf8(Xmp(place: false)))));
        Assert.True(Look(With(PlainJpeg(), ExifSegment(Exif(place: false)))).HoldsUnseen);
        Assert.True(Look(With(PlainJpeg(), Segment(0xEB, "JP"u8.ToArray(), new byte[50]))).HoldsUnseen);
        Assert.True(Look(WithChunks(PlainPng(), Chunk("caBX", new byte[50]))).HoldsUnseen);
        Assert.True(Look(Heif(more: "abcd")).HoldsUnseen);
        Assert.True(Look(Heif(more: "mpvd")).HoldsMore);
    }

    // ───────── Remove everything ─────────

    [Theory]
    [MemberData(nameof(Examples))]
    public async Task Remove_everything_leaves_the_orientation_and_the_picture(string name)
    {
        var file = Example(name);

        var copy = await CleanAsync(file, everything: true, ExtensionOf(name));

        Assert.All(SecretBytes, secret => Assert.Equal(0, Count(Opened(copy), secret)));
        // A HEIC's other picture keeps the XMP it needs, without the place.
        Assert.Equal(ExtensionOf(name) is "heic" or "avif" ? 3 : 0, Count(Opened(copy), Kept));
        Assert.Equal(0, Count(Opened(copy), "Phone"));
        Assert.Equal(0, Count(copy, "A walk in the park"));
        var plan = MetadataCleaner.Planned(new MemoryStream(copy), RemovalMode.Everything, Token);
        Assert.Equal(name == "gif" ? null : 6, plan.Orientation);
        Assert.Equal(name == "gif" ? 6 : null, plan.XmpOrientation);
        if (ExtensionOf(name) is "heic" or "avif")
        {
            Assert.Equal(file.Length, copy.Length);
            return;
        }
        Assert.Equal(Pixels(file), Pixels(copy));
        using var image = new MagickImage(copy);
        if (name != "gif")
            Assert.Equal(6, (int)image.Orientation);
        Assert.Equal(name.StartsWith("jpg", StringComparison.Ordinal), image.GetColorProfile() is not null);
    }

    [Fact]
    public async Task A_picture_with_no_orientation_gets_none_and_one_out_of_range_goes()
    {
        Assert.Equal(PlainJpeg().Length - 18, (await CleanAsync(PlainJpeg(), everything: true)).Length); // JFIF's segment
        var turned = With(PlainJpeg(), ExifSegment(Exif(orientation: 9)), XmpSegment(Utf8(Xmp(orientation: 0))));
        Assert.Equal(await CleanAsync(PlainJpeg(), everything: true), await CleanAsync(turned, everything: true));
        // An XMP nobody can read goes with the rest: it turned the picture for nobody.
        Assert.Equal(await CleanAsync(PlainJpeg(), everything: true), await CleanAsync(With(PlainJpeg(), XmpSegment("<x:xmpmeta tiff:Orientation='6'"u8.ToArray())), everything: true));
    }

    [Fact]
    public async Task Metadata_between_the_scans_of_a_progressive_JPEG_goes_and_the_scans_stay()
    {
        using var image = new MagickImage("gradient:#C87A3C-#204060", new MagickReadSettings { Width = 200, Height = 150 });
        image.Settings.Interlace = Interlace.Jpeg;
        var plain = image.ToByteArray(MagickFormat.Jpeg);
        var scans = new List<int>();
        for (var i = 2; i + 1 < plain.Length; i++)
        {
            if (plain[i] == 0xFF && plain[i + 1] == 0xDA)
                scans.Add(i);
        }
        Assert.True(scans.Count > 2);
        byte[] file = [.. plain[..scans[1]], .. ExifSegment(Exif()), .. Segment(0xFE, Encoding.ASCII.GetBytes("Comment " + Kept)), .. plain[scans[1]..]];

        var placeless = await CleanAsync(file);
        Assert.All(SecretBytes, secret => Assert.Equal(0, Count(placeless, secret)));
        var clean = await CleanAsync(file, everything: true);
        Assert.Equal(0, Count(clean, Kept));
        Assert.Equal(Pixels(plain), Pixels(clean));
        Assert.Equal(await CleanAsync(plain, everything: true), clean.AsSpan().StartsWith((byte[])[0xFF, 0xD8, 0xFF, 0xE1])
            ? [0xFF, 0xD8, .. clean.AsSpan(4 + BinaryPrimitives.ReadUInt16BigEndian(clean.AsSpan(4)))] : clean);
    }

    [Fact]
    public async Task What_says_how_the_colours_are_read_stays()
    {
        using (var image = new MagickImage("gradient:#C87A3C-#204060", new MagickReadSettings { Width = 32, Height = 24 }))
        {
            image.TransformColorSpace(ColorProfiles.SRGB, ColorProfiles.USWebCoatedSWOP);
            var print = With(image.ToByteArray(MagickFormat.Jpeg), ExifSegment(Exif()));
            var clean = await CleanAsync(print, everything: true);
            Assert.Equal(1, Count(clean, "Adobe\0"));
            Assert.Equal(Pixels(print), Pixels(clean));
            using var again = new MagickImage(clean);
            Assert.NotNull(again.GetColorProfile());
            Assert.Equal(ColorSpace.CMYK, again.ColorSpace);
        }

        var png = await CleanAsync(Png(), everything: true, "png");
        Assert.Equal(1, Count(png, "gAMA"));
        Assert.Equal(0, Count(png, "pHYs") + Count(png, "tIME") + Count(png, "tEXt") + Count(png, "zTXt"));
        // Pixels that aren't square: the picture would be stretched without it.
        var stretched = WithChunks(PlainPng(), Chunk("pHYs", U32(2, true), U32(1, true), [0]));
        Assert.Equal(stretched, await CleanAsync(stretched, everything: true, "png"));
    }

    [Fact]
    public async Task Something_else_in_a_colour_profiles_place_goes()
    {
        var name = "ICC_PROFILE\0"u8.ToArray();
        var file = With(PlainJpeg(), Segment(0xE2, name, [1, 1], Encoding.ASCII.GetBytes("no profile " + Kept + new string(' ', 200))));
        Assert.Equal(0, Count(await CleanAsync(file, everything: true), Kept));
        // One with a part missing is no profile either.
        var profile = ColorProfiles.AdobeRGB1998.ToByteArray()!;
        file = With(PlainJpeg(), Segment(0xE2, name, [1, 2], profile));
        Assert.Equal(0, Count(await CleanAsync(file, everything: true), "acsp"));
        Assert.Equal(1, Count(await CleanAsync(With(PlainJpeg(), Segment(0xE2, name, [1, 1], profile)), everything: true), "acsp"));

        var png = WithChunks(PlainPng(), Chunk("iCCP", [.. "x\0\0"u8], Packed(Encoding.ASCII.GetBytes(Kept + new string(' ', 200)))));
        Assert.Equal(PlainPng().Length, (await CleanAsync(png, everything: true, "png")).Length);
        png = WithChunks(PlainPng(), Chunk("iCCP", [.. "x\0\0"u8], Packed(profile)));
        Assert.Equal(png, await CleanAsync(png, everything: true, "png"));
    }

    [Fact]
    public async Task An_animated_PNG_and_an_animated_WebP_and_GIF_keep_their_frames()
    {
        var control = Chunk("fcTL", new byte[26]);
        byte[] apng = [.. WithChunks(PlainPng(), Chunk("acTL", U32(1, true), U32(0, true)), control, Chunk("eXIf", Exif()))];
        var clean = await CleanAsync(apng, everything: true, "apng");
        Assert.Equal((1, 1), (Count(clean, "acTL"), Count(clean, "fcTL")));
        Assert.Equal(0, Count(clean, Kept));

        using var frames = new MagickImageCollection();
        for (var i = 0; i < 3; i++)
            frames.Add(new MagickImage(new MagickColor((byte)(i * 80), 100, 50), 30, 20) { AnimationDelay = 10 });
        foreach (var (format, extension) in new[] { (MagickFormat.WebP, "webp"), (MagickFormat.Gif, "gif") })
        {
            var plain = frames.ToByteArray(format);
            byte[] body = extension == "webp" ? [.. plain.AsSpan(8), .. RiffChunk("EXIF", Exif())] : [];
            byte[] file = extension == "webp" ? [.. "RIFF"u8, .. U32((uint)body.Length, false), .. body]
                : [.. plain[..^1], 0x21, 0xFE, 8, .. Encoding.ASCII.GetBytes(Kept), 0, 0x3B];
            clean = await CleanAsync(file, everything: true, extension);
            Assert.Equal(0, Count(clean, Kept));
            using var read = new MagickImageCollection(clean);
            Assert.Equal(3, read.Count);
        }
    }

    /// <summary>An AVIF ImageMagick wrote, with EXIF and XMP.</summary>
    private static byte[] RealAvif()
    {
        using var image = new MagickImage("gradient:#C87A3C-#204060", new MagickReadSettings { Width = 64, Height = 48 });
        image.SetProfile(new ExifProfile([.. "Exif\0\0"u8, .. Exif(orientation: 1)]));
        image.SetProfile(new XmpProfile(Utf8(Xmp())));
        return image.ToByteArray(MagickFormat.Avif);
    }

    [Fact]
    public async Task An_AVIF_from_a_real_encoder_is_cleaned_and_shows_the_same_picture()
    {
        var file = RealAvif();
        Assert.True(Count(file, Secret) > 0);
        foreach (var everything in new[] { false, true })
        {
            var copy = await CleanAsync(file, everything, "avif");
            Assert.All(SecretBytes, secret => Assert.Equal(0, Count(copy, secret)));
            Assert.Equal(everything, Count(copy, Kept) == 0);
            Assert.Equal(Pixels(file), Pixels(copy));
        }
    }

    // ───────── Refused ─────────

    [Fact]
    public async Task A_block_that_cant_be_read_refuses_Remove_location_and_goes_with_everything()
    {
        var gps = Exif();
        var pointer = gps.AsSpan().IndexOf((byte[])[0x25, 0x88, 4, 0]);
        var outside = (byte[])gps.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(outside.AsSpan(pointer + 8), 0x7FFFFFFF);
        // The GPS directory is the first directory itself.
        var shared = (byte[])gps.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(shared.AsSpan(pointer + 8), 8);
        // A second directory laid over the first: taking the entry out of one would move the other's.
        var over = (byte[])gps.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(over.AsSpan(8 + 2 + 6 * 12), 8 + 12);
        var cut = gps[..(gps.Length / 3)];
        byte[][] segments =
        [
            ExifSegment(outside), ExifSegment(shared), ExifSegment(over), ExifSegment(cut), ExifSegment("not a TIFF header"u8.ToArray()),
            XmpSegment(Utf8(Xmp()[..400])), XmpSegment(Utf8("<!DOCTYPE x [<!ENTITY a 'b'>]><x:xmpmeta xmlns:x='adobe:ns:meta/'>&a;</x:xmpmeta>")),
            XmpSegment(Utf8("<a xmlns='urn:a'>" + string.Concat(Enumerable.Repeat("<b>", 500)) + string.Concat(Enumerable.Repeat("</b>", 500)) + "</a>")),
            PhotoshopSegment(Resource(0x0404, Iptc())[..60]), PhotoshopSegment(Resource(0x0404, [.. Dataset(5, "x"), 1, 2, 3])),
            ExtendedSegments(Utf8(Xmp()), 700)[..^800],
        ];
        for (var i = 0; i < segments.Length; i++)
        {
            // The last one is a segment cut in the middle: what follows is what can't be read.
            var whole = i < segments.Length - 1;
            await RefusedAsync(With(PlainJpeg(), segments[i]));
            if (!whole)
                continue;
            var clean = await CleanAsync(With(PlainJpeg(), segments[i]), everything: true);
            Assert.All(SecretBytes, secret => Assert.Equal(0, Count(clean, secret)));
        }
    }

    [Fact]
    public async Task An_EXIF_under_another_name_is_cleaned_or_refused_never_passed_over()
    {
        var odd = Segment(0xE1, "Exif\0\u0001"u8.ToArray(), Exif());
        var clean = await CleanAsync(With(PlainJpeg(), odd));
        Assert.All(SecretBytes, secret => Assert.Equal(0, Count(clean, secret)));
        await RefusedAsync(With(PlainJpeg(), Segment(0xE1, "EXIF\0\0"u8.ToArray(), Exif())));
        await RefusedAsync(With(PlainJpeg(), Segment(0xE1, [1, 2, 3], Exif())));
        Assert.Equal(await CleanAsync(PlainJpeg(), everything: true), await CleanAsync(With(PlainJpeg(), Segment(0xE1, [1, 2, 3], Exif())), everything: true));
        // A marker the standard keeps for later: nobody knows what is in it.
        var reserved = With(PlainJpeg(), Segment(0xF3, new byte[10]));
        Assert.True(Look(reserved).HoldsUnseen);
        await RefusedAsync(reserved, everything: true);
    }

    [Fact]
    public async Task A_file_whose_metadata_cant_be_read_but_can_go_whole_is_told_from_one_nothing_can_be_done_with()
    {
        var folder = fx.NewFolder();
        var path = Path.Combine(folder, "photo.jpg");
        await File.WriteAllBytesAsync(path, With(PlainJpeg(), XmpSegment("<broken"u8.ToArray())), Token);
        Assert.Equal(new MetadataLook(false, false, true), await MetadataCleaner.LookAsync(path, Token));
        await File.WriteAllBytesAsync(path, [1, 2, 3], Token);
        await Assert.ThrowsAsync<MetadataRefusedException>(() => MetadataCleaner.LookAsync(path, Token));
    }

    [Fact]
    public async Task An_extended_XMP_with_a_part_missing_refuses_Remove_location()
    {
        var packet = Utf8(Xmp());
        var segments = ExtendedSegments(packet, 700);
        var first = 4 + 35 + 40 + 700;
        await RefusedAsync(With(PlainJpeg(), segments[first..]));
        // The same part twice.
        await RefusedAsync(With(PlainJpeg(), segments[..first], segments));
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public async Task A_file_cut_short_is_refused_or_its_picture_is_what_there_was(string name)
    {
        var file = Example(name);
        foreach (var length in new[] { 0, 1, 11, 40, file.Length / 4, file.Length / 2, file.Length - 1 })
        {
            foreach (var everything in new[] { false, true })
            {
                try
                {
                    var copy = await CleanAsync(file[..length], everything, ExtensionOf(name));
                    Assert.All(SecretBytes, secret => Assert.Equal(0, Count(copy, secret)));
                }
                catch (MetadataRefusedException) { }
            }
        }
    }

    [Fact]
    public async Task What_Filee_doesnt_know_refuses_Remove_everything_where_the_picture_may_need_it()
    {
        await RefusedAsync(WithChunks(PlainPng(), Chunk("ABCD", new byte[10])), everything: true, "png");
        await RefusedAsync(Heif(more: "abcd"), everything: true, "heic");
        Assert.Equal(PlainPng().Length, (await CleanAsync(WithChunks(PlainPng(), Chunk("abCd", new byte[10])), everything: true, "png")).Length);
        await RefusedAsync(Encoding.ASCII.GetBytes("no picture at all, whatever its name says"), everything: true);
    }

    [Fact]
    public async Task A_place_in_an_animations_movie_box_refuses_Remove_location_and_goes_with_everything()
    {
        var file = Heif("avis");
        var movie = Box("moov", Box("mvhd", new byte[100]), Box("trak", Box("udta", Box("\u00A9xyz", Encoding.ASCII.GetBytes("+45.5 " + Secret)))));
        byte[] placed = [.. file, .. movie];

        await RefusedAsync(placed, extension: "avif");
        var clean = await CleanAsync(placed, everything: true, "avif");

        Assert.Equal(placed.Length, clean.Length);
        Assert.All(SecretBytes, secret => Assert.Equal(0, Count(clean, secret)));
    }

    [Fact]
    public async Task Metadata_that_lies_in_the_pictures_data_is_refused()
    {
        var file = Heif();
        // The EXIF's place in the list made the picture's.
        var data = (uint)(file.AsSpan().IndexOf("mdat"u8) + 4);
        var at = file.AsSpan().IndexOf(U32(data + 500, true));
        U32(data + 100, true).CopyTo(file, at);

        await RefusedAsync(file, extension: "heic");
        await RefusedAsync(file, everything: true, "heic");
    }

    [Fact]
    public async Task Text_that_unpacks_to_far_more_than_a_file_holds_is_refused_unless_it_goes_unread()
    {
        var bomb = Packed(new byte[40 * 1024 * 1024]);
        var file = WithChunks(PlainPng(), Chunk("iTXt", [.. "XML:com.adobe.xmp\0"u8, 1, 0, 0, 0], bomb));
        await RefusedAsync(file, extension: "png");
        Assert.Equal(PlainPng().Length, (await CleanAsync(file, everything: true, "png")).Length);
        // A comment is no place's: it is never unpacked.
        var comment = WithChunks(PlainPng(), Chunk("zTXt", [.. "Comment\0\0"u8], bomb));
        Assert.Equal(comment, await CleanAsync(comment, extension: "png"));
    }

    [Fact]
    public void A_large_video_after_the_picture_is_streamed_and_stays()
    {
        var folder = fx.NewFolder();
        const long video = 80L * 1024 * 1024;
        using var file = File.Create(Path.Combine(folder, "motion.jpg"));
        file.Write(Jpeg());
        file.Write(Box("ftyp", "isom"u8.ToArray()));
        file.SetLength(file.Length + video);
        using var copy = File.Create(Path.Combine(folder, "copy.jpg"));
        var before = GC.GetAllocatedBytesForCurrentThread();

        MetadataCleaner.Planned(file, RemovalMode.Everything, Token).WriteTo(copy);

        var used = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(used < 8 * 1024 * 1024, $"{used} bytes allocated");
        Assert.True(copy.Length > video);
    }

    [Fact]
    public async Task Cancelling_leaves_no_copy()
    {
        var folder = fx.NewFolder();
        var source = Path.Combine(folder, "photo.jpg");
        await File.WriteAllBytesAsync(source, Jpeg(), Token);
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MetadataCleaner.CleanAsync(source, Path.Combine(folder, "copy.jpg"), true, cancel.Token));

        Assert.Single(Directory.GetFileSystemEntries(folder));
    }

    // ───────── The conversion ─────────

    private static Preset Conversion(MetadataEdits edits) =>
        MetadataTool.ConversionOf(BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.MetadataId), edits, replaceOriginal: false);

    [Fact]
    public void A_conversion_that_only_removes_takes_Filees_own_code_and_one_that_changes_a_field_ExifTool_when_there_is_one()
    {
        var own = fx.Converters.OfType<MetadataCleanerConverter>().Single();
        Assert.True(own.GetStatus().IsAvailable);
        Assert.All(own.Edges, e => Assert.True(e is { Metadata: true } && e.From == e.To && FormatRegistry.FindById(e.From) is not null));
        var exifTool = fx.Converters.OfType<ExifToolConverter>().Single();
        foreach (var planner in new[] { new RoutePlanner(fx.Converters), new RoutePlanner(fx.Converters.Reverse()) })
        {
            foreach (var format in MetadataCleaner.Formats)
            {
                Assert.Same(own, planner.Plan(format, format, metadata: true, removesOnly: true)!.Steps.Single().Converter);
                Assert.Same(exifTool, planner.Plan(format, format, metadata: true)!.Steps.Single().Converter);
                Assert.NotSame(own, planner.Plan(format, format)?.Steps.Single().Converter);
            }
            Assert.Same(exifTool, planner.Plan("mp4", "mp4", metadata: true, removesOnly: true)!.Steps.Single().Converter);
        }
        // Without ExifTool the pictures whose fields Filee changes itself, and no other.
        var alone = new RoutePlanner([own]);
        Assert.All(MetadataWriter.Formats, format => Assert.Same(own, alone.Plan(format, format, metadata: true)!.Steps.Single().Converter));
        Assert.All(["gif", "heic", "avif", "tiff", "mp4"], format => Assert.Null(alone.Plan(format, format, metadata: true)));

        Assert.True(new MetadataEdits { RemoveAll = true }.RemovesOnly);
        Assert.True(new MetadataEdits { RemoveLocation = true }.RemovesOnly);
        Assert.False(new MetadataEdits().RemovesOnly);
        Assert.False(new MetadataEdits { RemoveAll = true, Remove = ["IFD0:Orientation"] }.RemovesOnly);
        Assert.False(new MetadataEdits { RemoveLocation = true, Set = { ["XMP-dc:Title"] = ["x"] } }.RemovesOnly);
    }

    [Fact]
    public async Task A_conversion_writes_a_copy_by_the_output_rule_keeps_the_extension_and_says_what_refused_it()
    {
        var folder = fx.NewFolder();
        var path = Path.Combine(folder, "photo.jpeg");
        await File.WriteAllBytesAsync(path, TwoPictures(Jpeg(), PlainJpeg()), Token);

        var job = await fx.ConvertAsync([path], Conversion(new MetadataEdits { RemoveLocation = true }));

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var copy = Assert.Single(job.Outputs);
        Assert.Equal("photo_metadata.jpeg", Path.GetFileName(copy));
        Assert.Equal(0, Count(await File.ReadAllBytesAsync(copy, Token), Secret));
        Assert.Equal("notice.metadata_holds_more", job.Files.Single().NoticeKey);

        var broken = Path.Combine(folder, "broken.jpg");
        await File.WriteAllBytesAsync(broken, With(PlainJpeg(), ExifSegment("broken"u8.ToArray())), Token);
        var refused = Assert.Single((await fx.ConvertAsync([broken], Conversion(new MetadataEdits { RemoveLocation = true }),
            Cleaning(new MetadataCleanerConverter { LocateExifTool = () => null }))).Files);
        Assert.Equal((FileState.Failed, "error.metadata_refused"), (refused.State, refused.ErrorKey));
        Assert.Equal(3, Directory.GetFileSystemEntries(folder).Length);
    }

    private ConverterCatalog Cleaning(MetadataCleanerConverter own) => new(fx.Converters.Select(c => c is MetadataCleanerConverter ? own : c).ToArray());

    /// <summary>What Filee can't read whole, ExifTool may: a file it refuses isn't lost to whoever has it.</summary>
    [Fact]
    public async Task A_file_Filee_refuses_goes_to_ExifTool_when_there_is_one()
    {
        var folder = fx.NewFolder();
        var broken = Path.Combine(folder, "broken.jpg");
        await File.WriteAllBytesAsync(broken, With(PlainJpeg(), ExifSegment("broken"u8.ToArray())), Token);
        var asked = new List<string>();
        var own = new MetadataCleanerConverter
        {
            LocateExifTool = () => "exiftool",
            WriteWithExifTool = (exifTool, source, target, edits, _, _) =>
            {
                asked.Add($"{exifTool} {Path.GetFileName(source)} {edits.RemoveLocation}");
                File.Copy(source, target, overwrite: true);
                return Task.CompletedTask;
            },
        };

        var job = await fx.ConvertAsync([broken], Conversion(new MetadataEdits { RemoveLocation = true }), Cleaning(own));

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(["exiftool broken.jpg True"], asked);
        Assert.Equal("broken_metadata.jpg", Path.GetFileName(Assert.Single(job.Outputs)));

        // One that reads is Filee's own work.
        var whole = Path.Combine(folder, "whole.jpg");
        await File.WriteAllBytesAsync(whole, Jpeg(), Token);
        Assert.Equal(JobState.Completed, (await fx.ConvertAsync([whole], Conversion(new MetadataEdits { RemoveLocation = true }), Cleaning(own))).State);
        Assert.Single(asked);
    }

    // ───────── Beside ExifTool ─────────

    private static byte[] Real(string name) => name switch { "png" => OrdinaryPng(), "avif" => RealAvif(), _ => Example(name) };

    [Theory]
    [InlineData("jpg")]
    [InlineData("jpg, big-endian")]
    [InlineData("png")]
    [InlineData("webp")]
    [InlineData("webp, named EXIF")]
    [InlineData("gif")]
    [InlineData("avif")]
    public async Task ExifTool_finds_no_place_in_a_cleaned_copy_and_no_field_in_an_emptied_one(string name)
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        foreach (var file in new[] { Real(name), name == "avif" ? Real(name) : Example(name) })
        {
            var (placeless, _, _) = await CleanFileAsync(file, extension: ExtensionOf(name));
            Assert.Equal([], (await ExifTool.ReadAsync(exifTool, placeless, Token)).Where(f => f.Editable && ExifTool.IsLocation(f)).Select(f => f.Key));

            var (empty, _, _) = await CleanFileAsync(file, everything: true, ExtensionOf(name));
            var fields = await ExifTool.ReadAsync(exifTool, empty, Token);
            Assert.Equal([], fields.Where(f => f.Editable && !ExifTool.KeptByRemoveAll(f)).Select(f => f.Key));
            Assert.Contains(fields, ExifTool.KeptByRemoveAll);
        }
    }

    /// <summary>
    /// The fields both should leave alike, not the file's own facts nor what ExifTool writes of itself. Two differ on
    /// purpose: Filee also takes W3C's latitude and longitude, and the digest of a changed extended XMP is a new one.
    /// </summary>
    private static List<string> Compared(IReadOnlyList<MetadataField> fields) =>
    [
        .. fields.Where(f => f.Editable && f.Family != "File" && !ExifTool.NotInTheFile.Contains(f.Group)
                             && f.Group != "XMP-geo" && f.Tag is not ("HasExtendedXMP" or "ColorSpace"))
            // An orientation of 0 means nothing: ExifTool keeps it, Filee writes 1, the picture as it is. ImageMagick writes 0
            // into an AVIF on some systems.
            .Select(f => f.Key == "IFD0:Orientation" && f.Value == "Unknown (0)" ? $"{f.Key} = Horizontal (normal)" : $"{f.Key} = {f.Value}")
            .Distinct().Order(StringComparer.Ordinal),
    ];

    [Theory]
    [InlineData("jpg")]
    [InlineData("jpg, big-endian")]
    [InlineData("png")]
    [InlineData("webp")]
    [InlineData("webp, named EXIF")]
    [InlineData("gif")]
    [InlineData("avif")]
    public async Task Both_actions_leave_the_fields_ExifTool_leaves(string name)
    {
        var exifTool = MetadataTests.ExifToolOrSkip();
        var folder = fx.NewFolder();
        var source = Path.Combine(folder, "photo." + ExtensionOf(name));
        await File.WriteAllBytesAsync(source, Real(name), Token);
        foreach (var everything in new[] { false, true })
        {
            var theirs = Path.Combine(folder, $"theirs{everything}.{ExtensionOf(name)}");
            try
            {
                await ExifTool.WriteAsync(exifTool, source, theirs, new MetadataEdits { RemoveAll = everything, RemoveLocation = !everything }, Token);
            }
            catch (IOException ex)
            {
                Assert.Skip("ExifTool doesn't write this file, so there is nothing to compare: " + ex.Message);
            }
            var (own, _, _) = await CleanFileAsync(Real(name), everything, ExtensionOf(name));

            Assert.Equal(Compared(await ExifTool.ReadAsync(exifTool, theirs, Token)), Compared(await ExifTool.ReadAsync(exifTool, own, Token)));
        }
    }
}
