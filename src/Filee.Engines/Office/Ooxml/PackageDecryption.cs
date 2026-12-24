// Office Open XML files that are encrypted are compound files: the package in an "EncryptedPackage" stream, how it is
// encrypted in "EncryptionInfo" ([MS-OFFCRYPTO] 2.3.4). Excel encrypts workbooks whose structure is protected with a
// password it always tries first ("VelvetSweatshop") and opens them without asking; such a package is decrypted here,
// any other password is refused.
//
// Standard encryption (Office 2007: AES in ECB mode, a key made by 50,000 rounds of SHA-1) and agile encryption (Office
// 2010 on: AES in CBC mode over 4,096-byte segments, a random key kept encrypted with the password's). The ciphers and
// hashes are .NET's.

using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Filee.Engines.Documents;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Office.Ooxml;

internal static class PackageDecryption
{
    private const string DefaultPassword = "VelvetSweatshop";
    private const int SegmentSize = 4096;

    /// <summary>Office uses 100,000 rounds; a file that asks for many more would only keep Filee busy.</summary>
    private const int MaxRounds = 1_000_000;

    private static readonly XNamespace E = "http://schemas.microsoft.com/office/2006/encryption";
    private static readonly XNamespace P = "http://schemas.microsoft.com/office/2006/keyEncryptor/password";

