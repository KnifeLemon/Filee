// Low-level primitives for the age v1 format (#2089): strict unpadded base64, Bech32 keys, HKDF-SHA-256 and
// ChaCha20-Poly1305. Cryptography comes from the pinned BouncyCastle.Cryptography package; nothing is hand-rolled.

using System.Buffers.Binary;
using System.Security.Cryptography;
using Org.BouncyCastle.Crypto.Engines;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;

namespace Filee.Engines.Age;

internal static class AgePrimitives
{
    /// <summary>Base64 without padding, canonical, as age uses for stanza bodies, arguments and MACs.</summary>
    public static string Base64(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=');

    /// <summary>Strictly decodes canonical unpadded base64, rejecting CR/LF, padding and non-zero trailing bits.</summary>
    public static bool TryBase64(string text, out byte[] bytes)
    {
        bytes = [];
        if (text.Length == 0)
        {
            bytes = [];
            return true;
        }
        if ((text.Length & 3) == 1 || text.Contains('\r') || text.Contains('\n'))
            return false;
        foreach (var c in text)
        {
            if (!((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c is '+' or '/'))
                return false;
        }
        var padded = text + new string('=', (4 - text.Length % 4) % 4);
        try
        {
            var decoded = Convert.FromBase64String(padded);
            if (Base64(decoded) != text)
                return false;
            bytes = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>HKDF-SHA-256 (RFC 5869) with an empty salt allowed, as age's header and payload keys specify.</summary>
    public static byte[] HkdfSha256(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt, string info, int length) =>
        HkdfSha256(ikm, salt, System.Text.Encoding.ASCII.GetBytes(info), length);

    public static byte[] HkdfSha256(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> info, int length) =>
        HkdfExpand(HkdfExtract(ikm, salt), info, length);

    /// <summary>HKDF-Extract (RFC 5869 Section 3.2) returning the PRK; HPKE's LabeledExtract needs this alone.</summary>
    public static byte[] HkdfExtract(ReadOnlySpan<byte> ikm, ReadOnlySpan<byte> salt)
    {
        var pseudoKey = new byte[32];
        HMACSHA256.HashData(salt.IsEmpty ? new byte[32] : salt, ikm, pseudoKey);
        return pseudoKey;
    }

    /// <summary>HKDF-Expand (RFC 5869 Section 3.3) from an already-extracted PRK, as HPKE's LabeledExpand needs.</summary>
    public static byte[] HkdfExpand(ReadOnlySpan<byte> prk, ReadOnlySpan<byte> info, int length)
    {
        var output = new byte[length];
        Span<byte> previous = stackalloc byte[32];
        Span<byte> next = stackalloc byte[32];
        var previousLength = 0;
        var offset = 0;
        for (byte counter = 1; offset < length; counter++)
        {
            var block = new byte[previousLength + info.Length + 1];
            previous[..previousLength].CopyTo(block);
            info.CopyTo(block.AsSpan(previousLength));
            block[^1] = counter;
            HMACSHA256.HashData(prk, block, next);
            var take = Math.Min(32, length - offset);
            next[..take].CopyTo(output.AsSpan(offset, take));
            next.CopyTo(previous);
            previousLength = 32;
            offset += take;
            if (counter == byte.MaxValue)
                throw new CryptographicException("HKDF output too long.");
        }
        return output;
    }

    /// <summary>ChaCha20-Poly1305 seal with a 128-bit tag and no AAD (age's fixed-nonce stanza wrapping).</summary>
    public static byte[] Seal(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plaintext)
    {
        var cipher = new Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305();
        cipher.Init(true, new AeadParameters(new KeyParameter(key.ToArray()), 128, nonce.ToArray()));
        var output = new byte[plaintext.Length + cipher.GetOutputSize(plaintext.Length)];
        var written = cipher.ProcessBytes(plaintext.ToArray(), 0, plaintext.Length, output, 0);
        written += cipher.DoFinal(output, written);
        return output[..written];
    }

    /// <summary>Opens a ChaCha20-Poly1305 ciphertext; false means the tag did not verify.</summary>
    public static bool TryOpen(ReadOnlySpan<byte> key, ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, out byte[] plaintext)
    {
        plaintext = [];
        if (ciphertext.Length < 16)
            return false;
        var cipher = new Org.BouncyCastle.Crypto.Modes.ChaCha20Poly1305();
        cipher.Init(false, new AeadParameters(new KeyParameter(key.ToArray()), 128, nonce.ToArray()));
        var input = ciphertext.ToArray();
        var output = new byte[cipher.GetOutputSize(input.Length)];
        try
        {
            var written = cipher.ProcessBytes(input, 0, input.Length, output, 0);
            written += cipher.DoFinal(output, written);
            plaintext = output[..written];
            return true;
        }
        catch (Org.BouncyCastle.Crypto.InvalidCipherTextException)
        {
            CryptographicOperations.ZeroMemory(output);
            return false;
        }
    }

    /// <summary>Bech32 (BIP-173) encode used by age for public and secret keys.</summary>
    public static string Bech32Encode(string hrp, ReadOnlySpan<byte> data)
    {
        const string Charset = "qpzry9x8gf2tvdw0s3jn54khce6mua7l";
        Span<int> values = stackalloc int[(data.Length * 8 + 4) / 5];
        var count = ConvertBits(data, 8, 5, pad: true, values);
        var lowerHrp = hrp.ToLowerInvariant();
        var checksum = Bech32Polymod(lowerHrp, values[..count]);
        var result = new System.Text.StringBuilder(hrp.Length + 1 + count + 6);
        result.Append(hrp).Append('1');
        for (var i = 0; i < count; i++)
            result.Append(Charset[values[i]]);
        for (var i = 0; i < 6; i++)
            result.Append(Charset[(checksum >> (5 * (5 - i))) & 31]);
        return result.ToString();
    }

    /// <summary>Strict Bech32 decode: lowercase or uppercase, never mixed, with a valid checksum and no padding.</summary>
    public static bool TryBech32Decode(string text, out string hrp, out byte[] data)
    {
        const string Charset = "qpzry9x8gf2tvdw0s3jn54khce6mua7l";
        hrp = "";
        data = [];
        if (text.Length < 8 || text.Length > 4096)
            return false;
        var lower = false;
        var upper = false;
        foreach (var c in text)
        {
            if (c is >= (char)33 and <= (char)126)
            {
                if (c >= 'a' && c <= 'z') lower = true;
                else if (c >= 'A' && c <= 'Z') upper = true;
            }
            else
                return false;
        }
        if (lower && upper)
            return false;
        text = text.ToLowerInvariant();
        var separator = text.LastIndexOf('1');
        if (separator < 1 || separator + 7 > text.Length)
            return false;
        hrp = text[..separator];
        var payload = text[(separator + 1)..];
        Span<int> values = stackalloc int[payload.Length];
        var check = 1;
        foreach (var b in Bech32HrpExpand(hrp))
            check = Bech32PolymodStep(check, b);
        for (var i = 0; i < payload.Length; i++)
        {
            var index = Charset.IndexOf(payload[i]);
            if (index < 0)
                return false;
            values[i] = index;
            check = Bech32PolymodStep(check, index);
        }
        if (check != 1)
            return false;
        var bytes = new byte[(values.Length - 6) * 5 / 8];
        if (!TryConvertBits(values[..(values.Length - 6)], 5, 8, pad: false, bytes, out var written))
            return false;
        data = bytes[..written];
        return true;
    }

    private static int ConvertBits(ReadOnlySpan<byte> input, int from, int to, bool pad, Span<int> output)
    {
        var accumulator = 0;
        var bits = 0;
        var written = 0;
        var max = (1 << to) - 1;
        foreach (var value in input)
        {
            if (value >> from != 0)
                throw new ArgumentException("Value out of range.", nameof(input));
            accumulator = (accumulator << from) | value;
            bits += from;
            while (bits >= to)
            {
                bits -= to;
                output[written++] = (accumulator >> bits) & max;
            }
        }
        if (pad && bits > 0)
            output[written++] = (accumulator << (to - bits)) & max;
        return written;
    }

    private static bool TryConvertBits(ReadOnlySpan<int> input, int from, int to, bool pad, Span<byte> output, out int written)
    {
        written = 0;
        var accumulator = 0;
        var bits = 0;
        var max = (1 << to) - 1;
        foreach (var value in input)
        {
            if (value < 0 || (value >> from) != 0)
                return false;
            accumulator = (accumulator << from) | value;
            bits += from;
            while (bits >= to)
            {
                bits -= to;
                output[written++] = (byte)((accumulator >> bits) & max);
            }
        }
        return bits < from && (accumulator & ((1 << bits) - 1)) == 0;
    }

    private static int[] Bech32HrpExpand(string hrp)
    {
        var result = new int[hrp.Length * 2 + 1];
        for (var i = 0; i < hrp.Length; i++)
        {
            result[i] = hrp[i] >> 5;
            result[hrp.Length + 1 + i] = hrp[i] & 31;
        }
        result[hrp.Length] = 0;
        return result;
    }

    private static int Bech32PolymodStep(int check, int value)
    {
        var top = check >> 25;
        return ((check & 0x1ffffff) << 5) ^ value
            ^ (0x3b6a57b2 & -((top >> 0) & 1))
            ^ (0x26508e6d & -((top >> 1) & 1))
            ^ (0x1ea119fa & -((top >> 2) & 1))
            ^ (0x3d4233dd & -((top >> 3) & 1))
            ^ (0x2a1462b3 & -((top >> 4) & 1));
    }

    private static int Bech32Polymod(string hrp, ReadOnlySpan<int> data)
    {
        var check = 1;
        foreach (var b in Bech32HrpExpand(hrp))
            check = Bech32PolymodStep(check, b);
        foreach (var d in data)
            check = Bech32PolymodStep(check, d);
        for (var i = 0; i < 6; i++)
            check = Bech32PolymodStep(check, 0);
        return check ^ 1;
    }

    /// <summary>X-Wing / X25519 combiner input's big-endian 64-bit counter for STREAM nonces.</summary>
    public static void WriteCounter(Span<byte> nonce, long counter) =>
        BinaryPrimitives.WriteUInt64BigEndian(nonce[3..11], (ulong)counter);
}
