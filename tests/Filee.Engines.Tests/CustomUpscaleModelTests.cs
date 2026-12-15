// Custom upscaling models (#1869): a .param/.bin pair the user adds, listed with the scale asked once, checked against
// its recorded SHA-256 before each run, and never sent to the downloader. The tests use unique ids in the real
// custom folder and remove them again.

using Filee.Core.Conversion;
using Filee.Engines.Upscale;
using Xunit;

namespace Filee.Engines.Tests;

public sealed class CustomUpscaleModelTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("filee-upscale-model-").FullName;
    private readonly string _id = "MyAnime_x2-" + Guid.NewGuid().ToString("N")[..8];

    public void Dispose()
    {
        UpscaleModels.Uninstall(_id);
        Directory.Delete(_dir, recursive: true);
    }

    private string Pair(string id)
    {
        var param = Path.Combine(_dir, id + ".param");
        File.WriteAllText(param, "7767517\n1 1\nInput input 0 1 data\n");
        File.WriteAllBytes(Path.ChangeExtension(param, ".bin"), [1, 2, 3, 4, 5]);
        return param;
    }

    [Fact]
    public void An_added_model_is_listed_with_its_scale_and_runs_from_the_custom_folder()
    {
        var added = UpscaleModels.AddCustom(Pair(_id), 2);

        var listed = Assert.Single(UpscaleModels.Choices, m => m.Id == _id);
        Assert.True(listed.IsCustom);
        Assert.Equal(2, listed.Scale);
        Assert.Equal(added.BinSha256, listed.BinSha256);
        Assert.Null(UpscaleModels.Find(_id)); // not curated: never downloaded
        Assert.True(UpscaleModels.IsInstalled(_id));
        Assert.True(UpscaleModels.IsUsable(_id));
        Assert.Equal(UpscaleModels.CustomRoot, UpscaleModels.VerifyCustom(listed));
        Assert.True(File.Exists(Path.Combine(UpscaleModels.CustomRoot, _id + ".bin")));

        // upscayl-bin is told the model's own scale; the curated 4× models keep their command line.
        var args = UpscalerEngine.Arguments("in.png", "out.png", UpscaleModels.CustomRoot, _id, 4, 0, listed.Scale);
        Assert.Equal("2", args[args.IndexOf("-z") + 1]);
        Assert.DoesNotContain("-z", UpscalerEngine.Arguments("in.png", "out.png", "m", UpscaleModels.Default, 4));

        UpscaleModels.Uninstall(_id);
        Assert.DoesNotContain(UpscaleModels.Choices, m => m.Id == _id);
        Assert.False(File.Exists(Path.Combine(UpscaleModels.CustomRoot, _id + ".bin")));
        Assert.False(UpscaleModels.IsUsable(_id));
    }

    [Fact]
    public void A_changed_bin_is_refused()
    {
        var model = UpscaleModels.AddCustom(Pair(_id), 4);
        File.WriteAllBytes(Path.Combine(UpscaleModels.CustomRoot, model.BinFileName), [9, 9, 9, 9, 9]);

        var e = Assert.Throws<ConversionRefusedException>(() => UpscaleModels.VerifyCustom(model));
        Assert.Equal("error.upscale_model_changed", e.ErrorKey);
    }

    [Fact]
    public void A_list_another_program_has_open_is_no_error_and_is_not_written_over()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows keeps other readers out of an open file.");
        UpscaleModels.AddCustom(Pair(_id), 2);
        var list = Path.Combine(UpscaleModels.CustomRoot, "models.json");
        using (new FileStream(list, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.DoesNotContain(UpscaleModels.Choices, m => m.Id == _id);
            Assert.Contains(UpscaleModels.Choices, m => m.Id == UpscaleModels.Default);
            Assert.False(UpscaleModels.IsUsable(_id));
            // Adding one now would lose the models on the list; it leaves no files behind either.
            Assert.Throws<IOException>(() => UpscaleModels.AddCustom(Pair("Another_x2-" + _id), 2));
            Assert.False(File.Exists(Path.Combine(UpscaleModels.CustomRoot, "Another_x2-" + _id + ".param")));
        }
        Assert.Contains(UpscaleModels.Choices, m => m.Id == _id);
    }

    [Fact]
    public async Task A_model_not_added_here_fails_without_a_download()
    {
        Assert.False(UpscaleModels.IsUsable("NotAddedHere-" + _id));
        Assert.True(UpscaleModels.IsUsable(null));
        Assert.True(UpscaleModels.IsUsable(UpscaleModels.Default));
        if (UpscalerConverter.LocateExecutable() is null)
            return; // the engine refuses first without upscayl-bin
        var e = await Assert.ThrowsAsync<ConversionRefusedException>(() => new UpscalerEngine().UpscaleAsync(
            Pair("in"), Path.Combine(_dir, "out.png"), "png", "png", "NotAddedHere-" + _id, 4, 0, _dir, new(),
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal("error.upscale_model_missing", e.ErrorKey);
    }

    [Theory]
    [InlineData("_hidden")]
    [InlineData("has space")]
    [InlineData(UpscaleModels.Default)]
    public void A_name_that_cant_be_a_custom_id_is_refused(string id)
    {
        var e = Assert.Throws<ConversionRefusedException>(() => UpscaleModels.AddCustom(Pair(id), 4));
        Assert.Equal(id == UpscaleModels.Default ? "upscale.add_model_taken" : "upscale.add_model_bad_name", e.ErrorKey);
        Assert.DoesNotContain(UpscaleModels.Choices, m => m.IsCustom && m.Id == id);
    }

    [Fact]
    public void A_param_without_its_bin_is_refused()
    {
        var param = Pair(_id);
        File.Delete(Path.ChangeExtension(param, ".bin"));

        var e = Assert.Throws<ConversionRefusedException>(() => UpscaleModels.AddCustom(param, 4));
        Assert.Equal("upscale.add_model_no_bin", e.ErrorKey);
    }
}
