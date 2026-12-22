// Every PDF tool under a regional format whose calendar isn't the Gregorian one (Saudi Arabia's Umm al-Qura, the Thai
// Buddhist and the Persian calendar): the PDF's dates are this year's, not that calendar's year written as a Gregorian
// one, and a PDF with dates such a calendar can't write (a wrong year from an earlier save, no date at all) is saved
// again without "Specified time is not supported in this calendar". Every PDFsharp save in the engines goes through the
// one save that does this. The regional format is the whole process's here, so these tests run on their own.

using System.Globalization;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Ocr;
using Filee.Engines.Office;
using Filee.Engines.Pdf;
using Filee.Engines.Rendering;
using ImageMagick;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Annotations;
using PdfSharp.Pdf.IO;

namespace Filee.Engines.Tests;

[CollectionDefinition(nameof(RegionalFormatCollection), DisableParallelization = true)]
public sealed class RegionalFormatCollection;

[Collection(nameof(RegionalFormatCollection))]
public partial class PdfCalendarTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>Saudi Arabia, Thailand and Iran, and the United States as the Gregorian control.</summary>
    private static readonly string[] Cultures = ["ar-SA", "th-TH", "fa-IR", "en-US"];

    /// <summary>
    /// Every tool that saves a PDF with PDFsharp, each run on <c>Source</c> by <c>RunAsync</c>: whether it leaves a PDF
    /// to read the dates of (the compression estimate only counts the bytes, and a password encrypts them) and whether
    /// it saves the user's PDF again with its own dates.
    /// </summary>
    private static readonly (string Name, bool Writes, bool Reopens)[] Tools =
    [
        ("image to pdf", true, false), ("merge", true, false), ("split", true, false), ("extract", true, false),
        ("remove metadata", true, true), ("compress", true, true), ("compress pages", true, false),
        ("compress split", true, false), ("rotate", true, true), ("pages per sheet", true, false),
        ("watermark and page numbers", true, true), ("comic to pdf", true, false), ("page editor", true, false),
        ("page editor turn", true, true), ("crop", true, true), ("remove blank pages", true, true),
        ("printable annotations", true, true), ("ocr pdf", true, false), ("ocr picture", true, false),
        ("ocr text on picture", true, false), ("libreoffice first page", true, false),
        ("grayscale", true, true), ("pdf/a", true, true), ("document to pdf", true, false),
        ("compression estimate", false, true), ("password", false, true),
    ];

    /// <summary>
    /// Creation dates an earlier save left, with a regional format to save the PDF again in: the year 1448 an earlier
    /// save in Saudi Arabia wrote, none at all (PDFsharp then writes the year 1, before Umm al-Qura's and the Persian
    /// calendar's first day), and dates an earlier save wrote that are no Gregorian day (29 February of Thai 2567, 30
    /// Safar 1448, 31 Ordibehesht 1405), which PDFsharp reads as the year 1 too. Saudi Arabia's and Iran's calendars
    /// can't write them, so the save threw; Thailand's can, so there only the dates it wrote were wrong.
    /// </summary>
    private static readonly (string Created, string Culture)[] Undatable =
    [
        ("D:14480519100000+03'00'", "ar-SA"), ("", "ar-SA"), ("", "fa-IR"), ("D:25670229100000+07'00'", "th-TH"),
        ("D:14480230100000+03'00'", "ar-SA"), ("D:14050231100000+03'30'", "fa-IR"),
    ];

    public static TheoryData<string, string> ToolsIn()
    {
        var data = new TheoryData<string, string>();
        foreach (var culture in Cultures)
            foreach (var tool in Tools.Where(t => t.Writes))
                data.Add(culture, tool.Name);
        return data;
    }

    public static TheoryData<string, string, string> UndatableIn()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var (created, culture) in Undatable)
            foreach (var tool in Tools.Where(t => t.Reopens))
                data.Add(tool.Name, created, culture);
        return data;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [MemberData(nameof(ToolsIn))]
    public async Task The_pdf_is_dated_this_year_under_another_calendar(string culture, string tool)
    {
        if (culture != "en-US")
            Assert.IsNotType<GregorianCalendar>(new CultureInfo(culture).Calendar);
        var folder = fx.NewFolder();
        var years = Years();

        var outputs = await In(culture, () => RunAsync(tool, folder, picture => Source(folder, created: null, picture)));

        years.UnionWith(Years());
        Assert.NotEmpty(outputs);
        foreach (var output in outputs)
        {
            var dates = Dates(output);
            Assert.True(dates.Any(d => d.Key == "xmp:CreateDate"), $"{tool}: no XMP creation date in {Path.GetFileName(output)}");
            // Without dates in the document information PDFsharp writes the year 1 as the XMP packet's dates, which
            // Saudi Arabia's and Iran's calendars can't express, so the save threw there.
            var stripped = tool == "remove metadata";
            if (stripped)
                Assert.DoesNotContain(dates, d => d.Key is "CreationDate" or "ModDate");
            else
                Assert.True(dates.Any(d => d.Key == "CreationDate"), $"{tool}: no creation date in {Path.GetFileName(output)}");
            foreach (var (key, value) in dates)
                Assert.True(stripped ? value.StartsWith("0001-01-01T", StringComparison.Ordinal) : value.Length >= 4 && years.Contains(value[..4]),
                    $"{tool} under {culture}: {key} is {value}");
        }
    }

    [Theory]
    [MemberData(nameof(UndatableIn))]
    public async Task A_pdf_with_dates_the_calendar_cannot_write_is_saved_again(string tool, string created, string culture)
    {
        var folder = fx.NewFolder();
        var years = Years();

        var outputs = await In(culture, () => RunAsync(tool, folder, picture => Source(folder, created, picture)));

        years.UnionWith(Years());
        Assert.NotEmpty(outputs);
        // The PDF keeps the creation date it had; the dates this save writes are Gregorian. A password encrypts them
        // and the estimate leaves no PDF; remove metadata drops them; PDF/A writes them again in an update.
        foreach (var output in outputs)
        {
            var dates = Dates(output);
            if (tool is not ("remove metadata" or "password" or "compression estimate" or "pdf/a"))
            {
                Assert.True(dates.Any(d => d.Key == "ModDate"), $"{tool}: no modification date in {Path.GetFileName(output)}");
                var kept = dates.Where(d => d.Key == "CreationDate").Select(d => d.Value).ToList();
                Assert.Equal(created.Length > 0 ? [created[2..]] : [], kept);
            }
            foreach (var (key, value) in dates)
            {
                if (key == "ModDate")
                    Assert.True(value.Length >= 4 && years.Contains(value[..4]), $"{tool} under {culture}: {key} is {value}");
                else if (tool == "remove metadata")
                    Assert.True(value.StartsWith("0001-01-01T", StringComparison.Ordinal), $"{tool} under {culture}: {key} is {value}");
            }
        }
    }

    [Fact]
    public async Task A_save_puts_the_regional_format_back()
    {
        var path = Path.Combine(fx.NewFolder(), "saved.pdf");

        var after = await In("ar-SA", () =>
        {
            using var document = new PdfDocument();
            document.AddPage();
            PdfSharpConverter.SaveDated(document, path);
            return Task.FromResult(CultureInfo.CurrentCulture.Name);
        });

        Assert.Equal("ar-SA", after);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task A_save_that_fails_puts_the_regional_format_back()
    {
        var missing = Path.Combine(fx.NewFolder(), "no such folder", "saved.pdf");

        var (failure, after) = await In("th-TH", () =>
        {
            using var document = new PdfDocument();
            document.AddPage();
            var failure = Record.Exception(() => PdfSharpConverter.SaveDated(document, missing));
            return Task.FromResult((failure, CultureInfo.CurrentCulture.Name));
        });

        Assert.IsType<DirectoryNotFoundException>(failure);
        Assert.Equal("th-TH", after);
    }

    [Fact]
    public void Every_pdfsharp_save_in_the_engines_writes_gregorian_dates()
    {
        using var file = File.OpenRead(typeof(PdfSharpConverter).Assembly.Location);
        using var assembly = new PEReader(file);
        var metadata = assembly.GetMetadataReader();
        // PDFsharp's saves: Save and SaveAsync, Close (which saves a document opened on a file), and the constructors
        // that open one on a file or stream.
        var saves = metadata.MemberReferences
            .Where(handle =>
            {
                var member = metadata.GetMemberReference(handle);
                if (member.Parent.Kind != HandleKind.TypeReference)
                    return false;
                var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
                if (metadata.GetString(type.Namespace) != "PdfSharp.Pdf" || metadata.GetString(type.Name) != "PdfDocument")
                    return false;
                var name = metadata.GetString(member.Name);
                var signature = metadata.GetBlobReader(member.Signature);
                signature.ReadSignatureHeader();
                return name is "Save" or "SaveAsync" or "Close" || (name == ".ctor" && signature.ReadCompressedInteger() > 0);
            })
            .Select(handle => MetadataTokens.GetToken(handle))
            .ToHashSet();
        Assert.NotEmpty(saves);

        // Every method whose code calls one of them (call, callvirt, newobj, or ldftn / ldvirtftn for a method group).
        // Bytes are read without decoding the instructions, so a run of bytes that only looks like such a call would
        // name a method wrongly; a real call can't be missed.
        var callers = new List<string>();
        foreach (var typeHandle in metadata.TypeDefinitions)
        {
            var type = metadata.GetTypeDefinition(typeHandle);
            foreach (var methodHandle in type.GetMethods())
            {
                var method = metadata.GetMethodDefinition(methodHandle);
                if (method.RelativeVirtualAddress == 0)
                    continue;
                var code = assembly.GetMethodBody(method.RelativeVirtualAddress).GetILBytes()!;
                for (var i = 0; i + 4 < code.Length; i++)
                {
                    if (code[i] is 0x28 or 0x6F or 0x73 || (code[i] is 0x06 or 0x07 && i > 0 && code[i - 1] == 0xFE))
                    {
                        if (saves.Contains(BitConverter.ToInt32(code, i + 1)))
                        {
                            callers.Add($"{Name(metadata, type)}::{metadata.GetString(method.Name)}");
                            break;
                        }
                    }
                }
            }
        }

        // Only the two saves the others go through (to a file and to a stream), as lambdas in SaveDated.
        static bool Helper(string caller) => caller.StartsWith("Filee.Engines.Pdf.PdfSharpConverter+", StringComparison.Ordinal)
            && caller.Contains("::<SaveDated>", StringComparison.Ordinal);
        Assert.Equal(2, callers.Count(Helper));
        Assert.DoesNotContain(callers, c => !Helper(c));
    }

    private static string Name(MetadataReader metadata, TypeDefinition type)
    {
        var name = metadata.GetString(type.Name);
        return type.GetDeclaringType().IsNil ? $"{metadata.GetString(type.Namespace)}.{name}"
            : $"{Name(metadata, metadata.GetTypeDefinition(type.GetDeclaringType()))}+{name}";
    }

    /// <summary>The years a PDF saved now is dated with: this year where Filee runs and in UTC.</summary>
    private static HashSet<string> Years() =>
        [DateTime.Now.Year.ToString("D4", CultureInfo.InvariantCulture), DateTime.UtcNow.Year.ToString("D4", CultureInfo.InvariantCulture)];

    /// <summary>
    /// Runs <paramref name="action"/> with <paramref name="culture"/> as the regional format of this thread and of
    /// every thread the job starts, as when Filee runs in it, and puts the regional format back after.
    /// </summary>
    private static async Task<T> In<T>(string culture, Func<Task<T>> action)
    {
        var (current, threads) = (CultureInfo.CurrentCulture, CultureInfo.DefaultThreadCurrentCulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = new CultureInfo(culture);
            return await action();
        }
        finally
        {
            CultureInfo.CurrentCulture = current;
            CultureInfo.DefaultThreadCurrentCulture = threads;
        }
    }

    /// <summary>
    /// Three pages (a line, a blank page, a line), a note on the first page that doesn't print, written with the dates
    /// of the PDF format. <paramref name="created"/>, when given, is the creation date as an earlier save wrote it
    /// (empty for none); <paramref name="picture"/> puts a large photo on the first page, which compression makes
    /// smaller.
    /// </summary>
    private static string Source(string folder, string? created, bool picture)
    {
        using var document = new PdfDocument();
        document.Info.Title = "Calendar";
        for (var i = 0; i < 3; i++)
        {
            var page = document.AddPage();
            if (i == 1)
                continue;
            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawLine(XPens.Black, 72, 72, 300, 300);
            if (picture && i == 0)
            {
                using var image = XImage.FromFile(Photo(folder));
                gfx.DrawImage(image, 72, 320, 216, 144);
            }
        }
        var note = new PdfTextAnnotation { Contents = "Note", Rectangle = new PdfRectangle(new XRect(100, 100, 20, 20)) };
        document.Pages[0].Annotations.Add(note);
        note.Elements["/F"] = new PdfInteger(0);
        var path = SaveGregorian(document, Path.Combine(folder, "source.pdf"));
        if (created is null)
            return path;

        // The date as it was written, which PDFsharp reads back as it can.
        using var dated = PdfReader.Open(path, PdfDocumentOpenMode.Modify);
        dated.Info.Elements.Remove("/CreationDate");
        dated.Info.Elements.Remove("/ModDate");
        if (created.Length > 0)
            dated.Info.Elements["/CreationDate"] = new PdfString(created);
        var redated = Path.Combine(folder, "dated.pdf");
        SaveGregorian(dated, redated);
        File.Move(redated, path, overwrite: true);
        return path;
    }

    /// <summary>A noisy photo-like JPEG, 2400 × 1600 pixels at quality 95, which compression makes smaller.</summary>
    private static string Photo(string folder)
    {
        using var image = new MagickImage(MagickColors.SteelBlue, 2400, 1600);
        image.AddNoise(NoiseType.Gaussian, 0.4);
        image.Quality = 95;
        var path = Path.Combine(folder, "photo.jpg");
        image.Write(path, MagickFormat.Jpeg);
        return path;
    }

    /// <param name="source">The test's PDF, with a large photo on it when given true.</param>
    private async Task<IReadOnlyList<string>> RunAsync(string tool, string folder, Func<bool, string> source)
    {
        switch (tool)
        {
            case "image to pdf":
                return await JobAsync([EngineFixture.MakeImage(folder, "photo.png", MagickFormat.Png)], new Preset { TargetFormat = "pdf" });
            case "merge":
                var first = source(false);
                var second = Path.Combine(folder, "second.pdf");
                File.Copy(first, second);
                return await PdfJobAsync([first, second], pdf => pdf.MergeIntoSingle = true);
            case "split":
                return await PdfJobAsync([source(false)], pdf => pdf.SplitPages = true);
            case "extract":
                return await PdfJobAsync([source(false)], pdf => pdf.PageRange = "1-2");
            case "remove metadata":
                return await PdfJobAsync([source(false)], pdf => pdf.RemoveMetadata = true);
            case "compress":
                // The whole file is written by the compressor's own save only when that comes out smaller: otherwise
                // the source is copied, so this one has a photo to make smaller.
                var photo = source(true);
                var job = await fx.ConvertAsync([photo], new Preset { TargetFormat = "pdf", Pdf = { Compression = PdfCompression.Screen } });
                Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
                Assert.Null(Assert.Single(job.Files).NoticeKey);
                var compressed = Assert.Single(job.Outputs);
                Assert.True(new FileInfo(compressed).Length < new FileInfo(photo).Length, "the compressed PDF is smaller");
                return [compressed];
            case "compress pages":
                return await PdfJobAsync([source(false)], pdf => { pdf.Compression = PdfCompression.Screen; pdf.PageRange = "1-2"; });
            case "compress split":
                return await PdfJobAsync([source(false)], pdf => { pdf.Compression = PdfCompression.Screen; pdf.SplitPages = true; });
            case "rotate":
                return await PdfJobAsync([source(false)], pdf => pdf.Rotation = PdfRotation.Right90);
            case "pages per sheet":
                return await PdfJobAsync([source(false)], pdf => pdf.PagesPerSheet = 2);
            case "watermark and page numbers":
                return await PdfJobAsync([source(false)], pdf => { pdf.Watermark = "DRAFT"; pdf.PageNumbers = true; });
            case "password":
                var locked = await PdfJobAsync([source(false)], pdf => pdf.Password = "filee-1234");
                using (var opened = PdfReader.Open(Assert.Single(locked), "filee-1234", PdfDocumentOpenMode.Import))
                    Assert.Equal(3, opened.PageCount);
                return locked;
            case "comic to pdf":
                var comic = Path.Combine(folder, "comic.cbz");
                using (var zip = ZipFile.Open(comic, ZipArchiveMode.Create))
                    zip.CreateEntryFromFile(EngineFixture.MakeImage(folder, "page1.png", MagickFormat.Png), "page1.png");
                return await JobAsync([comic], new Preset { TargetFormat = "pdf" });
            case "page editor":
                var pages = source(false);
                var reordered = Path.Combine(folder, "reordered.pdf");
                PdfPageTools.Save([new(pages, 2), new(pages, 0)], reordered, Ct);
                return [reordered];
            case "page editor turn":
                var all = source(false);
                var turned = Path.Combine(folder, "turned.pdf");
                PdfPageTools.Save([new(all, 0, 90), new(all, 1), new(all, 2)], turned, Ct);
                return [turned];
            case "crop":
                var cropped = Path.Combine(folder, "cropped.pdf");
                PdfPageTools.CropAll(source(false), cropped, .1, .1, .8, .8, Ct);
                return [cropped];
            case "remove blank pages":
                var blank = source(false);
                Assert.Equal(1, PdfBlankPages.Remove(blank));
                return [blank];
            case "printable annotations":
                var printable = Path.Combine(folder, "printable");
                Directory.CreateDirectory(printable);
                return [Assert.IsType<string>(PdfPrintableAnnotations.Prepare(source(false), printable, Ct).Copy)];
            case "ocr pdf":
            case "ocr picture":
                var scan = tool == "ocr pdf" ? Scan(folder) : VisionFakes.Picture(folder, "scan.png", 600, 800);
                var read = Path.Combine(folder, "read.pdf");
                var ocr = new Preset { TargetFormat = "pdf", Pdf = { Ocr = true, OcrLanguage = "eng" } };
                await new VisionConverter(new VisionFakes.Recognizer(), new VisionFakes.Tesseract(available: false)).ConvertAsync(
                    new ConversionStep(scan, Path.GetExtension(scan)[1..], "pdf", ocr, new HwpxAssert.FixedPath(read), folder), null, Ct);
                return [read];
            case "ocr text on picture":
                var page = Path.Combine(folder, "page.pdf");
                TesseractConverter.PutTextOnPicture(source(false), VisionFakes.Picture(folder, "picture.png", 600, 800), 144, 192, page);
                return [page];
            case "libreoffice first page":
                return [LibreOfficeConverter.FirstPage(new ConversionStep(source(false), "pdf", "svg", new Preset { TargetFormat = "svg" },
                    new HwpxAssert.FixedPath(Path.Combine(folder, "unused.svg")), folder))];
            case "grayscale":
                var gray = new Preset { TargetFormat = "pdf", Image = { Grayscale = true } };
                return await JobAsync([source(false)], gray);
            case "pdf/a":
                var archived = source(false);
                Assert.Equal(PdfArchiveOutcome.Archived, PdfSharpConverter.Archive(archived, changed: true, folder, Ct));
                return [archived];
            case "document to pdf":
                // Pages Skia writes: the exact page size makes PDFsharp save them again.
                var written = Path.Combine(folder, "written.pdf");
                using (var pdf = new MemoryStream())
                {
                    PdfPageWriter.Write(pdf, [new PageContent(300.5f, 200.25f)], new PdfDocumentInfo { Title = "Calendar" }, cancellationToken: Ct);
                    File.WriteAllBytes(written, pdf.ToArray());
                }
                return [written];
            case "compression estimate":
                var estimated = source(false);
                var preset = BuiltInData.CreatePresets().Single(p => p.Id == "compress-pdf");
                preset.Pdf.CompressWithGhostscript = false;
                using (var estimator = await CompressionEstimator.ReadAsync([estimated], preset, cancellationToken: Ct))
                {
                    var choice = CompressionChoice.Of(preset) with { Pdf = PdfCompression.Screen };
                    Assert.NotNull(await estimator.EstimateAsync(choice, Ct));
                }
                return [estimated];
            default:
                throw new ArgumentOutOfRangeException(nameof(tool), tool, null);
        }
    }

    /// <summary>A scanned page: a PDF of one picture without text, written with the dates of the PDF format.</summary>
    private static string Scan(string folder)
    {
        using var document = new PdfDocument();
        var page = document.AddPage();
        using (var gfx = XGraphics.FromPdfPage(page))
        using (var image = XImage.FromFile(VisionFakes.Picture(folder, "scanned.png", 600, 800)))
            gfx.DrawImage(image, 0, 0, page.Width.Point, page.Height.Point);
        return SaveGregorian(document, Path.Combine(folder, "scan.pdf"));
    }

    /// <summary>
    /// Saves a test's own PDF under the invariant culture, apart from the save under test, so a source is dated right
    /// when that save is switched off.
    /// </summary>
    private static string SaveGregorian(PdfDocument document, string path)
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            document.Save(path);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
        return path;
    }

    /// <summary>A job to a PDF, with the PDF options <paramref name="set"/> gives.</summary>
    private Task<IReadOnlyList<string>> PdfJobAsync(IReadOnlyList<string> sources, Action<PdfOptions> set)
    {
        var preset = new Preset { TargetFormat = "pdf" };
        set(preset.Pdf);
        return JobAsync(sources, preset);
    }

    private async Task<IReadOnlyList<string>> JobAsync(IReadOnlyList<string> sources, Preset preset)
    {
        var job = await fx.ConvertAsync(sources, preset);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return [.. job.Outputs];
    }

    /// <summary>The dates the PDF's document information and XMP packet give, as written.</summary>
    private static List<KeyValuePair<string, string>> Dates(string pdf)
    {
        var text = Encoding.Latin1.GetString(File.ReadAllBytes(pdf));
        return
        [
            .. InfoDate().Matches(text).Select(m => KeyValuePair.Create(m.Groups[1].Value, m.Groups[2].Value)),
            .. XmpDate().Matches(text).Select(m => KeyValuePair.Create(m.Groups[1].Value, m.Groups[2].Value)),
        ];
    }

    [GeneratedRegex(@"/(CreationDate|ModDate)\s*\(D:([^)]*)\)")]
    private static partial Regex InfoDate();

    [GeneratedRegex(@"<(xmp:CreateDate|xmp:ModifyDate)>([^<]*)<")]
    private static partial Regex XmpDate();
}
