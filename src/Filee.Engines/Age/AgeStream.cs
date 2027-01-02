// The age v1 STREAM payload: 64 KiB chunks with ChaCha20-Poly1305 and a 12-byte counter nonce whose final bit
// marks the end of the message (age-encryption.org/v1#payload).

using System.Security.Cryptography;

namespace Filee.Engines.Age;

internal static class AgeStream
{
    public const int ChunkSize = 64 * 1024;
    public const int TagSize = 16;
    public const int NonceSize = 16;
    private const int EncryptedChunkSize = ChunkSize + TagSize;

    public static byte[] PayloadKey(ReadOnlySpan<byte> fileKey, ReadOnlySpan<byte> nonce) =>
        AgePrimitives.HkdfSha256(fileKey, nonce, "payload"u8, 32);

    /// <summary>Writes the 16-byte random nonce followed by the encrypted chunks of <paramref name="source"/>.</summary>
    public static void Encrypt(Stream source, Stream destination, ReadOnlySpan<byte> fileKey,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        destination.Write(nonce);
        var key = PayloadKey(fileKey, nonce);
        try
        {
            var buffer = new byte[ChunkSize + 1];
            var chunkNonce = new byte[12];
            var counter = 0L;
            var held = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = ReadUpTo(source, buffer.AsSpan(held));
                var total = held + read;
                var last = total <= ChunkSize;
                AgePrimitives.WriteCounter(chunkNonce, counter);
                chunkNonce[11] = last ? (byte)1 : (byte)0;
                var ciphertext = AgePrimitives.Seal(key, chunkNonce, buffer.AsSpan(0, last ? total : ChunkSize));
                destination.Write(ciphertext);
                counter++;
                if (last)
                    break;
                // The extra byte starts the next chunk.
                buffer[0] = buffer[ChunkSize];
                held = 1;
            }
            progress?.Report(1);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Decrypts all chunks into <paramref name="destination"/>. Returns false on an authentication or framing
    /// failure; everything decrypted before the failure stays in <paramref name="destination"/> so callers can check
    /// the partial plaintext hash as the CCTV vectors require.
    /// </summary>
    public static bool Decrypt(Stream source, Stream destination, ReadOnlySpan<byte> fileKey,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var nonce = new byte[NonceSize];
        if (ReadExact(source, nonce) != nonce.Length)
            return false;
        var key = PayloadKey(fileKey, nonce);
        var buffer = new byte[EncryptedChunkSize];
        var chunkNonce = new byte[12];
        try
        {
            for (var counter = 0L; ; counter++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = ReadUpTo(source, buffer);
                var last = read < EncryptedChunkSize;
                if (read == 0 || (!last && read != EncryptedChunkSize))
                    return false;
                if (last && read == TagSize && counter != 0)
                    return false; // empty non-initial chunk
                AgePrimitives.WriteCounter(chunkNonce, counter);
                chunkNonce[11] = last ? (byte)1 : (byte)0;
                var opened = AgePrimitives.TryOpen(key, chunkNonce, buffer.AsSpan(0, read), out var plaintext);
                if (!opened && !last)
                {
                    // A full-length final chunk is not short, so retry with the final-bit set.
                    chunkNonce[11] = 1;
                    opened = AgePrimitives.TryOpen(key, chunkNonce, buffer.AsSpan(0, read), out plaintext);
                    last = opened;
                }
                if (!opened)
                    return false;
                destination.Write(plaintext);
                if (last)
                    return source.ReadByte() == -1;
                progress?.Report(0.5);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>Decrypts just the first chunk, used to identify the plaintext format without writing it out.</summary>
    public static bool TryDecryptFirstChunk(Stream source, ReadOnlySpan<byte> fileKey, out byte[] plaintext)
    {
        plaintext = [];
        var nonce = new byte[NonceSize];
        if (ReadUpTo(source, nonce) != nonce.Length)
            return false;
        var key = PayloadKey(fileKey, nonce);
        try
        {
            var buffer = new byte[EncryptedChunkSize];
            var read = ReadUpTo(source, buffer);
            if (read == 0)
                return false;
            var chunkNonce = new byte[12];
            chunkNonce[11] = read < EncryptedChunkSize ? (byte)1 : (byte)0;
            var opened = AgePrimitives.TryOpen(key, chunkNonce, buffer.AsSpan(0, read), out plaintext);
            if (!opened && read == EncryptedChunkSize)
            {
                chunkNonce[11] = 1;
                opened = AgePrimitives.TryOpen(key, chunkNonce, buffer, out plaintext);
            }
            return opened;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static int ReadUpTo(Stream stream, byte[] buffer) => ReadUpTo(stream, buffer.AsSpan());

    private static int ReadUpTo(Stream stream, Span<byte> buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer[total..]);
            if (read == 0)
                break;
            total += read;
        }
        return total;
    }

    private static int ReadExact(Stream stream, byte[] buffer) => ReadUpTo(stream, buffer);
}
