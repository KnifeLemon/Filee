// Builds deterministic .pkpass packages for the Wallet pass tests: pass.json, generated solid pictures, localization
// folders and arbitrary entries. No binary fixture files live in the repository.

using System.IO.Compression;
using System.Text;
using ImageMagick;

namespace Filee.Engines.Tests;

/// <summary>Builds a .pkpass ZIP in a temp folder from test data.</summary>
internal sealed class PkPassBuilder
{
    public string PassJson { get; set; } =
        """
        {"formatVersion":1,"passTypeIdentifier":"pass.test.example","serialNumber":"001","teamIdentifier":"TESTTEAM01",
         "organizationName":"Example Org","description":"Example pass",
         "generic":{"primaryFields":[{"key":"member","label":"Member","value":"Ada"}]}}
        """;

    private readonly Dictionary<string, byte[]> _entries = new(StringComparer.Ordinal);

    public PkPassBuilder WithJson(string json)
    {
        PassJson = json;
        return this;
    }

    public PkPassBuilder Add(string name, byte[] bytes)
    {
        _entries[name] = bytes;
        return this;
    }

    public PkPassBuilder AddText(string name, string text, Encoding? encoding = null) =>
        Add(name, (encoding ?? new UTF8Encoding(false)).GetBytes(text));

    public PkPassBuilder AddPng(string name, uint width, uint height, string color)
    {
        using var image = new MagickImage(new MagickColor(color), width, height);
        _entries[name] = image.ToByteArray(MagickFormat.Png);
        return this;
    }

    public PkPassBuilder AddStrings(string locale, string content, Encoding? encoding = null) =>
        Add($"{locale}.lproj/pass.strings", (encoding ?? Encoding.Unicode).GetPreamble().Concat((encoding ?? Encoding.Unicode).GetBytes(content)).ToArray());

    /// <summary>Writes the package to <paramref name="folder"/> and returns its path.</summary>
    public string Save(string folder, string name = "pass.pkpass")
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        Write(zip, "pass.json", Encoding.UTF8.GetBytes(PassJson));
        foreach (var (entryName, bytes) in _entries)
            Write(zip, entryName, bytes);
        return path;
    }

    private static void Write(ZipArchive zip, string name, byte[] bytes)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var target = entry.Open();
        target.Write(bytes);
    }
}
