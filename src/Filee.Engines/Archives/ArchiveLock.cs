// What the readers of encrypted archives share (#1791): the password that was typed, whether it has proven right, the
// keys derived from it, and AES-CBC as a stream. The formats' own parts are in ZipEncrypted, SevenZipAes and RarLocks.
//
// Formats without a password check only show a wrong password as data that doesn't unpack or whose checksum is off, which
// is also what damage looks like. Until something encrypted has unpacked with a matching checksum, such an error means
// "wrong password" and the app asks again; from then on it means damage.
//
// Key derivation costs what the archive's header says, so it is capped: 2^24 rounds for one key (the most 7-Zip and RAR
// accept) and 2^30 for the keys of one archive, however many salts it names. The password is never part of a message.

using System.Security.Cryptography;

namespace Filee.Engines.Archives;

/// <summary>The password of one archive while it is unpacked; <paramref name="password"/> null when none was given.</summary>
internal sealed class ArchiveLock(string archiveName, string? password, CancellationToken cancellationToken)
{
    /// <summary>The most rounds one key may take, as a power of two.</summary>
    public const int MaxRoundsPower = 24;

    /// <summary>The most rounds all keys of an archive may take together.</summary>
    private const long MaxRounds = 1L << 30;

    private readonly Dictionary<string, byte[]> _keys = new(StringComparer.Ordinal);
    private long _rounds;

    public string ArchiveName => archiveName;

    /// <summary>The password; asks for one (<see cref="ArchiveSafety.PasswordNeeded"/>) when none was given.</summary>
    public string Password => password ?? throw ArchiveSafety.PasswordNeeded(archiveName, wrongPassword: false);

    /// <summary>True once the password has opened something with a check that a wrong one doesn't pass.</summary>
    public bool Proven { get; set; }

    /// <summary>The error for a password that doesn't open the archive.</summary>
    public Exception Wrong() => ArchiveSafety.PasswordNeeded(archiveName, wrongPassword: true);

    /// <summary>True when <paramref name="ex"/>, thrown while decrypted data was read, most likely means a wrong password.</summary>
    public bool MeansWrong(Exception ex) => !Proven && ex is not NotSupportedException && ArchiveSafety.IsDamage(ex);

    /// <summary>
    /// The key <paramref name="derive"/> makes, once per <paramref name="id"/> (what it depends on besides the password),
    /// counted at <paramref name="rounds"/> rounds.
    /// </summary>
    public byte[] Key(string id, long rounds, Func<byte[]> derive)
    {
        if (_keys.TryGetValue(id, out var key))
            return key;
        cancellationToken.ThrowIfCancellationRequested();
        _rounds += rounds;
        if (rounds > 1L << MaxRoundsPower || _rounds > MaxRounds)
            throw ArchiveSafety.Oversized(archiveName, "making its keys from the password would take too long");
        return _keys[id] = derive();
    }

    /// <summary>
    /// Hashes 2^<paramref name="power"/> rounds of <paramref name="seed"/> followed by the round number in
    /// <paramref name="counterSize"/> little-endian bytes, many rounds per call; <paramref name="atRound"/> sees the hash
    /// after the first round of each sixteenth.
    /// </summary>
    public byte[] HashRounds(HashAlgorithmName algorithm, byte[] seed, int power, int counterSize, Action<int, byte[]>? atSixteenth = null)
    {
        var unit = seed.Length + counterSize;
        var total = 1L << power;
        var perCall = (int)Math.Clamp((1 << 16) / unit, 1, 1 << 12);
        var buffer = new byte[unit * perCall];
        for (var i = 0; i < perCall; i++)
            seed.CopyTo(buffer, i * unit);
        using var hash = IncrementalHash.CreateHash(algorithm);
        var sixteenth = total / 16;
        for (long round = 0; round < total;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = (int)Math.Min(perCall, total - round);
            var mark = atSixteenth is not null && round % sixteenth == 0;
            if (mark)
                count = 1;
            else if (atSixteenth is not null)
                count = (int)Math.Min(count, sixteenth - round % sixteenth);
            for (var i = 0; i < count; i++)
            {
                var number = round + i;
                for (var k = 0; k < counterSize; k++)
                    buffer[i * unit + seed.Length + k] = (byte)(number >> (8 * k));
            }
            hash.AppendData(buffer, 0, count * unit);
            if (mark)
                atSixteenth!((int)(round / sixteenth), hash.GetCurrentHash());
            round += count;
        }
        return hash.GetHashAndReset();
    }
}

/// <summary>Decrypts AES-CBC data (whole 16-byte blocks) read from <paramref name="input"/>, which it leaves open.</summary>
internal sealed class CbcReadStream(Stream input, byte[] key, byte[] iv, string archiveName) : ReadOnlyDecoderStream
{
    private const int BlockSize = 16;

    private readonly Aes _aes = CreateAes(key);
    private readonly byte[] _iv = [.. iv];
    private readonly byte[] _cipher = new byte[1 << 16];
    private readonly byte[] _plain = new byte[1 << 16];
    private int _at;
    private int _count;

    public static Aes CreateAes(byte[] key)
    {
        var aes = Aes.Create();
        aes.Key = key;
        return aes;
    }

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty)
            return 0;
        if (_at == _count && !Fill())
            return 0;
        var count = Math.Min(buffer.Length, _count - _at);
        _plain.AsSpan(_at, count).CopyTo(buffer);
        _at += count;
        return count;
    }

    private bool Fill()
    {
        var read = input.ReadAtLeast(_cipher, _cipher.Length, throwOnEndOfStream: false);
        if (read % BlockSize != 0)
            throw ArchiveSafety.Damaged(archiveName, "the encrypted data is cut short");
        _at = 0;
        _count = read;
        if (read == 0)
            return false;
        _aes.DecryptCbc(_cipher.AsSpan(0, read), _iv, _plain, PaddingMode.None);
        _cipher.AsSpan(read - BlockSize, BlockSize).CopyTo(_iv);
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _aes.Dispose();
        base.Dispose(disposing);
    }
}
