// MindManager maps written in code for MindManagerTests and MindMapFuzzTests: the package (Document.xml, pictures and
// icons beside it) as MindManager saves it, with the default styles a map holds. A flowchart of floating topics joined by
// arrows (made up: a holiday request), and an ordinary map with branches on both sides that uses the rest of the format.

using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace Filee.Engines.Tests;

internal static class MindManagerMaps
{
    public const string Namespaces = "xmlns:ap=\"http://schemas.mindjet.com/MindManager/Application/2003\" xmlns:cor=\"http://schemas.mindjet.com/MindManager/Core/2003\" "
                                     + "xmlns:pri=\"http://schemas.mindjet.com/MindManager/Primitive/2003\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\"";

    /// <summary>The defaults of a new flowchart map: Segoe UI, light grey boxes, right-angled arrows.</summary>
    public const string Styles = """
        <ap:StyleGroup>
        <ap:RootTopicDefaultsGroup><ap:DefaultColor FillColor="ff1f3b5c" LineColor="ff1f3b5c"/><ap:DefaultText PlainText="C"><ap:Font Size="16." Color="ffffffff" Name="Segoe UI" Bold="true"/></ap:DefaultText>
          <ap:DefaultSubTopicShape SubTopicShape="urn:mindjet:RoundedRectangle" LeftMargin="3." RightMargin="3." TopMargin="2." BottomMargin="2."/>
          <ap:DefaultTopicLayout Width="60." Padding="1."/><ap:DefaultSubTopicsShape SubTopicsConnectionStyle="urn:mindjet:Curve" SubTopicsGrowth="urn:mindjet:Horizontal" SubTopicsGrowthDirection="urn:mindjet:AutomaticHorizontal"/></ap:RootTopicDefaultsGroup>
        <ap:RootSubTopicDefaultsGroup Level="0"><ap:DefaultColor FillColor="ffe3eefb" LineColor="ff2f7ed8"/><ap:DefaultText PlainText="Main Topic"><ap:Font Size="12." Color="ff333333" Name="Segoe UI" Bold="false"/></ap:DefaultText>
          <ap:DefaultSubTopicShape SubTopicShape="urn:mindjet:Rectangle" LeftMargin="1." RightMargin="1." TopMargin="1." BottomMargin="1."/>
          <ap:DefaultTopicLayout Width="40." Padding="1."/><ap:DefaultSubTopicsShape SubTopicsConnectionStyle="urn:mindjet:RoundedElbow"/></ap:RootSubTopicDefaultsGroup>
        <ap:RootSubTopicDefaultsGroup Level="1"><ap:DefaultColor FillColor="00000000" LineColor="ff83838c"/><ap:DefaultText TextAlignment="urn:mindjet:Left" PlainText="Subtopic"><ap:Font Size="11." Color="ff333333" Name="Segoe UI"/></ap:DefaultText>
          <ap:DefaultSubTopicShape SubTopicShape="urn:mindjet:Line" LeftMargin="0.3" RightMargin="0.3" TopMargin="0.3" BottomMargin="0.3"/>
          <ap:DefaultTopicLayout Width="61." Padding="1."/></ap:RootSubTopicDefaultsGroup>
        <ap:CalloutTopicDefaultsGroup><ap:DefaultColor FillColor="ffffffff" LineColor="ff7f7f7f"/><ap:DefaultText PlainText="Callout"><ap:Font Size="12." Color="ff333333" Name="Segoe UI"/></ap:DefaultText>
          <ap:DefaultCalloutFloatingTopicShape CalloutFloatingTopicShape="urn:mindjet:None" LeftMargin="0.8" RightMargin="0.8" TopMargin="0.8" BottomMargin="0.8"/>
          <ap:DefaultTopicLayout Width="61." Padding="2."/></ap:CalloutTopicDefaultsGroup>
        <ap:LabelTopicDefaultsGroup><ap:DefaultColor FillColor="fff8f8f8" LineColor="ff7c7c7c"/><ap:DefaultText TextAlignment="urn:mindjet:Center" PlainText="Topic"><ap:Font Size="12." Color="ff333333" Name="Segoe UI"/></ap:DefaultText>
          <ap:DefaultLabelFloatingTopicShape LabelFloatingTopicShape="urn:mindjet:Rectangle" LeftMargin="2." RightMargin="2." TopMargin="2." BottomMargin="2."/>
          <ap:DefaultTopicLayout Width="30." Padding="1."/></ap:LabelTopicDefaultsGroup>
        <ap:RelationshipDefaultsGroup><ap:DefaultColor FillColor="00000000" LineColor="ff7f7f7f"/><ap:DefaultLineStyle LineDashStyle="urn:mindjet:Solid" LineWidth="1."/>
          <ap:DefaultConnectionStyle ConnectionShape="urn:mindjet:NoArrow" Index="0"/><ap:DefaultConnectionStyle ConnectionShape="urn:mindjet:Arrow" Index="1"/>
          <ap:DefaultRelationshipLineShape LineShape="urn:mindjet:RightAngle"/></ap:RelationshipDefaultsGroup>
        <ap:BoundaryDefaultsGroup><ap:DefaultLineStyle LineDashStyle="urn:mindjet:Dash" LineWidth="1.5"/><ap:DefaultBoundaryShape BoundaryShape="urn:mindjet:CurvedLine"/><ap:DefaultColor FillColor="30ffcc00" LineColor="ffcc8800"/></ap:BoundaryDefaultsGroup>
        <ap:Structure MainTopicLineWidth="0.5"/>
        <ap:BackgroundFill FillColor="ffffffff"/>
        <ap:BackgroundObjectDefaultsGroup><ap:DefaultColor FillColor="00ffffff" LineColor="ffb0b6bd"/><ap:DefaultLineStyle LineWidth="1."/><ap:DefaultText PlainText="Text Label"><ap:Font Size="12." Color="ff666666" Name="Segoe UI"/></ap:DefaultText></ap:BackgroundObjectDefaultsGroup>
        </ap:StyleGroup>
        """;

