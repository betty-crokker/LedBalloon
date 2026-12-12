using Avalonia.Media;
using LedBalloon.App.Controls;
using LedBalloon.App.ViewModels;
using LedBalloon.Core.Effects;
using LedBalloon.Core;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>Splitting a stretch into WLED segments in the editor, and changing one of them.</summary>
[Collection(UiThreadCollection.Name)]
public class AstretchIsSplitInTheEditorTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-split-{Guid.NewGuid():N}.json");

    private readonly List<FakeController> _open = [];

    [Fact]
    public void It_starts_as_two_halves_that_show_what_was_there() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        app.SegmentEffectChoice = app.SegmentEffects.Single(o => o.Name == "Blink");

        Choose(app, ArrangementKind.Split);

        List<SplitSegment> split = Entry(app).Split!;
        Assert.Equal([(1, 20), (21, null)], split.Select(s => (s.First, s.Last)));
        Assert.All(split, part => Assert.Equal(1, part.Effect));
        Assert.Equal(2, app.SplitRows.Count);
        Assert.Equal("LEDs 1–20", app.SplitRows[0].Where);
        Assert.Equal([0, 1], app.SplitRows.Select(row => row.Layer));
        Assert.Equal(2, app.PreviewSegment!.Layers!.Count);
    });

    [Fact]
    public void The_effect_and_colors_go_to_the_chosen_segment_only() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        Choose(app, ArrangementKind.Split);

        app.SelectedSplitRow = app.SplitRows[1];
        app.SegmentEffectChoice = app.SegmentEffects.Single(o => o.Name == "Blink");
        app.SegmentSpeed = 200;
        app.SegmentColors.First(slot => slot.Index == 0).Picked = Colors.Lime;

        List<SplitSegment> split = Entry(app).Split!;
        Assert.Equal(0, split[0].Effect);
        Assert.Equal(1, split[1].Effect);
        Assert.Equal((byte)200, split[1].Speed);
        Assert.NotEqual((byte)200, split[0].Speed);
        Assert.Equal("#00FF00", split[1].PrimaryHex, ignoreCase: true);
        Assert.Equal("Blink", app.SplitRows[1].What);

        // And going back to the first one shows the first one's.
        app.SelectedSplitRow = app.SplitRows[0];
        Assert.Equal("Solid", app.SegmentEffectChoice?.Name);
        Assert.NotEqual(200, app.SegmentSpeed);
    });

    [Fact]
    public void Every_third_led_and_then_by_hand() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        Choose(app, ArrangementKind.Split);

        app.SplitCount = 3;
        Assert.Equal(("Thirds", "Every 3rd LED"), (app.PiecesLabel, app.TurnsLabel));
        app.SplitInTurnsCommand.Execute(null);

        Assert.Equal([(1, 2), (2, 2), (3, 2)], Entry(app).Split!.Select(s => (s.First, s.Skip)));
        Assert.StartsWith("Where segments", app.SplitSummary, StringComparison.Ordinal);

        app.SplitLast = 10;
        app.SplitUse = 2;
        app.SplitShift = 1;
        app.SplitBackwards = true;
        app.SplitMirror = true;
        app.SplitBrightness = 50;

        SplitSegment first = Entry(app).Split![0];
        Assert.Equal((10, 2, 1, true, true), (first.Last, first.Use, first.Shift, first.Backwards, first.Mirror));
        Assert.InRange(first.Brightness!.Value, (byte)126, (byte)129);

        // The end of the stretch is written down as the end, not as a number.
        app.SplitLast = 40;
        Assert.Null(Entry(app).Split![0].Last);
    });

    [Fact]
    public void Adding_moving_and_removing() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        Choose(app, ArrangementKind.Split);

        app.AddSplitSegmentCommand.Execute(null);
        Assert.Equal(3, app.SplitRows.Count);
        Assert.Same(app.SplitRows[2], app.SelectedSplitRow);
        Assert.Contains("Covers part of segments 1 and 2", app.SplitRows[2].Note, StringComparison.Ordinal);

        SplitSegment added = Entry(app).Split![2];
        app.MoveSplitUpCommand.Execute(null);
        app.MoveSplitUpCommand.Execute(null);
        Assert.True(Entry(app).Split![0].Same(added));
        Assert.Contains("Cannot be seen", app.SplitRows[0].Note, StringComparison.Ordinal);
        Assert.False(app.CanMoveSplitUp);

        app.RemoveSplitSegmentCommand.Execute(null);
        Assert.Equal(2, app.SplitRows.Count);
        Assert.Equal([(1, 20), (21, null)], Entry(app).Split!.Select(s => (s.First, s.Last)));
    });

    [Fact]
    public void Joined_up_again_it_keeps_what_the_chosen_segment_showed() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        Choose(app, ArrangementKind.Split);
        app.SelectedSplitRow = app.SplitRows[1];
        app.SegmentEffectChoice = app.SegmentEffects.Single(o => o.Name == "Blink");

        Choose(app, ArrangementKind.Whole);

        Assert.Null(Entry(app).Split);
        Assert.Equal(1, Entry(app).Effect);
        Assert.Equal("Blink", app.SegmentEffectChoice?.Name);
        Assert.Empty(app.SplitRows);
    });

    [Fact]
    public void One_way_of_driving_it_replaces_another() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();

        Choose(app, ArrangementKind.Pattern);
        Assert.Equal(4, Entry(app).Pattern!.Count);

        Choose(app, ArrangementKind.Split);
        Assert.Null(Entry(app).Pattern);
        Assert.Equal(2, Entry(app).Split!.Count);

        Choose(app, ArrangementKind.OwnColors);
        Assert.Null(Entry(app).Split);
        Assert.Equal(40, Entry(app).Pixels!.Count);

        Choose(app, ArrangementKind.Whole);
        Assert.Null(Entry(app).Pixels);
    });

    [Fact]
    public void Cancel_puts_the_stretch_back_whole() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        Segment roof = app.SelectedSegment!;
        app.ShowSegmentEditor = () =>
        {
            Choose(app, ArrangementKind.Split);
            app.SplitInTurnsCommand.Execute(null);
            return Task.FromResult(false);
        };

        await app.PickSegmentAsync(roof);

        Assert.Null(app.SelectedScene!.Scene!.Segments["roof"].Split);
    });

    /// <summary>
    /// The stretch's own number holds only a dark floor, so the card said "Glitter" and reopening
    /// the editor put the effect picker on it.
    /// </summary>
    [Fact]
    public void The_card_and_a_reopened_editor_show_the_segments() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        Choose(app, ArrangementKind.Split);
        app.SelectedSplitRow = app.SplitRows[1];
        app.SegmentEffectChoice = app.SegmentEffects.Single(o => o.Name == "Blink");

        Assert.Equal("Solid + Blink, 2 segments", app.SceneDetails.Single().Segments.Single().Detail.Effect);

        Segment roof = app.SelectedSegment!;
        app.SelectedSegment = null;
        app.SelectedSegment = roof;
        Assert.Equal("Solid", app.SegmentEffectChoice?.Name);

        Choose(app, ArrangementKind.Pattern);
        app.SelectedSegment = null;
        app.SelectedSegment = roof;
        Assert.Equal("Colortwinkles", app.SegmentEffectChoice?.Name);
    });

    [Fact]
    public void A_look_can_be_a_split() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        Choose(app, ArrangementKind.Split);
        await app.NewLookCommand.ExecuteAsync(null);
        Assert.Equal(2, app.Project.Looks.Single().Split!.Count);

        app.EditsOwnSettings = true;
        Choose(app, ArrangementKind.Whole);
        app.EditsNamedLook = true;
        app.SegmentLook = app.Looks.Single();

        Assert.Equal(app.Project.Looks.Single().Id, Entry(app).LookId);
        Assert.Equal(2, app.SplitRows.Count);

        app.SplitFirst = 5;
        Assert.Equal(app.Project.Looks.Single().Id, Entry(app).LookId);
        Assert.Equal(5, app.Project.Looks.Single().Split![0].First);
    });

    /// <summary>The stretch's own first color was black under the pattern, and so was the picture.</summary>
    [Fact]
    public void An_effects_picture_is_drawn_in_the_patterns_colors()
    {
        var dark = new WledSegment { Id = 0, Palette = 2, Intensity = 140, Colors = [[0, 0, 0]] };
        var timing = new ControllerTiming(23, 2);

        if (EffectThumbnail.Pixels(0, ["Solid"], dark, null, timing, new Appearance { Pattern = ["#FF0000", "#0000FF"], PatternUse = 1, PatternGap = 1 }) is not { } drawn)
        {
            return;
        }

        Assert.Equal(
            [unchecked((int)0xFF0000FF), unchecked((int)0xFF101116), unchecked((int)0xFFFF0000)],
            drawn.Distinct().Order());
    }

    private static SceneEntry Entry(MainViewModel app) => app.SelectedScene!.Scene!.Segments["roof"];

    private static void Choose(MainViewModel app, ArrangementKind kind) =>
        app.SegmentArrangement = app.SegmentArrangements.Single(option => option.Kind == kind);

    private async Task<MainViewModel> SceneAsync()
    {
        FakeController controller = FakeController.Start(
            ["Solid", "Blink", "Colortwinkles"], null, null, FakeController.Key, on: true);
        _open.Add(controller);

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        app.Project.Segments.Add(new Segment
        {
            Id = "roof", Name = "Roofline", ControllerKey = FakeController.Key,
            Output = 1, Count = 40, SegmentId = 0,
        });

        await app.AddDeviceAsync(controller.Host, null);
        app.ReadTheHouseAtStartup();

        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "Split"));
        await app.NewSceneCommand.ExecuteAsync(null);

        app.SelectedSegment = app.Project.Segments.Single();
        return app;
    }

    public void Dispose()
    {
        foreach (FakeController controller in _open)
        {
            controller.Dispose();
        }

        File.Delete(_preferences);
        GC.SuppressFinalize(this);
    }
}
