// Roblox places and models (#2267): binary and XML trees extract to a folder, ZIP, TAR or TAR.GZ of .luau scripts with
// Script/LocalScript/ModuleScript suffixes and safe names; malformed, hostile and oversized inputs are refused cleanly.

using System.IO.Compression;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Engines.Roblox;

namespace Filee.Engines.Tests;

public class RobloxTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private async Task<string> ConvertOkAsync(string path, string target)
    {
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    private static Dictionary<string, string> ZipFiles(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries.Where(e => !e.FullName.EndsWith('/')))
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            result[entry.FullName] = reader.ReadToEnd();
        }
        return result;
    }

    private static string[] FolderFiles(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(folder, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)];

    private static byte[] Binary(params RobloxNode[] roots)
    {
        var builder = new RobloxBinaryBuilder();
        builder.Roots.AddRange(roots);
        return builder.Build();
    }

    private void AssertInvalid(string name, byte[] bytes, string errorKey = "error.rbxl_invalid", RobloxLimits? limits = null)
    {
        var path = Write(name, bytes);
        var error = Assert.Throws<ConversionRefusedException>(() => RobloxConverter.ReadScripts(path, limits, Ct));
        Assert.Equal(errorKey, error.ErrorKey);
    }

    [Fact]
    public async Task Binary_place_extracts_scripts_in_tree_as_zip_and_folder()
    {
        var source = "local M = {}\r\nreturn \"한글😀\"\r\n";
        var roots = new[]
        {
            new RobloxNode("ServerScriptService").Add(
                new RobloxNode("Folder", "Systems").Add(
                    new RobloxNode("Script", "Hello World", "print(\"hello\")\nreturn 1\n"),
                    new RobloxNode("LocalScript", "Client", "print('client')\n"),
                    new RobloxNode("ModuleScript", "Config", source)),
                new RobloxNode("ModuleScript", "CON", "return true"),
                new RobloxNode("Script", "../evil:name", "print(1)"),
                new RobloxNode("ModuleScript", "Empty", "")),
            new RobloxNode("ReplicatedStorage").Add(
                new RobloxNode("ModuleScript", "Shared", "return 42")),
        };
        var path = Write("place.rbxl", Binary(roots));
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ReplicatedStorage/Shared.luau"] = "return 42",
            ["ServerScriptService/Systems/Client.client.luau"] = "print('client')\n",
            ["ServerScriptService/Systems/Config.luau"] = source,
            ["ServerScriptService/Systems/Hello World.server.luau"] = "print(\"hello\")\nreturn 1\n",
            ["ServerScriptService/_CON.luau"] = "return true",
            ["ServerScriptService/_evil_name.server.luau"] = "print(1)",
            ["ServerScriptService/Empty.luau"] = "",
        };

        var zipPath = await ConvertOkAsync(path, "zip");
        var fromZip = ZipFiles(zipPath);
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), fromZip.Keys.Order(StringComparer.Ordinal));
        Assert.All(expected, pair => Assert.Equal(pair.Value, fromZip[pair.Key]));
        Assert.DoesNotContain(fromZip.Keys, key => key.Split('/').Any(part => part is "." or ".." || part.Contains(':') || part.Contains('\\')));

        var folder = await ConvertOkAsync(path, FormatRegistry.Folder);
        Assert.Equal(expected.Keys.Order(StringComparer.Ordinal), FolderFiles(folder));
        Assert.All(expected, pair => Assert.Equal(pair.Value, File.ReadAllText(Path.Combine(folder, pair.Key.Replace('/', Path.DirectorySeparatorChar)), Encoding.UTF8)));
    }

    [Theory]
    [InlineData("rbxl", true, RobloxCompression.None)]
    [InlineData("rbxl", true, RobloxCompression.Lz4)]
    [InlineData("rbxl", true, RobloxCompression.Zstd)]
    [InlineData("rbxlx", false, RobloxCompression.None)]
    [InlineData("rbxm", true, RobloxCompression.Zstd)]
    [InlineData("rbxmx", false, RobloxCompression.None)]
    public async Task Binary_compressions_and_xml_trees_yield_identical_scripts(string extension, bool binary, RobloxCompression compression)
    {
        var source = "print(\"<&>\")\n-- ]]> line";
        var tree = new[]
        {
            new RobloxNode("Model", "Gun").Add(
                new RobloxNode("Script", "Fire", source),
                new RobloxNode("LocalScript", "Client", "print('x')"),
                new RobloxNode("ModuleScript", "Shared", "return {}")),
        };
        byte[] bytes;
        if (binary)
        {
            var builder = new RobloxBinaryBuilder { Compression = compression };
            builder.Roots.AddRange(tree);
            bytes = builder.Build();
        }
        else
        {
            bytes = RobloxXmlBuilder.Build(tree, useCdata: extension == "rbxmx");
        }
        var path = Write("model." + extension, bytes);
        var zip = await ConvertOkAsync(path, "zip");
        var files = ZipFiles(zip);
        Assert.Equal(
            ["Gun/Client.client.luau", "Gun/Fire.server.luau", "Gun/Shared.luau"],
            files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(source, files["Gun/Fire.server.luau"]);
        Assert.Equal("print('x')", files["Gun/Client.client.luau"]);
        Assert.Equal("return {}", files["Gun/Shared.luau"]);
    }

    [Fact]
    public async Task Content_sniffing_finds_xml_under_rbxl_and_binary_under_rbxlx()
    {
        var tree = new[] { new RobloxNode("ModuleScript", "Script", "return 1") };
        var xmlPath = Write("xml-content.rbxl", RobloxXmlBuilder.Build(tree));
        var binaryPath = Write("binary-content.rbxlx", Binary(tree));
        foreach (var path in new[] { xmlPath, binaryPath })
        {
            var files = ZipFiles(await ConvertOkAsync(path, "zip"));
            Assert.Equal("return 1", Assert.Single(files.Values));
            Assert.Equal("Script.luau", Assert.Single(files.Keys));
        }
    }

    [Fact]
    public async Task Duplicate_sibling_names_and_script_children_get_unique_paths()
    {
        var roots = new[]
        {
            new RobloxNode("Workspace").Add(
                new RobloxNode("Folder", "Dup").Add(
                    new RobloxNode("ModuleScript", "Same", "1"),
                    new RobloxNode("ModuleScript", "Same", "2"),
                    new RobloxNode("Script", "Same", "3"),
                    new RobloxNode("LocalScript", "Same", "4"),
                    new RobloxNode("ModuleScript", "Same.server", "5"),
                    new RobloxNode("Script", "Same.client", "6"),
                    new RobloxNode("ModuleScript", "A/B", "7"),
                    new RobloxNode("ModuleScript", "A\\B", "8")),
                new RobloxNode("Folder", "Dup").Add(
                    new RobloxNode("ModuleScript", "Nested", "9")),
                new RobloxNode("Script", "Parent", "10").Add(
                    new RobloxNode("ModuleScript", "Child", "11")),
                new RobloxNode("ModuleScript", new string('x', 200), "12")),
        };
        var files = ZipFiles(await ConvertOkAsync(Write("duplicates.rbxl", Binary(roots)), "zip"));
        Assert.Equal("1", files["Workspace/Dup/Same.luau"]);
        Assert.Equal("2", files["Workspace/Dup/Same (2).luau"]);
        Assert.Equal("3", files["Workspace/Dup/Same.server.luau"]);
        Assert.Equal("4", files["Workspace/Dup/Same.client.luau"]);
        Assert.Equal("5", files["Workspace/Dup/Same.server (2).luau"]);
        Assert.Equal("6", files["Workspace/Dup/Same.client.server.luau"]);
        Assert.Equal("7", files["Workspace/Dup/A_B.luau"]);
        Assert.Equal("8", files["Workspace/Dup/A_B (2).luau"]);
        Assert.Equal("9", files["Workspace/Dup (2)/Nested.luau"]);
        Assert.Equal("10", files["Workspace/Parent.server.luau"]);
        Assert.Equal("11", files["Workspace/Parent/Child.luau"]);
        var longName = files.Keys.Single(key => key.Contains("xxxx", StringComparison.Ordinal));
        Assert.True(longName.Split('/')[1].Length <= 120, longName);
        Assert.EndsWith(".luau", longName, StringComparison.Ordinal);
        Assert.Equal("12", files[longName]);
    }

    [Theory]
    [InlineData("rbxl", true)]
    [InlineData("rbxlx", false)]
    public async Task Files_without_scripts_refuse_with_no_scripts(string extension, bool binary)
    {
        var bytes = binary ? Binary(new RobloxNode("Folder", "Empty")) : RobloxXmlBuilder.Build([new RobloxNode("Folder", "Empty")]);
        var path = Write("noscripts." + extension, bytes);
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "zip" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.rbxl_no_scripts", Assert.Single(job.Files).ErrorKey);
    }

    [Fact]
    public async Task Empty_roblox_document_refuses_with_no_scripts()
    {
        var path = Write("empty.rbxlx", Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><roblox version=\"4\"></roblox>"));
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "zip" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.rbxl_no_scripts", Assert.Single(job.Files).ErrorKey);
    }

    [Fact]
    public async Task Script_without_source_is_left_out()
    {
        var path = Write("nosource.rbxlx", RobloxXmlBuilder.Build([new RobloxNode("ModuleScript", "NoSource")]));
        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "zip" });
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.rbxl_no_scripts", Assert.Single(job.Files).ErrorKey);
    }

    [Fact]
    public async Task Archive_targets_zip_tar_and_tgz_work_and_routes_use_roblox_engine()
    {
        var path = Write("pack.rbxl", Binary(new RobloxNode("Folder", "A").Add(new RobloxNode("ModuleScript", "M", "return 1"))));
        var zip = ZipFiles(await ConvertOkAsync(path, "zip"));
        Assert.Equal("return 1", zip["A/M.luau"]);
        var tarPath = await ConvertOkAsync(path, "tar");
        using (var tarStream = File.OpenRead(tarPath))
        using (var tar = new System.Formats.Tar.TarReader(tarStream))
        {
            var names = new List<string>();
            while (tar.GetNextEntry() is { } entry)
                if (entry.EntryType == System.Formats.Tar.TarEntryType.RegularFile)
                    names.Add(entry.Name);
            Assert.Contains("A/M.luau", names);
        }
        var tgzPath = await ConvertOkAsync(path, "tgz");
        using var tgz = new GZipStream(File.OpenRead(tgzPath), CompressionMode.Decompress);
        using var tarFromGz = new System.Formats.Tar.TarReader(tgz);
        var gzNames = new List<string>();
        while (tarFromGz.GetNextEntry() is { } entry)
            if (entry.EntryType == System.Formats.Tar.TarEntryType.RegularFile)
                gzNames.Add(entry.Name);
        Assert.Contains("A/M.luau", gzNames);

        var planner = fx.Catalog.CreatePlanner();
        foreach (var target in new[] { "zip", "tar", "tgz", FormatRegistry.Folder })
        {
            var route = planner.Plan("rbxl", target);
            Assert.NotNull(route);
            Assert.Equal("roblox", Assert.Single(route.Steps).Converter.Id);
        }
        Assert.Contains(fx.Converters, converter => converter.Id == "roblox" && converter.GetStatus().IsAvailable);
    }

    [Fact]
    public void Malformed_binary_headers_and_chunks_are_refused()
    {
        var valid = Binary(new RobloxNode("Folder", "A").Add(new RobloxNode("Script", "S", "print(1)")));
        AssertInvalid("short.rbxl", [1, 2, 3]);
        var badMagic = (byte[])valid.Clone();
        badMagic[0] = (byte)'X';
        AssertInvalid("magic.rbxl", badMagic);
        var badSignature = (byte[])valid.Clone();
        badSignature[8] = 0;
        AssertInvalid("signature.rbxl", badSignature);
        var badVersion = (byte[])valid.Clone();
        badVersion[14] = 1;
        AssertInvalid("version.rbxl", badVersion);
        var negative = (byte[])valid.Clone();
        negative[16] = 0xFF;
        negative[17] = 0xFF;
        negative[18] = 0xFF;
        negative[19] = 0xFF;
        AssertInvalid("header-count.rbxl", negative);
        AssertInvalid("truncated.rbxl", valid[..^1]);
        var badEnd = (byte[])valid.Clone();
        badEnd[^1] = (byte)'!';
        AssertInvalid("end-marker.rbxl", badEnd);

        var noEnd = new RobloxBinaryBuilder { IncludeEnd = false };
        noEnd.Roots.Add(new RobloxNode("ModuleScript", "S", "return 1"));
        AssertInvalid("no-end.rbxl", noEnd.Build());

        var noParents = new RobloxBinaryBuilder { IncludeParents = false };
        noParents.Roots.Add(new RobloxNode("ModuleScript", "S", "return 1"));
        AssertInvalid("no-parents.rbxl", noParents.Build());
    }

    [Fact]
    public void Malformed_binary_structure_is_refused()
    {
        var builder = new RobloxBinaryBuilder();
        builder.Roots.Add(new RobloxNode("Folder", "A").Add(new RobloxNode("Script", "S", "print(1)")));
        builder.TransformChunk = (name, body) => name == "PRNT" ? body[..^1] : body;
        AssertInvalid("parent-length.rbxl", builder.Build());

        var selfParent = new RobloxBinaryBuilder();
        selfParent.Roots.Add(new RobloxNode("ModuleScript", "S", "return 1"));
        selfParent.TransformChunk = (name, body) =>
        {
            if (name != "PRNT")
                return body;
            var copy = (byte[])body.Clone();
            copy[^4] = copy[^3] = copy[^2] = copy[^1] = 0;
            return copy;
        };
        AssertInvalid("self-parent.rbxl", selfParent.Build());

        var missingParent = new RobloxBinaryBuilder();
        missingParent.Roots.Add(new RobloxNode("ModuleScript", "S", "return 1"));
        missingParent.TransformChunk = (name, body) =>
        {
            if (name != "PRNT")
                return body;
            var copy = (byte[])body.Clone();
            copy[^1] = 0xC6;
            return copy;
        };
        AssertInvalid("missing-parent.rbxl", missingParent.Build());

        var badProperty = new RobloxBinaryBuilder();
        badProperty.Roots.Add(new RobloxNode("ModuleScript", "S", "return 1"));
        badProperty.TransformChunk = (name, body) =>
        {
            if (name != "PROP")
                return body;
            var copy = (byte[])body.Clone();
            copy[0] = 99;
            return copy;
        };
        AssertInvalid("property-class.rbxl", badProperty.Build());

        var badUtf8 = new RobloxBinaryBuilder();
        badUtf8.Roots.Add(new RobloxNode("Folder", "Name"));
        badUtf8.TransformChunk = (name, body) =>
        {
            if (name != "PROP" || !body.AsSpan(8, 4).SequenceEqual("Name"u8))
                return body;
            var copy = (byte[])body.Clone();
            copy[^1] = 0xFF;
            return copy;
        };
        AssertInvalid("utf8.rbxl", badUtf8.Build());

        var duplicateClass = new RobloxBinaryBuilder();
        duplicateClass.Roots.Add(new RobloxNode("Folder", "A"));
        duplicateClass.Roots.Add(new RobloxNode("Model", "B"));
        var instChunks = 0;
        duplicateClass.TransformChunk = (name, body) =>
        {
            if (name != "INST")
                return body;
            var copy = (byte[])body.Clone();
            if (instChunks++ == 1)
                copy[0] = copy[1] = copy[2] = copy[3] = 0;
            return copy;
        };
        AssertInvalid("duplicate-class.rbxl", duplicateClass.Build());
    }

    [Fact]
    public void Malformed_compressed_chunks_are_refused()
    {
        var lz4 = new RobloxBinaryBuilder { Compression = RobloxCompression.Lz4 };
        lz4.Roots.Add(new RobloxNode("ModuleScript", "S", "return 1"));
        lz4.MutateFile = bytes => bytes[48] = 0;
        AssertInvalid("bad-lz4.rbxl", lz4.Build());

        var zstd = new RobloxBinaryBuilder { Compression = RobloxCompression.Zstd };
        zstd.Roots.Add(new RobloxNode("ModuleScript", "S", "return 1"));
        zstd.MutateFile = bytes => bytes[48] = 0;
        AssertInvalid("bad-zstd.rbxl", zstd.Build());
    }

    [Fact]
    public void Lz4_block_decoder_handles_matches_overlap_and_errors()
    {
        Assert.Equal("AAAAAAAAAA"u8.ToArray(), RobloxBinary.DecompressLz4([0x15, (byte)'A', 0x01, 0x00], 10));
        Assert.Equal("abcabcabc"u8.ToArray(), RobloxBinary.DecompressLz4([0x32, (byte)'a', (byte)'b', (byte)'c', 0x03, 0x00], 9));
        Assert.Equal("hello"u8.ToArray(), RobloxBinary.DecompressLz4([0x50, (byte)'h', (byte)'e', (byte)'l', (byte)'l', (byte)'o'], 5));
        Assert.Throws<ConversionRefusedException>(() => RobloxBinary.DecompressLz4([0x10, (byte)'A', 0x00, 0x00], 2));
        Assert.Throws<ConversionRefusedException>(() => RobloxBinary.DecompressLz4([0x50, (byte)'h'], 5));
        Assert.Throws<ConversionRefusedException>(() => RobloxBinary.DecompressLz4([0x10, (byte)'A', 0x01, 0x00], 2));
        Assert.Throws<ConversionRefusedException>(() => RobloxBinary.DecompressLz4([0xF0], 20));
    }

    [Fact]
    public void Malformed_xml_is_refused()
    {
        AssertInvalid("not-xml.rbxlx", Encoding.UTF8.GetBytes("<other version=\"4\"></other>"));
        AssertInvalid("no-version.rbxlx", Encoding.UTF8.GetBytes("<roblox></roblox>"));
        AssertInvalid("wrong-version.rbxlx", Encoding.UTF8.GetBytes("<roblox version=\"3\"></roblox>"));
        AssertInvalid("unclosed.rbxlx", Encoding.UTF8.GetBytes("<roblox version=\"4\"><Item class=\"Folder\" referent=\"RBX0\">"));
        AssertInvalid("dtd.rbxlx", Encoding.UTF8.GetBytes("<!DOCTYPE roblox [<!ENTITY x \"y\">]><roblox version=\"4\"></roblox>"));
        AssertInvalid("missing-class.rbxlx", Encoding.UTF8.GetBytes("<roblox version=\"4\"><Item referent=\"RBX0\"></Item></roblox>"));
        AssertInvalid("missing-referent.rbxlx", Encoding.UTF8.GetBytes("<roblox version=\"4\"><Item class=\"Folder\"></Item></roblox>"));
        AssertInvalid("null-referent.rbxlx", Encoding.UTF8.GetBytes("<roblox version=\"4\"><Item class=\"Folder\" referent=\"null\"></Item></roblox>"));
        AssertInvalid("property-markup.rbxlx", Encoding.UTF8.GetBytes(
            "<roblox version=\"4\"><Item class=\"ModuleScript\" referent=\"RBX0\"><Properties><ProtectedString name=\"Source\"><x/></ProtectedString></Properties></Item></roblox>"));
        AssertInvalid("trailing.rbxlx", Encoding.UTF8.GetBytes("<roblox version=\"4\"></roblox><roblox version=\"4\"></roblox>"));
        AssertInvalid("junk.rbxl", Encoding.UTF8.GetBytes("not a roblox file"));
        AssertInvalid("empty.rbxl", []);
    }

    [Fact]
    public void Limits_refuse_deep_large_and_hostile_inputs()
    {
        var deep = new RobloxNode("Folder", "L0");
        var current = deep;
        for (var i = 1; i <= 5; i++)
            current = current.Add(new RobloxNode("Folder", $"L{i}")).Children[^1];
        current.Add(new RobloxNode("ModuleScript", "Deep", "return 1"));
        var deepPath = Write("deep.rbxl", Binary(deep));
        AssertInvalid("deep.rbxl", File.ReadAllBytes(deepPath), "error.document_too_large", new RobloxLimits { MaxTreeDepth = 4 });

        var deepXml = RobloxXmlBuilder.Build([deep]);
        AssertInvalid("deep.rbxlx", deepXml, "error.document_too_large", new RobloxLimits { MaxTreeDepth = 4 });

        var two = Binary(new RobloxNode("Folder", "A").Add(new RobloxNode("ModuleScript", "One", "123456")),
            new RobloxNode("ModuleScript", "Two", "abcdef"));
        AssertInvalid("file-size.rbxl", two, "error.document_too_large", new RobloxLimits { MaxFileSizeBytes = 10 });
        AssertInvalid("instances.rbxl", two, "error.document_too_large", new RobloxLimits { MaxInstances = 2 });
        AssertInvalid("scripts.rbxl", two, "error.document_too_large", new RobloxLimits { MaxScripts = 1 });
        AssertInvalid("script-size.rbxl", two, "error.document_too_large", new RobloxLimits { MaxScriptBytes = 3 });
        AssertInvalid("source-bytes.rbxl", two, "error.document_too_large", new RobloxLimits { MaxTotalSourceBytes = 10 });
        AssertInvalid("chunk-size.rbxl", two, "error.document_too_large", new RobloxLimits { MaxChunkBytes = 16 });

        var zstd = new RobloxBinaryBuilder { Compression = RobloxCompression.Zstd };
        zstd.Roots.Add(new RobloxNode("ModuleScript", "S", new string('a', 500)));
        AssertInvalid("decompressed.rbxl", zstd.Build(), "error.document_too_large", new RobloxLimits { MaxTotalDecompressedBytes = 50 });
        AssertInvalid("xml-script-size.rbxlx", RobloxXmlBuilder.Build([new RobloxNode("ModuleScript", "S", "1234567890")]),
            "error.document_too_large", new RobloxLimits { MaxScriptBytes = 3 });
        AssertInvalid("xml-source-bytes.rbxlx", RobloxXmlBuilder.Build([new RobloxNode("ModuleScript", "S", "1234567890")]),
            "error.document_too_large", new RobloxLimits { MaxTotalSourceBytes = 4 });
    }

    [Fact]
    public async Task Failed_conversion_keeps_existing_outputs_and_leaves_no_temp_files()
    {
        var folder = fx.NewFolder();
        var input = Path.Combine(folder, "broken.rbxl");
        File.WriteAllBytes(input, Binary(new RobloxNode("Folder", "A")).Take(40).ToArray());
        var existingZip = Path.Combine(folder, "broken.zip");
        var sentinel = "existing zip bytes"u8.ToArray();
        File.WriteAllBytes(existingZip, sentinel);
        var existingFolder = Path.Combine(folder, "broken");
        Directory.CreateDirectory(existingFolder);
        var marker = Path.Combine(existingFolder, "keep.txt");
        File.WriteAllBytes(marker, sentinel);

        var zipJob = await fx.ConvertAsync([input], new Preset { TargetFormat = "zip", Output = { Conflict = ConflictPolicy.Overwrite } });
        Assert.Equal(JobState.Failed, zipJob.State);
        Assert.Equal("error.rbxl_invalid", Assert.Single(zipJob.Files).ErrorKey);
        Assert.Equal(sentinel, File.ReadAllBytes(existingZip));

        var folderJob = await fx.ConvertAsync([input], new Preset { TargetFormat = FormatRegistry.Folder, Output = { Conflict = ConflictPolicy.Overwrite } });
        Assert.Equal(JobState.Failed, folderJob.State);
        Assert.Equal(sentinel, File.ReadAllBytes(marker));
        Assert.Equal(3, Directory.GetFileSystemEntries(folder).Length);
        Assert.DoesNotContain(Directory.GetFileSystemEntries(folder), entry => Path.GetFileName(entry).StartsWith(".broken", StringComparison.Ordinal));
    }

    [Fact]
    public void Cancellation_is_honoured()
    {
        var path = Write("cancel.rbxl", Binary(new RobloxNode("ModuleScript", "S", "return 1")));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => RobloxConverter.ReadScripts(path, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task Extracted_luau_files_are_recognised_as_text()
    {
        var path = Write("script.luau", Encoding.UTF8.GetBytes("print(\"luau\")\n"));
        Assert.Equal("txt", FormatRegistry.Detect(path)?.Id);
        var output = await ConvertOkAsync(path, "txt");
        Assert.Contains("print(\"luau\")", File.ReadAllText(output, Encoding.UTF8));
    }
}
