using System.Text;
using Filee.Core.Conversion;
using Filee.Engines.Media;

namespace Filee.Engines.Tests;

public class WhisperTests
{
    [Fact]
    public void Whisper_converter_has_correct_metadata_and_caption_edges()
    {
        var converter = new WhisperConverter();

        Assert.Equal("whisper", converter.Id);
        Assert.Equal("Whisper", converter.DisplayName);
        Assert.NotEmpty(converter.Edges);

        // Every edge must produce srt or plain text directly and require the Caption flag
        Assert.All(converter.Edges, edge =>
        {
            Assert.True(edge.Caption);
            Assert.Contains(edge.To, new[] { "srt", "txt" });
        });
        Assert.Equal(converter.Edges.Where(e => e.To == "srt").Select(e => e.From), converter.Edges.Where(e => e.To == "txt").Select(e => e.From));

        // Supports video formats to SRT
        var fromFormats = converter.Edges.Select(e => e.From).ToHashSet();
        Assert.Contains("mp4", fromFormats);
        Assert.Contains("mkv", fromFormats);
        Assert.Contains("mov", fromFormats);
        Assert.Contains("avi", fromFormats);
        Assert.Contains("webm", fromFormats);

        // Supports audio formats to SRT
        Assert.Contains("mp3", fromFormats);
        Assert.Contains("wav", fromFormats);
        Assert.Contains("m4a", fromFormats);
        Assert.Contains("flac", fromFormats);
        Assert.Contains("aac", fromFormats);
        Assert.Contains("ogg", fromFormats);
    }

    [Fact]
    public void Transcript_is_the_spoken_text_without_times()
    {
        // As whisper-cli writes it: a line repeated over several segments, which happens on long pauses.
        var srt = "1\n00:00:00,000 --> 00:00:02,000\n Hello everyone.\n\n2\n00:00:02,000 --> 00:00:04,000\n Today we talk about Filee.\n\n" +
                  "3\n00:00:04,000 --> 00:00:06,000\n Today we talk about Filee.\n\n4\n00:00:06,000 --> 00:00:08,000\n Thank you.\n\n";
        var text = new UTF8Encoding(false).GetString(WhisperConverter.Transcript(Encoding.UTF8.GetBytes(srt))).TrimStart('﻿');

        Assert.Equal("Hello everyone.\r\nToday we talk about Filee.\r\nThank you.\r\n", text);
        // Silence: Whisper's SRT has no cues, and the text is empty like it.
        Assert.Empty(WhisperConverter.Transcript(Encoding.UTF8.GetBytes("\n")));
    }

    [Fact]
    public void Whisper_converter_status_reports_correctly()
    {
        var converter = new WhisperConverter();
        var status = converter.GetStatus();

        Assert.NotNull(status);
        // Every platform: available with a whisper-cli and a model, else "not installed" (Linux and macOS use
        // the user's own copy or one on PATH, #1629).
        if (!status.IsAvailable)
        {
            Assert.Equal("engine.reason.not_installed", status.ReasonKey);
        }
        else
        {
            Assert.True(status.IsAvailable);
        }
    }

    [Fact]
    public void The_largest_model_is_used_even_next_to_the_downloaded_base()
    {
        var root = Directory.CreateTempSubdirectory("filee-whisper-").FullName;
        try
        {
            // Filee downloads base into whisper-model; the user puts small next to it and medium in their own copy's folder.
            var downloaded = Directory.CreateDirectory(Path.Combine(root, "whisper-model")).FullName;
            var own = Directory.CreateDirectory(Path.Combine(root, "own")).FullName;
            Model(downloaded, "ggml-base.bin", 148);
            Assert.Equal(Path.Combine(downloaded, "ggml-base.bin"), WhisperConverter.PickModel([downloaded, own]));

            Model(downloaded, "ggml-small.bin", 466);
            Model(downloaded, "ggml-tiny.bin", 75);
            Assert.Equal(Path.Combine(downloaded, "ggml-small.bin"), WhisperConverter.PickModel([downloaded, own]));

            Model(own, "ggml-medium.bin", 1500);
            Assert.Equal(Path.Combine(own, "ggml-medium.bin"), WhisperConverter.PickModel([downloaded, own, "missing"]));

            // An English-only model is bigger, but would turn speech in other languages into English.
            Model(own, "ggml-large-v3.en.bin", 3000);
            Assert.Equal(Path.Combine(own, "ggml-medium.bin"), WhisperConverter.PickModel([downloaded, own]));
            // Alone, it is still used.
            var english = Directory.CreateDirectory(Path.Combine(root, "english")).FullName;
            Model(english, "ggml-base.en.bin", 148);
            Assert.Equal(Path.Combine(english, "ggml-base.en.bin"), WhisperConverter.PickModel([english]));

            Assert.Null(WhisperConverter.PickModel([Path.Combine(root, "missing")]));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }

        // The size of the model file stands for the model: a few bytes per megabyte keep the test fast.
        static void Model(string dir, string name, int megabytes) =>
            File.WriteAllBytes(Path.Combine(dir, name), new byte[megabytes]);
    }

