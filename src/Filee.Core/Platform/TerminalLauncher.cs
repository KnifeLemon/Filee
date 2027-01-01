// Finds and starts the user's terminal for "Open in Terminal" (#857), without going through a shell.

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Filee.Core.Platform;

/// <summary>
/// Starts a terminal in a folder. Windows uses Windows Terminal when present, else PowerShell; macOS uses Terminal via
/// <c>open</c>; Linux tries the common terminals in order. A configured terminal (Settings → General) wins on every OS.
/// All arguments go through <see cref="ProcessStartInfo.ArgumentList"/>, never a shell command line.
/// </summary>
public sealed class TerminalLauncher(
    Func<string, bool>? exists = null,
    Action<ProcessStartInfo>? start = null,
    OSPlatform? os = null,
    Func<string, string?>? resolve = null) : ITerminalLauncher
{
    /// <summary>Linux terminals in the agreed order (#857).</summary>
    public static readonly string[] LinuxTerminals =
        ["x-terminal-emulator", "gnome-terminal", "konsole", "xfce4-terminal", "kitty", "alacritty", "xterm"];

    private readonly Func<string, bool> _exists = exists ?? File.Exists;
    private readonly Action<ProcessStartInfo> _start = start ?? DefaultStart;
    private readonly OSPlatform _os = os ?? CurrentOs();
    private readonly Func<string, string?>? _resolve = resolve;

    private static OSPlatform CurrentOs() =>
        OperatingSystem.IsWindows() ? OSPlatform.Windows
        : OperatingSystem.IsMacOS() ? OSPlatform.OSX
        : OperatingSystem.IsLinux() ? OSPlatform.Linux
        : OSPlatform.Create("OTHER");

    public string? UnavailableReason(string? preferredTerminal = null) =>
        Find(Directory.GetCurrentDirectory(), preferredTerminal) is null
            ? string.IsNullOrWhiteSpace(preferredTerminal) ? "action.no_terminal" : "action.terminal_configured_missing"
            : null;

    public TerminalLaunch? Find(string folder, string? preferredTerminal = null)
    {
        if (!Directory.Exists(folder))
            return null;
        if (!string.IsNullOrWhiteSpace(preferredTerminal))
        {
            var configured = Resolve(preferredTerminal.Trim());
            return configured is null ? null : new TerminalLaunch(configured, [], folder);
        }
        if (_os == OSPlatform.Windows)
        {
            // wt -d <folder> (Windows Terminal), else PowerShell in the folder. PowerShell inherits the start directory,
            // so no -Command string and no quoting of the path is needed.
            var wt = _resolve is not null ? _resolve("wt.exe") : Resolve("wt.exe") ?? WindowsApps("wt.exe");
            if (wt is not null && _exists(wt))
                return new TerminalLaunch(wt, ["-d", folder], folder);
            var powershell = SystemEnvironment("SystemRoot", "System32", "WindowsPowerShell", "v1.0", "powershell.exe")
                is { } bundled && _exists(bundled) ? bundled
                : Resolve("powershell.exe") ?? Resolve("pwsh.exe");
            return powershell is null ? null : new TerminalLaunch(powershell, [], folder);
        }
        if (_os == OSPlatform.OSX)
        {
            // open -a Terminal <folder>: open(1) takes the folder as a separate argument, safely passed by ArgumentList.
            var opener = "/usr/bin/open";
            if (!_exists(opener))
                opener = Resolve("open");
            return opener is null ? null : new TerminalLaunch(opener, ["-a", "Terminal", folder], folder);
        }
        if (_os == OSPlatform.Linux)
        {
            foreach (var name in LinuxTerminals)
            {
                if (Resolve(name) is not { } terminal)
                    continue;
                // These terminals take an explicit working directory flag. x-terminal-emulator and xterm inherit the
                // process's working directory, which ArgumentList's WorkingDirectory sets without any shell quoting.
                IReadOnlyList<string> arguments = Path.GetFileName(terminal) switch
                {
                    "gnome-terminal" or "xfce4-terminal" or "alacritty" => [$"--working-directory={folder}"],
                    "konsole" => [$"--workdir={folder}"],
                    "kitty" => [$"--directory={folder}"],
                    _ => Array.Empty<string>(),
                };
                return new TerminalLaunch(terminal, arguments, folder);
            }
        }
        return null;
    }

    public bool Start(TerminalLaunch launch, out string? error)
    {
        error = null;
        if (!Directory.Exists(launch.WorkingDirectory))
        {
            error = $"The folder '{launch.WorkingDirectory}' does not exist.";
            return false;
        }
        var info = new ProcessStartInfo(launch.Program)
        {
            UseShellExecute = false,
            WorkingDirectory = launch.WorkingDirectory,
            CreateNoWindow = false,
        };
        foreach (var argument in launch.Arguments)
            info.ArgumentList.Add(argument);
        try
        {
            _start(info);
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static void DefaultStart(ProcessStartInfo info)
    {
        using var process = Process.Start(info);
        if (process is null)
            throw new InvalidOperationException($"Could not start '{info.FileName}'.");
    }

    private string? Resolve(string command)
    {
        if (command.Length == 0)
            return null;
        if (_resolve is not null)
            return _resolve(command) is { } found && _exists(found) ? found : null;
        if (command.Contains(Path.DirectorySeparatorChar) || command.Contains(Path.AltDirectorySeparatorChar)
            || command.Contains(':'))
            return _exists(command) ? Path.GetFullPath(command) : null;

        string[] names = _os == OSPlatform.Windows && !command.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? [command, command + ".exe"] : [command];
        var path = SystemEnvironment("PATH");
        if (path is null)
            return null;
        foreach (var folder in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in names)
            {
                var candidate = Path.Combine(folder, name);
                if (_exists(candidate))
                    return candidate;
            }
        }
        return null;
    }

    private string? WindowsApps(string name)
    {
        var local = SystemEnvironment("LOCALAPPDATA");
        return local is null ? null : Path.Combine(local, "Microsoft", "WindowsApps", name) is { } candidate && _exists(candidate)
            ? candidate : null;
    }

    private static string? SystemEnvironment(params string[] parts)
    {
        var value = Environment.GetEnvironmentVariable(parts[0]);
        for (var i = 1; i < parts.Length; i++)
            value = value is null ? null : Path.Combine(value, parts[i]);
        return value;
    }
}
