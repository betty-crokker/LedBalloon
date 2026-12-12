using System.Text.Json.Nodes;
using LedBalloon.App.ViewModels;
using LedBalloon.Core;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// A controller whose outputs are not what its segments say is pointed out, and "Fix it" puts it
/// right - the segments being the master copy.
/// </summary>
[Collection(UiThreadCollection.Name)]
public class OutputsThatDisagreeAreTidiedTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-tidy-{Guid.NewGuid():N}.json");

    /// <summary>North Lower: 7 LEDs on GPIO 16, and 30 on a GPIO 2 nothing is plugged into.</summary>
    private const string NorthLower =
        """
        { "hw": { "led": { "fps": 42, "total": 37, "ins": [
            { "start": 0, "len": 7, "pin": [16], "order": 1, "rev": false, "type": 22 },
            { "start": 7, "len": 30, "pin": [2], "order": 0, "rev": false, "type": 22 } ] } } }
        """;

    [Fact]
    public void The_unused_output_is_named_and_fix_it_takes_it_away() => ui.Run(async () =>
    {
        using FakeController controller = FakeController.Start("Solid");
        controller.Configuration = NorthLower;

        var stored = new LedBalloonProject
        {
            Segments =
            [
                new Segment
                {
                    Id = "lower", Name = "North Lower 1", ControllerKey = FakeController.Key, Output = 1, Count = 7,
                },
            ],
        };

        controller.Files["ledballoon.json"] =
            System.Text.Encoding.UTF8.GetBytes(ProjectChanges.Document(stored).ToJsonString());

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences))
        {
            ConfigClientFor = host => new WledConfigClient(host) { SettleBeforeRestoring = TimeSpan.Zero },
        };

        await app.AddDeviceAsync(controller.Host, null);
        await app.LoadProjectCommand.ExecuteAsync(null);

        Assert.True(app.HasOutputTrouble, app.Status);
        Assert.Contains("output 2 (GPIO 2) is set up for 30 LEDs with no stretches on it", app.OutputTrouble);

        await app.TidyOutputsCommand.ExecuteAsync(null);

        JsonNode led = JsonNode.Parse(controller.Configuration)!["hw"]!["led"]!;
        Assert.Single((JsonArray)led["ins"]!);
        Assert.Equal(7, led["total"]!.GetValue<int>());
        Assert.Equal(42, led["fps"]!.GetValue<int>());

        Assert.False(app.HasOutputTrouble, app.OutputTrouble);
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
