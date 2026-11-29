using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// Starting the app and reading the controllers leaves nothing unsaved.
/// <para>
/// It said "unsaved changes" the moment it started. Reading each controller's timetable and what it
/// comes back to after a power cut fills in the pickers, and filling them raised the same
/// notifications a person changing them does - which set the banner. The two flags those set were
/// put back afterwards; the banner was not.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class ReadingTheControllersIsNotAchangeTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-unsaved-tests-{Guid.NewGuid():N}.json");

    [Fact]
    public void Reading_the_timetable_and_the_power_cut_setting_changes_nothing() => ui.Run(async () =>
    {
        using FakeController controller = FakeController.Start("Solid");

        // Comes back dark at 64, with one timer - so both pickers have something to be filled with.
        controller.Configuration =
            """
            { "hw": { "led": { "fps": 42, "total": 5 } },
              "def": { "on": false, "ps": 0, "bri": 64 },
              "timers": { "ins": [
                { "en": 1, "hour": 23, "min": 0, "macro": 0, "dow": 127,
                  "start": { "mon": 1, "day": 1 }, "end": { "mon": 12, "day": 31 } } ] } }
            """;

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        app.Project.Segments.Add(new Segment
        {
            Id = "porch", Name = "Porch", ControllerKey = FakeController.Key, Output = 1, Count = 5,
        });

        await app.AddDeviceAsync(controller.Host, null);
        app.HasUnsavedChanges = false;

        await app.LoadScheduleAsync();

        Assert.False(app.HasUnsavedChanges, app.Status);
    });

    /// <summary>
    /// A row being told something is not the timetable changing. The timer window's own controls
    /// write their values back as it is laid out, and every one of those used to count as an edit.
    /// </summary>
    [Fact]
    public void A_timer_touched_and_put_back_is_not_a_change() => ui.Run(async () =>
    {
        MainViewModel app = await WithTimerAsync();
        ScheduleRow row = Assert.Single(app.Schedule);

        row.Enabled = false;
        Assert.True(app.ScheduleChanged, "switching a timer off is a change");

        row.Enabled = true;
        Assert.False(app.ScheduleChanged, "and switching it back on undoes it");
    });

    [Fact]
    public void A_timer_moved_to_another_time_is() => ui.Run(async () =>
    {
        MainViewModel app = await WithTimerAsync();

        Assert.Single(app.Schedule).Hour = 22;

        Assert.True(app.ScheduleChanged);
    });

    private async Task<MainViewModel> WithTimerAsync()
    {
        FakeController controller = FakeController.Start("Solid");
        _open.Add(controller);

        controller.Files["presets.json"] = System.Text.Encoding.UTF8.GetBytes(
            """
            {
              "0": {},
              "1": { "n": "Fall", "on": true, "bri": 255,
                     "seg": [ { "id": 0, "start": 0, "stop": 5, "on": true, "fx": 39, "pal": 68 } ] }
            }
            """);

        controller.Configuration =
            """
            { "hw": { "led": { "fps": 42, "total": 5 } },
              "def": { "on": false, "ps": 0, "bri": 64 },
              "timers": { "ins": [
                { "en": 1, "hour": 23, "min": 0, "macro": 1, "dow": 127,
                  "start": { "mon": 1, "day": 1 }, "end": { "mon": 12, "day": 31 } } ] } }
            """;

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        app.Project.Segments.Add(new Segment
        {
            Id = "porch", Name = "Porch", ControllerKey = FakeController.Key, Output = 1, Count = 5,
        });

        await app.AddDeviceAsync(controller.Host, null);
        await app.LoadScheduleAsync();

        Assert.False(app.ScheduleChanged);
        return app;
    }

    private readonly List<FakeController> _open = [];

    [Fact]
    public void But_what_was_already_unsaved_still_is() => ui.Run(async () =>
    {
        using FakeController controller = FakeController.Start("Solid");
        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        app.Project.Segments.Add(new Segment
        {
            Id = "porch", Name = "Porch", ControllerKey = FakeController.Key, Output = 1, Count = 5,
        });

        await app.AddDeviceAsync(controller.Host, null);
        app.HasUnsavedChanges = true;

        await app.LoadScheduleAsync();

        Assert.True(app.HasUnsavedChanges);
    });

    public void Dispose()
    {
        GC.SuppressFinalize(this);

        foreach (FakeController controller in _open)
        {
            controller.Dispose();
        }

        if (File.Exists(_preferences))
        {
            File.Delete(_preferences);
        }
    }
}
