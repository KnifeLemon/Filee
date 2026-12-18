// The donut toolbar: a ring completely divided into equal slices, one per preset.
// Used both as the live toolbar (RadialWindow) and as the editor in Settings → Donut toolbar (IsEditMode).
//
// Drawn by hand (no child controls) so it stays fast on low-end PCs and so every slice can be hit-tested by
// its exact wedge shape. Animations are tiny springs advanced on each rendered frame; with
// Motion.Enabled == false every value jumps straight to its target.
//
// After a drop the donut turns into a progress ring: see DonutMenu.Progress.cs. Group slices, which fan out a ring
// of presets, and the keyboard: DonutMenu.Groups.cs. Tab (or the wheel) flips the donut over: DonutMenu.Flip.cs.
// How each slice's name and icon fit inside it (the safe zone, one size and one style per ring): SliceLabelLayout.cs.

using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Filee.App.Services;
using Filee.Core.Presets;

namespace Filee.App.Controls;

/// <summary>One slice of the donut.</summary>
public sealed class DonutItem
{
    public required string Id { get; init; }
    public required string Label { get; init; }

    /// <summary>
    /// Small second line, e.g. the target format. Hidden when equal to <see cref="Label"/>, without the room for it, or
    /// with <see cref="DonutMenu.ShowCaptions"/> off.
    /// </summary>
    public string? Caption { get; init; }

    /// <summary>
    /// The caption says what the slice does, not what it makes: "Move to folder" against "Copy to folder". It stays
    /// with <see cref="DonutMenu.ShowCaptions"/> off, or two slices named after one folder would look the same.
    /// </summary>
    public bool KeepsCaption { get; init; }

    public bool IsEnabled { get; init; } = true;

    /// <summary>Tooltip shown for disabled slices.</summary>
    public string? DisabledReason { get; init; }

    /// <summary>A runnable slice's operation differs from its name, shown in the hub, not as an error.</summary>
    public string? OrdinaryConversionNotice { get; init; }

    /// <summary>
    /// A group slice: converts nothing itself; hovering it fans these out in a small ring outside the donut, where they
    /// are clicked or dropped on like ordinary slices.
    /// </summary>
    public IReadOnlyList<DonutItem>? Children { get; init; }

    /// <summary>
    /// The preset's full name, for the centre hint: the slice may show an icon or a shorter name. Null:
    /// <see cref="Label"/>.
    /// </summary>
    public string? FullName { get; init; }

    /// <summary>The icon the slice can show (a <see cref="SliceIcons"/> key), or null for none.</summary>
    public string? IconKey { get; init; }

    /// <summary>What the slice shows. Null: the donut's <see cref="DonutMenu.DefaultShow"/>.</summary>
    public LabelShow? Show { get; init; }

    /// <summary>
    /// Which way its name runs. Null: whichever reads best there (<see cref="LabelDirection.Auto"/>).
    /// </summary>
    public LabelDirection? Direction { get; init; }

    /// <summary>A group slice (<see cref="Children"/> set), even one left with nothing to fan out.</summary>
    public bool IsGroup => Children is not null;

    /// <summary>A group with something to fan out.</summary>
    public bool CanExpand => Children is { Count: > 0 };
}

/// <summary>Donut-shaped menu control.</summary>
public sealed partial class DonutMenu : Control
{
    public static readonly StyledProperty<IReadOnlyList<DonutItem>?> ItemsProperty =
        AvaloniaProperty.Register<DonutMenu, IReadOnlyList<DonutItem>?>(nameof(Items));
    public static readonly StyledProperty<double> OuterRadiusProperty =
        AvaloniaProperty.Register<DonutMenu, double>(nameof(OuterRadius), DefaultOuterRadius);
    public static readonly StyledProperty<double> HoleRatioProperty =
        AvaloniaProperty.Register<DonutMenu, double>(nameof(HoleRatio), 0.42);
    public static readonly StyledProperty<double> SliceOpacityProperty =
        AvaloniaProperty.Register<DonutMenu, double>(nameof(SliceOpacity), 0.96);
    public static readonly StyledProperty<string?> CenterTitleProperty =
        AvaloniaProperty.Register<DonutMenu, string?>(nameof(CenterTitle));
    public static readonly StyledProperty<string?> CenterSubtitleProperty =
        AvaloniaProperty.Register<DonutMenu, string?>(nameof(CenterSubtitle));
    public static readonly StyledProperty<string?> CenterNoticeProperty =
        AvaloniaProperty.Register<DonutMenu, string?>(nameof(CenterNotice));
    public static readonly StyledProperty<bool> IsEditModeProperty =
        AvaloniaProperty.Register<DonutMenu, bool>(nameof(IsEditMode));
    public static readonly StyledProperty<bool> AllowContextEditProperty =
        AvaloniaProperty.Register<DonutMenu, bool>(nameof(AllowContextEdit));
    public static readonly StyledProperty<bool> ReserveSubRingProperty =
        AvaloniaProperty.Register<DonutMenu, bool>(nameof(ReserveSubRing));
    public static readonly StyledProperty<double> LabelScaleProperty =
        AvaloniaProperty.Register<DonutMenu, double>(nameof(LabelScale), 1);
    public static readonly StyledProperty<LabelShow> DefaultShowProperty =
        AvaloniaProperty.Register<DonutMenu, LabelShow>(nameof(DefaultShow), LabelShow.Auto);
    public static readonly StyledProperty<bool> ShowCaptionsProperty =
        AvaloniaProperty.Register<DonutMenu, bool>(nameof(ShowCaptions), true);
    public static readonly StyledProperty<bool> TickProgressProperty =
        AvaloniaProperty.Register<DonutMenu, bool>(nameof(TickProgress));
    public static readonly StyledProperty<string?> ProgressCaptionProperty =
        AvaloniaProperty.Register<DonutMenu, string?>(nameof(ProgressCaption));
    public static readonly StyledProperty<double> GroupRingSizeProperty =
        AvaloniaProperty.Register<DonutMenu, double>(nameof(GroupRingSize), 1);
    public static readonly StyledProperty<double> GroupRingSpreadProperty =
        AvaloniaProperty.Register<DonutMenu, double>(nameof(GroupRingSpread), 1);
    public static readonly StyledProperty<string?> HeldGroupIdProperty =
        AvaloniaProperty.Register<DonutMenu, string?>(nameof(HeldGroupId));

    /// <summary>The theme's softness (Styles/Controls.axaml binds SoftRadius): rounds the corners of the slices.</summary>
    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        AvaloniaProperty.Register<DonutMenu, CornerRadius>(nameof(CornerRadius));

    public static readonly StyledProperty<IBrush?> SliceBrushProperty =
        AvaloniaProperty.Register<DonutMenu, IBrush?>(nameof(SliceBrush), Brushes.White);
    public static readonly StyledProperty<IBrush?> SliceBorderBrushProperty =
        AvaloniaProperty.Register<DonutMenu, IBrush?>(nameof(SliceBorderBrush));
    public static readonly StyledProperty<IBrush?> CenterBrushProperty =
        AvaloniaProperty.Register<DonutMenu, IBrush?>(nameof(CenterBrush), Brushes.White);
    public static readonly StyledProperty<IBrush?> AccentBrushProperty =
        AvaloniaProperty.Register<DonutMenu, IBrush?>(nameof(AccentBrush), Brushes.MediumPurple);
    public static readonly StyledProperty<IBrush?> OnAccentBrushProperty =
        AvaloniaProperty.Register<DonutMenu, IBrush?>(nameof(OnAccentBrush), Brushes.White);
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<DonutMenu, IBrush?>(nameof(Foreground), Brushes.Black);
    public static readonly StyledProperty<IBrush?> SecondaryForegroundProperty =
        AvaloniaProperty.Register<DonutMenu, IBrush?>(nameof(SecondaryForeground), Brushes.Gray);
    public static readonly StyledProperty<IBrush?> DangerBrushProperty =
        AvaloniaProperty.Register<DonutMenu, IBrush?>(nameof(DangerBrush), Brushes.IndianRed);

    /// <summary>Gap between slices in pixels (keeps the donut "full" while separating slices).</summary>
    private const double GapPixels = 3;
    private const double PopOut = 7;
    private const double OpenDuration = 0.30;
    private const double OpenStagger = 0.012;
    private double[] _closeFrom = [];
    private const double DragStartDistance = 5;

    // Pencil (Material "edit") path in a 24×24 box.
    private static readonly Geometry PencilIcon = Geometry.Parse(
        "M3,17.25V21h3.75L17.81,9.94l-3.75-3.75L3,17.25z M20.71,7.04c0.39-0.39,0.39-1.02,0-1.41l-2.34-2.34c-0.39-0.39-1.02-0.39-1.41,0l-1.83,1.83l3.75,3.75L20.71,7.04z");

    private Spring[] _hover = [];
    private double[] _open = [];
    private Spring _centerPulse;
    // #1446: how far the centre shows "drop here to cancel" (0 to 1); fades with the file over it.
    private Spring _cancel;
    private double _openClock = double.MaxValue;
    private TimeSpan? _lastFrame;
    private bool _animating;
    private Action? _closeCallback;
    private bool _closing;

    private int _hoverIndex = -1;
    private int _externalHighlight = -1;
    private bool _externalCenterHot;
    private int _dimmedIndex = -1;
    private int _dropTargetIndex = -1;

    // Edit mode drop preview: the slices make room where a dragged preset would land and a translucent slice shows
    // it there. Every slice's centre angle and width is a spring, so the others slide aside instead of jumping.
    private Spring[] _mid = [];
    private Spring[] _span = [];
    private Spring _previewMid;
    private Spring _previewSpan;
    private int _previewSlot = -1;
    private int _previewRemoved = -1;
    private string? _previewLabel;
    private bool _previewGroup;
    internal bool PreviewIsGroup => _previewGroup;
    private (int Index, string? Id, Point Start, PointerPressedEventArgs Args)? _press;

    static DonutMenu()
    {
        AffectsMeasure<DonutMenu>(OuterRadiusProperty, ReserveSubRingProperty, GroupRingSizeProperty);
        AffectsRender<DonutMenu>(HoleRatioProperty, SliceOpacityProperty, CenterTitleProperty, CenterSubtitleProperty, CenterNoticeProperty,
            IsEditModeProperty, SliceBrushProperty, SliceBorderBrushProperty, CenterBrushProperty, AccentBrushProperty,
            OnAccentBrushProperty, ForegroundProperty, SecondaryForegroundProperty, SuccessBrushProperty, CornerRadiusProperty,
            CenterHintProperty, CenterHintWheelProperty, ShowCaptionsProperty, LabelScaleProperty, DefaultShowProperty,
            GroupRingSizeProperty, GroupRingSpreadProperty, TickProgressProperty, ProgressCaptionProperty);
        ItemsProperty.Changed.AddClassHandler<DonutMenu>((d, _) => d.OnItemsChanged());
        HeldGroupIdProperty.Changed.AddClassHandler<DonutMenu>((d, _) => d.OnHeldGroupChanged());
    }

