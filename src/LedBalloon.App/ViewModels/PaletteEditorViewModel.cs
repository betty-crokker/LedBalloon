using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LedBalloon.Core;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;

namespace LedBalloon.App.ViewModels;

/// <summary>
/// The house's own palettes, and what they are for.
/// </summary>
/// <remarks>
/// WLED's built-in palettes are firmware data, the same on every box and not editable by anyone.
/// These belong to the house: they are kept in the layout that is mirrored onto every controller, so
/// the list here is the same whichever controller a run is on, and a palette is put on a controller
/// only when something there uses it.
/// <para>
/// Editing one reaches further than editing a look, and with less to go on: a look has a name and
/// sits in a list, while a palette is something several scenes may quietly be built on. So the reach
/// is said out loud before anything is changed.
/// </para>
/// </remarks>
public sealed partial class PaletteEditorViewModel : ObservableObject
{
    private readonly LedBalloonProject _project;
    private readonly Func<PaletteStopRow, Task>? _pickColor;
    private readonly Func<HousePalette, IReadOnlyList<PaletteStop>?, Task>? _saved;

    private bool _settling;

    /// <param name="project">The house whose palettes these are.</param>
    /// <param name="pickColor">How a stop's colour is picked.</param>
    /// <param name="builtIns">The built-in gradients a new palette can start from.</param>
    /// <param name="saved">
    /// Told about each palette as it is saved, with the colours it had before - null for a new one -
    /// so a controller already holding the old version can be given the new one.
    /// </param>
    public PaletteEditorViewModel(
        LedBalloonProject project,
        Func<PaletteStopRow, Task>? pickColor = null,
        IReadOnlyList<PaletteStarter>? builtIns = null,
        Func<HousePalette, IReadOnlyList<PaletteStop>?, Task>? saved = null)
    {
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _pickColor = pickColor;
        _saved = saved;
        BuiltIns = builtIns ?? [];
    }

    /// <summary>The house number of the palette to open on, or null for the first.</summary>
    public int? OpenOn { get; init; }

    /// <summary>The built-in gradients, any of which a new palette can start from.</summary>
    public IReadOnlyList<PaletteStarter> BuiltIns { get; }

    public bool HasBuiltIns => BuiltIns.Count > 0;

    /// <summary>The house's palettes, in the order they were made.</summary>
    public ObservableCollection<PaletteChoice> Palettes { get; } = [];

    /// <summary>The stops of whichever palette is open.</summary>
    public ObservableCollection<PaletteStopRow> Stops { get; } = [];

    [ObservableProperty] private PaletteChoice? _chosen;

    [ObservableProperty] private string _name = string.Empty;

    /// <summary>What this would do to the rest of the house. Empty when it reaches one place or none.</summary>
    [ObservableProperty] private string _warning = string.Empty;

    /// <summary>What went wrong, or what just happened.</summary>
    [ObservableProperty] private string _status = string.Empty;

    [ObservableProperty] private bool _busy;

    public bool HasChosen => Chosen is not null;

    public bool HasWarning => Warning.Length > 0;

    /// <summary>Always: the house has no limit of its own. Each controller holds ten, and is told so.</summary>
    public bool CanAdd => true;

    /// <summary>True when the open palette can go: nothing in the house is using it.</summary>
    public bool CanRemoveChosen => Chosen is not null;

    /// <summary>True once something has been saved, so the caller knows to draw the house again.</summary>
    public bool AnythingSaved { get; private set; }

    /// <summary>The gradient as it stands, for the bar above the stops and for the preview strip.</summary>
    public WledPalette Edited => new() { Stops = [.. Stops.Select(s => s.Stop).OrderBy(s => s.Position)] };

    /// <summary>What the segment editor would show for it, so the two agree.</summary>
    public IBrush Gradient => GradientOf(Edited);

    /// <summary>Fills the list from the house. Called once as the window opens.</summary>
    public Task LoadAsync()
    {
        Palettes.Clear();

        foreach (HousePalette palette in _project.Palettes)
        {
            Palettes.Add(new PaletteChoice(palette.Id, palette.Name, palette.Gradient));
        }

        // On the palette the pencil was pressed beside, not on the first one in the list.
        Chosen = Palettes.FirstOrDefault(p => p.Id == OpenOn) ?? Palettes.FirstOrDefault();
        Status = Palettes.Count == 0 ? "The house has no palettes of its own yet." : string.Empty;

        return Task.CompletedTask;
    }

