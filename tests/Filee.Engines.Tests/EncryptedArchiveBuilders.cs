// Writes password-protected archives in code, for the tests of the in-process readers: ZIP with ZipCrypto (APPNOTE
// 6.1) and WinZip AES (AE-1 and AE-2), RAR 4 and RAR 5 with stored entries (RAR 5 as in the RAR 5.0 technical note).
// The encrypted 7z is ArchiveFormatBuilders.SevenZip with a password. The encryption here is written for the tests,
// plainly and apart from the readers' code, so a mistake there doesn't hide behind the same mistake here; 7-Zip reads
// the results too where it is installed (ArchiveEncryptionTests).

using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Filee.Engines.Archives;
using static Filee.Engines.Tests.ArchiveBuilders;

namespace Filee.Engines.Tests;

/// <summary>How <see cref="EncryptedArchiveBuilders.Zip"/> protects one entry.</summary>
public enum ZipLock
{
    None,
    ZipCrypto,

    /// <summary>ZipCrypto with a data descriptor: the check byte comes from the time, as Info-ZIP writes it.</summary>
    ZipCryptoStreamed,
    Aes128,
    Aes192,
    Aes256,

    /// <summary>AE-1: AES-256 with the CRC-32 kept.</summary>
    Aes256WithCrc,
}

/// <summary>One entry of an encrypted test ZIP.</summary>
internal sealed record ZipLockedEntry(TestEntry Entry, ZipLock Lock, int Method = 8, string? Password = null);

internal static class EncryptedArchiveBuilders
{
    // ───────────────────────── ZIP ─────────────────────────

    /// <summary>A ZIP of <paramref name="entries"/>; methods 0 stored, 8 Deflate, 12 BZip2 and 14 LZMA.</summary>
    public static byte[] Zip(IReadOnlyList<ZipLockedEntry> entries, string password, Encoding? passwordEncoding = null)
    {
        passwordEncoding ??= Encoding.UTF8;
        using var output = new MemoryStream();
        using var directory = new MemoryStream();
        var seed = 1;
        foreach (var (entry, locked, method, own) in entries)
        {
            var name = Encoding.UTF8.GetBytes(entry.Name);
            var data = entry.Data ?? [];
            var time = ArchiveFormatBuilders.DosTime(entry.Time);
            var crc = Crc32.Compute(data);
            var packed = entry.IsFolder ? [] : Pack(data, method);
            var strength = locked switch { ZipLock.Aes128 => 1, ZipLock.Aes192 => 2, ZipLock.Aes256 or ZipLock.Aes256WithCrc => 3, _ => 0 };
            var bytes = locked switch
            {
                ZipLock.None => packed,
                ZipLock.ZipCrypto => ZipCrypto(packed, passwordEncoding.GetBytes(own ?? password), (byte)(crc >> 24), seed++),
                ZipLock.ZipCryptoStreamed => ZipCrypto(packed, passwordEncoding.GetBytes(own ?? password), (byte)(time >> 8), seed++),
                _ => WinZipAes(packed, passwordEncoding.GetBytes(own ?? password), strength, seed++),
            };
            var streamed = locked == ZipLock.ZipCryptoStreamed;
            var flags = (ushort)(0x0800 | (locked == ZipLock.None ? 0 : 1) | (streamed ? 8 : 0));
            byte[] extra = [];
            if (strength > 0)
            {
                extra = [0x01, 0x99, 7, 0, (byte)(locked == ZipLock.Aes256WithCrc ? 1 : 2), 0, (byte)'A', (byte)'E', (byte)strength, (byte)method, 0];
                if (locked != ZipLock.Aes256WithCrc)
                    crc = 0;
            }
            var offset = (uint)output.Length;
            var fields = new MemoryStream();
            var w = new BinaryWriter(fields);
            w.Write((ushort)51);
            w.Write(flags);
            w.Write((ushort)(strength > 0 ? 99 : entry.IsFolder ? 0 : method));
            w.Write(time);
            var sizesAt = (int)fields.Length;
            w.Write(crc);
            w.Write((uint)bytes.Length);
            w.Write((uint)data.Length);
            w.Write((ushort)name.Length);
            w.Write((ushort)extra.Length);

            var local = fields.ToArray();
            if (streamed)
                local.AsSpan(sizesAt, 12).Clear();
            output.Write("PK\x03\x04"u8);
            output.Write(local);
            output.Write(name);
            output.Write(extra);
            output.Write(bytes);
            if (streamed)
            {
                output.Write("PK\x07\x08"u8);
                output.Write(fields.ToArray().AsSpan(sizesAt, 12));
            }

            directory.Write("PK\x01\x02"u8);
            directory.Write([51, 0]);
            directory.Write(fields.ToArray());
            directory.Write(new byte[2 + 2 + 2]);          // comment length, disk, internal attributes
            directory.Write(BitConverter.GetBytes(entry.IsFolder ? 0x10u : 0x20u));
            directory.Write(BitConverter.GetBytes(offset));
            directory.Write(name);
            directory.Write(extra);
        }
        var start = (uint)output.Length;
        output.Write(directory.ToArray());
        output.Write("PK\x05\x06\0\0\0\0"u8);
        output.Write(BitConverter.GetBytes((ushort)entries.Count));
        output.Write(BitConverter.GetBytes((ushort)entries.Count));
        output.Write(BitConverter.GetBytes((uint)directory.Length));
        output.Write(BitConverter.GetBytes(start));
        output.Write([0, 0]);
        return output.ToArray();
    }

