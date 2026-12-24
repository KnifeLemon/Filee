// The Metadata tool's changes in Filee's own code. "Remove location" and "Remove everything" are its work with or without
// ExifTool, for the formats it cleans (MetadataCleaner): those edges take only a conversion that asks for nothing else
// (ConversionEdge.RemovesOnly). One that changes a field goes to ExifTool, which knows far more of them and takes the
// location out as well; without it the common fields of a JPEG, PNG, WebP or PDF are changed here (MetadataWriter), by
// edges that cost more. A file Filee refuses (its EXIF, segments or boxes don't add up, a signed PDF) goes to ExifTool,
// when there is one, and so does a file with values of its own ("Shift dates"): they were worked out from fields as
// ExifTool prints them, which only ExifTool can read again to see that the file still holds them.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Metadata;

public sealed class MetadataCleanerConverter : IConverter
{
    public string Id => "metadata";
    public string DisplayName => "Metadata";

    /// <summary>Each write copies the whole file: two at a time keep the disk busy enough.</summary>
    public int MaxParallelism => 2;

    /// <summary>The ExifTool a refused file goes to, or null.</summary>
    internal Func<string?> LocateExifTool { get; init; } = RawExif.Locate;

    /// <summary>Writes such a file's copy: ExifTool, source, target, changes.</summary>
    internal Func<string, string, string, MetadataEdits, CancellationToken, IProgress<double>?, Task> WriteWithExifTool { get; init; } = ExifTool.WriteAsync;

    /// <summary>More than ExifTool's edges cost, whatever the order the user gave the engines.</summary>
    private const int FieldsCost = 50;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        .. MetadataCleaner.Formats.Select(f => new ConversionEdge(f, f, Metadata: true, RemovesOnly: true)),
        .. MetadataWriter.Formats.Select(f => new ConversionEdge(f, f, FieldsCost, Metadata: true)),
    ];

    public EngineStatus GetStatus() => EngineStatus.Available("JPG, PNG, APNG, WEBP, GIF, HEIC, AVIF, PDF", EngineVersions.BuiltIn);

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (step.Preset.Metadata is not { IsEmpty: false } job)
            throw new InvalidOperationException("No metadata changes to write.");
        var source = step.OriginalSourcePath ?? step.InputPath;
        var edits = job.ForFile(source) ?? throw new InvalidOperationException("No metadata changes to write for this file.");
        if (job.ChangedSinceRead(source))
            throw new ConversionRefusedException(ExifToolConverter.FileChangedKey);
        // The file's own extension (".jpeg" stays ".jpeg"): the copy is the same file but for its metadata.
        var extension = Path.GetExtension(step.InputPath).TrimStart('.');
        // Null: a file is there already and the output rule skips it.
        if (step.Output.Allocate(extension.Length > 0 ? extension : step.To) is not { } output)
            return [];
        try
        {
            if (edits.ReadFields is not null)
                throw new MetadataRefusedException("Values worked out from the file's fields are written by ExifTool.");
            var left = edits.RemovesOnly && MetadataCleaner.Handles(step.To) ? await MetadataCleaner.CleanAsync(step.InputPath, output, edits.RemoveAll, cancellationToken, progress)
                : await MetadataWriter.WriteAsync(step.InputPath, output, edits, cancellationToken, progress);
            // The window says it beforehand, but a preset can start the conversion without it.
            if (left is { HoldsMore: true })
                step.Notice?.Invoke("notice.metadata_holds_more");
        }
        catch (MetadataRefusedException ex)
        {
            if (LocateExifTool() is not { } exifTool)
                throw new ConversionRefusedException("error.metadata_refused", ex.Message);
            try
            {
                await WriteWithExifTool(exifTool, step.InputPath, output, edits, cancellationToken, progress);
            }
            catch (IOException again) when (again is MetadataRefusedException or MetadataTooLargeException)
            {
                throw new ConversionRefusedException("error.metadata_refused", again.Message);
            }
            catch (FileChangedException)
            {
                throw new ConversionRefusedException(ExifToolConverter.FileChangedKey);
            }
        }
        progress?.Report(1);
        return [output];
    }
}