    public static string Escape(string text) => new XAttribute("a", text).ToString()[3..^1];

    /// <summary>A topic with <paramref name="inside"/> after its text.</summary>
    public static string Topic(string id, string text, string inside = "", string font = "<ap:Font/>") =>
        $"<ap:Topic OId=\"{id}\"><ap:Text PlainText=\"{Escape(text)}\" ReadOnly=\"false\">{font}</ap:Text>{inside}</ap:Topic>";

    public static string Offset(int x, int y) => $"<ap:Offset CX=\"{x}.\" CY=\"{y}.\"/>";

    public static string Shape(string name) => $"<ap:LabelFloatingTopicShape LabelFloatingTopicShape=\"urn:mindjet:{name}\"/>";

    public static string Fill(string argb) => $"<ap:Color FillColor=\"{argb}\"/>";

    public static string Icon(string name) => $"<ap:IconsGroup><ap:Icons><ap:Icon xsi:type=\"ap:StockIcon\" IconType=\"urn:mindjet:{name}\"/></ap:Icons></ap:IconsGroup>";

    public static string Done(int percent) => $"<ap:Task TaskPercentage=\"{percent}\"/>";

    /// <summary>An arrow; the ends are the handles' offsets, which name the sides it leaves and reaches.</summary>
    public static string Arrow(string from, (double X, double Y) leaving, string to, (double X, double Y) reaching, string? label = null, string inside = "", (double X, double Y) at = default) =>
        $"<ap:Relationship OId=\"{from}-{to}\">"
        + $"<ap:ConnectionGroup Index=\"0\"><ap:Connection CX=\"{leaving.X}\" CY=\"{leaving.Y}\" EndPointCX=\"0.\" EndPointCY=\"0.\"><cor:ObjectReference OIdRef=\"{from}\"/></ap:Connection></ap:ConnectionGroup>"
        + $"<ap:ConnectionGroup Index=\"1\"><ap:Connection CX=\"{reaching.X}\" CY=\"{reaching.Y}\" EndPointCX=\"{at.X}\" EndPointCY=\"{at.Y}\"><cor:ObjectReference OIdRef=\"{to}\"/></ap:Connection></ap:ConnectionGroup>"
        + (label is null ? "" : $"<ap:FloatingTopics>{Topic($"{from}-{to}-label", label)}</ap:FloatingTopics>") + inside + "</ap:Relationship>";

    public static string Map(string topic, string rest = "", string styles = Styles) =>
        $"<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"no\"?><?xml-client name=\"MindManager\" version=\"26.0\"?><ap:Map {Namespaces} OId=\"map\"><ap:OneTopic>{topic}</ap:OneTopic>{rest}{styles}</ap:Map>";

    public static byte[] Package(string document, params (string Name, byte[] Content)[] parts) =>
        MindMapTests.Zip(new[] { ("Document.xml", Encoding.UTF8.GetBytes(document)) }.Concat(parts).ToDictionary(p => p.Item1, p => p.Item2));

