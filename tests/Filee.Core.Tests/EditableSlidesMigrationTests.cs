// Editable slides (#1150) are on by default: a PPTX preset somebody made or changed in a Filee from before the option
// keeps its picture slides, in a library on loading (schema 140) and in a bundle from before it on importing. The
// built-in "PPTX (slides)" preset itself is out of Juanvert's scope (PPTX is not a target), so the prune of schema
// 143 removes it from an old library and an old bundle does not bring it back.

using System.Text.Json.Nodes;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class EditableSlidesMigrationTests
{
    [Fact]
    public void A_users_pptx_preset_keeps_picture_slides_and_the_built_in_one_is_pruned()
    {
        var presets = BuiltInData.CreatePresets();
        // As an older Filee saved the built-in: id and name key, nothing renamed.
        presets.Add(new Preset { Id = "pdf-slides", Name = "", NameKey = "preset.pdf_slides", TargetFormat = "pptx" });
        presets.Add(new Preset { Id = "my-deck", Name = "My deck", TargetFormat = "pptx" });
        presets.Add(new Preset { Id = "my-png", Name = "My PNG", TargetFormat = "png" });

        Assert.True(SettingsMigrations.ApplyToLibrary(139, presets, BuiltInData.CreateProfiles()));
        Assert.DoesNotContain(presets, p => p.Id == "pdf-slides");
        Assert.False(presets.Single(p => p.Id == "my-deck").Pdf.EditableSlides);
        Assert.True(presets.Single(p => p.Id == "my-png").Pdf.EditableSlides); // no slides to keep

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
        json["presets"]!.AsArray().Add(new JsonObject
        {
            ["id"] = "pdf-slides", ["name"] = "", ["nameKey"] = "preset.pdf_slides", ["targetFormat"] = "pptx",
        });
        File.WriteAllText(bundle, json.ToJsonString());

        using var other = new TempDir();
        var target = new UserDataStore(other.Path);
        target.Load();
        target.Import(bundle);

        Assert.Equal(editable, target.Presets.Single(p => p.Id == "their-deck").Pdf.EditableSlides);
        Assert.DoesNotContain(target.Presets, p => p.Id == "pdf-slides"); // removed in Juanvert, not brought back
    }
}
