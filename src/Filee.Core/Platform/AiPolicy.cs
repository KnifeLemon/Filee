// The administrator policy that turns Filee's AI features off (#1592), for workplaces whose security rules don't allow
// AI tools. A DWORD DisableAiFeatures under SOFTWARE\Policies\Filee, set by Group Policy (installer/windows/policy):
// machine-wide in HKLM, or per user in HKCU; when both are set, the machine's wins. Windows only, read once at start.
// With it on, Whisper isn't loaded (an installed copy doesn't run), its downloads
// aren't offered, the presets that need it aren't shown and Settings → Engines is hidden. docs/FOR-IT-ADMINS.md.

using Microsoft.Win32;

namespace Filee.Core.Platform;

/// <summary>Whether an administrator turned the AI features off.</summary>
public static class AiPolicy
{
    public const string KeyPath = @"SOFTWARE\Policies\Filee";
    public const string ValueName = "DisableAiFeatures";

    /// <summary>
    /// The converters that are AI: speech to captions, and Fase 3's RMBG background removal. With the policy
    /// on, neither is registered, so the RMBG model download is never offered either. (Translation was cut
    /// in Fase 1.)
    /// </summary>
    public static readonly IReadOnlySet<string> ConverterIds = new HashSet<string>(["whisper", "rmbg-ai"]);

    /// <summary>The engine downloads only those converters use.</summary>
    public static readonly IReadOnlySet<string> PackageIds = new HashSet<string>(["whisper"]);

    private static bool? _disablesAi;

    /// <summary>True when the policy turns the AI features off. Tests set it.</summary>
    public static bool DisablesAi
    {
        get => _disablesAi ??= OperatingSystem.IsWindows() && Decide(Read(Registry.LocalMachine), Read(Registry.CurrentUser));
        internal set => _disablesAi = value;
    }

    /// <summary>The machine's value if it is set, else the user's; any value but 0 turns AI off.</summary>
    internal static bool Decide(int? machine, int? user) => (machine ?? user) is { } value && value != 0;

    private static int? Read(RegistryKey hive)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try
        {
            using var key = hive.OpenSubKey(KeyPath);
            return key?.GetValue(ValueName) as int?;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
