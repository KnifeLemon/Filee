// A preset naming a custom upscaling model (#1869) that isn't added on this computer is greyed, with the reason.

using Avalonia.Headless.XUnit;
using Filee.App.Services;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Engines.Upscale;
using FakeConverter = Filee.App.Tests.PresetAvailabilityTests.FakeConverter;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public class CustomUpscaleModelAvailabilityTests
{
    [AvaloniaFact]
    public void A_preset_naming_a_custom_model_not_added_here_is_greyed()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var catalog = new ConverterCatalog([new FakeConverter("upscaler", [new ConversionEdge("png", "png", Upscale: true)])]);
        var availability = new PresetAvailability(catalog, loc, []);
        var preset = new Preset { TargetFormat = "png", Upscale = { Enabled = true, Model = "MyAnime_x2-not-added-here" } };
        var png = FormatRegistry.Get("png");

        Assert.Equal(loc["error.upscale_model_missing"], availability.Check(preset, [png]));
        Assert.Equal(PresetUse.Unusable, availability.ForPalette([png]).Judge(preset).Use);

        // A curated model downloads when used, so it isn't greyed for that.
        preset.Upscale.Model = UpscaleModels.Default;
        Assert.NotEqual(loc["error.upscale_model_missing"], availability.Check(preset, [png]));
    }
}