    /// <summary>
    /// The ZIP <paramref name="zip"/> cut into two volumes (name.z01 and name.zip) where its entry
    /// <paramref name="second"/> starts, with the volume numbers and offsets that takes.
    /// </summary>
    public static (byte[] First, byte[] Last) ZipVolumes(byte[] zip, int second)
    {
        var bytes = (byte[])zip.Clone();
        var end = bytes.Length - 22;
        var directory = BitConverter.ToInt32(bytes, end + 16);
        var headers = new List<int>();
        for (var at = directory; at < end; at += 46 + BitConverter.ToUInt16(bytes, at + 28) + BitConverter.ToUInt16(bytes, at + 30))
            headers.Add(at);
        var cut = BitConverter.ToInt32(bytes, headers[second] + 42);
        for (var i = 0; i < headers.Count; i++)
        {
            var offset = BitConverter.ToInt32(bytes, headers[i] + 42);
            // The first volume starts with a 4-byte marker.
            BitConverter.GetBytes(i < second ? offset + 4 : offset - cut).CopyTo(bytes, headers[i] + 42);
            bytes[headers[i] + 34] = (byte)(i < second ? 0 : 1);
        }
        bytes[end + 4] = bytes[end + 6] = 1;
        BitConverter.GetBytes(directory - cut).CopyTo(bytes, end + 16);
        return ([.. "PK\x07\x08"u8, .. bytes[..cut]], bytes[cut..]);
    }

    private static byte[] Pack(byte[] data, int method)
    {
        switch (method)
        {
            case 0:
                return data;
            case 8 when data.Length == 0:
                return [3, 0]; // .NET writes nothing
            case 8:
                using (var ms = new MemoryStream())
                {
                    using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                        deflate.Write(data);
                    return ms.ToArray();
                }
            case 12:
                return Bzip2(data);
            case 14:
                // Version, the properties' size and the properties before the raw stream.
                return [16, 2, 5, 0, 0x5D, 0x00, 0x00, 0x10, 0x00, .. RawLzma(data, endMarker: false)];
            default:
                throw new ArgumentOutOfRangeException(nameof(method));
        }
    }

