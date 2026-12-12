using System.Text.Json.Nodes;

namespace LedBalloon.Core;

/// <summary>
/// Puts the lengths of a controller's LED outputs into its configuration document.
/// <para>
/// Separated from the HTTP so it can be tested against a real <c>cfg.json</c> rather than against
/// hardware. The rule the whole file obeys is that the document is edited in place and posted back
/// whole: a partial post is not safe on 0.15.3, where a missing <c>hw.led.fps</c> is read as zero
/// and uncaps the frame rate.
/// </para>
/// </summary>
/// <summary>
/// The electrical facts about one LED output that no amount of looking at the layout can tell you.
/// <para>
/// Length is deliberately not here. That one is worked out from the runs plugged in, and offering
/// it as a field to type would be offering a way to disagree with them.
/// </para>
/// </summary>
/// <param name="ColorOrder">WLED's code: 0 GRB, 1 RGB, 2 BRG, 3 RBG, 4 BGR, 5 GBR.</param>
/// <param name="MilliampsPerLed">What one LED is budgeted at, for the power limiter.</param>
/// <param name="SkipFirst">LEDs at the head of the output that are wired but not used.</param>
/// <param name="OffRefresh">Keep refreshing this output while it is off.</param>
/// <remarks>
/// The output's own "reversed" flag is deliberately absent, and deliberately never written. It
/// flips the whole output, so on an output carrying more than one run it does not merely turn each
/// run around - it swaps which physical LEDs belong to which run. The same physical fact, a data
/// line entering at the far end, is already sayable in terms this app can show you: put the runs in
/// the other order and flip each one. Both of those are visible in the panel. That flag is not, and
/// the photo preview cannot see it, so it would quietly draw every run on the output backwards.
/// </remarks>
public sealed record LedOutputSettings(
    int ColorOrder,
    int MilliampsPerLed,
    int SkipFirst,
    bool OffRefresh);

public static class LedOutputWriter
{
    /// <summary>The colour orders WLED knows, in its own numbering.</summary>
    public static IReadOnlyList<string> ColorOrders { get; } =
        ["GRB", "RGB", "BRG", "RBG", "BGR", "GBR"];

    /// <summary>
    /// Puts one output's electrical settings into the configuration, leaving its length, its pin
    /// and every other output alone.
    /// </summary>
    /// <returns>True when something actually changed.</returns>
    public static bool ApplySettings(JsonObject configuration, int index, LedOutputSettings settings)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(settings);

        if (configuration["hw"]?["led"] is not JsonObject led ||
            led["ins"] is not JsonArray outputs ||
            index < 0 || index >= outputs.Count ||
            outputs[index] is not JsonObject output)
        {
            return false;
        }

        bool changed = Set(output, "order", Math.Clamp(settings.ColorOrder, 0, ColorOrders.Count - 1));
        changed |= Set(output, "ledma", Math.Clamp(settings.MilliampsPerLed, 0, 255));
        changed |= Set(output, "skip", Math.Max(0, settings.SkipFirst));
        changed |= SetFlag(output, "ref", settings.OffRefresh);

