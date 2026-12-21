// A former portable copy may have registered integration before the marker existed.

using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Filee.Platform.Windows;

[SupportedOSPlatform("windows")]
public static class PortableIntegration
{
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string VerbKey = @"Software\Classes\*\shell\Verto";

    /// <summary>"Clean with Verto", next to <see cref="VerbKey"/> (<see cref="WindowsPlatformServices.SetCleanContextMenu"/>).</summary>
    internal const string CleanVerbKey = @"Software\Classes\*\shell\VertoClean";

    /// <summary>The verbs a copy of Verto registers for every file.</summary>
    private static readonly string[] VerbKeys = [VerbKey, CleanVerbKey];

    /// <summary>Verb keys from before the Verto rename (Juanvert, and the upstream Filee name this fork once
    /// registered under). They are only touched when their command targets this executable, so an upstream
    /// Filee installation's entries are never removed.</summary>
    internal static readonly string[] LegacyVerbKeys =
    [
        @"Software\Classes\*\shell\Juanvert", @"Software\Classes\*\shell\JuanvertClean",
        @"Software\Classes\*\shell\Filee", @"Software\Classes\*\shell\FileeClean",
    ];

    /// <summary>Run-key value names, current first, then the pre-rename names.</summary>
    internal static readonly string[] RunValueNames = ["Verto", "Juanvert", "Filee"];

    private static string Shortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), "Verto.lnk");

    private static string[] LegacyShortcuts =>
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), "Juanvert.lnk"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), "Filee.lnk"),
    ];

    public static bool HasOwnedEntries(string executable) =>
        HasRegistryEntries(Registry.CurrentUser, executable)
        || SameExecutable(ShellLinks.TargetOf(Shortcut), executable)
        || LegacyShortcuts.Any(s => SameExecutable(ShellLinks.TargetOf(s), executable))
        || OwnsModernPackage(executable);

    public static async Task RemoveOwnedEntriesAsync(string executable)
    {
        RemoveRegistryEntries(Registry.CurrentUser, executable);
        if (SameExecutable(ShellLinks.TargetOf(Shortcut), executable)) File.Delete(Shortcut);
        foreach (var legacy in LegacyShortcuts)
            if (SameExecutable(ShellLinks.TargetOf(legacy), executable)) File.Delete(legacy);
        if (OwnsModernPackage(executable))
        {
            var result = await ExplorerMenuRegistration.RemoveOwnedAsync(Path.GetDirectoryName(executable)!);
            if (!result.Succeeded) throw new IOException(result.Error ?? "Could not remove the Explorer menu.");
        }
    }

    private static bool OwnsModernPackage(string executable) => ExplorerMenuRegistration.IsSupportedOs
        && ExplorerMenuRegistration.Find()?.ExternalLocation is { } folder
        && (SameExecutable(Path.Combine(folder, "Verto.exe"), executable)
            || SameExecutable(Path.Combine(folder, "Juanvert.exe"), executable)
            || SameExecutable(Path.Combine(folder, "Filee.exe"), executable));

    internal static bool HasRegistryEntries(RegistryKey root, string executable)
    {
        using var run = root.OpenSubKey(RunKey);
        return RunValueNames.Any(name => CommandTargets(run?.GetValue(name) as string, executable))
            || VerbKeys.Concat(LegacyVerbKeys).Any(key => OwnsVerb(root, key, executable));
    }

    internal static void RemoveRegistryEntries(RegistryKey root, string executable)
    {
        using var run = root.OpenSubKey(RunKey, writable: true);
        foreach (var name in RunValueNames)
            if (CommandTargets(run?.GetValue(name) as string, executable)) run!.DeleteValue(name, false);
        foreach (var key in VerbKeys.Concat(LegacyVerbKeys))
        {
            if (OwnsVerb(root, key, executable))
                root.DeleteSubKeyTree(key, false);
        }
    }

    /// <summary>Whether the verb at <paramref name="key"/> runs <paramref name="executable"/>.</summary>
    private static bool OwnsVerb(RegistryKey root, string key, string executable)
    {
        using var command = root.OpenSubKey(key + @"\command");
        return CommandTargets(command?.GetValue(null) as string, executable);
    }

    internal static bool CommandTargets(string? command, string executable)
    {
        if (string.IsNullOrWhiteSpace(command)) return false;
        command = command.Trim();
        string target;
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            if (end < 0) return false;
            target = command[1..end];
        }
        else target = command.Split([' ', '\t'], 2)[0];
        return SameExecutable(target, executable);
    }

    private static bool SameExecutable(string? a, string b)
    {
        if (string.IsNullOrWhiteSpace(a) || !Path.IsPathFullyQualified(a)) return false;
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return false; }
    }
}
