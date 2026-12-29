// Content check for extensions shared by embroidery designs and other file types.

namespace Filee.Core.Formats;

/// <summary>
/// Recognises our embroidery files under extensions that other formats also use, so they reach the embroidery
/// readers instead of a picture, 3D, archive or audio engine. Pure header inspection; never opens or decodes stitches.
/// </summary>
internal static class EmbroiderySniff
{
    /// <summary>Shared extensions and the embroidery format whose header we can recognise.</summary>
    private static readonly Dictionary<string, string> Shared = new(StringComparer.OrdinalIgnoreCase)
    {
        ["100"] = "a100",
        ["101"] = "101",
        ["csd"] = "csd",
        ["dat"] = "emb-dat",
        ["e00"] = "exy",
        ["e01"] = "exy",
        ["e02"] = "exy",
        ["exp"] = "exp",
        ["f00"] = "fxy",
        ["f01"] = "fxy",
        ["f02"] = "fxy",
        ["gt"] = "gt",
        ["jpx"] = "emb-jpx",
        ["max"] = "max",
        ["mit"] = "mit",
        ["new"] = "new",
        ["pcd"] = "emb-pcd",
        ["spx"] = "emb-spx",
        ["tap"] = "emb-tap",
        ["u00"] = "u01",
        ["u01"] = "u01",
        ["u02"] = "u01",
        ["z00"] = "zxy",
        ["z01"] = "z01",
        ["z02"] = "zxy",
    };

    public static bool IsSharedExtension(string extension) => Shared.ContainsKey(extension);

    /// <summary>Embroidery format id when <paramref name="head"/> looks like a design for this extension.</summary>
    public static string? DetectId(byte[] head, long length, string extension) =>
        Shared.TryGetValue(extension, out var id) && IsEmbroidery(head, length, extension) ? id : null;

    public static bool IsEmbroidery(byte[] head, long length, string extension) => extension.ToLowerInvariant() switch
    {
        "100" => A100(head, length),
        "101" => Mitsubishi101(head, length),
        "csd" => Csd(head),
        "dat" => Barudan(head, length),
        "e00" or "e01" or "e02" => Exy(head, length),
        "exp" => Exp(head, length),
        "f00" or "f01" or "f02" => DszAfterZeroHeader(head, length, 0x100),
        "gt" => DszAfterZeroHeader(head, length, 0x200),
        "jpx" => Jpx(head),
        "max" => Max(head, length),
        "mit" => Mit(head, length),
        "new" => New(head, length),
        "pcd" => Pcd(head),
        "spx" => Spx(head, length),
        "tap" => Tap(head, length),
        "u00" or "u01" or "u02" => U01(head, length),
        "z00" or "z02" => Zxy(head, length),
        "z01" => Z01(head),
        _ => false,
    };

    private static uint U16BE(byte[] data, int offset) =>
        (uint)((data[offset] << 8) | data[offset + 1]);

    private static uint U32LE(byte[] data, int offset) =>
        (uint)(data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24);

    private static bool ZeroFilled(byte[] head, int length)
    {
        if (head.Length < length)
            return false;
        for (var i = 0; i < length; i++)
            if (head[i] != 0)
                return false;
        return true;
    }

    // Toyota A100: headerless four-byte records [0x61/0x01/0x00, 0, dx, dy].
    private static bool A100(byte[] head, long length)
    {
        if (length < 8 || length % 4 != 0 || head.Length < 8)
            return false;
        var checkedRecords = 0;
        var hasStitches = false;
        for (var pos = 0; pos + 3 < head.Length && checkedRecords < 64; pos += 4)
        {
            if (head[pos + 1] != 0 || head[pos] is not (0x00 or 0x01 or 0x61))
                return false;
            hasStitches |= head[pos] == 0x61;
            checkedRecords++;
        }
        return checkedRecords >= 4 && hasStitches;
    }

    // Mitsubishi HD: 0x83 header followed by four-byte records with a zero reserved byte.
    private static bool Mitsubishi101(byte[] head, long length)
    {
        if (length < 14 || head.Length < 14 || head[0] != 0x83 || head[1] != 0)
            return false;
        var checkedRecords = 0;
        var ended = false;
        for (var pos = 4; pos + 3 < head.Length && checkedRecords < 64; pos += 4)
        {
            var ctrl = head[pos];
            if (head[pos + 1] != 0 || ctrl is not (0x81 or 0xa1 or 0xc1 or 0xe1 or 0x82 or 0x83 or 0x84 or 0x1f))
                return false;
            checkedRecords++;
            if (ctrl == 0x1f)
            {
                if (head.Length == length)
                {
                    for (var tail = pos + 4; tail < head.Length; tail++)
                        if (head[tail] != 0)
                            return false;
                }
                ended = true;
                break;
            }
        }
        return (ended && checkedRecords >= 2) || checkedRecords >= 4;
    }

    private static readonly byte[] CsdSignature = [0x7c, 0x4b, 0xc3, 0x74, 0xe1, 0xc8, 0x53, 0xa4];

