// A notice with what it counted (#2387): "… left out: tables (2), OLE objects (1)", gone once another note replaced it.

using Filee.Core.Conversion;
using Filee.Core.Localization;

namespace Filee.Core.Tests;

public class CountedNoticeTests
{
    private static readonly CountedNotice LeftOut = new("notice.cad_left_out",
        [new NoticeCount("notice.cad_count.tables", 2), new NoticeCount("notice.cad_count.ole", 1)]);

    [Fact]
    public void The_counts_follow_the_notice() =>
        Assert.Equal("notice.cad_left_out: notice.cad_count.tables(2), notice.cad_count.ole(1)",
            new KeyLocalizer().Notice(new FileResult { SourcePath = "a.dwg", NoticeKey = "notice.cad_left_out", NoticeCounts = LeftOut }));

    [Fact]
    public void A_later_notice_drops_the_counts() =>
        Assert.Equal("notice.original_kept",
            new KeyLocalizer().Notice(new FileResult { SourcePath = "a.dwg", NoticeKey = "notice.original_kept", NoticeCounts = LeftOut }));

    /// <summary>Gives keys back as they are, so a test sees which sentences went into a notice.</summary>
    private sealed class KeyLocalizer : ILocalizer
    {
        public string Language => "en";
        public string this[string key] => key;
        public string Format(string key, params object[] args) => $"{key}({string.Join("|", args)})";
        public event EventHandler? LanguageChanged { add { } remove { } }
    }
}
