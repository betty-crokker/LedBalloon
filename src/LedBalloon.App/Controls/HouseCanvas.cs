using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LedBalloon.Core;
using LedBalloon.Core.Effects;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;

namespace LedBalloon.App.Controls;

/// <summary>
/// Draws the house photo with each segment lit the way that kind of fixture actually lights it.
/// <para>
/// The point is to close the loop between picking a color and knowing what it will look like from
/// the street, which means the fixture matters as much as the position. A bare strip facing the road
/// is a row of colored pixels. The same LEDs under an eave aimed down the wall are barely visible
/// themselves; what you see is the overlapping scallops they throw. Drawing both as dots on a line
/// would make the preview confidently wrong.
/// </para>
/// <para>
/// Geometry is stored normalized, so the drawing survives swapping the photo for a better one, and
/// LED positions are interpolated from the segment's current length at render time — correct a run
/// from 100 to 105 and the lights re-space themselves.
/// </para>
/// </summary>
public sealed class HouseCanvas : Control
{
    /// <summary>Cap on fixtures drawn per segment, so a 300-LED run still pans smoothly.</summary>
    private const int MaxFixturesPerSegment = 160;

    public static readonly StyledProperty<Bitmap?> PhotoProperty =
        AvaloniaProperty.Register<HouseCanvas, Bitmap?>(nameof(Photo));

    public static readonly StyledProperty<LedBalloonProject?> ProjectProperty =
        AvaloniaProperty.Register<HouseCanvas, LedBalloonProject?>(nameof(Project));

    public static readonly StyledProperty<Segment?> SelectedSegmentProperty =
        AvaloniaProperty.Register<HouseCanvas, Segment?>(nameof(SelectedSegment));

    /// <summary>
    /// Live state per controller, keyed by MAC.
    /// <para>
    /// Per controller rather than one state, because a house can span several and a run must be
    /// colored from the box that actually drives it.
    /// </para>
    /// </summary>
    public static readonly StyledProperty<IReadOnlyDictionary<string, WledState>?> ControllerStatesProperty =
        AvaloniaProperty.Register<HouseCanvas, IReadOnlyDictionary<string, WledState>?>(nameof(ControllerStates));

    public static readonly StyledProperty<bool> IsDrawingProperty =
        AvaloniaProperty.Register<HouseCanvas, bool>(nameof(IsDrawing));

    /// <summary>
    /// Palette gradients, read from the controller.
    /// <para>
    /// Without them a run using a palette draws in its primary color alone, which for a red,
    /// white and blue preset means solid red.
    /// </para>
    /// </summary>
    public static readonly StyledProperty<IReadOnlyDictionary<string, IReadOnlyDictionary<int, WledPalette>>?> PalettesProperty =
        AvaloniaProperty.Register<HouseCanvas, IReadOnlyDictionary<string, IReadOnlyDictionary<int, WledPalette>>?>(
            nameof(Palettes));

    /// <summary>
    /// Each controller's effect list, as it reports it. Effects are matched by name, never by the
    /// number a preset stores, because the numbers have shifted between WLED versions.
    /// </summary>
    public static readonly StyledProperty<IReadOnlyDictionary<string, IReadOnlyList<string>>?> EffectNamesProperty =
        AvaloniaProperty.Register<HouseCanvas, IReadOnlyDictionary<string, IReadOnlyList<string>>?>(
            nameof(EffectNames));

    /// <summary>
    /// Each controller's frame time in milliseconds, from its configured frame rate. Anything that
    /// trails or fades does so per frame, so this decides how long a trail looks.
    /// </summary>
    public static readonly StyledProperty<IReadOnlyDictionary<string, ControllerTiming>?> FrameTimesProperty =
        AvaloniaProperty.Register<HouseCanvas, IReadOnlyDictionary<string, ControllerTiming>?>(nameof(FrameTimes));

    /// <summary>
    /// Bumped by the view model when segments are added or removed. Property changes on a segment
    /// are watched directly, but the list itself is a plain list, so structural edits need a nudge.
    /// </summary>
    /// <summary>
    /// Whether the selected run's traced points can be picked up and moved.
    /// </summary>
    /// <remarks>
    /// Setup only. On the colour screen a click on the photo picks a run, and a handle that moved
    /// the house under a finger aimed at selecting something would be the worst kind of surprise.
    /// </remarks>
    public static readonly StyledProperty<bool> CanMovePointsProperty =
        AvaloniaProperty.Register<HouseCanvas, bool>(nameof(CanMovePoints));

    /// <summary>
    /// Whether the line being drawn is growing from its first point rather than its last.
    /// </summary>
    /// <remarks>
    /// Only the line from the last point to the pointer depends on it, but that line is the whole
    /// of the feedback while drawing: anchored at the wrong end it reaches across the house from a
    /// corner nobody is working on, which says the app has misunderstood the click that chose the
    /// end - and it had not.
    /// </remarks>
    public static readonly StyledProperty<bool> DrawingFromStartProperty =
        AvaloniaProperty.Register<HouseCanvas, bool>(nameof(DrawingFromStart));

    public static readonly StyledProperty<int> LayoutRevisionProperty =
        AvaloniaProperty.Register<HouseCanvas, int>(nameof(LayoutRevision));

    private readonly List<Segment> _watched = [];

    /// <summary>Where the pointer is, so a run being drawn can follow it.</summary>
    private Point? _cursor;

    /// <summary>Which traced point is being dragged, or -1 for none.</summary>
    private int _dragging = -1;

    /// <summary>Which one the pointer is over, so it can say it is grabbable before it is grabbed.</summary>
    private int _hovered = -1;

    static HouseCanvas()
    {
        AffectsRender<HouseCanvas>(
            PhotoProperty, ProjectProperty, SelectedSegmentProperty, ControllerStatesProperty,
            IsDrawingProperty, LayoutRevisionProperty, PalettesProperty,
            EffectNamesProperty, FrameTimesProperty);
    }

    public Bitmap? Photo
    {
        get => GetValue(PhotoProperty);
        set => SetValue(PhotoProperty, value);
    }