    // CSD: fixed eight-byte signature; encrypted payload is only decoded by the engine reader.
    private static bool Csd(byte[] head) =>
        head.Length >= 8 && head.AsSpan(0, 8).SequenceEqual(CsdSignature);

    // Barudan DAT: every third byte is a control record with bit 7 set and a low command of 0..0x18 (0x18 is End).
    private static bool Barudan(byte[] head, long length)
    {
        if (length < 12 || length % 3 != 0 || (head[0] & 0x80) == 0)
            return false;
        var checkedRecords = 0;
        var hasStitch = false;
        var ended = false;
        for (var pos = 0; pos + 2 < head.Length && checkedRecords < 64; pos += 3)
        {
            var ctrl = head[pos];
            var cmd = ctrl & 0x1f;
            if ((ctrl & 0x80) == 0 || cmd > 0x18)
                return false;
            if (cmd == 0x18)
            {
                if (head[pos + 1] != 0 || head[pos + 2] != 0)
                    return false;
                if (head.Length == length)
                {
                    for (var tail = pos + 3; tail < head.Length; tail++)
                        if (head[tail] != 0)
                            return false;
                }
                checkedRecords++;
                ended = true;
                break;
            }
            hasStitch |= cmd is 0x00 or 0x02 or 0x04;
            checkedRecords++;
        }
        return (ended && hasStitch && checkedRecords >= 2) || checkedRecords >= 4;
    }

    // DST-family records always set the low two bits of the third byte (stitch, jump, colour change 0xC3,
    // sequin mode 0x43, and end 0xF3).
    private static bool DstRecord(byte b2) => (b2 & 0x03) == 0x03;

    private static bool DstRecords(byte[] head, int start, int count)
    {
        if (head.Length < start + 6)
            return false;
        var checkedRecords = 0;
        for (var i = 0; i < count && start + i * 3 + 2 < head.Length; i++)
        {
            var pos = start + i * 3;
            var b2 = head[pos + 2];
            if (!DstRecord(b2))
                return false;
            checkedRecords++;
            if ((b2 & 0xf3) == 0xf3)
                return head[pos] == 0 && head[pos + 1] == 0 && checkedRecords >= 2;
        }
        return checkedRecords >= count;
    }

    // EXY / E00-E02: zero-filled 256-byte header followed by DST records.
    private static bool Exy(byte[] head, long length) =>
        length > 0x100 + 3 && ZeroFilled(head, 0x100) && DstRecords(head, 0x100, 8);

    // EXP: headerless signed two-byte pairs with 0x80-prefixed control records.
    private static bool Exp(byte[] head, long length)
    {
        if (length < 4 || length % 2 != 0)
            return false;
        var pos = 0;
        var records = 0;
        var hasControl = false;
        while (pos + 1 < head.Length && records < 64)
        {
            if (head[pos] == 0x80)
            {
                if (head[pos + 1] is not (0x01 or 0x02 or 0x04 or 0x80))
                    return false;
                hasControl = true;
                pos += 2;
                if (pos + 1 >= head.Length)
                    break;
            }
            pos += 2;
            records++;
        }
        return records >= 4 && hasControl;
    }

    // DSZ-family records: [dy, dx, ctrl] with sign bits 0x40/0x20 or needle controls 0x82-0x9B.
    private static bool DszRecord(byte ctrl)
    {
        var cmd = ctrl & 0x1f;
        return cmd is 0x00 or 0x01 ? (ctrl & 0x80) == 0 : ctrl is >= 0x82 and <= 0x9b;
    }

