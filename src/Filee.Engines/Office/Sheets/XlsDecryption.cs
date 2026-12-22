// Takes the encryption off the records of an .xls file that Excel opens without asking for a password: such files are
// encrypted with a password every Excel knows ("VelvetSweatshop"), which it uses for workbooks whose structure or
// windows are protected. Any other password is refused, as Filee doesn't ask for one.
//
// The FILEPASS record says how ([MS-XLS] 2.4.117), the three ways are described in [MS-OFFCRYPTO]: XOR obfuscation
// (2.3.7, all there is before Excel 97), RC4 with a 40-bit key made by MD5 (2.3.6) and RC4 with a key of 40 to 128 bits
// made by SHA-1 (2.3.5, "CryptoAPI"). Each check the password against a verifier before anything is decrypted.
// Record identifiers and lengths stay readable, and so do a few records and BOUNDSHEET's offset ([MS-XLS] 2.2.10).

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Filee.Engines.Office.Sheets;

/// <summary>Decrypts the records of one workbook.</summary>
internal abstract class XlsDecryption
{
    internal const string DefaultPassword = "VelvetSweatshop";

    /// <summary>RC4 starts anew, with the next block's key, every so many bytes of the stream.</summary>
    private const int BlockSize = 1024;

    /// <summary>
    /// What decrypts the stream whose FILEPASS record holds <paramref name="data"/>; null when it needs a password of its own.
    /// </summary>
    /// <exception cref="InvalidDataException">An encryption that isn't known, or a damaged record.</exception>
    public static XlsDecryption? For(ReadOnlySpan<byte> data, int version)
    {
        if (version < 8)
            return data.Length >= 4 ? Xor.Open(data) : throw Unknown();
        if (data.Length < 6)
            throw Unknown();
        if (U16(data, 0) == 0)
            return Xor.Open(data[2..]);
        if (U16(data, 0) != 1)
            throw Unknown();
        return U16(data, 2) == 1 ? OpenRc4(data[6..]) : OpenCryptoApi(data[2..]);
    }

    /// <summary>Decrypts a record's data into the same place of <paramref name="target"/>, which starts as a copy of <paramref name="source"/>.</summary>
    public void Decrypt(byte[] source, byte[] target, int id, int start, int length)
    {
        switch (id)
        {
            // BOF, FILEPASS, INTERFACEHDR, and the records of shared workbooks that are read before the password is known.
            case 0x0009 or 0x0209 or 0x0409 or 0x0809 or 0x002F or 0x00E1 or 0x0138 or 0x0194 or 0x0195 or 0x0196:
                return;
            case 0x0085: // BOUNDSHEET: the sheet's offset stays readable
                Apply(source, target, start, length, Math.Min(4, length));
                return;
            default:
                Apply(source, target, start, length, 0);
                return;
        }
    }

    /// <summary>Decrypts the data of the record at <paramref name="start"/> but its first <paramref name="skip"/> bytes.</summary>
    protected abstract void Apply(byte[] source, byte[] target, int start, int length, int skip);

