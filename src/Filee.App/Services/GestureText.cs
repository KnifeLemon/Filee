// Human readable gesture text such as "Ctrl + Alt".

using Filee.Core.Settings;

namespace Filee.App.Services;

public static class GestureText
{
    public static string Modifiers(ModifierKeys modifiers)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(ModifierKeys.Ctrl)) parts.Add(OperatingSystem.IsMacOS() ? "⌃" : "Ctrl");
        if (modifiers.HasFlag(ModifierKeys.Alt)) parts.Add(AltKey);
        if (modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(ModifierKeys.Meta)) parts.Add(OperatingSystem.IsMacOS() ? "⌘" : MetaKey);
        return parts.Count == 0 ? "—" : string.Join(" + ", parts);
    }

    /// <summary>The Alt key, in the summary and on its Shortcuts button: Mac keyboards print Option (#2450).</summary>
    public static string AltKey => OperatingSystem.IsMacOS() ? "⌥ Option" : "Alt";

    /// <summary>The Meta key off macOS: Linux desktops call it Super (#2126).</summary>
    public static string MetaKey => OperatingSystem.IsLinux() ? "Super" : "Win";

    public static string Describe(TriggerGesture gesture)
    {
        var mods = Modifiers(gesture.Modifiers);
        return gesture.Kind == TriggerKind.KeyChord
            ? gesture.Modifiers == ModifierKeys.None ? gesture.Key ?? "—" : $"{mods} + {gesture.Key ?? "?"}"
            : $"{mods} + {gesture.Button}";
    }
}
