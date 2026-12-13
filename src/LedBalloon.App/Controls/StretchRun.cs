using System;
using System.Collections.Generic;
using System.Diagnostics;
using LedBalloon.Core;
using LedBalloon.Core.Effects;
using LedBalloon.Core.Models;

namespace LedBalloon.App.Controls;

/// <summary>
/// One stretch being played in the editor, shared by every bar that shows any of it.
/// <para>
/// Shared because a bar for the stretch and a bar for each of its segments have to be the same
/// moment of the same thing. Most effects worth layering are random, so two bars each playing their
/// own copy would show a twinkle on the segment that never appears on the stretch above it.
/// </para>
/// </summary>
public sealed class StretchRun
{
    /// <summary>Past this, more LEDs than any controller here can be wired to.</summary>
    private const int MostLeds = 2000;

    private readonly Stopwatch _since = Stopwatch.StartNew();
    private TimeSpan _last;
    private string _signature = string.Empty;

    /// <summary>The effect as it is running, or null when it is one the app cannot draw.</summary>
    public EffectSimulation? Simulation { get; private set; }

    /// <summary>How many times it has been thrown away and started again.</summary>
    public int Restarts { get; private set; }

    /// <summary>Carries on with what is playing, or starts again when anything it reads has changed.</summary>
    public void Show(
        WledSegment wled,
        int leds,
        IReadOnlyList<string>? effectNames,
        WledPalette? palette,
        IReadOnlyDictionary<int, WledPalette>? palettes,
        ControllerTiming? timing)
    {
        // The gradients arrive some seconds after the window does, so how many there are counts.
        string signature =
            $"{EffectLibrary.SignatureOf(wled, leds)}#{palette?.Stops.Count ?? -1}#{palettes?.Count ?? -1}#{effectNames?.Count ?? -1}#{timing?.CorrectsColors ?? true}";

        if (_signature == signature)
        {
            return;
        }

        _signature = signature;
        Restarts++;

        ControllerTiming known = timing is { IntervalMilliseconds: > 0 } reported
            ? reported
            : new ControllerTiming(EffectSimulation.DefaultFrameMilliseconds, FrameTime.MinimumFrameDelay);

        Simulation = EffectLibrary.Simulate(
            wled,
            Math.Min(leds, MostLeds),
            effectNames,
            palette,
            known.IntervalMilliseconds,
            known.FrameTimeMilliseconds,
            index => palettes?.GetValueOrDefault(index),
            known.CorrectsColors);
    }

    /// <summary>Plays up to now. Any number of bars can ask; only the first in a moment moves it.</summary>
    public void Advance()
    {
        TimeSpan now = _since.Elapsed;
        double passed = (now - _last).TotalMilliseconds;
        _last = now;
        Simulation?.Advance(passed);
    }
}
