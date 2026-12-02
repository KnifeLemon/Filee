// Win32 functions Setup calls (source-generated P/Invoke, trim- and AOT-safe).

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace Filee.Setup.Platform;

[SupportedOSPlatform("windows")]
internal static partial class NativeMethods
{
    public const uint MOVEFILE_DELAY_UNTIL_REBOOT = 0x4;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint TOKEN_DUPLICATE = 0x0002;
    private const uint TOKEN_ASSIGN_PRIMARY = 0x0001;
    private const uint TOKEN_ADJUST_DEFAULT = 0x0080;
    private const uint TOKEN_ADJUST_SESSIONID = 0x0100;
    private const int TokenElevation = 20;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;
    private const uint WAIT_OBJECT_0 = 0;
    private const int HWND_BROADCAST = 0xFFFF;
    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    public const uint MB_OK = 0x0;
    public const uint MB_YESNO = 0x4;
    public const uint MB_ICONERROR = 0x10;
    public const uint MB_ICONQUESTION = 0x20;
    public const uint MB_ICONWARNING = 0x30;
    public const uint MB_ICONINFORMATION = 0x40;
    public const uint MB_SETFOREGROUND = 0x10000;
    public const int IDYES = 6;

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool MoveFileEx(string existing, string? replacement, uint flags);

    private const uint SEM_FAILCRITICALERRORS = 0x0001;
    private const uint SEM_NOOPENFILEERRORBOX = 0x8000;

    [LibraryImport("kernel32.dll")]
    private static partial uint SetErrorMode(uint mode);