    [Fact]
    public void Extra_arguments_split_like_a_shell_with_literal_backslashes()
    {
        Assert.Equal(["--vad", "-sns"], WhisperConverter.SplitArguments("--vad -sns"));
        Assert.Equal(["--vad", "-sns"], WhisperConverter.SplitArguments("  --vad    -sns  "));
        Assert.Equal(["--vad", "-vm", @"C:\my models\ggml-silero.bin", "-sns"],
            WhisperConverter.SplitArguments("--vad -vm \"C:\\my models\\ggml-silero.bin\" -sns"));
        Assert.Equal([@"C:\models\x.bin"], WhisperConverter.SplitArguments(@"C:\models\x.bin"));
        Assert.Equal([""], WhisperConverter.SplitArguments("\"\""));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \t ")]
    public void Empty_extra_arguments_add_nothing(string? text) => Assert.Empty(WhisperConverter.SplitArguments(text));

    [Fact]
    public void An_unclosed_quote_takes_the_rest_as_one_argument()
    {
        Assert.Equal(["--vad", @"-vm", @"C:\my models\x.bin -sns"], WhisperConverter.SplitArguments("--vad -vm \"C:\\my models\\x.bin -sns"));
    }

    [Fact]
    public void Extra_arguments_cannot_change_the_model_the_input_or_the_output()
    {
        var kept = WhisperConverter.KeepUserArguments(WhisperConverter.SplitArguments("-m x.bin --vad -of out -sns"));
        Assert.Equal(["--vad", "-sns"], kept);

        string[] outputs = ["-otxt", "-ovtt", "-osrt", "-olrc", "-owts", "-ocsv", "-oj", "-ojf",
            "--output-txt", "--output-vtt", "--output-srt", "--output-lrc", "--output-words", "--output-csv", "--output-json", "--output-json-full"];
        Assert.Equal(["-sns"], WhisperConverter.KeepUserArguments([.. outputs, "-sns"]));
        Assert.Equal(["-sns"], WhisperConverter.KeepUserArguments(["--model", "m.bin", "--file", "a.wav", "--output-file", "o", "-sns"]));
        Assert.Equal(["-pp", "-nt"], WhisperConverter.KeepUserArguments(["-pp", "-nt"]));
    }

    [Theory]
    [InlineData("-vm \"C:\\a.bin\" b.wav -", "-vm", "C:\\a.bin")]
    [InlineData("a.mp3 -sns C:\\b.mp3 C:\\c.mp3", "-sns", "C:\\b.mp3")] // the word right after a flag may be its value
    [InlineData("-vm C:\\my models\\silero.bin --vad", "-vm", "C:\\my", "--vad")]
    [InlineData("-m x.bin loose.wav -otxt loose.wav -sns", "-sns")]
    [InlineData("-lpt -0.8 --prompt \"\" -sns", "-lpt", "-0.8", "--prompt", "", "-sns")]
    public void Words_that_belong_to_no_flag_are_left_out(string typed, params string[] kept)
    {
        // whisper-cli reads them as more sound files and writes subtitles next to those.
        Assert.Equal(kept, WhisperConverter.KeepUserArguments(WhisperConverter.SplitArguments(typed)));
    }

    [Fact]
    public void A_dropped_argument_is_logged_with_its_name()
    {
        var logger = new CapturingLogger();
        WhisperConverter.KeepUserArguments(["-m", "x.bin", "-otxt", "--vad"], logger);
        Assert.Equal(2, logger.Messages.Count);
        Assert.Contains("-m", logger.Messages[0]);
        Assert.Contains("-otxt", logger.Messages[1]);

        WhisperConverter.KeepUserArguments(["-vm", @"C:\my", @"models\silero.bin"], logger);
        Assert.Contains(@"models\silero.bin", logger.Messages[2]);
        Assert.Contains("quotes", logger.Messages[2]);
    }

    [Fact]
    public void The_whisper_command_is_Filees_arguments_then_the_users()
    {
        var args = WhisperConverter.BuildArguments("model.bin", "in.wav", "out", "auto", "4", "--vad -vm \"C:\\m dir\\s.bin\" -of x -sns");
        Assert.Equal(["-m", "model.bin", "-f", "in.wav", "-osrt", "-of", "out", "-l", "auto", "-t", "4", "-sow", "-pp",
            "--vad", "-vm", @"C:\m dir\s.bin", "-sns"], args);
        Assert.Equal(13, WhisperConverter.BuildArguments("model.bin", "in.wav", "out", "auto", "4", "").Count);
    }

    private sealed class CapturingLogger : Microsoft.Extensions.Logging.ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }
}