    /// <summary>The 12-byte header (its last byte <paramref name="check"/>) and the data, encrypted with ZipCrypto.</summary>
    private static byte[] ZipCrypto(byte[] data, byte[] password, byte check, int seed)
    {
        uint a = 0x12345678, b = 0x23456789, c = 0x34567890;
        foreach (var p in password)
            Update(p);
        byte[] plain = [.. Noise(11, seed), check, .. data];
        var result = new byte[plain.Length];
        for (var i = 0; i < plain.Length; i++)
        {
            var t = (c | 2) & 0xFFFF;
            result[i] = (byte)(plain[i] ^ (byte)((t * (t ^ 1)) >> 8));
            Update(plain[i]);
        }
        return result;

        void Update(byte value)
        {
            a = CrcStep(a, value);
            b = (b + (a & 0xFF)) * 134775813 + 1;
            c = CrcStep(c, (byte)(b >> 24));
        }

        static uint CrcStep(uint crc, byte value)
        {
            crc ^= value;
            for (var k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
            return crc;
        }
    }

    /// <summary>Salt, password verifier, the data in AES-CTR and the first 10 bytes of its HMAC-SHA1.</summary>
    private static byte[] WinZipAes(byte[] data, byte[] password, int strength, int seed)
    {
        var keyLength = 8 * (strength + 1);
        var salt = Noise(keyLength / 2, seed);
        var keys = Rfc2898DeriveBytes.Pbkdf2(password, salt, 1000, HashAlgorithmName.SHA1, 2 * keyLength + 2);
        using var aes = Aes.Create();
        aes.Key = keys[..keyLength];
        var cipher = (byte[])data.Clone();
        for (var i = 0; i < cipher.Length; i += 16)
        {
            var counter = new byte[16];
            BinaryPrimitives.WriteInt32LittleEndian(counter, i / 16 + 1);
            var pad = aes.EncryptEcb(counter, PaddingMode.None);
            for (var k = i; k < Math.Min(i + 16, cipher.Length); k++)
                cipher[k] ^= pad[k - i];
        }
        var mac = HMACSHA1.HashData(keys[keyLength..(2 * keyLength)], cipher);
        return [.. salt, .. keys[^2..], .. cipher, .. mac[..10]];
    }

    // ───────────────────────── RAR ─────────────────────────

    /// <summary>
    /// A RAR 4 archive with stored, encrypted entries (AES-128, 8-byte salts); <paramref name="names"/> encrypts the
    /// headers too.
    /// </summary>
    public static byte[] Rar4(IReadOnlyList<TestEntry> entries, string password, bool names = false)
    {
        using var output = new MemoryStream();
        output.Write("Rar!\x1A\x07\x00"u8);
        Block(0x73, names ? 0x0080 : 0, new byte[6], plain: true);
        foreach (var entry in entries)
        {
            var name = Encoding.ASCII.GetBytes(entry.Name.TrimEnd('/').Replace('/', '\\'));
            var data = entry.Data ?? [];
            var salt = Noise(8, name.Length);
            var packed = entry.IsFolder ? [] : Rar4Encrypt(data, password, salt);
            var body = new MemoryStream();
            var w = new BinaryWriter(body);
            w.Write((uint)packed.Length);
            w.Write((uint)data.Length);
            w.Write((byte)2);
            w.Write(Crc32.Compute(data));
            w.Write(ArchiveFormatBuilders.DosTime(entry.Time));
            w.Write((byte)29);
            w.Write((byte)0x30);
            w.Write((ushort)name.Length);
            w.Write(entry.IsFolder ? 0x10u : 0x20u);
            w.Write(name);
            if (!entry.IsFolder)
                w.Write(salt);
            Block(0x74, 0x8000 | (entry.IsFolder ? 0x00E0 : 0x0404), body.ToArray());
            output.Write(packed);
        }
        Block(0x7B, 0x4000, []);
        return output.ToArray();

        void Block(byte type, int flags, byte[] body, bool plain = false)
        {
            var block = new byte[7 + body.Length];
            block[2] = type;
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(3), (ushort)flags);
            BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(5), (ushort)block.Length);
            body.CopyTo(block, 7);
            BinaryPrimitives.WriteUInt16LittleEndian(block, (ushort)Crc32.Compute(block.AsSpan(2)));
            if (!names || plain)
            {
                output.Write(block);
                return;
            }
            var salt = Noise(8, block.Length);
            output.Write(salt);
            output.Write(Rar4Encrypt(block, password, salt));
        }
    }

    private static byte[] Rar4Encrypt(byte[] data, string password, byte[] salt)
    {
        byte[] seed = [.. Encoding.Unicode.GetBytes(password), .. salt];
        const int rounds = 1 << 18;
        if (password.Length >= 29) // RAR's own hash; that it is the right one is checked by 7-Zip reading the result
        {
            var ivOfLong = new byte[16];
            var hash = RarSha1.HashRounds(seed, 18, (i, state) => ivOfLong[i] = state[19], CancellationToken.None);
            return Cbc(data, [.. Enumerable.Range(0, 16).Select(i => hash[i ^ 3])], ivOfLong);
        }
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        var iv = new byte[16];
        for (var i = 0; i < rounds; i++)
        {
            sha.AppendData(seed);
            sha.AppendData([(byte)i, (byte)(i >> 8), (byte)(i >> 16)]);
            if (i % (rounds / 16) == 0)
                iv[i / (rounds / 16)] = sha.GetCurrentHash()[19];
        }
        var digest = sha.GetHashAndReset();
        var key = new byte[16];
        for (var i = 0; i < 16; i++)
            key[i] = digest[i / 4 * 4 + 3 - i % 4];
        return Cbc(data, key, iv);
    }

    /// <summary>
    /// A RAR 5 archive with stored, encrypted entries (AES-256); <paramref name="names"/> encrypts the headers too,
    /// <paramref name="kdf"/> is the key derivation's log2 round count, <paramref name="mac"/> replaces the CRCs by
    /// keyed ones (as RAR writes them) and <paramref name="check"/> stores the password check value.
    /// </summary>
    public static byte[] Rar5(IReadOnlyList<TestEntry> entries, string password, bool names = false, int kdf = 10, bool mac = true, bool check = true) =>
        Rar5Volumes(entries, password, null, names, kdf, mac, check)[0];

    /// <summary>
    /// The same as volumes (name.part1.rar …), the last entry's packed data cut before each of <paramref name="cuts"/>
    /// (multiples of 16); null for a single archive.
    /// </summary>
    public static byte[][] Rar5Volumes(IReadOnlyList<TestEntry> entries, string password, int[]? cuts, bool names = false, int kdf = 10,
        bool mac = true, bool check = true)
    {
        var volumes = new List<byte[]>();
        var output = new MemoryStream();
        var headerSalt = Noise(16, 77);
        var headerKeys = Rar5Keys(password, headerSalt, kdf);
        StartVolume();
        foreach (var entry in entries)
        {
            var name = Encoding.UTF8.GetBytes(entry.Name.TrimEnd('/'));
            var data = entry.Data ?? [];
            var salt = Noise(16, name.Length);
            var iv = Noise(16, name.Length + 1);
            var body = new MemoryStream();
            byte[] packed = [];
            if (entry.IsFolder)
            {
                body.Write([2, 0, 0x03, 0, 0x10]);
                body.Write(BitConverter.GetBytes((uint)new DateTimeOffset(entry.Time).ToUnixTimeSeconds()));
                body.Write([0, 0]);
                Vint(body, name.Length);
                body.Write(name);
            }
            else
            {
                var keys = Rar5Keys(password, salt, kdf);
                packed = Cbc(data, keys.Key, iv);
                byte[] record = [1, 0, (byte)((check ? 1 : 0) | (mac ? 2 : 0)), (byte)kdf, .. salt, .. iv, .. check ? keys.Check : []];
                var crc = Crc32.Compute(data);
                if (mac)
                {
                    var hash = HMACSHA256.HashData(keys.Hash, BitConverter.GetBytes(crc));
                    crc = 0;
                    for (var i = 0; i < 32; i++)
                        crc ^= (uint)hash[i] << (8 * (i % 4));
                }
                int[] parts = [0, .. entry == entries[^1] ? cuts ?? [] : [], packed.Length];
                for (var part = 1; part < parts.Length; part++)
                {
                    var bytes = packed[parts[part - 1]..parts[part]];
                    var last = part == parts.Length - 1;
                    body = new MemoryStream();
                    body.WriteByte(2);          // file header with an extra area and data, and where it goes on
                    body.WriteByte((byte)(0x03 | (part > 1 ? 0x08 : 0) | (last ? 0 : 0x10)));
                    Vint(body, record.Length + 1);
                    Vint(body, bytes.Length);
                    body.WriteByte(0x06);       // time and CRC (of the packed data while more follows)
                    Vint(body, data.Length);
                    body.WriteByte(0x20);
                    body.Write(BitConverter.GetBytes((uint)new DateTimeOffset(entry.Time).ToUnixTimeSeconds()));
                    body.Write(BitConverter.GetBytes(last ? crc : Crc32.Compute(bytes)));
                    body.Write([0, 0]);
                    Vint(body, name.Length);
                    body.Write(name);
                    Vint(body, record.Length);
                    body.Write(record);
                    Block(body.ToArray());
                    output.Write(bytes);
                    if (!last)
                    {
                        Block([5, 0, 1]);       // more volumes follow
                        volumes.Add(output.ToArray());
                        StartVolume();
                    }
                }
                continue;
            }
            Block(body.ToArray());
        }
        Block([5, 0, 0]);
        return [.. volumes, output.ToArray()];

        void StartVolume()
        {
            output = new MemoryStream();
            output.Write("Rar!\x1A\x07\x01\x00"u8);
            if (names)
                Block([4, 0, 0, (byte)(check ? 1 : 0), (byte)kdf, .. headerSalt, .. check ? headerKeys.Check : []], plain: true);
            Block(cuts is null ? [1, 0, 0] : volumes.Count == 0 ? [1, 0, 1] : [1, 0, 3, (byte)volumes.Count]);
        }

        void Block(byte[] body, bool plain = false)
        {
            var block = new MemoryStream();
            block.Write(new byte[4]);
            Vint(block, body.Length);
            block.Write(body);
            var bytes = block.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, Crc32.Compute(bytes.AsSpan(4)));
            if (!names || plain)
            {
                output.Write(bytes);
                return;
            }
            var iv = Noise(16, bytes.Length);
            output.Write(iv);
            output.Write(Cbc(bytes, headerKeys.Key, iv));
        }

        static void Vint(Stream stream, int value)
        {
            for (; value >= 0x80; value >>= 7)
                stream.WriteByte((byte)(value | 0x80));
            stream.WriteByte((byte)value);
        }
    }

    /// <summary>The data key, the checksum key (16 rounds later) and the check value (32 rounds later, folded, with its SHA-256).</summary>
    private static (byte[] Key, byte[] Hash, byte[] Check) Rar5Keys(string password, byte[] salt, int kdf)
    {
        var bytes = Encoding.UTF8.GetBytes(password);
        byte[] After(int more) => Rfc2898DeriveBytes.Pbkdf2(bytes, salt, (1 << kdf) + more, HashAlgorithmName.SHA256, 32);
        var last = After(32);
        var check = new byte[8];
        for (var i = 0; i < 32; i++)
            check[i % 8] ^= last[i];
        return (After(0), After(16), [.. check, .. SHA256.HashData(check)[..4]]);
    }

    /// <summary>AES-CBC with zeros up to a whole block, as RAR and 7z pad.</summary>
    public static byte[] Cbc(byte[] data, byte[] key, byte[] iv)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        var padded = new byte[(data.Length + 15) / 16 * 16];
        data.CopyTo(padded, 0);
        return aes.EncryptCbc(padded, iv, PaddingMode.None);
    }
}
