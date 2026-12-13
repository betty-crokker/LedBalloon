using LedBalloon.Core.Models;

namespace LedBalloon.Core.Effects;

/// <summary>
/// The effects LedBalloon can draw, looked up the way a controller names them.
/// <para>
/// By name, never by number. WLED's effect ids are stable but not fixed: id 48 was Police through
/// 0.13 and is Rolling Balls now, and id 114 changed from Candy Cane to a 2D effect in 0.15. A
/// preset stores the number, so the number has to be resolved against the list the controller
/// itself reports before it means anything.
/// </para>
/// <para>
/// Anything not in here falls back to sliding the run's palette along it, which is wrong in
/// detail but right in spirit and costs nothing. That fallback is also the only thing that can
/// cover a fork's extra effects or one a usermod registered, since no amount of reading WLED's
/// source describes code that was never in it.
/// </para>
/// <para>
/// <b>Provenance.</b> These are WLED's own effects, compiled from WLED's own source - see
/// native/README.md. This project is GPL-3.0 because of that; see the NOTICE file at the root.
/// </para>
/// </summary>
public static class EffectLibrary
{
    /// <summary>
    /// WLED's own effect engine: see <see cref="NativeEngine"/> and native/README.md. There is
    /// nothing else now - this used to hold a hand-written port of each effect, and those are gone,
    /// because the firmware's own code is both more of them and more right.
    /// </summary>
    private static readonly IWledEffect[] FromEngine = NativeEngine.All().ToArray();

