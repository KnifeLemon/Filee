// A new-version card once appeared over a full-screen game. Notices nobody asked for show at once when the user is
// free, and otherwise wait, without a timer, until the user next uses Filee; only then do they count as shown.

using Filee.App.Services;

namespace Filee.App.Tests;

public class QuietNoticesTests
{
    [Fact]
    public void Shows_at_once_when_the_user_is_free()
    {
        var notices = new QuietNotices(() => false);
        var shown = 0;

        notices.Show(QuietNotice.Update, () => shown++);

        Assert.Equal(1, shown);
        Assert.False(notices.IsHeld(QuietNotice.Update));
    }

    [Fact]
    public void Waits_while_busy_and_shows_once_when_the_user_is_back()
    {
        var busy = true;
        var notices = new QuietNotices(() => busy);
        var shown = 0;

        notices.Show(QuietNotice.Update, () => shown++);
        Assert.Equal(0, shown);
        Assert.True(notices.IsHeld(QuietNotice.Update));

        // Still in the game when Filee is used (the donut opened): the user is here, so it shows without asking again.
        notices.UserIsBack();
        Assert.Equal(1, shown);
        Assert.False(notices.IsHeld(QuietNotice.Update));

        busy = false;
        notices.UserIsBack(); // a second use: nothing left to show
        Assert.Equal(1, shown);
    }

    [Fact]
    public void Nothing_counts_as_notified_until_it_shows()
    {
        // As App.WatchForUpdates does it: the version is recorded inside the notice's action.
        string? notified = null;
        var notices = new QuietNotices(() => true);

        notices.Show(QuietNotice.Update, () => notified = "2.6.0");
        Assert.Null(notified); // quitting now: the next start still has a version to tell about

        notices.UserIsBack();
        Assert.Equal("2.6.0", notified);
    }

    [Fact]
    public void A_newer_version_replaces_the_one_waiting()
    {
        var notices = new QuietNotices(() => true);
        var shown = new List<string>();

        notices.Show(QuietNotice.Update, () => shown.Add("2.6.0"));
        notices.Show(QuietNotice.Update, () => shown.Add("2.6.1"));
        notices.UserIsBack();

        Assert.Equal(["2.6.1"], shown);
    }

    [Fact]
    public void The_update_and_engine_notices_wait_apart_and_show_in_order()
    {
        var notices = new QuietNotices(() => true);
        var shown = new List<string>();

        // The engine card goes above the update card, so the update card comes first whatever came in first.
        notices.Show(QuietNotice.EngineUpdate, () => shown.Add("engines"));
        notices.Show(QuietNotice.Update, () => shown.Add("2.6.0"));
        notices.UserIsBack();

        Assert.Equal(["2.6.0", "engines"], shown);
    }

    [Fact]
    public void A_notice_shown_when_free_drops_an_older_one_waiting()
    {
        var busy = true;
        var notices = new QuietNotices(() => busy);
        var shown = new List<string>();

        notices.Show(QuietNotice.Update, () => shown.Add("2.6.0"));
        busy = false;
        notices.Show(QuietNotice.Update, () => shown.Add("2.6.1"));
        notices.UserIsBack();

        Assert.Equal(["2.6.1"], shown);
    }
}
