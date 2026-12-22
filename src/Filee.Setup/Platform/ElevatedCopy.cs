// Where the Setup that gets administrator rights starts from. An install for all users starts Setup again with them
// (Program.RunElevated), and .NET looks for some of Windows' own libraries in the folder of the program first: for its
// own calls too, which NativeLibraries can't redirect (kernel32, ntdll, ole32 and shell32 among them, some before Main
// runs). A library another program of the user's had put next to Setup.exe in Downloads, or in %TEMP%\Filee-update,
// would then run with administrator rights. So the elevated Setup never starts from a folder the signed-in user can
// change: when Setup.exe sits in one, the unelevated Setup copies it into a new folder only administrators can change
// and asks for administrator rights for the copy. (Setup that is already in such a folder, like uninstall.exe in an
// install for all users, starts as it is.)
//
// The new folder is made by the signed-in user under a new GUID in %SystemRoot%\Temp, where standard users may create
// folders but can neither list nor rename or delete what is in it (ProgramData, where they can list it, is the second
// choice). While the copy's file is created the folder's owner, the user, may add files to it; right after that its
// rights become Program.AdminOnlyFolder's, which leave the owner only reading: the OWNER RIGHTS entry takes away what an
// owner may otherwise always do, change the rights. Then the folder is checked: nothing but the copy may be in it, and
// the user may neither add to it, rename it, change its rights nor change the copy. The folder stays open without delete
// sharing, and the copy without write sharing, until the elevated Setup has ended. The elevated Setup deletes its copy
// and the folder when it ends; the unelevated one deletes the copy too (its owner may), so a declined prompt leaves only
// the empty folder.
//
// This is about libraries put there beforehand: by a download that landed in Downloads, or by a program that has run
// before. A program of the user's that runs at the same time as Setup can do whatever Setup can, also start a copy of
// Setup.exe with administrator rights from a folder of its own; only a Setup.exe that loads nothing from its own folder
// (a native one) would make that pointless.

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Filee.Setup.Platform;

/// <summary>A copy of Setup in a new folder that only administrators can change, to start with administrator rights.</summary>
[SupportedOSPlatform("windows")]
internal sealed class ElevatedCopy : IDisposable
{
    /// <summary>The name of a copy's folder, followed by a new GUID.</summary>
    internal const string FolderPrefix = "Filee-Setup-";

    /// <summary>
    /// The folder's rights while the copy's file is created: SYSTEM and administrators may do anything; its owner may
    /// read it, add files to it and change these rights, for this folder only. (An OWNER RIGHTS entry that is passed on,
    /// as in <see cref="Program.AdminOnlyFolder"/>, keeps the owner from adding anything.)
    /// </summary>
    internal const string MakingFolder = "D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;;0x1600ab;;;OW)";

    /// <summary>
    /// The copy's rights: SYSTEM and administrators may change it; its owner may read it, and the signed-in user delete
    /// it, which plants nothing (the prompt then finds no file). (Windows leaves deleting out of an OWNER RIGHTS entry.)
    /// </summary>
    internal static string CopyRights() =>
        $"D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;0x1200a9;;;OW)(A;;SD;;;{System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value})";

    private readonly SafeFileHandle _folder;
    private readonly FileStream _held;

    private ElevatedCopy(string exe, SafeFileHandle folder, FileStream held)
    {
        Exe = exe;
        _folder = folder;
        _held = held;
    }

    /// <summary>The copy to start.</summary>
    public string Exe { get; }

    /// <summary>
    /// Whether another program of the signed-in user could put a library next to <paramref name="exe"/>: it may add files
    /// to its folder, or rename that folder or one above it away and put another in its place.
    /// </summary>
    public static bool InChangeableFolder(string exe) => CanAddOrSwap(Path.GetDirectoryName(Path.GetFullPath(exe))!);

    internal static bool CanAddOrSwap(string folder) => NativeMethods.CanOpen(folder, NativeMethods.FILE_ADD_FILE) || CanBeRenamed(folder);

    /// <summary>Whether this user may rename <paramref name="folder"/> or a folder above it.</summary>
    internal static bool CanBeRenamed(string folder)
    {
        var at = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        while (Path.GetDirectoryName(at) is { } parent)
        {
            if (NativeMethods.CanOpen(at, NativeMethods.DELETE) || NativeMethods.CanOpen(parent, NativeMethods.FILE_DELETE_CHILD))
                return true;
            at = parent;
        }
        return false;
    }

