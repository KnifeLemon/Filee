// Real-world age encryption tests (#2089): full converter pipeline, wrong passphrase vs damaged file, truncation,
// large multi-chunk files, no plaintext leakage, key-based recipients and ASCII armor.

using System.Security.Cryptography;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Age;

namespace Filee.Engines.Tests;

public class AgeTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private const string Passphrase = "correct horse battery staple";

    private static Preset Restore() => new()
    {
        TargetFormat = BuiltInData.SameAsSource,
        Output = { Conflict = ConflictPolicy.Overwrite },
    };

    [Fact]
    public async Task Encrypt_then_decrypt_restores_exact_bytes_and_name()
    {
        var dir = fx.NewFolder();
        var original = Path.Combine(dir, "report.pdf");
        var content = Encoding.UTF8.GetBytes("%PDF-1.7\n" + new string('A', 70_000) + "\n%%EOF\n");
        await File.WriteAllBytesAsync(original, content, TestContext.Current.CancellationToken);

        var encrypted = await fx.ConvertAsync([original],
            new Preset { TargetFormat = "age" }, archivePassword: new ArchivePassword(Passphrase));
        Assert.True(encrypted.State == JobState.Completed, string.Join("; ", encrypted.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var ageFile = Assert.Single(encrypted.Outputs);
        Assert.Equal("report.pdf.age", Path.GetFileName(ageFile));
        var ciphertext = await File.ReadAllBytesAsync(ageFile, TestContext.Current.CancellationToken);
        Assert.StartsWith("age-encryption.org/v1\n-> scrypt ", Encoding.ASCII.GetString(ciphertext), StringComparison.Ordinal);
        Assert.DoesNotContain(Encoding.ASCII.GetBytes("%PDF-1.7"), ciphertext);
        Assert.DoesNotContain(new byte[4096], ciphertext);

        var decrypted = await fx.ConvertAsync([ageFile],
            Restore(), archivePassword: new ArchivePassword(Passphrase));
        Assert.True(decrypted.State == JobState.Completed, string.Join("; ", decrypted.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var restored = Assert.Single(decrypted.Outputs);
        Assert.Equal("report.pdf", Path.GetFileName(restored));
        Assert.Equal(content, await File.ReadAllBytesAsync(restored, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Wrong_passphrase_is_distinct_from_damaged_file()
    {
        var dir = fx.NewFolder();
        var original = Path.Combine(dir, "secret.txt");
        await File.WriteAllTextAsync(original, "secret contents", TestContext.Current.CancellationToken);
        var encrypted = await fx.ConvertAsync([original],
            new Preset { TargetFormat = "age" }, archivePassword: new ArchivePassword(Passphrase));
        Assert.True(encrypted.State == JobState.Completed, string.Join("; ", encrypted.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var ageFile = encrypted.Outputs.Single();
        var decrypt = Restore();

        var wrong = await fx.ConvertAsync([ageFile], decrypt, archivePassword: new ArchivePassword("not the passphrase"));
        Assert.Equal("error.age_wrong_passphrase", Assert.Single(wrong.Files).ErrorKey);
        Assert.Empty(wrong.Outputs);

        var missing = await fx.ConvertAsync([ageFile], decrypt);
        Assert.Equal("error.age_passphrase_required", Assert.Single(missing.Files).ErrorKey);

        // Flip one byte of the encrypted payload, keeping the header intact.
        var bytes = await File.ReadAllBytesAsync(ageFile, TestContext.Current.CancellationToken);
        bytes[^1] ^= 1;
        var tampered = Path.Combine(dir, "tampered.age");
        await File.WriteAllBytesAsync(tampered, bytes, TestContext.Current.CancellationToken);
        var damaged = await fx.ConvertAsync([tampered], decrypt, archivePassword: new ArchivePassword(Passphrase));
        Assert.Equal("error.age_damaged", Assert.Single(damaged.Files).ErrorKey);

        // Truncating the payload is also detected.
        var truncated = Path.Combine(dir, "truncated.age");
        await File.WriteAllBytesAsync(truncated, bytes[..^10], TestContext.Current.CancellationToken);
        var cut = await fx.ConvertAsync([truncated], decrypt, archivePassword: new ArchivePassword(Passphrase));
        Assert.Equal("error.age_damaged", Assert.Single(cut.Files).ErrorKey);
    }

    [Fact]
    public async Task Many_files_share_one_passphrase_asked_once()
    {
        var dir = fx.NewFolder();
        var files = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            var path = Path.Combine(dir, $"doc{i}.txt");
            await File.WriteAllTextAsync(path, $"Document {i} with some text", TestContext.Current.CancellationToken);
            files.Add(path);
        }
        var encrypted = await fx.ConvertAsync(files, new Preset { TargetFormat = "age" },
            archivePassword: new ArchivePassword(Passphrase));
        Assert.Equal(5, encrypted.Files.Count(f => f.State == FileState.Done));
        var ageFiles = encrypted.Outputs.ToList();
        Assert.Equal(5, ageFiles.Count);
        Assert.Equal(5, ageFiles.Count(p => p.EndsWith(".txt.age", StringComparison.Ordinal)));

        var decrypted = await fx.ConvertAsync(ageFiles,
            Restore(), archivePassword: new ArchivePassword(Passphrase));
        Assert.True(decrypted.Files.Count(f => f.State == FileState.Done) == 5,
            string.Join("; ", decrypted.Files.Select(f => $"{f.SourcePath}: {f.ErrorKey} {f.ErrorDetail}")));
        foreach (var restored in decrypted.Outputs)
        {
            var number = Path.GetFileNameWithoutExtension(restored)[3..];
            Assert.Equal($"Document {number} with some text", File.ReadAllText(restored));
        }
    }

    [Fact]
    public async Task Large_file_across_many_chunks_round_trips_without_leakage()
    {
        var dir = fx.NewFolder();
        var original = Path.Combine(dir, "large.txt");
        var content = new byte[3 * 1024 * 1024 + 137];
        RandomNumberGenerator.Fill(content);
        for (var i = 0; i < content.Length; i++)
            content[i] = (byte)('a' + content[i] % 26);
        await File.WriteAllBytesAsync(original, content, TestContext.Current.CancellationToken);
        var encrypted = await fx.ConvertAsync([original],
            new Preset { TargetFormat = "age" }, archivePassword: new ArchivePassword(Passphrase));
        Assert.True(encrypted.State == JobState.Completed, string.Join("; ", encrypted.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        var ageFile = encrypted.Outputs.Single();
        var ciphertext = await File.ReadAllBytesAsync(ageFile, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(content.AsSpan(0, 1024), ciphertext);
        var decrypted = await fx.ConvertAsync([ageFile],
            Restore(), archivePassword: new ArchivePassword(Passphrase));
        Assert.True(decrypted.State == JobState.Completed, string.Join("; ", decrypted.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        Assert.Equal(content, await File.ReadAllBytesAsync(decrypted.Outputs.Single(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Armored_age_file_decrypts_through_the_converter_pipeline()
    {
        var dir = fx.NewFolder();
        var original = Path.Combine(dir, "note.txt");
        await File.WriteAllTextAsync(original, "Armored age content", TestContext.Current.CancellationToken);
        var encrypted = await fx.ConvertAsync([original],
            new Preset { TargetFormat = "age" }, archivePassword: new ArchivePassword(Passphrase));
        Assert.True(encrypted.State == JobState.Completed, "encrypt failed");
        var ageFile = encrypted.Outputs.Single();
        var armored = AgeHeader.Armor(await File.ReadAllBytesAsync(ageFile, TestContext.Current.CancellationToken));
        var armoredPath = Path.Combine(dir, "note.txt.age");
        File.Delete(ageFile);
        await File.WriteAllBytesAsync(armoredPath, armored, TestContext.Current.CancellationToken);

        var restored = await fx.ConvertAsync([armoredPath], Restore(), archivePassword: new ArchivePassword(Passphrase));
        Assert.True(restored.State == JobState.Completed,
            "restore failed: " + string.Join("; ", restored.Files.Select(f => $"{f.State} {f.ErrorKey} {f.ErrorDetail}")));
        Assert.Equal("Armored age content", File.ReadAllText(restored.Outputs.Single()));
    }

    [Fact]
    public void Passphrase_round_trip_and_armor_with_pinned_Utf8()
    {
        var plaintext = Encoding.UTF8.GetBytes("Passphrase with NFC é and 한글\n");
        var passphrase = "café 비밀번호 8 words";
        using var input = new MemoryStream(plaintext);
        using var binary = new MemoryStream();
        AgeFile.Encrypt(input, binary, [key => AgeScrypt.Wrap(key, passphrase, 10)], cancellationToken: TestContext.Current.CancellationToken);
        var bytes = binary.ToArray();

        using var decrypt = new MemoryStream(bytes);
        using var output = new MemoryStream();
        Assert.Equal(AgeFailure.Ok, AgeFile.Decrypt(decrypt, output, [new AgeScryptIdentity(passphrase)], cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(plaintext, output.ToArray());

        var armored = AgeHeader.Armor(bytes);
        using var armoredInput = new MemoryStream(armored);
        using var fromArmor = new MemoryStream();
        Assert.Equal(AgeFailure.Ok, AgeFile.Decrypt(armoredInput, fromArmor, [new AgeScryptIdentity(passphrase)], cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(plaintext, fromArmor.ToArray());

        using var wrong = new MemoryStream(bytes);
        using var badOutput = new MemoryStream();
        Assert.Equal(AgeFailure.NoMatch, AgeFile.Decrypt(wrong, badOutput, [new AgeScryptIdentity("wrong")], cancellationToken: TestContext.Current.CancellationToken));
        Assert.Empty(badOutput.ToArray());
    }

    [Fact]
    public void X25519_and_hybrid_post_quantum_keys_round_trip_and_interoperate()
    {
        var plaintext = Encoding.UTF8.GetBytes("Recipient test payload, large enough for one chunk" + new string('x', 5000));
        var x = AgeX25519Identity.Generate();
        var pq = AgeHybridIdentity.Generate();

        using var input = new MemoryStream(plaintext);
        using var encrypted = new MemoryStream();
        AgeFile.Encrypt(input, encrypted, [key => x.Wrap(key, x.PublicKey)], cancellationToken: TestContext.Current.CancellationToken);
        using var read = new MemoryStream(encrypted.ToArray());
        using var output = new MemoryStream();
        Assert.Equal(AgeFailure.Ok, AgeFile.Decrypt(read, output, [x], cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(plaintext, output.ToArray());

        using var pqInput = new MemoryStream(plaintext);
        using var pqEncrypted = new MemoryStream();
        AgeFile.Encrypt(pqInput, pqEncrypted, [AgeFile.HybridRecipient(pq.PublicKey)], cancellationToken: TestContext.Current.CancellationToken);
        using var pqRead = new MemoryStream(pqEncrypted.ToArray());
        using var pqOutput = new MemoryStream();
        Assert.Equal(AgeFailure.Ok, AgeFile.Decrypt(pqRead, pqOutput, [pq], cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(plaintext, pqOutput.ToArray());
        var stanza = AgeHeader.TryParse(pqEncrypted.ToArray(), out var header, out _, out _, TestContext.Current.CancellationToken);
        Assert.True(stanza);
        Assert.Equal("mlkem768x25519", header!.Stanzas[0].Type);
        Assert.StartsWith("age1pq1", pq.RecipientKey, StringComparison.Ordinal);
        Assert.StartsWith("AGE-SECRET-KEY-PQ-1", pq.SecretKey, StringComparison.Ordinal);
    }
}
