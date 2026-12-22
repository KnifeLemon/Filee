// Unpacks ZIPs with encrypted entries (#1791): the traditional PKWARE encryption ("ZipCrypto", APPNOTE.TXT 6.1) and
// WinZip AES (AE-1 and AE-2 with 128, 192 and 256 bits, from WinZip's description of the format), plain and encrypted
// entries side by side. Also ZIPs in volumes and with something in front of them, encrypted or not. .NET's reader doesn't
// decrypt and SharpCompress's gives up on some of these, so the directory is read here:
//
//   end of central directory (searched from the end), with its ZIP64 record and locator; one central header per entry
//   with its ZIP64 sizes (extra field 0x0001) and AES details (0x9901: version, "AE", strength, the real method);
//   the local header only says where the data starts. Offsets count from the volume they name (.z01 …) or, in a ZIP with
//   something in front of it, from where the ZIP starts.
//
// ZipCrypto: three 32-bit keys stirred by every plain byte; 12 bytes come before the data, the last of which must be the
// high byte of the entry's CRC-32, or of its time when the sizes follow the data (either is accepted then).
// WinZip AES: salt (half the key's size), 2 bytes to check the password, the data in AES-CTR (a little-endian counter
// from 1), 10 bytes of HMAC-SHA1 over the encrypted data; keys and check bytes from PBKDF2-HMAC-SHA1 with 1,000 rounds.
//
// The password is checked against the first few encrypted entries before anything is written. ZipCrypto's one byte lets
// one wrong password in 256 through: until enough entries agree or a checksum matches, damage means "wrong password".
// Password bytes are UTF-8, else the system's code pages, as older Windows programs wrote them. PKWARE's own strong
// encryption and an encrypted directory are left to 7-Zip.

using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Filee.Engines.Archives.Lzma;
using SharpCompress.Compressors.Deflate64;
using SharpCompress.Compressors.PPMd;
using SharpCompressMode = SharpCompress.Compressors.CompressionMode;

namespace Filee.Engines.Archives;

/// <summary>ZIPs with encrypted entries, in volumes, or with something in front.</summary>
internal static class ZipEncrypted
{
    /// <summary>The largest central directory read: a million entries with long names stay far below.</summary>
    private const long MaxDirectorySize = 512L << 20;

    /// <summary>Encrypted entries the password is checked against before anything is written.</summary>
    private const int CheckedEntries = 4;

    /// <summary>ZipCrypto entries that must agree before the password counts as right (7 bits or more each).</summary>
    private const int ProvingEntries = 3;

    private const int MethodAes = 99;

    /// <summary>The AES details of an entry; <see cref="HasCrc"/> for AE-1, which keeps the CRC-32.</summary>
    private sealed record AesInfo(int KeySize, bool HasCrc);

    private sealed record Entry(string Name, int Flags, int Method, uint Time, uint Crc, long Packed, long Size, long Offset, uint Attributes, AesInfo? Aes)
    {
        public bool IsEncrypted => (Flags & 1) != 0;
        public bool IsFolder => Name.EndsWith('/') || Name.EndsWith('\\');
        public bool HasData => !IsFolder && !ZipReader.IsLink(Attributes);
    }

