// Lyrics in MP3 (#2077): FFmpeg's TXXX frame named "USLT" becomes the USLT frame players read; the rest of the tag and
// the audio stay as they are.

using System.Buffers.Binary;
using System.Text;
using Filee.Engines.Media;

namespace Filee.Engines.Tests;

public sealed class Id3LyricsTests
{
    private static byte[] Frame(string id, byte[] body)
    {
        var frame = new byte[10 + body.Length];
        Encoding.ASCII.GetBytes(id).CopyTo(frame, 0);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, 10);
        return frame;
    }

    private static byte[] Mp3(params byte[][] frames)
    {
        var body = frames.SelectMany(f => f).Concat(new byte[16]).ToArray(); // padding, as writers leave it
        var size = body.Length;
        byte[] header = [.. "ID3"u8, 3, 0, 0, (byte)(size >> 21 & 0x7F), (byte)(size >> 14 & 0x7F), (byte)(size >> 7 & 0x7F), (byte)(size & 0x7F)];
        return [.. header, .. body, .. Audio];
    }

    private static readonly byte[] Audio = [0xFF, 0xFB, 0x90, 0x64, 1, 2, 3, 4, 5];
    private static readonly byte[] Title = Frame("TIT2", [0, .. "Song"u8]);

    [Fact]
    public void Ffmpegs_lyrics_frame_becomes_a_uslt_frame()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, Mp3(Title, Frame("TXXX", [0, .. "USLT"u8, 0, .. "line one\nline two"u8, 0])));
            Id3Lyrics.ToUslt(path);

            var bytes = File.ReadAllBytes(path);
            byte[] uslt = [.. Frame("USLT", [0, .. "XXX"u8, 0, .. "line one\nline two"u8, 0])];
            Assert.Equal([.. "ID3"u8, 3, 0, 0, 0, 0, 0, (byte)(Title.Length + uslt.Length), .. Title, .. uslt, .. Audio], bytes);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_file_of_the_users_beside_the_output_is_left_alone()
    {
        var folder = Directory.CreateTempSubdirectory("filee-lyrics-");
        try
        {
            var path = Path.Combine(folder.FullName, "song.mp3");
            File.WriteAllBytes(path, Mp3(Title, Frame("TXXX", [0, .. "USLT"u8, 0, .. "words"u8])));
            File.WriteAllText(path + ".lyrics", "my own notes");
            Id3Lyrics.ToUslt(path);

            Assert.Equal("my own notes", File.ReadAllText(path + ".lyrics"));
            Assert.Equal(["song.mp3", "song.mp3.lyrics"], folder.GetFiles().Select(f => f.Name).Order(StringComparer.Ordinal));
            Assert.Contains("USLT", Encoding.Latin1.GetString(File.ReadAllBytes(path)), StringComparison.Ordinal);
            Assert.DoesNotContain("TXXX", Encoding.Latin1.GetString(File.ReadAllBytes(path)), StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void Utf16_lyrics_keep_their_encoding()
    {
        byte[] name = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("USLT"), 0, 0];
        byte[] text = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("노래 가사")];
        var frames = Id3Lyrics.Rewrite(Frame("TXXX", [1, .. name, .. text]));
        Assert.Equal(Frame("USLT", [1, .. "XXX"u8, 0xFF, 0xFE, 0, 0, .. text]), frames);
    }

    [Fact]
    public void Other_tags_are_left_alone()
    {
        Assert.Null(Id3Lyrics.Rewrite([.. Title, .. Frame("TXXX", [0, .. "MOOD"u8, 0, .. "calm"u8])]));

        var path = Path.GetTempFileName();
        try
        {
            // ID3v2.4 (syncsafe frame sizes) isn't what Filee asks FFmpeg for: such a file is not touched.
            var v24 = Mp3(Frame("TXXX", [0, .. "USLT"u8, 0, .. "words"u8]));
            v24[3] = 4;
            File.WriteAllBytes(path, v24);
            Id3Lyrics.ToUslt(path);
            Assert.Equal(v24, File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("UNSYNCEDLYRICS")]
    [InlineData("lyrics-eng")]
    public void Lyrics_under_another_name_are_written_as_lyrics(string key)
    {
        Assert.Equal(["-metadata", "lyrics=words", "-metadata", key + "="], MediaEncoding.LyricsArguments((key, "words")));
        Assert.Empty(MediaEncoding.LyricsArguments(("LYRICS", "words")));
        Assert.Empty(MediaEncoding.LyricsArguments(null));
    }

    [Fact]
    public void Ffprobe_names_the_lyrics_tag()
    {
        var info = MediaInfo.Parse("""{ "format": { "duration": "2", "tags": { "title": "T", "UNSYNCEDLYRICS": "words" } } }""");
        Assert.Equal(("UNSYNCEDLYRICS", "words"), info.Lyrics);
        Assert.Null(MediaInfo.Parse("""{ "format": { "tags": { "title": "T" } } }""").Lyrics);
    }

    [Theory]
    [InlineData("""{ "UNSYNCEDLYRICS": "words", "LYRICS": "[00:01.00]words" }""")]
    [InlineData("""{ "LYRICS": "[00:01.00]words", "lyrics-eng": "words" }""")]
    public void A_tag_named_lyrics_wins_over_the_other_names(string tags)
    {
        var info = MediaInfo.Parse($$"""{ "format": { "tags": {{tags}} } }""");
        Assert.Equal(("LYRICS", "[00:01.00]words"), info.Lyrics);
        Assert.Empty(MediaEncoding.LyricsArguments(info.Lyrics)); // FFmpeg carries both tags over as they are
    }
}
