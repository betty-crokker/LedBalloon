using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LedBalloon.Core;
using LedBalloon.Core.Effects;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;

namespace LedBalloon.App.ViewModels;

/// <summary>The four ways a scene can have a stretch driven.</summary>
public enum ArrangementKind
{
    Whole,
    Pattern,
    OwnColors,
    Split,
}

/// <summary>One of them, as the editor offers it.</summary>
public sealed record ArrangementOption(ArrangementKind Kind, string Name, string About);

/// <summary>One segment of a split, in the editor's list: what it is called and which bar is its.</summary>
public sealed partial class SplitRow : ObservableObject
{
    [ObservableProperty] private string _title = string.Empty;

    /// <summary>Which LEDs it draws, in words.</summary>
    [ObservableProperty] private string _where = string.Empty;

    /// <summary>The effect on it.</summary>
    [ObservableProperty] private string _what = string.Empty;

    /// <summary>Something about where it lies that the bar alone does not explain, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    private string _note = string.Empty;

    /// <summary>Which of the segments being drawn it is, or -2 when it has no LEDs to draw on.</summary>
    [ObservableProperty] private int _layer = NotDrawn;

    public bool HasNote => Note.Length > 0;

    public const int NotDrawn = -2;
}

/// <summary>
/// Splitting a stretch into WLED segments, in the segment editor.
/// <para>
/// A stretch is a length of lights on the house and a segment is WLED's unit of "these LEDs, this
/// effect". One of each is the usual case; this is for the others. Everything about a segment's look
/// is changed with the same controls a whole stretch uses, which work on whichever one is chosen.
/// </para>
/// </summary>
public sealed partial class MainViewModel
{
    private static readonly ArrangementOption[] Arrangements =
    [
        new(ArrangementKind.Whole, "One effect along the whole stretch", string.Empty),
        new(ArrangementKind.Pattern, "A repeating pattern of colors",
            "A short list of colors repeated along the stretch, all on the same effect."),
        new(ArrangementKind.OwnColors, "Each LED its own color",
            "Pick a color for each LED, numbered from the start of the stretch. Nothing moves: no effect, palette or speed."),
        new(ArrangementKind.Split, "Split into segments",
            "Give different LEDs different effects. Each segment has its own LEDs, effect and colors."),
    ];

    private int _splitIndex;

    /// <summary>What the open scene says about the stretch being edited.</summary>
    private SceneEntry? OpenEntry =>
        SelectedSegment is { } segment && SelectedScene?.Scene is { } scene
            ? scene.Segments.GetValueOrDefault(segment.Id)
            : null;

    private List<SplitSegment>? OpenSplit =>
        OpenEntry is { } entry && Project.Wearing(entry).Split is { Count: > 0 } split ? split : null;

    private SplitSegment? OpenPart =>
        OpenSplit is { } split ? split[Math.Clamp(_splitIndex, 0, split.Count - 1)] : null;

    // ---- How the stretch is driven --------------------------------------------------------------

    /// <summary>The ways this stretch can be driven, given how long it is.</summary>
    public ObservableCollection<ArrangementOption> SegmentArrangements { get; } = [];

    /// <summary>Only for a stretch lit in an open scene; there is nothing to arrange otherwise.</summary>
    public bool SegmentCanBeArranged => SegmentHasSceneSwitch && SegmentLitInScene;

    private ArrangementKind Arranged =>
        OpenSplit is not null ? ArrangementKind.Split
        : SegmentPattern ? ArrangementKind.Pattern
        : SegmentOwnColors ? ArrangementKind.OwnColors
        : ArrangementKind.Whole;

