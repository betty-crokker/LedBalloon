using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using LedBalloon.App.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LedBalloon.Core;
using LedBalloon.Core.Discovery;
using LedBalloon.Core.Effects;
using LedBalloon.Core.Layout;
using LedBalloon.Core.Models;

namespace LedBalloon.App.ViewModels;

/// <summary>
/// The two halves of the app.
/// <para>
/// Describing the house is a job with an end. Once it is done the LED counts, the mDNS names and
/// the beam angles stop being interesting and the only question left is what color things should
/// be, so they get out of the way until someone asks for them back.
/// </para>
/// </summary>
public enum AppMode
{
    /// <summary>
    /// Finding the controllers and reading the layout off them, which takes a few seconds.
    /// <para>
    /// Its own mode rather than an empty main window, because an app that looks finished but does
    /// nothing for five seconds reads as broken.
    /// </para>
    /// </summary>
    Starting,

    /// <summary>Colors, effects and presets, on the photo.</summary>
    Design,

    /// <summary>Controllers, runs, lengths and geometry.</summary>
    Setup,
}

/// <summary>
/// What a preset does to one run, in words rather than numbers.
/// <para>
/// A preset name says nothing about what it looks like. These are the four things worth knowing
/// before sending it to the house: which run, what pattern, what colors, and how it moves.
/// </para>
/// </summary>
public sealed record PresetDetail(
    string SegmentName,
    string Effect,
    string Palette,
    string Motion,
    IBrush PrimarySwatch,
    IBrush SecondarySwatch,
    bool HasSecondary,
    string Fidelity,
    bool IsOff,

    /// <summary>The named look this run is wearing, or null when its appearance is a one-off.</summary>
    string? LookName = null,

    /// <summary>
    /// False for an effect that reads no color slots, so there is no color to show for it.
    /// </summary>
    bool HasPrimary = true,

    /// <summary>
    /// The palette this effect will draw from, as a gradient, or null when it draws from none.
    /// </summary>
    /// <remarks>
    /// The majority of effects take their colors from the palette and ignore the slots - 42 of the
    /// 187 on this house read only the palette and 22 read neither - so without this most rows had
    /// no color on them at all, next to a photo drawing a specific set of colors.
    /// </remarks>
    IBrush? PaletteSwatch = null,

    /// <summary>
    /// Why there is nothing to describe, or null when there is something.
    /// </summary>
    /// <remarks>
    /// One field rather than a flag per reason, because there turned out to be two and they read
    /// the same way: a scene that says nothing about a segment, and a controller whose segment
    /// table has nothing for it. Both are cards with a name and an explanation instead of an
    /// appearance.
    /// </remarks>
    string? Aside = null)
{
    public bool WearsLook => LookName is { Length: > 0 };

    public bool HasAside => Aside is { Length: > 0 };

    /// <summary>Whether this card has anything to describe beyond the segment's name.</summary>
    public bool Describes => !HasAside && !IsOff;

    /// <summary>True for a segment the open scene says nothing about.</summary>
    public bool NotInScene => Aside is LeftAlone;

    /// <summary>What a scene that leaves a segment alone does to it.</summary>
    public const string LeftAlone = "keeps doing what it was doing";

    /// <summary>
    /// What it means for the layout to name a segment the controller is not currently cut for.
    /// </summary>
    /// <remarks>
    /// Happens when something else rewrote the segment table - recalling a WLED preset saved with
    /// fewer segments will do it, and South is in that state now with one segment where the layout
    /// names three.
    /// <para>
    /// Not the same as off, which is what it looks like it should be. Captured from the strip: with
    /// the house on and one segment covering LEDs 0-19, the LEDs past it held a decaying yellow
    /// tail, byte-identical across every frame of a two-second capture. They are not dark and they
    /// are not running - they are frozen on the last thing the deleted segments drew, because
    /// nothing owns them any more. Saving the layout cuts the segments again and they come back.
    /// </para>
    /// </remarks>
    public const string NotCutOnTheController =
        "no WLED segment here on the controller — stuck on whatever it last showed";

    /// <summary>
    /// The palette and the movement on one line, with the separator only when both are there.
    /// </summary>
    /// <remarks>
    /// Composed here rather than in the template, which had the separator hard-coded between two
    /// runs and would have printed a leading dot the moment the palette stopped being named.
    /// </remarks>
    public string Summary => string.Join(
        "  ·  ",
        new[] { Palette.Length > 0 ? $"palette {Palette}" : string.Empty, Motion }
            .Where(part => part.Length > 0));
}

/// <summary>
/// One choice in the effect or palette picker, carrying the number WLED knows it by.
/// <para>
/// The number is kept rather than assumed from the position in the list, because they are not the
/// same thing. A controller's own uploaded palettes are numbered down from 255 and do not appear
/// in its name list at all, so a segment on palette 254 sat past the end of a 71-entry picker and
/// the picker showed nothing - which read as "not connected" when it was connected fine.
/// </para>
/// </summary>
public sealed record PickerOption(int Id, string Name)
{
    /// <summary>
    /// A postage stamp of the effect, drawn as this segment would run it.
    /// </summary>
    /// <remarks>
    /// Null for an effect the app cannot run, which is the honest answer: the row then carries its
    /// name and nothing else rather than a picture of something the app guessed at.
    /// </remarks>
    public IImage? Preview { get; init; }

    public override string ToString() => Name;
}

/// <summary>
/// A palette to choose from, with what it looks like.
/// </summary>
/// <remarks>
/// A list of names asks the reader to remember what "Icefire" came out like. The gradient is the
/// same one the photo draws the house with, so picking one is looking at it.
/// </remarks>
public enum PaletteKind
{
    /// <summary>One this controller holds, by the id it answers to.</summary>
    Palette,

    /// <summary>A rule between groups, which cannot be chosen.</summary>
    Rule,

    /// <summary>One another controller holds, to be copied here when it is picked.</summary>
    Elsewhere,

    /// <summary>Not a palette: picking it opens the editor on a new one.</summary>
    Create,
}

public sealed record PaletteOption(int Id, string Name, IBrush? Gradient)
{
    /// <summary>
    /// A rule between the palettes made from the segment's own colors and the rest.
    /// </summary>
    /// <remarks>
    /// An item rather than a real separator, because a ComboBox has no notion of one. It is made
    /// unselectable by a style on the container, and nothing will ever match its id.
    /// </remarks>
    public static PaletteOption Rule => new(-1, string.Empty, null) { Kind = PaletteKind.Rule };

    public PaletteKind Kind { get; init; } = PaletteKind.Palette;

    /// <summary>
    /// The palette file itself, for one this controller does not hold yet.
    /// </summary>
    /// <remarks>
    /// Which box a gradient's file happens to sit on is not something anybody making a house look
    /// nice should have to think about. A palette made on one controller is offered on the other,
    /// and picking it writes it there first.
    /// </remarks>
    public byte[]? Content { get; init; }

    /// <summary>
    /// True for the palettes WLED builds out of the segment's own color slots rather than from a
    /// stored gradient - "* Colors 1&amp;2" is c1, c1, c2, c2. Their swatches have to be redrawn
    /// when a color box changes, because the swatch is the only place the recipe becomes visible.
    /// </summary>
    public bool FromOwnColors { get; init; }

    public bool IsSeparator => Kind == PaletteKind.Rule;

    public bool HasGradient => Gradient is not null && Kind != PaletteKind.Rule;

    public override string ToString() => Name;
}

/// <summary>A fixture style with wording that means something to whoever hung the lights.</summary>
public sealed record FixtureChoice(FixtureStyle Style, string Name, string Description)
{
    public override string ToString() => Name;
}

/// <summary>
/// The app is about a house, not about hardware.
/// <para>
/// Controllers are a setup concern: found once, named once, and then out of the way. Everything the
/// user works with afterwards — segments, presets, colors — is addressed by what it is and where it
/// hangs, never by which box happens to drive it.
/// </para>
/// </summary>
public sealed partial class MainViewModel : ViewModelBase
{
    private const int HouseTab = 0;
    private const int PresetsTab = 1;

    private readonly IWledDiscovery _discovery;

    /// <summary>
    /// How this asks before doing something that cannot be taken back. Set by the window.
    /// <para>
    /// Null means nothing can be asked, and everything that would have asked declines instead.
    /// A destructive action that cannot put the question is not one to go ahead with quietly.
    /// </para>
    /// </summary>
    public AskUser? Ask { get; set; }

    /// <summary>
    /// How this opens the glossary. Set by the window, for the same reason as <see cref="Ask"/>.
    /// </summary>
    public Func<Task>? ShowHelp { get; set; }

    /// <summary>
    /// How this opens one segment for editing. Returns true for Save and false for Cancel.
    /// </summary>
    /// <remarks>
    /// A dialog rather than the panel taking itself over. As a block in the panel it pushed the
    /// segment list out of the way and needed a "Back to the whole house" button to get it back -
    /// a button whose whole job was undoing the click that opened the editor. A window closes.
    /// <para>
    /// Null means there is nowhere to open it, and picking a segment then just picks it.
    /// </para>
    /// </remarks>
    public Func<Task<bool>>? ShowSegmentEditor { get; set; }

    /// <summary>Opens the house's timetable. Set by the window that can host a dialog.</summary>
    public Func<Task<bool>>? ShowSchedule { get; set; }

    /// <summary>
    /// Puts a progress window up for the length of a piece of work. Set by the window that can host
    /// one; null everywhere that cannot, which is a run without one rather than a failure.
    /// </summary>
    public Func<string, IProgressHandle>? ShowProgress { get; set; }

    /// <summary>
    /// How this opens the color picker. Set by the segment editor while it is open, because the
    /// picker is a window over that window and has to be owned by it.
    /// </summary>
    public Func<SegmentColorSlot, Task>? ShowColorPicker { get; set; }

    /// <summary>
    /// How this opens the palette editor for one controller. Set by the segment editor while it is
    /// open, for the same reason as the color picker: the window belongs over that one.
    /// </summary>
    public Func<DeviceViewModel, Task<bool>>? ShowPaletteEditor { get; set; }

    /// <summary>
    /// Opens the chosen segment's controller's own palettes for editing.
    /// </summary>
    /// <remarks>
    /// Reached from beside the palette picker, because that is where somebody is when they find the
    /// list has nothing that suits. The palettes belong to the controller rather than the segment,
    /// which the window says in its heading.
    /// </remarks>
    [RelayCommand]
    private async Task EditPalettesAsync()
    {
        if (ShowPaletteEditor is not { } show || SegmentController is not { } device)
        {
            return;
        }

        if (await show(device))
        {
            // Drawn again from the house's palettes, which every swatch and both previews use.
            RebuildPaletteGradients();
            AfterProjectChanged("Palettes changed. Save to keep them in the house.");
        }
    }

    [ObservableProperty] private LedBalloonProject _project = new();
    [ObservableProperty] private Segment? _selectedSegment;
    [ObservableProperty] private HousePreset? _selectedPreset;
    [ObservableProperty] private SceneRow? _selectedScene;
    [ObservableProperty] private DeviceViewModel? _selectedDevice;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private bool _isDrawingSegment;
    [ObservableProperty] private string _status = "Looking for controllers on the network...";
    [ObservableProperty] private string _manualHost = string.Empty;
    [ObservableProperty] private string _controllerNameEdit = string.Empty;
    [ObservableProperty] private int _activeTab = HouseTab;
    [ObservableProperty] private bool _masterOn;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SegmentEffectPreview))]
    [NotifyPropertyChangedFor(nameof(SegmentEffectName))]
    private PickerOption? _segmentEffectChoice;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SegmentPaletteGradient))]
    [NotifyPropertyChangedFor(nameof(SegmentPaletteName))]
    private PaletteOption? _segmentPaletteChoice;

    // What the segment editor's two picker buttons show, one step from the view model rather than
    // two. The choices are cleared for a moment every time the lists are refilled, and a binding
    // reaching through one - SegmentEffectChoice.Name - logged "Value is null" four times over on
    // each refill. These are simply empty while there is nothing chosen.
    public IImage? SegmentEffectPreview => SegmentEffectChoice?.Preview;

    public string SegmentEffectName => SegmentEffectChoice?.Name ?? string.Empty;

    public IBrush? SegmentPaletteGradient => SegmentPaletteChoice?.Gradient;

    public string SegmentPaletteName => SegmentPaletteChoice?.Name ?? string.Empty;
    [ObservableProperty] private DeviceViewModel? _segmentController;
    [ObservableProperty] private FixtureChoice? _fixtureChoice;

    /// <summary>Which half of the app is showing.</summary>
    [ObservableProperty] private AppMode _mode = AppMode.Starting;

    /// <summary>True until the first scan and load have finished.</summary>
    private bool _starting = true;

    /// <summary>The color of whatever is selected, or of the whole house when nothing is.</summary>
    [ObservableProperty] private Color _pickedColor = Colors.White;

    [ObservableProperty] private byte[]? _photoBytes;

    /// <summary>
    /// Whether the lights follow along as things are picked, or wait to be told.
    /// <para>
    /// On is the normal way to work: you are standing where you can see the house, and the point of
    /// the app is to change it. Off is for choosing something while the family is sitting under the
    /// current look - everything picked lands on the photo, the house keeps doing what it was
    /// doing, and one button sends it.
    /// </para>
    /// <para>
    /// It governs the whole panel, not just the preset list. Before it existed the brightness
    /// slider went straight to the hardware while a preset did not, and nothing said so.
    /// </para>
    /// <para>
    /// Off at the start of every run, and not remembered. Editing a scene is editing a document:
    /// the house changes when Show on the house is pressed, and following along is something to
    /// ask for each time rather than something left on from last week. It used to be remembered,
    /// which meant a run could start with every click reaching the roof before anybody noticed
    /// the box was ticked.
    /// </para>
    /// </summary>
    [ObservableProperty] private bool _liveSync;

    private readonly AppPreferences _preferences;

    /// <summary>
    /// Changes made while sync was off, merged per controller rather than queued: the house only
    /// ever needs telling where to end up, not every step of getting there.
    /// </summary>
    private readonly Dictionary<string, WledState> _heldPatches =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Edits for a controller that is switched off, waiting for it to come on.
    /// <para>
    /// A separate bag from <see cref="_heldPatches"/> because these are held for a different reason
    /// and end in a different way. Those are held because sync is off, and the person has to press a
    /// button to release them; these are held because there is nothing to see either way, and they
    /// go out by themselves with the power. Nothing is said about them on screen: the switch beside
    /// the sync switch already says the house is off, which is the whole of the explanation.
    /// </para>
    /// </summary>
    private readonly Dictionary<string, WledState> _darkPatches =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the chosen preset is on the photo but has not been sent.</summary>
    private bool _presetIsPending;

    /// <summary>Guards the preset list re-pointing itself mid-apply from starting another apply.</summary>
    private bool _applyingPreset;

    /// <summary>Set when the layout expects a photo this machine has never seen.</summary>
    [ObservableProperty] private string? _missingPhotoNotice;

    /// <summary>True while there are edits the controllers have not been told about.</summary>
    [ObservableProperty] private bool _hasUnsavedChanges;

    /// <summary>
    /// True when a save was refused because a controller already holds a newer revision. Surfaces
    /// an explicit overwrite rather than deciding for the user whose work to discard.
    /// </summary>
    [ObservableProperty] private bool _saveBlockedByNewerRevision;

    private readonly List<Segment> _watchedSegments = [];
    [ObservableProperty] private bool _isBusy;

    /// <summary>
    /// Whether the way out of Setup is open.
    /// </summary>
    /// <remarks>
    /// Not while a save is in flight. Done asks whether to save and then leaves on the answer, so
    /// pressing it during a save puts that question up about work already being carried out - and
    /// leaving halfway through hands somebody the colours screen while the controllers are still
    /// being re-cut underneath it. The other buttons in that strip have always been held back for
    /// this; this one was held back only on there being segments, which is the whole of the bug.
    /// </remarks>
    private bool CanFinishSetup => HasSegments && !IsBusy;

    partial void OnIsBusyChanged(bool value)
    {
        FinishSetupCommand.NotifyCanExecuteChanged();
        SaveProjectCommand.NotifyCanExecuteChanged();
        WriteEverythingAgainCommand.NotifyCanExecuteChanged();
        FixClocksCommand.NotifyCanExecuteChanged();
        TidyOutputsCommand.NotifyCanExecuteChanged();
    }

    partial void OnHasUnsavedChangesChanged(bool value)
    {
        SaveProjectCommand.NotifyCanExecuteChanged();

        // Nothing unsaved means the project is what the controllers hold, so it is what the next
        // "what changed" is measured from. Taken here rather than at each load and save, because
        // this is the one place every way of arriving at "saved" passes through.
        if (!value)
        {
            _savedDocument = LedBalloon.Core.Layout.ProjectChanges.Document(Project);
        }

        RefreshUnsavedSummary();

        // Checked only while nothing is unsaved, so the moment that becomes true is a moment to
        // look - and the moment it stops being true, the warning about an edit in progress goes.
        RefreshOutputTrouble();
    }

    /// <summary>The project as it was last loaded or saved, which the unsaved list is measured from.</summary>
    private System.Text.Json.Nodes.JsonObject? _savedDocument;

    /// <summary>
    /// What "Unsaved changes" is about, one line each - shown when the label is hovered or clicked.
    /// </summary>
    /// <remarks>
    /// The label used to say only that something was different, which left nothing to go on when
    /// deciding whether to save or throw it away - least of all when the answer was "nothing you
    /// did". The project is compared in its saved form; the timetable, the power-cut setting, the
    /// preset repairs and the output settings live outside it and are said from their own flags.
    /// </remarks>
    [ObservableProperty] private string _unsavedSummary = string.Empty;

    /// <summary>Works the list out again, for the moment somebody looks at it.</summary>
    [RelayCommand]
    public void RefreshUnsavedSummary()
    {
        if (!HasUnsavedChanges)
        {
            UnsavedSummary = string.Empty;
            return;
        }

        List<string> lines = UnsavedLines();

        UnsavedSummary = lines.Count == 0
            ? "Something changed and was put back - saving would write the same thing again."
            : string.Join(Environment.NewLine, lines.Select(line => "• " + line));
    }

    /// <summary>
    /// Everything that differs from what the controllers hold, one line each; empty when nothing
    /// does, whatever the unsaved flag says.
    /// </summary>
    /// <remarks>
    /// The flag is set by anything that might have changed something, and some of those turn out
    /// to have changed nothing. Closing the app asks about saving only when this has something in
    /// it: being asked to save changes after only putting saved scenes on the house is being asked
    /// about nothing.
    /// </remarks>
    private List<string> UnsavedLines()
    {
        var lines = new List<string>();

        if (!HasUnsavedChanges)
        {
            return lines;
        }

        if (_savedDocument is { } saved)
        {
            lines.AddRange(LedBalloon.Core.Layout.ProjectChanges.Describe(
                saved, LedBalloon.Core.Layout.ProjectChanges.Document(Project)));
        }

        if (ScheduleChanged)
        {
            lines.Add("The timetable");
        }

        if (BootStateChanged)
        {
            lines.Add("What the house comes back to after a power cut");
        }

        foreach (((string key, string name), PresetRepair repair) in _presetRepairs)
        {
            string controller = Project.FindController(key)?.DisplayName() ?? key;
            lines.Add(repair == PresetRepair.Delete
                ? $"Preset '{name}' on {controller} to be deleted"
                : $"Preset '{name}' on {controller} to be stretched to the strip");
        }

        foreach ((string key, int number) in _pendingOutputSettings.Keys)
        {
            string controller = Project.FindController(key)?.DisplayName() ?? key;
            lines.Add($"Output {number} settings on {controller}");
        }

        return lines;
    }

    /// <summary>Bumped when segments are added or removed, so the canvas re-watches the list.</summary>
    [ObservableProperty] private int _layoutRevision;

    /// <summary>
    /// Live state per controller, so the canvas colors each run from the box that drives it rather
    /// than from whichever controller happens to be selected.
    /// </summary>
    [ObservableProperty] private IReadOnlyDictionary<string, WledState> _controllerStates =
        new Dictionary<string, WledState>();

    private bool _suppressPush;
    private bool _rebuildingRows;

    public MainViewModel()
        : this(scanForControllers: true)
    {
    }

    /// <summary>
    /// The same view model without the scan the app opens with, and without going looking for the
    /// preferences file.
    /// <para>
    /// Only tests pass either. A scan looks for real controllers on the real network, and a test that
    /// wants to watch one controller connect cannot also be sweeping the house for others; and the
    /// preferences are a real file in the user's own folder, which a test has no business reading or
    /// writing. Everything else about the view model is the same either way.
    /// </para>
    /// </summary>
    internal MainViewModel(
        bool scanForControllers,
        AppPreferences? preferences = null,
        IWledDiscovery? discovery = null)
    {
        _preferences = preferences ?? AppPreferences.Load();
        _discovery = discovery ?? new ZeroconfWledDiscovery();


        if (!scanForControllers)
        {
            return;
        }

        // Finding the controllers is the app's first job, so do it without being asked.
        Dispatcher.UIThread.Post(async void () => await ScanAsync());
    }

    /// <summary>Connected controllers. A setup detail; the rest of the UI works through the project.</summary>
    public ObservableCollection<DeviceViewModel> Devices { get; } = [];

    /// <summary>Every preset on every controller, merged into one list and de-duplicated by name.</summary>
    public ObservableCollection<HousePreset> Presets { get; } = [];

    /// <summary>Effects the selected segment's controller can run.</summary>
    public ObservableCollection<PickerOption> SegmentEffects { get; } = [];

    /// <summary>Palettes the selected segment's controller holds.</summary>
    public ObservableCollection<PaletteOption> SegmentPalettes { get; } = [];

    public ObservableCollection<PresetGapRow> PresetGaps { get; } = [];

    /// <summary>
    /// The repairs asked for and not yet carried out, by controller and preset name.
    /// </summary>
    /// <remarks>
    /// Here rather than on the rows, because the rows do not survive. The list is rebuilt whenever
    /// the presets are read, and a save reads them several times over - so a flag held on a row was
    /// thrown away partway through the very save that was meant to act on it, and the delete asked
    /// for found nothing pending by the time it looked.
    /// </remarks>
    private readonly Dictionary<(string Key, string Name), PresetRepair> _presetRepairs = [];

    /// <summary>True when some preset on some controller no longer covers its strip.</summary>
    public bool HasPresetGaps => PresetGaps.Count > 0;

    /// <summary>
    /// The trouble in one sentence, for the screen somebody is actually looking at.
    /// </summary>
    /// <remarks>
    /// On the main screen rather than only in Setup, because this is a fault in the house and not a
    /// detail of its description: a preset that pins a length recalls that length, so LEDs somebody
    /// has since counted and told the app about go dark whenever a wall button or the phone app
    /// fires it. Nothing on this screen would otherwise ever mention it.
    /// </remarks>
    public string PresetGapNotice => PresetGaps.Count switch
    {
        0 => string.Empty,
        1 => PresetGaps[0].Trouble,
        _ => $"{PresetGaps.Count} presets on the controllers were saved when the strips were " +
             $"shorter, and leave LEDs dark when they run.",
    };

    public ObservableCollection<string> LayoutConflicts { get; } = [];

    /// <summary>The segment list, each row knowing which controller drives it.</summary>
    public ObservableCollection<SegmentRow> SegmentRows { get; } = [];

    /// <summary>Per-controller coverage, so it is obvious what has not been described yet.</summary>
    public ObservableCollection<ControllerCoverage> Coverage { get; } = [];

    /// <summary>Overlaps and gaps, kept up to date as lengths are typed.</summary>
    public ObservableCollection<string> LayoutWarnings { get; } = [];

    /// <summary>
    /// Which controller a controller-level action is about.
    /// <para>
    /// Passed in rather than remembered. There used to be a selected controller, because the list
    /// showed one box's runs at a time and something had to say which. Now every controller is on
    /// screen with its own runs, so a selection had nothing left to do but sit behind the buttons
    /// deciding which box they applied to - which is worse than saying so outright.
    /// </para>
    /// </summary>
    private ControllerCoverage? _fallbackController;


    /// <summary>
    /// What clicking the photo does right now.
    /// <para>
    /// Clicking means two different things depending on the mode — pick a run, or place a point —
    /// so a single fixed sentence was wrong half the time.
    /// </para>
    /// </summary>
    public string PhotoHint => IsDrawingSegment
        ? SelectedSegment is { } drawing
            ? $"Drawing '{drawing.Name}'. Click along the stretch, starting at the end where LED 1 is. " +
              "Each click adds a point; extra clicks follow a corner. Press Done drawing when you reach the end."
            : "Pick a stretch on the left before tracing it."
        // No "not traced yet" line here: the segment's own row in the panel already says that,
        // under the segment it is about, where it is not competing with the photo.
        //
        // The dragging is said only while a traced segment is open, because that is the only time
        // the handles are on screen - said always, it would be an instruction to do something
        // invisible.
        : SelectedSegment is { HasGeometry: true } open
            ? $"Drag any point on '{open.Name}' to move it; right-click one to delete it. " +
              "Trace it on the photo starts again from scratch."
            : "Click a stretch on the photo to select it. To move or re-trace one, open it on the left and press Trace it on the photo.";

    /// <summary>True while the selected run has no line on the photo.</summary>
    public bool SelectedSegmentNeedsDrawing => SelectedSegment is { HasGeometry: false };

    public bool HasLayoutWarnings => LayoutWarnings.Count > 0;

    /// <summary>The row selected in the list. Drives <see cref="SelectedSegment"/>.</summary>
    public SegmentRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (!SetProperty(ref _selectedRow, value))
            {
                return;
            }

            // The rows are buttons rather than list items now, so which one looks picked is the
            // row's own business.
            foreach (SegmentRow row in SegmentRows)
            {
                row.IsSelected = ReferenceEquals(row, value);
            }

            SelectedSegment = value?.Segment;
        }
    }

    /// <summary>Picks a run from the list. Bound to the row itself, which is a button.</summary>
    [RelayCommand]
    private void PickSegmentRow(SegmentRow? row) => SelectedRow = row;

    /// <summary>
    /// The segment the panel is editing, or null while it is showing the list.
    /// <para>
    /// The editor takes over the panel rather than floating above it. As a popup it covered the
    /// photo, which ruled out putting the tracing buttons in it - and tracing is the one thing in
    /// there that needs the photo. In the panel there is room for them and nothing is hidden.
    /// </para>
    /// </summary>
    [ObservableProperty] private SegmentRow? _editingRow;

    /// <summary>True while the panel is showing one segment instead of the list.</summary>
    public bool IsEditingSegment => EditingRow is not null;

    partial void OnEditingRowChanged(SegmentRow? value)
    {
        OnPropertyChanged(nameof(IsEditingSegment));
        OnPropertyChanged(nameof(IsShowingControllers));

        // Editing one is also picking it: the photo highlights it, and tracing acts on it.
        if (value is not null)
        {
            SelectedRow = value;
        }
    }

    /// <summary>Opens the editor on a segment.</summary>
    [RelayCommand]
    private void EditSegment(SegmentRow? row) => EditingRow = row;


    /// <summary>
    /// Points every segment at the output it is plugged into, and works the starts out again.
    /// <para>
    /// Layouts written before outputs were modelled carry a start and nothing else, so the output
    /// has to be read back out of that start against the controller's own wiring. For a layout that
    /// already agreed with its hardware this changes no number at all.
    /// </para>
    /// </summary>
    private void MatchSegmentsToWiring()
    {
        foreach (DeviceViewModel device in Devices)
        {
            if (device.DeviceKey is not { } key || device.Outputs.Count == 0)
            {
                continue;
            }

            Project.AssignOutputs(key, [.. device.Outputs]);
            Project.Reflow(key);
        }
    }


    // ---- One LED output's own settings -----------------------------------------------------------

    /// <summary>The output the panel is editing, or null while it is showing the list.</summary>
    [ObservableProperty] private OutputGroup? _editingOutput;

    public bool IsEditingOutput => EditingOutput is not null;

    /// <summary>True only when the panel is showing the controllers, rather than an editor.</summary>
    public bool IsShowingControllers => !IsEditingSegment && !IsEditingOutput;

    /// <summary>Colour orders, in WLED's own numbering, for the picker.</summary>
    public IReadOnlyList<string> ColorOrders { get; } = LedOutputWriter.ColorOrders;

    [ObservableProperty] private string? _outputColorOrder;
    [ObservableProperty] private int _outputMilliampsPerLed;
    [ObservableProperty] private int _outputSkipFirst;
    [ObservableProperty] private bool _outputOffRefresh;

    /// <summary>
    /// Output settings changed but not yet written, keyed by controller and output number.
    /// <para>
    /// Held rather than written on the spot. These are controller settings like the lengths beside
    /// them, and one Save writing all of it is both fewer trips to flash and one story about what
    /// "unsaved" means - Revert takes these back too.
    /// </para>
    /// </summary>
    private readonly Dictionary<(string Key, int Number), LedOutputSettings> _pendingOutputSettings =
        new();

    /// <summary>True while the fields are being filled from the device, so that is not an edit.</summary>
    private bool _loadingOutput;

    partial void OnEditingOutputChanged(OutputGroup? value)
    {
        OnPropertyChanged(nameof(IsEditingOutput));
        OnPropertyChanged(nameof(IsShowingControllers));

        if (value is null)
        {
            return;
        }

        _loadingOutput = true;
        try
        {
            // Whatever is staged for this output wins over what the controller last said, so
            // stepping out of the editor and back in does not quietly undo an edit.
            LedOutputSettings settings = _pendingOutputSettings.TryGetValue(
                (value.ControllerKey, value.Number), out LedOutputSettings? staged)
                ? staged
                : value.Bus is { } bus
                    ? new LedOutputSettings(bus.ColorOrder, bus.MilliampsPerLed, bus.SkipFirst, bus.OffRefresh)
                    : new LedOutputSettings(0, 30, 0, false);

            OutputColorOrder = settings.ColorOrder >= 0 && settings.ColorOrder < ColorOrders.Count
                ? ColorOrders[settings.ColorOrder]
                : ColorOrders[0];

            OutputMilliampsPerLed = settings.MilliampsPerLed;
            OutputSkipFirst = settings.SkipFirst;
            OutputOffRefresh = settings.OffRefresh;
        }
        finally
        {
            _loadingOutput = false;
        }
    }

    partial void OnOutputColorOrderChanged(string? value) => StageOutputSettings();

    partial void OnOutputMilliampsPerLedChanged(int value) => StageOutputSettings();

    partial void OnOutputSkipFirstChanged(int value) => StageOutputSettings();

    partial void OnOutputOffRefreshChanged(bool value) => StageOutputSettings();

    private void StageOutputSettings()
    {
        if (_loadingOutput || EditingOutput is not { } output)
        {
            return;
        }

        int order = Math.Max(0, ColorOrders.ToList().IndexOf(OutputColorOrder ?? ColorOrders[0]));

        _pendingOutputSettings[(output.ControllerKey, output.Number)] = new LedOutputSettings(
            order, OutputMilliampsPerLed, OutputSkipFirst, OutputOffRefresh);

        HasUnsavedChanges = true;
    }

    /// <summary>Opens the settings for one LED output.</summary>
    [RelayCommand]
    private void EditOutput(OutputGroup? output)
    {
        if (output is { IsReal: true })
        {
            EditingOutput = output;
        }
    }

    /// <summary>Goes back to the controllers. The edits stay staged until Save.</summary>
    [RelayCommand]
    private void CloseOutputEditor() => EditingOutput = null;

    /// <summary>
    /// Writes any staged output settings to their controllers.
    /// <para>
    /// Part of Save rather than a button of its own. They are controller settings exactly like the
    /// output lengths written beside them, and splitting them off left two kinds of unsaved change
    /// with two different ways to undo them.
    /// </para>
    /// </summary>
    /// <returns>How many outputs were actually written.</returns>
    private async Task<int> PushOutputSettingsAsync()
    {
        if (_pendingOutputSettings.Count == 0)
        {
            return 0;
        }

        int written = 0;

        foreach (((string key, int number), LedOutputSettings settings) in _pendingOutputSettings.ToList())
        {
            if (DeviceFor(key) is not { } device)
            {
                continue;
            }

            if (await new WledConfigClient(device.Host).SetLedOutputSettingsAsync(number - 1, settings))
            {
                written++;
            }
        }

        _pendingOutputSettings.Clear();

        await OnEveryControllerAsync(async device =>
        {
            await device.RefreshOutputsAsync();
            return true;
        });

        return written;
    }

    /// <summary>
    /// Drops a run onto an output, at a place in the chain. The one move that replaced both the
    /// arrows and the "which output" picker.
    /// </summary>
    public void DropSegment(SegmentRow dragged, string controllerKey, int output, int index)
    {
        ArgumentNullException.ThrowIfNull(dragged);

        Segment segment = dragged.Segment;
        string? from = segment.ControllerKey;

        if (!string.Equals(from, controllerKey, StringComparison.OrdinalIgnoreCase))
        {
            segment.ControllerKey = controllerKey;
            segment.SegmentId = null;
        }

        Project.PlaceOnOutput(segment, output, index);

        if (from is not null && !string.Equals(from, controllerKey, StringComparison.OrdinalIgnoreCase))
        {
            Project.Reflow(from);
        }

        AfterProjectChanged(
            $"'{segment.Name}' is on output {output} of {ControllerNameFor(controllerKey)} now.");
    }

    /// <summary>Moves a run one place earlier along its output.</summary>
    [RelayCommand]
    private void MoveSegmentEarlier(SegmentRow? row) => MoveEditingSegment(-1, row);

    /// <summary>Moves a run one place later along its output.</summary>
    [RelayCommand]
    private void MoveSegmentLater(SegmentRow? row) => MoveEditingSegment(1, row);

    private void MoveEditingSegment(int delta, SegmentRow? row = null)
    {
        if ((row ?? EditingRow)?.Segment is not { } segment)
        {
            return;
        }

        if (!Project.MoveWithinOutput(segment, delta))
        {
            Status = delta < 0
                ? $"'{segment.Name}' is already first on that output."
                : $"'{segment.Name}' is already last on that output.";
            return;
        }

        SegmentRow? keep = EditingRow;
        AfterProjectChanged($"Moved '{segment.Name}' {(delta < 0 ? "earlier" : "later")} along output {Math.Max(1, segment.Output)}.");

        // The rows are rebuilt, so the editor has to be pointed at the new one for the same segment.
        EditingRow = SegmentRows.FirstOrDefault(row => ReferenceEquals(row.Segment, segment)) ?? keep;
    }

    /// <summary>Goes back to the list. Nothing to apply - the fields edit the segment directly.</summary>
    [RelayCommand]
    private void CloseSegmentEditor()
    {
        // Leaving mid-trace would strand the photo in drawing mode with nothing to finish it.
        if (IsDrawingSegment)
        {
            FinishDrawingSegment();
        }

        EditingRow = null;
    }

    /// <summary>Picks a controller, expanding its runs underneath it.</summary>
    [RelayCommand]
    private void PickController(ControllerCoverage? controller)
    {
        _fallbackController = controller;

        if (controller is not null && DeviceFor(controller.Key) is { } device)
        {
            SelectedDevice = device;
        }
    }

    private SegmentRow? _selectedRow;

    /// <summary>Brings in one controller's outputs as segments, named after it.</summary>
    [RelayCommand]
    private async Task ImportFromControllerAsync(ControllerCoverage? controller)
    {
        ControllerCoverage? coverage = controller ?? _fallbackController;

        if (coverage is null || DeviceFor(coverage.Key) is not { } device)
        {
            return;
        }

        // It replaces rather than adds, and what it replaces includes the lines traced on the
        // photo - which are the slowest thing here to redo. Nothing about the button's name says
        // that, so the question does.
        int existing = Project.SegmentsOn(coverage.Key).Count;

        if (existing > 0)
        {
            if (Ask is not { } ask)
            {
                return;
            }

            ConfirmResult answer = await ask(new ConfirmRequest(
                Title: $"Replace {coverage.Name}'s stretches?",
                Message: $"{coverage.Name} already has {Stretches(existing)} described. Reading its " +
                         "wiring replaces all of them, including where they are traced on the photo. " +
                         "Nothing reaches the controllers until you save, so Revert brings them back.",
                AcceptText: "Replace them",
                CancelText: "Leave them alone"));

            if (!answer.Accepted)
            {
                return;
            }
        }

        SelectedDevice = device;
        await ImportSegmentsFromDeviceAsync();
    }

    /// <summary>A one-line summary of the hardware, so it can sit quietly in the status bar.</summary>
    public string ControllerSummary
    {
        get
        {
            int connected = Devices.Count(d => d.IsConnected);
            return Devices.Count switch
            {
                0 => "No controllers",
                1 => connected == 1 ? "1 controller connected" : "1 controller offline",
                _ => $"{connected} of {Devices.Count} controllers connected",
            };
        }
    }

    public bool HasSegments => Project.Segments.Count > 0;

    /// <summary>
    /// How many bytes the controllers can actually spare for a photo, read from what each one
    /// reports free rather than assumed. A cramped build simply yields zero and the photo stays
    /// local; nothing here is tuned to the hardware it was developed on.
    /// </summary>
    public int PhotoBudgetBytes => PhotoPreparer.BudgetFor(
        Devices.Select(d => d.Info?.FileSystem?.FreeKb ?? 0).Where(kb => kb > 0));

    public bool IsDesignMode => Mode == AppMode.Design;

    public bool IsSetupMode => Mode == AppMode.Setup;

    public bool IsStartingMode => Mode == AppMode.Starting;

    /// <summary>What has happened so far, so the wait is legible rather than blank.</summary>
    public ObservableCollection<string> StartupSteps { get; } = [];

    /// <summary>True once the first scan finished having found nothing.</summary>
    [ObservableProperty] private bool _startupFoundNothing;

    private void Step(string message) => StartupSteps.Add(message);

    /// <summary>What the color controls are pointed at right now.</summary>
    public string SelectionLabel => SelectedSegment?.Name ?? "The whole house";

    partial void OnModeChanged(AppMode value)
    {
        OnPropertyChanged(nameof(IsDesignMode));
        OnPropertyChanged(nameof(IsSetupMode));
        OnPropertyChanged(nameof(IsStartingMode));
    }

    [RelayCommand]
    private void GoToSetup()
    {
        Mode = AppMode.Setup;
    }

    /// <summary>
    /// Goes straight to the presets that have gone stale, rather than to Setup's front page.
    /// </summary>
    /// <remarks>
    /// The banner offers one thing and should arrive at it. Landing on the first tab and leaving
    /// somebody to find the right one is the kind of half-answer that makes a banner feel like an
    /// advertisement.
    /// </remarks>
    [RelayCommand]
    private void SortOutPresets()
    {
        Mode = AppMode.Setup;
        ActiveTab = PresetsTab;
    }

    /// <summary>
    /// Leaves setup behind and goes back to choosing colors, once the changes have been dealt with.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Saving the layout is not only writing a document: it re-cuts the segment boundaries on the
    /// controllers. Until it has happened the colours screen is drawing a house the controllers do
    /// not have - lengthen a run here and the box still thinks it is the old length, so the photo,
    /// the strip and anything applied all disagree with the wall, and the LEDs just accounted for
    /// stay dark. That is a screen quietly lying, which is worse than a question.
    /// </para>
    /// <para>
    /// So the way out asks, and both answers are ways out. Staying is offered too, because somebody
    /// who pressed Done by mistake should not have to choose between writing to the house and
    /// losing their work.
    /// </para>
    /// </remarks>
    [RelayCommand(CanExecute = nameof(CanFinishSetup))]
    private async Task FinishSetupAsync()
    {
        if (HasUnsavedChanges && SyncTargets().Count > 0 && Ask is { } ask)
        {
            ConfirmResult answer = await ask(new ConfirmRequest(
                Title: "Save what you changed?",
                Message: "The controllers do not have these changes yet, and the colours screen " +
                         "draws the house as described here — so until they are saved it shows a " +
                         "house the controllers are not set up for." +
                         (EditedSceneNames(Project.Scenes, _editedScenes) is { Length: > 0 } scenes
                             ? $" Changed: {scenes}."
                             : string.Empty),
                AcceptText: "Save and go",
                AlternateText: "Throw them away",
                CancelText: "Stay here"));

            switch (answer.Choice)
            {
                case ConfirmChoice.Accept:
                    await SaveAsync(force: false);

                    // A save that could not land leaves the changes exactly where they were, so
                    // going anyway would be going on without them after being told they were kept.
                    if (HasUnsavedChanges)
                    {
                        return;
                    }

                    break;

                case ConfirmChoice.Alternate:
                    await ReloadFromControllersAsync(keepMode: true);
                    break;

                default:
                    return;
            }
        }

        Mode = AppMode.Design;
        Status = HasSegments
            ? "Click a stretch on the photo to change what it is showing."
            : "Nothing described yet — describe at least one stretch in Setup first.";
    }

    /// <summary>Points the color controls back at the whole house.</summary>
    /// <summary>
    /// Renames the open scene.
    /// <para>
    /// A button rather than a box, because the name was already on screen twice - in the picker and
    /// in the heading - and a third copy that happened to be editable was not obviously a rename.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task RenameSceneAsync()
    {
        if (SelectedScene is not { Scene: { } scene } row || Ask is not { } ask)
        {
            return;
        }

        ConfirmResult answer = await ask(new ConfirmRequest(
            Title: "Rename this scene",
            Message: "The controllers keep a copy under this name, so saving afterwards renames it " +
                     "there too and any timer pointing at it follows.",
            AcceptText: "Rename",
            CancelText: "Cancel",
            InputLabel: "Scene name",
            InputDefault: scene.Name));

        if (!answer.Accepted || answer.Input is not { Length: > 0 } name)
        {
            return;
        }

        row.Name = name;
        RebuildScenes();
        SelectedScene = Scenes.FirstOrDefault(r => ReferenceEquals(r.Scene, scene));

        AfterProjectChanged($"Renamed to '{scene.Name}'.");
    }

    /// <summary>Opens the glossary.</summary>
    [RelayCommand]
    private async Task ShowGlossaryAsync()
    {
        if (ShowHelp is { } show)
        {
            await show();
        }
    }

    /// <summary>The kinds of light you can hang, in the words someone hanging them would use.</summary>
    public IReadOnlyList<FixtureChoice> FixtureStyles { get; } =
    [
        new(FixtureStyle.PointSource, "Addressable strip, facing out",
            "Bare pixels you can see. Each LED is a point of color."),
        new(FixtureStyle.DiffusedStrip, "Rope or diffused channel",
            "A continuous line of glow with no visible pixels."),
        new(FixtureStyle.Downlight, "Downlights under an eave",
            "Aimed at the wall below. You see overlapping scallops, not the lights."),
        new(FixtureStyle.Uplight, "Uplights from the ground",
            "Aimed up the wall."),
    ];

    /// <summary>Swaps which end of the selected run LED 1 is at.</summary>
    [RelayCommand]
    private void FlipSegmentDirection()
    {
        if (SelectedSegment is not { } segment)
        {
            return;
        }

        segment.Reverse = !segment.Reverse;
        Status = $"'{segment.Name}' now starts at the {(segment.Reverse ? "far" : "first")} end you clicked.";
    }

    // ---- The project lives on the controllers ---------------------------------------------------

    /// <summary>
    /// Writes the layout to every connected controller.
    /// <para>
    /// Mirrored rather than split, so any one controller is enough to rebuild the house — and so a
    /// second person on the same network opens LedBalloon and simply finds it, with nothing copied
    /// between machines.
    /// </para>
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSaveProject))]
    private Task SaveProjectAsync() => SaveAsync(force: false);

    /// <summary>
    /// Nothing to write, or already writing.
    /// </summary>
    /// <remarks>
    /// Greyed rather than hidden. A Save button that comes and goes is a Save button you have to
    /// look for, and the question it answers - is there anything of mine not written down yet -
    /// is worth being able to ask of a control that is always in the same place.
    /// </remarks>
    private bool CanSaveProject => HasUnsavedChanges && !IsBusy;

    /// <summary>
    /// Writes the layout out again whether or not anything here has changed.
    /// </summary>
    /// <remarks>
    /// "Nothing has changed in the project" is not the same claim as "the house already holds
    /// this", and Save only ever knew the first. So when a controller drifts - edited from WLED's
    /// own pages, repaired by hand, or left behind by a version of this app that wrote something
    /// differently - there was no way to say "go and look, and put right whatever does not match".
    /// <para>
    /// It is not a bigger hammer than Save. Every step still compares before it writes, so a house
    /// that already agrees is read and left alone; what this skips is the guess about whether it
    /// is worth asking.
    /// </para>
    /// </remarks>
    [RelayCommand(CanExecute = nameof(CanWriteAgain))]
    private Task WriteEverythingAgainAsync() => SaveAsync(force: false);

    private bool CanWriteAgain => !IsBusy;

    /// <summary>Saves over a newer revision, once the user has said that is what they want.</summary>
    [RelayCommand]
    private Task OverwriteNewerRevisionAsync() => SaveAsync(force: true);

    private async Task SaveAsync(bool force)
    {
        IReadOnlyList<SyncTarget> targets = SyncTargets();
        if (targets.Count == 0)
        {
            Status = "No connected controller to save to.";
            return;
        }

        IsBusy = true;
        Status = "Saving the layout to the controllers...";

        // Several writes to every controller, and on a slow network a few seconds of a window that
        // appears to be doing nothing. Which part it is on is the useful thing to show: the parts
        // that take longest - re-cutting the segments, publishing the scenes - are the ones with
        // nothing on screen to account for them.
        using IProgressHandle? progress = ShowProgress?.Invoke("Saving to the controllers");

        try
        {
            progress?.Say("Writing the layout");
            // Cached locally either way: if the controllers cannot hold it, this machine still can.
            if (PhotoBytes is { Length: > 0 })
            {
                PhotoCache.Save(PhotoBytes);
            }

            ProjectSaveResult result = await ProjectSync.SaveAsync(
                Project, targets, PhotoBytes, PhotoBudgetBytes, force);

            if (!result.AnySucceeded)
            {
                SaveBlockedByNewerRevision = result.Failures.Any(f => f.StartsWith("Not saved:", StringComparison.Ordinal));
                Status = result.Failures.Count > 0
                    ? string.Join("  ", result.Failures)
                    : "Could not save to any controller.";
                return;
            }

            SaveBlockedByNewerRevision = false;
            HasUnsavedChanges = false;
            _editedScenes.Clear();

            // The open scene is now what the controllers hold, so it is no longer "changed" and
            // what "Keep as a new scene instead" would put back is this version, not the one it
            // was opened at. Left up, the banner went on saying saving would write over the scene
            // straight after a save had done exactly that.
            SceneEdited = false;
            _sceneBeforeEdit = SelectedScene?.Scene?.Clone();

            // Saving the description and making the hardware match it are the same intention.
            // The outputs go first: a segment cannot reach past the total, so lengthening the
            // output has to happen before the segment that needs the room is pushed.
            string pushed = string.Empty;
            try
            {
                progress?.Say("Setting the LED output lengths");
                int lengthened = await PushOutputLengthsAsync();

                progress?.Say("Writing the output settings");
                int settings = await PushOutputSettingsAsync();

                progress?.Say("Moving the WLED segment boundaries to match");
                int count = await PushGeometryAsync();

                pushed = count > 0 ? $" {count} controller(s) re-cut to match." : string.Empty;

                if (lengthened > 0)
                {
                    // Not "lengthened": correcting a count downwards shortens the output, and the
                    // message was written the day it only ever went one way.
                    pushed += $" LED output lengths written to {lengthened} controller(s).";
                }

                if (settings > 0)
                {
                    pushed += $" {settings} output(s) had their settings written.";
                }

                // Publishing writes down what each controller now holds, and that bookkeeping is
                // part of the document. Kept here rather than left for the next save: it is the
                // only record of what we wrote, and without it an edit made on a controller cannot
                // be told from the scene itself having moved on.
                string beforePublishing = Project.Fingerprint();

                progress?.Say("Putting the scenes on the controllers");
                int published = await PublishScenesAsync();

                // After the scenes, because a timer names a scene and can only be pointed at one
                // the controller is already holding. Before the bookkeeping below, so a timetable
                // that will not write is reported with everything else rather than on its own.
                // Before the timetable, not after. Deleting a preset frees the slot a timer was
                // pointing at, so the timetable has to be written against the slots that will
                // exist rather than the ones that did - otherwise a line is left aimed at a slot
                // whose preset has just gone.
                bool repairing = _presetRepairs.Count > 0;

                progress?.Say("Repairing the presets that were asked about");
                await ApplyPresetRepairsAsync();

                // After the scenes and the repairs, because this points at a slot and the slot has
                // to exist and hold the right thing first. Before the timetable, because writing
                // that ends by reading the controllers back - and that read fills the same picker
                // this is about, so a choice made here would be overwritten by the old value before
                // it was ever sent.
                // Only when there is something it could have to do: the setting was changed, or a
                // scene was written or a preset repaired, either of which can move the slot it names.
                // It read every controller's configuration on every save otherwise, to find each
                // time that nothing had changed.
                (int boots, List<string> bootTrouble) = (0, []);

                if (BootStateChanged || published > 0 || repairing)
                {
                    progress?.Say("Saying what to come back to after a power cut");
                    (boots, bootTrouble) = await WriteBootStateAsync();
                }

                if (boots > 0)
                {
                    pushed += $" {boots} controller(s) told what to come back to after a power cut.";
                }

                foreach (string complaint in bootTrouble)
                {
                    pushed += $" {complaint}";
                }

                // Only when there is something it could have to do: the timetable was edited, or a
                // scene was written or a preset repaired, either of which can move the slot a timer
                // points at. Otherwise the step was run - and named in the progress window - on every
                // save, a colour change included, which read as the timetable being written when
                // nobody had touched it. The write itself still compares before it posts.
                int timetables = 0;

                if (ScheduleChanged || published > 0 || repairing)
                {
                    progress?.Say(ScheduleChanged
                        ? "Writing the timetable"
                        : "Checking the timetable still points at the right presets");
                    timetables = await WriteScheduleAsync();
                }

                if (timetables > 0)
                {
                    pushed += $" The timetable was written to {timetables} controller(s).";
                }

                if (Project.Fingerprint() != beforePublishing)
                {
                    ProjectSaveResult bookkeeping = await ProjectSync.SaveAsync(
                        Project, targets, PhotoBytes, PhotoBudgetBytes, force);

                    if (bookkeeping.AnySucceeded)
                    {
                        result = bookkeeping;
                    }
                }

                if (published > 0)
                {
                    pushed += $" {published} scene(s) published, so the timers and the wall button can reach them.";
                }

                if (_driftKept.Count > 0)
                {
                    // The project changed after it was written, so this revision does not have it.
                    // Saying so beats letting a read-back look like it landed when it did not.
                    HasUnsavedChanges = true;
                    pushed += $" Took {string.Join(" and ", _driftKept)} into the scene \u2014 save again to " +
                              "put that everywhere.";
                }

                if (_driftSkipped.Count > 0)
                {
                    pushed += $" Left {string.Join(" and ", _driftSkipped)} as it is; the scene and the " +
                              "controller still disagree.";
                }
            }
            catch (Exception ex)
            {
                pushed = $" The layout was stored but a controller would not take its WLED segments: {ex.Message}";
            }

            // Said in terms of what was written. A save that found everything already in place
            // used to report "Saved revision 36 to ." - the sentence assumed there was a list of
            // controllers to name, and saying nothing changed is both shorter and the answer to
            // the question the reader actually has.
            string wrote = result.AlreadyHeld
                ? pushed.Length > 0
                    ? $"The layout was already on the controllers.{pushed}"
                    : "Nothing had changed, so nothing was written."
                : $"Saved revision {result.Revision} to {string.Join(" and ", result.SavedTo)}.{pushed}";

            Status = result.Failures.Count == 0
                ? wrote
                : $"{wrote.TrimEnd('.')}, but {string.Join("  ", result.Failures)}";
        }
        catch (Exception ex)
        {
            Status = $"Could not save: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Tells each controller how long its LED outputs really are, when the runs plugged into them
    /// say something different.
    /// <para>
    /// This is the half that was missing. The layout knew the porch had eight LEDs and the
    /// controller still thought that output had twenty-five on it, so WLED clamped the segment and
    /// the last three stayed dark whatever anyone asked for.
    /// </para>
    /// </summary>
    /// <returns>How many controllers were actually written to.</returns>
    private async Task<int> PushOutputLengthsAsync()
    {
        int written = await OnEveryControllerAsync(async device =>
        {
            if (device.DeviceKey is not { } key)
            {
                return false;
            }

            IReadOnlyList<(int Number, int Length)> wanted = Project.OutputLengths(key);

            if (wanted.Count == 0)
            {
                return false;
            }

            // By position, and only as far as the layout has anything to say. An output with no
            // runs on it keeps whatever length it was given.
            var lengths = new int[wanted.Max(o => o.Number)];
            foreach ((int number, int length) in wanted)
            {
                lengths[number - 1] = length;
            }

            return await new WledConfigClient(device.Host).SetLedOutputLengthsAsync(lengths);
        });

        if (written > 0)
        {
            // The controller re-reads its wiring on a configuration write, so ours is now stale.
            await OnEveryControllerAsync(async device =>
            {
                await device.RefreshOutputsAsync();
                return true;
            });
        }

        return written;
    }

    /// <summary>
    /// Does one piece of work on every controller at once, and says how many of them it changed.
    /// <para>
    /// At once, because each controller is a separate box on the network answering on its own, and
    /// a request to one takes a tenth to a quarter of a second whatever the other two are doing.
    /// Every step of a save used to go round them in turn, so each step took three times as long as
    /// its slowest controller instead of as long as it.
    /// </para>
    /// <para>
    /// Started from the UI thread, and the work resumes there between requests, so nothing it
    /// touches in the view model is touched from two threads at once - only the waiting overlaps.
    /// </para>
    /// </summary>
    private async Task<int> OnEveryControllerAsync(Func<DeviceViewModel, Task<bool>> work)
    {
        bool[] changed = await Task.WhenAll(Devices.ToList().Select(work));
        return changed.Count(c => c);
    }

    /// <summary>Reads the newest layout off the controllers and adopts it.</summary>
    [RelayCommand]
    private Task LoadProjectAsync() => ReloadFromControllersAsync(keepMode: false);

    /// <summary>
    /// Throws away edits the controllers have not been told about.
    /// <para>
    /// There is no undo stack here, and there does not need to be one: nothing this app changes
    /// reaches the house until it is saved, so the controllers' own copy is a standing snapshot of
    /// the last good state. Reverting is reading it back.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task RevertAsync()
    {
        if (!HasUnsavedChanges)
        {
            Status = "Nothing to put back - the controllers already have this layout.";
            return;
        }

        if (Ask is not { } ask)
        {
            return;
        }

        ConfirmResult answer = await ask(new ConfirmRequest(
            Title: "Throw away unsaved changes?",
            Message: "The layout goes back to the copy stored on the controllers. Everything " +
                     "changed since the last save is lost. The controllers themselves are not " +
                     "touched either way.",
            AcceptText: "Revert",
            CancelText: "Keep editing"));

        if (answer.Accepted)
        {
            await ReloadFromControllersAsync(keepMode: true);
        }
    }

    /// <param name="keepMode">
    /// True when reading the layout back should not also move the user somewhere else. Reverting
    /// happens while setting the house up, and being thrown into the colors panel for it is not a
    /// reasonable answer to "put that back".
    /// </param>
    private async Task ReloadFromControllersAsync(bool keepMode)
    {
        IReadOnlyList<SyncTarget> targets = SyncTargets();
        if (targets.Count == 0)
        {
            return;
        }

        try
        {
            ProjectLoadResult result = await ProjectSync.LoadAsync(targets);

            foreach (string note in result.Notes)
            {
                LayoutConflicts.Add(note);
            }

            if (!result.Found)
            {
                return;
            }

            // The panel's editor is pointed at a row belonging to the project about to be thrown
            // away. Left open it keeps showing that row's values - which after a revert are the
            // very edits being undone - while editing nothing that still exists.
            CloseSegmentEditor();

                Project = result.Project!;

            // Nothing selected: the main screen is about the whole house until a segment is clicked.
            // This used to pick the first segment so that Setup's list opened on a row - but the two
            // screens share the selection, so Setup's convenience decided what the main screen opened
            // on, and it opened on whichever segment happened to be first in the project.
            SelectedSegment = null;

            // Names in the loaded project win over whatever the devices call themselves.
            foreach (DeviceViewModel device in Devices)
            {
                if (device.DeviceKey is { } key)
                {
                    device.AssignedName = Project.FindController(key)?.Name;
                }
            }

            // This machine's cache first, then the controllers, then ask. Never a file path.
            // The cache is keyed by the hash of the contents and that hash is in the layout just
            // read, so a hit is provably the right photo - and proving it is worth doing, because
            // the alternative is pulling 400 KB off an ESP32's flash, which takes the better part
            // of two seconds and was being done on every single start for a file already on disk.
            byte[]? photo = PhotoCache.LoadVerified(Project.PhotoHash);
            bool fromCache = photo is not null;

            photo ??= await ProjectSync.LoadPhotoAsync(targets);

            if (photo is { Length: > 0 })
            {
                PhotoBytes = photo;

                if (!fromCache)
                {
                    PhotoCache.Save(photo);
                }
            }
            else if (!string.IsNullOrWhiteSpace(Project.PhotoHash))
            {
                MissingPhotoNotice =
                    "This layout has a house photo that was too large for the controllers. " +
                    "Load the same picture once and it will be remembered on this machine.";
            }

            // Reverting has to take back staged output settings too, or they would survive a
            // "throw away unsaved changes" and land on the controller at the next save.
            _pendingOutputSettings.Clear();

            // The lists point at objects belonging to the project just replaced.
            SelectedScene = null;
            RebuildLooks();
            RebuildScenes();

            MatchSegmentsToWiring();

            AfterProjectChanged(
                $"Loaded revision {Project.Revision} from {result.LoadedFrom} — " +
                $"{Stretches(Project.Segments.Count)}, {Project.TotalLeds} LEDs.");

            // Freshly loaded is not unsaved. Working the starts out again is not a change: for a
            // layout that already agreed with its wiring it lands on the same numbers.
            HasUnsavedChanges = false;

            // Except for palettes the controllers hold that this layout does not know yet, which
            // are taken in now that there is a layout to take them into - and that is a change.
            TakeInControllerPalettes();
            RebuildPaletteGradients();

            // The scenes those ids named belong to the project just thrown away.
            _editedScenes.Clear();

            if (_starting)
            {
                Step($"Found {Stretches(Project.Segments.Count)} across {Project.TotalLeds} LEDs");
            }
            else if (!keepMode)
            {
                Mode = HasSegments ? AppMode.Design : AppMode.Setup;
            }
        }
        catch (Exception ex)
        {
            Status = $"Could not read the layout from the controllers: {ex.Message}";
        }
    }

    private IReadOnlyList<SyncTarget> SyncTargets() =>
        [.. Devices
            .Where(d => d.DeviceKey is not null)
            .Select(d => new SyncTarget(d.DeviceKey!, d.Host, d.DisplayName))];

    // ---- Setup: finding and naming the hardware -------------------------------------------------

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (IsScanning || _listening is { IsCompleted: false })
        {
            // The second condition is the one that is easy to miss: the scan returns while the
            // listener is still going, so "not scanning" does not mean "not looking".
            return;
        }

        IsScanning = true;
        StartupFoundNothing = false;
        Status = "Browsing for WLED controllers...";

        if (_starting)
        {
            // A second look starts a fresh account of it rather than appending to the first.
            StartupSteps.Clear();
            Step("Looking for controllers on the network");
        }

        try
        {
            // Not awaited: the listener runs to the end of its window in the background while the
            // rest of this method gets on with the controllers it already has. It is started, not
            // spawned - an async method called from the UI thread resumes on the UI thread - so
            // everything it touches is still touched from the one thread that owns it.
            var first = new TaskCompletionSource();
            Task listening = ListenForControllersAsync(first);
            _listening = listening;

            await Task.WhenAny(first.Task, listening);

            if (first.Task.IsCompletedSuccessfully)
            {
                // Controllers on one network answer within milliseconds of each other - measured
                // at one - so a second is a generous grace for the rest. It is only a grace: one
                // that misses it is picked up by the listener, so the number decides how often
                // the slower path runs, never whether a controller is found.
                await Task.Delay(SettlingTime);
            }
            else
            {
                // Nothing answered. The window closing is the only answer there is.
                await listening;
            }

            Status = Devices.Count == 0
                ? "No controllers found. mDNS does not cross subnets or most VPNs; add the address by hand."
                : ControllerSummary + ".";

            AfterDevicesChanged();

            if (_starting && Devices.Count > 0)
            {
                Step("Reading the layout from the controllers");
            }

            await LoadPalettesAsync();
            await LoadFrameTimesAsync();
            // The controllers hold the layout, so a fresh machine finds the house already
            // described.
            //
            // Before the timetable, not after. A timetable line names a scene, and the scenes
            // arrive with the project - read the other way round, every line that fired a scene
            // came back pointing at nothing, because at that moment the app knew of no scenes.
            await LoadProjectAsync();

            await LoadScheduleAsync();

            // From here a controller that turns up late has to be caught up by the listener
            // instead, because this pass is over.
            _readyForLatecomers = true;

            if (_starting)
            {
                FinishStarting();
            }
        }
        catch (Exception ex)
        {
            Status = $"Scan failed: {ex.Message}";

            if (_starting)
            {
                Step($"Scan failed: {ex.Message}");
                FinishStarting();
            }
        }
        finally
        {
            IsScanning = false;
        }
    }

    /// <summary>How long to keep the startup sequence waiting for a second controller.</summary>
    private static readonly TimeSpan SettlingTime = TimeSpan.FromSeconds(1);

    /// <summary>The discovery window, while it is still open.</summary>
    private Task? _listening;

    /// <summary>True once the startup passes have run and a new controller has missed them.</summary>
    private bool _readyForLatecomers;

    /// <summary>
    /// Watches the network for the whole discovery window, adding controllers as they answer.
    /// </summary>
    /// <remarks>
    /// The window is a fixed five seconds and mDNS gives no way to know it is finished, so waiting
    /// it out used to be half of startup - four seconds of nothing, after both controllers had
    /// already answered in the first one. Listening past the point where the app carries on costs
    /// nothing and means the number can stay generous: a controller slow to answer is added when
    /// it does, rather than missed because the window was shortened to make startup quick.
    /// </remarks>
    /// <param name="first">Completed when the first controller is added, to release the caller.</param>
    private async Task ListenForControllersAsync(TaskCompletionSource first)
    {
        try
        {
            await foreach (WledDiscoveryResult found in _discovery.DiscoverAsync(TimeSpan.FromSeconds(5)))
            {
                // Asked of the add rather than read off the count. A controller that has moved
                // is added at its new address and dropped at its old one, which leaves the count
                // where it was - and was taken for "already known", so a rescan that found
                // nothing but a moved controller sat out the whole window before carrying on.
                if (!await AddDeviceAsync(found.ConnectHost, found.Name))
                {
                    // Already known, so nothing has changed and nobody needs telling.
                    continue;
                }

                first.TrySetResult();

                if (_readyForLatecomers)
                {
                    await CatchUpAsync();
                }
            }
        }
        finally
        {
            // Cleared here rather than at the end of the scan, which returns while this is still
            // running - clearing it there set it and unset it in consecutive statements, and the
            // catch-up below could never have fired.
            _readyForLatecomers = false;

            // So a caller waiting on it is released even when nothing was ever found.
            first.TrySetResult();
        }
    }

    /// <summary>
    /// Gives a controller that answered after the startup passes had run the same treatment they
    /// would have given it.
    /// </summary>
    /// <remarks>
    /// The passes read every controller rather than one, so this repeats work already done. That is
    /// the cheap half of startup and this is the rare path; a newcomer getting the same handling as
    /// the rest is worth more than saving it. Re-reading the layout is the point of the exercise
    /// rather than a side effect: a controller that was not there for the first read never had its
    /// copy weighed against the others, and its revision may be the newest of them.
    /// </remarks>
    private async Task CatchUpAsync()
    {
        await LoadPalettesAsync();
        await LoadFrameTimesAsync();

        // The project first, so the timetable has scenes to name. See the first pass.
        await LoadProjectAsync();
        await LoadScheduleAsync();

        AfterDevicesChanged();
        Status = ControllerSummary + ".";
    }

    /// <summary>
    /// Leaves the starting screen for whichever half of the app fits.
    /// <para>
    /// Nothing found is not a failure to hurry past: it stays on the starting screen with a way
    /// forward, because dropping someone into an empty Setup with no explanation is worse.
    /// </para>
    /// </summary>
    private void FinishStarting()
    {
        if (Devices.Count == 0)
        {
            StartupFoundNothing = true;
            Step("No controllers answered.");
            return;
        }

        _starting = false;
        Mode = HasSegments ? AppMode.Design : AppMode.Setup;

        // The last thing that happens at startup, and the first moment both halves are in hand:
        // the controllers have answered and the project describing them has loaded.
        ReadTheHouseAtStartup();

        Status = HasSegments
            ? "Click a stretch on the photo to change what it is showing."
            : "Describe the stretches plugged into each controller to get started.";
    }

    /// <summary>Gives up waiting for a controller to answer and goes to Setup to add one by hand.</summary>
    [RelayCommand]
    private void ContinueWithoutControllers()
    {
        _starting = false;
        StartupFoundNothing = false;
        Mode = AppMode.Setup;
        Status = "No controllers found. Add one by address under Controllers.";
    }

    [RelayCommand]
    private async Task AddManualAsync()
    {
        if (string.IsNullOrWhiteSpace(ManualHost))
        {
            return;
        }

        string host = ManualHost.Trim();
        ManualHost = string.Empty;

        await AddDeviceAsync(host, null);
        AfterDevicesChanged();

        // Added from the starting screen: that is the controller it was waiting for.
        if (_starting && Devices.Count > 0)
        {
            await LoadProjectAsync();
            FinishStarting();
        }
    }

    /// <summary>Adds the controller at <paramref name="host"/> and connects to it.</summary>
    /// <returns>False when that address was already in the list, so nothing was added.</returns>
    internal async Task<bool> AddDeviceAsync(string host, string? discoveredName)
    {
        if (Devices.Any(d => string.Equals(d.Host, host, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var device = new DeviceViewModel(host, discoveredName);
        Devices.Add(device);

        // Before it is connected, not after. Connecting is when a controller reports almost
        // everything it has to report - its effect list among it - and this used to be wired up
        // afterwards, so all of it was announced to nobody. Everything derived from it then sat at
        // whatever it had been before the controller answered, for the rest of the session: the photo
        // held an empty effect list and drew every effect on the house as a flat colour.
        device.PropertyChanged += OnDevicePropertyChanged;

        if (_starting)
        {
            Step($"Found a controller at {host}");
        }

        await device.ConnectAsync();

        if (_starting)
        {
            Step(device.Capabilities is { } capabilities
                ? $"    {device.DisplayName} — {capabilities.LedCount} LEDs, {device.Effects.Count} effects"
                : $"    {device.DisplayName} — {device.Status}");
        }

        if (device.DeviceKey is { } key)
        {
            // Drop a stale entry for the same physical box at an old address.
            foreach (DeviceViewModel duplicate in Devices
                         .Where(d => !ReferenceEquals(d, device) &&
                                     string.Equals(d.DeviceKey, key, StringComparison.OrdinalIgnoreCase))
                         .ToList())
            {
                duplicate.PropertyChanged -= OnDevicePropertyChanged;
                Devices.Remove(duplicate);
                StopLookingFor(duplicate);
                _ = duplicate.DisposeAsync();

                // The selection follows the box, not the address. Left alone it pointed at an entry
                // that had just been disposed, and every button on the controller panel spoke to
                // the address the controller had left.
                if (ReferenceEquals(SelectedDevice, duplicate))
                {
                    SelectedDevice = device;
                }

                AnnounceEffectNames();
            }

            ControllerRef stored = Project.RegisterController(
                key,
                device.Host,
                device.Info?.MdnsHostName,
                device.Info?.Name);

            device.AssignedName = stored.Name;
        }

        SelectedDevice ??= device;

        // Here as well as on the property changes, because the audit needs three things that do not
        // arrive together: the controller in this list, its presets, and its LED count. Hung off any
        // one of those it runs at a moment when another is still missing, finds nothing, and never
        // runs again - the check is only as good as the moment it is made.
        RefreshPresetGaps();

        return true;
    }

    // ---- A controller that has moved -------------------------------------------------------------

    /// <summary>
    /// How long a controller may be gone before it is looked for somewhere else.
    /// </summary>
    /// <remarks>
    /// Long enough to sit out a reboot, which brings a WLED box back at the address it had in well
    /// under this; short enough that a lease that really has moved is caught while somebody is
    /// still wondering why the roof stopped answering. Settable so a test does not wait it out.
    /// </remarks>
    internal TimeSpan MoveGrace { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>How long to wait between looks while a lost controller stays lost.</summary>
    internal TimeSpan MoveRetry { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The controllers being looked for, each with the means of calling the search off.</summary>
    private readonly Dictionary<DeviceViewModel, System.Threading.CancellationTokenSource> _lost = [];

    /// <summary>
    /// Starts or stops looking for a controller as its live connection drops and comes back.
    /// </summary>
    /// <remarks>
    /// The socket retries the address it was given and only that address, forever. That is right
    /// for a reboot or a Wi-Fi blink and useless for a new DHCP lease, which is the one case where
    /// the box is fine and simply somewhere else - and until this, nothing but a manual "Look
    /// again" ever found it there.
    /// </remarks>
    private void OnControllerConnectionChanged(DeviceViewModel device)
    {
        if (device.IsConnected)
        {
            StopLookingFor(device);
            return;
        }

        if (device.DeviceKey is null || _lost.ContainsKey(device) || !Devices.Contains(device))
        {
            return;
        }

        var search = new System.Threading.CancellationTokenSource();
        _lost[device] = search;
        _ = LookForMovedControllerAsync(device, search);
    }

    private void StopLookingFor(DeviceViewModel device)
    {
        if (_lost.Remove(device, out System.Threading.CancellationTokenSource? search))
        {
            search.Cancel();
        }
    }

    private async Task LookForMovedControllerAsync(
        DeviceViewModel device,
        System.Threading.CancellationTokenSource search)
    {
        try
        {
            await Task.Delay(MoveGrace, search.Token);

            while (!search.IsCancellationRequested && Devices.Contains(device) && !device.IsConnected)
            {
                if (await RelocateAsync(device, search.Token))
                {
                    return;
                }

                await Task.Delay(MoveRetry, search.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // It came back where it was, or it was replaced. Either way the search is over.
        }
        finally
        {
            if (_lost.TryGetValue(device, out System.Threading.CancellationTokenSource? current) &&
                ReferenceEquals(current, search))
            {
                _lost.Remove(device);
            }
        }
    }

    /// <summary>
    /// Looks for a controller that has stopped answering at its address, and moves to wherever it is
    /// answering now.
    /// </summary>
    /// <remarks>
    /// The box is recognised by its MAC, read from whatever answers - never by an address or a name
    /// alone, since an address that has been given up is free to be given to anything else on the
    /// network. Nothing is reloaded: the palettes, frame times and the project are all keyed by MAC,
    /// so they are still this controller's at its new address, and reloading the project here would
    /// have thrown away whatever had not been saved yet.
    /// </remarks>
    /// <returns>True when the controller was found somewhere else and is now listed there.</returns>
    internal async Task<bool> RelocateAsync(
        DeviceViewModel lost,
        System.Threading.CancellationToken cancellationToken = default)
    {
        if (lost.DeviceKey is not { } key || IsScanning || _listening is { IsCompleted: false })
        {
            // A scan in progress will find it at its new address by itself.
            return false;
        }

        string? found = await FindControllerElsewhereAsync(key, lost, cancellationToken);

        if (found is null || cancellationToken.IsCancellationRequested || !Devices.Contains(lost))
        {
            return false;
        }

        string was = lost.Host;
        string name = lost.DisplayName;

        await AddDeviceAsync(found, null);

        if (Devices.Contains(lost))
        {
            // Whatever answered did not finish connecting, so the old entry is still the one there
            // is. Take the new one back out rather than leave two half-working entries for one box.
            if (Devices.FirstOrDefault(d => string.Equals(d.Host, found, StringComparison.OrdinalIgnoreCase))
                is { } failed && !ReferenceEquals(failed, lost))
            {
                failed.PropertyChanged -= OnDevicePropertyChanged;
                Devices.Remove(failed);
                _ = failed.DisposeAsync();
            }

            return false;
        }

        RefreshForDevices();
        Status = $"{name} moved from {was} to {found}, and is connected there.";

        return true;
    }

    /// <summary>
    /// Where the controller with this MAC is answering now, other than anywhere already listed.
    /// </summary>
    private async Task<string?> FindControllerElsewhereAsync(
        string key,
        DeviceViewModel lost,
        System.Threading.CancellationToken cancellationToken)
    {
        bool Listed(string host) =>
            Devices.Any(d => string.Equals(d.Host, host, StringComparison.OrdinalIgnoreCase));

        // The service browse first: it is what found the controller in the first place, and it
        // answers with an address and a port.
        using (var browsing = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            try
            {
                await foreach (WledDiscoveryResult result in _discovery.DiscoverAsync(
                                   TimeSpan.FromSeconds(5), browsing.Token))
                {
                    if (!Listed(result.ConnectHost) &&
                        await AnswersAsAsync(result.ConnectHost, key, cancellationToken))
                    {
                        // Found, so the rest of the window is not needed.
                        browsing.Cancel();
                        return result.ConnectHost;
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // The window was called off from in here.
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A browse that fails outright still leaves the name to try.
            }
        }

        // Then the name WLED gives itself from its MAC, through the operating system's own resolver
        // - a second, independent route to the same answer, for a network the browse does not
        // reach. A name that still resolves to the old address is skipped by the listing check.
        string? mdns = Project.FindController(key)?.MdnsHost ?? lost.Info?.MdnsHostName;

        if (mdns is not { Length: > 0 })
        {
            return null;
        }

        System.Net.IPAddress[] addresses;

        using (var resolving = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            resolving.CancelAfter(TimeSpan.FromSeconds(3));

            try
            {
                addresses = await System.Net.Dns.GetHostAddressesAsync(
                    mdns, System.Net.Sockets.AddressFamily.InterNetwork, resolving.Token);
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or ArgumentException ||
                                       (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                return null;
            }
        }

        foreach (System.Net.IPAddress address in addresses)
        {
            string host = address.ToString();

            if (!Listed(host) && await AnswersAsAsync(host, key, cancellationToken))
            {
                return host;
            }
        }

        return null;
    }

    /// <summary>Whether whatever is at <paramref name="host"/> is the controller with this MAC.</summary>
    private static async Task<bool> AnswersAsAsync(
        string host,
        string key,
        System.Threading.CancellationToken cancellationToken)
    {
        try
        {
            using var client = new WledClient(host, TimeSpan.FromSeconds(3));
            WledResponse? answer = await client.GetAsync(cancellationToken);

            return string.Equals(answer?.Info?.DeviceKey, key, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is WledException or HttpRequestException or TaskCanceledException or
                                       System.Text.Json.JsonException or UriFormatException &&
                                   !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>
    /// Names the controller, everywhere it has a name.
    /// <para>
    /// One action, because there is only one idea here. The name goes into the project — which
    /// lives on the controllers — and into WLED's own device name, so the WLED app agrees with
    /// LedBalloon. If the device refuses its half, the project half still stands and says so.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task RenameControllerAsync()
    {
        if (SelectedDevice is not { DeviceKey: { } key } device || string.IsNullOrWhiteSpace(ControllerNameEdit))
        {
            return;
        }

        string name = ControllerNameEdit.Trim();

        ControllerRef stored = Project.RegisterController(key, device.Host, device.Info?.MdnsHostName, null);
        stored.Name = name;
        device.AssignedName = name;

        OnPropertyChanged(nameof(Project));
        RebuildSegmentRows();
        HasUnsavedChanges = true;

        try
        {
            Status = $"Naming it '{name}'...";
            await new WledConfigClient(device.Host).SetDeviceNameAsync(name);
            Status = $"Called '{name}' here and by the controller itself. Save to keep it.";
        }
        catch (Exception ex)
        {
            Status = $"Called '{name}' in LedBalloon, but the controller kept its own name ({ex.Message}). " +
                     "Everything here still works; only the WLED app will disagree.";
        }
    }

    // ---- Segments -------------------------------------------------------------------------------

    /// <summary>Builds segments from the selected controller's physical outputs.</summary>
    [RelayCommand]
    private async Task ImportSegmentsFromDeviceAsync()
    {
        if (SelectedDevice is not { DeviceKey: { } key } device)
        {
            return;
        }

        try
        {
            IReadOnlyList<LedBus> buses = await new WledConfigClient(device.Host).GetLedBusesAsync();
            if (buses.Count == 0)
            {
                Status = "No LED outputs in /cfg.json. A settings PIN blocks that endpoint.";
                return;
            }

            Project.Segments.RemoveAll(s =>
                string.Equals(s.ControllerKey, key, StringComparison.OrdinalIgnoreCase));

            int index = 0;
            foreach (LedBus bus in buses)
            {
                Project.Segments.Add(new Segment
                {
                    Name = $"{device.DisplayName} output {index + 1}",
                    ControllerKey = key,
                    Start = bus.Start,
                    Count = bus.Length,
                    SegmentId = index,
                    Reverse = bus.Reversed,
                });

                index++;
            }

            AfterProjectChanged($"Imported {Stretches(buses.Count)} from {device.DisplayName}. " +
                                "Split them into the stretches you actually hung, then trace them on the photo.");
        }
        catch (Exception ex)
        {
            Status = $"Could not read the configuration: {ex.Message}";
        }
    }

    /// <summary>
    /// Works out the layout from what the selected controller already knows, and surfaces the
    /// disagreements between its presets for the user to settle.
    /// </summary>
    [RelayCommand]
    private async Task ProposeLayoutAsync()
    {
        if (SelectedDevice is not { DeviceKey: { } key } device)
        {
            return;
        }

        LayoutConflicts.Clear();

        try
        {
            IReadOnlyList<LedBus> buses = await new WledConfigClient(device.Host).GetLedBusesAsync();

            LayoutProposal proposal = LayoutInference.Propose(
                [.. device.Presets],
                buses,
                device.State,
                device.Capabilities?.LedCount);

            foreach (string conflict in proposal.Conflicts)
            {
                LayoutConflicts.Add(conflict);
            }

            if (proposal.Segments.Count == 0)
            {
                Status = "Not enough evidence to propose a layout. Import the outputs and split them by hand.";
                return;
            }

            proposal.AddTo(Project, key, device.DisplayName);

            AfterProjectChanged(
                $"Proposed {Stretches(proposal.Segments.Count)} on {device.DisplayName}" +
                (proposal.Conflicts.Count == 0
                    ? ". Everything agreed."
                    : $". {proposal.Conflicts.Count} disagreement(s) need your call - see Setup."));
        }
        catch (Exception ex)
        {
            Status = $"Could not work out the layout: {ex.Message}";
        }
    }

    /// <summary>
    /// Adds a segment to a controller.
    /// <para>
    /// The controller comes from the button that was pressed. It used to be inferred from whatever
    /// had last been clicked, which was right often enough to hide that it was a guess.
    /// </para>
    /// </summary>
    [RelayCommand]
    private void AddSegment(ControllerCoverage? controller)
    {
        string? key = controller?.Key
                      ?? _fallbackController?.Key
                      ?? SelectedSegment?.ControllerKey
                      ?? SelectedDevice?.DeviceKey;

        if (key is null)
        {
            Status = "Connect a controller first.";
            return;
        }

        AddSegmentTo(key);
    }

    /// <summary>Adds a run to the end of one output, which is the only place it can go.</summary>
    [RelayCommand]
    private void AddSegmentToOutput(OutputGroup? output)
    {
        if (output is null)
        {
            return;
        }

        AddSegmentTo(output.ControllerKey, output.Number);
    }

    private void AddSegmentTo(string key, int output = 0)
    {
        IReadOnlyList<Segment> existing = Project.SegmentsOn(key);

        // On the end of the same output as the run before it, which is where another length of
        // lights most often goes. Its start is not set here at all - Reflow works that out.
        if (output <= 0)
        {
            output = existing.Count == 0 ? 1 : Math.Max(1, existing[^1].Output);
        }

        // Named after its controller, because "Segment 1" on two controllers is two "Segment 1"s.
        var segment = new Segment
        {
            Name = $"{ControllerNameFor(key)} {existing.Count + 1}",
            ControllerKey = key,
            Output = output,
            Count = 50,
        };

        Project.Segments.Add(segment);
        Project.Reflow(key);
        AfterProjectChanged($"Added '{segment.Name}'. Set its length, then trace it on the photo.");
        SelectedSegment = segment;

        // Straight into the editor: a new segment is named "South 3" and 50 LEDs long, and neither
        // of those is right. Both fields are the first thing in there.
        EditingRow = SegmentRows.FirstOrDefault(row => ReferenceEquals(row.Segment, segment));
    }

    /// <summary>
    /// Removes a run, having asked first, and offers to close the gap it leaves.
    /// <para>
    /// Asks because there is no undo. It used to go straight ahead on one click, and the run was
    /// gone from the list with nothing but a sentence in the status bar to say so.
    /// </para>
    /// <para>
    /// The gap matters as much as the removal. LEDs are numbered along the wire, so taking a run
    /// out of the middle leaves the ones after it addressed past a stretch that no longer belongs
    /// to anything - which lights the wrong part of the house. Closing it pulls them back down.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task DeleteSegmentAsync(SegmentRow? row)
    {
        Segment? segment = row?.Segment ?? SelectedSegment;

        if (segment is null || Ask is not { } ask)
        {
            return;
        }

        // No "close the gap" to offer any more: the runs left on the output simply close up, since
        // their starts are worked out from the lengths rather than stored.
        ConfirmResult answer = await ask(new ConfirmRequest(
            Title: $"Remove '{segment.Name}'?",
            Message: $"{segment.Count} LEDs on {ControllerNameFor(segment.ControllerKey)}. The stretches after it " +
                     "on that output move back to close up. Nothing reaches the controllers until you save, " +
                     "so Revert - or closing without saving - brings it back.",
            AcceptText: "Remove",
            CancelText: "Keep it"));

        if (!answer.Accepted)
        {
            return;
        }

        string? key = segment.ControllerKey;

        Project.Segments.Remove(segment);
        SelectedSegment = null;

        if (key is not null)
        {
            Project.Reflow(key);
        }

        AfterProjectChanged($"Removed '{segment.Name}'. Revert to put it back.");
    }

    /// <summary>
    /// Makes each controller's own segments match the project's runs.
    /// <para>
    /// Part of saving rather than a button of its own. Describing a run and telling the controller
    /// about it are one intention; splitting them left people wondering which of two similar
    /// buttons they still owed, and a controller whose segments disagree with the description puts
    /// colors on the wrong LEDs.
    /// </para>
    /// </summary>
    private async Task<int> PushGeometryAsync()
    {
        IReadOnlyDictionary<string, WledState> byController = SceneResolver.ResolveGeometry(Project);

        return await OnEveryControllerAsync(async device =>
        {
            if (device.DeviceKey is not { } key || !byController.TryGetValue(key, out WledState? state))
            {
                return false;
            }

            await device.Device.ApplyNowAsync(state);
            return true;
        });
    }

    /// <summary>
    /// Writes every scene onto the controllers it covers, as a preset of the same name.
    /// <para>
    /// Part of saving rather than a button, because the reason presets exist at all is that a
    /// controller can recall one without a PC — the 23:30 timer, the wall button, the phone app.
    /// Publishing on save buys that without charging the user a second concept to learn.
    /// </para>
    /// <para>
    /// A controller already holding exactly what would be written is left alone. Flash has a finite
    /// write budget and saving a layout is not a reason to spend one.
    /// </para>
    /// </summary>
    /// <returns>How many scenes were actually written somewhere.</returns>
    private async Task<int> PublishScenesAsync()
    {
        if (Project.Scenes.Count == 0 && _scenesToUnpublish.Count == 0)
        {
            return 0;
        }

        var published = new HashSet<string>(StringComparer.Ordinal);
        var removed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rewritten = new HashSet<Scene>();
        bool anyPalettes = false;

        _driftKept.Clear();
        _driftSkipped.Clear();

        // One question on screen at a time. The controllers are published side by side, and two of
        // them finding an edit made in the WLED app would otherwise ask both at once.
        using var asking = new SemaphoreSlim(1, 1);

        async Task<DriftChoice> Settle(Scene scene, DriftReport report)
        {
            await asking.WaitAsync();

            try
            {
                return await SettleDriftAsync(scene, report);
            }
            finally
            {
                asking.Release();
            }
        }

        // Every controller at once, each reading its preset file once, publishing every scene into
        // it and writing it back once. It used to be one scene at a time across the controllers in
        // turn, with the whole file read again for every scene on every box - thirty reads before
        // anything was known to have changed, every one of them waiting for the last.
        async Task PublishTo(DeviceViewModel device)
        {
            await using PresetBook book = await PresetBook.OpenAsync(device.Host);

            if (device.DeviceKey is { } key && Project.SegmentsOn(key).Count > 0)
            {
                // A playlist that finishes dark finishes on the preset the timers use for it.
                if (Project.Scenes.Any(scene => PlaylistPlan.For(Project, scene, key) is { EndsDark: true }))
                {
                    await ScenePublisher.PublishAsync(key, book, TimedSwitch.Off());
                }

                // The ones that run a playlist last, because a playlist names its scenes by slot and
                // a scene saved for the first time has none until it is written.
                foreach (Scene scene in Project.Scenes.OrderBy(scene => scene.Playlists.Count > 0))
                {
                    // A scene that names no run on this box has nothing to say here. Publishing
                    // anyway would put an adopted "Bpm" on North that blacks it out, which is
                    // neither what the scene means nor what the preset it came from does.
                    if (!Mentions(scene, key))
                    {
                        if (scene.PublishedAs is { Length: > 0 } stale &&
                            ScenePublisher.Remove(book, stale) is not null)
                        {
                            lock (removed)
                            {
                                removed.Add(stale);
                            }
                        }

                        scene.Published.Remove(key);
                        continue;
                    }

                    WledPreset preset = ScenePublisher.BuildFor(Project, scene, key, book.Presets);

                    // The house's palettes put on this controller and the preset pointed at where
                    // they sit here. Before the comparison, not after: a palette landing in a
                    // different slot changes the preset, and comparing the un-remapped one would
                    // call it unchanged.
                    if (await HousePalettes.ToControllerAsync(
                            Project, device.Host, await FilesOnAsync(device), preset.Segments) > 0)
                    {
                        anyPalettes = true;
                    }

                    Scene target = scene;

                    ScenePublication result = await ScenePublisher.PublishAsync(
                        key,
                        book,
                        preset,
                        scene.PublishedAs,
                        scene.Published.GetValueOrDefault(key),
                        report => Settle(target, report));

                    if (result.Written)
                    {
                        lock (published)
                        {
                            published.Add(scene.Id);

                            if (preset.Playlist is not null)
                            {
                                rewritten.Add(scene);
                            }
                        }
                    }

                    // What the controller holds now, so that next time we can tell an edit made
                    // there from the scene itself having moved on.
                    lock (scene.Published)
                    {
                        if (result.Hash is { Length: > 0 } written)
                        {
                            scene.Published[key] = written;
                        }
                        else
                        {
                            scene.Published.Remove(key);
                        }
                    }
                }
            }

            // Scenes deleted since the last save. Their published copies go now, which is safe
            // because deleting is refused while a timer points at one.
            foreach (string name in _scenesToUnpublish)
            {
                if (ScenePublisher.Remove(book, name) is not null)
                {
                    lock (removed)
                    {
                        removed.Add(name);
                    }
                }
            }

            if (await book.FlushAsync())
            {
                // The timetable names its entries by what the slots hold, and some just changed.
                await device.Device.RefreshPresetsAsync();
            }
        }

        await Task.WhenAll(Devices.ToList().Select(PublishTo));
        await RestartAsync(rewritten);

        // Recorded once the controllers have it, so a rename knows which slot to land in and the
        // list can say whether the timers can reach this yet.
        foreach (Scene scene in Project.Scenes)
        {
            scene.PublishedAs = scene.Name;
        }

        _scenesToUnpublish.Clear();

        // No timetable read here. The save that called this goes on to check the timetable whenever
        // something was published or removed, and that ends by reading it back; reading it here too
        // was the same three controllers asked the same question twice in a row.

        if (anyPalettes)
        {
            // Those controllers hold palettes they did not a moment ago, and the photo draws runs
            // from that list.
            await LoadPalettesAsync();
        }
        return published.Count + removed.Count;
    }

    // ---- Lights ---------------------------------------------------------------------------------

    /// <summary>
    /// Sends everything the photo is showing that the lights have not been told about.
    /// <para>
    /// One button for both kinds of held-back change, because from the outside they are the same
    /// thing: the photo is ahead of the house, and this catches the house up.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task SendPendingAsync()
    {
        if (_presetIsPending && SelectedPreset is { } preset)
        {
            await ApplyPresetAsync(preset);
        }

        if (_heldPatches.Count > 0)
        {
            // Taken before sending so a failure part way through does not leave half of them
            // still pending and half already gone.
            var held = new Dictionary<string, WledState>(_heldPatches, StringComparer.OrdinalIgnoreCase);
            _heldPatches.Clear();

            bool anyWaitedForTheDark = false;

            foreach (KeyValuePair<string, WledState> patch in held)
            {
                if (DeviceFor(patch.Key) is not { } device)
                {
                    continue;
                }

                // The same wait a live edit gets, since this button and the sync switch are meant to
                // mean the same thing. A controller that is switched off has nothing to show either
                // way, so what was held for one reason is now held for the other.
                if (patch.Value.On is null && !device.IsOn)
                {
                    Hold(_darkPatches, patch.Key, patch.Value);
                    anyWaitedForTheDark = true;
                    continue;
                }

                PostAndNote(device, patch.Value);
            }

            Status = anyWaitedForTheDark
                ? "Ready \u2014 it will show when you switch the house on."
                : "Sent.";
        }

        RebuildPendingStates();
    }

    /// <summary>Throws away what has not been sent, so the photo goes back to showing the house.</summary>
    [RelayCommand]
    private void DiscardPending()
    {
        _heldPatches.Clear();

        // Including the ones waiting for the house to come on. "Showing what the lights are actually
        // doing" has to mean all of it, or switching the house on later would spring edits that were
        // thrown away.
        _darkPatches.Clear();
        _presetIsPending = false;

        _applyingPreset = true;
        try
        {
            SelectedPreset = null;
        }
        finally
        {
            _applyingPreset = false;
        }

        // The master controls were moved while sync was off, so put them back where the hardware
        // actually is rather than leaving them reading a value nobody sent.
        ReadMasterFromDevices();

        RebuildPresetDetails(null);
        RebuildPendingStates();

        Status = "Showing what the lights are actually doing.";
    }

    /// <summary>Recalls a preset on every controller that stores it.</summary>
    private async Task ApplyPresetAsync(HousePreset? preset)
    {
        if (preset is null)
        {
            return;
        }

        IsBusy = true;
        _applyingPreset = true;

        try
        {
            foreach (PresetPlacement placement in preset.Placements)
            {
                if (DeviceFor(placement.ControllerKey) is { } device)
                {
                    await device.Device.ApplyNowAsync(new WledState { Preset = placement.Slot });
                }
            }

            // Reality is what was asked for now, so there is nothing left held back - including
            // anything that was waiting for the dark, which this preset has just described over.
            _presetIsPending = false;
            _heldPatches.Clear();
            _darkPatches.Clear();
            RebuildPendingStates();

            // Deliberately only the controllers that store it. Making the rest of the house match
            // used to mean copying this preset onto them, pairing runs by position — which lit
            // South's porch with what North's stairs were doing. A scene is the thing that covers
            // every controller, because each box's part is derived rather than translated.
            Status = preset.IsPartial(Devices.Count)
                ? $"Applied '{preset.Name}' on the controller that stores it; the rest of the house is unchanged."
                : $"Applied '{preset.Name}'.";
        }
        catch (Exception ex)
        {
            Status = $"Could not apply the preset: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            _applyingPreset = false;
        }
    }

    /// <summary>
    /// Which controllers store the previewed preset, said in terms of the house rather than of
    /// hardware.
    /// </summary>
    public string PresetCoverage
    {
        get
        {
            if (SelectedPreset is not { } preset)
            {
                return string.Empty;
            }

            if (!preset.IsPartial(Devices.Count))
            {
                return "Stored on every controller, so it lights the whole house.";
            }

            string[] have = [.. preset.Placements
                .Select(p => DeviceFor(p.ControllerKey)?.DisplayName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .Distinct(StringComparer.CurrentCultureIgnoreCase)];

            string names = have.Length > 0 ? string.Join(" and ", have) : "one controller";

            return $"Only stored on {names}, so recalling it leaves the rest of the house as it was.";
        }
    }

    // ---- Scenes ---------------------------------------------------------------------------------

    /// <summary>
    /// Every named way for the house to look: the scenes in the project, and any preset on a
    /// controller that has not been adopted into one.
    /// </summary>
    public ObservableCollection<SceneRow> Scenes { get; } = [];

    /// <summary>What the scene being edited does, segment by segment.</summary>
    /// <summary>
    /// What the scene does, a group per controller.
    /// </summary>
    /// <remarks>
    /// Grouped rather than flat because brightness belongs to a controller. A flat list of segment
    /// names gives the reader no way to tell which of them a brightness would reach, so the slider
    /// sits at the head of the segments it governs and the arrangement does the explaining.
    /// </remarks>
    public ObservableCollection<ControllerSegments> SceneDetails { get; } = [];

    /// <summary>
    /// A segment's card with the three things a scene can do about it, and the one it does now.
    /// </summary>
    /// <remarks>
    /// The looks come after the two fixed choices because they are the open-ended half of the list:
    /// there are two ways for a scene to say nothing visible and as many ways to say something as
    /// you have named.
    /// </remarks>
    private SceneSegmentRow Choosable(
        Scene scene, Segment run, PresetDetail detail, DeviceViewModel? device)
    {
        Scene.SegmentRole role = scene.RoleOf(run.Id);
        scene.Segments.TryGetValue(run.Id, out SceneEntry? entry);

        Look? worn = entry is null ? null : Project.FindLook(entry.LookId);

        // Shown, but by fields of its own rather than by a name.
        bool itsOwn = role is Scene.SegmentRole.Shown && worn is null;

        // Looks first, then the ways of wearing nothing. Choosing what a segment wears is the
        // everyday use of this list, and those are the exceptions to it - reading them first made
        // the list look like a mode switch that happened to have some looks attached.
        List<SegmentChoice> choices =
        [
            .. Project.Looks.Select(look => Wearable(run, look, look.Name, look.Id, device)),
        ];

        if (itsOwn)
        {
            choices.Add(Wearable(run, entry!, name: null, lookId: null, device));
        }

        // Only in a scene that is already partial, which means one adopted from a preset that did
        // not cover everything. A scene made here covers every segment, and nothing offered on this
        // screen can put a hole in it: one brightness per controller reaches the segments a scene
        // leaves alone as well as the ones it lights, so a hole is a promise the hardware cannot
        // keep. A preset that arrives with one is a different matter - it exists, and pretending
        // otherwise would be editing it into something it is not.
        SegmentChoice? notIncluded = scene.UnlistedSegmentsOff
            ? null
            : new SegmentChoice
            {
                Kind = SegmentChoiceKind.NotIncluded,
                Description = "Not included — keeps doing what it was doing",
            };

        if (notIncluded is not null)
        {
            choices.Add(notIncluded);
        }

        var off = new SegmentChoice { Kind = SegmentChoiceKind.Off, Description = "Off" };
        choices.Add(off);

        SegmentChoice chosen = role switch
        {
            Scene.SegmentRole.NotIncluded => notIncluded ?? off,
            Scene.SegmentRole.Off => off,
            _ when worn is { } look => choices.FirstOrDefault(c =>
                string.Equals(c.LookId, look.Id, StringComparison.Ordinal)) ?? off,
            _ => choices[^(notIncluded is null ? 2 : 3)],
        };

        return new SceneSegmentRow(run.Id, detail, choices, chosen, ChooseSegmentRole, EditSegment);
    }

    /// <summary>
    /// A picker row for something a segment can wear, drawn the way the segment would look.
    /// </summary>
    /// <remarks>
    /// Rendered through the same <see cref="Describe"/> the cards use, against a throwaway segment
    /// carrying the appearance, so a row and the thing it would produce cannot drift apart.
    /// <para>
    /// The palette is deliberately not in the text. WLED names them and nothing here lets anybody
    /// make one or name one, so "Custom 0" is a slot number from the firmware rather than anything
    /// the reader chose or could act on.
    /// </para>
    /// </remarks>
    private SegmentChoice Wearable(
        Segment run, Appearance appearance, string? name, string? lookId, DeviceViewModel? device)
    {
        var wled = new WledSegment { Id = 0 };
        SceneResolver.Wear(wled, run, appearance);

        // Drawn at the brightness this controller will actually be at, so the row and the photo
        // agree. A look is the same look on a dim controller and a bright one; what it looks like
        // is not.
        PresetDetail drawn = Describe(
            run, wled, device, palettes: PalettesOn(run.ControllerKey));

        return new SegmentChoice
        {
            Kind = lookId is null ? SegmentChoiceKind.Unnamed : SegmentChoiceKind.Look,
            LookId = lookId,
            Name = name,
            Description = drawn.IsOff ? "off" : $"{drawn.Effect} · {drawn.Motion}",
            HasAppearance = !drawn.IsOff && drawn.HasPrimary,
            Primary = drawn.PrimarySwatch,
            Secondary = drawn.SecondarySwatch,
            HasSecondary = drawn.HasSecondary,
            Gradient = drawn.PaletteSwatch,
        };
    }

    /// <summary>Opens a segment for editing, from its name on the card.</summary>
    private void EditSegment(string segmentId)
    {
        if (Project.Segments.FirstOrDefault(segment =>
                string.Equals(segment.Id, segmentId, StringComparison.Ordinal)) is { } run)
        {
            PickSegment(run);
        }
    }

    /// <summary>
    /// True when the segment editor is open on a segment of a saved scene, so it can be switched
    /// on and off in that scene.
    /// </summary>
    /// <remarks>
    /// The main screen used to carry a drop-down per segment for this, beside a pencil that opened
    /// this editor, and the two read as competing ways to do one thing. Everything about a segment
    /// in a scene is changed here now - and off has to be among it, because no other control in the
    /// editor can say it: an effect or a palette changed on a segment the scene switches off is
    /// written down and stays dark.
    /// </remarks>
    public bool SegmentHasSceneSwitch => SelectedSegment is not null && SelectedScene?.Scene is not null;

    /// <summary>Whether the segment being edited is lit in the open scene.</summary>
    public bool SegmentLitInScene
    {
        get => SelectedSegment is { } segment &&
               SelectedScene?.Scene is { } scene &&
               scene.RoleOf(segment.Id) != Scene.SegmentRole.Off;
        set
        {
            if (SelectedSegment is not { } segment || value == SegmentLitInScene)
            {
                return;
            }

            if (!value)
            {
                _lookSwitchedOff = OpenLook is { } worn && SelectedScene?.Scene is { } open
                    ? (open.Id, segment.Id, worn.Id)
                    : null;
                ChooseSegmentRole(segment.Id, new SegmentChoice { Kind = SegmentChoiceKind.Off, Description = "Off" });
                RefreshSegmentLit();
                return;
            }

            LightInScene(segment);
            RefreshSegmentLit();
        }
    }

    /// <summary>The look a stretch wore when it was switched off, so switching it back on finds it.</summary>
    private (string Scene, string Segment, string Look)? _lookSwitchedOff;

    private void RefreshSegmentLit()
    {
        OnPropertyChanged(nameof(SegmentHasSceneSwitch));
        OnPropertyChanged(nameof(SegmentLitInScene));
        OnPropertyChanged(nameof(SegmentEditorTitle));
        OnPropertyChanged(nameof(SegmentCanHaveOwnColors));
        RefreshLook();
    }

    /// <summary>
    /// Switches a segment back on in the open scene, showing what it was showing before if the
    /// scene remembers, or what it is showing on the house now if not.
    /// </summary>
    /// <remarks>
    /// Switching a segment off keeps nothing of what it showed, so there is often nothing to come
    /// back to. What is on the house is the nearest thing to an answer the person can see, and every
    /// part of it can be changed in the editor straight afterwards.
    /// </remarks>
    private void LightInScene(Segment segment)
    {
        if (SelectedScene is { Scene: null, Preset: { } fromWled })
        {
            Adopt(fromWled);
        }

        if (SelectedScene is not { Scene: { } scene })
        {
            return;
        }

        if (scene.Segments.TryGetValue(segment.Id, out SceneEntry? entry) &&
            (entry.LookId is not null || entry.Effect is not null || entry.Split is not null))
        {
            entry.On = null;
        }
        else if (_lookSwitchedOff is { } was && was.Scene == scene.Id && was.Segment == segment.Id &&
                 Project.FindLook(was.Look) is not null)
        {
            scene.Wear(segment.Id, was.Look);
        }
        else
        {
            var fresh = new SceneEntry();

            if (segment.ControllerKey is { } key &&
                HouseStates.TryGetValue(key, out WledState? live) &&
                live.Segments?.Any(s => s.Id == Project.WledSegmentIdFor(segment)) == true)
            {
                SceneResolver.Capture(Project, new Dictionary<string, WledState> { [key] = live }, "now")
                    .Segments.GetValueOrDefault(segment.Id, fresh).CopyTo(fresh);
            }

            // Lit whatever the house is doing with it, and at a brightness that shows.
            fresh.On = null;
            if (fresh.Brightness == 0)
            {
                fresh.Brightness = null;
            }

            scene.Segments[segment.Id] = fresh;
        }

        SceneEdited = true;
        _editedScenes.Add(scene.Id);

        OnSelectedSceneChanged(SelectedScene);
        AfterProjectChanged($"'{scene.Name}' changed. Save to put it on the controllers.");
    }

    /// <summary>Applies one of the three choices to the open scene.</summary>
    private void ChooseSegmentRole(string segmentId, SegmentChoice choice)
    {
        if (_applyingScene)
        {
            return;
        }

        // Same silent conversion a hand edit makes: changing a row that came from the WLED app
        // turns it into a scene rather than refusing.
        if (SelectedScene is { Scene: null, Preset: { } fromWled })
        {
            Adopt(fromWled);
        }

        if (SelectedScene is not { Scene: { } scene })
        {
            return;
        }

        switch (choice.Kind)
        {
            case SegmentChoiceKind.NotIncluded:
                scene.Exclude(segmentId, Project.Segments.Select(segment => segment.Id));
                break;

            case SegmentChoiceKind.Off:
                scene.TurnOff(segmentId);
                break;

            case SegmentChoiceKind.Unnamed:
                // Already what it is. Picking it is picking the thing that is showing.
                return;

            default:
                if (choice.LookId is not { } lookId)
                {
                    return;
                }

                scene.Wear(segmentId, lookId);
                break;
        }

        SceneEdited = true;
        _editedScenes.Add(scene.Id);

        OnSelectedSceneChanged(SelectedScene);
        AfterProjectChanged($"'{scene.Name}' changed. Save to put it on the controllers.");
    }

    /// <summary>
    /// Starts a group for one controller, wired so that moving its slider is an ordinary edit.
    /// </summary>
    private ControllerSegments GroupFor(
        string key, byte? sceneBrightness, bool settable = true, string brightnessReaches = "")
    {
        DeviceViewModel? device = DeviceFor(key);

        return new ControllerSegments(
            key,
            Project.FindController(key)?.Name ?? device?.DisplayName ?? key,
            sceneBrightness,
            device?.Brightness is { } live ? (byte)live : null,
            SetControllerBrightness,
            settable,
            brightnessReaches);
    }

    /// <summary>
    /// The segments on one controller that a scene lights around but does not include, as a warning
    /// to put beside that controller's brightness — or empty when there are none.
    /// </summary>
    /// <remarks>
    /// Only when the scene does both on the same controller. All of them included and there is
    /// nothing being reached that should not be; none of them and no brightness is sent at all.
    /// </remarks>
    private string BrightnessReaches(Scene scene, string controllerKey)
    {
        string[] left = [.. Project.SegmentsOn(controllerKey)
            .Where(segment => scene.RoleOf(segment.Id) is Scene.SegmentRole.NotIncluded)
            .Select(segment => segment.Name)];

        bool anyIncluded = Project.SegmentsOn(controllerKey)
            .Any(segment => scene.RoleOf(segment.Id) is not Scene.SegmentRole.NotIncluded);

        return left.Length > 0 && anyIncluded
            ? $"One brightness for the whole controller, so this reaches {NameList(left)} too — " +
              "which this scene otherwise leaves alone."
            : string.Empty;
    }

    /// <summary>A list of names to read aloud: "a", "a and b", "a, b and c".</summary>
    internal static string NameList(string[] names) => names.Length switch
    {
        0 => string.Empty,
        1 => names[0],
        2 => $"{names[0]} and {names[1]}",
        _ => $"{string.Join(", ", names[..^1])} and {names[^1]}",
    };

    /// <summary>
    /// Takes a controller's brightness slider through the same path as every other hand edit, so
    /// that it lands on the scene when one is open and on the house when one is not.
    /// </summary>
    private void SetControllerBrightness(string key, byte brightness)
    {
        if (_suppressPush)
        {
            return;
        }

        Send(DeviceFor(key), new WledState { Brightness = brightness });
    }

    /// <summary>
    /// The saved scene the house is showing, if it is showing one.
    /// <para>
    /// Derived from the house rather than remembered, which is what makes the main screen a scene
    /// editor rather than a panel of controls that happens to have scenes on it. There is always a
    /// scene being worked on - it is whatever the house is doing - and this says whether it is one
    /// that has been written down. Nothing has to be marked dirty, because "changed" is just
    /// "no longer matching anything saved".
    /// </para>
    /// </summary>
    [ObservableProperty] private Scene? _sceneOnTheHouse;

    /// <summary>
    /// Whether anything has been changed through the app since it opened.
    /// <para>
    /// Only used to explain the prompt on the way out. The house can fail to match a saved scene
    /// without anyone here having touched it - somebody used the WLED app, or a timer fired - and
    /// being asked to name a scene you did not make is baffling unless it says why.
    /// </para>
    /// </summary>
    private bool _touchedTheHouse;

    /// <summary>
    /// Whether there is anything to write down: only ever true while looking at the house, since a
    /// saved scene is by definition saved.
    /// </summary>
    public bool SceneUnsaved => LookingAtTheHouse && SceneOnTheHouse is null;

    /// <summary>True when no scene is open, so the panel is only describing the house.</summary>
    private bool LookingAtTheHouse => SelectedScene is null;

    /// <summary>
    /// What is being looked at - always the same as the picker, which is the whole point of it.
    /// <para>
    /// These used to be two ideas of "current" and they contradicted each other on screen: the
    /// heading said the house while the picker said Twinkle both.
    /// </para>
    /// </summary>
    public string SceneTitle => SelectedScene?.Name ?? "No scene";

    /// <summary>Whether the open scene is on the house, or what to do when none is open.</summary>
    public string SceneState => !LookingAtTheHouse
        // The same one fact the banner reads, rather than a second opinion about it. Comparing the
        // open row against what the house is showing looked equivalent and is not: a row can be a
        // preset from the WLED app, which has no scene behind it to compare, so applying one left
        // this saying "a preview" over a house that was showing exactly that.
        ? AppOnly || HouseHasMovedOn
            ? "Not on the house. Press Show on the house to put it there."
            : "On the house now."
        // What the house is doing is said on the line above the picker, not here: this line is
        // about the scene, and with no scene open there is only the way to get one.
        : "Pick a scene to edit, or make a new one. Below is what the house is showing now.";

    partial void OnSceneEditedChanged(bool value) => OnPropertyChanged(nameof(PreviewNotice));

    partial void OnSceneOnTheHouseChanged(Scene? value)
    {
        OnPropertyChanged(nameof(SceneUnsaved));
        OnPropertyChanged(nameof(SceneTitle));
        OnPropertyChanged(nameof(SceneState));
        OnPropertyChanged(nameof(ShowOnTheHouseLabel));
    }

    /// <summary>
    /// Works out which saved scene, if any, the house is showing.
    /// <para>
    /// Compared through the same two pieces that make a scene in the first place - the resolver,
    /// which says what a scene means for a controller, and <c>Appearance.Matches</c>, which decides
    /// what counts as the same appearance. So "the house is showing this scene" means exactly
    /// "saving now would write this scene again", which is the only definition that cannot
    /// contradict the Name it button standing next to it.
    /// </para>
    /// </summary>
    internal void ReadSceneFromHouse()
    {
        // Worked out from the house, never from the preview - see HouseStates.
        //
        // The open scene first when it is the one showing. Two scenes can describe the same house -
        // an off house matches every scene that is off - and the one somebody is looking at is the
        // answer they mean, rather than whichever happens to come first in the project.
        Scene? showing = SelectedScene?.Scene is { } open && HouseIsShowing(open)
            ? open
            : Project.Scenes.FirstOrDefault(HouseIsShowing);

        if (!ReferenceEquals(showing, SceneOnTheHouse))
        {
            SceneOnTheHouse = showing;
        }
        else
        {
            // The line underneath depends on more than the scene, so it is refreshed either way.
            OnPropertyChanged(nameof(SceneState));
            OnPropertyChanged(nameof(ShowOnTheHouseLabel));
        }

        // After the scene, which it names.
        DescribeHouseStatus();
        DescribeTheHouse();
    }

    /// <summary>
    /// What the house is doing, in one line of its own above the scene being edited.
    /// </summary>
    /// <remarks>
    /// The house and the scene being edited are two different things, and this panel used to mix
    /// them: the house was a row in the scene list, its timetable sat between the picker and the
    /// scene's segments, and both read as part of the scene. So the house is said here, once, and
    /// everything under the picker is the scene.
    /// <para>
    /// The next timer is part of it because it is the other half of "what is the house doing": a
    /// house off since half past eleven is not broken if Christmas comes on at sunset.
    /// </para>
    /// </remarks>
    [ObservableProperty] private string _houseStatus = string.Empty;

    /// <summary>Works out the house's line from what it is showing and the timetable.</summary>
    private void DescribeHouseStatus()
    {
        IReadOnlyDictionary<string, WledState> live = HouseStates;

        if (live.Count == 0 || Project.ActiveControllerKeys().Count == 0)
        {
            HouseStatus = string.Empty;
            return;
        }

        DateTime now = DateTime.Now;
        string doing;

        if (HouseIsDark())
        {
            doing = LastTimer(now) is { What.SwitchOn: false } off
                ? $"off since {Since(off.At, now)}"
                : "off";
        }
        else if (SceneOnTheHouse is { } showing)
        {
            doing = $"showing {showing.Name}{StepBeingShown(showing)}";
        }
        else
        {
            doing = "showing something that is not a saved scene";
        }

        string said = $"The house is {doing}.";

        if (NextTimer(now) is { } next)
        {
            string? coming = next.What.Preset switch
            {
                { Switch: true } => "the lights come on",
                { Switch: false } => "the lights go off",
                { Switch: null, Name: { } name } => $"{name} comes on",
                _ => null,
            };

            if (coming is not null)
            {
                said += $" Next, {coming} {Spoken(next.What, next.At, now)}.";
            }
        }

        HouseStatus = said;
    }

    /// <summary>True when every controller is known and none of them is lighting anything.</summary>
    private bool HouseIsDark()
    {
        IReadOnlyDictionary<string, WledState> live = HouseStates;
        IReadOnlyList<string> keys = Project.ActiveControllerKeys();

        if (live.Count == 0 || keys.Count == 0)
        {
            return false;
        }

        foreach (string key in keys)
        {
            // A controller that has not answered may be lit, so the house is not known to be dark.
            if (!live.TryGetValue(key, out WledState? now))
            {
                return false;
            }

            bool dark =
                now.On == false ||
                now.Brightness == 0 ||
                (now.Segments is { Count: > 0 } segments && segments.All(s => s.On == false));

            if (!dark)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The timetable as moments: each line that fires something, with the line itself.</summary>
    private List<(ScheduledChange When, ScheduleRow What)> TimetableLines() =>
        [.. Schedule.Where(row => row.Preset is not null).Select(row => (row.ToChange(0), row))];

    /// <summary>
    /// Sunrise or sunset on a day, local to this machine, or null when the house has no location.
    /// </summary>
    /// <remarks>
    /// Local to the PC rather than to the controllers' zone. The app is used at the house, and a
    /// clock timer is read against the PC's clock as well, so the two at least agree with each other.
    /// </remarks>
    private TimeOnly? SunOn(DateOnly day, SunTrigger which) =>
        _houseClock.Where is { } where
            ? TimetableClock.SunLocal(day, where, which, TimeZoneInfo.Local)
            : null;

    /// <summary>The last timer to have fired before <paramref name="now"/>, by the timetable.</summary>
    private (ScheduleRow What, DateTime At)? LastTimer(DateTime now) =>
        TimetableClock.Last(TimetableLines(), now, SunOn);

    /// <summary>The next timer to fire after <paramref name="now"/>.</summary>
    private (ScheduleRow What, DateTime At)? NextTimer(DateTime now) =>
        TimetableClock.Next(TimetableLines(), now, SunOn);

    /// <summary>A moment in the past, short enough for the picker: "11:30 pm", "11:30 pm yesterday".</summary>
    private static string Since(DateTime at, DateTime now)
    {
        string time = ClockTime(at);
        int days = DateOnly.FromDateTime(now).DayNumber - DateOnly.FromDateTime(at).DayNumber;

        return days switch
        {
            0 => time,
            1 => $"{time} yesterday",
            < 7 => at.ToString("dddd", CultureInfo.CurrentCulture),
            _ => at.ToString("M", CultureInfo.CurrentCulture),
        };
    }

    /// <summary>
    /// When a line fired or fires, as a sentence would put it: "today at 4:38 pm, at sunset".
    /// </summary>
    private static string Spoken(ScheduleRow line, DateTime at, DateTime now)
    {
        int days = DateOnly.FromDateTime(at).DayNumber - DateOnly.FromDateTime(now).DayNumber;

        string day = days switch
        {
            0 => "today",
            -1 => "yesterday",
            1 => "tomorrow",
            > 1 and < 7 => $"on {at.ToString("dddd", CultureInfo.CurrentCulture)}",
            > -7 and < -1 => $"on {at.ToString("dddd", CultureInfo.CurrentCulture)}",
            _ => $"on {at.ToString("M", CultureInfo.CurrentCulture)}",
        };

        string sun = line.IsClock ? string.Empty : $", {line.Trigger?.Name?.ToLowerInvariant() ?? "at sunset"}";

        return $"{day} at {ClockTime(at)}{sun}";
    }

    private static string ClockTime(DateTime at) =>
        at.ToString("h:mm tt", CultureInfo.CurrentCulture).ToLowerInvariant();

    /// <summary>
    /// Opens the scene the last timer put on the house, when the house is still showing it.
    /// <para>
    /// At startup only. The picker otherwise opens on "the house as it is now" even when the house
    /// is plainly showing Christmas because the sunset timer put it there - which is true and tells
    /// nobody anything. Opened quietly: nothing is sent, because the house already shows it.
    /// </para>
    /// </summary>
    private void OpenWhatTheTimerPutOn()
    {
        if (!LookingAtTheHouse)
        {
            // Somebody has already opened something; that is theirs to leave.
            return;
        }

        if (LastTimer(DateTime.Now) is not { What.Preset: { Switch: null, Name: { } name } })
        {
            return;
        }

        if (Project.Scenes.FirstOrDefault(scene => NamesScene(name, scene)) is not { } scene ||
            !HouseIsShowing(scene) ||
            Scenes.FirstOrDefault(row => ReferenceEquals(row.Scene, scene)) is not { } row)
        {
            return;
        }

        _openingWhatIsShowing = true;
        try
        {
            SelectedScene = row;
        }
        finally
        {
            _openingWhatIsShowing = false;
        }

        if (!ReferenceEquals(SceneOnTheHouse, scene))
        {
            SceneOnTheHouse = scene;
        }
    }

    /// <summary>
    /// Works out what the house is showing once the controllers, the project and the timetable have
    /// all been read, and opens the picker on it when a timer put it there.
    /// </summary>
    /// <remarks>Internal so a test can run the end of startup without a scan.</remarks>
    internal void ReadTheHouseAtStartup()
    {
        ReadSceneFromHouse();

        // After the timetable has been read, so the picker can open on what the timer put there.
        OpenWhatTheTimerPutOn();
    }

    /// <summary>
    /// True while the picker is being moved to a scene the house is already showing, so opening it
    /// neither previews it nor sends it.
    /// </summary>
    private bool _openingWhatIsShowing;

    /// <summary>
    /// Turns a preset into a scene in place, keeping the slot it already holds on the controllers.
    /// </summary>
    /// <remarks>
    /// Whatever the layout cannot account for goes into the notes beside it rather than into a
    /// dialog. There is only one case worth saying anything about - a preset lighting LED ranges no
    /// segment covers - and it is worth saying then, not every time.
    /// </remarks>
    private void Adopt(HousePreset preset)
    {
        AdoptionReport report = PresetAdoption.Plan(Project, preset);

        report.Scene.Name = Project.UniqueSceneName(preset.Name);

        // Already on the controllers under this name, in slots the timers may point at, so saving
        // has to land in those slots rather than adding a second copy beside it.
        if (string.Equals(report.Scene.Name, preset.Name, StringComparison.Ordinal))
        {
            report.Scene.PublishedAs = preset.Name;
        }

        Project.Scenes.Add(report.Scene);

        RebuildScenes();
        SelectedScene = Scenes.FirstOrDefault(row => ReferenceEquals(row.Scene, report.Scene));

        // After the reselect, which clears them.
        foreach (AdoptionNote note in report.Notes)
        {
            SceneNotes.Add(Spell(note));
        }
    }

    /// <param name="notOnTheHouse">
    /// Whether the open scene is only on the photo so far. The photo draws it either way; this is
    /// what decides whether an edit to it has anywhere to go.
    /// </param>
    private void ShowPreview(bool notOnTheHouse)
    {
        Previewing = notOnTheHouse;

        RebuildSceneStates();
        RefreshAppOnly();

        // The per-segment controls read whatever the photo is reading, so they move with it.
        RefreshSegmentPickers(SelectedSegment);
    }

    /// <summary>
    /// The open row's answers, or an empty one when no row is open.
    /// </summary>
    /// <remarks>
    /// Asked here rather than as <c>SelectedScene.IsOwn</c> in the template. There is a moment
    /// during startup, and another during a reload, when nothing is selected - the list is rebuilt
    /// from a project that has just been replaced - and a binding that walks through a null logs an
    /// error every time the panel is laid out. A fallback value silences the control and not the
    /// log; answering the question here means there is no null to walk through.
    /// </remarks>
    public bool SceneIsSaved => SelectedScene is not null;

    /// <inheritdoc cref="SceneIsSaved"/>
    public bool SceneIsOwn => SelectedScene?.IsOwn ?? false;

    /// <inheritdoc cref="SceneIsSaved"/>
    public string SceneOrigin => SelectedScene?.Origin ?? string.Empty;

    /// <summary>
    /// What the button that puts the scene on the house says: what it does while the scene is not
    /// there, and that it is there once it is. The longer sentence is its tooltip.
    /// </summary>
    public string ShowOnTheHouseLabel =>
        AppOnly || HouseHasMovedOn ? "Show on the house" : "On the house \u2713";

    /// <summary>
    /// The open scene was put on the house and is not there any more: a timer has switched the lights
    /// off since, or put another scene on.
    /// </summary>
    private bool HouseHasMovedOn =>
        _openScene is { } open && !ReferenceEquals(SceneOnTheHouse, open) &&
        (SceneOnTheHouse is not null || HouseIsDark());

    /// <summary>What the New scene menu calls a copy of the open scene.</summary>
    public string CopySceneLabel => SelectedScene?.Scene is { } scene ? $"Copy of {scene.Name}…" : string.Empty;

    /// <summary>What the strip over the photo says while a scene is open.</summary>
    public string PreviewNotice => SceneEdited
        ? $"{SceneTitle}, changed — not on the house."
        : $"Showing {SceneTitle} — the house itself is still showing something else.";

    private void RefreshSceneHeading()
    {
        OnPropertyChanged(nameof(PreviewNotice));
        OnPropertyChanged(nameof(SceneIsSaved));
        OnPropertyChanged(nameof(SceneIsOwn));
        OnPropertyChanged(nameof(SceneOrigin));
        OnPropertyChanged(nameof(CopySceneLabel));
        OnPropertyChanged(nameof(ShowOnTheHouseLabel));
        OnPropertyChanged(nameof(SceneTitle));
        OnPropertyChanged(nameof(SceneState));
        OnPropertyChanged(nameof(SceneUnsaved));
    }

    private bool HouseIsShowing(Scene scene)
    {
        IReadOnlyDictionary<string, WledState> live = HouseStates;

        if (live.Count == 0)
        {
            return false;
        }

        foreach (string key in Project.ActiveControllerKeys())
        {
            if (!live.TryGetValue(key, out WledState? now))
            {
                return false;
            }

            // A playlist is on when it is the one being played, whichever of its scenes is up. And a
            // scene that is only up because a playlist has got to it is not what was put there.
            Scene? playing = PlayingOn(key, now);

            if (PlaylistPlan.For(Project, scene, key) is not null)
            {
                if (Project.Covers(scene, key) && (now.On == false || !ReferenceEquals(playing, scene)))
                {
                    return false;
                }

                continue;
            }

            if (playing is not null)
            {
                return false;
            }

            WledState wanted = SceneResolver.ResolveFor(Project, scene, key);

            // A house that is off is not showing a scene that is on, whatever its segments say.
            if ((wanted.On ?? true) != (now.On ?? true))
            {
                return false;
            }

            foreach (Segment segment in Project.SegmentsOn(key))
            {
                // A scene that leaves unlisted segments alone says nothing about them, so they
                // cannot disagree with it.
                if (!scene.UnlistedSegmentsOff && !scene.Segments.ContainsKey(segment.Id))
                {
                    continue;
                }

                int id = Project.WledSegmentIdFor(segment);

                if (wanted.Segments?.FirstOrDefault(x => x.Id == id) is { Layers: not null } several)
                {
                    if (!SceneResolver.IsShowing(Project, key, several, now.Segments ?? []))
                    {
                        return false;
                    }

                    continue;
                }

                if (wanted.Segments?.FirstOrDefault(x => x.Id == id) is not { } a ||
                    now.Segments?.FirstOrDefault(x => x.Id == id) is not { } b ||
                    !SceneResolver.Describe(a).Matches(SceneResolver.Describe(b)))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Fills the cards from what the house is doing now, which is the scene being edited when no
    /// saved one has been opened.
    /// </summary>
    private void DescribeTheHouse()
    {
        if (SelectedScene is not null)
        {
            // A saved scene describes itself, and is doing so already.
            return;
        }

        SceneDetails.Clear();
        SceneNotes.Clear();

        IReadOnlyDictionary<string, WledState> live = HouseStates;

        foreach (string key in Project.ActiveControllerKeys())
        {
            if (!live.TryGetValue(key, out WledState? state))
            {
                continue;
            }

            DeviceViewModel? device = DeviceFor(key);
            // Read-only: with no scene open there is nothing to change. Editing always means
            // editing a scene, and the brightness here is the house's, not a scene's.
            ControllerSegments group = GroupFor(key, state.Brightness, settable: false);

            foreach (Segment segment in Project.SegmentsOn(key))
            {
                int id = Project.WledSegmentIdFor(segment);

                // Every segment the layout names, whether or not the controller is currently cut
                // for it. Listing only the ones it reports made the house look smaller than it is:
                // recalling a WLED preset saved with different bounds shrinks the segment table,
                // and two thirds of South quietly vanished from the panel.
                PresetDetail detail = state.Segments?.FirstOrDefault(x => x.Id == id) is { } wled
                    ? Describe(
                        segment,
                        SceneResolver.WithLayers(Project, segment, wled, state.Segments!),
                        device, state.On != false, state.Brightness,
                        PalettesOn(key))
                    : NotCut(segment);

                // No pencil: the house is not a scene, so there is nothing here to change. Making
                // a scene from it is the way in.
                group.Segments.Add(new SceneSegmentRow(
                    segment.Id,
                    detail,
                    choices: null,
                    chosen: null,
                    onChosen: null,
                    onEdit: null));
            }

            if (group.Segments.Count > 0)
            {
                SceneDetails.Add(group);
            }
        }
    }

    /// <summary>
    /// What the layout cannot account for in the chosen preset. Empty for a scene, which has no
    /// LED numbers in it to disagree with anything.
    /// </summary>
    public ObservableCollection<string> SceneNotes { get; } = [];

    /// <summary>
    /// Saves what the house is doing right now under a name somebody types.
    /// <para>
    /// The way scenes get made. Get the house looking right by hand, then write it down - which is
    /// how anyone actually arrives at a scene, rather than by describing one from cold.
    /// </para>
    /// </summary>
    /// <remarks>
    /// Always offered, where it used to appear only when the house was showing something not
    /// already written down. That is the moment it is most wanted and it is not the only one:
    /// somebody who opens the app meaning to build a Christmas scene had nothing on screen to start
    /// from, and somebody looking at a saved scene had no way to make a second one like it without
    /// first changing something. The line above this button already says whether there is unsaved
    /// work, so the button does not have to; two buttons a centimetre apart that both make a scene
    /// would be two chances to wonder which.
    /// <para>
    /// Asks for the name up front rather than making "New scene" and saying to rename it, which was
    /// two steps and left a scene called "New scene" behind whenever anybody stopped after the
    /// first one.
    /// </para>
    /// </remarks>
    [RelayCommand]
    private async Task NewSceneAsync()
    {
        if (Ask is not { } ask)
        {
            return;
        }

        if (HouseStates.Count == 0)
        {
            Status = "No connected controller to read the house from.";
            return;
        }

        ConfirmResult answer = await ask(new ConfirmRequest(
            Title: "New scene",
            Message: "Writes down what each stretch is showing right now, under a name you can put " +
                     "back any time. Change the house first if it is not what you want kept.",
            AcceptText: "Create",
            CancelText: "Cancel",
            InputLabel: "Scene name",
            InputDefault: Project.UniqueSceneName("New scene")));

        if (!answer.Accepted || answer.Input is not { Length: > 0 } name)
        {
            return;
        }

        CaptureSceneNamed(name);
    }

    /// <summary>A new scene that starts as a copy of the one open, under a name asked for.</summary>
    [RelayCommand]
    private async Task NewSceneCopyAsync()
    {
        if (SelectedScene is not { Scene: { } original } || Ask is not { } ask)
        {
            return;
        }

        ConfirmResult answer = await ask(new ConfirmRequest(
            Title: "New scene",
            Message: $"Starts as a copy of '{original.Name}'. Changing the copy leaves '{original.Name}' as it is.",
            AcceptText: "Create",
            CancelText: "Cancel",
            InputLabel: "Scene name",
            InputDefault: Project.UniqueSceneName($"{original.Name} 2")));

        if (!answer.Accepted || answer.Input is not { Length: > 0 } name)
        {
            return;
        }

        // What the scene says, not where it has been saved: CopyFrom keeps the copy's own identity,
        // so it has no slot on any controller until it is saved itself.
        var copy = new Scene { Name = Project.UniqueSceneName(name) };
        copy.CopyFrom(original);

        AddNewScene(copy, $"'{copy.Name}' is a copy of '{original.Name}'. Save to put it on the controllers.");
    }

    /// <summary>A new scene with every segment off, to be built up from nothing.</summary>
    [RelayCommand]
    private async Task NewSceneDarkAsync()
    {
        if (Ask is not { } ask)
        {
            return;
        }

        ConfirmResult answer = await ask(new ConfirmRequest(
            Title: "New scene",
            Message: "Starts with every stretch off. Use the pencil on each stretch to give it something to show.",
            AcceptText: "Create",
            CancelText: "Cancel",
            InputLabel: "Scene name",
            InputDefault: Project.UniqueSceneName("New scene")));

        if (!answer.Accepted || answer.Input is not { Length: > 0 } name)
        {
            return;
        }

        // A scene that mentions nothing and switches off what it does not mention: every segment
        // off, and nothing about any of them left to the house.
        var scene = new Scene { Name = Project.UniqueSceneName(name), UnlistedSegmentsOff = true };

        AddNewScene(scene, $"'{scene.Name}' has every stretch off. Save to put it on the controllers.");
    }

    /// <summary>Puts a new scene in the project and opens it.</summary>
    private void AddNewScene(Scene scene, string said)
    {
        Project.Scenes.Add(scene);

        RebuildScenes();
        SelectedScene = Scenes.FirstOrDefault(row => ReferenceEquals(row.Scene, scene));

        AfterProjectChanged(said);
    }

    /// <summary>
    /// Puts the open scene on the house, whole, whatever the continuous checkbox says.
    /// </summary>
    /// <remarks>
    /// With the checkbox ticked the house already follows every change and this has nothing to do
    /// but make sure. With it unticked this is the only way the scene reaches the house: opening a
    /// scene only shows it on the photo, and changes to it wait here.
    /// <para>
    /// The whole scene rather than the held changes alone, because what is wanted on the house is
    /// the scene - and the house may have been changed since by a timer or the WLED app.
    /// </para>
    /// </remarks>
    [RelayCommand]
    private async Task ShowOnTheHouseAsync()
    {
        if (SelectedScene is not { } row)
        {
            return;
        }

        // Held through ApplyScene when the checkbox is off, and sent with everything else held.
        ApplyScene();
        await SendPendingAsync();

        if (row.Scene is { } scene)
        {
            SceneOnTheHouse = scene;
        }

        _touchedTheHouse = true;
        ShowPreview(false);
        RefreshSceneHeading();
        DescribeHouseStatus();

        Status = row.Scene is { } shown && PlaylistIsWaiting(shown)
            ? PlaylistNeedsSaving(shown)
            : $"'{row.Name}' is on the house.";
    }

    /// <summary>What the segment editor is called: the segment, and the scene it is being changed in.</summary>
    public string SegmentEditorTitle => SelectedSegment is not { } segment
        ? "The whole house"
        : SelectedScene is { Name: { } scene }
            ? $"{segment.Name} in {scene}"
            : segment.Name;

    /// <summary>Writes the house down as a scene, under <paramref name="name"/> if one is given.</summary>
    private void CaptureSceneNamed(string? name)
    {
        // What the house is doing, or about to: with Sync off those differ from the hardware, and
        // what is held is still what is being decided about. Not the photo, which may be previewing
        // a saved scene - capturing that would only write a second copy of it.
        IReadOnlyDictionary<string, WledState> states = HouseStates;

        if (states.Count == 0)
        {
            Status = "No connected controller to read the house from.";
            return;
        }

        Scene scene = SceneResolver.Capture(
            Project,
            states,
            Project.UniqueSceneName(name is { Length: > 0 } chosen ? chosen : "New scene"));

        // A run already showing a named look is written down as wearing it, rather than as another
        // copy of the same description. Without this, editing the look afterwards would reach every
        // scene except the ones captured from it.
        int bound = Project.BindLooks(scene);

        Project.Scenes.Add(scene);

        RebuildScenes();
        SelectedScene = Scenes.FirstOrDefault(row => ReferenceEquals(row.Scene, scene));

        AfterProjectChanged(
            $"'{scene.Name}' is what the house looks like now. Save to put it on the controllers." +
            (bound > 0 ? $" {Stretches(bound)} {(bound == 1 ? "is" : "are")} wearing a look you have named." : string.Empty));
    }

    /// <summary>Puts the chosen scene on the house.</summary>
    [RelayCommand]
    private void ApplyScene()
    {
        if (SelectedScene is not { } row)
        {
            return;
        }

        if (row.Scene is not { } scene)
        {
            // Through the preset machinery rather than straight to the lights, so that Sync means
            // the same thing here as everywhere else on this panel.
            SelectedPreset = row.Preset;

            // And then the same tidying a scene gets. Without it the banner stayed up after the
            // preset had gone to the house, still offering to put it there.
            if (LiveSync)
            {
                _touchedTheHouse = true;
                ShowPreview(false);
                RefreshSceneHeading();
            }

            return;
        }

        // Resolved from the layout now, rather than recalled from whenever it was written down, so
        // a run whose length was corrected since is covered to its real end.
        _applyingScene = true;
        bool waiting = false;
        try
        {
            foreach ((string key, WledState state) in SceneResolver.Resolve(Project, scene))
            {
                WledState patch = StartingOrStopping(scene, key, state, out bool unsaved);
                waiting |= unsaved;
                Send(DeviceFor(key), patch);
            }
        }
        finally
        {
            _applyingScene = false;
        }

        if (LiveSync)
        {
            // The house is showing it now, so there is nothing left to preview and nothing left to
            // warn about. Said here rather than waited for: the controllers will confirm it on their
            // next report, and a banner that lingers until they do reads as the button not working.
            SceneOnTheHouse = scene;
            _touchedTheHouse = true;

            ShowPreview(false);
            RefreshSceneHeading();

            Status = waiting ? PlaylistNeedsSaving(scene) : $"Applied '{scene.Name}'.";
            return;
        }

        Status = $"'{scene.Name}' is on the photo. The lights have not changed — " +
                 "press Send when you want it.";
    }

    // ---- Looks ----------------------------------------------------------------------------------

    /// <summary>Named appearances, each defined once and worn wherever you like.</summary>
    public ObservableCollection<LookRow> Looks { get; } = [];

    /// <summary>What a run currently looks like on the photo, which is what a look is made from.</summary>
    private Appearance? AppearanceOf(Segment segment)
    {
        if (SelectedScene?.Scene is { } scene &&
            scene.Segments.TryGetValue(segment.Id, out SceneEntry? entry) &&
            Project.Wearing(entry) is { Split.Count: > 0 } or { Pattern.Count: > 0 })
        {
            return Project.Wearing(scene.Segments[segment.Id]);
        }

        if (segment.ControllerKey is not { } key ||
            !DisplayStates.TryGetValue(key, out WledState? state))
        {
            return null;
        }

        int id = Project.WledSegmentIdFor(segment);

        return state.Segments?.FirstOrDefault(s => s.Id == id) is { } wled
            ? SceneResolver.Describe(wled)
            : null;
    }

    private void RebuildLooks()
    {
        Looks.Clear();

        foreach (Look look in Project.Looks)
        {
            Looks.Add(new LookRow(Project, look));
        }

        RefreshLook();
    }

    /// <summary>
    /// Turns a preset somebody made in the WLED app into a scene.
    /// <para>
    /// A deliberate act rather than something that happens on first edit, because it cannot always
    /// be exact — a preset made against a layout that has since changed lights ranges the runs no
    /// longer agree with. What it would cost is put to the user before anything changes.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task AdoptPresetAsync()
    {
        if (SelectedScene is not { Scene: null, Preset: { } preset } || Ask is not { } ask)
        {
            return;
        }

        AdoptionReport report = PresetAdoption.Plan(Project, preset);

        string message = report.IsClean
            ? "Everything it does matches a stretch, so nothing is lost. From then on it follows the " +
              "layout: correct a stretch's length and the scene covers the new length by itself, " +
              "instead of leaving the LEDs you found later dark."
            : "Most of it carries across. These are the parts the layout cannot account for:\n\n" +
              string.Join("\n\n", report.Notes.Select(Spell));

        ConfirmResult answer = await ask(new ConfirmRequest(
            Title: $"Adopt '{preset.Name}' as a scene?",
            Message: message,
            AcceptText: "Adopt it",
            CancelText: "Leave it alone"));

        if (!answer.Accepted)
        {
            return;
        }

        report.Scene.Name = Project.UniqueSceneName(preset.Name);

        // It is already on the controllers under this name, in slots the timers may point at, so
        // saving has to land in those slots rather than adding a second copy beside it.
        if (string.Equals(report.Scene.Name, preset.Name, StringComparison.Ordinal))
        {
            report.Scene.PublishedAs = preset.Name;
        }

        Project.Scenes.Add(report.Scene);

        RebuildScenes();
        SelectedScene = Scenes.FirstOrDefault(row => ReferenceEquals(row.Scene, report.Scene));

        AfterProjectChanged(
            $"'{report.Scene.Name}' is a scene now. Save to write it back the way the layout " +
            "describes it.");
    }

    /// <summary>An adoption note with the controller named the way the rest of the app names it.</summary>
    private string Spell(AdoptionNote note) =>
        DeviceFor(note.ControllerKey) is { } device
            ? $"• {device.DisplayName}: {note.Message}"
            : $"• {note.Message}";

    /// <summary>
    /// What the picked scene said before it was edited by hand, so that saving the result under a
    /// new name can leave the original exactly as it was.
    /// </summary>
    private Scene? _sceneBeforeEdit;

    /// <summary>True while a scene is being put on the house, so applying it is not read as editing it.</summary>
    private bool _applyingScene;

    /// <summary>True once the picked scene has been changed by hand.</summary>
    [ObservableProperty] private bool _sceneEdited;

    /// <summary>
    /// Folds a hand edit into the scene being looked at.
    /// <para>
    /// Picking a scene and then changing a run means changing that scene: there is no third state
    /// where the panel shows a scene that the house and the photo no longer agree with. Starting
    /// somewhere and branching off is what "Save as a new scene" is for, and it puts the original
    /// back.
    /// </para>
    /// </summary>
    private void NoteSceneEdit(string controllerKey, WledState patch)
    {
        if (_applyingScene)
        {
            return;
        }

        // Presets made in the WLED app used to be read-only until adopted, behind a button and a
        // paragraph explaining why. Adopting is not destructive - it re-describes the same preset in
        // terms of the named segments and keeps the slot it already occupies on the controllers - so
        // the gate was ceremony. A row in this list is a thing you can change; changing one that came
        // from WLED converts it, here, without being asked.
        if (SelectedScene is { Scene: null, Preset: { } fromWled })
        {
            Adopt(fromWled);
        }

        if (SelectedScene is not { Scene: { } scene })
        {
            return;
        }

        // What a controller running a playlist shows belongs to the scenes in the playlist.
        if (scene.Playlists.ContainsKey(controllerKey))
        {
            return;
        }

        scene.On = patch.On ?? scene.On;
        if (patch.Brightness is not null)
        {
            // The patch came from one controller, so it says nothing about the others.
            scene.SetBrightnessOn(controllerKey, patch.Brightness);
        }

        foreach (WledSegment touched in patch.Segments ?? [])
        {
            Segment? run = Project.SegmentsOn(controllerKey)
                .FirstOrDefault(r => Project.WledSegmentIdFor(r) == touched.Id);

            if (run is null)
            {
                continue;
            }

            if (ReferenceEquals(run, SelectedSegment) && OpenLook is { } look)
            {
                // Whether it is lit is this scene's business, not the look's.
                WledSegment said = touched.Clone();
                said.On = null;

                if (look.Split is { Count: > 0 })
                {
                    AbsorbIntoSplit(look, run, said);
                }
                else
                {
                    SceneResolver.AbsorbInto(look, said);
                }

                NoteLookEdited(look);
                continue;
            }

            if (!scene.Segments.TryGetValue(run.Id, out SceneEntry? entry))
            {
                entry = new SceneEntry();
                scene.Segments[run.Id] = entry;
            }

            if (Project.Wearing(entry).Split is { Count: > 0 })
            {
                OwnSettings(entry);
                AbsorbIntoSplit(entry, run, touched);
            }
            else
            {
                SceneResolver.Absorb(entry, touched, Project.Wearing(entry));
            }
        }

        SceneEdited = true;

        // By id rather than name, because renaming one is itself an edit and the prompt on the way
        // out should say what the scene is called then, not what it was called when it was touched.
        _editedScenes.Add(scene.Id);

        OnSelectedSceneChanged(SelectedScene);
        AfterProjectChanged($"'{scene.Name}' changed. Save to put it on the controllers.");
    }

    /// <summary>
    /// Keeps the hand edits under a new name and puts the scene they were started from back.
    /// <para>
    /// The way to try something out on a scene you want to keep: start from it, change what you
    /// like, and branch rather than overwrite.
    /// </para>
    /// </summary>
    [RelayCommand]
    private void SaveSceneAsNew()
    {
        if (SelectedScene is not { Scene: { } edited } || _sceneBeforeEdit is not { } original)
        {
            return;
        }

        var branch = new Scene { Name = Project.UniqueSceneName($"{original.Name} 2") };
        branch.CopyFrom(edited);

        // The one it was started from goes back to what it said, including what it has published
        // and where, so nothing about it looks changed to the next save.
        edited.CopyFrom(original);

        Project.Scenes.Add(branch);
        _sceneBeforeEdit = null;

        RebuildScenes();
        SelectedScene = Scenes.FirstOrDefault(row => ReferenceEquals(row.Scene, branch));

        AfterProjectChanged(
            $"Kept as '{branch.Name}'. '{original.Name}' is back to what it was. Give the new one a " +
            "name, then Save.");
    }

    /// <summary>
    /// Removes a scene, unless a timer is pointing at it.
    /// <para>
    /// Taking the published preset out from under a timer would leave it firing nothing at 23:30
    /// with no way to notice, and leaving the preset behind would keep alive a scene the app says
    /// is gone. Refusing is the only answer that cannot surprise anyone in the dark.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task DeleteSceneAsync()
    {
        if (SelectedScene is not { Scene: { } scene } || Ask is not { } ask)
        {
            return;
        }

        if (TimersPointingAt(scene) is { Count: > 0 } timers)
        {
            Status = $"'{scene.Name}' cannot be removed while {string.Join(" and ", timers)} " +
                     "point at it. Change the timer first, under Timers.";
            return;
        }

        if (Project.Playlists.Where(list => list.Uses(scene.Id)).Select(list => $"'{list.Name}'").ToArray()
            is { Length: > 0 } lists)
        {
            Status = $"'{scene.Name}' cannot be removed while the playlist{(lists.Length == 1 ? "" : "s")} " +
                     $"{string.Join(" and ", lists)} {(lists.Length == 1 ? "uses" : "use")} it. " +
                     "Take it out first, under Playlists.";
            return;
        }

        ConfirmResult answer = await ask(new ConfirmRequest(
            Title: $"Remove '{scene.Name}'?",
            Message: scene.PublishedAs is null
                ? "It is only in the project, so nothing on the controllers changes."
                : "It is removed from the controllers too, the next time you save.",
            AcceptText: "Remove",
            CancelText: "Keep it"));

        if (!answer.Accepted)
        {
            return;
        }

        Project.Scenes.Remove(scene);

        if (scene.PublishedAs is { Length: > 0 } published)
        {
            _scenesToUnpublish.Add(published);
        }

        RebuildScenes();
        SelectedScene = null;

        AfterProjectChanged($"Removed '{scene.Name}'. Revert to put it back.");
    }

    /// <summary>Scenes that took a controller's version this save, and the controllers they took it from.</summary>
    private readonly List<string> _driftKept = [];

    /// <summary>Disagreements left unsettled this save, which will be asked about again.</summary>
    private readonly List<string> _driftSkipped = [];

    /// <summary>
    /// Puts a published copy somebody else has changed to the user, before anything is overwritten.
    /// <para>
    /// The scene wins by design, but silently is the wrong way to win: the copy on the controller
    /// is somebody's edit, made in the WLED app or on the phone, and throwing it away without a
    /// word is how you lose work you did not know you had.
    /// </para>
    /// </summary>
    private async Task<DriftChoice> SettleDriftAsync(Scene scene, DriftReport report)
    {
        string where = DeviceFor(report.ControllerKey)?.DisplayName ?? "that controller";

        // Nothing can be asked, so nothing is overwritten. A hook that failed to be wired must not
        // be the reason an edit disappears.
        if (Ask is not { } ask)
        {
            _driftSkipped.Add($"'{report.Name}' on {where}");
            return DriftChoice.Skip;
        }

        // A playlist changed in the WLED app is a list of slots, which need not be scenes here.
        bool canReadBack = !scene.Playlists.ContainsKey(report.ControllerKey);

        // Marshalled onto the UI thread. By the time publishing reaches here it is on a thread-pool
        // thread -- the Core calls it awaits all use ConfigureAwait(false) -- and a window cannot be
        // opened from there. Asking without this threw instead of asking, which is the worst of both
        // outcomes: no question, and no write either.
        ConfirmResult answer = await Dispatcher.UIThread.InvokeAsync(() => ask(new ConfirmRequest(
            Title: $"'{report.Name}' on {where} is not what LedBalloon wrote",
            Message:
                $"Something changed it there \u2014 the WLED app or the phone, most likely. Saving " +
                "would write the scene over it.\n\n" +
                "Use the scene: the controller's version is replaced.\n" +
                (canReadBack
                    ? "Take the controller's version: it is read back into the scene, the way adopting a " +
                      "preset does, and every controller this scene covers gets it at the next save."
                    : "Leave it for now: the controller keeps what it has, and you are asked again next time."),
            AcceptText: "Use the scene",
            CancelText: "Leave it for now",
            AlternateText: canReadBack ? "Take the controller's version" : null)));

        switch (answer.Choice)
        {
            case ConfirmChoice.Accept:
                return DriftChoice.Replace;

            case ConfirmChoice.Alternate:
                await Dispatcher.UIThread.InvokeAsync(() => ReadBack(scene, report));
                _driftKept.Add($"'{report.Name}' from {where}");
                return DriftChoice.KeepController;

            default:
                _driftSkipped.Add($"'{report.Name}' on {where}");
                return DriftChoice.Skip;
        }
    }

    /// <summary>
    /// Reads a controller's own version of a preset back into the scene, for the runs on that
    /// controller only.
    /// <para>
    /// The same translation adopting uses, because it is the same problem: LED ranges coming back
    /// as runs. Only that controller's runs are touched, since its copy says nothing about the rest
    /// of the house.
    /// </para>
    /// </summary>
    private void ReadBack(Scene scene, DriftReport report)
    {
        AdoptionReport plan = PresetAdoption.Plan(
            Project,
            new HousePreset(report.Name, [new PresetPlacement(report.ControllerKey, 0, report.OnController)]));

        foreach (Segment run in Project.SegmentsOn(report.ControllerKey))
        {
            if (plan.Scene.Segments.TryGetValue(run.Id, out SceneEntry? entry))
            {
                scene.Segments[run.Id] = entry;
            }
            else
            {
                scene.Segments.Remove(run.Id);
            }
        }
    }

    /// <summary>True when a scene has anything to say about the runs on one controller.</summary>
    private bool Mentions(Scene scene, string controllerKey) => Project.Covers(scene, controllerKey);

    /// <summary>
    /// Scenes whose published copies are to be deleted on the next save. Held rather than acted on
    /// at once, because nothing else this app changes reaches the house before a save either.
    /// </summary>
    private readonly List<string> _scenesToUnpublish = [];

    /// <summary>
    /// What the timetable is going to do to the scene being edited.
    /// <para>
    /// Worth saying here because this screen is the one place somebody decides what the house looks
    /// like, and it is the one place the house's own timetable is invisible. A scene can be chosen,
    /// adjusted and admired at four in the afternoon while a timer waits to replace it at half
    /// past five - and the first anybody knows is that the house "changed by itself".
    /// </para>
    /// <para>
    /// Two different facts, so two different sentences. A timer that fires this scene is the scene
    /// working as intended and is worth knowing. A timer that fires something else is the scene
    /// being taken off the house, which is worth knowing rather more.
    /// </para>
    /// </summary>
    public string SceneTimerNote
    {
        get
        {
            if (SelectedScene is not { Scene: { } scene } || Schedule.Count == 0)
            {
                return string.Empty;
            }

            // Said in the same words as the other sentence. TimersPointingAt phrases these for a
            // confirmation box - "the 17:00 timer" - which reads as a thing rather than as a time,
            // and this is prose about when something happens.
            List<string> shows =
            [
                .. Schedule
                    .Where(row => row.Enabled && FiresScene(row, scene))
                    .Select(When)
                    .Distinct(StringComparer.CurrentCultureIgnoreCase),
            ];

            // Everything else that fires, which is what will be on the house instead. Lines that
            // are switched off are not going to do anything, so they are not mentioned.
            List<string> instead =
            [
                .. Schedule
                    .Where(row => row.Enabled && row.Preset is not null)
                    .Where(row => !FiresScene(row, scene))
                    .Select(When)
                    .Distinct(StringComparer.CurrentCultureIgnoreCase),
            ];

            var said = new List<string>();

            if (shows.Count > 0)
            {
                said.Add($"This scene comes up on the house by itself {Spoken(shows)}.");
            }

            if (instead.Count > 0)
            {
                said.Add($"A timer replaces whatever is on the house {Spoken(instead)}.");
            }

            return string.Join(" ", said);
        }
    }

    /// <summary>True when that line fires this scene rather than something else.</summary>
    private static bool FiresScene(ScheduleRow row, Scene scene)
    {
        return row.Preset is { Switch: null, Name: { } name } && NamesScene(name, scene);
    }

    /// <summary>True when a timer's target name is this scene, under its name or its published one.</summary>
    private static bool NamesScene(string name, Scene scene)
    {
        return string.Equals(name.Trim(), scene.Name.Trim(), StringComparison.OrdinalIgnoreCase)
            || (scene.PublishedAs is { Length: > 0 } was
                && string.Equals(name.Trim(), was.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>When a line fires, in the words a clock on a wall would use.</summary>
    private static string When(ScheduleRow row) => row.IsClock
        ? "at " + new TimeOnly(Math.Clamp(row.Hour, 0, 23), Math.Clamp(row.Minute, 0, 59))
            .ToString("h:mm tt", CultureInfo.CurrentCulture).ToLowerInvariant()
        : row.Trigger?.Name?.ToLowerInvariant() ?? "at sunset";

    /// <summary>A handful of times as a list somebody would read aloud.</summary>
    private static string Spoken(IReadOnlyList<string> times) => times.Count switch
    {
        1 => times[0],
        2 => $"{times[0]} and {times[1]}",
        _ => string.Join(", ", times.Take(times.Count - 1)) + $" and {times[^1]}",
    };

    /// <summary>Which timers fire this scene, named the way the Timers panel names them.</summary>
    private List<string> TimersPointingAt(Scene scene)
    {
        string[] names = [scene.Name, .. scene.PublishedAs is { Length: > 0 } was ? new[] { was } : []];

        return
        [
            .. Schedule
                .Where(row => row.Preset is { } preset &&
                              names.Any(n => string.Equals(n.Trim(), preset.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
                .Select(row => row.IsClock
                    ? $"the {row.Hour:00}:{row.Minute:00} timer"
                    : $"the {row.Trigger?.Name?.ToLowerInvariant() ?? "sun"} timer")
                .Distinct(StringComparer.CurrentCultureIgnoreCase),
        ];
    }

    /// <summary>
    /// Rebuilds the list, merging each scene with the controllers' copy of it.
    /// <para>
    /// Merged by name, because a published scene exists twice — once in the project and once on
    /// each box — and they are two renderings of one fact rather than two things.
    /// </para>
    /// </summary>
    private void RebuildScenes()
    {
        string? was = SelectedScene?.Name;

        Scenes.Clear();

        var rows = new List<SceneRow>();

        foreach (Scene scene in Project.Scenes)
        {
            rows.Add(SceneRow.For(Project, scene, PublishedCopyOf(scene)));
        }

        // Anything on the controllers that no scene accounts for. It belongs in this list because
        // to whoever is reading it, a preset made in the WLED app is a scene too.
        foreach (HousePreset preset in Presets)
        {
            if (preset.IsPlaylist || rows.Any(row => Covers(row, preset.Name)))
            {
                continue;
            }

            rows.Add(SceneRow.For(Project, preset));
        }

        // By name. The project keeps them in the order they were made, which is an order nobody
        // remembers, and the list is for finding one.
        foreach (SceneRow row in rows.OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            Scenes.Add(row);
        }

        // Nothing open when nothing was, or when what was open has gone. There is no row for the
        // house to fall back to any more; the picker says to choose one instead.
        SelectedScene = was is null
            ? null
            : Scenes.FirstOrDefault(row =>
                string.Equals(row.Name, was, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The controllers' copy of a scene, under either its name or the one it used to have.</summary>
    private HousePreset? PublishedCopyOf(Scene scene) =>
        Presets.FirstOrDefault(p =>
            string.Equals(p.Name.Trim(), scene.Name.Trim(), StringComparison.OrdinalIgnoreCase) ||
            (scene.PublishedAs is { Length: > 0 } was &&
             string.Equals(p.Name.Trim(), was.Trim(), StringComparison.OrdinalIgnoreCase)));

    private static bool Covers(SceneRow row, string presetName) =>
        string.Equals(row.Name.Trim(), presetName.Trim(), StringComparison.OrdinalIgnoreCase) ||
        (row.Scene?.PublishedAs is { Length: > 0 } was &&
         string.Equals(was.Trim(), presetName.Trim(), StringComparison.OrdinalIgnoreCase));

    partial void OnSelectedSceneChanged(SceneRow? value)
    {
        // Taken before anything can change it. Saving edits under a new name has to put this back,
        // so it has to be what the scene said at the moment it was picked.
        if (!ReferenceEquals(_sceneBeforeEdit?.Id, value?.Scene?.Id) &&
            !string.Equals(_sceneBeforeEdit?.Id, value?.Scene?.Id, StringComparison.Ordinal))
        {
            _sceneBeforeEdit = value?.Scene?.Clone();
            SceneEdited = false;

            // Another scene to look at, so the photo is of that.
            PhotoShowsHouse = false;
        }

        _openScene = value?.Scene;
        OnPropertyChanged(nameof(CanChoosePhoto));

        SceneDetails.Clear();
        SceneNotes.Clear();
        OnPropertyChanged(nameof(SceneTimerNote));

        // The editor's on/off switch reads the open scene, which may just have changed.
        RefreshSegmentLit();

        // No scene open: no preview, and the cards describe what is really on the house.
        if (value is null)
        {
            ShowPreview(false);
            DescribeTheHouse();
            RefreshSceneHeading();
            return;
        }

        Scene? scene = value?.Scene;

        // An un-adopted preset is described through what adopting it would produce, so the cards
        // and the "Make it a scene" button agree. Reading its segments by id instead would repeat
        // the positional fallacy in miniature: Bpm's second segment covers the porch and most of
        // the roofline, but it is id 1, so by id it would claim only the porch.
        if (scene is null && value?.Preset is { } preset)
        {
            AdoptionReport report = PresetAdoption.Plan(Project, preset);
            scene = report.Scene;
            _openScene = scene;

            foreach (AdoptionNote note in report.Notes)
            {
                SceneNotes.Add(Spell(note));
            }
        }

        if (scene is null)
        {
            ShowPreview(false);
            DescribeTheHouse();
            RefreshSceneHeading();
            return;
        }

        if (_openingWhatIsShowing)
        {
            // Already on the house, so there is nothing to preview and nothing to send.
            ShowPreview(false);
            RefreshSceneHeading();
        }
        else
        {
            // On the photo. Whether it reaches the house is what Sync decides, the same as every
            // other change: with it on the house follows what is on screen, and opening a scene is
            // a change to what is on screen. With it off this is a preview and the banner says so.
            ShowPreview(true);
            RefreshSceneHeading();

            if (LiveSync && !_redrawingScene)
            {
                ApplyScene();
            }
        }

        foreach (string key in Project.ActiveControllerKeys())
        {
            DeviceViewModel? device = DeviceFor(key);
            WledState state = SceneResolver.ResolveFor(Project, scene, key);
            ControllerSegments group = GroupFor(
                key,
                scene.BrightnessOn(key),
                scene.Mentions(Project.SegmentsOn(key).Select(segment => segment.Id)),
                BrightnessReaches(scene, key));

            if (value?.Scene is not null)
            {
                group.Runs = RunsOn(scene, key);

                if (group.RunsPlaylist)
                {
                    SceneDetails.Add(group);
                    continue;
                }
            }

            foreach (Segment run in Project.SegmentsOn(key))
            {
                // A scene need not mention every segment, and one that does not leaves those alone.
                // They used to be left out of this list entirely, which made the list look like the
                // house had fewer segments than it has - the reader has no way to tell "this scene
                // says nothing about the garage" from "there is no garage". So the segment is
                // listed, and the card says which of the two it is.
                if (!scene.UnlistedSegmentsOff && !scene.Segments.ContainsKey(run.Id))
                {
                    group.Segments.Add(Choosable(scene, run, NotInScene(run), device));
                    continue;
                }

                int id = Project.WledSegmentIdFor(run);

                if (state.Segments?.FirstOrDefault(s => s.Id == id) is { } wled)
                {
                    string? wearing = scene.Segments.TryGetValue(run.Id, out SceneEntry? entry)
                        ? Project.FindLook(entry.LookId)?.Name
                        : null;

                    group.Segments.Add(Choosable(
                        scene,
                        run,
                        Describe(
                            run, wled, device, state.On != false, state.Brightness, PalettesOn(key))
                            with { LookName = wearing },
                        device));
                }
            }

            if (group.Segments.Count > 0)
            {
                SceneDetails.Add(group);
            }
        }
    }

    /// <summary>
    /// Sends one change to one controller, or holds it back when sync is off.
    /// <para>
    /// Every hand edit goes through here, so that "Sync" means the same thing for the brightness
    /// slider as it does for the preset list. A held change is merged into whatever is already
    /// waiting for that controller, which is also exactly the patch to post when it is sent.
    /// </para>
    /// </summary>
    private void Send(DeviceViewModel? device, WledState patch)
    {
        if (device?.DeviceKey is not { } key)
        {
            return;
        }

        NoteSceneEdit(key, patch);

        // A run with a repeating pattern or a split is several segments on the controller, and the scene was
        // just put back on whole by the edit above - which is the only way to say what changed.
        // The raw patch would land on the black run underneath and start the effect there.
        if (TouchesOnlyPatterns(key, patch))
        {
            return;
        }

        // A scene that is only being previewed is a document, not the house. Changing it changes the
        // document; the house carries on as it was until "Put it on the house". The photo follows
        // the document, so the change is visible immediately - just not outside.
        //
        // Unless this IS "Put it on the house". Applying a scene goes through here too, and for a
        // while it was caught by this guard and did nothing at all - the button changed neither the
        // lights nor the words, because a scene is always being previewed while it is open.
        if (Previewing && !_applyingScene)
        {
            return;
        }

        // Power alone is not a look. Flicking the house off and on leaves it showing exactly
        // what it showed before, so there is nothing new to write down - and being asked to name a
        // scene because the light switch was used reads as the app having done something unnoticed,
        // which is the very thing the question on the way out is guarded against. Anything that
        // carries more than power still counts, including a brightness.
        bool powerOnly =
            patch.On is not null &&
            patch.Brightness is null &&
            patch.Preset is null &&
            patch.Segments is null or { Count: 0 };

        if (!powerOnly)
        {
            _touchedTheHouse = true;
        }

        // Applying a scene is the explicit "put this on the house", so it goes out whole - and it
        // supersedes anything that was waiting for the dark, because a scene describes the whole
        // controller and replaying older edits over it would half-undo it.
        if (_applyingScene)
        {
            _darkPatches.Remove(key);
        }
        else if (patch.On is null && !device.IsOn)
        {
            // Nothing to look at, so nothing to send. Posting a change to a controller that is
            // switched off cannot show anything on the house; all it achieves is a controller whose
            // state has drifted from what the panel says - or, for a brightness, a house that lights
            // itself up, because WLED reads a bri as a request to come on. The patch waits here and
            // goes out with the power instead, so switching the house on brings up what was asked
            // for rather than what it was showing before.
            //
            // A patch that carries power itself is never held: that is the one that ends the wait.
            //
            // After NoteSceneEdit rather than before, because the scene should record what was
            // asked for whether or not the lights are in a position to show it.
            Hold(_darkPatches, key, patch);

            // Laid over what the controller reported, the same as a patch held because sync is off.
            // Not so the photo draws it - the merged state is still switched off, so it does not -
            // but so the panel can read it back. Everything in the editor is drawn from there, and
            // without this, clicking away from a segment edited in the dark and clicking back showed
            // the controller's old settings.
            RebuildPendingStates();
            return;
        }
        else if (patch.On is true && _darkPatches.Remove(key, out WledState? waiting))
        {
            // In the same request as the power, so the house comes up already showing what was
            // asked for instead of flickering through what it was doing before. The newer patch
            // wins where they overlap, which is what MergeFrom does in this direction.
            waiting.MergeFrom(patch);
            patch = waiting;
        }

        if (LiveSync)
        {
            PostAndNote(device, patch);
            return;
        }

        Hold(_heldPatches, key, patch);

        RebuildPendingStates();
    }

    /// <summary>Posts a patch, and remembers any power it carried before the controller says so.</summary>
    /// <remarks>
    /// Whether the next edit is worth sending turns on whether that controller is lit, and the only
    /// reading of that comes back over the socket. Waiting for it meant the edit made straight after
    /// switching the house on was held as though the house were still dark.
    /// </remarks>
    private void PostAndNote(DeviceViewModel device, WledState patch)
    {
        if (patch.On is { } power)
        {
            device.NotePowerSent(power);
        }

        if (patch.Segments?.Any(s => HousePalettes.IsHouse(s.Palette)) != true ||
            device.DeviceKey is not { } key)
        {
            device.Device.Post(patch);
            return;
        }

        // A house palette's number means nothing to the controller, so it is turned into that
        // controller's own on the way out. A copy, because the patch itself is also what the scene
        // records, and the scene keeps the house number.
        WledState outgoing = patch.Clone();

        if (_paletteFiles.TryGetValue(key, out List<byte[]>? known) &&
            HousePalettes.TryToController(Project, known, outgoing.Segments))
        {
            device.Device.Post(outgoing);
            return;
        }

        // Not on that controller yet, so it is written there first - the moment something on that
        // box uses it, which is the only moment it is needed.
        Dispatcher.UIThread.Post(async void () =>
        {
            try
            {
                List<byte[]> files = await FilesOnAsync(device);
                await HousePalettes.ToControllerAsync(Project, device.Host, files, outgoing.Segments);
                device.Device.Post(outgoing);
                RebuildPaletteGradients();
            }
            catch (Exception ex) when (ex is WledException or HttpRequestException or TaskCanceledException)
            {
                Status = $"Could not put that palette on {device.DisplayName}: {ex.Message}";
            }
        });
    }

    /// <summary>
    /// A controller's palette files, read from it if they have not been yet. Placing a palette adds
    /// to the list, so it stays what the controller holds.
    /// </summary>
    /// <remarks>
    /// Never guessed at. A palette goes into the next free slot, and a list taken to be empty
    /// because it was never read would put it in slot 0 - over whatever that controller already had
    /// there.
    /// </remarks>
    private async Task<List<byte[]>> FilesOnAsync(DeviceViewModel device)
    {
        string key = device.DeviceKey ?? throw new WledException($"{device.DisplayName} has not said who it is.");

        if (_paletteFiles.TryGetValue(key, out List<byte[]>? files))
        {
            return files;
        }

        using var client = new WledFileSystemClient(device.Host);
        files = await CustomPaletteCopier.ReadAllAsync(client);

        var updated = new Dictionary<string, List<byte[]>>(_paletteFiles, StringComparer.OrdinalIgnoreCase)
        {
            [key] = files,
        };

        _paletteFiles = updated;
        return files;
    }

    /// <summary>Merges a patch into whatever is already waiting for that controller.</summary>
    /// <remarks>
    /// Merged rather than queued for the same reason the coalescer merges: what is waiting is one
    /// description of where that controller should end up, not a list of the steps taken to get
    /// there. Two turns of the same slider are one patch when they arrive.
    /// </remarks>
    private static void Hold(Dictionary<string, WledState> waiting, string key, WledState patch)
    {
        if (waiting.TryGetValue(key, out WledState? already))
        {
            already.MergeFrom(patch);
        }
        else
        {
            waiting[key] = patch;
        }
    }

    partial void OnMasterOnChanged(bool value)
    {
        OnPropertyChanged(nameof(SyncOnLabel));

        if (_suppressPush)
        {
            return;
        }

        foreach (DeviceViewModel device in Devices)
        {
            Send(device, new WledState { On = value });
        }
    }

    /// <summary>
    /// What the chosen effect says it reads, so the controls it ignores can be turned off.
    /// </summary>
    /// <remarks>
    /// Read from the controller rather than assumed, because it is per firmware build and the two
    /// boxes need not be running the same one. An effect that declares nothing gets every control,
    /// which is what WLED's own UI does with one.
    /// </remarks>
    private EffectMetadata ChosenEffect =>
        SegmentEffectChoice is { } chosen && SegmentController?.Device is { } device
            ? device.MetadataFor(chosen.Id)
            : EffectMetadata.Unknown;

    /// <summary>
    /// What the effect reads, when its controls have been read and recorded.
    /// </summary>
    /// <remarks>
    /// Preferred over the firmware's own metadata because that is hand-maintained and over-declares:
    /// it says Twinklecat reads two color slots, and the code reads one - the background - taking
    /// the twinkles from the palette. A box that does nothing is worse than no box.
    /// </remarks>
    private EffectUse? KnownUse =>
        SegmentEffectChoice is { } chosen && SegmentController is { } device
            ? EffectUses.For(device.Device.EffectName(chosen.Id))
            : null;

    /// <summary>The palette the chosen segment is on, which decides whether a slot is read at all.</summary>
    private int? ChosenPalette => SegmentPaletteChoice?.Id;

    /// <summary>
    /// True when anything about this segment's appearance reads a color slot.
    /// </summary>
    /// <remarks>
    /// Read off the boxes rather than worked out a second time beside them. They were two
    /// calculations of one fact and they disagreed the moment the palette started reading slots the
    /// effect does not.
    /// </remarks>
    public bool SegmentUsesColor => SegmentColors.Count > 0;

    /// <summary>The gradient behind the palette now chosen, which may be a recipe rather than one.</summary>
    private WledPalette? ChosenGradient =>
        SelectedSegment?.ControllerKey is { } key && ChosenPalette is { } id && id > 0
            ? Palettes?.GetValueOrDefault(key)?.GetValueOrDefault(id)
            : null;

    /// <summary>True when the chosen effect draws from the palette at all.</summary>
    public bool SegmentUsesPalette => KnownUse is { } known
        ? known.UsesPalette
        : !ChosenEffect.Declared || ChosenEffect.UsesPalette;

    /// <summary>
    /// Whether the palette picker shows: not for a repeating pattern, where every color is drawn
    /// on "* Color 1" so it stays the color it was given.
    /// </summary>
    public bool SegmentShowsPalette => SegmentUsesPalette && !SegmentPattern;

    /// <summary>
    /// How fast the effect runs, under whatever the effect calls it.
    /// </summary>
    /// <remarks>
    /// Almost every effect has one and the panel had none, so the only way to change the pace of
    /// anything was the WLED app. The names come from the effect: Fire 2012 calls its two "Cooling"
    /// and "Spark rate", which say what moving them does in a way "Speed" and "Intensity" do not.
    /// </remarks>
    [ObservableProperty] private double _segmentSpeed = 128;

    [ObservableProperty] private double _segmentIntensity = 128;

    public string SegmentSpeedLabel => ChosenEffect.SpeedLabel ?? "Speed";

    public string SegmentIntensityLabel => ChosenEffect.IntensityLabel ?? "Intensity";

    /// <summary>
    /// True when the chosen effect reads its speed slider at all.
    /// </summary>
    /// <remarks>
    /// The port first, for the same reason the color boxes ask it first: fxdata is hand-maintained
    /// and wrong both ways. Solid's entry is the empty string, which WLED's own UI reads as "no
    /// opinion" and answers by offering everything - so Solid was given a speed and an intensity
    /// that its four lines of code never look at. The label still comes from fxdata, because naming
    /// a slider is the one thing the firmware does better than the code does.
    /// </remarks>
    public bool SegmentUsesSpeed => KnownUse is { } known
        ? known.UsesSpeed
        : ChosenEffect.UsesSpeed;

    /// <inheritdoc cref="SegmentUsesSpeed"/>
    public bool SegmentUsesIntensity => KnownUse is { } known
        ? known.UsesIntensity
        : ChosenEffect.UsesIntensity;

    partial void OnSegmentSpeedChanged(double value) => SendSlider(seg => seg.Speed = Clamped(value));

    partial void OnSegmentIntensityChanged(double value) =>
        SendSlider(seg => seg.Intensity = Clamped(value));

    private static byte Clamped(double value) => (byte)Math.Clamp(value, 0, 255);

    private void SendSlider(Action<WledSegment> set)
    {
        if (_suppressPush || SelectedSegment is not { } segment)
        {
            return;
        }

        Send(DeviceFor(segment), WledState.ForSegment(Project.WledSegmentIdFor(segment), set));
    }

    /// <summary>Why the color is unavailable, for the line under it. Empty when it is.</summary>
    /// <summary>
    /// Why there are no color boxes, said as the thing to do instead.
    /// </summary>
    /// <remarks>
    /// Worth keeping, because no boxes at all is exactly what a broken panel looks like - which is
    /// how this started, with a color box offered for Twinklecat that did nothing. But "picks its
    /// own colors from the palette" describes the effect rather than telling anybody where to go,
    /// and the place to go is the next control down.
    /// </remarks>
    public string SegmentColorNote => SegmentUsesColor || SegmentPattern ? string.Empty
        : SegmentUsesPalette ? "Its colors come from the palette below."

        // Neither the boxes nor the palette. Saying the colors come from the palette directly under
        // a line saying the effect does not use one is two notes arguing, which is worse than
        // either of them alone - and some effects really do work this way: the rainbow ones pick
        // their own hues, and Freqwave builds one out of whatever frequency it is hearing.
        : "This effect works out its own colors, from neither the boxes nor the palette.";

    /// <summary>
    /// A warning that the chosen effect barely shows its background colour, for the two that do that.
    /// </summary>
    /// <remarks>
    /// Twinklefox and Twinklecat read the background slot, so the box is offered and is right to
    /// be - but WLED dims it before use, to a sixteenth for a bright colour, a quarter for a medium
    /// one and a third for a dim one, so whatever is picked lands at about 6% at most. It then only
    /// shows on LEDs that are not twinkling, which at the usual twinkle rates is few of them. A
    /// bright yellow picked here looked like it did nothing at all, on the strip and on the house.
    /// Read from <c>twinklefox_base</c> in WLED 0.15.3's FX.cpp.
    /// </remarks>
    /// <para>
    /// Glitter and Solid Glitter have the opposite surprise: they read a black glitter color as
    /// "use white" (<c>SEGCOLOR(2) ? SEGCOLOR(2) : ULTRAWHITE</c>), so a box showing black puts white
    /// sparkles on the house, and the only way to get none is the intensity slider.
    /// </para>
    public string SegmentBackgroundNote => SegmentEffectChoice?.Name switch
    {
        // Whenever the background box is offered. Not "more than one box": on a palette other than
        // Default the first slot is not read, so the background is the only box there is.
        "Twinklecat" or "Twinklefox" when SegmentColors.Any(slot => slot.Index == 1) =>
            "This effect shows the background very dimly (about 1/16 as bright for a bright " +
            "color) and only between twinkles. Lower the twinkle rate to see more of it.",
        "Glitter" or "Solid Glitter" when SegmentColors.Any(slot => slot.Index == 2) =>
            "A black glitter color means white: WLED uses white sparkles when this is left black. " +
            "To have fewer sparkles, lower the intensity.",
        _ => string.Empty,
    };

    /// <summary>True when every segment a patch names is one the open scene draws as several.</summary>
    private bool TouchesOnlyPatterns(string controllerKey, WledState patch) =>
        patch.Segments is { Count: > 0 } touched &&
        SelectedScene?.Scene is { } scene &&
        touched.All(wled =>
            Project.SegmentsOn(controllerKey).FirstOrDefault(run => Project.WledSegmentIdFor(run) == wled.Id) is { } run &&
            scene.Segments.TryGetValue(run.Id, out SceneEntry? entry) &&
            Project.Wearing(entry) is { Pattern.Count: > 0 } or { Split.Count: > 0 });

    /// <summary>A count of named lengths of lights, in words.</summary>
    /// <remarks>
    /// The app says "stretch" for what the code calls a <see cref="Segment"/>, because WLED's own
    /// segments are a different count: a repeating pattern puts several of them on one stretch.
    /// "Segment" on screen always means WLED's, and says so.
    /// </remarks>
    internal static string Stretches(int count) => count == 1 ? "1 stretch" : $"{count} stretches";

    /// <summary>The pattern this run repeats in the open scene, as color boxes in order.</summary>
    public ObservableCollection<SegmentColorSlot> SegmentPatternColors { get; } = [];

    /// <summary>Whether "Repeat a pattern of colors" is offered: a run lit in an open scene.</summary>
    public bool SegmentCanHavePattern =>
        SelectedSegment is { Count: > 1 } && SegmentHasSceneSwitch && SegmentLitInScene && !SegmentOwnColors;

    /// <summary>The pattern as the editor shows it: a copy, with its spacing said. See <see cref="Appearance.TidyPattern"/>.</summary>
    private SplitSegment? OpenPattern
    {
        get
        {
            if (OpenEntry is not { } entry || Project.Wearing(entry) is not { Pattern.Count: > 0 } wearing)
            {
                return null;
            }

            var copy = new SplitSegment();
            wearing.CopyTo(copy);
            copy.TidyPattern();
            return copy;
        }
    }

    private void EditPattern(Action<Appearance, List<string>> change) =>
        EditInScene((entry, _) =>
        {
            entry.TidyPattern();

            if (entry.Pattern is { Count: > 0 } pattern)
            {
                change(entry, pattern);
            }
        });

    private int PatternColors => OpenPattern?.Pattern?.Count ?? 1;

    /// <summary>How many LEDs in a row each color lights.</summary>
    public decimal? PatternUse
    {
        get => OpenPattern?.PatternUse ?? 1;
        set
        {
            if (value is { } leds && leds != PatternUse && !_suppressPush)
            {
                EditPattern((entry, pattern) => entry.PatternUse = (int)Math.Clamp(
                    leds, 1, SceneResolver.WidestPatternUse(pattern.Count, entry.PatternGap ?? 0)));
            }
        }
    }

    /// <summary>How many LEDs are dark before each color.</summary>
    public decimal? PatternGap
    {
        get => OpenPattern?.PatternGap ?? 0;
        set
        {
            if (value is { } leds && leds != PatternGap && !_suppressPush)
            {
                EditPattern((entry, pattern) => entry.PatternGap = (int)Math.Clamp(
                    leds, 0, SceneResolver.WidestPatternGap(pattern.Count, entry.PatternUse ?? 1)));
            }
        }
    }

    /// <summary>The color of the LEDs between, as a color box; black is dark.</summary>
    public SegmentColorSlot? PatternBackground { get; private set; }

    /// <summary>Only with LEDs between the colors for it to show on.</summary>
    public bool PatternHasGap => PatternGap > 0;

    private void SetPatternBackground(int index, Color color)
    {
        if (!_suppressPush)
        {
            EditPattern((entry, _) => entry.PatternBackground =
                (color.R | color.G | color.B) == 0 ? null : new RgbColor(color.R, color.G, color.B).ToHex());
        }
    }

    public decimal PatternUseLimit =>
        Math.Max(SceneResolver.WidestPatternUse(PatternColors, (int)(PatternGap ?? 0)), 1);

    public decimal PatternGapLimit =>
        Math.Max(SceneResolver.WidestPatternGap(PatternColors, (int)(PatternUse ?? 1)), 0);

    /// <summary>
    /// Whether the run repeats a pattern of colors, each drawn with the effect on its own bulbs.
    /// </summary>
    /// <remarks>
    /// Choosing it starts on red, green, blue and yellow with a dark LED between, and puts on
    /// Colortwinkles in each bulb's own color: the effect it was asked for, bulbs coming in and out
    /// on their own while the order along the run holds. Both are only a start; the effect is the
    /// ordinary picker below.
    /// </remarks>
    public bool SegmentPattern
    {
        get => OpenPattern is not null;
        set
        {
            if (value == SegmentPattern || _suppressPush)
            {
                return;
            }

            // The pattern brings an effect with it, so the picker has to go and look.
            ReadTheSegmentAgain(0);

            EditInScene((entry, controller) =>
            {
                if (!value)
                {
                    // Back to one color: the first one that was lit, on the same effect.
                    string? first = entry.Pattern?.FirstOrDefault(hex =>
                        RgbColor.TryParse(hex, out RgbColor c) && (c.R | c.G | c.B) != 0);
                    entry.ClearPattern();
                    if (first is not null)
                    {
                        entry.PrimaryHex = first;
                    }

                    return;
                }

                entry.Pattern = ["#FF0000", "#00FF00", "#0000FF", "#FFFF00"];
                entry.PatternUse = 1;
                entry.PatternGap = 1;
                entry.Pixels = null;

                if (controller is not null)
                {
                    int twinkles = IndexOf(controller.Effects, "Colortwinkles");
                    entry.Effect = twinkles >= 0 ? twinkles : entry.Effect;
                }

                entry.Palette = SceneResolver.ColorOnePalette;
            });
        }
    }

    private static int IndexOf(IReadOnlyList<string> names, string name)
    {
        for (int i = 0; i < names.Count; i++)
        {
            if (string.Equals(names[i], name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Adds a color to the end of the pattern, white until it is changed.</summary>
    [RelayCommand]
    private void AddPatternColor()
    {
        if (CanAddPatternColor)
        {
            EditPattern((_, pattern) => pattern.Add("#FFFFFF"));
        }
    }

    /// <summary>Takes the last color off the pattern, keeping at least one.</summary>
    [RelayCommand]
    private void RemovePatternColor()
    {
        if (CanRemovePatternColor)
        {
            EditPattern((_, pattern) => pattern.RemoveAt(pattern.Count - 1));
        }
    }

    private void SetPatternColor(int index, Color color)
    {
        if (_suppressPush)
        {
            return;
        }

        EditPattern((_, pattern) =>
        {
            if (index < pattern.Count)
            {
                pattern[index] = new RgbColor(color.R, color.G, color.B).ToHex();
            }
        });
    }

    /// <summary>
    /// Changes what the stretch wears in the open scene and puts the scene back on the photo - and on
    /// the house, with the lights following along - since a pattern or a split is several segments
    /// and no single patch can say it. A stretch wearing a named look is the look being edited.
    /// </summary>
    private void EditInScene(Action<Appearance, WledDevice?> change)
    {
        if (SelectedSegment is not { } segment)
        {
            return;
        }

        if (SelectedScene is { Scene: null, Preset: { } fromWled })
        {
            Adopt(fromWled);
        }

        if (SelectedScene is not { Scene: { } scene })
        {
            return;
        }

        if (!scene.Segments.TryGetValue(segment.Id, out SceneEntry? entry))
        {
            entry = new SceneEntry();
            scene.Segments[segment.Id] = entry;
        }

        Appearance edited = OpenLook ?? (Appearance)OwnSettings(entry);

        // A copy, so a box changed later cannot reach back into a list the scene has moved on from.
        edited.Pattern = edited.Pattern is null ? null : [.. edited.Pattern];

        change(edited, DeviceFor(segment)?.Device);

        if (edited is Look look)
        {
            NoteLookEdited(look);
        }

        AfterWearingChanged(scene);
    }

    private void AfterWearingChanged(Scene scene)
    {
        SceneEdited = true;
        _editedScenes.Add(scene.Id);

        OnSelectedSceneChanged(SelectedScene);
        AfterProjectChanged(OpenLook is { } look
            ? $"The look '{look.Name}' changed, everywhere it is used. Save to put it on the controllers."
            : $"'{scene.Name}' changed. Save to put it on the controllers.");
        RefreshPattern();
    }

    /// <summary>Fills the pattern boxes from the open scene, and says which panels show.</summary>
    private void RefreshPattern()
    {
        SegmentPatternColors.Clear();

        if (OpenPattern?.Pattern is { } pattern)
        {
            for (int i = 0; i < pattern.Count; i++)
            {
                RgbColor color = RgbColor.TryParse(pattern[i], out RgbColor parsed) ? parsed : RgbColor.Black;

                SegmentPatternColors.Add(new SegmentColorSlot(
                    i,
                    (i + 1).ToString(CultureInfo.CurrentCulture),
                    Color.FromRgb(color.R, color.G, color.B),
                    SetPatternColor,
                    PickColorAsync));
            }
        }

        RgbColor between = RgbColor.TryParse(OpenPattern?.PatternBackground, out RgbColor set) ? set : RgbColor.Black;
        PatternBackground = new SegmentColorSlot(
            0, "Background color", Color.FromRgb(between.R, between.G, between.B), SetPatternBackground, PickColorAsync);
        OnPropertyChanged(nameof(PatternBackground));
        OnPropertyChanged(nameof(PatternHasGap));

        OnPropertyChanged(nameof(SegmentPattern));
        OnPropertyChanged(nameof(SegmentCanHavePattern));
        OnPropertyChanged(nameof(SegmentCanHaveOwnColors));
        OnPropertyChanged(nameof(SegmentShowsColorBoxes));
        OnPropertyChanged(nameof(SegmentShowsPalette));
        OnPropertyChanged(nameof(SegmentColorNote));
        OnPropertyChanged(nameof(SegmentPatternSummary));
        OnPropertyChanged(nameof(CanAddPatternColor));
        OnPropertyChanged(nameof(CanRemovePatternColor));

        // The limits first: a number box set above the limit it still has would pull it back down.
        OnPropertyChanged(nameof(PatternUseLimit));
        OnPropertyChanged(nameof(PatternGapLimit));
        OnPropertyChanged(nameof(PatternUse));
        OnPropertyChanged(nameof(PatternGap));
        OnPropertyChanged(nameof(SegmentPatternWarning));
        OnPropertyChanged(nameof(HasSegmentPatternWarning));
        RefreshSplit();
        RefreshLook();
    }

    /// <summary>Whether the effect's own color boxes are shown: not while a pattern supplies the colors.</summary>
    public bool SegmentShowsColorBoxes => !SegmentPattern && !SegmentOwnColors;

    /// <summary>What the pattern comes to on this run, in a line.</summary>
    public string SegmentPatternSummary
    {
        get
        {
            if (OpenPattern is not { } look || SelectedSegment is not { } segment)
            {
                return string.Empty;
            }

            int use = look.PatternUse ?? 1;
            int period = look.Pattern!.Count * (use + (look.PatternGap ?? 0));

            return $"Repeats every {period} {(period == 1 ? "LED" : "LEDs")} along {segment.Count}. " +
                   (use > 1 ? $"The {use} LEDs of a color light and fade together, as one wide light. " : string.Empty) +
                   "Colortwinkles keeps the colors independent; Twinklefox and Twinklecat twinkle them in step.";
        }
    }

    public bool CanAddPatternColor =>
        OpenPattern is { Pattern.Count: < SceneResolver.MaxPatternColors } look &&
        SceneResolver.WidestPatternGap(look.Pattern.Count + 1, look.PatternUse ?? 1) >= (look.PatternGap ?? 0);

    public bool CanRemovePatternColor => OpenPattern is { Pattern.Count: > 1 };

    /// <summary>Said when the pattern has more colors than the controller has segments left for.</summary>
    /// <remarks>
    /// WLED drops what it has no room for without a word, and the LEDs concerned just stay dark. Not
    /// said while the controller has not answered, since how many it holds is not known then.
    /// </remarks>
    public string SegmentPatternWarning
    {
        get
        {
            if (OpenPattern is null || OpenEntry is not { } entry || SelectedSegment is not { } segment ||
                DeviceFor(segment)?.Capabilities is null)
            {
                return string.Empty;
            }

            int needed = SceneResolver.Layered(segment, Project.Wearing(entry)).Count;
            int room = MostSegments;

            return needed <= room
                ? string.Empty
                : $"Each color needs a segment, and so does a background. The controller only has room for {room} more in this scene. " +
                  $"This pattern has {needed}. Remove {needed - room}, or some LEDs will stay dark.";
        }
    }

    public bool HasSegmentPatternWarning => SegmentPatternWarning.Length > 0;

    /// <summary>The most LEDs a run can have and still be offered a color box per LED.</summary>
    /// <remarks>
    /// Past this it stops being a choice anybody makes one bulb at a time, and the boxes would fill
    /// the dialog. Seven is the run it was asked for.
    /// </remarks>
    internal const int MaxOwnColorLeds = 64;

    /// <summary>One color box per LED, while the run has its own color per LED.</summary>
    public ObservableCollection<SegmentColorSlot> SegmentLedColors { get; } = [];

    /// <summary>Whether "Each LED its own color" is offered: a short run, lit in an open scene.</summary>
    public bool SegmentCanHaveOwnColors =>
        SelectedSegment is { Count: > 0 and <= MaxOwnColorLeds } &&
        SegmentHasSceneSwitch &&
        SegmentLitInScene &&
        !SegmentPattern;

    /// <summary>
    /// Whether the run shows a fixed color per LED rather than an effect.
    /// </summary>
    /// <remarks>
    /// Read from what the photo shows, which with a scene open is the scene. Ticking it starts
    /// every LED at the run's current color, so nothing jumps; unticking it goes back to Solid in
    /// the first LED's color, which is the nearest single-color description of what was there.
    /// </remarks>
    public bool SegmentOwnColors
    {
        get => SelectedSegment is { } segment && LiveSegmentFor(segment)?.Individual is { Length: > 0 };
        set
        {
            if (value == SegmentOwnColors || _suppressPush || SelectedSegment is not { } segment)
            {
                return;
            }

            WledSegment? live = LiveSegmentFor(segment);
            RgbColor start = live?.Colors is { Length: > 0 } ? live.PrimaryColor : RgbColor.White;
            int id = Project.WledSegmentIdFor(segment);

            if (value)
            {
                string hex = start.ToHex().TrimStart('#');
                Send(DeviceFor(segment), WledState.ForSegment(id, seg =>
                {
                    seg.Effect = 0;
                    seg.Frozen = false;
                    seg.Individual = [.. Enumerable.Repeat(hex, segment.Count)];
                }));
            }
            else
            {
                RgbColor first = SegmentLedColors.FirstOrDefault() is { } slot
                    ? new RgbColor(slot.Picked.R, slot.Picked.G, slot.Picked.B)
                    : start;

                Send(DeviceFor(segment), WledState.ForSegment(id, seg =>
                {
                    seg.Effect = 0;
                    seg.Frozen = false;
                    seg.PrimaryColor = first;
                }));
            }

            RefreshSegmentPickers(segment);
            OnPropertyChanged();
        }
    }

    /// <summary>Fills the per-LED boxes from what the run shows now.</summary>
    private void RebuildLedColors()
    {
        SegmentLedColors.Clear();

        if (SelectedSegment is not { } segment || LiveSegmentFor(segment)?.Individual is not { Length: > 0 } colors)
        {
            return;
        }

        for (int i = 0; i < segment.Count; i++)
        {
            RgbColor color = i < colors.Length &&
                             RgbColor.TryParse("#" + colors[i].TrimStart('#'), out RgbColor parsed)
                ? parsed
                : RgbColor.Black;

            SegmentLedColors.Add(new SegmentColorSlot(
                i,
                (i + 1).ToString(CultureInfo.CurrentCulture),
                Color.FromRgb(color.R, color.G, color.B),
                SetLedColor,
                PickColorAsync));
        }
    }

    /// <summary>
    /// Sends the whole run's colors when one box changes.
    /// </summary>
    /// <remarks>
    /// All of them rather than the one: the run is frozen already, so WLED lays them over what is
    /// there, and a scene records the run's colors as one list - a single LED's worth of patch would
    /// read back as a run of one.
    /// </remarks>
    private void SetLedColor(int index, Color color)
    {
        if (_suppressPush || SelectedSegment is not { } segment)
        {
            return;
        }

        string[] all =
        [
            .. SegmentLedColors.Select(slot =>
            {
                Color c = slot.Index == index ? color : slot.Picked;
                return new RgbColor(c.R, c.G, c.B).ToHex().TrimStart('#');
            }),
        ];

        Send(DeviceFor(segment), WledState.ForSegment(
            Project.WledSegmentIdFor(segment), seg => seg.Individual = all));
    }

    private void RefreshEffectCapabilities()
    {
        OnPropertyChanged(nameof(SegmentUsesPalette));
        OnPropertyChanged(nameof(SegmentShowsPalette));
        OnPropertyChanged(nameof(SegmentFollowsSound));
        OnPropertyChanged(nameof(SegmentSpeedLabel));
        OnPropertyChanged(nameof(SegmentIntensityLabel));
        OnPropertyChanged(nameof(SegmentUsesSpeed));
        OnPropertyChanged(nameof(SegmentUsesIntensity));

        RebuildColorSlots();
        RebuildKnobs();

        // After the boxes, because both of these are now read off them.
        OnPropertyChanged(nameof(SegmentUsesColor));
        OnPropertyChanged(nameof(SegmentColorNote));
        OnPropertyChanged(nameof(SegmentBackgroundNote));

        // Rebuilt with the rest, so picking another segment or reopening the scene shows its own.
        RebuildLedColors();
        OnPropertyChanged(nameof(SegmentOwnColors));
        OnPropertyChanged(nameof(SegmentCanHaveOwnColors));
        RefreshPattern();

        // Called at the end of RefreshSegmentPickers as well as when a picker moves, so this covers
        // both picking a different segment and changing what the current one is showing.
        RefreshPreview();
    }

    /// <summary>The color slots the chosen effect reads, named the way the effect names them.</summary>
    public ObservableCollection<SegmentColorSlot> SegmentColors { get; } = [];

    /// <summary>The effect's three extra sliders, where it declares one.</summary>
    public ObservableCollection<SegmentKnob> SegmentKnobs { get; } = [];

    /// <summary>The effect's three tick boxes, where it declares one.</summary>
    public ObservableCollection<SegmentSwitch> SegmentSwitches { get; } = [];

    /// <summary>
    /// Fills the extra sliders and tick boxes for whatever effect is chosen.
    /// </summary>
    /// <remarks>
    /// From the controller's own metadata rather than from a port, because unlike the color slots
    /// these cannot be over-declared into a control that does nothing: a slider the effect ignores
    /// is a slider nobody moves, where a color box that reaches nothing is read as the app being
    /// broken. The names are the whole value - "Boost" and "Rotation" say what moving them does in
    /// a way "Custom 1" never could.
    /// </remarks>
    private void RebuildKnobs()
    {
        SegmentKnobs.Clear();
        SegmentSwitches.Clear();

        if (SelectedSegment is not { } segment)
        {
            return;
        }

        EffectMetadata effect = ChosenEffect;
        WledSegment? live = LiveSegmentFor(segment);

        for (int i = 0; i < 3; i++)
        {
            if (effect.CustomLabels.Count > i && effect.CustomLabels[i] is { } knob)
            {
                SegmentKnobs.Add(new SegmentKnob(i, Spell(knob), CustomOf(live, i), SetCustom));
            }

            if (effect.OptionLabels.Count > i && effect.OptionLabels[i] is { } box)
            {
                SegmentSwitches.Add(new SegmentSwitch(
                    i, Spell(box), OptionOf(live, i), SetOption,
                    SegmentSwitch.HintFor(SegmentEffectChoice?.Name, Spell(box))));
            }
        }
    }

    private static byte CustomOf(WledSegment? live, int index) => index switch
    {
        0 => live?.Custom1 ?? 128,
        1 => live?.Custom2 ?? 128,
        _ => live?.Custom3 ?? 128,
    };

    private static bool OptionOf(WledSegment? live, int index) => index switch
    {
        0 => live?.Option1 ?? false,
        1 => live?.Option2 ?? false,
        _ => live?.Option3 ?? false,
    };

    private void SetCustom(int index, byte value) => SendSlider(seg =>
    {
        switch (index)
        {
            case 0: seg.Custom1 = value; break;
            case 1: seg.Custom2 = value; break;
            default: seg.Custom3 = value; break;
        }
    });

    private void SetOption(int index, bool on) => SendSlider(seg =>
    {
        switch (index)
        {
            case 0: seg.Option1 = on; break;
            case 1: seg.Option2 = on; break;
            default: seg.Option3 = on; break;
        }
    });

    /// <summary>
    /// Draws the effect list's stamps again, keeping whichever effect is chosen.
    /// </summary>
    /// <remarks>
    /// Narrower than <see cref="RefreshSegmentPickers"/> on purpose. That one refills both pickers
    /// from what the segment is reported to be showing, which is the wrong thing to do a moment
    /// after changing something: the report has not caught up, so it would put the picker back where
    /// it was. This only redraws pictures.
    /// </remarks>
    private void RefreshEffectThumbnails()
    {
        if (SelectedSegment is not { } segment || SegmentController is not { } device)
        {
            return;
        }

        int? chosen = SegmentEffectChoice?.Id;

        _suppressPush = true;
        try
        {
            SegmentEffects.Clear();

            foreach (PickerOption option in EffectOptions(device, segment, LiveSegmentFor(segment))
                .OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                SegmentEffects.Add(option);
            }

            SegmentEffectChoice = SegmentEffects.FirstOrDefault(o => o.Id == chosen);
        }
        finally
        {
            _suppressPush = false;
        }
    }

    /// <summary>
    /// True for an effect this strip cannot show, whatever anybody picks.
    /// </summary>
    /// <remarks>
    /// Three ways for a name in the controller's list to be a name that can only disappoint.
    /// <list type="bullet">
    /// <item>It needs a matrix. 37 of the 187 do, a run of LED along a roofline is not one, and
    /// WLED's own UI hides them for exactly this reason.</item>
    /// <item>It is not an effect. WLED retires one by leaving its number in the list under the name
    /// "RSVD", so presets saved against the numbers after it still recall the right thing; 7 of the
    /// entries are that, and picking one does nothing whatsoever.</item>
    /// <item>It follows sound this controller has none of. 24 more, and this is the only one of the
    /// three that is a fact about the house rather than about the effect - so it is the only one
    /// somebody can change their mind about.</item>
    /// </list>
    /// </remarks>
    private static bool Hidden(DeviceViewModel device, int effect, bool deaf)
    {
        EffectMetadata metadata = device.Device.MetadataFor(effect);

        return metadata.Is2DOnly
            || (deaf && metadata.IsAudioReactive)
            || IsPlaceholder(device.Effects[effect]);
    }

    /// <summary>True for a reserved slot rather than an effect. See <see cref="Hidden"/>.</summary>
    private static bool IsPlaceholder(string? name) =>
        string.IsNullOrWhiteSpace(name) ||
        name.Trim().Equals("RSVD", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether a controller has sound reaching it, as somebody who can see the box has said.
    /// </summary>
    /// <remarks>
    /// Stored because it cannot be measured, and no until it is answered.
    /// <para>
    /// This used to fall back to what the controller reported hearing, on the grounds that it was
    /// right for a house with a microphone and right for one without. It is not: a board with
    /// nothing wired to its I2S pins reads whatever is floating on them, and the usermod's automatic
    /// gain winds that up into a signal. Both Gledoptos here are configured for a microphone neither
    /// of them has, on the firmware's default pins, and one of them reported "peak 78%" for a while
    /// and then went quiet again on its own - which, on the old fall-back, silently added two dozen
    /// effects to its list and silently took them away again with nobody touching anything.
    /// </para>
    /// <para>
    /// So the answer is no until somebody says otherwise, and the live reading appears beside the
    /// box as a hint rather than deciding anything. Wrong in the discoverable direction: a house
    /// that does have a microphone shows "Hearing something right now" next to an unticked box,
    /// which is an invitation. The other way round there was nothing to notice.
    /// </para>
    /// </remarks>
    public bool HasSound(string? controllerKey) =>
        Project.FindController(controllerKey)?.HasSound ?? false;

    /// <summary>
    /// True when the open palette is one somebody here made, so it can be edited: one of the
    /// house's, or a controller's own that has not been taken into the house yet.
    /// </summary>
    /// <remarks>
    /// The house's palettes have to be named here as well. They are numbered from 1000 up, and when
    /// this asked only about WLED's own custom numbers - 246 to 255 - the pencil vanished from every
    /// one of them, Icicles included, the moment palettes became the house's.
    /// </remarks>
    public bool SegmentPaletteIsCustom =>
        ChosenPalette is { } id && (HousePalettes.IsHouse(id) || CustomPaletteCopier.IsCustom(id));

    /// <summary>
    /// Every effect this controller reports, each with a stamp of what it would do on this segment.
    /// </summary>
    /// <remarks>
    /// Drawn against the segment's own palette and colors, so the list answers "what would this look
    /// like here" rather than "what does this look like in the abstract". An effect nobody has
    /// ported gets no stamp rather than a guessed one.
    /// </remarks>
    private IEnumerable<PickerOption> EffectOptions(
        DeviceViewModel device, Segment segment, WledSegment? shown, int? palette = null)
    {
        // The palette the picker is on rather than the one the segment last reported. They differ
        // for as long as it takes the controller to echo a change back, and the stamps are redrawn
        // the instant it is picked - so reading the reported one would draw every effect under the
        // palette that was just replaced.
        //
        // Named by the caller when the picker is mid-rebuild, because the choice is cleared before
        // the lists are refilled and ChosenPalette is null for exactly as long as that takes. The
        // stamps were drawn from the report in that window, which is the stale one.
        WledSegment like = (shown ?? new WledSegment { Id = 0 }).Clone();
        like.Palette = palette ?? ChosenPalette ?? like.Palette;

        WledPalette? gradient = like.Palette is { } id && id > 0
            ? PalettesOn(segment.ControllerKey)?.GetValueOrDefault(id)
            : null;

        ControllerTiming timing = segment.ControllerKey is { } key &&
            FrameTimes?.GetValueOrDefault(key) is { IntervalMilliseconds: > 0 } known
                ? known
                : new ControllerTiming(
                    EffectSimulation.DefaultFrameMilliseconds, FrameTime.MinimumFrameDelay);

        bool deaf = !HasSound(segment.ControllerKey);
        Appearance? pattern = ReferenceEquals(segment, SelectedSegment) ? OpenPattern : null;

        for (int i = 0; i < device.Effects.Count; i++)
        {
            // Whatever the segment is on now is always offered, whatever else is true of it. An
            // effect left out of this list is one the picker cannot show, so a segment already
            // wearing one would open on an empty box with its own setting nowhere in the list,
            // which looks like the app having lost it.
            if (i != (shown?.Effect ?? -1) && Hidden(device, i, deaf))
            {
                continue;
            }

            yield return new PickerOption(i, device.Effects[i])
            {
                Preview = EffectThumbnail.For(i, device.Effects, like, gradient, timing, pattern),
            };
        }
    }

    /// <summary>
    /// Fills <see cref="SegmentColors"/> for whatever is selected and whatever effect it is on.
    /// </summary>
    /// <remarks>
    /// An effect that declares nothing gets the one slot WLED's own UI would show it, because
    /// "we do not know" and "it reads nothing" are different and only the first is true there.
    /// </remarks>
    private void RebuildColorSlots()
    {
        SegmentColors.Clear();

        if (SelectedSegment is not { } segment)
        {
            return;
        }

        EffectMetadata effect = ChosenEffect;
        WledSegment? live = LiveSegmentFor(segment);

        // The port first. Its answer depends on the palette, because an effect that draws
        // everything through the palette still reads a color slot while the palette is Default -
        // and reads none of them the rest of the time.
        var named = new string?[3];

        foreach (int i in SlotsRead(
            SegmentController?.Device.EffectName(SegmentEffectChoice?.Id ?? -1),
            effect,
            ChosenPalette,

            // One box when nothing is known, not three. These are controls, and a control that does
            // nothing is the fault the whole port table exists to remove.
            [0]))
        {
            // The firmware's label where it has one, since an effect that troubled to name a slot
            // has said it better than a number could.
            named[i] = effect.Declared && effect.ColorSlots.Count > i && effect.ColorSlots[i] is { } label
                ? label
                : DefaultSlotName(i);
        }

        IReadOnlyList<string?> slots = named;

        // A palette built out of the segment's own colors reads those slots itself, whatever the
        // effect does with them. Colortwinkles reads none - so on "* Colors 1&2" nothing offered the
        // boxes, and the palette had nothing to be built from. Picking it was a dead end, and the
        // only way out was the WLED app.
        // Only when the effect reads the palette at all. Solid draws Colors[0] and never asks the
        // palette for anything, so on "My three colors, blended" the two extra colors the palette is
        // made of reach nothing - and offering boxes for them is the fault this whole table exists
        // to remove, reintroduced from the other side.
        if (SegmentUsesPalette && ChosenGradient?.ColorSlots is { Count: > 0 } byPalette)
        {
            string?[] widened = [.. slots, .. new string?[3]];

            foreach (int i in byPalette)
            {
                widened[i] ??= DefaultSlotName(i);
            }

            slots = widened[..3];
        }

        for (int i = 0; i < slots.Count; i++)
        {
            if (slots[i] is not { } label)
            {
                continue;
            }

            RgbColor current = live?.Colors is { } colors && i < colors.Length
                ? RgbColor.FromWledArray(colors[i])
                : RgbColor.Black;

            SegmentColors.Add(new SegmentColorSlot(
                i,
                Spell(label),
                Color.FromRgb(current.R, current.G, current.B),
                SetSegmentColor,
                PickColorAsync));
        }
    }

    /// <summary>
    /// WLED's shorthand for a color slot, in words.
    /// </summary>
    /// <remarks>
    /// The firmware's labels are notes to whoever wrote the effect: Bg, Fx, L, R, or a bare digit.
    /// Anything not in this list is passed through, because an effect that troubled to write a real
    /// word - "Glitter color", "Peaks" - has said it better than this could.
    /// </remarks>
    /// <summary>
    /// What WLED's handful of non-gradient palettes are actually offering, in words.
    /// </summary>
    /// <remarks>
    /// These five are recipes rather than gradients - "* Colors 1&amp;2" is c1, c1, c2, c2 - and the
    /// shorthand only reads as an instruction if you already know that. Said plainly they are the
    /// obvious way to put your own colors on one of the 22 effects that read no color slot of
    /// their own, which until now meant choosing something called "* Color 1" and hoping.
    /// <para>
    /// Matched on the name the controller reports rather than on the index, because the indices are
    /// a firmware detail and a fork is free to move them. Anything else beginning with an asterisk
    /// keeps whatever it is called and still joins the group.
    /// </para>
    /// </remarks>
    internal static string PlainName(string reported, bool defaultIsYourColors = false) => reported switch
    {
        "Default" => defaultIsYourColors ? YourColors : EffectsColors,
        "* Color 1" => "My color",
        "* Colors 1&2" => "My two colors",
        "* Color Gradient" => "My three colors, blended",
        "* Colors Only" => "My three colors, in bands",
        "* Random Cycle" => "Random colors",
        _ => reported,
    };

    /// <summary>
    /// What WLED's palette 0 is called when the effect reads the color boxes on it.
    /// </summary>
    /// <remarks>
    /// Palette 0 is not one palette. WLED's <c>color_from_palette</c> hands back a color slot rather
    /// than a gradient while the palette is 0, so for most effects it means "use the colors that are
    /// set" - and for the seventeen that read no slot even then, the effect supplies its own and the
    /// boxes reach nothing.
    /// <para>
    /// Measured on a GL-C-616WL rather than read: with pure green in slot 1, Colorwaves on palette
    /// 0 rendered 285 LEDs of exactly one hue, 120 degrees. Blends, Rainbow, Pacifica, Sunrise and
    /// Flow on the same setting came back with 122, 240, 72, 1 and 11 hues of their own and no green
    /// anywhere. One row, two meanings, and it was labelled with only the second - which is why it
    /// sat over a green color box saying the effect chose its own colors.
    /// </para>
    /// </remarks>
    internal const string YourColors = "The colors above";

    /// <inheritdoc cref="YourColors"/>
    internal const string EffectsColors = "Colors the effect picks itself";

    /// <summary>
    /// True when picking Default would hand this effect the color boxes rather than nothing.
    /// </summary>
    /// <remarks>
    /// The same question <see cref="RebuildColorSlots"/> asks, so the boxes and the row agree by
    /// construction: whenever this says the colors above are used, there are colors above.
    /// </remarks>
    private bool DefaultMeansYourColors =>
        SlotsRead(
            SegmentController?.Device.EffectName(SegmentEffectChoice?.Id ?? -1),
            ChosenEffect,
            0,
            [0]).Count > 0;

    /// <summary>
    /// Renames the Default row for whichever effect is now chosen.
    /// </summary>
    /// <remarks>
    /// In place rather than by refilling the list, because refilling clears the choice and this runs
    /// every time the effect changes - which is the shape of the bug that had the palette dropdown
    /// reverting a beat after it was set.
    /// </remarks>
    private void RenameDefaultPalette()
    {
        PaletteOption? row = SegmentPalettes.FirstOrDefault(
            o => o.Id == 0 && o.Kind == PaletteKind.Palette);

        if (row is null)
        {
            return;
        }

        string name = PlainName("Default", DefaultMeansYourColors);

        // Also what stops this recurring: the setter below runs the effect-capability pass again,
        // which comes back here, and the second visit finds the name already right.
        if (string.Equals(row.Name, name, StringComparison.Ordinal))
        {
            return;
        }

        int at = SegmentPalettes.IndexOf(row);
        PaletteOption renamed = row with { Name = name };
        bool wasChosen = ReferenceEquals(SegmentPaletteChoice, row);

        // Put back rather than cleared, because this runs inside the rebuild's own suppression as
        // well as on its own. Clearing it unconditionally let the rest of that rebuild - the palette
        // and the two sliders - push to the controller, which is a segment editor that sends three
        // changes for being opened and cancelled.
        bool suppressed = _suppressPush;
        _suppressPush = true;

        try
        {
            SegmentPalettes[at] = renamed;

            if (wasChosen)
            {
                // Replacing an item drops the ComboBox's selection, so it is put back on the row
                // that replaced it. Suppressed, because none of this is a choice anybody made.
                SegmentPaletteChoice = renamed;
            }

            if (ReferenceEquals(_paletteBefore, row))
            {
                _paletteBefore = renamed;
            }
        }
        finally
        {
            _suppressPush = suppressed;
        }
    }

    /// <summary>WLED's own name for a slot nobody has named.</summary>
    private static string DefaultSlotName(int slot) => slot switch
    {
        0 => "Color",
        1 => "Background",
        _ => "Custom",
    };

    /// <summary>
    /// Which color slots an effect reads, lowest first.
    /// </summary>
    /// <remarks>
    /// One calculation, because there were two and they disagreed. The editor asked the port and
    /// offered Solid a single box; the scene card asked how many colors the segment was carrying
    /// and drew two swatches, the second of them the black that WLED stores in slot 2 of every
    /// segment whether anything reads it or not. So a run showing one pink showed a pink square and
    /// a black one, and the black one stood for nothing at all.
    /// <para>
    /// The port first, for the reason the whole table exists: fxdata over-declares. Its answer
    /// depends on the palette, because an effect drawing everything through the palette still reads
    /// a slot while the palette is Default and reads none of them otherwise. Then fxdata, for the
    /// effects nobody has ported.
    /// </para>
    /// <para>
    /// What is left - an effect nobody has ported that declares nothing, which on an unreachable
    /// controller is every effect - is the one case the two callers want answered differently, and
    /// they are right to. The editor shows one box, because a control that does nothing is worse
    /// than a missing one. The card shows two swatches, because it describes rather than offers,
    /// and a description that leaves out a color the house is about to draw is worse than one that
    /// shows a color it will not.
    /// </para>
    /// </remarks>
    private static IReadOnlyList<int> SlotsRead(
        string? effectName,
        EffectMetadata declared,
        int? palette,
        IReadOnlyList<int> whenNothingIsKnown)
    {
        if (EffectUses.For(effectName) is { } known)
        {
            return known.SlotsFor(palette);
        }

        return declared.Declared
            ? [.. declared.UsedSlots.Select(n => n - 1)]
            : whenNothingIsKnown;
    }

    private static string Spell(string label) => label switch
    {
        "Bg" => "Background",
        "Fx" => "Effect",
        "L" => "Left",
        "R" => "Right",
        "1" => "Color 1",
        "2" => "Color 2",
        "3" => "Color 3",
        _ => label,
    };

    /// <summary>
    /// What the preview strip draws: the selected segment, exactly as the rest of the panel has it.
    /// </summary>
    /// <remarks>
    /// The same source as the swatches and the pickers, rather than a second copy assembled from
    /// them. Two descriptions of one segment drift, and the one that drifts is always the one being
    /// looked at.
    /// </remarks>
    public WledSegment? PreviewSegment =>
        SelectedSegment is { } segment ? WholeSegmentFor(segment) : null;

    /// <summary>
    /// How long the run is, from the layout rather than from the controller.
    /// </summary>
    /// <remarks>
    /// Length is part of the effect and not just the width it is drawn at: Chase fits a fixed number
    /// of groups into whatever it is given, and a comet's tail is a proportion of the run. The
    /// controller's own idea of it can also be stale - recalling a preset saved with other bounds
    /// resizes its segment table - and the layout is the thing that gets corrected.
    /// </remarks>
    public int PreviewLedCount => SelectedSegment?.Count ?? 0;

    /// <summary>The effect list of the controller that drives it, since effects resolve by name.</summary>
    public IReadOnlyList<string>? PreviewEffectNames =>
        SelectedSegment?.ControllerKey is { } key ? EffectNames.GetValueOrDefault(key) : null;

    /// <summary>
    /// The gradient the segment's palette resolves to on its own controller.
    /// </summary>
    /// <remarks>
    /// Withheld from the stand-in for an effect that reads no palette. The stand-in has nothing to
    /// draw but the palette, and drawing it for Freqwave - which builds a hue out of whatever
    /// frequency it is hearing and reads neither the palette nor the color slots - put the chosen
    /// gradient on screen directly under a line saying the effect does not use one. An effect the
    /// engine knows is given it either way, since one that ignores the palette ignores it in the
    /// drawing too.
    /// </remarks>
    public WledPalette? PreviewPalette
    {
        get
        {
            if (KnownUse is null && !SegmentUsesPalette)
            {
                return null;
            }

            return SelectedSegment?.ControllerKey is { } key &&
                   PreviewSegment?.Palette is { } id && id > 0
                ? Palettes?.GetValueOrDefault(key)?.GetValueOrDefault(id)
                : null;
        }
    }

    /// <summary>All of that controller's gradients, since each segment of a split can be on its own.</summary>
    public IReadOnlyDictionary<int, WledPalette>? PreviewPalettes => PalettesOn(SelectedSegment?.ControllerKey);

    /// <summary>The stretch being played in the editor, shared by the bars that show parts of it.</summary>
    public StretchRun PreviewRun { get; } = new();

    /// <summary>Its controller's frame rate, which decides how long a trail looks.</summary>
    public ControllerTiming? PreviewTiming =>
        SelectedSegment?.ControllerKey is { } key ? FrameTimes?.GetValueOrDefault(key) : null;

    /// <summary>
    /// Said only when the strip is not the effect itself, which is the case for 69 of the 187.
    /// </summary>
    /// <remarks>
    /// An effect the engine does not have - a fork's own, or a usermod's - still has known colors
    /// and unknown movement, so the strip slides its
    /// palette along - a family resemblance to most WLED effects and an impersonation of none of
    /// them. Worth one line, because a preview that is lying is worse than no preview, and the
    /// difference is not visible from the picture.
    /// </remarks>
    /// <summary>What the strip is, said once beside it.</summary>
    /// <remarks>
    /// The length is worth saying because it is what the effect is drawn at - Halloween Eyes over
    /// 308 LEDs is two small eyes, and over 20 it is most of the run.
    /// </remarks>
    public string SegmentPreviewCaption => SelectedSegment is { Count: > 0 } segment
        ? $"The {segment.Count} LEDs, as they are this instant. " +
          "LED 1 is the end its effects start from. The stretch's brightness and the house switch are left out."
        : string.Empty;

    public string SegmentPreviewNote
    {
        get
        {
            // First, and said whichever way the answer goes. That this effect follows sound is a
            // fact about the effect and worth knowing before anything else: with none reaching the
            // controller it is not approximated badly, it is a run that stays exactly as dark as it
            // was, and with sound it is the one thing on this panel the sliders and the palette do
            // not decide.
            if (ChosenEffect.IsAudioReactive)
            {
                return SegmentNeedsSoundItHasNot
                    ? "This effect follows sound, and this controller reports none coming in, " +
                      "so the house would stay as it is."
                    : "This effect follows sound, so what the stretch does depends on what the " +
                      "controller can hear rather than on anything here.";
            }

            if (KnownUse is not null)
            {
                return string.Empty;
            }

            // Said as what the strip is rather than as what the app is not. "The app cannot run
            // this effect" was true and useless: it is about this program rather than about the
            // house, and it sat over a strip full of color, which reads as the effect running.
            return PreviewPalette is not null
                ? "These are the colors it draws from, held still. What it does with them only " +
                  "shows on the house."
                : "Nothing to show: this effect takes its colors from neither the palette nor the " +
                  "boxes above. It only shows on the house.";
        }
    }

    /// <summary>
    /// True for an effect driven by sound on a controller with none reaching it.
    /// </summary>
    /// <remarks>
    /// Two dozen of the effects offered here read a microphone or a UDP audio feed. The Gledopto
    /// boxes have neither - their I2S pins are the firmware's defaults with nothing wired to them,
    /// so the usermod reports its source quiet and its gain pinned - and every one of those two
    /// dozen leaves the run exactly as dark as the moment before it was picked, which reads as the
    /// app failing to send rather than as the effect having nothing to say.
    /// <para>
    /// Said rather than hidden, because sound is a setting and not a fact about the hardware: a box
    /// with no microphone starts answering the moment another one on the network begins
    /// broadcasting what it hears.
    /// </para>
    /// <para>
    /// The same question the list asks, so the two cannot disagree. It used to read the controller's
    /// live report instead, which on a board with floating microphone pins meant the warning came
    /// and went by itself while the effect sat there doing nothing either way.
    /// </para>
    /// </remarks>
    private bool SegmentNeedsSoundItHasNot =>
        ChosenEffect.IsAudioReactive && !HasSound(SelectedSegment?.ControllerKey);

    /// <summary>True for an effect that follows sound, which is the only one offered a tune.</summary>
    public bool SegmentFollowsSound => ChosenEffect.IsAudioReactive;

    /// <summary>
    /// Plays invented music at the controller so a sound-reactive effect has something to react to.
    /// </summary>
    /// <remarks>
    /// Not a simulation of the effect - the effect itself, on the house, running on the controller
    /// the way it always does. WLED's AudioReactive usermod can take its audio from the network
    /// instead of from a microphone, so a controller with no microphone will follow whatever is
    /// sent to it, and what is sent is <see cref="SyntheticAudio"/>: a kick, a bass line and a hat.
    /// <para>
    /// The alternative was to port two dozen effects into the preview strip, which cannot be
    /// checked: a port written from reading the firmware has nothing to be measured against on a
    /// house that cannot make a sound. This way the answer comes from the hardware, which is the
    /// only place it was ever going to be right.
    /// </para>
    /// </remarks>
    [ObservableProperty] private bool _simulateSound;

    /// <summary>What the controller's sync was set to before the music started, to put it back.</summary>
    private int _soundSyncBefore;

    private CancellationTokenSource? _music;

    partial void OnSimulateSoundChanged(bool value)
    {
        if (value)
        {
            Dispatcher.UIThread.Post(async void () => await StartMusicAsync());
        }
        else
        {
            Dispatcher.UIThread.Post(async void () => await StopMusicAsync());
        }
    }

    private async Task StartMusicAsync()
    {
        if (SegmentController is not { } device || _music is not null)
        {
            return;
        }

        var stopping = new CancellationTokenSource();
        _music = stopping;

        try
        {
            var config = new WledConfigClient(device.Host);
            _soundSyncBefore = await config.SetSoundSyncAsync(receive: true, stopping.Token);

            Status = MasterOn
                ? $"Playing music to {device.DisplayName}. Watch the house."
                : $"Playing music to {device.DisplayName}. Switch the house on to see it.";

            using var player = new WledAudioSync(device.Host);
            await player.PlayAsync(cancellationToken: stopping.Token);
        }
        catch (Exception ex) when (ex is WledException or HttpRequestException or TaskCanceledException
                                      or OperationCanceledException)
        {
            if (!stopping.IsCancellationRequested)
            {
                Status = $"Could not send sound to {device.DisplayName}. {ex.Message}";
                SimulateSound = false;
            }
        }
    }

    /// <summary>
    /// Stops the music and puts the controller's sync setting back.
    /// </summary>
    /// <remarks>
    /// Called when the box is unticked, when a different run is opened and when the editor closes,
    /// because a controller left listening is a setting somebody did not choose and would have no
    /// reason to look for.
    /// </remarks>
    public async Task StopMusicAsync()
    {
        if (_music is not { } stopping)
        {
            return;
        }

        _music = null;
        await stopping.CancelAsync();
        stopping.Dispose();

        if (SegmentController is not { } device)
        {
            return;
        }

        try
        {
            await new WledConfigClient(device.Host).SetSoundSyncAsync(_soundSyncBefore == 2);
        }
        catch (Exception ex) when (ex is WledException or HttpRequestException or TaskCanceledException)
        {
            Status = $"{device.DisplayName} is still set to listen for sound over the network.";
        }
    }

    private void RefreshPreview()
    {
        OnPropertyChanged(nameof(PreviewSegment));
        OnPropertyChanged(nameof(PreviewLedCount));
        OnPropertyChanged(nameof(PreviewEffectNames));
        OnPropertyChanged(nameof(PreviewPalette));
        OnPropertyChanged(nameof(PreviewTiming));
        OnPropertyChanged(nameof(PreviewPalettes));
        OnPropertyChanged(nameof(SegmentPreviewNote));
        OnPropertyChanged(nameof(SegmentPreviewCaption));
    }

    /// <summary>
    /// Whether the five things the segment editor can change have changed.
    /// </summary>
    /// <remarks>
    /// Deliberately not a comparison of the whole segment. The reported one carries bounds, a
    /// length and a power state that the editor never touches and that a controller can revise
    /// under it, and any of those moving would read as an edit that nobody made.
    /// </remarks>
    private static bool Differs(WledSegment before, WledSegment? after)
    {
        if (after is null)
        {
            return false;
        }

        return before.Effect != after.Effect
            || before.Palette != after.Palette
            || before.Speed != after.Speed
            || before.Intensity != after.Intensity
            || !SameColors(before.Colors, after.Colors);
    }

    private static bool SameColors(int[]?[]? before, int[]?[]? after)
    {
        if (before is null || after is null)
        {
            return ReferenceEquals(before, after);
        }

        if (before.Length != after.Length)
        {
            return false;
        }

        for (int i = 0; i < before.Length; i++)
        {
            if (before[i] is not { } was || after[i] is not { } now)
            {
                // One slot said nothing and the other did, which is itself a change.
                if (before[i] is not null || after[i] is not null)
                {
                    return false;
                }

                continue;
            }

            if (!was.SequenceEqual(now))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// What the controls in the editor are set to: the stretch's own segment, or the one chosen from
    /// several.
    /// </summary>
    /// <remarks>
    /// Under a pattern or a split the stretch's own number on the controller is only a dark floor,
    /// and reading that opened the effect picker on an effect nobody chose.
    /// </remarks>
    private WledSegment? LiveSegmentFor(Segment segment)
    {
        if (!ReferenceEquals(segment, SelectedSegment) || OpenEntry is not { } entry)
        {
            return WholeSegmentFor(segment);
        }

        Appearance wearing = Project.Wearing(entry);

        Appearance? one = wearing.Split is { Count: > 0 } split
            ? split[Math.Clamp(_splitIndex, 0, split.Count - 1)]
            : wearing.Pattern is { Count: > 0 } ? wearing : null;

        if (one is null)
        {
            return WholeSegmentFor(segment);
        }

        var wled = new WledSegment
        {
            Id = Project.WledSegmentIdFor(segment),
            Colors = [RgbColor.White.ToWledArray(), RgbColor.Black.ToWledArray(), RgbColor.Black.ToWledArray()],
        };
        SceneResolver.Apply(wled, one);
        return wled;
    }

    /// <summary>
    /// What the photo shows this stretch doing, however many segments draw it. With a scene open,
    /// that is the scene.
    /// </summary>
    private WledSegment? WholeSegmentFor(Segment segment)
    {
        int segmentId = Project.WledSegmentIdFor(segment);

        if (segment.ControllerKey is not { } key)
        {
            return DeviceFor(segment)?.State?.Segments?.FirstOrDefault(x => x.Id == segmentId);
        }

        // Straight from the scene when it takes several. With the lights following along the photo
        // is drawn from what the controller reports, which is a moment behind what was just asked.
        if (SelectedScene?.Scene is { } scene &&
            scene.Segments.TryGetValue(segment.Id, out SceneEntry? entry) &&
            Project.Wearing(entry) is { Split.Count: > 0 } or { Pattern.Count: > 0 })
        {
            return SceneResolver.ResolveFor(Project, scene, key).Segments?.FirstOrDefault(x => x.Id == segmentId);
        }

        IReadOnlyList<WledSegment>? reported = DisplayStates.GetValueOrDefault(key)?.Segments;

        return reported?.FirstOrDefault(x => x.Id == segmentId) is { } wled
            ? SceneResolver.WithLayers(Project, segment, wled, reported)
            : null;
    }
    /// <summary>
    /// Opens the color picker, and redraws the effect stamps once it has closed.
    /// </summary>
    /// <remarks>
    /// Afterwards rather than while, because the picker applies as it is dragged and 187 stamps per
    /// drag would be hundreds of them a second. A dialog closing is the one moment the color is
    /// settled.
    /// </remarks>
    private async Task PickColorAsync(SegmentColorSlot slot)
    {
        if (ShowColorPicker is not { } show)
        {
            return;
        }

        await show(slot);

        RefreshEffectThumbnails();
    }

    /// <summary>Sends one color slot, which is the only thing a swatch changes.</summary>
    private void SetSegmentColor(int slot, Color color)
    {
        if (_suppressPush || SelectedSegment is not { } segment)
        {
            return;
        }

        var rgb = new RgbColor(color.R, color.G, color.B);

        Send(
            DeviceFor(segment),
            WledState.ForSegment(
                Project.WledSegmentIdFor(segment), seg => seg.SetColorSlot(slot, rgb)));

        RefreshOwnColorSwatches(slot, rgb);
    }

    /// <summary>
    /// Redraws the swatches of the palettes that are made out of the segment's own colors.
    /// <para>
    /// They are built once, when the pickers are filled for a segment, and nothing filled them
    /// again when a color box changed - so "My two colors" went on showing the two colors it had
    /// when the editor opened. That is worse than no swatch: the row is a recipe, and the swatch is
    /// the only thing that says what the recipe currently comes out as.
    /// </para>
    /// <para>
    /// The color that was just set is passed in rather than read back, because the controller has
    /// not echoed it yet and reading in that window would redraw the swatch with the old color.
    /// </para>
    /// </summary>
    private void RefreshOwnColorSwatches(int changedSlot, RgbColor changed)
    {
        if (SelectedSegment is not { } segment
            || PalettesOn(segment.ControllerKey) is not { } gradients)
        {
            return;
        }

        WledSegment? shown = LiveSegmentFor(segment);

        RgbColor slot(int i) => i == changedSlot
            ? changed
            : shown?.Colors is { } c && i < c.Length ? RgbColor.FromWledArray(c[i]) : RgbColor.Black;

        bool suppressed = _suppressPush;
        _suppressPush = true;

        try
        {
            for (int at = 0; at < SegmentPalettes.Count; at++)
            {
                PaletteOption row = SegmentPalettes[at];

                if (!row.FromOwnColors || !gradients.TryGetValue(row.Id, out WledPalette? found))
                {
                    continue;
                }

                PaletteOption redrawn = row with
                {
                    Gradient = GradientOf(found, slot(0), slot(1), slot(2)),
                };

                bool wasChosen = ReferenceEquals(SegmentPaletteChoice, row);
                SegmentPalettes[at] = redrawn;

                // Replacing an item drops the ComboBox's selection, so it goes back on the row that
                // replaced it - the same dance RenameDefaultPalette does, and for the same reason.
                if (wasChosen)
                {
                    SegmentPaletteChoice = redrawn;
                }

                if (ReferenceEquals(_paletteBefore, row))
                {
                    _paletteBefore = redrawn;
                }
            }
        }
        finally
        {
            _suppressPush = suppressed;
        }
    }

    partial void OnSegmentEffectChoiceChanged(PickerOption? value)
    {
        RefreshEffectCapabilities();

        // Default is not one palette: for most effects it hands over the color boxes, and for the
        // seventeen that read no slot the effect supplies its own. So the row's name belongs to the
        // effect rather than to the list, and moves with it.
        RenameDefaultPalette();

        if (_suppressPush || value is null || SelectedSegment is not { } segment)
        {
            return;
        }

        // The effect's own settings go with it, which is what WLED's UI does and what this did not.
        // An effect arrives carrying whatever the last one was set to otherwise: Palette declares
        // Animate Shift on, and without that it lays its gradient down and never moves it, so the
        // same effect looked like two different things depending on which app had picked it.
        EffectMetadata picked = SegmentController?.Device.MetadataFor(value.Id)
            ?? EffectMetadata.Unknown;

        Send(
            DeviceFor(segment),
            WledState.ForSegment(Project.WledSegmentIdFor(segment), seg =>
            {
                seg.Effect = value.Id;
                Wanted(picked, seg);
            }));

        ShowDefaults(picked);
    }

    /// <summary>Puts an effect's declared defaults onto the segment being sent.</summary>
    private static void Wanted(EffectMetadata effect, WledSegment seg)
    {
        foreach ((string control, int value) in effect.Defaults)
        {
            byte held = (byte)Math.Clamp(value, 0, 255);

            switch (control)
            {
                case "sx": seg.Speed = held; break;
                case "ix": seg.Intensity = held; break;
                case "c1": seg.Custom1 = held; break;
                case "c2": seg.Custom2 = held; break;
                case "c3": seg.Custom3 = held; break;
                case "o1": seg.Option1 = value != 0; break;
                case "o2": seg.Option2 = value != 0; break;
                case "o3": seg.Option3 = value != 0; break;
            }
        }
    }

    /// <summary>
    /// Moves the controls to match what was just sent, rather than waiting to be told.
    /// </summary>
    /// <remarks>
    /// The sliders read from what the segment reports, and the report does not catch up for as long
    /// as it takes the controller to answer. Leaving them where they were for that beat is the
    /// shape of the bug that had the palette picker reverting, so they are moved here and the push
    /// suppressed - this is the controller being told, not a second instruction to it.
    /// </remarks>
    private void ShowDefaults(EffectMetadata effect)
    {
        if (effect.Defaults.Count == 0)
        {
            return;
        }

        bool suppressed = _suppressPush;
        _suppressPush = true;

        try
        {
            foreach ((string control, int value) in effect.Defaults)
            {
                switch (control)
                {
                    case "sx": SegmentSpeed = value; break;
                    case "ix": SegmentIntensity = value; break;
                }
            }
        }
        finally
        {
            _suppressPush = suppressed;
        }
    }

    /// <summary>The last row that was a real palette, to go back to if another kind leads nowhere.</summary>
    private PaletteOption? _paletteBefore;

    partial void OnSegmentPaletteChoiceChanged(PaletteOption? value)
    {
        // Which color slots are read depends on it: on Default the palette IS the slots, and on
        // anything else those slots go quiet.
        RefreshEffectCapabilities();
        OnPropertyChanged(nameof(SegmentPaletteIsCustom));

        if (_suppressPush || value is null || SelectedSegment is not { } segment)
        {
            return;
        }

        // Two of the rows are not palettes. One is held by the other controller and has to be
        // written here before it means anything; the other is an invitation to make one. Neither is
        // an id to send, so both are handled and the picker is put back where it was.
        if (value.Kind is PaletteKind.Elsewhere or PaletteKind.Create)
        {
            PaletteOption? back = _paletteBefore;

            Dispatcher.UIThread.Post(async void () => await TakeOnAsync(value, back));
            return;
        }

        _paletteBefore = value;

        // Every stamp in the effect list is drawn against this segment's palette, so until they are
        // drawn again the whole list is a picture of the palette that was just replaced. All 187 of
        // them cost about an eighth of a second, which is a fair price once per palette picked.
        RefreshEffectThumbnails();

        Send(
            DeviceFor(segment),
            WledState.ForSegment(Project.WledSegmentIdFor(segment), seg => seg.Palette = value.Id));
    }

    /// <summary>
    /// A house palette has been saved in the editor: any controller holding the colours it had
    /// before is given the new ones in the same place, so every preset there already pointing at it
    /// shows the change.
    /// </summary>
    /// <remarks>
    /// Only those. A controller that has never been given it gets it the first time something there
    /// uses it, which is the only time it is needed - writing it everywhere now would spend flash
    /// and slots on boxes that may never show it.
    /// </remarks>
    public async Task PaletteSavedAsync(HousePalette palette, IReadOnlyList<PaletteStop>? was)
    {
        ArgumentNullException.ThrowIfNull(palette);

        if (was is not null && !HousePalettes.Same(was, palette.Gradient))
        {
            foreach (DeviceViewModel device in Devices.Where(d => d.DeviceKey is not null))
            {
                await HousePalettes.ReplaceAsync(device.Host, was, palette, await FilesOnAsync(device));
            }
        }

        HasUnsavedChanges = true;
        RebuildPaletteGradients();
    }

    /// <summary>
    /// "Make a new palette": opens the editor, and wears the palette it made, if it made one.
    /// </summary>
    /// <remarks>
    /// Otherwise the picker goes back to the palette it was on rather than being left on a row that
    /// means nothing.
    /// </remarks>
    private async Task TakeOnAsync(PaletteOption asked, PaletteOption? back)
    {
        if (SegmentController is not { } device || SelectedSegment is not { } segment)
        {
            return;
        }

        int? landed = null;
        HashSet<int> before = [.. Project.Palettes.Select(p => p.Id)];

        if (asked.Kind == PaletteKind.Create && ShowPaletteEditor is { } show && await show(device))
        {
            AfterProjectChanged("Palettes changed. Save to keep them in the house.");

            landed = Project.Palettes.Select(p => p.Id).LastOrDefault(id => !before.Contains(id)) is var made and > 0
                ? made
                : null;
        }

        RebuildPaletteGradients();

        _suppressPush = true;
        try
        {
            RefreshSegmentPickers(segment);
        }
        finally
        {
            _suppressPush = false;
        }

        PaletteOption? pick = landed is { } id
            ? SegmentPalettes.FirstOrDefault(o => o.Id == id)
            : back;

        if (pick is not null)
        {
            SegmentPaletteChoice = pick;
        }
    }

    /// <summary>
    /// Whether the panel is holding something behind a button.
    /// </summary>
    /// <remarks>
    /// Only the changes held because Sync is off. The ones waiting for the house to be switched on
    /// are not pending in this sense - nothing has to be pressed for them - so a banner offering to
    /// send them would be offering to do something that is going to happen anyway.
    /// </remarks>
    public bool HasPendingChanges => _hasPendingChanges;

    private bool _hasPendingChanges;

    /// <summary>
    /// True when the app is showing something the house is not.
    /// </summary>
    /// <remarks>
    /// The one fact worth a banner, and it has two sources that used to be explained separately:
    /// edits held back because Sync is off, and a scene opened but not applied. To the reader they
    /// are the same thing - what is on screen is not what is outside - so they get one sentence,
    /// and Sync is the one control that resolves either.
    /// </remarks>
    public bool AppOnly => Previewing || HasPendingChanges;

    /// <summary>What the banner says, naming the scene when there is one to name.</summary>
    public string AppOnlyNotice => SelectedScene is { Name: { } named }
        ? $"You are working on {named} in the app. The house is still showing something else."
        : "You are working in the app. The house is still showing something else.";

    private void RefreshAppOnly()
    {
        OnPropertyChanged(nameof(AppOnly));
        OnPropertyChanged(nameof(ShowOnTheHouseLabel));
        OnPropertyChanged(nameof(AppOnlyNotice));

        // The line in the panel reads the same fact, so it moves with it rather than being worked
        // out again somewhere else and disagreeing.
        OnPropertyChanged(nameof(SceneState));
    }

    /// <summary>
    /// What Sync is doing, said about changes rather than about the house.
    /// </summary>
    /// <remarks>
    /// "The lights are following along" claimed the house matched what was on screen, and it does
    /// not: opening a scene shows it on the photo without applying it, so the strip over the photo
    /// said the house was still showing something else while this said it was keeping up. The two
    /// were about different things and only one of them said which. Sync governs edits - whether
    /// changing a color reaches the hardware now or waits to be sent - and nothing else.
    /// </remarks>
    /// <summary>
    /// What the sync switch says while it is on, which depends on whether the house can show
    /// anything at all.
    /// </summary>
    /// <remarks>
    /// "Changes show on the house as you make them" is a promise the house cannot keep while it is
    /// switched off, and the switch saying so sat a few centimetres from another switch saying the
    /// lights were off. Two true sentences that read as a contradiction are worse than one.
    /// <para>
    /// This one is a promise the app does keep, because the edits wait in <see cref="_darkPatches"/>
    /// and go out with the power. It says "show" rather than anything about reaching the controller:
    /// where the bytes are sitting is not a fact anybody needs.
    /// </para>
    /// </remarks>
    public string SyncOnLabel => MasterOn
        ? "Changes show on the house as you make them"
        : "Changes show when you switch the house on";

    partial void OnLiveSyncChanged(bool value)
    {
        OnPropertyChanged(nameof(SyncOnLabel));

        if (!value)
        {
            Status = "Sync is off. Colors and presets land on the photo; the lights wait to be sent.";
            return;
        }

        // Ticking it is how the house is made to match, so it has to reconcile both halves of the
        // difference: the edits held back while it was off, and a scene opened but not applied.
        // Those were two mechanisms with two buttons and one question between them.
        Dispatcher.UIThread.Post(async void () =>
        {
            await SendPendingAsync();

            if (Previewing)
            {
                ApplyScene();
            }
        });
    }

    /// <summary>
    /// Sends the chosen color to whatever is selected, or to every run when nothing is.
    /// <para>
    /// Posted rather than applied, so dragging round a color wheel is merged and paced before it
    /// reaches the hardware.
    /// </para>
    /// </summary>
    /// <summary>The picked color as a brush, for the swatch that opens the picker.</summary>
    public IBrush PickedBrush => new SolidColorBrush(PickedColor);

    partial void OnPickedColorChanged(Color value)
    {
        OnPropertyChanged(nameof(PickedBrush));

        if (_suppressPush)
        {
            return;
        }

        var color = new RgbColor(value.R, value.G, value.B);

        if (SelectedSegment is { } segment)
        {
            Send(
                DeviceFor(segment),
                WledState.ForSegment(Project.WledSegmentIdFor(segment), seg => seg.PrimaryColor = color));
            return;
        }

        foreach (Segment each in Project.Segments)
        {
            Send(
                DeviceFor(each),
                WledState.ForSegment(Project.WledSegmentIdFor(each), seg => seg.PrimaryColor = color));
        }
    }

    partial void OnPhotoBytesChanged(byte[]? value)
    {
        if (value is { Length: > 0 })
        {
            HasUnsavedChanges = true;
        }
    }

    /// <summary>Called when a run is clicked on the photo.</summary>
    public void PickSegment(Segment segment) => _ = PickSegmentAsync(segment);

    /// <summary>
    /// Opens one segment for editing and puts it back if the editing is cancelled.
    /// </summary>
    /// <remarks>
    /// The editing itself is live, exactly as it was: Sync means the same thing in here as
    /// everywhere else, so what is being changed can be seen on the house while it is changed. That
    /// is the whole point of the panel and a dialog is no reason to give it up. Cancel therefore
    /// undoes rather than declines - it sends the segment back to what it was when the dialog
    /// opened.
    /// <para>
    /// Only the five things the editor can change are put back. Sending the whole reported segment
    /// would also send its bounds, and bounds that came from a controller mid-preset are not
    /// something to write back on the way out of a color picker.
    /// </para>
    /// </remarks>
    public async Task PickSegmentAsync(Segment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);

        SelectedSegment = segment;

        if (ShowSegmentEditor is not { } show)
        {
            return;
        }

        // Editing always means editing a scene. With none open, a click on the photo picks the
        // segment and says how to get one, rather than opening an editor on the bare house.
        if (Mode == AppMode.Design && SelectedScene is null)
        {
            Status = $"Pick a scene to change {segment.Name} in, or make a new one.";
            return;
        }

        if (Mode == AppMode.Design && SelectedScene?.Scene is { } running && segment.ControllerKey is { } runs &&
            PlaylistPlan.For(Project, running, runs) is { } playlist)
        {
            SelectedSegment = null;
            Status = $"{NameOf(runs)} runs the playlist '{playlist.Name}' in this scene. " +
                     $"Choose \"Show these effects\" there to change {segment.Name}.";
            return;
        }

        WledSegment? before = LiveSegmentFor(segment)?.Clone();

        // What the open scene said about this segment, and whether anything was waiting to be
        // saved, so Cancel can put back the scene itself and not only the lights. Copied, because
        // every edit is absorbed into the entry in place.
        Scene? scene = SelectedScene?.Scene;
        SceneEntry? entryBefore = scene?.Segments.GetValueOrDefault(segment.Id) is { } held
            ? CopyOf(held)
            : null;
        bool wasUnsaved = HasUnsavedChanges;
        bool wasEdited = SceneEdited;
        string[] listedBefore = [.. _editedScenes];
        LooksAsTheyWere looksBefore = RememberLooks();

        bool saved = await show();

        if (!saved && scene is not null && ReferenceEquals(SelectedScene?.Scene, scene))
        {
            PutLooksBack(looksBefore);
            PutTheSceneBack(segment, scene, entryBefore, wasUnsaved, wasEdited, listedBefore);
            SelectedSegment = null;
            return;
        }

        // Nothing to put back when nothing was touched, which is most of the time: the dialog gets
        // opened to look at a segment as often as to change one, and a Cancel that writes the
        // segment's own settings back over themselves is a patch to a controller for no reason.
        if (!saved && before is not null && Differs(before, LiveSegmentFor(segment)))
        {
            Send(
                DeviceFor(segment),
                WledState.ForSegment(Project.WledSegmentIdFor(segment), seg =>
                {
                    seg.Effect = before.Effect;
                    seg.Palette = before.Palette;
                    seg.Speed = before.Speed;
                    seg.Intensity = before.Intensity;
                    seg.Colors = before.Colors;
                }));

            Status = $"'{segment.Name}' left as it was.";
        }

        // Closed either way, so the panel goes back to the list. This is what the "Back to the whole
        // house" button used to be for.
        SelectedSegment = null;
    }

    /// <summary>
    /// Cancel on the segment editor, with a scene open: the scene goes back to what it said when
    /// the editor opened, and so do the markers saying it was changed.
    /// </summary>
    /// <remarks>
    /// Cancel used to put things back by sending the old settings as a fresh edit. The scene took
    /// that edit like any other, so ticking Cool, unticking it and pressing Cancel left the scene
    /// marked changed and the app asking to save something identical to what the controllers
    /// already had. It also only sent the effect, palette, speed, intensity and colors, so a tick
    /// box or one of the extra sliders was not put back at all.
    /// <para>
    /// The unsaved marker goes only if it was not already up and nothing else now differs from
    /// what the controllers hold - a palette changed from inside the editor is still a change, and
    /// Cancel here is about the scene and the looks.
    /// </para>
    /// <para>
    /// Re-opening the scene redraws the photo from it, and with the lights following along puts
    /// it back on the house as well - so the house is undone by the same step as the scene.
    /// </para>
    /// </remarks>
    private void PutTheSceneBack(
        Segment segment, Scene scene, SceneEntry? entryBefore, bool wasUnsaved, bool wasEdited, string[] listedBefore)
    {
        if (entryBefore is null)
        {
            scene.Segments.Remove(segment.Id);
        }
        else
        {
            scene.Segments[segment.Id] = entryBefore;
        }

        OnSelectedSceneChanged(SelectedScene);

        SceneEdited = wasEdited;
        _editedScenes.Clear();
        _editedScenes.UnionWith(listedBefore);

        if (!wasUnsaved && HasUnsavedChanges && UnsavedLines().Count == 0)
        {
            HasUnsavedChanges = false;
        }

        Status = $"'{segment.Name}' left as it was in {scene.Name}.";
    }

    private static SceneEntry CopyOf(SceneEntry entry)
    {
        var copy = new SceneEntry { LookId = entry.LookId };
        entry.CopyTo(copy);
        return copy;
    }

    partial void OnIsDrawingSegmentChanged(bool value) => OnPropertyChanged(nameof(PhotoHint));

    partial void OnSelectedSegmentChanged(Segment? value)
    {
        _splitIndex = 0;
        RefreshSegmentLit();
        OnPropertyChanged(nameof(PhotoHint));
        OnPropertyChanged(nameof(SelectedSegmentNeedsDrawing));

        // The music belongs to the run that asked for it. Closing the editor sets this to null, so
        // this covers the editor closing as well as a different run being opened - and a controller
        // left listening for sound over the network is a setting nobody chose and would never think
        // to look for.
        if (SimulateSound)
        {
            SimulateSound = false;
        }

        // Keep the setup list in step with a pick made on the photo.
        SegmentRow? row = SegmentRows.FirstOrDefault(r => ReferenceEquals(r.Segment, value));
        if (!ReferenceEquals(row, _selectedRow))
        {
            _selectedRow = row;
            OnPropertyChanged(nameof(SelectedRow));
        }

        // Before the pickers are filled, not after. Which color boxes an effect gets is asked of
        // the controller - its effect list, its metadata, and the port that matches the name it
        // reports - so filling them while this still pointed at the previous segment's controller,
        // or at nothing, meant every effect looked like one nothing was known about: one box called
        // "Color", whatever the effect actually reads.
        _suppressPush = true;
        try
        {
            SegmentController = value is null ? null : DeviceFor(value);
        }
        finally
        {
            _suppressPush = false;
        }

        _choosingLook = false;

        RefreshSegmentPickers(value);

        _suppressPush = true;
        try
        {
            FixtureChoice = value is null
                ? null
                : FixtureStyles.FirstOrDefault(f => f.Style == value.Fixture.Style);
        }
        finally
        {
            _suppressPush = false;
        }
    }

    partial void OnFixtureChoiceChanged(FixtureChoice? value)
    {
        if (_suppressPush || value is null || SelectedSegment is not { } segment)
        {
            return;
        }

        segment.Fixture.Style = value.Style;
        Status = value.Description;
    }

    /// <summary>Moves the selected run onto a different controller.</summary>
    partial void OnSegmentControllerChanged(DeviceViewModel? value)
    {
        if (_suppressPush || SelectedSegment is not { } segment || value?.DeviceKey is not { } key)
        {
            return;
        }

        if (string.Equals(segment.ControllerKey, key, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        string? from = segment.ControllerKey;
        segment.ControllerKey = key;

        // Its old address range means nothing on the new controller, and the output it was plugged
        // into does not exist there either.
        segment.SegmentId = null;
        segment.Output = 1;

        Project.Reflow(key);

        if (from is not null)
        {
            Project.Reflow(from);
        }

        AfterProjectChanged($"Moved '{segment.Name}' to {value.DisplayName}.");
    }

    partial void OnSelectedDeviceChanged(DeviceViewModel? value)
    {
        ControllerNameEdit = value?.DisplayName ?? string.Empty;

        // Read rather than written, so opening a controller's card does not count as answering for
        // it. Until somebody ticks the box it shows the live reading and stays unstored.
        _readingController = true;
        try
        {
            ControllerHasSound = HasSound(value?.DeviceKey);
        }
        finally
        {
            _readingController = false;
        }

        OnPropertyChanged(nameof(ControllerSoundNote));
    }

    /// <summary>True while the controller card is being filled in, so filling it is not an answer.</summary>
    private bool _readingController;

    /// <summary>
    /// Whether the selected controller has sound reaching it, as the person setting it up says.
    /// </summary>
    /// <remarks>
    /// Asked rather than detected, because it cannot be detected: a microphone in a quiet street
    /// and no microphone at all both report quiet. See <see cref="HasSound"/>.
    /// </remarks>
    [ObservableProperty] private bool _controllerHasSound;

    partial void OnControllerHasSoundChanged(bool value)
    {
        OnPropertyChanged(nameof(ControllerSoundNote));

        if (_readingController || SelectedDevice is not { DeviceKey: { } key } device)
        {
            return;
        }

        Project.RegisterController(key, device.Host, device.Info?.MdnsHostName, null).HasSound = value;

        OnPropertyChanged(nameof(Project));
        HasUnsavedChanges = true;

        // The effect list is 24 names longer or shorter from here on, so whatever is open has to be
        // refilled rather than left showing the list from before the answer.
        RefreshSegmentPickers(SelectedSegment);

        Status = value
            ? $"{device.DisplayName} can hear. Its sound-driven effects are in the list. Save to keep it."
            : $"{device.DisplayName} has no sound, so its 24 sound-driven effects are out of the " +
              "list. Save to keep it.";
    }

    /// <summary>What the controller itself says about sound, beside the box somebody ticks.</summary>
    /// <remarks>
    /// Worth showing because it is the one part of this the app does know, and because it catches
    /// the case the box cannot: a microphone that is wired up and not working looks exactly like a
    /// quiet street, and seeing "nothing reaching it" while the box is ticked is the only hint
    /// anybody gets.
    /// </remarks>
    public string ControllerSoundNote =>
        SelectedDevice?.Info?.Sound is not { } sound ? string.Empty
        : sound.Source is not { Length: > 0 } source
            ? "This build has no sound support at all."
        : sound.Hearing
            ? $"Hearing something right now, through {source}."
            : $"Set up for {source}, with nothing reaching it.";

    /// <summary>
    /// Repoints the effect and palette pickers at the selected segment's controller. The lists are
    /// filled before the choices are set, because a picker that cannot satisfy its choice drops it.
    /// </summary>
    private Segment? _pickersBuiltFor;

    private void RefreshSegmentPickers(Segment? segment)
    {
        OnPropertyChanged(nameof(SelectionLabel));

        // Refilling the same segment's pickers is not the same as opening a different one, and the
        // difference decides where the values come from. Opening one has to read what it is showing.
        // Refilling - which happens whenever the palettes are read again, on a timer at startup and
        // every time the palette editor closes - must not, because with the house lit the report
        // does not agree with a change until the controller echoes it back, and reading it in that
        // window puts the picker back on the palette that was just replaced. Which is a dropdown
        // that reverts a beat after it was set, for no reason the person who set it can see.
        bool refilling = segment is not null && ReferenceEquals(segment, _pickersBuiltFor);

        int? keepEffect = refilling ? SegmentEffectChoice?.Id : null;
        // Only a real palette is kept. The two rows that are not palettes - "Make a new palette" and
        // one held by the other controller - are ids nothing answers to, and keeping one left the
        // picker sitting on "Make a new palette" after the editor closed. Choosing that row again was
        // then no change at all, so the editor never opened a second time.
        int? keepPalette = refilling && SegmentPaletteChoice is { Kind: PaletteKind.Palette } kept
            ? kept.Id
            : null;
        double? keepSpeed = refilling ? SegmentSpeed : null;
        double? keepIntensity = refilling ? SegmentIntensity : null;

        _pickersBuiltFor = segment;

        _suppressPush = true;
        try
        {
            SegmentEffects.Clear();
            SegmentPalettes.Clear();
            SegmentEffectChoice = null;
            SegmentPaletteChoice = null;

            if (segment is null || DeviceFor(segment) is not { } device)
            {
                return;
            }

            // The gradients the photo draws with, so a palette is picked by looking at it rather
            // than by remembering what "Icefire" came out like last time. The ones defined in terms
            // of the segment's own colors need those to mean anything, so they are resolved against
            // whatever the segment is set to at the moment.
            IReadOnlyDictionary<int, WledPalette>? gradients = PalettesOn(segment.ControllerKey);
            WledSegment? shown = LiveSegmentFor(segment);

            // Alphabetical, because 187 names in firmware order is a list you search rather than
            // read. The id stays whatever the controller calls it; only the order on screen moves.
            // Named rather than left to ChosenPalette, which is null right now: the choice is
            // cleared above before the lists are refilled, so every stamp in this rebuild would
            // otherwise be drawn from the report - the stale one, for as long as a change takes to
            // come back from the controller. The palette handed over is the one the picker is about
            // to settle on a few lines below.
            foreach (PickerOption option in EffectOptions(
                    device, segment, shown, keepPalette ?? shown?.Palette)
                .OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                SegmentEffects.Add(option);
            }

            RgbColor slot(int i) => shown?.Colors is { } c && i < c.Length
                ? RgbColor.FromWledArray(c[i])
                : RgbColor.Black;

            // No swatch for Default. The controller reports a real gradient for palette 0 - a
            // rainbow - and it is never drawn with: every call that lands on palette 0 comes back
            // as a color slot instead. Showing it put a rainbow beside "The effect's own colors",
            // which reads as a promise of one. The row is a name and nothing else, which is honest:
            // what it will look like is in the color boxes above, not in this list.
            IBrush? SwatchFor(int id) => id != 0 && gradients is not null &&
                gradients.TryGetValue(id, out WledPalette? found)
                    ? GradientOf(found, slot(0), slot(1), slot(2))
                    : null;

            List<PaletteOption> choices = [];

            for (int i = 0; i < device.Palettes.Count; i++)
            {
                choices.Add(new PaletteOption(i, device.Palettes[i], SwatchFor(i)));
            }

            // The house's own palettes, the same list whichever controller this run is on. Not the
            // controller's files: those are only where a house palette has been put so far, and
            // listing them by slot is what had "Custom 0" meaning a different gradient on each box,
            // with another controller's palettes tacked on the end under the same names. Kept as a
            // group after the built-ins, in the order they were made, rather than sorted in among
            // them.
            List<PaletteOption> ownMade =
            [
                .. Project.Palettes.Select(p => new PaletteOption(
                    p.Id,
                    p.Name,
                    GradientOf(new WledPalette { Stops = p.Gradient }, slot(0), slot(1), slot(2)))),
            ];

            // Two groups: the ones made out of the segment's own colors, then the gradients. The
            // first group answers to the color boxes rather than to anything in this list, which is
            // a different kind of choice and used to be hidden behind WLED's own shorthand - a
            // reader had to know that "* Colors 1&2" was an instruction rather than a palette name.
            bool OwnColors(PaletteOption o) =>
                o.Name.StartsWith("* ", StringComparison.Ordinal) ||
                string.Equals(o.Name, "Default", StringComparison.Ordinal);

            // Read as a progression - none, one, two, three, three again - rather than in the order
            // the firmware happens to number them, which puts random between "no palette" and one
            // color and makes the list look arbitrary. Anything unrecognised goes after.
            //
            // On the name the controller reported rather than on the one shown, because Default's
            // shown name depends on the effect and is settled below once the effect is known.
            static int Rank(string reported) => reported switch
            {
                "Default" => 0,
                "* Color 1" => 1,
                "* Colors 1&2" => 2,
                "* Color Gradient" => 3,
                "* Colors Only" => 4,
                "* Random Cycle" => 5,
                _ => 6,
            };

            List<PaletteOption> mine = [.. choices.Where(OwnColors)];
            List<PaletteOption> gradients2 = [.. choices.Where(o => !OwnColors(o))];

            foreach (PaletteOption option in mine
                .OrderBy(o => Rank(o.Name)).ThenBy(o => o.Id)
                .Select(o => o with { Name = PlainName(o.Name), FromOwnColors = true }))
            {
                SegmentPalettes.Add(option);
            }

            if (mine.Count > 0 && gradients2.Count > 0)
            {
                SegmentPalettes.Add(PaletteOption.Rule);
            }

            foreach (PaletteOption option in gradients2
                .OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                SegmentPalettes.Add(option);
            }

            foreach (PaletteOption option in ownMade)
            {
                SegmentPalettes.Add(option);
            }

            SegmentPalettes.Add(new PaletteOption(-2, "Make a new palette...", null)
            {
                Kind = PaletteKind.Create,
            });

            // What the photo is showing, not what the hardware is: with a scene open these differ,
            // and the panel is describing the scene.
            WledSegment? live = shown;

            if ((keepEffect ?? live?.Effect) is { } effect)
            {
                SegmentEffectChoice = SegmentEffects.FirstOrDefault(o => o.Id == effect);
            }

            // As the house means it: a controller reporting its own number for a palette it holds
            // is showing one of the house's, and that is the row to land on.
            if ((keepPalette ?? Project.PaletteFromController(segment.ControllerKey, live?.Palette)) is { } palette)
            {
                SegmentPaletteChoice = SegmentPalettes.FirstOrDefault(o => o.Id == palette);
            }

            if (!refilling && live?.Colors is { Length: > 0 })
            {
                RgbColor current = live.PrimaryColor;
                PickedColor = Color.FromRgb(current.R, current.G, current.B);
            }

            SegmentSpeed = keepSpeed ?? live?.Speed ?? 128;
            SegmentIntensity = keepIntensity ?? live?.Intensity ?? 128;
        }
        finally
        {
            _suppressPush = false;
        }

        // Asked again here as well as when the effect changes, because picking a different segment
        // can land on the same effect - and on the other controller, whose firmware need not say
        // the same thing about it.
        RefreshEffectCapabilities();

        // After the effect choice is set, since that is what decides what Default does here.
        RenameDefaultPalette();
    }

    // ---- Checking the presets -------------------------------------------------------------------

    /// <summary>
    /// Lists presets that would leave LEDs dark.
    /// <para>
    /// This used to also re-run the layout check and fill a second list beside this one. The Setup
    /// panel runs that same check continuously as lengths are typed, so all the button added there
    /// was a staler copy of what was already on screen.
    /// </para>
    /// </summary>
    [RelayCommand]
    private void Audit()
    {
        RefreshPresetGaps();

        Status = PresetGaps.Count == 0
            ? "Every preset lights every LED its controller has."
            : $"{PresetGaps.Count} preset(s) would leave LEDs dark after a length change.";
    }

    /// <summary>Re-runs the audit without saying anything about it.</summary>
    /// <remarks>
    /// Run whenever the presets are read rather than only when a button is pressed. A stale preset
    /// is not something anybody goes looking for - it is noticed when part of the house stays dark,
    /// which is months later and nowhere near the button.
    /// </remarks>
    private void RefreshPresetGaps()
    {
        PresetGaps.Clear();

        foreach (DeviceViewModel device in Devices)
        {
            if (device.DeviceKey is not { } key)
            {
                continue;
            }

            // Measured against where the house's runs on this controller end, not against every LED
            // the controller is set up to drive. North Lower's second output is configured for 30
            // LEDs that were never plugged in, and counting those had every preset there "leaving 30
            // LEDs dark" - LEDs that do not exist. The controller's own count is the fallback for
            // one with no runs described yet.
            IReadOnlyList<Segment> runs = Project.SegmentsOn(key);
            int ledCount = runs.Count > 0
                ? runs.Max(run => run.StopExclusive)
                : device.Capabilities?.LedCount ?? 0;

            foreach (PresetGap gap in PresetAudit.FindGaps(device.Device.Presets, ledCount))
            {
                var row = new PresetGapRow
                {
                    ControllerKey = key,
                    Host = device.Host,
                    ControllerName = device.DisplayName,
                    Gap = gap,
                };

                // Put back what was asked for about this preset, if anything was. The row is new;
                // the intention is not.
                if (_presetRepairs.TryGetValue((key, row.Name), out PresetRepair asked))
                {
                    row.Pending = asked;
                }

                PresetGaps.Add(row);
            }
        }

        OnPropertyChanged(nameof(HasPresetGaps));
        OnPropertyChanged(nameof(PresetGapNotice));
    }

    /// <summary>
    /// Rewrites a preset so its segments span what the runs are now, keeping its colors.
    /// </summary>
    /// <remarks>
    /// The preset is what a wall button and the phone app recall, so it is worth keeping and worth
    /// correcting rather than only warning about. Its look is carried across untouched; only the
    /// bounds move.
    /// </remarks>
    [RelayCommand]
    private void FixPreset(PresetGapRow? row)
    {
        if (row is null)
        {
            return;
        }

        row.Pending = PresetRepair.Stretch;
        _presetRepairs[(row.ControllerKey, row.Name)] = PresetRepair.Stretch;
        HasUnsavedChanges = true;
        Status = $"{row.Name} will be stretched to fit when you save.";
    }

    /// <summary>
    /// Deletes a preset that is not worth keeping.
    /// </summary>
    /// <remarks>
    /// Asked about first. A preset is the one thing on these boxes that nobody else has a copy of,
    /// and a timer or a wall button may be pointing at it.
    /// </remarks>
    [RelayCommand]
    private async Task DeletePresetAsync(PresetGapRow? row)
    {
        if (row is null || Ask is not { } ask)
        {
            return;
        }

        ConfirmResult answer = await ask(new ConfirmRequest(
            "Delete this preset?",
            $"{row.Name} would be gone from {row.ControllerName} when you next save. Anything " +
            "pointing at it — a timer, a wall button, the phone app — would stop working.",
            AcceptText: "Delete it",
            CancelText: "Keep it"));

        if (answer.Choice is not ConfirmChoice.Accept)
        {
            return;
        }

        row.Pending = PresetRepair.Delete;
        _presetRepairs[(row.ControllerKey, row.Name)] = PresetRepair.Delete;
        HasUnsavedChanges = true;
        Status = $"{row.Name} will be deleted when you save.";
    }

    /// <summary>Takes back a repair that has been asked for and not yet saved.</summary>
    [RelayCommand]
    private void LeavePreset(PresetGapRow? row)
    {
        if (row is not null)
        {
            row.Pending = PresetRepair.None;
            _presetRepairs.Remove((row.ControllerKey, row.Name));
        }
    }

    /// <summary>
    /// Carries out the preset repairs that have been asked for.
    /// </summary>
    /// <remarks>
    /// With the rest of the save, because both of these write to a controller and this app has one
    /// button for that. Afterwards the presets are read again, which is what empties the list - and
    /// reading them is also what the audit runs on, so the row goes when the trouble does rather
    /// than when the button was pressed.
    /// </remarks>
    private async Task ApplyPresetRepairsAsync()
    {
        if (_presetRepairs.Count == 0)
        {
            return;
        }

        foreach (((string key, string name), PresetRepair repair) in _presetRepairs.ToArray())
        {
            if (DeviceFor(key) is not { } device)
            {
                continue;
            }

            if (repair is PresetRepair.Delete)
            {
                await ScenePublisher.RemoveAsync(device.Host, name);

                // A scene adopted from this preset would simply put it back on the next save, which
                // is not what "delete it" can be allowed to mean.
                Scene? adopted = Project.Scenes.FirstOrDefault(scene =>
                    string.Equals(scene.Name, name, StringComparison.CurrentCultureIgnoreCase) ||
                    string.Equals(scene.PublishedAs, name, StringComparison.CurrentCultureIgnoreCase));

                if (adopted is not null)
                {
                    Project.Scenes.Remove(adopted);
                }
            }
            else if (PresetOn(device, name) is { } stale)
            {
                WledState refit = PresetAudit.BuildRefit(Project, key, stale);

                using var client = new WledClient(device.Host);
                await client.ApplyAsync(refit);
            }
        }

        _presetRepairs.Clear();

        foreach (DeviceViewModel device in Devices)
        {
            await device.Device.RefreshPresetsAsync();
        }

        RefreshPresetGaps();
        RebuildScenes();
    }

    /// <summary>That controller's copy of a preset, by name, as it stands now.</summary>
    private static WledPreset? PresetOn(DeviceViewModel device, string name) =>
        device.Device.Presets.FirstOrDefault(
            p => string.Equals(p.DisplayName, name, StringComparison.Ordinal));

    // ---- Drawing --------------------------------------------------------------------------------

    /// <summary>Jumps to the photo and starts tracing the selected run again, wherever you were.</summary>
    [RelayCommand]
    private void RedrawSegment()
    {
        if (SelectedSegment is null)
        {
            Status = "Pick a stretch first.";
            return;
        }

        ActiveTab = HouseTab;
        StartDrawingSegment();
    }

    /// <summary>
    /// Set while the next point clicked should begin a new stretch rather than continue the last.
    /// </summary>
    private bool _startsAnotherLine;

    /// <summary>Set while the next click picks which end of the line to carry on from.</summary>
    private bool _awaitingEnd;

    private bool _drawingBackwards;

    /// <summary>
    /// True while new points go on the front of the line rather than the back, so the photo can
    /// anchor the line it draws to the pointer at the end being worked on.
    /// </summary>
    public bool DrawingFromStart
    {
        get => _drawingBackwards;
        private set
        {
            if (_drawingBackwards == value)
            {
                return;
            }

            _drawingBackwards = value;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// Carries on drawing the selected run from one of its ends, as one continuous line.
    /// </summary>
    /// <remarks>
    /// These two were one command and should never have been. Both add to a line already traced,
    /// and the difference between them is the whole question: does the strip keep going, or does it
    /// stop and start somewhere else? A porch line that climbs to the peak and comes back down is
    /// one unbroken run with corners in it; the stairs are two rails with a landing between. As one
    /// button the first case got the second's gap, and the only way back was to trace it all again.
    /// <para>
    /// Which end has to be asked, because a run has two and either can be the one with more strip
    /// left on it. So the first click after this says which, and the drawing goes on from there -
    /// forwards off the last point, or backwards off the first, in which case LED 1 moves with it,
    /// because that is where the strip now begins.
    /// </para>
    /// </remarks>
    [RelayCommand]
    private void CarryOnDrawing()
    {
        if (SelectedSegment is not { HasGeometry: true })
        {
            Status = "Trace it on the photo first, then you can add to it.";
            return;
        }

        ActiveTab = HouseTab;
        _startsAnotherLine = false;
        _awaitingEnd = true;
        IsDrawingSegment = true;
        Status = $"Click the end of '{SelectedSegment.Name}' you want to carry on from.";
    }

    /// <summary>
    /// Starts a separate stretch of the selected run, with a dark gap in between.
    /// </summary>
    /// <remarks>See <see cref="CarryOnDrawing"/> for why this is a button of its own.</remarks>
    [RelayCommand]
    private void StartSeparateLine()
    {
        if (SelectedSegment is not { HasGeometry: true })
        {
            Status = "Trace it on the photo first, then you can add to it.";
            return;
        }

        ActiveTab = HouseTab;
        _awaitingEnd = false;
        DrawingFromStart = false;
        _startsAnotherLine = true;
        IsDrawingSegment = true;
        Status = $"Click where the next stretch of '{SelectedSegment.Name}' starts. " +
                 "The gap between it and the last one stays dark.";
    }

    /// <summary>
    /// Takes one point back off the selected run's line.
    /// </summary>
    /// <remarks>
    /// The way out of a wrong turn. Without it, three stray clicks meant tracing a roofline again
    /// from the beginning, which is the cost that made every other mistake expensive too.
    /// <para>
    /// Removing a point merges the two stretches either side of it into one, and that merged
    /// stretch is a gap if either of them was: deleting the first point of a separate line must not
    /// quietly join it to the line before.
    /// </para>
    /// </remarks>
    public void RemovePointFromSelectedSegment(int index)
    {
        if (SelectedSegment is not { } segment || index < 0 || index >= segment.Path.Count)
        {
            return;
        }

        segment.Path.RemoveAt(index);

        var kept = new List<int>();

        foreach (int b in segment.Breaks)
        {
            int moved = b == index || b == index - 1 ? index - 1 : b > index ? b - 1 : b;

            if (moved >= 0 && moved < segment.Path.Count - 1 && !kept.Contains(moved))
            {
                kept.Add(moved);
            }
        }

        kept.Sort();
        segment.Breaks = kept;

        segment.NotifyPathChanged();
        LayoutRevision++;
        HasUnsavedChanges = true;

        OnPropertyChanged(nameof(PhotoHint));
        OnPropertyChanged(nameof(SelectedSegmentNeedsDrawing));
    }

    [RelayCommand]
    private void StartDrawingSegment()
    {
        if (SelectedSegment is null)
        {
            Status = "Pick a stretch on the left, then click along it on the photo.";
            return;
        }

        SelectedSegment.Path.Clear();
        SelectedSegment.Breaks.Clear();
        _startsAnotherLine = false;
        _awaitingEnd = false;
        DrawingFromStart = false;
        IsDrawingSegment = true;
        Status = $"Click along '{SelectedSegment.Name}', starting at the end where LED 1 is. " +
                 "Extra clicks follow a corner. You can flip the direction afterwards.";
    }

    /// <summary>How far a click fell from a point, in the photo's own units.</summary>
    private static double Apart(LayoutPoint point, double x, double y) =>
        Math.Sqrt(((point.X - x) * (point.X - x)) + ((point.Y - y) * (point.Y - y)));

    [RelayCommand]
    private void FinishDrawingSegment()
    {
        IsDrawingSegment = false;
        _startsAnotherLine = false;
        _awaitingEnd = false;
        _drawingBackwards = false;
        Status = SelectedSegment is { HasGeometry: true }
            ? $"'{SelectedSegment.Name}' drawn with {SelectedSegment.Path.Count} point(s)."
            : "Nothing drawn.";
    }

    /// <summary>Called by the canvas when the user clicks while drawing.</summary>
    public void AddPointToSelectedSegment(double normalizedX, double normalizedY)
    {
        if (!IsDrawingSegment || SelectedSegment is null)
        {
            return;
        }

        // This click says which end to carry on from rather than placing anything. Nearest wins:
        // the two ends of a run are nowhere near each other, so there is nothing to get wrong, and
        // a tolerance would only turn an obvious answer into an error message.
        if (_awaitingEnd)
        {
            double toStart = Apart(SelectedSegment.Path[0], normalizedX, normalizedY);
            double toEnd = Apart(SelectedSegment.Path[^1], normalizedX, normalizedY);

            DrawingFromStart = toStart < toEnd;
            _awaitingEnd = false;

            Status = _drawingBackwards
                ? $"Carrying on from the LED 1 end of '{SelectedSegment.Name}'. " +
                  "LED 1 moves to wherever this now starts."
                : $"Carrying on from the far end of '{SelectedSegment.Name}'.";

            return;
        }

        // The first point of a separate stretch records the jump that gets to it, so no LED is
        // placed along the gap and nothing is drawn through it.
        if (_startsAnotherLine && SelectedSegment.Path.Count > 0)
        {
            SelectedSegment.Breaks.Add(SelectedSegment.Path.Count - 1);
        }

        _startsAnotherLine = false;

        if (DrawingFromStart)
        {
            // On the front, so the strip reads from its new beginning. Every gap is one point
            // further along than it was.
            SelectedSegment.Path.Insert(0, new LayoutPoint(normalizedX, normalizedY));
            SelectedSegment.Breaks = [.. SelectedSegment.Breaks.Select(b => b + 1)];
        }
        else
        {
            SelectedSegment.Path.Add(new LayoutPoint(normalizedX, normalizedY));
        }

        SelectedSegment.NotifyPathChanged();
        LayoutRevision++;
        HasUnsavedChanges = true;

        // Deliberately no list rebuild: the row's "not traced yet" badge watches the run itself,
        // and rebuilding mid-trace would churn the selection underneath the drawing.
        OnPropertyChanged(nameof(PhotoHint));
        OnPropertyChanged(nameof(SelectedSegmentNeedsDrawing));
    }

    /// <summary>
    /// Moves one of the selected segment's traced points, while it is being dragged on the photo.
    /// </summary>
    /// <remarks>
    /// Marked unsaved like any other layout change, but without a list rebuild: this is called for
    /// every pointer report of a drag, and rebuilding the segment list underneath a finger would
    /// churn the selection the drag belongs to.
    /// </remarks>
    public void MoveSelectedSegmentPoint(int index, double normalizedX, double normalizedY)
    {
        if (SelectedSegment is not { } segment || index < 0 || index >= segment.Path.Count)
        {
            return;
        }

        var moved = new LayoutPoint(Math.Clamp(normalizedX, 0, 1), Math.Clamp(normalizedY, 0, 1));

        if (segment.Path[index] == moved)
        {
            return;
        }

        segment.Path[index] = moved;
        segment.NotifyPathChanged();
        LayoutRevision++;
        HasUnsavedChanges = true;
    }

    // ---- Plumbing -------------------------------------------------------------------------------

    /// <summary>The connected controller driving a segment, or null when it is not on the network.</summary>
    public DeviceViewModel? DeviceFor(Segment segment) => DeviceFor(segment.ControllerKey);

    public DeviceViewModel? DeviceFor(string? controllerKey) =>
        controllerKey is null
            ? null
            : Devices.FirstOrDefault(d => string.Equals(d.DeviceKey, controllerKey, StringComparison.OrdinalIgnoreCase));

    private void AfterDevicesChanged()
    {
        RefreshForDevices();

        // Once the house is described, the hardware stops being the interesting thing.
        // While starting, the last step decides; switching here would flash a half-built window.
        if (!_starting)
        {
            Mode = HasSegments ? AppMode.Design : AppMode.Setup;
        }
    }

    /// <summary>
    /// Everything drawn from the list of controllers, without the change of screen that adding one
    /// by hand goes on to make - which a controller found again in the background has no business
    /// doing to whoever is in the middle of something.
    /// </summary>
    private void RefreshForDevices()
    {
        RebuildPresetCatalog();
        RebuildControllerStates();
        RebuildSegmentRows();
        OnPropertyChanged(nameof(ControllerSummary));

        ReadMasterFromDevices();
    }

    private void AfterProjectChanged(string status, bool dirty = true)
    {
        OnPropertyChanged(nameof(Project));
        OnPropertyChanged(nameof(HasSegments));
        FinishSetupCommand.NotifyCanExecuteChanged();
        LayoutRevision++;
        Status = status;

        if (dirty)
        {
            HasUnsavedChanges = true;
        }

        WatchProjectSegments();
        RebuildSegmentRows();
        RefreshSegmentPickers(SelectedSegment);

        // The cards are one per segment, so a project with different segments in it describes a
        // different house. This also covers the opening: the controllers usually answer before the
        // project has finished loading, and without this the first description is of a house with
        // no segments in it and nothing ever asks again.
        ReadSceneFromHouse();
    }

    /// <summary>
    /// Rebuilds the list and the per-controller coverage, keeping whatever was selected selected.
    /// </summary>
    private void RebuildSegmentRows()
    {
        // A selection pointing at a segment that has since been removed leaves the list looking
        // selected with nothing to edit, which reads as the editor being broken.
        if (SelectedSegment is { } current && !Project.Segments.Contains(current))
        {
            SelectedSegment = null;
        }

        // Re-entrant: rebuilding the lists below can land here again mid-rebuild and duplicate
        // every row.
        if (_rebuildingRows)
        {
            return;
        }

        _rebuildingRows = true;
        try
        {
            RebuildSegmentRowsCore();
        }
        finally
        {
            _rebuildingRows = false;
        }
    }

    private void RebuildSegmentRowsCore()
    {
        Segment? keep = SelectedSegment;

        // Coverage first: every run is filed under one of these.
        string? previousKey = _fallbackController?.Key;

        Coverage.Clear();

        // One row per physical controller. Discovery can hand back the same box more than once,
        // and a list with two Norths in it is worse than useless.
        //
        // By name, because discovery order is whichever box answered first and that changes run to
        // run. The cards moving around between launches makes the panel unreadable from memory.
        foreach (IGrouping<string, DeviceViewModel> group in Devices
                     .Where(d => d.DeviceKey is not null)
                     .GroupBy(d => d.DeviceKey!, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => g.First().DisplayName, StringComparer.CurrentCultureIgnoreCase))
        {
            DeviceViewModel device = group.First();
            string key = group.Key;

            IReadOnlyList<Segment> mine = Project.SegmentsOn(key);
            Coverage.Add(new ControllerCoverage(
                key,
                device.DisplayName,
                mine.Count,
                mine.Sum(s => s.Count),
                device.Capabilities?.LedCount ?? 0)
            {
                Owner = this,
                Device = device,
                Host = device.Host,
                IsConnected = device.IsConnected,
                Wiring = [.. device.Outputs],
            });
        }

        // A controller the project knows about that is not answering. Its runs are in the loaded
        // document -- the whole house is mirrored onto every box -- so they can be seen, and edited,
        // while it is away, and they reach it when it comes back. Before mirroring there was
        // genuinely nothing to show, and these runs were added to the list as orphans that the
        // panel then rendered nowhere.
        foreach (ControllerRef stored in Project.Controllers
                     .Where(c => !Coverage.Any(x =>
                         string.Equals(x.Key, c.Key, StringComparison.OrdinalIgnoreCase)))
                     .OrderBy(c => c.DisplayName(), StringComparer.CurrentCultureIgnoreCase))
        {
            IReadOnlyList<Segment> mine = Project.SegmentsOn(stored.Key);

            Coverage.Add(new ControllerCoverage(
                stored.Key,
                stored.DisplayName(),
                mine.Count,
                mine.Sum(s => s.Count),
                0)
            {
                Owner = this,
                Host = stored.LastHost,
                IsConnected = false,
                IsAbsent = true,
            });
        }

        // Land back on the same controller across a rebuild, so a button pressed a moment ago
        // still means the box it was pressed on.
        _fallbackController =
            Coverage.FirstOrDefault(c => string.Equals(c.Key, previousKey, StringComparison.OrdinalIgnoreCase))
            ?? Coverage.FirstOrDefault(c => string.Equals(c.Key, keep?.ControllerKey, StringComparison.OrdinalIgnoreCase))
            ?? Coverage.FirstOrDefault();

        // Every run, filed under the controller it is plugged into. All of them stay on screen:
        // which box drives a run is the thing the list is for, and folding them away behind a
        // selection made that the one question it could not answer at a glance.
        SegmentRows.Clear();

        foreach (ControllerCoverage controller in Coverage)
        {
            controller.Outputs.Clear();

            // Every output the controller has, even an empty one: "output 2, nothing on it" is how
            // you find out there is somewhere else to plug a run in.
            int outputs = Math.Max(
                controller.Wiring.Count,
                Project.SegmentsOn(controller.Key).Select(s => Math.Max(1, s.Output)).DefaultIfEmpty(0).Max());

            for (int number = 1; number <= outputs; number++)
            {
                string pins = number - 1 < controller.Wiring.Count
                    ? string.Join(", ", controller.Wiring[number - 1].Pins)
                    : string.Empty;

                var group = new OutputGroup(number, pins)
                {
                    ControllerKey = controller.Key,
                    ControllerName = controller.Name,
                    Owner = this,
                    Bus = number - 1 < controller.Wiring.Count ? controller.Wiring[number - 1] : null,
                };

                foreach (Segment segment in Project.SegmentsOn(controller.Key, number))
                {
                    var row = new SegmentRow(segment, controller.Name, this);
                    group.Runs.Add(row);
                    SegmentRows.Add(row);
                }

                group.RunsChanged();
                controller.Outputs.Add(group);
            }

            controller.RunsChanged();
        }

        // A run belonging to no controller at all. Every box the project knows about now has a
        // card whether or not it is answering, so what is left here is genuinely unassigned.
        foreach (Segment orphan in Project.Segments.Where(
                     s => !Coverage.Any(c => string.Equals(c.Key, s.ControllerKey, StringComparison.OrdinalIgnoreCase))))
        {
            SegmentRows.Add(new SegmentRow(orphan, ControllerNameFor(orphan.ControllerKey), this));
        }

        RefreshLayoutWarnings();
        RefreshOutputTrouble();

        // The editor must not be editing a run from a controller the list is not showing. That
        // happens on startup, where coverage settles on whichever box answered first while the
        // selection is still the project's first run.
        _selectedRow = SegmentRows.FirstOrDefault(r => ReferenceEquals(r.Segment, keep))
                       ?? (keep is null ? null : SegmentRows.FirstOrDefault());

        // The rows were just rebuilt, so the one that should look picked is a different object
        // from the one that did. Assigning the field skips the property that would have said so.
        foreach (SegmentRow row in SegmentRows)
        {
            row.IsSelected = ReferenceEquals(row, _selectedRow);
        }

        // Clearing the list above made it write a null selection back through the binding, which
        // left the row looking selected with nothing behind it: an empty editor, an empty name in
        // the drawing hint, and clicks on the photo landing nowhere. Put the selection back.
        SelectedSegment = _selectedRow?.Segment;

        OnPropertyChanged(nameof(SelectedRow));
    }

    private string ControllerNameFor(string? key) =>
        DeviceFor(key)?.DisplayName
        ?? Project.FindController(key)?.DisplayName()
        ?? "not assigned";

    /// <summary>
    /// Watches every segment so that editing one counts as an unsaved change. Typing a new LED
    /// count is an edit like any other; it should not be the thing that quietly goes missing.
    /// </summary>
    private void WatchProjectSegments()
    {
        foreach (Segment segment in _watchedSegments)
        {
            segment.PropertyChanged -= OnSegmentEdited;
        }

        _watchedSegments.Clear();

        foreach (Segment segment in Project.Segments)
        {
            segment.PropertyChanged += OnSegmentEdited;
            _watchedSegments.Add(segment);
        }
    }

    private void OnSegmentEdited(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        HasUnsavedChanges = true;

        // Correcting a length is the only input here, so it is also the only thing that can move
        // anything: every start on the controller is worked out again from the lengths. There used
        // to be machinery to push overlapping runs apart and offer to close the gap left behind,
        // and it all went when the starts stopped being typed.
        if (e.PropertyName is nameof(Segment.Count) or nameof(Segment.Output) &&
            sender is Segment { ControllerKey: { } key })
        {
            Project.Reflow(key);
            LayoutRevision++;

            // The output's length and the controller's total are the runs added up, and they are
            // what saving will write - so they move as the run does. They used to wait for the list
            // to be rebuilt, which left "Output 1 · 10 LEDs" sitting over a run that said 7.
            foreach (ControllerCoverage controller in Coverage.Where(
                         c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase)))
            {
                foreach (OutputGroup output in controller.Outputs)
                {
                    output.RunsChanged();
                }

                controller.RunsChanged();
            }
        }

        if (e.PropertyName is nameof(Segment.Count) or nameof(Segment.Output) or nameof(Segment.ControllerKey))
        {
            RefreshLayoutWarnings();
        }
    }

    /// <summary>Recomputes the warnings shown beside the segment list.</summary>
    private void RefreshLayoutWarnings()
    {
        var ledCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (DeviceViewModel device in Devices)
        {
            if (device.DeviceKey is { } key)
            {
                ledCounts[key] = device.Capabilities?.LedCount ?? 0;
            }
        }

        LayoutWarnings.Clear();
        foreach (string problem in Project.Validate(ledCounts))
        {
            LayoutWarnings.Add(problem);
        }

        // LedBalloon never sets an output's own "reversed" flag, but WLED's settings page can, and
        // this app cannot see it when it draws the photo - so every run on that output would be
        // drawn from the wrong end with nothing to say why.
        foreach (DeviceViewModel device in Devices)
        {
            for (int i = 0; i < device.Outputs.Count; i++)
            {
                if (device.Outputs[i].Reversed)
                {
                    LayoutWarnings.Add(
                        $"{device.DisplayName}: output {i + 1} is set to run reversed in the controller's own " +
                        "LED settings. The photo cannot show that, so turn it off there and put the stretches in " +
                        "the other order here instead.");
                }
            }
        }

        OnPropertyChanged(nameof(HasLayoutWarnings));
    }

    // ---- Outputs that disagree with the segments ----------------------------------------------

    /// <summary>The controllers whose outputs disagree with their segments, and the lengths to write.</summary>
    private readonly List<(DeviceViewModel Device, int[] Lengths)> _outputsToTidy = [];

    /// <summary>
    /// Every controller whose outputs are not what its segments say, and how, one to a line. Empty
    /// when they all agree.
    /// <para>
    /// The segments are the master copy, so a controller set up otherwise is the one that is wrong
    /// - North Lower drove 30 LEDs on a GPIO 2 nothing was ever plugged into, and reported 37. Said
    /// in the status bar with a "Fix it", the same way a controller keeping the wrong time is.
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOutputTrouble))]
    [NotifyPropertyChangedFor(nameof(OutputTroubleTitle))]
    private string _outputTrouble = string.Empty;

    public bool HasOutputTrouble => OutputTrouble.Length > 0;

    /// <summary>The chip's own words: which controller, so it is not one more vague warning.</summary>
    public string OutputTroubleTitle => _outputsToTidy.Count switch
    {
        0 => string.Empty,
        1 => $"{_outputsToTidy[0].Device.DisplayName}: outputs to tidy",
        int n => $"{n} controllers: outputs to tidy",
    };

    /// <summary>Works out which controllers' outputs disagree with their segments.</summary>
    private void RefreshOutputTrouble()
    {
        _outputsToTidy.Clear();
        var said = new List<string>();

        // Not while there is something unsaved. A segment whose length has just been changed
        // disagrees with its output until the save that writes the new length, and saying so in
        // between would be a warning about an edit in progress.
        foreach (DeviceViewModel device in HasUnsavedChanges ? [] : Devices)
        {
            if (device.DeviceKey is not { } key || device.Outputs.Count == 0)
            {
                continue;
            }

            int[] lengths = LengthsFor(key, device.Outputs.Count);
            IReadOnlyList<string> differences = LedOutputWriter.Differences([.. device.Outputs], lengths);

            if (differences.Count > 0)
            {
                _outputsToTidy.Add((device, lengths));
                said.Add($"{device.DisplayName}: {string.Join("; ", differences)}.");
            }
        }

        OutputTrouble = string.Join(Environment.NewLine, said);
        OnPropertyChanged(nameof(OutputTroubleTitle));
        TidyOutputsCommand.NotifyCanExecuteChanged();
    }

    /// <summary>What the segments add up to on each of a controller's outputs, 0 where there are none.</summary>
    private int[] LengthsFor(string key, int outputs)
    {
        IReadOnlyList<(int Number, int Length)> wanted = Project.OutputLengths(key);
        var lengths = new int[Math.Max(outputs, wanted.Count == 0 ? 0 : wanted.Max(o => o.Number))];

        foreach ((int number, int length) in wanted)
        {
            lengths[number - 1] = length;
        }

        return lengths;
    }

    /// <summary>
    /// Has the photo and every preview draw what this controller would show with the color
    /// correction it now has.
    /// </summary>
    private void DrawWithColorCorrectionOf(DeviceViewModel device)
    {
        if (device.DeviceKey is not { } key || device.ColorCorrection is not { } on)
        {
            return;
        }

        ControllerTiming timing = FrameTimes?.GetValueOrDefault(key) is { IntervalMilliseconds: > 0 } known
            ? known
            : new ControllerTiming(EffectSimulation.DefaultFrameMilliseconds, FrameTime.MinimumFrameDelay);

        FrameTimes = new Dictionary<string, ControllerTiming>(
            FrameTimes ?? new Dictionary<string, ControllerTiming>(), StringComparer.OrdinalIgnoreCase)
        {
            [key] = timing with { CorrectsColors = on },
        };
        RefreshPreview();
    }

    /// <summary>
    /// Turns a controller's color correction on or off. Straight away rather than with Save: it is a
    /// setting of the controller's, and what it does is judged by looking at the lights.
    /// </summary>
    [RelayCommand]
    private async Task ToggleColorCorrectionAsync(DeviceViewModel? device)
    {
        if (device?.ColorCorrection is not { } was || IsBusy)
        {
            device?.ShowColorCorrectionAgain();
            return;
        }

        bool on = !was;
        IsBusy = true;

        try
        {
            await ConfigClientFor(device.Host).SetColorCorrectionAsync(on);
            device.ColorCorrection = on;

            // Writing a controller's settings resets its segments. They are put back from what it
            // reports, and it does not report the colors of single LEDs, so those are sent again.
            if (device.IsOn && device.DeviceKey is { } key && SceneOnTheHouse is { } scene &&
                Project.SegmentsOn(key).Any(run =>
                    scene.Segments.TryGetValue(run.Id, out SceneEntry? entry) &&
                    Project.Wearing(entry).Pixels is { Count: > 0 }))
            {
                PostAndNote(device, SceneResolver.ResolveFor(Project, scene, key));
            }

            Status = $"{device.DisplayName}: color correction is {(on ? "on" : "off")}.";
        }
        catch (Exception ex) when (ex is WledException or HttpRequestException or TaskCanceledException)
        {
            device.ShowColorCorrectionAgain();
            Status = $"Could not change color correction on {device.DisplayName}: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanTidyOutputs => _outputsToTidy.Count > 0 && !IsBusy;

    /// <summary>
    /// Makes each of those controllers' outputs what its segments say: the lengths written, and the
    /// empty outputs at the end taken away. One configuration write per controller, which puts back
    /// what the lights were showing afterwards.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanTidyOutputs))]
    private async Task TidyOutputsAsync()
    {
        IsBusy = true;
        var tidied = new List<string>();

        try
        {
            foreach ((DeviceViewModel device, int[] lengths) in _outputsToTidy.ToArray())
            {
                if (await ConfigClientFor(device.Host).TidyLedOutputsAsync(lengths))
                {
                    tidied.Add(device.DisplayName);
                }

                // The controller rebuilt its outputs on the write, so ours are stale.
                await device.RefreshOutputsAsync();
            }

            Status = tidied.Count > 0
                ? $"{string.Join(" and ", tidied)}: outputs now match the stretches."
                : "The outputs already matched the stretches.";
        }
        catch (Exception ex) when (ex is WledException or HttpRequestException or TaskCanceledException)
        {
            Status = $"Could not tidy the outputs: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }

        RebuildSegmentRows();
    }

    /// <summary>
    /// Saves anything outstanding as the window closes, so shutting the app is never how a
    /// morning's tracing gets lost.
    /// </summary>
    /// <summary>
    /// Asks whether to save on the way out, and does it if told to.
    /// </summary>
    /// <returns>False when the user would rather not close after all.</returns>
    public async Task<bool> ConfirmClosingAsync()
    {
        if (!await SaveBeforeClosingAsync())
        {
            return false;
        }

        return await LeaveTheLightsAsync();
    }

    /// <summary>Asks whether to save, when there is something that would be saved.</summary>
    /// <returns>False to stay open.</returns>
    private async Task<bool> SaveBeforeClosingAsync()
    {
        if (UnsavedLines().Count == 0 || SyncTargets().Count == 0)
        {
            return true;
        }

        if (Ask is not { } ask)
        {
            // Nothing can be asked, so nothing is assumed: close, and leave the controllers as
            // they are. Losing an unsaved edit beats writing one nobody confirmed.
            return true;
        }

        // Changing a scene used to arrive here and be described as a change to the layout, which
        // is the one thing it is not. The two are one save and one prompt - a scene lives in the
        // project and goes to the controllers with it - so the prompt names what was changed
        // rather than being split in two.
        string changed = EditedSceneNames(Project.Scenes, _editedScenes);

        ConfirmResult answer = await ask(new ConfirmRequest(
            Title: "Save your changes before closing?",
            // What each button does, including the one that costs something. The third choice used
            // to be the only one whose consequence was left to be inferred, and it is the only
            // irreversible one of the three.
            Message: (changed.Length > 0
                         ? $"You changed {changed}, and the controllers still have the old version. "
                         : "The house has changes the controllers have not been told about. ") +
                     "Saving writes them to every controller, which takes a few seconds. " +
                     "Closing without saving loses them.",
            AcceptText: "Save and close",
            CancelText: "Don't close",
            AlternateText: "Close without saving"));

        if (answer.Choice == ConfirmChoice.Cancel)
        {
            return false;
        }

        if (answer.Choice == ConfirmChoice.Accept)
        {
            await SaveAsync(force: false);
        }

        return true;
    }

    /// <summary>
    /// Scenes changed here and not yet written to the controllers, by id.
    /// </summary>
    /// <remarks>
    /// Kept apart from <see cref="SceneEdited"/>, which is about the scene open right now and is
    /// forgotten the moment a different one is picked. Changing two scenes and closing has to
    /// mention both, and changing one and then looking at another still has to mention the first.
    /// </remarks>
    private readonly HashSet<string> _editedScenes = [];

    /// <summary>
    /// The changed scenes as a list to read aloud, or empty when nothing was changed.
    /// </summary>
    /// <remarks>
    /// Only names scenes the project still has: one changed and then removed before closing is not
    /// a pending change, and offering to save it would be offering to save nothing.
    /// <para>
    /// Static and given both halves rather than reading the fields, so that what it says can be
    /// checked without a window, a controller and a project on the other end of one.
    /// </para>
    /// </remarks>
    internal static string EditedSceneNames(
        IEnumerable<Scene> scenes, IReadOnlySet<string> editedIds)
    {
        return NameList(
        [
            .. scenes.Where(scene => editedIds.Contains(scene.Id)).Select(scene => $"'{scene.Name}'"),
        ]);
    }

    /// <summary>
    /// Asks whether to leave the house lit, when this app is what changed it.
    /// <para>
    /// The window closing leaves the house as it is - see <see cref="ShutDownAsync"/> - and that is
    /// usually what is wanted. But a scene put on in the afternoon to see what it looks like is
    /// still on when the window closes, and the next anybody hears of it may be the neighbours. So
    /// when the app changed what the house is showing and it is still lit, the way out says so and
    /// offers the switch, along with when the timers will next change it anyway.
    /// </para>
    /// <para>
    /// Not when the house is dark, and not when the app never touched it: a house the sunset timer
    /// lit is the timetable working, and nothing to stop somebody on the way out about.
    /// </para>
    /// </summary>
    /// <returns>False to stay open.</returns>
    private async Task<bool> LeaveTheLightsAsync()
    {
        if (!_touchedTheHouse || HouseIsDark() || SyncTargets().Count == 0 || Ask is not { } ask)
        {
            return true;
        }

        DateTime now = DateTime.Now;
        string showing = SceneOnTheHouse is { } scene ? $"showing {scene.Name}" : "lit";

        string until = NextTimer(now) is { } next
            ? next.What.Preset switch
            {
                { Switch: false } => $" until a timer turns it off {Spoken(next.What, next.At, now)}",
                { Switch: null, Name: { } name } => $" until a timer puts on {name} {Spoken(next.What, next.At, now)}",
                _ => string.Empty,
            }
            : string.Empty;

        ConfirmResult answer = await ask(new ConfirmRequest(
            Title: "Leave the house lit?",
            Message: $"The house is {showing}. Closing the app leaves it that way{until}.",
            AcceptText: "Leave it on",
            CancelText: "Don't close",
            AlternateText: "Turn the lights off"));

        if (answer.Choice == ConfirmChoice.Cancel)
        {
            return false;
        }

        if (answer.Choice == ConfirmChoice.Alternate)
        {
            await TurnTheHouseOffAsync();
        }

        return true;
    }

    /// <summary>
    /// Switches every controller off on the way out, whatever the continuous checkbox says.
    /// </summary>
    /// <remarks>
    /// Sent straight and waited for, rather than through <see cref="Send"/> and the pacing: the
    /// window is about to go, and a paced post already taken off the queue is one the flush on
    /// the way out does not wait for - the house could be left lit by the very answer that said
    /// not to. Anything held back is dropped, so switching the house on later does not spring
    /// edits nobody sent.
    /// </remarks>
    private async Task TurnTheHouseOffAsync()
    {
        _heldPatches.Clear();
        _darkPatches.Clear();

        foreach (DeviceViewModel device in Devices)
        {
            if (device.DeviceKey is null)
            {
                continue;
            }

            device.NotePowerSent(false);

            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await device.Device.ApplyNowAsync(new WledState { On = false }, timeout.Token);
            }
            catch (Exception ex) when (
                ex is WledException or HttpRequestException or OperationCanceledException)
            {
                // A controller that has gone away must not hold the window open.
            }
        }

        Status = "Turned the house lights off.";
    }
    /// <summary>
    /// What happens on the way out: whatever was picked last reaches the controllers, and the house
    /// is left showing it. Does not save, and does not switch anything off.
    /// <para>
    /// It used to switch every controller off, deliberately, while the app was being built - a
    /// house left lit because a window got closed seemed the worse surprise. Once the app is how the
    /// house is run it is the other way round: Winter all 3 picked, the window closed, and the
    /// house dark by the time anybody got outside to look at it. The controllers keep their own
    /// timetable and their own power-cut setting; the window closing is not a reason to override
    /// either.
    /// </para>
    /// <para>
    /// Flushed rather than left, because changes go out paced, and a scene picked a moment before
    /// closing could otherwise still be waiting its turn when the process ends.
    /// </para>
    /// <para>
    /// It also used to save whatever was outstanding, without asking. Whether to save is a
    /// question, and the window asks it before this runs.
    /// </para>
    /// </summary>
    public async Task ShutDownAsync()
    {
        foreach (DeviceViewModel device in Devices)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await device.Device.FlushAsync(timeout.Token);
            }
            catch (Exception ex) when (
                ex is WledException or HttpRequestException or OperationCanceledException)
            {
                // A controller that has gone away must not hold the window open.
            }
        }
    }

    private void RebuildPresetCatalog()
    {
        var byController = new Dictionary<string, IReadOnlyList<WledPreset>>(StringComparer.OrdinalIgnoreCase);

        foreach (DeviceViewModel device in Devices)
        {
            if (device.DeviceKey is { } key)
            {
                byController[key] = [.. device.Presets];
            }
        }

        Presets.Clear();
        foreach (HousePreset preset in PresetCatalog.Merge(byController))
        {
            Presets.Add(preset);
        }

        AdoptTheCleanOnes();

        // Whenever the presets are read, which is the only moment the answer can have changed -
        // and well before anybody goes looking for it. Here rather than hung off the timetable
        // load, which is a different thing that happened to run at a convenient time.
        RefreshPresetGaps();

        // The scene list is built out of this one, so it is stale the moment this changes.
        RebuildScenes();
    }

    /// <summary>
    /// Takes on every preset that translates exactly, and leaves the rest alone.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Adoption is the translation from a preset, which addresses LED numbers, to a scene, which
    /// addresses runs. It is a decision when the translation loses something - a preset made against
    /// a layout that has since moved may light ranges matching no run, and nobody should discover
    /// that from the house. It is not a decision when it loses nothing, and
    /// <see cref="AdoptionReport.IsClean"/> is the firm answer to which it is.
    /// </para>
    /// <para>
    /// Worth doing because the adopted form is the better one to hold: a scene follows the layout,
    /// so correcting a run's length makes it cover the new length by itself, where a preset pins
    /// the length it was saved with and leaves the LEDs found later dark. The presets this skips
    /// are the ones that cannot survive that correction, and they are reported separately.
    /// </para>
    /// </remarks>
    private void AdoptTheCleanOnes()
    {
        var taken = new List<string>();

        foreach (HousePreset preset in Presets)
        {
            // The two the app writes for the timers are not scenes and must never become ones:
            // adopting "Everything off" would make a scene that turns the house off, sitting in
            // the list beside the scenes, one click from being applied by accident.
            if (TimedSwitch.SwitchIn(preset.Name) is not null || IsAlreadyAscene(preset.Name))
            {
                continue;
            }

            AdoptionReport report = PresetAdoption.Plan(Project, preset);

            if (!report.IsClean)
            {
                continue;
            }

            report.Scene.Name = Project.UniqueSceneName(preset.Name);

            // It is already on the controllers under this name, in slots a timer may point at, so
            // saving has to land in those slots rather than adding a second copy beside it.
            if (string.Equals(report.Scene.Name, preset.Name, StringComparison.Ordinal))
            {
                report.Scene.PublishedAs = preset.Name;
            }

            Project.Scenes.Add(report.Scene);
            taken.Add(report.Scene.Name);
        }

        if (taken.Count == 0)
        {
            return;
        }

        HasUnsavedChanges = true;

        // Said rather than done silently. Nothing is lost by it and nothing on the house changes,
        // but the scene list growing on its own is the kind of thing that is unsettling to notice
        // and reassuring to have been told.
        Status = taken.Count == 1
            ? $"'{taken[0]}' was already on a controller and matches the layout exactly, so it is a scene now."
            : $"{taken.Count} presets matched the layout exactly and are scenes now: {string.Join(", ", taken)}.";
    }

    /// <summary>True when a scene already stands for that preset, under either of its names.</summary>
    private bool IsAlreadyAscene(string presetName) =>
        Project.Scenes.Any(scene =>
            string.Equals(scene.Name, presetName, StringComparison.CurrentCultureIgnoreCase) ||
            string.Equals(scene.PublishedAs, presetName, StringComparison.CurrentCultureIgnoreCase));

    private void OnDevicePropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DeviceViewModel.ColorCorrection):
                if (sender is DeviceViewModel corrected)
                {
                    DrawWithColorCorrectionOf(corrected);
                }

                break;

            case nameof(DeviceViewModel.IsConnected):
                OnPropertyChanged(nameof(ControllerSummary));

                if (sender is DeviceViewModel changed)
                {
                    OnControllerConnectionChanged(changed);
                }

                // The audit needs the controller's LED count as well as its presets, and the two
                // do not arrive together - with no count it has nothing to compare against and
                // finds nothing, however many presets it has been handed.
                RefreshPresetGaps();
                break;
            case nameof(DeviceViewModel.Presets):
                RebuildPresetCatalog();
                break;
            case nameof(DeviceViewModel.Effects):
                AnnounceEffectNames();
                break;
            case nameof(DeviceViewModel.State):
                RebuildControllerStates();

                // And the switch that says whether the house is lit, which is read from the
                // controllers and was being read only when the list of them changed - so it was
                // right once, at startup, and stale from then on. Applying a scene that lights the
                // house left it still saying the lights were off.
                ReadMasterFromDevices();
                break;
        }
    }

    /// <summary>
    /// Rebuilds the state map as a new instance, because the canvas watches the property rather
    /// than the dictionary's contents.
    /// </summary>
    private void RebuildControllerStates()
    {
        var states = new Dictionary<string, WledState>(StringComparer.OrdinalIgnoreCase);

        foreach (DeviceViewModel device in Devices)
        {
            if (device.DeviceKey is { } key && device.State is { } state)
            {
                states[key] = state;
            }
        }

        ControllerStates = states;

        // The overlay is drawn over these, so a fresh report has to flow through it too.
        RebuildPendingStates();
    }

    /// <summary>
    /// What the photo draws: the house plus anything picked but not sent, or the house as it is.
    /// </summary>
    /// <summary>
    /// What the house is doing, or will be as soon as held changes are sent.
    /// <para>
    /// Not the same as <see cref="DisplayStates"/>, and the difference matters: opening a saved
    /// scene shows it on the photo without putting it on the house, so anything asking "what is the
    /// house showing" - naming it, or deciding whether a scene is on it - has to look past the
    /// preview or it would answer about a picture.
    /// </para>
    /// </summary>
    public IReadOnlyDictionary<string, WledState> HouseStates => _pendingStates ?? ControllerStates;

    /// <summary>
    /// What is being edited: the open scene as it would look on the house, or the house when no
    /// scene is open. The editor reads this, and so does the photo unless it was asked for the house.
    /// </summary>
    /// <remarks>
    /// The scene, even once it has been put on the house. It used to be whatever the controllers
    /// reported from then on, so a timer switching the lights off in the evening turned the photo
    /// dark in front of somebody still editing Christmas.
    /// </remarks>
    public IReadOnlyDictionary<string, WledState> DisplayStates => _sceneStates ?? HouseStates;

    /// <summary>What the photo draws.</summary>
    public IReadOnlyDictionary<string, WledState> PhotoStates => PhotoShowsHouse ? HouseStates : DisplayStates;

    /// <summary>Whether the photo was asked to show what the house is doing rather than the open scene.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PhotoShowsScene))]
    [NotifyPropertyChangedFor(nameof(PhotoStates))]
    private bool _photoShowsHouse;

    public bool PhotoShowsScene
    {
        get => !PhotoShowsHouse;
        set => PhotoShowsHouse = !value;
    }

    /// <summary>With no scene open there is only the house to show.</summary>
    public bool CanChoosePhoto => SelectedScene is not null;

    /// <summary>The scene the panel is describing, which for a WLED preset is what adopting it would make.</summary>
    private Scene? _openScene;

    private IReadOnlyDictionary<string, WledState>? _sceneStates;

    /// <summary>Works out what the open scene would look like on the house.</summary>
    /// <remarks>
    /// What the scene leaves alone goes on showing what it shows now, as it would on the house, so
    /// this is redone when the house changes as well as when the scene does.
    /// </remarks>
    private void RebuildSceneStates()
    {
        if (_openScene is not { } scene)
        {
            _sceneStates = null;
        }
        else
        {
            var states = new Dictionary<string, WledState>(StringComparer.OrdinalIgnoreCase);

            foreach (string key in Project.ActiveControllerKeys())
            {
                WledState? now = HouseStates.GetValueOrDefault(key);

                // Left alone by the scene; or playing this scene's playlist, which is as like it as
                // anything could be, and says which of its scenes it has got to.
                if (now is not null &&
                    (!Project.Covers(scene, key) || (now.On != false && ReferenceEquals(PlayingOn(key, now), scene))))
                {
                    states[key] = now;
                }
                else if (Project.Covers(scene, key))
                {
                    states[key] = AsItWouldLook(scene, key, now);
                }
            }

            _sceneStates = states;
        }

        OnPropertyChanged(nameof(DisplayStates));
        OnPropertyChanged(nameof(PhotoStates));
    }

    private WledState AsItWouldLook(Scene scene, string key, WledState? now)
    {
        // A playlist opens on its first scene.
        Scene shown = PlaylistPlan.For(Project, scene, key) is { } playlist
            ? PlaylistPlan.On(Project, playlist, key)[0].Scene
            : scene;

        WledState state = SceneResolver.ResolveFor(Project, shown, key);
        state.Brightness ??= now?.Brightness;

        foreach (Segment run in Project.SegmentsOn(key))
        {
            int id = Project.WledSegmentIdFor(run);
            int at = state.Segments?.FindIndex(s => s.Id == id) ?? -1;

            if (at < 0)
            {
                continue;
            }

            WledSegment? was = now?.Segments?.FirstOrDefault(s => s.Id == id);

            if (!shown.UnlistedSegmentsOff && !shown.Segments.ContainsKey(run.Id))
            {
                state.Segments![at] = was is null
                    ? new WledSegment { Id = id, Start = run.Start, Stop = run.StopExclusive, On = false }
                    : SceneResolver.WithLayers(Project, run, was, now!.Segments!);
            }
            else if (was is not null && state.Segments![at].Layers is null)
            {
                // Anything the scene does not say, down to a slider, stays where the house has it.
                WledSegment whole = was.Clone();
                whole.MergeFrom(state.Segments[at]);
                state.Segments[at] = whole;
            }
        }

        return state;
    }
    /// <summary>True while the photo is showing a scene the house is not.</summary>
    [ObservableProperty] private bool _previewing;

    /// <summary>What the chosen preset does, run by run.</summary>
    public ObservableCollection<PresetDetail> PresetDetails { get; } = [];

    /// <summary>Puts the master switch back where the hardware actually is.</summary>
    /// <remarks>
    /// Any rather than all, because a house with one controller lit is not off. There is no
    /// brightness here any more: it is per controller, and each controller's slider reads its own.
    /// </remarks>
    private void ReadMasterFromDevices()
    {
        _suppressPush = true;
        try
        {
            MasterOn = Devices.Any(d => d.IsOn);
        }
        finally
        {
            _suppressPush = false;
        }
    }

    /// <summary>
    /// Palette gradients per controller, so the photo can draw a run that uses one.
    /// </summary>
    [ObservableProperty]
    private IReadOnlyDictionary<string, IReadOnlyDictionary<int, WledPalette>>? _palettes;

    /// <summary>
    /// The controller's built-in gradients, for a new palette of its own to start from.
    /// <para>
    /// Taken from what the controller reported rather than from a table here, so it is the colours
    /// that box actually shows: for a gradient palette like Icefire palx serves the firmware's own
    /// stops, seven of them, not samples. The palettes made from the segment's colour boxes and
    /// Random Cycle are left out - they have no colours of their own to copy - and so are the
    /// controller's own custom ones, which are already editable where they are.
    /// </para>
    /// </summary>
    public IReadOnlyList<PaletteStarter> BuiltInPalettesFor(DeviceViewModel device)
    {
        ArgumentNullException.ThrowIfNull(device);

        if (device.DeviceKey is not { } key ||
            Palettes is null ||
            !Palettes.TryGetValue(key, out IReadOnlyDictionary<int, WledPalette>? gradients))
        {
            return [];
        }

        var starters = new List<PaletteStarter>();

        for (int id = 0; id < device.Palettes.Count; id++)
        {
            string name = device.Palettes[id];

            if (name.StartsWith('*') || name is "Default" ||
                !gradients.TryGetValue(id, out WledPalette? gradient) ||
                gradient.Placeholders.Count > 0 || gradient.Stops.Count < 2)
            {
                continue;
            }

            starters.Add(new PaletteStarter(name, gradient.Stops));
        }

        return [.. starters.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <summary>
    /// Each controller's custom palette files, lowest slot first: what the house's palettes are
    /// matched against on the way to a controller and on the way back from one.
    /// </summary>
    private IReadOnlyDictionary<string, List<byte[]>> _paletteFiles
    {
        get => _paletteFilesHeld;
        set
        {
            _paletteFilesHeld = value;
            Project.ControllerPaletteFiles = value;
        }
    }

    private IReadOnlyDictionary<string, List<byte[]>> _paletteFilesHeld =
        new Dictionary<string, List<byte[]>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>A layout loaded or reverted is given what the controllers hold, which is not in the file.</summary>
    partial void OnProjectChanged(LedBalloonProject value) =>
        value.ControllerPaletteFiles = _paletteFilesHeld;

    /// <summary>
    /// The timetable the controllers keep for themselves, one row per entry.
    /// <para>
    /// Worth having in here at all because the house changes on its own. The controllers hold a
    /// schedule as well as a layout, and it will turn the lights on at dusk and off at dawn
    /// whether or not this app is running - so an app that cannot see it looks broken at exactly
    /// the moment it is working correctly.
    /// </para>
    /// </summary>
    public ObservableCollection<ScheduleRow> Schedule { get; } = [];

    /// <summary>The timetable in a sentence, for the panel that is about colors rather than setup.</summary>
    [ObservableProperty] private string _scheduleNotice = string.Empty;

    /// <summary>True once a row has been touched and the controllers have not been told.</summary>
    [ObservableProperty] private bool _scheduleChanged;

    /// <summary>
    /// A touched timetable is unsaved work like any other, and says so on the one Save.
    /// </summary>
    /// <remarks>
    /// Without this the timetable had its own button and its own idea of whether it was saved,
    /// which is two places to look and one of them easy to miss. It goes out with the layout now,
    /// so it has to count towards the same banner.
    /// </remarks>
    partial void OnScheduleChangedChanged(bool value)
    {
        OnPropertyChanged(nameof(SomethingHereIsUnsaved));

        if (value)
        {
            HasUnsavedChanges = true;
        }
    }

    /// <summary>
    /// True when anything on the schedule screen is unsaved, which is what the line down in its
    /// corner is about. Both halves of that screen go out with the one Save.
    /// </summary>
    public bool SomethingHereIsUnsaved => ScheduleChanged || BootStateChanged;

    /// <summary>
    /// What the house comes back to when the power does, and the choices it could be told to come
    /// back to instead.
    /// <para>
    /// It belongs beside the timetable because it is the same kind of fact: something the
    /// controllers do by themselves, with nobody present and this app not running. It is the
    /// quietest setting in here - read once, by the controller, at the end of a power cut - and the
    /// only way to find out it was wrong is to have a power cut.
    /// </para>
    /// </summary>
    [ObservableProperty] private IReadOnlyList<BootChoice> _bootChoices = [];

    /// <summary>The choice in the picker, which is the house's rather than one controller's.</summary>
    /// <remarks>
    /// One choice for the whole house, like a timer and for the same reason: the lights do not come
    /// back in halves. The slot it lands in is worked out per controller at the moment of saving.
    /// </remarks>
    [ObservableProperty] private BootChoice? _comesBackTo;

    /// <summary>
    /// The brightness it comes back at, 0-255.
    /// </summary>
    /// <remarks>
    /// Only decides anything when no scene is named - a scene carries its own brightness - but it is
    /// written either way, because WLED uses the same number as the level to return to when the
    /// lights are switched on having been off.
    /// </remarks>
    [ObservableProperty] private double _bootBrightness = 128;

    /// <summary>True once the choice has been touched and the controllers have not been told.</summary>
    [ObservableProperty] private bool _bootStateChanged;

    /// <summary>What the controllers say they will come back to now, in a sentence.</summary>
    [ObservableProperty] private string _bootNotice = string.Empty;

    /// <summary>Whether there is a sentence to show, so the line can be left out when there is not.</summary>
    public bool HasBootNotice => BootNotice.Length > 0;

    partial void OnBootNoticeChanged(string value) => OnPropertyChanged(nameof(HasBootNotice));

    /// <summary>True when the brightness box is deciding anything, so it can be greyed when not.</summary>
    public bool BootBrightnessApplies => ComesBackTo is { Scene: null, LightsUp: true };

    /// <summary>As a proportion, because 38 beside a slider says nothing about how dark that is.</summary>
    public string BootBrightnessPercent => $"{Math.Round(BootBrightness / 255d * 100)}%";

    partial void OnComesBackToChanged(BootChoice? value)
    {
        OnPropertyChanged(nameof(BootBrightnessApplies));
        BootStateChanged = true;
    }

    partial void OnBootBrightnessChanged(double value)
    {
        OnPropertyChanged(nameof(BootBrightnessPercent));
        BootStateChanged = true;
    }

    /// <summary>A touched boot state is unsaved work like any other, and says so on the one Save.</summary>
    partial void OnBootStateChangedChanged(bool value)
    {
        OnPropertyChanged(nameof(SomethingHereIsUnsaved));

        if (value)
        {
            HasUnsavedChanges = true;
        }
    }

    /// <summary>
    /// Where the house is, as something to paste into.
    /// <para>
    /// Only the sun timers read it, and only the controllers compute them - so this is a setting
    /// that does nothing at all until "at sunrise" is picked, and then decides everything about
    /// when it fires. A house with no location gets a sun timer that never fires, and nothing
    /// anywhere says why.
    /// </para>
    /// <para>
    /// Pasting rather than two numeric fields because that is how the number is actually come by:
    /// right-click a spot in Google Maps and it puts "22.694768, 114.283689" on the clipboard. A
    /// copied map link carries the same pair, so both are taken.
    /// </para>
    /// </summary>
    [ObservableProperty] private string _locationPasted = string.Empty;

    /// <summary>What the controllers will be told, once it has been read out of the paste.</summary>
    public HouseLocation? LocationMeant =>
        HouseLocation.TryParse(LocationPasted, out HouseLocation where) ? where : null;

    /// <summary>True once something has been pasted that is not a place.</summary>
    public bool LocationIsNotAPlace => LocationPasted.Trim().Length > 0 && LocationMeant is null;

    partial void OnLocationPastedChanged(string value)
    {
        OnPropertyChanged(nameof(LocationMeant));
        OnPropertyChanged(nameof(LocationIsNotAPlace));
        SaveLocationCommand.NotifyCanExecuteChanged();
        FixClocksCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ClockFixNote));
    }

    /// <summary>Every zone WLED understands, which is the only list that can be offered.</summary>
    public IReadOnlyList<WledTimeZone> TimeZones => WledTimeZone.All;

    [ObservableProperty] private WledTimeZone? _timeZone;

    partial void OnTimeZoneChanged(WledTimeZone? value)
    {
        SaveLocationCommand.NotifyCanExecuteChanged();
        FixClocksCommand.NotifyCanExecuteChanged();
    }

    /// <summary>What the controllers say about it now, or why they could not be asked.</summary>
    [ObservableProperty] private string _locationNotice = string.Empty;

    /// <summary>
    /// Reads the location back off the controllers, so the boxes are what is shown - and notices a
    /// controller whose clock is not the house's.
    /// <para>
    /// The house's answer is taken from a controller that sets its clock and knows where it is,
    /// never from one that does not: North Lower reported 0, 0 and UTC, and had it answered first
    /// the boxes would have offered those as the house.
    /// </para>
    /// </summary>
    internal async Task LoadLocationAsync()
    {
        // Every controller at once, and kept in the controllers' own order for the sentences.
        (DeviceViewModel Device, ControllerClock? Clock)[] asked = await Task.WhenAll(
            Devices.ToList().Select(async device =>
            {
                try
                {
                    (HouseLocation? where, int? tz, bool syncing) =
                        await ReaderFor(device).GetLocationAsync();

                    return (device, (ControllerClock?)new ControllerClock(where, tz, syncing));
                }
                catch (Exception ex) when (ex is WledException or HttpRequestException or TaskCanceledException)
                {
                    // A controller that will not say where it is does not stop the others being read.
                    return (device, null);
                }
            }));

        List<(DeviceViewModel Device, ControllerClock Clock)> read =
            [.. asked.Where(a => a.Clock is not null).Select(a => (a.Device, a.Clock!.Value))];

        ControllerClock? trusted = read
            .Select(r => (ControllerClock?)r.Clock)
            .FirstOrDefault(c => c is { Syncing: true, Where: not null, TimeZone: not null });

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            HouseLocation? houseWhere = trusted?.Where;
            int? houseZone = trusted?.TimeZone;

            if (houseWhere is { } where && LocationPasted.Trim().Length == 0)
            {
                LocationPasted = where.ToString();
            }

            TimeZone ??= WledTimeZone.ById(houseZone);

            // Measured against what the house says, or failing that against what is in the boxes,
            // so a house where nobody has been told yet still hears about it.
            houseWhere ??= LocationMeant;
            houseZone ??= TimeZone?.Id;

            var said = new List<string>();
            _clocksToFix.Clear();

            foreach ((DeviceViewModel device, ControllerClock clock) in read)
            {
                if (clock.Describe(device.DisplayName, houseWhere, houseZone) is { } sentence)
                {
                    said.Add(sentence);
                    _clocksToFix.Add(device);
                }
            }

            _houseClock = (houseWhere, houseZone);
            LocationNotice = string.Join(" ", said);
            ClockTrouble = string.Join(Environment.NewLine, said);
            FixClocksCommand.NotifyCanExecuteChanged();
        });
    }

    /// <summary>The controllers the last read found keeping the wrong time, for "Fix it" to write to.</summary>
    private readonly List<DeviceViewModel> _clocksToFix = [];

    /// <summary>Where the house is and its zone, as the last read worked them out.</summary>
    private (HouseLocation? Where, int? Zone) _houseClock;

    /// <summary>
    /// Every controller that is keeping the wrong time, and why, one to a line. Empty when they all
    /// agree.
    /// <para>
    /// Shown in the status bar, not only beside the location boxes. Those sit at the foot of the
    /// controllers panel, which is the last place to look when a scene simply does not come on - and
    /// a wrong clock is invisible from everywhere else: the timetable reads right, the preset reads
    /// right, and the lights do nothing.
    /// </para>
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasClockTrouble))]
    [NotifyPropertyChangedFor(nameof(ClockTroubleTitle))]
    private string _clockTrouble = string.Empty;

    public bool HasClockTrouble => ClockTrouble.Length > 0;

    /// <summary>The chip's own words: which controller, so it is not one more vague warning.</summary>
    public string ClockTroubleTitle => _clocksToFix.Count switch
    {
        0 => string.Empty,
        1 => $"{_clocksToFix[0].DisplayName}: wrong clock",
        int n => $"{n} controllers: wrong clock",
    };

    /// <summary>What "Fix it" will do, said before it is pressed.</summary>
    public string ClockFixNote => _houseClock is ({ } where, { } zone)
        ? $"Fix it sets {(_clocksToFix.Count == 1 ? "it" : "them")} to {where}, " +
          $"{WledTimeZone.ById(zone)?.Name ?? zone.ToString(System.Globalization.CultureInfo.InvariantCulture)}, " +
          "with the clock set from the internet. One that was not setting its clock restarts to " +
          "start it, and comes back showing what it shows now."
        : "Nothing here knows where the house is yet. Paste it into \"Where the house is\" under " +
          "Controllers, pick the time zone, and then fix it.";

    /// <summary>
    /// Makes a configuration client. A seam so a test can make restarts instant; the app never
    /// changes it.
    /// </summary>
    internal Func<string, WledConfigClient> ConfigClientFor { get; set; } = host => new WledConfigClient(host);

    private bool CanFixClocks =>
        _clocksToFix.Count > 0 && !IsBusy &&
        (_houseClock.Where ?? LocationMeant) is not null &&
        (_houseClock.Zone ?? TimeZone?.Id) is not null;

    /// <summary>
    /// Gives the controllers keeping the wrong time the house's location, zone and clock - and only
    /// those, since the ones already right have nothing to gain from a configuration write.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFixClocks))]
    private async Task FixClocksAsync()
    {
        if ((_houseClock.Where ?? LocationMeant) is not { } where ||
            (_houseClock.Zone ?? TimeZone?.Id) is not { } zone)
        {
            return;
        }

        IsBusy = true;
        var fixedOnes = new List<string>();

        try
        {
            foreach (DeviceViewModel device in _clocksToFix.ToArray())
            {
                Status = $"Setting {device.DisplayName}'s clock...";
                await ConfigClientFor(device.Host).SetLocationAsync(where, zone);
                fixedOnes.Add(device.DisplayName);
            }

            Status = $"{string.Join(" and ", fixedOnes)} now keep{(fixedOnes.Count == 1 ? "s" : "")} the house's time.";
        }
        catch (Exception ex) when (ex is WledException or HttpRequestException or TaskCanceledException)
        {
            Status = $"Could not set the clock: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }

        await LoadLocationAsync();
    }

    partial void OnClockTroubleChanged(string value) => OnPropertyChanged(nameof(ClockFixNote));

    /// <summary>True once there is somewhere to send and somewhere to send it to.</summary>
    private bool CanSaveLocation => LocationMeant is not null && TimeZone is not null && !IsBusy;

    /// <summary>
    /// Writes the location to every controller, because the house is in one place.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanSaveLocation))]
    private async Task SaveLocationAsync()
    {
        if (LocationMeant is not { } where || TimeZone is not { } zone)
        {
            return;
        }

        IsBusy = true;

        try
        {
            foreach (DeviceViewModel device in Devices)
            {
                await ConfigClientFor(device.Host).SetLocationAsync(where, zone.Id);
            }

            Status = $"The controllers know where they are: {where}, {zone.Name}.";
            await LoadLocationAsync();
        }
        catch (Exception ex)
        {
            Status = $"Could not set the location: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Reads each controller's timetable and the presets its entries can point at.</summary>
    /// <remarks>Internal so a test can read a timetable back the way startup does.</remarks>
    internal async Task LoadScheduleAsync()
    {
        // One reading of each controller's configuration for the whole pass. The location, the
        // timetable and what it comes back to after a power cut are three questions about the same
        // file, and were three trips to each controller's flash, one controller after another.
        _readers = new Dictionary<string, WledConfigClient>(StringComparer.OrdinalIgnoreCase);

        try
        {
            await LoadScheduleFromReadersAsync();
        }
        finally
        {
            _readers = null;
        }
    }

    /// <summary>The configuration clients shared by one pass of reading, or null outside one.</summary>
    private Dictionary<string, WledConfigClient>? _readers;

    /// <summary>A configuration client for reading, shared with the rest of the pass when there is one.</summary>
    private WledConfigClient ReaderFor(DeviceViewModel device)
    {
        if (_readers is null)
        {
            return ConfigClientFor(device.Host);
        }

        if (!_readers.TryGetValue(device.Host, out WledConfigClient? client))
        {
            client = ConfigClientFor(device.Host);
            client.RemembersWhatItRead = true;
            _readers[device.Host] = client;
        }

        return client;
    }

    private async Task LoadScheduleFromReadersAsync()
    {
        // The location belongs with this: it is the thing the sun timers on this screen run on, and
        // reading it at the same moment means the two cannot disagree about which controllers exist.
        await LoadLocationAsync();

        var found = new List<(ScheduledChange Entry, string? Holds)>();
        var said = new List<string>();
        var comingBack = new List<(DeviceViewModel Device, BootState State, string? Holds)>();

        // Every controller at once; what each said is then gone through in the controllers' order.
        (DeviceViewModel Device, IReadOnlyList<ScheduledChange>? Entries, BootState? Boot)[] answers =
            await Task.WhenAll(Devices.ToList().Select(async device =>
            {
                if (device.DeviceKey is null)
                {
                    return (device, (IReadOnlyList<ScheduledChange>?)null, (BootState?)null);
                }

                try
                {
                    WledConfigClient config = ReaderFor(device);
                    IReadOnlyList<ScheduledChange> entries = await config.GetScheduleAsync();
                    return (device, entries, await config.GetBootStateAsync());
                }
                catch (Exception ex) when (ex is WledException or HttpRequestException or TaskCanceledException)
                {
                    // A controller that will not show its timetable is not a reason to stop.
                    return (device, null, null);
                }
            }));

        foreach ((DeviceViewModel device, IReadOnlyList<ScheduledChange>? read, BootState? bootRead) in answers)
        {
            if (read is not { } entries)
            {
                continue;
            }

            {
                // Read in the same pass as the timetable rather than in one of its own: it is the
                // same question - what does this controller do without us - and asking at the same
                // moment means the two cannot disagree about which controllers exist.
                if (bootRead is { } boot)
                {
                    string? comesBackTo = NameOfSlot(device, boot.PresetId);

                    if (comesBackTo is { Length: > 0 })
                    {
                        _bootedInto.Add(comesBackTo);
                    }

                    comingBack.Add((device, boot, comesBackTo));
                }

                foreach (ScheduledChange entry in entries)
                {
                    string? holds = NameOfSlot(device, entry.PresetId);

                    if (holds is { Length: > 0 } && TimedSwitch.SwitchIn(holds) is null)
                    {
                        _firedByTimers.Add(holds);
                    }

                    found.Add((entry, holds));
                }

                string sentence = WledSchedule.Describe(
                    entries,
                    id => NameOfSlot(device, id));

                if (sentence.Length > 0)
                {
                    said.Add($"{device.DisplayName}: {sentence}");
                }
            }
        }

        // After the reading rather than before it. A line can name a preset this app has never
        // written - one somebody saved from WLED's own pages - and those names are learned from the
        // very loop above. Built first, the list could not contain them, so a line pointing at one
        // read back as a line pointing at nothing, and saving then wrote that nothing down.
        IReadOnlyList<PresetChoice> offered = PresetChoice.Offered(ScenesATimerCanName());

        List<ScheduleRow> rows = [.. found.Select(f => ScheduleRow.From(f.Entry, f.Holds, offered))];

        List<ScheduleRow> shown = Collapse(rows);

        // After the reading too, and for the same reason as the timer list above: a controller can
        // be booting into a preset this app has never written, and that name is learned in the loop.
        IReadOnlyList<BootChoice> boots = BootChoice.Offered(ScenesTheHouseCanComeBackTo());

        BootChoice? comesBack = comingBack.Count > 0 ? Matching(comingBack[0], boots) : null;

        double bootBrightness = comingBack.Count > 0 ? comingBack[0].State.Brightness : BootBrightness;

        string comesBackSaid = string.Join(
            "; ",
            comingBack.Select(c =>
                $"{c.Device.DisplayName} {c.State.Describe(slot => NameOfSlot(c.Device, slot))}"));

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            // Reading is not editing. Filling in the pickers below raises the same notifications a
            // person changing them does, and those set the one "unsaved changes" banner as well as
            // the two flags put back at the end - so the app said "unsaved changes" the moment it
            // started, having changed nothing. Whatever was unsaved before the read still is.
            bool unsavedBefore = HasUnsavedChanges;

            Schedule.Clear();
            foreach (ScheduleRow row in shown)
            {
                row.PropertyChanged += (_, _) => ScheduleChanged = TimetableDiffers();
                Schedule.Add(row);
            }

            ScheduleNotice = said.Count == 0
                ? string.Empty
                : $"The house changes on its own \u2014 {string.Join("; ", said)}.";

            BootChoices = boots;
            ComesBackTo = comesBack;
            BootBrightness = bootBrightness;

            BootNotice = comesBackSaid.Length == 0
                ? string.Empty
                : $"After a power cut \u2014 {comesBackSaid}.";

            // Both flags last. Setting the two above raises the change notifications that say the
            // boot state has been touched, and reading a controller is not touching it.
            BootStateChanged = false;
            _timetableAsRead = TimetableAsShown();
            ScheduleChanged = false;
            HasUnsavedChanges = unsavedBefore;
            OnPropertyChanged(nameof(SceneTimerNote));
            RefreshPresetGaps();

            // The house's line names the next timer, which may just have changed.
            DescribeHouseStatus();
        });
    }

    /// <summary>
    /// Names the controllers' timetables already point at, gathered as they are read.
    /// </summary>
    /// <remarks>
    /// So a timer set up outside this app reads back as what it is. Without it the row would find
    /// nothing matching in the list, come up blank, and the next save would write that blank over
    /// a timer somebody meant.
    /// </remarks>
    private readonly HashSet<string> _firedByTimers = new(StringComparer.CurrentCultureIgnoreCase);

    /// <summary>
    /// Names the controllers are already booting into, gathered as they are read.
    /// </summary>
    /// <remarks>
    /// The same trap as <see cref="_firedByTimers"/>, with a longer fuse. A boot preset set up
    /// outside this app has to read back as itself, or the picker comes up blank - and a blank
    /// picker is indistinguishable from "come back dark", which is what the next save would then
    /// quietly write over it.
    /// </remarks>
    private readonly HashSet<string> _bootedInto = new(StringComparer.CurrentCultureIgnoreCase);

    /// <summary>What the slot holds on that controller, by name.</summary>
    private static string? NameOfSlot(DeviceViewModel device, int slot) =>
        device.Presets.FirstOrDefault(p => p.Id == slot)?.DisplayName;

    /// <summary>
    /// The scenes a timer can name.
    /// </summary>
    /// <remarks>
    /// Everything this house has, whether or not every controller is holding it yet. It used to be
    /// only the scenes all of them had, with a line of text explaining why the one you wanted was
    /// missing - which is a rule the app can simply keep instead of a rule the reader has to learn.
    /// Naming a scene here is now what makes it land on every box: see
    /// <see cref="PutScenesTimersNameOnEveryControllerAsync"/>.
    /// </remarks>
    private IReadOnlyList<(string Name, IBrush? Swatch)> ScenesATimerCanName()
    {
        IEnumerable<string> known = Project.Scenes.Select(scene => scene.Name);

        // Plus whatever the controllers are already firing. Not every preset they hold: a box can
        // carry presets this app never wrote - saved from WLED's own pages, or left there by
        // whoever set it up - and listing those would offer a reader a choice between their own
        // scenes and a handful of names that mean nothing to them. A timer already pointing at one
        // still has to read back as itself rather than as an empty box, so those names are kept.
        known = known.Concat(_firedByTimers);

        return
        [
            .. known
                .Where(name => !string.IsNullOrWhiteSpace(name) && TimedSwitch.SwitchIn(name) is null)
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                .Select(name => (name, SwatchFor(name))),
        ];
    }

    /// <summary>
    /// The scenes the house can be told to come back to.
    /// </summary>
    /// <remarks>
    /// The house's own, plus whatever the controllers are already booting into - which is the same
    /// list a timer offers, for the same reasons, plus the boot presets. Kept separate from
    /// <see cref="ScenesATimerCanName"/> so that reading a boot preset does not quietly add a name
    /// to the timetable's picker, where it would look like a scene this app can put anywhere.
    /// </remarks>
    private IReadOnlyList<(string Name, IBrush? Swatch)> ScenesTheHouseCanComeBackTo()
    {
        IEnumerable<string> known = Project.Scenes.Select(scene => scene.Name).Concat(_bootedInto);

        return
        [
            .. known
                .Where(name => !string.IsNullOrWhiteSpace(name) && TimedSwitch.SwitchIn(name) is null)
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                .Select(name => (name, SwatchFor(name))),
        ];
    }

    /// <summary>
    /// Which of the offered choices a controller's boot state reads back as, or null when none of
    /// them says what it is doing.
    /// </summary>
    /// <remarks>
    /// Null happens for a real controller: one booting into a slot whose preset this app cannot name
    /// - deleted, or saved from WLED's own pages under a name nothing here knows. The picker is left
    /// empty rather than guessed at, and <see cref="WriteBootStateAsync"/> writes nothing while it
    /// is empty, so an unrecognised boot preset is left alone instead of being overwritten by the
    /// nearest thing in the list.
    /// </remarks>
    private static BootChoice? Matching(
        (DeviceViewModel Device, BootState State, string? Holds) read,
        IReadOnlyList<BootChoice> offered)
    {
        if (!read.State.FromPreset)
        {
            return read.State.LightsUp ? BootChoice.Lit : BootChoice.Dark;
        }

        return read.Holds is { Length: > 0 } name
            ? offered.FirstOrDefault(
                choice => string.Equals(choice.Scene, name, StringComparison.CurrentCultureIgnoreCase))
            : null;
    }

    /// <summary>
    /// A band of colour for a scene, so a timetable can be read by looking as well as by reading.
    /// </summary>
    /// <remarks>
    /// The first segment in the scene whose palette this app can resolve decides it. Not an average
    /// of the whole house: a scene that is deep red on the roof and warm white under the stairs
    /// averages to a muddy pink that matches nothing on the house, and the point of the chip is to
    /// be recognised rather than to be accurate.
    /// <para>
    /// Null when nothing can be resolved - a scene named by a timer but never loaded here, or one
    /// whose segments carry no palette. An empty space says "not known"; a grey box would say "this
    /// scene is grey".
    /// </para>
    /// </remarks>
    private IBrush? SwatchFor(string sceneName)
    {
        Scene? scene = Project.Scenes.FirstOrDefault(
            s => string.Equals(s.Name, sceneName, StringComparison.CurrentCultureIgnoreCase));

        if (scene is null)
        {
            return null;
        }

        // A scene that runs a playlist looks like what the playlist starts with.
        if (scene.Playlists.FirstOrDefault() is { Key: { } runs, Value: { } list } &&
            Project.FindPlaylist(list) is { } playlist)
        {
            return PlaylistPlan.On(Project, playlist, runs) is { Count: > 0 } steps
                ? SwatchFor(steps[0].Scene.Name)
                : null;
        }

        IBrush? plain = null;

        foreach ((string segmentId, SceneEntry entry) in scene.Segments)
        {
            Appearance worn = Project.Wearing(entry);

            if (Project.Segments.FirstOrDefault(
                    run => string.Equals(run.Id, segmentId, StringComparison.Ordinal))
                is not { ControllerKey: { } key })
            {
                continue;
            }

            // A dark run is not what the scene looks like, whatever palette it was left holding.
            if (worn.On == false || worn.Brightness == 0)
            {
                continue;
            }

            if (worn.Pixels is { Count: > 0 } leds)
            {
                return LedByLed(leds);
            }

            // A pattern or a split is several sets of colors, and the stretch's own are left over.
            if (worn is { Pattern.Count: > 0 } or { Split.Count: > 0 } &&
                Project.Segments.First(run => run.Id == segmentId) is { } stretch &&
                SceneResolver.Layered(stretch, worn) is { Count: > 0 } several)
            {
                return SideBySide(
                    several.Select(one => (one, Describe(stretch, one, DeviceFor(stretch), palettes: PalettesOn(key)))));
            }

            // Palette 0 is "Default" - the effect's own choice, which for Solid is the run's colour.
            // Looked up as a gradient it came back as WLED's rainbow, so Stairs white, one run of
            // plain white, wore a rainbow chip. Its colour is the better answer, and is taken below.
            if (worn.Palette is int id && id > 0 && PalettesOn(key) is { } held &&
                held.TryGetValue(id, out WledPalette? palette))
            {
                return GradientOf(
                    palette,
                    worn.Primary ?? RgbColor.White,
                    worn.Secondary ?? RgbColor.Black,
                    worn.Tertiary ?? RgbColor.Black);
            }

            // Kept in case no segment turns out to have a palette: a solid colour is a poorer
            // answer than a gradient and a much better one than nothing.
            if (plain is null && worn.Primary is { } only && only != RgbColor.Black)
            {
                plain = new SolidColorBrush(Color.FromRgb(only.R, only.G, only.B));
            }
        }

        return plain;
    }

    /// <summary>The slot that controller keeps a named scene in, if it keeps one at all.</summary>
    private static int? SlotOf(DeviceViewModel device, string name) =>
        device.Presets.FirstOrDefault(
            p => p.Id > 0 && string.Equals(p.DisplayName, name, StringComparison.Ordinal))?.Id;

    /// <summary>
    /// Folds the switch timers the controllers reported into one row each.
    /// <para>
    /// A switch row is written to every controller, so reading the timetables back gives one copy
    /// per box - and showing them separately would invite editing one and not the other, which is
    /// the state the whole-house row exists to make unreachable. Rows that agree on everything but
    /// which box they came from are one row. Rows that do not agree are left alone and shown as
    /// they are, because that is a disagreement worth seeing rather than quietly picking a winner.
    /// </para>
    /// </summary>
    private static List<ScheduleRow> Collapse(List<ScheduleRow> rows)
    {
        var shown = new List<ScheduleRow>();
        var seen = new HashSet<(string? Target, SunTrigger Sun, int Hour, int Minute, bool Enabled,
            int Days, int StartMonth, int StartDay, int EndMonth, int EndDay)>();

        foreach (ScheduleRow row in rows)
        {
            if (seen.Add(row.Shape))
            {
                shown.Add(row);
            }
        }

        return shown;
    }

    /// <summary>
    /// Opens the timetable, and puts it back if the answer is Cancel.
    /// </summary>
    /// <remarks>
    /// Put back rather than re-read: re-reading would go to the controllers, which would also throw
    /// away any line changed before this was opened and not yet saved. Cancel should undo what this
    /// window did and nothing else.
    /// </remarks>
    /// <summary>Opens the days-and-dates rule for one timer.</summary>
    /// <remarks>
    /// A seam like the others, so a test can answer the window without one being shown.
    /// </remarks>
    public Func<ScheduleRow, Task>? ShowTimerRule { get; set; }

    [RelayCommand]
    private async Task EditTimerRuleAsync(ScheduleRow? row)
    {
        if (row is null || ShowTimerRule is not { } show)
        {
            return;
        }

        await show(row);

        ScheduleChanged = TimetableDiffers();
    }

    /// <summary>The timetable as the controllers last said it, one line per row, for comparing with.</summary>
    private string _timetableAsRead = string.Empty;

    /// <summary>
    /// What the rows on screen say, reduced to what saving would write.
    /// </summary>
    private string TimetableAsShown() =>
        string.Join("\n", Schedule.Select(row =>
            $"{row.Enabled}|{row.Trigger?.Sun}|{row.Hour}|{row.Minute}|{row.Preset?.Name}|" +
            $"{row.DaysOfWeek}|{row.StartMonth}/{row.StartDay}-{row.EndMonth}/{row.EndDay}"));

    /// <summary>
    /// True when the timetable on screen differs from the one read off the controllers.
    /// </summary>
    /// <remarks>
    /// Compared rather than flagged. It used to count any notification from any row as an edit, and
    /// a row is told things nobody typed - the timer window's own controls write their values back
    /// as they are laid out - so "the timetable" turned up in the unsaved list without a line of it
    /// having been touched. An edit that is undone by hand also stops counting.
    /// </remarks>
    private bool TimetableDiffers() =>
        !string.Equals(TimetableAsShown(), _timetableAsRead, StringComparison.Ordinal);

    [RelayCommand]
    private async Task OpenScheduleAsync()
    {
        if (ShowSchedule is not { } show)
        {
            return;
        }

        List<ScheduleRow> before = [.. Schedule];
        List<(bool Enabled, int Hour, int Minute, PresetChoice? Preset, TriggerChoice? Trigger)> was =
            [.. before.Select(r => (r.Enabled, r.Hour, r.Minute, r.Preset, r.Trigger))];

        bool changedBefore = ScheduleChanged;

        if (await show())
        {
            return;
        }

        Schedule.Clear();

        for (int at = 0; at < before.Count; at++)
        {
            ScheduleRow row = before[at];
            (row.Enabled, row.Hour, row.Minute, row.Preset, row.Trigger) = was[at];
            Schedule.Add(row);
        }

        ScheduleChanged = changedBefore;
    }

    /// <summary>Adds a line, set to turn the house off, which is the timer most houses want first.</summary>
    [RelayCommand]
    private void AddScheduleEntry()
    {
        if (!Devices.Any(d => d.DeviceKey is not null))
        {
            Status = "No controller to put a timer on yet.";
            return;
        }

        var row = new ScheduleRow
        {
            Presets = PresetChoice.Offered(ScenesATimerCanName()),
            Hour = 22,
            Minute = 30,
            Preset = PresetChoice.Switches[0],
        };

        row.PropertyChanged += (_, _) => ScheduleChanged = TimetableDiffers();

        Schedule.Add(row);
        ScheduleChanged = TimetableDiffers();
    }

    /// <summary>
    /// Writes the presets the whole-house timers fire, and reports which slot each landed in.
    /// <para>
    /// Only the ends of the switch actually in use are written, so a house with no on/off timer
    /// never gets a preset it did not ask for. They go through the same publisher as scenes, which
    /// means a second save replaces the one it wrote before instead of filling the box with copies,
    /// and something a person put in that slot themselves is not quietly overwritten.
    /// </para>
    /// </summary>
    private async Task<Dictionary<(string Key, bool On), int>> WriteSwitchPresetsAsync()
    {
        var slots = new Dictionary<(string Key, bool On), int>();

        bool[] wanted = [.. Schedule.Select(row => row.SwitchOn).OfType<bool>().Distinct()];

        if (wanted.Length == 0)
        {
            return slots;
        }

        // Every controller at once, each preset file read once and written once at most.
        await OnEveryControllerAsync(async device =>
        {
            if (device.DeviceKey is not { } key)
            {
                return false;
            }

            await using PresetBook book = await PresetBook.OpenAsync(device.Host);

            foreach (bool on in wanted)
            {
                ScenePublication written = await ScenePublisher.PublishAsync(key, book, TimedSwitch.For(on));

                lock (slots)
                {
                    slots[(key, on)] = written.Slot;
                }
            }

            if (!await book.FlushAsync())
            {
                return false;
            }

            // Reading the timetable back names the slot, and naming it is how the row knows it is
            // the switch rather than a scene nobody chose. The preset that was just written is not
            // in this list until it is read again, so without this the line reappears as two - one
            // per controller - pointing at a preset with the app's own name on it.
            await device.Device.RefreshPresetsAsync();
            return true;
        });

        return slots;
    }

    /// <summary>Drops an entry. It is not gone from the controller until the timetable is saved.</summary>
    [RelayCommand]
    private void RemoveScheduleEntry(ScheduleRow? row)
    {
        if (row is not null && Schedule.Remove(row))
        {
            ScheduleChanged = TimetableDiffers();
        }
    }

    /// <summary>
    /// Writes each controller's timetable back.
    /// <para>
    /// Every controller that has rows gets written, including ones whose rows did not change -
    /// the entries are stored by position, so a controller has to be sent its whole timetable or
    /// the slots nobody mentioned keep running what they used to.
    /// </para>
    /// </summary>
    /// <summary>
    /// Writes the house's timetable to every controller.
    /// <para>
    /// Not a command and not a button. A timetable is part of the description of the house, like
    /// the segments and the scenes, so it goes out when that does rather than needing to be saved
    /// on its own - one save, or people reasonably believe they have saved when they have not.
    /// </para>
    /// <para>
    /// Every connected controller is written, including ones whose lines did not change: the
    /// entries are stored by position, so a controller has to be sent its whole timetable or the
    /// slots nobody mentioned keep running what they used to.
    /// </para>
    /// </summary>
    /// <returns>How many controllers were actually written to.</returns>
    private async Task<int> WriteScheduleAsync()
    {
        int taken = 0;

        {
            // The switch presets first, because the preset a line fires has to exist on a
            // controller before a timer there can point at it - and which slot it lands in is the
            // controller's answer, not ours.
            Dictionary<(string Key, bool On), int> switches = await WriteSwitchPresetsAsync();

            taken = await OnEveryControllerAsync(async device =>
            {
                if (device.DeviceKey is not { } key)
                {
                    return false;
                }

                var entries = new List<ScheduledChange>();

                foreach (ScheduleRow row in Schedule)
                {
                    // Each line, resolved against this box. The switch lands wherever it was
                    // written; a scene is found by the name it was picked by, which is the only
                    // thing the two controllers agree on.
                    //
                    // A scene that says nothing about this controller has no slot here, so the line
                    // is simply not written to it - and that box is left alone at that time of day.
                    // "Twinkle both" leaves South alone, so a timer firing it leaves South alone;
                    // writing the scene here anyway would resolve to "off" and turn South off every
                    // evening, which is not what the scene does and not what the timer said.
                    int? slot = row.SwitchOn is { } on
                        ? switches.TryGetValue((key, on), out int written) ? written : null
                        : row.Preset is { Name: { } name } ? SlotOf(device, name) : null;

                    if (slot is { } found)
                    {
                        entries.Add(row.ToChange(found));
                    }
                }

                return await new WledConfigClient(device.Host).SetScheduleAsync(entries);
            });

            ScheduleChanged = false;
            await LoadScheduleAsync();
        }

        return taken;
    }

    /// <summary>
    /// Tells every controller what to come back to after a power cut.
    /// <para>
    /// Not a command and not a button, for the same reason the timetable is neither: it is part of
    /// the description of the house, so it goes out when that does.
    /// </para>
    /// <para>
    /// After the scenes and after the timetable. A boot preset is a slot, so the preset has to be on
    /// the controller before this can be pointed at it - and unlike a timer, a boot preset aimed at
    /// an empty slot is not visibly wrong anywhere. It simply does nothing, months later, in the
    /// dark.
    /// </para>
    /// </summary>
    /// <returns>
    /// How many controllers were written to, and anything that went wrong, per controller.
    /// </returns>
    private async Task<(int Written, List<string> Trouble)> WriteBootStateAsync()
    {
        var trouble = new List<string>();

        // Nothing picked means nothing to say. A controller booting into a preset this app cannot
        // name reads back as an empty picker, and writing then would replace a setting somebody
        // meant with the app's own idea of a default.
        if (ComesBackTo is not { } wanted)
        {
            return (0, trouble);
        }

        int taken = await OnEveryControllerAsync(async device =>
        {
            int slot = BootState.NoPreset;

            if (wanted.Scene is { } name)
            {
                // A scene that says nothing about this controller has no slot on it, so that box is
                // left coming back to whatever it came back to before. The same rule the timetable
                // keeps: a scene covering only the roofline should not decide what the other
                // controller does with its morning.
                if (SlotOf(device, name) is not { } found)
                {
                    return false;
                }

                slot = found;
            }

            try
            {
                var state = new BootState(
                    LightsUp: wanted.LightsUp,
                    Brightness: (int)Math.Round(BootBrightness),
                    PresetId: slot);

                return await new WledConfigClient(device.Host).SetBootStateAsync(state);
            }
            catch (Exception ex) when (ex is WledException or HttpRequestException or TaskCanceledException)
            {
                // Said rather than thrown. One controller refusing this is not a reason to abandon
                // a save that has already written the layout, the scenes and the timetable - but it
                // is absolutely a reason to say so, because nothing else will ever mention it.
                lock (trouble)
                {
                    trouble.Add($"{device.DisplayName} would not take what to come back to: {ex.Message}");
                }

                return false;
            }
        });

        BootStateChanged = false;

        return (taken, trouble);
    }

    /// <summary>
    /// Each controller's effect list, keyed by controller, so the photo can tell which effect a
    /// preset's number actually names on the box that stores it.
    /// <para>
    /// Worked out on demand rather than stored, so anything bound to it only sees a change when
    /// something says so - and for a while nothing did, because <see cref="AddDeviceAsync"/> did not
    /// start listening to a controller until after it had finished connecting, which is when a
    /// controller reports its effect list. Reading this afterwards always gave the right answer, and
    /// the photo never read it again. Guarded now by a test that watches for the announcement rather
    /// than for the value.
    /// </para>
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> EffectNames =>
        Devices
            .Where(d => d.DeviceKey is not null && d.Effects.Count > 0)
            .ToDictionary(
                d => d.DeviceKey!,
                d => (IReadOnlyList<string>)[.. d.Effects],
                StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Tells anything bound to <see cref="EffectNames"/> to read it again.
    /// <para>
    /// Raised when a controller reports its effect list, and again when one is dropped - a controller
    /// leaving changes the answer as surely as one arriving, and nothing else would say so.
    /// </para>
    /// </summary>
    private void AnnounceEffectNames() => OnPropertyChanged(nameof(EffectNames));

    /// <summary>
    /// Each controller's frame time in milliseconds. Anything that trails, fades or decays does so
    /// once a frame, so this is what decides how long a trail looks.
    /// </summary>
    [ObservableProperty] private IReadOnlyDictionary<string, ControllerTiming>? _frameTimes;

    /// <summary>
    /// The best rate seen from each controller while something was actually moving on it.
    /// <para>
    /// Kept for the session rather than stored: it is a fact about the strip, not a setting, and
    /// it costs one reading to recover. Held because the lights are usually off while a scene is
    /// being looked at, and a strip showing nothing reports almost nothing.
    /// </para>
    /// </summary>
    private readonly Dictionary<string, int> _measuredFrameTimes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Works out how fast each controller draws.
    /// <para>
    /// Asked of the strip rather than of its configuration. <c>hw.led.fps</c> is 0 on both
    /// controllers here, which is WLED's "unlimited" setting - so there is no configured rate to
    /// read even if it were the right thing to read, and they run at 107 and 96 because that is how
    /// fast the wire lets them. Taking the configured figure for the effect rate made every fading
    /// effect four times too slow, which nothing noticed until an effect that decays per frame was
    /// ported.
    /// </para>
    /// <para>
    /// The configured rate is still worth reading, for the other frame time: WLED's
    /// <c>FRAMETIME</c> comes from it, and a handful of effects use that as a constant. Unlimited
    /// makes it 2 ms, against the 9 a frame really takes.
    /// </para>
    /// <para>
    /// A reported rate is only believed while something is moving: WLED does not re-clock a frame
    /// that has not changed, so a static effect reports single figures. Failing that, the LED count
    /// gives it away — clocking a strip out is 30 microseconds a pixel and that is most of a frame.
    /// </para>
    /// </summary>
    private async Task LoadFrameTimesAsync()
    {
        var times = new Dictionary<string, ControllerTiming>(StringComparer.OrdinalIgnoreCase);

        foreach (DeviceViewModel device in Devices)
        {
            if (device.DeviceKey is not { } key)
            {
                continue;
            }

            try
            {
                using var client = new WledClient(device.Host);
                WledInfo? info = await client.GetInfoAsync();
                int? reported = info?.Leds?.Fps;

                if (FrameTime.IsAnimating(reported))
                {
                    _measuredFrameTimes[key] = FrameTime.FromFps(reported!.Value);
                }

                int leds = info?.Leds?.Count ?? device.Capabilities?.LedCount ?? 0;

                int? configured = await new WledConfigClient(device.Host).GetTargetFpsAsync();

                times[key] = new ControllerTiming(
                    _measuredFrameTimes.TryGetValue(key, out int measured)
                        ? measured
                        : FrameTime.EstimateMilliseconds(leds),
                    FrameTime.Constant(configured),
                    device.ColorCorrection ?? true);
            }
            catch (Exception ex) when (ex is WledException or HttpRequestException or TaskCanceledException)
            {
                // Unreachable for the moment. Whatever was worked out last time still stands, and
                // a run with nothing at all falls back to the estimate at the next reading.
                if (_measuredFrameTimes.TryGetValue(key, out int measured))
                {
                    times[key] = new ControllerTiming(measured, FrameTime.MinimumFrameDelay, device.ColorCorrection ?? true);
                }
                else if (FrameTimes?.TryGetValue(key, out ControllerTiming before) == true)
                {
                    times[key] = before;
                }
            }
        }

        if (times.Count > 0)
        {
            await Dispatcher.UIThread.InvokeAsync(() => FrameTimes = times);
        }
    }

    /// <summary>The gradients the controller behind a run holds, or nothing if it has not answered.</summary>
    public IReadOnlyDictionary<int, WledPalette>? PalettesOn(string? controllerKey) =>
        controllerKey is not null && Palettes is { } all &&
        all.TryGetValue(controllerKey, out IReadOnlyDictionary<int, WledPalette>? found)
            ? found
            : null;

    /// <summary>
    /// Reads the palette gradients from every controller.
    /// <para>
    /// Every controller, not the first one that answers. The built-in palettes really are firmware
    /// data and the same everywhere, but a controller's own uploaded palettes are not: they are
    /// numbered down from 255 and mean whatever that box was given. Reading one controller and
    /// using it for the house meant a run on a custom palette drew flat whenever the controller
    /// that answered first was not the one holding it - intermittently, depending on which
    /// answered first.
    /// </para>
    /// </summary>
    internal async Task LoadPalettesAsync()
    {
        var byController = new Dictionary<string, IReadOnlyDictionary<int, WledPalette>>(
            StringComparer.OrdinalIgnoreCase);

        var files = new Dictionary<string, List<byte[]>>(StringComparer.OrdinalIgnoreCase);

        foreach (DeviceViewModel device in Devices)
        {
            if (device.DeviceKey is not { } key)
            {
                continue;
            }

            try
            {
                IReadOnlyDictionary<int, WledPalette> loaded =
                    await WledPalettes.LoadAsync(device.Host);

                if (loaded.Count > 0)
                {
                    byController[key] = loaded;
                }

                // The files as well as the gradients. palx reports what the firmware expanded, which
                // is enough to draw with and not enough to copy: carrying a palette to the other
                // controller means carrying its file.
                using var palettes = new WledFileSystemClient(device.Host);
                files[key] = await CustomPaletteCopier.ReadAllAsync(palettes);
            }
            catch (Exception ex) when (ex is WledException or HttpRequestException or TaskCanceledException)
            {
                // That controller's runs fall back to flat color; the rest of the house is fine.
            }
        }

        if (byController.Count == 0)
        {
            return;
        }

        // Published on the UI thread, and the pickers refilled as a separate step rather than from
        // the property's own changed callback. A callback that throws - which one touching a bound
        // collection off-thread does - takes the change notification down with it, so the canvas
        // would never hear that the palettes arrived at all.
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _controllerGradients = byController;
            _paletteFiles = files;

            TakeInControllerPalettes();
            RebuildPaletteGradients();
        });
    }

    /// <summary>
    /// Takes every palette a controller holds that the house does not know yet into the house's
    /// palettes - the ones from before palettes were the house's, and any uploaded through WLED's
    /// own editor since.
    /// </summary>
    /// <remarks>
    /// Only into a layout that has been loaded. At startup the palettes are read before the layout
    /// is, and taking them into the empty one standing in for it would lose them the moment the real
    /// one arrived - so this runs again once it has. It is a change to the layout, so it waits for
    /// Save like any other.
    /// </remarks>
    private void TakeInControllerPalettes()
    {
        if (!Project.IsConfigured || _paletteFiles.Count == 0)
        {
            return;
        }

        if (HousePalettes.Import(Project, _paletteFiles, key => DeviceFor(key)?.DisplayName))
        {
            HasUnsavedChanges = true;
            Status = "Took the controllers' own palettes into the house's palettes. Save to keep them.";
        }
    }

    /// <summary>What each controller reported from /json/palx, by its own numbers.</summary>
    private IReadOnlyDictionary<string, IReadOnlyDictionary<int, WledPalette>> _controllerGradients =
        new Dictionary<string, IReadOnlyDictionary<int, WledPalette>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Publishes each controller's gradients with the house's palettes laid over them under their
    /// house numbers, so the photo, the swatches and the previews can draw a scene that names one
    /// before any controller has been given it.
    /// </summary>
    internal void RebuildPaletteGradients()
    {
        var combined = new Dictionary<string, IReadOnlyDictionary<int, WledPalette>>(
            StringComparer.OrdinalIgnoreCase);

        IEnumerable<string> keys = _controllerGradients.Keys
            .Concat(Devices.Select(d => d.DeviceKey).OfType<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (string key in keys)
        {
            var gradients = new Dictionary<int, WledPalette>(
                _controllerGradients.GetValueOrDefault(key) ?? new Dictionary<int, WledPalette>());

            foreach (HousePalette palette in Project.Palettes)
            {
                gradients[palette.Id] = new WledPalette { Stops = palette.Gradient };
            }

            // And under the controller's own numbers for the ones it holds, so what it reports it is
            // showing draws right even before /json/palx has been read again after a palette was
            // written to it.
            if (_paletteFiles.TryGetValue(key, out List<byte[]>? files))
            {
                for (int slot = 0; slot < files.Count; slot++)
                {
                    int id = CustomPaletteCopier.IdForSlot(slot);

                    if (!gradients.ContainsKey(id) && CustomPaletteFile.Parse(files[slot]) is { Count: >= 2 } stops)
                    {
                        gradients[id] = new WledPalette { Stops = stops };
                    }
                }
            }

            combined[key] = gradients;
        }

        Palettes = combined;
        RefreshSegmentPickers(SelectedSegment);
    }

    private IReadOnlyDictionary<string, WledState>? _pendingStates;

    partial void OnSelectedPresetChanged(HousePreset? value)
    {
        RebuildPresetDetails(value);
        OnPropertyChanged(nameof(PresetCoverage));

        // Set by the apply path re-pointing the list at the merged entry it just created. Acting
        // on that would apply the preset a second time.
        if (_applyingPreset)
        {
            return;
        }

        _presetIsPending = value is not null && !LiveSync;
        RebuildPendingStates();

        if (value is null)
        {
            return;
        }

        if (LiveSync)
        {
            Dispatcher.UIThread.Post(async void () => await ApplyPresetAsync(value));
            return;
        }

        Status = $"'{value.Name}' is on the photo. The lights have not changed \u2014 press Send when you want it.";
    }

    /// <summary>
    /// Rebuilds what the photo draws: the house as the controllers last reported it, with the
    /// chosen preset and then every held-back edit laid over the top, in that order.
    /// <para>
    /// Laid over a copy rather than merged into the live states, because the live states are what
    /// the app falls back to the moment any of this is sent or discarded.
    /// </para>
    /// </summary>
    private void RebuildPendingStates()
    {
        // Two kinds of held-back change, and only one of them is anybody's business. Sync being off
        // is something the reader chose and undoes with a button, so it gets the banner; the house
        // being switched off is already on the switch beside it, so it gets nothing.
        _hasPendingChanges = !LiveSync && (_presetIsPending || _heldPatches.Count > 0);

        if (!_hasPendingChanges && _darkPatches.Count == 0)
        {
            _pendingStates = null;
            RebuildSceneStates();
            OnPropertyChanged(nameof(HasPendingChanges));
            RefreshAppOnly();
            RefreshPreview();
            ReadSceneFromHouse();
            return;
        }

        var states = new Dictionary<string, WledState>(StringComparer.OrdinalIgnoreCase);

        foreach (KeyValuePair<string, WledState> live in ControllerStates)
        {
            states[live.Key] = live.Value.Clone();
        }

        if (_presetIsPending && SelectedPreset is { } preset)
        {
            foreach (PresetPlacement placement in preset.Placements)
            {
                // A preset replaces a controller's look rather than adding to it, so this is not
                // a merge; the controllers it says nothing about keep showing what they are doing.
                states[placement.ControllerKey] = new WledState
                {
                    On = placement.Preset.On ?? true,
                    Brightness = placement.Preset.Brightness ?? 255,
                    Segments = placement.Preset.Segments,
                }.Clone();
            }
        }

        foreach (KeyValuePair<string, WledState> held in _heldPatches.Concat(_darkPatches))
        {
            // Including the ones waiting for the house to come on, which the panel has to be able
            // to read back or it forgets what was just chosen. Everything in the editor - the
            // swatches, the pickers, the sliders, the preview - is drawn from here, and leaving
            // these out meant clicking away from a segment edited in the dark and clicking back
            // showed the controller's old settings instead.
            //
            // It does not light the photo. Darkness is carried by On, which these never touch, so
            // the merged state is still a switched-off controller that happens to know what it will
            // be showing.
            if (states.TryGetValue(held.Key, out WledState? state))
            {
                state.MergeFrom(held.Value);
            }
            else
            {
                states[held.Key] = held.Value.Clone();
            }
        }

        _pendingStates = states;
        RebuildSceneStates();
        OnPropertyChanged(nameof(HasPendingChanges));
        RefreshAppOnly();
        RefreshPreview();
        ReadSceneFromHouse();
    }

    private void RebuildPresetDetails(HousePreset? preset)
    {
        PresetDetails.Clear();

        if (preset is null)
        {
            return;
        }

        foreach (PresetPlacement placement in preset.Placements)
        {
            DeviceViewModel? device = DeviceFor(placement.ControllerKey);

            foreach (Segment run in Project.SegmentsOn(placement.ControllerKey))
            {
                int segmentId = Project.WledSegmentIdFor(run);
                WledSegment? wled = placement.Preset.Segments?
                    .FirstOrDefault(s => s.Id == segmentId && !s.IsPlaceholder);

                if (wled is null)
                {
                    continue;
                }

                PresetDetails.Add(Describe(
                    run, wled, device, placement.Preset.On != false, placement.Preset.Brightness));
            }
        }
    }

    /// <summary>
    /// A card for a segment the open scene says nothing about.
    /// </summary>
    /// <remarks>
    /// Only reached for a scene with <see cref="Scene.UnlistedSegmentsOff"/> off, which is what
    /// adopting a WLED preset produces: a preset speaks only of the segments it lists. Resolving one
    /// of those sends the segment its geometry and nothing else, and WLED merges that into what is
    /// already there - so the segment really does carry on as it was, which is what the card says.
    /// A scene captured here is the other way round: it accounts for every segment, and switches off
    /// the ones it does not light. That is a description rather than a silence, so those get an
    /// "off" card and never reach this.
    /// </remarks>
    private static PresetDetail NotInScene(Segment run) =>
        Nothing(run, PresetDetail.LeftAlone);

    /// <summary>A card for a segment the controller has no segment cut for.</summary>
    private static PresetDetail NotCut(Segment run) =>
        Nothing(run, PresetDetail.NotCutOnTheController);

    private static PresetDetail Nothing(Segment run, string aside) => new(
        run.Name,
        Effect: string.Empty,
        Palette: string.Empty,
        Motion: string.Empty,
        PrimarySwatch: Brushes.Transparent,
        SecondarySwatch: Brushes.Transparent,
        HasSecondary: false,
        Fidelity: string.Empty,
        IsOff: false,
        Aside: aside);

    /// <param name="controllerOn">
    /// Whether the controller this segment is on is switched on at all. A segment carries its own
    /// switch, and the two are independent: a controller that is off still reports segments that say
    /// they are on, and describing one of those as showing Colorwaves is describing something nobody
    /// can see. The photo has always known this - it draws a run on a sleeping controller unlit - so
    /// a card that did not would put two answers to the same question on one screen.
    /// </param>
    /// <param name="controllerBrightness">
    /// What the controller is turned up to, where zero is as dark as switched off. WLED's own Off
    /// preset is built this way - brightness nothing, segments left alone - so this is not a corner
    /// case but the ordinary way a house is put to bed, and without it opening that scene listed
    /// every segment as running an effect.
    /// </param>
    internal static PresetDetail Describe(
        Segment run,
        WledSegment wled,
        DeviceViewModel? device,
        bool controllerOn = true,
        byte? controllerBrightness = null,
        IReadOnlyDictionary<int, WledPalette>? palettes = null)
    {
        // A preset can turn a segment off, and several here do - that is what "Stairs white" is for.
        // Its stored effect, palette and color are all still in the preset, so describing them
        // without saying this promised an animation the house was never going to show.
        //
        // Turned down to nothing counts as off, at either level, which is the rule the photo has
        // always drawn by: it folds both brightnesses into the color and stops calling a run lit
        // once there is nothing left of it.
        bool isOff = !controllerOn
            || wled.On == false
            || controllerBrightness == 0
            || wled.Brightness == 0;

        // Several segments on one stretch: the card has room for one line, so it names what they run
        // and how many there are, with all their colors side by side. The editor has the rest.
        if (!isOff && wled.Layers is { Count: > 0 } layers)
        {
            PresetDetail[] each =
                [.. layers.Select(layer => Describe(run, layer.Look, device, palettes: palettes))];
            PresetDetail first = each[0];
            string[] effects = [.. each.Select(d => d.Effect).Distinct(StringComparer.Ordinal)];
            string shown = effects.Length > 3
                ? string.Join(", ", effects.Take(3)) + "…"
                : string.Join(" + ", effects);

            return first with
            {
                Effect = each.Length == 1 ? shown : $"{shown}, {each.Length} segments",
                PaletteSwatch = SideBySide(layers.Select(layer => layer.Look).Zip(each)),
                HasPrimary = false,
                HasSecondary = false,
            };
        }

        // A color for each LED: those are what it shows, and the Solid underneath them is only there
        // for WLED. Its own color is whatever was left in it, which drew the bar in black.
        if (!isOff && wled.Individual is { Length: > 0 } individual)
        {
            return new PresetDetail(
                run.Name,
                "Each LED its own color",
                Palette: string.Empty,
                Motion: "does not move",
                PrimarySwatch: Brushes.Transparent,
                SecondarySwatch: Brushes.Transparent,
                HasSecondary: false,
                Fidelity: string.Empty,
                IsOff: false,
                HasPrimary: false,
                PaletteSwatch: LedByLed(individual.Take(Math.Max(run.Count, 1))));
        }

        string effectName = wled.Effect is { } fx
            ? device is not null && fx < device.Effects.Count ? device.Effects[fx] : $"Effect {fx}"
            : "unchanged";

        // WLED's palette 0 is called "Default", which names nothing: it means the effect picks its
        // own colors, which is what an effect does unless told otherwise. Printing the word told the
        // reader that the ordinary case was in force, in a vocabulary belonging to the firmware.
        string palette = wled.Palette is { } pal and not 0
            ? device?.Device.PaletteName(pal) ?? $"Palette {pal}"
            : string.Empty;

        // The swatches have to be the colors the photo will draw, or the two disagree in front of
        // the reader. Two things made them differ.
        //
        // The effect may read no color slots at all: Flow declares its colors section empty and
        // draws entirely from the palette, so the green and magenta stored on the segment were
        // shown beside a photo that used neither.
        EffectMetadata effect = device is not null && wled.Effect is { } id
            ? device.Device.MetadataFor(id)
            : EffectMetadata.Unknown;

        // Which slots it reads, and never "how many colors the segment happens to carry": WLED
        // reports three on every segment, so that question answered 2 for Solid and put a black
        // square beside the pink one.
        IReadOnlyList<int> reads = SlotsRead(
            device is not null && wled.Effect is { } fx2 && fx2 < device.Effects.Count
                ? device.Effects[fx2]
                : null,
            effect,
            wled.Palette,

            // Nothing known at all, which is what an unreachable controller gives for every row:
            // show what the segment is carrying rather than deciding it reads none, because "we do
            // not know" blanking every swatch is the worse of the two wrong answers here.
            wled.Colors is { Length: > 1 } ? [0, 1] : [0]);

        // Not dimmed by the controller's brightness, though the photo is. That was tried and it is
        // wrong here: this list is a picker, and North sitting at 38 of 255 turned every row in it
        // the same near-black, so no two could be told apart. How dim the house is belongs to the
        // slider above, which says it once for all of them, and to the photo, which shows it.
        // The first two it reads, in its own order, rather than slots 1 and 2 regardless. An effect
        // that reads only the background shows the background, not a square of whatever is sitting
        // unread in slot 1.
        RgbColor primary = ColorIn(wled, reads.Count > 0 ? reads[0] : -1);
        RgbColor secondary = ColorIn(wled, reads.Count > 1 ? reads[1] : -1);

        // Only for an effect that said it reads the palette. An effect that declared nothing gets
        // every color control, but a gradient it may well ignore is a picture rather than a
        // control, and a wrong picture is worse than none.
        IBrush? gradient = effect.Declared && effect.UsesPalette
            ? Gradient(wled, palettes)
            : null;

        // Only when the photo is standing in for the effect rather than running it. The other half
        // of this used to be printed too - "drawn from the effect itself" - on the great majority of
        // cards, where it announced that nothing was wrong. A caveat is worth a line; its absence
        // is not.
        bool exact = device is not null && EffectLibrary.Find(wled.Effect, device.Effects) is not null;

        // Nothing to own up to on a card that is describing darkness. A segment that is off has no
        // effect to stand in for, so "approximated on the photo" read as a caveat about nothing.
        string fidelity = exact || isOff ? string.Empty : "approximated on the photo";

        return new PresetDetail(
            run.Name,
            effectName,
            palette,
            DescribeMotion(wled),
            new SolidColorBrush(Color.FromRgb(primary.R, primary.G, primary.B)),
            new SolidColorBrush(Color.FromRgb(secondary.R, secondary.G, secondary.B)),
            reads.Count > 1,
            fidelity,
            isOff,
            HasPrimary: reads.Count > 0,
            PaletteSwatch: gradient);
    }

    /// <summary>
    /// The colors of several segments in one bar, a band each: the palette where a segment is on one,
    /// and its color where it is not.
    /// </summary>
    private static IBrush SideBySide(IEnumerable<(WledSegment Wled, PresetDetail Detail)> segments)
    {
        (WledSegment Wled, PresetDetail Detail)[] each = [.. segments];
        var stops = new GradientStops();

        for (int i = 0; i < each.Length; i++)
        {
            (WledSegment wled, PresetDetail detail) = each[i];

            // "* Color 1" is the color, known without the controller's palettes having been read. And
            // "Default" is the color too, for an effect that reads one.
            bool plain = wled.Palette == SceneResolver.ColorOnePalette ||
                         (wled.Palette is null or 0 && detail.HasPrimary);

            RgbColor own = ColorIn(wled, 0);
            GradientStops band = !plain && detail.PaletteSwatch is LinearGradientBrush held
                ? held.GradientStops
                : [new GradientStop(Color.FromRgb(own.R, own.G, own.B), 0), new GradientStop(Color.FromRgb(own.R, own.G, own.B), 1)];

            foreach (GradientStop stop in band)
            {
                stops.Add(new GradientStop(stop.Color, (i + stop.Offset) / each.Length));
            }
        }

        return Across(stops);
    }

    /// <summary>A color per LED in one bar, a band each, from the stretch's first LED.</summary>
    private static IBrush LedByLed(IEnumerable<string> leds)
    {
        string[] each = [.. leds];
        var stops = new GradientStops();

        for (int i = 0; i < each.Length; i++)
        {
            string hex = each[i].StartsWith('#') ? each[i] : "#" + each[i];
            RgbColor led = RgbColor.TryParse(hex, out RgbColor parsed) ? parsed : RgbColor.Black;
            Color color = Color.FromRgb(led.R, led.G, led.B);

            stops.Add(new GradientStop(color, (double)i / each.Length));
            stops.Add(new GradientStop(color, (i + 1d) / each.Length));
        }

        return Across(stops);
    }

    private static LinearGradientBrush Across(GradientStops stops) => new()
    {
        StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
        GradientStops = stops,
    };

    /// <summary>One of a segment's stored colors, or black for a slot it does not have.</summary>
    private static RgbColor ColorIn(WledSegment wled, int slot) =>
        slot >= 0 && wled.Colors is { } colors && slot < colors.Length
            ? RgbColor.FromWledArray(colors[slot])
            : RgbColor.Black;

    /// <summary>
    /// The palette a segment is on, as a left-to-right gradient, or null when there is none to draw.
    /// </summary>
    /// <remarks>
    /// Sampled through the palette's own <see cref="WledPalette.ColorAt"/>, which is what the photo
    /// draws through, so the strip of color on a row is the same strip of color on the house. Some
    /// palettes are defined in terms of the segment's own slots - "Color 1", "Colors 1&amp;2" - and
    /// those need the segment's colors to mean anything. Its own three slots, whichever the effect
    /// reads: Colortwinkles reads none itself, and on "Color 1" its bar came out black.
    /// </remarks>
    private static IBrush? Gradient(
        WledSegment wled,
        IReadOnlyDictionary<int, WledPalette>? palettes)
    {
        if (wled.Palette is not { } id ||
            palettes is null ||
            !palettes.TryGetValue(id, out WledPalette? palette))
        {
            return null;
        }

        return GradientOf(palette, ColorIn(wled, 0), ColorIn(wled, 1), ColorIn(wled, 2));
    }

    /// <summary>One palette as a left-to-right gradient, sampled through its own ColorAt.</summary>
    private static IBrush GradientOf(
        WledPalette palette, RgbColor primary, RgbColor secondary, RgbColor tertiary)
    {
        const int Steps = 12;
        var stops = new GradientStops();

        for (int i = 0; i < Steps; i++)
        {
            double t = (double)i / (Steps - 1);
            RgbColor at = palette.ColorAt(t, primary, secondary, tertiary);

            stops.Add(new GradientStop(Color.FromRgb(at.R, at.G, at.B), t));
        }

        return Across(stops);
    }

    /// <summary>Turns WLED's speed and intensity numbers into something you can picture.</summary>
    private static string DescribeMotion(WledSegment wled)
    {
        if (wled.Effect is 0 or null)
        {
            return "does not move";
        }

        string speed = wled.Speed switch
        {
            null => "moves at whatever pace it is set to",
            < 48 => "drifts",
            < 110 => "moves gently",
            < 190 => "moves briskly",
            _ => "moves fast",
        };

        string amount = wled.Intensity switch
        {
            null => string.Empty,
            < 64 => ", sparse",
            < 160 => string.Empty,
            _ => ", busy",
        };

        return speed + amount;
    }
}
