// Encrypted RAR 4 and RAR 5 archives (#1791). SharpCompress unpacks RAR but isn't given the password: it misreads stored
// files whose size is no multiple of 16, takes only ASCII passwords for RAR 4 and doesn't notice a wrong one. So the
// archive is decrypted here and SharpCompress sees a plain one: a view of each volume whose headers are written anew
// without the encryption and whose file data is decrypted as it is read. Nothing goes to disk.
//
// RAR 5 (RAR 5.0 archive format, rarlab.com): blocks of CRC-32, size, type, flags and fields as variable-length numbers
// and an extra area of records. An encryption block first means every later header is encrypted: a 16-byte IV, then the
// header filled up to 16-byte blocks. An encrypted file has an encryption record: flags (1: password check, 2: checksums
// keyed), log2 of the rounds, 16 bytes of salt, 16 of IV, 8 that check the password and 4 of their SHA-256. AES-256-CBC;
// the key is PBKDF2-HMAC-SHA256 of the UTF-8 password, 16 rounds more give the key for the checksums, 32 more the check
// value (folded to 8 bytes).
//
// RAR 4: blocks of CRC-16, type, flags, size. With 0x80 in the main header every later header is 8 bytes of salt and the
// header, encrypted and filled up to 16-byte blocks. An encrypted file (flag 4) has its salt after its name.
// AES-128-CBC; key and IV come from SHA-1 over 2^18 rounds of password (UTF-16LE), salt and a 3-byte round number.
// RAR 4 hashes passwords of 29 characters and more in a way of its own (RarSha1). Versions before 2.9 have older ciphers,
// of which there is no description to write a reader from: they are refused.
//
// A file that goes on in the next volume is one CBC stream there. Service blocks (comments, recovery records, the quick
// open list) are left out of the view. Each file's checksum is compared once it is unpacked.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Filee.Engines.Archives;

/// <summary>The checksum an encrypted RAR gives for one file; <see cref="Crc"/> null when it gives none Filee can compare.</summary>
/// <param name="MacKey">The key the checksum was made with, or null for a plain CRC-32.</param>
internal sealed record RarFileCheck(bool IsEncrypted, uint? Crc, byte[]? MacKey)
{
    /// <summary>True unless the unpacked data's CRC-32 <paramref name="crc"/> is not the one the archive gives.</summary>
    public bool Matches(uint crc)
    {
        if (Crc is not { } expected)
            return true;
        Span<byte> value = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(value, crc);
        if (MacKey is not null)
        {
            // HMAC-SHA256 of the CRC, folded to 4 bytes.
            Span<byte> mac = stackalloc byte[32];
            HMACSHA256.HashData(MacKey, value, mac);
            value.Clear();
            for (var i = 0; i < mac.Length; i++)
                value[i % 4] ^= mac[i];
        }
        Span<byte> stored = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(stored, expected);
        return CryptographicOperations.FixedTimeEquals(value, stored);
    }
}

/// <summary>Decrypts RAR archives for the unpacker.</summary>
internal sealed class RarLocks : IDisposable
{
    private const int BlockSize = 16;
    private const long MaxHeaderBytes = 512L << 20;
    private const int Rar4KeyRoundsPower = 18;
    /// <summary>The shortest password RAR 4 hashes in its own way (see <see cref="RarSha1"/>).</summary>
    private const int Rar4LongPassword = 29;

    private static ReadOnlySpan<byte> Rar4Signature => [(byte)'R', (byte)'a', (byte)'r', (byte)'!', 0x1A, 0x07, 0x00];
    private static ReadOnlySpan<byte> Rar5Signature => [(byte)'R', (byte)'a', (byte)'r', (byte)'!', 0x1A, 0x07, 0x01, 0x00];

    private readonly ArchiveLock _lock;
    private readonly CancellationToken _cancellationToken;
    private readonly List<PlainRarStream> _volumes = [];
    private readonly List<RarFileCheck> _files = [];
    private bool _encrypted;
    private long _headerBytes;

    // The file that goes on in the next volume.
    private byte[]? _chainKey;
    private byte[] _chainIv = [];
    private long _chainPacked;

    private RarLocks(ArchiveLock locked, CancellationToken cancellationToken)
    {
        _lock = locked;
        _cancellationToken = cancellationToken;
    }

    /// <summary>The volumes as plain RAR archives.</summary>
    public IReadOnlyList<Stream> Volumes => _volumes;