    public DonutMenu()
    {
        // A circle reads the same either way: slices keep their clockwise order in Arabic too, their labels are
        // shaped right to left (TextDirection).
        FlowDirection = FlowDirection.LeftToRight;
        ClipToBounds = false;
        Cursor = new Cursor(StandardCursorType.Hand);
        // The live click-mode donut handles Tab, arrows, Enter and Escape itself. It must be the focused control
        // after a context-menu/shortcut launch; otherwise Avalonia has no focused target to which the key events can
        // be routed. It is focused explicitly by RadialController, so it must not participate in normal Tab order.
        Focusable = true;
        IsTabStop = false;
    }

    public IReadOnlyList<DonutItem>? Items { get => GetValue(ItemsProperty); set => SetValue(ItemsProperty, value); }
    public double OuterRadius { get => GetValue(OuterRadiusProperty); set => SetValue(OuterRadiusProperty, value); }
    public double HoleRatio { get => GetValue(HoleRatioProperty); set => SetValue(HoleRatioProperty, value); }
    public double SliceOpacity { get => GetValue(SliceOpacityProperty); set => SetValue(SliceOpacityProperty, value); }
    public string? CenterTitle { get => GetValue(CenterTitleProperty); set => SetValue(CenterTitleProperty, value); }
    public string? CenterSubtitle { get => GetValue(CenterSubtitleProperty); set => SetValue(CenterSubtitleProperty, value); }
    public string? CenterNotice { get => GetValue(CenterNoticeProperty); set => SetValue(CenterNoticeProperty, value); }

    /// <summary>Settings editor mode: shows ✎ on hover, raises drag and edit events instead of invoking slices.</summary>
    public bool IsEditMode { get => GetValue(IsEditModeProperty); set => SetValue(IsEditModeProperty, value); }

    /// <summary>Live toolbar in click mode: right-click on a slice raises <see cref="SegmentContextRequested"/>.</summary>
    public bool AllowContextEdit { get => GetValue(AllowContextEditProperty); set => SetValue(AllowContextEditProperty, value); }

    /// <summary>
    /// Leave room for a group's ring even before the slices are known (the drag window is placed before files arrive),
    /// so the window doesn't grow, and the donut move, when they do.
    /// </summary>
    public bool ReserveSubRing { get => GetValue(ReserveSubRingProperty); set => SetValue(ReserveSubRingProperty, value); }

    /// <summary>
    /// Draw a slice's <see cref="DonutItem.Caption"/> under its name (Settings → Donut toolbar → Edit Donut Size). Off,
    /// the name is centred alone, a group's "Group of N" included: its chevron (<see cref="DrawGroupMark"/>) still
    /// tells it from a preset. <see cref="DonutItem.KeepsCaption"/> stays, and so does the line of a slice that shares
    /// its name with another on the face: nothing else would tell them apart.
    /// </summary>
    public bool ShowCaptions { get => GetValue(ShowCaptionsProperty); set => SetValue(ShowCaptionsProperty, value); }

    /// <summary>
    /// The progress ring is drawn as a dial of ticks instead of an arc (Settings → Theme → Progress ring). Only the
    /// drawing changes: the percentage, the ✓ / ! badge, the cancel button and the timing are the same.
    /// </summary>
    public bool TickProgress { get => GetValue(TickProgressProperty); set => SetValue(TickProgressProperty, value); }

    /// <summary>
    /// A small label under the percentage in the middle of the tick dial, "MP4 → WEBP": the source format and the preset
    /// that converts it. Only the tick dial shows it; null or empty leaves the percentage alone, as before.
    /// </summary>
    public string? ProgressCaption { get => GetValue(ProgressCaptionProperty); set => SetValue(ProgressCaptionProperty, value); }

    /// <summary>
    /// How large the slices' names and icons are (the donut's Label scale, 0.8 to 1.6); they also follow the donut's
    /// size (<see cref="DonutScale"/>).
    /// </summary>
    public double LabelScale { get => GetValue(LabelScaleProperty); set => SetValue(LabelScaleProperty, value); }

    /// <summary>
    /// How large a group's ring is, against its size on a donut of this radius (Group ring size, 1 = 100 %).
    /// </summary>
    public double GroupRingSize { get => GetValue(GroupRingSizeProperty); set => SetValue(GroupRingSizeProperty, value); }

    /// <summary>How wide a group's ring spreads, against the default fan (Group ring spread, 1 = 100 %).</summary>
    public double GroupRingSpread { get => GetValue(GroupRingSpreadProperty); set => SetValue(GroupRingSpreadProperty, value); }

    /// <summary>What a slice shows when its item doesn't say (<see cref="DonutItem.Show"/>).</summary>
    public LabelShow DefaultShow { get => GetValue(DefaultShowProperty); set => SetValue(DefaultShowProperty, value); }

    public CornerRadius CornerRadius { get => GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }

