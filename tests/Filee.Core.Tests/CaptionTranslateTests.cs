// Video → translated subtitles in one step (#1743): Whisper writes the SRT (or TXT), then the translator writes it in
// another language, in one route. Without a local AI the transcription is kept untranslated, with a notice.

using Filee.Core.Conversion;
using Filee.Core.Presets;

namespace Filee.Core.Tests;

public class CaptionTranslateTests
{
    private static string Steps(Route? route) => string.Join(", ", route!.Steps.Select(s => $"{s.Converter.Id}:{s.From}→{s.To}"));

    private static FakeConverter Whisper() => new("whisper", new ConversionEdge("mp4", "srt", Caption: true), new ConversionEdge("mp4", "txt", Caption: true));

    private static FakeConverter Translator() => new("translator", new ConversionEdge("srt", "srt", Translate: true), new ConversionEdge("txt", "txt", Translate: true));

    private static Preset Captions(string target = "srt") => new()
    {
        TargetFormat = target,
        Media = { Caption = true, TranslateCaptions = true },
        Translate = { TargetLanguage = "ar" },
    };

    private static async Task<ConversionJob> RunAsync(Preset preset, string source, params IConverter[] engines)
    {
        await using var queue = new JobQueue(new ConverterCatalog(engines));
        var job = new ConversionJob([source], preset, "Test");
        await queue.RunAsync(job);
        return job;
    }

