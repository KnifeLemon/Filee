// A result without text says why where the user looks (#2451): the donut opens the toast for it, the card stays as long
// as an error and has room for the whole advice, and Retry isn't offered for what fails again as it was.

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Conversion;
using Filee.Core.History;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.App.Tests;

[Collection("Toast notification environment")]
public sealed class OnlyPicturesToastTests
{
    [AvaloniaTheory]
    [InlineData("scan.pdf", "notice.only_pictures", true)]
    [InlineData("scan.pdf", "notice.only_pictures_ocr", true)]
    [InlineData("scan.png", "notice.scan_without_text", false)] // the other notes stay as they were
    [InlineData("comic.cbz", "notice.only_pictures", false)] // nobody misses text there: the ring's check mark is enough
    [InlineData("scan.pdf", "notice.original_in_trash", false)] // what the preset asked for
    [InlineData("scan.pdf", null, false)]
    public void The_donut_opens_the_toast_for_a_result_without_text(string file, string? notice, bool shown)
    {
        TestServices.EnsureInitialized("en");
        var conversions = AppHost.Get<ConversionService>();
        var provider = new TriggerServiceLifecycleTests.DelayedProvider();
        provider.AllowExit.Set();
        using var triggers = TriggerServiceLifecycleTests.Create(provider, () => { });
        var radial = new RadialController(AppHost.Get<RadialViewModel>(), conversions, AppHost.Get<WindowService>(),
            AppHost.Get<UserDataStore>(), AppHost.Get<IPlatformServices>(), triggers, NullLogger<RadialController>.Instance);
        var job = Job(JobState.Running, FileState.Running, "/tmp/" + file);
        conversions.Jobs.Insert(0, job);
        try
        {
            radial.ShowForDrag(400, 400);
            radial.ShowProgress(job);
            Assert.DoesNotContain(job, conversions.ToastJobs);

            job.Job.Files[0].NoticeKey = notice;
            SetState(job.Job, JobState.Completed, FileState.Done);
            job.Refresh();

            Assert.Equal(shown, conversions.ToastJobs.Contains(job));
        }
        finally
        {
            radial.Close(animate: false);
            radial.Window?.Close();
            conversions.ToastJobs.Remove(job);
            conversions.Jobs.Remove(job);
        }
    }

    [AvaloniaTheory]
    [InlineData("notice.only_pictures_ocr", null, true)]
    [InlineData("notice.scan_without_text", null, false)]
    [InlineData("notice.original_in_trash", null, false)]
    [InlineData(null, null, false)]
    [InlineData(null, "error.conversion_failed", true)]
    public void A_card_that_says_why_there_is_no_text_stays_as_long_as_an_error(string? notice, string? error, bool longer)
    {
        TestServices.EnsureInitialized("en");
        var job = Job(JobState.Completed, FileState.Done);
        job.Job.Files[0].NoticeKey = notice;
        if (error is not null)
        {
            SetState(job.Job, JobState.Failed, FileState.Failed);
            job.Job.Files[0].ErrorKey = error;
        }
        job.Refresh();

        Assert.Equal(TimeSpan.FromSeconds(longer ? 15 : 5), ConversionService.KeepTime(job));
    }

    [AvaloniaFact]
    public void The_whole_advice_fits_on_the_card_in_every_language()
    {
        TestServices.EnsureInitialized("en");
        var conversions = AppHost.Get<ConversionService>();
        foreach (var (language, _) in AppLanguages.All)
        {
            TestServices.EnsureInitialized(language);
            AppHost.Get<ThemeService>().Apply(new ThemeSettings { ReduceMotion = true }, language);
            conversions.ToastJobs.Clear();
            var window = new ToastWindow { DataContext = conversions };
            var job = Job(JobState.Completed, FileState.Done, "/tmp/Scan 2026-12-26 at 14.03.22.pdf");
            job.Job.Files[0].NoticeKey = "notice.only_pictures_ocr";
            job.Refresh();
            conversions.Jobs.Insert(0, job);
            conversions.ShowInToast(job);
            try
            {
                for (var i = 0; i < 10; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                }
                var note = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == job.Notices);
                Assert.True(note.TextLayout.TextLines.Sum(l => l.Length) >= job.Notices!.Length, language + ": cut off");
            }
            finally
            {
                conversions.ToastJobs.Clear();
                conversions.Jobs.Remove(job);
                window.Close();
                AppHost.Get<ThemeService>().Apply(new ThemeSettings(), language);
            }
        }
    }

    [AvaloniaTheory]
    [InlineData("error.only_pictures_ocr", false)]
    [InlineData("error.only_pictures", false)]
    [InlineData("error.no_text", true)] // as before
    [InlineData("error.watermark_no_logo", false)]
    [InlineData("error.conversion_failed", true)]
    public void Retry_is_not_offered_for_a_file_without_text(string error, bool offered)
    {
        // It runs with the preset the job ran with, so the option turned on since wouldn't count.
        TestServices.EnsureInitialized("en");
        var job = Job(JobState.Failed, FileState.Failed);
        job.Job.Files[0].ErrorKey = error;
        job.Refresh();

        Assert.Equal(offered, job.CanRetry);
        Assert.Equal(offered, job.FailedSources.Any());
        Assert.Equal(offered, !new HistoryFailure { ErrorKey = error }.FailsAgainAsItWas); // Home and the watch folders
    }

    private static JobViewModel Job(JobState state, FileState file, params string[] sources)
    {
        var job = new ConversionJob(sources.Length > 0 ? sources : ["/tmp/scan.pdf"], new Preset { TargetFormat = "docx" }, "To Word");
        SetState(job, state, file);
        return new JobViewModel(job, AppHost.Get<ILocalizer>(), AppHost.Get<IPlatformServices>(), _ => { }, _ => { });
    }

    private static void SetState(ConversionJob job, JobState state, FileState file)
    {
        typeof(ConversionJob).GetProperty(nameof(ConversionJob.State))!.SetValue(job, state);
        foreach (var result in job.Files)
            result.State = file;
    }
}
