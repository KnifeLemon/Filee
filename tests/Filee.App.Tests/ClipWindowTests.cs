// The "Cut a clip" window: the clip a video opens with, the handles moved by the timeline, the keys and the quick
// lengths, the large picture of the active handle, and the conversion that Save starts. Frames come from a stand-in
// for FFmpeg that paints a picture for each time, so these tests run without it (RenderTests has its screenshots).

using System.Collections.Concurrent;
using System.IO;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Controls;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Media;
using ImageMagick;
using ImageMagick.Drawing;
using static Filee.App.Tests.RenderTests;

namespace Filee.App.Tests;

public class ClipWindowTests
{
    /// <summary>A 5:12.4 video, as long as the highlights the tool is for come from.</summary>
    private const double Length = 312.4;

    [AvaloniaFact]
    public void A_video_opens_on_its_first_30_seconds_with_the_timeline_filled()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, _) =>
        {
            Assert.Equal((0.0, 30.0), (vm.Start, vm.End));
            Assert.Equal(("0:00.0", "0:30.0", "0:30.0", "5:12.4"), (vm.StartText, vm.EndText, vm.LengthText, vm.DurationText));
            Assert.Equal(ClipHandle.Start, vm.ActiveHandle);
            Assert.Equal("Start 0:00.0", vm.PreviewLabel);
            Assert.Equal(ClipWindowViewModel.ThumbnailCount, vm.Thumbnails.Count);
            Assert.All(vm.Thumbnails, Assert.NotNull);
            Assert.Same(vm.Thumbnails, window.ClipTimeline.Thumbnails);
            // The large picture is the start's own frame, larger than a timeline picture.
            Assert.Contains(0.0, frames.Times);
            Assert.True(vm.Preview!.PixelSize.Height > vm.Thumbnails[0]!.PixelSize.Height);
            Assert.False(vm.HasMultipleFiles);
            Assert.Equal(AppHost.Get<ILocalizer>()["clip.save"], vm.SaveText);
            Assert.True(vm.IsFast);
        });
    }

    [AvaloniaFact]
    public void A_short_video_opens_whole_and_offers_only_the_lengths_it_has()
    {
        WithClipWindow("en", false, ["short.mp4"], (_, vm, _, _) =>
        {
            Assert.Equal((0.0, 20.0), (vm.Start, vm.End));
            Assert.True(vm.Can15);
            Assert.False(vm.Can30);
            Assert.False(vm.Can60);
        }, duration: 20);
    }

    [AvaloniaFact]
    public void Handles_stay_inside_the_video_and_in_order()
    {
        WithClipWindow("en", false, ["match.mp4"], (_, vm, _, _) =>
        {
            vm.MoveHandle(ClipHandle.End, 999);
            Assert.Equal(Length, vm.End);
            Assert.Equal(ClipHandle.End, vm.ActiveHandle);

            vm.MoveHandle(ClipHandle.Start, 400);
            Assert.Equal(Length - ClipRange.MinLength, vm.Start, 6);
            Assert.Equal(ClipHandle.Start, vm.ActiveHandle);

            vm.MoveHandle(ClipHandle.Start, -10);
            Assert.Equal(0, vm.Start);
            vm.MoveHandle(ClipHandle.End, 0);
            Assert.Equal(ClipRange.MinLength, vm.End, 6);

            // The whole clip moves without changing length, and stops at the ends.
            vm.MoveHandle(ClipHandle.End, 20);
            vm.MoveClip(300);
            Assert.Equal((Length - 20, Length), (vm.Start, vm.End));
            vm.MoveClip(-5);
            Assert.Equal((0.0, 20.0), (vm.Start, vm.End));
        });
    }

    [AvaloniaFact]
    public void A_handle_moved_past_the_other_takes_the_clip_along()
    {
        WithClipWindow("en", false, ["match.mp4"], (_, vm, _, _) =>
        {
            // Put the start on the moment: the 30-second clip follows.
            vm.MoveHandle(ClipHandle.Start, 100);
            Assert.Equal((100.0, 130.0), (vm.Start, vm.End));
            // Within the clip, only that end moves.
            vm.MoveHandle(ClipHandle.Start, 110);
            Assert.Equal((110.0, 130.0), (vm.Start, vm.End));
            // The end before the start: the start goes back with it.
            vm.MoveHandle(ClipHandle.End, 50);
            Assert.Equal((30.0, 50.0), (vm.Start, vm.End));
            // As far as the video goes.
            vm.MoveHandle(ClipHandle.Start, 305);
            Assert.Equal((305.0, Length), (vm.Start, vm.End));
            vm.MoveHandle(ClipHandle.End, 3);
            Assert.Equal((0.0, 3.0), (vm.Start, vm.End));
        });
    }

    [AvaloniaFact]
    public void Quick_lengths_run_from_the_start_or_end_with_the_video()
    {
        WithClipWindow("en", false, ["match.mp4"], (_, vm, _, _) =>
        {
            vm.MoveHandle(ClipHandle.Start, 100);
            vm.QuickLengthCommand.Execute("60");
            Assert.Equal((100.0, 160.0), (vm.Start, vm.End));
            Assert.Equal(ClipHandle.End, vm.ActiveHandle); // to see where it now ends
            vm.QuickLengthCommand.Execute("15");
            Assert.Equal((100.0, 115.0), (vm.Start, vm.End));

            // Near the end: the video's last 60 seconds.
            vm.MoveHandle(ClipHandle.End, Length);
            vm.MoveHandle(ClipHandle.Start, 300);
            vm.SetLength(60);
            Assert.Equal(Length - 60, vm.Start, 6);
            Assert.Equal(Length, vm.End);
            Assert.Equal("1:00.0", vm.LengthText);
        });
    }

    [AvaloniaFact]
    public void Arrow_keys_move_the_active_handle_and_s_and_e_pick_it()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, _, _) =>
        {
            Press(window, Key.Right);
            Assert.Equal(0.1, vm.Start, 6);
            Press(window, Key.Right, RawInputModifiers.Shift);
            Assert.Equal(1.1, vm.Start, 6);
            Press(window, Key.Left);
            Assert.Equal(1.0, vm.Start, 6);

            Press(window, Key.E);
            Assert.Equal(ClipHandle.End, vm.ActiveHandle);
            Assert.True(vm.IsEndActive);
            Press(window, Key.Left, RawInputModifiers.Shift);
            Assert.Equal(29.0, vm.End, 6);
            Assert.Equal("End 0:29.0", vm.PreviewLabel);

            Press(window, Key.S);
            Assert.Equal(ClipHandle.Start, vm.ActiveHandle);
            // Ctrl + arrow is no nudge.
            Press(window, Key.Right, RawInputModifiers.Control);
            Assert.Equal(1.0, vm.Start, 6);
        });
    }

    [AvaloniaFact]
    public void Right_to_left_languages_keep_time_running_left_to_right()
    {
        WithClipWindow("ar", false, ["match.mp4"], (window, vm, _, _) =>
        {
            Assert.Equal(FlowDirection.RightToLeft, window.FlowDirection);
            Assert.Equal(FlowDirection.LeftToRight, window.ClipTimeline.FlowDirection);
            Press(window, Key.Right);
            Assert.Equal(0.1, vm.Start, 6); // later, as on the timeline
            var timeline = window.ClipTimeline;
            Assert.True(timeline.XOf(vm.End) > timeline.XOf(vm.Start));
        });
    }

    [AvaloniaFact]
    public void Dragging_a_handle_on_the_timeline_moves_that_end_and_shows_its_frame()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, _) =>
        {
            var timeline = window.ClipTimeline;
            var origin = timeline.TranslatePoint(default, window)!.Value;
            var y = timeline.Bounds.Height / 2;
            var grab = new Point(timeline.XOf(vm.End) + 6, y) + (Vector)origin;
            var drop = new Point(timeline.XOf(120), y) + (Vector)origin;

            window.MouseDown(grab, MouseButton.Left);
            window.MouseMove(drop);
            window.MouseUp(drop, MouseButton.Left);
            Pump();

            Assert.Equal(ClipHandle.End, vm.ActiveHandle);
            Assert.InRange(vm.End, 117, 123);
            Assert.Equal(0, vm.Start);
            // The end's frame: the clip's last one, just before the end.
            WaitFor(() => frames.Times.Any(t => Math.Abs(t - (vm.End - 1 / 30.0)) < 1e-6));

            // Dragging the middle moves the whole clip.
            var length = vm.End - vm.Start;
            var middle = new Point(timeline.XOf(vm.Start + length / 2), y) + (Vector)origin;
            window.MouseDown(middle, MouseButton.Left);
            window.MouseMove(middle + new Vector(timeline.XOf(60) - timeline.XOf(0), 0));
            window.MouseUp(middle, MouseButton.Left);
            Pump();
            Assert.InRange(vm.Start, 57, 63);
            Assert.Equal(length, vm.End - vm.Start, 6);

            // Pressing beside the clip brings the nearer handle there.
            var before = new Point(timeline.XOf(20), y) + (Vector)origin;
            window.MouseDown(before, MouseButton.Left);
            window.MouseUp(before, MouseButton.Left);
            Pump();
            Assert.Equal(ClipHandle.Start, vm.ActiveHandle);
            Assert.InRange(vm.Start, 17, 23);
        });
    }

    [AvaloniaFact]
    public void Save_starts_the_conversion_of_the_clip_and_closes()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, _, exports) =>
        {
            vm.MoveHandle(ClipHandle.Start, 65.3);
            vm.QuickLengthCommand.Execute("30");
            vm.IsFast = false;
            Press(window, Key.Enter);

            var (path, preset) = Assert.Single(exports);
            Assert.EndsWith("match.mp4", path);
            Assert.Equal(PresetKind.Convert, preset.Kind);
            Assert.Equal("mkv", preset.TargetFormat); // what targetFor says for the file
            var part = Assert.Single(preset.Media.Clip!.Parts);
            Assert.Equal(65.3, part.Start, 6);
            Assert.Equal(95.3, part.End, 6);
            Assert.True(preset.Media.ExactCut);
            Assert.Equal("{name}_clip", preset.Output.FileNamePattern);
            Assert.Equal("preset.clip", preset.NameKey);
            WaitFor(() => !window.IsVisible);
        });
    }

    [AvaloniaFact]
    public void Fast_or_exact_is_remembered_in_the_tool()
    {
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var saved = store.FindPreset("tool-clip")!;
        try
        {
            WithClipWindow("en", false, ["match.mp4"], (_, vm, _, _) =>
            {
                vm.IsFast = false;
                Assert.True(saved.Media.ExactCut);
            }, tool: saved);
            // Opened again: exact, as left.
            WithClipWindow("en", false, ["match.mp4"], (_, vm, _, _) =>
            {
                Assert.False(vm.IsFast);
                vm.IsFast = true;
            }, tool: saved);
            Assert.False(saved.Media.ExactCut);
        }
        finally
        {
            saved.Media.ExactCut = false;
        }
    }

    [AvaloniaFact]
    public void Several_videos_follow_each_other_and_ones_that_cant_be_read_are_listed()
    {
        WithClipWindow("en", false, ["one.mp4", "broken.mp4", "three.mp4"], (window, vm, frames, exports) =>
        {
            Assert.True(vm.HasMultipleFiles);
            Assert.Equal("1 of 3", vm.CounterText);
            Assert.Equal(AppHost.Get<ILocalizer>()["clip.save_next"], vm.SaveText);

            _ = vm.SaveAsync();
            // The second one can't be read: noted, and the third opens.
            WaitFor(() => vm.CurrentIndex == 2 && !vm.IsLoading && vm.Thumbnails.All(t => t is not null));
            Assert.True(vm.HasStatusNotice);
            Assert.Contains("broken.mp4", vm.StatusNotice);
            Assert.Equal(AppHost.Get<ILocalizer>()["clip.save"], vm.SaveText);

            _ = vm.SkipAsync();
            WaitFor(() => vm.IsFinished);
            Assert.Single(exports);
            Assert.Single(vm.Problems);
            Assert.Equal("1 of 3 failed", vm.Summary);
            Assert.True(window.IsVisible); // stays on what went wrong until closed
            Press(window, Key.Escape);
            WaitFor(() => !window.IsVisible);
        });
    }

    // ───────────────────────── Editing ─────────────────────────

    [AvaloniaFact]
    public void The_blade_cuts_at_the_playhead_and_delete_closes_up_with_the_magnet()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, _, exports) =>
        {
            vm.MovePlayhead(10);
            Press(window, Key.C);
            vm.MovePlayhead(20);
            Press(window, Key.C);
            Assert.Equal(3, vm.Pieces.Count);
            Assert.Equal(2, vm.SelectedIndex); // the piece right of the last cut

            // The middle piece out: a gap stays, with a button to close it.
            vm.MovePlayhead(15);
            Assert.Equal(1, vm.CurrentPiece);
            Assert.Equal("Delete", vm.DeleteText);
            Press(window, Key.Delete);
            Assert.Equal(ClipPieceState.Blank, vm.Pieces[1].State);
            Assert.True(vm.HasGaps);
            Assert.Equal("0:30.0", vm.LengthText);
            Assert.Equal("Close gap", vm.DeleteText);
            Assert.False(vm.CanFast); // two stretches: encoded
            Assert.True(vm.CanUndo);

            // Delete on the gap closes it; again puts the piece back.
            Press(window, Key.Delete);
            Assert.Equal(ClipPieceState.Removed, vm.Pieces[1].State);
            Assert.Equal("0:20.0", vm.LengthText);
            Assert.Equal("Put back", vm.DeleteText);
            Press(window, Key.Delete);
            Assert.True(vm.Pieces[1].IsKept);

            // Shift+Delete closes up at once; the gap button closes one gap.
            Press(window, Key.Delete, RawInputModifiers.Shift);
            Assert.Equal(ClipPieceState.Removed, vm.Pieces[1].State);
            Press(window, Key.Z, RawInputModifiers.Control);
            Press(window, Key.Delete);
            Assert.True(vm.HasGaps);
            vm.CloseGapsCommand.Execute(null);
            Assert.False(vm.HasGaps);
            Assert.Equal("0:20.0", vm.LengthText);

            // Undo with Ctrl+Z, redo with Ctrl+Y.
            Press(window, Key.Z, RawInputModifiers.Control);
            Assert.True(vm.HasGaps);
            Press(window, Key.Y, RawInputModifiers.Control);
            Assert.False(vm.HasGaps);
            // On a Mac, as its key hint says: ⌘Z and ⇧⌘Z (#2450).
            Press(window, Key.Z, RawInputModifiers.Meta);
            Assert.True(vm.HasGaps);
            Press(window, Key.Z, RawInputModifiers.Meta | RawInputModifiers.Shift);
            Assert.False(vm.HasGaps);

            // Saving writes the two pieces.
            Press(window, Key.Enter);
            var (_, preset) = Assert.Single(exports);
            Assert.Equal([(0.0, 10.0), (20.0, 30.0)], preset.Media.Clip!.Parts.Select(p => (p.Start, p.End)));
        });
    }

    [AvaloniaTheory]
    [InlineData("en")]
    [InlineData("pt-PT")]
    public void A_cut_needs_the_playhead_inside_the_clip(string language)
    {
        WithClipWindow(language, false, ["match.mp4"], (window, vm, _, _) =>
        {
            vm.MovePlayhead(100);
            Press(window, Key.C);
            Assert.Single(vm.Pieces);
            Assert.Equal(AppHost.Get<ILocalizer>()["clip.cannot_cut"], vm.Message);
            Assert.True(vm.HasMessage);
            // The only piece can't be cut out.
            vm.MovePlayhead(5);
            Press(window, Key.Delete);
            Assert.Equal(AppHost.Get<ILocalizer>()["clip.last_piece"], vm.Message);
            Assert.True(vm.Pieces[0].IsKept);
        });
    }

    [AvaloniaFact]
    public void Volume_speed_and_fades_change_the_piece_and_the_clip()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, _, exports) =>
        {
            vm.MovePlayhead(10);
            vm.Split();
            vm.SelectedVolume = 1.5;
            Assert.Equal("150 %", vm.VolumeText);
            vm.SelectedSpeed = vm.Speeds.Single(s => s.Value == 2);
            Assert.Equal((1.5, 2.0), (vm.Pieces[1].Volume, vm.Pieces[1].Speed));
            Assert.Equal((1.0, 1.0), (vm.Pieces[0].Volume, vm.Pieces[0].Speed));
            Assert.Equal("0:20.0", vm.LengthText); // 10 s + 20 s at double speed

            // Another piece shows its own values.
            vm.MovePlayhead(5);
            Assert.Equal(1, vm.SelectedVolume);
            Assert.Equal(1, vm.SelectedSpeed!.Value);

            vm.HasFadeIn = true;
            vm.HasFadeOut = true;
            Assert.True(window.ClipTimeline.FadeIn && window.ClipTimeline.FadeOut);
            Assert.False(vm.CanFast);

            Press(window, Key.Enter);
            var clip = Assert.Single(exports).Preset.Media.Clip!;
            Assert.Equal((ClipWindowViewModel.FadeSeconds, ClipWindowViewModel.FadeSeconds), (clip.FadeIn, clip.FadeOut));
            Assert.Equal([(1.0, 1.0), (1.5, 2.0)], clip.Parts.Select(p => (p.Volume, p.Speed)));
        });
    }

    [AvaloniaFact]
    public void Remove_silence_cuts_the_silent_stretches_out_and_says_how_many()
    {
        WithClipWindow("en", false, ["match.mp4"], (_, vm, frames, _) =>
        {
            frames.Silences.AddRange([new ClipRange(5, 8), new ClipRange(20, 24)]);
            _ = vm.RemoveSilenceAsync();
            WaitFor(() => !vm.IsFindingSilence);

            Assert.Equal(2, vm.Pieces.Count(p => p.State == ClipPieceState.Removed));
            Assert.Equal(AppHost.Get<ILocalizer>().Format("clip.silence_removed", 2), vm.Message);
            vm.Undo();
            Assert.Single(vm.Pieces);

            frames.Silences.Clear();
            _ = vm.RemoveSilenceAsync();
            WaitFor(() => !vm.IsFindingSilence);
            Assert.Equal(AppHost.Get<ILocalizer>()["clip.no_silence"], vm.Message);
        });
    }

    [AvaloniaFact]
    public void Space_plays_the_clip_as_it_will_be_written_from_the_playhead()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, _) =>
        {
            vm.MovePlayhead(10);
            vm.Split();
            vm.MovePlayhead(5);
            vm.Delete(closeUp: true); // the first ten seconds out
            vm.MovePlayhead(12);

            Press(window, Key.Space);
            WaitFor(() => frames.Played.Count == 1 && !vm.IsPlaying);
            var played = frames.Played[0];
            // From the playhead, as the clip plays: 2 s into the second piece.
            Assert.Equal((12.0, 30.0), (played.Parts[0].Start, played.Parts[^1].End));
            Assert.Equal(ClipHandle.Playhead, vm.ActiveHandle);
            // The playhead followed the pictures (12 at 25 a second).
            Assert.Equal(12 + 11 / 25.0, vm.Playhead, 3);
            Assert.StartsWith("Playhead", vm.PreviewLabel);

            // Esc stops playing first, and only then closes.
            frames.HoldPlaying = new TaskCompletionSource();
            Press(window, Key.Space);
            WaitFor(() => vm.IsPlaying && frames.Played.Count == 2);
            Assert.Equal("Pause (Space)", vm.PlayToolTip);
            Press(window, Key.Escape);
            Assert.False(vm.IsPlaying);
            Assert.True(window.IsVisible);
            // Editing while playing stops it too.
            Press(window, Key.Space);
            WaitFor(() => vm.IsPlaying);
            vm.MoveHandle(ClipHandle.End, 25);
            Assert.False(vm.IsPlaying);
        });
    }

    [AvaloniaFact]
    public void Clicking_the_ruler_or_the_clip_puts_the_playhead_there_and_the_magnet_snaps_it()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, _, _) =>
        {
            vm.MovePlayhead(10);
            vm.Split();
            var timeline = window.ClipTimeline;
            var origin = timeline.TranslatePoint(default, window)!.Value;

            // The ruler, a little beside the cut: snapped onto it.
            var ruler = new Point(timeline.XOf(10) + 4, 6) + (Vector)origin;
            window.MouseDown(ruler, MouseButton.Left);
            window.MouseUp(ruler, MouseButton.Left);
            Pump();
            Assert.Equal(10, vm.Playhead);
            Assert.Equal(ClipHandle.Playhead, vm.ActiveHandle);

            // Without the magnet it stays where pressed.
            vm.IsMagnet = false;
            window.MouseDown(ruler, MouseButton.Left);
            window.MouseUp(ruler, MouseButton.Left);
            Pump();
            Assert.True(vm.Playhead > 10.5, vm.Playhead.ToString());

            // A click (no drag) in the clip: the playhead, and the piece there selected.
            var inClip = new Point(timeline.XOf(25), timeline.Bounds.Height - 10) + (Vector)origin;
            window.MouseDown(inClip, MouseButton.Left);
            window.MouseUp(inClip, MouseButton.Left);
            Pump();
            Assert.InRange(vm.Playhead, 24, 26);
            Assert.Equal(1, vm.SelectedIndex);
            Assert.Equal((0.0, 30.0), (vm.Start, vm.End)); // not moved
        });
    }

    [AvaloniaFact]
    public void Zooming_shows_the_clip_close_up_and_stays_put_while_a_handle_is_dragged()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, _, _) =>
        {
            vm.MoveHandle(ClipHandle.Start, 100);
            Assert.Equal((0.0, Length), (vm.ViewStart, vm.ViewEnd));
            Press(window, Key.Z);
            Assert.True(vm.IsZoomed);
            // The 30-second clip with a little room either side.
            Assert.Equal((100 - 4.5, 130 + 4.5), (vm.ViewStart, vm.ViewEnd));
            Pump();
            var timeline = window.ClipTimeline;
            Assert.True(timeline.XOf(130) - timeline.XOf(100) > timeline.Bounds.Width * 0.7);
            Assert.Equal("1:35.5", vm.ViewStartText);

            // Dragging the end to the edge of the view: the view doesn't move under the pointer.
            var origin = timeline.TranslatePoint(default, window)!.Value;
            var y = timeline.Bounds.Height / 2;
            var grab = new Point(timeline.XOf(130) + 6, y) + (Vector)origin;
            var edge = new Point(timeline.Bounds.Width + 40, y) + (Vector)origin;
            window.MouseDown(grab, MouseButton.Left);
            window.MouseMove(edge);
            window.MouseUp(edge, MouseButton.Left);
            Pump();
            Assert.InRange(vm.End, 134, 134.5); // at the edge, less where the handle was grabbed
            Assert.Equal((95.5, 134.5), (vm.ViewStart, vm.ViewEnd));
            // A key past it fits the view again.
            Press(window, Key.Right, RawInputModifiers.Shift);
            Assert.True(vm.ViewEnd > vm.End);

            Press(window, Key.Z);
            Assert.Equal((0.0, Length), (vm.ViewStart, vm.ViewEnd));
        });
    }

    // ───────────────────────── The sequence ─────────────────────────

    [AvaloniaFact]
    public void The_sequence_shows_the_clip_as_it_plays_and_its_gap_button_closes_the_gap()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, _, _) =>
        {
            vm.MovePlayhead(10);
            vm.Split();
            vm.MovePlayhead(20);
            vm.Split();
            vm.MovePlayhead(15);
            vm.Delete(closeUp: false);
            Pump();
            var sequence = window.ClipSequence;
            Assert.Equal(ClipWindowViewModel.DetailCount, vm.DetailThumbnails.Count);
            Assert.Equal((0.0, 30.0), (vm.DetailStart, vm.DetailEnd));
            // Three spans: the pieces and the gap between them.
            Assert.Equal([(0, 0.0, 10.0), (1, 10.0, 20.0), (2, 20.0, 30.0)], sequence.Layout());

            // The gap's button (in the middle of the gap) closes it: the last piece moves up.
            var origin = sequence.TranslatePoint(default, window)!.Value;
            var button = new Point(sequence.XOf(15), (sequence.VideoLane.Top + sequence.SoundLane.Bottom) / 2) + (Vector)origin;
            window.MouseDown(button, MouseButton.Left);
            window.MouseUp(button, MouseButton.Left);
            Pump();
            Assert.Equal(ClipPieceState.Removed, vm.Pieces[1].State);
            Assert.Equal([(0, 0.0, 10.0), (2, 10.0, 20.0)], sequence.Layout());

            // A click in the sequence puts the playhead there, in the video where that moment comes from.
            var click = new Point(sequence.XOf(15), sequence.VideoLane.Center.Y) + (Vector)origin;
            window.MouseDown(click, MouseButton.Left);
            window.MouseUp(click, MouseButton.Left);
            Pump();
            Assert.InRange(vm.Playhead, 24.5, 25.5);
            Assert.InRange(vm.SequencePlayhead, 14.5, 15.5);
            Assert.Equal(2, vm.SelectedIndex);
        });
    }

    [AvaloniaFact]
    public void Dragging_a_pieces_edge_takes_back_what_was_cut_off()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, _, _) =>
        {
            vm.MovePlayhead(10);
            vm.Split();
            vm.MovePlayhead(20);
            vm.Split();
            vm.MovePlayhead(15);
            vm.Delete(closeUp: true); // [0-10][10-20 out][20-30]
            Pump();
            var sequence = window.ClipSequence;
            var origin = sequence.TranslatePoint(default, window)!.Value;
            var scale = sequence.Content.Width / 20; // pixels a second at the start of the drag
            var edge = new Point(sequence.XOf(10) - 2, sequence.VideoLane.Center.Y) + (Vector)origin;

            window.MouseDown(edge, MouseButton.Left);
            window.MouseMove(edge + new Vector(4 * scale, 0));
            window.MouseUp(edge + new Vector(4 * scale, 0), MouseButton.Left);
            Pump();

            // Four seconds of the piece cut out are back, and the clip is four seconds longer.
            Assert.InRange(vm.Pieces[0].End, 13.6, 14.4);
            Assert.Equal(ClipPieceState.Removed, vm.Pieces[1].State);
            Assert.InRange(vm.Length, 23.6, 24.4);
            Assert.Equal(ClipHandle.Playhead, vm.ActiveHandle); // the frame at the edge shows
            // One undo takes the whole drag back.
            vm.Undo();
            Assert.Equal(10, vm.Pieces[0].End);
        });
    }

    [AvaloniaFact]
    public void A1_is_the_pieces_sound_delete_there_mutes_it_and_its_line_sets_the_volume()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, _, exports) =>
        {
            vm.MovePlayhead(10);
            vm.Split();
            Pump();
            var sequence = window.ClipSequence;
            var origin = sequence.TranslatePoint(default, window)!.Value;
            var sound = new Point(sequence.XOf(5), sequence.SoundLane.Top + 6) + (Vector)origin;
            window.MouseDown(sound, MouseButton.Left);
            window.MouseUp(sound, MouseButton.Left);
            Pump();
            Assert.Equal((ClipLane.Audio, 0), (vm.SelectedLane, vm.SelectedIndex));
            Assert.Equal("Mute sound", vm.DeleteText);
            Press(window, Key.Delete);
            Assert.True(vm.Pieces[0].Muted);
            Assert.True(vm.IsCurrentMuted);
            Assert.Equal("0:30.0", vm.LengthText); // the picture still plays
            Assert.Equal("Unmute", vm.DeleteText);
            vm.IsCurrentMuted = false;
            Assert.False(vm.Pieces[0].Muted);

            // The volume line of the second piece, dragged up: louder.
            var line = new Point(sequence.XOf(20), sequence.SoundLane.Center.Y) + (Vector)origin;
            window.MouseDown(line, MouseButton.Left);
            window.MouseMove(line - new Vector(0, sequence.SoundLane.Height / 4));
            window.MouseUp(line - new Vector(0, sequence.SoundLane.Height / 4), MouseButton.Left);
            Pump();
            Assert.InRange(vm.Pieces[1].Volume, 1.4, 1.6);

            vm.IsCurrentMuted = true; // the second piece is the current one now
            Press(window, Key.Enter);
            var clip = Assert.Single(exports).Preset.Media.Clip!;
            Assert.Equal([false, true], clip.Parts.Select(p => p.Muted));
        });
    }

    [AvaloniaFact]
    public void Music_goes_on_A2_moves_along_and_is_written_with_the_clip()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, exports) =>
        {
            _ = vm.AddMusicAsync(Path.Combine("music", "song.mp3"));
            WaitFor(() => vm.HasMusic && vm.MusicLoudness.Count > 0);
            Assert.True(vm.IsMusicSelected);
            Assert.Equal("Remove music", vm.DeleteText);
            Assert.Equal(ClipMusic.DefaultVolume, vm.SelectedVolume);
            vm.SelectedVolume = 0.4; // the slider is the music's now
            Assert.Equal(0.4, vm.Music!.Volume);
            Assert.False(vm.CanFast);
            Pump();

            // Dragged five seconds along.
            var sequence = window.ClipSequence;
            var origin = sequence.TranslatePoint(default, window)!.Value;
            var scale = sequence.Content.Width / 30;
            var block = new Point(sequence.XOf(10), sequence.MusicLane.Top + 6) + (Vector)origin;
            window.MouseDown(block, MouseButton.Left);
            window.MouseMove(block + new Vector(5 * scale, 0));
            window.MouseUp(block + new Vector(5 * scale, 0), MouseButton.Left);
            Pump();
            Assert.InRange(vm.Music!.Offset, 4.7, 5.3);

            // Loop music (#1432) is a switch shown with the music.
            Assert.False(vm.LoopMusic);
            vm.LoopMusic = true;
            Assert.True(vm.Music!.Loop);

            // Playing plays it too; saving writes it.
            Press(window, Key.Space);
            WaitFor(() => frames.Played.Count == 1 && !vm.IsPlaying);
            Assert.Equal("song.mp3", Path.GetFileName(frames.Played[0].Music!.Path));
            Press(window, Key.Enter);
            var music = Assert.Single(exports).Preset.Media.Clip!.Music!;
            Assert.Equal((0.4, 40.0, true), (music.Volume, music.Length, music.Loop));
        });
    }

    [AvaloniaFact]
    public void Music_is_taken_away_with_delete_and_a_file_without_sound_is_refused()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, _, _) =>
        {
            _ = vm.AddMusicAsync(Path.Combine("music", "silent.mp4"));
            WaitFor(() => vm.HasMessage);
            Assert.False(vm.HasMusic);
            Assert.Equal(AppHost.Get<ILocalizer>()["clip.no_music"], vm.Message);

            _ = vm.AddMusicAsync(Path.Combine("music", "song.mp3"));
            WaitFor(() => vm.HasMusic);
            Press(window, Key.Delete);
            Assert.False(vm.HasMusic);
            Assert.Equal(ClipLane.Video, vm.SelectedLane);
            vm.Undo();
            Assert.True(vm.HasMusic);
        });
    }

    [AvaloniaFact]
    public void Music_playlist_adds_reorders_removes_songs_and_keeps_one_song_look()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, exports) =>
        {
            // One song keeps the single-song look (no count badge) and opens the playlist card when toggled.
            _ = vm.AddMusicAsync(Path.Combine("music", "first.mp3"));
            WaitFor(() => vm.MusicCount == 1 && vm.MusicLoudness.Count > 0);
            Assert.False(vm.HasMultipleMusicSongs);
            Assert.Equal("Music", vm.MusicSpoken);
            Assert.Equal(["first.mp3"], vm.MusicSongs.Select(s => s.Name));

            // Adding more songs appends them to A2 in order and shows the count badge.
            _ = vm.AddMusicAsync([Path.Combine("music", "second.mp3"), Path.Combine("music", "third.mp3")]);
            WaitFor(() => vm.MusicCount == 3);
            Assert.True(vm.HasMultipleMusicSongs);
            Assert.Equal("Music: 3", vm.MusicSpoken);
            Assert.Equal(["first.mp3", "second.mp3", "third.mp3"], vm.MusicSongs.Select(s => s.Name));
            Assert.Equal([1, 2, 3], vm.MusicSongs.Select(s => s.Position));
            Assert.False(vm.MusicSongs[0].CanMoveUp);
            Assert.True(vm.MusicSongs[0].CanMoveDown);
            Assert.True(vm.MusicSongs[2].CanMoveUp);
            Assert.False(vm.MusicSongs[2].CanMoveDown);

            // Opening the playlist card shows the songs; Esc closes it without closing the window.
            vm.ToggleMusicList();
            Pump();
            Assert.True(vm.IsMusicListOpen);
            Assert.True(window.FindControl<Border>("MusicList")!.IsEffectivelyVisible);
            Press(window, Key.Escape);
            Assert.False(vm.IsMusicListOpen);
            Assert.True(window.IsVisible);

            // Reordering moves songs up/down; removing takes out one song; Undo puts it back.
            vm.MoveMusicSongUpCommand.Execute(vm.MusicSongs[2]);
            Assert.Equal(["first.mp3", "third.mp3", "second.mp3"], vm.MusicSongs.Select(s => s.Name));
            vm.MoveMusicSongDownCommand.Execute(vm.MusicSongs[0]);
            Assert.Equal(["third.mp3", "first.mp3", "second.mp3"], vm.MusicSongs.Select(s => s.Name));
            vm.RemoveMusicSongCommand.Execute(vm.MusicSongs[1]);
            Assert.Equal(["third.mp3", "second.mp3"], vm.MusicSongs.Select(s => s.Name));
            vm.Undo();
            Assert.Equal(["third.mp3", "first.mp3", "second.mp3"], vm.MusicSongs.Select(s => s.Name));

            // A file without sound added alongside a valid one is refused while the valid song is kept.
            _ = vm.AddMusicAsync([Path.Combine("music", "silent.mp4"), Path.Combine("music", "fourth.mp3")]);
            WaitFor(() => vm.MusicCount == 4 && vm.HasMessage);
            Assert.Equal(AppHost.Get<ILocalizer>()["clip.no_music"], vm.Message);
            Assert.Equal(["third.mp3", "first.mp3", "second.mp3", "fourth.mp3"], vm.MusicSongs.Select(s => s.Name));

            // Shared A2 volume and loop apply to the whole list and are written on Save.
            vm.SelectedVolume = 0.5;
            vm.LoopMusic = true;
            Pump();
            Press(window, Key.Enter);
            var music = Assert.Single(exports).Preset.Media.Clip!.Music!;
            Assert.Equal(["third.mp3", "first.mp3", "second.mp3", "fourth.mp3"], music.Songs.Select(s => Path.GetFileName(s.Path)));
            Assert.Equal((0.5, 160.0, true), (music.Volume, music.TotalLength, music.Loop));
        });
    }

    [AvaloniaFact]
    public void Music_playlist_move_up_and_down_keeps_focus_on_the_moved_song()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, _) =>
        {
            var adding = vm.AddMusicAsync([
                Path.Combine("music", "first.mp3"),
                Path.Combine("music", "second.mp3"),
                Path.Combine("music", "third.mp3"),
            ]);
            WaitFor(() => adding.IsCompleted && vm.MusicCount == 3);
            vm.ToggleMusicList();
            Pump();

            var list = window.FindControl<ItemsControl>("MusicSongsList")!;
            Button RowButton(int index, ICommand command) =>
                list.ContainerFromIndex(index)!.GetVisualDescendants().OfType<Button>()
                    .Single(b => ReferenceEquals(b.Command, command));
            Button FocusedButton() => Assert.IsAssignableFrom<Button>(window.FocusManager?.GetFocusedElement());

            // Move song 2 up to the top: Move up is disabled at index 0, so focus falls back to its Move down button.
            RowButton(1, vm.MoveMusicSongUpCommand).Focus(NavigationMethod.Tab);
            Pump();
            Press(window, Key.Enter);
            Pump();
            Assert.Equal(["second.mp3", "first.mp3", "third.mp3"], vm.MusicSongs.Select(s => s.Name));
            var focused = FocusedButton();
            Assert.Same(RowButton(0, vm.MoveMusicSongDownCommand), focused);
            Assert.Equal("second.mp3", Assert.IsType<ClipMusicItem>(focused.CommandParameter).Name);
            Assert.True(focused.IsEffectivelyEnabled);
            Assert.Contains(":focus-visible", focused.Classes);

            // Pressing Space on the focused Move down button moves song 2 to the middle and keeps focus on Move down.
            Press(window, Key.Space);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.None, null);
            Pump();
            Assert.Empty(frames.Played);
            Assert.Equal(["first.mp3", "second.mp3", "third.mp3"], vm.MusicSongs.Select(s => s.Name));
            focused = FocusedButton();
            Assert.Same(RowButton(1, vm.MoveMusicSongDownCommand), focused);
            Assert.Equal("second.mp3", Assert.IsType<ClipMusicItem>(focused.CommandParameter).Name);
            Assert.Contains(":focus-visible", focused.Classes);

            // Moving song 2 down to the bottom disables Move down, so focus falls back to its Move up button.
            Press(window, Key.Enter);
            Pump();
            Assert.Equal(["first.mp3", "third.mp3", "second.mp3"], vm.MusicSongs.Select(s => s.Name));
            focused = FocusedButton();
            Assert.Same(RowButton(2, vm.MoveMusicSongUpCommand), focused);
            Assert.Equal("second.mp3", Assert.IsType<ClipMusicItem>(focused.CommandParameter).Name);
            Assert.True(focused.IsEffectivelyEnabled);
            Assert.Contains(":focus-visible", focused.Classes);

            // Moving song 2 back up to the middle keeps focus on its Move up button.
            Press(window, Key.Enter);
            Pump();
            Assert.Equal(["first.mp3", "second.mp3", "third.mp3"], vm.MusicSongs.Select(s => s.Name));
            focused = FocusedButton();
            Assert.Same(RowButton(1, vm.MoveMusicSongUpCommand), focused);
            Assert.Equal("second.mp3", Assert.IsType<ClipMusicItem>(focused.CommandParameter).Name);

            // Removing a song moves focus to the next song's remove button while songs remain.
            RowButton(1, vm.RemoveMusicSongCommand).Focus(NavigationMethod.Tab);
            Pump();
            Press(window, Key.Enter);
            Pump();
            Assert.Equal(["first.mp3", "third.mp3"], vm.MusicSongs.Select(s => s.Name));
            focused = FocusedButton();
            Assert.Same(RowButton(1, vm.RemoveMusicSongCommand), focused);
            Assert.Equal("third.mp3", Assert.IsType<ClipMusicItem>(focused.CommandParameter).Name);

            // Clicking Move up with the mouse leaves Space to play the video rather than pressing the button.
            var clicked = RowButton(1, vm.MoveMusicSongUpCommand);
            var at = clicked.TranslatePoint(new Point(clicked.Bounds.Width / 2, clicked.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Pump();
            Assert.Equal(["third.mp3", "first.mp3"], vm.MusicSongs.Select(s => s.Name));
            Assert.DoesNotContain(":focus-visible", FocusedButton().Classes);
            Press(window, Key.Space);
            WaitFor(() => frames.Played.Count == 1 && !vm.IsPlaying);
        });
    }

    // ───────────────────────── Several pieces, keys, busy ─────────────────────────

    /// <summary>The clip cut at 6, 12, 18 and 24 s: five pieces of six seconds.</summary>
    private static void CutInFive(ClipWindowViewModel vm)
    {
        foreach (var at in new[] { 6.0, 12, 18, 24 })
        {
            vm.MovePlayhead(at);
            vm.Split();
        }
    }

    [AvaloniaFact]
    public void Ctrl_and_shift_clicks_select_several_pieces_and_delete_cuts_them_all_out_at_once()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, _, _) =>
        {
            CutInFive(vm);
            vm.SelectPiece(1, ClipLane.Video, ClipSelect.Only);
            vm.SelectPiece(3, ClipLane.Video, ClipSelect.Toggle);
            Assert.Equal([1, 3], vm.SelectedIndices);
            Assert.Equal("2 selected", vm.SelectionText);
            Assert.Equal("Delete (2)", vm.DeleteText);

            Press(window, Key.Delete);
            Assert.Equal([false, true, false, true, false], vm.Pieces.Select(p => p.State == ClipPieceState.Blank));
            Assert.Equal("Close gap (2)", vm.DeleteText);
            // Delete again closes both gaps; one undo puts them back as gaps.
            Press(window, Key.Delete);
            Assert.Equal("0:18.0", vm.LengthText);
            vm.Undo();
            Assert.Equal("0:30.0", vm.LengthText);
            vm.Undo();
            Assert.All(vm.Pieces, p => Assert.True(p.IsKept));

            // Shift: a run of pieces; Ctrl again takes one out.
            vm.SelectPiece(0, ClipLane.Video, ClipSelect.Only);
            vm.SelectPiece(3, ClipLane.Video, ClipSelect.Range);
            Assert.Equal([0, 1, 2, 3], vm.SelectedIndices);
            vm.SelectPiece(2, ClipLane.Video, ClipSelect.Toggle);
            Assert.Equal([0, 1, 3], vm.SelectedIndices);

            // The volume and the speed go to all of them, one undo step each.
            vm.SelectedVolume = 0.5;
            vm.SelectedVolume = 0.4;
            Assert.Equal([0.4, 0.4, 1, 0.4, 1], vm.Pieces.Select(p => p.Volume));
            vm.SelectedSpeed = vm.Speeds.Single(x => x.Value == 2);
            Assert.Equal([2.0, 2, 1, 2, 1], vm.Pieces.Select(p => p.Speed));
            vm.Undo();
            vm.Undo();
            Assert.All(vm.Pieces, p => Assert.Equal((1.0, 1.0), (p.Volume, p.Speed)));

            // Ctrl+A everything, Esc back to one, Esc again closes.
            Press(window, Key.A, RawInputModifiers.Control);
            Assert.Equal([0, 1, 2, 3, 4], vm.SelectedIndices);
            Press(window, Key.Escape);
            Assert.Single(vm.SelectedIndices);
            // ⌘A on a Mac, as its key hint says (#2450).
            Press(window, Key.A, RawInputModifiers.Meta);
            Assert.Equal([0, 1, 2, 3, 4], vm.SelectedIndices);
            Press(window, Key.Escape);
            Assert.Single(vm.SelectedIndices);
            Assert.True(window.IsVisible);
        });
    }

    [AvaloniaFact]
    public void Dragging_across_pieces_selects_them()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, _, _) =>
        {
            CutInFive(vm);
            Pump();
            var sequence = window.ClipSequence;
            var origin = sequence.TranslatePoint(default, window)!.Value;
            var from = new Point(sequence.XOf(7), sequence.VideoLane.Center.Y) + (Vector)origin;
            var to = new Point(sequence.XOf(20), sequence.VideoLane.Center.Y) + (Vector)origin;
            window.MouseDown(from, MouseButton.Left);
            window.MouseMove(from + new Vector(10, 0));
            window.MouseMove(to);
            window.MouseUp(to, MouseButton.Left);
            Pump();
            // 7 s to 20 s goes across the second, third and fourth pieces.
            Assert.Equal([1, 2, 3], vm.SelectedIndices);
            Assert.Equal(ClipLane.Video, vm.SelectedLane);

            // On A1: Delete mutes all of them.
            vm.SelectAcross(0, 11, ClipLane.Audio);
            Assert.Equal([0, 1], vm.SelectedIndices);
            Press(window, Key.Delete);
            Assert.Equal([true, true, false, false, false], vm.Pieces.Select(p => p.Muted));
        });
    }

    [AvaloniaFact]
    public void Space_plays_whatever_button_was_clicked_last()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, _) =>
        {
            // Click maximize (and back), the magnet and the zoom: Space still plays, it presses none of them.
            foreach (var name in new[] { "MaximizeButton", "MaximizeButton", "MagnetToggle", "ZoomToggle" })
            {
                var button = window.FindControl<Control>(name)!;
                var centre = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                window.MouseDown(centre, MouseButton.Left);
                window.MouseUp(centre, MouseButton.Left);
                Pump();
            }
            var state = window.WindowState;
            var magnet = vm.IsMagnet;
            var zoom = vm.IsZoomed;

            Press(window, Key.Space);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.None, null);
            WaitFor(() => frames.Played.Count == 1);
            Assert.Equal((state, magnet, zoom), (window.WindowState, vm.IsMagnet, vm.IsZoomed));
        });
    }

    [AvaloniaFact]
    public void A_button_reached_with_Tab_is_pressed_by_Space_and_Enter()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, _) =>
        {
            var magnet = window.FindControl<Avalonia.Controls.Primitives.ToggleButton>("MagnetToggle")!;
            Assert.True(magnet.Focusable);
            var before = vm.IsMagnet;
            magnet.Focus(NavigationMethod.Tab);
            Pump();

            Press(window, Key.Space);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.None, null);
            Pump();
            Assert.NotEqual(before, vm.IsMagnet);
            Assert.Empty(frames.Played);

            Press(window, Key.Enter);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
            Pump();
            Assert.Equal(before, vm.IsMagnet);
            Assert.False(vm.IsFinished);

            // The volume slider reached with Tab: the arrows move it, not the playhead.
            var slider = window.FindControl<Slider>("VolumeSlider")!;
            var playhead = vm.Playhead;
            slider.Focus(NavigationMethod.Tab);
            var volume = slider.Value;
            Press(window, Key.Right);
            Assert.True(slider.Value > volume);
            Assert.Equal(playhead, vm.Playhead);
        });
    }

    [AvaloniaFact]
    public void The_window_says_it_is_preparing_until_the_clip_starts_playing()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, _) =>
        {
            frames.HoldStart = new TaskCompletionSource();
            Press(window, Key.Space);
            WaitFor(() => vm.IsBuffering);
            Assert.True(vm.IsBusy);
            Assert.Equal("Preparing…", vm.BusyText);
            frames.HoldStart.SetResult();
            WaitFor(() => !vm.IsBuffering);
            WaitFor(() => !vm.IsPlaying);
            Assert.False(vm.IsBusy);
            Assert.Equal("", vm.BusyText);
        });
    }

    // ───────────────────────── Mark this frame ─────────────────────────

    [AvaloniaFact]
    public void The_time_beside_play_is_the_time_of_the_frame_in_the_picture()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, _, _) =>
        {
            vm.MoveHandle(ClipHandle.Start, 95.3);
            vm.SetLength(30);
            vm.MovePlayhead(103.4);
            Assert.Equal(("1:43.4", false), (vm.FrameTimeText, vm.IsMarkerFrame));
            Press(window, Key.S);
            Assert.Equal(("1:35.3", true), (vm.FrameTimeText, vm.IsMarkerFrame));
            Press(window, Key.E);
            Assert.Equal(("2:05.3", true), (vm.FrameTimeText, vm.IsMarkerFrame));
            // The end itself is just after the clip: its last frame is in the picture, and its time is beside Play.
            vm.MoveHandle(ClipHandle.End, 125.36);
            Assert.Equal(("2:05.4", "2:05.3"), (vm.EndText, vm.FrameTimeText));
            Press(window, Key.P);
            Assert.Equal(("1:43.4", false), (vm.FrameTimeText, vm.IsMarkerFrame));
            // The window shows it there, and a screen reader hears which frame it is.
            Assert.Equal("1:43.4", window.FindControl<TextBlock>("FrameTimeText")!.Text);
            var readout = window.FindControl<Border>("FrameTime")!;
            var peer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(readout);
            Assert.True(peer.IsContentElement());
            Assert.Equal("Playhead 1:43.4", peer.GetName());
            Press(window, Key.S);
            Assert.Equal("Start 1:35.3", peer.GetName());
            Assert.Equal("Start 1:35.3", ToolTip.GetTip(readout)); // in words, not by its tint alone
            Assert.Contains("marker", readout.Classes);
            Press(window, Key.P);
            // Nothing is drawn over the picture any more.
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "Playhead 1:43.4");
        });
    }

    [AvaloniaFact]
    public void F_marks_the_frame_in_the_picture_and_opens_it_in_Annotate()
    {
        var annotated = new List<(string Frame, string? Note)>();
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, _) =>
        {
            vm.MoveHandle(ClipHandle.Start, 95.3);
            vm.SetLength(30);
            vm.MovePlayhead(103.4);
            Press(window, Key.S); // the start's frame in the picture
            Press(window, Key.F);
            WaitFor(() => annotated.Count == 1);
            var still = Assert.Single(frames.Stills);
            Assert.Equal(vm.PreviewTime, still.Seconds);
            Assert.Equal(95.3, still.Seconds, 6);
            Assert.Equal("match 1m35.300s.png", Path.GetFileName(annotated[0].Frame));
            Assert.Equal(still.Output, annotated[0].Frame);
            Assert.Null(annotated[0].Note);
            Assert.True(File.Exists(annotated[0].Frame));
            Assert.Equal("match.mp4", Path.GetFileName(MarkedFramesFor(vm).VideoOf(annotated[0].Frame)));
            Assert.False(vm.HasMessage);

            // The button does the same, with the playhead's frame in the picture.
            Press(window, Key.P);
            var button = window.FindControl<Button>("MarkFrameButton")!;
            Assert.True(button.IsEffectivelyVisible);
            AssertKeysHintNamesF(window, true);
            Assert.Same(vm.MarkFrameCommand, button.Command);
            button.Command!.Execute(null);
            WaitFor(() => annotated.Count == 2);
            Assert.Equal("match 1m43.400s.png", Path.GetFileName(annotated[1].Frame));
        }, annotate: (frame, note) => annotated.Add((frame, note)));
    }

    [AvaloniaFact]
    public void The_end_marks_the_clips_last_frame_and_a_frame_being_taken_still_opens_after_the_window_closes()
    {
        var annotated = new List<(string Frame, string? Note)>();
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, _) =>
        {
            vm.MoveHandle(ClipHandle.Start, 95.3);
            vm.SetLength(30);
            Press(window, Key.E);
            // The end itself is just after the clip: its last frame is in the picture, and that is the one marked.
            frames.HoldStill = new TaskCompletionSource();
            Press(window, Key.F);
            WaitFor(() => frames.Stills.Count == 1);
            Assert.Equal(125.3 - 1 / 30.0, frames.Stills[0].Seconds, 6);
            Assert.True(vm.IsBusy);
            Assert.Equal("Taking the frame…", vm.BusyText);
            Assert.False(vm.MarkFrameCommand.CanExecute(null)); // F again while it's taken does nothing
            Press(window, Key.Enter); // saved, and the window closes on the last video
            frames.HoldStill.SetResult();
            WaitFor(() => annotated.Count == 1);
            Assert.Equal("match 2m05.267s.png", Path.GetFileName(annotated[0].Frame));
            Assert.Single(frames.Stills);
        }, annotate: (frame, note) => annotated.Add((frame, note)));
    }

    [AvaloniaFact]
    public void A_frame_being_taken_still_opens_when_the_window_moves_to_the_next_video()
    {
        var annotated = new List<(string Frame, string? Note)>();
        WithClipWindow("en", false, ["first.mp4", "second.mp4"], (window, vm, frames, _) =>
        {
            frames.HoldStill = new TaskCompletionSource();
            Press(window, Key.F);
            WaitFor(() => frames.Stills.Count == 1);
            vm.SkipCommand.Execute(null);
            WaitFor(() => vm.CurrentFileName == "second.mp4" && !vm.IsLoading);
            frames.HoldStill.SetResult();
            WaitFor(() => annotated.Count == 1);
            Assert.StartsWith("first 0m00.000s", Path.GetFileName(annotated[0].Frame));
        }, annotate: (frame, note) => annotated.Add((frame, note)));
    }

    [AvaloniaTheory]
    [InlineData("Esc")]
    [InlineData("window closed")] // the title bar, Alt+F4, or Cut a clip opened on another video
    public void Closing_while_a_frame_is_taken_drops_it(string how)
    {
        var annotated = new List<(string Frame, string? Note)>();
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, _) =>
        {
            frames.HoldStill = new TaskCompletionSource();
            Press(window, Key.F);
            WaitFor(() => frames.Stills.Count == 1);
            if (how == "Esc")
                Press(window, Key.Escape);
            else
                window.Close();
            // Taking it is stopped, not waited for: nothing is left to open the frame for.
            WaitFor(() => !vm.IsMarkingFrame);
            Assert.Empty(annotated);
            Assert.False(Directory.Exists(Path.GetDirectoryName(frames.Stills[0].Output)));
        }, annotate: (frame, note) => annotated.Add((frame, note)));
    }

    [AvaloniaFact]
    public void A_frame_being_taken_still_opens_after_the_summary_of_videos_that_failed_is_closed()
    {
        var annotated = new List<(string Frame, string? Note)>();
        WithClipWindow("en", false, ["broken.mp4", "match.mp4"], (window, vm, frames, _) =>
        {
            frames.HoldStill = new TaskCompletionSource();
            Press(window, Key.F);
            WaitFor(() => frames.Stills.Count == 1);
            Press(window, Key.Enter); // the last video: the summary of the one that failed shows
            WaitFor(() => vm.IsFinished);
            Press(window, Key.Escape); // and is closed
            frames.HoldStill.SetResult();
            WaitFor(() => annotated.Count == 1);
            Assert.StartsWith("match ", Path.GetFileName(annotated[0].Frame));
        }, annotate: (frame, note) => annotated.Add((frame, note)));
    }

    [AvaloniaFact]
    public void A_frame_still_being_taken_when_Filee_quits_is_dropped()
    {
        var annotated = new List<(string Frame, string? Note)>();
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, _) =>
        {
            frames.HoldStill = new TaskCompletionSource();
            Press(window, Key.F);
            WaitFor(() => frames.Stills.Count == 1);
            Press(window, Key.Enter); // the last video: the window closes, and the frame would still open...
            // ...but Filee quits first, while (as on Windows when FFmpeg writes into it) the folder can't be deleted
            // yet, so the frame is written all the same.
            var folder = Path.GetDirectoryName(frames.Stills[0].Output)!;
            using (HoldFolder(folder))
                MarkedFramesFor(vm).Dispose();
            Assert.True(Directory.Exists(folder));
            frames.HoldStill.SetResult();
            WaitFor(() => !vm.IsMarkingFrame);
            Assert.Empty(annotated);
            Assert.False(Directory.Exists(Path.GetDirectoryName(frames.Stills[0].Output))); // tried again once written
        }, annotate: (frame, note) => annotated.Add((frame, note)));
    }

    [AvaloniaFact]
    public void A_sounds_time_beside_play_is_the_playheads()
    {
        WithClipWindow("en", false, ["nopicture.mp4"], (window, vm, _, _) =>
        {
            vm.MovePlayhead(12.5);
            Press(window, Key.S);
            Assert.Equal(("0:12.5", false), (vm.FrameTimeText, vm.IsMarkerFrame));
            Assert.Equal("Playhead 0:12.5", vm.PreviewLabel);
        });
    }

    [AvaloniaFact]
    public void Marking_while_playing_pauses_on_the_frame_shown()
    {
        var annotated = new List<(string Frame, string? Note)>();
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, _) =>
        {
            frames.HoldPlaying = new TaskCompletionSource();
            vm.MovePlayhead(12);
            Press(window, Key.Space);
            // Every picture played: the last one, 11 / 25 s in, is on screen.
            WaitFor(() => vm.IsPlaying && Math.Abs(vm.Playhead - (12 + 11 / 25.0)) < 1e-9);
            Press(window, Key.F);
            Assert.False(vm.IsPlaying);
            WaitFor(() => annotated.Count == 1);
            // The frame on screen when F was pressed.
            Assert.Equal(12 + 11 / 25.0, Assert.Single(frames.Stills).Seconds, 9);
        }, annotate: (frame, note) => annotated.Add((frame, note)));
    }

    [AvaloniaFact]
    public void An_HDR_frame_whose_colours_could_not_be_converted_opens_with_a_note()
    {
        var annotated = new List<(string Frame, string? Note)>();
        WithClipWindow("en", false, ["iphone.mov"], (window, vm, frames, _) =>
        {
            frames.StillColorsNotConverted = true;
            Press(window, Key.F);
            WaitFor(() => annotated.Count == 1);
            // Said in Annotate, which opens over the clip window, not in the clip window behind it.
            Assert.Equal(AppHost.Get<ILocalizer>()["clip.mark_frame_hdr"], annotated[0].Note);
            Assert.False(vm.HasMessage);
        }, annotate: (frame, note) => annotated.Add((frame, note)));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)] // FFmpeg couldn't even be started
    public void A_frame_that_could_not_be_taken_says_so_and_leaves_nothing_behind(bool throws)
    {
        var annotated = new List<(string Frame, string? Note)>();
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, _) =>
        {
            frames.StillFails = !throws;
            frames.StillThrows = throws;
            Press(window, Key.F);
            WaitFor(() => frames.Stills.Count == 1 && vm.HasMessage);
            Assert.Equal(AppHost.Get<ILocalizer>()["clip.mark_frame_failed"], vm.Message);
            Assert.Empty(annotated);
            Assert.False(Directory.Exists(Path.GetDirectoryName(frames.Stills.Single().Output)));
            Assert.Null(MarkedFramesFor(vm).VideoOf(frames.Stills.Single().Output));
        }, annotate: (frame, note) => annotated.Add((frame, note)));
    }

    [AvaloniaFact]
    public void A_sound_has_no_frame_to_mark()
    {
        var annotated = new List<(string Frame, string? Note)>();
        WithClipWindow("en", false, ["nopicture.mp4"], (window, vm, frames, _) =>
        {
            Assert.False(vm.HasPicture);
            Assert.False(vm.MarkFrameCommand.CanExecute(null));
            Assert.False(window.FindControl<Button>("MarkFrameButton")!.IsEffectivelyVisible);
            AssertKeysHintNamesF(window, false); // the hint doesn't offer a key that does nothing here
            Press(window, Key.F);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(frames.Stills);
            Assert.Empty(annotated);
        }, annotate: (frame, note) => annotated.Add((frame, note)));
    }

    [AvaloniaFact]
    public void Without_Annotate_the_window_offers_no_marking()
    {
        WithClipWindow("en", false, ["match.mp4"], (window, vm, frames, _) =>
        {
            Assert.False(vm.MarkFrameCommand.CanExecute(null));
            Assert.False(window.FindControl<Button>("MarkFrameButton")!.IsEffectivelyVisible);
            AssertKeysHintNamesF(window, false);
            Press(window, Key.F);
            Assert.Empty(frames.Stills);
        });
    }

    /// <summary>
    /// Keeps <paramref name="folder"/> from being deleted until disposed: a file in it held open on Windows, its parent
    /// made read-only elsewhere (where root may delete anything, the test is skipped).
    /// </summary>
    private static IDisposable HoldFolder(string folder)
    {
        if (OperatingSystem.IsWindows())
            return new FileStream(Path.Combine(folder, "held"), FileMode.Create, FileAccess.Write, FileShare.None,
                1, FileOptions.DeleteOnClose);
        if (Environment.IsPrivilegedProcess)
            Assert.Skip("root may delete anything, so the folder can't be held here");
        var parent = Path.GetDirectoryName(folder)!;
        var mode = File.GetUnixFileMode(parent);
        File.SetUnixFileMode(parent, mode & ~(UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite));
        return new Undo(() =>
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(parent, mode);
        });
    }

    private sealed class Undo(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    /// <summary>The keys shown under the window name F (marks the frame) exactly when marking is offered.</summary>
    private static void AssertKeysHintNamesF(ClipWindow window, bool offered)
    {
        var shown = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(),
            t => t.Name is "KeysHint" or "FrameKeysHint" && t.IsEffectivelyVisible);
        Assert.Equal(offered, shown.Text!.Contains("F marks the frame", StringComparison.Ordinal));
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ClipWindowViewModel, MarkedFrames> Marks = new();

    private static MarkedFrames MarkedFramesFor(ClipWindowViewModel vm) => Marks.TryGetValue(vm, out var marks) ? marks : throw new InvalidOperationException();

    // ───────────────────────── Helpers ─────────────────────────

    // ───────────────────────── The marked frames (#1205 step 3) ─────────────────────────

    /// <summary>A marked copy of the open video's frame at <paramref name="seconds"/>, next to the video.</summary>
    internal static string MarkedCopy(ClipWindowViewModel vm, double seconds, string note = "", string? video = null, string? name = null,
        uint width = 64, uint height = 36)
    {
        video ??= vm.CurrentFile!;
        var path = Path.Combine(Path.GetDirectoryName(video)!, name ?? MarkedFrames.NameFor(video, seconds).Replace(".png", " Annotated.png", StringComparison.Ordinal));
        using var image = new MagickImage(new MagickColor("#3E63DD"), width, height);
        image.SetAttribute(FrameTags.Key, FrameTags.ToText(new FrameFacts(Path.GetFileName(video), Length, new FileInfo(video).Length, seconds,
            (long)(seconds * 30), note)));
        image.Write(path, MagickFormat.Png);
        return path;
    }

    internal static void Reload(ClipWindowViewModel vm)
    {
        var reading = vm.ReloadMarkedFramesAsync();
        WaitFor(() => reading.IsCompleted);
        Pump();
    }

    private static readonly double[] MarkedSeconds = [247.267, 41.633, 124.7];

    [AvaloniaFact]
    public void The_marked_frames_are_listed_in_time_order_with_ticks_on_both_timelines()
    {
        WithClipWindow("en", false, ["Site walk.mp4"], (window, vm, _, _) =>
        {
            Assert.False(vm.HasMarkedFrames);
            Assert.False(window.FindControl<Button>("MarkedFramesButton")!.IsEffectivelyVisible);
            foreach (var seconds in MarkedSeconds)
                MarkedCopy(vm, seconds, seconds == 124.7 ? "Loose cable" : "");
            var other = Path.Combine(Path.GetDirectoryName(vm.CurrentFile)!, "Holiday.mp4");
            File.WriteAllBytes(other, [0, 0]);
            MarkedCopy(vm, 10, video: other, name: "Holiday 0m10.000s Annotated.png"); // another video's
            Reload(vm);

            Assert.Equal(["0:41.633 · frame 1,248", "2:04.700 · frame 3,741", "4:07.267 · frame 7,418"], vm.MarkedFrames.Select(f => f.Label));
            Assert.Equal(["No note", "Loose cable", "No note"], vm.MarkedFrames.Select(f => f.Note));
            Assert.Equal(3, vm.MarkedCount);
            Assert.True(window.FindControl<Button>("MarkedFramesButton")!.IsEffectivelyVisible);
            Assert.Equal([41.633, 124.7, 247.267], window.ClipTimeline.MarkedTimes!);
            // The sequence shows the ones the clip keeps, at their time in the clip: after the clip moves, and after
            // the frames change with the clip where it is.
            Assert.Empty(window.ClipSequence.MarkedTimes!);
            vm.MoveHandle(ClipHandle.Start, 120);
            vm.SetLength(9);
            Pump();
            Assert.Equal(4.7, Assert.Single(window.ClipSequence.MarkedTimes!), 6);
            MarkedCopy(vm, 125.5);
            Reload(vm);
            Assert.Equal([4.7, 5.5], window.ClipSequence.MarkedTimes!.Select(t => Math.Round(t, 6)));
        }, annotate: (_, _) => { });
    }

    [AvaloniaFact]
    public void A_sound_and_a_video_without_marked_frames_show_no_button()
    {
        WithClipWindow("en", false, ["nopicture.mp4"], (window, vm, _, _) =>
        {
            // A sound has no frames to mark: copies that say they are its frames show no button either.
            foreach (var seconds in MarkedSeconds)
                MarkedCopy(vm, seconds);
            Reload(vm);
            Assert.Equal(0, vm.MarkedCount);
            Assert.False(vm.HasMarkedFrames);
            Assert.False(window.FindControl<Button>("MarkedFramesButton")!.IsEffectivelyVisible);
        }, annotate: (_, _) => { });
    }

    [AvaloniaFact]
    public void A_row_moves_the_playhead_to_its_frame_and_closes_the_list()
    {
        WithClipWindow("en", false, ["Site walk.mp4"], (_, vm, _, _) =>
        {
            foreach (var seconds in MarkedSeconds)
                MarkedCopy(vm, seconds);
            Reload(vm);
            vm.ToggleTrayCommand.Execute(null);
            Assert.True(vm.IsTrayOpen);
            vm.GoToMarkedFrameCommand.Execute(vm.MarkedFrames[1]);
            Assert.False(vm.IsTrayOpen);
            Assert.Equal(124.7, vm.Playhead, 6);
            Assert.Equal(ClipHandle.Playhead, vm.ActiveHandle);
        }, annotate: (_, _) => { });
    }

    [AvaloniaFact]
    public void Remove_moves_the_copy_to_the_trash_or_says_why_it_couldnt()
    {
        Filee.Core.Platform.TrashRefusal? refuse = new("trash.no_recycle_bin");
        var trashed = new List<string>();
        WithClipWindow("en", false, ["Site walk.mp4"], (_, vm, _, _) =>
        {
            foreach (var seconds in MarkedSeconds)
                MarkedCopy(vm, seconds);
            Reload(vm);
            vm.RemoveMarkedFrameCommand.Execute(vm.MarkedFrames[0]);
            WaitFor(() => vm.Message == AppHost.Get<ILocalizer>()["trash.no_recycle_bin"]);
            WaitFor(() => vm.MarkedCount == 3);
            refuse = null;
            vm.RemoveMarkedFrameCommand.Execute(vm.MarkedFrames[0]);
            WaitFor(() => vm.MarkedCount == 2);
            Assert.Single(trashed);
            Assert.Equal([124.7, 247.267], vm.MarkedTimes);
        }, annotate: (_, _) => { }, trash: path =>
        {
            if (refuse is { } refusal)
                return refusal;
            trashed.Add(path);
            File.Delete(path);
            return null;
        });
    }

    [AvaloniaFact]
    public void A_copy_saved_from_Annotate_joins_the_list_at_once_and_opening_the_video_again_brings_them_back()
    {
        WithClipWindow("en", false, ["Site walk.mp4"], (_, vm, _, _) =>
        {
            var marks = Marks.TryGetValue(vm, out var m) ? m : throw new InvalidOperationException();
            Reload(vm);
            Assert.Equal(0, vm.MarkedCount);
            // A frame's copy saved: the store says so, and the list reads again on its own.
            var frame = marks.NewPath(vm.CurrentFile!, 124.7, Length, _ => Task.FromResult<long?>(3741));
            var conversion = marks.ApplyAsync(frame, AnnotateTool.ConversionOf(BuiltInData.AnnotatePresets().Single(), "png", []), "", TestContext.Current.CancellationToken);
            WaitFor(() => conversion.IsCompleted);
            var job = new Filee.Core.Conversion.ConversionJob([frame], conversion.Result, "Annotate");
            job.Files[0].State = Filee.Core.Conversion.FileState.Done;
            job.Files[0].Outputs.Add(MarkedCopy(vm, 124.7));
            marks.OnJobFinished(job);
            WaitFor(() => vm.MarkedCount == 1);
            // Opened again (the next time, or after closing): the copies are there.
            foreach (var seconds in new[] { 41.633, 247.267 })
                MarkedCopy(vm, seconds);
            var loading = vm.LoadFileAsync(0);
            WaitFor(() => loading.IsCompleted);
            WaitFor(() => vm.MarkedCount == 3);
        }, annotate: (_, _) => { });
    }

    [AvaloniaFact]
    public void Export_queues_one_job_over_the_copies_in_time_order_and_the_choice_is_remembered()
    {
        var exported = new List<(IReadOnlyList<string> Copies, Preset Preset)>();
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var before = store.Settings.FrameExportAsPdf;
        try
        {
            WithClipWindow("en", false, ["Site walk.mp4"], (window, vm, _, _) =>
            {
                var copies = MarkedSeconds.Select(s => (Seconds: s, Path: MarkedCopy(vm, s))).OrderBy(c => c.Seconds).Select(c => c.Path).ToList();
                Reload(vm);
                vm.ExportAsPdf = true;
                vm.OpenExportCommand.Execute(null);
                Assert.True(vm.IsExporting);
                Assert.Equal("Site walk frames.pdf", vm.ExportTarget);
                vm.ExportAsPngs = true;
                Assert.Equal("Site walk frames", vm.ExportTarget);
                vm.ExportCommand.Execute(null);
                Assert.False(vm.IsExporting);
                var (paths, preset) = Assert.Single(exported);
                Assert.Equal(copies, paths);
                Assert.Equal("png", preset.TargetFormat);
                Assert.Equal("frame {0}", preset.Image.FrameCaption);
                Assert.False(store.Settings.FrameExportAsPdf); // remembered for next time, on disk too
                Assert.Matches("\"frameExportAsPdf\":\\s*false", File.ReadAllText(Path.Combine(store.Directory, "settings.json")));
                // PDF.
                vm.OpenExportCommand.Execute(null);
                vm.ExportAsPdf = true;
                Press(window, Key.Enter);
                Assert.Equal("pdf", exported[^1].Preset.TargetFormat);
            }, annotate: (_, _) => { }, frameExports: exported);
        }
        finally
        {
            store.Settings.FrameExportAsPdf = before;
        }
    }

    [AvaloniaFact]
    public void Esc_closes_the_export_then_the_list_before_the_window()
    {
        WithClipWindow("en", false, ["Site walk.mp4"], (window, vm, _, _) =>
        {
            foreach (var seconds in MarkedSeconds)
                MarkedCopy(vm, seconds);
            Reload(vm);
            vm.OpenExportCommand.Execute(null);
            Press(window, Key.Space); // the clip's keys wait while the card is open
            Assert.False(vm.IsPlaying);
            Press(window, Key.Escape);
            Assert.False(vm.IsExporting);
            vm.ToggleTrayCommand.Execute(null);
            Press(window, Key.Escape);
            Assert.False(vm.IsTrayOpen);
            Assert.True(window.IsVisible);
        }, annotate: (_, _) => { }, frameExports: []);
    }

    /// <summary>
    /// The list and the export card take the keyboard when they open and give it back to the button when they close;
    /// in the card, Tab goes round inside it and Enter on a choice exports.
    /// </summary>
    [AvaloniaFact]
    public void The_list_and_the_export_card_take_the_keyboard_and_give_it_back()
    {
        var exported = new List<(IReadOnlyList<string> Copies, Preset Preset)>();
        WithClipWindow("en", false, ["Site walk.mp4"], (window, vm, _, _) =>
        {
            foreach (var seconds in MarkedSeconds)
                MarkedCopy(vm, seconds);
            Reload(vm);
            Control? Focused() => window.FocusManager?.GetFocusedElement() as Control;
            var button = window.FindControl<Button>("MarkedFramesButton")!;
            var list = window.FindControl<Border>("MarkedFramesList")!;
            var card = window.FindControl<Border>("ExportCard")!;

            vm.ToggleTrayCommand.Execute(null);
            Pump();
            Assert.True(Focused() is Button { } row && row.Classes.Contains("row") && row.GetSelfAndVisualAncestors().Contains(list), $"focus on {Focused()}");
            Press(window, Key.Escape);
            Pump();
            Assert.Same(button, Focused());

            vm.OpenExportCommand.Execute(null);
            Pump();
            Assert.True(Focused()?.GetSelfAndVisualAncestors().Contains(card), $"focus on {Focused()}");
            for (var i = 0; i < 8; i++)
            {
                Press(window, Key.Tab);
                Pump();
                Assert.True(Focused()?.GetSelfAndVisualAncestors().Contains(card), $"Tab left the card for {Focused()}");
            }
            window.FindControl<RadioButton>("ExportPdfChoice")!.Focus(NavigationMethod.Tab);
            Press(window, Key.Enter);
            Assert.Single(exported);
            Pump();
            Assert.Same(button, Focused());
        }, annotate: (_, _) => { }, frameExports: exported);
    }

    /// <summary>
    /// Used with the mouse, the list and the card leave Space and Enter to the window: after a row picked, the card
    /// closed with a click, or the list opened from the keyboard and closed with a click on the picture, Space plays
    /// rather than pressing the button the focus went back to. In the card, Space is its choice's.
    /// </summary>
    [AvaloniaFact]
    public void After_the_list_or_the_card_used_with_the_mouse_Space_still_plays()
    {
        WithClipWindow("en", false, ["Site walk.mp4"], (window, vm, frames, _) =>
        {
            foreach (var seconds in MarkedSeconds)
                MarkedCopy(vm, seconds);
            Reload(vm);
            void Click(Control control)
            {
                var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
                window.MouseDown(at, MouseButton.Left);
                window.MouseUp(at, MouseButton.Left);
                Pump();
            }
            void SpacePlays()
            {
                frames.HoldPlaying = new TaskCompletionSource();
                Press(window, Key.Space);
                WaitFor(() => vm.IsPlaying);
                Assert.False(vm.IsTrayOpen);
                vm.StopPlaying();
                frames.HoldPlaying.TrySetResult();
                WaitFor(() => !vm.IsPlaying);
            }
            var button = window.FindControl<Button>("MarkedFramesButton")!;
            Click(button);
            Assert.True(vm.IsTrayOpen);
            Click(window.FindControl<Border>("MarkedFramesList")!.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("row")));
            Assert.False(vm.IsTrayOpen);
            SpacePlays();

            Click(button);
            Click(window.FindControl<Button>("ExportFramesButton")!);
            Assert.True(vm.IsExporting);
            // The card holds the keyboard however it was opened (no focus ring after a click): Space presses its
            // choice, which doesn't stay pressed.
            Pump();
            var choice = Assert.IsAssignableFrom<RadioButton>(window.FocusManager?.GetFocusedElement());
            Assert.DoesNotContain(":focus-visible", choice.Classes);
            Press(window, Key.Space);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(choice.IsPressed);
            Assert.False(vm.IsPlaying);
            // A choice clicked, then given Space: it doesn't stay pressed either.
            var pngs = window.FindControl<RadioButton>("ExportPngsChoice")!;
            Click(pngs);
            Press(window, Key.Space);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
            Assert.False(pngs.IsPressed);
            var cancel = window.FindControl<Border>("ExportCard")!.GetVisualDescendants().OfType<Button>()
                .First(b => b.Content as string == AppHost.Get<ILocalizer>()["common.cancel"]);
            Click(cancel);
            Assert.False(vm.IsExporting);
            SpacePlays();

            // The card opened from the keyboard (its choice shows keyboard focus) and closed with a click: Space plays.
            window.FindControl<Button>("MarkFrameButton")!.Focus(NavigationMethod.Tab);
            vm.OpenExportCommand.Execute(null);
            Pump();
            Assert.True(vm.IsExporting);
            Assert.Contains(":focus-visible", Assert.IsAssignableFrom<RadioButton>(window.FocusManager?.GetFocusedElement()).Classes);
            Click(cancel);
            Assert.False(vm.IsExporting);
            SpacePlays();

            // Opened from the keyboard, closed with a click on the picture (which takes no focus): Space plays too.
            window.FindControl<Button>("MarkFrameButton")!.Focus(NavigationMethod.Tab);
            button.Focus(NavigationMethod.Tab);
            Press(window, Key.Enter);
            Pump();
            Assert.True(vm.IsTrayOpen);
            var picture = new Point(window.Bounds.Width / 2, 200);
            window.MouseDown(picture, MouseButton.Left);
            window.MouseUp(picture, MouseButton.Left);
            Pump();
            Assert.False(vm.IsTrayOpen);
            SpacePlays();
        }, annotate: (_, _) => { }, frameExports: []);
    }

    /// <summary>A press anywhere outside the list closes it, and still does what it does there.</summary>
    [AvaloniaFact]
    public void A_click_elsewhere_closes_the_list()
    {
        WithClipWindow("en", false, ["Site walk.mp4"], (window, vm, _, _) =>
        {
            foreach (var seconds in MarkedSeconds)
                MarkedCopy(vm, seconds);
            Reload(vm);
            vm.ToggleTrayCommand.Execute(null);
            Pump();
            var list = window.FindControl<Border>("MarkedFramesList")!;
            var inside = list.TranslatePoint(new Point(list.Bounds.Width / 2, 6), window)!.Value;
            window.MouseDown(inside, MouseButton.Left);
            window.MouseUp(inside, MouseButton.Left);
            Assert.True(vm.IsTrayOpen);
            window.MouseDown(new Point(16, window.Bounds.Height / 2), MouseButton.Left);
            window.MouseUp(new Point(16, window.Bounds.Height / 2), MouseButton.Left);
            Assert.False(vm.IsTrayOpen);
        }, annotate: (_, _) => { });
    }

    /// <summary>The ticks are drawn on the timeline: the picture differs from the same one without them.</summary>
    [AvaloniaFact]
    public void The_ticks_are_drawn_on_the_timeline()
    {
        WithClipWindow("en", false, ["Site walk.mp4"], (window, vm, _, _) =>
        {
            foreach (var seconds in MarkedSeconds)
                MarkedCopy(vm, seconds);
            Reload(vm);
            Pump();
            var timeline = window.ClipTimeline;
            var area = timeline.TranslatePoint(default, window)!.Value;
            var with = Pixels(window, area, timeline.Bounds.Size);
            timeline.MarkedTimes = [];
            Pump();
            var without = Pixels(window, area, timeline.Bounds.Size);
            Assert.True(with.Zip(without).Count(p => p.First != p.Second) > 20, "no tick drawn");
        }, annotate: (_, _) => { });

        static uint[] Pixels(ClipWindow window, Point at, Size size)
        {
            using var frame = window.CaptureRenderedFrame()!;
            var rect = new PixelRect((int)at.X, (int)at.Y, (int)size.Width, (int)size.Height);
            var pixels = new uint[rect.Width * rect.Height];
            var pin = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try { frame.CopyPixels(rect, pin.AddrOfPinnedObject(), pixels.Length * 4, rect.Width * 4); }
            finally { pin.Free(); }
            return pixels;
        }
    }

    /// <summary>
    /// The next video's length still being read (a slow drive): the last video's list, button and export are gone
    /// already, not left to export under the next video's name.
    /// </summary>
    [AvaloniaFact]
    public void The_last_videos_list_goes_as_soon_as_the_next_one_opens()
    {
        WithClipWindow("en", false, ["First.mp4", "Second.mp4"], (window, vm, frames, _) =>
        {
            foreach (var seconds in MarkedSeconds)
                MarkedCopy(vm, seconds);
            Reload(vm);
            vm.ToggleTrayCommand.Execute(null);
            Assert.True(vm.HasMarkedFrames);
            frames.HoldProbe = new TaskCompletionSource();
            var loading = vm.LoadFileAsync(1);
            WaitFor(() => vm.IsLoading); // once the last video's reads are cancelled, on another thread
            Pump();
            Assert.False(vm.HasMarkedFrames);
            Assert.False(vm.IsTrayOpen);
            Assert.Empty(vm.MarkedFrames);
            Assert.Empty(window.ClipTimeline.MarkedTimes!);
            frames.HoldProbe.SetResult();
            WaitFor(() => loading.IsCompleted);
        }, annotate: (_, _) => { });
    }

    /// <summary>
    /// The list reads again while its pictures are still being read (a ✕, a save): every row gets its picture, none
    /// is left blank.
    /// </summary>
    [AvaloniaFact]
    public void A_reload_while_pictures_are_read_leaves_no_row_blank()
    {
        WithClipWindow("en", false, ["Site walk.mp4"], (_, vm, _, _) =>
        {
            for (var i = 0; i < 9; i++)
                MarkedCopy(vm, 10 + i * 20, width: 3840, height: 2160);
            Reload(vm);
            vm.ToggleTrayCommand.Execute(null);
            var reading = vm.ReloadMarkedFramesAsync(); // as a save or a ✕ does
            WaitFor(() => reading.IsCompleted);
            for (var i = 0; i < 2000 && vm.MarkedFrames.Any(f => f.Thumbnail is null); i++)
            {
                Pump();
                Thread.Sleep(5);
            }
            Assert.All(vm.MarkedFrames, f => Assert.NotNull(f.Thumbnail));
        }, annotate: (_, _) => { });
    }

    /// <summary>
    /// The button says how many frames go out, and the card the name the export will get: " (2)" when it is taken.
    /// </summary>
    [AvaloniaFact]
    public void Export_says_how_many_frames_and_the_name_they_will_get()
    {
        WithClipWindow("en", false, ["Site walk.mp4"], (_, vm, _, _) =>
        {
            var only = MarkedCopy(vm, 41.633);
            Reload(vm);
            Assert.Equal("Export 1 frame…", vm.ExportFramesText);
            MarkedCopy(vm, 124.7);
            Reload(vm);
            Assert.Equal("Export 2 frames…", vm.ExportFramesText);
            var folder = Path.GetDirectoryName(only)!;
            File.WriteAllText(Path.Combine(folder, "Site walk frames.pdf"), "an earlier export");
            Directory.CreateDirectory(Path.Combine(folder, "Site walk frames"));
            vm.ExportAsPdf = true;
            vm.OpenExportCommand.Execute(null);
            Assert.Equal("Site walk frames (2).pdf", vm.ExportTarget);
            vm.ExportAsPngs = true;
            Assert.Equal("Site walk frames (2)", vm.ExportTarget);
        }, annotate: (_, _) => { }, frameExports: []);
    }

    /// <summary>
    /// Two PNG exports queued one after the other each get a folder of their own, also from another Cut a clip window
    /// (closed and opened again on the video), and no folder is made before its job runs.
    /// </summary>
    [AvaloniaFact]
    public void Two_png_exports_in_a_row_get_two_folders()
    {
        var exported = new List<(IReadOnlyList<string> Copies, Preset Preset)>();
        WithClipWindow("en", false, ["Site walk.mp4"], (_, vm, _, _) =>
        {
            MarkedCopy(vm, 41.633);
            Reload(vm);
            vm.ExportAsPngs = true;
            for (var i = 0; i < 2; i++)
            {
                vm.OpenExportCommand.Execute(null);
                vm.ExportCommand.Execute(null);
            }
            var video = vm.CurrentFile!;
            WithClipWindow("en", false, [video], (_, again, _, _) =>
            {
                again.ExportAsPngs = true;
                again.OpenExportCommand.Execute(null);
                again.ExportCommand.Execute(null);
            }, annotate: (_, _) => { }, frameExports: exported);
            Assert.Equal(["Site walk frames", "Site walk frames (2)", "Site walk frames (3)"], exported.Select(e => Path.GetFileName(e.Preset.Output.CustomFolder)));
            // Nothing is made before the jobs run: a cancelled export leaves no empty folder behind.
            Assert.All(exported, e => Assert.False(Directory.Exists(e.Preset.Output.CustomFolder)));
        }, annotate: (_, _) => { }, frameExports: exported);
    }

    /// <summary>
    /// A row shows its own frame (the first at or after its time, as the picture takes it): where the copy is at the
    /// frame's own time (2.0667 s, which to the millisecond would be past it) and where it was marked between frames
    /// (2.067, showing the frame at 2.1 s); marking again from there is the same frame time to the millisecond.
    /// </summary>
    [AvaloniaTheory]
    [InlineData(62 / 30.0, 62)]
    [InlineData(2.067, 63)]
    public void A_row_shows_its_own_frame_and_marking_it_again_is_that_frame(double seconds, int frame)
    {
        WithClipWindow("en", false, ["Site walk.mp4"], (_, vm, _, _) =>
        {
            MarkedCopy(vm, seconds);
            Reload(vm);
            vm.GoToMarkedFrameCommand.Execute(vm.MarkedFrames[0]);
            Assert.Equal(frame, (int)Math.Ceiling((vm.PreviewTime - 1e-6) * 30));
            Assert.Equal(FrameTags.Milliseconds(seconds), FrameTags.Milliseconds(vm.Playhead));
        }, annotate: (_, _) => { });
    }

    /// <summary>
    /// Opens the window on made-up videos (a file name with "broken" can't be read, one with "nopicture" is a sound) of
    /// <paramref name="duration"/> seconds, waits until the timeline and the large picture are there, and runs
    /// <paramref name="act"/> with the window, its model, the frames taken and the conversions started. With
    /// <paramref name="annotate"/>, "Mark this frame" hands it the frames it takes (into a folder of the test's own)
    /// and the note about each.
    /// </summary>
    internal static void WithClipWindow(string language, bool dark, string[] names,
        Action<ClipWindow, ClipWindowViewModel, PaintedFrames, List<(string Path, Preset Preset)>> act, double duration = Length, Preset? tool = null,
        Action<string, string?>? annotate = null, Func<string, Filee.Core.Platform.TrashRefusal?>? trash = null,
        List<(IReadOnlyList<string> Copies, Preset Preset)>? frameExports = null)
    {
        TestServices.EnsureInitialized(language);
        var theme = AppHost.Get<ThemeService>();
        if (dark)
            theme.Apply(new ThemeSettings { Mode = ThemeMode.Dark }, language);
        // The export's remembered choice is put back after the test, so no test leaves it for the next.
        var exportAsPdf = AppHost.Get<UserDataStore>().Settings.FrameExportAsPdf;
        var folder = Directory.CreateTempSubdirectory("filee-clip-window-").FullName;
        ClipWindow? window = null;
        MarkedFrames? marks = null;
        try
        {
            var files = names.Select(name => Path.Combine(folder, name)).ToList();
            foreach (var file in files)
                File.WriteAllBytes(file, [0]);
            var frames = new PaintedFrames(duration);
            var exports = new List<(string, Preset)>();
            tool ??= BuiltInData.CreatePresets().Single(p => p.Id == "tool-clip");
            marks = annotate is null ? null : new MarkedFrames(Path.Combine(folder, "work"), trash: trash);
            var vm = new ClipWindowViewModel(files, tool, AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), frames,
                _ => "mkv", (path, preset) => exports.Add((path, preset)), marks: marks, annotate: annotate,
                exportFrames: frameExports is null ? null : (copies, preset) => frameExports.Add((copies, preset)));
            if (marks is not null)
                Marks.AddOrUpdate(vm, marks);
            window = new ClipWindow { DataContext = vm, Width = 1240, Height = 880 };
            window.Show();
            WaitFor(() => !vm.IsLoading && (!vm.HasPicture || vm.Thumbnails.All(t => t is not null) && frames.Times.Contains(vm.PreviewTime)
                && vm.DetailThumbnails.Count == ClipWindowViewModel.DetailCount));
            Pump();
            act(window, vm, frames, exports);
        }
        finally
        {
            AppHost.Get<UserDataStore>().Settings.FrameExportAsPdf = exportAsPdf;
            if (window?.IsVisible == true)
                window.Close();
            marks?.Dispose();
            if (dark)
                theme.Apply(new ThemeSettings(), language);
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    internal static void Press(ClipWindow window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    internal static void WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 3000 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Assert.True(condition());
    }

    /// <summary>
    /// Stands in for FFmpeg: a 16:9 video of a sunny day whose sky changes colour over time and whose sun crosses the
    /// picture, so each frame looks different.
    /// </summary>
    internal sealed class PaintedFrames(double duration) : IVideoFrameSource
    {
        private readonly ConcurrentQueue<double> _times = new();

        /// <summary>Every time a frame was taken at.</summary>
        public IReadOnlyCollection<double> Times => _times;

        /// <summary>What "Remove silence" finds.</summary>
        public List<ClipRange> Silences { get; } = [];

        /// <summary>The clips played, as asked for.</summary>
        public List<ClipEdit> Played { get; } = [];

        /// <summary>Pictures a played clip gives before it ends (unless stopped).</summary>
        public int PlayedFrames { get; set; } = 12;

        /// <summary>A played clip waits here before it ends, when set (to stop it while it plays).</summary>
        public TaskCompletionSource? HoldPlaying { get; set; }

        /// <summary>A played clip waits here before its first picture, when set (FFmpeg starting up).</summary>
        public TaskCompletionSource? HoldStart { get; set; }

        /// <summary>How long a music file plays; a name with "silent" has no sound.</summary>
        public Task<double> ReadSoundLengthAsync(string path, CancellationToken cancellationToken) =>
            Path.GetFileName(path).Contains("silent", StringComparison.Ordinal)
                ? Task.FromException<double>(new InvalidOperationException("The file has no sound."))
                : Task.FromResult(40.0);

        public Task<float[]> ReadLoudnessAsync(string path, double start, double end, int count, string workFolder, CancellationToken cancellationToken) =>
            Task.FromResult(Enumerable.Range(0, count).Select(i => (float)(0.35 + 0.3 * Math.Sin(i / 3.0) + 0.3 * Math.Sin(i / 17.0)) is var v
                ? (float)Math.Clamp(i % 40 < 6 ? 0.03 : v, 0, 1) : 0).ToArray());

        public Task<IReadOnlyList<ClipRange>> FindSilencesAsync(string path, double start, double end, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ClipRange>>([.. Silences]);

        public async Task PlayAsync(string path, ClipEdit clip, int height, Action<byte[], int, int, double> onFrame, CancellationToken cancellationToken)
        {
            Played.Add(clip);
            if (HoldStart is { } start)
                await start.Task.WaitAsync(cancellationToken);
            var width = height * 16 / 9;
            var pixels = new byte[width * height * 4];
            for (var n = 0; n < PlayedFrames && !cancellationToken.IsCancellationRequested; n++)
            {
                Array.Fill(pixels, (byte)(40 + n * 10));
                onFrame(pixels, width, height, n / 25.0);
                await Task.Yield();
            }
            if (HoldPlaying is { } hold)
                await hold.Task.WaitAsync(cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
        }

        /// <summary>Reading a video's length waits here, when set (a slow drive).</summary>
        public TaskCompletionSource? HoldProbe { get; set; }

        public async Task<VideoSummary> ProbeAsync(string path, CancellationToken cancellationToken)
        {
            if (HoldProbe is { } hold)
                await hold.Task.WaitAsync(cancellationToken);
            return Path.GetFileName(path).Contains("broken", StringComparison.Ordinal)
                ? throw new InvalidOperationException("Invalid data found when processing input")
                : Path.GetFileName(path).Contains("nopicture", StringComparison.Ordinal) ? new VideoSummary(duration, 0, 0, 0)
                : new VideoSummary(duration, 1920, 1080, 30);
        }

        /// <summary>The frames "Mark this frame" took: the time asked for and where it was written.</summary>
        public List<(double Seconds, string Output)> Stills { get; } = [];

        /// <summary>A marked frame comes back as an HDR one FFmpeg couldn't give ordinary colours.</summary>
        public bool StillColorsNotConverted { get; set; }

        /// <summary>Taking a marked frame fails (FFmpeg found none).</summary>
        public bool StillFails { get; set; }

        /// <summary>A marked frame waits here before it is written, when set.</summary>
        public TaskCompletionSource? HoldStill { get; set; }

        public bool StillThrows { get; set; }

        /// <summary>A frame's number: the frame at 30 frames a second.</summary>
        public Task<long?> FrameNumberAsync(string path, double seconds, CancellationToken cancellationToken) =>
            Task.FromResult<long?>((long)Math.Floor(seconds * 30 + 1e-9));

        public async Task<FrameStill> WriteStillAsync(string path, double seconds, string output, CancellationToken cancellationToken)
        {
            Stills.Add((seconds, output));
            if (HoldStill is { } hold)
                await hold.Task.WaitAsync(cancellationToken);
            if (StillThrows)
                throw new IOException("FFmpeg could not be started");
            if (StillFails)
                return new FrameStill(false, false);
            Assert.True(await WriteFrameAsync(path, seconds, output, 1080, cancellationToken));
            return new FrameStill(true, StillColorsNotConverted);
        }

        public Task<bool> WriteFrameAsync(string path, double seconds, string output, int maxHeight, CancellationToken cancellationToken)
        {
            _times.Enqueue(seconds);
            var height = (uint)maxHeight;
            var width = height * 16 / 9;
            var t = Math.Clamp(seconds / duration, 0, 1);
            var top = Hsl(200 + 160 * t, 0.65, 0.55);
            var bottom = Hsl(30 + 20 * t, 0.85, 0.75);
            using var image = new MagickImage($"gradient:{top}-{bottom}", width, height);
            new Drawables()
                .FillColor(new MagickColor("#FFE9A8"))
                .Circle(width * (0.1 + 0.8 * t), height * 0.35, width * (0.1 + 0.8 * t) + height * 0.08, height * 0.35)
                .FillColor(new MagickColor("#2F6B3A"))
                .Rectangle(0, height * 0.72, width, height)
                .FillColor(new MagickColor("#F4F1E8"))
                .Rectangle(width * 0.48, height * 0.72, width * 0.52, height)
                .Draw(image);
            image.Write(output, MagickFormat.Jpeg);
            return Task.FromResult(true);
        }

        private static string Hsl(double hue, double saturation, double lightness)
        {
            var c = (1 - Math.Abs(2 * lightness - 1)) * saturation;
            var h = (hue % 360 + 360) % 360 / 60;
            var x = c * (1 - Math.Abs(h % 2 - 1));
            var (r, g, b) = h switch
            {
                < 1 => (c, x, 0.0),
                < 2 => (x, c, 0.0),
                < 3 => (0.0, c, x),
                < 4 => (0.0, x, c),
                < 5 => (x, 0.0, c),
                _ => (c, 0.0, x),
            };
            var m = lightness - c / 2;
            return $"#{(int)Math.Round((r + m) * 255):X2}{(int)Math.Round((g + m) * 255):X2}{(int)Math.Round((b + m) * 255):X2}";
        }
    }
}
