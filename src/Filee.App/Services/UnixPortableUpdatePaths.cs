using Filee.Core.Settings;

namespace Filee.App.Services;

internal static class UnixPortableUpdatePaths
{
    internal static string ResolveRoot(string executable)
    {
        var path = Path.GetFullPath(executable);
        if (Path.GetFileName(path) != "Filee" || !File.Exists(path))
            throw new InvalidDataException("The target is missing the Filee executable.");

        var root = ResolveDirectory(Path.GetDirectoryName(path)!);
        var marker = new FileInfo(Path.Combine(root, PortableMode.MarkerName));
        if (!marker.Exists)
            throw new InvalidDataException("The target is not a marked Filee portable package.");

        RejectLink(marker);
        RejectLink(new FileInfo(Path.Combine(root, "Filee")));
        return root;
    }

    internal static string ResolveDirectory(string path)
    {
        var directory = new DirectoryInfo(path);
        RejectLink(directory);
        return Canonicalize(directory);

        static string Canonicalize(DirectoryInfo entry)
        {
            if (entry.Parent is not { } parent)
                return entry.FullName;

            var resolved = new DirectoryInfo(Path.Combine(Canonicalize(parent), entry.Name));
            return resolved.ResolveLinkTarget(returnFinalTarget: true) is DirectoryInfo target
                ? Canonicalize(target)
                : resolved.FullName;
        }
    }

    internal static void RejectLink(FileSystemInfo entry)
    {
        if (entry.LinkTarget is not null)
            throw new InvalidDataException($"Portable update cannot replace symbolic link '{entry.FullName}'.");
    }
}
