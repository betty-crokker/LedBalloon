using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// Switching a segment off and on in a scene, from the segment editor.
/// <para>
/// It was a drop-down on each segment's card on the main screen, beside the pencil that opens the
/// editor, and the two read as competing ways to change one thing. The drop-down went; off came
/// into the editor, because nothing else in there can say it - an effect changed on a segment the
/// scene switches off is written down and stays dark.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class AsegmentIsSwitchedOffInTheEditorTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-lit-{Guid.NewGuid():N}.json");

    private readonly List<FakeController> _open = [];

    [Fact]
    public void The_switch_is_only_there_while_a_scene_is_open() => ui.Run(async () =>
    {
        (MainViewModel app, Segment porch) = await SceneAsync();

        app.SelectedSegment = porch;
        Assert.True(app.SegmentHasSceneSwitch);
        Assert.True(app.SegmentLitInScene);

        app.SelectedScene = null;
        Assert.False(app.SegmentHasSceneSwitch);
    });

    [Fact]
    public void Unticking_it_switches_the_segment_off_in_the_scene() => ui.Run(async () =>
    {
        (MainViewModel app, Segment porch) = await SceneAsync();
        Scene scene = app.SelectedScene!.Scene!;

        app.SelectedSegment = porch;
        app.SegmentLitInScene = false;

        Assert.Equal(Scene.SegmentRole.Off, scene.RoleOf(porch.Id));
        Assert.False(app.SegmentLitInScene);
    });

    [Fact]
    public void Ticking_it_again_lights_it_with_what_the_house_is_showing() => ui.Run(async () =>
    {
        (MainViewModel app, Segment porch) = await SceneAsync();
        Scene scene = app.SelectedScene!.Scene!;

        app.SelectedSegment = porch;
        app.SegmentLitInScene = false;
        app.SegmentLitInScene = true;

        Assert.Equal(Scene.SegmentRole.Shown, scene.RoleOf(porch.Id));
        Assert.True(app.SegmentLitInScene);

        // The fake controller's segment runs effect 0; switched off, the scene forgot it, so it
        // comes back from the house rather than as an entry with nothing in it.
        Assert.Equal(0, scene.Segments[porch.Id].Effect);
    });

    private async Task<(MainViewModel App, Segment Porch)> SceneAsync()
    {
        FakeController controller = FakeController.Start(["Solid"], null, null, FakeController.Key, on: true);
        _open.Add(controller);

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        var porch = new Segment
        {
            Id = "porch", Name = "Porch", ControllerKey = FakeController.Key,
            Output = 1, Count = 10, SegmentId = 0,
        };
        app.Project.Segments.Add(porch);

        await app.AddDeviceAsync(controller.Host, null);

        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "Christmas"));
        await app.NewSceneCommand.ExecuteAsync(null);

        return (app, porch);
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
