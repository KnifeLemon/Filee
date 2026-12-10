// Groups dropped image files into numbered frame sequences ("Frames to video", #2033): by folder, prefix and extension,
// sorted numerically by the trailing digits of the file name stem, with gaps between the first and last frame reported.

using System.Globalization;
using Filee.Core.Platform;

namespace Filee.Core.Conversion;

/// <summary>One frame belonging to a <see cref="FrameSequence"/>.</summary>
/// <param name="Path">Full or original source path as passed in.</param>
/// <param name="Number">Numeric value parsed from the trailing digits of the file name stem.</param>
/// <param name="SourceIndex">Zero-based index in the caller's input list.</param>
public sealed record FrameItem(string Path, long Number, int SourceIndex);

/// <summary>A grouped, numerically sorted image sequence that encodes into one video.</summary>
/// <param name="Folder">Normalized directory path containing the sequence's frames.</param>
/// <param name="Prefix">Raw prefix before the trailing digits (e.g. <c>"render_"</c> for <c>render_0007.png</c>).</param>
/// <param name="Extension">File extension with leading dot (e.g. <c>".png"</c>).</param>
/// <param name="OutputName">Trimmed prefix used as the output video stem, falling back to the folder name.</param>
/// <param name="Frames">Frames sorted numerically by <see cref="FrameItem.Number"/>.</param>
/// <param name="MissingCount">Number of missing integer frame numbers between the first and last frame.</param>
/// <param name="FirstMissing">Up to <see cref="FrameSequences.MaxListedMissing"/> first missing frame numbers.</param>
public sealed record FrameSequence(
    string Folder,
    string Prefix,
    string Extension,
    string OutputName,
    IReadOnlyList<FrameItem> Frames,
    long MissingCount,
    IReadOnlyList<long> FirstMissing)
{
    /// <summary>True when one or more frame numbers are missing between the first and last frame.</summary>
    public bool HasMissingFrames => MissingCount > 0;

    /// <summary>Numbers-only detail for <c>notice.missing_frames</c> (e.g. <c>"3: 4, 5, 8"</c>).</summary>
    public string MissingDetail => FrameSequences.FormatMissing(MissingCount, FirstMissing);
}

/// <summary>A dropped file refused because it is not part of any valid frame sequence.</summary>
/// <param name="Path">Original source path as passed in.</param>
/// <param name="SourceIndex">Zero-based index in the caller's input list.</param>
/// <param name="ErrorKey">Localization key of the refusal reason.</param>
public sealed record RefusedFrame(string Path, int SourceIndex, string ErrorKey);

/// <summary>Result of grouping dropped paths into frame sequences and refused files.</summary>
public sealed record FrameSequencePlan(
    IReadOnlyList<FrameSequence> Sequences,
    IReadOnlyList<RefusedFrame> Refused);

/// <summary>Pure grouping, numeric sorting, gap detection and output naming for image sequences.</summary>
public static class FrameSequences
{
    /// <summary>Refusal key for a file whose stem does not end in a frame number.</summary>
    public const string NoNumberErrorKey = "error.frame_sequence_no_number";

    /// <summary>Refusal key for a numbered file that has no sibling frames in its sequence.</summary>
    public const string SingleFrameErrorKey = "error.frame_sequence_single";

    /// <summary>Notice key reported when a sequence has missing frame numbers between its first and last frame.</summary>
    public const string MissingFramesNoticeKey = "notice.missing_frames";

    /// <summary>Maximum number of individual missing frame numbers included in the notice detail.</summary>
    public const int MaxListedMissing = 5;

    private static readonly char[] TrailingSeparators = ['_', '-', '.', ' '];

    private sealed record SequenceKey(string Folder, string Prefix, string Extension);

    private sealed class SequenceKeyComparer : IEqualityComparer<SequenceKey>
    {
        public static readonly SequenceKeyComparer Instance = new();

        public bool Equals(SequenceKey? x, SequenceKey? y) =>
            ReferenceEquals(x, y) || x is not null && y is not null
            && FileSystemPaths.Comparer.Equals(x.Folder, y.Folder)
            && FileSystemPaths.Comparer.Equals(x.Prefix, y.Prefix)
            && StringComparer.OrdinalIgnoreCase.Equals(x.Extension, y.Extension);