    public IBrush? SliceBrush { get => GetValue(SliceBrushProperty); set => SetValue(SliceBrushProperty, value); }
    public IBrush? SliceBorderBrush { get => GetValue(SliceBorderBrushProperty); set => SetValue(SliceBorderBrushProperty, value); }
    public IBrush? CenterBrush { get => GetValue(CenterBrushProperty); set => SetValue(CenterBrushProperty, value); }
    public IBrush? AccentBrush { get => GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }
    public IBrush? OnAccentBrush { get => GetValue(OnAccentBrushProperty); set => SetValue(OnAccentBrushProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public IBrush? SecondaryForeground { get => GetValue(SecondaryForegroundProperty); set => SetValue(SecondaryForegroundProperty, value); }
    public IBrush? DangerBrush { get => GetValue(DangerBrushProperty); set => SetValue(DangerBrushProperty, value); }

    /// <summary>True while an external drag hovers the hole (drop = cancel).</summary>
    public bool IsCenterHot => _externalCenterHot;

    /// <summary>How far the centre is drawn in its cancel look right now (0 to 1).</summary>
    internal double CancelAmount => Motion.Enabled ? _cancel.Value : _externalCenterHot ? 1 : 0;

    /// <summary>The ring and tint of the centre while a file over it would cancel: <see cref="DangerBrush"/> at this opacity.</summary>
    internal const double CancelTint = 0.22;

    /// <summary>Currently emphasised slice (pointer hover or external highlight), or -1.</summary>
    public int ActiveIndex => _externalHighlight >= 0 ? _externalHighlight : _hoverIndex;

    /// <summary>A slice was clicked (live toolbar, click mode).</summary>
    public event EventHandler<int>? SegmentInvoked;

    /// <summary>A slice of a group's ring was clicked: (group, slice in the group).</summary>
    public event EventHandler<(int Group, int Sub)>? SubSegmentInvoked;

    /// <summary>The hovered slice of a group's ring, or -1. <see cref="ActiveIndexChanged"/> is raised when it changes.</summary>
    public int ActiveSubIndex => _subHover;

    /// <summary>Right-click or ✎ on a slice.</summary>
    public event EventHandler<int>? SegmentContextRequested;

    /// <summary>
    /// A group slice was clicked (not its ✎): in the editor (<see cref="IsEditMode"/>), to open it and edit what it
    /// fans out; on the live donut, after it opened at once.
    /// </summary>
    public event EventHandler<int>? GroupOpenRequested;

    /// <summary>Right-click on a slice of a group's ring (live toolbar, click mode): (group, slice in the group).</summary>
    public event EventHandler<(int Group, int Sub)>? SubSegmentContextRequested;

    /// <summary>The hole was clicked.</summary>
    public event EventHandler? CenterInvoked;

    /// <summary>Edit mode: the user started dragging slice <c>Index</c>.</summary>
    public event EventHandler<(int Index, PointerEventArgs Args)>? SegmentDragStarted;

    /// <summary>The emphasised slice changed (-1 = none). Useful to update the centre text.</summary>
    public event EventHandler<int>? ActiveIndexChanged;

    private int Count => Items?.Count ?? 0;
    private Point Center => new(Bounds.Width / 2, Bounds.Height / 2);
    private double InnerRadius => OuterRadius * Math.Clamp(HoleRatio, 0.2, 0.75);

    // ───────────────────────── Public API ─────────────────────────

    /// <summary>Plays the "pop out from the centre" animation.</summary>
    public void PlayOpenAnimation()
    {
        ResetProgress();
        _closing = false;
        _closeCallback = null;
        if (!Motion.Enabled)
        {
            Array.Fill(_open, 1);
            InvalidateVisual();
            return;
        }
        Array.Fill(_open, 0);
        _lastFrame = null;
        _openClock = 0;
        StartAnimation();
    }

    /// <summary>Shrinks the donut back into the centre, then calls <paramref name="done"/>.</summary>
    public void PlayCloseAnimation(Action done)
    {
        if (IsFlipping)
            FinishFlip();
        if (!Motion.Enabled || Count == 0)
        {
            done();
            return;
        }
        _closeFrom = (double[])_open.Clone();
        _closing = true;
        _closeCallback = done;
        _openClock = 0;
        StartAnimation();
    }

    /// <summary>Short "boing" of the centre, e.g. after a drop.</summary>
    public void PulseCenter()
    {
        if (!Motion.Enabled)
            return;
        _centerPulse.Velocity = 6;
        StartAnimation();
    }

    /// <summary>Highlights a slice from outside (drag-over in the live toolbar). -1 clears.</summary>
    public void SetExternalHighlight(int index, bool centerHot = false)
    {
        if (_externalHighlight == index && _externalCenterHot == centerHot)
            return;
        _externalHighlight = index;
        _externalCenterHot = centerHot;
        ActiveIndexChanged?.Invoke(this, ActiveIndex);
        StartAnimation();
    }

    /// <summary>How far slice <paramref name="index"/> is drawn lit up right now (0 to 1), for the drag log.</summary>
    public double LitAmount(int index) => index >= 0 && index < _hover.Length ? _hover[index].Value : 0;

    /// <summary>Edit mode: the slice being dragged is drawn faded.</summary>
    public void SetDimmedIndex(int index)
    {
        _dimmedIndex = index;
        InvalidateVisual();
    }

    /// <summary>Edit mode: highlights where a dragged item would land (-1 none, Count = empty ring).</summary>
    public void SetDropTarget(int index)
    {
        if (_dropTargetIndex == index)
            return;
        _dropTargetIndex = index;
        InvalidateVisual();
    }

    /// <summary>
    /// Edit mode: opens a gap at <paramref name="slot"/> (the position in the list after the drop) and shows a
    /// translucent slice labelled <paramref name="label"/> there. <paramref name="removed"/> is the slice being moved,
    /// which leaves its place. -1 closes the gap. <paramref name="group"/>: the slice is a group, and marked as one.
    /// </summary>
    public void SetDropPreview(int slot, string? label = null, int removed = -1, bool group = false)
    {
        if (_previewSlot == slot && _previewRemoved == removed && _previewLabel == label && _previewGroup == group)
            return;
        if (_previewSlot < 0 && slot >= 0)
        {
            // The new slice grows out of nothing where it appears.
            _previewMid = new Spring { Value = DonutGeometry.MidAngle(slot, SlotCount(removed)) };
            _previewSpan = default;
        }
        _previewSlot = slot;
        _previewRemoved = removed;
        _previewLabel = label;
        _previewGroup = group;
        StartAnimation();
    }

    /// <summary>The slot under <paramref name="p"/> when the donut has <paramref name="slots"/> slices; -1 off the ring.</summary>
    public int SlotAt(Point p, int slots)
    {
        var hit = DonutGeometry.HitTest(Center, p, InnerRadius, OuterRadius, Math.Max(slots, 1), PopOut);
        return hit.Kind == DonutHitKind.Segment ? hit.Index : -1;
    }

    /// <summary>Slices while previewing: the items, minus the one being moved, plus the preview.</summary>
    private int SlotCount(int removed) => Count + 1 - (removed >= 0 ? 1 : 0);

    /// <summary>Where slice <paramref name="i"/> belongs: its usual place, or shifted to make room for the preview.</summary>
    private (double Mid, double Span) LayoutTarget(int i)
    {
        var n = Count;
        if (_previewSlot < 0)
            return (DonutGeometry.MidAngle(i, n), DonutGeometry.Span(n));
        if (i == _previewRemoved)
            return (i < _mid.Length ? _mid[i].Value : DonutGeometry.MidAngle(i, n), 0); // it becomes the preview
        var slot = _previewRemoved >= 0 && i > _previewRemoved ? i - 1 : i;
        if (slot >= _previewSlot)
            slot++;
        var m = SlotCount(_previewRemoved);
        return (DonutGeometry.MidAngle(slot, m), DonutGeometry.Span(m));
    }

    /// <summary>Moves the slices and the preview towards their places. Returns true while they are still moving.</summary>
    private bool StepLayout(double dt, bool snap = false)
    {
        snap |= !Motion.Enabled;
        var active = false;
        for (var i = 0; i < _mid.Length; i++)
        {
            var (mid, span) = LayoutTarget(i);
            if (snap)
            {
                _mid[i] = new Spring { Value = mid };
                _span[i] = new Spring { Value = span };
                continue;
            }
            active |= _mid[i].Step(mid, dt, 420, 36);
            active |= _span[i].Step(span, dt, 420, 36);
        }
        var m = SlotCount(_previewRemoved);
        var previewMid = _previewSlot >= 0 ? DonutGeometry.MidAngle(_previewSlot, m) : _previewMid.Value;
        var previewSpan = _previewSlot >= 0 ? DonutGeometry.Span(m) : 0;
        if (snap)
        {
            _previewMid = new Spring { Value = previewMid };
            _previewSpan = new Spring { Value = previewSpan };
            return false;
        }
        active |= _previewMid.Step(previewMid, dt, 420, 36);
        active |= _previewSpan.Step(previewSpan, dt, 420, 36);
        return active;
    }

    /// <summary>Hit-tests a point in this control's coordinates.</summary>
    public DonutHit HitTest(Point p)
    {
        if (_progressMode)
            return HitTestProgress(p);
        if (IsEditMode && _hoverIndex >= 0 && _hoverIndex < Count &&
            Distance(p, EditButtonCenter(_hoverIndex)) <= 13)
            return new DonutHit(DonutHitKind.EditButton, _hoverIndex);
        var hit = DonutGeometry.HitTest(Center, p, InnerRadius, OuterRadius, Count, PopOut);
        if (ExpandedChildren is { } children)
        {
            var (inner, outer) = SubRadii;
            var parentMid = DonutGeometry.MidAngle(_expanded, Count);
            var subSpan = SubSpanOf(children.Count);
            var sub = DonutGeometry.SubIndexAt(Center, p, inner, outer, parentMid, children.Count, subSpan);
            if (sub >= 0)
                return new DonutHit(DonutHitKind.SubSegment, _expanded, sub);
            // On the way out to the ring the pointer crosses the gap before it: there it still belongs to the group, or
            // the ring would fold away (or the hint and the drag cursor flicker) just before it is reached. A neighbour's
            // outer half stays that neighbour, so a click or a drop there converts with it; TrackGroups keeps the ring
            // open over it (OnWayToRing).
            if (hit.Kind == DonutHitKind.Outside && Distance(p, Center) < inner && InFan(p, _expanded))
                return new DonutHit(DonutHitKind.Segment, _expanded);
        }
        return hit;
    }

    // ───────────────────────── Layout ─────────────────────────

    protected override Size MeasureOverride(Size availableSize)
    {
        var side = SideFor(OuterRadius, ReserveSubRing || (!IsEditMode && Items?.Any(i => i.IsGroup) == true), GroupRingSize);
        return new Size(side, side);
    }

    private void OnItemsChanged()
    {
        var n = Count;
        _hover = new Spring[n];
        _open = Enumerable.Repeat(1.0, n).ToArray();
        _hoverIndex = -1;
        _externalHighlight = -1;
        _dimmedIndex = -1;
        _dropTargetIndex = -1;
        // A drop changes the items into exactly what the preview showed: start there, without a jump.
        _previewSlot = -1;
        _previewRemoved = -1;
        _previewSpan = default;
        _mid = Enumerable.Range(0, n).Select(i => new Spring { Value = DonutGeometry.MidAngle(i, n) }).ToArray();
        _span = Enumerable.Range(0, n).Select(_ => new Spring { Value = DonutGeometry.Span(n) }).ToArray();
        _expanded = _shownExpanded = _subHover = -1;
        ClearPending();
        _expand = default;
        OpenHeldGroup();
        // New files (or none): a flip of the old ones is over. A flip's own swap keeps going (SwapFaces).
        if (!_swapping)
            CancelFlip();
        _lastExternalAt = null;
        // The window is reused: a keyboard hold from the last time it was open must not swallow the first moves now.
        _keyboardHold = _ringFromKeys = false;
        _keyAnchor = _lastPointer = null;
        // The editor's slice under a press is gone: moving on must not drag what took its place. New items with the
        // same slice keep it, and the live donut reads its click from the release.
        if (IsEditMode && _press is { Index: >= 0 } press && Items?.ElementAtOrDefault(press.Index)?.Id != press.Id)
            _press = null;
        InvalidateMeasure();
        InvalidateVisual();
    }

    // ───────────────────────── Input ─────────────────────────

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (_progressMode)
        {
            OnProgressPointerMoved(p);
            return;
        }

        if (_press is { } press && IsEditMode && press.Args.Pointer == e.Pointer && Distance(p, press.Start) > DragStartDistance && press.Index >= 0)
        {
            _press = null;
            SegmentDragStarted?.Invoke(this, (press.Index, e));
            return;
        }

        if (_keyboardHold)
        {
            if (_keyAnchor is not { } anchor)
                _keyAnchor = anchor = p;
            if (Distance(p, anchor) < KeyboardJitter)
                return;
            _keyboardHold = false;
        }
        _lastPointer = p;
        var hit = HitTest(p);
        if (IsFlipping)
            PointAtAngle(DonutGeometry.AngleOf(Center, p), hit.Kind is DonutHitKind.Segment or DonutHitKind.SubSegment);
        TrackGroups(hit, p);
        SetHover(hit.Kind switch
        {
            DonutHitKind.Segment or DonutHitKind.EditButton or DonutHitKind.SubSegment => hit.Index,
            _ => -1,
        });
        // On a group's ring, why that slice (not the group) is disabled.
        var hovered = hit.Kind == DonutHitKind.SubSegment ? Items![hit.Index].Children![hit.Sub]
            : _hoverIndex >= 0 ? Items![_hoverIndex] : null;
        ToolTip.SetTip(this, hovered is { IsEnabled: false } ? hovered.DisabledReason : null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_progressMode)
        {
            OnProgressPointerMoved(new Point(double.MaxValue / 4, 0));
            return;
        }
        if ((_press is null || PressHeldByAnother(e.Pointer)) && !LeftThroughSeam(e.GetPosition(this)))
        {
            CollapseGroup();
            SetHover(-1);
        }
    }

    /// <summary>In the editor a pressed slice is its pointer's: no other finger or mouse can move or end it.</summary>
    private bool PressHeldByAnother(IPointer pointer) => IsEditMode && _press is { Index: >= 0 } press && press.Args.Pointer != pointer;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        var hit = HitTest(point.Position);

        if (_progressMode)
        {
            if (point.Properties.IsLeftButtonPressed)
            {
                _press = (-1, null, point.Position, e);
                e.Handled = true;
            }
            return;
        }

        if (point.Properties.IsRightButtonPressed)
        {
            if (hit.Kind is DonutHitKind.Segment or DonutHitKind.EditButton && (IsEditMode || AllowContextEdit))
            {
                SegmentContextRequested?.Invoke(this, hit.Index);
                e.Handled = true;
            }
            else if (hit.Kind == DonutHitKind.SubSegment && AllowContextEdit)
            {
                SubSegmentContextRequested?.Invoke(this, (hit.Index, hit.Sub));
                e.Handled = true;
            }
            return;
        }

        if (point.Properties.IsLeftButtonPressed && !PressHeldByAnother(e.Pointer))
        {
            var pressed = hit.Kind == DonutHitKind.Segment ? hit.Index : -1;
            _press = (pressed, pressed >= 0 ? Items![pressed].Id : null, point.Position, e);
            e.Handled = true;
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        // The editor's press can't become a drag without the capture. The live donut reads its click from the release.
        if (IsEditMode && !PressHeldByAnother(e.Pointer))
            _press = null;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_press is null || PressHeldByAnother(e.Pointer))
            return;
        _press = null;

        if (_progressMode)
        {
            OnProgressPointerReleased(e.GetPosition(this));
            e.Handled = true;
            return;
        }

        var hit = HitTest(e.GetPosition(this));
        switch (hit.Kind)
        {
            case DonutHitKind.EditButton:
                SegmentContextRequested?.Invoke(this, hit.Index);
                break;
            case DonutHitKind.Segment when IsEditMode && Items![hit.Index].IsGroup:
                GroupOpenRequested?.Invoke(this, hit.Index);
                break;
            case DonutHitKind.Segment when !IsEditMode && Items![hit.Index] is { IsEnabled: true, IsGroup: false }:
                SegmentInvoked?.Invoke(this, hit.Index);
                break;
            case DonutHitKind.Segment when !IsEditMode && Items![hit.Index].Children is { Count: > 0 }:
                Expand(hit.Index); // no waiting when clicked; a tap has no hover to rest on at all
                GroupOpenRequested?.Invoke(this, hit.Index);
                break;
            case DonutHitKind.Outside when !IsEditMode && _expanded >= 0:
                CollapseGroup(); // clicked past the ring
                break;
            case DonutHitKind.SubSegment when !IsEditMode && Items![hit.Index].Children![hit.Sub].IsEnabled:
                SubSegmentInvoked?.Invoke(this, (hit.Index, hit.Sub));
                break;
            case DonutHitKind.Center when !IsEditMode:
                CenterInvoked?.Invoke(this, EventArgs.Empty);
                break;
        }
        e.Handled = true;
    }