    /// <summary>No system error boxes (a missing drive, a program that can't start): Setup reports problems itself.</summary>
    public static void QuietErrors() => SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOOPENFILEERRORBOX);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageName(nint process, uint flags, char* name, ref uint size);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(nint process, uint access, out nint token);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetTokenInformation(nint token, int infoClass, void* info, uint length, out uint returned);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DuplicateTokenEx(nint token, uint access, nint attributes, int level, int type, out nint newToken);

    [LibraryImport("advapi32.dll", EntryPoint = "CreateProcessWithTokenW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CreateProcessWithToken(nint token, uint logonFlags, string? application, char* commandLine,
        uint creationFlags, nint environment, string? currentDirectory, StartupInfo* startupInfo, ProcessInformation* processInformation);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial uint WaitForSingleObject(nint handle, uint milliseconds);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(nint process, out uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TerminateProcess(nint process, uint exitCode);

    [LibraryImport("user32.dll")]
    private static partial nint GetShellWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SendMessageTimeout(nint window, uint message, nint wParam, string lParam, uint flags, uint timeout, out nint result);

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int MessageBox(nint owner, string text, string caption, uint type);

    [LibraryImport("kernel32.dll", EntryPoint = "GetUserDefaultLocaleName", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int GetUserDefaultLocaleName(char* name, int length);

    [LibraryImport("kernel32.dll")]
    private static partial ushort GetUserDefaultUILanguage();

    [LibraryImport("kernel32.dll", EntryPoint = "LCIDToLocaleName")]
    private static unsafe partial int LCIDToLocaleName(uint locale, char* name, int length, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved;
        public nint Desktop;
        public nint Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2;
        public nint Reserved3, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public nint Process;
        public nint Thread;
        public int ProcessId;
        public int ThreadId;
    }

    /// <summary>The full path of a process's program, or null when it can't be read.</summary>
    public static unsafe string? ImagePathOf(int processId)
    {
        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)processId);
        if (process == 0)
            return null;
        try
        {
            var buffer = stackalloc char[4096];
            uint size = 4096;
            return QueryFullProcessImageName(process, 0, buffer, ref size) ? new string(buffer, 0, (int)size) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    /// <summary>True when this process has administrator rights (an elevated token).</summary>
    public static unsafe bool IsElevated()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out var token))
            return false;
        try
        {
            uint elevated = 0;
            return GetTokenInformation(token, TokenElevation, &elevated, sizeof(uint), out _) && elevated != 0;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    /// <summary>
    /// Starts a program with Explorer's rights: with the token of the desktop's process (the signed-in user, not
    /// elevated). For an elevated Setup that nobody unelevated started (run "as administrator", a package manager).
    /// </summary>
    public static bool StartAsShellUser(string executable, string arguments, string workingFolder, out string? error)
    {
        if (!CreateAsShellUser(executable, arguments, workingFolder, out var process, out error))
            return false;
        CloseHandle(process);
        return true;
    }

    /// <summary>
    /// Like <see cref="StartAsShellUser"/>, and waits: false when it could not be started. A program that takes longer
    /// than <paramref name="timeout"/> is ended and has exit code -1.
    /// </summary>
    public static bool RunAsShellUser(string executable, string arguments, string workingFolder, TimeSpan timeout, out int exitCode, out string? error)
    {
        exitCode = -1;
        if (!CreateAsShellUser(executable, arguments, workingFolder, out var process, out error))
            return false;
        try
        {
            if (WaitForSingleObject(process, (uint)timeout.TotalMilliseconds) != WAIT_OBJECT_0)
            {
                error = $"It did not finish within {timeout.TotalSeconds:0} s";
                TerminateProcess(process, 1);
                WaitForSingleObject(process, 5000);
            }
            else if (GetExitCodeProcess(process, out var code))
            {
                exitCode = (int)code;
            }
            return true;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    /// <summary>
    /// Whether this program runs as the account of the desktop's process, whatever its rights; false when that can't be
    /// told. Compares the accounts' SIDs: names can be the same in a domain and on this PC.
    /// </summary>
    public static bool IsShellUser()
    {
        var shell = OpenShellProcess(out _);
        if (shell == 0)
            return false;
        nint token = 0;
        try
        {
            if (!OpenProcessToken(shell, TOKEN_QUERY, out token))
                return false;
            using var theirs = new WindowsIdentity(token);
            using var mine = WindowsIdentity.GetCurrent();
            return theirs.User == mine.User;
        }
        catch (Exception ex) when (ex is ArgumentException or System.Security.SecurityException)
        {
            return false;
        }
        finally
        {
            if (token != 0)
                CloseHandle(token);
            CloseHandle(shell);
        }
    }

    /// <summary>The process of the Explorer desktop, or 0 with the reason.</summary>
    private static nint OpenShellProcess(out string? error)
    {
        error = null;
        var desktop = GetShellWindow();
        if (desktop == 0 || GetWindowThreadProcessId(desktop, out var shellId) == 0 || shellId == 0)
        {
            error = "There is no Explorer desktop.";
            return 0;
        }
        var shell = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, shellId);
        if (shell == 0)
            error = $"OpenProcess: {Marshal.GetLastPInvokeError()}";
        return shell;
    }

    private static unsafe bool CreateAsShellUser(string executable, string arguments, string workingFolder, out nint process, out string? error)
    {
        process = 0;
        var shell = OpenShellProcess(out error);
        if (shell == 0)
            return false;
        nint shellToken = 0, token = 0;
        try
        {
            if (!OpenProcessToken(shell, TOKEN_DUPLICATE, out shellToken)
                || !DuplicateTokenEx(shellToken, TOKEN_QUERY | TOKEN_ASSIGN_PRIMARY | TOKEN_DUPLICATE | TOKEN_ADJUST_DEFAULT | TOKEN_ADJUST_SESSIONID,
                    0, SecurityImpersonation, TokenPrimary, out token))
            {
                error = $"Token: {Marshal.GetLastPInvokeError()}";
                return false;
            }
            var commandLine = (SetupOptions.Quote(executable) + " " + arguments).TrimEnd() + "\0";
            var startup = new StartupInfo { Size = sizeof(StartupInfo) };
            ProcessInformation info;
            fixed (char* line = commandLine)
            {
                if (!CreateProcessWithToken(token, 0, executable, line, 0, 0, workingFolder, &startup, &info))
                {
                    error = $"CreateProcessWithTokenW: {Marshal.GetLastPInvokeError()}";
                    return false;
                }
            }
            CloseHandle(info.Thread);
            process = info.Process;
            return true;
        }
        finally
        {
            if (token != 0)
                CloseHandle(token);
            if (shellToken != 0)
                CloseHandle(shellToken);
            CloseHandle(shell);
        }
    }

    public static void BroadcastEnvironmentChange() =>
        SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, 0, "Environment", SMTO_ABORTIFHUNG, 5000, out _);

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public nint SecurityDescriptor;
        public int InheritHandle;
    }

    [LibraryImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ConvertStringSecurityDescriptorToSecurityDescriptor(string sddl, uint revision, out nint descriptor, nint size);

    [LibraryImport("kernel32.dll", EntryPoint = "CreateDirectoryW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CreateDirectory(string path, SecurityAttributes* attributes);

    [LibraryImport("kernel32.dll")]
    private static partial nint LocalFree(nint memory);

    /// <summary>
    /// Creates a new folder, with the security of <paramref name="sddl"/> from the start when given (else the inherited
    /// one). Unlike Directory.CreateDirectory it fails when something is there already, so the folder is always this
    /// process's own and never one somebody else made first.
    /// </summary>
    /// <exception cref="Win32Exception">The folder exists or can't be created.</exception>
    public static unsafe void CreateNewFolder(string path, string? sddl)
    {
        nint descriptor = 0;
        if (sddl is not null && !ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out descriptor, 0))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            var attributes = new SecurityAttributes { Length = sizeof(SecurityAttributes), SecurityDescriptor = descriptor };
            if (!CreateDirectory(path, sddl is null ? null : &attributes))
            {
                var error = Marshal.GetLastPInvokeError();
                throw new Win32Exception(error, $"Could not create {path}: {new Win32Exception(error).Message}");
            }
        }
        finally
        {
            if (descriptor != 0)
                LocalFree(descriptor);
        }
    }

    /// <summary>The Windows display language, e.g. "ko-KR" (with InvariantGlobalization .NET can't tell).</summary>
    public static unsafe string UiLanguage()
    {
        var buffer = stackalloc char[85];
        var length = LCIDToLocaleName(GetUserDefaultUILanguage(), buffer, 85, 0);
        if (length > 1)
            return new string(buffer, 0, length - 1);
        length = GetUserDefaultLocaleName(buffer, 85);
        return length > 1 ? new string(buffer, 0, length - 1) : "en-US";
    }

    // ───────────────────────── Folders only administrators can change (ElevatedCopy) ─────────────────────────

    public const uint FILE_WRITE_DATA = 0x0002;
    public const uint FILE_ADD_FILE = 0x0002;
    public const uint FILE_APPEND_DATA = 0x0004;
    public const uint FILE_ADD_SUBDIRECTORY = 0x0004;
    public const uint FILE_DELETE_CHILD = 0x0040;
    public const uint DELETE = 0x00010000;
    public const uint WRITE_DAC = 0x00040000;
    public const uint WRITE_OWNER = 0x00080000;
    private const uint READ_CONTROL = 0x00020000;
    private const uint SYNCHRONIZE = 0x00100000;
    private const uint FILE_LIST_DIRECTORY = 0x0001;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x1;
    private const uint FILE_SHARE_WRITE = 0x2;
    private const uint FILE_SHARE_DELETE = 0x4;
    private const uint CREATE_NEW = 1;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_ATTRIBUTE_NORMAL = 0x80;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const uint DACL_SECURITY_INFORMATION = 0x4;
    private const uint PROTECTED_DACL_SECURITY_INFORMATION = 0x80000000;
    private const int ERROR_ACCESS_DENIED = 5;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial nint CreateFile(string path, uint access, uint share, SecurityAttributes* attributes, uint disposition, uint flags, nint template);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetKernelObjectSecurity(nint handle, uint information, nint descriptor);

    /// <summary>Runs <paramref name="use"/> with the security descriptor <paramref name="sddl"/> stands for.</summary>
    private static T WithDescriptor<T>(string sddl, Func<nint, T> use)
    {
        if (!ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, out var descriptor, 0))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            return use(descriptor);
        }
        finally
        {
            LocalFree(descriptor);
        }
    }

    /// <summary>
    /// Opens a folder to change its rights. The handle doesn't share deleting, so nobody can rename or delete the folder
    /// while it is open.
    /// </summary>
    /// <exception cref="Win32Exception">The folder can't be opened so.</exception>
    public static unsafe Microsoft.Win32.SafeHandles.SafeFileHandle OpenFolderToSecure(string path)
    {
        var handle = CreateFile(path, WRITE_DAC | READ_CONTROL | FILE_LIST_DIRECTORY | SYNCHRONIZE, FILE_SHARE_READ | FILE_SHARE_WRITE,
            (SecurityAttributes*)null, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, 0);
        if (handle == -1)
        {
            var error = Marshal.GetLastPInvokeError();
            throw new Win32Exception(error, $"Could not open {path}: {new Win32Exception(error).Message}");
        }
        return new Microsoft.Win32.SafeHandles.SafeFileHandle(handle, ownsHandle: true);
    }

    /// <summary>
    /// Creates a new file with the security of <paramref name="sddl"/>, open for writing (granted to its creator whatever
    /// the rights say) and shared for reading only.
    /// </summary>
    /// <exception cref="Win32Exception">The file exists or can't be created.</exception>
    public static unsafe Microsoft.Win32.SafeHandles.SafeFileHandle CreateNewFile(string path, string sddl) => WithDescriptor(sddl, descriptor =>
    {
        var attributes = new SecurityAttributes { Length = sizeof(SecurityAttributes), SecurityDescriptor = descriptor };
        var handle = CreateFile(path, GENERIC_WRITE, FILE_SHARE_READ, &attributes, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, 0);
        if (handle == -1)
        {
            var error = Marshal.GetLastPInvokeError();
            throw new Win32Exception(error, $"Could not create {path}: {new Win32Exception(error).Message}");
        }
        return new Microsoft.Win32.SafeHandles.SafeFileHandle(handle, ownsHandle: true);
    });

    /// <summary>Gives what <paramref name="handle"/> is open on the rights of <paramref name="sddl"/> (nothing inherited).</summary>
    /// <exception cref="Win32Exception">The rights can't be changed.</exception>
    public static void SetRights(Microsoft.Win32.SafeHandles.SafeFileHandle handle, string sddl) => WithDescriptor(sddl, descriptor =>
    {
        if (!SetKernelObjectSecurity(handle.DangerousGetHandle(), DACL_SECURITY_INFORMATION | PROTECTED_DACL_SECURITY_INFORMATION, descriptor))
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        GC.KeepAlive(handle);
        return true;
    });

    /// <summary>
    /// Whether this process may open <paramref name="path"/> (a file or folder, a link itself rather than what it points
    /// to) for <paramref name="access"/>. Only a refusal for lack of rights counts as no; anything else (the path is in
    /// use or missing) counts as yes, to be safe.
    /// </summary>
    public static unsafe bool CanOpen(string path, uint access)
    {
        var handle = CreateFile(path, access, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, (SecurityAttributes*)null, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, 0);
        if (handle == -1)
            return Marshal.GetLastPInvokeError() != ERROR_ACCESS_DENIED;
        CloseHandle(handle);
        return true;
    }

}
