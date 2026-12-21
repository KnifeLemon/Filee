using System.Text.Json;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public partial class UserDataStoreTests
{
    [Fact]
    public void A_library_with_the_schema_58_defaults_loads_unchanged() => AssertKeptAsBefore("Defaults", import: false);

    [Fact]
    public void A_bundle_with_the_schema_58_defaults_imports_unchanged() => AssertKeptAsBefore("Defaults", import: true);

    [Fact]
    public void A_library_the_user_edited_loads_unchanged() => AssertKeptAsBefore("Edited", import: false);

    [Fact]
    public void A_bundle_the_user_edited_imports_unchanged() => AssertKeptAsBefore("Edited", import: true);

    [Fact]
    public void Version_17_libraries_with_the_old_fronts_get_the_schema_58_defaults() => AssertKeptAsBefore("PdfBefore18", import: false);

    [Fact]
    public void A_bundle_with_the_pdf_front_before_18_keeps_it_and_gets_the_schema_58_back_faces() => AssertKeptAsBefore("PdfBefore18", import: true);

    [Fact]
    public void A_schema_58_donut_without_a_back_face_gets_its_schema_58_one_on_loading() => AssertKeptAsBefore("DefaultWithoutBack", import: false);

    [Fact]
    public void A_schema_58_donut_without_a_back_face_gets_its_schema_58_one_on_import() => AssertKeptAsBefore("DefaultWithoutBack", import: true);

    [Fact]
    public void A_donut_of_the_user_without_a_back_face_gets_an_empty_one_on_loading() => AssertKeptAsBefore("UserWithoutBack", import: false);

    [Fact]
    public void A_donut_of_the_user_without_a_back_face_gets_an_empty_one_on_import() => AssertKeptAsBefore("UserWithoutBack", import: true);

    [Fact]
    public void Version_29_libraries_with_the_schema_58_fronts_get_the_schema_58_back_faces() => AssertKeptAsBefore("Schema29", import: false);

    // The expected library is built from ProfilesSchema58() and CreatePresets() plus the change of the case, the
    // Juanvert prune and, on loading only, the schema 144 AI cut-out slice (see Pruned), never by Load, Import or
    // the migrations. An import runs no migration, so a bundle keeps its faces as written, pruned only.
    private static void AssertKeptAsBefore(string scenario, bool import)
    {
        using var dir = new TempDir();
        var input = Schema58LibraryFor(scenario);
        var store = new UserDataStore(dir.Path);
        if (import)
        {
            store.Load();
            // The receiving library is part of the input, not a new installation's changing defaults.
            var library = Schema58Library();
            store.Profiles.Clear();
            store.Profiles.AddRange(library.Profiles);
            store.Presets.Clear();
            store.Presets.AddRange(library.Presets);
            var bundlePath = Path.Combine(dir.Path, "bundle.json");
            File.WriteAllText(bundlePath, JsonSerializer.Serialize(input, FileeJsonContext.Default.PresetBundle));
            store.Import(bundlePath);
        }
        else
        {
            File.WriteAllText(Path.Combine(dir.Path, "settings.json"), JsonSerializer.Serialize(
                new AppSettings { SchemaVersion = scenario switch { "PdfBefore18" => 17, "Schema29" => 29, _ => 58 } },
                FileeJsonContext.Default.AppSettings));
            File.WriteAllText(Path.Combine(dir.Path, "profiles.json"), JsonSerializer.Serialize(input.Profiles, FileeJsonContext.Default.ListToolbarProfile));
            File.WriteAllText(Path.Combine(dir.Path, "presets.json"), JsonSerializer.Serialize(input.Presets, FileeJsonContext.Default.ListPreset));
            store.Load();
        }
        var expected = scenario switch
        {
            "PdfBefore18" => PdfBefore18Kept(import),
            "Edited" => Pruned(Schema58LibraryFor("Edited"), migrated: !import),
            "UserWithoutBack" => Pruned(UserWithoutBackKept(), migrated: !import),
            _ => Pruned(Schema58Library(), migrated: !import),
        };
        Assert.Equal(JsonSerializer.Serialize(expected.Profiles, FileeJsonContext.Default.ListToolbarProfile),
            JsonSerializer.Serialize(store.Profiles, FileeJsonContext.Default.ListToolbarProfile));
        Assert.Equal(JsonSerializer.Serialize(expected.Presets, FileeJsonContext.Default.ListPreset),
            JsonSerializer.Serialize(store.Presets, FileeJsonContext.Default.ListPreset));
    }

    private static PresetBundle Schema58Library() =>
        new() { Profiles = BuiltInData.ProfilesSchema58(), Presets = BuiltInData.CreatePresets() };

    private static PresetBundle Schema58LibraryFor(string scenario)
    {
        var library = Schema58Library();
        var (profiles, presets) = (library.Profiles, library.Presets);
        if (scenario == "Edited")
        {
            var images = profiles.Single(p => p.Id == "images");
            images.PresetIds.Reverse();
            images.PresetIds.RemoveAt(2);
            profiles.Insert(0, new ToolbarProfile
            {
                Id = "mine",
                Name = "My images",
                Extensions = ["xyz"],
                PresetIds = ["to-png"],
                BackPresetIds = ["to-webp"],
            });
            var png = presets.Single(p => p.Id == "to-png");
            png.Name = "My PNG";
            png.Image.Quality = 42;
            png.Image.Resize = ResizeMode.Percent;
            png.Image.ResizePercent = 75;
        }
        if (scenario == "PdfBefore18")
        {
            profiles.Single(p => p.Id == "pdf").PresetIds = [.. BuiltInData.PdfDonutBefore18];
            foreach (var profile in profiles)
                profile.BackPresetIds = null;
            presets.RemoveAll(p => p.Id == "pdf-slides");
            profiles.RemoveAll(p => p.Id == "geo");
        }
        if (scenario == "DefaultWithoutBack")
            foreach (var profile in profiles.Where(p => p.Id is "images" or "pdf"))
                profile.BackPresetIds = null;
        if (scenario == "UserWithoutBack")
            profiles.Insert(0, new ToolbarProfile { Id = "mine", Name = "Mine", Extensions = ["xyz"], PresetIds = ["to-png"] });
        if (scenario == "Schema29")
            foreach (var profile in profiles)
                profile.BackPresetIds = null;
        return library;
    }

    // The PDF front before schema 18 stays as it was, minus the slices Juanvert removed (EPUB, HWPX, HWP); the
    // PPTX slides preset and the geospatial donut do not come back, on loading or on import.
    private static PresetBundle PdfBefore18Kept(bool import)
    {
        var library = Schema58Library();
        library.Profiles.Single(p => p.Id == "pdf").PresetIds = [.. BuiltInData.PdfDonutBefore18];
        return Pruned(library, migrated: !import);
    }

    /// <summary>
    /// A schema 58 library as Juanvert keeps it: the built-in donuts outside the scope are pruned, and so is every
    /// slice that pointed at a removed built-in preset or at a preset the library no longer has. Donuts and presets
    /// the user made stay, and a back face that was missing comes back as the schema 58 one, pruned the same way.
    /// Loading an old library (<paramref name="migrated"/>) also runs schema 144: the AI cut-out slice goes on the
    /// images back face after "Cut out" when that face holds it, the front doesn't, and there is room. The fixture
    /// presets already hold the AI preset, so only the slice is new here; an import adds neither.
    /// </summary>
    private static PresetBundle Pruned(PresetBundle library, bool migrated)
    {
        var presetIds = library.Presets.Select(p => p.Id).ToHashSet();
        var removed = BuiltInData.RemovedBuiltInPresets.Select(p => p.Id).ToHashSet();
        bool Kept(string id) => presetIds.Contains(id) && !removed.Contains(id);
        var frozen = BuiltInData.ProfilesSchema58().ToDictionary(p => p.Id);
        library.Profiles.RemoveAll(p => BuiltInData.OutOfScopeProfileIds.Contains(p.Id) && string.IsNullOrEmpty(p.Name));
        foreach (var profile in library.Profiles)
        {
            profile.PresetIds = profile.PresetIds.Where(Kept).Distinct().Take(ToolbarProfile.MaxSlices).ToList();
            var back = profile.BackPresetIds
                ?? (frozen.TryGetValue(profile.Id, out var builtIn) ? builtIn.BackPresetIds ?? [] : []);
            profile.BackPresetIds = back.Where(Kept).Distinct().Take(ToolbarProfile.MaxSlices).ToList();
        }
        foreach (var group in library.Presets.Where(p => p.IsGroup))
            group.SubPresetIds = group.SubPresetIds.Where(Kept).Distinct().Take(Preset.MaxSubPresets).ToList();
        if (migrated && library.Profiles.FirstOrDefault(p => p.Id == "images") is { BackPresetIds: { } imagesBack } images
            && imagesBack.Contains("remove-background") && !imagesBack.Contains("remove-background-ai")
            && !images.PresetIds.Contains("remove-background-ai") && imagesBack.Count < ToolbarProfile.MaxSlices)
            imagesBack.Insert(imagesBack.IndexOf("remove-background") + 1, "remove-background-ai");
        return library;
    }

    private static PresetBundle UserWithoutBackKept()
    {
        var library = Schema58LibraryFor("UserWithoutBack");
        library.Profiles.Single(p => p.Id == "mine").BackPresetIds = [];
        return library;
    }
}