    /// <summary>The way it is driven now. Changing it goes by way of one effect on the whole stretch.</summary>
    public ArrangementOption? SegmentArrangement
    {
        get => SegmentArrangements.FirstOrDefault(option => option.Kind == Arranged);
        set
        {
            if (value is null || value.Kind == Arranged || _suppressPush)
            {
                return;
            }

            switch (Arranged)
            {
                case ArrangementKind.Pattern: SegmentPattern = false; break;
                case ArrangementKind.OwnColors: SegmentOwnColors = false; break;
                case ArrangementKind.Split: SegmentIsSplit = false; break;
            }

            switch (value.Kind)
            {
                case ArrangementKind.Pattern: SegmentPattern = true; break;
                case ArrangementKind.OwnColors: SegmentOwnColors = true; break;
                case ArrangementKind.Split: SegmentIsSplit = true; break;
            }

            RefreshSplit();
        }
    }

    // ---- The split ------------------------------------------------------------------------------

    /// <summary>
    /// Whether the scene splits the stretch. Splitting starts as two halves that both show what the
    /// stretch was showing, so nothing jumps; joining it up keeps what the chosen segment shows.
    /// </summary>
    public bool SegmentIsSplit
    {
        get => OpenSplit is not null;
        set
        {
            if (value == SegmentIsSplit || _suppressPush)
            {
                return;
            }

            if (value)
            {
                ReadTheSegmentAgain(0);
                Resplit(2, SplitGeometryInPieces);
                return;
            }

            int chosen = _splitIndex;
            ReadTheSegmentAgain(0);
            EditInScene((entry, _) =>
            {
                if (entry.Split is not { Count: > 0 } split)
                {
                    return;
                }

                split[Math.Clamp(chosen, 0, split.Count - 1)].Clone().CopyTo(entry);
                entry.On = null;
            });
        }
    }

    /// <summary>The segments of the split, in the order they are drawn.</summary>
    public ObservableCollection<SplitRow> SplitRows { get; } = [];

    /// <summary>The one the effect, the colors and everything else in the editor apply to.</summary>
    public SplitRow? SelectedSplitRow
    {
        get => _splitIndex < SplitRows.Count ? SplitRows[_splitIndex] : null;
        set
        {
            int index = value is null ? -1 : SplitRows.IndexOf(value);

            if (index < 0 || index == _splitIndex || SelectedSegment is not { } segment)
            {
                return;
            }

            ReadTheSegmentAgain(index);
            RefreshSegmentPickers(segment);
        }
    }

    /// <summary>
    /// Points the editor at a segment, and has the pickers read it rather than keep what they show.
    /// </summary>
    private void ReadTheSegmentAgain(int index)
    {
        _splitIndex = index;
        _pickersBuiltFor = null;
    }

    /// <summary>How many segments this stretch can have, given the controller and the rest of the scene.</summary>
    /// <remarks>
    /// WLED on an ESP32 holds 32, and every stretch has one of its own besides any it is split into:
    /// the dark floor the others are drawn over.
    /// </remarks>
    private int MostSegments
    {
        get
        {
            if (SelectedSegment is not { ControllerKey: { } key } segment || SelectedScene?.Scene is not { } scene)
            {
                return 0;
            }

            int limit = DeviceFor(key)?.Capabilities?.SegmentLimit ?? 16;
            int taken = Project.SegmentsOn(key).Select(Project.WledSegmentIdFor).DefaultIfEmpty(-1).Max() + 1;
            int others = SceneResolver.ExtraSegmentsIn(Project, scene, key) -
                         (OpenEntry is { } entry ? SceneResolver.Layered(segment, Project.Wearing(entry)).Count : 0);

            return Math.Clamp(limit - taken - others, 0, segment.Count);
        }
    }

    private decimal? _splitCount = 2;

