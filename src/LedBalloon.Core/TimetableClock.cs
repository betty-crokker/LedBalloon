namespace LedBalloon.Core;

/// <summary>
/// When the lines of a timetable fire, worked out the way the controller works them out.
/// <para>
/// Used to say what the house is doing and why: a house found dark at startup is not a fault if the
/// 11:30 timer turned it off, and a house found showing Christmas is showing it because the sunset
/// timer put it there. Neither is knowable from the lights alone.
/// </para>
/// <para>
/// This is an account of what the timetable says, not a record of what happened. A controller that
/// was unplugged at the time never fired the line, and nothing here can tell.
/// </para>
/// </summary>
public static class TimetableClock
{
    /// <summary>
    /// The latest moment at or before <paramref name="now"/> that any of the lines fired.
    /// </summary>
    /// <param name="lines">The lines, each with whatever it fires.</param>
    /// <param name="now">The house's local time.</param>
    /// <param name="sun">Sunrise or sunset on a day, local; null when it is not known.</param>
    /// <returns>Null when nothing in the last year would have fired.</returns>
    /// <remarks>
    /// Two lines at the same minute both fire, the later one in the list last, which is the one
    /// that decides what the house ends up showing - so ties go to the later line.
    /// </remarks>
    public static (T What, DateTime At)? Last<T>(
        IReadOnlyList<(ScheduledChange When, T What)> lines,
        DateTime now,
        Func<DateOnly, SunTrigger, TimeOnly?> sun)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(sun);

        DateOnly today = DateOnly.FromDateTime(now);

        // A year back, because a line can be limited to a few weeks of it: in July the last time a
        // December-only line fired was in January.
        for (int back = 0; back <= 366; back++)
        {
            DateOnly day = today.AddDays(-back);
            (T What, DateTime At)? best = null;

            foreach ((ScheduledChange when, T what) in lines)
            {
                if (FiresOn(when, day, sun) is not { } time)
                {
                    continue;
                }

                DateTime at = day.ToDateTime(time);

                if (at <= now && (best is null || at >= best.Value.At))
                {
                    best = (what, at);
                }
            }

            if (best is not null)
            {
                return best;
            }
        }

