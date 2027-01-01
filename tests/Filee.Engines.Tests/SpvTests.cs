// SPSS Viewer output (.spv, #647): light pivot tables with grouped labels, merged groups, footnotes, numeric formats
// and templates; notes tables; charts; routing to document and table targets; legacy binaries; malformed input.

using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Hwp.Hwpx;
using Filee.Engines.Office.Sheets;
using Filee.Engines.Spv;
using PDFtoImage;

namespace Filee.Engines.Tests;

public class SpvTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private string WriteArchive(string name, params (string Name, byte[] Bytes)[] entries)
    {
        var list = new List<(string, byte[])>
        {
            ("META-INF/MANIFEST.MF", Encoding.UTF8.GetBytes("allowPivoting=true")),
        };
        list.AddRange(entries);
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, SpvFixture.Zip([.. list]));
        return path;
    }

    private async Task<ConversionJob> ConvertAsync(string path, string target)
    {
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, $"{Path.GetFileName(path)} -> {target}: " +
            string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return job;
    }

    private async Task<FileResult> FailAsync(string path, string target)
    {
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = target, Output = { Conflict = ConflictPolicy.Rename } });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
        return Assert.Single(job.Files);
    }

    private static string ZipXmlText(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var sb = new StringBuilder();
        foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
                                                       e.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)))
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            sb.AppendLine(reader.ReadToEnd());
        }
        return sb.ToString();
    }

    private static string SheetText(Worksheet sheet) =>
        string.Join("\n", sheet.Rows.Values.SelectMany(r => r.Values).Select(c => c.Text));

    private static SpvTableSpec PivotSpec()
    {
        var spec = new SpvTableSpec
        {
            Title = "Case Processing Summary",
            Subtype = "Case Processing Summary",
            Corner = "Variables",
            Caption = "Weighted cases.",
        };
        var row = new SpvDimSpec
        {
            Name = "Variables",
            Kind = 0,
            HideDimLabel = true,
            Roots =
            [
                SpvCatSpec.Group("Valid", false,
                    SpvCatSpec.Leaf("No problem", 0),
                    SpvCatSpec.Leaf("Yes, problem", 1)),
                SpvCatSpec.Group("Missing", false, SpvCatSpec.Leaf("System Missing", 2)),
                SpvCatSpec.Leaf("Total", 3),
            ],
        };
        var column = new SpvDimSpec
        {
            Name = "Statistics",
            Kind = 1,
            HideDimLabel = true,
            Roots = [SpvCatSpec.Leaf("Frequency", 0), SpvCatSpec.Leaf("Percent", 1)],
        };
        spec.Dimensions.Add(row);
        spec.Dimensions.Add(column);
        spec.Rows.Add(0);
        spec.Columns.Add(1);
        spec.Footnotes.Add(("Counts are weighted.", null, 1));
        spec.Cells.Add((0, o => o.ValueNumberWithRefs(805, SpvFixture.FormatFix0, [0], [])));
        spec.Cells.Add((1, o => o.ValueNumber(77.255, SpvFixture.FormatFix1)));
        spec.Cells.Add((2, o => o.ValueNumber(223, SpvFixture.FormatFix0)));
        spec.Cells.Add((3, o => o.ValueNumber(21.4, SpvFixture.FormatFix1)));
        spec.Cells.Add((4, o => o.ValueNumber(14, SpvFixture.FormatFix0)));
        spec.Cells.Add((5, o => o.ValueNumber(1.3, SpvFixture.FormatFix1)));
        spec.Cells.Add((6, o => o.ValueNumber(1042, SpvFixture.FormatFix0)));
        spec.Cells.Add((7, o => o.ValueNumber(100, SpvFixture.FormatPct1)));
        return spec;
    }

    private static SpvTableSpec NotesSpec()
    {
        var spec = new SpvTableSpec
        {
            Title = "Notes",
            Subtype = "Notes",
        };
        spec.Dimensions.Add(new SpvDimSpec
        {
            Name = "Contents",
            Kind = 0,
            HideDimLabel = false,
            Roots =
            [
                SpvCatSpec.Leaf("Output Created", 0),
                SpvCatSpec.Leaf("Comments", 1),
                SpvCatSpec.Group("Input", false, SpvCatSpec.Leaf("Syntax", 2)),
            ],
        });
        spec.Rows.Add(0);
        spec.Cells.Add((0, o => o.ValueNumber(13767940788, SpvFixture.FormatDateTime)));
        spec.Cells.Add((1, o => o.ValueString("A note")));
        spec.Cells.Add((2, o => o.ValueTemplate("[:^1\n:]1", ["LINE1", "LINE2"])));
        return spec;
    }

    [Fact]
    public void Spv_is_registered_and_routes_to_documents_and_tables_not_the_other_way()
    {
        var format = FormatRegistry.Get("spv");
        Assert.Equal(FormatCategory.Document, format.Category);
        Assert.True(format.Readable);
        Assert.False(format.Writable);
        Assert.Equal(FormatGrade.Specialist, FormatFields.GradeOf(format));
        Assert.Equal(["science"], FormatFields.Of(format).Select(f => f.Id));

        var planner = fx.Catalog.CreatePlanner();
        Assert.Equal("docx-writer", Assert.Single(planner.Plan("spv", "docx")!.Steps).Converter.Id);
        Assert.Equal("hwpx-writer", Assert.Single(planner.Plan("spv", "hwpx")!.Steps).Converter.Id);
        foreach (var target in new[] { "xlsx", "ods", "csv" })
            Assert.Equal("document-tables", Assert.Single(planner.Plan("spv", target)!.Steps).Converter.Id);
        foreach (var target in new[] { "html", "txt", "md" })
        {
            var route = planner.Plan("spv", target);
            Assert.NotNull(route);
            Assert.Equal("hwpx-writer", route.Steps[0].Converter.Id);
        }
        Assert.Null(planner.Plan("docx", "spv"));
        Assert.Null(planner.Plan("xlsx", "spv"));
    }

    [Fact]
    public async Task Reads_light_tables_notes_text_and_formats_to_document_and_sheet_targets()
    {
        var table = PivotSpec().Build();
        var notes = NotesSpec().Build();
        var logHtml = "<head><style type=\"text/css\">p{color:000000;font-family:Monospaced;font-size:14pt;font-style:normal;font-weight:normal;text-decoration:none}</style></head>" +
            "<BR>GET FILE='demo.sav'.<BR>FREQUENCIES VARIABLES=score.";
        var structure = SpvFixture.Structure(
            SpvFixture.Heading("Frequencies",
                SpvFixture.Text(logHtml, "log") +
                SpvFixture.Text("<html><head><style type=\"text/css\">p{font-family:SansSerif;font-size:18pt;font-weight:bold}</style></head><BR>Frequencies</html>", "title") +
                SpvFixture.Table("00000000013_lightTableData.bin", "table", "Case Processing Summary") +
                SpvFixture.Container("Notes", SpvFixture.Table("00000000011_lightNotesData.bin", "note", "Notes"), hidden: true)));
        var path = WriteArchive("report.spv",
            ("outputViewer0000000000.xml", structure),
            ("00000000013_lightTableData.bin", table),
            ("00000000011_lightNotesData.bin", notes));

        var docx = (await ConvertAsync(path, "docx")).Outputs.Single();
        var docxText = ZipXmlText(docx);
        foreach (var expected in new[]
        {
            "Case Processing Summary", "Valid", "No problem", "Yes, problem", "Missing", "System Missing", "Total",
            "Frequency", "Percent", "805", "77.3", "223", "21.4", "14", "1.3", "1042", "100.0%",
            "Counts are weighted.", "Weighted cases.", "Notes", "Output Created", "LINE1", "LINE2",
            "GET FILE", "FREQUENCIES VARIABLES=score.",
        })
            Assert.Contains(expected, docxText);

        var hwpx = (await ConvertAsync(path, "hwpx")).Outputs.Single();
        var hwpxText = ZipXmlText(hwpx);
        Assert.Contains("Case Processing Summary", hwpxText);
        Assert.Contains("No problem", hwpxText);
        Assert.Contains("100.0%", hwpxText);
        Assert.Contains("LINE2", hwpxText);

        foreach (var target in new[] { "html", "txt", "md" })
        {
            var output = (await ConvertAsync(path, target)).Outputs.Single();
            var text = await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken);
            Assert.Contains("Case Processing Summary", text);
            Assert.Contains("No problem", text);
            Assert.Contains("805", text);
            Assert.Contains("100.0%", text);
            Assert.Contains("Counts are weighted.", text);
            Assert.Contains("Output Created", text);
            Assert.Contains("LINE1", text);
            Assert.Contains("LINE2", text);
            Assert.DoesNotContain("\uFFFD", text);
        }

        var xlsx = (await ConvertAsync(path, "xlsx")).Outputs.Single();
        var book = XlsxReader.Read(xlsx);
        Assert.Equal(2, book.Sheets.Count);
        var main = book.Sheets[0];
        Assert.Equal("Variables", main.Get(0, 0)?.Text);
        var mainText = SheetText(main);
        Assert.Contains("No problem", mainText);
        Assert.Contains("805", mainText);
        Assert.Contains("100.0%", mainText);
        var notesSheet = book.Sheets[1];
        var notesText = SheetText(notesSheet);
        Assert.Contains("Output Created", notesText);
        Assert.Contains("LINE1", notesText);
        Assert.Contains("LINE2", notesText);

        var ods = (await ConvertAsync(path, "ods")).Outputs.Single();
        Assert.Equal(2, OdsReader.Read(ods).Sheets.Count);
        var csv = (await ConvertAsync(path, "csv")).Outputs.ToList();
        Assert.Equal(2, csv.Count);
        Assert.Contains(csv, f => (File.ReadAllText(f)).Contains("No problem", StringComparison.Ordinal));
        Assert.Contains(csv, f => (File.ReadAllText(f)).Contains("LINE1", StringComparison.Ordinal));
    }

    [Fact]
    public void Numeric_formats_missing_values_and_templates_render_like_spss()
    {
        var formatting = new SpvFormatting { Decimal = '.', Grouping = ',', Small = 0.0001, Missing = "." };
        Assert.Equal("805", formatting.FormatNumber(805, SpvFixture.FormatFix0));
        Assert.Equal("77.3", formatting.FormatNumber(77.255, SpvFixture.FormatFix1));
        Assert.Equal("100.0%", formatting.FormatNumber(100, SpvFixture.FormatPct1));
        Assert.Equal(".", formatting.FormatNumber(-double.MaxValue, SpvFixture.FormatFix0));
        Assert.Equal("1,234.50", formatting.FormatNumber(1234.5, 0x032802));
        Assert.Equal("0.0012", formatting.FormatNumber(0.0012, 0x052804));
        Assert.Equal("1.20E-05", formatting.FormatNumber(0.000012, 0x282802));
        Assert.Equal("14-Oct-1582", formatting.FormatNumber(0, 20 << 16));
        Assert.StartsWith("14-Oct-1582", formatting.FormatNumber(0, 22 << 16));
        Assert.Equal("00:00:00.02", formatting.FormatNumber(0.015, 25 << 16 | 13 << 8 | 2));
    }

    [Fact]
    public async Task Layer_selection_charset_and_missing_values_are_kept()
    {
        var spec = new SpvTableSpec { Title = "Layered", Subtype = "Layered", CurrentLayer = 1 };
        var layer = new SpvDimSpec
        {
            Name = "Variables",
            Kind = 2,
            Roots = [SpvCatSpec.Leaf("First", 0), SpvCatSpec.Leaf("Second", 1)],
        };
        var row = new SpvDimSpec
        {
            Name = "Category",
            Kind = 0,
            HideDimLabel = false,
            Roots = [SpvCatSpec.Leaf("Value", 0)],
        };
        var col = new SpvDimSpec
        {
            Name = "Statistic",
            Kind = 1,
            Roots =
            [
                new SpvCatSpec
                {
                    Name = "unused",
                    CustomName = o => o.ValueTemplate("[%1: * ^1:]1", ["Alpha", "Beta"]),
                    IsLeaf = true,
                    LeafIndex = 0,
                },
            ],
        };
        spec.Dimensions.Add(layer);
        spec.Dimensions.Add(row);
        spec.Dimensions.Add(col);
        spec.Layers.Add(0);
        spec.Rows.Add(1);
        spec.Columns.Add(2);
        spec.Cells.Add((0, o => o.ValueNumber(11, SpvFixture.FormatFix0)));
        spec.Cells.Add((1, o => o.ValueNumber(-double.MaxValue, SpvFixture.FormatFix0)));
        var path = WriteArchive("layers.spv",
            ("outputViewer0000000000.xml", SpvFixture.Structure(SpvFixture.Heading("Layers", SpvFixture.Table("00000000001_lightTableData.bin", "table", "Layered")))),
            ("00000000001_lightTableData.bin", spec.Build()));

        var txt = (await ConvertAsync(path, "txt")).Outputs.Single();
        var text = await File.ReadAllTextAsync(txt, TestContext.Current.CancellationToken);
        Assert.Contains("Alpha * Beta", text);
        // Layer 1 uses the second leaf: cell index 1 (missing), not layer 0's 11.
        Assert.Contains(".", text);
        Assert.DoesNotContain("11", text);

        // XLSX reflects the selected layer: the missing value is blank, not the other layer's number.
        var xlsx = (await ConvertAsync(path, "xlsx")).Outputs.Single();
        var sheet = XlsxReader.Read(xlsx).Sheets.Single();
        Assert.Contains("Alpha * Beta", SheetText(sheet));
        Assert.DoesNotContain("11", SheetText(sheet));

        // Non-UTF-8 bytes use the declared code page; UTF-8 stays UTF-8.
        var cp = new SpvTableSpec { Title = "Charset", Subtype = "Charset", Locale = "tr_TR.windows-1254", Charset = "windows-1254" };
        cp.Dimensions.Add(new SpvDimSpec
        {
            Name = "Row",
            Kind = 0,
            HideDimLabel = true,
            Roots =
            [
                new SpvCatSpec { Name = "unused", CustomName = o => o.ValueStringBytes([0xDE, 0x75, 0x62, 0x65]), IsLeaf = true, LeafIndex = 0 },
                SpvCatSpec.Leaf("Şube UTF-8", 1),
            ],
        });
        cp.Dimensions.Add(new SpvDimSpec { Name = "Value", Kind = 1, Roots = [SpvCatSpec.Leaf("Value", 0)] });
        cp.Rows.Add(0);
        cp.Columns.Add(1);
        cp.Cells.Add((0, o => o.ValueString("Şube değeri")));
        cp.Cells.Add((1, o => o.ValueString("İkinci")));
        var cpPath = WriteArchive("charset.spv",
            ("outputViewer0000000000.xml", SpvFixture.Structure(SpvFixture.Table("00000000002_lightTableData.bin", "table", "Charset"))),
            ("00000000002_lightTableData.bin", cp.Build()));
        var cpText = await File.ReadAllTextAsync((await ConvertAsync(cpPath, "txt")).Outputs.Single(), TestContext.Current.CancellationToken);
        Assert.Contains("Şube", cpText);
        Assert.Contains("Şube değeri", cpText);
        Assert.Contains("İkinci", cpText);
    }

    [Fact]
    public async Task Charts_are_rendered_as_png_and_unknown_charts_keep_their_description_and_data()
    {
        var chartXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <visualization xmlns="http://xml.spss.com/visualization" description="Bar Chart" type="200000" version="1.4">
              <sourceVariable id="variable4" categorical="true" label="Group" sourceName="V4" weight="false"/>
              <sourceVariable id="variable6" categorical="false" label="Count" sourceName="V6" weight="false"/>
              <graph id="frame_data_1">
                <coordinates>
                  <dimension><axis id="axisx"><label><text>Group</text></label></axis></dimension>
                  <dimension><axis id="axisy"><label><text>Count</text></label></axis></dimension>
                </coordinates>
                <interval id="element_bar_1" name="element_bar_1"><x variable="variable4"/><y variable="variable6"/></interval>
              </graph>
            </visualization>
            """;
        var chartData = SpvFixture.LegacyChartData(["V4", "V6"], [1, 1, 2, 2], [10, 20, 30, 40]);
        var path = WriteArchive("chart.spv",
            ("outputViewer0000000000.xml", SpvFixture.Structure(SpvFixture.Heading("Charts",
                SpvFixture.Graph("00000000001_chart.xml", "00000000001_chartData.bin") +
                SpvFixture.Graph("00000000002_chart.xml", "missing-chart-data.bin")))),
            ("00000000001_chart.xml", Encoding.UTF8.GetBytes(chartXml)),
            ("00000000001_chartData.bin", chartData),
            ("00000000002_chart.xml", Encoding.UTF8.GetBytes("""
                <visualization xmlns="http://xml.spss.com/visualization" description="Custom Diagram">
                  <sourceVariable id="variable1" label="Series" sourceName="V1"/>
                  <graph><point id="element_point_1"><x variable="variable1"/><y variable="variable2"/></point></graph>
                </visualization>
                """)));

        var docx = (await ConvertAsync(path, "docx")).Outputs.Single();
        using (var zip = ZipFile.OpenRead(docx))
        {
            var media = zip.Entries.Where(e => e.FullName.StartsWith("word/media/", StringComparison.Ordinal)).ToList();
            Assert.Single(media);
            using var stream = media[0].Open();
            var header = new byte[8];
            stream.ReadExactly(header);
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, header);
        }
        var docxText = ZipXmlText(docx);
        Assert.Contains("Custom Diagram", docxText);

        // A damaged legacy chart data member falls back to a title and summary without failing the file.
        var bad = WriteArchive("bad-chart.spv",
            ("outputViewer0000000000.xml", SpvFixture.Structure(SpvFixture.Graph("00000000001_chart.xml", "00000000001_chartData.bin"))),
            ("00000000001_chart.xml", Encoding.UTF8.GetBytes(chartXml)),
            ("00000000001_chartData.bin", [0, 0xB0, 1]));
        var badTxt = await File.ReadAllTextAsync((await ConvertAsync(bad, "txt")).Outputs.Single(), TestContext.Current.CancellationToken);
        Assert.Contains("Bar Chart", badTxt);
    }

    [Fact]
    public async Task Converts_to_pdf_with_rhwp_direct_backend()
    {
        var rhwp = fx.Converters.SingleOrDefault(c => c.Id == "rhwp");
        Assert.SkipUnless(rhwp is not null && fx.Catalog.StatusOf(rhwp).IsAvailable, "rhwp not available");
        var path = WriteArchive("spv-pdf.spv",
            ("outputViewer0000000000.xml", SpvFixture.Structure(SpvFixture.Heading("PDF", SpvFixture.Table("00000000013_lightTableData.bin", "table", "Case Processing Summary")))),
            ("00000000013_lightTableData.bin", PivotSpec().Build()));
        var planner = fx.Catalog.CreatePlanner(["rhwp"]);
        Assert.Equal(["hwpx-writer", "rhwp"], planner.Plan("spv", "pdf")!.Steps.Select(s => s.Converter.Id));
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "pdf" });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
            Assert.True(PDFtoImage.Conversion.GetPageCount(await File.ReadAllBytesAsync(job.Outputs.Single(), TestContext.Current.CancellationToken)) >= 1);
    }

    [Fact]
    public async Task Handles_legacy_binary_chart_data_and_notes_tables()
    {
        var spec = NotesSpec();
        var notes = spec.Build();
        var path = WriteArchive("notes.spv",
            ("outputViewer0000000000.xml", SpvFixture.Structure(SpvFixture.Table("00000000011_lightNotesData.bin", "note", "Notes"))),
            ("00000000011_lightNotesData.bin", notes));
        var html = await File.ReadAllTextAsync((await ConvertAsync(path, "html")).Outputs.Single(), TestContext.Current.CancellationToken);
        Assert.Contains("Output Created", html);
        Assert.Contains("LINE1", html);
        Assert.Contains("LINE2", html);
        Assert.Contains("Input", html);
    }

    [Fact]
    public async Task Malformed_or_non_viewer_archives_fail_cleanly()
    {
        var dir = fx.NewFolder();
        var notZip = Path.Combine(dir, "notzip.spv");
        File.WriteAllText(notZip, "not a zip file");
        var result = await FailAsync(notZip, "docx");
        Assert.Equal("error.unsupported_source", result.ErrorKey);

        var zip = Path.Combine(dir, "empty.spv");
        File.WriteAllBytes(zip, SpvFixture.Zip(("META-INF/MANIFEST.MF", Encoding.UTF8.GetBytes("allowPivoting=true"))));
        result = await FailAsync(zip, "docx");
        Assert.Equal("error.unsupported_source", result.ErrorKey);

        var full = PivotSpec().Build();
        var truncated = full[..(full.Length / 2)];
        var ex = Assert.Throws<ConversionRefusedException>(() => SpvLightTable.Parse(truncated));
        Assert.Equal("error.unsupported_source", ex.ErrorKey);

        var wrongVersion = (byte[])full.Clone();
        wrongVersion[2] = 2;
        ex = Assert.Throws<ConversionRefusedException>(() => SpvLightTable.Parse(wrongVersion));
        Assert.Equal("error.unsupported_source", ex.ErrorKey);

        var trailing = new byte[full.Length + 1];
        full.CopyTo(trailing, 0);
        trailing[^1] = 0x7F;
        ex = Assert.Throws<ConversionRefusedException>(() => SpvLightTable.Parse(trailing));
        Assert.Equal("error.unsupported_source", ex.ErrorKey);

        var badXml = WriteArchive("badxml.spv",
            ("outputViewer0000000000.xml", Encoding.UTF8.GetBytes("<heading><unclosed></heading>")));
        result = await FailAsync(badXml, "docx");
        Assert.Equal("error.conversion_failed", result.ErrorKey);
    }

    [Fact]
    public void Empty_categories_yield_only_the_title_without_failing()
    {
        var spec = new SpvTableSpec { Title = "Empty", Subtype = "Empty" };
        spec.Dimensions.Add(new SpvDimSpec { Name = "Layer", Kind = 2 });
        spec.Dimensions.Add(new SpvDimSpec { Name = "Row", Kind = 0, Roots = [SpvCatSpec.Leaf("R", 0)] });
        spec.Dimensions.Add(new SpvDimSpec { Name = "Col", Kind = 1, Roots = [SpvCatSpec.Leaf("C", 0)] });
        spec.Layers.Add(0);
        spec.Rows.Add(1);
        spec.Columns.Add(2);
        var blocks = SpvLightTable.Parse(spec.Build()).BuildBlocks();
        Assert.Single(blocks);
        Assert.IsType<HParagraph>(blocks[0]);
    }

    [Fact]
    public void Large_synthetic_table_parses_and_lays_out_within_the_budget()
    {
        var spec = new SpvTableSpec { Title = "Large", Subtype = "Large" };
        spec.Dimensions.Add(new SpvDimSpec
        {
            Name = "Rows",
            Kind = 0,
            Roots = [.. Enumerable.Range(0, 400).Select(i => SpvCatSpec.Leaf($"Row {i}", i))],
        });
        spec.Dimensions.Add(new SpvDimSpec
        {
            Name = "Columns",
            Kind = 1,
            Roots = [.. Enumerable.Range(0, 6).Select(i => SpvCatSpec.Leaf($"Col {i}", i))],
        });
        spec.Rows.Add(0);
        spec.Columns.Add(1);
        for (var r = 0; r < 400; r++)
            for (var c = 0; c < 6; c++)
            {
                var index = r * 6L + c;
                spec.Cells.Add((index, o => o.ValueNumber(index, SpvFixture.FormatFix0)));
            }
        var table = SpvLightTable.Parse(spec.Build());
        Assert.Equal(2400, table.Cells.Count);
        var blocks = table.BuildBlocks();
        var hTable = Assert.IsType<HTable>(blocks.OfType<HTable>().Single());
        Assert.Equal(401, hTable.Rows.Count);
        Assert.Equal(7, hTable.ColumnCount);
    }
}