    /// <summary>
    /// The package inside the compound file at <paramref name="path"/>, decrypted; null when the file holds no encrypted package.
    /// </summary>
    /// <param name="passwordNeeded">Makes the refusal of a package with a password of its own.</param>
    /// <exception cref="InvalidDataException">The encryption is damaged or not one Office uses.</exception>
    public static byte[]? Decrypt(string path, Func<Exception> passwordNeeded, CancellationToken cancellationToken = default)
    {
        byte[] info, package;
        try
        {
            using var file = CompoundFile.Open(path, DocumentLimits.Default with { MaxPartBytes = DocumentLimits.Default.MaxPackageBytes });
            if (!file.Exists("EncryptedPackage"))
                return null;
            info = file.Read("EncryptionInfo") ?? throw Unknown();
            package = file.Read("EncryptedPackage") ?? throw Unknown();
        }
        catch (InvalidDataException) when (!Contains(path, "EncryptedPackage"))
        {
            return null; // damaged, and no encrypted package: the workbook's own reader says what is wrong
        }
        if (info.Length < 8 || package.Length < 8)
            throw Unknown();
        var size = BinaryPrimitives.ReadInt64LittleEndian(package);
        var data = package.AsMemory(8);
        // Whole AES blocks; the size says where the package ends in the last one.
        if (size < 0 || size > data.Length)
            throw Unknown();
        var (major, minor) = (BinaryPrimitives.ReadUInt16LittleEndian(info), BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(2)));
        var plain = (major, minor) switch
        {
            (4, 4) => Agile(info[8..], data, cancellationToken),
            (2 or 3 or 4, 2) => Standard(info, data, cancellationToken),
            _ => throw Unknown(),
        };
        return plain is null ? throw passwordNeeded() : plain[..(int)size];
    }

    /// <summary>Whether a directory entry's name is somewhere in the file (UTF-16), for files whose directory can't be read.</summary>
    private static bool Contains(string path, string name) => File.ReadAllBytes(path).AsSpan().IndexOf(Encoding.Unicode.GetBytes(name)) >= 0;

    // ───────────────────────── Standard ─────────────────────────

    private static byte[]? Standard(byte[] info, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        int I32(int at) => at <= info.Length - 4 ? BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(at)) : throw Unknown();
        var headerSize = I32(8);
        var verifier = 12 + headerSize;
        if (headerSize < 32 || headerSize > info.Length || verifier > info.Length - 72)
            throw Unknown();
        // AES with 128, 192 or 256 bits and SHA-1; the salt has 16 bytes.
        var bits = I32(12 + 16);
        if (I32(12 + 8) is not (0 or 0x660E or 0x660F or 0x6610) || bits is not (128 or 192 or 256) || I32(verifier) != 16)
            throw Unknown();

        var hash = Rounds(HashAlgorithmName.SHA1, info[(verifier + 4)..(verifier + 20)], 50_000, cancellationToken);
        hash = SHA1.HashData([.. hash, 0, 0, 0, 0]);
        byte[] Derived(byte fill)
        {
            var block = new byte[64];
            Array.Fill(block, fill);
            for (var i = 0; i < hash.Length; i++)
                block[i] ^= hash[i];
            return SHA1.HashData(block);
        }
        using var aes = Aes.Create();
        aes.Key = ((byte[])[.. Derived(0x36), .. Derived(0x5C)])[..(bits / 8)];
        var expected = aes.DecryptEcb(info.AsSpan(verifier + 20, 16), PaddingMode.None);
        var actual = aes.DecryptEcb(info.AsSpan(verifier + 40, 32), PaddingMode.None);
        return SHA1.HashData(expected).AsSpan().SequenceEqual(actual.AsSpan(0, 20))
            ? aes.DecryptEcb(data.Span[..(data.Length / 16 * 16)], PaddingMode.None)
            : null;
    }

    // ───────────────────────── Agile ─────────────────────────

    private static byte[]? Agile(byte[] xml, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        XElement? root;
        try
        {
            root = BoundedXml.Bytes(xml, "EncryptionInfo", LoadOptions.None).Root;
        }
        catch (XmlException)
        {
            throw Unknown();
        }
        if (root?.Element(E + "keyData") is not { } keyData || root.Descendants(P + "encryptedKey").FirstOrDefault() is not { } password)
            throw Unknown();
        var name = Hash(password);
        var salt = Bytes(password, "saltValue");
        if (!int.TryParse((string?)password.Attribute("spinCount"), NumberStyles.None, CultureInfo.InvariantCulture, out var rounds) || rounds > MaxRounds)
            throw Unknown();
        var hash = Rounds(name, salt, rounds, cancellationToken);

        // Each use of the password's hash has its own suffix.
        byte[] Open(string attribute, ReadOnlySpan<byte> suffix)
        {
            var key = Fit(CryptographicOperations.HashData(name, [.. hash, .. suffix]), KeyBytes(password));
            return Cbc(key, Fit(salt, 16), Bytes(password, attribute));
        }
        var verifier = Open("encryptedVerifierHashInput", [0xFE, 0xA7, 0xD2, 0x76, 0x3B, 0x4B, 0x9E, 0x79]);
        var expected = Open("encryptedVerifierHashValue", [0xD7, 0xAA, 0x0F, 0x6D, 0x30, 0x61, 0x34, 0x4E]);
        var actual = CryptographicOperations.HashData(name, verifier.AsSpan(0, Math.Min(verifier.Length, 16)));
        if (expected.Length < actual.Length || !expected.AsSpan(0, actual.Length).SequenceEqual(actual))
            return null;
        var secret = Open("encryptedKeyValue", [0x14, 0x6E, 0x0B, 0xE7, 0xAB, 0xAC, 0xD0, 0xD6]);
        var bytes = KeyBytes(keyData);
        if (secret.Length < bytes)
            throw Unknown();

        var dataHash = Hash(keyData);
        var dataSalt = Bytes(keyData, "saltValue");
        var plain = new byte[data.Length / 16 * 16];
        for (int at = 0, segment = 0; at < plain.Length; at += SegmentSize, segment++)
        {
            if (segment % 256 == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var vector = Fit(CryptographicOperations.HashData(dataHash, [.. dataSalt, .. BitConverter.GetBytes(segment)]), 16);
            Cbc(secret[..bytes], vector, data.Span.Slice(at, Math.Min(SegmentSize, plain.Length - at))).CopyTo(plain, at);
        }
        return plain;
    }

    private static byte[] Cbc(byte[] key, byte[] vector, ReadOnlySpan<byte> data)
    {
        if (data.Length % 16 != 0)
            throw Unknown();
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.DecryptCbc(data, vector, PaddingMode.None);
    }

    /// <summary>The length of an element's key; only AES in CBC mode is read, which is what Office writes.</summary>
    private static int KeyBytes(XElement element) =>
        (string?)element.Attribute("cipherAlgorithm") == "AES" && (string?)element.Attribute("cipherChaining") == "ChainingModeCBC"
            ? (string?)element.Attribute("keyBits") switch { "128" => 16, "192" => 24, "256" => 32, _ => throw Unknown() }
            : throw Unknown();

    private static HashAlgorithmName Hash(XElement element) => (string?)element.Attribute("hashAlgorithm") switch
    {
        "SHA1" or "SHA-1" => HashAlgorithmName.SHA1,
        "SHA256" or "SHA-256" => HashAlgorithmName.SHA256,
        "SHA384" or "SHA-384" => HashAlgorithmName.SHA384,
        "SHA512" or "SHA-512" => HashAlgorithmName.SHA512,
        _ => throw Unknown(),
    };

    private static byte[] Bytes(XElement element, string attribute)
    {
        try
        {
            return Convert.FromBase64String((string?)element.Attribute(attribute) ?? throw Unknown());
        }
        catch (FormatException)
        {
            throw Unknown();
        }
    }

    // ───────────────────────── Keys ─────────────────────────

    /// <summary>The salted password's hash, hashed again <paramref name="rounds"/> times with the round's number before it.</summary>
    private static byte[] Rounds(HashAlgorithmName name, byte[] salt, int rounds, CancellationToken cancellationToken)
    {
        var hash = CryptographicOperations.HashData(name, [.. salt, .. Encoding.Unicode.GetBytes(DefaultPassword)]);
        var buffer = new byte[4 + hash.Length];
        for (var i = 0; i < rounds; i++)
        {
            if (i % 10_000 == 0)
                cancellationToken.ThrowIfCancellationRequested();
            BinaryPrimitives.WriteInt32LittleEndian(buffer, i);
            hash.CopyTo(buffer, 4);
            CryptographicOperations.HashData(name, buffer, hash);
        }
        return hash;
    }

    /// <summary>Cut to a length, or filled up with 0x36.</summary>
    private static byte[] Fit(byte[] bytes, int length)
    {
        var fitted = new byte[length];
        Array.Fill(fitted, (byte)0x36);
        bytes.AsSpan(0, Math.Min(length, bytes.Length)).CopyTo(fitted);
        return fitted;
    }

    private static InvalidDataException Unknown() => new("The file is encrypted in a way that isn't known, or its encryption is damaged.");
}
