// Cover art of MP3, M4A and FLAC files (#2260): only the picture may change. The samples come from the installed FFmpeg,
// with the tags FFmpeg can't write added by hand.

using System.Text;
using Filee.Core.Conversion;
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
        AssertColour(cover, MagickColors.White);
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
