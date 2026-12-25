// "Clean up PDF" on a signed PDF (#2091): cleaning changes the file, which breaks its digital signatures, so the user
// is asked before the PDFs dropped on such a preset are cleaned. Which drops ask, and the preset as it runs once the
// user has answered. Watch folders and the command line can't ask: there a signed PDF is refused
// (error.pdf_clean_signed).

namespace Filee.Core.Presets;

public static class AskedSignatures
{
    /// <summary>The preset cleans up the PDFs it writes (<see cref="PdfOptions.CleanUp"/>), so signed ones are asked about.</summary>
    public static bool Asks(Preset preset) =>
        preset.Pdf.CleanUp && preset.TargetFormat == "pdf" && !preset.IsGroup && !preset.IsTool;

    /// <summary>
    /// The preset as it runs for signed PDFs the user agreed to clean: their signatures go too. A copy; the saved preset
    /// is left alone, and the answer is never saved with it (<see cref="PdfOptions.RemoveSignatures"/>).
    /// </summary>
    public static Preset Agreed(Preset preset)
    {
        var copy = preset.Clone();
        copy.Pdf.RemoveSignatures = true;
        return copy;
    }
}
