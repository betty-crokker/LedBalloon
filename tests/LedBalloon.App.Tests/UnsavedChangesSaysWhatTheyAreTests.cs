using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// Hovering or clicking "Unsaved changes" lists what they are, measured from the last load or save.
/// </summary>
[Collection(UiThreadCollection.Name)]
public class UnsavedChangesSaysWhatTheyAreTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-summary-tests-{Guid.NewGuid():N}.json");

    [Fact]
    public void An_edit_since_the_last_save_is_listed() => ui.Run(() =>
    {
        MainViewModel app = Saved();

        app.Project.Segments[0].Count = 10;
        app.HasUnsavedChanges = true;

        app.RefreshUnsavedSummary();

        Assert.Contains("Stretch 'North Lower 1': 20 → 10 LEDs", app.UnsavedSummary);
        return Task.CompletedTask;
    });

    [Fact]
    public void So_is_the_timetable_which_lives_outside_the_project() => ui.Run(() =>
    {
        MainViewModel app = Saved();

        app.ScheduleChanged = true;
        app.RefreshUnsavedSummary();

        Assert.Contains("The timetable", app.UnsavedSummary);
        return Task.CompletedTask;
    });

    [Fact]
    public void Nothing_unsaved_says_nothing() => ui.Run(() =>
    {
        MainViewModel app = Saved();

        app.RefreshUnsavedSummary();

        Assert.Equal(string.Empty, app.UnsavedSummary);
        return Task.CompletedTask;
    });

    /// <summary>A house with one run, as it would be straight after a save.</summary>
    private MainViewModel Saved()
    {
        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        app.Project.Segments.Add(new Segment
        {
            Id = "lower", Name = "North Lower 1", ControllerKey = "a4f00f91809c", Output = 1, Count = 20,
        });

        // Through true and back, the way a save arrives at "nothing unsaved".
        app.HasUnsavedChanges = true;
        app.HasUnsavedChanges = false;

        return app;
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);

        if (File.Exists(_preferences))
        {
            File.Delete(_preferences);
        }
    }
}
