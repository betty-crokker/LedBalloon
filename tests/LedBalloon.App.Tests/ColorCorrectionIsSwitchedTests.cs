using System.Text.Json.Nodes;
using LedBalloon.App.ViewModels;
using LedBalloon.Core;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// Each controller's color correction is shown on its card in Setup and can be switched there. Two
/// controllers had lost theirs, and a pale gray came up on the house far brighter than picked.
/// </summary>
[Collection(UiThreadCollection.Name)]
public class ColorCorrectionIsSwitchedTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-gamma-{Guid.NewGuid():N}.json");

    [Theory]
    [InlineData("""{"bri":1,"col":1,"val":2.8}""", false, 2.8)]
    [InlineData("""{"bri":1,"col":1,"val":2.2}""", false, 2.2)]
    [InlineData("""{"bri":1,"col":1,"val":1}""", false, 2.8)]
    [InlineData("""{"bri":2.8,"col":2.8,"val":2.8}""", true, 1)]
    public void It_is_read_and_switched_with_the_rest_left_alone(string gamma, bool before, double written) =>
        ui.Run(async () =>
        {
            using FakeController controller = FakeController.Start("Solid");
            controller.Configuration = $$"""{"hw":{"led":{"fps":42,"total":10} },"light":{"scale-bri":100,"gc":{{gamma}} } }""";
            double brightness = Number(controller, "bri");

            (MainViewModel app, DeviceViewModel device) = await ConnectAsync(controller);
            Assert.Equal(before, device.ColorCorrection);
            Assert.Equal(before, app.FrameTimes![FakeController.Key].CorrectsColors);
            Assert.Same(device, app.Coverage.Single().Device);

            await app.ToggleColorCorrectionCommand.ExecuteAsync(device);

            Assert.Equal(!before, device.ColorCorrection);
            Assert.Equal(!before, app.FrameTimes![FakeController.Key].CorrectsColors);
            Assert.Equal(written, Number(controller, "col"));
            Assert.Equal(brightness, Number(controller, "bri"));
            Assert.Equal(42, JsonNode.Parse(controller.Configuration)!["hw"]!["led"]!["fps"]!.GetValue<int>());
        });

    [Fact]
    public void A_controller_that_does_not_say_is_not_offered_it() => ui.Run(async () =>
    {
        using FakeController controller = FakeController.Start("Solid");
        (_, DeviceViewModel device) = await ConnectAsync(controller);

        Assert.False(device.HasColorCorrection);
    });

    [Fact]
    public void One_that_has_gone_keeps_its_switch_where_it_was() => ui.Run(async () =>
    {
        FakeController controller = FakeController.Start("Solid");
        controller.Configuration = """{"hw":{"led":{"fps":42}},"light":{"gc":{"bri":1,"col":1,"val":2.8}}}""";
        (MainViewModel app, DeviceViewModel device) = await ConnectAsync(controller);
        controller.Dispose();

        await app.ToggleColorCorrectionCommand.ExecuteAsync(device);

        Assert.False(device.ColorCorrection);
        Assert.StartsWith("Could not change color correction", app.Status, StringComparison.Ordinal);
    });

    private static double Number(FakeController controller, string key) =>
        JsonNode.Parse(controller.Configuration)!["light"]!["gc"]![key]!.GetValue<double>();

    private async Task<(MainViewModel App, DeviceViewModel Device)> ConnectAsync(FakeController controller)
    {
        var project = new LedBalloonProject
        {
            Segments = [new Segment { Id = "roof", Name = "Roof", ControllerKey = FakeController.Key, Output = 1, Count = 10 }],
        };
        controller.Files["ledballoon.json"] =
            System.Text.Encoding.UTF8.GetBytes(ProjectChanges.Document(project).ToJsonString());

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences))
        {
            ConfigClientFor = host => new WledConfigClient(host) { SettleBeforeRestoring = TimeSpan.Zero },
        };

        await app.AddDeviceAsync(controller.Host, null);
        await app.LoadProjectCommand.ExecuteAsync(null);
        return (app, app.Devices.Single());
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
