using System.Globalization;
using System.Text.Json.Serialization;
using LedBalloon.Core.Models;

namespace LedBalloon.Core.Layout;

/// <summary>
/// A palette that belongs to the house rather than to any one controller.
/// <para>
/// WLED keeps a custom palette as a file on one box and knows it only by its position there, counted
/// down from 255 - so "palette 254" was North's second file and South's second file, two different
/// gradients under one number, and a scene that said 254 meant whatever the box it landed on happened
/// to hold. Kept here instead, in the layout that is mirrored onto every controller, every palette is
/// the same palette everywhere and is offered on every controller alike.
/// </para>
/// <para>
/// The controllers' own files become a cache of these: a palette is written to a box the first time
/// something there uses it, and its number on that box is worked out at the moment it is sent.
/// </para>
/// </summary>
public sealed class HousePalette
{
    /// <summary>
    /// Its number in this house, from <see cref="HousePalettes.FirstId"/> up. Stored in a scene or a
    /// look wherever a built-in palette's number would go, and never sent to a controller as it is.
    /// </summary>
    [JsonPropertyName("id")] public int Id { get; set; }

    [JsonPropertyName("name")] public string Name { get; set; } = "Palette";

    /// <summary>The colours, lowest position first.</summary>
    [JsonPropertyName("stops")] public List<HousePaletteStop> Stops { get; set; } = [];

    /// <summary>The colours as the gradient they describe.</summary>
    [JsonIgnore]
    public IReadOnlyList<PaletteStop> Gradient
    {
        get => [.. Stops.Select(s => s.ToStop()).OrderBy(s => s.Position)];
        set => Stops = [.. value.OrderBy(s => s.Position).Select(HousePaletteStop.From)];
    }

    /// <summary>The file a controller would keep it in.</summary>
    public byte[] File() => CustomPaletteFile.Write(Gradient);

    /// <summary>True when a controller's file holds exactly these colours.</summary>
    public bool IsIn(ReadOnlySpan<byte> file) => HousePalettes.Same(Gradient, CustomPaletteFile.Parse(file));

    public override string ToString() => Name;
}

/// <summary>One colour in a <see cref="HousePalette"/>.</summary>
public sealed class HousePaletteStop
{
    /// <summary>Where it sits, 0 to 255.</summary>
    [JsonPropertyName("at")] public byte At { get; set; }

    /// <summary>Six hex digits, the way WLED's own palette files write it.</summary>
    [JsonPropertyName("color")] public string Color { get; set; } = "000000";

    public PaletteStop ToStop() =>
        new(At, RgbColor.TryParse(Color, out RgbColor parsed) ? parsed : default);

    public static HousePaletteStop From(PaletteStop stop) => new()
    {
        At = stop.Position,
        Color = string.Create(
            CultureInfo.InvariantCulture,
            $"{stop.Color.R:x2}{stop.Color.G:x2}{stop.Color.B:x2}"),
    };
}
