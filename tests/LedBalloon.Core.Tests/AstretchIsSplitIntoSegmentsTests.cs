using System.Text.Json;
using LedBalloon.Core.Effects;
using LedBalloon.Core.Json;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.Core.Tests;

/// <summary>
/// A scene cutting one stretch into several WLED segments: where each one lands, what the controller
/// is told, and what the preview makes of it.
/// </summary>
[Collection(EngineCollection.Name)]
public class AstretchIsSplitIntoSegmentsTests
{
    private const string South = "south";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Halves_meet_in_the_middle_whichever_way_the_strip_runs(bool reversed)
    {
        Segment roof = Roof(reversed);

        Assert.Equal(Enumerable.Range(0, 10), Lights(roof, new SplitSegment { First = 1, Last = 10 }));
        Assert.Equal(Enumerable.Range(10, 10), Lights(roof, new SplitSegment { First = 11 }));

        // The first half of the effect's path is the high end of a strip wired backwards.
        WledSegment first = SplitGeometry.Place(roof, new SplitSegment { First = 1, Last = 10 })!;
        Assert.Equal(reversed ? (20, 30, true) : (10, 20, false), (first.Start!.Value, first.Stop!.Value, first.Reverse!.Value));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Every_other_led_is_the_same_leds_run_either_way(bool reversed, bool backwards)
    {
        Segment roof = Roof(reversed);

        int[] odd = Lights(roof, new SplitSegment { First = 1, Skip = 1, Backwards = backwards });
        int[] even = Lights(roof, new SplitSegment { First = 2, Skip = 1, Backwards = backwards });

        Assert.Equal([0, 2, 4, 6, 8, 10, 12, 14, 16, 18], odd.Order());
        Assert.Equal([1, 3, 5, 7, 9, 11, 13, 15, 17, 19], even.Order());

        // And the effect starts from the end it was asked to.
        Assert.Equal(backwards ? 18 : 0, odd[0]);
    }

    [Fact]
    public void Use_some_then_skip_some()
    {
        Assert.Equal([0, 1, 5, 6, 10, 11, 15, 16], Lights(Roof(false), new SplitSegment { Use = 2, Skip = 3 }));
        Assert.Equal([0, 1, 5, 6, 10, 11, 15, 16], Lights(Roof(true), new SplitSegment { Use = 2, Skip = 3 }).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Mirrored_the_first_pixel_is_at_both_ends(bool reversed)
    {
        Segment roof = Roof(reversed);
        int[][] covers = SplitGeometry.Covers(roof, SplitGeometry.Place(roof, new SplitSegment { Mirror = true })!);

        Assert.Equal(10, covers.Length);
        Assert.Equal([0, 19], covers[0].Order());
        Assert.Equal([9, 10], covers[9].Order());

        covers = SplitGeometry.Covers(
            roof, SplitGeometry.Place(roof, new SplitSegment { Mirror = true, Backwards = true })!);
        Assert.Equal([9, 10], covers[0].Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_shift_moves_it_along_and_round(bool reversed)
    {
        int[] lights = Lights(Roof(reversed), new SplitSegment { Last = 10, Shift = 3 });

        Assert.Equal([3, 4, 5, 6, 7, 8, 9, 0, 1, 2], lights);
    }

    [Fact]
    public void A_range_past_the_end_of_a_shortened_stretch_is_cut_or_dropped()
    {
        Assert.Equal([17, 18, 19], Lights(Roof(false), new SplitSegment { First = 18, Last = 50 }));
        Assert.Null(SplitGeometry.Place(Roof(false), new SplitSegment { First = 21 }));
    }

    /// <summary>What a controller reports has to come back as the split that put it there.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Read_back_from_a_controller_it_is_the_same_split(bool reversed)
    {
        Segment roof = Roof(reversed);

        foreach (SplitSegment part in (SplitSegment[])
        [
            new() { First = 3, Last = 12 },
            new() { First = 2, Skip = 1 },
            new() { First = 2, Skip = 1, Backwards = true },
            new() { Use = 2, Skip = 3, Last = 18 },
            new() { Mirror = true, Last = 10 },
            new() { Shift = 4, Last = 15 },
        ])
        {
            WledSegment placed = SplitGeometry.Place(roof, part)!;
            SplitSegment read = SplitGeometry.Read(roof, placed);

            Assert.Equal(
                SplitGeometry.Covers(roof, placed).Select(leds => string.Join(',', leds)),
                SplitGeometry.Covers(roof, SplitGeometry.Place(roof, read)!).Select(leds => string.Join(',', leds)));
        }
    }

    [Fact]
    public void Each_one_is_a_segment_over_a_still_black_one_and_says_everything()
    {
        (LedBalloonProject project, Scene split, _) = House();

        List<WledSegment> sent = SceneResolver.ResolveFor(project, split, South).Segments!;

        WledSegment floor = sent.Single(s => s.Id == 1);
        Assert.Empty(floor.Individual!);
        Assert.Equal(false, floor.Frozen);

        WledSegment first = sent.Single(s => s.Id == 2);
        WledSegment second = sent.Single(s => s.Id == 3);
        Assert.Equal((10, 20), (first.Start!.Value, first.Stop!.Value));
        Assert.Equal((20, 30), (second.Start!.Value, second.Stop!.Value));

        // Nothing left to whatever the last scene had in that number.
        Assert.All([first, second], s =>
        {
            Assert.NotNull(s.Brightness);
            Assert.NotNull(s.Reverse);
            Assert.NotNull(s.Mirror);
            Assert.NotNull(s.Offset);
            Assert.NotNull(s.Grouping);
            Assert.NotNull(s.Spacing);
            Assert.NotNull(s.Speed);
            Assert.NotNull(s.Option2);
            Assert.Equal(false, s.Frozen);
        });
    }

    [Fact]
    public void Every_other_scene_clears_them_and_thaws_the_stretch()
    {
        (LedBalloonProject project, _, Scene plain) = House();

        List<WledSegment> sent = SceneResolver.ResolveFor(project, plain, South).Segments!;

        Assert.Equal([0, 0], sent.Where(s => s.Id >= 2).Select(s => s.Stop!.Value));
        WledSegment roof = sent.Single(s => s.Id == 1);
        Assert.Equal((9, false, false), (roof.Effect!.Value, roof.Frozen!.Value, roof.Option2!.Value));
    }

    [Fact]
    public void A_scene_that_leaves_the_controller_alone_does_not_clear_them()
    {
        (LedBalloonProject project, _, _) = House();
        var elsewhere = new Scene { Name = "Elsewhere" };
        project.Scenes.Add(elsewhere);
        elsewhere.UnlistedSegmentsOff = false;

        Assert.DoesNotContain(SceneResolver.ResolveFor(project, elsewhere, South).Segments!, s => s.Stop == 0);
    }

    [Fact]
    public void Where_they_overlap_the_later_one_is_on_top_and_the_rest_is_dark()
    {
        (LedBalloonProject project, Scene split, _) = House();
        split.Segments["roof"].Split =
        [
            new SplitSegment { First = 1, Last = 10, Effect = 0, PrimaryHex = "#FF0000" },
            new SplitSegment { First = 6, Last = 12, Effect = 0, PrimaryHex = "#0000FF" },
        ];

        if (Draw(project, split, ["Solid"]) is not { } pixels)
        {
            return;
        }

        Assert.All(pixels[..5], p => Assert.Equal(new RgbColor(255, 0, 0), p));
        Assert.All(pixels[5..12], p => Assert.Equal(new RgbColor(0, 0, 255), p));
        Assert.All(pixels[12..], p => Assert.Equal(RgbColor.Black, p));
    }

    /// <summary>What happened on South, and what the warning in the editor is about.</summary>
    [Fact]
    public void An_effect_that_builds_on_itself_goes_dark_over_another_in_the_preview_too()
    {
        if (!EffectLibrary.UsingEngine)
        {
            return;
        }

        Assert.True(EffectLibrary.BuildsOnItself("Colortwinkles"));
        Assert.False(EffectLibrary.BuildsOnItself("Solid"));
        Assert.False(EffectLibrary.BuildsOnItself("Rainbow"));

        (LedBalloonProject project, Scene split, _) = House();
        var twinkles = new SplitSegment { Effect = 1, Palette = 2, PrimaryHex = "#FF0000", Intensity = 255 };
        split.Segments["roof"].Split = [twinkles];
        int alone = Draw(project, split, ["Solid", "Colortwinkles"])!.Sum(p => p.R);

        split.Segments["roof"].Split = [new SplitSegment { Effect = 0, PrimaryHex = "#000000" }, twinkles];
        int over = Draw(project, split, ["Solid", "Colortwinkles"])!.Sum(p => p.R);

        Assert.True(over < alone / 2, $"{over} over a Solid, {alone} alone");
    }

    /// <summary>Reversed in the engine and again on the way out, it came out the wrong way round.</summary>
    [Fact]
    public void A_stretch_wired_backwards_is_drawn_backwards_once()
    {
        if (EffectLibrary.Find("Solid Pattern") is not { } effect)
        {
            return;
        }

        var forwards = new EffectSegment(10) { Speed = 1, Intensity = 255, Colors = [RgbColor.White, RgbColor.Black, RgbColor.Black] };
        var backwards = new EffectSegment(10) { Speed = 1, Intensity = 255, Colors = forwards.Colors, Reverse = true };
        forwards.Draw(effect, 1000);
        backwards.Draw(effect, 1000);

        Assert.Equal(forwards.Pixels, backwards.Pixels);
        Assert.NotEqual(forwards.AsWired(0), backwards.AsWired(0));
    }

    [Fact]
    public void Writing_down_the_house_finds_the_split_again()
    {
        (LedBalloonProject project, Scene split, _) = House();
        WledState shown = SceneResolver.ResolveFor(project, split, South);

        Scene captured = SceneResolver.Capture(
            project, new Dictionary<string, WledState> { [South] = shown }, "Again");

        List<SplitSegment> again = captured.Segments["roof"].Split!;
        Assert.Equal(2, again.Count);
        Assert.Equal((1, 10), (again[0].First, again[0].Last));
        Assert.Equal((11, null), (again[1].First, again[1].Last));
        Assert.Equal((74, 9), (again[0].Effect, again[1].Effect));
        Assert.Null(captured.Segments["porch"].Split);

        Assert.True(SceneResolver.IsShowing(project, South, shown.Segments!.Single(s => s.Id == 1), shown.Segments!));
    }

    [Fact]
    public void It_is_saved_with_the_scene()
    {
        (_, Scene split, _) = House();
        split.Segments["roof"].Split![0].Skip = 2;

        string json = JsonSerializer.Serialize(split, WledJson.Default.Scene);
        Scene back = JsonSerializer.Deserialize(json, WledJson.Default.Scene)!;

        Assert.True(back.Segments["roof"].Matches(split.Segments["roof"]));
        back.Segments["roof"].Split![0].Skip = 0;
        Assert.False(back.Segments["roof"].Matches(split.Segments["roof"]));

        // A copy is a copy all the way down, or Cancel would have nothing to go back to.
        Scene copy = split.Clone();
        copy.Segments["roof"].Split![0].First = 5;
        Assert.Equal(1, split.Segments["roof"].Split![0].First);
    }

    private static int[] Lights(Segment run, SplitSegment part) =>
        [.. SplitGeometry.Covers(run, SplitGeometry.Place(run, part)!).SelectMany(leds => leds)];

    private static RgbColor[]? Draw(LedBalloonProject project, Scene scene, string[] effects)
    {
        WledSegment roof = SceneResolver.ResolveFor(project, scene, South).Segments!.Single(s => s.Id == 1);
        return EffectLibrary.Simulate(roof, 20, effects, null) is { } running ? Run(running) : null;

        static RgbColor[] Run(EffectSimulation running)
        {
            running.Prime(100);
            return running.Segment.Pixels;
        }
    }

    private static Segment Roof(bool reversed) =>
        new() { Id = "roof", ControllerKey = South, Start = 10, Count = 20, Reverse = reversed };

    private static (LedBalloonProject Project, Scene Split, Scene Plain) House()
    {
        var project = new LedBalloonProject
        {
            Controllers = [new ControllerRef { Key = South, Name = "South" }],
            Segments =
            [
                new Segment { Id = "porch", Name = "Porch", ControllerKey = South, Output = 1, Count = 10, SegmentId = 0 },
                new Segment { Id = "roof", Name = "Roofline", ControllerKey = South, Output = 1, Count = 20, SegmentId = 1 },
            ],
        };
        project.Reflow(South);

        var split = new Scene { Name = "Split", On = true };
        split.Segments["porch"] = new SceneEntry { Effect = 0, PrimaryHex = "#FFFFFF" };
        split.Segments["roof"] = new SceneEntry
        {
            Split =
            [
                new SplitSegment { First = 1, Last = 10, Effect = 74, Palette = 11 },
                new SplitSegment { First = 11, Effect = 9 },
            ],
        };

        var plain = new Scene { Name = "Plain", On = true };
        plain.Segments["roof"] = new SceneEntry { Effect = 9 };

        project.Scenes.Add(split);
        project.Scenes.Add(plain);

        return (project, split, plain);
    }
}
