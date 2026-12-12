using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.Core.Tests;

/// <summary>
/// A run with its own color per LED, as a preset.
/// <para>
/// WLED 0.15.3 applies a segment's <c>i</c> array whenever a preset carrying one is recalled, and
/// freezes the run so no effect draws over it. So the preset has to carry the colors - a timer
/// firing it is the usual way it comes on - and every other scene touching that run has to thaw
/// it, or the bulbs go on showing the last scene's colors under Christmas.
/// </para>
/// </summary>
public class OwnColorsPerLedAreWrittenAndThawedTests
{
    private const string North = "north";

    [Fact]
    public void The_preset_carries_the_colors_on_a_still_run()
    {
        (LedBalloonProject project, Scene party, _) = House();

        WledSegment rail = Rail(ScenePublisher.BuildFor(project, party, North));

        Assert.NotNull(rail.Individual);
        Assert.Equal(["FF0000", "000000", "00FF00"], rail.Individual!);
        Assert.Equal(0, rail.Effect);
        Assert.False(rail.Frozen);
    }

    [Fact]
    public void Every_other_scene_thaws_the_run()
    {
        (LedBalloonProject project, _, Scene christmas) = House();

        WledSegment rail = Rail(ScenePublisher.BuildFor(project, christmas, North));

        Assert.Null(rail.Individual);
        Assert.False(rail.Frozen);
    }

    [Fact]
    public void A_run_that_never_has_them_is_left_as_it_was_published()
    {
        (LedBalloonProject project, _, Scene christmas) = House();

        WledSegment roof = ScenePublisher.BuildFor(project, christmas, North).Segments!.Single(s => s.Id == 1);

        Assert.Null(roof.Frozen);
    }

    [Fact]
    public void An_edit_with_colors_is_absorbed_and_a_thaw_takes_them_away()
    {
        var entry = new SceneEntry { Effect = 9 };

        SceneResolver.Absorb(entry, new WledSegment { Individual = ["ff0000", "0000FF"] });
        Assert.Equal(["#FF0000", "#0000FF"], entry.Pixels);

        SceneResolver.Absorb(entry, new WledSegment { Frozen = false, Effect = 0 });
        Assert.Null(entry.Pixels);
    }

    [Fact]
    public void A_preset_read_back_keeps_them()
    {
        SceneEntry entry = SceneResolver.Describe(new WledSegment { Effect = 0, Individual = ["00FF00"] });

        Assert.Equal(["#00FF00"], entry.Pixels);
    }

    private static WledSegment Rail(WledPreset preset) => preset.Segments!.Single(s => s.Id == 0);

    private static (LedBalloonProject Project, Scene Party, Scene Christmas) House()
    {
        var project = new LedBalloonProject
        {
            Controllers = [new ControllerRef { Key = North, Name = "North" }],
            Segments =
            [
                new Segment
                {
                    Id = "rail", Name = "Lower 1", ControllerKey = North,
                    Output = 2, Count = 3, SegmentId = 0,
                },
                new Segment
                {
                    Id = "roof", Name = "Porchline", ControllerKey = North,
                    Output = 1, Count = 308, SegmentId = 1,
                },
            ],
        };

        var party = new Scene { Name = "Party", On = true };
        party.Segments["rail"] = new SceneEntry { Pixels = ["#FF0000", "#000000", "#00FF00"] };

        var christmas = new Scene { Name = "Christmas", On = true };
        christmas.Segments["rail"] = new SceneEntry { Effect = 2, PrimaryHex = "#FFFFFF" };
        christmas.Segments["roof"] = new SceneEntry { Effect = 81, Palette = 11 };

        project.Scenes.Add(party);
        project.Scenes.Add(christmas);

        return (project, party, christmas);
    }
}
