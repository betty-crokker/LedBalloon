using System.Globalization;

namespace LedBalloon.Core;

/// <summary>
/// What one controller believes about where it is and what time it is.
/// <para>
/// Every timer runs on the controller's own clock, so a controller that never set it fires them
/// whenever its uptime says - North Lower sat at 3 January 1970 with no location and UTC, so its
/// sunset timer recalled "Winter all 3" at a time that meant nothing, and nothing said so.
/// </para>
/// </summary>
/// <param name="Where">Where it thinks it is, or null when it has not been told.</param>
/// <param name="TimeZone">Its WLED time zone number, or null when it will not say.</param>
/// <param name="Syncing">Whether it sets its clock from the network at all.</param>
public readonly record struct ControllerClock(HouseLocation? Where, int? TimeZone, bool Syncing)
{
    /// <summary>
    /// How far apart two controllers can be told they are before it is worth mentioning. Half a
    /// degree is tens of kilometres and a minute or two of sunset: two settings on one house that
    /// differ by less than that were typed at different times, not wrong.
    /// </summary>
    private const double Tolerance = 0.5;

    /// <summary>
    /// What is wrong with this controller's clock, against what the rest of the house says, as the
    /// pieces of one sentence. Empty when nothing is.
    /// </summary>
    /// <param name="houseWhere">Where the house is, or null when nobody knows yet.</param>
    /// <param name="houseZone">The house's time zone, or null when nobody knows yet.</param>
    public IReadOnlyList<string> Problems(HouseLocation? houseWhere, int? houseZone)
    {
        var problems = new List<string>();

        if (!Syncing)
        {
            problems.Add("never sets its clock");
        }

        if (Where is not { } where)
        {
            problems.Add("has not been told where it is");
        }
        else if (houseWhere is { } house &&
                 (Math.Abs(where.Latitude - house.Latitude) > Tolerance ||
                  Math.Abs(where.Longitude - house.Longitude) > Tolerance))
        {
            problems.Add($"thinks it is at {where}");
        }

        if (houseZone is { } zone && TimeZone != zone)
        {
            string named = WledTimeZone.ById(TimeZone)?.Name
                ?? (TimeZone?.ToString(CultureInfo.InvariantCulture) ?? "none");
            problems.Add($"is on a different time zone ({named})");
        }

        return problems;
    }

    /// <summary>
    /// The problems as a sentence about <paramref name="name"/>, or null when there are none.
    /// </summary>
    public string? Describe(string name, HouseLocation? houseWhere, int? houseZone)
    {
        IReadOnlyList<string> problems = Problems(houseWhere, houseZone);

        if (problems.Count == 0)
        {
            return null;
        }

        string listed = problems.Count == 1
            ? problems[0]
            : string.Join(", ", problems.Take(problems.Count - 1)) + " and " + problems[^1];

        return $"{name} {listed}, so its timers go off at the wrong times.";
    }
}
