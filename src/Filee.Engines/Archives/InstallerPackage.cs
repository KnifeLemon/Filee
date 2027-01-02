// Extracts the files packed inside Windows installer programs (.exe) without running them: Inno Setup in this file's
// reader, NSIS and 7-Zip/ZIP/CAB self-extractors through Filee's bundled 7-Zip.

using Filee.Core.Conversion;
using Filee.Core.Formats;
using Microsoft.Extensions.Logging;

namespace Filee.Engines.Archives;

/// <summary>Unpacks the payload of Windows installer programs without executing anything.</summary>
internal static class InstallerPackage
{
    public static async Task ExtractAsync(
        string exePath,
        string targetDirectory,
        SevenZip? sevenZip,
        string scratchRoot,
        Func<string, long>? streamLimit,
        ILogger? logger,
        string? password,
        CancellationToken cancellationToken)
    {
        var kind = InstallerFormat.Detect(exePath);
        if (kind == InstallerKind.None)
            throw new ConversionRefusedException("error.installer_unreadable");
        if (kind == InstallerKind.Inno)
        {
            await Task.Run(() => InnoPackage.Extract(exePath, targetDirectory, scratchRoot, streamLimit, logger, cancellationToken),
                cancellationToken);
            return;
        }
        var tool = sevenZip ?? throw new InvalidOperationException("7-Zip was not found (engines/7zip).");
        var type = kind switch
        {
            InstallerKind.Nsis => "nsis",
            InstallerKind.SevenZip => "7z",
            InstallerKind.Zip => "zip",
            InstallerKind.Cab => "cab",
            _ => throw new ConversionRefusedException("error.installer_unreadable"),
        };
        var name = Path.GetFileName(exePath);
        var entries = await tool.ListAsync(exePath, cancellationToken, password, type);
        ArchiveSafety.CheckListing(entries, name, targetDirectory, hasPassword: password is not null);
        var links = entries.Where(e => e.IsSymbolicLink).Select(e => e.Path).ToList();
        await tool.ExtractAsync(exePath, targetDirectory, links, scratchRoot, cancellationToken, password, type);
    }
}
