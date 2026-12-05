using Filee.Core.Settings;

namespace Filee.App.Services;

/// <summary>Portable package boundaries, distinct from the user data location or an installed copy.</summary>
internal sealed record UnixPortableUpdatePaths(string Root, string Application, string Executable, bool IsBundle)
{
    public static UnixPortableUpdatePaths Resolve(string executable, bool macOS)
    {
        var path = Path.GetFullPath(executable);
        var directory = Path.GetDirectoryName(path) ?? throw new InvalidDataException("Missing executable directory.");
        string application;
        string root;
        if (macOS)
        {
            var mac = new DirectoryInfo(directory);
            if (mac.Name != "MacOS" || mac.Parent?.Name != "Contents"
                || mac.Parent.Parent is not { } bundle || bundle.Name != "Filee.app" || bundle.Parent is null)
                throw new InvalidDataException("The portable executable must be inside Filee.app/Contents/MacOS.");
            application = bundle.FullName;
            root = bundle.Parent.FullName;
        }
        else
        {
            application = root = directory;
        }
        if (Path.GetFileName(path) != "Filee" || !File.Exists(path)
            || !File.Exists(Path.Combine(root, PortableMode.MarkerName)))
            throw new InvalidDataException("The target is not a marked Filee portable package.");

        RejectLinks(path);
        RejectLinks(Path.Combine(root, PortableMode.MarkerName));
        if (macOS && root.Split(Path.DirectorySeparatorChar).Any(p => p == "AppTranslocation"))
            throw new InvalidDataException("Move the portable copy out of App Translocation before updating.");
        return new(root, application, path, macOS);
    }

    /// <summary>Reject linked ancestors too: a plain-looking child must not redirect replacement elsewhere.</summary>
    internal static void RejectLinks(string path)
    {
        for (var entry = Path.GetFullPath(path); entry is not null; entry = Path.GetDirectoryName(entry))
            if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Portable update paths cannot contain symbolic links.");
    }
}
