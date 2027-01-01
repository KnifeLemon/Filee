// High-level age v1 file reader and writer (#2089). Streams the payload so large files never sit in memory.

using System.Security.Cryptography;
using System.Text;

namespace Filee.Engines.Age;

internal static class AgeFile
{
    private static readonly byte[] ZeroNonce = new byte[12];

    /// <summary>Writes a complete binary age file encrypted to one or more recipients (or one passphrase).</summary>
    public static void Encrypt(Stream input, Stream output, IReadOnlyList<Func<ReadOnlySpan<byte>, AgeStanza>> wrap,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        if (wrap.Count == 0)
            throw new ArgumentException("At least one recipient is needed.", nameof(wrap));
        var fileKey = RandomNumberGenerator.GetBytes(16);
        try
        {
            var stanzas = new List<AgeStanza>(wrap.Count);
            foreach (var recipient in wrap)
                stanzas.Add(recipient(fileKey));
            var (header, _) = AgeHeader.Write(stanzas, fileKey);
            output.Write(header);
            AgeStream.Encrypt(input, output, fileKey, progress, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fileKey);
        }
    }

    /// <summary>
    /// Decrypts an age file (binary or ASCII armored) into <paramref name="destination"/>, returning how it ended.
    /// Partial plaintext before a payload failure stays in <paramref name="destination"/>.
    /// </summary>
    public static AgeFailure Decrypt(Stream input, Stream destination, IReadOnlyList<AgeIdentity> identities,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default, bool? armored = null)
    {
        var head = new byte[AgeHeader.MaxHeaderBytes];
        var headLength = ReadUpTo(input, head);
        if (armored == true || (armored is null && LooksArmored(head.AsSpan(0, headLength))))
        {
            using var armoredStream = new MemoryStream();
            armoredStream.Write(head, 0, headLength);
            input.CopyTo(armoredStream);
            if (!AgeHeader.TryDearmor(armoredStream.GetBuffer().AsSpan(0, (int)armoredStream.Length), out var binary))
                return AgeFailure.ArmorFailure;
            using var decoded = new MemoryStream(binary, writable: false);
            return DecryptBinary(decoded, destination, identities, progress, cancellationToken);
        }
        input.Position = headLength;
        return DecryptBinary(input, destination, identities, progress, cancellationToken, head, headLength);
    }

    /// <summary>
    /// Opens and authenticates an age file (binary or armored) and decrypts just its first plaintext chunk, which is
    /// enough to identify the file inside without writing it out.
    /// </summary>
    public static bool TryOpenAndProbe(Stream input, IReadOnlyList<AgeIdentity> identities,
        out byte[] fileKey, out byte[] firstChunk, out AgeFailure failure)
    {
        fileKey = [];
        firstChunk = [];
        var head = new byte[AgeHeader.MaxHeaderBytes];
        var headLength = ReadUpTo(input, head);
        if (LooksArmored(head.AsSpan(0, headLength)))
        {
            using var armoredStream = new MemoryStream();
            armoredStream.Write(head, 0, headLength);
            input.CopyTo(armoredStream);
            if (!AgeHeader.TryDearmor(armoredStream.GetBuffer().AsSpan(0, (int)armoredStream.Length), out var binary))
            {
                failure = AgeFailure.ArmorFailure;
                return false;
            }
            using var decoded = new MemoryStream(binary, writable: false);
            return TryOpenAndProbe(decoded, identities, out fileKey, out firstChunk, out failure);
        }
        // Replay the buffered header into a seekable stream so armor and binary share one path.
        using var replay = new MemoryStream(head, 0, headLength, writable: false);
        if (!TryOpenHeader(replay, identities, out fileKey, out failure))
            return false;
        if (!AgeStream.TryDecryptFirstChunk(replay, fileKey, out firstChunk))
        {
            failure = AgeFailure.PayloadFailure;
            return false;
        }
        return true;
    }

    /// <summary>Opens and authenticates the header of a binary age file, leaving <paramref name="input"/> at the payload.</summary>
    public static bool TryOpenHeader(Stream input, IReadOnlyList<AgeIdentity> identities, out byte[] fileKey, out AgeFailure failure)
    {
        fileKey = [];
        var head = new byte[AgeHeader.MaxHeaderBytes];
        var read = ReadUpTo(input, head);
        if (!AgeHeader.TryParse(head.AsSpan(0, read), out var header, out var consumed, out failure))
            return false;
        foreach (var identity in identities)
        {
            if (!identity.TryUnwrap(header!.Stanzas, out fileKey, out failure))
            {
                if (failure != AgeFailure.NoMatch)
                    return false;
                continue;
            }
            if (!header.VerifyMac(fileKey))
            {
                CryptographicOperations.ZeroMemory(fileKey);
                fileKey = [];
                failure = AgeFailure.HmacFailure;
                return false;
            }
            input.Position = consumed;
            failure = AgeFailure.Ok;
            return true;
        }
        if (failure == AgeFailure.Ok)
            failure = AgeFailure.NoMatch;
        return false;
    }

    private static AgeFailure DecryptBinary(Stream input, Stream destination, IReadOnlyList<AgeIdentity> identities,
        IProgress<double>? progress, CancellationToken cancellationToken, byte[]? head = null, int headLength = 0)
    {
        var buffer = head ?? new byte[AgeHeader.MaxHeaderBytes];
        var read = headLength > 0 ? headLength : ReadUpTo(input, buffer);
        if (!AgeHeader.TryParse(buffer.AsSpan(0, read), out var header, out var consumed, out var failure))
            return failure;
        foreach (var identity in identities)
        {
            if (!identity.TryUnwrap(header!.Stanzas, out var key, out failure))
            {
                if (failure != AgeFailure.NoMatch)
                    return failure;
                continue;
            }
            if (!header.VerifyMac(key))
            {
                CryptographicOperations.ZeroMemory(key);
                return AgeFailure.HmacFailure;
            }
            input.Position = consumed;
            // The 16-byte nonce belongs to the header boundary: a truncated nonce is a header failure.
            if (input.Length - input.Position < AgeStream.NonceSize)
                return AgeFailure.HeaderFailure;
            var ok = AgeStream.Decrypt(input, destination, key, progress, cancellationToken);
            CryptographicOperations.ZeroMemory(key);
            return ok ? AgeFailure.Ok : AgeFailure.PayloadFailure;
        }
        return failure == AgeFailure.Ok ? AgeFailure.NoMatch : failure;
    }

    private static bool LooksArmored(ReadOnlySpan<byte> head)
    {
        var text = Encoding.ASCII.GetString(head);
        return text.Contains(AgeHeader.ArmorBegin, StringComparison.Ordinal);
    }

    private static int ReadUpTo(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer, total, buffer.Length - total);
            if (read == 0)
                break;
            total += read;
        }
        return total;
    }

    /// <summary>The passphrase-only recipient used by Filee's own encryption.</summary>
    public static Func<ReadOnlySpan<byte>, AgeStanza> ScryptRecipient(string passphrase) =>
        key => AgeScrypt.Wrap(key, passphrase);

    /// <summary>Post-quantum X-Wing recipient (used by the CCTV vectors and key tests).</summary>
    public static Func<ReadOnlySpan<byte>, AgeStanza> HybridRecipient(byte[] publicKey) =>
        key => AgeHybridIdentity.Wrap(key, publicKey);
}
