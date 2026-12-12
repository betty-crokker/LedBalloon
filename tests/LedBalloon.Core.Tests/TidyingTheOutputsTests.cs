using System.Text.Json.Nodes;
using Xunit;

namespace LedBalloon.Core.Tests;

/// <summary>
/// A controller's outputs made exactly what its segments say, the segments being the master copy.
/// <para>
/// North Lower drove 30 LEDs on a GPIO 2 nothing was ever plugged into, and reported 37 against the
/// 7 really there - because the length writer leaves an output the segments say nothing about as it
/// was. Tidying takes the empty ones at the end away.
/// </para>
/// </summary>
public class TidyingTheOutputsTests
{
    /// <summary>South as it stands: 25 LEDs on GPIO 16, 285 on GPIO 2.</summary>
    private static JsonObject Config() =>
        (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine("Fixtures", "wled-0.15.3-two-outputs.json")))!;

    private static JsonArray Outputs(JsonObject config) => (JsonArray)config["hw"]!["led"]!["ins"]!;

    [Fact]
    public void An_empty_output_at_the_end_is_taken_away()
    {
        JsonObject config = Config();

        Assert.True(LedOutputWriter.Tidy(config, [7, 0]));

        JsonObject only = Assert.IsType<JsonObject>(Assert.Single(Outputs(config)));
        Assert.Equal(7, only["len"]!.GetValue<int>());
        Assert.Equal(7, config["hw"]!["led"]!["total"]!.GetValue<int>());

        // The rest of the document is left as it was: it is posted back whole.
        Assert.Equal(42, config["hw"]!["led"]!["fps"]!.GetValue<int>());
    }

    [Fact]
    public void An_output_past_what_the_segments_mention_counts_as_empty()
    {
        JsonObject config = Config();

        Assert.True(LedOutputWriter.Tidy(config, [7]));
        Assert.Single(Outputs(config));
    }

    [Fact]
    public void An_empty_one_in_the_middle_stays_so_the_ones_after_keep_their_numbers()
    {
        JsonObject config = Config();
        Outputs(config).Add(Outputs(config)[1]!.DeepClone());

        Assert.True(LedOutputWriter.Tidy(config, [25, 0, 40]));

        Assert.Equal(3, Outputs(config).Count);
        Assert.Equal(285, Outputs(config)[1]!["len"]!.GetValue<int>());
        Assert.Equal(40, Outputs(config)[2]!["len"]!.GetValue<int>());
    }

    [Fact]
    public void Nothing_described_at_all_touches_nothing()
    {
        JsonObject config = Config();

        Assert.False(LedOutputWriter.Tidy(config, [0, 0]));
        Assert.Equal(2, Outputs(config).Count);
    }

    [Fact]
    public void A_controller_that_agrees_is_not_written()
    {
        Assert.False(LedOutputWriter.Tidy(Config(), [25, 285]));
    }

    [Fact]
    public void What_would_change_is_said_in_words()
    {
        LedBus[] northLower = [new(0, 7, [16], 1, false), new(7, 30, [2], 0, false)];

        Assert.Equal(
            ["output 2 (GPIO 2) is set up for 30 LEDs with no stretches on it"],
            LedOutputWriter.Differences(northLower, [7, 0]));

        Assert.Equal(
            ["output 1 (GPIO 16) is set up for 7 LEDs, but its stretches add up to 10"],
            LedOutputWriter.Differences([northLower[0]], [10]));

        Assert.Empty(LedOutputWriter.Differences([northLower[0]], [7]));
    }
}
