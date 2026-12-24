// Encrypts an Office Open XML package as Office does ([MS-OFFCRYPTO] 2.3.4), for the tests of PackageDecryption: a
// compound file with the streams EncryptionInfo and EncryptedPackage, in Office 2007's standard or Office 2010's agile way.

using System.Security.Cryptography;
using System.Text;

namespace Filee.Engines.Tests;

internal static class OoxmlEncryption
{
    private static readonly byte[] Salt = Sequence(40, 16);
    private static readonly byte[] Verifier = Sequence(60, 16);

    public static string Save(byte[] package, string password, bool agile, string path)
    {
        var (info, encrypted) = agile ? Agile(package, password) : Standard(package, password);
        var file = new Hwp.Binary.CompoundFileWriter();
        file.Add("EncryptionInfo", info);
        file.Add("EncryptedPackage", encrypted);
        using (var output = File.Create(path))
            file.Write(output);
        return path;
    }

    private static (byte[] Info, byte[] Package) Agile(byte[] package, string password)
    {
        var (keySalt, key) = (Sequence(1, 16), Sequence(100, 32));
        var hash = Spin(SHA512.HashData, password, 1000);
        byte[] Encrypt(byte[] data, params byte[] purpose) => Cbc(SHA512.HashData([.. hash, .. purpose])[..32], Salt, data);
        var verifier = Encrypt(Verifier, 0xFE, 0xA7, 0xD2, 0x76, 0x3B, 0x4B, 0x9E, 0x79);
        var verifierHash = Encrypt(SHA512.HashData(Verifier), 0xD7, 0xAA, 0x0F, 0x6D, 0x30, 0x61, 0x34, 0x4E);
        var encryptedKey = Encrypt(key, 0x14, 0x6E, 0x0B, 0xE7, 0xAB, 0xAC, 0xD0, 0xD6);
        var encrypted = new List<byte>(BitConverter.GetBytes((long)package.Length));
        foreach (var (segment, data) in package.Chunk(4096).Index())
            encrypted.AddRange(Cbc(key, SHA512.HashData([.. keySalt, .. BitConverter.GetBytes(segment)])[..16], data));

        static string Text(byte[] bytes) => Convert.ToBase64String(bytes);
        const string Ciphers = """saltSize="16" blockSize="16" keyBits="256" hashSize="64" cipherAlgorithm="AES" cipherChaining="ChainingModeCBC" hashAlgorithm="SHA512" """;
        var xml = $"""
            <encryption xmlns="http://schemas.microsoft.com/office/2006/encryption" xmlns:p="http://schemas.microsoft.com/office/2006/keyEncryptor/password">
            <keyData {Ciphers}saltValue="{Text(keySalt)}"/>
            <keyEncryptors><keyEncryptor uri="http://schemas.microsoft.com/office/2006/keyEncryptor/password">
            <p:encryptedKey spinCount="1000" {Ciphers}saltValue="{Text(Salt)}" encryptedVerifierHashInput="{Text(verifier)}"
            encryptedVerifierHashValue="{Text(verifierHash)}" encryptedKeyValue="{Text(encryptedKey)}"/>
            </keyEncryptor></keyEncryptors></encryption>
            """;
        return ([4, 0, 4, 0, 0x40, 0, 0, 0, .. Encoding.UTF8.GetBytes(xml)], [.. encrypted]);
    }

    private static (byte[] Info, byte[] Package) Standard(byte[] package, string password)
    {
        var hash = SHA1.HashData([.. Spin(SHA1.HashData, password, 50_000), 0, 0, 0, 0]);
        var block = new byte[64];
        Array.Fill(block, (byte)0x36);
        for (var i = 0; i < hash.Length; i++)
            block[i] ^= hash[i];
        using var aes = Aes.Create();
        aes.Key = SHA1.HashData(block)[..16];
        byte[] Encrypt(byte[] data) => aes.EncryptEcb(Padded(data), PaddingMode.None);
        static byte[] Number(int value) => BitConverter.GetBytes(value);
        byte[] header =
        [
            .. Number(0x24), .. Number(0), .. Number(0x660E), .. Number(0x8004), .. Number(128), .. Number(0x18), .. Number(0), .. Number(0),
            .. Encoding.Unicode.GetBytes("Microsoft Enhanced RSA and AES Cryptographic Provider\0"),
        ];
        return ([3, 0, 2, 0, .. Number(0x24), .. Number(header.Length), .. header, .. Number(16), .. Salt, .. Encrypt(Verifier), .. Number(20), .. Encrypt(SHA1.HashData(Verifier))],
            [.. BitConverter.GetBytes((long)package.Length), .. Encrypt(package)]);
    }

    private static byte[] Spin(Func<byte[], byte[]> hash, string password, int rounds)
    {
        var value = hash([.. Salt, .. Encoding.Unicode.GetBytes(password)]);
        for (var i = 0; i < rounds; i++)
            value = hash([.. BitConverter.GetBytes(i), .. value]);
        return value;
    }

    private static byte[] Cbc(byte[] key, byte[] vector, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(Padded(data), vector, PaddingMode.None);
    }

    private static byte[] Padded(byte[] data) => [.. data, .. new byte[(16 - data.Length % 16) % 16]];

    private static byte[] Sequence(int first, int count) => [.. Enumerable.Range(first, count).Select(i => (byte)i)];
}