    /// <summary>A 16 × 16 Windows icon holding a picture that is all red.</summary>
    public static byte[] RedIcon()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        const int size = 16;
        var pixels = size * size * 4;
        var mask = size * 4;
        foreach (var value in new ushort[] { 0, 1, 1 })
            writer.Write(value);
        writer.Write([size, size, 0, 0]);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(40 + pixels + mask);
        writer.Write(22);
        writer.Write(40);
        writer.Write(size);
        writer.Write(size * 2);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0);
        writer.Write(pixels + mask);
        for (var i = 0; i < 4; i++)
            writer.Write(0);
        for (var i = 0; i < size * size; i++)
            writer.Write([0x20, 0x20, 0xE0, 0xFF]);
        writer.Write(new byte[mask]);
        return stream.ToArray();
    }

    /// <summary>A holiday request as a flowchart: seven floating topics at the places given, and no central topic.</summary>
    public static byte[] Flowchart() => Package(FlowchartDocument(), ("ico/no.ico", RedIcon()));

    public static string FlowchartDocument()
    {
        const string no = "<ap:IconsGroup><ap:Icons><ap:Icon xsi:type=\"ap:CustomIcon\" IconSignature=\"no==\"/></ap:Icons>"
                          + "<ap:CustomIconImageData IconSignature=\"no==\" ImageType=\"urn:mindjet:IconImage\" Index=\"0\"><cor:Uri xsi:nil=\"false\">mmarch://ico/no.ico</cor:Uri></ap:CustomIconImageData></ap:IconsGroup>";
        var topics = string.Concat(
            Topic("turned", "Turned down", Fill("fff79594") + Offset(-8, 45) + no),
            Topic("booked", "Holiday booked", Fill("ffabe595") + Offset(170, -20) + Shape("Rectangle") + Done(100)),
            Topic("cover", "Is someone there to cover for you?", Offset(80, -20) + Shape("Diamond") + Done(50), "<ap:Font Size=\"10.\"/>"),
            Topic("days", "Enough days left?", Offset(-20, -20) + Shape("Diamond") + Done(25)),
            Topic("ask", "Ask for a holiday", Offset(-110, -20) + Icon("ExclamationMark") + Shape("Capsule")),
            Topic("list", "Team calendar", Offset(170, 45) + Shape("Database")));
        var arrows = string.Concat(
            Arrow("ask", (5, 0), "days", (-5, 0)),
            Arrow("days", (5, 0), "cover", (-5, 0), "Yes"),
            Arrow("cover", (5, 0), "booked", (-5, 0), "Yes"),
            Arrow("days", (0, 5), "turned", (0, -20), "No", at: (-12, -5.5)),
            Arrow("cover", (0, 5), "turned", (3, 0), "No"),
            Arrow("booked", (0, 5), "list", (0, -5), inside: "<ap:LineStyle LineDashStyle=\"urn:mindjet:Dash\" LineWidth=\"1.5\"/><ap:Color LineColor=\"ff2f7ed8\"/>"));
        return Map($"<ap:Topic OId=\"root\"><ap:FloatingTopics>{topics}</ap:FloatingTopics><ap:TopicViewGroup ViewIndex=\"0\"/></ap:Topic>",
            $"<ap:Relationships>{arrows}</ap:Relationships>");
    }

    /// <summary>A shop's opening as an ordinary map: branches, notes, pictures, tags, dates, a table, a boundary, a summary, a callout and a floating topic.</summary>
    public static byte[] Tree() => Package(TreeDocument(), ("bin/shop.bin", DocumentFuzzTests.TinyPng(8, 6)));

    public static string TreeDocument()
    {
        const string notes = "<ap:NotesGroup><ap:NotesXhtmlData PreviewPlainText=\"Ask the landlord first.\"><xhtml:html xmlns:xhtml=\"http://www.w3.org/1999/xhtml\"><xhtml:p>Ask the <xhtml:b>landlord</xhtml:b> first.</xhtml:p></xhtml:html></ap:NotesXhtmlData></ap:NotesGroup>";
        const string picture = "<ap:OneImage><ap:Image><ap:ImageData ImageType=\"urn:mindjet:PngImage\"><cor:Uri>mmarch://bin/shop.bin</cor:Uri></ap:ImageData><ap:ImageSize Width=\"16.\" Height=\"12.\"/></ap:Image></ap:OneImage>";
        const string table = "<ap:BusinessDataGroup><ap:TableBusinessDataGroup><ap:TableBusinessData><ap:Column Index=\"0\" ColumnUri=\"a\" ColumnHeader=\"What\"/><ap:Column Index=\"1\" ColumnUri=\"b\" ColumnHeader=\"Cost\"/>"
                             + "<ap:Row Index=\"0\"><ap:Cell ColumnUri=\"a\"><ap:CellValue Text=\"Shelves\"/></ap:Cell><ap:Cell ColumnUri=\"b\"><ap:CellValue Number=\"900\"/></ap:Cell></ap:Row></ap:TableBusinessData></ap:TableBusinessDataGroup></ap:BusinessDataGroup>";
        const string properties = "<ap:BusinessDataGroup><ap:CustomPropertiesBusinessData><ap:CustomPropertyGroup><ap:CustomProperty CustomPropertyName=\"Floor area\"><ap:CustomPropertyValue Text=\"80 m²\"/></ap:CustomProperty></ap:CustomPropertyGroup></ap:CustomPropertiesBusinessData></ap:BusinessDataGroup>";
        static string Sub(params string[] topics) => $"<ap:SubTopics>{string.Concat(topics)}</ap:SubTopics>";

        var place = Topic("place", "Place", Sub(
                Topic("lease", "Sign the lease", notes + "<ap:Task TaskPriority=\"urn:mindjet:Prio1\" StartDate=\"2026-03-02T00:00:00\" DeadlineDate=\"2026-03-20T00:00:00\" Resources=\"Mina\"/>"),
                Topic("room", "Room", properties + "<ap:TextLabels><ap:TextLabel TextLabelName=\"To do\"/></ap:TextLabels>"))
            + $"<ap:OneBoundary><ap:Boundary OId=\"edge\"><ap:OneSummaryTopic>{Topic("sum", "Before spring")}</ap:OneSummaryTopic></ap:Boundary></ap:OneBoundary>"
            + Offset(60, -30));
        var goods = Topic("goods", "Goods", Sub(
            Topic("furniture", "Furniture", table),
            Topic("logo", "Sign over the door", picture),
            Topic("supplier", "Suppliers", "<ap:Hyperlink Url=\"https://filee.sh/\"/><ap:IconsGroup><ap:Icons><ap:Icon xsi:type=\"ap:StockIcon\" IconType=\"urn:mindjet:FlagRed\"/><ap:Icon xsi:type=\"ap:StockIcon\" IconType=\"urn:mindjet:Rocket\"/></ap:Icons></ap:IconsGroup>")));
        var people = Topic("people", "People", Sub(
                Topic("hire", "Hire two helpers", "", "<ap:Font/><ap:FontRange From=\"5\" To=\"8\" Bold=\"true\" Color=\"ffcc0000\"/>"),
                Topic("train", "Train them", "<ap:AttachmentGroup><ap:AttachmentData Index=\"0\" FileName=\"handbook.pdf\"/></ap:AttachmentGroup>"))
            + "<ap:TopicViewGroup ViewIndex=\"0\"><ap:Collapsed Collapsed=\"true\"/></ap:TopicViewGroup>");
        var news = Topic("news", "Tell people", $"<ap:FloatingTopics>{Topic("call", "Not before June")}</ap:FloatingTopics>");
        var free = Topic("idea", "Second shop?", Offset(0, 75) + Shape("Oval"));
        return Map(Topic("root", "Open a shop", Sub(place, goods, people, news) + $"<ap:FloatingTopics>{free}</ap:FloatingTopics>"),
            $"<ap:Relationships>{Arrow("hire", (0, 0), "furniture", (0, 0), "needs desks", "<ap:RelationshipLineShape LineShape=\"urn:mindjet:Curved\"/>")}</ap:Relationships>"
            + "<ap:BackgroundObjects><ap:BackgroundObject OId=\"lanes\"><ap:BackgroundObjectType BackgroundObjectType=\"urn:mindjet:Swimlanes\"/><ap:Orientation Orientation=\"urn:mindjet:Horizontal\"/>"
            + "<ap:Position CX=\"0.\" CY=\"150.\"/><ap:Size Width=\"200.\" Height=\"60.\"/><ap:SwimlaneCount SwimlaneCount=\"2\"/>"
            + "<ap:PartsFormattingGroup><ap:PartFormattingGroup><ap:PartIndex PrimaryIndex=\"0\" SecondaryIndex=\"0\"/><ap:TitleGroup><ap:TitleText PlainText=\"Owner\"/><ap:TitleVisibility Hidden=\"false\"/></ap:TitleGroup></ap:PartFormattingGroup>"
            + "<ap:PartFormattingGroup><ap:PartIndex PrimaryIndex=\"1\" SecondaryIndex=\"0\"/><ap:TitleGroup><ap:TitleText PlainText=\"Helpers\"/><ap:TitleVisibility Hidden=\"false\"/></ap:TitleGroup></ap:PartFormattingGroup></ap:PartsFormattingGroup>"
            + "</ap:BackgroundObject></ap:BackgroundObjects>");
    }
}
