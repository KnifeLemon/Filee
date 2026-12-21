// The Verto rename: identity names, and the one-time copy from the Juanvert data folders.

using Filee.Core.Settings;

namespace Filee.Core.Tests;

public sealed class AppIdentityTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("verto-identity-tests-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    private string Folder(params string[] parts) =>
        Directory.CreateDirectory(Path.Combine([_root, .. parts])).FullName;

    [Fact]
    public void The_identity_is_verto_with_juanvert_kept_only_as_the_legacy_name()
    {
        Assert.Equal("Verto", AppIdentity.Name);
        Assert.Equal("Verto", AppIdentity.DataFolderName);
        Assert.Equal("VertoData", AppIdentity.PortableDataFolderName);
        Assert.Equal("verto.portable", AppIdentity.PortableMarkerName);
        Assert.Equal("VERTO_DATA_DIR", AppIdentity.DataDirectoryVariable);
        Assert.Equal("Juanvert", AppIdentity.LegacyName);
        Assert.Equal("juanvert.portable", AppIdentity.LegacyPortableMarkerName);
        Assert.Equal("JUANVERT_DATA_DIR", AppIdentity.LegacyDataDirectoryVariable);
        Assert.EndsWith(Path.Combine("Verto"), AppIdentity.RoamingDataDirectory);
        Assert.EndsWith(Path.Combine("Verto"), AppIdentity.LocalDataDirectory);
    }

    [Fact]
    public void Migration_copies_settings_presets_and_the_rmbg_model_without_touching_the_legacy_folders()
    {
        var legacyRoaming = Folder("roaming", "Juanvert");
        var legacyLocal = Folder("local", "Juanvert");
        var roaming = Path.Combine(_root, "roaming", "Verto");
        var local = Path.Combine(_root, "local", "Verto");
        File.WriteAllText(Path.Combine(legacyRoaming, "settings.json"), "settings");
        File.WriteAllText(Path.Combine(legacyRoaming, "presets.json"), "presets");
        var model = Folder("local", "Juanvert", "models", "rmbg-1.4");
        File.WriteAllText(Path.Combine(model, "model.onnx"), "weights");

        AppIdentity.MigrateLegacyData(roaming, legacyRoaming, local, legacyLocal);

        Assert.Equal("settings", File.ReadAllText(Path.Combine(roaming, "settings.json")));
        Assert.Equal("presets", File.ReadAllText(Path.Combine(roaming, "presets.json")));
        Assert.Equal("weights", File.ReadAllText(Path.Combine(local, "models", "rmbg-1.4", "model.onnx")));
        Assert.Equal("settings", File.ReadAllText(Path.Combine(legacyRoaming, "settings.json")));
        Assert.True(File.Exists(Path.Combine(model, "model.onnx")));
    }

    [Fact]
    public void Migration_never_overwrites_and_runs_only_once()
    {
        var legacyRoaming = Folder("roaming", "Juanvert");
        var roaming = Folder("roaming", "Verto");
        var local = Path.Combine(_root, "local", "Verto");
        var legacyLocal = Path.Combine(_root, "local", "Juanvert");
        File.WriteAllText(Path.Combine(legacyRoaming, "settings.json"), "old");
        File.WriteAllText(Path.Combine(roaming, "settings.json"), "newer");

        AppIdentity.MigrateLegacyData(roaming, legacyRoaming, local, legacyLocal);
        Assert.Equal("newer", File.ReadAllText(Path.Combine(roaming, "settings.json")));

        // After the marker, even a file deleted from Verto is not copied back from Juanvert.
        File.Delete(Path.Combine(roaming, "settings.json"));
        AppIdentity.MigrateLegacyData(roaming, legacyRoaming, local, legacyLocal);
        Assert.False(File.Exists(Path.Combine(roaming, "settings.json")));
    }

    [Fact]
    public void A_fresh_install_without_juanvert_folders_creates_nothing()
    {
        var roaming = Path.Combine(_root, "roaming", "Verto");
        var local = Path.Combine(_root, "local", "Verto");
        AppIdentity.MigrateLegacyData(roaming, Path.Combine(_root, "roaming", "Juanvert"),
            local, Path.Combine(_root, "local", "Juanvert"));
        Assert.False(Directory.Exists(roaming));
        Assert.False(Directory.Exists(local));
    }
}
