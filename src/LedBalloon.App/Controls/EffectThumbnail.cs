using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LedBalloon.Core;
using LedBalloon.Core.Effects;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;

namespace LedBalloon.App.Controls;

/// <summary>
/// A postage stamp of what one effect does, for the row it sits on in the effect list.
/// <para>
/// "Chunchun" is not a description and neither is "Phased Noise". The list was 187 names and no way
/// to tell any of them apart without picking one and looking at the house, which for most of the
/// year means looking at a dark house.
/// </para>
/// <para>
/// Built the same way the panel's preview is: the run across, a handful of recent frames down. A
/// single frame is no use for the same reason it was no use there — half the effects are mostly dark
/// at any instant, and a row of black tells you nothing. Sixteen rows show that Chase moves and
/// Twinklecat does not.
/// </para>
/// <para>
/// Deliberately not faithful about length. It runs at <see cref="Leds"/> whatever the segment is,
/// because 187 simulations of a 308-LED run is a wait every time the list is filled, and because a
/// thumbnail is a way of telling effects apart rather than a preview. The strip at the top of the
/// editor is the preview, and that one is faithful.
/// </para>
/// </summary>
public static class EffectThumbnail
{
    public const int Width = 72;
    public const int Height = 18;

    /// <summary>How long a run to characterise the effect on. Short enough that 187 of them are free.</summary>
    private const int Leds = 48;

    /// <summary>The unlit strip, matching the preview so the two read as the same kind of picture.</summary>
    private const uint Unlit = 0xFF101116;

    /// <summary>
    /// False once it is known there is nowhere to draw: a test host, or anything running the view
    /// models without a rendering platform behind them.
    /// </summary>
    /// <remarks>
    /// Remembered rather than discovered again per effect, because the list asks for 187 of these in
    /// a row and one caught exception is enough to learn from. A row without its picture is a row
    /// with its name on it, which is where the list started.
    /// </remarks>
    private static bool _drawable = true;