    /// <summary>How many segments the two buttons that split evenly make.</summary>
    public decimal? SplitCount
    {
        get => _splitCount;
        set
        {
            _splitCount = value is { } count ? Math.Clamp(Math.Round(count), 2, Math.Max(SplitCountLimit, 2)) : value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PiecesLabel));
            OnPropertyChanged(nameof(TurnsLabel));
        }
    }

    public decimal SplitCountLimit => Math.Max(MostSegments, 2);

    private int WantedCount => (int)(_splitCount ?? 2);

    public string PiecesLabel => WantedCount switch
    {
        2 => "Halves",
        3 => "Thirds",
        4 => "Quarters",
        int n => $"{n} equal lengths",
    };

    public string TurnsLabel => WantedCount == 2 ? "Every other LED" : $"Every {Ordinal(WantedCount)} LED";

    private static string Ordinal(int n) => n switch
    {
        3 => "3rd",
        21 or 31 => $"{n}st",
        22 or 32 => $"{n}nd",
        23 => "23rd",
        _ => $"{n}th",
    };

    [RelayCommand]
    private void SplitInPieces() => Resplit(WantedCount, SplitGeometryInPieces);

    [RelayCommand]
    private void SplitInTurns() => Resplit(WantedCount, SplitGeometryInTurns);

    private static void SplitGeometryInPieces(SplitSegment part, int index, int of, int leds)
    {
        part.First = (int)((long)index * leds / of) + 1;
        part.Last = index == of - 1 ? null : (int)((long)(index + 1) * leds / of);
    }

    private static void SplitGeometryInTurns(SplitSegment part, int index, int of, int leds)
    {
        part.First = index + 1;
        part.Skip = of - 1;
    }

    /// <summary>
    /// Lays the stretch out afresh in so many segments, each keeping the look it had. New ones take
    /// the look of the last, so the picture does not change until one of them is changed.
    /// </summary>
    private void Resplit(int count, Action<SplitSegment, int, int, int> place)
    {
        if (SelectedSegment is not { } segment)
        {
            return;
        }

        if (count > MostSegments)
        {
            Status = $"There is only room for {MostSegments} segments here: the controller holds so many, " +
                     "and the rest of the scene is using the others.";
            return;
        }

        EditInScene((entry, _) =>
        {
            List<SplitSegment> looks = entry.Split is { Count: > 0 } had ? had : [WholeAsOne(entry)];

            entry.Split =
            [
                .. Enumerable.Range(0, count).Select(i =>
                {
                    var part = new SplitSegment();
                    looks[Math.Min(i, looks.Count - 1)].CopyTo(part);
                    place(part, i, count, segment.Count);
                    return part;
                }),
            ];
            entry.Pattern = null;
            entry.Pixels = null;

            // Said by the segments from here on.
            entry.Brightness = null;
        });
    }

    private static SplitSegment WholeAsOne(SceneEntry entry)
    {
        var one = new SplitSegment();
        entry.CopyTo(one);
        one.On = null;
        one.Pattern = null;
        one.Pixels = null;
        one.Split = null;
        return one;
    }

    public bool CanAddSplitSegment => OpenSplit is { } split && split.Count < MostSegments;

    public bool CanRemoveSplitSegment => OpenSplit is { Count: > 1 };

    public bool CanMoveSplitUp => OpenSplit is not null && _splitIndex > 0;

    public bool CanMoveSplitDown => OpenSplit is { } split && _splitIndex < split.Count - 1;

    /// <summary>
    /// Adds a segment on top, over the first LEDs no other segment uses, or over the middle third
    /// when there are none left.
    /// </summary>
    [RelayCommand]
    private void AddSplitSegment()
    {
        if (!CanAddSplitSegment || SelectedSegment is not { } segment || OpenSplit is not { } now)
        {
            return;
        }

        bool[] used = new bool[segment.Count];
        foreach (int led in now.SelectMany(part => LedsOf(segment, part)))
        {
            used[led] = true;
        }

        int first = Array.IndexOf(used, false);
        int last = first < 0 ? -1 : Array.IndexOf(used, true, first);

        (int From, int? To) = first >= 0
            ? (first + 1, last < 0 ? (int?)null : last)
            : ((segment.Count / 3) + 1, Math.Max(segment.Count * 2 / 3, (segment.Count / 3) + 1));

        SplitSegment like = now[Math.Clamp(_splitIndex, 0, now.Count - 1)];
        ReadTheSegmentAgain(now.Count);

        EditInScene((entry, _) =>
        {
            var added = new SplitSegment { First = From, Last = To };
            like.CopyTo(added);
            entry.Split!.Add(added);
        });
    }

    [RelayCommand]
    private void RemoveSplitSegment()
    {
        if (!CanRemoveSplitSegment)
        {
            return;
        }

        int going = _splitIndex;
        ReadTheSegmentAgain(Math.Max(going - 1, 0));
        EditInScene((entry, _) => entry.Split!.RemoveAt(Math.Clamp(going, 0, entry.Split.Count - 1)));
    }

    /// <summary>Draws the chosen segment earlier, so others lie over it.</summary>
    [RelayCommand]
    private void MoveSplitUp() => MoveSplit(-1);

    /// <summary>Draws the chosen segment later, over the others.</summary>
    [RelayCommand]
    private void MoveSplitDown() => MoveSplit(1);

    private void MoveSplit(int by)
    {
        int from = _splitIndex;
        int to = from + by;

        if (OpenSplit is not { } split || to < 0 || to >= split.Count)
        {
            return;
        }

        ReadTheSegmentAgain(to);
        EditInScene((entry, _) =>
            (entry.Split![from], entry.Split[to]) = (entry.Split[to], entry.Split[from]));
    }

    // ---- Where the chosen segment's LEDs are ----------------------------------------------------

    public decimal SplitLeds => SelectedSegment?.Count ?? 1;

    public decimal? SplitFirst
    {
        get => OpenPart?.First;
        set => SetPart(value, 1, SelectedSegment?.Count ?? 1, OpenPart?.First, (part, to) => part.First = to);
    }

    /// <summary>The end of the stretch is kept as "the end", so it is still the end if the length changes.</summary>
    public decimal? SplitLast
    {
        get => OpenPart is { } part ? part.Last ?? SelectedSegment?.Count : null;
        set => SetPart(
            value, 1, SelectedSegment?.Count ?? 1, OpenPart is { } open ? open.Last ?? SelectedSegment?.Count : null,
            (part, to) => part.Last = to >= (SelectedSegment?.Count ?? 1) ? null : to);
    }

    public decimal? SplitUse
    {
        get => OpenPart?.Use;
        set => SetPart(value, 1, SplitGeometry.MostInARow, OpenPart?.Use, (part, to) => part.Use = to);
    }

    public decimal? SplitSkip
    {
        get => OpenPart?.Skip;
        set => SetPart(value, 0, SplitGeometry.MostInARow, OpenPart?.Skip, (part, to) => part.Skip = to);
    }

    public decimal? SplitShift
    {
        get => OpenPart?.Shift;
        set => SetPart(value, 0, SelectedSegment?.Count ?? 1, OpenPart?.Shift, (part, to) => part.Shift = to);
    }

    public bool SplitBackwards
    {
        get => OpenPart?.Backwards ?? false;
        set
        {
            if (value != SplitBackwards)
            {
                EditPart(part => part.Backwards = value);
            }
        }
    }

    public bool SplitMirror
    {
        get => OpenPart?.Mirror ?? false;
        set
        {
            if (value != SplitMirror)
            {
                EditPart(part => part.Mirror = value);
            }
        }
    }

    /// <summary>How bright the segment is beside the others, as a percentage.</summary>
    public double SplitBrightness
    {
        get => Math.Round((OpenPart?.Brightness ?? 255) / 2.55);
        set
        {
            if (Math.Abs(value - SplitBrightness) >= 1)
            {
                EditPart(part => part.Brightness = (byte)Math.Clamp(Math.Round(value * 2.55), 1, 255));
            }
        }
    }

    private void SetPart(decimal? value, int least, int most, int? now, Action<SplitSegment, int> set)
    {
        // Emptied on the way to typing something else.
        if (value is not { } typed)
        {
            return;
        }

        int wanted = (int)Math.Clamp(Math.Round(typed), least, Math.Max(least, most));

        if (wanted != now)
        {
            EditPart(part => set(part, wanted));
        }
    }

    private void EditPart(Action<SplitSegment> change)
    {
        if (_suppressPush || OpenSplit is null)
        {
            return;
        }

        EditInScene((entry, _) => change(entry.Split![Math.Clamp(_splitIndex, 0, entry.Split.Count - 1)]));
    }

    /// <summary>
    /// Folds an edit from the editor's ordinary controls into the segment it was made on. An edit
    /// from anywhere else is about the stretch, so it reaches all of them.
    /// </summary>
    private void AbsorbIntoSplit(SceneEntry entry, Segment run, WledSegment touched)
    {
        if (entry.LookId is not null)
        {
            Project.Wearing(entry).CopyTo(entry);
            entry.LookId = null;
        }

        List<SplitSegment> split = entry.Split!;

        // On and off are the stretch's, whichever segment is open.
        entry.On = touched.On ?? entry.On;
        WledSegment look = touched.Clone();
        look.On = null;

        if (ReferenceEquals(run, SelectedSegment))
        {
            SceneResolver.AbsorbInto(split[Math.Clamp(_splitIndex, 0, split.Count - 1)], look);
            return;
        }

        foreach (SplitSegment part in split)
        {
            SceneResolver.AbsorbInto(part, look);
        }
    }

    // ---- What the list says ---------------------------------------------------------------------

    /// <summary>What the controls below the bars are changing.</summary>
    public string EffectHeading => OpenSplit is { } split
        ? $"What segment {Math.Clamp(_splitIndex, 0, split.Count - 1) + 1} shows"
        : "What it shows";

    public string SplitPartHeading => $"Segment {_splitIndex + 1}'s LEDs";

    /// <summary>How the split adds up over the stretch: what is dark, and what lies over what.</summary>
    public string SplitSummary
    {
        get
        {
            if (OpenSplit is not { } split || SelectedSegment is not { } segment)
            {
                return string.Empty;
            }

            int dark = segment.Count - split.SelectMany(part => LedsOf(segment, part)).Distinct().Count();

            return (dark == 0 ? string.Empty
                       : dark == 1 ? "1 LED is in no segment and stays dark. "
                       : $"{dark} LEDs are in no segment and stay dark. ") +
                   "Where segments share LEDs, the lower one in this list is drawn on top.";
        }
    }

    private static IEnumerable<int> LedsOf(Segment segment, SplitSegment part) =>
        SplitGeometry.Place(segment, part) is { } wled
            ? SplitGeometry.Covers(segment, wled).SelectMany(leds => leds).Distinct()
            : [];

    private void RefreshSplit()
    {
        ArrangementOption[] offered = SelectedSegment is { } selected && SegmentCanBeArranged
            ? [.. Arrangements.Where(option =>
                option.Kind == Arranged || option.Kind switch
                {
                    ArrangementKind.Pattern or ArrangementKind.Split => selected.Count > 1,
                    ArrangementKind.OwnColors => selected.Count <= MaxOwnColorLeds,
                    _ => true,
                })]
            : [];

        if (!offered.SequenceEqual(SegmentArrangements))
        {
            SegmentArrangements.Clear();
            foreach (ArrangementOption option in offered)
            {
                SegmentArrangements.Add(option);
            }
        }

        RefreshSplitRows();

        foreach (string name in (string[])
        [
            nameof(SegmentCanBeArranged), nameof(SegmentArrangement), nameof(SegmentIsSplit),
            nameof(SelectedSplitRow), nameof(SplitCountLimit), nameof(CanAddSplitSegment),
            nameof(CanRemoveSplitSegment), nameof(CanMoveSplitUp), nameof(CanMoveSplitDown),
            nameof(SplitLeds), nameof(SplitFirst), nameof(SplitLast), nameof(SplitUse), nameof(SplitSkip),
            nameof(SplitShift), nameof(SplitBackwards), nameof(SplitMirror), nameof(SplitBrightness),
            nameof(EffectHeading), nameof(SplitPartHeading), nameof(SplitSummary),
        ])
        {
            OnPropertyChanged(name);
        }
    }

    /// <summary>
    /// Brings the list up to date in place. Rebuilding it would drop the selection, and with it
    /// whatever box was being typed in, on every keystroke.
    /// </summary>
    private void RefreshSplitRows()
    {
        List<SplitSegment> split = OpenSplit ?? [];

        if (split.Count > 0)
        {
            _splitIndex = Math.Clamp(_splitIndex, 0, split.Count - 1);
        }

        while (SplitRows.Count > split.Count)
        {
            SplitRows.RemoveAt(SplitRows.Count - 1);
        }

        while (SplitRows.Count < split.Count)
        {
            SplitRows.Add(new SplitRow());
        }

        if (SelectedSegment is not { } segment || split.Count == 0)
        {
            return;
        }

        HashSet<int>[] leds = [.. split.Select(part => LedsOf(segment, part).ToHashSet())];
        int drawn = 0;

        for (int i = 0; i < split.Count; i++)
        {
            SplitRow row = SplitRows[i];
            row.Title = $"Segment {i + 1}";
            row.Where = WhereOf(split[i], segment);
            row.What = EffectNameOf(split[i]);
            row.Layer = SplitGeometry.Place(segment, split[i]) is null ? SplitRow.NotDrawn : drawn++;
            row.Note = NoteOn(i, split, leds);
        }
    }

    private static string WhereOf(SplitSegment part, Segment segment)
    {
        int last = part.Last ?? segment.Count;
        string range = part.First == last ? $"LED {last}" : $"LEDs {part.First}–{last}";

        return part.Skip == 0 ? range
            : part.Use == 1 ? $"{range}, 1 in {part.Use + part.Skip}"
            : $"{range}, {part.Use} on {part.Skip} off";
    }

    private string EffectNameOf(SplitSegment part) =>
        SegmentController is { } device && (part.Effect ?? 0) < device.Effects.Count
            ? device.Effects[part.Effect ?? 0]
            : string.Empty;

    /// <summary>Whether a segment leaves what is under it showing: an effect with Overlay ticked.</summary>
    private bool ShowsThrough(SplitSegment part) =>
        SegmentController?.Device.MetadataFor(part.Effect ?? 0) is { } effect &&
        Enumerable.Range(0, effect.OptionLabels.Count).Any(i =>
            string.Equals(effect.OptionLabels[i], "Overlay", StringComparison.OrdinalIgnoreCase) &&
            (i switch { 0 => part.Check1, 1 => part.Check2, _ => part.Check3 }) == true);

    private string NoteOn(int index, List<SplitSegment> split, HashSet<int>[] leds)
    {
        HashSet<int> own = leds[index];

        if (own.Count == 0)
        {
            return "Has no LEDs: the last one is before the first.";
        }

        // Hidden beats everything else there is to say about it.
        var left = new HashSet<int>(own);
        for (int above = index + 1; above < split.Count; above++)
        {
            if (!ShowsThrough(split[above]))
            {
                left.ExceptWith(leds[above]);
            }
        }

        if (left.Count == 0)
        {
            return "Cannot be seen: the segments below it in this list cover all of its LEDs.";
        }

        int[] under = [.. Enumerable.Range(0, index).Where(i => leds[i].Overlaps(own))];

        if (under.Length == 0)
        {
            return string.Empty;
        }

        string which = string.Join(" and ", under.Select(i => (i + 1).ToString(CultureInfo.CurrentCulture)));
        string segments = under.Length == 1 ? $"segment {which}" : $"segments {which}";
        string effect = EffectNameOf(split[index]);

        // Said from trying the effect rather than from a list of names; see BuildsOnItself.
        if (!ShowsThrough(split[index]) &&
            under.Any(i => !ShowsThrough(split[i])) &&
            EffectLibrary.BuildsOnItself(effect))
        {
            return $"{effect} builds each frame on its last one, but {segments} {(under.Length == 1 ? "repaints" : "repaint")} these LEDs " +
                   "in between, so little of it may show. Give it LEDs of its own.";
        }

        return ShowsThrough(split[index])
            ? $"Drawn over {segments}, which shows through."
            : $"Covers part of {segments}.";
    }
}
