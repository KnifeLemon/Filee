// Settings → General → Pictures converted at once (#2102): defaults to Auto and saves fixed limits.

using Avalonia.Headless.XUnit;
using Filee.App.Services;
using Filee.App.ViewModels.Pages;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public sealed class ImageParallelismPageTests
{
    [AvaloniaFact]
    public void The_image_parallelism_picker_defaults_to_auto_and_saves_choices()
    {
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var before = store.Settings.ImageParallelism;
        store.Settings.ImageParallelism = 0;
        using var page = new GeneralPageViewModel(store, AppHost.Get<ILocalizer>(), AppHost.Get<IPlatformServices>(),
            NullLogger<GeneralPageViewModel>.Instance);
        try
        {
            Assert.Equal(0, page.ImageParallelism.Value);
            Assert.Equal("Auto", page.ImageParallelism.Label);
            Assert.Contains(page.ImageParallelismChoices, c => c.Value == 1);

            page.ImageParallelism = page.ImageParallelismChoices.First(c => c.Value == 1);
            Assert.Equal(1, store.Settings.ImageParallelism);

            page.ImageParallelism = page.ImageParallelismChoices.First(c => c.Value == 0);
            Assert.Equal(0, store.Settings.ImageParallelism);
        }
        finally
        {
            store.Settings.ImageParallelism = before;
        }
    }
}
