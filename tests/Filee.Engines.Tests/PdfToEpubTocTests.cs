// PDF → EPUB table of contents from PDF bookmarks (#622): verifies bounded outline reading (cycles, depth, count),
// page-to-paragraph mapping, chapter splitting, nested nav.xhtml / toc.ncx, XML escaping and non-ASCII titles,
// fallback for PDFs without bookmarks, and byte-identical user PDF → TXT output.

using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Ebooks;
using Filee.Engines.Pdf;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

public class PdfToEpubTocTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private async Task<string> ConvertAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return job.Outputs.Single();
    }

    private static string BuildMultiPagePdf(string path, params string[][] pages)
    {
        var builder = new PdfBuilder();
        var regular = builder.Font();
        foreach (var paragraphs in pages)
        {
            builder.NewPage();
            var y = 80.0;
            foreach (var paragraph in paragraphs)
            {
                y = builder.Paragraph(paragraph, 11, regular, 54, y, 480, 14) + 18;
            }
        }
        return builder.Save(path);
    }

    private static PdfDictionary AddObject(PdfDocument document)
    {
        var dict = new PdfDictionary(document);
        document.Internals.AddObject(dict);
        return dict;
    }

    private static PdfArray PageDest(PdfDocument document, int pageIndex)
    {
        var array = new PdfArray(document);
        array.Elements.Add(document.Pages[pageIndex].Reference!);
        array.Elements.Add(new PdfName("/Fit"));
        return array;
    }

    private static PdfDictionary MakeBookmark(PdfDocument document, string title, PdfItem? dest = null, PdfDictionary? action = null)
    {
        var item = AddObject(document);
        item.Elements["/Title"] = new PdfString(title, PdfStringEncoding.Unicode);
        if (dest is not null)
            item.Elements["/Dest"] = dest;
        if (action is not null)
            item.Elements["/A"] = action;
        return item;
    }

    private static void LinkChildren(PdfDictionary parent, params PdfDictionary[] children)
    {
        if (children.Length == 0)
            return;
        parent.Elements["/First"] = children[0].Reference;
        parent.Elements["/Last"] = children[^1].Reference;
        for (var i = 0; i < children.Length; i++)
        {
            children[i].Elements["/Parent"] = parent.Reference;
            if (i > 0)
                children[i].Elements["/Prev"] = children[i - 1].Reference;
            if (i + 1 < children.Length)
                children[i].Elements["/Next"] = children[i + 1].Reference;
        }
    }

    private static void WithOutlines(string pdfPath, Action<PdfDocument, PdfDictionary> build)
    {
        using var document = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Modify);
        var root = AddObject(document);
        root.Elements["/Type"] = new PdfName("/Outlines");
        build(document, root);
        document.Internals.Catalog.Elements["/Outlines"] = root.Reference;
        PdfSharpConverter.SaveDated(document, pdfPath);
    }

    private sealed record NavEntry(int Level, string Title, string Href);

    private static List<NavEntry> ReadNav(ZipArchive zip)
    {
        var navDoc = XDocument.Load(zip.GetEntry("OEBPS/nav.xhtml")!.Open());
        var nav = navDoc.Descendants().Single(e => e.Name.LocalName == "nav");
        var result = new List<NavEntry>();

        void WalkOl(XElement ol, int level)
        {
            foreach (var li in ol.Elements().Where(e => e.Name.LocalName == "li"))
            {
                var a = li.Elements().Single(e => e.Name.LocalName == "a");
                result.Add(new NavEntry(level, a.Value, a.Attribute("href")!.Value));
                foreach (var childOl in li.Elements().Where(e => e.Name.LocalName == "ol"))
                    WalkOl(childOl, level + 1);
            }
        }

        WalkOl(nav.Elements().Single(e => e.Name.LocalName == "ol"), 1);
        return result;
    }

    private static List<NavEntry> ReadNcx(ZipArchive zip)
    {
        var ncxDoc = XDocument.Load(zip.GetEntry("OEBPS/toc.ncx")!.Open());
        var navMap = ncxDoc.Descendants().Single(e => e.Name.LocalName == "navMap");
        var result = new List<NavEntry>();

        void WalkPoints(XElement container, int level)
        {
            foreach (var point in container.Elements().Where(e => e.Name.LocalName == "navPoint"))
            {
                var title = point.Elements().Single(e => e.Name.LocalName == "navLabel")
                    .Elements().Single(e => e.Name.LocalName == "text").Value;
                var href = point.Elements().Single(e => e.Name.LocalName == "content").Attribute("src")!.Value;
                result.Add(new NavEntry(level, title, href));
                WalkPoints(point, level + 1);
            }
        }

        WalkPoints(navMap, 1);
        return result;
    }

    private static string TargetParagraphText(ZipArchive zip, string href)
    {
        var parts = href.Split('#');
        Assert.Equal(2, parts.Length);
        var entry = zip.GetEntry("OEBPS/" + parts[0]);
        Assert.NotNull(entry);
        var doc = XDocument.Load(entry!.Open());
        var anchor = doc.Descendants().SingleOrDefault(e => e.Attribute("id")?.Value == parts[1]);
        Assert.NotNull(anchor);
        return anchor!.Parent!.Value;
    }

    private static int AnchorCount(ZipArchive zip, string href)
    {
        var parts = href.Split('#');
        Assert.Equal(2, parts.Length);
        var entry = zip.GetEntry("OEBPS/" + parts[0]);
        Assert.NotNull(entry);
        var doc = XDocument.Load(entry!.Open());
        return doc.Descendants().Count(e => e.Attribute("id")?.Value == parts[1]);
    }

    private static List<string> ChapterFiles(ZipArchive zip) =>
        zip.Entries.Select(e => e.FullName)
            .Where(name => name.StartsWith("OEBPS/ch", StringComparison.Ordinal) && name.EndsWith(".xhtml", StringComparison.Ordinal))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

    [Fact]
    public async Task Multi_page_pdf_with_two_level_outline_builds_nested_epub_toc_and_splits_chapters()
    {
        var dir = fx.NewFolder();
        var pdf = BuildMultiPagePdf(
            Path.Combine(dir, "book.pdf"),
            ["Page one opens the first chapter with introductory narrative.", "Additional context on page one."],
            ["Page two discusses section one point one in detail.", "More remarks on page two."],
            ["Page three covers section one point two and examples."],
            ["Page four begins the second chapter with fresh material.", "Supporting paragraph on page four."],
            ["Page five dives into section two point one via named destination."]);

        const string ch1Title = "第一章 <引论 & 概览> \"开始\"";
        const string sec11Title = "1.1 Background & Notes";
        const string sec12Title = "1.2 Summary";
        const string ch2Title = "第二章 <进阶>";
        const string sec21Title = "2.1 Named Dest <A&B>";

        WithOutlines(pdf, (doc, root) =>
        {
            // Add a named destination in /Names /Dests pointing to page 5 (index 4).
            var pairs = new PdfArray(doc);
            pairs.Elements.Add(new PdfString("sec21"));
            pairs.Elements.Add(PageDest(doc, 4));
            var tree = new PdfDictionary(doc);
            tree.Elements["/Names"] = pairs;
            var names = new PdfDictionary(doc);
            names.Elements["/Dests"] = tree;
            doc.Internals.Catalog.Elements["/Names"] = names;

            // Add a legacy named destination in /Dests pointing to page 3 (index 2).
            var legacy = new PdfDictionary(doc);
            legacy.Elements["/sec12"] = PageDest(doc, 2);
            doc.Internals.Catalog.Elements["/Dests"] = legacy;

            var ch1 = MakeBookmark(doc, ch1Title, PageDest(doc, 0));
            var s11 = MakeBookmark(doc, sec11Title, PageDest(doc, 1));
            var s12 = MakeBookmark(doc, sec12Title, new PdfName("/sec12"));
            LinkChildren(ch1, s11, s12);

            var ch2 = MakeBookmark(doc, ch2Title, PageDest(doc, 3));
            var goTo = new PdfDictionary(doc);
            goTo.Elements["/S"] = new PdfName("/GoTo");
            goTo.Elements["/D"] = new PdfString("sec21");
            var s21 = MakeBookmark(doc, sec21Title, action: goTo);
            LinkChildren(ch2, s21);

            LinkChildren(root, ch1, ch2);
        });

        var epub = await ConvertAsync(pdf, "epub");
        var package = EpubAssert.Valid(epub);
        Assert.Equal(2, package.Chapters); // split at the two top-level bookmarks

        using var zip = ZipFile.OpenRead(epub);
        Assert.Equal(["OEBPS/ch001.xhtml", "OEBPS/ch002.xhtml"], ChapterFiles(zip));

        // Raw XML must properly escape <&>" in nav.xhtml.
        using (var navStream = new StreamReader(zip.GetEntry("OEBPS/nav.xhtml")!.Open(), Encoding.UTF8))
        {
            var rawNav = await navStream.ReadToEndAsync(TestContext.Current.CancellationToken);
            Assert.Contains("第一章 &lt;引论 &amp; 概览&gt; &quot;开始&quot;", rawNav);
        }

        var nav = ReadNav(zip);
        var ncx = ReadNcx(zip);
        Assert.Equal(nav, ncx);

        Assert.Equal(
            [
                (1, ch1Title),
                (2, sec11Title),
                (2, sec12Title),
                (1, ch2Title),
                (2, sec21Title),
            ],
            nav.Select(e => (e.Level, e.Title)));

        // Top-level entries land in ch001 / ch002; second-level entries stay in their parent chapter file.
        Assert.StartsWith("ch001.xhtml#", nav[0].Href);
        Assert.StartsWith("ch001.xhtml#", nav[1].Href);
        Assert.StartsWith("ch001.xhtml#", nav[2].Href);
        Assert.StartsWith("ch002.xhtml#", nav[3].Href);
        Assert.StartsWith("ch002.xhtml#", nav[4].Href);

        // Each TOC link resolves to the exact paragraph that starts that page.
        Assert.StartsWith("Page one opens", TargetParagraphText(zip, nav[0].Href));
        Assert.StartsWith("Page two discusses", TargetParagraphText(zip, nav[1].Href));
        Assert.StartsWith("Page three covers", TargetParagraphText(zip, nav[2].Href));
        Assert.StartsWith("Page four begins", TargetParagraphText(zip, nav[3].Href));
        Assert.StartsWith("Page five dives", TargetParagraphText(zip, nav[4].Href));
    }

    [Fact]
    public async Task Cyclic_outline_does_not_crash_and_keeps_valid_entries()
    {
        var dir = fx.NewFolder();
        var pdf = BuildMultiPagePdf(
            Path.Combine(dir, "cyclic.pdf"),
            ["First page body paragraph."],
            ["Second page body paragraph."],
            ["Third page body paragraph."]);

        WithOutlines(pdf, (doc, root) =>
        {
            var a = MakeBookmark(doc, "Chapter A", PageDest(doc, 0));
            var b = MakeBookmark(doc, "Chapter B", PageDest(doc, 1));
            var c = MakeBookmark(doc, "Child C", PageDest(doc, 2));
            LinkChildren(root, a, b);
            // Introduce both a sibling cycle (b -> a) and a descendant cycle (a -> c -> a).
            b.Elements["/Next"] = a.Reference;
            a.Elements["/First"] = c.Reference;
            a.Elements["/Last"] = c.Reference;
            c.Elements["/First"] = a.Reference;
            c.Elements["/Next"] = c.Reference; // self-loop on /Next
        });

        var entries = PdfOutlineReader.Read(pdf, TestContext.Current.CancellationToken);
        Assert.Equal([("Chapter A", 1, 0), ("Child C", 2, 2), ("Chapter B", 1, 1)],
            entries.Select(e => (e.Title, e.Depth, e.PageIndex)));

        var epub = await ConvertAsync(pdf, "epub");
        EpubAssert.Valid(epub);
        using var zip = ZipFile.OpenRead(epub);
        Assert.Equal([("Chapter A", 1), ("Child C", 2), ("Chapter B", 1)],
            ReadNav(zip).Select(e => (e.Title, e.Level)));
    }

    [Fact]
    public async Task Very_deep_and_huge_outlines_respect_reader_limits_and_share_anchors()
    {
        var dir = fx.NewFolder();
        var pdf = BuildMultiPagePdf(
            Path.Combine(dir, "deep.pdf"),
            ["Paragraph one on page one.", "Paragraph two on page one."],
            ["Paragraph three on page two."]);

        // Build a 100-level deep outline chain (exceeds default OutlineDepth = 64).
        WithOutlines(pdf, (doc, root) =>
        {
            PdfDictionary? prev = null;
            for (var i = 0; i < 100; i++)
            {
                var node = MakeBookmark(doc, $"Depth {i + 1}", PageDest(doc, i % 2));
                if (prev is null)
                    LinkChildren(root, node);
                else
                    LinkChildren(prev, node);
                prev = node;
            }
        });

        var readDefault = PdfOutlineReader.Read(pdf, TestContext.Current.CancellationToken);
        Assert.Equal(64, readDefault.Count);
        Assert.Equal(64, readDefault.Max(e => e.Depth));

        var readTight = PdfOutlineReader.Read(pdf, TestContext.Current.CancellationToken,
            new PdfMergeStructure.Limits { OutlineItems = 15, OutlineDepth = 10 });
        Assert.Equal(10, readTight.Count);

        // Build a flat 80-item outline and verify OutlineItems limit + entries targeting the same paragraph share anchors.
        var manyPdf = BuildMultiPagePdf(
            Path.Combine(dir, "many.pdf"),
            ["Only paragraph on page one."],
            ["Only paragraph on page two."],
            ["Only paragraph on page three."]);
        WithOutlines(manyPdf, (doc, root) =>
        {
            var nodes = Enumerable.Range(0, 80)
                .Select(i => MakeBookmark(doc, $"Entry {i + 1}", PageDest(doc, i % 3)))
                .ToArray();
            LinkChildren(root, nodes);
        });

        var limited = PdfOutlineReader.Read(manyPdf, TestContext.Current.CancellationToken,
            new PdfMergeStructure.Limits { OutlineItems = 25 });
        Assert.Equal(25, limited.Count);

        var epub = await ConvertAsync(manyPdf, "epub");
        EpubAssert.Valid(epub);
        using var zip = ZipFile.OpenRead(epub);
        var nav = ReadNav(zip);
        Assert.Equal(80, nav.Count);
        Assert.Equal(Enumerable.Range(1, 80).Select(i => $"Entry {i}"), nav.Select(e => e.Title));
        Assert.Equal(3, nav.Select(e => e.Href).Distinct().Count());
        Assert.Equal(3, ChapterFiles(zip).Count);
        foreach (var href in nav.Select(e => e.Href).Distinct())
            Assert.Equal(1, AnchorCount(zip, href));
    }

    [Fact]
    public async Task Missing_pages_empty_titles_duplicate_titles_two_bookmarks_on_one_page_and_first_page_bookmark()
    {
        var dir = fx.NewFolder();
        var pdf = BuildMultiPagePdf(
            Path.Combine(dir, "edge-cases.pdf"),
            ["Opening paragraph on page one."],
            ["Alpha Topic", "Alpha body details.", "Beta Topic", "Beta body details."],
            ["Unmatched first paragraph on page three.", "Unmatched second paragraph on page three."],
            ["Summary", "Closing notes on page four."],
            []); // blank trailing page beyond all text

        WithOutlines(pdf, (doc, root) =>
        {
            // Bookmark on first page (index 0).
            var first = MakeBookmark(doc, "Preface", PageDest(doc, 0));

            // Missing destination (no /Dest) with a valid child — child should survive with normalized level.
            var missingDestParent = MakeBookmark(doc, "Grouping Without Dest");
            var alpha = MakeBookmark(doc, "Alpha Topic", PageDest(doc, 1));
            var beta = MakeBookmark(doc, "Beta Topic", PageDest(doc, 1));
            LinkChildren(missingDestParent, alpha, beta);

            // Missing page (unresolved indirect object, unknown named dest, and external URI action).
            var danglingRef = AddObject(doc);
            var badDest = new PdfArray(doc);
            badDest.Elements.Add(danglingRef.Reference!);
            badDest.Elements.Add(new PdfName("/Fit"));
            var missingPage = MakeBookmark(doc, "Deleted Page", badDest);
            var unknownNamed = MakeBookmark(doc, "Unknown Named", new PdfString("does-not-exist"));
            var uriAction = new PdfDictionary(doc);
            uriAction.Elements["/S"] = new PdfName("/URI");
            uriAction.Elements["/URI"] = new PdfString("https://example.org");
            var external = MakeBookmark(doc, "External Link", action: uriAction);

            // Empty / whitespace-only title should be dropped.
            var emptyTitle = MakeBookmark(doc, "   ", PageDest(doc, 2));

            // Two bookmarks on page 3 (index 2) whose titles do not match distinct paragraphs -> both kept, sharing an anchor.
            var sameParaA = MakeBookmark(doc, "Duplicate Target A", PageDest(doc, 2));
            var sameParaB = MakeBookmark(doc, "Duplicate Target B", PageDest(doc, 2));

            // Duplicate title on a different page (same title "Preface" reused on page 4 -> both kept with distinct anchors).
            var dupTitle = MakeBookmark(doc, "Preface", PageDest(doc, 3));

            // Bookmark pointing to blank trailing page (index 4) beyond all text -> dropped.
            var beyondText = MakeBookmark(doc, "Blank Trailing Page", PageDest(doc, 4));

            LinkChildren(root, first, missingDestParent, missingPage, unknownNamed, external, emptyTitle, sameParaA, sameParaB, dupTitle, beyondText);
        });

        var epub = await ConvertAsync(pdf, "epub");
        EpubAssert.Valid(epub);

        using var zip = ZipFile.OpenRead(epub);
        var nav = ReadNav(zip);
        Assert.Equal(
            [
                (1, "Preface"),
                (1, "Alpha Topic"),
                (1, "Beta Topic"),
                (1, "Duplicate Target A"),
                (1, "Duplicate Target B"),
                (1, "Preface"),
            ],
            nav.Select(e => (e.Level, e.Title)));

        // Bookmark on first page starts ch001.xhtml without creating an empty preceding chapter.
        Assert.StartsWith("ch001.xhtml#", nav[0].Href);
        Assert.StartsWith("Opening paragraph", TargetParagraphText(zip, nav[0].Href));

        // Two bookmarks on page 2 matched distinct paragraphs on that page.
        Assert.Equal("Alpha Topic", TargetParagraphText(zip, nav[1].Href));
        Assert.Equal("Beta Topic", TargetParagraphText(zip, nav[2].Href));
        Assert.NotEqual(nav[1].Href, nav[2].Href);

        // Both bookmarks on page 3 share one anchor on page 3's first paragraph; duplicate title on page 4 has its own anchor.
        Assert.Equal(nav[3].Href, nav[4].Href);
        Assert.Equal(1, AnchorCount(zip, nav[3].Href));
        Assert.StartsWith("Unmatched first paragraph", TargetParagraphText(zip, nav[3].Href));
        Assert.Equal("Summary", TargetParagraphText(zip, nav[5].Href));
        Assert.NotEqual(nav[0].Href, nav[5].Href);

        // No empty chapters.
        foreach (var chapter in ChapterFiles(zip))
        {
            var doc = XDocument.Load(zip.GetEntry(chapter)!.Open());
            Assert.False(string.IsNullOrWhiteSpace(doc.Descendants().Single(e => e.Name.LocalName == "body").Value));
        }
    }

    [Fact]
    public async Task Pdf_without_outline_produces_unchanged_epub_and_user_txt_is_byte_identical()
    {
        var dir = fx.NewFolder();
        var pdf = BuildMultiPagePdf(
            Path.Combine(dir, "plain.pdf"),
            ["First page text of a plain PDF without bookmarks."],
            ["Second page text continues the document."],
            ["Third page text finishes the document."]);

        // 1. User PDF → TXT is byte-identical to direct PdfDocumentReader.PlainText (UTF-8 BOM, no markers, no sidecar).
        var expectedText = PdfDocumentReader.PlainText(PdfDocumentReader.ReadText(pdf));
        var expectedBytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble()
            .Concat(Encoding.UTF8.GetBytes(expectedText)).ToArray();

        var txtOut = await ConvertAsync(pdf, "txt");
        Assert.Equal(expectedBytes, await File.ReadAllBytesAsync(txtOut, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(PdfPageOutlineSidecar.PathFor(txtOut)));

        // Also check user PDF → TXT on a PDF WITH bookmarks: still byte-identical and no sidecar written!
        var withBookmarks = BuildMultiPagePdf(
            Path.Combine(dir, "bookmarked.pdf"),
            ["First page text of a bookmarked PDF."],
            ["Second page text of a bookmarked PDF."]);
        WithOutlines(withBookmarks, (doc, root) =>
        {
            LinkChildren(root, MakeBookmark(doc, "Start", PageDest(doc, 0)), MakeBookmark(doc, "Next", PageDest(doc, 1)));
        });
        var expectedBookmarkedTxt = PdfDocumentReader.PlainText(PdfDocumentReader.ReadText(withBookmarks));
        var expectedBookmarkedBytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble()
            .Concat(Encoding.UTF8.GetBytes(expectedBookmarkedTxt)).ToArray();
        var bookmarkedTxtOut = await ConvertAsync(withBookmarks, "txt");
        Assert.Equal(expectedBookmarkedBytes, await File.ReadAllBytesAsync(bookmarkedTxtOut, TestContext.Current.CancellationToken));
        Assert.False(File.Exists(PdfPageOutlineSidecar.PathFor(bookmarkedTxtOut)));

        // 2. PDF without outline → EPUB matches plain TXT → EPUB (same chapter files, same content, same nav).
        var fromPdfEpub = await ConvertAsync(pdf, "epub");
        var baselineTxt = Path.Combine(dir, "plain.txt");
        await File.WriteAllBytesAsync(baselineTxt, expectedBytes, TestContext.Current.CancellationToken);
        var fromTxtEpub = await ConvertAsync(baselineTxt, "epub");

        EpubAssert.Valid(fromPdfEpub);
        EpubAssert.Valid(fromTxtEpub);

        using var pdfZip = ZipFile.OpenRead(fromPdfEpub);
        using var txtZip = ZipFile.OpenRead(fromTxtEpub);
        Assert.Equal(ChapterFiles(txtZip), ChapterFiles(pdfZip));
        Assert.Equal(ReadNav(txtZip), ReadNav(pdfZip));
        Assert.Equal(ReadNcx(txtZip), ReadNcx(pdfZip));
        foreach (var chapter in ChapterFiles(txtZip))
        {
            using var r1 = new StreamReader(txtZip.GetEntry(chapter)!.Open(), Encoding.UTF8);
            using var r2 = new StreamReader(pdfZip.GetEntry(chapter)!.Open(), Encoding.UTF8);
            Assert.Equal(await r1.ReadToEndAsync(TestContext.Current.CancellationToken),
                await r2.ReadToEndAsync(TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public void Bookmarks_are_not_used_when_the_paragraphs_do_not_match()
    {
        const string text = "One\r\n\r\nTwo\r\n\r\nThree\r\n";
        PdfOutlineEntry[] outlines = [new("One", 1, 0), new("Three", 1, 1)];

        var matching = PdfBookmarkToc.Apply(PlainText.ToDocument(text), new PdfPageOutlineSidecar(3, [0, 2], outlines));
        Assert.Equal(["One", "Three"], matching!.Select(t => t.Title));

        Assert.Null(PdfBookmarkToc.Apply(PlainText.ToDocument(text), new PdfPageOutlineSidecar(4, [0, 2], outlines)));
    }

    [Fact]
    public async Task User_txt_ignores_sidecar_outside_work_directory()
    {
        var dir = fx.NewFolder();
        var txt = Path.Combine(dir, "notes.txt");
        await File.WriteAllTextAsync(txt, "First paragraph.\r\n\r\nSecond paragraph.\r\n", TestContext.Current.CancellationToken);
        PdfPageOutlineSidecar.Write(txt, 2, [0, 1], [new PdfOutlineEntry("Forged Heading", 1, 0), new PdfOutlineEntry("Second", 1, 1)]);

        var epub = await ConvertAsync(txt, "epub");
        EpubAssert.Valid(epub);
        using var zip = ZipFile.OpenRead(epub);
        var nav = ReadNav(zip);
        Assert.DoesNotContain(nav, e => e.Title == "Forged Heading");
        Assert.Single(ChapterFiles(zip));
    }

    [Fact]
    public async Task Two_sibling_bookmarks_on_same_paragraph_share_one_anchor()
    {
        var dir = fx.NewFolder();
        var pdf = BuildMultiPagePdf(
            Path.Combine(dir, "siblings-same-target.pdf"),
            ["Opening paragraph on page one.", "Second paragraph on page one."],
            ["Opening paragraph on page two.", "Second paragraph on page two."]);

        WithOutlines(pdf, (doc, root) =>
        {
            var firstA = MakeBookmark(doc, "Part One", PageDest(doc, 0));
            var firstB = MakeBookmark(doc, "Chapter One", PageDest(doc, 0));
            var secondA = MakeBookmark(doc, "Part Two", PageDest(doc, 1));
            var secondB = MakeBookmark(doc, "Chapter Two", PageDest(doc, 1));
            LinkChildren(root, firstA, firstB, secondA, secondB);
        });

        var epub = await ConvertAsync(pdf, "epub");
        var package = EpubAssert.Valid(epub);
        Assert.Equal(2, package.Chapters);

        using var zip = ZipFile.OpenRead(epub);
        Assert.Equal(["OEBPS/ch001.xhtml", "OEBPS/ch002.xhtml"], ChapterFiles(zip));

        var nav = ReadNav(zip);
        Assert.Equal(nav, ReadNcx(zip));
        Assert.Equal(
            [
                (1, "Part One"),
                (1, "Chapter One"),
                (1, "Part Two"),
                (1, "Chapter Two"),
            ],
            nav.Select(e => (e.Level, e.Title)));

        Assert.Equal(nav[0].Href, nav[1].Href);
        Assert.Equal(nav[2].Href, nav[3].Href);
        Assert.NotEqual(nav[0].Href, nav[2].Href);

        Assert.Equal(1, AnchorCount(zip, nav[0].Href));
        Assert.Equal(1, AnchorCount(zip, nav[2].Href));
        Assert.StartsWith("Opening paragraph on page one.", TargetParagraphText(zip, nav[0].Href));
        Assert.StartsWith("Opening paragraph on page two.", TargetParagraphText(zip, nav[2].Href));
    }

    [Fact]
    public async Task Parent_and_child_bookmarks_on_same_paragraph_keep_both_and_nesting()
    {
        var dir = fx.NewFolder();
        var pdf = BuildMultiPagePdf(
            Path.Combine(dir, "parent-child-same-target.pdf"),
            ["Opening paragraph of chapter one.", "Body text on page one."],
            ["Second section on page two."],
            ["Opening paragraph of chapter two.", "Body text on page three."]);

        WithOutlines(pdf, (doc, root) =>
        {
            var ch1 = MakeBookmark(doc, "Chapter 1", PageDest(doc, 0));
            var sec11 = MakeBookmark(doc, "1.1 Introduction", PageDest(doc, 0));
            var sec12 = MakeBookmark(doc, "1.2 Details", PageDest(doc, 1));
            LinkChildren(ch1, sec11, sec12);

            var ch2 = MakeBookmark(doc, "Chapter 2", PageDest(doc, 2));
            var sec21 = MakeBookmark(doc, "2.1 Opening", PageDest(doc, 2));
            LinkChildren(ch2, sec21);

            LinkChildren(root, ch1, ch2);
        });

        var epub = await ConvertAsync(pdf, "epub");
        var package = EpubAssert.Valid(epub);
        Assert.Equal(2, package.Chapters);

        using var zip = ZipFile.OpenRead(epub);
        Assert.Equal(["OEBPS/ch001.xhtml", "OEBPS/ch002.xhtml"], ChapterFiles(zip));

        var nav = ReadNav(zip);
        Assert.Equal(nav, ReadNcx(zip));
        Assert.Equal(
            [
                (1, "Chapter 1"),
                (2, "1.1 Introduction"),
                (2, "1.2 Details"),
                (1, "Chapter 2"),
                (2, "2.1 Opening"),
            ],
            nav.Select(e => (e.Level, e.Title)));

        // Parent and child on the same paragraph share one anchor without duplicate XHTML ids.
        Assert.Equal(nav[0].Href, nav[1].Href);
        Assert.Equal(nav[3].Href, nav[4].Href);
        Assert.NotEqual(nav[0].Href, nav[2].Href);
        Assert.NotEqual(nav[0].Href, nav[3].Href);

        Assert.Equal(1, AnchorCount(zip, nav[0].Href));
        Assert.Equal(1, AnchorCount(zip, nav[2].Href));
        Assert.Equal(1, AnchorCount(zip, nav[3].Href));

        Assert.StartsWith("Opening paragraph of chapter one.", TargetParagraphText(zip, nav[0].Href));
        Assert.StartsWith("Second section on page two.", TargetParagraphText(zip, nav[2].Href));
        Assert.StartsWith("Opening paragraph of chapter two.", TargetParagraphText(zip, nav[3].Href));

        // Verify valid EPUB nav <ol>/<li> nesting: each chapter <li> wraps a nested <ol> with its children.
        var navDoc = XDocument.Load(zip.GetEntry("OEBPS/nav.xhtml")!.Open());
        var topItems = navDoc.Descendants().Single(e => e.Name.LocalName == "nav")
            .Elements().Single(e => e.Name.LocalName == "ol")
            .Elements().Where(e => e.Name.LocalName == "li").ToList();
        Assert.Equal(2, topItems.Count);
        Assert.Equal(
            ["1.1 Introduction", "1.2 Details"],
            topItems[0].Elements().Single(e => e.Name.LocalName == "ol")
                .Elements().Where(e => e.Name.LocalName == "li")
                .Select(li => li.Elements().Single(e => e.Name.LocalName == "a").Value));
        Assert.Equal(
            ["2.1 Opening"],
            topItems[1].Elements().Single(e => e.Name.LocalName == "ol")
                .Elements().Where(e => e.Name.LocalName == "li")
                .Select(li => li.Elements().Single(e => e.Name.LocalName == "a").Value));
    }
}
