using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.Core.Tests;

/// <summary>
/// A brightness of zero reaches the controller as "off", never as <c>on:true, bri:0</c>.
/// <para>
/// WLED reads that pair as "switch on at the last brightness", and the same inside a segment: bri 0
/// switches it off and the on:true beside it switches it straight back on at the opacity it had.
/// Applying the Off scene left South at 128 with all three segments running, the cards beside the
/// photo saying "off" and the photo - which shows the house once a scene is on it - showing lights.
/// </para>
/// </summary>
public class AdarkSceneIsSentAsOffTests
{
    private const string South = "704bca414644";
    private const string North = "20e7c86a1be8";

    [Fact]
    public void A_controller_at_zero_is_switched_off_with_no_brightness()
    {
        WledState state = SceneResolver.ResolveFor(House(), Off(), South);

        Assert.False(state.On);
        Assert.Null(state.Brightness);
    }

    [Fact]
    public void And_so_is_a_segment_at_zero()
    {
        WledSegment porch = Assert.Single(SceneResolver.ResolveFor(House(), Off(), South).Segments!);

        Assert.False(porch.On);
        Assert.Null(porch.Brightness);
    }

    [Fact]
    public void And_the_preset_that_the_timers_recall_says_the_same()
    {
        WledPreset preset = ScenePublisher.BuildFor(House(), Off(), South);

        Assert.False(preset.On);
        Assert.Null(preset.Brightness);
    }

    [Fact]
    public void A_scene_with_any_light_in_it_is_still_on()
    {
        Scene scene = Off();
        scene.SetBrightnessOn(South, 1);
        scene.Segments["porch"].Brightness = 1;

        WledState state = SceneResolver.ResolveFor(House(), scene, South);

        Assert.True(state.On);
        Assert.Equal((byte)1, state.Brightness);
        Assert.True(state.Segments![0].On);
        Assert.True(ScenePublisher.BuildFor(House(), scene, South).On);
    }

    [Fact]
    public void And_a_controller_it_says_nothing_about_is_still_left_alone()
    {
        WledState state = SceneResolver.ResolveFor(House(), Off(), North);

        Assert.Null(state.On);
        Assert.Null(state.Brightness);
    }

    /// <summary>South's Off, as it was adopted from the preset: everything running, at zero.</summary>
    private static Scene Off()
    {
        var scene = new Scene { Name = "Off", UnlistedSegmentsOff = false };
        scene.SetBrightnessOn(South, 0);
        scene.Segments["porch"] = new SceneEntry { On = true, Brightness = 0, Effect = 68, Palette = 12 };
        return scene;
    }

    private static LedBalloonProject House() => new()
    {
        Controllers =
        [
            new ControllerRef { Key = South, Name = "South" },
            new ControllerRef { Key = North, Name = "North" },
        ],
        Segments =
        [
            new Segment { Id = "porch", Name = "Porch", ControllerKey = South, Output = 1, Count = 5 },
            new Segment { Id = "eaves", Name = "Eaves", ControllerKey = North, Output = 1, Count = 40 },
        ],
    };
}
