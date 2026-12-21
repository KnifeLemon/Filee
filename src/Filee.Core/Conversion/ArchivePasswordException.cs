// Kept for ArchiveSafety: an archive that needs a password fails with this instead of unpacking.

namespace Filee.Core.Conversion;

/// <summary>An archive could not be opened because it needs a password (or the password was wrong).</summary>
public sealed class ArchivePasswordException(string message, bool wrongPassword) : IOException(message)
{
    public bool WrongPassword { get; } = wrongPassword;
}
