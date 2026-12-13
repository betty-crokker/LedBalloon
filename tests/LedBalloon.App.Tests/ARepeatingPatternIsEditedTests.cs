using Avalonia.Media;
using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// "Repeat a pattern of colors" in the segment editor: a sequence of colors along the run, black
/// for dark, each color drawn with the effect on its own bulbs.
/// </summary>
[Collection(UiThreadCollection.Name)]
public class ARepeatingPatternIsEditedTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-pattern-{Guid.NewGuid():N}.json");

    private readonly List<FakeController> _open = [];

    [Fact]
    public void Ticking_it_starts_a_pattern_on_colortwinkles() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();

        Assert.True(app.SegmentCanHavePattern);
        app.SegmentPattern = true;

        SceneEntry entry = app.SelectedScene!.Scene!.Segments["roof"];
        Assert.Equal((4, 1, 1), (entry.Pattern!.Count, entry.PatternUse!.Value, entry.PatternGap!.Value));
        Assert.Equal(2, entry.Effect);
        Assert.Equal("Colortwinkles", app.SegmentEffectChoice?.Name);
        Assert.Equal(4, app.SegmentPatternColors.Count);
        Assert.False(app.SegmentShowsColorBoxes);
        Assert.False(app.SegmentShowsPalette);
        Assert.Equal(SceneResolver.ColorOnePalette, entry.Palette);
        Assert.False(app.SegmentCanHaveOwnColors);
        Assert.Contains("Repeats every 8 LEDs along 40", app.SegmentPatternSummary, StringComparison.Ordinal);
    });

    [Fact]
    public void A_color_can_be_changed_added_and_removed() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        app.SegmentPattern = true;

        app.SegmentPatternColors[0].Picked = Colors.White;
        app.AddPatternColorCommand.Execute(null);
        app.AddPatternColorCommand.Execute(null);
        app.RemovePatternColorCommand.Execute(null);

        List<string> pattern = app.SelectedScene!.Scene!.Segments["roof"].Pattern!;
        Assert.Equal("#FFFFFF", pattern[0], ignoreCase: true);
        Assert.Equal(5, pattern.Count);
        Assert.True(app.SceneEdited);
    });

    /// <summary>The controller here holds 16 segments, and the stretch has one of them itself.</summary>
    [Fact]
    public void More_colors_than_the_controller_has_room_for_is_said() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        app.SegmentPattern = true;

        app.PatternGap = 0;

        while (app.CanAddPatternColor)
        {
            app.AddPatternColorCommand.Execute(null);
        }

        Assert.Equal(SceneResolver.MaxPatternColors, app.SegmentPatternColors.Count);
        Assert.Contains("room for 15 more", app.SegmentPatternWarning, StringComparison.Ordinal);

        while (app.SegmentPatternColors.Count > 15)
        {
            Assert.True(app.HasSegmentPatternWarning);
            app.RemovePatternColorCommand.Execute(null);
        }

        Assert.False(app.HasSegmentPatternWarning);
    });

    [Fact]
    public void Unticking_it_goes_back_to_one_color() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        app.SegmentPattern = true;
        app.SegmentPattern = false;

        SceneEntry entry = app.SelectedScene!.Scene!.Segments["roof"];
        Assert.Null(entry.Pattern);
        Assert.Equal("#FF0000", entry.PrimaryHex, ignoreCase: true);
        Assert.True(app.SegmentShowsColorBoxes);
    });

    /// <summary>Three dark, two red, three dark, two green: what was asked for.</summary>
    [Fact]
    public void Each_color_can_be_several_leds_with_several_dark_between() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        app.SegmentPattern = true;
        app.PatternUse = 2;
        app.PatternGap = 3;

        SceneEntry entry = app.SelectedScene!.Scene!.Segments["roof"];
        IReadOnlyList<LedBalloon.Core.Models.WledSegment> drawn =
            SceneResolver.Layered(app.Project.Segments.Single(), entry);

        Assert.Equal(4, drawn.Count);
        Assert.Equal([(3, 2, 18), (8, 2, 18), (13, 2, 18), (18, 2, 18)],
            drawn.Select(s => (s.Start!.Value, s.Grouping!.Value, s.Spacing!.Value)));
        Assert.Contains("Repeats every 20 LEDs along 40", app.SegmentPatternSummary, StringComparison.Ordinal);
    });

    [Fact]
    public void The_leds_between_can_have_a_color() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        app.SegmentPattern = true;
        SceneEntry entry = app.SelectedScene!.Scene!.Segments["roof"];
        Assert.Equal(Colors.Black, app.PatternBackground!.Picked);

        app.PatternBackground.Picked = Colors.Navy;
        Assert.Equal("#000080", entry.PatternBackground, ignoreCase: true);
        Assert.Equal(Colors.Navy, app.PatternBackground.Picked);
        Assert.Equal(5, SceneResolver.Layered(app.Project.Segments.Single(), entry).Count);

        app.PatternBackground.Picked = Colors.Black;
        Assert.Null(entry.PatternBackground);

        Assert.True(app.PatternHasGap);
        app.PatternGap = 0;
        Assert.False(app.PatternHasGap);
    });

    /// <summary>
    /// Colortwinkles reads no color slot of its own, so the bar on the card was drawn in black.
    /// </summary>
    [Fact]
    public void The_card_shows_the_patterns_colors() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync(["", "!,!;!,!;!", "Fade speed,Spawn speed;;!;;m12=0"]);
        app.SegmentPattern = true;
        app.PatternBackground!.Picked = Colors.Navy;

        PresetDetail card = app.SceneDetails.Single().Segments.Single().Detail;
        Assert.Equal([Colors.Red, Colors.Lime, Colors.Blue, Colors.Yellow, Colors.Navy], Bands(card.PaletteSwatch));
        Assert.False(card.HasPrimary);
        Assert.False(card.HasSecondary);
    });

    private static IEnumerable<Color> Bands(IBrush? brush) =>
        Assert.IsType<LinearGradientBrush>(brush).GradientStops.Select(stop => stop.Color).Distinct();

    /// <summary>Scenes saved when the blacks were in the list open as colors and a gap, unchanged.</summary>
    [Fact]
    public void A_pattern_saved_with_its_blacks_opens_as_colors_and_a_gap() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        SceneEntry entry = app.SelectedScene!.Scene!.Segments["roof"];
        entry.Pattern = ["#000000", "#FF0000", "#000000", "#00FF00"];

        Assert.Equal((1m, 1m), (app.PatternUse!.Value, app.PatternGap!.Value));
        Assert.Equal(4, entry.Pattern.Count);

        app.PatternGap = 2;

        Assert.Equal(["#FF0000", "#00FF00"], entry.Pattern);
        Assert.Equal(2, app.SegmentPatternColors.Count);
    });

    private async Task<MainViewModel> SceneAsync(string[]? data = null)
    {
        FakeController controller = FakeController.Start(
            ["Solid", "Blink", "Colortwinkles"], data, null, FakeController.Key, on: true);
        _open.Add(controller);

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        app.Project.Segments.Add(new Segment
        {
            Id = "roof", Name = "Roofline", ControllerKey = FakeController.Key,
            Output = 1, Count = 40, SegmentId = 0,
        });

        await app.AddDeviceAsync(controller.Host, null);
        app.ReadTheHouseAtStartup();

        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "Sparkle"));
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
