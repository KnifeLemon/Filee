// Content check for extensions shared by embroidery designs and other file types.

namespace Filee.Core.Formats;

/// <summary>
/// Recognises our embroidery files under extensions that other formats also use, so they reach the embroidery
/// readers instead of a picture or audio engine. Pure header inspection; never opens or decodes stitches.
/// </summary>
internal static class EmbroiderySniff
{
    public static bool IsEmbroidery(byte[] head, long length, string extension) => extension.ToLowerInvariant() switch
    {
        "dat" => Barudan(head, length),
        "jpx" => Jpx(head),
        "pcd" => Pcd(head),
        "spx" => Spx(head, length),
        "tap" => Tap(head, length),
        _ => false,
    };

    private static uint U32LE(byte[] data, int offset) =>
        (uint)(data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24);

    // Barudan DAT: every third byte is a control record with bit 7 set and a low command of 0..7.
    private static bool Barudan(byte[] head, long length)
    {
        if (length < 12 || length % 3 != 0 || (head[0] & 0x80) == 0)
            return false;
        var checkedRecords = 0;
        for (var pos = 0; pos + 2 < head.Length && checkedRecords < 64; pos += 3)
        {
            if ((head[pos] & 0x80) == 0 || (head[pos] & 0x1f) > 0x07)
                return false;
            checkedRecords++;
        }
        return checkedRecords >= 4;
    }

    // JPX: U32LE stitch offset at 0, palette count at 0x20, palette indices at 0x3C, zeros between.
    private static bool Jpx(byte[] head)
    {
        if (head.Length < 0x48)
            return false;
        var stitchStart = U32LE(head, 0);
        var colors = U32LE(head, 0x20);
        if (stitchStart != 0x3c + colors * 4 || stitchStart > head.Length || colors is < 1 or > 256)
            return false;
        for (var i = 4; i < 0x3c; i++)
            if (i is < 0x20 or (>= 0x24 and < 0x3c)) { if (head[i] != 0) return false; }
        return true;
    }

    // Pfaff PCD: 0x32 0x?? 0x10 0x00 header, shared by our files and machine exports.
    private static bool Pcd(byte[] head) =>
        head.Length >= 0x100 && head[0] == 0x32 && head[2] == 0x10 && head[3] == 0x00;

    // Singer SPX: 0x11E zero-filled header followed by 9-byte records.
    private static bool Spx(byte[] head, long length)
    {
        if (length <= 0x11e + 9 || (length - 0x11e) % 9 != 0 || head.Length < 0x11e + 9)
            return false;
        for (var i = 0; i < 0x11e; i++)
            if (head[i] != 0)
                return false;
        return true;
    }

    // Happy TAP: raw DST stitch records (optionally after a short zero header).
    private static bool Tap(byte[] head, long length)
    {
        if (length < 12 || length % 3 != 0)
            return false;
        var start = 0;
        while (start + 2 < head.Length && start < 9 && head[start] == 0 && head[start + 1] == 0 && head[start + 2] == 0)
            start += 3;
        var checkedRecords = 0;
        for (var pos = start; pos + 2 < head.Length && checkedRecords < 64; pos += 3)
        {
            var b2 = head[pos + 2];
            if ((b2 & 0x03) != 0x03 || (b2 & 0xf3) == 0xf3 || (b2 & 0xc3) == 0xc3 || (b2 & 0x43) == 0x43)
                return false;
            checkedRecords++;
        }
        return checkedRecords >= 4;
    }
}
