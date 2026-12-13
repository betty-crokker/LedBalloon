using System.Text.Json.Nodes;
using LedBalloon.Core;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// WLED takes what a configuration post leaves out as zero for a few settings, the frame rate and
/// the color correction among them, so a setting is only ever written with the rest around it.
/// </summary>
public class AsettingIsWrittenWholeTests
{
    [Fact]
    public async Task Listening_to_the_computer_leaves_the_color_correction_on()
    {
        using FakeController controller = FakeController.Start("Solid");
        controller.Configuration =
            """{"hw":{"led":{"fps":42}},"light":{"gc":{"bri":1,"col":2.8,"val":2.8}},"um":{"AudioReactive":{"enabled":true,"sync":{"port":11988,"mode":0}}}}""";

        int before = await new WledConfigClient(controller.Host).SetSoundSyncAsync(receive: true);

        JsonNode written = JsonNode.Parse(controller.Configuration)!;
        Assert.Equal(0, before);
        Assert.Equal(2, written["um"]!["AudioReactive"]!["sync"]!["mode"]!.GetValue<int>());
        Assert.True(written["um"]!["AudioReactive"]!["enabled"]!.GetValue<bool>());
        Assert.Equal(2.8, written["light"]!["gc"]!["col"]!.GetValue<double>());
        Assert.Equal(42, written["hw"]!["led"]!["fps"]!.GetValue<int>());
    }
}
