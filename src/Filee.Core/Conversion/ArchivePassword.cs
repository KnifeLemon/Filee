// The password of an encrypted archive (#1791): asked while the job runs, kept on the job in memory only, never on
// the preset (presets go into history and exports), never in a message or the log.

namespace Filee.Core.Conversion;

/// <summary>A password typed for an encrypted archive. Shows as "(hidden)" wherever it is printed, a record's text included.</summary>
public sealed class ArchivePassword(string value)
{
    public string Value { get; } = value;

    public override string ToString() => "(hidden)";
}

/// <summary>What the password window is told: which archive, and whether the password just tried was wrong.</summary>
public sealed record ArchivePasswordRequest(string ArchivePath, bool WrongPassword);

/// <summary>
/// An archive needs a password: none was given (<see cref="WrongPassword"/> false), or the one given doesn't open it.
/// A file that isn't asked about fails with its message, like other archive errors.
/// </summary>
public sealed class ArchivePasswordException(string message, bool wrongPassword) : IOException(message)
{
    public bool WrongPassword { get; } = wrongPassword;
}
