// Builds the HWPX document model from a parsed OneNote section: pages, text, lists, tables, pictures, files and ink.

using Filee.Engines.Hwp.Hwpx;

namespace Filee.Engines.OneNote;

/// <summary>Converts a parsed OneNote section into the HWPX document model used by the writers.</summary>
internal static class OneNoteDocumentBuilder
{
    public static HDocument Build(OneNoteSection section, string mediaFolder)
    {
        var document = new HDocument { Title = string.IsNullOrWhiteSpace(section.DisplayName) ? null : section.DisplayName };
        var media = new MediaWriter(mediaFolder);
        if (section.Pages.Count == 0)
        {
            document.Sections.Add(new HSection());
            return document;
        }
        foreach (var page in section.Pages)
        {
            var hPage = BuildPage(page);
            var hSection = new HSection { Page = hPage };
            var limits = new PageLimits(Math.Max(1440, hPage.Width - hPage.Left - hPage.Right),
                Math.Max(1440, hPage.Height - hPage.Top - hPage.Bottom));
            foreach (var block in page.Blocks)
                AddBlock(hSection.Blocks, block, media, limits);
            if (hSection.Blocks.Count == 0)
                hSection.Blocks.Add(new HParagraph());
            document.Sections.Add(hSection);
        }
        return document;
    }

    private readonly record struct PageLimits(int MaxWidth, int MaxHeight);

    private static HPage BuildPage(OneNotePage page)
    {
        const int HalfInch = 3600;
        var width = RawUnits(page.Width, 17f) * HalfInch;
        var height = RawUnits(page.Height, 22f) * HalfInch;
        if (width < 2 * HalfInch) width = 17 * HalfInch;
        if (height < 2 * HalfInch) height = 22 * HalfInch;
        var left = RawUnits(page.MarginLeft, 1f) * HalfInch;
        var right = RawUnits(page.MarginRight, 1f) * HalfInch;
        var top = RawUnits(page.MarginTop, 1f) * HalfInch;
        var bottom = RawUnits(page.MarginBottom, 1f) * HalfInch;
        if (left + right + 1440 >= width)
        {
            left = HalfInch;
            right = HalfInch;
        }
        if (top + bottom + 1440 >= height)
        {
            top = HalfInch;
            bottom = HalfInch;
        }
        return new HPage(width, height, left, right, top, bottom, 0, 0, 0);
    }

    private static int RawUnits(float value, float fallback) =>
        float.IsFinite(value) && value > 0 ? (int)Math.Round(value) : (int)Math.Round(fallback);

    private static void AddBlock(List<HBlock> target, OneNoteBlock block, MediaWriter media, PageLimits limits)
    {
        switch (block)
        {
            case OneNoteParagraph paragraph:
                target.Add(BuildParagraph(paragraph));
                break;
            case OneNoteTable table:
                target.Add(BuildTable(table, media, limits));
                break;
            case OneNoteImage image:
                if (BuildImageBlock(image, media, limits) is { } imageBlock)
                    target.Add(imageBlock);
                break;
            case OneNoteEmbeddedFile file:
                if (BuildEmbeddedFile(file, media, limits) is { } fileBlock)
                    target.Add(fileBlock);
                break;
            case OneNoteInk ink:
                if (BuildInkBlock(ink, media, limits) is { } inkBlock)
                    target.Add(inkBlock);
                break;
        }
    }

    private static HParagraph BuildParagraph(OneNoteParagraph source)
    {
        var format = new HParaFormat
        {
            Align = source.Align,
            Left = source.Level > 0 ? source.Level * 1800 : null,
            Before = source.SpaceBefore,
            After = source.SpaceAfter,
            LineSpacing = source.LineSpacing is { } spacing && spacing > 0
                ? new HLineSpacing(HLineSpacingKind.AtLeast, (int)Math.Round(spacing * 3600))
                : null,
        };
        var paragraph = new HParagraph { Format = format };
        if (!string.IsNullOrEmpty(source.ListMarker))
        {
            var markerFormat = source.Runs.Count > 0 ? ToFormat(source.Runs[0]) : default;
            paragraph.Inlines.Add(new HText(source.ListMarker + " ", markerFormat));
        }
        foreach (var run in source.Runs)
        {
            var charFormat = ToFormat(run);
            if (run.LineBreak)
            {
                paragraph.Inlines.Add(new HLineBreak(charFormat));
                continue;
            }
            if (string.IsNullOrEmpty(run.Text))
                continue;
            if (run.Link is { Length: > 0 } link)
            {
                var hyperlink = new HLink(link);
                hyperlink.Content.Add(new HText(run.Text, charFormat));
                paragraph.Inlines.Add(hyperlink);
            }
            else
            {
                paragraph.Inlines.Add(new HText(run.Text, charFormat));
            }
        }
        return paragraph;
    }

