using LedBalloon.Core.Effects;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.Core.Tests;

/// <summary>
/// A repeating pattern of colors along a run, each color twinkling on its own.
/// <para>
/// WLED has no such thing, so it is built from what WLED 0.15.3 does have: the run itself solid
/// black, and over it one segment per color with grouping 1 and spacing one less than the pattern's
/// length, starting at that color's place. Segments draw lowest id first and a spaced one never
/// touches its gaps, so the black shows between. New segments go on the end of WLED's list
/// whatever id is asked for, and a preset leaves unmentioned segments alone - so the layers are
/// numbered straight after the project's own, and every other scene on that controller clears them.
/// </para>
/// </summary>
[Collection(EngineCollection.Name)]
public class ARepeatingPatternIsLayeredTests
{
    private const string South = "south";
    private const string North = "north";

    [Fact]
    public void Each_color_is_a_spaced_segment_over_a_black_run()
    {
        (LedBalloonProject project, Scene pattern, _) = House();

        WledState state = SceneResolver.ResolveFor(project, pattern, South);

        WledSegment roof = state.Segments!.Single(s => s.Id == 1);

        // Glitter with Overlay ticked and no sparkles: what is left running if the power is switched
        // off and on, which thaws it, and it draws nothing over the colors.
        Assert.Equal((87, true, 0), (roof.Effect!.Value, roof.Option2!.Value, roof.Intensity!.Value));
        Assert.Equal(RgbColor.Black, roof.PrimaryColor);
        Assert.True(roof.On);

        WledSegment red = state.Segments!.Single(s => s.Id == 2);
        WledSegment green = state.Segments!.Single(s => s.Id == 3);

        Assert.Equal((11, 30, 1, 3), (red.Start!.Value, red.Stop!.Value, red.Grouping!.Value, red.Spacing!.Value));
        Assert.Equal(new RgbColor(255, 0, 0), red.PrimaryColor);
        Assert.Equal(74, red.Effect);
        Assert.Equal(13, green.Start);
        Assert.Equal(new RgbColor(0, 255, 0), green.PrimaryColor);
    }

    /// <summary>
    /// Found on South: with the run underneath left as a running Solid, the roofline stayed dark.
    /// WLED redraws Solid every frame, and Colortwinkles reads its last frame back from the very
    /// pixels the run had just painted black. An empty "i" paints it once and freezes it.
    /// </summary>
    [Fact]
    public void The_run_underneath_is_painted_once_and_frozen()
    {
        (LedBalloonProject project, Scene pattern, _) = House();

        WledSegment roof = SceneResolver.ResolveFor(project, pattern, South).Segments!.Single(s => s.Id == 1);

        Assert.Equal(false, roof.Frozen);
        Assert.NotNull(roof.Individual);
        Assert.Empty(roof.Individual!);
    }

    [Fact]
    public void Another_scene_thaws_the_run_the_pattern_froze()
    {
        (LedBalloonProject project, _, Scene plain) = House();

        WledSegment roof = SceneResolver.ResolveFor(project, plain, South).Segments!.Single(s => s.Id == 1);

        Assert.Equal(false, roof.Frozen);
        Assert.Equal(9, roof.Effect);
    }

    [Fact]
    public void Every_color_is_drawn_on_color_one_whatever_palette_the_scene_has()
    {
        (LedBalloonProject project, Scene pattern, _) = House();
        pattern.Segments["roof"].Palette = 11; // Rainbow

        WledState state = SceneResolver.ResolveFor(project, pattern, South);

        Assert.All(state.Segments!.Where(s => s.Id >= 2), layer => Assert.Equal(SceneResolver.ColorOnePalette, layer.Palette));
    }

    [Fact]
    public void Every_other_scene_on_that_controller_clears_the_layers()
    {
        (LedBalloonProject project, _, Scene plain) = House();

        WledState state = SceneResolver.ResolveFor(project, plain, South);

        Assert.Equal([0, 0], state.Segments!.Where(s => s.Id >= 2).Select(s => s.Stop!.Value));
        Assert.Equal(4, state.Segments!.Count);
    }

    [Fact]
    public void A_controller_with_no_pattern_anywhere_is_left_as_it_was()
    {
        (LedBalloonProject project, Scene pattern, _) = House();

        WledState state = SceneResolver.ResolveFor(project, pattern, North);

        Assert.Single(state.Segments!);
    }

    [Fact]
    public void A_reversed_run_counts_the_pattern_from_its_far_end()
    {
        (LedBalloonProject project, Scene pattern, _) = House();
        project.Segments.Single(s => s.Id == "roof").Reverse = true;

        WledState state = SceneResolver.ResolveFor(project, pattern, South);

        // Counted from the end its effects start from, whichever end of the strip that is.
        WledSegment red = state.Segments!.Single(s => s.Id == 2);
        Segment roof = project.Segments.Single(s => s.Id == "roof");
        Assert.Equal([1, 5, 9, 13, 17], SplitGeometry.Covers(roof, red).SelectMany(leds => leds));
        Assert.Equal((12, 29, true), (red.Start!.Value, red.Stop!.Value, red.Reverse!.Value));
    }

