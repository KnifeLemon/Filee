// Theme colours of XLS files (XlsColors): the workbook's theme out of its Theme record, the colours XFEXT records give
// cell formats, and conditional formats in theme colours.

using System.IO.Compression;
using Filee.Engines.Office;
using Filee.Engines.Office.Ooxml;
using Filee.Engines.Office.Sheets;
using static Filee.Engines.Tests.XlsBuilder;

namespace Filee.Engines.Tests;

public sealed class XlsThemeTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const int Default2007 = 124226;

    /// <summary>The package a Theme record holds, with <paramref name="accent1"/> and otherwise Office's colours.</summary>
    internal static byte[] Theme(string accent1)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Part(string name, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(xml);
            }
            Part("theme/theme/themeManager.xml", $"<a:themeManager xmlns:a=\"{OoxmlColors.A}\"/>");
            Part("theme/theme/theme1.xml", $"<a:theme xmlns:a=\"{OoxmlColors.A}\"><a:themeElements><a:clrScheme name=\"Own\">" +
                $"<a:dk1><a:sysClr val=\"windowText\" lastClr=\"000000\"/></a:dk1><a:accent1><a:srgbClr val=\"{accent1}\"/></a:accent1></a:clrScheme></a:themeElements></a:theme>");
        }
        return stream.ToArray();
    }

    /// <summary>The records of a theme, cut into records of <paramref name="size"/> bytes.</summary>
    internal static IEnumerable<(int, byte[])> ThemeRecords(int version, byte[] package, int size = 8000) =>
        [(0x0896, [.. U16(0x0896), .. new byte[10], .. U32(version), .. package.Take(size)]),
            .. package.Skip(size).Chunk(size).Select(part => (0x087F, (byte[])[.. U16(0x087F), .. new byte[10], .. part]))];

    /// <summary>An ExtProp with a FullColorExt: a theme colour (kind 3), RGB (2), or none (0).</summary>
    internal static byte[] Property(int type, int kind, int value, double tint = 0) =>
        [.. U16(type), .. U16(20), .. U16(kind), .. U16((int)Math.Round(tint * 32767)), .. U32(value), .. new byte[8]];

    /// <summary>XFCRC and an XFEXT for <paramref name="xf"/>.</summary>
    internal static IEnumerable<(int, byte[])> Extension(int xf, int formats, params byte[][] properties) =>
        [(0x087C, [.. U16(0x087C), .. new byte[12], .. U16(formats), 0, 0, 0, 0]),
            (0x087D, [.. U16(0x087D), .. new byte[12], .. U16(xf), 0, 0, .. U16(properties.Length), .. properties.SelectMany(p => p)])];

    private Workbook Read(IEnumerable<(int, byte[])> globals, params (int Id, byte[] Data)[] records)
    {
        var book = new XlsBuilder();
        book.Globals.AddRange(globals);
        book.Sheet("Data").Text(0, 0, "x", Boxed).After(records);
        return SpreadsheetConverter.Read(book.Save(Path.Combine(fx.NewFolder(), "book.xls")), "xls", cancellationToken: TestContext.Current.CancellationToken);
    }

    private static CellStyle Style(Workbook book) => book.Sheets[0].Get(0, 0)!.Style;

    [Theory]
    [InlineData(8000)]
    [InlineData(100)] // over several records
    public void Cell_formats_take_the_workbooks_own_theme_colours(int size)
    {
        var style = Style(Read([.. ThemeRecords(0, Theme("7030A0"), size), .. Extension(Boxed, FormatCount,
            Property(4, 3, 4), Property(13, 3, 0), Property(7, 3, 4, 0.5), Property(8, 2, 0x00336699), Property(9, 0, 0), [0x0E, 0, 5, 0, 2])]));

        Assert.Equal("#7030A0", style.Fill);
        Assert.Equal("#FFFFFF", style.Color); // theme colour 0: light 1, as in XLSX
        Assert.Equal(OoxmlColors.SpreadsheetTint("#7030A0", 0.5), style.Top.Color);
        Assert.Equal("#996633", style.Bottom.Color);
        Assert.Equal(("thin", "#000000"), (style.Left.Style, style.Left.Color)); // automatic: as XF says
        Assert.True(style.Bold);
    }

    [Fact]
    public void Without_a_theme_of_its_own_the_file_has_the_default_one_of_its_time()
    {
        byte[] damaged = [0x50, 0x4B, 3, 4, 1, 2, 3];
        Assert.Equal("#4F81BD", Style(Read([.. ThemeRecords(Default2007, []), .. Extension(Boxed, FormatCount, Property(4, 3, 4))])).Fill);
        Assert.Equal("#4472C4", Style(Read([.. ThemeRecords(166925, []), .. Extension(Boxed, FormatCount, Property(4, 3, 4))])).Fill);
        Assert.Equal("#4472C4", Style(Read([.. ThemeRecords(0, damaged), .. Extension(Boxed, FormatCount, Property(4, 3, 4))])).Fill);
    }

    [Fact]
    public void Formats_changed_by_a_program_without_them_keep_the_palettes_colours()
    {
        Assert.Equal("#FFFF00", Style(Read([.. ThemeRecords(0, Theme("7030A0")), .. Extension(Boxed, FormatCount + 1, Property(4, 3, 4))])).Fill);
        // A format there is none of, and properties cut short.
        Assert.Equal("#FFFF00", Style(Read(Extension(500, FormatCount, Property(4, 3, 4)))).Fill);
        Assert.Equal("#FFFF00", Style(Read(Extension(Boxed, FormatCount, Property(4, 3, 4)[..7]))).Fill);
    }

    [Fact]
    public void A_gradient_is_read_from_its_property()
    {
        static byte[] Stop(double position, int theme) => [.. U16(3), .. U32(theme), .. BitConverter.GetBytes(position), .. new byte[8]];
        byte[] gradient = [.. U32(0), .. BitConverter.GetBytes(90.0), .. new byte[32], .. U32(2), .. Stop(0, 0), .. Stop(1, 4)];
        var style = Style(Read([.. ThemeRecords(0, Theme("7030A0")), .. Extension(Boxed, FormatCount, [.. U16(6), .. U16(gradient.Length + 4), .. gradient])]));

        Assert.Equal(90, style.Gradient!.Degree);
        Assert.Equal([(0, "#FFFFFF"), (1, "#7030A0")], style.Gradient.Stops);
    }

    [Fact]
    public void Conditional_formats_take_the_workbooks_own_theme_colours()
    {
        // A CF12 rule (a formula that always holds) whose look is a background in accent 1.
        byte[] look = [.. U32(0), 0, 0, 0, 0, 0xFF, 0xFF, 0, 0, 1, 0, .. Property(5, 3, 4)];
        byte[] always = [0x1D, 1];
        byte[] rule = [.. new byte[12], 2, 0, .. U16(always.Length), .. U16(0), .. U32(look.Length), .. look, .. always, .. U16(0), 0, .. U16(1), .. U16(0), 16, .. new byte[16]];
        byte[] range = [.. U16(0), .. U16(4), .. U16(0), .. U16(0)];
        var book = Read(ThemeRecords(0, Theme("7030A0")), (0x0879, [.. new byte[12], .. U16(1), .. U16(0), .. range, .. U16(1), .. range]), (0x087A, rule));

        Assert.Equal("#7030A0", Assert.Single(book.Sheets[0].ConditionalFormats).Style!.Fill);
    }
}
