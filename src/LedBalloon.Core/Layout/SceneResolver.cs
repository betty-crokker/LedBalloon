using LedBalloon.Core.Models;

namespace LedBalloon.Core.Layout;

/// <summary>
/// Turns device-independent <see cref="Scene"/>s into concrete <see cref="WledState"/> patches using
/// the project's current segment geometry.
/// <para>
/// Every LED index WLED ever sees is produced here, at apply time, from
/// <see cref="Segment.Start"/> and <see cref="Segment.Count"/>. That is what makes a corrected run
/// length take effect everywhere at once instead of leaving old presets pointing at the old range.
/// </para>
/// <para>
/// Results are keyed by controller, because a scene describes a house and a house may be wired to
/// more than one box. Callers send each patch to its own controller.
/// </para>
/// </summary>
public static class SceneResolver
{
    /// <summary>Builds the per-controller patches that put <paramref name="scene"/> on the wall now.</summary>
    public static IReadOnlyDictionary<string, WledState> Resolve(LedBalloonProject project, Scene scene)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(scene);

        var states = new Dictionary<string, WledState>(StringComparer.OrdinalIgnoreCase);

        foreach (string controllerKey in project.ActiveControllerKeys())
        {
            states[controllerKey] = ResolveFor(project, scene, controllerKey);
        }