    // FXY / F00-F02 and GT: zero-filled header followed by DSZ records.
    private static bool DszAfterZeroHeader(byte[] head, long length, int headerSize)
    {
        if (length <= headerSize + 3 || !ZeroFilled(head, headerSize) ||
            head.Length < headerSize + 6)
            return false;
        var checkedRecords = 0;
        for (var i = 0; i < 4; i++)
        {
            var pos = headerSize + i * 3;
            if (pos + 2 >= head.Length)
                return false;
            var ctrl = head[pos + 2];
            if (ctrl == 0x90 && head[pos] == 0 && head[pos + 1] == 0 && pos + 3 < head.Length && head[pos + 3] == 0x1a)
                return checkedRecords >= 1;
            if (!DszRecord(ctrl))
                return false;
            checkedRecords++;
        }
        return true;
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

    // Pfaff MAX: 213-byte header, U32LE stitch count, then eight-byte absolute coordinate records.
    private static bool Max(byte[] head, long length)
    {
        const int headerOffset = 0xd5;
        if (head.Length < headerOffset + 36 || length < headerOffset + 12)
            return false;
        var count = U32LE(head, headerOffset);
        if (count == 0 || count > (length - headerOffset - 4) / 8)
            return false;
        for (var i = 0; i < 4; i++)
        {
            var pos = headerOffset + 4 + i * 8;
            if (head[pos + 3] != 0 || head[pos + 7] != 0)
                return false;
        }
        return true;
    }

    // MIT: two-byte records whose control bits select stitch, jump, colour change or end.
    private static bool Mit(byte[] head, long length)
    {
        if (length < 8 || length % 2 != 0 || head.Length < 8)
            return false;
        var checkedRecords = 0;
        for (var pos = 0; pos + 1 < head.Length && checkedRecords < 64; pos += 2)
        {
            var ctrl = ((head[pos] & 0x60) >> 3) | ((head[pos + 1] & 0x60) >> 5);
            if (ctrl is not (0b0000 or 0b0111 or 0b1000 or 0b1100))
                return false;
            checkedRecords++;
        }
        return checkedRecords >= 4;
    }

    // NEW: two zero bytes then three-byte records with sign bits 0x40/0x20 and low command 0..0x11.
    private static bool New(byte[] head, long length)
    {
        if (length < 5 || (length - 2) % 3 != 0 || head.Length < 5 || head[0] != 0 || head[1] != 0)
            return false;
        var checkedRecords = 0;
        var ended = false;
        for (var pos = 2; pos + 2 < head.Length && checkedRecords < 64; pos += 3)
        {
            var ctrl = head[pos + 2];
            var cmd = ctrl & 0x1f;
            if ((ctrl & ~0x77) != 0 || cmd is not (0x00 or 0x01 or 0x02 or 0x11))
                return false;
            checkedRecords++;
            if (cmd == 0x11)
            {
                ended = true;
                break;
            }
        }
        return (ended && checkedRecords >= 2) || checkedRecords >= 4;
    }

    // Pfaff PCD: 0x32 0x?? 0x10 0x00 header, 16 RGBA colour slots, U16LE count, then 9-byte padded records.
    private static bool Pcd(byte[] head) =>
        head.Length >= 4 + 16 * 4 + 2 + 9
        && head[0] == 0x32 && head[2] == 0x10 && head[3] == 0x00
        && head[70] == 0 && head[74] == 0;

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
        var hasStitch = false;
        var ended = false;
        for (var pos = start; pos + 2 < head.Length && checkedRecords < 64; pos += 3)
        {
            var b2 = head[pos + 2];
            if (!DstRecord(b2))
                return false;
            checkedRecords++;
            if ((b2 & 0xf3) == 0xf3)
            {
                if (head[pos] != 0 || head[pos + 1] != 0)
                    return false;
                ended = true;
                break;
            }
            if ((b2 & 0x83) == 0x03 && (b2 & 0x43) != 0x43)
                hasStitch = true;
        }
        return (ended && hasStitch && checkedRecords >= 2) || checkedRecords >= 4;
    }

    // Barudan U01: ASCII-padded 256-byte header followed by 0x80-prefixed three-byte records.
    private static bool U01(byte[] head, long length)
    {
        if (length < 0x100 + 6 || (length - 0x100) % 3 != 0 || head.Length < 0x100 + 6 ||
            head[0] is not (0x20 or 0x30))
            return false;
        var checkedRecords = 0;
        for (var i = 0; i < 4 && 0x100 + i * 3 + 2 < head.Length; i++)
        {
            var pos = 0x100 + i * 3;
            var ctrl = head[pos];
            var cmd = ctrl & 0x1f;
            if ((ctrl & 0x80) == 0 || cmd > 0x18)
                return false;
            checkedRecords++;
            if (cmd == 0x18)
                return head[pos + 1] == 0 && head[pos + 2] == 0 && checkedRecords >= 2;
        }
        return checkedRecords >= 4;
    }

    // Zangs ZXY: three-byte header with stitch start distance, then signed three-byte records.
    private static bool Zxy(byte[] head, long length)
    {
        if (length < 12 || head.Length < 12 || head[0] > 0x03)
            return false;
        var start = (int)(3 + U16BE(head, 1));
        if (start < 3 || start + 12 > head.Length)
            return false;
        for (var i = 0; i < 4; i++)
            if ((head[start + i * 3] & ~0x2e) != 0)
                return false;
        return true;
    }

    // ZSK TC Z01: 0xF0 header, 76-byte colour entries beginning F0 00 49 02, then stitch records.
    private static bool Z01(byte[] head)
    {
        if (head.Length < 6 || head[0] != 0xf0)
            return false;
        var table = (int)(3 + U16BE(head, 1));
        if (table < 3 || table + 76 > head.Length)
            return false;
        var entries = 0;
        var pos = table;
        while (pos + 76 <= head.Length && entries < 16 &&
               head[pos] == 0xf0 && head[pos + 1] == 0x00 && head[pos + 2] == 0x49 && head[pos + 3] == 0x02)
        {
            pos += 76;
            entries++;
        }
        if (entries == 0 || pos + 12 > head.Length)
            return false;
        for (var i = 0; i < 4; i++)
        {
            var ctrl = head[pos + i * 3];
            if (ctrl != 0x20 && (ctrl & ~0x0e) != 0)
                return false;
        }
        return true;
    }
}