    partial void OnChosenChanged(PaletteChoice? value)
    {
        _settling = true;

        try
        {
            Stops.Clear();

            // Sorted here, where there is no row yet to move. Everything below this point - the
            // gradient bar, the file this saves, the room each stop has to move in - reads the list
            // as ascending.
            foreach (PaletteStop stop in (value?.Stops ?? []).OrderBy(s => s.Position))
            {
                Stops.Add(Row(stop));
            }

            Name = value?.Name ?? string.Empty;
        }
        finally
        {
            _settling = false;
        }

        Warning = value is null
            ? string.Empty
            : CustomPaletteUsage.Warn(CustomPaletteUsage.FindInHouse(_project, value.Id));

        OnPropertyChanged(nameof(HasChosen));
        OnPropertyChanged(nameof(HasWarning));
        OnPropertyChanged(nameof(CanRemoveChosen));
        Redraw();
    }

    private PaletteStopRow Row(PaletteStop stop) =>
        new(stop, Redraw, Drop, _pickColor, Room);

    /// <summary>
    /// How far one stop can move before it would pass a neighbour.
    /// </summary>
    /// <remarks>
    /// The rows are the gradient read top to bottom, and they stay where they are put. Letting a
    /// stop cross its neighbour would either reorder the rows under the hand dragging one, or leave
    /// the list out of order against a gradient bar and a file that are sorted - and shoving the
    /// neighbour along would quietly move stops nobody asked to move. Stopping is the one that loses
    /// nothing. The ends are penned in by 0 and 255, which is the whole range the firmware reads.
    /// </remarks>
    private (double Low, double High) Room(PaletteStopRow row)
    {
        int at = Stops.IndexOf(row);

        if (at < 0)
        {
            return (0, 255);
        }

        return (at == 0 ? 0 : Stops[at - 1].Position,
                at == Stops.Count - 1 ? 255 : Stops[at + 1].Position);
    }

    private void Redraw()
    {
        OnPropertyChanged(nameof(Edited));
        OnPropertyChanged(nameof(Gradient));
    }

    private void Drop(PaletteStopRow row)
    {
        // Two is the fewest a gradient can be made of. Below that there is nothing to blend between
        // and WLED expands it into a flat colour, which is what "My color" is already for.
        if (Stops.Count <= 2)
        {
            Status = "A palette needs at least two colors.";
            return;
        }

        Stops.Remove(row);
        Redraw();
    }

    [RelayCommand]
    private void AddStop()
    {
        if (Stops.Count >= CustomPaletteFile.MaxStops)
        {
            Status = $"A palette holds at most {CustomPaletteFile.MaxStops} colors.";
            return;
        }

        // Dropped into the widest gap rather than at the end, so it lands somewhere it can be seen
        // instead of on top of a stop that is already there.
        int at = 128, after = Stops.Count - 1, widest = -1;

        for (int i = 0; i + 1 < Stops.Count; i++)
        {
            int gap = (int)(Stops[i + 1].Position - Stops[i].Position);

            if (gap > widest)
            {
                widest = gap;
                after = i;
                at = (int)Stops[i].Position + (gap / 2);
            }
        }

        Stops.Insert(after + 1, Row(new PaletteStop((byte)at, Sample(at / 255d))));
        Redraw();
    }

    /// <summary>
    /// Squeezes the gradient into the first half and mirrors it into the second, so it ends where
    /// it starts.
    /// <para>
    /// For the effects that walk through a palette and start again - Colorloop above all. WLED
    /// blends from the last colour back to the first over the final sixteenth of the walk, so a
    /// palette that ends somewhere else jumps there: Icicles went white, then blue again in an
    /// instant. Blue to white and back to blue has no edge to jump across.
    /// </para>
    /// </summary>
    [RelayCommand]
    private void MakeItLoop()
    {
        if (Stops.Count < 2)
        {
            return;
        }

        // Worked out before the rows are cleared, not after. The gradient is read from the rows,
        // and read from an empty list every one of the sixteen came out white.
        IReadOnlyList<PaletteStop> looped = Looped(Edited);

        Stops.Clear();

        foreach (PaletteStop stop in looped)
        {
            Stops.Add(Row(stop));
        }

        Redraw();
        Status = "It goes there and back now, at an even pace both ways. Save to keep it.";
    }