    /// <summary>
    /// Found on South, whose roofline is reversed: five colors twinkled as one. WLED reads a reversed
    /// segment's LED back from a different place than it draws it, unless the range ends on an LED
    /// that is used, so each color was fading its neighbor's light instead of its own.
    /// </summary>
    [Theory]
    [InlineData(285, 2, 1)]
    [InlineData(285, 1, 2)]
    [InlineData(300, 2, 1)]
    [InlineData(41, 3, 0)]
    [InlineData(43, 4, 2)]
    public void A_reversed_run_reads_back_the_leds_it_drew(int count, int use, int gap)
    {
        var run = new Segment { Start = 25, Count = count, Reverse = true };
        var look = new Appearance
        {
            Effect = 74, Pattern = ["#FF0000", "#00FF00", "#0000FF", "#FFFF00", "#FFAA02"],
            PatternUse = use, PatternGap = gap, PatternBackground = "#B7BBB8",
        };

        IReadOnlyList<WledSegment> drawn = SceneResolver.Layered(run, look);

        // Not an LED lost to it.
        Assert.Equal(
            Enumerable.Range(0, count),
            drawn.SelectMany(wled => SplitGeometry.Covers(run, wled)).SelectMany(leds => leds).Order());

        foreach (WledSegment wled in drawn)
        {
            int[][] covers = SplitGeometry.Covers(run, wled);

            for (int i = 0; i < covers.Length; i++)
            {
                // Segment::getPixelColor, which is not the mirror image of setPixelColor.
                int wire = wled.Start!.Value + ((covers.Length - 1 - i) * (wled.Grouping!.Value + wled.Spacing!.Value));

                Assert.Contains(run.StopExclusive - 1 - wire, covers[i]);
            }
        }
    }

    /// <summary>Saying an old pattern the new way must not change a single thing that is sent.</summary>
    [Theory]
    [InlineData("#000000,#FF0000,#000000,#00FF00", 2, 1)]
    [InlineData("#000000,#000000,#FF0000,#000000,#000000,#FF0000", 2, 2)]
    [InlineData("#FF0000,#000000,#00FF00,#000000", 4, 0)]
    [InlineData("#000000,#FF0000,#00FF00", 3, 0)]
    [InlineData("#FF0000,#FF0000,#00FF00", 3, 0)]
    [InlineData("#000000,#000000", 2, 0)]
    public void Tidying_an_old_pattern_lights_the_same_leds(string old, int colors, int gap)
    {
        var run = new Segment { Count = 41, Reverse = true };
        var look = new Appearance { Effect = 74, Pattern = [.. old.Split(',')] };

        string before = Sent();
        look.TidyPattern();

        Assert.Equal((colors, 1, gap), (look.Pattern!.Count, look.PatternUse!.Value, look.PatternGap!.Value));
        Assert.Equal(before, Sent());

        string Sent() => System.Text.Json.JsonSerializer.Serialize(
            new WledState { Segments = [.. SceneResolver.Layered(run, look)] },
            LedBalloon.Core.Json.WledJson.Default.WledState);
    }

    /// <summary>WLED keeps the skip in a byte; past it the colors would drift out of step.</summary>
    [Fact]
    public void A_gap_too_wide_for_wled_is_narrowed_for_every_color_alike()
    {
        var look = new Appearance { Pattern = ["#FF0000", "#00FF00", "#0000FF"], PatternUse = 5, PatternGap = 200 };

        IReadOnlyList<WledSegment> drawn = SceneResolver.Layered(new Segment { Count = 300 }, look);

        Assert.All(drawn, s => Assert.Equal((5, 253), (s.Grouping!.Value, s.Spacing!.Value)));
        Assert.Equal([81, 167, 253], drawn.Select(s => s.Start!.Value));
    }

    /// <summary>On the gaps and nowhere else, so it cannot wipe the pixels a twinkle reads back.</summary>
    [Theory]
    [InlineData(false, 1, 1)]
    [InlineData(true, 1, 1)]
    [InlineData(false, 2, 3)]
    [InlineData(true, 2, 3)]
    public void A_background_lights_exactly_the_leds_between(bool reverse, int use, int gap)
    {
        var run = new Segment { Start = 25, Count = 41, Reverse = reverse };
        var look = new Appearance
        {
            Effect = 74, Brightness = 90, Pattern = ["#FF0000", "#00FF00"],
            PatternUse = use, PatternGap = gap, PatternBackground = "#000040",
        };

        IReadOnlyList<WledSegment> drawn = SceneResolver.Layered(run, look);

        Assert.Equal(3, drawn.Count);
        Assert.Equal((0, (byte)90, new RgbColor(0, 0, 64)), (drawn[2].Effect!.Value, drawn[2].Brightness!.Value, drawn[2].PrimaryColor));
        Assert.Equal(
            Enumerable.Range(0, 41).Where(led => led % (use + gap) < gap),
            SplitGeometry.Covers(run, drawn[2]).SelectMany(leds => leds).Order());
        Assert.Equal(
            Enumerable.Range(0, 41),
            drawn.SelectMany(wled => SplitGeometry.Covers(run, wled)).SelectMany(leds => leds).Order());
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("#000000", 1)]
    [InlineData("#0000FF", 0)]
    public void No_background_takes_no_segment(string? background, int gap)
    {
        var look = new Appearance { Pattern = ["#FF0000", "#00FF00"], PatternUse = 1, PatternGap = gap, PatternBackground = background };

        Assert.Equal(2, SceneResolver.Layered(new Segment { Count = 41 }, look).Count);
    }

