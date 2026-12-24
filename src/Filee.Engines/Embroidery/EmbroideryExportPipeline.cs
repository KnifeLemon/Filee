// Shared export preparation matching Embrocad's exportDesign pipeline.

using static Filee.Engines.Embroidery.EmbroideryHelpers;

namespace Filee.Engines.Embroidery;

/// <summary>Pads thread palettes and removes trailing jump artifacts before encoding.</summary>
internal static class EmbroideryExportPipeline
{
    public static EmbroideryPattern Prepare(EmbroideryPattern pattern)
    {
        var stops = 1;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var command = (EmbroideryCommand)pattern.Stitches[i * StitchStride + 2];
            if (command == EmbroideryCommand.End)
                break;
            if (command is EmbroideryCommand.ColorChange or EmbroideryCommand.Stop)
                stops++;
        }
        var threads = new List<EmbroideryThread>(pattern.Threads);
        while (threads.Count < stops)
        {
            var i = threads.Count;
            threads.Add(new EmbroideryThread(
                DefaultThreadColors[i % DefaultThreadColors.Length],
                $"Color {i + 1}", "Auto-assigned", "Default Palette"));
        }

        var lastMeaningful = -1;
        for (var i = 0; i < pattern.StitchCount; i++)
        {
            var command = (EmbroideryCommand)pattern.Stitches[i * StitchStride + 2];
            if (command == EmbroideryCommand.End)
                break;
            if (command is not (EmbroideryCommand.Jump or EmbroideryCommand.Trim))
                lastMeaningful = i;
        }
        if (lastMeaningful < 0 || lastMeaningful + 1 >= pattern.StitchCount)
            return new EmbroideryPattern(pattern.Stitches, pattern.StitchCount, threads,
                new Dictionary<string, string?>(pattern.Metadata, StringComparer.OrdinalIgnoreCase));
        if ((EmbroideryCommand)pattern.Stitches[(lastMeaningful + 1) * StitchStride + 2] == EmbroideryCommand.End)
            return new EmbroideryPattern(pattern.Stitches, pattern.StitchCount, threads,
                new Dictionary<string, string?>(pattern.Metadata, StringComparer.OrdinalIgnoreCase));

        // Trailing jumps and trims disappear; End moves onto the last meaningful record.
        var newCount = lastMeaningful + 2;

        // The trimmed array keeps every record through lastMeaningful plus the relocated End.
        var cleaned = new float[newCount * StitchStride];
        Array.Copy(pattern.Stitches, cleaned, (lastMeaningful + 1) * StitchStride);
        var lastBase = lastMeaningful * StitchStride;
        cleaned[(newCount - 1) * StitchStride] = pattern.Stitches[lastBase];

        // End inherits the final stitched position.
        cleaned[(newCount - 1) * StitchStride + 1] = pattern.Stitches[lastBase + 1];
        cleaned[(newCount - 1) * StitchStride + 2] = (int)EmbroideryCommand.End;
        return new EmbroideryPattern(cleaned, newCount, threads,
            new Dictionary<string, string?>(pattern.Metadata, StringComparer.OrdinalIgnoreCase));
    }
}
