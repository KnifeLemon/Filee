// Reads PDF bookmarks (outlines) safely using the same iterative, cycle-checked, bounded traversal as Merge PDF
// (PdfMergeStructure): never PdfPig's recursive outline reader, which stack-overflows on cyclic outlines.

using System.Globalization;
using System.Text;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Pdf;

/// <summary>One bookmark read from a PDF's outline tree, with its 1-based nesting depth and 0-based target page.</summary>
internal sealed record PdfOutlineEntry(string Title, int Depth, int PageIndex);

/// <summary>Bounded reader for a PDF's bookmark tree and named destinations.</summary>
internal static class PdfOutlineReader
{
    /// <summary>Long strings are measured and looked up once (matches <see cref="PdfMergeStructure"/>).</summary>
    private const int CacheLength = 256;

    /// <summary>Maximum title length kept for navigation display.</summary>
    private const int MaxTitleLength = 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Reads the outline entries of <paramref name="pdfPath"/> whose destinations resolve to a page in the document.
    /// Returns an empty list if the PDF has no outline or cannot be opened by PDFsharp.
    /// </summary>
    public static IReadOnlyList<PdfOutlineEntry> Read(string pdfPath, CancellationToken ct, PdfMergeStructure.Limits? limits = null)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var document = PdfSharpConverter.Open(pdfPath, PdfDocumentOpenMode.Import, ct);
            return Read(document, ct, limits);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            // PdfPig may still extract text from a PDF that PDFsharp refuses: fall back to a book without bookmarks.
            return [];
        }
    }

    /// <summary>Reads the outline entries of an already-opened <paramref name="source"/> document.</summary>
    public static IReadOnlyList<PdfOutlineEntry> Read(PdfDocument source, CancellationToken ct, PdfMergeStructure.Limits? limits = null)
    {
        ct.ThrowIfCancellationRequested();
        limits ??= new PdfMergeStructure.Limits();
        if (limits.OutlineItems <= 0 || limits.OutlineDepth <= 0 || source.PageCount <= 0)
            return [];

        var catalog = source.Internals.Catalog;
        if (PdfMergeStructure.Dictionary(catalog.Elements["/Outlines"]) is not { } root ||
            PdfMergeStructure.Dictionary(root.Elements["/First"]) is not { } first)
            return [];

        var pageIndices = new Dictionary<PdfObjectID, int>(source.PageCount);
        for (var i = 0; i < source.PageCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (source.Pages[i].Reference is { } reference)
                pageIndices.TryAdd(reference.ObjectID, i);
        }

        var byteCounts = new Dictionary<string, int>(ReferenceEqualityComparer.Instance);
        var stringBytes = 0;

        int ByteCount(PdfString text)
        {
            if (text.Value.Length < CacheLength)
                return PdfMergeStructure.Count(text);
            if (!byteCounts.TryGetValue(text.Value, out var count))
            {
                count = PdfMergeStructure.Count(text);
                byteCounts.Add(text.Value, count);
            }
            return count;
        }

        bool SpendStrings(int count)
        {
            if (count > limits.StringBytes - stringBytes)
                return false;
            stringBytes += count;
            return true;
        }

        var namedPages = ReadDestinations(catalog, pageIndices, limits, ByteCount, SpendStrings, () => limits.StringBytes - stringBytes, ct);
        var lookups = new Dictionary<string, int?>(ReferenceEqualityComparer.Instance);
        var entries = new List<PdfOutlineEntry>();
        var stack = new Stack<(PdfDictionary Node, int RawDepth, int EffectiveDepth)>();
        var visited = new HashSet<(PdfObjectID Id, PdfObject? Direct)>();
        var visitedItems = 0;

        stack.Push((first, 1, 1));
        while (stack.TryPop(out var entry))
        {
            ct.ThrowIfCancellationRequested();
            if (visitedItems >= limits.OutlineItems)
                break;
            if (entry.RawDepth > limits.OutlineDepth)
                continue;
            if (!visited.Add(PdfMergeStructure.Identity(entry.Node)))
                continue;
            visitedItems++;

            if (PdfMergeStructure.Dictionary(entry.Node.Elements["/Next"]) is { } next)
                stack.Push((next, entry.RawDepth, entry.EffectiveDepth));

            var title = PdfMergeStructure.Text(entry.Node.Elements["/Title"]);
            if (title is null || !SpendStrings(ByteCount(title)))
                continue;

            var page = ResolvePageIndex(entry.Node.Elements["/Dest"], pageIndices, namedPages, limits.StringBytes, ByteCount, lookups);
            if (page is null &&
                PdfMergeStructure.Dictionary(entry.Node.Elements["/A"]) is { } action &&
                PdfMergeStructure.Name(action.Elements["/S"]) == "/GoTo")
            {
                page = ResolvePageIndex(action.Elements["/D"], pageIndices, namedPages, limits.StringBytes, ByteCount, lookups);
            }

            var emitted = false;
            if (page is { } pageIndex)
            {
                var cleaned = CleanTitle(title);
                if (cleaned.Length > 0)
                {
                    entries.Add(new PdfOutlineEntry(cleaned, entry.EffectiveDepth, pageIndex));
                    emitted = true;
                }
            }

            // Descend even when a grouping header has no destination of its own: its children take its level instead
            // of falsely nesting under the previous sibling. RawDepth still enforces limits.OutlineDepth.
            if (entry.RawDepth < limits.OutlineDepth &&
                PdfMergeStructure.Dictionary(entry.Node.Elements["/First"]) is { } child)
            {
                stack.Push((child, entry.RawDepth + 1, emitted ? entry.EffectiveDepth + 1 : entry.EffectiveDepth));
            }
        }

        return entries;
    }

    private static Dictionary<(bool Legacy, string Bytes), int> ReadDestinations(
        PdfDictionary catalog,
        Dictionary<PdfObjectID, int> pageIndices,
        PdfMergeStructure.Limits limits,
        Func<PdfString, int> byteCount,
        Func<int, bool> spendStrings,
        Func<int> remainingBytes,
        CancellationToken ct)
    {
        var names = new Dictionary<(bool, string), int>();
        var count = 0;

        bool Register(bool legacy, Func<string> keyOf, PdfItem? item)
        {
            if (count >= limits.NamedDestinations)
                return false;
            if (PdfMergeStructure.Dictionary(item) is { } dictionary)
                item = dictionary.Elements["/D"];
            if (ExplicitPageIndex(item, pageIndices) is not { } pageIndex)
                return false;
            var key = keyOf();
            if (names.ContainsKey((legacy, key)))
                return true;
            if (!spendStrings(key.Length))
                return true;
            names.Add((legacy, key), pageIndex);
            count++;
            return true;
        }

        if (PdfMergeStructure.Dictionary(catalog.Elements["/Names"]) is { } catalogNames &&
            PdfMergeStructure.Dictionary(catalogNames.Elements["/Dests"]) is { } tree)
        {
            var seenKeys = new HashSet<string>(ReferenceEqualityComparer.Instance);
            PdfMergeStructure.WalkTree(tree, "/Names", limits.NameTreeDepth, limits.NameTreeNodes, pairs =>
            {
                for (var i = 0; i + 1 < pairs.Elements.Count; i += 2)
                {
                    ct.ThrowIfCancellationRequested();
                    if (count >= limits.NamedDestinations)
                        return;
                    if (PdfMergeStructure.Text(pairs.Elements[i]) is { } key &&
                        byteCount(key) <= remainingBytes() &&
                        (key.Value.Length < CacheLength || !seenKeys.Contains(key.Value)) &&
                        Register(false, () => PdfMergeStructure.Bytes(key), pairs.Elements[i + 1]) &&
                        key.Value.Length >= CacheLength)
                    {
                        seenKeys.Add(key.Value);
                    }
                }
            }, ct);
        }

        if (PdfMergeStructure.Dictionary(catalog.Elements["/Dests"]) is { } old)
        {
            foreach (var key in old.Elements.Keys)
            {
                ct.ThrowIfCancellationRequested();
                if (count >= limits.NamedDestinations)
                    break;
                if (key.Length > 0 && key.Length - 1 <= remainingBytes())
                    Register(true, () => key[1..], old.Elements[key]);
            }
        }

        return names;
    }

    private static int? ResolvePageIndex(
        PdfItem? item,
        Dictionary<PdfObjectID, int> pageIndices,
        Dictionary<(bool Legacy, string Bytes), int> names,
        int maxStringBytes,
        Func<PdfString, int> byteCount,
        Dictionary<string, int?> lookups)
    {
        item = PdfMergeStructure.Value(item);
        if (item is PdfArray)
            return ExplicitPageIndex(item, pageIndices);
        if (item is PdfString textKey && byteCount(textKey) > maxStringBytes)
            return null;
        if (item is PdfName nameKey && nameKey.Value.Length - 1 > maxStringBytes)
            return null;
        var value = item switch
        {
            PdfName name => name.Value,
            PdfString text => text.Value,
            _ => null,
        };
        if (value is null)
            return null;
        if (value.Length < CacheLength || !lookups.TryGetValue(value, out var resolved))
        {
            var key = item is PdfString text ? (false, PdfMergeStructure.Bytes(text)) : (true, value.Length > 0 ? value[1..] : "");
            resolved = names.TryGetValue(key, out var found) ? found : null;
            if (value.Length >= CacheLength)
                lookups.Add(value, resolved);
        }
        return resolved;
    }

    private static int? ExplicitPageIndex(PdfItem? item, Dictionary<PdfObjectID, int> pageIndices)
    {
        var source = PdfMergeStructure.Array(item);
        if (source is null || source.Elements.Count < 2 || source.Elements[0] is not PdfReference reference ||
            !pageIndices.TryGetValue(reference.ObjectID, out var pageIndex))
            return null;
        var kind = PdfMergeStructure.Name(source.Elements[1]);
        var length = PdfMergeStructure.DestinationLength(kind);
        if (length < 0 || source.Elements.Count > length || (kind == "/FitR" && source.Elements.Count != length))
            return null;
        return pageIndex;
    }

    /// <summary>
    /// Decodes a PDF text string (UTF-16BE, PDF 2.0 UTF-8 with BOM, or PDFDocEncoding), strips language escapes and
    /// lone surrogates, collapses control characters and whitespace, and caps display length.
    /// </summary>
    internal static string CleanTitle(PdfString text)
    {
        string decoded;
        if (text.Encoding == PdfStringEncoding.Unicode)
        {
            var visible = new StringBuilder(text.Value.Length);
            for (var i = 0; i < text.Value.Length; i++)
            {
                if (text.Value[i] == '\u001B' && text.Value.IndexOf('\u001B', i + 1) is var end && end >= 0)
                    i = end;
                else
                    visible.Append(text.Value[i]);
            }
            decoded = visible.ToString();
        }
        else if (text.Value.Length >= 3 && text.Value.StartsWith("\u00EF\u00BB\u00BF", StringComparison.Ordinal) &&
                 text.Value.All(c => c <= 255))
        {
            try
            {
                decoded = StrictUtf8.GetString(Encoding.Latin1.GetBytes(text.Value)[3..]);
            }
            catch (DecoderFallbackException)
            {
                decoded = PdfMergeStructure.DocText(text.Value);
            }
        }
        else
        {
            decoded = PdfMergeStructure.DocText(text.Value);
        }

        var sb = new StringBuilder(Math.Min(decoded.Length, MaxTitleLength));
        var inSpace = true;
        for (var i = 0; i < decoded.Length; i++)
        {
            var c = decoded[i];
            if (char.IsHighSurrogate(c) && i + 1 < decoded.Length && char.IsLowSurrogate(decoded[i + 1]))
            {
                if (sb.Length + 2 > MaxTitleLength)
                    break;
                sb.Append(c).Append(decoded[++i]);
                inSpace = false;
                continue;
            }
            if (char.IsSurrogate(c))
            {
                if (sb.Length >= MaxTitleLength)
                    break;
                sb.Append('\uFFFD');
                inSpace = false;
                continue;
            }
            if (char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Control)
            {
                if (!inSpace && sb.Length < MaxTitleLength)
                {
                    sb.Append(' ');
                    inSpace = true;
                }
                continue;
            }
            if (sb.Length >= MaxTitleLength)
                break;
            sb.Append(c);
            inSpace = false;
        }
        if (sb.Length > 0 && sb[^1] == ' ')
            sb.Length--;
        return sb.ToString();
    }
}
