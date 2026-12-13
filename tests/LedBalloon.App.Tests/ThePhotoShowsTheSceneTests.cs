using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// The photo is of the scene being edited, whatever the lights are doing, until it is asked for the
/// house. It used to go over to the controllers once the scene had been sent to them, so a timer
/// switching the lights off turned the photo dark under somebody still editing.
/// </summary>
[Collection(UiThreadCollection.Name)]
public class ThePhotoShowsTheSceneTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-photo-{Guid.NewGuid():N}.json");

    private FakeController? _controller;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void It_still_does_after_the_lights_go_off(bool liveSync) => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync(liveSync);
        await app.ShowOnTheHouseCommand.ExecuteAsync(null);
        Reports(app, on: false, effect: 1);

        Assert.True(app.PhotoShowsScene);
        Assert.Equal((true, 2), Porch(app));

        app.PhotoShowsHouse = true;
        Assert.False(app.PhotoShowsScene);
        Assert.Equal((false, 1), Porch(app));

        app.PhotoShowsScene = true;
        Assert.Equal((true, 2), Porch(app));
    });

    [Fact]
    public void And_the_button_offers_to_put_it_back() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync(liveSync: false);
        await app.ShowOnTheHouseCommand.ExecuteAsync(null);
        Assert.StartsWith("On the house", app.ShowOnTheHouseLabel, StringComparison.Ordinal);

        Reports(app, on: false, effect: 2);

        Assert.Equal("Show on the house", app.ShowOnTheHouseLabel);
    });

    [Fact]
    public void An_edit_is_on_the_photo_at_once() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync(liveSync: true);
        await app.ShowOnTheHouseCommand.ExecuteAsync(null);

        app.SelectedSegment = app.Project.Segments.Single(run => run.Id == "porch");
        app.SegmentEffectChoice = app.SegmentEffects.Single(effect => effect.Name == "Solid");

        Assert.Equal((true, 0), Porch(app));
    });

    [Fact]
    public void Opening_another_scene_goes_back_to_the_scene() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync(liveSync: false);
        app.PhotoShowsHouse = true;

        app.SelectedScene = app.Scenes.Single(row => row.Name == "Plain");

        Assert.True(app.PhotoShowsScene);
        Assert.Equal((true, 0), Porch(app));

        app.SelectedScene = null;
        Assert.False(app.CanChoosePhoto);
        Assert.Equal((true, 1), Porch(app));
    });

    /// <summary>The scene says nothing about the rail, so on the house it would stay as it is.</summary>
    [Fact]
    public void What_the_scene_leaves_alone_is_as_the_house_has_it() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync(liveSync: false);

        WledSegment rail = app.PhotoStates[FakeController.Key].Segments!.Single(s => s.Id == 1);

        Assert.Equal((true, 1), (rail.On!.Value, rail.Effect!.Value));
        Assert.Equal(new RgbColor(0, 0, 255), rail.PrimaryColor);
    });

    private static (bool, int) Porch(MainViewModel app)
    {
        WledState state = app.PhotoStates[FakeController.Key];
        WledSegment porch = state.Segments!.Single(s => s.Id == 0);
        return (state.On != false && porch.On != false, porch.Effect!.Value);
    }

    private static void Reports(MainViewModel app, bool on, int effect) =>
        app.Devices.Single().State = new WledState
        {
            On = on,
            Brightness = 128,
            Segments =
            [
                new WledSegment { Id = 0, Start = 0, Stop = 10, On = true, Effect = effect, Palette = 0, Colors = [[0, 0, 255], [0, 0, 0], [0, 0, 0]] },
                new WledSegment { Id = 1, Start = 10, Stop = 20, On = true, Effect = 1, Palette = 0, Colors = [[0, 0, 255], [0, 0, 0], [0, 0, 0]] },
            ],
        };

    /// <summary>The house on Blink, with "Twinkle" open: Colortwinkles on the porch, nothing about the rail.</summary>
    private async Task<MainViewModel> HouseAsync(bool liveSync)
    {
        _controller = FakeController.Start(
            ["Solid", "Blink", "Colortwinkles"], null, null, FakeController.Key, on: true);

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences)) { LiveSync = liveSync };

        app.Project.Segments.Add(new Segment { Id = "porch", Name = "Porch", ControllerKey = FakeController.Key, Output = 1, Count = 10, SegmentId = 0 });
        app.Project.Segments.Add(new Segment { Id = "rail", Name = "Rail", ControllerKey = FakeController.Key, Output = 1, Count = 10, SegmentId = 1 });
        app.Project.Reflow(FakeController.Key);

        foreach ((string name, int effect) in new[] { ("Twinkle", 2), ("Plain", 0) })
        {
            var scene = new Scene { Id = name, Name = name, UnlistedSegmentsOff = false };
            scene.Segments["porch"] = new SceneEntry { Effect = effect, Palette = 0, PrimaryHex = "#FF0000" };
            app.Project.Scenes.Add(scene);
        }

        await app.AddDeviceAsync(_controller.Host, null);
        app.ReadTheHouseAtStartup();
        Reports(app, on: true, effect: 1);

        app.SelectedScene = app.Scenes.Single(row => row.Name == "Twinkle");
        return app;
    }

    public void Dispose()
    {
        _controller?.Dispose();
        File.Delete(_preferences);
        GC.SuppressFinalize(this);
    }
}
