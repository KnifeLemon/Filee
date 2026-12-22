// "Remove location" and "Remove everything" of the Metadata tool, for the formats Filee cleans itself
// (MetadataCleaner), with or without ExifTool. Its edges take only a conversion that asks for nothing else
// (ConversionEdge.RemovesOnly); one that changes a field goes to ExifTool, which then takes the location out as well. A
// file Filee refuses (its EXIF, segments or boxes don't add up) goes to ExifTool too, when there is one.

using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Infrastructure;

namespace Filee.Engines.Metadata;

public sealed class MetadataCleanerConverter : IConverter
{
    public string Id => "metadata";
    public string DisplayName => "Metadata removal";

    /// <summary>Each write copies the whole file: two at a time keep the disk busy enough.</summary>
    public int MaxParallelism => 2;

    /// <summary>The ExifTool a refused file goes to, or null.</summary>
    internal Func<string?> LocateExifTool { get; init; } = RawExif.Locate;

    /// <summary>Writes such a file's copy: ExifTool, source, target, changes.</summary>
    internal Func<string, string, string, MetadataEdits, CancellationToken, IProgress<double>?, Task> WriteWithExifTool { get; init; } = ExifTool.WriteAsync;

    public IReadOnlyList<ConversionEdge> Edges { get; } =
        [.. MetadataCleaner.Formats.Select(f => new ConversionEdge(f, f, Metadata: true, RemovesOnly: true))];

    public EngineStatus GetStatus() => EngineStatus.Available("JPG, PNG, APNG, WEBP, GIF, HEIC, AVIF", EngineVersions.BuiltIn);

    public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (step.Preset.Metadata is not { RemovesOnly: true } edits)
            throw new InvalidOperationException("No location or metadata to remove, or other changes with it.");
        // The file's own extension (".jpeg" stays ".jpeg"): the copy is the same file but for its metadata.
        var extension = Path.GetExtension(step.InputPath).TrimStart('.');
        // Null: a file is there already and the output rule skips it.
        if (step.Output.Allocate(extension.Length > 0 ? extension : step.To) is not { } output)
            return [];
        try
        {
            var left = await MetadataCleaner.CleanAsync(step.InputPath, output, edits.RemoveAll, cancellationToken, progress);
            // The window says it beforehand, but a preset can start the conversion without it.
            if (left.HoldsMore)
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
        }
        progress?.Report(1);
        return [output];
    }
}
