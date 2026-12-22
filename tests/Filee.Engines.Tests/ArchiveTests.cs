// Archive engine: conversions between archive formats (names incl. Korean, folders, contents and times survive),
// Extract to a folder, "Compress into one archive", Filee's own ALZ / EGG / lzip / bzip2 readers, and the safety
// checks (zip slip, links, passwords). Everything runs in-process: 7-Zip is an optional engine, and where it is there
// (pwsh build/fetch-engines.ps1 -Only 7zip, not hidden with FILEE_HIDE_7ZIP=1) it makes some inputs for real
// (encrypted archives). ArchiveInProcessTests covers the in-process readers, SevenZipWriterTests and LzmaTests
// Filee's own 7z and XZ writers.

using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Archives;
using static Filee.Engines.Tests.ArchiveBuilders;

namespace Filee.Engines.Tests;

public class ArchiveTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ConversionJob> ConvertOkAsync(string source, Preset preset)
    {
        var job = await fx.ConvertAsync([source], preset);
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return job;
    }

    private static Preset Extract => BuiltInData.CreatePresets().Single(p => p.Id == "extract");

    // ───────── Routes ─────────

    [Theory]
    [InlineData("zip")]
    [InlineData("jar")]
    [InlineData("zxp")]
    [InlineData("nupkg")]
    [InlineData("apks")]
    [InlineData("aab")]
    [InlineData("msix")]
    [InlineData("msi")]
    [InlineData("7z")]
    [InlineData("rar")]
    [InlineData("tgz")]
    [InlineData("tbz2")]
    [InlineData("txz")]
    [InlineData("tar7z")]
    [InlineData("tz")]
    [InlineData("iso")]
    [InlineData("dmg")]
    [InlineData("cab")]
    [InlineData("rpm")]
    [InlineData("deb")]
    [InlineData("lha")]
    [InlineData("arj")]
    [InlineData("alz")]
    [InlineData("egg")]
    [InlineData("lz")]
    [InlineData("tlz")]
    [InlineData("tzst")]
    [InlineData("zst")]
    [InlineData("split")]
    public void Every_readable_archive_converts_in_one_step(string from)
    {
        var planner = fx.Catalog.CreatePlanner(["archive"]);
        // Every target is written in-process.
        foreach (var to in new[] { "zip", "7z", "tar", "tgz", "tbz2", "txz", FormatRegistry.Folder })
        {
            var route = planner.Plan(from, to);
            Assert.NotNull(route);
            Assert.Equal("archive", Assert.Single(route.Steps).Converter.Id);
        }
    }

    [Fact]
    public void Single_file_compressors_convert_among_each_other_but_archives_do_not_shrink_to_them()
    {
        var planner = fx.Catalog.CreatePlanner(["archive"]);
        Assert.Single(planner.Plan("lz", "gz")!.Steps);
        Assert.Single(planner.Plan("zst", "xz")!.Steps);
        Assert.Null(planner.Plan("gz", "zst")); // zstd is read, not written
        Assert.Single(planner.Plan("xz", "gz")!.Steps);
        Assert.Single(planner.Plan("gz", "xz")!.Steps); // Filee's own XZ writer
        Assert.Single(planner.Plan("lzma", "bz2")!.Steps); // and its own bzip2 writer
        Assert.Null(planner.Plan("zip", "gz"));  // several files do not fit into one .gz
        Assert.Null(planner.Plan("zip", "rar")); // RAR cannot be written
        Assert.Null(planner.Plan("lzo", "zip")); // no LZO reader
        // Every format the edges name exists in the registry.
        foreach (var edge in fx.Converters.Single(c => c.Id == "archive").Edges)
        {
            Assert.NotNull(FormatRegistry.FindById(edge.From));
            Assert.NotNull(FormatRegistry.FindById(edge.To));
        }
    }

    // ───────── Archive → archive ─────────

    [Fact]
    public async Task Zip_7z_tgz_tar_zip_round_trip_keeps_names_folders_contents_and_times()
    {
        var dir = fx.NewFolder();
        var tree = MakeTree(dir, "프로젝트");
        var expected = Snapshot(tree);
        var zip = Path.Combine(dir, "프로젝트.zip");
        ZipFile.CreateFromDirectory(tree, zip, CompressionLevel.Optimal, includeBaseDirectory: true, Encoding.UTF8);

        var current = zip;
        // Every step is written in-process.
        foreach (var target in new[] { "7z", "tgz", "tar", "tbz2", "txz", "zip" })
        {
            var job = await ConvertOkAsync(current, new Preset { TargetFormat = target });
            current = job.Outputs.Single();
            Assert.EndsWith("." + FormatRegistry.Get(target).PrimaryExtension, current);
        }

        // The last ZIP read by .NET's own reader: same tree below the "프로젝트" folder, UTF-8 names flagged.
        var check = Path.Combine(dir, "check");
        ZipFile.ExtractToDirectory(current, check);
        Assert.Equal(expected, Snapshot(Path.Combine(check, "프로젝트")));
        // No step goes through 7-Zip's ZIP time conversion any more (it used the current UTC offset, an hour off in
        // daylight saving time), so the time comes back as it was, within ZIP's two seconds.
        var time = File.GetLastWriteTime(Path.Combine(check, "프로젝트", "readme.txt"));
        Assert.True(Math.Abs((time - KnownTime).TotalSeconds) <= 2, $"time {time} instead of {KnownTime}");
    }

    [Fact]
    public async Task Store_and_maximum_levels_are_applied()
    {
        var dir = fx.NewFolder();
        var text = Path.Combine(dir, "big.txt");
        await File.WriteAllBytesAsync(text, Words(300_000), Ct);
        var source = Path.Combine(dir, "source.zip");
        using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
            zip.CreateEntryFromFile(text, "big.txt");

        var stored = await ConvertOkAsync(source, new Preset { TargetFormat = "7z", Archive = { Level = ArchiveLevel.Store }, Output = { FileNamePattern = "{name}_store" } });
        var max = await ConvertOkAsync(source, new Preset { TargetFormat = "7z", Archive = { Level = ArchiveLevel.Maximum }, Output = { FileNamePattern = "{name}_max" } });
        Assert.True(new FileInfo(stored.Outputs.Single()).Length > 300_000);
        Assert.True(new FileInfo(max.Outputs.Single()).Length < 100_000);
    }

    [Fact]
    public async Task Single_file_streams_convert_gz_xz_bz2()
    {
        var dir = fx.NewFolder();
        var data = Words(50_000);
        var gz = Path.Combine(dir, "data.csv.gz");
        await using (var gzip = new GZipStream(File.Create(gz), CompressionLevel.Optimal))
            await gzip.WriteAsync(data, Ct);

        var xz = (await ConvertOkAsync(gz, new Preset { TargetFormat = "xz" })).Outputs.Single();
        var bz2 = (await ConvertOkAsync(xz, new Preset { TargetFormat = "bz2" })).Outputs.Single();
        Assert.EndsWith("data.csv.bz2", bz2);

        var folder = (await ConvertOkAsync(bz2, Extract)).Outputs.Single();
        Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(folder, "data.csv"), Ct));
    }

    // ───────── Extract ─────────

    [Fact]
    public async Task Extract_does_not_nest_a_single_top_folder_and_renames_on_conflict()
    {
        var dir = fx.NewFolder();
        var tree = MakeTree(dir, "photos");
        var expected = Snapshot(tree);
        var zip = Path.Combine(dir, "사진.zip");
        ZipFile.CreateFromDirectory(tree, zip, CompressionLevel.Fastest, includeBaseDirectory: true, Encoding.UTF8);
        Directory.Delete(tree, true);

        var first = await ConvertOkAsync(zip, Extract);
        var folder = first.Outputs.Single();
        Assert.Equal(Path.Combine(dir, "사진"), folder);
        Assert.Equal(expected, Snapshot(folder)); // photos/… became 사진/…, not 사진/photos/…

        var second = await ConvertOkAsync(zip, Extract);
        Assert.Equal(Path.Combine(dir, "사진 (2)"), second.Outputs.Single());
        Assert.Equal(expected, Snapshot(second.Outputs.Single()));

        // Nothing else was left next to the archive (no staging folders).
        Assert.Equal(["사진", "사진 (2)", "사진.zip"], Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Extract_keeps_several_top_entries_in_a_folder_named_after_the_archive_and_unpacks_tar_gz_fully()
    {
        var dir = fx.NewFolder();
        var tree = MakeTree(dir, "tree");
        var tgz = Path.Combine(dir, "backup.tar.gz");
        await using (var file = File.Create(tgz))
        await using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            await TarFile.CreateFromDirectoryAsync(tree, gzip, includeBaseDirectory: false, Ct);

        var folder = (await ConvertOkAsync(tgz, Extract)).Outputs.Single();
        Assert.Equal(Path.Combine(dir, "backup"), folder);
        Assert.Equal(Snapshot(tree), Snapshot(folder)); // files, not a lone backup.tar
    }

    [Fact]
    public async Task Split_archive_001_extracts_all_volumes()
    {
        var dir = fx.NewFolder();
        var content = "This is a split multi-part archive test payload."u8.ToArray();
        var file = Path.Combine(dir, "document.txt");
        await File.WriteAllBytesAsync(file, content, Ct);
        // What 7-Zip's -v20b writes: the 7z cut into numbered 20-byte volumes.
        var whole = Path.Combine(dir, "whole.7z");
        await new ArchivePacker().PackAsync([new PackItem(file, "document.txt")], whole, "7z", ArchiveLevel.Normal, dir, null, Ct);
        var bytes = await File.ReadAllBytesAsync(whole, Ct);
        for (var (offset, part) = (0, 1); offset < bytes.Length; offset += 20, part++)
            await File.WriteAllBytesAsync(Path.Combine(dir, $"split_archive.7z.{part:D3}"), bytes[offset..Math.Min(bytes.Length, offset + 20)], Ct);
        File.Delete(whole);
        File.Delete(file);

        var firstPart = Path.Combine(dir, "split_archive.7z.001");
        Assert.True(File.Exists(firstPart));
        Assert.True(File.Exists(Path.Combine(dir, "split_archive.7z.002")));

        var folder = (await ConvertOkAsync(firstPart, Extract)).Outputs.Single();
        Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(folder, "document.txt"), Ct));
    }

    [Fact]
    public async Task Extract_with_overwrite_merges_into_the_existing_folder_and_skip_leaves_it_alone()
    {
        var dir = fx.NewFolder();
        var tree = MakeTree(dir, "data");
        var zip = Path.Combine(dir, "data.zip");
        ZipFile.CreateFromDirectory(tree, zip, CompressionLevel.Fastest, includeBaseDirectory: false, Encoding.UTF8);
        Directory.Delete(tree, true);
        var target = Directory.CreateDirectory(Path.Combine(dir, "data")).FullName;
        await File.WriteAllTextAsync(Path.Combine(target, "readme.txt"), "old", Ct);
        await File.WriteAllTextAsync(Path.Combine(target, "mine.txt"), "keep", Ct);

        var overwrite = Extract;
        overwrite.Output.Conflict = ConflictPolicy.Overwrite;
        Assert.Equal(target, (await ConvertOkAsync(zip, overwrite)).Outputs.Single());
        Assert.Equal("Filee archive test\n", await File.ReadAllTextAsync(Path.Combine(target, "readme.txt"), Ct));
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(target, "mine.txt"), Ct));
        Assert.True(File.Exists(Path.Combine(target, "docs", "보고서", "data.csv")));

        var skip = Extract;
        skip.Output.Conflict = ConflictPolicy.Skip;
        var skipped = await fx.ConvertAsync([zip], skip);
        Assert.Equal(FileState.Skipped, skipped.Files[0].State);
        Assert.Empty(skipped.Outputs);
    }

    [Fact]
    public async Task Tar_symbolic_links_are_not_unpacked()
    {
        var dir = fx.NewFolder();
        var tar = Path.Combine(dir, "links.tar");
        await using (var stream = File.Create(tar))
        await using (var writer = new TarWriter(stream, TarEntryFormat.Pax))
        {
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "real.txt") { DataStream = new MemoryStream("real"u8.ToArray()) }, Ct);
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.SymbolicLink, "escape") { LinkName = "../../../../Windows/win.ini" }, Ct);
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.SymbolicLink, "inside") { LinkName = "real.txt" }, Ct);
        }

        var folder = (await ConvertOkAsync(tar, Extract)).Outputs.Single();
        Assert.Equal(["real.txt"], Directory.GetFileSystemEntries(folder).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("msix")]
    public async Task Zip_slip_entries_are_rejected(string extension)
    {
        var dir = fx.NewFolder();
        var inner = Directory.CreateDirectory(Path.Combine(dir, "inner")).FullName;
        var zip = Path.Combine(inner, "evil." + extension);
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(archive.CreateEntry("good.txt").Open()))
                w.Write("good");
            using (var w = new StreamWriter(archive.CreateEntry("../../evil.txt").Open()))
                w.Write("evil");
        }

        var job = await fx.ConvertAsync([zip], Extract);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains("outside the target folder", job.Files[0].ErrorDetail);
        Assert.False(File.Exists(Path.Combine(dir, "evil.txt")));
        Assert.Equal(["evil." + extension], Directory.GetFileSystemEntries(inner).Select(Path.GetFileName)); // no half-extracted folder
    }

    [Fact]
    public async Task Password_protected_archives_fail_with_a_clear_message()
    {
        var dir = fx.NewFolder();
        var secret = Path.Combine(dir, "secret.txt");
        await File.WriteAllTextAsync(secret, "secret", Ct);
        // Archives that say they are encrypted (a flagged ZIP entry, an AES coder in a 7z), and with 7-Zip real ones.
        var zip = Path.Combine(dir, "locked.zip");
        var sevenZip = Path.Combine(dir, "locked.7z");
        await File.WriteAllBytesAsync(zip, ArchiveFormatBuilders.EncryptedZip("secret.txt", "secret"u8.ToArray()), Ct);
        await File.WriteAllBytesAsync(sevenZip, ArchiveFormatBuilders.SevenZip([new("secret.txt", "secret"u8.ToArray())], encrypted: true), Ct);
        List<string> archives = [zip, sevenZip];
        if (SevenZipExe is not null)
        {
            var realZip = Path.Combine(dir, "real.zip");
            var real7z = Path.Combine(dir, "real.7z");
            await Run7zAsync("a", "-tzip", "-ppassword", realZip, secret);
            await Run7zAsync("a", "-t7z", "-ppassword", "-mhe=on", real7z, secret);
            archives.AddRange([realZip, real7z]);
        }

        foreach (var archive in archives)
        {
            var job = await fx.ConvertAsync([archive], new Preset { TargetFormat = "tgz" });
            Assert.Equal(JobState.Failed, job.State);
            Assert.Contains("password-protected", job.Files[0].ErrorDetail);
        }
    }

    [Fact]
    public async Task Damaged_and_fake_archives_fail_cleanly()
    {
        var dir = fx.NewFolder();
        var fake = Path.Combine(dir, "fake.zip");
        await File.WriteAllTextAsync(fake, "this is not a zip", Ct);

        var job = await fx.ConvertAsync([fake], Extract);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains("not a valid archive", job.Files[0].ErrorDetail);
        Assert.Equal(["fake.zip"], Directory.GetFileSystemEntries(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task Extract_into_an_existing_folder_refuses_a_link_inside_it_before_moving_anything()
    {
        var dir = fx.NewFolder();
        var tree = MakeTree(dir, "data");
        var zip = Path.Combine(dir, "data.zip");
        ZipFile.CreateFromDirectory(tree, zip, CompressionLevel.Fastest, includeBaseDirectory: false, Encoding.UTF8);
        Directory.Delete(tree, true);
        var target = Directory.CreateDirectory(Path.Combine(dir, "data")).FullName;
        await File.WriteAllTextAsync(Path.Combine(target, "readme.txt"), "old", Ct);
        var elsewhere = Directory.CreateDirectory(Path.Combine(dir, "elsewhere")).FullName;
        var link = Path.Combine(target, "docs"); // "docs/보고서/data.csv" would land in elsewhere
        LinkFolder(link, elsewhere);
        try
        {
            var overwrite = Extract;
            overwrite.Output.Conflict = ConflictPolicy.Overwrite;
            var job = await fx.ConvertAsync([zip], overwrite);

            Assert.Equal(JobState.Failed, job.State);
            Assert.Contains("is a link", job.Files[0].ErrorDetail);
            Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
            Assert.Equal("old", await File.ReadAllTextAsync(Path.Combine(target, "readme.txt"), Ct));
        }
        finally
        {
            Directory.Delete(link); // the link only, before the fixture deletes the folders
        }
    }

    // ───────── Mark of the Web ─────────

    [Fact]
    public async Task Unpacked_files_keep_the_mark_of_the_web_of_their_archive()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Mark of the Web is a Windows (NTFS) stream.");
        var dir = fx.NewFolder();
        var tree = MakeTree(dir, "tree");
        var zip = Path.Combine(dir, "tools.zip");
        ZipFile.CreateFromDirectory(tree, zip, CompressionLevel.Fastest, includeBaseDirectory: false, Encoding.UTF8);
        var tgz = Path.Combine(dir, "tools.tar.gz");
        await using (var file = File.Create(tgz))
        await using (var gzip = new GZipStream(file, CompressionLevel.Fastest))
            await TarFile.CreateFromDirectoryAsync(tree, gzip, includeBaseDirectory: false, Ct);
        var alz = Path.Combine(dir, "tools.alz");
        WriteAlz(alz, [new("setup.txt", Words(1_000), Method: 2)]);
        var egg = Path.Combine(dir, "tools.egg");
        WriteEgg(egg, [new("setup.txt", false, new EggBlock(Words(1_000), 1))]);
        var lz = Path.Combine(dir, "setup.txt.lz");
        await File.WriteAllBytesAsync(lz, await LzipAsync(Words(1_000), dir), Ct);

        var mark = Filee.Core.Platform.MarkOfTheWeb.Internet(new Uri("https://example.com/tools.zip"));
        foreach (var archive in new[] { zip, tgz, alz, egg, lz })
        {
            Assert.SkipUnless(Filee.Core.Platform.MarkOfTheWeb.TryWrite(archive, mark), "The temp drive holds no NTFS streams.");
            var folder = (await ConvertOkAsync(archive, Extract)).Outputs.Single();
            var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
            Assert.NotEmpty(files);
            foreach (var file in files)
                Assert.Contains("ZoneId=3", Filee.Core.Platform.MarkOfTheWeb.Read(file) ?? $"no mark on {file}");
        }

        // An archive without a mark gives files without one.
        var plain = Path.Combine(dir, "plain.zip");
        ZipFile.CreateFromDirectory(tree, plain, CompressionLevel.Fastest, includeBaseDirectory: false, Encoding.UTF8);
        var unmarked = (await ConvertOkAsync(plain, Extract)).Outputs.Single();
        Assert.All(Directory.GetFiles(unmarked, "*", SearchOption.AllDirectories), f => Assert.Null(Filee.Core.Platform.MarkOfTheWeb.Read(f)));
    }

    // ───────── Disk space ─────────

    [Fact]
    public async Task A_compressed_stream_that_unpacks_past_the_limit_is_stopped_and_nothing_is_kept()
    {
        var dir = fx.NewFolder();
        var zeros = new byte[16 * 1024 * 1024]; // a few hundred bytes as .bz2 and a few KB as .gz
        var bz2 = Path.Combine(dir, "zeros.bin.bz2");
        await File.WriteAllBytesAsync(bz2, await Bzip2Async(zeros, dir), Ct);
        var gz = Path.Combine(dir, "zeros.bin.gz");
        await using (var file = File.Create(gz))
        await using (var gzip = new GZipStream(file, CompressionLevel.SmallestSize))
            await gzip.WriteAsync(zeros, Ct);
        var tgz = Path.Combine(dir, "zeros.tar.gz");
        await using (var file = File.Create(tgz))
        await using (var gzip = new GZipStream(file, CompressionLevel.SmallestSize))
        await using (var tar = new TarWriter(gzip, TarEntryFormat.Pax))
            await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "zeros.bin") { DataStream = new MemoryStream(zeros) }, Ct);

        var extractor = new ArchiveExtractor(SevenZip.Locate(), _ => 1024 * 1024);
        foreach (var (archive, format) in new[] { (bz2, "bz2"), (gz, "gz"), (tgz, "tgz") })
        {
            var scratch = Directory.CreateDirectory(Path.Combine(dir, "scratch-" + format)).FullName;
            var error = await Assert.ThrowsAsync<IOException>(() => extractor.ExtractAsync(archive, format, scratch, Ct));
            Assert.Contains("unpacks to more than 1.0 MB", error.Message);
            Assert.Empty(Directory.EnumerateFiles(scratch, "*", SearchOption.AllDirectories));
        }

        // Under the limit, the same files unpack as before.
        var roomy = new ArchiveExtractor(SevenZip.Locate(), _ => 32 * 1024 * 1024);
        var unpacked = await roomy.ExtractAsync(bz2, "bz2", Directory.CreateDirectory(Path.Combine(dir, "roomy")).FullName, Ct);
        Assert.Equal(zeros.Length, new FileInfo(Path.Combine(unpacked, "zeros.bin")).Length);
    }

    [Fact]
    public async Task An_lzip_member_longer_than_its_trailer_says_is_stopped_at_that_size()
    {
        var dir = fx.NewFolder();
        var member = await LzipAsync(Words(200_000), dir);
        BitConverter.GetBytes(1_000L).CopyTo(member, member.Length - 16); // the trailer's data size
        var lz = Path.Combine(dir, "log.txt.lz");
        await File.WriteAllBytesAsync(lz, member, Ct);

        var job = await fx.ConvertAsync([lz], Extract);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains("more than the archive declares", job.Files[0].ErrorDetail);
        Assert.Equal(["log.txt.lz"], Directory.GetFileSystemEntries(dir).Where(File.Exists).Select(Path.GetFileName));
    }

    /// <summary>A junction on Windows (no rights needed), a symbolic link elsewhere; skips when neither can be made.</summary>
    private static void LinkFolder(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                Directory.CreateSymbolicLink(link, target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Assert.Skip("This machine doesn't let the test make a symbolic link.");
            }
            return;
        }
        using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        mklink.WaitForExit();
        Assert.SkipUnless(mklink.ExitCode == 0, "This drive can't hold a junction.");
    }

    // ───────── Compress into one archive ─────────

    [Fact]
    public async Task Zip_all_packs_any_files_as_they_are()
    {
        var dir = fx.NewFolder();
        var a = Directory.CreateDirectory(Path.Combine(dir, "a")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(dir, "b")).FullName;
        var report = Path.Combine(a, "보고서.txt");
        await File.WriteAllTextAsync(report, "보고서", Ct);
        var unknown = Path.Combine(a, "data.xyz");
        await File.WriteAllBytesAsync(unknown, Noise(1000, 1), Ct);
        var image = EngineFixture.MakeImage(a, "photo.png", ImageMagick.MagickFormat.Png);
        var sameName = Path.Combine(b, "보고서.txt");
        await File.WriteAllTextAsync(sameName, "다른 보고서", Ct);

        var zipAll = BuiltInData.CreatePresets().Single(p => p.Id == "zip-all");
        var job = await fx.ConvertAsync([report, unknown, image, sameName], zipAll);

        Assert.Equal(JobState.Completed, job.State);
        var output = job.Outputs.Single();
        Assert.Equal(Path.Combine(a, "보고서_files.zip"), output);
        using var zip = ZipFile.OpenRead(output);
        Assert.Equal(["data.xyz", "photo.png", "보고서 (2).txt", "보고서.txt"], zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        using (var reader = new StreamReader(zip.GetEntry("보고서 (2).txt")!.Open()))
            Assert.Equal("다른 보고서", await reader.ReadToEndAsync(Ct));
        Assert.Equal(await File.ReadAllBytesAsync(image, Ct), ReadAll(zip.GetEntry("photo.png")!));
        Assert.True(File.Exists(report)); // sources untouched
    }

    [Fact]
    public async Task Zip_all_works_for_a_single_file_and_honours_the_level()
    {
        var dir = fx.NewFolder();
        var text = Path.Combine(dir, "notes.md");
        await File.WriteAllBytesAsync(text, Words(100_000), Ct);
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == "zip-all");
        preset.Archive.Level = ArchiveLevel.Store;

        var job = await fx.ConvertAsync([text], preset);

        Assert.Equal(JobState.Completed, job.State);
        using var zip = ZipFile.OpenRead(job.Outputs.Single());
        var entry = Assert.Single(zip.Entries);
        Assert.Equal("notes.md", entry.Name);
        Assert.Equal(entry.Length, entry.CompressedLength);
    }

    [Fact]
    public async Task Zip_all_packs_a_folder_from_the_command_line_with_its_content()
    {
        var dir = fx.NewFolder();
        var tree = MakeTree(dir, "tree");

        var job = await fx.ConvertAsync([tree], BuiltInData.CreatePresets().Single(p => p.Id == "zip-all"));

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(Path.Combine(dir, "tree_files.zip"), job.Outputs.Single());
        var check = Path.Combine(dir, "check");
        ZipFile.ExtractToDirectory(job.Outputs.Single(), check);
        Assert.Equal(Snapshot(tree), Snapshot(Path.Combine(check, "tree")));
    }

    [Theory]
    [InlineData("7z")]
    [InlineData("tgz")]
    [InlineData("txz")]
    public async Task Combine_into_other_archive_formats(string format)
    {
        var dir = fx.NewFolder();
        var one = Path.Combine(dir, "하나.txt");
        var two = Path.Combine(Directory.CreateDirectory(Path.Combine(dir, "sub")).FullName, "하나.txt");
        await File.WriteAllTextAsync(one, "1", Ct);
        await File.WriteAllTextAsync(two, "2", Ct);

        var job = await fx.ConvertAsync([one, two], new Preset { TargetFormat = format, Archive = { CombineIntoOne = true } });
        Assert.Equal(JobState.Completed, job.State);

        var folder = (await ConvertOkAsync(job.Outputs.Single(), Extract)).Outputs.Single();
        Assert.Equal("1", await File.ReadAllTextAsync(Path.Combine(folder, "하나.txt"), Ct));
        Assert.Equal("2", await File.ReadAllTextAsync(Path.Combine(folder, "하나 (2).txt"), Ct));
    }

    // ───────── Filee's own readers ─────────

    [Fact]
    public async Task Alz_with_stored_deflated_and_bzip2_entries_and_korean_names()
    {
        var dir = fx.NewFolder();
        var big = Words(2_000_000); // three 900k bzip2 blocks
        var small = Encoding.UTF8.GetBytes("알집 테스트 ALZ");
        var alz = Path.Combine(dir, "알집.alz");
        WriteAlz(alz,
        [
            new("폴더\\", null),
            new("폴더\\저장.txt", small, Method: 0),
            new("압축.txt", Words(10_000), Method: 2),
            new("큰 파일.txt", big, Method: 1, Packed: ToAlzBzip2(await Bzip2Async(big, dir))),
        ]);

        var folder = (await ConvertOkAsync(alz, Extract)).Outputs.Single();

        Assert.Equal(small, await File.ReadAllBytesAsync(Path.Combine(folder, "폴더", "저장.txt"), Ct));
        Assert.Equal(Words(10_000), await File.ReadAllBytesAsync(Path.Combine(folder, "압축.txt"), Ct));
        Assert.Equal(big, await File.ReadAllBytesAsync(Path.Combine(folder, "큰 파일.txt"), Ct));
        Assert.Equal(KnownTime, File.GetLastWriteTime(Path.Combine(folder, "압축.txt")));

        var zip = (await ConvertOkAsync(alz, new Preset { TargetFormat = "zip" })).Outputs.Single();
        using var archive = ZipFile.OpenRead(zip);
        Assert.Contains(archive.Entries, e => e.FullName == "폴더/저장.txt");
    }

    [Fact]
    public void Alz_reader_refuses_escaping_and_encrypted_entries_without_writing_outside()
    {
        var dir = fx.NewFolder();
        var target = Directory.CreateDirectory(Path.Combine(dir, "out")).FullName;
        var slip = Path.Combine(dir, "slip.alz");
        WriteAlz(slip, [new("ok.txt", [1]), new("..\\..\\evil.txt", [2])]);
        var locked = Path.Combine(dir, "locked.alz");
        WriteAlz(locked, [new("secret.txt", [3], Encrypted: true)]);

        var error = Assert.Throws<InvalidDataException>(() => AlzReader.Extract(slip, target, Ct));
        Assert.Contains("outside the target folder", error.Message);
        Assert.False(File.Exists(Path.Combine(dir, "evil.txt")));
        Assert.Contains("password-protected", Assert.Throws<InvalidDataException>(() => AlzReader.Extract(locked, target, Ct)).Message);
    }

    [Fact]
    public async Task Egg_with_store_deflate_bzip2_lzma_and_multi_block_entries()
    {
        var dir = fx.NewFolder();
        var text = Words(30_000);
        var part1 = Words(5_000);
        var part2 = Noise(7_000, 3);
        var egg = Path.Combine(dir, "에그.egg");
        WriteEgg(egg,
        [
            new("문서/", true),
            new("문서/stored.txt", false, new EggBlock(text, 0)),
            new("deflate.txt", false, new EggBlock(text, 1)),
            new("bzip2.txt", false, new EggBlock(text, 2, await Bzip2Async(text, dir))),
            new("lzma.txt", false, new EggBlock(text, 4, EggLzma(await RawLzmaAsync(text, endMarker: false, dir)))),
            new("두 블록.bin", false, new EggBlock(part1, 1), new EggBlock(part2, 0)),
        ]);

        var folder = (await ConvertOkAsync(egg, Extract)).Outputs.Single();

        foreach (var name in new[] { "문서/stored.txt", "deflate.txt", "bzip2.txt", "lzma.txt" })
            Assert.Equal(text, await File.ReadAllBytesAsync(Path.Combine(folder, name), Ct));
        byte[] joined = [.. part1, .. part2];
        Assert.Equal(joined, await File.ReadAllBytesAsync(Path.Combine(folder, "두 블록.bin"), Ct));
        Assert.Equal(KnownTime, File.GetLastWriteTime(Path.Combine(folder, "deflate.txt")));
    }

    [Fact]
    public async Task Solid_egg_archives_fail_with_a_clear_message()
    {
        var dir = fx.NewFolder();
        var egg = Path.Combine(dir, "solid.egg");
        WriteEgg(egg, [new("a.txt", false, new EggBlock([1, 2, 3], 0))], solid: true);

        var job = await fx.ConvertAsync([egg], Extract);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains("solid", job.Files[0].ErrorDetail);
    }

    [Fact]
    public async Task Lzip_files_and_tar_lz_are_unpacked()
    {
        var dir = fx.NewFolder();
        var first = Words(40_000);
        var second = Noise(3_000, 9);
        var lz = Path.Combine(dir, "log.txt.lz");
        // Two members, as written by plzip or "cat a.lz b.lz".
        byte[] members = [.. await LzipAsync(first, dir), .. await LzipAsync(second, dir)];
        await File.WriteAllBytesAsync(lz, members, Ct);

        var folder = (await ConvertOkAsync(lz, Extract)).Outputs.Single();
        byte[] both = [.. first, .. second];
        Assert.Equal(both, await File.ReadAllBytesAsync(Path.Combine(folder, "log.txt"), Ct));

        var tree = MakeTree(dir, "tree");
        using var tar = new MemoryStream();
        await TarFile.CreateFromDirectoryAsync(tree, tar, includeBaseDirectory: false, Ct);
        var tarLz = Path.Combine(dir, "backup.tar.lz");
        await File.WriteAllBytesAsync(tarLz, await LzipAsync(tar.ToArray(), dir), Ct);

        var unpacked = (await ConvertOkAsync(tarLz, Extract)).Outputs.Single();
        Assert.Equal(Snapshot(tree), Snapshot(unpacked));
        var zip = (await ConvertOkAsync(tarLz, new Preset { TargetFormat = "zip" })).Outputs.Single();
        Assert.EndsWith("backup.zip", zip);
    }

    [Theory]
    [InlineData("backup.tar.zst")]
    [InlineData("backup.tzst")]
    public async Task Zstandard_tar_unpacks_into_its_files_and_converts_to_zip(string name)
    {
        var dir = fx.NewFolder();
        var tree = MakeTree(dir, "tree");
        using var tar = new MemoryStream();
        await TarFile.CreateFromDirectoryAsync(tree, tar, includeBaseDirectory: false, Ct);
        var tzst = Path.Combine(dir, name);
        await File.WriteAllBytesAsync(tzst, ArchiveFormatBuilders.Zstd(tar.ToArray()), Ct);
        Assert.Equal("tzst", FormatRegistry.Detect(tzst)?.Id);

        // Both stages at once, by Filee's own reader (#1646): the files themselves come out, not a backup.tar to unpack
        // again.
        var unpacked = (await ConvertOkAsync(tzst, Extract)).Outputs.Single();
        Assert.Equal(Snapshot(tree), Snapshot(unpacked));

        var zip = (await ConvertOkAsync(tzst, new Preset { TargetFormat = "zip" })).Outputs.Single();
        Assert.EndsWith("backup.zip", zip);
        var check = Path.Combine(dir, "check");
        ZipFile.ExtractToDirectory(zip, check);
        Assert.Equal(Snapshot(tree), Snapshot(check));
    }

    [Fact]
    public async Task A_single_zstandard_file_unpacks_to_the_file_and_converts_to_gzip()
    {
        var dir = fx.NewFolder();
        var data = Words(300_000);
        var zst = Path.Combine(dir, "server.log.zst");
        await File.WriteAllBytesAsync(zst, ArchiveFormatBuilders.Zstd(data), Ct);

        var folder = (await ConvertOkAsync(zst, Extract)).Outputs.Single();
        Assert.Equal(data, await File.ReadAllBytesAsync(Path.Combine(folder, "server.log"), Ct));

        var gz = (await ConvertOkAsync(zst, new Preset { TargetFormat = "gz" })).Outputs.Single();
        await using var gzip = new GZipStream(File.OpenRead(gz), CompressionMode.Decompress);
        using var back = new MemoryStream();
        await gzip.CopyToAsync(back, Ct);
        Assert.Equal(data, back.ToArray());
    }

    [Fact]
    public async Task Bzip2_decoder_reads_standard_multi_block_streams()
    {
        var dir = fx.NewFolder();
        var data = Words(2_500_000);
        var bz2 = await Bzip2Async(data, dir);

        using var output = new MemoryStream();
        Bzip2Decoder.Decompress(new MemoryStream(bz2), output, alzFraming: false, long.MaxValue, Ct);
        Assert.Equal(data, output.ToArray());

        // A flipped bit is caught by the block checksum instead of producing wrong data.
        bz2[bz2.Length / 2] ^= 0x10;
        Assert.ThrowsAny<InvalidDataException>(() =>
        {
            Bzip2Decoder.Decompress(new MemoryStream(bz2), new MemoryStream(), alzFraming: false, long.MaxValue, Ct);
        });
    }

    // ───────── Helpers ─────────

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
    public void Entry_names_are_made_valid_file_names_inside_the_root()
    {
        var root = fx.NewFolder();
        Assert.Equal(Path.Combine(root, "폴더", "파일.txt"), ArchiveSafety.ResolveEntryPath(root, @"폴더\파일.txt", "x.alz"));
        Assert.Equal(Path.Combine(root, "a_b", "_CON.txt"), ArchiveSafety.ResolveEntryPath(root, "a|b/CON.txt", "x.alz"));
        Assert.Equal(Path.Combine(root, "file.txt_stream"), ArchiveSafety.ResolveEntryPath(root, "file.txt:stream", "x.alz")); // no NTFS streams
        Assert.Equal(Path.Combine(root, "dir", "file_"), ArchiveSafety.ResolveEntryPath(root, "./dir//file?", "x.alz"));
        // macOS refuses noncharacters in names ("Illegal byte sequence"); a lone surrogate has no UTF-8 form.
        Assert.Equal(Path.Combine(root, "__txt"), ArchiveSafety.ResolveEntryPath(root, "￿￾txt", "x.7z"));
        Assert.Equal(Path.Combine(root, "a_b_c"), ArchiveSafety.ResolveEntryPath(root, "a﷐b\uD800c", "x.7z"));
        Assert.Equal(Path.Combine(root, "__.txt"), ArchiveSafety.ResolveEntryPath(root, "\U0001FFFF.txt", "x.7z"));
        Assert.Equal(Path.Combine(root, "\U0001F600.txt"), ArchiveSafety.ResolveEntryPath(root, "\U0001F600.txt", "x.7z"));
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

    [Fact]
    public void Clashing_names_in_one_archive_are_numbered()
    {
        var root = Path.GetTempPath();
        var items = ArchiveConverter.UniqueEntries([Path.Combine(root, "a", "x.txt"), Path.Combine(root, "b", "X.txt"),
            Path.Combine(root, "c", "x.txt"), Path.Combine(root, "d", "y")]);
        Assert.Equal(["x.txt", "X (2).txt", "x (3).txt", "y"], items.Select(i => i.EntryName));
    }

    [Theory]
    [InlineData(0x14, 1u << 20)]
    [InlineData(0xD3, (1u << 19) - 6 * (1u << 15))] // 2^19 minus 6/16
    [InlineData(0x0C, 4096u)]
    public void Lzip_dictionary_sizes(int coded, uint expected) =>
        Assert.Equal(expected, LzipReader.DictionarySize(coded));

    private static byte[] ReadAll(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    // ───────────────────────── ANSYS Workbench archives (issue #294) ─────────────────────────

    [Fact]
    public async Task A_workbench_wbpz_archive_keeps_every_entry_when_converted_to_zip()
    {
        var input = Path.Combine(fx.NewFolder(), "project.wbpz");
        var expected = new Dictionary<string, byte[]>
        {
            ["project.wbpj"] = Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><Project name=\"Archive payload\"/>"),
            ["project_files/dp0/SYS/MECH/model.dat"] = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray(),
            ["user_files/ملاحظات.txt"] = Encoding.UTF8.GetBytes("مرحبا 中文 한국어\n"),
        };
        using (var archive = ZipFile.Open(input, ZipArchiveMode.Create))
        {
            foreach (var (name, bytes) in expected)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(bytes);
            }
            archive.CreateEntry("project_files/empty/");
        }

        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "zip" });

        Assert.Equal(JobState.Completed, job.State);
        using var output = ZipFile.OpenRead(Assert.Single(job.Outputs));
        Assert.Equal(expected.Keys.Order(), output.Entries.Where(e => !e.FullName.EndsWith('/')).Select(e => e.FullName).Order());
        foreach (var (name, bytes) in expected)
        {
            using var entry = output.GetEntry(name)!.Open();
            using var data = new MemoryStream();
            entry.CopyTo(data);
            Assert.Equal(bytes, data.ToArray());
        }
        Assert.NotNull(output.GetEntry("project_files/empty/"));
    }

    [Fact]
    public async Task A_wbpz_that_is_no_archive_fails()
    {
        var input = Path.Combine(fx.NewFolder(), "invalid.wbpz");
        await File.WriteAllTextAsync(input, "This is not an archive.", TestContext.Current.CancellationToken);
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "zip" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
    }

    // ───────────────────────── AI agent skill packages (issue #2014) ─────────────────────────

    [Fact]
    public async Task An_agent_skill_archive_is_recognised_as_zip_and_unpacks_skill_md_intact()
    {
        var dir = fx.NewFolder();
        var skillPath = Path.Combine(dir, "my-skill.skill");
        var zipPath = Path.Combine(dir, "my-skill-ref.zip");
        const string skillMd = "---\nname: my-skill\ndescription: Sample AI agent skill\n---\n\n# My Skill\n\nUse this skill for testing (한국어).\n";
        const string resource = "helper resource content\n";
        var expected = new Dictionary<string, byte[]>
        {
            ["my-skill/SKILL.md"] = Encoding.UTF8.GetBytes(skillMd),
            ["my-skill/resources/guide.txt"] = Encoding.UTF8.GetBytes(resource),
        };
        using (var archive = ZipFile.Open(skillPath, ZipArchiveMode.Create))
        {
            foreach (var (name, bytes) in expected)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(bytes);
            }
        }
        File.Copy(skillPath, zipPath);
        var originalBytes = await File.ReadAllBytesAsync(skillPath, Ct);

        Assert.Same(FormatRegistry.Get("zip"), FormatRegistry.Detect(skillPath));
        Assert.Equal("zip", FormatRegistry.Get("zip").PrimaryExtension);

        var skillFolder = (await ConvertOkAsync(skillPath, Extract)).Outputs.Single();
        var zipFolder = (await ConvertOkAsync(zipPath, Extract)).Outputs.Single();

        Assert.Equal(Path.Combine(dir, "my-skill"), skillFolder);
        Assert.Equal(skillMd, await File.ReadAllTextAsync(Path.Combine(skillFolder, "SKILL.md"), Ct));
        Assert.Equal(resource, await File.ReadAllTextAsync(Path.Combine(skillFolder, "resources", "guide.txt"), Ct));
        Assert.Equal(Snapshot(zipFolder), Snapshot(skillFolder));
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(skillPath, Ct));
    }

    [Fact]
    public async Task A_skill_file_that_is_no_archive_fails()
    {
        var input = Path.Combine(fx.NewFolder(), "invalid.skill");
        await File.WriteAllTextAsync(input, "This is not an archive.", Ct);
        var job = await fx.ConvertAsync([input], Extract);
        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
        Assert.Equal("This is not an archive.", await File.ReadAllTextAsync(input, Ct));
    }

    // ───────────────────────── Adobe extension packages (issue #1382) ─────────────────────────

    [Fact]
    public void A_zxp_is_read_but_never_written()
    {
        var planner = fx.Catalog.CreatePlanner(["archive"]);
        Assert.Null(planner.Plan("zip", "zxp"));
        Assert.Null(planner.Plan("7z", "zxp"));
    }

    [Fact]
    public async Task An_adobe_zxp_extracts_and_converts_to_zip_with_its_signature_file()
    {
        var input = Path.Combine(fx.NewFolder(), "panel.zxp");
        // The layout ZXPSignCmd writes: the mimetype first, the extension's files, the signature in META-INF.
        var expected = new Dictionary<string, byte[]>
        {
            ["mimetype"] = Encoding.ASCII.GetBytes("application/vnd.adobe.air-ucf-package+zip"),
            ["CSXS/manifest.xml"] = Encoding.UTF8.GetBytes("<ExtensionManifest ExtensionBundleId=\"com.example.panel\"/>"),
            ["client/index.html"] = Encoding.UTF8.GetBytes("<!doctype html><title>패널</title>"),
            ["META-INF/signatures.xml"] = Encoding.UTF8.GetBytes("<signatures/>"),
        };
        using (var archive = ZipFile.Open(input, ZipArchiveMode.Create))
            foreach (var (name, bytes) in expected)
            {
                using var entry = archive.CreateEntry(name, name == "mimetype" ? CompressionLevel.NoCompression : CompressionLevel.Optimal).Open();
                entry.Write(bytes);
            }
        var original = await File.ReadAllBytesAsync(input, Ct);

        var folder = (await ConvertOkAsync(input, Extract)).Outputs.Single();
        foreach (var (name, bytes) in expected)
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(folder, name), Ct));

        var zip = (await ConvertOkAsync(input, new Preset { TargetFormat = "zip" })).Outputs.Single();
        Assert.EndsWith("panel.zip", zip);
        using var output = ZipFile.OpenRead(zip);
        Assert.Equal(expected.Keys.Order(), output.Entries.Where(e => !e.FullName.EndsWith('/')).Select(e => e.FullName).Order());
        Assert.Equal(original, await File.ReadAllBytesAsync(input, Ct));
    }

    // ──────────────── NuGet and Android packages (issues #1465, #1464) ────────────────

    [Theory]
    [InlineData("nupkg")]
    [InlineData("apks")]
    [InlineData("aab")]
    [InlineData("msix")]
    [InlineData("msi")]
    public void A_package_is_read_but_never_written(string package)
    {
        var planner = fx.Catalog.CreatePlanner(["archive"]);
        Assert.Null(planner.Plan("zip", package));
        Assert.Null(planner.Plan("7z", package));
        Assert.Null(planner.Plan(FormatRegistry.Folder, package));
    }

    /// <summary>The entries each kind of package holds, laid out as the tool that makes it does.</summary>
    private static Dictionary<string, byte[]> PackageEntries(string extension) => extension switch
    {
        "nupkg" or "snupkg" => new()
        {
            ["_rels/.rels"] = Encoding.UTF8.GetBytes("<Relationships/>"),
            ["Example.Lib.nuspec"] = Encoding.UTF8.GetBytes("<package><metadata><id>Example.Lib</id><description>예제</description></metadata></package>"),
            ["lib/net8.0/Example.Lib." + (extension == "nupkg" ? "dll" : "pdb")] = Noise(4096, 1),
            ["package/services/metadata/core-properties/0123456789abcdef.psmdcp"] = Encoding.UTF8.GetBytes("<coreProperties/>"),
            ["[Content_Types].xml"] = Encoding.UTF8.GetBytes("<Types/>"),
        },
        // bundletool's .apks: the splits and a table of contents.
        "apks" => new()
        {
            ["toc.pb"] = Noise(64, 2),
            ["splits/base-master.apk"] = Apk("base"),
            ["splits/base-arm64_v8a.apk"] = Apk("arm64"),
        },
        // APKPure's .xapk: a manifest, the APKs, the icon and an expansion file.
        "xapk" => new()
        {
            ["manifest.json"] = Encoding.UTF8.GetBytes("{\"package_name\":\"com.example.app\",\"name\":\"예제\"}"),
            ["com.example.app.apk"] = Apk("base"),
            ["config.arm64_v8a.apk"] = Apk("arm64"),
            ["icon.png"] = Noise(256, 3),
            ["Android/obb/com.example.app/main.1.com.example.app.obb"] = Noise(8192, 4),
        },
        // APKMirror's .apkm: info.json and the APKs.
        "apkm" => new()
        {
            ["info.json"] = Encoding.UTF8.GetBytes("{\"pname\":\"com.example.app\"}"),
            ["base.apk"] = Apk("base"),
            ["split_config.xxhdpi.apk"] = Apk("xxhdpi"),
        },
        // An Android App Bundle: a folder per module and the bundle's config.
        "aab" => new()
        {
            ["BundleConfig.pb"] = Noise(32, 5),
            ["base/manifest/AndroidManifest.xml"] = Noise(512, 6),
            ["base/dex/classes.dex"] = Noise(2048, 7),
            ["base/resources.pb"] = Noise(128, 8),
            ["base/res/values/strings.xml"] = Encoding.UTF8.GetBytes("<resources><string name=\"app\">예제</string></resources>"),
            ["META-INF/MANIFEST.MF"] = Encoding.ASCII.GetBytes("Manifest-Version: 1.0\r\n"),
        },
        "msix" or "appx" or "msixbundle" or "appxbundle" => new()
        {
            ["AppxManifest.xml"] = Encoding.UTF8.GetBytes("<Package/>"),
            ["AppxBlockMap.xml"] = Encoding.UTF8.GetBytes("<BlockMap/>"),
            ["AppxSignature.p7x"] = Noise(128, 12),
            ["Assets/图标.png"] = Noise(256, 13),
            ["payload/app.msix"] = Apk("nested"),
        },
        _ => throw new ArgumentOutOfRangeException(nameof(extension)),
    };

    /// <summary>A small APK (itself a ZIP): it must come out as one file, not unpacked.</summary>
    private static byte[] Apk(string name)
    {
        using var buffer = new MemoryStream();
        using (var apk = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var manifest = apk.CreateEntry("AndroidManifest.xml").Open())
                manifest.Write(Noise(256, name.Length));
            using var dex = apk.CreateEntry("classes.dex").Open();
            dex.Write(Encoding.UTF8.GetBytes(name));
        }
        return buffer.ToArray();
    }

    private static void WritePackage(string path, Dictionary<string, byte[]> entries)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, bytes) in entries)
        {
            // APKs and expansion files are stored, as the Android tools write them.
            var level = name.EndsWith(".apk", StringComparison.Ordinal) || name.EndsWith(".obb", StringComparison.Ordinal)
                ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
            using var entry = archive.CreateEntry(name, level).Open();
            entry.Write(bytes);
        }
    }

    [Theory]
    [InlineData("Example.Lib.1.0.0.nupkg")]
    [InlineData("Example.Lib.1.0.0.snupkg")]
    [InlineData("app.apks")]
    [InlineData("com.example.app.xapk")]
    [InlineData("com.example.app_1.0-1_minAPI24.apkm")]
    [InlineData("app-release.aab")]
    [InlineData("app.msix")]
    [InlineData("app.appx")]
    [InlineData("app.msixbundle")]
    [InlineData("app.appxbundle")]
    public async Task A_package_extracts_and_converts_to_zip_and_tar_with_every_entry(string fileName)
    {
        var input = Path.Combine(fx.NewFolder(), fileName);
        var expected = PackageEntries(Path.GetExtension(fileName).TrimStart('.'));
        WritePackage(input, expected);
        var original = await File.ReadAllBytesAsync(input, Ct);
        var name = Path.GetFileNameWithoutExtension(fileName);

        var folder = (await ConvertOkAsync(input, Extract)).Outputs.Single();
        foreach (var (entry, bytes) in expected)
            Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(folder, entry), Ct)); // the APKs stay files
        Assert.Equal(expected.Count, Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length);

        var zip = (await ConvertOkAsync(input, new Preset { TargetFormat = "zip" })).Outputs.Single();
        Assert.Equal(name + ".zip", Path.GetFileName(zip));
        using (var output = ZipFile.OpenRead(zip))
            foreach (var (entry, bytes) in expected)
            {
                using var stream = output.GetEntry(entry)!.Open();
                using var copy = new MemoryStream();
                await stream.CopyToAsync(copy, Ct);
                Assert.Equal(bytes, copy.ToArray());
            }

        if (Path.GetExtension(fileName).EndsWith("msix", StringComparison.OrdinalIgnoreCase))
        {
            var sevenZip = (await ConvertOkAsync(input, new Preset { TargetFormat = "7z" })).Outputs.Single();
            var unpacked = (await ConvertOkAsync(sevenZip, Extract)).Outputs.Single();
            foreach (var (entry, bytes) in expected)
                Assert.Equal(bytes, await File.ReadAllBytesAsync(Path.Combine(unpacked, entry), Ct));
        }

        var tar = (await ConvertOkAsync(input, new Preset { TargetFormat = "tar" })).Outputs.Single();
        Assert.Equal(name + ".tar", Path.GetFileName(tar));
        var files = new List<string>();
        await using (var reader = new TarReader(File.OpenRead(tar)))
            while (await reader.GetNextEntryAsync(cancellationToken: Ct) is { } entry)
                if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                    files.Add(entry.Name);
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), files.Order(StringComparer.Ordinal));
        Assert.Equal(original, await File.ReadAllBytesAsync(input, Ct));
    }

    [Theory]
    [InlineData("broken.nupkg")]
    [InlineData("broken.xapk")]
    [InlineData("broken.aab")]
    [InlineData("broken.msix")]
    public async Task A_package_that_is_no_archive_fails_as_not_an_archive(string fileName)
    {
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, fileName);
        await File.WriteAllTextAsync(input, "This is not a package.", Ct);

        var job = await fx.ConvertAsync([input], Extract);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains("not a valid archive", job.Files[0].ErrorDetail);
        Assert.Empty(job.Outputs);
        Assert.Equal([fileName], Directory.GetFileSystemEntries(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_cut_off_package_fails_instead_of_hanging()
    {
        var dir = fx.NewFolder();
        var whole = Path.Combine(dir, "whole.xapk");
        WritePackage(whole, PackageEntries("xapk"));
        var bytes = await File.ReadAllBytesAsync(whole, Ct);
        File.Delete(whole);
        var input = Path.Combine(dir, "cut.xapk");
        await File.WriteAllBytesAsync(input, bytes[..(bytes.Length / 2)], Ct);

        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = "zip" }).WaitAsync(TimeSpan.FromMinutes(2), Ct);

        Assert.Equal(JobState.Failed, job.State);
        Assert.False(string.IsNullOrWhiteSpace(job.Files[0].ErrorDetail));
        Assert.Empty(job.Outputs);
    }
}
