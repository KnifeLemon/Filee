// Carries PDF page-to-paragraph boundaries and outline entries across the intermediate TXT file in a multi-step
// PDF → TXT → EPUB job. Written only next to an intermediate TXT inside the job's work directory, so user TXT
// outputs are untouched and the sidecar is deleted automatically with the work directory.

using System.Text.Json;
using Filee.Core.Platform;

namespace Filee.Engines.Pdf;

/// <summary>Page paragraph offsets and bookmarks attached to an intermediate PDF → TXT file.</summary>
internal sealed record PdfPageOutlineSidecar(
    int ParagraphCount,
    IReadOnlyList<int> PageStarts,
    IReadOnlyList<PdfOutlineEntry> Outlines)
{
    public const string Suffix = ".pages.json";

    public static string PathFor(string txtPath) => txtPath + Suffix;

    /// <summary>Writes the sidecar next to <paramref name="txtPath"/> using a reflection-free JSON writer.</summary>
    public static void Write(string txtPath, int paragraphCount, IReadOnlyList<int> pageStarts, IReadOnlyList<PdfOutlineEntry> outlines)
    {
        var path = PathFor(txtPath);
        using var stream = File.Create(path);
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartObject();
        writer.WriteNumber("paragraphCount", paragraphCount);
        writer.WriteStartArray("pageStarts");
        foreach (var start in pageStarts)
            writer.WriteNumberValue(start);
        writer.WriteEndArray();
        writer.WriteStartArray("outlines");
        foreach (var entry in outlines)
        {
            writer.WriteStartObject();
            writer.WriteString("title", entry.Title);
            writer.WriteNumber("depth", entry.Depth);
            writer.WriteNumber("page", entry.PageIndex);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>
    /// Reads the sidecar next to <paramref name="txtPath"/> if <paramref name="txtPath"/> lives inside
    /// <paramref name="workDirectory"/> (an intermediate step file) and the sidecar exists and is valid.
    /// </summary>
    public static PdfPageOutlineSidecar? TryRead(string txtPath, string workDirectory)
    {
        if (!IsInsideWorkDirectory(txtPath, workDirectory))
            return null;
        var path = PathFor(txtPath);
        if (!File.Exists(path))
            return null;
        try
        {
            using var stream = File.OpenRead(path);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("paragraphCount", out var countElement) ||
                !countElement.TryGetInt32(out var paragraphCount) || paragraphCount < 0 ||
                !root.TryGetProperty("pageStarts", out var pagesElement) || pagesElement.ValueKind != JsonValueKind.Array ||
                !root.TryGetProperty("outlines", out var outlinesElement) || outlinesElement.ValueKind != JsonValueKind.Array)
                return null;

            var pageStarts = new List<int>(pagesElement.GetArrayLength());
            foreach (var item in pagesElement.EnumerateArray())
            {
                if (!item.TryGetInt32(out var start))
                    return null;
                pageStarts.Add(start);
            }

            var outlines = new List<PdfOutlineEntry>(outlinesElement.GetArrayLength());
            foreach (var item in outlinesElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("title", out var titleEl) || titleEl.ValueKind != JsonValueKind.String ||
                    !item.TryGetProperty("depth", out var depthEl) || !depthEl.TryGetInt32(out var depth) ||
                    !item.TryGetProperty("page", out var pageEl) || !pageEl.TryGetInt32(out var page))
                    continue;
                var title = titleEl.GetString() ?? "";
                if (title.Length > 0 && depth >= 1 && page >= 0)
                    outlines.Add(new PdfOutlineEntry(title, depth, page));
            }

            return outlines.Count > 0 ? new PdfPageOutlineSidecar(paragraphCount, pageStarts, outlines) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static bool IsInsideWorkDirectory(string path, string workDirectory)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(workDirectory))
            return false;
        try
        {
            var root = Path.GetFullPath(workDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(path);
            return full.StartsWith(root, FileSystemPaths.Comparison);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}
