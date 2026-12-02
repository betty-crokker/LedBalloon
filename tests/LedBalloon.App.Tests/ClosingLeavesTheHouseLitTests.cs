using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// Closing the app leaves the house showing what it was showing.
/// <para>
/// It used to switch every controller off on the way out, a leftover from while the app was being
/// built. Winter all 3 was picked, the window closed, and the house was dark by the time anybody got
/// outside to look at it.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class ClosingLeavesTheHouseLitTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-closing-tests-{Guid.NewGuid():N}.json");

    [Fact]
    public void Shutting_down_switches_nothing_off() => ui.Run(async () =>
    {
        using FakeController controller = FakeController.Start("Solid");
        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        app.Project.Segments.Add(new Segment
        {
            Id = "porch", Name = "Porch", ControllerKey = FakeController.Key, Output = 1, Count = 5,
        });

        await app.AddDeviceAsync(controller.Host, null);
        int before = controller.Posts.Count;

        await app.ShutDownAsync();

        Assert.DoesNotContain(
            controller.Posts.Skip(before),
            post => post.Contains("\"on\":false", StringComparison.Ordinal));
    });

    public void Dispose()
    {
        GC.SuppressFinalize(this);

        if (File.Exists(_preferences))
        {
            File.Delete(_preferences);
        }
    }
}