    /// <summary>
    /// Unpacks the ZIP in <paramref name="stream"/> with <paramref name="password"/> (null: asks for one). Volumes of a
    /// split ZIP come joined, <paramref name="volumeStarts"/> saying where each starts.
    /// </summary>
    public static void Extract(Stream stream, string name, string folder, string? password, CancellationToken cancellationToken,
        IReadOnlyList<long>? volumeStarts = null)
    {
        var entries = ReadDirectory(stream, name, volumeStarts ?? [0], cancellationToken);
        var locked = new ArchiveLock(name, password, cancellationToken);
        if (entries.Any(e => e.IsEncrypted))
            _ = locked.Password;
        ArchiveSafety.CheckListing([.. entries.Select(e => new ArchiveItem(e.Name, e.IsFolder, e.IsFolder ? 0 : e.Size, IsLink: !e.IsFolder && !e.HasData))],
            name, stream.Length, folder);
        // What can't be decoded is said before anything is written.
        foreach (var entry in entries.Where(e => e.HasData))
            CheckMethod(entry);
        var passwordBytes = entries.Any(e => e.IsEncrypted) ? FindPassword(stream, entries, locked) : [];

        using var writer = new EntryWriter(folder, new UnpackBudget(name, stream.Length, folder), cancellationToken);
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var modified = AlzReader.FromDosTime(entry.Time) is { Year: > 1980 } time ? time : (DateTime?)null;
            if (entry.IsFolder)
                writer.AddFolder(entry.Name, modified);
            else if (entry.HasData)
                Unpack(stream, entry, passwordBytes, locked, writer, modified, cancellationToken);
        }
        writer.Finish();
    }

    private static void Unpack(Stream stream, Entry entry, byte[] password, ArchiveLock locked, EntryWriter writer, DateTime? modified,
        CancellationToken cancellationToken)
    {
        var packed = OpenPacked(stream, entry, locked.ArchiveName);
        var checksCrc = entry.Aes is null or { HasCrc: true };
        try
        {
            using var decrypted = entry.IsEncrypted ? Decrypt(packed, entry, password, locked) ?? throw locked.Wrong() : packed;
            using (var data = entry.Size == 0 ? Stream.Null : Decode(entry, decrypted, locked.ArchiveName, cancellationToken))
                writer.AddFile(entry.Name, data, entry.Size, checksCrc && entry.Size > 0 ? entry.Crc : null, modified);
            (decrypted as WinZipAesStream)?.CheckRest();
        }
        catch (Exception ex) when (entry.IsEncrypted && locked.MeansWrong(ex))
        {
            throw locked.Wrong();
        }
        if (entry.IsEncrypted && entry.Size > 0)
            locked.Proven = true;
    }

    /// <summary>
    /// The password's bytes that fit the first encrypted entries: UTF-8, else a code page of the system.
    /// </summary>
    private static byte[] FindPassword(Stream stream, List<Entry> entries, ArchiveLock locked)
    {
        var check = entries.Where(e => e.IsEncrypted && e.HasData).Take(CheckedEntries).ToList();
        foreach (var bytes in PasswordBytes(locked.Password))
        {
            if (!check.All(entry =>
                {
                    using var data = Decrypt(OpenPacked(stream, entry, locked.ArchiveName), entry, bytes, locked);
                    return data is not null;
                }))
            {
                continue;
            }
            locked.Proven = check.Any(e => e.Aes is not null) || check.Count >= ProvingEntries;
            return bytes;
        }
        throw locked.Wrong();
    }

    private static IEnumerable<byte[]> PasswordBytes(string password)
    {
        yield return Encoding.UTF8.GetBytes(password);
        if (Ascii.IsValid(password))
            yield break;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var system = CultureInfo.CurrentCulture.TextInfo;
        foreach (var codePage in new[] { system.OEMCodePage, system.ANSICodePage }.Distinct().Where(c => c is > 1 and not 65001))
        {
            byte[] bytes;
            try
            {
                bytes = Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetBytes(password);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                continue; // the code page can't write it (EncoderFallbackException), or isn't there
            }
            yield return bytes;
        }
    }

    /// <summary>The entry's data as the archive holds it.</summary>
    private static BoundedStream OpenPacked(Stream stream, Entry entry, string name)
    {
        var header = new byte[30];
        stream.Position = entry.Offset;
        if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length || !header.AsSpan(0, 4).SequenceEqual("PK\x03\x04"u8))
            throw ArchiveSafety.Damaged(name, $"{entry.Name} is not where the directory says");
        var start = entry.Offset + header.Length + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26))
                    + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(28));
        if (start > stream.Length || entry.Packed > stream.Length - start)
            throw ArchiveSafety.Damaged(name, "the archive ends too early");
        stream.Position = start;
        return new BoundedStream(stream, entry.Packed);
    }

    /// <summary>The decrypted data of an entry, or null when the password doesn't fit it.</summary>
    private static Stream? Decrypt(Stream packed, Entry entry, byte[] password, ArchiveLock locked)
    {
        if (entry.Aes is { } aes)
        {
            var saltSize = aes.KeySize / 2;
            var data = entry.Packed - saltSize - WinZipAesStream.CheckSize - WinZipAesStream.MacSize;
            if (data < 0)
                throw ArchiveSafety.Damaged(locked.ArchiveName, $"{entry.Name} is shorter than its encryption");
            var salt = new byte[saltSize];
            packed.ReadExactly(salt);
            Span<byte> check = stackalloc byte[WinZipAesStream.CheckSize];
            packed.ReadExactly(check);
            var keys = Rfc2898DeriveBytes.Pbkdf2(password, salt, 1000, HashAlgorithmName.SHA1, 2 * aes.KeySize + check.Length);
            return CryptographicOperations.FixedTimeEquals(check, keys.AsSpan(2 * aes.KeySize))
                ? new WinZipAesStream(packed, data, keys[..aes.KeySize], keys[aes.KeySize..(2 * aes.KeySize)], locked.ArchiveName, entry.Name)
                : null;
        }
        if (entry.Packed < ZipCryptoStream.HeaderSize)
            throw ArchiveSafety.Damaged(locked.ArchiveName, $"{entry.Name} is shorter than its encryption");
        var stream = new ZipCryptoStream(packed, password);
        var last = stream.ReadHeader();
        return last == entry.Crc >> 24 || (entry.Flags & 8) != 0 && last == (entry.Time >> 8 & 0xFF) ? stream : null;
    }

    private static void CheckMethod(Entry entry)
    {
        if (entry.IsEncrypted && (entry.Flags & 0x40) != 0)
            throw new NotSupportedException("ZIP strong encryption");
        if (entry.Method is not (0 or 8 or 9 or 12 or 14 or 93 or 95 or 98))
            throw new NotSupportedException($"the ZIP method {entry.Method}");
    }

    /// <summary>The unpacked data of an entry; disposing it stops a decoder that reads on a thread of its own.</summary>
    private static Stream Decode(Entry entry, Stream data, string name, CancellationToken cancellationToken)
    {
        switch (entry.Method)
        {
            case 0:
                return new NonClosingStream(data);
            case 8:
                return new DeflateStream(data, CompressionMode.Decompress, leaveOpen: true);
            case 9:
                return new Deflate64Stream(new NonClosingStream(data), SharpCompressMode.Decompress);
            case 12:
                return Bzip2Decoder.OpenRead(data, cancellationToken);
            case 14:
                {
                    // Version u16, size of the properties u16 (5), the properties, raw LZMA data.
                    var header = new byte[9];
                    data.ReadExactly(header);
                    if (BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2)) != 5 || LzmaProperties.FromByte(header[4]) is not { } properties)
                        throw ArchiveSafety.Damaged(name, "invalid LZMA header");
                    var dictionary = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(5));
                    if (dictionary > CompressedFile.MaxLzmaDictionary)
                        throw ArchiveSafety.Damaged(name, "the LZMA dictionary is larger than 1 GiB");
                    return new LzmaRawReader(data, properties, dictionary, entry.Size);
                }
            case 93:
                return new ZstdReader(data, name);
            case 95:
                return new XzReader(data, name, CompressedFile.MaxLzmaDictionary, cancellationToken);
            default:
                {
                    var properties = new byte[2];
                    data.ReadExactly(properties);
                    return new PpmdStream(new PpmdProperties(properties), new NonClosingStream(data), false);
                }
        }
    }

    // ───────── The directory ─────────

    private static List<Entry> ReadDirectory(Stream stream, string name, IReadOnlyList<long> volumeStarts, CancellationToken cancellationToken)
    {
        var (position, size, count, start) = FindDirectory(stream, name, volumeStarts);
        if (size > MaxDirectorySize)
            throw ArchiveSafety.Oversized(name, $"its directory is larger than the {ArchiveSafety.FormatSize(MaxDirectorySize)} Filee reads");
        if (count > ArchiveSafety.EntryLimit)
            throw ArchiveSafety.TooManyEntries(name);
        var data = new byte[size];
        stream.Position = position;
        stream.ReadExactly(data);

        var entries = new List<Entry>();
        var at = 0;
        while (data.Length - at >= 46 && data.AsSpan(at, 4).SequenceEqual("PK\x01\x02"u8))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entries.Count >= ArchiveSafety.EntryLimit)
                throw ArchiveSafety.TooManyEntries(name);
            var header = data.AsSpan(at);
            int nameLength = BinaryPrimitives.ReadUInt16LittleEndian(header[28..]);
            int extraLength = BinaryPrimitives.ReadUInt16LittleEndian(header[30..]);
            int commentLength = BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
            if (header.Length < 46 + nameLength + extraLength + commentLength)
                break;
            entries.Add(ReadEntry(header, header.Slice(46, nameLength), header.Slice(46 + nameLength, extraLength), name, volumeStarts, start));
            at += 46 + nameLength + extraLength + commentLength;
        }
        if (entries.Count < count)
            throw ArchiveSafety.Damaged(name, "the directory lists fewer entries than it says");
        return entries;
    }

    private static Entry ReadEntry(ReadOnlySpan<byte> header, ReadOnlySpan<byte> nameBytes, ReadOnlySpan<byte> extra, string name,
        IReadOnlyList<long> volumeStarts, long start)
    {
        int flags = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
        int method = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
        if ((flags & 0x2000) != 0)
            throw new NotSupportedException("an encrypted ZIP directory");
        long packed = BinaryPrimitives.ReadUInt32LittleEndian(header[20..]);
        long size = BinaryPrimitives.ReadUInt32LittleEndian(header[24..]);
        int volume = BinaryPrimitives.ReadUInt16LittleEndian(header[34..]);
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(header[42..]);
        AesInfo? aes = null;
        while (extra.Length >= 4)
        {
            var id = BinaryPrimitives.ReadUInt16LittleEndian(extra);
            int length = BinaryPrimitives.ReadUInt16LittleEndian(extra[2..]);
            if (length > extra.Length - 4)
                break;
            var field = extra.Slice(4, length);
            if (id == 0x0001)
            {
                // Only the fields that don't fit their place in the header, in this order.
                if (size == uint.MaxValue)
                    size = Next64(ref field, size);
                if (packed == uint.MaxValue)
                    packed = Next64(ref field, packed);
                if (offset == uint.MaxValue)
                    offset = Next64(ref field, offset);
                if (volume == ushort.MaxValue && field.Length >= 4)
                    volume = (int)Math.Min(int.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(field));
            }
            else if (id == 0x9901 && method == MethodAes && length >= 7)
            {
                var version = BinaryPrimitives.ReadUInt16LittleEndian(field);
                var strength = field[4];
                if (strength is < 1 or > 3)
                    throw new NotSupportedException($"the AES strength {strength} in a ZIP");
                aes = new AesInfo(8 * (strength + 1), HasCrc: version == 1);
                method = BinaryPrimitives.ReadUInt16LittleEndian(field[5..]);
            }
            extra = extra[(4 + length)..];
        }
        if (volume >= volumeStarts.Count)
            throw ArchiveSafety.Damaged(name, "a volume is missing");
        if (packed < 0 || size < 0 || offset < 0 || offset > long.MaxValue - volumeStarts[volume] - start)
            throw ArchiveSafety.Damaged(name, "a size in the directory is out of range");
        if (nameBytes.IsEmpty)
            throw ArchiveSafety.Damaged(name, "an entry has no name");
        var entryName = (flags & 0x0800) != 0 ? Encoding.UTF8.GetString(nameBytes) : LibraryArchives.DecodeName(nameBytes);
        return new Entry(entryName, flags, method, BinaryPrimitives.ReadUInt32LittleEndian(header[12..]),
            BinaryPrimitives.ReadUInt32LittleEndian(header[16..]), packed, size, volumeStarts[volume] + start + offset,
            BinaryPrimitives.ReadUInt32LittleEndian(header[38..]), (flags & 1) != 0 ? aes : null);

        static long Next64(ref ReadOnlySpan<byte> field, long current)
        {
            if (field.Length < 8)
                return current;
            var value = BinaryPrimitives.ReadInt64LittleEndian(field);
            field = field[8..];
            return value;
        }
    }

    /// <summary>
    /// Where the central directory lies, how many entries it says it has, and what comes before the ZIP in the file
    /// (which its offsets don't count).
    /// </summary>
    private static (long Position, long Size, long Count, long Start) FindDirectory(Stream stream, string name, IReadOnlyList<long> volumeStarts)
    {
        const int recordSize = 22;
        var length = stream.Length;
        var span = (int)Math.Min(length, recordSize + ushort.MaxValue);
        var tail = new byte[span];
        stream.Position = length - span;
        stream.ReadExactly(tail);
        var at = span - recordSize;
        while (at >= 0 && !(tail.AsSpan(at, 4).SequenceEqual("PK\x05\x06"u8)
                            && at + recordSize + BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(at + 20)) <= span))
            at--;
        if (at < 0)
            throw ArchiveSafety.Damaged(name, "its directory at the end is missing");
        var record = tail.AsSpan(at);
        long volume = BinaryPrimitives.ReadUInt16LittleEndian(record[6..]);
        long count = BinaryPrimitives.ReadUInt16LittleEndian(record[10..]);
        long size = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
        var end = length - span + at; // the directory ends here, or at its ZIP64 record

        // The ZIP64 record, through its locator just before.
        if (at >= 20 && tail.AsSpan(at - 20, 4).SequenceEqual("PK\x06\x07"u8))
        {
            var locator = tail.AsSpan(at - 20);
            var recordVolume = BinaryPrimitives.ReadUInt32LittleEndian(locator[4..]);
            var recordOffset = BinaryPrimitives.ReadInt64LittleEndian(locator[8..]);
            var large = new byte[56];
            long[] places = [recordVolume < volumeStarts.Count && recordOffset >= 0 ? recordOffset + volumeStarts[(int)recordVolume] : -1, end - 20 - large.Length];
            foreach (var place in places)
            {
                if (place < 0 || place > length - large.Length)
                    continue;
                stream.Position = place;
                stream.ReadExactly(large);
                if (!large.AsSpan(0, 4).SequenceEqual("PK\x06\x06"u8))
                    continue;
                volume = BinaryPrimitives.ReadUInt32LittleEndian(large.AsSpan(20));
                count = BinaryPrimitives.ReadInt64LittleEndian(large.AsSpan(32));
                size = BinaryPrimitives.ReadInt64LittleEndian(large.AsSpan(40));
                offset = BinaryPrimitives.ReadInt64LittleEndian(large.AsSpan(48));
                end = place;
                break;
            }
        }
        if (volume >= volumeStarts.Count)
            throw ArchiveSafety.Damaged(name, "a volume is missing");
        if (count < 0 || size < 0 || size > end || offset < 0 || offset > length)
            throw ArchiveSafety.Damaged(name, "its directory is out of range");
        var position = volumeStarts[(int)volume] + offset;
        long start = 0;
        if (size > 0 && !IsHeader(position) && volumeStarts.Count == 1 && IsHeader(end - size))
        {
            start = end - size - position;
            position = end - size;
        }
        if (position > length - size || start < 0)
            throw ArchiveSafety.Damaged(name, "its directory is out of range");
        return (position, size, count, start);

        bool IsHeader(long place)
        {
            if (place < 0 || place > length - 4)
                return false;
            Span<byte> magic = stackalloc byte[4];
            stream.Position = place;
            stream.ReadExactly(magic);
            return magic.SequenceEqual("PK\x01\x02"u8);
        }
    }
}

