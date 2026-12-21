// G-code toolpaths (.gcode, .gco, .ngc) left with the CAD and 3D formats in Juanvert: the format is not
// registered and its extensions are not taken. The view option stays on Preset, so a preset that carries it
// still round-trips by name and reads leniently.

using System.Text.Json;
using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class GcodeFormatTests
{
    [Theory]
    [InlineData("benchy.gcode")]
    [InlineData("PART.GCO")]
    [InlineData("pocket.ngc")]
    public void G_code_extensions_are_not_taken_in_juanvert(string file)
    {
        Assert.Null(FormatRegistry.FindById("gcode"));
        Assert.Null(FormatRegistry.Detect(file));
    }

    [Theory]
    [InlineData("file.nc")] // CNC G-code and NetCDF alike (#562): Filee doesn't guess
    [InlineData("game.tap")] // also cassette images of old home computers
    [InlineData("Expr.g")] // also ANTLR grammars and GAP; RepRapFirmware's macros seldom draw anything
    public void Ambiguous_extensions_are_not_taken(string file)
    {
        Assert.Null(FormatRegistry.Detect(file));
    }

    [Fact]
    public void The_view_is_saved_by_name_and_read_leniently()
    {
        var preset = new Preset { TargetFormat = "png", Gcode = { View = GcodeView.Thumbnail } };

        var json = JsonSerializer.Serialize(preset, FileeJsonContext.Default.Preset);

        Assert.Contains("\"view\": \"Thumbnail\"", json);
        Assert.Equal(GcodeView.Thumbnail, JsonSerializer.Deserialize(json, FileeJsonContext.Default.Preset)!.Gcode.View);
        var copy = preset.Clone();
        copy.Gcode.View = GcodeView.Isometric;
        Assert.Equal(GcodeView.Thumbnail, preset.Gcode.View); // the copy has its own options

        // A preset saved before the option draws from above; so does a view from a newer Filee.
        Assert.Equal(GcodeView.Top, JsonSerializer.Deserialize("""{"targetFormat":"png"}""", FileeJsonContext.Default.Preset)!.Gcode.View);
        Assert.Equal(GcodeView.Top, JsonSerializer.Deserialize("""{"targetFormat":"png","gcode":{"view":"Side"}}""", FileeJsonContext.Default.Preset)!.Gcode.View);
    }
}
