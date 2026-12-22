// What the tests of the disk image volume readers share (NtfsTests, HfsPlusTests): the files a volume holds, unpacking
// an image without 7-Zip and comparing what came out, times included, and the same image unpacked by 7-Zip.

using Filee.Core.Conversion;
using Filee.Engines.Archives;
using static Filee.Engines.Tests.ArchiveBuilders;

namespace Filee.Engines.Tests;

public abstract class VolumeTestBase(EngineFixture fx)
{
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected EngineFixture Fixture => fx;

    private static readonly DateTime OtherTime = new(2019, 12, 24, 18, 30, 1, DateTimeKind.Local);

    /// <summary>
    /// Long and Korean names, 8.3 names, nested and empty folders, an empty file, files kept in their record, exactly
    /// a cluster long, over many clusters, and with long runs of zeros in the middle and at the end.
    /// </summary>
    private protected static List<TestEntry> Entries(bool ascii = false) =>
    [
        new(ascii ? "Documents/" : "문서/", null),
        new(ascii ? "Documents/Quarterly report.txt" : "문서/분기 보고서.txt", Words(90_000)),
        new(ascii ? "Documents/deep folder/data.csv" : "문서/깊은 폴더/data.csv", "a,b\n1,2\n"u8.ToArray(), OtherTime),
        new("readme.txt", "a small file"u8.ToArray()),
        new("NOISE.BIN", Noise(45_000, 5), OtherTime),
        new("zero.txt", []),
        new("cluster.bin", Noise(4096, 3)),
        new("large.bin", [.. Words(260_000), .. Noise(140_000, 9)]),
        new("gappy.bin", [.. Noise(9_000, 4), .. new byte[150_000], .. Words(12_500), .. new byte[70_000]]),
        new("empty/", null),
    ];

    /// <summary>Path → content hash of the files, and "dir/" for the empty folders, as <see cref="Snapshot"/> lists them.</summary>
    private protected static SortedDictionary<string, string> Expected(IEnumerable<TestEntry> entries, string prefix = "")
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var list = entries.ToList();
        foreach (var e in list.Where(e => !e.IsFolder))
            result[prefix + e.Name] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(e.Data!));
        foreach (var name in list.Where(e => e.IsFolder).Select(e => e.Name.TrimEnd('/')))
        {
            if (!list.Any(o => o.Name.TrimEnd('/').StartsWith(name + "/", StringComparison.Ordinal)))
                result[prefix + name + "/"] = "";
        }
        return result;
    }

    protected string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>Unpacks without 7-Zip and returns the folder.</summary>
    protected async Task<string> UnpackAsync(string image, string format = "img")
    {
        var scratch = Directory.CreateDirectory(Path.Combine(fx.NewFolder(), "scratch")).FullName;
        return await new ArchiveExtractor(null).ExtractAsync(image, format, scratch, Ct);
    }

    /// <summary>Unpacks the image and compares files, folders and times (to <paramref name="tolerance"/>) with <paramref name="entries"/>.</summary>
    private protected async Task AssertUnpacksAsync(byte[] image, IReadOnlyList<TestEntry> entries, double tolerance = 0.001)
    {
        var folder = await UnpackAsync(Write("volume.img", image));
        Assert.Equal(Expected(entries), Snapshot(folder));
        AssertTimes(folder, entries, tolerance);
    }

    private protected static void AssertTimes(string folder, IReadOnlyList<TestEntry> entries, double tolerance)
    {
        foreach (var entry in entries)
        {
            var path = Path.Combine(folder, entry.Name.TrimEnd('/'));
            var time = entry.IsFolder ? Directory.GetLastWriteTime(path) : File.GetLastWriteTime(path);
            Assert.True(Math.Abs((time - entry.Time).TotalSeconds) <= tolerance, $"{entry.Name}: time {time:O} instead of {entry.Time:O}");
        }
    }

    /// <summary>
    /// 7-Zip unpacks the image to the same files, names and times as the test wrote (and so as Filee, which the caller
    /// checked): it follows the format, not just Filee's reader. Its folders for system files are dropped.
    /// </summary>
    /// <param name="label">The folder 7-Zip puts everything in, if it does.</param>
    private protected async Task AssertSevenZipAgreesAsync(byte[] image, IReadOnlyList<TestEntry> entries, string what, double tolerance = 0.001,
        string? label = null)
    {
        var target = fx.NewFolder();
        await Run7zAsync("x", "-y", "-o" + target, Write("volume.img", image));
        if (label is not null)
            target = Path.Combine(target, label);
        foreach (var system in Directory.GetFileSystemEntries(target).Where(p => Path.GetFileName(p).StartsWith('[') || Path.GetFileName(p).StartsWith('$')))
        {
            if (Directory.Exists(system))
                Directory.Delete(system, recursive: true);
            else
                File.Delete(system);
        }
        AssertSameAsSevenZip(entries, target, what);
        AssertTimes(target, entries, tolerance);
    }

    /// <summary>
    /// What 7-Zip unpacked into <paramref name="target"/> is what the test wrote. Outside Windows it writes the extended
    /// attributes and named streams, which Filee leaves out, as files called "name:stream": those don't count.
    /// </summary>
    private protected static void AssertSameAsSevenZip(IReadOnlyList<TestEntry> entries, string target, string what)
    {
        var (expected, got) = (Expected(entries), Snapshot(target));
        // Left on the disk: deleting them would change their folders' times, which are compared next.
        foreach (var stream in got.Keys.Where(name => !OperatingSystem.IsWindows() && name.Contains(':')).ToList())
            got.Remove(stream);
        Assert.True(expected.SequenceEqual(got), $"7-Zip unpacks {what} differently: {string.Join(", ", got.Except(expected).Concat(expected.Except(got)).Select(e => e.Key))}");
    }

    protected async Task<string> RefusedAsync(byte[] image)
    {
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => UnpackAsync(Write("volume.img", image)));
        return error.Message;
    }

    /// <summary>What only 7-Zip reads, without it: the key that suggests installing it, with the reason as the detail.</summary>
    protected async Task<string> NeedsSevenZipAsync(byte[] image)
    {
        var error = await Assert.ThrowsAsync<ConversionRefusedException>(() => UnpackAsync(Write("volume.img", image)));
        Assert.Equal(ArchiveExtractor.NeedsSevenZip, error.ErrorKey);
        return error.Detail ?? "";
    }
}