    /// <summary>The files and folders in the archive's order, one entry each however many volumes it spans.</summary>
    public IReadOnlyList<RarFileCheck> Files => _files;

    /// <summary>
    /// The decrypted view of the RAR archive in <paramref name="volumes"/>, or null when nothing in it is encrypted (or
    /// it is no RAR). Asks for the password when there is none.
    /// </summary>
    public static RarLocks? Open(IReadOnlyList<Stream> volumes, ArchiveLock locked, CancellationToken cancellationToken)
    {
        var result = new RarLocks(locked, cancellationToken);
        Span<byte> signature = stackalloc byte[Rar5Signature.Length];
        try
        {
            foreach (var volume in volumes)
            {
                var view = new PlainRarStream(volume);
                result._volumes.Add(view);
                volume.Position = 0;
                var read = volume.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false);
                if (signature[..read].SequenceEqual(Rar5Signature))
                    result.ReadRar5(volume, view);
                else if (signature[..read].StartsWith(Rar4Signature))
                    result.ReadRar4(volume, view);
                else
                    break;
            }
        }
        catch (Exception ex) when (!result._encrypted && ArchiveSafety.IsDamage(ex))
        {
            // A plain archive with something odd in it: the unpacker says what is wrong, if anything.
        }
        catch
        {
            result.Dispose();
            throw;
        }
        foreach (var volume in volumes)
            volume.Position = 0;
        if (result._encrypted)
            return result;
        result.Dispose();
        return null;
    }

    private Exception Damaged(string detail) => ArchiveSafety.Damaged(_lock.ArchiveName, detail);

    private void AddHeader(PlainRarStream view, byte[] header)
    {
        _headerBytes += header.Length;
        if (_headerBytes > MaxHeaderBytes)
            throw ArchiveSafety.Oversized(_lock.ArchiveName, $"its headers are larger than the {ArchiveSafety.FormatSize(MaxHeaderBytes)} Filee reads");
        view.Add(header);
    }

    private void AddFile(RarFileCheck file)
    {
        if (_files.Count >= ArchiveSafety.EntryLimit)
            throw ArchiveSafety.TooManyEntries(_lock.ArchiveName);
        _files.Add(file);
    }

    private byte[] ReadBytes(Stream stream, long position, int count)
    {
        if (position > stream.Length - count)
            throw Damaged("the archive ends too early");
        var bytes = new byte[count];
        stream.Position = position;
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>
    /// Adds a file's data to the view, decrypted when <paramref name="key"/> isn't null, and remembers where a file that
    /// goes on in the next volume stops.
    /// </summary>
    /// <param name="plain">What the view shows of the <paramref name="packed"/> bytes (<see cref="PlainLength"/>).</param>
    private void AddData(Stream stream, PlainRarStream view, long position, long packed, long plain, bool goesOn, byte[]? key, byte[] iv)
    {
        if (packed > stream.Length - position)
            throw Damaged("the archive ends too early");
        if (key is null)
        {
            view.Add(position, packed);
            return;
        }
        if (packed % BlockSize != 0)
            throw goesOn ? new NotSupportedException("an encrypted RAR file split inside a block") : Damaged("the encrypted data is cut short");
        view.Add(position, packed, plain, key, iv);
        _chainPacked += packed;
        _chainKey = goesOn ? key : null;
        _chainIv = packed > 0 ? ReadBytes(stream, position + packed - BlockSize, BlockSize) : iv;
    }

    /// <summary>The data's length without the zeros that fill the last block: known for stored files only.</summary>
    private long PlainLength(long packed, long size, bool stored, bool goesOn) =>
        stored && !goesOn ? Math.Clamp(size - _chainPacked, 0, packed) : packed;

    /// <summary>Starts a file's data anew, unless it goes on from the volume before.</summary>
    private void StartFile(bool continued)
    {
        if (continued)
            return;
        _chainPacked = 0;
        _chainKey = null;
    }

    /// <summary>Notes the file's checksum: in the archive's order, and for a split file the one in its last volume.</summary>
    private void NoteFile(bool continued, bool goesOn, RarFileCheck check)
    {
        if (goesOn)
            check = check with { Crc = null };
        if (!continued)
            AddFile(check);
        else if (_files.Count > 0)
            _files[^1] = check;
    }

    // ───────── RAR 5 ─────────

    /// <summary>The largest RAR 5 header (its size field has 3 bytes).</summary>
    private const int MaxRar5Header = 1 << 21;

    /// <summary>What an encryption record or block says; <see cref="Check"/> null when it has no usable check value.</summary>
    private sealed record Rar5Encryption(int RoundsPower, byte[] Salt, byte[]? Check);

    private void ReadRar5(Stream stream, PlainRarStream view)
    {
        view.Add(Rar5Signature.ToArray());
        long position = Rar5Signature.Length;
        byte[]? headerKey = null;
        while (position < stream.Length)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var body = ReadRar5Block(stream, ref position, headerKey);
            var reader = new Rar5Fields(body, _lock.ArchiveName);
            var type = reader.Number();
            var flags = reader.Number();
            var extraSize = (flags & 1) != 0 ? reader.Size() : 0;
            var dataSize = (flags & 2) != 0 ? reader.Size() : 0;
            if (extraSize > body.Length - reader.At)
                throw Damaged("a RAR header is out of range");
            if (dataSize > stream.Length - position)
                throw Damaged("the archive ends too early");
            var extraAt = body.Length - (int)extraSize;
            switch (type)
            {
                case 4:
                    _encrypted = true;
                    if (reader.Number() != 0)
                        throw new NotSupportedException("a newer RAR encryption");
                    var hasCheck = (reader.Number() & 1) != 0;
                    headerKey = Rar5Key(ReadRar5Encryption(reader, hasCheck, hasIv: false).Encryption);
                    break;
                case 1:
                case 5:
                    // The main header without its extra area, which says where the quick open list is.
                    AddHeader(view, Rar5Block([(byte)type, (byte)(flags & 0x04), .. body.AsSpan(reader.At, extraAt - reader.At)]));
                    if (type == 5)
                        return;
                    break;
                case 2:
                    AddRar5File(stream, view, reader, extraAt, flags, position, dataSize);
                    break;
                default:
                    break; // service blocks and unknown ones
            }
            position += dataSize;
        }
    }

    private void AddRar5File(Stream stream, PlainRarStream view, Rar5Fields reader, int extraAt, ulong flags, long position, long dataSize)
    {
        var body = reader.Data;
        var fileFlags = reader.Number();
        var afterFlags = reader.At;
        var size = reader.Size();
        reader.Number(); // attributes
        if ((fileFlags & 2) != 0)
            reader.Bytes(4); // time
        var crcAt = reader.At;
        var crc = (fileFlags & 4) != 0 ? BinaryPrimitives.ReadUInt32LittleEndian(reader.Bytes(4)) : (uint?)null;
        var afterCrc = reader.At;
        var stored = (reader.Number() >> 7 & 7) == 0;

        // The extra area without the encryption record, and without a checksum the unpacker can't compare.
        Rar5Encryption? encryption = null;
        var keyedChecksums = false;
        byte[] iv = [];
        ReadOnlySpan<byte> hash = [];
        var extra = new MemoryStream();
        var records = new Rar5Fields(body, _lock.ArchiveName) { At = extraAt };
        while (records.At < body.Length)
        {
            var start = records.At;
            var recordSize = records.Size();
            if (recordSize == 0 || recordSize > body.Length - records.At)
                throw Damaged("a RAR header is out of range");
            var end = records.At + (int)recordSize;
            var record = body.AsSpan(start, end - start);
            switch (records.Number())
            {
                case 1:
                    _encrypted = true;
                    if (records.Number() != 0)
                        throw new NotSupportedException("a newer RAR encryption");
                    var recordFlags = records.Number();
                    keyedChecksums = (recordFlags & 2) != 0;
                    (encryption, iv) = ReadRar5Encryption(records, (recordFlags & 1) != 0, hasIv: true);
                    break;
                case 2:
                    hash = record;
                    break;
                default:
                    extra.Write(record);
                    break;
            }
            records.At = end;
        }

        var continued = (flags & 0x08) != 0;
        var goesOn = (flags & 0x10) != 0;
        StartFile(continued);
        byte[]? key = null;
        if (encryption is not null)
        {
            // Every volume names the key again, but the data goes on where the volume before stopped.
            key = _chainKey ?? Rar5Key(encryption);
            if (_chainKey is not null)
                iv = _chainIv;
        }
        var plain = key is null ? dataSize : PlainLength(dataSize, size, stored, goesOn);
        // Before the last volume the checksum is that of the packed data; a keyed one is compared in RarFileCheck.
        var keepsChecksum = key is null || !goesOn && !keyedChecksums;
        if (keepsChecksum)
            extra.Write(hash);

        var header = new MemoryStream();
        Rar5Fields.Write(header, 2);
        Rar5Fields.Write(header, extra.Length > 0 ? flags | 1 : flags & ~1UL);
        if (extra.Length > 0)
            Rar5Fields.Write(header, (ulong)extra.Length);
        if ((flags & 2) != 0)
            Rar5Fields.Write(header, (ulong)plain);
        Rar5Fields.Write(header, keepsChecksum ? fileFlags : fileFlags & ~4UL);
        header.Write(body, afterFlags, crcAt - afterFlags);
        if (keepsChecksum)
            header.Write(body, crcAt, afterCrc - crcAt);
        header.Write(body, afterCrc, extraAt - afterCrc);
        extra.WriteTo(header);
        AddHeader(view, Rar5Block(header.ToArray()));
        AddData(stream, view, position, dataSize, plain, goesOn, key, iv);
        NoteFile(continued, goesOn, new RarFileCheck(key is not null, crc,
            keyedChecksums && !goesOn && encryption is not null ? Rar5Key(encryption, 16) : null));
    }

    private (Rar5Encryption Encryption, byte[] Iv) ReadRar5Encryption(Rar5Fields reader, bool hasCheck, bool hasIv)
    {
        int power = reader.Bytes(1)[0];
        if (power > ArchiveLock.MaxRoundsPower)
            throw ArchiveSafety.Oversized(_lock.ArchiveName, $"making its key from the password would take 2^{power} rounds");
        var salt = reader.Bytes(16).ToArray();
        var iv = hasIv ? reader.Bytes(BlockSize).ToArray() : [];
        byte[]? check = null;
        if (hasCheck)
        {
            var stored = reader.Bytes(12);
            // A damaged check value (its own checksum is off) is as good as none.
            if (SHA256.HashData(stored[..8]).AsSpan(0, 4).SequenceEqual(stored[8..]))
                check = stored[..8].ToArray();
        }
        return (new Rar5Encryption(power, salt, check), iv);
    }

    /// <summary>
    /// The key for data and headers, once the check value (when there is one) has shown the password is right, or with
    /// <paramref name="more"/> rounds the key for checksums.
    /// </summary>
    private byte[] Rar5Key(Rar5Encryption encryption, int more = 0)
    {
        var password = _lock.Password;
        if (more == 0 && encryption.Check is { } check)
        {
            var last = Derive(32);
            var folded = new byte[check.Length];
            for (var i = 0; i < last.Length; i++)
                folded[i % folded.Length] ^= last[i];
            if (!CryptographicOperations.FixedTimeEquals(folded, check))
                throw _lock.Wrong();
            _lock.Proven = true;
        }
        return Derive(more);

        byte[] Derive(int extra) =>
            _lock.Key($"rar5 {encryption.RoundsPower}+{extra} {Convert.ToHexString(encryption.Salt)}", 1L << encryption.RoundsPower,
                () => Rfc2898DeriveBytes.Pbkdf2(password, encryption.Salt, (1 << encryption.RoundsPower) + extra, HashAlgorithmName.SHA256, 32));
    }

    /// <summary>Reads the block at <paramref name="position"/> and moves past it: its fields, from the type on.</summary>
    private byte[] ReadRar5Block(Stream stream, ref long position, byte[]? key)
    {
        // CRC-32, then the size of what follows it in 1 to 3 bytes.
        const int most = 4 + 3;
        byte[]? iv = null;
        if (key is not null)
        {
            iv = ReadBytes(stream, position, BlockSize);
            position += BlockSize;
        }
        var start = ReadBytes(stream, position, key is not null ? BlockSize : (int)Math.Min(most, stream.Length - position));
        if (key is not null)
            start = Decrypt(start, key, iv!);
        var fields = new Rar5Fields(start, _lock.ArchiveName);
        fields.Bytes(4);
        var size = fields.Size();
        var total = fields.At + size;
        if (size is 0 or > MaxRar5Header || fields.At > most)
            throw HeaderError(key);
        var length = key is null ? total : (total + BlockSize - 1) / BlockSize * BlockSize;
        if (length > stream.Length - position)
            throw key is null ? Damaged("the archive ends too early") : HeaderError(key);
        var block = ReadBytes(stream, position, (int)length);
        if (key is not null)
            block = Decrypt(block, key, iv!);
        if (Crc32.Compute(block.AsSpan(4, (int)total - 4)) != BinaryPrimitives.ReadUInt32LittleEndian(block))
            throw HeaderError(key);
        if (key is not null)
            _lock.Proven = true;
        position += length;
        return block[fields.At..(int)total];
    }

    /// <summary>An encrypted header that makes no sense: a wrong password, as long as it isn't known to be right.</summary>
    private Exception HeaderError(byte[]? key) =>
        key is not null && !_lock.Proven ? _lock.Wrong() : Damaged("a RAR header checksum does not match");

    private static byte[] Rar5Block(byte[] body)
    {
        var block = new MemoryStream();
        block.Write(new byte[4]);
        Rar5Fields.Write(block, (ulong)body.Length);
        block.Write(body);
        var bytes = block.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, Crc32.Compute(bytes.AsSpan(4)));
        return bytes;
    }

    /// <summary>Reads RAR 5's numbers (7 bits a byte, the lowest first, the top bit saying that more follow).</summary>
    private sealed class Rar5Fields(byte[] data, string name)
    {
        public byte[] Data => data;

        public int At { get; set; }

        public ulong Number()
        {
            ulong value = 0;
            for (var shift = 0; shift < 70 && At < data.Length; shift += 7)
            {
                var b = data[At++];
                value |= (ulong)(b & 0x7F) << shift;
                if (b < 0x80)
                    return value;
            }
            throw ArchiveSafety.Damaged(name, "a RAR header is cut short");
        }

        public long Size() => Number() is <= long.MaxValue and var value ? (long)value : throw ArchiveSafety.Damaged(name, "a RAR header is out of range");

        public ReadOnlySpan<byte> Bytes(int count)
        {
            if (count > data.Length - At)
                throw ArchiveSafety.Damaged(name, "a RAR header is cut short");
            At += count;
            return data.AsSpan(At - count, count);
        }

        public static void Write(Stream stream, ulong value)
        {
            for (; value >= 0x80; value >>= 7)
                stream.WriteByte((byte)(value | 0x80));
            stream.WriteByte((byte)value);
        }
    }

    // ───────── RAR 4 ─────────

    private void ReadRar4(Stream stream, PlainRarStream view)
    {
        const int baseSize = 7;
        view.Add(Rar4Signature.ToArray());
        long position = Rar4Signature.Length;
        var locked = false;
        while (position <= stream.Length - baseSize)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            byte[] header;
            if (locked)
            {
                var (key, iv) = Rar4Key(ReadBytes(stream, position, 8));
                position += 8;
                int size = BinaryPrimitives.ReadUInt16LittleEndian(Decrypt(ReadBytes(stream, position, BlockSize), key, iv).AsSpan(5));
                var length = (size + BlockSize - 1) / BlockSize * BlockSize;
                if (size < baseSize || length > stream.Length - position)
                    throw HeaderError(key);
                header = Decrypt(ReadBytes(stream, position, length), key, iv)[..size];
                if (Rar4Checksum(header) != BinaryPrimitives.ReadUInt16LittleEndian(header))
                    throw HeaderError(key);
                _lock.Proven = true;
                position += length;
            }
            else
            {
                int size = BinaryPrimitives.ReadUInt16LittleEndian(ReadBytes(stream, position, baseSize).AsSpan(5));
                if (size < baseSize)
                    throw Damaged("a RAR header is out of range");
                header = ReadBytes(stream, position, size);
                // Headers with a comment inside, which only RAR 2 wrote, aren't covered whole: only the kinds Filee reads,
                // without one, are checked.
                if (header[2] is 0x73 or 0x74 && (header[3] & (header[2] == 0x73 ? 0x02 : 0x08)) == 0
                    && Rar4Checksum(header) != BinaryPrimitives.ReadUInt16LittleEndian(header))
                    throw HeaderError(null);
                position += size;
            }

            var type = header[2];
            var flags = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(3));
            long dataSize = (flags & 0x8000) != 0 && header.Length >= baseSize + 4 ? BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(baseSize)) : 0;
            switch (type)
            {
                case 0x73:
                    if ((flags & 0x80) != 0)
                    {
                        _encrypted = locked = true;
                        _ = _lock.Password;
                    }
                    AddHeader(view, Rar4Block(header, flags & ~0x80));
                    break;
                case 0x74:
                    dataSize = AddRar4File(stream, view, header, flags, position);
                    break;
                case 0x7A when header.Length >= 36 && (flags & 0x100) != 0:
                    dataSize += (long)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(32)) << 32;
                    break;
                case 0x7B:
                    AddHeader(view, header);
                    return;
                default:
                    break; // comments, recovery records and signatures
            }
            if (dataSize < 0 || dataSize > stream.Length - position)
                throw Damaged("the archive ends too early");
            position += dataSize;
        }
    }

    /// <summary>Adds a file header and its data; returns the data's size in the archive.</summary>
    private long AddRar4File(Stream stream, PlainRarStream view, byte[] header, int flags, long position)
    {
        var large = (flags & 0x100) != 0;
        var nameAt = large ? 40 : 32;
        if (header.Length < nameAt)
            throw Damaged("a RAR header is cut short");
        long packed = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(7));
        long size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(11));
        if (large)
        {
            packed |= (long)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(32)) << 32;
            size |= (long)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(36)) << 32;
        }
        if (packed < 0 || size < 0)
            throw Damaged("a RAR header is out of range");
        var crc = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16));
        var version = header[24];
        var stored = header[25] == 0x30;
        var continued = (flags & 0x01) != 0;
        var goesOn = (flags & 0x02) != 0;
        StartFile(continued);
        if ((flags & 0x04) == 0)
        {
            AddHeader(view, header);
            AddData(stream, view, position, packed, packed, goesOn, key: null, iv: []);
            NoteFile(continued, goesOn, new RarFileCheck(false, null, null));
            return packed;
        }

        _encrypted = true;
        _ = _lock.Password;
        if (version < 29)
            throw new NotSupportedException($"the encryption of RAR {version / 10}.{version % 10}");
        var saltAt = nameAt + BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(26));
        var saltSize = (flags & 0x400) != 0 ? 8 : 0;
        if (saltAt + saltSize > header.Length)
            throw Damaged("a RAR header is cut short");
        // As in RAR 5: a file that goes on has its key and place in the CBC stream from the volume before.
        var (key, iv) = _chainKey is not null ? (_chainKey, _chainIv) : Rar4Key(header[saltAt..(saltAt + saltSize)]);
        var plain = PlainLength(packed, size, stored, goesOn);
        byte[] open = [.. header.AsSpan(0, saltAt), .. header.AsSpan(saltAt + saltSize)];
        BinaryPrimitives.WriteUInt32LittleEndian(open.AsSpan(7), (uint)plain);
        if (large)
            BinaryPrimitives.WriteUInt32LittleEndian(open.AsSpan(32), (uint)(plain >> 32));
        AddHeader(view, Rar4Block(open, flags & ~0x404));
        AddData(stream, view, position, packed, plain, goesOn, key, iv);
        NoteFile(continued, goesOn, new RarFileCheck(true, crc, null));
        return packed;
    }

    /// <summary>The CRC-16 of a header: the low half of a CRC-32 from its type on.</summary>
    private static ushort Rar4Checksum(byte[] header) => (ushort)Crc32.Compute(header.AsSpan(2));

    /// <summary>The header with other flags, its size and checksum made to fit.</summary>
    private static byte[] Rar4Block(byte[] header, int flags)
    {
        var block = (byte[])header.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(3), (ushort)flags);
        BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(5), (ushort)block.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(block, Rar4Checksum(block));
        return block;
    }

    private (byte[] Key, byte[] Iv) Rar4Key(byte[] salt)
    {
        var password = _lock.Password;
        var both = _lock.Key("rar4 " + Convert.ToHexString(salt), 1L << Rar4KeyRoundsPower, () =>
        {
            // The IV: one byte of the hash as it stands after each sixteenth. The key: its first 16 bytes, turned round
            // in fours.
            var result = new byte[2 * BlockSize];
            byte[] seed = [.. Encoding.Unicode.GetBytes(password), .. salt];
            void NoteIv(int sixteenth, byte[] state) => result[BlockSize + sixteenth] = state[^1];
            var hash = password.Length < Rar4LongPassword
                ? _lock.HashRounds(HashAlgorithmName.SHA1, seed, Rar4KeyRoundsPower, 3, NoteIv)
                : RarSha1.HashRounds(seed, Rar4KeyRoundsPower, NoteIv, _cancellationToken);
            for (var i = 0; i < BlockSize; i++)
                result[i] = hash[i ^ 3];
            return result;
        });
        return (both[..BlockSize], both[BlockSize..]);
    }

    private static byte[] Decrypt(byte[] data, byte[] key, byte[] iv)
    {
        using var aes = CbcReadStream.CreateAes(key);
        return aes.DecryptCbc(data, iv, PaddingMode.None);
    }

    public void Dispose()
    {
        foreach (var volume in _volumes)
            volume.Dispose();
    }
}