    public LedBalloonProject? Project
    {
        get => GetValue(ProjectProperty);
        set => SetValue(ProjectProperty, value);
    }

    public Segment? SelectedSegment
    {
        get => GetValue(SelectedSegmentProperty);
        set => SetValue(SelectedSegmentProperty, value);
    }

    /// <summary>Live state per controller, used to color each segment as it currently appears.</summary>
    public IReadOnlyDictionary<string, WledState>? ControllerStates
    {
        get => GetValue(ControllerStatesProperty);
        set => SetValue(ControllerStatesProperty, value);
    }

    public bool IsDrawing
    {
        get => GetValue(IsDrawingProperty);
        set => SetValue(IsDrawingProperty, value);
    }

    public IReadOnlyDictionary<string, IReadOnlyDictionary<int, WledPalette>>? Palettes
    {
        get => GetValue(PalettesProperty);
        set => SetValue(PalettesProperty, value);
    }

    public IReadOnlyDictionary<string, IReadOnlyList<string>>? EffectNames
    {
        get => GetValue(EffectNamesProperty);
        set => SetValue(EffectNamesProperty, value);
    }

    public IReadOnlyDictionary<string, ControllerTiming>? FrameTimes
    {
        get => GetValue(FrameTimesProperty);
        set => SetValue(FrameTimesProperty, value);
    }

    public int LayoutRevision
    {
        get => GetValue(LayoutRevisionProperty);
        set => SetValue(LayoutRevisionProperty, value);
    }

    /// <summary>Raised with normalized (0-1) coordinates when the user clicks while drawing.</summary>
    public bool CanMovePoints
    {
        get => GetValue(CanMovePointsProperty);
        set => SetValue(CanMovePointsProperty, value);
    }

    public bool DrawingFromStart
    {
        get => GetValue(DrawingFromStartProperty);
        set => SetValue(DrawingFromStartProperty, value);
    }

    public event EventHandler<LayoutPoint>? PointAdded;

    /// <summary>
    /// Raised when a run is clicked on the photo.
    /// <para>
    /// Once the house is described, the runs are things on a building rather than rows in a list.
    /// Picking the porch by clicking the porch is the whole point of having a photo.
    /// </para>
    /// </summary>
    public event EventHandler<Segment>? SegmentPicked;

    /// <summary>One of the selected run's points was right-clicked, to take it off the line.</summary>
    /// <remarks>
    /// Right-click rather than a mode to go into: taking back a wrong turn is the thing you want
    /// immediately after making one, and a trip to a button to enable deleting is a trip away from
    /// the point you are looking at.
    /// </remarks>
    public event EventHandler<int>? PointRemoved;

    /// <summary>One of the selected run's points was dragged to a new place on the photo.</summary>
    /// <remarks>
    /// Raised continuously while dragging rather than once at the end, so the run follows the
    /// finger. The house is redrawn from it, which is the whole point: fitting a traced line to a
    /// new photo is a matter of looking at the two together.
    /// </remarks>
    public event EventHandler<PointMove>? PointMoved;

    /// <summary>How near a click has to land, in pixels, to count as picking a run.</summary>
    private const double PickRadius = 26;

    /// <summary>How big a handle is drawn, and how near a click has to be to take hold of one.</summary>
    private const double HandleRadius = 5;

    private const double HandleGrabRadius = 12;

    /// <summary>
    /// Drives the palette scroll, so an effect is something you can see rather than a word.
    /// <para>
    /// Naming an effect tells you nothing: "Chunchun" is not a description, and a still photo of a
    /// moving run is a photo of the wrong thing. Nearly every WLED effect slides its palette along
    /// the strip, so that is what is drawn - at the pace the segment's speed asks for. It is a
    /// family resemblance to 180 effects rather than any one of them, which the panel says.
    /// </para>
    /// </summary>
    private readonly DispatcherTimer _clock;

    private readonly Stopwatch _since = Stopwatch.StartNew();

    /// <summary>
    /// A running copy of each drawn effect, one per run, kept between frames.
    /// <para>
    /// Kept rather than rebuilt because that is the entire point: an effect that trails is a
    /// function of the frames before it, so throwing the buffer away each repaint would throw away
    /// the trail. The signature is everything the effect reads, so changing a color or a speed
    /// starts a fresh one rather than quietly carrying on with the old settings.
    /// </para>
    /// </summary>
    private readonly Dictionary<string, (string Signature, EffectSimulation Simulation)> _running = [];

    private TimeSpan _lastTick;

    /// <summary>True when some run is on a palette-driven effect, so there is motion to redraw for.</summary>
    private bool _animating;

    public HouseCanvas() =>
        _clock = new DispatcherTimer(
            TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, OnTick);

    private void OnTick(object? sender, EventArgs e)
    {
        TimeSpan elapsed = _since.Elapsed;
        double delta = (elapsed - _lastTick).TotalMilliseconds;
        _lastTick = elapsed;

        // Every drawn effect steps forward by the wall-clock time that passed, in whole frames of
        // its own controller's frame time.
        foreach ((_, EffectSimulation simulation) in _running.Values)
        {
            simulation.Advance(delta);
        }

        if (_animating || _running.Count > 0)
        {
            InvalidateVisual();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _clock.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _clock.Stop();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ProjectProperty || change.Property == LayoutRevisionProperty)
        {
            WatchSegments();

            // The runs themselves changed, so anything running against the old ones is stale.
            _running.Clear();
        }

        if (change.Property == ControllerStatesProperty)
        {
            // Worked out once per report rather than once per frame: a still house should cost
            // nothing, and most of the year the house is still.
            _animating = AnythingMoves();
        }
    }

