// The preset editor's colour mode and print profile (#1027): shown only for JPG and TIFF picture targets, CMYK chosen
// with a built-in profile or an ICC file of one's own, an unreadable profile marked missing, and a mode left behind by
// another target saved as RGB so a hidden option never fails a conversion.

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using ImageMagick;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public sealed class CmykEditorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("filee-cmyk-editor-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static (Preset Preset, PresetEditorViewModel Vm) Editor(string id = "to-jpg", Action<Preset>? change = null)
    {
        TestServices.EnsureInitialized("en");
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == id);
        change?.Invoke(preset);
        return (preset, new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>()));
    }

    private string ProfileFile(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [AvaloniaFact]
    public void The_print_preset_opens_as_cmyk_with_the_default_profile_for_jpg_and_tiff_only()
    {
        var (preset, vm) = Editor(BuiltInData.JpgCmykId);

        Assert.True(vm.ShowColorMode);
        Assert.True(vm.ShowCmykProfile);
        Assert.Equal(ImageColorMode.Cmyk, vm.ColorMode.Value);
        Assert.Equal(PrinterProfiles.Fogra39, vm.CmykProfile.Value);
        Assert.Contains(vm.CmykProfiles, c => c.Value == PrinterProfiles.Fogra39);
        Assert.Contains(vm.CmykProfiles, c => c.Value == PrinterProfiles.Swop);
        Assert.Contains(vm.CmykProfiles, c => c.Value == PrinterProfiles.Auto);

        // Target choices: TIFF also holds CMYK; PNG does not show the option at all.
        vm.Target = vm.Targets.Single(t => t.Value == "tiff");
        Assert.True(vm.ShowColorMode);
        vm.Target = vm.Targets.Single(t => t.Value == "png");
        Assert.False(vm.ShowColorMode);
        Assert.False(vm.ShowCmykProfile);

        vm.Target = vm.Targets.Single(t => t.Value == "jpg");
        Assert.True(vm.Apply());
        Assert.Equal((ImageColorMode.Cmyk, PrinterProfiles.Fogra39), (preset.Image.ColorMode, preset.Image.CmykProfile));
        Assert.Equal("preset.jpg_cmyk", preset.NameKey);
    }

    [AvaloniaFact]
    public void Switching_the_colour_mode_shows_and_hides_the_profile_and_saves_the_choice()
    {
        var (preset, vm) = Editor();

        Assert.True(vm.ShowColorMode);
        Assert.False(vm.ShowCmykProfile);
        vm.ColorMode = vm.ColorModes.Single(c => c.Value == ImageColorMode.Cmyk);
        Assert.True(vm.ShowCmykProfile);
        vm.CmykProfile = vm.CmykProfiles.Single(c => c.Value == PrinterProfiles.Swop);
        Assert.True(vm.Apply());
        Assert.Equal((ImageColorMode.Cmyk, PrinterProfiles.Swop), (preset.Image.ColorMode, preset.Image.CmykProfile));

        // Reopened, it shows what was saved; back to RGB keeps the profile but not the mode.
        var (saved, reopened) = Editor(change: p =>
        {
            p.Image.ColorMode = ImageColorMode.Cmyk;
            p.Image.CmykProfile = PrinterProfiles.Swop;
        });
        Assert.Equal(ImageColorMode.Cmyk, reopened.ColorMode.Value);
        Assert.Equal(PrinterProfiles.Swop, reopened.CmykProfile.Value);
        reopened.ColorMode = reopened.ColorModes.Single(c => c.Value == ImageColorMode.Rgb);
        Assert.False(reopened.ShowCmykProfile);
        Assert.True(reopened.Apply());
        Assert.Equal(ImageColorMode.Rgb, saved.Image.ColorMode);
    }

    [AvaloniaFact]
    public void An_icc_file_of_one_s_own_is_checked_taken_and_saved()
    {
        var (preset, vm) = Editor();
        vm.ColorMode = vm.ColorModes.Single(c => c.Value == ImageColorMode.Cmyk);

        var good = ProfileFile("print.icc", ColorProfiles.USWebCoatedSWOP.ToByteArray());
        Assert.True(vm.ChooseCmykProfile(good));
        Assert.Null(vm.CmykProfileError);
        Assert.Equal(Path.GetFullPath(good), vm.CmykProfile.Value);
        Assert.Equal("U.S. Web Coated (SWOP) v2", vm.CmykProfile.Label);
        // Choosing the same file again keeps one entry in the list.
        var count = vm.CmykProfiles.Count;
        Assert.True(vm.ChooseCmykProfile(good));
        Assert.Equal(count, vm.CmykProfiles.Count);

        Assert.True(vm.Apply());
        Assert.Equal(Path.GetFullPath(good), preset.Image.CmykProfile);

        // Something that isn't a CMYK ICC profile is refused, says why, and leaves the choice alone.
        var bad = ProfileFile("not-a-profile.icc", "hello"u8.ToArray());
        var rgb = ProfileFile("rgb.icc", ColorProfiles.SRGB.ToByteArray());
        Assert.False(vm.ChooseCmykProfile(bad));
        Assert.Equal(AppHost.Get<ILocalizer>()["presets.cmyk_profile_error"], vm.CmykProfileError);
        Assert.Equal(Path.GetFullPath(good), vm.CmykProfile.Value);
        Assert.False(vm.ChooseCmykProfile(rgb));
        Assert.NotNull(vm.CmykProfileError);
        Assert.Equal(Path.GetFullPath(good), vm.CmykProfile.Value);
    }

    [AvaloniaFact]
    public void A_chosen_profile_that_was_deleted_opens_marked_missing_and_is_kept_for_a_clear_error()
    {
        var missing = Path.Combine(_dir, "Japan Color 2001 Coated.icc");
        var (preset, vm) = Editor(change: p =>
        {
            p.Image.ColorMode = ImageColorMode.Cmyk;
            p.Image.CmykProfile = missing;
        });

        Assert.Equal(missing, vm.CmykProfile.Value);
        Assert.Contains("not found", vm.CmykProfile.Label, StringComparison.OrdinalIgnoreCase);
        Assert.True(vm.Apply());
        Assert.Equal(missing, preset.Image.CmykProfile);
    }

    [AvaloniaFact]
    public void A_mode_left_behind_by_another_target_is_saved_as_rgb_and_the_default_profile()
    {
        var (preset, vm) = Editor(change: p =>
        {
            p.Image.ColorMode = ImageColorMode.Cmyk;
            p.Image.CmykProfile = PrinterProfiles.Swop;
        });
        vm.Target = vm.Targets.Single(t => t.Value == "png");

        Assert.True(vm.Apply());

        Assert.Equal((ImageColorMode.Rgb, PrinterProfiles.Fogra39), (preset.Image.ColorMode, preset.Image.CmykProfile));
    }

    [AvaloniaFact]
    public void The_same_source_target_offers_the_colour_mode_with_a_jpg_or_tiff_source()
    {
        var (_, vm) = Editor(change: p => p.TargetFormat = BuiltInData.SameAsSource);

        Assert.True(vm.ShowColorMode);
        vm.ColorMode = vm.ColorModes.Single(c => c.Value == ImageColorMode.Cmyk);
        Assert.True(vm.ShowCmykProfile);
    }

    /// <summary>
    /// The colour mode and print profile rows of the picture card, wide and narrow, light and dark, in English and in
    /// the issue's language (Chinese): text wraps and nothing is cut off.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("en", false, 900)]
    [InlineData("en", true, 900)]
    [InlineData("zh-CN", false, 560)]
    public void Screenshot(string language, bool dark, double width)
    {
        TestServices.EnsureInitialized(language);
        var theme = AppHost.Get<ThemeService>();
        theme.Apply(new ThemeSettings { Mode = dark ? ThemeMode.Dark : ThemeMode.Light }, language);
        try
        {
            var preset = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.JpgCmykId);
            var vm = new PresetEditorViewModel(preset, AppHost.Get<ILocalizer>());
            var view = new PresetEditorView { DataContext = vm };
            var window = new Window { Content = new ScrollViewer { Content = view }, Width = width, Height = 3200 };
            theme.ApplyWindowClass(window);
            window.Show();
            RenderTests.Pump();

            var section = view.FindControl<StackPanel>("ColorModeSection")!;
            Assert.True(section.IsEffectivelyVisible);
            foreach (var text in section.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible))
                Assert.True(text.TextWrapping == Avalonia.Media.TextWrapping.Wrap || text.DesiredSize.Width <= text.Bounds.Width + 0.5
                    || text.TextTrimming != Avalonia.Media.TextTrimming.None, $"'{text.Text}' is cut off");

            var name = $"issue-1027-cmyk-mode-{language}-{(dark ? "dark" : "light")}.png";
            RenderTests.Save(window, name);
            var path = TestServices.ScreenshotPath(name);
            using var frame = new MagickImage(path);
            var origin = Avalonia.VisualExtensions.TranslatePoint(section, default, window)!.Value;
            var scale = frame.Width / window.Bounds.Width;
            frame.Crop(new MagickGeometry(0, (int)(origin.Y * scale), frame.Width, (uint)Math.Ceiling(section.Bounds.Height * scale)));
            frame.ResetPage();
            frame.Write(path);
            window.Close();
        }
        finally
        {
            theme.Apply(new ThemeSettings(), "en");
        }
    }

    [AvaloniaFact]
    public void The_editor_shows_the_colour_mode_and_profile_controls_only_as_needed()
    {
        var (_, vm) = Editor(BuiltInData.JpgCmykId);
        var view = new PresetEditorView { DataContext = vm };
        var window = new Window { Content = new ScrollViewer { Content = view }, Width = 900, Height = 3200 };
        try
        {
            window.Show();
            RenderTests.Pump();

            var section = view.FindControl<StackPanel>("ColorModeSection")!;
            var profileCell = view.FindControl<StackPanel>("CmykProfileCell")!;
            Assert.True(section.IsEffectivelyVisible);
            Assert.True(profileCell.IsEffectivelyVisible);
            Assert.NotNull(view.FindControl<ComboBox>("ColorModeBox"));
            Assert.NotNull(view.FindControl<ComboBox>("CmykProfileBox"));
            Assert.Single(view.GetVisualDescendants().OfType<ComboBox>(), c => c.Name == "ColorModeBox");
            // The profile combo disappears with the RGB mode.
            vm.ColorMode = vm.ColorModes.Single(c => c.Value == ImageColorMode.Rgb);
            RenderTests.Pump();
            Assert.False(profileCell.IsEffectivelyVisible);

            vm.Target = vm.Targets.Single(t => t.Value == "png");
            RenderTests.Pump();
            Assert.False(section.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
        }
    }
}
