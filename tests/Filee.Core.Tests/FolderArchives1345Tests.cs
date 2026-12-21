// Folder archives in Juanvert: the archive presets and the folders donut were removed (archives are the job of NanaZip),
// so only a copy-to-folder preset accepts folders, and an old library's migration neither brings the donut back
// nor takes a folders donut the user made their own.

using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public sealed class FolderArchives1345Tests
{
    [Fact]
    public void Only_a_copy_to_folder_preset_accepts_folders()
    {
        var copy = BuiltInData.CreatePresets().Single(p => p.Id == "save-browser");
        Assert.True(BuiltInData.AcceptsFolders(copy));
        foreach (var target in new[] { "zip", "7z", "tar", "tgz", "tbz2", "txz", "gz", "bz2", "xz", "pdf", "png" })
            Assert.False(BuiltInData.AcceptsFolders(new Preset { TargetFormat = target }), target);
        Assert.False(BuiltInData.AcceptsFolders(new Preset { TargetFormat = Preset.GroupTarget, Kind = PresetKind.Group }));
    }

    [Fact]
    public void A_new_library_has_no_folders_donut_and_migration_does_not_bring_it_back()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        Assert.DoesNotContain(profiles, p => p.Id == "folders");
        Assert.DoesNotContain(presets, p => p.Id is "to-iso" or "to-zip" or "zip-all");

        Assert.False(SettingsMigrations.ApplyToLibrary(83, presets, profiles));

        Assert.DoesNotContain(profiles, p => p.Id == "folders");
        Assert.DoesNotContain(presets, p => p.Id is "to-iso" or "to-zip" or "zip-all");
    }

    [Fact]
    public void Migration_preserves_a_custom_folders_donut_and_a_deleted_one_stays_deleted()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var mine = BuiltInData.FoldersProfile();
        mine.Name = "My folders";
        mine.PresetIds = ["to-png"];
        profiles.Add(mine);

        SettingsMigrations.ApplyToLibrary(83, presets, profiles);
        Assert.Equal(["to-png"], profiles.Single(p => p.Id == "folders").PresetIds);

        profiles.Remove(mine);
        SettingsMigrations.ApplyToLibrary(83, presets, profiles);
        Assert.DoesNotContain(profiles, p => p.Id == "folders");
    }
}
