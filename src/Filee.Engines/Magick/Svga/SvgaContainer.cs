// Container handling for SVGA: a zlib-compressed MovieEntity (2.x), a ZIP package with movie.binary (transitional /
// packaged 2.x) or a ZIP package with movie.spec JSON and pictures (1.x). Archival reads are bounded before allocation.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Filee.Engines.Magick;

internal static class SvgaContainer
{
    private static readonly byte[] ZipLocalHeader = [0x50, 0x4B, 0x03, 0x04];

    /// <summary>Reads whichever container form <paramref name="data"/> holds.</summary>
    public static SvgaMovie Read(byte[] data, CancellationToken cancellationToken)
    {
        if (data.Length < 2)
            throw Svga.Refuse("The SVGA file is too short.");
        if (data.Length >= ZipLocalHeader.Length && data.AsSpan(0, ZipLocalHeader.Length).SequenceEqual(ZipLocalHeader))
            return ReadZip(data, cancellationToken);
        if (IsZlibHeader(data))
            return SvgaProto.ParseMovie(Inflate(data, cancellationToken));
        throw Svga.Refuse("This is not an SVGA animation (expected a zlib-compressed 2.x file or a ZIP 1.x package).");
    }

    private static bool IsZlibHeader(byte[] data)
    {
        var cmf = data[0];
        var flg = data[1];
        return (cmf & 0x0F) == 8 && ((cmf << 8) | flg) % 31 == 0;
    }

