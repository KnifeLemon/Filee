// jamovi data files (.omv, #1818): reading integer, decimal, nominal text (xdata labels) and ID text (strings.bin)
// columns into XLSX, ODS, CSV, TSV and downstream formats, omitting active Filter columns while keeping inactive
// filters and all rows, supporting legacy META-INF/MANIFEST.MF files without dataType, capping cells and text
// budgets, refusing newer archive major versions, and refusing corrupt or non-jamovi archives cleanly.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Office.Sheets;

namespace Filee.Engines.Tests;

public class OmvTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private async Task<IReadOnlyList<string>> ConvertAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return [.. job.Outputs];
    }

    private async Task<FileResult> FailAsync(string input, string target, ConflictPolicy conflict = ConflictPolicy.Rename)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target, Output = { Conflict = conflict } });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
        return Assert.Single(job.Files);
    }

    [Fact]
    public void Omv_is_read_only_and_routes_directly_to_spreadsheets_and_on_to_json()
    {
        var planner = fx.Catalog.CreatePlanner();
        foreach (var to in new[] { "xlsx", "ods", "csv", "tsv" })
        {
            var route = planner.Plan("omv", to);
            Assert.NotNull(route);
            Assert.Equal("spreadsheet", Assert.Single(route.Steps).Converter.Id);
        }
        Assert.Null(planner.Plan("csv", "omv"));
        Assert.Null(planner.Plan("xlsx", "omv"));
        var toJson = planner.Plan("omv", "json");
        Assert.NotNull(toJson);
        Assert.Equal(["spreadsheet", "data"], toJson.Steps.Select(s => s.Converter.Id));
    }

    [Fact]
    public async Task Reads_integer_decimal_text_nominal_and_text_id_columns_to_xlsx_ods_csv_and_tsv()
    {
        var dir = fx.NewFolder();
        var path = Path.Combine(dir, "experiment.omv");
        new OmvBuilder(3)
            .IntColumn("Age", [25, 10000, -4], labels: [(25, "Young")]) // Integer stays raw number, not label
            .DecimalColumn("Score", [1234.5, 0.1 + 0.2, -98765.4321])
            .TextNominalColumn("Group", [1, 2, 99], [(1, "Müller"), (2, "東京")])
            .TextIdColumn("Subject", ["ID-01", "김민지", "Müller/東京"])
            .Save(path);

        var book = OmvReader.Read(path, TestContext.Current.CancellationToken);
        var sheet = Assert.Single(book.Sheets);
        Assert.Equal("experiment", sheet.Name);

        // Header row
        Assert.Equal(["Age", "Score", "Group", "Subject"], Enumerable.Range(0, 4).Select(c => sheet.Get(0, c)?.Text));

        // Numbers are real numbers, invariant culture, no thousands separators, round-trip
        var age2 = sheet.Get(2, 0)!;
        Assert.Equal(("10000", true, 10000.0), (age2.Text, age2.IsNumber, age2.Value));
        Assert.Equal(("25", true, 25.0), (sheet.Get(1, 0)!.Text, sheet.Get(1, 0)!.IsNumber, sheet.Get(1, 0)!.Value));
        Assert.Equal(("-4", true, -4.0), (sheet.Get(3, 0)!.Text, sheet.Get(3, 0)!.IsNumber, sheet.Get(3, 0)!.Value));

        var score1 = sheet.Get(1, 1)!;
        Assert.Equal(("1234.5", true, 1234.5), (score1.Text, score1.IsNumber, score1.Value));
        var score2 = sheet.Get(2, 1)!;
        Assert.True(score2.IsNumber);
        Assert.Equal(0.1 + 0.2, score2.Value);
        Assert.Equal(0.1 + 0.2, double.Parse(score2.Text, System.Globalization.CultureInfo.InvariantCulture));
        Assert.DoesNotContain(",", sheet.Get(3, 1)!.Text);

        // Text-nominal labels + unknown rawValue fallback as text
        Assert.Equal(("Müller", false, (double?)null), (sheet.Get(1, 2)!.Text, sheet.Get(1, 2)!.IsNumber, sheet.Get(1, 2)!.Value));
        Assert.Equal(("東京", false, (double?)null), (sheet.Get(2, 2)!.Text, sheet.Get(2, 2)!.IsNumber, sheet.Get(2, 2)!.Value));
        Assert.Equal(("99", false, (double?)null), (sheet.Get(3, 2)!.Text, sheet.Get(3, 2)!.IsNumber, sheet.Get(3, 2)!.Value));

        // Text-ID from strings.bin with non-ASCII UTF-8 intact
        Assert.Equal(("ID-01", false), (sheet.Get(1, 3)!.Text, sheet.Get(1, 3)!.IsNumber));
        Assert.Equal(("김민지", false), (sheet.Get(2, 3)!.Text, sheet.Get(2, 3)!.IsNumber));
        Assert.Equal(("Müller/東京", false), (sheet.Get(3, 3)!.Text, sheet.Get(3, 3)!.IsNumber));

        // XLSX conversion keeps real numbers and non-ASCII text
        var xlsx = Assert.Single(await ConvertAsync(path, "xlsx"));
        var fromXlsx = Assert.Single(XlsxReader.Read(xlsx).Sheets);
        Assert.Equal("experiment", fromXlsx.Name);
        Assert.Equal((true, 10000.0), (fromXlsx.Get(2, 0)!.IsNumber, fromXlsx.Get(2, 0)!.Value));
        Assert.Equal((true, 1234.5), (fromXlsx.Get(1, 1)!.IsNumber, fromXlsx.Get(1, 1)!.Value));
        Assert.Equal(("Müller", false), (fromXlsx.Get(1, 2)!.Text, fromXlsx.Get(1, 2)!.IsNumber));
        Assert.Equal(("東京", false), (fromXlsx.Get(2, 2)!.Text, fromXlsx.Get(2, 2)!.IsNumber));
        Assert.Equal(("김민지", false), (fromXlsx.Get(2, 3)!.Text, fromXlsx.Get(2, 3)!.IsNumber));

        // CSV conversion
        var csv = Assert.Single(await ConvertAsync(path, "csv"));
        var csvText = (await File.ReadAllTextAsync(csv, TestContext.Current.CancellationToken)).TrimStart('\uFEFF');
        Assert.Equal(
            "Age,Score,Group,Subject\r\n" +
            "25,1234.5,Müller,ID-01\r\n" +
            $"10000,{(0.1 + 0.2).ToString("R", System.Globalization.CultureInfo.InvariantCulture)},東京,김민지\r\n" +
            "-4,-98765.4321,99,Müller/東京\r\n",
            csvText);

        // ODS and TSV conversions
        var ods = Assert.Single(await ConvertAsync(path, "ods"));
        var fromOds = Assert.Single(OdsReader.Read(ods).Sheets);
        Assert.Equal(1234.5, fromOds.Get(1, 1)!.Value);
        Assert.Equal("東京", fromOds.Get(2, 2)!.Text);

        var tsv = Assert.Single(await ConvertAsync(path, "tsv"));
        var tsvText = (await File.ReadAllTextAsync(tsv, TestContext.Current.CancellationToken)).TrimStart('\uFEFF');
        Assert.StartsWith("Age\tScore\tGroup\tSubject\r\n25\t1234.5\tMüller\tID-01\r\n", tsvText);
    }

    [Fact]
    public async Task Missing_values_become_empty_cells()
    {
        var dir = fx.NewFolder();
        var path = Path.Combine(dir, "missing.omv");
        new OmvBuilder(3)
            .IntColumn("Count", [10, int.MinValue, 30])
            .DecimalColumn("Ratio", [double.NaN, 2.5, double.NaN])
            .TextNominalColumn("City", [1, int.MinValue, 2], [(1, "Seoul"), (2, "Berlin")])
            .TextIdColumn("Code", ["A1", null, "C3"])
            .Save(path);

        var sheet = Assert.Single(OmvReader.Read(path, TestContext.Current.CancellationToken).Sheets);
        Assert.Null(sheet.Get(2, 0));
        Assert.Null(sheet.Get(1, 1));
        Assert.Null(sheet.Get(3, 1));
        Assert.Null(sheet.Get(2, 2));
        Assert.Null(sheet.Get(2, 3));

        var csv = Assert.Single(await ConvertAsync(path, "csv"));
        var csvText = (await File.ReadAllTextAsync(csv, TestContext.Current.CancellationToken)).TrimStart('\uFEFF');
        Assert.Equal(
            "Count,Ratio,City,Code\r\n" +
            "10,,Seoul,A1\r\n" +
            ",2.5,,\r\n" +
            "30,,Berlin,C3\r\n",
            csvText);

        var xlsx = Assert.Single(await ConvertAsync(path, "xlsx"));
        var fromXlsx = Assert.Single(XlsxReader.Read(xlsx).Sheets);
        Assert.Null(fromXlsx.Get(2, 0));
        Assert.Null(fromXlsx.Get(1, 1));
        Assert.Null(fromXlsx.Get(2, 2));
        Assert.Null(fromXlsx.Get(2, 3));
        Assert.Equal(2.5, fromXlsx.Get(2, 1)!.Value);
    }

    [Fact]
    public async Task Active_filter_columns_are_omitted_inactive_filters_and_computed_columns_stay_and_all_rows_stay()
    {
        var dir = fx.NewFolder();
        var path = Path.Combine(dir, "filtered.omv");
        new OmvBuilder(3)
            .IntColumn("X", [1, 2, 3])
            .IntColumn("Filter 1", [1, 0, 1], columnType: "Filter", active: true)
            .DecimalColumn("FilterDec", [1.0, 0.0, 1.0], columnType: "Filter", active: true)
            .IntColumn("InactiveFilter", [1, 0, 0], columnType: "Filter", active: false)
            .IntColumn("FlaglessFilter", [0, 1, 1], columnType: "Filter")
            .DecimalColumn("DoubleX", [2.0, 4.0, 6.0], columnType: "Computed")
            .IntColumn("RecodedX", [10, 20, 30], columnType: "Recoded")
            .Save(path);

        var csv = Assert.Single(await ConvertAsync(path, "csv"));
        var csvText = (await File.ReadAllTextAsync(csv, TestContext.Current.CancellationToken)).TrimStart('\uFEFF');
        Assert.Equal(
            "X,InactiveFilter,FlaglessFilter,DoubleX,RecodedX\r\n" +
            "1,1,0,2,10\r\n" +
            "2,0,1,4,20\r\n" +
            "3,0,1,6,30\r\n",
            csvText);
    }

    [Fact]
    public async Task Archive_version_12_reads_and_13_is_refused_with_version_detail()
    {
        var dir = fx.NewFolder();

        var v12 = Path.Combine(dir, "v12.omv");
        new OmvBuilder(2)
            .WithArchiveVersion("12.3")
            .IntColumn("A", [10, 20])
            .Save(v12);
        var sheet = Assert.Single(OmvReader.Read(v12, TestContext.Current.CancellationToken).Sheets);
        Assert.Equal(10.0, sheet.Get(1, 0)!.Value);
        Assert.Equal(20.0, sheet.Get(2, 0)!.Value);

        var v13 = Path.Combine(dir, "v13.omv");
        new OmvBuilder(2)
            .WithArchiveVersion("13.0")
            .IntColumn("A", [10, 20])
            .Save(v13);
        var ex = Assert.Throws<ConversionRefusedException>(() => OmvReader.Read(v13, TestContext.Current.CancellationToken));
        Assert.Equal("error.omv_newer_version", ex.ErrorKey);
        Assert.Equal("13.0", ex.Detail);

        var failed = await FailAsync(v13, "csv");
        Assert.Equal("error.omv_newer_version", failed.ErrorKey);
        Assert.Equal("13.0", failed.ErrorDetail);
    }

    [Fact]
    public void Column_count_higher_than_fields_count_is_accepted()
    {
        var dir = fx.NewFolder();
        var path = Path.Combine(dir, "virtual_cols.omv");
        new OmvBuilder(2)
            .WithDeclaredColumnCount(20_000)
            .IntColumn("Score", [5, 6])
            .Save(path);

        var sheet = Assert.Single(OmvReader.Read(path, TestContext.Current.CancellationToken).Sheets);
        Assert.Equal("Score", sheet.Get(0, 0)!.Text);
        Assert.Equal(5.0, sheet.Get(1, 0)!.Value);
        Assert.Equal(6.0, sheet.Get(2, 0)!.Value);
    }

    [Fact]
    public void Header_exceeding_cell_budget_is_refused_before_reading_data()
    {
        var dir = fx.NewFolder();
        var path = Path.Combine(dir, "too_many_cells.omv");
        var fields = Enumerable.Range(0, 2_000)
            .Select(i => new { name = $"C{i}", columnType = "Data", dataType = "Integer", measureType = "Nominal" })
            .ToArray();
        var metadata = JsonSerializer.SerializeToUtf8Bytes(new
        {
            dataSet = new
            {
                rowCount = OmvReader.MaxDataRows, // 2,000 × 1,048,575 = 2,097,150,000 > 10,000,000
                columnCount = fields.Length,
                fields,
            },
        });
        WriteRawZip(path, [
            ("meta", "jamovi-Archive-Version: 11.0\n"u8.ToArray()),
            ("metadata.json", metadata),
            ("data.bin", []),
        ]);

        var ex = Assert.Throws<ConversionRefusedException>(() => OmvReader.Read(path, TestContext.Current.CancellationToken));
        Assert.Equal("error.document_too_large", ex.ErrorKey);
    }

    [Fact]
    public void Text_budget_refuses_oversized_id_strings_and_repeated_labels()
    {
        var dir = fx.NewFolder();
        const long budget = 1_000_000;

        // Single large string in strings.bin refused before GetString allocates it.
        var oneLarge = Path.Combine(dir, "one_large_string.omv");
        new OmvBuilder(1)
            .TextIdColumn("S", [new string('a', 2 * 1024 * 1024)])
            .Save(oneLarge);
        var ex1 = Assert.Throws<ConversionRefusedException>(
            () => OmvReader.Read(oneLarge, TestContext.Current.CancellationToken, OmvReader.MaxCells, budget));
        Assert.Equal("error.document_too_large", ex1.ErrorKey);

        // Many rows pointing at the same long string in strings.bin exceed the cumulative text budget.
        var repeatedId = Path.Combine(dir, "repeated_id_string.omv");
        var repeatedStrings = new byte[300_000 + 1];
        repeatedStrings.AsSpan(0, 300_000).Fill((byte)'x');
        var repeatedOffsets = Enumerable.Repeat(0, 5).ToArray(); // 5 × 300,000 = 1,500,000 > 1,000,000
        new OmvBuilder(repeatedOffsets.Length)
            .RawTextIdColumn("S", repeatedOffsets, repeatedStrings)
            .Save(repeatedId);
        var ex2 = Assert.Throws<ConversionRefusedException>(
            () => OmvReader.Read(repeatedId, TestContext.Current.CancellationToken, OmvReader.MaxCells, budget));
        Assert.Equal("error.document_too_large", ex2.ErrorKey);

        // Repeated xdata label across rows also spends from the text budget.
        var repeatedLabel = Path.Combine(dir, "repeated_label.omv");
        new OmvBuilder(5)
            .TextNominalColumn("L", [1, 1, 1, 1, 1], [(1, new string('b', 300_000))])
            .Save(repeatedLabel);
        var ex3 = Assert.Throws<ConversionRefusedException>(
            () => OmvReader.Read(repeatedLabel, TestContext.Current.CancellationToken, OmvReader.MaxCells, budget));
        Assert.Equal("error.document_too_large", ex3.ErrorKey);
    }

    [Fact]
    public async Task Legacy_manifest_and_missing_dataType_fields_are_inferred_from_measureType()
    {
        var dir = fx.NewFolder();
        var path = Path.Combine(dir, "legacy.omv");
        new OmvBuilder(2)
            .UseLegacyManifest()
            .LegacyColumn("LabelCol", measureType: "NominalText", intValues: [1, 2], labels: [(1, "Alpha"), (2, "Beta")])
            .LegacyColumn("Metric", measureType: "Continuous", doubleValues: [1.25, 2.75])
            .LegacyColumn("Rank", measureType: "Ordinal", intValues: [3, 4])
            .LegacyColumn("Implicit", measureType: null, intValues: [7, 8])
            .Save(path);

        var sheet = Assert.Single(OmvReader.Read(path, TestContext.Current.CancellationToken).Sheets);
        Assert.Equal(["LabelCol", "Metric", "Rank", "Implicit"], Enumerable.Range(0, 4).Select(c => sheet.Get(0, c)?.Text));
        Assert.Equal(("Alpha", false), (sheet.Get(1, 0)!.Text, sheet.Get(1, 0)!.IsNumber));
        Assert.Equal(("Beta", false), (sheet.Get(2, 0)!.Text, sheet.Get(2, 0)!.IsNumber));
        Assert.Equal((1.25, true), (sheet.Get(1, 1)!.Value, sheet.Get(1, 1)!.IsNumber));
        Assert.Equal((2.75, true), (sheet.Get(2, 1)!.Value, sheet.Get(2, 1)!.IsNumber));
        Assert.Equal((3.0, true), (sheet.Get(1, 2)!.Value, sheet.Get(1, 2)!.IsNumber));
        Assert.Equal((8.0, true), (sheet.Get(2, 3)!.Value, sheet.Get(2, 3)!.IsNumber));

        var csv = Assert.Single(await ConvertAsync(path, "csv"));
        var csvText = (await File.ReadAllTextAsync(csv, TestContext.Current.CancellationToken)).TrimStart('\uFEFF');
        Assert.Equal(
            "LabelCol,Metric,Rank,Implicit\r\n" +
            "Alpha,1.25,3,7\r\n" +
            "Beta,2.75,4,8\r\n",
            csvText);
    }

    [Fact]
    public void Missing_xdata_and_strings_bin_fall_back_to_numbers_as_text()
    {
        var dir = fx.NewFolder();
        var path = Path.Combine(dir, "minimal.omv");
        new OmvBuilder(2)
            .WithoutXdata()
            .WithoutStringsBin()
            .TextNominalColumn("Category", [1, 2], [])
            .RawTextIdColumn("SubjectId", [0, 12])
            .Save(path);

        var sheet = Assert.Single(OmvReader.Read(path, TestContext.Current.CancellationToken).Sheets);
        Assert.Equal(("1", false), (sheet.Get(1, 0)!.Text, sheet.Get(1, 0)!.IsNumber));
        Assert.Equal(("2", false), (sheet.Get(2, 0)!.Text, sheet.Get(2, 0)!.IsNumber));
        Assert.Equal(("0", false), (sheet.Get(1, 1)!.Text, sheet.Get(1, 1)!.IsNumber));
        Assert.Equal(("12", false), (sheet.Get(2, 1)!.Text, sheet.Get(2, 1)!.IsNumber));
    }

    [Fact]
    public async Task Zero_row_dataset_produces_header_row_only()
    {
        var dir = fx.NewFolder();
        var path = Path.Combine(dir, "empty_rows.omv");
        new OmvBuilder(0)
            .IntColumn("A", [])
            .DecimalColumn("B", [])
            .Save(path);

        var sheet = Assert.Single(OmvReader.Read(path, TestContext.Current.CancellationToken).Sheets);
        Assert.Equal(["A", "B"], Enumerable.Range(0, 2).Select(c => sheet.Get(0, c)?.Text));
        Assert.Single(sheet.Rows);

        var csv = Assert.Single(await ConvertAsync(path, "csv"));
        var csvText = (await File.ReadAllTextAsync(csv, TestContext.Current.CancellationToken)).TrimStart('\uFEFF');
        Assert.Equal("A,B\r\n", csvText);
    }

    [Fact]
    public async Task Routes_through_csv_to_json()
    {
        var dir = fx.NewFolder();
        var path = Path.Combine(dir, "routed.omv");
        new OmvBuilder(2)
            .TextIdColumn("Name", ["Alice", "Bob"])
            .IntColumn("Score", [10, 20])
            .Save(path);

        var jsonPath = Assert.Single(await ConvertAsync(path, "json"));
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath, TestContext.Current.CancellationToken));
        Assert.Equal(2, doc.RootElement.GetArrayLength());
        Assert.Equal("Alice", doc.RootElement[0].GetProperty("Name").GetString());
        Assert.Equal(20, doc.RootElement[1].GetProperty("Score").GetInt32());
    }

    [Fact]
    public async Task Refuses_corrupt_truncated_non_zip_and_out_of_bounds_files_without_destroying_existing_output()
    {
        var dir = fx.NewFolder();

        // 1. Non-ZIP file named .omv
        var notZip = Path.Combine(dir, "not_zip.omv");
        await File.WriteAllTextAsync(notZip, "plain text, not a zip archive", TestContext.Current.CancellationToken);
        var f1 = await FailAsync(notZip, "csv");
        Assert.Equal("error.unsupported_source", f1.ErrorKey);

        // 2. ZIP without manifest
        var noManifest = Path.Combine(dir, "no_manifest.omv");
        WriteRawZip(noManifest, [("metadata.json", """{"dataSet":{"rowCount":0,"columnCount":0,"fields":[]}}"""u8.ToArray()), ("data.bin", [])]);
        var f2 = await FailAsync(noManifest, "xlsx");
        Assert.Equal("error.unsupported_source", f2.ErrorKey);

        // 3. ZIP with meta lacking jamovi-Archive-Version
        var badMeta = Path.Combine(dir, "bad_meta.omv");
        WriteRawZip(badMeta, [
            ("meta", "Manifest-Version: 1.0\nCreated-By: other\n"u8.ToArray()),
            ("metadata.json", """{"dataSet":{"rowCount":0,"columnCount":0,"fields":[]}}"""u8.ToArray()),
            ("data.bin", []),
        ]);
        Assert.Equal("error.unsupported_source", Assert.Throws<ConversionRefusedException>(() => OmvReader.Read(badMeta, TestContext.Current.CancellationToken)).ErrorKey);

        // 4. Truncated data.bin
        var truncated = Path.Combine(dir, "truncated.omv");
        new OmvBuilder(4)
            .IntColumn("X", [1, 2, 3, 4])
            .TruncateDataBin(6)
            .Save(truncated);
        var f4 = await FailAsync(truncated, "csv");
        Assert.Equal("error.unsupported_source", f4.ErrorKey);

        // 5. Truncated inside an active Filter column
        var truncatedFilter = Path.Combine(dir, "truncated_filter.omv");
        new OmvBuilder(4)
            .IntColumn("F", [1, 1, 1, 1], columnType: "Filter", active: true)
            .TruncateDataBin(8)
            .Save(truncatedFilter);
        Assert.Equal("error.unsupported_source", Assert.Throws<ConversionRefusedException>(() => OmvReader.Read(truncatedFilter, TestContext.Current.CancellationToken)).ErrorKey);

        // 6. Missing metadata.json, malformed metadata.json, missing data.bin
        var noMetaJson = Path.Combine(dir, "no_metadata.omv");
        WriteRawZip(noMetaJson, [("meta", "jamovi-Archive-Version: 11.0\n"u8.ToArray()), ("data.bin", [])]);
        Assert.Equal("error.unsupported_source", Assert.Throws<ConversionRefusedException>(() => OmvReader.Read(noMetaJson, TestContext.Current.CancellationToken)).ErrorKey);

        var badJson = Path.Combine(dir, "bad_json.omv");
        WriteRawZip(badJson, [("meta", "jamovi-Archive-Version: 11.0\n"u8.ToArray()), ("metadata.json", "{ broken"u8.ToArray()), ("data.bin", [])]);
        Assert.Equal("error.unsupported_source", Assert.Throws<ConversionRefusedException>(() => OmvReader.Read(badJson, TestContext.Current.CancellationToken)).ErrorKey);

        var noDataBin = Path.Combine(dir, "no_data.omv");
        WriteRawZip(noDataBin, [
            ("meta", "jamovi-Archive-Version: 11.0\n"u8.ToArray()),
            ("metadata.json", """{"dataSet":{"rowCount":0,"columnCount":0,"fields":[]}}"""u8.ToArray()),
        ]);
        Assert.Equal("error.unsupported_source", Assert.Throws<ConversionRefusedException>(() => OmvReader.Read(noDataBin, TestContext.Current.CancellationToken)).ErrorKey);

        // 7. Negative counts and over-limit counts
        var negRows = Path.Combine(dir, "neg_rows.omv");
        WriteRawZip(negRows, [
            ("meta", "jamovi-Archive-Version: 11.0\n"u8.ToArray()),
            ("metadata.json", """{"dataSet":{"rowCount":-1,"columnCount":0,"fields":[]}}"""u8.ToArray()),
            ("data.bin", []),
        ]);
        Assert.Equal("error.unsupported_source", Assert.Throws<ConversionRefusedException>(() => OmvReader.Read(negRows, TestContext.Current.CancellationToken)).ErrorKey);

        var tooManyRows = Path.Combine(dir, "too_many_rows.omv");
        WriteRawZip(tooManyRows, [
            ("meta", "jamovi-Archive-Version: 11.0\n"u8.ToArray()),
            ("metadata.json", """{"dataSet":{"rowCount":1048576,"columnCount":0,"fields":[]}}"""u8.ToArray()),
            ("data.bin", []),
        ]);
        Assert.Equal("error.document_too_large", Assert.Throws<ConversionRefusedException>(() => OmvReader.Read(tooManyRows, TestContext.Current.CancellationToken)).ErrorKey);

        var tooManyCols = Path.Combine(dir, "too_many_cols.omv");
        var tooManyFields = Enumerable.Range(0, OmvReader.MaxColumns + 1).Select(i => new { name = $"C{i}" }).ToArray();
        WriteRawZip(tooManyCols, [
            ("meta", "jamovi-Archive-Version: 11.0\n"u8.ToArray()),
            ("metadata.json", JsonSerializer.SerializeToUtf8Bytes(new { dataSet = new { rowCount = 0, fields = tooManyFields } })),
            ("data.bin", []),
        ]);
        Assert.Equal("error.document_too_large", Assert.Throws<ConversionRefusedException>(() => OmvReader.Read(tooManyCols, TestContext.Current.CancellationToken)).ErrorKey);

        // 8. Existing output file is preserved when conversion is refused (even with ConflictPolicy.Overwrite)
        var existingXlsx = Path.Combine(dir, "truncated.xlsx");
        await File.WriteAllTextAsync(existingXlsx, "keep-me", TestContext.Current.CancellationToken);
        var fOverwrite = await FailAsync(truncated, "xlsx", ConflictPolicy.Overwrite);
        Assert.Equal("error.unsupported_source", fOverwrite.ErrorKey);
        Assert.True(File.Exists(existingXlsx));
        Assert.Equal("keep-me", await File.ReadAllTextAsync(existingXlsx, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Cancelled_token_stops_reading()
    {
        var dir = fx.NewFolder();
        var path = Path.Combine(dir, "cancel.omv");
        new OmvBuilder(2)
            .IntColumn("A", [1, 2])
            .Save(path);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => OmvReader.Read(path, cts.Token));
    }

    private static void WriteRawZip(string path, IEnumerable<(string Name, byte[] Content)> entries)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(content);
        }
    }

    // ───────────────────────── Minimal .omv builder ─────────────────────────

    private sealed class OmvBuilder(int rowCount)
    {
        private readonly List<Dictionary<string, object?>> _fields = [];
        private readonly Dictionary<string, List<object[]>> _xdata = [];
        private readonly MemoryStream _dataBin = new();
        private readonly MemoryStream _stringsBin = new();
        private bool _legacyManifest;
        private string _archiveVersion = "11.0";
        private int? _declaredColumnCount;
        private bool _omitXdata;
        private bool _omitStringsBin;
        private int? _truncateDataBin;

        public OmvBuilder UseLegacyManifest()
        {
            _legacyManifest = true;
            return this;
        }

        public OmvBuilder WithArchiveVersion(string version)
        {
            _archiveVersion = version;
            return this;
        }

        public OmvBuilder WithDeclaredColumnCount(int columnCount)
        {
            _declaredColumnCount = columnCount;
            return this;
        }

        public OmvBuilder WithoutXdata()
        {
            _omitXdata = true;
            return this;
        }

        public OmvBuilder WithoutStringsBin()
        {
            _omitStringsBin = true;
            return this;
        }

        public OmvBuilder TruncateDataBin(int byteLength)
        {
            _truncateDataBin = byteLength;
            return this;
        }

        public OmvBuilder IntColumn(string name, int[] values, string columnType = "Data", string measureType = "Nominal",
            (int Raw, string Label)[]? labels = null, bool? active = null)
        {
            var field = new Dictionary<string, object?>
            {
                ["name"] = name,
                ["columnType"] = columnType,
                ["dataType"] = "Integer",
                ["measureType"] = measureType,
            };
            if (active is { } isActive)
                field["active"] = isActive;
            _fields.Add(field);
            WriteInts(values);
            if (labels is not null)
                _xdata[name] = [.. labels.Select(l => new object[] { l.Raw, l.Label, l.Raw, false })];
            return this;
        }

        public OmvBuilder DecimalColumn(string name, double[] values, string columnType = "Data", bool? active = null)
        {
            var field = new Dictionary<string, object?>
            {
                ["name"] = name,
                ["columnType"] = columnType,
                ["dataType"] = "Decimal",
                ["measureType"] = "Continuous",
            };
            if (active is { } isActive)
                field["active"] = isActive;
            _fields.Add(field);
            WriteDoubles(values);
            return this;
        }

        public OmvBuilder TextNominalColumn(string name, int[] values, (int Raw, string Label)[] labels, string columnType = "Data")
        {
            _fields.Add(new Dictionary<string, object?>
            {
                ["name"] = name,
                ["columnType"] = columnType,
                ["dataType"] = "Text",
                ["measureType"] = "Nominal",
            });
            WriteInts(values);
            _xdata[name] = [.. labels.Select(l => new object[] { l.Raw, l.Label })];
            return this;
        }

        public OmvBuilder TextIdColumn(string name, string?[] values, string columnType = "Data")
        {
            _fields.Add(new Dictionary<string, object?>
            {
                ["name"] = name,
                ["columnType"] = columnType,
                ["dataType"] = "Text",
                ["measureType"] = "ID",
            });
            var offsets = new int[values.Length];
            for (var i = 0; i < values.Length; i++)
            {
                if (values[i] is null)
                {
                    offsets[i] = int.MinValue;
                }
                else
                {
                    offsets[i] = (int)_stringsBin.Position;
                    _stringsBin.Write(Encoding.UTF8.GetBytes(values[i]!));
                    _stringsBin.WriteByte(0);
                }
            }
            WriteInts(offsets);
            return this;
        }

        public OmvBuilder RawTextIdColumn(string name, int[] offsets, byte[]? stringsBin = null)
        {
            _fields.Add(new Dictionary<string, object?>
            {
                ["name"] = name,
                ["columnType"] = "Data",
                ["dataType"] = "Text",
                ["measureType"] = "ID",
            });
            WriteInts(offsets);
            if (stringsBin is not null)
                _stringsBin.Write(stringsBin);
            return this;
        }

        public OmvBuilder LegacyColumn(string name, string? measureType, int[]? intValues = null, double[]? doubleValues = null,
            (int Raw, string Label)[]? labels = null)
        {
            var field = new Dictionary<string, object?> { ["name"] = name };
            if (measureType is not null)
                field["measureType"] = measureType;
            _fields.Add(field);
            if (doubleValues is not null)
                WriteDoubles(doubleValues);
            else if (intValues is not null)
                WriteInts(intValues);
            if (labels is not null)
                _xdata[name] = [.. labels.Select(l => new object[] { l.Raw, l.Label })];
            return this;
        }

        public string Save(string path)
        {
            var metadata = new
            {
                dataSet = new
                {
                    rowCount,
                    columnCount = _declaredColumnCount ?? _fields.Count,
                    fields = _fields,
                },
            };

            var entries = new List<(string Name, byte[] Content)>
            {
                (_legacyManifest ? "META-INF/MANIFEST.MF" : "meta",
                    Encoding.UTF8.GetBytes($"Manifest-Version: 1.0\njamovi-Archive-Version: {_archiveVersion}\n")),
                ("metadata.json", JsonSerializer.SerializeToUtf8Bytes(metadata)),
            };

            if (!_omitXdata && _xdata.Count > 0)
            {
                var xdataObj = _xdata.ToDictionary(kv => kv.Key, kv => new { labels = kv.Value });
                entries.Add(("xdata.json", JsonSerializer.SerializeToUtf8Bytes(xdataObj)));
            }

            var dataBytes = _dataBin.ToArray();
            if (_truncateDataBin is { } limit && limit < dataBytes.Length)
                dataBytes = dataBytes[..limit];
            entries.Add(("data.bin", dataBytes));

            if (!_omitStringsBin && _stringsBin.Length > 0)
                entries.Add(("strings.bin", _stringsBin.ToArray()));

            WriteRawZip(path, entries);
            return path;
        }

        private void WriteInts(int[] values)
        {
            Span<byte> buf = stackalloc byte[4];
            foreach (var v in values)
            {
                BinaryPrimitives.WriteInt32LittleEndian(buf, v);
                _dataBin.Write(buf);
            }
        }

        private void WriteDoubles(double[] values)
        {
            Span<byte> buf = stackalloc byte[8];
            foreach (var v in values)
            {
                BinaryPrimitives.WriteDoubleLittleEndian(buf, v);
                _dataBin.Write(buf);
            }
        }
    }
}
