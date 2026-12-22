// Mutation fuzzing of the camera RAW EXIF reader (CameraExif) in every container RawContainers builds: any input must be
// read in time, giving no block or one that reads back as it was written. Run by FuzzHarness: a short fixed run normally,
// FILEE_FUZZ_SECONDS for a longer random one, FILEE_FUZZ_SEED to repeat, FILEE_FUZZ_OUT to keep failing inputs.

using Filee.Engines.Metadata;

namespace Filee.Engines.Tests;

[Trait("Category", "Fuzz")]
public class CameraExifFuzzTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>Inputs per seed in a normal test run.</summary>
    private const int QuickIterations = 300;

    [Fact]
    public void Camera_raw_exif_is_read_or_left_out() =>
        new FuzzHarness(fx, QuickIterations, 20261222).Data("raw-exif", "raw", [.. RawContainers.Names.Select(RawContainers.Named), .. Notes()],
            FuzzHarness.Bytes, bytes =>
            {
                var exif = CameraExif.Read(new MemoryStream(bytes));
                _ = exif.IsAdobeRgb;
                if (exif.Block() is not { } block)
                    return;
                // Every size and place in what was written is right.
                var again = CameraExif.Read(new MemoryStream(block)).Block();
                if (again is null || !again.AsSpan().SequenceEqual(block))
                    throw new InvalidOperationException("The block doesn't read back as it was written.");
            });

    private static IEnumerable<byte[]> Notes() =>
    [
        RawContainers.Tiff(RawContainers.Camera(RawContainers.Photo(65535, "R98", RawContainers.CanonNote(2)), make: "Canon")),
        RawContainers.Tiff(RawContainers.Camera(RawContainers.Photo(65535, "R03", RawContainers.NikonNote(2, big: true)), make: "NIKON")),
        RawContainers.Tiff(RawContainers.Camera(RawContainers.Photo(65535, null, RawContainers.PentaxNote(1)), make: "PENTAX"), big: true),
    ];
}
