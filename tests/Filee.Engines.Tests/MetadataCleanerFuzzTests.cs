// Mutation fuzzing of Remove location and Remove everything (MetadataCleaner) in every format they know: any input must
// be cleaned or refused in time, and a copy that is written must hold nothing more to take out and the same picture. The
// same for the fields Filee reads and changes itself (MetadataReader, MetadataWriter): a copy that is written has the
// changes and nothing else, by the check every copy goes through. Run
// by FuzzHarness: a short fixed run normally, FILEE_FUZZ_SECONDS for a longer random one, FILEE_FUZZ_SEED to repeat,
// FILEE_FUZZ_OUT to keep failing inputs.

using Filee.Core.Presets;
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

    [Fact]
    public void The_common_fields_are_read_within_limits_or_refused() =>
        new FuzzHarness(fx, QuickIterations, 20261223).Data("metadata-fields", "bin",
            [Jpeg(), Jpeg(big: true), Png(), WebP(), Gif(), Heif(), Tiff(true, [Ascii(0x010F, "Scanner"), Bytes(0x02BC, Utf8(Xmp()), 1), Bytes(0x83BB, Iptc())])],
            FuzzHarness.Bytes, bytes =>
            {
                OwnFields fields;
                try
                {
                    fields = MetadataReader.Read(new MemoryStream(bytes), CancellationToken.None);
                }
                catch (MetadataRefusedException ex)
                {
                    throw new InvalidDataException("Refused.", ex);
                }
                if (fields.Fields.Sum(f => (long)f.Value.Length) > 4 * 1024 * 1024 || fields.Fields.Any(f => !MetadataEdits.IsFieldKey(f.Key)))
                    throw new InvalidOperationException("More than the window takes.");
            });

    [Fact]
    public void A_field_is_changed_alone_or_the_file_is_refused() =>
        new FuzzHarness(fx, QuickIterations, 20261224).Data("metadata-write", "bin",
            [Changeable(big: false), Changeable(big: true), TwoPictures(With(PlainJpeg(), XmpSegment(Utf8(Xmp()))), Jpeg()), OrdinaryPng(), WebP(), WebP(named: true)],
            FuzzHarness.Bytes, bytes =>
            {
                var edits = new MetadataEdits
                {
                    Set = { ["IFD0:Model"] = ["A phone with a longer name"], ["ExifIFD:LensModel"] = ["A lens"], ["XMP-dc:Title"] = ["New"], ["XMP-dc:Subject"] = ["a", "b"] },
                    Remove = ["IFD0:Software", "XMP-photoshop:City"],
                };
                using var copy = new MemoryStream();
                try
                {
                    MetadataWriter.Write(new MemoryStream(bytes), copy, edits, CancellationToken.None);
                }
                catch (MetadataRefusedException ex)
                {
                    throw new InvalidDataException("Refused.", ex);
                }
                // Not refused either: what is written is right the first time.
                MetadataWriter.Check(new MemoryStream(bytes), copy, edits, CancellationToken.None);
            });

    private static byte[] Changeable(bool big) => With(PlainJpeg(), ExifSegment(Exif(big)), XmpSegment(Utf8(Xmp())), PhotoshopSegment(Resources()));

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
