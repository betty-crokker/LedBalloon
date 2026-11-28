using System.Text.Json;
using LedBalloon.Core;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// Writing a controller's configuration, and what that does to the lights.
/// <para>
/// On WLED 0.15.3 any post to <c>/json/cfg</c> resets every segment to its defaults - effect 0,
/// palette 0, the factory orange - even when the document is the one the controller already holds,
/// and without a reboot. Measured on North: Twinklecat and Stream, then its own configuration posted
/// back unchanged, then solid orange with its uptime unbroken.
/// </para>
/// <para>
/// And every save posted one, because the timetable was compared as written - ten slots, dates on
/// all of them - against the controller's copy, which keeps only the slots in use and no dates on the
/// sun ones. They never matched, so every save rewrote every timetable and blanked the house, while
/// the app went on showing the scene it had last sent.
/// </para>
/// </summary>
public class AconfigurationWriteLeavesTheLookAloneTests : IDisposable
{
    private readonly List<FakeController> _open = [];

    /// <summary>North's timetable exactly as North stores it: 23:00, then sunrise and sunset.</summary>
    private const string AsNorthHoldsIt =
        """
        {"hw":{"led":{"fps":42,"total":356,"ins":[{"start":0,"len":308},{"start":308,"len":48}]}},
         "def":{"ps":0,"on":false,"bri":128},
         "timers":{"cntdwn":{"en":false},"ins":[
           {"en":1,"hour":23,"min":0,"macro":3,"dow":127,"start":{"mon":1,"day":1},"end":{"mon":12,"day":31}},
           {"en":1,"hour":255,"min":0,"macro":11,"dow":127},
           {"en":1,"hour":255,"min":0,"macro":12,"dow":127}]}}
        """;

    private static readonly ScheduledChange[] NorthsTimetable =
    [
        new(true, 23, 0, 3, 127, SunTrigger.None),
        new(true, 255, 0, 11, 127, SunTrigger.Sunrise),
        new(true, 255, 0, 12, 127, SunTrigger.Sunset),
    ];

    private const string Showing =
        """
        {"on":true,"bri":248,"ps":-1,"pl":-1,"nl":{"on":false},"seg":[
          {"id":0,"start":0,"stop":308,"on":true,"fx":81,"pal":36,"sx":128,"col":[[44,35,49],[0,0,0],[0,0,0]]},
          {"id":1,"start":308,"stop":356,"on":true,"fx":39,"pal":36,"sx":169,"col":[[0,0,0],[0,0,0],[0,0,0]]}]}
        """;

    [Fact]
    public async Task An_unchanged_timetable_is_not_written()
    {
        FakeController controller = Start();

        Assert.False(await Client(controller).SetScheduleAsync(NorthsTimetable));
        Assert.Empty(controller.Posts);
    }

    [Fact]
    public async Task A_changed_one_still_is()
    {
        FakeController controller = Start();

        ScheduledChange[] later = [NorthsTimetable[0] with { Hour = 22 }, .. NorthsTimetable[1..]];

        Assert.True(await Client(controller).SetScheduleAsync(later));
        Assert.Contains("/json/cfg", controller.PostedTo);
    }

    [Fact]
    public async Task And_what_the_controller_was_showing_is_put_back_afterwards()
    {
        FakeController controller = Start();
        controller.StateReported = Showing;

        ScheduledChange[] later = [NorthsTimetable[0] with { Hour = 22 }, .. NorthsTimetable[1..]];

        Assert.True(await Client(controller).SetScheduleAsync(later));

        Assert.Equal(["/json/cfg", "/json/state"], controller.PostedTo);

        JsonElement restored = JsonDocument.Parse(controller.Posts[1]).RootElement;

        Assert.True(restored.GetProperty("on").GetBoolean());
        Assert.Equal(248, restored.GetProperty("bri").GetInt32());
        Assert.Equal(81, restored.GetProperty("seg")[0].GetProperty("fx").GetInt32());
        Assert.Equal(39, restored.GetProperty("seg")[1].GetProperty("fx").GetInt32());

        // The look and nothing else. Replaying a nightlight or a playlist is not putting anything back.
        Assert.False(restored.TryGetProperty("nl", out _));
        Assert.False(restored.TryGetProperty("pl", out _));
        Assert.False(restored.TryGetProperty("ps", out _));
    }

    private static WledConfigClient Client(FakeController controller) =>
        new(controller.Host) { SettleBeforeRestoring = TimeSpan.Zero };

    private FakeController Start()
    {
        FakeController controller = FakeController.Start(["Solid"], null, null, FakeController.Key);

        controller.Configuration = AsNorthHoldsIt;
        _open.Add(controller);

        return controller;
    }

    public void Dispose()
    {
        foreach (FakeController controller in _open)
        {
            controller.Dispose();
        }

        GC.SuppressFinalize(this);
    }
}
