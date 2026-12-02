// When the bottom-right update card shows, and what its choices record. A card nobody expected made users think Filee
// was a virus, so it has clear choices: Later (or its X) and Skip this version.
//
//   Required     every start, Later included; no Skip (security, wrong results)
//   Recommended  once per version; Later brings it back after 3 days, Skip never for that version
//   Optional     no card, the sidebar and tray entries only
//
// Skip and Later hold one version: a newer one shows as usual. The sidebar and tray "Update to {0}" stay either way.

using Filee.Core.Settings;

namespace Filee.App.Services;

/// <summary>The update card's rules, apart from the window, so they can be tested.</summary>
public static class UpdateNoticeRules
{
    /// <summary>How long Later keeps a recommended update's card away.</summary>
    public static readonly TimeSpan RemindAfter = TimeSpan.FromDays(3);

    /// <summary>
    /// Whether the card for <paramref name="version"/> is due at <paramref name="now"/>. <paramref name="shownThisRun"/>
    /// is the version whose card this Filee already showed since it started (a required card comes once per run).
    /// </summary>
    public static bool IsDue(AppSettings settings, string version, UpdateLevel level, DateTimeOffset now, string? shownThisRun) =>
        level switch
        {
            UpdateLevel.Required => shownThisRun != version,
            UpdateLevel.Recommended when settings.SkippedUpdateVersion == version => false,
            UpdateLevel.Recommended when settings.SnoozedUpdateVersion == version =>
                settings.SnoozedUpdateUntil is not { } until || now >= until,
            UpdateLevel.Recommended => settings.NotifiedUpdateVersion != version,
            _ => false,
        };

    /// <summary>Whether the card offers Skip this version: not for required updates.</summary>
    public static bool CanSkip(UpdateLevel level) => level != UpdateLevel.Required;

    /// <summary>The card for <paramref name="version"/> appeared: once per version, until Later asks again.</summary>
    public static void Shown(AppSettings settings, string version)
    {
        settings.NotifiedUpdateVersion = version;
        if (settings.SnoozedUpdateVersion == version)
            (settings.SnoozedUpdateVersion, settings.SnoozedUpdateUntil) = (null, null);
    }

    /// <summary>
    /// Later or the card's X. A recommended update comes back after <see cref="RemindAfter"/>; a required one needs
    /// nothing kept, it comes back at the next start anyway.
    /// </summary>
    public static void Later(AppSettings settings, string version, UpdateLevel level, DateTimeOffset now)
    {
        if (level != UpdateLevel.Recommended)
            return;
        (settings.SnoozedUpdateVersion, settings.SnoozedUpdateUntil) = (version, now + RemindAfter);
    }

    /// <summary>Skip this version: its card never comes back. Ignored for a required update, which has no Skip.</summary>
    public static void Skip(AppSettings settings, string version, UpdateLevel level)
    {
        if (!CanSkip(level))
            return;
        settings.SkippedUpdateVersion = version;
        if (settings.SnoozedUpdateVersion == version)
            (settings.SnoozedUpdateVersion, settings.SnoozedUpdateUntil) = (null, null);
    }
}