    private void SetHover(int index)
    {
        if (_hoverIndex == index)
            return;
        _hoverIndex = index;
        ActiveIndexChanged?.Invoke(this, ActiveIndex);
        StartAnimation();
    }

    // ───────────────────────── Animation ─────────────────────────

    /// <summary>Damping at which a spring of stiffness 320 settles without overshooting (2·√320).</summary>
    private const double CriticalDamping = 36;

    /// <summary>Underdamped spring: gives the soft "boing" when a slice pops out.</summary>
    private struct Spring
    {
        public double Value;
        public double Velocity;

        /// <summary>
        /// Longest time one integration step covers. With these stiffnesses a single step of a late frame (50 ms)
        /// overshoots more each frame instead of settling: slices stayed lit and flew apart on a busy machine.
        /// </summary>
        private const double MaxStep = 1 / 120.0;

        public bool Step(double target, double dt, double stiffness = 320, double damping = 20)
        {
            var steps = Math.Max(1, (int)Math.Ceiling(dt / MaxStep));
            var h = dt / steps;
            for (var i = 0; i < steps; i++)
            {
                var force = stiffness * (target - Value) - damping * Velocity;
                Velocity += force * h;
                Value += Velocity * h;
            }
            var settled = Math.Abs(target - Value) < 0.001 && Math.Abs(Velocity) < 0.01;
            if (settled)
            {
                Value = target;
                Velocity = 0;
            }
            return !settled;
        }
    }

    /// <summary>
    /// A frame loop that got no frame for this long is treated as stopped: a frame request can be lost (the window
    /// hidden in between, for one), and every later animation would wait for it, so the slice under a dragged file
    /// would never light up.
    /// </summary>
    internal const long StalledLoopMs = 250;

    private int _loop;           // the current frame loop; frames of an older one are ignored
    private long _lastTick;      // Environment.TickCount64 of the last frame or frame request

    /// <summary>Whether a frame loop is running.</summary>
    internal bool IsAnimating => _animating;

    /// <summary>Frame requests asked again before the animation is finished at once (see <see cref="CheckLoop"/>).</summary>
    internal const int FrameRetries = 2;

    private int _stalls; // times the current animation's frames stopped coming

    private void StartAnimation()
    {
        InvalidateVisual();
        if (_animating && Environment.TickCount64 - _lastTick < StalledLoopMs)
            return;
        _stalls = 0;
        StartLoop();
    }