        public int GetHashCode(SequenceKey obj) => HashCode.Combine(
            FileSystemPaths.Comparer.GetHashCode(obj.Folder),
            FileSystemPaths.Comparer.GetHashCode(obj.Prefix),
            StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Extension));
    }

    /// <summary>
    /// Splits <paramref name="paths"/> into numbered sequences grouped by (folder, prefix, extension).
    /// Files without a trailing digit run or groups with only one frame are returned in
    /// <see cref="FrameSequencePlan.Refused"/>.
    /// </summary>
    public static FrameSequencePlan Group(IReadOnlyList<string> paths)
    {
        var refused = new List<RefusedFrame>();
        var buckets = new Dictionary<SequenceKey, List<FrameItem>>(SequenceKeyComparer.Instance);
        var order = new List<SequenceKey>();

        for (var i = 0; i < paths.Count; i++)
        {
            var path = paths[i];
            if (!TryParse(path, out var folder, out var prefix, out var extension, out var number))
            {
                refused.Add(new RefusedFrame(path, i, NoNumberErrorKey));
                continue;
            }
            var key = new SequenceKey(folder, prefix, extension);
            if (!buckets.TryGetValue(key, out var list))
            {
                list = [];
                buckets[key] = list;
                order.Add(key);
            }
            list.Add(new FrameItem(path, number, i));
        }

        var sequences = new List<FrameSequence>();
        foreach (var key in order)
        {
            var items = buckets[key];
            if (items.Count < 2)
            {
                var alone = items[0];
                refused.Add(new RefusedFrame(alone.Path, alone.SourceIndex, SingleFrameErrorKey));
                continue;
            }
            items.Sort((a, b) =>
            {
                var cmp = a.Number.CompareTo(b.Number);
                return cmp != 0 ? cmp : FileSystemPaths.Comparer.Compare(Path.GetFileName(a.Path), Path.GetFileName(b.Path));
            });

            var (missingCount, firstMissing) = FindGaps(items);
            sequences.Add(new FrameSequence(
                key.Folder,
                key.Prefix,
                key.Extension,
                OutputNameFor(key.Prefix, key.Folder),
                items,
                missingCount,
                firstMissing));
        }

        refused.Sort((a, b) => a.SourceIndex.CompareTo(b.SourceIndex));
        return new FrameSequencePlan(sequences, refused);
    }

    /// <summary>
    /// Parses a file path into its normalized folder, prefix, extension and trailing frame number.
    /// Returns false when the file name stem does not end in ASCII digits or the number overflows <see cref="long"/>.
    /// </summary>
    public static bool TryParse(string path, out string folder, out string prefix, out string extension, out long number)
    {
        folder = "";
        prefix = "";
        extension = "";
        number = 0;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        var full = Path.GetFullPath(path);
        folder = Path.GetDirectoryName(full) ?? "";
        extension = Path.GetExtension(full);
        var stem = Path.GetFileNameWithoutExtension(full);
        if (stem.Length == 0)
            return false;

        var digitStart = stem.Length;
        while (digitStart > 0 && char.IsAsciiDigit(stem[digitStart - 1]))
            digitStart--;
        if (digitStart == stem.Length)
            return false;

        var digits = stem.AsSpan(digitStart);
        if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out number))
            return false;

        prefix = stem[..digitStart];
        return true;
    }

    /// <summary>
    /// Derives the video file stem from <paramref name="prefix"/> by trimming trailing <c>_</c>, <c>-</c>, <c>.</c> and
    /// spaces; an empty result falls back to the folder name (or <c>"sequence"</c> for a drive root).
    /// </summary>
    public static string OutputNameFor(string prefix, string folder)
    {
        var trimmed = prefix.TrimEnd(TrailingSeparators);
        if (trimmed.Length > 0)
            return trimmed;
        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        return string.IsNullOrWhiteSpace(folderName) ? "sequence" : folderName;
    }

    /// <summary>Formats missing frame count and first missing numbers as numbers-only text for notices.</summary>
    public static string FormatMissing(long missingCount, IReadOnlyList<long> firstMissing)
    {
        if (missingCount <= 0)
            return string.Empty;
        var listed = string.Join(", ", firstMissing.Select(n => n.ToString(CultureInfo.InvariantCulture)));
        var count = missingCount.ToString(CultureInfo.InvariantCulture);
        return missingCount > firstMissing.Count ? $"{count}: {listed}, …" : $"{count}: {listed}";
    }

    private static (long Count, IReadOnlyList<long> First) FindGaps(IReadOnlyList<FrameItem> sorted)
    {
        long count = 0;
        List<long>? first = null;
        for (var i = 1; i < sorted.Count; i++)
        {
            var prev = sorted[i - 1].Number;
            var next = sorted[i].Number;
            if (next <= prev + 1)
                continue;
            var gap = next - prev - 1;
            count = count > long.MaxValue - gap ? long.MaxValue : count + gap;
            first ??= [];
            for (var n = prev + 1; n < next && first.Count < MaxListedMissing; n++)
                first.Add(n);
        }
        return (count, first ?? (IReadOnlyList<long>)[]);
    }
}