    private static string Problems(ConversionJob job) => string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}"));

    [Fact]
    public void The_route_captions_then_translates_the_same_format()
    {
        var planner = new RoutePlanner([Whisper(), Translator()]);

        Assert.Equal("whisper:mp4→srt, translator:srt→srt", Steps(planner.Plan("mp4", "srt", caption: true, translate: true)));
        Assert.Equal("whisper:mp4→txt, translator:txt→txt", Steps(planner.Plan("mp4", "txt", caption: true, translate: true)));
        Assert.Equal("whisper:mp4→srt", Steps(planner.Plan("mp4", "srt", caption: true)));
        // Without the translator there's no route, rather than untranslated captions without a word.
        Assert.Null(new RoutePlanner([Whisper()]).Plan("mp4", "srt", caption: true, translate: true));
    }

    [Fact]
    public void It_is_a_field_of_its_own_and_off_by_default()
    {
        var builtIn = BuiltInData.CreatePresets().Single(p => p.Id == "caption-video");
        Assert.False(builtIn.Media.TranslateCaptions);
        Assert.False(builtIn.Media.KeepOriginalCaptions);
        // Translate.Enabled stays off: an older Filee, which doesn't know the field, makes the plain subtitles.
        Assert.False(Captions().Translate.Enabled);
    }

    [Fact]
    public async Task A_video_becomes_one_translated_srt_named_after_the_language()
    {
        using var dir = new TempDir();
        var clip = dir.File("clip.mp4");
        var whisper = Whisper();
        var translator = Translator();

        var job = await RunAsync(Captions(), clip, whisper, translator);

        Assert.True(job.State == JobState.Completed, Problems(job));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("clip.ar.srt", Path.GetFileName(output));
        Assert.Contains("by translator", File.ReadAllText(output));
        Assert.Equal("ar", Assert.Single(translator.Presets).Translate.TargetLanguage);
        Assert.Single(whisper.Presets);
    }

    [Fact]
    public async Task Plain_text_is_translated_too()
    {
        using var dir = new TempDir();
        var clip = dir.File("talk.mp4");

        var job = await RunAsync(Captions("txt"), clip, Whisper(), Translator());

        Assert.True(job.State == JobState.Completed, Problems(job));
        Assert.Equal("talk.ar.txt", Path.GetFileName(Assert.Single(job.Outputs)));
    }

    [Fact]
    public async Task A_name_pattern_of_the_preset_wins()
    {
        using var dir = new TempDir();
        var clip = dir.File("clip.mp4");
        var preset = Captions();
        preset.Output.FileNamePattern = "{name}_subs";

        var job = await RunAsync(preset, clip, Whisper(), Translator());

        Assert.True(job.State == JobState.Completed, Problems(job));
        Assert.Equal("clip_subs.srt", Path.GetFileName(Assert.Single(job.Outputs)));
    }

    [Fact]
    public async Task Keep_the_original_saves_both()
    {
        using var dir = new TempDir();
        var clip = dir.File("clip.mp4");
        var preset = Captions();
        preset.Media.KeepOriginalCaptions = true;

        var job = await RunAsync(preset, clip, Whisper(), Translator());

        Assert.True(job.State == JobState.Completed, Problems(job));
        Assert.Equal(["clip.ar.srt", "clip.srt"], job.Outputs.Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Contains("by whisper", File.ReadAllText(job.Outputs.Single(o => Path.GetFileName(o) == "clip.srt")));
        Assert.Contains("by translator", File.ReadAllText(job.Outputs.Single(o => Path.GetFileName(o) == "clip.ar.srt")));
    }

    [Theory]
    [InlineData("error.translation_needs_engine")]
    [InlineData("engines.package.translator.no_model")]
    [InlineData("error.translation_needs_server")]
    [InlineData("error.ai_server_no_model")]
    public async Task Without_a_local_ai_the_transcription_is_kept_with_a_notice(string reason)
    {
        using var dir = new TempDir();
        var clip = dir.File("clip.mp4");
        var translator = Translator();
        translator.Failure = new ConversionRefusedException(reason);
        var preset = Captions();
        preset.Media.KeepOriginalCaptions = true; // still one file: the untranslated one

        var job = await RunAsync(preset, clip, Whisper(), translator);

        Assert.True(job.State == JobState.Completed, Problems(job));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("clip.srt", Path.GetFileName(output));
        Assert.Contains("by whisper", File.ReadAllText(output));
        Assert.Equal("notice.captions_not_translated", Assert.Single(job.Files).NoticeKey);
    }

    [Fact]
    public async Task Without_a_running_translator_the_captions_are_kept_with_a_notice()
    {
        using var dir = new TempDir();
        var clip = dir.File("clip.mp4");
        // Ollama not running: the translator isn't in the planner at all.
        var translator = Translator();
        translator.Available = false;

        var job = await RunAsync(Captions(), clip, Whisper(), translator);

        Assert.True(job.State == JobState.Completed, Problems(job));
        var output = Assert.Single(job.Outputs);
        Assert.Equal("clip.srt", Path.GetFileName(output));
        Assert.Contains("by whisper", File.ReadAllText(output));
        Assert.Equal("notice.captions_not_translated", Assert.Single(job.Files).NoticeKey);
        Assert.Empty(translator.Presets);
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("a/b")]
    [InlineData("zz-not-a-language")]
    public async Task A_hand_edited_language_code_is_not_put_in_the_name(string language)
    {
        using var dir = new TempDir();
        var clip = dir.File("clip.mp4");
        var preset = Captions();
        preset.Translate.TargetLanguage = language;

        var job = await RunAsync(preset, clip, Whisper(), Translator());

        var output = Assert.Single(job.Outputs);
        Assert.Equal("clip.srt", Path.GetFileName(output));
        Assert.Equal(dir.Path, Path.GetDirectoryName(output));
    }

    [Fact]
    public async Task Another_translation_error_still_fails_the_file()
    {
        using var dir = new TempDir();
        var clip = dir.File("clip.mp4");
        var translator = Translator();
        translator.Failure = new ConversionRefusedException("error.translation_empty_response");

        var job = await RunAsync(Captions(), clip, Whisper(), translator);

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Equal("error.translation_empty_response", file.ErrorKey);
        Assert.Empty(job.Outputs);
    }

    [Fact]
    public async Task Without_the_option_only_whisper_runs()
    {
        using var dir = new TempDir();
        var clip = dir.File("clip.mp4");
        var translator = Translator();
        var preset = Captions();
        preset.Media.TranslateCaptions = false;

        var job = await RunAsync(preset, clip, Whisper(), translator);

        Assert.True(job.State == JobState.Completed, Problems(job));
        Assert.Equal("clip.srt", Path.GetFileName(Assert.Single(job.Outputs)));
        Assert.Empty(translator.Presets);
    }
}
