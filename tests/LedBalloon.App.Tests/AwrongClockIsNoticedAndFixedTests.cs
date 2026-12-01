using System.Text.Json.Nodes;
using LedBalloon.App.ViewModels;
using LedBalloon.Core;
using LedBalloon.Core.Layout;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// A controller keeping the wrong time is pointed out, and "Fix it" fixes that one and no other.
/// <para>
/// North Lower was never told the time: sync off, 0, 0 and UTC. Its sunset timer fired at a time
/// that meant nothing, the scene never came on, and the only sign anywhere was a line at the foot of
/// the controllers panel with nothing to press.
/// </para>
/// </summary>
[Collection(UiThreadCollection.Name)]
public class AwrongClockIsNoticedAndFixedTests(UiThreadFixture ui) : IDisposable
{
    private readonly string _preferences = Path.Combine(
        Path.GetTempPath(), $"ledballoon-clock-tests-{Guid.NewGuid():N}.json");

    private const string Right =
        """
        { "hw": { "led": { "fps": 42, "total": 10 } },
          "if": { "ntp": { "en": true, "host": "0.wled.pool.ntp.org", "tz": 6, "lt": 40.02, "ln": -105.27 } } }
        """;

    private const string NeverTold =
        """
        { "hw": { "led": { "fps": 42, "total": 7 } },
          "if": { "ntp": { "en": false, "host": "0.wled.pool.ntp.org", "tz": 0, "lt": 0, "ln": 0 } } }
        """;

    private const string Showing =
        """{ "on": true, "bri": 206, "seg": [ { "id": 0, "start": 0, "stop": 7, "fx": 39, "pal": 7 } ] }""";

    [Fact]
    public void The_one_that_was_never_told_is_named_and_fixed_alone() => ui.Run(async () =>
    {
        using FakeController north = FakeController.Start(["Solid"], null, null, "20e7c86a1be8");
        using FakeController lower = FakeController.Start(["Solid"], null, null, "a4f00f91809c");

        north.Configuration = Right;
        lower.Configuration = NeverTold;
        lower.StateReported = Showing;

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences))
        {
            ConfigClientFor = host => new WledConfigClient(host)
            {
                RestartGrace = TimeSpan.Zero,
                SettleBeforeRestoring = TimeSpan.Zero,
            },
        };

        await app.AddDeviceAsync(north.Host, null);
        await app.AddDeviceAsync(lower.Host, null);
        await app.LoadLocationAsync();

        // The house is where the controller that keeps time says, not 0, 0.
        Assert.Equal("40.02, -105.27", app.LocationPasted);
        Assert.True(app.HasClockTrouble);
        Assert.Contains("never sets its clock", app.ClockTrouble);
        Assert.Single(app.ClockTrouble.Split(Environment.NewLine));
        Assert.True(app.FixClocksCommand.CanExecute(null));

        int northPostsBefore = north.Posts.Count;
        await app.FixClocksCommand.ExecuteAsync(null);

        // Nothing written to the one already right.
        Assert.Equal(northPostsBefore, north.Posts.Count);

        // The whole configuration, with the clock set; then a restart to start it; then the look.
        var ntp = JsonNode.Parse(lower.Configuration)!["if"]!["ntp"]!;
        Assert.True(ntp["en"]!.GetValue<bool>());
        Assert.Equal(6, ntp["tz"]!.GetValue<int>());
        Assert.Equal(40.02, ntp["lt"]!.GetValue<double>());
        Assert.Equal(42, JsonNode.Parse(lower.Configuration)!["hw"]!["led"]!["fps"]!.GetValue<int>());

        IReadOnlyList<string> posts = lower.Posts;
        int restart = posts.ToList().FindIndex(p => p.Contains("\"rb\":true", StringComparison.Ordinal));
        Assert.True(restart > 0, string.Join(" | ", posts));
        Assert.Contains("\"fx\":39", posts[^1], StringComparison.Ordinal);

        // And having been fixed, it is no longer named. Read again the way the app does.
        Assert.False(app.HasClockTrouble, app.ClockTrouble);
    });

    [Fact]
    public void One_already_syncing_is_not_restarted() => ui.Run(async () =>
    {
        using FakeController north = FakeController.Start(["Solid"], null, null, "20e7c86a1be8");
        using FakeController lower = FakeController.Start(["Solid"], null, null, "a4f00f91809c");

        north.Configuration = Right;

        // Syncing, but in the wrong zone - the zone takes without a restart.
        lower.Configuration = Right.Replace("\"tz\": 6", "\"tz\": 0", StringComparison.Ordinal);

        MainViewModel app = new(scanForControllers: false, AppPreferences.Load(_preferences))
        {
            ConfigClientFor = host => new WledConfigClient(host)
            {
                RestartGrace = TimeSpan.Zero,
                SettleBeforeRestoring = TimeSpan.Zero,
            },
        };

        await app.AddDeviceAsync(north.Host, null);
        await app.AddDeviceAsync(lower.Host, null);
        await app.LoadLocationAsync();

        Assert.Contains("different time zone (UTC)", app.ClockTrouble);

        await app.FixClocksCommand.ExecuteAsync(null);

        Assert.DoesNotContain(lower.Posts, p => p.Contains("\"rb\"", StringComparison.Ordinal));
        Assert.False(app.HasClockTrouble, app.ClockTrouble);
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
