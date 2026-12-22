// The AES coder of 7z archives (method 06F10701): AES-256 in CBC mode, the key made from the password by one SHA-256 over
// 2^n rounds of salt, password (UTF-16LE) and the round number as a 64-bit number.
//
// Coder properties: first byte n in the low 6 bits (19 as 7-Zip writes it; 63: the key is salt and password themselves,
// cut or filled with zeros to 32 bytes), bit 7 and bit 6 one byte each of salt and IV; if either is set, a second byte
// adds to the salt size (high 4 bits) and the IV size (low 4 bits); then the salt and the IV, zeros standing in for the
// rest of its 16 bytes. The coder's unpacked size leaves out the zeros that fill the last block.

using System.Security.Cryptography;
using System.Text;

namespace Filee.Engines.Archives;

/// <summary>Opens the AES coder of a 7z folder.</summary>
internal static class SevenZipAes
{
    private const int KeyIsPassword = 63;

    /// <summary>Checks the coder's properties, its key derivation cost included, without making the key.</summary>
    public static void Check(SevenZipCoder coder, string name) => Parse(coder.Properties, name);

    /// <summary>The decrypted data of <paramref name="input"/>.</summary>
    public static Stream Open(SevenZipCoder coder, Stream input, ArchiveLock locked)
    {
        var (power, salt, iv) = Parse(coder.Properties, locked.ArchiveName);
        var seed = (byte[])[.. salt, .. Encoding.Unicode.GetBytes(locked.Password)];
        var key = power == KeyIsPassword
            ? [.. seed.Concat(new byte[32]).Take(32)]
            : locked.Key($"7z {power} {Convert.ToHexString(salt)}", 1L << power,
                () => locked.HashRounds(HashAlgorithmName.SHA256, seed, power, sizeof(long)));
        return new CbcReadStream(input, key, iv, locked.ArchiveName);
    }

    private static (int Power, byte[] Salt, byte[] Iv) Parse(byte[] properties, string name)
    {
        if (properties.Length == 0)
            throw ArchiveSafety.Damaged(name, "the AES properties are missing");
        var power = properties[0] & 0x3F;
        if (power is > ArchiveLock.MaxRoundsPower and not KeyIsPassword)
            throw ArchiveSafety.Oversized(name, $"making its key from the password would take 2^{power} rounds");
        var iv = new byte[16];
        if ((properties[0] & 0xC0) == 0)
            return (power, [], iv);
        var sizes = properties.Length > 1 ? properties[1] : 0;
        var saltSize = (properties[0] >> 7) + (sizes >> 4);
        var ivSize = (properties[0] >> 6 & 1) + (sizes & 0x0F);
        if (properties.Length < 2 + saltSize + ivSize)
            throw ArchiveSafety.Damaged(name, "the AES properties are cut short");
        properties.AsSpan(2 + saltSize, ivSize).CopyTo(iv);
        return (power, properties[2..(2 + saltSize)], iv);
    }
}
