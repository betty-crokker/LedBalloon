using LedBalloon.Core.Models;

namespace LedBalloon.Core.Effects;

/// <summary>
/// The controller's gamma table, for the effects that shape a brightness ramp with it.
/// <para>
/// Two quite different things in WLED reach for this table. One is output correction, applied to
/// every pixel on its way to the wire when the light settings ask for it - which the live preview
/// does not apply, or Twinkleup could not have matched the strip to the byte. The other is a handful
/// of effects using it as a curve: Fairytwinkle bends its rise and fall through it so a twinkle
/// looks like a filament warming rather than a linear ramp. Only the second is modelled here, and
/// only where an effect asks for it.
/// </para>
/// <para>
/// The firmware carries the table for gamma 2.8 precomputed and only recalculates it when the
/// setting differs. Both controllers here are set to 2.8, so this is the table as shipped rather
/// than something raised to a power at runtime - which also means it reproduces the rounding the
/// firmware baked in, not the rounding a fresh calculation would give.
/// </para>
/// </summary>
public static class Gamma
{
    private static readonly byte[] Table =
    [
          0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,
          0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   0,   1,   1,   1,   1,
          1,   1,   1,   1,   1,   1,   1,   1,   1,   2,   2,   2,   2,   2,   2,   2,
          2,   3,   3,   3,   3,   3,   3,   3,   4,   4,   4,   4,   4,   5,   5,   5,
          5,   6,   6,   6,   6,   7,   7,   7,   7,   8,   8,   8,   9,   9,   9,  10,
         10,  10,  11,  11,  11,  12,  12,  13,  13,  13,  14,  14,  15,  15,  16,  16,
         17,  17,  18,  18,  19,  19,  20,  20,  21,  21,  22,  22,  23,  24,  24,  25,
         25,  26,  27,  27,  28,  29,  29,  30,  31,  32,  32,  33,  34,  35,  35,  36,
         37,  38,  39,  39,  40,  41,  42,  43,  44,  45,  46,  47,  48,  49,  50,  50,
         51,  52,  54,  55,  56,  57,  58,  59,  60,  61,  62,  63,  64,  66,  67,  68,
         69,  70,  72,  73,  74,  75,  77,  78,  79,  81,  82,  83,  85,  86,  87,  89,
         90,  92,  93,  95,  96,  98,  99, 101, 102, 104, 105, 107, 109, 110, 112, 114,
        115, 117, 119, 120, 122, 124, 126, 127, 129, 131, 133, 135, 137, 138, 140, 142,
        144, 146, 148, 150, 152, 154, 156, 158, 160, 162, 164, 167, 169, 171, 173, 175,
        177, 180, 182, 184, 186, 189, 191, 193, 196, 198, 200, 203, 205, 208, 210, 213,
        215, 218, 220, 223, 225, 228, 231, 233, 236, 239, 241, 244, 247, 249, 252, 255,
    ];

    /// <summary>The table entry for <paramref name="value"/>.</summary>
    public static byte Correct(byte value) => Table[value];

    /// <summary>What a controller drives an LED at when it is asked for a color.</summary>
    /// <param name="corrects">Whether that controller has color correction on.</param>
    public static RgbColor Driven(RgbColor picked, bool corrects) => corrects
        ? new RgbColor(Correct(picked.R), Correct(picked.G), Correct(picked.B))
        : picked;

    /// <summary>
    /// The color on a screen that looks like an LED driven at this.
    /// </summary>
    /// <remarks>
    /// An LED driven at half gives half the light, and half the light looks like 186 on a screen,
    /// not 128. Drawn as it came, every preview was darker than the house: a gray picked at 183 is
    /// driven at 100 and looks much like 183 again, and was drawn at 100. With color correction off
    /// it is driven at 183 and looks nearly white, which is what the photo has to show.
    /// </remarks>
    public static RgbColor OnScreen(RgbColor driven) =>
        new(Screen[driven.R], Screen[driven.G], Screen[driven.B]);

    private static readonly byte[] Screen =
        [.. Enumerable.Range(0, 256).Select(v => (byte)Math.Round(Math.Pow(v / 255d, 1 / 2.2) * 255))];
}
