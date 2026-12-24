// Stitch post-processing shared by delta-limited embroidery readers and writers.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery;

/// <summary>Trim and split-stitch helpers used by embroidery readers.</summary>
internal static class EmbroideryStitchTools
{
    public static (float[] Data, int Count) InterpolateTrims(
        float[] stitches,
        int count,
        int? maxJumps = 3,
        double? trimDistance = null,
        bool clipping = true)
    {
        var buf = new EmbroideryStitchBuffer(count);
        double x = 0, y = 0;
        var jumpCount = 0;
        var jumpStartIdx = 0;
        double jumpStartX = 0, jumpStartY = 0, jumpDx = 0, jumpDy = 0;
        var jumping = false;
        var trimmed = true;

        for (var i = 0; i < count; i++)
        {
            var idx = i * StitchStride;
            var sx = stitches[idx];
            var sy = stitches[idx + 1];
            var command = (EmbroideryCommand)stitches[idx + 2];
            var dx = sx - x;
            var dy = sy - y;
            x = sx;
            y = sy;

            // Track jump runs and reset trim state on stitches or explicit breaks.
            if (command is EmbroideryCommand.Stitch or EmbroideryCommand.SequinEject)
            {
                trimmed = false;
                jumping = false;
            }
            else if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Trim)
            {
                trimmed = true;
                jumping = false;
            }

            if (command != EmbroideryCommand.Jump)
            {
                buf.Push(sx, sy, command);
                continue;
            }

            if (!jumping)
            {
                jumpDx = 0;
                jumpDy = 0;
                jumpCount = 0;
                jumpStartIdx = buf.Count;
                jumpStartX = sx - dx;
                jumpStartY = sy - dy;
                jumping = true;
            }
            jumpCount++;
            jumpDx += dx;
            jumpDy += dy;

            // Trims land at the needle position before a long jump run.
            if (!trimmed)
            {
                var countHit = maxJumps == jumpCount;
                var distHit = trimDistance is { } limit &&
                    (Math.Abs(jumpDy) > limit || Math.Abs(jumpDx) > limit);
                if (countHit || distHit)
                {
                    var start = jumpStartIdx * StitchStride;
                    var runEnd = buf.Count * StitchStride;
                    var shifted = new float[buf.Data.Length + StitchStride];
                    Array.Copy(buf.Data, shifted, start);
                    Array.Copy(buf.Data, start, shifted, start + StitchStride, runEnd - start);
                    shifted[start] = (float)jumpStartX;
                    shifted[start + 1] = (float)jumpStartY;
                    shifted[start + 2] = (int)EmbroideryCommand.Trim;
                    buf.Data = shifted;
                    buf.Count++;
                    jumpStartIdx++;
                    trimmed = true;
                }
            }

            buf.Push(sx, sy, command);
            if (clipping && jumpDx == 0 && jumpDy == 0)
                buf.Count = jumpStartIdx;
        }
        return (buf.ToArray(), buf.Count);
    }

    public static (float[] Data, int Count) CoalesceSplitLongStitches(
        float[] stitches,
        int count,
        double maxSingleDelta)
    {
        EmbroideryStitchBuffer? buf = null;

        // Only the first mismatch between raw jumps and merged stitches allocates a new buffer.
        var penDown = false;
        double px = 0, py = 0;

        for (var i = 0; i < count; i++)
        {
            var idx = i * StitchStride;
            var x = stitches[idx];
            var y = stitches[idx + 1];
            if (!double.IsFinite(x) || !double.IsFinite(y))
                continue;
            var command = (EmbroideryCommand)stitches[idx + 2];

            if (command == EmbroideryCommand.Jump && penDown)
            {
                var j = i;
                while (j < count && (EmbroideryCommand)stitches[j * StitchStride + 2] == EmbroideryCommand.Jump)
                    j++;

                var term = j < count ? (EmbroideryCommand)stitches[j * StitchStride + 2] : (EmbroideryCommand?)null;
                if (term == EmbroideryCommand.Stitch)
                {
                    var endX = stitches[j * StitchStride];
                    var endY = stitches[j * StitchStride + 1];
                    var totDx = endX - px;
                    var totDy = endY - py;
                    if (Math.Abs(totDx) > maxSingleDelta || Math.Abs(totDy) > maxSingleDelta)
                    {
                        var lastB = (j - 1) * StitchStride;
                        var lastDx = endX - stitches[lastB];
                        var lastDy = endY - stitches[lastB + 1];
                        if ((lastDx != 0 || lastDy != 0) &&
                            IsSplitJumpRun(stitches, i, j, px, py, totDx, totDy, lastDx, lastDy, maxSingleDelta))
                        {
                            buf ??= CopyPrefix(stitches, i, count);
                            buf.Push(endX, endY, EmbroideryCommand.Stitch);
                            px = endX;
                            py = endY;
                            penDown = true;
                            i = j;
                            continue;
                        }
                    }
                }

                // Authentic travel jumps end with a zero lock stitch and stay untouched.
                for (var k = i; k < j; k++)
                {
                    var b = k * StitchStride;
                    buf?.Push(stitches[b], stitches[b + 1], (EmbroideryCommand)stitches[b + 2]);
                }
                var lastIdx = (j - 1) * StitchStride;
                px = stitches[lastIdx];
                py = stitches[lastIdx + 1];
                penDown = false;
                i = j - 1;
                continue;
            }

            buf?.Push(x, y, command);
            if (command is EmbroideryCommand.Stitch or EmbroideryCommand.SequinEject)
                penDown = true;
            else if (command is EmbroideryCommand.Jump or EmbroideryCommand.Trim or EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
                penDown = false;
            px = x;
            py = y;
        }
        return buf is null ? (stitches, count) : (buf.ToArray(), buf.Count);
    }

    private static EmbroideryStitchBuffer CopyPrefix(float[] stitches, int count, int capacity)
    {
        var buf = new EmbroideryStitchBuffer(capacity);
        for (var k = 0; k < count; k++)
        {
            var b = k * StitchStride;
            buf.Push(stitches[b], stitches[b + 1], (EmbroideryCommand)stitches[b + 2]);
        }
        return buf;
    }

    // Split long stitches move monotonically along each axis from start to end.
    private static bool SameAxisSign(double step, double total) =>
        total == 0 ? step == 0 : total > 0 ? step >= 0 : step <= 0;

    private static bool IsSplitJumpRun(
        float[] stitches,
        int runStart,
        int runEnd,
        double startX,
        double startY,
        double totDx,
        double totDy,
        double lastDx,
        double lastDy,
        double maxSingleDelta)
    {
        if (!SameAxisSign(lastDx, totDx) || !SameAxisSign(lastDy, totDy))
            return false;
        var jumpCount = runEnd - runStart;
        if (Math.Sqrt(totDx * totDx + totDy * totDy) <= jumpCount * maxSingleDelta)
            return false;

        var prevX = startX;
        var prevY = startY;
        var minX = lastDx;
        var maxX = lastDx;
        var minY = lastDy;
        var maxY = lastDy;

        for (var k = runStart; k < runEnd; k++)
        {
            var baseIdx = k * StitchStride;
            var vx = stitches[baseIdx];
            var vy = stitches[baseIdx + 1];
            var jx = vx - prevX;
            var jy = vy - prevY;
            if (jx == 0 && jy == 0)
                return false;
            if (!SameAxisSign(jx, totDx) || !SameAxisSign(jy, totDy))
                return false;

            // Evenly split steps may differ by one unit along either axis.
            minX = Math.Min(minX, jx);
            maxX = Math.Max(maxX, jx);
            minY = Math.Min(minY, jy);
            maxY = Math.Max(maxY, jy);
            if (maxX - minX > 1 || maxY - minY > 1)
                return false;
            prevX = vx;
            prevY = vy;
        }
        return true;
    }
}
