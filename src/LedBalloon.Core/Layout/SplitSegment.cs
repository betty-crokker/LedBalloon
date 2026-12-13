using System.Text.Json.Serialization;
using LedBalloon.Core.Models;

namespace LedBalloon.Core.Layout;

/// <summary>
/// One WLED segment of a stretch that a scene has split: which of the stretch's LEDs it draws, and
/// what it draws on them.
/// <para>
/// Everything WLED can do to lay a segment along a plain strip is here - a range, grouping, spacing,
/// offset, reverse and mirror - said in terms of the stretch rather than of the controller. LED 1 is
/// the stretch's LED 1, the end its effects start from, however it is wired and wherever it sits on
/// its output, so a stretch that moves or turns round takes its split with it.
/// </para>
/// </summary>
public sealed class SplitSegment : Appearance
{
    /// <summary>The first LED it may use, counted from 1 along the stretch.</summary>
    [JsonPropertyName("from")] public int First { get; set; } = 1;

    /// <summary>
    /// The last LED it may use, or null for the end of the stretch - so a stretch found to be ten
    /// LEDs longer than it was thought is still covered to its end.
    /// </summary>
    [JsonPropertyName("to")] public int? Last { get; set; }

    /// <summary>How many LEDs in a row to use before skipping. WLED draws them as one wide pixel.</summary>
    [JsonPropertyName("use")] public int Use { get; set; } = 1;

    /// <summary>How many LEDs to leave alone after those.</summary>
    [JsonPropertyName("skip")] public int Skip { get; set; }

    /// <summary>How far round its own range the segment is turned. WLED's offset.</summary>
    [JsonPropertyName("shift")] public int Shift { get; set; }

    /// <summary>Runs the effect from the segment's last LED to its first.</summary>
    [JsonPropertyName("backwards")] public bool Backwards { get; set; }

    /// <summary>Draws the effect on both halves at once, as each other's reflection.</summary>
    [JsonPropertyName("mirror")] public bool Mirror { get; set; }

    public SplitSegment Clone()
    {
        var copy = new SplitSegment
        {
            First = First,
            Last = Last,
            Use = Use,
            Skip = Skip,
            Shift = Shift,
            Backwards = Backwards,
            Mirror = Mirror,
        };
        CopyTo(copy);
        return copy;
    }

    /// <summary>True when both draw the same thing on the same LEDs.</summary>
    public bool Same(SplitSegment other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return First == other.First && Last == other.Last && Use == other.Use && Skip == other.Skip &&
               Shift == other.Shift && Backwards == other.Backwards && Mirror == other.Mirror &&
               Matches(other);
    }
}

/// <summary>Where a split's segments fall, both ways: onto the controller, and back from it.</summary>
public static class SplitGeometry
{
    /// <summary>WLED keeps grouping and spacing in a byte each.</summary>
    public const int MostInARow = 255;

    /// <summary>
    /// The bounds and layout of one split segment as WLED takes them, or null when none of its LEDs
    /// are on the stretch.
    /// </summary>
    /// <remarks>
    /// Every field is always written. The same segment number is a different segment in the next
    /// scene, and WLED keeps whatever it is not told about.
    /// </remarks>
    public static WledSegment? Place(Segment run, SplitSegment split)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(split);

        int first = Math.Max(split.First, 1) - 1;
        int length = Math.Min(split.Last ?? run.Count, run.Count) - first;

        if (length < 1)
        {
            return null;
        }

        int use = Math.Clamp(split.Use, 1, MostInARow);
        int skip = Math.Clamp(split.Skip, 0, MostInARow);

        // Running backwards, WLED counts its groups from the other end, so "every other LED" over an
        // even number of them would land on the ones it was meant to skip. Ending the range on the
        // last LED used makes both ends the same.
        if (skip > 0 && split.Shift == 0 && (split.Backwards || split.Mirror))
        {
            int groups = length / (use + skip);
            int left = length % (use + skip);

            if (left >= use)
            {
                length = (groups * (use + skip)) + use;
            }
            else if (groups > 0)
            {
                length = (groups * (use + skip)) - skip;
            }
        }