/// <summary>
/// A plain RAR volume put together from new headers and parts of <paramref name="volume"/>, encrypted ones decrypted as
/// they are read. It leaves the volume open.
/// </summary>
internal sealed class PlainRarStream(Stream volume) : Stream
{
    private const int BlockSize = 16;
    private const int ChunkSize = 1 << 16;

    /// <summary>Bytes given here, a part of the volume, or an encrypted part (of which the first Length bytes count).</summary>
    private sealed record Piece(long Start, long Length, byte[]? Bytes, long Offset, long Packed, byte[]? Key, byte[] Iv);

    private readonly List<Piece> _pieces = [];
    private readonly byte[] _chunk = new byte[ChunkSize];
    private readonly byte[] _cipher = new byte[ChunkSize];
    private long _length;
    private long _position;
    private int _pieceAt;
    private Piece? _chunkPiece;
    private long _chunkStart;
    private Aes? _aes;
    private Piece? _aesPiece;

    public void Add(byte[] bytes) => Add(new Piece(_length, bytes.Length, bytes, 0, 0, null, []));

    public void Add(long offset, long length) => Add(new Piece(_length, length, null, offset, length, null, []));

    public void Add(long offset, long packed, long length, byte[] key, byte[] iv) => Add(new Piece(_length, length, null, offset, packed, key, iv));

