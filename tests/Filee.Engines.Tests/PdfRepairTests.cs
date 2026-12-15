using System.Text;
using Filee.Core.Presets;
using Filee.Engines.Pdf;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

/// <summary>
/// Issues #1175 (an object closed by one ">>" too many) and #1945 (a classic trailer "/Info" pointing at a missing
/// object or wrong generation).
/// </summary>
public class PdfRepairTests
{
    private const string Catalog = "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n";
    private const string DamagedCatalog = "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\n>>\nendobj\n";

    /// <summary>A one-page PDF with a classic xref table that lists the objects in <paramref name="extra"/> after the four it has.</summary>
    private static byte[] Pdf(string catalog, params string[] extra)
    {
        const string content = "0 0 100 100 re f";
        string[] bodies =
        [
            catalog,
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R >>\nendobj\n",
            $"4 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n",
            .. extra,
        ];

        var text = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        foreach (var body in bodies)
        {
            offsets.Add(text.Length);
            text.Append(body);
        }

        var xref = text.Length;
        text.Append("xref\n0 ").Append(bodies.Length + 1).Append('\n');
        text.Append("0000000000 65535 f\r\n");
        foreach (var offset in offsets)
            text.Append($"{offset:D10} 00000 n\r\n");
        text.Append($"trailer\n<< /Size {bodies.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(text.ToString());
    }

    private static byte[] DamagedPdf() => Pdf(DamagedCatalog);

    private static string Latin1(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    /// <summary>Writes a real password-protected PDF (PDFsharp's own encryption) to <paramref name="path"/>.</summary>
    private static void WritePasswordProtectedPdf(string path)
    {
        using var document = new PdfDocument();
        document.AddPage();
        document.SecuritySettings.UserPassword = "user-secret";
        document.SecuritySettings.OwnerPassword = "owner-secret";
        document.Save(path);
    }

    private static string TempPdf() => Path.Combine(Path.GetTempPath(), $"filee-test-{Guid.NewGuid():N}.pdf");

    [Fact]
    public void Repair_overwrites_the_surplus_close_and_moves_nothing()
    {
        var damaged = DamagedPdf();
        var repaired = PdfRepair.Repair(damaged, TestContext.Current.CancellationToken);

        Assert.NotNull(repaired);
        Assert.Equal(damaged.Length, repaired.Length); // same length, so the file's own xref table stays valid
        using var document = PdfReader.Open(new MemoryStream(repaired), PdfDocumentOpenMode.Import);
        Assert.Equal(1, document.PageCount);
    }

    [Fact]
    public void Repair_leaves_a_file_without_damage_as_it_is()
    {
        Assert.Null(PdfRepair.Repair(Pdf(Catalog), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Repair_does_not_count_close_marks_inside_a_string()
    {
        const string bookmark = "5 0 obj\n<< /Title (Part A >> Part B) /Parent 2 0 R >>\nendobj\n";

        Assert.Null(PdfRepair.Repair(Pdf(Catalog, bookmark), TestContext.Current.CancellationToken));

        var repaired = PdfRepair.Repair(Pdf(DamagedCatalog, bookmark), TestContext.Current.CancellationToken);
        Assert.NotNull(repaired);
        Assert.Contains("(Part A >> Part B)", Latin1(repaired), StringComparison.Ordinal);
    }

    [Fact]
    public void Repair_only_looks_at_objects_the_xref_table_lists()
    {
        // an attached file inside a stream holds text that looks like a damaged object, but the xref table does not list it
        const string inner = "7 0 obj\n<< /A 1 >>\n>>\nendobj\n";
        var attached = $"5 0 obj\n<< /Length {inner.Length} >>\nstream\n{inner}\nendstream\nendobj\n";

        var repaired = PdfRepair.Repair(Pdf(DamagedCatalog, attached), TestContext.Current.CancellationToken);

        Assert.NotNull(repaired);
        Assert.Contains(inner, Latin1(repaired), StringComparison.Ordinal);
    }

    [Fact]
    public void Repair_gives_up_on_a_truncated_file()
    {
        var damaged = DamagedPdf();
        Assert.Null(PdfRepair.Repair(damaged[..(damaged.Length / 2)], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Merge_takes_the_damaged_pdf()
    {
        var damaged = TempPdf();
        var output = TempPdf();
        try
        {
            await File.WriteAllBytesAsync(damaged, DamagedPdf(), TestContext.Current.CancellationToken);
            await new PdfSharpConverter().MergeAsync(
                [new(damaged, Path.GetFileName(damaged)), new(damaged, Path.GetFileName(damaged))],
                output, false, null, TestContext.Current.CancellationToken);

            using var merged = PdfReader.Open(output, PdfDocumentOpenMode.Import);
            Assert.Equal(2, merged.PageCount);
        }
        finally
        {
            File.Delete(damaged);
            File.Delete(output);
        }
    }

    [Fact]
    public void Pages_per_sheet_takes_the_damaged_pdf()
    {
        var damaged = TempPdf();
        var output = TempPdf();
        try
        {
            File.WriteAllBytes(damaged, DamagedPdf());
            PdfSheets.Write(damaged, output, new PdfOptions { PagesPerSheet = 2 }, null, TestContext.Current.CancellationToken);

            using var sheets = PdfReader.Open(output, PdfDocumentOpenMode.Import);
            Assert.Equal(1, sheets.PageCount);
        }
        finally
        {
            File.Delete(damaged);
            File.Delete(output);
        }
    }

    [Fact]
    public void A_healthy_file_stays_as_it_is_even_with_an_attached_pdf_that_has_a_lone_CR()
    {
        // an uncompressed attached PDF whose "stream" keyword is followed by a bare CR
        var attached = Encoding.Latin1.GetBytes("%PDF-1.4\r1 0 obj\r<< /Length 3 >>\rstream\rabc\rendstream\rendobj\r");
        var path = TempPdf();
        try
        {
            using (var document = new PdfDocument())
            {
                for (var i = 0; i < 3; i++)
                    document.AddPage();
                var file = new PdfDictionary(document);
                file.CreateStream(attached);
                document.Internals.AddObject(file);
                document.Internals.Catalog.Elements.Add("/Attached", file.Reference!);
                document.Save(path);
            }

            Assert.Null(PdfRepair.Repair(File.ReadAllBytes(path), TestContext.Current.CancellationToken));
            using var opened = PdfSharpConverter.Open(path, PdfDocumentOpenMode.Import, TestContext.Current.CancellationToken);
            Assert.Equal(3, opened.PageCount);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_password_protected_pdf_is_reported_and_not_repaired()
    {
        var path = TempPdf();
        try
        {
            WritePasswordProtectedPdf(path);

            Assert.Null(PdfRepair.Repair(File.ReadAllBytes(path), TestContext.Current.CancellationToken));
            Assert.Throws<InvalidOperationException>(() => PdfSharpConverter.Open(path, PdfDocumentOpenMode.Import, TestContext.Current.CancellationToken));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Pages_per_sheet_reports_a_password_protected_pdf_as_the_other_pdf_tools_do()
    {
        var path = TempPdf();
        var output = TempPdf();
        try
        {
            WritePasswordProtectedPdf(path);

            var error = Assert.Throws<InvalidOperationException>(() =>
                PdfSheets.Write(path, output, new PdfOptions { PagesPerSheet = 2 }, null, TestContext.Current.CancellationToken));

            Assert.Equal(PdfDocumentReader.PasswordProtected().Message, error.Message);
            Assert.False(File.Exists(output));
        }
        finally
        {
            File.Delete(path);
            File.Delete(output);
        }
    }

    [Fact]
    public void Repair_mends_a_damaged_bookmark_whose_title_has_the_word_stream_in_it()
    {
        // "stream" inside a string is not a stream keyword: the object has no stream, so its surplus ">>" is mended
        const string bookmark = "5 0 obj\n<< /Title (Upstream plan) /Parent 2 0 R >>\n>>\nendobj\n";
        var damaged = Pdf(Catalog, bookmark);

        var repaired = PdfRepair.Repair(damaged, TestContext.Current.CancellationToken);

        Assert.NotNull(repaired);
        Assert.Equal(damaged.Length, repaired.Length);
        var text = Latin1(repaired);
        Assert.Contains("(Upstream plan)", text, StringComparison.Ordinal);
        Assert.DoesNotContain(">>\n>>\nendobj", text, StringComparison.Ordinal);
        using var document = PdfReader.Open(new MemoryStream(repaired), PdfDocumentOpenMode.Import);
        Assert.Equal(1, document.PageCount);
    }

    [Fact]
    public void Repair_leaves_an_object_with_a_stream_alone()
    {
        // a real "stream" keyword: the object is not judged, even though its dictionary has a ">>" too many
        const string data = "abc";
        var withStream = $"5 0 obj\n<< /Length {data.Length} >>\n>>\nstream\n{data}\nendstream\nendobj\n";

        Assert.Null(PdfRepair.Repair(Pdf(Catalog, withStream), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("stream \nabc>>\nendstream")] // a space before the line end
    [InlineData("stream abc>>\nendstream")] // no line end at all
    public void Repair_leaves_a_stream_alone_when_its_keyword_is_written_loosely(string stream)
    {
        // what the stream holds must never be counted, or the ">>" in its data is overwritten
        var withStream = $"5 0 obj\n<< /Length 5 >>\n{stream}\nendobj\n";

        Assert.Null(PdfRepair.Repair(Pdf(Catalog, withStream), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Repair_can_be_cancelled_on_a_file_with_many_objects()
    {
        // 20,000 listed objects that never end: the repair gives up on them, and a cancelled token stops it
        var objects = Enumerable.Range(5, 20_000).Select(n => $"{n} 0 obj\n<< /A 1 >>\n").ToArray();
        var pdf = Pdf(Catalog, objects);

        Assert.Null(PdfRepair.Repair(pdf, TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => PdfRepair.Repair(pdf, new CancellationToken(canceled: true)));
    }

    [Fact]
    public void Open_hands_back_the_mended_bytes_only_for_a_file_PDFsharp_refused()
    {
        var damaged = TempPdf();
        var healthy = TempPdf();
        try
        {
            File.WriteAllBytes(damaged, DamagedPdf());
            File.WriteAllBytes(healthy, Pdf(Catalog));

            using (var document = PdfSharpConverter.Open(damaged, PdfDocumentOpenMode.Import, out var mended, TestContext.Current.CancellationToken))
            {
                Assert.NotNull(mended);
                Assert.Equal(1, document.PageCount);
            }
            using (var document = PdfSharpConverter.Open(healthy, PdfDocumentOpenMode.Import, out var mended, TestContext.Current.CancellationToken))
            {
                Assert.Null(mended);
                Assert.Equal(1, document.PageCount);
            }
        }
        finally
        {
            File.Delete(damaged);
            File.Delete(healthy);
        }
    }

    private static byte[] PdfWithTrailerInfo(string infoRef, params (int Number, string Body)[] extra)
    {
        const string content = "0 0 100 100 re f";
        (int Number, string Body)[] bodies =
        [
            (1, Catalog),
            (2, "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n"),
            (3, "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R >>\nendobj\n"),
            (4, $"4 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n"),
            .. extra,
        ];

        var text = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<(int Number, int Offset)>();
        foreach (var (number, body) in bodies)
        {
            offsets.Add((number, text.Length));
            text.Append(body);
        }

        var xref = text.Length;
        text.Append("xref\n0 5\n");
        text.Append("0000000000 65535 f\r\n");
        for (var i = 0; i < 4; i++)
            text.Append($"{offsets[i].Offset:D10} 00000 n\r\n");
        for (var i = 4; i < offsets.Count; i++)
            text.Append($"{offsets[i].Number} 1\n{offsets[i].Offset:D10} 00000 n\r\n");

        var size = offsets.Max(o => o.Number) + 1;
        text.Append($"trailer\n<< /Size {size} /Root 1 0 R /Info {infoRef} >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(text.ToString());
    }

    private readonly record struct XrefEntry(int Number, byte Type, int Field2, int Field3);

    private static byte[] XrefStreamPdf(string infoRef, (int Number, string Body)[]? extraObjects = null, XrefEntry[]? extraEntries = null)
    {
        const string content = "0 0 100 100 re f";
        (int Number, string Body)[] bodies =
        [
            (1, Catalog),
            (2, "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n"),
            (3, "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R >>\nendobj\n"),
            (4, $"4 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n"),
            .. extraObjects ?? [],
        ];

        using var ms = new MemoryStream();
        void WriteAscii(string s) => ms.Write(Encoding.Latin1.GetBytes(s));

        WriteAscii("%PDF-1.5\n");
        var entries = new Dictionary<int, (byte Type, int Field2, int Field3)>
        {
            [0] = (0, 0, 0xFFFF),
        };
        foreach (var (number, body) in bodies)
        {
            entries[number] = (1, (int)ms.Position, 0);
            WriteAscii(body);
        }
        foreach (var entry in extraEntries ?? [])
            entries[entry.Number] = (entry.Type, entry.Field2, entry.Field3);

        var xrefNumber = entries.Keys.Max() + 1;
        var xrefOffset = (int)ms.Position;
        entries[xrefNumber] = (1, xrefOffset, 0);

        var entryCount = xrefNumber + 1;
        var streamData = new byte[entryCount * 7];
        for (var i = 0; i < entryCount; i++)
        {
            var (type, field2, field3) = entries.GetValueOrDefault(i, ((byte)0, 0, 0));
            var pos = i * 7;
            streamData[pos] = type;
            streamData[pos + 1] = (byte)(field2 >> 24);
            streamData[pos + 2] = (byte)(field2 >> 16);
            streamData[pos + 3] = (byte)(field2 >> 8);
            streamData[pos + 4] = (byte)field2;
            streamData[pos + 5] = (byte)(field3 >> 8);
            streamData[pos + 6] = (byte)field3;
        }

        WriteAscii($"{xrefNumber} 0 obj\n<< /Type /XRef /Size {entryCount} /W [1 4 2] /Root 1 0 R /Info {infoRef} /Length {streamData.Length} >>\nstream\n");
        ms.Write(streamData);
        WriteAscii($"\nendstream\nendobj\nstartxref\n{xrefOffset}\n%%EOF\n");
        return ms.ToArray();
    }

    private static string ObjectStream(int number, string header, string body)
    {
        var data = header + body;
        return $"{number} 0 obj\n<< /Type /ObjStm /N 1 /First {header.Length} /Length {data.Length} >>\nstream\n{data}\nendstream\nendobj\n";
    }

    private static byte[] IncrementalPdf(string firstInfoRef, string secondInfoRef)
    {
        const string content = "0 0 100 100 re f";
        string[] bodies =
        [
            Catalog,
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R >>\nendobj\n",
            $"4 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n",
            "5 0 obj\n<< /Title (Invoice) >>\nendobj\n",
        ];

        var text = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        foreach (var body in bodies)
        {
            offsets.Add(text.Length);
            text.Append(body);
        }

        var firstXref = text.Length;
        text.Append("xref\n0 6\n");
        text.Append("0000000000 65535 f\r\n");
        foreach (var offset in offsets)
            text.Append($"{offset:D10} 00000 n\r\n");
        text.Append($"trailer\n<< /Size 6 /Root 1 0 R /Info {firstInfoRef} >>\nstartxref\n{firstXref}\n%%EOF\n");

        // Second revision updating object 5 and pointing /Prev at the first xref table
        var updatedInfoOffset = text.Length;
        text.Append("5 0 obj\n<< /Title (Updated invoice) >>\nendobj\n");
        var secondXref = text.Length;
        text.Append($"xref\n5 1\n{updatedInfoOffset:D10} 00000 n\r\n");
        text.Append($"trailer\n<< /Size 6 /Prev {firstXref} /Root 1 0 R /Info {secondInfoRef} >>\nstartxref\n{secondXref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(text.ToString());
    }

    [Fact]
    public void Repair_blanks_dangling_info_in_classic_trailer_and_opens()
    {
        var damaged = PdfWithTrailerInfo("9 0 R");

        var error = Assert.Throws<ArgumentNullException>(() =>
            PdfReader.Open(new MemoryStream(damaged), PdfDocumentOpenMode.Import));
        Assert.Contains("PdfTrailer.Finish", error.StackTrace, StringComparison.Ordinal);

        var repaired = PdfRepair.Repair(damaged, TestContext.Current.CancellationToken);
        Assert.NotNull(repaired);
        Assert.Equal(damaged.Length, repaired.Length);
        var text = Latin1(repaired);
        Assert.DoesNotContain("/Info 9 0 R", text, StringComparison.Ordinal);
        Assert.Contains("/Root 1 0 R", text, StringComparison.Ordinal);

        using (var document = PdfReader.Open(new MemoryStream(repaired), PdfDocumentOpenMode.Import))
            Assert.Equal(1, document.PageCount);

        var path = TempPdf();
        try
        {
            File.WriteAllBytes(path, damaged);
            using var opened = PdfSharpConverter.Open(path, PdfDocumentOpenMode.Import, out var mended, TestContext.Current.CancellationToken);
            Assert.NotNull(mended);
            Assert.Equal(1, opened.PageCount);
            Assert.Equal(damaged, File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Xref_stream_with_dangling_info_opens_without_repair()
    {
        var pdf = XrefStreamPdf("9 0 R");
        Assert.Null(PdfRepair.Repair(pdf, TestContext.Current.CancellationToken));

        var path = TempPdf();
        try
        {
            File.WriteAllBytes(path, pdf);
            using var opened = PdfSharpConverter.Open(path, PdfDocumentOpenMode.Import, out var mended, TestContext.Current.CancellationToken);
            Assert.Null(mended);
            Assert.Equal(1, opened.PageCount);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65535)]
    public void Xref_stream_with_free_in_range_info_opens_without_repair(int freeGeneration)
    {
        // /Info points at an in-range object (5 < /Size 7) marked free (type 0) and absent from the file.
        var pdf = XrefStreamPdf("5 0 R", extraEntries: [new XrefEntry(5, 0, 0, freeGeneration)]);
        Assert.Null(PdfRepair.Repair(pdf, TestContext.Current.CancellationToken));

        var path = TempPdf();
        try
        {
            File.WriteAllBytes(path, pdf);
            using var opened = PdfSharpConverter.Open(path, PdfDocumentOpenMode.Import, out var mended, TestContext.Current.CancellationToken);
            Assert.Null(mended);
            Assert.Equal(1, opened.PageCount);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Xref_stream_with_info_in_object_stream_opens_without_repair()
    {
        // /Info points at a compressed object (type 2) actually present in /Type /ObjStm object 5.
        var objStm = ObjectStream(5, "6 0 ", "<< /Title (StreamInfo) >>");
        var pdf = XrefStreamPdf("6 0 R", extraObjects: [(5, objStm)], extraEntries: [new XrefEntry(6, 2, 5, 0)]);
        Assert.Null(PdfRepair.Repair(pdf, TestContext.Current.CancellationToken));

        var path = TempPdf();
        try
        {
            File.WriteAllBytes(path, pdf);
            using var opened = PdfSharpConverter.Open(path, PdfDocumentOpenMode.Import, out var mended, TestContext.Current.CancellationToken);
            Assert.Null(mended);
            Assert.Equal(1, opened.PageCount);
            Assert.Equal("StreamInfo", opened.Info.Title);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(0)] // index 0 exists in the object stream, but holds object 7 rather than 6
    [InlineData(1)] // index 1 is out of range for /N 1
    public void Xref_stream_with_info_missing_from_object_stream_opens_without_repair(int objectStreamIndex)
    {
        var objStm = ObjectStream(5, "7 0 ", "<< /Title (Other) >>");
        var pdf = XrefStreamPdf(
            "6 0 R",
            extraObjects: [(5, objStm)],
            extraEntries: [new XrefEntry(6, 2, 5, objectStreamIndex), new XrefEntry(7, 2, 5, 0)]);
        Assert.Null(PdfRepair.Repair(pdf, TestContext.Current.CancellationToken));

        var path = TempPdf();
        try
        {
            File.WriteAllBytes(path, pdf);
            using var opened = PdfSharpConverter.Open(path, PdfDocumentOpenMode.Import, out var mended, TestContext.Current.CancellationToken);
            Assert.Null(mended);
            Assert.Equal(1, opened.PageCount);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Repair_leaves_info_alone_when_its_object_exists()
    {
        var classic = PdfWithTrailerInfo("5 0 R", (5, "5 0 obj\n<< /Title (Invoice) >>\nendobj\n"));
        Assert.Null(PdfRepair.Repair(classic, TestContext.Current.CancellationToken));

        using var document = PdfReader.Open(new MemoryStream(classic), PdfDocumentOpenMode.Import);
        Assert.Equal(1, document.PageCount);
        Assert.Equal("Invoice", document.Info.Title);
    }

    [Fact]
    public void Repair_blanks_info_when_object_exists_with_another_generation()
    {
        var damaged = PdfWithTrailerInfo("9 1 R", (9, "9 0 obj\n<< /Title (Old) >>\nendobj\n"));

        var error = Assert.Throws<ArgumentNullException>(() =>
            PdfReader.Open(new MemoryStream(damaged), PdfDocumentOpenMode.Import));
        Assert.Contains("PdfTrailer.Finish", error.StackTrace, StringComparison.Ordinal);

        var repaired = PdfRepair.Repair(damaged, TestContext.Current.CancellationToken);
        Assert.NotNull(repaired);
        Assert.Equal(damaged.Length, repaired.Length);
        Assert.DoesNotContain("/Info 9 1 R", Latin1(repaired), StringComparison.Ordinal);

        using var document = PdfReader.Open(new MemoryStream(repaired), PdfDocumentOpenMode.Import);
        Assert.Equal(1, document.PageCount);
    }

    [Theory]
    [InlineData("5 0 R", "9 0 R")]
    [InlineData("9 0 R", "5 0 R")]
    public void Repair_only_blanks_the_dangling_info_in_incremental_trailers(string firstInfo, string secondInfo)
    {
        var damaged = IncrementalPdf(firstInfo, secondInfo);

        var repaired = PdfRepair.Repair(damaged, TestContext.Current.CancellationToken);
        Assert.NotNull(repaired);
        Assert.Equal(damaged.Length, repaired.Length);

        var text = Latin1(repaired);
        Assert.DoesNotContain("/Info 9 0 R", text, StringComparison.Ordinal);
        Assert.Contains("/Info 5 0 R", text, StringComparison.Ordinal);

        using var document = PdfReader.Open(new MemoryStream(repaired), PdfDocumentOpenMode.Import);
        Assert.Equal(1, document.PageCount);
    }

    [Fact]
    public async Task Merge_takes_a_pdf_with_dangling_info()
    {
        var damaged = TempPdf();
        var output = TempPdf();
        try
        {
            await File.WriteAllBytesAsync(damaged, PdfWithTrailerInfo("9 0 R"), TestContext.Current.CancellationToken);
            await new PdfSharpConverter().MergeAsync(
                [new(damaged, Path.GetFileName(damaged)), new(damaged, Path.GetFileName(damaged))],
                output, false, null, TestContext.Current.CancellationToken);

            using var merged = PdfReader.Open(output, PdfDocumentOpenMode.Import);
            Assert.Equal(2, merged.PageCount);
        }
        finally
        {
            File.Delete(damaged);
            File.Delete(output);
        }
    }

    [Fact]
    public void Pages_per_sheet_takes_a_pdf_with_dangling_info()
    {
        var damaged = TempPdf();
        var output = TempPdf();
        try
        {
            File.WriteAllBytes(damaged, PdfWithTrailerInfo("9 0 R"));
            PdfSheets.Write(damaged, output, new PdfOptions { PagesPerSheet = 2 }, null, TestContext.Current.CancellationToken);

            using var sheets = PdfReader.Open(output, PdfDocumentOpenMode.Import);
            Assert.Equal(1, sheets.PageCount);
        }
        finally
        {
            File.Delete(damaged);
            File.Delete(output);
        }
    }
}