    private static readonly Dictionary<string, IWledEffect> ByName =
        FromEngine.ToDictionary(effect => effect.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the engine loaded. False means nothing here can draw anything.</summary>
    public static bool UsingEngine => FromEngine.Length > 0;

    /// <summary>
    /// Why there are no effects, when there are none. Null when the engine loaded.
    /// <para>
    /// Worth surfacing rather than swallowing: there is no longer a fallback behind this, so a build
    /// without the engine beside it draws nothing at all. <c>pwsh native/build.ps1</c> is the fix,
    /// and <c>publish.ps1</c> needs it to have been run.
    /// </para>
    /// </summary>
    public static string? EngineUnavailable => UsingEngine ? null : NativeEngine.Unavailable;

    /// <summary>Every effect that can be drawn.</summary>
    public static IReadOnlyList<IWledEffect> All => FromEngine;

    /// <summary>The effect a controller calls <paramref name="name"/>, if it is one we can draw.</summary>
    public static IWledEffect? Find(string? name) =>
        name is not null && ByName.TryGetValue(name.Trim(), out IWledEffect? effect) ? effect : null;

    /// <summary>
    /// The effect at <paramref name="effectId"/> on a controller whose effect list is
    /// <paramref name="names"/>.
    /// </summary>
    public static IWledEffect? Find(int? effectId, IReadOnlyList<string>? names) =>
        effectId is { } id && names is not null && id >= 0 && id < names.Count
            ? Find(names[id])
            : null;

    /// <summary>
    /// Sets up a run to be drawn, or returns null when this is not an effect the engine has.
    /// </summary>
    /// <param name="wled">The segment as a preset or live state describes it.</param>
    /// <param name="length">How many LEDs the run has here, which is not always what the preset says.</param>
    /// <param name="effectNames">The controller's own effect list, from <c>/json/eff</c>.</param>
    /// <param name="palette">The gradient behind the segment's palette id, if it uses one.</param>
    /// <param name="frameMilliseconds">How often the controller actually draws a frame.</param>
    /// <param name="frameTimeMilliseconds">
    /// WLED's <c>FRAMETIME</c> on that controller, which is a different number and is not how often
    /// it draws - see <see cref="EffectSegment.FrameTime"/>.
    /// </param>
    /// <param name="palettes">
    /// The controller's gradients by number, for a run drawn by several segments: each can be on a
    /// palette of its own. Left out, they all get <paramref name="palette"/>.
    /// </param>
    /// <param name="correctsColors">Whether that controller has color correction on.</param>
    public static EffectSimulation? Simulate(
        WledSegment wled,
        int length,
        IReadOnlyList<string>? effectNames,
        WledPalette? palette,
        int frameMilliseconds = EffectSimulation.DefaultFrameMilliseconds,
        int frameTimeMilliseconds = FrameTime.MinimumFrameDelay,
        Func<int, WledPalette?>? palettes = null,
        bool correctsColors = true)
    {
        ArgumentNullException.ThrowIfNull(wled);

        if (length < 1)
        {
            return null;
        }

        // Its own color per LED: frozen on the controller, so no effect runs and the picture is
        // just the colors, in order from the run's first LED. A pattern or a split is several
        // effects at once, each on its own share of the bulbs.
        IWledEffect? effect = wled.Individual is { Length: > 0 } individual
            ? new OwnColors(individual)
            : wled.Layers is { Count: > 0 } layers
                ? Layered(layers, length, effectNames, palette, palettes, frameMilliseconds, frameTimeMilliseconds, correctsColors)
                : Find(wled.Effect, effectNames);

        if (effect is null)
        {
            return null;
        }

        var segment = new EffectSegment(length)
        {
            FrameMilliseconds = frameMilliseconds,
            FrameTime = frameTimeMilliseconds,
            CorrectsColors = correctsColors,
        };
        segment.Adopt(wled, palette);

        var simulation = new EffectSimulation(effect, segment, frameMilliseconds);

        // Trails need a few frames of history before they are trails, so do not open on one
        // frame's worth of dots scattered over an otherwise dark run.
        simulation.Prime();

        return simulation;
    }

    /// <summary>
    /// Everything a preview of <paramref name="wled"/> depends on, as one string: when it changes,
    /// the preview has to start again.
    /// </summary>
    public static string SignatureOf(WledSegment wled, int length)
    {
        ArgumentNullException.ThrowIfNull(wled);

        var said = new System.Text.StringBuilder();

        void Say(WledSegment s)
        {
            said.AppendJoin('/',
                s.Effect, s.Palette, s.Speed, s.Intensity, s.Custom1, s.Custom2, s.Custom3,
                s.Option1, s.Option2, s.Option3, s.Reverse,
                string.Join(',', (s.Colors ?? []).Select(slot => slot is null ? "-" : string.Join('.', slot))),
                string.Join(',', s.Individual ?? []));
        }

        said.Append(length).Append('/');
        Say(wled);

        foreach (SegmentLayer layer in wled.Layers ?? [])
        {
            WledSegment s = layer.Look;
            said.Append('|').AppendJoin('/',
                s.Start, s.Stop, s.Grouping, s.Spacing, s.Offset, s.Mirror, s.On, s.Brightness)
                .Append('/');
            Say(s);
        }

        return said.ToString();
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> Remembering =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Whether an effect builds each frame on the one before, so that a segment repainting the same
    /// LEDs underneath it spoils it.
    /// </summary>
    /// <remarks>
    /// Found by trying it rather than from a list: the effect is run as it should be and again with
    /// its LEDs blacked before every frame, which is what a segment underneath amounts to. One that
    /// keeps its state in its own pixels, as Colortwinkles does, comes out much dimmer the second
    /// time. Measured over many LEDs and frames, since the effects this matters for are random.
    /// </remarks>
    public static bool BuildsOnItself(string? name)
    {
        if (name is null || Find(name) is not { } effect)
        {
            return false;
        }

        return Remembering.GetOrAdd(effect.Name, _ =>
            LightFrom(effect, wiped: true) < LightFrom(effect, wiped: false) * 0.7);
    }

    private static long LightFrom(IWledEffect effect, bool wiped)
    {
        var segment = new EffectSegment(60)
        {
            PaletteId = 2,
            Intensity = 200,
            Colors = [new RgbColor(255, 255, 255), RgbColor.Black, RgbColor.Black],
        };

        long light = 0;
        uint now = 1000;

        for (int frame = 0; frame < 240; frame++)
        {
            if (wiped)
            {
                segment.Fill(RgbColor.Black);
            }

            segment.Draw(effect, now += EffectSimulation.DefaultFrameMilliseconds);

            if (frame >= 60)
            {
                light += segment.Pixels.Sum(p => p.R + p.G + p.B);
            }
        }

        return light;
    }

    private static LayeredEffect Layered(
        IReadOnlyList<SegmentLayer> layers,
        int length,
        IReadOnlyList<string>? effectNames,
        WledPalette? palette,
        Func<int, WledPalette?>? palettes,
        int frameMilliseconds,
        int frameTimeMilliseconds,
        bool correctsColors)
    {
        var drawn = new List<DrawnLayer>();

        foreach (SegmentLayer layer in layers)
        {
            if (layer.Covers.Length == 0)
            {
                continue;
            }

            var segment = new EffectSegment(layer.Covers.Length)
            {
                FrameMilliseconds = frameMilliseconds,
                FrameTime = frameTimeMilliseconds,
                CorrectsColors = correctsColors,
            };
            segment.Adopt(layer.Look, palettes is null ? palette : palettes(layer.Look.Palette ?? 0));

            drawn.Add(new DrawnLayer(
                [.. layer.Covers.Select(leds => leds.Where(led => led < length).ToArray())],
                layer.Look.On == false ? (byte)0 : layer.Look.Brightness ?? 255,
                Find(layer.Look.Effect, effectNames),
                segment));
        }

        return new LayeredEffect(drawn);
    }

    /// <summary>One segment of a run that several draw, as it is being drawn.</summary>
    public sealed class DrawnLayer
    {
        internal DrawnLayer(int[][] covers, byte brightness, IWledEffect? effect, EffectSegment segment)
        {
            Covers = covers;
            Brightness = brightness;
            Effect = effect;
            Segment = segment;
        }

        /// <summary>For each of its pixels, the LEDs of the run it lights, counted from 0.</summary>
        public IReadOnlyList<int[]> Covers { get; }

        internal byte Brightness { get; }
        internal IWledEffect? Effect { get; }
        internal EffectSegment Segment { get; }

        /// <summary>When it next draws: each segment waits as long as its own effect asked to.</summary>
        internal uint Due { get; set; }

        /// <summary>What it last drew with one of its pixels, whatever has since been drawn over it.</summary>
        public RgbColor ColorOf(int pixel) =>
            Brightness == 255 ? Segment.Pixels[pixel] : EffectSegment.Fade(Segment.Pixels[pixel], Brightness);
    }

    /// <summary>
    /// Several segments drawing one run, the way the controller does it: in order, into one set of
    /// LEDs, each reading back what is there before it draws and covering whatever was drawn before.
    /// </summary>
    /// <remarks>
    /// Nothing is cleared between frames and nothing is kept aside, because WLED does neither. That
    /// is what makes the preview honest about overlaps: an effect that fades its own last frame,
    /// over a segment that has just painted over it, goes as dark here as it does on the house - and
    /// one with Overlay ticked finds the segment underneath showing through.
    /// </remarks>
    internal sealed class LayeredEffect(List<DrawnLayer> layers) : IWledEffect
    {
        public IReadOnlyList<DrawnLayer> Layers => layers;

        public string Name => "Segments";

        public void Render(EffectSegment segment, uint now)
        {
            foreach (DrawnLayer layer in layers)
            {
                EffectSegment own = layer.Segment;

                // Solid is the exception, and redraws along with everything else.
                if (own.Call > 0 && unchecked((int)(now - layer.Due)) < 0 && layer.Effect?.Name != "Solid")
                {
                    continue;
                }

                for (int i = 0; i < own.Length; i++)
                {
                    own.Pixels[i] = layer.Covers[i].Length > 0 ? segment.Pixels[layer.Covers[i][0]] : RgbColor.Black;
                }

                if (layer.Effect is { } effect)
                {
                    own.Draw(effect, now);
                    layer.Due = unchecked(now + (uint)Math.Max(own.FrameDelay, 0));
                }
                else
                {
                    // An effect the engine does not have: its color, still, beats a gap.
                    own.Fill(Gamma.Driven(own.Colors[0], own.CorrectsColors));
                }

                for (int i = 0; i < own.Length; i++)
                {
                    RgbColor color = layer.ColorOf(i);


                    foreach (int led in layer.Covers[i])
                    {
                        segment.SetPixel(led, color);
                    }
                }
            }
        }
    }
    /// <summary>
    /// A run frozen with a color per LED. Draws the same frame every time; LEDs past the last color
    /// are dark, as WLED blacks the run before setting them.
    /// </summary>
    private sealed class OwnColors(string[] individual) : IWledEffect
    {
        private readonly RgbColor[] _colors =
        [
            .. individual.Select(hex =>
                RgbColor.TryParse(hex.StartsWith('#') ? hex : "#" + hex, out RgbColor color) ? color : RgbColor.Black),
        ];

        public string Name => "Own colors";

        public void Render(EffectSegment segment, uint now)
        {
            segment.Fill(RgbColor.Black);

            for (int i = 0; i < Math.Min(segment.Length, _colors.Length); i++)
            {
                segment.SetPixel(i, Gamma.Driven(_colors[i], segment.CorrectsColors));
            }
        }
    }
}