    private void Add(Piece piece)
    {
        if (piece.Length == 0)
            return;
        _pieces.Add(piece);
        _length += piece.Length;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        if (_position >= _length || buffer.IsEmpty)
            return 0;
        var piece = Find();
        var within = _position - piece.Start;
        var count = (int)Math.Min(buffer.Length, piece.Length - within);
        if (piece.Bytes is not null)
        {
            piece.Bytes.AsSpan((int)within, count).CopyTo(buffer);
        }
        else if (piece.Key is null)
        {
            volume.Position = piece.Offset + within;
            count = volume.Read(buffer[..count]);
            if (count == 0)
                throw new EndOfStreamException();
        }
        else
        {
            var start = within / ChunkSize * ChunkSize;
            if (_chunkPiece != piece || _chunkStart != start)
                Load(piece, start);
            var at = (int)(within - start);
            count = Math.Min(count, ChunkSize - at);
            _chunk.AsSpan(at, count).CopyTo(buffer);
        }
        _position += count;
        return count;
    }

    /// <summary>The piece at the position: the last one found or the next, else looked up.</summary>
    private Piece Find()
    {
        for (var i = _pieceAt; i < Math.Min(_pieceAt + 2, _pieces.Count); i++)
            if (_position >= _pieces[i].Start && _position < _pieces[i].Start + _pieces[i].Length)
                return _pieces[_pieceAt = i];
        int low = 0, high = _pieces.Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (_pieces[middle].Start <= _position)
                low = middle;
            else
                high = middle - 1;
        }
        return _pieces[_pieceAt = low];
    }

    private void Load(Piece piece, long start)
    {
        if (_aesPiece != piece)
        {
            _aes?.Dispose();
            _aes = CbcReadStream.CreateAes(piece.Key!);
            _aesPiece = piece;
        }
        _chunkPiece = null;
        var iv = piece.Iv;
        if (start > 0)
        {
            iv = new byte[BlockSize];
            volume.Position = piece.Offset + start - BlockSize;
            volume.ReadExactly(iv);
        }
        else
        {
            volume.Position = piece.Offset;
        }
        var count = (int)Math.Min(ChunkSize, piece.Packed - start);
        volume.ReadExactly(_cipher, 0, count);
        _aes!.DecryptCbc(_cipher.AsSpan(0, count), iv, _chunk, PaddingMode.None);
        _chunkPiece = piece;
        _chunkStart = start;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => _position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => _position + offset,
        _ => _length + offset,
    };

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _aes?.Dispose();
        base.Dispose(disposing);
    }
}