    /// <summary>The whole way through the engine: the twinkles still come and go beside it.</summary>
    [Fact]
    public void Colors_still_twinkle_beside_a_background()
    {
        var run = new Segment { Count = 60 };
        var look = new Appearance
        {
            On = true, Effect = 0, Speed = 180, Intensity = 200, Pattern = ["#FF0000"],
            PatternUse = 1, PatternGap = 1, PatternBackground = "#0000FF",
        };
        var wled = new WledSegment { Start = 0, Stop = 60 };
        SceneResolver.Wear(wled, run, look);

        foreach (SegmentLayer layer in wled.Layers!.Take(1))
        {
            layer.Look.Effect = 1;
        }

        if (EffectLibrary.Simulate(wled, 60, ["Solid", "Colortwinkles"], null) is not { } simulation)
        {
            Assert.False(EffectLibrary.UsingEngine);
            return;
        }

        bool lit = false;
        for (int i = 0; i < 100; i++)
        {
            simulation.Advance(40);
            RgbColor[] pixels = simulation.Segment.Pixels;
            lit |= pixels.Where((_, led) => led % 2 == 1).Any(color => color.R > 0);
            Assert.All(pixels.Where((_, led) => led % 2 == 0), color => Assert.Equal(new RgbColor(0, 0, 255), color));
        }

        Assert.True(lit);
    }

    [Fact]
    public void The_background_is_part_of_the_look()
    {
        var look = new Appearance { Pattern = ["#FF0000"], PatternGap = 1, PatternBackground = "#0000FF" };
        var copy = new Appearance();
        look.CopyTo(copy);
        Assert.True(copy.Matches(look));

        copy.PatternBackground = "#00FF00";
        Assert.False(copy.Matches(look));

        copy.ClearPattern();
        Assert.Null(copy.PatternBackground);
    }

    [Fact]
    public void The_preset_carries_the_layers()
    {
        (LedBalloonProject project, Scene pattern, _) = House();

        WledPreset preset = ScenePublisher.BuildFor(project, pattern, South);

        Assert.Contains(preset.Segments!, s => s.Id == 3 && s.Spacing == 3);
    }

    [Fact]
    public void The_preview_lights_only_the_pattern_positions()
    {
        (LedBalloonProject project, Scene pattern, _) = House();
        pattern.Segments["roof"].Effect = 0;
        pattern.Segments["roof"].Palette = 0;

        WledSegment roof = SceneResolver.ResolveFor(project, pattern, South).Segments!.Single(s => s.Id == 1);

        EffectSimulation? simulation = EffectLibrary.Simulate(roof, 20, ["Solid"], null);
        if (simulation is null)
        {
            // The native engine is not beside this build; there is nothing to draw with.
            Assert.False(EffectLibrary.UsingEngine);
            return;
        }

        RgbColor[] pixels = simulation.Segment.Pixels;
        Assert.Equal(RgbColor.Black, pixels[0]);
        Assert.Equal(new RgbColor(255, 0, 0), pixels[1]);
        Assert.Equal(RgbColor.Black, pixels[2]);
        Assert.Equal(new RgbColor(0, 255, 0), pixels[3]);
        Assert.Equal(new RgbColor(255, 0, 0), pixels[5]);
    }

    private static (LedBalloonProject Project, Scene Pattern, Scene Plain) House()
    {
        var project = new LedBalloonProject
        {
            Controllers =
            [
                new ControllerRef { Key = South, Name = "South" },
                new ControllerRef { Key = North, Name = "North" },
            ],
            Segments =
            [
                new Segment { Id = "porch", Name = "Porch", ControllerKey = South, Output = 1, Count = 10, SegmentId = 0 },
                new Segment { Id = "roof", Name = "Roofline", ControllerKey = South, Output = 1, Count = 20, SegmentId = 1 },
                new Segment { Id = "rail", Name = "Rail", ControllerKey = North, Output = 1, Count = 7, SegmentId = 0 },
            ],
        };
        project.Reflow(South);

        var pattern = new Scene { Name = "Pattern", On = true };
        pattern.Segments["roof"] = new SceneEntry
        {
            Effect = 74,
            Palette = 2,
            Pattern = ["#000000", "#FF0000", "#000000", "#00FF00"],
        };

        var plain = new Scene { Name = "Plain", On = true };
        plain.Segments["roof"] = new SceneEntry { Effect = 9 };

        project.Scenes.Add(pattern);
        project.Scenes.Add(plain);

        return (project, pattern, plain);
    }
}
