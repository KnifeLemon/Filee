// Editable slides (#1150) are on by default: new presets and the built-in ones as they ship get them, but a PPTX
// preset somebody made or changed in a Filee from before the option keeps its picture slides, in a library on loading
// (schema 140) and in a bundle from before it on importing.

using System.Text.Json.Nodes;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class EditableSlidesMigrationTests
{
    private static Preset Slides(List<Preset> presets) => presets.Single(p => p.Id == "pdf-slides");

    [Fact]
    public void The_built_in_preset_as_it_ships_gets_editable_slides_and_changed_or_own_ones_keep_pictures()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        presets.Add(new Preset { Id = "my-deck", Name = "My deck", TargetFormat = "pptx" });
        presets.Add(new Preset { Id = "my-png", Name = "My PNG", TargetFormat = "png" });

        Assert.True(SettingsMigrations.ApplyToLibrary(139, presets, profiles));
        Assert.True(Slides(presets).Pdf.EditableSlides);
        Assert.False(presets.Single(p => p.Id == "my-deck").Pdf.EditableSlides);
        Assert.True(presets.Single(p => p.Id == "my-png").Pdf.EditableSlides); // no slides to keep

        var changed = BuiltInData.CreatePresets();
        Slides(changed).Image.Quality = 75;
        Assert.True(SettingsMigrations.ApplyToLibrary(139, changed, BuiltInData.CreateProfiles()));
        Assert.False(Slides(changed).Pdf.EditableSlides);

        // Once: a library saved with the option keeps what its user chose.
        var current = BuiltInData.CreatePresets();
        current.Add(new Preset { Id = "my-deck", Name = "My deck", TargetFormat = "pptx" });
        Assert.False(SettingsMigrations.ApplyToLibrary(AppSettings.CurrentSchemaVersion, current, BuiltInData.CreateProfiles()));
        Assert.True(current.Single(p => p.Id == "my-deck").Pdf.EditableSlides);
    }

    [Theory]
    [InlineData(121, false)]
    [InlineData(139, false)]
    [InlineData(null, false)]
    [InlineData(SettingsMigrations.EditableSlidesSchema, true)]
    public void A_bundle_from_before_editable_slides_imports_picture_slides(int? schema, bool editable)
    {
        using var dir = new TempDir();
        var store = new UserDataStore(dir.Path);
        store.Load();
        var bundle = Path.Combine(dir.Path, "bundle.json");
        store.Export(bundle);
        var json = JsonNode.Parse(File.ReadAllText(bundle))!.AsObject();
        json["settingsSchema"] = schema;
        json["presets"]!.AsArray().Add(new JsonObject { ["id"] = "their-deck", ["name"] = "Their deck", ["targetFormat"] = "pptx" });
        File.WriteAllText(bundle, json.ToJsonString());

        using var other = new TempDir();
        var target = new UserDataStore(other.Path);
        target.Load();
        target.Import(bundle);

        Assert.Equal(editable, target.Presets.Single(p => p.Id == "their-deck").Pdf.EditableSlides);
        Assert.True(Slides(target.Presets).Pdf.EditableSlides); // as Filee ships it
    }
}
