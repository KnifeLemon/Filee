// Fuzzing the PPTX writer of the slide model: mutated OpenDocument presentations (PptxDeckWriterTests' deck, packaged and
// flat, and OdfDrawTests' decks) are read to be edited; whatever reads is written as PPTX, must be a valid package for
// PowerPoint (Open XML SDK) and is read back by Filee's PPTX reader. Reading may refuse an input (InvalidDataException /
// ConversionRefusedException); a deck that was read must be written and read again. Run by FuzzHarness: a short fixed run
// normally, FILEE_FUZZ_SECONDS for a longer random one, FILEE_FUZZ_SEED to repeat, FILEE_FUZZ_OUT to keep failing inputs.

using Filee.Engines.Odf.Draw;
using Filee.Engines.Slides;

namespace Filee.Engines.Tests;

[Trait("Category", "Fuzz")]
public class PptxDeckWriterFuzzTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>Inputs per seed in a normal test run.</summary>
    private const int QuickIterations = 20;

    [Fact]
    public void Every_odp_that_reads_is_written_as_a_valid_pptx_and_reads_back() =>
        new FuzzHarness(fx, QuickIterations, 20261222).Files("pptx-deck-writer", "odp",
            [Seed(PptxDeckWriterTests.Deck()), Seed(OdfDrawTests.TextDeck()), Seed(OdfDrawTests.ShapeDeck())], FuzzHarness.Packages, WriteBack);

    private byte[] Seed(OdpBuilder builder) => File.ReadAllBytes(builder.Save(Path.Combine(fx.NewFolder(), "seed.odp")));

    private static void WriteBack(string path, string folder)
    {
        var deck = OdfDrawReader.Read(path, editable: true);
        Directory.CreateDirectory(folder);
        var output = Path.Combine(folder, "written.pptx");
        PptxDeckWriter.Write(deck, output);
        PptxWriterTests.Valid(output);
        Assert.Equal(deck.Slides.Count(s => !s.Hidden), PptxSlideReader.Read(output).Slides.Count);
    }
}