        return states;
    }

    /// <summary>
    /// The patch for one controller, which is also what publishing turns into a preset on that box.
    /// </summary>
    public static WledState ResolveFor(LedBalloonProject project, Scene scene, string controllerKey)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(scene);

        // A controller running a playlist starts on its first scene.
        if (PlaylistPlan.For(project, scene, controllerKey) is { } playlist)
        {
            return PlaylistPlan.On(project, playlist, controllerKey) is { Count: > 0 } entries
                ? ResolveFor(project, entries[0].Scene, controllerKey)
                : new WledState { Segments = [] };
        }

        // Silence about every segment on a controller is silence about its brightness too.
        // Brightness is one value for the whole box, so sending it to a controller this scene
        // leaves alone would dim or raise segments it has just promised to keep out of - which is
        // most of the way to not leaving them alone at all.
        bool mentioned = scene.Mentions(project.SegmentsOn(controllerKey).Select(s => s.Id));

        // A brightness of zero is darkness, and has to be said as "off". WLED reads on:true beside
        // bri:0 as "switch on at the last brightness" - applying the Off scene put South up at 128
        // with every segment running - so a dark controller is sent off and no brightness at all.
        byte? brightness = mentioned ? scene.BrightnessOn(controllerKey) : null;
        bool dark = brightness == 0;

        var state = new WledState
        {
            // Power goes the same way as brightness, and for the same reason. Both are one setting
            // for the whole box, so sending either to a controller this scene says nothing about
            // reaches every segment it has just promised to leave alone. The "Off" preset on South
            // carries on:true with the brightness at zero, and applying it switched North on.
            // True rather than scene.On, for the same reason the published preset says true: a
            // scene is a look and a look is on. A scene written down while the house was dark
            // carried off inside it, and applying it then switched the house off - the app and the
            // timer agreeing with each other and both of them wrong.
            On = mentioned ? !dark : null,
            Brightness = dark ? null : brightness,
            TransitionOnce = scene.Transition,
            Segments = [],
        };

        var layers = new List<WledSegment>();

        foreach (Segment segment in project.SegmentsOn(controllerKey))
        {
            var wled = new WledSegment
            {
                Id = project.WledSegmentIdFor(segment),

                // Resolved now, from the layout, not recalled from whenever the scene was saved.
                Start = segment.Start,
                Stop = segment.StopExclusive,
                Reverse = segment.Reverse,
            };

            if (scene.Segments.TryGetValue(segment.Id, out SceneEntry? entry))
            {
                Appearance wearing = project.Wearing(entry);
                Wear(wled, segment, wearing);
                layers.AddRange((wled.Layers ?? []).Select(layer => layer.Look));
            }
            else if (scene.UnlistedSegmentsOff)
            {
                wled.On = false;
            }

            // A run that has its own colors per LED in some scene, or several segments over it, is
            // left frozen by that scene, and a frozen run ignores every effect sent to it - so
            // every other scene has to thaw it, or putting Christmas on after it leaves the bulbs
            // showing the last scene. Only those runs, so the presets of everything else stay
            // exactly as they were published.
            if (mentioned && wled.Individual is null && IsFrozenSomewhere(project, segment.Id))
            {
                wled.Frozen = false;

                // And the settings StandUnder leaves behind, for a scene too old to have said: an
                // effect that inherited a ticked Overlay would draw over the last scene for ever.
                if (wled.Effect is not null)
                {
                    wled.Intensity ??= 128;
                    wled.Option2 ??= false;
                }
            }

            state.Segments.Add(wled);
        }

        // A scene that says nothing about this controller says nothing about its extra segments.
        if (mentioned)
        {
            AddExtraSegments(project, controllerKey, state.Segments, layers);
        }

        return state;
    }

    /// <summary>The most colors a repeating pattern can have: each is a segment, and WLED holds 32.</summary>
    public const int MaxPatternColors = 32;

    /// <summary>The widest gap a pattern of this many colors, each this many LEDs, can have.</summary>
    /// <remarks>
    /// Each color's segment skips from one of its groups to the next over all the others, and WLED
    /// keeps that number in a byte.
    /// </remarks>
    public static int WidestPatternGap(int colors, int use) =>
        Math.Max((SplitGeometry.MostInARow - ((colors - 1) * use)) / Math.Max(colors, 1), 0);

    /// <summary>The most LEDs each color can have, with this many colors this far apart.</summary>
    public static int WidestPatternUse(int colors, int gap) =>
        colors < 2
            ? SplitGeometry.MostInARow
            : Math.Max((SplitGeometry.MostInARow - (colors * gap)) / (colors - 1), 1);

    /// <summary>WLED's built-in "* Color 1" palette: the segment's first color, and nothing else.</summary>
    /// <remarks>Built-in palette numbers are fixed in the firmware, the same on every controller.</remarks>
    public const int ColorOnePalette = 2;

    /// <summary>
    /// Puts an appearance on a run's own segment, with the other segments it needs, if it needs
    /// any, as <see cref="WledSegment.Layers"/>.
    /// </summary>
    public static void Wear(WledSegment wled, Segment segment, Appearance look)
    {
        ArgumentNullException.ThrowIfNull(wled);
        ArgumentNullException.ThrowIfNull(segment);
        ArgumentNullException.ThrowIfNull(look);

        Apply(wled, look);

        // Even when none of them has an LED to its name - a split of a stretch since found to be
        // shorter - because what it was split into is what the scene says it shows.
        if (wled.On == true && look is { Split.Count: > 0 } or { Pattern.Count: > 0 })
        {
            StandUnder(wled, segment, Layered(segment, look));
        }
    }

    /// <summary>
    /// Whether a controller is showing a run that several segments draw: the still floor under its
    /// own number, and each of the segments over it just as they were sent.
    /// </summary>
    /// <remarks>
    /// The floor is the same whatever is over it, so without the second half every split scene was
    /// the same scene. Palettes are compared as the project numbers them.
    /// </remarks>
    public static bool IsShowing(
        LedBalloonProject project, string controllerKey, WledSegment wanted, IReadOnlyList<WledSegment> reported)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(wanted);
        ArgumentNullException.ThrowIfNull(reported);

        return reported.FirstOrDefault(s => s.Id == wanted.Id) is { } floor && DrawsNothing(floor) &&
               (wanted.Layers ?? []).All(layer => reported.Any(now =>
               {
                   WledSegment want = layer.Look;

                   if (now.Id != want.Id || now.Start != want.Start || now.Stop != want.Stop ||
                       (now.Grouping ?? 1) != want.Grouping || (now.Spacing ?? 0) != want.Spacing ||
                       (now.Offset ?? 0) != want.Offset || (now.Reverse ?? false) != want.Reverse ||
                       (now.Mirror ?? false) != want.Mirror)
                   {
                       return false;
                   }

                   SceneEntry showing = Describe(now);
                   showing.Palette = project.PaletteFromController(controllerKey, showing.Palette);
                   return showing.Matches(Describe(want));
               }));
    }

    /// <summary>The WLED segments that draw a run which takes more than one, in drawing order.</summary>
    /// <remarks>
    /// Two things need it. A repeating pattern is one segment per color, and one for the background
    /// between them if that has a color, each drawing only that
    /// color's bulbs, so with a twinkling effect the reds come and go independently of the greens.
    /// (Twinklefox and Twinklecat time each bulb by its number within the segment, so the fifth red
    /// and the fifth green go together; Colortwinkles spawns at random and does not.) A split is
    /// whatever segments the scene says. Empty for a run that is all one segment.
    /// </remarks>
    public static IReadOnlyList<WledSegment> Layered(Segment segment, Appearance look)
    {
        ArgumentNullException.ThrowIfNull(segment);
        ArgumentNullException.ThrowIfNull(look);

        IEnumerable<SplitSegment> wanted =
            look.Split is { Count: > 0 } split ? split
            : look.Pattern is { Count: > 0 } pattern ? PatternSegments(look, pattern)
            : [];

        var drawn = new List<WledSegment>();

        foreach (SplitSegment part in wanted)
        {
            if (SplitGeometry.Place(segment, part) is not { } wled)
            {
                continue;
            }

            Apply(wled, part);

            // Never left to whatever the last scene had in this segment number: these are numbered
            // by position, and the fourth segment of one scene is nothing to do with the fourth of
            // the next.
            wled.Individual = null;
            wled.Frozen = false;
            wled.Brightness ??= wled.On == true ? (byte)255 : null;
            wled.Effect ??= 0;
            wled.Palette ??= 0;
            wled.Speed ??= 128;
            wled.Intensity ??= 128;
            wled.Custom1 ??= 128;
            wled.Custom2 ??= 128;
            wled.Custom3 ??= 16;
            wled.Option1 ??= false;
            wled.Option2 ??= false;
            wled.Option3 ??= false;
            wled.Colors =
            [
                (part.Primary ?? RgbColor.White).ToWledArray(),
                (part.Secondary ?? RgbColor.Black).ToWledArray(),
                (part.Tertiary ?? RgbColor.Black).ToWledArray(),
            ];

            drawn.Add(wled);
        }

        return drawn;
    }

    private static IEnumerable<SplitSegment> PatternSegments(Appearance look, List<string> pattern)
    {
        int colors = Math.Min(pattern.Count, MaxPatternColors);
        int use = Math.Clamp(look.PatternUse ?? 1, 1, WidestPatternUse(colors, 0));
        int gap = Math.Clamp(look.PatternGap ?? 0, 0, WidestPatternGap(colors, use));
        RgbColor? background =
            RgbColor.TryParse(look.PatternBackground, out RgbColor between) && !IsBlack(between) ? between : null;

        for (int k = 0; k < colors; k++)
        {
            if (!RgbColor.TryParse(pattern[k], out RgbColor color) || IsBlack(color))
            {
                continue;
            }

            var part = new SplitSegment();
            look.CopyTo(part);
            part.ClearPattern();
            part.Pixels = null;
            part.First = (k * (gap + use)) + gap + 1;
            part.Use = use;
            part.Skip = (colors * (gap + use)) - use;
            part.Primary = color;

            // Always "* Color 1", whatever the scene says: the layer's color reaches the effect as
            // its Color 1, and any other palette paints over it - Rainbow would turn every red,
            // green and blue into the same rainbow. The editor hides the picker for this.
            part.Palette = ColorOnePalette;

            // Color 2 is what an effect like Breathe fades to, and there is no box for it here.
            part.Secondary = background ?? part.Secondary;

            yield return part;
        }

        // A segment of its own on the gaps alone, rather than a color for the floor: it shares no
        // LED with the colors, so it cannot wipe what they read back, and it is still there after
        // the power is switched off and on. Last, so that a controller short of room loses it first.
        if (background is not null && gap > 0)
        {
            yield return new SplitSegment
            {
                On = look.On,
                Brightness = look.Brightness,
                Effect = 0,
                Palette = 0,
                Primary = background,
                Use = gap,
                Skip = use,
            };
        }
    }

    /// <summary>WLED's Glitter, by its built-in number: see <see cref="StandUnder"/>.</summary>
    private const int GlitterEffect = 87;

    /// <summary>
    /// Makes the run's own segment a still, black floor for the segments that draw it.
    /// </summary>
    /// <remarks>
    /// Black, painted once and frozen. Not a running Solid: WLED redraws a Solid segment whenever
    /// one before it draws, lowest id first, and an effect like Colortwinkles keeps its state in its own
    /// pixels - it reads back what it drew last frame to brighten or fade it. A Solid run underneath
    /// wipes those pixels before the layers read them, and every twinkle dies at birth: on South the
    /// whole roofline stayed dark. (Off is no better: an unlit segment still runs and paints black.)
    /// An empty "i" freezes the run and fills it black once, unless it was frozen already - hence
    /// frz false in front of it - and a frozen segment is never drawn again.
    /// <para>
    /// Until the power is switched off, which thaws every segment, and coming back on does not
    /// freeze them again. So what is left running underneath has to be something that draws nothing:
    /// Glitter with Overlay ticked paints no background, and at intensity 0 it never sparkles.
    /// </para>
    /// </remarks>
    private static void StandUnder(WledSegment run, Segment segment, IReadOnlyList<WledSegment> drawn)
    {
        run.Brightness = null;
        run.Effect = GlitterEffect;
        run.Palette = 0;
        run.Intensity = 0;
        run.Colors = [RgbColor.Black.ToWledArray()];
        run.Frozen = false;
        run.Individual = [];
        run.Option1 = run.Option3 = null;
        run.Option2 = true;
        run.Layers = [.. drawn.Select(wled => new SegmentLayer(SplitGeometry.Covers(segment, wled), wled))];
    }

    private static bool DrawsNothing(WledSegment wled) =>
        wled.Frozen == true || wled.On == false ||
        (wled.Effect == GlitterEffect && wled.Option2 == true && wled.Intensity == 0);

    /// <summary>
    /// A run as a controller reports it, with the other segments lying over it put back on it.
    /// </summary>
    /// <remarks>
    /// The controller lists them side by side and says nothing about which belong together, so a
    /// scene that splits the roofline read back as a dark roofline: the floor is all that is there
    /// under the roofline's own number. Returned as it came when nothing lies over it.
    /// </remarks>
    public static WledSegment WithLayers(
        LedBalloonProject project, Segment run, WledSegment wled, IReadOnlyList<WledSegment> reported)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(wled);
        ArgumentNullException.ThrowIfNull(reported);

        int runs = project.SegmentsOn(run.ControllerKey ?? string.Empty).Count;

        if (wled.Layers is not null || reported.Count <= runs)
        {
            return wled;
        }

        HashSet<int> own =
            [.. project.SegmentsOn(run.ControllerKey ?? string.Empty).Select(project.WledSegmentIdFor)];

        WledSegment[] over =
        [
            .. reported
                .Where(s => s.Id is { } id && !own.Contains(id) && s.On != false &&
                            s.Start >= run.Start && s.Stop > s.Start && s.Stop <= run.StopExclusive)
                .OrderBy(s => s.Id),
        ];

        if (over.Length == 0)
        {
            return wled;
        }

        WledSegment whole = wled.Clone();
        whole.Layers =
        [
            .. (DrawsNothing(wled) ? over : over.Prepend(wled))
                .Select(s => new SegmentLayer(SplitGeometry.Covers(run, s), s)),
        ];
        return whole;
    }

    private static bool IsBlack(RgbColor color) => color.R == 0 && color.G == 0 && color.B == 0;

    /// <summary>
    /// Numbers the extra segments after the controller's own, and clears the ones this scene does
    /// not use.
    /// </summary>
    /// <remarks>
    /// WLED gives a new segment the next number at the end of its list, whatever number was asked
    /// for, so extras are numbered straight after the highest segment the project has on this
    /// controller and sent in order. A preset leaves alone any segment it does not mention, so every
    /// scene on a controller where some scene has extras says something about every extra number
    /// any scene uses - the ones it draws, and <c>stop: 0</c> for the rest, which WLED takes as
    /// "this segment is gone". Without that, putting Christmas on after a pattern left the pattern
    /// drawing over it. Controllers with no extras in any scene get nothing, so their presets stay
    /// exactly as they were.
    /// </remarks>
    private static void AddExtraSegments(
        LedBalloonProject project, string controllerKey, List<WledSegment> segments, List<WledSegment> layers)
    {
        int reserved = Math.Max(ExtraSegmentsOn(project, controllerKey), layers.Count);

        if (reserved == 0 || segments.Count == 0)
        {
            return;
        }

        int next = segments.Max(s => s.Id ?? 0) + 1;

        for (int i = 0; i < reserved; i++)
        {
            if (i < layers.Count)
            {
                layers[i].Id = next + i;
                segments.Add(layers[i]);
            }
            else
            {
                segments.Add(new WledSegment { Id = next + i, Stop = 0 });
            }
        }
    }

    /// <summary>The most extra segments any one scene puts on this controller.</summary>
    public static int ExtraSegmentsOn(LedBalloonProject project, string controllerKey)
    {
        ArgumentNullException.ThrowIfNull(project);

        return project.Scenes
            .Select(scene => ExtraSegmentsIn(project, scene, controllerKey))
            .DefaultIfEmpty(0)
            .Max();
    }

    /// <summary>How many segments a scene needs on a controller beyond one per stretch.</summary>
    public static int ExtraSegmentsIn(LedBalloonProject project, Scene scene, string controllerKey)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(scene);

        if (PlaylistPlan.For(project, scene, controllerKey) is not null)
        {
            return 0;
        }

        return project.SegmentsOn(controllerKey).Sum(run =>
            scene.Segments.TryGetValue(run.Id, out SceneEntry? entry) &&
            project.Wearing(entry) is { } wearing && wearing.On != false && wearing.Brightness != 0
                ? Layered(run, wearing).Count
                : 0);
    }

    private static bool IsFrozenSomewhere(LedBalloonProject project, string segmentId) =>
        project.Scenes.Any(scene =>
            scene.Segments.TryGetValue(segmentId, out SceneEntry? entry) &&
            project.Wearing(entry) is
                { Pixels.Count: > 0 } or { Pattern.Count: > 0 } or { Split.Count: > 0 });

    /// <summary>
    /// Builds the per-controller patches that make each device's segments match the project layout,
    /// without touching colors. Send these after correcting a run length to re-cut the segments.
    /// </summary>
    public static IReadOnlyDictionary<string, WledState> ResolveGeometry(LedBalloonProject project)
    {
        ArgumentNullException.ThrowIfNull(project);

        var states = new Dictionary<string, WledState>(StringComparer.OrdinalIgnoreCase);

        foreach (string controllerKey in project.ActiveControllerKeys())
        {
            var state = new WledState { Segments = [] };

            foreach (Segment segment in project.SegmentsOn(controllerKey))
            {
                state.Segments.Add(new WledSegment
                {
                    Id = project.WledSegmentIdFor(segment),
                    Start = segment.Start,
                    Stop = segment.StopExclusive,
                    Reverse = segment.Reverse,
                    Name = segment.Name,
                });
            }

            states[controllerKey] = state;
        }

        return states;
    }

    /// <summary>
    /// Captures what the house currently looks like as a scene, given each controller's state.
    /// The geometry is deliberately dropped: that is what the project already knows.
    /// </summary>
    public static Scene Capture(
        LedBalloonProject project,
        IReadOnlyDictionary<string, WledState> states,
        string name)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(states);

        var scene = new Scene { Name = name };

        foreach ((string controllerKey, WledState state) in states)
        {
            // A scene is a look, and a look is on. What is written down here is what the house
            // would be showing, not whether the switch happened to be up at the moment somebody
            // pressed New scene - and a house whose lights are off is exactly when anybody sits
            // down to arrange one.
            //
            // Captured as off, it published a preset that begins by switching the house off, so a
            // timer firing it set every segment correctly and then killed the power. Which is what
            // happened: "Stairs white" fired at 23:00 and the stairs were dark at a quarter past
            // five. The way to make the house go dark on a timetable is the switch, which is a
            // line in the timetable and not a scene.
            scene.On = true;
            scene.SetBrightnessOn(controllerKey, state.Brightness);

            foreach (Segment segment in project.SegmentsOn(controllerKey))
            {
                int segmentId = project.WledSegmentIdFor(segment);
                WledSegment? wled = state.Segments?.FirstOrDefault(s => s.Id == segmentId);

                if (wled is null)
                {
                    continue;
                }

                SceneEntry captured = Describe(wled);
                captured.Palette = project.PaletteFromController(controllerKey, captured.Palette);

                // Several segments on one run, most likely this app's own doing: written down as the
                // split they are, rather than as the dark floor underneath them.
                if (WithLayers(project, segment, wled, state.Segments!).Layers is { Count: > 0 } layers)
                {
                    captured.Split = [.. layers.Select(layer => SplitGeometry.Read(segment, layer.Look))];
                    captured.On = null;
                    captured.Brightness = null;

                    foreach (SplitSegment part in captured.Split)
                    {
                        part.Palette = project.PaletteFromController(controllerKey, part.Palette);
                    }

                    SplitSegment lowest = captured.Split[0];
                    captured.Effect = lowest.Effect;
                    captured.Palette = lowest.Palette;
                    captured.PrimaryHex = lowest.PrimaryHex;
                }

                scene.Segments[segment.Id] = captured;
            }
        }

        return scene;
    }

    /// <summary>What one WLED segment is doing, as a one-off appearance.</summary>
    public static SceneEntry Describe(WledSegment wled)
    {
        ArgumentNullException.ThrowIfNull(wled);

        return new SceneEntry
        {
            On = wled.On,
            Brightness = wled.Brightness,
            Primary = Slot(wled, 0),
            Secondary = Slot(wled, 1),
            Tertiary = Slot(wled, 2),
            Effect = wled.Effect,
            Palette = wled.Palette,
            Speed = wled.Speed,
            Intensity = wled.Intensity,
            Custom1 = wled.Custom1,
            Custom2 = wled.Custom2,
            Custom3 = wled.Custom3,
            Check1 = wled.Option1,
            Check2 = wled.Option2,
            Check3 = wled.Option3,

            // Only ever present in a preset the app wrote; a controller's live state never says.
            Pixels = wled.Individual is { Length: > 0 } individual ? [.. individual.Select(Hex)] : null,
        };
    }

    /// <summary>
    /// One color slot, or null when the segment said nothing about it.
    /// </summary>
    /// <remarks>
    /// A patch that changes one slot carries the others as nulls - <c>[null, null, [255,0,0]]</c>
    /// for the third - and reading those as black is how picking Glitter's color used to blank
    /// out the scene's first two. The third slot was not read at all, so the color itself was lost.
    /// </remarks>
    private static RgbColor? Slot(WledSegment wled, int index) =>
        wled.Colors is { } colors && index < colors.Length && colors[index] is { } rgb
            ? RgbColor.FromWledArray(rgb)
            : null;

    /// <summary>A color as the scene writes it down: <c>#RRGGBB</c>.</summary>
    private static string Hex(string wled) =>
        RgbColor.TryParse(wled.StartsWith('#') ? wled : "#" + wled, out RgbColor color) ? color.ToHex() : "#000000";

    /// <summary>A color as WLED's <c>i</c> array takes it: <c>RRGGBB</c>, no hash.</summary>
    internal static string WledHex(string hex) =>
        RgbColor.TryParse(hex.StartsWith('#') ? hex : "#" + hex, out RgbColor color)
            ? color.ToHex().TrimStart('#')
            : "000000";

    /// <summary>
    /// Folds a hand edit into what a run wears, changing only what the edit actually said.
    /// <para>
    /// A patch from the color wheel carries a color and nothing else, so absorbing it must leave
    /// the effect and the palette alone. Taking the whole segment instead would quietly replace
    /// everything with whatever defaults the patch happened to have.
    /// </para>
    /// <para>
    /// A run wearing a named look stops wearing it, because the edit is about this scene and this
    /// run. Changing the look itself is a different intention with its own button, and doing it
    /// here would reach into every other scene using it without anyone asking for that.
    /// </para>
    /// </summary>
    public static void Absorb(SceneEntry entry, WledSegment patch, Appearance? wearing = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(patch);

        // What it looked like before the edit has to survive it, and for a run wearing a look that
        // description lives on the look rather than on the entry.
        if (entry.LookId is not null)
        {
            wearing?.CopyTo(entry);
            entry.LookId = null;
        }

        AbsorbInto(entry, patch);
    }

    /// <summary>The same for anything with an appearance - one segment of a split, in particular.</summary>
    public static void AbsorbInto(Appearance entry, WledSegment patch)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(patch);

        entry.On = patch.On ?? entry.On;
        entry.Brightness = patch.Brightness ?? entry.Brightness;
        entry.Effect = patch.Effect ?? entry.Effect;
        entry.Palette = patch.Palette ?? entry.Palette;
        entry.Speed = patch.Speed ?? entry.Speed;
        entry.Intensity = patch.Intensity ?? entry.Intensity;
        entry.Custom1 = patch.Custom1 ?? entry.Custom1;
        entry.Custom2 = patch.Custom2 ?? entry.Custom2;
        entry.Custom3 = patch.Custom3 ?? entry.Custom3;
        entry.Check1 = patch.Option1 ?? entry.Check1;
        entry.Check2 = patch.Option2 ?? entry.Check2;
        entry.Check3 = patch.Option3 ?? entry.Check3;

        // Sent with the segment's own colors per LED: those are the description now. Sent thawed
        // with none: they are not any more.
        if (patch.Individual is { } individual)
        {
            entry.Pixels = [.. individual.Select(Hex)];
        }
        else if (patch.Frozen == false)
        {
            entry.Pixels = null;
        }

        entry.Primary = Slot(patch, 0) ?? entry.Primary;
        entry.Secondary = Slot(patch, 1) ?? entry.Secondary;
        entry.Tertiary = Slot(patch, 2) ?? entry.Tertiary;
    }

    /// <summary>Writes an appearance onto a WLED segment, leaving its bounds alone.</summary>
    public static void Apply(WledSegment segment, Appearance appearance)
    {
        ArgumentNullException.ThrowIfNull(segment);
        ArgumentNullException.ThrowIfNull(appearance);

        // Zero is off, said as off. WLED takes a segment bri of 0 as "switch off" and the on:true
        // beside it as "switch back on", at whatever opacity it had - so a dark run came up at full.
        bool dark = appearance.Brightness == 0;

        segment.On = !dark && (appearance.On ?? true);
        segment.Brightness = dark ? null : appearance.Brightness;
        segment.Effect = appearance.Effect;
        segment.Palette = appearance.Palette;
        segment.Speed = appearance.Speed;
        segment.Intensity = appearance.Intensity;
        segment.Custom1 = appearance.Custom1;
        segment.Custom2 = appearance.Custom2;
        segment.Custom3 = appearance.Custom3;
        segment.Option1 = appearance.Check1;
        segment.Option2 = appearance.Check2;
        segment.Option3 = appearance.Check3;

        if (appearance.Pixels is { Count: > 0 } pixels)
        {
            // Solid underneath, so if anything ever thaws the run it settles on the first bulb's
            // color rather than leaping into whatever effect was there before. Thawed first, so
            // WLED blacks the run and starts again instead of overlaying on the last scene.
            segment.Effect = 0;
            segment.Frozen = false;
            segment.Individual = [.. pixels.Select(WledHex)];
        }

        if (appearance.Primary is { } primary)
        {
            segment.SetColorSlot(0, primary);
        }

        if (appearance.Secondary is { } secondary)
        {
            segment.SetColorSlot(1, secondary);
        }

        if (appearance.Tertiary is { } tertiary)
        {
            segment.SetColorSlot(2, tertiary);
        }
    }
}
