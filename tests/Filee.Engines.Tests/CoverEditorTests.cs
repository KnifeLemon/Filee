// Cover art of MP3, M4A and FLAC files (#2260): only the picture may change. The samples come from the installed FFmpeg,
// with the tags FFmpeg can't write added by hand.

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;
using Filee.Engines.Media;
using ImageMagick;

namespace Filee.Engines.Tests;

public sealed class CoverEditorTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly (string Ffmpeg, string Ffprobe)? Tools = FfmpegConverter.Locate();
    private static readonly PreparedCover Red = new([0xFF, 0xD8, 0xFF, 0x00, 0xE0, 1, 0xFF], "image/jpeg", 10, 20);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ───────── The whole file ─────────

    [Theory]
    [InlineData("mp3", false)]
    [InlineData("m4a", false)]
    [InlineData("m4a", true)]
    [InlineData("flac", false)]
    public async Task Only_the_cover_changes(string extension, bool headerFirst)
    {
        Assert.SkipUnless(Tools is not null, "FFmpeg is not installed");
        var folder = fx.NewFolder();
        var input = await MakeSongAsync(folder, extension, headerFirst);
        var original = await File.ReadAllBytesAsync(input, Ct);
        var before = await DescribeAsync(input);
        Assert.Equal(extension != "flac", before.Contains("Second half")); // FFmpeg writes no chapters into FLAC
        Assert.Contains("la la", before);
        Assert.Equal(extension == "m4a" && !headerFirst, before.Contains("iTunSMPB"));
        var first = await CoverEditor.PrepareAsync(EngineFixture.MakeImage(folder, "a.png", MagickFormat.Png, 64, 48), Ct);
        var second = await CoverEditor.PrepareAsync(EngineFixture.MakeImage(folder, "b.jpg", MagickFormat.Jpeg, 640, 480), Ct);
        string Out(string name) => Path.Combine(folder, name + "." + extension);

        await CoverEditor.SetAsync(input, Out("added"), first, Ct);
        await CoverEditor.SetAsync(Out("added"), Out("replaced"), second, Ct);
        await CoverEditor.RemoveAsync(Out("replaced"), Out("removed"), Ct);
        await CoverEditor.RemoveAsync(input, Out("untouched"), Ct);

        foreach (var name in new[] { "added", "replaced", "removed", "untouched" })
        {
            Assert.Equal(before, await DescribeAsync(Out(name)));
            Assert.Equal(await SoundAsync(input), await SoundAsync(Out(name)));
        }
        Assert.Equal(first.Bytes, Assert.Single(await PicturesAsync(Out("added"))));
        Assert.Equal(second.Bytes, Assert.Single(await PicturesAsync(Out("replaced"))));
        Assert.Empty(await PicturesAsync(Out("removed")));
        Assert.Equal(original, await File.ReadAllBytesAsync(input, Ct));
        Assert.Empty(Directory.GetFiles(folder, "*.filee-tmp"));
    }

    [Theory]
    [InlineData("mp3")]
    [InlineData("m4a")]
    [InlineData("flac")]
    public async Task A_file_that_only_has_the_name_is_refused_and_leaves_nothing(string extension)
    {
        var folder = fx.NewFolder();
        var input = Path.Combine(folder, "fake." + extension);
        await File.WriteAllTextAsync(input, "just some text, no sound in here at all", Ct);
        var output = Path.Combine(folder, "out." + extension);
        await File.WriteAllTextAsync(output, "kept", Ct);

        await Assert.ThrowsAsync<InvalidDataException>(() => CoverEditor.SetAsync(input, output, Red, Ct));

        Assert.Equal("kept", await File.ReadAllTextAsync(output, Ct));
        Assert.Equal(2, Directory.GetFiles(folder).Length);
    }

    [Fact]
    public async Task Cancelling_leaves_nothing()
    {
        var folder = fx.NewFolder();
        var input = Path.Combine(folder, "song.flac");
        byte[] file = [.. "fLaC"u8, 0x81, 0, 0, 0, 1, 2, 3];
        await File.WriteAllBytesAsync(input, file, Ct);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CoverEditor.SetAsync(input, Path.Combine(folder, "out.flac"), Red, new CancellationToken(true)));
        Assert.Equal([input], Directory.GetFiles(folder));
    }

    [Fact]
    public async Task The_original_and_other_types_are_refused()
    {
        var path = Path.Combine(fx.NewFolder(), "song.flac");
        await Assert.ThrowsAsync<ArgumentException>(() => CoverEditor.SetAsync(path, path, Red, Ct));
        await Assert.ThrowsAsync<ConversionRefusedException>(() => CoverEditor.RemoveAsync(Path.ChangeExtension(path, "ogg"), path, Ct));
    }

    // ───────── ID3 ─────────

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Id3_keeps_every_other_frame_byte_for_byte(int version)
    {
        var v = (byte)version;
        byte[] big = new byte[300]; // its size differs between 2.3 and 2.4
        Array.Fill(big, (byte)'x');
        byte[][] others =
        [
            Frame(v, "TPE1", [3, .. "One\0Two"u8]), Frame(v, "TXXX", [3, .. "MOOD\0calm"u8]), Frame(v, "TXXX", [3, .. "MOOD\0loud"u8]),
            Frame(v, "USLT", [3, .. "tur"u8, 0, .. big]), Frame(v, "CHAP", [.. "c1\0"u8, .. new byte[16]]), Frame(v, "PRIV", [.. "me\0"u8, 0xFF, 0, 0xFF]),
        ];
        var back = Frame(v, "APIC", [0, .. "image/png\0"u8, 4, 0, 9, 9]);
        var front = Frame(v, "APIC", [1, .. "image/png\0"u8, 3, 0, 0, 7, 7]);
        byte[] tag = [.. others[0], .. back, .. others[1], .. front, .. others[2], .. others[3], .. others[4], .. others[5], .. new byte[50]];
        var added = Frame(v, "APIC", [0, .. "image/jpeg\0"u8, 3, 0, .. Red.Bytes]);
        byte flags = 0;

        Assert.Equal([.. others[0], .. added, .. back, .. others.Skip(1).SelectMany(f => f)], CoverEditor.EditId3(tag, v, ref flags, Red));
        Assert.Equal([.. others.SelectMany(f => f)], CoverEditor.EditId3(tag, v, ref flags, null));
    }

    [Fact]
    public void Id3_replaces_a_picture_of_the_type_other_when_none_is_a_front_cover()
    {
        var other = Frame(3, "APIC", [0, .. "image/png\0"u8, 0, 0, 9]);
        var artist = Frame(3, "APIC", [0, .. "image/png\0"u8, 8, 0, 9]);
        byte flags = 0;
        var edited = CoverEditor.EditId3([.. artist, .. other], 3, ref flags, Red);
        Assert.Equal([.. Frame(3, "APIC", [0, .. "image/jpeg\0"u8, 3, 0, .. Red.Bytes]), .. artist], edited);
    }

    [Fact]
    public void Id3_2_2_gets_its_own_kind_of_picture()
    {
        byte[] title = [.. "TT2"u8, 0, 0, 3, 0, (byte)'H', (byte)'i'];
        byte[] old = [.. "PIC"u8, 0, 0, 7, 0, .. "PNG"u8, 3, 0, 9];
        byte flags = 0;
        Assert.Equal([.. title, .. "PIC"u8, 0, 0, 13, 0, .. "JPG"u8, 3, 0, .. Red.Bytes], CoverEditor.EditId3([.. title, .. old], 2, ref flags, Red));
        Assert.Equal(title, CoverEditor.EditId3([.. title, .. old], 2, ref flags, null));
    }

    [Fact]
    public void Id3_unsynchronisation_and_extended_headers_are_understood()
    {
        // 2.3: a zero after every FF of the whole tag, behind an extended header.
        byte flags = 0xC0;
        byte[] tag = [0, 0, 0, 6, 0, 0, 0, 0, 0, 0, .. "PRIV"u8, 0, 0, 0, 2, 0, 0, 0xFF, 0, 0xE0];
        Assert.Equal([.. "PRIV"u8, 0, 0, 0, 2, 0, 0, 0xFF, 0xE0], CoverEditor.EditId3(tag, 3, ref flags, null));
        Assert.Equal(0, flags);

        // 2.4: each frame for itself; the header's flag stays, so the new frame follows it.
        flags = 0x80;
        byte[] frame = [.. "PRIV"u8, 0, 0, 0, 3, 0, 2, 0xFF, 0, 0xE0];
        var edited = CoverEditor.EditId3(frame, 4, ref flags, Red);
        Assert.Equal(0x80, flags);
        Assert.Equal(frame, edited[..frame.Length]);
        Assert.Equal(3, edited[frame.Length + 9]);
        Assert.Equal(21, edited[frame.Length + 13]); // the length before: 14 + 7 bytes
        Assert.Equal([0xFF, 0xD8, 0xFF, 0, 0, 0xE0, 1, 0xFF, 0], edited[^9..]);
    }

    [Fact]
    public void Id3_2_4_with_the_sizes_of_2_3_is_understood()
    {
        byte[] title = [.. "TIT2"u8, 0, 0, 0, 200, 0, 0, .. Enumerable.Repeat((byte)'a', 200)];
        byte flags = 0;
        Assert.Equal(title, CoverEditor.EditId3([.. title, .. new byte[20]], 4, ref flags, null));
    }

    [Fact]
    public void A_damaged_id3_tag_is_refused()
    {
        byte flags = 0;
        Assert.Throws<InvalidDataException>(() => CoverEditor.EditId3([.. "TIT2"u8, 0, 0, 0, 99, 0, 0, 1], 3, ref flags, Red));
    }

    // ───────── FLAC and M4A with more than one picture ─────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_album_job_changes_the_good_songs_and_leaves_a_damaged_one_alone(bool replaceOriginal)
    {
        var folder = fx.NewFolder();
        var good = Path.Combine(folder, "good.mp3");
        var damaged = Path.Combine(folder, "damaged.flac");
        await File.WriteAllBytesAsync(good, MpegFrame, Ct);
        await File.WriteAllBytesAsync(damaged, "fLaC"u8.ToArray(), Ct);
        var tool = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.CoverArtId);
        var edit = new CoverEdit { Bytes = Red.Bytes, MimeType = Red.MimeType, Width = Red.Width, Height = Red.Height };
        var trash = fx.NewFolder();
        // Every engine there is, so FFmpeg could take the job if the cover were lost on the way.
        await using var queue = new JobQueue(fx.Catalog, moveToTrash: path =>
        {
            File.Move(path, Path.Combine(trash, Path.GetFileName(path)));
            return null;
        });
        var job = new ConversionJob([good, damaged], CoverArtTool.ConversionOf(tool, edit, replaceOriginal), "Cover art");

        await queue.RunAsync(job);

        Assert.Equal(JobState.CompletedWithErrors, job.State);
        var output = Assert.Single(job.Outputs);
        Assert.Equal(replaceOriginal ? good : Path.Combine(folder, "good_cover.mp3"), output);
        Assert.Equal(Red.Bytes, (await CoverEditor.ReadAsync(output, Ct))!.Bytes);
        Assert.Equal("error.cover_audio_unreadable", job.Files.Single(f => f.SourcePath == damaged).ErrorKey);
        Assert.Equal("fLaC"u8.ToArray(), await File.ReadAllBytesAsync(damaged, Ct));
        Assert.Equal(replaceOriginal ? 2 : 3, Directory.GetFiles(folder).Length);
    }

    [Fact]
    public async Task Flac_keeps_the_other_blocks_and_pictures()
    {
        var folder = fx.NewFolder();
        var input = Path.Combine(folder, "a.flac");
        byte[] info = [0, 0, 0, 2, 1, 2], comments = [4, 0, 0, 3, 5, 5, 5], back = [6, 0, 0, 5, 0, 0, 0, 4, 9], front = [6, 0, 0, 5, 0, 0, 0, 3, 8];
        byte[] padding = [0x81, 0, 0, 2, 0, 0], sound = [0xFF, 0xF8, 1, 2, 3];
        byte[] file = [.. "fLaC"u8, .. info, .. comments, .. back, .. front, .. padding, .. sound];
        await File.WriteAllBytesAsync(input, file, Ct);

        var output = Path.Combine(folder, "b.flac");
        await CoverEditor.SetAsync(input, output, Red, Ct);
        var block = Convert.FromBase64String(CoverArt.PictureBlock(Red.Bytes, Red.MimeType, 10, 20));
        byte[] expected = [.. "fLaC"u8, .. info, .. comments, 6, 0, 0, (byte)block.Length, .. block, .. back, .. padding, .. sound];
        Assert.Equal(expected, await File.ReadAllBytesAsync(output, Ct));

        await CoverEditor.RemoveAsync(input, output, Ct);
        expected = [.. "fLaC"u8, .. info, .. comments, .. padding, .. sound];
        Assert.Equal(expected, await File.ReadAllBytesAsync(output, Ct));
    }

    [Fact]
    public async Task M4a_keeps_the_pictures_after_the_cover()
    {
        Assert.SkipUnless(Tools is not null, "FFmpeg is not installed");
        var folder = fx.NewFolder();
        var input = await MakeSongAsync(folder, "m4a", headerFirst: true);
        var one = await CoverEditor.PrepareAsync(EngineFixture.MakeImage(folder, "1.png", MagickFormat.Png, 64, 64), Ct);
        var two = await CoverEditor.PrepareAsync(EngineFixture.MakeImage(folder, "2.png", MagickFormat.Png, 80, 80), Ct);
        await RunAsync(["-i", input, "-i", Path.Combine(folder, "1.png"), "-i", Path.Combine(folder, "2.png"), "-map", "0:a", "-map", "1", "-map", "2",
            "-c", "copy", "-disposition:v", "attached_pic", Path.Combine(folder, "both.m4a")]);
        var three = await CoverEditor.PrepareAsync(EngineFixture.MakeImage(folder, "3.jpg", MagickFormat.Jpeg, 96, 96), Ct);
        await CoverEditor.SetAsync(Path.Combine(folder, "both.m4a"), Path.Combine(folder, "new.m4a"), three, Ct);
        Assert.Equal([one.Bytes, two.Bytes], await PicturesAsync(Path.Combine(folder, "both.m4a")));
        Assert.Equal([three.Bytes, two.Bytes], await PicturesAsync(Path.Combine(folder, "new.m4a")));
    }

    [Fact]
    public async Task Removing_takes_out_every_cover_list_of_an_m4a()
    {
        Assert.SkipUnless(Tools is not null, "FFmpeg is not installed");
        var folder = fx.NewFolder();
        var input = await MakeSongAsync(folder, "m4a", headerFirst: true);
        var one = await CoverEditor.PrepareAsync(EngineFixture.MakeImage(folder, "1.png", MagickFormat.Png, 64, 64), Ct);
        var twice = Path.Combine(folder, "twice.m4a");
        await CoverEditor.SetAsync(input, twice, one, Ct);
        // The title's box becomes a second "covr" of the same size.
        var bytes = await File.ReadAllBytesAsync(twice, Ct);
        byte[] title = [0xA9, .. "nam"u8];
        "covr"u8.CopyTo(bytes.AsSpan(bytes.AsSpan().IndexOf(title)));
        await File.WriteAllBytesAsync(twice, bytes, Ct);
        var removed = Path.Combine(folder, "removed.m4a");
        await CoverEditor.RemoveAsync(twice, removed, Ct);
        Assert.Equal(-1, (await File.ReadAllBytesAsync(removed, Ct)).AsSpan().IndexOf("covr"u8));
        Assert.Equal(await SoundAsync(input), await SoundAsync(removed));
    }

    // ───────── The picture ─────────

    [Theory]
    [InlineData("small.png", MagickFormat.Png)]
    [InlineData("small.jpg", MagickFormat.Jpeg)]
    public async Task A_small_png_or_jpg_stays_as_it_is(string name, MagickFormat format)
    {
        var path = EngineFixture.MakeImage(fx.NewFolder(), name, format, 1500, 80);
        var cover = await CoverEditor.PrepareAsync(path, Ct);
        Assert.Equal(await File.ReadAllBytesAsync(path, Ct), cover.Bytes);
        Assert.Equal((1500, 80), (cover.Width, cover.Height));
    }

    [Theory]
    [InlineData("a.webp", MagickFormat.WebP)]
    [InlineData("a.bmp", MagickFormat.Bmp)]
    [InlineData("a.tiff", MagickFormat.Tiff)]
    [InlineData("a.gif", MagickFormat.Gif)]
    public async Task Other_pictures_become_jpg(string name, MagickFormat format)
    {
        var cover = await CoverEditor.PrepareAsync(EngineFixture.MakeImage(fx.NewFolder(), name, format, 90, 60), Ct);
        var info = new MagickImageInfo(cover.Bytes);
        Assert.Equal((MagickFormat.Jpeg, 90u, 60u), (info.Format, info.Width, info.Height));
        Assert.Equal("image/jpeg", cover.MimeType);
    }

    [Fact]
    public async Task A_large_transparent_picture_becomes_a_smaller_jpg_on_white()
    {
        var path = Path.Combine(fx.NewFolder(), "large.png");
        using (var image = new MagickImage(MagickColors.Transparent, 3000, 1000))
            await image.WriteAsync(path, MagickFormat.Png, Ct);
        var cover = await CoverEditor.PrepareAsync(path, Ct);
        Assert.Equal(("image/jpeg", 1500, 500), (cover.MimeType, cover.Width, cover.Height));
        Assert.Equal((3000, 1000, true), (cover.SourceWidth, cover.SourceHeight, cover.Shrunk));
        AssertColour(cover, MagickColors.White);
    }

    [Fact]
    public async Task Prepared_cover_reports_oriented_source_size_and_shrunk_flag()
    {
        var folder = fx.NewFolder();
        var small = EngineFixture.MakeImage(folder, "small.png", MagickFormat.Png, 800, 600);
        var preparedSmall = await CoverEditor.PrepareAsync(small, Ct);
        Assert.Equal((800, 600, false), (preparedSmall.SourceWidth, preparedSmall.SourceHeight, preparedSmall.Shrunk));

        var rotated = Path.Combine(folder, "rot.jpg");
        using (var image = new MagickImage(MagickColors.Teal, 3000, 1500))
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)Orientation.RightTop);
            image.SetProfile(exif);
            image.Orientation = Orientation.RightTop;
            await image.WriteAsync(rotated, MagickFormat.Jpeg, Ct);
        }
        var preparedRotated = await CoverEditor.PrepareAsync(rotated, Ct);
        Assert.Equal((1500, 3000, true), (preparedRotated.SourceWidth, preparedRotated.SourceHeight, preparedRotated.Shrunk));
        Assert.Equal((750, 1500), (preparedRotated.Width, preparedRotated.Height));
    }

    [Fact]
    public async Task A_small_photo_turned_by_its_orientation_tag_is_written_upright()
    {
        var path = Path.Combine(fx.NewFolder(), "phone.jpg");
        using (var image = new MagickImage(MagickColors.Teal, 1200, 800))
        {
            var exif = new ExifProfile();
            exif.SetValue(ExifTag.Orientation, (ushort)Orientation.RightTop);
            image.SetProfile(exif);
            image.Orientation = Orientation.RightTop;
            await image.WriteAsync(path, MagickFormat.Jpeg, Ct);
        }
        var cover = await CoverEditor.PrepareAsync(path, Ct);
        Assert.Equal((800, 1200, false), (cover.Width, cover.Height, cover.Shrunk));
        using var written = new MagickImage(cover.Bytes);
        Assert.Equal((800u, 1200u), (written.Width, written.Height));
        Assert.True(written.Orientation is Orientation.Undefined or Orientation.TopLeft, written.Orientation.ToString());
        Assert.True(written.GetExifProfile()?.GetValue(ExifTag.Orientation)?.Value is null or 1);
    }

    [Fact]
    public async Task A_small_cmyk_jpg_becomes_rgb()
    {
        var path = Path.Combine(fx.NewFolder(), "print.jpg");
        using (var image = new MagickImage(MagickColors.Teal, 300, 300) { ColorSpace = ColorSpace.CMYK })
            await image.WriteAsync(path, MagickFormat.Jpeg, Ct);
        Assert.Equal(ColorSpace.CMYK, new MagickImageInfo(path).ColorSpace);
        Assert.Equal(ColorSpace.sRGB, new MagickImageInfo((await CoverEditor.PrepareAsync(path, Ct)).Bytes).ColorSpace);
    }

    // ───────── Reading ─────────

    private static readonly byte[] MpegFrame = [0xFF, 0xFB, 0x90, 0x00, 0, 0, 0, 0];

    private static byte[] Id3Header(byte version, byte flags, int size) =>
        [.. "ID3"u8, version, 0, flags, (byte)(size >> 21 & 0x7F), (byte)(size >> 14 & 0x7F), (byte)(size >> 7 & 0x7F), (byte)(size & 0x7F)];

    private static byte[] MakePngBytes(MagickColor color, uint width, uint height)
    {
        using var img = new MagickImage(color, width, height);
        return img.ToByteArray(MagickFormat.Png);
    }

    private static byte[] MakeJpgBytes(MagickColor color, uint width, uint height)
    {
        using var img = new MagickImage(color, width, height);
        return img.ToByteArray(MagickFormat.Jpeg);
    }

    private static byte[] MakeMinimalM4a(byte[]? covrPayload = null, bool quickTimeMeta = false)
    {
        byte[]? meta = null;
        if (covrPayload is not null)
        {
            var ilst = MovieBoxes.Box("ilst", MovieBoxes.Box("covr", covrPayload));
            var hdlr = MovieBoxes.FullBox("hdlr", 0, 0, new byte[4], "mdirappl"u8.ToArray(), new byte[9]);
            meta = quickTimeMeta ? MovieBoxes.Box("meta", hdlr, ilst) : MovieBoxes.FullBox("meta", 0, 0, hdlr, ilst);
        }
        var moov = meta is null ? MovieBoxes.Box("moov") : MovieBoxes.Box("moov", MovieBoxes.Box("udta", meta));
        return [.. MovieBoxes.Box("ftyp", "M4A "u8.ToArray(), new byte[4]), .. moov, .. MovieBoxes.Box("mdat", [1, 2, 3, 4])];
    }

    private static byte[] MakeFlacPictureBlock(int type, string mime, byte[] imageBytes)
    {
        var mimeBytes = Encoding.ASCII.GetBytes(mime);
        return
        [
            .. MovieBoxes.U32((uint)type),
            .. MovieBoxes.U32((uint)mimeBytes.Length), .. mimeBytes,
            .. MovieBoxes.U32(0), // description
            .. MovieBoxes.U32(0), .. MovieBoxes.U32(0), .. MovieBoxes.U32(24), .. MovieBoxes.U32(0),
            .. MovieBoxes.U32((uint)imageBytes.Length), .. imageBytes,
        ];
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task Read_mp3_reads_every_id3_version_and_prefers_front_cover(int version)
    {
        var folder = fx.NewFolder();
        var jpg = MakeJpgBytes(MagickColors.Blue, 64, 48);
        var png = MakePngBytes(MagickColors.Green, 32, 24);
        var v = (byte)version;

        byte[] back, front;
        if (v == 2)
        {
            byte[] backBody = [0, .. "PNG"u8, 4, 0, .. png];
            byte[] frontBody = [0, .. "JPG"u8, 3, 0, .. jpg];
            back = [.. "PIC"u8, (byte)(backBody.Length >> 16), (byte)(backBody.Length >> 8), (byte)backBody.Length, .. backBody];
            front = [.. "PIC"u8, (byte)(frontBody.Length >> 16), (byte)(frontBody.Length >> 8), (byte)frontBody.Length, .. frontBody];
        }
        else
        {
            back = Frame(v, "APIC", [0, .. "image/png\0"u8, 4, 0, .. png]);
            // UTF-16 description to verify 2-byte null-terminator scanning.
            front = Frame(v, "APIC", [1, .. "image/jpeg\0"u8, 3, 0xFF, 0xFE, (byte)'A', 0, 0, 0, .. jpg]);
        }

        // Front cover preferred even when a back cover precedes it.
        var bothPath = Path.Combine(folder, $"both-v{v}.mp3");
        byte[] bothTag = [.. back, .. front];
        await File.WriteAllBytesAsync(bothPath, [.. Id3Header(v, 0, bothTag.Length), .. bothTag, .. MpegFrame], Ct);
        var readFront = await CoverEditor.ReadAsync(bothPath, Ct);
        Assert.NotNull(readFront);
        Assert.Equal(("JPG", 64, 48), (readFront.Format, readFront.Width, readFront.Height));
        Assert.Equal(jpg, readFront.Bytes);

        // Without a front cover, falls back to the first picture.
        var backOnlyPath = Path.Combine(folder, $"back-v{v}.mp3");
        await File.WriteAllBytesAsync(backOnlyPath, [.. Id3Header(v, 0, back.Length), .. back, .. MpegFrame], Ct);
        var readBack = await CoverEditor.ReadAsync(backOnlyPath, Ct);
        Assert.NotNull(readBack);
        Assert.Equal(("PNG", 32, 24), (readBack.Format, readBack.Width, readBack.Height));
        Assert.Equal(png, readBack.Bytes);
    }

    [Fact]
    public async Task Read_mp3_handles_unsynchronisation_extended_header_and_plain_24_sizes()
    {
        var folder = fx.NewFolder();
        var jpg = MakeJpgBytes(MagickColors.Orange, 40, 30);

        // ID3v2.3 whole-tag unsynchronisation + extended header.
        var apic23 = Frame(3, "APIC", [0, .. "image/jpeg\0"u8, 3, 0, .. jpg]);
        byte[] ext23 = [0, 0, 0, 6, 0, 0, 0, 0, 0, 0];
        var raw23 = (byte[])[.. ext23, .. apic23];
        var unsync23 = new List<byte>(raw23.Length + 16);
        for (var i = 0; i < raw23.Length; i++)
        {
            unsync23.Add(raw23[i]);
            if (raw23[i] == 0xFF && (i + 1 == raw23.Length || raw23[i + 1] is 0 or >= 0xE0))
                unsync23.Add(0);
        }
        var path23 = Path.Combine(folder, "unsync23.mp3");
        await File.WriteAllBytesAsync(path23, [.. Id3Header(3, 0xC0, unsync23.Count), .. unsync23, .. MpegFrame], Ct);
        var read23 = await CoverEditor.ReadAsync(path23, Ct);
        Assert.NotNull(read23);
        Assert.Equal(("JPG", 40, 30), (read23.Format, read23.Width, read23.Height));
        Assert.Equal(jpg, read23.Bytes);

        // ID3v2.4 per-frame unsynchronisation + data length indicator (written by EditId3 itself).
        byte flags = 0x80;
        var edited24 = CoverEditor.EditId3([], 4, ref flags, new PreparedCover(jpg, "image/jpeg", 40, 30));
        var path24 = Path.Combine(folder, "unsync24.mp3");
        await File.WriteAllBytesAsync(path24, [.. Id3Header(4, flags, edited24.Length), .. edited24, .. MpegFrame], Ct);
        var read24 = await CoverEditor.ReadAsync(path24, Ct);
        Assert.NotNull(read24);
        Assert.Equal(("JPG", 40, 30), (read24.Format, read24.Width, read24.Height));
        Assert.Equal(jpg, read24.Bytes);

        // ID3v2.4 with 2.3 plain frame sizes (> 127 bytes so byte has high bit set).
        byte[] body = [0, .. "image/jpeg\0"u8, 3, 0, .. jpg];
        byte[] plain24 = [.. "APIC"u8, .. MovieBoxes.U32((uint)body.Length), 0, 0, .. body];
        var pathPlain = Path.Combine(folder, "plain24.mp3");
        await File.WriteAllBytesAsync(pathPlain, [.. Id3Header(4, 0, plain24.Length), .. plain24, .. MpegFrame], Ct);
        var readPlain = await CoverEditor.ReadAsync(pathPlain, Ct);
        Assert.NotNull(readPlain);
        Assert.Equal(jpg, readPlain.Bytes);
    }

    [Fact]
    public async Task Read_flac_prefers_front_cover_and_accepts_broken_mime()
    {
        var folder = fx.NewFolder();
        var jpg = MakeJpgBytes(MagickColors.Red, 48, 36);
        var png = MakePngBytes(MagickColors.Yellow, 24, 24);
        var backData = MakeFlacPictureBlock(4, "", png);
        var frontData = MakeFlacPictureBlock(3, new string('x', 80), jpg); // >= 64-byte MIME
        byte[] info = [0, 0, 0, 2, 1, 2];
        byte[] back = [6, (byte)(backData.Length >> 16), (byte)(backData.Length >> 8), (byte)backData.Length, .. backData];
        byte[] front = [0x86, (byte)(frontData.Length >> 16), (byte)(frontData.Length >> 8), (byte)frontData.Length, .. frontData];
        var path = Path.Combine(folder, "broken-mime.flac");
        await File.WriteAllBytesAsync(path, [.. "fLaC"u8, .. info, .. back, .. front, 0xFF, 0xF8, 1, 2], Ct);

        var cover = await CoverEditor.ReadAsync(path, Ct);
        Assert.NotNull(cover);
        Assert.Equal(("JPG", 48, 36), (cover.Format, cover.Width, cover.Height));
        Assert.Equal(jpg, cover.Bytes);
    }

    [Fact]
    public async Task Read_m4a_returns_first_data_box_in_covr_and_handles_quicktime_meta()
    {
        var folder = fx.NewFolder();
        var first = MakePngBytes(MagickColors.Purple, 50, 40);
        var second = MakeJpgBytes(MagickColors.Cyan, 20, 20);
        byte[] dataBoxes =
        [
            .. MovieBoxes.Box("data", MovieBoxes.U32(14), new byte[4], first),
            .. MovieBoxes.Box("data", MovieBoxes.U32(13), new byte[4], second),
        ];
        foreach (var qt in new[] { false, true })
        {
            var path = Path.Combine(folder, $"song-{qt}.m4a");
            await File.WriteAllBytesAsync(path, MakeMinimalM4a(dataBoxes, quickTimeMeta: qt), Ct);
            var cover = await CoverEditor.ReadAsync(path, Ct);
            Assert.NotNull(cover);
            Assert.Equal(("PNG", 50, 40), (cover.Format, cover.Width, cover.Height));
            Assert.Equal(first, cover.Bytes);
        }
    }

    [Fact]
    public async Task Read_returns_null_when_no_picture_exists()
    {
        var folder = fx.NewFolder();
        var rawMp3 = Path.Combine(folder, "raw.mp3");
        await File.WriteAllBytesAsync(rawMp3, MpegFrame, Ct);
        Assert.Null(await CoverEditor.ReadAsync(rawMp3, Ct));

        var taggedMp3 = Path.Combine(folder, "tagged.mp3");
        var title = Frame(3, "TIT2", [0, .. "Song"u8]);
        await File.WriteAllBytesAsync(taggedMp3, [.. Id3Header(3, 0, title.Length), .. title, .. MpegFrame], Ct);
        Assert.Null(await CoverEditor.ReadAsync(taggedMp3, Ct));

        var flac = Path.Combine(folder, "plain.flac");
        await File.WriteAllBytesAsync(flac, [.. "fLaC"u8, 0x80, 0, 0, 2, 1, 2], Ct);
        Assert.Null(await CoverEditor.ReadAsync(flac, Ct));

        var m4a = Path.Combine(folder, "plain.m4a");
        await File.WriteAllBytesAsync(m4a, MakeMinimalM4a(), Ct);
        Assert.Null(await CoverEditor.ReadAsync(m4a, Ct));
    }

    [Fact]
    public async Task Read_counts_compressed_or_non_jpeg_png_pictures_as_present()
    {
        var folder = fx.NewFolder();
        // Compressed ID3v2.3 APIC frame (flag 0x80).
        byte[] compressedFrame = [.. "APIC"u8, 0, 0, 0, 6, 0, 0x80, 1, 2, 3, 4, 5, 6];
        var mp3 = Path.Combine(folder, "compressed.mp3");
        await File.WriteAllBytesAsync(mp3, [.. Id3Header(3, 0, compressedFrame.Length), .. compressedFrame, .. MpegFrame], Ct);
        var mp3Cover = await CoverEditor.ReadAsync(mp3, Ct);
        Assert.NotNull(mp3Cover);
        Assert.Equal((Array.Empty<byte>(), "", 0, 0), (mp3Cover.Bytes, mp3Cover.Format, mp3Cover.Width, mp3Cover.Height));

        // Non-JPEG/PNG picture in M4A covr (e.g. WebP bytes).
        var m4a = Path.Combine(folder, "webp.m4a");
        await File.WriteAllBytesAsync(m4a, MakeMinimalM4a(MovieBoxes.Box("data", MovieBoxes.U32(0), new byte[4], "RIFF1234WEBP"u8.ToArray())), Ct);
        var m4aCover = await CoverEditor.ReadAsync(m4a, Ct);
        Assert.NotNull(m4aCover);
        Assert.Equal((Array.Empty<byte>(), "", 0, 0), (m4aCover.Bytes, m4aCover.Format, m4aCover.Width, m4aCover.Height));
    }

    [Theory]
    [InlineData("mp3")]
    [InlineData("m4a")]
    [InlineData("flac")]
    public async Task Read_refuses_damaged_files_and_unsupported_types(string extension)
    {
        var folder = fx.NewFolder();
        var broken = Path.Combine(folder, "broken." + extension);
        await File.WriteAllTextAsync(broken, "not audio", Ct);
        await Assert.ThrowsAsync<InvalidDataException>(() => CoverEditor.ReadAsync(broken, Ct));

        var truncatedFlac = Path.Combine(folder, "cut.flac");
        await File.WriteAllBytesAsync(truncatedFlac, [.. "fLaC"u8, 0x80, 0, 1, 0, 1, 2], Ct);
        await Assert.ThrowsAsync<InvalidDataException>(() => CoverEditor.ReadAsync(truncatedFlac, Ct));

        await Assert.ThrowsAsync<ConversionRefusedException>(() => CoverEditor.ReadAsync(Path.Combine(folder, "song.ogg"), Ct));
    }

    private sealed class FixedAllocator(string path) : IOutputAllocator
    {
        public string? Allocate(string extension, string? suffix = null) => path;
    }

    [Fact]
    public async Task Converter_reports_unreadable_without_file_name_and_passes_refused_through()
    {
        var folder = fx.NewFolder();
        var broken = Path.Combine(folder, "song.mp3");
        await File.WriteAllTextAsync(broken, "not audio", Ct);
        var converter = new CoverEditorConverter();
        var preset = Filee.Core.Presets.CoverArtTool.ConversionOf(
            Filee.Core.Presets.BuiltInData.CoverArtPresets()[0], new Filee.Core.Presets.CoverEdit(), replaceOriginal: false);
        var step = new ConversionStep(broken, "mp3", "mp3", preset,
            new FixedAllocator(Path.Combine(folder, "out.mp3")), folder);

        var ex = await Assert.ThrowsAsync<ConversionRefusedException>(() => converter.ConvertAsync(step, null, Ct));
        Assert.Equal("error.cover_audio_unreadable", ex.ErrorKey);
        Assert.DoesNotContain("song.mp3", ex.Detail ?? "");

        var ogg = Path.Combine(folder, "song.ogg");
        await File.WriteAllTextAsync(ogg, "not audio", Ct);
        var oggStep = new ConversionStep(ogg, "ogg", "ogg", preset,
            new FixedAllocator(Path.Combine(folder, "out.ogg")), folder);
        var refused = await Assert.ThrowsAsync<ConversionRefusedException>(() => converter.ConvertAsync(oggStep, null, Ct));
        Assert.Equal("error.unsupported_source", refused.ErrorKey);
    }

    [Fact]
    public async Task An_animation_gives_its_first_frame()
    {
        var path = Path.Combine(fx.NewFolder(), "moving.gif");
        using (var frames = new MagickImageCollection { new MagickImage(MagickColors.Red, 50, 40), new MagickImage(MagickColors.Blue, 50, 40) })
            await frames.WriteAsync(path, MagickFormat.Gif, Ct);
        AssertColour(await CoverEditor.PrepareAsync(path, Ct), MagickColors.Red);
    }

    [Fact]
    public async Task What_is_not_a_picture_is_refused()
    {
        var folder = fx.NewFolder();
        var text = Path.Combine(folder, "bad.png");
        await File.WriteAllTextAsync(text, "bad", Ct);
        await Assert.ThrowsAsync<InvalidDataException>(() => CoverEditor.PrepareAsync(text, Ct));
        var svg = Path.Combine(folder, "a.png");
        await File.WriteAllTextAsync(svg, "<?xml version=\"1.0\"?><svg xmlns=\"http://www.w3.org/2000/svg\" width=\"9\" height=\"9\"/>", Ct);
        await Assert.ThrowsAsync<ConversionRefusedException>(() => CoverEditor.PrepareAsync(svg, Ct));
    }

    private static void AssertColour(PreparedCover cover, MagickColor expected)
    {
        using var image = new MagickImage(cover.Bytes);
        using var pixels = image.GetPixels();
        Assert.True(pixels.GetPixel(5, 5).ToColor()!.FuzzyEquals(expected, new Percentage(3)));
    }

    // ───────── Samples ─────────

    private static byte[] Frame(byte version, string id, byte[] body) =>
        [.. Encoding.ASCII.GetBytes(id), 0, 0, .. version == 4 ? [(byte)(body.Length >> 7), (byte)(body.Length & 0x7F)] : (byte[])[(byte)(body.Length >> 8), (byte)body.Length], 0, 0, .. body];

    /// <summary>Two seconds of sound with a title, two artists, lyrics, a tag of its own and two chapters.</summary>
    private static async Task<string> MakeSongAsync(string folder, string extension, bool headerFirst)
    {
        var meta = Path.Combine(folder, "meta.txt");
        await File.WriteAllTextAsync(meta, ";FFMETADATA1\ntitle=Günaydın\nartist=One\\;Two\nlyrics=la la\\\nla\nMOOD=calm\n"
            + "[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=1000\ntitle=First half\n[CHAPTER]\nTIMEBASE=1/1000\nSTART=1000\nEND=2000\ntitle=Second half\n", Ct);
        var path = Path.Combine(folder, "source." + extension);
        await RunAsync(["-f", "lavfi", "-i", "sine=frequency=440:duration=2", "-i", meta, "-map_metadata", "1", "-map_chapters", "1",
            .. headerFirst ? ["-movflags", "+faststart"] : Array.Empty<string>(), path]);
        if (extension == "m4a" && !headerFirst)
        {
            // The gap information of iTunes, which FFmpeg leaves out: the header lies behind the sound, so nothing moves.
            var gap = MovieBoxes.Box("----", MovieBoxes.FullBox("mean", 0, 0, "com.apple.iTunes"u8.ToArray()),
                MovieBoxes.FullBox("name", 0, 0, "iTunSMPB"u8.ToArray()), MovieBoxes.Box("data", MovieBoxes.U32(1), new byte[4], " 00000000 00000840"u8.ToArray()));
            var bytes = await File.ReadAllBytesAsync(path, Ct);
            var end = 0;
            foreach (var box in new[] { "moov", "udta", "meta", "ilst" })
            {
                var at = bytes.AsSpan().LastIndexOf(Encoding.ASCII.GetBytes(box)) - 4;
                var size = (bytes[at + 2] << 8 | bytes[at + 3]) + gap.Length;
                (bytes[at + 2], bytes[at + 3]) = ((byte)(size >> 8), (byte)size);
                end = at + size - gap.Length;
            }
            await File.WriteAllBytesAsync(path, [.. bytes.AsSpan(0, end), .. gap, .. bytes.AsSpan(end)], Ct);
        }
        return path;
    }

    /// <summary>Everything FFmpeg reads besides the picture and the positions in the file, for a comparison.</summary>
    private static async Task<string> DescribeAsync(string path)
    {
        var result = await ProcessRunner.RunAsync(Tools!.Value.Ffprobe,
            ["-v", "error", "-show_chapters", "-show_entries", "format=duration:format_tags:stream=codec_name,duration,nb_frames:stream_tags", "-select_streams", "a",
                "-of", "json", path], TimeSpan.FromMinutes(1), Ct);
        Assert.Equal(0, result.ExitCode);
        var packets = await ProcessRunner.RunAsync(Tools.Value.Ffprobe,
            ["-v", "error", "-select_streams", "a", "-show_entries", "packet=pts,duration,size", "-of", "csv", path], TimeSpan.FromMinutes(1), Ct);
        return result.StandardOutput + packets.StandardOutput;
    }

    private static async Task<string> SoundAsync(string path)
    {
        var result = await ProcessRunner.RunAsync(Tools!.Value.Ffmpeg,
            ["-v", "error", "-i", path, "-map", "0:a:0", "-c", "copy", "-f", "streamhash", "-"], TimeSpan.FromMinutes(1), Ct);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("", result.StandardError);
        return result.StandardOutput.Trim();
    }

    private static async Task<List<byte[]>> PicturesAsync(string path)
    {
        var folder = Directory.CreateDirectory(path + "-pictures").FullName;
        var list = await ProcessRunner.RunAsync(Tools!.Value.Ffprobe,
            ["-v", "error", "-select_streams", "v", "-show_entries", "stream=index", "-of", "csv=p=0", path], TimeSpan.FromMinutes(1), Ct);
        var pictures = new List<byte[]>();
        foreach (var index in list.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var file = Path.Combine(folder, index);
            await RunAsync(["-i", path, "-map", "0:" + index, "-c", "copy", "-f", "image2pipe", file]);
            pictures.Add(await File.ReadAllBytesAsync(file, Ct));
        }
        return pictures;
    }

    private static async Task RunAsync(IReadOnlyList<string> args)
    {
        var result = await ProcessRunner.RunAsync(Tools!.Value.Ffmpeg, ["-hide_banner", "-nostdin", "-v", "error", "-y", .. args], TimeSpan.FromMinutes(1), Ct);
        Assert.True(result.ExitCode == 0, result.StandardError);
    }
}
