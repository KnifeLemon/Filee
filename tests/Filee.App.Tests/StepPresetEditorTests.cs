// The STEP preset card and the guidance when Mayo has no Filee download.

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Infrastructure;

namespace Filee.App.Tests;

public class StepPresetEditorTests
{
    [AvaloniaTheory]
    [InlineData("en", false)]
    [InlineData("en", true)]
    [InlineData("ar", false)]
    public void Preset_editor_shows_saves_restores_and_hides_step_quality(string language, bool dark)
    {
        TestServices.EnsureInitialized(language);
        var loc = AppHost.Get<ILocalizer>();
        var theme = AppHost.Get<ThemeService>();
        var preset = new Preset { TargetFormat = "png" };
        var vm = new PresetEditorViewModel(preset, loc, new HashSet<string> { "model3d" });
        Assert.True(vm.ShowStep);
        Assert.Equal(MeshQuality.Normal, vm.ModelMeshQuality.Value);
        Assert.Equal([MeshQuality.Coarse, MeshQuality.Normal, MeshQuality.Fine], vm.ModelMeshQualities.Select(c => c.Value));
        vm.ModelMeshQuality = vm.ModelMeshQualities.Last();

        if (dark)
            theme.Apply(new ThemeSettings { Mode = ThemeMode.Dark }, language);
        try
        {
            var window = new PresetEditorWindow { DataContext = vm, Height = 900 };
            window.Show();
            try
            {
                RenderTests.Pump();
                var card = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "StepCard");
                Assert.True(card.IsEffectivelyVisible);
                card.BringIntoView();
                RenderTests.Pump();
                RenderTests.Save(window, $"preset-step-quality-{language}{(dark ? "-dark" : "")}.png");
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            if (dark)
                theme.Apply(new ThemeSettings(), language);
        }

        Assert.True(vm.Apply());
        Assert.Equal(MeshQuality.Fine, preset.Model.MeshQuality);
        vm = new PresetEditorViewModel(preset, loc);
        Assert.Equal(MeshQuality.Fine, vm.ModelMeshQuality.Value);
        foreach (var target in new[] { "pdf", "jpg", "stl", "glb", "smd" })
        {
            vm.Target = vm.Targets.Single(t => t.Value == target);
            Assert.True(vm.ShowStep);
        }
        // Writing STEP: the note on what the file holds, and no mesh quality (nothing is meshed).
        Assert.False(vm.ShowStepNote);
        vm.Target = vm.Targets.Single(t => t.Value == "step");
        Assert.True(vm.ShowStepNote);
        Assert.False(vm.ShowStep);
        vm.Target = vm.Targets.Single(t => t.Value == "mp3");
        Assert.False(vm.ShowStepNote);
        Assert.False(vm.ShowStep);
        Assert.True(vm.Apply());
        Assert.Equal(MeshQuality.Normal, preset.Model.MeshQuality);

        preset.TargetFormat = "png";
        var hidden = new PresetEditorViewModel(preset, loc, new HashSet<string> { "model3d", "cad" });
        Assert.False(hidden.ShowStep);
    }

    [AvaloniaFact]
    public void A_3d_preset_keeps_the_unit_of_unitless_files_and_a_picture_preset_drops_it()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var preset = new Preset { TargetFormat = "3mf", Model = { FileUnit = ModelUnit.Inch } };
        var vm = new PresetEditorViewModel(preset, loc);
        Assert.Equal(ModelUnit.Inch, vm.FileUnit.Value);

        var window = new PresetEditorWindow { DataContext = vm, Height = 900 };
        window.Show();
        try
        {
            RenderTests.Pump();
            var card = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "FileUnitCard");
            Assert.True(card.IsEffectivelyVisible);
            card.BringIntoView();
            RenderTests.Pump();
            RenderTests.Save(window, "preset-file-unit.png");
        }
        finally
        {
            window.Close();
        }

        vm.FileUnit = vm.FileUnits.Single(u => u.Value == ModelUnit.Metre);
        Assert.True(vm.Apply());
        Assert.Equal(ModelUnit.Metre, preset.Model.FileUnit);

        vm.Target = vm.Targets.Single(t => t.Value == "png");
        Assert.False(vm.ShowFileUnit);
        Assert.True(vm.Apply());
        Assert.Equal(ModelUnit.Millimetre, preset.Model.FileUnit);
    }

    [AvaloniaFact]
    public void Preset_availability_points_to_own_copy_when_mayo_has_no_download()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var mayo = new PresetAvailabilityTests.FakeConverter("mayo", ("step", "glb")) { Available = false };
        var package = new EnginePackageState(new EnginePackage("mayo", [], 115_000_000, ["mayo"]), loc);
        var availability = new PresetAvailability(new ConverterCatalog([mayo]), loc, [package]);

        var reason = availability.Check(new Preset { TargetFormat = "glb" }, [FormatRegistry.Get("step")]);
        Assert.Equal(package.InstallGuidance, reason);
        Assert.Contains("no", reason);
        Assert.Contains("Use my copy", reason);
        Assert.Null(package.Version);
    }
}
