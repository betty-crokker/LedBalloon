using Xunit;

namespace LedBalloon.Core.Tests;

/// <summary>
/// A controller keeping the wrong time is named, with what is wrong about it.
/// <para>
/// North Lower sat at 1970 with time sync off, 0, 0 and UTC, so its sunset timer recalled its scene
/// at a time that meant nothing - while its timetable and its preset both read right.
/// </para>
/// </summary>
public class AwrongClockIsNamedTests
{
    private static readonly HouseLocation House = new(40.02, -105.27);
    private const int Mountain = 6;

    [Fact]
    public void North_Lower_as_it_was_is_wrong_three_ways()
    {
        var clock = new ControllerClock(null, 0, Syncing: false);

        Assert.Equal(
            "North Lower never sets its clock, has not been told where it is and is on a different " +
            "time zone (UTC), so its timers go off at the wrong times.",
            clock.Describe("North Lower", House, Mountain));
    }

    [Fact]
    public void One_set_like_the_house_says_nothing()
    {
        // South is set a few kilometres from North; that is the same house.
        var clock = new ControllerClock(new HouseLocation(40.06, -105.17), Mountain, Syncing: true);

        Assert.Null(clock.Describe("South", House, Mountain));
    }

    [Fact]
    public void One_somewhere_else_says_where()
    {
        var clock = new ControllerClock(new HouseLocation(22.69, 114.28), Mountain, Syncing: true);

        Assert.Equal(
            "North thinks it is at 22.69, 114.28, so its timers go off at the wrong times.",
            clock.Describe("North", House, Mountain));
    }

    [Fact]
    public void A_house_nobody_has_located_still_hears_about_a_clock_that_is_not_set()
    {
        var clock = new ControllerClock(null, null, Syncing: false);

        Assert.Equal(
            "North never sets its clock and has not been told where it is, so its timers go off at " +
            "the wrong times.",
            clock.Describe("North", null, null));
    }
}