    /// <summary>
    /// A gradient as sixteen stops, one for each of the steps the controller keeps, going there and
    /// back.
    /// <para>
    /// Sixteen because of how WLED reads a palette file. It keeps sixteen colours, one every
    /// sixteenth of the way, and a file with fewer stops than that is squeezed into them by pushing
    /// each run of colour along to make room for the one before - which is lopsided. The first
    /// version of this button mirrored Icicles into nine stops, and North turned that into a climb to
    /// white over three steps and a drop from it in one: Colorloop took a second one way and six the
    /// other. With sixteen stops at 0, 16, 32 ... 224 and 255 there is no squeezing at all, and each
    /// stop is exactly one of the controller's colours.
    /// </para>
    /// <para>
    /// The turn is at the eighth step, so the way there and the way back are eight steps each,
    /// counting the step from the last colour round to the first that the effects take. A palette
    /// that already ends where it starts is only spread over the sixteen steps, not mirrored again.
    /// </para>
    /// </summary>
    internal static IReadOnlyList<PaletteStop> Looped(WledPalette gradient)
    {
        ArgumentNullException.ThrowIfNull(gradient);

        IReadOnlyList<PaletteStop> stops = gradient.Stops;
        bool alreadyLoops = stops.Count >= 2 && SameColor(stops[0].Color, stops[^1].Color);

        RgbColor At(double t) => gradient.ColorAt(t, RgbColor.White, RgbColor.Black, RgbColor.Black);

        var looped = new List<PaletteStop>(Steps);

        for (int step = 0; step < Steps; step++)
        {
            // There for the first half, back for the second; or just round, for one that loops already.
            double t = alreadyLoops
                ? step / (double)Steps
                : step <= Steps / 2 ? step / (Steps / 2d) : (Steps - step) / (Steps / 2d);

            byte position = step == Steps - 1 ? (byte)255 : (byte)(step * 16);
            looped.Add(new PaletteStop(position, At(t)));
        }

        return looped;
    }

    /// <summary>How many colours the controller keeps for a palette.</summary>
    private const int Steps = 16;

    private static bool SameColor(RgbColor a, RgbColor b) => a.R == b.R && a.G == b.G && a.B == b.B;

    /// <summary>The colour the gradient already shows there, so adding a stop changes nothing by itself.</summary>
    private RgbColor Sample(double at) =>
        Edited.ColorAt(at, RgbColor.White, RgbColor.Black, RgbColor.Black);

    [RelayCommand]
    private void AddPalette()
    {
        Add(
            null,
            [
                new PaletteStop(0, new RgbColor(255, 0, 0)),
                new PaletteStop(255, new RgbColor(0, 0, 255)),
            ]);

        Status = "New palette. It is not kept until you save.";
    }

    /// <summary>
    /// A new palette that begins as a copy of a built-in one, to change from there.
    /// <para>
    /// The built-ins cannot be edited - they are firmware - so "Icefire, but warmer at the top" was
    /// a palette rebuilt by hand from nothing, one colour at a time, starting from red and blue.
    /// </para>
    /// </summary>
    [RelayCommand]
    private void StartFrom(PaletteStarter? from)
    {
        if (from is null)
        {
            return;
        }

        Add($"{from.Name} copy", [.. from.Stops.OrderBy(s => s.Position).Take(CustomPaletteFile.MaxStops)]);

        Status = $"A copy of {from.Name}. It is not kept until you save.";
    }

    private void Add(string? name, IReadOnlyList<PaletteStop> stops)
    {
        // Numbered past every palette the house has and every one already added here, so two new
        // ones before a save do not share a number.
        int id = Math.Max(
            HousePalettes.NextId(_project),
            Palettes.Count == 0 ? HousePalettes.FirstId : Palettes.Max(p => p.Id) + 1);

        Palettes.Add(new PaletteChoice(id, name, stops) { IsNew = true });

        Chosen = Palettes[^1];
    }

