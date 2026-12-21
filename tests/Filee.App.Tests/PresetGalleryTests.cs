// "Export for the gallery" (#1530) and the local preset validator, after Juanvert removed the preset gallery
// itself: the gallery window and its client fetched shared presets from filee.sh (upstream), so the Presets page
// offers only the local export, which writes a preset.json and checks it with the same rules (SharedBundleCheck).

using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.ViewModels.Pages;
using Filee.App.Views;
using Filee.App.Views.Pages;
using Filee.Core.Gallery;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.App.Tests;

public sealed class PresetGalleryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("filee-gallery-tests-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private UserDataStore Store()
    {
        var store = new UserDataStore(Path.Combine(_root, "library-" + Guid.NewGuid().ToString("N")[..6]));
        store.Load();
        return store;
    }

    [AvaloniaFact]
    public void The_validator_knows_every_language_of_the_app()
    {
        Assert.Equal(LocalizationService.Languages.Select(l => l.Code).Order(StringComparer.Ordinal),
            SharedPresetFolderCheck.Languages.Order(StringComparer.Ordinal));
    }

    [AvaloniaFact]
    public void Export_for_the_gallery_checks_the_choice_and_saves_preset_json()
    {
        TestServices.EnsureInitialized();
        var store = Store();
        var own = store.FindPreset("to-png")!;
        var opened = new List<Uri>();
        var path = Path.Combine(_root, "shared", "preset.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var vm = new GalleryExportViewModel(store, AppHost.Get<ILocalizer>(), own, uri => { opened.Add(uri); return Task.CompletedTask; },
            () => Task.FromResult<string?>(path));

        Assert.True(vm.CanSave);
        Assert.Single(vm.Presets, p => p.IsChosen);
        vm.SaveCommand.Execute(null);
        RenderTests.WaitFor(() => vm.Status == AppHost.Get<ILocalizer>()["gallery.export_saved"]);
        Assert.True(SharedBundleCheck.Check(File.ReadAllBytes(path)).Ok);
        // The names are in the app's language: the gallery takes it as the preset's main language.
        Assert.Equal("en", System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path)).RootElement.GetProperty("language").GetString());
        Assert.Equal(AppHost.Get<ILocalizer>()["gallery.export_saved"], vm.Status);

        // A folder of one's own can't be shared: listed, and Save waits.
        own.Output.Location = OutputLocation.CustomFolder;
        own.Output.CustomFolder = Path.Combine(_root, "out");
        own.Output.ReplaceOriginal = true;
        vm.Presets.Single(p => p.Preset == own).IsChosen = false;
        vm.Presets.Single(p => p.Preset == own).IsChosen = true;
        Assert.False(vm.CanSave);
        Assert.Contains(vm.Problems, p => p.StartsWith("presets[0].output.customFolder", StringComparison.Ordinal));
        // Without the folder it can be shared, with the warning the gallery will show.
        own.Output.CustomFolder = "";
        vm.Presets.Single(p => p.Preset == own).IsChosen = false;
        vm.Presets.Single(p => p.Preset == own).IsChosen = true;
        Assert.True(vm.CanSave);
        Assert.Contains(vm.Warnings, w => w.Code == "replaces_original" && w.IsHigh);

        vm.Presets.Single(p => p.Preset == own).IsChosen = false;
        Assert.False(vm.CanSave);
        Assert.Equal(AppHost.Get<ILocalizer>()["gallery.export_none"], vm.Status);

        vm.OpenFormCommand.Execute(null);
        Assert.Equal(GalleryExportViewModel.SubmitUri, Assert.Single(opened));
    }

    [AvaloniaTheory]
    [InlineData("en", false)]
    [InlineData("ko", true)]
    [InlineData("ar", false)]
    public void The_export_and_the_warnings_render(string language, bool dark)
    {
        TestServices.EnsureInitialized(language);
        var theme = AppHost.Get<ThemeService>();
        if (dark)
            theme.Apply(new ThemeSettings { Mode = ThemeMode.Dark }, language);
        try
        {
            var store = Store();
            var own = store.FindPreset("to-png")!;
            own.Output.Location = OutputLocation.CustomFolder;
            own.Output.CustomFolder = @"C:\Users\Public\Out";
            own.Output.Conflict = Filee.Core.Presets.ConflictPolicy.Overwrite;
            var export = new GalleryExportWindow
            {
                DataContext = new GalleryExportViewModel(store, AppHost.Get<ILocalizer>(), own, _ => Task.CompletedTask, () => Task.FromResult<string?>(null)),
            };
            export.Show();
            RenderTests.Pump();
            RenderTests.Save(export, $"gallery-export-{language}-{(dark ? "dark" : "light")}.png");
            export.Close();
        }
        finally
        {
            if (dark)
                theme.Apply(new ThemeSettings(), language);
        }
    }

    [AvaloniaFact]
    public void The_presets_page_offers_the_export_and_no_gallery()
    {
        TestServices.EnsureInitialized();
        var page = new PresetsPage { DataContext = new PresetsPageViewModel(AppHost.Get<UserDataStore>(), AppHost.Get<ILocalizer>(), AppHost.Get<WindowService>()) };
        var window = new Window { Content = page, Width = 1000, Height = 700 };
        window.Show();
        RenderTests.Pump();
        // Juanvert has no preset gallery (it fetched shared presets from filee.sh upstream): no button opens one.
        Assert.DoesNotContain(page.GetVisualDescendants().OfType<Button>(), b => b.Name == "GalleryButton");
        var export = page.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "GalleryExportButton");
        Assert.Equal(AppHost.Get<ILocalizer>()["gallery.export_title"], AutomationProperties.GetName(export));
        window.Close();
    }}
