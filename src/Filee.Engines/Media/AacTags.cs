// Title, artist, album, … of a raw AAC file (#2404). ADTS has no place for them, so FFmpeg writes an ID3v2.4 tag in front
// of the sound (MediaEncoding.ContainerArguments). Windows looks for the sound in the first 2 KB only and can't open a
// file with a longer tag, so the longest tags (lyrics, a comment) go until it fits. A cover never would.

using System.Buffers.Binary;

namespace Filee.Engines.Media;

internal static class AacTags
{
    private const int HeaderSize = 10;

    /// <summary>The longest tag, header included: Windows 11 opened files with 2,040 bytes and not with 2,047.</summary>
    internal const int MaxSize = 2000;

    /// <summary>Takes the longest frames out of the tag of the AAC file at <paramref name="path"/> until Windows can open it.</summary>
    public static void Fit(string path)
    {
        byte[] tag;
        using (var file = File.OpenRead(path))
        {
            var header = new byte[HeaderSize];
            if (file.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false) < HeaderSize || !header.AsSpan(0, 3).SequenceEqual("ID3"u8))
                return;
            var size = SyncSafe(header.AsSpan(6));
            if (HeaderSize + size <= MaxSize)
                return;
            tag = new byte[size];
            file.ReadExactly(tag);
        }
        var frames = Shorten(tag, MaxSize - HeaderSize);

        // A name of its own: the output folder is the user's.
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".{Path.GetFileName(path)}.{Guid.NewGuid().ToString("N")[..8]}.filee-tmp");
        try
        {
            using (var source = File.OpenRead(path))
            using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                target.Write([(byte)'I', (byte)'D', (byte)'3', 4, 0, 0, 0, 0, (byte)(frames.Length >> 7), (byte)(frames.Length & 0x7F)]);
                target.Write(frames);
                source.Position = HeaderSize + tag.Length;
                source.CopyTo(target);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>The frames of an ID3v2.4 tag (without its header) in their order, without the longest ones and the padding.</summary>
    internal static byte[] Shorten(ReadOnlySpan<byte> tag, int max)
    {
        var frames = new List<byte[]>();
        for (var at = 0; at + HeaderSize <= tag.Length && tag[at] != 0;)
        {
            var size = HeaderSize + SyncSafe(tag[(at + 4)..]);
            if (at + size > tag.Length)
                break;
            frames.Add(tag.Slice(at, size).ToArray());
            at += size;
        }
        while (frames.Sum(f => f.Length) > max)
            frames.Remove(frames.MaxBy(f => f.Length)!);
        return [.. frames.SelectMany(f => f)];
    }

    /// <summary>A size of four bytes with seven bits each.</summary>
    private static int SyncSafe(ReadOnlySpan<byte> bytes)
    {
        var value = BinaryPrimitives.ReadInt32BigEndian(bytes);
        return (value & 0x7F) | (value >> 8 & 0x7F) << 7 | (value >> 16 & 0x7F) << 14 | (value >> 24 & 0x7F) << 21;
    }
}