    /// <summary>The folders a copy may go into, in this order.</summary>
    public static IReadOnlyList<string> Parents(SetupPaths paths) =>
    [
        paths.SystemTemp,
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolderOption.DoNotVerify),
    ];

    /// <summary>Copies <paramref name="exe"/> into a new folder in the first of <paramref name="parents"/> that allows it.</summary>
    /// <exception cref="InvalidOperationException">None does.</exception>
    public static ElevatedCopy Make(string exe, IEnumerable<string> parents, SetupLog log)
    {
        foreach (var parent in parents)
        {
            try
            {
                if (!Directory.Exists(parent))
                    continue;
                if (CanBeRenamed(parent))
                {
                    log.Warn($"No copy for administrator rights in {parent}: this user may rename it or a folder above it");
                    continue;
                }
                return In(parent, exe, log);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
            {
                log.Warn($"No copy for administrator rights in {parent}: {ex.Message}");
            }
        }
        throw new InvalidOperationException(
            "Setup found no folder that only administrators can change to start from with administrator rights. "
            + "Install Filee for this user only, or start Setup from a folder only administrators can change.");
    }

    /// <summary>Copies <paramref name="exe"/> into a new folder in <paramref name="parent"/> and checks the result.</summary>
    /// <exception cref="IOException">The folder or the copy could be changed by this user after all.</exception>
    internal static ElevatedCopy In(string parent, string exe, SetupLog log)
    {
        var folder = Path.Combine(parent, FolderPrefix + Guid.NewGuid().ToString("N"));
        NativeMethods.CreateNewFolder(folder, MakingFolder);
        var handle = NativeMethods.OpenFolderToSecure(folder);
        var copy = Path.Combine(folder, Path.GetFileName(exe));
        try
        {
            using (var source = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var target = new FileStream(NativeMethods.CreateNewFile(copy, CopyRights()), FileAccess.Write))
            {
                // Closed to all but administrators as soon as the copy's file is there, before it is written.
                NativeMethods.SetRights(handle, Program.AdminOnlyFolder);
                source.CopyTo(target);
            }
            Check(folder, copy);
            var held = new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read);
            log.Info($"Starts with administrator rights from {copy}");
            return new ElevatedCopy(copy, handle, held);
        }
        catch
        {
            handle.Dispose();
            TryDelete(copy);
            throw;
        }
    }

    /// <summary>Nothing but the copy is in the folder, and this user can change neither.</summary>
    private static void Check(string folder, string copy)
    {
        var entries = Directory.EnumerateFileSystemEntries(folder).ToList();
        if (entries.Count != 1 || !string.Equals(entries[0], copy, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Something else came into {folder} while Setup copied itself there");
        (string Path, uint Access, string What)[] denied =
        [
            (folder, NativeMethods.FILE_ADD_FILE, "add files to"),
            (folder, NativeMethods.FILE_ADD_SUBDIRECTORY, "add folders to"),
            (folder, NativeMethods.DELETE, "rename or delete"),
            (folder, NativeMethods.WRITE_DAC, "change the rights of"),
            (folder, NativeMethods.WRITE_OWNER, "take over"),
            (copy, NativeMethods.FILE_WRITE_DATA | NativeMethods.FILE_APPEND_DATA, "change"),
            (copy, NativeMethods.WRITE_DAC, "change the rights of"),
            (copy, NativeMethods.WRITE_OWNER, "take over"),
        ];
        foreach (var (path, access, what) in denied)
        {
            if (NativeMethods.CanOpen(path, access))
                throw new IOException($"This user could {what} {path}");
        }
    }

    /// <summary>True for a copy <see cref="Make"/> made: in a folder named so, right in one of <paramref name="parents"/>.</summary>
    public static bool IsCopy(string exe, IEnumerable<string> parents)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(exe));
        if (folder is null || !Path.GetFileName(folder).StartsWith(FolderPrefix, StringComparison.OrdinalIgnoreCase))
            return false;
        var parent = Path.GetDirectoryName(folder);
        return parents.Any(p => string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)), parent, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Deletes the copy this elevated Setup runs from, and its folder once empty, when the process has ended (and at the
    /// next restart, to be sure). Nothing below the folder is followed: only the file and the folder itself are named.
    /// </summary>
    public static void RemoveAfterExit(string exe, SetupLog log)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(exe))!;
        NativeMethods.MoveFileEx(exe, null, NativeMethods.MOVEFILE_DELAY_UNTIL_REBOOT);
        NativeMethods.MoveFileEx(folder, null, NativeMethods.MOVEFILE_DELAY_UNTIL_REBOOT);
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                $"/d /c ping -n 4 127.0.0.1 >nul & del /f /q \"{exe}\" & rd \"{folder}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Environment.SystemDirectory,
            });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            log.Warn($"Could not clean up {folder}: {ex.Message}");
        }
    }

    /// <summary>Lets go of the folder and the copy, and deletes the copy when the elevated Setup no longer runs from it.</summary>
    public void Dispose()
    {
        _held.Dispose();
        _folder.Dispose();
        TryDelete(Exe);
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // In use by the elevated Setup, which deletes it itself.
        }
    }
}
