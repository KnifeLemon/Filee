// The extra whisper-cli arguments in settings.json: empty by default, kept across a save and load.

using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class WhisperExtraArgumentsSettingsTests
{
    private static UserDataStore NewStore(TempDir dir)
    {
        var store = new UserDataStore(dir.Path);
        store.Load();
        return store;
    }

    [Fact]
    public void They_are_empty_by_default()
    {
        using var dir = new TempDir();
        Assert.Equal("", NewStore(dir).Settings.WhisperExtraArguments);
        Assert.Equal("", new AppSettings().WhisperExtraArguments);
    }

    [Fact]
    public void Settings_from_before_it_load_with_none()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"), $$"""{ "schemaVersion": {{AppSettings.CurrentSchemaVersion}} }""");
        Assert.Equal("", NewStore(dir).Settings.WhisperExtraArguments);
    }

    [Fact]
    public void They_are_saved_and_loaded_again()
    {
        using var dir = new TempDir();
        var store = NewStore(dir);
        store.Settings.WhisperExtraArguments = "--vad -vm \"C:\\models\\silero.bin\" -sns";
        store.SaveSettings();
        Assert.Equal("--vad -vm \"C:\\models\\silero.bin\" -sns", NewStore(dir).Settings.WhisperExtraArguments);
    }
}
