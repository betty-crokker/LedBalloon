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
        Assert.Equal(8, entry.Pattern!.Count);
        Assert.Equal(2, entry.Effect);
        Assert.Equal("Colortwinkles", app.SegmentEffectChoice?.Name);
        Assert.Equal(8, app.SegmentPatternColors.Count);
        Assert.False(app.SegmentShowsColorBoxes);
        Assert.False(app.SegmentShowsPalette);
        Assert.Equal(SceneResolver.ColorOnePalette, entry.Palette);
        Assert.False(app.SegmentCanHaveOwnColors);
        Assert.Contains("Repeats every 8 LEDs along 40", app.SegmentPatternSummary, StringComparison.Ordinal);
    });

    [Fact]
    public void A_step_can_be_recolored_added_and_removed() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();
        app.SegmentPattern = true;

        app.SegmentPatternColors[0].Picked = Colors.White;
        app.AddPatternStepCommand.Execute(null);
        app.AddPatternStepCommand.Execute(null);
        app.RemovePatternStepCommand.Execute(null);

        List<string> pattern = app.SelectedScene!.Scene!.Segments["roof"].Pattern!;
        Assert.Equal("#FFFFFF", pattern[0], ignoreCase: true);
        Assert.Equal(9, pattern.Count);
        Assert.True(app.SceneEdited);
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
