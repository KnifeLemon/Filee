// "Clean": detector matches become boxes over the words they fall on, with padding, and parts of the picture.

using Filee.Core.Redaction;

namespace Filee.Core.Tests;

public class RedactionBoxMapperTests
{
    private static TextWord W(string text, double x, double y = 10, double w = -1, double h = 20) =>
        new(text, new TextBox(x, y, w < 0 ? text.Length * 10 : w, h));

    private static readonly IReadOnlyList<IPiiDetector> All = PiiDetectors.All;

    [Fact]
    public void A_whole_word_gets_its_box_with_padding()
    {
        var line = new TextLine([W("mail", 0), W("a@b.com", 50)]);
        var hit = Assert.Single(BoxMapper.Map(line, All));
        Assert.Equal(PiiKind.Email, hit.Kind);
        Assert.Equal("a@b.com", hit.Text);
        var pad = Math.Max(BoxMapper.MinPadding, 20 * BoxMapper.PaddingOfLineHeight); // 3
        Assert.Equal(new TextBox(50 - pad, 10 - pad, 70 + 2 * pad, 20 + 2 * pad), hit.Box);
    }

    [Fact]
    public void A_match_over_several_words_covers_their_union()
    {
        // "+91 98765 43210" is three OCR words, the last one lower than the others.
        var line = new TextLine([W("Call", 0), W("+91", 50), W("98765", 90), W("43210", 150, y: 12)]);
        var hit = Assert.Single(BoxMapper.Map(line, All));
        Assert.Equal(PiiKind.Phone, hit.Kind);
        var inner = hit.Box.Inflate(-3);
        Assert.Equal(50, inner.X, 6);
        Assert.Equal(10, inner.Y, 6);
        Assert.Equal(200, inner.Right, 6);
        Assert.Equal(32, inner.Bottom, 6);
    }

    [Fact]
    public void Part_of_a_word_is_cut_out_in_proportion()
    {
        // C:\Users\bob\Desktop is one word of 20 characters, 200 px wide: "bob" is characters 9–11.
        const string path = @"C:\Users\bob\Desktop";
        var line = new TextLine([W(path, 100)]);
        var hit = Assert.Single(BoxMapper.Map(line, All));
        Assert.Equal("bob", hit.Text);
        var inner = hit.Box.Inflate(-3);
        // One character of slack each side: 8 … 13 characters, so 180 … 230 px.
        Assert.Equal(180, inner.X, 6);
        Assert.Equal(230, inner.Right, 6);
        Assert.True(inner.Width < 200, "the rest of the path stays readable");
    }

    [Fact]
    public void Lines_are_mapped_on_their_own()
    {
        var page = new RecognizedPage(1000, 500,
        [
            new TextLine([W("one@x.io", 0, y: 0)]),
            new TextLine([W("nothing", 0, y: 40)]),
            new TextLine([W("10.0.0.1", 0, y: 80)]),
        ]);
        var hits = BoxMapper.Map(page, All);
        Assert.Equal([PiiKind.Email, PiiKind.IpAddress], hits.Select(h => h.Kind));
    }

    [Fact]
    public void Nothing_found_gives_no_boxes() =>
        Assert.Empty(BoxMapper.Map(new RecognizedPage(100, 100, [new TextLine([W("hello", 0), W("world", 60)])]), All));

    [Fact]
    public void An_empty_line_gives_no_boxes() => Assert.Empty(BoxMapper.Map(new TextLine([]), All));

    [Fact]
    public void A_hit_becomes_a_part_of_the_picture_clamped_to_it()
    {
        var hit = new RedactionHit(PiiKind.Email, "email", "x", new TextBox(-5, 50, 105, 50));
        var area = hit.AreaOn(200, 100)!;
        Assert.Equal(0, area.X, 6);
        Assert.Equal(0.5, area.Y, 6);
        Assert.Equal(0.5, area.Width, 6);
        Assert.Equal(0.5, area.Height, 6);
        Assert.Null(new RedactionHit(PiiKind.Email, "email", "x", new TextBox(300, 0, 10, 10)).AreaOn(200, 100));
    }
}
