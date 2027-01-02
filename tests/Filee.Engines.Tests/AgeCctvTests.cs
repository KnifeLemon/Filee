// The 147 official C2SP CCTV age test vectors: decrypt classification, partial plaintext hashes and round-trips.

using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Filee.Engines.Age;

namespace Filee.Engines.Tests;

public class AgeCctvTests
{
    private static readonly string VectorsFolder = Path.Combine(AppContext.BaseDirectory, "AgeVectors");

    public static IEnumerable<object[]> VectorNames() =>
        Directory.Exists(VectorsFolder)
            ? Directory.GetFiles(VectorsFolder).Where(f => !f.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.Ordinal).Select(f => new object[] { Path.GetFileName(f) })
            : [];

    [Theory]
    [MemberData(nameof(VectorNames))]
    public void CCTV_vector_decrypts_as_expected(string name)
    {
        var raw = File.ReadAllBytes(Path.Combine(VectorsFolder, name));
        var lines = Encoding.ASCII.GetString(raw).Split('\n');
        var headerLines = new List<string>();
        var index = 0;
        while (index < lines.Length && lines[index].TrimEnd('\r').Length > 0)
            headerLines.Add(lines[index++].TrimEnd('\r'));
        Assert.True(headerLines.Count > 0 && index < lines.Length, $"{name}: no metadata separator");
        var pairs = headerLines.Select(l => l.Split(": ", 2)).ToList();
        var metadata = pairs.GroupBy(p => p[0]).ToDictionary(g => g.Key, g => g.First().Length > 1 ? g.First()[1] : "");
        var fileStart = string.Join("\n", lines[..(index + 1)]).Length + 1;
        var file = raw[fileStart..];
        if (metadata.TryGetValue("compressed", out var compressed) && compressed == "zlib")
        {
            using var inflated = new MemoryStream();
            using (var deflate = new ZLibStream(new MemoryStream(file), CompressionMode.Decompress))
                deflate.CopyTo(inflated);
            file = inflated.ToArray();
        }
        var armored = metadata.GetValueOrDefault("armored") == "yes";
        var expect = metadata["expect"];
        var identities = new List<AgeIdentity>();
        foreach (var pair in metadata.Where(m => m.Key == "passphrase"))
            identities.Add(new AgeScryptIdentity(pair.Value));
        foreach (var pair in metadata.Where(m => m.Key == "identity"))
        {
            AgeX25519Identity? x = null;
            AgeHybridIdentity? pq = null;
            Assert.True(AgeX25519Identity.TryParseSecret(pair.Value, out x)
                || AgeHybridIdentity.TryParseSecret(pair.Value, out pq), $"{name}: bad identity");
            if (x is not null) identities.Add(x);
            if (pq is not null) identities.Add(pq);
        }

        using var input = new MemoryStream(file, writable: false);
        using var output = new MemoryStream();
        var result = AgeFile.Decrypt(input, output, identities,
            cancellationToken: TestContext.Current.CancellationToken, armored: armored ? true : null);
        var actual = result switch
        {
            AgeFailure.Ok => "success",
            AgeFailure.ArmorFailure => "armor failure",
            AgeFailure.HeaderFailure => "header failure",
            AgeFailure.NoMatch => "no match",
            AgeFailure.HmacFailure => "HMAC failure",
            AgeFailure.PayloadFailure => "payload failure",
            _ => "unknown",
        };
        Assert.True(expect == actual, $"{name}: expected '{expect}', got '{actual}'");
        if (expect is "success" or "payload failure")
        {
            var hash = Convert.ToHexString(SHA256.HashData(output.ToArray())).ToLowerInvariant();
            Assert.Equal(metadata.GetValueOrDefault("payload"), hash);
        }
        // Round-trip the armor and the header encoding the same way the reference testkit does.
        if (armored && expect != "armor failure")
        {
            Assert.True(AgeHeader.TryDearmor(file, out var decoded));
            var normalized = Encoding.ASCII.GetString(file).Replace("\r\n", "\n").Trim() + "\n";
            Assert.Equal(normalized, Encoding.ASCII.GetString(AgeHeader.Armor(decoded)));
            file = decoded;
        }
        if (!armored && expect is not ("header failure" or "HMAC failure")
            && metadata.TryGetValue("file key", out var fileKeyHex))
        {
            Assert.True(AgeHeader.TryParse(file, out var header, out var consumed, out var parseFailure, TestContext.Current.CancellationToken), $"{name}: header parse {parseFailure}");
            var (reencoded, _) = AgeHeader.Write(header!.Stanzas, Convert.FromHexString(fileKeyHex));
            Assert.Equal(file[..consumed], reencoded);
        }
        if (expect == "success" && metadata.TryGetValue("file key", out var keyHex))
        {
            Assert.True(AgeHeader.TryParse(file, out _, out var consumed, out var parseFailure, TestContext.Current.CancellationToken), $"{name}: header parse {parseFailure}");
            var fileKey = Convert.FromHexString(keyHex);
            using var decrypted = new MemoryStream();
            Assert.True(AgeStream.Decrypt(new MemoryStream(file[consumed..]), decrypted, fileKey,
                cancellationToken: TestContext.Current.CancellationToken), $"{name}: payload decrypt");
            Assert.Equal(output.ToArray(), decrypted.ToArray());
            using var reencrypted = new MemoryStream();
            AgeStream.Encrypt(new MemoryStream(decrypted.ToArray()), reencrypted, fileKey,
                cancellationToken: TestContext.Current.CancellationToken);
            using var roundTripped = new MemoryStream();
            Assert.True(AgeStream.Decrypt(new MemoryStream(reencrypted.ToArray()), roundTripped, fileKey,
                cancellationToken: TestContext.Current.CancellationToken), $"{name}: payload round-trip");
            Assert.Equal(decrypted.ToArray(), roundTripped.ToArray());
        }
    }
}
