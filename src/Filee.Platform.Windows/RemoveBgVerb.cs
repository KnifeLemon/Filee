// The classic "Remove BG" entry for pictures (Windows 10, and "Show more options" on Windows 11).

using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Filee.Platform.Windows;

[SupportedOSPlatform("windows")]
internal static class RemoveBgVerb
{
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".tif", ".tiff", ".gif"];

    private static string Key(string extension) => $@"Software\Classes\SystemFileAssociations\{extension}\shell\FileeRemoveBg";

    public static void Write(RegistryKey root, string executable)
    {
        foreach (var extension in Extensions)
        {
            using var verb = root.CreateSubKey(Key(extension));
            verb.SetValue("MUIVerb", "Remove BG");
            verb.SetValue("Icon", $"\"{executable}\",0");
            verb.SetValue("MultiSelectModel", "Player");
            using var command = verb.CreateSubKey("command");
            command.SetValue(null, $"\"{executable}\" --remove-bg \"%1\"");
        }
    }

    public static void Remove(RegistryKey root)
    {
        foreach (var extension in Extensions)
            root.DeleteSubKeyTree(Key(extension), throwOnMissingSubKey: false);
    }
}
