using LedBalloon.Core.Effects;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.Core.Tests;

/// <summary>
/// The same color is a different brightness on a controller with color correction off, and the photo
/// and previews have to show the one the house will.
/// </summary>
[Collection(EngineCollection.Name)]
public class PicturesFollowColorCorrectionTests
{
    private static readonly string[] Effects = ["Solid"];

    [Theory]
    [InlineData("solid")]
    [InlineData("pattern")]
    [InlineData("leds")]
    public void A_gray_looks_as_picked_with_it_on_and_nearly_white_with_it_off(string how)
    {
        RgbColor on = Drawn(how, corrects: true);
        RgbColor off = Drawn(how, corrects: false);

        // What South itself drives them at, with it off: exactly what it was given.
        Assert.Equal(new RgbColor(183, 187, 184), off);
        Assert.Equal(new RgbColor(101, 107, 102), on);

        Assert.InRange(Gamma.OnScreen(on).G, 170, 187);
        Assert.InRange(Gamma.OnScreen(off).G, 215, 225);
    }

    [Fact]
    public void Dark_and_full_are_the_same_on_a_screen()
    {
        Assert.Equal(RgbColor.Black, Gamma.OnScreen(RgbColor.Black));
        Assert.Equal(new RgbColor(255, 255, 255), Gamma.OnScreen(new RgbColor(255, 255, 255)));
    }

    private static RgbColor Drawn(string how, bool corrects)
    {
        var run = new Segment { Count = 12 };
        var look = new Appearance { On = true, Effect = 0, Palette = 0, Primary = new RgbColor(183, 187, 184) };
        var wled = new WledSegment { Start = 0, Stop = 12 };

        if (how == "pattern")
        {
            look.Pattern = ["#B7BBB8", "#FF0000"];
        }

        SceneResolver.Wear(wled, run, look);

        if (how == "leds")
        {
            wled.Individual = ["B7BBB8"];
        }

        return EffectLibrary.Simulate(wled, 12, Effects, null, correctsColors: corrects)!.Segment.Pixels[0];
    }
}
