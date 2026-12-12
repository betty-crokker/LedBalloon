using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// Showing every change on the house is off at the start of every run.
/// <para>
/// It used to be remembered between runs, so a run could open with every click going straight to
/// the roof. Editing a scene is editing a document now; following along is asked for each time.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class PreferencesStayInTheirOwnFileTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _path = Path.Combine(
        Path.GetTempPath(), $"ledballoon-app-tests-{Guid.NewGuid():N}.json");

    [Fact]
    public void A_run_starts_with_changes_held_back_whatever_an_older_file_says() => ui.Run(() =>
    {
        AppPreferences older = AppPreferences.Load(_path);
        older.LiveSync = true;
        older.Save();

        var app = new MainViewModel(scanForControllers: false, AppPreferences.Load(_path));

        Assert.False(app.LiveSync);

        return Task.CompletedTask;
    });

    [Fact]
    public void Ticking_the_box_does_not_write_to_the_preferences() => ui.Run(() =>
    {
        var app = new MainViewModel(scanForControllers: false, AppPreferences.Load(_path));

        app.LiveSync = true;

        Assert.False(File.Exists(_path), $"{_path} should not have been written");

        return Task.CompletedTask;
    });

    public void Dispose()
    {
        GC.SuppressFinalize(this);

        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }
}
