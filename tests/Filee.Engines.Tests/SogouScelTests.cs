// Sogou Pinyin cell dictionaries (.scel, issue #2211): read into words with their pinyin and weight, written as a word
// list (TXT) and as a Rime dictionary (YAML), and refused when damaged or too large. The files are built by
// ScelTestFile, byte by byte, in both layouts (word table at 0x2628 and at 0x26C4).

using System.Text;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Engines.Data;
using static Filee.Engines.Tests.ScelTestFile;

namespace Filee.Engines.Tests;

public class SogouScelTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    private static readonly string[] Pinyin = ["ni", "hao", "shi", "jie", "zhong"];

    private static readonly Group[] Groups =
    [
        new([0, 1], new Word("你好", 5000), new Word("您好", 200)),
        new([2, 3], new Word("世界", 3000)),
        new([4], new Word("中", 65000)),
    ];

    private static byte[] Sample(byte variant = 0x44, byte[]? tail = null) =>
        Build(Pinyin, Groups, variant, "测试词库", "A dictionary for tests", tail);

    private string SaveSample(string name, byte[] bytes)
    {
        var path = Path.Combine(fx.NewFolder(), name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private async Task<string> ConvertAsync(string input, string target)
    {
        var job = await fx.ConvertAsync([input], new Preset { TargetFormat = target });
        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => $"{f.ErrorKey} {f.ErrorDetail}")));
        return Assert.Single(job.Outputs);
    }

    private static ConversionRefusedException Refused(byte[] bytes, long maxEntries = SogouScel.MaxEntries, long maxText = SogouScel.MaxTextCharacters) =>
        Assert.Throws<ConversionRefusedException>(() => SogouScel.Read(bytes, TestContext.Current.CancellationToken, maxEntries, maxText));

    // ───────────────────────── Reading ─────────────────────────

    [Theory]
    [InlineData((byte)0x44)]
    [InlineData((byte)0x45)]
    public void Both_layouts_give_the_words_with_their_reading_and_weight(byte variant)
    {
        var dictionary = SogouScel.Read(Sample(variant), TestContext.Current.CancellationToken);

        Assert.Equal("测试词库", dictionary.Name);
        Assert.Equal("A dictionary for tests", dictionary.Description);
        Assert.Equal(
            ["你好 ni hao 5000", "您好 ni hao 200", "世界 shi jie 3000", "中 zhong 65000"],
            dictionary.Entries.Select(e => $"{e.Word} {string.Join(' ', e.Syllables)} {e.Weight}"));
    }

    [Fact]
    public void The_word_count_in_the_header_is_not_trusted()
    {
        var bytes = Sample();
        BitConverter.GetBytes(uint.MaxValue).CopyTo(bytes, 0x124);

        Assert.Equal(4, SogouScel.Read(bytes, TestContext.Current.CancellationToken).Entries.Count);
    }

    [Fact]
    public void A_word_without_an_extra_block_has_no_weight_and_a_longer_block_gives_its_first_two_bytes()
    {
        var bytes = Build(Pinyin,
            [new Group([0], new Word("尼", Extra: []), new Word("泥", Extra: [0x10, 0x27, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9]))]);

        Assert.Equal([0, 10000], SogouScel.Read(bytes, TestContext.Current.CancellationToken).Entries.Select(e => e.Weight));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_trailing_blacklist_section_is_not_read(bool ascii)
    {
        var dictionary = SogouScel.Read(Sample(tail: Blacklist(ascii)), TestContext.Current.CancellationToken);

        Assert.Equal(["你好", "您好", "世界", "中"], dictionary.Entries.Select(e => e.Word));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Fewer_bytes_than_a_group_header_at_the_end_are_ignored(int extra)
    {
        var dictionary = SogouScel.Read(Sample(tail: new byte[extra]), TestContext.Current.CancellationToken);

        Assert.Equal(4, dictionary.Entries.Count);
    }

    [Fact]
    public void A_dictionary_without_words_is_read_as_empty()
    {
        Assert.Empty(SogouScel.Read(Build(Pinyin, []), TestContext.Current.CancellationToken).Entries);
    }

    [Fact]
    public void Control_characters_in_a_word_become_spaces_and_a_word_of_nothing_else_is_dropped()
    {
        var bytes = Build(Pinyin, [new Group([0], new Word("a\tb\n", 1), new Word("\t\r\n", 2), new Word("好", 3))]);

        Assert.Equal(["a b", "好"], SogouScel.Read(bytes, TestContext.Current.CancellationToken).Entries.Select(e => e.Word));
    }

    [Fact]
    public void A_pinyin_table_names_its_syllables_by_the_index_it_gives_them()
    {
        var bytes = Build([(7, "a"), (300, "ang")], [new Group([300, 7], new Word("昂啊"))]);

        Assert.Equal(["ang", "a"], SogouScel.Read(bytes, TestContext.Current.CancellationToken).Entries.Single().Syllables);
    }

    // ───────────────────────── Damaged and hostile files ─────────────────────────

    [Fact]
    public void Anything_but_the_magic_is_not_a_cell_dictionary()
    {
        var wrong = Sample();
        wrong[0] = 0x41;
        var fourth = Sample();
        fourth[4] = 0x46;
        var bom = Sample();
        bom[3] = 1;

        Assert.All([wrong, fourth, bom, [], [0x40, 0x15, 0, 0]], bytes => Assert.Equal("error.scel_invalid", Refused(bytes).ErrorKey));
    }

    [Fact]
    public void A_file_shorter_than_its_header_is_refused()
    {
        Assert.Equal("error.scel_invalid", Refused(Sample()[..(WordTable - 1)]).ErrorKey);
        Assert.Equal("error.scel_invalid", Refused(Sample(0x45)[..(WordTable + 10)]).ErrorKey);
    }

    [Fact]
    public void A_pinyin_index_the_table_does_not_have_is_refused()
    {
        var bytes = Build(Pinyin, [new Group([0, 5], new Word("你"))]);

        var refused = Refused(bytes);

        Assert.Equal("error.scel_invalid", refused.ErrorKey);
        Assert.Contains("pinyin index 5", refused.Detail);
    }

    [Fact]
    public void A_pinyin_index_given_twice_is_refused()
    {
        var bytes = Build([(1, "ni"), (1, "hao")], [new Group([1], new Word("你"))]);

        Assert.Equal("error.scel_invalid", Refused(bytes).ErrorKey);
    }

    [Fact]
    public void A_pinyin_table_that_runs_into_the_words_is_refused()
    {
        var bytes = Sample();
        BitConverter.GetBytes((ushort)65535).CopyTo(bytes, PinyinTable);

        Assert.Equal("error.scel_invalid", Refused(bytes).ErrorKey);
    }

    [Fact]
    public void A_syllable_that_is_empty_or_runs_past_the_table_is_refused()
    {
        Assert.Equal("error.scel_invalid", Refused(Build([(0, " ")], [])).ErrorKey);
        var long_ = Sample();
        BitConverter.GetBytes((ushort)0xFFF0).CopyTo(long_, PinyinTable + 6);
        Assert.Equal("error.scel_invalid", Refused(long_).ErrorKey);
    }

    [Fact]
    public void A_group_whose_reading_is_empty_odd_or_longer_than_the_file_is_refused()
    {
        Assert.Equal("error.scel_invalid", Refused(Build(Pinyin, [new Group([], new Word("无"))])).ErrorKey);

        var odd = Build(Pinyin, [new Group([0], new Word("你"))]);
        odd[WordTable + 2] = 1;
        Assert.Equal("error.scel_invalid", Refused(odd).ErrorKey);

        var past = Build(Pinyin, [new Group([0], new Word("你"))]);
        past[WordTable + 2] = 0xFE;
        past[WordTable + 3] = 0xFF;
        Assert.Equal("error.scel_invalid", Refused(past).ErrorKey);
    }

    [Fact]
    public void A_word_whose_length_passes_the_end_of_the_file_is_refused()
    {
        var bytes = Build(Pinyin, [new Group([0], new Word("你好"))]);
        BitConverter.GetBytes((ushort)200).CopyTo(bytes, WordTable + 6);

        Assert.Equal("error.scel_invalid", Refused(bytes).ErrorKey);
    }

    [Fact]
    public void A_word_of_an_odd_number_of_bytes_is_refused()
    {
        var bytes = Build(Pinyin, [new Group([0], new Word("你好"))]);
        bytes[WordTable + 6] = 3;

        Assert.Equal("error.scel_invalid", Refused(bytes).ErrorKey);
    }

    [Fact]
    public void A_group_cut_short_after_its_header_is_refused_but_a_cut_off_header_is_ignored()
    {
        var whole = Build(Pinyin, [new Group([0, 1], new Word("你好", 5), new Word("您好", 6))]);

        foreach (var cut in new[] { 1, 2, 3, 6, 12 })
            Assert.Equal("error.scel_invalid", Refused(whole[..^cut]).ErrorKey);
        // Only the 4 bytes of a group header left, or 3 of them: nothing to read, nothing wrong.
        var headerOnly = Build(Pinyin, [], tail: [1, 0, 2, 0]);
        Assert.Equal("error.scel_invalid", Refused(headerOnly).ErrorKey);
        Assert.Empty(SogouScel.Read(Build(Pinyin, [], tail: [1, 0, 2]), TestContext.Current.CancellationToken).Entries);
    }

    [Fact]
    public void An_extra_block_longer_than_the_file_is_refused()
    {
        var bytes = Build(Pinyin, [new Group([0], new Word("你"))]);
        BitConverter.GetBytes((ushort)5000).CopyTo(bytes, bytes.Length - 12);

        Assert.Equal("error.scel_invalid", Refused(bytes).ErrorKey);
    }

    [Fact]
    public void More_words_than_the_cap_are_refused_as_too_large()
    {
        var refused = Refused(Sample(), maxEntries: 3);

        Assert.Equal("error.document_too_large", refused.ErrorKey);
        Assert.Equal(4, SogouScel.Read(Sample(), TestContext.Current.CancellationToken, maxEntries: 4).Entries.Count);
    }

    [Fact]
    public void More_text_than_the_cap_is_refused_as_too_large()
    {
        // 你好 + "ni hao" is 8 characters, 您好 8 more, 世界 + "shi jie" 9, 中 + "zhong" 6.
        Assert.Equal("error.document_too_large", Refused(Sample(), maxText: 30).ErrorKey);
        Assert.Equal(4, SogouScel.Read(Sample(), TestContext.Current.CancellationToken, maxTextCharacters: 31).Entries.Count);
    }

    [Fact]
    public void Reading_can_be_cancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => SogouScel.Read(Sample(), cts.Token));
    }

    // ───────────────────────── Converting ─────────────────────────

    [Fact]
    public async Task A_dictionary_becomes_a_word_list_one_word_per_line()
    {
        var output = await ConvertAsync(SaveSample("sample.scel", Sample()), "txt");

        var bytes = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
        Assert.Equal("你好\n您好\n世界\n中\n", new UTF8Encoding(false, true).GetString(bytes));
        Assert.False(bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        Assert.EndsWith(".txt", output);
    }

    [Fact]
    public async Task A_dictionary_becomes_a_rime_dictionary_named_after_its_output_file()
    {
        var output = await ConvertAsync(SaveSample("sample.scel", Sample(0x45)), "yaml");

        var bytes = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
        Assert.False(bytes.AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
        Assert.Equal(
            "# Rime dictionary\n# encoding: utf-8\n# converted from sample.scel by Filee\n---\nname: sample\nversion: \"1.0\"\nsort: by_weight\n...\n# no comment\n"
            + "你好\tni hao\t5000\n您好\tni hao\t200\n世界\tshi jie\t3000\n中\tzhong\t65000\n",
            Encoding.UTF8.GetString(bytes));
        Assert.EndsWith(".yaml", output);
    }

    [Fact]
    public async Task A_word_that_starts_with_a_hash_follows_the_line_that_turns_comments_off()
    {
        var path = Path.Combine(fx.NewFolder(), "a.yaml");
        SogouScel.WriteRime([new ScelEntry("#1", ["yi"], 3)], "a", "a.scel", path, TestContext.Current.CancellationToken);

        var text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        Assert.EndsWith("\n...\n# no comment\n#1\tyi\t3\n", text);
    }

    [Theory]
    [InlineData("sample.yaml", "sample")]
    [InlineData("my dictionary-1.yaml", "my_dictionary_1")]
    [InlineData("lexicon.dict.yaml", "lexicon")]
    [InlineData("LEXICON.DICT.YAML", "LEXICON")]
    [InlineData("词库abc词库.yaml", "abc")]
    [InlineData("a--b__c.yaml", "a_b_c")]
    [InlineData("_x_.yaml", "x")]
    [InlineData("搜狗词库.yaml", "sogou")]
    [InlineData(".dict.yaml", "sogou")]
    public void The_name_of_a_rime_dictionary_is_made_of_letters_digits_and_underscores(string file, string name) =>
        Assert.Equal(name, SogouScel.RimeName(Path.Combine("folder", file)));

    [Fact]
    public async Task A_file_name_with_a_new_line_cannot_start_another_line_of_the_header()
    {
        var path = Path.Combine(fx.NewFolder(), "a.yaml");
        SogouScel.WriteRime([], "a", "x\n---\nname: evil.scel", path, TestContext.Current.CancellationToken);

        var lines = (await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken)).Split('\n');
        Assert.Equal("# converted from x --- name: evil.scel by Filee", lines[2]);
        Assert.Equal("---", lines[3]);
    }

    [Fact]
    public async Task A_damaged_dictionary_fails_with_its_message_and_leaves_no_output()
    {
        var path = SaveSample("broken.scel", Sample()[..(WordTable + 9)]);

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "txt" });

        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Empty(job.Outputs);
        Assert.Equal("error.scel_invalid", Assert.Single(job.Files).ErrorKey);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.txt"));
    }

    [Fact]
    public async Task A_file_that_is_not_a_dictionary_fails_with_the_same_message()
    {
        var path = SaveSample("notes.scel", Encoding.UTF8.GetBytes("just some text"));

        var job = await fx.ConvertAsync([path], new Preset { TargetFormat = "yaml" });

        Assert.NotEqual(JobState.Completed, job.State);
        Assert.Equal("error.scel_invalid", Assert.Single(job.Files).ErrorKey);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_failure_while_writing_leaves_an_existing_file_as_it_was_and_no_temporary_file(bool rime)
    {
        var folder = fx.NewFolder();
        var output = Path.Combine(folder, rime ? "out.yaml" : "out.txt");
        File.WriteAllText(output, "precious");
        using var cts = new CancellationTokenSource();
        var entries = SogouScel.Read(Sample(), TestContext.Current.CancellationToken).Entries;

        IEnumerable<ScelEntry> Entries()
        {
            yield return entries[0];
            // The temporary file is beside the output by now: stop here.
            Assert.Single(Directory.GetFiles(folder, "*.tmp"));
            cts.Cancel();
            yield return entries[1];
        }

        if (rime)
            Assert.Throws<OperationCanceledException>(() => SogouScel.WriteRime(Entries(), "out", "x.scel", output, cts.Token));
        else
            Assert.Throws<OperationCanceledException>(() => SogouScel.WriteWordList(Entries(), output, cts.Token));

        Assert.Equal("precious", File.ReadAllText(output));
        Assert.Equal([output], Directory.GetFiles(folder));
    }

    [Fact]
    public void Dictionaries_reach_text_and_rime_in_one_step_and_nothing_else_leads_to_them()
    {
        var planner = fx.Catalog.CreatePlanner();

        Assert.Equal("data", Assert.Single(planner.Plan("scel", "txt")!.Steps).Converter.Id);
        Assert.Equal("data", Assert.Single(planner.Plan("scel", "yaml")!.Steps).Converter.Id);
        Assert.Null(planner.Plan("txt", "scel"));
        Assert.Null(planner.Plan("yaml", "scel"));
        // Text dumps of a word list don't lead on to other formats.
        Assert.Null(planner.Plan("scel", "json"));
        Assert.Null(planner.Plan("scel", "docx"));
    }
}
