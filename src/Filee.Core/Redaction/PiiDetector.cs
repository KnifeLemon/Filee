// "Clean": what counts as personal or secret information in text read off a picture or a PDF. Each kind is one detector
// (IPiiDetector), pure regular expressions and light rules with no network and no engine, so each can be turned off on
// its own and tested on its own. A detector gives character ranges in the text it was handed; BoxMapper turns them into
// the parts of the picture to cover.

namespace Filee.Core.Redaction;

/// <summary>What a <see cref="PiiMatch"/> is.</summary>
public enum PiiKind
{
    Email,
    Phone,
    IpAddress,
    UserPath,
    Secret,
    CardNumber,
}

/// <summary>A range of characters a detector found, in the text it was given.</summary>
/// <param name="Start">The first character.</param>
/// <param name="Length">How many characters.</param>
/// <param name="DetectorId">The <see cref="IPiiDetector.Id"/> that found it.</param>
public readonly record struct PiiMatch(PiiKind Kind, int Start, int Length, string DetectorId)
{
    public int End => Start + Length;
}

/// <summary>Finds one kind of personal or secret information in a line of text.</summary>
public interface IPiiDetector
{
    /// <summary>Stable id, kept in settings to turn the detector off (<c>email</c>, <c>phone</c> …).</summary>
    string Id { get; }

    PiiKind Kind { get; }

    /// <summary>Every match in <paramref name="text"/>, in order. Never touches anything but the string.</summary>
    IEnumerable<PiiMatch> Find(string text);
}

/// <summary>The built-in detectors, and running several of them over the same text.</summary>
public static class PiiDetectors
{
    /// <summary>Every built-in detector, in the order the Clean settings list them.</summary>
    public static IReadOnlyList<IPiiDetector> All { get; } =
    [
        new EmailDetector(),
        new PhoneDetector(),
        new IpAddressDetector(),
        new UserPathDetector(),
        new ApiKeyDetector(),
        new HighEntropyDetector(),
        new CardNumberDetector(),
    ];

    /// <summary>The built-in detectors whose ids are not in <paramref name="disabledIds"/>.</summary>
    public static IReadOnlyList<IPiiDetector> Enabled(IEnumerable<string>? disabledIds)
    {
        var off = new HashSet<string>(disabledIds ?? [], StringComparer.OrdinalIgnoreCase);
        return [.. All.Where(d => !off.Contains(d.Id))];
    }

    /// <summary>
    /// Every match of <paramref name="detectors"/> in <paramref name="text"/>, in order, overlapping ones merged into
    /// one (keeping the kind of the first): a key inside an e-mail address is covered once.
    /// </summary>
    public static List<PiiMatch> FindAll(string text, IEnumerable<IPiiDetector> detectors)
    {
        var all = detectors.SelectMany(d => d.Find(text)).Where(m => m.Length > 0).OrderBy(m => m.Start).ThenByDescending(m => m.Length).ToList();
        var merged = new List<PiiMatch>(all.Count);
        foreach (var match in all)
        {
            if (merged.Count > 0 && match.Start < merged[^1].End)
            {
                var last = merged[^1];
                merged[^1] = last with { Length = Math.Max(last.End, match.End) - last.Start };
            }
            else
                merged.Add(match);
        }
        return merged;
    }
}
