// Form controls of a binary HWP (Hwp/Binary/FormProperties.cs, HwpToHwpx.Forms.cs, HwpxToHwp.Forms.cs): the property
// text under the control read into HWPX elements and written back, and property texts that are cut or lie about their
// lengths. The files are built here, record by record.

using System.IO.Compression;
using System.Xml.Linq;
using Filee.Engines.Hwp.Binary;
using Filee.Engines.Hwp.Hwpx;

namespace Filee.Engines.Tests;

public sealed class HwpFormControlTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const int FormTag = 91;

    private const string Common = "CommonSet:set:214:Name:wstring:2:C1 ForeColor:int:16711680 BackColor:int:13689072 GroupName:wstring:1:g TabStop:bool:1 TabOrder:int:3 Enabled:bool:1 BorderType:int:5 DrawFrame:bool:1 Command:wstring:0: Editable:bool:1 Printable:bool:1  ";

    /// <summary>A set with its length counted.</summary>
    private static string Set(string name, string items) => $"{name}:set:{items.Length}:{items} ";

    private static string Properties(string own) =>
        Set("CommonSet", Common[(Common.IndexOf("214:", StringComparison.Ordinal) + 4)..^1]) + Set("CharShapeSet", "CharShapeID:int:0 FollowContext:bool:0 AutoSize:bool:0 WordWrap:bool:0 ") + own;

    /// <summary>An HWP with one form control of <paramref name="kind"/> after "앞", laid out like a character (9000 × 2000).</summary>
    private string Hwp(string kind, string properties)
    {
        var builder = new HwpBuilder().PlainDocInfo().SectionStart();
        builder.Section.Add(HwpBuilder.Record(66, 0, HwpBuilder.Bytes(10, 0x800, (ushort)0, (byte)0, (byte)0, (ushort)1, (ushort)0, (ushort)0, 0, (ushort)0)));
        builder.Section.Add(HwpBuilder.Record(67, 1, HwpBuilder.Bytes((ushort)'앞', HwpBuilder.Control(11, "form"), (ushort)13)));
        builder.Section.Add(HwpBuilder.Record(68, 1, HwpBuilder.Bytes(0, 0)));
        builder.Section.Add(HwpBuilder.Record(71, 1, HwpBuilder.Bytes(HwpBuilder.Id("form"), 0x002A6211, 0, 0, 9000, 2000, 7, (short)10, (short)20, (short)0, (short)0, 1, 0, "")));
        builder.Section.Add(HwpBuilder.Record(FormTag, 2, HwpBuilder.Bytes(HwpBuilder.Id(kind), HwpBuilder.Id(kind), properties.Length, properties)));
        var path = Path.Combine(fx.NewFolder(), "form.hwp");
        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    private static List<XElement> Controls(string hwpx)
    {
        using var zip = ZipFile.OpenRead(hwpx);
        using var section = zip.GetEntry("Contents/section0.xml")!.Open();
        return XDocument.Load(section).Descendants().Where(e => FormProperties.Kinds.Values.Contains(e.Name.LocalName)).ToList();
    }

    private (XElement Control, HTextBox Drawn, HLeftOut LeftOut) Read(string path)
    {
        var hwpx = path + "x";
        HwpReader.ToHwpx(path, hwpx);
        var document = HwpReader.ReadForLayout(path, Path.Combine(fx.NewFolder(), "media"));
        return (Assert.Single(Controls(hwpx)),
            Assert.Single(document.Sections[0].Blocks.OfType<HParagraph>().SelectMany(p => p.Inlines).OfType<HTextBox>()), document.LeftOut);
    }

    private static string Text(HTextBox box) => string.Concat(box.Blocks.OfType<HParagraph>().SelectMany(p => p.Inlines).OfType<HText>().Select(t => t.Text));

    [Fact]
    public void A_check_box_comes_with_its_state_caption_colours_size_and_place()
    {
        var (control, drawn, leftOut) = Read(Hwp("+cbt", Properties(Set("ButtonSet", "Caption:wstring:5:동의: 1 Value:int:1 TriState:bool:0 BackStyle:int:0 "))));

        Assert.Equal("checkBtn", control.Name.LocalName);
        Assert.Equal(("동의: 1", "CHECKED", "TRANSPARENT", "C1", "#0000FF", "#F0E0D0", "3", "5"),
            ((string?)control.Attribute("caption"), (string?)control.Attribute("value"), (string?)control.Attribute("backStyle"), (string?)control.Attribute("name"),
                (string?)control.Attribute("foreColor"), (string?)control.Attribute("backColor"), (string?)control.Attribute("tabOrder"), (string?)control.Attribute("borderTypeIDRef")));
        Assert.Equal((9000, 2000, (HAnchor?)null, (string?)null), (drawn.Width, drawn.Height, drawn.Anchor, drawn.Fill));
        Assert.Equal(new HInsets(10, 20, 0, 0), drawn.OuterMargin);
        Assert.IsType<HTextBox>(((HParagraph)drawn.Blocks[0]).Inlines[0]); // the square with a check in it
        Assert.Equal(" 동의: 1", Text(drawn));
        Assert.True(leftOut.IsEmpty);
    }

    [Theory]
    [InlineData("+pbt", "btn", "ButtonSet", "Caption:wstring:2:확인 ", "확인")]
    [InlineData("+rbt", "radioBtn", "ButtonSet", "Caption:wstring:1:남 RadioGroupName:wstring:1:s Value:int:0 ", " 남")]
    [InlineData("+cob", "comboBox", "ComboBoxSet", "ListBoxRows:int:4 Text:wstring:3:둘 셋 ListBoxWidth:int:0 EditEnable:bool:1 ", "둘 셋")]
    [InlineData("+edt", "edit", "EditSet", "Text:wstring:8:홍: \"a\" 2 MultiLine:bool:0 PasswordChar:wstring:0: MaxLength:int:9 ", "홍: \"a\" 2")]
    [InlineData("+edt", "edit", "EditSet", "Text:wstring:4:1234 PasswordChar:wstring:1:* ", "****")]
    public void Every_kind_of_control_is_drawn_with_its_text(string kind, string element, string set, string items, string text)
    {
        var (control, drawn, leftOut) = Read(Hwp(kind, Properties(Set(set, items))));

        Assert.Equal((element, text), (control.Name.LocalName, Text(drawn)));
        Assert.Equal(HLineWrap.Keep, ((HParagraph)drawn.Blocks[0]).Format.Layout?.Breaking?.LineWrap); // one line, unless it says otherwise
        Assert.True(leftOut.IsEmpty);
    }

    [Fact]
    public void A_control_of_an_unknown_kind_or_without_properties_is_left_out_and_counted()
    {
        foreach (var path in new[] { Hwp("+xyz", Properties("")), Hwp("+cbt", ""), Hwp("+cbt", "no items here") })
        {
            var document = HwpReader.ReadForLayout(path, Path.Combine(fx.NewFolder(), "media"));

            Assert.Equal(1, document.LeftOut[HLeftOutKind.FormControl]);
            Assert.Empty(document.Sections[0].Blocks.OfType<HParagraph>().SelectMany(p => p.Inlines).OfType<HTextBox>());
            Assert.Contains("앞", string.Concat(document.Sections[0].Blocks.OfType<HParagraph>().SelectMany(p => p.Inlines).OfType<HText>().Select(t => t.Text)));
        }
    }

    [Fact]
    public void Property_texts_that_are_cut_or_lie_about_their_lengths_end_where_the_text_does()
    {
        Assert.Equal("ab", FormProperties.Parse("Caption:wstring:2147483647:ab").Text("Caption"));
        Assert.Equal("", FormProperties.Parse("Caption:wstring:99999999999:ab").Text("Caption"));
        Assert.Equal("", FormProperties.Parse("Caption:wstring:-1:ab").Text("Caption"));
        Assert.Equal("abc", FormProperties.Parse("S:set:5000:Caption:wstring:3:abc ").Set("S").Text("Caption"));
        // A text inside a set doesn't reach past the set's own end.
        Assert.Equal("ab", FormProperties.Parse("S:set:20:Caption:wstring:9:abcdefghi ").Set("S").Text("Caption"));
        Assert.Equal(7, FormProperties.Parse("Value:int:7").Number("Value"));
        Assert.Equal(1, FormProperties.Parse("Value:int:x ").Number("Value", 1));
        Assert.Equal(5, FormProperties.Parse("Value:int:5 Value:int:6 ").Number("Value"));
        Assert.True(FormProperties.Parse(":::::").IsEmpty);
        Assert.True(FormProperties.Parse("").IsEmpty);

        // Sets in sets are read a few deep, however many the text claims.
        var nested = string.Concat(Enumerable.Repeat("S:set:9999999:", 4000)) + "V:int:1 ";
        var set = FormProperties.Parse(nested);
        for (var depth = 0; depth < 10; depth++)
            set = set.Set("S");
        Assert.True(set.IsEmpty);
    }

    [Fact]
    public void Controls_written_to_hwp_come_back_as_they_were()
    {
        var folder = fx.NewFolder();
        var (hwpx, hwp, back) = (Path.Combine(folder, "a.hwpx"), Path.Combine(folder, "a.hwp"), Path.Combine(folder, "b.hwpx"));
        const string Shared = "foreColor=\"#112233\" backColor=\"#F0E0D0\" groupName=\"g: 1\" tabStop=\"0\" editable=\"0\" tabOrder=\"4\" enabled=\"0\" borderTypeIDRef=\"2\" drawFrame=\"0\" printable=\"0\" command=\"c d\"";
        static string Control(string name, string own, string inner = "") =>
            $"<hp:{name} id=\"77\" zOrder=\"3\" numberingType=\"NONE\" textWrap=\"SQUARE\" textFlow=\"BOTH_SIDES\" lock=\"0\" dropcapstyle=\"None\" {own} name=\"이름\" {Shared}>" +
            $"<hp:formCharPr charPrIDRef=\"1\" followContext=\"1\" autoSz=\"1\" wordWrap=\"1\"/>{inner}" +
            "<hp:sz width=\"7087\" widthRelTo=\"ABSOLUTE\" height=\"1984\" heightRelTo=\"ABSOLUTE\" protect=\"0\"/>" +
            "<hp:pos treatAsChar=\"1\" affectLSpacing=\"0\" flowWithText=\"1\" allowOverlap=\"1\" holdAnchorAndSO=\"0\" vertRelTo=\"PARA\" horzRelTo=\"COLUMN\" vertAlign=\"TOP\" horzAlign=\"LEFT\" vertOffset=\"0\" horzOffset=\"0\"/>" +
            $"<hp:outMargin left=\"1\" right=\"2\" top=\"3\" bottom=\"4\"/></hp:{name}>";
        HangulCharacterTests.Package(hwpx,
            Control("btn", "caption=\"확인: 예\" value=\"UNCHECKED\" radioGroupName=\"\" triState=\"0\" backStyle=\"OPAQUE\"") +
            Control("checkBtn", "caption=\"\" value=\"INDETERMINATE\" radioGroupName=\"\" triState=\"1\" backStyle=\"TRANSPARENT\"") +
            Control("radioBtn", "caption=\"남\" value=\"CHECKED\" radioGroupName=\"성별\" triState=\"0\" backStyle=\"OPAQUE\"") +
            Control("comboBox", "listBoxRows=\"4\" listBoxWidth=\"9\" editEnable=\"0\" selectedValue=\"둘\"") +
            Control("edit", "multiLine=\"1\" passwordChar=\"*\" maxLength=\"10\" scrollBars=\"BOTH\" tabKeyBehavior=\"INSERT_TAB\" numOnly=\"1\" readOnly=\"1\" alignText=\"CENTER\"",
                "<hp:text>a &lt; b: \"c\"  d</hp:text>"));

        HwpxToHwp.Write(hwpx, hwp);
        Assert.True(HwpReader.ToHwpx(hwp, back).IsEmpty);

        var (before, after) = (Controls(hwpx), Controls(back));
        Assert.Equal(5, after.Count);
        foreach (var (one, other) in before.Zip(after))
            Assert.True(XNode.DeepEquals(Plain(one), Plain(other)), $"{one}\n{other}");
    }

    /// <summary>A list box or scroll bar of a <paramref name="width"/> × <paramref name="height"/> box, as the reader draws it.</summary>
    private HTextBox Drawn(string name, string own, string inner, int width, int height, bool grouped = false)
    {
        var path = Path.Combine(fx.NewFolder(), "a.hwpx");
        var size = $"<hp:sz width=\"{width}\" widthRelTo=\"ABSOLUTE\" height=\"{height}\" heightRelTo=\"ABSOLUTE\" protect=\"0\"/>";
        var control = $"<hp:{name} id=\"77\" {own} backColor=\"#F0E0D0\" drawFrame=\"1\"><hp:formCharPr charPrIDRef=\"0\"/>{inner}{size}<hp:pos treatAsChar=\"1\"/></hp:{name}>";
        HangulCharacterTests.Package(path, grouped ? $"<hp:container id=\"78\"><hp:sz width=\"20000\" height=\"20000\"/><hp:pos treatAsChar=\"1\"/>{control}</hp:container>" : control);
        var document = HwpxReader.ReadForLayout(path, Path.Combine(fx.NewFolder(), "media"));
        Assert.True(document.LeftOut.IsEmpty);
        return Assert.Single(document.Sections[0].Blocks.OfType<HParagraph>().SelectMany(p => p.Inlines).OfType<HTextBox>());
    }

    [Theory]
    [InlineData("topIdx=\"0\" selectedValue=\"v1\"", 1)]
    [InlineData("topIdx=\"0\" selectedValue=\"항목 1\"", 1)] // its wording, not its value
    [InlineData("topIdx=\"3\" selectedValue=\"v1\"", -1)]
    [InlineData("topIdx=\"3\" selectedValue=\"\"", -1)]
    [InlineData("topIdx=\"-5\"", -1)]
    public void A_list_box_shows_the_rows_its_height_has_from_its_first_one_on(string own, int chosen)
    {
        var items = string.Concat(Enumerable.Range(0, 10).Select(i => $"<hp:listItem displayText=\"항목 {i}\" value=\"v{i}\"/>"));
        foreach (var grouped in new[] { false, true })
        {
            var box = Drawn("listBox", $"itemHeight=\"1500\" {own}", items, 9000, 6200, grouped);

            var first = own.Contains("\"3\"", StringComparison.Ordinal) ? 3 : 0;
            Assert.Equal((9000, 6200, "#F0E0D0", grouped), (box.Width, box.Height, box.Fill, box.Anchor is not null));
            Assert.Equal(Enumerable.Range(first, 4).Select(i => $"항목 {i}"), box.Blocks.Cast<HParagraph>().Select(p => HDocumentWalker.Text(p.Inlines)));
            Assert.Equal(chosen, box.Blocks.FindIndex(b => ((HParagraph)b).Format.Layout?.Border?.Fill is not null));
        }
    }

    [Fact]
    public void A_list_box_that_claims_too_much_draws_no_more_than_it_shows()
    {
        var items = string.Concat(Enumerable.Range(0, 300).Select(i => $"<hp:listItem displayText=\"{new string('가', 40)}{i}\" value=\"{i * 7919}\"/>"));
        var box = Drawn("listBox", "itemHeight=\"1\" topIdx=\"2147483647\"", items, 9000, int.MaxValue);
        Assert.Equal("가가가가가가가가", HDocumentWalker.Text(Assert.IsType<HParagraph>(Assert.Single(box.Blocks)).Inlines));

        Assert.Equal(200, Drawn("listBox", "itemHeight=\"-1\" topIdx=\"0\"", items, 9000, int.MaxValue).Blocks.Count);
        Assert.Empty(Drawn("listBox", "", "", 0, 0).Blocks);
    }

    [Theory]
    [InlineData("HORIZONTAL", 12000, 1000, 0, 1000)]
    [InlineData("HORIZONTAL", 12000, 1000, 45, 5500)]
    [InlineData("HORIZONTAL", 12000, 1000, 900, 10000)] // past the end
    [InlineData("VERTICAL", 1000, 12000, 45, 5500)]
    [InlineData("", 1000, 12000, 45, 5500)]
    public void A_scroll_bar_has_a_button_at_each_end_and_its_thumb_where_its_value_is(string type, int width, int height, int value, int at)
    {
        var box = Drawn("scrollBar", $"min=\"0\" max=\"90\" page=\"10\" value=\"{value}\" type=\"{type}\"", "", width, height);

        var parts = Assert.IsType<HParagraph>(Assert.Single(box.Blocks)).Inlines.Cast<HShape>().ToList();
        var across = width > height;
        Assert.Equal([HShapeKind.Rectangle, HShapeKind.Polygon, HShapeKind.Rectangle, HShapeKind.Polygon, HShapeKind.Rectangle], parts.Select(p => p.Kind));
        Assert.Equal([0, 11000], new[] { parts[0], parts[2] }.Select(p => across ? p.Anchor!.HorizontalOffset : p.Anchor!.VerticalOffset));
        var thumb = parts[4];
        Assert.Equal((1000, 1000), (thumb.Width, thumb.Height)); // a tenth of what is between the buttons
        Assert.InRange(across ? thumb.Anchor!.HorizontalOffset : thumb.Anchor!.VerticalOffset, at - 1, at + 1);
    }

    [Fact]
    public void A_scroll_bar_without_a_range_or_a_size_has_no_thumb()
    {
        Assert.Equal(4, ((HParagraph)Drawn("scrollBar", "min=\"5\" max=\"5\" value=\"5\"", "", 9000, 1000).Blocks[0]).Inlines.Count);
        Assert.Equal(5, ((HParagraph)Drawn("scrollBar", "min=\"-2147483648\" max=\"2147483647\" page=\"2147483647\" value=\"2147483647\"", "", int.MaxValue, 1).Blocks[0]).Inlines.Count);
        Assert.Empty(Drawn("scrollBar", "min=\"0\" max=\"5\"", "", 0, 1000).Blocks);
    }

    /// <summary>The element without namespace declarations, its attributes in one order.</summary>
    private static XElement Plain(XElement element) => new(element.Name,
        element.Attributes().Where(a => !a.IsNamespaceDeclaration).OrderBy(a => a.Name.LocalName, StringComparer.Ordinal),
        element.HasElements ? element.Elements().Select(Plain) : element.Value);

    [Fact]
    public void A_combo_box_shows_its_chosen_value_as_its_list_words_it()
    {
        static XElement Combo(string inner) => XElement.Parse($"<comboBox selectedValue=\"2\">{inner}</comboBox>");

        Assert.Equal("둘", HwpxReader.ComboBoxText(Combo("<listItem displayText=\"하나\" value=\"1\"/><listItem displayText=\"둘\" value=\"2\"/>")));
        Assert.Equal("2", HwpxReader.ComboBoxText(Combo("<listItem displayText=\"하나\" value=\"1\"/>")));
        Assert.Equal("셋", HwpxReader.ComboBoxText(Combo("<text>셋</text>")));
    }
}
