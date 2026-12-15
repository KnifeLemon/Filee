// Lyrics in MP3 (#2077): FFmpeg writes a "lyrics" tag as a TXXX frame named "USLT", while players, Windows and phones
// read lyrics only from a real USLT frame. After the encode, that frame is turned into a USLT frame in the ID3v2.3 tag
// Filee asks FFmpeg for (MediaEncoding.ContainerArguments); the audio after the tag is copied as it is.

using System.Buffers.Binary;
using System.Text;

namespace Filee.Engines.Media;

internal static class Id3Lyrics
{
    /// <summary>Rewrites the tag of the MP3 at <paramref name="path"/> when it holds lyrics as a TXXX frame.</summary>
    public static void ToUslt(string path)
    {
        byte[] tag;
        using (var file = File.OpenRead(path))
        {
            var header = new byte[10];
            if (file.ReadAtLeast(header, 10, throwOnEndOfStream: false) < 10 || !IsPlainV23(header))
                return;
            tag = new byte[TagSize(header)];
            if (file.ReadAtLeast(tag, tag.Length, throwOnEndOfStream: false) < tag.Length)
                return;
        }
        if (Rewrite(tag) is not { } frames)
            return;

        // A name of its own: the output folder is the user's, and song.mp3.lyrics could be a file of theirs.
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.{Guid.NewGuid().ToString("N")[..8]}.filee-tmp");
        try
        {
            using (var source = File.OpenRead(path))
            using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                target.Write([(byte)'I', (byte)'D', (byte)'3', 3, 0, 0, .. SyncSafe(frames.Length)]);
                target.Write(frames);
                source.Position = 10 + tag.Length;
                source.CopyTo(target);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>
    /// The frames of <paramref name="tag"/> (an ID3v2.3 tag without its header) with the first lyrics TXXX frame as a
    /// USLT frame; padding is dropped. Null when there is no such frame or the frames can't be read.
    /// </summary>
    internal static byte[]? Rewrite(ReadOnlySpan<byte> tag)
    {
        var output = new MemoryStream();
        var changed = false;
        var at = 0;
        while (at + 10 <= tag.Length && tag[at] != 0)
        {
            var size = BinaryPrimitives.ReadInt32BigEndian(tag[(at + 4)..]);
            if (size < 0 || at + 10 + size > tag.Length)
                return null;
            var frame = tag.Slice(at, 10 + size);
            if (!changed && frame[..4].SequenceEqual("TXXX"u8) && Lyrics(frame[10..]) is { } uslt)
            {
                output.Write("USLT"u8);
                output.Write(BigEndian(uslt.Length));
                output.Write(frame.Slice(8, 2)); // flags
                output.Write(uslt);
                changed = true;
            }
            else
            {
                output.Write(frame);
            }
            at += 10 + size;
        }
        return changed ? output.ToArray() : null;
    }

    /// <summary>The body of a USLT frame for a TXXX frame body named "USLT" (FFmpeg's name for lyrics), else null.</summary>
    private static byte[]? Lyrics(ReadOnlySpan<byte> body)
    {
        if (body.IsEmpty || body[0] > 3)
            return null;
        var encoding = body[0];
        var wide = encoding is 1 or 2;
        // The description ends with one zero byte, or two at an even position in UTF-16.
        var end = -1;
        for (var i = 1; i + (wide ? 1 : 0) < body.Length; i += wide ? 2 : 1)
        {
            if (body[i] == 0 && (!wide || body[i + 1] == 0))
            {
                end = i;
                break;
            }
        }
        if (end < 0)
            return null;
        var description = Text(body[1..end], encoding);
        if (!description.Equals("USLT", StringComparison.OrdinalIgnoreCase))
            return null;
        var text = body[(end + (wide ? 2 : 1))..];
        // Encoding, language (unknown), an empty content description, the lyrics.
        byte[] emptyDescription = encoding switch { 1 => [0xFF, 0xFE, 0, 0], 2 => [0, 0], _ => [0] };
        return [encoding, .. "XXX"u8, .. emptyDescription, .. text];
    }

    private static string Text(ReadOnlySpan<byte> bytes, byte encoding) => encoding switch
    {
        1 when bytes is [0xFE, 0xFF, ..] => Encoding.BigEndianUnicode.GetString(bytes[2..]),
        1 when bytes is [0xFF, 0xFE, ..] => Encoding.Unicode.GetString(bytes[2..]),
        1 => Encoding.Unicode.GetString(bytes),
        2 => Encoding.BigEndianUnicode.GetString(bytes),
        3 => Encoding.UTF8.GetString(bytes),
        _ => Encoding.Latin1.GetString(bytes),
    };

    /// <summary>ID3v2.3 without unsynchronisation, an extended header or the experimental flag: the tag FFmpeg writes.</summary>
    private static bool IsPlainV23(ReadOnlySpan<byte> header) =>
        header[..3].SequenceEqual("ID3"u8) && header[3] == 3 && header[5] == 0
        && (header[6] | header[7] | header[8] | header[9]) < 0x80;

    private static int TagSize(ReadOnlySpan<byte> header) => header[6] << 21 | header[7] << 14 | header[8] << 7 | header[9];

    private static byte[] SyncSafe(int size) => [(byte)(size >> 21 & 0x7F), (byte)(size >> 14 & 0x7F), (byte)(size >> 7 & 0x7F), (byte)(size & 0x7F)];

    private static byte[] BigEndian(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return bytes;
    }
}
