using LedBalloon.App.Controls;
using LedBalloon.Core;
using LedBalloon.Core.Effects;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;
using Xunit;

namespace LedBalloon.App.Tests;

/// <summary>
/// An effect that changes the whole run at once, slowly, is stamped over seconds rather than a
/// fraction of one.
/// <para>
/// Colorloop on Under stairs at speed 28 with Icicles was a solid block of blue in the effect list:
/// eighteen frames a thirtieth of a second apart, and a colour loop at that speed does not get
/// anywhere in six tenths of a second.
/// </para>
/// </summary>
public class AslowEffectsStampShowsItChangingTests
{
    /// <summary>WLED's first nine effects, which is as far as Colorloop.</summary>
    private static readonly string[] Names =
        ["Solid", "Blink", "Breathe", "Wipe", "Wipe Random", "Random Colors", "Sweep", "Dynamic", "Colorloop"];

    private static readonly WledPalette Icicles = new()
    {
        Stops =
        [
            new PaletteStop(0, new RgbColor(0, 38, 255)),
            new PaletteStop(55, new RgbColor(3, 100, 255)),
            new PaletteStop(118, new RgbColor(23, 199, 255)),
            new PaletteStop(181, new RgbColor(100, 235, 255)),
            new PaletteStop(255, new RgbColor(255, 255, 255)),
        ],
    };

    private static WledSegment UnderStairs(int speed) => new()
    {
        Id = 1,
        Palette = HousePalettes.FirstId,
        Speed = (byte)speed,
        Intensity = 128,
        Colors = [[255, 160, 0], [0, 0, 0], [0, 0, 0]],
    };

    private static readonly ControllerTiming FortyTwoFps = new(24, 24);

    [Fact]
    public void Colorloop_at_a_low_speed_is_not_one_colour()
    {
        int[]? stamp = EffectThumbnail.Pixels(8, Names, UnderStairs(28), Icicles, FortyTwoFps);

        Assert.NotNull(stamp);
        Assert.False(EffectThumbnail.AllAlike(stamp));
    }

    [Fact]
    public void The_scenes_own_speed_does_not_change_the_stamp()
    {
        int[]? slow = EffectThumbnail.Pixels(8, Names, UnderStairs(28), Icicles, FortyTwoFps);
        int[]? fast = EffectThumbnail.Pixels(8, Names, UnderStairs(250), Icicles, FortyTwoFps);

        Assert.Equal(slow, fast);
    }

    [Fact]
    public void Solid_still_is()
    {
        int[]? stamp = EffectThumbnail.Pixels(0, Names, UnderStairs(28), Icicles, FortyTwoFps);

        Assert.NotNull(stamp);
        Assert.True(EffectThumbnail.AllAlike(stamp));
    }
}
