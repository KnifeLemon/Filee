// StarOffice 6 / 7 and OpenOffice.org 1.x files built in code, with the XML those programs wrote (their namespaces, their
// DTD line, one style:properties per style, lengths in inches): a text, a sheet, a presentation and a drawing.

using System.IO.Compression;
using System.Text;
using ImageMagick;

namespace Filee.Engines.Tests;

internal static class StarOfficeBuilder
{
    private const string Namespaces =
        "xmlns:office=\"http://openoffice.org/2000/office\" xmlns:style=\"http://openoffice.org/2000/style\" xmlns:text=\"http://openoffice.org/2000/text\" "
        + "xmlns:table=\"http://openoffice.org/2000/table\" xmlns:draw=\"http://openoffice.org/2000/drawing\" xmlns:fo=\"http://www.w3.org/1999/XSL/Format\" "
        + "xmlns:xlink=\"http://www.w3.org/1999/xlink\" xmlns:number=\"http://openoffice.org/2000/datastyle\" xmlns:svg=\"http://www.w3.org/2000/svg\" "
        + "xmlns:chart=\"http://openoffice.org/2000/chart\" xmlns:dr3d=\"http://openoffice.org/2000/dr3d\" xmlns:math=\"http://www.w3.org/1998/Math/MathML\" "
        + "xmlns:form=\"http://openoffice.org/2000/form\" xmlns:script=\"http://openoffice.org/2000/script\" xmlns:presentation=\"http://openoffice.org/2000/presentation\"";

