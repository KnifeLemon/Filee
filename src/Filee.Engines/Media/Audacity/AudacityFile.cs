// An Audacity project (.aup4, .aup3) is an SQLite database: the layout in `project` (or, after unsaved work, in
// `autosave`) as binary XML, the samples in `sampleblocks`. Read with Filee's own SQLite reader.

using System.Buffers.Binary;
using Filee.Core.Conversion;
using Filee.Engines.Geo.GeoPackage;

namespace Filee.Engines.Media.Audacity;

/// <summary>An open project: its layout and its sample blocks, read on demand.</summary>
internal sealed class AudacityFile : IDisposable
{
    private const int Int16Format = 0x00020001;
    private const int Int24Format = 0x00040001;
    private const int FloatFormat = 0x0004000F;

    private const int MaxDocumentBytes = 32 * 1024 * 1024;
    private const int MaxBlockBytes = 16 * 1024 * 1024;
    private const long CachedSamples = 16 * 1024 * 1024;

    private readonly SqliteFile _database;
    private readonly SqliteTableSchema _blocks;
    private readonly int _format;
    private readonly int _samples;

    // The blocks read last, newest at the end.
    private readonly Dictionary<long, LinkedListNode<(long Id, float[] Samples)>> _cache = [];
    private readonly LinkedList<(long Id, float[] Samples)> _used = [];
    private long _cached;

    private AudacityFile(SqliteFile database, SqliteTableSchema blocks)
    {
        _database = database;
        _blocks = blocks;
        _format = blocks.IndexOf("sampleformat");
        _samples = blocks.IndexOf("samples");
    }

    public AudacityProject Project { get; private set; } = null!;

    /// <summary>True when unsaved work was found but couldn't be read, so the last saved state is used.</summary>
    public bool AutosaveLost { get; private set; }

    public static AudacityFile Open(string path, CancellationToken cancellationToken) => Guard(() =>
    {
        var stream = WalStream.Open(path, cancellationToken);
        SqliteFile database;
        try
        {
            database = SqliteFile.Open(stream, ownsStream: true, cancellationToken,
                new SqliteLimits(MaxFileBytes: long.MaxValue, MaxPayloadBytes: 2 * MaxDocumentBytes));
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        try
        {
            if (database.FindTable("project") is not { } project || database.FindTable("sampleblocks") is not { } blocks
                || blocks.IndexOf("sampleformat") < 0 || blocks.IndexOf("samples") < 0)
                throw new ConversionRefusedException("error.audacity_not_project");
            var file = new AudacityFile(database, blocks);
            file.Project = file.ReadProject(project, cancellationToken);
            return file;
        }
        catch
        {
            database.Dispose();
            throw;
        }
    });

    /// <summary>The samples of a stored block, which must be <paramref name="length"/> of them.</summary>
    public float[] Read(long id, long length, CancellationToken cancellationToken)
    {
        if (_cache.TryGetValue(id, out var node))
        {
            _used.Remove(node);
            _used.AddLast(node);
        }
        else
        {
            var samples = Guard(() => Load(id, cancellationToken));
            _cache[id] = node = _used.AddLast((id, samples));
            _cached += samples.Length;
            while (_cached > CachedSamples && _used.First is { } oldest && oldest != node)
            {
                _used.RemoveFirst();
                _cache.Remove(oldest.Value.Id);
                _cached -= oldest.Value.Samples.Length;
            }
        }
        return node.Value.Samples.Length == length ? node.Value.Samples : throw BinaryXml.Damaged($"the length of block {id}");
    }

    public void Dispose() => _database.Dispose();

    private AudacityProject ReadProject(SqliteTableSchema project, CancellationToken cancellationToken)
    {
        // Audacity recovers unsaved work from `autosave`, so that is the newer state.
        ConversionRefusedException? unreadable = null;
        if (_database.FindTable("autosave") is { } autosave)
        {
            try
            {
                if (Document(autosave, cancellationToken) is { } unsaved)
                    return Parse(unsaved);
            }
            catch (ConversionRefusedException ex)
            {
                unreadable = ex;
            }
        }

        if (Document(project, cancellationToken) is not { } saved)
            throw unreadable ?? new ConversionRefusedException("error.audacity_no_audio");
        AutosaveLost = unreadable is not null;
        return Parse(saved);

        AudacityProject Parse((byte[] Dict, byte[] Doc) document) =>
            AudacityProject.Read(BinaryXml.Read(document.Dict, document.Doc, cancellationToken), cancellationToken);
    }

    private (byte[] Dict, byte[] Doc)? Document(SqliteTableSchema table, CancellationToken cancellationToken)
    {
        var (dict, doc) = (table.IndexOf("dict"), table.IndexOf("doc"));
        if (dict < 0 || doc < 0)
            throw new ConversionRefusedException("error.audacity_not_project");
        foreach (var row in _database.ReadRows(table, cancellationToken))
        {
            if (row.Values[dict] is not byte[] names || row.Values[doc] is not byte[] tokens)
                throw BinaryXml.Damaged($"the {table.Name} row");
            return (long)names.Length + tokens.Length <= MaxDocumentBytes
                ? (names, tokens)
                : throw BinaryXml.TooLarge("the document");
        }
        return null;
    }

    private float[] Load(long id, CancellationToken cancellationToken)
    {
        if (!_database.TryReadRow(_blocks, id, cancellationToken, out var row)
            || row.Values[_format] is not long format || row.Values[_samples] is not byte[] bytes)
            throw BinaryXml.Damaged($"block {id} is missing");
        var width = format switch
        {
            Int16Format => 2,
            Int24Format or FloatFormat => 4,
            _ => throw BinaryXml.Damaged($"sample format {format}"),
        };
        if (bytes.Length % width != 0 || bytes.Length > MaxBlockBytes)
            throw BinaryXml.Damaged($"the size of block {id}");

        var samples = new float[bytes.Length / width];
        for (var i = 0; i < samples.Length; i++)
        {
            var at = bytes.AsSpan(i * width);
            var value = format switch
            {
                Int16Format => BinaryPrimitives.ReadInt16LittleEndian(at) / 32768f,
                // 24 bits in the low three bytes of a 4-byte integer.
                Int24Format => (BinaryPrimitives.ReadInt32LittleEndian(at) << 8 >> 8) / 8388608f,
                _ => BinaryPrimitives.ReadSingleLittleEndian(at),
            };
            samples[i] = float.IsFinite(value) ? value : 0;
        }
        return samples;
    }

    /// <summary>The SQLite reader names its refusals after GeoPackage, its first user.</summary>
    private static T Guard<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (ConversionRefusedException ex) when (ex.ErrorKey.StartsWith("error.gpkg_", StringComparison.Ordinal))
        {
            throw ex.ErrorKey switch
            {
                "error.gpkg_not_gpkg" => new ConversionRefusedException("error.audacity_not_project"),
                "error.gpkg_too_large" => BinaryXml.TooLarge(ex.Detail ?? "the database"),
                _ => BinaryXml.Damaged(ex.Detail ?? "the database"),
            };
        }
    }
}
