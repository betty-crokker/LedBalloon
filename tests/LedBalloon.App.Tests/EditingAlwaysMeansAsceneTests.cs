using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// The scene panel edits scenes and nothing else.
/// <para>
/// It used to edit the house as well: the first row of the scene list was the house as it was,
/// its segments had pencils, and changing one changed the lights with no scene involved. The
/// house and the scene being edited read as one thing. Now the list is scenes, the house is a
/// line of its own, and a scene reaches the house through one button or one checkbox.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class EditingAlwaysMeansAsceneTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-scene-only-{Guid.NewGuid():N}.json");

    private readonly List<FakeController> _open = [];

    [Fact]
    public void With_no_scene_open_the_cards_cannot_be_edited() => ui.Run(async () =>
    {
        (MainViewModel app, _) = await HouseAsync();

        app.SelectedScene = null;

        SceneSegmentRow card = app.SceneDetails.SelectMany(group => group.Segments).Single();
        Assert.False(card.CanEdit);
    });

    [Fact]
    public void With_a_scene_open_they_can() => ui.Run(async () =>
    {
        (MainViewModel app, _) = await HouseAsync();
        await NewSceneAsync(app, "Christmas");

        SceneSegmentRow card = app.SceneDetails.SelectMany(group => group.Segments).Single();
        Assert.True(card.CanEdit);
    });

    [Fact]
    public void The_editor_names_the_scene_it_is_changing() => ui.Run(async () =>
    {
        (MainViewModel app, Segment porch) = await HouseAsync();
        await NewSceneAsync(app, "Christmas");

        app.SelectedSegment = porch;

        Assert.Equal("Porch in Christmas", app.SegmentEditorTitle);
    });

    [Fact]
    public void Show_on_the_house_sends_the_scene_when_changes_are_not_shown_as_they_are_made() => ui.Run(async () =>
    {
        (MainViewModel app, _) = await HouseAsync();
        FakeController controller = _open[0];

        app.LiveSync = false;
        await NewSceneAsync(app, "Christmas");

        // Opening it with the checkbox off sends nothing: posts are paced, so this waits as long as
        // a post would take to arrive.
        Assert.False(await controller.WaitForPostAsync(TimeSpan.FromMilliseconds(400)));

        await app.ShowOnTheHouseCommand.ExecuteAsync(null);

        Assert.True(await controller.WaitForPostAsync(TimeSpan.FromSeconds(2)));
        Assert.False(app.AppOnly);
        Assert.Equal("On the house now.", app.SceneState);
    });

    [Fact]
    public void A_new_scene_can_start_as_a_copy_of_the_one_open() => ui.Run(async () =>
    {
        (MainViewModel app, Segment porch) = await HouseAsync();
        await NewSceneAsync(app, "Christmas");
        Scene original = app.SelectedScene!.Scene!;

        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "Christmas bright"));
        await app.NewSceneCopyCommand.ExecuteAsync(null);

        Scene copy = app.SelectedScene!.Scene!;
        Assert.Equal("Christmas bright", copy.Name);
        Assert.NotSame(original, copy);
        Assert.NotEqual(original.Id, copy.Id);
        Assert.Null(copy.PublishedAs);
        Assert.Equal(original.RoleOf(porch.Id), copy.RoleOf(porch.Id));
    });

    [Fact]
    public void A_new_scene_can_start_with_everything_off() => ui.Run(async () =>
    {
        (MainViewModel app, Segment porch) = await HouseAsync();

        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "From scratch"));
        await app.NewSceneDarkCommand.ExecuteAsync(null);

        Scene scene = app.SelectedScene!.Scene!;
        Assert.Equal("From scratch", scene.Name);
        Assert.Equal(Scene.SegmentRole.Off, scene.RoleOf(porch.Id));
    });

    [Fact]
    public void The_scene_list_is_in_alphabetical_order() => ui.Run(async () =>
    {
        (MainViewModel app, _) = await HouseAsync();

        // Made out of order, and one starting lower case, which an ordinal sort would put last.
        foreach (string name in new[] { "Winter", "bpm", "Christmas" })
        {
            app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: name));
            await app.NewSceneDarkCommand.ExecuteAsync(null);
        }

        Assert.Equal(["bpm", "Christmas", "Winter"], app.Scenes.Select(row => row.Name));
    });

    private static async Task NewSceneAsync(MainViewModel app, string name)
    {
        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: name));
        await app.NewSceneCommand.ExecuteAsync(null);
    }

    private async Task<(MainViewModel App, Segment Porch)> HouseAsync()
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
        app.ReadTheHouseAtStartup();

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
