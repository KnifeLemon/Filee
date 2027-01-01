// Turns an Apple Wallet pass into the HWPX document model: the rendered pass card as a picture, the front fields as a
// table, the back of the pass, every barcode (format, message and alt text) and the NFC payload. The HWPX and DOCX
// writers, HTML, Markdown and plain text all read this one document.

using Filee.Engines.Hwp.Hwpx;

namespace Filee.Engines.PkPass;

/// <summary>Reads a .pkpass into the document model used by the document writers.</summary>
internal static class PkPassDocument
{
    private const int CardWidthHwp = 30_000;

    /// <summary>For <see cref="DocumentReaders"/>: reads <paramref name="path"/> into an <see cref="HDocument"/>.</summary>
    public static HDocument Read(string path, string mediaFolder) => Build(PkPassReader.Read(path), mediaFolder);

    /// <summary>Builds the document of an already read pass, writing its card picture into <paramref name="mediaFolder"/>.</summary>
    public static HDocument Build(PkPassFile pass, string mediaFolder)
    {
        Directory.CreateDirectory(mediaFolder);
        var document = new HDocument { Title = pass.Description };
        var section = new HSection();
        document.Sections.Add(section);

        var title = Paragraph(pass.Description, bold: true);
        title.HeadingLevel = 1;
        section.Blocks.Add(title);
        var subtitle = string.IsNullOrWhiteSpace(pass.OrganizationName)
            ? pass.StyleName
            : $"{pass.OrganizationName} · {pass.StyleName}";
        section.Blocks.Add(Paragraph(subtitle));

        var png = PkPassRenderer.RenderDocumentPng(pass, logger: null, out var pixelWidth, out var pixelHeight);
        var cardPath = Path.Combine(mediaFolder, "pass-card.png");
        File.WriteAllBytes(cardPath, png);
        var cardHeight = pixelWidth > 0 ? (int)Math.Round((double)CardWidthHwp * pixelHeight / pixelWidth) : CardWidthHwp;
        var pictureParagraph = new HParagraph { Format = new HParaFormat(Align: HAlign.Center) };
        pictureParagraph.Inlines.Add(new HImage(cardPath) { Width = CardWidthHwp, Height = cardHeight });
        section.Blocks.Add(pictureParagraph);

        AddFieldTable(section, pass.FrontFields.ToList());
        if (pass.BackFields.Count > 0)
        {
            var heading = Paragraph("Back of pass", bold: true);
            heading.HeadingLevel = 2;
            section.Blocks.Add(heading);
            AddFieldTable(section, pass.BackFields);
        }
        if (pass.Barcodes.Count > 0)
        {
            var heading = Paragraph("Barcode", bold: true);
            heading.HeadingLevel = 2;
            section.Blocks.Add(heading);
            for (var i = 0; i < pass.Barcodes.Count; i++)
            {
                var barcode = pass.Barcodes[i];
                var prefix = pass.Barcodes.Count > 1 ? $"Barcode {i + 1}: " : "";
                section.Blocks.Add(Paragraph($"{prefix}{barcode.KindName} ({barcode.Format})"));
                if (!string.IsNullOrWhiteSpace(barcode.AltText))
                    section.Blocks.Add(Paragraph($"Alt text: {barcode.AltText}"));
                section.Blocks.Add(Paragraph($"Message: {barcode.Message}"));
            }
        }
        if (pass.Nfc is { } nfc)
        {
            var heading = Paragraph("NFC", bold: true);
            heading.HeadingLevel = 2;
            section.Blocks.Add(heading);
            section.Blocks.Add(Paragraph($"Message: {nfc.Message}"));
            if (nfc.RequiresAuthentication)
                section.Blocks.Add(Paragraph("Requires authentication"));
        }
        return document;
    }

    private static void AddFieldTable(HSection section, IReadOnlyList<PkPassField> fields)
    {
        if (fields.Count == 0)
            return;
        var table = new HTable { ColumnCount = 2, ColumnWidths = [11_000, 30_000] };
        foreach (var field in fields)
        {
            var row = new HRow();
            row.Cells.Add(Cell(Paragraph(field.Label, bold: true)));
            var valueParagraph = Paragraph("");
            if (!string.IsNullOrWhiteSpace(field.Value))
            {
                var text = new HText(field.Value, new HCharFormat());
                if (!string.IsNullOrWhiteSpace(field.Link))
                {
                    var link = new HLink(field.Link!);
                    link.Content.Add(text);
                    valueParagraph.Inlines.Add(link);
                }
                else
                    valueParagraph.Inlines.Add(text);
            }
            row.Cells.Add(Cell(valueParagraph));
            table.Rows.Add(row);
        }
        section.Blocks.Add(table);
    }

    private static HCell Cell(HParagraph paragraph)
    {
        var cell = new HCell();
        cell.Blocks.Add(paragraph);
        return cell;
    }

    private static HParagraph Paragraph(string text, bool bold = false)
    {
        var paragraph = new HParagraph();
        if (text.Length > 0)
            paragraph.Inlines.Add(new HText(text, new HCharFormat(Bold: bold ? true : null)));
        return paragraph;
    }
}
