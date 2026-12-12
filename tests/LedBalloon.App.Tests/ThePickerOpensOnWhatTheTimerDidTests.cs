using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// What the scene picker opens on, when a timer is the reason the house looks the way it does.
/// <para>
/// It always opened on "The house as it is now". Over a house the 11:30 timer had turned off, that
/// describes nothing; over a house the sunset timer had put Christmas on, it is true and unhelpful,
/// because the house is showing a scene with a name and the picker could have said so. The house
/// is no longer a row in the picker at all: what it is doing is said on a line of its own.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class ThePickerOpensOnWhatTheTimerDidTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-picker-{Guid.NewGuid():N}.json");

    private readonly List<FakeController> _open = [];

    [Fact]
    public void A_house_the_timer_turned_off_says_so() => ui.Run(async () =>
    {
        // The fake controller reports itself switched off.
        MainViewModel app = await HouseAsync();

        ScheduleRow row = MidnightTimer(app);
        row.Preset = PresetChoice.Switches.First(p => p.Switch == false);

        app.ReadTheHouseAtStartup();

        // Said on the house's own line, not as a row in the scene list.
        Assert.Null(app.SelectedScene);
        Assert.DoesNotContain(app.Scenes, scene => scene.Name.StartsWith("The house", StringComparison.Ordinal));
        Assert.StartsWith("The house is off since 12:00 am.", app.HouseStatus, StringComparison.Ordinal);
        Assert.Contains("Next, the lights go off tomorrow at 12:00 am.", app.HouseStatus, StringComparison.Ordinal);
    });

    [Fact]
    public void A_dark_house_with_no_timer_still_says_it_is_off() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync();

        app.ReadTheHouseAtStartup();

        Assert.Equal("The house is off.", app.HouseStatus);
    });

    [Fact]
    public void A_scene_the_timer_put_on_is_opened_without_sending_anything() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync(lit: true);
        FakeController controller = _open[0];

        // What the house is showing, written down as Christmas and put on the controllers, so a
        // timer can name it.
        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "Christmas"));
        await app.NewSceneCommand.ExecuteAsync(null);
        await app.SaveProjectCommand.ExecuteAsync(null);

        ScheduleRow row = MidnightTimer(app);
        row.Preset = row.Presets.First(p => p.Name == "Christmas");

        // Back to where a fresh start leaves it.
        app.SelectedScene = null;
        int posted = controller.PostedTo.Count;

        app.ReadTheHouseAtStartup();

        Assert.Equal("Christmas", app.SelectedScene?.Scene?.Name);
        Assert.Equal("On the house now.", app.SceneState);
        Assert.StartsWith("The house is showing Christmas.", app.HouseStatus, StringComparison.Ordinal);
        Assert.Equal(posted, controller.PostedTo.Count);
    });

    [Fact]
    public void A_scene_the_timer_did_not_put_on_is_left_alone() => ui.Run(async () =>
    {
        MainViewModel app = await HouseAsync(lit: true);

        app.Ask = _ => Task.FromResult(new ConfirmResult(ConfirmChoice.Accept, Input: "Christmas"));
        await app.NewSceneCommand.ExecuteAsync(null);
        await app.SaveProjectCommand.ExecuteAsync(null);

        // The last thing the timetable did was turn the lights on, not show Christmas.
        ScheduleRow row = MidnightTimer(app);
        row.Preset = PresetChoice.Switches.First(p => p.Switch == true);

        app.SelectedScene = null;
        app.ReadTheHouseAtStartup();

        Assert.Null(app.SelectedScene);
    });

    /// <summary>A line at midnight every day, which has always fired by the time a test runs.</summary>
    private static ScheduleRow MidnightTimer(MainViewModel app)
    {
        app.AddScheduleEntryCommand.Execute(null);

        ScheduleRow row = app.Schedule.Last();
        row.Hour = 0;
        row.Minute = 0;

        return row;
    }

    private async Task<MainViewModel> HouseAsync(bool lit = false)
    {
        FakeController controller = FakeController.Start(["Solid"], null, null, FakeController.Key, lit);
        _open.Add(controller);

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        app.Project.Segments.Add(new Segment
        {
            Id = "porch", Name = "Porch", ControllerKey = FakeController.Key,
            // The fake controller's own segment, so the house can match a scene written from it.
            Output = 1, Count = 10, SegmentId = 0,
        });

        await app.AddDeviceAsync(controller.Host, null);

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