    /// <summary>
    /// Whether anything on the house is moving, and so whether the clock needs to keep redrawing.
    /// <para>
    /// A segment moves if its effect is one we can draw outright, or - for the ones we only
    /// approximate by sliding a gradient along the run - if it has a gradient to slide. Requiring a
    /// palette of everything was wrong: palette 0 is "Default", meaning the segment's own colors,
    /// which is both a real choice and the common one, and it left effects like Colortwinkles
    /// frozen on the photo while the house itself was twinkling away.
    /// </para>
    /// </summary>
    private bool AnythingMoves() =>
        ControllerStates is { } states &&
        states.Any(controller =>
            controller.Value.On != false &&
            controller.Value.Segments is { } segments &&
            segments.Any(segment =>
                segment.On != false &&
                segment.Effect is > 0 &&
                (segment.Palette is > 0 || CanDraw(segment, controller.Key))));

    /// <summary>True when the engine has this effect, so it animates on its own.</summary>
    private bool CanDraw(WledSegment segment, string controllerKey) =>
        EffectLibrary.Find(segment.Effect, EffectNames?.GetValueOrDefault(controllerKey)) is not null;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        Rect image = ImageRect();
        if (image.Width <= 0 || image.Height <= 0)
        {
            return;
        }

        Point position = e.GetPosition(this);

        if (!IsDrawing && CanMovePoints &&
            e.GetCurrentPoint(this).Properties.IsRightButtonPressed &&
            HandleUnder(image, position) is { } unwanted)
        {
            PointRemoved?.Invoke(this, unwanted);
            _hovered = -1;
            InvalidateVisual();
            return;
        }

        // A handle first, because it sits on top of the run it belongs to and a click meant for one
        // would otherwise land on the other.
        if (!IsDrawing && CanMovePoints && HandleUnder(image, position) is { } grabbed)
        {
            _dragging = grabbed;
            e.Pointer.Capture(this);
            InvalidateVisual();
            return;
        }

        if (!IsDrawing)
        {
            if (NearestSegment(image, position) is { } picked)
            {
                SegmentPicked?.Invoke(this, picked);
                InvalidateVisual();
            }

            return;
        }

        double x = (position.X - image.X) / image.Width;
        double y = (position.Y - image.Y) / image.Height;

        if (x is < 0 or > 1 || y is < 0 or > 1)
        {
            return;
        }

        PointAdded?.Invoke(this, new LayoutPoint(x, y));
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (_dragging >= 0)
        {
            Rect image = ImageRect();

            if (image.Width > 0 && image.Height > 0 && SelectedSegment is { } segment &&
                _dragging < segment.Path.Count)
            {
                Point at = e.GetPosition(this);

                // Clamped to the photo. A point dragged off the edge would still be stored, and the
                // run would then reach somewhere nobody can see or get hold of again.
                PointMoved?.Invoke(this, new PointMove(
                    _dragging,
                    new LayoutPoint(
                        Math.Clamp((at.X - image.X) / image.Width, 0, 1),
                        Math.Clamp((at.Y - image.Y) / image.Height, 0, 1))));
            }

            InvalidateVisual();
            return;
        }

        if (CanMovePoints && !IsDrawing)
        {
            int over = HandleUnder(ImageRect(), e.GetPosition(this)) ?? -1;

            if (over != _hovered)
            {
                _hovered = over;
                Cursor = over >= 0 ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
                InvalidateVisual();
            }
        }

        if (!IsDrawing)
        {
            return;
        }

