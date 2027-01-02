// CMYK print profiles and the "JPG for print" preset (#1027): the option is saved and read leniently, a custom ICC path
// stays on this computer, installed profiles are found by their ICC header and description, the built-in preset comes
// to existing libraries in settings schema 168 (in the palette only), and refusals name the reason.

using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public sealed class CmykPrintPresetTests
{
    private static string Json(Preset preset) => JsonSerializer.Serialize(new List<Preset> { preset }, FileeJsonContext.Default.ListPreset);

    private static Preset Read(string json) => JsonSerializer.Deserialize(json, FileeJsonContext.Default.ListPreset)!.Single();

    private static string Json(List<ToolbarProfile> profiles) => JsonSerializer.Serialize(profiles, FileeJsonContext.Default.ListToolbarProfile);

    /// <summary>A small valid ICC profile with the given data colour space and description tag.</summary>
    internal static byte[] IccProfile(string space, string? description = null, bool v4Description = false)
    {
        static byte[] Be(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
        static byte[] Sig(string text) => Encoding.ASCII.GetBytes(text);
        var tags = new List<byte>();
        if (description is not null)
        {
            byte[] data;
            if (v4Description)
            {
                var text = Encoding.BigEndianUnicode.GetBytes(description);
                data = [.. Sig("mluc"), 0, 0, 0, 0, .. Be(1), .. Be(12), .. Sig("\0\0\0\0"), .. Be((uint)text.Length), .. Be(28), .. text];
            }
            else
            {
                byte[] text = [.. Encoding.Latin1.GetBytes(description), 0];
                data = [.. Sig("desc"), 0, 0, 0, 0, .. Be((uint)text.Length), .. text, .. new byte[67]];
            }
            tags.AddRange([.. Sig("desc"), .. Be((uint)(128 + 4 + 12)), .. Be((uint)data.Length), .. data]);
        }
        else
            tags.AddRange([.. Sig("desc"), .. Be((uint)(128 + 4 + 12)), .. Be(12), .. Sig("desc"), 0, 0, 0, 0, .. Be(0)]);
        var length = 128 + 4 + tags.Count;
        var header = new byte[128];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)length);
        Encoding.ASCII.GetBytes(space).CopyTo(header, 16);
        Encoding.ASCII.GetBytes("XYZ ").CopyTo(header, 20);
        Encoding.ASCII.GetBytes("acsp").CopyTo(header, 36);
        return [.. header, .. Be(1), .. tags];
    }

    [Fact]
    public void New_presets_are_rgb_with_the_built_in_fogra39_default()
    {
        var image = new ImageOptions();
        Assert.Equal(ImageColorMode.Rgb, image.ColorMode);
        Assert.Equal(PrinterProfiles.Fogra39, image.CmykProfile);
        Assert.Equal(PrinterProfiles.Fogra39, PrinterProfiles.Default);
        Assert.False(image.ReworksPixels);
        Assert.False(image.EditsPicture);
        Assert.True(new ImageOptions { ColorMode = ImageColorMode.Cmyk }.ReworksPixels);
        Assert.True(new ImageOptions { ColorMode = ImageColorMode.Cmyk }.EditsPicture);
        Assert.Equal(["jpg", "tiff"], ImageOptions.CmykTargets.Order().ToArray());
    }

    [Fact]
    public void The_cmyk_option_is_saved_with_the_preset_and_read_back()
    {
        var preset = new Preset
        {
            Id = "print",
            TargetFormat = "jpg",
            Image = { ColorMode = ImageColorMode.Cmyk, CmykProfile = PrinterProfiles.Swop },
        };

        var json = Json(preset);

        Assert.Contains("\"colorMode\": \"Cmyk\"", json);
        Assert.Contains("\"cmykProfile\": \"swop\"", json);
        var read = Read(json);
        Assert.Equal((ImageColorMode.Cmyk, PrinterProfiles.Swop), (read.Image.ColorMode, read.Image.CmykProfile));
    }

    [Theory]
    [InlineData("Cmyk", "Diagonal")]
    [InlineData("Cmyk", "42")]
    public void A_colour_mode_from_a_newer_filee_reads_as_rgb(string written, string edited)
    {
        var json = Json(new Preset { TargetFormat = "jpg", Image = { ColorMode = ImageColorMode.Cmyk } });
        Assert.Contains("\"colorMode\": \"" + written + "\"", json);

        var read = Read(json.Replace("\"" + written + "\"", "\"" + edited + "\"", StringComparison.Ordinal));

        Assert.Equal(ImageColorMode.Rgb, read.Image.ColorMode);
    }

    [Fact]
    public void A_blank_or_missing_profile_reads_as_the_default()
    {
        Assert.Equal(PrinterProfiles.Default, PrinterProfiles.Normalize(null));
        Assert.Equal(PrinterProfiles.Default, PrinterProfiles.Normalize("  "));
        var preset = Read("""[{"id":"p","targetFormat":"jpg","image":{"colorMode":"Cmyk","cmykProfile":""}}]""");
        Assert.Equal(ImageColorMode.Cmyk, preset.Image.ColorMode);
        Assert.Equal(PrinterProfiles.Fogra39, PrinterProfiles.Normalize(preset.Image.CmykProfile));
    }

    [Fact]
    public void A_copy_of_the_preset_keeps_its_colour_mode_and_profile()
    {
        var preset = new Preset { TargetFormat = "jpg", Image = { ColorMode = ImageColorMode.Cmyk, CmykProfile = PrinterProfiles.Auto } };
        var copy = preset.Clone();
        copy.Image.ColorMode = ImageColorMode.Rgb;

        Assert.Equal(ImageColorMode.Cmyk, preset.Image.ColorMode);
        Assert.Equal(PrinterProfiles.Auto, copy.Image.CmykProfile);
    }

    [Theory]
    [InlineData("fogra39", true)]
    [InlineData("FOGRA39", true)]
    [InlineData("swop", true)]
    [InlineData("auto", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    [InlineData("JapanColor2001Coated.icc", false)]
    [InlineData("C:\\Profiles\\Japan Color 2001 Coated.icc", false)]
    [InlineData("/usr/share/color/icc/Japan.icc", false)]
    public void Only_built_in_profile_choices_may_leave_the_computer(string? selection, bool shared)
    {
        Assert.Equal(shared, PrinterProfiles.IsShared(selection));
    }

    [Fact]
    public void A_shared_or_exported_preset_forgets_a_profile_path_of_one_s_own()
    {
        var preset = new Preset
        {
            Id = "print",
            Name = "Print",
            TargetFormat = "jpg",
            Image = { ColorMode = ImageColorMode.Cmyk, CmykProfile = "C:\\Profiles\\Japan Color 2001 Coated.icc" },
        };

        var shared = preset.ForSharing();

        Assert.Equal(PrinterProfiles.Fogra39, shared.Image.CmykProfile);
        Assert.Equal(ImageColorMode.Cmyk, shared.Image.ColorMode);
        // Ours is kept, and so is a built-in choice.
        Assert.Equal("C:\\Profiles\\Japan Color 2001 Coated.icc", preset.Image.CmykProfile);
        preset.Image.CmykProfile = PrinterProfiles.Auto;
        Assert.Equal(PrinterProfiles.Auto, preset.ForSharing().Image.CmykProfile);
    }

    [Fact]
    public void The_export_writes_the_default_and_an_import_drops_a_profile_path()
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        var preset = new Preset
        {
            Id = "print",
            Name = "Print",
            TargetFormat = "jpg",
            Image = { ColorMode = ImageColorMode.Cmyk, CmykProfile = "C:\\Profiles\\Japan Color 2001 Coated.icc" },
        };
        store.Presets.Add(preset);
        var bundle = Path.Combine(dir.Path, "bundle.json");

        store.Export(bundle);

        var text = File.ReadAllText(bundle);
        Assert.DoesNotContain("Japan Color 2001 Coated", text);
        Assert.Contains("\"cmykProfile\": \"fogra39\"", text);

        File.WriteAllText(bundle, text.Replace("\"cmykProfile\": \"fogra39\"", "\"cmykProfile\": \"C:\\\\Profiles\\\\Japan Color 2001 Coated.icc\"", StringComparison.Ordinal));
        store.Import(bundle);
        var imported = store.FindPreset("print")!.Image;
        Assert.Equal(PrinterProfiles.Fogra39, imported.CmykProfile);
        Assert.Equal(ImageColorMode.Cmyk, imported.ColorMode);
    }

    [Theory]
    [InlineData("JapanColor2001Coated.icc")]
    [InlineData("C:\\Profiles\\My.icc")]
    [InlineData("D:/Profiles/My.icc")]
    public void A_shared_preset_with_a_profile_path_fails_the_gallery_check(string profile)
    {
        var preset = new Preset
        {
            Id = "print",
            Name = "Print",
            TargetFormat = "jpg",
            Image = { ColorMode = ImageColorMode.Cmyk },
        };
        var json = GalleryFiles.With(p => p["image"]!["cmykProfile"] = profile, preset);

        var result = SharedBundleCheck.Check(json);

        Assert.False(result.Ok);
        Assert.Contains(result.Errors, e => e.Code is "field.value" or "text.personal_path" && e.Path == "presets[0].image.cmykProfile");
    }

    [Theory]
    [InlineData("fogra39")]
    [InlineData("swop")]
    [InlineData("auto")]
    public void A_shared_preset_with_a_built_in_profile_choice_passes(string profile)
    {
        var preset = new Preset
        {
            Id = "print",
            Name = "Print",
            TargetFormat = "jpg",
            Image = { ColorMode = ImageColorMode.Cmyk, CmykProfile = profile },
        };

        var result = SharedBundleCheck.Check(GalleryFiles.Bundle(preset));

        Assert.True(result.Ok, string.Join("\n", result.Errors));
    }

    [Fact]
    public void Installed_profiles_are_only_cmyk_profiles_and_read_their_description()
    {
        using var dir = new TempDir();
        File.WriteAllBytes(dir.File("b.icc"), IccProfile("CMYK", "Japan Color 2001 Coated"));
        File.WriteAllBytes(dir.File("a.icm"), IccProfile("CMYK", "Coated FOGRA39", v4Description: true));
        File.WriteAllBytes(dir.File("rgb.icc"), IccProfile("RGB ", "sRGB"));
        File.WriteAllBytes(dir.File("notes.txt"), IccProfile("CMYK", "Not an ICC extension"));
        File.WriteAllBytes(dir.File("bad.icc"), "not an ICC profile"u8.ToArray());
        File.WriteAllBytes(dir.File("cut.icc"), IccProfile("CMYK", "Cut short")[..140]);
        var second = Path.Combine(dir.Path, "more");
        Directory.CreateDirectory(second);
        File.WriteAllBytes(Path.Combine(second, "c.icc"), IccProfile("CMYK", "U.S. Web Coated (SWOP) v2"));

        var profiles = PrinterProfiles.InstalledIn([dir.Path]);

        Assert.Equal(["Coated FOGRA39", "Japan Color 2001 Coated"], profiles.Select(p => p.Name));
        Assert.All(profiles, p => Assert.Equal(ProfileFileState.Ok, PrinterProfiles.Inspect(p.Path, out _)));
        // Subfolders aren't read, only the profile folders Filee knows (the Adobe folders are named explicitly).
        Assert.DoesNotContain(profiles, p => p.Path.Contains("more", StringComparison.OrdinalIgnoreCase));
        // The same folder twice (a duplicate path) gives one entry.
        Assert.Equal(2, PrinterProfiles.InstalledIn([dir.Path, dir.Path]).Count);
        // A missing folder is skipped, not an error.
        Assert.Empty(PrinterProfiles.InstalledIn([Path.Combine(dir.Path, "missing")]));
    }

    [Theory]
    [InlineData("missing.icc", ProfileFileState.Missing)]
    [InlineData("bad.icc", ProfileFileState.Invalid)]
    [InlineData("rgb.icc", ProfileFileState.NotCmyk)]
    [InlineData("cut.icc", ProfileFileState.Invalid)]
    public void A_bad_profile_file_says_why(string file, ProfileFileState expected)
    {
        using var dir = new TempDir();
        switch (file)
        {
            case "bad.icc":
                File.WriteAllBytes(dir.File(file), "not an ICC profile"u8.ToArray());
                break;
            case "rgb.icc":
                File.WriteAllBytes(dir.File(file), IccProfile("RGB ", "sRGB"));
                break;
            case "cut.icc":
                File.WriteAllBytes(dir.File(file), IccProfile("CMYK", "Cut short")[..140]);
                break;
        }

        var state = PrinterProfiles.Inspect(Path.Combine(dir.Path, file), out _);

        Assert.Equal(expected, state);
        Assert.False(PrinterProfiles.TryRead(Path.Combine(dir.Path, file), out _, out _, out var readState));
        Assert.Equal(expected, readState);
    }

    [Fact]
    public void The_built_in_print_preset_converts_to_cmyk_jpg_with_fogra39()
    {
        var preset = BuiltInData.CreatePresets().Single(p => p.Id == BuiltInData.JpgCmykId);

        Assert.Equal("preset.jpg_cmyk", preset.NameKey);
        Assert.Equal("jpg", preset.TargetFormat);
        Assert.Equal(ImageColorMode.Cmyk, preset.Image.ColorMode);
        Assert.Equal(PrinterProfiles.Fogra39, preset.Image.CmykProfile);
        Assert.Equal(90, preset.Image.Quality);
        Assert.Equal("{name}_CMYK", preset.Output.FileNamePattern);
        // In the library and palette only: no existing or new donut receives a new slot (#806 rule 7).
        Assert.DoesNotContain(BuiltInData.CreateProfiles(), profile =>
            profile.PresetIds.Contains(preset.Id) || profile.BackPresetIds?.Contains(preset.Id) == true);
        // And it is shareable: its choice is a built-in profile.
        Assert.True(SharedBundleCheck.Check(GalleryFiles.Bundle(preset)).Ok);
    }

    [Theory]
    [InlineData(167)]
    [InlineData(100)]
    public void An_old_library_gets_the_print_preset_in_place_and_keeps_its_donuts(int schema)
    {
        using var dir = new TempDir();
        {
            var saved = new UserDataStore(dir.Path);
            saved.Load();
            saved.SaveSettings();
            saved.SaveLibrary();
            var presetsPath = Path.Combine(dir.Path, "presets.json");
            var presets = JsonSerializer.Deserialize(File.ReadAllText(presetsPath), FileeJsonContext.Default.ListPreset)!;
            presets.RemoveAll(p => p.Id == BuiltInData.JpgCmykId);
            File.WriteAllText(presetsPath, JsonSerializer.Serialize(presets, FileeJsonContext.Default.ListPreset));
            var settingsPath = Path.Combine(dir.Path, "settings.json");
            var settings = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
            settings["schemaVersion"] = schema;
            File.WriteAllText(settingsPath, settings.ToJsonString());
        }
        var profilesPath = Path.Combine(dir.Path, "profiles.json");
        var profilesBefore = File.ReadAllText(profilesPath);

        var store = new UserDataStore(dir.Path);
        store.Load();

        var preset = store.FindPreset(BuiltInData.JpgCmykId);
        Assert.NotNull(preset);
        Assert.Equal(ImageColorMode.Cmyk, preset.Image.ColorMode);
        Assert.Equal(PrinterProfiles.Fogra39, preset.Image.CmykProfile);
        Assert.Equal(Json(store.Profiles), profilesBefore);
        // Where a new library has it: directly before WEBP, after JPG 70%.
        var defaults = BuiltInData.CreatePresets().Select(p => p.Id).ToList();
        Assert.True(defaults.IndexOf(BuiltInData.JpgCmykId) > defaults.IndexOf("jpg-70"));
        var stored = store.Presets.Select(p => p.Id).ToList();
        Assert.Equal("jpg-70", stored[stored.IndexOf(BuiltInData.JpgCmykId) - 1]);
        Assert.Equal(AppSettings.CurrentSchemaVersion, store.Settings.SchemaVersion);
    }

    [Fact]
    public void A_library_that_already_has_the_print_preset_keeps_its_own()
    {
        using var dir = new TempDir();
        {
            var saved = new UserDataStore(dir.Path);
            saved.Load();
            var savedPreset = saved.FindPreset(BuiltInData.JpgCmykId)!;
            savedPreset.Image.CmykProfile = PrinterProfiles.Swop;
            savedPreset.Image.Quality = 77;
            saved.SaveSettings();
            saved.SaveLibrary();
            var settingsPath = Path.Combine(dir.Path, "settings.json");
            var settings = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(settingsPath))!.AsObject();
            settings["schemaVersion"] = 167;
            File.WriteAllText(settingsPath, settings.ToJsonString());
        }

        var store = new UserDataStore(dir.Path);
        store.Load();

        var preset = store.FindPreset(BuiltInData.JpgCmykId)!;
        Assert.Equal((PrinterProfiles.Swop, 77), (preset.Image.CmykProfile, preset.Image.Quality));
    }
}