        return null;
    }

    /// <summary>The first moment after <paramref name="now"/> that any of the lines fires.</summary>
    /// <inheritdoc cref="Last{T}" path="/param"/>
    public static (T What, DateTime At)? Next<T>(
        IReadOnlyList<(ScheduledChange When, T What)> lines,
        DateTime now,
        Func<DateOnly, SunTrigger, TimeOnly?> sun)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(sun);

        DateOnly today = DateOnly.FromDateTime(now);

        for (int ahead = 0; ahead <= 366; ahead++)
        {
            DateOnly day = today.AddDays(ahead);
            (T What, DateTime At)? best = null;

            foreach ((ScheduledChange when, T what) in lines)
            {
                if (FiresOn(when, day, sun) is not { } time)
                {
                    continue;
                }

                DateTime at = day.ToDateTime(time);

                // Ties to the later line here too: it is the one the house ends up showing.
                if (at > now && (best is null || at <= best.Value.At))
                {
                    best = (what, at);
                }
            }

            if (best is not null)
            {
                return best;
            }
        }

        return null;
    }

    /// <summary>The time of day a line fires on <paramref name="day"/>, or null when it does not.</summary>
    public static TimeOnly? FiresOn(
        ScheduledChange line,
        DateOnly day,
        Func<DateOnly, SunTrigger, TimeOnly?> sun)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(sun);

        if (!line.Enabled)
        {
            return null;
        }

        // WLED's bit 0 is Monday; .NET's 0 is Sunday.
        int bit = ((int)day.DayOfWeek + 6) % 7;

        if ((line.DaysOfWeek & (1 << bit)) == 0 ||
            !InDateRange(line.StartMonth, line.StartDay, line.EndMonth, line.EndDay, day))
        {
            return null;
        }

        if (line.Sun == SunTrigger.None)
        {
            return new TimeOnly(Math.Clamp(line.Hour, 0, 23), Math.Clamp(line.Minute, 0, 59));
        }

        // The minute on a sun line is an offset from it, as WLED reads it.
        return sun(day, line.Sun)?.AddMinutes(line.Minute);
    }

    /// <summary>
    /// WLED's own <c>isTodayInDateRange</c>, case for case, so a range that wraps the new year or
    /// sits inside one month means here what it means on the controller.
    /// </summary>
    private static bool InDateRange(int monthStart, int dayStart, int monthEnd, int dayEnd, DateOnly today)
    {
        if (monthStart == 0 || dayStart == 0)
        {
            return true;
        }

        if (monthEnd == 0)
        {
            monthEnd = monthStart;
        }

        if (dayEnd == 0)
        {
            dayEnd = 31;
        }

        int d = today.Day;
        int m = today.Month;

        if (monthStart < monthEnd)
        {
            if (m > monthStart && m < monthEnd)
            {
                return true;
            }

            if (m == monthStart)
            {
                return d >= dayStart;
            }

            return m == monthEnd && d <= dayEnd;
        }

        if (monthEnd < monthStart)
        {
            if (m > monthStart || m < monthEnd)
            {
                return true;
            }

            if (m == monthStart)
            {
                return d >= dayStart;
            }

            return m == monthEnd && d <= dayEnd;
        }

        if (dayEnd < dayStart)
        {
            return m != monthStart || d <= dayEnd || d >= dayStart;
        }

        return m == monthStart && d >= dayStart && d <= dayEnd;
    }

    /// <summary>
    /// Sunrise or sunset on a day at a place, in UTC, or null when the sun does not do it that day.
    /// </summary>
    /// <remarks>
    /// NOAA's short-form equations. Good to a minute or two, which is what is wanted: this decides
    /// which timer fired last, and only gets it wrong in the minute either side of one firing.
    /// </remarks>
    public static DateTime? SunUtc(DateOnly day, HouseLocation where, SunTrigger which)
    {
        if (which == SunTrigger.None)
        {
            return null;
        }

        double gamma = 2 * Math.PI / 365 * (day.DayOfYear - 1);

        double eqTime = 229.18 * (0.000075
            + 0.001868 * Math.Cos(gamma) - 0.032077 * Math.Sin(gamma)
            - 0.014615 * Math.Cos(2 * gamma) - 0.040849 * Math.Sin(2 * gamma));

        double decl = 0.006918
            - 0.399912 * Math.Cos(gamma) + 0.070257 * Math.Sin(gamma)
            - 0.006758 * Math.Cos(2 * gamma) + 0.000907 * Math.Sin(2 * gamma)
            - 0.002697 * Math.Cos(3 * gamma) + 0.00148 * Math.Sin(3 * gamma);

        double lat = where.Latitude * Math.PI / 180;
        double zenith = 90.833 * Math.PI / 180;

        double cosH = Math.Cos(zenith) / (Math.Cos(lat) * Math.Cos(decl)) - Math.Tan(lat) * Math.Tan(decl);

        if (cosH is > 1 or < -1)
        {
            return null;
        }

        double ha = Math.Acos(cosH) * 180 / Math.PI;

        double minutes = which == SunTrigger.Sunrise
            ? 720 - 4 * (where.Longitude + ha) - eqTime
            : 720 - 4 * (where.Longitude - ha) - eqTime;

        return day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddMinutes(minutes);
    }

    /// <summary>Sunrise or sunset on a local day, as a local time of day.</summary>
    public static TimeOnly? SunLocal(DateOnly day, HouseLocation where, SunTrigger which, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        // Computed for the UTC day of the same date. West of Greenwich the evening is already the
        // next UTC day, but the sun moves too little in a few hours for that to matter.
        return SunUtc(day, where, which) is { } utc
            ? TimeOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, zone))
            : null;
    }
}