        _cursor = e.GetPosition(this);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (_dragging >= 0)
        {
            _dragging = -1;
            e.Pointer.Capture(null);
            InvalidateVisual();
        }
    }

    /// <summary>Which of the selected run's points is under this spot, if any.</summary>
    private int? HandleUnder(Rect image, Point position)
    {
        if (SelectedSegment is not { } segment || segment.Path.Count == 0 ||
            image.Width <= 0 || image.Height <= 0)
        {
            return null;
        }

        // Nearest rather than first, so overlapping handles at a tight corner give you the one you
        // aimed at.
        int best = -1;
        double bestDistance = HandleGrabRadius;

        for (int index = 0; index < segment.Path.Count; index++)
        {
            Point at = ToControl(image, segment.Path[index]);
            double distance = Math.Sqrt(
                ((at.X - position.X) * (at.X - position.X)) +
                ((at.Y - position.Y) * (at.Y - position.Y)));

            if (distance <= bestDistance)
            {
                best = index;
                bestDistance = distance;
            }
        }

        return best >= 0 ? best : null;
    }

    /// <summary>
    /// The handles themselves: one per traced point on the selected run.
    /// </summary>
    /// <remarks>
    /// Drawn last so they sit above the lit run, and in plain white on a dark ring so they read
    /// against a daylit roof and a night sky alike - the photo underneath is whatever the house
    /// looked like the day it was taken.
    /// </remarks>
    private void DrawHandles(DrawingContext context, Rect image, Segment segment)
    {
        var ring = new Pen(new SolidColorBrush(Color.FromArgb(220, 20, 24, 30)), 1.5);
        var fill = new SolidColorBrush(Color.FromArgb(245, 255, 255, 255));
        var live = new SolidColorBrush(Color.FromArgb(255, 90, 190, 255));

        for (int index = 0; index < segment.Path.Count; index++)
        {
            Point at = ToControl(image, segment.Path[index]);
            bool busy = index == _dragging || index == _hovered;

            context.DrawEllipse(
                busy ? live : fill, ring, at,
                busy ? HandleRadius + 2 : HandleRadius,
                busy ? HandleRadius + 2 : HandleRadius);
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);

        if (_cursor is not null)
        {
            _cursor = null;
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        Rect bounds = new(Bounds.Size);
        context.FillRectangle(new SolidColorBrush(Color.FromRgb(16, 18, 22)), bounds);

        Rect image = ImageRect();

        if (Photo is { } photo)
        {
            context.DrawImage(photo, new Rect(photo.Size), image);
        }
        else
        {
            DrawPlaceholder(context, bounds);
        }

        if (Project is not { } project)
        {
            return;
        }

        // Aimed fixtures wash the wall, so they go down first and the emitters sit on top.
        foreach (Segment segment in project.Segments.Where(s => s.HasGeometry && s.Fixture.IsAimed))
        {
            DrawAimedWash(context, image, project, segment);
        }

        foreach (Segment segment in project.Segments.Where(s => s.HasGeometry))
        {
            DrawEmitters(context, image, project, segment);
        }

        if (IsDrawing && SelectedSegment is { } drawing)
        {
            DrawInProgress(context, image, drawing);
        }
        else if (CanMovePoints && SelectedSegment is { Path.Count: > 0 } movable)
        {
            DrawHandles(context, image, movable);
        }
    }

    /// <summary>
    /// Shows the run being traced: the points placed so far, and a line from the last one to the
    /// pointer.
    /// <para>
    /// Without it you are clicking into nothing and only find out where the run went after you
    /// finish, which makes tracing a roofline guesswork.
    /// </para>
    /// </summary>
    private void DrawInProgress(DrawingContext context, Rect image, Segment segment)
    {
        var placed = new Pen(new SolidColorBrush(Color.FromArgb(235, 90, 190, 255)), 2.5)
        {
            LineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };

        for (int i = 0; i < segment.Path.Count - 1; i++)
        {
            if (segment.IsBreak(i))
            {
                continue;
            }

            context.DrawLine(placed, ToControl(image, segment.Path[i]), ToControl(image, segment.Path[i + 1]));
        }

        var handle = new SolidColorBrush(Color.FromArgb(255, 90, 190, 255));
        var outline = new Pen(new SolidColorBrush(Color.FromArgb(220, 10, 12, 16)), 1.5);

        foreach (LayoutPoint point in segment.Path)
        {
            context.DrawEllipse(handle, outline, ToControl(image, point), 4.5, 4.5);
        }

        if (segment.Path.Count == 0 || _cursor is not { } cursor)
        {
            return;
        }

        // Dashed, so the piece that is not committed yet is obviously different from the rest.
        var rubber = new Pen(new SolidColorBrush(Color.FromArgb(190, 90, 190, 255)), 2)
        {
            DashStyle = new DashStyle([4, 3], 0),
            LineCap = PenLineCap.Round,
        };

        Point from = ToControl(image, DrawingFromStart ? segment.Path[0] : segment.Path[^1]);
        context.DrawLine(rubber, from, cursor);

        DrawLengthHint(context, from, cursor, segment);
    }

    /// <summary>Reports how far the run has been traced, beside the pointer.</summary>
    private static void DrawLengthHint(DrawingContext context, Point from, Point to, Segment segment)
    {
        var text = new FormattedText(
            $"{segment.Path.Count} point(s) · {segment.Count} LEDs",
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            11,
            new SolidColorBrush(Colors.White));

        var origin = new Point(to.X + 12, to.Y + 10);

        context.FillRectangle(
            new SolidColorBrush(Color.FromArgb(185, 0, 0, 0)),
            new Rect(origin.X - 4, origin.Y - 2, text.Width + 8, text.Height + 4),
            3);

        context.DrawText(text, origin);
    }

    /// <summary>
    /// Draws the light an aimed fixture throws onto the wall: one cone per fixture, overlapping.
    /// The scalloped edge people recognize is what the overlap produces, not something drawn.
    /// </summary>
    private void DrawAimedWash(DrawingContext context, Rect image, LedBalloonProject project, Segment segment)
    {
        RunAppearance appearance = ResolveAppearance(project, segment);

        // An unlit fixture throws nothing. Washing the wall in dark gray only muddies the photo.
        if (!appearance.IsLit)
        {
            return;
        }

        Fixture fixture = segment.Fixture;
        double throwPx = fixture.ThrowLength * image.Height;
        double halfAngle = fixture.BeamAngleDegrees * Math.PI / 360;

        // Softer beams read as dimmer per-cone because they spread the same light wider.
        byte alpha = (byte)Math.Clamp(110 - (fixture.Diffusion * 45), 30, 130);

        // A real beam has no edge, so a diffused one is drawn as a few nested cones: a narrow
        // bright core inside a wider faint spill. One hard-edged triangle reads as a diagram.
        double spread = fixture.Diffusion;
        (double Angle, double Alpha)[] layers = spread <= 0.02
            ? [(1.0, 1.0)]
            : [(1.0 + (0.55 * spread), 0.40), (1.0, 0.70), (1.0 - (0.40 * spread), 0.55)];

        foreach (int index in FixtureIndices(segment))
        {
            double t = PositionFraction(segment, index);
            Point apex = ToControl(image, segment.PositionOf(index));
            LayoutPoint aim = fixture.AimFrom(DirectionInPixels(image, segment, t));

            RgbColor color = appearance.ColorAt(t, FixtureSpan(segment));

            foreach ((double angleScale, double alphaScale) in layers)
            {
                DrawCone(
                    context,
                    apex,
                    aim,
                    throwPx,
                    halfAngle * angleScale,
                    color,
                    (byte)Math.Clamp(alpha * alphaScale, 1, 255));
            }
        }
    }

    private static void DrawCone(
        DrawingContext context,
        Point apex,
        LayoutPoint aim,
        double length,
        double halfAngle,
        RgbColor color,
        byte alpha)
    {
        Point Rotate(double angle) => new(
            (aim.X * Math.Cos(angle)) - (aim.Y * Math.Sin(angle)),
            (aim.X * Math.Sin(angle)) + (aim.Y * Math.Cos(angle)));

        Point left = Rotate(-halfAngle);
        Point right = Rotate(halfAngle);

        var cone = new StreamGeometry();
        using (StreamGeometryContext geometry = cone.Open())
        {
            geometry.BeginFigure(apex, isFilled: true);
            geometry.LineTo(new Point(apex.X + (left.X * length), apex.Y + (left.Y * length)));
            geometry.LineTo(new Point(apex.X + (right.X * length), apex.Y + (right.Y * length)));
            geometry.EndFigure(isClosed: true);
        }

        // Bright at the fixture, falling away down the throw, which is how a wall wash actually
        // falls off and what makes overlapping cones read as scallops.
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(apex, RelativeUnit.Absolute),
            EndPoint = new RelativePoint(
                new Point(apex.X + (aim.X * length), apex.Y + (aim.Y * length)),
                RelativeUnit.Absolute),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(alpha, color.R, color.G, color.B), 0),
                new GradientStop(Color.FromArgb((byte)(alpha * 0.45), color.R, color.G, color.B), 0.45),
                new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1),
            },
        };

        context.DrawGeometry(brush, null, cone);
    }

    /// <summary>Draws the fixtures themselves, which is all you see of some kinds and all of others.</summary>
    private void DrawEmitters(DrawingContext context, Rect image, LedBalloonProject project, Segment segment)
    {
        RunAppearance appearance = ResolveAppearance(project, segment);
        bool isSelected = ReferenceEquals(segment, SelectedSegment);

        // Not under a lit downlight. The dashed line says "the strip runs along here", which is
        // true of a strip and not of a row of lamps: what you see of those is the lamps and what
        // they throw. Drawn anyway it sat across the porch in a colour that never changed, looking
        // like a run that had failed to light.
        if (!(appearance.IsLit && segment.Fixture.IsAimed))
        {
            DrawRunOutline(context, image, segment, isSelected, appearance.IsLit);
        }

        if (segment.Count <= 0 || !appearance.IsLit)
        {
            DrawLabel(context, ToControl(image, segment.PointAlongPath(0.5)), segment, isSelected);

            if (isSelected)
            {
                DrawRunEnds(context, image, segment);
            }

            return;
        }

        switch (segment.Fixture.Style)
        {
            case FixtureStyle.DiffusedStrip:
                DrawDiffusedRun(context, image, segment, appearance);
                break;

            case FixtureStyle.Downlight:
            case FixtureStyle.Uplight:
                // The lens is a small bright point; the wall does the talking.
                DrawPoints(context, image, segment, appearance, coreRadius: 1.6, haloRadius: 3.5, haloAlpha: 60);
                break;

            default:
                DrawPoints(context, image, segment, appearance, coreRadius: 2.0, haloRadius: 5.5, haloAlpha: 70);
                break;
        }

        DrawLabel(context, ToControl(image, segment.PointAlongPath(0.5)), segment, isSelected);

        if (isSelected)
        {
            DrawRunEnds(context, image, segment);
        }
    }

    /// <summary>
    /// Marks which end of the run LED 1 is at.
    /// <para>
    /// A line drawn on a photo says where a run is but not which way round it goes, and getting that
    /// wrong runs every effect backwards. The marker follows <see cref="Segment.Reverse"/>, so
    /// flipping the direction visibly moves the "1" to the other end.
    /// </para>
    /// </summary>
    private static void DrawRunEnds(DrawingContext context, Rect image, Segment segment)
    {
        if (segment.Count <= 0)
        {
            return;
        }

        Point start = ToControl(image, segment.PositionOf(0));
        Point end = ToControl(image, segment.PositionOf(segment.Count - 1));

        // The first LED gets a filled ring; the last gets a hollow one.
        context.DrawEllipse(
            new SolidColorBrush(Color.FromArgb(230, 255, 255, 255)),
            new Pen(new SolidColorBrush(Color.FromArgb(220, 20, 22, 26)), 1.5),
            start,
            8,
            8);

        context.DrawEllipse(
            new SolidColorBrush(Color.FromArgb(70, 20, 22, 26)),
            new Pen(new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)), 1.5),
            end,
            6,
            6);

        DrawEndCaption(context, start, "1", Color.FromRgb(20, 22, 26));
        DrawEndCaption(context, end, segment.Count.ToString(CultureInfo.CurrentCulture), Colors.White);
    }

    private static void DrawEndCaption(DrawingContext context, Point at, string caption, Color color)
    {
        var text = new FormattedText(
            caption,
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            9,
            new SolidColorBrush(color));

        context.DrawText(text, new Point(at.X - (text.Width / 2), at.Y - (text.Height / 2)));
    }

    private void DrawPoints(
        DrawingContext context,
        Rect image,
        Segment segment,
        RunAppearance appearance,
        double coreRadius,
        double haloRadius,
        byte haloAlpha)
    {
        foreach (int index in FixtureIndices(segment))
        {
            Point at = ToControl(image, segment.PositionOf(index));

            // Sampled across the LEDs this fixture stands for, so a run on a palette shows the
            // palette and an effect that lights a scattered few still registers. The brightest of
            // them, not a blend: in a pattern the next LED is usually dark, and blended with it the
            // colors all but disappeared against the house.
            RgbColor color = appearance.BrightestAt(index, FixtureStep(segment)) ??
                appearance.ColorAt(PositionFraction(segment, index), FixtureSpan(segment));

            // Two passes: a soft halo, then the pixel itself. Reads like a light at night rather
            // than a dot on a diagram.
            context.DrawEllipse(
                new SolidColorBrush(Color.FromArgb(haloAlpha, color.R, color.G, color.B)),
                null, at, haloRadius, haloRadius);
            context.DrawEllipse(
                new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)),
                null, at, coreRadius, coreRadius);
        }
    }

    /// <summary>A continuous glowing line, for rope and diffused channel where no pixel is visible.</summary>
    private void DrawDiffusedRun(DrawingContext context, Rect image, Segment segment, RunAppearance appearance)
    {
        // Sampled finely rather than per-LED: the whole point of diffusion is that you cannot see
        // where one LED ends and the next begins.
        const int Samples = 96;
        var points = new Point[Samples + 1];
        for (int i = 0; i <= Samples; i++)
        {
            points[i] = ToControl(image, segment.PointAlongPath(i / (double)Samples));
        }

        IReadOnlyList<double> jumps = segment.BreakFractions();

        // The one piece whose two samples sit either side of a gap would otherwise draw a glowing
        // line straight across it, which is how two rails under a set of stairs came to look like
        // one rail going through the landing.
        bool Crosses(int piece)
        {
            if (jumps.Count == 0)
            {
                return false;
            }

            double from = piece / (double)Samples;
            double to = (piece + 1) / (double)Samples;

            foreach (double jump in jumps)
            {
                if (jump > from && jump < to)
                {
                    return true;
                }
            }

            return false;
        }

        // Each short piece takes its own color, so a palette gradient runs along the rope.
        for (int i = 0; i < Samples; i++)
        {
            if (Crosses(i))
            {
                continue;
            }

            RgbColor color = appearance.ColorAt(i / (double)Samples, 1d / Samples);
            var glow = new Pen(new SolidColorBrush(Color.FromArgb(55, color.R, color.G, color.B)), 11)
            {
                LineCap = PenLineCap.Round,
            };

            context.DrawLine(glow, points[i], points[i + 1]);
        }

        for (int i = 0; i < Samples; i++)
        {
            if (Crosses(i))
            {
                continue;
            }

            RgbColor color = appearance.ColorAt(i / (double)Samples, 1d / Samples);
            var body = new Pen(new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)), 3.5)
            {
                LineCap = PenLineCap.Round,
            };

            context.DrawLine(body, points[i], points[i + 1]);
        }
    }

    /// <summary>
    /// Traces where the run hangs, whether or not it is lit.
    /// <para>
    /// Drawn as a dark backing line with a light one on top, because a single thin stroke
    /// disappears into a bright sky or a dark eave depending on the photo. Switching the house off
    /// must not make it impossible to see where anything is.
    /// </para>
    /// </summary>
    private void DrawRunOutline(DrawingContext context, Rect image, Segment segment, bool isSelected, bool isLit)
    {
        double width = isSelected ? 2.8 : 2.2;

        // Solid black under a dashed white line: the black reads against pale siding and sky, the
        // white against shingles and shadow, and the gaps let each show through the other. A single
        // light stroke with a faint shadow looked fine in isolation and vanished completely along a
        // white fascia, which is exactly where a roofline run tends to be.
        var backing = new Pen(new SolidColorBrush(Color.FromArgb(230, 6, 8, 12)), width + 2.6)
        {
            LineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };

        var stroke = new Pen(new SolidColorBrush(Color.FromArgb(isSelected ? (byte)255 : (byte)235, 255, 255, 255)), width)
        {
            LineCap = PenLineCap.Flat,
            LineJoin = PenLineJoin.Round,
            DashStyle = new DashStyle([3, 2.6], 0),
        };

        for (int i = 0; i < segment.Path.Count - 1; i++)
        {
            // A gap is where the run is not, so nothing is drawn across it. Drawn anyway, the two
            // stretches under a set of stairs read as one line going through the landing.
            if (segment.IsBreak(i))
            {
                continue;
            }

            Point from = ToControl(image, segment.Path[i]);
            Point to = ToControl(image, segment.Path[i + 1]);

            context.DrawLine(backing, from, to);
            context.DrawLine(stroke, from, to);
        }
    }

    /// <summary>
    /// Which LEDs to draw: every <see cref="Fixture.VisibleEvery"/>th, thinned further if the run is
    /// long enough that drawing them all would cost more than it shows.
    /// </summary>
    private static IEnumerable<int> FixtureIndices(Segment segment)
    {
        int step = FixtureStep(segment);

        for (int i = 0; i < segment.Count; i += step)
        {
            yield return i;
        }
    }

    /// <summary>
    /// How many LEDs each drawn fixture stands for, which is more than one on a long run.
    /// </summary>
    private static int FixtureStep(Segment segment)
    {
        int step = Math.Max(1, segment.Fixture.VisibleEvery);
        int drawn = (segment.Count + step - 1) / step;

        if (drawn > MaxFixturesPerSegment)
        {
            step *= (int)Math.Ceiling(drawn / (double)MaxFixturesPerSegment);
        }

        return step;
    }

    /// <summary>
    /// The stretch of a run one drawn fixture covers, as a fraction of the whole.
    /// <para>
    /// Only interesting when a run is drawn with fewer fixtures than it has LEDs. Reading a single
    /// LED for each of them silently drops an effect that lights a scattered few - the dots land
    /// between the samples and the run looks dark.
    /// </para>
    /// </summary>
    private static double FixtureSpan(Segment segment) =>
        segment.Count < 1 ? 0 : FixtureStep(segment) / (double)segment.Count;

    private static double PositionFraction(Segment segment, int index) =>
        segment.Count <= 1 ? 0 : Math.Clamp(index / (double)(segment.Count - 1), 0, 1);

    /// <summary>
    /// The run's direction in control pixels.
    /// <para>
    /// Computed here rather than in normalized space on purpose: normalized coordinates scale X and
    /// Y independently, so a perpendicular taken there is not perpendicular on screen unless the
    /// photo happens to be square.
    /// </para>
    /// </summary>
    private static LayoutPoint DirectionInPixels(Rect image, Segment segment, double t)
    {
        const double Delta = 0.01;
        Point before = ToControl(image, segment.PointAlongPath(Math.Max(0, t - Delta)));
        Point after = ToControl(image, segment.PointAlongPath(Math.Min(1, t + Delta)));

        double dx = after.X - before.X;
        double dy = after.Y - before.Y;
        double length = Math.Sqrt((dx * dx) + (dy * dy));

        return length <= double.Epsilon
            ? new LayoutPoint(1, 0)
            : new LayoutPoint(dx / length, dy / length);
    }

    /// <summary>
    /// Finds the color this segment is currently showing, by looking up the WLED segment it drives
    /// in the controller's live state.
    /// </summary>
    /// <summary>
    /// What this run is currently showing, and whether it is showing anything at all.
    /// <para>
    /// Lit is reported rather than guessed from how bright the color looks. The placeholder used
    /// for a run whose controller has not reported yet is a mid gray, and inferring from its
    /// brightness classified it as lit — so an unlit run was drawn as a solid line covered in
    /// near-black dots, which is to say invisible.
    /// </para>
    /// </summary>
    /// <summary>How one run currently looks, including how its color varies along its length.</summary>
    private sealed record RunAppearance(
        bool IsLit,
        RgbColor Flat,
        WledSegment? Wled,
        double Scale,
        double Phase,
        IReadOnlyDictionary<int, WledPalette>? Palettes = null,
        EffectSimulation? Simulation = null)
    {
        /// <summary>
        /// The brightest of the LEDs one drawn light stands for, from <paramref name="first"/> on, or
        /// null for an effect that is only being approximated.
        /// </summary>
        public RgbColor? BrightestAt(int first, int count)
        {
            if (Simulation is not { } running)
            {
                return null;
            }

            RgbColor best = RgbColor.Black;

            for (int i = first; i < Math.Min(first + count, running.Segment.Pixels.Length); i++)
            {
                RgbColor pixel = running.Segment.AsWired(i);

                if (pixel.R + pixel.G + pixel.B > best.R + best.G + best.B)
                {
                    best = pixel;
                }
            }

            return Gamma.OnScreen(new RgbColor((byte)(best.R * Scale), (byte)(best.G * Scale), (byte)(best.B * Scale)));
        }

        /// <summary>
        /// The color a fraction along the run, optionally averaged over the stretch of it that one
        /// sample covers.
        /// </summary>
        /// <param name="span">
        /// How much of the run this sample stands for, as a fraction. Zero reads a single LED,
        /// which is right when every LED is being drawn. Drawing a diffused run takes fewer
        /// samples than there are LEDs, and reading one LED out of every three would lose an
        /// effect that lights a few at a time - a flock of single dots would mostly land between
        /// the samples and vanish. Averaging is also what the diffuser itself does.
        /// </param>
        public RgbColor ColorAt(double t, double span = 0)
        {
            // An effect we can actually run has already decided what every LED is showing, so
            // there is nothing to approximate: read the pixels.
            if (Simulation is { } running)
            {
                RgbColor[] pixels = running.Segment.Pixels;
                int last = pixels.Length - 1;

                int from = Math.Clamp((int)((t - (span / 2)) * last), 0, last);
                int to = Math.Clamp((int)Math.Ceiling((t + (span / 2)) * last), from, last);

                int r = 0, g = 0, b = 0;
                for (int i = from; i <= to; i++)
                {
                    // Read the way the run is wired, so a reversed segment is drawn the way
                    // round the house shows it rather than mirrored.
                    RgbColor pixel = running.Segment.AsWired(i);
                
                    r += pixel.R;
                    g += pixel.G;
                    b += pixel.B;
                }

                int count = to - from + 1;

                return Gamma.OnScreen(new RgbColor(
                    (byte)(r / count * Scale),
                    (byte)(g / count * Scale),
                    (byte)(b / count * Scale)));
            }

            if (Wled?.Palette is not { } index || index == 0 ||
                Palettes is null || !Palettes.TryGetValue(index, out WledPalette? palette))
            {
                return Flat;
            }

            // Where along the palette this LED is reading right now. Wrapped rather than clamped,
            // so the gradient runs off one end of the run and back on at the other.
            double along = t + Phase;
            along -= Math.Floor(along);

            RgbColor color = palette.ColorAt(
                along,
                Wled.Colors is { Length: > 0 } ? Wled.PrimaryColor : RgbColor.White,
                Wled.Colors is { Length: > 1 } ? Wled.SecondaryColor : RgbColor.Black,
                Wled.Colors is { Length: > 2 } ? RgbColor.FromWledArray(Wled.Colors[2]) : RgbColor.Black);

            return new RgbColor(
                (byte)(color.R * Scale),
                (byte)(color.G * Scale),
                (byte)(color.B * Scale));
        }
    }

    private RunAppearance ResolveAppearance(LedBalloonProject project, Segment segment)
    {
        if (ControllerStates is not { } states ||
            segment.ControllerKey is not { } key ||
            !states.TryGetValue(key, out WledState? state) ||
            state.Segments is not { } segments)
        {
            // Nothing known about it yet: show where it is, do not pretend to know its color.
            return new RunAppearance(false, new RgbColor(120, 120, 130), null, 1, 0);
        }

        int segmentId = project.WledSegmentIdFor(segment);
        WledSegment? wled = segments.FirstOrDefault(s => s.Id == segmentId);

        if (wled is null || wled.On == false || state.On == false)
        {
            return new RunAppearance(false, new RgbColor(40, 42, 48), null, 1, 0);
        }

        // A run several segments draw is reported as several segments, and drawn as one run.
        wled = SceneResolver.WithLayers(project, segment, wled, segments);

        RgbColor color = wled.Colors is { Length: > 0 } ? wled.PrimaryColor : RgbColor.White;

        // Fold master and segment brightness into the preview so a dimmed strip looks dimmed.
        double scale = (state.Brightness ?? 255) / 255d * ((wled.Brightness ?? 255) / 255d);
        var scaled = new RgbColor(
            (byte)(color.R * scale),
            (byte)(color.G * scale),
            (byte)(color.B * scale));

        // A run on a palette is lit even when its primary color happens to be dark.
        bool hasPalette = wled.Palette is > 0;
        bool isLit = hasPalette || wled.Layers is not null || wled.Individual is { Length: > 0 }
            ? scale > 0.05
            : scaled.R + scaled.G + scaled.B > 12;

        EffectSimulation? running = SimulationFor(segment, wled, key);

        // A drawn effect decides for itself whether a pixel is lit, and the flock in Chunchun
        // leaves most of the run dark at any instant. Trust the brightness, not the pixels.
        return new RunAppearance(
            isLit, scaled, wled, scale, PhaseFor(wled),
            PalettesOn(segment.ControllerKey), running);
    }

    /// <summary>
    /// The running copy of this run's effect, started if this is the first sight of it and
    /// restarted if anything it reads has changed. Null when the effect is not one we can draw.
    /// </summary>
    private EffectSimulation? SimulationFor(Segment segment, WledSegment wled, string controllerKey)
    {
        if (segment.Id is not { Length: > 0 } id || segment.Count < 1)
        {
            return null;
        }

        bool corrects = FrameTimes?.GetValueOrDefault(controllerKey) is not { IntervalMilliseconds: > 0, CorrectsColors: false };
        string signature = $"{EffectLibrary.SignatureOf(wled, segment.Count)}#{corrects}";

        if (_running.TryGetValue(id, out (string Signature, EffectSimulation Simulation) existing))
        {
            if (existing.Signature == signature)
            {
                return existing.Simulation;
            }

            _running.Remove(id);
        }

        WledPalette? palette = wled.Palette is { } paletteId
            ? PalettesOn(controllerKey)?.GetValueOrDefault(paletteId)
            : null;

        ControllerTiming timing = FrameTimes?.GetValueOrDefault(controllerKey)
            is { IntervalMilliseconds: > 0 } known
            ? known
            : new ControllerTiming(
                EffectSimulation.DefaultFrameMilliseconds, FrameTime.MinimumFrameDelay);

        EffectSimulation? started = EffectLibrary.Simulate(
            wled,
            segment.Count,
            EffectNames?.GetValueOrDefault(controllerKey),
            palette,
            timing.IntervalMilliseconds,
            timing.FrameTimeMilliseconds,
            index => PalettesOn(controllerKey)?.GetValueOrDefault(index),
            corrects);

        if (started is null)
        {
            return null;
        }

        _running[id] = (signature, started);
        return started;
    }

    /// <summary>
    /// How far the palette has slid along a run by now, in palette widths.
    /// <para>
    /// Zero for a run that is not running an effect over a palette, which keeps a solid color
    /// perfectly still instead of quietly cycling it.
    /// </para>
    /// </summary>
    /// <summary>The gradients belonging to the controller that drives a run. Custom palettes are
    /// per-controller uploads, so the house's are not interchangeable.</summary>
    private IReadOnlyDictionary<int, WledPalette>? PalettesOn(string? controllerKey) =>
        controllerKey is not null && Palettes is { } all &&
        all.TryGetValue(controllerKey, out IReadOnlyDictionary<int, WledPalette>? found)
            ? found
            : null;

    private double PhaseFor(WledSegment wled)
    {
        if (wled.Effect is not > 0 || wled.Palette is not > 0)
        {
            return 0;
        }

        // Slowest is a crawl you can still see, fastest is about one palette a second; WLED's own
        // range is wider at both ends, but past this it just reads as a blur on a photo.
        double cyclesPerSecond = 0.06 + ((wled.Speed ?? 128) / 255d * 0.8);
        double phase = _since.Elapsed.TotalSeconds * cyclesPerSecond;

        return wled.Reverse == true ? -phase : phase;
    }

    private static void DrawLabel(DrawingContext context, Point at, Segment segment, bool isSelected)
    {
        var text = new FormattedText(
            $"{segment.Name}  ({segment.Count})",
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            isSelected ? 13 : 11,
            new SolidColorBrush(isSelected ? Colors.White : Color.FromArgb(190, 235, 235, 240)));

        var origin = new Point(at.X + 8, at.Y - (text.Height / 2));

        context.FillRectangle(
            new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
            new Rect(origin.X - 4, origin.Y - 2, text.Width + 8, text.Height + 4),
            3);

        context.DrawText(text, origin);
    }

    private void DrawPlaceholder(DrawingContext context, Rect bounds)
    {
        var text = new FormattedText(
            "Load a photo of the house at dusk, then draw each stretch onto it.",
            CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            Typeface.Default,
            14,
            new SolidColorBrush(Color.FromRgb(130, 134, 145)));

        context.DrawText(text, new Point(
            (bounds.Width - text.Width) / 2,
            (bounds.Height - text.Height) / 2));
    }

    /// <summary>The drawn run nearest a click, or null when the click was not near one.</summary>
    private Segment? NearestSegment(Rect image, Point click)
    {
        if (Project is not { } project)
        {
            return null;
        }

        Segment? best = null;
        double bestDistance = PickRadius;

        foreach (Segment segment in project.Segments.Where(s => s.HasGeometry))
        {
            for (int i = 0; i < segment.Path.Count - 1; i++)
            {
                double distance = DistanceToLine(
                    click,
                    ToControl(image, segment.Path[i]),
                    ToControl(image, segment.Path[i + 1]));

                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = segment;
                }
            }
        }

        return best;
    }

    private static double DistanceToLine(Point p, Point a, Point b)
    {
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double lengthSquared = (dx * dx) + (dy * dy);

        if (lengthSquared <= double.Epsilon)
        {
            return Math.Sqrt(Math.Pow(p.X - a.X, 2) + Math.Pow(p.Y - a.Y, 2));
        }

        // Project the click onto the line, clamped to the piece that actually exists.
        double t = Math.Clamp((((p.X - a.X) * dx) + ((p.Y - a.Y) * dy)) / lengthSquared, 0, 1);
        double nx = a.X + (t * dx);
        double ny = a.Y + (t * dy);

        return Math.Sqrt(Math.Pow(p.X - nx, 2) + Math.Pow(p.Y - ny, 2));
    }

    private static Point ToControl(Rect image, LayoutPoint p) =>
        new(image.X + (p.X * image.Width), image.Y + (p.Y * image.Height));

    /// <summary>The letterboxed rectangle the photo occupies, which all normalized points map into.</summary>
    private Rect ImageRect()
    {
        Rect bounds = new(Bounds.Size);

        if (Photo is not { } photo || photo.Size.Width <= 0 || photo.Size.Height <= 0)
        {
            return bounds;
        }

        double scale = Math.Min(bounds.Width / photo.Size.Width, bounds.Height / photo.Size.Height);
        double width = photo.Size.Width * scale;
        double height = photo.Size.Height * scale;

        return new Rect((bounds.Width - width) / 2, (bounds.Height - height) / 2, width, height);
    }

    /// <summary>
    /// Re-subscribes to every segment, so correcting a run's length or changing its fixture redraws
    /// immediately rather than after a save and reload.
    /// </summary>
    private void WatchSegments()
    {
        foreach (Segment segment in _watched)
        {
            segment.PropertyChanged -= OnSegmentChanged;
        }

        _watched.Clear();

        if (Project is null)
        {
            return;
        }

        foreach (Segment segment in Project.Segments)
        {
            segment.PropertyChanged += OnSegmentChanged;
            _watched.Add(segment);
        }
    }

    private void OnSegmentChanged(object? sender, PropertyChangedEventArgs e) => InvalidateVisual();
}
