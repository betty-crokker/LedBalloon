using Avalonia.Media;
using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// A short run where every bulb is its own color and nothing moves - seven on North's lower rail.
/// <para>
/// WLED takes this as an <c>i</c> array and freezes the run, so the preset has to carry the colors
/// for a timer to put them back, and every other scene has to thaw the run or it keeps them.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class EachLedItsOwnColorTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-own-colors-{Guid.NewGuid():N}.json");

    private readonly List<FakeController> _open = [];

    [Fact]
    public void Ticking_it_gives_a_box_per_led_and_the_scene_keeps_what_is_picked() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();

        Assert.True(app.SegmentCanHaveOwnColors);
        app.SegmentOwnColors = true;

        Assert.True(app.SegmentOwnColors);
        Assert.Equal(7, app.SegmentLedColors.Count);
        Assert.Equal("1", app.SegmentLedColors[0].Label);

        app.SegmentLedColors[2].Picked = Colors.Red;

        // The card shows them too. It showed the stretch's own color, black, and called it Solid.
        PresetDetail card = app.SceneDetails.Single().Segments.First(row => row.Detail.SegmentName == app.SelectedSegment!.Name).Detail;
        Assert.Equal("Each LED its own color", card.Effect);
        Assert.False(card.HasPrimary);
        Assert.Equal(
            app.SegmentLedColors.Select(led => led.Picked),
            Assert.IsType<LinearGradientBrush>(card.PaletteSwatch).GradientStops.Where((_, i) => i % 2 == 0).Select(stop => stop.Color));

        List<string>? pixels = app.SelectedScene!.Scene!.Segments["rail"].Pixels;
        Assert.NotNull(pixels);
        Assert.Equal(7, pixels!.Count);
        Assert.Equal("#FF0000", pixels[2], ignoreCase: true);

        // Looked away and back: the boxes come from the scene.
        Segment rail = app.SelectedSegment!;
        app.SelectedSegment = null;
        app.SelectedSegment = rail;

        Assert.True(app.SegmentOwnColors);
        Assert.Equal(Colors.Red, app.SegmentLedColors[2].Picked);
    });

    [Fact]
    public void Unticking_it_goes_back_to_one_color() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync();

        app.SegmentOwnColors = true;
        app.SegmentLedColors[0].Picked = Colors.Blue;
        app.SegmentOwnColors = false;

        SceneEntry entry = app.SelectedScene!.Scene!.Segments["rail"];
        Assert.Null(entry.Pixels);
        Assert.Equal(new RgbColor(0, 0, 255), entry.Primary);
        Assert.Empty(app.SegmentLedColors);
    });

    [Fact]
    public void A_long_run_is_not_offered_it() => ui.Run(async () =>
    {
        MainViewModel app = await SceneAsync(count: MainViewModel.MaxOwnColorLeds + 1);

        Assert.False(app.SegmentCanHaveOwnColors);
    });

    private async Task<MainViewModel> SceneAsync(int count = 7)
    {
        FakeController controller = FakeController.Start(["Solid"], null, null, FakeController.Key, on: true);
        _open.Add(controller);

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        app.Project.Segments.Add(new Segment
        {
            Id = "rail", Name = "Lower 1", ControllerKey = FakeController.Key,
            Output = 1, Count = count, SegmentId = 0,
        });

        await app.AddDeviceAsync(controller.Host, null);
        app.ReadTheHouseAtStartup();

        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "Party"));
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
