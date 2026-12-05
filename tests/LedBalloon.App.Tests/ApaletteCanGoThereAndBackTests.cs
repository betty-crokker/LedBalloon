using LedBalloon.App.ViewModels;
using LedBalloon.Core;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// A palette can be made to end where it starts - evenly, as the controller will actually hold it -
/// and the palette a segment wears can be edited from the segment.
/// <para>
/// Colorloop walks through a palette and starts again, so Icicles went white and then blue again in
/// an instant. Mirroring it into nine stops took the edge away on paper and not on the house: WLED
/// keeps sixteen colours, squeezes a file with fewer stops into them lopsidedly, and North held a
/// climb to white over three steps and a drop from it in one. Sixteen stops, one per step, are held
/// exactly as written.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class ApaletteCanGoThereAndBackTests(UiThreadFixture ui)
{
    private static readonly PaletteStop[] Icicles =
    [
        new(0, new RgbColor(0, 38, 255)),
        new(55, new RgbColor(3, 100, 255)),
        new(118, new RgbColor(23, 199, 255)),
        new(181, new RgbColor(100, 235, 255)),
        new(255, new RgbColor(255, 255, 255)),
    ];

    /// <summary>What the first "Make it loop" wrote, and what is on North and North Lower now.</summary>
    private static readonly PaletteStop[] NineStopMirror =
    [
        new(0, new RgbColor(0, 38, 255)), new(28, new RgbColor(3, 100, 255)), new(59, new RgbColor(23, 199, 255)),
        new(91, new RgbColor(100, 235, 255)), new(128, new RgbColor(255, 255, 255)), new(164, new RgbColor(100, 235, 255)),
        new(196, new RgbColor(23, 199, 255)), new(227, new RgbColor(3, 100, 255)), new(255, new RgbColor(0, 38, 255)),
    ];

    private static readonly RgbColor White = new(255, 255, 255);

    [Fact]
    public void The_old_nine_stop_mirror_is_lopsided_on_the_controller()
    {
        RgbColor[] held = AsTheControllerHoldsIt(NineStopMirror);

        // What North reported: white at steps 8 and 9, then straight back down at 10 - one step
        // down from white against two up to it.
        Assert.Equal(White, held[8]);
        Assert.Equal(White, held[9]);
        Assert.NotEqual(held[7], held[10]);
    }

    [Fact]
    public void Looping_icicles_is_even_both_ways_on_the_controller()
    {
        IReadOnlyList<PaletteStop> looped = PaletteEditorViewModel.Looped(new WledPalette { Stops = Icicles });

        Assert.Equal(16, looped.Count);
        Assert.Equal(255, looped[^1].Position);

        RgbColor[] held = AsTheControllerHoldsIt(looped);

        // Each stop is exactly one of the controller's colours.
        Assert.Equal(looped.Select(s => s.Color), held);

        // Turning at white halfway, and the way back the way there in reverse - counting the step
        // from the last colour round to the first, which is how every looping effect goes.
        Assert.Equal(White, held[8]);
        Assert.Equal(new RgbColor(0, 38, 255), held[0]);

        for (int step = 1; step < 8; step++)
        {
            Assert.Equal(held[step], held[16 - step]);
        }
    }

    [Fact]
    public void One_that_already_loops_is_spread_evenly_and_not_mirrored_again()
    {
        IReadOnlyList<PaletteStop> looped = PaletteEditorViewModel.Looped(new WledPalette { Stops = NineStopMirror });

        RgbColor[] held = AsTheControllerHoldsIt(looped);

        // One white in the middle, not two: mirroring it again would have made blue-white-blue-white-blue.
        Assert.Equal(1, held.Count(c => c.R > 240));
        Assert.True(held[8].R > 240);
    }

    [Fact]
    public void The_editor_opens_on_the_segments_palette_and_loops_it() => ui.Run(async () =>
    {
        var project = new LedBalloonProject();
        project.Palettes.Add(new HousePalette { Id = 1000, Name = "Fireworks", Gradient = [new(0, default), new(255, new RgbColor(255, 0, 0))] });
        project.Palettes.Add(new HousePalette { Id = 1001, Name = "Icicles", Gradient = Icicles });

        var editor = new PaletteEditorViewModel(project) { OpenOn = 1001 };
        await editor.LoadAsync();

        Assert.Equal("Icicles", editor.Name);

        editor.MakeItLoopCommand.Execute(null);

        // Icicles' own colours, looped - not sixteen whites, which is what came of reading the
        // gradient after the rows had been cleared. The first and last matched then too.
        Assert.Equal(PaletteEditorViewModel.Looped(new WledPalette { Stops = Icicles }), editor.Edited.Stops);
        Assert.Equal(new RgbColor(0, 38, 255), editor.Edited.Stops[0].Color);
        Assert.Equal(White, editor.Edited.Stops[8].Color);
    });

    [Fact]
    public void A_house_palette_on_a_segment_can_be_edited_from_it() => ui.Run(() =>
    {
        string preferences = Path.Combine(Path.GetTempPath(), $"ledballoon-loop-{Guid.NewGuid():N}.json");
        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(preferences));

        app.Project.Palettes.Add(new HousePalette { Id = 1001, Name = "Icicles", Gradient = Icicles });
        app.SegmentPalettes.Add(new PaletteOption(1001, "Icicles", null));
        app.SegmentPaletteChoice = app.SegmentPalettes[0];

        Assert.True(app.SegmentPaletteIsCustom);
        return Task.CompletedTask;
    });

    /// <summary>
    /// The sixteen colours WLED keeps for a palette file, worked out the way it does: FastLED's
    /// <c>loadDynamicGradientPalette</c> and <c>fill_gradient_RGB</c>, transcribed. Gamma is left
    /// out - it is applied to every stop alike, so it changes no shape this is checking.
    /// </summary>
    private static RgbColor[] AsTheControllerHoldsIt(IReadOnlyList<PaletteStop> stops)
    {
        var entries = new RgbColor[16];
        int count = stops.Count;
        int lastSlotUsed = -1;

        int indexStart = 0;
        RgbColor rgbStart = stops[0].Color;

        for (int next = 1; indexStart < 255 && next < stops.Count; next++)
        {
            int indexEnd = stops[next].Position;
            RgbColor rgbEnd = stops[next].Color;

            int istart8 = indexStart / 16;
            int iend8 = indexEnd / 16;

            if (count < 16)
            {
                if (istart8 <= lastSlotUsed && lastSlotUsed < 15)
                {
                    istart8 = lastSlotUsed + 1;

                    if (iend8 < istart8)
                    {
                        iend8 = istart8;
                    }
                }

                lastSlotUsed = iend8;
            }

            FillGradient(entries, istart8, rgbStart, iend8, rgbEnd);

            indexStart = indexEnd;
            rgbStart = rgbEnd;
        }

        return entries;
    }

    private static void FillGradient(RgbColor[] leds, int startPos, RgbColor start, int endPos, RgbColor end)
    {
        if (endPos < startPos)
        {
            (startPos, endPos) = (endPos, startPos);
            (start, end) = (end, start);
        }

        int divisor = endPos - startPos == 0 ? 1 : endPos - startPos;

        int rDelta = ((end.R - start.R) << 7) / divisor * 2;
        int gDelta = ((end.G - start.G) << 7) / divisor * 2;
        int bDelta = ((end.B - start.B) << 7) / divisor * 2;

        int r = start.R << 8, g = start.G << 8, b = start.B << 8;

        for (int i = startPos; i <= endPos && i < 16; i++)
        {
            leds[i] = new RgbColor((byte)(r >> 8), (byte)(g >> 8), (byte)(b >> 8));
            r += rDelta;
            g += gDelta;
            b += bDelta;
        }
    }
}
