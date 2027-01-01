// age encrypted files (#2089): encrypt any readable file to ".age" with a passphrase (scrypt, work factor 18), and
// decrypt ".age" back to the original file. The file key is 128-bit random, the payload ChaCha20-Poly1305 in 64 KiB
// chunks, and both are written and read by Filee's own age v1 implementation (BouncyCastle for scrypt only).

using System.Security.Cryptography;
using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Engines.Infrastructure;
using Filee.Engines.Signed;

namespace Filee.Engines.Age;

/// <summary>Encrypts files to age and opens age envelopes back into their original format.</summary>
public sealed class AgeConverter : IConverter, IPassphraseEnvelopeOpener
{
    public string Id => "age";
    public string DisplayName => "age (post-quantum encryption)";
    public int MaxParallelism => 0;

    /// <summary>Any readable file can be encrypted; any age file can be opened to any format that fits its content.</summary>
    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        .. FormatRegistry.Known.Where(f => f.Readable && f.Id != "age")
            .Select(f => new ConversionEdge(f.Id, "age", DirectOnly: true)),
        .. FormatRegistry.Known.Where(f => f.Readable && f.Id != "age")
            .Select(f => new ConversionEdge("age", f.Id, DirectOnly: true)),
    ];

    public EngineStatus GetStatus() =>
        EngineStatus.Available("age v1 · scrypt · X25519 · MLKEM768-X25519",
            $"{EngineVersions.BuiltIn} · BouncyCastle.Cryptography 2.7.0");

    public bool Opens(string format) => format == "age";

    public string InnerFormat(string path, string format) =>
        throw new ArchivePasswordException("", wrongPassword: false);

    public string InnerFormat(string path, string format, ArchivePassword? passphrase)
    {
        if (passphrase is null || passphrase.Value.Length == 0)
            throw new ArchivePasswordException("", wrongPassword: false);
        using var input = File.OpenRead(path);
        if (!TryOpenWithPassphrase(input, passphrase.Value, out var key, out var failure))
            throw MapFailure(failure);
        try
        {
            if (!AgeStream.TryDecryptFirstChunk(input, key, out var head))
                throw new ConversionRefusedException("error.age_damaged");
            var inner = InnerName(path);
            var byName = FormatRegistry.Detect(inner);
            if (byName is not null && byName.Id != "age")
                return byName.Id;
            return P7mConverter.Sniff(head)
                ?? throw new ConversionRefusedException("error.age_unknown_content");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var passphrase = step.ArchivePassword?.Value;
        if (string.IsNullOrEmpty(passphrase))
            throw new ArchivePasswordException("", wrongPassword: false);
        return await Task.Run(() =>
        {
            string? staging = null;
            try
            {
                if (step.From == "age")
                {
                    if (step.To == "age")
                        throw new ConversionRefusedException("error.age_damaged");
                    var output = step.Output.Allocate(ExtensionFor(step));
                    if (output is null)
                        return Array.Empty<string>();
                    staging = TemporaryBeside(output);
                    DecryptFile(step.InputPath, staging, passphrase, progress, cancellationToken);
                    // The allocator only hands out an existing path when "Overwrite" was chosen.
                    File.Move(staging, output, overwrite: true);
                    staging = null;
                    progress?.Report(1);
                    return [output];
                }
                // Encrypt: keep the whole original name ("report.pdf.age", not "report.age").
                var source = step.OriginalSourcePath ?? step.InputPath;
                var suffix = "." + FormatRegistry.ExtensionOf(source);
                if (suffix == ".")
                    suffix = null;
                var encrypted = step.Output.Allocate("age", suffix);
                if (encrypted is null)
                    return Array.Empty<string>();
                staging = TemporaryBeside(encrypted);
                EncryptFile(step.InputPath, staging, passphrase, progress, cancellationToken);
                File.Move(staging, encrypted, overwrite: true);
                staging = null;
                progress?.Report(1);
                return [encrypted];
            }
            finally
            {
                if (staging is not null)
                    TryDelete(staging);
            }
        }, cancellationToken);
    }

    private static void EncryptFile(string inputPath, string outputPath, string passphrase,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var input = File.OpenRead(inputPath);
        using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        AgeFile.Encrypt(input, output, [key => AgeScrypt.Wrap(key, passphrase)], progress, cancellationToken);
        output.Flush(flushToDisk: true);
    }

    private static void DecryptFile(string inputPath, string outputPath, string passphrase,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var input = File.OpenRead(inputPath);
        using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var start = input.Position;
        var failure = AgeFile.Decrypt(input, output, [new AgeScryptIdentity(passphrase)], progress, cancellationToken);
        if (failure == AgeFailure.NoMatch && Normalize(passphrase) is { } nfc)
        {
            output.SetLength(0);
            input.Position = start;
            failure = AgeFile.Decrypt(input, output, [new AgeScryptIdentity(nfc)], progress, cancellationToken);
        }
        if (failure != AgeFailure.Ok)
            throw MapFailure(failure);
        output.Flush(flushToDisk: true);
    }

    /// <summary>Typed passphrases are used verbatim (as age itself does); one NFC retry covers text pasted from a macOS file name.</summary>
    private static string? Normalize(string passphrase)
    {
        try
        {
            var nfc = passphrase.Normalize(NormalizationForm.FormC);
            return nfc == passphrase ? null : nfc;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static bool TryOpenWithPassphrase(Stream input, string passphrase, out byte[] key, out AgeFailure failure)
    {
        var start = input.Position;
        if (AgeFile.TryOpenHeader(input, [new AgeScryptIdentity(passphrase)], out key, out failure))
            return true;
        if (failure == AgeFailure.NoMatch && Normalize(passphrase) is { } nfc)
        {
            input.Position = start;
            return AgeFile.TryOpenHeader(input, [new AgeScryptIdentity(nfc)], out key, out failure);
        }
        return false;
    }

    private static Exception MapFailure(AgeFailure failure) => failure switch
    {
        AgeFailure.NoMatch => new ArchivePasswordException("", wrongPassword: true),
        AgeFailure.HeaderFailure or AgeFailure.ArmorFailure or AgeFailure.HmacFailure or AgeFailure.PayloadFailure =>
            new ConversionRefusedException("error.age_damaged"),
        _ => new ConversionRefusedException("error.age_damaged"),
    };

    /// <summary>The inner file's own extension spelling when it names the target format, else the format's own.</summary>
    private static string ExtensionFor(ConversionStep step)
    {
        var inner = InnerName(step.OriginalSourcePath ?? step.InputPath);
        var extension = FormatRegistry.ExtensionOf(inner);
        return FormatRegistry.FindByExtension(extension)?.Id == step.To
            ? extension
            : FormatRegistry.Get(step.To).PrimaryExtension;
    }

    /// <summary>Strips every ".age" from the end of the name, as P7mConverter does for ".p7m".</summary>
    internal static string InnerName(string path)
    {
        var name = Path.GetFileName(path);
        while (name.Length > 4 && name.EndsWith(".age", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        return name;
    }

    private static string TemporaryBeside(string output) =>
        output + $".filee-{Guid.NewGuid().ToString("N")[..8]}.tmp";

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
    }
}
