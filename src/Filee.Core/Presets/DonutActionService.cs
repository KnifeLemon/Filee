// Runs the built-in no-conversion donut actions (#857) against real files, behind mockable platform services.

using System.Runtime.InteropServices;
using Filee.Core.Platform;

namespace Filee.Core.Presets;

/// <summary>Outcome of a donut action: a localization key for the toast and, for Copy path, a count for "{0} paths".</summary>
public sealed record DonutActionOutcome(bool Succeeded, string? MessageKey = null, int Count = 0, string? Detail = null)
{
    public static DonutActionOutcome Ok(string? messageKey = null, int count = 0) => new(true, messageKey, count);
    public static DonutActionOutcome Fail(string messageKey, string? detail = null) => new(false, messageKey, 0, detail);
}

/// <summary>
/// Coordinates AirDrop / Share, Copy path and Open in Terminal for the files on the donut. Every OS dependency is
/// injected, so the rules can be tested with real files and platform mocks on any machine.
/// </summary>
public sealed class DonutActionService(
    IAirDropService airDrop,
    ITextClipboard clipboard,
    ITerminalLauncher terminal,
    Func<OSPlatform>? os = null,
    Func<string, bool>? exists = null)
{
    private readonly Func<OSPlatform> _os = os ?? (() =>
        OperatingSystem.IsWindows() ? OSPlatform.Windows
        : OperatingSystem.IsMacOS() ? OSPlatform.OSX
        : OperatingSystem.IsLinux() ? OSPlatform.Linux
        : OSPlatform.Create("OTHER"));

    private readonly Func<string, bool> _exists = exists ?? (path => File.Exists(path) || Directory.Exists(path));

    /// <summary>Why the action's slice is greyed out for <paramref name="paths"/>, or null when it can run.
    /// An empty <paramref name="paths"/> asks about general support (the toolbar editor's palette).</summary>
    public string? UnavailableReason(Preset preset, IReadOnlyList<string> paths, string? preferredTerminal = null)
    {
        if (!preset.IsAction)
            return null;
        var existing = paths.Where(_exists).ToList();
        return preset.Id switch
        {
            Preset.AirDropShareId when paths.Count == 0 => airDrop.UnavailableReason([]),
            Preset.AirDropShareId => existing.Count == 0 ? "action.no_files" : airDrop.UnavailableReason(existing),
            Preset.CopyPathId => !clipboard.IsAvailable ? "action.copy_path_failed"
                : paths.Count > 0 && existing.Count == 0 ? "action.no_files" : null,
            Preset.OpenTerminalId => terminal.UnavailableReason(preferredTerminal) ??
                (paths.Count > 0 && existing.Count == 0 ? "action.no_files" : null),
            _ => "action.unknown",
        };
    }

    /// <summary>Runs <paramref name="preset"/> on the existing files among <paramref name="paths"/>, in order.</summary>
    public DonutActionOutcome Run(Preset preset, IReadOnlyList<string> paths, string? preferredTerminal = null)
    {
        if (!preset.IsAction)
            return DonutActionOutcome.Fail("action.unknown");
        var existing = paths.Where(_exists).Distinct(FileSystemPaths.Comparer).ToList();
        if (existing.Count == 0)
            return DonutActionOutcome.Fail("action.no_files");
        if (UnavailableReason(preset, existing, preferredTerminal) is { } reason)
            return DonutActionOutcome.Fail(reason);

        switch (preset.Id)
        {
            case Preset.AirDropShareId:
                return airDrop.TryShare(existing, out var shareError)
                    ? DonutActionOutcome.Ok()
                    : DonutActionOutcome.Fail("action.airdrop_failed", shareError);
            case Preset.CopyPathId:
                if (!DonutActions.TryFormatPaths(existing, _os(), out var text, out var count))
                    return DonutActionOutcome.Fail("action.path_contains_newline");
                return clipboard.SetText(text)
                    ? DonutActionOutcome.Ok("action.copied_paths", count)
                    : DonutActionOutcome.Fail("action.copy_path_failed");
            case Preset.OpenTerminalId:
                var folder = DonutActions.TerminalFolder(existing);
                if (folder is null)
                    return DonutActionOutcome.Fail("action.no_files");
                var launch = terminal.Find(folder, preferredTerminal);
                if (launch is null)
                    return DonutActionOutcome.Fail(string.IsNullOrWhiteSpace(preferredTerminal) ? "action.no_terminal" : "action.terminal_configured_missing");
                return terminal.Start(launch, out var terminalError)
                    ? DonutActionOutcome.Ok()
                    : DonutActionOutcome.Fail("action.terminal_failed", terminalError);
            default:
                return DonutActionOutcome.Fail("action.unknown");
        }
    }
}
