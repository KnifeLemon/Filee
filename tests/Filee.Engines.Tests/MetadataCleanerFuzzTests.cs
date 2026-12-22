// Mutation fuzzing of Remove location and Remove everything (MetadataCleaner) in every format they know: any input must
// be cleaned or refused in time, and a copy that is written must hold nothing more to take out and the same picture. Run
// by FuzzHarness: a short fixed run normally, FILEE_FUZZ_SECONDS for a longer random one, FILEE_FUZZ_SEED to repeat,
// FILEE_FUZZ_OUT to keep failing inputs.

using Filee.Engines.Metadata;
using static Filee.Engines.Tests.PlacedPictures;

namespace Filee.Engines.Tests;

[Trait("Category", "Fuzz")]
public class MetadataCleanerFuzzTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>Inputs per seed in a normal test run.</summary>
    private const int QuickIterations = 300;

    [Fact]
    public void A_picture_is_cleaned_whole_or_refused() =>
        new FuzzHarness(fx, QuickIterations, 20261222).Data("metadata-clean", "bin",
            [Jpeg(), Jpeg(big: true), TwoPictures(With(PlainJpeg(), ExifSegment(Exif())), Jpeg()), Png(), WebP(), Gif(), Heif(), Heif("avif")],
            FuzzHarness.Bytes, bytes =>
            {
                var refused = 0;
                foreach (var mode in new[] { RemovalMode.Location, RemovalMode.Everything })
                {
                    try
                    {
                        Clean(bytes, mode);
                    }
                    catch (MetadataRefusedException)
                    {
                        refused++; // nothing is written
                    }
                }
                if (refused == 2)
                    throw new InvalidDataException("Refused both ways.");
            });

    private static void Clean(byte[] bytes, RemovalMode mode)
    {
        var token = CancellationToken.None;
        var plan = MetadataCleaner.Planned(new MemoryStream(bytes), mode, token);
        using var copy = new MemoryStream();
        plan.WriteTo(copy);
        CleanPlan again;
        try
        {
            again = MetadataCleaner.Planned(copy, mode, token);
        }
        catch (MetadataRefusedException ex)
        {
            throw new InvalidOperationException("The copy can't be read.", ex);
        }
        if (!again.ChangesNothing() || mode == RemovalMode.Location && again.FoundPlace)
            throw new InvalidOperationException("The copy still holds what was to go.");
        if (!plan.SamePictureAs(again))
            throw new InvalidOperationException("The picture isn't the same.");
    }
}
