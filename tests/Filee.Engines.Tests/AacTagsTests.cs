// Tags of raw AAC (#2404): the ID3v2.4 tag FFmpeg writes in front of the sound is cut to what Windows opens, longest
// frames first, and the sound after it stays as it is.

using System.Text;
using Filee.Engines.Media;

namespace Filee.Engines.Tests;

public sealed class AacTagsTests
{
    private static readonly byte[] Audio = [0xFF, 0xF1, 0x50, 0x80, 1, 2, 3, 4, 5];

    private static byte[] Frame(string id, string text)
    {
        byte[] body = [3, .. Encoding.UTF8.GetBytes(text)];
        return [.. Encoding.ASCII.GetBytes(id), .. SyncSafe(body.Length), 0, 0, .. body];
    }

    private static byte[] SyncSafe(int n) => [(byte)(n >> 21 & 0x7F), (byte)(n >> 14 & 0x7F), (byte)(n >> 7 & 0x7F), (byte)(n & 0x7F)];

    private static byte[] Aac(params byte[][] frames)
    {
        var body = frames.SelectMany(f => f).ToArray();
        return [.. "ID3"u8, 4, 0, 0, .. SyncSafe(body.Length), .. body, .. Audio];
    }

    [Fact]
    public void Many_long_tags_are_cut_to_what_Windows_opens()
    {
        var artist = Frame("TPE1", "Test Artist");
        var frames = new List<byte[]> { Frame("TIT2", new string('T', 1500)), artist, Frame("TXXX", "lyrics\0" + new string('L', 4000)) };
        for (var i = 0; i < 30; i++)
            frames.Add(Frame("TXXX", $"note{i}\0" + new string('n', 90)));
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, Aac([.. frames]));

            AacTags.Fit(path);

            var file = File.ReadAllBytes(path);
            var size = file[6] << 21 | file[7] << 14 | file[8] << 7 | file[9];
            Assert.InRange(10 + size, 11, AacTags.MaxSize);
            Assert.Equal(Audio, file[(10 + size)..]);
            Assert.True(file.AsSpan(10, size).IndexOf(artist) >= 0);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_short_tag_stays_as_it_is()
    {
        var path = Path.GetTempFileName();
        try
        {
            var before = Aac(Frame("TIT2", "Song"), Frame("TPE1", "Artist"));
            File.WriteAllBytes(path, before);

            AacTags.Fit(path);

            Assert.Equal(before, File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
