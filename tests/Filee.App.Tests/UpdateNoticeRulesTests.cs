// The update card has clear choices: Later (or the X) and Skip this version. An unexpected card made users think Filee
// was a virus, so a card the user put off stays away, and one they skipped never comes back for that version, whatever
// its level.

using Filee.App.Services;
using Filee.Core.Settings;

namespace Filee.App.Tests;

public class UpdateNoticeRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Recommended_shows_once_per_version_when_left_alone()
    {
        var settings = new AppSettings();
        Assert.True(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Recommended, Now, null));

        UpdateNoticeRules.Shown(settings, "2.6.0");

        // The next check hours later, and the next start: no second card for the same version.
        Assert.False(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Recommended, Now.AddHours(6), "2.6.0"));
        Assert.False(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Recommended, Now.AddDays(30), null));
        Assert.True(UpdateNoticeRules.IsDue(settings, "2.6.1", UpdateLevel.Recommended, Now.AddDays(30), null));
    }

    [Fact]
    public void Recommended_after_later_waits_3_days_then_shows_again()
    {
        var settings = new AppSettings();
        UpdateNoticeRules.Shown(settings, "2.6.0");
        UpdateNoticeRules.Later(settings, "2.6.0", UpdateLevel.Recommended, Now);

        // Filee keeps running in the tray and checks every 6 hours, or starts again: nothing before 3 days.
        Assert.False(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Recommended, Now.AddHours(6), "2.6.0"));
        Assert.False(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Recommended, Now.AddDays(3).AddMinutes(-1), null));
        Assert.True(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Recommended, Now.AddDays(3), "2.6.0"));

        // Shown again and left alone: that was the reminder, no more.
        UpdateNoticeRules.Shown(settings, "2.6.0");
        Assert.Null(settings.SnoozedUpdateVersion);
        Assert.False(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Recommended, Now.AddDays(10), null));
    }

    [Fact]
    public void Later_holds_only_its_version()
    {
        var settings = new AppSettings();
        UpdateNoticeRules.Shown(settings, "2.6.0");
        UpdateNoticeRules.Later(settings, "2.6.0", UpdateLevel.Recommended, Now);

        Assert.True(UpdateNoticeRules.IsDue(settings, "2.6.1", UpdateLevel.Recommended, Now.AddDays(1), null));
    }

    [Fact]
    public void Skip_hides_that_version_for_good_but_not_a_newer_one()
    {
        var settings = new AppSettings();
        UpdateNoticeRules.Shown(settings, "2.6.0");
        UpdateNoticeRules.Later(settings, "2.6.0", UpdateLevel.Recommended, Now);
        UpdateNoticeRules.Skip(settings, "2.6.0");

        Assert.Equal("2.6.0", settings.SkippedUpdateVersion);
        Assert.False(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Recommended, Now.AddDays(4), null));
        Assert.False(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Recommended, Now.AddDays(365), null));
        Assert.True(UpdateNoticeRules.IsDue(settings, "2.6.1", UpdateLevel.Recommended, Now.AddDays(4), null));
    }

    [Fact]
    public void Required_comes_back_at_the_next_start_after_later()
    {
        var settings = new AppSettings();
        Assert.True(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Required, Now, null));
        UpdateNoticeRules.Shown(settings, "2.6.0");
        UpdateNoticeRules.Later(settings, "2.6.0", UpdateLevel.Required, Now);

        Assert.Null(settings.SnoozedUpdateVersion);
        // Not again in this run (the check every 6 hours), but at the next start.
        Assert.False(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Required, Now.AddHours(6), "2.6.0"));
        Assert.True(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Required, Now.AddHours(7), null));
        // A newer required version found in the same run shows at once.
        Assert.True(UpdateNoticeRules.IsDue(settings, "2.6.1", UpdateLevel.Required, Now.AddHours(6), "2.6.0"));
    }

    [Fact]
    public void Required_can_be_skipped_like_the_others()
    {
        var settings = new AppSettings();
        UpdateNoticeRules.Shown(settings, "2.6.0");
        UpdateNoticeRules.Skip(settings, "2.6.0");

        Assert.Equal("2.6.0", settings.SkippedUpdateVersion);
        Assert.False(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Required, Now.AddHours(7), null));
        Assert.False(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Required, Now.AddDays(365), null));
        Assert.True(UpdateNoticeRules.IsDue(settings, "2.6.1", UpdateLevel.Required, Now.AddHours(7), null));
    }

    [Fact]
    public void A_skipped_version_stays_skipped_when_it_turns_out_required()
    {
        // Skip holds the version, whatever level its notes give it later.
        var settings = new AppSettings { SkippedUpdateVersion = "2.6.0" };

        Assert.False(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Required, Now, null));
    }

    [Fact]
    public void Optional_never_shows_a_card()
    {
        var settings = new AppSettings();

        Assert.False(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Optional, Now, null));
        Assert.False(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Optional, Now.AddDays(30), null));
    }

    [Fact]
    public void Settings_from_before_the_choices_keep_the_once_per_version_rule()
    {
        // No migration: the new fields are null in older settings, and NotifiedUpdateVersion still counts.
        var settings = new AppSettings { NotifiedUpdateVersion = "2.6.0" };

        Assert.False(UpdateNoticeRules.IsDue(settings, "2.6.0", UpdateLevel.Recommended, Now, null));
    }

    [Fact]
    public void The_choices_are_read_back_at_the_next_start()
    {
        var directory = Directory.CreateTempSubdirectory("filee-update-notice-").FullName;
        try
        {
            var store = new UserDataStore(directory);
            store.Load();
            UpdateNoticeRules.Later(store.Settings, "2.6.0", UpdateLevel.Recommended, Now);
            UpdateNoticeRules.Skip(store.Settings, "2.5.9");
            store.SaveSettings();

            var nextStart = new UserDataStore(directory);
            nextStart.Load();
            Assert.Equal("2.6.0", nextStart.Settings.SnoozedUpdateVersion);
            Assert.Equal(Now + UpdateNoticeRules.RemindAfter, nextStart.Settings.SnoozedUpdateUntil);
            Assert.Equal("2.5.9", nextStart.Settings.SkippedUpdateVersion);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
