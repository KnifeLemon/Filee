// Calendar files and e-books written under a regional format whose calendar isn't the Gregorian one (#1972 did this for
// PDFs): their dates are Gregorian by definition, so a Thai or Saudi year would put an event centuries away. The
// regional format is the whole process's here, so these tests run on their own.

using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using Filee.Core.Conversion;
using Filee.Core.Presets;

namespace Filee.Engines.Tests;

[Collection(nameof(RegionalFormatCollection))]
public class FileCalendarTests(EngineFixture fx) : IClassFixture<EngineFixture>
{
    [Theory]
    [InlineData("th-TH")]
    [InlineData("ar-SA")]
    [InlineData("fa-IR")]
    [InlineData("en-US")]
    public async Task A_calendar_made_from_a_table_keeps_the_years_of_its_events(string culture)
    {
        var csv = Path.Combine(fx.NewFolder(), "events.csv");
        await File.WriteAllTextAsync(csv, "Subject,Start,End\r\n"
            + "Holiday,2026-07-21,2026-07-23\r\n"
            + "Call,2026-07-21T09:00:00Z,2026-07-21T10:00:00Z\r\n"
            + "Lunch,2026-07-21T12:30:00,2026-07-21T13:00:00\r\n", TestContext.Current.CancellationToken);

        var text = await File.ReadAllTextAsync(await In(culture, csv, "ics"), TestContext.Current.CancellationToken);

        Assert.Contains("DTSTART;VALUE=DATE:20260721\r\n", text);
        Assert.Contains("DTSTART:20260721T090000Z\r\n", text);
        Assert.Contains("DTSTART:20260721T123000\r\n", text);
        Assert.Contains("DTEND:20260721T100000Z\r\n", text);
    }

    [Theory]
    [InlineData("th-TH")]
    [InlineData("ar-SA")]
    [InlineData("fa-IR")]
    [InlineData("en-US")]
    public async Task An_epub_says_it_was_changed_this_year(string culture)
    {
        var markdown = Path.Combine(fx.NewFolder(), "book.md");
        await File.WriteAllTextAsync(markdown, "# One\n\nText.\n", TestContext.Current.CancellationToken);

        using var zip = ZipFile.OpenRead(await In(culture, markdown, "epub"));
        using var reader = new StreamReader(zip.Entries.Single(e => e.Name.EndsWith(".opf", StringComparison.Ordinal)).Open());
        var changed = Regex.Match(await reader.ReadToEndAsync(TestContext.Current.CancellationToken), "dcterms:modified\">([^<]+)<").Groups[1].Value;

        var date = DateTime.ParseExact(changed, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        Assert.InRange(date, DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddMinutes(1));
    }

    /// <summary>Converts <paramref name="path"/> with the PC's regional format set to <paramref name="culture"/>.</summary>
    private async Task<string> In(string culture, string path, string target)
    {
        var (current, threads) = (CultureInfo.CurrentCulture, CultureInfo.DefaultThreadCurrentCulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = new CultureInfo(culture);
            var job = await fx.ConvertAsync([path], new Preset { TargetFormat = target });
            Assert.Equal(JobState.Completed, job.State);
            return job.Outputs.Single();
        }
        finally
        {
            CultureInfo.CurrentCulture = current;
            CultureInfo.DefaultThreadCurrentCulture = threads;
        }
    }
}