/// <summary>Decrypts the traditional ZIP encryption; see the comment at the top of ZipEncrypted.</summary>
internal sealed class ZipCryptoStream : ReadOnlyDecoderStream
{
    public const int HeaderSize = 12;

    private static readonly uint[] CrcTable = MakeTable();

    private readonly Stream _input;
    private uint _key0 = 0x12345678;
    private uint _key1 = 0x23456789;
    private uint _key2 = 0x34567890;

    public ZipCryptoStream(Stream input, byte[] password)
    {
        _input = input;
        foreach (var b in password)
            Update(b);
    }

    private static uint[] MakeTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? value >> 1 ^ 0xEDB88320 : value >> 1;
            table[i] = value;
        }
        return table;
    }

    /// <summary>Reads the 12 bytes before the data; returns the last, which checks the password.</summary>
    public byte ReadHeader()
    {
        Span<byte> header = stackalloc byte[HeaderSize];
        this.ReadExactly(header);
        return header[^1];
    }

    public override int Read(Span<byte> buffer)
    {
        var read = _input.Read(buffer);
        for (var i = 0; i < read; i++)
        {
            var t = (ushort)(_key2 | 2);
            var plain = (byte)(buffer[i] ^ (t * (t ^ 1) >> 8));
            Update(plain);
            buffer[i] = plain;
        }
        return read;
    }

    private void Update(byte plain)
    {
        _key0 = CrcTable[(byte)(_key0 ^ plain)] ^ _key0 >> 8;
        _key1 = (_key1 + (byte)_key0) * 134775813 + 1;
        _key2 = CrcTable[(byte)(_key2 ^ _key1 >> 24)] ^ _key2 >> 8;
    }
}