    /// <summary>
    /// One effect as this segment would run it, or null when the effect is not one the app can run.
    /// </summary>
    /// <param name="effect">The effect's index on the controller reporting it.</param>
    /// <param name="names">That controller's effect list, since effects resolve by name.</param>
    /// <param name="like">
    /// The segment's own palette, colors and sliders, so the row shows what picking this effect
    /// would actually do here rather than what it does with somebody else's colors.
    /// </param>
    /// <param name="pattern">
    /// The colors it repeats, when it repeats any: those are its colors then, and its own first slot
    /// is whatever was last left in it. That was black, and so was every stamp in the list.
    /// </param>
    public static WriteableBitmap? For(
        int effect,
        IReadOnlyList<string>? names,
        WledSegment like,
        WledPalette? palette,
        ControllerTiming timing,
        Appearance? pattern = null)
    {
        ArgumentNullException.ThrowIfNull(like);

        if (!_drawable || Pixels(effect, names, like, palette, timing, pattern) is not { } rows)
        {
            return null;
        }

        try
        {
            var image = new WriteableBitmap(
                new PixelSize(Width, Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);

            using (ILockedFramebuffer buffer = image.Lock())
            {
                // Row by row, because a locked framebuffer may pad its rows.
                for (int row = 0; row < Height; row++)
                {
                    Marshal.Copy(rows, row * Width, buffer.Address + (row * buffer.RowBytes), Width);
                }
            }

            return image;
        }
        catch (InvalidOperationException)
        {
            // Avalonia has no render interface, so there is nothing to make a bitmap with. Losing a
            // picture is not a reason to fail filling the list it was going in.
            _drawable = false;
            return null;
        }
    }

    /// <summary>
    /// The stamp's colours, one ARGB value per pixel, row by row - or null when the effect is not one
    /// the app can run. Apart from the bitmap so it can be checked without a screen to draw on.
    /// </summary>
    internal static int[]? Pixels(
        int effect,
        IReadOnlyList<string>? names,
        WledSegment like,
        WledPalette? palette,
        ControllerTiming timing,
        Appearance? pattern = null)
    {
        ArgumentNullException.ThrowIfNull(like);

        var wled = new WledSegment
        {
            Id = like.Id,
            Effect = effect,
            Palette = like.Palette,

            // WLED's own default, not this segment's. The stamps are for telling effects apart,
            // and a scene that happens to run slowly made Colorloop's stamp a still block of one
            // colour - the same effect looked different depending on which scene the list was
            // opened from. The palette and colours stay the segment's: those are what picking the
            // effect would actually show here.
            Speed = DefaultSpeed,
            Intensity = like.Intensity,
            Colors = like.Colors,
        };

        if (pattern is { Pattern.Count: > 0 })
        {
            var run = new Segment { Count = Leds };
            var look = new Appearance
            {
                Effect = effect, Speed = DefaultSpeed, Intensity = like.Intensity,
                Pattern = pattern.Pattern, PatternUse = pattern.PatternUse, PatternGap = pattern.PatternGap,
                PatternBackground = pattern.PatternBackground,
            };

            wled.Layers =
            [
                .. SceneResolver.Layered(run, look)
                    .Select(layer => new SegmentLayer(SplitGeometry.Covers(run, layer), layer)),
            ];
        }

        EffectSimulation? Start() => EffectLibrary.Simulate(
            wled, Leds, names, palette, timing.IntervalMilliseconds, timing.FrameTimeMilliseconds,
            correctsColors: timing.CorrectsColors);

        if (Start() is not { } sim)
        {
            return null;
        }

        int[] rows = Rows(sim, FrameStep);

        // An effect that changes the whole run together, slowly, looks the same in every one of
        // eighteen frames a thirtieth of a second apart: Colorloop at speed 28 came out as a solid
        // block of the palette's first colour, which says nothing about it at all. So when the rows
        // barely differ, it is drawn again over seconds rather than a fraction of one - and then the
        // stamp shows it walking down the palette. An effect that really does stand still stays a
        // solid block either way.
        if (AllAlike(rows) && Start() is { } slower)
        {
            rows = Rows(slower, SlowStep);
        }

        return rows;
    }

    /// <summary>The speed every stamp is drawn at: WLED's default for a new segment.</summary>
    private const byte DefaultSpeed = 128;

    /// <summary>Milliseconds between rows normally: about one frame, so motion along the run shows.</summary>
    private const int FrameStep = 33;

    /// <summary>
    /// Milliseconds between rows for an effect that changes the whole run at once: eighteen rows of
    /// this is nine seconds, enough for a colour loop at a low speed to get somewhere.
    /// </summary>
    private const int SlowStep = 500;

    /// <summary>
    /// True when no colour in the stamp differs from the one above it in the same column by more
    /// than a little - the stamp shows one instant however many rows it has.
    /// </summary>
    internal static bool AllAlike(int[] rows)
    {
        const int Little = 6;

        for (int i = Width; i < rows.Length; i++)
        {
            int a = rows[i], b = rows[i - Width];

            if (Math.Abs(((a >> 16) & 0xFF) - ((b >> 16) & 0xFF)) > Little ||
                Math.Abs(((a >> 8) & 0xFF) - ((b >> 8) & 0xFF)) > Little ||
                Math.Abs((a & 0xFF) - (b & 0xFF)) > Little)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The stamp's pixels: the run across, frames down, newest at the top.</summary>
    private static int[] Rows(EffectSimulation sim, int step)
    {
        var rows = new int[Width * Height];
        for (int row = Height - 1; row >= 0; row--)
        {
            // Advanced between rows, so the stamp shows motion rather than one instant eighteen
            // times. Newest at the top, the same way round as the preview.
            sim.Advance(step);

            RgbColor[] pixels = sim.Segment.Pixels;

            for (int column = 0; column < Width; column++)
            {
                // One LED, not a blend with the next: in a pattern the next one is usually dark.
                RgbColor pixel = Gamma.OnScreen(sim.Segment.AsWired(column * pixels.Length / Width));
                (int r, int g, int b) = (pixel.R, pixel.G, pixel.B);

                rows[(row * Width) + column] = r + g + b == 0
                    ? unchecked((int)Unlit)
                    : unchecked((int)(0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b));
            }
        }

        return rows;
    }
}
