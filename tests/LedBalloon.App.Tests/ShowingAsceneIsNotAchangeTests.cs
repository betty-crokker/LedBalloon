using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// Putting a saved scene on the house is not a change to anything that can be saved.
/// <para>
/// Picking Winter, then Christmas, then closing asked whether to save changes - and nothing had
/// been changed: every scene and palette was as the controllers already had it. The question
/// worth asking at that moment is a different one, about the lights left on.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class ShowingAsceneIsNotAchangeTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-showing-{Guid.NewGuid():N}.json");

    private readonly List<FakeController> _open = [];

    [Fact]
    public void Switching_between_saved_scenes_leaves_nothing_unsaved() => ui.Run(async () =>
    {
        MainViewModel app = await HouseWithTwoSavedScenesAsync();

        app.SelectedScene = app.Scenes.Single(row => row.Name == "Winter");
        await Task.Delay(300);
        app.SelectedScene = app.Scenes.Single(row => row.Name == "Christmas");
        await Task.Delay(300);

        app.RefreshUnsavedSummary();
        Assert.False(app.HasUnsavedChanges, app.UnsavedSummary);
    });

    [Fact]
    public void Closing_asks_about_the_lights_and_not_about_saving() => ui.Run(async () =>
    {
        MainViewModel app = await HouseWithTwoSavedScenesAsync();

        app.SelectedScene = app.Scenes.Single(row => row.Name == "Christmas");
        await app.ShowOnTheHouseCommand.ExecuteAsync(null);

        var asked = new List<string>();
        app.Ask = request =>
        {
            asked.Add(request.Title);
            return Task.FromResult(new ConfirmResult(ConfirmChoice.Accept));
        };

        Assert.True(await app.ConfirmClosingAsync());
        Assert.Equal(["Leave the house lit?"], asked);
    });

    [Fact]
    public void Turning_the_lights_off_on_the_way_out_switches_the_house_off() => ui.Run(async () =>
    {
        MainViewModel app = await HouseWithTwoSavedScenesAsync();
        FakeController controller = _open[0];

        app.SelectedScene = app.Scenes.Single(row => row.Name == "Christmas");
        await app.ShowOnTheHouseCommand.ExecuteAsync(null);
        await Task.Delay(300);
        int before = controller.Posts.Count;

        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Alternate));

        // Sent by the time the question returns: the window goes straight after it.
        Assert.True(await app.ConfirmClosingAsync());

        Assert.Contains(
            controller.Posts.Skip(before),
            post => post.Contains("\"on\":false", StringComparison.Ordinal));
    });

    [Fact]
    public void A_house_the_app_did_not_touch_is_not_asked_about() => ui.Run(async () =>
    {
        MainViewModel app = await HouseWithTwoSavedScenesAsync(touch: false);

        var asked = new List<string>();
        app.Ask = request =>
        {
            asked.Add(request.Title);
            return Task.FromResult(new ConfirmResult(ConfirmChoice.Accept));
        };

        Assert.True(await app.ConfirmClosingAsync());
        Assert.Empty(asked);
    });

    [Fact]
    public void A_real_change_is_still_offered_for_saving() => ui.Run(async () =>
    {
        MainViewModel app = await HouseWithTwoSavedScenesAsync();

        app.SelectedScene = app.Scenes.Single(row => row.Name == "Christmas");
        app.SelectedSegment = app.Project.Segments[0];
        app.SegmentLitInScene = false;

        var asked = new List<string>();
        app.Ask = request =>
        {
            asked.Add(request.Title);
            return Task.FromResult(new ConfirmResult(ConfirmChoice.Alternate));
        };

        Assert.True(await app.ConfirmClosingAsync());
        Assert.Equal("Save your changes before closing?", asked.First());
    });

    private async Task<MainViewModel> HouseWithTwoSavedScenesAsync(bool touch = true)
    {
        FakeController controller = FakeController.Start(["Solid"], null, null, FakeController.Key, on: true);
        _open.Add(controller);

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        app.Project.Segments.Add(new Segment
        {
            Id = "porch", Name = "Porch", ControllerKey = FakeController.Key,
            Output = 1, Count = 10, SegmentId = 0,
        });

        await app.AddDeviceAsync(controller.Host, null);
        app.ReadTheHouseAtStartup();

        // Opened and looked at, nothing more: the house is lit, but by whatever lit it before.
        if (!touch)
        {
            return app;
        }

        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "Christmas"));
        await app.NewSceneCommand.ExecuteAsync(null);
        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "Winter"));
        await app.NewSceneDarkCommand.ExecuteAsync(null);

        await app.SaveProjectCommand.ExecuteAsync(null);
        Assert.False(app.HasUnsavedChanges);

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
