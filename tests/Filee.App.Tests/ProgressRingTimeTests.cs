// The "Show the ring for" buttons on the Theme page (Settings → Theme → Progress ring): 5 seconds is on to begin with,
// each button saves its choice and is the only one marked on, and a saved choice is on when the page opens again.

using Avalonia.Headless.XUnit;
using Filee.App.Services;
using Filee.App.ViewModels.Pages;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Settings;

namespace Filee.App.Tests;

public class ProgressRingTimeTests
{
    private static ThemePageViewModel NewPage(UserDataStore store) =>
        new(store, AppHost.Get<ILocalizer>(), AppHost.Get<IPlatformServices>());

    [AvaloniaFact]
    public void The_ring_time_buttons_save_their_choice_and_mark_only_the_one_that_is_on()
    {
        TestServices.EnsureInitialized("en");
        var directory = Directory.CreateTempSubdirectory("filee-ring-time-").FullName;
        try
        {
            var store = new UserDataStore(directory);
            store.Load();
            var vm = NewPage(store);

            // Nothing changes for anyone who doesn't touch it: 5 seconds.
            Assert.Equal(5, vm.ProgressRingSeconds);
            Assert.True(vm.IsRing5);
            Assert.False(vm.IsRing10 || vm.IsRing15 || vm.IsRingAlways);

            vm.SetProgressRingSecondsCommand.Execute("10");
            Assert.Equal(10, store.Settings.Theme.ProgressRingSeconds);
            Assert.True(vm.IsRing10);
            Assert.False(vm.IsRing5 || vm.IsRing15 || vm.IsRingAlways);

            vm.SetProgressRingSecondsCommand.Execute("15");
            Assert.Equal(15, store.Settings.Theme.ProgressRingSeconds);
            Assert.True(vm.IsRing15);

            vm.SetProgressRingSecondsCommand.Execute("0");
            Assert.Equal(0, store.Settings.Theme.ProgressRingSeconds);
            Assert.True(vm.IsRingAlways);
            Assert.False(vm.IsRing5 || vm.IsRing10 || vm.IsRing15);

            // Saved to settings.json: the page opens with Always on after a restart.
            var reloaded = new UserDataStore(directory);
            reloaded.Load();
            Assert.True(NewPage(reloaded).IsRingAlways);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [AvaloniaFact]
    public void A_ring_time_that_is_not_offered_opens_as_5_seconds()
    {
        TestServices.EnsureInitialized("en");
        var directory = Directory.CreateTempSubdirectory("filee-ring-time-").FullName;
        try
        {
            var store = new UserDataStore(directory);
            store.Load();
            store.Settings.Theme.ProgressRingSeconds = 7;   // a hand-edited settings.json
            var vm = NewPage(store);

            Assert.Equal(5, vm.ProgressRingSeconds);
            Assert.True(vm.IsRing5);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