        // "rev" is left exactly as found - see the remarks on LedOutputSettings.
        return changed;
    }

    private static bool SetFlag(JsonObject holder, string key, bool value)
    {
        bool current = holder[key] is { } node &&
                       node.GetValueKind() is System.Text.Json.JsonValueKind.True;

        if (current == value && holder[key] is not null)
        {
            return false;
        }

        holder[key] = value;
        return true;
    }

    /// <summary>
    /// Sets each output's length, then recomputes everything that follows from it: where each
    /// output starts, the controller's total, and how the power budget is divided between them.
    /// </summary>
    /// <param name="configuration">A parsed <c>cfg.json</c>, edited in place.</param>
    /// <param name="lengths">
    /// Desired length per output, in the controller's own order. Outputs past the end of this list,
    /// and any entry of zero or less, keep the length they already have - the layout simply has
    /// nothing to say about them.
    /// </param>
    /// <returns>True when something actually changed, so a no-op never writes to flash.</returns>
    public static bool Apply(JsonObject configuration, IReadOnlyList<int> lengths)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(lengths);

        if (configuration["hw"]?["led"] is not JsonObject led ||
            led["ins"] is not JsonArray outputs ||
            outputs.Count == 0)
        {
            return false;
        }

        bool changed = false;
        int start = 0;

        for (int i = 0; i < outputs.Count; i++)
        {
            if (outputs[i] is not JsonObject output)
            {
                continue;
            }

            int current = Read(output, "len");
            int wanted = i < lengths.Count && lengths[i] > 0 ? lengths[i] : current;

            changed |= Set(output, "len", wanted);
            changed |= Set(output, "start", start);

            start += wanted;
        }

        changed |= Set(led, "total", start);

        // WLED's own settings page divides the power budget between the outputs by length, and the
        // controller stores the result rather than working it out again. Leaving the old split
        // behind would quietly limit the wrong output.
        int budget = Read(led, "maxpwr");

        if (budget > 0 && start > 0)
        {
            int allocated = 0;

            for (int i = 0; i < outputs.Count; i++)
            {
                if (outputs[i] is not JsonObject output)
                {
                    continue;
                }

                // The last one takes the remainder, so the parts always add back up to the whole.
                int share = i == outputs.Count - 1
                    ? budget - allocated
                    : (int)Math.Round((double)budget * Read(output, "len") / start);

                allocated += share;
                changed |= Set(output, "maxpwr", share);
            }
        }

        return changed;
    }

    /// <summary>
    /// Makes the controller's outputs exactly what the segments say: each one as long as the
    /// segments on it, and the outputs at the end that have no segments taken away.
    /// <para>
    /// The segments are the master copy. <see cref="Apply"/> leaves an output the layout says
    /// nothing about at whatever length it had, which is right while a save is in progress and
    /// wrong as the last word: North Lower's GPIO 2 was set up for 30 LEDs that were never
    /// plugged in, so the controller drove them and reported 37 against the 7 really there.
    /// </para>
    /// <para>
    /// Only from the end. Outputs are numbered by their place in the controller's list and the
    /// segments are filed by that number, so taking one out of the middle would move every
    /// segment after it onto the wrong output. An empty one in the middle is left as it is.
    /// </para>
    /// </summary>
    /// <param name="lengths">The segments' total per output, in the controller's order; 0 for none.</param>
    /// <returns>True when something changed.</returns>
    public static bool Tidy(JsonObject configuration, IReadOnlyList<int> lengths)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(lengths);

        if (configuration["hw"]?["led"] is not JsonObject led ||
            led["ins"] is not JsonArray outputs ||
            outputs.Count == 0 ||
            !lengths.Any(length => length > 0))
        {
            return false;
        }

        bool changed = false;

        // Never the last output standing: a controller with no output at all is a different job.
        while (outputs.Count > 1 && Wanted(lengths, outputs.Count - 1) <= 0)
        {
            outputs.RemoveAt(outputs.Count - 1);
            changed = true;
        }

        return Apply(configuration, lengths) | changed;
    }

    private static int Wanted(IReadOnlyList<int> lengths, int index) =>
        index < lengths.Count ? lengths[index] : 0;

    /// <summary>
    /// What <see cref="Tidy"/> would change, one sentence per output, or nothing when the controller
    /// already agrees with the segments.
    /// </summary>
    /// <param name="buses">The controller's outputs as it reports them.</param>
    /// <param name="lengths">The segments' total per output, in the controller's order; 0 for none.</param>
    public static IReadOnlyList<string> Differences(IReadOnlyList<LedBus> buses, IReadOnlyList<int> lengths)
    {
        ArgumentNullException.ThrowIfNull(buses);
        ArgumentNullException.ThrowIfNull(lengths);

        var said = new List<string>();

        if (!lengths.Any(length => length > 0))
        {
            return said;
        }

        // Which outputs would go: the empty ones at the end, never the last one left.
        int kept = buses.Count;
        while (kept > 1 && Wanted(lengths, kept - 1) <= 0)
        {
            kept--;
        }

        for (int i = 0; i < buses.Count; i++)
        {
            LedBus bus = buses[i];
            string name = bus.Pins.Length > 0
                ? $"output {i + 1} (GPIO {string.Join(", ", bus.Pins)})"
                : $"output {i + 1}";
            int wanted = Wanted(lengths, i);

            if (i >= kept)
            {
                said.Add(bus.Length > 0
                    ? $"{name} is set up for {bus.Length} LEDs with no stretches on it"
                    : $"{name} has no stretches on it");
            }
            else if (wanted > 0 && bus.Length != wanted)
            {
                said.Add($"{name} is set up for {bus.Length} LEDs, but its stretches add up to {wanted}");
            }
        }

        return said;
    }

    private static int Read(JsonObject holder, string key) =>
        holder[key] is { } value && value.GetValueKind() is System.Text.Json.JsonValueKind.Number
            ? value.GetValue<int>()
            : 0;

    private static bool Set(JsonObject holder, string key, int value)
    {
        if (Read(holder, key) == value && holder[key] is not null)
        {
            return false;
        }

        holder[key] = value;
        return true;
    }
}
