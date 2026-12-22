// What a file holds after its picture's end: another picture, a video (a Motion Photo), a Samsung trailer, or data
// nobody but its maker knows. It is looked at, never read through, so a long video costs nothing.

namespace Filee.Engines.Metadata;

internal static class Trailer
{
    private const int LookedAt = 64 * 1024;

    /// <summary>
    /// Says in <paramref name="plan"/> what follows the picture that ends at <paramref name="end"/>; where a JPEG
    /// starts there, or null.
    /// </summary>
    public static long? Look(CleanPlan plan, long end)
    {
        var length = plan.File.Length - end;
        if (length <= 0)
            return null;
        var start = new byte[Math.Min(LookedAt, length)];
        plan.Fill(end, start);
        var data = start.AsSpan();
        var first = data.IndexOfAnyExcept((byte)0);
        Span<byte> last = stackalloc byte[4];
        // Samsung's trailer is found from the file's end.
        if (plan.File.TryRead(plan.File.Length - 4, last) && last.SequenceEqual("SEFT"u8))
            plan.HoldsMore = true;
        if (first < 0)
        {
            // Padding, as far as looked.
            plan.HoldsUnseen |= length > start.Length;
            return null;
        }
        if (JpegClean.Is(data[first..]))
        {
            plan.HoldsMore = true;
            return end + first;
        }
        if (IsPicture(data[first..]) || data.Length >= 8 && data[4..].StartsWith("ftyp"u8))
            plan.HoldsMore = true;
        else if (!plan.HoldsMore)
            plan.HoldsUnseen = true;
        return null;
    }

    private static bool IsPicture(ReadOnlySpan<byte> data) => data[..Math.Min(data.Length, 8)].SequenceEqual(PngClean.Signature) || data.StartsWith("GIF8"u8) || data.StartsWith("RIFF"u8);
}

/// <summary>An ICC profile (ICC.1), told from other data in its place.</summary>
internal static class ColourProfile
{
    private const int HeaderLength = 128, SignatureAt = 36;

    /// <summary>What a profile starts with, for <see cref="Is(ReadOnlySpan{byte})"/>.</summary>
    public const int Looked = HeaderLength;

    public static bool Is(ReadOnlySpan<byte> start) => start.Length >= HeaderLength && start[SignatureAt..].StartsWith("acsp"u8);

    public static bool Is(CleanPlan plan, long offset, long length)
    {
        if (length < HeaderLength)
            return false;
        Span<byte> start = stackalloc byte[HeaderLength];
        plan.Fill(offset, start);
        return Is(start);
    }
}