    private void StartLoop()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null)
        {
            _animating = false;
            return;
        }
        _animating = true;
        _lastFrame = null;
        _lastTick = Environment.TickCount64;
        var loop = ++_loop;
        top.RequestAnimationFrame(time => OnFrame(time, loop));
        Watch(loop);
    }

    private void Watch(int loop) =>
        DispatcherTimer.RunOnce(() =>
        {
            if (loop == _loop)
                CheckLoop();
        }, TimeSpan.FromMilliseconds(StalledLoopMs + 50));

    /// <summary>
    /// Watches the frame loop without waiting for another animation call. When its frames stop (a request lost
    /// while the window was hidden, or the renderer waking up after a long idle), the frame is asked for again; after
    /// <see cref="FrameRetries"/> stalls the animations jump to their end, so an opening donut always appears. Stalls
    /// are counted per animation: frames that trickle in once per retry would otherwise open the donut over seconds.
    /// </summary>
    internal void CheckLoop()
    {
        if (!_animating)
            return;
        if (Environment.TickCount64 - _lastTick < StalledLoopMs)
        {
            Watch(_loop); // frames are coming: keep watching until the loop ends
            return;
        }
        if (++_stalls <= FrameRetries)
        {
            StartLoop();
            return;
        }
        StopAnimations();
    }

    /// <summary>
    /// Ends the frame loop and sets the animations to their end. Called when the window hides: nothing is seen then, and
    /// a loop going on behind a hidden window would keep a processor core busy until the next donut (#2374).
    /// </summary>
    internal void StopAnimations()
    {
        _animating = false;
        _loop++;
        FinishAnimations();
    }

    /// <summary>
    /// Sets the opening, the highlights and the slice layout to where they end (a closing donut closes). The progress
    /// ring keeps its own timers.
    /// </summary>
    internal void FinishAnimations()
    {
        for (var i = 0; i < _hover.Length; i++)
            _hover[i] = new Spring { Value = i == ActiveIndex ? 1 : 0 };
        _centerPulse = default;
        _cancel = new Spring { Value = _externalCenterHot ? 1 : 0 };
        _expand = new Spring { Value = _expanded >= 0 ? 1 : 0 };
        if (_expanded < 0)
            _shownExpanded = -1;
        StepLayout(0, snap: true);
        FinishFlip();
        if (_openClock < double.MaxValue)
        {
            _openClock = double.MaxValue;
            Array.Fill(_open, _closing ? 0 : 1);
            if (_closing)
                FinishClose();
        }
        InvalidateVisual();
    }

    private void OnFrame(TimeSpan time, int loop)
    {
        if (loop != _loop)
            return; // a loop that was given up on as stalled, replaced by a newer one
        _lastTick = Environment.TickCount64;
        var elapsed = _lastFrame is { } last ? Math.Max(0, (time - last).TotalSeconds) : 0;
        var dt = Math.Min(elapsed, 0.05);
        _lastFrame = time;
        var active = Advance(dt, elapsed);

        InvalidateVisual();
        if (active && TopLevel.GetTopLevel(this) is { } top)
            top.RequestAnimationFrame(next => OnFrame(next, loop));
        else
            _animating = false;
    }

    /// <summary>
    /// Advances every animation by <paramref name="dt"/> seconds. Returns true while more frames are needed.
    /// Internal so tests can step time deterministically.
    /// </summary>
    internal bool Advance(double dt, double? elapsed = null)
    {
        var active = false;

        if (!Motion.Enabled)
        {
            for (var i = 0; i < _hover.Length; i++)
            {
                _hover[i].Value = i == ActiveIndex ? 1 : 0;
                _hover[i].Velocity = 0;
            }
            Array.Fill(_open, _closing ? 0 : 1);
            _centerPulse = default;
            _cancel = new Spring { Value = _externalCenterHot ? 1 : 0 };
            _expand = new Spring { Value = _expanded >= 0 ? 1 : 0 };
            if (_expanded < 0)
                _shownExpanded = -1;
            StepLayout(dt);
            FinishFlip(); // animations switched off halfway through a flip
            if (_closing)
                FinishClose();
            active |= StepProgress(dt); // hold timers still run without animation
        }
        else
        {
            // Popping out bounces; letting go settles without a bounce: one below zero would make the faded accent
            // flash once more on its way back.
            for (var i = 0; i < _hover.Length; i++)
                active |= i == ActiveIndex ? _hover[i].Step(1, dt) : _hover[i].Step(0, dt, 320, CriticalDamping);
            active |= _centerPulse.Step(0, dt, 260, 12);
            active |= _cancel.Step(_externalCenterHot ? 1 : 0, dt, 400, CriticalDamping);
            // A soft bounce opening, like the slices popping out; folding away settles without one. The bounce grows the
            // ring by about a pixel, well inside the room kept for it (SubRingSpaceFor).
            active |= _expanded >= 0 ? _expand.Step(1, dt, 320, 24) : _expand.Step(0, dt, 320, CriticalDamping);
            if (_expanded < 0 && _expand.Value <= 0.001)
                _shownExpanded = -1;
            active |= StepProgress(dt);
            active |= StepLayout(dt);
            active |= StepFlip(elapsed ?? dt);

            if (_openClock < double.MaxValue)
            {
                _openClock += elapsed ?? dt;
                var done = true;
                for (var i = 0; i < _open.Length; i++)
                {
                    // Keep the wave brief even with many slices; a late frame must not stretch its duration.
                    var delay = _closing ? 0 : Math.Min(i * OpenStagger, 0.072);
                    var t = Math.Clamp((_openClock - delay) / (_closing ? 0.14 : OpenDuration), 0, 1);
                    _open[i] = _closing
                        ? (i < _closeFrom.Length ? _closeFrom[i] : 1) * (1 - EaseInCubic(t))
                        : EaseOutBack(t);
                    done &= t >= 1;
                }
                if (done)
                {
                    _openClock = double.MaxValue;
                    if (_closing)
                        FinishClose();
                }
                else
                {
                    active = true;
                }
            }
        }

        return active;
    }

    private void FinishClose()
    {
        _closing = false;
        var callback = _closeCallback;
        _closeCallback = null;
        callback?.Invoke();
    }

    private static double EaseOutBack(double t)
    {
        const double c1 = 0.8;
        const double c3 = c1 + 1;
        return 1 + c3 * Math.Pow(t - 1, 3) + c1 * Math.Pow(t - 1, 2);
    }

    private static double EaseInCubic(double t) => t * t * t;

    // ───────────────────────── Rendering ─────────────────────────

    public override void Render(DrawingContext context)
    {
        var center = Center;
        var r2 = OuterRadius;
        var r1 = InnerRadius;
        var n = Count;
        var typeface = new Typeface(GetValue(TextElement.FontFamilyProperty), FontStyle.Normal, FontWeight.SemiBold);
        var typefaceRegular = new Typeface(GetValue(TextElement.FontFamilyProperty));

        if (_progressMode)
        {
            RenderProgress(context, center, r1, r2, typeface, typefaceRegular);
            return;
        }

        RenderRing(context, center, r1, r2, n, typeface, typefaceRegular);

        var reaching = _expanded >= 0 ? _expanded : _pendingGroup;
        if (!IsEditMode && reaching >= 0 && reaching < n && Items![reaching].Children is { Count: > 0 } reachable)
            DrawHitBackdrop(context, center, reaching, reachable.Count);
        if (!IsEditMode && _shownExpanded >= 0 && _shownExpanded < n && _expand.Value > 0.01)
            DrawSubRing(context, center, typeface, typefaceRegular);
        if (HasOldGroupRing)
            DrawOldSubRing(context, center, typeface, typefaceRegular);

        DrawCenter(context, center, r1, typeface, typefaceRegular);

        if (IsEditMode && _hoverIndex >= 0 && _hoverIndex < n && _dimmedIndex < 0 && !IsFlipping)
            DrawEditButton(context, EditButtonCenter(_hoverIndex));
    }

    /// <summary>The shadow, the slices and the edit mode's drop preview.</summary>
    private void RenderRing(DrawingContext context, Point center, double r1, double r2, int n, Typeface typeface, Typeface typefaceRegular)
    {
        DrawSoftShadow(context, center, r2);

        if (n == 0)
        {
            var ring = CreateRing(center, r1, r2);
            context.DrawGeometry(WithOpacity(SliceBrush, SliceOpacity), BorderPen(), ring);
            if (_dropTargetIndex >= 0)
                context.DrawGeometry(WithOpacity(AccentBrush, 0.35), null, ring);
        }

        var labels = n > 0
            ? LabelPlan(Items!, center, r1, r2, i => IsEditMode && i < _mid.Length
                ? (_mid[i].Value, _span[i].Value)
                : (DonutGeometry.MidAngle(i, n), DonutGeometry.Span(n)), DonutScale, typeface, typefaceRegular)
            : [];
        for (var i = 0; i < n; i++)
        {
            if (IsFlipping && SliceFlipWidth(false, i) == 0)
                continue;
            var item = Items![i];
            var open = i < _open.Length ? _open[i] : 1;
            if (open <= 0.001)
                continue;

            var previewing = IsEditMode && i < _mid.Length;
            var hover = i < _hover.Length && _previewSlot < 0 ? _hover[i].Value : 0;
            var mid = previewing ? _mid[i].Value : DonutGeometry.MidAngle(i, n);
            var span = previewing ? _span[i].Value : DonutGeometry.Span(n);
            if (span < 0.01)
                continue;
            var offset = DonutGeometry.PointAt(new Point(0, 0), hover * PopOut, mid);

            // Open animation: scale up from the centre with a small twist.
            var scale = 0.78 + 0.22 * open;
            var rotate = (1 - Math.Min(open, 1)) * -0.12;
            var transform =
                Matrix.CreateTranslation(-center.X, -center.Y) *
                Matrix.CreateRotation(rotate) *
                Matrix.CreateScale(scale * (1 + hover * 0.025), scale * (1 + hover * 0.025)) *
                Matrix.CreateTranslation(center.X + offset.X, center.Y + offset.Y) *
                SliceFlipTransform(false, i);

            using (context.PushTransform(transform))
            using (context.PushOpacity(Math.Clamp(open, 0, 1) * (i == _dimmedIndex ? 0.3 : 1)))
            {
                var wedge = CreateWedge(center, r1, r2, mid, span);
                context.DrawGeometry(WithOpacity(SliceBrush, SliceOpacity * (item.IsEnabled ? 1 : 0.55)), BorderPen(), wedge);

                // The accent fades in and out with the highlight (no floor: a floor made it vanish with a jump).
                var emphasis = i == _dropTargetIndex ? 1.0 : hover;
                if (emphasis > 0.01 && item.IsEnabled)
                    context.DrawGeometry(WithOpacity(AccentBrush, 0.82 * Math.Clamp(emphasis, 0, 1)), null, wedge);

                var hot = (i == ActiveIndex || i == _dropTargetIndex) && item.IsEnabled;
                DrawSliceLabel(context, labels[i], item.IsEnabled, hot);
                DrawGroupMark(context, item, center, r2, mid, hot);
            }
        }

        if (_oldFace is { } old && _oldFaceItems is { } oldItems)
        {
            var oldLabels = LabelPlan(oldItems, center, r1, r2, i => (old[i].Mid, old[i].Span), DonutScale, typeface, typefaceRegular);
            for (var i = 0; i < old.Length; i++)
            {
                var slice = old[i];
                if (SliceFlipWidth(true, i) == 0 || slice.Open <= 0.001)
                    continue;
                var offset = DonutGeometry.PointAt(new Point(0, 0), slice.Hover * PopOut, slice.Mid);
                var scale = 0.78 + 0.22 * slice.Open;
                var rotate = (1 - Math.Min(slice.Open, 1)) * -0.12;
                var transform = Matrix.CreateTranslation(-center.X, -center.Y) * Matrix.CreateRotation(rotate) *
                                Matrix.CreateScale(scale * (1 + slice.Hover * 0.025), scale * (1 + slice.Hover * 0.025)) *
                                Matrix.CreateTranslation(center.X + offset.X, center.Y + offset.Y) *
                                SliceFlipTransform(true, i);
                using (context.PushTransform(transform))
                using (context.PushOpacity(Math.Clamp(slice.Open, 0, 1) * (slice.Dimmed ? 0.3 : 1)))
                {
                    var wedge = CreateWedge(center, r1, r2, slice.Mid, slice.Span);
                    context.DrawGeometry(WithOpacity(SliceBrush, SliceOpacity * (slice.Item.IsEnabled ? 1 : 0.55)), BorderPen(), wedge);
                    if (slice.Emphasis > 0.01 && slice.Item.IsEnabled)
                        context.DrawGeometry(WithOpacity(AccentBrush, 0.82 * Math.Clamp(slice.Emphasis, 0, 1)), null, wedge);
                    DrawSliceLabel(context, oldLabels[i], slice.Item.IsEnabled, slice.Hot && slice.Item.IsEnabled);
                    DrawGroupMark(context, slice.Item, center, r2, slice.Mid, slice.Hot && slice.Item.IsEnabled);
                }
            }
        }

        if (IsEditMode && _previewSpan.Value > 0.01)
            DrawPreview(context, center, r1, r2, typeface, typefaceRegular);
    }

    private void DrawSoftShadow(DrawingContext context, Point center, double r2)
    {
        // A radial gradient ring fakes a soft drop shadow without blur effects (cheap on any GPU).
        var shadowRadius = r2 + 14;
        var brush = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, 0, 0, 0), 0),
                new GradientStop(Color.FromArgb(0, 0, 0, 0), (r2 - 18) / shadowRadius),
                new GradientStop(Color.FromArgb(46, 0, 0, 0), (r2 - 2) / shadowRadius),
                new GradientStop(Color.FromArgb(0, 0, 0, 0), 1),
            },
        };
        var opening = _open.Length == 0 ? 1 : Math.Clamp(_open.Average(), 0, 1);
        using (context.PushOpacity(opening * ShadowCoverage))
            context.DrawEllipse(brush, null, new Point(center.X, center.Y + 4), shadowRadius, shadowRadius);
    }

    private void DrawCenter(DrawingContext context, Point center, double r1, Typeface bold, Typeface regular)
    {
        var pulse = 1 + _centerPulse.Value * 0.06;
        var radius = (r1 - 6) * pulse;
        var cancelHot = _externalCenterHot;
        context.DrawEllipse(CenterBrush, BorderPen(), center, radius, radius);
        // #1446: a file over the centre would cancel; the system's ⊘ cursor alone was easy to miss.
        var cancel = CancelAmount;
        if (cancel > 0)
            context.DrawEllipse(WithOpacity(DangerBrush, CancelTint * cancel), new Pen(WithOpacity(DangerBrush, cancel), 2), center, radius, radius);

        // The text and its icons grow and shrink with the donut, as the hub does.
        var scale = DonutScale;
        using var scaled = context.PushTransform(Matrix.CreateTranslation(-center.X, -center.Y) * Matrix.CreateScale(scale, scale) *
                                                 Matrix.CreateTranslation(center.X, center.Y));
        var key = new CenterPlanKey(CenterNotice, CenterTitle, CenterSubtitle, CenterHint, CenterHintWheel,
            // The bold "cancel" line keeps the text colour: red on the red tint misses 4.5:1 in the Soft and light looks.
            radius, scale, bold, regular, Foreground, cancelHot ? Foreground : SecondaryForeground,
            SecondaryForeground, CultureInfo.CurrentUICulture.Name, TextDirection, cancelHot);
        if (!_centerPlans.TryGetValue(key, out var plan))
        {
            if (_centerPlans.Count >= MaxCachedPlans) _centerPlans.Clear();
            _centerPlans[key] = plan = PlanCenter(key);
        }
        if (string.IsNullOrEmpty(CenterNotice))
        {
            if (cancelHot)
                DrawCancelMark(context, new Point(center.X, center.Y + plan.TitleTop - CancelMarkSize / 2 - CancelMarkGap), cancel);
            // Preserve the original absolute-coordinate draw order, including subpixel icon placement.
            var y = center.Y + plan.TitleTop;
            DrawCentered(context, plan.Title!, center.X, y);
            y += plan.Title!.Height;
            if (!string.IsNullOrEmpty(CenterSubtitle))
            {
                DrawCentered(context, plan.Subtitle, center.X, y + 2);
                y += plan.Subtitle.Height + 2;
            }
            if (plan.Hint is not null)
                using (context.PushOpacity(0.85))
                    DrawCenterHint(context, plan.Hint, center.X, y + 5);
            return;
        }
        if (plan.Title is not null) DrawCentered(context, plan.Title, center.X, center.Y + plan.TitleTop);
        if (!string.IsNullOrEmpty(CenterSubtitle))
            DrawCentered(context, plan.Subtitle, center.X, center.Y + plan.SubtitleTop);
        if (plan.Hint is not null)
            using (context.PushOpacity(0.85))
            using (context.PushTransform(Matrix.CreateScale(plan.HintScale, plan.HintScale) *
                Matrix.CreateTranslation(center.X, center.Y + plan.HintTop)))
                DrawCenterHint(context, plan.Hint, 0, 0);
    }

    private readonly record struct CenterPlanKey(string? Notice, string? Title, string? Subtitle, string? Hint,
        bool Wheel, double Radius, double Scale, Typeface Bold, Typeface Regular, IBrush? Foreground,
        IBrush? ActionBrush, IBrush? HintBrush, string Culture, FlowDirection Direction, bool Cancel);

    private const double CancelMarkSize = 12, CancelMarkGap = 4;

    /// <summary>The ✕ above the centre's text while a drop there would cancel, in <see cref="DangerBrush"/>.</summary>
    private void DrawCancelMark(DrawingContext context, Point at, double opacity)
    {
        var pen = new Pen(WithOpacity(DangerBrush, opacity), 2.2, lineCap: PenLineCap.Round);
        var half = CancelMarkSize / 2;
        context.DrawLine(pen, new Point(at.X - half, at.Y - half), new Point(at.X + half, at.Y + half));
        context.DrawLine(pen, new Point(at.X - half, at.Y + half), new Point(at.X + half, at.Y - half));
    }
    private sealed record CenterPlan(FormattedText? Title, FormattedText Subtitle, FormattedText? Hint,
        double TitleTop, double SubtitleTop, double HintTop, double HintScale);
    private readonly Dictionary<CenterPlanKey, CenterPlan> _centerPlans = new();

    private CenterPlan PlanCenter(CenterPlanKey key)
    {
        var maxWidth = key.Radius * 1.6 / key.Scale;
        var notice = !string.IsNullOrEmpty(key.Notice);
        var title = notice
            ? CachedText(key.Notice!, key.Regular, 11.5, key.Foreground, maxWidth, int.MaxValue)
            : CachedText(key.Title ?? "", key.Bold, 14, key.Foreground, maxWidth, 2);
        // This is deliberately identical to the no-notice action layout. The notice never takes its width.
        // #1446: "Drop here to cancel" in bold while it applies.
        var subtitle = CachedText(key.Subtitle ?? "", key.Cancel ? key.Bold : key.Regular, 11.5, key.ActionBrush, maxWidth, 2);
        var hintIcons = FlipArrowSize + (key.Wheel ? MouseWidth + MouseGap : 0) + IconGap;
        var hint = string.IsNullOrEmpty(key.Hint) ? null
            : CachedText(key.Hint, key.Regular, 10.5, key.HintBrush, maxWidth * 0.85 - hintIcons);
        var subtitleGap = 2.0;
        var hintGap = 5.0;
        var total = title.Height + (string.IsNullOrEmpty(key.Subtitle) ? 0 : subtitle.Height + subtitleGap)
            + (hint is null ? 0 : hint.Height + hintGap);
        // The ✕ sits above the title; the block stays centred with it.
        var cancelMark = key.Cancel && !notice ? CancelMarkSize + CancelMarkGap : 0;
        total += cancelMark;
        var fitScale = 1.0;
        var complete = true;
        if (notice)
        {
            var width = Math.Max(Math.Max(title.Width, subtitle.Width), hint is null ? 0 : hint.Width + hintIcons);
            fitScale = Math.Clamp(key.Radius * 1.9 / key.Scale / Math.Sqrt(width * width + total * total), 0.78, 1);
            var line = CachedText(key.Notice!, key.Regular, 11.5 * fitScale, key.Foreground, maxWidth);
            var otherHeight = total - title.Height;
            var maxLines = Math.Max(1, (int)((key.Radius * 1.5 / key.Scale - otherHeight) / line.Height));
            title = CachedText(key.Notice!, key.Regular, 11.5 * fitScale, key.Foreground, maxWidth, maxLines);
            complete = title.Height >= CachedText(key.Notice!, key.Regular, 11.5 * fitScale,
                key.Foreground, maxWidth, int.MaxValue).Height;
            total = title.Height + otherHeight;
        }
        var titleTop = -total / 2 + cancelMark;
        var subtitleTop = titleTop + title.Height + subtitleGap;
        var hintTop = (string.IsNullOrEmpty(key.Subtitle) ? titleTop + title.Height : subtitleTop + subtitle.Height) + hintGap;
        // The no-notice path retains the original file count, metric spacing and unscaled hint.
        // Containment and yielding apply only to the replacement notice.
        if (!notice) return new(title, subtitle, hint, titleTop, subtitleTop, hintTop, 1);
        var hintBounds = hint is null ? null : CenterHintBounds(hint);
        var originalHintBounds = hintBounds;
        var hintScale = 1.0;
        if (complete && Place(keepPosition: true)) return Result();

        // Search the circle's full diameter using actual ink. Let the secondary hint yield before
        // truncating a complete notice; a platform's wider glyphs must not decide that priority.
        for (var lines = int.MaxValue; lines >= 1; lines = lines == int.MaxValue ? 3 : lines - 1)
            for (var hintStep = 10; hintStep >= (hint is not null && lines == int.MaxValue ? 5 : 10); hintStep--)
            {
                hintScale = hintStep / 10.0;
                hintBounds = originalHintBounds?.Select(b =>
                    b.TransformToAABB(Matrix.CreateScale(hintScale, hintScale))).ToList();
                for (var smaller = 0; smaller < 2; smaller++)
                    for (var step = 10; step >= 1; step--)
                    {
                        title = NoticeText(11.5 * (smaller == 0 ? fitScale : 0.78),
                            key.Radius * 2 / key.Scale * step / 10, lines);
                        Stack();
                        if (Place()) return Result();
                    }
            }
        title = null;
        hintScale = 1;
        hintBounds = originalHintBounds;
        Stack();
        CenterPlan? withoutNotice = null;
        if (Place())
        {
            withoutNotice = Result();
            if (hint is null) return withoutNotice;
        }
        if (hint is not null && withoutNotice is null)
            for (var step = 9; step >= 1; step--)
            {
                hint = CachedText(key.Hint!, key.Regular, 10.5, key.HintBrush,
                    Math.Max(10, (maxWidth * 0.85 - hintIcons) * step / 10));
                hintBounds = CenterHintBounds(hint);
                Stack();
                if (Place())
                {
                    withoutNotice = Result();
                    break;
                }
            }
        // A minimum hub can lack room even after the notice yields. Fit the secondary hint as a unit,
        // including its strokes, rather than taking any glyphs or font size from the action.
        if (hint is not null)
        {
            var unscaled = CenterHintBounds(hint);
            for (var step = 9; step >= 5; step--)
            {
                hintScale = step / 10.0;
                hintBounds = unscaled.Select(b => b.TransformToAABB(Matrix.CreateScale(hintScale, hintScale))).ToList();
                Stack();
                if (Place())
                {
                    for (var width = 10; width >= 1; width--)
                    {
                        title = NoticeText(11.5 * 0.78, maxWidth * width / 10, 1);
                        Stack();
                        if (Place()) return Result();
                    }
                    title = null;
                    Stack();
                    if (Place()) withoutNotice = Result();
                }
            }
        }
        // If even the unchanged guidance cannot fit, never return the last rejected candidate.
        // Keep the original baseline positions and omit only the replacement notice.
        return withoutNotice ?? PlanCenter(key with { Notice = null }) with { Title = null };

        CenterPlan Result() => new(title, subtitle, hint, titleTop, subtitleTop, hintTop, hintScale);

        FormattedText NoticeText(double size, double width, int lines) =>
            CachedText(key.Notice!, key.Regular, size, key.Foreground,
                Math.Max(Math.Ceiling(CachedText("…", key.Regular, size, key.Foreground, maxWidth).Width), width), lines);

        void Stack()
        {
            // Pack actual ink, not the empty leading/trailing space of the font's metric boxes.
            var bottom = 0.0;
            titleTop = 0;
            if (title is not null)
            {
                var bounds = TextBounds(title);
                if (bounds.Count > 0)
                {
                    titleTop = -bounds.Min(b => b.Top);
                    bottom = titleTop + bounds.Max(b => b.Bottom) + (string.IsNullOrEmpty(key.Subtitle) ? 0.5 : subtitleGap);
                }
            }
            if (!string.IsNullOrEmpty(key.Subtitle))
            {
                subtitleTop = bottom - TextBounds(subtitle).Min(b => b.Top);
                bottom = subtitleTop + TextBounds(subtitle).Max(b => b.Bottom) + 0.5;
            }
            hintTop = hintBounds is null ? bottom : bottom - hintBounds.Min(b => b.Top);
        }

        bool Place(bool keepPosition = false)
        {
            if (title is not null && !string.IsNullOrEmpty(key.Subtitle)
                && subtitleTop + TextBounds(subtitle).Min(b => b.Top)
                    - titleTop - TextBounds(title).Max(b => b.Bottom) < subtitleGap - 1e-6)
                return false;
            var r = key.Radius / key.Scale;
            var lower = double.NegativeInfinity;
            var upper = double.PositiveInfinity;
            bool Include(IEnumerable<Rect> bounds, double y)
            {
                foreach (var b in bounds)
                {
                    var edge = Math.Max(Math.Abs(b.Left), Math.Abs(b.Right));
                    if (edge >= r) return false;
                    var halfChord = Math.Sqrt(r * r - edge * edge);
                    lower = Math.Max(lower, -halfChord - b.Top - y);
                    upper = Math.Min(upper, halfChord - b.Bottom - y);
                }
                return lower <= upper;
            }
            if (title is not null && !Include(TextBounds(title), titleTop)) return false;
            if (!string.IsNullOrEmpty(key.Subtitle) && !Include(TextBounds(subtitle), subtitleTop)) return false;
            if (hintBounds is not null && !Include(hintBounds, hintTop)) return false;
            if (keepPosition) return lower <= 0 && upper >= 0;
            var move = (lower + upper) / 2;
            titleTop += move;
            subtitleTop += move;
            hintTop += move;
            return true;
        }
    }

    private List<Rect> CenterHintBounds(FormattedText hint)
    {
        var drawing = new DrawingGroup();
        using (var context = drawing.Open()) DrawCenterHint(context, hint, 0, 0);
        var bounds = new List<Rect>();
        void Walk(Drawing item, Matrix transform)
        {
            if (item is DrawingGroup group)
            {
                var within = (group.Transform?.Value ?? Matrix.Identity) * transform;
                foreach (var child in group.Children) Walk(child, within);
            }
            else if (item is GlyphRunDrawing { GlyphRun: { } glyph })
                bounds.Add(glyph.InkBounds.TransformToAABB(transform));
            else if (item is GeometryDrawing { Geometry: { } geometry } shape)
                bounds.Add((shape.Pen is { } pen ? geometry.GetRenderBounds(pen) : geometry.Bounds).TransformToAABB(transform));
        }
        Walk(drawing, Matrix.Identity);
        return bounds;
    }

    private void DrawCenterHint(DrawingContext context, FormattedText hint, double centerX, double top)
    {
        var hintIcons = FlipArrowSize + (CenterHintWheel ? MouseWidth + MouseGap : 0) + IconGap;
        var left = centerX - (hintIcons + hint.Width) / 2;
        var rtl = TextDirection == FlowDirection.RightToLeft;
        var textLeft = rtl ? left : left + hintIcons;
        var middle = top + hint.Height / 2;
        var x = rtl ? left + hint.Width + IconGap : left;
        var arrowFirst = rtl && CenterHintWheel;
        if (CenterHintWheel && !arrowFirst)
        {
            DrawMouse(context, new Rect(x, middle - 5, MouseWidth, 10), SecondaryForeground);
            x += MouseWidth + MouseGap;
        }
        DrawFlipArrow(context, new Point(x + FlipArrowSize / 2, middle), FlipArrowSize / 2, SecondaryForeground);
        x += FlipArrowSize + (arrowFirst ? MouseGap : IconGap);
        if (arrowFirst)
            DrawMouse(context, new Rect(x, middle - 5, MouseWidth, 10), SecondaryForeground);
        DrawCentered(context, hint, textLeft + hint.Width / 2, top);
    }

    // The hub hint's icons: the flip arrow, the mouse (wheel only) and the room between them and before the text. The
    // arrow's head reaches a little past its circle towards the mouse, so that gap is wider.
    private const double FlipArrowSize = 10, MouseWidth = 7, IconGap = 4, MouseGap = 6;

    /// <summary>
    /// A small arrow turning clockwise round <paramref name="center"/>, the "flip" in the hub hint: three quarters of a
    /// circle with a solid head at its end.
    /// </summary>
    internal static void DrawFlipArrow(DrawingContext context, Point center, double radius, IBrush? brush)
    {
        var pen = new Pen(brush, 1.2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        // Angles in radians from 3 o'clock, growing clockwise on screen (y points down). From half past one round to half
        // past ten, leaving a quarter of the circle open at the top for the head to point into. A narrower gap let the
        // head run into the start of the arc.
        const double start = -Math.PI / 4, sweep = Math.PI * 3 / 2;
        Point At(double angle) => new(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));
        var endAngle = start + sweep;
        var arc = new StreamGeometry();
        using (var g = arc.Open())
        {
            g.BeginFigure(At(start), false);
            g.ArcTo(At(endAngle), new Size(radius, radius), 0, sweep > Math.PI, SweepDirection.Clockwise);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, arc);

        // The head: a small solid triangle. Its base crosses the end of the arc and its point goes on along the circle's
        // tangent there, into the gap. Two thin strokes ran almost parallel to the ring at this size and blurred into it.
        var end = At(endAngle);
        var along = new Vector(-Math.Sin(endAngle), Math.Cos(endAngle)); // clockwise
        var outward = new Vector(Math.Cos(endAngle), Math.Sin(endAngle));
        var length = radius * 0.72;
        var halfWidth = radius * 0.5;
        var head = new StreamGeometry();
        using (var g = head.Open())
        {
            g.BeginFigure(end + along * length, true);
            g.LineTo(end + outward * halfWidth);
            g.LineTo(end - outward * halfWidth);
            g.EndFigure(true);
        }
        context.DrawGeometry(brush, new Pen(brush, 0.7, lineJoin: PenLineJoin.Round), head);
    }

    /// <summary>An outline of a mouse with its wheel, filling <paramref name="box"/>.</summary>
    private static void DrawMouse(DrawingContext context, Rect box, IBrush? brush)
    {
        var pen = new Pen(brush, 1.1);
        context.DrawRectangle(null, pen, box, box.Width / 2, box.Width / 2);
        context.DrawLine(pen, new Point(box.Center.X, box.Top + 2), new Point(box.Center.X, box.Top + 4.5));
    }

    // ───────────────────────── Slice labels ─────────────────────────

    /// <summary>
    /// How large the donut is against the default size (radius 150): names, icons, margins, the chevron and the centre
    /// text grow and shrink with it.
    /// </summary>
    internal double DonutScale => OuterRadius / SliceLabelLayout.DefaultRadius;

    private SliceLabelLayout? _labelLayout;
    private readonly Dictionary<LabelPlanKey, IReadOnlyList<SliceLabel>> _labelPlans = new();
    private const int MaxCachedPlans = 64;

    // A ring's labels are laid out again only when something they depend on changes: its items, its slices' shapes, the
    // donut's size or the label settings. Animations move the drawn labels with transforms.
    private readonly record struct LabelPlanKey(IReadOnlyList<DonutItem> Items, Point Center, double Inner, double Outer,
        int Shapes, double Scale, double LabelScale, bool Captions, LabelShow Show);

    private SliceLabelLayout LabelLayout(Typeface bold, Typeface regular)
    {
        var fonts = new LabelFonts(bold, regular, TextDirection);
        if (_labelLayout is null || _labelLayout.Fonts != fonts)
        {
            _labelLayout = new SliceLabelLayout(fonts);
            _labelPlans.Clear();
        }
        return _labelLayout;
    }

    /// <summary>
    /// The labels of one ring of <paramref name="items"/> between <paramref name="inner"/> and
    /// <paramref name="outer"/>, slice <c>i</c> centred on <c>slice(i).Mid</c> and <c>slice(i).Span</c> wide.
    /// </summary>
    private IReadOnlyList<SliceLabel> LabelPlan(IReadOnlyList<DonutItem> items, Point center, double inner, double outer,
        Func<int, (double Mid, double Span)> slice, double scale, Typeface bold, Typeface regular, bool fitScale = false)
    {
        var layout = LabelLayout(bold, regular);
        var shapes = new HashCode();
        for (var i = 0; i < items.Count; i++)
        {
            var (mid, span) = slice(i);
            shapes.Add(mid);
            shapes.Add(span);
        }
        var key = new LabelPlanKey(items, center, inner, outer, shapes.ToHashCode(), scale, LabelScale, ShowCaptions, DefaultShow);
        if (_labelPlans.TryGetValue(key, out var plan))
            return plan;
        if (_labelPlans.Count >= MaxCachedPlans)
            _labelPlans.Clear();
        var inputs = items.Select((item, i) =>
        {
            var (mid, span) = slice(i);
            // The slices of this ring only: the outgoing face of a flip, or a group's ring, compares among its own.
            return new SliceLabelInput(item.Label, item.Caption, item.IconKey, item.Show ?? DefaultShow,
                new SliceShape(center, inner, outer, mid, span, GapPixels, item.IsGroup ? ChevronIn : 0, item.IsGroup ? ChevronReach : 0),
                item.Direction ?? LabelDirection.Auto,
                NeedsCaption: item.KeepsCaption || SharesItsName(item, items));
        }).ToList();
        PlansMade++;
        return _labelPlans[key] = fitScale
            ? layout.PlanRingToFit(inputs, LabelScale, scale, ShowCaptions)
            : layout.PlanRing(inputs, LabelScale, scale, ShowCaptions);
    }

    /// <summary>How many ring layouts were worked out (tests: not one per frame).</summary>
    internal int PlansMade { get; private set; }

    /// <summary>
    /// The labels of the face (at rest) and of every group's ring, laid out as they are drawn, in the given fonts
    /// (tests: whether names fit, without drawing).
    /// </summary>
    internal (IReadOnlyList<SliceLabel> Face, IReadOnlyList<IReadOnlyList<SliceLabel>> Rings) PlanLabels(Typeface bold, Typeface regular)
    {
        var items = Items ?? [];
        var n = items.Count;
        var space = SubRingSpaceFor(OuterRadius, GroupRingSize);
        var center = new Point(OuterRadius + space, OuterRadius + space);
        var face = n == 0 ? [] : LabelPlan(items, center, InnerRadius, OuterRadius,
            i => (DonutGeometry.MidAngle(i, n), DonutGeometry.Span(n)), DonutScale, bold, regular);
        var (inner, outer) = SubRadii;
        var rings = items.Select((item, group) =>
        {
            if (item.Children is not { Count: > 0 } children)
                return (IReadOnlyList<SliceLabel>)[];
            var span = SubSpanOf(children.Count);
            var mid = DonutGeometry.MidAngle(group, n);
            return LabelPlan(children, center, inner, outer,
                k => (DonutGeometry.SubMidAngle(mid, k, children.Count, span), span), RingScale, bold, regular, fitScale: true);
        }).ToList();
        return (face, rings);
    }

    /// <summary>
    /// Draws a slice's laid-out icon and name in its text colour (on the accent when it's highlighted).
    /// </summary>
    private void DrawSliceLabel(DrawingContext context, SliceLabel label, bool enabled, bool hot)
    {
        var brush = hot ? OnAccentBrush : enabled ? Foreground : SecondaryForeground;
        if (label.IconSize > 0 && SliceIcons.Geometry(label.IconKey) is { } icon)
        {
            var k = label.IconSize / SliceIcons.Box;
            using (context.PushTransform(Matrix.CreateTranslation(-SliceIcons.Box / 2, -SliceIcons.Box / 2) *
                                         Matrix.CreateScale(k, k) *
                                         Matrix.CreateTranslation(label.IconCenter.X, label.IconCenter.Y)))
                context.DrawGeometry(brush, null, icon);
        }
        if (label.Text is not { } text || _labelLayout is not { } layout)
            return;
        var fonts = layout.Fonts;
        var at = text.Anchor;
        if (text.Curved)
        {
            // Bent along the ring: each letter on its line's circle, upright to the reader.
            foreach (var glyph in layout.CurvedGlyphs(label.Zone, text))
            {
                var letter = new FormattedText(KeepKoreanWords(glyph.Text), CultureInfo.CurrentUICulture, fonts.Direction,
                    fonts.Bold, text.Size, brush);
                using (context.PushTransform(Matrix.CreateTranslation(-glyph.Advance / 2, -text.LineHeights[glyph.Line] / 2) *
                                             Matrix.CreateRotation(glyph.Rotation) *
                                             Matrix.CreateTranslation(glyph.At.X, glyph.At.Y)))
                    context.DrawText(letter, new Point(0, 0));
            }
            return;
        }
        using (context.PushTransform(Matrix.CreateTranslation(-at.X, -at.Y) * Matrix.CreateRotation(text.Rotation) *
                                     Matrix.CreateTranslation(at.X, at.Y)))
        {
            var y = at.Y - text.Height / 2;
            for (var i = 0; i < text.Lines.Count; i++)
            {
                DrawCentered(context, SliceLabelLayout.MakeLine(text.Lines[i], fonts.Bold, text.Size, brush, fonts.Direction, text.Width), at.X, y);
                y += text.LineHeights[i];
            }
            if (text.Caption is { } caption)
                DrawCentered(context, SliceLabelLayout.MakeLine(caption, fonts.Regular, text.CaptionSize,
                    hot ? OnAccentBrush : SecondaryForeground, fonts.Direction, text.Width), at.X, y);
        }
    }

    /// <summary>Another slice of <paramref name="face"/> has the name, and only the caption tells them apart.</summary>
    private static bool SharesItsName(DonutItem item, IReadOnlyList<DonutItem> face) =>
        face.Any(other => !ReferenceEquals(other, item) && string.Equals(other.Label, item.Label, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A group slice's mark: a small chevron by its outer edge pointing outward, where its ring fans out, as a
    /// submenu's ▸ points to where it opens. Drawn inside the slice's transform, it opens, pops out and flips with it.
    /// </summary>
    private void DrawGroupMark(DrawingContext context, DonutItem item, Point center, double r2, double mid, bool hot)
    {
        if (!item.IsGroup)
            return;
        var brush = hot ? OnAccentBrush : SecondaryForeground;
        if (brush is null)
            return;
        var size = DonutScale;
        var pen = new Pen(brush, GroupMarkStroke * size, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        using (context.PushOpacity(item.IsEnabled ? 1 : 0.5))
            context.DrawGeometry(null, pen, CreateGroupMark(center, r2, mid, size));
    }

    // The marks are drawn every frame with their slices and kept the same way as the slices' shapes (see _wedges).
    private readonly Dictionary<(Point C, double R2, double Mid, double Size), StreamGeometry> _groupMarks = new();

    private StreamGeometry CreateGroupMark(Point c, double r2, double mid, double size)
    {
        var key = (c, r2, mid, size);
        if (_groupMarks.TryGetValue(key, out var cached))
            return cached;
        if (_groupMarks.Count >= MaxCachedWedges)
            _groupMarks.Clear();
        return _groupMarks[key] = BuildGroupMark(c, r2, mid, size);
    }

    private static StreamGeometry BuildGroupMark(Point c, double r2, double mid, double size)
    {
        var inset = GroupMarkInset * size;
        var tip = DonutGeometry.PointAt(c, r2 - inset, mid);
        var back = r2 - inset - GroupMarkDepth * size;
        // The arms' ends sit GroupMarkHalfWidth to either side of the slice's middle line.
        var turn = GroupMarkHalfWidth * size / back;
        var mark = new StreamGeometry();
        using var g = mark.Open();
        g.BeginFigure(DonutGeometry.PointAt(c, back, mid - turn), false);
        g.LineTo(tip);
        g.LineTo(DonutGeometry.PointAt(c, back, mid + turn));
        g.EndFigure(false);
        return mark;
    }

    private const double DefaultOuterRadius = 150;

    // The group mark at the default radius: its tip this far in from the outer edge, its arms this far back and this
    // far to each side, and its line this thick.
    private const double GroupMarkInset = 7, GroupMarkDepth = 4.5, GroupMarkHalfWidth = 5, GroupMarkStroke = 1.6;

    /// <summary>
    /// A group slice's chevron, for its label to keep clear of: its middle this far in from the outer edge, and its
    /// arms' ends and line this far round that.
    /// </summary>
    private double ChevronIn => (GroupMarkInset + GroupMarkDepth / 2) * DonutScale;

    /// <inheritdoc cref="ChevronIn"/>
    private double ChevronReach =>
        (Math.Sqrt(GroupMarkHalfWidth * GroupMarkHalfWidth + GroupMarkDepth * GroupMarkDepth / 4) + GroupMarkStroke / 2) * DonutScale;

    /// <summary>Chinese characters, kana and the CJK symbols and full-width forms: a line may break between any two.</summary>
    internal static bool IsHanOrKana(char c) =>
        c is >= '\u2E80' and <= '\u312F' or >= '\u3190' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFFEF';

    /// <summary>
    /// Korean is written with spaces between words and wraps there, but the text layout also breaks between any two
    /// Hangul syllables ("ZIP 하나|로"). A word joiner between them keeps each word on one line.
    /// </summary>
    internal static string KeepKoreanWords(string text)
    {
        if (!text.Any(IsHangul))
            return text;
        var kept = new System.Text.StringBuilder(text.Length * 2);
        for (var i = 0; i < text.Length; i++)
        {
            kept.Append(text[i]);
            if (i + 1 < text.Length && IsHangul(text[i]) && IsHangul(text[i + 1]))
                kept.Append('\u2060');
        }
        return kept.ToString();
    }

    private static bool IsHangul(char c) => c is >= '\uAC00' and <= '\uD7A3';

    private Point EditButtonCenter(int index)
    {
        var mid = DonutGeometry.MidAngle(index, Count);
        return DonutGeometry.PointAt(Center, OuterRadius - 14 + PopOut, mid);
    }

    private void DrawEditButton(DrawingContext context, Point at)
    {
        context.DrawEllipse(AccentBrush, new Pen(CenterBrush, 2), at, 12, 12);
        var bounds = PencilIcon.Bounds;
        var s = 13 / Math.Max(bounds.Width, bounds.Height);
        var matrix = Matrix.CreateTranslation(-bounds.Center.X, -bounds.Center.Y) * Matrix.CreateScale(s, s) * Matrix.CreateTranslation(at.X, at.Y);
        using (context.PushTransform(matrix))
            context.DrawGeometry(OnAccentBrush, null, PencilIcon);
    }

    /// <summary>
    /// Draws text horizontally centred on <paramref name="centerX"/>.
    /// The text is laid out with <see cref="TextAlignment.Center"/> inside a box of <see cref="FormattedText.MaxTextWidth"/>,
    /// so the box (not the measured <see cref="FormattedText.Width"/>) must be centred — otherwise short labels
    /// drift right by (box − text) / 2.
    /// </summary>
    internal static void DrawCentered(DrawingContext context, FormattedText text, double centerX, double top) =>
        context.DrawText(text, new Point(centerX - text.MaxTextWidth / 2, top));

    private Pen? BorderPen() => SliceBorderBrush is null ? null : new Pen(SliceBorderBrush, 1);

    // Text shaping is much more expensive than the slice transforms. Keep layouts across frames,
    // with all layout/paint inputs in the key so language, theme and hover changes remain correct.
    private readonly Dictionary<(string Text, Typeface Typeface, double Size, IBrush? Brush, double Width, int Lines, string Culture), FormattedText> _textLayouts = new();
    private readonly ConditionalWeakTable<FormattedText, List<Rect>> _textBounds = new();

    private List<Rect> TextBounds(FormattedText text) => _textBounds.GetValue(text, layout =>
    {
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
            DrawCentered(context, layout, 0, 0);
        var bounds = new List<Rect>();
        void Walk(Drawing item, Matrix transform)
        {
            if (item is DrawingGroup group)
            {
                var within = (group.Transform?.Value ?? Matrix.Identity) * transform;
                foreach (var child in group.Children)
                    Walk(child, within);
            }
            else if (item is GlyphRunDrawing { GlyphRun: { } glyph })
                bounds.Add(glyph.InkBounds.TransformToAABB(transform));
        }
        Walk(drawing, Matrix.Identity);
        return bounds;
    });

    private FormattedText CachedText(string text, Typeface typeface, double size, IBrush? brush, double maxWidth, int maxLines = 1)
    {
        var key = (text, typeface, size, brush, maxWidth, maxLines, CultureInfo.CurrentUICulture.Name);
        if (_textLayouts.TryGetValue(key, out var layout)) return layout;
        if (_textLayouts.Count >= 512) _textLayouts.Clear();
        return _textLayouts[key] = MakeText(text, typeface, size, brush, maxWidth, maxLines);
    }

    internal static FormattedText MakeText(string text, Typeface typeface, double size, IBrush? brush, double maxWidth, int maxLines = 1) =>
        new(text, CultureInfo.CurrentUICulture, TextDirection, typeface, size, brush)
        {
            MaxTextWidth = Math.Max(1, maxWidth),
            MaxLineCount = maxLines,
            Trimming = maxLines == int.MaxValue ? TextTrimming.None : TextTrimming.CharacterEllipsis,
            TextAlignment = TextAlignment.Center,
        };

    private static FlowDirection TextDirection => CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft
        ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    internal static IBrush? WithOpacity(IBrush? brush, double opacity) => brush switch
    {
        ISolidColorBrush solid => new SolidColorBrush(solid.Color, solid.Opacity * opacity),
        _ => brush,
    };

    private static double Distance(Point a, Point b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    /// <summary>The translucent slice where a dragged preset would land, with its name.</summary>
    private void DrawPreview(DrawingContext context, Point center, double r1, double r2, Typeface bold, Typeface regular)
    {
        var mid = _previewMid.Value;
        var span = _previewSpan.Value;
        var wedge = CreateWedge(center, r1, r2, mid, span);
        var outline = new Pen(WithOpacity(AccentBrush, 0.9), 1.5, new DashStyle([4, 3], 0));
        context.DrawGeometry(WithOpacity(AccentBrush, 0.22), outline, wedge);
        if (_previewLabel is null || span < 0.25)
            return;
        using (context.PushOpacity(Math.Clamp((span - 0.25) / 0.3, 0, 1) * 0.9))
        {
            // One slice of its own: laid out each frame as it grows in, never cached.
            var layout = LabelLayout(bold, regular);
            var label = layout.PlanRing([new SliceLabelInput(_previewLabel, null, null, LabelShow.TextOnly,
                new SliceShape(center, r1, r2, mid, span, GapPixels, _previewGroup ? ChevronIn : 0, _previewGroup ? ChevronReach : 0))],
                LabelScale, DonutScale,
                false)[0];
            DrawSliceLabel(context, label, enabled: true, hot: false);
            if (_previewGroup)
                DrawGroupMark(context, new DonutItem { Id = "", Label = _previewLabel, Children = [] }, center, r2, mid, hot: false);
        }
    }

    /// <summary>
    /// How round the slices' corners are: half the theme's softness (0 to 28), so the largest setting still leaves the
    /// slices clearly apart. <see cref="DonutGeometry.Wedge"/> shrinks it for slices too thin for it.
    /// </summary>
    internal double SliceCornerRadius => Math.Clamp(CornerRadius.TopLeft, 0, 28) * 0.5;

    private StreamGeometry CreateWedge(Point c, double r1, double r2, int index, int count) =>
        count == 1 ? CreateRing(c, r1, r2) : CreateWedge(c, r1, r2, DonutGeometry.MidAngle(index, count), DonutGeometry.Span(count));

    /// <summary>A rounded slice of <paramref name="span"/> radians centred on <paramref name="mid"/> (a ring when it is all of it).</summary>
    private StreamGeometry CreateWedge(Point c, double r1, double r2, double mid, double span) =>
        CreateWedge(c, r1, r2, mid, span, SliceCornerRadius);

    // Slices are drawn every frame while the donut animates, but their shapes only change with the size, the layout
    // or the softness: the shapes are kept and reused. Animations move them with transforms; only the edit mode's
    // sliding slices make new ones, and the cache starts over when it fills up.
    private readonly Dictionary<(Point C, double R1, double R2, double Mid, double Span, double Corner), StreamGeometry> _wedges = new();
    private const int MaxCachedWedges = 256;

    private StreamGeometry CreateWedge(Point c, double r1, double r2, double mid, double span, double cornerRadius)
    {
        var key = (c, r1, r2, mid, span, cornerRadius);
        if (_wedges.TryGetValue(key, out var cached))
            return cached;
        if (_wedges.Count >= MaxCachedWedges)
            _wedges.Clear();
        return _wedges[key] = BuildWedge(c, r1, r2, mid, span, cornerRadius);
    }

    /// <summary>A slice with a constant-width gap to its neighbours and corners rounded by <paramref name="cornerRadius"/>.</summary>
    private static StreamGeometry BuildWedge(Point c, double r1, double r2, double mid, double span, double cornerRadius)
    {
        if (span >= 2 * Math.PI - 0.001)
            return CreateRing(c, r1, r2);

        var outline = DonutGeometry.Wedge(c, r1, r2, mid, span, GapPixels, cornerRadius);
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        ctx.BeginFigure(outline.Start, true);
        foreach (var step in outline.Steps)
        {
            if (step.IsArc)
                ctx.ArcTo(step.To, new Size(step.ArcRadius, step.ArcRadius), 0, step.IsLargeArc,
                    step.Clockwise ? SweepDirection.Clockwise : SweepDirection.CounterClockwise);
            else
                ctx.LineTo(step.To);
        }
        ctx.EndFigure(true);
        return geometry;
    }

    /// <summary>Full ring (used for a single slice and for the empty donut).</summary>
    private static StreamGeometry CreateRing(Point c, double r1, double r2)
    {
        var geometry = new StreamGeometry();
        using var ctx = geometry.Open();
        ctx.SetFillRule(FillRule.EvenOdd);
        foreach (var r in new[] { r2, r1 })
        {
            ctx.BeginFigure(new Point(c.X, c.Y - r), true);
            ctx.ArcTo(new Point(c.X, c.Y + r), new Size(r, r), 0, false, SweepDirection.Clockwise);
            ctx.ArcTo(new Point(c.X, c.Y - r), new Size(r, r), 0, false, SweepDirection.Clockwise);
            ctx.EndFigure(true);
        }
        return geometry;
    }
}