    private static byte[] Inflate(byte[] data, CancellationToken cancellationToken)
    {
        if (data.Length < 7)
            throw Svga.Refuse("The SVGA compressed data is cut off.");
        try
        {
            using var input = new MemoryStream(data, writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[64 * 1024];
            long total = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = zlib.Read(buffer, 0, buffer.Length);
                if (read == 0)
                    break;
                total += read;
                if (total > Svga.MaxDecompressedBytes)
                    throw Svga.Refuse("The SVGA animation decompresses to more data than Filee reads.");
                output.Write(buffer, 0, read);
            }
            var bytes = output.ToArray();
            // ZLibStream in .NET does not reject a missing Adler-32 trailer: check it here, so truncated data is refused.
            var expected = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(data.Length - 4));
            if (Adler32(bytes) != expected)
                throw Svga.Refuse("The SVGA compressed data is damaged or cut off.");
            return bytes;
        }
        catch (InvalidDataException ex)
        {
            throw Svga.Refuse("The SVGA compressed data is damaged or cut off.", ex);
        }
    }

    private static uint Adler32(ReadOnlySpan<byte> bytes)
    {
        const uint Modulus = 65_521;
        uint a = 1, b = 0;
        var offset = 0;
        while (offset < bytes.Length)
        {
            var count = Math.Min(5_552, bytes.Length - offset);
            for (var i = 0; i < count; i++)
            {
                a += bytes[offset + i];
                b += a;
            }
            a %= Modulus;
            b %= Modulus;
            offset += count;
        }
        return (b << 16) | a;
    }

    private static SvgaMovie ReadZip(byte[] data, CancellationToken cancellationToken)
    {
        ZipArchive archive;
        try
        {
            archive = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read, leaveOpen: false);
        }
        catch (InvalidDataException ex)
        {
            throw Svga.Refuse("The SVGA ZIP package is damaged or cut off.", ex);
        }
        using (archive)
        {
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            var count = 0;
            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++count > Svga.MaxZipEntries)
                    throw Svga.Refuse($"The SVGA ZIP package lists more than {Svga.MaxZipEntries} entries.");
                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                    continue;
                var name = NormalizeName(entry.FullName);
                if (name.Length == 0 || name.Length > Svga.MaxTextLength)
                    continue;
                entries.TryAdd(name, entry);
            }

            var source = new ZipSource(entries, cancellationToken);
            if (entries.TryGetValue("movie.binary", out var binaryEntry))
            {
                var bytes = source.ReadEntry(binaryEntry, Svga.MaxDecompressedBytes);
                var movie = SvgaProto.ParseMovie(bytes);
                AddMissingZipAssets(movie, source);
                return movie;
            }
            if (entries.TryGetValue("movie.spec", out var specEntry))
            {
                var spec = source.ReadEntry(specEntry, Svga.MaxJsonBytes);
                return SvgaJson.Parse(spec, (imageKey, fileName) =>
                {
                    var entry = FindAsset(entries, fileName) ?? FindAsset(entries, imageKey);
                    return entry is null ? null : source.ReadEntry(entry, Svga.MaxEntryBytes);
                });
            }
            throw Svga.Refuse("The SVGA ZIP package has neither movie.binary nor movie.spec.");
        }
    }

    private static void AddMissingZipAssets(SvgaMovie movie, ZipSource source)
    {
        // A 2.x MovieEntity in a ZIP sometimes lists file names in its images map instead of the picture bytes (the
        // pictures sit beside movie.binary): replace those references with the package entries; a missing one is skipped.
        foreach (var (key, bytes) in movie.Images.ToArray())
        {
            if (SvgaRenderer.IsAudio(bytes) || LooksLikeImage(bytes) || !IsReferenceName(bytes, out var name))
                continue;
            var entry = FindAsset(source.Entries, name) ?? FindAsset(source.Entries, key);
            if (entry is null)
                movie.Images.Remove(key);
            else
                movie.Images[key] = source.ReadEntry(entry, Svga.MaxEntryBytes);
        }
        foreach (var sprite in movie.Sprites)
        {
            if (sprite.ImageKey.Length == 0)
                continue;
            var assetKey = SvgaMovie.AssetKey(sprite.ImageKey);
            if (movie.Images.ContainsKey(assetKey) || movie.Images.ContainsKey(sprite.ImageKey))
                continue;
            var entry = FindAsset(source.Entries, sprite.ImageKey) ?? FindAsset(source.Entries, assetKey);
            if (entry is null)
                continue;
            movie.Images[assetKey] = source.ReadEntry(entry, Svga.MaxEntryBytes);
        }
    }

    private static bool LooksLikeImage(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47
            && bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
            return true;
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return true;
        if (bytes.Length >= 6 && (bytes[..6].SequenceEqual("GIF87a"u8) || bytes[..6].SequenceEqual("GIF89a"u8)))
            return true;
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8))
            return true;
        if (bytes.Length >= 26 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
            return true;
        return bytes.Length >= 8
            && ((bytes[0] == 0x49 && bytes[1] == 0x49 && bytes[2] == 0x2A && bytes[3] == 0x00)
                || (bytes[0] == 0x4D && bytes[1] == 0x4D && bytes[2] == 0x00 && bytes[3] == 0x2A));
    }

    private static bool IsReferenceName(ReadOnlySpan<byte> bytes, out string name)
    {
        name = "";
        if (bytes.Length is < 1 or > 512)
            return false;
        try
        {
            var text = new UTF8Encoding(false, true).GetString(bytes);
            if (text.Length == 0 || text.Any(char.IsControl))
                return false;
            name = text;
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static ZipArchiveEntry? FindAsset(Dictionary<string, ZipArchiveEntry> entries, string name)
    {
        if (name.Length == 0)
            return null;
        foreach (var candidate in Candidates(name))
            if (entries.TryGetValue(candidate, out var entry))
                return entry;
        return null;

        static IEnumerable<string> Candidates(string name)
        {
            var trimmed = name.TrimStart('/', '\\', '.', '/').Replace('\\', '/');
            if (trimmed.Length == 0)
                yield break;
            yield return trimmed;
            yield return trimmed + ".png";
            yield return trimmed + ".jpg";
            yield return trimmed + ".jpeg";
            var baseName = trimmed.Contains('/') ? trimmed[(trimmed.LastIndexOf('/') + 1)..] : trimmed;
            if (baseName != trimmed)
            {
                yield return baseName;
                yield return baseName + ".png";
                yield return baseName + ".jpg";
            }
        }
    }

    private static string NormalizeName(string name)
    {
        var normalized = name.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];
        return normalized.TrimStart('/');
    }

    /// <summary>Reads ZIP entries one at a time under the shared package byte budget.</summary>
    private sealed class ZipSource(Dictionary<string, ZipArchiveEntry> entries, CancellationToken cancellationToken)
    {
        private long _total;

        public Dictionary<string, ZipArchiveEntry> Entries { get; } = entries;

        public byte[] ReadEntry(ZipArchiveEntry entry, long limit)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = entry.Length;
            if (length < 0 || length > limit || length > Svga.MaxEntryBytes)
                throw Svga.Refuse($"The SVGA ZIP entry '{entry.FullName}' is too large to read.");
            if (_total + length > Svga.MaxUncompressedBytes)
                throw Svga.Refuse("The SVGA ZIP package unpacks to more data than Filee reads.");
            if (length > int.MaxValue)
                throw Svga.Refuse($"The SVGA ZIP entry '{entry.FullName}' is too large to read.");
            try
            {
                using var stream = entry.Open();
                var bytes = new byte[(int)length];
                var read = 0;
                while (read < bytes.Length)
                {
                    var got = stream.Read(bytes, read, bytes.Length - read);
                    if (got == 0)
                        throw Svga.Refuse($"The SVGA ZIP entry '{entry.FullName}' is cut off.");
                    read += got;
                }
                if (stream.ReadByte() != -1)
                    throw Svga.Refuse($"The SVGA ZIP entry '{entry.FullName}' is longer than its header states.");
                _total += length;
                return bytes;
            }
            catch (InvalidDataException ex)
            {
                throw Svga.Refuse($"The SVGA ZIP entry '{entry.FullName}' is damaged or cut off.", ex);
            }
        }
    }
}