/// <summary>
/// Decrypts <paramref name="length"/> bytes of WinZip AES data; <see cref="CheckRest"/>, after the last read, compares
/// the authentication code that follows them.
/// </summary>
internal sealed class WinZipAesStream(Stream input, long length, byte[] key, byte[] macKey, string archiveName, string entryName)
    : ReadOnlyDecoderStream
{
    /// <summary>Bytes that check the password.</summary>
    public const int CheckSize = 2;

    /// <summary>Bytes of the authentication code.</summary>
    public const int MacSize = 10;

    private const int BufferSize = 1 << 15;

    private readonly Aes _aes = CbcReadStream.CreateAes(key);
    private readonly IncrementalHash _mac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA1, macKey);
    private readonly byte[] _counters = new byte[BufferSize];
    private readonly byte[] _data = new byte[BufferSize];
    private long _left = length;
    private ulong _counter;
    private int _at;
    private int _count;

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
            return 0;
        if (_at == _count && !Fill())
            return 0;
        var count = Math.Min(buffer.Length, _count - _at);
        _data.AsSpan(_at, count).CopyTo(buffer);
        _at += count;
        return count;
    }

    private bool Fill()
    {
        _at = 0;
        _count = (int)Math.Min(_left, BufferSize);
        if (_count == 0)
            return false;
        var data = _data.AsSpan(0, _count);
        input.ReadExactly(data);
        _mac.AppendData(data);
        _left -= _count;
        // Whole buffers but the last, so every fill starts a new counter block.
        var pad = _counters.AsSpan(0, (_count + 15) / 16 * 16);
        for (var i = 0; i < pad.Length; i += 16)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(pad[i..], ++_counter);
            BinaryPrimitives.WriteUInt64LittleEndian(pad[(i + 8)..], 0);
        }
        _aes.EncryptEcb(pad, pad, PaddingMode.None);
        var words = MemoryMarshal.Cast<byte, ulong>(data);
        var padWords = MemoryMarshal.Cast<byte, ulong>(pad);
        for (var i = 0; i < words.Length; i++)
            words[i] ^= padWords[i];
        for (var i = words.Length * 8; i < data.Length; i++)
            data[i] ^= pad[i];
        return true;
    }

    /// <summary>Reads what the decoder left and checks the authentication code.</summary>
    public void CheckRest()
    {
        while (Fill())
        {
        }
        var stored = new byte[MacSize];
        input.ReadExactly(stored);
        if (!CryptographicOperations.FixedTimeEquals(stored, _mac.GetHashAndReset().AsSpan(0, MacSize)))
            throw ArchiveSafety.Damaged(archiveName, $"the authentication code of {entryName} does not match");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _aes.Dispose();
            _mac.Dispose();
        }
        base.Dispose(disposing);
    }
}
