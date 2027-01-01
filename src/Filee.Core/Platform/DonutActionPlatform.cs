// Platform contracts for the no-conversion donut actions (#857): AirDrop / Share, Copy path, Open in Terminal.

namespace Filee.Core.Platform;

/// <summary>Opens the system's AirDrop sharing service for files.</summary>
public interface IAirDropService
{
    /// <summary>
    /// Localization key saying why AirDrop can't share <paramref name="paths"/>, or null when it can. An empty
    /// <paramref name="paths"/> asks about general AirDrop support on this computer (used by the toolbar palette).
    /// </summary>
    string? UnavailableReason(IReadOnlyList<string> paths);

    /// <summary>Shows the AirDrop picker for existing <paramref name="paths"/>; false with an English error detail when it failed.</summary>
    bool TryShare(IReadOnlyList<string> paths, out string? error);
}

/// <summary>AirDrop on every OS but macOS, where NSSharingService provides it.</summary>
public sealed class UnsupportedAirDropService : IAirDropService
{
    public const string MacOsOnlyReasonKey = "action.airdrop_macos_only";

    public string? UnavailableReason(IReadOnlyList<string> paths) => MacOsOnlyReasonKey;

    public bool TryShare(IReadOnlyList<string> paths, out string? error)
    {
        error = MacOsOnlyReasonKey;
        return false;
    }
}

/// <summary>Puts plain text on the system clipboard (used by Copy path).</summary>
public interface ITextClipboard
{
    /// <summary>Whether this platform has a clipboard that can take text.</summary>
    bool IsAvailable => true;

    /// <summary>Writes <paramref name="text"/> to the clipboard; false when the system refused it.</summary>
    bool SetText(string text);
}

/// <summary>A terminal command ready to be started in a folder: never passed through a shell.</summary>
/// <param name="Program">Full path or name of the terminal executable.</param>
/// <param name="Arguments">Arguments passed directly to the process, without shell quoting.</param>
/// <param name="WorkingDirectory">The folder the terminal opens in.</param>
public sealed record TerminalLaunch(string Program, IReadOnlyList<string> Arguments, string WorkingDirectory);

/// <summary>Finds and starts a terminal in a folder.</summary>
public interface ITerminalLauncher
{
    /// <summary>Localization key saying why no terminal can be opened, or null when one is available.</summary>
    string? UnavailableReason(string? preferredTerminal = null);

    /// <summary>Builds the command for <paramref name="folder"/>, or null when no terminal was found.</summary>
    TerminalLaunch? Find(string folder, string? preferredTerminal = null);

    /// <summary>Starts <paramref name="launch"/>; false with an English error detail when the system refused it.</summary>
    bool Start(TerminalLaunch launch, out string? error);
}
