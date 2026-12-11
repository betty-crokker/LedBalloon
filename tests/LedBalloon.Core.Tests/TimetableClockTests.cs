using LedBalloon.Core;
using Xunit;

namespace LedBalloon.Core.Tests;

/// <summary>
/// Working out which timer last fired and which fires next, the way the controller decides it.
/// </summary>
public class TimetableClockTests
{
    private static ScheduledChange At(int hour, int minute, int days = 0x7F) =>
        new(true, hour, minute, 1, days, SunTrigger.None);

    private static ScheduledChange AtSun(SunTrigger sun) =>
        new(true, 0, 0, 1, 0x7F, sun);

    /// <summary>A fixed sunset at 17:00 and sunrise at 07:00, so the arithmetic is the test.</summary>
    private static TimeOnly? FixedSun(DateOnly day, SunTrigger which) =>
        which == SunTrigger.Sunset ? new TimeOnly(17, 0) : new TimeOnly(7, 0);

    private static readonly (ScheduledChange, string)[] Evening =
    [
        (AtSun(SunTrigger.Sunset), "Christmas"),
        (At(23, 30), "off"),
    ];

    [Fact]
    public void Late_at_night_the_off_timer_is_the_last()
    {
        var now = new DateTime(2026, 12, 11, 23, 45, 0);

        (string What, DateTime At)? last = TimetableClock.Last(Evening, now, FixedSun);

        Assert.Equal("off", last?.What);
        Assert.Equal(new DateTime(2026, 12, 11, 23, 30, 0), last?.At);
    }

    [Fact]
    public void In_the_morning_the_last_timer_was_last_night()
    {
        var now = new DateTime(2026, 12, 11, 9, 0, 0);

        (string What, DateTime At)? last = TimetableClock.Last(Evening, now, FixedSun);

        Assert.Equal("off", last?.What);
        Assert.Equal(new DateTime(2026, 12, 10, 23, 30, 0), last?.At);
    }

    [Fact]
    public void After_sunset_the_scene_is_the_last_and_off_is_next()
    {
        var now = new DateTime(2026, 12, 11, 18, 0, 0);

        Assert.Equal("Christmas", TimetableClock.Last(Evening, now, FixedSun)?.What);

        (string What, DateTime At)? next = TimetableClock.Next(Evening, now, FixedSun);
        Assert.Equal("off", next?.What);
        Assert.Equal(new DateTime(2026, 12, 11, 23, 30, 0), next?.At);
    }

    [Fact]
    public void A_line_that_is_switched_off_never_fires()
    {
        (ScheduledChange, string)[] lines = [(At(23, 30) with { Enabled = false }, "off")];

        Assert.Null(TimetableClock.Last(lines, new DateTime(2026, 12, 11, 23, 45, 0), FixedSun));
    }

    [Fact]
    public void Days_of_the_week_count_from_Monday()
    {
        // Bit 0 alone: Mondays. 2026-12-11 is a Friday, so the last firing was Monday the 7th.
        (ScheduledChange, string)[] lines = [(At(20, 0, days: 0x01), "Monday")];

        (string What, DateTime At)? last =
            TimetableClock.Last(lines, new DateTime(2026, 12, 11, 21, 0, 0), FixedSun);

        Assert.Equal(new DateTime(2026, 12, 7, 20, 0, 0), last?.At);
    }

    [Fact]
    public void A_range_across_the_new_year_is_read_the_way_WLED_reads_it()
    {
        ScheduledChange festive = At(18, 0) with { StartMonth = 12, StartDay = 1, EndMonth = 1, EndDay = 6 };

        Assert.NotNull(TimetableClock.FiresOn(festive, new DateOnly(2026, 12, 25), FixedSun));
        Assert.NotNull(TimetableClock.FiresOn(festive, new DateOnly(2027, 1, 6), FixedSun));
        Assert.Null(TimetableClock.FiresOn(festive, new DateOnly(2027, 1, 7), FixedSun));
        Assert.Null(TimetableClock.FiresOn(festive, new DateOnly(2026, 11, 30), FixedSun));

        // In July it last fired on the sixth of January.
        (ScheduledChange, string)[] lines = [(festive, "Christmas")];
        Assert.Equal(
            new DateTime(2027, 1, 6, 18, 0, 0),
            TimetableClock.Last(lines, new DateTime(2027, 7, 1, 12, 0, 0), FixedSun)?.At);
    }

    [Fact]
    public void A_sun_line_with_no_known_sun_never_fires()
    {
        (ScheduledChange, string)[] lines = [(AtSun(SunTrigger.Sunset), "Christmas")];

        Assert.Null(TimetableClock.Last(lines, new DateTime(2026, 12, 11, 23, 0, 0), (_, _) => null));
    }

    [Fact]
    public void Two_lines_at_one_minute_go_to_the_later_line()
    {
        (ScheduledChange, string)[] lines = [(At(20, 0), "first"), (At(20, 0), "second")];
        var now = new DateTime(2026, 12, 11, 21, 0, 0);

        Assert.Equal("second", TimetableClock.Last(lines, now, FixedSun)?.What);
        Assert.Equal("second", TimetableClock.Next(lines, now, FixedSun)?.What);
    }

    [Fact]
    public void Sunrise_and_sunset_in_London_at_midsummer()
    {
        // Published times for 21 June 2026: sunrise 03:43 UTC, sunset 20:21 UTC.
        var london = new HouseLocation(51.5074, -0.1278);
        var day = new DateOnly(2026, 6, 21);

        DateTime rise = TimetableClock.SunUtc(day, london, SunTrigger.Sunrise)!.Value;
        DateTime set = TimetableClock.SunUtc(day, london, SunTrigger.Sunset)!.Value;

        Assert.InRange(rise, day.ToDateTime(new TimeOnly(3, 40)), day.ToDateTime(new TimeOnly(3, 47)));
        Assert.InRange(set, day.ToDateTime(new TimeOnly(20, 18)), day.ToDateTime(new TimeOnly(20, 25)));
    }

    [Fact]
    public void Sunset_west_of_Greenwich_is_the_same_local_evening()
    {
        // Denver, mid-December: sunset about 16:38 local, which is 23:38 UTC the same day.
        var denver = new HouseLocation(39.7392, -104.9903);
        var day = new DateOnly(2026, 12, 11);
        TimeZoneInfo mountain = TimeZoneInfo.CreateCustomTimeZone("MST", TimeSpan.FromHours(-7), "MST", "MST");

        TimeOnly set = TimetableClock.SunLocal(day, denver, SunTrigger.Sunset, mountain)!.Value;

        Assert.InRange(set, new TimeOnly(16, 30), new TimeOnly(16, 45));
    }

    [Fact]
    public void No_sunset_at_the_pole_in_midsummer()
    {
        Assert.Null(TimetableClock.SunUtc(
            new DateOnly(2026, 6, 21), new HouseLocation(89, 0), SunTrigger.Sunset));
    }
}
