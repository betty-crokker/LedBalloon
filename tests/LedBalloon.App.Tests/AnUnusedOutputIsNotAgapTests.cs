using System.Text;
using LedBalloon.App.ViewModels;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// LEDs a controller is set up for but nothing is plugged into are not LEDs a preset leaves dark.
/// <para>
/// North Lower's second output is configured for 30 LEDs that were never connected, so it reports 37
/// against the 7 really there. Every preset on it covers those 7 - and every one was listed as
/// "saved when the strip was shorter. 30 LEDs stay dark".
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class AnUnusedOutputIsNotAgapTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-unused-output-{Guid.NewGuid():N}.json");

    [Fact]
    public void A_preset_covering_every_run_is_not_listed() => ui.Run(async () =>
    {
        // The stand-in reports 10 LEDs; the house has one run of 5 on it, which the preset covers.
        using FakeController controller = FakeController.Start("Solid");

        controller.Files["presets.json"] = Encoding.UTF8.GetBytes(
            """
            {
              "0": {},
              "1": { "n": "Winter all 3", "on": true, "bri": 206,
                     "seg": [ { "id": 0, "start": 0, "stop": 5, "on": true, "fx": 39, "pal": 7 } ] }
            }
            """);

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences));

        app.Project.Segments.Add(new Segment
        {
            Id = "lower", Name = "North Lower 1", ControllerKey = FakeController.Key,
            Output = 1, Count = 5, SegmentId = 0,
        });

        await app.AddDeviceAsync(controller.Host, null);
        await app.LoadScheduleAsync();

        Assert.Empty(app.PresetGaps);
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
