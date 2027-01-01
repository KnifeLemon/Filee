// Installer programs (.exe, #1369): Inno Setup extraction, NSIS/self-extractor extraction through 7-Zip, folder names,
// checksums, call-instruction decoding, safety checks, and the fallback to the program icon for other .exe files.

using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Archives;
using static Filee.Engines.Tests.ArchiveBuilders;
using static Filee.Engines.Tests.InnoBuilder;

namespace Filee.Engines.Tests;

public class InstallerTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void SkipWithout7Zip()
    {
        var engine = fx.Converters.Single(c => c.Id == "archive");
        Assert.SkipUnless(fx.Catalog.StatusOf(engine).IsAvailable, "7-Zip not found (pwsh build/fetch-engines.ps1 -Only 7zip)");
    }

    private string WriteInstaller(string folder, InnoBuilder builder, string name = "setup.exe")
    {
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    private string ExtractDirectly(string installer)
    {
        var target = Directory.CreateDirectory(Path.Combine(fx.NewFolder(), "out")).FullName;
        var scratch = Directory.CreateDirectory(Path.Combine(fx.NewFolder(), "scratch")).FullName;
        InnoPackage.Extract(installer, target, scratch, null, null, Ct);
        return target;
    }

    private async Task<string> ConvertOkAsync(string source, string presetId)
    {
        var job = await fx.ConvertAsync([source], BuiltInData.CreatePresets().Single(p => p.Id == presetId));
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    [Fact]
    public void Inno_files_keep_their_folders_constants_and_duplicates()
    {
        var dir = fx.NewFolder();
        var profile = Encoding.UTF8.GetBytes("synthetic colour profile");
        var readme = Encoding.UTF8.GetBytes("read me first");
        var temporary = Encoding.UTF8.GetBytes("wizard image");
        var system = Encoding.UTF8.GetBytes("system driver");
        var builder = new InnoBuilder()
            .Add(@"{app}\Profile\screen.icc", profile)
            .Add(@"{app}\readme.txt", readme)
            .Add(@"{app}\readme.txt", Encoding.UTF8.GetBytes("second"))
            .Add(@"{tmp}\wizard.bmp", temporary)
            .Add(@"{sys}\driver.sys", system)
            .AddExternal(@"{app}\kept-out.dll", @"C:\external\kept-out.dll");
        var path = WriteInstaller(dir, builder);

        Assert.Equal(FormatRegistry.Installer, FormatRegistry.Detect(path)?.Id);
        Assert.Equal(InstallerKind.Inno, InstallerFormat.Detect(path));
        var folder = ExtractDirectly(path);

        Assert.Equal(profile, File.ReadAllBytes(Path.Combine(folder, "Profile", "screen.icc")));
        Assert.Equal(readme, File.ReadAllBytes(Path.Combine(folder, "readme.txt")));
        Assert.Equal("second"u8.ToArray(), File.ReadAllBytes(Path.Combine(folder, "readme_1.txt")));
        Assert.Equal(temporary, File.ReadAllBytes(Path.Combine(folder, "tmp", "wizard.bmp")));
        Assert.Equal(system, File.ReadAllBytes(Path.Combine(folder, "sys", "driver.sys")));
        Assert.False(File.Exists(Path.Combine(folder, "kept-out.dll")));
    }

    [Fact]
    public void Inno_call_instruction_transform_is_reversed_across_64_kib_blocks()
    {
        var dir = fx.NewFolder();
        var data = Enumerable.Range(0, 70_000).Select(i => (byte)(i * 7)).ToArray();
        data[100] = 0xE8;
        data[101] = 0x34;
        data[102] = 0x12;
        data[103] = 0x00;
        data[104] = 0x00;
        data[65_632] = 0xE9;
        data[65_633] = 0xF0;
        data[65_634] = 0xFF;
        data[65_635] = 0xFF;
        data[65_636] = 0xFF;
        var builder = new InnoBuilder().Add(@"{app}\tool.bin", data, callOptimized: true);
        var path = WriteInstaller(dir, builder);

        var folder = ExtractDirectly(path);
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(folder, "tool.bin")));
    }

    [Theory]
    [InlineData("5.5.7")]
    [InlineData("6.1.0")]
    [InlineData("6.4.3")]
    [InlineData("6.5.0")]
    [InlineData("6.6.1")]
    [InlineData("6.7.0")]
    [InlineData("7.1.1")]
    public void Inno_versions_share_the_same_extraction(string version)
    {
        var dir = fx.NewFolder();
        var payload = Encoding.UTF8.GetBytes("payload for " + version);
        var builder = new InnoBuilder { Version = version }.Add(@"{app}\payload.txt", payload);
        var path = WriteInstaller(dir, builder);

        var folder = ExtractDirectly(path);
        Assert.Equal(payload, File.ReadAllBytes(Path.Combine(folder, "payload.txt")));
    }

    [Fact]
    public async Task Inno_installer_extracts_and_converts_to_zip()
    {
        SkipWithout7Zip();
        var dir = fx.NewFolder();
        var builder = new InnoBuilder()
            .Add(@"{app}\Profile\screen.icc", "colour profile"u8.ToArray())
            .Add(@"{app}\notes.txt", "notes"u8.ToArray());
        var path = WriteInstaller(dir, builder);

        var folder = await ConvertOkAsync(path, "extract");
        Assert.Equal("colour profile"u8.ToArray(), File.ReadAllBytes(Path.Combine(folder, "Profile", "screen.icc")));
        Assert.Equal("notes"u8.ToArray(), File.ReadAllBytes(Path.Combine(folder, "notes.txt")));

        var zip = await ConvertOkAsync(path, "to-zip");
        using var archive = ZipFile.OpenRead(zip);
        Assert.Equal(["Profile/screen.icc", "notes.txt"],
            archive.Entries.Where(e => e.Length > 0).Select(e => e.FullName).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("cab")]
    public async Task Self_extracting_archives_extract_with_their_folder_names(string kind)
    {
        SkipWithout7Zip();
        var dir = fx.NewFolder();
        var payload = Encoding.UTF8.GetBytes("self extracting payload");
        byte[] overlay;
        if (kind == "zip")
        {
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var entry = zip.CreateEntry("Folder/inside.txt").Open())
                    entry.Write(payload);
                using (var root = zip.CreateEntry("root.txt").Open())
                    root.Write("root"u8);
            }
            overlay = ms.ToArray();
        }
        else
        {
            overlay = MsiBuilder.BuildCab(("inside.txt", payload));
        }
        var path = Path.Combine(dir, "self-extracting.exe");
        File.WriteAllBytes(path, PeWithOverlay(overlay));
        Assert.Equal(FormatRegistry.Installer, FormatRegistry.Detect(path)?.Id);

        var folder = await ConvertOkAsync(path, "extract");
        if (kind == "zip")
        {
            Assert.Equal(payload, File.ReadAllBytes(Path.Combine(folder, "Folder", "inside.txt")));
            Assert.Equal("root"u8.ToArray(), File.ReadAllBytes(Path.Combine(folder, "root.txt")));
        }
        else
        {
            Assert.Equal(payload, File.ReadAllBytes(Path.Combine(folder, "inside.txt")));
        }
    }

    [Fact]
    public async Task Seven_zip_self_extractor_extracts()
    {
        SkipWithout7Zip();
        var dir = fx.NewFolder();
        var input = Path.Combine(dir, "inside.txt");
        await File.WriteAllTextAsync(input, "seven zip sfx", Ct);
        var archive = Path.Combine(dir, "payload.7z");
        await Run7zAsync("a", "-t7z", archive, input);
        var path = Path.Combine(dir, "self-extracting.exe");
        File.WriteAllBytes(path, PeWithOverlay(await File.ReadAllBytesAsync(archive, Ct)));
        Assert.Equal(InstallerKind.SevenZip, InstallerFormat.Detect(path));

        var folder = await ConvertOkAsync(path, "extract");
        Assert.Equal("seven zip sfx", await File.ReadAllTextAsync(Path.Combine(folder, "inside.txt"), Ct));
    }

    [Fact]
    public void Encrypted_and_damaged_installers_fail_cleanly()
    {
        var dir = fx.NewFolder();
        foreach (var (builder, expected) in new[]
        {
            (new InnoBuilder { Encrypted = true }.Add(@"{app}\file.txt", "x"u8.ToArray()), "error.installer_encrypted"),
            (new InnoBuilder { EncryptedChunk = true }.Add(@"{app}\file.txt", "x"u8.ToArray()), "error.installer_encrypted"),
            (new InnoBuilder { InvalidHeaderBlockCrc = true }.Add(@"{app}\file.txt", "x"u8.ToArray()), "error.installer_unreadable"),
            (new InnoBuilder { CorruptChecksum = true }.Add(@"{app}\file.txt", "x"u8.ToArray()), "error.installer_unreadable"),
            (new InnoBuilder { Version = "5.5.6" }.Add(@"{app}\file.txt", "x"u8.ToArray()), "error.installer_unreadable"),
        })
        {
            var path = WriteInstaller(dir, builder, Guid.NewGuid().ToString("N") + ".exe");
            var target = Directory.CreateDirectory(Path.Combine(fx.NewFolder(), "out")).FullName;
            var scratch = Directory.CreateDirectory(Path.Combine(fx.NewFolder(), "scratch")).FullName;
            var error = Assert.Throws<ConversionRefusedException>(() => InnoPackage.Extract(path, target, scratch, null, null, Ct));
            Assert.Equal(expected, error.ErrorKey);
            Assert.Empty(Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories));
        }
    }

    [Fact]
    public async Task Installer_without_packed_files_says_so()
    {
        var dir = fx.NewFolder();
        foreach (var builder in new[]
        {
            new InnoBuilder(),
            new InnoBuilder().AddExternal(@"{app}\loose.dll", @"C:\elsewhere\loose.dll"),
        })
        {
            var path = WriteInstaller(dir, builder, Guid.NewGuid().ToString("N") + ".exe");
            var target = Directory.CreateDirectory(Path.Combine(fx.NewFolder(), "out")).FullName;
            var scratch = Directory.CreateDirectory(Path.Combine(fx.NewFolder(), "scratch")).FullName;
            var error = Assert.Throws<ConversionRefusedException>(() => InnoPackage.Extract(path, target, scratch, null, null, Ct));
            Assert.Equal("error.installer_no_files", error.ErrorKey);
        }
    }

    [Fact]
    public void Unsafe_installer_destinations_cannot_escape_the_target()
    {
        var root = fx.NewFolder();
        var inner = Directory.CreateDirectory(Path.Combine(root, "inner")).FullName;
        var builder = new InnoBuilder().Add(@"..\..\escape.txt", "owned"u8.ToArray());
        var path = WriteInstaller(inner, builder);
        var target = Directory.CreateDirectory(Path.Combine(root, "out")).FullName;
        var scratch = Directory.CreateDirectory(Path.Combine(root, "scratch")).FullName;

        Assert.Throws<InvalidDataException>(() => InnoPackage.Extract(path, target, scratch, null, null, Ct));
        Assert.False(File.Exists(Path.Combine(root, "escape.txt")));
        Assert.Empty(Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Non_installer_exe_fails_archive_extraction_and_keeps_icon_conversion()
    {
        var dir = fx.NewFolder();
        var file = Path.Combine(dir, "notes.exe");
        await File.WriteAllTextAsync(file, "not a program", Ct);
        var target = Directory.CreateDirectory(Path.Combine(dir, "out")).FullName;
        var scratch = Directory.CreateDirectory(Path.Combine(dir, "scratch")).FullName;

        var error = await Assert.ThrowsAsync<ConversionRefusedException>(() =>
            InstallerPackage.ExtractAsync(file, target, SevenZip.Locate(), scratch, null, null, null, Ct));
        Assert.Equal("error.installer_unreadable", error.ErrorKey);
        Assert.Equal(FormatRegistry.Program, FormatRegistry.Detect(file)?.Id);
        Assert.True(FormatRegistry.IsProgram(file));
    }
}
