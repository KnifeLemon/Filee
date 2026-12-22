// Mutation fuzzing of the mind map reader (Hwp/Hwpx/Markup/MindMapReader): FreeMind / Freeplane maps as XML
// (XmlFuzzer), XMind packages (DocumentFuzzer: parts changed, dropped, swapped) and XMind's content.json on its own
// (JsonFuzzer, packed into a map for each input), MindManager packages and their Document.xml, and the drawn maps (MindMapDrawingTests' styled ones, laid out and
// drawn). The seeds are those tests' maps; every input must be read or refused
// with InvalidDataException / ConversionRefusedException, in time. Run by FuzzHarness: a short fixed run normally,
// FILEE_FUZZ_SECONDS for a longer random one, FILEE_FUZZ_SEED to repeat, FILEE_FUZZ_OUT to keep failing inputs.

using System.IO.Compression;
using Filee.Engines.Documents;
using Filee.Engines.Hwp.Hwpx.Markup;
using Filee.Engines.MindMaps;

namespace Filee.Engines.Tests;

[Trait("Category", "Fuzz")]
public class MindMapFuzzTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>Inputs per seed in a normal test run.</summary>
    private const int QuickIterations = 50;

    [Fact]
    public void FreeMind_maps_are_read_or_refused() =>
        new FuzzHarness(fx, QuickIterations, 20261120).Files("mm", "mm", [System.Text.Encoding.UTF8.GetBytes(MindMapTests.FreeMindMap)],
            FuzzHarness.Xml(["<node TEXT=\"x\">", "</node>", "<node/>", " LINK=\"#ID_root\"", " LINK=\"javascript:x\"", "<icon BUILTIN=\"full-1\"/>",
                "<richcontent TYPE=\"NOTE\"><html><body><p>", "</p></body></html></richcontent>", "<richcontent TYPE=\"NODE\">",
                "<attribute NAME=\"a\" VALUE=\"b\"/>", "&#10;", "&amp;", "<!DOCTYPE map [<!ENTITY a \"aaaa\">]>", "&a;", "<![CDATA[", "]]>"]),
            (path, media) => MindMapReader.ReadFreeMind(path, media));

    [Fact]
    public void XMind_packages_are_read_or_refused() =>
        new FuzzHarness(fx, QuickIterations, 20261120).Files("xmind", "xmind", [MindMapTests.XMindZen(), MindMapTests.XMind8()], FuzzHarness.Packages,
            (path, media) => MindMapReader.ReadXMind(path, media));

    [Fact]
    public void Drawn_freemind_maps_are_drawn_or_refused() =>
        new FuzzHarness(fx, QuickIterations, 20261121).Files("mm-drawn", "mm", [System.Text.Encoding.UTF8.GetBytes(MindMapDrawingTests.StyledFreeMind)],
            FuzzHarness.Xml(["<node TEXT=\"x\">", "</node>", " FOLDED=\"true\"", " POSITION=\"left\"", "<cloud COLOR=\"#ff0000\"/>",
                "<arrowlink DESTINATION=\"ID_root\"/>", "<edge WIDTH=\"1e9\" STYLE=\"horizontal\"/>", "<font SIZE=\"-1\"/>", " STYLE=\"oval\"",
                " BACKGROUND_COLOR=\"#12\"", "<hook NAME=\"ExternalObject\" URI=\"../../x.png\"/>"]),
            (path, _) => Draw(MindMapPages.Open(path, MindMapReader.FreeMind, TestContext.Current.CancellationToken)));

    [Fact]
    public void Drawn_xmind_maps_are_drawn_or_refused() =>
        new FuzzHarness(fx, QuickIterations, 20261121).Files("xmind-drawn", "xmind", [MindMapDrawingTests.StyledXMind()], FuzzHarness.Packages,
            (path, _) => Draw(MindMapPages.Open(path, MindMapReader.XMind, TestContext.Current.CancellationToken)));

    [Fact]
    public void MindManager_packages_are_read_or_refused() =>
        new FuzzHarness(fx, QuickIterations, 20261222).Files("mmap", "mmap", [MindManagerMaps.Tree(), MindManagerMaps.Flowchart()], FuzzHarness.Packages,
            (path, media) => MindMapReader.ReadMindManager(path, media));

    [Fact]
    public void Drawn_mindmanager_maps_are_drawn_or_refused() =>
        new FuzzHarness(fx, QuickIterations, 20261222).Files("mmap-drawn", "mmap", [MindManagerMaps.Tree(), MindManagerMaps.Flowchart()], FuzzHarness.Packages,
            (path, _) => Draw(MindMapPages.Open(path, MindMapReader.MindManager, TestContext.Current.CancellationToken)));

    [Fact]
    public void MindManager_documents_are_read_and_drawn_or_refused() =>
        new FuzzHarness(fx, QuickIterations, 20261222).Data("mmap-xml", "xml",
            [System.Text.Encoding.UTF8.GetBytes(MindManagerMaps.TreeDocument()), System.Text.Encoding.UTF8.GetBytes(MindManagerMaps.FlowchartDocument())],
            FuzzHarness.Xml(["<ap:Topic>", "</ap:Topic>", "<ap:SubTopics>", "<ap:FloatingTopics>", "<ap:Offset CX=\"1e30\" CY=\"NaN\"/>", " CX=\"-1e9\"", " Width=\"0.\"",
                " Size=\"-1.\"", " OId=\"root\"", " OIdRef=\"days\"", " From=\"3\" To=\"999999999\"", " IsUsingFixedSize=\"true\" FixedWidth=\"1e9\" FixedHeight=\"2.\"",
                " FillColor=\"zz\"", "<ap:Collapsed Collapsed=\"true\"/>", "<ap:Task TaskPercentage=\"1e9\" TaskPriority=\"urn:mindjet:Prio9\"/>",
                "urn:mindjet:Vertical", "urn:mindjet:Diamond", "mmarch://../../x.png", "<!DOCTYPE a [<!ENTITY a \"aaaa\">]>", "&a;", "&#10;"]),
            xml =>
            {
                var folder = fx.NewFolder();
                var package = MindMapTests.Zip(new Dictionary<string, byte[]> { ["Document.xml"] = xml });
                MindMapReader.ReadMindManager(new MemoryStream(package), folder, folder, DocumentLimits.Default);
                Draw(MindMapPages.Draw(MindMapReader.DrawMindManager(new MemoryStream(package), folder, folder, DocumentLimits.Default), TestContext.Current.CancellationToken));
            });

    private static void Draw(MindMapPages pages)
    {
        using (pages)
        {
            for (var i = 0; i < pages.Count; i++)
                pages.Page(i);
        }
    }

    [Fact]
    public void XMind_content_json_is_read_or_refused()
    {
        using var zip = new ZipArchive(new MemoryStream(MindMapTests.XMindZen(withStub: false)));
        using var seed = new MemoryStream();
        using (var content = zip.GetEntry("content.json")!.Open())
            content.CopyTo(seed);
        var media = fx.NewFolder();
        new FuzzHarness(fx, QuickIterations, 20261120).Data("xmind-json", "json", [seed.ToArray()],
            FuzzHarness.Json(["{", "}", "[", "]", ",", ":", "\"rootTopic\"", "\"children\"", "\"attached\"", "\"detached\"", "\"title\"", "\"notes\"",
                "\"realHTML\"", "\"content\"", "\"markers\"", "\"markerId\"", "\"priority-1\"", "\"href\"", "\"xmind:#root\"", "\"labels\"", "\"image\"",
                "\"xap:resources/pic.png\"", "null", "1e999", "\"<b>x</b>\""]),
            json => MindMapReader.ReadXMind(new MemoryStream(MindMapTests.Zip(new Dictionary<string, byte[]> { ["content.json"] = json })),
                Path.GetTempPath(), media, DocumentLimits.Default));
    }
}
