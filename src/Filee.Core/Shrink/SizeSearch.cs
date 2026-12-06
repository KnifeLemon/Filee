// "Shrink": finds the settings that save a file just under a size, by binary search on the encoder's knobs. Quality
// first (a JPEG or WebP at 70 looks much like one at 90, at half the bytes), then the picture's size when quality alone
// can't get there. It aims for the window between Floor and 100 % of the target, never over it, and stops after
// MaxEncodes tries. When even the lowest quality at the smallest size is over, it gives back the smallest result it
// made and says so, rather than nothing. The encoder is a delegate, so the search knows nothing of pictures or PDFs
// and is tested with arithmetic.

namespace Filee.Core.Shrink;

/// <summary>One try: the settings and the bytes they gave.</summary>
/// <param name="Quality">Encoder quality, 1–100.</param>
/// <param name="Scale">The part of the pixels (or resolution) kept on each side, 0–1.</param>
public readonly record struct SizeAttempt(int Quality, double Scale, long Bytes);

public sealed record SizeSearchOptions
{
    /// <summary>Bytes the result must not go over.</summary>
    public required long Target { get; init; }

    /// <summary>The search stops once a result is at least this part of <see cref="Target"/>.</summary>
    public double Floor { get; init; } = 0.90;

    /// <summary>The most encodes in all: two probes and about eight steps of the search.</summary>
    public int MaxEncodes { get; init; } = 10;

    /// <summary>The quality tried first; a file that fits at it isn't made worse.</summary>
    public int MaxQuality { get; init; } = 92;

    /// <summary>Below this quality a picture is ruined; the search never goes under it.</summary>
    public int MinQuality { get; init; } = 20;

    /// <summary>The quality a picture is made smaller at, when quality alone isn't enough.</summary>
    public int ResizeQuality { get; init; } = 75;

    /// <summary>The smallest <see cref="SizeAttempt.Scale"/> tried (a long edge of 640 px, a resolution of 72 dpi …).</summary>
    public double MinScale { get; init; } = 0.25;

    /// <summary>False for a lossless format (PNG): only the size is searched.</summary>
    public bool QualityMatters { get; init; } = true;
}

/// <summary>What the search found.</summary>
/// <param name="Best">The result to keep: the largest under the target, else the smallest made.</param>
/// <param name="Fits">Whether <see cref="Best"/> is at most the target.</param>
public sealed record SizeSearchResult(SizeAttempt Best, bool Fits, long Target, IReadOnlyList<SizeAttempt> Attempts)
{
    /// <summary>How full the target is: 0.95 is 95 % of it.</summary>
    public double Ratio => Target > 0 ? (double)Best.Bytes / Target : 0;

    /// <summary>Whether the search had to go to its lowest quality or smallest size (the result may look poor).</summary>
    public bool AtFloor(SizeSearchOptions options) =>
        Best.Quality <= options.MinQuality || Best.Scale <= options.MinScale + 1e-9;
}

public static class SizeSearch
{
    /// <summary>
    /// Searches <paramref name="encode"/> (quality, scale → bytes) for the best result under
    /// <paramref name="options"/>' target. <paramref name="encode"/> is called at most
    /// <see cref="SizeSearchOptions.MaxEncodes"/> times, never twice with the same settings.
    /// </summary>
    public static SizeSearchResult Run(Func<int, double, long> encode, SizeSearchOptions options, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(options.Target, 0);
        var attempts = new List<SizeAttempt>();
        var target = options.Target;
        var low = (long)Math.Ceiling(target * options.Floor);
        var minScale = Math.Clamp(options.MinScale, 0.01, 1);
        int maxQ = Math.Clamp(options.MaxQuality, 1, 100), minQ = Math.Clamp(Math.Min(options.MinQuality, maxQ), 1, 100);
        var resizeQ = options.QualityMatters ? Math.Clamp(options.ResizeQuality, minQ, maxQ) : maxQ;

        bool Budget() => attempts.Count < Math.Max(2, options.MaxEncodes);
        SizeAttempt Try(int quality, double scale)
        {
            ct.ThrowIfCancellationRequested();
            scale = Math.Round(Math.Clamp(scale, minScale, 1), 4);
            if (attempts.FirstOrDefault(a => a.Quality == quality && a.Scale == scale) is { Bytes: > 0 } seen)
                return seen;
            var made = new SizeAttempt(quality, scale, encode(quality, scale));
            attempts.Add(made);
            return made;
        }
        bool Good(SizeAttempt a) => a.Bytes <= target && a.Bytes >= low;

        // 1. As good as it gets: done when it fits already.
        var first = Try(maxQ, 1);
        if (first.Bytes <= target)
            return Result();

        // 2. Quality alone, at full size.
        if (options.QualityMatters && Budget())
        {
            var worst = Try(minQ, 1);
            if (worst.Bytes <= target)
            {
                BisectQuality(minQ, maxQ, 1);
                return Result();
            }
        }

        // 3. Smaller, at ResizeQuality: is even the smallest size too large?
        if (!Budget())
            return Result();
        var smallest = Try(resizeQ, minScale);
        if (smallest.Bytes > target)
        {
            if (options.QualityMatters && resizeQ > minQ && Budget())
            {
                var floor = Try(minQ, minScale);
                if (floor.Bytes <= target)
                    BisectQuality(minQ, resizeQ, minScale);
            }
            return Result();
        }
        if (Good(smallest))
            return Result();

        // Bisect the scale between minScale (fits) and 1 (too large); first guess from the bytes going with the pixels.
        double lo = minScale, hi = 1;
        var reference = attempts.Where(a => a.Quality == resizeQ && a.Scale == 1).Select(a => a.Bytes).FirstOrDefault(first.Bytes);
        var guess = Math.Sqrt((double)target / Math.Max(1, reference)) * 0.97;
        while (Budget() && hi - lo > 0.005)
        {
            var scale = guess > lo && guess < hi ? guess : (lo + hi) / 2;
            guess = double.NaN;
            var a = Try(resizeQ, scale);
            if (Good(a))
                break;
            if (a.Bytes <= target)
                lo = a.Scale;
            else
                hi = a.Scale;
        }
        return Result();

        void BisectQuality(int fits, int tooLarge, double scale)
        {
            while (Budget() && tooLarge - fits > 1)
            {
                var mid = (fits + tooLarge) / 2;
                var a = Try(mid, scale);
                if (Good(a))
                    return;
                if (a.Bytes <= target)
                    fits = mid;
                else
                    tooLarge = mid;
            }
        }

        SizeSearchResult Result()
        {
            var fitting = attempts.Where(a => a.Bytes <= target).ToList();
            var best = fitting.Count > 0
                ? fitting.OrderByDescending(a => a.Bytes).First()
                : attempts.OrderBy(a => a.Bytes).First();
            return new SizeSearchResult(best, fitting.Count > 0, target, attempts);
        }
    }
}
