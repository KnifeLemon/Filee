// Archive safety checks that survive the archive engine: entry paths cannot escape the extraction root
// (zip slip), entry names become valid Windows names inside the root, and the 7-Zip technical listing
// parser (SevenZip, still used to unpack downloaded engines) reads folders, links and encryption flags.

using Filee.Engines.Archives;

namespace Filee.Engines.Tests;

public class ArchiveTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    /// <summary>A fixed modification time, as written in the listing below (was ArchiveBuilders.KnownTime).</summary>
    private static readonly DateTime KnownTime = new(2021, 5, 6, 7, 8, 10, DateTimeKind.Local);

    [Theory]
    [InlineData("../evil.txt", true)]
    [InlineData("a/../../evil.txt", true)]
    [InlineData("..\\evil.txt", true)]
    [InlineData("/etc/passwd", true)]
    [InlineData("\\abs.txt", true)]
    [InlineData("C:\\drive.txt", true)]
    [InlineData("a/b/c.txt", false)]
    [InlineData("한글/파일..txt", false)]
    public void Unsafe_entry_paths_are_recognised(string path, bool unsafePath) =>
        Assert.Equal(unsafePath, ArchiveSafety.IsUnsafePath(path));

    [Fact]
    public void Entry_names_are_made_valid_windows_names_inside_the_root()
    {
        var root = fx.NewFolder();
        Assert.Equal(Path.Combine(root, "폴더", "파일.txt"), ArchiveSafety.ResolveEntryPath(root, @"폴더\파일.txt", "x.alz"));
        Assert.Equal(Path.Combine(root, "a_b", "_CON.txt"), ArchiveSafety.ResolveEntryPath(root, "a|b/CON.txt", "x.alz"));
        Assert.Equal(Path.Combine(root, "file.txt_stream"), ArchiveSafety.ResolveEntryPath(root, "file.txt:stream", "x.alz")); // no NTFS streams
        Assert.Equal(Path.Combine(root, "dir", "file_"), ArchiveSafety.ResolveEntryPath(root, "./dir//file?", "x.alz"));
    }

    [Fact]
    public void Listing_parser_reads_7zip_technical_output()
    {
        const string output = """
            7-Zip 26.03 (x64)

            Listing archive: x.tar

            --
            Path = x.tar
            Type = tar

            ----------
            Path = dir\file.txt
            Folder = -
            Size = 7
            Modified = 2021-05-06 07:08:10
            Mode = -rw-r--r--
            Symbolic Link =
            Hard Link =

            Path = dir\link
            Folder = -
            Size = 27
            Mode = lrw-r--r--
            Symbolic Link = ../../x
            Hard Link =

            Path = dir
            Folder = +
            Size = 0
            Encrypted = +

            """;
        var entries = SevenZip.ParseListing(output);
        Assert.Equal(["dir\\file.txt", "dir\\link", "dir"], entries.Select(e => e.Path));
        Assert.False(entries[0].IsSymbolicLink);
        Assert.True(entries[1].IsSymbolicLink);
        Assert.True(entries[2].IsFolder);
        Assert.True(entries[2].IsEncrypted);
        Assert.Equal(7, entries[0].Size);
        Assert.Equal(KnownTime.ToUniversalTime(), entries[0].Modified);
        Assert.Null(entries[1].Modified);
    }
}
