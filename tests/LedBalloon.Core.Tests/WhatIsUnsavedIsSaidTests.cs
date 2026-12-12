using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.Core.Tests;

/// <summary>
/// "Unsaved changes" says what the changes are.
/// </summary>
public class WhatIsUnsavedIsSaidTests
{
    private const string North = "20e7c86a1be8";
    private const string NorthLower = "a4f00f91809c";

    [Fact]
    public void Nothing_changed_says_nothing()
    {
        Assert.Empty(ProjectChanges.Describe(House(), House()));
    }

    [Fact]
    public void A_run_given_a_new_length_says_which_and_by_how_much()
    {
        LedBalloonProject after = House();
        after.Segments.Single(s => s.Id == "lower").Count = 10;

        string said = Assert.Single(ProjectChanges.Describe(House(), after));

        Assert.Equal("Stretch 'North Lower 1': 20 → 10 LEDs", said);
    }

    [Fact]
    public void A_scene_edit_names_the_scene_and_the_runs()
    {
        LedBalloonProject after = House();
        after.Scenes[0].Segments["lower"] = new SceneEntry { On = false };

        string said = Assert.Single(ProjectChanges.Describe(House(), after));

        Assert.Equal("Scene 'Stairs white': North Lower 1", said);
    }

    [Fact]
    public void A_brightness_says_whose_and_in_percent()
    {
        LedBalloonProject after = House();
        after.Scenes[0].SetBrightnessOn(North, 128);

        string said = Assert.Single(ProjectChanges.Describe(House(), after));

        Assert.Equal("Scene 'Stairs white': North brightness 97% → 50%", said);
    }

    [Fact]
    public void What_the_app_keeps_for_itself_is_not_a_change()
    {
        // A new DHCP lease and a publish both change the document without anybody doing anything.
        LedBalloonProject after = House();
        after.Controllers[0].LastHost = "192.168.0.101";
        after.Scenes[0].PublishedAs = "Stairs white";

        Assert.Empty(ProjectChanges.Describe(House(), after));
    }

    [Fact]
    public void Added_and_removed_are_said_as_such()
    {
        LedBalloonProject after = House();
        after.Scenes.Clear();
        after.Scenes.Add(new Scene { Name = "Winter all 3" });

        IReadOnlyList<string> said = ProjectChanges.Describe(House(), after);

        Assert.Contains("Scene 'Winter all 3' added", said);
        Assert.Contains("Scene 'Stairs white' removed", said);
    }

    /// <summary>Built fresh each time, so before and after are two separate projects.</summary>
    private static LedBalloonProject House()
    {
        var project = new LedBalloonProject
        {
            Controllers =
            [
                new ControllerRef { Key = North, Name = "North", LastHost = "192.168.0.102" },
                new ControllerRef { Key = NorthLower, Name = "North Lower" },
            ],
            Segments =
            [
                new Segment { Id = "stairs", Name = "Under stairs", ControllerKey = North, Output = 2, Count = 48 },
                new Segment { Id = "lower", Name = "North Lower 1", ControllerKey = NorthLower, Output = 1, Count = 20 },
            ],
        };

        var scene = new Scene { Id = "33c8d05c", Name = "Stairs white", UnlistedSegmentsOff = false };
        scene.SetBrightnessOn(North, 248);
        scene.Segments["stairs"] = new SceneEntry { On = true, Effect = 0, Primary = new RgbColor(255, 254, 254) };
        project.Scenes.Add(scene);

        return project;
    }
}
