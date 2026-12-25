// SHA-1 (FIPS 180-4) as RAR 3 and 4 use it for their keys. RAR hashes password and salt over and over from the same
// buffer, and its hash wrote into that buffer: a whole 64-byte block taken straight from it is replaced by the last 16
// words of the block's message schedule (W64 to W79, little endian). Only a password of 29 characters or more, 58 bytes
// with the 8 of the salt behind them, is long enough for such a block, so shorter ones go through .NET's SHA-1. That the
// result is right was checked with 7-Zip on archives encrypted this way.

using System.Buffers.Binary;
using System.Numerics;

namespace Filee.Engines.Archives;

/// <summary>SHA-1 that changes the data it is given as RAR 4's does.</summary>
internal sealed class RarSha1
{
    private const int BlockSize = 64;

    private readonly uint[] _state = [0x67452301, 0xEFCDAB89, 0x98BADCFE, 0x10325476, 0xC3D2E1F0];
    private readonly uint[] _words = new uint[80];
    private readonly byte[] _block = new byte[BlockSize];
    private long _length;

    /// <summary>
    /// The hash of 2^<paramref name="power"/> rounds of <paramref name="seed"/> and a 3-byte round number, as
    /// <see cref="ArchiveLock.HashRounds"/> gives it for short passwords. <paramref name="seed"/> is changed.
    /// </summary>
    public static byte[] HashRounds(byte[] seed, int power, Action<int, byte[]> atSixteenth, CancellationToken cancellationToken)
    {
        var hash = new RarSha1();
        var total = 1 << power;
        var number = new byte[3];
        for (var round = 0; round < total; round++)
        {
            if ((round & 0xFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            hash.Append(seed);
            (number[0], number[1], number[2]) = ((byte)round, (byte)(round >> 8), (byte)(round >> 16));
            hash.Append(number);
            if (round % (total / 16) == 0)
                atSixteenth(round / (total / 16), hash.Current());
        }
        return hash.Current();
    }

    private void Append(Span<byte> data)
    {
        var used = (int)(_length % BlockSize);
        _length += data.Length;
        var first = Math.Min(BlockSize - used, data.Length);
        data[..first].CopyTo(_block.AsSpan(used));
        if (used + first < BlockSize)
            return;
        Transform(_block);
        data = data[first..];
        for (; data.Length >= BlockSize; data = data[BlockSize..])
        {
            Transform(data);
            for (var i = 0; i < 16; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(data[(4 * i)..], _words[64 + i]);
        }
        data.CopyTo(_block);
    }

    /// <summary>The hash of what has come so far; more may follow.</summary>
    private byte[] Current()
    {
        var state = (uint[])_state.Clone();
        Span<byte> tail = stackalloc byte[2 * BlockSize];
        tail.Clear();
        var used = (int)(_length % BlockSize);
        _block.AsSpan(0, used).CopyTo(tail);
        tail[used] = 0x80;
        var size = used + 9 > BlockSize ? 2 * BlockSize : BlockSize;
        BinaryPrimitives.WriteInt64BigEndian(tail[(size - 8)..], _length * 8);
        for (var at = 0; at < size; at += BlockSize)
            Transform(tail[at..]);
        var hash = new byte[20];
        for (var i = 0; i < _state.Length; i++)
            BinaryPrimitives.WriteUInt32BigEndian(hash.AsSpan(4 * i), _state[i]);
        state.CopyTo(_state, 0);
        return hash;
    }

    private void Transform(ReadOnlySpan<byte> block)
    {
        var w = _words;
        for (var i = 0; i < 16; i++)
            w[i] = BinaryPrimitives.ReadUInt32BigEndian(block[(4 * i)..]);
        for (var i = 16; i < w.Length; i++)
            w[i] = BitOperations.RotateLeft(w[i - 3] ^ w[i - 8] ^ w[i - 14] ^ w[i - 16], 1);
        var (a, b, c, d, e) = (_state[0], _state[1], _state[2], _state[3], _state[4]);
        for (var i = 0; i < w.Length; i++)
        {
            var (f, k) = i switch
            {
                < 20 => ((b & c) | (~b & d), 0x5A827999u),
                < 40 => (b ^ c ^ d, 0x6ED9EBA1u),
                < 60 => ((b & c) | (b & d) | (c & d), 0x8F1BBCDCu),
                _ => (b ^ c ^ d, 0xCA62C1D6u),
            };
            (a, b, c, d, e) = (BitOperations.RotateLeft(a, 5) + f + e + k + w[i], a, BitOperations.RotateLeft(b, 30), c, d);
        }
        _state[0] += a;
        _state[1] += b;
        _state[2] += c;
        _state[3] += d;
        _state[4] += e;
    }
}