    /// <summary>
    /// Keeps the open palette in the house, and has any controller holding the old version of it
    /// given the new one.
    /// </summary>
    public async Task<bool> SaveAsync()
    {
        if (Chosen is not { } choice)
        {
            return true;
        }

        if (Edited.Stops.Count < 2)
        {
            Status = "A palette needs at least two colors.";
            return false;
        }

        Busy = true;

        try
        {
            HousePalette? kept = HousePalettes.Find(_project, choice.Id);
            IReadOnlyList<PaletteStop>? was = kept?.Gradient;

            if (kept is null)
            {
                kept = new HousePalette { Id = choice.Id };
                _project.Palettes.Add(kept);
            }

            kept.Name = HousePalettes.UniqueName(
                _project,
                Name is { Length: > 0 } typed ? typed : choice.Shown,
                kept.Id);
            kept.Gradient = Edited.Stops;

            choice.IsNew = false;
            AnythingSaved = true;

            if (_saved is { } tell)
            {
                await tell(kept, was);
            }

            Status = "Saved.";
            return true;
        }
        catch (Exception ex) when (ex is WledException or HttpRequestException or TaskCanceledException)
        {
            // The palette is kept in the house either way; only a controller holding the old version
            // missed the new one, and it will be put right the next time something there uses it.
            Status = $"Kept, but a controller could not be given the new colors: {ex.Message}";
            return false;
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>
    /// Takes the open palette out of the house, unless something is using it.
    /// </summary>
    /// <remarks>
    /// Refused rather than allowed with a warning, because a scene left pointing at a palette that
    /// is gone shows the controller's default instead, and nobody would connect the two. A copy
    /// already on a controller stays there unused; it is not worth a write to remove it.
    /// </remarks>
    public Task RemoveChosenAsync()
    {
        if (Chosen is not { } choice)
        {
            return Task.CompletedTask;
        }

        IReadOnlyList<PaletteUse> uses = CustomPaletteUsage.FindInHouse(_project, choice.Id);

        if (uses.Count > 0)
        {
            Status = $"'{choice.Shown}' is used by " +
                     string.Join(", ", uses.Select(u => u.Kind == PaletteUseKind.Look ? $"the look '{u.Name}'" : $"'{u.Name}'")) +
                     ". Change those first.";
            return Task.CompletedTask;
        }

        if (HousePalettes.Find(_project, choice.Id) is { } kept)
        {
            _project.Palettes.Remove(kept);
            AnythingSaved = true;
        }

        Palettes.Remove(choice);
        Chosen = Palettes.LastOrDefault();
        Status = "Removed.";

        return Task.CompletedTask;
    }

    partial void OnNameChanged(string value)
    {
        if (!_settling && Chosen is { } choice)
        {
            choice.Name = value;
        }
    }

    partial void OnWarningChanged(string value) => OnPropertyChanged(nameof(HasWarning));

    /// <summary>One palette as a left-to-right gradient, the same way the pickers draw them.</summary>
    internal static IBrush GradientOf(WledPalette palette)
    {
        const int Steps = 24;
        var stops = new GradientStops();

        for (int i = 0; i < Steps; i++)
        {
            double t = i / (double)(Steps - 1);
            RgbColor c = palette.ColorAt(t, RgbColor.White, RgbColor.Black, RgbColor.Black);

            stops.Add(new GradientStop(Color.FromRgb(c.R, c.G, c.B), t));
        }

        return new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
            GradientStops = stops,
        };
    }
}

/// <summary>A built-in palette a new one can start from: its name and its colours.</summary>
public sealed record PaletteStarter(string Name, IReadOnlyList<PaletteStop> Stops)
{
    public IBrush Gradient => PaletteEditorViewModel.GradientOf(new WledPalette { Stops = [.. Stops] });

    public override string ToString() => Name;
}

/// <summary>One of the house's palettes, as a row in the list.</summary>
public sealed partial class PaletteChoice : ObservableObject
{
    public PaletteChoice(int id, string? name, IReadOnlyList<PaletteStop> stops)
    {
        Id = id;
        Stops = stops;
        _name = name ?? string.Empty;
    }

    /// <summary>Its house number.</summary>
    public int Id { get; }

    public IReadOnlyList<PaletteStop> Stops { get; }

    /// <summary>True until it has been saved into the house.</summary>
    public bool IsNew { get; set; }

    [ObservableProperty] private string _name;

    /// <summary>What to call it when nobody has.</summary>
    public string Shown => Name is { Length: > 0 } called ? called : "New palette";

    public IBrush Gradient =>
        PaletteEditorViewModel.GradientOf(new WledPalette { Stops = [.. Stops] });

    partial void OnNameChanged(string value) => OnPropertyChanged(nameof(Shown));

    public override string ToString() => Shown;
}
