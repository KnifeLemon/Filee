// The administrator policy that turns AI off (#1592) in the app: Settings → Engines isn't in the list, and a request
// to open it (a notice's button, a window that asks for an engine) leaves the page that is open. The preset editor

using Avalonia.Headless.XUnit;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public class AiPolicyAppTests
{
    private static MainWindowViewModel Main() =>
        new(AppHost.Services, AppHost.Get<ILocalizer>(), AppHost.Get<UpdateService>(), AppHost.Get<UserDataStore>());

    [AvaloniaFact]
    public void Settings_engines_is_hidden_only_while_the_policy_is_on()
    {
        TestServices.EnsureInitialized();
        var before = AiPolicy.DisablesAi;
        try
        {
            AiPolicy.DisablesAi = false;
            Assert.Contains(Main().Items, i => i.Key == "engines");

            AiPolicy.DisablesAi = true;
            var vm = Main();
            Assert.DoesNotContain(vm.Items, i => i.Key == "engines");
            vm.Navigate("general");
            vm.Navigate("engines");
            Assert.Equal("general", vm.SelectedItem.Key);
        }
        finally
        {
            AiPolicy.DisablesAi = before;
        }
    }
}
