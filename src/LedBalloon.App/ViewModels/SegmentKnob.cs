using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LedBalloon.App.ViewModels;

/// <summary>
/// One of an effect's three extra sliders, under the name the effect gives it.
/// </summary>
/// <remarks>
/// WLED gives every effect five sliders and three tick boxes. The first two sliders are the ones
/// everybody knows - speed and intensity - and the other six were parsed out of the metadata here
/// for months and shown to nobody, which left any effect whose character lives in one of them half
/// reachable. Fire 2012's "Boost", Palette's "Rotation", Blends' "Blend speed".
/// </remarks>
public sealed partial class SegmentKnob : ObservableObject
{
    private readonly Action<int, byte>? _set;

    public SegmentKnob(int index, string label, byte value, Action<int, byte>? set = null)
    {
        Index = index;
        Label = label;
        _value = value;
        _set = set;
    }

    /// <summary>Which of the three it is, zero first - c1, c2 and c3 on the wire.</summary>
    public int Index { get; }

    public string Label { get; }

    [ObservableProperty] private double _value;

    partial void OnValueChanged(double value) =>
        _set?.Invoke(Index, (byte)Math.Clamp(value, 0, 255));
}

/// <summary>
/// One of an effect's three tick boxes, under the name the effect gives it.
/// </summary>
/// <remarks>
/// Not a lesser kind of slider. Palette's first box is "Animate Shift", and whether it is ticked is
/// the difference between a gradient lying across the run and one scrolling along it - which is a
/// bigger difference than anything either of its sliders makes.
/// </remarks>
public sealed partial class SegmentSwitch : ObservableObject
{
    private readonly Action<int, bool>? _set;

    public SegmentSwitch(
        int index, string label, bool on, Action<int, bool>? set = null, string? hint = null)
    {
        Index = index;
        Label = label;
        Hint = hint ?? string.Empty;
        _on = on;
        _set = set;
    }

    /// <summary>Which of the three it is, zero first - o1, o2 and o3 on the wire.</summary>
    public int Index { get; }

    public string Label { get; }

    /// <summary>What ticking it does, in a line, for the boxes whose name does not say; else empty.</summary>
    public string Hint { get; }

    public bool HasHint => Hint.Length > 0;

    /// <summary>
    /// The line under a tick box, for the ones whose name is shorthand.
    /// </summary>
    /// <remarks>
    /// "Overlay" is on twenty of WLED 0.15.3's effects and means the same in all of them: ticked,
    /// the effect skips filling the segment and draws only its moving parts, over whatever those
    /// LEDs already hold - which is how one effect is layered on a segment underneath. With nothing
    /// underneath, what was last shown is left there and the effect piles up on top of it, which is
    /// not something anybody guesses from the word. Glitter's case is said in its own terms because
    /// there the thing skipped is the palette, which sits directly above in the editor.
    /// </remarks>
    public static string? HintFor(string? effect, string label) => (effect, label) switch
    {
        ("Glitter", "Overlay") =>
            "Ticked, the palette is not drawn: only the sparkles are, on top of whatever these " +
            "LEDs already show. Leave it unticked for sparkles over the palette.",
        // Twinklefox and Twinklecat's first box. Unticked, a twinkle on its way out loses some green
        // and more blue as it dims - "the way that incandescent bulbs fade toward red", as the
        // firmware's own comment has it. Ticked skips that, so it fades in its own color.
        ("Twinklefox" or "Twinklecat", "Cool") =>
            "Unticked, each twinkle turns a little redder as it fades, like an old filament bulb " +
            "dimming. Ticked, twinkles fade out in their own color.",
        (_, "Overlay") =>
            "Ticked, the effect does not paint a background: only its moving parts are drawn, on " +
            "top of whatever these LEDs already show. For layering over another segment; leave " +
            "it unticked otherwise.",
        _ => null,
    };

    [ObservableProperty] private bool _on;

    partial void OnOnChanged(bool value) => _set?.Invoke(Index, value);
}