        // WLED 0.15.3 reads a reversed segment's LEDs back counting from its start, and draws them
        // counting from its end. The two agree only when the range stops on the last LED used: past
        // that, an effect that fades what is already there - Colortwinkles, most of the twinkles -
        // reads its neighbor's. On South a five-color pattern turned all one color, in blocks.
        else if (skip > 0 && split.Shift == 0 && run.Reverse)
        {
            int left = length % (use + skip);

            if (left == 0)
            {
                length -= skip;
            }
            else if (left > use)
            {
                length -= left - use;
            }
        }

        int start = run.Start + (run.Reverse ? run.Count - first - length : first);
        int shift = ((split.Shift % length) + length) % length;

        return new WledSegment
        {
            Start = start,
            Stop = start + length,
            Grouping = use,
            Spacing = skip,
            Offset = run.Reverse ? (length - shift) % length : shift,

            // A reflection is the same from both ends, so which way the stretch is wired does not
            // come into it.
            Reverse = split.Mirror ? split.Backwards : split.Backwards != run.Reverse,
            Mirror = split.Mirror,
        };
    }

    /// <summary>
    /// The LEDs each of a segment's pixels lights, as positions along the stretch counted from 0.
    /// </summary>
    /// <remarks>
    /// WLED's own arithmetic, from <c>Segment::setPixelColor</c>, so that what the preview draws is
    /// where the controller draws it, including the corners nobody would choose - a mirrored segment
    /// with an offset, or a group that runs off the end.
    /// </remarks>
    public static int[][] Covers(Segment run, WledSegment wled)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(wled);

        int start = wled.Start ?? run.Start;
        int stop = wled.Stop ?? run.StopExclusive;
        int length = stop - start;

        if (length < 1)
        {
            return [];
        }

        int use = Math.Max(wled.Grouping ?? 1, 1);
        int group = use + Math.Max(wled.Spacing ?? 0, 0);
        int offset = wled.Offset ?? 0;
        bool reverse = wled.Reverse ?? false;
        bool mirror = wled.Mirror ?? false;

        int pixels = (length + group - 1) / group;
        if (mirror)
        {
            pixels = (pixels + 1) / 2;
        }

        int[][] covers = new int[pixels][];
        var lit = new List<int>();

        void Light(int wire)
        {
            wire += offset;
            if (wire >= stop)
            {
                wire -= length;
            }

            int along = run.Reverse ? run.StopExclusive - 1 - wire : wire - run.Start;
            if (along >= 0 && along < run.Count)
            {
                lit.Add(along);
            }
        }

        for (int i = 0; i < pixels; i++)
        {
            int at = i * group;

            if (reverse)
            {
                at = mirror ? ((length - 1) / 2) - at : length - 1 - at;
            }

            at += start;
            lit.Clear();

            for (int j = 0; j < use; j++)
            {
                int wire = at + (reverse ? -j : j);

                if (wire < start || wire >= stop)
                {
                    continue;
                }

                if (mirror)
                {
                    Light(stop - wire + start - 1);
                }

                Light(wire);
            }

            covers[i] = [.. lit];
        }

        return covers;
    }

    /// <summary>Reads a segment a controller is running back as part of a stretch's split.</summary>
    public static SplitSegment Read(Segment run, WledSegment wled)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(wled);

        int start = wled.Start ?? run.Start;
        int length = (wled.Stop ?? run.StopExclusive) - start;
        int first = run.Reverse ? run.StopExclusive - start - length : start - run.Start;
        int offset = wled.Offset ?? 0;
        bool mirror = wled.Mirror ?? false;

        // Spaced and not shifted, the range says where WLED was told to look rather than where the
        // LEDs are: counted from the far end of a reversed stretch it starts on ones it skips.
        if (wled.Spacing is > 0 && offset == 0)
        {
            int[] along = [.. Covers(run, wled).SelectMany(leds => leds)];
            if (along.Length > 0)
            {
                first = along.Min();
                length = along.Max() - first + 1;
            }
        }

        var split = new SplitSegment
        {
            First = first + 1,
            Last = first + length >= run.Count ? null : first + length,
            Use = Math.Max(wled.Grouping ?? 1, 1),
            Skip = wled.Spacing ?? 0,
            Shift = offset == 0 ? 0 : run.Reverse ? length - offset : offset,
            Backwards = mirror ? wled.Reverse ?? false : (wled.Reverse ?? false) != run.Reverse,
            Mirror = mirror,
        };

        SceneResolver.Describe(wled).CopyTo(split);
        split.Pixels = null;
        return split;
    }
}