    private static string Part(string element, string officeClass, string content) =>
        $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE {element} PUBLIC \"-//OpenOffice.org//DTD OfficeDocument 1.0//EN\" \"office.dtd\">\n"
        + $"<{element} {Namespaces}{(officeClass.Length > 0 ? $" office:class=\"{officeClass}\"" : "")} office:version=\"1.0\">{content}</{element}>";

    public static string Content(string officeClass, string styles, string body, string fonts = "") =>
        Part("office:document-content", officeClass,
            $"<office:script/><office:font-decls>{fonts}</office:font-decls><office:automatic-styles>{styles}</office:automatic-styles><office:body>{body}</office:body>");

    public static string Styles(string styles, string automatic, string master) =>
        Part("office:document-styles", "", $"<office:font-decls/><office:styles>{styles}</office:styles><office:automatic-styles>{automatic}</office:automatic-styles>"
            + $"<office:master-styles>{master}</office:master-styles>");

    private static string Meta(string title) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE office:document-meta PUBLIC \"-//OpenOffice.org//DTD OfficeDocument 1.0//EN\" \"office.dtd\">"
        + "<office:document-meta xmlns:office=\"http://openoffice.org/2000/office\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" "
        + $"xmlns:meta=\"http://openoffice.org/2000/meta\" office:version=\"1.0\"><office:meta><meta:generator>OpenOffice.org 1.1.5</meta:generator><dc:title>{title}</dc:title>"
        + "<meta:keywords><meta:keyword>club</meta:keyword></meta:keywords></office:meta></office:document-meta>";

    /// <summary>A package of the media type <c>application/vnd.sun.xml.</c><paramref name="type"/>.</summary>
    public static byte[] Package(string type, string? content, string? styles = null, string title = "", params (string Name, byte[] Data)[] more)
    {
        var parts = new List<(string Name, byte[] Data)>();
        if (content is not null)
            parts.Add(("content.xml", Encoding.UTF8.GetBytes(content)));
        if (styles is not null)
            parts.Add(("styles.xml", Encoding.UTF8.GetBytes(styles)));
        parts.Add(("meta.xml", Encoding.UTF8.GetBytes(Meta(title))));
        parts.Add(("settings.xml", "<config/>"u8.ToArray()));
        parts.AddRange(more);
        var manifest = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE manifest:manifest PUBLIC \"-//OpenOffice.org//DTD Manifest 1.0//EN\" \"Manifest.dtd\">"
            + "<manifest:manifest xmlns:manifest=\"http://openoffice.org/2001/manifest\">"
            + $"<manifest:file-entry manifest:media-type=\"application/vnd.sun.xml.{type}\" manifest:full-path=\"/\"/>");
        foreach (var (name, _) in parts)
            manifest.Append($"<manifest:file-entry manifest:media-type=\"{(name.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "text/xml")}\" manifest:full-path=\"{name}\"/>");
        parts.Add(("META-INF/manifest.xml", Encoding.UTF8.GetBytes(manifest.Append("</manifest:manifest>").ToString())));

        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var mimetype = zip.CreateEntry("mimetype", CompressionLevel.NoCompression).Open())
                mimetype.Write(Encoding.ASCII.GetBytes($"application/vnd.sun.xml.{type}"));
            foreach (var (name, data) in parts)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(data);
            }
        }
        return stream.ToArray();
    }

    public static byte[] Picture(string from, string to, uint width = 240, uint height = 120)
    {
        using var image = new MagickImage($"gradient:{from}-{to}", width, height) { Format = MagickFormat.Png };
        return image.ToByteArray();
    }

    /// <summary>The styles of a text: OpenOffice.org's own names, an A4 page of inches with a header and a footer.</summary>
    public static string TextStyles() => Styles(
        """
        <style:default-style style:family="graphics"><style:properties draw:start-line-spacing-horizontal="0.1114inch" fo:color="#000000" fo:font-family="Liberation Serif" fo:font-size="12pt" fo:language="en" fo:country="US" style:font-size-asian="12pt" style:text-autospace="ideograph-alpha"/></style:default-style>
        <style:default-style style:family="paragraph"><style:properties fo:color="#000000" fo:font-family="Liberation Serif" fo:font-size="12pt" fo:language="en" fo:country="US" style:font-size-asian="12pt" style:font-size-complex="12pt" fo:hyphenate="false" style:tab-stop-distance="0.4925inch"/></style:default-style>
        <style:style style:name="Standard" style:family="paragraph" style:class="text"/>
        <style:style style:name="Text body" style:family="paragraph" style:parent-style-name="Standard" style:class="text"><style:properties fo:margin-top="0inch" fo:margin-bottom="0.0835inch"/></style:style>
        <style:style style:name="Heading" style:family="paragraph" style:parent-style-name="Standard" style:next-style-name="Text body" style:class="text"><style:properties fo:margin-top="0.1665inch" fo:margin-bottom="0.0835inch" fo:font-family="Liberation Sans" fo:font-size="14pt" fo:keep-with-next="true"/></style:style>
        <style:style style:name="Heading 1" style:family="paragraph" style:parent-style-name="Heading" style:next-style-name="Text body" style:class="text"><style:properties fo:font-size="18pt" fo:font-weight="bold" fo:color="#1f4e79"/></style:style>
        <style:style style:name="Heading 2" style:family="paragraph" style:parent-style-name="Heading" style:next-style-name="Text body" style:class="text"><style:properties fo:font-size="14pt" fo:font-style="italic" fo:font-weight="bold"/></style:style>
        <style:style style:name="Table Contents" style:family="paragraph" style:parent-style-name="Text body" style:class="extra"/>
        <style:style style:name="Header" style:family="paragraph" style:parent-style-name="Standard" style:class="extra"><style:properties fo:font-size="9pt" fo:color="#666666"/></style:style>
        <style:style style:name="Footnote" style:family="paragraph" style:parent-style-name="Standard" style:class="extra"><style:properties fo:margin-left="0.1965inch" fo:text-indent="-0.1965inch" fo:font-size="10pt"/></style:style>
        <style:style style:name="Graphics" style:family="graphics"><style:properties text:anchor-type="paragraph" svg:x="0inch" svg:y="0inch" style:wrap="dynamic" style:vertical-pos="top" style:vertical-rel="paragraph" style:horizontal-pos="center" style:horizontal-rel="paragraph"/></style:style>
        <style:style style:name="Frame" style:family="graphics"><style:properties text:anchor-type="paragraph" fo:margin-left="0.0791inch" fo:margin-right="0.0791inch" fo:padding="0.0591inch" fo:border="0.0008inch solid #000000"/></style:style>
        <text:footnotes-configuration style:num-format="1" text:start-value="0" text:footnotes-position="page" text:start-numbering-at="document"/>
        <text:endnotes-configuration style:num-format="i" text:start-value="0"/>
        """,
        """
        <style:page-master style:name="pm1"><style:properties fo:page-width="8.2673inch" fo:page-height="11.6925inch" style:print-orientation="portrait" fo:margin-top="0.7874inch" fo:margin-bottom="0.7874inch" fo:margin-left="0.9843inch" fo:margin-right="0.7874inch"/>
        <style:header-style><style:properties fo:min-height="0.3inch" fo:margin-left="0inch" fo:margin-right="0inch" fo:margin-bottom="0.1965inch"/></style:header-style><style:footer-style/></style:page-master>
        """,
        """
        <style:master-page style:name="Standard" style:page-master-name="pm1"><style:header><text:p text:style-name="Header">Allotment club<text:tab-stop/>page <text:page-number text:select-page="current">1</text:page-number></text:p></style:header></style:master-page>
        """);

    /// <summary>A text with headings, formatting, lists, a table with a table in a cell, a picture, a text box, notes, a comment and a change.</summary>
    public static byte[] Writer(string type = "writer")
    {
        const string Automatic =
            """
            <style:style style:name="P1" style:family="paragraph" style:parent-style-name="Text body"><style:properties fo:text-align="center" style:justify-single-word="false" fo:margin-left="0.5inch" fo:text-indent="0inch" fo:background-color="#fff2cc" style:break-inside="avoid"><style:tab-stops><style:tab-stop style:position="4inch" style:type="right" style:leader-char="."/></style:tab-stops></style:properties></style:style>
            <style:style style:name="P2" style:family="paragraph" style:parent-style-name="Text body" style:list-style-name="L1"/>
            <style:style style:name="P3" style:family="paragraph" style:parent-style-name="Text body" style:list-style-name="L2"/>
            <style:style style:name="P4" style:family="paragraph" style:parent-style-name="Text body"><style:properties fo:margin-left="0inch" fo:text-indent="0inch"><style:tab-stops><style:tab-stop style:position="4inch" style:type="right" style:leader-char="."/></style:tab-stops></style:properties></style:style>
            <style:style style:name="T1" style:family="text"><style:properties fo:font-weight="bold" style:font-weight-asian="bold"/></style:style>
            <style:style style:name="T2" style:family="text"><style:properties style:text-underline="bold-wave" style:text-underline-color="#ff0000"/></style:style>
            <style:style style:name="T3" style:family="text"><style:properties style:text-crossing-out="single-line"/></style:style>
            <style:style style:name="T4" style:family="text"><style:properties style:text-background-color="#ffff00" fo:color="#0000ff" fo:font-style="italic"/></style:style>
            <style:style style:name="fr1" style:family="graphics" style:parent-style-name="Graphics"><style:properties style:wrap="none" style:horizontal-pos="center" style:horizontal-rel="paragraph"/></style:style>
            <style:style style:name="fr2" style:family="graphics" style:parent-style-name="Frame"><style:properties style:wrap="none" fo:background-color="#e2f0d9" draw:transparency="0%"/></style:style>
            <style:style style:name="Table1" style:family="table"><style:properties style:width="6inch" table:align="left"/></style:style>
            <style:style style:name="Table1.A" style:family="table-column"><style:properties style:column-width="2inch"/></style:style>
            <style:style style:name="Table1.B" style:family="table-column"><style:properties style:column-width="4inch"/></style:style>
            <style:style style:name="Table1.A1" style:family="table-cell"><style:properties fo:background-color="#d9e2f3" fo:vertical-align="middle" fo:padding="0.0382inch" fo:border="0.0139inch solid #1f4e79"/></style:style>
            <style:style style:name="Table1.A2" style:family="table-cell"><style:properties fo:padding="0.0382inch" fo:border="0.0008inch solid #000000"/></style:style>
            <style:style style:name="Table2" style:family="table"><style:properties style:width="3.9inch" table:align="margins"/></style:style>
            <style:style style:name="Table2.A" style:family="table-column"><style:properties style:column-width="1.95inch"/></style:style>
            <text:list-style style:name="L1"><text:list-level-style-number text:level="1" style:num-suffix="." style:num-format="1"><style:properties text:space-before="0.25inch" text:min-label-width="0.25inch"/></text:list-level-style-number>
            <text:list-level-style-number text:level="2" style:num-suffix=")" style:num-format="a"><style:properties text:space-before="0.5inch" text:min-label-width="0.25inch"/></text:list-level-style-number></text:list-style>
            <text:list-style style:name="L2"><text:list-level-style-bullet text:level="1" text:bullet-char="•"><style:properties text:space-before="0.25inch" text:min-label-width="0.25inch" style:font-name="StarSymbol"/></text:list-level-style-bullet></text:list-style>
            """;
        const string Body =
            """
            <text:tracked-changes><text:changed-region text:id="ct1"><text:insertion><office:change-info office:chg-author="Robin" office:chg-date-time="2004-05-01T10:00:00"/></text:insertion></text:changed-region></text:tracked-changes>
            <text:sequence-decls><text:sequence-decl text:display-outline-level="0" text:name="Table"/></text:sequence-decls>
            <text:h text:style-name="Heading 1" text:level="1">Spring work day</text:h>
            <text:p text:style-name="Text body">Meet at the <text:span text:style-name="T1">north gate</text:span>, bring <text:span text:style-name="T2">gloves</text:span>, <text:span text:style-name="T3">no dogs</text:span> and <text:span text:style-name="T4">a hat</text:span>.<text:footnote text:id="ftn1"><text:footnote-citation>1</text:footnote-citation><text:footnote-body><text:p text:style-name="Footnote">The south gate stays closed.</text:p></text:footnote-body></text:footnote> See <text:a xlink:type="simple" xlink:href="http://example.org/plan">the plan</text:a><text:change-start text:change-id="ct1"/> and the map<text:change-end text:change-id="ct1"/>.<office:annotation office:author="Robin" office:create-date="2004-05-02" office:create-date-string="05/02/2004" office:display="true"><text:p>Ask about parking</text:p></office:annotation></text:p>
            <text:p text:style-name="P1">Centred on yellow</text:p>
            <text:p text:style-name="P4">Seeds<text:tab-stop/>12.50</text:p>
            <text:h text:style-name="Heading 2" text:level="2">Jobs</text:h>
            <text:ordered-list text:style-name="L1"><text:list-item><text:p text:style-name="P2">Dig the beds</text:p><text:ordered-list><text:list-item><text:p text:style-name="P2">by the fence</text:p></text:list-item></text:ordered-list></text:list-item><text:list-item><text:p text:style-name="P2">Paint the shed</text:p></text:list-item></text:ordered-list>
            <text:unordered-list text:style-name="L2"><text:list-item><text:p text:style-name="P3">Spades</text:p></text:list-item><text:list-item><text:p text:style-name="P3">Brushes</text:p></text:list-item></text:unordered-list>
            <table:table table:name="Table1" table:style-name="Table1"><table:table-column table:style-name="Table1.A"/><table:table-column table:style-name="Table1.B"/>
            <table:table-header-rows><table:table-row><table:table-cell table:style-name="Table1.A1" table:value-type="string"><text:p text:style-name="Table Contents">Bed</text:p></table:table-cell><table:table-cell table:style-name="Table1.A1" table:value-type="string"><text:p text:style-name="Table Contents">Planting</text:p></table:table-cell></table:table-row></table:table-header-rows>
            <table:table-row><table:table-cell table:style-name="Table1.A2" table:value-type="float" table:value="7"><text:p text:style-name="Table Contents">7</text:p></table:table-cell><table:table-cell><table:sub-table table:style-name="Table2"><table:table-column table:style-name="Table2.A" table:number-columns-repeated="2"/><table:table-row><table:table-cell table:style-name="Table1.A2"><text:p text:style-name="Table Contents">Beans</text:p></table:table-cell><table:table-cell table:style-name="Table1.A2"><text:p text:style-name="Table Contents">Peas</text:p></table:table-cell></table:table-row></table:sub-table></table:table-cell></table:table-row></table:table>
            <text:p text:style-name="Text body"><draw:image draw:style-name="fr1" draw:name="Graphic1" text:anchor-type="paragraph" svg:width="2.5inch" svg:height="1.25inch" draw:z-index="0" xlink:href="#Pictures/beds.png" xlink:type="simple" xlink:show="embed" xlink:actuate="onLoad"><svg:desc>The beds</svg:desc></draw:image></text:p>
            <text:p text:style-name="Text body"><draw:text-box draw:style-name="fr2" draw:name="Frame1" text:anchor-type="as-char" svg:width="3inch" fo:min-height="0.5inch" draw:z-index="1"><text:p text:style-name="Text body">Tea at four</text:p></draw:text-box></text:p>
            <text:p text:style-name="Text body">The end<text:endnote text:id="ftn2"><text:endnote-citation>i</text:endnote-citation><text:endnote-body><text:p text:style-name="Standard">Thanks to all</text:p></text:endnote-body></text:endnote></text:p>
            """;
        return Package(type, Content("text", Automatic, Body, "<style:font-decl style:name=\"StarSymbol\" fo:font-family=\"StarSymbol\" style:font-charset=\"x-symbol\"/>"),
            TextStyles(), "Work day", ("Pictures/beds.png", Picture("#6aa84f", "#274e13")));
    }

    /// <summary>A sheet with a heading row, a number, a date, a sum, a merged cell and a second sheet.</summary>
    public static byte[] Calc() => Package("calc", Content("spreadsheet",
        """
        <number:date-style style:name="N37" number:automatic-order="true"><number:month number:style="long"/><number:text>/</number:text><number:day number:style="long"/><number:text>/</number:text><number:year number:style="long"/></number:date-style>
        <number:number-style style:name="N2"><number:number number:decimal-places="2" number:min-integer-digits="1"/></number:number-style>
        <style:style style:name="co1" style:family="table-column"><style:properties fo:break-before="auto" style:column-width="1.5inch"/></style:style>
        <style:style style:name="ro1" style:family="table-row"><style:properties style:row-height="0.2inch" style:use-optimal-row-height="true"/></style:style>
        <style:style style:name="ta1" style:family="table" style:master-page-name="Default"><style:properties table:display="true"/></style:style>
        <style:style style:name="ce1" style:family="table-cell" style:parent-style-name="Default"><style:properties fo:background-color="#d9e2f3" fo:font-weight="bold" fo:text-align="center" style:text-align-source="fix" fo:border="0.0008inch solid #000000"/></style:style>
        <style:style style:name="ce2" style:family="table-cell" style:parent-style-name="Default" style:data-style-name="N2"/>
        <style:style style:name="ce3" style:family="table-cell" style:parent-style-name="Default" style:data-style-name="N37"/>
        """,
        """
        <table:table table:name="Fees" table:style-name="ta1"><table:table-column table:style-name="co1" table:number-columns-repeated="3" table:default-cell-style-name="Default"/>
        <table:table-row table:style-name="ro1"><table:table-cell table:style-name="ce1"><text:p>Plot</text:p></table:table-cell><table:table-cell table:style-name="ce1"><text:p>Paid</text:p></table:table-cell><table:table-cell table:style-name="ce1"><text:p>Fee</text:p></table:table-cell></table:table-row>
        <table:table-row table:style-name="ro1"><table:table-cell><text:p>North 7</text:p></table:table-cell><table:table-cell table:style-name="ce3" table:value-type="date" table:date-value="2004-05-01"><text:p>05/01/2004</text:p></table:table-cell><table:table-cell table:style-name="ce2" table:value-type="float" table:value="12.5"><text:p>12.50</text:p></table:table-cell></table:table-row>
        <table:table-row table:style-name="ro1"><table:table-cell table:number-columns-spanned="2" table:number-rows-spanned="1"><text:p>Total</text:p></table:table-cell><table:covered-table-cell/><table:table-cell table:style-name="ce2" table:value-type="float" table:formula="=SUM([.C2:.C2])" table:value="12.5"><text:p>12.50</text:p></table:table-cell></table:table-row></table:table>
        <table:table table:name="Notes" table:style-name="ta1"><table:table-column table:style-name="co1" table:default-cell-style-name="Default"/><table:table-row table:style-name="ro1"><table:table-cell><text:p>Second sheet</text:p></table:table-cell></table:table-row></table:table>
        """),
        Styles("<style:default-style style:family=\"table-cell\"><style:properties style:decimal-places=\"2\" fo:font-family=\"Liberation Sans\" fo:font-size=\"10pt\"/></style:default-style><style:style style:name=\"Default\" style:family=\"table-cell\"/>",
            "<style:page-master style:name=\"pm1\"><style:properties fo:page-width=\"8.2673inch\" fo:page-height=\"11.6925inch\" fo:margin-left=\"0.7874inch\" fo:margin-right=\"0.7874inch\" fo:margin-top=\"0.7874inch\" fo:margin-bottom=\"0.7874inch\"/></style:page-master>",
            "<style:master-page style:name=\"Default\" style:page-master-name=\"pm1\"/>"), "Fees");

    /// <summary>A slide or a drawing page of 28 × 21 cm: a title, an outline with bullets, a shape half see-through and a picture.</summary>
    public static byte[] Slide(bool presentation)
    {
        const string Automatic =
            """
            <style:style style:name="dp1" style:family="drawing-page"><style:properties presentation:background-visible="true" presentation:background-objects-visible="true"/></style:style>
            <style:style style:name="gr1" style:family="graphics" style:parent-style-name="standard"><style:properties draw:fill="solid" draw:fill-color="#ff0000" draw:transparency="50%" draw:stroke="solid" svg:stroke-width="0.05inch" svg:stroke-color="#0000ff" draw:textarea-horizontal-align="center" draw:textarea-vertical-align="middle" fo:margin-left="0inch"/></style:style>
            <style:style style:name="gr2" style:family="graphics" style:parent-style-name="standard"><style:properties draw:stroke="none" draw:fill="none"/></style:style>
            <style:style style:name="pr1" style:family="presentation" style:parent-style-name="Default-title"><style:properties draw:auto-grow-height="true" fo:min-height="1.2inch"/></style:style>
            <style:style style:name="pr2" style:family="presentation" style:parent-style-name="Default-outline1"><style:properties fo:min-height="3inch"/></style:style>
            <style:style style:name="P1" style:family="paragraph"><style:properties fo:text-align="center"/></style:style>
            <style:style style:name="T1" style:family="text"><style:properties fo:font-size="40pt" fo:color="#1f4e79"/></style:style>
            """;
        var title = presentation
            ? "<draw:text-box presentation:style-name=\"pr1\" draw:layer=\"layout\" svg:width=\"9.9inch\" svg:height=\"1.3inch\" svg:x=\"0.5inch\" svg:y=\"0.4inch\" presentation:class=\"title\"><text:p text:style-name=\"P1\"><text:span text:style-name=\"T1\">Garden year</text:span></text:p></draw:text-box>"
              + "<draw:text-box presentation:style-name=\"pr2\" draw:layer=\"layout\" svg:width=\"5inch\" svg:height=\"3inch\" svg:x=\"0.5inch\" svg:y=\"2inch\" presentation:class=\"outline\"><text:unordered-list><text:list-item><text:p>Dig in spring</text:p></text:list-item><text:list-item><text:p>Water in summer</text:p></text:list-item></text:unordered-list></draw:text-box>"
            : "<draw:text-box draw:style-name=\"gr2\" draw:layer=\"layout\" svg:width=\"9.9inch\" svg:height=\"1.3inch\" svg:x=\"0.5inch\" svg:y=\"0.4inch\"><text:p text:style-name=\"P1\"><text:span text:style-name=\"T1\">Garden plan</text:span></text:p></draw:text-box>";
        var body = "<draw:page draw:name=\"page1\" draw:style-name=\"dp1\" draw:id=\"1\" draw:master-page-name=\"Default\">" + title
            + "<draw:rect draw:style-name=\"gr1\" draw:text-style-name=\"P1\" draw:layer=\"layout\" svg:width=\"2inch\" svg:height=\"1.5inch\" svg:x=\"6.5inch\" svg:y=\"2.5inch\"><text:p text:style-name=\"P1\">Shed</text:p></draw:rect>"
            + "<draw:image draw:style-name=\"gr2\" draw:layer=\"layout\" svg:width=\"2inch\" svg:height=\"1inch\" svg:x=\"6.5inch\" svg:y=\"5inch\" xlink:href=\"#Pictures/beds.png\" xlink:type=\"simple\" xlink:show=\"embed\" xlink:actuate=\"onLoad\"/></draw:page>";
        var styles = Styles(
            """
            <style:default-style style:family="graphics"><style:properties fo:font-family="Liberation Sans" fo:font-size="24pt" fo:color="#000000"/></style:default-style>
            <style:style style:name="standard" style:family="graphics"><style:properties draw:stroke="solid" svg:stroke-width="0inch" svg:stroke-color="#000000" draw:fill="solid" draw:fill-color="#00b8ff" fo:margin-left="0inch" fo:margin-right="0inch" fo:font-size="24pt"/></style:style>
            """,
            """
            <style:page-master style:name="PM0"><style:properties fo:margin-top="0inch" fo:margin-bottom="0inch" fo:margin-left="0inch" fo:margin-right="0inch" fo:page-width="11.0236inch" fo:page-height="8.2677inch" style:print-orientation="landscape"/></style:page-master>
            <style:style style:name="dp0" style:family="drawing-page"><style:properties draw:background-size="border" draw:fill="none"/></style:style>
            """,
            """
            <draw:layer-set><draw:layer draw:name="layout"/></draw:layer-set>
            <style:master-page style:name="Default" style:page-master-name="PM0" draw:style-name="dp0">
            <style:style style:name="Default-title" style:family="presentation"><style:properties draw:stroke="none" draw:fill="none" fo:text-align="center" fo:font-size="44pt"/></style:style>
            <style:style style:name="Default-outline1" style:family="presentation"><style:properties draw:stroke="none" draw:fill="none" fo:margin-left="0.4725inch" fo:margin-top="0.1965inch" fo:text-indent="-0.3543inch" fo:font-size="28pt"><text:list-style><text:list-level-style-bullet text:level="1" text:bullet-char="●"><style:properties style:font-name="StarSymbol" fo:color="#1f4e79" fo:font-size="45%"/></text:list-level-style-bullet></text:list-style></style:properties></style:style>
            </style:master-page>
            """);
        return Package(presentation ? "impress" : "draw", Content(presentation ? "presentation" : "drawing", Automatic, body), styles, "Garden",
            ("Pictures/beds.png", Picture("#6aa84f", "#274e13")));
    }
}
