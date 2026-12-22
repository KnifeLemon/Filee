// Microsoft Access Jet 4 (.mdb, #1467) → JSON tests: builds small real Jet 4 databases in-memory via JetTestDatabase
// and checks table/row shape, all Jet 4 data types, compressed/uncompressed Unicode, inline/single/chained LVALs,
// deleted and overflow rows, reference usage maps, system/hidden/linked table filtering, refusals, caps and atomic output.

using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Data;

namespace Filee.Engines.Tests;

public class MdbTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private string WriteMdb(string fileName, byte[] bytes)
    {
        var path = Path.Combine(fx.NewFolder(), fileName);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private async Task<string> ConvertOkAsync(string input, string target = "json")
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    private async Task<(string? ErrorKey, string? ErrorDetail, string ExpectedOutput)> ConvertRefusedAsync(string input)
    {
        var expectedOutput = Path.ChangeExtension(input, ".json");
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "json" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
        Assert.False(File.Exists(expectedOutput), "A refused conversion must not create an output file.");
        var file = Assert.Single(job.Files);
        return (file.ErrorKey, file.ErrorDetail, expectedOutput);
    }

    [Fact]
    public async Task Customers_and_orders_export_exact_json_shape_types_and_order()
    {
        var builder = new JetTestDatabase();
        builder.AddTable("Customers")
            .AddColumn("CustomerID", JetDatabase.ColInt32)
            .AddColumn("FirstName", JetDatabase.ColText)
            .AddColumn("City", JetDatabase.ColText)
            .AddRow(1, "Max", "Vienna")
            .AddRow(2, new JetTestDatabase.CompressedText("Ada"), new JetTestDatabase.CompressedText("London"));

        builder.AddTable("Orders")
            .AddColumn("OrderID", JetDatabase.ColInt32)
            .AddColumn("CustomerID", JetDatabase.ColInt32)
            .AddColumn("Date", JetDatabase.ColDateTime)
            .AddColumn("Amount", JetDatabase.ColMoney)
            .AddColumn("Weight", JetDatabase.ColDouble)
            .AddRow(101, 1, new DateTime(2026, 1, 15), 149.90m, 2.5)
            .AddRow(102, 2, new DateTime(2026, 2, 3), 25.00m, 0.75);

        var mdbPath = WriteMdb("shop.mdb", builder.Build().Bytes);
        var jsonPath = await ConvertOkAsync(mdbPath);
        var rawBytes = await File.ReadAllBytesAsync(jsonPath, TestContext.Current.CancellationToken);

        // UTF-8 without BOM, LF endings, trailing newline, culture-invariant decimal dots.
        Assert.False(rawBytes is [0xEF, 0xBB, 0xBF, ..], "JSON must be UTF-8 without BOM");
        var text = Encoding.UTF8.GetString(rawBytes);
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\n", text, StringComparison.Ordinal);
        Assert.Contains("\"Amount\": 149.9", text, StringComparison.Ordinal);
        Assert.Contains("\"Weight\": 2.5", text, StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        Assert.Equal(["Customers", "Orders"], root.EnumerateObject().Select(p => p.Name).ToArray());

        var customers = root.GetProperty("Customers").EnumerateArray().ToList();
        Assert.Equal(2, customers.Count);
        Assert.Equal(["CustomerID", "FirstName", "City"], customers[0].EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(JsonValueKind.Number, customers[0].GetProperty("CustomerID").ValueKind);
        Assert.Equal(1, customers[0].GetProperty("CustomerID").GetInt32());
        Assert.Equal("Max", customers[0].GetProperty("FirstName").GetString());
        Assert.Equal("Vienna", customers[0].GetProperty("City").GetString());
        Assert.Equal(2, customers[1].GetProperty("CustomerID").GetInt32());
        Assert.Equal("Ada", customers[1].GetProperty("FirstName").GetString());
        Assert.Equal("London", customers[1].GetProperty("City").GetString());

        var orders = root.GetProperty("Orders").EnumerateArray().ToList();
        Assert.Equal(2, orders.Count);
        Assert.Equal(101, orders[0].GetProperty("OrderID").GetInt32());
        Assert.Equal(1, orders[0].GetProperty("CustomerID").GetInt32());
        Assert.Equal("2026-01-15", orders[0].GetProperty("Date").GetString());
        Assert.Equal(JsonValueKind.Number, orders[0].GetProperty("Amount").ValueKind);
        Assert.Equal(149.9m, orders[0].GetProperty("Amount").GetDecimal());
        Assert.Equal(2.5, orders[0].GetProperty("Weight").GetDouble());
        Assert.Equal("2026-02-03", orders[1].GetProperty("Date").GetString());
        Assert.Equal(25m, orders[1].GetProperty("Amount").GetDecimal());
        Assert.Equal(0.75, orders[1].GetProperty("Weight").GetDouble());
    }

    [Fact]
    public async Task All_supported_types_nulls_unicode_memos_and_binary_export_cleanly()
    {
        var guid = new Guid("12345678-9abc-def0-1234-56789abcdef0");
        var binarySample = new byte[] { 0x00, 0x01, 0x02, 0xFE, 0xFF };
        var oleSample = "OLE payload bytes!"u8.ToArray();
        var unicodeSample = "İstanbul Şehir ğüöç · 日本語 · 한국어 · 中文";
        var mixedCompressed = "ASCII + 日本 + ASCII";
        var singleLvalMemo = "Single LVAL page memo with Turkish: Çığlık & CJK: 東京";
        var chainedMemoText = string.Concat(Enumerable.Repeat("Chained-LVAL-segment-0123456789-", 120));

        var builder = new JetTestDatabase();
        builder.AddTable("AllTypes")
            .AddColumn("Flag", JetDatabase.ColBool)
            .AddColumn("Tiny", JetDatabase.ColByte)
            .AddColumn("Small", JetDatabase.ColInt16)
            .AddColumn("Big", JetDatabase.ColInt32)
            .AddColumn("Cash", JetDatabase.ColMoney)
            .AddColumn("Flt", JetDatabase.ColSingle)
            .AddColumn("Dbl", JetDatabase.ColDouble)
            .AddColumn("DateOnly", JetDatabase.ColDateTime)
            .AddColumn("DateTime", JetDatabase.ColDateTime)
            .AddColumn("PlainText", JetDatabase.ColText)
            .AddColumn("CompText", JetDatabase.ColText)
            .AddColumn("InlineMemo", JetDatabase.ColMemo)
            .AddColumn("SingleMemo", JetDatabase.ColMemo)
            .AddColumn("ChainMemo", JetDatabase.ColMemo)
            .AddColumn("RowGuid", JetDatabase.ColGuid)
            .AddColumn("DecVal", JetDatabase.ColNumeric, precision: 18, scale: 4)
            .AddColumn("Bin", JetDatabase.ColBinary)
            .AddColumn("Ole", JetDatabase.ColOle)
            .AddColumn("UnknownCol", 0x7F)
            .AddRow(
                true,
                (byte)200,
                (short)-1234,
                987654321,
                -1234.5678m,
                1.5f,
                3.14159265358979,
                new DateTime(1899, 12, 30),
                new DateTime(2026, 7, 19, 14, 30, 45),
                unicodeSample,
                new JetTestDatabase.CompressedText(mixedCompressed),
                new JetTestDatabase.CompressedText("Inline compressed memo"),
                new JetTestDatabase.LvalSpec(Encoding.Unicode.GetBytes(singleLvalMemo), JetTestDatabase.LvalKind.SinglePage),
                new JetTestDatabase.LvalSpec(Encoding.Unicode.GetBytes(chainedMemoText), JetTestDatabase.LvalKind.ChainedPages, ChunkSize: 1500),
                guid,
                -1234567890.1234m,
                binarySample,
                new JetTestDatabase.LvalSpec(oleSample, JetTestDatabase.LvalKind.SinglePage),
                new byte[] { 1, 2, 3, 4 })
            .AddRow(
                false,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null);

        // Verify culture invariance even under a comma-decimal culture.
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var mdbPath = WriteMdb("alltypes.mdb", builder.Build().Bytes);
            var jsonPath = await ConvertOkAsync(mdbPath);
            var text = await File.ReadAllTextAsync(jsonPath, TestContext.Current.CancellationToken);

            using var doc = JsonDocument.Parse(text);
            var rows = doc.RootElement.GetProperty("AllTypes").EnumerateArray().ToList();
            Assert.Equal(2, rows.Count);

            var r0 = rows[0];
            Assert.True(r0.GetProperty("Flag").GetBoolean());
            Assert.Equal(200, r0.GetProperty("Tiny").GetInt32());
            Assert.Equal(-1234, r0.GetProperty("Small").GetInt32());
            Assert.Equal(987654321, r0.GetProperty("Big").GetInt32());
            Assert.Equal(-1234.5678m, r0.GetProperty("Cash").GetDecimal());
            Assert.Equal(1.5f, r0.GetProperty("Flt").GetSingle());
            Assert.Equal(3.14159265358979, r0.GetProperty("Dbl").GetDouble(), 12);
            Assert.Equal("1899-12-30", r0.GetProperty("DateOnly").GetString());
            Assert.Equal("2026-07-19T14:30:45", r0.GetProperty("DateTime").GetString());
            Assert.Equal(unicodeSample, r0.GetProperty("PlainText").GetString());
            Assert.Equal(mixedCompressed, r0.GetProperty("CompText").GetString());
            Assert.Equal("Inline compressed memo", r0.GetProperty("InlineMemo").GetString());
            Assert.Equal(singleLvalMemo, r0.GetProperty("SingleMemo").GetString());
            Assert.Equal(chainedMemoText, r0.GetProperty("ChainMemo").GetString());
            Assert.Equal(guid.ToString("B"), r0.GetProperty("RowGuid").GetString());
            Assert.Equal(-1234567890.1234m, r0.GetProperty("DecVal").GetDecimal());
            Assert.Equal(Convert.ToBase64String(binarySample), r0.GetProperty("Bin").GetString());
            Assert.Equal(Convert.ToBase64String(oleSample), r0.GetProperty("Ole").GetString());
            Assert.Equal(JsonValueKind.Null, r0.GetProperty("UnknownCol").ValueKind);

            var r1 = rows[1];
            Assert.False(r1.GetProperty("Flag").GetBoolean());
            foreach (var prop in r1.EnumerateObject().Where(p => p.Name != "Flag"))
                Assert.Equal(JsonValueKind.Null, prop.Value.ValueKind);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    [Fact]
    public void Oversized_binary_and_ole_values_become_null_without_failing_the_rest()
    {
        var smallBin = new byte[] { 0xAA, 0xBB };
        var bigBin = new byte[256];
        Array.Fill(bigBin, (byte)0x55);

        var builder = new JetTestDatabase();
        builder.AddTable("Blobs")
            .AddColumn("Id", JetDatabase.ColInt32)
            .AddColumn("SmallBin", JetDatabase.ColBinary)
            .AddColumn("BigBin", JetDatabase.ColBinary)
            .AddColumn("BigOle", JetDatabase.ColOle)
            .AddColumn("Label", JetDatabase.ColText)
            .AddRow(
                1,
                smallBin,
                bigBin,
                new JetTestDatabase.LvalSpec(bigBin, JetTestDatabase.LvalKind.SinglePage),
                "kept");

        var mdbPath = WriteMdb("blobs.mdb", builder.Build().Bytes);
        var jsonPath = Path.ChangeExtension(mdbPath, ".json");
        JetDatabase.ExportToJson(mdbPath, jsonPath, limits: new JetLimits { MaxBinaryValueBytes = 64 }, cancellationToken: TestContext.Current.CancellationToken);

        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        var row = Assert.Single(doc.RootElement.GetProperty("Blobs").EnumerateArray());
        Assert.Equal(1, row.GetProperty("Id").GetInt32());
        Assert.Equal(Convert.ToBase64String(smallBin), row.GetProperty("SmallBin").GetString());
        Assert.Equal(JsonValueKind.Null, row.GetProperty("BigBin").ValueKind);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("BigOle").ValueKind);
        Assert.Equal("kept", row.GetProperty("Label").GetString());
    }

    [Fact]
    public async Task Deleted_rows_skipped_overflow_rows_followed_and_reference_usage_map_spanned()
    {
        var builder = new JetTestDatabase();
        var table = builder.AddTable("Ledger", useReferenceUsageMap: true, maxRowsPerPage: 2, splitTdefAcrossTwoPages: true)
            .AddColumn("Id", JetDatabase.ColInt32)
            .AddColumn("Note", JetDatabase.ColText);

        table.AddRow(1, "first");
        table.AddDeletedRow(99, "deleted-row");
        table.AddOverflowRow(2, "moved-to-overflow");
        table.AddRow(3, "page-two-first");
        table.AddRow(4, "page-two-second");
        table.AddRow(5, "page-three-first");

        var built = builder.Build();
        Assert.True(built.Tables["Ledger"].DataPages.Length >= 3);
        Assert.True(built.Tables["Ledger"].SecondTdefPage != 0);

        var mdbPath = WriteMdb("ledger.mdb", built.Bytes);
        var jsonPath = await ConvertOkAsync(mdbPath);

        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath, TestContext.Current.CancellationToken));
        var rows = doc.RootElement.GetProperty("Ledger").EnumerateArray().ToList();
        Assert.Equal(5, rows.Count);
        Assert.Equal([1, 2, 3, 4, 5], rows.Select(r => r.GetProperty("Id").GetInt32()).ToArray());
        Assert.Equal(["first", "moved-to-overflow", "page-two-first", "page-two-second", "page-three-first"],
            rows.Select(r => r.GetProperty("Note").GetString()!).ToArray());
    }

    [Fact]
    public async Task System_hidden_linked_and_non_table_objects_are_skipped_and_empty_db_outputs_empty_object()
    {
        var builder = new JetTestDatabase();
        builder.AddExtraCatalogRow(10, 0, "MSysACEs", 1, unchecked((int)0x80000000));
        builder.AddExtraCatalogRow(11, 0, "MSysCustom", 1, 0);
        builder.AddExtraCatalogRow(12, 0, "HiddenTable", 1, 0x00000008);
        builder.AddExtraCatalogRow(13, 0, "TempHiddenTable", 1, 0x00000001);
        builder.AddExtraCatalogRow(14, 0, "SystemFlagTable", 1, 0x00000002);
        builder.AddExtraCatalogRow(15, 0, "LinkedAccess", 6, 0);
        builder.AddExtraCatalogRow(16, 0, "LinkedOdbc", 4, 0);
        builder.AddExtraCatalogRow(17, 0, "SalesQuery", 5, 0);
        builder.AddExtraCatalogRow(18, 0, "MainForm", -32768, 0);

        // First: database with no user tables → "{}\n".
        var emptyPath = WriteMdb("empty.mdb", builder.Build().Bytes);
        var emptyJson = await ConvertOkAsync(emptyPath);
        Assert.Equal("{}\n", await File.ReadAllTextAsync(emptyJson, TestContext.Current.CancellationToken));

        // Second: add one real user table alongside all those skipped entries.
        builder.AddTable("Visible")
            .AddColumn("Id", JetDatabase.ColInt32)
            .AddRow(7);
        var mixedPath = WriteMdb("mixed.mdb", builder.Build().Bytes);
        var mixedJson = await ConvertOkAsync(mixedPath);
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(mixedJson, TestContext.Current.CancellationToken));
        Assert.Equal(["Visible"], doc.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(7, Assert.Single(doc.RootElement.GetProperty("Visible").EnumerateArray()).GetProperty("Id").GetInt32());
    }

    [Fact]
    public async Task Refuses_jet3_ace_password_encoded_random_and_truncated_files()
    {
        // Jet 3 (Access 97)
        var jet3 = new JetTestDatabase { JetVersion = 0 };
        var (jet3Key, _, _) = await ConvertRefusedAsync(WriteMdb("access97.mdb", jet3.Build().Bytes));
        Assert.Equal("error.mdb_unsupported_version", jet3Key);

        // ACE magic renamed to .mdb
        var ace = new JetTestDatabase { FormatMagic = "Standard ACE DB\0", JetVersion = 2 };
        var (aceKey, _, _) = await ConvertRefusedAsync(WriteMdb("renamed.mdb", ace.Build().Bytes));
        Assert.Equal("error.mdb_unsupported_version", aceKey);

        // Password-protected Jet 4
        var pw = new JetTestDatabase { Password = "secret" };
        var (pwKey, _, _) = await ConvertRefusedAsync(WriteMdb("locked.mdb", pw.Build().Bytes));
        Assert.Equal("error.mdb_password_protected", pwKey);

        // Encoded Jet 4 (db_key != 0)
        var enc = new JetTestDatabase { EncodingKey = 0x12345678 };
        var (encKey, _, _) = await ConvertRefusedAsync(WriteMdb("encoded.mdb", enc.Build().Bytes));
        Assert.Equal("error.mdb_encoded", encKey);

        // Random bytes
        var random = new byte[8192];
        new Random(42).NextBytes(random);
        var (rndKey, _, _) = await ConvertRefusedAsync(WriteMdb("random.mdb", random));
        Assert.Equal("error.mdb_invalid", rndKey);

        // Truncated to 1 page (missing MSysObjects page 2)
        var valid = new JetTestDatabase().Build().Bytes;
        var (trunc1Key, _, _) = await ConvertRefusedAsync(WriteMdb("trunc1.mdb", valid[..4096]));
        Assert.Equal("error.mdb_invalid", trunc1Key);

        // Truncated mid-page
        var (truncMidKey, _, _) = await ConvertRefusedAsync(WriteMdb("truncmid.mdb", valid[..^500]));
        Assert.Equal("error.mdb_invalid", truncMidKey);
    }

    [Fact]
    public async Task Refuses_tdef_lval_and_overflow_page_cycles_and_out_of_bounds_lengths()
    {
        // 1. TDEF chain loop (tdef page points to itself).
        {
            var builder = new JetTestDatabase();
            builder.AddTable("LoopTdef").AddColumn("Id", JetDatabase.ColInt32).AddRow(1);
            var built = builder.Build();
            var tdefPage = built.Tables["LoopTdef"].TdefPage;
            BinaryPrimitives.WriteUInt32LittleEndian(built.Bytes.AsSpan((int)tdefPage * 4096 + 4, 4), tdefPage);
            var (key, _, _) = await ConvertRefusedAsync(WriteMdb("loop-tdef.mdb", built.Bytes));
            Assert.Equal("error.mdb_invalid", key);
        }

        // 2. LVAL page chain loop (second LVAL page points back to first).
        {
            var builder = new JetTestDatabase();
            builder.AddTable("LoopLval")
                .AddColumn("Memo", JetDatabase.ColMemo)
                .AddRow(new JetTestDatabase.LvalSpec(Encoding.Unicode.GetBytes(new string('A', 2000)), JetTestDatabase.LvalKind.ChainedPages, ChunkSize: 1500));
            var built = builder.Build();
            var lvals = built.Tables["LoopLval"].LvalPages;
            Assert.True(lvals.Length >= 2);
            var page2Off = (int)lvals[1] * 4096;
            var row0Start = BinaryPrimitives.ReadUInt16LittleEndian(built.Bytes.AsSpan(page2Off + 0x0E, 2)) & 0x1FFF;
            built.Bytes[page2Off + row0Start] = 0;
            built.Bytes[page2Off + row0Start + 1] = (byte)(lvals[0] & 0xFF);
            built.Bytes[page2Off + row0Start + 2] = (byte)((lvals[0] >> 8) & 0xFF);
            built.Bytes[page2Off + row0Start + 3] = (byte)((lvals[0] >> 16) & 0xFF);
            var (key, _, _) = await ConvertRefusedAsync(WriteMdb("loop-lval.mdb", built.Bytes));
            Assert.Equal("error.mdb_invalid", key);
        }

        // 3. Overflow row pointer chain / loop (target row also has 0x4000 flag).
        {
            var builder = new JetTestDatabase();
            builder.AddTable("LoopOverflow")
                .AddColumn("Id", JetDatabase.ColInt32)
                .AddOverflowRow(1);
            var built = builder.Build();
            var ovPage = built.Tables["LoopOverflow"].OverflowPages[0];
            var ovOff = (int)ovPage * 4096 + 0x0E;
            var entry = BinaryPrimitives.ReadUInt16LittleEndian(built.Bytes.AsSpan(ovOff, 2));
            BinaryPrimitives.WriteUInt16LittleEndian(built.Bytes.AsSpan(ovOff, 2), (ushort)(entry | 0x4000));
            var (key, _, _) = await ConvertRefusedAsync(WriteMdb("loop-overflow.mdb", built.Bytes));
            Assert.Equal("error.mdb_invalid", key);
        }

        // 4. Row offset pointing past the page / before row-offset table.
        {
            var builder = new JetTestDatabase();
            builder.AddTable("BadRow").AddColumn("Id", JetDatabase.ColInt32).AddRow(1);
            var built = builder.Build();
            var dataPage = built.Tables["BadRow"].DataPages[0];
            BinaryPrimitives.WriteUInt16LittleEndian(built.Bytes.AsSpan((int)dataPage * 4096 + 0x0E, 2), 0x0002);
            var (key, _, _) = await ConvertRefusedAsync(WriteMdb("bad-row.mdb", built.Bytes));
            Assert.Equal("error.mdb_invalid", key);
        }

        // 5. Column fixed offset pointing past the row end.
        {
            var builder = new JetTestDatabase();
            builder.AddTable("BadCol").AddColumn("Id", JetDatabase.ColInt32).AddRow(1);
            var built = builder.Build();
            var tdefPage = built.Tables["BadCol"].TdefPage;
            BinaryPrimitives.WriteUInt16LittleEndian(built.Bytes.AsSpan((int)tdefPage * 4096 + 0x3F + 21, 2), 500);
            var (key, _, _) = await ConvertRefusedAsync(WriteMdb("bad-col.mdb", built.Bytes));
            Assert.Equal("error.mdb_invalid", key);
        }
    }

    [Fact]
    public void Existing_output_survives_a_mid_export_cap_failure_and_leaves_no_temp_file()
    {
        var builder = new JetTestDatabase();
        var t = builder.AddTable("BigTable")
            .AddColumn("Id", JetDatabase.ColInt32)
            .AddColumn("Text", JetDatabase.ColText);
        for (var i = 0; i < 20; i++)
            t.AddRow(i, $"Row payload number {i} with enough characters to exceed a small cap");

        var dir = fx.NewFolder();
        var mdbPath = Path.Combine(dir, "big.mdb");
        File.WriteAllBytes(mdbPath, builder.Build().Bytes);

        var outputPath = Path.Combine(dir, "big.json");
        var sentinel = "{\"keep\": true}\n"u8.ToArray();
        File.WriteAllBytes(outputPath, sentinel);

        // Fail mid-export on MaxTotalOutputBytes (temp file already written to).
        var ex = Assert.Throws<ConversionRefusedException>(() =>
            JetDatabase.ExportToJson(mdbPath, outputPath, limits: new JetLimits { MaxTotalOutputBytes = 128 }, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("error.document_too_large", ex.ErrorKey);
        Assert.Equal(sentinel, File.ReadAllBytes(outputPath));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));

        // Also check page budget enforcement.
        var pageEx = Assert.Throws<ConversionRefusedException>(() =>
            JetDatabase.ExportToJson(mdbPath, outputPath, limits: new JetLimits { MaxPagesRead = 2 }, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("error.document_too_large", pageEx.ErrorKey);
        Assert.Equal(sentinel, File.ReadAllBytes(outputPath));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public void Output_limit_stops_a_table_while_its_rows_are_written()
    {
        var builder = new JetTestDatabase();
        var t = builder.AddTable("Wide", maxRowsPerPage: 20).AddColumn("Text", JetDatabase.ColText);
        for (var i = 0; i < 100; i++)
            t.AddRow($"Row payload number {i}");
        var dir = fx.NewFolder();
        var mdbPath = Path.Combine(dir, "wide.mdb");
        File.WriteAllBytes(mdbPath, builder.Build().Bytes);

        // Both limits are passed by this table. Were it held in memory up to its end, the row limit would come first.
        var limits = new JetLimits { MaxTotalOutputBytes = 1024, FlushBytes = 256, MaxRowsPerTable = 90 };
        var ex = Assert.Throws<ConversionRefusedException>(() =>
            JetDatabase.ExportToJson(mdbPath, Path.Combine(dir, "wide.json"), limits: limits, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("error.document_too_large", ex.ErrorKey);
        Assert.DoesNotContain("rows", ex.Detail, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public async Task Usage_map_naming_a_page_without_rows_keeps_the_rest()
    {
        var builder = new JetTestDatabase();
        builder.AddTable("Items").AddColumn("Id", JetDatabase.ColInt32).AddRow(1).AddRow(2);
        builder.AddTable("Empty").AddColumn("Id", JetDatabase.ColInt32);
        var built = builder.Build();

        // "Items" and then MSysObjects itself: the map also names the page before the data page, a table definition.
        var items = built.Tables["Items"];
        AddPageBefore(items.UsageMapRow, items.DataPages[0]);
        AddPageBefore(built.Tables["Empty"].UsageMapRow + 1, built.MSysObjectsDataPage);

        var jsonPath = await ConvertOkAsync(WriteMdb("items.mdb", built.Bytes));
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath, TestContext.Current.CancellationToken));
        Assert.Equal([1, 2], doc.RootElement.GetProperty("Items").EnumerateArray().Select(r => r.GetProperty("Id").GetInt32()).ToArray());
        Assert.Equal(0, doc.RootElement.GetProperty("Empty").GetArrayLength());

        void AddPageBefore(int mapRow, uint dataPage)
        {
            Assert.Equal(0x02, built.Bytes[(int)(dataPage - 1) * 4096]);
            var mapPage = (int)items.UsageMapPage * 4096;
            var map = mapPage + (BinaryPrimitives.ReadUInt16LittleEndian(built.Bytes.AsSpan(mapPage + 0x0E + mapRow * 2, 2)) & 0x1FFF);
            BinaryPrimitives.WriteUInt32LittleEndian(built.Bytes.AsSpan(map + 1, 4), dataPage - 1);
            built.Bytes[map + 5] = 0b11;
        }
    }

    [Fact]
    public async Task Mdb_reaches_yaml_through_json_automatically()
    {
        var builder = new JetTestDatabase();
        builder.AddTable("Items")
            .AddColumn("Id", JetDatabase.ColInt32)
            .AddColumn("Name", JetDatabase.ColText)
            .AddRow(1, "Widget");

        var mdbPath = WriteMdb("items.mdb", builder.Build().Bytes);
        var yamlPath = await ConvertOkAsync(mdbPath, "yaml");
        var yaml = await File.ReadAllTextAsync(yamlPath, TestContext.Current.CancellationToken);
        Assert.Contains("Items:", yaml, StringComparison.Ordinal);
        Assert.Contains("Widget", yaml, StringComparison.Ordinal);
    }
}