    private static int U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
    private static int I32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data[at..]);

    private static InvalidDataException Unknown() => new("The Excel 97–2003 workbook could not be read: it is encrypted in a way that isn't known.");

    // ───────────────────────── XOR obfuscation ─────────────────────────

    private sealed class Xor(byte[] pad) : XlsDecryption
    {
        /// <summary>What fills the 16 bytes up after the password.</summary>
        private static ReadOnlySpan<byte> Fill => [0xBB, 0xFF, 0xFF, 0xBA, 0xFF, 0xFF, 0xB9, 0x80, 0x00, 0xBE, 0x0F, 0x00, 0xBF, 0x0F, 0x00];

        public static Xor? Open(ReadOnlySpan<byte> data)
        {
            // The record holds the key too, but the verifier alone says whether it is the password.
            if (U16(data, 2) != Verifier(DefaultPassword))
                return null;
            var key = Key(DefaultPassword);
            var pad = new byte[16];
            for (var i = 0; i < pad.Length; i++)
            {
                var b = i < DefaultPassword.Length ? (byte)DefaultPassword[i] : Fill[i - DefaultPassword.Length];
                pad[i] = byte.RotateRight((byte)(b ^ (i % 2 == 0 ? key : key >> 8)), 1);
            }
            return new Xor(pad);
        }

        protected override void Apply(byte[] source, byte[] target, int start, int length, int skip)
        {
            // The place in the pad depends on where the record's data ends.
            for (var i = skip; i < length; i++)
                target[start + i] = byte.RotateRight((byte)(source[start + i] ^ pad[(start + length + i) % 16]), 5);
        }

        /// <summary>The 16-bit verifier of a password: a rotating sum of its characters, the last one first, and its length.</summary>
        private static int Verifier(string password)
        {
            var verifier = 0;
            for (var i = password.Length; i >= 0; i--)
                verifier = ((verifier >> 14 & 1) | (verifier << 1 & 0x7FFF)) ^ (i == 0 ? password.Length : password[i - 1]);
            return verifier ^ 0xCE4B;
        }

        /// <summary>
        /// The 16-bit key. [MS-OFFCRYPTO] gives it as tables (a start for each length, a term for each bit of each character);
        /// both are the steps of one shift register, run from 0x8000 for the terms and from 0xFFFF for the start.
        /// </summary>
        private static int Key(string password)
        {
            int key = 0, term = 0x8000, start = 0xFFFF;
            for (var i = password.Length - 1; i >= 0; i--)
            {
                for (var bit = 0; bit < 8; bit++)
                {
                    term = Step(term);
                    start = Step(start);
                    if ((password[i] & 0x7F & 1 << bit) != 0)
                        key ^= term;
                }
            }
            return key ^ start;

            static int Step(int value)
            {
                value = (value << 1 & 0xFFFF) | value >> 15;
                return (value & 1) != 0 ? value ^ 0x1020 : value;
            }
        }
    }

    // ───────────────────────── RC4 ─────────────────────────

    /// <param name="data">Salt, encrypted verifier and the verifier's encrypted MD5 hash, 16 bytes each.</param>
    private static Rc4Blocks? OpenRc4(ReadOnlySpan<byte> data)
    {
        if (data.Length < 48)
            throw Unknown();
        // The password's hash is cut to 40 bits, salted 16 times over and cut again; each block adds its number.
        var password = MD5.HashData(Encoding.Unicode.GetBytes(DefaultPassword));
        var salted = new byte[16 * 21];
        for (var i = 0; i < 16; i++)
        {
            password.AsSpan(0, 5).CopyTo(salted.AsSpan(i * 21));
            data[..16].CopyTo(salted.AsSpan(i * 21 + 5));
        }
        var blocks = new Rc4Blocks(MD5.HashData(salted)[..5], MD5.HashData, 16, 16);
        return blocks.Verify(data.Slice(16, 16), data.Slice(32, 16)) ? blocks : null;
    }

    /// <param name="data">The version, flags, EncryptionHeader (with its size before it) and EncryptionVerifier.</param>
    private static Rc4Blocks? OpenCryptoApi(ReadOnlySpan<byte> data)
    {
        const int Rc4 = 0x6801, Sha1 = 0x8004;
        if (data.Length < 12 + 32 || U16(data, 0) is < 2 or > 4 || U16(data, 2) != 2)
            throw Unknown();
        var headerSize = I32(data, 8);
        if (headerSize < 32 || headerSize > data.Length - 12 - (4 + 16 + 16 + 4 + 20))
            throw Unknown();
        var header = data.Slice(12, headerSize);
        var verifier = data[(12 + headerSize)..];
        // Zeros mean the usual choices; a key of 0 bits is one of 40.
        var bits = I32(header, 16) is not 0 and var stated ? stated : 40;
        if (I32(header, 8) is not (0 or Rc4) || I32(header, 12) is not (0 or Sha1) || bits is < 40 or > 128 || bits % 8 != 0 || I32(verifier, 0) != 16)
            throw Unknown();
        var password = SHA1.HashData([.. verifier.Slice(4, 16), .. Encoding.Unicode.GetBytes(DefaultPassword)]);
        // A 40-bit key is used with zeros after it, as a key of 128 bits.
        var blocks = new Rc4Blocks(password, SHA1.HashData, bits / 8, bits == 40 ? 16 : bits / 8);
        return blocks.Verify(verifier.Slice(20, 16), verifier.Slice(40, 20)) ? blocks : null;
    }

    /// <summary>The key stream of a workbook: one RC4 key for each block of the stream, made of a secret and the block's number.</summary>
    private sealed class Rc4Blocks(byte[] secret, Func<byte[], byte[]> hash, int keyBytes, int keyLength) : XlsDecryption
    {
        private readonly byte[] _keys = new byte[BlockSize];
        private int _block = -1;

        /// <summary>Whether the verifier, decrypted, has the hash that is encrypted after it.</summary>
        public bool Verify(ReadOnlySpan<byte> verifier, ReadOnlySpan<byte> verifierHash)
        {
            Load(0);
            var both = new byte[verifier.Length + verifierHash.Length];
            verifier.CopyTo(both);
            verifierHash.CopyTo(both.AsSpan(verifier.Length));
            for (var i = 0; i < both.Length; i++)
                both[i] ^= _keys[i];
            return hash(both[..verifier.Length]).AsSpan().SequenceEqual(both.AsSpan(verifier.Length));
        }

        protected override void Apply(byte[] source, byte[] target, int start, int length, int skip)
        {
            for (var at = start + skip; at < start + length; at++)
            {
                if (at / BlockSize != _block)
                    Load(at / BlockSize);
                target[at] = (byte)(source[at] ^ _keys[at % BlockSize]);
            }
        }

        private void Load(int block)
        {
            _block = block;
            var key = new byte[keyLength];
            hash([.. secret, .. BitConverter.GetBytes(block)]).AsSpan(0, keyBytes).CopyTo(key);

            Span<byte> state = stackalloc byte[256];
            for (var i = 0; i < state.Length; i++)
                state[i] = (byte)i;
            for (int i = 0, j = 0; i < state.Length; i++)
            {
                j = (j + state[i] + key[i % key.Length]) & 0xFF;
                (state[i], state[j]) = (state[j], state[i]);
            }
            for (int n = 0, i = 0, j = 0; n < _keys.Length; n++)
            {
                i = (i + 1) & 0xFF;
                j = (j + state[i]) & 0xFF;
                (state[i], state[j]) = (state[j], state[i]);
                _keys[n] = state[(state[i] + state[j]) & 0xFF];
            }
        }
    }
}