    private static HCharFormat ToFormat(OneNoteRun run)
    {
        return new HCharFormat(
            Bold: run.Bold,
            Italic: run.Italic,
            Underline: run.Underline,
            Strike: run.Strike,
            Superscript: run.Superscript,
            Subscript: run.Subscript,
            Size: run.FontSize is { } size && size > 0 ? size * 50 : null,
            Font: NullIfEmpty(run.Font),
            EastAsianFont: NullIfEmpty(run.Font),
            Color: NullIfEmpty(run.Color),
            Shade: NullIfEmpty(run.Highlight));
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static HTable BuildTable(OneNoteTable source, MediaWriter media, PageLimits limits)
    {
        var cols = Math.Max(1, source.ColumnCount);
        foreach (var row in source.Rows)
            cols = Math.Max(cols, row.Cells.Count);
        var table = new HTable { ColumnCount = cols, Borders = HBorders.Grid };
        if (source.ColumnWidths.Count > 0)
        {
            var widths = source.ColumnWidths.Take(cols).Select(w => (int)Math.Round(Math.Max(0.05f, w) * 3600)).ToArray();
            if (widths.Length == cols && widths.All(w => w > 0))
                table.ColumnWidths = widths;
        }
        foreach (var sourceRow in source.Rows)
        {
            var row = new HRow();
            foreach (var sourceCell in sourceRow.Cells)
            {
                var cell = new HCell { Fill = NullIfEmpty(sourceCell.Fill) };
                foreach (var block in sourceCell.Blocks)
                    AddBlock(cell.Blocks, block, media, limits);
                if (cell.Blocks.Count == 0)
                    cell.Blocks.Add(new HParagraph());
                row.Cells.Add(cell);
            }
            while (row.Cells.Count < cols)
                row.Cells.Add(new HCell { Blocks = { new HParagraph() } });
            table.Rows.Add(row);
        }
        if (table.Rows.Count == 0)
            table.Rows.Add(new HRow { Cells = { new HCell { Blocks = { new HParagraph() } } } });
        return table;
    }

    private static HParagraph? BuildImageBlock(OneNoteImage image, MediaWriter media, PageLimits limits)
    {
        if (image.Data is null || image.Data.Length == 0)
        {
            if (string.IsNullOrWhiteSpace(image.AltText))
                return null;
            return new HParagraph { Inlines = { new HText(image.AltText, default) } };
        }
        var path = media.Write(image.Data, image.Extension);
        if (path is null)
            return null;
        var width = image.Width is { } rawWidth && rawWidth > 0 ? (int)Math.Round(rawWidth * 3600) : (int?)null;
        var height = image.Height is { } rawHeight && rawHeight > 0 ? (int)Math.Round(rawHeight * 3600) : (int?)null;
        if (width is > 0 && height is > 0)
        {
            var scale = Math.Min(1.0, Math.Min(limits.MaxWidth / (double)width.Value, limits.MaxHeight / (double)height.Value));
            if (scale < 1.0)
            {
                width = Math.Max(1, (int)Math.Round(width.Value * scale));
                height = Math.Max(1, (int)Math.Round(height.Value * scale));
            }
        }
        var hImage = new HImage(path)
        {
            Width = width,
            Height = height,
        };
        if (image.Background)
            return null;
        return new HParagraph { Inlines = { hImage } };
    }

    private static HParagraph? BuildInkBlock(OneNoteInk ink, MediaWriter media, PageLimits limits)
    {
        if (OneNoteInkRenderer.Render(ink) is not { Length: > 0 } png)
            return null;
        var image = new OneNoteImage
        {
            Data = png,
            Extension = "png",
            Width = Math.Max(0.05f, ink.Width / 1270f),
            Height = Math.Max(0.05f, ink.Height / 1270f),
        };
        return BuildImageBlock(image, media, limits);
    }

    private static HParagraph? BuildEmbeddedFile(OneNoteEmbeddedFile file, MediaWriter media, PageLimits limits)
    {
        var paragraph = new HParagraph();
        if (file.IconData is { Length: > 0 } && media.Write(file.IconData, file.IconExtension) is { } iconPath)
        {
            var width = file.Width is { } rawWidth && rawWidth > 0 ? (int)Math.Round(rawWidth * 3600) : (int?)null;
            var height = file.Height is { } rawHeight && rawHeight > 0 ? (int)Math.Round(rawHeight * 3600) : (int?)null;
            if (width is > 0 && height is > 0 && (width > limits.MaxWidth || height > limits.MaxHeight))
            {
                var scale = Math.Min(limits.MaxWidth / (double)width.Value, limits.MaxHeight / (double)height.Value);
                width = Math.Max(1, (int)Math.Round(width.Value * scale));
                height = Math.Max(1, (int)Math.Round(height.Value * scale));
            }
            paragraph.Inlines.Add(new HImage(iconPath) { Width = width, Height = height });
            paragraph.Inlines.Add(new HText(" ", default));
        }
        if (!string.IsNullOrWhiteSpace(file.Name))
            paragraph.Inlines.Add(new HText(file.Name, default));
        return paragraph.Inlines.Count > 0 ? paragraph : null;
    }

    private sealed class MediaWriter(string? folder)
    {
        private int _index;

        public string? Write(byte[] data, string? extension)
        {
            if (string.IsNullOrWhiteSpace(folder))
                return null;
            Directory.CreateDirectory(folder);
            var ext = NormalizeExtension(extension, data);
            var path = Path.Combine(folder, $"onenote-{++_index}.{ext}");
            File.WriteAllBytes(path, data);
            return path;
        }

        private static string NormalizeExtension(string? extension, byte[] data)
        {
            var ext = (extension ?? "").Trim('\0', ' ', '.', '\t', '\r', '\n').ToLowerInvariant();
            if (ext is "jpg" or "jpeg" or "png" or "gif" or "bmp" or "tif" or "tiff" or "webp" or "emf" or "wmf" or "svg")
                return ext;
            if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
                return "png";
            if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
                return "jpg";
            if (data.Length >= 4 && data[0] == 'G' && data[1] == 'I' && data[2] == 'F')
                return "gif";
            if (data.Length >= 2 && data[0] == 'B' && data[1] == 'M')
                return "bmp";
            return "bin";
        }
    }
}
